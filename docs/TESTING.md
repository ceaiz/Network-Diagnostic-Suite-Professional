# Testing

## v3.0.1 verification (fix release for the 3.0.0 RC smoke)

Local verification (packaging sandbox, xUnit console runner, TZ=UTC)
at the 3.0.1 head, 2026-11-29; CI totals are read from the PR's live
run pages and reported with the RC — never back-filled here with
invented numbers.

- Solution build: **0 warnings / 0 errors**.
- UnitTests: **856/856** (851 + `ChartPanelRawSegmentsTests`, 5:
  raw segments carry the actual points unsmoothed, split on the
  same gaps as the line emission; `LatestValue` skips the
  in-progress second bucket, is the literal last raw point without
  a time axis, and falls back when only the in-progress point
  exists).
- GuiAssetTests: **60/60** (57 + `AnomaliesHintCopyTests`, 3: EN/FA
  hint prose no longer repeats the "Likely cause:" hedge; the
  Monitoring page collapses the hint when no anomalies are active).
- PerformanceTests: **5/5**.
- GuiPerformanceTests (Windows CI only): `KindAndAxisRenderTests`
  (6) — the rendered-output gates for the smoke findings: the time
  axis installs a DateTime tick generator whose labels are distinct
  times (never the raw OADate integer); the default window frames
  the last hour with the live session rendered as a real line over
  seeded 24 h history; category axis limits are padded past the
  edge categories; Bar kind draws exactly one bar per raw point;
  Gauge kind shows the last completed bucket (4321) rather than
  the in-progress zero; the cursor readout is an overlay whose
  text cannot change the plot's arranged height.
- The web dashboard's rendering path is untouched in 3.0.1 (no
  DashboardAssets change); its 3.0.0 gates stand as-is.

## v3.0.0 verification (final version — presentation rebuild)

Local verification (packaging sandbox, xUnit console runner, TZ=UTC) at
the Stage D head; Windows/Linux CI totals for the final head are
recorded from the PR's live run pages in the Stage E docs update —
this section is never back-filled with invented numbers.

- Solution build: **0 warnings / 0 errors**.
- UnitTests: **851/851** (incl. ChartPanelModelTests — the §2.3
  invariant suite: series identity/dedupe, smoothing range clamp,
  gap segmentation, axis-label planning, donut label planning,
  gauge geometry containment at the model level).
- GuiAssetTests: **57/57** (incl. ThemeContrastTests — every text
  token ≥ 4.5:1 on every surface, both XAML themes + chart palette +
  web CSS vars; DashboardAssetsTests pins incl. the CP draw path and
  the retired legacy smoothing path staying deleted; and
  EnrichmentTimeoutWarningTests — the §3.5 warn-once gate: exactly
  one guarded emission of the enrichment-timeout warning, latch
  reset on the success path).
- PerformanceTests: **5/5** (2 pre-existing sanity gates +
  ChartPanelModelBudgetTests, below).
- IntegrationTests: the new §2.3G test
  (`Every_dashboard_series_payload_is_renderable_by_the_shared_model`)
  passes locally; the loopback-HTTP tests in this assembly are
  environmental in the sandbox and run for real on CI.
- GuiPerformanceTests (Windows CI only): ChartPanelViewTests,
  ChartStateRoundTripTests, RenderingPerformanceTests,
  MultiSectionBudgetTests (p95 < 250 ms across 13 panels),
  LayoutVerificationTests, and the Stage C gates —
  GaugeRenderBoundsTests (rendered stroked-bbox containment at 5
  sizes, the owner's 188.5 case included), BindingHygieneTests
  (rendered selection text; no object dumps anywhere),
  LayoutMatrixTests (3 sizes × 2 DPI × 4 pages), ThemeLifecycleTests
  (§3.1 theme re-subscription).

### Performance budgets (§3.4) — defined before qualification

- **Chart model build** (the per-tick presentation cost): budget —
  median of 3 builds < 250 ms at 10,000 points, gated in
  PerformanceTests on both CI OSes. Sandbox measurement (AMD EPYC
  9D25, shared vCPU, .NET 10 Release, median of 5): 500 points < 1 ms;
  1,000 points 1 ms; 10,000 points 12 ms — ~20× inside budget.
- **Multi-panel render**: budget p95 < 250 ms for 13 simultaneous
  panels (MultiSectionBudgetTests, Windows CI) — unchanged from the
  pre-3.0 gate; the new panels meet it under the same test.
- **Startup**: the app logs "main window ready in X ms from process
  start" to its Diagnostics Log on every launch. Budget: cold start
  ≤ 5 s and warm start ≤ 3 s on the owner's machine class (Surface
  Laptop 3, i7/1 TB SSD); actuals are read from the installed RC's
  Diagnostics Log during the §4 smoke and recorded in the closure
  report — they are not measurable from the build sandbox and are
  never estimated.
- **UI responsiveness under load**: covered indirectly by the render
  budgets above plus the §4.1 five-minute live run (owner smoke).

### Install / upgrade matrix (§3.3)

- Automated (CI): UpgradeFrom270/280/290Tests — settings JSON from
  2.7/2.8/2.9 loads with every value preserved and new keys defaulted
  (the 2.9.2 stall-window default of 15 s included); the v5 database
  opens unchanged with data intact. 3.0.0 ships no DB migration and
  no settings-schema change.
- Real installer on a real machine: exercised at the RC step — the
  owner installs the v3.0.0 RC over his existing installation
  (genuine settings + database carried through 2.9.0 → 2.9.1 RC →
  2.9.2 RC) and the §4 checklist verifies the app on the upgraded
  data. A clean-room fresh install is not available to this project
  (no spare Windows machine); the installer's own CI test step and
  every prior version's install on the owner's machine are the
  evidence base. Stated plainly per the brief.

### Soak (§3.2) — removed by the owner, replaced by a supervised live session

The 24-hour soak was removed from the release brief by the owner on
2026-11-28 (no machine can host a real installed soak: the build side
has no Windows host, hosted CI runners cap at 6 h and lack the owner's
network/VPN, and the owner declined to give his laptop a night). In
its place the owner offered one supervised 15–20 minute live session
on his machine (monitoring + capture running, pipeline counters and
memory observed, diagnostics bundle taken). The machine stays in its normal
everyday state for the session (Windscribe on, as it normally is);
the test does not touch, toggle or configure the VPN in any way —
it simply runs on the machine as it is, which means the pipeline is
exercised under the owner's real condition (app behind his VPN, the
2.9.1 failure scenario) with no VPN state manipulation by the test. That session
is recorded as exactly what it is — a short supervised live check,
NOT a soak; long-duration leak/accumulation behaviour remains
unverified and is listed as such in docs/LIMITATIONS.md.

## v2.9.2 local verification (final pass)

Executed at v2.9.2 packaging time with the .NET 10 SDK, same method
as the releases below (standalone xUnit console runner over the built
assemblies; GuiAssetTests with the runner copied into the test bin
directory): **build 0 warnings / 0 errors** (full solution, Release),
**unit 832/832 pass**, **GUI asset 50/50 pass**, **performance 2/2
pass**. IntegrationTests are loopback-bound in the sandbox (the
dashboard-HTTP set is environmental there, as with every release);
the class that changed for 2.9.2, `UpgradeFrom280Tests`, was run
locally after its fix: **2/2 pass**. GuiPerformanceTests (incl. the
new layout/state tests) compile locally and run only on Windows CI.

New 2.9.2 coverage, by bug:

- **Bug 1 (adapter selection / watchdog misdiagnosis):**
  `CaptureAdapterAndHealthTests` (UnitTests, 12) — the ranker puts a
  VPN tunnel that owns the default route first, a physical adapter
  ahead of a route-less VPN and of virtual plumbing, and excludes
  loopback/down/address-less adapters; the `CaptureHealthClassifier`
  truth table (Producing / NoTrafficOnAdapter / Silent); a simulated
  host loop — 600 watchdog ticks on a live loop with a silent adapter
  — never consults the watchdog (0 restarts, no give-up), while the
  frozen-loop complement classifies Silent and the watchdog does
  demand a restart; the stall-window default is 15 s.
- **Bug 2 (chart smoothing):** `ChartSeriesPreparationTests`
  (UnitTests, 7) — gap segmentation at 3× the median interval (a 1 h
  hole in a 5 s series splits; two clusters hours apart are never
  connected), the regularity gate for smoothing (regular dense =
  smooth, clustered/irregular = not, < 4 points = not), and the
  non-negative clamp.
- **Bug 3 (web charts blank):** `DashboardAssetsTests` pins
  (GuiAssetTests) — the chart-error surface exists, every chart draw
  is isolated via `safeDraw`, no silent catch remains, the
  resize/visibility/nav redraw hooks and the zero-size guard are
  present, the monitoring state label appears once, and the
  zero-sample stat cards are guarded. `DashboardChartSeriesEndToEndTests`
  (IntegrationTests, Windows CI) additionally asserts the page is
  served `Cache-Control: no-store` with the error surface present.
  Locally, the shipped page script was also exercised under a Node
  harness (stubbed DOM/canvas) with the owner's exact snapshot shape
  (7 samples, avg latency 109.1 ms, stability 86): all eight charts
  draw and the error bar stays hidden; a poisoned frame (null
  monitoring section) surfaces the error in the bar with a readable
  message instead of vanishing.
- **Bug 4 (multi-target grid):**
  `LayoutVerificationTests.Monitoring_TargetGridNameAndHostColumnsNeverCollapse`
  (GuiPerformanceTests, Windows CI) — the Name/Host columns' minimums
  (90/100 px) and their laid-out widths at 1920×1080 and 1280×720.
- **Bug 5 (misleading values / buttons):**
  `LayoutVerificationTests.Monitoring_ZeroSamplesShowDashes_AndButtonsFollowState`
  (GuiPerformanceTests, Windows CI) — at zero samples the three
  display texts are "—", the engine buttons' enabled matrix matches
  the Stopped state exactly, and the multi-target Start/Stop flags
  flip correctly across Running → Stopped. `DashboardAssetsTests`
  pin the web stat-card guard.
- **Upgrade gate:** `UpgradeFrom280Tests` / `UpgradeFrom290Tests`
  (IntegrationTests) — settings and the v5 database move to 2.9.2
  untouched; the only default that changed is the stall window
  (3 → 15 s, Bug 1), and the 2.8.0 gate's expectation was updated to
  match (see the CI record below).

What CI must prove for 2.9.2 (cannot be proven in the sandbox):
GuiPerformanceTests incl. the new layout/state tests; the full
dashboard-HTTP integration set incl. the extended
`DashboardChartSeriesEndToEndTests`. Bug 1's on-hardware behaviour
(packets actually flowing behind the owner's VPN) remains owner
verification only — the 2.9.2 smoke checklist is the settling test.

### Windows CI results for 2.9.2 (runs #153–#154, PR #35)

- Run **#153** (commit b9500123) FAILED in both jobs on exactly one
  test: `UpgradeFrom280Tests.Upgrade_Settings280Json_Loads_PreservesValues_NewKeysDefault`
  — expected 3, actual 15. The gate pinned the pre-2.9.2 stall-window
  default; Bug 1 deliberately raises that default to 15 s, and the
  gate's expectation was not updated with it. Everything else passed
  (Windows: UnitTests 832, GuiAssetTests 50, GuiPerformanceTests 45,
  PerformanceTests 2, IntegrationTests 109/110; Linux: UnitTests 832,
  IntegrationTests 109/110). No re-run was attempted — the failure is
  deterministic; the gate was fixed instead.
- Run **#154** (commit f36ea7b0, the gate fix) is **fully green:
  1,039 tests, 0 failures** in the Windows job (PerformanceTests 2,
  UnitTests 832, GuiAssetTests 50, IntegrationTests 110,
  GuiPerformanceTests 45) and **944 tests, 0 failures** in the Linux
  job (UnitTests 832, IntegrationTests 110, PerformanceTests 2).
  A docs-only commit follows this one; its run is verified green
  before merge, as with prior releases.

## v2.9.1 local verification (final pass)

Executed at v2.9.1 packaging time with the .NET 10 SDK, same method as
the releases below (standalone xUnit console runner over the built
assemblies; GuiAssetTests with the runner copied into the test bin
directory): **build 0 warnings / 0 errors** (full solution, Release),
**unit 813/813 pass**, **GUI asset 46/46 pass**, **performance 2/2
pass**, and **integration 75 pass + 33 environmental failures** of 108
discovered — the 33 are exactly the loopback-blocked set: the 32 named
2.9.0 cases (dashboard-HTTP classes + the SNMP live-agent case + the
2.9.0 traffic E2E) plus the one new 2.9.1 case,
`DashboardChartSeriesEndToEndTests` (same loopback block; it runs on
Windows CI). GuiPerformanceTests (incl. the new
`LayoutVerificationTests`) compile locally and run only on Windows CI,
as with every GUI test in this repo.

New 2.9.1 coverage, by item:

- **Item 1 (Live Traffic stall):** `LiveTrafficPipelineTests`
  (UnitTests) — stage-counter accounting on a mixed ingest (every
  captured frame is decoded or decode-dropped; every decoded packet is
  attributed, enqueued and aggregated); the session rebuild swaps
  *every* pipeline instance (buffer, aggregator, guard, attribution)
  while the lifetime counters keep advancing; a rebuild completes
  while an ingest caller is blocked mid-run and consumption then
  resumes into the new state. Plus a DefectArchive soak: 1,800 virtual
  seconds × 20 mixed frames/step (HTTPS bulk TCP, DNS, ARP, broadcast
  UDP — 36,600 frames) through the real ingest path, watchdog fed the
  lifetime enqueued counter, zero fires while production lives; then
  production stops, a restart is demanded, the session is rebuilt, and
  production resumes past the pre-stall total. Item 1's root-cause
  work: the 2.9.0 restart provably reused all pipeline state and the
  same device object, and `StopAsync` awaited the capture loop with no
  timeout; the alternatives were eliminated by code reading (decoder
  bounded — IPv6 extension walk capped at 8, TCP/UDP length-checked;
  ring buffer non-blocking, drops on full; aggregator lock-free;
  attribution holds no deadlock-capable lock; the ingest guard already
  contains per-packet exceptions, so an *exception* cannot silently
  kill the loop — the residue is a hang in the per-packet path or a
  wedged native handle, both cleared only by a true rebuild). The
  on-hardware trigger itself was NOT reproduced in the sandbox — see
  `docs/LIMITATIONS.md`; the item ships as instrumentation +
  true-restart, pending owner verification.
- **Item 2 (dashboard charts):** `DashboardChartSeriesEndToEndTests`
  (IntegrationTests, Windows CI) — known samples through real
  `TimeSeriesBuffer`s and the production `DashboardSeries.FromBuffer`
  mapping (extracted verbatim from `WebDashboardService`) through a
  real `DashboardHttpServer`; GET /api/snapshot and the SSE frame must
  carry the exact points, stale series verbatim. Locally, the fix was
  additionally exercised against the real served page under a Node
  harness: pre-fix, samples stamped 2 h ahead of the viewer rendered
  0/6 points; post-fix 6/6 (fresh samples 6/6 both ways).
- **Item 3 (gauge):** `WebGaugeGeometryTests` (UnitTests) mirror the
  shipped `gaugeGeometry` math and assert the stroked arc bounding box
  stays inside the frame at values 0/50/97/100 across 800×190,
  360×170, 1200×190 and 300×140 frames, and pin the pre-2.9.1
  formula's violation (bbox y ∈ [−43.5, 222.7] in a 190 px frame).
  `DashboardAssetsTests` pin the served JS to the same formula and to
  the data-anchored window (`windowAnchor`), and against the broken
  strings returning.
- **Item 4 (layout):** `LayoutVerificationTests` (GuiPerformanceTests,
  Windows CI) host MonitoringPage and SystemStatusPage at 1920×1080
  and 1280×720 (150%-DPI-equivalent) and assert header non-overlap,
  toolbar containment, gauge scroll-reachability, rail containment and
  the System Status label/value non-collision.
- **Upgrade gate:** `UpgradeFrom290Tests` (IntegrationTests, runs
  locally) — a 2.9.0 settings.json with non-default 2.9 keys loads with
  every value preserved; a v5 database opens unchanged (user_version
  still 5, sessions and multi-target samples intact and readable).

What CI must prove for 2.9.1 (cannot be proven in the sandbox):
GuiPerformanceTests incl. `LayoutVerificationTests` and the chart
budget tests; the full dashboard-HTTP integration set incl.
`DashboardChartSeriesEndToEndTests` and `WebDashboardTrafficEndToEndTests`;
the GUI end-to-end tests. The on-hardware stall trigger remains
owner-verification only (2.9.1 smoke checklist, item 2).

### Windows CI results for 2.9.1 (run #150, PR #34, commit 62a111f2)

The release CI run is fully green: **1,012 tests, 0 failures** in the
Windows job (PerformanceTests 2, UnitTests 813, GuiAssetTests 46,
IntegrationTests 109, GuiPerformanceTests 42) and **924 tests,
0 failures** in the Linux job (UnitTests 813, IntegrationTests 109,
PerformanceTests 2). A docs-only commit follows this one; its run is
verified green before merge, as with prior releases.

The road to green is part of the record, because three of the four
defects found were in the test infrastructure itself:

- Runs #143–#144: the new `LayoutVerificationTests` first built the
  WPF pages on the xUnit MTA thread ("The calling thread must be
  STA"), then before the service provider was installed into the
  app. Both fixed by constructing the page inside the STA host,
  provider first.
- Runs #144–#146 (cancelled at 52m/37m/16m): the Windows job hung
  silently inside GuiPerformanceTests. Run #148 exposed the root
  cause as a hard crash: `Cannot create more than one
  System.Windows.Application instance in the same AppDomain`. The
  pre-2.9 `RenderingPerformanceTests` class ran OUTSIDE the shared
  AppHost collection, spun up its own STA thread per test and created
  `new Application()` when none existed — racing the shared host's
  one-time `new App()`. WPF allows exactly one Application per
  AppDomain: the loser crashed the test host (#148) or killed the
  host thread before it signalled readiness, hanging every AppHost
  test behind it (#144–#146). The class now belongs to the AppHost
  collection and runs on the shared host; exactly one Application is
  created per test process. (The same crash had flaked once before,
  in the 2.9.0 installer run's test step.)
- Run #149: GuiPerformanceTests completed for the first time
  (41/42) — the only failure was `PipelineFileLogTests` reading
  `application.log` with `File.ReadAllTextAsync` while the app's
  file logger held it open for writing; Windows share semantics
  refuse that combination. The test now reads the live file with
  `FileShare.ReadWrite`, the way a user tailing the log would. The
  product logger's sharing mode (`FileShare.Read`) is unchanged.
- Run #146's Linux job also caught a real test-isolation defect in
  the forensic addendum's `DashboardServerLifecycleTests`: it
  counted ANY unobserved task exception in the process, including a
  foreign one from a parallel test class. It now counts only the
  forensic signature (an `ObjectDisposedException` in the flattened
  exception), which is the defect it exists to guard.

## v2.9.0 local verification (final pass)

Executed at v2.9.0 packaging time with the .NET 10 SDK, same method as the
releases below (standalone xUnit console runner over the built assemblies;
GuiAssetTests run with the runner copied into the test bin directory,
IntegrationTests with the runner outside it): **build 0 warnings / 0 errors**,
**unit 804/804 pass**, **GUI asset 44/44 pass** (FA/EN dictionary parity at
**998 keys** per dictionary), **performance 2/2 pass**, and **integration
73 pass + 32 environmental failures** of 105 discovered — the 32 are exactly
the loopback-blocked set, identical by name to the pre-existing set plus the
one new web-traffic end-to-end case: 31 dashboard-HTTP/SNMP cases plus
`WebDashboardTrafficEndToEndTests` (loopback TCP blocked in the sandbox;
it runs on Windows CI). They pass where loopback works, as they did on the
2.8.0 Windows CI run.

New 2.9.0 coverage, by group:

- **PipelineWatchdog** (UnitTests): the stall state machine over a virtual
  clock — restart demanded once per stall episode after the full window,
  progress resets the episode chain, give-up after the configured
  consecutive restarts, window clamping. Includes the literal
  stops-after-5-packets scenario.
- **DefectArchive additions** (UnitTests): the watchdog restart pin and an
  accelerated soak — 1,800 virtual seconds × 10 frames/step (18,000
  packets) through the real `LiveCaptureService.IngestFrame`, watchdog
  silent while production lives, restart demanded the moment it stops.
- **WebDashboardTrafficEndToEnd** (IntegrationTests, Windows CI):
  a real `DashboardHttpServer` + traffic provider fed by a real
  `LiveCaptureService` via `IngestFrame`; asserts `GET /api/traffic`
  returns the fed aggregates AND an SSE frame carries them. Environmental
  in the sandbox (loopback), by design.
- **ChartStateRoundTrip + MultiSectionBudget** (GuiPerformanceTests,
  Windows-only): chart kind/range survive view destruction/recreation via
  the state store; all 13 heavy-section charts render together with the
  pass p95 asserted under the 250 ms budget and per-chart render stats
  recorded.
- **Part C audit regressions** (UnitTests + IntegrationTests): the
  multi-target samples retention purge, session search beyond the LIMIT,
  two traceroute runs in one session reading back separately, the full
  session-import round trip (traces/HTTP/ports/LAN/bandwidth/MTU/
  inventory + preserved end time), the aggregator destination/process
  caps, the baseline failure backoff, the stream-reassembly gap cap, and
  same-name multi-target tracking.
- **DnsEtw** (UnitTests): the ETW payload parser (documented fields,
  variant names, numeric-type tolerance, no-name rejection) and the
  observation correlator (window matching, newest-wins, bounded store);
  the collector itself refuses honestly off-Windows.
- **WeeklySummary** (UnitTests): the 7-day roll-up — window filtering,
  target/message ranking, baseline + outage rendering.
- **ConversationsCsv** (UnitTests): the conversations export header/rows
  with RFC 4180 escaping.
- **Accessibility gates** (GuiAssetTests): every XAML-referenced string
  key exists in both dictionaries; WCAG AA contrast (≥ 4.5:1) for the
  text/surface colour pairs in both themes — the gate caught the dark
  theme's on-accent text at 3.27:1, fixed to 5.83:1.
- **UpgradeFrom280** (IntegrationTests): a 2.8.0 `settings.json` loads
  preserving values with the 2.9 keys at defaults; a v5 database opens
  unchanged (2.9 adds no migration) with sessions and multi-target
  samples intact and readable through the repositories.

### Windows CI results for 2.9.0 (runs #137–#140, PR #33)

The release head is fully green: **987 tests, 0 failures** in the Windows
Test-step log of run #140 (commit 9210f4f9) — UnitTests 804, GuiAssetTests
44, PerformanceTests 2, GuiPerformanceTests 32, IntegrationTests 105 (the
32 sandbox-environmental integration cases all pass where loopback
works). The Linux job is green too (911 tests, 0 failures). The path here
was not direct. Run #137 failed 4 of 952 — the two composition tests
(`IHistoryQuerySource` was never registered in its own right; the new
`SmartSummaryService` consumes it directly — it is now registered and
`HistoryQuestionService` resolves it from the container), the web-traffic
end-to-end test (frames fed from an address that is not local to the
machine decode as inbound, so the fed destinations never appear as
remotes; `LiveCaptureService` now populates its local-address set at
construction — direction detection no longer depends on a capture having
started — and the test feeds from the machine's real address), and the
multi-section budget test (below). Run #138, with those fixes, passed in
full (987/987). Run #139 — a docs-only commit on top of #138's code —
then failed the styled-chart budget test twice (p95 250.32 ms, re-run
262.51 ms, against #138's 150.42 ms on identical code): all three chart
budget tests shared the same measurement flaw, timing dispatcher wall
clock around `RenderAll + Pump`, which includes ChartView's fixed
~180 ms animation playback (a Render-priority timer the pump must wait
out) plus shared-runner variance. All three now sum the charts' own
recorded render durations per pass — the quantity the budget actually
governs; the p95 < 250 ms budget itself is unchanged. Run #140, with
that correction, passed in full.

Exact `gui-performance.txt` lines from run #140 (chart lines now report
recorded render cost; the dispatcher wall average is printed alongside
for transparency):

```
CAPTURE-TO-DISPLAY (synthetic pipeline, newest packet per 500 ms consume): median 0.05 ms, avg 0.07 ms, p95 0.18 ms, max 1.00 ms over 50 samples
CAPTURE-TO-DISPLAY (synthetic pipeline, full 2000-packet snapshot window): median 15.98 ms, avg 15.84 ms, p95 25.53 ms, max 26.47 ms over 2000 samples
STARTUP INIT (in-process initialization, NOT cold start): 1869.1 ms
CHART RENDER (4 Inspector charts, 60-point series, per 1 s tick): avg 2.29 ms, p95 6.53 ms, max 24.52 ms over 30 renders (dispatcher wall avg 42.47 ms — includes the fixed animation playback)
INGEST: 20000 packets in 135.7 ms = 147351 pkt/s
TICK (snapshot+filter+rows+aggregator reads): avg 0.32 ms, p95 0.24 ms, max 5.79 ms over 30 ticks
CHART RENDER STYLED (v2.8 arc gauge + band + heatmap + 6-series overlay, per tick): avg 5.95 ms, p95 13.26 ms, max 33.13 ms over 30 renders (dispatcher wall avg 67.05 ms — includes the fixed animation playback)
```

And the multi-section budget line, from the test's standard output in
run #140's results TRX (render cost per pass across all 13 charts;
budget p95 < 250 ms):

```
MULTI-SECTION RENDER (13 charts/pass): avg 28.13 ms, p95 63.31 ms over 20 passes (dispatcher wall avg 342.91 ms — includes the fixed animation playback, see class note)
```

The STARTUP INIT line remains the in-process proxy on shared CI hardware
(see the 2.8.0 investigation below — a measurement artifact, not a cold
start); the real cold start is recorded per launch by the app's own
StartupTimeline in the Diagnostics Log.

## v2.8.0 local verification (final pass)

Executed at v2.8.0 packaging time with the .NET 10 SDK, same method as the
releases below (standalone xUnit console runner over the built assemblies;
GuiAssetTests run with the runner copied into the test bin directory,
IntegrationTests with the runner outside it): **build 0 warnings / 0 errors**,
**unit 779/779 pass**, **GUI asset 42/42 pass** (FA/EN dictionary parity at
**975 keys** per dictionary), **performance 2/2 pass**, and **integration
67 pass + 31 environmental failures** of 98 discovered — the 31 are exactly
the loopback-blocked set, identical by name to the pre-existing set: 30
dashboard-HTTP cases (including the 4 new `DashboardChartEndpointsTests`,
blocked by the same loopback-TCP gate as every dashboard case since 1.5.x)
plus the SNMP v3 live-agent case (loopback UDP blocked, EPERM). They pass
where loopback works, as they did on the 2.7.0 Windows CI run.

New 2.8.0 coverage, by group:

- **MultiTargetFkFault** (IntegrationTests): sessionless multi-target events
  record with a NULL `session_id` instead of FK-failing on `0`; a monitor
  alert for a UI-created target persists and reads back; an event with a
  real session still records that session.
- **MultiTargetSamplesPersistence** (IntegrationTests): per-target samples
  write to the new `multi_target_samples` table (schema v5), read back, and
  feed the chart query the desktop overlay, sparklines and web history use.
- **GaugeAxis** (GuiPerformanceTests, Windows-only): every chart kind —
  line/area/bar/step-line/gauge/categorical bars/pie — constructs and
  renders on a reused plot, including time-series→gauge→time-series kind
  cycles, and a healthy kind cycle reports no render failure. This pins the
  "Date axis must have a ITickGenerator generator" defect.
- **ChartOverhaul** (unit `ChartOverhaulMathTests` + GuiPerformanceTests
  `ChartOverhaulTests`, Windows-only for the render half): band bucketing,
  Catmull-Rom smoothing, range filtering, hour-of-day × day heatmap
  aggregation, sparkline normalization, unified-crosshair lookup and
  threshold-crossing markers over the shared Core math; the render half
  drives the new ChartView content (band, heatmap, arc gauge, overlay).
- **DefectArchive** (UnitTests): the four 2.7 defects pinned under explicit
  permanent names with a defect-to-suite mapping in the file header —
  `DefectArchive_ClockAxisMismatch_*`, `DefectArchive_MultiTargetInput_*`,
  `DefectArchive_TrafficSilentDeath_*`, `DefectArchive_ToolsSilentFailure_*`. The
  two 2.8 defects carry their own defect-named suites (MultiTargetFkFault,
  GaugeAxis above).
- **UpgradeFrom270** (IntegrationTests): a real 2.7.0 `settings.json` loads
  preserving values and dropping the removed webhook/legacy keys (the
  reserialized settings contain no "Webhook"); a v4 database migrates to v5
  with sessions and events intact.
- **DnsEgressLeakCheck** (UnitTests): the egress verdict matrix over
  test-double probe answers — matching egress = consistent, differing
  egress = leak, failed/absent probe = inconclusive (never "no leak") —
  plus egress extraction from A/TXT answers and junk rejection.
- **Composition / smoke / e2e** (GuiPerformanceTests, Windows-only, carried
  from 2.7.1): the DI container built through `AppServices` resolves every
  registered service + all 12 navigation view-models + MainWindow; every
  tool's primary command executes against the real composition (DnsApply
  excluded from execution only); synthetic frames through
  `LiveCaptureService.IngestFrame` land in the Inspector's bound list model.
- **CSV Info column** (UnitTests): the Traffic CSV export's appended `Info`
  column carries the dissection summary, with a DNS-row regression test.
- **Cert-trust guide** (GuiAssetTests): the Settings dashboard section's
  guide strings exist in both dictionaries (parity at 975 keys).
- **De-flaked MonitoringEngineTests** (item 22): the remaining sleep-based
  waits now poll (`WaitUntilAsync`); no production code changed.

### Local headless chart-performance measurements (Part D)

Measured locally in the packaging sandbox with the headless chart-perf
harness over the new styled renderers — **sandbox CPU, shared and
unrepresentative of any real PC**; the Windows numbers come from
GuiPerformanceTests on CI (pending, below). Budget: p95 < 250 ms.

```
styled line:            avg 18.05 ms, p95 52.25 ms
min/avg/max band:                   p95 39.40 ms
arc gauge:                          p95  8.87 ms
heatmap:                            p95 31.75 ms
6-series overlay:                   p95 77.83 ms
combined styled tick:   avg 63.39 ms, p95 162.27 ms   (budget 250 ms)
```

### STARTUP INIT investigation (item 23) + ColdStartHost

The 2.7.0 CI STARTUP INIT elevation (3,141.9 ms on run #127, 3,964.1 ms on
run #126, against 992.0 ms for 2.6.0) was investigated in 2.8.0. Finding:
**measurement artifact.** STARTUP INIT is an in-process proxy — it
constructs two objects inside an already-warm test host on a shared CI
runner — so it prices host warm-up and runner contention, not the app's
cold start, and no code path in the app regressed to explain a 3× move.
To measure the real thing, 2.8.0 adds `tests/ColdStartHost` (a standalone
harness, not part of the solution build): a fresh process per run doing
the non-UI init work `App.OnStartup` performs — settings load, database
open + full migration chain, capture/GeoIP construction. Measured locally
(sandbox CPU):

```
process wall-clock (launch → exit):        153–187 ms
in-process init, fresh database:           106–146 ms
in-process init, warm (already migrated):   90–97 ms
```

The WPF segment (window creation, XAML/resource load, first render) cannot
run off Windows and is **not** measured by ColdStartHost; on Windows it is
recorded per launch by the app's own StartupTimeline in the Diagnostics Log.

### Windows CI results for 2.8.0 (run #133, PR #32, commit 5300339)

The release CI run is fully green: **950 tests, 0 failures** in the Windows
Test-step log — UnitTests 779, GuiAssetTests 42, PerformanceTests 2,
GuiPerformanceTests 29, IntegrationTests 98 (the 31 sandbox-environmental
integration cases all pass where loopback works). The path here was not
direct: run #130 failed in the Windows Build step (analyzer CA2027 treated
as error in the new `ToolsSmokeTests` timeout pattern — fixed by switching
to `Task.WaitAsync`), and runs #131/#132 failed exactly 2 of 950 — the two
composition tests constructing `MainWindow`, root-caused via the full
exception chain to `Cannot locate resource 'assets/app.ico'` (the window
icon's unqualified `pack://application` URI only resolves when the GUI
assembly is the process entry assembly; the URI is now assembly-qualified).
Run #133, with both fixes, passed in full.

Exact `gui-performance.txt` lines from run #133:

```
CAPTURE-TO-DISPLAY (synthetic pipeline, newest packet per 500 ms consume): median 0.03 ms, avg 0.10 ms, p95 0.13 ms, max 2.73 ms over 50 samples
CAPTURE-TO-DISPLAY (synthetic pipeline, full 2000-packet snapshot window): median 13.82 ms, avg 13.89 ms, p95 20.22 ms, max 20.88 ms over 2000 samples
STARTUP INIT (in-process initialization, NOT cold start): 2758.6 ms
CHART RENDER (4 Inspector charts, 60-point series, per 1 s tick): avg 25.64 ms, p95 45.93 ms, max 352.33 ms over 30 renders
INGEST: 20000 packets in 49.2 ms = 406150 pkt/s
TICK (snapshot+filter+rows+aggregator reads): avg 0.13 ms, p95 0.25 ms, max 0.61 ms over 30 ticks
CHART RENDER STYLED (v2.8 arc gauge + band + heatmap + 6-series overlay, per tick): avg 21.92 ms, p95 57.78 ms, max 67.76 ms over 30 renders
```

All standing budgets hold (ingest > 20k pkt/s; tick p95 < 100 ms; chart
render p95 < 250 ms — the new styled set included, p95 57.78 ms).
STARTUP INIT read 1,009.1 ms on run #131 and 2,758.6 ms on run #133 of the
same PR — the single-sample in-process proxy swinging by ~2.7× on identical
code is itself the confirmation of the item-23 verdict (measurement
artifact, not a regression); the true cold-start figures above stand.

Still settled only by the RC smoke gate (`docs/OWNER-SMOKE-CHECKLIST.md`)
before tagging: the **WPF cold-start segment** (StartupTimeline "main
window ready" on a Windows machine) and all on-screen behaviour.

Executed at v2.6.0 packaging time with the .NET 10 SDK. Local verification used the
standalone xUnit console runner over the built assemblies (the sandbox cannot host
`dotnet test`/vstest): **unit 674/674 pass**, **GUI asset 20/20 pass** (including
FA/EN dictionary parity at **963 keys** per dictionary), **performance 2/2 pass**,
and **integration 56 pass + 27 environmental failures** of the 83 cases the console
runner discovers — the 27 are exactly the 26 dashboard-HTTP cases (the sandbox
blocks loopback TCP listeners) plus the SNMP v3 live-agent case (loopback UDP
blocked, EPERM); both groups pass where loopback works, as they did on the 2.5.0
Windows CI run (which discovered 112 integration cases under vstest). For 2.6.0
the full suite passed on Windows CI — both jobs green on PR #30 (runs #120 and
#121). The retained `test-results-windows` artifact held only the 3-test
GuiPerformanceTests TRX, so an exact single CI test total was not preserved and
none is claimed; the per-project local counts above stand as the verified
figures. ## v2.7.0 local verification (pre-release)

Executed at v2.7.0 packaging time with the .NET 10 SDK, same method as above
(standalone xUnit console runner): **build 0 warnings / 0 errors**, **unit 756/756
pass**, **GUI asset 36/36 pass** (FA/EN dictionary parity at **958 keys** per
dictionary), **performance 2/2 pass**, and **integration 59 pass + 27
environmental failures** of 86 discovered — the 27 are the same sandbox
loopback set as every prior release.

On Windows CI the full suite passed for 2.7.0 — both jobs green on PR #31
(run #127, commit 4ff08f4), with **884 tests and 0 failures** in the Windows
Test-step log: unit 756/756, GUI asset 36/36, performance 2/2, GUI
performance 4/4, integration 86/86. (The totals come from the per-assembly
log lines: the uploaded `test-results-windows` TRX retains only the last
project's results — the same pre-existing CI quirk noted for 2.6.0 above.)
The first PR run (#126) failed exactly one test,
`Samples_are_persisted_in_batches_and_flushed_on_stop`: a sleep-based timing
test that asserted after a fixed delay and woke before the monitoring
engine's second sample on the shared runner. The test now polls for the
observable condition instead of sleeping a fixed interval; no production
code changed, and run #127 passed in full.

New 2.7.0 coverage: **timestamp policy**
(8 deterministic tests under controlled timezones — UTC, UTC+3:30, UTC−5, DST
parametrized — pinning the chart-axis local-time fix), **Inspector pipeline**
(pipeline-latency tracker percentiles, snapshot sequence gating against stale
overwrites, last-known-owner cache TTL, wildcard-listener matching, PID-reuse
name cache, honest attribution classification), **target-host validation**
(hostname/IPv4/IPv6 accept/reject matrix + duplicate handling) and the
settings-grid read-only guards, **icon system** (every nav/tool icon is a
well-formed vector path; no hex color literals in page XAML; theme dictionary
key parity), **network health** (band mapping, live-input building from engine
samples with multi-target fallback, end-to-end scoring through the real
`QualityScorer`), **command palette + profiles** (action build/filter ranking,
profile validation and create/rename/delete/switch transitions), and
**retention** (batched session + event purges across the 500-row batch
boundary, exact totals, records at the cutoff kept). One watch item: a single
transient failure was observed once in the Inspector streaming tests during
development and did not recur in five subsequent runs or on Windows CI run
#127; the streaming p95 bound stands at < 100 ms. The GUI performance
tests gained **CAPTURE-TO-DISPLAY** median/avg/p95/max lines for the release
CI artifact; no local values exist (Windows-only suite) — the first measured
values, from run #127, are quoted below.

The GUI performance tests compile locally but execute only on Windows
CI (no WPF runtime in the sandbox); since 2.6.0 they also write their measured
lines to `gui-performance.txt`, which CI uploads as a dedicated
`gui-performance-results` artifact so the exact numbers survive the run (in
2.5.0 they were lost inside a single retained TRX). The exact lines measured on
Windows CI run #121 (PR #30, commit 17967fd) are:

```
STARTUP INIT (in-process initialization, NOT cold start): 992.0 ms
CHART RENDER (4 Inspector charts, 60-point series, per 1 s tick): avg 16.65 ms, p95 27.25 ms, max 114.68 ms over 30 renders
INGEST: 20000 packets in 45.9 ms = 436157 pkt/s
TICK (snapshot+filter+rows+aggregator reads): avg 0.19 ms, p95 0.12 ms, max 3.40 ms over 30 ticks
```

All 2.5-era budgets are met (ingest > 20k pkt/s, tick p95 < 100 ms, render
p95 < 250 ms). The STARTUP INIT line measures in-process initialization only —
explicitly **not** a cold-start measurement.

For 2.7.0 the suite also emits the CAPTURE-TO-DISPLAY lines. The exact lines
measured on Windows CI run #127 (PR #31, commit 4ff08f4) are:

```
CAPTURE-TO-DISPLAY (synthetic pipeline, newest packet per 500 ms consume): median 0.05 ms, avg 0.20 ms, p95 0.25 ms, max 5.98 ms over 50 samples
CAPTURE-TO-DISPLAY (synthetic pipeline, full 2000-packet snapshot window): median 21.67 ms, avg 21.55 ms, p95 30.77 ms, max 31.82 ms over 2000 samples
STARTUP INIT (in-process initialization, NOT cold start): 3141.9 ms
CHART RENDER (4 Inspector charts, 60-point series, per 1 s tick): avg 30.43 ms, p95 34.93 ms, max 380.92 ms over 30 renders
INGEST: 20000 packets in 55.1 ms = 362871 pkt/s
TICK (snapshot+filter+rows+aggregator reads): avg 0.17 ms, p95 0.32 ms, max 0.52 ms over 30 ticks
```

All standing budgets are met by wide margins (ingest 362,871 pkt/s against
> 20k pkt/s; tick p95 0.32 ms against < 100 ms; render p95 34.93 ms against
< 250 ms), and capture-to-display is far below the 500 ms target on both
measures (p95 0.25 ms for the newest-packet consume; p95 30.77 ms across the
full 2000-packet snapshot window). Three honesty notes:

- **Shared-runner variance on INGEST is large.** Run #126 of the same PR —
  identical code except the de-flaked test — measured INGEST at 498,163
  pkt/s. Runs #126 and #127 therefore bracket the 2.6.0 figure of 436,157
  pkt/s, and no ingest regression or improvement is claimed from either
  single run.
- **STARTUP INIT is elevated against 2.6.0 in both 2.7.0 runs** (3,141.9 ms
  on run #127 and 3,964.1 ms on run #126, against 992.0 ms on run #121).
  This is recorded as an observed elevation of the in-process init proxy on
  the CI runner and flagged as a **watch item** — it is not explained away,
  and it remains an initialization proxy, not a cold-start measurement.
- **The CHART RENDER workload changed in 2.7.0** (the render test now drives
  the four Inspector charts under the 2.7.0 definition), so its avg/p95 are
  not directly comparable with the 2.6.0 line above; the standing render
  budget is met either way.

| Project | Count | What is covered |
| --- | --- | --- |
| GuiPerformanceTests | 3 | **(2.5, Windows-only)** the Traffic Inspector's real rendering path on the Windows CI runner: a synthetic 20,000-packet flood through the capture buffer + aggregator (ingest rate), 30 simulated display ticks (snapshot 2000 → filter → 500 rows → all aggregator snapshot reads; avg/p95/max), and 30 renders of the four Inspector ChartViews (throughput/process time series, protocol donut, destination bars) inside a real window (avg/p95/max). **(2.6)** the measured lines are additionally written to `gui-performance.txt`, uploaded by CI as its own artifact so the exact numbers survive; a third test measures startup-critical view-model/service initialization in-process (an initialization proxy, explicitly NOT a cold-start measurement) and records it in the same file. Budgets (ingest > 20k pkt/s, tick p95 < 100 ms, render p95 < 250 ms) are sanity gates for shared CI hardware, not the deliverable |
| UnitTests | 779 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation (incl. scoring weights, chart points, cert-expiry, report directory, probe targets), settings threshold ordering, thread-safe time-series buffer, analytics rules, alert transitions, subnet calculator (parse/split/class/scope), version-tag parsing, DNS cache hits/misses/expiry, MAC vendor lookup + normalization, Wi-Fi survey netsh parsing, **monitoring-engine fault tolerance (persistence/recorder failures, pause/resume, stop during a blocked probe, state transitions, probe-target normalization)**, **WHOIS query/referral validation, GeoIP payload mapping, CommandLineRunner outcome distinction, OutputPaths boundary safety**, **monitoring-profile resolution (per-field fallback, invalid values ignored)**, **MTR per-hop statistics aggregation + fault-isolated run loop**, **schedule planner due-time arithmetic**, **(2.0) multi-target status tracker transitions/group rollup/mute + maintenance suppression, LAN discovery CIDR math + ARP parsing + baseline diff, speed-test math/URI/history, SNMP varbind mapping + uptime formatting, PCAP writer byte layout, webhook payload shapes (Generic/Discord/Slack) + channel fault isolation, update asset selection + SHA-256 parsing/verification, GeoIP projection/framing + public-IP classification**, **(2.1) outage correlation thresholds, TCP port probe loopback behaviour, bufferbloat grade bands, DNS resolver catalog merge, system-DNS netsh argument building, SNMP v3 configuration validation, Telegram /status parsing + chat gating, topology health bands + radial layout, dashboard widget ordering**, **(2.2) notification attempt recording + master-switch/no-channel gate distinction + real-alert gate evaluation, Telegram deleteWebhook/409 + offset-after-reply + /targets//report parsing, multi-target gate reasons, MonitorTargets Kind/Port save/load round-trip, dashboard certificate generation + netsh command shape, LAN device watcher join/leave (silent first-poll baseline), topology snapshot JSON round-trip + differ (MAC/IP matching, position-only = no diff), speed-quality baseline evaluator, encrypted-DNS catalog endpoints + DoH framing, DNS leak verdict matrix, SNMP live-agent env gating**, **(2.3) session close-on-stop with engine-owned completion + quality score, gateway target classifier (same-as-internet, public hostname/address, private/loopback ranges, latency plausibility, session-19 shape), lightweight HTTP probe request shape (HEAD first, ranged-GET fallback on 405/501, zero body bytes consumed, 2xx/3xx success), silent-failure surfacing (throwing probe raises engine Faulted, throwing Telegram provider recorded)**, **(2.4) Phase 0 regressions (multi-target stop timeout surfacing, dashboard server dispose safety/idempotence, GeoIP/inventory dispose idempotence, DNS cache expired-entry eviction, invariant export-folder format under fa-IR culture), packet decoding (Ethernet/IPv4/IPv6/TCP/UDP/DNS qname, TLS ClientHello SNI, plaintext HTTP, truncation/garbage fuzz safety), ring-buffer cap + drop counting + concurrent adds, process-attribution matching (TCP exact/local-only/inbound, UDP out/in, short-lived miss), GeoIP record mapping + private-IP short-circuit + real-database lookups when the DB-IP files are present (no-op on CI), traffic aggregator bucketing/per-process/protocol/destination ordering with an injected clock, 100k-packet flood through buffer + aggregator, SNMP ifXTable mapping (Counter64, per-interface HC preference, ifXTable-only rows), counter math (32-bit wrap, 64-bit reset via plausibility cap)**, **(2.5) packet-decoder link types (raw-IP via DLT_RAW/LINKTYPE_RAW, the screenshot's exact 45-00-00-28 fixture decoded as raw IP AND mislabelled as Ethernet, BSD-null headers, LLDP/non-IP staying Other, bad-length IP-like frames staying Other, IPv6 extension-header walking), link-type mapping per capture source, capture failure classification + invalid-interface handling (hostname input never throws), packet CSV export (header, RFC 4180 escaping, empty fields), packet-list filter (protocol/process/address criteria), aggregator per-second series pruning + reverse-DNS cache bound, GeoIP updater failure kinds (404/500/transport), audit round-2 core regressions (caller cancellation propagating out of the HTTP probe/certificate/bandwidth/WHOIS services instead of becoming a failed result, encrypted-DNS resolver disposing only the HttpClient it owns, dashboard start-after-dispose rejection, two settings instances saving to one directory without temp-file leftovers, faulted database initialization being retried)** — and the 2.4 rate-tracker tests removed together with the dead `SnmpRateTracker` class (net unit delta +33)**, **(2.6) removal regressions (legacy settings JSON with the removed Telegram/SMTP/plugin sections loads and keeps the webhook channel), multi-target live-apply (settings persist through the real settings service; a running monitor switches to the new targets/interval, stops when disabled, stays paused when paused; tracker prunes removed targets), deep packet analysis (DNS/HTTP/TLS parsers incl. compression pointers and truncated sweeps, dissection-tree shape/offsets, conversation aggregation math, TCP reconstruction with out-of-order + retransmitted segments, pcapng round-trips incl. raw-IP/mixed/big-endian, 3,800 fuzz mutations with no-throw assertions), Inspector wiring (app-protocol summaries + filter criteria + copy-details text), smart brain (baseline math + SQL-moment equivalence + insufficient-history silence, anomaly persistence thresholds, root-cause decision table, history Q&A intents in EN + FA incl. Arabic-letter/Persian-digit variants against real SQLite fixtures, engine integration recording anomalies as events), GUI wiring prose renderers + desktop/sound alert gate, global-search matching, speed-test chart data with trailing 7-day averages** — Telegram/SMTP/plugin test classes were deleted with their features (net unit delta +112 vs 2.5.0)** |
| IntegrationTests | 98 discovered by the local console runner (vstest/CI count produced by the release run) | SQLite migrations idempotence (now through schema v4, incl. topology_snapshots) + **WAL journal mode**, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × five formats (JSON/TXT/HTML/XLSX/**PDF**), orchestrator end-to-end against a local HTTP server, **dashboard HTTP/SSE server (snapshot, 404, token enforcement via query/header, generic 500, SSE client isolation, monitoring start/stop control)**, **DPAPI secret protection (round-trip, protected at rest, legacy plaintext migration, undecryptable value handling)**, **(2.0) history trend bucketing + speed-test persistence + legacy JSON session import (idempotent), plugin manifest/catalog/runner incl. dual-gate refusal, real run and timeout kill, PDF generation (header, pagination, hostile input)**, **(2.1) dashboard share-token read/control split + PWA asset routes**, **(2.2) topology snapshot storage round-trip, dashboard control routes driven in the SPA shape (owner token via query string, 409/403/401 outcomes), HTTPS start surfacing, DPAPI unprotect-failure visibility, env-gated SNMP v3 live-agent test (dormant without NDSP_SNMP_TEST_AGENT)**, **(2.3) session crash-recovery (orphaned session closed at last-activity time, scored, [Recovered]-marked, idempotent; closed sessions untouched), exit close without the marker, first-close-wins completion, monitor-session JSON export carrying sample-derived ping/DNS/HTTP detail seeded with session 19's exact values, startup initialization coordination (idempotent StartInitialization, ReadyTask completing only after the full migration chain)**, **(2.4) SNMP v3 live test against a self-hosted simulator agent (hand-rolled on SharpSnmpLib messaging/security types, SHA-256 + AES-128, serving ifXTable counters above 2^32; production poll path asserted incl. the exact 64-bit values, wrong-password negative case; runs wherever loopback UDP works — CI/dev machines — and fails environmentally in the UDP-blocked packaging sandbox)**, **(2.6) the plugin manifest/catalog/runner cases were deleted together with the plugin system; settings-transfer gains a corrupt-import validation case; smart-brain repository coverage lives in UnitTests (real temp SQLite)** |
| GuiAssetTests | 42 | **(2.2, Windows-only)** the REAL served dashboard assets: script-tag balance (the 2.1.0 dead-buttons regression), no literal `<script>` inside script bodies, document completeness, no unresolved placeholders, service-worker cache hygiene, FA/EN dictionary parity + referenced-key coverage, **(2.3) assets served from Core after the DashboardAssets move, "HTTP response (HEAD)" label assertions, per-key placeholder-set parity, round-3 key presence (834 keys per dictionary)**, **(2.4) dictionary parity at 877 keys incl. the 43 Traffic Inspector keys**, **(2.5) parity at 898 keys incl. the 21 new Traffic error/filter/export keys, with placeholder sets matching per key**, **(2.6) parity at 963 keys (removed features' keys deleted; Inspector deep-analysis, anomaly/hint, Q&A, search and chart keys added), placeholder sets matching per key** |
| PerformanceTests | 2 | 500k thread-safe buffer writes, 5k-sample bulk insert + full session read |

## v2.7.1 hotfix verification

Executed at v2.7.1 packaging time with the .NET 10 SDK, same method as
above (standalone xUnit console runner): **build 0 warnings / 0 errors**,
**unit 769/769 pass** (756 at 2.7.0 + 13 new), **GUI asset 36/36 pass**
(FA/EN dictionary parity at **969 keys** per dictionary), **performance
2/2 pass**, and **integration 59 pass + 27 environmental failures** of 86
— the same sandbox loopback set as every prior release. Windows CI totals
for 2.7.1 are **pending the release run** and are not claimed here.

New 2.7.1 coverage:

- **PacketIngestGuard** (unit): a throwing per-packet action never
  escapes, failures are counted with the first error kept, a success
  resets the consecutive counter (intermittent bad packets can never
  stop capture), and the stop signal fires only at 50 consecutive
  failures — the exact containment the capture loops now run under.
- **End-to-end Traffic ingest** (unit): synthetic Ethernet/IPv4 UDP+TCP
  frames through the real pipeline entry point
  (`LiveCaptureService.IngestFrame` — decode → attribution → ring buffer
  → aggregator), asserting the snapshot is non-empty with the data
  intact and every aggregator read (protocol share, top destinations,
  throughput, per-process) carries the traffic; raw-IP frames likewise;
  malformed/truncated/non-IP frames never throw and leave the pipeline
  healthy. Before 2.7.1 no test exercised this path (the latency tests
  fed the buffer directly).
- **Adversarial attribution** (unit): IPv6 endpoints with an IPv6 owner
  row, port-less ICMP, packets with no parsed IPs, wildcard/edge owner
  rows (0.0.0.0, ::, PID 0 / 4 / int.MaxValue) — `ResolveAttribution`
  classifies every shape and never throws.
- **DI composition** (GuiPerformanceTests, Windows-only; the project now
  has 8 tests): the container is built through `AppServices` — the same
  registration code path `App.OnStartup` uses — and EVERY registered
  service is resolved, plus all 12 navigation view-models and
  MainWindow explicitly. Authoring note: against the v2.7.0 baseline
  registrations this passes (verified during the investigation by
  resolving the verbatim baseline registration block in a harness —
  every service resolved; composition was not the 2.7.0 root cause).
  The test is a permanent guardrail, not a regression pin.
- **Per-tool smoke** (GuiPerformanceTests, Windows-only): the Tools
  view-model from the real composition; every tool's primary command
  executed with fast local inputs; completion without an escaping
  exception is required of all, and locally-deterministic tools (subnet
  calculator, MAC lookup, ARP/route/interface tables, localhost DNS)
  must finish without a section error. DnsApply is excluded from
  execution only (it writes the machine's DNS configuration).
- **Inspector end-to-end at the composition level**
  (GuiPerformanceTests, Windows-only): view-model + capture service
  from the real composition, synthetic frames via `IngestFrame`, the
  view-model's real packet refresh invoked, and the bound list model
  asserted non-empty with both destinations present.

## Conventions

- Tests never touch the network beyond localhost and loopback; the orchestrator test and the
  dashboard tests spin up local `HttpListener`s on ephemeral ports. The SNMP v3 live test
  (2.4) hosts its own agent on loopback UDP and runs wherever loopback UDP is permitted
  (CI runners, dev machines); in the packaging sandbox UDP is blocked outright and the
  test fails for that environmental reason alone. The GeoIP real-database test no-ops
  when the DB-IP files are absent (CI) and asserts real lookups where they are present.
- Every test uses its own temp directory and cleans up.
- The `CommandLineRunner` outcome tests use `ping`/`cmd` on Windows and `sleep`/`true`/`echo` on
  Unix, selected at runtime.
- Runtime-only WPF behavior (window launch, focus visuals, tray icon) is not automatable on
  Linux and is covered by compilation plus code review — see LIMITATIONS.md.

## Running

```bat
dotnet test NetworkDiagnosticSuiteProfessional.sln -c Release
```
