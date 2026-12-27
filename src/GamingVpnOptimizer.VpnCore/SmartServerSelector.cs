using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;

namespace GamingVpnOptimizer.VpnCore;

public sealed class SmartServerSelector : ISmartServerSelector
{
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly IServerRepository _serverRepo;
    private readonly object _activeScanLock = new();
    private CancellationTokenSource? _activeScanCts;

    public SmartServerSelector(INetworkDiagnosticsService diagnostics, IServerRepository serverRepo)
    {
        _diagnostics = diagnostics;
        _serverRepo = serverRepo;
    }

    public async Task<IReadOnlyList<VpnServer>> ScanAndRankServersAsync(
        IReadOnlyList<VpnServer> candidates,
        SmartConnectOptions options,
        IProgress<SmartConnectProgress>? progress = null,
        CancellationToken ct = default)
    {
        var enabled = candidates.Where(s => s.IsEnabled && !string.IsNullOrWhiteSpace(s.EndpointAddress)).ToList();
        if (enabled.Count == 0)
            return Array.Empty<VpnServer>();

        // Module 6E: Cancel any obsolete overlapping scan immediately so weak PCs never run duplicate probe storms
        CancellationTokenSource linkedCts;
        lock (_activeScanLock)
        {
            try { _activeScanCts?.Cancel(); } catch { }
            _activeScanCts?.Dispose();
            _activeScanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linkedCts = _activeScanCts;
        }
        var scanCt = linkedCts.Token;

        int tested = 0;
        string? bestName = null;
        double? bestPing = null;
        object bestLock = new();

        int maxConcurrency = Math.Clamp(options.MaxScanConcurrency, 1, 12);
        int probes = Math.Clamp(options.ProbesPerServer, 3, 10);
        int timeoutMs = Math.Clamp(options.ScanTimeoutMs, 400, 5000);

        progress?.Report(new SmartConnectProgress
        {
            Phase = "Scanning Servers...",
            TotalServers = enabled.Count,
            TestedServers = 0,
            DetailMessage = $"Running {probes} live probes per server (max {maxConcurrency} concurrent workers)..."
        });

        using var concurrency = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = enabled.Select(async server =>
        {
            await concurrency.WaitAsync(scanCt);
            try
            {
                scanCt.ThrowIfCancellationRequested();
                var summary = await _diagnostics.ProbeLatencyAsync(
                    server.EndpointAddress,
                    server.EndpointPort,
                    server.Protocol,
                    count: probes,
                    timeoutMs: timeoutMs,
                    intervalMs: 80,
                    ct: scanCt);

                bool reachable = summary.Received > 0 && summary.MedianMs.HasValue;
                double reliability = reachable
                    ? Math.Clamp(100.0 - (summary.PacketLossPercent * 3.0) - ((summary.JitterMs ?? 0) * 0.5), 0.0, 100.0)
                    : 0.0;

                var metrics = new ServerMetrics
                {
                    AveragePingMs = summary.AverageMs,
                    MedianPingMs = summary.MedianMs,
                    MinPingMs = summary.MinMs,
                    MaxPingMs = summary.MaxMs,
                    JitterMs = summary.JitterMs,
                    PacketLossPercent = summary.PacketLossPercent,
                    DownloadMbps = server.LastMetrics?.DownloadMbps,
                    UploadMbps = server.LastMetrics?.UploadMbps,
                    ServerLoadPercent = server.ServerLoadPercent,
                    ReliabilityScore = Math.Round(reliability, 1),
                    ProbeMethod = summary.ProbeMethod,
                    IsReachable = reachable,
                    MeasuredAtUtc = DateTimeOffset.UtcNow,
                    DiagnosticNote = summary.Note
                };

                metrics.HealthStatus = ServerScoringEngine.ClassifyHealth(metrics);
                metrics.CompositeScore = ServerScoringEngine.ComputeCompositeScore(metrics, options.Weights);
                server.LastMetrics = metrics;

                await _serverRepo.UpdateMetricsAsync(server.Id, metrics, scanCt);

                int nowTested;
                string? currentBestName;
                double? currentBestPing;
                lock (bestLock)
                {
                    tested++;
                    nowTested = tested;
                    if (reachable && metrics.MedianPingMs.HasValue &&
                        metrics.PacketLossPercent <= options.MaxAcceptablePacketLossPercent &&
                        (!bestPing.HasValue || metrics.MedianPingMs.Value < bestPing.Value))
                    {
                        bestPing = metrics.MedianPingMs.Value;
                        bestName = $"{server.Name} ({server.Country})";
                    }
                    currentBestName = bestName;
                    currentBestPing = bestPing;
                }

                progress?.Report(new SmartConnectProgress
                {
                    Phase = "Scanning Servers...",
                    TotalServers = enabled.Count,
                    TestedServers = nowTested,
                    CurrentBestServerName = currentBestName,
                    CurrentBestPingMs = currentBestPing,
                    DetailMessage = reachable
                        ? $"{server.Name}: {metrics.MedianPingMs:F1} ms ({metrics.ProbeMethod})"
                        : $"{server.Name}: Unreachable / Offline"
                });
            }
            finally
            {
                concurrency.Release();
            }
        });

        await Task.WhenAll(tasks);

        var ranked = ServerScoringEngine.FilterAndRank(enabled, options);
        progress?.Report(new SmartConnectProgress
        {
            Phase = ranked.Count > 0 ? "Ranking Complete" : "No Eligible Servers Found",
            TotalServers = enabled.Count,
            TestedServers = enabled.Count,
            CurrentBestServerName = ranked.FirstOrDefault()?.Name,
            CurrentBestPingMs = ranked.FirstOrDefault()?.LastMetrics?.MedianPingMs,
            DetailMessage = ranked.Count > 0
                ? $"Best candidate: {ranked[0].Name} ({ranked[0].LastMetrics?.MedianPingMs:F1} ms median, {ranked[0].LastMetrics?.JitterMs:F1} ms jitter)"
                : "No servers passed latency and packet loss thresholds."
        });

        return ranked;
    }
}

