using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GamingVpnOptimizer.Core.Models;
using Microsoft.Win32;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages Fluent 2 Light, Dark, and System themes across all windows, dialogs,
/// and Win32 title bar attributes, listening live to Windows personalization changes.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeRegPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int DwmwaUseImmersiveDarkMode = 20;

    private ResourceDictionary? _currentThemeDict;
    private bool _disposed;

    public AppThemeMode SelectedMode { get; private set; } = AppThemeMode.Dark;
    public bool IsEffectiveDark { get; private set; } = true;
    public event Action<bool>? EffectiveThemeChanged;

    public ThemeService()
    {
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
    }

    public static bool DetectWindowsPrefersDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeRegPath, writable: false);
            object? val = key?.GetValue("AppsUseLightTheme");
            if (val is int i)
                return i == 0;
        }
        catch { }
        return true; // Default fallback
    }

    public static bool ResolveEffectiveDark(AppThemeMode mode, bool windowsPrefersDark) => mode switch
    {
        AppThemeMode.Light => false,
        AppThemeMode.Dark => true,
        _ => windowsPrefersDark
    };

    public void ApplyTheme(AppThemeMode mode)
    {
        SelectedMode = mode;
        bool useDark = ResolveEffectiveDark(mode, DetectWindowsPrefersDarkTheme());
        ApplyResolvedTheme(useDark);
    }

    private void ApplyResolvedTheme(bool useDark)
    {
        IsEffectiveDark = useDark;
        var app = Application.Current;
        if (app is null) return;

        string uriPath = useDark ? "Themes/ThemeDark.xaml" : "Themes/ThemeLight.xaml";
        var newDict = new ResourceDictionary { Source = new Uri(uriPath, UriKind.Relative) };

        var merged = app.Resources.MergedDictionaries;
        if (_currentThemeDict is not null)
        {
            int idx = merged.IndexOf(_currentThemeDict);
            if (idx >= 0) merged.RemoveAt(idx);
        }
        else
        {
            // Remove initial theme dictionary from App.xaml if present
            var existing = merged.FirstOrDefault(d =>
                d.Source?.OriginalString.Contains("ThemeDark.xaml", StringComparison.OrdinalIgnoreCase) == true ||
                d.Source?.OriginalString.Contains("ThemeLight.xaml", StringComparison.OrdinalIgnoreCase) == true);
            if (existing is not null) merged.Remove(existing);
        }

        // Always insert at index 0 so FluentControls.xaml (index 1) resolves DynamicResource cleanly
        merged.Insert(0, newDict);
        _currentThemeDict = newDict;

        // Update Win32 immersive dark mode border/titlebar on every open WPF window
        foreach (Window win in app.Windows)
        {
            ApplyWindowTitleBarTheme(win, useDark);
        }

        EffectiveThemeChanged?.Invoke(useDark);
    }

    public void ApplyWindowTitleBarTheme(Window window, bool? forceDark = null)
    {
        if (window is null) return;
        bool useDark = forceDark ?? IsEffectiveDark;

        void SetDwm()
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int darkFlag = useDark ? 1 : 0;
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkFlag, sizeof(int));
            }
            catch { }
        }

        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
            SetDwm();
        else
            window.SourceInitialized += (_, _) => SetDwm();
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (SelectedMode != AppThemeMode.System)
            return;

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            bool windowsDark = DetectWindowsPrefersDarkTheme();
            if (windowsDark != IsEffectiveDark)
            {
                Application.Current?.Dispatcher.BeginInvoke(() => ApplyResolvedTheme(windowsDark));
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}

