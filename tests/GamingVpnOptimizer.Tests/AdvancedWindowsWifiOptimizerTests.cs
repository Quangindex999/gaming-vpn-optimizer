using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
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

    [Fact]
    public void WindowBoundsHelper_DefaultsToMaximized_ClampsStandardWindowAndHighDpiSafely()
    {
        // 1. Fresh install (no saved placement) -> Maximized by default, Standard target 1440x900 centered on 1920x1040
        var fresh = new AppSettings();
        var freshBounds = WindowBoundsHelper.ComputeStartupBounds(fresh, 0, 0, 1920, 1040);
        Assert.True(freshBounds.StartMaximized);
        Assert.Equal(1440, freshBounds.Width);
        Assert.Equal(900, freshBounds.Height);
        Assert.Equal(240, freshBounds.Left);
        Assert.Equal(70, freshBounds.Top);
        Assert.Equal(1200, freshBounds.SafeMinWidth);
        Assert.Equal(720, freshBounds.SafeMinHeight);

        // 2. Explicit StandardWindow mode on 1920x1080 @ 150% DPI (1280x680 logical work area) -> clamped cleanly, never overflows
        var dpiSettings = new AppSettings { WindowStartupMode = AppWindowStartupMode.StandardWindow };
        var dpiBounds = WindowBoundsHelper.ComputeStartupBounds(dpiSettings, 0, 0, 1280, 680);
        Assert.False(dpiBounds.StartMaximized);
        Assert.Equal(1280, dpiBounds.Width);
        Assert.Equal(680, dpiBounds.Height);
        Assert.Equal(1200, dpiBounds.SafeMinWidth);
        Assert.Equal(680, dpiBounds.SafeMinHeight);
        Assert.Equal(0, dpiBounds.Left);
        Assert.Equal(0, dpiBounds.Top);

        // 3. RememberLast with valid saved restored bounds -> restores exact size & coordinates
        var savedValid = new AppSettings
        {
            WindowStartupMode = AppWindowStartupMode.RememberLast,
            HasSavedWindowPlacement = true,
            LastWindowMaximized = false,
            LastWindowWidth = 1360,
            LastWindowHeight = 820,
            LastWindowLeft = 100,
            LastWindowTop = 60
        };
        var restoredBounds = WindowBoundsHelper.ComputeStartupBounds(savedValid, 0, 0, 1920, 1040);
        Assert.False(restoredBounds.StartMaximized);
        Assert.Equal(1360, restoredBounds.Width);
        Assert.Equal(820, restoredBounds.Height);
        Assert.Equal(100, restoredBounds.Left);
        Assert.Equal(60, restoredBounds.Top);

        // 4. Off-screen saved coordinates (e.g. disconnected external monitor at Left=2500) -> safely re-centered on active monitor
        var offScreen = new AppSettings
        {
            WindowStartupMode = AppWindowStartupMode.RememberLast,
            HasSavedWindowPlacement = true,
            LastWindowMaximized = false,
            LastWindowWidth = 1440,
            LastWindowHeight = 900,
            LastWindowLeft = 2500,
            LastWindowTop = 900
        };
        var recoveredBounds = WindowBoundsHelper.ComputeStartupBounds(offScreen, 0, 0, 1920, 1040);
        Assert.Equal(240, recoveredBounds.Left);
        Assert.Equal(70, recoveredBounds.Top);

        // 5. Explicit Maximized startup mode always starts maximized even if last session was restored
        var forceMax = new AppSettings
        {
            WindowStartupMode = AppWindowStartupMode.Maximized,
            HasSavedWindowPlacement = true,
            LastWindowMaximized = false
        };
        Assert.True(WindowBoundsHelper.ComputeStartupBounds(forceMax, 0, 0, 1920, 1040).StartMaximized);
    }

    [Fact]
    public async Task WindowPlacementSettings_PersistAndReloadAcrossRestarts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_win_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(new AppPaths(tempDir));
            var s = await store.LoadAsync();
            s.WindowStartupMode = AppWindowStartupMode.StandardWindow;
            s.HasSavedWindowPlacement = true;
            s.LastWindowMaximized = false;
            s.LastWindowWidth = 1400;
            s.LastWindowHeight = 860;
            s.LastWindowLeft = 120;
            s.LastWindowTop = 50;
            await store.SaveAsync(s);

            var reloaded = await store.LoadAsync();
            Assert.Equal(AppWindowStartupMode.StandardWindow, reloaded.WindowStartupMode);
            Assert.True(reloaded.HasSavedWindowPlacement);
            Assert.False(reloaded.LastWindowMaximized);
            Assert.Equal(1400, reloaded.LastWindowWidth);
            Assert.Equal(860, reloaded.LastWindowHeight);
            Assert.Equal(120, reloaded.LastWindowLeft);
            Assert.Equal(50, reloaded.LastWindowTop);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void WindowsThemeDetector_ParsesAppsUseLightTheme_IgnoresAccentOnlyChanges_AndHandlesFailuresGracefully()
    {
        // 1. Standard Windows DWORD values: 0 = Dark, 1 = Light
        var dark = WindowsThemeDetector.ParseAppsUseLightThemeValue(0);
        Assert.True(dark.Succeeded);
        Assert.False(dark.UsedFallback);
        Assert.Equal(WindowsAppsTheme.Dark, dark.Theme);

        var light = WindowsThemeDetector.ParseAppsUseLightThemeValue(1);
        Assert.True(light.Succeeded);
        Assert.False(light.UsedFallback);
        Assert.Equal(WindowsAppsTheme.Light, light.Theme);

        // 2. Graceful fallback on missing value, unexpected DWORD, wrong type, or registry exception
        var missing = WindowsThemeDetector.ParseAppsUseLightThemeValue(null);
        Assert.False(missing.Succeeded);
        Assert.True(missing.UsedFallback);
        Assert.Equal(WindowsAppsTheme.Dark, missing.Theme);

        var invalidDword = WindowsThemeDetector.ParseAppsUseLightThemeValue(42);
        Assert.False(invalidDword.Succeeded);
        Assert.True(invalidDword.UsedFallback);

        var wrongType = WindowsThemeDetector.ParseAppsUseLightThemeValue("Light");
        Assert.False(wrongType.Succeeded);
        Assert.True(wrongType.UsedFallback);

        var threw = WindowsThemeDetector.DetectFromReader(() => throw new UnauthorizedAccessException("Access denied"));
        Assert.False(threw.Succeeded);
        Assert.True(threw.UsedFallback);
        Assert.Equal(WindowsAppsTheme.Dark, threw.Theme);
        Assert.Contains("Access denied", threw.ErrorMessage);

        // 3. Resolution matrix for Light, Dark, and System
        Assert.False(WindowsThemeDetector.ResolveEffectiveDark(AppThemeMode.Light, dark));
        Assert.True(WindowsThemeDetector.ResolveEffectiveDark(AppThemeMode.Dark, light));
        Assert.False(WindowsThemeDetector.ResolveEffectiveDark(AppThemeMode.System, light));
        Assert.True(WindowsThemeDetector.ResolveEffectiveDark(AppThemeMode.System, dark));

        // 4. WM_SETTINGCHANGE filtering & Accent-Color-only suppression
        Assert.True(WindowsThemeDetector.IsImmersiveColorSetBroadcast("ImmersiveColorSet"));
        Assert.False(WindowsThemeDetector.IsImmersiveColorSetBroadcast("Environment"));

        // If Windows Accent Color changed while AppsUseLightTheme remained 0 (Dark), must NOT trigger theme flip
        Assert.False(WindowsThemeDetector.DidEffectiveAppsThemeChange(currentEffectiveDark: true, dark));
        // If AppsUseLightTheme actually flipped from Dark (0) -> Light (1), MUST trigger immediate update
        Assert.True(WindowsThemeDetector.DidEffectiveAppsThemeChange(currentEffectiveDark: true, light));
    }

    [Fact]
    public void LiveHostVerification_DetectsCurrentWindowsAppsThemeFromRealRegistry()
    {
        var result = WindowsThemeDetector.DetectFromReader(() =>
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                WindowsThemeDetector.PersonalizeRegistrySubKey,
                writable: false);
            return key?.GetValue(WindowsThemeDetector.AppsUseLightThemeValueName, defaultValue: null);
        });

        Assert.True(result.Succeeded);
        Assert.False(result.UsedFallback);
        Assert.True(result.Theme is WindowsAppsTheme.Light or WindowsAppsTheme.Dark);
    }

    [Fact]
    public async Task UiModeSetting_DefaultsToStandardAndPersistsWithoutAlteringVpnSettings()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_uimode_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(new AppPaths(tempDir));
            var initial = await store.LoadAsync();
            Assert.Equal(UiExperienceMode.Standard, initial.UiMode);
            Assert.True(initial.SmartConnect.AutoSelectLowestPing);

            // Switch to Advanced mode and verify VPN / Smart Connect settings remain untouched
            initial.SmartConnect.MaxAcceptablePingMs = 145;
            initial.AutoReconnect = true;
            initial.UiMode = UiExperienceMode.Advanced;
            await store.SaveAsync(initial);

            var reloadedAdv = await store.LoadAsync();
            Assert.Equal(UiExperienceMode.Advanced, reloadedAdv.UiMode);
            Assert.Equal(145, reloadedAdv.SmartConnect.MaxAcceptablePingMs);
            Assert.True(reloadedAdv.AutoReconnect);

            // Switch back to Standard mode and verify VPN / Smart Connect settings remain preserved
            reloadedAdv.UiMode = UiExperienceMode.Standard;
            await store.SaveAsync(reloadedAdv);

            var reloadedStd = await store.LoadAsync();
            Assert.Equal(UiExperienceMode.Standard, reloadedStd.UiMode);
            Assert.Equal(145, reloadedStd.SmartConnect.MaxAcceptablePingMs);
            Assert.True(reloadedStd.AutoReconnect);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task OptimizationItem_InitializesStagedSelectionToActualWindowsState_AndTracksPendingChanges()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_optstate_" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new SqliteDatabaseContext(new AppPaths(tempDir));
            await db.InitializeSchemaAsync();
            var optimizer = new WindowsOptimizerService(new SqliteOptimizationBackupRepository(db));

            var items = await optimizer.InspectSystemAsync();
            Assert.NotEmpty(items);

            // On fresh inspection, every item's toggle MUST match actual verified Windows state -> zero pending changes!
            foreach (var item in items)
            {
                Assert.False(item.HasPendingChange, $"Item '{item.Id}' contradicted actual Windows state on initial load.");
                Assert.Equal(string.Empty, item.PendingActionText);
                if (!item.IsSupportedOnSystem)
                    Assert.False(item.IsSelected);
                else
                    Assert.Equal(item.IsCurrentlyEnabled, item.IsSelected);
            }

            // Flipping a supported item stages a pending change without claiming it is already applied
            var supported = items.First(i => i.IsSupportedOnSystem && !i.IsActionOnly);
            bool original = supported.IsCurrentlyEnabled;
            supported.IsSelected = !original;
            Assert.True(supported.HasPendingChange);
            Assert.Equal(original ? "Pending Restore" : "Pending Enable", supported.PendingActionText);
            Assert.Equal(original, supported.IsCurrentlyEnabled);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task SessionHistory_ReconcilesStaleActiveSessionsToInterrupted_WithoutFabricatingEndTimes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_hist_" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new SqliteDatabaseContext(new AppPaths(tempDir));
            await db.InitializeSchemaAsync();
            var repo = new SqliteSessionHistoryRepository(db);

            var staleActive = new ConnectionSession
            {
                Id = "sess-stale",
                ServerId = "srv1",
                ServerName = "SG-FREE#1",
                Country = "Singapore",
                Protocol = VpnProtocol.WireGuard,
                StartedUtc = DateTimeOffset.UtcNow.AddHours(-2),
                EndedUtc = null,
                EndReason = "Active"
            };
            var liveActive = new ConnectionSession
            {
                Id = "sess-live",
                ServerId = "srv2",
                ServerName = "SG-FREE#2",
                Country = "Singapore",
                Protocol = VpnProtocol.WireGuard,
                StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
                EndedUtc = null,
                EndReason = "Active"
            };
            var failedSess = new ConnectionSession
            {
                Id = "sess-fail",
                ServerId = "srv3",
                ServerName = "JP-FREE#1",
                Country = "Japan",
                Protocol = VpnProtocol.WireGuard,
                StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
                EndedUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
                EndReason = "Failed: Handshake timeout"
            };

            await repo.SaveConnectionSessionAsync(staleActive);
            await repo.SaveConnectionSessionAsync(liveActive);
            await repo.SaveConnectionSessionAsync(failedSess);

            // Reconcile while only sess-live is genuinely active
            int reconciled = await repo.ReconcileStaleActiveSessionsAsync("sess-live");
            Assert.Equal(1, reconciled);

            var all = await repo.GetConnectionSessionsAsync();
            var rStale = all.Single(s => s.Id == "sess-stale");
            var rLive = all.Single(s => s.Id == "sess-live");
            var rFail = all.Single(s => s.Id == "sess-fail");

            Assert.Equal(SessionLifecycleStatus.Interrupted, rStale.LifecycleStatus);
            Assert.Null(rStale.EndedUtc); // Must NEVER fabricate a fake end time!
            Assert.Equal("—", rStale.DurationDisplay);
            Assert.Equal("Not recorded", rStale.EndTimeDisplay);

            Assert.Equal(SessionLifecycleStatus.Active, rLive.LifecycleStatus);
            Assert.Equal(SessionLifecycleStatus.Failed, rFail.LifecycleStatus);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task SettingsStore_FiresSettingsSavedEvent_KeepingSingleAuthoritativeSourceOfTruth()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_sync_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(new AppPaths(tempDir));
            AppSettings? received = null;
            store.SettingsSaved += s => received = s;

            var loaded = await store.LoadAsync();
            loaded.SmartConnect.MaxAcceptablePingMs = 125;
            loaded.SmartConnect.AutomaticFallback = false;
            await store.SaveAsync(loaded);

            Assert.NotNull(received);
            Assert.Equal(125, received!.SmartConnect.MaxAcceptablePingMs);
            Assert.False(received.SmartConnect.AutomaticFallback);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}

