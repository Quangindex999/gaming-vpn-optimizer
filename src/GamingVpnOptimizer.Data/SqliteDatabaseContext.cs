using Microsoft.Data.Sqlite;

namespace GamingVpnOptimizer.Data;

public sealed class SqliteDatabaseContext
{
    public string ConnectionString { get; }

    public SqliteDatabaseContext(AppPaths paths)
    {
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
    }

    public SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public async Task InitializeSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(ConnectionString);
        await conn.OpenAsync(ct);

        string sql = """
            PRAGMA journal_mode=WAL;

            CREATE TABLE IF NOT EXISTS servers (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                country_code TEXT NOT NULL,
                country TEXT NOT NULL,
                city TEXT NOT NULL,
                protocol INTEGER NOT NULL,
                endpoint_address TEXT NOT NULL,
                endpoint_port INTEGER NOT NULL,
                provider_name TEXT NOT NULL,
                provider_server_id TEXT NULL,
                config_secret_key TEXT NULL,
                auth_secret_key TEXT NULL,
                is_favorite INTEGER NOT NULL DEFAULT 0,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                server_load_percent REAL NULL,
                connection_status_text TEXT NOT NULL DEFAULT 'Idle',
                last_metrics_json TEXT NULL,
                created_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS connection_sessions (
                id TEXT PRIMARY KEY,
                server_id TEXT NOT NULL,
                server_name TEXT NOT NULL,
                country TEXT NOT NULL,
                protocol INTEGER NOT NULL,
                started_utc TEXT NOT NULL,
                ended_utc TEXT NULL,
                average_latency_ms REAL NULL,
                packet_loss_percent REAL NULL,
                assigned_public_ip TEXT NULL,
                end_reason TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS stability_tests (
                id TEXT PRIMARY KEY,
                target TEXT NOT NULL,
                server_id TEXT NULL,
                server_name TEXT NULL,
                started_utc TEXT NOT NULL,
                completed_utc TEXT NOT NULL,
                duration_seconds INTEGER NOT NULL,
                total_probes INTEGER NOT NULL,
                lost_probes INTEGER NOT NULL,
                average_ping_ms REAL NULL,
                ping_stddev_ms REAL NULL,
                jitter_ms REAL NULL,
                disconnection_events INTEGER NOT NULL,
                avg_reconnection_sec REAL NULL,
                stability_score_percent REAL NOT NULL,
                timeline_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS roblox_sessions (
                id TEXT PRIMARY KEY,
                started_utc TEXT NOT NULL,
                ended_utc TEXT NULL,
                vpn_server_name TEXT NULL,
                public_ip TEXT NULL,
                avg_vpn_latency_ms REAL NULL,
                avg_packet_loss_percent REAL NULL,
                anomaly_alert_count INTEGER NOT NULL,
                notes TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS region_accessibility (
                country_code TEXT PRIMARY KEY,
                country_name TEXT NOT NULL,
                accessibility_status INTEGER NOT NULL,
                last_checked_utc TEXT NULL,
                verification_source TEXT NOT NULL,
                notes TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS profiles (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                description TEXT NOT NULL,
                selection_mode INTEGER NOT NULL,
                preferred_country_code TEXT NULL,
                preferred_protocol INTEGER NULL,
                custom_dns_primary TEXT NULL,
                custom_dns_secondary TEXT NULL,
                enable_auto_reconnect INTEGER NOT NULL,
                enable_kill_switch INTEGER NOT NULL,
                enable_roblox_mode INTEGER NOT NULL,
                max_acceptable_ping_ms REAL NOT NULL,
                is_built_in INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS providers (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                provider_type TEXT NOT NULL,
                api_base_url TEXT NOT NULL,
                api_token_secret_key TEXT NULL,
                is_enabled INTEGER NOT NULL,
                last_synced_utc TEXT NULL,
                last_sync_message TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS optimization_backups (
                optimization_id TEXT PRIMARY KEY,
                original_value_json TEXT NOT NULL,
                saved_at_utc TEXT NOT NULL
            );
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);

        await SeedDefaultProfilesAsync(conn, ct);
        await SeedDefaultDynamicRegionDatabaseAsync(conn, ct);
    }

    private static async Task SeedDefaultProfilesAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM profiles;";
        long count = (long)(await countCmd.ExecuteScalarAsync(ct) ?? 0L);
        if (count > 0)
            return;

        var profiles = new[]
        {
            ("profile-roblox", "Roblox Gaming", "Auto Lowest Ping with WireGuard preference, Auto Reconnect, and Roblox Mode monitoring.", 0, (string?)null, (int?)0, "1.1.1.1", "1.0.0.1", 1, 0, 1, 120.0, 1),
            ("profile-lowlat", "Low Latency", "Strict Auto Lowest Ping threshold (<= 90ms) for competitive gaming.", 0, (string?)null, (int?)0, "1.1.1.1", "8.8.8.8", 1, 0, 0, 90.0, 1),
            ("profile-browse", "General Browsing", "Balanced Smart Score server selection with standard stability.", 1, (string?)null, (int?)null, (string?)null, (string?)null, 1, 0, 0, 220.0, 1),
            ("profile-privacy", "Privacy Mode", "Smart selection with Kill Switch enabled and Quad9 DNS.", 1, (string?)null, (int?)0, "9.9.9.9", "149.112.112.112", 1, 1, 0, 200.0, 1)
        };

        foreach (var p in profiles)
        {
            await using var ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT OR IGNORE INTO profiles
                (id, name, description, selection_mode, preferred_country_code, preferred_protocol,
                 custom_dns_primary, custom_dns_secondary, enable_auto_reconnect, enable_kill_switch,
                 enable_roblox_mode, max_acceptable_ping_ms, is_built_in)
                VALUES ($id, $name, $desc, $mode, $cc, $proto, $dns1, $dns2, $ar, $ks, $rm, $maxp, $bi);
                """;
            ins.Parameters.AddWithValue("$id", p.Item1);
            ins.Parameters.AddWithValue("$name", p.Item2);
            ins.Parameters.AddWithValue("$desc", p.Item3);
            ins.Parameters.AddWithValue("$mode", p.Item4);
            ins.Parameters.AddWithValue("$cc", (object?)p.Item5 ?? DBNull.Value);
            ins.Parameters.AddWithValue("$proto", (object?)p.Item6 ?? DBNull.Value);
            ins.Parameters.AddWithValue("$dns1", (object?)p.Item7 ?? DBNull.Value);
            ins.Parameters.AddWithValue("$dns2", (object?)p.Item8 ?? DBNull.Value);
            ins.Parameters.AddWithValue("$ar", p.Item9);
            ins.Parameters.AddWithValue("$ks", p.Item10);
            ins.Parameters.AddWithValue("$rm", p.Item11);
            ins.Parameters.AddWithValue("$maxp", p.Item12);
            ins.Parameters.AddWithValue("$bi", p.Item13);
            await ins.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task SeedDefaultDynamicRegionDatabaseAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM region_accessibility;";
        long count = (long)(await countCmd.ExecuteScalarAsync(ct) ?? 0L);
        if (count > 0)
            return;

        // Every region starts as Unverified (status = 0). No region is hardcoded as Restricted without evidence.
        // Hong Kong (HK) is explicitly managed as an independent region.
        var regions = new (string Code, string Name, string Notes)[]
        {
            ("VN", "Vietnam", "Priority Southeast Asia region. Update status after verified local or external check."),
            ("SG", "Singapore", "Priority Asia-Pacific hub. Low typical routing distance from Vietnam; measure live latency."),
            ("TH", "Thailand", "Priority Southeast Asia region."),
            ("MY", "Malaysia", "Priority Southeast Asia region."),
            ("HK", "Hong Kong", "Managed independently as a distinct region (HK). Update status with verified evidence."),
            ("TW", "Taiwan", "Priority East Asia region."),
            ("JP", "Japan", "Priority East Asia region."),
            ("KR", "South Korea", "Priority East Asia region."),
            ("PH", "Philippines", "Priority Southeast Asia region."),
            ("ID", "Indonesia", "Southeast Asia region."),
            ("AU", "Australia", "Oceania region."),
            ("US", "United States", "North America region.")
        };

        foreach (var (code, name, notes) in regions)
        {
            await using var ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT OR IGNORE INTO region_accessibility
                (country_code, country_name, accessibility_status, last_checked_utc, verification_source, notes)
                VALUES ($cc, $name, 0, NULL, 'Unverified (Dynamic Local DB)', $notes);
                """;
            ins.Parameters.AddWithValue("$cc", code);
            ins.Parameters.AddWithValue("$name", name);
            ins.Parameters.AddWithValue("$notes", notes);
            await ins.ExecuteNonQueryAsync(ct);
        }
    }
}
