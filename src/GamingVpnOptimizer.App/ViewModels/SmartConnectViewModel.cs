using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class SmartConnectViewModel : ObservableObject
{
    private readonly IVpnEngine _vpnEngine;
    private readonly ISettingsStore _settingsStore;
    private readonly LocalizationService _localization;
    private readonly AdaptiveRuntimeController _adaptiveController;

    public ObservableCollection<VpnServer> RankedServers { get; } = new();

    [ObservableProperty] private bool _autoSelectLowestPing = true;
    [ObservableProperty] private bool _automaticFallback = true;
    [ObservableProperty] private SmartConnectStrategy _strategy = SmartConnectStrategy.LowestVpnPing;
    [ObservableProperty] private double _maxAcceptablePingMs = 180;
    [ObservableProperty] private double _maxAcceptablePacketLossPercent = 5;
    [ObservableProperty] private int _probesPerServer = 4;
    [ObservableProperty] private int _scanTimeoutMs = 1500;

    // Adjustable composite scoring weights
    [ObservableProperty] private double _latencyWeight = 35;
    [ObservableProperty] private double _jitterWeight = 18;
    [ObservableProperty] private double _packetLossWeight = 22;
    [ObservableProperty] private double _downloadWeight = 8;
    [ObservableProperty] private double _uploadWeight = 4;
    [ObservableProperty] private double _serverLoadWeight = 5;
    [ObservableProperty] private double _reliabilityWeight = 8;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _statusText = "Click 'Find Best Server' to run live parallel multi-probe measurements across all enabled VPN servers.";
    [ObservableProperty] private VpnServer? _recommendedServer;

    public IReadOnlyList<SmartConnectStrategy> Strategies { get; } = Enum.GetValues<SmartConnectStrategy>();

    public SmartConnectViewModel(
        IVpnEngine vpnEngine,
        ISettingsStore settingsStore,
        LocalizationService localization,
        AdaptiveRuntimeController adaptiveController)
    {
        _vpnEngine = vpnEngine;
        _settingsStore = settingsStore;
        _localization = localization;
        _adaptiveController = adaptiveController;

        _localization.LanguageChanged += _lang =>
        {
            if (!IsScanning && RankedServers.Count == 0)
            {
                StatusText = _localization.IsVietnamese
                    ? "Nhấn 'TÌM MÁY CHỦ TỐT NHẤT' để đo song song nhiều lần trên toàn bộ máy chủ VPN đang bật."
                    : "Click 'Find Best Server' to run live parallel multi-probe measurements across all enabled VPN servers.";
            }
        };
    }

    public async Task LoadAsync()
    {
        var s = (await _settingsStore.LoadAsync()).SmartConnect;
        AutoSelectLowestPing = s.AutoSelectLowestPing;
        AutomaticFallback = s.AutomaticFallback;
        Strategy = s.Strategy;
        MaxAcceptablePingMs = s.MaxAcceptablePingMs;
        MaxAcceptablePacketLossPercent = s.MaxAcceptablePacketLossPercent;
        ProbesPerServer = s.ProbesPerServer;
        ScanTimeoutMs = s.ScanTimeoutMs;

        LatencyWeight = Math.Round(s.Weights.LatencyWeight * 100);
        JitterWeight = Math.Round(s.Weights.JitterWeight * 100);
        PacketLossWeight = Math.Round(s.Weights.PacketLossWeight * 100);
        DownloadWeight = Math.Round(s.Weights.DownloadSpeedWeight * 100);
        UploadWeight = Math.Round(s.Weights.UploadSpeedWeight * 100);
        ServerLoadWeight = Math.Round(s.Weights.ServerLoadWeight * 100);
        ReliabilityWeight = Math.Round(s.Weights.ReliabilityWeight * 100);
    }

    private SmartConnectOptions BuildOptions() => new()
    {
        AutoSelectLowestPing = AutoSelectLowestPing,
        SelectionMode = AutoSelectLowestPing ? ServerSelectionMode.AutoLowestPing : ServerSelectionMode.AutoSmartScore,
        Strategy = Strategy,
        MaxAcceptablePingMs = MaxAcceptablePingMs,
        MaxAcceptablePacketLossPercent = MaxAcceptablePacketLossPercent,
        ProbesPerServer = Math.Clamp(ProbesPerServer, 3, 10),
        ScanTimeoutMs = Math.Clamp(ScanTimeoutMs, 400, 5000),
        MaxScanConcurrency = _adaptiveController.EffectiveTuning.MaxServerScanConcurrency,
        AutomaticFallback = AutomaticFallback,
        Weights = new ScoringWeights
        {
            LatencyWeight = LatencyWeight / 100.0,
            JitterWeight = JitterWeight / 100.0,
            PacketLossWeight = PacketLossWeight / 100.0,
            DownloadSpeedWeight = DownloadWeight / 100.0,
            UploadSpeedWeight = UploadWeight / 100.0,
            ServerLoadWeight = ServerLoadWeight / 100.0,
            ReliabilityWeight = ReliabilityWeight / 100.0
        }
    };

    [RelayCommand]
    private async Task SaveWeightsAsync()
    {
        var settings = await _settingsStore.LoadAsync();
        settings.SmartConnect = BuildOptions();
        await _settingsStore.SaveAsync(settings);
        StatusText = "Smart Connect preferences and scoring weights saved.";
    }

    [RelayCommand]
    private async Task FindBestServerAsync()
    {
        IsScanning = true;
        ProgressPercent = 5;
        RankedServers.Clear();
        RecommendedServer = null;

        try
        {
            var opts = BuildOptions();
            var settings = await _settingsStore.LoadAsync();
            settings.SmartConnect = opts;
            await _settingsStore.SaveAsync(settings);

            var progress = new Progress<SmartConnectProgress>(p =>
            {
                ProgressPercent = p.ProgressPercent;
                StatusText = $"{p.Phase} ({p.TestedServers}/{p.TotalServers}) — {p.DetailMessage}";
            });

            var ranked = await _vpnEngine.FindBestServersAsync(opts, progress);
            foreach (var srv in ranked) RankedServers.Add(srv);
            RecommendedServer = ranked.FirstOrDefault();

            StatusText = RecommendedServer is not null
                ? $"Recommended Best Server: {RecommendedServer.Name} ({RecommendedServer.Country}) — Median VPN Ping {RecommendedServer.LastMetrics?.MedianPingMs:F1} ms, Jitter {RecommendedServer.LastMetrics?.JitterMs:F1} ms, Composite Score {RecommendedServer.LastMetrics?.CompositeScore:F1}/100."
                : "No eligible VPN servers found. Ensure you have imported active servers in VPN Servers.";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task ConnectRecommendedAsync()
    {
        if (RecommendedServer is null)
        {
            await FindBestServerAsync();
            if (RecommendedServer is null) return;
        }

        IsScanning = true;
        try
        {
            var res = await _vpnEngine.ConnectSpecificServerAsync(RecommendedServer);
            StatusText = res.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }
}

