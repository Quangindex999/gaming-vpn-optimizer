using System.IO;
using System.Threading;
using System.Windows;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.App.ViewModels;
using GamingVpnOptimizer.App.Views;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Network;
using GamingVpnOptimizer.Optimizer;
using GamingVpnOptimizer.Roblox;
using GamingVpnOptimizer.Security;
using GamingVpnOptimizer.VpnCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace GamingVpnOptimizer.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\GamingVpnOptimizer_SingleInstance_Mutex";
    private const string WakeWindowEventName = "Local\\GamingVpnOptimizer_WakeWindow_Event";

    private ServiceProvider? _serviceProvider;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _wakeListenerCts;
    private MainWindow? _mainWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        var startupWatch = System.Diagnostics.Stopwatch.StartNew();
        // Headless single-operation Elevated Helper mode (--elevated-helper <pipeName> <tokenFile>)
        if (e.Args.Length >= 3 && e.Args[0].Equals("--elevated-helper", StringComparison.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await ElevatedHelperHost.RunAsync(e.Args[1], e.Args[2]);
            Shutdown(code);
            return;
        }

        // Visual QA screenshot capture mode (--qa-capture <outputDir>)
        if (e.Args.Length >= 2 && e.Args[0].Equals("--qa-capture", StringComparison.OrdinalIgnoreCase))
        {
            await RunQaVisualCaptureAsync(e.Args[1]);
            Shutdown(0);
            return;
        }

        // Single-instance check: if already running (e.g. minimized in tray), wake existing window and exit cleanly
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(WakeWindowEventName);
                existingEvent.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var paths = new AppPaths();
        var redactor = new SensitiveDataRedactor();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.With(new RedactingLogEnricher(redactor))
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "app-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        DispatcherUnhandledException += (_, exArgs) =>
        {
            Log.Error(exArgs.Exception, "Unhandled UI exception: {Msg}", redactor.Redact(exArgs.Exception.Message));
            MessageBox.Show($"An unexpected error occurred and was logged safely:\n{redactor.Redact(exArgs.Exception.Message)}",
                "Gaming VPN Optimizer", MessageBoxButton.OK, MessageBoxImage.Error);
            exArgs.Handled = true;
        };

        SessionEnding += (_, _) =>
        {
            // Never block Windows shutdown or sign-out
            _mainWindow?.ForceExit();
            Shutdown(0);
        };

        var services = new ServiceCollection();
        ConfigureServices(services, paths, redactor);
        _serviceProvider = services.BuildServiceProvider();

        var serverRepo = _serviceProvider.GetRequiredService<IServerRepository>();
        await serverRepo.InitializeAsync();

        var settingsStore = _serviceProvider.GetRequiredService<ISettingsStore>();
        var settings = await settingsStore.LoadAsync();
        var themeService = _serviceProvider.GetRequiredService<ThemeService>();
        themeService.ApplyTheme(settings.ThemeMode);
        var uiModeService = _serviceProvider.GetRequiredService<UiModeService>();
        uiModeService.SetMode(settings.UiMode);
        var localization = _serviceProvider.GetRequiredService<LocalizationService>();
        localization.ApplyLanguage(settings.Language);

        // Module 3: Administrator Access Recommendation & UAC startup preference (never bypasses UAC)
        var elevationService = _serviceProvider.GetRequiredService<IElevationService>();
        bool isRelaunchAttempt = e.Args.Any(a => a.Equals("--elevated-relaunch", StringComparison.OrdinalIgnoreCase));
        if (!elevationService.IsElevatedAdministrator && !isRelaunchAttempt)
        {
            bool shouldPromptElevation = settings.AlwaysRequestAdminOnStartup ||
                (settings.RememberAdminPreference && settings.PreferredAdminChoice == AdminPermissionChoice.RunAsAdministrator);

            if (!shouldPromptElevation && !settings.HasSeenAdminRecommendationDialog)
            {
                var adminDlg = new AdminRecommendationDialog();
                themeService.ApplyWindowTitleBarTheme(adminDlg);
                adminDlg.ShowDialog();

                settings.HasSeenAdminRecommendationDialog = true;
                settings.RememberAdminPreference = adminDlg.RememberPreference;
                settings.PreferredAdminChoice = adminDlg.RememberPreference
                    ? adminDlg.SelectedChoice
                    : AdminPermissionChoice.AskEveryTime;
                await settingsStore.SaveAsync(settings);

                shouldPromptElevation = adminDlg.SelectedChoice == AdminPermissionChoice.RunAsAdministrator;
            }

            if (shouldPromptElevation)
            {
                bool launched = elevationService.TryRelaunchElevated(e.Args, ReleaseSingleInstanceForRelaunch);
                if (launched)
                {
                    Log.Information("Relaunching Gaming VPN Optimizer with Windows UAC elevation.");
                    Shutdown(0);
                    return;
                }

                // UAC cancelled or failed: re-acquire mutex and continue cleanly in limited-permission mode
                _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out _);
                Log.Information("Administrator UAC prompt cancelled; continuing in standard user mode.");
            }
        }

        var robloxMonitor = _serviceProvider.GetRequiredService<IRobloxMonitorService>();
        robloxMonitor.StartMonitoring();

        var adaptiveController = _serviceProvider.GetRequiredService<AdaptiveRuntimeController>();
        _ = adaptiveController.InitializeAsync(settings);

        // Start Downloads folder watcher on startup if enabled so newly downloaded Proton .conf/.ovpn files are detected immediately
        var importManager = _serviceProvider.GetRequiredService<IConfigurationImportManager>();
        if (settings.MonitorDownloadsForVpnConfigs)
        {
            string watchDir = string.IsNullOrWhiteSpace(settings.WatchedDownloadsFolder)
                ? ConfigurationImportManager.GetDefaultDownloadsFolder()
                : settings.WatchedDownloadsFolder;
            if (Directory.Exists(watchDir))
                importManager.StartWatchingFolder(watchDir);
        }

        var trayService = _serviceProvider.GetRequiredService<TrayIconService>();
        trayService.Initialize(settings.SmartConnect.AutoSelectLowestPing, settings.RobloxModeEnabled, settings.ThemeMode);

        var mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
        _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        MainWindow = _mainWindow;

        // Wire all 10 System Tray actions & real checked states
        trayService.OpenRequested += () => _mainWindow?.RestoreFromTray();
        trayService.ToggleVisibilityRequested += () =>
        {
            if (_mainWindow is null) return;
            if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                _mainWindow.HideToTray();
            else
                _mainWindow.RestoreFromTray();
        };
        trayService.ConnectToggleRequested += () =>
        {
            if (mainVm.Dashboard.ToggleConnectCommand.CanExecute(null))
                mainVm.Dashboard.ToggleConnectCommand.Execute(null);
        };
        trayService.SmartConnectRequested += () =>
        {
            _mainWindow?.RestoreFromTray();
            mainVm.NavigateCommand.Execute("SmartConnect");
            if (mainVm.SmartConnect.FindBestServerCommand.CanExecute(null))
                mainVm.SmartConnect.FindBestServerCommand.Execute(null);
        };
        trayService.AutoLowestPingToggled += async enabled =>
        {
            var cur = await settingsStore.LoadAsync();
            cur.SmartConnect.AutoSelectLowestPing = enabled;
            cur.SmartConnect.SelectionMode = enabled ? ServerSelectionMode.AutoLowestPing : ServerSelectionMode.Manual;
            await settingsStore.SaveAsync(cur);
            mainVm.Settings.AutoSelectLowestPing = enabled;
            mainVm.SmartConnect.AutoSelectLowestPing = enabled;
        };
        trayService.RobloxModeToggled += async enabled =>
        {
            var cur = await settingsStore.LoadAsync();
            cur.RobloxModeEnabled = enabled;
            await settingsStore.SaveAsync(cur);
            mainVm.Settings.RobloxModeEnabled = enabled;
            mainVm.RobloxMode.RobloxModeEnabled = enabled;
        };
        trayService.ThemeModeSelected += async mode =>
        {
            var cur = await settingsStore.LoadAsync();
            cur.ThemeMode = mode;
            await settingsStore.SaveAsync(cur);
            themeService.ApplyTheme(mode);
            mainVm.Settings.ThemeMode = mode;
            mainVm.UpdateThemeIndicators();
        };
        trayService.SettingsRequested += () =>
        {
            _mainWindow?.RestoreFromTray();
            mainVm.NavigateCommand.Execute("Settings");
        };
        trayService.CheckUpdatesRequested += () =>
        {
            _mainWindow?.RestoreFromTray();
            if (mainVm.About.CheckForUpdatesCommand.CanExecute(null))
                mainVm.About.CheckForUpdatesCommand.Execute(null);
        };
        trayService.QuitRequested += () =>
        {
            _mainWindow?.ForceExit();
            Shutdown(0);
        };

        // Keep tray checked states synchronized when edited in Settings or Toolbar
        mainVm.Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SettingsViewModel.AutoSelectLowestPing) or nameof(SettingsViewModel.RobloxModeEnabled))
                trayService.SyncCheckedStates(mainVm.Settings.AutoSelectLowestPing, mainVm.Settings.RobloxModeEnabled);
            if (args.PropertyName == nameof(SettingsViewModel.ThemeMode))
                trayService.SyncThemeCheckedState(mainVm.Settings.ThemeMode);
        };
        themeService.EffectiveThemeChanged += _ => trayService.SyncThemeCheckedState(themeService.SelectedMode);

        // Wire manual Check-for-Updates callback from Settings & About
        Action<AppUpdateInfo> openUpdateDialog = info =>
        {
            var updateSvc = _serviceProvider.GetRequiredService<IAppUpdateService>();
            var loc = _serviceProvider.GetRequiredService<LocalizationService>();
            _mainWindow?.RestoreFromTray();
            var dlg = new UpdateDialog(info, updateSvc, loc, () =>
            {
                _mainWindow?.ForceExit();
                Shutdown(0);
            })
            {
                Owner = _mainWindow
            };
            themeService.ApplyWindowTitleBarTheme(dlg);
            dlg.ShowDialog();
        };

        mainVm.Settings.UpdateAvailablePrompt = info =>
        {
            mainVm.SetPendingUpdate(info);
            openUpdateDialog(info);
        };
        mainVm.About.UpdateAvailablePrompt = info =>
        {
            mainVm.SetPendingUpdate(info);
            openUpdateDialog(info);
        };
        mainVm.OpenUpdateDialogAction = openUpdateDialog;
        mainVm.Settings.ReleaseSingleInstanceBeforeRelaunch = ReleaseSingleInstanceForRelaunch;

        // If MinimizeToTrayOnClose is disabled and window closes normally, exit app
        _mainWindow.Closed += (_, _) => Shutdown(0);

        DateTimeOffset lastAutoUpdateCheck = DateTimeOffset.MinValue;
        bool updateDialogShownForVersion = false;
        Func<bool, Task> runSilentUpdateCheckAsync = async showPopup =>
        {
            try
            {
                var currentSettings = await settingsStore.LoadAsync();
                if (!currentSettings.AutoCheckUpdatesOnStartup) return;
                if ((DateTimeOffset.UtcNow - lastAutoUpdateCheck) < TimeSpan.FromMinutes(10)) return;
                lastAutoUpdateCheck = DateTimeOffset.UtcNow;

                var scheduler = _serviceProvider.GetRequiredService<IWorkloadScheduler>();
                var scheduled = await scheduler.EnqueueAsync(
                    new WorkloadTaskOptions
                    {
                        TaskKey = "auto-update-check",
                        DisplayName = "Background Update Check",
                        Priority = WorkloadPriority.LowBackground,
                        PauseDuringActiveGaming = true,
                        Timeout = TimeSpan.FromSeconds(20)
                    },
                    token => _serviceProvider.GetRequiredService<IAppUpdateService>().CheckForUpdatesAsync(token));

                if (!scheduled.Succeeded || scheduled.Value is null || !scheduled.Value.IsUpdateAvailable)
                    return;

                var info = scheduled.Value;
                if (info.IsUpdateAvailable)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        mainVm.SetPendingUpdate(info);
                        if (showPopup && !updateDialogShownForVersion)
                        {
                            updateDialogShownForVersion = true;
                            openUpdateDialog(info);
                        }
                    });
                }
            }
            catch { }
        };

        StartWakeListener(() => _ = Task.Run(() => runSilentUpdateCheckAsync(true)));

        bool startMinimized = settings.StartMinimizedToTray ||
                              e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        await _mainWindow.RefreshTrayFlagsAsync();
        await _mainWindow.ApplyStartupWindowPlacementAsync();

        if (startMinimized)
        {
            adaptiveController.SetWindowHiddenOrMinimized(true);
            // Initialize ViewModels quietly in background while staying hidden in System Tray
            await mainVm.InitializeAsync();
        }
        else
        {
            _mainWindow.Show();
        }

        startupWatch.Stop();
        adaptiveController.RecordStartupDurationMs(startupWatch.Elapsed.TotalMilliseconds);

        // Background auto-update check shortly after startup + periodic every 30 minutes
        if (settings.AutoCheckUpdatesOnStartup)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                await runSilentUpdateCheckAsync(true);

                using var periodic = new PeriodicTimer(TimeSpan.FromMinutes(30));
                while (await periodic.WaitForNextTickAsync())
                {
                    await runSilentUpdateCheckAsync(false);
                }
            });
        }

        Log.Information("Gaming VPN Optimizer started cleanly (StartMinimized={StartMinimized}).", startMinimized);
    }

    private async Task RunQaVisualCaptureAsync(string outDir)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Directory.CreateDirectory(outDir);

        var paths = new AppPaths();
        var redactor = new SensitiveDataRedactor();
        var services = new ServiceCollection();
        ConfigureServices(services, paths, redactor);
        _serviceProvider = services.BuildServiceProvider();

        var serverRepo = _serviceProvider.GetRequiredService<IServerRepository>();
        await serverRepo.InitializeAsync();

        var themeSvc = _serviceProvider.GetRequiredService<ThemeService>();
        var uiModeSvc = _serviceProvider.GetRequiredService<UiModeService>();
        var locSvc = _serviceProvider.GetRequiredService<LocalizationService>();
        var mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
        _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        _mainWindow.ShowInTaskbar = false;
        await _mainWindow.ApplyStartupWindowPlacementAsync();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Width = Math.Min(1440, SystemParameters.WorkArea.Width);
        _mainWindow.Height = Math.Min(900, SystemParameters.WorkArea.Height);
        _mainWindow.Show();

        await mainVm.InitializeAsync();
        // Run 3 real direct baseline probes so the Live Connection Quality Chart renders real data
        for (int i = 0; i < 3; i++)
        {
            await mainVm.Dashboard.SampleLiveQualityAsync();
            await Task.Delay(250);
        }

        string[] pages = { "Dashboard", "Servers", "SmartConnect", "NetworkLab", "RobloxMode", "Optimizer", "WifiOptimizer", "Performance", "Profiles", "History", "Settings", "About" };

        // 1. Standard Mode (Default) in Dark & Light themes across all 12 pages
        uiModeSvc.SetMode(UiExperienceMode.Standard);
        foreach (var theme in new[] { AppThemeMode.Dark, AppThemeMode.Light })
        {
            themeSvc.ApplyTheme(theme);
            mainVm.UpdateThemeIndicators();
            locSvc.ApplyLanguage(AppLanguage.Vietnamese);
            await Task.Delay(250);

            foreach (string page in pages)
            {
                mainVm.NavigateCommand.Execute(page);
                await Task.Delay(page == "Performance" ? 2000 : 350);
                SaveVisualPng(_mainWindow, Path.Combine(outDir, $"Standard_{theme}_{page}.png"));
            }
        }

        // 2. Advanced Mode in Dark theme on key progressive-disclosure pages + all 5 Settings tabs
        uiModeSvc.SetMode(UiExperienceMode.Advanced);
        themeSvc.ApplyTheme(AppThemeMode.Dark);
        mainVm.UpdateThemeIndicators();
        await Task.Delay(250);
        foreach (string page in new[] { "Servers", "SmartConnect", "RobloxMode", "NetworkLab", "Optimizer", "WifiOptimizer", "Performance", "Settings" })
        {
            mainVm.NavigateCommand.Execute(page);
            await Task.Delay(350);
            SaveVisualPng(_mainWindow, Path.Combine(outDir, $"Advanced_Dark_{page}.png"));
        }

        // Capture all 5 Settings tabs in Standard Mode too
        uiModeSvc.SetMode(UiExperienceMode.Standard);
        mainVm.NavigateCommand.Execute("Settings");
        string[] tabNames = { "General", "VpnConnection", "ProtocolDns", "SplitTunnel", "Diagnostics" };
        for (int t = 0; t < tabNames.Length; t++)
        {
            mainVm.Settings.SelectedTabIndex = t;
            await Task.Delay(250);
            SaveVisualPng(_mainWindow, Path.Combine(outDir, $"Standard_Dark_Settings_{tabNames[t]}.png"));
        }
        mainVm.Settings.SelectedTabIndex = 0;

        // Also capture System icon state on Dashboard in Maximized state (Standard Mode) to verify zero clipping
        uiModeSvc.SetMode(UiExperienceMode.Standard);
        themeSvc.ApplyTheme(AppThemeMode.System);
        mainVm.UpdateThemeIndicators();
        mainVm.NavigateCommand.Execute("Dashboard");
        _mainWindow.WindowState = WindowState.Maximized;
        await Task.Delay(400);
        SaveVisualPng(_mainWindow, Path.Combine(outDir, "System_Dashboard_Maximized.png"));

        _mainWindow.ForceExit();
    }

    private static void SaveVisualPng(FrameworkElement visual, string filePath)
    {
        visual.UpdateLayout();
        int w = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth));
        int h = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight));
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private void ReleaseSingleInstanceForRelaunch()
    {
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        try { _singleInstanceMutex?.Dispose(); } catch { }
        _singleInstanceMutex = null;
    }

    private void StartWakeListener(Action? onWake = null)
    {
        try
        {
            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeWindowEventName);
            _wakeListenerCts = new CancellationTokenSource();
            var ct = _wakeListenerCts.Token;

            _ = Task.Run(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    if (_wakeEvent.WaitOne(500))
                    {
                        Dispatcher.BeginInvoke(() => _mainWindow?.RestoreFromTray());
                        onWake?.Invoke();
                    }
                }
            }, ct);
        }
        catch { }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _wakeListenerCts?.Cancel();
        _wakeListenerCts?.Dispose();
        _wakeEvent?.Dispose();

        if (_serviceProvider is not null)
        {
            try
            {
                var tray = _serviceProvider.GetService<TrayIconService>();
                tray?.Dispose();

                var theme = _serviceProvider.GetService<ThemeService>();
                theme?.Dispose();

                var adaptive = _serviceProvider.GetService<AdaptiveRuntimeController>();
                adaptive?.Dispose();

                var importMgr = _serviceProvider.GetService<IConfigurationImportManager>();
                importMgr?.Dispose();

                var scheduler = _serviceProvider.GetService<IWorkloadScheduler>();
                if (scheduler is not null)
                {
                    await scheduler.ShutdownGracefullyAsync(TimeSpan.FromSeconds(1.5));
                    scheduler.Dispose();
                }

                var roblox = _serviceProvider.GetService<IRobloxMonitorService>();
                roblox?.StopMonitoring();

                var ks = _serviceProvider.GetService<IKillSwitchService>();
                if (ks?.IsActive == true)
                    await ks.DisableAsync();

                var vpn = _serviceProvider.GetService<IVpnEngine>();
                if (vpn?.CurrentStatus.State == ConnectionState.Connected)
                    await vpn.DisconnectAsync("Application Exiting");
            }
            catch { }

            _serviceProvider.Dispose();
        }

        _singleInstanceMutex?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services, AppPaths paths, ISensitiveDataRedactor redactor)
    {
        services.AddSingleton(paths);
        services.AddSingleton(redactor);
        services.AddSingleton<ISecretStore>(_ => new WindowsCredentialSecretStore(paths.VaultDirectory));
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<IWorkloadScheduler>(_ => new GamingVpnOptimizer.Core.Services.AdaptiveWorkloadScheduler(maxQueueCapacity: 32, initialNonCriticalConcurrency: 4));
        services.AddSingleton<IInternalLoadTestEngine, InternalLoadTestEngine>();

        // Data Layer
        services.AddSingleton<SqliteDatabaseContext>();
        services.AddSingleton<IServerRepository, SqliteServerRepository>();
        services.AddSingleton<ISessionHistoryRepository, SqliteSessionHistoryRepository>();
        services.AddSingleton<IRegionDatabaseRepository, SqliteRegionDatabaseRepository>();
        services.AddSingleton<IOptimizationBackupRepository, SqliteOptimizationBackupRepository>();

        // Network Layer
        services.AddSingleton<INetworkDiagnosticsService, NetworkDiagnosticsService>();
        services.AddSingleton<ISpeedTestService, SpeedTestService>();

        // VPN Core Layer
        services.AddSingleton<IVpnProtocolAdapter>(_ => new WireGuardProtocolAdapter(paths.RuntimeTempDirectory));
        services.AddSingleton<IVpnProtocolAdapter>(_ => new OpenVpnProtocolAdapter(VpnProtocol.OpenVpnUdp, paths.RuntimeTempDirectory));
        services.AddSingleton<IVpnProtocolAdapter>(_ => new OpenVpnProtocolAdapter(VpnProtocol.OpenVpnTcp, paths.RuntimeTempDirectory));
        services.AddSingleton<IVpnProviderAdapter, CustomJsonApiProviderAdapter>();
        services.AddSingleton<IProviderProfileAdapter, ProtonVpnProviderAdapter>();
        services.AddSingleton<IProviderProfileAdapter, GenericManualProviderAdapter>();
        services.AddSingleton<IConfigurationImportManager, ConfigurationImportManager>();
        services.AddSingleton<IWireGuardEngineManager, WireGuardEngineManager>();
        services.AddSingleton<IKillSwitchService, WindowsFirewallKillSwitchService>();
        services.AddSingleton<ISmartServerSelector, SmartServerSelector>();
        services.AddSingleton<IVpnEngine, VpnConnectionManager>();

        // Roblox, Optimizer & Elevation Layers
        services.AddSingleton<IRobloxMonitorService, RobloxMonitorService>();
        services.AddSingleton<IRobloxAccessibilityService, RobloxAccessibilityService>();
        services.AddSingleton<IWindowsOptimizerService, WindowsOptimizerService>();
        services.AddSingleton<IWifiOptimizerService, WifiOptimizerService>();
        services.AddSingleton<IAdaptivePerformanceService, AdaptiveHardwareAndSystemService>();
        services.AddSingleton<IElevationService, WindowsElevationService>();

        // UI Services & ViewModels
        services.AddSingleton<ThemeService>();
        services.AddSingleton<UiModeService>();
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<AdaptiveRuntimeController>();
        services.AddSingleton<IAppUpdateService, GitHubAppUpdateService>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ServersViewModel>();
        services.AddSingleton<SmartConnectViewModel>();
        services.AddSingleton<NetworkLabViewModel>();
        services.AddSingleton<RobloxModeViewModel>();
        services.AddSingleton<WindowsOptimizerViewModel>();
        services.AddSingleton<WifiOptimizerViewModel>();
        services.AddSingleton<PerformanceDashboardViewModel>();
        services.AddSingleton<ProfilesViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private sealed class RedactingLogEnricher : ILogEventEnricher
    {
        private readonly ISensitiveDataRedactor _redactor;
        public RedactingLogEnricher(ISensitiveDataRedactor redactor) => _redactor = redactor;

        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            foreach (var prop in logEvent.Properties.ToList())
            {
                if (prop.Value is ScalarValue { Value: string s })
                {
                    string clean = _redactor.Redact(s);
                    if (!ReferenceEquals(clean, s) && clean != s)
                    {
                        logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(prop.Key, clean));
                    }
                }
            }
        }
    }
}
