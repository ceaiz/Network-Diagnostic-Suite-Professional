using System.IO;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.9.1 (Item 1, forensic addendum): on the owner's machine the
/// 2.9.0 stall left NO persistent evidence — application.log covered
/// the whole day without a single Capture/Watchdog line and the
/// database has no diagnostics table, because the watchdog and
/// stage-counter lines went only to the in-memory Diagnostics Log
/// and died with the app exit at 16:02. Pipeline-evidence lines now
/// go to the file log as well (TrafficInspectorViewModel.
/// LogPipelineEvent tees to ILogger, which the composition wires to
/// logs/application.log). This test drives the watchdog give-up
/// path on the REAL composition and asserts the line is on disk,
/// under the view model's category. Windows-CI only, like the rest
/// of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class PipelineFileLogTests
{
    [Fact]
    public async Task WatchdogGiveUp_IsWrittenToTheFileLog()
    {
        await StaAppHost.RunAsync(async () =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-filelog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            using var provider = AppServices.BuildServiceProvider(appData);
            var vm = provider.GetRequiredService<TrafficInspectorViewModel>();

            var handler = typeof(TrafficInspectorViewModel).GetMethod(
                "HandleWatchdogActionAsync", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(handler);
            await (Task)handler.Invoke(vm, [PipelineStallAction.GiveUp])!;

            var logPath = Path.Combine(appData, "logs", "application.log");
            Assert.True(File.Exists(logPath),
                "application.log was not created under the app data logs folder");
            // The app's file logger holds the log open for writing
            // (FileShare.Read). File.ReadAllTextAsync asks for
            // FileShare.Read, which refuses to coexist with an open
            // writer under Windows share semantics — CI run #149
            // failed exactly there. Read the live file the way a
            // user tailing it would: FileShare.ReadWrite.
            string log;
            await using (var stream = new FileStream(
                logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
                log = await reader.ReadToEndAsync();
            Assert.Contains("Watchdog: Live Traffic kept stalling after repeated restarts", log);
            Assert.Contains("TrafficInspectorViewModel", log);
        });
    }
}
