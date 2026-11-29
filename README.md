# Network Diagnostic Suite Professional

A professional, production-ready **Windows desktop application** for network diagnostics,
real-time monitoring, analytics and reporting — plus a **local web
dashboard** that mirrors live data in the browser.

**Version 3.0.0 (FINAL)** · Created by **Amir (ceaiz)** ·
Official repository: <https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional>

> **Verification status:** this source tree builds with the .NET 10 SDK (`dotnet build -c Release`
> — 0 errors, 0 warnings). Local verification (xUnit console runner, packaging sandbox):
> **804 unit tests, 44 GUI asset tests and 2 performance tests, all passing**; the integration
> suite runs 73 passing with 32 failures that are purely environmental (the sandbox blocks
> loopback TCP/UDP — dashboard-HTTP, SNMP live-agent and the web-traffic end-to-end tests;
> they pass where loopback works). The full Windows CI totals (including the Windows-only GUI
> performance tests) are confirmed by the release's Windows CI run and recorded in a follow-up
> docs commit, as with 2.8.0. On-screen verification happens via the RC smoke checklist
> (`docs/OWNER-SMOKE-CHECKLIST.md`) before tagging. The WPF GUI itself can only
> *run* on Windows 10/11.
> See `docs/LIMITATIONS.md`.

---

## What's new in 2.9.0

Headline: the release that answers the owner's installed-2.8.0 test report — his five defects fixed first, a full code audit, the Monitoring UI overhaul, and the remaining feature work.

- **Live data stalls are now self-healing** — a pipeline watchdog (3 s stall window, configurable) watches the capture and monitoring pipelines: on a stall it restarts the pipeline in place and records it in the Diagnostics Log and System Status; the Inspector's refresh path is fully fault-guarded, and hidden sections no longer burn the UI thread (multi-section lag fixed at the mechanism). The 2.8.0 trigger itself was never reproduced off the owner's machine, so this stays *fixed by hardening — pending owner verification*, settled by the RC smoke gate.
- **Charts no longer reset on navigation** — each chart's kind and range persist across page switches and are restored when the view is recreated.
- **Web Live Traffic actually flows now** — the dashboard broadcasts on Inspector activity too, the SPA polls the traffic endpoint while its section is open, and a real end-to-end test (real HTTP server, real capture ingest) pins the feed on Windows CI.
- **Monitoring UI overhaul** — large splitter-resizable chart panels with size presets, sortable targets/anomalies grids (persisted), overlay series ordering, an events order toggle, and the multi-target overlay as a first-class chart panel.
- **Full code audit** — 29 findings (27 fixed, 2 kept with reasons), including a service-host dashboard that could never authenticate (tokens were generated and discarded) and an unboundedly growing multi-target samples table (no retention path existed).
- **ETW DNS attribution** — DNS observations from the Microsoft-Windows-DNS-Client ETW provider, with the attribution source (ETW / connection table / unknown) shown honestly in the packet detail; graceful fallback to the existing attribution.
- **Weekly smart summary** — a local roll-up of the week's notable events, baselines and outages, generated into Exports/Reports on demand and automatically when a week has passed.
- **Deep packet completion** — filtered-view pcapng export, conversations CSV export, per-flow pcapng export.
- **Accessibility** — WCAG AA contrast gates in both themes (one real failure found and fixed: on-accent text in the dark theme), full EN/FA parity at 998 keys per dictionary.
- **Sole credit** — the project is now credited to **Amir (ceaiz)** alone, everywhere.

## What's new in 2.8.0

Headline: the release that **settles 2.7.x** — the unshipped 2.7.1 hardening, both new 2.7.0 defects root-caused, the webhook channel removed, a full chart overhaul, and Live Traffic in the web dashboard.

- **Multi-Target fixed end to end** — the "SQLite Error 19: FOREIGN KEY constraint failed" fault is root-caused (sessionless events recorded `session_id = 0` against a real FK) and fixed (NULL, as the schema intends); per-target samples now **persist** (schema v5, `multi_target_samples`), so the multi-target charts render real history: a combined overlay chart and per-row sparklines on desktop, and the same history in the web dashboard's grid.
- **Gauge / date-axis error fixed** — a reused chart plot kept its DateTime axis into the gauge/bar renderers, whose `SetTicks` then threw ("Date axis must have a ITickGenerator generator") as an Unexpected-error popup. The renderers restore a numeric axis first, and any chart construction failure now goes to the Diagnostics Log + inline text instead of a popup.
- **Chart overhaul (desktop + web)** — one shared palette/math core for both surfaces: gradient area fills, spline smoothing, animated transitions, arc gauges with color zones, a unified crosshair tooltip (one timestamp, every series), a 1m/5m/1h/24h/All range selector, threshold lines and disconnect markers — plus new chart types: min/avg/max bands, a traffic hour-of-day heatmap, multi-target sparklines/overlay, and a GeoIP country chart.
- **Web dashboard Live Traffic parity** — a full Live Traffic section (throughput, protocol donut, destinations, GeoIP countries, heatmap) fed by new token-guarded `/api/traffic` and `/api/multi-targets` endpoints, and Multi-Target history in the web Live Monitoring view.
- **Webhook alerts removed** — the generic webhook channel (settings, payload shaping, credential storage) is gone; the remaining alert channels are in-app alerts and desktop notifications with optional sound. Older settings files load cleanly and drop the removed keys.
- **Carried in from the unshipped 2.7.1 hotfix** — capture silent-death hardening (per-packet fault containment; capture can now only fail *visibly*), Tools silent-failure elimination (error banner + Diagnostics Log + startup self-check + per-tool smoke tests), the DI composition / end-to-end guardrail tests, section health on System Status, and the Copy diagnostics bundle. Both hardening fixes are marked *fixed by hardening — pending owner verification*, settled by the RC smoke gate before tagging.
- **Small items** — the Traffic CSV export gains an **Info** column (dissection summary incl. DNS query names); the remaining sleep-based tests are de-flaked; the elevated STARTUP INIT CI figure is investigated and shown to be a **measurement artifact** (true fresh-process non-UI init: 106–146 ms fresh DB / 90–97 ms warm, sandbox CPU — see `docs/TESTING.md`); a **real DNS egress leak check** joins the answer-comparison check; Settings gains an in-app **HTTPS certificate-trust guide**; the four 2.7 defects are pinned by named **defect-archive** tests; and an upgrade gate proves 2.7.0 settings + a v4 database upgrade cleanly to 2.8.0/v5.

## What's new in 2.7.1 (hotfix, shipped as part of 2.8.0)

Hotfix for the two v2.7.0 regressions — **Live Traffic completely dead** (no packets, no charts, no error) and the **Tools section not working** — and for the silence that hid them:

- **Capture can no longer die silently** — per-packet processing in both capture loops is fault-contained: an isolated bad packet is counted and skipped, and a sustained failure stops capture *visibly* (error state, banner, log entry) instead of leaving a blank page behind a loop that reports itself running.
- **Failures are visible by design now** — a startup self-check (capture service + Tools/Inspector composition) recorded on the System Status page, a reusable **in-section error banner** (Traffic Inspector + Tools) with a **Copy diagnostics** action, section-health indicators, and a one-click **diagnostics bundle** (version, OS, Npcap, GeoIP, section health, recent log entries).
- **New guardrail tests** — a DI composition test over the app's real registration code path, an end-to-end Traffic test through the real ingest pipeline, per-tool smoke tests, and adversarial attribution tests. The 2.7.0 root causes were *not* a broken composition (proven against the baseline registrations) — see the CHANGELOG for the full investigation record. Both fixes are marked *fixed by hardening — pending owner verification* on the installed build.

## What's new in 2.7.0

Headline: **cleanup, stability and UI modernization** — all four owner-reported defects fixed at their root causes, the Topology section and Analysis tab removed, and the interface unified: completed light/dark themes, one vector icon system, a global network health bar, a Ctrl+K command palette, named settings profiles, a low-resource mode and a System Status page.

- **Live Monitoring clock fixed** — chart axes plotted UTC values against wall-clock labels, so the axis disagreed with the system clock (and with the app's own tooltips). All chart time conversion now goes through a single timestamp policy, with deterministic timezone-controlled regression tests.
- **Multi-Target input fixed** — a global DataGrid style silently forced every grid read-only, so the settings target grid could not be edited at all. The grid is editable again, display grids declare read-only explicitly, and invalid hostnames/IPs now block the save with a clear localized message instead of being silently dropped.
- **Live Traffic (Inspector) overhaul** — the pipeline was instrumented end-to-end first: the in-process path is sub-millisecond, and the real causes were UI-side. Refresh timers no longer run at background dispatcher priority, chart ticks can no longer overwrite fresh data with stale snapshots, and process attribution keeps last-known owners, matches wildcard listeners, and classifies honestly (System / Unknown) instead of dropping programs. Capture-to-display latency is now measured into the Windows performance artifact.
- **Icons unified** — navigation and tools now share one 24×24 stroke vector icon system; the old mixed font-glyph set (and a navigation template that could hide icons when titles changed) is gone.
- **Removals** — dashboard card rearrangement (fixed layout instead), the entire Topology section (page, service, web view/API — the historical database table stays so existing databases keep loading), and the Analysis tab. The analytics engine and smart-brain services stay: Diagnostics and Reporting depend on them.
- **UI modernization** — light + dark themes completed (no hardcoded page colors; charts now follow a theme switch live), a slim **network health bar** on every page (0–100 score from the existing quality engine over live signals, plain-language status, active profile, low-resource indicator), **Ctrl+K command palette**, **named settings profiles** that switch through the existing live-apply path, **low-resource mode** (UI refresh cadences ×3 — capture itself never drops data), a **System Status page** (version, OS, Npcap, GeoIP, database, recent errors), and **automatic history retention** (configurable period; sessions and network events pruned in bounded batches at startup and every few hours).

## What's new in 2.6.0

Headline: **Wireshark-level deep packet analysis** in the Traffic Inspector and a **smart brain** for monitoring — baselines learned from your own history, anomaly detection with plain-language root-cause hints, and a local history Q&A in Persian and English. Telegram, email notifications and the plugin system are **removed**.

- **Deep packet analysis** — a Wireshark-style dissection tree for every packet; typed DNS/HTTP/TLS parsers (DNS names, HTTP method/host/status, TLS SNI/versions) surfaced as a column and filters; a Conversations/Flows view with click-through to a flow's packets; Follow TCP Stream (and the UDP equivalent) with sequence-ordered reconstruction; and **pcapng save/open** so captures can be filed and re-analysed offline through the same decoder as live traffic. The buffer now retains raw frames (16 KiB/packet cap) to power all of this, and 3,800 fuzz mutations prove the parsers never throw on hostile input.
- **Smart brain** — per-target baselines (latency, jitter, loss, DNS, throughput) learned from the local monitoring history over a rolling 7-day window; anomalies (sustained latency elevation, loss bursts, DNS slowdowns, throughput collapse) flagged with severity against the learned spread — never from a single spike — shown live, recorded as events, and sent to the remaining alert channels; a root-cause hint in FA/EN («احتمالاً قطعی سمت ISP است…») with its evidence; and a template-based **history Q&A** («دیروز اینترنت کی قطع شد؟» / "When did the internet drop yesterday?") answered from recorded data only.
- **Multi-Target apply bug fixed** — saved multi-target settings persisted but a running session never picked them up (no reconfigure path existed). Sessions now apply new settings live (targets, interval, thresholds), with regression tests over the whole chain; the Service host applies them too.
- **Removals** — Telegram (bot, commands, alert channel), SMTP email alerts, and the plugin system are gone, with their settings, UI and credentials handling. Legacy settings files load cleanly; the remaining alert channels are in-app alerts, webhooks, and new **desktop notifications + optional sound**. The scheduled weekly report is now a **local PDF** saved to a folder you choose — it is never sent.
- **Light items** — exact GUI-performance numbers now survive CI as their own artifact; settings import validates and reports corrupt files clearly; global search across targets/devices/history; speed-test history chart with a 7-day average; release notes shown in-app before installing an update; per-launch startup timing in the Diagnostics Log; new Live Monitoring chart types (area, bar, step-line, gauge) persisted per panel; Dependabot SharpSnmpLib 12.5.8, Extensions.Hosting/DI/Logging and Test.Sdk 18.12.0 (security fix) merged on green CI (PDFsharp 6.5.0 still pending — see CHANGELOG).

## What's new in 2.5.0

Headline: the **Traffic Inspector is fixed and completed** — the garbled packet list some users saw (IP-header bytes shown as MAC-like addresses, every protocol "Other") is root-caused and fixed — on top of a second full-codebase audit.

- **Decoder fix (confirmed bug)** — capture sources that deliver raw IP frames (the raw-socket fallback, and SharpPcap devices reporting the legacy DLT_RAW link type) were parsed as Ethernet frames, shifting every field by the 14-byte header that isn't there. The frame/link type is now tracked per capture source, the decoder additionally recognises a raw-IP frame even when a source mislabels it, IPv6 extension headers are walked, and byte-level fixtures — including the exact `45-00-00-28…` pattern from the field report — pin the behaviour. An invalid Interface value (e.g. a hostname typed by mistake) now auto-selects the active adapter instead of failing the capture start, and capture/GeoIP errors are separate, plain FA/EN messages (technical detail goes to the Diagnostics Log only).
- **Inspector completion** — filters by process, by protocol and by source/destination text; pause now freezes the whole display coherently (capture continues in the background); the details pane gains the attributed process and GeoIP country/organization; the (filtered) packet list exports to CSV.
- **Phase 0 audit, round 2** — every file re-audited, including all post-2.4 code: page→singleton event leaks, an app-exit path that could hang forever, an O(n²) chart decimation, sequential topology probing of a full /24, caller cancellation swallowed as "failed probe" results in four network services, an undisposed owned `HttpClient`, a monitoring race where a late-exiting loop could close the *new* session, a settings temp-file collision between the GUI and Service hosts, and more — each fixed with a regression test; the build stays at zero warnings.
- **Windows rendering, measured for the first time** — a new GUI performance test project runs the Inspector pipeline and its four ScottPlot charts under a synthetic 20,000-packet flood on the Windows CI runner and records ingest rate and per-tick/render costs into the CI results (budgets are sanity gates; the numbers are reported in `docs/LIMITATIONS.md` / `docs/TESTING.md`). In the packaging sandbox the same pipeline measures ≈48k pkt/s ingest (2.4 figure) with sub-millisecond snapshot rounds.
- **Housekeeping** — `Microsoft.Data.Sqlite` 11.0.0 (via Dependabot) is in; the dead `SnmpRateTracker` (built in 2.4, never wired to a consumer) is removed with its tests; the uninstaller now waits for the Windows Service to actually stop before deleting its files.

## What's new in 2.4.0

Headline: a **Live Traffic Inspector**, on top of a full-codebase audit pass. Plus SNMP closure and installer work.

- **Live Traffic Inspector** — a Wireshark-lite page on the existing capture engine (Npcap/SharpPcap or the elevated raw-socket fallback): a live packet list (time, source → destination, protocol, length, owning process) with decoded per-packet details (TCP flags, DNS query names, TLS SNI, HTTP host/method…), kept responsive under load by a capped 10,000-packet ring buffer, a virtualized list, a 2 Hz list refresh and 1 Hz chart sampling.
- **Per-process attribution + local GeoIP** — packets and flows are tagged with the owning Windows process by correlating 5-tuples against the TCP/UDP connection tables, and destinations are enriched with reverse DNS and country/organization from a **local** DB-IP lite database (downloaded once as a static file; no traffic data ever leaves the machine). Attribution is best-effort — see LIMITATIONS.md.
- **Four live charts** — overall throughput, per-process traffic, a protocol-share **donut** (DNS/HTTPS/QUIC/…) and top destinations, all sampled live from the same pipeline (measured at ≈48k packets/s end-to-end in the packaging sandbox).
- **Phase 0: full code audit** — the whole codebase was audited before any feature work (swallowed exceptions, undisposed resources, races, dead code): an SSE handler leak per disconnected dashboard client, a timing-leaking dashboard token comparison, a swallowed multi-target stop timeout, an unbounded DNS cache, a culture-sensitive export-folder bug, and a fleet of undisposed `HttpClient`/`CancellationTokenSource` owners are fixed, each with a regression test; the build is warning-free with the .NET analyzers as errors.
- **SNMP closure** — interface counters now come from the **64-bit ifXTable** (silent per-interface fallback to 32-bit ifTable), with wrap-safe rate math that treats implausible deltas as counter resets; and SNMP v3 is **live-verified** against a self-hosted software agent simulator (SHA-256 + AES-128) in the integration suite — no physical device needed.
- **Installer** — the Windows Service host is now an **optional component** (default on; GUI-only installs can skip its ~99 MB footprint), and the compression/startup trade-off is measured with real numbers in LIMITATIONS.md (the one-line workflow change that would remove the per-launch decompression pass is still recommended — it cannot be made from the repo).

## What's new in 2.3.0

A stability + performance release — no new features; it fixes what real use exposed and closes the 2.2.0 partials.

- **Sessions always close and score now** — a real session export showed a monitor session with `EndedAt = null` and no quality score: only the Monitoring page's Stop button ever completed a session, so app exit, the service host, or a crash left it open forever. The engine itself now closes its session (first close wins), app exit has a safety-net close, and startup crash recovery closes orphaned sessions — scored, with `EndedAt` at their last activity and a `[Recovered]` marker in the notes.
- **Session exports carry the real detail** — the JSON export's Ping/DNS/HTTP arrays were empty for monitor sessions; they are now filled from the session's recorded samples (fields never recorded stay honestly empty — nothing is invented).
- **The HTTP sample is a response time, not a page download** — the probe sent a full GET and read up to 10 MB (≈2.1 s for a heavy page vs ≈210 ms ping). It now sends HEAD (ranged-GET fallback) and never reads the body, and the metric is labelled **"HTTP response (HEAD)"** everywhere.
- **Gateway misconfiguration warns instead of misleading** — setting a public hostname (e.g. youtube.com) as the "gateway" duplicated the Internet metrics and fired LAN latency/jitter warnings against the open internet. The Monitoring page now warns when the gateway equals the internet target, is a public address/hostname, or shows an implausible LAN latency — also when saving such a profile in Settings.
- **Faster, calmer cold startup** — the window appears after only the synchronous minimum; database init/migrations run off the UI thread and the remaining services start deferred, in order, with failures recorded (startup milestones with timings are in the Diagnostics Log). Measured honestly in `docs/LIMITATIONS.md` / CHANGELOG: the database itself was never the bottleneck; one workflow-pinned cost (single-file compression) is documented as a recommended follow-up.
- **No silent failures, round three** — seventeen more swallowed-failure sites (engine probes, dashboard server, settings corruption, history import, Telegram providers…) now record to the Diagnostics Log; a blocking `GetAwaiter().GetResult()` came out of the Telegram `/report` path.
- **Localization round three** — 834 FA/EN keys (was 372): the Tools output surface and catalogue, and the remaining view models' runtime text are localized; the precise remaining-English inventory is in LIMITATIONS.md.
- **Windows Service completed** — the service host now serves the **full dashboard SPA** (assets moved to Core; real snapshot/topology providers; /report reads the real session store) and **ships inside the installer** (`Service\` folder next to the app; registration still via the bundled elevated `install-service.ps1` — the per-user installer cannot register services, and its finish page says so).

## What's new in 2.2.0

- **Three 2.1.0 bugs fixed at the root** — the web dashboard's dead buttons (a malformed `<script>` tag in the served page silently killed the whole SPA script; now covered by tests against the real assets), Telegram alerts that never arrived while the test message did (send outcomes were discarded by design; every attempt is now recorded and visible, and gate blocks are distinguishable), and the multi-target grid that silently stayed "Disabled" (it now has its own Start/Stop controls and always states the reason). Theme of the release: no silent failure paths — see the new **Diagnostics Log** page.
- **New-device-on-LAN alerts** — periodic discovery against the known-device baseline alerts (in-app + notification channels) when a device joins the network, and keeps a join/leave history.
- **HTTPS web dashboard** — opt-in, with a self-signed certificate generated and persisted by the app, completing the PWA story on LAN origins (one-time elevated `netsh` binding on Windows; the app shows the exact commands).
- **Topology snapshot + diff** — save a topology snapshot and see what changed since: devices added/removed, address and health changes.
- **ISP quality-drop alerts** — scheduled speed tests are compared with your own baseline median; a material drop raises an alert.
- **DNS over HTTPS/TLS + leak check** — the diagnostics benchmark also queries DoH/DoT endpoints (Cloudflare/Google/Quad9) and a leak-check stage compares configured vs actually-answering resolvers.
- **Windows Service mode** — a new headless host (`NetworkDiagnostic.Service`) runs monitoring, multi-target, notifications, Telegram commands, the dashboard, device watching and scheduled speed tests 24/7 without the GUI (install scripts included; not yet part of the installer).
- **More Telegram commands** — /targets (multi-target summary) and /report (latest session) join /status, configured chat only.
- **Runtime localization, round two** — 372 FA/EN keys (was 276): the mini widget and the main view models' status/toast text are localized; the exact remaining English surfaces are listed in LIMITATIONS.md.

## What's new in 2.1.0

- **Live LAN topology map** — the topology view is now radial and alive: the gateway sits in the centre with discovered devices on a ring around it, every node is coloured by health (green ok · yellow slow · red down/critical) from live 5-second ping probes, node details/exports carry the latest measured latency, and while live mode is on the LAN is re-discovered on a configurable interval so devices that join or leave show up.
- **Web dashboard completion** — opt-in **LAN access** (token still required; Windows URL-ACL/firewall guidance when binding is refused), a **read-only share link** (the share token can read everything but control endpoints answer 403), and **PWA** support (manifest, service worker, icon — installable from the browser, works from a phone on the same network). Live SSE updates and the responsive layout were already there and are unchanged.
- **DNS benchmark + one-click DNS** — the benchmark now also compares the Iranian resolvers **Shecan** (178.22.122.100) and **Electro** (78.157.42.100), and a new **Apply System DNS** tool sets the active adapter's DNS to a catalog resolver (Shecan, Electro, Radar, Cloudflare, Google, Quad9) or restores DHCP with one run (Windows, elevation-aware).
- **Service monitoring** — multi-target entries can now be **TCP port checks** (in addition to Ping and HTTP): a target watches a service port and reports connect latency.
- **Bufferbloat test** — latency idle vs under download/upload load against the configured speed-test endpoints, graded **A+ to F**.
- **SNMP v3** — SNMP devices can now be polled with USM authentication (MD5/SHA-1/SHA-256) and privacy (DES/AES-128); v3 passwords are DPAPI-protected like the other credentials.
- **Fuller localization** — the deep tool pages' XAML UI strings are now in the FA/EN resource dictionaries (Persian mode covers the pages, not just the chrome); see LIMITATIONS.md for the remaining boundary.
- **Floating mini widget** — an optional always-on-top mini window with the current monitoring state, latency and target health.
- **Two-way Telegram** — send **/status** to your bot (from the configured chat only) and it replies with the current monitoring status.
- **Smart outage alerts** — when most targets go down at once, one correlated alert says the likely cause is the ISP/uplink instead of treating every destination as separately broken.
- **Dashboard widgets** — headline cards can be reordered with ◀ ▶ and the order persists; dependency updates from Dependabot are folded in (SQLite 10.0.14, CommunityToolkit.Mvvm 8.4.2, ClosedXML 0.105.1; the GitHub Actions bumps stay open as PRs #1–#4 because the API app cannot write workflow files).

## What's new in 2.0.1

- **Tray icon fix** — the system-tray icon now shows the radar app icon in the released single-file build (it previously fell back to the generic Windows icon because `Assembly.Location` is empty for single-file publishes; the tray service now resolves the executable path via `Environment.ProcessPath`).

## What's new in 2.0.0

- **Multi-target live monitoring** — many hosts watched at once in a color-status grid, organized in groups with per-group alert muting; Ping or HTTP probes per target, transition alerts that honour maintenance windows.
- **LAN discovery** — subnet scans (up to a /22) listing IP/MAC/vendor/hostname per device, with a known-device baseline that flags genuinely new devices (MAC-matched, so DHCP moves don't re-flag).
- **Speed test, built in** — download/upload/latency against configurable endpoints, 500-entry history, optional scheduled runs, and results recorded in the SQLite history store.
- **SNMP monitoring** — v2c polling of routers/switches (uptime, interface status and traffic counters) via SharpSnmpLib; community strings are DPAPI-protected.
- **Webhook alerts** — Telegram and email gain a third channel: generic JSON webhooks with Discord/Slack payload shapes; the webhook URL is DPAPI-protected and never logged.
- **Traceroute map** — hops geolocated through a configurable provider and plotted on an offline schematic map with automatic route framing.
- **History trends + PDF reports** — SQLite schema v3 adds speed-test results and bounded long-range latency/uptime trend queries for Analytics; every report type now also exports as PDF.
- **Real auto-update** — the About page can download a new installer from GitHub Releases and verify its SHA-256 before offering to launch it; two explicit clicks, never silent, and a failed verification deletes the download.
- **Plugin tools + packet capture** — your own scripts (JSON manifest, doubly opt-in, no shell, timeout- and output-capped) appear in Tools; a bounded capture tool writes standard `.pcap` files (SharpPcap/Npcap, raw-socket fallback).
- **Refreshed UI + new icon** — a radar app icon (also in the taskbar), dashboard status cards with sparklines, a real recent-events list and latency chart, grouped collapsible sidebar, Ctrl+K quick-run, light theme, Mica backdrop on Windows 11, and a bilingual English/Persian GUI with RTL layout. Design notes: `docs/V2_FEATURES.md`.

## What's new in 1.9.0

- **Profile editor** — monitoring profiles are now created and edited inside Settings (no more hand-editing settings.json), including a new per-profile **gateway target**.
- **Smarter alerts** — sustained breaches re-alert on a configurable interval, maintenance windows silence alerts on a weekly schedule, and an optional alert sound joins the existing toast/Telegram/email channels. A wiring fix also makes latency/jitter alerts fire exactly on threshold crossing.
- **Dashboard quick tools + fuller Persian** — run ping/DNS/HTTP probes from the web dashboard (`POST /api/tools/run`), and the Persian page now translates server-produced values too: state names, device kinds, severities and the alert message templates.
- **Uptime report** — a new report type summarizing availability per probe, outages and averages across all stored monitoring sessions.
- **Runs while closed** — scheduled diagnostics can register with Windows Task Scheduler (the app runs one schedule headlessly via `--scheduled-run`), and a new **CLI mode** (`--cli ping|dns|http|quick|full`) makes every check scriptable.
- **New tools** — Wake-on-LAN, NTP Clock Check and a NAT/CGNAT detector; the Wi-Fi Analyzer now recommends the least congested channel.
- **Housekeeping** — automatic history retention, password-protected settings export/import, a one-click support bundle (credentials redacted), a weekly uptime report email, and comparison reports between any two sessions.

## What's new in 1.8.0

- **Protected credentials** — the Telegram bot token and SMTP password are no longer stored in plain text: settings.json now keeps them DPAPI-protected (current Windows user), and files written by older versions migrate automatically on first load.
- **Monitoring profiles** — named profiles in settings.json can override the probe targets, sampling interval and alert thresholds; the active profile is picked in Settings and every unset field falls back to the global value.
- **Scheduled diagnostics** — an opt-in scheduler runs a Quick or Full diagnostic every 1–168 hours while the app is running and can export a Technical report (JSON/TXT/HTML/XLSX) for each run.
- **MTR tool** — continuous traceroute in Tools: repeated traces with a per-hop table of loss % and last/avg/best/worst latency that builds up over up to 200 cycles.
- **Persian web dashboard** — a new dashboard language setting (en/fa); the Persian page is fully RTL with translated labels, including the live script-driven strings.
- **Build** — NuGet lock files for all 13 projects, so the CI NuGet cache is enabled again (reversing the 1.5.2 workaround); LIMITATIONS.md is synced with actual behavior and docs accuracy is now a release-blocking check.

## What's new in 1.7.0

- **Alert notifications** — monitoring alerts can now notify you by Telegram bot or SMTP email (both off by default, configured in Settings, with a test button). Sending never disturbs the monitoring loop.
- **Web dashboard rebuilt** — inline SVG icons (no more empty boxes on phones), a real topology map with live status colors, chart hover tooltips, a 10 min / 1 h / 6 h window selector, Start/Stop monitoring from the browser, and a reworked mobile layout.
- **WPF appearance** — vector icons everywhere instead of the Segoe icon font, a proper red-hover close button, consistent spacing, and `DataGrid` selection in theme colors.
- **HTML reports** — reports now also export as a single self-contained HTML file.
- **Fixed** — the Monitoring/Tools/Timeline page subscription leak (one page instance leaked per navigation) and dead code in the reporting service.

## What's new in 1.6.0

- **Performance** — async UI marshaling everywhere (no more synchronous `Dispatcher.Invoke` on the monitoring loop), batched tool output, one batched UI update per topology probe cycle, and monitoring samples persisted in batches (one SQLite transaction per 10 samples, 5 s at the latest, flushed on stop).
- **Charts** — renders are coalesced to at most 10 per second, and empty charts now say so instead of showing a blank plot.
- **UI polish** — clearer dashboard stat cards, tooltips on chart/topology buttons, and explicit list/grid virtualization in the shared styles.

## What's new in 1.5.2

- **CI fixed** — the `Set up .NET` step failed on every run because NuGet caching pointed at `**/packages.lock.json`, which doesn't exist in the repo. Caching is disabled until lock files are adopted, so Restore/Build/Test run again.
- **Installer fixed** — the NSIS `OutFile` path duplicated the `installer` folder (`installer/installer/...`), so makensis failed with "Can't open output file". The installer is now written to `installer/NetworkDiagnosticSuite-Setup-1.5.2.exe` as expected.

## What's new in 1.5.1

- **Version single source of truth** — the version lives only in `Directory.Build.props`. The
  installer workflow derives it from the pushed tag and **fails on mismatch**; `setup.nsi`
  receives it via `-DAPPVERSION`; the installer file name is versioned consistently
  (`NetworkDiagnosticSuite-Setup-<version>.exe`) and a **SHA-256 checksum** ships with every release.
- **Web dashboard hardened** — per-client bounded channels (no socket I/O on the UI thread or
  under a lock), dead-client removal by key, non-blocking dispatcher access, generic error
  responses and an **access token** for `/api/*` and `/events` (Settings switch, default on; the
  app opens the browser with the token included). The HTTP/SSE core now lives in a UI-free class
  (`DashboardHttpServer`) covered by integration tests.
- **Monitoring loop is fault-tolerant by construction** — persistence and subscriber calls are
  isolated; failures surface through a new `Faulted` event and the loop continues. Probe targets
  (Internet IP, DNS name, HTTP URL) are now configurable in Settings and validated.
- **App shell robustness** — single-instance guard (second instance brings the first to front),
  atomic settings saves (temp file + replace), corrupt/unreadable settings fall back to defaults,
  real WAL journaling for SQLite, async exit path with an overall timeout, and DI now forwards
  interfaces to their single concrete singletons (one shared DnsCache/DnsService everywhere).
- **Privacy and robustness** — GeoIP moved to **HTTPS** (`ipwho.is`), WHOIS query and referral-host
  validation (IDN, no control characters, no private/loopback targets), `CommandLineRunner` now
  distinguishes *timeout* from *empty output*, exports honor the configured report directory with
  boundary-safe relative paths, and a new README section lists **every external endpoint**.
- **CI/CD** — new `ci.yml` (Windows build+test plus Linux non-GUI tests, NuGet cache, TRX upload,
  vulnerable/deprecated package audit that fails on High/Critical), Dependabot (weekly), release
  checksums, pinned action versions, optional (commented) code-signing step and `docs/RELEASING.md`.
- **UI accessibility** — `AutomationProperties.Name` on every interactive control, a visible
  keyboard focus indicator for buttons/inputs/lists/nav items, and all hard-coded XAML colors
  moved into the dark theme dictionary with **WCAG AA**-verified contrast.
- **Cleanup** — stale `installer/windows/setup.nsi` (v1.2.0), leftover `.bat`/PDF-guide scripts and
  the dead `Colors.Light.xaml`/duplicate LTTB implementation are gone; `Microsoft.Extensions.Hosting`
  was replaced by the two packages actually used. Build: 0 errors; tests: 147 passing.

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
| **Tools** | 17 real diagnostic tools in one hub (see the list above) |
| **Analytics** | Evidence-based rule engine (facts vs inferred causes, confidence %), configurable 0–100 quality score |
| **Event Timeline** | All network events with search, severity/category filters, JSON export |
| **History** | SQLite-backed session history: search, details, JSON export/import, DB backup |
| **Reports** | Executive / Technical / Monitoring / Comparison reports in **JSON, TXT, XLSX** |
| **Settings** | Dark-only UI, probe targets, probe defaults, alert thresholds, tray behaviour, web dashboard (port/token/on-off), update checks, data retention |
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
**GitHub Actions** (`.github/workflows/installer.yml`): pushing a tag like `v1.5.1` builds the
app, tests it, compiles the NSIS installer and attaches `NetworkDiagnosticSuite-Setup-1.5.1.exe`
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
│   ├── NetworkDiagnostic.Core/            Abstractions, options, scoring, statistics, validation, subnet math, version tags
│   ├── NetworkDiagnostic.Network/         Ping, DNS (+cache), traceroute, TCP, HTTP/TLS, LAN, bandwidth, MTU, inventory, WHOIS, GeoIP, MAC vendor, WiFi survey
│   ├── NetworkDiagnostic.Diagnostics/     Orchestrator with live stage progress events
│   ├── NetworkDiagnostic.Analytics/       Rule engine, stability
│   ├── NetworkDiagnostic.Monitoring/      Monitor loop (single-flight, pause/resume) + alert rules
│   ├── NetworkDiagnostic.Infrastructure/  SQLite (migrations, repositories), JSON settings, file logging
│   ├── NetworkDiagnostic.Reporting/       Report engine — JSON / TXT / XLSX writers (ClosedXML)
│   ├── NetworkDiagnostic.Visualization/   Unified chart control (Line/Area/Bar) + traceroute route map (ScottPlot.WPF)
│   └── NetworkDiagnostic.GUI/             WPF application: themes, shell, 11 pages, MVVM view models, tray, web dashboard, update service
├── tests/
│   ├── UnitTests/                         Scoring, statistics, validation, analytics, alert rules, subnet math, DNS cache, MAC vendor, WiFi parsing
│   ├── IntegrationTests/                  Real SQLite, session lifecycle, all report formats, orchestrator E2E
│   └── PerformanceTests/                  Buffer + bulk persistence sanity gates
├── installer/                             NSIS installer script + Persian installer notes (used by GitHub Actions)
├── .github/workflows/installer.yml        Release CI: build → test → publish → NSIS → SHA-256 → Release
├── .github/workflows/ci.yml              Push/PR CI: Windows build+test, Linux non-GUI tests, package audit
├── .github/dependabot.yml                 Weekly NuGet + GitHub-Actions update PRs
├── docs/                                  ARCHITECTURE, LIMITATIONS, TESTING, RELEASING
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
- The web dashboard is local-only (127.0.0.1), read-only and token-protected by default
- All geolocation traffic is HTTPS (ipwho.is); the plain-HTTP endpoint was removed in v1.5.1
- A failed ICMP probe is treated as inconclusive, never as proof that a host is offline

See `docs/LIMITATIONS.md` for honest, module-by-module limitations.

---

Developed by **Amir Reza Jafari** — <https://github.com/ceaiz/NetworkDiagnosticSuiteProfessional>
