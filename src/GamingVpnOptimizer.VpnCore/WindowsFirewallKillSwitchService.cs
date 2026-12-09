using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using GamingVpnOptimizer.Core.Interfaces;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Implements a clean, reversible Windows Firewall Kill Switch using scoped rules only.
/// Never disables Windows Firewall or Windows Defender.
/// Always deletes only its own prefixed rules on disable or exit.
/// </summary>
public sealed class WindowsFirewallKillSwitchService : IKillSwitchService
{
    private const string RuleAllowVpnEndpoint = "GamingVpnOptimizer_KS_AllowVpnEndpoint";
    private const string RuleAllowLan = "GamingVpnOptimizer_KS_AllowLan";
    private const string RuleBlockNonVpnOut = "GamingVpnOptimizer_KS_BlockOutbound";

    public bool IsActive { get; private set; }

    public async Task<(bool Success, string Message)> EnableAsync(string allowedEndpointIp, int allowedPort, CancellationToken ct = default)
    {
        if (!IsAdministrator())
            return (false, "Kill Switch requires Administrator privileges to manage Windows Firewall rules.");

        if (string.IsNullOrWhiteSpace(allowedEndpointIp))
            return (false, "Cannot enable Kill Switch without a valid VPN endpoint IP.");

        // Resolve hostname if needed
        string ipToAllow = allowedEndpointIp;
        if (!IPAddress.TryParse(allowedEndpointIp, out _))
        {
            try
            {
                var ips = await Dns.GetHostAddressesAsync(allowedEndpointIp, ct);
                ipToAllow = ips.FirstOrDefault()?.ToString() ?? allowedEndpointIp;
            }
            catch (Exception ex)
            {
                return (false, $"Failed to resolve VPN endpoint for Kill Switch rule: {ex.Message}");
            }
        }

        // Remove any prior stale rules first
        await DisableAsync(ct);

        // Allow outbound to VPN server endpoint + local RFC1918 LAN + block other direct outbound on physical profiles
        var r1 = await RunNetshAsync($"advfirewall firewall add rule name=\"{RuleAllowVpnEndpoint}\" dir=out action=allow remoteip={ipToAllow} enable=yes", ct);
        var r2 = await RunNetshAsync($"advfirewall firewall add rule name=\"{RuleAllowLan}\" dir=out action=allow remoteip=127.0.0.0/8,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16 enable=yes", ct);
        var r3 = await RunNetshAsync($"advfirewall firewall add rule name=\"{RuleBlockNonVpnOut}\" dir=out action=block interfacetype=lan,wireless enable=yes", ct);

        if (r1 != 0 || r2 != 0 || r3 != 0)
        {
            await DisableAsync(ct);
            return (false, "Failed to apply Windows Firewall Kill Switch rules. Rolled back cleanly.");
        }

        IsActive = true;
        return (true, $"Kill Switch enabled: non-VPN outbound traffic restricted except VPN endpoint {ipToAllow} and local LAN.");
    }

    public async Task<(bool Success, string Message)> DisableAsync(CancellationToken ct = default)
    {
        if (!IsAdministrator())
        {
            IsActive = false;
            return (false, "Administrator privileges required to remove Windows Firewall Kill Switch rules.");
        }

        await RunNetshAsync($"advfirewall firewall delete rule name=\"{RuleBlockNonVpnOut}\"", ct);
        await RunNetshAsync($"advfirewall firewall delete rule name=\"{RuleAllowVpnEndpoint}\"", ct);
        await RunNetshAsync($"advfirewall firewall delete rule name=\"{RuleAllowLan}\"", ct);
        IsActive = false;
        return (true, "Kill Switch disabled and scoped firewall rules removed.");
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static async Task<int> RunNetshAsync(string args, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        proc.Start();
        await proc.WaitForExitAsync(ct);
        return proc.ExitCode;
    }
}

