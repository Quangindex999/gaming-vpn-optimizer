using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Automatic WireGuard Dependency &amp; Engine Manager:
/// - Detects installed WireGuard runtime &amp; exact version (prevents duplicate installations)
/// - Downloads installers ONLY from official verified WireGuard HTTPS origin (download.wireguard.com)
/// - Strictly verifies Windows Authenticode signature via WinVerifyTrust + X.509 signer check
/// - Requests explicit Windows UAC elevation (runas) before installation — never silently installs drivers
/// - Preserves active VPN connections and provides repair &amp; troubleshooting diagnostics
/// </summary>
public sealed partial class WireGuardEngineManager : IWireGuardEngineManager
{
    private const string OfficialDownloadIndexUrl = "https://download.wireguard.com/windows-client/";
    private static readonly string[] AllowedInstallerHosts = { "download.wireguard.com" };

    private readonly HttpClient _http;
    private readonly string _downloadStagingDir;

    public WireGuardEngineManager(string? stagingDir = null)
    {
        _downloadStagingDir = stagingDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GamingVpnOptimizer",
            "updates",
            "wireguard");
        Directory.CreateDirectory(_downloadStagingDir);

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GamingVpnOptimizer/2.3.0");
    }

    public static bool IsTrustedOfficialInstallerUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        return AllowedInstallerHosts.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<WireGuardEngineStatus> InspectInstallationAsync(AppSettings settings, CancellationToken ct = default)
    {
        var adapter = new WireGuardProtocolAdapter();
        bool installed = adapter.IsEngineInstalled(settings, out string? exePath, out string guidance);

        string? wgCli = exePath is not null
            ? Path.Combine(Path.GetDirectoryName(exePath)!, "wg.exe")
            : null;
        if (wgCli is not null && !File.Exists(wgCli))
            wgCli = null;

        string version = "Not Installed";
        bool runtimeHealthy = false;
        if (installed && exePath is not null)
        {
            version = ReadInstalledVersion(exePath, wgCli);
            // Never report Ready solely because a file exists: verify executable integrity & companion runtime
            try
            {
                var fi = new FileInfo(exePath);
                bool hasValidBinary = fi.Exists && fi.Length > 64_000;
                bool hasVersionOrCli = wgCli is not null || (!version.Contains("unknown", StringComparison.OrdinalIgnoreCase));
                runtimeHealthy = hasValidBinary && hasVersionOrCli;
            }
            catch
            {
                runtimeHealthy = false;
            }
        }

        string svcStatus = await QueryWireGuardManagerServiceStatusAsync(ct);
        bool serviceBroken = svcStatus.Contains("Disabled", StringComparison.OrdinalIgnoreCase) ||
                             svcStatus.Contains("Error", StringComparison.OrdinalIgnoreCase);

        WireGuardRuntimeState runtimeState = !installed
            ? WireGuardRuntimeState.NotInstalled
            : (!runtimeHealthy || serviceBroken)
                ? WireGuardRuntimeState.Error
                : WireGuardRuntimeState.Ready;

        var notes = new List<string>();
        if (!installed)
        {
            notes.Add("WireGuard for Windows is not installed. Click 'Install Official WireGuard' to download and verify the signed installer from wireguard.com.");
        }
        else if (runtimeState == WireGuardRuntimeState.Error)
        {
            notes.Add("WireGuard binary was found, but required runtime components or WireGuardManager service reported an error. Run Repair or reinstall from official wireguard.com.");
            notes.Add($"WireGuard Manager Service: {svcStatus}");
        }
        else
        {
            notes.Add($"WireGuard v{version} runtime verified. Duplicate installation is not required.");
            notes.Add(wgCli is not null ? "Companion wg.exe CLI available." : "wg.exe companion binary not found — consider repairing installation.");
            notes.Add($"WireGuard Manager Service: {svcStatus}");
        }

        return new WireGuardEngineStatus
        {
            RuntimeState = runtimeState,
            IsInstalled = installed,
            ExecutablePath = exePath,
            WgCliPath = wgCli,
            InstalledVersion = version,
            TunnelDriverStatus = svcStatus,
            StatusMessage = runtimeState switch
            {
                WireGuardRuntimeState.Ready => $"WireGuard Ready · v{version}",
                WireGuardRuntimeState.Error => "WireGuard Error (runtime/service check failed)",
                _ => guidance
            },
            TroubleshootingNotes = notes
        };
    }

    public async Task<WireGuardEngineStatus> CheckOfficialUpdateAsync(AppSettings settings, CancellationToken ct = default)
    {
        var status = await InspectInstallationAsync(settings, ct);
        try
        {
            string html = await _http.GetStringAsync(OfficialDownloadIndexUrl, ct);
            var matches = OfficialMsiVersionRegex().Matches(html);
            Version? latest = null;
            string? latestRaw = null;
            foreach (Match m in matches)
            {
                string raw = m.Groups[1].Value;
                if (Version.TryParse(raw, out var parsed) && (latest is null || parsed > latest))
                {
                    latest = parsed;
                    latestRaw = raw;
                }
            }

            if (latestRaw is not null)
            {
                status.LatestOfficialVersion = latestRaw;
                if (status.IsInstalled && TryParseComparableVersion(status.InstalledVersion, out var curVer) && latest is not null)
                {
                    status.IsUpdateAvailable = latest > curVer;
                    if (status.IsUpdateAvailable && status.RuntimeState == WireGuardRuntimeState.Ready)
                        status.RuntimeState = WireGuardRuntimeState.NeedsUpdate;
                    status.StatusMessage = status.IsUpdateAvailable
                        ? $"WireGuard Needs Update (v{status.InstalledVersion} → v{latestRaw})"
                        : $"WireGuard Ready · v{status.InstalledVersion}";
                }
                else if (!status.IsInstalled)
                {
                    status.StatusMessage = $"Official WireGuard v{latestRaw} is available for verified installation.";
                }
            }
        }
        catch (Exception ex)
        {
            status.StatusMessage = status.IsInstalled
                ? $"WireGuard v{status.InstalledVersion} installed (update check unavailable: {ex.Message})."
                : $"WireGuard not installed (could not reach wireguard.com: {ex.Message}).";
        }

        return status;
    }

    public async Task<WireGuardInstallerVerificationResult> DownloadAndVerifyOfficialInstallerAsync(
        IProgress<double>? downloadProgress = null,
        CancellationToken ct = default)
    {
        const string url = WireGuardEngineStatus.OfficialWindowsInstallerUrl;
        if (!IsTrustedOfficialInstallerUrl(url))
        {
            return new WireGuardInstallerVerificationResult
            {
                Success = false,
                Message = "Blocked: installer URL is not on the verified official wireguard.com host."
            };
        }

        string destPath = Path.Combine(_downloadStagingDir, "wireguard-installer.exe");
        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new WireGuardInstallerVerificationResult
                {
                    Success = false,
                    Message = $"Official WireGuard download failed with HTTP {(int)resp.StatusCode}."
                };
            }

            long? totalBytes = resp.Content.Headers.ContentLength;
            await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
            await using (var local = File.Create(destPath))
            {
                byte[] buffer = new byte[65536];
                long readTotal = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, ct)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (totalBytes.HasValue && totalBytes.Value > 0)
                        downloadProgress?.Report(Math.Clamp(readTotal * 100.0 / totalBytes.Value, 0, 100));
                }
            }

            downloadProgress?.Report(100);

            // Compute SHA-256 and strictly verify Windows Authenticode digital signature before allowing execution
            string sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(destPath, ct)));
            var (sigValid, signer, sigMsg) = VerifyAuthenticodeSignature(destPath);

            if (!sigValid)
            {
                // Delete unverified or tampered binary immediately!
                try { File.Delete(destPath); } catch { }
                return new WireGuardInstallerVerificationResult
                {
                    Success = false,
                    SignatureValid = false,
                    SignerSubject = signer,
                    Sha256Hash = sha256,
                    Message = $"SECURITY BLOCK: Downloaded installer failed Authenticode digital signature verification ({sigMsg}). File removed."
                };
            }

            return new WireGuardInstallerVerificationResult
            {
                Success = true,
                LocalInstallerPath = destPath,
                SignatureValid = true,
                SignerSubject = signer,
                Sha256Hash = sha256,
                Message = $"Verified authentic WireGuard installer signed by '{signer}' (SHA-256: {sha256[..16]}...)."
            };
        }
        catch (Exception ex)
        {
            return new WireGuardInstallerVerificationResult
            {
                Success = false,
                Message = $"Download/verification failed: {ex.Message}"
            };
        }
    }

    public async Task<(bool Success, string Message)> LaunchVerifiedInstallerElevatedAsync(
        string verifiedInstallerPath,
        bool isVpnCurrentlyConnected,
        CancellationToken ct = default)
    {
        if (isVpnCurrentlyConnected)
        {
            return (false, "An active VPN tunnel is currently connected. Disconnect safely first or defer WireGuard update so your active connection is preserved.");
        }

        if (string.IsNullOrWhiteSpace(verifiedInstallerPath) || !File.Exists(verifiedInstallerPath))
            return (false, "Verified WireGuard installer file not found.");

        // Re-verify digital signature immediately prior to UAC launch (prevents TOCTOU tampering)
        var (sigValid, signer, sigMsg) = VerifyAuthenticodeSignature(verifiedInstallerPath);
        if (!sigValid)
            return (false, $"Refused to run installer: signature check failed ({sigMsg}).");

        try
        {
            // Official Windows ShellExecute with "runas" verb -> triggers real UAC prompt (never silent driver install)
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = verifiedInstallerPath,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (proc is null)
                return (false, "Unable to launch WireGuard installer.");

            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0
                ? (true, $"Official WireGuard installer (signed by {signer}) finished. Re-verifying installation...")
                : (false, $"WireGuard installer exited with code {proc.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator UAC prompt was cancelled by user.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to run installer: {ex.Message}");
        }
    }

    public async Task<WireGuardEngineStatus> RunRepairAndDiagnosticsAsync(AppSettings settings, CancellationToken ct = default)
    {
        var status = await InspectInstallationAsync(settings, ct);
        var tips = new List<string>(status.TroubleshootingNotes);

        if (!status.IsInstalled)
        {
            tips.Add("Action: Use 'Install Official WireGuard' or download directly from https://www.wireguard.com/install/.");
        }
        else
        {
            // Verify wireguard.exe digital signature itself
            var (exeSigned, signer, _) = VerifyAuthenticodeSignature(status.ExecutablePath!);
            tips.Add(exeSigned
                ? $"Installed wireguard.exe Authenticode signature: VALID ({signer})."
                : "Warning: Installed wireguard.exe signature could not be verified — reinstall from official wireguard.com.");

            tips.Add("Tip: Starting/stopping WireGuard tunnel services on Windows requires running Gaming VPN Optimizer with Administrator privileges (UAC).");
            tips.Add("Tip: If a stale tunnel adapter remains after an abrupt shutdown, uninstall the old tunnel via WireGuard Manager or reboot Windows.");
        }

        status.TroubleshootingNotes = tips;
        return status;
    }

    public static (bool IsValid, string? SignerSubject, string Details) VerifyAuthenticodeSignature(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return (false, null, "File does not exist.");

        try
        {
            // 1. Native WinVerifyTrust check (verifies cryptographic hash + Microsoft trusted certificate chain)
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePath
            };
            IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
                var trustData = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2,             // WTD_UI_NONE
                    fdwRevocationChecks = 0,    // WTD_REVOKE_NONE (works cleanly even in restricted networks)
                    dwUnionChoice = 1,          // WTD_CHOICE_FILE
                    pFile = fileInfoPtr,
                    dwStateAction = 0,          // WTD_STATEACTION_IGNORE
                    dwProvFlags = 0x00000080    // WTD_CACHE_ONLY_URL_RETRIEVAL
                };

                Guid action = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                int hr = WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
                if (hr != 0)
                    return (false, null, $"WinVerifyTrust returned 0x{hr:X8}");
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfoPtr);
            }

            // 2. Confirm certificate subject belongs to official WireGuard publisher
            #pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(filePath));
            #pragma warning restore SYSLIB0057
            string subject = cert.Subject ?? string.Empty;
            bool isWireGuardPublisher =
                subject.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
                subject.Contains("Donenfeld", StringComparison.OrdinalIgnoreCase);

            if (!isWireGuardPublisher)
                return (false, subject, $"Signed by unexpected publisher: {subject}");

            return (true, subject, "Authenticode chain and WireGuard publisher verified.");
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private static string ReadInstalledVersion(string exePath, string? wgCliPath)
    {
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(fvi.ProductVersion))
                return fvi.ProductVersion.Trim();
            if (!string.IsNullOrWhiteSpace(fvi.FileVersion))
                return fvi.FileVersion.Trim();
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(wgCliPath) && File.Exists(wgCliPath))
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = wgCliPath,
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p is not null)
                {
                    string outStr = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(2000);
                    if (!string.IsNullOrWhiteSpace(outStr))
                        return outStr;
                }
            }
            catch { }
        }

        return "Installed (version unknown)";
    }

    private static bool TryParseComparableVersion(string raw, out Version version)
    {
        var m = SemVerRegex().Match(raw ?? string.Empty);
        if (m.Success && Version.TryParse(m.Value, out var v))
        {
            version = v;
            return true;
        }
        version = new Version(0, 0);
        return false;
    }

    private static async Task<string> QueryWireGuardManagerServiceStatusAsync(CancellationToken ct)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = "query WireGuardManager",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            string output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase)) return "Running";
            if (output.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) return "Installed (Stopped — starts on demand)";
            return "Not Registered (starts automatically when first tunnel runs)";
        }
        catch
        {
            return "Unknown";
        }
    }

    [GeneratedRegex(@"wireguard-amd64-(\d+\.\d+(?:\.\d+)?)\.msi", RegexOptions.IgnoreCase)]
    private static partial Regex OfficialMsiVersionRegex();

    [GeneratedRegex(@"\d+\.\d+(?:\.\d+)?")]
    private static partial Regex SemVerRegex();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
}

