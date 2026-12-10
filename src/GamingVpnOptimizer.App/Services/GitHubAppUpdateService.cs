using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using GamingVpnOptimizer.Data;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Checks GitHub Releases API for newer versions of Gaming VPN Optimizer, downloads the official
/// Windows x64 Inno Setup installer with real progress reporting, verifies PE header integrity,
/// and triggers silent in-place upgrade with automatic relaunch.
/// </summary>
public sealed class GitHubAppUpdateService : IAppUpdateService
{
    private readonly ISettingsStore _settingsStore;
    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;

    public string CurrentVersion { get; }

    public GitHubAppUpdateService(ISettingsStore settingsStore, AppPaths paths)
    {
        _settingsStore = settingsStore;
        _paths = paths;

        var ver = Assembly.GetEntryAssembly()?.GetName().Version;
        CurrentVersion = ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.3.0";

        _httpClient = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AllowAutoRedirect = true
        })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"GamingVpnOptimizer/{CurrentVersion}");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
            string slug = string.IsNullOrWhiteSpace(settings.UpdateRepositorySlug)
                ? "Quangindex999/gaming-vpn-optimizer"
                : settings.UpdateRepositorySlug.Trim().Trim('/');

            string apiUrl = $"https://api.github.com/repos/{slug}/releases/latest";
            using var resp = await _httpClient.GetAsync(apiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new AppUpdateInfo
                {
                    CurrentVersion = CurrentVersion,
                    LatestVersion = CurrentVersion,
                    IsUpdateAvailable = false,
                    ErrorMessage = $"GitHub API returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})."
                };
            }

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ReleaseVersionHelper.ParseGitHubReleaseJson(json, CurrentVersion);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AppUpdateInfo
            {
                CurrentVersion = CurrentVersion,
                LatestVersion = CurrentVersion,
                IsUpdateAvailable = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<(bool Success, string? LocalInstallerPath, string Message)> DownloadInstallerAsync(
        AppUpdateInfo updateInfo,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(updateInfo.InstallerDownloadUrl))
            return (false, null, "No Windows installer (.exe) asset found in this GitHub Release.");

        string updatesDir = Path.Combine(_paths.BaseDirectory, "updates");
        Directory.CreateDirectory(updatesDir);

        // Clean any previous cached installers
        foreach (var oldFile in Directory.GetFiles(updatesDir, "*.exe"))
        {
            try { File.Delete(oldFile); } catch { }
        }

        string safeName = string.IsNullOrWhiteSpace(updateInfo.InstallerFileName)
            ? $"GamingVpnOptimizer-Setup-{updateInfo.LatestVersion}-x64.exe"
            : Path.GetFileName(updateInfo.InstallerFileName);
        string destPath = Path.Combine(updatesDir, safeName);
        string tempPath = destPath + ".part";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, updateInfo.InstallerDownloadUrl);
            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? updateInfo.InstallerSizeBytes;
            await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int read;
                var sw = Stopwatch.StartNew();

                while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;

                    if (sw.ElapsedMilliseconds >= 120 || (total > 0 && downloaded >= total))
                    {
                        double dlMb = downloaded / 1_048_576.0;
                        double totMb = total > 0 ? total / 1_048_576.0 : dlMb;
                        progress?.Report(new UpdateDownloadProgress
                        {
                            BytesDownloaded = downloaded,
                            TotalBytes = total,
                            StatusText = $"{dlMb:F1} MB / {totMb:F1} MB"
                        });
                        sw.Restart();
                    }
                }
            }

            // Verify valid Windows PE executable header ("MZ") and non-trivial size
            var fi = new FileInfo(tempPath);
            if (fi.Length < 1_000_000)
            {
                File.Delete(tempPath);
                return (false, null, "Downloaded file appears incomplete or invalid.");
            }

            byte[] header = new byte[2];
            using (var checkFs = File.OpenRead(tempPath))
            {
                _ = checkFs.Read(header, 0, 2);
            }
            if (header[0] != (byte)'M' || header[1] != (byte)'Z')
            {
                File.Delete(tempPath);
                return (false, null, "Downloaded file is not a valid Windows executable.");
            }

            File.Move(tempPath, destPath, overwrite: true);
            return (true, destPath, "Download completed and verified.");
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            return (false, null, $"Download failed: {ex.Message}");
        }
    }

    public bool LaunchSilentInstallerAndRelaunch(string installerPath, string? targetInstallDir = null)
    {
        if (!File.Exists(installerPath))
            return false;

        string dirArg = !string.IsNullOrWhiteSpace(targetInstallDir)
            ? $" /DIR=\"{targetInstallDir.TrimEnd('\\')}\""
            : string.Empty;

        // /SILENT shows compact progress bar; /CLOSEAPPLICATIONS cleanly closes any running instance;
        // /AUTOUPDATE custom flag triggers [Run] relaunch in GamingVpnOptimizer.iss even in silent mode!
        string args = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /AUTOUPDATE{dirArg}";

        var psi = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = args,
            UseShellExecute = true
        };

        Process.Start(psi);
        return true;
    }
}
