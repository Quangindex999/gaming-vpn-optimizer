using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Network;
using GamingVpnOptimizer.Optimizer;
using GamingVpnOptimizer.Roblox;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class ScoringNetworkRobloxOptimizerTests
{
    [Fact]
    public void ServerScoringEngine_ComputesAccurateMedianJitterAndHealth()
    {
        double median = ServerScoringEngine.CalculateMedian(new double[] { 40, 20, 30, 100 });
        Assert.Equal(35.0, median);

        // Differences: |25-20|=5, |21-25|=4, |27-21|=6 => avg = 5.0
        double jitter = ServerScoringEngine.CalculateJitter(new double[] { 20, 25, 21, 27 });
        Assert.Equal(5.0, jitter);

        var excellent = new ServerMetrics { IsReachable = true, ProbeMethod = ProbeMethod.IcmpEcho, MedianPingMs = 30, JitterMs = 4, PacketLossPercent = 0, ReliabilityScore = 99 };
        Assert.Equal(ServerHealthStatus.Excellent, ServerScoringEngine.ClassifyHealth(excellent));
        Assert.True(ServerScoringEngine.ComputeCompositeScore(excellent) > 80);

        var offline = new ServerMetrics { IsReachable = false, ProbeMethod = ProbeMethod.Unreachable, PacketLossPercent = 100 };
        Assert.Equal(ServerHealthStatus.Offline, ServerScoringEngine.ClassifyHealth(offline));
        Assert.Equal(0.0, ServerScoringEngine.ComputeCompositeScore(offline));
    }

    [Fact]
    public void ServerScoringEngine_RejectsStaleMetrics()
    {
        var stale = new ServerMetrics
        {
            IsReachable = true,
            MedianPingMs = 25,
            MeasuredAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10)
        };
        Assert.False(ServerScoringEngine.IsMetricsFresh(stale, maxAgeSeconds: 30));
    }

    [Fact]
    public async Task NetworkDiagnostics_LoopbackPingAndAdapterInspection_WorkRealTime()
    {
        var diag = new NetworkDiagnosticsService();
        var summary = await diag.ProbeLatencyAsync("127.0.0.1", 0, null, count: 3, timeoutMs: 1000, intervalMs: 50);

        Assert.Equal(3, summary.Sent);
        Assert.True(summary.Received >= 1);
        Assert.True(summary.MedianMs.HasValue && summary.MedianMs.Value >= 0);

        var adapters = diag.GetNetworkAdapters();
        Assert.NotNull(adapters);
    }

    [Fact]
    public void RobloxAccessibility_ParsesPlaceIdFromUrlAndNumeric()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_rbx_" + Guid.NewGuid().ToString("N"));
        try
        {
            var repo = new SqliteRegionDatabaseRepository(new SqliteDatabaseContext(new AppPaths(tempDir)));
            var svc = new RobloxAccessibilityService(repo);

            Assert.Equal(2753915549L, svc.TryParsePlaceId("2753915549"));
            Assert.Equal(2753915549L, svc.TryParsePlaceId("https://www.roblox.com/games/2753915549/Blox-Fruits"));
            Assert.Equal(4924922222L, svc.TryParsePlaceId("https://www.roblox.com/vi/games/4924922222/Brookhaven-RP"));
            Assert.Null(svc.TryParsePlaceId("not-a-valid-place"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task WindowsOptimizer_InspectsRealSystemAndNeverTouchesSecurityMechanisms()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_wopt_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            await db.InitializeSchemaAsync();
            var optimizer = new WindowsOptimizerService(new SqliteOptimizationBackupRepository(db));

            var items = await optimizer.InspectSystemAsync();
            Assert.NotEmpty(items);
            Assert.Contains(items, i => i.Id == "game_mode");
            Assert.Contains(items, i => i.Id == "flush_dns");
            // Must never offer disabling Defender, Firewall, Update, or VBS
            Assert.DoesNotContain(items, i => i.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(items, i => i.Name.Contains("Disable Firewall", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(items, i => i.Name.Contains("Disable Windows Update", StringComparison.OrdinalIgnoreCase));

            var dnsPresets = optimizer.GetTrustedDnsPresets();
            Assert.Contains(dnsPresets, d => d.PrimaryIpv4 == "1.1.1.1");
            Assert.Contains(dnsPresets, d => d.PrimaryIpv4 == "8.8.8.8");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ReleaseVersionHelper_DetectsNewerGitHubReleaseAndParsesInstallerAsset()
    {
        Assert.True(ReleaseVersionHelper.IsNewerVersion("1.2.1", "v1.3.0"));
        Assert.False(ReleaseVersionHelper.IsNewerVersion("1.3.0", "v1.3.0"));
        Assert.False(ReleaseVersionHelper.IsNewerVersion("1.3.0", "v1.2.9"));

        string sampleJson = """
            {
              "tag_name": "v1.3.0",
              "name": "Gaming VPN Optimizer v1.3.0",
              "body": "- Added built-in Auto-Updater with release notes\n- Silent upgrade with auto relaunch",
              "html_url": "https://github.com/Quangindex999/gaming-vpn-optimizer/releases/tag/v1.3.0",
              "published_at": "2026-12-10T15:00:00Z",
              "assets": [
                {
                  "name": "GamingVpnOptimizer-Setup-1.3.0-x64.exe",
                  "size": 53815065,
                  "browser_download_url": "https://github.com/Quangindex999/gaming-vpn-optimizer/releases/download/v1.3.0/GamingVpnOptimizer-Setup-1.3.0-x64.exe"
                }
              ]
            }
            """;

        var info = ReleaseVersionHelper.ParseGitHubReleaseJson(sampleJson, "1.2.1");
        Assert.True(info.IsUpdateAvailable);
        Assert.Equal("1.3.0", info.LatestVersion);
        Assert.Contains("Auto-Updater", info.ReleaseNotes);
        Assert.Equal("GamingVpnOptimizer-Setup-1.3.0-x64.exe", info.InstallerFileName);
        Assert.True(info.InstallerSizeMb > 50);

        var sameVer = ReleaseVersionHelper.ParseGitHubReleaseJson(sampleJson, "1.3.0");
        Assert.False(sameVer.IsUpdateAvailable);
    }
}

