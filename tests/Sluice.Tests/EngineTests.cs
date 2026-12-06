using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Sluice.Core.Engine;
using Sluice.Core.Inbound;
using Sluice.Core.Platform;
using Sluice.Core.Profiles;
using Sluice.Core.Proxy;

namespace Sluice.Tests;

public class EngineTests
{
    private static readonly IPEndPoint AnyLoopback = new(IPAddress.Loopback, 0);

    private static async Task<TcpClient> ViaLocalSocks(Socks5Inbound inbound, string host, int port)
    {
        var c = new TcpClient();
        await c.ConnectAsync(inbound.LocalEndPoint);
        await ProxyHandshake.Socks5Async(c.GetStream(), host, port, null, null, CancellationToken.None);
        return c;
    }

    private static async Task Echo(TcpClient c, string text = "ping")
    {
        var s = c.GetStream();
        var msg = Encoding.ASCII.GetBytes(text);
        await s.WriteAsync(msg);
        var back = new byte[msg.Length];
        await s.ReadExactlyAsync(back).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(text, Encoding.ASCII.GetString(back));
    }

    [Fact]
    public async Task LocalSocks_Direct_RelaysAndCounts()
    {
        await using var echo = new EchoServer();
        var engine = new RoutingEngine(Profile.CreateDefault());
        await using var inbound = new Socks5Inbound(engine, AnyLoopback);
        inbound.Start();

        var closed = new TaskCompletionSource<ConnectionEntry>();
        engine.Tracker.Closed += e => closed.TrySetResult(e);

        using (var c = await ViaLocalSocks(inbound, "127.0.0.1", echo.Port))
        {
            Assert.Single(engine.Tracker.Active);
            await Echo(c, "hello-relay");
        }

        var entry = await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConnectionState.Closed, entry.State);
        Assert.Equal("Localhost", entry.RuleName);
        Assert.Equal("Direct", entry.Via);
        Assert.Equal(11, entry.BytesSent);
        Assert.Equal(11, entry.BytesReceived);
        Assert.Empty(engine.Tracker.Active);
    }

    [Fact]
    public async Task LocalSocks_RuleSendsThroughUpstreamProxy_WithHostname()
    {
        await using var echo = new EchoServer();
        await using var upstream = new Socks5TestServer();
        var profile = Profile.CreateDefault();
        profile.Tunnels.Add(new Tunnel { Id = 100, Type = TunnelType.Socks5, Address = "127.0.0.1", Port = upstream.Port });
        profile.Rules.Insert(0, new Rule { Name = "Test", Targets = "*.test", Action = RuleAction.ViaTunnel(100) });

        var engine = new RoutingEngine(profile);
        await using var inbound = new Socks5Inbound(engine, AnyLoopback);
        inbound.Start();

        using var c = await ViaLocalSocks(inbound, "echo.test", echo.Port);
        await Echo(c);
        // Hostname reached the upstream proxy unresolved.
        Assert.Equal($"echo.test:{echo.Port}", upstream.LastTarget);
        Assert.Equal("Test", Assert.Single(engine.Tracker.Active).RuleName);
    }

    [Fact]
    public async Task BlockRule_ReturnsSocksNotAllowed()
    {
        var profile = Profile.CreateDefault();
        profile.Rules.Insert(0, new Rule { Name = "NoAds", Targets = "*.ads.test", Action = RuleAction.Block });
        var engine = new RoutingEngine(profile);
        await using var inbound = new Socks5Inbound(engine, AnyLoopback);
        inbound.Start();

        var ex = await Assert.ThrowsAsync<ProxyException>(() => ViaLocalSocks(inbound, "x.ads.test", 80));
        Assert.Contains("not allowed by ruleset", ex.Message);
    }

    [Fact]
    public async Task UpstreamRefused_ReturnsSocksError()
    {
        int deadPort;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); deadPort = ((IPEndPoint)l.LocalEndpoint).Port; }
        var engine = new RoutingEngine(Profile.CreateDefault());
        await using var inbound = new Socks5Inbound(engine, AnyLoopback);
        inbound.Start();

        var ex = await Assert.ThrowsAsync<ProxyException>(() => ViaLocalSocks(inbound, "127.0.0.1", deadPort));
        Assert.Contains("connection refused", ex.Message);
    }

    [Fact]
    public async Task LoopGuard_RefusesConnectionToOwnListener()
    {
        var engine = new RoutingEngine(Profile.CreateDefault());
        await using var inbound = new Socks5Inbound(engine, AnyLoopback);
        inbound.Start();

        await Assert.ThrowsAsync<ProxyException>(() => ViaLocalSocks(inbound, "127.0.0.1", inbound.LocalEndPoint.Port));
    }


    [Fact]
    public async Task Disconnect_TearsDownLiveConnection()
    {
        await using var echo = new EchoServer();
        var engine = new RoutingEngine(Profile.CreateDefault());
        await using var inbound = new Socks5Inbound(engine, AnyLoopback);
        inbound.Start();

        using var c = await ViaLocalSocks(inbound, "127.0.0.1", echo.Port);
        await Echo(c);
        Assert.Single(engine.Tracker.Active).Disconnect();

        var buf = new byte[1];
        var n = await c.GetStream().ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, n);
    }

    [Fact]
    public async Task Transparent_UsesRedirectTable()
    {
        await using var echo = new EchoServer();
        var table = new FakeRedirectTable();
        var engine = new RoutingEngine(Profile.CreateDefault());
        engine.Tracker.Level = LogLevel.Debug;
        var log = new ConcurrentQueue<string>();
        engine.Tracker.Log += (_, m) => log.Enqueue(m);
        await using var inbound = new TransparentInbound(engine, AnyLoopback, table);
        inbound.Start();

        // Pretend the app wanted "127.0.0.1:<echo>" and WinDivert redirected it to us.
        using var c = new TcpClient();
        c.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        table.Map[IRedirectTable.Normalize((IPEndPoint)c.Client.LocalEndPoint!)] =new OriginalDestination(new IPEndPoint(IPAddress.Loopback, echo.Port), Environment.ProcessId);
        await c.ConnectAsync(inbound.LocalEndPoint);

        try { await Echo(c); }
        catch (Exception ex) { Assert.Fail(ex.Message + "\nLOG:\n" + string.Join("\n", log)); }
        var entry = Assert.Single(engine.Tracker.Active);
        Assert.Equal($"127.0.0.1:{echo.Port}", entry.Target);
        Assert.Equal(Environment.ProcessId, entry.ProcessId);

        // #227: the listener holds the redirect while the connection is open and releases it once it closes.
        Assert.Equal(1, table.Holds);
        c.Close();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (table.Holds != 0 && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.Equal(0, table.Holds);
    }


    [Fact]
    public void ProcessLookup_ResolvesOwnPath() =>
        Assert.Equal(Environment.ProcessPath, ProcessLookup.GetProcessPath(Environment.ProcessId), ignoreCase: true);

    private sealed class FakeRedirectTable : IRedirectTable
    {
        public ConcurrentDictionary<IPEndPoint, OriginalDestination> Map { get; } = new();
        public bool TryGetOriginal(IPEndPoint clientEndPoint, out OriginalDestination original) =>
            Map.TryGetValue(clientEndPoint, out original!);

        private int _holds;
        public int Holds => Volatile.Read(ref _holds);

        public IDisposable? Hold(IPEndPoint clientEndPoint)
        {
            Interlocked.Increment(ref _holds);
            return new Released(() => Interlocked.Decrement(ref _holds));
        }

        private sealed class Released(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }
}
