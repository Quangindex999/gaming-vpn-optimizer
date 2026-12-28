using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISettingsStore _settingsStore;
    private readonly LocalizationService _localization;
    private readonly ThemeService _themeService;
    private readonly UiModeService _uiModeService;
    private readonly IWindowsOptimizerService _optimizer;
    private readonly IVpnEngine _vpnEngine;

    public UiModeService UiMode => _uiModeService;
    public DashboardViewModel Dashboard { get; }
    public ServersViewModel Servers { get; }
    public SmartConnectViewModel SmartConnect { get; }
    public NetworkLabViewModel NetworkLab { get; }
    public RobloxModeViewModel RobloxMode { get; }
    public WindowsOptimizerViewModel Optimizer { get; }
    public WifiOptimizerViewModel WifiOptimizer { get; }
    public PerformanceDashboardViewModel Performance { get; }
    public ProfilesViewModel Profiles { get; }
    public HistoryViewModel History { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }

    [ObservableProperty] private object? _currentViewModel;
    [ObservableProperty] private string _activeNavKey = "Dashboard";
    [ObservableProperty] private bool _isElevatedAdmin;
    [ObservableProperty] private bool _isSidebarCollapsed;
    [ObservableProperty] private double _sidebarWidth = 220;
    [ObservableProperty] private AppThemeMode _selectedThemeMode = AppThemeMode.Dark;
    [ObservableProperty] private bool _isLightThemeSelected;
    [ObservableProperty] private bool _isDarkThemeSelected = true;
    [ObservableProperty] private bool _isSystemThemeSelected;
    [ObservableProperty] private bool _isThemePopupOpen;
    [ObservableProperty] private string _themeTooltipText = "Theme: Dark";
    [ObservableProperty] private string _languageChipText = "EN";
    [ObservableProperty] private ConnectionState _headerVpnState = ConnectionState.Disconnected;
    [ObservableProperty] private string _headerVpnLabel = "VPN Disconnected";
    [ObservableProperty] private bool _showHeaderVpnStatus;
    [ObservableProperty] private string _uiModeChipText = "Standard";
    [ObservableProperty] private string _uiModeTooltipText = "Standard Mode — Click to switch to Advanced Mode";
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private string _updateAvailableButtonText = string.Empty;
    private readonly HashSet<string> _loadedPages = new(StringComparer.OrdinalIgnoreCase);
    private AppUpdateInfo? _pendingUpdateInfo;
    public Action<AppUpdateInfo>? OpenUpdateDialogAction { get; set; }

    public MainViewModel(
        ISettingsStore settingsStore,
        LocalizationService localization,
        ThemeService themeService,
        UiModeService uiModeService,
        IWindowsOptimizerService optimizer,
        IVpnEngine vpnEngine,
        DashboardViewModel dashboard,
        ServersViewModel servers,
        SmartConnectViewModel smartConnect,
        NetworkLabViewModel networkLab,
        RobloxModeViewModel robloxMode,
        WindowsOptimizerViewModel optimizerVm,
        WifiOptimizerViewModel wifiOptimizerVm,
        PerformanceDashboardViewModel performanceVm,
        ProfilesViewModel profiles,
        HistoryViewModel history,
        SettingsViewModel settings,
        AboutViewModel about)
    {
        _settingsStore = settingsStore;
        _localization = localization;
        _themeService = themeService;
        _uiModeService = uiModeService;
        _optimizer = optimizer;
        _vpnEngine = vpnEngine;

        Dashboard = dashboard;
        Servers = servers;
        SmartConnect = smartConnect;
        NetworkLab = networkLab;
        RobloxMode = robloxMode;
        Optimizer = optimizerVm;
        WifiOptimizer = wifiOptimizerVm;
        Performance = performanceVm;
        Profiles = profiles;
        History = history;
        Settings = settings;
        About = about;

        Dashboard.NavigateToSmartConnect = () => Navigate("SmartConnect");
        Dashboard.NavigateToOptimizer = () => Navigate("Optimizer");
        Dashboard.NavigateToProtocolSettings = () =>
        {
            Settings.SelectedTabIndex = 2;
            Navigate("Settings");
        };
        Performance.NavigateToOptimizer = () => Navigate("Optimizer");
        SmartConnect.NavigateToSettings = () =>
        {
            Settings.SelectedTabIndex = 1;
            Navigate("Settings");
        };

        _vpnEngine.StatusChanged += (_, s) =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => UpdateHeaderVpnLabel(s));
        };

        _localization.LanguageChanged += lang =>
        {
            LanguageChipText = lang == AppLanguage.Vietnamese ? "VI" : "EN";
            UpdateHeaderVpnLabel(_vpnEngine.CurrentStatus);
            RefreshUpdateButtonText();
            UpdateThemeChipText();
            UpdateUiModeChipText();
        };

        _themeService.EffectiveThemeChanged += _ => UpdateThemeIndicators();
        _uiModeService.ModeChanged += _ => UpdateUiModeChipText();

        CurrentViewModel = Dashboard;
        ShowHeaderVpnStatus = false; // Avoid duplicating VPN status on Dashboard
        UpdateUiModeChipText();
    }

    private void UpdateHeaderVpnLabel(VpnTunnelStatus s)
    {
        HeaderVpnState = s.State;
        if (s.State == ConnectionState.Connected && s.ActiveServer is not null)
        {
            HeaderVpnLabel = $"VPN: {s.ActiveServer.Name} ({s.CurrentLatencyMs?.ToString("F0") ?? "—"} ms)";
        }
        else if (s.State == ConnectionState.Disconnected)
        {
            HeaderVpnLabel = _localization.Get("HeaderVpnDisconnected", "VPN Disconnected");
        }
        else
        {
            HeaderVpnLabel = $"VPN: {s.State}";
        }
    }

    public async Task InitializeAsync()
    {
        IsElevatedAdmin = _optimizer.IsElevatedAdministrator();
        var s = await _settingsStore.LoadAsync();
        _themeService.ApplyTheme(s.ThemeMode);
        _uiModeService.SetMode(s.UiMode);
        UpdateThemeIndicators();
        UpdateUiModeChipText();
        _localization.ApplyLanguage(s.Language);
        LanguageChipText = s.Language == AppLanguage.Vietnamese ? "VI" : "EN";

        // Module 6A: Lazy Page Loading — initialize only Dashboard + Settings at startup to minimize RAM & CPU on weak PCs.
        // Secondary tabs load on demand the first time the user navigates to them.
        await Task.WhenAll(
            SafeRunAsync(() => Dashboard.InitializeAsync()),
            SafeRunAsync(() => Settings.LoadAsync()));
        _loadedPages.Add("Dashboard");
        _loadedPages.Add("Settings");
    }

    private void EnsurePageLoaded(string key)
    {
        if (!_loadedPages.Add(key)) return;
        _ = key switch
        {
            "Servers" => SafeRunAsync(() => Servers.LoadAsync()),
            "SmartConnect" => SafeRunAsync(() => SmartConnect.LoadAsync()),
            "NetworkLab" => SafeRunAsync(() => NetworkLab.LoadAsync()),
            "RobloxMode" => SafeRunAsync(() => RobloxMode.LoadAsync()),
            "Optimizer" => SafeRunAsync(() => Optimizer.LoadAsync()),
            "WifiOptimizer" => SafeRunAsync(() => WifiOptimizer.LoadAsync()),
            "Performance" => SafeRunAsync(() => Performance.LoadAsync()),
            "Profiles" => SafeRunAsync(() => Profiles.LoadAsync()),
            "History" => SafeRunAsync(() => History.LoadAsync()),
            "About" => SafeRunAsync(() => About.RefreshMatrixAsync()),
            _ => Task.CompletedTask
        };
    }

    private static async Task SafeRunAsync(Func<Task> action)
    {
        try { await action(); } catch { }
    }

    [RelayCommand]
    private void Navigate(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        ActiveNavKey = key;
        ShowHeaderVpnStatus = !string.Equals(key, "Dashboard", StringComparison.OrdinalIgnoreCase);

        CurrentViewModel = key switch
        {
            "Dashboard" => Dashboard,
            "Servers" => Servers,
            "SmartConnect" => SmartConnect,
            "NetworkLab" => NetworkLab,
            "RobloxMode" => RobloxMode,
            "Optimizer" => Optimizer,
            "WifiOptimizer" => WifiOptimizer,
            "Performance" => Performance,
            "Profiles" => Profiles,
            "History" => History,
            "Settings" => Settings,
            "About" => About,
            _ => Dashboard
        };

        EnsurePageLoaded(key);
        if (key == "History") _ = History.LoadAsync();
        if (key == "About") _ = About.RefreshMatrixAsync();
        if (key == "Dashboard") _ = Dashboard.RefreshEngineReadinessAsync();
    }

    public void SetPendingUpdate(AppUpdateInfo info)
    {
        if (!info.IsUpdateAvailable) return;
        _pendingUpdateInfo = info;
        IsUpdateAvailable = true;
        RefreshUpdateButtonText();
    }

    private void RefreshUpdateButtonText()
    {
        if (_pendingUpdateInfo is null || !IsUpdateAvailable) return;
        UpdateAvailableButtonText = _localization.IsVietnamese
            ? $"Cập Nhật Ngay (v{_pendingUpdateInfo.LatestVersion})"
            : $"Update Now (v{_pendingUpdateInfo.LatestVersion})";
    }

    [RelayCommand]
    private void OpenPendingUpdate()
    {
        if (_pendingUpdateInfo is not null)
            OpenUpdateDialogAction?.Invoke(_pendingUpdateInfo);
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        SidebarWidth = IsSidebarCollapsed ? 56 : 220;
    }

    [RelayCommand]
    private async Task SelectThemeAsync(string? modeName)
    {
        if (!Enum.TryParse<AppThemeMode>(modeName, ignoreCase: true, out var mode))
            return;

        IsThemePopupOpen = false;
        var s = await _settingsStore.LoadAsync();
        s.ThemeMode = mode;
        await _settingsStore.SaveAsync(s);
        _themeService.ApplyTheme(mode);
        Settings.ThemeMode = mode;
        UpdateThemeIndicators();
    }

    public void UpdateThemeIndicators()
    {
        SelectedThemeMode = _themeService.SelectedMode;
        IsLightThemeSelected = SelectedThemeMode == AppThemeMode.Light;
        IsDarkThemeSelected = SelectedThemeMode == AppThemeMode.Dark;
        IsSystemThemeSelected = SelectedThemeMode == AppThemeMode.System;

        bool vi = _localization.IsVietnamese;
        string effectiveLabel = _themeService.IsEffectiveDark
            ? (vi ? "Tối" : "Dark")
            : (vi ? "Sáng" : "Light");
        ThemeTooltipText = SelectedThemeMode switch
        {
            AppThemeMode.Light => vi ? "Giao diện: Sáng (Nhấn để đổi)" : "Theme: Light (Click to change)",
            AppThemeMode.Dark => vi ? "Giao diện: Tối (Nhấn để đổi)" : "Theme: Dark (Click to change)",
            _ => vi
                ? $"Giao diện: Theo hệ thống (Windows: {effectiveLabel})"
                : $"Theme: System (Windows: {effectiveLabel})"
        };
    }

    private void UpdateThemeChipText() => UpdateThemeIndicators();

    [RelayCommand]
    private async Task ToggleUiModeAsync()
    {
        var next = _uiModeService.ToggleMode();
        var s = await _settingsStore.LoadAsync();
        s.UiMode = next;
        await _settingsStore.SaveAsync(s);
        Settings.UiMode = next;
        UpdateUiModeChipText();
    }

    public void UpdateUiModeChipText()
    {
        bool vi = _localization.IsVietnamese;
        bool adv = _uiModeService.IsAdvancedMode;
        UiModeChipText = adv
            ? (vi ? "Nâng cao" : "Advanced")
            : (vi ? "Chuẩn" : "Standard");
        UiModeTooltipText = adv
            ? (vi ? "Đang ở Chế Độ Nâng Cao (hiển thị đầy đủ công cụ kỹ thuật). Nhấn để về Chế Độ Chuẩn." : "Advanced Mode active (showing technical diagnostics & controls). Click to switch to Standard Mode.")
            : (vi ? "Đang ở Chế Độ Chuẩn (gọn gàng cho người dùng phổ thông). Nhấn để mở Chế Độ Nâng Cao." : "Standard Mode active (clean everyday interface). Click to reveal Advanced controls.");
    }

    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        var s = await _settingsStore.LoadAsync();
        s.Language = s.Language == AppLanguage.English ? AppLanguage.Vietnamese : AppLanguage.English;
        await _settingsStore.SaveAsync(s);
        _localization.ApplyLanguage(s.Language);
        LanguageChipText = s.Language == AppLanguage.Vietnamese ? "VI" : "EN";
        Settings.Language = s.Language;
    }
}

