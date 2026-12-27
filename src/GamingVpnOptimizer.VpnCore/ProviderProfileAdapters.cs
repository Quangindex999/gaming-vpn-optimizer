using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Dedicated Proton VPN Assisted Import adapter supporting BOTH Free and Paid (Plus / Unlimited / Secure Core) accounts.
/// Default onboarding guides new users toward the Free Plan, while never restricting paid accounts.
/// Only uses configurations downloaded from the user's own authorized Proton VPN account via
/// https://account.protonvpn.com/downloads — never asks for passwords or uses unsupported endpoints.
/// </summary>
public sealed partial class ProtonVpnProviderAdapter : IProviderProfileAdapter
{
    public const string OfficialPortal = "https://account.protonvpn.com/downloads";

    public string ProviderId => "proton-vpn";
    public string DisplayName => "Proton VPN";
    public ProviderIntegrationMode IntegrationMode => ProviderIntegrationMode.AssistedImport;
    public string? OfficialPortalUrl => OfficialPortal;
    public IReadOnlyList<VpnProtocol> SupportedProtocols { get; } = new[]
    {
        VpnProtocol.WireGuard,
        VpnProtocol.OpenVpnUdp,
        VpnProtocol.OpenVpnTcp
    };

    public bool MatchesFile(string fileName, string rawConfig)
    {
        string fn = fileName ?? string.Empty;
        string cfg = rawConfig ?? string.Empty;

        if (fn.Contains("proton", StringComparison.OrdinalIgnoreCase))
            return true;

        if (cfg.Contains("protonvpn", StringComparison.OrdinalIgnoreCase) ||
            (cfg.Contains("# Key for", StringComparison.OrdinalIgnoreCase) && cfg.Contains("# Bouncing", StringComparison.OrdinalIgnoreCase)) ||
            (cfg.Contains("10.2.0.2/32", StringComparison.OrdinalIgnoreCase) && cfg.Contains("DNS = 10.2.0.1", StringComparison.OrdinalIgnoreCase)))
            return true;

        // Supports Free (wg-SG-FREE-24.conf), Paid (wg-SG-12.conf, wg-JP-45.conf), and Secure Core Paid (wg-CH-SG-1.conf)
        if (ProtonWgFilenameRegex().IsMatch(fn) || ProtonSecureCoreFilenameRegex().IsMatch(fn))
            return true;

        return false;
    }

    public void EnrichCandidateMetadata(ParsedConfigCandidate candidate, string fileName, string rawConfig)
    {
        candidate.DetectedProviderId = ProviderId;
        candidate.DetectedProviderName = DisplayName;

        string stem = Path.GetFileNameWithoutExtension(fileName ?? string.Empty);

        string cleaned = stem
            .Replace(".protonvpn.udp", "", StringComparison.OrdinalIgnoreCase)
            .Replace(".protonvpn.tcp", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Proton-", "", StringComparison.OrdinalIgnoreCase);

        if (cleaned.StartsWith("wg-", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[3..];

        // Deduplicate repeated leading country prefix (e.g. "SG-SG-FREE-6" -> "SG-FREE-6")
        var dupPrefix = DuplicateCountryPrefixRegex().Match(cleaned);
        if (dupPrefix.Success)
            cleaned = cleaned[3..];

        // Also check Proton WireGuard comment "# Key for SG-FREE#24" or "# Key for SG#12"
        var commentMatch = ProtonCommentServerRegex().Match(rawConfig ?? string.Empty);
        string serverIdentity = !string.IsNullOrWhiteSpace(cleaned)
            ? $"Proton {cleaned}"
            : (commentMatch.Success ? $"Proton {commentMatch.Groups[1].Value.Trim()}" : $"Proton {candidate.EndpointAddress}");

        candidate.ConfiguredServerName = serverIdentity;

        // Classify informational tier hint (NEVER restricts Free or Paid configs!)
        bool isFree = cleaned.Contains("FREE", StringComparison.OrdinalIgnoreCase) ||
                      (rawConfig?.Contains("-FREE#", StringComparison.OrdinalIgnoreCase) == true);
        var scMatch = SecureCoreExitCountryRegex().Match(cleaned.ToUpperInvariant());

        if (isFree)
        {
            candidate.AccountTierHint = "Free Plan";
        }
        else if (scMatch.Success)
        {
            candidate.AccountTierHint = "Paid (Secure Core)";
        }
        else
        {
            candidate.AccountTierHint = "Paid / Account-Authorized";
        }

        // Infer exit country code ONLY when explicitly present in standard Proton naming (never fabricate)
        string? inferredCc = null;
        if (scMatch.Success)
        {
            // Secure Core format e.g. CH-SG-1 -> exit country is SG (group 2)
            inferredCc = scMatch.Groups[2].Value.ToUpperInvariant();
        }
        else
        {
            var ccMatch = CountryCodeTokenRegex().Match(cleaned.ToUpperInvariant());
            if (ccMatch.Success)
                inferredCc = ccMatch.Groups[1].Value.ToUpperInvariant();
        }

        if (!string.IsNullOrWhiteSpace(inferredCc) && VpnServer.KnownCountries.TryGetValue(inferredCc, out string? countryName))
        {
            candidate.InferredCountryCode = inferredCc;
            candidate.InferredCountry = countryName;
        }

        // Never fabricate City or ServerLoad — leave empty unless explicitly provided
        candidate.InferredCity = string.Empty;
        candidate.MetadataNote = string.IsNullOrEmpty(candidate.InferredCountry)
            ? $"Proton VPN ({candidate.AccountTierHint}) · Authorized account configuration. Geography not inferred from filename."
            : $"Proton VPN ({candidate.AccountTierHint}) · Country '{candidate.InferredCountry}' inferred from filename (kept separate from server identity).";
    }

    [GeneratedRegex(@"^wg-[A-Z]{2}-(FREE-)?\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ProtonWgFilenameRegex();

    [GeneratedRegex(@"^wg-[A-Z]{2}-[A-Z]{2}-\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ProtonSecureCoreFilenameRegex();

    [GeneratedRegex(@"^([A-Z]{2})-\1-", RegexOptions.IgnoreCase)]
    private static partial Regex DuplicateCountryPrefixRegex();

    [GeneratedRegex(@"^([A-Z]{2})-([A-Z]{2})(?:[-_#]\d+|$)")]
    private static partial Regex SecureCoreExitCountryRegex();

    [GeneratedRegex(@"^([A-Z]{2})(?:[-_#]|$)")]
    private static partial Regex CountryCodeTokenRegex();

    [GeneratedRegex(@"#\s*(?:Key for|Server)\s*[:=]?\s*([A-Z0-9#\-_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ProtonCommentServerRegex();
}

/// <summary>
/// Generic WireGuard / OpenVPN configuration provider adapter kept strictly separate from Proton VPN.
/// Enables future providers to plug into IProviderProfileAdapter without touching VPN Core.
/// </summary>
public sealed partial class GenericManualProviderAdapter : IProviderProfileAdapter
{
    public string ProviderId => "manual-import";
    public string DisplayName => "User Import";
    public ProviderIntegrationMode IntegrationMode => ProviderIntegrationMode.ManualImport;
    public string? OfficialPortalUrl => null;
    public IReadOnlyList<VpnProtocol> SupportedProtocols { get; } = new[]
    {
        VpnProtocol.WireGuard,
        VpnProtocol.OpenVpnUdp,
        VpnProtocol.OpenVpnTcp
    };

    public bool MatchesFile(string fileName, string rawConfig) => true;

    public void EnrichCandidateMetadata(ParsedConfigCandidate candidate, string fileName, string rawConfig)
    {
        candidate.DetectedProviderId = ProviderId;
        candidate.DetectedProviderName = DisplayName;
        candidate.AccountTierHint = "User Configuration";

        string stem = Path.GetFileNameWithoutExtension(fileName ?? string.Empty);
        candidate.ConfiguredServerName = string.IsNullOrWhiteSpace(stem)
            ? $"{candidate.DetectedProtocol} {candidate.EndpointAddress}"
            : stem;

        var ccMatch = LeadingIsoCodeRegex().Match(stem.ToUpperInvariant());
        if (ccMatch.Success && VpnServer.KnownCountries.TryGetValue(ccMatch.Groups[1].Value, out string? country))
        {
            candidate.InferredCountryCode = ccMatch.Groups[1].Value;
            candidate.InferredCountry = country;
        }

        candidate.InferredCity = string.Empty;
        candidate.MetadataNote = "Standard WireGuard / OpenVPN user import.";
    }

    [GeneratedRegex(@"^([A-Z]{2})[-_\s]")]
    private static partial Regex LeadingIsoCodeRegex();
}
