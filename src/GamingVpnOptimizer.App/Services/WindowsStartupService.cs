using Microsoft.Win32;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages safe per-user Windows Startup registration under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public static class WindowsStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "GamingVpnOptimizer";

    public static void ApplyStartupSetting(bool launchOnStartup, bool startMinimized)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (!launchOnStartup)
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                return;
            }

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return;

            string cmd = startMinimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"";
            key.SetValue(AppValueName, cmd, RegistryValueKind.String);
        }
        catch
        {
            // Ignore registry permission issues gracefully
        }
    }
}

