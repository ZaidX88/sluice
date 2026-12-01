namespace Sluice.Core.Tunnels;

/// <summary>
/// Copies two streams into each other until either direction ends: the SSH sessions' bridges between a local loopback
/// socket and the connection to the server. The caller then closes both streams, which makes the other copy fail
/// ("I/O operation has been aborted", a disposed <c>NetworkStream</c>). That failure is expected, so both copies are
/// observed here; before, nothing awaited the other one, and .NET reported it later as an unobserved task exception,
/// which the app logged as an error (#295).
/// </summary>
internal static class StreamBridge
{
    /// <summary>Returns when either direction ends (end of stream, error or cancellation); never throws for it.</summary>
    public static async Task CopyUntilEitherEndsAsync(Stream a, Stream b, CancellationToken ct)
    {
        var up = Observed(a.CopyToAsync(b, ct));
        var down = Observed(b.CopyToAsync(a, ct));
        await Task.WhenAny(up, down);
    }

    /// <summary><paramref name="task"/>, with a failure it may end in marked as observed (and otherwise dropped).</summary>
    internal static Task Observed(Task task)
    {
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }
}
