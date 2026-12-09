using System.Windows;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Views;

public partial class AddProviderDialog : Window
{
    public (ProviderConfig Config, string? Token)? Result { get; private set; }

    public AddProviderDialog()
    {
        InitializeComponent();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ProviderNameBox.Text) || !Uri.TryCreate(ApiUrlBox.Text.Trim(), UriKind.Absolute, out _))
        {
            MessageBox.Show("Provide a valid Provider Name and absolute HTTP/HTTPS API URL.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var cfg = new ProviderConfig
        {
            Name = ProviderNameBox.Text.Trim(),
            ProviderType = "CustomJsonApi",
            ApiBaseUrl = ApiUrlBox.Text.Trim(),
            IsEnabled = true
        };

        Result = (cfg, string.IsNullOrWhiteSpace(TokenBox.Password) ? null : TokenBox.Password);
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

