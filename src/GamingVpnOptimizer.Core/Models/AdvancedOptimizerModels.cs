namespace GamingVpnOptimizer.Core.Models;

public enum AdminPermissionChoice
{
    AskEveryTime = 0,
    RunAsAdministrator = 1,
    ContinueWithoutAdministrator = 2
}

public enum LaptopPowerProfileType
{
    Balanced = 0,
    GamingPerformance = 1,
    BatterySaver = 2,
    Custom = 3
}

public enum WifiGamingProfileType
{
    GamingOnAcPower = 0,
    GamingOnBattery = 1,
    BalancedWifi = 2,
    Custom = 3
}

public enum WifiBandPreference
{
    NoPreference = 0,
    Prefer24Ghz = 1,
    Prefer5Ghz = 2,
    Prefer6Ghz = 3
}

public sealed class SystemResourceSnapshot
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public double CpuUsagePercent { get; set; }
    public double MemoryUsedGb { get; set; }
    public double MemoryTotalGb { get; set; }
    public double MemoryUsagePercent { get; set; }
    public string GpuName { get; set; } = "Unknown";
    public double? GpuUsagePercent { get; set; }
    public double DiskSystemUsedPercent { get; set; }
    public double DiskSystemFreeGb { get; set; }
    public double DiskSystemTotalGb { get; set; }
    public IReadOnlyList<ResourceHeavyAppItem> HeavyProcesses { get; set; } = Array.Empty<ResourceHeavyAppItem>();
}

public sealed class ResourceHeavyAppItem
{
    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public double MemoryMb { get; set; }
    public double CpuSeconds { get; set; }
    public string CategoryHint { get; set; } = "Application";
    public bool IsPotentiallyUnnecessaryForGaming { get; set; }
    public string Recommendation { get; set; } = string.Empty;
}

public sealed class PowerStatusSnapshot
{
    public bool HasBattery { get; set; }
    public bool IsOnAcPower { get; set; } = true;
    public int? BatteryPercent { get; set; }
    public string BatteryChargeState { get; set; } = "AC Power";
    public string ActivePowerPlanGuid { get; set; } = string.Empty;
    public string ActivePowerPlanName { get; set; } = "Unknown";
    public bool SupportsHighPerformancePlan { get; set; }
    public bool SupportsPowerSaverPlan { get; set; }
    public bool HasBackedUpPowerPlan { get; set; }
    public string RecommendedProfileHint { get; set; } = string.Empty;
}

public sealed class CleanupCategoryItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string TargetPathDisplay { get; set; } = string.Empty;
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
    public double TotalMegabytes => Math.Round(TotalBytes / (1024.0 * 1024.0), 2);
    public bool IsSelected { get; set; } = true;
    public bool RequiresAdmin { get; set; }
    public string SafetyGuarantee { get; set; } = "Never touches Downloads, Documents, Desktop, or Browser profiles.";
}

public sealed class CleanupScanResult
{
    public DateTimeOffset ScannedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<CleanupCategoryItem> Categories { get; set; } = Array.Empty<CleanupCategoryItem>();
    public long TotalRecoverableBytes => Categories.Sum(c => c.TotalBytes);
    public double TotalRecoverableMb => Math.Round(TotalRecoverableBytes / (1024.0 * 1024.0), 2);
}

public sealed class CleanupExecutionReport
{
    public DateTimeOffset ExecutedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public int FilesDeleted { get; set; }
    public int FilesSkippedInUse { get; set; }
    public long BytesFreed { get; set; }
    public double MegabytesFreed => Math.Round(BytesFreed / (1024.0 * 1024.0), 2);
    public IReadOnlyList<string> CategorySummaries { get; set; } = Array.Empty<string>();
}

public sealed class StorageDriveInfo
{
    public string Name { get; set; } = string.Empty;
    public string VolumeLabel { get; set; } = string.Empty;
    public string DriveFormat { get; set; } = string.Empty;
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public double UsedPercent { get; set; }
    public string HealthNote { get; set; } = "Healthy";
}

public sealed class WindowsUpdateStatusInfo
{
    public string ServiceStatus { get; set; } = "Unknown";
    public string LatestInstalledHotfix { get; set; } = "Unknown";
    public string LatestHotfixDate { get; set; } = "Unknown";
    public bool RebootPending { get; set; }
    public string OsVersionSummary { get; set; } = string.Empty;
    public string SafetyNote { get; set; } = "Windows Update is inspected read-only and is never disabled.";
}

public sealed class DeviceDriverInfo
{
    public string Category { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Manufacturer { get; set; } = string.Empty;
    public string DriverVersion { get; set; } = string.Empty;
    public string DriverDate { get; set; } = string.Empty;
    public string StatusNote { get; set; } = string.Empty;
}

public sealed class OptimizationReportEntry
{
    public string SettingId { get; set; } = string.Empty;
    public string SettingName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string OriginalValue { get; set; } = "Unknown";
    public string AppliedAction { get; set; } = string.Empty;
    public string FinalValue { get; set; } = "Unknown";
    public OptimizationApplyOutcome Outcome { get; set; }
    public string Details { get; set; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class OptimizationReport
{
    public DateTimeOffset GeneratedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string HostOsVersion { get; set; } = string.Empty;
    public bool IsElevatedAdmin { get; set; }
    public string PowerSourceSummary { get; set; } = string.Empty;
    public string WifiAdapterSummary { get; set; } = string.Empty;
    public IReadOnlyList<OptimizationReportEntry> OriginalConfiguration { get; set; } = Array.Empty<OptimizationReportEntry>();
    public IReadOnlyList<OptimizationReportEntry> AppliedChanges { get; set; } = Array.Empty<OptimizationReportEntry>();
    public IReadOnlyList<OptimizationReportEntry> FinalConfiguration { get; set; } = Array.Empty<OptimizationReportEntry>();
    public IReadOnlyList<OptimizationReportEntry> FailedOperations { get; set; } = Array.Empty<OptimizationReportEntry>();
    public IReadOnlyList<OptimizationReportEntry> UnsupportedFeatures { get; set; } = Array.Empty<OptimizationReportEntry>();
    public IReadOnlyList<OptimizationReportEntry> RollbackResults { get; set; } = Array.Empty<OptimizationReportEntry>();
}

// =========================================================================
// MODULE 2: LAPTOP WI-FI GAMING OPTIMIZER MODELS
// =========================================================================

public sealed class WifiAdapterDiagnostics
{
    public bool IsWifiAdapterFound { get; set; }
    public bool IsConnected { get; set; }
    public string InterfaceName { get; set; } = "Wi-Fi";
    public string AdapterName { get; set; } = "Not Detected";
    public string Manufacturer { get; set; } = "Unknown";
    public string DriverVersion { get; set; } = "Unknown";
    public string DriverDate { get; set; } = "Unknown";
    public string WifiStandard { get; set; } = "Unknown";
    public string SupportedRadioTypes { get; set; } = string.Empty;
    public string ConnectedSsid { get; set; } = "Disconnected";
    public string Bssid { get; set; } = "—";
    public string FrequencyBand { get; set; } = "Unknown";
    public int Channel { get; set; }
    public int SignalStrengthPercent { get; set; }
    public int? RssiDbm { get; set; }
    public double ReceiveLinkSpeedMbps { get; set; }
    public double TransmitLinkSpeedMbps { get; set; }
    public string LinkSpeedDisplay => ReceiveLinkSpeedMbps > 0 || TransmitLinkSpeedMbps > 0
        ? $"Rx {ReceiveLinkSpeedMbps:F0} / Tx {TransmitLinkSpeedMbps:F0} Mbps"
        : "—";
    public string SecurityProtocol { get; set; } = "Unknown";
    public string GatewayAddress { get; set; } = "—";
    public string IpAddress { get; set; } = "—";
    public string DnsServers { get; set; } = "—";
    public bool Supports24Ghz { get; set; }
    public bool Supports5Ghz { get; set; }
    public bool Supports6Ghz { get; set; }
    public string? DiagnosticNote { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WifiMonitorSample
{
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public int SignalStrengthPercent { get; set; }
    public double ReceiveLinkSpeedMbps { get; set; }
    public double TransmitLinkSpeedMbps { get; set; }
    public double? GatewayLatencyMs { get; set; }
    public double? InternetLatencyMs { get; set; }
    public double JitterMs { get; set; }
    public double PacketLossPercent { get; set; }
    public double StabilityScore { get; set; }
    public string StabilityLabel { get; set; } = "Unknown";
    public bool IsRobloxRunning { get; set; }
}

public sealed class WifiBandRecommendation
{
    public WifiBandPreference RecommendedPreference { get; set; }
    public string RecommendedBandLabel { get; set; } = "No Preference";
    public string Reasoning { get; set; } = string.Empty;
    public bool CanOffer6Ghz { get; set; }
    public string SixGhzAvailabilityNote { get; set; } = "6 GHz requires Wi-Fi 6E / Wi-Fi 7 hardware and a 6 GHz network.";
    public bool SignalTooWeakFor5Ghz { get; set; }
}

public sealed class WifiAdvancedSettingItem
{
    public string Category { get; set; } = "General"; // PreferredBand, RoamingAggressiveness, TransmitPower, PowerManagement
    public string DisplayName { get; set; } = string.Empty;
    public string RegistryKeyword { get; set; } = string.Empty;
    public string CurrentDisplayValue { get; set; } = string.Empty;
    public string SelectedDisplayValue { get; set; } = string.Empty;
    public string CurrentRegistryValue { get; set; } = string.Empty;
    public IReadOnlyList<string> ValidDisplayValues { get; set; } = Array.Empty<string>();
    public string Description { get; set; } = string.Empty;
    public string CautionNote { get; set; } = string.Empty;
    public bool HasBackup { get; set; }
    public string? BackedUpDisplayValue { get; set; }
}

public sealed class NearbyWifiNetwork
{
    public string Ssid { get; set; } = "(Hidden SSID)";
    public string Bssid { get; set; } = string.Empty;
    public int Channel { get; set; }
    public string FrequencyBand { get; set; } = "Unknown";
    public string RadioType { get; set; } = string.Empty;
    public int SignalStrengthPercent { get; set; }
    public string Security { get; set; } = string.Empty;
    public string CongestionIndicator { get; set; } = "Low";
    public int SameChannelApCount { get; set; }
    public int OverlappingChannelApCount { get; set; }
    public bool IsConnectedNetwork { get; set; }
}

public sealed class WifiChannelAnalysisReport
{
    public DateTimeOffset ScannedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<NearbyWifiNetwork> NearbyNetworks { get; set; } = Array.Empty<NearbyWifiNetwork>();
    public string CurrentChannelSummary { get; set; } = string.Empty;
    public string Recommendation { get; set; } = string.Empty;
    public string MethodologyDisclaimer { get; set; } =
        "Congestion indicators are estimated from visible nearby AP count and signal strength via Windows WLAN API. Standard Windows WLAN APIs do not expose exact RF airtime utilization, and router settings are never modified automatically.";
}

public sealed class RepeatedLatencyStats
{
    public string Label { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string LayerDescription { get; set; } = string.Empty;
    public int SamplesSent { get; set; }
    public int SamplesReceived { get; set; }
    public double AverageMs { get; set; }
    public double MedianMs { get; set; }
    public double MinMs { get; set; }
    public double MaxMs { get; set; }
    public double JitterMs { get; set; }
    public double PacketLossPercent { get; set; }
    public bool IsReachable { get; set; }
}

public sealed class WifiGamingDiagnosticsReport
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool WasVpnConnected { get; set; }
    public string? ActiveVpnServerName { get; set; }
    public RepeatedLatencyStats? LocalWifiGatewayStats { get; set; }
    public RepeatedLatencyStats? InternetTargetStats { get; set; }
    public RepeatedLatencyStats? VpnEndpointStats { get; set; }
    public RepeatedLatencyStats? RobloxConnectivityStats { get; set; }
    public DnsResolutionResult? DnsResolution { get; set; }
    public IReadOnlyList<TracerouteHop> TracerouteHops { get; set; } = Array.Empty<TracerouteHop>();
    public string StabilitySummary { get; set; } = string.Empty;
    public string HonestyDisclaimer { get; set; } =
        "Local Wi-Fi gateway latency, general Internet latency, VPN endpoint latency, and Roblox web/API reachability are measured separately. DNS changes improve hostname lookup speed only and do not lower in-game packet ping.";
}

public sealed class ElevatedOperationRequest
{
    public string AuthToken { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public Dictionary<string, string> Parameters { get; set; } = new();
}

public sealed class ElevatedOperationResponse
{
    public bool Success { get; set; }
    public OptimizationApplyOutcome Outcome { get; set; } = OptimizationApplyOutcome.Failed;
    public string Message { get; set; } = string.Empty;
    public string? DetailsJson { get; set; }
}

