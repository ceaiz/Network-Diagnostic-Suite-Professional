# Testing

Executed at packaging time with the .NET 10 SDK (`dotnet test`): **35/35 passing**.

| Project | Count | What is covered |
| --- | --- | --- |
| UnitTests | 19 | Statistics (median/jitter/loss/stability), quality-score range/weights/neutral fallback, input validation, settings threshold ordering, thread-safe time-series buffer, analytics rules (evidence/cause separation, DNS failure, certificate expiry), alert transitions (loss/restored, single crossing) |
| IntegrationTests | 14 | SQLite migrations idempotence, session lifecycle round-trip, cascade delete, retention purge, backup (VACUUM INTO) restore, JSON export/import, settings persistence + corrupt-file recovery, all four report types × five formats (including XLSX validity) and single-format quick exports, headless chart rendering, orchestrator end-to-end against a local HTTP server |
| PerformanceTests | 2 | 500k thread-safe buffer writes, 5k-sample bulk insert + full session read |

## Conventions

- Tests never touch the network beyond localhost and loopback; the orchestrator test spins up a
  local `HttpListener` on an ephemeral port.
- Every test uses its own temp directory and cleans up.
- Runtime-only WPF behavior (window launch, theme switching) is not automatable on Linux and is
  covered by compilation plus code review — see LIMITATIONS.md.

## Running

```bat
dotnet test NetworkDiagnosticSuiteProfessional.sln -c Release
```
