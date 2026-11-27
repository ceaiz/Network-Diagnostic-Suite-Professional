using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>One recent-diagnostics row on the System Status page.</summary>
public sealed record SystemStatusLogRow(string Time, string Category, string Message);

/// <summary>
/// System Status page (v2.7.0, Phase 2 §2.7): a read-only snapshot of the
/// app's own health — version, OS, capture-driver (Npcap) state, GeoIP
/// database state, database file state, and the most recent diagnostics
/// log entries (the same in-memory <see cref="AppDiagnosticsLog"/> the
/// Diagnostics Log page shows). Everything is read live in
/// <see cref="Refresh"/> (called when the page opens and from its Refresh
/// button); every probe is individually guarded and anything that cannot
/// be determined shows the localized "Unavailable" — Refresh never throws.
/// </summary>
public partial class SystemStatusViewModel : ObservableObject
{
    /// <summary>How many recent diagnostics entries the page lists.</summary>
    public const int RecentEntryCount = 10;

    private readonly IDatabase _database;
    private readonly AppDiagnosticsLog _log;
    // v2.7.1 (items 7-8): section health + diagnostics bundle. Optional so
    // existing direct constructions keep working; DI supplies all three.
    private readonly SectionHealthRegistry? _health;
    private readonly LiveCaptureService? _capture;
    private readonly DiagnosticsBundleService? _bundle;

    public SystemStatusViewModel(IDatabase database, AppDiagnosticsLog log,
        SectionHealthRegistry? health = null, LiveCaptureService? capture = null,
        DiagnosticsBundleService? bundle = null)
    {
        _database = database;
        _log = log;
        _health = health;
        _capture = capture;
        _bundle = bundle;
        Refresh();
    }

    [ObservableProperty] private string _appVersion = "";
    [ObservableProperty] private string _osVersion = "";
    [ObservableProperty] private string _npcapStatus = "";
    [ObservableProperty] private string _npcapVersion = "";
    [ObservableProperty] private string _geoIpStatus = "";
    [ObservableProperty] private string _geoIpLastRefresh = "";
    [ObservableProperty] private string _databaseStatus = "";
    [ObservableProperty] private string _databaseSize = "";

    // v2.7.1 (item 7): section health indicators.
    [ObservableProperty] private string _trafficHealth = "";
    [ObservableProperty] private string _toolsHealth = "";
    [ObservableProperty] private string _captureConstruction = "";
    [ObservableProperty] private string _inspectorHealth = "";
    // v2.9.0 (Part 0, item 1): pipeline watchdog — the last stall/restart
    // event across the watched pipelines, or "no stalls" while healthy.
    [ObservableProperty] private string _watchdogHealth = "";

    /// <summary>v2.7.1 (item 8): copies the one-text diagnostics bundle.</summary>
    [RelayCommand]
    private void CopyDiagnosticsBundle() => _bundle?.CopyBundleToClipboard();

    /// <summary>Most recent diagnostics entries, newest first.</summary>
    public ObservableCollection<SystemStatusLogRow> RecentEntries { get; } = [];

    private static string Unavailable =>
        LocalizationService.Get("Str.Status.Unavailable", "Unavailable");

    [RelayCommand]
    public void Refresh()
    {
        AppVersion = ReadAppVersion();
        OsVersion = Safe(() => RuntimeInformation.OSDescription);
        RefreshNpcap();
        RefreshGeoIp();
        RefreshDatabase();
        RefreshSectionHealth();
        RecentEntries.Clear();
        try
        {
            foreach (var entry in _log.Snapshot().TakeLast(RecentEntryCount).Reverse())
                RecentEntries.Add(new SystemStatusLogRow(
                    entry.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
                    entry.Category, entry.Message));
        }
        catch (Exception) { /* the log snapshot must never break the page */ }
    }

    /// <summary>
    /// v2.7.1 (item 7): section health — Live Traffic state (Capturing /
    /// Stopped / Error + last error), Tools services from the startup
    /// self-check, and the capture-service construction result.
    /// </summary>
    private void RefreshSectionHealth()
    {
        if (_health is null)
        {
            TrafficHealth = ToolsHealth = CaptureConstruction = InspectorHealth = WatchdogHealth = Unavailable;
            return;
        }
        WatchdogHealth = string.IsNullOrWhiteSpace(_health.LastWatchdogEvent)
            ? LocalizationService.Get("Str.Status.WatchdogNone", "No stalls detected")
            : _health.LastWatchdogEvent;
        CaptureConstruction = _health.CaptureConstruction;
        InspectorHealth = _health.InspectorResolution;
        ToolsHealth = _health.ToolsResolution == SectionHealthRegistry.Ok
            ? LocalizationService.Get("Str.Status.ToolsOk", "OK — all tool services resolved")
            : string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Status.ToolsFailed", "Failed — {0}"), _health.ToolsResolution);
        if (_capture is null)
        {
            TrafficHealth = Unavailable;
            return;
        }
        if (_capture.IsRunning)
        {
            TrafficHealth = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Status.TrafficCapturing", "Capturing via {0}"), _capture.BackendUsed ?? "None");
        }
        else if (!string.IsNullOrWhiteSpace(_capture.LastError))
        {
            TrafficHealth = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Status.TrafficError", "Error — {0}"), _capture.LastError);
        }
        else if (!string.IsNullOrWhiteSpace(_health.LastTrafficError))
        {
            TrafficHealth = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Status.TrafficError", "Error — {0}"), _health.LastTrafficError);
        }
        else
        {
            TrafficHealth = LocalizationService.Get("Str.Status.TrafficStopped", "Stopped");
        }
    }

    private static string ReadAppVersion()
    {
        try
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(SystemStatusViewModel).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return string.IsNullOrWhiteSpace(informational) ? UpdateService.CurrentVersion : informational;
        }
        catch (Exception) { return Unavailable; }
    }

    private void RefreshNpcap()
    {
        // Detection reuses the capture layer's own probe (SharpPcap device
        // list — the same source LiveCaptureService classifies start
        // failures from), never a separate registry/driver guess.
        var status = SafeValue(LiveCaptureService.ProbeDriver);
        if (status is null)
        {
            NpcapStatus = Unavailable;
            NpcapVersion = Unavailable;
            return;
        }
        NpcapStatus = status.Available
            ? string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Status.NpcapAvailable", "Installed — {0} capture device(s) available"),
                status.DeviceCount)
            : LocalizationService.Get("Str.Status.NpcapMissing", "Not installed or not running");
        NpcapVersion = string.IsNullOrWhiteSpace(status.Version) ? Unavailable : status.Version;
    }

    private void RefreshGeoIp()
    {
        try
        {
            using var database = new LocalGeoIpDatabase(TrafficInspectorViewModel.GeoIpDirectory);
            GeoIpStatus = database.IsAvailable
                ? LocalizationService.Get("Str.Status.GeoIpReady", "Databases ready")
                : LocalizationService.Get("Str.Status.GeoIpMissing", "Not downloaded yet");
            // "Last refresh" = the newest write time of the two .mmdb
            // files the updater maintains in that folder.
            DateTime? newest = null;
            foreach (var name in new[] { LocalGeoIpDatabase.CountryFileName, LocalGeoIpDatabase.AsnFileName })
            {
                var path = Path.Combine(TrafficInspectorViewModel.GeoIpDirectory, name);
                if (File.Exists(path))
                {
                    var written = File.GetLastWriteTime(path);
                    if (newest is null || written > newest) newest = written;
                }
            }
            GeoIpLastRefresh = newest?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? Unavailable;
        }
        catch (Exception)
        {
            GeoIpStatus = Unavailable;
            GeoIpLastRefresh = Unavailable;
        }
    }

    private void RefreshDatabase()
    {
        try
        {
            var path = _database.DatabaseFilePath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                DatabaseStatus = LocalizationService.Get("Str.Status.DatabaseAvailable", "Available");
                DatabaseSize = FormatSize(new FileInfo(path).Length);
            }
            else
            {
                DatabaseStatus = Unavailable;
                DatabaseSize = Unavailable;
            }
        }
        catch (Exception)
        {
            DatabaseStatus = Unavailable;
            DatabaseSize = Unavailable;
        }
    }

    /// <summary>Human-readable byte size, invariant-culture (e.g. "12.4 MB").</summary>
    internal static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    private static string Safe(Func<string> read)
    {
        try { return read(); } catch (Exception) { return Unavailable; }
    }

    private static T? SafeValue<T>(Func<T> read) where T : class
    {
        try { return read(); } catch (Exception) { return null; }
    }
}
