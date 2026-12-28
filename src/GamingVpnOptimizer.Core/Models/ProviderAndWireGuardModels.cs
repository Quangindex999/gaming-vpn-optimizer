namespace GamingVpnOptimizer.Core.Models;

public enum ProviderIntegrationMode
{
    AssistedImport = 0,
    OfficialApi = 1,
    ManualImport = 2
}

public enum ConfigImportOutcome
{
    Imported = 0,
    Replaced = 1,
    SkippedDuplicate = 2,
    Invalid = 3,
    MissingFile = 4,
    Cancelled = 5
}

/// <summary>
/// Safe, secret-free preview of a discovered .conf or .ovpn configuration file.
/// NEVER stores or exposes PrivateKey, PreSharedKey, or passwords.
/// Keeps configured server identity strictly separate from inferred geography.
/// </summary>
public sealed class ParsedConfigCandidate
{
    public string SourceFilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public VpnProtocol DetectedProtocol { get; set; } = VpnProtocol.WireGuard;
    public bool IsValid { get; set; }
    public string? ValidationError { get; set; }

    public string DetectedProviderId { get; set; } = "manual-import";
    public string DetectedProviderName { get; set; } = "User Import";
    public string AccountTierHint { get; set; } = "Account-Authorized";
    public string ConfiguredServerName { get; set; } = string.Empty;

    // Inferred geographic hints (strictly empty/unknown unless explicitly present in filename/comments — never fabricated)
    public string InferredCountryCode { get; set; } = string.Empty;
    public string InferredCountry { get; set; } = string.Empty;
    public string InferredCity { get; set; } = string.Empty;

    public string EndpointAddress { get; set; } = string.Empty;
    public int EndpointPort { get; set; }
    public string DnsServers { get; set; } = "Default";
    public string InterfaceAddress { get; set; } = string.Empty;
    public bool RequiresAuthUserPass { get; set; }
    public bool ContainsPrivateKey { get; set; }

    /// <summary>SHA-256 fingerprint of non-secret endpoint/protocol/identity for duplicate detection.</summary>
    public string ContentFingerprint { get; set; } = string.Empty;
    public bool IsDuplicate { get; set; }
    public string? DuplicateServerId { get; set; }
    public string? DuplicateServerName { get; set; }
    public string MetadataNote { get; set; } = string.Empty;

    public string PreviewSummary => IsValid
        ? $"{ConfiguredServerName} · {DetectedProviderName} · {DetectedProtocol} · {EndpointAddress}:{EndpointPort} · DNS: {DnsServers}{(IsDuplicate ? $" [DUPLICATE of {DuplicateServerName}]" : "")}"
        : $"{FileName}: Invalid ({ValidationError})";
}

public sealed class ConfigImportResult
{
    public ConfigImportOutcome Outcome { get; set; }
    public VpnServer? Server { get; set; }
    public ParsedConfigCandidate? Candidate { get; set; }
    public bool EndpointReachable { get; set; }
    public double? InitialMedianPingMs { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class ConfigValidationStatus
{
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public bool IsValid { get; set; }
    public bool RequiresReplacement { get; set; }
    public string Details { get; set; } = string.Empty;
}

public sealed class ProviderDashboardSummary
{
    public string ProviderId { get; set; } = "proton-vpn";
    public string ProviderName { get; set; } = "Proton VPN";
    public ProviderIntegrationMode IntegrationMode { get; set; } = ProviderIntegrationMode.AssistedImport;
    public string OfficialPortalUrl { get; set; } = "https://account.protonvpn.com/downloads";
    public string ConnectionStatus { get; set; } = "Disconnected";
    public int ImportedServerCount { get; set; }
    public int EnabledServerCount { get; set; }
    public string AvailableProtocols { get; set; } = "WireGuard, OpenVPN";
    public DateTimeOffset? LastImportUtc { get; set; }
    public string LastImportDisplay => LastImportUtc.HasValue
        ? LastImportUtc.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
        : "Never";
    public string ConfigurationHealth { get; set; } = "No configurations imported yet";
}

public enum WireGuardRuntimeState
{
    NotInstalled = 0,
    Ready = 1,
    NeedsUpdate = 2,
    Error = 3
}

/// <summary>
/// WireGuard runtime detection, signature verification, update check, and repair diagnostics.
/// </summary>
public sealed class WireGuardEngineStatus
{
    public const string OfficialInstallPageUrl = "https://www.wireguard.com/install/";
    public const string OfficialWindowsInstallerUrl = "https://download.wireguard.com/windows-client/wireguard-installer.exe";

    public WireGuardRuntimeState RuntimeState { get; set; } = WireGuardRuntimeState.NotInstalled;
    public bool IsInstalled { get; set; }
    public string? ExecutablePath { get; set; }
    public string? WgCliPath { get; set; }
    public string InstalledVersion { get; set; } = "Not Installed";
    public string? LatestOfficialVersion { get; set; }
    public bool IsUpdateAvailable { get; set; }
    public string TunnelDriverStatus { get; set; } = "Unknown";
    public string StatusMessage { get; set; } = string.Empty;
    public IReadOnlyList<string> TroubleshootingNotes { get; set; } = Array.Empty<string>();
}

public sealed class WireGuardInstallerVerificationResult
{
    public bool Success { get; set; }
    public string? LocalInstallerPath { get; set; }
    public bool SignatureValid { get; set; }
    public string? SignerSubject { get; set; }
    public string? Sha256Hash { get; set; }
    public string Message { get; set; } = string.Empty;
}

