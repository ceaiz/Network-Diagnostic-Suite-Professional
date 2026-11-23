using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;

namespace NetworkDiagnostic.Infrastructure.Repositories;

/// <summary>Writes measurement batches from the diagnostics and monitoring engines into SQLite.</summary>
public sealed class MeasurementWriter : IMeasurementPersistence
{
    private readonly IDatabase _db;
    private readonly JsonSerializerOptions _json = new();
    // v2.4.0 (Phase 0, CA1869): one cached options instance for topology
    // snapshots instead of allocating a new one per save/load.
    private static readonly JsonSerializerOptions TopologyJsonOptions = new()
    { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public MeasurementWriter(IDatabase db) => _db = db;

    public async Task SavePingAsync(long sessionId, PingResult ping)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        await SessionRepository.InsertPing(c, tx, sessionId, ping);
        tx.Commit();
    }

    public async Task SaveDnsAsync(long sessionId, DnsAnswer dns)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        await SessionRepository.InsertDns(c, tx, sessionId, dns);
        tx.Commit();
    }

    public async Task SaveTraceAsync(long sessionId, TracerouteResult trace)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        foreach (var hop in trace.Hops)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO traceroute_hops(session_id,target,hop,address,hostname,rtt_ms,timed_out,family,created_at) VALUES($s,$t,$h,$a,$hn,$rtt,$to,$fam,$c)";
            cmd.Parameters.AddWithValue("$s", sessionId);
            cmd.Parameters.AddWithValue("$t", trace.Target);
            cmd.Parameters.AddWithValue("$h", hop.Hop);
            cmd.Parameters.AddWithValue("$a", (object?)hop.Address ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$hn", (object?)hop.Hostname ?? DBNull.Value);
            SessionRepository.AddNullable(cmd, "$rtt", hop.RttMs);
            cmd.Parameters.AddWithValue("$to", hop.TimedOut ? 1 : 0);
            cmd.Parameters.AddWithValue("$fam", trace.Family);
            cmd.Parameters.AddWithValue("$c", trace.CreatedAt.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        tx.Commit();
    }

    public async Task SaveHttpAsync(long sessionId, HttpProbeResultModel http)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO http_results(session_id,url,success,status_code,dns_ms,tcp_ms,tls_ms,ttfb_ms,total_ms,bytes,tls_version,cert_subject,cert_issuer,cert_expires,error,created_at) VALUES($s,$u,$ok,$sc,$dns,$tcp,$tls,$ttfb,$total,$bytes,$tlsv,$sub,$iss,$exp,$err,$c)";
        cmd.Parameters.AddWithValue("$s", sessionId);
        cmd.Parameters.AddWithValue("$u", http.Url);
        cmd.Parameters.AddWithValue("$ok", http.Success ? 1 : 0);
        if (http.StatusCode.HasValue) cmd.Parameters.AddWithValue("$sc", http.StatusCode.Value); else cmd.Parameters.AddWithValue("$sc", DBNull.Value);
        cmd.Parameters.AddWithValue("$dns", http.DnsMs);
        cmd.Parameters.AddWithValue("$tcp", http.TcpMs);
        cmd.Parameters.AddWithValue("$tls", http.TlsMs);
        cmd.Parameters.AddWithValue("$ttfb", http.TtfbMs);
        cmd.Parameters.AddWithValue("$total", http.TotalMs);
        cmd.Parameters.AddWithValue("$bytes", http.ResponseBytes);
        cmd.Parameters.AddWithValue("$tlsv", (object?)http.TlsVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sub", (object?)http.CertificateSubject ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$iss", (object?)http.CertificateIssuer ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$exp", http.CertificateExpires.HasValue ? http.CertificateExpires.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$err", (object?)http.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c", http.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SavePortsAsync(long sessionId, IEnumerable<PortCheckResult> ports)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        foreach (var port in ports)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO port_results(session_id,host,port,state,service,elapsed_ms,error,created_at) VALUES($s,$h,$p,$st,$sv,$e,$err,$c)";
            cmd.Parameters.AddWithValue("$s", sessionId);
            cmd.Parameters.AddWithValue("$h", port.Host);
            cmd.Parameters.AddWithValue("$p", port.Port);
            cmd.Parameters.AddWithValue("$st", port.State.ToString());
            cmd.Parameters.AddWithValue("$sv", port.Service);
            cmd.Parameters.AddWithValue("$e", port.ElapsedMs);
            cmd.Parameters.AddWithValue("$err", (object?)port.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$c", port.CreatedAt.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        tx.Commit();
    }

    public async Task SaveLanHostsAsync(long sessionId, IEnumerable<LanHost> hosts)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        foreach (var host in hosts)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO lan_hosts(session_id,address,hostname,mac_address,vendor,latency_ms,responded,created_at) VALUES($s,$a,$h,$m,$v,$l,$r,$c)";
            cmd.Parameters.AddWithValue("$s", sessionId);
            cmd.Parameters.AddWithValue("$a", host.Address);
            cmd.Parameters.AddWithValue("$h", (object?)host.Hostname ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$m", (object?)host.MacAddress ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$v", (object?)host.Vendor ?? DBNull.Value);
            SessionRepository.AddNullable(cmd, "$l", host.LatencyMs);
            cmd.Parameters.AddWithValue("$r", host.Responded ? 1 : 0);
            cmd.Parameters.AddWithValue("$c", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        tx.Commit();
    }

    public async Task SaveBandwidthAsync(long sessionId, BandwidthResultModel bw)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO bandwidth_results(session_id,download_mbps,upload_mbps,download_seconds,upload_seconds,download_bytes,upload_bytes,stability,endpoint,error,created_at) VALUES($s,$d,$u,$ds,$us,$db,$ub,$st,$ep,$err,$c)";
        cmd.Parameters.AddWithValue("$s", sessionId);
        if (bw.DownloadMbps.HasValue) cmd.Parameters.AddWithValue("$d", bw.DownloadMbps.Value); else cmd.Parameters.AddWithValue("$d", DBNull.Value);
        if (bw.UploadMbps.HasValue) cmd.Parameters.AddWithValue("$u", bw.UploadMbps.Value); else cmd.Parameters.AddWithValue("$u", DBNull.Value);
        cmd.Parameters.AddWithValue("$ds", bw.DownloadSeconds);
        cmd.Parameters.AddWithValue("$us", bw.UploadSeconds);
        cmd.Parameters.AddWithValue("$db", bw.DownloadBytes);
        cmd.Parameters.AddWithValue("$ub", bw.UploadBytes);
        if (bw.StabilityPercent.HasValue) cmd.Parameters.AddWithValue("$st", bw.StabilityPercent.Value); else cmd.Parameters.AddWithValue("$st", DBNull.Value);
        cmd.Parameters.AddWithValue("$ep", bw.Endpoint);
        cmd.Parameters.AddWithValue("$err", (object?)bw.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c", bw.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SaveMtuAsync(long sessionId, PathMtuResultModel mtu)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO mtu_results(session_id,target,estimated_mtu,tested_probes,success,detail,created_at) VALUES($s,$t,$m,$p,$ok,$d,$c)";
        cmd.Parameters.AddWithValue("$s", sessionId);
        cmd.Parameters.AddWithValue("$t", mtu.Target);
        if (mtu.EstimatedMtu.HasValue) cmd.Parameters.AddWithValue("$m", mtu.EstimatedMtu.Value); else cmd.Parameters.AddWithValue("$m", DBNull.Value);
        cmd.Parameters.AddWithValue("$p", mtu.TestedProbes);
        cmd.Parameters.AddWithValue("$ok", mtu.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$d", mtu.Detail);
        cmd.Parameters.AddWithValue("$c", mtu.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample)
        => await SaveSamplesAsync(sessionId, [sample]);

    public async Task SaveSamplesAsync(long sessionId, IEnumerable<MonitorSampleModel> samples)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        foreach (var sample in samples)
            await SessionRepository.InsertSample(c, tx, sessionId, sample);
        tx.Commit();
    }

    public async Task SaveInventoryAsync(long sessionId, NetworkInventory inventory)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO inventory_snapshots(session_id,payload,created_at) VALUES($s,$p,$c)";
        cmd.Parameters.AddWithValue("$s", sessionId);
        cmd.Parameters.AddWithValue("$p", JsonSerializer.Serialize(inventory, _json));
        cmd.Parameters.AddWithValue("$c", inventory.CapturedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    // ── Topology snapshots (v2.2.0, migration v4) ──────────────────────────
    // graph_json stores the serialized Domain TopologyGraph (the real model);
    // taken_utc is its own column, so callers rebuild an Analytics
    // TopologySnapshot as new TopologySnapshot(graph, takenUtc) without this
    // project needing a reference to Analytics.

    public async Task<long> SaveTopologySnapshotAsync(TopologyGraph graph, DateTimeOffset takenUtc)
    {
        return await SaveTopologySnapshotAsync(takenUtc, JsonSerializer.Serialize(graph, TopologyJsonOptions));
    }

    public async Task<long> SaveTopologySnapshotAsync(DateTimeOffset takenUtc, string graphJson)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO topology_snapshots(taken_utc,graph_json) VALUES($t,$g); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$t", takenUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$g", graphJson);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    public async Task<TopologySnapshotRecord?> LoadLatestTopologySnapshotAsync()
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,taken_utc,graph_json FROM topology_snapshots ORDER BY taken_utc DESC, id DESC LIMIT 1";
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new TopologySnapshotRecord(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture), r.GetString(2));
    }

    public async Task<TopologySnapshotRecord?> LoadTopologySnapshotAsync(long id)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,taken_utc,graph_json FROM topology_snapshots WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new TopologySnapshotRecord(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture), r.GetString(2));
    }
}

/// <summary>One row of topology_snapshots (v2.2.0).</summary>
public sealed record TopologySnapshotRecord(long Id, DateTimeOffset TakenUtc, string GraphJson)
{
    private static readonly JsonSerializerOptions TopologyJsonOptions = new()
    { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public TopologyGraph? DeserializeGraph()
    {
        return JsonSerializer.Deserialize<TopologyGraph>(GraphJson, TopologyJsonOptions);
    }
}

/// <summary>Persists and broadcasts network events.</summary>
public sealed class EventRepository : IEventRecorder
{
    private readonly IDatabase _db;
    public event EventHandler<NetworkEvent>? EventRecorded;

    public EventRepository(IDatabase db) => _db = db;

    public async Task RecordAsync(NetworkEvent e)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        await SessionRepository.InsertEvent(c, tx, e.SessionId ?? 0, e);
        tx.Commit();
        EventRecorded?.Invoke(this, e);
    }

    public async Task<IReadOnlyList<NetworkEvent>> QueryAsync(DateTimeOffset? from, DateTimeOffset? to,
        string? severity, string? category, string? searchText, int limit = 500)
    {
        var events = new List<NetworkEvent>();
        var sb = new StringBuilder("SELECT timestamp,category,severity,target,message,evidence,session_id FROM network_events WHERE 1=1");
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        if (from.HasValue) { sb.Append(" AND timestamp>=$from"); cmd.Parameters.AddWithValue("$from", from.Value.ToString("O")); }
        if (to.HasValue) { sb.Append(" AND timestamp<=$to"); cmd.Parameters.AddWithValue("$to", to.Value.ToString("O")); }
        if (!string.IsNullOrEmpty(severity)) { sb.Append(" AND severity=$sev"); cmd.Parameters.AddWithValue("$sev", severity); }
        if (!string.IsNullOrEmpty(category)) { sb.Append(" AND category=$cat"); cmd.Parameters.AddWithValue("$cat", category); }
        if (!string.IsNullOrEmpty(searchText))
        { sb.Append(" AND (message LIKE $q OR target LIKE $q OR evidence LIKE $q)"); cmd.Parameters.AddWithValue("$q", $"%{searchText}%"); }
        sb.Append(" ORDER BY timestamp DESC LIMIT $l");
        cmd.Parameters.AddWithValue("$l", limit);
        cmd.CommandText = sb.ToString();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            events.Add(new NetworkEvent(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture),
                Enum.TryParse<EventCategory>(r.GetString(1), out var cat) ? cat : EventCategory.System,
                Enum.TryParse<EventSeverity>(r.GetString(2), out var sev) ? sev : EventSeverity.Informational,
                r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6)));
        return events;
    }
}

public sealed class SettingsRepository
{
    private readonly IDatabase _db;
    public SettingsRepository(IDatabase db) => _db = db;

    public async Task SetAsync(string key, string value)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO app_settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<string?> GetAsync(string key)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_settings WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return await cmd.ExecuteScalarAsync() as string;
    }
}
