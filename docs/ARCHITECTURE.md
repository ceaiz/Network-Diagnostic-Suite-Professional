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
     │ (orchestr.)  │   │ (loop+alerts)│  │ (6 formats)    │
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
  pause/resume/stop and persists every sample. Alerts are pure functions (`AlertRules`).
- **Infrastructure** owns SQLite (WAL, `PRAGMA user_version` migrations, foreign keys, transactions)
  plus JSON settings and the JSON-lines file logger.
- **Reporting** renders one neutral `ReportDocument` through five writers (XLSX via ClosedXML,
  XLSX via ClosedXML, CSV/JSON/TXT/HTML hand-written) with headless ScottPlot charts embedded.
- **GUI** composes everything through `Microsoft.Extensions.DependencyInjection`. ViewModels are
  CommunityToolkit.Mvvm (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`). Navigation
  maps view-model types to pages via `DataTemplate`s.

## Key flows

1. **Diagnostic run** — `DiagnosticOrchestrator.RunAsync`: inventory → ping (gateway + target) →
   DNS benchmark → traceroute → HTTP/TLS → ports → LAN → bandwidth → MTU; results persisted per
   stage; quality score + findings computed; ≥Warning findings become timeline events.
2. **Monitoring loop** — `MonitoringEngine.StartAsync` creates a monitor session; each interval
   runs gateway ping + Internet ping + DNS + HTTP concurrently; `AlertRules` compares against the
   previous sample; sample + alerts persisted; UI receives samples via events marshalled to the
   dispatcher.
3. **Report generation** — `ReportService` loads a `SessionDetail` from SQLite, projects it into a
   `ReportDocument` (sections gated by `ReportSection` flags), renders headless chart PNGs, then
   writes all six formats.

## Threading rules

- All network I/O is async with `CancellationToken` flowing from the UI.
- UI collections are only touched on the dispatcher (`App.Current.Dispatcher.Invoke`).
- SQLite access is serialized per-call via short-lived connections (pooling disabled) with
  `busy_timeout=5000`.
- Live chart data lives in thread-safe `TimeSeriesBuffer`s with bounded capacity (decimation above
  ~4000 points keeps ScottPlot fast).
