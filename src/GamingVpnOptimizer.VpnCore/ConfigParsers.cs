using System.Text;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

public static partial class WireGuardConfigParser
{
    public sealed record ParsedWireGuardConfig(
        bool IsValid,
        string? EndpointHost,
        int EndpointPort,
        string? InterfaceAddress,
        string? Dns,
        string? AllowedIps,
        string? ErrorMessage);

    public static ParsedWireGuardConfig Parse(string rawConfig)
    {
        if (string.IsNullOrWhiteSpace(rawConfig))
            return new(false, null, 0, null, null, null, "WireGuard configuration is empty.");

        bool hasInterface = false;
        bool hasPeer = false;
        bool hasPrivateKey = false;
        bool hasPublicKey = false;
        string? endpointRaw = null;
        string? address = null;
        string? dns = null;
        string? allowedIps = null;

        string currentSection = string.Empty;
        foreach (string rawLine in rawConfig.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line.Trim('[', ']').Trim().ToLowerInvariant();
                if (currentSection == "interface") hasInterface = true;
                if (currentSection == "peer") hasPeer = true;
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string key = line[..eq].Trim().ToLowerInvariant();
            string val = line[(eq + 1)..].Trim();

            if (currentSection == "interface")
            {
                if (key == "privatekey" && !string.IsNullOrWhiteSpace(val)) hasPrivateKey = true;
                else if (key == "address") address = val;
                else if (key == "dns") dns = val;
            }
            else if (currentSection == "peer")
            {
                if (key == "publickey" && !string.IsNullOrWhiteSpace(val)) hasPublicKey = true;
                else if (key == "endpoint") endpointRaw = val;
                else if (key == "allowedips") allowedIps = val;
            }
        }

        if (!hasInterface || !hasPeer)
            return new(false, null, 0, address, dns, allowedIps, "Missing [Interface] or [Peer] section.");

        if (!hasPrivateKey)
            return new(false, null, 0, address, dns, allowedIps, "Missing PrivateKey in [Interface].");

        if (!hasPublicKey)
            return new(false, null, 0, address, dns, allowedIps, "Missing PublicKey in [Peer].");

        if (string.IsNullOrWhiteSpace(endpointRaw))
            return new(false, null, 0, address, dns, allowedIps, "Missing Endpoint in [Peer].");

        if (!TryParseHostPort(endpointRaw, out string? host, out int port))
            return new(false, null, 0, address, dns, allowedIps, $"Invalid Endpoint format: '{endpointRaw}'. Expected host:port.");

        return new(true, host, port, address, dns, allowedIps, null);
    }

    public static bool TryParseHostPort(string endpoint, out string? host, out int port)
    {
        host = null;
        port = 0;
        endpoint = endpoint.Trim();

        // IPv6 [addr]:port
        if (endpoint.StartsWith('['))
        {
            int close = endpoint.IndexOf(']');
            if (close < 2 || close + 2 >= endpoint.Length || endpoint[close + 1] != ':')
                return false;
            host = endpoint[1..close];
            return int.TryParse(endpoint[(close + 2)..], out port) && port is >= 1 and <= 65535;
        }

        int lastColon = endpoint.LastIndexOf(':');
        if (lastColon <= 0 || lastColon == endpoint.Length - 1)
            return false;

        host = endpoint[..lastColon].Trim();
        return !string.IsNullOrWhiteSpace(host) &&
               int.TryParse(endpoint[(lastColon + 1)..], out port) &&
               port is >= 1 and <= 65535;
    }

    /// <summary>
    /// Applies user DNS override and genuine WireGuard AllowedIPs subnet split routing if enabled.
    /// </summary>
    public static string ApplyRuntimeOverrides(string rawConfig, AppSettings settings)
    {
        string? overrideDns = null;
        if (!string.IsNullOrWhiteSpace(settings.CustomDnsPrimary))
        {
            overrideDns = string.IsNullOrWhiteSpace(settings.CustomDnsSecondary)
                ? settings.CustomDnsPrimary.Trim()
                : $"{settings.CustomDnsPrimary.Trim()}, {settings.CustomDnsSecondary.Trim()}";
        }

        string? overrideAllowedIps = null;
        if (settings.SplitTunneling.EnableWireGuardSubnetSplit &&
            !string.IsNullOrWhiteSpace(settings.SplitTunneling.IncludedCidrs))
        {
            overrideAllowedIps = settings.SplitTunneling.IncludedCidrs.Trim();
        }

        if (overrideDns is null && overrideAllowedIps is null)
            return rawConfig;

        var sb = new StringBuilder();
        string section = string.Empty;
        bool dnsWritten = false;
        bool allowedWritten = false;

        foreach (string rawLine in rawConfig.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                if (section == "interface" && overrideDns is not null && !dnsWritten)
                {
                    sb.AppendLine($"DNS = {overrideDns}");
                    dnsWritten = true;
                }
                else if (section == "peer" && overrideAllowedIps is not null && !allowedWritten)
                {
                    sb.AppendLine($"AllowedIPs = {overrideAllowedIps}");
                    allowedWritten = true;
                }

                section = trimmed.Trim('[', ']').Trim().ToLowerInvariant();
                sb.AppendLine(rawLine);
                continue;
            }

            if (section == "interface" && overrideDns is not null &&
                trimmed.StartsWith("DNS", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
            {
                sb.AppendLine($"DNS = {overrideDns}");
                dnsWritten = true;
                continue;
            }

            if (section == "peer" && overrideAllowedIps is not null &&
                trimmed.StartsWith("AllowedIPs", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
            {
                sb.AppendLine($"AllowedIPs = {overrideAllowedIps}");
                allowedWritten = true;
                continue;
            }

            sb.AppendLine(rawLine);
        }

        if (section == "peer" && overrideAllowedIps is not null && !allowedWritten)
            sb.AppendLine($"AllowedIPs = {overrideAllowedIps}");

        return sb.ToString();
    }
}

public static partial class OpenVpnConfigParser
{
    public sealed record ParsedOpenVpnConfig(
        bool IsValid,
        string? EndpointHost,
        int EndpointPort,
        VpnProtocol Protocol,
        bool RequiresAuthUserPass,
        string? ErrorMessage);

    public static ParsedOpenVpnConfig Parse(string rawConfig)
    {
        if (string.IsNullOrWhiteSpace(rawConfig))
            return new(false, null, 0, VpnProtocol.OpenVpnUdp, false, "OpenVPN configuration is empty.");

        string? host = null;
        int port = 1194;
        var proto = VpnProtocol.OpenVpnUdp;
        bool requiresAuth = false;
        bool hasClientOrDev = false;

        foreach (string rawLine in rawConfig.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            if (line.StartsWith('<'))
                break; // Inline cert/key blocks start here

            var tokens = WhitespaceRegex().Split(line);
            if (tokens.Length == 0)
                continue;

            string directive = tokens[0].ToLowerInvariant();
            switch (directive)
            {
                case "client":
                case "dev":
                    hasClientOrDev = true;
                    break;
                case "proto" when tokens.Length >= 2:
                    if (tokens[1].StartsWith("tcp", StringComparison.OrdinalIgnoreCase))
                        proto = VpnProtocol.OpenVpnTcp;
                    else if (tokens[1].StartsWith("udp", StringComparison.OrdinalIgnoreCase))
                        proto = VpnProtocol.OpenVpnUdp;
                    break;
                case "port" when tokens.Length >= 2 && int.TryParse(tokens[1], out int p) && p is >= 1 and <= 65535:
                    port = p;
                    break;
                case "remote" when tokens.Length >= 2 && host is null:
                    host = tokens[1];
                    if (tokens.Length >= 3 && int.TryParse(tokens[2], out int rp) && rp is >= 1 and <= 65535)
                        port = rp;
                    if (tokens.Length >= 4 && tokens[3].StartsWith("tcp", StringComparison.OrdinalIgnoreCase))
                        proto = VpnProtocol.OpenVpnTcp;
                    break;
                case "auth-user-pass":
                    requiresAuth = true;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(host))
            return new(false, null, 0, proto, requiresAuth, "Missing 'remote <host> [port]' directive in OpenVPN profile.");

        if (!hasClientOrDev)
            return new(false, host, port, proto, requiresAuth, "Invalid OpenVPN profile: missing 'client' or 'dev' directive.");

        return new(true, host, port, proto, requiresAuth, null);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}

