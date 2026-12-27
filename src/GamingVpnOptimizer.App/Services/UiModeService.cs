using CommunityToolkit.Mvvm.ComponentModel;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages the global UI Experience Level (Standard Mode vs Advanced Mode).
/// Switching modes updates every page's visual density immediately without ever
/// modifying VPN configurations, active tunnels, or Windows system settings.
/// </summary>
public sealed partial class UiModeService : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdvancedMode))]
    [NotifyPropertyChangedFor(nameof(IsStandardMode))]
    private UiExperienceMode _currentMode = UiExperienceMode.Standard;

    public bool IsAdvancedMode => CurrentMode == UiExperienceMode.Advanced;
    public bool IsStandardMode => CurrentMode == UiExperienceMode.Standard;

    public event Action<UiExperienceMode>? ModeChanged;

    public void SetMode(UiExperienceMode mode)
    {
        if (CurrentMode == mode) return;
        CurrentMode = mode;
        ModeChanged?.Invoke(mode);
    }

    public UiExperienceMode ToggleMode()
    {
        var next = IsAdvancedMode ? UiExperienceMode.Standard : UiExperienceMode.Advanced;
        SetMode(next);
        return next;
    }
}

