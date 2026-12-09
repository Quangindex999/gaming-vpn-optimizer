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
}

