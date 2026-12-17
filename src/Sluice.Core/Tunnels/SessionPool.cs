using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Sluice.Core.Profiles;
using Sluice.Core.Proxy;

namespace Sluice.Core.Tunnels;

/// <summary>
/// One session of a tunnel as placement sees it (#369): how many connections are open through it, how long opening
/// one took lately (peak EWMA: a slow open counts at once, a fast one lowers it gradually), and how much data it moved
/// in the last ~10 s.
/// </summary>
internal sealed class SessionSlot(IBackendSession session, int tunnelId, double peakMs = 0)
{
    private const double DecayMs = 10_000;      // how fast the open time forgets a slow open
    private const long BucketTicks = 5 * TimeSpan.TicksPerSecond;

    public IBackendSession Session { get; } = session;
    public int TunnelId { get; } = tunnelId;
    public int Open;
    public int FailuresInARow;
    public long LastUseTicks = DateTime.UtcNow.Ticks;

    private readonly object _gate = new();
    private double _peakMs = peakMs;
    private long _peakTicks = DateTime.UtcNow.Ticks;
    private long _bucketStart = DateTime.UtcNow.Ticks, _bucketBytes, _previousBytes;

    /// <summary>The open time, fading while nothing new is measured (as Finagle's peak EWMA): a session that once
    /// opened slowly and then got no connections becomes worth trying again instead of staying avoided.</summary>
    public double PeakMs
    {
        get
        {
            lock (_gate)
                return _peakMs * Math.Exp(-(DateTime.UtcNow.Ticks - _peakTicks) / (double)TimeSpan.TicksPerMillisecond / DecayMs);
        }
    }

    /// <summary>An open through this session took <paramref name="took"/> (a failure counts as its timeout).</summary>
    public void Observe(TimeSpan took, bool ok)
    {
        var ms = took.TotalMilliseconds;
        lock (_gate)
        {
            var now = DateTime.UtcNow.Ticks;
            var w = Math.Exp(-(now - _peakTicks) / (double)TimeSpan.TicksPerMillisecond / DecayMs);
            _peakMs = ms > _peakMs ? ms : _peakMs * w + ms * (1 - w);
            _peakTicks = now;
        }
        if (ok) Volatile.Write(ref FailuresInARow, 0);
        else Interlocked.Increment(ref FailuresInARow);
    }

    public void Count(long bytes)
    {
        lock (_gate)
        {
            Roll(DateTime.UtcNow.Ticks);
            _bucketBytes += bytes;
        }
    }

    /// <summary>Bytes moved in the last 5–10 s.</summary>
    public long RecentBytes
    {
        get { lock (_gate) { Roll(DateTime.UtcNow.Ticks); return _bucketBytes + _previousBytes; } }
    }

    private void Roll(long now)
    {
        if (now - _bucketStart < BucketTicks) return;
        _previousBytes = now - _bucketStart < 2 * BucketTicks ? _bucketBytes : 0;
        _bucketBytes = 0;
        _bucketStart = now;
    }

    /// <summary>What a new connection would cost here: lower is better.</summary>
    public double Cost(long bulkBytes) =>
        Math.Max(1, PeakMs) * (Volatile.Read(ref Open) + 1) * (RecentBytes >= bulkBytes ? 4 : 1);

    public SessionUse Use()
    {
        Interlocked.Increment(ref Open);
        Interlocked.Exchange(ref LastUseTicks, DateTime.UtcNow.Ticks);
        return new SessionUse(this);
    }
}

/// <summary>
/// A connection's use of one session (#369): its local SOCKS5 endpoint, and the counts placement needs. Report the
/// open time with <see cref="Opened"/> or <see cref="Failed"/>, count data with <see cref="Count"/>, and dispose it
/// when the connection closes.
/// </summary>
public sealed class SessionUse : IDisposable
{
    private readonly SessionSlot _slot;
    private int _done;

    internal SessionUse(SessionSlot slot) => _slot = slot;

    public IPEndPoint EndPoint => _slot.Session.SocksEndPoint ?? throw new ProxyException("the tunnel session stopped");

    public void Opened(TimeSpan took) => _slot.Observe(took, ok: true);
    public void Failed(TimeSpan took) => _slot.Observe(took, ok: false);
    public void Count(long bytes) => _slot.Count(bytes);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _done, 1) != 0) return;
        Interlocked.Decrement(ref _slot.Open);
        Interlocked.Exchange(ref _slot.LastUseTicks, DateTime.UtcNow.Ticks);
    }
}

/// <summary>A connection to a pooled session's local endpoint: closing it ends its <see cref="SessionUse"/>.</summary>
public sealed class PooledTcpClient(SessionUse use) : TcpClient(use.EndPoint.AddressFamily)
{
    public SessionUse Use { get; } = use;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Use.Dispose();
    }
}

public sealed partial class TunnelBackends
{
    // ------------------------------------------------------------------ several sessions per SSH tunnel (#369)

    private sealed class PoolState
    {
        public int Starting;
        public DateTime CapUntil;
        public int Cap;
    }

    private readonly ConditionalWeakTable<IBackendSession, SessionSlot> _primarySlots = new();
    private readonly ConcurrentDictionary<IBackendSession, SessionSlot> _extras = new();
    private readonly ConcurrentDictionary<int, PoolState> _pools = new();

    /// <summary>
    /// Most sessions per SSH tunnel (1 = one, as before; at most 4). All go to the same server and log in the same
    /// way, so the exit address doesn't change. A tunnel's own setting "sessions" overrides it. On a lossy link every
    /// connection through one SSH session waits whenever one packet is lost (head-of-line blocking); spreading them
    /// over two cuts that wait. Where a second session hurts instead, the pool backs off (<see cref="FailedSessionWait"/>).
    /// </summary>
    public int SshSessions { get; set; } = 2;

    /// <summary>Another session starts only when every running one carries at least this many connections (or a
    /// large transfer).</summary>
    public int ConnectionsBeforeNewSession { get; set; } = 4;

    /// <summary>Data a session moved in the last ~10 s to count as busy with a large transfer.</summary>
    public long BulkBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>An extra session with nothing open for this long is closed.</summary>
    public TimeSpan ExtraSessionIdleTime { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long a server that refused another session isn't asked again.</summary>
    public TimeSpan RefusedSessionWait { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long a tunnel keeps to one session after a second one went wrong: it was closed after failed connections
    /// or lost its connection, or real connections got no answer and a check failed while it was open (#379). Live on a
    /// phone's hotspot a second login made new channels through both sessions hang; on a good link it helps.
    /// </summary>
    public TimeSpan FailedSessionWait { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Keep <paramref name="t"/> to one session for <see cref="FailedSessionWait"/> and close its extra sessions now.
    /// </summary>
    internal async Task BackOffAsync(Tunnel t, string why)
    {
        var pool = _pools.GetOrAdd(t.Id, _ => new PoolState());
        pool.Cap = 1;
        pool.CapUntil = DateTime.UtcNow + FailedSessionWait;
        var closed = 0;
        foreach (var (s, slot) in _extras)
            if (slot.TunnelId == t.Id && _extras.TryRemove(s, out _)) { await s.DisposeAsync(); closed++; }
        Log($"{t.Type.DisplayName()} {t}: {why}; using one session for {FailedSessionWait.TotalMinutes:F0} min" +
            (closed > 0 ? $" (closed {closed} extra)" : ""));
        PoolChanged?.Invoke(t, 1, "backed off");
    }

    /// <summary>A session raised (tunnel, sessions now, why); for logs and tests.</summary>
    internal event Action<Tunnel, int, string>? PoolChanged;

    internal int SessionsFor(Tunnel t)
    {
        if (t.Type != TunnelType.Ssh) return 1;
        var n = t.Settings.TryGetValue("sessions", out var v) && int.TryParse(v, out var own) ? own : SshSessions;
        return Math.Clamp(n, 1, 4);
    }

    internal int ExtraCount(int tunnelId) => _extras.Values.Count(x => x.TunnelId == tunnelId);

    /// <summary>
    /// A session of <paramref name="t"/> for one new connection, chosen by cost (power of two choices, as Finagle,
    /// Linkerd and Envoy balance: two sessions at random, the cheaper wins; cost = recent open time × (open
    /// connections + 1), four times that while it moves a large transfer). May start another session in the
    /// background when all are loaded; this connection doesn't wait for it.
    /// </summary>
    public async Task<SessionUse> AcquireAsync(Tunnel t, CancellationToken ct)
    {
        await GetLocalSocksAsync(t, ct);   // the main session: started, checked and restarted as before
        if (!_sessions.TryGetValue(t.Id, out var main) || main.SocksEndPoint is null)
            throw new ProxyException($"Tunnel \"{t}\" is not running");
        var first = _primarySlots.GetValue(main, s => new SessionSlot(s, t.Id));
        var max = SessionsFor(t);
        if (max <= 1) return first.Use();

        var fp = main.Fingerprint;
        var slots = new List<SessionSlot> { first };
        slots.AddRange(_extras.Values.Where(x => x.TunnelId == t.Id && x.Session.IsAlive && x.Session.Fingerprint == fp &&
                                                 x.Session.SocksEndPoint is not null));
        MaybeGrow(t, slots, max);
        return Pick(slots).Use();
    }

    private SessionSlot Pick(List<SessionSlot> slots)
    {
        if (slots.Count == 1) return slots[0];
        SessionSlot a, b;
        if (slots.Count == 2) (a, b) = (slots[0], slots[1]);
        else
        {
            var i = Random.Shared.Next(slots.Count);
            var j = Random.Shared.Next(slots.Count - 1);
            if (j >= i) j++;
            (a, b) = (slots[i], slots[j]);
        }
        double ca = a.Cost(BulkBytes), cb = b.Cost(BulkBytes);
        if (ca != cb) return ca < cb ? a : b;
        return Volatile.Read(ref a.Open) <= Volatile.Read(ref b.Open) ? a : b;
    }

    private void MaybeGrow(Tunnel t, List<SessionSlot> slots, int max)
    {
        var pool = _pools.GetOrAdd(t.Id, _ => new PoolState());
        var cap = DateTime.UtcNow < pool.CapUntil ? Math.Min(max, pool.Cap) : max;
        if (slots.Count >= cap || _cts.IsCancellationRequested) return;
        if (!slots.All(s => Volatile.Read(ref s.Open) >= ConnectionsBeforeNewSession || s.RecentBytes >= BulkBytes)) return;
        if (Interlocked.CompareExchange(ref pool.Starting, 1, 0) != 0) return;
        var why = slots.All(s => s.RecentBytes >= BulkBytes) ? "a large transfer" : $"{slots.Sum(s => Volatile.Read(ref s.Open))} connections";
        var count = slots.Count;
        var fp = slots[0].Session.Fingerprint;
        var peak = slots.Average(s => s.PeakMs);
        _ = Task.Run(async () =>
        {
            try
            {
                var s = await StartSessionAsync(t, fp, _cts.Token);
                if (VerifyOnStart && !await ProbeSessionAsync(t, s, _cts.Token, ProbeTimeoutMax))
                {
                    await s.DisposeAsync();
                    throw new ProxyException("it started but no test connection through it worked");
                }
                _extras[s] = new SessionSlot(s, t.Id, peak);
                Log($"{t.Type.DisplayName()} {t}: session {count + 1} of {max} started ({why} on {(count == 1 ? "the first" : $"the other {count}")}); new connections go to the least loaded");
                PoolChanged?.Invoke(t, count + 1, why);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
            catch (Exception ex)
            {
                // Often the server's limit (MaxStartups / MaxSessions); don't ask it again for a while.
                pool.Cap = count;
                pool.CapUntil = DateTime.UtcNow + RefusedSessionWait;
                Log($"{t.Type.DisplayName()} {t}: another session could not start ({ex.Message}); using {count} for {RefusedSessionWait.TotalMinutes:F0} min");
                PoolChanged?.Invoke(t, count, "refused");
            }
            finally { Interlocked.Exchange(ref pool.Starting, 0); }
        });
    }

    /// <summary>Monitor pass for extra sessions: close dead, idle or failing ones; drain them when the main session is
    /// gone or the tunnel changed.</summary>
    private async Task MonitorExtrasAsync(DateTime now)
    {
        foreach (var (s, slot) in _extras)
        {
            _tunnels.TryGetValue(slot.TunnelId, out var t);
            _sessions.TryGetValue(slot.TunnelId, out var main);
            var open = Volatile.Read(ref slot.Open);
            string? why = null;
            var drain = false;
            if (!s.IsAlive) why = "connection lost";
            else if (t is null || !t.Enabled || main is null || main.Fingerprint != s.Fingerprint)
            {
                why = "the tunnel restarted or changed";
                drain = open > 0;
            }
            else if (Volatile.Read(ref slot.FailuresInARow) >= 3)
            {
                why = "3 connections in a row failed through it";
                drain = open > 0;
            }
            else if (open == 0 && now - new DateTime(Interlocked.Read(ref slot.LastUseTicks), DateTimeKind.Utc) > ExtraSessionIdleTime)
                why = $"unused for {ExtraSessionIdleTime.TotalMinutes:F0} min";
            if (why is null || !_extras.TryRemove(s, out _)) continue;
            if (drain && DrainTime > TimeSpan.Zero) _draining[s] = (slot.TunnelId, now + DrainTime);
            else await s.DisposeAsync();
            if (t is not null) Log($"{t.Type.DisplayName()} {t}: extra session closed ({why})");
            // A second session that failed or died: on this link it hurts more than it helps (#379).
            if (t is not null && (why == "connection lost" || why.StartsWith("3 connections")))
                await BackOffAsync(t, $"a second session {(why == "connection lost" ? "lost its connection" : "failed")}");
        }
    }

    private async Task CloseExtrasAsync(Func<SessionSlot, bool> which)
    {
        foreach (var (s, slot) in _extras)
            if (which(slot) && _extras.TryRemove(s, out _)) await s.DisposeAsync();
    }
}
