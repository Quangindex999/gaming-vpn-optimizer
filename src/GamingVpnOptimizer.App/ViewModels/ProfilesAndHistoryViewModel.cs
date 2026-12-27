using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class ProfileDisplayItem : ObservableObject
{
    public ConnectionProfile Profile { get; }
    [ObservableProperty] private bool _isActive;

    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string ShortPurpose => Profile.ShortPurpose;
    public string Description => Profile.Description;
    public ServerSelectionMode SelectionMode => Profile.SelectionMode;
    public double MaxAcceptablePingMs => Profile.MaxAcceptablePingMs;
    public bool EnableAutoReconnect => Profile.EnableAutoReconnect;
    public bool EnableKillSwitch => Profile.EnableKillSwitch;
    public bool EnableRobloxMode => Profile.EnableRobloxMode;
    public string DnsSummary => string.IsNullOrWhiteSpace(Profile.CustomDnsPrimary)
        ? "Default / VPN DNS"
        : string.IsNullOrWhiteSpace(Profile.CustomDnsSecondary)
            ? Profile.CustomDnsPrimary
            : $"{Profile.CustomDnsPrimary}, {Profile.CustomDnsSecondary}";
    public bool IsBuiltIn => Profile.IsBuiltIn;

    public ProfileDisplayItem(ConnectionProfile profile, bool isActive)
    {
        Profile = profile;
        _isActive = isActive;
    }
}

public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly ISessionHistoryRepository _repo;
    private readonly ISettingsStore _settingsStore;
    private readonly LocalizationService _localization;

    public ObservableCollection<ProfileDisplayItem> Profiles { get; } = new();
    public IReadOnlyList<ServerSelectionMode> SelectionModes { get; } = Enum.GetValues<ServerSelectionMode>();

    [ObservableProperty] private string? _activeProfileId;
    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private string _newDescription = string.Empty;
    [ObservableProperty] private ServerSelectionMode _newSelectionMode = ServerSelectionMode.AutoLowestPing;
    [ObservableProperty] private double _newMaxPingMs = 140;
    [ObservableProperty] private bool _newAutoReconnect = true;
    [ObservableProperty] private bool _newKillSwitch;
    [ObservableProperty] private bool _newRobloxMode = true;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public ProfilesViewModel(
        ISessionHistoryRepository repo,
        ISettingsStore settingsStore,
        LocalizationService localization)
    {
        _repo = repo;
        _settingsStore = settingsStore;
        _localization = localization;

        _settingsStore.SettingsSaved += s =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => SyncActiveState(s.ActiveProfileId));
        };
    }

    public async Task LoadAsync()
    {
        var settings = await _settingsStore.LoadAsync();
        ActiveProfileId = settings.ActiveProfileId;
        var list = await _repo.GetProfilesAsync();
        Profiles.Clear();
        foreach (var p in list)
            Profiles.Add(new ProfileDisplayItem(p, string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase)));
    }

    private void SyncActiveState(string? activeId)
    {
        ActiveProfileId = activeId;
        foreach (var item in Profiles)
            item.IsActive = string.Equals(item.Id, activeId, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private async Task ActivateProfileAsync(ProfileDisplayItem? item)
    {
        if (item is null) return;
        var profile = item.Profile;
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
        SyncActiveState(profile.Id);
        StatusMessage = _localization.IsVietnamese
            ? $"Đã kích hoạt hồ sơ '{profile.Name}'."
            : $"Activated profile '{profile.Name}'.";
    }

    [RelayCommand]
    private async Task CreateProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(NewName))
        {
            StatusMessage = _localization.IsVietnamese ? "Vui lòng nhập tên hồ sơ trước." : "Enter a profile name first.";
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
        StatusMessage = _localization.IsVietnamese
            ? $"Đã tạo hồ sơ tùy chỉnh '{profile.Name}'."
            : $"Created custom profile '{profile.Name}'.";
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(ProfileDisplayItem? item)
    {
        if (item is null || item.IsBuiltIn)
        {
            StatusMessage = _localization.IsVietnamese ? "Không thể xóa hồ sơ mặc định." : "Built-in profiles cannot be deleted.";
            return;
        }

        var confirm = MessageBox.Show(
            _localization.IsVietnamese
                ? $"Xóa hồ sơ tùy chỉnh '{item.Name}'?"
                : $"Delete custom profile '{item.Name}'?",
            _localization.IsVietnamese ? "Xác Nhận Xóa Hồ Sơ" : "Confirm Delete Profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await _repo.DeleteProfileAsync(item.Id);
        await LoadAsync();
        StatusMessage = _localization.IsVietnamese
            ? $"Đã xóa hồ sơ '{item.Name}'."
            : $"Deleted profile '{item.Name}'.";
    }
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private const int PageSize = 25;

    private readonly ISessionHistoryRepository _repo;
    private readonly IVpnEngine _vpnEngine;
    private readonly LocalizationService _localization;

    private List<ConnectionSession> _allVpnSessions = new();

    public ObservableCollection<ConnectionSession> ConnectionSessions { get; } = new();
    public ObservableCollection<RobloxSessionRecord> RobloxSessions { get; } = new();
    public IReadOnlyList<string> StatusFilterOptions { get; } = new[] { "All", "Active", "Disconnected", "Interrupted", "Failed" };

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedStatusFilter = "All";
    [ObservableProperty] private ConnectionSession? _selectedSession;
    [ObservableProperty] private int _currentPage = 1;
    [ObservableProperty] private int _totalPages = 1;
    [ObservableProperty] private string _paginationSummary = "1 / 1";
    [ObservableProperty] private bool _canGoPrevious;
    [ObservableProperty] private bool _canGoNext;
    [ObservableProperty] private string _statusText = string.Empty;

    public HistoryViewModel(
        ISessionHistoryRepository repo,
        IVpnEngine vpnEngine,
        LocalizationService localization)
    {
        _repo = repo;
        _vpnEngine = vpnEngine;
        _localization = localization;

        _localization.LanguageChanged += _ => UpdateSummaryText();
    }

    partial void OnSearchQueryChanged(string value)
    {
        CurrentPage = 1;
        ApplyFilterAndPagination();
    }

    partial void OnSelectedStatusFilterChanged(string value)
    {
        CurrentPage = 1;
        ApplyFilterAndPagination();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        // Audit session lifecycle: reconcile any stale 'Active' rows left over from app termination without fabricating end times
        await _repo.ReconcileStaleActiveSessionsAsync(_vpnEngine.ActiveSessionId);

        _allVpnSessions = (await _repo.GetConnectionSessionsAsync(500)).ToList();

        RobloxSessions.Clear();
        foreach (var r in await _repo.GetRobloxSessionsAsync(200))
            RobloxSessions.Add(r);

        CurrentPage = 1;
        ApplyFilterAndPagination();
        UpdateSummaryText();
    }

    private void ApplyFilterAndPagination()
    {
        string q = (SearchQuery ?? string.Empty).Trim();
        IEnumerable<ConnectionSession> query = _allVpnSessions;

        if (!string.IsNullOrEmpty(q))
        {
            query = query.Where(s =>
                s.ServerName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Country.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Protocol.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (s.AssignedPublicIp?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (!string.Equals(SelectedStatusFilter, "All", StringComparison.OrdinalIgnoreCase) &&
            Enum.TryParse<SessionLifecycleStatus>(SelectedStatusFilter, out var filterStatus))
        {
            query = query.Where(s => s.LifecycleStatus == filterStatus);
        }

        var filtered = query.ToList();
        TotalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)PageSize));
        CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);
        CanGoPrevious = CurrentPage > 1;
        CanGoNext = CurrentPage < TotalPages;
        PaginationSummary = _localization.IsVietnamese
            ? $"Trang {CurrentPage} / {TotalPages} ({filtered.Count})"
            : $"Page {CurrentPage} / {TotalPages} ({filtered.Count})";

        ConnectionSessions.Clear();
        foreach (var item in filtered.Skip((CurrentPage - 1) * PageSize).Take(PageSize))
            ConnectionSessions.Add(item);

        if (SelectedSession is null || !ConnectionSessions.Contains(SelectedSession))
            SelectedSession = ConnectionSessions.FirstOrDefault();
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (CurrentPage <= 1) return;
        CurrentPage--;
        ApplyFilterAndPagination();
    }

    [RelayCommand]
    private void NextPage()
    {
        if (CurrentPage >= TotalPages) return;
        CurrentPage++;
        ApplyFilterAndPagination();
    }

    [RelayCommand]
    private async Task ClearConnectionHistoryAsync()
    {
        if (_allVpnSessions.Count == 0)
            return;

        bool vi = _localization.IsVietnamese;
        var confirm = MessageBox.Show(
            vi
                ? $"Bạn có chắc muốn xóa toàn bộ {_allVpnSessions.Count} bản ghi lịch sử kết nối VPN? Thao tác này không thể hoàn tác."
                : $"Are you sure you want to delete all {_allVpnSessions.Count} VPN connection history record(s)? This cannot be undone.",
            vi ? "Xác Nhận Xóa Lịch Sử" : "Confirm Delete History",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        await _repo.ClearConnectionSessionsAsync();
        await LoadAsync();
        StatusText = vi ? "Đã xóa lịch sử kết nối VPN." : "Cleared VPN connection history.";
    }

    private void UpdateSummaryText()
    {
        StatusText = _localization.IsVietnamese
            ? $"{_allVpnSessions.Count} phiên VPN · {RobloxSessions.Count} phiên Roblox"
            : $"{_allVpnSessions.Count} VPN session(s) · {RobloxSessions.Count} Roblox session(s)";
    }
}
