using System.Windows;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages the Windows System Tray (Notification Area) icon and native Windows Light context menu.
/// Intentionally stays in clean native Windows Light styling even when the main application uses Dark Theme.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly IVpnEngine _vpnEngine;
    private readonly LocalizationService _localization;
    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ToolStripMenuItem? _toggleVisibilityItem;
    private WinForms.ToolStripMenuItem? _connectToggleItem;
    private WinForms.ToolStripMenuItem? _smartConnectItem;
    private WinForms.ToolStripMenuItem? _autoLowestPingItem;
    private WinForms.ToolStripMenuItem? _robloxModeItem;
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

    public void Initialize(bool autoLowestPingEnabled = true, bool robloxModeEnabled = true)
    {
        if (_notifyIcon is not null)
            return;

        Drawing.Icon? trayIcon = LoadAppIcon();
        var itemColor = Drawing.Color.FromArgb(28, 28, 28);
        var itemPadding = new WinForms.Padding(4, 3, 18, 3);

        var menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            BackColor = Drawing.Color.FromArgb(249, 249, 249),
            ForeColor = itemColor,
            Font = new Drawing.Font("Segoe UI", 9.25f),
            Padding = new WinForms.Padding(2, 4, 2, 4),
            Renderer = new NativeLightMenuRenderer()
        };

        // 1. Show / Hide
        _toggleVisibilityItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayOpen", "Show / Hide"))
        {
            ForeColor = itemColor,
            Padding = itemPadding
        };
        _toggleVisibilityItem.Click += (_, _) => Dispatch(ToggleVisibilityRequested ?? OpenRequested);

        // 2. Connect / Disconnect VPN
        _connectToggleItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayConnect", "Connect VPN"))
        {
            ForeColor = itemColor,
            Padding = itemPadding
        };
        _connectToggleItem.Click += (_, _) => Dispatch(ConnectToggleRequested);

        // 3. Smart Connect
        _smartConnectItem = new WinForms.ToolStripMenuItem(_localization.Get("TraySmartConnect", "Smart Connect"))
        {
            ForeColor = itemColor,
            Padding = itemPadding
        };
        _smartConnectItem.Click += (_, _) => Dispatch(SmartConnectRequested);

        // 5. Auto Select Lowest Ping (Checked State)
        _autoLowestPingItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayAutoLowestPing", "Auto Select Lowest Ping"))
        {
            ForeColor = itemColor,
            Padding = itemPadding,
            Checked = autoLowestPingEnabled
        };
        _autoLowestPingItem.Click += (_, _) =>
        {
            bool next = !_autoLowestPingItem.Checked;
            _autoLowestPingItem.Checked = next;
            Dispatch(() => AutoLowestPingToggled?.Invoke(next));
        };

        // 6. Roblox Mode (Checked State)
        _robloxModeItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayRobloxMode", "Roblox Mode"))
        {
            ForeColor = itemColor,
            Padding = itemPadding,
            Checked = robloxModeEnabled
        };
        _robloxModeItem.Click += (_, _) =>
        {
            bool next = !_robloxModeItem.Checked;
            _robloxModeItem.Checked = next;
            Dispatch(() => RobloxModeToggled?.Invoke(next));
        };

        // 8. Settings...
        _settingsItem = new WinForms.ToolStripMenuItem(_localization.Get("TraySettings", "Settings..."))
        {
            ForeColor = itemColor,
            Padding = itemPadding
        };
        _settingsItem.Click += (_, _) => Dispatch(SettingsRequested);

        // 9. Check for Updates
        _checkUpdatesItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayCheckUpdates", "Check for Updates"))
        {
            ForeColor = itemColor,
            Padding = itemPadding
        };
        _checkUpdatesItem.Click += (_, _) => Dispatch(CheckUpdatesRequested);

        // 10. Exit
        _quitItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayQuit", "Exit"))
        {
            ForeColor = itemColor,
            Padding = itemPadding
        };
        _quitItem.Click += (_, _) => Dispatch(QuitRequested);

        menu.Items.Add(_toggleVisibilityItem);
        menu.Items.Add(_connectToggleItem);
        menu.Items.Add(_smartConnectItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_autoLowestPingItem);
        menu.Items.Add(_robloxModeItem);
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

    private sealed class NativeLightMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        public NativeLightMenuRenderer() : base(new NativeLightColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(224, 224, 224));
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(30, 30, 30), 1.6f)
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
    }

    private sealed class NativeLightColorTable : WinForms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Surface = Drawing.Color.FromArgb(249, 249, 249);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(234, 234, 234);
        private static readonly Drawing.Color Pressed = Drawing.Color.FromArgb(222, 222, 222);

        public override Drawing.Color ToolStripDropDownBackground => Surface;
        public override Drawing.Color MenuBorder => Drawing.Color.FromArgb(210, 210, 210);
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color MenuItemPressedGradientBegin => Pressed;
        public override Drawing.Color MenuItemPressedGradientEnd => Pressed;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color CheckBackground => Drawing.Color.Transparent;
        public override Drawing.Color CheckSelectedBackground => Hover;
        public override Drawing.Color CheckPressedBackground => Pressed;
        public override Drawing.Color ImageMarginGradientBegin => Surface;
        public override Drawing.Color ImageMarginGradientMiddle => Surface;
        public override Drawing.Color ImageMarginGradientEnd => Surface;
    }
}
