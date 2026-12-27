using System.Windows;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Views;

public partial class AdminRecommendationDialog : Window
{
    public AdminPermissionChoice SelectedChoice { get; private set; } = AdminPermissionChoice.ContinueWithoutAdministrator;
    public bool RememberPreference => RememberPreferenceCheck.IsChecked == true;

    public AdminRecommendationDialog()
    {
        InitializeComponent();
    }

    private void OnRunAsAdminClick(object sender, RoutedEventArgs e)
    {
        SelectedChoice = AdminPermissionChoice.RunAsAdministrator;
        DialogResult = true;
        Close();
    }

    private void OnContinueStandardClick(object sender, RoutedEventArgs e)
    {
        SelectedChoice = AdminPermissionChoice.ContinueWithoutAdministrator;
        DialogResult = false;
        Close();
    }
}

