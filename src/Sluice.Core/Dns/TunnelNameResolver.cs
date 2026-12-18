using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using Sluice.Core.Proxy;

namespace Sluice.Core.Dns;

/// <summary>
/// Looks up names for tunnelled connections with DNS-over-HTTPS servers (RFC 8484), asked through the connection's
/// own tunnel or chain, so the tunnel gets an address instead of a name its server may not be able to resolve (#363).
/// A name the servers don't know (NXDOMAIN, no A record), an error or a timeout gives null: the caller then sends the
/// name as before, so names only the tunnel server's network knows keep working.
/// Built for slow links (#368): connections are kept (HTTP/2 when offered, so lookups share one), answers are kept for
/// their TTL and an expired one is used at once while it is refreshed, a caller waits only so long, and one failed
/// lookup never cancels another.
/// </summary>
public sealed class TunnelNameResolver : IDisposable
{
    /// <summary>Opens a TCP connection to host:port through one route (tunnel or chain).</summary>
    public delegate Task<Stream> Opener(string host, int port, CancellationToken ct);

    private sealed record Entry(IPAddress? Addr, DateTime Until, DateTime StaleUntil);

    private readonly ConcurrentDictionary<(string Url, string Name), Entry> _cache = new();
    private readonly ConcurrentDictionary<(string Url, string Name, string Route), Lazy<Task<Outcome>>> _inFlight = new();
    private readonly ConcurrentDictionary<(string Url, string Route), HttpClient> _clients = new();
    private readonly ConcurrentDictionary<(string Url, string Route), (DateTime Until, bool TimedOut, int Count)> _failedUntil = new();
    // Servers that answered through a route since they last failed there, and since when an unanswered lookup is running.
    private readonly ConcurrentDictionary<(string Url, string Route), bool> _proven = new();
    private readonly ConcurrentDictionary<(string Url, string Route), long> _pendingSince = new();
    private readonly ConcurrentDictionary<string, RecentTimes> _answerTimes = new();
    private int _dirty;
    private volatile bool _disposed;

    /// <summary>What one server said: <see cref="Answered"/> false = it failed or is being skipped;
    /// <see cref="TimedOut"/> = it didn't answer in time (the route is slow, so the next server isn't asked).</summary>
    private readonly record struct Outcome(bool Answered, IPAddress? Addr, bool TimedOut = false);

    /// <summary>Longest wait for one server's answer; past it the name is sent as is (the next server isn't asked).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);   // a TLS handshake through a slow SSH link needs it

    /// <summary>The longest an answer is used as fresh; a shorter TTL in the answer wins.</summary>
    public TimeSpan CacheTime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long past its expiry an address is still used at once while a fresh one is asked for.</summary>
    public TimeSpan StaleTime { get; set; } = TimeSpan.FromDays(1);

    /// <summary>How long "not found" is remembered, so internal names go to the tunnel at once.</summary>
    public TimeSpan NotFoundCacheTime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Most names kept; past it, expired entries go first, then the whole cache.</summary>
    public int MaxCacheEntries { get; set; } = 5000;

    /// <summary>How long a kept connection may sit unused before it is closed.</summary>
    public TimeSpan ConnectionIdleTime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Certificate check; null = the system's. Only tests replace it.</summary>
    internal RemoteCertificateValidationCallback? CertificateCheck { get; set; }

    /// <summary>How long a server that failed through a route is first skipped for that route (names go by name
    /// meanwhile). Each failure in a row skips it four times longer, up to <see cref="FailedSkipMax"/>; one answer
    /// through the route starts again from this.</summary>
    public TimeSpan FailedSkipTime { get; set; } = TimeSpan.FromSeconds(15);   // short: one slow moment shouldn't turn it off for long

    /// <summary>The longest a server that keeps failing through a route is skipped (one that the route's server can't
    /// reach at all, e.g. a company server whose own traffic is filtered).</summary>
    public TimeSpan FailedSkipMax { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>A server that hasn't answered through a route yet, with a lookup there running longer than this, isn't
    /// asked for other names until it answers or fails: they go to the next server, or by name, without waiting.</summary>
    public TimeSpan UnprovenWait { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a server may take before the next one is asked too, until the route has enough recent
    /// answers to judge (then about their 95th percentile, between <see cref="RaceMin"/> and <see cref="RaceMax"/>).</summary>
    public TimeSpan RaceFallback { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The next server is never asked sooner than this, however fast the route usually answers.</summary>
    public TimeSpan RaceMin { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The next server is asked by this time at the latest, however slow the route usually is: before the
    /// engine's 2 s wait for an answer ends, so the second server can still help the connection waiting for it.</summary>
    public TimeSpan RaceMax { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>A server was slower than usual, so the next one is asked too: the name, the slow server's URL, the
    /// next server's URL, how long the slow one had taken.</summary>
    public event Action<string, string, string, TimeSpan>? Raced;

    /// <summary>A name looked up: the name, the server URL, the address (null = the server doesn't know it).</summary>
    public event Action<string, string, IPAddress?>? Resolved;

    /// <summary>A server failed through a route (URL, route, error, how long it is now skipped there; see
    /// <see cref="FailedSkipTime"/>). Raised once per failure, not for each lookup skipped meanwhile.</summary>
    public event Action<string, string, string, TimeSpan>? Failed;

    public int CacheCount => _cache.Count;

    /// <summary>True when answers were added since the last <see cref="Save"/> or <see cref="Load"/>.</summary>
    public bool IsDirty => Volatile.Read(ref _dirty) != 0;

    /// <summary>Where a host keeps the cache between runs: next to <see cref="FakeIpPool.DefaultStatePath"/>.</summary>
    public static string DefaultStatePath => Path.Combine(Path.GetDirectoryName(FakeIpPool.DefaultStatePath)!, "dns-cache.json");

    /// <summary>
    /// The address <paramref name="url"/> gives for <paramref name="name"/>, asked through the route
    /// <paramref name="routeKey"/> (connections are kept per route), or null when the name should be sent as is.
    /// Never throws, except when <paramref name="ct"/> is cancelled.
    /// </summary>
    public Task<IPAddress?> ResolveAsync(string name, string url, string routeKey, Opener open, CancellationToken ct) =>
        ResolveAsync(name, [url], routeKey, open, ct);

    /// <summary>
    /// Asks <paramref name="urls"/> in order: the first that answers decides (an address, or "not found" = null, which
    /// sends the name as is). One that fails fast passes the name to the next; one that times out ends it (the route
    /// is slow; the next server would be too). None answering = null. When a server is slower than it usually is
    /// through this route, the next one is asked too and the first answer is used (#371); once per lookup.
    /// </summary>
    public Task<IPAddress?> ResolveAsync(string name, IReadOnlyList<string> urls, string routeKey, Opener open,
        CancellationToken ct) => ChainAsync(name.TrimEnd('.'), urls, routeKey, open).WaitAsync(ct);

    /// <summary>
    /// As <see cref="ResolveAsync(string, IReadOnlyList{string}, string, Opener, CancellationToken)"/>, but waits at
    /// most <paramref name="wait"/>: past it, gives no address and the lookup still running (<c>Pending</c>), which
    /// finishes in the background and fills the cache, so the caller can send the name now and use the answer later.
    /// </summary>
    public async Task<(IPAddress? Addr, Task<IPAddress?>? Pending)> ResolveWithinAsync(string name,
        IReadOnlyList<string> urls, string routeKey, Opener open, TimeSpan wait, CancellationToken ct)
    {
        var chain = ChainAsync(name.TrimEnd('.'), urls, routeKey, open);
        if (chain.IsCompleted) return (chain.Result, null);
        var first = await Task.WhenAny(chain, Task.Delay(wait, ct));
        ct.ThrowIfCancellationRequested();
        return first == chain ? (chain.Result, null) : (null, chain);
    }

    private async Task<IPAddress?> ChainAsync(string name, IReadOnlyList<string> urls, string routeKey, Opener open)
    {
        if (name.Length == 0 || IPAddress.TryParse(name, out _)) return null;
        // Any server's kept answer first: after a raced lookup the answer may be the second server's.
        foreach (var url in urls)
            if (TryCached(name, url, routeKey, open, out var kept)) return kept;

        var running = new Dictionary<Task<Outcome>, (string Url, long Started)>();
        using var timers = new CancellationTokenSource();
        var next = 0;
        var raced = false;
        try
        {
            while (true)
            {
                if (running.Count == 0)
                {
                    if (next >= urls.Count) return null;
                    running[AskAsync(name, urls[next], routeKey, open)] = (urls[next++], Stopwatch.GetTimestamp());
                }
                Task? timer = null;
                if (!raced && running.Count == 1 && next < urls.Count)
                {
                    var started = running.Values.First().Started;
                    var left = AnswerTimes(routeKey).HedgeAfter(RaceFallback, RaceMin, RaceMax) - Stopwatch.GetElapsedTime(started);
                    timer = left > TimeSpan.Zero ? Task.Delay(left, timers.Token) : Task.CompletedTask;
                }
                var done = timer is null ? await Task.WhenAny(running.Keys) : await Task.WhenAny([.. running.Keys, timer]);
                if (done == timer)
                {
                    raced = true;
                    var slow = running.Values.First();
                    Raced?.Invoke(name, slow.Url, urls[next], Stopwatch.GetElapsedTime(slow.Started));
                    running[AskAsync(name, urls[next], routeKey, open)] = (urls[next++], Stopwatch.GetTimestamp());
                    continue;
                }
                var task = (Task<Outcome>)done;
                running.Remove(task);
                var outcome = await task;
                if (outcome.Answered) return outcome.Addr;
                // A timeout means the route is slow and the next server would be too, unless one is already being asked.
                if (outcome.TimedOut && running.Count == 0) return null;
            }
        }
        finally { timers.Cancel(); }   // a lookup still running finishes by itself and fills the cache
    }

    private bool TryCached(string name, string url, string routeKey, Opener open, out IPAddress? addr)
    {
        addr = null;
        if (!_cache.TryGetValue((url, name), out var c)) return false;
        var now = DateTime.UtcNow;
        if (c.Until <= now && (c.Addr is null || c.StaleUntil <= now)) return false;
        var ask = AskAsync(name, url, routeKey, open);   // fresh: returns it; stale: returns it and refreshes it
        if (!ask.IsCompleted) return false;
        addr = ask.Result.Addr;
        return ask.Result.Answered;
    }

    private RecentTimes AnswerTimes(string routeKey) => _answerTimes.GetOrAdd(routeKey, _ => new RecentTimes());

    private Task<Outcome> AskAsync(string name, string url, string routeKey, Opener open)
    {
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue((url, name), out var c))
        {
            if (c.Until > now) return Task.FromResult(new Outcome(true, c.Addr));
            if (c.Addr is not null && c.StaleUntil > now)
            {
                // Expired but recent: use it now, refresh it in the background (unless the server is being skipped).
                if (!IsSkipped(url, routeKey, now, out _)) _ = Start(name, url, routeKey, open);
                return Task.FromResult(new Outcome(true, c.Addr));
            }
        }
        if (IsSkipped(url, routeKey, now, out var timedOut)) return Task.FromResult(new Outcome(false, null, timedOut));
        // Not proven through this route and already overdue there: don't wait for it with another name. Not a
        // timeout, so the next server is still asked (one that does answer through this route).
        if (!_inFlight.ContainsKey((url, name, routeKey)) && IsOverdue(url, routeKey))
            return Task.FromResult(new Outcome(false, null));
        // Failed through this route and not answered there since: try again in the background, without waiting. An
        // answer makes it proven, and the names after it wait for it again.
        if (!_proven.ContainsKey((url, routeKey)) && _failedUntil.ContainsKey((url, routeKey)))
        {
            _ = Start(name, url, routeKey, open);
            return Task.FromResult(new Outcome(false, null));
        }
        return Start(name, url, routeKey, open);
    }

    private bool IsOverdue(string url, string routeKey) =>
        !_proven.ContainsKey((url, routeKey)) && _pendingSince.TryGetValue((url, routeKey), out var since)
        && Stopwatch.GetElapsedTime(since) > UnprovenWait;

    private bool IsSkipped(string url, string routeKey, DateTime now, out bool timedOut)
    {
        timedOut = false;
        if (!_failedUntil.TryGetValue((url, routeKey), out var f) || f.Until <= now) return false;
        timedOut = f.TimedOut;
        return true;
    }

    /// <summary>One lookup per name, server and route at a time; the others wait for its answer.</summary>
    private Task<Outcome> Start(string name, string url, string routeKey, Opener open) =>
        _inFlight.GetOrAdd((url, name, routeKey),
            _ => new Lazy<Task<Outcome>>(() => LookupAsync(name, url, routeKey, open))).Value;

    private async Task<Outcome> LookupAsync(string name, string url, string routeKey, Opener open)
    {
        using var cts = new CancellationTokenSource(Timeout);
        string? error = null;
        IPAddress? addr = null;
        var answered = false;
        var started = Stopwatch.GetTimestamp();
        _pendingSince.TryAdd((url, routeKey), started);
        await Task.Yield();   // run the lookup apart from the caller that started it
        // A kept connection may have died with its tunnel session: one more try (the pool opens a new one).
        for (var attempt = 0; attempt < 2 && !answered && !cts.IsCancellationRequested; attempt++)
        {
            try
            {
                var (found, ttl) = await QueryAsync(name, url, routeKey, open, cts.Token);
                answered = true;
                addr = found;
                if (found is null) Remember(url, name, null, NotFoundCacheTime, TimeSpan.Zero);
                else Remember(url, name, found, TimeSpan.FromSeconds(Math.Min(ttl, CacheTime.TotalSeconds)), StaleTime);
            }
            catch (Exception ex)
            {
                error = cts.IsCancellationRequested ? $"no answer within {Timeout.TotalSeconds:0} s" : Describe(ex);
            }
        }
        if (answered) AnswerTimes(routeKey).Add(Stopwatch.GetElapsedTime(started));
        var timedOut = !answered && cts.IsCancellationRequested;
        // A connection that gave no answer may be stuck: new lookups get a new one. It is closed only later, so the
        // other lookups on it (HTTP/2) end by themselves instead of being cancelled (#368).
        if (timedOut) RetireClient(url, routeKey);
        _inFlight.TryRemove((url, name, routeKey), out _);
        _pendingSince.TryRemove((url, routeKey), out _);
        if (answered)
        {
            _proven[(url, routeKey)] = true;
            _failedUntil.TryRemove((url, routeKey), out _);   // working again: the next failure starts short
        }
        try
        {
            if (answered) Resolved?.Invoke(name, url, addr);
            else if (!_disposed)   // closing down: the tunnels went first, nothing failed
            {
                var now = DateTime.UtcNow;
                _proven.TryRemove((url, routeKey), out _);
                var skip = TimeSpan.Zero;
                var report = false;
                _failedUntil.AddOrUpdate((url, routeKey),
                    _ => { report = true; skip = FailedSkipTime; return (now + skip, timedOut, 1); },
                    (_, f) =>
                    {
                        // Lookups that were running together fail together: one more failure only once the skip ended.
                        if (f.Until > now) { report = false; skip = f.Until - now; return f; }
                        report = true;
                        skip = SkipFor(f.Count + 1);
                        return (now + skip, timedOut, f.Count + 1);
                    });
                if (report) Failed?.Invoke(url, routeKey, error ?? "failed", skip);
            }
        }
        catch { /* logging only */ }
        return new(answered, addr, timedOut);
    }

    /// <summary>The skip after <paramref name="failures"/> failures in a row: 1, 4, 16, 64 … times the first, at most the max.</summary>
    private TimeSpan SkipFor(int failures)
    {
        var factor = Math.Pow(4, Math.Min(failures - 1, 20));
        var ticks = Math.Min(FailedSkipTime.Ticks * factor, FailedSkipMax.Ticks);
        return TimeSpan.FromTicks((long)Math.Max(ticks, FailedSkipTime.Ticks));
    }

    private static string Describe(Exception ex)
    {
        while (ex.InnerException is not null && ex is HttpRequestException or AggregateException) ex = ex.InnerException;
        return ex.Message;
    }

    private async Task<(IPAddress? Addr, uint Ttl)> QueryAsync(string name, string url, string routeKey,
        Opener open, CancellationToken ct)
    {
        byte[] query;
        try { query = DnsMessage.BuildQuery(0, name, DnsType.A); }   // RFC 8484: id 0
        catch (ArgumentException) { return (null, 0); }              // not a DNS name: send it as is
        var client = _clients.GetOrAdd((url, routeKey), _ => CreateClient(open));
        using var body = new ByteArrayContent(query);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = body,
            Version = HttpVersion.Version20,                       // one connection for many lookups, when offered
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        var addrs = DnsMessage.ParseAddresses(bytes, out _, out var rcode, out var ttl);
        // NXDOMAIN or no IPv4 address: the name goes to the tunnel as is. Any other error code is a server failure.
        if (rcode is not (0 or 3)) throw new IOException($"DNS error code {rcode}");
        return (addrs.FirstOrDefault(DnsMessage.IsIPv4), ttl);
    }

    private HttpClient CreateClient(Opener open)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, token) => await open(ctx.DnsEndPoint.Host, ctx.DnsEndPoint.Port, token),
            PooledConnectionIdleTimeout = ConnectionIdleTime,
            PooledConnectionLifetime = TimeSpan.FromMinutes(30),
            KeepAlivePingDelay = TimeSpan.FromSeconds(60),        // HTTP/2: notice a dead connection
            KeepAlivePingTimeout = TimeSpan.FromSeconds(20),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
        };
        if (CertificateCheck is { } check)
            handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = check };
        return new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// Opens a route's connection to the first server ahead of use (a tunnel just connected), so the first lookup
    /// doesn't pay for the channel and the TLS handshake. Fire and forget; failures are ignored.
    /// </summary>
    public void WarmUp(IReadOnlyList<string> urls, string routeKey, Opener open)
    {
        if (urls.Count == 0 || _clients.ContainsKey((urls[0], routeKey))) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(Timeout);
                await QueryAsync("example.com", urls[0], routeKey, open, cts.Token);
            }
            catch { /* only a warm-up */ }
        });
    }

    private void RetireClient(string url, string routeKey)
    {
        if (!_clients.TryRemove((url, routeKey), out var client)) return;
        _ = Task.Delay(Timeout + TimeSpan.FromSeconds(5)).ContinueWith(_ => client.Dispose(), TaskScheduler.Default);
    }

    private void Remember(string url, string name, IPAddress? addr, TimeSpan life, TimeSpan stale)
    {
        if (life <= TimeSpan.Zero && addr is null) return;
        if (_cache.Count >= MaxCacheEntries)
        {
            var now = DateTime.UtcNow;
            foreach (var kv in _cache) if (kv.Value.StaleUntil <= now && kv.Value.Until <= now) _cache.TryRemove(kv.Key, out _);
            if (_cache.Count >= MaxCacheEntries) _cache.Clear();
        }
        var at = DateTime.UtcNow;
        _cache[(url, name)] = new Entry(addr, at + life, at + life + stale);
        if (addr is not null) Volatile.Write(ref _dirty, 1);
    }

    private sealed record SavedEntry(string Url, string Name, string Addr, DateTime Until, DateTime StaleUntil);

    /// <summary>Writes the addresses still usable (fresh or stale) atomically; "not found" isn't kept.</summary>
    public void Save(string path)
    {
        var now = DateTime.UtcNow;
        var list = _cache.Where(kv => kv.Value.Addr is not null && kv.Value.StaleUntil > now)
            .Select(kv => new SavedEntry(kv.Key.Url, kv.Key.Name, kv.Value.Addr!.ToString(), kv.Value.Until, kv.Value.StaleUntil))
            .ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list));
        File.Move(tmp, path, overwrite: true);
        Volatile.Write(ref _dirty, 0);
    }

    /// <summary>Reads a saved cache; a missing or damaged file is ignored. Returns the entries read.</summary>
    public int Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return 0;
            var list = JsonSerializer.Deserialize<List<SavedEntry>>(File.ReadAllText(path)) ?? [];
            var now = DateTime.UtcNow;
            var n = 0;
            foreach (var e in list)
            {
                if (e is null || e.StaleUntil <= now || string.IsNullOrEmpty(e.Name) || string.IsNullOrEmpty(e.Url)
                    || !IPAddress.TryParse(e.Addr, out var ip)) continue;
                _cache[(e.Url, e.Name)] = new Entry(ip, e.Until, e.StaleUntil);
                n++;
            }
            Volatile.Write(ref _dirty, 0);
            return n;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return 0;
        }
    }

    /// <summary>Close kept connections and forget failures (the profile's tunnels changed); answers stay cached.</summary>
    public void ResetConnections()
    {
        foreach (var key in _clients.Keys)
            if (_clients.TryRemove(key, out var client)) client.Dispose();
        _failedUntil.Clear();
        _proven.Clear();
        _pendingSince.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        ResetConnections();
        _cache.Clear();
    }
}

/// <summary>Opens a stream over a <see cref="TcpClient"/> and disposes the client with it.</summary>
internal sealed class OwnedNetworkStream(TcpClient client) : Stream
{
    private readonly NetworkStream _inner = client.GetStream();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.ReadAsync(buffer, offset, count, ct);
    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.WriteAsync(buffer, offset, count, ct);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _inner.Dispose(); client.Dispose(); }
        base.Dispose(disposing);
    }
}
