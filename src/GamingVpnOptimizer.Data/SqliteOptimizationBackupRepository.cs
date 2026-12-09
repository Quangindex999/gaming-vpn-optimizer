using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Data;

public sealed class SqliteOptimizationBackupRepository : IOptimizationBackupRepository
{
    private readonly SqliteDatabaseContext _db;

    public SqliteOptimizationBackupRepository(SqliteDatabaseContext db)
    {
        _db = db;
    }

    public async Task<OptimizationBackupRecord?> GetBackupAsync(string optimizationId, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT optimization_id, original_value_json, saved_at_utc FROM optimization_backups WHERE optimization_id = $id;";
        cmd.Parameters.AddWithValue("$id", optimizationId);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return null;

        return new OptimizationBackupRecord
        {
            OptimizationId = r.GetString(0),
            OriginalValueJson = r.GetString(1),
            SavedAtUtc = DateTimeOffset.Parse(r.GetString(2))
        };
    }

    public async Task<IReadOnlyList<OptimizationBackupRecord>> GetAllBackupsAsync(CancellationToken ct = default)
    {
        var list = new List<OptimizationBackupRecord>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT optimization_id, original_value_json, saved_at_utc FROM optimization_backups;";

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new OptimizationBackupRecord
            {
                OptimizationId = r.GetString(0),
                OriginalValueJson = r.GetString(1),
                SavedAtUtc = DateTimeOffset.Parse(r.GetString(2))
            });
        }
        return list;
    }

    public async Task SaveBackupAsync(OptimizationBackupRecord record, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO optimization_backups (optimization_id, original_value_json, saved_at_utc)
            VALUES ($id, $val, $dt);
            """;
        // INSERT OR IGNORE preserves the true original pre-optimization state across repeated applies
        cmd.Parameters.AddWithValue("$id", record.OptimizationId);
        cmd.Parameters.AddWithValue("$val", record.OriginalValueJson);
        cmd.Parameters.AddWithValue("$dt", record.SavedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteBackupAsync(string optimizationId, CancellationToken ct = default)
    {
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM optimization_backups WHERE optimization_id = $id;";
        cmd.Parameters.AddWithValue("$id", optimizationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

