using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using Microsoft.Win32;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class RobloxModeViewModel : ObservableObject
{
    private readonly IRobloxMonitorService _monitor;
    private readonly IRobloxAccessibilityService _accessibility;
    private readonly IRegionDatabaseRepository _regionRepo;
    private readonly ISessionHistoryRepository _historyRepo;
    private readonly ISettingsStore _settingsStore;
    private readonly UiModeService _uiMode;

    public UiModeService UiMode => _uiMode;

    // Live Dashboard
    [ObservableProperty] private string _processStatusText = "Not Running";
    [ObservableProperty] private bool _isRobloxRunning;
    [ObservableProperty] private string _vpnStatusText = "Disconnected";
    [ObservableProperty] private string _vpnServerText = "—";
    [ObservableProperty] private string _publicIpText = "—";
    [ObservableProperty] private string _vpnLatencyText = "—";
    [ObservableProperty] private string _robloxDirectLatencyText = "Not available (no active Roblox game log endpoint)";
    [ObservableProperty] private string _packetLossText = "—";
    [ObservableProperty] private string _stabilityText = "Idle";
    [ObservableProperty] private string? _alertBanner;

    // Settings
    [ObservableProperty] private bool _robloxModeEnabled = true;
    [ObservableProperty] private bool _autoConnectOnLaunch;
    [ObservableProperty] private bool _autoDisconnectOnExit;
    [ObservableProperty] private double _pingAlertThresholdMs = 120;
    [ObservableProperty] private bool _readLocalLogs = true;

    // Experience Checker
    [ObservableProperty] private string _experienceInput = "2753915549";
    [ObservableProperty] private bool _isCheckingExperience;
    [ObservableProperty] private RobloxExperienceCheckResult? _experienceCheckResult;

    // Dynamic Region Database
    public ObservableCollection<RegionAccessibilityRecord> Regions { get; } = new();
    public ObservableCollection<RobloxSessionRecord> SessionHistory { get; } = new();
    public IReadOnlyList<RegionAccessStatus> RegionStatuses { get; } = Enum.GetValues<RegionAccessStatus>();

    [ObservableProperty] private string _editCountryCode = "HK";
    [ObservableProperty] private string _editCountryName = "Hong Kong";
    [ObservableProperty] private RegionAccessStatus _editStatus = RegionAccessStatus.Unverified;
    [ObservableProperty] private string _editSource = "Manual Verification";
    [ObservableProperty] private string _editNotes = string.Empty;
    [ObservableProperty] private string _syncFeedUrl = string.Empty;
    [ObservableProperty] private string _regionDbMessage = "Dynamic Region Accessibility Database (Hong Kong managed independently; no hardcoded restrictions).";
    [ObservableProperty] private RegionAccessibilityRecord? _selectedRegion;

    public RobloxModeViewModel(
        IRobloxMonitorService monitor,
        IRobloxAccessibilityService accessibility,
        IRegionDatabaseRepository regionRepo,
        ISessionHistoryRepository historyRepo,
        ISettingsStore settingsStore,
        UiModeService uiMode)
    {
        _monitor = monitor;
        _accessibility = accessibility;
        _regionRepo = regionRepo;
        _historyRepo = historyRepo;
        _settingsStore = settingsStore;
        _uiMode = uiMode;

        _monitor.StatusUpdated += OnMonitorUpdated;
    }

    public async Task LoadAsync()
    {
        var s = await _settingsStore.LoadAsync();
        RobloxModeEnabled = s.RobloxModeEnabled;
        AutoConnectOnLaunch = s.RobloxAutoConnectVpn;
        AutoDisconnectOnExit = s.RobloxAutoDisconnectVpn;
        PingAlertThresholdMs = s.RobloxPingAlertThresholdMs;
        ReadLocalLogs = s.ReadRobloxLocalLogsForDiagnostics;
        SyncFeedUrl = s.RegionDatabaseSyncUrl ?? string.Empty;

        await ReloadRegionsAsync();
        await ReloadHistoryAsync();
    }

    partial void OnSelectedRegionChanged(RegionAccessibilityRecord? value)
    {
        if (value is null) return;
        EditCountryCode = value.CountryCode;
        EditCountryName = value.CountryName;
        EditStatus = value.AccessibilityStatus;
        EditSource = value.VerificationSource;
        EditNotes = value.Notes;
    }

    private async Task ReloadRegionsAsync()
    {
        var list = await _regionRepo.GetAllAsync();
        Regions.Clear();
        foreach (var r in list) Regions.Add(r);
    }

    private async Task ReloadHistoryAsync()
    {
        var hist = await _historyRepo.GetRobloxSessionsAsync();
        SessionHistory.Clear();
        foreach (var h in hist) SessionHistory.Add(h);
    }

    [RelayCommand]
    private async Task SaveRobloxPreferencesAsync()
    {
        var s = await _settingsStore.LoadAsync();
        s.RobloxModeEnabled = RobloxModeEnabled;
        s.RobloxAutoConnectVpn = AutoConnectOnLaunch;
        s.RobloxAutoDisconnectVpn = AutoDisconnectOnExit;
        s.RobloxPingAlertThresholdMs = PingAlertThresholdMs;
        s.ReadRobloxLocalLogsForDiagnostics = ReadLocalLogs;
        s.RegionDatabaseSyncUrl = string.IsNullOrWhiteSpace(SyncFeedUrl) ? null : SyncFeedUrl.Trim();
        await _settingsStore.SaveAsync(s);
        RegionDbMessage = "Roblox Mode preferences saved.";
    }

    [RelayCommand]
    private async Task CheckExperienceAsync()
    {
        if (string.IsNullOrWhiteSpace(ExperienceInput)) return;
        IsCheckingExperience = true;
        try
        {
            ExperienceCheckResult = await _accessibility.CheckExperienceAsync(ExperienceInput);
        }
        finally
        {
            IsCheckingExperience = false;
        }
    }

    [RelayCommand]
    private async Task SaveRegionRecordAsync()
    {
        if (string.IsNullOrWhiteSpace(EditCountryCode) || string.IsNullOrWhiteSpace(EditCountryName))
        {
            RegionDbMessage = "Country Code and Country Name are required.";
            return;
        }

        await _regionRepo.UpsertAsync(new RegionAccessibilityRecord
        {
            CountryCode = EditCountryCode.Trim().ToUpperInvariant(),
            CountryName = EditCountryName.Trim(),
            AccessibilityStatus = EditStatus,
            LastCheckedUtc = DateTimeOffset.UtcNow,
            VerificationSource = string.IsNullOrWhiteSpace(EditSource) ? "Manual User Update" : EditSource.Trim(),
            Notes = EditNotes?.Trim() ?? string.Empty
        });

        await ReloadRegionsAsync();
        RegionDbMessage = $"Saved region record for {EditCountryCode.ToUpperInvariant()} ({EditCountryName}) as {EditStatus}.";
    }

    [RelayCommand]
    private async Task SyncRegionDbFromUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(SyncFeedUrl))
        {
            RegionDbMessage = "Enter a valid HTTPS JSON URL to sync external region data.";
            return;
        }

        var (ok, count, msg) = await _accessibility.SyncRegionDatabaseFromUrlAsync(SyncFeedUrl.Trim());
        RegionDbMessage = msg;
        if (ok) await ReloadRegionsAsync();
    }

    [RelayCommand]
    private async Task ExportRegionDbAsync()
    {
        var dlg = new SaveFileDialog { Filter = "JSON Files (*.json)|*.json", FileName = "roblox-region-accessibility.json" };
        if (dlg.ShowDialog() != true) return;

        string json = await _regionRepo.ExportJsonAsync();
        await File.WriteAllTextAsync(dlg.FileName, json);
        RegionDbMessage = $"Exported region database to {dlg.FileName}.";
    }

    [RelayCommand]
    private async Task ImportRegionDbAsync()
    {
        var dlg = new OpenFileDialog { Filter = "JSON Files (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;

        string json = await File.ReadAllTextAsync(dlg.FileName);
        int count = await _regionRepo.ImportJsonAsync(json);
        await ReloadRegionsAsync();
        RegionDbMessage = $"Imported/updated {count} region record(s) from {Path.GetFileName(dlg.FileName)}.";
    }

    private void OnMonitorUpdated(object? sender, RobloxRuntimeStatus s)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsRobloxRunning = s.IsRobloxRunning;
            ProcessStatusText = s.IsRobloxRunning ? $"Running ({s.ProcessName}, PID {s.ProcessId})" : "Not Running";
            VpnStatusText = s.VpnState.ToString();
            VpnServerText = s.CurrentVpnServerName ?? "—";
            PublicIpText = s.CurrentPublicIp ?? "—";
            VpnLatencyText = s.VpnEndpointLatencyMs.HasValue ? $"{s.VpnEndpointLatencyMs:F1} ms (VPN Endpoint)" : "—";
            RobloxDirectLatencyText = s.RobloxMeasuredLatencyMs.HasValue && s.DetectedRobloxEndpoint is not null
                ? $"{s.RobloxMeasuredLatencyMs:F1} ms (Measured to {s.DetectedRobloxEndpoint.ServerIp} from {s.DetectedRobloxEndpoint.SourceLogFile})"
                : "Unavailable (only measured when Roblox is running and local log exposes server IP)";
            PacketLossText = s.PacketLossPercent.HasValue ? $"{s.PacketLossPercent:F1}%" : "—";
            StabilityText = s.StabilityLabel;
            AlertBanner = s.AlertMessage;
        });
    }
}

