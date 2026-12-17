using System.Net;
using Sluice.Core.Profiles;
using Sluice.Core.Proxy;
using Sluice.Core.Tunnels;

namespace Sluice.Tests;

/// <summary>
/// #369: an SSH tunnel may run several sessions to its server; new connections go to the least loaded one. The
/// sessions here are local SOCKS5 test servers standing in for sing-box's SSH client.
/// </summary>
public class SessionPoolTests
{
    /// <summary>A session that is a local SOCKS5 server.</summary>
    private sealed class FakeSession(string fp) : IBackendSession
    {
        public readonly Socks5TestServer Server = new();
        public bool Alive = true;
        public IPEndPoint? SocksEndPoint => new(IPAddress.Loopback, Server.Port);
        public string Fingerprint => fp;
        public bool IsAlive => Alive;
        public int? ProcessId => null;
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
        public async ValueTask DisposeAsync() { Alive = false; await Server.DisposeAsync(); }
    }

    private static readonly Tunnel Ssh = new() { Id = 7, Type = TunnelType.Ssh, Address = "ssh.example", Port = 22, Username = "alice" };

    private static (TunnelBackends, List<FakeSession>) Backends(Func<int, bool>? refuse = null)
    {
        var made = new List<FakeSession>();
        var b = new TunnelBackends
        {
            VerifyOnStart = false,
            HealthInterval = TimeSpan.Zero,
            ConnectionsBeforeNewSession = 2,
            SessionFactory = (_, fp, _) =>
            {
                lock (made)
                {
                    if (refuse?.Invoke(made.Count + 1) == true) throw new ProxyException("ssh: handshake failed: EOF");
                    var s = new FakeSession(fp);
                    made.Add(s);
                    return Task.FromResult<IBackendSession>(s);
                }
            },
        };
        return (b, made);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
        Assert.True(done());
    }

    [Fact]
    public async Task A_loaded_session_gets_company_and_new_connections_go_to_the_other()
    {
        var (b, made) = Backends();
        await using var _ = b;
        var uses = new List<SessionUse>();
        uses.Add(await b.AcquireAsync(Ssh, default));
        uses.Add(await b.AcquireAsync(Ssh, default));
        Assert.Equal(0, b.ExtraCount(Ssh.Id));                    // under the threshold: one session
        uses.Add(await b.AcquireAsync(Ssh, default));             // 2 open on the first: a second starts
        await WaitFor(() => b.ExtraCount(Ssh.Id) == 1);

        var next = await b.AcquireAsync(Ssh, default);
        Assert.Equal(made[1].Server.Port, next.EndPoint.Port);    // the empty one
        Assert.Equal(made[0].Server.Port, uses[0].EndPoint.Port);
        Assert.Equal(2, made.Count);                              // never more than SshSessions (2)
        foreach (var u in uses) u.Dispose();
        next.Dispose();
    }

    [Fact]
    public async Task Slow_opens_send_new_connections_to_the_faster_session()
    {
        var (b, made) = Backends();
        await using var _ = b;
        var hold = new List<SessionUse>();
        for (var i = 0; i < 3; i++) hold.Add(await b.AcquireAsync(Ssh, default));
        await WaitFor(() => b.ExtraCount(Ssh.Id) == 1);
        foreach (var u in hold) u.Dispose();

        // Both idle now; opens through the first were slow, through the second fast.
        var first = hold[0];
        first.Opened(TimeSpan.FromSeconds(3));
        var probe = await b.AcquireAsync(Ssh, default);
        probe.Opened(TimeSpan.FromMilliseconds(100));
        probe.Dispose();

        for (var i = 0; i < 5; i++)
        {
            using var u = await b.AcquireAsync(Ssh, default);
            Assert.Equal(made[1].Server.Port, u.EndPoint.Port);
        }
    }

    [Fact]
    public async Task A_refused_extra_session_stops_the_pool_growing()
    {
        var (b, made) = Backends(refuse: n => n == 2);
        await using var _ = b;
        var refused = 0;
        b.PoolChanged += (_, _, why) => { if (why == "refused") Interlocked.Increment(ref refused); };
        var uses = new List<SessionUse>();
        for (var i = 0; i < 3; i++) uses.Add(await b.AcquireAsync(Ssh, default));
        await WaitFor(() => Volatile.Read(ref refused) == 1);

        for (var i = 0; i < 5; i++) uses.Add(await b.AcquireAsync(Ssh, default));   // loaded, but no new attempt
        await Task.Delay(200);
        Assert.Equal(1, Volatile.Read(ref refused));
        Assert.Equal(0, b.ExtraCount(Ssh.Id));
        Assert.Single(made);
        Assert.All(uses, u => Assert.Equal(made[0].Server.Port, u.EndPoint.Port));
        foreach (var u in uses) u.Dispose();
    }

    [Fact]
    public async Task An_unused_extra_session_closes()
    {
        var (b, made) = Backends();
        await using var _ = b;
        b.ExtraSessionIdleTime = TimeSpan.FromMilliseconds(200);
        var uses = new List<SessionUse>();
        for (var i = 0; i < 3; i++) uses.Add(await b.AcquireAsync(Ssh, default));
        await WaitFor(() => b.ExtraCount(Ssh.Id) == 1);
        using (await b.AcquireAsync(Ssh, default)) { }            // used once, then nothing open
        foreach (var u in uses) u.Dispose();

        await Task.Delay(400);
        await b.MonitorOnceAsync();
        Assert.Equal(0, b.ExtraCount(Ssh.Id));
        Assert.False(made[1].Alive);
        Assert.True(made[0].Alive);                                // the main session stays
    }

    /// <summary>
    /// #379: a second session closed after failed connections means it hurts on this link: the tunnel keeps to one
    /// session for FailedSessionWait, however loaded, instead of logging in again and again.
    /// </summary>
    [Fact]
    public async Task A_failed_extra_session_keeps_the_tunnel_to_one_for_a_while()
    {
        var (b, made) = Backends();
        await using var _ = b;
        var backedOff = 0;
        b.PoolChanged += (_, _, why) => { if (why == "backed off") Interlocked.Increment(ref backedOff); };
        var uses = new List<SessionUse>();
        for (var i = 0; i < 3; i++) uses.Add(await b.AcquireAsync(Ssh, default));
        await WaitFor(() => b.ExtraCount(Ssh.Id) == 1);

        var extra = await b.AcquireAsync(Ssh, default);
        Assert.Equal(made[1].Server.Port, extra.EndPoint.Port);
        for (var i = 0; i < 3; i++) extra.Failed(TimeSpan.FromSeconds(20));   // 3 opens in a row got no answer
        extra.Dispose();
        await b.MonitorOnceAsync();
        Assert.Equal(1, Volatile.Read(ref backedOff));
        Assert.Equal(0, b.ExtraCount(Ssh.Id));
        Assert.False(made[1].Alive);

        for (var i = 0; i < 6; i++) uses.Add(await b.AcquireAsync(Ssh, default));   // loaded again: still one
        await Task.Delay(200);
        Assert.Equal(2, made.Count);
        Assert.Equal(0, b.ExtraCount(Ssh.Id));
        foreach (var u in uses) u.Dispose();
    }

    /// <summary>After FailedSessionWait the pool may grow again (the link may have changed).</summary>
    [Fact]
    public async Task Backing_off_ends_after_its_wait()
    {
        var (b, made) = Backends();
        await using var _ = b;
        b.FailedSessionWait = TimeSpan.FromMilliseconds(300);
        await b.BackOffAsync(Ssh, "test");
        var uses = new List<SessionUse>();
        for (var i = 0; i < 4; i++) uses.Add(await b.AcquireAsync(Ssh, default));
        await Task.Delay(150);
        Assert.Equal(0, b.ExtraCount(Ssh.Id));                    // backing off
        await Task.Delay(300);
        uses.Add(await b.AcquireAsync(Ssh, default));
        await WaitFor(() => b.ExtraCount(Ssh.Id) == 1);           // grows again
        foreach (var u in uses) u.Dispose();
    }

    [Fact]
    public async Task One_session_setting_keeps_a_single_session()
    {
        var (b, made) = Backends();
        await using var _ = b;
        var one = new Tunnel { Id = 8, Type = TunnelType.Ssh, Address = "ssh.example", Port = 22, Username = "alice" };
        one.Settings["sessions"] = "1";
        var uses = new List<SessionUse>();
        for (var i = 0; i < 6; i++) uses.Add(await b.AcquireAsync(one, default));
        await Task.Delay(200);
        Assert.Single(made);
        foreach (var u in uses) u.Dispose();
    }

    // The connector hands the session use to the connection: closing it frees the session's slot.
    [Fact]
    public async Task Connections_through_the_connector_are_counted_until_closed()
    {
        await using var echo = new EchoServer();
        var (b, made) = Backends();
        await using var _ = b;
        var profile = Profile.CreateDefault();
        var t = new Tunnel { Id = 7, Type = TunnelType.Ssh, Address = "ssh.example", Port = 22, Username = "alice" };
        profile.Tunnels.Add(t);
        var conn = new TunnelConnector(profile, b);

        var c = await conn.ConnectAsync(RuleAction.ViaTunnel(7), "t", "echo.test", echo.Port);
        var pooled = Assert.IsType<PooledTcpClient>(c);
        var s = c.GetStream();
        await s.WriteAsync("ping"u8.ToArray());
        var buf = new byte[4];
        await s.ReadExactlyAsync(buf);
        Assert.Equal("ping"u8.ToArray(), buf);
        c.Dispose();

        // Three more open at once would start a second session only if the first still counted the closed one.
        var open = new List<System.Net.Sockets.TcpClient>();
        for (var i = 0; i < 2; i++) open.Add(await conn.ConnectAsync(RuleAction.ViaTunnel(7), "t", "echo.test", echo.Port));
        await Task.Delay(200);
        Assert.Single(made);
        foreach (var o in open) o.Dispose();
    }
}
