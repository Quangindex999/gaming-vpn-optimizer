using System.Windows;
using GamingVpnOptimizer.App.ViewModels;
using GamingVpnOptimizer.App.Views;

namespace GamingVpnOptimizer.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = _vm;

        StateChanged += (_, _) =>
        {
            // Keep content inside screen bounds when maximized with WindowChrome
            RootWindowBorder.Padding = WindowState == WindowState.Maximized
                ? new Thickness(7)
                : new Thickness(0);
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

        Loaded += async (_, _) => await _vm.InitializeAsync();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
