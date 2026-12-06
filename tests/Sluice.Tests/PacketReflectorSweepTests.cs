using System.Buffers.Binary;
using System.Net;
using Sluice.Core.Interception;

namespace Sluice.Tests;

// #227: a redirected flow stays while the relay's connection is open, however long it is idle.
// (The reflector's packet rewriting is tested in Sluice.Tests.Windows; this is the sweep, which is shared logic.)
public class PacketReflectorSweepTests
{
    private const ushort Relay = 40000;
    private static readonly IPAddress Local = IPAddress.Parse("192.0.2.10");
    private static readonly IPAddress Remote = IPAddress.Parse("203.0.113.5");
    private static readonly TimeSpan Everything = TimeSpan.FromSeconds(-1);   // a cutoff in the future: every flow counts as idle

    // The relay sees the app's connection as coming from (remote address, app's port).
    private static readonly IPEndPoint Client = new(Remote, 50000);

    private static byte[] Syn(ushort sport, ushort dport)
    {
        var p = new byte[40];
        p[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), 40);
        p[8] = 64;
        p[9] = 6;
        Local.GetAddressBytes().CopyTo(p, 12);
        Remote.GetAddressBytes().CopyTo(p, 16);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(20), sport);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(22), dport);
        p[32] = 0x50;
        p[33] = 0x02;   // SYN
        return p;
    }

    private static PacketReflector Redirecting() => new(Relay, (_, _) => (true, 1234));

    [Fact]
    public void An_idle_flow_without_an_open_connection_is_swept()
    {
        var r = Redirecting();
        Assert.Equal(PacketReflector.Verdict.Reflected, r.ProcessOutbound(Syn(50000, 22)));
        Assert.Equal(1, r.Sweep(Everything));
        Assert.False(r.TryGetOriginal(Client, out _));
    }

    [Fact]
    public void A_held_flow_survives_the_sweep_until_its_connection_closes()
    {
        var r = Redirecting();
        r.ProcessOutbound(Syn(50000, 22));
        var hold = r.Hold(Client);
        Assert.NotNull(hold);

        Assert.Equal(0, r.Sweep(Everything));                       // idle, but the relay's connection is open
        Assert.True(r.TryGetOriginal(Client, out var orig));
        Assert.Equal(new IPEndPoint(Remote, 22), orig.Destination);

        hold.Dispose();
        hold.Dispose();                                             // a second dispose changes nothing
        Assert.Equal(1, r.Sweep(Everything));
        Assert.Equal(0, r.FlowCount);
    }

    [Fact]
    public void Two_holds_keep_the_flow_until_both_are_released()
    {
        var r = Redirecting();
        r.ProcessOutbound(Syn(50000, 22));
        var a = r.Hold(Client)!;
        var b = r.Hold(Client)!;
        a.Dispose();
        Assert.Equal(0, r.Sweep(Everything));
        b.Dispose();
        Assert.Equal(1, r.Sweep(Everything));
    }

    [Fact]
    public void Holding_an_unknown_or_direct_flow_gives_nothing()
    {
        Assert.Null(Redirecting().Hold(Client));
        var direct = new PacketReflector(Relay, (_, _) => (false, 1234));
        direct.ProcessOutbound(Syn(50000, 22));
        Assert.Null(direct.Hold(Client));
    }
}
