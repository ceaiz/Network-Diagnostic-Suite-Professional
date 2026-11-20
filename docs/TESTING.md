# Testing

Executed at v2.2.0 packaging time with the .NET 10 SDK (`dotnet test -c Release`):
**581 tests** — 460 unit + 104 integration + 2 performance + 15 GUI asset tests
(Windows-only project). (In the Linux packaging sandbox the dashboard-HTTP integration
tests cannot bind loopback listeners and fail for that environmental reason alone, and
GuiAssetTests cannot execute without the WindowsDesktop runtime; they pass on the Windows
CI job. Every other test passes in both environments. Locally, the parameterless unit
facts were additionally executed through a harness over the built assemblies: 263/263
pass, including all 43 new v2.2 unit tests.)

| Project | Count | What is covered |
| --- | --- | --- |
| UnitTests | 460 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation (incl. scoring weights, chart points, cert-expiry, report directory, probe targets), settings threshold ordering, thread-safe time-series buffer, analytics rules, alert transitions, subnet calculator (parse/split/class/scope), version-tag parsing, DNS cache hits/misses/expiry, MAC vendor lookup + normalization, Wi-Fi survey netsh parsing, **monitoring-engine fault tolerance (persistence/recorder failures, pause/resume, stop during a blocked probe, state transitions, probe-target normalization)**, **WHOIS query/referral validation, GeoIP payload mapping, CommandLineRunner outcome distinction, OutputPaths boundary safety**, **monitoring-profile resolution (per-field fallback, invalid values ignored)**, **MTR per-hop statistics aggregation + fault-isolated run loop**, **schedule planner due-time arithmetic**, **(2.0) multi-target status tracker transitions/group rollup/mute + maintenance suppression, LAN discovery CIDR math + ARP parsing + baseline diff, speed-test math/URI/history, SNMP varbind mapping + uptime formatting, PCAP writer byte layout, webhook payload shapes (Generic/Discord/Slack) + channel fault isolation, update asset selection + SHA-256 parsing/verification, GeoIP projection/framing + public-IP classification**, **(2.1) outage correlation thresholds, TCP port probe loopback behaviour, bufferbloat grade bands, DNS resolver catalog merge, system-DNS netsh argument building, SNMP v3 configuration validation, Telegram /status parsing + chat gating, topology health bands + radial layout, dashboard widget ordering**, **(2.2) notification attempt recording + master-switch/no-channel gate distinction + real-alert gate evaluation, Telegram deleteWebhook/409 + offset-after-reply + /targets//report parsing, multi-target gate reasons, MonitorTargets Kind/Port save/load round-trip, dashboard certificate generation + netsh command shape, LAN device watcher join/leave (silent first-poll baseline), topology snapshot JSON round-trip + differ (MAC/IP matching, position-only = no diff), speed-quality baseline evaluator, encrypted-DNS catalog endpoints + DoH framing, DNS leak verdict matrix, SNMP live-agent env gating** |
| IntegrationTests | 104 | SQLite migrations idempotence (now through schema v4, incl. topology_snapshots) + **WAL journal mode**, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × five formats (JSON/TXT/HTML/XLSX/**PDF**), orchestrator end-to-end against a local HTTP server, **dashboard HTTP/SSE server (snapshot, 404, token enforcement via query/header, generic 500, SSE client isolation, monitoring start/stop control)**, **DPAPI secret protection (round-trip, protected at rest, legacy plaintext migration, undecryptable value handling)**, **(2.0) history trend bucketing + speed-test persistence + legacy JSON session import (idempotent), plugin manifest/catalog/runner incl. dual-gate refusal, real run and timeout kill, PDF generation (header, pagination, hostile input)**, **(2.1) dashboard share-token read/control split + PWA asset routes**, **(2.2) topology snapshot storage round-trip, dashboard control routes driven in the SPA shape (owner token via query string, 409/403/401 outcomes), HTTPS start surfacing, DPAPI unprotect-failure visibility, env-gated SNMP v3 live-agent test (dormant without NDSP_SNMP_TEST_AGENT)** |
| GuiAssetTests | 15 | **(2.2, Windows-only)** the REAL served dashboard assets: script-tag balance (the 2.1.0 dead-buttons regression), no literal `<script>` inside script bodies, document completeness, no unresolved placeholders, service-worker cache hygiene, FA/EN dictionary parity + referenced-key coverage |
| PerformanceTests | 2 | 500k thread-safe buffer writes, 5k-sample bulk insert + full session read |

## Conventions

- Tests never touch the network beyond localhost and loopback; the orchestrator test and the
  dashboard tests spin up local `HttpListener`s on ephemeral ports.
- Every test uses its own temp directory and cleans up.
- The `CommandLineRunner` outcome tests use `ping`/`cmd` on Windows and `sleep`/`true`/`echo` on
  Unix, selected at runtime.
- Runtime-only WPF behavior (window launch, focus visuals, tray icon) is not automatable on
  Linux and is covered by compilation plus code review — see LIMITATIONS.md.

## Running

```bat
dotnet test NetworkDiagnosticSuiteProfessional.sln -c Release
```
