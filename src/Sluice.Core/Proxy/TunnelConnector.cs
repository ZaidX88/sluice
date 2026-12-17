using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Sluice.Core.Profiles;

namespace Sluice.Core.Proxy;

public sealed class ConnectionBlockedException(string rule) : IOException($"Blocked by rule '{rule}'");

/// <summary>
/// Opens an outgoing TCP connection to host:port according to a rule action:
/// direct, a single tunnel, or a chain (simple / redundancy / load balancing).
/// Encrypted tunnels (SSH, …) are run by <see cref="Tunnels.TunnelBackends"/> and reached through
/// their local SOCKS5 endpoint.
/// </summary>
public sealed class TunnelConnector(Profile profile, Tunnels.TunnelBackends? backends = null)
{
    private readonly ConcurrentDictionary<int, DateTime> _failedUntil = new();
    private readonly ConcurrentDictionary<int, int> _pidAffinity = new();
    private readonly ConcurrentDictionary<int, RecentTimes> _openTimes = new();
    private readonly ConcurrentDictionary<int, DateTime> _slowUntil = new();

    public TimeSpan DirectConnectTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Redundancy chains: how long an open may take before the next tunnel is tried too, until the tunnel
    /// has enough recent open times to judge (the chain's timeout is always the ceiling).</summary>
    public TimeSpan RaceFallback { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Redundancy chains: the next tunnel is never tried sooner than this. Opens through a tunnel vary little
    /// (about one round trip), so their 95th percentile is barely above the usual time and ordinary jitter passed it:
    /// a live test with 0.3 s raced 13 times a run, through tunnels sharing one link, and was slower (#371).</summary>
    public TimeSpan RaceMin { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>A redundancy chain also tried its next tunnel because the current one was slow: chain name, the slow
    /// tunnel, the next tunnel, how long the slow one had taken.</summary>
    public event Action<string, Tunnel, Tunnel, TimeSpan>? Raced;

    /// <summary>A redundancy chain's slow tunnel lost the race: chain name, the slow tunnel, the winner, and how long
    /// the slow one now goes last (the chain's recheck time).</summary>
    public event Action<string, Tunnel, Tunnel, TimeSpan>? Outraced;

    /// <summary>
    /// Resolves hostnames Sluice itself connects to (direct targets, proxy addresses).
    /// Null = the OS resolver. While DNS faking is active this must bypass the OS cache.
    /// </summary>
    public Func<string, CancellationToken, Task<IPAddress[]>>? Resolver { get; set; }

    public async Task<TcpClient> ConnectAsync(RuleAction action, string ruleName, string host, int port,
        int processId = 0, CancellationToken ct = default)
    {
        switch (action.Type)
        {
            case RuleActionType.Block:
                throw new ConnectionBlockedException(ruleName);

            case RuleActionType.Direct:
                return await OpenTcpAsync(host, port, DirectConnectTimeout, ct);

            case RuleActionType.Tunnel:
                var proxy = profile.FindTunnel(action.TargetId ?? -1)
                            ?? throw new InvalidOperationException($"Rule '{ruleName}' references missing tunnel {action.TargetId}");
                // Turned off: fail rather than send the traffic out directly.
                if (!proxy.Enabled) throw new ProxyException($"Tunnel \"{proxy}\" is turned off");
                return await ThroughHopsAsync([proxy], host, port, DirectConnectTimeout, ct);

            case RuleActionType.Chain:
                var chain = profile.FindChain(action.TargetId ?? -1)
                            ?? throw new InvalidOperationException($"Rule '{ruleName}' references missing chain {action.TargetId}");
                return await ThroughChainAsync(chain, host, port, processId, ct);

            default:
                throw new NotSupportedException(action.Type.ToString());
        }
    }

    private async Task<TcpClient> ThroughChainAsync(TunnelChain chain, string host, int port, int pid, CancellationToken ct)
    {
        var hops = chain.Hops.Where(h => h.Enabled)
            .Select(h => profile.FindTunnel(h.TunnelId))
            .OfType<Tunnel>()
            .Where(t => t.Enabled)
            .ToList();
        if (hops.Count == 0) throw new ProxyException($"Chain '{chain.Name}' has no tunnels turned on");

        switch (chain.Type)
        {
            case ChainType.Simple:
                return await ThroughHopsAsync(hops, host, port, DirectConnectTimeout, ct);

            case ChainType.Redundancy:
                return await RedundancyAsync(chain, hops, host, port, ct);

            case ChainType.LoadBalancing:
            {
                Tunnel pick;
                if (chain.LoadBalanceSamePerPid && pid != 0 &&
                    _pidAffinity.TryGetValue(pid, out var id) && hops.FirstOrDefault(h => h.Id == id) is { } sticky)
                    pick = sticky;
                else
                {
                    pick = hops[Random.Shared.Next(hops.Count)];
                    if (chain.LoadBalanceSamePerPid && pid != 0) _pidAffinity[pid] = pick.Id;
                }
                return await ThroughHopsAsync([pick], host, port, DirectConnectTimeout, ct);
            }

            default:
                throw new NotSupportedException(chain.Type.ToString());
        }
    }

    /// <summary>
    /// Tries the chain's tunnels in order, each for at most the chain's timeout. When the one being tried takes longer
    /// than it usually does (about its 95th percentile, see <see cref="RecentTimes"/>), the next tunnel is tried too and
    /// the first connection that opens is used (#371): one slow tunnel no longer holds every connection for the full
    /// timeout. At most one extra attempt per connection; opening twice is safe, since no app data was sent yet. The
    /// slower attempt is left to finish (so a tunnel session it is starting isn't cut off) and its connection closed.
    /// A tunnel that lost a race goes last for the chain's recheck time, as a failed one is skipped for it.
    /// </summary>
    private async Task<TcpClient> RedundancyAsync(TunnelChain chain, List<Tunnel> hops, string host, int port,
        CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, chain.RedundancyTimeoutSeconds));
        var recheck = TimeSpan.FromSeconds(Math.Max(1, chain.RedundancyRecheckSeconds));
        var errors = new List<string>();
        var now = DateTime.UtcNow;
        // Failed tunnels are skipped; ones that recently lost a race go last (still tried if the others fail).
        var queue = new Queue<Tunnel>(hops
            .Where(p => !(_failedUntil.TryGetValue(p.Id, out var until) && until > now))
            .OrderBy(p => _slowUntil.TryGetValue(p.Id, out var until) && until > now));   // stable: keeps chain order
        var running = new Dictionary<Task<TcpClient>, (Tunnel Tunnel, long Started)>();
        using var timers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var raced = false;
        Tunnel? outraced = null;   // the tunnel that was slow when the next one was started
        try
        {
            while (true)
            {
                if (running.Count == 0)
                {
                    if (!queue.TryDequeue(out var p)) break;
                    running[ThroughHopsAsync([p], host, port, timeout, ct)] = (p, Stopwatch.GetTimestamp());
                }
                Task? timer = null;
                if (!raced && running.Count == 1 && queue.Count > 0)
                {
                    var (first, started) = running.Values.First();
                    var left = OpenTimes(first.Id).HedgeAfter(RaceFallback, RaceMin, timeout) - Stopwatch.GetElapsedTime(started);
                    timer = left > TimeSpan.Zero ? Task.Delay(left, timers.Token) : Task.CompletedTask;
                }
                var done = timer is null ? await Task.WhenAny(running.Keys) : await Task.WhenAny([.. running.Keys, timer]);
                if (done == timer)
                {
                    ct.ThrowIfCancellationRequested();
                    raced = true;
                    var slow = running.Values.First();
                    outraced = slow.Tunnel;
                    var next = queue.Dequeue();
                    Raced?.Invoke(chain.Name, slow.Tunnel, next, Stopwatch.GetElapsedTime(slow.Started));
                    running[ThroughHopsAsync([next], host, port, timeout, ct)] = (next, Stopwatch.GetTimestamp());
                    continue;
                }
                var task = (Task<TcpClient>)done;
                var (tunnel, began) = running[task];
                running.Remove(task);
                try
                {
                    var c = await task;
                    OpenTimes(tunnel.Id).Add(Stopwatch.GetElapsedTime(began));
                    _failedUntil.TryRemove(tunnel.Id, out _);
                    _slowUntil.TryRemove(tunnel.Id, out _);
                    // The slow one lost while still opening: later connections start with the winner (as after a
                    // failure), or every one of them would wait for the race and some would stay on the slow tunnel.
                    if (outraced is not null && outraced.Id != tunnel.Id && running.Values.Any(v => v.Tunnel.Id == outraced.Id))
                    {
                        _slowUntil[outraced.Id] = DateTime.UtcNow + recheck;
                        Outraced?.Invoke(chain.Name, outraced, tunnel, recheck);
                    }
                    return c;
                }
                catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
                {
                    _failedUntil[tunnel.Id] = DateTime.UtcNow + recheck;
                    errors.Add($"{tunnel}: {ex.Message}");
                }
            }
        }
        finally
        {
            timers.Cancel();
            // The attempt that lost: close its connection once it opens; its failure no longer matters.
            foreach (var lost in running.Keys)
                _ = lost.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; },
                    TaskScheduler.Default);
        }
        if (chain.RedundancyDirectFallback)
            return await OpenTcpAsync(host, port, DirectConnectTimeout, ct);
        throw new ProxyException($"All tunnels in chain '{chain.Name}' failed: {string.Join("; ", errors)}");
    }

    private RecentTimes OpenTimes(int tunnelId) => _openTimes.GetOrAdd(tunnelId, _ => new RecentTimes());

    /// <summary>
    /// Replaces an encrypted first hop by the local SOCKS5 endpoint of one of its running sessions (an SSH tunnel may
    /// have several, #369; the use says which, and is counted while the connection is open).
    /// (Later hops would need the session's transport to run through the earlier hops; not supported yet.)
    /// </summary>
    private async Task<(IReadOnlyList<Tunnel> Hops, Tunnels.SessionUse? Use)> ResolveBackendHopsAsync(
        IReadOnlyList<Tunnel> hops, CancellationToken ct)
    {
        for (var i = 1; i < hops.Count; i++)
            if (Tunnels.TunnelBackends.Handles(hops[i].Type))
                throw new ProxyException($"{hops[i].Type.DisplayName()} tunnel \"{hops[i]}\" can only be the first hop of a chain");
        if (!Tunnels.TunnelBackends.Handles(hops[0].Type)) return (hops, null);
        if (backends is null) throw new ProxyException($"{hops[0].Type.DisplayName()} tunnels are not available here");
        var use = await backends.AcquireAsync(hops[0], ct);
        var t = hops[0];
        var ep = use.EndPoint;
        var local = new Tunnel { Id = t.Id, Type = TunnelType.Socks5, Address = ep.Address.ToString(), Port = ep.Port, Label = t.Label ?? t.ToString() };
        return ([local, .. hops.Skip(1)], use);
    }

    /// <summary>Connect to hops[0], then tunnel hop-by-hop, finally to host:port.</summary>
    private async Task<TcpClient> ThroughHopsAsync(IReadOnlyList<Tunnel> hops, string host, int port,
        TimeSpan timeout, CancellationToken ct)
    {
        // An encrypted first hop runs as a local session; failures that point at it are reported so it is checked now.
        var session = Tunnels.TunnelBackends.Handles(hops[0].Type) ? hops[0] : null;
        (hops, var use) = await ResolveBackendHopsAsync(hops, ct);
        var started = Stopwatch.GetTimestamp();
        TcpClient client;
        try
        {
            client = use is null ? await OpenTcpAsync(hops[0].Address, hops[0].Port, timeout, ct) : await OpenPooledAsync(use, timeout, ct);
        }
        catch (Exception ex) when (session is not null && ex is SocketException or TimeoutException)
        {
            use?.Failed(timeout);
            use?.Dispose();
            backends?.ReportProblem(session.Id, "its local endpoint did not accept a connection");
            throw;
        }
        catch
        {
            use?.Dispose();
            throw;
        }
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var stream = client.GetStream();
            for (var i = 0; i < hops.Count; i++)
            {
                var (nextHost, nextPort) = i + 1 < hops.Count ? (hops[i + 1].Address, hops[i + 1].Port) : (host, port);
                await ProxyHandshake.ConnectAsync(stream, hops[i], nextHost, nextPort, cts.Token);
            }
            use?.Opened(Stopwatch.GetElapsedTime(started));
            if (session is not null) backends?.NoteOpened(session.Id);   // the tunnel opens new connections: it works
            return client;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            use?.Failed(timeout);
            use?.Dispose();
            if (session is not null)
            {
                backends?.ReportProblem(session.Id, $"a connection to {host}:{port} got no answer within {timeout.TotalSeconds:F0} s", host);
                throw new TimeoutException($"{session.Type.DisplayName()} tunnel {session} did not answer within {timeout.TotalSeconds:F0} s (checking it now)");
            }
            throw new TimeoutException($"Tunnel handshake timed out via {hops[0]}");
        }
        catch (ProxyException)
        {
            // The tunnel answered (the target refused or can't be reached from its server): the session works.
            client.Dispose();
            use?.Opened(Stopwatch.GetElapsedTime(started));
            if (session is not null) backends?.NoteOpened(session.Id);
            use?.Dispose();
            throw;
        }
        catch
        {
            client.Dispose();
            use?.Dispose();
            throw;
        }
    }

    /// <summary>Connects to a session's local endpoint; the connection carries the use, which ends when it closes.</summary>
    private static async Task<TcpClient> OpenPooledAsync(Tunnels.SessionUse use, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var client = new Tunnels.PooledTcpClient(use) { NoDelay = true };
        try
        {
            await client.ConnectAsync(use.EndPoint, cts.Token);
            return client;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"Connection to {use.EndPoint} timed out");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<TcpClient> OpenTcpAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        IPAddress[] addrs;
        if (IPAddress.TryParse(host, out var literal)) addrs = [literal];
        else
        {
            // Sluice's resolver or the OS's: a timeout is a TimeoutException either way, so SOCKS5 clients get
            // "TTL expired" (6), not "general failure" (#233).
            try { addrs = await (Resolver?.Invoke(host, cts.Token) ?? System.Net.Dns.GetHostAddressesAsync(host, cts.Token)); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Resolving {host} timed out");
            }
        }

        try
        {
            return await HappyEyeballs.ConnectAsync(addrs, port, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Connection to {host}:{port} timed out");
        }
    }
}
