using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;

namespace NetworkDiagnostic.Infrastructure.Repositories;

/// <summary>Session lifecycle, history queries, export/import and retention. Never deletes without explicit user action.</summary>
public sealed class SessionRepository : ISessionStore
{
    private readonly IDatabase _db;
    private readonly JsonSerializerOptions _json = new() { WriteIndented = true };

    public SessionRepository(IDatabase db) => _db = db;

    public async Task<long> CreateSessionAsync(string name, string type, string? notes)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO sessions(name,type,started_at,notes) VALUES($n,$t,$s,$notes); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$t", type);
        cmd.Parameters.AddWithValue("$s", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$notes", (object?)notes ?? DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    public Task CompleteSessionAsync(long sessionId, int? qualityScore, string? notes) =>
        CompleteSessionAsync(sessionId, qualityScore, notes, endedAt: null);

    /// <summary>Completion with an explicit end time (v2.9.0, finding 8:
    /// session import preserves the exported session's original EndedAt
    /// instead of stamping the import time).</summary>
    public async Task CompleteSessionAsync(long sessionId, int? qualityScore, string? notes, DateTimeOffset? endedAt)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        // v2.3.0 (Task 2a): completing an already-closed session is a no-op. The
        // monitoring engine now closes its session itself when its loop ends, and
        // callers (view model / service worker) still call CompleteSessionAsync
        // afterwards — the first close must win so EndedAt and the QualityScorer
        // score are never overwritten by a later, lesser close.
        cmd.CommandText = "UPDATE sessions SET ended_at=$e, quality_score=$q, notes=COALESCE($notes,notes) WHERE id=$id AND ended_at IS NULL";
        cmd.Parameters.AddWithValue("$e", (endedAt ?? DateTimeOffset.UtcNow).ToString("O"));
        cmd.Parameters.AddWithValue("$q", qualityScore.HasValue ? qualityScore.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", (object?)notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", sessionId);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// v2.3.0 (Task 2a): closes every persisted session whose ended_at IS NULL —
    /// sessions orphaned by a crash, a kill, or an exit path that never completed
    /// them (the session_19.json defect). EndedAt is the session's last sample or
    /// event timestamp (StartedAt when it has neither — never "now", which would
    /// fabricate a duration), the score comes from <see cref="QualityScorer"/>
    /// over the stored detail, and recovery closes append a "[Recovered]" marker
    /// to Notes (the sessions table has no recovered column and migrations are
    /// out of scope, so Notes is the marker that survives export). The UPDATE
    /// re-checks ended_at IS NULL, so an already-closed session is never
    /// re-closed or re-scored and repeat calls are no-ops.
    /// </summary>
    public async Task<int> CloseOpenSessionsAsync(bool markRecovered)
    {
        List<long> openIds;
        await using (var c = _db.OpenConnection())
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id FROM sessions WHERE ended_at IS NULL ORDER BY id";
            openIds = [];
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) openIds.Add(r.GetInt64(0));
        }

        var closed = 0;
        foreach (var id in openIds)
        {
            var detail = await GetSessionDetailAsync(id);
            if (detail is null || detail.Session.EndedAt is not null) continue;
            var endedAt = detail.MonitorSamples.Select(s => s.Timestamp)
                .Concat(detail.Events.Select(e => e.Timestamp))
                .DefaultIfEmpty(detail.Session.StartedAt).Max();
            var input = new SessionAnalysisInput(detail.PingResults, detail.DnsResults,
                detail.Traceroutes, detail.HttpResults, detail.MonitorSamples,
                detail.Bandwidth, detail.Inventory, []);
            var (score, _) = new QualityScorer().Score(input, new ScoringWeights());
            var notes = detail.Session.Notes;
            if (markRecovered)
                notes = string.IsNullOrWhiteSpace(notes) ? "[Recovered]"
                    : notes.Contains("[Recovered]", StringComparison.Ordinal) ? notes
                    : notes + " [Recovered]";
            await using var c = _db.OpenConnection();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET ended_at=$e, quality_score=$q, notes=$notes WHERE id=$id AND ended_at IS NULL";
            cmd.Parameters.AddWithValue("$e", endedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$q", score);
            cmd.Parameters.AddWithValue("$notes", (object?)notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id);
            closed += await cmd.ExecuteNonQueryAsync();
        }
        return closed;
    }

    public async Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(SessionFilter filter)
    {
        var sql = """
            SELECT s.id, s.name, s.type, s.started_at, s.ended_at, s.quality_score,
              (SELECT COUNT(*) FROM ping_results p WHERE p.session_id=s.id) AS ping_count,
              (SELECT COUNT(*) FROM dns_results d WHERE d.session_id=s.id) AS dns_count,
              (SELECT COUNT(*) FROM traceroute_hops t WHERE t.session_id=s.id) AS trace_count,
              (SELECT COUNT(*) FROM http_results h WHERE h.session_id=s.id) AS http_count,
              (SELECT COUNT(*) FROM network_events e WHERE e.session_id=s.id) AS event_count,
              (SELECT COUNT(*) FROM monitor_samples m WHERE m.session_id=s.id) AS sample_count,
              (SELECT AVG(p.avg_ms) FROM ping_results p WHERE p.session_id=s.id) AS avg_latency,
              (SELECT AVG(p.loss_percent) FROM ping_results p WHERE p.session_id=s.id) AS avg_loss
            FROM sessions s WHERE 1=1
            """;
        var results = new List<SessionSummary>();
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        var sb = new StringBuilder(sql);
        if (!string.IsNullOrEmpty(filter.Type)) { sb.Append(" AND s.type=$type"); cmd.Parameters.AddWithValue("$type", filter.Type); }
        if (filter.From.HasValue) { sb.Append(" AND s.started_at>=$from"); cmd.Parameters.AddWithValue("$from", filter.From.Value.ToString("O")); }
        if (filter.To.HasValue) { sb.Append(" AND s.started_at<=$to"); cmd.Parameters.AddWithValue("$to", filter.To.Value.ToString("O")); }
        // v2.9.0 (Part C, finding 19): the name search used to run in
        // memory AFTER the SQL LIMIT, so searching for an older session
        // returned nothing when matches sat beyond the limit window.
        // The search is now part of the query, before the limit.
        if (!string.IsNullOrEmpty(filter.SearchText))
        {
            sb.Append(" AND s.name LIKE $search ESCAPE '\\'");
            cmd.Parameters.AddWithValue("$search", "%" + EscapeLike(filter.SearchText) + "%");
        }
        sb.Append(" ORDER BY s.started_at DESC LIMIT $limit");
        cmd.Parameters.AddWithValue("$limit", filter.Limit);
        cmd.CommandText = sb.ToString();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(new SessionSummary(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9),
                reader.GetInt32(10), reader.GetInt32(11),
                reader.IsDBNull(12) ? null : reader.GetDouble(12),
                reader.IsDBNull(13) ? null : reader.GetDouble(13)));
        }
        return results;
    }

    /// <summary>Escapes LIKE wildcards in a user search term (finding 19).</summary>
    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public async Task<SessionDetail?> GetSessionDetailAsync(long sessionId)
    {
        await using var c = _db.OpenConnection();
        var session = await ReadSession(c, sessionId);
        if (session is null) return null;
        var pings = await ReadPings(c, sessionId);
        var dns = await ReadDns(c, sessionId);
        var traces = await ReadTraces(c, sessionId);
        var http = await ReadHttp(c, sessionId);
        var ports = await ReadPorts(c, sessionId);
        var lan = await ReadLan(c, sessionId);
        var bandwidth = await ReadBandwidth(c, sessionId);
        var mtu = await ReadMtu(c, sessionId);
        var samples = await ReadSamples(c, sessionId);
        var events = await ReadEvents(c, sessionId);
        var inventory = await ReadInventory(c, sessionId);
        // v2.3.0 (Task 2b): monitor sessions persist ONLY monitor_samples rows —
        // the per-probe measurements were never written to the diagnostics detail
        // tables, so exports (and reports) showed empty Ping/Dns/Http arrays for
        // sessions like session 19 despite five real samples existing. Where a
        // detail table is empty, map the recorded sample measurements into it
        // (see the WithSample* helpers). Types with no per-sample source
        // (traceroutes, ports, LAN hosts) stay empty — nothing is invented.
        pings = WithSamplePings(session, pings, samples);
        dns = WithSampleDns(session, dns, samples);
        http = WithSampleHttp(session, http, samples);
        return new SessionDetail(session, pings, dns, traces, http, ports, lan, bandwidth, mtu, samples, events, inventory);
    }

    public async Task DeleteSessionsAsync(IReadOnlyList<long> sessionIds)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        foreach (var id in sessionIds)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM sessions WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        }
        tx.Commit();
    }

    /// <summary>Rows deleted per batch by <see cref="PurgeOlderThanAsync"/>
    /// (v2.7.0, §2.8): bounded batches keep any single DELETE short so a huge
    /// backlog cannot lock the database in one long transaction.</summary>
    public const int PurgeBatchSize = 500;

    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff)
    {
        // v2.7.0 (§2.8): bounded-batch loop — same signature and semantics
        // as the old single DELETE (only sessions started strictly before
        // the cutoff; child rows cascade as before), but each statement
        // removes at most PurgeBatchSize rows. Returns the total removed.
        var total = 0;
        await using var c = _db.OpenConnection();
        while (true)
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id IN " +
                "(SELECT id FROM sessions WHERE started_at < $c ORDER BY id LIMIT $n)";
            cmd.Parameters.AddWithValue("$c", cutoff.ToString("O"));
            cmd.Parameters.AddWithValue("$n", PurgeBatchSize);
            var removed = await cmd.ExecuteNonQueryAsync();
            total += removed;
            if (removed < PurgeBatchSize) return total;
        }
    }

    public async Task<string> ExportSessionAsync(long sessionId, string filePath)
    {
        var detail = await GetSessionDetailAsync(sessionId) ?? throw new InvalidOperationException($"Session {sessionId} not found.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(filePath, JsonSerializer.Serialize(detail, _json));
        return filePath;
    }

    public async Task<long> ImportSessionAsync(string filePath)
    {
        var json = await File.ReadAllTextAsync(filePath);
        var detail = JsonSerializer.Deserialize<SessionDetail>(json) ?? throw new InvalidDataException("The file is not a valid session export.");
        var sessionId = await CreateSessionAsync($"{detail.Session.Name} (imported)", detail.Session.Type, detail.Session.Notes);
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        foreach (var ping in detail.PingResults) await InsertPing(c, tx, sessionId, ping);
        foreach (var dns in detail.DnsResults) await InsertDns(c, tx, sessionId, dns);
        foreach (var sample in detail.MonitorSamples) await InsertSample(c, tx, sessionId, sample);
        foreach (var e in detail.Events) await InsertEvent(c, tx, sessionId, e);
        tx.Commit();
        // v2.9.0 (Part C, finding 8): the import used to silently discard
        // everything else the export carries — traceroutes, HTTP, ports,
        // LAN hosts, bandwidth, MTU and inventory — so a round-tripped
        // session lost most of its content while looking successful.
        // The remaining types ride the same MeasurementWriter the
        // diagnostic orchestrator persists through.
        var writer = new MeasurementWriter(_db);
        foreach (var trace in detail.Traceroutes) await writer.SaveTraceAsync(sessionId, trace);
        foreach (var http in detail.HttpResults) await writer.SaveHttpAsync(sessionId, http);
        if (detail.PortResults.Count > 0) await writer.SavePortsAsync(sessionId, detail.PortResults);
        if (detail.LanHosts.Count > 0) await writer.SaveLanHostsAsync(sessionId, detail.LanHosts);
        if (detail.Bandwidth is not null) await writer.SaveBandwidthAsync(sessionId, detail.Bandwidth);
        if (detail.PathMtu is not null) await writer.SaveMtuAsync(sessionId, detail.PathMtu);
        if (detail.Inventory is not null) await writer.SaveInventoryAsync(sessionId, detail.Inventory);
        // ...and the session keeps the export's original end time
        // instead of being stamped "now".
        await CompleteSessionAsync(sessionId, detail.Session.QualityScore, detail.Session.Notes, detail.Session.EndedAt);
        return sessionId;
    }

    public async Task<string> BackupDatabaseAsync(string destinationPath)
    {
        await _db.BackupAsync(destinationPath);
        return destinationPath;
    }

    // ── v2.3.0 (Task 2b): sample-derived detail for monitor sessions ─────────
    // A monitor sample records exactly one gateway ping (GatewayMs/GatewayUp),
    // one DNS lookup (DnsMs/DnsOk) and one HTTP probe (HttpMs/HttpOk) per tick.
    // The mappings below expose those recorded measurements in the detail
    // arrays; fields a sample never recorded stay null/empty rather than being
    // fabricated (no ping jitter, no DNS answers, no HTTP status code or
    // phase timings). Synthesis only fills an EMPTY stored list, so a session
    // with real detail rows — including one imported from an export, whose
    // synthesized rows were persisted on import — is returned unchanged and
    // never double-counts.

    private static List<PingResult> WithSamplePings(DiagnosticSession session, List<PingResult> stored, List<MonitorSampleModel> samples)
    {
        if (stored.Count > 0 || samples.Count == 0) return stored;
        var gateway = ParseNoteTarget(session.Notes, "Gateway");
        var target = gateway ?? "gateway";
        var results = new List<PingResult>();
        foreach (var s in samples)
        {
            // GatewayMs is null when no gateway probe ran (auto gateway); a
            // failed probe against a KNOWN gateway still counts as a ping.
            if (s.GatewayMs is null && !(gateway is not null && !s.GatewayUp)) continue;
            var ok = s.GatewayUp && s.GatewayMs is not null;
            results.Add(new PingResult(target,
                [new PingPacket(1, ok, s.GatewayMs, null, ok ? "Success" : "TimedOut", s.Timestamp)],
                new PingStatistics(target, 1, ok ? 1 : 0, ok ? 0 : 100,
                    s.GatewayMs, s.GatewayMs, s.GatewayMs, s.GatewayMs, null, null, EndpointFamily.Unknown),
                s.Timestamp));
        }
        return results;
    }

    private static List<DnsAnswer> WithSampleDns(DiagnosticSession session, List<DnsAnswer> stored, List<MonitorSampleModel> samples)
    {
        if (stored.Count > 0 || samples.Count == 0) return stored;
        // The queried name is recorded in the notes of engine-closed sessions;
        // older sessions never stored it, so the probe label "dns" is used —
        // the elapsed time, success flag and timestamp are always the sample's.
        var name = ParseNoteTarget(session.Notes, "DNS") ?? "dns";
        var results = new List<DnsAnswer>();
        foreach (var s in samples)
        {
            if (s.DnsMs is null && s.DnsOk) continue;
            results.Add(new DnsAnswer(name, "A", "System", s.DnsOk, s.DnsMs ?? 0,
                [], s.DnsOk ? null : "DNS probe failed.", s.Timestamp));
        }
        return results;
    }

    private static List<HttpProbeResultModel> WithSampleHttp(DiagnosticSession session, List<HttpProbeResultModel> stored, List<MonitorSampleModel> samples)
    {
        if (stored.Count > 0 || samples.Count == 0) return stored;
        // Same target caveat as DNS: real URL when the notes carry it, else the
        // probe label "http". Only the total time was recorded per sample, so
        // the phase timings are 0 and the status code stays null.
        var url = ParseNoteTarget(session.Notes, "HTTP") ?? "http";
        var results = new List<HttpProbeResultModel>();
        foreach (var s in samples)
        {
            if (s.HttpMs is null && s.HttpOk) continue;
            results.Add(new HttpProbeResultModel(url, s.HttpOk, 0, 0, 0, 0, s.HttpMs ?? 0,
                null, null, 0, null, null, null, null,
                new Dictionary<string, string>(), s.HttpOk ? null : "HTTP probe failed.", s.Timestamp));
        }
        return results;
    }

    /// <summary>Reads a "Key: value" target out of session notes, accepting both the
    /// creation format ("Gateway: youtube.com", optionally suffixed " (service)" or
    /// " [Recovered]") and the engine close format ("Gateway: X; Internet: Y; DNS: Z; HTTP: W").
    /// Returns null for a missing key or the "auto" placeholder.</summary>
    private static string? ParseNoteTarget(string? notes, string key)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        var idx = notes.IndexOf(key + ":", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = notes[(idx + key.Length + 1)..];
        var end = rest.IndexOfAny([';', '\n']);
        if (end >= 0) rest = rest[..end];
        rest = rest.Trim();
        var paren = rest.IndexOf(" (", StringComparison.Ordinal);
        if (paren >= 0) rest = rest[..paren];
        var bracket = rest.IndexOf(" [", StringComparison.Ordinal);
        if (bracket >= 0) rest = rest[..bracket];
        rest = rest.Trim();
        return string.IsNullOrEmpty(rest) || rest.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : rest;
    }

    private static async Task<DiagnosticSession?> ReadSession(SqliteConnection c, long id)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,name,type,started_at,ended_at,notes,quality_score FROM sessions WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new DiagnosticSession(r.GetInt64(0), r.GetString(1), r.GetString(2), DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture),
            r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture), r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetInt32(6));
    }

    private static async Task<List<PingResult>> ReadPings(SqliteConnection c, long sessionId)
    {
        var list = new List<PingResult>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,target,sent,received,loss_percent,min_ms,max_ms,avg_ms,median_ms,jitter_ms,stddev_ms,family,created_at FROM ping_results WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var pingId = r.GetInt64(0);
            var packets = new List<PingPacket>();
            await using var pc = c.CreateCommand();
            pc.CommandText = "SELECT sequence,success,rtt_ms,address,status,timestamp FROM ping_packets WHERE ping_result_id=$id ORDER BY sequence";
            pc.Parameters.AddWithValue("$id", pingId);
            await using var pr = await pc.ExecuteReaderAsync();
            while (await pr.ReadAsync())
                packets.Add(new PingPacket(pr.GetInt32(0), pr.GetInt64(1) != 0, pr.IsDBNull(2) ? null : pr.GetDouble(2),
                    pr.IsDBNull(3) ? null : pr.GetString(3), pr.IsDBNull(4) ? "Unknown" : pr.GetString(4),
                    pr.IsDBNull(5) ? default : DateTimeOffset.Parse(pr.GetString(5), CultureInfo.InvariantCulture)));
            var stats = new PingStatistics(r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5), r.IsDBNull(6) ? null : r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetDouble(7), r.IsDBNull(8) ? null : r.GetDouble(8),
                r.IsDBNull(9) ? null : r.GetDouble(9), r.IsDBNull(10) ? null : r.GetDouble(10),
                Enum.TryParse<EndpointFamily>(r.IsDBNull(11) ? null : r.GetString(11), out var fam) ? fam : EndpointFamily.Unknown);
            list.Add(new PingResult(r.GetString(1), packets, stats, DateTimeOffset.Parse(r.GetString(12), CultureInfo.InvariantCulture)));
        }
        return list;
    }

    private static async Task<List<DnsAnswer>> ReadDns(SqliteConnection c, long sessionId)
    {
        var list = new List<DnsAnswer>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name,record_type,resolver,success,elapsed_ms,answers,error,created_at FROM dns_results WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new DnsAnswer(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3) != 0, r.GetDouble(4),
                JsonSerializer.Deserialize<List<string>>(r.GetString(5)) ?? [], r.IsDBNull(6) ? null : r.GetString(6),
                DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture)));
        return list;
    }

    private static async Task<List<TracerouteResult>> ReadTraces(SqliteConnection c, long sessionId)
    {
        // v2.9.0 (Part C, finding 18): hops are grouped by (target,
        // created_at) — one traceroute RUN — not by target alone. Two
        // runs to the same target in one session used to merge into a
        // single fabricated result, and its CreatedAt was DateTimeOffset
        // .UtcNow ("now") instead of the stored run time.
        var groups = new Dictionary<string, (string Target, string Created, List<TracerouteHopResult> Hops)>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT target,hop,address,hostname,rtt_ms,timed_out,family,created_at FROM traceroute_hops WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        var order = new List<string>();
        while (await r.ReadAsync())
        {
            var target = r.GetString(0);
            var created = r.GetString(7);
            var key = target + "\n" + created;
            if (!groups.TryGetValue(key, out var group))
            {
                group = (target, created, []);
                groups[key] = group;
                order.Add(key);
            }
            group.Hops.Add(new TracerouteHopResult(r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetDouble(4), r.GetInt64(5) != 0, r.GetString(6)));
        }
        return order.Select(k =>
        {
            var g = groups[k];
            return new TracerouteResult(g.Target, g.Hops.FirstOrDefault()?.Family ?? "IPv4", g.Hops,
                DateTimeOffset.Parse(g.Created, CultureInfo.InvariantCulture));
        }).ToList();
    }

    private static async Task<List<HttpProbeResultModel>> ReadHttp(SqliteConnection c, long sessionId)
    {
        var list = new List<HttpProbeResultModel>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT url,success,status_code,dns_ms,tcp_ms,tls_ms,ttfb_ms,total_ms,bytes,tls_version,cert_subject,cert_issuer,cert_expires,error,created_at FROM http_results WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new HttpProbeResultModel(
                r.GetString(0), r.GetInt64(1) != 0,
                r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7),
                r.IsDBNull(2) ? null : (int)r.GetInt64(2), null, r.GetInt64(8), r.IsDBNull(9) ? null : r.GetString(9),
                r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : DateTimeOffset.Parse(r.GetString(12), CultureInfo.InvariantCulture),
                new Dictionary<string, string>(), r.IsDBNull(13) ? null : r.GetString(13),
                DateTimeOffset.Parse(r.GetString(14), CultureInfo.InvariantCulture)));
        return list;
    }

    private static async Task<List<PortCheckResult>> ReadPorts(SqliteConnection c, long sessionId)
    {
        var list = new List<PortCheckResult>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT host,port,state,service,elapsed_ms,error,created_at FROM port_results WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new PortCheckResult(r.GetString(0), r.GetInt32(1),
                Enum.TryParse<PortState>(r.GetString(2), out var s) ? s : PortState.Unknown,
                r.GetString(3), r.GetDouble(4), r.IsDBNull(5) ? null : r.GetString(5), DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture)));
        return list;
    }

    private static async Task<List<LanHost>> ReadLan(SqliteConnection c, long sessionId)
    {
        var list = new List<LanHost>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT address,hostname,mac_address,vendor,latency_ms,responded,created_at FROM lan_hosts WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new LanHost(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(5) != 0, r.IsDBNull(4) ? null : r.GetDouble(4)));
        return list;
    }

    private static async Task<BandwidthResultModel?> ReadBandwidth(SqliteConnection c, long sessionId)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT download_mbps,upload_mbps,download_seconds,upload_seconds,download_bytes,upload_bytes,stability,endpoint,error,created_at FROM bandwidth_results WHERE session_id=$id ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new BandwidthResultModel(r.IsDBNull(0) ? null : r.GetDouble(0), r.IsDBNull(1) ? null : r.GetDouble(1),
            r.GetDouble(2), r.GetDouble(3), r.GetInt64(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetDouble(6),
            r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture));
    }

    private static async Task<PathMtuResultModel?> ReadMtu(SqliteConnection c, long sessionId)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT target,estimated_mtu,tested_probes,success,detail,created_at FROM mtu_results WHERE session_id=$id ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new PathMtuResultModel(r.GetString(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.GetInt32(2), r.GetInt64(3) != 0,
            r.GetString(4), DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture));
    }

    private static async Task<List<MonitorSampleModel>> ReadSamples(SqliteConnection c, long sessionId)
    {
        var list = new List<MonitorSampleModel>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT timestamp,gateway_ms,internet_ms,loss_percent,jitter_ms,dns_ms,http_ms,gateway_up,internet_up,dns_ok,http_ok FROM monitor_samples WHERE session_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new MonitorSampleModel(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture),
                r.IsDBNull(1) ? null : r.GetDouble(1), r.IsDBNull(2) ? null : r.GetDouble(2),
                r.IsDBNull(3) ? null : r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5), r.IsDBNull(6) ? null : r.GetDouble(6),
                r.GetInt64(7) != 0, r.GetInt64(8) != 0, r.GetInt64(9) != 0, r.GetInt64(10) != 0));
        return list;
    }

    private static async Task<List<NetworkEvent>> ReadEvents(SqliteConnection c, long sessionId)
    {
        var list = new List<NetworkEvent>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT timestamp,category,severity,target,message,evidence FROM network_events WHERE session_id=$id ORDER BY timestamp";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new NetworkEvent(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture),
                Enum.TryParse<EventCategory>(r.GetString(1), out var cat) ? cat : EventCategory.System,
                Enum.TryParse<EventSeverity>(r.GetString(2), out var sev) ? sev : EventSeverity.Informational,
                r.GetString(3), r.GetString(4), r.GetString(5), sessionId));
        return list;
    }

    private static async Task<NetworkInventory?> ReadInventory(SqliteConnection c, long sessionId)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT payload FROM inventory_snapshots WHERE session_id=$id ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$id", sessionId);
        var payload = await cmd.ExecuteScalarAsync() as string;
        return payload is null ? null : JsonSerializer.Deserialize<NetworkInventory>(payload);
    }

    internal static async Task InsertPing(SqliteConnection c, SqliteTransaction tx, long sessionId, PingResult ping)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ping_results(session_id,target,sent,received,loss_percent,min_ms,max_ms,avg_ms,median_ms,jitter_ms,stddev_ms,family,created_at)
            VALUES($s,$t,$sent,$rec,$loss,$min,$max,$avg,$med,$jit,$sd,$fam,$created); SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$s", sessionId);
        cmd.Parameters.AddWithValue("$t", ping.Target);
        cmd.Parameters.AddWithValue("$sent", ping.Statistics.Sent);
        cmd.Parameters.AddWithValue("$rec", ping.Statistics.Received);
        cmd.Parameters.AddWithValue("$loss", ping.Statistics.PacketLossPercent);
        AddNullable(cmd, "$min", ping.Statistics.MinMs);
        AddNullable(cmd, "$max", ping.Statistics.MaxMs);
        AddNullable(cmd, "$avg", ping.Statistics.AverageMs);
        AddNullable(cmd, "$med", ping.Statistics.MedianMs);
        AddNullable(cmd, "$jit", ping.Statistics.JitterMs);
        AddNullable(cmd, "$sd", ping.Statistics.StandardDeviationMs);
        cmd.Parameters.AddWithValue("$fam", ping.Statistics.Family.ToString());
        cmd.Parameters.AddWithValue("$created", ping.CreatedAt.ToString("O"));
        var pingId = Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        foreach (var p in ping.Packets)
        {
            await using var pc = c.CreateCommand();
            pc.Transaction = tx;
            pc.CommandText = "INSERT INTO ping_packets(ping_result_id,sequence,success,rtt_ms,address,status,timestamp) VALUES($pid,$seq,$ok,$rtt,$addr,$status,$ts)";
            pc.Parameters.AddWithValue("$pid", pingId);
            pc.Parameters.AddWithValue("$seq", p.Sequence);
            pc.Parameters.AddWithValue("$ok", p.Success ? 1 : 0);
            AddNullable(pc, "$rtt", p.RoundTripMs);
            pc.Parameters.AddWithValue("$addr", (object?)p.Address ?? DBNull.Value);
            pc.Parameters.AddWithValue("$status", p.Status);
            pc.Parameters.AddWithValue("$ts", p.Timestamp.ToString("O"));
            await pc.ExecuteNonQueryAsync();
        }
    }

    internal static async Task InsertDns(SqliteConnection c, SqliteTransaction tx, long sessionId, DnsAnswer dns)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO dns_results(session_id,name,record_type,resolver,success,elapsed_ms,answers,error,created_at) VALUES($s,$n,$t,$r,$ok,$e,$a,$err,$c)";
        cmd.Parameters.AddWithValue("$s", sessionId);
        cmd.Parameters.AddWithValue("$n", dns.Name);
        cmd.Parameters.AddWithValue("$t", dns.RecordType);
        cmd.Parameters.AddWithValue("$r", dns.Resolver);
        cmd.Parameters.AddWithValue("$ok", dns.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$e", dns.ElapsedMs);
        cmd.Parameters.AddWithValue("$a", JsonSerializer.Serialize(dns.Answers));
        cmd.Parameters.AddWithValue("$err", (object?)dns.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c", dns.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    internal static async Task InsertSample(SqliteConnection c, SqliteTransaction tx, long sessionId, MonitorSampleModel sample)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO monitor_samples(session_id,timestamp,gateway_ms,internet_ms,loss_percent,jitter_ms,dns_ms,http_ms,gateway_up,internet_up,dns_ok,http_ok) VALUES($s,$ts,$gw,$net,$loss,$jit,$dns,$http,$gwu,$netu,$dnsok,$httpok)";
        cmd.Parameters.AddWithValue("$s", sessionId);
        cmd.Parameters.AddWithValue("$ts", sample.Timestamp.ToString("O"));
        AddNullable(cmd, "$gw", sample.GatewayMs);
        AddNullable(cmd, "$net", sample.InternetMs);
        AddNullable(cmd, "$loss", sample.LossPercent);
        AddNullable(cmd, "$jit", sample.JitterMs);
        AddNullable(cmd, "$dns", sample.DnsMs);
        AddNullable(cmd, "$http", sample.HttpMs);
        cmd.Parameters.AddWithValue("$gwu", sample.GatewayUp ? 1 : 0);
        cmd.Parameters.AddWithValue("$netu", sample.InternetUp ? 1 : 0);
        cmd.Parameters.AddWithValue("$dnsok", sample.DnsOk ? 1 : 0);
        cmd.Parameters.AddWithValue("$httpok", sample.HttpOk ? 1 : 0);
        await cmd.ExecuteNonQueryAsync();
    }

    internal static async Task InsertEvent(SqliteConnection c, SqliteTransaction tx, long? sessionId, NetworkEvent e)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO network_events(session_id,timestamp,category,severity,target,message,evidence) VALUES($s,$ts,$cat,$sev,$target,$msg,$ev)";
        // v2.8.0 (defect-archive item 26): a sessionless event (SessionId null —
        // everything the MultiTargetMonitor records, device-watch events,
        // dashboard/tool events) must store NULL: the column is nullable
        // with ON DELETE SET NULL precisely for sessionless rows. Binding a
        // placeholder id instead FK-fails against sessions(id).
        cmd.Parameters.AddWithValue("$s", sessionId.HasValue ? sessionId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$ts", e.Timestamp.ToString("O"));
        cmd.Parameters.AddWithValue("$cat", e.Category.ToString());
        cmd.Parameters.AddWithValue("$sev", e.Severity.ToString());
        cmd.Parameters.AddWithValue("$target", e.Target);
        cmd.Parameters.AddWithValue("$msg", e.Message);
        cmd.Parameters.AddWithValue("$ev", e.Evidence);
        await cmd.ExecuteNonQueryAsync();
    }

    internal static void AddNullable(SqliteCommand cmd, string name, double? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value.HasValue ? value.Value : DBNull.Value;
        cmd.Parameters.Add(p);
    }
}
