using System.Windows;
using System.Windows.Controls;
using GamingVpnOptimizer.App.ViewModels;

namespace GamingVpnOptimizer.App.Views;

public partial class ServersView : UserControl
{
    public ServersView() => InitializeComponent();

    private void OnDragOverFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private async void OnDropFiles(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            DataContext is ServersViewModel vm)
        {
            await vm.HandleDroppedPathsAsync(paths);
        }
        e.Handled = true;
    }
}
