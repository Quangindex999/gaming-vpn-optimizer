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
        // Headless single-operation Elevated Helper mode (--elevated-helper <pipeName> <tokenFile>)
        if (e.Args.Length >= 3 && e.Args[0].Equals("--elevated-helper", StringComparison.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await ElevatedHelperHost.RunAsync(e.Args[1], e.Args[2]);
            Shutdown(code);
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

        var trayService = _serviceProvider.GetRequiredService<TrayIconService>();
        trayService.Initialize();

        var mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
        _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        MainWindow = _mainWindow;

        // Wire System Tray actions
        trayService.OpenRequested += () => _mainWindow?.RestoreFromTray();
        trayService.ToggleVisibilityRequested += () =>
        {
            if (_mainWindow is null) return;
            if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                _mainWindow.HideToTray();
            else
                _mainWindow.RestoreFromTray();
        };
        trayService.SettingsRequested += () =>
        {
            _mainWindow?.RestoreFromTray();
            mainVm.NavigateCommand.Execute("Settings");
        };
        trayService.ConnectToggleRequested += () =>
        {
            if (mainVm.Dashboard.ToggleConnectCommand.CanExecute(null))
                mainVm.Dashboard.ToggleConnectCommand.Execute(null);
        };
        trayService.QuitRequested += () =>
        {
            _mainWindow?.ForceExit();
            Shutdown(0);
        };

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

                var updateSvc = _serviceProvider.GetRequiredService<IAppUpdateService>();
                var info = await updateSvc.CheckForUpdatesAsync();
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

        if (startMinimized)
        {
            // Initialize ViewModels quietly in background while staying hidden in System Tray
            await mainVm.InitializeAsync();
        }
        else
        {
            _mainWindow.Show();
        }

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
        services.AddSingleton<IKillSwitchService, WindowsFirewallKillSwitchService>();
        services.AddSingleton<ISmartServerSelector, SmartServerSelector>();
        services.AddSingleton<IVpnEngine, VpnConnectionManager>();

        // Roblox, Optimizer & Elevation Layers
        services.AddSingleton<IRobloxMonitorService, RobloxMonitorService>();
        services.AddSingleton<IRobloxAccessibilityService, RobloxAccessibilityService>();
        services.AddSingleton<IWindowsOptimizerService, WindowsOptimizerService>();
        services.AddSingleton<IWifiOptimizerService, WifiOptimizerService>();
        services.AddSingleton<IElevationService, WindowsElevationService>();

        // UI Services & ViewModels
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<IAppUpdateService, GitHubAppUpdateService>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ServersViewModel>();
        services.AddSingleton<SmartConnectViewModel>();
        services.AddSingleton<NetworkLabViewModel>();
        services.AddSingleton<RobloxModeViewModel>();
        services.AddSingleton<WindowsOptimizerViewModel>();
        services.AddSingleton<WifiOptimizerViewModel>();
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
