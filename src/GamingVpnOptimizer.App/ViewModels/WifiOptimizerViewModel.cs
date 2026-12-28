using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class WifiOptimizerViewModel : ObservableObject
{
    private readonly IWifiOptimizerService _wifi;
    private readonly IWindowsOptimizerService _windowsOptimizer;
    private readonly IElevationService _elevation;
    private readonly IVpnEngine _vpnEngine;
    private readonly IRobloxMonitorService _robloxMonitor;
    private readonly LocalizationService _localization;
    private readonly UiModeService _uiMode;

    public UiModeService UiMode => _uiMode;

    private DispatcherTimer? _monitorTimer;

    // A. Diagnostics & C. Band Recommendation
    [ObservableProperty] private WifiAdapterDiagnostics _diagnostics = new();
    [ObservableProperty] private WifiBandRecommendation _bandRecommendation = new();
    [ObservableProperty] private PowerStatusSnapshot _powerStatus = new();

    // B. Real-Time Wi-Fi Signal & Latency Monitoring
    [ObservableProperty] private WifiMonitorSample _latestSample = new();
    [ObservableProperty] private bool _isLiveMonitoring;
    [ObservableProperty] private bool _autoMonitorWithRoblox = true;
    [ObservableProperty] private bool _isRobloxRunning;
    public ObservableCollection<double> SignalHistory { get; } = new();
    public ObservableCollection<double> GatewayLatencyHistory { get; } = new();
    public ObservableCollection<double> InternetLatencyHistory { get; } = new();
    public ObservableCollection<WifiMonitorSample> MonitorLog { get; } = new();

    // D. Advanced Adapter Settings & G. Wi-Fi Gaming Profiles
    public ObservableCollection<WifiAdvancedSettingItem> AdapterSettings { get; } = new();
    public IReadOnlyList<WifiGamingProfileType> WifiProfiles { get; } = Enum.GetValues<WifiGamingProfileType>();
    [ObservableProperty] private WifiGamingProfileType _selectedWifiProfile = WifiGamingProfileType.BalancedWifi;
    [ObservableProperty] private bool _explicitBatteryConsent;
    [ObservableProperty] private string _currentPreferredBandSetting = "Driver Default";
    [ObservableProperty] private string _postChangeTestSummary = "After any adapter property change, driver read-back and a live gateway latency/loss test run automatically.";

    // E. Channel Analysis
    [ObservableProperty] private WifiChannelAnalysisReport _channelReport = new();
    public ObservableCollection<NearbyWifiNetwork> NearbyNetworks { get; } = new();

    // F. Gaming Network Diagnostics (Before vs After VPN)
    [ObservableProperty] private WifiGamingDiagnosticsReport? _currentDiagnosticsReport;
    [ObservableProperty] private WifiGamingDiagnosticsReport? _beforeVpnSnapshot;
    [ObservableProperty] private WifiGamingDiagnosticsReport? _afterVpnSnapshot;
    [ObservableProperty] private string _vpnComparisonSummary = "Capture 'Before VPN' while disconnected, then connect VPN and capture 'After VPN' to compare real latency side-by-side.";
    public ObservableCollection<RepeatedLatencyStats> DiagnosticLayerStats { get; } = new();
    public ObservableCollection<TracerouteHop> DiagnosticTraceroute { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusBanner = "Laptop Wi-Fi Gaming Optimizer ready. All driver properties are dynamically detected from your wireless adapter.";

    public WifiOptimizerViewModel(
        IWifiOptimizerService wifi,
        IWindowsOptimizerService windowsOptimizer,
        IElevationService elevation,
        IVpnEngine vpnEngine,
        IRobloxMonitorService robloxMonitor,
        LocalizationService localization,
        UiModeService uiMode)
    {
        _wifi = wifi;
        _windowsOptimizer = windowsOptimizer;
        _elevation = elevation;
        _vpnEngine = vpnEngine;
        _robloxMonitor = robloxMonitor;
        _localization = localization;
        _uiMode = uiMode;

        _robloxMonitor.StatusUpdated += (_, status) =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                IsRobloxRunning = status.IsRobloxRunning;
                if (AutoMonitorWithRoblox && status.IsRobloxRunning && !IsLiveMonitoring)
                {
                    StartLiveMonitor();
                }
            });
        };
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            Diagnostics = await Task.Run(() => _wifi.GetWifiDiagnosticsAsync());
            PowerStatus = await Task.Run(() => _windowsOptimizer.GetPowerStatusAsync());
            SelectedWifiProfile = PowerStatus.HasBattery && !PowerStatus.IsOnAcPower
                ? WifiGamingProfileType.GamingOnBattery
                : WifiGamingProfileType.BalancedWifi;

            if (Diagnostics.IsWifiAdapterFound)
            {
                var propsTask = Task.Run(() => _wifi.GetSupportedAdapterSettingsAsync(Diagnostics.InterfaceName));
                var chanTask = Task.Run(() => _wifi.ScanAndAnalyzeChannelsAsync(Diagnostics));

                var props = await propsTask;
                AdapterSettings.Clear();
                foreach (var p in props) AdapterSettings.Add(p);

                var prefBand = props.FirstOrDefault(p => p.Category == "Preferred Band");
                CurrentPreferredBandSetting = prefBand is not null && !string.IsNullOrWhiteSpace(prefBand.CurrentDisplayValue)
                    ? prefBand.CurrentDisplayValue
                    : "Not exposed by driver";

                ChannelReport = await chanTask;
                NearbyNetworks.Clear();
                foreach (var n in ChannelReport.NearbyNetworks) NearbyNetworks.Add(n);
            }

            BandRecommendation = _wifi.ComputeBandRecommendation(Diagnostics, ChannelReport);

            StatusBanner = Diagnostics.IsWifiAdapterFound
                ? $"Detected {Diagnostics.AdapterName} ({Diagnostics.Manufacturer}, Driver {Diagnostics.DriverVersion}) — {Diagnostics.FrequencyBand} Ch {Diagnostics.Channel}, Signal {Diagnostics.SignalStrengthPercent}% · {AdapterSettings.Count} configurable driver setting(s) detected."
                : "No active Wi-Fi adapter detected on this PC (Ethernet or WLAN service unavailable).";

            // Capture an initial real-time gateway/internet latency sample so Tab 1 displays live metrics immediately
            if (Diagnostics.IsConnected && MonitorLog.Count == 0)
            {
                _ = CaptureMonitorSampleAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // B. REAL-TIME WI-FI SIGNAL & LATENCY MONITORING
    // =========================================================================

    [RelayCommand]
    private void ToggleLiveMonitor()
    {
        if (IsLiveMonitoring) StopLiveMonitor();
        else StartLiveMonitor();
    }

    private void StartLiveMonitor()
    {
        if (IsLiveMonitoring) return;
        _monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _monitorTimer.Tick += async (_, _) => await CaptureMonitorSampleAsync();
        _monitorTimer.Start();
        IsLiveMonitoring = true;
        _ = CaptureMonitorSampleAsync();
    }

    private void StopLiveMonitor()
    {
        _monitorTimer?.Stop();
        _monitorTimer = null;
        IsLiveMonitoring = false;
    }

    [RelayCommand]
    private async Task CaptureMonitorSampleAsync()
    {
        try
        {
            var diag = await Task.Run(() => _wifi.GetWifiDiagnosticsAsync());
            Diagnostics = diag;
            var sample = await Task.Run(() => _wifi.SampleWifiRealtimeAsync(diag, IsRobloxRunning));
            LatestSample = sample;

            AppendBounded(SignalHistory, sample.SignalStrengthPercent, 40);
            if (sample.GatewayLatencyMs.HasValue) AppendBounded(GatewayLatencyHistory, sample.GatewayLatencyMs.Value, 40);
            if (sample.InternetLatencyMs.HasValue) AppendBounded(InternetLatencyHistory, sample.InternetLatencyMs.Value, 40);

            MonitorLog.Insert(0, sample);
            while (MonitorLog.Count > 30) MonitorLog.RemoveAt(MonitorLog.Count - 1);

            BandRecommendation = _wifi.ComputeBandRecommendation(diag, ChannelReport);
        }
        catch { }
    }

    private static void AppendBounded(ObservableCollection<double> series, double value, int maxCount)
    {
        series.Add(value);
        while (series.Count > maxCount) series.RemoveAt(0);
    }

    // =========================================================================
    // C & D. BAND PREFERENCE & ADVANCED ADAPTER SETTINGS
    // =========================================================================

    [RelayCommand]
    private async Task ApplyBandPreferenceAsync(string? preference)
    {
        if (string.IsNullOrWhiteSpace(preference) || !Diagnostics.IsWifiAdapterFound) return;

        var bandProp = AdapterSettings.FirstOrDefault(s =>
            s.Category == "Preferred Band" &&
            s.RegistryKeyword.Contains("PreferredBand", StringComparison.OrdinalIgnoreCase))
            ?? AdapterSettings.FirstOrDefault(s => s.Category == "Preferred Band");

        if (bandProp is null)
        {
            StatusBanner = "Your wireless driver does not expose a Preferred Band property.";
            return;
        }

        if (preference == "5GHz" && BandRecommendation.SignalTooWeakFor5Ghz)
        {
            if (MessageBox.Show(
                    $"Warning: Current Wi-Fi signal is weak ({Diagnostics.SignalStrengthPercent}%).\n" +
                    "Forcing 5 GHz at weak signal can increase jitter and packet loss.\n\nAre you sure you want to set Prefer 5 GHz anyway?",
                    "Weak Signal Warning",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        if (preference == "6GHz" && !BandRecommendation.CanOffer6Ghz)
        {
            StatusBanner = BandRecommendation.SixGhzAvailabilityNote;
            return;
        }

        string? match = preference switch
        {
            "2.4GHz" => bandProp.ValidDisplayValues.FirstOrDefault(v => v.Contains("2.4", StringComparison.OrdinalIgnoreCase)),
            "5GHz" => bandProp.ValidDisplayValues.FirstOrDefault(v => v.Contains("5GHz", StringComparison.OrdinalIgnoreCase) || v.Contains("5 GHz", StringComparison.OrdinalIgnoreCase)),
            "6GHz" => bandProp.ValidDisplayValues.FirstOrDefault(v => v.Contains("6GHz", StringComparison.OrdinalIgnoreCase) || v.Contains("6 GHz", StringComparison.OrdinalIgnoreCase)),
            _ => bandProp.ValidDisplayValues.FirstOrDefault(v => v.Contains("No Preference", StringComparison.OrdinalIgnoreCase) || v.Contains("Auto", StringComparison.OrdinalIgnoreCase) || v.Contains("All", StringComparison.OrdinalIgnoreCase))
        };

        if (match is null)
        {
            StatusBanner = $"Driver '{Diagnostics.AdapterName}' does not support band option '{preference}'. Supported values: {string.Join(", ", bandProp.ValidDisplayValues)}";
            return;
        }

        bandProp.SelectedDisplayValue = match;
        await ApplyAdapterSettingAsync(bandProp);
    }

    [RelayCommand]
    private async Task ApplyAdapterSettingAsync(WifiAdvancedSettingItem? setting)
    {
        if (setting is null || !Diagnostics.IsWifiAdapterFound) return;

        string targetVal = string.IsNullOrWhiteSpace(setting.SelectedDisplayValue)
            ? setting.CurrentDisplayValue
            : setting.SelectedDisplayValue;

        string confirm = $"Modify Wi-Fi Adapter Property:\n\n" +
                         $"• Adapter: {Diagnostics.AdapterName} ({Diagnostics.InterfaceName})\n" +
                         $"• Setting: {setting.DisplayName} ({setting.RegistryKeyword})\n" +
                         $"• Current Value: {setting.CurrentDisplayValue}\n" +
                         $"• New Value: {targetVal}\n\n" +
                         $"Note: {setting.CautionNote}\n" +
                         "The previous value will be backed up and a post-change latency test will run automatically.\n\nProceed?";

        if (MessageBox.Show(confirm, "Confirm Wi-Fi Adapter Change", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            RepeatedLatencyStats? postTest = null;

            if (!_elevation.IsElevatedAdministrator)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("set_wifi_property", new Dictionary<string, string>
                {
                    ["interfaceName"] = Diagnostics.InterfaceName,
                    ["keyword"] = setting.RegistryKeyword,
                    ["displayName"] = setting.DisplayName,
                    ["currentValue"] = setting.CurrentDisplayValue,
                    ["newValue"] = targetVal
                });
                res = new OptimizationExecutionResult { OptimizationId = setting.RegistryKeyword, OptimizationName = setting.DisplayName, Outcome = elev.Outcome, Message = elev.Message };
                if (!string.IsNullOrWhiteSpace(elev.DetailsJson))
                {
                    try { postTest = System.Text.Json.JsonSerializer.Deserialize<RepeatedLatencyStats>(elev.DetailsJson); } catch { }
                }
            }
            else
            {
                (res, postTest) = await _wifi.ApplyAdapterSettingAsync(Diagnostics.InterfaceName, setting, targetVal);
            }

            StatusBanner = $"{res.OptimizationName}: {res.Outcome} — {res.Message}";
            if (postTest is not null)
            {
                PostChangeTestSummary = postTest.IsReachable
                    ? $"Post-Change Verification ({postTest.Target}): Median {postTest.MedianMs:F1} ms | Avg {postTest.AverageMs:F1} ms | Jitter {postTest.JitterMs:F1} ms | Loss {postTest.PacketLossPercent:F0}%"
                    : "Post-Change Verification: Gateway momentarily unreachable while Wi-Fi re-associates. Re-test in a few seconds.";
            }

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreAdapterSettingAsync(WifiAdvancedSettingItem? setting)
    {
        if (setting is null || !Diagnostics.IsWifiAdapterFound) return;
        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            if (!_elevation.IsElevatedAdministrator)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("restore_wifi_property", new Dictionary<string, string>
                {
                    ["interfaceName"] = Diagnostics.InterfaceName,
                    ["keyword"] = setting.RegistryKeyword
                });
                res = new OptimizationExecutionResult { OptimizationId = setting.RegistryKeyword, OptimizationName = setting.DisplayName, Outcome = elev.Outcome, Message = elev.Message };
            }
            else
            {
                (res, _) = await _wifi.RestoreAdapterSettingAsync(Diagnostics.InterfaceName, setting.RegistryKeyword);
            }

            StatusBanner = res.Message;
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreAllWifiDefaultsAsync()
    {
        if (!Diagnostics.IsWifiAdapterFound) return;
        if (MessageBox.Show("Restore all Wi-Fi adapter properties modified by Gaming VPN Optimizer back to their backed-up driver defaults?",
                "Restore Wi-Fi Defaults", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            if (!_elevation.IsElevatedAdministrator)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("restore_all_wifi_defaults", new Dictionary<string, string>
                {
                    ["interfaceName"] = Diagnostics.InterfaceName
                });
                StatusBanner = elev.Message;
            }
            else
            {
                var results = await _wifi.RestoreAllWifiAdapterDefaultsAsync(Diagnostics.InterfaceName);
                StatusBanner = results.Count == 0
                    ? "No backed-up Wi-Fi adapter properties found."
                    : $"Restored {results.Count} Wi-Fi adapter property setting(s).";
            }
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // G. WI-FI GAMING PROFILES
    // =========================================================================

    [RelayCommand]
    private async Task ApplyWifiProfileAsync()
    {
        if (!Diagnostics.IsWifiAdapterFound) return;
        PowerStatus = await Task.Run(() => _windowsOptimizer.GetPowerStatusAsync());

        string confirm = $"Apply Wi-Fi Gaming Profile '{SelectedWifiProfile}' to '{Diagnostics.AdapterName}'?\n\n" +
                         $"Power Source: {PowerStatus.BatteryChargeState}\n" +
                         "• Only driver-supported settings are touched.\n" +
                         "• Roaming Aggressiveness & Windows Wi-Fi Power Management are kept at driver defaults.\n" +
                         "• Previous values are backed up for full rollback, followed by a post-change latency test.";

        if (MessageBox.Show(confirm, "Confirm Wi-Fi Gaming Profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            if (!_elevation.IsElevatedAdministrator)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("apply_wifi_profile", new Dictionary<string, string>
                {
                    ["interfaceName"] = Diagnostics.InterfaceName,
                    ["profile"] = SelectedWifiProfile.ToString(),
                    ["isOnAc"] = PowerStatus.IsOnAcPower.ToString(),
                    ["batteryConsent"] = ExplicitBatteryConsent.ToString()
                });
                StatusBanner = elev.Message;
            }
            else
            {
                var (results, postTest) = await _wifi.ApplyWifiGamingProfileAsync(
                    Diagnostics.InterfaceName, SelectedWifiProfile, PowerStatus.IsOnAcPower, ExplicitBatteryConsent);
                StatusBanner = string.Join(" | ", results.Select(r => $"{r.OptimizationName}: {r.Message}"));
                if (postTest is { IsReachable: true })
                    PostChangeTestSummary = $"Post-Profile Gateway Verification: Median {postTest.MedianMs:F1} ms | Jitter {postTest.JitterMs:F1} ms | Loss {postTest.PacketLossPercent:F0}%";
            }

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // E. CHANNEL ANALYZER
    // =========================================================================

    [RelayCommand]
    private async Task ScanChannelsAsync()
    {
        IsBusy = true;
        try
        {
            Diagnostics = await Task.Run(() => _wifi.GetWifiDiagnosticsAsync());
            ChannelReport = await Task.Run(() => _wifi.ScanAndAnalyzeChannelsAsync(Diagnostics));
            NearbyNetworks.Clear();
            foreach (var n in ChannelReport.NearbyNetworks) NearbyNetworks.Add(n);
            BandRecommendation = _wifi.ComputeBandRecommendation(Diagnostics, ChannelReport);
            StatusBanner = $"Channel scan complete: found {NearbyNetworks.Count} visible access point(s).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // F. GAMING NETWORK DIAGNOSTICS (REPEATED MEASUREMENTS & BEFORE/AFTER VPN)
    // =========================================================================

    [RelayCommand]
    private async Task RunGamingDiagnosticsAsync(string? snapshotSlot)
    {
        IsBusy = true;
        try
        {
            Diagnostics = await Task.Run(() => _wifi.GetWifiDiagnosticsAsync());
            var vpnStatus = _vpnEngine.CurrentStatus;
            bool isVpn = vpnStatus.State == ConnectionState.Connected;

            var report = await Task.Run(() => _wifi.RunGamingNetworkDiagnosticsAsync(
                Diagnostics,
                isVpn,
                vpnStatus.ActiveServer?.Name,
                vpnStatus.ActiveServer?.EndpointAddress,
                vpnStatus.ActiveServer?.EndpointPort ?? 51820,
                probeCount: 8));

            CurrentDiagnosticsReport = report;
            DiagnosticLayerStats.Clear();
            if (report.LocalWifiGatewayStats is not null) DiagnosticLayerStats.Add(report.LocalWifiGatewayStats);
            if (report.InternetTargetStats is not null) DiagnosticLayerStats.Add(report.InternetTargetStats);
            if (report.VpnEndpointStats is not null) DiagnosticLayerStats.Add(report.VpnEndpointStats);
            if (report.RobloxConnectivityStats is not null) DiagnosticLayerStats.Add(report.RobloxConnectivityStats);

            DiagnosticTraceroute.Clear();
            foreach (var h in report.TracerouteHops) DiagnosticTraceroute.Add(h);

            if (string.Equals(snapshotSlot, "BeforeVpn", StringComparison.OrdinalIgnoreCase))
                BeforeVpnSnapshot = report;
            else if (string.Equals(snapshotSlot, "AfterVpn", StringComparison.OrdinalIgnoreCase))
                AfterVpnSnapshot = report;
            else if (!isVpn && BeforeVpnSnapshot is null)
                BeforeVpnSnapshot = report;
            else if (isVpn)
                AfterVpnSnapshot = report;

            UpdateVpnComparisonSummary();
            StatusBanner = report.StabilitySummary;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateVpnComparisonSummary()
    {
        if (BeforeVpnSnapshot is null && AfterVpnSnapshot is null)
            return;

        if (BeforeVpnSnapshot is not null && AfterVpnSnapshot is null)
        {
            VpnComparisonSummary =
                $"Before VPN captured ({BeforeVpnSnapshot.CapturedAtUtc.LocalDateTime:T}): " +
                $"Wi-Fi Gateway med {BeforeVpnSnapshot.LocalWifiGatewayStats?.MedianMs:F1}ms | Internet med {BeforeVpnSnapshot.InternetTargetStats?.MedianMs:F1}ms | Roblox Web med {BeforeVpnSnapshot.RobloxConnectivityStats?.MedianMs:F1}ms. " +
                "Now connect VPN and click 'Capture After VPN' to compare.";
            return;
        }

        if (BeforeVpnSnapshot is null && AfterVpnSnapshot is not null)
        {
            VpnComparisonSummary =
                $"After VPN captured ({AfterVpnSnapshot.ActiveVpnServerName ?? "VPN"}): " +
                $"Internet med {AfterVpnSnapshot.InternetTargetStats?.MedianMs:F1}ms | VPN Endpoint med {AfterVpnSnapshot.VpnEndpointStats?.MedianMs:F1}ms. " +
                "Disconnect VPN and click 'Capture Before VPN' for a baseline comparison.";
            return;
        }

        double beforeInet = BeforeVpnSnapshot!.InternetTargetStats?.MedianMs ?? 0;
        double afterInet = AfterVpnSnapshot!.InternetTargetStats?.MedianMs ?? 0;
        double deltaInet = afterInet - beforeInet;
        double beforeRbx = BeforeVpnSnapshot.RobloxConnectivityStats?.MedianMs ?? 0;
        double afterRbx = AfterVpnSnapshot.RobloxConnectivityStats?.MedianMs ?? 0;
        double deltaRbx = afterRbx - beforeRbx;

        VpnComparisonSummary =
            $"BEFORE VPN -> Internet med {beforeInet:F1}ms (jitter {BeforeVpnSnapshot.InternetTargetStats?.JitterMs:F1}ms), Roblox Web med {beforeRbx:F1}ms\n" +
            $"AFTER VPN ({AfterVpnSnapshot.ActiveVpnServerName ?? "Active"}) -> Internet med {afterInet:F1}ms ({(deltaInet >= 0 ? "+" : "")}{deltaInet:F1}ms), Roblox Web med {afterRbx:F1}ms ({(deltaRbx >= 0 ? "+" : "")}{deltaRbx:F1}ms), VPN Endpoint med {AfterVpnSnapshot.VpnEndpointStats?.MedianMs:F1}ms";
    }
}
