using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Network;
using GamingVpnOptimizer.Optimizer;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class AdvancedWindowsWifiOptimizerTests
{
    [Fact]
    public void WifiOptimizer_ParsesMediaTekNetshInterfacesAndDriversAccurately()
    {
        const string sampleInterfaces = """
            There is 1 interface on the system:

                Name                   : Wi-Fi
                Description            : MediaTek Wi-Fi 6 MT7921 Wireless LAN Card
                GUID                   : b2f8e0f5-5321-4d37-9b51-a213e95fd285
                Physical address       : d0:39:57:65:32:1d
                State                  : connected
                SSID                   : TP-LINK_5G_90B6
                AP BSSID               : cc:08:fb:73:90:b8
                Band                   : 5 GHz
                Channel                : 149
                Radio type             : 802.11ac
                Authentication         : WPA2-Personal
                Cipher                 : CCMP
                Receive rate (Mbps)    : 234
                Transmit rate (Mbps)   : 135
                Signal                 : 69%
                Rssi                   : -71
            """;

        const string sampleDrivers = """
            Interface name: Wi-Fi
                Driver                    : MediaTek Wi-Fi 6 MT7921 Wireless LAN Card
                Vendor                    : MediaTek, Inc.
                Provider                  : MediaTek, Inc.
                Date                      : 7/1/2026
                Version                   : 3.6.0.1434
                Radio types supported     : 802.11b 802.11a 802.11g 802.11n 802.11ac 802.11ax
            """;

        var diag = WifiOptimizerService.ParseWlanInterfacesAndDrivers(sampleInterfaces, sampleDrivers);

        Assert.True(diag.IsWifiAdapterFound);
        Assert.True(diag.IsConnected);
        Assert.Equal("Wi-Fi", diag.InterfaceName);
        Assert.Equal("MediaTek Wi-Fi 6 MT7921 Wireless LAN Card", diag.AdapterName);
        Assert.Equal("MediaTek, Inc.", diag.Manufacturer);
        Assert.Equal("3.6.0.1434", diag.DriverVersion);
        Assert.Equal("TP-LINK_5G_90B6", diag.ConnectedSsid);
        Assert.Equal("cc:08:fb:73:90:b8", diag.Bssid);
        Assert.Equal("5 GHz", diag.FrequencyBand);
        Assert.Equal(149, diag.Channel);
        Assert.Equal(69, diag.SignalStrengthPercent);
        Assert.Equal(-71, diag.RssiDbm);
        Assert.Equal(234, diag.ReceiveLinkSpeedMbps);
        Assert.Equal(135, diag.TransmitLinkSpeedMbps);
        Assert.Equal("WPA2-Personal (CCMP)", diag.SecurityProtocol);
        Assert.True(diag.Supports24Ghz);
        Assert.True(diag.Supports5Ghz);
        Assert.False(diag.Supports6Ghz); // MT7921 is Wi-Fi 6 (2.4/5GHz), NOT 6E

        // Confirm Wi-Fi 6E / Wi-Fi 7 hardware IS recognized as 6GHz-capable
        Assert.True(WifiOptimizerService.DetectHardware6GhzSupport("Intel(R) Wi-Fi 6E AX211 160MHz", "802.11ax", "5 GHz"));
        Assert.True(WifiOptimizerService.DetectHardware6GhzSupport("MediaTek Wi-Fi 7 MT7925", "802.11be", "5 GHz"));
    }

    [Fact]
    public void WifiOptimizer_BandRecommendation_EnforcesWeakSignalAnd6GhzGuards()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_band_" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new SqliteDatabaseContext(new AppPaths(tempDir));
            var wifi = new WifiOptimizerService(new SqliteOptimizationBackupRepository(db), new NetworkDiagnosticsService());

            // 1. Weak signal: must NOT recommend forcing 5 GHz
            var weakDiag = new WifiAdapterDiagnostics
            {
                IsWifiAdapterFound = true,
                IsConnected = true,
                AdapterName = "MediaTek Wi-Fi 6 MT7921",
                SignalStrengthPercent = 38,
                RssiDbm = -81,
                Supports24Ghz = true,
                Supports5Ghz = true,
                Supports6Ghz = false
            };
            var weakRec = wifi.ComputeBandRecommendation(weakDiag, null);
            Assert.True(weakRec.SignalTooWeakFor5Ghz);
            Assert.NotEqual(WifiBandPreference.Prefer5Ghz, weakRec.RecommendedPreference);
            Assert.False(weakRec.CanOffer6Ghz);

            // 2. Strong signal on 5GHz adapter: recommends 5GHz, still cannot offer 6GHz
            var strongDiag = new WifiAdapterDiagnostics
            {
                IsWifiAdapterFound = true,
                IsConnected = true,
                AdapterName = "MediaTek Wi-Fi 6 MT7921",
                SignalStrengthPercent = 76,
                RssiDbm = -64,
                Supports24Ghz = true,
                Supports5Ghz = true,
                Supports6Ghz = false
            };
            var strongRec = wifi.ComputeBandRecommendation(strongDiag, null);
            Assert.Equal(WifiBandPreference.Prefer5Ghz, strongRec.RecommendedPreference);
            Assert.False(strongRec.CanOffer6Ghz);

            // 3. 6GHz adapter WITHOUT a nearby 6GHz network: must NOT offer 6GHz yet
            var sixEAdapter = new WifiAdapterDiagnostics
            {
                IsWifiAdapterFound = true,
                IsConnected = true,
                AdapterName = "Intel(R) Wi-Fi 6E AX211",
                SignalStrengthPercent = 82,
                RssiDbm = -58,
                Supports24Ghz = true,
                Supports5Ghz = true,
                Supports6Ghz = true
            };
            var no6GhzNetwork = new WifiChannelAnalysisReport
            {
                NearbyNetworks = new[] { new NearbyWifiNetwork { Ssid = "Home5G", FrequencyBand = "5 GHz", Channel = 36, SignalStrengthPercent = 82 } }
            };
            Assert.False(wifi.ComputeBandRecommendation(sixEAdapter, no6GhzNetwork).CanOffer6Ghz);

            // 4. 6GHz adapter WITH a strong nearby 6GHz network: offers 6GHz
            var with6GhzNetwork = new WifiChannelAnalysisReport
            {
                NearbyNetworks = new[] { new NearbyWifiNetwork { Ssid = "Home6E", FrequencyBand = "6 GHz", Channel = 37, SignalStrengthPercent = 80 } }
            };
            var sixRec = wifi.ComputeBandRecommendation(sixEAdapter, with6GhzNetwork);
            Assert.True(sixRec.CanOffer6Ghz);
            Assert.Equal(WifiBandPreference.Prefer6Ghz, sixRec.RecommendedPreference);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void WifiOptimizer_ChannelAnalysis_ParsesBssidsAndDetects24GhzOverlap()
    {
        const string bssidOutput = """
            Interface name : Wi-Fi
            There are 3 networks currently visible.

            SSID 1 : Home_24G
                Network type            : Infrastructure
                Authentication          : WPA2-Personal
                Encryption              : CCMP
                BSSID 1                 : aa:bb:cc:dd:ee:01
                     Signal             : 80%
                     Radio type         : 802.11n
                     Band               : 2.4 GHz
                     Channel            : 6

            SSID 2 : Neighbor_Overlap1
                Network type            : Infrastructure
                Authentication          : WPA2-Personal
                Encryption              : CCMP
                BSSID 1                 : aa:bb:cc:dd:ee:02
                     Signal             : 70%
                     Radio type         : 802.11n
                     Band               : 2.4 GHz
                     Channel            : 6
                BSSID 2                 : aa:bb:cc:dd:ee:03
                     Signal             : 65%
                     Radio type         : 802.11n
                     Band               : 2.4 GHz
                     Channel            : 8

            SSID 3 : Home_5G
                Network type            : Infrastructure
                Authentication          : WPA3-Personal
                Encryption              : CCMP
                BSSID 1                 : aa:bb:cc:dd:ee:04
                     Signal             : 75%
                     Radio type         : 802.11ax
                     Band               : 5 GHz
                     Channel            : 149
            """;

        var networks = WifiOptimizerService.ParseWlanNetworksBssidOutput(bssidOutput, "aa:bb:cc:dd:ee:01");
        Assert.Equal(4, networks.Count);

        var diag = new WifiAdapterDiagnostics
        {
            IsWifiAdapterFound = true,
            IsConnected = true,
            ConnectedSsid = "Home_24G",
            Bssid = "aa:bb:cc:dd:ee:01",
            FrequencyBand = "2.4 GHz",
            Channel = 6,
            SignalStrengthPercent = 80
        };

        var report = WifiOptimizerService.AnalyzeChannelCongestion(networks, diag);
        var home24 = report.NearbyNetworks.First(n => n.Bssid == "aa:bb:cc:dd:ee:01");
        Assert.True(home24.IsConnectedNetwork);
        Assert.Equal(1, home24.SameChannelApCount);
        Assert.Equal(1, home24.OverlappingChannelApCount); // Ch 8 overlaps Ch 6
        Assert.Equal("Moderate", home24.CongestionIndicator);
        Assert.Contains("do not expose exact RF airtime utilization", report.MethodologyDisclaimer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WifiOptimizer_RepeatedLatencyStats_CalculatesAvgMedianMinMaxJitterLoss()
    {
        var stats = WifiOptimizerService.ComputeRepeatedStats(
            "Local Wi-Fi Gateway",
            "192.168.1.1",
            "Local Wi-Fi Hop",
            new double?[] { 2.0, 4.0, null, 6.0, 10.0 });

        Assert.True(stats.IsReachable);
        Assert.Equal(5, stats.SamplesSent);
        Assert.Equal(4, stats.SamplesReceived);
        Assert.Equal(20.0, stats.PacketLossPercent);
        Assert.Equal(5.5, stats.AverageMs);
        Assert.Equal(5.0, stats.MedianMs);
        Assert.Equal(2.0, stats.MinMs);
        Assert.Equal(10.0, stats.MaxMs);
        // Diffs of [2,4,6,10] = 2, 2, 4 -> avg = 2.666 -> 2.7
        Assert.Equal(2.7, stats.JitterMs);
    }

    [Fact]
    public async Task WindowsOptimizer_LaptopPowerRule_BlocksGamingPerformanceOnBatteryWithoutConsent()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_pwr_" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new SqliteDatabaseContext(new AppPaths(tempDir));
            await db.InitializeSchemaAsync();
            var optimizer = new WindowsOptimizerService(new SqliteOptimizationBackupRepository(db));

            var onBatteryStatus = new PowerStatusSnapshot
            {
                HasBattery = true,
                IsOnAcPower = false,
                BatteryPercent = 64,
                ActivePowerPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e",
                ActivePowerPlanName = "Balanced",
                SupportsHighPerformancePlan = true
            };

            var blocked = await optimizer.ApplyLaptopPowerProfileCoreAsync(
                LaptopPowerProfileType.GamingPerformance,
                onBatteryStatus,
                explicitBatteryConsent: false);

            Assert.Equal(OptimizationApplyOutcome.NoChangeNeeded, blocked.Outcome);
            Assert.Contains("Battery", blocked.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void WindowsOptimizer_SafeCleanupGuard_StrictlyForbidsPersonalAndBrowserDirectories()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.False(WindowsOptimizerService.IsSafeCleanupDirectory(Path.Combine(userProfile, "Downloads")));
        Assert.False(WindowsOptimizerService.IsSafeCleanupDirectory(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.False(WindowsOptimizerService.IsSafeCleanupDirectory(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
        Assert.False(WindowsOptimizerService.IsSafeCleanupDirectory(Path.Combine(localAppData, "Google", "Chrome", "User Data")));
        Assert.False(WindowsOptimizerService.IsSafeCleanupDirectory(Path.Combine(localAppData, "Microsoft", "Edge", "User Data")));

        Assert.True(WindowsOptimizerService.IsSafeCleanupDirectory(Path.GetTempPath()));
        Assert.True(WindowsOptimizerService.IsSafeCleanupDirectory(Path.Combine(localAppData, "CrashDumps")));
    }

    [Fact]
    public async Task LiveHostVerification_WindowsPerformanceAndWifiDiagnostics_RunCleanlyOnRealHardware()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_live_" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new SqliteDatabaseContext(new AppPaths(tempDir));
            await db.InitializeSchemaAsync();
            var backupRepo = new SqliteOptimizationBackupRepository(db);
            var optimizer = new WindowsOptimizerService(backupRepo);
            var wifi = new WifiOptimizerService(backupRepo, new NetworkDiagnosticsService());

            // Module 1 live checks
            var items = await optimizer.InspectSystemAsync();
            Assert.Contains(items, i => i.Id == "xbox_game_dvr");
            Assert.Contains(items, i => i.Id == "visual_effects");
            Assert.Contains(items, i => i.Id == "hags");

            var power = await optimizer.GetPowerStatusAsync();
            Assert.NotNull(power.BatteryChargeState);

            var resources = await optimizer.CaptureResourceSnapshotAsync();
            Assert.True(resources.MemoryTotalGb > 0);
            Assert.True(resources.DiskSystemTotalGb > 0);

            var drives = optimizer.GetStorageDiagnostics();
            Assert.NotEmpty(drives);

            var cleanupScan = await optimizer.ScanSafeCleanupAsync();
            Assert.NotEmpty(cleanupScan.Categories);

            var report = await optimizer.GenerateOptimizationReportAsync(
                Array.Empty<OptimizationReportEntry>(),
                Array.Empty<OptimizationReportEntry>(),
                Array.Empty<OptimizationReportEntry>());
            Assert.NotEmpty(report.FinalConfiguration);

            // Module 2 live check (non-destructive read-only inspection on host adapter)
            var wifiDiag = await wifi.GetWifiDiagnosticsAsync();
            Assert.NotNull(wifiDiag.AdapterName);
            if (wifiDiag.IsWifiAdapterFound)
            {
                // Must resolve real adapter IP/Gateway, NOT a disconnected 169.254.x.x Wi-Fi Direct virtual NIC
                if (wifiDiag.IsConnected)
                {
                    Assert.DoesNotContain("169.254.", wifiDiag.IpAddress);
                    Assert.NotEqual("—", wifiDiag.GatewayAddress);
                }

                var props = await wifi.GetSupportedAdapterSettingsAsync(wifiDiag.InterfaceName);
                Assert.NotEmpty(props);
                Assert.All(props, p => Assert.NotEmpty(p.ValidDisplayValues));

                var channels = await wifi.ScanAndAnalyzeChannelsAsync(wifiDiag);
                Assert.NotNull(channels.Recommendation);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task AdminPermissionSettings_PersistAndReloadWithoutBypassingUac()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_adm_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(new AppPaths(tempDir));
            var s = await store.LoadAsync();
            s.HasSeenAdminRecommendationDialog = true;
            s.RememberAdminPreference = true;
            s.PreferredAdminChoice = AdminPermissionChoice.ContinueWithoutAdministrator;
            s.AlwaysRequestAdminOnStartup = false;
            await store.SaveAsync(s);

            var reloaded = await store.LoadAsync();
            Assert.True(reloaded.HasSeenAdminRecommendationDialog);
            Assert.True(reloaded.RememberAdminPreference);
            Assert.Equal(AdminPermissionChoice.ContinueWithoutAdministrator, reloaded.PreferredAdminChoice);
            Assert.False(reloaded.AlwaysRequestAdminOnStartup);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ThemeModeSetting_PersistsLightDarkAndSystemAcrossRestarts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_thm_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(new AppPaths(tempDir));
            foreach (var mode in new[] { AppThemeMode.Light, AppThemeMode.Dark, AppThemeMode.System })
            {
                var s = await store.LoadAsync();
                s.ThemeMode = mode;
                await store.SaveAsync(s);

                var reloaded = await store.LoadAsync();
                Assert.Equal(mode, reloaded.ThemeMode);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}

