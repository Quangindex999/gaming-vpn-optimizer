using System.Windows;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages the Windows System Tray (Notification Area) icon and a strict neutral light-gray
/// owner-drawn native Windows context menu (#F1F1F1 surface, #E5E5E5 hover, #202020 text, #D0D0D0 separator).
/// Guarantees zero green/blue hover highlights or borders regardless of main app theme or Windows accent color.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    public static readonly Drawing.Color MenuBackgroundColor = Drawing.Color.FromArgb(0xF1, 0xF1, 0xF1); // #F1F1F1
    public static readonly Drawing.Color MenuHoverColor = Drawing.Color.FromArgb(0xE5, 0xE5, 0xE5);      // #E5E5E5
    public static readonly Drawing.Color MenuTextColor = Drawing.Color.FromArgb(0x20, 0x20, 0x20);       // #202020
    public static readonly Drawing.Color MenuDisabledTextColor = Drawing.Color.FromArgb(0x8A, 0x8A, 0x8A);
    public static readonly Drawing.Color MenuSeparatorColor = Drawing.Color.FromArgb(0xD0, 0xD0, 0xD0);  // #D0D0D0

    private readonly IVpnEngine _vpnEngine;
    private readonly LocalizationService _localization;
    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ToolStripMenuItem? _toggleVisibilityItem;
    private WinForms.ToolStripMenuItem? _connectToggleItem;
    private WinForms.ToolStripMenuItem? _smartConnectItem;
    private WinForms.ToolStripMenuItem? _autoLowestPingItem;
    private WinForms.ToolStripMenuItem? _robloxModeItem;
    private WinForms.ToolStripMenuItem? _themeSubMenu;
    private WinForms.ToolStripMenuItem? _themeLightItem;
    private WinForms.ToolStripMenuItem? _themeDarkItem;
    private WinForms.ToolStripMenuItem? _themeSystemItem;
    private WinForms.ToolStripMenuItem? _settingsItem;
    private WinForms.ToolStripMenuItem? _checkUpdatesItem;
    private WinForms.ToolStripMenuItem? _quitItem;
    private bool _hintShownThisSession;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ToggleVisibilityRequested;
    public event Action? ConnectToggleRequested;
    public event Action? SmartConnectRequested;
    public event Action<bool>? AutoLowestPingToggled;
    public event Action<bool>? RobloxModeToggled;
    public event Action<AppThemeMode>? ThemeModeSelected;
    public event Action? SettingsRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? QuitRequested;

    public TrayIconService(IVpnEngine vpnEngine, LocalizationService localization)
    {
        _vpnEngine = vpnEngine;
        _localization = localization;
        _vpnEngine.StatusChanged += OnVpnStatusChanged;
        _localization.LanguageChanged += _ => ApplyLocalizedLabels();
    }

    public void Initialize(
        bool autoLowestPingEnabled = true,
        bool robloxModeEnabled = true,
        AppThemeMode currentThemeMode = AppThemeMode.Dark)
    {
        if (_notifyIcon is not null)
            return;

        Drawing.Icon? trayIcon = LoadAppIcon();
        var renderer = new NeutralNativeMenuRenderer();
        var menuFont = new Drawing.Font("Segoe UI", 9.5f);
        var itemPadding = new WinForms.Padding(4, 3, 20, 3);

        var menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            BackColor = MenuBackgroundColor,
            ForeColor = MenuTextColor,
            Font = menuFont,
            Padding = new WinForms.Padding(1, 3, 1, 3),
            DropShadowEnabled = true,
            Renderer = renderer
        };

        // 1. Show / Hide
        _toggleVisibilityItem = CreateItem(_localization.Get("TrayOpen", "Show / Hide"), itemPadding);
        _toggleVisibilityItem.Click += (_, _) => Dispatch(ToggleVisibilityRequested ?? OpenRequested);

        // 2. Connect / Disconnect VPN
        _connectToggleItem = CreateItem(_localization.Get("TrayConnect", "Connect VPN"), itemPadding);
        _connectToggleItem.Click += (_, _) => Dispatch(ConnectToggleRequested);

        // 3. Smart Connect
        _smartConnectItem = CreateItem(_localization.Get("TraySmartConnect", "Smart Connect"), itemPadding);
        _smartConnectItem.Click += (_, _) => Dispatch(SmartConnectRequested);

        // 5. Auto Select Lowest Ping (checked state)
        _autoLowestPingItem = CreateItem(_localization.Get("TrayAutoLowestPing", "Auto Select Lowest Ping"), itemPadding);
        _autoLowestPingItem.Checked = autoLowestPingEnabled;
        _autoLowestPingItem.Click += (_, _) =>
        {
            bool next = !_autoLowestPingItem.Checked;
            _autoLowestPingItem.Checked = next;
            Dispatch(() => AutoLowestPingToggled?.Invoke(next));
        };

        // 6. Roblox Mode (checked state)
        _robloxModeItem = CreateItem(_localization.Get("TrayRobloxMode", "Roblox Mode"), itemPadding);
        _robloxModeItem.Checked = robloxModeEnabled;
        _robloxModeItem.Click += (_, _) =>
        {
            bool next = !_robloxModeItem.Checked;
            _robloxModeItem.Checked = next;
            Dispatch(() => RobloxModeToggled?.Invoke(next));
        };

        // Submenu: Theme (Light / Dark / System — uses same neutral light renderer!)
        _themeSubMenu = CreateItem(_localization.Get("TrayThemeSubmenu", "Theme"), itemPadding);
        if (_themeSubMenu.DropDown is WinForms.ToolStripDropDownMenu subDropDown)
        {
            subDropDown.ShowImageMargin = false;
            subDropDown.ShowCheckMargin = true;
            subDropDown.BackColor = MenuBackgroundColor;
            subDropDown.ForeColor = MenuTextColor;
            subDropDown.Font = menuFont;
            subDropDown.Renderer = renderer;
        }

        _themeLightItem = CreateItem(_localization.Get("ThemeOptLight", "Light"), itemPadding);
        _themeLightItem.Click += (_, _) => SelectThemeFromTray(AppThemeMode.Light);

        _themeDarkItem = CreateItem(_localization.Get("ThemeOptDark", "Dark"), itemPadding);
        _themeDarkItem.Click += (_, _) => SelectThemeFromTray(AppThemeMode.Dark);

        _themeSystemItem = CreateItem(_localization.Get("ThemeOptSystem", "System"), itemPadding);
        _themeSystemItem.Click += (_, _) => SelectThemeFromTray(AppThemeMode.System);

        _themeSubMenu.DropDownItems.Add(_themeLightItem);
        _themeSubMenu.DropDownItems.Add(_themeDarkItem);
        _themeSubMenu.DropDownItems.Add(_themeSystemItem);
        SyncThemeCheckedState(currentThemeMode);

        // 8. Settings...
        _settingsItem = CreateItem(_localization.Get("TraySettings", "Settings..."), itemPadding);
        _settingsItem.Click += (_, _) => Dispatch(SettingsRequested);

        // 9. Check for Updates
        _checkUpdatesItem = CreateItem(_localization.Get("TrayCheckUpdates", "Check for Updates"), itemPadding);
        _checkUpdatesItem.Click += (_, _) => Dispatch(CheckUpdatesRequested);

        // 10. Exit
        _quitItem = CreateItem(_localization.Get("TrayQuit", "Exit"), itemPadding);
        _quitItem.Click += (_, _) => Dispatch(QuitRequested);

        menu.Items.Add(_toggleVisibilityItem);
        menu.Items.Add(_connectToggleItem);
        menu.Items.Add(_smartConnectItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_autoLowestPingItem);
        menu.Items.Add(_robloxModeItem);
        menu.Items.Add(_themeSubMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_checkUpdatesItem);
        menu.Items.Add(_quitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = trayIcon ?? Drawing.SystemIcons.Application,
            Text = "Gaming VPN Optimizer — Disconnected",
            ContextMenuStrip = menu,
            Visible = true
        };

        // Left-click: toggle visibility | Double-click: show main window | Right-click: native context menu
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                Dispatch(ToggleVisibilityRequested ?? OpenRequested);
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                Dispatch(OpenRequested);
        };
    }

    private static WinForms.ToolStripMenuItem CreateItem(string text, WinForms.Padding padding) => new(text)
    {
        BackColor = MenuBackgroundColor,
        ForeColor = MenuTextColor,
        Padding = padding
    };

    private void SelectThemeFromTray(AppThemeMode mode)
    {
        SyncThemeCheckedState(mode);
        Dispatch(() => ThemeModeSelected?.Invoke(mode));
    }

    public void SyncThemeCheckedState(AppThemeMode mode)
    {
        if (_themeLightItem is not null) _themeLightItem.Checked = mode == AppThemeMode.Light;
        if (_themeDarkItem is not null) _themeDarkItem.Checked = mode == AppThemeMode.Dark;
        if (_themeSystemItem is not null) _themeSystemItem.Checked = mode == AppThemeMode.System;
    }

    public void SyncCheckedStates(bool autoLowestPingEnabled, bool robloxModeEnabled)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_autoLowestPingItem is not null) _autoLowestPingItem.Checked = autoLowestPingEnabled;
            if (_robloxModeItem is not null) _robloxModeItem.Checked = robloxModeEnabled;
        });
    }

    public void ShowMinimizedHintOnce(bool notificationsEnabled)
    {
        if (!notificationsEnabled || _hintShownThisSession || _notifyIcon is null)
            return;

        _hintShownThisSession = true;
        _notifyIcon.ShowBalloonTip(
            2500,
            "Gaming VPN Optimizer",
            _localization.Get("TrayBalloon", "Still running in the system tray. Right-click the tray icon and choose Exit to quit."),
            WinForms.ToolTipIcon.Info);
    }

    private void ApplyLocalizedLabels()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_toggleVisibilityItem is not null) _toggleVisibilityItem.Text = _localization.Get("TrayOpen", "Show / Hide");
            if (_smartConnectItem is not null) _smartConnectItem.Text = _localization.Get("TraySmartConnect", "Smart Connect");
            if (_autoLowestPingItem is not null) _autoLowestPingItem.Text = _localization.Get("TrayAutoLowestPing", "Auto Select Lowest Ping");
            if (_robloxModeItem is not null) _robloxModeItem.Text = _localization.Get("TrayRobloxMode", "Roblox Mode");
            if (_themeSubMenu is not null) _themeSubMenu.Text = _localization.Get("TrayThemeSubmenu", "Theme");
            if (_themeLightItem is not null) _themeLightItem.Text = _localization.Get("ThemeOptLight", "Light");
            if (_themeDarkItem is not null) _themeDarkItem.Text = _localization.Get("ThemeOptDark", "Dark");
            if (_themeSystemItem is not null) _themeSystemItem.Text = _localization.Get("ThemeOptSystem", "System");
            if (_settingsItem is not null) _settingsItem.Text = _localization.Get("TraySettings", "Settings...");
            if (_checkUpdatesItem is not null) _checkUpdatesItem.Text = _localization.Get("TrayCheckUpdates", "Check for Updates");
            if (_quitItem is not null) _quitItem.Text = _localization.Get("TrayQuit", "Exit");

            if (_connectToggleItem is not null)
            {
                bool active = _vpnEngine.CurrentStatus.State is ConnectionState.Connected or ConnectionState.Reconnecting;
                _connectToggleItem.Text = active
                    ? _localization.Get("TrayDisconnect", "Disconnect VPN")
                    : _localization.Get("TrayConnect", "Connect VPN");
            }
        });
    }

    private void OnVpnStatusChanged(object? sender, VpnTunnelStatus status)
    {
        if (_notifyIcon is null)
            return;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_notifyIcon is null) return;

            string rawText = status.State == ConnectionState.Connected && status.ActiveServer is not null
                ? $"Gaming VPN Optimizer — {status.ActiveServer.Name}"
                : $"Gaming VPN Optimizer — {status.State}";

            _notifyIcon.Text = rawText.Length > 63 ? rawText[..63] : rawText;

            if (_connectToggleItem is not null)
            {
                bool active = status.State is ConnectionState.Connected or ConnectionState.Reconnecting;
                _connectToggleItem.Text = active
                    ? _localization.Get("TrayDisconnect", "Disconnect VPN")
                    : _localization.Get("TrayConnect", "Connect VPN");
            }
        });
    }

    private static void Dispatch(Action? action)
    {
        if (action is null) return;
        Application.Current?.Dispatcher.BeginInvoke(action);
    }

    private static Drawing.Icon? LoadAppIcon()
    {
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app_icon.ico"));
            if (streamInfo?.Stream is not null)
            {
                using var s = streamInfo.Stream;
                return new Drawing.Icon(s);
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vpnEngine.StatusChanged -= OnVpnStatusChanged;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.ContextMenuStrip?.Dispose();
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }
    }

    /// <summary>
    /// Direct ToolStripRenderer (not ProfessionalRenderer) so Windows NEVER injects
    /// blue/green hover fills or focus borders around menu items.
    /// Exact colors: Background #F1F1F1, Hover #E5E5E5, Text #202020, Separator/Border #D0D0D0.
    /// </summary>
    private sealed class NeutralNativeMenuRenderer : WinForms.ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
        {
            using var bg = new Drawing.SolidBrush(MenuBackgroundColor);
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            var rect = new Drawing.Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            using var pen = new Drawing.Pen(MenuSeparatorColor, 1f);
            e.Graphics.DrawRectangle(pen, rect);
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            var rect = new Drawing.Rectangle(1, 0, e.Item.Width - 2, e.Item.Height);
            bool hovered = e.Item.Enabled && (e.Item.Selected || e.Item.Pressed);
            using var brush = new Drawing.SolidBrush(hovered ? MenuHoverColor : MenuBackgroundColor);
            e.Graphics.FillRectangle(brush, rect);
            // Strictly NO border around hovered item!
        }

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? MenuTextColor : MenuDisabledTextColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Drawing.Pen(MenuSeparatorColor, 1f);
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using var pen = new Drawing.Pen(e.Item.Enabled ? MenuTextColor : MenuDisabledTextColor, 1.5f)
            {
                StartCap = Drawing.Drawing2D.LineCap.Round,
                EndCap = Drawing.Drawing2D.LineCap.Round,
                LineJoin = Drawing.Drawing2D.LineJoin.Round
            };
            var p1 = new Drawing.PointF(r.Left + 3f, r.Top + r.Height * 0.52f);
            var p2 = new Drawing.PointF(r.Left + r.Width * 0.42f, r.Bottom - 3.5f);
            var p3 = new Drawing.PointF(r.Right - 2.5f, r.Top + 3.5f);
            g.DrawLines(pen, new[] { p1, p2, p3 });
        }

        protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = e.ArrowRectangle;
            float cx = r.Left + r.Width / 2f;
            float cy = r.Top + r.Height / 2f;
            using var pen = new Drawing.Pen(e.Item?.Enabled == false ? MenuDisabledTextColor : MenuTextColor, 1.4f)
            {
                StartCap = Drawing.Drawing2D.LineCap.Round,
                EndCap = Drawing.Drawing2D.LineCap.Round,
                LineJoin = Drawing.Drawing2D.LineJoin.Round
            };
            g.DrawLines(pen, new[]
            {
                new Drawing.PointF(cx - 2f, cy - 3.5f),
                new Drawing.PointF(cx + 2f, cy),
                new Drawing.PointF(cx - 2f, cy + 3.5f)
            });
        }
    }
}
