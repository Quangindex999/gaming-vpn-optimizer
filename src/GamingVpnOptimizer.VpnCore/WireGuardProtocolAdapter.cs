using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Principal;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

public sealed class WireGuardProtocolAdapter : IVpnProtocolAdapter
{
    private readonly string _runtimeDir;
    private string? _activeTunnelName;
    private string? _activeTempConfigPath;
    private string? _wireGuardExePath;
    private string? _wgExePath;

    public VpnProtocol Protocol => VpnProtocol.WireGuard;
    public string ProtocolDisplayName => "WireGuard";

    public WireGuardProtocolAdapter(string? runtimeDir = null)
    {
        _runtimeDir = runtimeDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GamingVpnOptimizer",
            "runtime");
        Directory.CreateDirectory(_runtimeDir);
    }

    public bool IsEngineInstalled(AppSettings settings, out string? detectedPath, out string guidanceMessage)
    {
        detectedPath = FindExecutable(settings.CustomWireGuardExePath, "wireguard.exe",
            @"C:\Program Files\WireGuard\wireguard.exe",
            @"C:\Program Files (x86)\WireGuard\wireguard.exe");

        _wireGuardExePath = detectedPath;
        _wgExePath = detectedPath is not null
            ? Path.Combine(Path.GetDirectoryName(detectedPath)!, "wg.exe")
            : FindExecutable(null, "wg.exe", @"C:\Program Files\WireGuard\wg.exe");

        if (detectedPath is not null)
        {
            guidanceMessage = $"WireGuard detected at {detectedPath}.";
            return true;
        }

        guidanceMessage = "WireGuard for Windows is not installed. Install the official WireGuard client from https://www.wireguard.com/install/ or configure its executable path in Settings -> Protocol.";
        return false;
    }

    public (bool IsValid, string? EndpointHost, int EndpointPort, string? ErrorMessage) ValidateAndParseConfig(string rawConfig)
    {
        var parsed = WireGuardConfigParser.Parse(rawConfig);
        return (parsed.IsValid, parsed.EndpointHost, parsed.EndpointPort, parsed.ErrorMessage);
    }

    public async Task<(bool Success, string? TunnelIp, string? ErrorMessage)> ConnectAsync(
        VpnServer server,
        string decryptedConfig,
        string? decryptedAuth,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (!IsEngineInstalled(settings, out string? wgGuiExe, out string guidance) || wgGuiExe is null)
            return (false, null, guidance);

        if (!IsAdministrator())
            return (false, null, "Administrator privileges are required to start a WireGuard tunnel service on Windows. Restart Gaming VPN Optimizer as Administrator to connect via WireGuard.");

        var parsed = WireGuardConfigParser.Parse(decryptedConfig);
        if (!parsed.IsValid)
            return (false, null, $"Invalid WireGuard configuration: {parsed.ErrorMessage}");

        await DisconnectAsync(ct);

        string safeName = "gvo_" + new string(server.Id.Where(char.IsLetterOrDigit).Take(12).ToArray()).ToLowerInvariant();
        if (safeName.Length < 5) safeName = "gvo_tunnel";

        string tempConf = Path.Combine(_runtimeDir, safeName + ".conf");
        string finalConf = WireGuardConfigParser.ApplyRuntimeOverrides(decryptedConfig, settings);
        await File.WriteAllTextAsync(tempConf, finalConf, ct);

        _activeTunnelName = safeName;
        _activeTempConfigPath = tempConf;

        var (exitCode, stdOut, stdErr) = await RunProcessAsync(wgGuiExe, $"/installtunnelservice \"{tempConf}\"", 20000, ct);
        if (exitCode != 0)
        {
            SecureDeleteFile(tempConf);
            _activeTunnelName = null;
            _activeTempConfigPath = null;
            return (false, null, $"WireGuard tunnel service failed (exit {exitCode}): {(string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr)}");
        }

        // Wait up to 8 seconds for WireGuard interface to come up
        string? tunnelIp = null;
        for (int i = 0; i < 16; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(500, ct);
            var iface = FindWireGuardInterface(safeName);
            if (iface is not null && iface.OperationalStatus == OperationalStatus.Up)
            {
                tunnelIp = iface.GetIPProperties().UnicastAddresses
                    .Select(u => u.Address.ToString())
                    .FirstOrDefault();
                break;
            }
        }

        if (tunnelIp is null)
        {
            // Keep config cleaned up if interface didn't come up
            await DisconnectAsync(ct);
            return (false, null, "WireGuard tunnel service started, but the virtual network interface did not come UP within 8 seconds. Check endpoint reachability and peer keys.");
        }

        return (true, tunnelIp, null);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_activeTunnelName) && !string.IsNullOrWhiteSpace(_wireGuardExePath) && File.Exists(_wireGuardExePath))
        {
            try
            {
                await RunProcessAsync(_wireGuardExePath, $"/uninstalltunnelservice {_activeTunnelName}", 15000, ct);
            }
            catch
            {
                // Best effort cleanup
            }
        }

        if (!string.IsNullOrWhiteSpace(_activeTempConfigPath))
        {
            SecureDeleteFile(_activeTempConfigPath);
        }

        _activeTunnelName = null;
        _activeTempConfigPath = null;
    }

    public async Task<(bool IsAlive, long BytesReceived, long BytesSent, string? TunnelIp)> QueryStatusAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_activeTunnelName))
            return (false, 0, 0, null);

        var iface = FindWireGuardInterface(_activeTunnelName);
        if (iface is null || iface.OperationalStatus != OperationalStatus.Up)
            return (false, 0, 0, null);

        string? tunnelIp = iface.GetIPProperties().UnicastAddresses.Select(u => u.Address.ToString()).FirstOrDefault();
        long rx = 0, tx = 0;

        if (!string.IsNullOrWhiteSpace(_wgExePath) && File.Exists(_wgExePath))
        {
            var (code, output, _) = await RunProcessAsync(_wgExePath, $"show {_activeTunnelName} transfer", 3000, ct);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                var parts = output.Split(new[] { '\t', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && long.TryParse(parts[1], out long r) && long.TryParse(parts[2], out long t))
                {
                    rx = r;
                    tx = t;
                }
            }
        }
        else
        {
            var stats = iface.GetIPv4Statistics();
            rx = stats.BytesReceived;
            tx = stats.BytesSent;
        }

        return (true, rx, tx, tunnelIp);
    }

    private static NetworkInterface? FindWireGuardInterface(string tunnelName)
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(ni =>
                ni.Name.Equals(tunnelName, StringComparison.OrdinalIgnoreCase) ||
                ni.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) &&
                ni.Name.Contains(tunnelName, StringComparison.OrdinalIgnoreCase));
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
        {
            if (File.Exists(p))
                return p;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), fileName);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(string exe, string args, int timeoutMs, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(true); } catch { }
            return (-1, string.Empty, "Process timed out.");
        }

        return (proc.ExitCode, await outTask, await errTask);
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
}

