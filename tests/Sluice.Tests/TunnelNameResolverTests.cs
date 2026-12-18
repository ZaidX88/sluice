using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Sluice.Core.Dns;
using Sluice.Core.Engine;
using Sluice.Core.Inbound;
using Sluice.Core.Profiles;
using Sluice.Core.Proxy;

namespace Sluice.Tests;

/// <summary>
/// #363: names for tunnelled connections are looked up with a DNS-over-HTTPS server asked through the tunnel, so a
/// tunnel server that can't resolve a public name still reaches it; names the resolver doesn't know still go by name.
/// </summary>
public class TunnelNameResolverTests
{
    private static readonly RemoteCertificateValidationCallback TrustAll = (_, _, _, _) => true;

    /// <summary>Opens a plain connection to the loopback DoH server, wherever the URL points.</summary>
    private static TunnelNameResolver.Opener ToServer(DohTestServer doh) => async (_, _, ct) =>
    {
        var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, doh.Port, ct);
        return c.GetStream();
    };

    [Fact]
    public async Task Answer_is_used_and_cached()
    {
        await using var doh = new DohTestServer { ["public.example"] = IPAddress.Parse("203.0.113.7") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };

        var first = await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
        var second = await r.ResolveAsync("public.example.", doh.Url, "route", ToServer(doh), CancellationToken.None);

        Assert.Equal(IPAddress.Parse("203.0.113.7"), first);
        Assert.Equal(first, second);
        Assert.Equal(1, doh.Queries);
    }

    [Fact]
    public async Task Unknown_name_gives_null_and_is_remembered()
    {
        await using var doh = new DohTestServer();
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };
        IPAddress? reported = IPAddress.None;
        r.Resolved += (_, _, a) => reported = a;

        Assert.Null(await r.ResolveAsync("internal.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.Null(await r.ResolveAsync("internal.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.Equal(1, doh.Queries);
        Assert.Null(reported);
    }

    [Fact]
    public async Task Slow_resolver_gives_null_and_is_skipped_for_the_route()
    {
        await using var doh = new DohTestServer { Delay = TimeSpan.FromSeconds(10), ["public.example"] = IPAddress.Loopback };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll, Timeout = TimeSpan.FromMilliseconds(500) };
        string? failure = null;
        r.Failed += (_, _, e, _) => failure = e;

        Assert.Null(await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.Contains("no answer", failure);
        var queries = doh.Queries;
        Assert.Null(await r.ResolveAsync("other.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.Equal(queries, doh.Queries);   // skipped, not asked again
    }

    // A server the tunnel's server can't reach keeps failing: each failure in a row skips it longer, so names stop
    // waiting for it; one answer through the route starts again from the short skip.
    [Fact]
    public async Task Repeated_failures_skip_longer_and_an_answer_resets()
    {
        await using var doh = new DohTestServer { ["good.example"] = IPAddress.Parse("203.0.113.7") };
        doh.Delays["bad.example"] = TimeSpan.FromSeconds(10);
        using var r = new TunnelNameResolver
        {
            CertificateCheck = TrustAll, Timeout = TimeSpan.FromMilliseconds(300),
            FailedSkipTime = TimeSpan.FromMilliseconds(200), FailedSkipMax = TimeSpan.FromSeconds(5),
        };
        var skips = new List<TimeSpan>();
        r.Failed += (_, _, _, skip) => { lock (skips) skips.Add(skip); };
        Task<IPAddress?> Ask(string name) => r.ResolveAsync(name, doh.Url, "route", ToServer(doh), CancellationToken.None);

        Assert.Null(await Ask("bad.example"));                       // failure 1: skipped 200 ms
        await Task.Delay(300);
        Assert.Null(await Ask("bad.example"));                       // asked again in the background ...
        await Task.Delay(500);                                       // ... failure 2: skipped 800 ms
        var queries = doh.Queries;
        await Task.Delay(300);
        Assert.Null(await Ask("good.example"));                      // still skipped: not asked
        Assert.Equal(queries, doh.Queries);
        await Task.Delay(700);
        // Failed and not answered since: asked again in the background, the name goes as is meanwhile.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await Ask("good.example"));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(200), $"took {sw.Elapsed.TotalMilliseconds:F0} ms");
        IPAddress? again = null;
        for (var i = 0; i < 50 && again is null; i++) { await Task.Delay(50); again = await Ask("good.example"); }
        Assert.Equal(IPAddress.Parse("203.0.113.7"), again);       // answered: kept, and the server is proven again
        Assert.Null(await Ask("bad.example"));                       // a new failure starts short again

        lock (skips)
            Assert.Equal([200, 800, 200], skips.Select(s => (int)Math.Round(s.TotalMilliseconds)));
    }

    [Fact]
    public void Skip_grows_to_the_maximum()
    {
        using var r = new TunnelNameResolver();
        // 15 s, 1 min, 4 min, 16 min, then the 30 min cap
        var m = typeof(TunnelNameResolver).GetMethod("SkipFor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var skips = Enumerable.Range(1, 7).Select(n => ((TimeSpan)m.Invoke(r, [n])!).TotalMinutes).ToArray();
        Assert.Equal([0.25, 1, 4, 16, 30, 30, 30], skips);
    }

    // While a server that never answered through this route is overdue, other names don't wait for it.
    [Fact]
    public async Task Overdue_unproven_server_is_not_waited_for()
    {
        await using var doh = new DohTestServer { Delay = TimeSpan.FromSeconds(10) };
        using var r = new TunnelNameResolver
        {
            CertificateCheck = TrustAll, Timeout = TimeSpan.FromSeconds(5), UnprovenWait = TimeSpan.FromMilliseconds(300),
        };
        _ = r.ResolveAsync("a.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
        await Task.Delay(600);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await r.ResolveAsync("b.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(250), $"took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(1, doh.Queries);   // b.example wasn't sent to it
    }

    // ... but the next server still is, when it answers through this route.
    [Fact]
    public async Task Overdue_unproven_server_passes_names_to_the_next()
    {
        await using var silent = new DohTestServer { Delay = TimeSpan.FromSeconds(10) };
        await using var working = new DohTestServer { ["b.example"] = IPAddress.Parse("203.0.113.9") };
        using var r = new TunnelNameResolver
        {
            CertificateCheck = TrustAll, Timeout = TimeSpan.FromSeconds(5), UnprovenWait = TimeSpan.FromMilliseconds(300),
            RaceFallback = TimeSpan.FromMilliseconds(100), RaceMin = TimeSpan.FromMilliseconds(50),
        };
        // The first lookup races the silent server with the working one, which answers ("not found").
        Assert.Null(await r.ResolveAsync("a.example", TwoServers, "route", ToEither(silent, working), CancellationToken.None));
        await Task.Delay(400);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(IPAddress.Parse("203.0.113.9"),
            await r.ResolveAsync("b.example", TwoServers, "route", ToEither(silent, working), CancellationToken.None));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(1, silent.Queries);
    }

    // A server that has answered through the route is still waited for when it is slow for a moment (#368).
    [Fact]
    public async Task Proven_server_is_still_asked_while_slow()
    {
        await using var doh = new DohTestServer { ["n1.example"] = IPAddress.Parse("203.0.113.1"), ["n2.example"] = IPAddress.Parse("203.0.113.2"),
            ["slow.example"] = IPAddress.Parse("203.0.113.3") };
        doh.Delays["slow.example"] = TimeSpan.FromSeconds(1.5);
        using var r = new TunnelNameResolver
        {
            CertificateCheck = TrustAll, Timeout = TimeSpan.FromSeconds(5), UnprovenWait = TimeSpan.FromMilliseconds(300),
        };
        Assert.Equal(IPAddress.Parse("203.0.113.1"), await r.ResolveAsync("n1.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        var slow = r.ResolveAsync("slow.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
        await Task.Delay(600);

        Assert.Equal(IPAddress.Parse("203.0.113.2"), await r.ResolveAsync("n2.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.Equal(IPAddress.Parse("203.0.113.3"), await slow);
    }

    [Fact]
    public async Task Server_error_gives_null()
    {
        await using var doh = new DohTestServer { ServerFailure = true };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };
        Assert.Null(await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
    }

    [Theory]
    [InlineData(NameResolver.PublicDns, null, null, new[] { ResolveOptions.CloudflareUrl, ResolveOptions.GoogleUrl })]
    [InlineData(NameResolver.TunnelServer, null, null, new string[0])]
    [InlineData(NameResolver.PublicDns, NameResolver.TunnelServer, null, new string[0])]          // the rule wins
    [InlineData(NameResolver.TunnelServer, NameResolver.PublicDns, null, new[] { ResolveOptions.CloudflareUrl, ResolveOptions.GoogleUrl })]
    [InlineData(NameResolver.TunnelServer, NameResolver.Cloudflare, null, new[] { ResolveOptions.CloudflareUrl })]
    [InlineData(NameResolver.PublicDns, NameResolver.Google, null, new[] { ResolveOptions.GoogleUrl })]
    [InlineData(NameResolver.PublicDns, NameResolver.Custom, "https://dns.example/q", new[] { "https://dns.example/q" })]
    [InlineData(NameResolver.PublicDns, NameResolver.Custom, "http://dns.example/q", new string[0])]  // not https
    [InlineData(NameResolver.PublicDns, NameResolver.Custom, null, new string[0])]
    public void Resolver_urls_for_a_rule(NameResolver app, NameResolver? rule, string? ruleUrl, string[] expected)
    {
        var o = new ResolveOptions { Resolver = app };
        Assert.Equal(expected, o.ResolverUrlsFor(new Rule { Resolver = rule, ResolverUrl = ruleUrl }));
    }

    [Fact]
    public void Public_dns_is_the_default()
    {
        Assert.Equal(NameResolver.PublicDns, new ResolveOptions().Resolver);
        Assert.Equal(NameResolver.PublicDns, Profile.CreateDefault().Options.Resolve.Resolver);
    }

    [Fact]
    public async Task Next_server_is_asked_when_the_first_fails()
    {
        await using var broken = new DohTestServer { ServerFailure = true };
        await using var second = new DohTestServer { ["public.example"] = IPAddress.Parse("203.0.113.7") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };
        TunnelNameResolver.Opener open = async (host, _, ct) =>
        {
            var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, host == "first.test" ? broken.Port : second.Port, ct);
            return c.GetStream();
        };

        var addr = await r.ResolveAsync("public.example", ["https://first.test/dns-query", "https://second.test/dns-query"],
            "route", open, CancellationToken.None);

        Assert.Equal(IPAddress.Parse("203.0.113.7"), addr);
        Assert.Equal(1, second.Queries);
    }

    [Fact]
    public async Task Next_server_is_not_asked_when_the_first_does_not_know_the_name()
    {
        await using var first = new DohTestServer();   // answers NXDOMAIN
        await using var second = new DohTestServer { ["internal.example"] = IPAddress.Parse("203.0.113.7") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };
        TunnelNameResolver.Opener open = async (host, _, ct) =>
        {
            var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, host == "first.test" ? first.Port : second.Port, ct);
            return c.GetStream();
        };

        Assert.Null(await r.ResolveAsync("internal.example", ["https://first.test/dns-query", "https://second.test/dns-query"],
            "route", open, CancellationToken.None));
        Assert.Equal(0, second.Queries);
    }

    [Fact]
    public void Rule_choice_is_saved_and_left_out_when_unset()
    {
        var p = Profile.CreateDefault();
        var rules = System.Text.Json.Nodes.JsonNode.Parse(SluiceProfileSerializer.Serialize(p))!["rules"]!.AsArray();
        Assert.All(rules, r => Assert.Null(r!["resolver"]));   // unset: not written, so old profiles read the same

        p.Rules.Insert(0, new Rule { Name = "Campus", Targets = "*.example", Resolver = NameResolver.TunnelServer });
        p.Rules.Insert(0, new Rule { Name = "Own", Targets = "*.test", Resolver = NameResolver.Custom, ResolverUrl = "https://dns.example/q" });
        var back = SluiceProfileSerializer.Parse(SluiceProfileSerializer.Serialize(p));
        Assert.Equal(NameResolver.TunnelServer, back.Rules.First(r => r.Name == "Campus").Resolver);
        Assert.Equal("https://dns.example/q", back.Rules.First(r => r.Name == "Own").ResolverUrl);
        Assert.Null(back.Rules.First(r => r.IsDefault).Resolver);
    }

    private static (RoutingEngine Engine, FakeIpPool Pool) Engine(Profile profile, DohTestServer doh)
    {
        var rule = profile.Rules.First(r => r.IsDefault);
        rule.Resolver ??= NameResolver.Custom;   // keeps a test's own choice (tunnel server)
        rule.ResolverUrl = doh.Url;
        var pool = new FakeIpPool();
        var engine = new RoutingEngine(profile) { Placeholders = pool };
        engine.NameResolver.CertificateCheck = TrustAll;
        return (engine, pool);
    }

    private static Profile ThroughSocks(Socks5TestServer upstream, NameResolver? ruleResolver = null)
    {
        var profile = Profile.CreateDefault();
        profile.Tunnels.Add(new Tunnel { Id = 100, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = upstream.Port });
        var rule = profile.Rules.First(r => r.IsDefault);
        rule.Action = RuleAction.ViaTunnel(100);
        rule.Resolver = ruleResolver;
        return profile;
    }

    private static async Task EchoThrough(Socks5Inbound inbound, IPAddress placeholder, int port)
    {
        using var c = new TcpClient();
        await c.ConnectAsync(inbound.LocalEndPoint);
        await ProxyHandshake.Socks5Async(c.GetStream(), placeholder.ToString(), port, null, null, CancellationToken.None);
        var s = c.GetStream();
        await s.WriteAsync("ping"u8.ToArray());
        var back = new byte[4];
        await s.ReadExactlyAsync(back).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("ping", Encoding.ASCII.GetString(back));
    }

    [Fact]
    public async Task Engine_sends_the_tunnel_the_address_and_asks_through_the_tunnel()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        await using var doh = new DohTestServer { ["public.example"] = IPAddress.Loopback };
        var (engine, pool) = Engine(ThroughSocks(upstream), doh);
        await using var inbound = new Socks5Inbound(engine, new IPEndPoint(IPAddress.Loopback, 0));
        inbound.Start();
        var log = new ConcurrentQueue<string>();
        engine.Tracker.Level = LogLevel.Verbose;
        engine.Tracker.Log += (_, m) => log.Enqueue(m);

        var acceptedBefore = upstream.Accepted;
        await EchoThrough(inbound, pool.GetOrAdd("public.example"), echo.Port);

        Assert.Equal($"127.0.0.1:{echo.Port}", upstream.LastTarget);
        Assert.Equal(1, doh.Queries);
        Assert.Equal(2, upstream.Accepted - acceptedBefore);   // the DoH request went through the tunnel too
        Assert.Contains(log, m => m.Contains("public.example resolved by") && m.Contains("127.0.0.1"));
    }

    private sealed class NoReply : IInboundReply
    {
        public Task SuccessAsync(CancellationToken ct) => Task.CompletedTask;
        public Task FailAsync(Exception error, CancellationToken ct) => Task.CompletedTask;
    }

    // The way captured connections arrive (TransparentInbound): the capture already put the name back, and marks it.
    [Fact]
    public async Task Engine_looks_up_names_a_capture_hands_over()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        await using var doh = new DohTestServer { ["public.example"] = IPAddress.Loopback };
        var (engine, _) = Engine(ThroughSocks(upstream), doh);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var app = new TcpClient();
        await app.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var appSide = await listener.AcceptSocketAsync();
        listener.Stop();
        var run = engine.HandleAsync(appSide, new InboundRequest("public.example", echo.Port, 0, null, FakeName: true),
            new NoReply(), CancellationToken.None);

        var s = app.GetStream();
        await s.WriteAsync("ping"u8.ToArray());
        var back = new byte[4];
        await s.ReadExactlyAsync(back).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        app.Close();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal($"127.0.0.1:{echo.Port}", upstream.LastTarget);
        Assert.Equal(1, doh.Queries);
    }

    [Fact]
    public async Task Engine_sends_a_name_the_resolver_does_not_know()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        await using var doh = new DohTestServer();   // knows nothing: "echo.test" is only known by the tunnel server
        var (engine, pool) = Engine(ThroughSocks(upstream), doh);
        await using var inbound = new Socks5Inbound(engine, new IPEndPoint(IPAddress.Loopback, 0));
        inbound.Start();

        await EchoThrough(inbound, pool.GetOrAdd("echo.test"), echo.Port);

        Assert.Equal($"echo.test:{echo.Port}", upstream.LastTarget);
        Assert.Equal(1, doh.Queries);
    }

    [Fact]
    public async Task Rule_with_tunnel_server_sends_the_name_without_asking()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        await using var doh = new DohTestServer { ["echo.test"] = IPAddress.Parse("203.0.113.9") };
        var (engine, pool) = Engine(ThroughSocks(upstream, NameResolver.TunnelServer), doh);
        await using var inbound = new Socks5Inbound(engine, new IPEndPoint(IPAddress.Loopback, 0));
        inbound.Start();

        await EchoThrough(inbound, pool.GetOrAdd("echo.test"), echo.Port);

        Assert.Equal($"echo.test:{echo.Port}", upstream.LastTarget);
        Assert.Equal(0, doh.Queries);
    }

    [Fact]
    public async Task Names_sent_by_a_socks_client_are_not_looked_up()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        await using var doh = new DohTestServer { ["echo.test"] = IPAddress.Parse("203.0.113.9") };
        var (engine, _) = Engine(ThroughSocks(upstream), doh);
        await using var inbound = new Socks5Inbound(engine, new IPEndPoint(IPAddress.Loopback, 0));
        inbound.Start();

        using var c = new TcpClient();
        await c.ConnectAsync(inbound.LocalEndPoint);
        await ProxyHandshake.Socks5Async(c.GetStream(), "echo.test", echo.Port, null, null, CancellationToken.None);

        Assert.Equal($"echo.test:{echo.Port}", upstream.LastTarget);
        Assert.Equal(0, doh.Queries);
    }

    // #368: a server that times out means the route is slow; asking the next one would only double the wait.
    [Fact]
    public async Task Timeout_ends_the_chain()
    {
        await using var slow = new DohTestServer { Delay = TimeSpan.FromSeconds(10) };
        await using var second = new DohTestServer { ["public.example"] = IPAddress.Parse("203.0.113.7") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll, Timeout = TimeSpan.FromMilliseconds(500) };
        TunnelNameResolver.Opener open = async (host, _, ct) =>
        {
            var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, host == "first.test" ? slow.Port : second.Port, ct);
            return c.GetStream();
        };

        Assert.Null(await r.ResolveAsync("public.example", ["https://first.test/dns-query", "https://second.test/dns-query"],
            "route", open, CancellationToken.None));
        Assert.Equal(0, second.Queries);
    }

    private static TunnelNameResolver.Opener ToEither(DohTestServer first, DohTestServer second) => async (host, _, ct) =>
    {
        var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, host == "first.test" ? first.Port : second.Port, ct);
        return c.GetStream();
    };

    private static readonly string[] TwoServers = ["https://first.test/dns-query", "https://second.test/dns-query"];

    // #371: a server slower than usual gets company: the second is asked too and the first answer is used.
    [Fact]
    public async Task Slow_first_server_is_beaten_by_the_second()
    {
        await using var slow = new DohTestServer { Delay = TimeSpan.FromSeconds(4), ["public.example"] = IPAddress.Parse("203.0.113.1") };
        await using var fast = new DohTestServer { ["public.example"] = IPAddress.Parse("203.0.113.2") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll, RaceFallback = TimeSpan.FromMilliseconds(300) };
        var raced = new List<string>();
        r.Raced += (name, from, to, _) => { lock (raced) raced.Add($"{name} {from} -> {to}"); };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var addr = await r.ResolveAsync("public.example", TwoServers, "route", ToEither(slow, fast), CancellationToken.None);
        sw.Stop();

        Assert.Equal(IPAddress.Parse("203.0.113.2"), addr);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.5), $"took {sw.Elapsed.TotalSeconds:F1} s");
        Assert.Equal([$"public.example {TwoServers[0]} -> {TwoServers[1]}"], raced);

        // The second server's answer is kept: asking again doesn't wait for the first server or race again.
        sw.Restart();
        Assert.Equal(IPAddress.Parse("203.0.113.2"),
            await r.ResolveAsync("public.example", TwoServers, "route", ToEither(slow, fast), CancellationToken.None));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(200), $"took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Single(raced);
    }

    // #371: while the first server answers in its usual time, the second is never asked.
    [Fact]
    public async Task Fast_first_server_never_asks_the_second()
    {
        await using var first = new DohTestServer();
        await using var second = new DohTestServer();
        for (var i = 0; i < 8; i++) first[$"n{i}.example"] = IPAddress.Parse($"203.0.113.{i + 1}");
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };
        var raced = 0;
        r.Raced += (_, _, _, _) => Interlocked.Increment(ref raced);

        for (var i = 0; i < 8; i++)
            Assert.Equal(IPAddress.Parse($"203.0.113.{i + 1}"),
                await r.ResolveAsync($"n{i}.example", TwoServers, "route", ToEither(first, second), CancellationToken.None));

        Assert.Equal(8, first.Queries);
        Assert.Equal(0, second.Queries);
        Assert.Equal(0, raced);
    }

    // #368: one lookup timing out used to close the shared connection and cancel every other lookup on it.
    [Fact]
    public async Task One_timeout_does_not_cancel_other_lookups()
    {
        await using var doh = new DohTestServer { ["slow.example"] = IPAddress.Parse("203.0.113.1"), ["fast.example"] = IPAddress.Parse("203.0.113.2") };
        doh.Delays["slow.example"] = TimeSpan.FromSeconds(10);
        doh.Delays["fast.example"] = TimeSpan.FromSeconds(1.5);
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll, Timeout = TimeSpan.FromSeconds(2) };

        var slow = r.ResolveAsync("slow.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(1));
        var fast = r.ResolveAsync("fast.example", doh.Url, "route", ToServer(doh), CancellationToken.None);

        Assert.Null(await slow);                                   // timed out at 2 s
        Assert.Equal(IPAddress.Parse("203.0.113.2"), await fast);  // answered at 2.5 s, still within its own time
    }

    [Fact]
    public async Task Expired_answer_is_used_at_once_and_refreshed()
    {
        await using var doh = new DohTestServer { Ttl = 0, ["public.example"] = IPAddress.Parse("203.0.113.1") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };

        Assert.Equal(IPAddress.Parse("203.0.113.1"), await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        doh["public.example"] = IPAddress.Parse("203.0.113.2");
        doh.Delay = TimeSpan.FromSeconds(1);   // a slow refresh must not hold the caller up

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(IPAddress.Parse("203.0.113.1"), await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None));
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"took {watch.Elapsed}");

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        IPAddress? now = null;
        while (DateTime.UtcNow < deadline)
        {
            now = await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
            if (now!.Equals(IPAddress.Parse("203.0.113.2"))) break;
            await Task.Delay(100);
        }
        Assert.Equal(IPAddress.Parse("203.0.113.2"), now);
    }

    [Fact]
    public async Task Slow_lookup_is_left_running_past_the_wait()
    {
        await using var doh = new DohTestServer { Delay = TimeSpan.FromSeconds(1), ["public.example"] = IPAddress.Parse("203.0.113.7") };
        using var r = new TunnelNameResolver { CertificateCheck = TrustAll };

        var (addr, pending) = await r.ResolveWithinAsync("public.example", [doh.Url], "route", ToServer(doh),
            TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Null(addr);
        Assert.NotNull(pending);
        Assert.Equal(IPAddress.Parse("203.0.113.7"), await pending!.WaitAsync(TimeSpan.FromSeconds(10)));
        var (cached, none) = await r.ResolveWithinAsync("public.example", [doh.Url], "route", ToServer(doh),
            TimeSpan.FromMilliseconds(100), CancellationToken.None);
        Assert.Equal(IPAddress.Parse("203.0.113.7"), cached);
        Assert.Null(none);
        Assert.Equal(1, doh.Queries);
    }

    [Fact]
    public async Task Answers_are_kept_between_runs()
    {
        await using var doh = new DohTestServer { ["public.example"] = IPAddress.Parse("203.0.113.7") };
        var path = Path.Combine(Path.GetTempPath(), $"sluice-dns-cache-{Guid.NewGuid():N}.json");
        try
        {
            using (var r = new TunnelNameResolver { CertificateCheck = TrustAll })
            {
                await r.ResolveAsync("public.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
                await r.ResolveAsync("internal.example", doh.Url, "route", ToServer(doh), CancellationToken.None);
                Assert.True(r.IsDirty);
                r.Save(path);
                Assert.False(r.IsDirty);
            }
            using var next = new TunnelNameResolver { CertificateCheck = TrustAll };
            Assert.Equal(1, next.Load(path));   // "not found" isn't kept
            Assert.Equal(IPAddress.Parse("203.0.113.7"),
                await next.ResolveAsync("public.example", doh.Url, "other route", ToServer(doh), CancellationToken.None));
            Assert.Equal(2, doh.Queries);       // the second resolver didn't ask
            using var empty = new TunnelNameResolver();
            Assert.Equal(0, empty.Load(path + ".missing"));
        }
        finally { File.Delete(path); }
    }

    // #368: the lookup was slow, so the name went to the tunnel, which couldn't open it; the address found meanwhile is tried.
    [Fact]
    public async Task Engine_tries_the_address_when_sending_the_name_fails()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        await using var doh = new DohTestServer { Delay = TimeSpan.FromSeconds(1), ["refuse.test"] = IPAddress.Loopback };
        var (engine, _) = Engine(ThroughSocks(upstream), doh);
        engine.NameLookupWait = TimeSpan.FromMilliseconds(100);
        var log = new ConcurrentQueue<string>();
        engine.Tracker.Level = LogLevel.Verbose;
        engine.Tracker.Log += (_, m) => log.Enqueue(m);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var app = new TcpClient();
        await app.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var appSide = await listener.AcceptSocketAsync();
        listener.Stop();
        var run = engine.HandleAsync(appSide, new InboundRequest("refuse.test", echo.Port, 0, null, FakeName: true),
            new NoReply(), CancellationToken.None);

        var s = app.GetStream();
        await s.WriteAsync("ping"u8.ToArray());
        var back = new byte[4];
        await s.ReadExactlyAsync(back).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        app.Close();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal($"127.0.0.1:{echo.Port}", upstream.LastTarget);
        Assert.Contains(log, m => m.Contains("by name failed") && m.Contains("127.0.0.1"));
    }
}

/// <summary>A loopback DNS-over-HTTPS server (RFC 8484 POST) answering A queries from a table; others are NXDOMAIN.</summary>
public sealed class DohTestServer : IAsyncDisposable
{
    private static readonly Lazy<X509Certificate2> Cert = new(() =>
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
    });

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, IPAddress> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task _loop;
    private int _queries;

    public int Port { get; }
    public string Url => $"https://127.0.0.1:{Port}/dns-query";
    public int Queries => Volatile.Read(ref _queries);
    public TimeSpan Delay { get; set; }
    public bool ServerFailure { get; init; }
    public uint Ttl { get; init; } = 30;

    /// <summary>Delays for single names (instead of <see cref="Delay"/>).</summary>
    public ConcurrentDictionary<string, TimeSpan> Delays { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IPAddress this[string name] { set { lock (_names) _names[name] = value; } }

    public DohTestServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(async () =>
            {
                using (c)
                {
                    try { await ServeAsync(c.GetStream(), _cts.Token); } catch { /* test server */ }
                }
            });
        }
    }

    private async Task ServeAsync(NetworkStream net, CancellationToken ct)
    {
        await using var tls = new SslStream(net);
        await tls.AuthenticateAsServerAsync(Cert.Value);
        while (!ct.IsCancellationRequested)
        {
            var head = await ReadHeadAsync(tls, ct);
            if (head is null) return;
            var length = head.Split("\r\n").Select(l => l.Split(':', 2))
                .Where(p => p.Length == 2 && p[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                .Select(p => int.Parse(p[1].Trim())).FirstOrDefault();
            var body = new byte[length];
            await tls.ReadExactlyAsync(body, ct);
            Interlocked.Increment(ref _queries);
            var q = DnsMessage.TryParseQuery(body)!;
            var delay = Delays.TryGetValue(q.Name.TrimEnd('.'), out var d) ? d : Delay;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);

            bool known;
            IPAddress? ip;
            lock (_names) known = _names.TryGetValue(q.Name.TrimEnd('.'), out ip);
            var answer = DnsMessage.BuildResponse(body, q, known ? [ip!] : [], Ttl,
                rcode: ServerFailure ? (byte)2 : known ? (byte)0 : (byte)3);
            var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\nContent-Length: {answer.Length}\r\n\r\n";
            await tls.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
            await tls.WriteAsync(answer, ct);
            await tls.FlushAsync(ct);
        }
    }

    private static async Task<string?> ReadHeadAsync(Stream s, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (!sb.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await s.ReadAsync(one, ct) == 0) return null;
            sb.Append((char)one[0]);
        }
        return sb.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _loop; } catch { }
    }
}
