namespace NetworkDiagnostic.Infrastructure.Database;

public sealed record Migration(int Version, string Statements);

public static class Migrations
{
    public static readonly IReadOnlyList<Migration> All =
    [
        new(1, """
        CREATE TABLE IF NOT EXISTS sessions(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            type TEXT NOT NULL,
            started_at TEXT NOT NULL,
            ended_at TEXT,
            notes TEXT,
            quality_score INTEGER);
        ---
        CREATE TABLE IF NOT EXISTS ping_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            target TEXT NOT NULL,
            sent INTEGER, received INTEGER, loss_percent REAL,
            min_ms REAL, max_ms REAL, avg_ms REAL, median_ms REAL, jitter_ms REAL, stddev_ms REAL, family TEXT,
            created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS ping_packets(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            ping_result_id INTEGER NOT NULL REFERENCES ping_results(id) ON DELETE CASCADE,
            sequence INTEGER, success INTEGER, rtt_ms REAL, status TEXT, timestamp TEXT);
        ---
        CREATE TABLE IF NOT EXISTS dns_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            name TEXT, record_type TEXT, resolver TEXT, success INTEGER,
            elapsed_ms REAL, answers TEXT, error TEXT, created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS traceroute_hops(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            target TEXT, hop INTEGER, address TEXT, hostname TEXT, rtt_ms REAL, timed_out INTEGER, family TEXT,
            created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS http_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            url TEXT, success INTEGER, status_code INTEGER, dns_ms REAL, tcp_ms REAL, tls_ms REAL, ttfb_ms REAL,
            total_ms REAL, bytes INTEGER, tls_version TEXT, cert_subject TEXT, cert_issuer TEXT, cert_expires TEXT,
            error TEXT, created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS port_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            host TEXT, port INTEGER, state TEXT, service TEXT, elapsed_ms REAL, error TEXT, created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS lan_hosts(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            address TEXT, hostname TEXT, mac_address TEXT, vendor TEXT, latency_ms REAL, responded INTEGER,
            created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS bandwidth_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            download_mbps REAL, upload_mbps REAL, download_seconds REAL, upload_seconds REAL,
            download_bytes INTEGER, upload_bytes INTEGER, stability REAL, endpoint TEXT, error TEXT,
            created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS mtu_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            target TEXT, estimated_mtu INTEGER, tested_probes INTEGER, success INTEGER, detail TEXT,
            created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS monitor_samples(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            timestamp TEXT NOT NULL, gateway_ms REAL, internet_ms REAL, loss_percent REAL, jitter_ms REAL,
            dns_ms REAL, http_ms REAL, gateway_up INTEGER, internet_up INTEGER, dns_ok INTEGER, http_ok INTEGER);
        ---
        CREATE TABLE IF NOT EXISTS network_events(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER REFERENCES sessions(id) ON DELETE SET NULL,
            timestamp TEXT NOT NULL, category TEXT, severity TEXT, target TEXT, message TEXT, evidence TEXT);
        ---
        CREATE TABLE IF NOT EXISTS inventory_snapshots(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            payload TEXT NOT NULL, created_at TEXT NOT NULL);
        ---
        CREATE TABLE IF NOT EXISTS app_settings(key TEXT PRIMARY KEY, value TEXT);
        ---
        CREATE INDEX IF NOT EXISTS idx_events_ts ON network_events(timestamp);
        ---
        CREATE INDEX IF NOT EXISTS idx_samples_ts ON monitor_samples(timestamp);
        ---
        CREATE INDEX IF NOT EXISTS idx_ping_session ON ping_results(session_id);
        """),
        new(2, """
        CREATE INDEX IF NOT EXISTS idx_sessions_started ON sessions(started_at);
        ---
        CREATE INDEX IF NOT EXISTS idx_dns_session ON dns_results(session_id);
        ---
        ALTER TABLE ping_packets ADD COLUMN address TEXT;
        """),
        new(3, """
        CREATE TABLE IF NOT EXISTS speedtest_results(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            timestamp_utc TEXT NOT NULL,
            download_mbps REAL, upload_mbps REAL, latency_ms REAL,
            server_url TEXT, error TEXT);
        ---
        CREATE INDEX IF NOT EXISTS idx_speedtest_ts ON speedtest_results(timestamp_utc);
        ---
        CREATE INDEX IF NOT EXISTS idx_ping_created ON ping_results(created_at);
        ---
        CREATE INDEX IF NOT EXISTS idx_ping_target_created ON ping_results(target, created_at);
        """),
        new(4, """
        CREATE TABLE IF NOT EXISTS topology_snapshots(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            taken_utc TEXT NOT NULL,
            graph_json TEXT NOT NULL);
        ---
        CREATE INDEX IF NOT EXISTS idx_topology_snapshots_taken ON topology_snapshots(taken_utc);
        """),
        // v2.8.0 (item 6 follow-through): per-target latency samples for the
        // multi-target monitor. Deliberately sessionless (the monitor owns
        // no session — the same reason its events record a NULL session_id):
        // NO foreign key to sessions, so a sample can never FK-fault the
        // way sessionless events did before the item 6 fix. Target identity
        // is the (name, host) pair the grid rows use.
        new(5, """
        CREATE TABLE IF NOT EXISTS multi_target_samples(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            target_name TEXT NOT NULL,
            host TEXT NOT NULL,
            timestamp TEXT NOT NULL,
            latency_ms REAL,
            reachable INTEGER NOT NULL);
        ---
        CREATE INDEX IF NOT EXISTS idx_mt_samples_target_ts ON multi_target_samples(target_name, host, timestamp);
        ---
        CREATE INDEX IF NOT EXISTS idx_mt_samples_ts ON multi_target_samples(timestamp);
        """)
    ];
}
