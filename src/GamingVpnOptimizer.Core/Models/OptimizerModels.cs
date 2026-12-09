namespace GamingVpnOptimizer.Core.Models;

public sealed class OptimizationItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ExpectedImpact { get; set; } = string.Empty;
    public OptimizationCategory Category { get; set; }
    public bool RequiresAdmin { get; set; }
    public bool IsSupportedOnSystem { get; set; } = true;
    public string? UnsupportedReason { get; set; }
    public bool IsCurrentlyEnabled { get; set; }
    public string CurrentStateSummary { get; set; } = "Unknown";
    public bool IsSelected { get; set; }
    public bool HasBackup { get; set; }
    public bool RequiresReboot { get; set; }
    public string RiskLevel { get; set; } = "Safe";
}

public sealed class OptimizationBackupRecord
{
    public string OptimizationId { get; set; } = string.Empty;
    public string OriginalValueJson { get; set; } = string.Empty;
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class OptimizationExecutionResult
{
    public string OptimizationId { get; set; } = string.Empty;
    public string OptimizationName { get; set; } = string.Empty;
    public OptimizationApplyOutcome Outcome { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class StartupAppItem
{
    public string Name { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string RegistryScope { get; set; } = "HKCU";
    public bool IsEnabled { get; set; }
}

public sealed class DnsProviderPreset
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PrimaryIpv4 { get; set; } = string.Empty;
    public string SecondaryIpv4 { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed class TcpIpDiagnosticsReport
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string RawNetshTcpGlobal { get; set; } = string.Empty;
    public IReadOnlyList<NetworkAdapterInfo> ActiveAdapters { get; set; } = Array.Empty<NetworkAdapterInfo>();
    public string ActivePowerPlan { get; set; } = "Unknown";
    public bool IsElevatedAdmin { get; set; }
}

