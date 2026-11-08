# Network Diagnostic Suite Professional

A professional, production-ready **Windows desktop application** for network diagnostics, real-time
monitoring, analytics and reporting. Built from scratch in **C# / .NET 10 / WPF** with Clean
Architecture, MVVM, dependency injection and SQLite persistence.

> **Verification status:** this source tree was built and tested in CI-like conditions on the
> .NET 10 SDK (`dotnet build` — 0 errors; `dotnet test` — 55/55 passing). **v1.2.0** The WPF GUI itself can
> only *run* on Windows 10/11; all runtime-only claims (launch, theming) are therefore limited to
> what compilation plus code review can prove. See `docs/LIMITATIONS.md`.

---

## What's new in v1.2.0

- **Three bug fixes:** a diagnostic run now keeps going (and is cancellable with the new **Cancel**
  button) when you switch navigation pages; the topology graph is a correct star (devices hang off
  the gateway, not off the local machine) with device-type hints; DataGrid column headers stay
  readable in the **Light theme**.
- **Network Tools page:** advanced DNS lookup (A · AAAA · MX · TXT · NS · CNAME · PTR via any
  resolver), IPv4 subnet calculator, Wi-Fi analyzer (BSSID/channel/signal/congestion via `netsh`)
  and public-IP geolocation (optional ip-api.com lookup).
- **Session comparison:** pick any two sessions in History for a colour-coded side-by-side metric
  table (before/after a VPN change, for example), plus one-click **CSV / HTML** export.
- **Topology live ping:** a toggle that re-pings every node every 3 s and refreshes latencies on
  the map; nodes now show name, IP and latency labels.
- **System tray:** minimize/close to tray, monitoring keeps running in the background and alerts
  arrive as balloon notifications.
- **Local web dashboard:** a read-only dashboard at `http://localhost:8787` (port configurable)
  showing live monitoring state and stored sessions in any browser.
- **DNS cache** (TTL-configurable) and **parallel diagnostic stages** for faster full runs.
- **Update checker:** silent GitHub Releases check on startup (set `owner/repo` in Settings),
  plus a "Check now" button.
- **PDF support removed by request** — reports are now XLSX/CSV/JSON/TXT/HTML only.

---

## Feature overview

| Module | What it does |
| --- | --- |
| **Dashboard** | Live snapshot: Internet status, gateway, DNS, public/local IP, latency, jitter, loss, quality score, recent events |
| **Diagnostics** | Ping (multi-target, per-packet results), DNS (A/AAAA/MX/NS/TXT/CNAME/PTR + benchmark), traceroute (IPv4/IPv6), TCP port scan, HTTP/HTTPS probe with phase timings, TLS certificate check, LAN discovery (≤254 hosts), bandwidth test (capped), path-MTU estimate |
| **Live monitoring** | Continuous multi-target monitoring with start/pause/resume/stop, threshold alerts, outage/recovery detection, live charts, full history |
| **Topology** | Interactive graph of local machine, gateway and ICMP-verified LAN devices; verified vs inferred links; node details; image export |
| **Analytics** | Evidence-based rule engine (separates facts from inferred causes, with confidence %), configurable 0-100 quality score with documented formulas |
| **Event timeline** | All network events with search, severity/category filters and CSV export |
| **History** | SQLite-backed session history: search, details, JSON/CSV/HTML export, import, DB backup, two-session comparison, explicit delete/purge only |
| **Reports** | Executive / Technical / Monitoring / Comparison reports, each in **XLSX, CSV, JSON, TXT, HTML**, with embedded charts |
| **Settings** | Dark/light theme with runtime switching, ping/DNS/HTTP defaults, alert thresholds, scoring weights, report folder, data retention |
| **About** | Version, runtime, capability and safety notes |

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
│   ├── NetworkDiagnostic.Reporting/       6-format report engine + headless chart renderer (QuestPDF, ClosedXML, ScottPlot)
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
