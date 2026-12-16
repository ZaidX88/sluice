namespace Sluice.Core.Proxy;

/// <summary>
/// The last few times something took (opening a connection, a DNS answer), to tell "slower than usual" (#371).
/// A second attempt starts when the first takes longer than <see cref="HedgeAfter"/>: about its 95th percentile, so
/// only the slowest few in a hundred get one ("hedged requests", Dean and Barroso, The Tail at Scale, 2013).
/// Thread-safe.
/// </summary>
public sealed class RecentTimes(int keep = 20)
{
    private readonly double[] _ms = new double[keep];
    private int _count, _next;

    /// <summary>Fewest times needed before they decide; with fewer, <see cref="HedgeAfter"/> gives its fallback.</summary>
    public const int MinSamples = 5;

    public int Count { get { lock (_ms) return _count; } }

    public void Add(TimeSpan t)
    {
        lock (_ms)
        {
            _ms[_next] = t.TotalMilliseconds;
            _next = (_next + 1) % _ms.Length;
            if (_count < _ms.Length) _count++;
        }
    }

    /// <summary>The 95th percentile of the kept times, or null while there are fewer than <see cref="MinSamples"/>.</summary>
    public TimeSpan? P95()
    {
        double[] s;
        lock (_ms)
        {
            if (_count < MinSamples) return null;
            s = _ms[.._count];
        }
        Array.Sort(s);
        return TimeSpan.FromMilliseconds(s[(int)Math.Ceiling(0.95 * s.Length) - 1]);
    }

    /// <summary>When to start a second attempt: the 95th percentile (<paramref name="fallback"/> until there are
    /// enough times), kept between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public TimeSpan HedgeAfter(TimeSpan fallback, TimeSpan min, TimeSpan max)
    {
        var t = P95() ?? fallback;
        if (t < min) t = min;
        if (t > max) t = max;
        return t;
    }
}
