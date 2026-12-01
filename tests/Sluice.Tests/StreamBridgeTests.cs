using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Sluice.Core.Tunnels;

namespace Sluice.Tests;

/// <summary>Not run in parallel with other tests: it counts unobserved task exceptions, which are process-wide.</summary>
[CollectionDefinition(nameof(StreamBridgeTests), DisableParallelization = true)]
public class StreamBridgeCollection;

/// <summary>
/// The SSH sessions' bridges (#295): when one direction ends and the streams are closed, the other copy fails, and that
/// failure must not reach <see cref="TaskScheduler.UnobservedTaskException"/>, which the app logs as an error.
/// </summary>
[Collection(nameof(StreamBridgeTests))]
public class StreamBridgeTests
{
    [Fact]
    public async Task Data_flows_both_ways()
    {
        var (app, bridgeA) = await PairAsync();
        var (bridgeB, server) = await PairAsync();
        using (app) using (bridgeA) using (bridgeB) using (server)
        {
            var bridge = StreamBridge.CopyUntilEitherEndsAsync(new NetworkStream(bridgeA), new NetworkStream(bridgeB), CancellationToken.None);
            await app.SendAsync("ping"u8.ToArray());
            Assert.Equal("ping", await ReadAsync(server, 4));
            await server.SendAsync("pong"u8.ToArray());
            Assert.Equal("pong", await ReadAsync(app, 4));

            app.Shutdown(SocketShutdown.Send);   // one side ends: the bridge returns
            await bridge.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task The_other_copy_failing_after_close_is_not_left_unobserved()
    {
        var seen = new List<Exception>();
        void OnUnobserved(object? s, UnobservedTaskExceptionEventArgs e) { lock (seen) seen.Add(e.Exception.GetBaseException()); }
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // The old way first, to show this test sees the problem: one copy is never awaited and fails after close.
            await RunAsync(bridge: false);
            Collect();
            int before;
            lock (seen) before = seen.Count(IsCloseFailure);
            Assert.True(before > 0, "the plain WhenAny bridge should leave an unobserved failure (the test can't see it otherwise)");

            lock (seen) seen.Clear();
            await RunAsync(bridge: true);
            Collect();
            lock (seen) Assert.DoesNotContain(seen, IsCloseFailure);
        }
        finally { TaskScheduler.UnobservedTaskException -= OnUnobserved; }
    }

    private static bool IsCloseFailure(Exception e) => e is IOException or ObjectDisposedException or SocketException;

    /// <summary>One bridge whose app side ends; the streams are then closed as the sessions do. Not inlined, so its
    /// tasks are unreachable when it returns.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task RunAsync(bool bridge)
    {
        var (app, bridgeA) = await PairAsync();
        var (bridgeB, server) = await PairAsync();
        var a = new NetworkStream(bridgeA, ownsSocket: true);
        var b = new NetworkStream(bridgeB, ownsSocket: true);
        Task up, down;
        if (bridge)
        {
            up = down = StreamBridge.CopyUntilEitherEndsAsync(a, b, CancellationToken.None);
            app.Shutdown(SocketShutdown.Send);
            await up.WaitAsync(TimeSpan.FromSeconds(10));
        }
        else
        {
            up = a.CopyToAsync(b);
            down = b.CopyToAsync(a);
            app.Shutdown(SocketShutdown.Send);
            await Task.WhenAny(up, down).WaitAsync(TimeSpan.FromSeconds(10));
        }
        await a.DisposeAsync();
        await b.DisposeAsync();
        // Let the other copy fail (reading IsCompleted doesn't observe it).
        for (var i = 0; i < 100 && !(up.IsCompleted && down.IsCompleted); i++) await Task.Delay(20);
        await Task.Delay(100);   // the bridge's own copies, which this method can't see
        app.Dispose();
        server.Dispose();
    }

    private static void Collect()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private static async Task<string> ReadAsync(Socket s, int count)
    {
        var buf = new byte[count];
        var got = 0;
        while (got < count) got += await s.ReceiveAsync(buf.AsMemory(got), SocketFlags.None);
        return System.Text.Encoding.ASCII.GetString(buf);
    }

    private static async Task<(Socket A, Socket B)> PairAsync()
    {
        using var l = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        l.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        l.Listen(1);
        var a = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var accept = l.AcceptAsync();
        await a.ConnectAsync(l.LocalEndPoint!);
        return (a, await accept);
    }
}
