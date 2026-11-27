using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// v2.7.1 (Phase 2, item 8): builds the one-text diagnostics bundle —
/// app version, OS, Npcap status, GeoIP status, section health, and the
/// most recent Diagnostics Log entries — used by the System Status
/// "Copy diagnostics bundle" button and by the in-section error banners'
/// copy action. Everything is probed defensively: a bundle that throws
/// while reporting a failure would recreate the silent-failure problem.
/// </summary>
public sealed class DiagnosticsBundleService
{
    private const int RecentEntryCount = 20;

    private readonly AppDiagnosticsLog _log;
    private readonly SectionHealthRegistry _health;
    private readonly LiveCaptureService _capture;

    public DiagnosticsBundleService(AppDiagnosticsLog log, SectionHealthRegistry health, LiveCaptureService capture)
    {
        _log = log;
        _health = health;
        _capture = capture;
    }

    /// <summary>Builds the bundle text. Never throws.</summary>
    public string BuildBundle()
    {
        var sb = new StringBuilder();
        sb.AppendLine("NetworkDiagnosticSuiteProfessional — diagnostics bundle");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"App version: {ReadAppVersion()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS: {Safe(() => RuntimeInformation.OSDescription)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Npcap: {NpcapText()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"GeoIP: {GeoIpText()}");
        sb.AppendLine("Section health:");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Capture service construction (startup self-check): {_health.CaptureConstruction}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Tools services (startup self-check): {_health.ToolsResolution}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Traffic Inspector (startup self-check): {_health.InspectorResolution}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Live Traffic now: {TrafficStateText()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Ingest errors this session: {_capture.IngestGuard.TotalErrors}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Pipeline watchdog: {_health.LastWatchdogEvent ?? "no stalls detected"} (restarts this session: {_health.WatchdogRestartCount})");
        // v2.9.1 (Item 1): the full stage-counter line + session info —
        // the evidence a stall report needs (which stage stopped, in
        // which session generation, on which interface/backend).
        sb.AppendLine("Live Traffic pipeline stages:");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  {Safe(() => _capture.GetStageSnapshot().Format())}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Session: generation {_capture.SessionGeneration}, running {_capture.IsRunning}, backend {_capture.BackendUsed ?? "none"}, interface {_capture.ActiveInterface ?? "none"}, failure {_capture.FailureKind}");
        sb.AppendLine("Recent Diagnostics Log entries (newest first):");
        try
        {
            foreach (var entry in _log.Snapshot().TakeLast(RecentEntryCount).Reverse())
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"  [{entry.TimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}] [{entry.Category}] {entry.Message}");
        }
        catch (Exception ex)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  (log snapshot failed: {ex.Message})");
        }
        return sb.ToString();
    }

    /// <summary>Builds the bundle and puts it on the clipboard.</summary>
    public void CopyBundleToClipboard() => DialogService.SetClipboardText(BuildBundle());

    /// <summary>v2.9.1 (Item 1e): writes the bundle to a file — used by
    /// the Traffic Inspector's watchdog give-up path, which auto-saves
    /// the bundle into the Exports folder. Returns false instead of
    /// throwing: a bundle that fails while reporting a failure must not
    /// take the error path down with it.</summary>
    public async Task<bool> SaveBundleToFileAsync(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, BuildBundle()).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string TrafficStateText()
    {
        if (_capture.IsRunning)
            return $"Capturing (backend {_capture.BackendUsed}, interface {_capture.ActiveInterface})";
        if (!string.IsNullOrWhiteSpace(_capture.LastError))
            return $"Error: {_capture.LastError}";
        if (!string.IsNullOrWhiteSpace(_health.LastTrafficError))
            return $"Stopped (last error: {_health.LastTrafficError})";
        return "Stopped";
    }

    private static string ReadAppVersion()
    {
        try
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(DiagnosticsBundleService).Assembly;
            return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? UpdateService.CurrentVersion;
        }
        catch (Exception) { return "unknown"; }
    }

    private static string NpcapText()
    {
        try
        {
            var status = LiveCaptureService.ProbeDriver();
            return status.Available
                ? $"installed, {status.DeviceCount} capture device(s), version {status.Version ?? "unknown"}"
                : "not installed or not running";
        }
        catch (Exception ex) { return $"probe failed: {ex.Message}"; }
    }

    private static string GeoIpText()
    {
        try
        {
            using var database = new LocalGeoIpDatabase(TrafficInspectorViewModel.GeoIpDirectory);
            return database.IsAvailable ? "databases ready" : "not downloaded yet";
        }
        catch (Exception ex) { return $"probe failed: {ex.Message}"; }
    }

    private static string Safe(Func<string> read)
    {
        try { return read(); } catch (Exception) { return "unknown"; }
    }
}
