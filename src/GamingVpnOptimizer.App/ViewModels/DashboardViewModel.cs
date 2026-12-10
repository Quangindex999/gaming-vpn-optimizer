using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly IVpnEngine _vpnEngine;
    private readonly ISettingsStore _settingsStore;
    private readonly IWindowsOptimizerService _optimizer;
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly LocalizationService _localization;
    private readonly DispatcherTimer _durationTimer;
    private CancellationTokenSource? _connectCts;

    [ObservableProperty] private ConnectionState _connectionState = ConnectionState.Disconnected;
    [ObservableProperty] private string _statusHeadline = "Disconnected";
    [ObservableProperty] private string _statusDetail = "Auto Lowest Ping is ON. Press CONNECT to scan configured servers and connect to the lowest-latency route.";
    [ObservableProperty] private string _currentLocation = "Not Connected";
    [ObservableProperty] private string _currentServerName = "—";
    [ObservableProperty] private string _currentIp = "Detecting...";
    [ObservableProperty] private string _currentGeoTag = "Direct ISP";
    [ObservableProperty] private string _copyIpLabel = "Copy";
    [ObservableProperty] private string _currentProtocol = "—";
    [ObservableProperty] private string _currentPingText = "—";
    [ObservableProperty] private string _preConnectPingText = "—";
    [ObservableProperty] private string _jitterLossText = "—";
    [ObservableProperty] private string _speedText = "0.0 / 0.0 Mbps";
    [ObservableProperty] private string _durationText = "00:00:00";
    [ObservableProperty] private string _stabilityText = "Idle";
    [ObservableProperty] private string _activeCountryCode = "VN";
    [ObservableProperty] private string _selectionModeBadge = "AUTO LOWEST PING";

    // Live mini-sparkline series (real measured points only)
    public ObservableCollection<double> LatencySparkline { get; } = new();
    public ObservableCollection<double> SpeedSparkline { get; } = new();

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
        INetworkDiagnosticsService diagnostics,
        LocalizationService localization)
    {
        _vpnEngine = vpnEngine;
        _settingsStore = settingsStore;
        _optimizer = optimizer;
        _diagnostics = diagnostics;
        _localization = localization;

        _vpnEngine.StatusChanged += OnVpnStatusChanged;
        _localization.LanguageChanged += _lang =>
        {
            UpdateButtonLabel();
            CopyIpLabel = _localization.IsVietnamese ? "Chép" : "Copy";
            _ = RefreshEngineReadinessAsync();
            if (!IsConnected && !IsScanningOrBusy)
            {
                StatusHeadline = _localization.IsVietnamese ? "Chưa kết nối" : "Disconnected";
                StatusDetail = _localization.IsVietnamese
                    ? "Chế độ Tự động chọn Ping thấp nhất đang BẬT. Nhấn KẾT NỐI để quét các máy chủ đã thêm và chọn tuyến nhanh nhất."
                    : "Auto Lowest Ping is ON. Press CONNECT to scan configured servers and connect to the lowest-latency route.";
                CurrentLocation = _localization.IsVietnamese ? "Chưa kết nối" : "Not Connected";
                StabilityText = _localization.IsVietnamese ? "Chờ" : "Idle";
            }
        };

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
        var s = await _settingsStore.LoadAsync();
        SelectionModeBadge = s.SmartConnect.AutoSelectLowestPing ? "AUTO LOWEST PING" : s.SmartConnect.SelectionMode.ToString().ToUpperInvariant();
        CopyIpLabel = _localization.IsVietnamese ? "Chép" : "Copy";

        try
        {
            var (ipv4, _, geo) = await _diagnostics.GetPublicIpInfoAsync();
            if (!IsConnected && !string.IsNullOrWhiteSpace(ipv4))
            {
                CurrentIp = ipv4;
                CurrentGeoTag = !string.IsNullOrWhiteSpace(geo) ? geo : (_localization.IsVietnamese ? "Mạng trực tiếp" : "Direct ISP");
            }
        }
        catch
        {
            CurrentIp = "Offline";
            CurrentGeoTag = "Unreachable";
        }
    }

    public async Task RefreshEngineReadinessAsync()
    {
        var (wg, wgPath, ovpn, ovpnPath) = await _vpnEngine.GetEngineReadinessAsync();
        bool admin = _optimizer.IsElevatedAdministrator();
        bool vi = _localization.IsVietnamese;

        if (wg || ovpn)
        {
            var parts = new List<string>();
            if (wg) parts.Add(vi ? $"WireGuard: Đã phát hiện ({wgPath})" : $"WireGuard Detected ({wgPath})");
            if (ovpn) parts.Add(vi ? $"OpenVPN: Đã phát hiện ({ovpnPath})" : $"OpenVPN Detected ({ovpnPath})");
            if (!admin) parts.Add(vi ? "Đang chạy quyền thường (cần Admin khi bật tunnel VPN)" : "Standard User mode (Run as Admin to start VPN tunnels)");
            EngineReadinessSummary = string.Join("  ·  ", parts);
            HasEngineWarning = !admin;
        }
        else
        {
            EngineReadinessSummary = vi
                ? "Chưa phát hiện WireGuard hoặc OpenVPN. Phòng đo mạng, Quét máy chủ, Chế độ Roblox và Tối ưu Windows vẫn dùng được ngay; cài WireGuard hoặc OpenVPN để mở tunnel VPN."
                : "No external VPN engine (WireGuard or OpenVPN) detected yet. Network Diagnostics, Smart Scanning, Roblox Checker & Windows Optimizer work immediately; install WireGuard/OpenVPN to open VPN tunnels.";
            HasEngineWarning = true;
        }
    }

    [RelayCommand]
    private async Task CopyIpAsync()
    {
        if (string.IsNullOrWhiteSpace(CurrentIp) || CurrentIp.StartsWith("Detecting") || CurrentIp == "Offline")
            return;

        try
        {
            Clipboard.SetText(CurrentIp);
            CopyIpLabel = _localization.IsVietnamese ? "Đã chép!" : "Copied!";
            await Task.Delay(1500);
            CopyIpLabel = _localization.IsVietnamese ? "Chép" : "Copy";
        }
        catch { }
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
        UpdateButtonLabel();
        ScanProgressPercent = 5;
        ScanPhase = _localization.IsVietnamese ? "Đang quét máy chủ..." : "Scanning Servers...";
        ScanTestedSummary = "0";
        ScanBestCandidate = "—";

        try
        {
            var settings = await _settingsStore.LoadAsync(_connectCts.Token);
            SelectionModeBadge = settings.SmartConnect.AutoSelectLowestPing ? "AUTO LOWEST PING" : settings.SmartConnect.SelectionMode.ToString().ToUpperInvariant();

            var progress = new Progress<SmartConnectProgress>(p =>
            {
                ScanPhase = p.Phase;
                ScanTestedSummary = $"{p.TestedServers} / {p.TotalServers}";
                ScanBestCandidate = p.CurrentBestServerName is not null && p.CurrentBestPingMs.HasValue
                    ? $"{p.CurrentBestServerName} ({p.CurrentBestPingMs:F1} ms)"
                    : "—";
                ScanProgressPercent = p.ProgressPercent;
                StatusDetail = p.DetailMessage ?? p.Phase;
            });

            var result = await _vpnEngine.ConnectSmartAsync(settings.SmartConnect, progress, _connectCts.Token);
            StatusDetail = result.Message;
            if (!result.Success)
            {
                StatusHeadline = _localization.IsVietnamese ? "Kết nối thất bại" : "Connection Failed";
            }
        }
        catch (OperationCanceledException)
        {
            StatusHeadline = _localization.IsVietnamese ? "Đã hủy" : "Cancelled";
            StatusDetail = _localization.IsVietnamese ? "Người dùng đã hủy quá trình kết nối." : "Connection attempt cancelled by user.";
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
            CurrentLocation = s.ActiveServer is not null
                ? $"{s.ActiveServer.Country} · {s.ActiveServer.City}"
                : (_localization.IsVietnamese ? "Chưa kết nối" : "Not Connected");
            ActiveCountryCode = s.ActiveServer?.CountryCode ?? "VN";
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
                ? ((s.CurrentPacketLossPercent ?? 0) <= 1.0 ? (_localization.IsVietnamese ? "Ổn định" : "Stable") : (_localization.IsVietnamese ? "Suy giảm" : "Degraded"))
                : (_localization.IsVietnamese ? "Chờ" : "Idle");

            if (s.CurrentLatencyMs.HasValue)
            {
                LatencySparkline.Add(s.CurrentLatencyMs.Value);
                if (LatencySparkline.Count > 24) LatencySparkline.RemoveAt(0);
                OnPropertyChanged(nameof(LatencySparkline));
            }

            if (s.CurrentDownloadMbps.HasValue || s.CurrentUploadMbps.HasValue)
            {
                SpeedSparkline.Add((s.CurrentDownloadMbps ?? 0) + (s.CurrentUploadMbps ?? 0));
                if (SpeedSparkline.Count > 24) SpeedSparkline.RemoveAt(0);
                OnPropertyChanged(nameof(SpeedSparkline));
            }

            if (s.State == ConnectionState.Disconnected)
            {
                DurationText = "00:00:00";
                ActiveCountryCode = "VN";
                LatencySparkline.Clear();
                SpeedSparkline.Clear();
                OnPropertyChanged(nameof(LatencySparkline));
                OnPropertyChanged(nameof(SpeedSparkline));
            }

            UpdateButtonLabel();
        });
    }

    private void UpdateButtonLabel()
    {
        ConnectButtonText = IsScanningOrBusy
            ? _localization.Get("BtnCancel", "CANCEL")
            : IsConnected
                ? _localization.Get("BtnDisconnect", "DISCONNECT")
                : _localization.Get("BtnConnect", "CONNECT");
    }
}
