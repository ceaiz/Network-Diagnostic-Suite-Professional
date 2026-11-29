# Known limitations

Honest, verifiable limitations — the application never claims more than it measures.

**2.8.0 zero-out (item 25):** every entry in this file has been re-audited for
2.8.0 and carries a disposition. Entries that were fixed are gone from the
body and listed under "Resolved in 2.8.0" at the end; every entry that
remains is **permanent** — an inherent property of the platform, the
protocol, a third-party service, or a deliberate design decision — and says
why. No entry is left open-ended.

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
  "main window ready in N ms from process start" line in the Diagnostics Log.
  **Disposition of the STARTUP INIT elevation (2.8.0, item 23): not a product
  limitation — a measurement artifact.** The CI suite's STARTUP INIT line is an
  in-process initialization proxy measured inside an already-warm test host on a
  shared runner; its 2.7.0 elevation (3,141.9 ms vs 992.0 ms for 2.6.0) prices host
  warm-up and runner contention, not app code. The true non-UI init path, measured
  by the fresh-process `ColdStartHost` harness in 2.8.0, is 106–146 ms (fresh DB) /
  90–97 ms (warm) in-process on sandbox CPU. What remains genuinely unmeasured
  off Windows — **permanently**, because no WPF runtime exists there — is the WPF
  cold-start segment (window creation, XAML, first render); on Windows it is
  measured per launch by the app's own StartupTimeline and by the CI
  GuiPerformance suite. No cross-machine cold-start number is claimed.

## Diagnostics

- **v2.7.1 hardening verification boundary — disposition (2.8.0): mitigated,
  with a visible-failure guarantee; final settlement is the 2.8.0 RC smoke
  test.** The two v2.7.0 regressions (Live Traffic dead; Tools dead) could
  not be reproduced in the packaging sandbox or from the code as a
  deterministic failure: the full DI composition resolves through the app's
  real registration code path, and the real capture pipeline passes
  end-to-end tests with synthetic frames. The Live Traffic fix removes a
  proven silent-death mechanism (unguarded per-packet processing could fault
  the capture loop task unobserved while the service kept reporting itself
  running) by hardening, with regression tests; the Tools fix removes the
  silence (banner + Diagnostics Log + startup self-check + per-tool CI
  smoke tests) without a single root-cause line having been identified —
  the original trigger remains **unidentified**, and this entry does not
  pretend otherwise. What 2.8.0 guarantees instead: if either section ever
  fails again, it fails **visibly** — an in-section error banner, a
  Diagnostics Log entry, and the System Status health rows + diagnostics
  bundle carry the evidence. Both fixes ship in 2.8.0 marked **fixed by
  hardening — pending owner verification**; the settlement is the RC smoke
  gate (`docs/OWNER-SMOKE-CHECKLIST.md`, items 2–3) run on the installed RC
  build before tagging — the manual check the owner waived for 2.7.1 on
  2026-11-26 is not waived for 2.8.0.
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
- **ETW DNS attribution (2.9.0) — runtime unverified in the build sandbox;
  evidence semantics stated plainly.** The Inspector can correlate a DNS
  packet with an observation from the Microsoft-Windows-DNS-Client ETW
  provider and labels the attribution source (ETW / connection table /
  unknown) in the packet detail. Three honest boundaries. (1) The ETW
  session runs only on Windows and needs elevation; any failure leaves
  the existing connection-table attribution untouched — the feature
  degrades, never breaks. (2) An ETW event's header ProcessId is the
  process that *emitted* the event — for system-resolved queries that is
  the DNS Client service host, not necessarily the requesting app — so
  an ETW match is presented as evidence about the query, never silently
  substituted for the connection table's answer. (3) The provider's
  exact payload field names could not be verified in the build sandbox
  (no Windows ETW session exists there): the collector asks TDH for the
  documented names plus common variants and the parser is unit-tested
  against that contract, but the live payload shape is **unverified**
  until the RC smoke run on a Windows machine observes real events.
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
- **Desktop chart gradient fills are an approximation — permanent for this
  ScottPlot version.** ScottPlot 5.0.47's `FillStyle` has no native gradient,
  so the desktop area-fill gradient is rendered as layered alpha bands (5
  `FillY` bands) that approximate a fade. The web dashboard's canvas charts
  use true linear gradients. This changes only if a future ScottPlot version
  adds native gradient fills and the app upgrades to it.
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
  devices generally require that trust step. There is no ACME/public-CA support —
  **permanent until a public-CA flow is built**; the self-signed design is the
  shipped behaviour. Since 2.8.0 the Settings dashboard section carries an
  in-app, localized guide to performing that trust step.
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
  the Telegram token and SMTP password no longer exist (the features were removed), and
  since **2.8.0 the webhook URL no longer exists either** (the channel was removed) — the
  remaining protected values are the SNMP credentials only. Since 2.0.0 the
  SNMP community strings get the same protection, and since 2.1.0 the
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
  services are up — prefer an HTTP or TCP target there. (Since 2.8.0 per-target
  samples persist in `multi_target_samples` and feed the desktop/web charts;
  before 2.8.0 a FOREIGN KEY fault silently blocked that persistence — see
  "Resolved in 2.8.0".) The **smart outage alert**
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
  verified against physical SNMP hardware (the maintainer has none).
  **Disposition: permanent until real hardware exists** — the simulator +
  byte-level validation is the strongest verification available without a
  device, and no stronger claim is made. The older
  env-gated test (`NDSP_SNMP_TEST_AGENT`) still exists for polling an externally
  provisioned agent through the same production path, so the day hardware
  appears, the live check is one environment variable away.
- **Removed in 2.6.0: Telegram, email alerts, plugins. Removed in 2.8.0: webhooks.**
  The Telegram bot and its /status /targets /report commands, the SMTP email alert
  channel, the plugin system (manifests + runner), and the generic webhook alert
  channel no longer exist. The remaining alert channels are
  in-app alerts and Windows desktop notifications with optional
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
- **Topology snapshots** were removed with the Topology section in 2.7.0; this
  entry is retained only as the removal record. (The historical
  `topology_snapshots` table stays in the schema so existing databases keep
  loading.)
- **Speed-test baseline alerts** (2.2.0) compare against the median of the user's
  own previous scheduled runs (needs at least 2); a third-party endpoint change,
  throttling, or a plan change moves the baseline over time. It is a quality
  signal, not proof of ISP fault.
- **DNS over HTTPS/TLS + leak check** (2.2.0): DoH/DoT exist only for the catalog
  providers with published endpoints (Cloudflare, Google, Quad9); Shecan, Electro
  and Radar publish none and are never given invented endpoints — **permanent**,
  because the missing endpoints are the providers' to publish. The **leak check**
  has two halves. The answer-comparison half compares the answers of the
  configured adapter DNS servers with the OS system-resolver path for one probe
  name: it can flag that *something else* answers system queries. Since **2.8.0**
  the **egress half** closes the old gap: a `myaddr`-style probe reads the
  egress resolver seen for the system path and for each configured server, and
  a mismatch is reported as a leak. Residual boundary — **permanent**: when the
  egress probe itself fails or returns nothing parseable, the verdict is
  "Inconclusive", never "no leak"; and "Consistent" still means "no evidence of
  a leak on either half", not a guarantee about forwarders beyond the egress
  resolver the probe observes.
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
  secrets (SNMP credentials, passwords) are unreadable under a different service account
  (e.g. LocalSystem): run the service under the same user account as the GUI for
  settings parity, and note session-0 has no UI/tray/widget.
  **Dashboard providers (2.8.0 disposition):** the Service host wires **no**
  traffic or multi-target-history provider — it has no capture pipeline or
  Traffic Inspector view-model — so in the Service host the dashboard's
  `GET /api/traffic` and `GET /api/multi-targets` endpoints answer **503**
  and the SPA's Live Traffic section and multi-target history stay empty.
  This is declared, not silent (the endpoints state it), and is **permanent
  for the 2.8.0 scope**: Live Traffic parity is a GUI-host feature; wiring a
  headless capture provider into the Service host is future work, not a
  2.8.0 claim.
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
  `docs/RELEASING.md`), so Windows SmartScreen may still warn. **Code signing —
  disposition: PERMANENT until the owner provides a certificate.** The signing
  step exists in the installer workflow, commented and ready; it stays off
  because the repository holds no certificate and none may be committed. The
  moment the owner supplies a real `.pfx` (via the `SIGNING_PFX` /
  `SIGNING_PFX_PASSWORD` secrets), this entry closes with no code change.
- **GUI localization** (`GuiLanguage`, 2.0.0) covers the window chrome, navigation, Dashboard
  and Settings; since 2.1.0 the deep pages' XAML-declared strings are in the dictionaries
  too, so Persian mode covers the pages' labels, headers and buttons. Since 2.2.0
  the floating mini widget and the main view models' status/toast text use the
  dictionaries, and since 2.3.0 (**834 keys per dictionary**, parity- and
  placeholder-verified; **877 since 2.4.0**, +43 for the Traffic Inspector; **898 since 2.5.0**, +21 for the Traffic error/filter/export strings; **963 since 2.6.0**, net of the removed features' keys and the new Inspector/smart-brain strings; **958 since 2.7.0**, net of the Topology/Analysis removals and the health-bar/palette/profiles/System Status strings; **969 since 2.7.1**, +11 for the banner/health/bundle strings; **975 since 2.8.0**, net of the removed webhook keys and the new chart-title + certificate-trust-guide strings; **998 since 2.9.0**, +23 net for the watchdog, Monitoring-layout, smart-summary and deep-packet export strings) so do the Tools view model's tool-output surface (the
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
  anomaly alerts there go to the event record only (the webhook channel they
  formerly also used was removed in 2.8.0).
- **WPF runtime behaviour of the 2.6 UI** (dissection tree, conversations grid, stream
  panes, gauge/step-line rendering, global-search interaction, Q&A card, tray balloon,
  dialogs) was verified by compilation, asset tests and unit tests of all pure logic in
  the packaging sandbox; the WPF runtime does not exist there, so on-screen behaviour
  is exercised by the Windows CI job and the maintainer's machine, not claimed from here.
  **Disposition: permanent sandbox boundary** — the same applies to the 2.7/2.8 UI
  (arc gauges, band/heatmap charts, web-parity views): on-screen settlement is
  the Windows CI run plus the RC smoke gate, never a sandbox claim.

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
- **At v2.9.0 packaging time** this tree was compiled with the .NET 10 SDK in the Linux
  packaging sandbox (**0 warnings / 0 errors**) and verified locally with the
  standalone xUnit console runner: **804/804 unit tests, 44/44 GUI asset
  tests, 2/2 performance tests**, and integration **73 passing + 32
  environmental failures** of 105 (the loopback set: 31 dashboard-HTTP/SNMP
  cases + the new `WebDashboardTrafficEndToEndTests`, which is the
  end-to-end pin for the web Live Traffic fix and runs on Windows CI).
  Windows-only GUI performance coverage grew by the chart-state round-trip
  and the 13-chart multi-section budget tests. The five Part 0 defect
  fixes split honestly: three are root-caused in code (web feed trigger,
  chart-state loss on navigation, hidden-section UI work) and the
  live-data pair is **fixed by hardening — pending owner verification**
  (the on-machine trigger was never reproduced in the sandbox; the
  watchdog + guarded consume path + soak test are the fix, and the 2.9.0
  RC smoke gate is the settlement, exactly like 2.7.1/2.8.0). The ETW
  collector's runtime behaviour carries the same sandbox boundary (see
  the ETW entry under Diagnostics).
- **At v2.8.0 packaging time** this tree was compiled with the .NET 10 SDK in the Linux
  packaging sandbox (**0 warnings / 0 errors**) and verified locally with the
  standalone xUnit console runner: **779/779 unit tests, 42/42 GUI asset
  tests, 2/2 performance tests**, and integration **67 passing + 31
  environmental failures** of 98 (the loopback set: 30 dashboard-HTTP cases
  incl. the 4 new chart-endpoint cases + 1 SNMP live-agent case).
  **Sandbox-environment test failures are not a product limitation** — the
  sandbox blocks loopback listeners outright; the same cases run on Windows
  CI, where run #133 (PR #32) passed the full 2.8.0 suite — **950 tests,
  0 failures**, incl. GuiPerformanceTests 29/29
  (`StyledCharts_RenderWithinBudget` p95 57.78 ms against the 250 ms
  budget, `GaugeAxisTests`, `ChartOverhaulTests`, composition/smoke/e2e).
  On-screen behaviour is settled by the RC smoke gate before tagging.
  **PR #29 (PDFsharp 6.5.0) — disposition: external, pending owner decision.**
  It remains open and was never fully green, so 2.8.0 builds against
  PDFsharp 6.2.2. The live-verification sequence, when the owner decides:
  (1) the PR's CI must go fully green on its own branch; (2) merge; (3) on
  the merged build, generate every PDF report type from real data and open
  each file; only then is the bump considered verified. Until that sequence
  runs, PDFsharp stays on 6.2.2 by decision, not by oversight.

## Resolved in 2.8.0 (no longer limitations)

- **STARTUP INIT elevation** — investigated (item 23): a measurement artifact
  of the in-process CI proxy, not a product limitation. See the cold-start
  entry under Platform for the ColdStartHost numbers; the WPF cold-start
  segment stays CI-measured, as stated there.
- **Sleep-based test flake risk** — the one 2.7.0 CI failure was de-flaked
  before run #127; in 2.8.0 (item 22) the remaining sleep-based
  `MonitoringEngineTests` waits were converted to poll-based
  `WaitUntilAsync`. No sleep-based timing assertion remains in that suite.
- **Multi-Target FOREIGN KEY fault + empty charts** — sessionless events
  recorded `session_id = 0` and FK-failed; fixed by recording NULL, and
  per-target samples now persist (`multi_target_samples`, schema v5) and
  feed the desktop overlay chart, grid sparklines and web history.
- **Gauge/date-axis chart error** — a reused plot's DateTime axis made the
  gauge/bar renderers throw; fixed by restoring a numeric bottom axis, and
  chart failures now route to the Diagnostics Log + inline text instead of
  the Unexpected-error popup.
- **Webhook credential surface** — the webhook channel (and its DPAPI URL)
  was removed entirely in 2.8.0; the credential-protection entry above now
  covers SNMP credentials only.
- **DNS leak check egress gap** — the 2.2.0 entry's "cannot observe the
  egress resolver" gap is closed by the 2.8.0 egress probe; the residual
  inconclusive-on-probe-failure boundary is stated in the entry above.
- **Service-host dashboard parity gap (traffic/targets)** — not fixed, but
  no longer implicit: declared in the Service-host entry above as permanent
  for the 2.8.0 scope, with the endpoints answering an explicit 503.

## Version 2.9.1 — verification boundary (read before trusting the hotfix)

- **The Live Traffic stall's on-hardware trigger is still unproven.**
  2.9.1 eliminates the proven structural defect (the 2.9.0 watchdog
  restart reused every piece of pipeline state and the same device
  object, and its stop could hang forever on a wedged loop) and adds
  full stage instrumentation, but the exact trigger on the owner's
  machine — a hang inside the per-packet path or a wedged native
  capture handle are the remaining candidates — could not be
  reproduced in the build sandbox (no Windows, no Npcap, no real
  adapter there). Item 1 is therefore **instrumentation + true-restart,
  pending owner verification**: the 2.9.1 smoke checklist is the
  settling test, and if the stall recurs the stage-counter line in the
  Diagnostics Log (and the auto-saved give-up bundle in Exports) names
  the dead stage.
- **The desktop layout fixes are verified by CI tests, not by a local
  render.** WPF cannot run in the build sandbox; `LayoutVerificationTests`
  execute on Windows CI. The web dashboard fixes (data-anchored window,
  gauge geometry) WERE exercised locally against the real served page
  under a Node harness, and their permanent tests are the C# geometry
  mirror + the CI end-to-end series test.
- **The dashboard chart-series end-to-end test is CI-only** (loopback
  HTTP is blocked in the sandbox, like the other dashboard-HTTP tests).

## Version 2.9.2 — verification boundary (read before trusting the hotfix)

- **Bug 1's on-hardware confirmation is still the owner's smoke
  test.** The 2.9.1 verification boundary above is superseded on one
  point: the owner's 2.9.1 diagnostics bundle reframed the "stall" —
  the capture loop was alive and iterating with zero frames ever
  received, i.e. the selected adapter was silent (the owner runs
  behind a Windscribe/Wintun VPN), not a wedged pipeline. 2.9.2's
  ranked selection, active probing and NoTrafficOnAdapter state are
  proven by unit tests and by that bundle evidence, but no sandbox
  has a Windows + Npcap + VPN combination, so whether packets flow
  on the owner's machine within ~5 s of Start is **pending owner
  verification** (2.9.2 smoke checklist, item 1). If no adapter
  delivers, the app now says so in those words instead of burning
  watchdog restarts.
- **Bug 3's exact on-machine branch was not reproduced.** The
  shipped draw path was re-run headlessly against the owner's exact
  snapshot shape and draws correctly; the failure therefore lives in
  a branch the clean harness lacks (a render exception the old code
  swallowed, a zero-size first draw that was never repainted, or a
  stale cached page — the page was served with no Cache-Control).
  2.9.2 closes all three branches and makes any future chart failure
  visible in the page itself (chart-error bar + console), so a
  recurrence is diagnosable from a screenshot instead of silent.

## Resolved in 2.9.1 (no longer limitations)

- **Watchdog restarts that could not recover a stalled pipeline** —
  the restart reused the same buffer/aggregator/guard/attribution and
  the same (just-closed) device object, and stop awaited the capture
  loop without a timeout. The restart is now a true session rebuild
  (fresh instances, refreshed device list, bounded stop), the watchdog
  is fed a lifetime counter that cannot freeze at a dead session's
  total or reset on a rebuild, and give-up auto-saves a diagnostics
  bundle to Exports.
- **Web dashboard charts empty under viewer clock skew** — the SPA
  windowed series against the viewing device's wall clock while
  samples are stamped on the monitoring host; the window is now
  anchored to the newest sample, and the window note states the
  selected window / true in-window count / sample age truthfully.
- **Web gauge arc outside its frame** — the radius was bounded by the
  canvas's full height; it is now bounded by the arc's actual stroked
  bounding box (half-width, space above centre, endpoint drop).
- **Monitoring page layout collisions/clipping** — header controls
  and the chart toolbar wrap instead of colliding/clipping; the chart
  grid scrolls so the gauge row is reachable; the System Status label
  column is wider and its labels wrap.

## Resolved in 2.9.0 (no longer limitations)

- **Web dashboard Live Traffic dead on the owner's machine** — the
  broadcast trigger fired only on Monitoring changes while the traffic
  payload rides the same snapshot; fixed (Inspector activity also
  broadcasts, the SPA polls `/api/traffic` while its section is open,
  liveness is stamped per message) and pinned by a real end-to-end test.
- **Charts reset when leaving and returning to a section** — WPF
  recreates page views on navigation; chart kind/range now persist in a
  state store and are restored on recreation.
- **Service-host dashboard could never authenticate** — the host
  generated its dashboard tokens and discarded them, so every request
  401'd under the default require-token setting; tokens are now
  persisted across restarts and reused.
- **`multi_target_samples` grew without bound** — the table had no
  retention caller; the retention service, the startup purge and the
  Settings purge now all enforce the shared cutoff on it.
- **Dark-theme on-accent text contrast** — white on the dark accent
  measured 3.27:1 (below WCAG AA); the dark theme now uses a dark
  foreground on accent fills (5.83:1), and a contrast gate covers the
  text/surface pairs in both themes.

## Version 3.0.0 — verification boundary (read before trusting the final version)

- **What 3.0.0 is:** a from-scratch rebuild of the presentation layer
  (shell, charts, web dashboard) on the 2.9.2 engine. Engine, services,
  ViewModels and the database were NOT modified — the release commits
  touch presentation files only (Core/Presentation new files, the web
  dashboard page asset, one chart-palette color constant, GUI pages and
  themes, the Visualization controls). `ChartSeriesPreparation`
  (Core, 2.9.2) is now unused by any renderer but was deliberately left
  untouched rather than modified inside protected code.
- **No 24-hour soak was run.** The release brief's §3.2 soak was
  removed by the owner on 2026-11-28 — no machine is available to host
  a real installed soak (no Windows host on the build side; hosted CI
  caps jobs at 6 h and lacks the owner's network/VPN; the owner
  declined a night on his laptop). A single supervised 15–20 minute
  live session on the owner's machine replaces it as a spot check
  only. The machine stays in its normal everyday state for the
  session (Windscribe on, as it normally is) and the test does not
  touch, toggle or configure the VPN in any way — so the pipeline
  is exercised under the owner's real condition (behind his VPN,
  the 2.9.1 failure scenario) without any VPN manipulation.
  **Long-duration behaviour
  (memory trend over hours, slow accumulation, watchdog behaviour
  across a full day) is unverified.**
- **§3.5 — destination-enrichment timeouts: cause is protected;
  resolved by owner ruling 2026-11-29 — warn-once fix applied as an
  authorized bounded exception; no behaviour change.** Evidence
  (read-only): the warning "Destination enrichment exceeded 10 s and
  was abandoned for this tick" is emitted by
  `TrafficInspectorViewModel` (GUI/ViewModels) when
  `RefreshEnrichmentAsync` exceeds a 10 s `WaitAsync` guard. Enrichment
  is reverse-DNS + local GeoIP per top destination, run in parallel by
  `DestinationEnricher` (`NetworkDiagnostic.Network/TrafficAggregator.cs`),
  each lookup holding a 2 s cancellation token over
  `Dns.GetHostEntryAsync`. On the owner's network (Windscribe VPN,
  resolver through the tunnel) reverse lookups for arbitrary internet
  IPs routinely stall; .NET DNS cancellation does not guarantee the
  underlying resolver call aborts promptly, so the aggregate can pass
  the 10 s guard and the warning repeats on later ticks. There is NO
  presentation-layer cause: the new UI only renders the published
  `EnrichedDestinations`; it neither drives the chart tick nor the
  lookups. **Ruling and resolution (2026-11-29):** the owner
  authorized a bounded exception to the protected-code rule for this
  one item — the warning now fires ONCE per timeout episode instead
  of once per tick (a latch in `TrafficInspectorViewModel`, reset
  when an enrichment completes within the guard, so a later distinct
  episode warns again). Enrichment timing, abandonment and results
  are exactly as before; only the repeated log emission is collected
  into a single entry. The underlying resolver-stall behaviour
  itself is unchanged and remains a property of the owner's network
  path; what changed is that it no longer floods the Diagnostics
  Log. Regression gate: `EnrichmentTimeoutWarningTests`
  (GuiAssetTests) pins the single guarded emission.
- **Fresh-install evidence:** no clean Windows machine is available;
  the upgrade path is CI-tested from 2.7/2.8/2.9 settings + database
  snapshots and exercised for real when the owner installs the RC
  over his existing installation. A clean-room first-install of
  3.0.0 specifically is unverified.
- **Startup numbers** are owner-machine measurements read from the
  installed RC's Diagnostics Log during the smoke (method and budgets
  in docs/TESTING.md); none are claimed from the build sandbox.
- **Retired tests:** `ChartOverhaulTests` and `GaugeAxisTests` were
  removed with the legacy ChartView they tested; their intent is
  covered by the ChartPanel invariant suite, the rendered-geometry
  gauge gate and the layout matrix (see CHANGELOG 3.0.0).
- **Owner smoke finding (2026-11-29) — hover-readout flicker.**
  Symptom: on the Live Traffic chart, the cursor readout line
  above the chart flickers continuously (appears and disappears
  in rapid succession) while the mouse hovers over the plot.
  Root cause (identified, one line): the readout lives in the
  chart toolbar's layout path, so its text-driven height changes
  move the plot boundary under a stationary cursor and the hover
  state oscillates. Cosmetic only — no data or behaviour impact.
  The owner first waived it (ruling 2026-11-29), then superseded
  the waiver with a fix order: **3.0.0 was never published**, and
  the flicker — together with the other §4 findings (broken time
  axis labels, multi-target window, gauge/kind-switch raw-data
  handling, category edge labels, process-table truncation) — is
  fixed in **3.0.1** (see the 3.0.1 section below and CHANGELOG).

## Version 3.0.1 — verification boundary

- 3.0.1 is a presentation-layer fix release for the 3.0.0 RC
  smoke findings (CHANGELOG 3.0.1 lists them). The engine,
  services, ViewModels and database are byte-identical to the
  3.0.0 merge (46922dfa); the only protected-adjacent surface
  touched is the shared presentation model
  (`NetworkDiagnostic.Core/Presentation`), which gained the raw
  (unsmoothed) segment emission beside the existing smoothed one.
- **Web dashboard:** its rendering path is deliberately
  UNTOUCHED in 3.0.1 (owner verdict on the 3.0.0 smoke: the web
  dashboard passed §4 as-is — "do not touch anything").
- The desktop Monitoring gauge (GaugePanelView fed directly by
  the Monitoring page) is untouched; only the per-chart Gauge
  KIND's value source changed (latest completed raw point).
- Verification: local build 0 warnings / 0 errors; UnitTests
  856/856; GuiAssetTests 60/60; PerformanceTests 5/5 (sandbox,
  2026-11-29). The WPF render gates (KindAndAxisRenderTests,
  6 tests) execute on Windows CI. Publication follows the same
  absolute gate as 3.0.0: full CI green → RC from the exact merge
  commit → owner's re-smoke of the fixed items only → tag and
  publish that binary.
- The 24-hour soak remains "removed by owner decision — not
  performed" (see the 3.0.0 section); long-duration leak
  behaviour stays unverified, unchanged from 3.0.0.
