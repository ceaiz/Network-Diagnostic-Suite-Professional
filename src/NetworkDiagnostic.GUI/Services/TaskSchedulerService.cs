using System.Diagnostics;
using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Windows Task Scheduler integration for scheduled diagnostics (v1.9.0).
/// Registers a per-user task that launches this app with --scheduled-run
/// every N hours, so scheduled runs happen even while the app is closed.
/// All operations go through schtasks.exe; failures are reported as
/// (false, error) and never thrown into the settings flow.
/// </summary>
public sealed class TaskSchedulerService
{
    public const string TaskName = "NetworkDiagnosticSuiteProfessional\\ScheduledDiagnostics";

    public static async Task<(bool Ok, string? Error)> RegisterAsync(int everyHours)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return (false, "Could not determine the application path.");
        if (everyHours is < 1 or > 168)
            return (false, "The interval must be between 1 and 168 hours.");
        var args = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --scheduled-run\" " +
                   $"/SC HOURLY /MO {everyHours} /F /RL LIMITED";
        return await RunSchtasksAsync(args);
    }

    public static async Task<(bool Ok, string? Error)> DeleteAsync() =>
        await RunSchtasksAsync($"/Delete /TN \"{TaskName}\" /F");

    public static async Task<bool> ExistsAsync()
    {
        var (ok, _) = await RunSchtasksAsync($"/Query /TN \"{TaskName}\"");
        return ok;
    }

    /// <summary>Keeps the registered task in step with the saved schedule:
    /// (re)creates it when Task Scheduler mode is on, removes it when off.</summary>
    public static async Task<(bool Ok, string? Error)> SyncAsync(SchedulingSettings? schedule)
    {
        if (schedule is { Enabled: true, UseTaskScheduler: true })
            return await RegisterAsync(schedule.EveryHours);
        if (await ExistsAsync())
            return await DeleteAsync();
        return (true, null);
    }

    private static async Task<(bool Ok, string? Error)> RunSchtasksAsync(string arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo("schtasks.exe", arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            process.Start();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? (true, null)
                : (false, string.IsNullOrWhiteSpace(stderr) ? $"schtasks exited with code {process.ExitCode}." : stderr.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
