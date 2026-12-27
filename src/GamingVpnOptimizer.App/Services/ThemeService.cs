using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using Microsoft.Win32;
using Serilog;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages Fluent 2 Light, Dark, and System themes across all windows, dialogs,
/// and Win32 title bar attributes.
///
/// When Theme Mode is System:
/// - Strictly reads HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme
///   (never confuses Windows Apps Theme with Windows Accent Color).
/// - Listens in real time with ZERO periodic polling via:
///     1. Kernel-level Win32 RegNotifyChangeKeyValue (works even while minimized or hidden in system tray).
///     2. Win32 WM_SETTINGCHANGE ("ImmersiveColorSet") HwndSource hook on attached windows.
///     3. Microsoft.Win32.SystemEvents.UserPreferenceChanged.
/// - Handles registry/detection failures gracefully with a sensible Dark fallback.
/// - Never alters the System Tray context menu's light-gray appearance.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int WmSettingChange = 0x001A;

    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));
    private const int KeyNotify = 0x0010;
    private const int KeyQueryValue = 0x0001;
    private const uint RegNotifyChangeLastSet = 0x00000004;

    private readonly object _syncLock = new();
    private readonly ManualResetEventSlim _stopWatcherEvent = new(false);
    private readonly List<(HwndSource Source, HwndSourceHook Hook)> _windowHooks = new();

    private ResourceDictionary? _currentThemeDict;
    private Thread? _registryWatcherThread;
    private bool _fallbackWarningLogged;
    private bool _disposed;

    public AppThemeMode SelectedMode { get; private set; } = AppThemeMode.Dark;
    public bool IsEffectiveDark { get; private set; } = true;
    public WindowsThemeDetectionResult LastWindowsDetection { get; private set; }
    public event Action<bool>? EffectiveThemeChanged;

    public ThemeService()
    {
        LastWindowsDetection = DetectCurrentWindowsAppsTheme();
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        StartKernelRegistryThemeWatcher();
    }

    public static WindowsThemeDetectionResult DetectCurrentWindowsAppsTheme(WindowsAppsTheme fallback = WindowsAppsTheme.Dark)
    {
        return WindowsThemeDetector.DetectFromReader(() =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsThemeDetector.PersonalizeRegistrySubKey, writable: false);
            // Strictly read AppsUseLightTheme — never confuse with AccentColor, ColorPrevalence, or SystemUsesLightTheme
            return key?.GetValue(WindowsThemeDetector.AppsUseLightThemeValueName, defaultValue: null);
        }, fallback);
    }

    public static bool DetectWindowsPrefersDarkTheme() =>
        DetectCurrentWindowsAppsTheme().Theme == WindowsAppsTheme.Dark;

    public static bool ResolveEffectiveDark(AppThemeMode mode, bool windowsPrefersDark) => mode switch
    {
        AppThemeMode.Light => false,
        AppThemeMode.Dark => true,
        _ => windowsPrefersDark
    };

    public void ApplyTheme(AppThemeMode mode)
    {
        SelectedMode = mode;
        var detection = DetectWindowsAppsThemeSafe();
        bool useDark = WindowsThemeDetector.ResolveEffectiveDark(mode, detection);
        ApplyResolvedThemeOnUiThread(useDark, forceApply: true);
    }

    /// <summary>
    /// Event-driven refresh invoked by OS notifications (RegNotifyChangeKeyValue, WM_SETTINGCHANGE,
    /// SystemEvents) or when restoring from tray/sleep. Strictly ignores Accent-Color-only changes
    /// when AppsUseLightTheme has not actually changed.
    /// </summary>
    public void RefreshIfSystemMode(string triggerSource = "OSNotification")
    {
        if (_disposed || SelectedMode != AppThemeMode.System)
            return;

        var detection = DetectWindowsAppsThemeSafe();
        if (!WindowsThemeDetector.DidEffectiveAppsThemeChange(IsEffectiveDark, detection))
        {
            // Accent color, taskbar theme, or unrelated personalization changed — AppsUseLightTheme unchanged
            return;
        }

        bool useDark = detection.Theme == WindowsAppsTheme.Dark;
        Log.Information(
            "Windows Apps Theme changed ({Trigger}): applying {EffectiveTheme} theme (Source={Source}).",
            triggerSource,
            useDark ? "Dark" : "Light",
            detection.Source);

        ApplyResolvedThemeOnUiThread(useDark, forceApply: false);
    }

    /// <summary>
    /// Attaches a Win32 WM_SETTINGCHANGE ("ImmersiveColorSet") hook to a WPF window
    /// for immediate OS broadcast handling without any polling timer.
    /// </summary>
    public void AttachWindowHook(Window window)
    {
        if (window is null) return;

        void RegisterHook()
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var source = HwndSource.FromHwnd(hwnd);
                if (source is null) return;

                HwndSourceHook hook = WndProcHook;
                source.AddHook(hook);
                lock (_syncLock)
                {
                    _windowHooks.Add((source, hook));
                }

                window.Closed += (_, _) =>
                {
                    try { source.RemoveHook(hook); } catch { }
                    lock (_syncLock)
                    {
                        _windowHooks.RemoveAll(entry => ReferenceEquals(entry.Source, source));
                    }
                };
            }
            catch { }
        }

        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
            RegisterHook();
        else
            window.SourceInitialized += (_, _) => RegisterHook();
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmSettingChange && SelectedMode == AppThemeMode.System)
        {
            string? settingName = lParam != IntPtr.Zero ? Marshal.PtrToStringAuto(lParam) : null;
            if (WindowsThemeDetector.IsImmersiveColorSetBroadcast(settingName))
            {
                RefreshIfSystemMode("WM_SETTINGCHANGE:ImmersiveColorSet");
            }
        }

        return IntPtr.Zero;
    }

    private WindowsThemeDetectionResult DetectWindowsAppsThemeSafe()
    {
        var result = DetectCurrentWindowsAppsTheme();
        LastWindowsDetection = result;

        if (!result.Succeeded && !_fallbackWarningLogged)
        {
            _fallbackWarningLogged = true;
            Log.Warning(
                "Windows Apps Theme detection fell back to {FallbackTheme} (Source={Source}, Reason={Error}).",
                result.Theme,
                result.Source,
                result.ErrorMessage);
        }

        return result;
    }

    private void ApplyResolvedThemeOnUiThread(bool useDark, bool forceApply)
    {
        var app = Application.Current;
        if (app is null)
        {
            IsEffectiveDark = useDark;
            return;
        }

        if (app.Dispatcher.CheckAccess())
        {
            ApplyResolvedThemeCore(useDark, forceApply);
        }
        else
        {
            app.Dispatcher.BeginInvoke(() => ApplyResolvedThemeCore(useDark, forceApply));
        }
    }

    private void ApplyResolvedThemeCore(bool useDark, bool forceApply)
    {
        if (_disposed) return;
        if (!forceApply && useDark == IsEffectiveDark && _currentThemeDict is not null)
            return;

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
            var existing = merged.FirstOrDefault(d =>
                d.Source?.OriginalString.Contains("ThemeDark.xaml", StringComparison.OrdinalIgnoreCase) == true ||
                d.Source?.OriginalString.Contains("ThemeLight.xaml", StringComparison.OrdinalIgnoreCase) == true);
            if (existing is not null) merged.Remove(existing);
        }

        // Insert at index 0 so FluentControls.xaml (index 1) and all views resolve DynamicResource immediately
        merged.Insert(0, newDict);
        _currentThemeDict = newDict;

        // Update Win32 immersive dark/light titlebar on every open window (including hidden/minimized windows)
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
                int hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkFlag, sizeof(int));
                if (hr != 0)
                {
                    // Fallback for Windows 10 1809–1909
                    _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref darkFlag, sizeof(int));
                }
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
            RefreshIfSystemMode($"SystemEvents.{e.Category}");
        }
    }

    /// <summary>
    /// Event-driven Win32 kernel registry watcher using RegNotifyChangeKeyValue.
    /// Zero periodic polling (blocks inside Windows kernel WaitForMultipleObjects with 0% CPU)
    /// and catches Windows theme flips reliably even when the app is minimized or hidden in System Tray.
    /// </summary>
    private void StartKernelRegistryThemeWatcher()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _registryWatcherThread = new Thread(RegistryWatcherLoop)
        {
            IsBackground = true,
            Name = "WindowsAppsThemeWatcher"
        };
        _registryWatcherThread.Start();
    }

    private void RegistryWatcherLoop()
    {
        IntPtr hKey = IntPtr.Zero;
        try
        {
            int openResult = RegOpenKeyEx(
                HkeyCurrentUser,
                WindowsThemeDetector.PersonalizeRegistrySubKey,
                0,
                KeyNotify | KeyQueryValue,
                out hKey);

            if (openResult != 0 || hKey == IntPtr.Zero)
            {
                Log.Debug("Kernel Personalize registry watcher unavailable (Win32 code {Code}); relying on WM_SETTINGCHANGE & SystemEvents.", openResult);
                return;
            }

            using var changeEvent = new AutoResetEvent(false);
            WaitHandle[] waitHandles = { _stopWatcherEvent.WaitHandle, changeEvent };

            while (!_stopWatcherEvent.IsSet)
            {
                int notifyResult = RegNotifyChangeKeyValue(
                    hKey,
                    bWatchSubtree: false,
                    dwNotifyFilter: RegNotifyChangeLastSet,
                    hEvent: changeEvent.SafeWaitHandle.DangerousGetHandle(),
                    fAsynchronous: true);

                if (notifyResult != 0)
                {
                    Log.Debug("RegNotifyChangeKeyValue stopped cleanly (Win32 code {Code}).", notifyResult);
                    break;
                }

                // Pure kernel wait — zero polling, zero CPU while idle
                int signaled = WaitHandle.WaitAny(waitHandles);
                if (signaled == 0)
                    break; // Shutting down

                if (signaled == 1 && !_disposed && SelectedMode == AppThemeMode.System)
                {
                    RefreshIfSystemMode("RegNotifyChangeKeyValue");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Kernel Windows theme watcher exited safely; WM_SETTINGCHANGE & SystemEvents remain active.");
        }
        finally
        {
            if (hKey != IntPtr.Zero)
                _ = RegCloseKey(hKey);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        _stopWatcherEvent.Set();

        lock (_syncLock)
        {
            foreach (var (source, hook) in _windowHooks)
            {
                try { source.RemoveHook(hook); } catch { }
            }
            _windowHooks.Clear();
        }

        try { _registryWatcherThread?.Join(TimeSpan.FromMilliseconds(300)); } catch { }
        _stopWatcherEvent.Dispose();
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegOpenKeyEx(
        IntPtr hKey,
        string lpSubKey,
        int ulOptions,
        int samDesired,
        out IntPtr phkResult);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        IntPtr hKey,
        [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        uint dwNotifyFilter,
        IntPtr hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegCloseKey(IntPtr hKey);
}
