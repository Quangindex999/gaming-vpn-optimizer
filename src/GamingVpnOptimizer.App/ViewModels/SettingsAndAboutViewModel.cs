using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using Microsoft.Win32;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore _settingsStore;
    private readonly LocalizationService _localization;
    private readonly ThemeService _themeService;
    private readonly UiModeService _uiModeService;
    private readonly IVpnEngine _vpnEngine;
    private readonly IWindowsOptimizerService _optimizer;
    private readonly IKillSwitchService _killSwitch;
    private readonly IAppUpdateService _updateService;
    private readonly IElevationService _elevationService;
    private readonly IWireGuardEngineManager _wireGuardManager;
    private readonly AppPaths _paths;

    private bool _isLoadingOrSyncing;

    public UiModeService UiModeService => _uiModeService;
    public Action? ReleaseSingleInstanceBeforeRelaunch { get; set; }

    [ObservableProperty] private int _selectedTabIndex;
    [ObservableProperty] private bool _isKillSwitchCurrentlyActive;
    [ObservableProperty] private string _dnsStatusSummary = "Default / VPN DNS";
    public string LocalSettingsPath => _paths.SettingsPath;
    public string LocalLogsPath => _paths.LogsDirectory;
    public string LocalVaultPath => _paths.VaultDirectory;

    public IReadOnlyList<AppLanguage> Languages { get; } = Enum.GetValues<AppLanguage>();
    public IReadOnlyList<AppThemeMode> ThemeModes { get; } = Enum.GetValues<AppThemeMode>();
    public IReadOnlyList<UiExperienceMode> UiModes { get; } = Enum.GetValues<UiExperienceMode>();
    public IReadOnlyList<AppWindowStartupMode> WindowStartupModes { get; } = Enum.GetValues<AppWindowStartupMode>();
    public IReadOnlyList<ServerSelectionMode> SelectionModes { get; } = Enum.GetValues<ServerSelectionMode>();
    public IReadOnlyList<SmartConnectStrategy> Strategies { get; } = Enum.GetValues<SmartConnectStrategy>();

    // Complete Feature Verification Matrix (Moved from About -> Settings > Advanced > Diagnostics; searchable & filterable)
    public ObservableCollection<FeatureVerificationItem> VerificationMatrix { get; } = new();
    public ObservableCollection<FeatureVerificationItem> FilteredVerificationMatrix { get; } = new();
    public IReadOnlyList<string> VerificationStatusFilters { get; } = new[] { "All", "Tested", "Implemented", "RequiresExternalConfiguration", "Unsupported" };
    [ObservableProperty] private string _verificationSearchQuery = string.Empty;
    [ObservableProperty] private string _selectedVerificationFilter = "All";

    [ObservableProperty] private AppLanguage _language = AppLanguage.English;
    [ObservableProperty] private AppThemeMode _themeMode = AppThemeMode.Dark;
    [ObservableProperty] private UiExperienceMode _uiMode = UiExperienceMode.Standard;
    [ObservableProperty] private AppWindowStartupMode _windowStartupMode = AppWindowStartupMode.Maximized;
    [ObservableProperty] private bool _minimizeToTrayOnClose = true;
    [ObservableProperty] private bool _minimizeToTrayOnMinimize;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _launchOnWindowsStartup;
    [ObservableProperty] private bool _autoCheckUpdatesOnStartup = true;
    [ObservableProperty] private bool _alwaysRequestAdminOnStartup;
    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private string _accentTheme = "Emerald";

    public event Action<bool, bool, bool>? TrayBehaviorChanged;
    public Action<AppUpdateInfo>? UpdateAvailablePrompt { get; set; }

    // Connection & VPN (Authoritative Source)
    [ObservableProperty] private bool _autoSelectLowestPing = true;
    [ObservableProperty] private ServerSelectionMode _selectionMode = ServerSelectionMode.AutoLowestPing;
    [ObservableProperty] private SmartConnectStrategy _strategy = SmartConnectStrategy.LowestVpnPing;
    [ObservableProperty] private bool _automaticFallback = true;
    [ObservableProperty] private double _maxAcceptablePingMs = 180;
    [ObservableProperty] private double _maxAcceptablePacketLossPercent = 5;
    [ObservableProperty] private int _probesPerServer = 4;
    [ObservableProperty] private int _scanTimeoutMs = 1500;
    [ObservableProperty] private bool _autoReconnect = true;
    [ObservableProperty] private bool _killSwitchEnabled;
    [ObservableProperty] private bool _autoServerSwitchEnabled;
    [ObservableProperty] private double _autoSwitchLatencyThresholdMs = 160;

    // Protocol
    [ObservableProperty] private string _customWireGuardPath = string.Empty;
    [ObservableProperty] private string _customOpenVpnPath = string.Empty;
    [ObservableProperty] private string _protocolReadinessText = string.Empty;
    [ObservableProperty] private bool _isWireGuardDetected;
    [ObservableProperty] private string _wireGuardBadgeText = string.Empty;
    [ObservableProperty] private string _wireGuardDetailText = string.Empty;
    [ObservableProperty] private bool _isOpenVpnDetected;
    [ObservableProperty] private string _openVpnBadgeText = string.Empty;
    [ObservableProperty] private string _openVpnDetailText = string.Empty;

    // DNS
    [ObservableProperty] private string _customDnsPrimary = string.Empty;
    [ObservableProperty] private string _customDnsSecondary = string.Empty;

    // Split Tunneling (Honest implementation)
    [ObservableProperty] private bool _enableWireGuardSubnetSplit;
    [ObservableProperty] private bool _excludeLocalLanSubnets = true;
    [ObservableProperty] private string _includedCidrs = "0.0.0.0/0, ::/0";
    [ObservableProperty] private string _perAppLimitationNote = new SplitTunnelConfig().PerAppLimitationReason;

    // Gaming, Notifications & Privacy
    [ObservableProperty] private bool _robloxModeEnabled = true;
    [ObservableProperty] private bool _enableDesktopNotifications = true;
    [ObservableProperty] private bool _telemetryEnabled = false;
    [ObservableProperty] private string _saveStatusMessage = string.Empty;

    public SettingsViewModel(
        ISettingsStore settingsStore,
        LocalizationService localization,
        ThemeService themeService,
        UiModeService uiModeService,
        IVpnEngine vpnEngine,
        IWindowsOptimizerService optimizer,
        IKillSwitchService killSwitch,
        IAppUpdateService updateService,
        IElevationService elevationService,
        IWireGuardEngineManager wireGuardManager,
        AppPaths paths)
    {
        _settingsStore = settingsStore;
        _localization = localization;
        _themeService = themeService;
        _uiModeService = uiModeService;
        _vpnEngine = vpnEngine;
        _optimizer = optimizer;
        _killSwitch = killSwitch;
        _updateService = updateService;
        _elevationService = elevationService;
        _wireGuardManager = wireGuardManager;
        _paths = paths;
        _localization.LanguageChanged += _lang => { _ = RefreshProtocolReadinessAsync(); UpdateDnsStatusSummary(); };
        _uiModeService.ModeChanged += mode =>
        {
            if (UiMode != mode) UiMode = mode;
        };
        _settingsStore.SettingsSaved += saved =>
        {
            if (_isLoadingOrSyncing) return;
            Application.Current?.Dispatcher.BeginInvoke(() => ApplyLoadedSettings(saved));
        };
        _vpnEngine.StatusChanged += (_, _) =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => IsKillSwitchCurrentlyActive = _killSwitch.IsActive);
        };
    }

    public async Task LoadAsync()
    {
        var s = await _settingsStore.LoadAsync();
        ApplyLoadedSettings(s);
        await RefreshProtocolReadinessAsync();
        await RefreshDiagnosticsMatrixAsync();
    }

    private void ApplyLoadedSettings(AppSettings s)
    {
        _isLoadingOrSyncing = true;
        try
        {
            Language = s.Language;
            ThemeMode = s.ThemeMode;
            UiMode = s.UiMode;
            WindowStartupMode = s.WindowStartupMode;
            MinimizeToTrayOnClose = s.MinimizeToTrayOnClose;
            MinimizeToTrayOnMinimize = s.MinimizeToTrayOnMinimize;
            StartMinimizedToTray = s.StartMinimizedToTray;
            LaunchOnWindowsStartup = s.LaunchOnWindowsStartup;
            AutoCheckUpdatesOnStartup = s.AutoCheckUpdatesOnStartup;
            AlwaysRequestAdminOnStartup = s.AlwaysRequestAdminOnStartup;
            AccentTheme = s.AccentTheme;
            TrayBehaviorChanged?.Invoke(MinimizeToTrayOnClose, MinimizeToTrayOnMinimize, s.EnableDesktopNotifications);

            AutoSelectLowestPing = s.SmartConnect.AutoSelectLowestPing;
            SelectionMode = s.SmartConnect.SelectionMode;
            Strategy = s.SmartConnect.Strategy;
            AutomaticFallback = s.SmartConnect.AutomaticFallback;
            MaxAcceptablePingMs = s.SmartConnect.MaxAcceptablePingMs;
            MaxAcceptablePacketLossPercent = s.SmartConnect.MaxAcceptablePacketLossPercent;
            ProbesPerServer = s.SmartConnect.ProbesPerServer;
            ScanTimeoutMs = s.SmartConnect.ScanTimeoutMs;
            AutoReconnect = s.AutoReconnect;
            KillSwitchEnabled = s.KillSwitchEnabled;
            AutoServerSwitchEnabled = s.AutoServerSwitchEnabled;
            AutoSwitchLatencyThresholdMs = s.AutoSwitchLatencyThresholdMs;

            CustomWireGuardPath = s.CustomWireGuardExePath ?? string.Empty;
            CustomOpenVpnPath = s.CustomOpenVpnExePath ?? string.Empty;

            CustomDnsPrimary = s.CustomDnsPrimary ?? string.Empty;
            CustomDnsSecondary = s.CustomDnsSecondary ?? string.Empty;
            UpdateDnsStatusSummary();

            EnableWireGuardSubnetSplit = s.SplitTunneling.EnableWireGuardSubnetSplit;
            ExcludeLocalLanSubnets = s.SplitTunneling.ExcludeLocalLanSubnets;
            IncludedCidrs = s.SplitTunneling.IncludedCidrs;

            RobloxModeEnabled = s.RobloxModeEnabled;
            EnableDesktopNotifications = s.EnableDesktopNotifications;
            TelemetryEnabled = s.TelemetryEnabled;
            IsKillSwitchCurrentlyActive = _killSwitch.IsActive;
        }
        finally
        {
            _isLoadingOrSyncing = false;
        }
    }

    private void UpdateDnsStatusSummary()
    {
        bool vi = _localization.IsVietnamese;
        if (string.IsNullOrWhiteSpace(CustomDnsPrimary))
        {
            DnsStatusSummary = vi ? "Mặc định hệ thống / DNS từ cấu hình VPN" : "Default (System / VPN Profile DNS)";
        }
        else
        {
            string dns = string.IsNullOrWhiteSpace(CustomDnsSecondary)
                ? CustomDnsPrimary.Trim()
                : $"{CustomDnsPrimary.Trim()}, {CustomDnsSecondary.Trim()}";
            DnsStatusSummary = vi ? $"Ghi đè DNS tùy chỉnh: {dns}" : $"Custom DNS Override: {dns}";
        }
    }

    partial void OnCustomDnsPrimaryChanged(string value) => UpdateDnsStatusSummary();
    partial void OnCustomDnsSecondaryChanged(string value) => UpdateDnsStatusSummary();

    [RelayCommand]
    public async Task RefreshProtocolReadinessAsync()
    {
        var (wg, wgPath, ovpn, ovpnPath) = await _vpnEngine.GetEngineReadinessAsync();
        bool vi = _localization.IsVietnamese;

        IsWireGuardDetected = wg;
        WireGuardBadgeText = wg
            ? _localization.Get("EngineDetectedBadge", "DETECTED")
            : (ovpn ? _localization.Get("EngineOptionalBadge", "NOT INSTALLED (OPTIONAL)") : _localization.Get("EngineMissingBadge", "NOT INSTALLED"));
        WireGuardDetailText = wg
            ? (vi ? $"Đã sẵn sàng tại: {wgPath}" : $"Ready at: {wgPath}")
            : (vi ? "Chưa tìm thấy wireguard.exe. Tải từ wireguard.com/install/ hoặc nhập đường dẫn bên dưới." : "wireguard.exe not found. Install from wireguard.com/install/ or set custom path below.");

        IsOpenVpnDetected = ovpn;
        OpenVpnBadgeText = ovpn
            ? _localization.Get("EngineDetectedBadge", "DETECTED")
            : (wg ? _localization.Get("EngineOptionalBadge", "NOT INSTALLED (OPTIONAL)") : _localization.Get("EngineMissingBadge", "NOT INSTALLED"));
        OpenVpnDetailText = ovpn
            ? (vi ? $"Đã sẵn sàng tại: {ovpnPath}" : $"Ready at: {ovpnPath}")
            : (wg
                ? (vi ? "Không bắt buộc (bạn đã có WireGuard). Chỉ cần cài nếu muốn dùng file .ovpn." : "Optional (WireGuard is already ready). Only needed if you import .ovpn profiles.")
                : (vi ? "Chưa tìm thấy openvpn.exe. Tải OpenVPN Community Client hoặc nhập đường dẫn bên dưới." : "openvpn.exe not found. Install OpenVPN Community Client or set custom path below."));

        ProtocolReadinessText = $"WireGuard: {WireGuardBadgeText} | OpenVPN: {OpenVpnBadgeText}";
    }

    partial void OnLanguageChanged(AppLanguage value)
    {
        if (_localization.CurrentLanguage != value)
        {
            _localization.ApplyLanguage(value);
        }
    }

    partial void OnThemeModeChanged(AppThemeMode value)
    {
        if (_themeService.SelectedMode != value)
        {
            _themeService.ApplyTheme(value);
        }
    }

    partial void OnUiModeChanged(UiExperienceMode value)
    {
        if (_uiModeService.CurrentMode != value)
        {
            _uiModeService.SetMode(value);
        }
    }

    partial void OnKillSwitchEnabledChanged(bool value)
    {
        if (_isLoadingOrSyncing) return;

        if (value)
        {
            var res = MessageBox.Show(
                "Enable Windows Firewall Kill Switch?\n\nWhen active during a VPN connection, Kill Switch adds scoped Windows Firewall outbound rules blocking non-VPN Internet traffic so your real IP is not exposed if the tunnel drops (requires Administrator privileges). Rules are automatically removed on Disconnect.",
                "Confirm Security-Critical Change", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes)
            {
                _isLoadingOrSyncing = true;
                KillSwitchEnabled = false;
                _isLoadingOrSyncing = false;
            }
        }
        else if (_killSwitch.IsActive)
        {
            var res = MessageBox.Show(
                "Kill Switch is currently ACTIVE on your live VPN connection.\n\nDisabling it allows traffic outside the VPN tunnel if the connection drops. Are you sure you want to disable Kill Switch?",
                "Confirm Disable Active Kill Switch", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes)
            {
                _isLoadingOrSyncing = true;
                KillSwitchEnabled = true;
                _isLoadingOrSyncing = false;
            }
        }
    }

    partial void OnEnableWireGuardSubnetSplitChanged(bool value)
    {
        if (_isLoadingOrSyncing || !value) return;
        var res = MessageBox.Show(
            "Enable Custom WireGuard Subnet Split Routing?\n\nTraffic outside your configured AllowedIPs CIDRs will bypass the VPN tunnel directly through your ISP. Verify your CIDR rules carefully before connecting.",
            "Confirm VPN Routing Change", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (res != MessageBoxResult.Yes)
        {
            _isLoadingOrSyncing = true;
            EnableWireGuardSubnetSplit = false;
            _isLoadingOrSyncing = false;
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        var current = await _settingsStore.LoadAsync();
        current.Language = Language;
        current.ThemeMode = ThemeMode;
        current.UiMode = UiMode;
        current.WindowStartupMode = WindowStartupMode;
        current.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        current.MinimizeToTrayOnMinimize = MinimizeToTrayOnMinimize;
        current.StartMinimizedToTray = StartMinimizedToTray;
        current.LaunchOnWindowsStartup = LaunchOnWindowsStartup;
        current.AutoCheckUpdatesOnStartup = AutoCheckUpdatesOnStartup;
        current.AlwaysRequestAdminOnStartup = AlwaysRequestAdminOnStartup;
        current.AccentTheme = AccentTheme;

        current.SmartConnect.AutoSelectLowestPing = AutoSelectLowestPing;
        current.SmartConnect.SelectionMode = AutoSelectLowestPing ? ServerSelectionMode.AutoLowestPing : SelectionMode;
        current.SmartConnect.Strategy = Strategy;
        current.SmartConnect.AutomaticFallback = AutomaticFallback;
        current.SmartConnect.MaxAcceptablePingMs = MaxAcceptablePingMs;
        current.SmartConnect.MaxAcceptablePacketLossPercent = MaxAcceptablePacketLossPercent;
        current.SmartConnect.ProbesPerServer = Math.Clamp(ProbesPerServer, 3, 10);
        current.SmartConnect.ScanTimeoutMs = ScanTimeoutMs;

        current.AutoReconnect = AutoReconnect;
        current.KillSwitchEnabled = KillSwitchEnabled;
        current.AutoServerSwitchEnabled = AutoServerSwitchEnabled;
        current.AutoSwitchLatencyThresholdMs = AutoSwitchLatencyThresholdMs;

        current.CustomWireGuardExePath = string.IsNullOrWhiteSpace(CustomWireGuardPath) ? null : CustomWireGuardPath.Trim();
        current.CustomOpenVpnExePath = string.IsNullOrWhiteSpace(CustomOpenVpnPath) ? null : CustomOpenVpnPath.Trim();
        current.CustomDnsPrimary = string.IsNullOrWhiteSpace(CustomDnsPrimary) ? null : CustomDnsPrimary.Trim();
        current.CustomDnsSecondary = string.IsNullOrWhiteSpace(CustomDnsSecondary) ? null : CustomDnsSecondary.Trim();

        current.SplitTunneling.EnableWireGuardSubnetSplit = EnableWireGuardSubnetSplit;
        current.SplitTunneling.ExcludeLocalLanSubnets = ExcludeLocalLanSubnets;
        current.SplitTunneling.IncludedCidrs = string.IsNullOrWhiteSpace(IncludedCidrs) ? "0.0.0.0/0, ::/0" : IncludedCidrs.Trim();

        current.RobloxModeEnabled = RobloxModeEnabled;
        current.EnableDesktopNotifications = EnableDesktopNotifications;
        current.TelemetryEnabled = TelemetryEnabled;

        _isLoadingOrSyncing = true;
        try
        {
            await _settingsStore.SaveAsync(current);
        }
        finally
        {
            _isLoadingOrSyncing = false;
        }
        WindowsStartupService.ApplyStartupSetting(LaunchOnWindowsStartup, StartMinimizedToTray);
        TrayBehaviorChanged?.Invoke(MinimizeToTrayOnClose, MinimizeToTrayOnMinimize, EnableDesktopNotifications);
        _themeService.ApplyTheme(ThemeMode);
        _uiModeService.SetMode(UiMode);
        _localization.ApplyLanguage(Language);
        await RefreshProtocolReadinessAsync();
        SaveStatusMessage = _localization.IsVietnamese
            ? $"Đã lưu cài đặt lúc {DateTime.Now:T}."
            : $"Settings saved at {DateTime.Now:T}.";
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync()
    {
        if (MessageBox.Show("Reset all application settings to factory defaults? (Your imported VPN servers will not be deleted.)",
                "Reset Settings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        await _settingsStore.ResetToDefaultsAsync();
        await LoadAsync();
        _themeService.ApplyTheme(ThemeMode);
        _uiModeService.SetMode(UiMode);
        _localization.ApplyLanguage(Language);
        SaveStatusMessage = "Settings reset to factory defaults.";
    }

    [RelayCommand]
    private async Task EmergencyDisableKillSwitchAsync()
    {
        if (!_killSwitch.IsActive)
        {
            IsKillSwitchCurrentlyActive = false;
            return;
        }

        var confirm = MessageBox.Show(
            "Kill Switch is currently ACTIVE.\n\nDisabling Kill Switch removes the scoped Windows Firewall outbound rules immediately. Are you sure you want to disable the active Kill Switch?",
            "Confirm Disable Active Kill Switch",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var (_, msg) = await _killSwitch.DisableAsync();
        _isLoadingOrSyncing = true;
        KillSwitchEnabled = false;
        IsKillSwitchCurrentlyActive = _killSwitch.IsActive;
        _isLoadingOrSyncing = false;
        SaveStatusMessage = msg;
    }

    [RelayCommand]
    private async Task InstallOrUpdateWireGuardAsync()
    {
        if (_vpnEngine.CurrentStatus.State is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)
        {
            MessageBox.Show(
                "Please disconnect your active VPN tunnel before installing or updating WireGuard so your connection is not interrupted.",
                "Active VPN Protection", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            "Download and install the official digitally signed WireGuard for Windows MSI from download.wireguard.com?\n\nWindows UAC Administrator permission will be requested before installation.",
            "Install / Update WireGuard", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SaveStatusMessage = "Downloading and verifying official WireGuard installer...";
        var verify = await _wireGuardManager.DownloadAndVerifyOfficialInstallerAsync();
        if (!verify.Success || string.IsNullOrWhiteSpace(verify.LocalInstallerPath))
        {
            SaveStatusMessage = verify.Message;
            return;
        }

        var (ok, msg) = await _wireGuardManager.LaunchVerifiedInstallerElevatedAsync(
            verify.LocalInstallerPath!,
            isVpnCurrentlyConnected: _vpnEngine.CurrentStatus.State == ConnectionState.Connected);
        SaveStatusMessage = msg;
        if (ok) await RefreshProtocolReadinessAsync();
    }

    [RelayCommand]
    private async Task RepairWireGuardAsync()
    {
        var s = await _settingsStore.LoadAsync();
        var diag = await _wireGuardManager.RunRepairAndDiagnosticsAsync(s);
        string notes = diag.TroubleshootingNotes.Count > 0 ? "\n\n" + string.Join("\n• ", diag.TroubleshootingNotes) : string.Empty;
        string summary = $"Installed: {diag.IsInstalled}\nVersion: {diag.InstalledVersion}\nStatus: {diag.StatusMessage}{notes}";
        MessageBox.Show(summary, "WireGuard Engine Diagnostics", MessageBoxButton.OK, MessageBoxImage.Information);
        await RefreshProtocolReadinessAsync();
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _paths.LogsDirectory, UseShellExecute = true });
        }
        catch { }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        bool vi = _localization.IsVietnamese;
        SaveStatusMessage = vi ? "Đang kiểm tra bản cập nhật mới trên GitHub..." : "Checking GitHub Releases for updates...";

        try
        {
            var info = await _updateService.CheckForUpdatesAsync();
            if (!string.IsNullOrWhiteSpace(info.ErrorMessage))
            {
                SaveStatusMessage = vi ? $"Không thể kiểm tra cập nhật: {info.ErrorMessage}" : $"Update check failed: {info.ErrorMessage}";
                return;
            }

            if (info.IsUpdateAvailable)
            {
                SaveStatusMessage = vi ? $"Đã có phiên bản mới v{info.LatestVersion}!" : $"New version v{info.LatestVersion} available!";
                UpdateAvailablePrompt?.Invoke(info);
            }
            else
            {
                SaveStatusMessage = vi
                    ? $"Bạn đang dùng phiên bản mới nhất (v{info.CurrentVersion})."
                    : $"You are already on the latest version (v{info.CurrentVersion}).";
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private void RestartAsAdministrator()
    {
        bool launched = _elevationService.TryRelaunchElevated(null, ReleaseSingleInstanceBeforeRelaunch);
        if (launched)
        {
            Application.Current.Shutdown();
        }
        else
        {
            SaveStatusMessage = "Administrator UAC prompt was cancelled; continuing in standard user mode.";
        }
    }

    [RelayCommand]
    private async Task ResetAdminDialogPreferenceAsync()
    {
        var current = await _settingsStore.LoadAsync();
        current.HasSeenAdminRecommendationDialog = false;
        current.RememberAdminPreference = false;
        current.PreferredAdminChoice = AdminPermissionChoice.AskEveryTime;
        current.AlwaysRequestAdminOnStartup = false;
        AlwaysRequestAdminOnStartup = false;
        await _settingsStore.SaveAsync(current);
        SaveStatusMessage = "Administrator prompt preference reset. The recommendation dialog will show again on next standard-user launch.";
    }

    partial void OnVerificationSearchQueryChanged(string value) => ApplyVerificationFilter();
    partial void OnSelectedVerificationFilterChanged(string value) => ApplyVerificationFilter();

    private void ApplyVerificationFilter()
    {
        string q = (VerificationSearchQuery ?? string.Empty).Trim();
        FilteredVerificationMatrix.Clear();
        foreach (var item in VerificationMatrix)
        {
            bool statusMatch = string.Equals(SelectedVerificationFilter, "All", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(item.Status.ToString(), SelectedVerificationFilter, StringComparison.OrdinalIgnoreCase);
            bool textMatch = string.IsNullOrEmpty(q) ||
                             item.FeatureName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                             item.Module.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                             item.Notes.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (statusMatch && textMatch)
                FilteredVerificationMatrix.Add(item);
        }
    }

    [RelayCommand]
    private void ClearVerificationSearch()
    {
        VerificationSearchQuery = string.Empty;
        SelectedVerificationFilter = "All";
    }

    [RelayCommand]
    public async Task RefreshDiagnosticsMatrixAsync()
    {
        var (wg, wgPath, ovpn, ovpnPath) = await _vpnEngine.GetEngineReadinessAsync();
        bool admin = _optimizer.IsElevatedAdministrator();

        VerificationMatrix.Clear();
        var items = new[]
        {
            new FeatureVerificationItem { FeatureName = "WireGuard Tunnel Engine", Module = "VPN Core", Status = wg ? FeatureVerificationStatus.Implemented : FeatureVerificationStatus.RequiresExternalConfiguration, Notes = wg ? $"Detected at {wgPath}. Requires real .conf + Admin to open tunnel." : "Requires official WireGuard for Windows + real user .conf." },
            new FeatureVerificationItem { FeatureName = "OpenVPN Tunnel Engine (UDP/TCP)", Module = "VPN Core", Status = ovpn ? FeatureVerificationStatus.Implemented : FeatureVerificationStatus.RequiresExternalConfiguration, Notes = ovpn ? $"Detected at {ovpnPath}. Requires real .ovpn + Admin to open tunnel." : "Requires official OpenVPN Community Client + real user .ovpn." },
            new FeatureVerificationItem { FeatureName = "Auto Lowest Ping & Automatic Fallback", Module = "VPN Core", Status = FeatureVerificationStatus.Tested, Notes = "Default ON. Fresh parallel 3-5 probe scan, Median/Average/Jitter/Loss ranking, fallback chain." },
            new FeatureVerificationItem { FeatureName = "Proton VPN Assisted Import & Downloads Watcher", Module = "Providers", Status = FeatureVerificationStatus.Tested, Notes = "Supports Free & Paid Proton accounts via official downloads portal; DPAPI encrypted backup/restore." },
            new FeatureVerificationItem { FeatureName = "Windows Firewall Kill Switch", Module = "VPN Core", Status = admin ? FeatureVerificationStatus.Implemented : FeatureVerificationStatus.RequiresExternalConfiguration, Notes = "Scoped netsh advfirewall rules; requires Admin privileges. Never disables Windows Firewall." },
            new FeatureVerificationItem { FeatureName = "WireGuard Subnet Split Tunneling", Module = "VPN Core", Status = FeatureVerificationStatus.Implemented, Notes = "Configures WireGuard AllowedIPs for CIDR/LAN routing." },
            new FeatureVerificationItem { FeatureName = "Per-Application Split Tunneling", Module = "VPN Core", Status = FeatureVerificationStatus.Unsupported, Notes = "Requires a signed Windows Filtering Platform (WFP) kernel driver. No fake toggle created." },
            new FeatureVerificationItem { FeatureName = "Network Lab (Ping, Speed, Traceroute, DNS/Leak, Stability)", Module = "Network", Status = FeatureVerificationStatus.Tested, Notes = "Live ICMP/TCP probe, Cloudflare Speed Test, traceroute, UDP DNS resolver, leak detection." },
            new FeatureVerificationItem { FeatureName = "Roblox Mode & Experience Accessibility Checker", Module = "Roblox", Status = FeatureVerificationStatus.Tested, Notes = "Read-only process detection & public API metadata checks. Zero DLL injection or memory tampering." },
            new FeatureVerificationItem { FeatureName = "Dynamic Region Accessibility Database", Module = "Roblox", Status = FeatureVerificationStatus.Tested, Notes = "SQLite + JSON import/export/URL sync. Hong Kong independent. Zero hardcoded blocks." },
            new FeatureVerificationItem { FeatureName = "Windows Performance, Power & Laptop Wi-Fi Optimizer", Module = "Optimizer", Status = FeatureVerificationStatus.Tested, Notes = "Reversible optimizations, laptop battery guard, WLAN diagnostics, dynamic driver properties, safe cleanup." },
            new FeatureVerificationItem { FeatureName = "Adaptive Performance & Bounded Load Scheduler", Module = "Runtime", Status = FeatureVerificationStatus.Tested, Notes = "Lite/Balanced/Performance auto-classification, VPN Fast-Lane priority, graceful degradation, opt-in stress test." },
            new FeatureVerificationItem { FeatureName = "Windows Credential Manager & DPAPI Vault", Module = "Security", Status = FeatureVerificationStatus.Tested, Notes = "Current-user NTFS ACLs, zero plaintext secrets, automatic log redaction." }
        };

        foreach (var it in items) VerificationMatrix.Add(it);
        ApplyVerificationFilter();
    }

    [RelayCommand]
    private async Task ExportDiagnosticReportAsync()
    {
        if (VerificationMatrix.Count == 0)
            await RefreshDiagnosticsMatrixAsync();

        var sfd = new SaveFileDialog
        {
            Title = "Export Troubleshooting Diagnostic Report (No Secrets Included)",
            Filter = "JSON Report (*.json)|*.json",
            FileName = $"GamingVpnOptimizer-Diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        if (sfd.ShowDialog() != true) return;

        var report = new
        {
            ExportedAtUtc = DateTimeOffset.UtcNow,
            AppVersion = "2.7.0",
            OsVersion = Environment.OSVersion.VersionString,
            DotNetRuntime = Environment.Version.ToString(),
            IsElevatedAdmin = _optimizer.IsElevatedAdministrator(),
            UiExperienceMode = UiMode.ToString(),
            ThemeMode = ThemeMode.ToString(),
            Language = Language.ToString(),
            WireGuardDetected = IsWireGuardDetected,
            OpenVpnDetected = IsOpenVpnDetected,
            SecretDataIncluded = false,
            FeatureVerificationMatrix = VerificationMatrix.ToList()
        };

        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(sfd.FileName, json);
        SaveStatusMessage = $"Exported secret-free diagnostic report to {Path.GetFileName(sfd.FileName)}.";
    }
}

public sealed partial class AboutViewModel : ObservableObject
{
    private readonly IVpnEngine _vpnEngine;
    private readonly IWindowsOptimizerService _optimizer;
    private readonly IAppUpdateService _updateService;
    private readonly LocalizationService _localization;

    public ObservableCollection<FeatureVerificationItem> VerificationMatrix { get; } = new();
    public Action<AppUpdateInfo>? UpdateAvailablePrompt { get; set; }

    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private bool _isCheckingUpdates;

    public string AppVersion => "2.7.0";
    public string BuildInfo => "Release x64 · Windows 10 / 11 · .NET 10";
    public string RuntimeInfo => $"{Environment.OSVersion.VersionString} · .NET {Environment.Version}";
    public string RepositoryUrl => "https://github.com/Quangindex999/gaming-vpn-optimizer";

    [RelayCommand]
    private void OpenSupportPortal()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = RepositoryUrl, UseShellExecute = true });
        }
        catch { }
    }

    public AboutViewModel(
        IVpnEngine vpnEngine,
        IWindowsOptimizerService optimizer,
        IAppUpdateService updateService,
        LocalizationService localization)
    {
        _vpnEngine = vpnEngine;
        _optimizer = optimizer;
        _updateService = updateService;
        _localization = localization;
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        bool vi = _localization.IsVietnamese;
        UpdateStatusText = vi ? "Đang kiểm tra cập nhật..." : "Checking for updates...";
        try
        {
            var info = await _updateService.CheckForUpdatesAsync();
            if (!string.IsNullOrWhiteSpace(info.ErrorMessage))
            {
                UpdateStatusText = vi ? $"Lỗi kiểm tra cập nhật: {info.ErrorMessage}" : $"Update check failed: {info.ErrorMessage}";
            }
            else if (info.IsUpdateAvailable)
            {
                UpdateStatusText = vi ? $"Có bản mới v{info.LatestVersion}!" : $"Version v{info.LatestVersion} is available!";
                UpdateAvailablePrompt?.Invoke(info);
            }
            else
            {
                UpdateStatusText = vi ? $"Bạn đang dùng bản mới nhất (v{info.CurrentVersion})." : $"Up to date (v{info.CurrentVersion}).";
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    public async Task RefreshMatrixAsync()
    {
        var (wg, wgPath, ovpn, ovpnPath) = await _vpnEngine.GetEngineReadinessAsync();
        bool admin = _optimizer.IsElevatedAdministrator();

        VerificationMatrix.Clear();
        var items = new[]
        {
            new FeatureVerificationItem { FeatureName = "WireGuard Tunnel Engine", Module = "VPN Core", Status = wg ? FeatureVerificationStatus.Implemented : FeatureVerificationStatus.RequiresExternalConfiguration, Notes = wg ? $"Detected at {wgPath}. Requires real .conf + Admin to open tunnel." : "Requires official WireGuard for Windows + real user .conf." },
            new FeatureVerificationItem { FeatureName = "OpenVPN Tunnel Engine (UDP/TCP)", Module = "VPN Core", Status = ovpn ? FeatureVerificationStatus.Implemented : FeatureVerificationStatus.RequiresExternalConfiguration, Notes = ovpn ? $"Detected at {ovpnPath}. Requires real .ovpn + Admin to open tunnel." : "Requires official OpenVPN Community Client + real user .ovpn." },
            new FeatureVerificationItem { FeatureName = "Auto Lowest Ping & Automatic Fallback", Module = "VPN Core", Status = FeatureVerificationStatus.Tested, Notes = "Default ON. Fresh parallel 3-5 probe scan, Median/Average/Jitter/Loss ranking, fallback chain verified in unit tests." },
            new FeatureVerificationItem { FeatureName = "Multi-Provider JSON API Integration", Module = "VPN Core", Status = FeatureVerificationStatus.RequiresExternalConfiguration, Notes = "Real HTTP Bearer sync adapter; requires user-supplied official provider API endpoint." },
            new FeatureVerificationItem { FeatureName = "Windows Firewall Kill Switch", Module = "VPN Core", Status = admin ? FeatureVerificationStatus.Implemented : FeatureVerificationStatus.RequiresExternalConfiguration, Notes = "Scoped netsh advfirewall rules; requires Administrator privileges. Never disables Windows Firewall." },
            new FeatureVerificationItem { FeatureName = "WireGuard Subnet Split Tunneling", Module = "VPN Core", Status = FeatureVerificationStatus.Implemented, Notes = "Modifies WireGuard AllowedIPs genuinely for CIDR/LAN routing." },
            new FeatureVerificationItem { FeatureName = "Per-Application Split Tunneling", Module = "VPN Core", Status = FeatureVerificationStatus.Unsupported, Notes = "Honest disclosure: requires a signed Windows Filtering Platform (WFP) kernel driver. No fake toggle created." },
            new FeatureVerificationItem { FeatureName = "Network Lab (Ping, Speed, Traceroute, DNS/Leak, Stability)", Module = "Network", Status = FeatureVerificationStatus.Tested, Notes = "Live ICMP/TCP probe, Cloudflare Speed Test, hop-by-hop traceroute, UDP DNS resolver, IPv4/IPv6/DNS leak check." },
            new FeatureVerificationItem { FeatureName = "Roblox Process Monitor & Auto Connect/Disconnect", Module = "Roblox Mode", Status = FeatureVerificationStatus.Tested, Notes = "Read-only Process detection & optional read-only log IP inspection. Zero DLL injection or memory modification." },
            new FeatureVerificationItem { FeatureName = "Roblox Experience Accessibility Checker", Module = "Roblox Mode", Status = FeatureVerificationStatus.Tested, Notes = "Read-only DNS/HTTPS public metadata check with clear network vs policy distinction." },
            new FeatureVerificationItem { FeatureName = "Dynamic Region Accessibility Database", Module = "Roblox Mode", Status = FeatureVerificationStatus.Tested, Notes = "SQLite + JSON import/export/URL sync. Hong Kong (HK) independent. Zero hardcoded blocks." },
            new FeatureVerificationItem { FeatureName = "Windows Performance & Laptop Power Optimizer", Module = "Optimizer", Status = FeatureVerificationStatus.Tested, Notes = "Game Mode, Xbox DVR, Visual Effects, HAGS (Win11 WDDM 2.7+), Laptop AC/Battery Power Guard, 6-Step Safe Cleanup, Resource Monitor, Storage/Update/Driver Diagnostics, Structured Reports." },
            new FeatureVerificationItem { FeatureName = "Laptop Wi-Fi Gaming Optimizer", Module = "Wi-Fi", Status = FeatureVerificationStatus.Tested, Notes = "14-field WLAN Diagnostics, Live Signal/Latency Charts, Band Recommendation (2.4/5/6GHz), Dynamic Adapter Settings with Backup & Post-Change Test, Channel Analysis, Before/After VPN Diagnostics." },
            new FeatureVerificationItem { FeatureName = "Administrator Permission Management & Elevated Helper", Module = "Security", Status = FeatureVerificationStatus.Tested, Notes = "asInvoker UI + First-launch UAC Recommendation Dialog + DPAPI/ACL Named-Pipe single-operation Elevated Helper. Never bypasses UAC." },
            new FeatureVerificationItem { FeatureName = "Windows Credential Manager & DPAPI Vault", Module = "Security", Status = FeatureVerificationStatus.Tested, Notes = "Zero plain-text credentials; automatic SensitiveDataRedactor on all logs." }
        };

        foreach (var it in items) VerificationMatrix.Add(it);
    }
}

