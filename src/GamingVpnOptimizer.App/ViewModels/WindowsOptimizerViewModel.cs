using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class WindowsOptimizerViewModel : ObservableObject
{
    private readonly IWindowsOptimizerService _optimizer;
    private readonly IElevationService _elevation;
    private readonly LocalizationService _localization;
    private readonly UiModeService _uiMode;
    private readonly AppPaths _paths;

    public UiModeService UiMode => _uiMode;

    private readonly List<OptimizationReportEntry> _originalSnapshot = new();
    private readonly List<OptimizationReportEntry> _appliedHistory = new();
    private readonly List<OptimizationReportEntry> _rollbackHistory = new();
    private DispatcherTimer? _resourceTimer;

    public ObservableCollection<OptimizationItem> OptimizationItems { get; } = new();
    public ObservableCollection<OptimizationExecutionResult> LastExecutionReport { get; } = new();
    public ObservableCollection<DnsProviderPreset> DnsPresets { get; } = new();
    public ObservableCollection<NetworkAdapterInfo> ActiveAdapters { get; } = new();
    public ObservableCollection<StartupAppItem> StartupApps { get; } = new();

    // Module 1B: Power Optimization
    public IReadOnlyList<OptimizationProfileType> Profiles { get; } = Enum.GetValues<OptimizationProfileType>();
    public IReadOnlyList<LaptopPowerProfileType> LaptopPowerProfiles { get; } = Enum.GetValues<LaptopPowerProfileType>();

    [ObservableProperty] private OptimizationProfileType _selectedProfile = OptimizationProfileType.Gaming;
    [ObservableProperty] private LaptopPowerProfileType _selectedLaptopPowerProfile = LaptopPowerProfileType.Balanced;
    [ObservableProperty] private bool _explicitBatteryConsent;
    [ObservableProperty] private PowerStatusSnapshot _powerStatus = new();

    // Module 1C: System Cleanup, Storage, Windows Update & Drivers
    public ObservableCollection<CleanupCategoryItem> CleanupCategories { get; } = new();
    public ObservableCollection<StorageDriveInfo> StorageDrives { get; } = new();
    public ObservableCollection<DeviceDriverInfo> DeviceDrivers { get; } = new();
    [ObservableProperty] private WindowsUpdateStatusInfo _windowsUpdateStatus = new();
    [ObservableProperty] private string _cleanupSummaryText = "Click 'Scan Cleanable Files' to inspect safe temporary & crash-dump locations. Personal files are never touched.";
    [ObservableProperty] private double _scannedRecoverableMb;
    [ObservableProperty] private bool _hasScannedCleanup;

    // Module 1A: Live Resource Monitor & Resource-Heavy App Detector
    [ObservableProperty] private SystemResourceSnapshot _resourceSnapshot = new();
    public ObservableCollection<ResourceHeavyAppItem> HeavyProcesses { get; } = new();
    [ObservableProperty] private bool _isResourceMonitorRunning;

    // Structured Optimization Report
    [ObservableProperty] private OptimizationReport? _latestReport;
    [ObservableProperty] private string _reportSummaryText = "Generate a detailed Optimization Report to inspect Original Configuration, Applied Changes, Final State, Unsupported Features, and Rollbacks.";

    [ObservableProperty] private DnsProviderPreset? _selectedDnsPreset;
    [ObservableProperty] private NetworkAdapterInfo? _selectedAdapter;
    [ObservableProperty] private bool _isAdmin;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private int _pendingChangesCount;
    [ObservableProperty] private bool _hasPendingChanges;
    [ObservableProperty] private string _applyChangesLabel = "Apply Changes";
    [ObservableProperty] private string _statusBanner = "Safe, reversible Windows optimizations. Windows Defender, Firewall, Update, and VBS are never disabled.";
    [ObservableProperty] private string _tcpDiagnosticsText = "Click 'Refresh' to capture read-only TCP/IP and adapter diagnostics.";

    public WindowsOptimizerViewModel(
        IWindowsOptimizerService optimizer,
        IElevationService elevation,
        LocalizationService localization,
        UiModeService uiMode,
        AppPaths paths)
    {
        _optimizer = optimizer;
        _elevation = elevation;
        _localization = localization;
        _uiMode = uiMode;
        _paths = paths;

        foreach (var preset in _optimizer.GetTrustedDnsPresets())
            DnsPresets.Add(preset);
        SelectedDnsPreset = DnsPresets.FirstOrDefault();

        _localization.LanguageChanged += _ =>
        {
            UpdatePendingSummary();
            StatusBanner = _localization.IsVietnamese
                ? "Các tối ưu Windows an toàn và có thể hoàn tác. Windows Defender, Tường lửa, Windows Update và VBS không bao giờ bị tắt."
                : "Safe, reversible Windows optimizations. Windows Defender, Firewall, Update, and VBS are never disabled.";
        };
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            IsAdmin = _optimizer.IsElevatedAdministrator();
            var items = await Task.Run(() => _optimizer.InspectSystemAsync());
            foreach (var old in OptimizationItems) old.PropertyChanged -= OnOptimizationItemPropertyChanged;
            OptimizationItems.Clear();
            foreach (var it in items)
            {
                // Strictly reflect verified Windows state on load (zero contradiction between toggle and badge)
                it.IsSelected = it.IsSupportedOnSystem && it.IsCurrentlyEnabled;
                it.PropertyChanged += OnOptimizationItemPropertyChanged;
                OptimizationItems.Add(it);
            }
            UpdatePendingSummary();

            if (_originalSnapshot.Count == 0)
            {
                foreach (var it in items)
                {
                    _originalSnapshot.Add(new OptimizationReportEntry
                    {
                        SettingId = it.Id,
                        SettingName = it.Name,
                        Category = it.Category.ToString(),
                        OriginalValue = it.CurrentStateSummary,
                        FinalValue = it.CurrentStateSummary,
                        Outcome = it.IsSupportedOnSystem ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Unsupported
                    });
                }
            }

            var powerTask = Task.Run(() => _optimizer.GetPowerStatusAsync());
            var diagTask = Task.Run(() => _optimizer.CaptureTcpIpDiagnosticsAsync());
            var resTask = Task.Run(() => _optimizer.CaptureResourceSnapshotAsync());
            var storage = await Task.Run(() => _optimizer.GetStorageDiagnostics());

            PowerStatus = await powerTask;
            SelectedLaptopPowerProfile = PowerStatus.HasBattery && !PowerStatus.IsOnAcPower
                ? LaptopPowerProfileType.Balanced
                : SelectedLaptopPowerProfile;

            var diag = await diagTask;
            ActiveAdapters.Clear();
            foreach (var a in diag.ActiveAdapters) ActiveAdapters.Add(a);
            SelectedAdapter = ActiveAdapters.FirstOrDefault();
            TcpDiagnosticsText = $"Active Power Plan: {diag.ActivePowerPlan}\nAdmin Mode: {(diag.IsElevatedAdmin ? "Yes" : "No (Standard User)")}\n\n{diag.RawNetshTcpGlobal}";

            ApplyResourceSnapshot(await resTask);

            StorageDrives.Clear();
            foreach (var d in storage) StorageDrives.Add(d);

            RefreshStartupApps();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnOptimizationItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OptimizationItem.IsSelected) or nameof(OptimizationItem.HasPendingChange))
            UpdatePendingSummary();
    }

    private void UpdatePendingSummary()
    {
        int pending = OptimizationItems.Count(i => i.HasPendingChange);
        PendingChangesCount = pending;
        HasPendingChanges = pending > 0;
        ApplyChangesLabel = _localization.IsVietnamese
            ? (pending > 0 ? $"Áp Dụng Thay Đổi ({pending})" : "Áp Dụng Thay Đổi")
            : (pending > 0 ? $"Apply Changes ({pending})" : "Apply Changes");
    }

    partial void OnSelectedProfileChanged(OptimizationProfileType value)
    {
        if (value != OptimizationProfileType.Custom && OptimizationItems.Count > 0)
            ApplyProfileSelection(value);
    }

    private void ApplyProfileSelection(OptimizationProfileType profile)
    {
        var ids = _optimizer.GetProfileOptimizationIds(profile).ToHashSet();
        foreach (var item in OptimizationItems)
        {
            if (!item.IsSupportedOnSystem)
            {
                item.IsSelected = false;
                continue;
            }
            item.IsSelected = ids.Contains(item.Id);
        }
        UpdatePendingSummary();
    }

    [RelayCommand]
    private void ShowItemDetails(OptimizationItem? item)
    {
        if (item is null) return;
        MessageBox.Show(item.TooltipDetails, item.Name, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    [RelayCommand]
    private async Task ApplyPendingChangesAsync()
    {
        var pending = OptimizationItems.Where(i => i.HasPendingChange).ToList();
        if (pending.Count == 0)
        {
            StatusBanner = _localization.IsVietnamese
                ? "Không có thay đổi nào đang chờ áp dụng. Hãy gạt công tắc để chọn thay đổi cần thực hiện."
                : "No pending changes staged. Toggle any supported option to stage changes.";
            return;
        }

        string preview = "Review staged Windows configuration changes (backed up automatically for rollback):\n\n" +
                         string.Join("\n", pending.Select(i => $"• {i.Name}: {i.PendingActionText}{(i.RequiresAdmin ? " [Admin UAC]" : "")}")) +
                         "\n\nProceed and verify actual Windows state?";

        if (MessageBox.Show(preview, "Confirm Apply Changes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        LastExecutionReport.Clear();
        try
        {
            foreach (var item in pending)
            {
                bool enableAction = item.IsSelected;
                OptimizationExecutionResult r;
                if (item.RequiresAdmin && !IsAdmin)
                {
                    var elev = await _elevation.ExecutePrivilegedOperationAsync(
                        enableAction ? "apply_optimization" : "restore_optimization",
                        new Dictionary<string, string> { ["id"] = item.Id });
                    r = new OptimizationExecutionResult { OptimizationId = item.Id, OptimizationName = item.Name, Outcome = elev.Outcome, Message = elev.Message };
                }
                else
                {
                    r = enableAction
                        ? await _optimizer.ApplySingleAsync(item.Id)
                        : await _optimizer.RestoreSingleAsync(item.Id);
                }

                LastExecutionReport.Add(r);
                if (enableAction)
                    RecordAppliedChange(item.Id, item.Name, item.Category.ToString(), item.CurrentStateSummary, "Staged Apply", r);
                else
                    _rollbackHistory.Add(new OptimizationReportEntry { SettingId = item.Id, SettingName = item.Name, Category = item.Category.ToString(), AppliedAction = "Staged Restore", Outcome = r.Outcome, Details = r.Message });
            }

            int okCount = LastExecutionReport.Count(r => r.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.RebootRequired);
            StatusBanner = $"Applied {okCount}/{LastExecutionReport.Count} staged change(s) and re-verified actual Windows state.";
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplySingleAsync(OptimizationItem? item)
    {
        if (item is null) return;
        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            if (item.RequiresAdmin && !IsAdmin)
            {
                var elevResp = await _elevation.ExecutePrivilegedOperationAsync(
                    "apply_optimization",
                    new Dictionary<string, string> { ["id"] = item.Id });
                res = new OptimizationExecutionResult
                {
                    OptimizationId = item.Id,
                    OptimizationName = item.Name,
                    Outcome = elevResp.Outcome,
                    Message = elevResp.Message
                };
            }
            else
            {
                res = await _optimizer.ApplySingleAsync(item.Id);
            }

            RecordAppliedChange(item.Id, item.Name, item.Category.ToString(), item.CurrentStateSummary, "Apply", res);
            LastExecutionReport.Insert(0, res);
            StatusBanner = $"{res.OptimizationName}: {res.Outcome} — {res.Message}";
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreSingleAsync(OptimizationItem? item)
    {
        if (item is null) return;
        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            if (item.RequiresAdmin && !IsAdmin)
            {
                var elevResp = await _elevation.ExecutePrivilegedOperationAsync(
                    "restore_optimization",
                    new Dictionary<string, string> { ["id"] = item.Id });
                res = new OptimizationExecutionResult
                {
                    OptimizationId = item.Id,
                    OptimizationName = item.Name,
                    Outcome = elevResp.Outcome,
                    Message = elevResp.Message
                };
            }
            else
            {
                res = await _optimizer.RestoreSingleAsync(item.Id);
            }

            _rollbackHistory.Add(new OptimizationReportEntry
            {
                SettingId = item.Id,
                SettingName = item.Name,
                Category = item.Category.ToString(),
                AppliedAction = "Restore",
                Outcome = res.Outcome,
                Details = res.Message
            });

            LastExecutionReport.Insert(0, res);
            StatusBanner = $"{res.OptimizationName}: {res.Outcome} — {res.Message}";
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task OneClickOptimizeAsync()
    {
        var profileIds = _optimizer.GetProfileOptimizationIds(SelectedProfile).ToHashSet();
        var targets = OptimizationItems
            .Where(i => i.IsSupportedOnSystem && profileIds.Contains(i.Id) && !i.IsCurrentlyEnabled)
            .ToList();
        if (targets.Count == 0)
        {
            StatusBanner = _localization.IsVietnamese
                ? $"Tất cả tối ưu an toàn trong hồ sơ '{SelectedProfile}' đã được áp dụng trên Windows."
                : $"All supported optimizations in the '{SelectedProfile}' profile are already applied on Windows.";
            return;
        }

        string preview = $"One-Click Optimize ({SelectedProfile} Profile) will back up and apply:\n\n" +
                         string.Join("\n", targets.Select(i => $"• {i.Name} ({(i.RequiresAdmin ? "Requires Admin" : "User-scope")})")) +
                         "\n\nNote: FPS or latency gains vary by hardware and are not guaranteed.\nProceed?";

        if (MessageBox.Show(preview, "Confirm One-Click Optimize", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        LastExecutionReport.Clear();
        try
        {
            foreach (var item in targets)
            {
                OptimizationExecutionResult r;
                if (item.RequiresAdmin && !IsAdmin)
                {
                    var elev = await _elevation.ExecutePrivilegedOperationAsync("apply_optimization", new Dictionary<string, string> { ["id"] = item.Id });
                    r = new OptimizationExecutionResult { OptimizationId = item.Id, OptimizationName = item.Name, Outcome = elev.Outcome, Message = elev.Message };
                }
                else
                {
                    r = await _optimizer.ApplySingleAsync(item.Id);
                }

                LastExecutionReport.Add(r);
                RecordAppliedChange(item.Id, item.Name, item.Category.ToString(), item.CurrentStateSummary, "One-Click Optimize", r);
            }

            int okCount = LastExecutionReport.Count(r => r.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.RebootRequired);
            StatusBanner = $"One-Click Optimize finished: {okCount}/{LastExecutionReport.Count} verified applied. Backups saved for Restore Defaults.";
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreDefaultsAsync()
    {
        if (MessageBox.Show("Restore all Windows settings previously modified by Gaming VPN Optimizer back to their backed-up original states?",
                "Confirm Restore Defaults", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        LastExecutionReport.Clear();
        try
        {
            var results = await _optimizer.RestoreAllBackedUpAsync();
            foreach (var r in results)
            {
                LastExecutionReport.Add(r);
                _rollbackHistory.Add(new OptimizationReportEntry
                {
                    SettingId = r.OptimizationId,
                    SettingName = r.OptimizationName,
                    AppliedAction = "Restore All",
                    Outcome = r.Outcome,
                    Details = r.Message
                });
            }

            StatusBanner = results.Count == 0
                ? "No backed-up changes found to restore."
                : $"Restored {results.Count} backed-up setting(s).";
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // MODULE 1B: LAPTOP POWER OPTIMIZATION COMMANDS
    // =========================================================================

    [RelayCommand]
    private async Task RefreshPowerStatusAsync()
    {
        PowerStatus = await Task.Run(() => _optimizer.GetPowerStatusAsync());
    }

    [RelayCommand]
    private async Task ApplyLaptopPowerProfileAsync()
    {
        PowerStatus = await Task.Run(() => _optimizer.GetPowerStatusAsync());

        if (SelectedLaptopPowerProfile == LaptopPowerProfileType.GamingPerformance &&
            PowerStatus.HasBattery && !PowerStatus.IsOnAcPower && !ExplicitBatteryConsent)
        {
            MessageBox.Show(
                "Your laptop is currently running on Battery.\n\n" +
                "Gaming Performance mode increases CPU power consumption, heat, fan noise, and battery drain.\n" +
                "By default, Balanced mode is used on battery. Tick the explicit battery consent checkbox if you intentionally want Gaming Performance while unplugged.",
                "Battery Protection Warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string confirmMsg = $"Apply Laptop Power Profile: '{SelectedLaptopPowerProfile}'?\n\n" +
                            $"Power Source: {PowerStatus.BatteryChargeState}\n" +
                            $"Current Plan: {PowerStatus.ActivePowerPlanName}\n" +
                            "Your previous power scheme GUID will be backed up for one-click restore.";
        if (MessageBox.Show(confirmMsg, "Confirm Power Profile Change", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var res = await _optimizer.ApplyLaptopPowerProfileAsync(SelectedLaptopPowerProfile, ExplicitBatteryConsent);
            LastExecutionReport.Insert(0, res);
            RecordAppliedChange("laptop_power_plan", res.OptimizationName, "Power", PowerStatus.ActivePowerPlanName, $"Power Profile: {SelectedLaptopPowerProfile}", res);
            StatusBanner = res.Message;
            PowerStatus = await Task.Run(() => _optimizer.GetPowerStatusAsync());
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestorePowerPlanAsync()
    {
        IsBusy = true;
        try
        {
            var res = await _optimizer.RestorePreviousPowerPlanAsync();
            LastExecutionReport.Insert(0, res);
            _rollbackHistory.Add(new OptimizationReportEntry
            {
                SettingId = "laptop_power_plan",
                SettingName = "Laptop Power Plan",
                Category = "Power",
                AppliedAction = "Restore Previous Plan",
                Outcome = res.Outcome,
                Details = res.Message
            });
            StatusBanner = res.Message;
            PowerStatus = await Task.Run(() => _optimizer.GetPowerStatusAsync());
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // MODULE 1C: 6-STEP SAFE CLEANUP, STORAGE, WINDOWS UPDATE & DRIVERS
    // =========================================================================

    [RelayCommand]
    private async Task ScanCleanupAsync()
    {
        IsBusy = true;
        try
        {
            var scan = await _optimizer.ScanSafeCleanupAsync();
            CleanupCategories.Clear();
            foreach (var c in scan.Categories) CleanupCategories.Add(c);
            ScannedRecoverableMb = scan.TotalRecoverableMb;
            HasScannedCleanup = true;
            CleanupSummaryText = $"Scan complete: {scan.Categories.Sum(c => c.FileCount)} cleanable file(s) (~{scan.TotalRecoverableMb:F2} MB) across safe Windows temp/cache folders. Select categories and click Execute Cleanup.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExecuteCleanupAsync()
    {
        var selected = CleanupCategories.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            CleanupSummaryText = "Select at least one cleanup category first.";
            return;
        }

        double estMb = selected.Sum(c => c.TotalMegabytes);
        string msg = "Confirm Safe System Cleanup:\n\n" +
                     string.Join("\n", selected.Select(c => $"• {c.Name}: {c.FileCount} file(s) (~{c.TotalMegabytes:F2} MB)")) +
                     $"\n\nEstimated recoverable space: ~{estMb:F2} MB.\n" +
                     "Downloads, Documents, Desktop, Browser profiles, and personal files are NEVER touched.\n\nProceed?";

        if (MessageBox.Show(msg, "Confirm System Cleanup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            bool needsAdmin = selected.Any(c => c.RequiresAdmin) && !IsAdmin;
            CleanupExecutionReport report;
            if (needsAdmin)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync(
                    "cleanup_categories",
                    new Dictionary<string, string> { ["categories"] = string.Join(",", selected.Select(s => s.Id)) });

                report = elev.Success && !string.IsNullOrWhiteSpace(elev.DetailsJson)
                    ? JsonSerializer.Deserialize<CleanupExecutionReport>(elev.DetailsJson) ?? new CleanupExecutionReport()
                    : await _optimizer.ExecuteSafeCleanupAsync(selected.Where(s => !s.RequiresAdmin).Select(s => s.Id));
            }
            else
            {
                report = await _optimizer.ExecuteSafeCleanupAsync(selected.Select(s => s.Id));
            }

            CleanupSummaryText = $"Cleanup complete: deleted {report.FilesDeleted} file(s), freed {report.MegabytesFreed:F2} MB ({report.FilesSkippedInUse} locked in-use skipped). " +
                                 string.Join(" | ", report.CategorySummaries);
            StatusBanner = CleanupSummaryText;
            await ScanCleanupAsync();
            StorageDrives.Clear();
            foreach (var d in _optimizer.GetStorageDiagnostics()) StorageDrives.Add(d);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task InspectSystemHealthAsync()
    {
        IsBusy = true;
        try
        {
            var updTask = _optimizer.GetWindowsUpdateStatusAsync();
            var drvTask = _optimizer.GetKeyDeviceDriversAsync();
            var drives = await Task.Run(() => _optimizer.GetStorageDiagnostics());

            StorageDrives.Clear();
            foreach (var d in drives) StorageDrives.Add(d);

            WindowsUpdateStatus = await updTask;

            var drivers = await drvTask;
            DeviceDrivers.Clear();
            foreach (var dr in drivers) DeviceDrivers.Add(dr);

            StatusBanner = $"Inspected {StorageDrives.Count} drive(s), Windows Update ({WindowsUpdateStatus.ServiceStatus}), and {DeviceDrivers.Count} key device driver(s).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // MODULE 1A: LIVE RESOURCE MONITOR
    // =========================================================================

    [RelayCommand]
    private async Task RefreshResourcesAsync()
    {
        var snap = await Task.Run(() => _optimizer.CaptureResourceSnapshotAsync());
        ApplyResourceSnapshot(snap);
    }

    [RelayCommand]
    private void ToggleResourceMonitor()
    {
        if (IsResourceMonitorRunning)
        {
            _resourceTimer?.Stop();
            _resourceTimer = null;
            IsResourceMonitorRunning = false;
            return;
        }

        _resourceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _resourceTimer.Tick += async (_, _) =>
        {
            try
            {
                var snap = await Task.Run(() => _optimizer.CaptureResourceSnapshotAsync());
                ApplyResourceSnapshot(snap);
            }
            catch { }
        };
        _resourceTimer.Start();
        IsResourceMonitorRunning = true;
        _ = RefreshResourcesAsync();
    }

    private void ApplyResourceSnapshot(SystemResourceSnapshot snap)
    {
        ResourceSnapshot = snap;
        HeavyProcesses.Clear();
        foreach (var p in snap.HeavyProcesses) HeavyProcesses.Add(p);
    }

    // =========================================================================
    // DNS, STARTUP & NETWORK RESET (EXISTING + ELEVATED HELPER ROUTING)
    // =========================================================================

    [RelayCommand]
    private async Task ApplyDnsPresetAsync()
    {
        if (SelectedAdapter is null || SelectedDnsPreset is null)
        {
            StatusBanner = "Select both a network adapter and a DNS provider preset.";
            return;
        }

        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            if (!IsAdmin)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("apply_dns", new Dictionary<string, string>
                {
                    ["adapter"] = SelectedAdapter.Name,
                    ["presetId"] = SelectedDnsPreset.Id,
                    ["presetName"] = SelectedDnsPreset.Name,
                    ["primary"] = SelectedDnsPreset.PrimaryIpv4,
                    ["secondary"] = SelectedDnsPreset.SecondaryIpv4
                });
                res = new OptimizationExecutionResult { OptimizationId = $"dns_{SelectedAdapter.Name}", OptimizationName = $"DNS ({SelectedAdapter.Name})", Outcome = elev.Outcome, Message = elev.Message };
            }
            else
            {
                res = await _optimizer.ApplyDnsPresetAsync(SelectedAdapter.Name, SelectedDnsPreset);
            }

            LastExecutionReport.Insert(0, res);
            RecordAppliedChange(res.OptimizationId, res.OptimizationName, "Network", "Previous DNS", $"Set DNS {SelectedDnsPreset.Name}", res);
            StatusBanner = res.Message;
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreDnsAsync()
    {
        if (SelectedAdapter is null) return;
        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            if (!IsAdmin)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("restore_dns", new Dictionary<string, string> { ["adapter"] = SelectedAdapter.Name });
                res = new OptimizationExecutionResult { OptimizationId = $"dns_{SelectedAdapter.Name}", OptimizationName = "Restore DNS", Outcome = elev.Outcome, Message = elev.Message };
            }
            else
            {
                res = await _optimizer.RestoreDnsAsync(SelectedAdapter.Name);
            }

            LastExecutionReport.Insert(0, res);
            StatusBanner = res.Message;
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RefreshStartupApps()
    {
        StartupApps.Clear();
        foreach (var app in _optimizer.GetUserStartupApps())
            StartupApps.Add(app);
    }

    [RelayCommand]
    private void ToggleStartupApp(StartupAppItem? app)
    {
        if (app is null) return;
        var res = _optimizer.SetUserStartupAppEnabled(app.Name, !app.IsEnabled);
        LastExecutionReport.Insert(0, res);
        RecordAppliedChange(res.OptimizationId, app.Name, "Startup", app.IsEnabled ? "Enabled" : "Paused", !app.IsEnabled ? "Enable" : "Pause", res);
        StatusBanner = res.Message;
        RefreshStartupApps();
    }

    [RelayCommand]
    private async Task ExecuteNetworkResetAsync()
    {
        if (MessageBox.Show(
                "WARNING: Network Reset runs 'netsh winsock reset' and 'netsh int ip reset'.\n" +
                "This resets Windows TCP/IP & Winsock stacks to defaults and requires a Windows restart.\n\nAre you sure you want to continue?",
                "Confirm Windows Network Reset",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            OptimizationExecutionResult res;
            if (!IsAdmin)
            {
                var elev = await _elevation.ExecutePrivilegedOperationAsync("network_reset", new Dictionary<string, string>());
                res = new OptimizationExecutionResult { OptimizationId = "network_reset", OptimizationName = "Windows Network Reset", Outcome = elev.Outcome, Message = elev.Message };
            }
            else
            {
                res = await _optimizer.ExecuteNetworkResetAsync();
            }

            LastExecutionReport.Insert(0, res);
            StatusBanner = res.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // STRUCTURED OPTIMIZATION REPORT & EXPORT
    // =========================================================================

    [RelayCommand]
    private async Task GenerateOptimizationReportAsync()
    {
        IsBusy = true;
        try
        {
            LatestReport = await _optimizer.GenerateOptimizationReportAsync(_originalSnapshot, _appliedHistory, _rollbackHistory);
            var sb = new StringBuilder();
            sb.AppendLine($"=== Gaming VPN Optimizer — System Optimization Report ({LatestReport.GeneratedAtUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss}) ===");
            sb.AppendLine($"OS: {LatestReport.HostOsVersion} | Admin: {LatestReport.IsElevatedAdmin}");
            sb.AppendLine($"Power: {LatestReport.PowerSourceSummary}");
            sb.AppendLine();
            sb.AppendLine($"[Original Configuration] ({LatestReport.OriginalConfiguration.Count} items)");
            foreach (var e in LatestReport.OriginalConfiguration)
                sb.AppendLine($"  - {e.SettingName}: {e.OriginalValue}");
            sb.AppendLine();
            sb.AppendLine($"[Applied Changes] ({LatestReport.AppliedChanges.Count} items)");
            foreach (var e in LatestReport.AppliedChanges)
                sb.AppendLine($"  - {e.SettingName} ({e.AppliedAction}): {e.Outcome} — {e.Details}");
            sb.AppendLine();
            sb.AppendLine($"[Final Configuration] ({LatestReport.FinalConfiguration.Count} items)");
            foreach (var e in LatestReport.FinalConfiguration)
                sb.AppendLine($"  - {e.SettingName}: {e.FinalValue} ({e.Details})");
            sb.AppendLine();
            sb.AppendLine($"[Failed / Elevation-Blocked Operations] ({LatestReport.FailedOperations.Count} items)");
            foreach (var e in LatestReport.FailedOperations)
                sb.AppendLine($"  - {e.SettingName}: {e.Outcome} — {e.Details}");
            sb.AppendLine();
            sb.AppendLine($"[Unsupported Features on This PC] ({LatestReport.UnsupportedFeatures.Count} items)");
            foreach (var e in LatestReport.UnsupportedFeatures)
                sb.AppendLine($"  - {e.SettingName}: {e.Details}");
            sb.AppendLine();
            sb.AppendLine($"[Rollback Results] ({LatestReport.RollbackResults.Count} items)");
            foreach (var e in LatestReport.RollbackResults)
                sb.AppendLine($"  - {e.SettingName}: {e.Outcome} — {e.Details}");

            ReportSummaryText = sb.ToString();
            StatusBanner = "Generated detailed Optimization Report.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportOptimizationReportAsync()
    {
        if (LatestReport is null)
            await GenerateOptimizationReportAsync();
        if (LatestReport is null) return;

        string reportFile = Path.Combine(_paths.LogsDirectory, $"optimization-report-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        string json = JsonSerializer.Serialize(LatestReport, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(reportFile, json);
        StatusBanner = $"Exported Optimization Report to: {reportFile}";
    }

    private void RecordAppliedChange(string id, string name, string category, string original, string action, OptimizationExecutionResult res)
    {
        _appliedHistory.Add(new OptimizationReportEntry
        {
            SettingId = id,
            SettingName = name,
            Category = category,
            OriginalValue = original,
            AppliedAction = action,
            Outcome = res.Outcome,
            Details = res.Message,
            TimestampUtc = DateTimeOffset.UtcNow
        });
    }
}
