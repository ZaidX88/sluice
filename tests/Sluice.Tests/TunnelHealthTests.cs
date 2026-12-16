using System.Net;
using Sluice.Core.Proxy;
using Sluice.Core.Tunnels;

namespace Sluice.Tests;

/// <summary>Health-check rules for weak links (#362) that need no tunnel helper. Live cases are in SingBoxTests.</summary>
public class TunnelHealthTests
{
    [Fact]
    public void Check_timeout_grows_with_the_link_but_stays_within_its_limits()
    {
        var min = TimeSpan.FromSeconds(6);
        var max = TimeSpan.FromSeconds(30);
        Assert.Equal(min, TunnelBackends.ProbeTimeoutFor(0, min, max));          // nothing measured yet
        Assert.Equal(min, TunnelBackends.ProbeTimeoutFor(200, min, max));        // fast link: the floor
        Assert.Equal(TimeSpan.FromSeconds(16), TunnelBackends.ProbeTimeoutFor(2000, min, max));   // 4 x 2 s per target
        Assert.Equal(max, TunnelBackends.ProbeTimeoutFor(10_000, min, max));     // very slow: the ceiling
        Assert.Equal(min, TunnelBackends.ProbeTimeoutFor(10_000, min, TimeSpan.FromSeconds(2)));  // max below min
    }

    [Theory]
    [InlineData("SSH authentication failed: wrong username, password or key", true)]
    [InlineData("SSH authentication failed for alice: ssh: unable to authenticate, attempted methods [none password]", true)]
    [InlineData("SSH host key changed! Expected AA but the server presented BB.", true)]
    [InlineData("the tunnel started but no test connection through it worked", false)]
    [InlineData("DNS server 192.0.2.1 did not answer for ssh.example", false)]
    [InlineData("SSH connection failed: Connection has timed out.", false)]
    [InlineData("SSH connection failed: ssh: handshake failed: EOF", false)]
    public void Only_a_refused_login_stops_the_retries(string error, bool refused) =>
        Assert.Equal(refused, TunnelBackends.IsRefusedLogin(error));

    [Fact]
    public async Task A_failed_server_lookup_uses_the_last_good_address()
    {
        var fail = false;
        var log = new List<string>();
        await using var b = new TunnelBackends(m => { lock (log) log.Add(m); })
        {
            HealthInterval = TimeSpan.Zero,
            Resolver = (host, _) => fail
                ? throw new ProxyException($"DNS server 192.0.2.1 did not answer for {host}")
                : Task.FromResult(new[] { IPAddress.Parse("203.0.113.7") }),
        };

        Assert.Equal([IPAddress.Parse("203.0.113.7")], await b.ResolveServerAsync("ssh.example", default));
        fail = true;
        Assert.Equal([IPAddress.Parse("203.0.113.7")], await b.ResolveServerAsync("ssh.example", default));
        lock (log) Assert.Contains(log, m => m.Contains("using its last known address"));

        // A name never resolved has nothing to fall back on: the lookup's error stands.
        await Assert.ThrowsAsync<ProxyException>(() => b.ResolveServerAsync("other.example", default));
        // An address needs no lookup at all.
        Assert.Equal([IPAddress.Parse("198.51.100.4")], await b.ResolveServerAsync("198.51.100.4", default));
    }
}
