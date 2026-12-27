namespace GamingVpnOptimizer.Core.Models;

public sealed class ScoringWeights
{
    public double LatencyWeight { get; set; } = 0.35;
    public double JitterWeight { get; set; } = 0.18;
    public double PacketLossWeight { get; set; } = 0.22;
    public double DownloadSpeedWeight { get; set; } = 0.08;
    public double UploadSpeedWeight { get; set; } = 0.04;
    public double ServerLoadWeight { get; set; } = 0.05;
    public double ReliabilityWeight { get; set; } = 0.08;

    public double Total =>
        LatencyWeight + JitterWeight + PacketLossWeight +
        DownloadSpeedWeight + UploadSpeedWeight + ServerLoadWeight + ReliabilityWeight;
}

public sealed class SmartConnectOptions
{
    public bool AutoSelectLowestPing { get; set; } = true;
    public ServerSelectionMode SelectionMode { get; set; } = ServerSelectionMode.AutoLowestPing;
    public SmartConnectStrategy Strategy { get; set; } = SmartConnectStrategy.LowestVpnPing;
    public double MaxAcceptablePingMs { get; set; } = 180.0;
    public double MaxAcceptablePacketLossPercent { get; set; } = 5.0;
    public int ProbesPerServer { get; set; } = 4;
    public int ScanTimeoutMs { get; set; } = 1500;
    public int MaxScanConcurrency { get; set; } = 4;
    public int MaxFreshnessSeconds { get; set; } = 30;
    public bool AutomaticFallback { get; set; } = true;
    public bool IncludeSpeedTestInFindBest { get; set; } = false;
    public string? ManualSelectedServerId { get; set; }
    public ScoringWeights Weights { get; set; } = new();
}

public sealed class SmartConnectProgress
{
    public string Phase { get; set; } = "Scanning Servers...";
    public int TotalServers { get; set; }
    public int TestedServers { get; set; }
    public string? CurrentBestServerName { get; set; }
    public double? CurrentBestPingMs { get; set; }
    public double ProgressPercent => TotalServers <= 0 ? 0 : Math.Min(100, (double)TestedServers / TotalServers * 100.0);
    public string? DetailMessage { get; set; }
}

public sealed class SmartConnectResult
{
    public bool Success { get; set; }
    public VpnServer? SelectedServer { get; set; }
    public ServerMetrics? PreConnectMetrics { get; set; }
    public IReadOnlyList<VpnServer> RankedCandidates { get; set; } = Array.Empty<VpnServer>();
    public IReadOnlyList<string> AttemptedFailures { get; set; } = Array.Empty<string>();
    public string? VerifiedPublicIp { get; set; }
    public string? VerifiedDnsSummary { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class VpnTunnelStatus
{
    public ConnectionState State { get; set; } = ConnectionState.Disconnected;
    public VpnServer? ActiveServer { get; set; }
    public DateTimeOffset? ConnectedSinceUtc { get; set; }
    public TimeSpan Duration => ConnectedSinceUtc.HasValue && State == ConnectionState.Connected
        ? DateTimeOffset.UtcNow - ConnectedSinceUtc.Value
        : TimeSpan.Zero;
    public string? PublicIp { get; set; }
    public string? TunnelIp { get; set; }
    public double? PreConnectPingMs { get; set; }
    public double? CurrentLatencyMs { get; set; }
    public double? CurrentJitterMs { get; set; }
    public double? CurrentPacketLossPercent { get; set; }
    public double? CurrentDownloadMbps { get; set; }
    public double? CurrentUploadMbps { get; set; }
    public long BytesReceived { get; set; }
    public long BytesSent { get; set; }
    public string? LastError { get; set; }
    public string StatusMessage { get; set; } = "Disconnected";
}

public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ServerSelectionMode SelectionMode { get; set; } = ServerSelectionMode.AutoLowestPing;
    public string? PreferredCountryCode { get; set; }
    public VpnProtocol? PreferredProtocol { get; set; }
    public string? CustomDnsPrimary { get; set; }
    public string? CustomDnsSecondary { get; set; }
    public bool EnableAutoReconnect { get; set; } = true;
    public bool EnableKillSwitch { get; set; } = false;
    public bool EnableRobloxMode { get; set; } = false;
    public double MaxAcceptablePingMs { get; set; } = 150;
    public bool IsBuiltIn { get; set; }

    public string ShortPurpose =>
        EnableRobloxMode ? "Roblox Gaming"
        : EnableKillSwitch ? "Privacy & Security"
        : MaxAcceptablePingMs <= 100 ? "Low Latency"
        : IsBuiltIn ? "General Use" : "Custom";
}

public sealed class ConnectionSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public VpnProtocol Protocol { get; set; }
    public DateTimeOffset StartedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedUtc { get; set; }
    public double? AverageLatencyMs { get; set; }
    public double? PacketLossPercent { get; set; }
    public string? AssignedPublicIp { get; set; }
    public string EndReason { get; set; } = "Active";

    public SessionLifecycleStatus LifecycleStatus
    {
        get
        {
            string r = (EndReason ?? string.Empty).Trim();
            if (r.StartsWith("Failed", StringComparison.OrdinalIgnoreCase) ||
                r.Contains("Error", StringComparison.OrdinalIgnoreCase))
                return SessionLifecycleStatus.Failed;

            if (r.StartsWith("Interrupted", StringComparison.OrdinalIgnoreCase) ||
                r.Contains("Terminated", StringComparison.OrdinalIgnoreCase) ||
                r.Contains("Dropped", StringComparison.OrdinalIgnoreCase))
                return SessionLifecycleStatus.Interrupted;

            if (EndedUtc.HasValue)
                return SessionLifecycleStatus.Disconnected;

            return string.Equals(r, "Active", StringComparison.OrdinalIgnoreCase)
                ? SessionLifecycleStatus.Active
                : SessionLifecycleStatus.Interrupted;
        }
    }

    public string DurationDisplay
    {
        get
        {
            if (EndedUtc.HasValue)
            {
                var span = EndedUtc.Value - StartedUtc;
                if (span < TimeSpan.Zero) span = TimeSpan.Zero;
                return FormatSpan(span);
            }
            if (LifecycleStatus == SessionLifecycleStatus.Active)
            {
                var live = DateTimeOffset.UtcNow - StartedUtc;
                if (live < TimeSpan.Zero) live = TimeSpan.Zero;
                return FormatSpan(live);
            }
            // Interrupted / Failed without verified end time: never invent a fake duration
            return "—";
        }
    }

    public string EndTimeDisplay =>
        EndedUtc.HasValue
            ? EndedUtc.Value.LocalDateTime.ToString("g")
            : LifecycleStatus == SessionLifecycleStatus.Active
                ? "Active"
                : "Not recorded";

    private static string FormatSpan(TimeSpan s) =>
        s.TotalHours >= 1
            ? $"{(int)s.TotalHours:D2}:{s.Minutes:D2}:{s.Seconds:D2}"
            : $"{s.Minutes:D2}:{s.Seconds:D2}";
}

public sealed class SplitTunnelConfig
{
    public bool EnableWireGuardSubnetSplit { get; set; } = false;
    public bool ExcludeLocalLanSubnets { get; set; } = true;
    public string IncludedCidrs { get; set; } = "0.0.0.0/0, ::/0";
    public string ExcludedCidrs { get; set; } = "10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16";
    public bool PerAppSplitSupported => false;
    public string PerAppLimitationReason =>
        "Per-application split tunneling on Windows requires a signed Windows Filtering Platform (WFP) kernel driver. " +
        "To avoid unreliable or fake routing toggles, only genuine WireGuard IP/CIDR AllowedIPs split routing is enabled.";
}

