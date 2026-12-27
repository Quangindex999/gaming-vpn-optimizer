using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Services;

public readonly record struct ResolvedWindowBounds(
    bool StartMaximized,
    double Width,
    double Height,
    double Left,
    double Top,
    double SafeMinWidth,
    double SafeMinHeight);

/// <summary>
/// Pure, DPI-aware window sizing and multi-monitor clamp calculator.
/// Launches Maximized by default when no saved placement exists; clamps Standard Window
/// (default 1440x900, min 1200x720) safely inside the active monitor's taskbar work area.
/// </summary>
public static class WindowBoundsHelper
{
    public const double DefaultStandardWidth = 1440.0;
    public const double DefaultStandardHeight = 900.0;
    public const double TargetMinWidth = 1200.0;
    public const double TargetMinHeight = 720.0;

    public static ResolvedWindowBounds ComputeStartupBounds(
        AppSettings settings,
        double workAreaLeft,
        double workAreaTop,
        double workAreaWidth,
        double workAreaHeight)
    {
        // Guard against tiny displays or high DPI scaling (e.g., 1920x1080 @ 150% => 1280x680 logical work area)
        double safeWorkW = Math.Max(640, workAreaWidth);
        double safeWorkH = Math.Max(480, workAreaHeight);
        double safeMinW = Math.Min(TargetMinWidth, safeWorkW);
        double safeMinH = Math.Min(TargetMinHeight, safeWorkH);

        bool startMaximized = settings.WindowStartupMode switch
        {
            AppWindowStartupMode.Maximized => true,
            AppWindowStartupMode.StandardWindow => false,
            AppWindowStartupMode.RememberLast => !settings.HasSavedWindowPlacement || settings.LastWindowMaximized,
            _ => true
        };

        double desiredW = settings.HasSavedWindowPlacement && settings.LastWindowWidth > 0
            ? settings.LastWindowWidth
            : DefaultStandardWidth;
        double desiredH = settings.HasSavedWindowPlacement && settings.LastWindowHeight > 0
            ? settings.LastWindowHeight
            : DefaultStandardHeight;

        double clampedW = Math.Clamp(desiredW, safeMinW, safeWorkW);
        double clampedH = Math.Clamp(desiredH, safeMinH, safeWorkH);

        double centeredLeft = workAreaLeft + Math.Max(0, (safeWorkW - clampedW) / 2.0);
        double centeredTop = workAreaTop + Math.Max(0, (safeWorkH - clampedH) / 2.0);

        double finalLeft = centeredLeft;
        double finalTop = centeredTop;

        if (settings.HasSavedWindowPlacement && settings.LastWindowLeft.HasValue && settings.LastWindowTop.HasValue)
        {
            double savedL = settings.LastWindowLeft.Value;
            double savedT = settings.LastWindowTop.Value;

            // Only reuse saved position if the window fits sensibly inside the current display work area
            bool fitsHorizontally = savedL >= workAreaLeft - 20 && (savedL + clampedW) <= (workAreaLeft + safeWorkW + 20);
            bool fitsVertically = savedT >= workAreaTop - 20 && (savedT + clampedH) <= (workAreaTop + safeWorkH + 20);
            if (fitsHorizontally && fitsVertically)
            {
                finalLeft = Math.Clamp(savedL, workAreaLeft, workAreaLeft + Math.Max(0, safeWorkW - clampedW));
                finalTop = Math.Clamp(savedT, workAreaTop, workAreaTop + Math.Max(0, safeWorkH - clampedH));
            }
        }

        return new ResolvedWindowBounds(
            startMaximized,
            Math.Round(clampedW),
            Math.Round(clampedH),
            Math.Round(finalLeft),
            Math.Round(finalTop),
            Math.Round(safeMinW),
            Math.Round(safeMinH));
    }
}
