using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Data;

public sealed class SqliteRegionDatabaseRepository : IRegionDatabaseRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly SqliteDatabaseContext _db;

    public SqliteRegionDatabaseRepository(SqliteDatabaseContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<RegionAccessibilityRecord>> GetAllAsync(CancellationToken ct = default)
    {
        var list = new List<RegionAccessibilityRecord>();
        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM region_accessibility ORDER BY country_name ASC;";

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new RegionAccessibilityRecord
            {
                CountryCode = r.GetString(0),
                CountryName = r.GetString(1),
                AccessibilityStatus = (RegionAccessStatus)r.GetInt32(2),
                LastCheckedUtc = r.IsDBNull(3) ? null : DateTimeOffset.Parse(r.GetString(3)),
                VerificationSource = r.GetString(4),
                Notes = r.GetString(5)
            });
        }
        return list;
    }

    public async Task UpsertAsync(RegionAccessibilityRecord record, CancellationToken ct = default)
    {
        string code = record.CountryCode.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("CountryCode is required.", nameof(record));

        await using var conn = _db.CreateConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO region_accessibility
            (country_code, country_name, accessibility_status, last_checked_utc, verification_source, notes)
            VALUES ($cc, $name, $status, $checked, $source, $notes)
            ON CONFLICT(country_code) DO UPDATE SET
                country_name = excluded.country_name,
                accessibility_status = excluded.accessibility_status,
                last_checked_utc = excluded.last_checked_utc,
                verification_source = excluded.verification_source,
                notes = excluded.notes;
            """;
        cmd.Parameters.AddWithValue("$cc", code);
        cmd.Parameters.AddWithValue("$name", record.CountryName.Trim());
        cmd.Parameters.AddWithValue("$status", (int)record.AccessibilityStatus);
        cmd.Parameters.AddWithValue("$checked", record.LastCheckedUtc.HasValue ? record.LastCheckedUtc.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$source", record.VerificationSource);
        cmd.Parameters.AddWithValue("$notes", record.Notes);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task BulkUpsertAsync(IEnumerable<RegionAccessibilityRecord> records, CancellationToken ct = default)
    {
        foreach (var rec in records)
        {
            await UpsertAsync(rec, ct);
        }
    }

    public async Task<string> ExportJsonAsync(CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct);
        return JsonSerializer.Serialize(all, JsonOptions);
    }

    public async Task<int> ImportJsonAsync(string json, CancellationToken ct = default)
    {
        var parsed = JsonSerializer.Deserialize<List<RegionAccessibilityRecord>>(json, JsonOptions);
        if (parsed is null || parsed.Count == 0)
            return 0;

        int count = 0;
        foreach (var rec in parsed)
        {
            if (string.IsNullOrWhiteSpace(rec.CountryCode) || string.IsNullOrWhiteSpace(rec.CountryName))
                continue;
            await UpsertAsync(rec, ct);
            count++;
        }
        return count;
    }
}

