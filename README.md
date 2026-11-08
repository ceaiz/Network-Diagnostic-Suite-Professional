# Network Diagnostic Suite Professional

A professional, production-ready **Windows desktop application** for network diagnostics, real-time
monitoring, analytics and reporting. Built from scratch in **C# / .NET 10 / WPF** with Clean
Architecture, MVVM, dependency injection and SQLite persistence.

> **Verification status:** this source tree was built and tested in CI-like conditions on the
> .NET 10 SDK (`dotnet build` — 0 errors; `dotnet test` — 35/35 passing). The WPF GUI itself can
> only *run* on Windows 10/11; all runtime-only claims (launch, theming) are therefore limited to
> what compilation plus code review can prove. See `docs/LIMITATIONS.md`.

---

## Feature overview

| Module | What it does |
| --- | --- |
| **Dashboard** | Live snapshot: Internet status, gateway, DNS, public/local IP, latency, jitter, loss, quality score, recent events |
| **Diagnostics** | Ping (multi-target, per-packet results), DNS benchmark, traceroute (IPv4/IPv6), TCP port scan, HTTP/HTTPS probe with phase timings, TLS certificate check, LAN discovery (≤254 hosts), bandwidth test (capped), path-MTU estimate — independent stages run in parallel; quick JSON/CSV/HTML export of the last run |
| **Live monitoring** | Continuous multi-target monitoring with start/pause/resume/stop, threshold alerts, **quality-drop detection**, outage/recovery detection, live charts, full history |
| **Topology** | Interactive graph with device icons and name/IP/latency labels; **live per-node ping**; verified vs inferred links; node details; image export |
| **Tools** | **Advanced DNS lookup** (A, AAAA, CNAME, MX, TXT, NS, PTR with resolver choice), **subnet calculator** (CIDR/mask + range splitting), **Wi-Fi analyzer** (networks, signal, channel, band, per-channel congestion via the Native WLAN API), **IP geolocation** (single, batch, or traceroute-hop annotation) |
| **Analytics** | Evidence-based rule engine (separates facts from inferred causes, with confidence %), configurable 0-100 quality score with documented formulas |
| **Event timeline** | All network events with search, severity/category filters and CSV export |
| **History** | SQLite-backed session history: search, details, JSON export/import, DB backup, **side-by-side comparison of any two sessions (e.g. VPN on/off)**, explicit delete/purge only |
| **Reports** | Executive / Technical / Monitoring / Comparison reports, each in **HTML, XLSX, CSV, JSON, TXT**, with embedded charts |
| **System tray** | Tray icon, close-to-tray, background monitoring while the window is hidden, **balloon notifications on quality degradation** |
| **Web dashboard** | Optional local Kestrel dashboard (http://localhost:port) showing live status, latency sparkline, events and recent sessions in any browser on this PC |
| **Update check** | "Check for updates" against GitHub Releases (repository configurable in Settings) |
| **Settings** | Dark/light theme with runtime switching, ping/DNS/HTTP defaults, alert thresholds, scoring weights, report folder, data retention, tray/background, dashboard, DNS cache, parallel diagnostics |
| **About** | Version, runtime, capability and safety notes, log-folder shortcut, update check |

The application **never fabricates measurements**: every number shown comes from a probe run on
your machine. Demo data exists only behind an explicit, labeled setting (off by default).

## Requirements

- Windows 10 or 11 (the GUI is WPF; Windows-only APIs are guarded at runtime)
- .NET 10 SDK (build) — `scripts/Install-Prerequisites.bat` checks this
- Internet access only for: public-IP lookup (api.ipify.org), public DNS comparisons, HTTP checks
  and the optional Cloudflare bandwidth endpoint

## Quick start

```bat
scripts\Install-Prerequisites.bat   :: checks SDK, restores NuGet packages
scripts\Build-And-Run.bat           :: Release build + launch the dashboard
```

## Command-line builds and tests

```bat
dotnet restore NetworkDiagnosticSuiteProfessional.sln
dotnet build NetworkDiagnosticSuiteProfessional.sln -c Release
dotnet test NetworkDiagnosticSuiteProfessional.sln  -c Release
```

## Publishing an EXE

```bat
scripts\Publish-Release.bat
```

Produces `publish\win-x64\NetworkDiagnosticSuiteProfessional.exe` (framework-dependent
single-file; target machines need the .NET 10 Desktop Runtime). The script verifies that the EXE
was actually produced before reporting success.

## Solution layout

```text
NetworkDiagnosticSuiteProfessional/
├── NetworkDiagnosticSuiteProfessional.sln
├── src/
│   ├── NetworkDiagnostic.Domain/          Pure models (no dependencies)
│   ├── NetworkDiagnostic.Core/            Abstractions, options, scoring, statistics, validation
│   ├── NetworkDiagnostic.Network/         Ping, DNS, traceroute, TCP, HTTP/TLS, LAN, bandwidth, MTU, inventory
│   ├── NetworkDiagnostic.Diagnostics/     Orchestrates diagnostic runs, persists results
│   ├── NetworkDiagnostic.Analytics/       Rule engine, stability, topology graph builder
│   ├── NetworkDiagnostic.Monitoring/      Monitor loop (single-flight, pause/resume) + alert rules
│   ├── NetworkDiagnostic.Infrastructure/  SQLite (migrations, repositories), JSON settings, file logging
│   ├── NetworkDiagnostic.Reporting/       5-format report engine + headless chart renderer (ClosedXML, ScottPlot)
│   ├── NetworkDiagnostic.Visualization/   Interactive WPF chart + topology controls (ScottPlot.WPF)
│   └── NetworkDiagnostic.GUI/             WPF application: themes, shell, 10 pages, MVVM view models
├── tests/
│   ├── UnitTests/                         Scoring, statistics, validation, analytics, alert rules
│   ├── IntegrationTests/                  Real SQLite, session lifecycle, all report formats, orchestrator E2E
│   └── PerformanceTests/                  Buffer + bulk persistence sanity gates
├── scripts/                               Install-Prerequisites / Build-And-Run / Publish-Release
├── docs/                                  ARCHITECTURE, LIMITATIONS, TESTING
├── assets/                                Application icon
└── config/config.example.json             Example settings file
```

## Data storage

- Database: `%AppData%\NetworkDiagnosticSuiteProfessional\data.db` (WAL mode, versioned migrations)
- Settings: `%AppData%\NetworkDiagnosticSuiteProfessional\settings.json`
- Logs: `%AppData%\NetworkDiagnosticSuiteProfessional\logs\application.log` (JSON lines)
- Reports: default `Documents\NetworkDiagnosticReports` (configurable)

**Nothing is ever deleted automatically.** Starting new sessions never removes old history;
deletion, purge and retention actions are always explicit and confirmed.

## Safety and privacy

- Certificate validation is never bypassed (TLS probes use platform validation)
- LAN discovery is bounded to the local /24 with capped concurrency and ICMP-only probing
- Bandwidth tests disclose transfer size in advance (1–100 MB per direction, user-configured)
- Only whitelisted system commands run (`netsh`, `route`, `arp`, `ip`), never with user input
- A failed ICMP probe is treated as inconclusive, never as proof that a host is offline

See `docs/LIMITATIONS.md` for honest, module-by-module limitations.
