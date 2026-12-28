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
    private readonly IWireGuardEngineManager _wireGuardManager;
    private readonly LocalizationService _localization;
    private readonly AdaptiveRuntimeController _adaptiveController;
    private readonly UiModeService _uiMode;
    private readonly DispatcherTimer _durationTimer;

    public UiModeService UiMode => _uiMode;
    private readonly DispatcherTimer _qualityMonitorTimer;
    private readonly List<ConnectionQualityPoint> _qualityHistoryBuffer = new();
    private CancellationTokenSource? _connectCts;
    private bool _isSamplingQuality;

    public sealed record ConnectionQualityPoint(
        DateTimeOffset TimestampUtc,
        double LatencyMs,
        double JitterMs,
        double PacketLossPercent,
        bool IsVpnConnected);

    // Live Connection Quality Chart state (real measurements only — never fabricated)
    public ObservableCollection<double> ChartLatencySeries { get; } = new();
    public ObservableCollection<double> ChartJitterSeries { get; } = new();
    public ObservableCollection<double> ChartLossSeries { get; } = new();
    public IReadOnlyList<string> ChartTimeRanges { get; } = new[] { "1m", "5m", "15m" };

    [ObservableProperty] private string _selectedChartTimeRange = "5m";
    [ObservableProperty] private bool _isQualityMonitoringActive = true;
    [ObservableProperty] private string _pauseResumeMonitorText = "Pause";
    [ObservableProperty] private bool _hasChartData;
    [ObservableProperty] private string _chartSummaryLine = "Collecting real network telemetry (1.1.1.1)...";
    [ObservableProperty] private string _chartLatencyLegend = "Latency: — ms";
    [ObservableProperty] private string _chartJitterLegend = "Jitter: — ms";
    [ObservableProperty] private string _chartLossLegend = "Loss: — %";
    [ObservableProperty] private string _beforeAfterVpnSummary = "Direct baseline measuring... Connect VPN to compare Before vs After VPN.";
    [ObservableProperty] private bool _hasBeforeAfterComparison;

    private double? _beforeVpnAvgLatency;
    private double? _beforeVpnAvgJitter;
    private double? _beforeVpnAvgLoss;
    private double? _afterVpnAvgLatency;
    private double? _afterVpnAvgJitter;
    private double? _afterVpnAvgLoss;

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
    [ObservableProperty] private string _latencyMetricLabel = "Direct Internet Ping";
    [ObservableProperty] private string _latencySubLabel = "Direct baseline (VPN off)";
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

    // Compact Inline WireGuard Status Pill (Actual runtime + version detection; click -> Settings > Protocol & DNS)
    [ObservableProperty] private string _wireGuardInlineStatus = "Checking WireGuard...";
    [ObservableProperty] private WireGuardRuntimeState _wireGuardRuntimeState = WireGuardRuntimeState.NotInstalled;
    [ObservableProperty] private string _engineReadinessSummary = string.Empty;
    [ObservableProperty] private bool _hasEngineWarning;
    [ObservableProperty] private string _connectButtonText = "CONNECT";
    [ObservableProperty] private bool _isConnected;

    public Action? NavigateToSmartConnect { get; set; }
    public Action? NavigateToOptimizer { get; set; }
    public Action? NavigateToProtocolSettings { get; set; }

    public DashboardViewModel(
        IVpnEngine vpnEngine,
        ISettingsStore settingsStore,
        IWindowsOptimizerService optimizer,
        INetworkDiagnosticsService diagnostics,
        IWireGuardEngineManager wireGuardManager,
        LocalizationService localization,
        AdaptiveRuntimeController adaptiveController,
        UiModeService uiMode)
    {
        _vpnEngine = vpnEngine;
        _settingsStore = settingsStore;
        _optimizer = optimizer;
        _diagnostics = diagnostics;
        _wireGuardManager = wireGuardManager;
        _localization = localization;
        _adaptiveController = adaptiveController;
        _uiMode = uiMode;

        _vpnEngine.StatusChanged += OnVpnStatusChanged;
        _settingsStore.SettingsSaved += s =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                SelectionModeBadge = s.SmartConnect.AutoSelectLowestPing
                    ? "AUTO LOWEST PING"
                    : s.SmartConnect.SelectionMode.ToString().ToUpperInvariant();
            });
        };
        _localization.LanguageChanged += _lang =>
        {
            UpdateButtonLabel();
            UpdateMonitorToggleLabel();
            UpdateLatencyLabels();
            CopyIpLabel = _localization.IsVietnamese ? "Chép" : "Copy";
            _ = RefreshEngineReadinessAsync();
            UpdateBeforeAfterVpnSummary();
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

        _qualityMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(2, _adaptiveController.EffectiveTuning.ResourceMonitorIntervalSeconds)) };
        _qualityMonitorTimer.Tick += async (_, _) => await SampleLiveQualityAsync();
        _qualityMonitorTimer.Start();

        _adaptiveController.TuningChanged += ApplyAdaptiveTuning;
    }

    private void ApplyAdaptiveTuning(AdaptiveRuntimeTuning tuning)
    {
        _qualityMonitorTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, tuning.ResourceMonitorIntervalSeconds));

        // Suspend inactive dashboard chart updates while minimized/hidden in tray (VPN Core tunnel monitor stays untouched!)
        if (tuning.IsBackgroundThrottled && !IsConnected)
        {
            _qualityMonitorTimer.Stop();
        }
        else if (IsQualityMonitoringActive && !_qualityMonitorTimer.IsEnabled)
        {
            _qualityMonitorTimer.Start();
        }

        // Trim buffered chart history to profile cap (Lite: 120, Balanced: 300, Performance: 600)
        int maxPoints = Math.Max(30, tuning.MaxChartPoints);
        if (_qualityHistoryBuffer.Count > maxPoints)
        {
            _qualityHistoryBuffer.RemoveRange(0, _qualityHistoryBuffer.Count - maxPoints);
            RebuildVisibleChartSeries();
        }
    }

    public async Task InitializeAsync()
    {
        await RefreshEngineReadinessAsync();
        var s = await _settingsStore.LoadAsync();
        SelectionModeBadge = s.SmartConnect.AutoSelectLowestPing ? "AUTO LOWEST PING" : s.SmartConnect.SelectionMode.ToString().ToUpperInvariant();
        CopyIpLabel = _localization.IsVietnamese ? "Chép" : "Copy";
        UpdateMonitorToggleLabel();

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

        // Kick off an immediate legitimate baseline measurement so the Dashboard chart shows real data quickly
        _ = SampleLiveQualityAsync();
    }

    partial void OnSelectedChartTimeRangeChanged(string value)
    {
        RebuildVisibleChartSeries();
    }

    [RelayCommand]
    private void ToggleQualityMonitoring()
    {
        IsQualityMonitoringActive = !IsQualityMonitoringActive;
        if (IsQualityMonitoringActive)
        {
            _qualityMonitorTimer.Start();
            _ = SampleLiveQualityAsync();
        }
        else
        {
            _qualityMonitorTimer.Stop();
        }
        UpdateMonitorToggleLabel();
    }

    [RelayCommand]
    private void ClearQualityChart()
    {
        _qualityHistoryBuffer.Clear();
        _beforeVpnAvgLatency = _beforeVpnAvgJitter = _beforeVpnAvgLoss = null;
        _afterVpnAvgLatency = _afterVpnAvgJitter = _afterVpnAvgLoss = null;
        RebuildVisibleChartSeries();
        UpdateBeforeAfterVpnSummary();
    }

    private void UpdateMonitorToggleLabel()
    {
        bool vi = _localization.IsVietnamese;
        PauseResumeMonitorText = IsQualityMonitoringActive
            ? (vi ? "Tạm dừng" : "Pause")
            : (vi ? "Tiếp tục" : "Resume");
    }

    public async Task SampleLiveQualityAsync()
    {
        if (!IsQualityMonitoringActive || _isSamplingQuality || IsScanningOrBusy)
            return;

        // Module 6A: In Lite Mode (or under resource pressure), avoid unnecessary passive probes when disconnected
        var currentVpn = _vpnEngine.CurrentStatus;
        if (currentVpn.State != ConnectionState.Connected && !_adaptiveController.EffectiveTuning.PassiveNetworkMonitoringEnabled)
        {
            ChartSummaryLine = _localization.IsVietnamese
                ? "Chế độ Lite: tạm tắt đo nền thụ động để tiết kiệm CPU/RAM (tự bật khi kết nối VPN)."
                : "Lite / Power-Save Mode: passive background polling paused until VPN connects.";
            return;
        }

        _isSamplingQuality = true;
        try
        {
            var vpnStatus = _vpnEngine.CurrentStatus;
            bool connected = vpnStatus.State == ConnectionState.Connected;

            double? latency = null;
            double jitter = 0;
            double loss = 0;

            if (connected && vpnStatus.CurrentLatencyMs.HasValue)
            {
                latency = vpnStatus.CurrentLatencyMs.Value;
                jitter = vpnStatus.CurrentJitterMs ?? 0;
                loss = vpnStatus.CurrentPacketLossPercent ?? 0;
            }
            else
            {
                // Legitimate direct ISP baseline measurement (never fabricated)
                var probe = await Task.Run(() => _diagnostics.ProbeLatencyAsync("1.1.1.1", 443, null, count: 3, timeoutMs: 1200, intervalMs: 60));
                if (probe.Received > 0 && probe.MedianMs.HasValue)
                {
                    latency = Math.Round(probe.MedianMs.Value, 1);
                    jitter = Math.Round(probe.JitterMs ?? 0, 1);
                    loss = Math.Round(probe.PacketLossPercent, 1);
                }
                else
                {
                    loss = 100.0;
                }
            }

            if (latency.HasValue)
            {
                RecordQualitySample(latency.Value, jitter, loss, connected);
            }
            else
            {
                ChartSummaryLine = _localization.IsVietnamese
                    ? "Không thể đo tuyến mạng (mất kết nối hoặc timeout)."
                    : "Unable to reach baseline target (network offline or timed out).";
            }
        }
        catch { }
        finally
        {
            _isSamplingQuality = false;
        }
    }

    public void RecordQualitySample(double latencyMs, double jitterMs, double packetLossPercent, bool isVpnConnected)
    {
        var now = DateTimeOffset.UtcNow;
        _qualityHistoryBuffer.Add(new ConnectionQualityPoint(now, latencyMs, jitterMs, packetLossPercent, isVpnConnected));

        // Retain up to 15 minutes of real history, bounded by active profile chart retention cap
        var cutoff15m = now.AddMinutes(-15);
        _qualityHistoryBuffer.RemoveAll(p => p.TimestampUtc < cutoff15m);
        int maxPoints = Math.Max(30, _adaptiveController.EffectiveTuning.MaxChartPoints);
        if (_qualityHistoryBuffer.Count > maxPoints)
            _qualityHistoryBuffer.RemoveRange(0, _qualityHistoryBuffer.Count - maxPoints);

        // Update Before VPN vs After VPN averages from real observed samples
        var directSamples = _qualityHistoryBuffer.Where(p => !p.IsVpnConnected).ToList();
        if (directSamples.Count > 0)
        {
            _beforeVpnAvgLatency = Math.Round(directSamples.Average(p => p.LatencyMs), 1);
            _beforeVpnAvgJitter = Math.Round(directSamples.Average(p => p.JitterMs), 1);
            _beforeVpnAvgLoss = Math.Round(directSamples.Average(p => p.PacketLossPercent), 1);
        }

        var vpnSamples = _qualityHistoryBuffer.Where(p => p.IsVpnConnected).ToList();
        if (vpnSamples.Count > 0)
        {
            _afterVpnAvgLatency = Math.Round(vpnSamples.Average(p => p.LatencyMs), 1);
            _afterVpnAvgJitter = Math.Round(vpnSamples.Average(p => p.JitterMs), 1);
            _afterVpnAvgLoss = Math.Round(vpnSamples.Average(p => p.PacketLossPercent), 1);
        }

        if (!isVpnConnected)
        {
            CurrentPingText = $"{latencyMs:F1} ms";
            PreConnectPingText = $"{latencyMs:F1} ms";
            UpdateLatencyLabels();
            JitterLossText = $"Jitter: {jitterMs:F1} ms · Loss: {packetLossPercent:F1}%";
            StabilityText = packetLossPercent <= 1.0 && jitterMs <= 10.0
                ? (_localization.IsVietnamese ? "Trực tiếp · Ổn định" : "Direct · Stable")
                : (_localization.IsVietnamese ? "Trực tiếp · Dao động" : "Direct · Fluctuating");
        }

        RebuildVisibleChartSeries();
        UpdateBeforeAfterVpnSummary();
    }

    private void RebuildVisibleChartSeries()
    {
        int minutes = SelectedChartTimeRange switch
        {
            "1m" => 1,
            "15m" => 15,
            _ => 5
        };

        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        var visible = _qualityHistoryBuffer.Where(p => p.TimestampUtc >= cutoff).ToList();

        ChartLatencySeries.Clear();
        ChartJitterSeries.Clear();
        ChartLossSeries.Clear();

        foreach (var pt in visible)
        {
            ChartLatencySeries.Add(pt.LatencyMs);
            ChartJitterSeries.Add(pt.JitterMs);
            ChartLossSeries.Add(pt.PacketLossPercent);
        }

        OnPropertyChanged(nameof(ChartLatencySeries));
        OnPropertyChanged(nameof(ChartJitterSeries));
        OnPropertyChanged(nameof(ChartLossSeries));

        HasChartData = visible.Count >= 2;

        if (visible.Count > 0)
        {
            var latest = visible[^1];
            double avgLat = visible.Average(v => v.LatencyMs);
            ChartLatencyLegend = $"Latency: {latest.LatencyMs:F1} ms (Avg {avgLat:F1})";
            ChartJitterLegend = $"Jitter: {latest.JitterMs:F1} ms";
            ChartLossLegend = $"Packet Loss: {latest.PacketLossPercent:F1}%";

            string routeTag = latest.IsVpnConnected
                ? (_localization.IsVietnamese ? "Tuyến VPN" : "VPN Route")
                : (_localization.IsVietnamese ? "Mạng trực tiếp (Baseline)" : "Direct ISP Baseline");
            ChartSummaryLine = $"{routeTag} · {visible.Count} samples ({SelectedChartTimeRange})";
        }
        else
        {
            ChartLatencyLegend = "Latency: — ms";
            ChartJitterLegend = "Jitter: — ms";
            ChartLossLegend = "Packet Loss: — %";
            ChartSummaryLine = _localization.IsVietnamese
                ? "Chưa có dữ liệu đo trong khung thời gian này."
                : "No live measurements recorded in the selected time window yet.";
        }
    }

    private void UpdateBeforeAfterVpnSummary()
    {
        bool vi = _localization.IsVietnamese;
        if (_beforeVpnAvgLatency.HasValue && _afterVpnAvgLatency.HasValue)
        {
            double delta = Math.Round(_afterVpnAvgLatency.Value - _beforeVpnAvgLatency.Value, 1);
            string sign = delta >= 0 ? "+" : "";
            HasBeforeAfterComparison = true;
            BeforeAfterVpnSummary = vi
                ? $"Trước VPN (Direct): {_beforeVpnAvgLatency:F1} ms · Jitter {_beforeVpnAvgJitter:F1} ms · Loss {_beforeVpnAvgLoss:F1}%   |   Sau VPN: {_afterVpnAvgLatency:F1} ms ({sign}{delta:F1} ms) · Jitter {_afterVpnAvgJitter:F1} ms · Loss {_afterVpnAvgLoss:F1}%"
                : $"Before VPN (Direct): {_beforeVpnAvgLatency:F1} ms · Jitter {_beforeVpnAvgJitter:F1} ms · Loss {_beforeVpnAvgLoss:F1}%   |   After VPN: {_afterVpnAvgLatency:F1} ms ({sign}{delta:F1} ms) · Jitter {_afterVpnAvgJitter:F1} ms · Loss {_afterVpnAvgLoss:F1}%";
        }
        else if (_beforeVpnAvgLatency.HasValue)
        {
            HasBeforeAfterComparison = false;
            BeforeAfterVpnSummary = vi
                ? $"Đo nền Trước VPN (Direct ISP): {_beforeVpnAvgLatency:F1} ms · Jitter {_beforeVpnAvgJitter:F1} ms · Loss {_beforeVpnAvgLoss:F1}% — Kết nối VPN để so sánh Trước vs Sau VPN."
                : $"Before VPN Baseline (Direct ISP): {_beforeVpnAvgLatency:F1} ms · Jitter {_beforeVpnAvgJitter:F1} ms · Loss {_beforeVpnAvgLoss:F1}% — Connect VPN to compare Before vs After VPN.";
        }
        else
        {
            HasBeforeAfterComparison = false;
            BeforeAfterVpnSummary = vi
                ? "Đang thu thập thông số mạng nền thực tế..."
                : "Collecting real baseline network metrics...";
        }
    }

    public async Task RefreshEngineReadinessAsync()
    {
        var settings = await _settingsStore.LoadAsync();
        var wgStatus = await _wireGuardManager.InspectInstallationAsync(settings);
        var (wg, _, ovpn, _) = await _vpnEngine.GetEngineReadinessAsync();
        bool vi = _localization.IsVietnamese;

        WireGuardRuntimeState = wgStatus.RuntimeState;
        WireGuardInlineStatus = wgStatus.RuntimeState switch
        {
            WireGuardRuntimeState.Ready => $"WireGuard Ready · v{wgStatus.InstalledVersion}",
            WireGuardRuntimeState.NeedsUpdate => $"WireGuard Needs Update · v{wgStatus.InstalledVersion}",
            WireGuardRuntimeState.Error => vi ? "WireGuard Lỗi Runtime" : "WireGuard Error",
            _ => vi ? "WireGuard Chưa Cài" : "WireGuard Not Installed"
        };

        // Never restore large banner when WireGuard or OpenVPN is available
        if (wg || ovpn)
        {
            EngineReadinessSummary = string.Empty;
            HasEngineWarning = false;
        }
        else
        {
            EngineReadinessSummary = vi
                ? "Chưa cài WireGuard hoặc OpenVPN. Nhấn vào trạng thái WireGuard phía trên để cài đặt."
                : "WireGuard or OpenVPN is not installed. Click the WireGuard status indicator above to install.";
            HasEngineWarning = true;
        }
    }

    [RelayCommand]
    private void OpenProtocolSettings() => NavigateToProtocolSettings?.Invoke();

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
            settings.SmartConnect.MaxScanConcurrency = _adaptiveController.EffectiveTuning.MaxServerScanConcurrency;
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
                ? (string.IsNullOrWhiteSpace(s.ActiveServer.City) ? s.ActiveServer.Country : $"{s.ActiveServer.Country} · {s.ActiveServer.City}")
                : (_localization.IsVietnamese ? "Chưa kết nối" : "Not Connected");
            ActiveCountryCode = s.ActiveServer?.CountryCode ?? "VN";
            CurrentProtocol = s.ActiveServer?.Protocol.ToString() ?? "—";

            if (!string.IsNullOrWhiteSpace(s.PublicIp))
                CurrentIp = s.PublicIp;

            PreConnectPingText = s.PreConnectPingMs.HasValue ? $"{s.PreConnectPingMs:F1} ms" : "—";
            CurrentPingText = s.CurrentLatencyMs.HasValue ? $"{s.CurrentLatencyMs:F1} ms" : "—";
            UpdateLatencyLabels();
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

    private void UpdateLatencyLabels()
    {
        bool vi = _localization.IsVietnamese;
        if (IsConnected)
        {
            LatencyMetricLabel = vi ? "Độ Trễ VPN" : "VPN Latency";
            LatencySubLabel = PreConnectPingText != "—"
                ? (vi ? $"Trước kết nối: {PreConnectPingText}" : $"Pre-connect: {PreConnectPingText}")
                : (vi ? "Đang định tuyến qua VPN" : "Active VPN tunnel");
        }
        else
        {
            LatencyMetricLabel = vi ? "Độ Trễ Mạng Trực Tiếp" : "Direct Internet Ping";
            LatencySubLabel = vi ? "Đo nền (Chưa bật VPN)" : "Direct baseline (VPN off)";
        }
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
