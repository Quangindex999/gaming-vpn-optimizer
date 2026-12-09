using System.IO;
using System.Windows;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.App.ViewModels;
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
    private ServiceProvider? _serviceProvider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        var services = new ServiceCollection();
        ConfigureServices(services, paths, redactor);
        _serviceProvider = services.BuildServiceProvider();

        // Initialize SQLite schema cleanly
        var serverRepo = _serviceProvider.GetRequiredService<IServerRepository>();
        await serverRepo.InitializeAsync();

        // Start safe read-only Roblox process monitor
        var robloxMonitor = _serviceProvider.GetRequiredService<IRobloxMonitorService>();
        robloxMonitor.StartMonitoring();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        mainWindow.Show();

        Log.Information("Gaming VPN Optimizer started cleanly.");
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_serviceProvider is not null)
        {
            try
            {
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

        // Roblox & Optimizer Layers
        services.AddSingleton<IRobloxMonitorService, RobloxMonitorService>();
        services.AddSingleton<IRobloxAccessibilityService, RobloxAccessibilityService>();
        services.AddSingleton<IWindowsOptimizerService, WindowsOptimizerService>();

        // UI Services & ViewModels
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ServersViewModel>();
        services.AddSingleton<SmartConnectViewModel>();
        services.AddSingleton<NetworkLabViewModel>();
        services.AddSingleton<RobloxModeViewModel>();
        services.AddSingleton<WindowsOptimizerViewModel>();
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

