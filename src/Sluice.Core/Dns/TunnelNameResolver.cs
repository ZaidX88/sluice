using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;

namespace Sluice.Core.Dns;

/// <summary>
/// Looks up names for tunnelled connections with a DNS-over-HTTPS server (RFC 8484), asked through the connection's
/// own tunnel or chain, so the tunnel gets an address instead of a name its server may not be able to resolve (#363).
/// A name the server doesn't know (NXDOMAIN, no A record), an error or a timeout gives null: the caller then sends
/// the name as before, so names only the tunnel server's network knows keep working.
/// </summary>
public sealed class TunnelNameResolver : IDisposable
{
    /// <summary>Opens a TCP connection to host:port through one route (tunnel or chain).</summary>
    public delegate Task<Stream> Opener(string host, int port, CancellationToken ct);

    private readonly ConcurrentDictionary<(string Url, string Name), (IPAddress? Addr, DateTime Until)> _cache = new();
    private readonly ConcurrentDictionary<(string Url, string Name, string Route), Lazy<Task<Outcome>>> _inFlight = new();

    /// <summary>What one resolver said: <see cref="Answered"/> false = it failed or was skipped (try the next one).</summary>
    private readonly record struct Outcome(bool Answered, IPAddress? Addr);
    private readonly ConcurrentDictionary<(string Url, string Route), HttpClient> _clients = new();

    /// <summary>Longest wait for one resolver's answer; past it the next resolver is asked, or the name is sent as is.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);   // a TLS handshake through a slow SSH link needs it

    /// <summary>The longest an answer is cached; a shorter TTL in the answer wins.</summary>
    public TimeSpan CacheTime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long "not found" is remembered, so internal names don't wait for the resolver each time.</summary>
    public TimeSpan NotFoundCacheTime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Most names kept; past it, the cache is cleared of expired entries, then emptied.</summary>
    public int MaxCacheEntries { get; set; } = 1000;

    /// <summary>Certificate check; null = the system's. Only tests replace it.</summary>
    internal RemoteCertificateValidationCallback? CertificateCheck { get; set; }

    /// <summary>How long a resolver that failed through a route is skipped for that route (names go by name meanwhile).</summary>
    public TimeSpan FailedSkipTime { get; set; } = TimeSpan.FromSeconds(15);   // short: one slow moment shouldn't turn it off for long

    private readonly ConcurrentDictionary<(string Url, string Route), DateTime> _failedUntil = new();

    /// <summary>A name looked up: the name, the resolver URL, the address (null = the resolver doesn't know it).</summary>
    public event Action<string, string, IPAddress?>? Resolved;

    /// <summary>A resolver failed through a route (resolver URL, route, error); it is skipped there for <see cref="FailedSkipTime"/>.</summary>
    public event Action<string, string, string>? Failed;

    public int CacheCount => _cache.Count;

    /// <summary>
    /// The address <paramref name="url"/> gives for <paramref name="name"/>, asked through the route
    /// <paramref name="routeKey"/> (connections are reused per route), or null when the name should be sent as is.
    /// Never throws, except when <paramref name="ct"/> is cancelled.
    /// </summary>
    public Task<IPAddress?> ResolveAsync(string name, string url, string routeKey, Opener open, CancellationToken ct) =>
        ResolveAsync(name, [url], routeKey, open, ct);

    /// <summary>
    /// Asks <paramref name="urls"/> in order: the first that answers decides (an address, or "not found" = null, which
    /// sends the name as is); one that fails or is being skipped passes the name to the next. None answering = null.
    /// </summary>
    public async Task<IPAddress?> ResolveAsync(string name, IReadOnlyList<string> urls, string routeKey, Opener open,
        CancellationToken ct)
    {
        name = name.TrimEnd('.');
        if (name.Length == 0 || IPAddress.TryParse(name, out _)) return null;
        foreach (var url in urls)
        {
            var outcome = await AskAsync(name, url, routeKey, open, ct);
            if (outcome.Answered) return outcome.Addr;
        }
        return null;
    }

    private async Task<Outcome> AskAsync(string name, string url, string routeKey, Opener open, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (_cache.TryGetValue((url, name), out var c) && c.Until > now) return new(true, c.Addr);
        if (_failedUntil.TryGetValue((url, routeKey), out var until) && until > now) return new(false, null);

        // One lookup per name and route at a time; the others wait for its answer.
        var key = (url, name, routeKey);
        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<Outcome>>(() => LookupAsync(name, url, routeKey, open)));
        return await lazy.Value.WaitAsync(ct);
    }

    private async Task<Outcome> LookupAsync(string name, string url, string routeKey, Opener open)
    {
        using var cts = new CancellationTokenSource(Timeout);
        string? error = null;
        IPAddress? addr = null;
        var answered = false;
        // A pooled connection may have died with its tunnel session: one retry on a new connection.
        await Task.Yield();   // run the lookup apart from the caller that started it
        for (var attempt = 0; attempt < 2 && !answered; attempt++)
        {
            try
            {
                var (found, ttl) = await QueryAsync(name, url, routeKey, open, cts.Token);
                answered = true;
                addr = found;
                // A name the server doesn't know (or has no IPv4 address for) is remembered too, so it isn't asked
                // again for every connection.
                var life = found is null ? NotFoundCacheTime : TimeSpan.FromSeconds(Math.Min(ttl, CacheTime.TotalSeconds));
                if (life > TimeSpan.Zero) Remember(url, name, found, life);
            }
            catch (Exception ex)
            {
                DropClient(url, routeKey);
                error = cts.IsCancellationRequested ? $"no answer within {Timeout.TotalSeconds:0} s" : Describe(ex);
                if (cts.IsCancellationRequested) break;
            }
        }
        _inFlight.TryRemove((url, name, routeKey), out _);
        try
        {
            if (answered) Resolved?.Invoke(name, url, addr);
            else
            {
                _failedUntil[(url, routeKey)] = DateTime.UtcNow + FailedSkipTime;
                Failed?.Invoke(url, routeKey, error ?? "failed");
            }
        }
        catch { /* logging only */ }
        return new(answered, addr);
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
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        var addrs = DnsMessage.ParseAddresses(bytes, out _, out var rcode, out var ttl);
        // NXDOMAIN or no IPv4 address: the name goes to the tunnel as is. Any other error code is a resolver failure.
        if (rcode is not (0 or 3)) throw new IOException($"DNS error code {rcode}");
        return (addrs.FirstOrDefault(DnsMessage.IsIPv4), ttl);
    }

    private HttpClient CreateClient(Opener open)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, token) => await open(ctx.DnsEndPoint.Host, ctx.DnsEndPoint.Port, token),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
        };
        if (CertificateCheck is { } check)
            handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = check };
        return new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    private void DropClient(string url, string routeKey)
    {
        if (_clients.TryRemove((url, routeKey), out var client)) client.Dispose();
    }

    private void Remember(string url, string name, IPAddress? addr, TimeSpan life)
    {
        if (_cache.Count >= MaxCacheEntries)
        {
            var now = DateTime.UtcNow;
            foreach (var kv in _cache) if (kv.Value.Until <= now) _cache.TryRemove(kv.Key, out _);
            if (_cache.Count >= MaxCacheEntries) _cache.Clear();
        }
        _cache[(url, name)] = (addr, DateTime.UtcNow + life);
    }

    /// <summary>Close pooled connections and forget failures (the profile's tunnels changed); answers stay cached.</summary>
    public void ResetConnections()
    {
        foreach (var key in _clients.Keys) DropClient(key.Url, key.Route);
        _failedUntil.Clear();
    }

    public void Dispose()
    {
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
