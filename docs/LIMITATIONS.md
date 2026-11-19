# Known limitations

Honest, verifiable limitations — the application never claims more than it measures.

## Platform

- The GUI runs on **Windows 10/11 only** (WPF). Non-Windows machines can build and run the test
  suite, and all non-GUI projects (`net10.0`) are cross-platform.
- Wi-Fi details come from `netsh wlan show interfaces` / `netsh wlan show networks mode=bssid`;
  localized Windows output or missing fields are reported as "Not Available".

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

- Since 1.8.0, notification credentials (Telegram bot token, SMTP password) are stored
  DPAPI-protected (CurrentUser scope) in `settings.json`, never in plain text. Since 2.0.0 the
  webhook URL and SNMP community strings get the same protection, and since 2.1.0 the
  SNMP v3 auth/privacy passwords do too. DPAPI ties the
  protected values to the Windows user account: copying `settings.json` to another machine or
  another user makes those credentials unreadable, and the app treats them as empty
  (re-enter them in Settings). All other settings are unaffected.

## Version 2.0 features

- **Multi-target monitoring** probes with ICMP ping, a single HTTP request, or (since
  2.1.0) a TCP connect per target; it is an availability/latency watch, not a per-target
  deep diagnostic. A target behind an ICMP-filtering firewall shows Down even when its
  services are up — prefer an HTTP or TCP target there. The **smart outage alert**
  (2.1.0) is a heuristic over one probe round (≥3 targets, ≥60% down): it labels the
  event "likely ISP/uplink", it does not prove where the fault is.
- **SNMP** is read-only: **v2c**, plus **v3 (USM)** since 2.1.0 with MD5/SHA-1/SHA-256
  authentication and DES/AES-128 privacy. MD5, SHA-1 and DES are cryptographically
  weak and exist only for agents that require them. Interface counters are
  the device's 32-bit `ifTable` values unless the device also serves the 64-bit `ifXTable`,
  which the app does not poll; on fast links the 32-bit counters wrap and deltas can look odd.
- **Telegram /status** (2.1.0) polls `getUpdates` while the app runs; the update offset
  is kept in memory only, so after an app restart Telegram may re-deliver an already
  answered command once (the reply is an idempotent status snapshot). Only the
  configured chat is ever answered.
- **Packet capture** needs the **Npcap** driver on Windows for the SharpPcap backend; without
  it, the fallback is a raw-socket capture that records **IP packets only** (no Ethernet
  headers, `LINKTYPE_RAW`) and requires running the app elevated. Captures are bounded
  (≤ 300 s, ≤ 100000 packets) and never start automatically.
- **Plugins run arbitrary code as the current user.** The manifest system is a convenience,
  not a sandbox: the double opt-in (app switch + per-manifest `enabled`) and the no-shell,
  timeout-and-output-capped runner limit accidents, not malice. Only enable manifests you
  wrote or trust.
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
  too, so Persian mode covers the pages' labels, headers and buttons. Text generated by
  view models at runtime (status lines, tool result output, toast bodies) is still
  produced in English. The web dashboard language remains a separate setting
  (`DashboardLanguage`).

## Verification boundary

- This source tree was **compiled and unit/integration/performance-tested on Linux with the
  .NET 10 SDK** (518 tests at v2.1.0 packaging time; the dashboard-HTTP integration tests
  cannot bind loopback listeners in the Linux packaging sandbox and are exercised by the
  Windows CI job instead). The WPF runtime behaviors — window
  launch, keyboard focus visuals, tray icon, chart rendering on screen, the floating
  widget and the topology map's live colours — require a Windows machine
  and were verified only by compilation and code review. Build and run on Windows first:
  `dotnet run --project src\NetworkDiagnostic.GUI`.
