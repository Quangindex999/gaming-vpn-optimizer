namespace GamingVpnOptimizer.Core.Models;

/// <summary>
/// Strict workload priority tiers ensuring VPN connectivity and active Roblox gaming
/// are never destabilized by background scanning, speed tests, or updates.
/// </summary>
public enum WorkloadPriority
{
    CriticalVpn = 0,            // VPN Tunnel, Kill Switch, Routing Integrity, Reconnection
    ActiveGaming = 1,           // Active Roblox Gaming Connectivity & Monitoring
    InteractiveDiagnostics = 2, // User-requested Ping / Route / Leak tests
    BackgroundScan = 3,         // Server Scanning, Speed Testing
    LowBackground = 4           // Background Diagnostics, Automatic Updates
}

public enum GracefulDegradationLevel
{
    None = 0,
    ReducedBackground = 1,
    StrictPreservation = 2
}

public enum WorkloadSubmissionStatus
{
    Completed = 0,
    RejectedDuplicate = 1,
    RejectedQueueFull = 2,
    DeferredForGaming = 3,
    TimedOut = 4,
    Cancelled = 5,
    Failed = 6
}

public sealed class WorkloadTaskOptions
{
    public string TaskKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public WorkloadPriority Priority { get; set; } = WorkloadPriority.InteractiveDiagnostics;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxRetries { get; set; } = 0;
    public int RetryBaseDelayMs { get; set; } = 400;
    public bool CancelPreviousWithSameKey { get; set; } = false;
    public bool PauseDuringActiveGaming { get; set; } = false;
}

public sealed class WorkloadTaskResult<T>
{
    public WorkloadSubmissionStatus Status { get; set; }
    public T? Value { get; set; }
    public int AttemptsMade { get; set; }
    public double DurationMs { get; set; }
    public string? Message { get; set; }
    public bool Succeeded => Status == WorkloadSubmissionStatus.Completed;
}

public sealed class WorkloadSchedulerSnapshot
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public int QueuedCount { get; set; }
    public int MaxQueueCapacity { get; set; }
    public int RunningNonCriticalCount { get; set; }
    public int RunningCriticalCount { get; set; }
    public int MaxNonCriticalConcurrency { get; set; }
    public long CompletedCount { get; set; }
    public long RejectedDuplicateCount { get; set; }
    public long RejectedCapacityCount { get; set; }
    public long DeferredForGamingCount { get; set; }
    public long RetriedCount { get; set; }
    public long TimedOutCount { get; set; }
    public long CancelledCount { get; set; }
    public GracefulDegradationLevel DegradationLevel { get; set; } = GracefulDegradationLevel.None;
    public bool IsGamingLoadGuardActive { get; set; }
    public double UiDispatcherLatencyMs { get; set; }
    public double NetworkThroughputKbps { get; set; }
    public IReadOnlyList<string> ActiveTaskNames { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Section 6: Dedicated internal opt-in Stress Test report.
/// Strictly tagged as synthetic so it is never confused with real-world measurements.
/// </summary>
public sealed class LoadStressScenarioResult
{
    public string ScenarioName { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public double DurationMs { get; set; }
    public int PeakQueueDepth { get; set; }
    public string Details { get; set; } = string.Empty;
    public string StatusBadge => Passed ? "PASS" : "FAIL";
}

public sealed class LoadStressTestReport
{
    public bool IsSyntheticStressTest => true;
    public string ClassificationBanner => "SYNTHETIC INTERNAL STRESS TEST (Distinct from real-world live VPN/gaming metrics)";
    public DateTimeOffset ExecutedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool AllScenariosPassed { get; set; }
    public double CpuPeakPercent { get; set; }
    public double RamPeakMb { get; set; }
    public int PeakQueueLength { get; set; }
    public double TotalCompletionTimeMs { get; set; }
    public double UiResponsivenessAvgMs { get; set; }
    public double UiResponsivenessMaxMs { get; set; }
    public double SyntheticThroughputOpsPerSec { get; set; }
    public bool VpnPriorityPreserved { get; set; }
    public bool GracefulDegradationVerified { get; set; }
    public IReadOnlyList<LoadStressScenarioResult> Scenarios { get; set; } = Array.Empty<LoadStressScenarioResult>();
}

