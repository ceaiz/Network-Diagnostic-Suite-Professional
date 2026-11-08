# Testing

Executed at packaging time with the .NET 10 SDK (`dotnet test`): **65/65 passing**.

| Project | Count | What is covered |
| --- | --- | --- |
| UnitTests | 50 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation, settings threshold ordering, thread-safe time-series buffer, analytics rules, alert transitions, **subnet calculator (parse/split/class/scope), version-tag parsing, DNS cache hits/misses/expiry, MAC vendor lookup + normalization, Wi-Fi survey netsh parsing** |
| IntegrationTests | 13 | SQLite migrations idempotence, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × three formats (JSON/TXT/XLSX), orchestrator end-to-end against a local HTTP server |
| PerformanceTests | 2 | 500k thread-safe buffer writes, 5k-sample bulk insert + full session read |

## Conventions

- Tests never touch the network beyond localhost and loopback; the orchestrator test spins up a
  local `HttpListener` on an ephemeral port.
- Every test uses its own temp directory and cleans up.
- Runtime-only WPF behavior (window launch, theme switching, tray icon) is not automatable on
  Linux and is covered by compilation plus code review — see LIMITATIONS.md.

## Running

```bat
dotnet test NetworkDiagnosticSuiteProfessional.sln -c Release
```
