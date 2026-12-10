namespace GamingVpnOptimizer.Core.Models;

public sealed class AppUpdateInfo
{
    public bool IsUpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = "1.0.0";
    public string LatestVersion { get; set; } = "1.0.0";
    public string ReleaseTitle { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public string? ReleasePageUrl { get; set; }
    public string? InstallerDownloadUrl { get; set; }
    public string? InstallerFileName { get; set; }
    public long InstallerSizeBytes { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public string? ErrorMessage { get; set; }

    public double InstallerSizeMb => Math.Round(InstallerSizeBytes / 1_048_576.0, 2);
}

public sealed class UpdateDownloadProgress
{
    public long BytesDownloaded { get; set; }
    public long TotalBytes { get; set; }
    public double ProgressPercent => TotalBytes <= 0 ? 0 : Math.Min(100.0, (double)BytesDownloaded / TotalBytes * 100.0);
    public string StatusText { get; set; } = string.Empty;
}

