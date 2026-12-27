namespace GamingVpnOptimizer.Core.Models;

public enum AdaptivePerformanceProfile
{
    Lite = 0,
    Balanced = 1,
    Performance = 2
}

public enum DiskMediaType
{
    Unknown = 0,
    HDD = 1,
    SSD = 2,
    NVMe = 3
}

public enum ResourcePressureLevel
{
    Normal = 0,
    Elevated = 1,
    High = 2
}

public enum RecommendationStatus
{
    Recommended = 0,
    Applied = 1,
    NotApplied = 2,
    Unsupported = 3,
    RequiresRestart = 4
}

/// <summary>
/// Module 1: Locally detected hardware profile (never uploaded externally).
/// </summary>
public sealed class HardwareProfileSnapshot
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string CpuModel { get; set; } = "Unknown CPU";
    public int LogicalProcessorCount { get; set; } = Environment.ProcessorCount;
    public int PhysicalCoreCount { get; set; }
    public double TotalRamGb { get; set; }
    public double AvailableRamGb { get; set; }
    public string GpuModel { get; set; } = "Unknown GPU";
    public double? GpuDedicatedMemoryGb { get; set; }
    public DiskMediaType SystemDiskType { get; set; } = DiskMediaType.Unknown;
    public double SystemDiskFreeGb { get; set; }
    public double SystemDiskTotalGb { get; set; }
    public string WindowsVersionSummary { get; set; } = string.Empty;
    public int WindowsBuildNumber { get; set; }
    public bool HasBattery { get; set; }
    public bool IsOnAcPower { get; set; } = true;
    public int? BatteryPercent { get; set; }
    public string PowerStateSummary { get; set; } = "AC Power";
    public double CurrentCpuUtilizationPercent { get; set; }
    public double CurrentMemoryPressurePercent { get; set; }
    public double CurrentDiskUtilizationPercent { get; set; }
}

public sealed class HardwareClassificationResult
{
    public AdaptivePerformanceProfile RecommendedProfile { get; set; } = AdaptivePerformanceProfile.Balanced;
    public string ClassificationReason { get; set; } = string.Empty;
    public int CompositeHardwareScore { get; set; }
    public bool IsLowRam { get; set; }
    public bool IsLowCpu { get; set; }
    public bool IsHddSystem { get; set; }
    public bool IsUnderMemoryPressure { get; set; }
    public IReadOnlyList<string> FactorSummaries { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Module 6: Configurable adaptive runtime limits for Gaming VPN Optimizer itself.
/// </summary>
public readonly record struct AdaptiveRuntimeTuning(
    AdaptivePerformanceProfile ActiveProfile,
    int ResourceMonitorIntervalSeconds,
    bool PassiveNetworkMonitoringEnabled,
    int MaxServerScanConcurrency,
    int MaxChartPoints,
    bool EnableUiAnimations,
    bool LazyPageLoading,
    int MaxLogRetainedFiles,
    bool IsBackgroundThrottled,
    bool IsPressureThrottled);

/// <summary>
/// Module 2: Complete Startup Application Manager entry with strict system/security safety locks.
/// Entries are never deleted; enable/disable uses Windows StartupApproved with backup/restore.
/// </summary>
public sealed class EnhancedStartupAppItem
{
    public string EntryId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Publisher { get; set; } = "Unknown";
    public string ExecutablePath { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string StartupSource { get; set; } = "HKCU Run";
    public bool IsEnabled { get; set; } = true;
    public string EstimatedImpact { get; set; } = "Not measured";
    public bool IsProtectedSystemOrSecurity { get; set; }
    public string? ProtectionReason { get; set; }
    public bool RequiresAdminToModify { get; set; }
    public bool HasBackup { get; set; }
    public bool? OriginalEnabledState { get; set; }
    public bool CanUserToggle => !IsProtectedSystemOrSecurity;
    public string StatusDisplay => IsProtectedSystemOrSecurity
        ? "Protected"
        : (IsEnabled ? "Enabled" : "Disabled");
}

/// <summary>
/// Module 3: Safe Memory Diagnostics (no forced RAM cleaners, no standby-list purging, no Page File disabling).
/// </summary>
public sealed class MemoryDiagnosticsReport
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public double InstalledRamGb { get; set; }
    public double AvailableRamGb { get; set; }
    public double UsedRamGb { get; set; }
    public double MemoryUtilizationPercent { get; set; }
    public double PageFileTotalGb { get; set; }
    public double PageFileUsedGb { get; set; }
    public string PageFileStatus { get; set; } = "Windows-Managed";
    public double SystemCommitUsedGb { get; set; }
    public double SystemCommitLimitGb { get; set; }
    public ResourcePressureLevel PressureLevel { get; set; } = ResourcePressureLevel.Normal;
    public string MemoryPressureWarning { get; set; } = "Memory usage is within normal operating limits.";
    public double AppWorkingSetMb { get; set; }
    public double AppPrivateMemoryMb { get; set; }
    public bool PossibleAppMemoryLeakDetected { get; set; }
    public string AppMemoryHealthNote { get; set; } = "Application memory footprint is healthy.";
    public IReadOnlyList<ResourceHeavyAppItem> TopMemoryApps { get; set; } = Array.Empty<ResourceHeavyAppItem>();
    public IReadOnlyList<string> CloseSuggestions { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Module 4: Safe Storage Optimization drive telemetry with HDD/SSD/NVMe awareness and TRIM protection.
/// </summary>
public sealed class StorageOptimizationDriveInfo
{
    public string DriveName { get; set; } = string.Empty;
    public string VolumeLabel { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;
    public DiskMediaType MediaType { get; set; } = DiskMediaType.Unknown;
    public string MediaTypeDisplay => MediaType.ToString();
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public double UsedPercent { get; set; }
    public string HealthStatus { get; set; } = "Healthy";
    public string TrimOrOptimizeGuidance { get; set; } = string.Empty;
    public bool IsSolidState => MediaType is DiskMediaType.SSD or DiskMediaType.NVMe;
    public string RecommendedWindowsAction => IsSolidState ? "ReTrim (SSD/NVMe)" : (MediaType == DiskMediaType.HDD ? "Optimize / Defrag (HDD)" : "Windows Optimize Drives");
}

/// <summary>
/// Module 8: Actionable recommendation with strict status distinction.
/// </summary>
public sealed class PerformanceRecommendationItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "System";
    public RecommendationStatus Status { get; set; } = RecommendationStatus.Recommended;
    public string StatusBadgeText => Status switch
    {
        RecommendationStatus.Recommended => "Recommended",
        RecommendationStatus.Applied => "Applied",
        RecommendationStatus.NotApplied => "Not Applied",
        RecommendationStatus.Unsupported => "Unsupported",
        RecommendationStatus.RequiresRestart => "Requires Restart",
        _ => "Not Applied"
    };
    public string? LinkedOptimizationId { get; set; }
    public bool RequiresAdmin { get; set; }
    public bool RequiresRestart { get; set; }
    public bool IsSelectable { get; set; }
    public bool IsSelected { get; set; }
}

/// <summary>
/// Module 7 &amp; 8: Live self-monitoring and resource-pressure telemetry for Gaming VPN Optimizer.
/// </summary>
public sealed class AppSelfTelemetrySnapshot
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public AdaptivePerformanceProfile ActiveProfile { get; set; } = AdaptivePerformanceProfile.Balanced;
    public double AppMemoryMb { get; set; }
    public double AppCpuPercent { get; set; }
    public int ActiveBackgroundTaskCount { get; set; }
    public bool IsWindowHiddenOrMinimized { get; set; }
    public bool IsVpnTunnelProtected { get; set; } = true;
    public bool IsRobloxMonitoringProtected { get; set; }
    public ResourcePressureLevel PressureLevel { get; set; } = ResourcePressureLevel.Normal;
    public bool PressureThrottleActive { get; set; }
    public string PressureStatusSummary { get; set; } = "Normal — No resource pressure detected.";
    public bool PossibleMemoryLeakDetected { get; set; }
    public AdaptiveRuntimeTuning EffectiveTuning { get; set; }
}

/// <summary>
/// Module 10: Repeatable local app overhead measurement snapshot (never fabricated).
/// </summary>
public sealed class LocalAppBenchmarkReport
{
    public DateTimeOffset MeasuredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string HardwareSummary { get; set; } = string.Empty;
    public string OsVersionSummary { get; set; } = string.Empty;
    public AdaptivePerformanceProfile ActiveProfile { get; set; }
    public double StartupTimeMs { get; set; }
    public double IdleAppMemoryMb { get; set; }
    public double PeakAppMemoryMb { get; set; }
    public double MeasuredAppCpuPercent { get; set; }
    public int EffectiveScanConcurrency { get; set; }
    public int EffectiveChartCap { get; set; }
    public int EffectiveMonitorIntervalSec { get; set; }
}

