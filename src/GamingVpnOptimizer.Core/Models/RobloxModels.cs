namespace GamingVpnOptimizer.Core.Models;

public sealed class RegionAccessibilityRecord
{
    public string CountryCode { get; set; } = string.Empty;
    public string CountryName { get; set; } = string.Empty;
    public RegionAccessStatus AccessibilityStatus { get; set; } = RegionAccessStatus.Unverified;
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public string VerificationSource { get; set; } = "Not yet verified";
    public string Notes { get; set; } = string.Empty;
}

public sealed class RobloxLogEndpointInfo
{
    public string? ServerIp { get; set; }
    public int? ServerPort { get; set; }
    public string? SourceLogFile { get; set; }
    public DateTimeOffset? DetectedAtUtc { get; set; }
}

public sealed class RobloxRuntimeStatus
{
    public bool IsRobloxRunning { get; set; }
    public int? ProcessId { get; set; }
    public string? ProcessName { get; set; }
    public DateTimeOffset? SessionStartedUtc { get; set; }
    public ConnectionState VpnState { get; set; }
    public string? CurrentVpnServerName { get; set; }
    public string? CurrentPublicIp { get; set; }
    public double? VpnEndpointLatencyMs { get; set; }
    /// <summary>
    /// Measured ONLY when a real Roblox endpoint IP was safely read from local Roblox logs or direct probe.
    /// Null when unavailable — never approximated using VPN endpoint ping.
    /// </summary>
    public double? RobloxMeasuredLatencyMs { get; set; }
    public RobloxLogEndpointInfo? DetectedRobloxEndpoint { get; set; }
    public double? PacketLossPercent { get; set; }
    public string StabilityLabel { get; set; } = "Unknown";
    public string? AlertMessage { get; set; }
}

public sealed class RobloxSessionRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public string? VpnServerName { get; set; }
    public string? PublicIp { get; set; }
    public double? AverageVpnLatencyMs { get; set; }
    public double? AveragePacketLossPercent { get; set; }
    public int AnomalyAlertCount { get; set; }
    public string Notes { get; set; } = string.Empty;
}

public sealed class RobloxExperienceCheckResult
{
    public string Input { get; set; } = string.Empty;
    public long? ParsedPlaceId { get; set; }
    public long? UniverseId { get; set; }
    public string? ExperienceName { get; set; }
    public DateTimeOffset CheckedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool RobloxPlatformReachable { get; set; }
    public double? PlatformLatencyMs { get; set; }
    public bool ExperienceEndpointReachable { get; set; }
    public int? HttpStatusCode { get; set; }
    public string Classification { get; set; } = "Unknown";
    public string DiagnosticDetails { get; set; } = string.Empty;
    public string Disclaimer { get; set; } =
        "This check performs safe, read-only DNS/HTTPS requests without touching the Roblox client. " +
        "Account, age, parental-control, or regional policy restrictions cannot be definitively distinguished without authenticated API responses. " +
        "A VPN changes network routing and public IP only and does not bypass Roblox account or platform policies.";
}

