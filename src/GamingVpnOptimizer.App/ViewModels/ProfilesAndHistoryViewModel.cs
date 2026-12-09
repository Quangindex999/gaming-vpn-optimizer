using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly ISessionHistoryRepository _repo;
    private readonly ISettingsStore _settingsStore;

    public ObservableCollection<ConnectionProfile> Profiles { get; } = new();
    public IReadOnlyList<ServerSelectionMode> SelectionModes { get; } = Enum.GetValues<ServerSelectionMode>();

    [ObservableProperty] private string? _activeProfileId;
    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private string _newDescription = string.Empty;
    [ObservableProperty] private ServerSelectionMode _newSelectionMode = ServerSelectionMode.AutoLowestPing;
    [ObservableProperty] private double _newMaxPingMs = 140;
    [ObservableProperty] private bool _newAutoReconnect = true;
    [ObservableProperty] private bool _newKillSwitch;
    [ObservableProperty] private bool _newRobloxMode = true;
    [ObservableProperty] private string _statusMessage = "Select a profile to apply its VPN, DNS, and Roblox Mode settings.";

    public ProfilesViewModel(ISessionHistoryRepository repo, ISettingsStore settingsStore)
    {
        _repo = repo;
        _settingsStore = settingsStore;
    }

    public async Task LoadAsync()
    {
        var settings = await _settingsStore.LoadAsync();
        ActiveProfileId = settings.ActiveProfileId;
        var list = await _repo.GetProfilesAsync();
        Profiles.Clear();
        foreach (var p in list) Profiles.Add(p);
    }

    [RelayCommand]
    private async Task ActivateProfileAsync(ConnectionProfile? profile)
    {
        if (profile is null) return;
        var s = await _settingsStore.LoadAsync();
        s.ActiveProfileId = profile.Id;
        s.SmartConnect.SelectionMode = profile.SelectionMode;
        s.SmartConnect.AutoSelectLowestPing = profile.SelectionMode == ServerSelectionMode.AutoLowestPing;
        s.SmartConnect.MaxAcceptablePingMs = profile.MaxAcceptablePingMs;
        s.AutoReconnect = profile.EnableAutoReconnect;
        s.KillSwitchEnabled = profile.EnableKillSwitch;
        s.RobloxModeEnabled = profile.EnableRobloxMode;
        s.CustomDnsPrimary = profile.CustomDnsPrimary;
        s.CustomDnsSecondary = profile.CustomDnsSecondary;
        await _settingsStore.SaveAsync(s);
        ActiveProfileId = profile.Id;
        StatusMessage = $"Activated profile '{profile.Name}'.";
    }

    [RelayCommand]
    private async Task CreateProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(NewName))
        {
            StatusMessage = "Enter a profile name first.";
            return;
        }

        var profile = new ConnectionProfile
        {
            Name = NewName.Trim(),
            Description = string.IsNullOrWhiteSpace(NewDescription) ? "Custom user connection profile." : NewDescription.Trim(),
            SelectionMode = NewSelectionMode,
            MaxAcceptablePingMs = NewMaxPingMs,
            EnableAutoReconnect = NewAutoReconnect,
            EnableKillSwitch = NewKillSwitch,
            EnableRobloxMode = NewRobloxMode,
            IsBuiltIn = false
        };

        await _repo.UpsertProfileAsync(profile);
        NewName = string.Empty;
        NewDescription = string.Empty;
        await LoadAsync();
        StatusMessage = $"Created custom profile '{profile.Name}'.";
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(ConnectionProfile? profile)
    {
        if (profile is null || profile.IsBuiltIn)
        {
            StatusMessage = "Built-in profiles cannot be deleted.";
            return;
        }
        await _repo.DeleteProfileAsync(profile.Id);
        await LoadAsync();
        StatusMessage = $"Deleted profile '{profile.Name}'.";
    }
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly ISessionHistoryRepository _repo;

    public ObservableCollection<ConnectionSession> ConnectionSessions { get; } = new();
    public ObservableCollection<RobloxSessionRecord> RobloxSessions { get; } = new();
    [ObservableProperty] private string _statusText = string.Empty;

    public HistoryViewModel(ISessionHistoryRepository repo)
    {
        _repo = repo;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        ConnectionSessions.Clear();
        foreach (var s in await _repo.GetConnectionSessionsAsync())
            ConnectionSessions.Add(s);

        RobloxSessions.Clear();
        foreach (var r in await _repo.GetRobloxSessionsAsync())
            RobloxSessions.Add(r);

        StatusText = $"Loaded {ConnectionSessions.Count} VPN session(s) and {RobloxSessions.Count} Roblox session(s).";
    }

    [RelayCommand]
    private async Task ClearConnectionHistoryAsync()
    {
        await _repo.ClearConnectionSessionsAsync();
        await LoadAsync();
        StatusText = "Cleared VPN connection history.";
    }
}

