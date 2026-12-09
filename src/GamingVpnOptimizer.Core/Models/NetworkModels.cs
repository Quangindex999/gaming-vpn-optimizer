namespace GamingVpnOptimizer.Core.Models;

public sealed class LatencySample
{
    public int Sequence { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Success { get; set; }
    public double? RoundTripMs { get; set; }
    public ProbeMethod Method { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class LatencySummary
{
    public string Target { get; set; } = string.Empty;
    public ProbeMethod ProbeMethod { get; set; }
    public int Sent { get; set; }
    public int Received { get; set; }
    public double PacketLossPercent => Sent <= 0 ? 100.0 : Math.Round((double)(Sent - Received) / Sent * 100.0, 2);
    public double? MinMs { get; set; }
    public double? MaxMs { get; set; }
    public double? AverageMs { get; set; }
    public double? MedianMs { get; set; }
    public double? JitterMs { get; set; }
    public IReadOnlyList<LatencySample> Samples { get; set; } = Array.Empty<LatencySample>();
    public string? Note { get; set; }
}

public sealed class SpeedTestProgress
{
    public string Stage { get; set; } = "Idle"; // Latency, Download, Upload, Complete
    public double CurrentMbps { get; set; }
    public double ProgressPercent { get; set; }
    public double? CurrentLatencyMs { get; set; }
}

public sealed class SpeedTestResult
{
    public bool Success { get; set; }
    public string EndpointLabel { get; set; } = "Cloudflare Speed Test";
    public double? UnloadedLatencyMs { get; set; }
    public double? LoadedDownloadLatencyMs { get; set; }
    public double? DownloadMbps { get; set; }
    public double? UploadMbps { get; set; }
    public double? PacketLossPercent { get; set; }
    public IReadOnlyList<double> DownloadTimelineMbps { get; set; } = Array.Empty<double>();
    public IReadOnlyList<double> UploadTimelineMbps { get; set; } = Array.Empty<double>();
    public DateTimeOffset MeasuredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? ErrorMessage { get; set; }
}

public sealed class TracerouteHop
{
    public int HopNumber { get; set; }
    public string Address { get; set; } = "*";
    public string? Hostname { get; set; }
    public double? RoundTripMs { get; set; }
    public string Status { get; set; } = "TimedOut";
}

public sealed class NetworkAdapterInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string InterfaceType { get; set; } = string.Empty;
    public string OperationalStatus { get; set; } = string.Empty;
    public long SpeedMbps { get; set; }
    public string MacAddress { get; set; } = string.Empty;
    public IReadOnlyList<string> IpAddresses { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> Gateways { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> DnsServers { get; set; } = Array.Empty<string>();
    public bool IsVpnTunnel { get; set; }
}

public sealed class DnsResolutionResult
{
    public string Hostname { get; set; } = string.Empty;
    public string ResolverUsed { get; set; } = "System DNS";
    public bool Success { get; set; }
    public double ElapsedMs { get; set; }
    public IReadOnlyList<string> ResolvedAddresses { get; set; } = Array.Empty<string>();
    public string? ErrorMessage { get; set; }
}

public sealed class DnsLeakReport
{
    public DateTimeOffset CheckedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? PublicIpv4 { get; set; }
    public string? PublicIpv6 { get; set; }
    public string? ExpectedVpnExitIp { get; set; }
    public string? GeoLocationHint { get; set; }
    public bool IsVpnConnected { get; set; }
    public bool IsRoutedThroughVpn { get; set; }
    public bool PotentialDnsLeakDetected { get; set; }
    public bool PotentialIpv6LeakDetected { get; set; }
    public IReadOnlyList<string> ActiveSystemDnsServers { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();
    public string Summary { get; set; } = string.Empty;
}

public sealed class StabilityTestPoint
{
    public DateTimeOffset TimestampUtc { get; set; }
    public double? PingMs { get; set; }
    public bool Dropped { get; set; }
}

public sealed class StabilityTestResult
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Target { get; set; } = string.Empty;
    public string? ServerId { get; set; }
    public string? ServerName { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset CompletedUtc { get; set; }
    public int DurationSeconds { get; set; }
    public int TotalProbes { get; set; }
    public int LostProbes { get; set; }
    public double PacketLossPercent => TotalProbes <= 0 ? 100.0 : Math.Round((double)LostProbes / TotalProbes * 100.0, 2);
    public double? AveragePingMs { get; set; }
    public double? PingFluctuationStdDevMs { get; set; }
    public double? JitterMs { get; set; }
    public int DisconnectionEvents { get; set; }
    public double? AverageReconnectionSeconds { get; set; }
    public double StabilityScorePercent { get; set; }
    public IReadOnlyList<StabilityTestPoint> Timeline { get; set; } = Array.Empty<StabilityTestPoint>();
}

