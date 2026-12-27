using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GamingVpnOptimizer.App.Services;
using GamingVpnOptimizer.App.ViewModels;
using GamingVpnOptimizer.App.Views;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;

namespace GamingVpnOptimizer.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ISettingsStore _settingsStore;
    private readonly TrayIconService _trayService;
    private readonly ThemeService _themeService;
    private readonly AdaptiveRuntimeController _adaptiveController;
    private readonly DispatcherTimer _savePlacementDebounce;
    private bool _allowRealClose;
    private bool _placementApplied;

    // Cached tray flags kept in sync so Closing/StateChanged never need sync-over-async I/O
    private bool _minimizeToTrayOnClose = true;
    private bool _minimizeToTrayOnMinimize;
    private bool _notificationsEnabled = true;

    public MainWindow(
        MainViewModel vm,
        ISettingsStore settingsStore,
        TrayIconService trayService,
        ThemeService themeService,
        AdaptiveRuntimeController adaptiveController)
    {
        InitializeComponent();
        _vm = vm;
        _settingsStore = settingsStore;
        _trayService = trayService;
        _themeService = themeService;
        _adaptiveController = adaptiveController;
        DataContext = _vm;
        _themeService.ApplyWindowTitleBarTheme(this);
        _themeService.AttachWindowHook(this);

        _savePlacementDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _savePlacementDebounce.Tick += async (_, _) =>
        {
            _savePlacementDebounce.Stop();
            await SaveWindowPlacementAsync();
        };

        StateChanged += (_, _) =>
        {
            ApplyMaximizedChromeCompensation();
            _adaptiveController.SetWindowHiddenOrMinimized(WindowState == WindowState.Minimized || !IsVisible);
            if (_placementApplied && WindowState != WindowState.Minimized)
                SchedulePlacementSave();

            if (WindowState == WindowState.Minimized && _minimizeToTrayOnMinimize)
            {
                HideToTray();
            }
        };

        SizeChanged += (_, _) =>
        {
            if (_placementApplied && WindowState == WindowState.Normal)
                SchedulePlacementSave();
        };

        LocationChanged += (_, _) =>
        {
            if (_placementApplied && WindowState == WindowState.Normal)
                SchedulePlacementSave();
        };

        _vm.Servers.RequestImportServerDialog = () =>
        {
            var dlg = new ImportServerDialog { Owner = this };
            _themeService.ApplyWindowTitleBarTheme(dlg);
            return dlg.ShowDialog() == true ? dlg.Result : null;
        };

        _vm.Servers.RequestAddProviderDialog = () =>
        {
            var dlg = new AddProviderDialog { Owner = this };
            _themeService.ApplyWindowTitleBarTheme(dlg);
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

    /// <summary>
    /// Applies persisted window placement (or Maximized default on first run),
    /// clamping Standard Window dimensions and MinWidth/MinHeight safely to the DPI work area.
    /// </summary>
    public async Task ApplyStartupWindowPlacementAsync()
    {
        var settings = await _settingsStore.LoadAsync();
        var work = SystemParameters.WorkArea;
        var resolved = WindowBoundsHelper.ComputeStartupBounds(settings, work.Left, work.Top, work.Width, work.Height);

        MinWidth = resolved.SafeMinWidth;
        MinHeight = resolved.SafeMinHeight;
        Width = resolved.Width;
        Height = resolved.Height;
        Left = resolved.Left;
        Top = resolved.Top;
        WindowState = resolved.StartMaximized ? WindowState.Maximized : WindowState.Normal;
        ApplyMaximizedChromeCompensation();
        _placementApplied = true;
    }

    private void ApplyMaximizedChromeCompensation()
    {
        if (WindowState == WindowState.Maximized)
        {
            // Keep WindowChrome inside the Windows taskbar work area cleanly at all DPI scales
            var work = SystemParameters.WorkArea;
            MaxHeight = work.Height + 14;
            MaxWidth = work.Width + 14;
            RootWindowBorder.Padding = new Thickness(7);
        }
        else
        {
            MaxHeight = double.PositiveInfinity;
            MaxWidth = double.PositiveInfinity;
            RootWindowBorder.Padding = new Thickness(0);
        }
    }

    private void SchedulePlacementSave()
    {
        _savePlacementDebounce.Stop();
        _savePlacementDebounce.Start();
    }

    private async Task SaveWindowPlacementAsync()
    {
        if (!_placementApplied) return;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            bool isMax = WindowState == WindowState.Maximized;
            var bounds = isMax && RestoreBounds != Rect.Empty && RestoreBounds.Width > 0 && RestoreBounds.Height > 0
                ? RestoreBounds
                : new Rect(Left, Top, Width, Height);

            settings.HasSavedWindowPlacement = true;
            settings.LastWindowMaximized = isMax;
            if (bounds.Width >= 600 && bounds.Height >= 480)
            {
                settings.LastWindowWidth = Math.Round(bounds.Width);
                settings.LastWindowHeight = Math.Round(bounds.Height);
                settings.LastWindowLeft = Math.Round(bounds.Left);
                settings.LastWindowTop = Math.Round(bounds.Top);
            }

            await _settingsStore.SaveAsync(settings);
        }
        catch { }
    }

    private void PlayPageTransition()
    {
        // Module 6A/6D/7: Skip decorative animations in Lite Mode, under resource pressure, or when hidden
        if (!_adaptiveController.EffectiveTuning.EnableUiAnimations)
        {
            PageContentHost.BeginAnimation(OpacityProperty, null);
            PageContentHost.Opacity = 1.0;
            return;
        }

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        PageContentHost.BeginAnimation(OpacityProperty, fade);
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

        ApplyMaximizedChromeCompensation();
        _adaptiveController.SetWindowHiddenOrMinimized(false);
        _themeService.RefreshIfSystemMode("RestoreFromTray");
        _themeService.ApplyWindowTitleBarTheme(this);
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void HideToTray()
    {
        Hide();
        _adaptiveController.SetWindowHiddenOrMinimized(true);
        _trayService.ShowMinimizedHintOnce(_notificationsEnabled);
    }

    public void ForceExit()
    {
        _ = SaveWindowPlacementAsync();
        _allowRealClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _ = SaveWindowPlacementAsync();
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
