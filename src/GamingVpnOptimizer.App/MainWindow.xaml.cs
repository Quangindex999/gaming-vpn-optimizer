using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.App.ViewModels;
using GamingVpnOptimizer.App.Views;
using GamingVpnOptimizer.Core.Interfaces;

namespace GamingVpnOptimizer.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ISettingsStore _settingsStore;
    private readonly TrayIconService _trayService;
    private bool _allowRealClose;

    // Cached tray flags kept in sync so Closing/StateChanged never need sync-over-async I/O
    private bool _minimizeToTrayOnClose = true;
    private bool _minimizeToTrayOnMinimize;
    private bool _notificationsEnabled = true;

    public MainWindow(MainViewModel vm, ISettingsStore settingsStore, TrayIconService trayService)
    {
        InitializeComponent();
        _vm = vm;
        _settingsStore = settingsStore;
        _trayService = trayService;
        DataContext = _vm;

        StateChanged += (_, _) =>
        {
            RootWindowBorder.Padding = WindowState == WindowState.Maximized
                ? new Thickness(7)
                : new Thickness(0);

            if (WindowState == WindowState.Minimized && _minimizeToTrayOnMinimize)
            {
                HideToTray();
            }
        };

        _vm.Servers.RequestImportServerDialog = () =>
        {
            var dlg = new ImportServerDialog { Owner = this };
            return dlg.ShowDialog() == true ? dlg.Result : null;
        };

        _vm.Servers.RequestAddProviderDialog = () =>
        {
            var dlg = new AddProviderDialog { Owner = this };
            return dlg.ShowDialog() == true ? dlg.Result : null;
        };

        _vm.Settings.TrayBehaviorChanged += (onClose, onMin, notif) =>
        {
            _minimizeToTrayOnClose = onClose;
            _minimizeToTrayOnMinimize = onMin;
            _notificationsEnabled = notif;
        };

        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.CurrentViewModel))
                PlayPageTransition();
        };

        Loaded += async (_, _) =>
        {
            await RefreshTrayFlagsAsync();
            await _vm.InitializeAsync();
        };
    }

    private void PlayPageTransition()
    {
        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        PageContentHost.BeginAnimation(OpacityProperty, fade);
        PageSlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    public async Task RefreshTrayFlagsAsync()
    {
        var s = await _settingsStore.LoadAsync();
        _minimizeToTrayOnClose = s.MinimizeToTrayOnClose;
        _minimizeToTrayOnMinimize = s.MinimizeToTrayOnMinimize;
        _notificationsEnabled = s.EnableDesktopNotifications;
    }

    public void RestoreFromTray()
    {
        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void HideToTray()
    {
        Hide();
        _trayService.ShowMinimizedHintOnce(_notificationsEnabled);
    }

    public void ForceExit()
    {
        _allowRealClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealClose && _minimizeToTrayOnClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        base.OnClosing(e);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        if (_minimizeToTrayOnMinimize)
            HideToTray();
        else
            WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
