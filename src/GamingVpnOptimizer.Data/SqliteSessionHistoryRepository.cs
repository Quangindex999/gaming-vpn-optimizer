using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Data;

public sealed class SqliteSessionHistoryRepository : ISessionHistoryRepository
{
    private readonly SqliteDatabaseContext _db;

    public SqliteSessionHistoryRepository(SqliteDatabaseContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<ConnectionSession>> GetConnectionSessionsAsync(int limit = 200, CancellationToken ct = default)
    {
        var list = new List<ConnectionSession>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM connection_sessions ORDER BY started_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ConnectionSession
            {
                Id = r.GetString(0),
                ServerId = r.GetString(1),
                ServerName = r.GetString(2),
                Country = r.GetString(3),
                Protocol = (VpnProtocol)r.GetInt32(4),
                StartedUtc = DateTimeOffset.Parse(r.GetString(5)),
                EndedUtc = r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6)),
                AverageLatencyMs = r.IsDBNull(7) ? null : r.GetDouble(7),
                PacketLossPercent = r.IsDBNull(8) ? null : r.GetDouble(8),
                AssignedPublicIp = r.IsDBNull(9) ? null : r.GetString(9),
                EndReason = r.GetString(10)
            });
        }
        return list;
    }

    public async Task SaveConnectionSessionAsync(ConnectionSession session, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO connection_sessions
            (id, server_id, server_name, country, protocol, started_utc, ended_utc,
             average_latency_ms, packet_loss_percent, assigned_public_ip, end_reason)
            VALUES
            ($id, $sid, $sname, $country, $proto, $start, $end, $lat, $loss, $ip, $reason)
            ON CONFLICT(id) DO UPDATE SET
                ended_utc = excluded.ended_utc,
                average_latency_ms = excluded.average_latency_ms,
                packet_loss_percent = excluded.packet_loss_percent,
                assigned_public_ip = excluded.assigned_public_ip,
                end_reason = excluded.end_reason;
            """;
        cmd.Parameters.AddWithValue("$id", session.Id);
        cmd.Parameters.AddWithValue("$sid", session.ServerId);
        cmd.Parameters.AddWithValue("$sname", session.ServerName);
        cmd.Parameters.AddWithValue("$country", session.Country);
        cmd.Parameters.AddWithValue("$proto", (int)session.Protocol);
        cmd.Parameters.AddWithValue("$start", session.StartedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$end", session.EndedUtc.HasValue ? session.EndedUtc.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$lat", (object?)session.AverageLatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$loss", (object?)session.PacketLossPercent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ip", (object?)session.AssignedPublicIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$reason", session.EndReason);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> ReconcileStaleActiveSessionsAsync(string? activeSessionId, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        if (string.IsNullOrWhiteSpace(activeSessionId))
        {
            // Never fabricate a fake ended_utc; preserve NULL and classify as Interrupted
            cmd.CommandText = """
                UPDATE connection_sessions
                SET end_reason = 'Interrupted (App Terminated)'
                WHERE ended_utc IS NULL AND end_reason = 'Active';
                """;
        }
        else
        {
            cmd.CommandText = """
                UPDATE connection_sessions
                SET end_reason = 'Interrupted (App Terminated)'
                WHERE ended_utc IS NULL AND end_reason = 'Active' AND id <> $aid;
                """;
            cmd.Parameters.AddWithValue("$aid", activeSessionId);
        }
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task ClearConnectionSessionsAsync(CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM connection_sessions;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<StabilityTestResult>> GetStabilityTestsAsync(int limit = 100, CancellationToken ct = default)
    {
        var list = new List<StabilityTestResult>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM stability_tests ORDER BY started_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var timeline = JsonSerializer.Deserialize<List<StabilityTestPoint>>(r.GetString(15)) ?? new();
            list.Add(new StabilityTestResult
            {
                Id = r.GetString(0),
                Target = r.GetString(1),
                ServerId = r.IsDBNull(2) ? null : r.GetString(2),
                ServerName = r.IsDBNull(3) ? null : r.GetString(3),
                StartedUtc = DateTimeOffset.Parse(r.GetString(4)),
                CompletedUtc = DateTimeOffset.Parse(r.GetString(5)),
                DurationSeconds = r.GetInt32(6),
                TotalProbes = r.GetInt32(7),
                LostProbes = r.GetInt32(8),
                AveragePingMs = r.IsDBNull(9) ? null : r.GetDouble(9),
                PingFluctuationStdDevMs = r.IsDBNull(10) ? null : r.GetDouble(10),
                JitterMs = r.IsDBNull(11) ? null : r.GetDouble(11),
                DisconnectionEvents = r.GetInt32(12),
                AverageReconnectionSeconds = r.IsDBNull(13) ? null : r.GetDouble(13),
                StabilityScorePercent = r.GetDouble(14),
                Timeline = timeline
            });
        }
        return list;
    }

    public async Task SaveStabilityTestAsync(StabilityTestResult res, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO stability_tests
            (id, target, server_id, server_name, started_utc, completed_utc, duration_seconds,
             total_probes, lost_probes, average_ping_ms, ping_stddev_ms, jitter_ms,
             disconnection_events, avg_reconnection_sec, stability_score_percent, timeline_json)
            VALUES
            ($id, $target, $sid, $sname, $start, $end, $dur,
             $tot, $lost, $avg, $std, $jit, $disc, $rec, $score, $tl);
            """;
        cmd.Parameters.AddWithValue("$id", res.Id);
        cmd.Parameters.AddWithValue("$target", res.Target);
        cmd.Parameters.AddWithValue("$sid", (object?)res.ServerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sname", (object?)res.ServerName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$start", res.StartedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$end", res.CompletedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$dur", res.DurationSeconds);
        cmd.Parameters.AddWithValue("$tot", res.TotalProbes);
        cmd.Parameters.AddWithValue("$lost", res.LostProbes);
        cmd.Parameters.AddWithValue("$avg", (object?)res.AveragePingMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$std", (object?)res.PingFluctuationStdDevMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$jit", (object?)res.JitterMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$disc", res.DisconnectionEvents);
        cmd.Parameters.AddWithValue("$rec", (object?)res.AverageReconnectionSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$score", res.StabilityScorePercent);
        cmd.Parameters.AddWithValue("$tl", JsonSerializer.Serialize(res.Timeline));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<RobloxSessionRecord>> GetRobloxSessionsAsync(int limit = 100, CancellationToken ct = default)
    {
        var list = new List<RobloxSessionRecord>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM roblox_sessions ORDER BY started_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new RobloxSessionRecord
            {
                Id = r.GetString(0),
                StartedUtc = DateTimeOffset.Parse(r.GetString(1)),
                EndedUtc = r.IsDBNull(2) ? null : DateTimeOffset.Parse(r.GetString(2)),
                VpnServerName = r.IsDBNull(3) ? null : r.GetString(3),
                PublicIp = r.IsDBNull(4) ? null : r.GetString(4),
                AverageVpnLatencyMs = r.IsDBNull(5) ? null : r.GetDouble(5),
                AveragePacketLossPercent = r.IsDBNull(6) ? null : r.GetDouble(6),
                AnomalyAlertCount = r.GetInt32(7),
                Notes = r.GetString(8)
            });
        }
        return list;
    }

    public async Task SaveRobloxSessionAsync(RobloxSessionRecord session, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO roblox_sessions
            (id, started_utc, ended_utc, vpn_server_name, public_ip, avg_vpn_latency_ms,
             avg_packet_loss_percent, anomaly_alert_count, notes)
            VALUES ($id, $start, $end, $srv, $ip, $lat, $loss, $alerts, $notes);
            """;
        cmd.Parameters.AddWithValue("$id", session.Id);
        cmd.Parameters.AddWithValue("$start", session.StartedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$end", session.EndedUtc.HasValue ? session.EndedUtc.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$srv", (object?)session.VpnServerName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ip", (object?)session.PublicIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lat", (object?)session.AverageVpnLatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$loss", (object?)session.AveragePacketLossPercent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$alerts", session.AnomalyAlertCount);
        cmd.Parameters.AddWithValue("$notes", session.Notes);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ConnectionProfile>> GetProfilesAsync(CancellationToken ct = default)
    {
        var list = new List<ConnectionProfile>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM profiles ORDER BY is_built_in DESC, name ASC;";

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ConnectionProfile
            {
                Id = r.GetString(0),
                Name = r.GetString(1),
                Description = r.GetString(2),
                SelectionMode = (ServerSelectionMode)r.GetInt32(3),
                PreferredCountryCode = r.IsDBNull(4) ? null : r.GetString(4),
                PreferredProtocol = r.IsDBNull(5) ? null : (VpnProtocol)r.GetInt32(5),
                CustomDnsPrimary = r.IsDBNull(6) ? null : r.GetString(6),
                CustomDnsSecondary = r.IsDBNull(7) ? null : r.GetString(7),
                EnableAutoReconnect = r.GetInt32(8) == 1,
                EnableKillSwitch = r.GetInt32(9) == 1,
                EnableRobloxMode = r.GetInt32(10) == 1,
                MaxAcceptablePingMs = r.GetDouble(11),
                IsBuiltIn = r.GetInt32(12) == 1
            });
        }
        return list;
    }

    public async Task UpsertProfileAsync(ConnectionProfile p, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO profiles
            (id, name, description, selection_mode, preferred_country_code, preferred_protocol,
             custom_dns_primary, custom_dns_secondary, enable_auto_reconnect, enable_kill_switch,
             enable_roblox_mode, max_acceptable_ping_ms, is_built_in)
            VALUES ($id, $name, $desc, $mode, $cc, $proto, $d1, $d2, $ar, $ks, $rm, $mp, $bi);
            """;
        cmd.Parameters.AddWithValue("$id", p.Id);
        cmd.Parameters.AddWithValue("$name", p.Name);
        cmd.Parameters.AddWithValue("$desc", p.Description);
        cmd.Parameters.AddWithValue("$mode", (int)p.SelectionMode);
        cmd.Parameters.AddWithValue("$cc", (object?)p.PreferredCountryCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$proto", p.PreferredProtocol.HasValue ? (int)p.PreferredProtocol.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$d1", (object?)p.CustomDnsPrimary ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$d2", (object?)p.CustomDnsSecondary ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ar", p.EnableAutoReconnect ? 1 : 0);
        cmd.Parameters.AddWithValue("$ks", p.EnableKillSwitch ? 1 : 0);
        cmd.Parameters.AddWithValue("$rm", p.EnableRobloxMode ? 1 : 0);
        cmd.Parameters.AddWithValue("$mp", p.MaxAcceptablePingMs);
        cmd.Parameters.AddWithValue("$bi", p.IsBuiltIn ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteProfileAsync(string profileId, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM profiles WHERE id = $id AND is_built_in = 0;";
        cmd.Parameters.AddWithValue("$id", profileId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ProviderConfig>> GetProvidersAsync(CancellationToken ct = default)
    {
        var list = new List<ProviderConfig>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM providers ORDER BY name ASC;";

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ProviderConfig
            {
                Id = r.GetString(0),
                Name = r.GetString(1),
                ProviderType = r.GetString(2),
                ApiBaseUrl = r.GetString(3),
                ApiTokenSecretKey = r.IsDBNull(4) ? null : r.GetString(4),
                IsEnabled = r.GetInt32(5) == 1,
                LastSyncedUtc = r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6)),
                LastSyncMessage = r.IsDBNull(7) ? null : r.GetString(7)
            });
        }
        return list;
    }

    public async Task UpsertProviderAsync(ProviderConfig p, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO providers
            (id, name, provider_type, api_base_url, api_token_secret_key, is_enabled, last_synced_utc, last_sync_message)
            VALUES ($id, $name, $type, $url, $tok, $en, $sync, $msg);
            """;
        cmd.Parameters.AddWithValue("$id", p.Id);
        cmd.Parameters.AddWithValue("$name", p.Name);
        cmd.Parameters.AddWithValue("$type", p.ProviderType);
        cmd.Parameters.AddWithValue("$url", p.ApiBaseUrl);
        cmd.Parameters.AddWithValue("$tok", (object?)p.ApiTokenSecretKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$en", p.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$sync", p.LastSyncedUtc.HasValue ? p.LastSyncedUtc.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$msg", (object?)p.LastSyncMessage ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteProviderAsync(string providerId, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM providers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", providerId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

