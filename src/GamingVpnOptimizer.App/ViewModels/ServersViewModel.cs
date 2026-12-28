using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using GamingVpnOptimizer.VpnCore;
using Microsoft.Win32;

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
    private readonly IConfigurationImportManager _importManager;
    private readonly IWireGuardEngineManager _wireGuardManager;
    private readonly IWorkloadScheduler _scheduler;
    private readonly AdaptiveRuntimeController _adaptiveController;
    private readonly UiModeService _uiMode;
    private readonly LocalizationService _localization;

    public UiModeService UiMode => _uiMode;

    private List<VpnServer> _allServers = new();
    private bool _suppressWatcherSettingsSave;

    public ObservableCollection<VpnServer> FilteredServers { get; } = new();
    public ObservableCollection<VpnServer> ComparisonServers { get; } = new();
    public ObservableCollection<ProviderConfig> Providers { get; } = new();
    public ObservableCollection<ParsedConfigCandidate> PendingDetectedConfigs { get; } = new();
    public ObservableCollection<string> MonitoredFolders { get; } = new();
    public ObservableCollection<string> AvailableDrives { get; } = new();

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
    [ObservableProperty] private string _statusBanner = "Download Proton VPN WireGuard/OpenVPN configs or import local .conf/.ovpn files into encrypted vault.";

    // Section 8: Provider Management Summary & Maintenance Toggle
    [ObservableProperty] private ProviderDashboardSummary _protonSummary = new();
    [ObservableProperty] private bool _isManagePanelExpanded;
    [ObservableProperty] private bool _isOnboardingGuideExpanded;
    [ObservableProperty] private bool _isMoreMenuOpen;
    [ObservableProperty] private bool _isScanMenuOpen;
    [ObservableProperty] private string _watchedDownloadsFolder = string.Empty;
    [ObservableProperty] private string? _selectedMonitoredFolder;
    [ObservableProperty] private string? _selectedDriveToScan;
    [ObservableProperty] private bool _monitorDownloadsForVpnConfigs = true;
    [ObservableProperty] private bool _autoImportDetectedConfigs;
    [ObservableProperty] private ParsedConfigCandidate? _selectedPendingCandidate;

    // Automatic WireGuard Engine Management
    [ObservableProperty] private WireGuardEngineStatus _wireGuardStatus = new();
    [ObservableProperty] private bool _isWireGuardDownloading;
    [ObservableProperty] private double _wireGuardDownloadProgress;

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
        IConfigurationImportManager importManager,
        IWireGuardEngineManager wireGuardManager,
        IWorkloadScheduler scheduler,
        AdaptiveRuntimeController adaptiveController,
        UiModeService uiMode,
        LocalizationService localization)
    {
        _serverRepo = serverRepo;
        _historyRepo = historyRepo;
        _secretStore = secretStore;
        _settingsStore = settingsStore;
        _selector = selector;
        _vpnEngine = vpnEngine;
        _providerAdapter = providerAdapter;
        _importManager = importManager;
        _wireGuardManager = wireGuardManager;
        _scheduler = scheduler;
        _adaptiveController = adaptiveController;
        _uiMode = uiMode;
        _localization = localization;

        _vpnEngine.StatusChanged += (_, st) =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                ProtonSummary.ConnectionStatus = st.State == ConnectionState.Connected && st.ActiveServer is not null
                    ? $"Connected ({st.ActiveServer.Name})"
                    : st.State.ToString();
                OnPropertyChanged(nameof(ProtonSummary));
            });
        };

        _importManager.NewConfigurationDetected += OnNewConfigDetected;

        _localization.LanguageChanged += _ =>
        {
            if (!IsBusy)
            {
                StatusBanner = _localization.IsVietnamese
                    ? "Tải cấu hình Proton VPN (.conf / .ovpn) từ trang chính thức hoặc quét thư mục Downloads để tự động kiểm tra và nhập an toàn."
                    : "Download Proton VPN WireGuard/OpenVPN configs from the official portal or scan Downloads for automatic validated import.";
            }
        };
    }

    public async Task LoadAsync()
    {
        _allServers = (await _serverRepo.GetAllAsync()).ToList();
        var providers = await _historyRepo.GetProvidersAsync();
        Providers.Clear();
        foreach (var p in providers) Providers.Add(p);

        var settings = await _settingsStore.LoadAsync();
        _suppressWatcherSettingsSave = true;
        WatchedDownloadsFolder = string.IsNullOrWhiteSpace(settings.WatchedDownloadsFolder)
            ? ConfigurationImportManager.GetDefaultDownloadsFolder()
            : settings.WatchedDownloadsFolder;
        MonitorDownloadsForVpnConfigs = settings.MonitorDownloadsForVpnConfigs;
        AutoImportDetectedConfigs = settings.AutoImportDetectedConfigs;

        MonitoredFolders.Clear();
        var configuredFolders = settings.MonitoredConfigFolders
            .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (configuredFolders.Count == 0 && Directory.Exists(WatchedDownloadsFolder))
            configuredFolders.Add(WatchedDownloadsFolder);
        foreach (string dir in configuredFolders) MonitoredFolders.Add(dir);
        SelectedMonitoredFolder = MonitoredFolders.FirstOrDefault();

        AvailableDrives.Clear();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
            AvailableDrives.Add(drive.Name);
        SelectedDriveToScan ??= AvailableDrives.FirstOrDefault();
        _suppressWatcherSettingsSave = false;

        if (MonitorDownloadsForVpnConfigs && MonitoredFolders.Count > 0)
            _importManager.StartWatchingFolders(MonitoredFolders);
        else
            _importManager.StopWatching();

        ApplyFilterAndSort();
        await RefreshProviderAndWireGuardSummaryAsync(settings);
    }

    private async Task RefreshProviderAndWireGuardSummaryAsync(AppSettings? settings = null)
    {
        settings ??= await _settingsStore.LoadAsync();

        var validations = await _importManager.ValidateAllStoredServersAsync();
        int invalidCount = validations.Count(v => !v.IsValid);
        int validCount = validations.Count(v => v.IsValid);
        int reachableCount = _allServers.Count(s => s.LastMetrics?.IsReachable == true);

        var protonServers = _allServers.Where(s => s.ProviderName.Contains("Proton", StringComparison.OrdinalIgnoreCase)).ToList();
        var activePool = protonServers.Count > 0 ? protonServers : _allServers;

        var protos = activePool.Select(s => s.Protocol.ToString()).Distinct().ToList();
        DateTimeOffset? lastImport = _allServers.Count > 0 ? _allServers.Max(s => s.CreatedUtc) : null;

        string healthText = _allServers.Count == 0
            ? "No configurations imported yet"
            : invalidCount > 0
                ? $"Needs attention: {invalidCount} config(s) require replacement ({validCount} valid)"
                : $"{validCount}/{_allServers.Count} valid ({reachableCount} endpoint-reachable)";

        var vpnState = _vpnEngine.CurrentStatus;
        ProtonSummary = new ProviderDashboardSummary
        {
            ProviderId = "proton-vpn",
            ProviderName = "Proton VPN (Assisted Import)",
            IntegrationMode = ProviderIntegrationMode.AssistedImport,
            OfficialPortalUrl = ProtonVpnProviderAdapter.OfficialPortal,
            ConnectionStatus = vpnState.State == ConnectionState.Connected && vpnState.ActiveServer is not null
                ? $"Connected ({vpnState.ActiveServer.Name})"
                : vpnState.State.ToString(),
            ImportedServerCount = _allServers.Count,
            EnabledServerCount = _allServers.Count(s => s.IsEnabled),
            AvailableProtocols = protos.Count > 0 ? string.Join(", ", protos) : "WireGuard, OpenVPN",
            LastImportUtc = lastImport,
            ConfigurationHealth = healthText
        };

        WireGuardStatus = await _wireGuardManager.InspectInstallationAsync(settings);
    }

    private void OnNewConfigDetected(ParsedConfigCandidate candidate)
    {
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            // Optional Auto-Import mode (only when user explicitly opted in, NEVER overwrites duplicates!)
            if (AutoImportDetectedConfigs && candidate.IsValid && !candidate.IsDuplicate)
            {
                var res = await _importManager.ImportCandidateAsync(candidate, allowReplaceDuplicate: false, runConnectivityCheck: true);
                if (res.Outcome == ConfigImportOutcome.Imported)
                {
                    await LoadAsync();
                    StatusBanner = $"Auto-imported new config: {res.Message}";
                    return;
                }
            }

            // Otherwise show non-intrusive preview banner so user can review and confirm
            var existing = PendingDetectedConfigs.FirstOrDefault(p => p.SourceFilePath.Equals(candidate.SourceFilePath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                PendingDetectedConfigs.Remove(existing);

            PendingDetectedConfigs.Insert(0, candidate);
            SelectedPendingCandidate = candidate;
            StatusBanner = candidate.IsValid
                ? $"Detected new {candidate.DetectedProviderName} configuration '{candidate.FileName}' ({candidate.EndpointAddress}:{candidate.EndpointPort}). Review preview below to import."
                : $"Detected invalid VPN file '{candidate.FileName}': {candidate.ValidationError}";
        });
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilterAndSort();
    partial void OnSelectedRegionFilterChanged(string value) => ApplyFilterAndSort();
    partial void OnSelectedSortChanged(ServerSortBy value) => ApplyFilterAndSort();
    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilterAndSort();

    partial void OnMonitorDownloadsForVpnConfigsChanged(bool value)
    {
        if (_suppressWatcherSettingsSave) return;
        _ = PersistWatcherSettingsAsync();
    }

    partial void OnAutoImportDetectedConfigsChanged(bool value)
    {
        if (_suppressWatcherSettingsSave) return;
        _ = PersistWatcherSettingsAsync();
    }

    private async Task PersistWatcherSettingsAsync()
    {
        var s = await _settingsStore.LoadAsync();
        s.WatchedDownloadsFolder = MonitoredFolders.FirstOrDefault() ?? WatchedDownloadsFolder;
        s.MonitoredConfigFolders = MonitoredFolders.ToList();
        s.MonitorDownloadsForVpnConfigs = MonitorDownloadsForVpnConfigs;
        s.AutoImportDetectedConfigs = AutoImportDetectedConfigs;
        await _settingsStore.SaveAsync(s);

        if (MonitorDownloadsForVpnConfigs && MonitoredFolders.Count > 0)
        {
            _importManager.StartWatchingFolders(MonitoredFolders);
            StatusBanner = $"Monitoring {MonitoredFolders.Count} folder(s) for new .conf / .ovpn configurations (originals are never deleted).";
        }
        else
        {
            _importManager.StopWatching();
            StatusBanner = "Automatic folder monitoring paused.";
        }
    }

    [RelayCommand]
    private async Task AddMonitoredFolderAsync()
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Add a folder (on any drive) to monitor for WireGuard (.conf) and OpenVPN (.ovpn) files",
            SelectedPath = ConfigurationImportManager.GetDefaultDownloadsFolder()
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        if (!ConfigurationImportManager.IsSafeDirectoryToScan(dlg.SelectedPath))
        {
            StatusBanner = "System directories, Program Files, and other user accounts cannot be monitored for security reasons.";
            return;
        }

        if (!MonitoredFolders.Contains(dlg.SelectedPath, StringComparer.OrdinalIgnoreCase))
        {
            MonitoredFolders.Add(dlg.SelectedPath);
            SelectedMonitoredFolder = dlg.SelectedPath;
            await PersistWatcherSettingsAsync();
        }
    }

    [RelayCommand]
    private async Task AddSuggestedCommonFoldersAsync()
    {
        int added = 0;
        foreach (string dir in ConfigurationImportManager.GetDefaultSuggestedFolders())
        {
            if (!MonitoredFolders.Contains(dir, StringComparer.OrdinalIgnoreCase))
            {
                MonitoredFolders.Add(dir);
                added++;
            }
        }
        if (added > 0)
            await PersistWatcherSettingsAsync();
        else
            StatusBanner = "Downloads, Desktop, and Documents are already in your monitored folders list.";
    }

    [RelayCommand]
    private async Task RemoveMonitoredFolderAsync(string? folder)
    {
        string? target = folder ?? SelectedMonitoredFolder;
        if (string.IsNullOrWhiteSpace(target)) return;
        MonitoredFolders.Remove(target);
        SelectedMonitoredFolder = MonitoredFolders.FirstOrDefault();
        await PersistWatcherSettingsAsync();
    }

    [RelayCommand]
    private async Task ScanCommonUserFoldersAsync()
    {
        IsScanMenuOpen = false;
        IsBusy = true;
        try
        {
            var found = await _importManager.ScanCommonUserFoldersAsync();
            PopulateDetectedCandidates(found, "Common User Folders (Downloads, Desktop, Documents)");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ScanSelectedFolderAsync()
    {
        IsScanMenuOpen = false;
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select any user folder to scan for .conf and .ovpn VPN configuration files",
            SelectedPath = MonitoredFolders.FirstOrDefault() ?? ConfigurationImportManager.GetDefaultDownloadsFolder()
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        IsBusy = true;
        try
        {
            var found = await _importManager.ScanFoldersAsync(new[] { dlg.SelectedPath }, recursive: true, maxFiles: 200);
            PopulateDetectedCandidates(found, dlg.SelectedPath);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ScanSelectedDriveAsync()
    {
        IsScanMenuOpen = false;
        string? drive = SelectedDriveToScan ?? AvailableDrives.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(drive))
        {
            StatusBanner = "No ready local drive selected.";
            return;
        }

        var confirm = MessageBox.Show(
            $"Scan drive '{drive}' for WireGuard (.conf) and OpenVPN (.ovpn) files?\n\n" +
            "• Runs once on explicit request only (never continuously).\n" +
            "• Automatically skips Windows, Program Files, ProgramData, AppData, and other user accounts.\n" +
            "• Never modifies or executes any files.",
            "Confirm Safe Drive Scan",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        StatusBanner = $"Safely scanning drive {drive} for .conf / .ovpn configurations...";
        try
        {
            var found = await Task.Run(() => _importManager.ScanDriveSafelyAsync(drive));
            PopulateDetectedCandidates(found, $"Drive {drive}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task HandleDroppedPathsAsync(string[] droppedPaths)
    {
        if (droppedPaths is null || droppedPaths.Length == 0) return;
        IsBusy = true;
        try
        {
            var collected = new List<ParsedConfigCandidate>();
            foreach (string path in droppedPaths)
            {
                if (Directory.Exists(path))
                {
                    var folderItems = await _importManager.ScanFoldersAsync(new[] { path }, recursive: false, maxFiles: 100);
                    collected.AddRange(folderItems);
                }
                else if (File.Exists(path) &&
                         (path.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) ||
                          path.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase)))
                {
                    collected.Add(await _importManager.InspectFileAsync(path));
                }
            }

            if (collected.Count == 0)
            {
                StatusBanner = "Drop valid WireGuard (.conf), OpenVPN (.ovpn) files, or a folder containing them.";
                return;
            }

            PopulateDetectedCandidates(collected, "Drag & Drop");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void PopulateDetectedCandidates(IReadOnlyList<ParsedConfigCandidate> found, string sourceLabel)
    {
        PendingDetectedConfigs.Clear();
        foreach (var c in found)
            PendingDetectedConfigs.Add(c);

        SelectedPendingCandidate = PendingDetectedConfigs.FirstOrDefault(c => c.IsValid && !c.IsDuplicate)
                                   ?? PendingDetectedConfigs.FirstOrDefault();

        int validNew = found.Count(c => c.IsValid && !c.IsDuplicate);
        int dups = found.Count(c => c.IsDuplicate);
        int invalid = found.Count(c => !c.IsValid);
        StatusBanner = found.Count == 0
            ? $"No .conf or .ovpn files found in {sourceLabel}."
            : $"Scanned {sourceLabel}: {validNew} new valid, {dups} duplicate(s), {invalid} invalid. Review preview below to import.";
    }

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
                s.ProviderName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.EndpointAddress.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var sorted = ServerScoringEngine.SortServers(query, SelectedSort).ToList();
        FilteredServers.Clear();
        foreach (var s in sorted) FilteredServers.Add(s);
    }

    // =========================================================================
    // PROTON VPN ASSISTED IMPORT & DOWNLOADS MANAGER COMMANDS
    // =========================================================================

    [RelayCommand]
    private void DownloadFromProtonPortal()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ProtonVpnProviderAdapter.OfficialPortal,
                UseShellExecute = true
            });
            StatusBanner = "Opened official Proton VPN Downloads portal in your browser. Download WireGuard (.conf) or OpenVPN (.ovpn) files — Gaming VPN Optimizer will detect them automatically without ever asking for your Proton password.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Unable to open browser: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ScanDownloadsFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(WatchedDownloadsFolder) || !Directory.Exists(WatchedDownloadsFolder))
        {
            StatusBanner = "Selected Downloads folder does not exist. Choose a valid folder first.";
            return;
        }

        IsBusy = true;
        try
        {
            var found = await _importManager.ScanFolderAsync(WatchedDownloadsFolder);
            PendingDetectedConfigs.Clear();
            foreach (var c in found)
                PendingDetectedConfigs.Add(c);

            SelectedPendingCandidate = PendingDetectedConfigs.FirstOrDefault(c => c.IsValid && !c.IsDuplicate)
                                       ?? PendingDetectedConfigs.FirstOrDefault();

            int validNew = found.Count(c => c.IsValid && !c.IsDuplicate);
            int dups = found.Count(c => c.IsDuplicate);
            int invalid = found.Count(c => !c.IsValid);
            StatusBanner = found.Count == 0
                ? $"No .conf or .ovpn files found in '{WatchedDownloadsFolder}'."
                : $"Scanned Downloads: {validNew} new valid, {dups} duplicate(s), {invalid} invalid. Review preview below to import.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportFolderAsync()
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select a folder containing WireGuard (.conf) or OpenVPN (.ovpn) configuration files",
            SelectedPath = Directory.Exists(WatchedDownloadsFolder) ? WatchedDownloadsFolder : ConfigurationImportManager.GetDefaultDownloadsFolder()
        };

        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        IsBusy = true;
        try
        {
            var candidates = await _importManager.ScanFolderAsync(dlg.SelectedPath);
            int validNew = candidates.Count(c => c.IsValid && !c.IsDuplicate);
            int dups = candidates.Count(c => c.IsDuplicate);
            int invalid = candidates.Count(c => !c.IsValid);

            if (candidates.Count == 0)
            {
                StatusBanner = $"No .conf or .ovpn files found in '{dlg.SelectedPath}'.";
                return;
            }

            var confirm = MessageBox.Show(
                $"Folder: {dlg.SelectedPath}\n\nFound:\n • {validNew} new valid configuration(s)\n • {dups} duplicate(s) (will be skipped safely — never overwritten)\n • {invalid} invalid file(s)\n\nImport all {validNew} new valid configuration(s) into the encrypted DPAPI vault?\nOriginal files in your folder will NOT be deleted.",
                "Confirm Batch Configuration Import",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            var results = await _importManager.BatchImportFolderAsync(dlg.SelectedPath, allowReplaceDuplicates: false, runConnectivityCheck: true);
            int imported = results.Count(r => r.Outcome == ConfigImportOutcome.Imported);
            await LoadAsync();
            StatusBanner = $"Batch import complete: {imported} imported into encrypted vault ({dups} duplicates skipped, {invalid} invalid ignored). All imported servers are now ready for Smart Connect.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ChangeWatchedFolderAsync()
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select Downloads folder to monitor for newly downloaded VPN configs",
            SelectedPath = Directory.Exists(WatchedDownloadsFolder) ? WatchedDownloadsFolder : ConfigurationImportManager.GetDefaultDownloadsFolder()
        };

        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        WatchedDownloadsFolder = dlg.SelectedPath;
        await PersistWatcherSettingsAsync();
    }

    [RelayCommand]
    private async Task ImportPendingCandidateAsync(ParsedConfigCandidate? candidate)
    {
        candidate ??= SelectedPendingCandidate;
        if (candidate is null) return;

        if (!candidate.IsValid)
        {
            MessageBox.Show($"Cannot import '{candidate.FileName}': {candidate.ValidationError}", "Invalid Configuration", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool allowReplace = false;
        if (candidate.IsDuplicate)
        {
            var resp = MessageBox.Show(
                $"'{candidate.FileName}' matches existing server '{candidate.DuplicateServerName}' ({candidate.EndpointAddress}:{candidate.EndpointPort}).\n\nDo you want to REPLACE the existing configuration securely? Choose No to keep your current configuration untouched.",
                "Duplicate Configuration Detected",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (resp != MessageBoxResult.Yes) return;
            allowReplace = true;
        }

        IsBusy = true;
        try
        {
            var res = await _importManager.ImportCandidateAsync(candidate, allowReplaceDuplicate: allowReplace, runConnectivityCheck: true);
            PendingDetectedConfigs.Remove(candidate);
            await LoadAsync();
            StatusBanner = res.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportAllPendingValidAsync()
    {
        var validNew = PendingDetectedConfigs.Where(c => c.IsValid && !c.IsDuplicate).ToList();
        if (validNew.Count == 0)
        {
            StatusBanner = "No new non-duplicate valid configurations in preview list.";
            return;
        }

        IsBusy = true;
        try
        {
            int count = 0;
            foreach (var c in validNew)
            {
                var res = await _importManager.ImportCandidateAsync(c, allowReplaceDuplicate: false, runConnectivityCheck: true);
                if (res.Outcome == ConfigImportOutcome.Imported)
                {
                    count++;
                    PendingDetectedConfigs.Remove(c);
                }
            }
            await LoadAsync();
            StatusBanner = $"Imported {count} configuration(s) securely into encrypted vault and registered with Smart Connect.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void DismissPendingConfigs()
    {
        PendingDetectedConfigs.Clear();
    }

    [RelayCommand]
    private void ToggleManagePanel()
    {
        IsMoreMenuOpen = false;
        IsManagePanelExpanded = !IsManagePanelExpanded;
    }

    [RelayCommand]
    private void ToggleOnboardingGuide()
    {
        IsMoreMenuOpen = false;
        IsOnboardingGuideExpanded = !IsOnboardingGuideExpanded;
    }

    [RelayCommand]
    private void CloseMoreMenu() => IsMoreMenuOpen = false;

    // =========================================================================
    // CONFIGURATION MAINTENANCE (SECTION 6)
    // =========================================================================

    [RelayCommand]
    private async Task ToggleEnableSelectedServerAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null) return;

        server.IsEnabled = !server.IsEnabled;
        server.ConnectionStatusText = server.IsEnabled ? "Enabled" : "Disabled (Excluded from Smart Connect)";
        await _serverRepo.UpsertAsync(server);
        await LoadAsync();
        StatusBanner = server.IsEnabled
            ? $"Enabled '{server.Name}' for Smart Connect."
            : $"Temporarily disabled '{server.Name}' (excluded from Smart Connect; configuration preserved).";
    }

    [RelayCommand]
    private async Task ReplaceSelectedServerConfigAsync(VpnServer? server)
    {
        server ??= SelectedServer;
        if (server is null)
        {
            StatusBanner = "Select a server first to replace its configuration.";
            return;
        }

        var ofd = new OpenFileDialog
        {
            Title = $"Select replacement .conf or .ovpn for '{server.Name}'",
            Filter = "VPN Configurations (*.conf;*.ovpn)|*.conf;*.ovpn|All Files (*.*)|*.*",
            InitialDirectory = Directory.Exists(WatchedDownloadsFolder) ? WatchedDownloadsFolder : ConfigurationImportManager.GetDefaultDownloadsFolder()
        };

        if (ofd.ShowDialog() != true) return;

        var preview = await _importManager.InspectFileAsync(ofd.FileName);
        if (!preview.IsValid)
        {
            MessageBox.Show($"Replacement rejected: {preview.ValidationError}", "Invalid Configuration", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        if (MessageBox.Show(
                $"Replace stored configuration for '{server.Name}'?\n\nNew Endpoint: {preview.EndpointAddress}:{preview.EndpointPort} ({preview.DetectedProtocol})\nProvider: {preview.DetectedProviderName}\n\nYour previous secret for this server will be overwritten safely.",
                "Confirm Configuration Replacement",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var res = await _importManager.ReplaceServerConfigAsync(server, ofd.FileName);
            await LoadAsync();
            StatusBanner = res.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ValidateAllConfigurationsAsync()
    {
        IsBusy = true;
        try
        {
            var report = await _importManager.ValidateAllStoredServersAsync();
            var broken = report.Where(r => r.RequiresReplacement).ToList();
            await RefreshProviderAndWireGuardSummaryAsync();
            if (broken.Count == 0)
            {
                StatusBanner = $"All {report.Count} stored configuration(s) verified valid inside the encrypted vault.";
            }
            else
            {
                string names = string.Join(", ", broken.Select(b => b.ServerName));
                StatusBanner = $"Attention: {broken.Count} configuration(s) require replacement ({names}). Use 'Replace Config' to re-import.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task BackupConfigurationsAsync()
    {
        var sfd = new SaveFileDialog
        {
            Title = "Save Encrypted VPN Configuration Backup (Windows DPAPI)",
            Filter = "Encrypted VPN Backup (*.gvobackup)|*.gvobackup",
            FileName = $"GamingVpnOptimizer-Backup-{DateTime.Now:yyyyMMdd}.gvobackup"
        };
        if (sfd.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            var (_, _, msg) = await _importManager.BackupConfigurationsAsync(sfd.FileName);
            StatusBanner = msg;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreConfigurationsAsync()
    {
        var ofd = new OpenFileDialog
        {
            Title = "Restore Encrypted VPN Configuration Backup",
            Filter = "Encrypted VPN Backup (*.gvobackup)|*.gvobackup"
        };
        if (ofd.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            var (_, _, _, msg) = await _importManager.RestoreConfigurationsAsync(ofd.FileName, overwriteExisting: false);
            await LoadAsync();
            StatusBanner = msg;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // =========================================================================
    // AUTOMATIC WIREGUARD ENGINE MANAGEMENT COMMANDS
    // =========================================================================

    [RelayCommand]
    private async Task CheckWireGuardUpdateAsync()
    {
        IsBusy = true;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            WireGuardStatus = await _wireGuardManager.CheckOfficialUpdateAsync(settings);
            StatusBanner = WireGuardStatus.StatusMessage;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task InstallOrUpdateWireGuardAsync()
    {
        if (_vpnEngine.CurrentStatus.State == ConnectionState.Connected)
        {
            MessageBox.Show(
                "An active VPN connection is currently running.\n\nPlease disconnect your VPN safely before installing or updating WireGuard so your network tunnel is not disrupted.",
                "Preserve Active VPN Connection",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (WireGuardStatus.IsInstalled && !WireGuardStatus.IsUpdateAvailable)
        {
            var already = MessageBox.Show(
                $"WireGuard v{WireGuardStatus.InstalledVersion} is already installed at:\n{WireGuardStatus.ExecutablePath}\n\nDo you want to download and run the official signed installer again to repair/reinstall?",
                "WireGuard Already Installed",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (already != MessageBoxResult.Yes) return;
        }
        else
        {
            var confirm = MessageBox.Show(
                "Download the official WireGuard for Windows installer from https://download.wireguard.com/windows-client/wireguard-installer.exe?\n\nGaming VPN Optimizer will verify the Windows Authenticode digital signature before requesting Administrator permission (UAC) to install.",
                "Verified Official WireGuard Installation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        IsBusy = true;
        IsWireGuardDownloading = true;
        WireGuardDownloadProgress = 0;
        try
        {
            StatusBanner = "Downloading official WireGuard installer and verifying Authenticode digital signature...";
            var progress = new Progress<double>(pct => WireGuardDownloadProgress = pct);
            var verified = await _wireGuardManager.DownloadAndVerifyOfficialInstallerAsync(progress);
            if (!verified.Success || string.IsNullOrWhiteSpace(verified.LocalInstallerPath))
            {
                StatusBanner = verified.Message;
                MessageBox.Show(verified.Message, "WireGuard Verification Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            StatusBanner = $"{verified.Message} Requesting Administrator permission (UAC)...";
            var (ok, launchMsg) = await _wireGuardManager.LaunchVerifiedInstallerElevatedAsync(
                verified.LocalInstallerPath,
                isVpnCurrentlyConnected: _vpnEngine.CurrentStatus.State == ConnectionState.Connected);

            var settings = await _settingsStore.LoadAsync();
            WireGuardStatus = await _wireGuardManager.InspectInstallationAsync(settings);
            StatusBanner = ok && WireGuardStatus.IsInstalled
                ? $"WireGuard v{WireGuardStatus.InstalledVersion} installed and verified successfully!"
                : launchMsg;
        }
        finally
        {
            IsWireGuardDownloading = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RepairWireGuardAsync()
    {
        IsBusy = true;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            WireGuardStatus = await _wireGuardManager.RunRepairAndDiagnosticsAsync(settings);
            var sb = new StringBuilder();
            sb.AppendLine($"WireGuard Status: {WireGuardStatus.StatusMessage}");
            sb.AppendLine();
            foreach (string note in WireGuardStatus.TroubleshootingNotes)
                sb.AppendLine($" • {note}");
            MessageBox.Show(sb.ToString(), "WireGuard Diagnostics & Troubleshooting", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenWireGuardWebsite()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = WireGuardEngineStatus.OfficialInstallPageUrl, UseShellExecute = true });
        }
        catch { }
    }

    // =========================================================================
    // EXISTING SERVER EXPLORER & PROVIDER API COMMANDS (PRESERVED 100%)
    // =========================================================================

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
            StatusBanner = "No external Provider APIs configured. For Proton VPN, use 'Download Configuration from Proton' + 'Scan Downloads'.";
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
            settings.SmartConnect.MaxScanConcurrency = _adaptiveController.EffectiveTuning.MaxServerScanConcurrency;
            var progress = new Progress<SmartConnectProgress>(p =>
            {
                StatusBanner = $"{p.Phase} ({p.TestedServers}/{p.TotalServers}) — {p.DetailMessage}";
            });

            var res = await _scheduler.EnqueueAsync(
                new WorkloadTaskOptions
                {
                    TaskKey = "server-scan-all",
                    DisplayName = $"Server Scan ({_allServers.Count} servers)",
                    Priority = WorkloadPriority.BackgroundScan,
                    CancelPreviousWithSameKey = true,
                    PauseDuringActiveGaming = true,
                    Timeout = TimeSpan.FromMinutes(2)
                },
                token => _selector.ScanAndRankServersAsync(_allServers, settings.SmartConnect, progress, token));

            if (res.Status == WorkloadSubmissionStatus.DeferredForGaming)
            {
                StatusBanner = "Background server scan deferred while Roblox is actively running to protect gaming ping.";
                return;
            }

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
            await RefreshProviderAndWireGuardSummaryAsync();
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
