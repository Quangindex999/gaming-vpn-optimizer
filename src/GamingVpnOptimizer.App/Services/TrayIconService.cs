using System.Windows;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages the Windows System Tray (Notification Area) icon and dark-styled right-click context menu.
/// Allows the app to run silently in the background when closed, exiting only when the user selects Quit.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly IVpnEngine _vpnEngine;
    private readonly LocalizationService _localization;
    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ToolStripMenuItem? _openItem;
    private WinForms.ToolStripMenuItem? _connectToggleItem;
    private WinForms.ToolStripMenuItem? _settingsItem;
    private WinForms.ToolStripMenuItem? _quitItem;
    private bool _hintShownThisSession;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? ConnectToggleRequested;
    public event Action? QuitRequested;

    public TrayIconService(IVpnEngine vpnEngine, LocalizationService localization)
    {
        _vpnEngine = vpnEngine;
        _localization = localization;
        _vpnEngine.StatusChanged += OnVpnStatusChanged;
        _localization.LanguageChanged += _ => ApplyLocalizedLabels();
    }

    public void Initialize()
    {
        if (_notifyIcon is not null)
            return;

        Drawing.Icon? trayIcon = LoadAppIcon();

        var menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            BackColor = Drawing.Color.FromArgb(20, 23, 31),
            ForeColor = Drawing.Color.FromArgb(243, 244, 246),
            Font = new Drawing.Font("Segoe UI", 9.5f),
            Renderer = new DarkMenuRenderer()
        };

        _openItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayOpen", "Open Gaming VPN Optimizer"))
        {
            Font = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold),
            ForeColor = Drawing.Color.FromArgb(243, 244, 246)
        };
        _openItem.Click += (_, _) => Dispatch(OpenRequested);

        _connectToggleItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayConnect", "Connect VPN"))
        {
            ForeColor = Drawing.Color.FromArgb(52, 211, 153)
        };
        _connectToggleItem.Click += (_, _) => Dispatch(ConnectToggleRequested);

        _settingsItem = new WinForms.ToolStripMenuItem(_localization.Get("TraySettings", "Settings"))
        {
            ForeColor = Drawing.Color.FromArgb(209, 213, 219)
        };
        _settingsItem.Click += (_, _) => Dispatch(SettingsRequested);

        _quitItem = new WinForms.ToolStripMenuItem(_localization.Get("TrayQuit", "Quit Gaming VPN Optimizer"))
        {
            ForeColor = Drawing.Color.FromArgb(248, 113, 113)
        };
        _quitItem.Click += (_, _) => Dispatch(QuitRequested);

        menu.Items.Add(_openItem);
        menu.Items.Add(_connectToggleItem);
        menu.Items.Add(_settingsItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_quitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = trayIcon ?? Drawing.SystemIcons.Application,
            Text = "Gaming VPN Optimizer — Disconnected",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => Dispatch(OpenRequested);
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                Dispatch(OpenRequested);
        };
    }

    public void ShowMinimizedHintOnce(bool notificationsEnabled)
    {
        if (!notificationsEnabled || _hintShownThisSession || _notifyIcon is null)
            return;

        _hintShownThisSession = true;
        _notifyIcon.ShowBalloonTip(
            2500,
            "Gaming VPN Optimizer",
            _localization.Get("TrayBalloon", "Still running in the system tray. Right-click the tray icon and choose Quit to exit."),
            WinForms.ToolTipIcon.Info);
    }

    private void ApplyLocalizedLabels()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_openItem is not null) _openItem.Text = _localization.Get("TrayOpen", "Open Gaming VPN Optimizer");
            if (_settingsItem is not null) _settingsItem.Text = _localization.Get("TraySettings", "Settings");
            if (_quitItem is not null) _quitItem.Text = _localization.Get("TrayQuit", "Quit Gaming VPN Optimizer");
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

            // NotifyIcon.Text limit is 63 characters on Windows
            _notifyIcon.Text = rawText.Length > 63 ? rawText[..63] : rawText;

            if (_connectToggleItem is not null)
            {
                bool active = status.State is ConnectionState.Connected or ConnectionState.Reconnecting;
                _connectToggleItem.Text = active ? "Disconnect VPN" : "Connect VPN";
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

    private sealed class DarkMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(38, 43, 56));
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }

    private sealed class DarkColorTable : WinForms.ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => Drawing.Color.FromArgb(20, 23, 31);
        public override Drawing.Color MenuBorder => Drawing.Color.FromArgb(44, 50, 66);
        public override Drawing.Color MenuItemSelected => Drawing.Color.FromArgb(31, 36, 48);
        public override Drawing.Color MenuItemBorder => Drawing.Color.FromArgb(31, 36, 48);
        public override Drawing.Color ImageMarginGradientBegin => Drawing.Color.FromArgb(20, 23, 31);
        public override Drawing.Color ImageMarginGradientMiddle => Drawing.Color.FromArgb(20, 23, 31);
        public override Drawing.Color ImageMarginGradientEnd => Drawing.Color.FromArgb(20, 23, 31);
    }
}

