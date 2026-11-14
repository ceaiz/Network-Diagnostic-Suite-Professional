# Testing

Executed at v1.8.0 packaging time with the .NET 10 SDK (`dotnet test -c Release`):
**235/235 passing** — 179 unit + 54 integration + 2 performance.

| Project | Count | What is covered |
| --- | --- | --- |
| UnitTests | 154 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation (incl. scoring weights, chart points, cert-expiry, report directory, probe targets), settings threshold ordering, thread-safe time-series buffer, analytics rules, alert transitions, subnet calculator (parse/split/class/scope), version-tag parsing, DNS cache hits/misses/expiry, MAC vendor lookup + normalization, Wi-Fi survey netsh parsing, **monitoring-engine fault tolerance (persistence/recorder failures, pause/resume, stop during a blocked probe, state transitions, probe-target normalization)**, **WHOIS query/referral validation, GeoIP payload mapping, CommandLineRunner outcome distinction, OutputPaths boundary safety**, **monitoring-profile resolution (per-field fallback, invalid values ignored)**, **MTR per-hop statistics aggregation + fault-isolated run loop**, **schedule planner due-time arithmetic** |
| IntegrationTests | 40 | SQLite migrations idempotence + **WAL journal mode**, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × four formats (JSON/TXT/HTML/XLSX), orchestrator end-to-end against a local HTTP server, **dashboard HTTP/SSE server (snapshot, 404, token enforcement via query/header, generic 500, SSE client isolation, monitoring start/stop control)**, **DPAPI secret protection (round-trip, protected at rest, legacy plaintext migration, undecryptable value handling)** |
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
