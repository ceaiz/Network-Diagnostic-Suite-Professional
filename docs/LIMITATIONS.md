# Known limitations

Honest, verifiable limitations — the application never claims more than it measures.

## Platform

- The GUI runs on **Windows 10/11 only** (WPF). Non-Windows machines can build and run the test
  suite, and all non-GUI projects (`net10.0`) are cross-platform.
- Wi-Fi details come from `netsh wlan show interfaces` / `netsh wlan show networks mode=bssid`;
  localized Windows output or missing fields are reported as "Not Available".
- **Cold startup (2.3.0):** the window is shown after only the synchronous minimum
  (theme/language); database initialization + migrations run on a background task and the
  remaining services start deferred after first paint, with per-machine milestone timings
  recorded on the Diagnostics Log page. The in-bundle compression flag that cost a
  decompression pass on every cold launch was **removed for 2.5.0** (the 2.5.0 setup is
  102,177,715 bytes — about 30 MB *smaller* than 2.4.0's, because NSIS compresses the
  uncompressed payload better). Since 2.6.0 each launch also records one explicit
  "main window ready in N ms from process start" line in the Diagnostics Log, and the
  Windows CI GUI-performance suite measures startup-critical initialization in-process;
  that is an initialization proxy, **not** a cold-start measurement, and no cross-machine
  cold-start number is claimed.

## Diagnostics

- **ICMP failure is not proof of unreachability.** Firewalls commonly drop ICMP; ping/LAN/MTU
  results state this explicitly.
- **Traceroute gaps are common.** Routers that drop ICMP time-exceeded appear as timeout hops;
  the analytics engine phrases route findings cautiously (confidence ≤ 50-70%).
- **Path-MTU estimation** is ICMP-DF based and inconclusive when ICMP is filtered; it is not a
  substitute for packet capture or router PMTUD telemetry.
- **IPv6 traceroute** works where the local stack and path support ICMPv6 TTL expiry; some IPv6
  paths return no expiry messages at all.
- **DNS benchmark** compares the resolvers configured in Settings (defaults since 2.1.0:
  System, Cloudflare, Google, Quad9, Shecan and Electro), merged with the named catalog
  (`KnownDnsResolvers`: Cloudflare, Google, Quad9, Shecan, Electro, Radar) on diagnostics
  runs. Cached results are not isolated (no per-query cache flush), so "System" is
  often faster on repeat runs.
- **Apply System DNS** (2.1.0) shells out to `netsh` on Windows and therefore needs the
  app to run elevated; unelevated, Windows refuses and the tool reports exactly that.
  It changes only the first up adapter that has a default gateway, and "restore" hands
  DNS back to DHCP — a machine whose DNS was set statically by an admin before using
  the tool returns to DHCP, not to those earlier static values. On non-Windows
  platforms the tool reports "not supported" (the benchmark itself is cross-platform).
- **Bufferbloat test** (2.1.0) reuses the speed-test endpoints (Cloudflare by default):
  its grade describes latency behaviour towards that endpoint under load the test
  itself generates, not a property of the line in isolation.
- **Bandwidth test** uses `speed.cloudflare.com`; enterprise networks may block it. Transfer size
  is capped (1-100 MB per direction) and disclosed before running.
- **Port scan** is TCP-connect based: firewalls that drop instead of reject produce `Timeout`
  rather than a definitive `Closed`.
- **LAN discovery** identifies device vendors from a compact **offline** OUI table (common
  manufacturers only). The diagnostics inventory scan covers at most the local /24 by design;
  the 2.0 discovery scanner accepts subnets up to a /22 (1022 hosts) and no larger.

## Tools

- **WHOIS** follows the IANA referral one level and parses the common field names; some TLD
  registries use nonstandard responses, in which case the raw text is shown instead.
- **GeoIP** uses the free `https://ipwho.is` endpoint (HTTPS, no API key, no key required); it is
  unavailable offline and is not a geolocation authority. Since v1.5.1 all geolocation traffic is
  encrypted; the old plain-HTTP ip-api.com endpoint was removed.
- **MAC vendor lookup** is an offline table of common manufacturers — unknown OUIs are reported
  as unknown, never guessed.
- **Speed test** requires the Cloudflare endpoint to be reachable; some ISPs throttle it.
- **Wake-on-LAN** (1.9.0) only sends the magic packet: the target must support WoL and have it
  enabled in firmware/OS, and broadcast packets normally do not cross routers.
- **NTP clock check** (1.9.0) is a single SNTP exchange; UDP/123 is blocked on some networks,
  and the reported offset includes the path asymmetry of that one exchange.
- **NAT / CGNAT check** (1.9.0) is a heuristic over the first traceroute hops: hops that do not
  answer are skipped, so a path with early timeouts can be classified Unknown or understated.

## Monitoring

- A paused monitor loop does not collect; availability windows during pause are simply absent.
- Latency/loss/jitter alerts fire on threshold **crossing** by default; a sustained breach raises
  one alert (check the timeline for the outage window). Setting `AlertRepeatMinutes` (1.9.0) adds
  "still ongoing" reminders on that interval, and maintenance windows suppress alerts entirely
  while samples keep recording.
- Monitoring profiles are edited in the Settings page (1.9.0; the definitions still live in
  `settings.json`). A profile may set its own gateway target (1.9.0); a profile without one
  leaves the Monitoring page's gateway field in charge.
- The monitor's **HTTP sample is a lightweight HEAD request's response time** (labelled
  "HTTP response (HEAD)"; a ranged GET is the fallback when a server rejects HEAD) — it is
  deliberately *not* a page-load time. Before 2.3.0 it downloaded the page body (up to
  10 MB) and reported that as the response time.
- The **gateway target is expected to be the LAN gateway.** Since 2.3.0 the app warns
  (Monitoring page + Settings profile save) when the configured gateway equals the internet
  target, is a public hostname/address, or shows an implausible LAN latency — in those
  cases the Gateway and Internet series measure nearly the same path and LAN-specific
  latency/jitter warnings can mislead. It is a warning only; monitoring still runs.
- Scheduled diagnostics (1.8.0) run while the app is running (including minimized to the tray),
  and a missed interval catches up with one run. With **Windows Task Scheduler** mode (1.9.0)
  they also run while the app is closed: the registered task launches the app headlessly
  (`--scheduled-run`) for one run. The task is per-user and runs only while that user is
  logged on (default schtasks behaviour).

## Reports and charts

- Report formats are **JSON, TXT, XLSX, HTML and PDF** (CSV and PDF were removed in 1.4.0 by
  design; HTML returned in 1.7.0 as a single self-contained file with inline CSS, and PDF
  returned in 2.0.0 via PDFsharp). PDF text uses the first metric-compatible system sans font
  found (Liberation Sans / DejaVu Sans / Noto Sans / Arial); on a machine with none of these,
  PDF export reports an error instead of producing a broken file.
- Interactive chart export (PNG/SVG) uses ScottPlot's exporters. SVG export depends on the chart
  contents and may be unsupported for some plots; the button surfaces the error instead of failing
  silently.
- The Comparison report compares aggregate statistics of any two sessions selected on the
  Reports page (1.9.0; before, it always used the two most recent).

## Web dashboard

- Binds to `127.0.0.1` only by default. Since 2.1.0 an opt-in setting
  (`DashboardAllowLan`) also binds the wildcard prefix so LAN devices can open it —
  on Windows that can require a URL ACL reservation or a firewall allowance, and the
  app surfaces the listener error with that guidance when binding is refused. The
  token check is unchanged by LAN mode. The read-only **share token** (2.1.0) is
  generated per app run (like the owner token), so share links stop working when
  the app restarts; it authorizes reads only — control endpoints answer 403.
  The **PWA** support (2.1.0) is a manifest, a shell-caching service worker and a
  192×192 icon; browsers additionally gate the install prompt on their own rules
  (e.g. HTTPS or localhost origins — a plain-HTTP LAN address may not offer
  "Install" in every browser, though the page itself works the same).
- **HTTPS (2.2.0)** is opt-in (`DashboardUseHttps`): the app generates a self-signed
  certificate (persisted as a password-less PFX in the app data directory — treat
  that folder as sensitive) and binds `https://` prefixes. http.sys requires a
  one-time elevated binding (`netsh http add sslcert …` — the app shows the exact
  commands when the bind fails, and also possibly a URL ACL for the wildcard
  prefix). The certificate is **self-signed**: every browser/device shows a trust
  warning until the user explicitly trusts it, and PWA install prompts on LAN
  devices generally require that trust step. There is no ACME/public-CA support.
  (2.2.0 also fixed the 2.1.0 defect in which a malformed `<script>` tag in the
  served page silently killed every dashboard button; the service worker cache
  was bumped with stale-cache cleanup so an old cached shell cannot return.)
  Since 1.7.0 it can **start/stop monitoring** through the
  token-authenticated `POST /api/monitoring/start` and `POST /api/monitoring/stop` endpoints;
  since 1.9.0 it can also run quick ping/DNS/HTTP probes through `POST /api/tools/run`
  (same token check). Full diagnostic runs and the other tools remain Windows-app only.
- `/api/*` and `/events` require an access token by default (Settings → Web dashboard). The app
  opens the browser with the token included; disabling the switch exposes the dashboard to any
  local process/user on this machine — only disable it knowingly.
- On Windows, `HttpListener` binds to `localhost` without admin rights; if another process
  occupies the configured port, the dashboard reports the failure instead of crashing.
- The Persian (`fa`) dashboard language (1.8.0) translates the page's UI strings; since 1.9.0
  the server-produced values are translated too — monitoring state names, device kinds, event
  severities/categories and the known alert message templates (numbers preserved). Any other
  free-text message and any string without a translation falls back to English.

## Settings and credentials

- Since 1.8.0, notification credentials were stored
  DPAPI-protected (CurrentUser scope) in `settings.json`, never in plain text; since 2.6.0
  the Telegram token and SMTP password no longer exist (the features were removed), and the
  remaining protected values are the webhook URL and SNMP credentials. Since 2.0.0 the
  webhook URL and SNMP community strings get the same protection, and since 2.1.0 the
  SNMP v3 auth/privacy passwords do too. DPAPI ties the
  protected values to the Windows user account: copying `settings.json` to another machine or
  another user makes those credentials unreadable, and the app treats them as empty
  (re-enter them in Settings). All other settings are unaffected. Since 2.2.0 such an
  unprotect failure is no longer silent: it is recorded (`SecretProtection.LastError`
  and, via the settings service, the Diagnostics Log page), and Settings shows the
  outcome of the last notification attempt, so a credential that silently became
  empty is discoverable instead of masquerading as "alerts just don't fire".

## Version 2.0 features

- **Multi-target monitoring** probes with ICMP ping, a single HTTP request, or (since
  2.1.0) a TCP connect per target; it is an availability/latency watch, not a per-target
  deep diagnostic. A target behind an ICMP-filtering firewall shows Down even when its
  services are up — prefer an HTTP or TCP target there. The **smart outage alert**
  (2.1.0) is a heuristic over one probe round (≥3 targets, ≥60% down): it labels the
  event "likely ISP/uplink", it does not prove where the fault is.
- **SNMP** is read-only: **v2c**, plus **v3 (USM)** since 2.1.0 with MD5/SHA-1/SHA-256
  authentication and DES/AES-128 privacy. MD5, SHA-1 and DES are cryptographically
  weak and exist only for agents that require them. Since 2.4.0 interface counters
  come from the **64-bit `ifXTable`** (`ifHCInOctets`/`ifHCOutOctets`) whenever the
  agent serves it, with a silent per-interface fallback to the 32-bit `ifTable`
  values when it does not (a warning appears only when *both* walks fail); rate
  calculations use wrap-safe counter math that reports a gap instead of a spike
  when a counter reset masquerades as a wrap. **v3 live verification (2.4.0
  status): verified against a software agent simulator** — `SnmpV3LiveAgentTests`
  hosts a hand-rolled agent on SharpSnmpLib's messaging/security types (the
  library's agent framework is a separate package the repo does not reference),
  configured with a SHA-256 + AES-128 user and serving ifXTable counters above
  2^32, and polls it through the production v3 path (plus a wrong-password
  negative case). The test runs ungated wherever loopback UDP works (Windows and
  Linux CI, dev machines); in the Linux packaging sandbox UDP is blocked entirely
  (even loopback `sendto` returns EPERM), so the exchange cannot complete there —
  its message handling was validated at byte level instead. It has **not** been
  verified against physical SNMP hardware (the maintainer has none). The older
  env-gated test (`NDSP_SNMP_TEST_AGENT`) still exists for polling an externally
  provisioned agent through the same production path.
- **Removed in 2.6.0: Telegram, email alerts, plugins.** The Telegram bot and its
  /status /targets /report commands, the SMTP email alert channel, and the plugin
  system (manifests + runner) no longer exist. The remaining alert channels are
  in-app alerts, generic webhooks, and Windows desktop notifications with optional
  sound. Settings files written by older versions still load: the removed sections
  are ignored on load and never written back. The scheduled weekly report is now a
  **local PDF only** — it is saved to a folder you choose and is never sent.
- **Notification delivery** (2.2.0): every send attempt — real alert or test,
  including attempts blocked by a gate — is recorded with its outcome, and Settings
  shows the last attempt plus, after a test, whether a *real* alert would be sent
  or exactly which gate blocks it. Alerts themselves still fire only on threshold
  transitions (plus any configured repeats): a monitoring run in which no alert
  event is raised sends nothing, by design.
- **New-device watching** (2.2.0) is only as complete as LAN discovery itself: it
  sees the local subnet (up to the discovery limits above), identifies devices by
  MAC, and a device that spoofs/rotates its MAC (e.g. phone MAC randomization)
  can look "new" repeatedly. The first poll after enabling establishes the
  baseline silently. Departed devices are reported once and pruned from the
  baseline, so a device that returns later is reported as new again.
- **Topology snapshots** (2.2.0) store the graph model (not a picture); the diff
  matches devices by MAC, then IP, and ignores layout positions. A snapshot taken
  before a discovery-coverage change (different subnet/settings) can legitimately
  show many "changes" that are really coverage differences.
- **Speed-test baseline alerts** (2.2.0) compare against the median of the user's
  own previous scheduled runs (needs at least 2); a third-party endpoint change,
  throttling, or a plan change moves the baseline over time. It is a quality
  signal, not proof of ISP fault.
- **DNS over HTTPS/TLS + leak check** (2.2.0): DoH/DoT exist only for the catalog
  providers with published endpoints (Cloudflare, Google, Quad9); Shecan, Electro
  and Radar publish none and are never given invented endpoints. The **leak check**
  compares the answers of the configured adapter DNS servers with the OS
  system-resolver path for one probe name: it can flag that *something else*
  answers system queries, but it cannot observe the egress resolver used by
  upstream forwarders (router/ISP), so "Consistent" means "no local evidence of
  a leak", not a guarantee — a true egress verdict would need an authoritative
  log server the app does not operate.
- **Windows Service host** (`NetworkDiagnostic.Service`): runs the monitoring
  engine, multi-target monitor, notifications, device watcher,
  scheduled speed tests and the dashboard headlessly. Since 2.3.0 it serves the
  **full dashboard SPA** (the assets moved to Core, shared with the GUI host),
  backed by real providers — live snapshot, topology through the same
  `ITopologyService` the GUI uses — reading the **real session
  store** (this host opens the same `data.db` as the GUI; the live engine summary
  is only its fallback). It also **ships in the installer**: the GUI publish
  carries a `Service\` folder (a loose multi-file publish of the service project,
  produced by a publish target in the GUI project) and NSIS installs it next to
  the app with `install-service.ps1` / `uninstall-service.ps1` and
  `README-SERVICE.txt`. Since 2.4.0 the Service host is an **optional installer
  component** (components page, selected by default): deselecting it skips its
  installed footprint (measured 99,444,845 bytes / 271 files in the publish
  output) — the setup download itself is unchanged, because NSIS always ships
  every component inside the one setup exe. The installer runs per-user and therefore **cannot
  register the service** — registration still requires running the bundled
  `install-service.ps1` from an elevated PowerShell, which the installer's finish
  page states; the uninstaller only best-effort stops/deletes a registered
  service of that name (since 2.5.0 it waits, bounded at ~20 s, for the
  service to actually stop before deleting its files), so deregister with
  the script first. One cosmetic installer wart: the finish page's "show the
  Windows Service setup instructions" checkbox (unchecked by default) points
  at `Service\README-SERVICE.txt`, which exists only when the optional
  Service component was installed; with the component deselected, ticking
  that box would try to open a missing file. DPAPI CurrentUser
  secrets (bot token, passwords) are unreadable under a different service account
  (e.g. LocalSystem): run the service under the same user account as the GUI for
  settings parity, and note session-0 has no UI/tray/widget.
- **Packet capture** needs the **Npcap** driver on Windows for the SharpPcap backend; without
  it, the fallback is a raw-socket capture that records **IP packets only** (no Ethernet
  headers, `LINKTYPE_RAW`) and requires running the app elevated. Captures are bounded
  (≤ 300 s, ≤ 100000 packets) and never start automatically.
- **Live Traffic Inspector** (2.4.0) rides on the same capture backends, so the same
  Npcap/elevation constraints apply. **Process attribution is best-effort**: packets are
  correlated with the Windows TCP/UDP connection tables polled every ~2 s, so a
  connection that opens and closes between polls is shown unattributed, and a quickly
  reused local port can briefly misattribute. **GeoIP enrichment is local**: country
  and organization come from the free **DB-IP lite** databases (CC BY 4.0, © DB-IP,
  credited on the page), read on-device — no lookup of the user's traffic ever leaves
  the machine. The databases are downloaded **once** from db-ip.com into the app-data
  folder (a static file fetch of ~18 MB that carries no user data) and refreshed when
  older than 35 days; until the first download succeeds (e.g. an offline first run),
  country/organization are simply absent. Reverse DNS uses the system resolver, is
  cached, and times out silently per destination. The packet list is a **capped
  window** (10,000-packet ring buffer, oldest dropped and the drop counted) refreshed
  at 2 Hz, with chart data sampled at 1 Hz — under extreme load the display is the
  recent window, not a complete record; use a .pcap capture for completeness.
  Pipeline throughput was measured in the packaging sandbox (≈47,800 packets/s
  through decode + attribution + aggregation; chart-data snapshots under 0.3 ms).
  **WPF rendering on Windows is measured since 2.5.0** — not in the sandbox (no
  WPF runtime exists there), but on the Windows CI runner by the
  GuiPerformanceTests project: a synthetic 20,000-packet flood through the real
  buffer + aggregator, simulated display ticks (snapshot → filter → rows →
  aggregator reads), and repeated renders of the four Inspector charts inside a
  real window, with the measured averages/p95 written to the CI test results
  (TRX). Those are CI-runner numbers on shared hardware — a floor, not a
  guarantee for any specific PC — and no frame-rate number is claimed beyond
  what that run records. **Decoder note (fixed in 2.5.0):** before 2.5.0, raw-IP
  frames from the fallback path (and from SharpPcap devices reporting the
  legacy DLT_RAW link type) were parsed as Ethernet frames, so the list showed
  IP-header bytes as addresses and every protocol as "Other"; the frame type
  is now tracked per capture source and recognised defensively in the decoder.
- **Plugins were removed in 2.6.0.** The manifest system described in earlier versions
  (a convenience, never a sandbox: manifests ran arbitrary code as the current user) no
  longer exists; old `Plugins` settings are ignored on load.
- **Speed test** measures against third-party endpoints (Cloudflare by default); results say
  as much about the endpoint and path as about the access link, and ISPs may throttle them.
- **Traceroute map** is a schematic plot (equirectangular projection, no map tiles): positions
  are only as good as the GeoIP provider's data, private hops are never located, and routes
  crossing the antimeridian are framed the long way around.
- **Auto-update** only ever offers installers published on this repository's GitHub Releases
  with the exact `NetworkDiagnosticSuite-Setup-<version>.exe` + `.sha256` asset pair, and only
  after the user explicitly downloads and then explicitly launches; a checksum mismatch
  deletes the download. The installer itself is not code-signed (see the signing note in
  `docs/RELEASING.md`), so Windows SmartScreen may still warn.
- **GUI localization** (`GuiLanguage`, 2.0.0) covers the window chrome, navigation, Dashboard
  and Settings; since 2.1.0 the deep pages' XAML-declared strings are in the dictionaries
  too, so Persian mode covers the pages' labels, headers and buttons. Since 2.2.0
  the floating mini widget and the main view models' status/toast text use the
  dictionaries, and since 2.3.0 (**834 keys per dictionary**, parity- and
  placeholder-verified; **877 since 2.4.0**, +43 for the Traffic Inspector; **898 since 2.5.0**, +21 for the Traffic error/filter/export strings; **963 since 2.6.0**, net of the removed features' keys and the new Inspector/smart-brain strings; **958 since 2.7.0**, net of the Topology/Analysis removals and the health-bar/palette/profiles/System Status strings) so do the Tools view model's tool-output surface (the
  template-built lines of its ~168 `Append(...)` sites) and tool catalogue, the
  Dashboard/History/Reports/Timeline/About runtime strings,
  Diagnostics stage/result text, and the gateway-target warnings.
  What still remains English, precisely: **protocol identifiers that code matches
  literally** — the 11 Diagnostics stage names, the 5 report-type and 12 section
  names in the Reports pickers, the Timeline severity/category filter values, and
  the Monitoring `State`/`MultiTargetState` enum-name strings; **data passed
  through localized templates** — DNS answers, WHOIS raw text,
  certificate subjects, Core-produced findings/evidence (incl. the topology
  snapshot-diff lines and the NAT summary), and a few Core error strings rethrown
  as-is (subnet parsing, bandwidth result errors); **a small out-of-round
  remainder** — Settings dialog titles/filters and a few toasts (~33 literals,
  ~15 of them persisted-setting identifiers), 3 Main-window status strings, 4
  Diagnostics-Log summary fragments, and the update service's result messages;
  and **persisted text by design** — event/notification messages, session names,
  and generated report content stay English. One behavioural caveat: dashboard
  card titles are localized, so a `DashboardWidgetOrder` saved in one language
  does not match titles in the other and the canonical order applies until
  re-saved. The web dashboard language remains a separate setting
  (`DashboardLanguage`).

## Version 2.6 features

- **Deep packet analysis (Traffic Inspector).** The buffer retains each packet's raw
  frame capped at **16 KiB** (the true wire length is still shown; oversized frames are
  truncated for analysis, and packets captured before this retention existed — or loaded
  without raw bytes — show the flat details only, with no dissection tree). TLS parsing
  succeeds only at a TLS record boundary (typically the connection's first flight), the
  same limitation the SNI hint always had. Follow-stream reconstruction resolves
  retransmissions first-captured-wins and **zero-pads gaps** (rendered as `\x00`), so a
  stream with missing segments is visibly incomplete rather than silently joined.
  pcapng *Simple Packet Blocks* carry no timestamp in the format; re-opened ones are
  stamped at the Unix epoch. Process attribution remains best-effort (see the Inspector
  notes above).
- **Baselines and anomaly detection.** A metric needs **≥ 30 samples inside the window
  (default 7 days)** before anything is inferred from it; below that the detector is
  silent for that metric — a fresh install makes no anomaly claims. Thresholds are
  mean + k·σ from the learned spread with ratio/floor guards (latency must also exceed
  1.5× the mean; DNS has a 200 ms floor; throughput collapse is the mirror rule), and
  every kind except a critical loss burst requires the deviation to **persist over
  several probe rounds**, so a single spike never raises an anomaly. The p95 stored in
  a baseline learned from database aggregates is a normal approximation
  (mean + 1.645σ), not an exact percentile. Throughput-collapse detection is complete
  but has no live feed in the monitoring loops yet — it activates wherever a caller
  feeds download samples (e.g. a future speed-test hook). Multi-target anomaly feeding
  covers Ping-kind targets only, because HTTP total time and TCP connect time are not
  comparable to per-host ping baselines.
- **Root-cause hints** are a documented decision table over the signals the app already
  collects, rendered with a confidence value — a hint, not a diagnosis: when the
  evidence is thin or contradictory the result is "Unknown" rather than a guess.
- **History Q&A is template-based.** It understands the documented question templates
  in Persian and English (outage times, outage count, longest outage, worst latency
  over today/yesterday/this week) and answers from recorded data only; any other
  phrasing returns "not understood" with examples — it never guesses, and nothing is
  sent anywhere. Outage intervals are derived from up/down transitions in the recorded
  monitor samples, so an outage that happened while the app was not running is not in
  the data and cannot be reported.
- **Desktop notifications** use the tray icon's balloon (no OS toast registration), and
  the alert sound is a system sound; both fire only for Warning/Critical alerts and can
  be toggled in Settings. In the Windows Service host (session 0) there is no desktop:
  anomaly alerts there go to the event record and the webhook channel only.
- **WPF runtime behaviour of the 2.6 UI** (dissection tree, conversations grid, stream
  panes, gauge/step-line rendering, global-search interaction, Q&A card, tray balloon,
  dialogs) was verified by compilation, asset tests and unit tests of all pure logic in
  the packaging sandbox; the WPF runtime does not exist there, so on-screen behaviour
  is exercised by the Windows CI job and the maintainer's machine, not claimed from here.

## Verification boundary

- This source tree was **compiled and unit/integration/performance-tested on Linux with the
  .NET 10 SDK** (610 tests at v2.3.0 packaging time: 477 unit + 111 integration + 2
  performance + 20 GUI asset tests; the dashboard-HTTP integration tests and the
  GuiAssetTests cannot execute in the Linux packaging sandbox — loopback listeners
  are blocked and the WindowsDesktop runtime is absent — and are exercised by the
  Windows CI job instead; locally the parameterless facts were executed via
  a harness over the built assemblies: unit 280/280 passing, integration 74/100
  passing with the 26 failures being exactly the sandbox-blocked dashboard-HTTP
  facts, GUI asset 12/12 passing, including all 27 new v2.3 tests). The
  installer layout for the new `Service\` folder was verified with the workflow's
  exact publish command in the sandbox (cross-published from Linux); the service
  executable itself can only run on Windows. Startup timings quoted for 2.3.0 come
  from a harness over the platform-agnostic pre-window sequence in this sandbox —
  WPF first-frame and Windows single-file extraction are not measurable here, and
  the app now records real startup milestones per machine on the Diagnostics Log
  page. The WPF runtime behaviors — window
  launch, keyboard focus visuals, tray icon, chart rendering on screen and the floating
  widget — require a Windows machine
  and were verified only by compilation and code review. Build and run on Windows first:
  `dotnet run --project src\NetworkDiagnostic.GUI`.
- **At v2.6.0 packaging time** this tree was compiled with the .NET 10 SDK in the Linux
  packaging sandbox (**0 warnings / 0 errors**, analyzers as errors) and verified locally
  with the standalone xUnit console runner: **674/674 unit tests, 20/20 GUI asset tests,
  2/2 performance tests**, and integration **56 passing + 27 environmental failures**
  (26 dashboard-HTTP cases blocked from binding loopback listeners + 1 SNMP live-agent
  case blocked from loopback UDP — the same environmental set as every prior release;
  they pass on Windows CI). For 2.6.0 the full suite passed on Windows CI — both
  jobs green on PR #30 (runs #120 and #121); the retained `test-results-windows`
  artifact held only the 3-test GuiPerformanceTests TRX, so no exact single CI
  test total is claimed. The 3 GUI performance tests are Windows-only; their
  exact measured lines, from the `gui-performance-results` artifact of Windows
  CI run #121 (PR #30, commit 17967fd), are:

  ```
  STARTUP INIT (in-process initialization, NOT cold start): 992.0 ms
  CHART RENDER (4 Inspector charts, 60-point series, per 1 s tick): avg 16.65 ms, p95 27.25 ms, max 114.68 ms over 30 renders
  INGEST: 20000 packets in 45.9 ms = 436157 pkt/s
  TICK (snapshot+filter+rows+aggregator reads): avg 0.19 ms, p95 0.12 ms, max 3.40 ms over 30 ticks
  ```

  All 2.5-era budgets are met (ingest > 20k pkt/s, tick p95 < 100 ms, render
  p95 < 250 ms). The STARTUP INIT figure is an in-process initialization proxy,
  **not** a cold-start measurement — no cold-start number is claimed (see the
  cold-start note under Platform).
- **At v2.7.0 packaging time** this tree was compiled with the .NET 10 SDK in the Linux
  packaging sandbox (**0 warnings / 0 errors**) and verified locally with the
  standalone xUnit console runner: **756/756 unit tests, 36/36 GUI asset
  tests, 2/2 performance tests**, and integration **59 passing + 27
  environmental failures** (the same loopback set as above). The four
  owner-reported defect fixes (chart clock, Multi-Target input, icons, Live
  Traffic pipeline) are proven in code with deterministic regression tests;
  their on-screen WPF behaviour — like all GUI behaviour — is verified on
  Windows CI and by the owner, and is not claimed from the sandbox. For
  2.7.0 the full suite passed on Windows CI — both jobs green on PR #31
  (run #127), **884 tests with 0 failures** in the Windows Test-step log
  (unit 756, GUI asset 36, performance 2, GUI performance 4, integration 86;
  the retained `test-results-windows` TRX holds only the last project's
  results, the same pre-existing quirk as in 2.6.0; the first PR run, #126,
  failed one sleep-based timing test, which was de-flaked without production
  changes before run #127 passed in full). The GUI performance tests gained
  CAPTURE-TO-DISPLAY median/avg/p95/max lines; measured on run #127 they sit
  far below the 500 ms target (newest-packet consume p95 0.25 ms; full
  2000-packet snapshot window p95 30.77 ms). One watch item is recorded, not
  explained away: the STARTUP INIT in-process proxy measured 3,141.9 ms on
  run #127 (and 3,964.1 ms on run #126) against 992.0 ms for 2.6.0 — an
  observed elevation on the shared CI runner; it remains an initialization
  proxy, not a cold-start measurement (see TESTING.md for the full measured
  lines and the run-to-run variance notes). PDFsharp remains on 6.2.2: PR #29
  (6.5.0) is still open and was never fully green.
