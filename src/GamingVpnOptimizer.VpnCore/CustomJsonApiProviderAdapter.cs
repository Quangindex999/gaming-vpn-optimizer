using System.Net.Http.Headers;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Generic REST JSON VPN Provider adapter. Allows users to sync real server lists from an official
/// provider API or their own self-hosted VPN controller without hardcoding or fabricating third-party APIs.
/// Expected JSON array items: { id, name, countryCode, country, city, protocol, endpointAddress, endpointPort, serverLoadPercent?, config? }
/// </summary>
public sealed class CustomJsonApiProviderAdapter : IVpnProviderAdapter
{
    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    public string ProviderType => "CustomJsonApi";

    public CustomJsonApiProviderAdapter(ISecretStore secretStore)
    {
        _secretStore = secretStore;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("GamingVpnOptimizer/1.0");
    }

    public async Task<(bool Success, IReadOnlyList<VpnServer> Servers, string Message)> SyncServersAsync(
        ProviderConfig config,
        string? decryptedToken,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.ApiBaseUrl) || !Uri.TryCreate(config.ApiBaseUrl, UriKind.Absolute, out var uri))
            return (false, Array.Empty<VpnServer>(), "Provider API URL is missing or invalid.");

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return (false, Array.Empty<VpnServer>(), "Only HTTP/HTTPS provider API URLs are supported.");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrWhiteSpace(decryptedToken))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", decryptedToken);
            }

            using var resp = await _httpClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, Array.Empty<VpnServer>(), $"Provider API returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            JsonElement arrayEl = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("servers", out var nested) && nested.ValueKind == JsonValueKind.Array
                    ? nested
                    : throw new InvalidOperationException("JSON response must be an array or an object with a 'servers' array.");

            var imported = new List<VpnServer>();
            foreach (var item in arrayEl.EnumerateArray())
            {
                string endpoint = item.TryGetProperty("endpointAddress", out var ep) ? ep.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(endpoint))
                    continue;

                string cc = item.TryGetProperty("countryCode", out var ccp) ? (ccp.GetString() ?? "XX").ToUpperInvariant() : "XX";
                string country = item.TryGetProperty("country", out var cp) ? cp.GetString() ?? cc : (VpnServer.KnownCountries.TryGetValue(cc, out var kn) ? kn : cc);
                string city = item.TryGetProperty("city", out var cityp) ? cityp.GetString() ?? "" : "";
                string name = item.TryGetProperty("name", out var np) ? np.GetString() ?? $"{country} {city}".Trim() : $"{country} {city}".Trim();
                int port = item.TryGetProperty("endpointPort", out var portp) && portp.TryGetInt32(out int pv) ? pv : 51820;
                double? load = item.TryGetProperty("serverLoadPercent", out var lp) && lp.TryGetDouble(out double lv) ? lv : null;
                string protoStr = item.TryGetProperty("protocol", out var pp) ? pp.GetString() ?? "WireGuard" : "WireGuard";
                VpnProtocol proto = protoStr.Contains("tcp", StringComparison.OrdinalIgnoreCase)
                    ? VpnProtocol.OpenVpnTcp
                    : protoStr.Contains("openvpn", StringComparison.OrdinalIgnoreCase)
                        ? VpnProtocol.OpenVpnUdp
                        : VpnProtocol.WireGuard;

                string serverId = item.TryGetProperty("id", out var idp) && !string.IsNullOrWhiteSpace(idp.GetString())
                    ? idp.GetString()!
                    : Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

                string? configSecretKey = null;
                if (item.TryGetProperty("config", out var cfgp) && !string.IsNullOrWhiteSpace(cfgp.GetString()))
                {
                    configSecretKey = $"server_cfg_{serverId}";
                    _secretStore.SaveSecret(configSecretKey, cfgp.GetString()!);
                }

                imported.Add(new VpnServer
                {
                    Id = serverId,
                    Name = name,
                    CountryCode = cc,
                    Country = country,
                    City = city,
                    Protocol = proto,
                    EndpointAddress = endpoint,
                    EndpointPort = port,
                    ProviderName = config.Name,
                    ProviderServerId = serverId,
                    ConfigSecretKey = configSecretKey,
                    ServerLoadPercent = load,
                    IsEnabled = true
                });
            }

            return (true, imported, $"Synced {imported.Count} servers from {config.Name}.");
        }
        catch (Exception ex)
        {
            return (false, Array.Empty<VpnServer>(), $"Provider sync failed: {ex.Message}");
        }
    }
}

