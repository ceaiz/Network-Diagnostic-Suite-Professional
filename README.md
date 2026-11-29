# Network Diagnostic Suite Professional

A professional, production-ready **Windows desktop application** for network diagnostics,
real-time monitoring, analytics and reporting — plus a **local web
dashboard** that mirrors live data in the browser.

**Version 3.0.0 (FINAL)** · Created by **Amir (ceaiz)** ·
Official repository: <https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional>

> **Verification status:** this source tree builds with the .NET 10 SDK (`dotnet build -c Release`
> — 0 errors, 0 warnings). Local verification (xUnit console runner, packaging sandbox):
> **856 unit tests, 60 GUI asset tests and 5 performance tests, all passing**; the integration
> and Windows-only GUI performance suites run on CI (see `docs/TESTING.md` for the recorded
> totals). On-screen verification happens via the RC smoke checklist
> (`docs/OWNER-SMOKE-CHECKLIST.md`) before tagging. The WPF GUI itself can only
> *run* on Windows 10/11.
> See `docs/LIMITATIONS.md`.

---

## What's new in 3.0.0

Headline: the presentation layer is rebuilt from scratch on the untouched
2.9.2 engine — this is the final version of the project. Full detail in
`CHANGELOG.md`.

- **One shared ChartPanel model** drives every chart in the desktop app and
  the web dashboard: series render exactly once (legend 1:1), smoothing can
  never overshoot the data or escape the plot frame, lines break at real
  data gaps, and axis/donut labels are planned so they cannot overlap.
- **A WPF-native gauge** replaces the old ScottPlot radial gauge, with a
  rendered-geometry test proving the arc stays inside its frame at every
  size — on both surfaces.
- **Design tokens + contrast gate** — every text token, including
  secondary/muted text, is held to ≥ 4.5:1 contrast in both themes by an
  automated CI test (the 2.9.2 dark-theme readability defect class).
- **Binding hygiene** — selection controls render human-readable names,
  never raw object dumps (the Reports comparison-dropdown defect), pinned
  by a rendered-output test; a layout matrix (3 sizes × 2 DPI × 4 pages)
  gates clipped buttons and unreachable content.
- **RC smoke fixes, folded in before publication** — real date/time axis
  labels on every chart, raw-data rendering for the Bar/Step/Gauge chart
  kinds (the gauge shows the latest completed measurement), a flicker-free
  hover readout, padded category axes, a readable traffic-by-process
  table, and slim chart toolbars.
- **One authorized engine-adjacent fix** — the destination-enrichment
  timeout warning now fires once per episode instead of on every tick
  (owner ruling; no behaviour change).
- **Manuals** — user manuals in English and Persian (`docs/USER-MANUAL-EN.md`,
  `docs/USER-MANUAL-FA.md`).

Earlier versions (1.0.0 – 2.9.2) are documented in `CHANGELOG.md`.

## Feature overview

| Module | What it does |
| --- | --- |
| **Dashboard** | Live snapshot: Internet status, gateway, DNS, public/local IP, latency, jitter, loss, quality score, recent events |
| **Diagnostics (Debug)** | Ping, DNS benchmark, traceroute, HTTP/HTTPS probe with phase timings, TLS certificate check, TCP port scan, LAN discovery, bandwidth test, path-MTU estimate — **with live per-test status** |
| **Live Monitoring** | Continuous gateway + Internet monitoring with multi-target watching, start/pause/resume/stop, threshold alerts, outage detection, anomaly hints, and live charts (line/area/bar/step/gauge) |
| **Live Traffic Inspector** | Wireshark-lite live packet list with per-process attribution, local GeoIP enrichment, deep packet dissection, conversations/flows and pcapng export |
| **Tools** | A hub of real diagnostic tools (ping, traceroute, DNS lookup/benchmark, port checks, subnet calculator, WHOIS, Wi-Fi analyzer, MTR, speed test, Wake-on-LAN and more) |
| **Analytics** | Evidence-based rule engine (facts vs inferred causes, confidence %), configurable 0–100 quality score |
| **Event Timeline** | All network events with search, severity/category filters, JSON export |
| **History** | SQLite-backed session history: search, details, JSON export/import, DB backup |
| **Reports** | Executive / Technical / Monitoring / Comparison reports in **JSON, TXT, XLSX** |
| **System Status** | Version, OS, Npcap, GeoIP, database and section-health overview, with a one-click diagnostics bundle |
| **Settings** | Light + dark themes, probe targets, probe defaults, alert thresholds, tray behaviour, web dashboard (port/token/on-off), update checks, data retention |
| **Web dashboard** | Browser view of live monitoring and events at `http://localhost:8787` (configurable) |

The application **never fabricates measurements**: every number shown comes from a probe run
on your machine. Demo data exists only behind an explicit, labeled setting (off by default).

## Requirements

- Windows 10 or 11 (WPF GUI; Windows-only APIs are guarded at runtime)
- .NET 10 SDK to build (`dotnet --list-sdks` should show 10.x)
- Internet access only for: public-IP lookup (api.ipify.org), GeoIP (ipwho.is, HTTPS), WHOIS
  (TCP/43), public DNS comparisons, HTTP checks and the optional Cloudflare speed endpoint

## Network traffic made by the app

Every external endpoint, why it is contacted and how to avoid it:

| Endpoint | Purpose | How to disable / avoid |
| --- | --- | --- |
| `api.ipify.org` | Show your public IP on the Dashboard | Offline — the field stays empty; no setting needed |
| `ipwho.is` (HTTPS) | GeoIP lookup in Tools → Public IP + GeoIP | Don't run the tool; no background calls |
| Local GeoIP database (DB-IP lite file) | Traffic Inspector country/organization enrichment | Downloaded once as a static file; all lookups are local afterwards |
| `whois.iana.org` + referral WHOIS servers (TCP/43) | WHOIS tool | Don't run the tool; referral targets are validated |
| `1.1.1.1`, `8.8.8.8`, `9.9.9.9` / your Settings list | DNS probes, benchmark, monitoring | Remove them from Settings → DNS resolvers or use `System` only |
| `cloudflare.com` (DNS + HTTPS), `1.1.1.1` (ICMP) | Monitoring probe targets | Change/clear them in Settings → Monitoring probe targets |
| `speed.cloudflare.com` | Bandwidth test (size disclosed up front) | Don't run the bandwidth test |
| `api.github.com` | Optional update check (startup, off-switch in Settings) | Settings → uncheck "Check GitHub Releases at startup" |
| `http://localhost:8787` (loopback only) | Local web dashboard | Settings → dashboard off; token-protected by default |

Nothing else is contacted; the app never telemetry-collects and never uploads your data.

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
  -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=true --output publish
```

Produces `publish\NetworkDiagnosticSuiteProfessional.exe` (self-contained single file — no
runtime installation needed on target machines). The same steps run automatically in
**GitHub Actions** (`.github/workflows/installer.yml`): pushing a tag like `v3.0.0` builds the
app, tests it, compiles the NSIS installer and attaches `NetworkDiagnosticSuite-Setup-3.0.0.exe`
plus its `.sha256` checksum to the GitHub Release. The tag must match `Directory.Build.props`
(see `docs/RELEASING.md`). A separate `ci.yml` runs build + tests on every push and pull request.

## Web dashboard

Enable it in **Settings → Web dashboard** (on by default, port 8787). Open
<http://localhost:8787> in any browser on the same machine — the app opens it with the access
token included (`?t=…`, or disable the token in Settings). The page connects over
Server-Sent Events and updates continuously — it never reloads. It is read-only, binds to
`127.0.0.1` only, and every API/SSE request requires the token unless you disable that switch.

## Structured exports

Every export request creates a dedicated, timestamped run folder:

```text
Documents\NetworkDiagnosticSuite\Exports\
└── Test_2026-11-08_14-30-00\
    ├── Monitoring\   ← monitoring series snapshot (JSON)
    ├── Debug\        ← diagnostic run result (JSON)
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
│   ├── NetworkDiagnostic.Core/            Abstractions, options, scoring, statistics, validation, subnet math, version tags, shared ChartPanel presentation model
│   ├── NetworkDiagnostic.Network/         Ping, DNS (+cache), traceroute, TCP, HTTP/TLS, LAN, bandwidth, MTU, inventory, WHOIS, GeoIP, MAC vendor, WiFi survey
│   ├── NetworkDiagnostic.Diagnostics/     Orchestrator with live stage progress events
│   ├── NetworkDiagnostic.Analytics/       Rule engine, stability
│   ├── NetworkDiagnostic.Monitoring/      Monitor loop (single-flight, pause/resume) + alert rules
│   ├── NetworkDiagnostic.Infrastructure/  SQLite (migrations, repositories), JSON settings, file logging
│   ├── NetworkDiagnostic.Reporting/       Report engine — JSON / TXT / XLSX writers (ClosedXML)
│   ├── NetworkDiagnostic.Visualization/   Shared ChartPanel / Gauge / Donut / Heatmap controls (ScottPlot.WPF)
│   └── NetworkDiagnostic.GUI/             WPF application: themes, shell, pages, MVVM view models, tray, web dashboard, update service
├── tests/
│   ├── UnitTests/                         Scoring, statistics, validation, analytics, alert rules, subnet math, DNS cache, MAC vendor, WiFi parsing, ChartPanel invariants
│   ├── GuiAssetTests/                     Theme contrast, dashboard assets, localization and copy gates
│   ├── GuiPerformanceTests/               Windows-only rendered-output gates: layout matrix, gauge geometry, binding hygiene, chart rendering
│   ├── IntegrationTests/                  Real SQLite, session lifecycle, all report formats, orchestrator E2E
│   └── PerformanceTests/                  Buffer + bulk persistence sanity gates, ChartPanel model budgets
├── installer/                             NSIS installer script + Persian installer notes (used by GitHub Actions)
├── .github/workflows/installer.yml        Release CI: build → test → publish → NSIS → SHA-256 → Release
├── .github/workflows/ci.yml              Push/PR CI: Windows build+test, Linux non-GUI tests, package audit
├── .github/dependabot.yml                 Weekly NuGet + GitHub-Actions update PRs
├── docs/                                  ARCHITECTURE, LIMITATIONS, TESTING, RELEASING, OWNER-SMOKE-CHECKLIST, USER-MANUAL-EN, USER-MANUAL-FA
├── assets/                                Application icon
└── config/config.example.json             Example settings file
```

## Data storage

- Database: `%AppData%\NetworkDiagnosticSuiteProfessional\data.db` (WAL mode, versioned migrations)
- Settings: `%AppData%\NetworkDiagnosticSuiteProfessional\settings.json`
- Logs: `%AppData%\NetworkDiagnosticSuiteProfessional\logs\` (JSON lines)
- Exports: `Documents\NetworkDiagnosticSuite\Exports\Test_<timestamp>\…` (structured; see above)

History retention is configurable in Settings: sessions and network events older than the
retention period are pruned automatically in bounded batches. Nothing else is ever deleted
without an explicit, confirmed action.

## Safety and privacy

- Certificate validation is never bypassed (TLS probes use platform validation)
- LAN discovery is bounded to the local subnet (up to a /22) with capped concurrency and ICMP-only probing
- Bandwidth tests disclose transfer size in advance (1–100 MB per direction, user-configured)
- Only whitelisted system commands run (`netsh`, `route`, `arp`, `ip`), never with user input
- The web dashboard is local-only (127.0.0.1), read-only and token-protected by default
- All geolocation traffic is HTTPS (ipwho.is); the plain-HTTP endpoint was removed in v1.5.1
- A failed ICMP probe is treated as inconclusive, never as proof that a host is offline

See `docs/LIMITATIONS.md` for honest, module-by-module limitations.

---

Developed by **Amir (ceaiz)** — <https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional>
