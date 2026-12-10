using System.Text.Json;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Services;

public static class ReleaseVersionHelper
{
    public static string NormalizeVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        string cleaned = raw.Trim().TrimStart('v', 'V');
        int dashIdx = cleaned.IndexOf('-');
        if (dashIdx > 0) cleaned = cleaned[..dashIdx];
        return cleaned;
    }

    public static bool IsNewerVersion(string currentVersion, string candidateVersion)
    {
        if (!Version.TryParse(NormalizeVersion(currentVersion), out var curr))
            return false;
        if (!Version.TryParse(NormalizeVersion(candidateVersion), out var latest))
            return false;

        var c = new Version(curr.Major, Math.Max(0, curr.Minor), Math.Max(0, curr.Build));
        var l = new Version(latest.Major, Math.Max(0, latest.Minor), Math.Max(0, latest.Build));
        return l > c;
    }

    public static AppUpdateInfo ParseGitHubReleaseJson(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
        string normalizedLatest = NormalizeVersion(tagName);
        string title = root.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString())
            ? nameEl.GetString()!
            : $"Gaming VPN Optimizer {tagName}";
        string body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
        string? htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
        DateTimeOffset? published = root.TryGetProperty("published_at", out var pubEl) && DateTimeOffset.TryParse(pubEl.GetString(), out var dt)
            ? dt
            : null;

        string? downloadUrl = null;
        string? fileName = null;
        long sizeBytes = 0;

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                string aName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                if (aName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    aName.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                {
                    fileName = aName;
                    downloadUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                    sizeBytes = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long sb) ? sb : 0;
                    break;
                }
            }
        }

        bool isNewer = IsNewerVersion(currentVersion, normalizedLatest);
        return new AppUpdateInfo
        {
            IsUpdateAvailable = isNewer && !string.IsNullOrWhiteSpace(downloadUrl),
            CurrentVersion = NormalizeVersion(currentVersion),
            LatestVersion = normalizedLatest,
            ReleaseTitle = title,
            ReleaseNotes = string.IsNullOrWhiteSpace(body)
                ? "No release notes provided for this version."
                : body.Trim(),
            ReleasePageUrl = htmlUrl,
            InstallerDownloadUrl = downloadUrl,
            InstallerFileName = fileName,
            InstallerSizeBytes = sizeBytes,
            PublishedAtUtc = published
        };
    }
}

