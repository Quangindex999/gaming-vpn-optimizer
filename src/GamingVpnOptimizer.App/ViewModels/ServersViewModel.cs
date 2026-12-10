using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;

namespace GamingVpnOptimizer.App.ViewModels;

public sealed partial class ServersViewModel : ObservableObject
{
    private readonly IServerRepository _serverRepo;
    private readonly ISessionHistoryRepository _historyRepo;
    private readonly ISecretStore _secretStore;
    private readonly ISettingsStore _settingsStore;
    private readonly ISmartServerSelector _selector;
    private readonly IVpnEngine _vpnEngine;
    private readonly IVpnProviderAdapter _providerAdapter;
    private readonly LocalizationService _localization;

    private List<VpnServer> _allServers = new();

    public ObservableCollection<VpnServer> FilteredServers { get; } = new();
    public ObservableCollection<VpnServer> ComparisonServers { get; } = new();
    public ObservableCollection<ProviderConfig> Providers { get; } = new();

    public IReadOnlyList<string> RegionFilterOptions { get; } = new[]
    {
        "All Regions", "Priority Asia (VN/SG/TH/MY/HK/TW/JP/KR/PH)",
        "VN - Vietnam", "SG - Singapore", "TH - Thailand", "MY - Malaysia",
        "HK - Hong Kong", "TW - Taiwan", "JP - Japan", "KR - South Korea", "PH - Philippines"
    };

    public IReadOnlyList<ServerSortBy> SortOptions { get; } = Enum.GetValues<ServerSortBy>();

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedRegionFilter = "All Regions";
    [ObservableProperty] private ServerSortBy _selectedSort = ServerSortBy.LowestPing;
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private bool _isGridView;
    [ObservableProperty] private VpnServer? _selectedServer;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusBanner = "Import real WireGuard (.conf) or OpenVPN (.ovpn) server profiles, or sync from an official Provider API.";

    public Func<(VpnServer Server, string RawConfig, string? RawAuth)?>? RequestImportServerDialog { get; set; }
    public Func<(ProviderConfig Config, string? Token)?>? RequestAddProviderDialog { get; set; }

    public ServersViewModel(
        IServerRepository serverRepo,
        ISessionHistoryRepository historyRepo,
        ISecretStore secretStore,
        ISettingsStore settingsStore,
        ISmartServerSelector selector,
        IVpnEngine vpnEngine,
        IVpnProviderAdapter providerAdapter,
        LocalizationService localization)
    {
        _serverRepo = serverRepo;
        _historyRepo = historyRepo;
        _secretStore = secretStore;
        _settingsStore = settingsStore;
        _selector = selector;
        _vpnEngine = vpnEngine;
        _providerAdapter = providerAdapter;
        _localization = localization;

        _localization.LanguageChanged += _lang =>
        {
            StatusBanner = _localization.IsVietnamese
                ? "Nhập file cấu hình WireGuard (.conf) hoặc OpenVPN (.ovpn) thật, hoặc đồng bộ từ Provider API chính thức."
                : "Import real WireGuard (.conf) or OpenVPN (.ovpn) server profiles, or sync from an official Provider API.";
        };
    }

    public async Task LoadAsync()
    {
        _allServers = (await _serverRepo.GetAllAsync()).ToList();
        var providers = await _historyRepo.GetProvidersAsync();
        Providers.Clear();
        foreach (var p in providers) Providers.Add(p);
        ApplyFilterAndSort();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilterAndSort();
    partial void OnSelectedRegionFilterChanged(string value) => ApplyFilterAndSort();
    partial void OnSelectedSortChanged(ServerSortBy value) => ApplyFilterAndSort();
    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilterAndSort();

    private void ApplyFilterAndSort()
    {
        IEnumerable<VpnServer> query = _allServers;

        if (FavoritesOnly)
            query = query.Where(s => s.IsFavorite);

        if (SelectedRegionFilter.StartsWith("Priority Asia"))
            query = query.Where(s => s.IsPriorityAsiaRegion);
        else if (SelectedRegionFilter != "All Regions" && SelectedRegionFilter.Length >= 2)
        {
            string code = SelectedRegionFilter[..2];
            query = query.Where(s => s.CountryCode.Equals(code, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            query = query.Where(s =>
                s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Country.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.City.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.EndpointAddress.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var sorted = ServerScoringEngine.SortServers(query, SelectedSort).ToList();
        FilteredServers.Clear();
        foreach (var s in sorted) FilteredServers.Add(s);
    }

    [RelayCommand]
    private void ToggleViewMode() => IsGridView = !IsGridView;

    [RelayCommand]
    private async Task ImportServerAsync()
    {
        var result = RequestImportServerDialog?.Invoke();
        if (result is null) return;

        var (server, rawConfig, rawAuth) = result.Value;
        server.ConfigSecretKey = $"server_cfg_{server.Id}";
        _secretStore.SaveSecret(server.ConfigSecretKey, rawConfig);

        if (!string.IsNullOrWhiteSpace(rawAuth))
        {
            server.AuthSecretKey = $"server_auth_{server.Id}";
            _secretStore.SaveSecret(server.AuthSecretKey, rawAuth);
        }

        await _serverRepo.UpsertAsync(server);
        await LoadAsync();
        StatusBanner = $"Imported server '{server.Name}' ({server.Protocol}) securely into encrypted vault.";
    }

    [RelayCommand]
    private async Task AddProviderAsync()
    {
        var result = RequestAddProviderDialog?.Invoke();
        if (result is null) return;

        var (provider, token) = result.Value;
        if (!string.IsNullOrWhiteSpace(token))
        {
            provider.ApiTokenSecretKey = $"provider_tok_{provider.Id}";
            _secretStore.SaveSecret(provider.ApiTokenSecretKey, token);
        }

        await _historyRepo.UpsertProviderAsync(provider);
        await LoadAsync();
        StatusBanner = $"Added VPN Provider '{provider.Name}'. Click 'Sync Providers' to fetch servers.";
    }

    [RelayCommand]
    private async Task SyncProvidersAsync()
    {
        if (Providers.Count == 0)
        {
            StatusBanner = "No external VPN providers configured. Click 'Add Provider API' first.";
            return;
        }

        IsBusy = true;
        try
        {
            int totalSynced = 0;
            var messages = new List<string>();
            foreach (var p in Providers.Where(x => x.IsEnabled))
            {
                string? token = !string.IsNullOrWhiteSpace(p.ApiTokenSecretKey) ? _secretStore.GetSecret(p.ApiTokenSecretKey) : null;
                var (ok, servers, msg) = await _providerAdapter.SyncServersAsync(p, token);
                p.LastSyncedUtc = DateTimeOffset.UtcNow;
                p.LastSyncMessage = msg;
                await _historyRepo.UpsertProviderAsync(p);

                if (ok)
                {
                    foreach (var s in servers)
                        await _serverRepo.UpsertAsync(s);
                    totalSynced += servers.Count;
                }
                messages.Add($"{p.Name}: {msg}");
            }

            await LoadAsync();
            StatusBanner = $"Provider sync complete ({totalSynced} servers): {string.Join(" | ", messages)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestAllServersAsync()
    {
        if (_allServers.Count == 0)
        {
            StatusBanner = "No servers to test. Import a WireGuard or OpenVPN configuration first.";
            return;
        }

        IsBusy = true;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            var progress = new Progress<SmartConnectProgress>(p =>
            {
                StatusBanner = $"{p.Phase} ({p.TestedServers}/{p.TotalServers}) — {p.DetailMessage}";
            });

            await _selector.ScanAndRankServersAsync(_allServers, settings.SmartConnect, progress);
            await LoadAsync();
            StatusBanner = $"Live measurement completed for {_allServers.Count} server(s).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestSelectedServerAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        IsBusy = true;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            StatusBanner = $"Probing {server.Name} ({server.EndpointAddress}:{server.EndpointPort})...";
            await _selector.ScanAndRankServersAsync(new[] { server }, settings.SmartConnect);
            await LoadAsync();
            StatusBanner = $"{server.Name}: Median {server.LastMetrics?.MedianPingMs?.ToString("F1") ?? "Offline"} ms, Jitter {server.LastMetrics?.JitterMs?.ToString("F1") ?? "—"} ms, Loss {server.LastMetrics?.PacketLossPercent:F1}%";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ConnectToServerAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        IsBusy = true;
        try
        {
            StatusBanner = $"Connecting to {server.Name}...";
            var res = await _vpnEngine.ConnectSpecificServerAsync(server);
            StatusBanner = res.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        server.IsFavorite = !server.IsFavorite;
        await _serverRepo.SetFavoriteAsync(server.Id, server.IsFavorite);
        ApplyFilterAndSort();
    }

    [RelayCommand]
    private void ToggleCompare(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        var existing = ComparisonServers.FirstOrDefault(s => s.Id == server.Id);
        if (existing is not null)
            ComparisonServers.Remove(existing);
        else if (ComparisonServers.Count < 4)
            ComparisonServers.Add(server);
        else
            StatusBanner = "Comparison tray supports up to 4 servers simultaneously.";
    }

    [RelayCommand]
    private void ClearCompare() => ComparisonServers.Clear();

    [RelayCommand]
    private async Task DeleteServerAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        if (MessageBox.Show($"Delete server '{server.Name}' and securely wipe its stored configuration?", "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (!string.IsNullOrWhiteSpace(server.ConfigSecretKey)) _secretStore.DeleteSecret(server.ConfigSecretKey);
        if (!string.IsNullOrWhiteSpace(server.AuthSecretKey)) _secretStore.DeleteSecret(server.AuthSecretKey);
        await _serverRepo.DeleteAsync(server.Id);
        await LoadAsync();
        StatusBanner = $"Deleted '{server.Name}' and securely removed vault secrets.";
    }

    [RelayCommand]
    private async Task SetAsManualServerAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        var settings = await _settingsStore.LoadAsync();
        settings.SmartConnect.ManualSelectedServerId = server.Id;
        settings.SmartConnect.SelectionMode = ServerSelectionMode.Manual;
        settings.SmartConnect.AutoSelectLowestPing = false;
        await _settingsStore.SaveAsync(settings);
        StatusBanner = $"Manual Server Selection enabled: CONNECT will now use '{server.Name}'.";
    }
}

