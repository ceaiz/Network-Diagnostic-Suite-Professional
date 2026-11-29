# Changelog

## 3.0.0 — FINAL

Headline: the presentation layer is rebuilt from scratch on the untouched
2.9.2 engine. Every chart in the desktop app and the web dashboard now
renders from ONE shared ChartPanel model with provable invariants; the
shell runs on a design-token foundation with an automated contrast gate.
No engine, service, ViewModel, settings-schema or database change
(schema stays v5; no migration). This is the final version of the
project.

### The shared ChartPanel model (new, `NetworkDiagnostic.Core/Presentation`)

- **Series identity (§2.3A):** every series carries a stable unique Id;
  the model dedupes by Id (first wins, stable order) and builds the
  legend 1:1 from the deduped set. The 2.9.2 defect class — legends
  listing each series 2–5 times with double-drawn area fills, caused by
  per-segment LegendText on the legacy ChartView — is structurally
  impossible: no plottable receives a legend text and the renderer's
  legend is built only from the model.
- **Value integrity (§2.3B):** smoothing (Catmull-Rom) is gated to
  regularly-sampled segments and every emitted point is clamped first
  to its own segment's data range, then to the axis range; axes are
  computed from the raw data. A rendered line cannot overshoot the
  data or escape the plot frame (the 2.9.2 throughput-spike defect).
- **Gaps (§2.3C):** points split into segments at null values and at
  intervals > 3× the median sampling interval; smoothing never bridges
  a gap (the 2.9.2 gap-break behavior is preserved).
- **Labels (§2.3D/E):** axis labels are planned (flat → rotation →
  stepping) so visible labels cannot overlap, with elided labels kept
  reachable; donut labels are spread on a chord-exact minimum
  separation or fall back to a legend — the Protocol-share Http/Tcp
  collision and the Top-destinations IP smear are covered by tests.
- **Gauge (§2.3F):** a new WPF-native GaugePanelView draws from a
  GaugeModel whose stroked bounding box is contained in the frame by
  construction; the regression test measures the ACTUAL rendered arc
  bounds at five sizes (the 188.5-on-a-100-scale case included).
  This replaces the ScottPlot radial gauge behind the 2.9.x
  "arc outside its frame" failures (desktop Dashboard page).
- **Web dashboard:** rebuilt on the same model — a CP JavaScript
  module inside the page mirrors the C# model function-for-function
  (same fixtures pass against both) and every line chart draws through
  it; the legacy midpoint-quadratic smoothing path is deleted.

### Migration

All 15 legacy charts moved to ChartPanelView / GaugePanelView /
DonutPanelView / HeatmapPanelView (Dashboard, Monitoring ×7, History,
Traffic Inspector ×5, Reports data unchanged); the legacy ChartView
is deleted and no duplicate chart path remains active. The web
dashboard's six monitoring charts and gauge run on the shared model.

### Design tokens and contrast (§2.4)

Dark-theme secondary text brightened (#A9BCD2), a new TextMuted token
in both themes, and light-theme Accent/Info/Warning/Good corrections:
every text token now measures ≥ 4.5:1 against every surface it renders
on, in both themes, enforced by an automated CI gate (XAML themes +
chart palette + web CSS variables). A shared Layout.xaml token scale
(spacing, panel minimums, chart minimums, type sizes) underpins the
shell.

### Binding hygiene (§2.5)

Root cause found for the Reports "SessionRow { Id = 13, … }" dumps:
the app's custom ComboBox template does not honor DisplayMemberPath.
Both comparison selectors (and the Traffic Inspector adapter selector)
now carry explicit ItemTemplates bound to Name/Label, and a rendered-
output regression test fails if any ComboBox on any page renders an
object-dump pattern. Reports' actions column no longer clips the
"Weekly summary" button (fixed 220 px column → Auto + WrapPanel).

### CI quality gates (§2.6, Stage C)

Chart-invariant unit tests; the rendered-geometry gauge gate; the
binding-hygiene gate; a six-configuration layout matrix (1024×640,
1366×768, 1920×1080 × 100%/150% DPI) asserting no clipped buttons, no
horizontal escapes and surviving Name/Host columns on all four
chart-bearing pages; the token-contrast gate; and a web live-series
E2E proving every dashboard series payload is renderable by the
shared model.

### Integration audit (§3.1)

One defect found and fixed: the new chart views subscribed to the
theme event in their constructors but unsubscribed on Unload without
re-subscribing, so a re-loaded view would stop following theme
changes. All three ScottPlot/WPF hosts now use a guarded symmetric
Subscribe/Unsubscribe pair driven by Loaded/Unloaded, with a
regression test (ThemeLifecycleTests).

### Retired tests (superseded, stated honestly)

`ChartOverhaulTests` and `GaugeAxisTests` tested internals of the
deleted legacy ChartView (its axis-reuse and in-view smoothing/gauge
axes); they were removed with it. Their intent is covered by
ChartPanelModelTests (invariants), ChartPanelViewTests,
GaugeRenderBoundsTests (rendered geometry) and the layout matrix.

### RC smoke fixes (folded in before publication)

The first 3.0.0 RC (merge commit 46922dfa) passed CI and the
engine/live checks; the owner's §4 smoke then found presentation
defects, fixed in this same version before any tag or publication —
the RC form of 3.0.0 was never published. All fixes are
presentation-layer; the engine, services, ViewModels and database
are untouched, and the web dashboard's rendering path is untouched
(owner verdict: it passed §4 as-is).

- **Time axis (all charts):** the desktop chart panel never
  installed a date axis, so every x-axis tick rendered the raw
  OADate number ("46,355") instead of a time. The panel now installs
  the DateTime axis and formats ticks as HH:mm (same day) or
  "dd MMM HH:mm" (multi-day). Gate: `KindAndAxisRenderTests`.
- **Multi-target chart:** the default chart window is now the last
  hour (All remains available). Opening on All had compressed the
  live session — seeded with 24 h of persisted samples by design —
  into two point clusters at the edges of a day-wide axis.
- **Kind switching / Gauge (throughput showed 0.0):** the shared
  model now carries each series' RAW gap-split points beside the
  smoothed line emission. Bar, Step, Gauge and the cursor readout
  consume the raw points; the gauge shows the latest COMPLETED
  measurement (a point stamped in the current second is an
  in-progress per-second bucket, not a measurement). Gates:
  `ChartPanelRawSegmentsTests`, `KindAndAxisRenderTests`.
- **Hover readout flicker:** the cursor readout is now an overlay
  inside the plot area; it no longer sits in the toolbar's layout
  path, whose text-driven height changes moved the plot boundary
  under a stationary cursor and oscillated the hover state.
- **Country bar chart:** category axes are padded half a slot on
  both sides; the first/last bars (United States / Poland) and
  their labels no longer sit on the frame edge.
- **Traffic-by-process table:** slimmer numeric columns, a real
  minimum width + ellipsis/tooltip on the process-name column, and
  horizontal scrolling instead of silent clipping in the 380 px rail.
- **Tier 2 polish:** chart toolbars are slim and neutral with an
  accent-filled active range button; the Active Anomalies
  root-cause hint no longer renders above "No active anomalies."
  and its prose no longer repeats the "Likely cause:" hedge
  (EN + FA).

### Known open items at this entry's writing

- The 24-hour soak (§3.2 of the release brief) was REMOVED by the
  owner on 2026-11-28: no machine is available to run a real installed
  soak. Recorded in docs/LIMITATIONS.md; the closure report states it
  plainly.
- §3.5 (destination-enrichment 10 s warnings): the cause is inside
  protected components (evidence dossier in docs/LIMITATIONS.md).
  **Resolved by owner ruling 2026-11-29 — warn-once fix applied as
  an authorized bounded exception; no behaviour change.** The
  warning now fires once per timeout episode (latch resets after a
  successful enrichment); enrichment timing and results are
  unchanged. Gate: `EnrichmentTimeoutWarningTests`.
- Performance budgets and measurements: docs/TESTING.md §3.0.0.
- The RC + full owner smoke (§4) gate is absolute: no tag, no publish
  before the owner's explicit pass.

## 2.9.2 — 2026-11-27

Headline: a hotfix for the five defects in the owner's installed-2.9.1 RC smoke report, plus a bounded UI/UX polish pass. No database migration (schema stays v5), no new settings keys (one default changed, see Bug 1). The on-hardware part of Bug 1 is **pending owner verification**: the adapter logic is proven by unit tests and code evidence, but only the owner's machine (Windscribe VPN up) can confirm packets flow.

### Bug 1 — Live Traffic captures 0 packets behind a VPN; the watchdog misreads it as a stall

- **Root cause (proven from the owner's own diagnostics bundle):** the capture loop was alive and iterating (loop counter advancing) with captured = 0 / decoded = 0 / device frames = 0 across three watchdog restarts. The selected adapter delivered no frames: `ResolveDefaultInterface` picked the first Up non-loopback IPv4 interface with no default-route ranking, while the owner's traffic flows through the Windscribe (Wintun) tunnel. The watchdog was fed only the enqueued counter, so a live loop on a silent adapter was indistinguishable from a wedged pipeline and burned all its restarts rebuilding the same wrong session.
- **Ranked adapter selection (new):** `CaptureAdapterRanker` orders candidates by who owns the default route (detected via the OS's own route choice for a public destination) — a VPN/TUN adapter that owns the route ranks first; physical adapters next; a VPN without the route after them; purely virtual plumbing (Hyper-V/VMware/VirtualBox) last; loopback/down/address-less adapters are never candidates, and the silent `devices[0]` fallback is gone.
- **Active probing (new):** an Auto start tries the ranked candidates in order (~2.5 s each); a candidate that opens but delivers no frame is abandoned for the next, with one non-promiscuous retry per candidate on the pcap backend (some tunnel drivers deliver nothing in promiscuous mode). Every attempt is logged with device name, description and IP. If no candidate delivers, capture runs on the best-ranked adapter in the new **NoTrafficOnAdapter** state.
- **Watchdog separation (new):** a pure classifier (`CaptureHealthClassifier`) distinguishes Producing / NoTrafficOnAdapter / Silent from three signals the stage counters already publish (frames ever received, loop advancing, enqueued advancing). NoTrafficOnAdapter never consumes watchdog restarts — it surfaces once with actionable guidance (pick the VPN adapter or Auto; run as administrator; reinstall Npcap in WinPcap-compatible mode). Only a genuinely silent pipeline reaches the restart/give-up machinery. The stall-window default rises 3 s → 15 s as a secondary safeguard.
- **Adapter dropdown (new):** the Traffic Inspector's free-text Interface box is demoted to an advanced override; a dropdown lists Auto (recommended) plus every ranked candidate with its IP and default-route/VPN markers. The status line always names the exact adapter in use, and a live packets/s rate line joins the status header.
- **Tests:** `CaptureAdapterAndHealthTests` (ranking incl. VPN-owns-the-route, exclusions, the classifier truth table, a 5-minute simulated host loop that must never consult the watchdog on a silent adapter, the frozen-loop complement, the 15 s default).

### Bug 2 — Desktop chart smoothing artifacts

- **Root cause:** `ChartView` spline-smoothed every Line/Area series unconditionally (Smooth, tension 0.5) over the whole point set with no gap handling — over sparse/clustered timestamps the spline loops and overshoots below zero, and one polyline + gradient fill connected clusters hours apart. The legend's transparent background let data show through its text.
- **Fix:** series are prepared by `ChartSeriesPreparation` (Core): split into segments at gaps > 3× the median sampling interval (lines AND fills drawn per segment), spline smoothing only for regularly-sampled segments (interval CV ≤ 0.25, ≥ 4 points), and latency/loss/jitter values clamped at 0 (`NonNegativeY` on the monitoring/dashboard chart hosts). The min–max band and its Avg line follow the same rules. Same-day X axes show HH:mm ticks with the date once as the axis label. The legend gets an opaque theme card surface with a border.
- **Tests:** `ChartSeriesPreparationTests` (segmentation, regularity gate, clamp).

### Bug 3 — Web dashboard charts blank while stats are live

- **Investigation:** the current draw path was re-run headlessly (Node harness, stubbed DOM/canvas) against the owner's exact snapshot shape (7 samples, avg 109.1 ms): it draws correctly — so the failure lives in an unobserved branch, and the page made every branch unobservable: the SSE handler swallowed render exceptions in an empty catch, one chart's exception could blank the rest, a canvas first drawn at 0 size (hidden view) was never redrawn on resize/visibility/view-switch, and the page HTML was served with **no Cache-Control**, so a stale cached page from an older install could render against a newer server.
- **Fix:** every chart draw is isolated (`safeDraw`) and failures are logged to the console AND shown in a visible chart-error bar that clears on the next clean frame; zero-size canvases are skipped and redrawn via ResizeObserver, visibility changes and view switches; the page is served `Cache-Control: no-store`; the duplicated "· Running" label beside the Start/Stop buttons is removed (the state shows once, in the heading); zero-sample stat cards show "—" (Bug 5).
- **Tests:** `DashboardAssetsTests` pins (error surface, isolation, redraw hooks, single state label, zero-sample dashes), and `DashboardChartSeriesEndToEndTests` now also asserts the page is served no-store with the error surface present, on top of the existing verbatim-series assertions.

### Bug 4 — Multi-target grid hides the Name/Host columns

- **Root cause (arithmetic):** the grid's fixed columns summed to 398 px inside a rail whose minimum was 330 px; the star-sized Name/Host columns collapsed to zero — the two most important columns vanished and headers clipped.
- **Fix:** Name (MinWidth 90) and Host (MinWidth 100) can no longer collapse; fixed columns are trimmed (Group 64, Status 86, Latency 68, Sparkline 62, Last checked 76); the rail minimum rises to 400 px; when the minimums exceed the rail the grid scrolls horizontally instead of hiding columns; truncated Name/Host/Error cells tooltip their full text.
- **Tests:** `LayoutVerificationTests.Monitoring_TargetGridNameAndHostColumnsNeverCollapse` (Windows CI) asserts the minimums and the laid-out widths at 1920×1080 and 1280×720.

### Bug 5 — Misleading empty/initial values and always-enabled buttons

- **Root cause:** the monitoring header showed "Availability 100.0%" and "Stability 0/100" with zero samples (the reset writes 100/0 and the bindings formatted them verbatim), and the Start/Pause/Resume/Stop buttons bound only their commands — the view model's state-driven Enabled flags existed but were never bound, so every button looked available in every state. The multi-target buttons had no state tracking at all.
- **Fix:** header stats bind new display texts that show "—" until the first sample (raw values keep their engine semantics; the web stat cards got the same guard). All six buttons now bind their state-driven enabled flags (engine flags wired; multi-target flags added, driven by the actual multi-target state).
- **Tests:** `LayoutVerificationTests.Monitoring_ZeroSamplesShowDashes_AndButtonsFollowState` (Windows CI) asserts the dashes and the exact enabled matrix in the Stopped state plus the multi-target Running/Stopped transitions; `DashboardAssetsTests` pin the web guard.

### Phase 2 — bounded UI/UX polish

- Live Traffic status header: exact adapter (name/IP/markers), backend, counts and a live packets/s rate line; NoTrafficOnAdapter guidance in the banner.
- Web dashboard: chart-error bar, connection/state presentation unchanged (lamp + state pill already shipped), quick tools keep their inline validation/results; the new chart-error string is translated in the Persian page.
- Everything else in the polish list was audited against what already ships (chart empty states on both surfaces, themed web controls, responsive web layout, System Status self-check rows for Npcap/adapter state) and left as-is; the from-scratch UI rebuild remains locked for v3.0.

## 2.9.1 — 2026-11-27

Headline: a hotfix for the four defects in the owner's installed-2.9.0 smoke report — nothing else. No features, no database migration (schema stays v5), no new settings keys; an upgrade gate proves a 2.9.0 settings file and v5 database move to 2.9.1 untouched. Every fix is pinned by named regression tests.

### Item 1 — Live Traffic still stalls (watchdog fired, restarts never recovered)

- **What the 2.9.0 design could not do:** the only production signal was the ring-buffer count, and a watchdog "restart" was stop + start on the *same* `LiveCaptureService` instances — the same buffer, aggregator, ingest guard and attribution service, and the same device object out of the process-lifetime `CaptureDeviceList` singleton (stop closes that shared instance; start re-opened the very same object). Any stall living in that state survived every restart, and `StopAsync` awaited the capture loop with no timeout, so a loop wedged inside a frame handler would hang the restart itself. The owner's log is the fingerprint: the produced count froze at ~443 *across* restarts and only a full app restart (new process, new everything) recovered. Code-level elimination of the alternatives is recorded in `docs/TESTING.md`: the decoder is provably bounded (IPv6 extension walk capped, TCP/UDP length-checked), the ring buffer cannot block (bounded, drops on full), the aggregator holds no locks, attribution takes no lock that can deadlock, and the ingest guard already contains per-packet exceptions — a *hang* inside the per-packet path, or a wedged native capture handle below it, are the two candidates the old restart could never clear and could not distinguish.
- **Instrumentation (new):** every pipeline stage is now counted — device frames, loop iterations, captured, decoded, decode-dropped, attributed, enqueued, aggregated, plus buffer depth/dropped and ingest errors (`PipelineStageCounters`). The full stage line is logged on every watchdog stall, around every watchdog rebuild, and every 30 s while capture runs, so the Diagnostics Log alone shows which stage stopped.
- **True rebuild (new):** the watchdog restart is now `RestartSessionAsync` — a bounded stop (2 s; a wedged loop is abandoned, never awaited forever — `StopAsync` itself is bounded at 5 s), then *fresh* buffer/aggregator/guard/attribution instances, a refreshed capture device list (fresh device instances, a fresh native handle on open), then start. The stage counters are lifetime and deliberately *not* reset, and the watchdog is now fed the lifetime enqueued counter instead of the per-session buffer total (which froze at the dead session's total and would have reset on a rebuild, masking a still-dead pipeline as progress).
- **Give-up bundle (new):** when the watchdog gives up, a diagnostics bundle (stage counters + log tail + session info) is auto-saved into the Exports run folder (Logs section).
- **Tests:** `LiveTrafficPipelineTests` (stage accounting on a mixed ingest; the rebuild swaps every pipeline instance while lifetime counters keep advancing; a rebuild completes while an ingest caller is blocked mid-run and consumption then resumes into the new state) and a new DefectArchive soak: a 30-minute-equivalent home-network mix (HTTPS bulk TCP, DNS, ARP, broadcasts — 36,600 frames through the real ingest path) with zero watchdog fires, then a production stop, a demanded restart, a rebuild, and resumed production advancing past the pre-stall total.
- **Honest status:** the exact on-hardware trigger was **not** reproduced in the sandbox (no Windows/Npcap/hardware there). This item ships as *instrumentation + true-restart — pending owner verification*: if the stall recurs, the stage line in the log will name the dead stage, and the rebuild now replaces everything the 2.9.0 restart reused.

### Item 2 — Web dashboard charts empty while stats are alive

- **Root cause (proven):** the server chain was sound end to end; the SPA's window filter cut points at *(viewer's wall clock − selected window)*. Samples are stamped on the monitoring host, so any viewer clock behind the sample clock dropped *every* point — charts drew only the grid while the stat cards (computed from the same snapshot, unfiltered) stayed alive. Reproduced exactly with the real SPA under a Node harness: the owner's scenario (6 fresh samples, avg latency 104.3 ms) draws correctly, and the same samples stamped 2 h ahead of the viewer render nothing but "no samples yet". The window caption compounded it: it reported the *data span* ("Showing all available data (1 min)") regardless of the selected 5m window, and rendered the retention as "24 h 5 min".
- **Fix:** the window is anchored to the data (`windowAnchor`): the window ends at the newest sample, in `windowed()`, the retention prune, and the multi-target cut. Live behaviour is unchanged (the newest sample is ~now); a skewed viewer sees the data, and a stopped monitoring shows its last window with the note stating the newest sample's age. The note now names the selected window and the true in-window sample count.
- **Tests:** `DashboardChartSeriesEndToEndTests` (Windows CI; loopback is blocked in the sandbox) feeds known samples through real `TimeSeriesBuffer`s and the exact production mapping — extracted verbatim to Core `DashboardSeries.FromBuffer`, which `WebDashboardService` now calls — through a real `DashboardHttpServer`, asserting GET /api/snapshot and the SSE frame carry the exact `[unix, value]` points, stale series included (served verbatim; windowing is the client's decision).

### Item 3 — Web gauge geometry broken

- **Root cause (proven arithmetically):** `drawGauge` bounded the radius by the canvas's *full* height (`min(w/2 − 16, h − 44)`) around `cy = h/2 + 16`. At the gauge's real 800×190 frame that gives r = 146, cy = 111 — a stroked bounding box of y ∈ [−43.5, 222.7] in a 190 px frame, so only the arc's left/right edge slivers rendered (the owner's screenshot).
- **Fix:** `gaugeGeometry()` bounds r by the half-width, the space above cy, and the 270° arc's endpoint drop ((h − pad − cy)·√2). `WebGaugeGeometryTests` mirror the math and assert the stroked bounding box stays inside the frame at values 0, ~50, ~97, 100 across four frame sizes (and pin the old formula's violation numerically); `DashboardAssetsTests` pin the shipped JS to the same formula.

### Item 4 — Desktop layout defects (targeted fixes only)

- Monitoring header: the right-docked non-wrapping control stack ran into the page title — title and controls now sit in separate grid columns and the controls **wrap**.
- Chart toolbar: non-wrapping stack clipped its right end ("E...") — it **wraps** now.
- Chart grid: the four 220 px-minimum rows (~895 px) sat in the page's `*` row with no scrolling, so the gauge row was cut off by the viewport and unreachable — the grid now sits in a **vertical ScrollViewer** (rows keep their minimums and splitter resizing).
- Right rail: the multi-target card header wraps; the targets/anomalies grids' fixed column widths are trimmed (442 px of fixed widths in a ~330 px rail).
- System Status: the label column is widened 220 → 300 and every label wraps, so "Capture service construction (self-check)" no longer collides with its OK value.
- **Tests:** `LayoutVerificationTests` (GuiPerformanceTests, Windows CI) host both pages at 1920×1080 and 1280×720 (the 150%-DPI-equivalent layout) and assert non-overlap / in-page bounds / scroll-reachability on the named panels. WPF cannot run in the build sandbox, so these are CI-proven, not locally run.

### Forensic addendum — evidence read from the owner's own 2.9.0 install (application.log + data.db, 2026-11-27)

Three further defects, each proven by the owner's own logs, folded into this hotfix before release:

- **Pipeline evidence now persists to disk (Item 1 chain).** The owner's application.log covered the whole day with not one Capture/Watchdog line, and the database holds no diagnostics table: the watchdog and stage-counter lines went only to the in-memory Diagnostics Log, so the 14:54 stall's evidence died with the app exit at 16:02. All pipeline-evidence lines (watchdog stalls, the 30 s stage line, session rebuilds, give-ups, bundle saves) now go to the file log too (`TrafficInspectorViewModel` tees them to `ILogger` → `logs/application.log`). Test: `PipelineFileLogTests` drives the give-up path on the real composition and asserts the line is on disk.
- **Dashboard accept loop no longer leaks unobserved exceptions (Item 2 chain).** Three "Unobserved task exception — ObjectDisposedException at EndGetContext" entries, each right after a stop/start cycle: the loop awaited `GetContextAsync().WaitAsync(ct)`, and WaitAsync abandoned the inner listener task on shutdown; it faulted later, unobserved. The loop now awaits the listener task directly (every shutdown path closes the listener, which faults the pending get into the loop's own catch). Test: `DashboardServerLifecycleTests` runs stop/start cycles and forces finalization — any abandoned faulted task would raise `UnobservedTaskException`.
- **Dashboard tokens are stable for the process lifetime (Item 2 chain).** `WebDashboardService` regenerated both access tokens on every start; the owner's log shows repeated "Dashboard auth rejected (401) for /events" and "for /api/snapshot" after restarts — an already-open page kept the previous token, its feed died, and the charts sat empty until a manual refresh. This is a second, independent empty-charts mechanism alongside the viewer-clock window bug above. Tokens are now generated once at construction. Test: `DashboardTokenStabilityTests` asserts the token-carrying URLs are identical across a stop/start cycle.
- **Confirmed healthy by the same evidence:** the monitoring engine sampled continuously into the database (sessions 2 and 4, ~5 s cadence, no gaps) and `multi_target_samples` persisted 107 rows — the 2.8 FK fix works, and the stall is specific to the Live Traffic packet pipeline, not the monitoring engine.

## 2.9.0 — 2026-11-27

Headline: the release that answers the owner's installed-2.8.0 test report. Five reported defects are fixed first (Part 0), then a full end-to-end code audit (Part C, 29 findings), then the Monitoring UI overhaul and the remaining feature work (Parts A+B), and finally the name sweep (Part D) that leaves **Amir (ceaiz)** as the sole credit everywhere. Execution order was set by the owner; the remote monitoring agent was removed from scope by the owner and is not in this release. No database migration: schema stays v5, and an upgrade gate proves a 2.8.0 settings file and v5 database move to 2.9.0 untouched.

### Part 0 — the five owner-reported 2.8.0 defects

- **Live data dead until restart / stalls after ~5 packets — fixed by hardening, pending owner verification.** The 2.7.1 ingest hardening was already in place and the ring buffer, aggregator, enricher and attribution services audited as bounded and sound; the remaining unguarded consume path was in the Inspector view model: its 500 ms refresh tick had no exception guard (one persistent fault froze the list while capture ran on), its chart-tick latch could wedge shut forever, and a momentary `IsRunning` read tore down both timers permanently. All three are fixed, and a new deterministic **pipeline watchdog** (`PipelineWatchdog`, stall window configurable, 3 s default) now watches production counters in both the Inspector and the Monitoring engine: on a stall it restarts the pipeline in place and records the event in the Diagnostics Log, the System Status watchdog health row and the diagnostics bundle; after 3 consecutive failed restarts it gives up loudly with a section banner instead of spinning. Pinned by `PipelineWatchdogTests` (including the literal stops-after-5-packets scenario), two new defect-archive tests and an accelerated soak (18,000 packets through the real ingest path, watchdog silent while production lives, restart demanded when it stops). The specific on-machine trigger was never reproduced in the sandbox, so — as with 2.7.1 — this is stated plainly as hardening, settled by the RC smoke gate.
- **Several sections at once made the app heavy — mechanism found and fixed.** Singleton view models did full UI-thread rebuild work whether or not their section was visible (the Inspector rebuilt up to 500 packet rows and every chart every 500 ms; Monitoring re-rendered all charts the same way). Hidden sections now skip UI rebuilds entirely (Monitoring samples still record on the engine thread; the Inspector refresh is view-gated), chart animation is budgeted off when a render exceeds 60 ms, and chart render timings are recorded per chart. A Windows-CI budget test renders all 13 heavy-section charts together and asserts the pass p95 stays under 250 ms.
- **Leaving and returning to Monitoring reset the charts — root cause proven, fixed.** The shell hosts pages through data templates, so WPF destroys and recreates every chart view on navigation while the view models (and their data) survive as singletons; the views' kind/range state died with them. A persistent `ChartViewStateStore` now keeps each chart's kind + range under a stable key and restores it on recreation; pinned by a Windows-CI round-trip test.
- **Web dashboard traffic monitoring showed nothing — root cause proven, fixed.** The dashboard's broadcast trigger fired only on Monitoring view-model changes; the traffic payload rides the same SSE snapshot, so with Live Monitoring stopped the web Live Traffic section never updated after connect. The SPA also never polled the traffic endpoint and only stamped its liveness clock on stream open, flagging healthy streams as stalled. The service now also broadcasts on Inspector activity, the SPA polls `/api/traffic` every 2 s while the traffic view is active, and liveness updates on every message. A real end-to-end test (`WebDashboardTrafficEndToEndTests`: real HTTP server + traffic provider fed by the real capture ingest) pins both the endpoint and the SSE path; it runs on Windows CI (loopback is blocked in the build sandbox).
- **Monitoring charts small and cramped** — answered by the Part A overhaul below.

### Part C — full code audit (29 findings: 27 fixed, 2 kept with reasons)

The entire codebase was audited end to end. The two highest-severity findings: the **service host generated dashboard access tokens and threw them away**, so the headless dashboard permanently 401'd with the default require-token setting (tokens are now persisted and reused); and **`multi_target_samples` had no retention path at all** — the purge method had zero callers, so the table grew without bound (the retention service, startup purge and settings purge now all call it). Also fixed, among others: the GUI dashboard events feed was never populated; the multi-target monitor disposed its cancellation source under a possibly-live loop; network inventory collection blocked the UI thread ~14 s; traffic aggregator maps were uncapped; session import silently dropped traces/HTTP/ports/LAN/bandwidth/MTU/inventory and rewrote the session end time; stream reassembly could be forced into a ~2 GB gap allocation by crafted packets (now capped); the single-instance mutex could be released by a non-owner; pcapng reading had no size cap; `/api/tools/run` accepted unbounded bodies. Kept with recorded reasons: the inert `topology_snapshots` table (created by shipped migration v4 — editing a shipped migration would fork existing databases) and two test-fixture patterns that pass consistently on the Windows gate. The full findings list with severities and dispositions ships in the build record.

### Part A — Monitoring UI overhaul

The Monitoring page is rebuilt: charts are large, splitter-resizable panels in a grid (latency full-width, then loss/jitter, DNS/HTTP, gauge/multi-target pairs) with three size presets (Compact / Comfortable / Large, persisted); the multi-target overlay is a first-class chart panel beside the gauge; the targets and anomalies grids are fully sortable (sorts persist across visits) with per-row sparklines native in the targets grid; the overlay series order is switchable (name / latency / status); the events list gains a newest/oldest toggle. The Inspector's grids already sorted; its packet list intentionally stays capture-ordered.

### Part B — features

- **ETW DNS attribution (item 8):** a real-time consumer of the Microsoft-Windows-DNS-Client ETW provider (native ETW session + TDH property decoding, no new dependencies) feeds a bounded observation store; the payload parser and the query correlator are pure and unit-tested. The Inspector's packet detail now states the attribution source honestly — ETW, connection table, or unknown. Graceful fallback: any ETW failure (non-Windows, no elevation, provider differences) leaves the existing attribution untouched. Runtime ETW behaviour is unverified in the build sandbox (no Windows ETW there) and the provider's exact payload field set is handled tolerantly for the same reason; both are stated in `docs/LIMITATIONS.md`.
- **Smart brain completion (item 9):** anomaly desktop notifications were verified already wired (both engines → notification service, desktop + optional sound). The missing half is added: a **weekly local smart summary** — notable events, top targets, repeated messages, learned baselines and outages from the local database — generated into Exports/Reports on demand (Reports section button) and automatically in the background when the last one is older than a week. Local only; nothing leaves the machine.
- **Deep packet completion (item 10):** the Inspector gains a **filtered-view pcapng export** (exactly the rows the active filters show), a **conversations CSV export**, and a **per-flow pcapng export** for the selected conversation. (Follow Stream for UDP already existed since 2.6.0 and is regression-tested.)
- **Localization + interaction pass (item 12):** the string dictionaries hold **998 keys in each of EN and FA** with key and placeholder parity enforced; a new gate proves every XAML-referenced string key exists in both dictionaries; a WCAG AA contrast gate now covers the text/surface colour pairs in both themes — and caught a real failure: white text on the dark theme's accent was 3.27:1, fixed to 5.83:1 (dark foreground on accent fills). RTL flow direction and the shared keyboard focus visual were verified in place.

### Part D — name sweep

Every occurrence of the former co-credit name is removed from source, tests, comments, docs, README and this changelog's conventions; the sole credit is **Amir (ceaiz)**. The defect-pinning test convention whose old name happened to contain the same substring is renamed the **defect archive** (`DefectArchiveTests`), so a repo-wide case-insensitive search for the removed name returns exactly **0** hits.

### Verification (local, build sandbox)

Full build 0 warnings / 0 errors. UnitTests **804/804**; GuiAssetTests **44/44**; PerformanceTests **2/2**; IntegrationTests **73 pass + 32 environmental of 105** (the environmental set is the sandbox loopback set: dashboard-HTTP and SNMP live-agent cases plus the new web-traffic end-to-end test — all run on Windows CI). The 2.8.0→2.9.0 upgrade gate passes locally (2/2). Windows CI numbers are recorded in a follow-up docs commit when the release run completes, as with 2.8.0.

## 2.8.0 — 2026-11-26

Headline: the release that **settles 2.7.x**. There is no separate 2.7.1 release — everything the unshipped 2.7.1 hotfix carried is here, plus the two new defects reported on 2.7.0 (the Multi-Target **SQLite FOREIGN KEY fault** that silently emptied the multi-target charts, and the **gauge/date-axis ScottPlot error**), the **complete removal of the webhook alert channel**, a **full chart overhaul** on desktop and web (look + interaction items 1–6 and new chart types 7–10, Multi-Target charts included), **Live Traffic parity in the web dashboard**, and the closing small items (item 25 zero-out of `docs/LIMITATIONS.md` included). Acceptance criterion set by the owner for the Multi-Target fix: it is not done until multi-target data actually renders on the charts — the persisted samples now feed the desktop overlay chart, the per-row sparklines and the web grid history, and the RC smoke checklist verifies exactly that on screen.

### Carried in from the unshipped 2.7.1 hotfix

- **Live Traffic capture silent-death hardening** — per-packet processing in both capture loops (SharpPcap and raw socket) runs through `PacketIngestGuard`: isolated bad packets are counted and skipped, and only 50 consecutive failures stop capture — visibly (`LastError`, `IsRunning` false, Diagnostics Log entry, section-health record), never silently. A safety net around the whole pcap loop does the same for any non-packet escape. The original trigger was never identified (the failure could not be reproduced in the sandbox or on CI), so this remains **fixed by hardening — pending owner verification** on the installed build; the 2.8.0 RC smoke checklist is where it is finally settled.
- **Tools silent-failure elimination** — no composition or dispatch defect was ever found (proven against the verbatim 2.7.0 registration block); what was removed is the *silence*: a failed tool run raises the in-section error banner and a Diagnostics Log entry, the startup self-check verifies the Tools services on every launch, and per-tool smoke tests execute every tool's primary command in CI. Also **fixed by hardening — pending owner verification**, settled by the same RC smoke gate.
- **Verification guardrails** — a DI composition test over the app's real registration code path (`AppServices`, shared by app and test), an end-to-end Traffic test through the real ingest pipeline (`LiveCaptureService.IngestFrame`: decode → attribution → buffer → aggregator → list model), adversarial attribution tests, and per-tool smoke tests (DnsApply excluded from execution only: it writes the machine's DNS settings).
- **Section health + diagnostics bundle** — the System Status page shows per-section health (Live Traffic Capturing/Stopped/Error + last error, Tools services OK/Failed, startup self-check results), and **Copy diagnostics bundle** (System Status button + each error banner) copies one text bundle: app version, OS, Npcap status, GeoIP status, section health, ingest error count and the most recent Diagnostics Log entries.
- **In-section error banner** — a reusable banner at the top of the Traffic Inspector and Tools sections on startup or primary-operation failure: plain-language localized (FA/EN) error plus a "Copy diagnostics" action. A blank silent page is henceforth a bug, not a state.

### Part B — the two new 2.7.0 defects, root-caused and fixed

- **Multi-Target "SQLite Error 19: FOREIGN KEY constraint failed" (defect-archive 26) — root cause found and fixed.** Sessionless multi-target events were recorded with `session_id = 0`, which FK-fails against `sessions(id)`; the grid showed live status/latency but the samples failed to persist, so the multi-target charts stayed empty. Fix: sessionless events now record `NULL` (the schema column is nullable with `ON DELETE SET NULL`). Regression tests: `MultiTargetFkFaultTests` (sessionless event records with null session; monitor alert for a UI-created target persists and reads back; an event with a real session still records that session).
- **Multi-Target samples persistence (schema migration v5)** — per-target latency samples are now persisted to the new `multi_target_samples` table, and a chart query over the persisted rows feeds every multi-target chart: the desktop combined overlay chart (seeded from the store, then extended live), the per-row grid sparklines, and the web dashboard's grid history + overlay. `MultiTargetSamplesPersistenceTests` pin write → read-back → chart-query behaviour. The charts render **persisted** data, not just the live in-memory window — this is the owner's acceptance criterion, and the RC smoke checklist checks it on screen.
- **Gauge / date-axis "Date axis must have a ITickGenerator generator" (defect-archive 27) — root cause found and fixed.** A reused plot kept ScottPlot's DateTime bottom axis from a previous time-series render; the gauge/bar renderers then called `SetTicks`, which throws `ArgumentException` on a date axis and surfaced as the Unexpected-error popup. Fix: `RenderGauge`/`RenderBars` restore `NumericTicksBottom` before tick work (the frameless renderers likewise restore cartesian axes for the next render on the reused plot), and chart construction failures are routed through the Diagnostics Log (Charts category) + a `RenderFailed` signal + inline text instead of the popup. Regression tests: `GaugeAxisTests` (Windows CI) cycle every chart kind — line/area/bar/step-line/gauge/categorical bars/pie and kind-to-kind transitions on one reused plot — and require no render failure.

### Part C — webhook removal

- **The generic webhook alert channel is removed completely** — channel, payload shaping (Generic/Discord/Slack), settings UI, DPAPI-protected URL storage and its tests are gone. The remaining alert channels are in-app alerts and Windows desktop notifications with optional sound. Settings files written by older versions still load: the webhook keys are ignored on load and never written back (pinned by the upgrade tests below). A full-tree sweep finds zero webhook code references in `src/`; the only remaining mentions are the legacy-load regression fixtures, historical changelog entries and the removal notices in the docs.

### Part D — chart overhaul (desktop + web)

One design language for both surfaces: `ChartPalette` (series/semantic/chrome/heat-ramp values, typography, gauge zone fractions) and `ChartSeriesMath` (pure banding/smoothing/range/heatmap/sparkline/crosshair/threshold algorithms) live in Core as the single source the desktop `ChartView` and the web canvas charts both consume; web palette literals are pinned to the Core palette by GuiAssetTests.

- **Look (items 1–6):** gradient area fills (desktop: layered-alpha bands — ScottPlot 5.0.47 has no native gradient fill, see LIMITATIONS; web: true linear gradients), spline smoothing, animated transitions (same-shape snapshots interpolate over ~180 ms ease-out; shape changes snap), arc gauges with color zones (270°, shared zone fractions, centre digital readout) replacing the bar gauge, a unified crosshair tooltip (one timestamp, every series' value), a time-range selector (1m/5m/1h/24h/All), and dashed threshold lines + event/disconnect markers.
- **New chart types (items 7–10):** min/avg/max band charts (Monitoring latency, Dashboard latency, web latency), a traffic hour-of-day × day heatmap, multi-target per-row sparklines, a multi-target combined overlay chart, and a GeoIP destination country chart in the Traffic Inspector ( fed by the existing local DB-IP enrichment).

### Part E — web dashboard Live Traffic parity

- New server endpoints `GET /api/traffic` and `GET /api/multi-targets` (token-guarded like every `/api` route; **503 when the host wires no provider** — the GUI host wires both; the Windows Service host wires neither in 2.8.0, see LIMITATIONS). Both payloads are also embedded in the SSE snapshot (targets history refreshed on a ≤ 10 s cadence).
- The web dashboard gains a **Live Traffic section** (multi-series throughput, protocol donut, destination bars, GeoIP country bars, hour-of-day heatmap) and **Multi-Target parity in Live Monitoring** (status grid with per-row SVG sparklines fed by persisted history + combined overlay chart with threshold line and disconnect markers). Web latency charts get the same band/threshold/marker treatment, the stability score becomes an arc gauge, multi-series charts get unified crosshair tooltips, and the range selector matches the desktop (1m/5m/1h/24h). Light theme follows `prefers-color-scheme` using the shared palette's light tokens.

### Part F — small items and release gates

- **Traffic CSV Info column (item 21)** — the packet CSV export gains an `Info` column (the application dissection summary, including DNS query names), appended last so existing column positions are unchanged; a DNS-row regression test pins it.
- **De-flaked tests (item 22)** — the remaining sleep-based `MonitoringEngineTests` waits (persistence-failure, recorder-failure, happy-path, blocked-probe-entry) now poll for the observable condition (`WaitUntilAsync`), the same pattern as the 2.7.0 de-flake. No production code changed.
- **STARTUP INIT investigation (item 23) — finding: measurement artifact.** The elevated CI figure (3,141.9 ms on run #127 vs 992.0 ms for 2.6.0) is an in-process proxy measured inside an already-warm, shared-runner test host — not a cold start. A new fresh-process harness (`tests/ColdStartHost`, not part of the solution build) measures the true non-UI init path (settings load, database open + full migration chain, capture/GeoIP construction): **process wall 153–187 ms; in-process init 106–146 ms on a fresh database / 90–97 ms warm** (sandbox CPU). The WPF segment (window creation, XAML, first render) cannot run off Windows and stays measured on CI via the app's own StartupTimeline + the GuiPerformance suite — see `docs/TESTING.md` and `docs/LIMITATIONS.md`.
- **Real DNS egress leak check (item 24a)** — alongside the existing answer-comparison check, diagnostics now compares resolver *egress*: a `myaddr`-style probe reads the egress resolver seen for the system path and for each configured server; a mismatch is reported as a leak, a failed probe as inconclusive — never as "no leak". Covered by test-double tests (`DnsEgressLeakCheckTests`).
- **In-app HTTPS certificate-trust guide (item 24b)** — the Settings dashboard section now carries a plain-language guide to trusting the dashboard's self-signed certificate (6 new localized FA/EN strings, parity kept, pinned by a GuiAsset test).
- **Defect archive (item 26)** — the four 2.7 defects are pinned by explicitly named permanent tests with a defect-to-suite mapping in `DefectArchiveTests`: clock axis mismatch, multi-target input, traffic silent death, tools silent failure. The two 2.8 defects carry their own defect-named suites (`MultiTargetFkFaultTests`, `GaugeAxisTests`).
- **Upgrade gate** — `UpgradeFrom270Tests`: a real 2.7.0 `settings.json` loads preserving values and dropping the removed webhook/legacy keys, and a v4 database migrates to v5 with sessions and events intact.
- **LIMITATIONS item 25 zero-out** — every entry in `docs/LIMITATIONS.md` now carries a disposition: fixed in 2.8.0, or formally declared permanent with its reason stated. No open-ended entries remain.
- **PR #29 (PDFsharp 6.5.0) untouched** — still open, never fully green; 2.8.0 builds against PDFsharp 6.2.2 (see LIMITATIONS for the disposition and the live-verification sequence).

### Verification

- Local (packaging sandbox, standalone xUnit console runner): build **0 warnings / 0 errors**; **UnitTests 779/779**; **GuiAssetTests 42/42** (FA/EN dictionary parity at **975 keys** per dictionary); **PerformanceTests 2/2**; **IntegrationTests 67 pass + 31 environmental** of 98 (the loopback-blocked dashboard/SNMP set — the same set, by name, as every prior release; they pass where loopback works).
- **Pending the release run:** the Windows CI totals (including the Windows-only GuiPerformanceTests — composition, per-tool smoke, end-to-end Traffic, `GaugeAxisTests`, `ChartOverhaulTests`, `StyledCharts_RenderWithinBudget` — and the STARTUP INIT line) are **pending-CI** and are not claimed here. No CI-only number in this release is invented.
- **On-screen verification** happens through the RC smoke gate: the RC build is installed over 2.7.0 and `docs/OWNER-SMOKE-CHECKLIST.md` is run **before tagging**. Until that gate passes, the two carried-in hardening fixes stay marked pending owner verification (above) and no release is called complete.

## 2.7.1 — 2026-11-26 — HOTFIX for the two v2.7.0 regressions

**Regression 1 — Live Traffic (Inspector) completely dead: no packets, no charts, no log entries, no error.** Root cause: the capture loops processed every packet **unguarded**. Any exception in per-packet processing faulted the SharpPcap loop's task; the fault was never observed or logged, and the service kept reporting `IsRunning` behind a dead loop — a permanently blank Inspector with zero trace anywhere. v2.7.0 had placed brand-new code in that unguarded path (the attribution rework: last-known-owner cache, wildcard matching, honest classification, run against the real Windows connection tables and real traffic), which is the class of change that exposed the hole; the pre-2.7 per-packet code was years-stable. The defect could not be reproduced in the sandbox or on CI (the full composition resolves and the real pipeline passes end-to-end tests with synthetic frames), so the fix is a hardening fix, verified by new regression tests and pending owner verification on the installed build:

- **Per-packet fault containment (`PacketIngestGuard`)** — both capture loops (SharpPcap and raw socket) now run each packet through a guard that counts failures, tolerates isolated bad packets, and only stops capture after 50 consecutive failures — and then **visibly** (`LastError` set, `IsRunning` false), never silently. A safety net around the whole pcap loop does the same for any non-packet escape.
- **The failure is now surfaced three ways**: the Inspector shows an in-section **error banner** (item below), the first ingest failure of a run is written to the **Diagnostics Log**, and the failure is recorded in the section-health registry shown on System Status.

**Regression 2 — Tools section did not work at all.** Investigation result: **no composition or dispatch defect found** — every one of the Tools services and the view-model resolve and construct through the app's real registration code path (proven by a verbatim-registration harness during the investigation and now pinned by the new composition test), the 2.7.0 Tools diff was cosmetic (icon paths), and the run dispatch with its per-tool error handling is unchanged from 2.6.0. The failure is therefore **not reproduced and not root-caused to a code line**; what the hotfix eliminates is the *silence*: a failed tool run now also raises the section error banner and a Diagnostics Log entry (before, it only changed the output text, which reads as "the whole section is dead"), the startup self-check verifies the Tools services on every launch, and per-tool smoke tests (below) execute every tool's primary command in CI. Marked **fixed by hardening — pending owner verification**.

### Silent-failure elimination (both regressions, app-wide for section startup)

- **Startup self-check** — at startup the app verifies the capture service can be constructed and the Tools / Traffic Inspector view-models resolve; results are recorded in a new `SectionHealthRegistry`, shown on the System Status page, and any failure is written to the Diagnostics Log with the exception.
- **Shared composition root** — the DI registrations moved from `App.OnStartup` into `AppServices`, one code path used by both the app and the new composition test, so test and app cannot drift apart. (Registration set verified identical to 2.7.0's, plus the two new hotfix services.)

### Verification guardrails (new tests)

- **DI composition test** — builds the container exactly as the app does and resolves every registered service plus all 12 navigation view-models and MainWindow. Against the v2.7.0 baseline registrations it **passes** (verified with the verbatim baseline registration block during the investigation — composition was not the root cause); it now stands as a permanent guardrail so a future removal cannot break composition silently.
- **End-to-end Traffic test** — synthetic frames through the real pipeline entry point (`LiveCaptureService.IngestFrame`: decode → attribution → buffer → aggregator → Inspector list model), asserting the list ends up **non-empty** and the chart data carries the traffic. Before this hotfix no test exercised the real ingest path (the latency tests fed the buffer directly) — part of how the regression shipped behind green CI. Plus adversarial attribution tests (IPv6, port-less protocols, missing IPs, wildcard/edge owner rows) proving the per-packet attribution path classifies instead of throwing.
- **Per-tool smoke tests** — every tool's primary command executed against the real composition with fast local inputs (DnsApply excluded from execution: it writes the machine's DNS settings).
- **Owner smoke checklist** — `docs/OWNER-SMOKE-CHECKLIST.md` (waived by the owner for this release on 2026-11-26; kept for future releases).

### Small additions

- **System Status section health** — Live Traffic (Capturing / Stopped / Error + last error text), Tools services (OK / Failed + which), capture-service construction and Inspector results from the startup self-check.
- **Copy diagnostics bundle** (System Status button + each error banner) — one text bundle: app version, OS, Npcap status, GeoIP status, section health, ingest error count, and the most recent Diagnostics Log entries, to the clipboard.
- **In-section error banner** — a reusable banner at the top of the Traffic Inspector and Tools sections when startup or a primary operation fails: plain-language localized (FA/EN) error plus a "Copy diagnostics" action. Blank silent pages are henceforth a bug, not a state.

### Release notes

- Version **2.7.1** in `Directory.Build.props` only. Localization **969 keys per dictionary** (958 + 11 new for the banner, section health and bundle strings; FA/EN parity verified).
- Local verification: build **0 warnings / 0 errors**; **UnitTests 769/769** (756 + 13 new), **GuiAssetTests 36/36**, **PerformanceTests 2/2**, **IntegrationTests 59 pass + 27 environmental** (sandbox loopback block, unchanged). The new composition / tool-smoke / end-to-end tests live in the Windows-only GUI test project (8 tests there now) and run on Windows CI — CI totals pending the release run.
- The v2.7.0 fixes are **not** reverted: TimestampPolicy clock, Multi-Target input, unified icons and attribution honesty all stand, with their regression tests green. PR #29 (PDFsharp) untouched. The installer workflow's `makensis` path fix is unchanged.

## 2.7.0 — 2026-11-26

Headline: a **cleanup + stability + UI modernization** release. All four owner-reported defects (Live Monitoring clock, Multi-Target settings input, dashboard icons, Live Traffic delays/stale charts/missing programs) are fixed at their root causes with regression tests; the Topology section, the Analysis tab and dashboard rearrangement are **removed**; and the UI is unified — completed light/dark themes, one vector icon system, a global network health bar, a Ctrl+K command palette, named settings profiles, a low-resource mode, a System Status page, and completed automatic history retention.

### Phase 0 — the four owner-reported defects

- **Live Monitoring clock (owner-reported) — root cause found and fixed.** `ChartView` converted sample times with `UtcDateTime.ToOADate()` while ScottPlot's axis labels are naive wall-clock values and the chart tooltip used local time — so the axis showed UTC while everything else showed local time. Fix: a single conversion point (`NetworkDiagnostic.Core/Time/TimestampPolicy.cs`) now serves ChartView and the timeline view model; the storage/retrieval lifecycle was audited offset-safe (round-trip "O" format, InvariantCulture). Eight deterministic tests pin the behaviour under controlled timezones (UTC, UTC+3:30, UTC−5, with DST parametrization). GUI rendering itself is verified on Windows CI.
- **Multi-Target settings input (owner-reported) — root cause found and fixed.** A *new* defect, distinct from the 2.6 apply bug: the implicit DataGrid style in `Themes/Controls.xaml` set `IsReadOnly=True` globally and the Settings monitor-target grid never overrode it, so no cell could be edited at all. Fix: the global setter is removed, every display grid declares `IsReadOnly` explicitly (a GuiAssetTests guard pins this), and the settings grid is explicitly editable. Hardening: a new `TargetHostValidator` (hostname/IPv4/IPv6 with a reason enum) — `SettingsViewModel.SaveAsync` now **blocks the save with a localized message** for invalid hosts or duplicates instead of silently dropping rows.
- **Dashboard icons (owner-reported) — unified.** Two mixed icon systems (Segoe MDL2 font glyphs vs vector paths) are unified onto the existing 24×24 stroke vector paths: navigation items carry an `IconPath` rendered by a single bound Path (the old template stacked 13 title-string DataTriggers — a title rename could silently hide an icon), and all 27 tool glyphs are now distinct vector paths. The web dashboard was investigated and proven sound (well-formed SVGs, `/icon.png` genuinely served) — unchanged. GuiAssetTests grew from 20 to 36 over this release, covering every nav/tool icon.
- **Live Traffic pipeline (owner-reported) — instrumented, then fixed.** Monotonic-clock instrumentation proved the in-process pipeline innocent (~0.06 ms median synthetic ingest→aggregate). The real causes were UI-side: (1) **delay** — the Inspector view model's timers ran at `DispatcherPriority.Background` and starved under render load; they now run at Normal priority. (2) **Stale/wrong charts** — the chart tick was `async void` and overlapping ticks let a slow enrichment overwrite fresher data; ticks are now non-reentrant and sequence-gated (`SnapshotSequenceGate`). (3) **Missing programs** — four attribution gaps in `ProcessAttribution`: wholesale owner-snapshot replacement (now a 30 s last-known-owner cache), exact-address matching that missed wildcard listeners, a PID-only name cache that stuck on nulls and PID reuse (now keyed with process start time), and PID 0/4 traffic left unclassified (now an honest Attributed/System/Unknown/Unavailable classification). `CAPTURE-TO-DISPLAY` median/avg/p95/max lines were added to the Windows GUI performance artifact; first measured values come from this release's Windows CI run.

### Phase 1 — removals

- **Dashboard rearrangement removed** — `WidgetOrder`, the `DashboardWidgetOrder` setting and the move commands/UI are gone; the dashboard has a fixed layout.
- **Topology section removed entirely** — page, view model, TopologyView, `TopologyService`/snapshot/differ, domain topology models, topology snapshot storage, the web dashboard's topology view + `/api/topology` route, service wiring, the rediscovery setting and the nav entry. The SQLite migration that created `topology_snapshots` is intentionally kept (historical schema; existing databases keep loading) — only the code that read/wrote it was removed. **Retained as genuinely shared:** `LanDiscoveryService` (device watch/discovery used by Diagnostics, session history, search and reports) and `RouteMapView` (renders traceroute routes for the Tools page).
- **Analysis tab removed** — `AnalyticsPage` + `AnalyticsViewModel` + nav entry. The Analytics project, `AnalyticsEngine` and the smart-brain services (baselines, anomaly detection, root-cause hints, history Q&A, session comparer, speed-quality evaluator) are **retained**: Diagnostics and Reporting depend on them.
- 14 files deleted; 57 localization keys per dictionary removed with the features. Settings files carrying the removed keys load normally and drop them on next save.

### Phase 2 — UI modernization

- **Design system + themes completed** — hardcoded colors eliminated from page XAML (10 literals → 0, guarded by a new GuiAssetTest; chart series palettes kept as deliberate fixed categorical colors). A real bug fell out of the audit: `PlotTheme` had no callers, so charts never followed a runtime theme switch — `ThemeService` now applies it on every swap and charts repaint live. Shared TabControl/TabItem styles added (the Inspector's tabs previously rendered default light chrome in both themes). Theme choice persists and switches without restart.
- **Global network health bar** — a slim shell bar on every page: 0–100 score computed by the **existing** `IQualityScorer` over live monitoring samples (multi-target snapshots as fallback), a plain-language status (Excellent/Good/Degraded/Poor, bands documented in code), the active settings-profile name, and a low-resource indicator. With no live data it honestly shows "No data" — never a fabricated score.
- **Ctrl+K command palette** — the quick-run overlay upgraded to a full palette over a pure, unit-tested action model: navigation to all 12 pages, theme toggle, language switch, monitoring start/stop, and one entry per tool. Only actions that exist in the app are listed.
- **Named settings profiles** — create/rename/delete/switch, persisted inside settings; switching goes through the existing safe live-apply path (settings save → `ApplySettingsAsync`, no second apply implementation, no duplicated monitoring loops). Profile snapshots are DPAPI-protected exactly like top-level settings (webhook URLs / SNMP credentials are never written in plaintext), and ordinary settings saves no longer wipe the profile registry.
- **Low-resource mode** — a persisted toggle that multiplies UI refresh cadences ×3 (Live Monitoring chart re-render, Inspector packet-list and chart timers). Capture itself, the ring buffer and probe intervals are never touched — no data is silently discarded. The health bar shows when the mode is on.
- **System Status page** — app version, OS, Npcap status/version (probed through the same SharpPcap detection capture uses), GeoIP availability + last refresh, database size/availability, and the 10 most recent Diagnostics Log entries. Anything undeterminable shows "Unavailable"; the page never throws.
- **Automatic history retention completed** — the retention period (days, 0 = keep everything) now prunes **sessions and network events** in bounded 500-row batches, at startup and every 4 hours while the app runs; records newer than the cutoff are never touched. (Before, the startup pass deleted sessions in one unbounded operation and network events were never pruned at all.)

### Phase 3 — dependencies and localization

- **PDFsharp stays on 6.2.2.** PR #29 (6.2.2 → 6.5.0) remains open and unmerged: its most recent observed CI run failed and the branch never reached a fully green state, so it is not merge-eligible; no PDF code was adapted to the 6.5.0 API.
- **Localization: 958 keys per dictionary** (FA/EN parity and placeholder parity verified), net of the Phase 1 removals (−57) and the Phase 2 additions (health bar, palette, profiles, System Status, retention).

### Verification (local, pre-release)

- Build: **0 warnings / 0 errors** (Release, full solution).
- Local test suites via the standalone xUnit console runner: **UnitTests 756/756**, **GuiAssetTests 36/36**, **PerformanceTests 2/2**, **IntegrationTests 59 pass + 27 environmental failures** (sandbox loopback block — the same 27 as every prior release; they pass where loopback works).
- Windows CI totals, GUI performance lines (including the new CAPTURE-TO-DISPLAY metrics) and the installer are produced by the release CI run after owner approval.

## 2.6.0 — 2026-11-26

Headline: the Traffic Inspector grows **Wireshark-level deep packet analysis** (dissection tree, follow-stream, conversations, pcapng), and monitoring gains a **smart brain** — per-target baselines learned from your own history, anomaly detection with plain-language root-cause hints, and a local history Q&A in Persian and English. Telegram, email notifications and the plugin system are **removed**. A full-codebase audit (round 3) opens the release, including the fix for the owner-reported Multi-Target apply bug.

### Phase 0 — full audit round 3 + removals + the Multi-Target apply bug

- **Multi-Target apply bug (owner-reported) — root cause found and fixed.** Saving multi-target settings *did* persist them (verified field-by-field through the real settings service), but a **running** session could never receive them: `MultiTargetMonitor` captured its targets/interval once at start, had no reconfigure API, and threw if started twice — while the GUI's settings-changed handler only re-seeded the grid when stopped. Saving therefore changed the file and changed nothing on screen, forever. Fix: `MultiTargetMonitor.ApplySettingsAsync` (safe stop → prune → restart from the new settings, pause preserved, clean stop when the feature is disabled), `TargetStatusTracker.RetainTargets` (a restart also no longer leaves zombie snapshots of removed targets), the GUI routes settings changes into a live session with a localized "settings applied" status, and the Windows Service host's settings handler now applies the same way. Six regression tests pin the whole chain (persist → reload, live target switch, disable-stops, paused-stays-paused).
- **Telegram removed completely** — the bot, `/status` `/targets` `/report` commands, the Telegram alert channel, its settings UI and its DPAPI token handling are gone (`TelegramStatusService` deleted). Settings files that still contain the old sections load normally; the values are dropped and never written back.
- **Email notifications removed completely** — the SMTP alert channel, its settings UI and password handling are gone. The weekly report no longer sends anything (see the local-PDF item below).
- **Plugin system removed completely** — manifest catalog, runner, Tools entry and settings are gone (`PluginCatalog`/`PluginRunner`/`PluginManifest` deleted). Alert channels that remain: in-app alerts, generic webhooks, and the new desktop notifications (below). A regression test proves legacy settings JSON with all three removed sections loads cleanly and keeps the webhook configuration.
- The rest of the audit covered the areas each phase touched; the remaining fully-defensive catches in the tree were re-reviewed and are the documented event-invoke/last-resort patterns from earlier rounds. No new `.editorconfig` exceptions or suppressions.

### Phase 1 — deep packet analysis in the Traffic Inspector

- **Protocol parsers** — typed, span-based, fuzz-hardened parsers for DNS (queries/responses, compression-pointer-safe), HTTP (method/host/URI/status) and TLS (ClientHello SNI, legacy + supported versions, ALPN; ServerHello selected version; now also attempted on port 853/DoT). Results are attached to every decoded packet and projected into the existing detail fields.
- **Dissection tree** — selecting a packet shows a Wireshark-style expandable tree of its layers and fields (Ethernet/VLAN, IPv4, IPv6 + extension headers, TCP/UDP/ICMP/ARP, DNS/HTTP/TLS) with byte offsets, built by the same decoder classification so a mislabelled raw-IP frame dissects exactly as it decodes. The capture buffer now retains each packet's raw frame (capped at 16 KiB per packet) to make this possible.
- **Conversations / Flows view** — an aggregated, sortable, filterable table of 5-tuple flows (endpoints, per-direction packets/bytes, duration, protocol, top process, dominant application protocol); selecting a flow filters the packet list to it.
- **Follow TCP Stream** — sequence-ordered payload reconstruction for both directions (retransmissions resolved first-captured-wins, gaps zero-padded rather than silently closed), with the UDP datagram equivalent, in a dedicated view with direction-separated panes.
- **pcapng save/open** — save the capture buffer to `.pcapng` (one interface block per link kind) and open existing `.pcapng` files back into the Inspector for offline analysis through the exact same decode path as live capture (raw-IP link types included). Corrupt files produce one plain localized error; the technical detail goes to the Diagnostics Log.
- **Inspector conveniences** — an "Application" column (DNS query / HTTP method+host / TLS SNI), the text filter now matches those fields too, quick-filter chips (DNS only / HTTP only / TLS only / selected process), one-click copy of packet details, and keyboard shortcuts (Ctrl+Space pause/resume, Ctrl+L clear buffer).
- 50 new tests: byte-level fixtures for every parser (incl. truncated/malformed sweeps), dissection-tree shape, conversation math, out-of-order/retransmitted stream reconstruction, pcapng round-trips (Ethernet, raw-IP, mixed, big-endian), and 3,800 fuzz mutations across the parsers, dissector and pcapng reader — the decoder path never throws on hostile input.

### Phase 2 — smart brain: baselines, anomalies, root causes, history Q&A

- **Baseline learning** — per-target rolling baselines (latency, jitter, loss, DNS time, throughput) learned from the monitoring history already in the local database over a configurable window (default 7 days), computed with aggregate queries and cached (15-minute refresh). Below 30 samples a metric is marked insufficient and nothing is inferred from it.
- **Anomaly detection** — deviations from the learned baseline (threshold = mean + k·σ with ratio/floor guards) with Warning/Critical severity: sustained latency elevation (persistence required — a single spike never fires), loss bursts, DNS slowdowns, throughput collapse. Anomalies appear live on the Monitoring page, are recorded as events (session history + Diagnostics Log), and trigger the remaining alert channels (in-app, webhook, desktop).
- **Root-cause hints** — for an outage/anomaly the app correlates gateway vs internet latency, DNS, the HTTP probe and the mass-outage correlator, and shows a plain-language likely cause in FA/EN (e.g. «احتمالاً قطعی سمت ISP است — مودم شما سالم پاسخ می‌دهد»), with a confidence value and the evidence behind it.
- **History Q&A (local, template-based)** — a question box on the History page answers documented question templates in Persian and English — «دیروز اینترنت کی قطع شد؟» / "When did the internet drop yesterday?", outage counts, longest outage, worst latency — from the actually recorded events/samples (outages derived from real up/down transitions). Anything outside the templates gets an honest "not understood" with examples; no data ever leaves the machine and no external AI is called.
- 71 new tests: baseline math + repository aggregation over real SQLite fixtures, anomaly threshold/persistence behaviour, the full root-cause decision table, Q&A intents in both languages (incl. Arabic-letter and Persian-digit variants), and engine integration (anomalies recorded as events).

### Phase 3 — light items

- **Dependabot** — SharpSnmpLib 12.5.8 (#23), Microsoft.Extensions.Hosting (#26), DependencyInjection/Logging (#27) and Microsoft.NET.Test.Sdk 18.12.0 (#28, includes a security fix) were merged before the release branch, each on fully green CI. PDFsharp 6.5.0 (#29) conflicted after those merges and its recreate had not reached a fully green state at packaging time; it remains open and this release builds against PDFsharp 6.2.2.
- **Exact performance numbers** — the GUI performance tests now also write their INGEST / TICK / CHART RENDER lines to `gui-performance.txt`, which CI uploads as its own artifact, so the exact figures survive the run (the 2.5 numbers were lost inside a single retained TRX). Budgets unchanged (ingest > 20k pkt/s, tick p95 < 100 ms, render p95 < 250 ms).
- **Settings backup/restore** — the existing password-protected export/import now validates the imported configuration and reports a corrupt/invalid file with one clear localized error (detail to the Diagnostics Log).
- **Desktop notifications + optional sound** for important (Warning/Critical) alerts, via the existing tray icon; a settings toggle (default on) joins the existing alert-sound setting on one gated path.
- **Scheduled report is local-only PDF** — the weekly report is now rendered as a real PDF (uptime summary + recent sessions) and saved to a folder you choose, on the existing schedule. It is never sent anywhere.
- **Global search** — one search box finds configured targets, LAN devices and history events, grouped by type, with navigation to the matching page.
- **Speed-test history chart** — download/upload history with a trailing 7-day average line, on the History page.
- **In-app release notes** — when an update is available, its release notes are shown on the About page before you choose to install.
- **Startup** — each launch now records one explicit "main window ready in N ms from process start" line in the Diagnostics Log (the deferred-startup timeline from 2.3.0); the GUI performance suite gains an in-process startup-initialization measurement on Windows CI (an initialization proxy, not a cold-start claim).
- **Live Monitoring chart types** — area, bar and step-line join the line view, plus a gauge panel for current latency; the choice is per panel and persisted in settings.

### Housekeeping

- Localization: **963 keys per dictionary** (FA/EN parity- and placeholder-verified) — down from 898 in 2.5.0 net of the removed features' keys and the new Inspector/smart-brain strings.
- Test suite: **674 unit tests** (all passing in local verification), 20 GUI asset tests, 2 performance tests; integration suite as in TESTING.md. Full Windows CI totals are produced by the release run.
- The installer workflow's Attach step (action-gh-release v3, merged ahead of this release) is exercised for the first time by this release's tag.

## 2.5.0 — 2026-11-24

Headline: the **Traffic Inspector decoder bug is fixed** (the garbled packet list reported from the field) and the Inspector is **completed** (filters, coherent pause, richer details, CSV export), on top of a **second full-codebase audit** and the first **real Windows rendering measurement** of the Inspector pipeline.

### Phase 1 — Traffic Inspector decoder fix + capture/GeoIP error cleanup

- **Root cause.** The raw-socket fallback delivers IP frames with no Ethernet header, and SharpPcap devices can report the legacy `DLT_RAW` link type (12); `LiveCaptureService` mapped only `LINKTYPE_RAW` (101) to raw-IP decoding, so DLT_RAW frames — and any frame whose label was wrong — were parsed as Ethernet, shifting every field by 14 bytes: destinations showed the IPv4 header bytes (`45-00-00-28…`), the Length column showed the IP total length, and every protocol resolved to "Other". Reproduced from the field screenshot as a byte-level fixture.
- **Fix.** The frame/link type is tracked per capture source end to end (`CaptureLinkKind` now includes BSD-null/loop headers); the SharpPcap mapping covers Ethernet, LINKTYPE_RAW, DLT_RAW and NULL/Loop; and `PacketDecoder` defensively recognises a raw-IP frame even when a source mislabels it as Ethernet (strict version/IHL/total-length checks, so genuine non-IP Ethernet frames — LLDP and friends — still decode as "Other" with their MAC addresses). IPv6 extension headers (hop-by-hop, routing, fragment, AH, destination options) are now walked to find the real transport protocol instead of giving up. *(Regression tests: the exact screenshot fixture decoded as raw IP and mislabelled as Ethernet, Ethernet-wrapped control case, raw-IP UDP/DNS/ICMP/HTTP fixtures, null-header frames, LLDP, bad-length IP-like frames, IPv6 hop-by-hop → HTTPS, and the link-type mapping table.)*
- **Error-message cleanup.** The duplicated, technical "Live capture failed: Live capture failed: …" status (prefix in both the status text and the error string, raw exception text in the UI) is gone. Capture failures and GeoIP database failures are classified into kinds and shown as separate, plain messages in FA and EN (21 new dictionary keys, parity-verified at 898 per dictionary); the technical detail is recorded in the Diagnostics Log only.
- **Invalid Interface auto-selection.** When the Interface field holds an unusable value (e.g. the hostname `soft98.ir` from the field report), capture now retries once on the active adapter and says so in the status line, instead of failing the start. A capture backend that dies mid-run now reports its classified failure instead of leaving `IsRunning` stuck on.

### Phase 2 — Traffic Inspector completion

- **Filters**: by protocol (dropdown), by attributed process (dropdown fed by the live aggregator), and a free-text source/destination substring filter, applied over the snapshot window with a "N of M packets match" summary. The filter predicate is a pure, unit-tested function in the Network project.
- **Pause/resume, coherently**: pause now freezes the whole display (list, counters, charts) while capture keeps running in the background; the tooltip and view-model comment say exactly that (2.4 paused only the list while counters kept moving). The packet-list rebuild no longer destroys the user's selection and details pane every 500 ms — rows are cached by packet reference and the selection is restored across refreshes, with attribution filling in when the connection table catches up.
- **Details pane**: gains the attributed process name + PID and the GeoIP country/organization of the remote side, on top of the existing decoded fields (ports, TCP flags, length, …).
- **CSV export** of the currently displayed (filtered) packet list to the Exports folder (`traffic-packets.csv`, RFC 4180 escaping, UTC ISO-8601 timestamps), with the row count and path reported in the status line.

### Phase 0 — full code audit, round 2

Every file re-audited, explicitly including all post-2.4 code (capture, decoder, Inspector, GeoIP downloader). Round-1 fixes verified not regressed. Build stays at **zero warnings**; no new `.editorconfig` exceptions or suppressions were added. Findings fixed (each with a regression test where the defect is unit-testable):

- **GUI/Visualization.** Page→singleton view-model event leaks in the Analytics and Topology pages (handlers subscribed in the constructor, never removed — one leaked page per navigation) moved to the Loaded/Unloaded + guard pattern; app exit could hang forever when the 5 s cleanup budget elapsed (the timed-out cleanup task was re-awaited) — shutdown now proceeds and late faults are observed; the Inspector's 1 s chart tick was an unguarded `async void` (now fully fault-isolated and logged) with sequential reverse-DNS enrichment (now parallel, cancellation-aware); Topology live probing pinged a full /24 **sequentially** (≥800 ms per dead host — the 5 s cycle could never keep up) — now 16-way parallel with a per-cycle cancellation token, and `TopologyViewModel` is disposable with named timer handlers; chart decimation was O(n²) (`Skip`/`Take` per bucket) and did not emit the min/max its comment promised — now a single pass emitting true bucket min/max, and chart hover lookup is a binary search instead of a full scan per mouse move; Settings save restarted the dashboard fire-and-forget (stop/start raced) — now awaited in order; the support-bundle zip/copy ran on the UI thread — now on the thread pool; the Tools page re-joined its entire output text per flush (O(n²)) — now appends incrementally, and tool output is capped at 2,000 lines; five synchronous inventory tools ran on the UI thread — now on the thread pool; the Timeline category filter never refreshed the list (and the status text self-triggered a redundant refresh) — fixed; the floating widget's refresh timer kept running after the widget hid itself — the window's `Hidden` event now stops it, and the service is disposable; the dead `LocalDashboardService` (217 lines, never registered, superseded by `WebDashboardService`) is deleted; the remaining fully-silent catches (update check, headless run, dashboard broadcast, theme apply, topology export) now record one Diagnostics Log line each.
- **Core/Monitoring/Infrastructure/Network.** Caller cancellation was swallowed as a "failed probe" result by the HTTP probe, certificate check, bandwidth test and WHOIS services (their catch filters included bare `TaskCanceledException`) — orchestrator aborts and engine stops now propagate; `EncryptedDnsResolver` owned an `HttpClient` it never disposed (the `_ownsHttp` flag was written but never read) — it is `IDisposable` now and the diagnostics orchestrator disposes it; a diagnostic run could leave its session open forever (only stage operations were fault-isolated; the saves, the completion and throwing progress subscribers were not) — the session is now completed on every exit path and progress callbacks are fault-isolated, and the ping stage no longer attributes the target's average to the gateway when the gateway ping was skipped; a monitoring loop that outlived its 10 s stop budget could close the **new** session after a restart (it re-read the shared active-session field) — the loop now closes only the session it was started for, and its CTS is disposed only after the loop actually drains; engine restarts leaked the previous CTS — disposed under the start lock in both engines; `DashboardHttpServer.Dispose` skipped the SSE client teardown (parked writer tasks survived disposal) — teardown is shared with `StopAsync`, a failed `Start` no longer leaks the listener, a disposed server cannot restart, and the last `WhenAny`+`Task.Delay` (CA2027 pattern) is a `WaitAsync`; settings saves from the GUI and the Service host collided on a fixed temp-file name (both intentionally share one settings file) — the temp name is unique per save; `TelegramStatusService.Start` was a check-then-create race that could start two polling loops — start/stop are locked; a faulted database initialization was cached for the life of the process — the next call now retries; the plugin runner's generic failure path left its capture tasks unobserved — it drains them like the timeout path; `Ping` objects were disposed under in-flight sends — disposal now follows send completion; `CommandLineRunner`'s post-exit pipe reads are bounded (a surviving grandchild can no longer hang a tool past its timeout); the bufferbloat load leg no longer swallows caller cancellation.
- **Growth bounds found in the new 2.4 code**: the traffic aggregator's per-second series grew without bound (now pruned to a 1-hour retention) and the reverse-DNS cache was uncapped (now bounded at 4,096 entries); the process-attribution timer's start/stop is lock-guarded.
- **Dead code**: `SnmpRateTracker` (built in 2.4, never wired to any consumer) is removed with its 9 tests; `SnmpCounterMath` (used by the live SNMP path) stays.
- **Installer**: the uninstaller waits (bounded, ~20 s) for the Windows Service to actually stop before deleting it and removing its files, instead of racing a still-running service.
- Reviewed and deliberately left: the App startup DB-init/session-recovery duplication (the two paths intentionally differ — GUI vs headless — and share the ready-task pattern; extraction risk exceeds the benefit), the LAN device watcher's leave alerts following the new-device alert switch (one alerting switch by design), and the two documented benign `GetAwaiter().GetResult()` sites (synchronous report writers; the acknowledged service `/report` provider).

### Phase 3 — Windows rendering measurement

- New **GuiPerformanceTests** project (net10.0-windows, runs on the Windows CI job only): drives the Inspector pipeline under a synthetic **20,000-packet flood** (ingest rate through buffer + aggregator), 30 simulated display ticks (snapshot → filter → row build → aggregator reads), and 30 renders of the four Inspector charts in a real window; averages/p95/max are written to the test output captured in the CI TRX artifact. Budgets are generous sanity gates (ingest > 20k pkt/s, tick p95 < 100 ms, render p95 < 250 ms) — the measured numbers are the deliverable and are recorded with the release's CI results; the sandbox still cannot run WPF, so no sandbox rendering figure is claimed (see LIMITATIONS.md).

### Phase 4 — installer + Dependabot

- **Microsoft.Data.Sqlite 11.0.0** (Dependabot PR #13, incl. SQLitePCLRaw 3.0.5): merged ahead of this release on fully green CI; PR #7 (the same bump without the lock-file update) is superseded by it.
- **Microsoft.Extensions.Logging.Abstractions 11.0.0** (PR #21): stays open — its branch conflicts with the merged Sqlite lock files and needs a Dependabot rebase/regeneration; the package does ship a net10.0 build, so this is a lock-file conflict, not a framework incompatibility. It merges only if CI goes fully green after the rebase.
- **GitHub Actions bumps** (PRs #1–#4: checkout 7, setup-dotnet 6, upload-artifact 7, action-gh-release 3): the API token used for repository automation lacks the `workflows` permission, so these are merged through the GitHub web UI; the workflow files already on main use current majors for ci.yml.
- **Installer compression flag**: removing `-p:EnableCompressionInSingleFile=true` from `installer.yml` (the standing recommendation from the 2.4 measurements — NSIS LZMA makes the setup download ~126 MB either way, so the flag only costs a per-launch decompression pass) is a web-UI change to a workflow file; it was requested ahead of the tag so the 2.5.0 installer is built without it if it lands in time. The 2.4.0 setup measured **132,182,351 bytes** with the flag.

### Tests

698 tests expected on Windows CI (562 unit + 112 integration + 2 performance + 20 GUI asset + 2 GUI performance) — full local verification detail in `docs/TESTING.md`. Version lives only in `Directory.Build.props` → **2.5.0**.

## 2.4.0 — 2026-11-23

Headline: the **Live Traffic Inspector**. Under it, this release is gated on a Phase 0 full-codebase audit (every fix regression-tested, zero-warning build), closes SNMP (64-bit counters + live v3 verification against a simulator), and does the installer-size work with measured numbers.

### Phase 0 — full code review & cleanup (before any new feature)

The entire codebase was audited end to end — swallowed exceptions, null-reference risks, async/UI-thread misuse, undisposed resources, race conditions in the monitoring engines, dead code, duplicated logic, leftover TODOs (none existed). The solution already built with `TreatWarningsAsErrors` and the .NET analyzers (`latest-recommended`) enabled; this pass drove it to a verified **zero-warning** state and fixed the runtime defects the analyzers cannot see:

- **Dashboard SSE handlers leaked per disconnected client (resource leak / parked tasks).** When a dead SSE client was pruned, its channel writer was never completed, so the writer task stayed parked on `ReadAllAsync` and the response never closed — one parked handler per disconnected client until the server stopped. The writer is now completed and its link cancelled on removal, and the SSE loop also wakes when the writer task ends. *(Regression tests: dispose/start-stop cycle + pruning behaviour.)*
- **Dashboard token comparison leaked timing.** The LAN-exposable dashboard compared access tokens with an ordinal string compare, leaking the token prefix through response timing. Comparison is now constant-time.
- **Multi-target stop timeout was swallowed.** `MonitoringEngine.StopAsync` has surfaced a stop-drain timeout through `Faulted` since 2.3.0; `MultiTargetMonitor` caught the same `TimeoutException` and dropped it. It now raises `Faulted` identically. *(Regression test: a probe that ignores cancellation past the 10 s stop budget surfaces through `Faulted`.)*
- **DNS cache grew without bound.** Expired entries were only ever overwritten per key, never evicted, so a long session resolving many distinct names accumulated dead entries indefinitely. Expired entries are now evicted on insert (they were never served, so behaviour is unchanged apart from memory). *(Regression test.)*
- **Export folder names broke under the Persian culture.** `OutputPaths.NewRunFolder` formatted its timestamp with the current culture, producing non-sortable, wrong-calendar folder names under fa-IR. It now formats invariantly. *(Regression test under an fa-IR culture.)*
- **Diagnostics stage selection inserted nulls.** `BuildSelectedStages` added `null` for disabled stages and removed them afterwards (a CS8604 hazard and pointless churn); it now adds conditionally.
- **A `CancellationTokenSource` leaked on every dashboard stop.** `LocalDashboardService` dropped its CTS undisposed each stop; it is disposed now.
- **Undisposed-owner sweep (CA1001).** Every class owning a disposable field is now itself `IDisposable`, with the DI container / owners disposing them at shutdown: `DashboardHttpServer` (CTS), `LocalDashboardService` (CTS + `HttpListener`), `UpdateService`, `GeoIpService` and `NetworkInventoryService` (`HttpClient`s), `ScheduledRunService` / `WeeklyReportService` / `DeviceWatchService` (loop CTS), `DiagnosticsViewModel` / `ToolsViewModel` (run CTS). `WebDashboardService` and the service-host `Worker` now dispose the stopped dashboard server instead of dropping the reference. *(Regression tests: dispose-without-start is safe and idempotent; start/stop/dispose cycle.)*
- **Per-call allocation in topology persistence (CA1869).** `MeasurementWriter` allocated a `JsonSerializerOptions` per topology save/load; it now caches one static instance.
- **Single-file publish blocker (found in Phase 3).** `TrayService`'s icon lookup fell back to `Assembly.GetEntryAssembly().Location`, which trips IL3000 **as an error** in single-file publishes; `Environment.ProcessPath` covers every supported layout on .NET 10, so the fallback was removed.

Analyzer posture, stated exactly: the build is warning-free with the documented exceptions — four rule-level `.editorconfig` decisions with written rationale (CA1848/CA1873: LoggerMessage churn not worth it, all log sites are cold paths; CA1068: established public API parameter order; CA1863: localized runtime format strings cannot be cached `CompositeFormat`s; CA1707 in tests: xUnit `Method_Scenario` naming) and scoped in-code suppressions, each justified at the site (CA1001 on the framework-owned WPF `App`; CA1069/CA1712 around the native wlanapi.h interop mirror; CA1822 ×4 where XAML/`[RelayCommand]` require instance members; CS0618 for the user-selected legacy SNMP MD5/SHA-1/DES branches; WFO0003 because DPI awareness is declared via the app manifest in this WPF app).

### Added — Live Traffic Inspector

- **Live packet list (Wireshark-lite)** on the existing capture engine (SharpPcap/Npcap, with the Windows raw-socket fallback): timestamp, source → destination, protocol, length and the owning process; selecting a packet shows its decoded details (Ethernet/IP headers, TCP flags/sequence/window, DNS query name and type, TLS SNI from the ClientHello, plaintext HTTP method/Host). Responsiveness is structural, not hoped for: a **capped ring buffer** (10,000 packets, drop-oldest, drops counted), a **virtualized** list (recycling), a **500 ms list refresh** that skips unchanged heads, and **1 Hz chart sampling** — the UI never touches per-packet work.
- **Process attribution**: each packet/flow is correlated against the Windows TCP/UDP connection tables (`GetExtendedTcpTable` / `GetExtendedUdpTable`, owner-PID variants, IPv4 + IPv6, polled every ~2 s) — exact 4-tuple match first, local-endpoint fallback; the per-process view lists program → bytes/packets in and out. **Best-effort by design** (see LIMITATIONS.md): connections that open and close between polls are unattributed.
- **Local GeoIP enrichment**: destinations are enriched with reverse DNS (system resolver, cached, time-boxed) and country + organization from a **local** database — the free **DB-IP lite** country/ASN databases (CC BY 4.0, credited on the page), read through MaxMind.Db. No lookup of the user's traffic ever leaves the machine: the databases are downloaded **once** from db-ip.com as static files into the app-data folder (current month, stepping back on 404) and refreshed when older than 35 days; until a download succeeds, enrichment is simply absent.
- **Charts upgrade (all live)**: overall throughput (in/out), **per-process** traffic (top 5, rate-diffed per second), **protocol share as a donut** (DNS / HTTPS / QUIC / HTTP / DoT / SSH / …), and **top destinations** bars — rendered through the shared ScottPlot `ChartView` (which gained a `SetPie` donut mode), fed exclusively from 1 Hz aggregator snapshots.
- **Verification (measured, not inspected)**: a synthetic flood of **200,000 packets** through the real pipeline (decode → attribution match against a 500-row table → ring buffer → aggregator) ran at **≈47,800 packets/s** in the Linux packaging sandbox (shared vCPU — a low-end proxy); the buffer capped at exactly 10,000 with 190,000 drops counted; a full chart-data snapshot round (all four data sets) cost **0.27 ms** and a `Snapshot(500)` list refresh **0.02 ms**, against 1 s / 500 ms budgets. WPF frame rendering itself cannot be timed in the sandbox — see LIMITATIONS.md for exactly what is and is not claimed.

### SNMP closure

- **64-bit ifXTable counters**: every poll (v2c and v3) now also walks the ifXTable (`ifHCInOctets` / `ifHCOutOctets`, handled as `Counter64` end to end) and prefers the high-capacity values **per interface**; an agent that lacks ifXTable (or fails that walk) silently falls back to the 32-bit ifTable values — a warning appears only when *both* walks fail. The gigabit wrap problem (a 32-bit octet counter wraps in ~34 s at 1 Gbit/s) is closed wherever the device offers ifXTable.
- **Wrap-safe rate math**: `SnmpCounterMath` computes modular deltas for 32-bit counters and unchecked deltas for 64-bit ones, and returns *no rate* when the implied rate exceeds a plausibility cap (400 Gbit/s) — a counter reset or device reboot masquerading as a wrap is reported as a gap, not a spike. `SnmpRateTracker` keeps per-device/interface baselines, prefers the 64-bit counters, and treats sysUpTime regression or a counter-width change as a reset. Tests cover normal deltas, the 32-bit wrap, the 64-bit reset, and the tracker reset paths.
- **SNMP v3 live-verified — against a software simulator**: `SnmpV3LiveAgentTests` hosts a real agent on loopback UDP inside the integration suite, hand-rolled on the same SharpSnmpLib 12.5.7 messaging/security types (the library's agent framework is a separate package the repo does not reference), configured with a **SHA-256 + AES-128** user and serving an ifXTable row whose counters exceed 2³². The production `SnmpMonitorService` polls it and asserts reachability, sysName, and the exact 64-bit counter values, plus a wrong-password negative case. The test runs ungated wherever loopback UDP works (Windows + Linux CI, dev machines); in the packaging sandbox UDP is blocked outright (EPERM), where its handler logic was additionally validated at byte level (discovery → report, authPriv GET, both GETBULK walks incl. the Counter64 values, wrong password dropped). It has still **not** been run against physical SNMP hardware — Amir has none — and LIMITATIONS.md says so.

### Installer size (Phase 3, measured)

- The Windows Service host is now an **optional installer component** (components page, selected by default, so the default install is unchanged): GUI-only users can deselect it and skip its installed footprint — measured **99,444,845 bytes / 271 files** in the publish output.
- The compression trade-off, measured with the workflow's exact publish command: the single-file exe is **109,084,902 bytes** with `EnableCompressionInSingleFile=true` vs **271,496,612 bytes** without (2.5×). Because NSIS applies its own solid LZMA to the payload, the *setup download* is nearly the same either way; the flag's real effects are ~162 MB of disk footprint versus a decompression pass on every cold launch. **Recommendation (unchanged from 2.3.0, now with numbers): remove `-p:EnableCompressionInSingleFile=true` from `.github/workflows/installer.yml`** if cold-start latency matters more than disk footprint — workflow files are outside this repo's change surface for the connector, so it is reported, not applied. Every repo-side part that does work (the project file's local-publish default, the optional component) is applied.

### Notes

- Test suite: **663 tests** — 529 unit + 112 integration + 2 performance + 20 GUI asset tests (the Linux CI job runs the 643 non-GUI tests). Local packaging-sandbox verification (reflection harness, since vstest cannot run there): unit **529/529**; integration **85 pass + 27 environmental** (26 dashboard-HTTP facts behind the sandbox's TCP gate and the new SNMP live test behind its UDP gate — both run on CI); GUI asset **20/20**; performance **2/2**. New coverage: the Phase 0 regressions above; packet decoding (incl. TLS SNI, DNS, fuzz/truncation safety), ring-buffer cap/concurrency, attribution matching (incl. the short-lived-miss case), GeoIP record mapping + real-database lookups where the files are present, aggregator bucketing/ordering, a 100k-packet flood test, SNMP ifXTable mapping, counter math/tracker, and the live v3 agent test.
- Localization: the dictionaries grow from 834 to **877 keys** per language (43 new Traffic Inspector keys, parity- and placeholder-verified); protocol identifiers stay literal, as before.
- Dependabot Actions PRs #1–#4 remain open (no `.github/workflows` write permission). Code signing remains blocked on the `SIGNING_PFX` secrets. Settings and databases upgrade in place; no schema change (still v4).

## 2.3.0 — 2026-11-22

A stability + performance release: it fixes the defects visible in a real user session export (session 19, 2026-11-20), removes the remaining silent-failure paths, restructures cold startup, and closes the documented 2.2.0 partials. No new features.

### Fixed — session lifecycle and export (from the session 19 export)

- **Sessions could end with `EndedAt = null` and no quality score.** Root cause: only `MonitoringViewModel.StopAsync()` ever completed a monitor session — the `MonitoringEngine` knew nothing about the session store, so every other stop path (app exit, the service host, dashboard stop, a crash) left the row open forever; session 19's samples and events were complete, the close simply never happened. Now the **engine itself closes its session** when its loop ends (samples flushed, then the session is scored by `QualityScorer` and completed; first close wins — the repository's completion is guarded by `ended_at IS NULL`, so later completions are no-ops). App exit has a safety-net close for sessions the engine didn't own, and **startup crash recovery** closes any session a previous run left open: `EndedAt` is set to its last sample/event time, it is scored from its samples, and its notes gain a `[Recovered]` marker that survives export.
- **Session JSON export left the detail arrays empty for monitor sessions** (`PingResults`/`DnsResults`/`HttpResults` were `[]` while `MonitorSamples` held the real measurements), because the export only loaded the diagnostics-run detail tables, which monitor sessions never write. `GetSessionDetailAsync` now fills an empty detail list from the session's monitor samples — one ping result per sample from `GatewayMs`/`GatewayUp`, one DNS result from `DnsMs`/`DnsOk`, one HTTP result from `HttpMs`/`HttpOk`, with targets parsed from the session notes (engine-closed sessions record all probe targets in their close notes). Fields that were never recorded per sample stay honestly empty/null (HTTP status code, DNS answers, per-ping jitter), and `Traceroutes`/`PortResults`/`LanHosts` stay empty for monitor sessions — no per-sample source exists. Real diagnostic detail is never shadowed: synthesis only fills lists that are empty.
- **The HTTP probe measured a full page download.** `HttpProbeService` issued a GET and read up to 10 MB of body, so the monitor's `HttpMs` was ≈2,100 ms for youtube.com while ping was ≈210 ms — a page-weight measurement wearing a response-time label. The probe now sends a **HEAD** request (headers only), falling back to a ranged `GET bytes=0-0` on 405/501, and never reads the body; `HttpMs` is a pure response time and the metric is labelled **"HTTP response (HEAD)"** in the Monitoring chart, the web dashboard, reports and the weekly email.
- **A public hostname configured as the "gateway" duplicated the Internet metrics and fired misleading warnings** (session 19: gateway = youtube.com, GatewayMs ≈ InternetMs ≈ 210 ms, plus latency/jitter threshold warnings against a "LAN hop" that was the open internet). A new pure `GatewayTargetClassifier` flags gateway targets that equal the internet target, are public hostnames/addresses instead of private/LAN ones, or show an implausible LAN latency (median > 50 ms named threshold); the Monitoring page shows a warning next to the gateway field (and on start, plus a runtime "same path measured twice" hint when gateway ≈ internet over several rounds), and Settings reports the same warning when saving a profile with such a gateway. Monitoring still runs — it is a warning, not a block.

### Fixed — silent failures, third sweep

- Seventeen more swallowed-failure sites now record to the **Diagnostics Log** (timestamp + outcome), with no control-flow changes: monitoring-engine probe exceptions (a throwing probe was indistinguishable from a genuine outage — it now also raises `Faulted`), the engine stop-drain timeout, GUI session create/complete failures in the Monitoring view model, notification sends escaping `SendAsync`, the Telegram poll loop's generic catch and its throwing status/targets/report providers, dashboard accept-loop and SSE snapshot-provider faults, the dashboard service's server-log warnings/failures (the GUI host previously sent them only to the file log), dashboard stop/snapshot/topology fallback catches, **corrupt settings silently reverting to defaults** (now logged, without content), and skipped files in legacy history import. Sites already surfacing their outcome (multi-target probe errors in the grid, notification attempt recording, repository exceptions propagating to recording callers) were audited and deliberately left.
- **UI-thread blocking:** the Telegram `/report` provider blocked the polling thread with `GetAwaiter().GetResult()` on a database call; it now serves an asynchronously refreshed cache (the first `/report` after launch may show the live summary until the first refresh lands). The dashboard accept loop dispatched handlers with the shutdown token, so a racing stop could abandon an accepted connection unclosed; dispatch no longer carries that token.

### Performance — cold startup restructured

- **Before:** database initialization + the full migration chain were awaited *before the MainWindow was constructed*, and every post-window service (tray, engine wiring, dashboard, Telegram, widget, scheduler, device watch, weekly reports, update check) was constructed synchronously on the UI thread in one dispatcher turn after `Show()`.
- **Now:** the window is created and shown after only the synchronous minimum (theme/language, so first paint is correct); database initialization runs on a background task (`IDatabase.StartInitialization()`/`ReadyTask`, idempotent) that data-dependent work awaits; session recovery runs right after DB-ready, exactly as before; the remaining services start through a fault-isolated `DeferredStartupQueue` after first paint, in their original order, with failures recorded in the Diagnostics Log instead of swallowed. Startup milestones (provider built → window shown → database ready → recovery complete → deferred services started, each with ms since process start) are recorded in the Diagnostics Log, so real timings are visible per machine.
- **Measured honestly:** in the Linux packaging sandbox (which cannot run WPF), the platform-agnostic pre-window sequence was timed with a harness over the real projects: settings load ≈3 ms; database init on an existing seeded database (200 sessions / 50,000 samples) ≈0 ms — **the database was never the bottleneck**; the fix's measurable effect is that the calling thread now blocks **<0.35 ms** on DB dispatch and no deferred service construction sits before first paint. The harness does not capture WPF first-frame rendering, Windows single-file self-extraction, or ReadyToRun/JIT, and no Windows timing is claimed. One real cold-start cost remains and is **not** fixed here because it cannot be changed from the repo: the installer workflow publishes with `-p:EnableCompressionInSingleFile=true`, so Windows decompresses the ~97 MB bundle on every cold launch; command-line properties override the project file (which now sets it to `false` for local publishes). Removing that flag in `.github/workflows/installer.yml` is the recommended follow-up (trade-off: a larger, uncompressed exe).

### Closed 2.2.0 partials

- **Runtime localization, round three** — the dictionaries grow from 372 to **834 keys** per language (parity- and placeholder-verified, including every key referenced from code): the Tools view model's output surface (all template-built lines from the ~168 `Append(...)` sites) and its tool catalogue (28 tools' names/descriptions + labels), the Dashboard/History/Reports/Timeline/About/Analytics view models' runtime text, Topology node details, Diagnostics stage/result text, and the new gateway warnings + "HTTP response (HEAD)" label. What remains English is inventoried precisely in LIMITATIONS.md (protocol identifiers matched literally in code, persisted text by design, data passthroughs, and a small out-of-scope remainder). Persisted event/notification messages stay English by design.
- **Windows Service: full dashboard + in the installer** — `DashboardAssets` moved from the GUI project to **Core**, so the service host serves the **same dashboard SPA** as the GUI (service-worker cache bumped to `netdiag-shell-v3` with stale cleanup), backed by real providers: live snapshot, topology through the same `ITopologyService` the GUI uses, and Telegram `/report` reading the **real session store** (the service opens the same `data.db`; the engine summary remains its fallback). The installer now carries the service: the GUI publish emits a `Service\` folder next to the single-file exe (an MSBuild publish target in the GUI project — verified end-to-end with the workflow's exact publish command: loose multi-file service publish, never bundled into the single file), and NSIS installs it to `$INSTDIR\Service` with `install-service.ps1`/`uninstall-service.ps1` and a `README-SERVICE.txt`. The installer still runs per-user, so it **cannot register** the service — registration remains the bundled script's job from an elevated PowerShell, and the installer's finish page says exactly that.

### Notes

- Test suite: **610 tests** on Windows CI — 477 unit + 111 integration + 2 performance + 20 GUI asset tests (the Linux CI job runs the 590 non-GUI tests). Local packaging-sandbox verification (reflection harness over the built assemblies, since vstest cannot run there): 280/280 unit facts pass; 74/100 integration facts pass — the 26 failures are the pre-existing dashboard-HTTP facts, blocked by the sandbox's TCP gate exactly as in 2.1/2.2 and exercised on Windows CI; 12/12 GUI-asset facts pass (including dictionary parity at 834 keys and the asset tests against the moved Core assets). New coverage: session close-on-stop, crash-recovery close/score/mark + idempotence, sample-derived export detail (seeded with session 19's exact values), lightweight-probe request shape (stub handler: HEAD, ranged-GET fallback, zero body bytes), gateway classifier matrix (equality, public/private, session-19 shape, latency plausibility), startup initialization coordination, silent-failure fault surfacing.
- SNMP v3 remains **not live-verified** (unchanged — the env-gated test stays dormant without a provisioned agent; Amir has no real agent). The DNS leak check keeps its 2.2 method and wording. Dependabot Actions PRs #1–#4 remain open (no `.github/workflows` write permission); #10/#13 remain deliberately open. Code signing remains blocked on the `SIGNING_PFX` secrets.
- Settings and databases from earlier versions upgrade in place; no schema change in this release (still v4).

## 2.2.0 — 2026-11-20

### Fixed — the three 2.1.0 bugs reported by users, root-caused

- **Web dashboard: page loaded but no button worked.** Root cause: in `DashboardAssets.cs` a second opening `<script>` tag stood where the main script block's `</script>` belonged, so the browser parsed the entire SPA script (plus the stray tag) as one invalid block — it failed with a syntax error before a single event listener registered, while the static HTML/CSS rendered normally. Every control (nav, Start/Stop, quick tools, SSE retry) was dead and nothing was shown. Fixed the tag and moved the service-worker registration into its own script block; bumped the service-worker cache to `netdiag-shell-v2` with an activate handler that deletes stale caches (so a cached broken shell cannot resurrect the bug); the quick-tool runner now guards its JSON parse so a plain-text 401 surfaces as "HTTP 401" in the error banner. A new **GuiAssetTests** project asserts against the *real* served assets (script-tag balance, no unresolved placeholders, SW cache hygiene, dictionary parity) — the previous dashboard tests injected stub HTML, which is exactly why this defect shipped.
- **Telegram: test message arrived, real alerts never did.** The send code was shared and sound; everything around it silently discarded the outcome: `Notify()` fire-and-forget dropped the `NotificationResult`, both gate blocks (master switch off / no usable channel) returned the same indistinguishable result, the test button used unsaved on-screen values and bypassed the master switch, and a DPAPI unprotect failure could silently empty the saved bot token. Now: **every** send attempt — real or test, including gate-blocked ones — is recorded with timestamp and outcome (`INotificationService.LastAttempt`, shown in Settings and on the new Diagnostics Log page); the master-switch block returns a distinct `MasterSwitchOff` result; the test flow also evaluates the real-alert gates against the *saved* settings and reports the verdict ("Real alerts: ready / blocked: …"); DPAPI unprotect failures surface via `SecretProtection.LastError`/`OnError`, wired into the diagnostics log by the settings-service registration. The **/status** poller now exposes `LastError`/`LastPollUtc` (shown in Settings and the Diagnostics Log), calls `deleteWebhook` on start and on a getUpdates 409 conflict, and advances its update offset only after a reply actually succeeded.
- **Multi-target grid inside Live Monitoring did not work.** It could only start piggybacked inside the main engine's Start command (an engine failure suppressed it), and two silent gates (feature switch off by default, or zero seeded rows — e.g. targets typed in Settings but never saved) collapsed into the single unexplained word "Disabled". Now the grid has its **own Start/Stop controls** on the Monitoring page, decoupled from the engine; a status message always states *why* it is Disabled/Error (switch off / no targets / all targets unusable / start exception), fed by the pure `MultiTargetGate`; monitor faults surface instead of vanishing. In Settings, the target Kind is a combo box (free text silently fell back to Ping), TcpPort targets with a port outside 1–65535 block the save with the target named, blank-host rows dropped on save are counted in the save status, grid rows are keyed by name+host (duplicate names no longer collapse into one row), and each row shows its last probe error.

Cross-cutting theme of this release: **no silent failure paths** in these three features — previously swallowed failures now produce a visible status or a Diagnostics Log entry.

### Added

- **New-device-on-LAN alerts** — a `LanDeviceWatcher` re-runs LAN discovery on the watch interval (`DeviceWatchEnabled`, `Discovery.WatchIntervalSeconds`, default 300 s) against the persisted device baseline: first-seen devices raise a Warning event and a notification, departed devices an Informational event; join/leave history is the existing events store. The first poll after enabling establishes the baseline silently (no alert flood). Runs in the GUI and in the service host.
- **HTTPS web dashboard** — opt-in `DashboardUseHttps`: the app generates and persists a self-signed certificate (`DashboardCertificate`, RSA-2048, SANs for localhost/127.0.0.1/::1/machine name) and the dashboard binds `https://` prefixes. On Windows the one-time http.sys binding (`netsh http add sslcert …`) must be run elevated once — when the bind fails, the app shows the exact commands. See LIMITATIONS.md for the browser trust caveat.
- **Topology snapshot + diff** — save the current topology (SQLite schema **v4**, new `topology_snapshots` table) and compare it with the latest snapshot: devices added/removed and address/health changes, matched by MAC, then IP (a DHCP address change under the same MAC is a change, not a remove+add). Buttons + a plain-text summary on the Topology page.
- **Scheduled speed test quality-drop alerts** — after each scheduled speed test, a pure `SpeedQualityEvaluator` compares the result with the median of the previous successful runs (`SpeedTest.BaselineAlertEnabled`, threshold default 30%, baseline of 5) and raises a Bandwidth warning through the normal record + notify path when download or upload drops materially.
- **DNS over HTTPS/TLS + DNS leak check** — the diagnostics DNS benchmark now also queries the catalog's encrypted endpoints (DoH and DoT for Cloudflare, Google and Quad9 — the providers with published endpoints; Shecan/Electro/Radar have none and stay plain-UDP) and appends them to the same result set, followed by a **DNS leak check** stage comparing what the configured adapter DNS servers answer with what the OS system-resolver path answers (verdicts: Consistent / SuspiciousDifferentResolver / Inconclusive, with the method's limits stated in LIMITATIONS.md).
- **Windows Service host** — new `NetworkDiagnostic.Service` project: the monitoring engine, multi-target monitor, notifications, Telegram commands, web dashboard, device watcher and scheduled speed tests can run headlessly as a Windows Service ("Network Diagnostic Monitor") without the GUI, with `install-service.ps1` / `uninstall-service.ps1`. It reads the same settings.json as the GUI. Not part of the installer yet — see LIMITATIONS.md for exactly what differs from the GUI host.
- **Diagnostics Log page** — a new page showing the dashboard state, Telegram /status state (running / last poll / last error), multi-target state + gate reason, the last notification attempt, and a live internal log (`AppDiagnosticsLog`) fed by the dashboard, notification, Telegram, multi-target, discovery, speed-test and topology subsystems.
- **Telegram /targets and /report** — alongside /status, from the configured chat only: /targets returns the multi-target status summary, /report the latest session summary.
- **Runtime localization, round two** — the string dictionaries grow from 276 to **372 keys** per language (parity-verified): the floating mini widget's placeholders and live text, and the runtime status/toast text of the Monitoring, Settings, Topology, Diagnostics, Diagnostics Log and parts of the Tools view models now go through the same FA/EN dictionaries. What still remains English is listed precisely in LIMITATIONS.md; persisted event messages stay English by design.

### Notes

- Test suite: **581 tests** on Windows CI — 460 unit + 104 integration + 2 performance + 15 GUI asset tests (the GuiAssetTests project is Windows-only; the Linux CI job runs the other 566). New coverage includes the notification attempt/gate matrix, Telegram 409/offset behaviour, the multi-target gate reasons, MonitorTargets Kind/Port round-trip, certificate generation + netsh command shape, device-watcher join/leave, topology differ, speed-quality evaluator, DoH framing/catalogue and the DNS leak verdict matrix, topology snapshot storage, and the dashboard control routes driven exactly as the SPA drives them. The SNMP v3 live-agent test is env-gated (`NDSP_SNMP_TEST_AGENT`) and dormant without a provisioned agent — SNMP v3 remains **not live-verified** (see LIMITATIONS.md).
- Dependabot: the GitHub Actions bumps (PRs #1–#4) still could not be applied from the API (no `.github/workflows` write permission) and remain open for a web-UI merge; PRs #10/#13 remain deliberately open (.NET 11 packages in a .NET 10 app). No dependency versions changed in this release.
- Settings files from earlier versions upgrade in place: every 2.2.0 block defaults to off/empty. SQLite schema migrates to v4 automatically.
- Code signing remains unimplemented — still blocked on the `SIGNING_PFX` repository secrets, unchanged from 2.0.x.

## 2.1.0 — 2026-11-19

### Added

- **Live LAN topology map** — the topology builder now lays the network out radially (gateway in the centre, discovered devices evenly on a ring around it, local machine linked above the gateway) and stamps every node with a health band (`TopologyNodeHealth`: Ok / Warning / Critical / Down) classified from its measured latency against the app thresholds. The Topology page colours nodes green/yellow/red by that band, live probes (5 s) write their latency/reachability/health back into the graph (so node details, exports and the web dashboard see live values, not discovery-time ones), and while live mode is on a full LAN re-discovery repeats every `TopologyRediscoverySeconds` (default 120 s, clamped 30–3600) so joining/leaving devices appear/disappear.
- **Web dashboard: LAN access, read-only share links, PWA** — new `DashboardAllowLan` setting: the dashboard server additionally binds the wildcard prefix so other devices on the local network can open it (token check unchanged; a refused bind surfaces with URL-ACL/firewall guidance). The server now issues a second, read-only token per run: requests carrying it may use every read route, while the POST control routes (`/api/monitoring/start|stop`, `/api/tools/run`) answer 403; Settings shows the share link and the LAN address. The page links a web app manifest, registers a service worker (app-shell cache only — API/SSE traffic is never cached) and serves a 192×192 radar PNG icon at `/icon.png`, making the dashboard installable as a PWA.
- **DNS benchmark extension + Apply System DNS tool** — a named resolver catalog (`KnownDnsResolvers`) now backs the DNS tooling: Cloudflare, Google, Quad9 plus the Iranian providers **Shecan** (178.22.122.100 / 185.51.200.2), **Electro** (78.157.42.100 / 78.157.42.101) and **Radar** (10.202.10.10 / 10.202.10.11). The diagnostics DNS benchmark merges the catalog into the configured resolver list (defaults now include Shecan and Electro primaries), and the new Tools entry **Apply System DNS** sets the active adapter's DNS servers via netsh (catalog name or explicit IPs) or restores DHCP (`auto`) — Windows-only, with a clear "run as administrator" message when Windows refuses.
- **Service monitoring (TCP port targets)** — multi-target monitoring gains a third probe kind, `TcpPort`: a socket connect check against the target's configured port, reporting connect latency; invalid ports report the target Down with a configuration error instead of probing. The Settings target grid gains the port column. (HTTP targets already existed since 2.0.0.)
- **Bufferbloat test** — new Tools entry measuring latency idle, under download load and under upload load against the configured speed-test endpoints (Cloudflare by default, honestly labelled), graded A+ to F by the added-latency bands in the pure `BufferbloatGrader`.
- **SNMP v3** — `SnmpDevice` gains USM fields (security name, auth protocol None/MD5/SHA-1/SHA-256, privacy None/DES/AES-128); v3 polls run SharpSnmpLib USM discovery + authenticated GET and GETBULK walk into the same mapping pipeline as v2c. Configuration errors (missing security name, privacy without auth, empty passwords) are reported as configuration errors before any network I/O. v3 passwords are DPAPI-protected at rest like community strings. MD5/SHA-1/DES remain available only because real agents still require them — they are never defaults.
- **Floating mini widget** — optional always-on-top window (`FloatingWidgetEnabled`) showing monitoring state, average latency/availability and the multi-target health rollup, refreshed every 2 s; drag to move, click to raise the main window, ✕ hides it.
- **Two-way Telegram (/status)** — opt-in `TelegramStatusCommandsEnabled`: the app polls the configured bot with getUpdates and answers a `/status` command **from the configured chat only** with the current monitoring status (state, average latency, availability, targets up/down). Other chats and other texts are ignored; the update offset is memory-only (see LIMITATIONS.md).
- **Smart outage alert** — a pure `OutageCorrelator` evaluates the multi-target snapshots after each probe round: when ≥3 targets and ≥60% of all targets are Down simultaneously, one transition alert ("Likely ISP/uplink outage: N of M targets down…") fires through the normal alert path, and one recovery alert when the share drops back. Per-target alerts are unchanged.
- **Dashboard widget ordering** — headline dashboard cards can be moved with ◀ ▶ buttons; the order persists in the new `DashboardWidgetOrder` setting and is applied on every refresh via the pure `WidgetOrder` helper (unknown/stale keys can never drop a card).

### Changed

- **GUI localization** — the deep pages' XAML-declared UI strings (Tools, Diagnostics, Monitoring, Analytics, History, Reports, Timeline, Topology, About and the rest of Settings) moved into the FA/EN string dictionaries with Persian translations, so Persian mode now covers the pages themselves, not only the window chrome and Dashboard/Settings basics. View-model-generated dynamic text (status lines, result output) remains English — see docs/LIMITATIONS.md.
- **Dependencies (Dependabot, folded into this release)** — Microsoft.Data.Sqlite 10.0.0 → 10.0.14 and SQLitePCLRaw 2.1.12 → 2.1.13 (PR #7), CommunityToolkit.Mvvm 8.3.2 → 8.4.2 (PR #6), ClosedXML 0.104.2 → 0.105.1 (PR #5). The GitHub Actions bumps (PRs #1–#4) could NOT be applied in this release: the GitHub App used for API pushes has no permission to write `.github/workflows/*` (403 from the API), so those four PRs stay open for a web-UI merge. The .NET 11-line bumps (PRs #13 and #10) were deliberately NOT taken: the app targets .NET 10; they belong to a future retarget.

### Notes

- Settings files from earlier versions upgrade in place: every 2.1.0 block defaults to off/empty.
- Test suite: 518 tests (417 unit, 99 integration, 2 performance). The dashboard HTTP integration tests (including the 2 new share-token/PWA tests) run in the Windows CI job; the Linux packaging sandbox cannot bind loopback listeners for them (see docs/LIMITATIONS.md).
- Code signing remains unimplemented — still blocked on the `SIGNING_PFX` repository secrets, unchanged from 2.0.x.

## 2.0.1 — 2026-11-18

### Fixed

- **System-tray icon** — in the released single-file build the tray icon fell back to the generic Windows application icon: `TrayService` read the executable path from `Assembly.Location`, which is empty for single-file publishes. It now resolves the path via `Environment.ProcessPath`, so the tray shows the radar app icon, matching the taskbar and window icon.

## 2.0.0 — 2026-11-16

### Added

- **Multi-target live monitoring** — watch many hosts at once: targets (Ping or HTTP) are organized in groups, probed concurrently on their own interval, and shown as a color-status grid (Ok / Warning / Down). Alerts fire on transitions into Down and on recovery, honouring per-target alert switches, per-group muting (`MutedTargetGroups`) and the existing maintenance windows. The single-host engine, profiles and alert rules are unchanged.
- **LAN discovery** — subnet scans (local subnet or a CIDR override, up to a /22) enumerate devices with IP, MAC, vendor (offline OUI table) and hostname. A known-device baseline is kept on disk; devices not in the baseline are flagged as new (matching by MAC, so DHCP address changes don't re-flag a known device) and can raise an alert event.
- **Built-in speed test** — download / upload / latency measurement against configurable endpoints (Cloudflare by default, self-hosted servers work), with a 500-entry history and optional scheduled runs alongside scheduled diagnostics. Results are also recorded in the SQLite history store.
- **SNMP monitoring** — SNMP v2c polling (SharpSnmpLib) of routers and switches: system name, uptime and the interface table (oper status, in/out octets). Device community strings are DPAPI-protected in settings.json like other credentials.
- **Webhook alerts** — a third outbound alert channel next to Telegram and email: a generic JSON webhook with Discord and Slack payload shapes. The webhook URL is treated as a credential (DPAPI-protected, never logged).
- **Traceroute map** — traceroute hops are geolocated (provider endpoint is configurable via `GeoIpEndpoint`, failures degrade gracefully per hop) and plotted on an offline map view: equirectangular projection with automatic route framing, grid, and hop markers; unlocated hops stay in the list view.
- **History trends** — the SQLite store (schema v3) gains speed-test results and long-range trend queries: latency trends downsampled into bounded buckets and per-bucket uptime trends, exposed to Analytics. Sessions exported as JSON by earlier versions can be re-imported (idempotently).
- **PDF reports** — every report type (including the uptime report) now also exports as a paginated PDF with repeating table headers and page numbers, alongside JSON/TXT/HTML/XLSX.
- **Real auto-update** — when a newer release exists, the About page can download the installer from GitHub Releases and verify it against the published SHA-256 before offering to launch it. Download and launch are two separate, explicit user actions; nothing is ever downloaded or installed silently, and a failed verification deletes the download.
- **Plugin tools** — user scripts (PowerShell, Python, …) declared by JSON manifests in a plugins folder appear in Tools next to the built-ins. Plugins are doubly opt-in (app-level switch + per-manifest `enabled`), run without a shell under a hard timeout with capped output capture.
- **Packet capture** — a bounded capture tool (seconds + packet count caps) writing standard `.pcap` files via SharpPcap (Npcap), with a raw-socket fallback on Windows; off unless explicitly run.
- **UI refresh + new app icon** — a new radar app icon (the taskbar now shows the real icon); dashboard status cards with sparklines, a real recent-events list and a latency chart; grouped, collapsible sidebar; Ctrl+K quick-run; richer status bar (web-dashboard state, version chip); light theme next to dark; Windows 11 Mica backdrop where available; and a bilingual English/Persian GUI (`GuiLanguage`) with RTL layout for Persian.

### Notes

- Settings files from 1.x upgrade in place: every 2.0 block defaults to off/empty, and new credentials (webhook URL, SNMP communities) are DPAPI-protected on first save.
- Test suite: 475 tests (376 unit, 97 integration, 2 performance). See `docs/TESTING.md` and `docs/V2_FEATURES.md`.

## 1.9.0 — 2026-11-14

### Added

- **Monitoring profile editor** — profiles are now authored in the app (Settings → Monitoring profile): add/delete profiles and edit every field, including the new **gateway target**, which the resolver now returns as part of the effective configuration and the monitor start path prefers over the Monitoring page's gateway field. Blank/invalid numeric fields are treated as "no override", exactly like the resolver's fallbacks.
- **Alert repeat reminders** — a sustained breach (latency/loss/jitter above threshold, gateway or Internet down) is re-reported every `AlertRepeatMinutes` (0 = off, the previous behaviour) with a "Still ongoing." suffix, driven by a new pure `AlertRules.CurrentBreaches` evaluation.
- **Maintenance windows** — recurring weekly windows (`MaintenanceWindows`: start/end local times, optional weekday list, overnight wraps) during which alerts are suppressed while samples keep recording; the first window is edited in Settings, additional windows can be authored in settings.json and are preserved on save.
- **Alert sound** — an optional Windows exclamation sound when a monitoring alert is raised (`Notifications.SoundOnAlert`), alongside the existing toast and outbound channels.
- **Web dashboard quick tools** — a token-authenticated `POST /api/tools/run` endpoint (ping / dns / http) with a Quick tools panel on the Live Monitoring view; same auth, verb and error contract as the monitoring-control endpoints.
- **Persian dashboard: server values** — the `fa` page now also translates what the server produces: monitoring state names, device kinds, event severities/categories and the known alert message templates (via a pattern-based message translator in the page script, numbers preserved). Wire values stay English so page logic is unaffected.
- **Uptime report** — a fifth report type that merges every stored monitoring session and summarizes availability per probe (Internet/gateway/DNS/HTTP), outage count, longest outage and averages (`UptimeCalculator`), rendered in all four formats (JSON/TXT/HTML/XLSX).
- **Scheduled diagnostics via Windows Task Scheduler** — `Scheduling.UseTaskScheduler` registers a per-user task that launches the app with `--scheduled-run`, so scheduled runs happen even while the app is closed; the headless run performs one scheduled run and exits, and the in-app timer steps aside for that schedule. The Settings save flow keeps the registered task in sync.
- **CLI mode** — `--cli ping|dns|http|quick|full [target]` runs one command against the app's services, prints the result to the console and exits with a status code. Headless invocations use their own single-instance mutex and never show UI.
- **New tools** — **Wake-on-LAN** (magic packet to a MAC, optional broadcast address), **NTP Clock Check** (SNTP offset/round-trip against a time server) and **NAT / CGNAT Check** (classifies direct / single NAT / double NAT / ISP CGNAT from the first traceroute hops plus the public IP). The Wi-Fi Analyzer now also **recommends the least congested channel** per band.
- **Automatic history retention** — `HistoryRetentionDays` (0 = keep everything) purges older sessions once at startup.
- **Settings export/import** — all settings (including credentials) can be exported to a password-protected file (AES-256 + PBKDF2-SHA256 + HMAC integrity) and imported on any machine; a wrong password or tampered file is rejected cleanly.
- **One-click support bundle** — collects redacted settings (both credentials replaced by a marker), environment info, the newest log file and a database backup into a zip in the Exports folder.
- **Weekly report email** — once a week (configurable day/time) an uptime summary of the last 7 days is emailed through the configured SMTP channel; the ISO-week key is persisted after each attempt so a week is reported exactly once.

### Changed

- **Comparison report** — now compares any two sessions chosen in two pickers on the Reports page (defaulting to the two most recent, as before) instead of always the two most recent.
- **Monitoring engine alert wiring (fix)** — the engine passed the *current* sample's latency/jitter to the threshold-crossing rules as the "previous" values, which suppressed genuine crossings; it now passes the previous sample's values, so latency/jitter alerts fire exactly on crossing as documented.

### Tests

- New unit tests (profile gateway resolution, maintenance windows, current-breach evaluation, Wake-on-LAN/NTP/NAT/Wi-Fi advisor, weekly-report planner) and integration tests (dashboard tools endpoint contract, uptime math, settings transfer round-trip/security). Full suite: **235 tests** — 179 unit, 54 integration, 2 performance.

## 1.8.0 — 2026-11-13

### Added

- **Monitoring profiles** — named overrides (`MonitoringProfiles` + `ActiveMonitoringProfile` in settings.json) for the probe targets, sampling interval and alert thresholds. Resolution is per-field: anything a profile leaves unset falls back to the global setting, and invalid profile values (blank hosts, out-of-range interval, non-positive thresholds) are ignored instead of applied. The Settings page selects the active profile; profile definitions are authored in settings.json and are preserved verbatim when saving from the UI.
- **Scheduled diagnostics** — an opt-in scheduler (Settings → Scheduled diagnostics: Quick/Full, optional target, every 1–168 hours, report export on/off). A background service checks the schedule every 30 s; due runs execute through the diagnostic orchestrator and, when enabled, export a Technical report (JSON/TXT/HTML/XLSX) for the run's session into a fresh Exports run folder. The attempt timestamp (`Scheduling.LastRunUtc`) is persisted even when a run fails, so a broken target retries next interval instead of every tick; a schedule that never ran is due immediately, and overdue schedules catch up with a single run.
- **MTR (continuous traceroute)** — a new Tools entry that repeats the trace (up to 200 cycles, Cancel keeps partial results) and accumulates per-hop statistics — sent/received, loss %, last/avg/best/worst latency — printed every 5 cycles and at the end (`HopStatisticsAccumulator` + `ContinuousTracerouteService`, fault-isolated per cycle).
- **Persian web dashboard** — a `DashboardLanguage` setting (`en`/`fa`, in Settings → Web dashboard). The Persian page is derived from the English one at dashboard start: translated static markup, `lang="fa" dir="rtl"` with an RTL CSS override block and a Tahoma-first font stack, plus a translation dictionary injected into the page script's new i18n helpers (`t()`/`tf()`) so dynamic strings (cards, charts, topology, banners, errors) are translated too; uncovered strings fall back to English.

### Changed

- **Credential storage (closes the 1.7.0 follow-up)** — the Telegram bot token and SMTP password are now stored DPAPI-protected (CurrentUser scope, `dpapi:` prefix) in settings.json. In memory they remain plain; on disk they are not. Pre-1.8.0 files with plain-text credentials are migrated automatically on load, and a value that cannot be decrypted (file copied from another machine/user) degrades to "not configured" instead of crashing.
- **NuGet lock files** — all 13 projects now carry `packages.lock.json` and `RestorePackagesWithLockFile` is enabled in `Directory.Build.props`; the CI NuGet cache is re-enabled (`cache-dependency-path: '**/packages.lock.json'`), reversing the 1.5.2 workaround.
- **Docs accuracy** — `docs/LIMITATIONS.md` is synced with shipped behavior (HTML report format, dashboard monitoring start/stop, a new "Settings and credentials" section), and RELEASING.md gained a docs-accuracy step as a release blocker.

### Tests

- 18 new unit tests (6 monitoring-profile resolution, 5 MTR aggregation/run loop, 7 schedule planner) and 4 new integration tests (DPAPI round-trip, undecryptable value handling, protected-at-rest reload, legacy plaintext migration). Full suite: **196 tests** — 154 unit, 40 integration, 2 performance.

## 1.7.0 — 2026-11-10

### Added

- **Alert notifications (Telegram + email)** — monitoring alerts can now reach you outside the app: a Telegram bot channel and an SMTP email channel, both OFF by default and configured in Settings (bot token + chat id, SMTP host/port/SSL/credentials), with a "Send test notification" button. Sending is fire-and-forget and fault-isolated, so a failed send never disturbs the monitoring loop; credentials are never logged. Note: credentials are stored in plain text in settings.json, like every other setting — encrypting them is a follow-up.
- **Web dashboard — monitoring control** — new token-authenticated `POST /api/monitoring/start` and `POST /api/monitoring/stop` endpoints (same token check as all other `/api/*` routes) with Start/Stop buttons in the dashboard that reflect the live state.
- **HTML report writer** — reports now also render as a single self-contained HTML file (inline CSS, severity coloring, all values HTML-escaped), next to JSON/TXT/XLSX. The reporting integration test now expects four formats.

### Changed

- **Web dashboard rebuilt** — all Segoe MDL2 icon glyphs replaced with inline SVG (they rendered as empty boxes on Android and non-Windows browsers); the topology view is now a real SVG map with live status colors, clickable nodes and a detail panel (table kept below as detail); canvas charts have nearest-point hover tooltips (mouse + touch) and a 10 min / 1 h / 6 h window selector; the mobile layout is reworked (2-column cards, shorter charts, full-width buttons); SSE disconnects now show a reconnecting banner with Retry plus a stall watchdog.
- **WPF appearance** — Segoe MDL2 icon glyphs replaced with inline vector icons throughout the app (including the MainWindow logo, title-bar buttons and all 11 nav icons); title-bar close button gets a red hover like the Windows caption button; pressed/disabled states added where missing; `DataGrid` selection no longer falls back to the default system blue; spacing and margins unified across pages (header gaps, toolbar button rhythm, badge widths).
- **Empty states** — History, Timeline and Reports lists now show a "no items yet" message when empty (new `Is*Empty` properties on the view models).

### Fixed

- **Page subscription leak** — Monitoring, Tools and Timeline pages subscribed to their (singleton) view models in the constructor and never unsubscribed, leaking one page instance per navigation. Subscriptions now live only while a page is Loaded and are removed on Unloaded; the Monitoring chart-refresh timer and the Tools auto-scroll timer only run while loaded.
- **Dead code removed** — the unused `ReportService._events` field/constructor parameter (assigned, never read) and a duplicated `sections_enabled` helper in `ReportService`; an orphaned doc comment in `ReportsViewModel`.

### Tests

- 13 new unit tests for the notification service (Telegram POST shape, SMTP call shape, both channels, fault isolation, no credential in error strings); 9 new integration tests for the dashboard start/stop endpoints (401 without/wrong token, 405 on GET, 503 with no handler, 409 on handler failure, no leaked details); 4 new integration tests for the HTML writer (extension, self-contained output, escaping, empty document); the reporting integration test now expects four formats.

## 1.6.0 — 2026-11-10

### Changed

- **Performance — UI marshaling** — the remaining synchronous `Dispatcher.Invoke` calls are now `InvokeAsync`: monitoring samples/alerts/state, diagnostic stage progress, toasts (including delayed dismissal), tray menu labels and the app-shell show/exit/activation paths. The engine loop no longer blocks on the UI queue; `InvokeAsync` keeps FIFO order, so updates still apply in order.
- **Performance — tool output** — `ToolsViewModel.Append` now buffers lines and flushes them in one `InvokeAsync` hop, so chatty tools (WHOIS, IP scan, port sweep) no longer pay one synchronous dispatcher round-trip — and one full output-text rebuild — per line.
- **Performance — topology** — a live probe cycle pings all nodes first and applies a single batched UI update (node colors, summaries, status line) instead of one synchronous `Invoke` per node.
- **Performance — monitoring persistence** — samples are buffered and written in one SQLite transaction every 10 samples, after 5 s at the latest, and on stop (worst-case durability delay 5 s). `IMeasurementPersistence` gained a `SaveSamplesAsync` batch method with a default implementation, so existing implementations keep compiling; the writer's single-transaction batch is used in production. The UI still receives every sample immediately.
- **Performance — charts** — `ChartView` coalesces render bursts to at most one render per 100 ms (latest data wins); pages already throttled to 2 renders/s, so this is defense-in-depth for any per-sample caller.
- **Startup** — verified, no change needed: the installer publish already passes `-p:PublishReadyToRun=true`, the web dashboard only starts when enabled, and the update check is already delayed 15 s.
- **UI polish** — dashboard stat cards have a clearer hierarchy (larger value, stronger status stripe); chart and topology controls show a "No data yet" empty state; tooltips on the chart/topology buttons and on Quick test / Reset to defaults; a hint line under the monitoring events list; list and grid virtualization is now explicit (recycling) in the shared styles.

### Tests

- Two monitoring-engine tests were updated for the batched persistence contract (faults/saves now surface at flush time: 10 samples / 5 s / on stop) and a new test proves samples are written in a single batch flushed on stop.

## 1.5.2 — 2026-11-10

### Fixed

- **CI** — `ci.yml` no longer enables NuGet caching against `**/packages.lock.json`: the repo has no lock files, so `actions/setup-dotnet` failed every run with "Some specified paths were not resolved, unable to cache dependencies" before Restore/Build/Test ever ran. Caching is off until lock files are adopted.
- **Installer** — `installer/setup.nsi` `OutFile` was `installer/NetworkDiagnosticSuite-Setup-<version>.exe`, which makensis resolved relative to the script folder as `installer/installer/...` and failed with "Can't open output file". The output name is now just the file name, so the installer lands in `installer/` as the workflow expects.

## 1.5.1 — 2026-11-10

### Changed

- **Version single source of truth** — the version now lives only in `Directory.Build.props`
  (`1.5.1`). `installer.yml` derives the version from the pushed tag and fails when the tag does
  not match the props file (workflow_dispatch builds use the props version); `setup.nsi` receives
  `-DAPPVERSION` from CI (its `0.0.0-local` default is clearly marked for untagged local builds);
  the hard-coded `1.4.0` strings in `UpdateService` (User-Agent) and `DiagnosticsViewModel`
  (`AppVersion`) were replaced by the assembly version; the installer file name is
  `NetworkDiagnosticSuite-Setup-<version>.exe` everywhere (NSIS OutFile, workflow artifact,
  release asset, README and docs); `installer/README-INSTALLER-FA.md` was rewritten to match.

### Fixed

- **Web dashboard** (`DashboardHttpServer`, extracted to Core as a UI-free, testable server with a
  thin WPF `WebDashboardService` adapter): socket I/O never happens on the UI thread or while
  holding a lock — every SSE client now owns a bounded drop-oldest `Channel<string>` and one
  writer task, `BroadcastAsync` only enqueues; dead clients are removed by dictionary key (the old
  `(null, writer)` tuple-equality removal could never match); dispatcher access uses `InvokeAsync`
  with a bounded wait instead of blocking `Invoke`; 500 responses return a generic message and log
  the exception instead of leaking `ex.Message`.
- **Dashboard access token** — a random token is generated per session, required (query `?t=…` or
  `X-Dashboard-Token` header, EventSource-compatible) for `/api/*` and `/events`, included in the
  URL the app opens, and controlled by a new `RequireDashboardToken` setting (default **on**).
- **Monitoring loop** — persistence and event-subscriber calls are wrapped in fault isolation: the
  failure is logged and surfaced through a new `Faulted` event and the loop continues (the loop
  could previously die silently on a persistence exception). Events are raised outside of the
  internal lock, the linked `CancellationTokenSource` is disposed on stop, and the (already
  `volatile`) pause flag semantics were made exact.
- **Probe targets configurable** — Internet IP, DNS name and HTTP URL moved from hard-coded
  strings into `AppSettings` (`InternetProbeHost`, `DnsProbeHost`, `HttpProbeUrl`) with a Settings
  UI, runtime normalization against invalid values, and validation.
- **App shell** — single-instance guard via a named `Mutex`: a second instance signals the first
  (which comes to front), shows a clear message and exits. The exit path no longer blocks the UI
  thread on `.GetAwaiter().GetResult()`; tray/dashboard/engine stop asynchronously under an
  overall 5-second timeout before `Shutdown`.
- **JsonSettingsService** — saves are atomic (temp file + `File.Replace`/`Move`), unreadable
  files (`IOException`/`UnauthorizedAccessException`) fall back to defaults with a logged warning,
  and `Reset` honors the validation result.
- **InputValidator.ValidateSettings** now also validates scoring weights (non-negative, sum > 0),
  `MaxChartPoints` (100–100000), `CertExpiryWarningDays` (1–365), the jitter threshold (0–5000),
  `ReportDirectory` (well-formed path or empty) and the new probe targets.
- **Database** — `PRAGMA journal_mode=WAL` (+ `synchronous=NORMAL`) is actually executed once at
  initialization; the documentation previously claimed WAL without enabling it. `busy_timeout`
  stays per-connection. Covered by a test asserting `PRAGMA journal_mode` returns `wal`.
- **DI** — `IMeasurementPersistence`, `IEventRecorder`, `IDnsService` now forward to their single
  concrete singletons (previously two `MeasurementWriter`/`EventRepository` instances existed, so
  `DashboardViewModel` read events that the engine never wrote); `LanDiscoveryService`,
  `TracerouteService` and `ToolsViewModel` use the registered `DnsService`/`DnsCache` instead of
  constructing private instances.
- **GeoIpService** — switched from plain-HTTP `ip-api.com` to HTTPS `ipwho.is` (payload parsing is
  unit-tested); lookups honestly report "unavailable" instead of failing silently.
- **WhoisService** — queries are validated (letters/digits/hyphen/dot plus IDN, no control
  characters, full domain required) and the IANA referral target must be a proper hostname —
  IP literals (loopback/private ranges included) are never connected to.
- **CommandLineRunner** — returns a `CommandLineResult` that distinguishes *timed out*, *start
  failed* and *empty output*; stderr is drained asynchronously so a chatty child cannot wedge the
  pipe; callers surface timeouts instead of pretending there was no output.
- **OutputPaths** — `RelativeToExportsRoot` honors the configured report root and compares on a
  path boundary (a sibling folder named `…2` can no longer false-match); `NewRunFolder` is
  race-safe (retries on `IOException` instead of colliding); every export now passes the
  configured report directory.
- **Installer language** — English is now the default installer UI language (Farsi remains
  available in the language dialog), matching the app language.

### Added

- **CI** — new `.github/workflows/ci.yml`: Windows build + full test suite and an Ubuntu job that
  runs the non-GUI test projects; NuGet caching; TRX result upload;
  `dotnet list package --vulnerable --include-transitive` and `--deprecated` with failure on
  High/Critical vulnerabilities. `.github/dependabot.yml` opens weekly NuGet/Actions update PRs.
- **Release integrity** — the installer workflow creates and attaches a SHA-256 checksum file,
  pins action versions, keeps the "Verify publish output" step and documents an optional
  (commented, disabled by default) code-signing step. New `docs/RELEASING.md` documents the exact
  release process.
- **Accessibility** — `AutomationProperties.Name` (and HelpText where useful) on every interactive
  control and the navigation list; a visible `FocusVisualStyle` for buttons, text boxes, combo
  boxes and list/nav items; hard-coded hex colors in `DiagnosticsPage`, `AnalyticsPage`,
  `TopologyView` and `ChartView` moved into `Themes/Colors.Dark.xaml` as named brushes; contrast
  was recomputed and fixed to meet WCAG AA (brighter critical-text red, darker badge backgrounds
  for white badge text, verified ≥4.5:1 for normal text).
- **Tests** — 55 new tests (147 total): monitoring-engine fakes (persistence/recorder throwing,
  pause/resume, stop during a blocked probe, state transitions, probe-target normalization),
  dashboard-server integration tests (snapshot, 404, token enforcement via query/header,
  generic 500, SSE isolation on client disconnect), settings validation, atomic/corrupt settings
  storage, SQLite WAL, WHOIS validation, GeoIP payload mapping, CommandLineRunner outcomes and
  OutputPaths boundary safety.
- README section **"Network traffic made by the app"** listing every external endpoint and how to
  disable each.

### Removed

- Stale `installer/windows/setup.nsi` (v1.2.0 leftover with an unversioned output name).
- Leftover `scripts/` directory (`.bat` helpers and the PDF guide generator) and `docs/guide/`
  (PDF pipeline sources) — the repo contains **no PDF pipeline** at all anymore.
- Dead `Themes/Colors.Light.xaml` (the app is dark-only since 1.4.1).
- Duplicate LTTB implementation in `Visualization` (Core.Statistics.Downsampling is the single
  implementation).
- `Microsoft.Extensions.Hosting` package from the GUI (nothing used a Host builder) — replaced by
  explicit `Microsoft.Extensions.DependencyInjection` + `Microsoft.Extensions.Logging`.

### Verification

- `dotnet build -c Release`: **0 errors**.
- `dotnet test -c Release`: **147/147 passed** (122 unit, 23 integration, 2 performance).
- Visual behavior (focus rectangles, badge colors on screen) still requires a real Windows run and
  was verified by code review and computed contrast ratios only — see `docs/LIMITATIONS.md`.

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

## 1.4.0 — 2026-11-08

(Migrated from the README's "What's new in 1.4.0" section when the
README was shortened for 3.0.0, so the record is not lost.)

- **Unified charting system** — every chart (Monitoring, Analytics,
  Dashboard) supports Line / Area / Bar types with a per-chart
  selector, a real time axis, nearest-point tooltips, legend,
  zoom/pan and PNG/SVG export.
- **Live Monitoring fixes** — the interval field keeps every
  keystroke visible and validates input (1–3600 s); charts
  re-render on a throttled timer so sampling never freezes the UI.
- **Debug/Diagnostics overhaul** — "Run selected tests" runs
  exactly the checked tests; every stage reports live status
  (QUEUED / RUNNING / DONE / FAILED), detail and duration; runs
  can be cancelled and exported as JSON.
- **Interactive topology** — canvas-based map with draggable
  nodes, wheel zoom, pan, online/offline colors, per-edge latency
  labels, live node probing (every 5 s) and PNG/JSON export.
  (The Topology section was removed in 2.7.0.)
- **Tools hub — 17 real tools**: Ping, Traceroute, DNS Lookup
  (A/AAAA/MX/TXT/NS/CNAME/PTR), Reverse DNS, TCP Port Checker,
  IP Scanner, Subnet Calculator (with subnet splitting), WHOIS,
  ARP Table, Route Table, Network Interfaces, Public IP + GeoIP,
  MAC Vendor Lookup, HTTP Header Checker, SSL Certificate
  Checker, Speed Test, WiFi Analyzer.
- **Structured exports** — every export creates its own run
  folder under `Documents\NetworkDiagnosticSuite\Exports\` with
  per-section subfolders (Monitoring, Debug, Topology, Network,
  Logs, Reports). CSV and HTML exports were removed; JSON, TXT
  and XLSX remain.
- **Local web dashboard v2** — Server-Sent-Events push, zero page
  reloads, responsive UI matching the Windows theme, live canvas
  charts, SVG topology, event feed.
- **System tray** — close-to-tray with background monitoring,
  tray menu (start/stop monitoring, open dashboard, exit) and a
  clean exit path that disposes the tray icon.
- **Update checks** — optional GitHub Releases check on startup
  plus a manual button in About.
- **About page** — developer credit and a clickable link to the
  official GitHub page.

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
