# Network Diagnostic Suite Professional

A professional, production-ready **Windows desktop application** for network diagnostics,
real-time monitoring, interactive topology, analytics and reporting — plus a **local web
dashboard** that mirrors live data in the browser.

**Version 1.4.1** · Developed by **Amir Reza Jafari** ·
Official repository: <https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional>

> **Verification status:** this source tree builds with the .NET 10 SDK (`dotnet build` —
> 0 errors / 0 warnings) and passes the full test suite (`dotnet test` — 92 tests across unit,
> integration and performance projects). The WPF GUI itself
> can only *run* on Windows 10/11. See `docs/LIMITATIONS.md`.

---

## What's new in 1.4.1

- **Input fields fixed everywhere** — a layout bug in the shared TextBox template double-applied
  the padding, so in fixed-height fields the typed text collapsed into a few invisible pixels
  (Tools, Live Monitoring interval, everywhere). The template now matches the standard WPF
  layout: every character you type is fully visible and vertically centered.
- **Dark theme only** — the light theme and its toggle were removed by design. The app ships
  one consistent dark theme; any `Theme` value left in old settings files is ignored.
- **Cleaner source tree** — the leftover legacy `NetworkTools.cs` (with duplicated Wi-Fi/GeoIP/
  subnet types that broke the build), the old PDF guide pipeline and unused `.bat` scripts were
  removed; duplicate test classes were consolidated. Build is 0 errors / 0 warnings and the
  full test suite (92 tests) passes.

## What's new in 1.4.0

- **Unified charting system** — every chart (Monitoring, Analytics, Dashboard) now supports
  **Line / Area / Bar** types with a per-chart selector, a real time axis, nearest-point
  tooltips, legend, zoom/pan and PNG/SVG export.
- **Live Monitoring fixes** — the interval field keeps every keystroke visible and validates
  input (1–3600 s); charts re-render on a throttled timer so sampling never freezes the UI.
- **Debug/Diagnostics overhaul** — **Run selected tests** runs *exactly* the checked tests;
  every stage reports **live status (QUEUED / RUNNING / DONE / FAILED), detail and duration**;
  runs can be cancelled and exported as JSON.
- **Interactive topology** — canvas-based map with draggable nodes, wheel zoom, pan,
  **online/offline colors**, per-edge latency labels, live node probing (every 5 s) and
  PNG/JSON export.
- **Tools hub — 17 real tools**: Ping, Traceroute, DNS Lookup (A/AAAA/MX/TXT/NS/CNAME/PTR),
  Reverse DNS, TCP Port Checker, IP Scanner, Subnet Calculator (with subnet splitting),
  WHOIS, ARP Table, Route Table, Network Interfaces, Public IP + GeoIP, MAC Vendor Lookup,
  HTTP Header Checker, SSL Certificate Checker, Speed Test, WiFi Analyzer.
- **Structured exports** — every export creates its own run folder
  `Documents\NetworkDiagnosticSuite\Exports\Test_2026-11-08_14-30-00\` with per-section
  subfolders (`Monitoring`, `Debug`, `Topology`, `Network`, `Logs`, `Reports`). **CSV and HTML
  exports were removed**; JSON, TXT and XLSX remain.
- **Local web dashboard v2** — Server-Sent-Events push, **zero page reloads**, modern
  responsive UI matching the Windows theme, live canvas charts, SVG topology, event feed.
- **System tray** — close-to-tray with background monitoring, tray menu (start/stop
  monitoring, open dashboard, exit) and a **clean exit path that disposes the tray icon**
  (no ghost taskbar/tray icons left behind).
- **Update checks** — optional GitHub Releases check on startup plus a manual button in About.
- **About page** — shows the developer credit and a clickable link to the official GitHub page.

## Feature overview

| Module | What it does |
| --- | --- |
| **Dashboard** | Live snapshot: Internet status, gateway, DNS, public/local IP, latency, jitter, loss, quality score, recent events |
| **Diagnostics (Debug)** | Ping, DNS benchmark, traceroute, HTTP/HTTPS probe with phase timings, TLS certificate check, TCP port scan, LAN discovery, bandwidth test, path-MTU estimate — **with live per-test status** |
| **Live Monitoring** | Continuous gateway + Internet monitoring, start/pause/resume/stop, threshold alerts, outage detection, real-time Line/Area/Bar charts |
| **Topology** | Interactive canvas map of local machine, gateway and ICMP-verified devices; drag, zoom, live status colors, latency labels |
| **Tools** | 17 real diagnostic tools in one hub (see the list above) |
| **Analytics** | Evidence-based rule engine (facts vs inferred causes, confidence %), configurable 0–100 quality score |
| **Event Timeline** | All network events with search, severity/category filters, JSON export |
| **History** | SQLite-backed session history: search, details, JSON export/import, DB backup |
| **Reports** | Executive / Technical / Monitoring / Comparison reports in **JSON, TXT, XLSX** |
| **Settings** | Theme switching, probe defaults, alert thresholds, tray behaviour, web dashboard (port/on-off), update checks, data retention |
| **Web dashboard** | Browser view of live monitoring, topology and events at `http://localhost:8787` (configurable) |

The application **never fabricates measurements**: every number shown comes from a probe run
on your machine. Demo data exists only behind an explicit, labeled setting (off by default).

## Requirements

- Windows 10 or 11 (WPF GUI; Windows-only APIs are guarded at runtime)
- .NET 10 SDK to build (`dotnet --list-sdks` should show 10.x)
- Internet access only for: public-IP lookup (api.ipify.org), GeoIP (ip-api.com), WHOIS
  (TCP/43), public DNS comparisons, HTTP checks and the optional Cloudflare speed endpoint

## Build and run (command line)

```bat
dotnet restore NetworkDiagnosticSuiteProfessional.sln
dotnet build   NetworkDiagnosticSuiteProfessional.sln -c Release
dotnet test    NetworkDiagnosticSuiteProfessional.sln -c Release
dotnet run --project src\NetworkDiagnostic.GUI -c Release
```

## Publishing an EXE

```bat
dotnet publish src\NetworkDiagnostic.GUI\NetworkDiagnostic.GUI.csproj ^
  -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true --output publish
```

Produces `publish\NetworkDiagnosticSuiteProfessional.exe` (self-contained single file — no
runtime installation needed on target machines). The same steps run automatically in
**GitHub Actions** (`.github/workflows/installer.yml`): pushing a tag like `v1.4.1` builds the
app, tests it, compiles the NSIS installer and attaches `NetworkDiagnosticSuite-Setup-1.4.1.exe`
to the GitHub Release.

## Web dashboard

Enable it in **Settings → Web dashboard** (on by default, port 8787). Open
<http://localhost:8787> in any browser on the same machine. The page connects over
Server-Sent Events and updates continuously — it never reloads. It is read-only and binds to
`127.0.0.1` only.

## Structured exports

Every export request creates a dedicated, timestamped run folder:

```text
Documents\NetworkDiagnosticSuite\Exports\
└── Test_2026-11-08_14-30-00\
    ├── Monitoring\   ← monitoring series snapshot (JSON)
    ├── Debug\        ← diagnostic run result (JSON)
    ├── Topology\     ← topology map (PNG) + graph (JSON)
    ├── Network\      ← tool outputs (TXT + JSON)
    ├── Logs\         ← event exports + run manifest
    └── Reports\      ← report files (JSON, TXT, XLSX)
```

Names never collide and previous runs are never overwritten.

## Solution layout

```text
NetworkDiagnosticSuiteProfessional/
├── NetworkDiagnosticSuiteProfessional.sln
├── src/
│   ├── NetworkDiagnostic.Domain/          Pure models (no dependencies)
│   ├── NetworkDiagnostic.Core/            Abstractions, options, scoring, statistics, validation, subnet math, version tags
│   ├── NetworkDiagnostic.Network/         Ping, DNS (+cache), traceroute, TCP, HTTP/TLS, LAN, bandwidth, MTU, inventory, WHOIS, GeoIP, MAC vendor, WiFi survey
│   ├── NetworkDiagnostic.Diagnostics/     Orchestrator with live stage progress events
│   ├── NetworkDiagnostic.Analytics/       Rule engine, stability, topology graph builder
│   ├── NetworkDiagnostic.Monitoring/      Monitor loop (single-flight, pause/resume) + alert rules
│   ├── NetworkDiagnostic.Infrastructure/  SQLite (migrations, repositories), JSON settings, file logging
│   ├── NetworkDiagnostic.Reporting/       Report engine — JSON / TXT / XLSX writers (ClosedXML)
│   ├── NetworkDiagnostic.Visualization/   Unified chart control (Line/Area/Bar) + interactive topology canvas (ScottPlot.WPF)
│   └── NetworkDiagnostic.GUI/             WPF application: themes, shell, 11 pages, MVVM view models, tray, web dashboard, update service
├── tests/
│   ├── UnitTests/                         Scoring, statistics, validation, analytics, alert rules, subnet math, DNS cache, MAC vendor, WiFi parsing
│   ├── IntegrationTests/                  Real SQLite, session lifecycle, all report formats, orchestrator E2E
│   └── PerformanceTests/                  Buffer + bulk persistence sanity gates
├── installer/                             NSIS installer script + Persian guide (used by GitHub Actions)
├── .github/workflows/installer.yml        CI: build → test → publish → NSIS → Release
├── docs/                                  ARCHITECTURE, LIMITATIONS, TESTING
├── assets/                                Application icon
└── config/config.example.json             Example settings file
```

## Data storage

- Database: `%AppData%\NetworkDiagnosticSuiteProfessional\data.db` (WAL mode, versioned migrations)
- Settings: `%AppData%\NetworkDiagnosticSuiteProfessional\settings.json`
- Logs: `%AppData%\NetworkDiagnosticSuiteProfessional\logs\` (JSON lines)
- Exports: `Documents\NetworkDiagnosticSuite\Exports\Test_<timestamp>\…` (structured; see above)

**Nothing is ever deleted automatically.** Deletion, purge and retention actions are always
explicit and confirmed.

## Safety and privacy

- Certificate validation is never bypassed (TLS probes use platform validation)
- LAN discovery is bounded to the local /24 with capped concurrency and ICMP-only probing
- Bandwidth tests disclose transfer size in advance (1–100 MB per direction, user-configured)
- Only whitelisted system commands run (`netsh`, `route`, `arp`, `ip`), never with user input
- The web dashboard is local-only (127.0.0.1) and read-only
- A failed ICMP probe is treated as inconclusive, never as proof that a host is offline

See `docs/LIMITATIONS.md` for honest, module-by-module limitations.

---

Developed by **Amir Reza Jafari** — <https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional>
