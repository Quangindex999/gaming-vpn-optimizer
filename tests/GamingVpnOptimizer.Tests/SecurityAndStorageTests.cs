using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Security;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class SecurityAndStorageTests
{
    [Fact]
    public void SensitiveDataRedactor_MasksPrivateKeysPasswordsAndTokens()
    {
        var redactor = new SensitiveDataRedactor();
        string raw = """
            PrivateKey = ABCDEFGHIJKLMNOPQRSTUVWXYZ1234567890=
            PresharedKey = SECRETPSK999999999=
            Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.secret.sig
            password=MySuperSecretPassword
            <key>
            SENSITIVE_CERT_KEY_DATA
            </key>
            """;

        string clean = redactor.Redact(raw);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUVWXYZ", clean);
        Assert.DoesNotContain("SECRETPSK999999999", clean);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", clean);
        Assert.DoesNotContain("MySuperSecretPassword", clean);
        Assert.DoesNotContain("SENSITIVE_CERT_KEY_DATA", clean);
        Assert.Contains("[REDACTED]", clean);
    }

    [Fact]
    public void SecretStore_EncryptsAndRoundTripsLargeBlobWithDpapi()
    {
        string tempVault = Path.Combine(Path.GetTempPath(), "gvo_vault_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WindowsCredentialSecretStore(tempVault);
            string key = "test_large_ovpn_" + Guid.NewGuid().ToString("N");
            // > 2048 bytes triggers DPAPI vault storage
            string largeSecret = "client\n<cert>\n" + new string('A', 3000) + "\n</cert>";

            store.SaveSecret(key, largeSecret);
            Assert.True(store.ContainsSecret(key));

            // Ensure disk file does NOT contain plain text
            var files = Directory.GetFiles(tempVault, "*.dpapi");
            Assert.Single(files);
            string onDisk = File.ReadAllText(files[0]);
            Assert.DoesNotContain("AAAAA", onDisk);

            string? recovered = store.GetSecret(key);
            Assert.Equal(largeSecret, recovered);

            store.DeleteSecret(key);
            Assert.False(store.ContainsSecret(key));
        }
        finally
        {
            if (Directory.Exists(tempVault)) Directory.Delete(tempVault, true);
        }
    }

    [Fact]
    public async Task DynamicRegionDatabase_HasIndependentHongKongAndNoHardcodedBlocks()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_db_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            await db.InitializeSchemaAsync();
            var regionRepo = new SqliteRegionDatabaseRepository(db);

            var all = await regionRepo.GetAllAsync();
            Assert.NotEmpty(all);

            // Hong Kong must be managed as an independent region
            var hk = all.FirstOrDefault(r => r.CountryCode == "HK");
            Assert.NotNull(hk);
            Assert.Equal("Hong Kong", hk.CountryName);

            // No region may be hardcoded as Restricted without evidence
            Assert.All(all, r => Assert.Equal(RegionAccessStatus.Unverified, r.AccessibilityStatus));

            // User can update and export/import dynamically
            hk.AccessibilityStatus = RegionAccessStatus.Allowed;
            hk.VerificationSource = "Unit Test Evidence";
            await regionRepo.UpsertAsync(hk);

            string exported = await regionRepo.ExportJsonAsync();
            Assert.Contains("\"CountryCode\": \"HK\"", exported);

            int imported = await regionRepo.ImportJsonAsync(exported);
            Assert.True(imported >= all.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task OptimizationBackupRepository_PreservesOriginalBackupAcrossRepeatedApplies()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_opt_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            await db.InitializeSchemaAsync();
            var repo = new SqliteOptimizationBackupRepository(db);

            await repo.SaveBackupAsync(new OptimizationBackupRecord { OptimizationId = "game_mode", OriginalValueJson = "{\"Value\":0}" });
            // Subsequent save must NOT overwrite the original baseline
            await repo.SaveBackupAsync(new OptimizationBackupRecord { OptimizationId = "game_mode", OriginalValueJson = "{\"Value\":1}" });

            var saved = await repo.GetBackupAsync("game_mode");
            Assert.NotNull(saved);
            Assert.Equal("{\"Value\":0}", saved.OriginalValueJson);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}

