namespace GamingVpnOptimizer.Core.Models;

public sealed class VpnServer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    public string Name { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public VpnProtocol Protocol { get; set; } = VpnProtocol.WireGuard;
    public string EndpointAddress { get; set; } = string.Empty;
    public int EndpointPort { get; set; } = 51820;
    public string ProviderName { get; set; } = "User Import";
    public string? ProviderServerId { get; set; }
    /// <summary>
    /// Reference key in ISecretStore holding the encrypted configuration content (WireGuard .conf or OpenVPN .ovpn).
    /// Raw private keys or credentials are never stored in plain text.
    /// </summary>
    public string? ConfigSecretKey { get; set; }
    /// <summary>
    /// Optional reference key in ISecretStore holding OpenVPN username/password if required.
    /// </summary>
    public string? AuthSecretKey { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsPriorityAsiaRegion => PriorityAsiaCountryCodes.Contains(CountryCode.ToUpperInvariant());
    public double? ServerLoadPercent { get; set; }
    public string ConnectionStatusText { get; set; } = "Idle";
    public ServerMetrics? LastMetrics { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public static readonly IReadOnlySet<string> PriorityAsiaCountryCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "VN", "SG", "TH", "MY", "HK", "TW", "JP", "KR", "PH"
    };

    public static readonly IReadOnlyDictionary<string, string> KnownCountries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["VN"] = "Vietnam",
        ["SG"] = "Singapore",
        ["TH"] = "Thailand",
        ["MY"] = "Malaysia",
        ["HK"] = "Hong Kong",
        ["TW"] = "Taiwan",
        ["JP"] = "Japan",
        ["KR"] = "South Korea",
        ["PH"] = "Philippines",
        ["ID"] = "Indonesia",
        ["AU"] = "Australia",
        ["US"] = "United States",
        ["GB"] = "United Kingdom",
        ["DE"] = "Germany",
        ["NL"] = "Netherlands",
        ["CA"] = "Canada"
    };
}

public sealed class ServerMetrics
{
    /// <summary>Latency specifically measured to the VPN server endpoint (NOT Roblox game server latency).</summary>
    public double? AveragePingMs { get; set; }
    public double? MedianPingMs { get; set; }
    public double? MinPingMs { get; set; }
    public double? MaxPingMs { get; set; }
    public double? JitterMs { get; set; }
    public double PacketLossPercent { get; set; } = 100.0;
    public double? DownloadMbps { get; set; }
    public double? UploadMbps { get; set; }
    public double? ServerLoadPercent { get; set; }
    public double ReliabilityScore { get; set; } // 0..100
    public double CompositeScore { get; set; }   // 0..100
    public ProbeMethod ProbeMethod { get; set; } = ProbeMethod.None;
    public bool IsReachable { get; set; }
    public ServerHealthStatus HealthStatus { get; set; } = ServerHealthStatus.Unknown;
    public DateTimeOffset MeasuredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? DiagnosticNote { get; set; }
}

public sealed class ProviderConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    public string ProviderType { get; set; } = "CustomJsonApi";
    public string ApiBaseUrl { get; set; } = string.Empty;
    public string? ApiTokenSecretKey { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset? LastSyncedUtc { get; set; }
    public string? LastSyncMessage { get; set; }
}

