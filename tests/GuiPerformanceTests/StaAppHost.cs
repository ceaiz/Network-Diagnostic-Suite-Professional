using System.Windows.Threading;
using NetworkDiagnostic.GUI;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.7.1: one shared WPF Application on one STA thread for the whole
/// test process (WPF allows a single Application instance per process).
/// The composition / smoke / end-to-end tests marshal their work onto
/// this dispatcher, exactly the environment the real app runs in:
/// a real App (App.xaml resources loaded), a real dispatcher, and view
/// models whose timers bind to it.
/// </summary>
internal static class StaAppHost
{
    private static readonly Lazy<Dispatcher> HostDispatcher = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            var app = new App();
            app.InitializeComponent();
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "StaAppHost"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    /// <summary>Runs synchronous work on the app dispatcher.</summary>
    public static T Run<T>(Func<T> work) => HostDispatcher.Value.Invoke(work);

    /// <summary>Runs async work on the app dispatcher; the returned task
    /// completes when the work (including its dispatcher-bound
    /// continuations) has finished.</summary>
    public static async Task RunAsync(Func<Task> work)
    {
        var operation = HostDispatcher.Value.InvokeAsync(work);
        var inner = await operation.Task.ConfigureAwait(false);
        await inner.ConfigureAwait(false);
    }
}

/// <summary>Serializes the App-host tests against each other.</summary>
[CollectionDefinition(Name)]
public sealed class AppHostCollectionDefinition
{
    public const string Name = "AppHost";
}
