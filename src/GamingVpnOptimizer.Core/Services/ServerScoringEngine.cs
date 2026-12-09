using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Services;

public static class ServerScoringEngine
{
    public static double CalculateMedian(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
            return double.NaN;

        var sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? Math.Round((sorted[mid - 1] + sorted[mid]) / 2.0, 2)
            : Math.Round(sorted[mid], 2);
    }

    /// <summary>
    /// Calculates RFC 3550-style inter-packet latency jitter (mean absolute difference between consecutive RTT samples).
    /// </summary>
    public static double CalculateJitter(IReadOnlyList<double> orderedRtts)
    {
        if (orderedRtts.Count < 2)
            return 0.0;

        double sumDiff = 0;
        for (int i = 1; i < orderedRtts.Count; i++)
        {
            sumDiff += Math.Abs(orderedRtts[i] - orderedRtts[i - 1]);
        }
        return Math.Round(sumDiff / (orderedRtts.Count - 1), 2);
    }

    public static double CalculateStdDev(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
            return 0.0;

        double mean = values.Average();
        double variance = values.Sum(v => Math.Pow(v - mean, 2)) / values.Count;
        return Math.Round(Math.Sqrt(variance), 2);
    }

    public static ServerHealthStatus ClassifyHealth(ServerMetrics? metrics)
    {
        if (metrics is null || metrics.ProbeMethod == ProbeMethod.None)
            return ServerHealthStatus.Unknown;

        if (!metrics.IsReachable || metrics.PacketLossPercent >= 99.0 || !metrics.MedianPingMs.HasValue)
            return ServerHealthStatus.Offline;

        double ping = metrics.MedianPingMs.Value;
        double jitter = metrics.JitterMs ?? 0;
        double loss = metrics.PacketLossPercent;

        if (ping <= 45 && jitter <= 8 && loss <= 0.5)
            return ServerHealthStatus.Excellent;

        if (ping <= 90 && jitter <= 20 && loss <= 2.0)
            return ServerHealthStatus.Good;

        if (ping <= 160 && jitter <= 40 && loss <= 6.0)
            return ServerHealthStatus.Average;

        return ServerHealthStatus.Poor;
    }

    public static bool IsMetricsFresh(ServerMetrics? metrics, int maxAgeSeconds)
    {
        if (metrics is null || !metrics.IsReachable || !metrics.MedianPingMs.HasValue)
            return false;

        return (DateTimeOffset.UtcNow - metrics.MeasuredAtUtc).TotalSeconds <= maxAgeSeconds;
    }

    public static double ComputeCompositeScore(ServerMetrics metrics, ScoringWeights? weights = null)
    {
        if (!metrics.IsReachable || !metrics.MedianPingMs.HasValue)
            return 0.0;

        weights ??= new ScoringWeights();
        double totalWeight = weights.Total;
        if (totalWeight <= 0)
            totalWeight = 1.0;

        // Normalized sub-scores on [0, 100]
        double ping = metrics.MedianPingMs.Value;
        double latencyScore = Math.Clamp(100.0 - (ping / 2.5), 0.0, 100.0); // 0ms=100, 50ms=80, 125ms=50, 250ms+=0

        double jitter = metrics.JitterMs ?? 15.0;
        double jitterScore = Math.Clamp(100.0 - (jitter * 2.0), 0.0, 100.0); // 0ms=100, 25ms=50, 50ms+=0

        double lossScore = Math.Clamp(100.0 - (metrics.PacketLossPercent * 10.0), 0.0, 100.0); // 0%=100, 5%=50, 10%+=0

        double downloadScore = metrics.DownloadMbps.HasValue
            ? Math.Clamp(metrics.DownloadMbps.Value / 2.0, 0.0, 100.0) // 200 Mbps => 100
            : 50.0; // neutral if not yet speed-tested

        double uploadScore = metrics.UploadMbps.HasValue
            ? Math.Clamp(metrics.UploadMbps.Value / 1.0, 0.0, 100.0) // 100 Mbps => 100
            : 50.0;

        double loadScore = metrics.ServerLoadPercent.HasValue
            ? Math.Clamp(100.0 - metrics.ServerLoadPercent.Value, 0.0, 100.0)
            : 65.0; // neutral if provider doesn't report load

        double reliabilityScore = Math.Clamp(metrics.ReliabilityScore, 0.0, 100.0);

        double weighted =
            (latencyScore * weights.LatencyWeight) +
            (jitterScore * weights.JitterWeight) +
            (lossScore * weights.PacketLossWeight) +
            (downloadScore * weights.DownloadSpeedWeight) +
            (uploadScore * weights.UploadSpeedWeight) +
            (loadScore * weights.ServerLoadWeight) +
            (reliabilityScore * weights.ReliabilityWeight);

        return Math.Round(weighted / totalWeight, 2);
    }

    public static IReadOnlyList<VpnServer> FilterAndRank(
        IEnumerable<VpnServer> servers,
        SmartConnectOptions options)
    {
        var eligible = servers
            .Where(s => s.IsEnabled &&
                        s.LastMetrics is { IsReachable: true, MedianPingMs: not null } m &&
                        m.MedianPingMs.Value <= options.MaxAcceptablePingMs &&
                        m.PacketLossPercent <= options.MaxAcceptablePacketLossPercent)
            .ToList();

        foreach (var s in eligible)
        {
            if (s.LastMetrics is not null)
            {
                s.LastMetrics.CompositeScore = ComputeCompositeScore(s.LastMetrics, options.Weights);
                s.LastMetrics.HealthStatus = ClassifyHealth(s.LastMetrics);
            }
        }

        if (options.SelectionMode == ServerSelectionMode.AutoLowestPing || options.AutoSelectLowestPing)
        {
            return eligible
                .OrderBy(s => s.LastMetrics!.MedianPingMs!.Value)
                .ThenBy(s => s.LastMetrics!.PacketLossPercent)
                .ThenBy(s => s.LastMetrics!.JitterMs ?? double.MaxValue)
                .ThenByDescending(s => s.LastMetrics!.CompositeScore)
                .ToList();
        }

        return eligible
            .OrderByDescending(s => s.LastMetrics!.CompositeScore)
            .ThenBy(s => s.LastMetrics!.MedianPingMs!.Value)
            .ToList();
    }

    public static IEnumerable<VpnServer> SortServers(IEnumerable<VpnServer> servers, ServerSortBy sortBy)
    {
        return sortBy switch
        {
            ServerSortBy.LowestPing => servers.OrderBy(s => s.LastMetrics?.MedianPingMs ?? double.MaxValue),
            ServerSortBy.LowestJitter => servers.OrderBy(s => s.LastMetrics?.JitterMs ?? double.MaxValue),
            ServerSortBy.LowestPacketLoss => servers.OrderBy(s => s.LastMetrics?.PacketLossPercent ?? 100.0),
            ServerSortBy.HighestDownloadSpeed => servers.OrderByDescending(s => s.LastMetrics?.DownloadMbps ?? -1.0),
            ServerSortBy.HighestUploadSpeed => servers.OrderByDescending(s => s.LastMetrics?.UploadMbps ?? -1.0),
            ServerSortBy.LowestServerLoad => servers.OrderBy(s => s.ServerLoadPercent ?? s.LastMetrics?.ServerLoadPercent ?? 101.0),
            ServerSortBy.Country => servers.OrderBy(s => s.Country, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.City, StringComparer.OrdinalIgnoreCase),
            ServerSortBy.Availability => servers.OrderByDescending(s => s.LastMetrics?.IsReachable == true).ThenBy(s => s.LastMetrics?.MedianPingMs ?? double.MaxValue),
            ServerSortBy.SmartScore => servers.OrderByDescending(s => s.LastMetrics?.CompositeScore ?? -1.0),
            _ => servers
        };
    }
}

