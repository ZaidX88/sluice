using System.Collections.Concurrent;
using System.Net;
using Sluice.Core.Inbound;

namespace Sluice.Core.Interception;

/// <summary>
/// Redirects chosen outbound TCP flows to a local relay port by "reflection":
///
///   app  L:a → R:r            becomes   R:a → L:relay   (reinjected inbound)
///   relay L:relay → R:a       becomes   R:r → L:a       (reinjected inbound)
///
/// The relay therefore sees a client at R:a, and the app believes it is talking to R:r.
/// The flow is keyed by (R, a); its original destination port r is remembered here.
/// Pure packet logic: no WinDivert calls, so it is unit-testable.
/// </summary>
public sealed class PacketReflector : IRedirectTable
{
    /// <summary>
    /// <see cref="Pass"/>: send unchanged. <see cref="Reflected"/>: rewritten, send as inbound.
    /// <see cref="Defer"/>: the first SYN of a new flow when <see cref="DeferDecisions"/> is on; the caller keeps a copy
    /// and later calls <see cref="CompleteDeferred"/> off the packet thread. <see cref="Drop"/>: a repeated SYN while
    /// that decision is still pending (the app retransmits it).
    /// </summary>
    public enum Verdict { Pass, Reflected, Defer, Drop }

    private sealed class Flow
    {
        public required IPEndPoint Original { get; init; }
        public required int ProcessId { get; init; }
        public required bool Redirect { get; init; }
        public long LastSeenTicks;
        public int Holds;   // open relay connections on this flow (#227): Sweep keeps it while any are open
    }

    private readonly ConcurrentDictionary<IPEndPoint, Flow> _flows = new();
    private readonly Func<IPEndPoint, IPEndPoint, (bool Redirect, int Pid)> _decide;

    public ushort RelayPort { get; }

    /// <param name="relayPort">Port of the transparent listener (bound to the wildcard address).</param>
    /// <param name="decide">Called on the SYN of each new flow with (local, remote); returns whether to redirect, and the owning PID.</param>
    public PacketReflector(ushort relayPort, Func<IPEndPoint, IPEndPoint, (bool Redirect, int Pid)> decide)
    {
        RelayPort = relayPort;
        _decide = decide;
    }

    private readonly ConcurrentDictionary<IPEndPoint, long> _pending = new();

    // A decision still pending after this long was lost (should not happen): let a retransmitted SYN try again.
    private static readonly long PendingTimeout = TimeSpan.FromSeconds(5).Ticks;

    private bool TryMarkPending(IPEndPoint key)
    {
        var now = DateTime.UtcNow.Ticks;
        if (_pending.TryAdd(key, now)) return true;
        return _pending.TryGetValue(key, out var since) && now - since > PendingTimeout && _pending.TryUpdate(key, now, since);
    }

    public int FlowCount => _flows.Count;

    /// <summary>Flows whose first SYN waits for a decision (see <see cref="DeferDecisions"/>).</summary>
    public int PendingCount => _pending.Count;

    /// <summary>
    /// When true, the decision for a new flow (process lookup, rules) is not made on the packet thread:
    /// <see cref="ProcessOutbound"/> returns <see cref="Verdict.Defer"/> for its first SYN. A slow decision then
    /// holds up only that connection instead of every packet on the machine.
    /// </summary>
    public bool DeferDecisions { get; init; }

    /// <summary>Inspect one outbound packet, rewriting it in place when it belongs to a redirected flow.</summary>
    public Verdict ProcessOutbound(Span<byte> packet) => Process(packet, deciding: false);

    /// <summary>Decide a SYN that <see cref="ProcessOutbound"/> deferred, then rewrite it like any other packet.</summary>
    public Verdict CompleteDeferred(Span<byte> packet) => Process(packet, deciding: true);

    private Verdict Process(Span<byte> packet, bool deciding)
    {
        var tcp = new TcpPacket(packet);
        if (!tcp.IsValid) return Verdict.Pass;

        // Relay → app: source port is the relay; destination is (R, a).
        if (tcp.SrcPort == RelayPort)
        {
            var key = new IPEndPoint(tcp.DstAddr, tcp.DstPort);
            if (!_flows.TryGetValue(key, out var f) || !f.Redirect) return Verdict.Pass;
            Touch(f);
            tcp.SrcPort = (ushort)f.Original.Port;
            tcp.SwapAddresses();
            return Verdict.Reflected;
        }

        // App → remote.
        var remote = new IPEndPoint(tcp.DstAddr, tcp.DstPort);
        var flowKey = new IPEndPoint(tcp.DstAddr, tcp.SrcPort);
        _flows.TryGetValue(flowKey, out var flow);

        if (tcp.Syn && !tcp.Ack && (deciding || flow is null || flow.Original.Port != remote.Port || IsStale(flow)))
        {
            if (DeferDecisions && !deciding) return TryMarkPending(flowKey) ? Verdict.Defer : Verdict.Drop;
            try
            {
                var (redirect, pid) = _decide(new IPEndPoint(tcp.SrcAddr, tcp.SrcPort), remote);
                flow = new Flow { Original = remote, ProcessId = pid, Redirect = redirect, LastSeenTicks = DateTime.UtcNow.Ticks };
                _flows[flowKey] = flow;
            }
            finally
            {
                if (deciding) _pending.TryRemove(flowKey, out _);
            }
        }

        if (flow is null || !flow.Redirect || flow.Original.Port != remote.Port) return Verdict.Pass;

        Touch(flow);
        tcp.DstPort = RelayPort;
        tcp.SwapAddresses();
        return Verdict.Reflected;
    }

    /// <summary>Lookup used by the transparent listener: client endpoint is (R, a).</summary>
    public bool TryGetOriginal(IPEndPoint clientEndPoint, out OriginalDestination original)
    {
        if (_flows.TryGetValue(IRedirectTable.Normalize(clientEndPoint), out var f) && f.Redirect)
        {
            original = new OriginalDestination(f.Original, f.ProcessId);
            return true;
        }
        original = null!;
        return false;
    }

    /// <summary>
    /// Keeps a redirected flow while the relay serves its connection: an idle connection (an SSH session without
    /// keepalive, a pooled database connection) sends no packets, so <see cref="Sweep"/> would otherwise drop the flow
    /// and the app's next segment would go to the real server, which answers RST (#227).
    /// </summary>
    public IDisposable? Hold(IPEndPoint clientEndPoint)
    {
        if (!_flows.TryGetValue(IRedirectTable.Normalize(clientEndPoint), out var f) || !f.Redirect) return null;
        Interlocked.Increment(ref f.Holds);
        return new Release(f);
    }

    private sealed class Release(Flow flow) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            Touch(flow);   // the closing FIN/ACK exchange still needs the flow; Sweep drops it once that is idle
            Interlocked.Decrement(ref flow.Holds);
        }
    }

    /// <summary>Remote addresses of the redirected flows still in the table (to keep their later packets captured).</summary>
    public HashSet<IPAddress> RedirectedRemotes()
    {
        var set = new HashSet<IPAddress>();
        foreach (var (_, f) in _flows)
            if (f.Redirect) set.Add(f.Original.Address);
        return set;
    }

    /// <summary>Drop flows idle for longer than <paramref name="idle"/>, except those whose relay connection is still
    /// open (<see cref="Hold"/>).</summary>
    public int Sweep(TimeSpan idle)
    {
        var cutoff = DateTime.UtcNow.Ticks - idle.Ticks;
        var removed = 0;
        foreach (var (k, f) in _flows)
            if (Volatile.Read(ref f.Holds) == 0 && Interlocked.Read(ref f.LastSeenTicks) < cutoff && _flows.TryRemove(k, out _))
                removed++;
        return removed;
    }

    private static void Touch(Flow f) => Interlocked.Exchange(ref f.LastSeenTicks, DateTime.UtcNow.Ticks);

    // A fresh SYN on a key whose flow saw no traffic for a while is a new connection (port reuse).
    private static bool IsStale(Flow f) =>
        DateTime.UtcNow.Ticks - Interlocked.Read(ref f.LastSeenTicks) > TimeSpan.FromSeconds(30).Ticks;
}
