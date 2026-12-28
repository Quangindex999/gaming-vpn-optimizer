using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Interfaces;

public interface ISecretStore
{
    void SaveSecret(string key, string secretValue);
    string? GetSecret(string key);
    void DeleteSecret(string key);
    bool ContainsSecret(string key);
}

public interface ISensitiveDataRedactor
{
    string Redact(string input);
}

public interface ISettingsStore
{
    event Action<AppSettings>? SettingsSaved;
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
    Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default);
}

public interface IServerRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<IReadOnlyList<VpnServer>> GetAllAsync(CancellationToken ct = default);
    Task<VpnServer?> GetByIdAsync(string id, CancellationToken ct = default);
    Task UpsertAsync(VpnServer server, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
    Task UpdateMetricsAsync(string serverId, ServerMetrics metrics, CancellationToken ct = default);
    Task SetFavoriteAsync(string serverId, bool isFavorite, CancellationToken ct = default);
}

public interface ISessionHistoryRepository
{
    Task<IReadOnlyList<ConnectionSession>> GetConnectionSessionsAsync(int limit = 200, CancellationToken ct = default);
    Task SaveConnectionSessionAsync(ConnectionSession session, CancellationToken ct = default);
    Task<int> ReconcileStaleActiveSessionsAsync(string? activeSessionId, CancellationToken ct = default);
    Task ClearConnectionSessionsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<StabilityTestResult>> GetStabilityTestsAsync(int limit = 100, CancellationToken ct = default);
    Task SaveStabilityTestAsync(StabilityTestResult result, CancellationToken ct = default);

    Task<IReadOnlyList<RobloxSessionRecord>> GetRobloxSessionsAsync(int limit = 100, CancellationToken ct = default);
    Task SaveRobloxSessionAsync(RobloxSessionRecord session, CancellationToken ct = default);

    Task<IReadOnlyList<ConnectionProfile>> GetProfilesAsync(CancellationToken ct = default);
    Task UpsertProfileAsync(ConnectionProfile profile, CancellationToken ct = default);
    Task DeleteProfileAsync(string profileId, CancellationToken ct = default);

    Task<IReadOnlyList<ProviderConfig>> GetProvidersAsync(CancellationToken ct = default);
    Task UpsertProviderAsync(ProviderConfig provider, CancellationToken ct = default);
    Task DeleteProviderAsync(string providerId, CancellationToken ct = default);
}

public interface IRegionDatabaseRepository
{
    Task<IReadOnlyList<RegionAccessibilityRecord>> GetAllAsync(CancellationToken ct = default);
    Task UpsertAsync(RegionAccessibilityRecord record, CancellationToken ct = default);
    Task BulkUpsertAsync(IEnumerable<RegionAccessibilityRecord> records, CancellationToken ct = default);
    Task<string> ExportJsonAsync(CancellationToken ct = default);
    Task<int> ImportJsonAsync(string json, CancellationToken ct = default);
}

public interface IOptimizationBackupRepository
{
    Task<OptimizationBackupRecord?> GetBackupAsync(string optimizationId, CancellationToken ct = default);
    Task<IReadOnlyList<OptimizationBackupRecord>> GetAllBackupsAsync(CancellationToken ct = default);
    Task SaveBackupAsync(OptimizationBackupRecord record, CancellationToken ct = default);
    Task DeleteBackupAsync(string optimizationId, CancellationToken ct = default);
}

public interface INetworkDiagnosticsService
{
    Task<LatencySummary> ProbeLatencyAsync(
        string host,
        int port,
        VpnProtocol? protocolHint = null,
        int count = 4,
        int timeoutMs = 1500,
        int intervalMs = 150,
        IProgress<LatencySample>? progress = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<TracerouteHop>> RunTracerouteAsync(
        string host,
        int maxHops = 24,
        int timeoutMs = 2000,
        IProgress<TracerouteHop>? progress = null,
        CancellationToken ct = default);

    Task<DnsResolutionResult> TestDnsResolutionAsync(
        string hostname,
        string? customDnsServerIp = null,
        int timeoutMs = 3000,
        CancellationToken ct = default);

    Task<DnsLeakReport> RunDnsAndLeakTestAsync(
        bool isVpnConnected,
        string? expectedVpnExitIp,
        CancellationToken ct = default);

    Task<StabilityTestResult> RunStabilityTestAsync(
        string targetHost,
        int port,
        string? serverId,
        string? serverName,
        int durationSeconds,
        int intervalMs = 1000,
        IProgress<StabilityTestPoint>? progress = null,
        CancellationToken ct = default);

    Task<(string? PublicIpv4, string? PublicIpv6, string? GeoHint)> GetPublicIpInfoAsync(CancellationToken ct = default);
    IReadOnlyList<NetworkAdapterInfo> GetNetworkAdapters();
}

public interface ISpeedTestService
{
    Task<SpeedTestResult> RunSpeedTestAsync(
        IProgress<SpeedTestProgress>? progress = null,
        CancellationToken ct = default);
}

public interface IVpnProtocolAdapter
{
    VpnProtocol Protocol { get; }
    string ProtocolDisplayName { get; }
    bool IsEngineInstalled(AppSettings settings, out string? detectedPath, out string guidanceMessage);
    (bool IsValid, string? EndpointHost, int EndpointPort, string? ErrorMessage) ValidateAndParseConfig(string rawConfig);
    Task<(bool Success, string? TunnelIp, string? ErrorMessage)> ConnectAsync(
        VpnServer server,
        string decryptedConfig,
        string? decryptedAuth,
        AppSettings settings,
        CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<(bool IsAlive, long BytesReceived, long BytesSent, string? TunnelIp)> QueryStatusAsync(CancellationToken ct = default);
}

public interface IVpnProviderAdapter
{
    string ProviderType { get; }
    Task<(bool Success, IReadOnlyList<VpnServer> Servers, string Message)> SyncServersAsync(
        ProviderConfig config,
        string? decryptedToken,
        CancellationToken ct = default);
}

public interface IKillSwitchService
{
    bool IsActive { get; }
    Task<(bool Success, string Message)> EnableAsync(string allowedEndpointIp, int allowedPort, CancellationToken ct = default);
    Task<(bool Success, string Message)> DisableAsync(CancellationToken ct = default);
}

public interface ISmartServerSelector
{
    Task<IReadOnlyList<VpnServer>> ScanAndRankServersAsync(
        IReadOnlyList<VpnServer> candidates,
        SmartConnectOptions options,
        IProgress<SmartConnectProgress>? progress = null,
        CancellationToken ct = default);
}

public interface IVpnEngine
{
    VpnTunnelStatus CurrentStatus { get; }
    string? ActiveSessionId { get; }
    event EventHandler<VpnTunnelStatus>? StatusChanged;

    Task<SmartConnectResult> ConnectSmartAsync(
        SmartConnectOptions options,
        IProgress<SmartConnectProgress>? progress = null,
        CancellationToken ct = default);

    Task<SmartConnectResult> ConnectSpecificServerAsync(
        VpnServer server,
        CancellationToken ct = default);

    Task DisconnectAsync(string reason = "User Disconnected", CancellationToken ct = default);
    Task<IReadOnlyList<VpnServer>> FindBestServersAsync(
        SmartConnectOptions options,
        IProgress<SmartConnectProgress>? progress = null,
        CancellationToken ct = default);

    Task<(bool WireGuardInstalled, string? WireGuardPath, bool OpenVpnInstalled, string? OpenVpnPath)> GetEngineReadinessAsync(CancellationToken ct = default);
}

public interface IRobloxMonitorService : IDisposable
{
    RobloxRuntimeStatus CurrentStatus { get; }
    event EventHandler<RobloxRuntimeStatus>? StatusUpdated;
    void StartMonitoring();
    void StopMonitoring();
    RobloxLogEndpointInfo? TryReadLatestRobloxLogEndpoint();
}

public interface IRobloxAccessibilityService
{
    Task<RobloxExperienceCheckResult> CheckExperienceAsync(string urlOrPlaceId, CancellationToken ct = default);
    long? TryParsePlaceId(string input);
    Task<(bool Success, int UpdatedCount, string Message)> SyncRegionDatabaseFromUrlAsync(string url, CancellationToken ct = default);
}

public interface IWindowsOptimizerService
{
    bool IsElevatedAdministrator();
    Task<IReadOnlyList<OptimizationItem>> InspectSystemAsync(CancellationToken ct = default);
    IReadOnlyList<string> GetProfileOptimizationIds(OptimizationProfileType profile);
    Task<OptimizationExecutionResult> ApplySingleAsync(string optimizationId, CancellationToken ct = default);
    Task<OptimizationExecutionResult> RestoreSingleAsync(string optimizationId, CancellationToken ct = default);
    Task<IReadOnlyList<OptimizationExecutionResult>> ApplyBatchAsync(IEnumerable<string> optimizationIds, CancellationToken ct = default);
    Task<IReadOnlyList<OptimizationExecutionResult>> RestoreAllBackedUpAsync(CancellationToken ct = default);
    IReadOnlyList<DnsProviderPreset> GetTrustedDnsPresets();
    Task<OptimizationExecutionResult> ApplyDnsPresetAsync(string adapterName, DnsProviderPreset preset, CancellationToken ct = default);
    Task<OptimizationExecutionResult> RestoreDnsAsync(string adapterName, CancellationToken ct = default);
    IReadOnlyList<StartupAppItem> GetUserStartupApps();
    OptimizationExecutionResult SetUserStartupAppEnabled(string appName, bool enabled);
    Task<TcpIpDiagnosticsReport> CaptureTcpIpDiagnosticsAsync(CancellationToken ct = default);
    Task<OptimizationExecutionResult> ExecuteNetworkResetAsync(CancellationToken ct = default);

    // Module 1: Advanced Windows Performance, Laptop Power, System Cleanup & Reports
    Task<SystemResourceSnapshot> CaptureResourceSnapshotAsync(CancellationToken ct = default);
    Task<PowerStatusSnapshot> GetPowerStatusAsync(CancellationToken ct = default);
    Task<OptimizationExecutionResult> ApplyLaptopPowerProfileAsync(
        LaptopPowerProfileType profile,
        bool explicitBatteryConsent = false,
        CancellationToken ct = default);
    Task<OptimizationExecutionResult> RestorePreviousPowerPlanAsync(CancellationToken ct = default);
    Task<CleanupScanResult> ScanSafeCleanupAsync(CancellationToken ct = default);
    Task<CleanupExecutionReport> ExecuteSafeCleanupAsync(IEnumerable<string> selectedCategoryIds, CancellationToken ct = default);
    IReadOnlyList<StorageDriveInfo> GetStorageDiagnostics();
    Task<WindowsUpdateStatusInfo> GetWindowsUpdateStatusAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DeviceDriverInfo>> GetKeyDeviceDriversAsync(CancellationToken ct = default);
    Task<OptimizationReport> GenerateOptimizationReportAsync(
        IReadOnlyList<OptimizationReportEntry> originalSnapshot,
        IReadOnlyList<OptimizationReportEntry> appliedChanges,
        IReadOnlyList<OptimizationReportEntry> rollbackResults,
        string? wifiSummary = null,
        CancellationToken ct = default);
}

public interface IWifiOptimizerService
{
    Task<WifiAdapterDiagnostics> GetWifiDiagnosticsAsync(CancellationToken ct = default);
    Task<WifiMonitorSample> SampleWifiRealtimeAsync(
        WifiAdapterDiagnostics? currentDiag = null,
        bool isRobloxRunning = false,
        CancellationToken ct = default);
    Task<WifiChannelAnalysisReport> ScanAndAnalyzeChannelsAsync(
        WifiAdapterDiagnostics? currentDiag = null,
        CancellationToken ct = default);
    WifiBandRecommendation ComputeBandRecommendation(
        WifiAdapterDiagnostics diag,
        WifiChannelAnalysisReport? channelReport = null);
    Task<IReadOnlyList<WifiAdvancedSettingItem>> GetSupportedAdapterSettingsAsync(
        string interfaceName,
        CancellationToken ct = default);
    Task<(OptimizationExecutionResult Result, RepeatedLatencyStats? PostChangeTest)> ApplyAdapterSettingAsync(
        string interfaceName,
        WifiAdvancedSettingItem setting,
        string newDisplayValue,
        CancellationToken ct = default);
    Task<(OptimizationExecutionResult Result, RepeatedLatencyStats? PostChangeTest)> RestoreAdapterSettingAsync(
        string interfaceName,
        string registryKeyword,
        CancellationToken ct = default);
    Task<IReadOnlyList<OptimizationExecutionResult>> RestoreAllWifiAdapterDefaultsAsync(
        string interfaceName,
        CancellationToken ct = default);
    Task<(IReadOnlyList<OptimizationExecutionResult> Results, RepeatedLatencyStats? PostChangeTest)> ApplyWifiGamingProfileAsync(
        string interfaceName,
        WifiGamingProfileType profile,
        bool isOnAcPower,
        bool explicitBatteryConsent = false,
        CancellationToken ct = default);
    Task<WifiGamingDiagnosticsReport> RunGamingNetworkDiagnosticsAsync(
        WifiAdapterDiagnostics diag,
        bool isVpnConnected,
        string? activeVpnServerName,
        string? vpnEndpointHost,
        int vpnEndpointPort,
        int probeCount = 8,
        CancellationToken ct = default);
}

public interface IElevationService
{
    bool IsElevatedAdministrator { get; }
    bool TryRelaunchElevated(string[]? preserveArgs = null, Action? beforeExitCleanup = null);
    Task<ElevatedOperationResponse> ExecutePrivilegedOperationAsync(
        string operation,
        Dictionary<string, string> parameters,
        CancellationToken ct = default);
}

public interface IAppUpdateService
{
    string CurrentVersion { get; }
    Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken ct = default);
    Task<(bool Success, string? LocalInstallerPath, string Message)> DownloadInstallerAsync(
        AppUpdateInfo updateInfo,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default);
    bool LaunchSilentInstallerAndRelaunch(string installerPath, string? targetInstallDir = null);
}

public interface IAdaptivePerformanceService
{
    Task<HardwareProfileSnapshot> DetectHardwareProfileAsync(CancellationToken ct = default);
    Task<IReadOnlyList<EnhancedStartupAppItem>> EnumerateStartupAppsAsync(CancellationToken ct = default);
    Task<OptimizationExecutionResult> SetStartupAppEnabledAsync(EnhancedStartupAppItem item, bool enabled, CancellationToken ct = default);
    Task<IReadOnlyList<OptimizationExecutionResult>> RestoreStartupAppsAsync(CancellationToken ct = default);
    Task<MemoryDiagnosticsReport> CaptureMemoryDiagnosticsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<StorageOptimizationDriveInfo>> InspectStorageDrivesAsync(CancellationToken ct = default);
    Task<OptimizationExecutionResult> RunWindowsOptimizeDriveAsync(StorageOptimizationDriveInfo drive, CancellationToken ct = default);
    Task<IReadOnlyList<PerformanceRecommendationItem>> BuildRecommendationsAsync(
        HardwareProfileSnapshot hardware,
        MemoryDiagnosticsReport memory,
        IReadOnlyList<OptimizationItem> systemItems,
        IReadOnlyList<EnhancedStartupAppItem> startupApps,
        CancellationToken ct = default);
}

public interface IProviderProfileAdapter
{
    string ProviderId { get; }
    string DisplayName { get; }
    ProviderIntegrationMode IntegrationMode { get; }
    string? OfficialPortalUrl { get; }
    IReadOnlyList<VpnProtocol> SupportedProtocols { get; }
    bool MatchesFile(string fileName, string rawConfig);
    void EnrichCandidateMetadata(ParsedConfigCandidate candidate, string fileName, string rawConfig);
}

public interface IConfigurationImportManager : IDisposable
{
    string ActiveWatchedFolder { get; }
    IReadOnlyList<string> ActiveWatchedFolders { get; }
    bool IsWatching { get; }
    event Action<ParsedConfigCandidate>? NewConfigurationDetected;

    Task<ParsedConfigCandidate> InspectFileAsync(string filePath, CancellationToken ct = default);
    Task<IReadOnlyList<ParsedConfigCandidate>> ScanFolderAsync(string folderPath, CancellationToken ct = default);
    Task<IReadOnlyList<ParsedConfigCandidate>> ScanFoldersAsync(
        IEnumerable<string> folderPaths,
        bool recursive = false,
        int maxFiles = 200,
        CancellationToken ct = default);
    Task<IReadOnlyList<ParsedConfigCandidate>> ScanCommonUserFoldersAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ParsedConfigCandidate>> ScanDriveSafelyAsync(string driveRoot, CancellationToken ct = default);
    Task<ConfigImportResult> ImportCandidateAsync(
        ParsedConfigCandidate candidate,
        bool allowReplaceDuplicate = false,
        bool runConnectivityCheck = true,
        string? openVpnAuthPayload = null,
        CancellationToken ct = default);
    Task<IReadOnlyList<ConfigImportResult>> BatchImportFolderAsync(
        string folderPath,
        bool allowReplaceDuplicates = false,
        bool runConnectivityCheck = true,
        CancellationToken ct = default);
    Task<ConfigImportResult> ReplaceServerConfigAsync(
        VpnServer existingServer,
        string newConfigFilePath,
        CancellationToken ct = default);
    Task<IReadOnlyList<ConfigValidationStatus>> ValidateAllStoredServersAsync(CancellationToken ct = default);
    Task<(bool Success, int ExportedCount, string Message)> BackupConfigurationsAsync(string backupFilePath, CancellationToken ct = default);
    Task<(bool Success, int RestoredCount, int SkippedDuplicates, string Message)> RestoreConfigurationsAsync(
        string backupFilePath,
        bool overwriteExisting = false,
        CancellationToken ct = default);
    void StartWatchingFolder(string folderPath);
    void StartWatchingFolders(IEnumerable<string> folderPaths);
    void StopWatching();
}

public interface IWireGuardEngineManager
{
    Task<WireGuardEngineStatus> InspectInstallationAsync(AppSettings settings, CancellationToken ct = default);
    Task<WireGuardEngineStatus> CheckOfficialUpdateAsync(AppSettings settings, CancellationToken ct = default);
    Task<WireGuardInstallerVerificationResult> DownloadAndVerifyOfficialInstallerAsync(
        IProgress<double>? downloadProgress = null,
        CancellationToken ct = default);
    Task<(bool Success, string Message)> LaunchVerifiedInstallerElevatedAsync(
        string verifiedInstallerPath,
        bool isVpnCurrentlyConnected,
        CancellationToken ct = default);
    Task<WireGuardEngineStatus> RunRepairAndDiagnosticsAsync(AppSettings settings, CancellationToken ct = default);
}

public interface IWorkloadScheduler : IDisposable
{
    event Action<WorkloadSchedulerSnapshot>? SnapshotUpdated;

    void ConfigureLimits(
        int maxNonCriticalConcurrency,
        GracefulDegradationLevel degradationLevel,
        bool isGamingLoadGuardActive,
        double uiDispatcherLatencyMs = 0,
        double networkThroughputKbps = 0);

    WorkloadSchedulerSnapshot GetSnapshot();

    Task<WorkloadTaskResult<bool>> EnqueueAsync(
        WorkloadTaskOptions options,
        Func<CancellationToken, Task> work,
        CancellationToken ct = default);

    Task<WorkloadTaskResult<T>> EnqueueAsync<T>(
        WorkloadTaskOptions options,
        Func<CancellationToken, Task<T>> work,
        CancellationToken ct = default);

    bool CancelByKey(string taskKey);
    Task ShutdownGracefullyAsync(TimeSpan? waitTimeout = null);
}

public interface IInternalLoadTestEngine
{
    Task<LoadStressTestReport> RunSyntheticStressTestAsync(
        Func<Task<double>>? measureUiDispatcherLatencyMsAsync = null,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}

