using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class PerformanceDashboardViewModel : ObservableObject
{
    private readonly IAdaptivePerformanceService _perfService;
    private readonly IWindowsOptimizerService _winOptimizer;
    private readonly AdaptiveRuntimeController _adaptiveController;
    private readonly IWorkloadScheduler _scheduler;
    private readonly IInternalLoadTestEngine _loadTestEngine;
    private readonly LocalizationService _localization;
    private readonly UiModeService _uiMode;

    public UiModeService UiMode => _uiMode;
    public Action? NavigateToOptimizer { get; set; }

    private List<EnhancedStartupAppItem> _allStartupApps = new();
    private CancellationTokenSource? _stressCts;
    private bool _suppressProfileSync;

    public IReadOnlyList<AdaptivePerformanceProfile> AvailableProfiles { get; } = Enum.GetValues<AdaptivePerformanceProfile>();

    // Collections (bound to virtualized controls)
    public ObservableCollection<PerformanceRecommendationItem> Recommendations { get; } = new();
    public ObservableCollection<EnhancedStartupAppItem> FilteredStartupApps { get; } = new();
    public ObservableCollection<ResourceHeavyAppItem> TopMemoryApps { get; } = new();
    public ObservableCollection<string> MemorySuggestions { get; } = new();
    public ObservableCollection<StorageOptimizationDriveInfo> StorageDrives { get; } = new();
    public ObservableCollection<CleanupCategoryItem> CleanupCategories { get; } = new();
    public ObservableCollection<LoadStressScenarioResult> StressTestScenarios { get; } = new();

    // v2.4.0: Workload Scheduler & Opt-In Synthetic Stress Test
    [ObservableProperty] private WorkloadSchedulerSnapshot _schedulerSnapshot = new();
    [ObservableProperty] private bool _isStressTestRunning;
    [ObservableProperty] private string _stressTestProgressText = "Opt-in only: never runs automatically on startup or in the background.";
    [ObservableProperty] private string _stressTestSummaryText = "Click 'Run Internal Stress Test' to verify bounded queues, VPN priority, backoff recovery, and UI responsiveness using isolated synthetic workloads.";
    [ObservableProperty] private LoadStressTestReport? _latestStressReport;

    // Profile & Hardware (Module 1)
    [ObservableProperty] private AdaptivePerformanceProfile _selectedProfile = AdaptivePerformanceProfile.Balanced;
    [ObservableProperty] private string _profileBadgeText = "Balanced (Auto)";
    [ObservableProperty] private HardwareProfileSnapshot _hardware = new();
    [ObservableProperty] private string _classificationReason = "Click 'SCAN MY PC' to perform a lightweight local hardware assessment.";
    [ObservableProperty] private string _compactHardwareSummary = "Detecting local hardware...";
    [ObservableProperty] private string _hardwareSummaryLine = "Detecting local hardware...";
    [ObservableProperty] private string _windowsOptimizerSummary = "Manage Game Mode, Power Plan, Background Apps, and Game DVR in Windows Optimizer.";

    // Live Telemetry & Pressure (Modules 6, 7, 8)
    [ObservableProperty] private AppSelfTelemetrySnapshot _selfTelemetry = new();
    [ObservableProperty] private MemoryDiagnosticsReport _memoryReport = new();
    [ObservableProperty] private string _tuningSummaryLine = "Monitor: 3s · Scan Concurrency: 4 · Chart Cap: 300 pts · Animations: On";
    [ObservableProperty] private string _statusBanner = "Two independent safe optimizers: Windows System Performance + Gaming VPN Optimizer self-tuning. Security features and VPN connectivity are never compromised.";
    [ObservableProperty] private bool _isBusy;

    // Startup Manager filter & selection (Module 2)
    [ObservableProperty] private string _startupSearchQuery = string.Empty;
    [ObservableProperty] private bool _hasStartupSearchQuery;
    [ObservableProperty] private bool _showStartupSearchBar;
    [ObservableProperty] private EnhancedStartupAppItem? _selectedStartupApp;

    // Storage selection & cleanup (Module 4)
    [ObservableProperty] private StorageOptimizationDriveInfo? _selectedDrive;
    [ObservableProperty] private bool _hasScannedCleanup;
    [ObservableProperty] private string _cleanupSummaryText = "Click 'Scan Temp & App Cache' to preview recoverable space. Personal files and databases are never touched.";

    // Module 6 Custom Overrides & Module 10 Local Benchmark
    [ObservableProperty] private int _customScanConcurrencyInput = 4;
    [ObservableProperty] private int _customMonitorIntervalInput = 3;
    [ObservableProperty] private string _localBenchmarkSummary = "Click 'Measure Local App Overhead' to run repeatable real-time measurements on this PC.";

    public PerformanceDashboardViewModel(
        IAdaptivePerformanceService perfService,
        IWindowsOptimizerService winOptimizer,
        AdaptiveRuntimeController adaptiveController,
        IWorkloadScheduler scheduler,
        IInternalLoadTestEngine loadTestEngine,
        LocalizationService localization,
        UiModeService uiMode)
    {
        _perfService = perfService;
        _winOptimizer = winOptimizer;
        _adaptiveController = adaptiveController;
        _scheduler = scheduler;
        _loadTestEngine = loadTestEngine;
        _localization = localization;
        _uiMode = uiMode;

        _adaptiveController.TuningChanged += OnTuningChanged;
        _adaptiveController.TelemetryUpdated += OnTelemetryUpdated;
        _scheduler.SnapshotUpdated += snap =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => SchedulerSnapshot = snap);
        };
        SchedulerSnapshot = _scheduler.GetSnapshot();

        _localization.LanguageChanged += _ =>
        {
            UpdateProfileBadge();
            if (!IsBusy)
            {
                StatusBanner = _localization.IsVietnamese
                    ? "Hai hệ thống tối ưu an toàn độc lập: Hiệu năng Windows & Tự tối ưu ứng dụng Gaming VPN Optimizer. Không bao giờ tắt bảo mật Windows hay gián đoạn VPN."
                    : "Two independent safe optimizers: Windows System Performance + Gaming VPN Optimizer self-tuning. Security features and VPN connectivity are never compromised.";
            }
        };

        SyncFromController();
    }

    public async Task LoadAsync()
    {
        SyncFromController();
        await ScanMyPcAsync();
    }

    private void SyncFromController()
    {
        _suppressProfileSync = true;
        SelectedProfile = _adaptiveController.ActiveProfile;
        _suppressProfileSync = false;

        if (_adaptiveController.HardwareSnapshot is not null)
            ApplyHardware(_adaptiveController.HardwareSnapshot, _adaptiveController.Classification);

        OnTuningChanged(_adaptiveController.EffectiveTuning);
        OnTelemetryUpdated(_adaptiveController.LatestTelemetry);
        UpdateProfileBadge();
    }

    private void UpdateProfileBadge()
    {
        string modeTag = _adaptiveController.IsUserOverride
            ? (_localization.IsVietnamese ? "Thủ công" : "Manual Override")
            : (_localization.IsVietnamese ? "Tự động" : "Auto-Detected");
        ProfileBadgeText = $"{_adaptiveController.ActiveProfile} ({modeTag})";
    }

    private void OnTuningChanged(AdaptiveRuntimeTuning tuning)
    {
        CustomScanConcurrencyInput = tuning.MaxServerScanConcurrency;
        CustomMonitorIntervalInput = tuning.ResourceMonitorIntervalSeconds;
        string animText = tuning.EnableUiAnimations ? "On" : "Off";
        string throttleTag = tuning.IsPressureThrottled
            ? " · Pressure Throttle ACTIVE"
            : (tuning.IsBackgroundThrottled ? " · Background Idle" : string.Empty);
        TuningSummaryLine = $"Monitor: {tuning.ResourceMonitorIntervalSeconds}s · Scan Workers: {tuning.MaxServerScanConcurrency} · Chart Cap: {tuning.MaxChartPoints} pts · Animations: {animText}{throttleTag}";
        UpdateProfileBadge();
    }

    private void OnTelemetryUpdated(AppSelfTelemetrySnapshot snap)
    {
        SelfTelemetry = snap;
    }

    partial void OnSelectedProfileChanged(AdaptivePerformanceProfile value)
    {
        if (_suppressProfileSync) return;
        _ = ApplyProfileOverrideAsync(value);
    }

    private async Task ApplyProfileOverrideAsync(AdaptivePerformanceProfile profile)
    {
        await _adaptiveController.SetProfileOverrideAsync(profile, isUserOverride: true);
        UpdateProfileBadge();
        StatusBanner = _localization.IsVietnamese
            ? $"Đã chuyển hồ sơ ứng dụng sang chế độ {profile} (ghi đè thủ công)."
            : $"Switched Gaming VPN Optimizer adaptive profile to {profile} mode (manual override).";
    }

    [RelayCommand]
    private async Task ResetAutoProfileAsync()
    {
        await _adaptiveController.ResetToAutoClassificationAsync();
        SyncFromController();
        StatusBanner = _localization.IsVietnamese
            ? $"Đã khôi phục tự động phân loại theo phần cứng: {_adaptiveController.ActiveProfile}."
            : $"Restored automatic hardware classification: {_adaptiveController.ActiveProfile} Mode.";
    }

    [RelayCommand]
    private async Task SaveCustomTuningAsync()
    {
        int conc = Math.Clamp(CustomScanConcurrencyInput, 1, 12);
        int sec = Math.Clamp(CustomMonitorIntervalInput, 1, 30);
        await _adaptiveController.UpdateCustomOverridesAsync(conc, sec);
        StatusBanner = _localization.IsVietnamese
            ? $"Đã lưu giới hạn chạy ngầm: tối đa {conc} luồng quét, chu kỳ đo {sec}s."
            : $"Saved adaptive tuning overrides: max {conc} scan workers, {sec}s monitoring interval.";
    }

    [RelayCommand]
    private async Task ResetCustomTuningAsync()
    {
        await _adaptiveController.UpdateCustomOverridesAsync(null, null);
        StatusBanner = _localization.IsVietnamese
            ? "Đã khôi phục thông số mặc định theo hồ sơ hiện tại."
            : "Restored default adaptive tuning for the active performance profile.";
    }

    [RelayCommand]
    private async Task ScanMyPcAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusBanner = _localization.IsVietnamese
            ? "Đang quét nhẹ phần cứng, RAM, ổ cứng và ứng dụng khởi động (chỉ xử lý cục bộ)..."
            : "Running lightweight local PC scan (hardware, memory, storage, startup & safe recommendations)...";

        try
        {
            var hwTask = _perfService.DetectHardwareProfileAsync();
            var memTask = _perfService.CaptureMemoryDiagnosticsAsync();
            var startupTask = _perfService.EnumerateStartupAppsAsync();
            var drivesTask = _perfService.InspectStorageDrivesAsync();
            var sysItemsTask = _winOptimizer.InspectSystemAsync();

            await Task.WhenAll(hwTask, memTask, startupTask, drivesTask, sysItemsTask);

            var hw = await hwTask;
            var cls = AdaptivePerformanceEngine.ClassifyHardware(hw);
            ApplyHardware(hw, cls);

            var mem = await memTask;
            ApplyMemoryReport(mem);

            _allStartupApps = (await startupTask).ToList();
            ApplyStartupFilter();

            StorageDrives.Clear();
            foreach (var d in await drivesTask) StorageDrives.Add(d);
            SelectedDrive ??= StorageDrives.FirstOrDefault();

            var sysItems = await sysItemsTask;
            var allRecs = await _perfService.BuildRecommendationsAsync(hw, mem, sysItems, _allStartupApps);
            Recommendations.Clear();

            // Separate System Diagnostics from Windows Optimization:
            // Do NOT duplicate Game Mode, Power Plan, Background Apps, Visual Effects, or Game DVR checkboxes here.
            int winSupported = sysItems.Count(i => i.IsSupportedOnSystem && !i.IsActionOnly);
            int winEnabled = sysItems.Count(i => i.IsSupportedOnSystem && !i.IsActionOnly && i.IsCurrentlyEnabled);
            WindowsOptimizerSummary = _localization.IsVietnamese
                ? $"Windows Optimizer: {winEnabled}/{winSupported} tối ưu Windows đang bật thực tế. Mở Windows Optimizer để xem và áp dụng."
                : $"Windows Optimizer: {winEnabled}/{winSupported} supported Windows gaming optimizations currently active. Open Windows Optimizer to manage them.";

            foreach (var r in allRecs.Where(r => string.IsNullOrWhiteSpace(r.LinkedOptimizationId)))
                Recommendations.Add(r);

            if (Recommendations.Count == 0)
            {
                Recommendations.Add(new PerformanceRecommendationItem
                {
                    Id = "diag_healthy",
                    Title = _localization.IsVietnamese ? "Tài nguyên hệ thống đang ở trạng thái tốt" : "System diagnostics look healthy",
                    Description = _localization.IsVietnamese
                        ? $"Hồ sơ {_adaptiveController.ActiveProfile} đang hoạt động ổn định với {mem.AvailableRamGb:F1} GB RAM trống và {hw.SystemDiskFreeGb:F1} GB ổ hệ thống trống."
                        : $"{_adaptiveController.ActiveProfile} Mode is active with {mem.AvailableRamGb:F1} GB available RAM and {hw.SystemDiskFreeGb:F1} GB free system disk space.",
                    Category = "Diagnostics",
                    Status = RecommendationStatus.Applied,
                    IsSelectable = false
                });
            }

            await _adaptiveController.SampleSelfTelemetryAsync();

            int recCount = Recommendations.Count(r => r.Status == RecommendationStatus.Recommended);
            StatusBanner = _localization.IsVietnamese
                ? $"Quét hoàn tất ({hw.SystemDiskType} · {hw.TotalRamGb:F1} GB RAM · {hw.LogicalProcessorCount} luồng): {recCount} khuyến nghị hệ thống."
                : $"PC scan complete ({hw.SystemDiskType} · {hw.TotalRamGb:F1} GB RAM · {hw.LogicalProcessorCount} threads): {recCount} system advisory item(s).";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Scan error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyHardware(HardwareProfileSnapshot hw, HardwareClassificationResult? cls)
    {
        Hardware = hw;
        string shortCpu = hw.CpuModel
            .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("CPU", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        if (shortCpu.Length > 34) shortCpu = shortCpu[..34].TrimEnd() + "…";
        string shortWin = hw.WindowsVersionSummary.Split('(')[0].Trim();
        CompactHardwareSummary = $"{shortCpu} · {hw.TotalRamGb:F0} GB RAM · {hw.SystemDiskType} · {shortWin}";

        string vram = hw.GpuDedicatedMemoryGb.HasValue ? $" ({hw.GpuDedicatedMemoryGb:F1} GB VRAM)" : string.Empty;
        HardwareSummaryLine = $"{hw.CpuModel} ({hw.PhysicalCoreCount}C/{hw.LogicalProcessorCount}T) · {hw.TotalRamGb:F1} GB RAM · {hw.GpuModel}{vram} · {hw.SystemDiskType} ({hw.SystemDiskFreeGb:F1}/{hw.SystemDiskTotalGb:F1} GB free) · {hw.WindowsVersionSummary}";
        if (cls is not null)
            ClassificationReason = cls.ClassificationReason;
    }

    [RelayCommand]
    private void OpenWindowsOptimizer() => NavigateToOptimizer?.Invoke();

    private void ApplyMemoryReport(MemoryDiagnosticsReport mem)
    {
        MemoryReport = mem;
        TopMemoryApps.Clear();
        foreach (var app in mem.TopMemoryApps) TopMemoryApps.Add(app);
        MemorySuggestions.Clear();
        foreach (var sug in mem.CloseSuggestions) MemorySuggestions.Add(sug);
    }

    partial void OnStartupSearchQueryChanged(string value)
    {
        HasStartupSearchQuery = !string.IsNullOrWhiteSpace(value);
        ApplyStartupFilter();
    }

    [RelayCommand]
    private void ClearStartupSearch() => StartupSearchQuery = string.Empty;

    private void ApplyStartupFilter()
    {
        ShowStartupSearchBar = _allStartupApps.Count > 3 || !string.IsNullOrWhiteSpace(StartupSearchQuery);
        string q = (StartupSearchQuery ?? string.Empty).Trim();
        FilteredStartupApps.Clear();
        foreach (var item in _allStartupApps)
        {
            if (string.IsNullOrEmpty(q) ||
                item.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.StartupSource.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.ExecutablePath.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredStartupApps.Add(item);
            }
        }
    }

    [RelayCommand]
    private async Task ToggleStartupAppAsync(EnhancedStartupAppItem? item)
    {
        var target = item ?? SelectedStartupApp;
        if (target is null) return;

        if (target.IsProtectedSystemOrSecurity)
        {
            MessageBox.Show(
                $"'{target.Name}' is protected ({target.ProtectionReason}).\n\nGaming VPN Optimizer never disables Windows security, antivirus, firewall, VPN, driver, or essential system entries.",
                "Protected Startup Entry",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        bool nextState = !target.IsEnabled;
        string actionWord = nextState ? "Enable" : "Disable";
        var confirm = MessageBox.Show(
            $"{actionWord} startup entry '{target.Name}' ({target.StartupSource})?\n\nPath: {target.ExecutablePath}\n\nThe entry is NEVER deleted and its original state is backed up so you can restore it anytime.",
            "Confirm Startup Change",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var res = await _perfService.SetStartupAppEnabledAsync(target, nextState);
        StatusBanner = res.Message;
        _allStartupApps = (await _perfService.EnumerateStartupAppsAsync()).ToList();
        ApplyStartupFilter();
    }

    [RelayCommand]
    private async Task RestoreStartupAppsAsync()
    {
        var confirm = MessageBox.Show(
            "Restore all startup entries modified by Gaming VPN Optimizer back to their original states?",
            "Restore Startup Configuration",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var results = await _perfService.RestoreStartupAppsAsync();
        StatusBanner = results.Count == 0
            ? "No backed-up startup changes to restore."
            : $"Restored {results.Count(r => r.Outcome == OptimizationApplyOutcome.Success)}/{results.Count} startup entry(ies).";
        _allStartupApps = (await _perfService.EnumerateStartupAppsAsync()).ToList();
        ApplyStartupFilter();
    }

    [RelayCommand]
    private async Task OneClickOptimizeAsync()
    {
        var selected = Recommendations
            .Where(r => r.IsSelectable && r.IsSelected && !string.IsNullOrWhiteSpace(r.LinkedOptimizationId))
            .ToList();

        if (selected.Count == 0)
        {
            StatusBanner = _localization.IsVietnamese
                ? "Chưa có mục đề xuất nào được chọn để áp dụng."
                : "No supported recommended optimizations are currently selected.";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("The following safe, reversible Windows optimizations will be backed up and applied:");
        sb.AppendLine();
        foreach (var r in selected)
            sb.AppendLine($" • {r.Title}{(r.RequiresAdmin ? " [Admin]" : "")}{(r.RequiresRestart ? " [Restart Required]" : "")}");
        sb.AppendLine();
        sb.AppendLine("Windows Defender, Firewall, Windows Update, VBS, and Page File are NEVER disabled. No guaranteed FPS or ping boost is claimed.");

        if (MessageBox.Show(sb.ToString(), "Confirm One-Click Optimize", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var results = await _winOptimizer.ApplyBatchAsync(selected.Select(s => s.LinkedOptimizationId!));
            int ok = results.Count(r => r.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.RebootRequired);
            StatusBanner = $"One-Click Optimize applied {ok}/{results.Count} setting(s). Original values were backed up for rollback.";
            await ScanMyPcAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestorePreviousSettingsAsync()
    {
        if (MessageBox.Show(
                "Restore all Windows optimizations and Startup changes previously backed up by Gaming VPN Optimizer?",
                "Restore Previous Settings",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var sysRes = await _winOptimizer.RestoreAllBackedUpAsync();
            var startupRes = await _perfService.RestoreStartupAppsAsync();
            int totalOk = sysRes.Count(r => r.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.RebootRequired) +
                          startupRes.Count(r => r.Outcome == OptimizationApplyOutcome.Success);
            StatusBanner = $"Restored {totalOk} backed-up configuration item(s).";
            await ScanMyPcAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ScanSafeCleanupAsync()
    {
        IsBusy = true;
        try
        {
            var scan = await _winOptimizer.ScanSafeCleanupAsync();
            CleanupCategories.Clear();
            foreach (var c in scan.Categories) CleanupCategories.Add(c);
            HasScannedCleanup = true;
            CleanupSummaryText = $"Found {scan.Categories.Sum(c => c.FileCount)} eligible temp/log file(s) (~{scan.TotalRecoverableMb:F2} MB recoverable). Personal files, Downloads, Browser profiles & databases are never touched.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExecuteSafeCleanupAsync()
    {
        var chosen = CleanupCategories.Where(c => c.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            StatusBanner = "Select at least one cleanup category first.";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Confirm deletion of ONLY the selected safe temporary/cache categories:");
        sb.AppendLine();
        foreach (var c in chosen)
            sb.AppendLine($" • {c.Name}: {c.FileCount} file(s) (~{c.TotalMegabytes:F2} MB)");
        sb.AppendLine();
        sb.AppendLine("Personal documents, Downloads, browser profiles, and VPN databases are strictly protected.");

        if (MessageBox.Show(sb.ToString(), "Confirm Safe Cleanup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var report = await _winOptimizer.ExecuteSafeCleanupAsync(chosen.Select(c => c.Id));
            CleanupSummaryText = $"Cleaned {report.FilesDeleted} file(s), freed {report.MegabytesFreed:F2} MB ({report.FilesSkippedInUse} active file(s) skipped safely).";
            StatusBanner = CleanupSummaryText;
            await ScanSafeCleanupAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task OptimizeSelectedDriveAsync()
    {
        if (SelectedDrive is null) return;
        var confirm = MessageBox.Show(
            $"Run Windows native drive optimization on {SelectedDrive.DriveName} ({SelectedDrive.MediaTypeDisplay})?\n\nAction: {SelectedDrive.RecommendedWindowsAction}\nNote: {SelectedDrive.TrimOrOptimizeGuidance}",
            "Confirm Windows Optimize Drive",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var res = await _perfService.RunWindowsOptimizeDriveAsync(SelectedDrive);
            StatusBanner = res.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task MeasureAppOverheadAsync()
    {
        IsBusy = true;
        LocalBenchmarkSummary = "Measuring real local application overhead (3 samples)...";
        try
        {
            var report = await _adaptiveController.MeasureLocalAppOverheadAsync();
            LocalBenchmarkSummary =
                $"Measured on {report.HardwareSummary} ({report.OsVersionSummary})\n" +
                $"Profile: {report.ActiveProfile} · Startup: {report.StartupTimeMs:F0} ms · Idle App RAM: {report.IdleAppMemoryMb:F1} MB · Peak App RAM: {report.PeakAppMemoryMb:F1} MB · App CPU: {report.MeasuredAppCpuPercent:F2}%\n" +
                $"Active Limits: Max {report.EffectiveScanConcurrency} scan workers · {report.EffectiveChartCap} chart points · {report.EffectiveMonitorIntervalSec}s monitor interval";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunInternalStressTestAsync()
    {
        if (IsStressTestRunning) return;

        var confirm = MessageBox.Show(
            "Run the internal SYNTHETIC Load Stress Test?\n\n" +
            "• Tests concurrent server scans, 50-file batch config parsing, bounded queue saturation, disconnect backoff, high-CPU/low-RAM degradation, and UI Dispatcher responsiveness.\n" +
            "• Strictly synthetic & isolated (does not flood external servers, does not disrupt active VPN tunnels, cleans up temporary test files automatically).\n" +
            "• Never runs automatically — only runs when you confirm.",
            "Confirm Internal Synthetic Stress Test",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        _stressCts = new CancellationTokenSource();
        IsStressTestRunning = true;
        StressTestScenarios.Clear();
        StressTestProgressText = "Starting synthetic load stress test...";

        try
        {
            var progress = new Progress<string>(msg => StressTestProgressText = msg);
            var report = await Task.Run(() => _loadTestEngine.RunSyntheticStressTestAsync(
                () => _adaptiveController.MeasureUiDispatcherResponsivenessAsync(),
                progress,
                _stressCts.Token));

            LatestStressReport = report;
            foreach (var sc in report.Scenarios)
                StressTestScenarios.Add(sc);

            StressTestProgressText = report.AllScenariosPassed
                ? $"{report.ClassificationBanner} — ALL {report.Scenarios.Count}/{report.Scenarios.Count} SCENARIOS PASSED"
                : $"{report.ClassificationBanner} — {report.Scenarios.Count(s => s.Passed)}/{report.Scenarios.Count} passed";

            StressTestSummaryText =
                $"CPU Peak: {report.CpuPeakPercent:F1}% · RAM Peak: {report.RamPeakMb:F1} MB · Peak Queue: {report.PeakQueueLength} · Total Time: {report.TotalCompletionTimeMs:F0} ms\n" +
                $"UI Responsiveness: avg {report.UiResponsivenessAvgMs:F1} ms (max {report.UiResponsivenessMaxMs:F1} ms) · Throughput: {report.SyntheticThroughputOpsPerSec:F1} ops/s · VPN Priority Preserved: {report.VpnPriorityPreserved} · Graceful Degradation: {report.GracefulDegradationVerified}";

            SchedulerSnapshot = _scheduler.GetSnapshot();
        }
        catch (OperationCanceledException)
        {
            StressTestProgressText = "Synthetic stress test cancelled by user.";
        }
        finally
        {
            IsStressTestRunning = false;
            _stressCts?.Dispose();
            _stressCts = null;
        }
    }

    [RelayCommand]
    private void CancelInternalStressTest() => _stressCts?.Cancel();
}

