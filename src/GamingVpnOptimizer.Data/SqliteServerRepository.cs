using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using Microsoft.Data.Sqlite;

namespace GamingVpnOptimizer.Data;

public sealed class SqliteServerRepository : IServerRepository
{
    private readonly SqliteDatabaseContext _db;

    public SqliteServerRepository(SqliteDatabaseContext db)
    {
        _db = db;
    }

    public Task InitializeAsync(CancellationToken ct = default) => _db.InitializeSchemaAsync(ct);

    public async Task<IReadOnlyList<VpnServer>> GetAllAsync(CancellationToken ct = default)
    {
        var list = new List<VpnServer>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM servers ORDER BY is_favorite DESC, country ASC, name ASC;";

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadServer(reader));
        }
        return list;
    }

    public async Task<VpnServer?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM servers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadServer(reader) : null;
    }

    public async Task UpsertAsync(VpnServer server, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO servers
            (id, name, country_code, country, city, protocol, endpoint_address, endpoint_port,
             provider_name, provider_server_id, config_secret_key, auth_secret_key, is_favorite,
             is_enabled, server_load_percent, connection_status_text, last_metrics_json, created_utc)
            VALUES
            ($id, $name, $cc, $country, $city, $proto, $addr, $port,
             $prov, $provId, $cfgKey, $authKey, $fav,
             $enabled, $load, $status, $metrics, $created)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                country_code = excluded.country_code,
                country = excluded.country,
                city = excluded.city,
                protocol = excluded.protocol,
                endpoint_address = excluded.endpoint_address,
                endpoint_port = excluded.endpoint_port,
                provider_name = excluded.provider_name,
                provider_server_id = excluded.provider_server_id,
                config_secret_key = excluded.config_secret_key,
                auth_secret_key = excluded.auth_secret_key,
                is_favorite = excluded.is_favorite,
                is_enabled = excluded.is_enabled,
                server_load_percent = excluded.server_load_percent,
                connection_status_text = excluded.connection_status_text,
                last_metrics_json = excluded.last_metrics_json;
            """;

        cmd.Parameters.AddWithValue("$id", server.Id);
        cmd.Parameters.AddWithValue("$name", server.Name);
        cmd.Parameters.AddWithValue("$cc", server.CountryCode);
        cmd.Parameters.AddWithValue("$country", server.Country);
        cmd.Parameters.AddWithValue("$city", server.City);
        cmd.Parameters.AddWithValue("$proto", (int)server.Protocol);
        cmd.Parameters.AddWithValue("$addr", server.EndpointAddress);
        cmd.Parameters.AddWithValue("$port", server.EndpointPort);
        cmd.Parameters.AddWithValue("$prov", server.ProviderName);
        cmd.Parameters.AddWithValue("$provId", (object?)server.ProviderServerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cfgKey", (object?)server.ConfigSecretKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$authKey", (object?)server.AuthSecretKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fav", server.IsFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$enabled", server.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$load", (object?)server.ServerLoadPercent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", server.ConnectionStatusText);
        cmd.Parameters.AddWithValue("$metrics", server.LastMetrics is null ? DBNull.Value : JsonSerializer.Serialize(server.LastMetrics));
        cmd.Parameters.AddWithValue("$created", server.CreatedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM servers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateMetricsAsync(string serverId, ServerMetrics metrics, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE servers
            SET last_metrics_json = $metrics,
                server_load_percent = COALESCE($load, server_load_percent)
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", serverId);
        cmd.Parameters.AddWithValue("$metrics", JsonSerializer.Serialize(metrics));
        cmd.Parameters.AddWithValue("$load", (object?)metrics.ServerLoadPercent ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetFavoriteAsync(string serverId, bool isFavorite, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE servers SET is_favorite = $fav WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", serverId);
        cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static VpnServer ReadServer(SqliteDataReader r)
    {
        string? metricsJson = r.IsDBNull(16) ? null : r.GetString(16);
        ServerMetrics? metrics = null;
        if (!string.IsNullOrWhiteSpace(metricsJson))
        {
            try { metrics = JsonSerializer.Deserialize<ServerMetrics>(metricsJson); } catch { }
        }

        return new VpnServer
        {
            Id = r.GetString(0),
            Name = r.GetString(1),
            CountryCode = r.GetString(2),
            Country = r.GetString(3),
            City = r.GetString(4),
            Protocol = (VpnProtocol)r.GetInt32(5),
            EndpointAddress = r.GetString(6),
            EndpointPort = r.GetInt32(7),
            ProviderName = r.GetString(8),
            ProviderServerId = r.IsDBNull(9) ? null : r.GetString(9),
            ConfigSecretKey = r.IsDBNull(10) ? null : r.GetString(10),
            AuthSecretKey = r.IsDBNull(11) ? null : r.GetString(11),
            IsFavorite = r.GetInt32(12) == 1,
            IsEnabled = r.GetInt32(13) == 1,
            ServerLoadPercent = r.IsDBNull(14) ? null : r.GetDouble(14),
            ConnectionStatusText = r.GetString(15),
            LastMetrics = metrics,
            CreatedUtc = DateTimeOffset.TryParse(r.GetString(17), out var dt) ? dt : DateTimeOffset.UtcNow
        };
    }
}

