using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class NetworkLabViewModel : ObservableObject
{
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly ISpeedTestService _speedTest;
    private readonly ISessionHistoryRepository _historyRepo;
    private readonly IVpnEngine _vpnEngine;
    private readonly IWorkloadScheduler _scheduler;
    private readonly IRobloxMonitorService _robloxMonitor;
    private readonly LocalizationService _localization;
    private readonly UiModeService _uiMode;

    public UiModeService UiMode => _uiMode;

    private CancellationTokenSource? _labCts;

    // 4.1 Ping Test
    [ObservableProperty] private string _pingTarget = "1.1.1.1";
    [ObservableProperty] private int _pingPort = 443;
    [ObservableProperty] private int _pingCount = 10;
    [ObservableProperty] private int _pingIntervalMs = 300;
    [ObservableProperty] private int _pingTimeoutMs = 1500;
    [ObservableProperty] private string _pingSummaryText = "Ready to run multi-sample ICMP/TCP ping diagnostics.";
    [ObservableProperty] private bool _isPingRunning;
    [ObservableProperty] private bool _hasPingResults;
    public ObservableCollection<LatencySample> PingSamples { get; } = new();
    public ObservableCollection<double> PingChartSeries { get; } = new();

    // 4.2 Speed Test
    [ObservableProperty] private bool _isSpeedTesting;
    [ObservableProperty] private bool _hasSpeedResults;
    [ObservableProperty] private string _speedStage = "Idle";
    [ObservableProperty] private double _speedProgressPercent;
    [ObservableProperty] private string _downloadResultText = "— Mbps";
    [ObservableProperty] private string _uploadResultText = "— Mbps";
    [ObservableProperty] private string _unloadedLatencyText = "— ms";
    [ObservableProperty] private string _loadedLatencyText = "— ms";
    [ObservableProperty] private string _speedEndpointNote = "Uses official Cloudflare Speed Test (speed.cloudflare.com).";
    public ObservableCollection<double> SpeedChartSeries { get; } = new();

    // 4.3 Route & DNS Test
    [ObservableProperty] private string _routeTarget = "1.1.1.1";
    [ObservableProperty] private bool _isTracing;
    [ObservableProperty] private bool _hasTracerouteResults;
    [ObservableProperty] private string _dnsHostname = "www.roblox.com";
    [ObservableProperty] private string _dnsCustomResolver = "1.1.1.1";
    [ObservableProperty] private string _dnsResultText = "Ready.";
    public ObservableCollection<TracerouteHop> TracerouteHops { get; } = new();
    public ObservableCollection<NetworkAdapterInfo> NetworkAdapters { get; } = new();

    // 4.4 Stability Test
    [ObservableProperty] private string _stabilityTarget = "1.1.1.1";
    [ObservableProperty] private int _stabilityDurationSeconds = 30;
    [ObservableProperty] private bool _isStabilityRunning;
    [ObservableProperty] private bool _hasStabilityResults;
    [ObservableProperty] private string _stabilitySummaryText = "Run a sustained probe test to measure jitter, packet loss, and disconnections.";
    public ObservableCollection<StabilityTestResult> SavedStabilityTests { get; } = new();
    public ObservableCollection<double> StabilityChartSeries { get; } = new();

    // 4.5 DNS & Leak Test
    [ObservableProperty] private bool _isLeakTesting;
    [ObservableProperty] private bool _hasLeakResults;
    [ObservableProperty] private DnsLeakReport? _leakReport;

    public NetworkLabViewModel(
        INetworkDiagnosticsService diagnostics,
        ISpeedTestService speedTest,
        ISessionHistoryRepository historyRepo,
        IVpnEngine vpnEngine,
        IWorkloadScheduler scheduler,
        IRobloxMonitorService robloxMonitor,
        LocalizationService localization,
        UiModeService uiMode)
    {
        _diagnostics = diagnostics;
        _speedTest = speedTest;
        _historyRepo = historyRepo;
        _vpnEngine = vpnEngine;
        _scheduler = scheduler;
        _robloxMonitor = robloxMonitor;
        _localization = localization;
        _uiMode = uiMode;

        _localization.LanguageChanged += _lang =>
        {
            if (!IsPingRunning && PingSamples.Count == 0)
                PingSummaryText = _localization.IsVietnamese
                    ? "Sẵn sàng đo ping đa mẫu bằng ICMP / TCP."
                    : "Ready to run multi-sample ICMP/TCP ping diagnostics.";
            if (!IsStabilityRunning)
                StabilitySummaryText = _localization.IsVietnamese
                    ? "Chạy bài đo liên tục để kiểm tra jitter, packet loss và sự cố rớt kết nối."
                    : "Run a sustained probe test to measure jitter, packet loss, and disconnections.";
        };
    }

    public async Task LoadAsync()
    {
        RefreshAdapters();
        var saved = await _historyRepo.GetStabilityTestsAsync();
        SavedStabilityTests.Clear();
        foreach (var item in saved) SavedStabilityTests.Add(item);
    }

    [RelayCommand]
    private void RefreshAdapters()
    {
        NetworkAdapters.Clear();
        foreach (var a in _diagnostics.GetNetworkAdapters())
            NetworkAdapters.Add(a);
    }

    [RelayCommand]
    private void CancelActiveTest() => _labCts?.Cancel();

    [RelayCommand]
    private async Task RunPingTestAsync()
    {
        if (IsPingRunning) return;
        _labCts = new CancellationTokenSource();
        IsPingRunning = true;
        HasPingResults = true;
        PingSamples.Clear();
        PingChartSeries.Clear();
        PingSummaryText = $"Probing {PingTarget}...";

        try
        {
            var progress = new Progress<LatencySample>(s =>
            {
                PingSamples.Add(s);
                PingChartSeries.Add(s.Success && s.RoundTripMs.HasValue ? s.RoundTripMs.Value : 0);
                while (PingChartSeries.Count > 300) PingChartSeries.RemoveAt(0);
                OnPropertyChanged(nameof(PingChartSeries));
            });

            var scheduled = await _scheduler.EnqueueAsync(
                new WorkloadTaskOptions
                {
                    TaskKey = "network-ping-test",
                    DisplayName = $"Ping Test ({PingTarget.Trim()})",
                    Priority = WorkloadPriority.InteractiveDiagnostics,
                    Timeout = TimeSpan.FromMinutes(3)
                },
                token => _diagnostics.ProbeLatencyAsync(
                    PingTarget.Trim(), PingPort, null, Math.Clamp(PingCount, 1, 100), Math.Clamp(PingTimeoutMs, 300, 5000), Math.Clamp(PingIntervalMs, 100, 3000), progress, token),
                _labCts.Token);

            if (scheduled.Status == WorkloadSubmissionStatus.RejectedDuplicate)
            {
                PingSummaryText = "A ping test is already running.";
                return;
            }
            if (scheduled.Status == WorkloadSubmissionStatus.Cancelled)
            {
                PingSummaryText = "Ping test cancelled.";
                return;
            }

            var summary = scheduled.Value;
            PingSummaryText = summary is not null && summary.Received > 0
                ? $"Method: {summary.ProbeMethod} | Avg: {summary.AverageMs:F1} ms | Median: {summary.MedianMs:F1} ms | Min: {summary.MinMs:F1} ms | Max: {summary.MaxMs:F1} ms | Jitter: {summary.JitterMs:F1} ms | Loss: {summary.PacketLossPercent:F1}%"
                : $"Failed ({summary?.PacketLossPercent ?? 100:F0}% loss): {summary?.Note ?? scheduled.Message}";
        }
        catch (OperationCanceledException)
        {
            PingSummaryText = "Ping test cancelled.";
        }
        finally
        {
            IsPingRunning = false;
            _labCts?.Dispose();
            _labCts = null;
        }
    }

    [RelayCommand]
    private async Task RunSpeedTestAsync()
    {
        if (IsSpeedTesting) return;

        // Section 3 & 4: Protect active Roblox gaming sessions from bandwidth saturation
        if (_robloxMonitor.CurrentStatus.IsRobloxRunning)
        {
            var confirm = System.Windows.MessageBox.Show(
                "Roblox is currently running. Running a full Speed Test saturates upload/download bandwidth and may cause in-game ping spikes.\n\nDo you still want to run the Speed Test right now?",
                "Active Gaming Load Protection",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (confirm != System.Windows.MessageBoxResult.Yes)
            {
                SpeedStage = "Paused (Roblox Active)";
                return;
            }
        }

        _labCts = new CancellationTokenSource();
        IsSpeedTesting = true;
        HasSpeedResults = true;
        SpeedChartSeries.Clear();
        SpeedProgressPercent = 0;

        try
        {
            var progress = new Progress<SpeedTestProgress>(p =>
            {
                SpeedStage = p.Stage;
                SpeedProgressPercent = p.ProgressPercent;
                if (p.CurrentMbps > 0)
                {
                    SpeedChartSeries.Add(p.CurrentMbps);
                    while (SpeedChartSeries.Count > 300) SpeedChartSeries.RemoveAt(0);
                    OnPropertyChanged(nameof(SpeedChartSeries));
                }
            });

            var scheduled = await _scheduler.EnqueueAsync(
                new WorkloadTaskOptions
                {
                    TaskKey = "network-speed-test",
                    DisplayName = "Cloudflare Speed Test",
                    Priority = WorkloadPriority.BackgroundScan,
                    Timeout = TimeSpan.FromMinutes(2),
                    PauseDuringActiveGaming = false // User already explicitly confirmed if Roblox is running
                },
                token => _speedTest.RunSpeedTestAsync(progress, token),
                _labCts.Token);

            if (scheduled.Status == WorkloadSubmissionStatus.RejectedDuplicate)
            {
                SpeedStage = "Already Running";
                return;
            }
            if (scheduled.Status == WorkloadSubmissionStatus.Cancelled)
            {
                SpeedStage = "Cancelled";
                return;
            }

            var res = scheduled.Value;
            if (res is not null && res.Success)
            {
                DownloadResultText = $"{res.DownloadMbps:F2} Mbps";
                UploadResultText = $"{res.UploadMbps:F2} Mbps";
                UnloadedLatencyText = res.UnloadedLatencyMs.HasValue ? $"{res.UnloadedLatencyMs:F1} ms" : "—";
                LoadedLatencyText = res.LoadedDownloadLatencyMs.HasValue ? $"{res.LoadedDownloadLatencyMs:F1} ms" : "—";
                SpeedEndpointNote = $"{res.EndpointLabel} · Packet Loss: {res.PacketLossPercent:F1}% · {res.MeasuredAtUtc.LocalDateTime:T}";
            }
            else
            {
                SpeedStage = "Failed";
                SpeedEndpointNote = res?.ErrorMessage ?? scheduled.Message ?? "Speed test failed.";
            }
        }
        catch (OperationCanceledException)
        {
            SpeedStage = "Cancelled";
        }
        finally
        {
            IsSpeedTesting = false;
            _labCts?.Dispose();
            _labCts = null;
        }
    }

    [RelayCommand]
    private async Task RunTracerouteAsync()
    {
        if (IsTracing) return;
        _labCts = new CancellationTokenSource();
        IsTracing = true;
        HasTracerouteResults = true;
        TracerouteHops.Clear();

        try
        {
            var progress = new Progress<TracerouteHop>(h => TracerouteHops.Add(h));
            await _diagnostics.RunTracerouteAsync(RouteTarget.Trim(), 24, 1500, progress, _labCts.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsTracing = false;
            _labCts?.Dispose();
            _labCts = null;
        }
    }

    [RelayCommand]
    private async Task RunDnsTestAsync()
    {
        DnsResultText = "Resolving...";
        var sysRes = await _diagnostics.TestDnsResolutionAsync(DnsHostname.Trim(), null);
        var customRes = !string.IsNullOrWhiteSpace(DnsCustomResolver)
            ? await _diagnostics.TestDnsResolutionAsync(DnsHostname.Trim(), DnsCustomResolver.Trim())
            : null;

        string sysLine = sysRes.Success
            ? $"System DNS: {sysRes.ElapsedMs:F1} ms -> {string.Join(", ", sysRes.ResolvedAddresses.Take(3))}"
            : $"System DNS Failed: {sysRes.ErrorMessage}";

        string customLine = customRes is null
            ? ""
            : customRes.Success
                ? $" | Direct ({customRes.ResolverUsed}): {customRes.ElapsedMs:F1} ms -> {string.Join(", ", customRes.ResolvedAddresses.Take(3))}"
                : $" | Direct ({customRes.ResolverUsed}) Failed: {customRes.ErrorMessage}";

        DnsResultText = sysLine + customLine;
    }

    [RelayCommand]
    private async Task RunStabilityTestAsync()
    {
        if (IsStabilityRunning) return;
        _labCts = new CancellationTokenSource();
        IsStabilityRunning = true;
        HasStabilityResults = true;
        StabilityChartSeries.Clear();
        StabilitySummaryText = $"Running {StabilityDurationSeconds}s stability test against {StabilityTarget}...";

        try
        {
            var activeSrv = _vpnEngine.CurrentStatus.ActiveServer;
            var progress = new Progress<StabilityTestPoint>(pt =>
            {
                StabilityChartSeries.Add(pt.Dropped ? 0 : (pt.PingMs ?? 0));
                OnPropertyChanged(nameof(StabilityChartSeries));
            });

            var result = await _diagnostics.RunStabilityTestAsync(
                StabilityTarget.Trim(), 443, activeSrv?.Id, activeSrv?.Name ?? "Direct Route",
                StabilityDurationSeconds, 1000, progress, _labCts.Token);

            await _historyRepo.SaveStabilityTestAsync(result);
            SavedStabilityTests.Insert(0, result);
            StabilitySummaryText = $"Score: {result.StabilityScorePercent:F1}% | Avg Ping: {result.AveragePingMs:F1} ms | StdDev: {result.PingFluctuationStdDevMs:F1} ms | Jitter: {result.JitterMs:F1} ms | Loss: {result.PacketLossPercent:F1}% | Drops: {result.DisconnectionEvents}";
        }
        catch (OperationCanceledException)
        {
            StabilitySummaryText = "Stability test cancelled.";
        }
        finally
        {
            IsStabilityRunning = false;
            _labCts?.Dispose();
            _labCts = null;
        }
    }

    [RelayCommand]
    private async Task RunLeakTestAsync()
    {
        IsLeakTesting = true;
        HasLeakResults = true;
        try
        {
            var st = _vpnEngine.CurrentStatus;
            LeakReport = await _diagnostics.RunDnsAndLeakTestAsync(
                st.State == ConnectionState.Connected,
                st.ActiveServer?.EndpointAddress);
        }
        finally
        {
            IsLeakTesting = false;
        }
    }
}

