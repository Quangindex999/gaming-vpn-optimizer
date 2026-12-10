using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class WindowsOptimizerViewModel : ObservableObject
{
    private readonly IWindowsOptimizerService _optimizer;
    private readonly LocalizationService _localization;

    public ObservableCollection<OptimizationItem> OptimizationItems { get; } = new();
    public ObservableCollection<OptimizationExecutionResult> LastExecutionReport { get; } = new();
    public ObservableCollection<DnsProviderPreset> DnsPresets { get; } = new();
    public ObservableCollection<NetworkAdapterInfo> ActiveAdapters { get; } = new();
    public ObservableCollection<StartupAppItem> StartupApps { get; } = new();

    public IReadOnlyList<OptimizationProfileType> Profiles { get; } = Enum.GetValues<OptimizationProfileType>();

    [ObservableProperty] private OptimizationProfileType _selectedProfile = OptimizationProfileType.Gaming;
    [ObservableProperty] private DnsProviderPreset? _selectedDnsPreset;
    [ObservableProperty] private NetworkAdapterInfo? _selectedAdapter;
    [ObservableProperty] private bool _isAdmin;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusBanner = "Safe, reversible Windows optimizations. Windows Defender, Firewall, Update, and VBS are never disabled.";
    [ObservableProperty] private string _tcpDiagnosticsText = "Click 'Inspect TCP/IP & Adapters' to capture read-only diagnostics.";

    public WindowsOptimizerViewModel(IWindowsOptimizerService optimizer, LocalizationService localization)
    {
        _optimizer = optimizer;
        _localization = localization;
        foreach (var preset in _optimizer.GetTrustedDnsPresets())
            DnsPresets.Add(preset);
        SelectedDnsPreset = DnsPresets.FirstOrDefault();

        _localization.LanguageChanged += _lang =>
        {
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
            OptimizationItems.Clear();
            foreach (var it in items) OptimizationItems.Add(it);
            ApplyProfileSelection(SelectedProfile);

            var diag = await Task.Run(() => _optimizer.CaptureTcpIpDiagnosticsAsync());
            ActiveAdapters.Clear();
            foreach (var a in diag.ActiveAdapters) ActiveAdapters.Add(a);
            SelectedAdapter = ActiveAdapters.FirstOrDefault();
            TcpDiagnosticsText = $"Active Power Plan: {diag.ActivePowerPlan}\nAdmin Mode: {(diag.IsElevatedAdmin ? "Yes" : "No (Standard User)")}\n\n{diag.RawNetshTcpGlobal}";

            RefreshStartupApps();
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedProfileChanged(OptimizationProfileType value)
    {
        if (value != OptimizationProfileType.Custom)
            ApplyProfileSelection(value);
    }

    private void ApplyProfileSelection(OptimizationProfileType profile)
    {
        var ids = _optimizer.GetProfileOptimizationIds(profile).ToHashSet();
        foreach (var item in OptimizationItems)
        {
            item.IsSelected = item.IsSupportedOnSystem && ids.Contains(item.Id);
        }
        // Trigger UI refresh
        var snapshot = OptimizationItems.ToList();
        OptimizationItems.Clear();
        foreach (var s in snapshot) OptimizationItems.Add(s);
    }

    [RelayCommand]
    private async Task ApplySingleAsync(OptimizationItem? item)
    {
        if (item is null) return;
        IsBusy = true;
        try
        {
            var res = await _optimizer.ApplySingleAsync(item.Id);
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
            var res = await _optimizer.RestoreSingleAsync(item.Id);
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
        var selected = OptimizationItems.Where(i => i.IsSelected && i.IsSupportedOnSystem).ToList();
        if (selected.Count == 0)
        {
            StatusBanner = "Select at least one supported optimization item first.";
            return;
        }

        string preview = "The following safe, reversible settings will be backed up and applied:\n\n" +
                         string.Join("\n", selected.Select(i => $"• {i.Name} ({(i.RequiresAdmin ? "Requires Admin" : "User-scope")})")) +
                         "\n\nProceed?";

        if (MessageBox.Show(preview, "Confirm One-Click Optimize", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        LastExecutionReport.Clear();
        try
        {
            var results = await _optimizer.ApplyBatchAsync(selected.Select(s => s.Id));
            foreach (var r in results) LastExecutionReport.Add(r);
            int okCount = results.Count(r => r.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.RebootRequired);
            StatusBanner = $"One-Click Optimize finished: {okCount}/{results.Count} applied successfully. Backups saved for Restore Defaults.";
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
            foreach (var r in results) LastExecutionReport.Add(r);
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
            var res = await _optimizer.ApplyDnsPresetAsync(SelectedAdapter.Name, SelectedDnsPreset);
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
    private async Task RestoreDnsAsync()
    {
        if (SelectedAdapter is null) return;
        IsBusy = true;
        try
        {
            var res = await _optimizer.RestoreDnsAsync(SelectedAdapter.Name);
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
            var res = await _optimizer.ExecuteNetworkResetAsync();
            LastExecutionReport.Insert(0, res);
            StatusBanner = res.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

