using System.Linq;
using System.Net;
using System.Net.Sockets;
using NetworkDiagnostic.Core.Services;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.9.1 (forensic addendum to Item 2): the owner's 2.9.0
/// application.log carried three "Unobserved task exception —
/// ObjectDisposedException: Cannot access a disposed object
/// 'System.Net.HttpListener' at EndGetContext", each immediately
/// after a dashboard stop/start cycle. Root cause: the accept loop
/// awaited GetContextAsync().WaitAsync(ct); on shutdown WaitAsync
/// abandoned the inner listener task, which later faulted on the
/// closed listener with nobody observing it. The loop now awaits
/// the listener task directly, so the shutdown fault is observed by
/// the loop's own catch filter. This test runs stop/start cycles
/// and then forces finalization: any abandoned faulted task would
/// raise TaskScheduler.UnobservedTaskException.
/// </summary>
public sealed class DashboardServerLifecycleTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task StopStartCycles_LeaveNoUnobservedTaskExceptions()
    {
        AggregateException? captured = null;
        void Handler(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            // Only the forensic signature counts: an abandoned task
            // that faulted with ObjectDisposedException (the disposed
            // HttpListener). Test classes run in parallel in this
            // process, and any other suite's abandoned task (an
            // HttpClient read, a timed-out probe) must not fail this
            // test — the first Linux CI run of this test (run #146)
            // captured exactly such a foreign AggregateException.
            if (e.Exception.Flatten().InnerExceptions.Any(ex => ex is ObjectDisposedException))
                System.Threading.Volatile.Write(ref captured, e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            for (var cycle = 0; cycle < 3; cycle++)
            {
                var server = new DashboardHttpServer(new DashboardServerOptions
                {
                    Port = FreePort(),
                    Html = "<html><body>test</body></html>",
                    SnapshotProvider = _ => Task.FromResult<object?>(null),
                });
                server.Start();
                Assert.True(server.IsRunning);
                await server.StopAsync();
                server.Dispose();
            }

            // Give any abandoned listener task time to fault on its
            // closed listener, then force the finalizers that would
            // raise UnobservedTaskException for it.
            await Task.Delay(300);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            var found = System.Threading.Volatile.Read(ref captured);
            Assert.True(found is null,
                "A dashboard stop/start cycle left an unobserved ObjectDisposedException: " +
                found?.Flatten().InnerExceptions.FirstOrDefault()?.Message);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }
}
