using System.Net.Sockets;
using System.Text;
using Sluice.Core.Profiles;
using Sluice.Core.Proxy;

namespace Sluice.Tests;

public class ProxyTests
{
    private static async Task AssertEchoes(TcpClient c)
    {
        var s = c.GetStream();
        var msg = Encoding.ASCII.GetBytes("hello through proxy");
        await s.WriteAsync(msg);
        var back = new byte[msg.Length];
        await s.ReadExactlyAsync(back).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(msg, back);
    }

    private static (Profile, TunnelConnector) Setup(params Tunnel[] proxies)
    {
        var p = Profile.CreateDefault();
        p.Tunnels.AddRange(proxies);
        return (p, new TunnelConnector(p));
    }

    [Fact]
    public async Task Socks5_NoAuth_Hostname()
    {
        await using var echo = new EchoServer();
        await using var socks = new Socks5TestServer();
        var (_, conn) = Setup(new Tunnel { Id = 100, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = socks.Port });

        using var c = await conn.ConnectAsync(RuleAction.ViaTunnel(100), "t", "echo.test", echo.Port);
        await AssertEchoes(c);
        Assert.Equal($"echo.test:{echo.Port}", socks.LastTarget);
    }

    [Fact]
    public async Task Socks5_UserPass()
    {
        await using var echo = new EchoServer();
        await using var socks = new Socks5TestServer("alice", "s3cret");
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = socks.Port, Username = "alice", Password = "s3cret" });

        using var c = await conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "127.0.0.1", echo.Port);
        await AssertEchoes(c);
    }

    [Fact]
    public async Task Socks5_WrongPassword_Fails()
    {
        await using var socks = new Socks5TestServer("alice", "s3cret");
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = socks.Port, Username = "alice", Password = "nope" });

        var ex = await Assert.ThrowsAsync<ProxyException>(() => conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "127.0.0.1", 1));
        Assert.Contains("authentication failed", ex.Message);
    }

    [Fact]
    public async Task Socks5_RefusedReply_Surfaces()
    {
        await using var socks = new Socks5TestServer();
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = socks.Port });

        var ex = await Assert.ThrowsAsync<ProxyException>(() => conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "refuse.test", 80));
        Assert.Contains("connection refused", ex.Message);
    }

    [Fact]
    public async Task Socks4a_Hostname()
    {
        await using var echo = new EchoServer();
        await using var socks = new Socks4TestServer();
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Socks4, Address = "127.0.0.1", Port = socks.Port });

        using var c = await conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "echo.test", echo.Port);
        await AssertEchoes(c);
        Assert.Equal($"echo.test:{echo.Port}", socks.LastTarget);
    }

    [Fact]
    public async Task Socks4_Ip()
    {
        await using var echo = new EchoServer();
        await using var socks = new Socks4TestServer();
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Socks4, Address = "127.0.0.1", Port = socks.Port, Socks4aRemoteResolve = false });

        using var c = await conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "127.0.0.1", echo.Port);
        await AssertEchoes(c);
    }

    [Fact]
    public async Task HttpsConnect_WithBasicAuth()
    {
        await using var echo = new EchoServer();
        await using var http = new HttpConnectTestServer("bob", "pw");
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Https, Address = "127.0.0.1", Port = http.Port, Username = "bob", Password = "pw" });

        using var c = await conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "echo.test", echo.Port);
        await AssertEchoes(c);
    }

    [Fact]
    public async Task HttpsConnect_407_Fails()
    {
        await using var http = new HttpConnectTestServer("bob", "pw");
        var (_, conn) = Setup(new Tunnel { Id = 1, Type = TunnelType.Https, Address = "127.0.0.1", Port = http.Port });

        var ex = await Assert.ThrowsAsync<ProxyException>(() => conn.ConnectAsync(RuleAction.ViaTunnel(1), "t", "echo.test", 1));
        Assert.Contains("407", ex.Message);
    }

    [Fact]
    public async Task SimpleChain_Socks5_Then_Http_Then_Socks4()
    {
        await using var echo = new EchoServer();
        await using var a = new Socks5TestServer();
        await using var b = new HttpConnectTestServer();
        await using var c4 = new Socks4TestServer();
        var (profile, conn) = Setup(
            new Tunnel { Id = 1, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = a.Port },
            new Tunnel { Id = 2, Type = TunnelType.Https, Address = "127.0.0.1", Port = b.Port },
            new Tunnel { Id = 3, Type = TunnelType.Socks4, Address = "127.0.0.1", Port = c4.Port });
        var chain = new TunnelChain { Id = 200, Name = "three-hop" };
        chain.Hops.AddRange([new ChainHop { TunnelId = 1 }, new ChainHop { TunnelId = 2 }, new ChainHop { TunnelId = 3 }]);
        profile.Chains.Add(chain);

        using var c = await conn.ConnectAsync(RuleAction.ViaChain(200), "t", "echo.test", echo.Port);
        await AssertEchoes(c);
        Assert.Equal($"127.0.0.1:{b.Port}", a.LastTarget);
        Assert.Equal($"127.0.0.1:{c4.Port}", b.LastTarget);
        Assert.Equal($"echo.test:{echo.Port}", c4.LastTarget);
    }

    [Fact]
    public async Task RedundancyChain_SkipsDeadProxy()
    {
        await using var echo = new EchoServer();
        await using var live = new Socks5TestServer();
        int deadPort;
        using (var l = new TcpListener(System.Net.IPAddress.Loopback, 0)) { l.Start(); deadPort = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }

        var (profile, conn) = Setup(
            new Tunnel { Id = 1, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = deadPort },
            new Tunnel { Id = 2, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = live.Port });
        var chain = new TunnelChain { Id = 300, Name = "failover", Type = ChainType.Redundancy, RedundancyTimeoutSeconds = 2 };
        chain.Hops.AddRange([new ChainHop { TunnelId = 1 }, new ChainHop { TunnelId = 2 }]);
        profile.Chains.Add(chain);

        using var c = await conn.ConnectAsync(RuleAction.ViaChain(300), "t", "echo.test", echo.Port);
        await AssertEchoes(c);
        Assert.Equal(1, live.Accepted);
    }

    private static (TunnelConnector, Socks5TestServer First, Socks5TestServer Second, List<string> Raced) RaceSetup(
        Socks5TestServer first, Socks5TestServer second)
    {
        var (profile, conn) = Setup(
            new Tunnel { Id = 1, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = first.Port },
            new Tunnel { Id = 2, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = second.Port });
        var chain = new TunnelChain { Id = 300, Name = "failover", Type = ChainType.Redundancy, RedundancyTimeoutSeconds = 5 };
        chain.Hops.AddRange([new ChainHop { TunnelId = 1 }, new ChainHop { TunnelId = 2 }]);
        profile.Chains.Add(chain);
        conn.RaceFallback = TimeSpan.FromMilliseconds(300);
        var raced = new List<string>();
        conn.Raced += (_, slow, next, _) => { lock (raced) raced.Add($"{slow.Port}->{next.Port}"); };
        return (conn, first, second, raced);
    }

    // #371: a slow first tunnel no longer holds the connection for the chain's whole timeout.
    [Fact]
    public async Task RedundancyChain_SlowFirstTunnel_IsBeatenByTheSecond()
    {
        await using var echo = new EchoServer();
        await using var slow = new Socks5TestServer { Delay = TimeSpan.FromSeconds(3) };
        await using var fast = new Socks5TestServer();
        var (conn, _, _, raced) = RaceSetup(slow, fast);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var c = await conn.ConnectAsync(RuleAction.ViaChain(300), "t", "echo.test", echo.Port);
        sw.Stop();

        await AssertEchoes(c);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(1, fast.Accepted);
        Assert.Equal([$"{slow.Port}->{fast.Port}"], raced);

        // The slow tunnel lost the race, so the next connections start with the fast one: no wait, no new race.
        sw.Restart();
        using var c2 = await conn.ConnectAsync(RuleAction.ViaChain(300), "t", "echo.test", echo.Port);
        sw.Stop();
        await AssertEchoes(c2);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(2, fast.Accepted);
        Assert.Equal(1, slow.Accepted);
        Assert.Single(raced);
    }

    // #371: when the first tunnel answers in its usual time, the second is never opened.
    [Fact]
    public async Task RedundancyChain_FastFirstTunnel_NeverTriesTheSecond()
    {
        await using var echo = new EchoServer();
        await using var first = new Socks5TestServer();
        await using var second = new Socks5TestServer();
        var (conn, _, _, raced) = RaceSetup(first, second);

        for (var i = 0; i < 8; i++)
        {
            using var c = await conn.ConnectAsync(RuleAction.ViaChain(300), "t", "echo.test", echo.Port);
            await AssertEchoes(c);
        }

        Assert.Equal(8, first.Accepted);
        Assert.Equal(0, second.Accepted);
        Assert.Empty(raced);
    }

    // #371: the 95th percentile of recent times decides, within its limits; too few times give the fallback.
    [Fact]
    public void RecentTimes_HedgeAfter_UsesThe95thPercentile()
    {
        var t = new RecentTimes();
        var min = TimeSpan.FromMilliseconds(100);
        var max = TimeSpan.FromSeconds(5);
        Assert.Equal(TimeSpan.FromSeconds(1), t.HedgeAfter(TimeSpan.FromSeconds(1), min, max));
        for (var i = 1; i <= 20; i++) t.Add(TimeSpan.FromMilliseconds(i * 100));   // 0.1 … 2.0 s
        Assert.Equal(TimeSpan.FromMilliseconds(1900), t.HedgeAfter(TimeSpan.FromSeconds(1), min, max));
        Assert.Equal(TimeSpan.FromMilliseconds(1500), t.HedgeAfter(TimeSpan.FromSeconds(1), min, TimeSpan.FromMilliseconds(1500)));
        for (var i = 0; i < 20; i++) t.Add(TimeSpan.FromMilliseconds(10));          // only the last 20 count
        Assert.Equal(min, t.HedgeAfter(TimeSpan.FromSeconds(1), min, max));
    }

    [Fact]
    public async Task BlockAction_Throws()
    {
        var conn = new TunnelConnector(Profile.CreateDefault());
        await Assert.ThrowsAsync<ConnectionBlockedException>(() => conn.ConnectAsync(RuleAction.Block, "ads", "x", 1));
    }
}
