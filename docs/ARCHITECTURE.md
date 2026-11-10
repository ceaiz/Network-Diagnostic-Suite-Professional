# Architecture

## Layering (Clean Architecture)

```text
        ┌────────────────────────────────────────────┐
        │                GUI (WPF/MVVM)              │
        │   Views ── ViewModels ── Services (DI)     │
        └───────┬───────────────┬─────────────┬──────┘
                │               │             │
     ┌──────────▼───┐   ┌───────▼──────┐  ┌───▼────────────┐
     │ Diagnostics  │   │ Monitoring   │  │ Reporting      │
     │ (orchestr.)  │   │ (loop+alerts)│  │ (JSON/TXT/XLSX)│
     └──────┬───────┘   └───────┬──────┘  └───┬────────────┘
            │                   │             │
     ┌──────▼───────────────────▼─────────────▼─────┐
     │ Analytics (rules, stability, topology)       │
     │ Core (abstractions, options, scoring, utils) │
     └──────┬───────────────────────────────────────┘
            │
     ┌──────▼───────────────────────────────────────┐
     │ Network (ping/dns/trace/tcp/http/lan/bw/mtu) │
     │ Infrastructure (SQLite, settings, logging)   │
     └──────────────────────────────────────────────┘
                     │
                Domain (models)
```

- **Domain** holds immutable records only; it references nothing.
- **Core** defines every cross-layer interface (services, stores, scorer, settings). Services depend
  on abstractions, never on implementations.
- **Network** implements the probes. Windows-only APIs (netsh/route/arp) are guarded with
  `OperatingSystem.IsWindows()` and time-boxed.
- **Diagnostics** orchestrates one diagnostic session stage-by-stage: every stage failure is
  isolated into a warning; the run continues.
- **Monitoring** guarantees at most one loop (`InvalidOperationException` otherwise), supports
  pause/resume/stop and persists every sample. Persistence and subscriber calls are
  fault-isolated (`Faulted` event) so the loop never dies silently. Alerts are pure functions
  (`AlertRules`); probe targets are configurable in `AppSettings`.
- **Infrastructure** owns SQLite (WAL, `PRAGMA user_version` migrations, foreign keys, transactions)
  plus JSON settings and the JSON-lines file logger.
- **Reporting** renders one neutral `ReportDocument` through four writers (JSON, TXT and HTML
  hand-written, XLSX via ClosedXML). CSV and PDF writers were removed in 1.4.0; HTML returned in 1.7.0.
- **GUI** composes everything through `Microsoft.Extensions.DependencyInjection`. ViewModels are
  CommunityToolkit.Mvvm (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`). Navigation
  maps view-model types to pages via `DataTemplate`s. GUI-only services: **TrayService** (WinForms
  NotifyIcon with a dispose-on-exit contract), **WebDashboardService** (thin WPF adapter around the
  testable `DashboardHttpServer` in Core), **UpdateService** (GitHub Releases check). The
  orchestrator raises `StageProgress` events that drive the live per-test status UI.
- **Core** additionally hosts the framework-free **DashboardHttpServer** (HttpListener + SSE with
  per-client bounded channels and access tokens) and **OutputPaths** (structured export runs).
- **Visualization** hosts the unified chart control (Line/Area/Bar over a real time axis with
  nearest-point tooltips) and the interactive topology canvas (drag, zoom, pan, live colors).

## Key flows

1. **Diagnostic run** — `DiagnosticOrchestrator.RunAsync`: inventory → ping (gateway + target) →
   DNS benchmark → traceroute → HTTP/TLS → ports → LAN → bandwidth → MTU; results persisted per
   stage; quality score + findings computed; ≥Warning findings become timeline events.
2. **Monitoring loop** — `MonitoringEngine.StartAsync` creates a monitor session; each interval
   runs gateway ping + Internet ping + DNS + HTTP concurrently; `AlertRules` compares against the
   previous sample; sample + alerts persisted; UI receives samples via events marshalled to the
   dispatcher.
3. **Report generation** — `ReportService` loads a `SessionDetail` from SQLite, projects it into a
   `ReportDocument` (sections gated by `ReportSection` flags), then writes JSON, TXT and XLSX into
   the run's `Reports` folder created by `OutputPaths`.
4. **Web dashboard** — `WebDashboardService` serves the embedded SPA and pushes a JSON snapshot
   (monitoring series, events, about) over Server-Sent Events; the browser page never reloads.
   Every SSE client owns a bounded drop-oldest channel plus one writer task, and `/api/*` +
   `/events` require an access token (query or header) by default.

## Threading rules

- All network I/O is async with `CancellationToken` flowing from the UI.
- UI collections are only touched on the dispatcher (`App.Current.Dispatcher.Invoke`).
- SQLite access is serialized per-call via short-lived connections (pooling disabled) with
  `busy_timeout=5000`.
- Live chart data lives in thread-safe `TimeSeriesBuffer`s with bounded capacity (decimation above
  ~4000 points keeps ScottPlot fast).
