# Version 2.0 subsystems

Design notes for the features added in 2.0.0. Settings live in `settings.json`
(`AppSettings`); every 2.0 block defaults to off/empty so a 1.x settings file
behaves exactly as before.

> **2.6.0 removal notice:** the Telegram integration, SMTP email notifications and the
> plugin system described in this document were **removed completely in v2.6.0**. The
> sections below are kept as the historical design record of the 2.0–2.5 releases; the
> remaining alert channels are in-app alerts, generic webhooks and desktop notifications,
> and the scheduled report is a local PDF (see CHANGELOG.md / docs/LIMITATIONS.md).
>
> **2.8.0 removal notice:** the generic webhook alert channel described below was
> **removed completely in v2.8.0** (settings, payload shaping, sender, UI and
> localization). Its section below is kept as historical design record only; the
> remaining alert surfaces are in-app alerts, desktop notifications and the
> optional alert sound — nothing is sent over the network.

## Multi-target monitoring (`NetworkDiagnostic.Monitoring`)

`MultiTargetMonitor` probes all `AppSettings.MonitorTargets` concurrently each
`MultiTargetIntervalSeconds` (clamped 1–3600). `TargetStatusTracker` is the pure
core: it maps a probe outcome to `Ok` (reachable, latency ≤ warning threshold),
`Warning` (reachable, latency above `LatencyWarningMs`) or `Down` (unreachable),
rolls groups up worst-of, and detects transitions. Alerts (a `NetworkEvent` on
`TargetAlertRaised`) fire only on entering `Down` and on `Down → Ok` recovery,
and are suppressed per target (`AlertsEnabled`), per group
(`MutedTargetGroups`, case-insensitive) and during maintenance windows (the same
`MaintenanceSchedule.IsSuppressed` helper the single-host engine uses). State
always advances when an alert is suppressed — there is no catch-up alert later.
Per-target faults are isolated: a throwing probe becomes that target's `Down`.

## LAN discovery (`NetworkDiagnostic.Network`)

`LanDiscoveryService.ScanAsync` resolves the scan range from
`Discovery.SubnetOverride` (CIDR) or the primary local subnet, ping-sweeps it
(parallelism 32, per-host timeout from settings), then joins the Windows ARP
table for MAC addresses, the offline OUI table for vendors, and reverse DNS for
hostnames. Host enumeration is capped at 1022 addresses (/22). `DeviceBaseline`
persists known devices as JSON next to the app data; `Diff` matches by MAC when
available (DHCP moves don't re-flag) and reports new/missing devices. The legacy
`ILanDiscoveryService.DiscoverAsync` used by diagnostics is preserved unchanged.

## Speed test (`NetworkDiagnostic.Network`)

`SpeedTestService.MeasureAsync` measures latency (min of 3 header round-trips),
download (streamed byte count from `SpeedTest.DownloadUrl` with `?bytes=`) and
upload (generated payload POST to `SpeedTest.UploadUrl`). Each leg fails
independently — a failed leg is zeroed and named in `Error`. History is a
newest-first JSON file capped at 500 entries; results are additionally recorded
in SQLite (`speedtest_results`) by the GUI for trend queries. Scheduled runs
piggyback on the existing scheduled-diagnostics service when
`SpeedTest.ScheduledEnabled` is set.

## SNMP (`NetworkDiagnostic.Network`)

`SnmpMonitorService` uses **Lextm.SharpSnmpLib** (MIT, actively maintained) for
SNMP **v2c** GET/BULK-WALK of `sysName`, `sysUpTime` and the `ifTable` (descr,
oper status, in/out octets). `SnmpMapping` converts raw bindings to typed
results and is fully unit-tested without a network. Unreachable devices return
`Reachable = false` with an error string; a failed interface walk on a reachable
device degrades to a warning in `Error`. SNMPv3 is not implemented (see
LIMITATIONS.md). Community strings are DPAPI-protected at rest.

## Webhook alerts (`NetworkDiagnostic.Core`)

`NotificationService` posts the same alert text used by Telegram to
`Notifications.WebhookUrl` when the webhook channel is enabled.
`NotificationMessage.BuildWebhookPayload` shapes the body per
`Notifications.WebhookFormat`: `Generic` (`{text,title,severity,timestamp}`),
`Discord` (`{content}`, truncated to Discord's 2000 characters) or `Slack`
(`{text}`). The URL embeds a token on Discord/Slack endpoints, so it is
DPAPI-protected in settings.json and never appears in logs, results or error
messages. Channel failures are isolated exactly like Telegram/SMTP failures.

## Traceroute map (`NetworkDiagnostic.Visualization`)

`GeoIpService` resolves hop IPs (built-in provider `ipwho.is`, or the
`GeoIpEndpoint` template with a `{ip}` placeholder for self-hosted lookups);
`GeolocateRouteAsync` skips non-public IPs, dedupes, and isolates per-IP
failures. `GeoProjection` (Core) is a pure equirectangular projection plus
route framing (bounding view with padding and a minimum span). `RouteMapView`
draws grid, route polyline and numbered hop markers on a Canvas — fully
offline, no map tiles: it is a schematic route plot, not a geographic map.

## History trends (`NetworkDiagnostic.Infrastructure`, schema v3)

Migration v3 adds `speedtest_results` and time indexes on `ping_results`.
`HistoryTrendRepository` provides SQL-side bucketed latency trends (rows
crossing the wire are bounded by bucket count, hard cap 1000 points) and
per-bucket uptime trends consistent with `UptimeCalculator`'s definition.
`AnalyticsEngine` exposes both through an optional `IHistoryTrendSource`.
`ImportLegacyHistoryAsync` imports session JSON files produced by the app's own
exporter (`SessionRepository.ExportSessionAsync`); imports are idempotent via
an `app_settings` marker keyed by file name. There is no pre-SQLite history
format — history has been SQLite since the store existed.

## PDF reports (`NetworkDiagnostic.Reporting`)

`PdfReportWriter` implements the same `IReportWriter` contract as the HTML/TXT
writers and is registered in `ReportService`'s writer list, so every report
type emits `.pdf` next to the other four formats. It uses **PDFsharp** (MIT)
with a font resolver that serves the first available metric-compatible system
sans (Liberation Sans / DejaVu Sans / Noto Sans / Arial) — no font files are
deployed. Tables repeat their header row across pages; footers carry page
numbers.

## Auto-update (`NetworkDiagnostic.Core` + GUI)

`UpdateService.CheckAsync` (1.x) reports the latest GitHub release;
`UpdateInstaller` (pure) selects the `NetworkDiagnosticSuite-Setup-<version>.exe`
asset and its `.sha256` sibling from the release payload and verifies a
downloaded file's SHA-256. `DownloadAndVerifyAsync` downloads to
`%TEMP%/NetworkDiagnosticSuiteProfessional/update/`, verifies, and **deletes
the installer on any mismatch**; `LaunchInstaller` starts it. Both steps are
separate explicit user actions on the About page — the app never downloads or
installs an update silently.

## Plugins (`NetworkDiagnostic.Core` + `NetworkDiagnostic.Infrastructure`)

A plugin is a `*.json` manifest in `AppSettings.Plugins.Folder` (relative paths
resolve under `%AppData%/NetworkDiagnosticSuiteProfessional`):

```json
{
  "id": "my-check",
  "name": "My Check",
  "description": "What it does",
  "command": "powershell",
  "args": ["-File", "check.ps1", "{target}"],
  "timeoutSeconds": 60,
  "enabled": false
}
```

`PluginCatalog.Discover` returns valid and broken manifests (broken ones carry
their validation errors and never throw). `PluginRunner.RunAsync` refuses to
run unless **both** `Plugins.Enabled` (app-level) and the manifest's `enabled`
are true; it starts the process with no shell, substitutes `{target}` into
args, enforces the (clamped 1–600 s) timeout by killing the process tree, and
caps captured stdout/stderr at 256 KB per stream. A plugin is arbitrary code
running as the user — the double opt-in is the security boundary; see
LIMITATIONS.md.

## Packet capture (`NetworkDiagnostic.Network`)

`PacketCaptureService.CaptureAsync` is bounded by seconds (1–300) and packet
count (1–100000) and writes standard PCAP via `PcapWriter`. The primary backend
is **SharpPcap** (requires the Npcap driver on Windows; its absence is a clean
error, not a crash). The fallback is a Windows raw-socket capture
(`IOControl ReceiveAll`) writing `LINKTYPE_RAW` files — IP packets only, no
Ethernet headers, and it needs an elevated process. Capture is never started
automatically.
