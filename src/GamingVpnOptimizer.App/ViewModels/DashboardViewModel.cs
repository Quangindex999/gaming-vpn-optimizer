using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly IVpnEngine _vpnEngine;
    private readonly ISettingsStore _settingsStore;
    private readonly IWindowsOptimizerService _optimizer;
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly DispatcherTimer _durationTimer;
    private CancellationTokenSource? _connectCts;

    [ObservableProperty] private ConnectionState _connectionState = ConnectionState.Disconnected;
    [ObservableProperty] private string _statusHeadline = "Disconnected";
    [ObservableProperty] private string _statusDetail = "Auto Lowest Ping is ON. Press CONNECT to scan configured servers and connect to the lowest-latency route.";
    [ObservableProperty] private string _currentLocation = "Not Connected";
    [ObservableProperty] private string _currentServerName = "—";
    [ObservableProperty] private string _currentIp = "Detecting...";
    [ObservableProperty] private string _currentProtocol = "—";
    [ObservableProperty] private string _currentPingText = "—";
    [ObservableProperty] private string _preConnectPingText = "—";
    [ObservableProperty] private string _jitterLossText = "—";
    [ObservableProperty] private string _speedText = "0.0 / 0.0 Mbps";
    [ObservableProperty] private string _durationText = "00:00:00";
    [ObservableProperty] private string _stabilityText = "Idle";

    // Scanning overlay fields
    [ObservableProperty] private bool _isScanningOrBusy;
    [ObservableProperty] private string _scanPhase = string.Empty;
    [ObservableProperty] private string _scanTestedSummary = string.Empty;
    [ObservableProperty] private string _scanBestCandidate = "—";
    [ObservableProperty] private double _scanProgressPercent;

    // Engine readiness notice
    [ObservableProperty] private string _engineReadinessSummary = string.Empty;
    [ObservableProperty] private bool _hasEngineWarning;
    [ObservableProperty] private string _connectButtonText = "CONNECT";
    [ObservableProperty] private bool _isConnected;

    public Action? NavigateToSmartConnect { get; set; }
    public Action? NavigateToOptimizer { get; set; }

    public DashboardViewModel(
        IVpnEngine vpnEngine,
        ISettingsStore settingsStore,
        IWindowsOptimizerService optimizer,
        INetworkDiagnosticsService diagnostics)
    {
        _vpnEngine = vpnEngine;
        _settingsStore = settingsStore;
        _optimizer = optimizer;
        _diagnostics = diagnostics;

        _vpnEngine.StatusChanged += OnVpnStatusChanged;

        _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _durationTimer.Tick += (_, _) =>
        {
            if (_vpnEngine.CurrentStatus.State == ConnectionState.Connected)
            {
                DurationText = _vpnEngine.CurrentStatus.Duration.ToString(@"hh\:mm\:ss");
            }
        };
        _durationTimer.Start();
    }

    public async Task InitializeAsync()
    {
        await RefreshEngineReadinessAsync();
        try
        {
            var (ipv4, _, geo) = await _diagnostics.GetPublicIpInfoAsync();
            if (!IsConnected && !string.IsNullOrWhiteSpace(ipv4))
            {
                CurrentIp = geo is not null ? $"{ipv4} ({geo})" : ipv4;
            }
        }
        catch
        {
            CurrentIp = "Offline / Unreachable";
        }
    }

    public async Task RefreshEngineReadinessAsync()
    {
        var (wg, wgPath, ovpn, ovpnPath) = await _vpnEngine.GetEngineReadinessAsync();
        bool admin = _optimizer.IsElevatedAdministrator();

        if (wg || ovpn)
        {
            var parts = new List<string>();
            if (wg) parts.Add($"WireGuard OK ({wgPath})");
            if (ovpn) parts.Add($"OpenVPN OK ({ovpnPath})");
            if (!admin) parts.Add("Standard User mode (Run as Admin to start tunnels)");
            EngineReadinessSummary = string.Join(" · ", parts);
            HasEngineWarning = !admin;
        }
        else
        {
            EngineReadinessSummary = "No external VPN engine (WireGuard or OpenVPN) detected yet. Network Diagnostics, Smart Scanning, Roblox Checker & Windows Optimizer work immediately; install WireGuard/OpenVPN to open VPN tunnels.";
            HasEngineWarning = true;
        }
    }

    [RelayCommand]
    private async Task ToggleConnectAsync()
    {
        if (IsScanningOrBusy)
        {
            _connectCts?.Cancel();
            return;
        }

        if (_vpnEngine.CurrentStatus.State is ConnectionState.Connected or ConnectionState.Reconnecting)
        {
            await _vpnEngine.DisconnectAsync("User Disconnected");
            return;
        }

        _connectCts = new CancellationTokenSource();
        IsScanningOrBusy = true;
        ConnectButtonText = "CANCEL";
        ScanProgressPercent = 5;
        ScanPhase = "Scanning Servers...";
        ScanTestedSummary = "0 servers tested";
        ScanBestCandidate = "Measuring...";

        try
        {
            var settings = await _settingsStore.LoadAsync(_connectCts.Token);
            var progress = new Progress<SmartConnectProgress>(p =>
            {
                ScanPhase = p.Phase;
                ScanTestedSummary = $"{p.TestedServers} / {p.TotalServers} servers tested";
                ScanBestCandidate = p.CurrentBestServerName is not null && p.CurrentBestPingMs.HasValue
                    ? $"{p.CurrentBestServerName} ({p.CurrentBestPingMs:F1} ms)"
                    : "Evaluating...";
                ScanProgressPercent = p.ProgressPercent;
                StatusDetail = p.DetailMessage ?? p.Phase;
            });

            var result = await _vpnEngine.ConnectSmartAsync(settings.SmartConnect, progress, _connectCts.Token);
            StatusDetail = result.Message;
            if (!result.Success)
            {
                StatusHeadline = "Connection Failed";
            }
        }
        catch (OperationCanceledException)
        {
            StatusHeadline = "Cancelled";
            StatusDetail = "Connection attempt cancelled by user.";
        }
        finally
        {
            IsScanningOrBusy = false;
            _connectCts?.Dispose();
            _connectCts = null;
            UpdateButtonLabel();
        }
    }

    [RelayCommand]
    private void FindBestServer() => NavigateToSmartConnect?.Invoke();

    [RelayCommand]
    private void QuickOptimize() => NavigateToOptimizer?.Invoke();

    private void OnVpnStatusChanged(object? sender, VpnTunnelStatus s)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            ConnectionState = s.State;
            IsConnected = s.State == ConnectionState.Connected;
            StatusHeadline = s.State.ToString();
            StatusDetail = s.StatusMessage;
            CurrentServerName = s.ActiveServer?.Name ?? "—";
            CurrentLocation = s.ActiveServer is not null ? $"{s.ActiveServer.Country} · {s.ActiveServer.City}" : "Not Connected";
            CurrentProtocol = s.ActiveServer?.Protocol.ToString() ?? "—";
            if (!string.IsNullOrWhiteSpace(s.PublicIp))
                CurrentIp = s.PublicIp;
            PreConnectPingText = s.PreConnectPingMs.HasValue ? $"{s.PreConnectPingMs:F1} ms" : "—";
            CurrentPingText = s.CurrentLatencyMs.HasValue ? $"{s.CurrentLatencyMs:F1} ms" : "—";
            JitterLossText = s.CurrentJitterMs.HasValue || s.CurrentPacketLossPercent.HasValue
                ? $"Jitter: {s.CurrentJitterMs?.ToString("F1") ?? "—"} ms · Loss: {s.CurrentPacketLossPercent?.ToString("F1") ?? "0"}%"
                : "—";
            SpeedText = $"{s.CurrentDownloadMbps ?? 0:F2} ↓ / {s.CurrentUploadMbps ?? 0:F2} ↑ Mbps";
            StabilityText = s.State == ConnectionState.Connected
                ? ((s.CurrentPacketLossPercent ?? 0) <= 1.0 ? "Stable" : "Degraded")
                : "Idle";
            if (s.State == ConnectionState.Disconnected)
                DurationText = "00:00:00";

            UpdateButtonLabel();
        });
    }

    private void UpdateButtonLabel()
    {
        ConnectButtonText = IsScanningOrBusy
            ? "CANCEL"
            : IsConnected ? "DISCONNECT" : "CONNECT";
    }
}

