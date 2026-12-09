using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

public sealed partial class OpenVpnProtocolAdapter : IVpnProtocolAdapter
{
    private readonly VpnProtocol _protocol;
    private readonly string _runtimeDir;
    private Process? _openVpnProcess;
    private string? _tempConfigPath;
    private string? _tempAuthPath;
    private string? _assignedTunnelIp;

    public VpnProtocol Protocol => _protocol;
    public string ProtocolDisplayName => _protocol == VpnProtocol.OpenVpnTcp ? "OpenVPN (TCP)" : "OpenVPN (UDP)";

    public OpenVpnProtocolAdapter(VpnProtocol protocol = VpnProtocol.OpenVpnUdp, string? runtimeDir = null)
    {
        _protocol = protocol;
        _runtimeDir = runtimeDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GamingVpnOptimizer",
            "runtime");
        Directory.CreateDirectory(_runtimeDir);
    }

    public bool IsEngineInstalled(AppSettings settings, out string? detectedPath, out string guidanceMessage)
    {
        detectedPath = FindExecutable(settings.CustomOpenVpnExePath, "openvpn.exe",
            @"C:\Program Files\OpenVPN\bin\openvpn.exe",
            @"C:\Program Files\OpenVPN Connect\openvpn.exe",
            @"C:\Program Files (x86)\OpenVPN\bin\openvpn.exe");

        if (detectedPath is not null)
        {
            guidanceMessage = $"OpenVPN detected at {detectedPath}.";
            return true;
        }

        guidanceMessage = "OpenVPN is not installed. Install OpenVPN Community Client from https://openvpn.net/community-downloads/ or configure openvpn.exe path in Settings -> Protocol.";
        return false;
    }

    public (bool IsValid, string? EndpointHost, int EndpointPort, string? ErrorMessage) ValidateAndParseConfig(string rawConfig)
    {
        var parsed = OpenVpnConfigParser.Parse(rawConfig);
        return (parsed.IsValid, parsed.EndpointHost, parsed.EndpointPort, parsed.ErrorMessage);
    }

    public async Task<(bool Success, string? TunnelIp, string? ErrorMessage)> ConnectAsync(
        VpnServer server,
        string decryptedConfig,
        string? decryptedAuth,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (!IsEngineInstalled(settings, out string? openVpnExe, out string guidance) || openVpnExe is null)
            return (false, null, guidance);

        if (!IsAdministrator())
            return (false, null, "Administrator privileges are required for OpenVPN to configure Windows routes and TUN/TAP adapters. Restart Gaming VPN Optimizer as Administrator.");

        var parsed = OpenVpnConfigParser.Parse(decryptedConfig);
        if (!parsed.IsValid)
            return (false, null, $"Invalid OpenVPN profile: {parsed.ErrorMessage}");

        await DisconnectAsync(ct);

        string idTag = Guid.NewGuid().ToString("N")[..8];
        _tempConfigPath = Path.Combine(_runtimeDir, $"gvo_{idTag}.ovpn");
        string configText = decryptedConfig;

        string extraArgs = "";
        if (parsed.RequiresAuthUserPass)
        {
            if (string.IsNullOrWhiteSpace(decryptedAuth))
            {
                return (false, null, "This OpenVPN profile requires username/password authentication. Edit the server and provide credentials.");
            }
            _tempAuthPath = Path.Combine(_runtimeDir, $"gvo_{idTag}.auth");
            await File.WriteAllTextAsync(_tempAuthPath, decryptedAuth, ct);
            // Strip bare auth-user-pass line and pass explicit path safely
            configText = AuthUserPassRegex().Replace(configText, $"auth-user-pass \"{_tempAuthPath.Replace("\\", "\\\\")}\"");
            extraArgs = "--auth-nocache";
        }

        await File.WriteAllTextAsync(_tempConfigPath, configText, ct);

        var tcs = new TaskCompletionSource<(bool Ok, string? Ip, string? Err)>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? detectedIp = null;
        string? lastError = null;

        var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = openVpnExe,
                Arguments = $"--config \"{_tempConfigPath}\" {extraArgs}".Trim(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };

        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            string line = e.Data;

            var ipMatch = AssignedIpRegex().Match(line);
            if (ipMatch.Success)
                detectedIp = ipMatch.Groups[1].Value;

            if (line.Contains("Initialization Sequence Completed", StringComparison.OrdinalIgnoreCase))
            {
                _assignedTunnelIp = detectedIp;
                tcs.TrySetResult((true, detectedIp, null));
            }
            else if (line.Contains("AUTH_FAILED", StringComparison.OrdinalIgnoreCase))
            {
                lastError = "OpenVPN authentication failed (AUTH_FAILED). Check username and password.";
                tcs.TrySetResult((false, null, lastError));
            }
            else if (line.Contains("Exiting due to fatal error", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("Cannot open TUN/TAP", StringComparison.OrdinalIgnoreCase))
            {
                lastError = line;
                tcs.TrySetResult((false, null, lastError));
            }
        };

        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                lastError = e.Data;
        };

        proc.Exited += (_, _) =>
        {
            tcs.TrySetResult((false, null, lastError ?? $"OpenVPN exited prematurely (code {proc.ExitCode})."));
        };

        _openVpnProcess = proc;
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
        using var reg = timeoutCts.Token.Register(() => tcs.TrySetResult((false, null, "OpenVPN connection timed out after 25 seconds.")));

        var result = await tcs.Task;

        // Immediately wipe temp auth file once handshake finishes
        if (_tempAuthPath is not null)
        {
            SecureDeleteFile(_tempAuthPath);
            _tempAuthPath = null;
        }

        if (!result.Ok)
        {
            await DisconnectAsync(ct);
            return (false, null, result.Err ?? "OpenVPN failed to establish tunnel.");
        }

        return (true, result.Ip, null);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_openVpnProcess is not null)
        {
            try
            {
                if (!_openVpnProcess.HasExited)
                {
                    _openVpnProcess.Kill(entireProcessTree: true);
                    _openVpnProcess.WaitForExit(3000);
                }
            }
            catch { }
            finally
            {
                _openVpnProcess.Dispose();
                _openVpnProcess = null;
            }
        }

        if (_tempConfigPath is not null) { SecureDeleteFile(_tempConfigPath); _tempConfigPath = null; }
        if (_tempAuthPath is not null) { SecureDeleteFile(_tempAuthPath); _tempAuthPath = null; }
        _assignedTunnelIp = null;
        return Task.CompletedTask;
    }

    public Task<(bool IsAlive, long BytesReceived, long BytesSent, string? TunnelIp)> QueryStatusAsync(CancellationToken ct = default)
    {
        bool alive = _openVpnProcess is not null && !_openVpnProcess.HasExited;
        if (!alive)
            return Task.FromResult((false, 0L, 0L, (string?)null));

        long rx = 0, tx = 0;
        var vpnNi = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(ni =>
                ni.OperationalStatus == OperationalStatus.Up &&
                (ni.Description.Contains("TAP-Windows", StringComparison.OrdinalIgnoreCase) ||
                 ni.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
                 ni.Description.Contains("OpenVPN", StringComparison.OrdinalIgnoreCase)));

        if (vpnNi is not null)
        {
            var stats = vpnNi.GetIPv4Statistics();
            rx = stats.BytesReceived;
            tx = stats.BytesSent;
        }

        return Task.FromResult((true, rx, tx, _assignedTunnelIp));
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string? FindExecutable(string? customPath, string fileName, params string[] standardPaths)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            return customPath;
        foreach (string p in standardPaths)
            if (File.Exists(p)) return p;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string c = Path.Combine(dir.Trim(), fileName);
                    if (File.Exists(c)) return c;
                }
                catch { }
            }
        }
        return null;
    }

    private static void SecureDeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            long len = new FileInfo(path).Length;
            if (len > 0 && len < 5_000_000)
                File.WriteAllBytes(path, new byte[len]);
            File.Delete(path);
        }
        catch { }
    }

    [GeneratedRegex(@"(?im)^\s*auth-user-pass.*$")]
    private static partial Regex AuthUserPassRegex();

    [GeneratedRegex(@"(?:ifconfig|IP/Netmask|Notified TAP-Windows|PUSH_REPLY).*?(\d{1,3}(?:\.\d{1,3}){3})", RegexOptions.IgnoreCase)]
    private static partial Regex AssignedIpRegex();
}

