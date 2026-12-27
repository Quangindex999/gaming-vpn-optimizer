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
    private readonly IWindowsOptimizerService _optimizer;
    private readonly IVpnEngine _vpnEngine;

    public DashboardViewModel Dashboard { get; }
    public ServersViewModel Servers { get; }
    public SmartConnectViewModel SmartConnect { get; }
    public NetworkLabViewModel NetworkLab { get; }
    public RobloxModeViewModel RobloxMode { get; }
    public WindowsOptimizerViewModel Optimizer { get; }
    public WifiOptimizerViewModel WifiOptimizer { get; }
    public ProfilesViewModel Profiles { get; }
    public HistoryViewModel History { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }

    [ObservableProperty] private object? _currentViewModel;
    [ObservableProperty] private string _activeNavKey = "Dashboard";
    [ObservableProperty] private bool _isElevatedAdmin;
    [ObservableProperty] private bool _isSidebarCollapsed;
    [ObservableProperty] private double _sidebarWidth = 220;
    [ObservableProperty] private string _themeChipText = "Dark";
    [ObservableProperty] private string _languageChipText = "EN";
    [ObservableProperty] private ConnectionState _headerVpnState = ConnectionState.Disconnected;
    [ObservableProperty] private string _headerVpnLabel = "VPN Disconnected";
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private string _updateAvailableButtonText = string.Empty;
    private AppUpdateInfo? _pendingUpdateInfo;
    public Action<AppUpdateInfo>? OpenUpdateDialogAction { get; set; }

    public MainViewModel(
        ISettingsStore settingsStore,
        LocalizationService localization,
        ThemeService themeService,
        IWindowsOptimizerService optimizer,
        IVpnEngine vpnEngine,
        DashboardViewModel dashboard,
        ServersViewModel servers,
        SmartConnectViewModel smartConnect,
        NetworkLabViewModel networkLab,
        RobloxModeViewModel robloxMode,
        WindowsOptimizerViewModel optimizerVm,
        WifiOptimizerViewModel wifiOptimizerVm,
        ProfilesViewModel profiles,
        HistoryViewModel history,
        SettingsViewModel settings,
        AboutViewModel about)
    {
        _settingsStore = settingsStore;
        _localization = localization;
        _themeService = themeService;
        _optimizer = optimizer;
        _vpnEngine = vpnEngine;

        Dashboard = dashboard;
        Servers = servers;
        SmartConnect = smartConnect;
        NetworkLab = networkLab;
        RobloxMode = robloxMode;
        Optimizer = optimizerVm;
        WifiOptimizer = wifiOptimizerVm;
        Profiles = profiles;
        History = history;
        Settings = settings;
        About = about;

        Dashboard.NavigateToSmartConnect = () => Navigate("SmartConnect");
        Dashboard.NavigateToOptimizer = () => Navigate("Optimizer");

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
        };

        _themeService.EffectiveThemeChanged += _ => UpdateThemeChipText();

        CurrentViewModel = Dashboard;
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
        UpdateThemeChipText();
        _localization.ApplyLanguage(s.Language);
        LanguageChipText = s.Language == AppLanguage.Vietnamese ? "VI" : "EN";

        await Task.WhenAll(
            SafeRunAsync(() => Dashboard.InitializeAsync()),
            SafeRunAsync(() => Servers.LoadAsync()),
            SafeRunAsync(() => SmartConnect.LoadAsync()),
            SafeRunAsync(() => NetworkLab.LoadAsync()),
            SafeRunAsync(() => RobloxMode.LoadAsync()),
            SafeRunAsync(() => Optimizer.LoadAsync()),
            SafeRunAsync(() => WifiOptimizer.LoadAsync()),
            SafeRunAsync(() => Profiles.LoadAsync()),
            SafeRunAsync(() => History.LoadAsync()),
            SafeRunAsync(() => Settings.LoadAsync()),
            SafeRunAsync(() => About.RefreshMatrixAsync()));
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

        CurrentViewModel = key switch
        {
            "Dashboard" => Dashboard,
            "Servers" => Servers,
            "SmartConnect" => SmartConnect,
            "NetworkLab" => NetworkLab,
            "RobloxMode" => RobloxMode,
            "Optimizer" => Optimizer,
            "WifiOptimizer" => WifiOptimizer,
            "Profiles" => Profiles,
            "History" => History,
            "Settings" => Settings,
            "About" => About,
            _ => Dashboard
        };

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
    private async Task CycleThemeAsync()
    {
        var s = await _settingsStore.LoadAsync();
        s.ThemeMode = s.ThemeMode switch
        {
            AppThemeMode.Dark => AppThemeMode.Light,
            AppThemeMode.Light => AppThemeMode.System,
            _ => AppThemeMode.Dark
        };
        await _settingsStore.SaveAsync(s);
        _themeService.ApplyTheme(s.ThemeMode);
        Settings.ThemeMode = s.ThemeMode;
        UpdateThemeChipText();
    }

    private void UpdateThemeChipText()
    {
        bool vi = _localization.IsVietnamese;
        ThemeChipText = _themeService.SelectedMode switch
        {
            AppThemeMode.Light => vi ? "Sáng" : "Light",
            AppThemeMode.Dark => vi ? "Tối" : "Dark",
            _ => vi ? "Hệ thống" : "System"
        };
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

