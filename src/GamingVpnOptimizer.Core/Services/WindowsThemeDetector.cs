using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Services;

public enum WindowsAppsTheme
{
    Light = 0,
    Dark = 1
}

public readonly record struct WindowsThemeDetectionResult(
    WindowsAppsTheme Theme,
    bool Succeeded,
    bool UsedFallback,
    string Source,
    string? ErrorMessage = null);

/// <summary>
/// Pure, auditable Windows Apps Theme detector &amp; resolver.
/// Strictly evaluates HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme
/// (never AccentColor, ColorPrevalence, or SystemUsesLightTheme) with graceful fallback on failure.
/// </summary>
public static class WindowsThemeDetector
{
    public const string PersonalizeRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string AppsUseLightThemeValueName = "AppsUseLightTheme";
    public const string ImmersiveColorSetSetting = "ImmersiveColorSet";

    public static WindowsThemeDetectionResult ParseAppsUseLightThemeValue(
        object? rawValue,
        WindowsAppsTheme fallback = WindowsAppsTheme.Dark)
    {
        if (rawValue is null)
        {
            return new WindowsThemeDetectionResult(
                fallback,
                Succeeded: false,
                UsedFallback: true,
                Source: "Fallback(MissingValue)",
                ErrorMessage: "AppsUseLightTheme value not found in Personalize registry key.");
        }

        if (rawValue is int intVal)
        {
            if (intVal == 0)
                return new WindowsThemeDetectionResult(WindowsAppsTheme.Dark, true, false, "Registry(AppsUseLightTheme=0)");
            if (intVal == 1)
                return new WindowsThemeDetectionResult(WindowsAppsTheme.Light, true, false, "Registry(AppsUseLightTheme=1)");

            return new WindowsThemeDetectionResult(
                fallback,
                Succeeded: false,
                UsedFallback: true,
                Source: $"Fallback(UnexpectedDword={intVal})",
                ErrorMessage: $"Unexpected AppsUseLightTheme DWORD value: {intVal}.");
        }

        return new WindowsThemeDetectionResult(
            fallback,
            Succeeded: false,
            UsedFallback: true,
            Source: $"Fallback(InvalidType={rawValue.GetType().Name})",
            ErrorMessage: $"Unexpected AppsUseLightTheme registry type: {rawValue.GetType().Name}.");
    }

    public static WindowsThemeDetectionResult DetectFromReader(
        Func<object?> readAppsUseLightThemeValue,
        WindowsAppsTheme fallback = WindowsAppsTheme.Dark)
    {
        try
        {
            object? rawValue = readAppsUseLightThemeValue();
            return ParseAppsUseLightThemeValue(rawValue, fallback);
        }
        catch (Exception ex)
        {
            return new WindowsThemeDetectionResult(
                fallback,
                Succeeded: false,
                UsedFallback: true,
                Source: "Fallback(Exception)",
                ErrorMessage: ex.Message);
        }
    }

    public static bool ResolveEffectiveDark(AppThemeMode selectedMode, WindowsThemeDetectionResult detected) =>
        selectedMode switch
        {
            AppThemeMode.Light => false,
            AppThemeMode.Dark => true,
            AppThemeMode.System => detected.Theme == WindowsAppsTheme.Dark,
            _ => true
        };

    /// <summary>
    /// Returns true if a WM_SETTINGCHANGE parameter indicates a theme/color personalization broadcast.
    /// Actual AppsUseLightTheme value is still verified afterwards so Windows Accent Color changes are ignored.
    /// </summary>
    public static bool IsImmersiveColorSetBroadcast(string? lParamString) =>
        string.IsNullOrEmpty(lParamString) ||
        string.Equals(lParamString, ImmersiveColorSetSetting, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Guards against false refreshes when Windows Accent Color or Taskbar theme changes
    /// without changing Windows Apps Theme (AppsUseLightTheme).
    /// </summary>
    public static bool DidEffectiveAppsThemeChange(bool currentEffectiveDark, WindowsThemeDetectionResult newlyDetected) =>
        (newlyDetected.Theme == WindowsAppsTheme.Dark) != currentEffectiveDark;
}
