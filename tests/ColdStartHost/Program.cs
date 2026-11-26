using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Network;

// v2.8.0 (item 23) — TRUE cold-start harness for the NON-UI initialization
// path. The GuiPerformanceTests "STARTUP INIT" number is an in-process
// proxy (construct two objects inside an already-warm test host); this
// harness is a fresh process per run: the parent measures wall-clock from
// process launch to exit, and the process itself prints the segment
// breakdown from its first managed instruction to "ready" — where ready
// means the same non-UI work App.OnStartup performs before/with the first
// window: settings load, database open + full migration chain, and
// capture/GeoIP object construction. The WPF part (window creation,
// XAML/resource load, first render) cannot run off Windows and stays
// CI-pending; on Windows the app's own StartupTimeline records it.
//
// Usage: ColdStartHost <scratchDir>   (each run uses a FRESH subdir per
// invocation argument suffix so migrations always run from scratch when
// the caller passes a new dir; pass the same dir twice to measure the
// already-migrated path.)

var total = Stopwatch.StartNew();
var scratch = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ndsp-coldstart");
Directory.CreateDirectory(scratch);

var segment = Stopwatch.StartNew();
var settings = new JsonSettingsService(scratch);
_ = settings.Current;
var settingsMs = segment.Elapsed.TotalMilliseconds;

segment.Restart();
var db = new Database(Path.Combine(scratch, "data.db"), NullLogger<Database>.Instance);
await db.InitializeAsync();
var dbMs = segment.Elapsed.TotalMilliseconds;

segment.Restart();
using var capture = new LiveCaptureService();
using var geo = new LocalGeoIpDatabase(Path.Combine(scratch, "geoip"));
_ = geo.IsAvailable;
var captureMs = segment.Elapsed.TotalMilliseconds;

total.Stop();
Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"COLDSTART NON-UI INIT: total {total.Elapsed.TotalMilliseconds:F1} ms " +
    $"(settings {settingsMs:F1} ms, database+migrations {dbMs:F1} ms, capture+geoip construction {captureMs:F1} ms)"));
