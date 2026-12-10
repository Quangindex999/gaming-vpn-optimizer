using System.IO;
using System.Windows;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Views;

public partial class UpdateDialog : Window
{
    private readonly AppUpdateInfo _updateInfo;
    private readonly IAppUpdateService _updateService;
    private readonly LocalizationService _localization;
    private readonly Action _onExitForUpgrade;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public UpdateDialog(
        AppUpdateInfo updateInfo,
        IAppUpdateService updateService,
        LocalizationService localization,
        Action onExitForUpgrade)
    {
        InitializeComponent();
        _updateInfo = updateInfo;
        _updateService = updateService;
        _localization = localization;
        _onExitForUpgrade = onExitForUpgrade;

        bool vi = _localization.IsVietnamese;
        VersionTransitionText.Text = $"v{updateInfo.CurrentVersion}  →  v{updateInfo.LatestVersion}";
        HeadlineText.Text = string.IsNullOrWhiteSpace(updateInfo.ReleaseTitle)
            ? (vi ? $"Đã có phiên bản mới v{updateInfo.LatestVersion}" : $"New version v{updateInfo.LatestVersion} is available")
            : updateInfo.ReleaseTitle;

        string sizePart = updateInfo.InstallerSizeBytes > 0 ? $"{updateInfo.InstallerSizeMb:F1} MB" : "";
        string datePart = updateInfo.PublishedAtUtc.HasValue ? updateInfo.PublishedAtUtc.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "";
        MetaText.Text = string.Join("  ·  ", new[] { updateInfo.InstallerFileName, sizePart, datePart }.Where(s => !string.IsNullOrWhiteSpace(s)));
        ReleaseNotesText.Text = updateInfo.ReleaseNotes;
    }

    private async void OnUpdateNowClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading) return;

        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        UpdateNowButton.IsEnabled = false;
        ErrorText.Text = string.Empty;
        ProgressPanel.Visibility = Visibility.Visible;
        LaterCancelButton.Content = _localization.Get("BtnCancel", "Cancel");

        bool vi = _localization.IsVietnamese;
        ProgressStatusText.Text = vi ? "Đang tải bản cài đặt mới..." : "Downloading update installer...";

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                DownloadProgressBar.Value = p.ProgressPercent;
                ProgressPercentText.Text = $"{p.ProgressPercent:F0}%";
                ProgressStatusText.Text = vi
                    ? $"Đang tải bản cập nhật ({p.StatusText})..."
                    : $"Downloading update ({p.StatusText})...";
            });

            var (ok, installerPath, msg) = await _updateService.DownloadInstallerAsync(_updateInfo, progress, _downloadCts.Token);
            if (!ok || string.IsNullOrWhiteSpace(installerPath))
            {
                ErrorText.Text = msg;
                ResetDownloadUi();
                return;
            }

            DownloadProgressBar.Value = 100;
            ProgressPercentText.Text = "100%";
            ProgressStatusText.Text = vi
                ? "Tải xong! Đang cài đặt và tự khởi động lại ứng dụng..."
                : "Download complete! Installing update and restarting application...";

            // Install directly into the current installation directory if running from an installed folder
            string? installDir = DetectCurrentInstallDirectory();
            bool launched = _updateService.LaunchSilentInstallerAndRelaunch(installerPath, installDir);
            if (!launched)
            {
                ErrorText.Text = vi ? "Không thể khởi chạy bộ cài đặt cập nhật." : "Failed to launch update installer.";
                ResetDownloadUi();
                return;
            }

            // Close dialog & exit app cleanly so Inno Setup upgrades files without lock conflict and relaunches automatically
            DialogResult = true;
            Close();
            _onExitForUpgrade();
        }
        catch (OperationCanceledException)
        {
            ErrorText.Text = vi ? "Đã hủy tải bản cập nhật." : "Update download cancelled.";
            ResetDownloadUi();
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ResetDownloadUi();
        }
    }

    private void OnLaterOrCancelClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }
        DialogResult = false;
        Close();
    }

    private void ResetDownloadUi()
    {
        _isDownloading = false;
        _downloadCts?.Dispose();
        _downloadCts = null;
        UpdateNowButton.IsEnabled = true;
        LaterCancelButton.Content = _localization.Get("UpdBtnLater", "Later");
    }

    private static string? DetectCurrentInstallDirectory()
    {
        try
        {
            string baseDir = AppContext.BaseDirectory;
            // If unins000.exe sits next to our exe, we are running from an Inno Setup installation folder
            if (File.Exists(Path.Combine(baseDir, "unins000.exe")))
                return baseDir;
        }
        catch { }
        return null;
    }
}

