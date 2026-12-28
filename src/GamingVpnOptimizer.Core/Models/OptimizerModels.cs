using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GamingVpnOptimizer.Core.Models;

public sealed class OptimizationItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isCurrentlyEnabled;
    private string _currentStateSummary = "Unknown";
    private bool _hasBackup;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ExpectedImpact { get; set; } = string.Empty;
    public OptimizationCategory Category { get; set; }
    public bool RequiresAdmin { get; set; }
    public bool IsSupportedOnSystem { get; set; } = true;
    public string? UnsupportedReason { get; set; }
    public bool IsActionOnly { get; set; }
    public bool RequiresReboot { get; set; }
    public string RiskLevel { get; set; } = "Safe";

    public bool IsCurrentlyEnabled
    {
        get => _isCurrentlyEnabled;
        set
        {
            if (_isCurrentlyEnabled == value) return;
            _isCurrentlyEnabled = value;
            OnPropertyChanged();
            NotifyStateProperties();
        }
    }

    public string CurrentStateSummary
    {
        get => _currentStateSummary;
        set
        {
            if (_currentStateSummary == value) return;
            _currentStateSummary = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// User-staged desired state. Initialized strictly to actual Windows state (IsCurrentlyEnabled)
    /// so toggles never contradict verified system state.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
            NotifyStateProperties();
        }
    }

    public bool HasBackup
    {
        get => _hasBackup;
        set
        {
            if (_hasBackup == value) return;
            _hasBackup = value;
            OnPropertyChanged();
        }
    }

    public bool HasPendingChange => IsSupportedOnSystem && IsSelected != IsCurrentlyEnabled;

    public string PendingActionText
    {
        get
        {
            if (!HasPendingChange) return string.Empty;
            if (IsActionOnly) return "Pending Run";
            return IsSelected ? "Pending Enable" : "Pending Restore";
        }
    }

    public string SupportStatusText => IsSupportedOnSystem ? "Supported" : $"Unsupported ({UnsupportedReason})";
    public string RestartNoteText => RequiresReboot ? "Restart required after applying." : string.Empty;

    public string TooltipDetails =>
        IsSupportedOnSystem
            ? $"{Description}\n\nImpact: {ExpectedImpact}\nState: {CurrentStateSummary}\nSupport: Supported{(RequiresReboot ? "\nRestart: Required after change" : "")}"
            : $"{Description}\n\nState: {CurrentStateSummary}\nSupport: Unsupported — {UnsupportedReason}";

    private void NotifyStateProperties()
    {
        OnPropertyChanged(nameof(HasPendingChange));
        OnPropertyChanged(nameof(PendingActionText));
        OnPropertyChanged(nameof(TooltipDetails));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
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

