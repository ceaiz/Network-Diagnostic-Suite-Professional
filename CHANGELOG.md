# Changelog

## 1.4.1 — 2026-11-08

### Fixed

- **Typed text invisible in input fields** (Tools "Host or IP" / "Max hops", Live Monitoring
  interval, every fixed-height box). The shared TextBox template added `Padding` as a margin on
  `PART_ContentHost` while the WPF text view applies `Padding` internally too; in fixed-height
  fields the text line overflowed and collapsed into a few clipped pixels. The template now lets
  the content host stretch with no extra margin and the box heights come from padding, so every
  keystroke renders fully and centered.
- **Light theme removed** — the app is dark-only by design. `Colors.Light.xaml`, the toggle
  button and the theme selector are gone; a `Theme` value left in old settings files is ignored
  and rewritten to `Dark`.
- **Build unblocked** — the legacy `NetworkTools.cs` had resurrected duplicate type definitions
  (`WiFiAnalyzerService`, `GeoIpService`, `WiFiNetworkInfo`, `SubnetCalculator`) that collided
  with the extracted per-feature files (CS0101/CS0111). The dead file was removed; the Wi-Fi
  survey record was renamed to `WiFiSurveyNetwork`; duplicate/obsolete test classes were
  consolidated and re-pointed to the current APIs.
- **Topology restored to documented behavior** — devices hang off the gateway (star edges),
  a missing gateway still draws an unreachable placeholder node, and known hostnames are
  classified (Phone / Laptop / Tablet / TV / Console / Router / IoT).

### Removed

- The old PDF guide pipeline (`scripts/build_guide_pdf.py`, `docs/guide/`,
  `build-guide.yml` workflow) and the stale `release.yml`/`build.yml`/`ci.yml`/
  `build-windows.yml` workflows — `installer.yml` remains the single build pipeline.
- Unused `.bat` helper scripts.

### Verification

- `dotnet build -c Release`: 0 errors, 0 warnings.
- `dotnet test`: 92/92 passed (77 unit, 13 integration, 2 performance).

## 1.2.0 — 2026-11-07 (final release)

### Fixed

- **Tests stopped when switching pages** (e.g. starting Live Monitoring and navigating elsewhere).
  Root causes were all fixed: page code-behinds subscribed to singleton view models in their
  constructor and were never released — every navigation leaked another page instance that kept
  re-rendering five charts per sample on the UI thread; the engine marshaled events with a
  synchronous `Dispatcher.Invoke`, so the monitor loop blocked on the saturated UI queue; a single
  UI-side exception could kill the loop silently. Now: subscriptions live only while a page is
  loaded (`Loaded`/`Unloaded`), engine → UI marshaling is async and exception-isolated, the monitor
  loop is fault-tolerant (a failing sample no longer stops monitoring), and charts render
  immediately when the page reopens.
- **Topology was incomplete and hard to read.** Devices that do not answer ICMP but exist in the
  ARP table (phones, printers, IoT) are now discovered via a second-pass ARP merge and drawn as
  inferred (dashed) nodes; every host is enriched with a MAC vendor from a curated OUI table
  (unknown vendors are never guessed); every node shows a visible label (hostname/IP · vendor);
  new layout mirrors the real network (Internet uplink on top → gateway → local machine → device
  grid); plot axes auto-fit any network size; click hit-testing scales with zoom.
- **Light theme texts were invisible.** The sidebar and title bar stay navy in the light theme, but
  texts on those surfaces used the dark theme's text brush — dark on dark. Added dedicated
  `SidebarText` / `SidebarTextDim` / `SidebarAccent` / `HeaderText` brushes (per theme) and applied
  them to nav items, window title, title-bar buttons, DataGrid column headers and selected
  list/combo items.

### Removed

- The portable single-file build is no longer produced; the NSIS installer is the official
  distribution.

### Added

- GitHub Actions CI/CD: `ci.yml` (build + unit/integration tests + exe artifact on every push/PR)
  and `release.yml` (on `v*` tags: builds the NSIS installer and the Persian guide PDF with
  WeasyPrint and attaches both to the GitHub Release automatically)
- The NSIS script now lives in the repository (`installer/windows/setup.nsi`, same script for local
  and CI builds, parameterized `PUBDIR`/`OUTDIR`)
- Persian user-guide source in the repo (`docs/guide/`: HTML + Vazirmatn fonts under the SIL OFL +
  generator script with WeasyPrint/Playwright backends)
- `PublishReadyToRun` enabled project-wide (faster app start)

### Tests

- 38 tests passing on the .NET 10 SDK (22 unit + 14 integration + 2 performance)

## 1.1.0 — 2026-11-07

### Fixed

- **Installed app not launching on some machines.** Startup is now hardened and observable:
  a very early append-only log (`%AppData%\NetworkDiagnosticSuiteProfessional\logs\startup.log`)
  records every startup step plus the full exception of any fatal failure; QuestPDF/SkiaSharp
  initialization is non-fatal; main-window creation is guarded; unhandled domain exceptions are
  logged. The installed build is now a full folder deployment (no single-file self-extraction to
  `%TEMP%`, fewer antivirus false positives).

### Added

- "System" theme option that follows the Windows light/dark preference
- Five accent color presets applied at runtime (Azure Blue, Teal, Violet, Emerald, Amber)
- Minimize to the notification area (tray icon with restore/exit menu; monitoring keeps running)
- "Start with Windows" toggle (per-user Run key) in Settings
- Keyboard shortcuts: `Ctrl+1…Ctrl+9`, `Ctrl+0` page navigation, `F1` About
- Data-retention policy: sessions older than N days pruned at startup (default 90, 0 disables)
- Port scan concurrency setting (1–256)
- LTTB downsampling for chart series (preserves peaks/outliers at a fixed point budget)
- DataGrid row/column virtualization with recycling
- Dynamic assembly version on the About page
- MIT license, `.gitignore` and this changelog for the public source repository

### Changed

- TCP port sweep uses `Parallel.ForEachAsync` with configurable concurrency and `NoDelay` sockets;
  the default sweep list grew from 14 to 24 service ports
- Forward/reverse DNS lookups are cached per process (5/10 minute TTL, negative results cached)
- HTTP/HTTPS probes and the bandwidth test share pooled `HttpClient` instances
- SQLite enables WAL journaling, `synchronous=NORMAL` and connection pooling; migration v3 adds
  composite indexes for samples, events, traceroute hops and port results
- Report rendering runs on the thread pool; report building no longer blocks the UI thread
- NSIS installer: full-folder install, Farsi first language, ARP registration, uninstaller

### Tests

- 22 unit tests (including new LTTB tests) + 14 integration tests — all passing on .NET 10 SDK

## 1.0.0

Initial release: dashboard, diagnostics (ping/DNS/traceroute/ports/HTTP-TLS/LAN/bandwidth/MTU),
live monitoring with alert rules, topology, analytics rule engine, event timeline, SQLite history,
and reports in PDF/XLSX/CSV/JSON/TXT/HTML. Dark/light themes, custom window chrome, toast
notifications.
