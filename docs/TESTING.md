# Testing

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
| UnitTests | 674 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation (incl. scoring weights, chart points, cert-expiry, report directory, probe targets), settings threshold ordering, thread-safe time-series buffer, analytics rules, alert transitions, subnet calculator (parse/split/class/scope), version-tag parsing, DNS cache hits/misses/expiry, MAC vendor lookup + normalization, Wi-Fi survey netsh parsing, **monitoring-engine fault tolerance (persistence/recorder failures, pause/resume, stop during a blocked probe, state transitions, probe-target normalization)**, **WHOIS query/referral validation, GeoIP payload mapping, CommandLineRunner outcome distinction, OutputPaths boundary safety**, **monitoring-profile resolution (per-field fallback, invalid values ignored)**, **MTR per-hop statistics aggregation + fault-isolated run loop**, **schedule planner due-time arithmetic**, **(2.0) multi-target status tracker transitions/group rollup/mute + maintenance suppression, LAN discovery CIDR math + ARP parsing + baseline diff, speed-test math/URI/history, SNMP varbind mapping + uptime formatting, PCAP writer byte layout, webhook payload shapes (Generic/Discord/Slack) + channel fault isolation, update asset selection + SHA-256 parsing/verification, GeoIP projection/framing + public-IP classification**, **(2.1) outage correlation thresholds, TCP port probe loopback behaviour, bufferbloat grade bands, DNS resolver catalog merge, system-DNS netsh argument building, SNMP v3 configuration validation, Telegram /status parsing + chat gating, topology health bands + radial layout, dashboard widget ordering**, **(2.2) notification attempt recording + master-switch/no-channel gate distinction + real-alert gate evaluation, Telegram deleteWebhook/409 + offset-after-reply + /targets//report parsing, multi-target gate reasons, MonitorTargets Kind/Port save/load round-trip, dashboard certificate generation + netsh command shape, LAN device watcher join/leave (silent first-poll baseline), topology snapshot JSON round-trip + differ (MAC/IP matching, position-only = no diff), speed-quality baseline evaluator, encrypted-DNS catalog endpoints + DoH framing, DNS leak verdict matrix, SNMP live-agent env gating**, **(2.3) session close-on-stop with engine-owned completion + quality score, gateway target classifier (same-as-internet, public hostname/address, private/loopback ranges, latency plausibility, session-19 shape), lightweight HTTP probe request shape (HEAD first, ranged-GET fallback on 405/501, zero body bytes consumed, 2xx/3xx success), silent-failure surfacing (throwing probe raises engine Faulted, throwing Telegram provider recorded)**, **(2.4) Phase 0 regressions (multi-target stop timeout surfacing, dashboard server dispose safety/idempotence, GeoIP/inventory dispose idempotence, DNS cache expired-entry eviction, invariant export-folder format under fa-IR culture), packet decoding (Ethernet/IPv4/IPv6/TCP/UDP/DNS qname, TLS ClientHello SNI, plaintext HTTP, truncation/garbage fuzz safety), ring-buffer cap + drop counting + concurrent adds, process-attribution matching (TCP exact/local-only/inbound, UDP out/in, short-lived miss), GeoIP record mapping + private-IP short-circuit + real-database lookups when the DB-IP files are present (no-op on CI), traffic aggregator bucketing/per-process/protocol/destination ordering with an injected clock, 100k-packet flood through buffer + aggregator, SNMP ifXTable mapping (Counter64, per-interface HC preference, ifXTable-only rows), counter math (32-bit wrap, 64-bit reset via plausibility cap)**, **(2.5) packet-decoder link types (raw-IP via DLT_RAW/LINKTYPE_RAW, the screenshot's exact 45-00-00-28 fixture decoded as raw IP AND mislabelled as Ethernet, BSD-null headers, LLDP/non-IP staying Other, bad-length IP-like frames staying Other, IPv6 extension-header walking), link-type mapping per capture source, capture failure classification + invalid-interface handling (hostname input never throws), packet CSV export (header, RFC 4180 escaping, empty fields), packet-list filter (protocol/process/address criteria), aggregator per-second series pruning + reverse-DNS cache bound, GeoIP updater failure kinds (404/500/transport), audit round-2 core regressions (caller cancellation propagating out of the HTTP probe/certificate/bandwidth/WHOIS services instead of becoming a failed result, encrypted-DNS resolver disposing only the HttpClient it owns, dashboard start-after-dispose rejection, two settings instances saving to one directory without temp-file leftovers, faulted database initialization being retried)** — and the 2.4 rate-tracker tests removed together with the dead `SnmpRateTracker` class (net unit delta +33)**, **(2.6) removal regressions (legacy settings JSON with the removed Telegram/SMTP/plugin sections loads and keeps the webhook channel), multi-target live-apply (settings persist through the real settings service; a running monitor switches to the new targets/interval, stops when disabled, stays paused when paused; tracker prunes removed targets), deep packet analysis (DNS/HTTP/TLS parsers incl. compression pointers and truncated sweeps, dissection-tree shape/offsets, conversation aggregation math, TCP reconstruction with out-of-order + retransmitted segments, pcapng round-trips incl. raw-IP/mixed/big-endian, 3,800 fuzz mutations with no-throw assertions), Inspector wiring (app-protocol summaries + filter criteria + copy-details text), smart brain (baseline math + SQL-moment equivalence + insufficient-history silence, anomaly persistence thresholds, root-cause decision table, history Q&A intents in EN + FA incl. Arabic-letter/Persian-digit variants against real SQLite fixtures, engine integration recording anomalies as events), GUI wiring prose renderers + desktop/sound alert gate, global-search matching, speed-test chart data with trailing 7-day averages** — Telegram/SMTP/plugin test classes were deleted with their features (net unit delta +112 vs 2.5.0)** |
| IntegrationTests | 83 discovered by the local console runner (vstest/CI count produced by the release run) | SQLite migrations idempotence (now through schema v4, incl. topology_snapshots) + **WAL journal mode**, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × five formats (JSON/TXT/HTML/XLSX/**PDF**), orchestrator end-to-end against a local HTTP server, **dashboard HTTP/SSE server (snapshot, 404, token enforcement via query/header, generic 500, SSE client isolation, monitoring start/stop control)**, **DPAPI secret protection (round-trip, protected at rest, legacy plaintext migration, undecryptable value handling)**, **(2.0) history trend bucketing + speed-test persistence + legacy JSON session import (idempotent), plugin manifest/catalog/runner incl. dual-gate refusal, real run and timeout kill, PDF generation (header, pagination, hostile input)**, **(2.1) dashboard share-token read/control split + PWA asset routes**, **(2.2) topology snapshot storage round-trip, dashboard control routes driven in the SPA shape (owner token via query string, 409/403/401 outcomes), HTTPS start surfacing, DPAPI unprotect-failure visibility, env-gated SNMP v3 live-agent test (dormant without NDSP_SNMP_TEST_AGENT)**, **(2.3) session crash-recovery (orphaned session closed at last-activity time, scored, [Recovered]-marked, idempotent; closed sessions untouched), exit close without the marker, first-close-wins completion, monitor-session JSON export carrying sample-derived ping/DNS/HTTP detail seeded with session 19's exact values, startup initialization coordination (idempotent StartInitialization, ReadyTask completing only after the full migration chain)**, **(2.4) SNMP v3 live test against a self-hosted simulator agent (hand-rolled on SharpSnmpLib messaging/security types, SHA-256 + AES-128, serving ifXTable counters above 2^32; production poll path asserted incl. the exact 64-bit values, wrong-password negative case; runs wherever loopback UDP works — CI/dev machines — and fails environmentally in the UDP-blocked packaging sandbox)**, **(2.6) the plugin manifest/catalog/runner cases were deleted together with the plugin system; settings-transfer gains a corrupt-import validation case; smart-brain repository coverage lives in UnitTests (real temp SQLite)** |
| GuiAssetTests | 20 | **(2.2, Windows-only)** the REAL served dashboard assets: script-tag balance (the 2.1.0 dead-buttons regression), no literal `<script>` inside script bodies, document completeness, no unresolved placeholders, service-worker cache hygiene, FA/EN dictionary parity + referenced-key coverage, **(2.3) assets served from Core after the DashboardAssets move, "HTTP response (HEAD)" label assertions, per-key placeholder-set parity, round-3 key presence (834 keys per dictionary)**, **(2.4) dictionary parity at 877 keys incl. the 43 Traffic Inspector keys**, **(2.5) parity at 898 keys incl. the 21 new Traffic error/filter/export keys, with placeholder sets matching per key**, **(2.6) parity at 963 keys (removed features' keys deleted; Inspector deep-analysis, anomaly/hint, Q&A, search and chart keys added), placeholder sets matching per key** |
| PerformanceTests | 2 | 500k thread-safe buffer writes, 5k-sample bulk insert + full session read |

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
