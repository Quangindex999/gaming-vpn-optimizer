namespace GamingVpnOptimizer.Core.Models;

public sealed class AppSettings
{
    // General & Appearance
    public AppLanguage Language { get; set; } = AppLanguage.English;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool MinimizeToTrayOnMinimize { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = false;
    public bool LaunchOnWindowsStartup { get; set; } = false;
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;
    public string UpdateRepositorySlug { get; set; } = "Quangindex999/gaming-vpn-optimizer";
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.Dark;
    public UiExperienceMode UiMode { get; set; } = UiExperienceMode.Standard;
    public string AccentTheme { get; set; } = "Emerald";

    // Window Size & Startup Behavior (Maximized by default on first run, remembers user state)
    public AppWindowStartupMode WindowStartupMode { get; set; } = AppWindowStartupMode.RememberLast;
    public bool HasSavedWindowPlacement { get; set; } = false;
    public bool LastWindowMaximized { get; set; } = true;
    public double LastWindowWidth { get; set; } = 1440;
    public double LastWindowHeight { get; set; } = 900;
    public double? LastWindowLeft { get; set; }
    public double? LastWindowTop { get; set; }

    // Connection & Smart Connect (Auto Lowest Ping ON by default)
    public SmartConnectOptions SmartConnect { get; set; } = new();
    public bool AutoReconnect { get; set; } = true;
    public bool KillSwitchEnabled { get; set; } = false;
    public bool AutoServerSwitchEnabled { get; set; } = false;
    public double AutoSwitchLatencyThresholdMs { get; set; } = 160.0;
    public double AutoSwitchPacketLossThresholdPercent { get; set; } = 8.0;

    // Protocol Paths (auto-detected if empty)
    public string? CustomWireGuardExePath { get; set; }
    public string? CustomOpenVpnExePath { get; set; }

    // DNS & Split Tunneling
    public string SelectedDnsPresetId { get; set; } = "dhcp";
    public string? CustomDnsPrimary { get; set; }
    public string? CustomDnsSecondary { get; set; }
    public SplitTunnelConfig SplitTunneling { get; set; } = new();

    // Roblox Mode
    public bool RobloxModeEnabled { get; set; } = true;
    public bool RobloxAutoConnectVpn { get; set; } = false;
    public bool RobloxAutoDisconnectVpn { get; set; } = false;
    public int RobloxDisconnectGraceSeconds { get; set; } = 15;
    public double RobloxPingAlertThresholdMs { get; set; } = 120.0;
    public bool ReadRobloxLocalLogsForDiagnostics { get; set; } = true;
    public string? RegionDatabaseSyncUrl { get; set; }

    // Notifications & Privacy
    public bool EnableDesktopNotifications { get; set; } = true;
    public bool TelemetryEnabled { get; set; } = false; // Strictly OFF by default
    public string? ActiveProfileId { get; set; }

    // Administrator Permission Management (never bypasses UAC)
    public bool HasSeenAdminRecommendationDialog { get; set; } = false;
    public bool RememberAdminPreference { get; set; } = false;
    public AdminPermissionChoice PreferredAdminChoice { get; set; } = AdminPermissionChoice.AskEveryTime;
    public bool AlwaysRequestAdminOnStartup { get; set; } = false;

    // Power & Laptop Wi-Fi Optimizer Preferences
    public LaptopPowerProfileType ActiveLaptopPowerProfile { get; set; } = LaptopPowerProfileType.Balanced;
    public bool AllowGamingPowerOnBatteryConsent { get; set; } = false;
    public WifiGamingProfileType ActiveWifiGamingProfile { get; set; } = WifiGamingProfileType.BalancedWifi;
    public bool MonitorWifiWhileRobloxRunning { get; set; } = true;

    // v2.2.0: Adaptive Performance Optimizer (Hardware Classification & Self-Tuning)
    public bool HasCompletedHardwareAssessment { get; set; } = false;
    public bool AdaptiveProfileUserOverride { get; set; } = false;
    public AdaptivePerformanceProfile PerformanceProfile { get; set; } = AdaptivePerformanceProfile.Balanced;
    public AdaptivePerformanceProfile DetectedRecommendedProfile { get; set; } = AdaptivePerformanceProfile.Balanced;
    public string? HardwareAssessmentReason { get; set; }
    public int? CustomScanConcurrency { get; set; }
    public int? CustomResourceMonitorSeconds { get; set; }

    // v2.3.0 / v2.7.0: Global VPN Configuration Discovery & Multi-Folder Monitoring
    public string WatchedDownloadsFolder { get; set; } = string.Empty;
    public List<string> MonitoredConfigFolders { get; set; } = new();
    public bool MonitorDownloadsForVpnConfigs { get; set; } = true;
    public bool AutoImportDetectedConfigs { get; set; } = false;
}

public sealed class FeatureVerificationItem
{
    public string FeatureName { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public FeatureVerificationStatus Status { get; set; }
    public string Notes { get; set; } = string.Empty;
}

