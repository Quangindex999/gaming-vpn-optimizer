using System.IO;
using System.Windows;
using System.Windows.Controls;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.VpnCore;
using Microsoft.Win32;

namespace GamingVpnOptimizer.App.Views;

public partial class ImportServerDialog : Window
{
    public (VpnServer Server, string RawConfig, string? RawAuth)? Result { get; private set; }

    public ImportServerDialog()
    {
        InitializeComponent();
        foreach (var kv in VpnServer.KnownCountries)
        {
            CountryCombo.Items.Add(new ComboBoxItem { Content = $"{kv.Key} - {kv.Value}", Tag = kv.Key });
        }
        CountryCombo.SelectedIndex = 1; // SG default selection (user can pick any)
    }

    private void OnBrowseFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "VPN Config Files (*.conf;*.ovpn)|*.conf;*.ovpn|WireGuard (*.conf)|*.conf|OpenVPN (*.ovpn)|*.ovpn|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        string content = File.ReadAllText(dlg.FileName);
        string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        if (ext == ".ovpn")
            ProtocolCombo.SelectedIndex = 1;
        else
            ProtocolCombo.SelectedIndex = 0;

        if (string.IsNullOrWhiteSpace(ServerNameBox.Text))
            ServerNameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);

        ConfigContentBox.Text = content;
        FileInfoText.Text = Path.GetFileName(dlg.FileName);
        ValidateLive();
    }

    private void OnConfigChanged(object sender, EventArgs e)
    {
        if (IsLoaded) ValidateLive();
    }

    private (bool Valid, string? Host, int Port, VpnProtocol Proto, string? Err) ValidateLive()
    {
        string raw = ConfigContentBox.Text;
        string tag = (ProtocolCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "WireGuard";

        if (tag == "WireGuard")
        {
            var p = WireGuardConfigParser.Parse(raw);
            EndpointPreviewBox.Text = p.IsValid ? $"{p.EndpointHost}:{p.EndpointPort}" : "Invalid";
            ValidationMessageText.Text = p.IsValid ? "Valid WireGuard configuration detected." : (p.ErrorMessage ?? "Invalid config");
            return (p.IsValid, p.EndpointHost, p.EndpointPort, VpnProtocol.WireGuard, p.ErrorMessage);
        }
        else
        {
            var p = OpenVpnConfigParser.Parse(raw);
            EndpointPreviewBox.Text = p.IsValid ? $"{p.EndpointHost}:{p.EndpointPort}" : "Invalid";
            ValidationMessageText.Text = p.IsValid
                ? (p.RequiresAuthUserPass ? "Valid OpenVPN profile (requires username/password)." : "Valid OpenVPN profile detected.")
                : (p.ErrorMessage ?? "Invalid OpenVPN config");
            var proto = tag == "OpenVpnTcp" ? VpnProtocol.OpenVpnTcp : p.Protocol;
            return (p.IsValid, p.EndpointHost, p.EndpointPort, proto, p.ErrorMessage);
        }
    }

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var (valid, host, port, proto, err) = ValidateLive();
        if (!valid || string.IsNullOrWhiteSpace(host))
        {
            MessageBox.Show($"Configuration validation failed:\n{err}", "Invalid VPN Configuration", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string cc = (CountryCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "SG";
        string country = VpnServer.KnownCountries.TryGetValue(cc, out var cName) ? cName : cc;
        string name = string.IsNullOrWhiteSpace(ServerNameBox.Text) ? $"{country} {proto}" : ServerNameBox.Text.Trim();
        string city = string.IsNullOrWhiteSpace(CityBox.Text) ? country : CityBox.Text.Trim();

        string? auth = null;
        if (!string.IsNullOrWhiteSpace(AuthUserBox.Text) || !string.IsNullOrWhiteSpace(AuthPassBox.Password))
        {
            auth = $"{AuthUserBox.Text.Trim()}\n{AuthPassBox.Password}";
        }

        var server = new VpnServer
        {
            Name = name,
            CountryCode = cc,
            Country = country,
            City = city,
            Protocol = proto,
            EndpointAddress = host,
            EndpointPort = port,
            ProviderName = "User Import",
            IsEnabled = true
        };

        Result = (server, ConfigContentBox.Text, auth);
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

