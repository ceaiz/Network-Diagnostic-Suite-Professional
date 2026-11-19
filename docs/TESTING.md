# Testing

Executed at v2.1.0 packaging time with the .NET 10 SDK (`dotnet test -c Release`):
**518 tests** — 417 unit + 99 integration + 2 performance. (In the Linux packaging
sandbox the dashboard-HTTP integration tests cannot bind loopback listeners and fail for
that environmental reason alone; they pass on the Windows CI job. Every other test passes in
both environments.)

| Project | Count | What is covered |
| --- | --- | --- |
| UnitTests | 417 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation (incl. scoring weights, chart points, cert-expiry, report directory, probe targets), settings threshold ordering, thread-safe time-series buffer, analytics rules, alert transitions, subnet calculator (parse/split/class/scope), version-tag parsing, DNS cache hits/misses/expiry, MAC vendor lookup + normalization, Wi-Fi survey netsh parsing, **monitoring-engine fault tolerance (persistence/recorder failures, pause/resume, stop during a blocked probe, state transitions, probe-target normalization)**, **WHOIS query/referral validation, GeoIP payload mapping, CommandLineRunner outcome distinction, OutputPaths boundary safety**, **monitoring-profile resolution (per-field fallback, invalid values ignored)**, **MTR per-hop statistics aggregation + fault-isolated run loop**, **schedule planner due-time arithmetic**, **(2.0) multi-target status tracker transitions/group rollup/mute + maintenance suppression, LAN discovery CIDR math + ARP parsing + baseline diff, speed-test math/URI/history, SNMP varbind mapping + uptime formatting, PCAP writer byte layout, webhook payload shapes (Generic/Discord/Slack) + channel fault isolation, update asset selection + SHA-256 parsing/verification, GeoIP projection/framing + public-IP classification**, **(2.1) outage correlation thresholds, TCP port probe loopback behaviour, bufferbloat grade bands, DNS resolver catalog merge, system-DNS netsh argument building, SNMP v3 configuration validation, Telegram /status parsing + chat gating, topology health bands + radial layout, dashboard widget ordering** |
| IntegrationTests | 99 | SQLite migrations idempotence (now through schema v3) + **WAL journal mode**, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × five formats (JSON/TXT/HTML/XLSX/**PDF**), orchestrator end-to-end against a local HTTP server, **dashboard HTTP/SSE server (snapshot, 404, token enforcement via query/header, generic 500, SSE client isolation, monitoring start/stop control)**, **DPAPI secret protection (round-trip, protected at rest, legacy plaintext migration, undecryptable value handling)**, **(2.0) history trend bucketing + speed-test persistence + legacy JSON session import (idempotent), plugin manifest/catalog/runner incl. dual-gate refusal, real run and timeout kill, PDF generation (header, pagination, hostile input)**, **(2.1) dashboard share-token read/control split + PWA asset routes** |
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
