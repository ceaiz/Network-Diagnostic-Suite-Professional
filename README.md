# Network Diagnostic Suite Professional

A professional Windows desktop toolkit for network diagnostics, live monitoring, LAN topology and reporting — built with **C# / .NET 10 / WPF** on a Clean Architecture codebase. All processing happens locally; the only outbound traffic is standard probing of public endpoints (ping / DNS / HTTP) to measure connectivity.

Current release: **v1.2.0 — final & complete**

## Features

| Page | What it does |
| --- | --- |
| Dashboard | Connectivity overview, gateway info, KPI cards with color badges, summary charts |
| Diagnostics | Ping, DNS benchmark, traceroute, HTTP probe, TLS certificate inspection, TCP port scan, LAN scan, bandwidth test, path-MTU discovery |
| Live Monitoring | Continuous gateway/internet monitoring with latency, loss, jitter, DNS and HTTP series + threshold alerts (keeps running while you browse other pages) |
| Topology | Accurate gateway-centric LAN graph: ICMP-verified links solid, inferred/ARP-only links dashed, labeled nodes, click for details, PNG export |
| Analytics / Timeline / History | Quality trends, event timeline, full session history backed by indexed SQLite |
| Reports | One-click reports in **PDF / XLSX / CSV / JSON / TXT** |
| Settings / About | Intervals, thresholds, theme (dark/light) — English UI, no RTL by design |

### v1.2.0 highlights

- **Fixed:** tests no longer stop when you switch pages — the monitoring loop is fault-tolerant (retry with backoff), SQLite runs in WAL mode with pooling + 10 s busy timeout, and any self-terminated loop is reported to the UI instead of dying silently.
- **Fixed:** topology accuracy — the primary adapter is chosen by ownership of the default route, an Internet node is drawn, firewalled devices that only appear in ARP are shown as "ARP only", every node is labeled, and the ARP table is re-read after the sweep.
- **Fixed:** light theme — theme dictionaries are swapped as whole instances (reliable `DynamicResource` invalidation) and ScottPlot charts + stat cards repaint instantly.
- **Performance:** shared static `HttpClient` with connection pooling, reverse-DNS cache, LTTB chart downsampling, UI virtualization, v3 database indexes, `PublishReadyToRun`.
- **Infrastructure:** GitHub Actions workflows build the Persian guide PDF and the Windows installer automatically and attach them to GitHub Releases.
- **Packaging:** the portable exe is discontinued; only the official NSIS installer is published.

## Repository layout

```
src/
  NetworkDiagnostic.Domain          # immutable models (no dependencies)
  NetworkDiagnostic.Core            # options, validation, statistics, scoring, abstractions
  NetworkDiagnostic.Network         # ping, traceroute, TCP, DNS, HTTP, LAN discovery, inventory
  NetworkDiagnostic.Monitoring      # resilient monitoring loop + alert rules
  NetworkDiagnostic.Diagnostics     # orchestration of full diagnostic runs
  NetworkDiagnostic.Analytics       # quality scoring, stability, topology builder
  NetworkDiagnostic.Infrastructure  # SQLite (WAL), repositories, JSON settings, file logging
  NetworkDiagnostic.Reporting       # PDF/XLSX/CSV/JSON/TXT writers
  NetworkDiagnostic.Visualization   # ScottPlot chart + topology controls (theme-aware)
  NetworkDiagnostic.GUI             # WPF shell (MVVM, CommunityToolkit)
tests/                              # unit + integration + performance (xUnit)
docs/guide/                         # Persian user guide source (HTML) + Vazirmatn fonts
installer/setup.nsi                 # NSIS installer script (English UI, Farsi strings)
.github/workflows/                  # build-guide.yml + build-windows.yml
scripts/build_guide_pdf.py          # local/CI guide PDF builder (WeasyPrint)
```

## Building

Requirements: .NET SDK 10, Windows 10 (1809) or newer for running the GUI. `EnableWindowsTargeting` lets you compile the WPF GUI from any OS.

```bash
# run tests
dotnet test NetworkDiagnosticSuiteProfessional.sln -c Release

# publish self-contained single-file exe (win-x64, ReadyToRun)
dotnet publish src/NetworkDiagnostic.GUI -c Release -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:PublishReadyToRun=true
```

Output lands in `src/NetworkDiagnostic.GUI/bin/Release/net10.0-windows/win-x64/publish/`.

### Building the installer (optional, Windows or CI)

```powershell
choco install nsis
makensis -DPUBDIR=<path-to-publish-output> installer/setup.nsi
```

### Building the guide PDF

```bash
pip install weasyprint            # Ubuntu/CI: also apt-get install -y libpango-1.0-0 libpangocairo-1.0-0
python scripts/build_guide_pdf.py # -> dist/NetworkDiagnosticSuite-Guide-FA.pdf
```

## GitHub Actions

Two workflows are included:

| Workflow | Trigger | Produces |
| --- | --- | --- |
| `build-guide.yml` | push / tag / manual | Persian guide PDF → artifact + Release |
| `build-windows.yml` | tag (`v*`) | win-x64 publish + NSIS Setup → Release |

Publish a release:

```bash
git tag v1.2.1
git push origin v1.2.1
```

Both artifacts are attached automatically to the matching GitHub Release.

## Data & privacy

- Database, logs and settings live under `%APPDATA%\NetworkDiagnosticSuiteProfessional`.
- LAN discovery is bounded to the local `/24` (max 254 candidates) by design.
- Nothing is uploaded anywhere; reports are generated locally.

## License

MIT — see [LICENSE](LICENSE). Fonts: Vazirmatn (OFL) for the guide, Lato (OFL) for PDF reports.
