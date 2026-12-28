using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Optimizer;

/// <summary>
/// Laptop Wi-Fi Gaming Optimizer &amp; Diagnostics Service.
/// Uses genuine Windows WLAN CLI (netsh wlan), System.Net.NetworkInformation, and
/// dynamic NetAdapterAdvancedProperty enumeration (works across Intel, MediaTek, Realtek, Qualcomm).
/// Never fabricates channel utilization, never forces unsupported registry keys, and never
/// automatically disables Windows Wi-Fi power management.
/// </summary>
public sealed partial class WifiOptimizerService : IWifiOptimizerService
{
    private readonly IOptimizationBackupRepository _backupRepo;
    private readonly INetworkDiagnosticsService _networkDiagnostics;

    public WifiOptimizerService(
        IOptimizationBackupRepository backupRepo,
        INetworkDiagnosticsService networkDiagnostics)
    {
        _backupRepo = backupRepo;
        _networkDiagnostics = networkDiagnostics;
    }

    private static bool IsElevatedAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    // =========================================================================
    // A. WI-FI DIAGNOSTICS
    // =========================================================================

    public async Task<WifiAdapterDiagnostics> GetWifiDiagnosticsAsync(CancellationToken ct = default)
    {
        var (ifaceCode, ifaceOut, ifaceErr) = await RunCommandAsync("netsh", "wlan show interfaces", ct);
        var (drvCode, drvOut, _) = await RunCommandAsync("netsh", "wlan show drivers", ct);

        var diag = ParseWlanInterfacesAndDrivers(ifaceCode == 0 ? ifaceOut : string.Empty, drvCode == 0 ? drvOut : string.Empty);

        if (ifaceCode != 0 && !diag.IsWifiAdapterFound)
        {
            diag.DiagnosticNote = string.IsNullOrWhiteSpace(ifaceErr)
                ? "Windows WLAN AutoConfig service (wlansvc) may be unavailable or no wireless adapter is present."
                : ifaceErr.Trim();
        }

        // Enrich with IP, Gateway, DNS, and driver info from the exact active Wi-Fi NetworkInterface
        // (Avoid matching disconnected/link-local "Microsoft Wi-Fi Direct Virtual Adapter" 169.254.x.x)
        var allNics = NetworkInterface.GetAllNetworkInterfaces();
        var wifiNi =
            allNics.FirstOrDefault(n =>
                n.Name.Equals(diag.InterfaceName, StringComparison.OrdinalIgnoreCase) &&
                n.OperationalStatus == OperationalStatus.Up)
            ?? allNics.FirstOrDefault(n =>
                n.Name.Equals(diag.InterfaceName, StringComparison.OrdinalIgnoreCase))
            ?? allNics.FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                n.OperationalStatus == OperationalStatus.Up &&
                !n.Description.Contains("Direct", StringComparison.OrdinalIgnoreCase) &&
                !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase));

        if (wifiNi is not null)
        {
            diag.IsWifiAdapterFound = true;
            if (string.IsNullOrWhiteSpace(diag.InterfaceName) || diag.InterfaceName == "Wi-Fi")
                diag.InterfaceName = wifiNi.Name;
            if (diag.AdapterName == "Not Detected")
                diag.AdapterName = wifiNi.Description;

            var ipProps = wifiNi.GetIPProperties();
            var ipv4 = ipProps.UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .Select(u => u.Address.ToString())
                .ToList();
            if (ipv4.Count == 0)
            {
                ipv4 = ipProps.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(u => u.Address.ToString())
                    .ToList();
            }
            if (ipv4.Count > 0)
                diag.IpAddress = string.Join(", ", ipv4);

            var gws = ipProps.GatewayAddresses
                .Where(g => g.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(g => g.Address.ToString())
                .ToList();
            if (gws.Count > 0)
                diag.GatewayAddress = string.Join(", ", gws);

            var dns = ipProps.DnsAddresses
                .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                .Select(d => d.ToString())
                .Concat(ipProps.DnsAddresses
                    .Where(d => d.AddressFamily == AddressFamily.InterNetworkV6 &&
                                !d.ToString().StartsWith("fec0:0:0:ffff::", StringComparison.OrdinalIgnoreCase))
                    .Select(d => d.ToString()))
                .Distinct()
                .Take(4)
                .ToList();
            if (dns.Count > 0)
                diag.DnsServers = string.Join(", ", dns);
        }

        diag.CapturedAtUtc = DateTimeOffset.UtcNow;
        return diag;
    }

    /// <summary>
    /// Pure, unit-testable parser for `netsh wlan show interfaces` and `netsh wlan show drivers`.
    /// </summary>
    public static WifiAdapterDiagnostics ParseWlanInterfacesAndDrivers(string interfacesOutput, string driversOutput)
    {
        var diag = new WifiAdapterDiagnostics();

        if (!string.IsNullOrWhiteSpace(interfacesOutput))
        {
            string? auth = null;
            string? cipher = null;

            foreach (string rawLine in interfacesOutput.Split('\n'))
            {
                string line = rawLine.Trim();
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                string key = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();

                if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                {
                    diag.InterfaceName = val;
                    diag.IsWifiAdapterFound = true;
                }
                else if (key.Equals("Description", StringComparison.OrdinalIgnoreCase))
                {
                    diag.AdapterName = val;
                    diag.IsWifiAdapterFound = true;
                }
                else if (key.Equals("State", StringComparison.OrdinalIgnoreCase))
                {
                    diag.IsConnected = val.Equals("connected", StringComparison.OrdinalIgnoreCase);
                }
                else if (key.Equals("SSID", StringComparison.OrdinalIgnoreCase))
                {
                    diag.ConnectedSsid = string.IsNullOrWhiteSpace(val) ? "Disconnected" : val;
                }
                else if (key.Equals("AP BSSID", StringComparison.OrdinalIgnoreCase) ||
                         key.Equals("BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    diag.Bssid = val;
                }
                else if (key.Equals("Band", StringComparison.OrdinalIgnoreCase))
                {
                    diag.FrequencyBand = NormalizeBandLabel(val);
                }
                else if (key.Equals("Channel", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int ch))
                {
                    diag.Channel = ch;
                }
                else if (key.Equals("Radio type", StringComparison.OrdinalIgnoreCase))
                {
                    diag.WifiStandard = FormatWifiStandard(val);
                }
                else if (key.Equals("Authentication", StringComparison.OrdinalIgnoreCase))
                {
                    auth = val;
                }
                else if (key.Equals("Cipher", StringComparison.OrdinalIgnoreCase))
                {
                    cipher = val;
                }
                else if (key.StartsWith("Receive rate", StringComparison.OrdinalIgnoreCase) &&
                         double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double rx))
                {
                    diag.ReceiveLinkSpeedMbps = rx;
                }
                else if (key.StartsWith("Transmit rate", StringComparison.OrdinalIgnoreCase) &&
                         double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double tx))
                {
                    diag.TransmitLinkSpeedMbps = tx;
                }
                else if (key.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                {
                    string digits = val.Replace("%", "").Trim();
                    if (int.TryParse(digits, out int sig))
                        diag.SignalStrengthPercent = Math.Clamp(sig, 0, 100);
                }
                else if (key.Equals("Rssi", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int rssi))
                {
                    diag.RssiDbm = rssi;
                }
            }

            if (!string.IsNullOrWhiteSpace(auth))
                diag.SecurityProtocol = string.IsNullOrWhiteSpace(cipher) ? auth : $"{auth} ({cipher})";

            // Infer band from channel if Windows 10 netsh omitted the Band line
            if ((string.IsNullOrWhiteSpace(diag.FrequencyBand) || diag.FrequencyBand == "Unknown") && diag.Channel > 0)
            {
                diag.FrequencyBand = InferBandFromChannel(diag.Channel, diag.WifiStandard);
            }
        }

        if (!string.IsNullOrWhiteSpace(driversOutput))
        {
            foreach (string rawLine in driversOutput.Split('\n'))
            {
                string line = rawLine.Trim();
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                string key = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();

                if (key.Equals("Vendor", StringComparison.OrdinalIgnoreCase) ||
                    (key.Equals("Provider", StringComparison.OrdinalIgnoreCase) && diag.Manufacturer == "Unknown"))
                {
                    diag.Manufacturer = val;
                }
                else if (key.Equals("Version", StringComparison.OrdinalIgnoreCase))
                {
                    diag.DriverVersion = val;
                }
                else if (key.Equals("Date", StringComparison.OrdinalIgnoreCase))
                {
                    diag.DriverDate = val;
                }
                else if (key.Equals("Radio types supported", StringComparison.OrdinalIgnoreCase))
                {
                    diag.SupportedRadioTypes = val;
                    diag.Supports24Ghz = val.Contains("802.11b", StringComparison.OrdinalIgnoreCase) ||
                                         val.Contains("802.11g", StringComparison.OrdinalIgnoreCase) ||
                                         val.Contains("802.11n", StringComparison.OrdinalIgnoreCase);
                    diag.Supports5Ghz = val.Contains("802.11a", StringComparison.OrdinalIgnoreCase) ||
                                        val.Contains("802.11ac", StringComparison.OrdinalIgnoreCase) ||
                                        val.Contains("802.11ax", StringComparison.OrdinalIgnoreCase) ||
                                        val.Contains("802.11be", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        // Conservative, honest 6 GHz hardware detection: only true when connected on 6 GHz, 802.11be, or known Wi-Fi 6E/7 hardware
        diag.Supports6Ghz = DetectHardware6GhzSupport(diag.AdapterName, diag.SupportedRadioTypes, diag.FrequencyBand);

        return diag;
    }

    public static bool DetectHardware6GhzSupport(string adapterName, string supportedRadioTypes, string currentBand)
    {
        if (currentBand.Contains("6 GHz", StringComparison.OrdinalIgnoreCase))
            return true;
        if (supportedRadioTypes.Contains("802.11be", StringComparison.OrdinalIgnoreCase))
            return true;

        string name = adapterName ?? string.Empty;
        string[] known6GhzMarkers =
        {
            "6E", "Wi-Fi 7", "AX210", "AX211", "AX411", "AX1675", "AX1690",
            "BE200", "BE202", "MT7922", "MT7925", "RZ616", "RTL8852CE", "RTL8922", "WCN685", "QCNCM865"
        };
        return known6GhzMarkers.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeBandLabel(string raw)
    {
        if (raw.Contains("6", StringComparison.OrdinalIgnoreCase) && !raw.Contains("2.4"))
            return "6 GHz";
        if (raw.Contains("5", StringComparison.OrdinalIgnoreCase))
            return "5 GHz";
        if (raw.Contains("2.4", StringComparison.OrdinalIgnoreCase))
            return "2.4 GHz";
        return raw;
    }

    private static string InferBandFromChannel(int channel, string radio)
    {
        if (channel is >= 1 and <= 14) return "2.4 GHz";
        if (channel is >= 32 and <= 177) return "5 GHz";
        if (radio.Contains("be", StringComparison.OrdinalIgnoreCase) || radio.Contains("6E", StringComparison.OrdinalIgnoreCase))
            return "6 GHz";
        return "5 GHz";
    }

    private static string FormatWifiStandard(string radioType) => radioType.Trim() switch
    {
        "802.11be" => "802.11be (Wi-Fi 7)",
        "802.11ax" => "802.11ax (Wi-Fi 6 / 6E)",
        "802.11ac" => "802.11ac (Wi-Fi 5)",
        "802.11n" => "802.11n (Wi-Fi 4)",
        "802.11g" => "802.11g",
        "802.11a" => "802.11a",
        "802.11b" => "802.11b",
        var other => string.IsNullOrWhiteSpace(other) ? "Unknown" : other
    };

    // =========================================================================
    // B. REAL-TIME WI-FI SIGNAL & LATENCY MONITORING
    // =========================================================================

    public async Task<WifiMonitorSample> SampleWifiRealtimeAsync(
        WifiAdapterDiagnostics? currentDiag = null,
        bool isRobloxRunning = false,
        CancellationToken ct = default)
    {
        var diag = currentDiag ?? await GetWifiDiagnosticsAsync(ct);

        double? gwMs = null;
        double jitter = 0;
        double loss = 0;

        string? gatewayIp = diag.GatewayAddress
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(gatewayIp) && gatewayIp != "—")
        {
            var gwSummary = await _networkDiagnostics.ProbeLatencyAsync(gatewayIp, 0, null, count: 3, timeoutMs: 1000, intervalMs: 60, ct: ct);
            if (gwSummary.Received > 0)
            {
                gwMs = gwSummary.MedianMs;
                jitter = gwSummary.JitterMs ?? 0;
                loss = gwSummary.PacketLossPercent;
            }
            else
            {
                loss = 100;
            }
        }

        double? inetMs = null;
        var inetSummary = await _networkDiagnostics.ProbeLatencyAsync("1.1.1.1", 443, null, count: 2, timeoutMs: 1200, intervalMs: 60, ct: ct);
        if (inetSummary.Received > 0)
            inetMs = inetSummary.MedianMs;

        // Compute transparent 0-100 connection stability score from live measurements
        double score = 100.0;
        if (!diag.IsConnected) score = 0;
        else
        {
            if (diag.SignalStrengthPercent < 50) score -= (50 - diag.SignalStrengthPercent) * 0.8;
            if (gwMs is > 5) score -= Math.Min(30, (gwMs.Value - 5) * 1.2);
            score -= Math.Min(30, jitter * 2.0);
            score -= Math.Min(40, loss * 1.5);
            score = Math.Clamp(Math.Round(score, 0), 0, 100);
        }

        string label = score switch
        {
            >= 85 => "Excellent",
            >= 70 => "Good",
            >= 50 => "Fair",
            > 0 => "Unstable",
            _ => "Disconnected"
        };

        return new WifiMonitorSample
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            SignalStrengthPercent = diag.SignalStrengthPercent,
            ReceiveLinkSpeedMbps = diag.ReceiveLinkSpeedMbps,
            TransmitLinkSpeedMbps = diag.TransmitLinkSpeedMbps,
            GatewayLatencyMs = gwMs.HasValue ? Math.Round(gwMs.Value, 1) : null,
            InternetLatencyMs = inetMs.HasValue ? Math.Round(inetMs.Value, 1) : null,
            JitterMs = Math.Round(jitter, 1),
            PacketLossPercent = Math.Round(loss, 1),
            StabilityScore = score,
            StabilityLabel = label,
            IsRobloxRunning = isRobloxRunning
        };
    }

    // =========================================================================
    // C. WI-FI BAND OPTIMIZATION (SAFE RECOMMENDATION ENGINE)
    // =========================================================================

    public WifiBandRecommendation ComputeBandRecommendation(
        WifiAdapterDiagnostics diag,
        WifiChannelAnalysisReport? channelReport = null)
    {
        bool networkHas6Ghz = channelReport?.NearbyNetworks.Any(n =>
            n.FrequencyBand.Equals("6 GHz", StringComparison.OrdinalIgnoreCase) && n.SignalStrengthPercent >= 55) == true;
        bool canOffer6Ghz = diag.Supports6Ghz && networkHas6Ghz;

        string sixGhzNote = !diag.Supports6Ghz
            ? $"6 GHz is unavailable: your adapter ({diag.AdapterName}) does not report Wi-Fi 6E / Wi-Fi 7 6 GHz support."
            : networkHas6Ghz
                ? "6 GHz is supported by both your adapter and a nearby 6 GHz access point."
                : "Your adapter supports 6 GHz, but no nearby 6 GHz network was detected in the latest scan.";

        if (!diag.IsConnected)
        {
            return new WifiBandRecommendation
            {
                RecommendedPreference = WifiBandPreference.NoPreference,
                RecommendedBandLabel = "No Preference (Not Connected)",
                Reasoning = "Connect to a Wi-Fi network first so signal quality and interference can be measured before recommending a frequency band.",
                CanOffer6Ghz = canOffer6Ghz,
                SixGhzAvailabilityNote = sixGhzNote
            };
        }

        int sig = diag.SignalStrengthPercent;
        bool weakSignal = sig < 50 || (diag.RssiDbm.HasValue && diag.RssiDbm.Value < -76);
        bool strongSignal = sig >= 60 && (!diag.RssiDbm.HasValue || diag.RssiDbm.Value >= -72);

        if (canOffer6Ghz && strongSignal)
        {
            return new WifiBandRecommendation
            {
                RecommendedPreference = WifiBandPreference.Prefer6Ghz,
                RecommendedBandLabel = "Prefer 6 GHz (Wi-Fi 6E/7)",
                Reasoning = $"Both your adapter and nearby router support 6 GHz with strong signal ({sig}%). 6 GHz offers the lowest co-channel interference for gaming.",
                CanOffer6Ghz = true,
                SixGhzAvailabilityNote = sixGhzNote,
                SignalTooWeakFor5Ghz = false
            };
        }

        if (weakSignal)
        {
            return new WifiBandRecommendation
            {
                RecommendedPreference = WifiBandPreference.NoPreference,
                RecommendedBandLabel = "Do Not Force 5 GHz (Use No Preference or 2.4 GHz)",
                Reasoning = $"Current signal is weak ({sig}%{(diag.RssiDbm.HasValue ? $", {diag.RssiDbm} dBm" : "")}). Forcing 5 GHz at weak signal increases frame retransmissions, jitter spikes, and disconnects. Keep No Preference or use 2.4 GHz until closer to the router.",
                CanOffer6Ghz = canOffer6Ghz,
                SixGhzAvailabilityNote = sixGhzNote,
                SignalTooWeakFor5Ghz = true
            };
        }

        if (diag.Supports5Ghz && strongSignal)
        {
            int congested24 = channelReport?.NearbyNetworks.Count(n => n.FrequencyBand == "2.4 GHz") ?? 0;
            string extra = congested24 >= 3 ? $" Detected {congested24} visible 2.4 GHz APs." : "";
            return new WifiBandRecommendation
            {
                RecommendedPreference = WifiBandPreference.Prefer5Ghz,
                RecommendedBandLabel = "Prefer 5 GHz",
                Reasoning = $"Signal strength is adequate ({sig}%{(diag.RssiDbm.HasValue ? $", {diag.RssiDbm} dBm" : "")}) and your adapter supports 5 GHz.{extra} 5 GHz avoids 2.4 GHz congestion and typically delivers steadier gaming jitter.",
                CanOffer6Ghz = canOffer6Ghz,
                SixGhzAvailabilityNote = sixGhzNote,
                SignalTooWeakFor5Ghz = false
            };
        }

        return new WifiBandRecommendation
        {
            RecommendedPreference = WifiBandPreference.NoPreference,
            RecommendedBandLabel = "No Preference (Auto)",
            Reasoning = $"Signal is moderate ({sig}%). Leaving Preferred Band on No Preference lets the wireless driver choose the best available band safely.",
            CanOffer6Ghz = canOffer6Ghz,
            SixGhzAvailabilityNote = sixGhzNote,
            SignalTooWeakFor5Ghz = false
        };
    }

    // =========================================================================
    // D. ADVANCED ADAPTER SETTINGS (DYNAMIC DISCOVERY + BACKUP + POST-CHANGE TEST)
    // =========================================================================

    public async Task<IReadOnlyList<WifiAdvancedSettingItem>> GetSupportedAdapterSettingsAsync(
        string interfaceName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(interfaceName))
            return Array.Empty<WifiAdvancedSettingItem>();

        string safeIface = interfaceName.Replace("'", "''");
        string psScript =
            $"Get-NetAdapterAdvancedProperty -Name '{safeIface}' -ErrorAction SilentlyContinue | " +
            "Select-Object DisplayName, DisplayValue, RegistryKeyword, RegistryValue, ValidDisplayValues | " +
            "ConvertTo-Json -Depth 4 -Compress";

        var (code, output, _) = await RunPowerShellEncodedAsync(psScript, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(output))
            return Array.Empty<WifiAdvancedSettingItem>();

        var backups = (await _backupRepo.GetAllBackupsAsync(ct)).ToDictionary(b => b.OptimizationId, StringComparer.OrdinalIgnoreCase);
        var items = new List<WifiAdvancedSettingItem>();

        try
        {
            using var doc = JsonDocument.Parse(output.Trim());
            var elements = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { doc.RootElement };

            foreach (var el in elements)
            {
                string displayName = GetJsonStringOrJoined(el, "DisplayName");
                string displayVal = GetJsonStringOrJoined(el, "DisplayValue");
                string keyword = GetJsonStringOrJoined(el, "RegistryKeyword");
                string regVal = GetJsonStringOrJoined(el, "RegistryValue");

                var validVals = new List<string>();
                if (el.TryGetProperty("ValidDisplayValues", out var vdv))
                {
                    if (vdv.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var v in vdv.EnumerateArray())
                        {
                            string? s = v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
                            if (!string.IsNullOrWhiteSpace(s)) validVals.Add(s);
                        }
                    }
                    else if (vdv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(vdv.GetString()))
                    {
                        validVals.Add(vdv.GetString()!);
                    }
                }

                if (string.IsNullOrWhiteSpace(keyword) || validVals.Count == 0)
                    continue;

                var classified = ClassifyWifiProperty(displayName, keyword);
                if (classified is null)
                    continue;

                string backupKey = BuildWifiBackupKey(interfaceName, keyword);
                string? backedUpVal = null;
                if (backups.TryGetValue(backupKey, out var bRec))
                {
                    try { backedUpVal = JsonSerializer.Deserialize<string>(bRec.OriginalValueJson); } catch { }
                }

                items.Add(new WifiAdvancedSettingItem
                {
                    Category = classified.Value.Category,
                    DisplayName = displayName,
                    RegistryKeyword = keyword,
                    CurrentDisplayValue = displayVal,
                    SelectedDisplayValue = displayVal,
                    CurrentRegistryValue = regVal,
                    ValidDisplayValues = validVals,
                    Description = classified.Value.Description,
                    CautionNote = classified.Value.Caution,
                    HasBackup = backedUpVal is not null,
                    BackedUpDisplayValue = backedUpVal
                });
            }
        }
        catch { }

        return items.OrderBy(i => i.Category).ThenBy(i => i.DisplayName).ToList();
    }

    private static string GetJsonStringOrJoined(JsonElement el, string propName)
    {
        if (!el.TryGetProperty(propName, out var prop)) return string.Empty;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? string.Empty,
            JsonValueKind.Array => string.Join(",", prop.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ToString())),
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => prop.ToString()
        };
    }

    private static (string Category, string Description, string Caution)? ClassifyWifiProperty(string displayName, string keyword)
    {
        string combined = $"{displayName} {keyword}";

        if (combined.Contains("PreferredBand", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Preferred Band", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("BandSelection", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Band Selection", StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Preferred Band",
                "Controls whether the wireless adapter prefers 2.4 GHz, 5 GHz, 6 GHz (if supported), or automatic selection.",
                "Do not force 5 GHz / 6 GHz if signal strength is weak; test gateway jitter after changing.");
        }

        if (combined.Contains("Roam", StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Roaming Aggressiveness",
                "Determines how quickly the adapter scans and switches to a stronger access point when signal drops.",
                "Keep at driver default unless you experience unwanted AP switching drops in a multi-AP / mesh setup.");
        }

        if (combined.Contains("TxPower", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Transmit Power", StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Transmit Power",
                "Sets the wireless radio transmit power level. Higher power improves uplink stability at range but uses more battery.",
                "On Battery, prefer balanced/default power to limit heat and battery drain.");
        }

        if (combined.Contains("Power Saving", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Power Save", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("LowPowerEnable", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("UAPSDSupport", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("MIMOPowerSave", StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Wireless Power Management",
                "Driver-level wireless power saving / sleep behavior exposed by your Wi-Fi chipset.",
                "Never disabled automatically. Keep driver default on battery; test latency before & after if adjusted on AC power.");
        }

        return null;
    }

    public async Task<(OptimizationExecutionResult Result, RepeatedLatencyStats? PostChangeTest)> ApplyAdapterSettingAsync(
        string interfaceName,
        WifiAdvancedSettingItem setting,
        string newDisplayValue,
        CancellationToken ct = default)
    {
        string backupKey = BuildWifiBackupKey(interfaceName, setting.RegistryKeyword);

        if (!IsElevatedAdmin())
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.RequiresAdmin,
                Message = "Administrator privileges are required to modify Wi-Fi adapter driver properties."
            }, null);
        }

        if (string.IsNullOrWhiteSpace(newDisplayValue))
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = "No target display value selected."
            }, null);
        }

        // Verify the value is actually supported by this adapter before applying (never force unsupported values)
        var liveProps = await GetSupportedAdapterSettingsAsync(interfaceName, ct);
        var liveMatch = liveProps.FirstOrDefault(p => p.RegistryKeyword.Equals(setting.RegistryKeyword, StringComparison.OrdinalIgnoreCase));
        if (liveMatch is null)
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.Unsupported,
                Message = $"Adapter '{interfaceName}' does not expose property '{setting.RegistryKeyword}'."
            }, null);
        }

        if (!liveMatch.ValidDisplayValues.Contains(newDisplayValue, StringComparer.OrdinalIgnoreCase))
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.Unsupported,
                Message = $"Value '{newDisplayValue}' is not in the driver's supported values ({string.Join(", ", liveMatch.ValidDisplayValues)})."
            }, null);
        }

        if (liveMatch.CurrentDisplayValue.Equals(newDisplayValue, StringComparison.OrdinalIgnoreCase))
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = $"'{setting.DisplayName}' is already set to '{newDisplayValue}'."
            }, null);
        }

        // Preserve original value before first modification
        var existingBackup = await _backupRepo.GetBackupAsync(backupKey, ct);
        if (existingBackup is null)
        {
            await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
            {
                OptimizationId = backupKey,
                OriginalValueJson = JsonSerializer.Serialize(liveMatch.CurrentDisplayValue)
            }, ct);
        }

        string safeIface = interfaceName.Replace("'", "''");
        string safeKw = setting.RegistryKeyword.Replace("'", "''");
        string safeVal = newDisplayValue.Replace("'", "''");

        var (code, _, err) = await RunPowerShellEncodedAsync(
            $"Set-NetAdapterAdvancedProperty -Name '{safeIface}' -RegistryKeyword '{safeKw}' -DisplayValue '{safeVal}' -ErrorAction Stop",
            ct);

        if (code != 0)
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = $"Driver rejected change: {err.Trim()}"
            }, null);
        }

        // Wait briefly for Wi-Fi adapter to re-associate if the driver resets the link
        await Task.Delay(2500, ct);

        // Step 3: Read back ACTUAL driver configuration — NEVER claim change succeeded if driver rejected/reverted it!
        var readBackProps = await GetSupportedAdapterSettingsAsync(interfaceName, ct);
        var readBack = readBackProps.FirstOrDefault(p => p.RegistryKeyword.Equals(setting.RegistryKeyword, StringComparison.OrdinalIgnoreCase));
        if (readBack is null || !readBack.CurrentDisplayValue.Equals(newDisplayValue, StringComparison.OrdinalIgnoreCase))
        {
            string actual = readBack?.CurrentDisplayValue ?? "Unreadable";
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = setting.DisplayName,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = $"Driver did not apply '{newDisplayValue}' — actual driver read-back remains '{actual}'."
            }, null);
        }

        // Step 4 & 5: Verify current connection state (actual connected band) & run gateway latency/loss test
        var liveDiag = await GetWifiDiagnosticsAsync(ct);
        var postTest = await RunQuickGatewayVerificationAsync(ct);
        string bandNote = liveDiag.IsConnected
            ? $" Connected band: {liveDiag.FrequencyBand} (Ch {liveDiag.Channel})."
            : " Adapter reconnecting.";
        string pingNote = postTest is { IsReachable: true }
            ? $" Gateway ping: median {postTest.MedianMs:F1} ms, jitter {postTest.JitterMs:F1} ms, loss {postTest.PacketLossPercent:F0}%."
            : " Gateway settling — re-test in a few seconds.";

        return (new OptimizationExecutionResult
        {
            OptimizationId = backupKey,
            OptimizationName = setting.DisplayName,
            Outcome = OptimizationApplyOutcome.Success,
            Message = $"Verified driver read-back: '{setting.DisplayName}' = '{readBack.CurrentDisplayValue}'.{bandNote}{pingNote}"
        }, postTest);
    }

    public async Task<(OptimizationExecutionResult Result, RepeatedLatencyStats? PostChangeTest)> RestoreAdapterSettingAsync(
        string interfaceName,
        string registryKeyword,
        CancellationToken ct = default)
    {
        string backupKey = BuildWifiBackupKey(interfaceName, registryKeyword);
        var backup = await _backupRepo.GetBackupAsync(backupKey, ct);
        if (backup is null)
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = registryKeyword,
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "No backed-up value found for this Wi-Fi property."
            }, null);
        }

        if (!IsElevatedAdmin())
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = registryKeyword,
                Outcome = OptimizationApplyOutcome.RequiresAdmin,
                Message = "Administrator privileges are required to restore Wi-Fi adapter properties."
            }, null);
        }

        string? origVal = JsonSerializer.Deserialize<string>(backup.OriginalValueJson);
        if (string.IsNullOrWhiteSpace(origVal))
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = registryKeyword,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = "Invalid backup payload."
            }, null);
        }

        string safeIface = interfaceName.Replace("'", "''");
        string safeKw = registryKeyword.Replace("'", "''");
        string safeVal = origVal.Replace("'", "''");

        var (code, _, err) = await RunPowerShellEncodedAsync(
            $"Set-NetAdapterAdvancedProperty -Name '{safeIface}' -RegistryKeyword '{safeKw}' -DisplayValue '{safeVal}' -ErrorAction Stop",
            ct);

        if (code != 0)
        {
            return (new OptimizationExecutionResult
            {
                OptimizationId = backupKey,
                OptimizationName = registryKeyword,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = $"Restore failed: {err.Trim()}"
            }, null);
        }

        await _backupRepo.DeleteBackupAsync(backupKey, ct);
        await Task.Delay(2000, ct);
        var postTest = await RunQuickGatewayVerificationAsync(ct);

        return (new OptimizationExecutionResult
        {
            OptimizationId = backupKey,
            OptimizationName = registryKeyword,
            Outcome = OptimizationApplyOutcome.Success,
            Message = $"Restored '{registryKeyword}' back to original driver value '{origVal}'."
        }, postTest);
    }

    public async Task<IReadOnlyList<OptimizationExecutionResult>> RestoreAllWifiAdapterDefaultsAsync(
        string interfaceName,
        CancellationToken ct = default)
    {
        string prefix = $"wifi_prop_{interfaceName}_";
        var backups = (await _backupRepo.GetAllBackupsAsync(ct))
            .Where(b => b.OptimizationId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var results = new List<OptimizationExecutionResult>();
        foreach (var b in backups)
        {
            string kw = b.OptimizationId[prefix.Length..];
            var (res, _) = await RestoreAdapterSettingAsync(interfaceName, kw, ct);
            results.Add(res);
        }
        return results;
    }

    // =========================================================================
    // G. WI-FI GAMING PROFILES (SAFE, DYNAMIC, ROLLBACK-READY)
    // =========================================================================

    public async Task<(IReadOnlyList<OptimizationExecutionResult> Results, RepeatedLatencyStats? PostChangeTest)> ApplyWifiGamingProfileAsync(
        string interfaceName,
        WifiGamingProfileType profile,
        bool isOnAcPower,
        bool explicitBatteryConsent = false,
        CancellationToken ct = default)
    {
        var results = new List<OptimizationExecutionResult>();

        if (profile == WifiGamingProfileType.Custom)
        {
            results.Add(new OptimizationExecutionResult
            {
                OptimizationId = "wifi_profile",
                OptimizationName = "Wi-Fi Profile (Custom)",
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "Custom profile selected — adjust individual driver-supported properties manually below."
            });
            return (results, null);
        }

        if (profile == WifiGamingProfileType.GamingOnAcPower && !isOnAcPower && !explicitBatteryConsent)
        {
            results.Add(new OptimizationExecutionResult
            {
                OptimizationId = "wifi_profile",
                OptimizationName = "Wi-Fi Profile (Gaming on AC Power)",
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "Blocked: Laptop is currently on Battery. Use 'Gaming on Battery' or 'Balanced Wi-Fi', or explicitly consent to apply AC profile on battery."
            });
            return (results, null);
        }

        var diag = await GetWifiDiagnosticsAsync(ct);
        var props = await GetSupportedAdapterSettingsAsync(interfaceName, ct);
        if (props.Count == 0)
        {
            results.Add(new OptimizationExecutionResult
            {
                OptimizationId = "wifi_profile",
                OptimizationName = $"Wi-Fi Profile ({profile})",
                Outcome = OptimizationApplyOutcome.Unsupported,
                Message = $"No configurable advanced properties were exposed for adapter '{interfaceName}'."
            });
            return (results, null);
        }

        var bandRec = ComputeBandRecommendation(diag, null);

        foreach (var prop in props)
        {
            string? targetVal = SelectTargetValueForProfile(prop, profile, bandRec);
            if (targetVal is null) continue;

            var (res, _) = await ApplyAdapterSettingAsync(interfaceName, prop, targetVal, ct);
            results.Add(res);
        }

        if (results.Count == 0)
        {
            results.Add(new OptimizationExecutionResult
            {
                OptimizationId = "wifi_profile",
                OptimizationName = $"Wi-Fi Profile ({profile})",
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "Current driver settings already match safe defaults for this profile (Roaming Aggressiveness and unsupported properties were left untouched)."
            });
        }

        var postTest = await RunQuickGatewayVerificationAsync(ct);
        return (results, postTest);
    }

    private static string? SelectTargetValueForProfile(
        WifiAdvancedSettingItem prop,
        WifiGamingProfileType profile,
        WifiBandRecommendation bandRec)
    {
        // Rule: Never change Roaming Aggressiveness automatically via profile — keep driver default unless measurement justifies change
        if (prop.Category == "Roaming Aggressiveness")
            return null;

        // Rule: Never disable Windows Wi-Fi power management automatically
        if (prop.Category == "Wireless Power Management")
            return null;

        if (prop.Category == "Preferred Band" &&
            prop.RegistryKeyword.Contains("PreferredBand", StringComparison.OrdinalIgnoreCase))
        {
            if (profile == WifiGamingProfileType.BalancedWifi || bandRec.SignalTooWeakFor5Ghz)
                return prop.ValidDisplayValues.FirstOrDefault(v => v.Contains("No Preference", StringComparison.OrdinalIgnoreCase) || v.Contains("Auto", StringComparison.OrdinalIgnoreCase));

            if (bandRec.RecommendedPreference == WifiBandPreference.Prefer5Ghz)
                return prop.ValidDisplayValues.FirstOrDefault(v => v.Contains("5GHz", StringComparison.OrdinalIgnoreCase) || v.Contains("5 GHz", StringComparison.OrdinalIgnoreCase));
        }

        if (prop.Category == "Transmit Power")
        {
            if (profile == WifiGamingProfileType.GamingOnAcPower)
                return prop.ValidDisplayValues.FirstOrDefault(v => v.Contains("Highest", StringComparison.OrdinalIgnoreCase) || v.Contains("100", StringComparison.OrdinalIgnoreCase));

            if (profile == WifiGamingProfileType.GamingOnBattery || profile == WifiGamingProfileType.BalancedWifi)
                return prop.ValidDisplayValues.FirstOrDefault(v => v.Contains("Medium", StringComparison.OrdinalIgnoreCase) || v.Contains("Highest", StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    // =========================================================================
    // E. WI-FI CHANNEL ANALYSIS (NEARBY ACCESS POINTS & CONGESTION)
    // =========================================================================

    public async Task<WifiChannelAnalysisReport> ScanAndAnalyzeChannelsAsync(
        WifiAdapterDiagnostics? currentDiag = null,
        CancellationToken ct = default)
    {
        var diag = currentDiag ?? await GetWifiDiagnosticsAsync(ct);
        var (code, output, _) = await RunCommandAsync("netsh", "wlan show networks mode=bssid", ct);
        var networks = code == 0 ? ParseWlanNetworksBssidOutput(output, diag.Bssid) : new List<NearbyWifiNetwork>();

        return AnalyzeChannelCongestion(networks, diag);
    }

    /// <summary>
    /// Pure, unit-testable parser for `netsh wlan show networks mode=bssid`.
    /// </summary>
    public static List<NearbyWifiNetwork> ParseWlanNetworksBssidOutput(string rawOutput, string? connectedBssid = null)
    {
        var list = new List<NearbyWifiNetwork>();
        if (string.IsNullOrWhiteSpace(rawOutput))
            return list;

        string currentSsid = "(Hidden SSID)";
        string currentAuth = string.Empty;
        string currentEnc = string.Empty;
        NearbyWifiNetwork? currentAp = null;

        foreach (string rawLine in rawOutput.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line)) continue;

            var ssidMatch = SsidHeaderRegex().Match(line);
            if (ssidMatch.Success)
            {
                if (currentAp is not null) { list.Add(currentAp); currentAp = null; }
                string parsedSsid = ssidMatch.Groups[1].Value.Trim();
                currentSsid = string.IsNullOrWhiteSpace(parsedSsid) ? "(Hidden SSID)" : parsedSsid;
                currentAuth = string.Empty;
                currentEnc = string.Empty;
                continue;
            }

            var bssidMatch = BssidHeaderRegex().Match(line);
            if (bssidMatch.Success)
            {
                if (currentAp is not null) list.Add(currentAp);
                string bssid = bssidMatch.Groups[1].Value.Trim();
                currentAp = new NearbyWifiNetwork
                {
                    Ssid = currentSsid,
                    Bssid = bssid,
                    Security = string.IsNullOrWhiteSpace(currentEnc) ? currentAuth : $"{currentAuth} ({currentEnc})",
                    IsConnectedNetwork = !string.IsNullOrWhiteSpace(connectedBssid) &&
                                         bssid.Equals(connectedBssid, StringComparison.OrdinalIgnoreCase)
                };
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();

            if (currentAp is null)
            {
                if (key.Equals("Authentication", StringComparison.OrdinalIgnoreCase)) currentAuth = val;
                else if (key.Equals("Encryption", StringComparison.OrdinalIgnoreCase)) currentEnc = val;
            }
            else
            {
                if (key.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(val.Replace("%", "").Trim(), out int sig))
                        currentAp.SignalStrengthPercent = Math.Clamp(sig, 0, 100);
                }
                else if (key.Equals("Radio type", StringComparison.OrdinalIgnoreCase))
                {
                    currentAp.RadioType = val;
                }
                else if (key.Equals("Band", StringComparison.OrdinalIgnoreCase))
                {
                    currentAp.FrequencyBand = NormalizeBandLabel(val);
                }
                else if (key.Equals("Channel", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int ch))
                {
                    currentAp.Channel = ch;
                }
            }
        }

        if (currentAp is not null) list.Add(currentAp);

        foreach (var ap in list)
        {
            if (string.IsNullOrWhiteSpace(ap.FrequencyBand) || ap.FrequencyBand == "Unknown")
                ap.FrequencyBand = InferBandFromChannel(ap.Channel, ap.RadioType);
        }

        return list;
    }

    /// <summary>
    /// Pure, unit-testable channel congestion analyzer.
    /// Computes co-channel &amp; overlapping 2.4GHz neighbor indicators without falsely claiming RF airtime %.
    /// </summary>
    public static WifiChannelAnalysisReport AnalyzeChannelCongestion(
        IReadOnlyList<NearbyWifiNetwork> networks,
        WifiAdapterDiagnostics diag)
    {
        foreach (var ap in networks)
        {
            int same = networks.Count(other =>
                !ReferenceEquals(other, ap) &&
                other.FrequencyBand == ap.FrequencyBand &&
                other.Channel == ap.Channel);

            int overlap = 0;
            if (ap.FrequencyBand == "2.4 GHz")
            {
                overlap = networks.Count(other =>
                    !ReferenceEquals(other, ap) &&
                    other.FrequencyBand == "2.4 GHz" &&
                    other.Channel != ap.Channel &&
                    Math.Abs(other.Channel - ap.Channel) <= 3);
            }

            ap.SameChannelApCount = same;
            ap.OverlappingChannelApCount = overlap;

            int pressure = same * 2 + overlap;
            ap.CongestionIndicator = pressure switch
            {
                >= 5 => "High",
                >= 2 => "Moderate",
                _ => "Low"
            };
        }

        string currentSummary = diag.IsConnected
            ? $"Connected on {diag.FrequencyBand} · Channel {diag.Channel} ({diag.ConnectedSsid}, Signal {diag.SignalStrengthPercent}%)."
            : "Wi-Fi is currently disconnected.";

        string recommendation;
        if (!diag.IsConnected)
        {
            recommendation = "Connect to Wi-Fi and re-scan to evaluate channel congestion around your active channel.";
        }
        else if (networks.Count <= 1)
        {
            recommendation = $"Only {networks.Count} visible access point detected in Windows scan cache (Note: Windows may require Location Services permission to enumerate all neighboring BSSIDs). Current channel {diag.Channel} ({diag.FrequencyBand}) shows Low visible congestion.";
        }
        else
        {
            var myAp = networks.FirstOrDefault(n => n.IsConnectedNetwork)
                       ?? networks.FirstOrDefault(n => n.Channel == diag.Channel && n.FrequencyBand == diag.FrequencyBand);
            if (diag.FrequencyBand == "2.4 GHz" && myAp is { CongestionIndicator: "High" or "Moderate" })
            {
                recommendation = $"Your 2.4 GHz Channel {diag.Channel} shares spectrum with {myAp.SameChannelApCount} same-channel and {myAp.OverlappingChannelApCount} overlapping AP(s). Switching to 5 GHz (if signal is strong) or manually selecting a less crowded non-overlapping 2.4 GHz channel (1, 6, or 11) in your router admin page may reduce jitter.";
            }
            else if (myAp is { SameChannelApCount: >= 2 })
            {
                recommendation = $"Detected {myAp.SameChannelApCount} neighboring AP(s) on {diag.FrequencyBand} Channel {diag.Channel}. Consider selecting an unused {diag.FrequencyBand} channel manually in your router settings if you notice latency spikes.";
            }
            else
            {
                recommendation = $"Channel {diag.Channel} ({diag.FrequencyBand}) appears clean with low visible co-channel overlap ({myAp?.SameChannelApCount ?? 0} neighbor APs on same channel).";
            }
        }

        return new WifiChannelAnalysisReport
        {
            ScannedAtUtc = DateTimeOffset.UtcNow,
            NearbyNetworks = networks.OrderByDescending(n => n.IsConnectedNetwork).ThenByDescending(n => n.SignalStrengthPercent).ToList(),
            CurrentChannelSummary = currentSummary,
            Recommendation = recommendation
        };
    }

    // =========================================================================
    // F. GAMING NETWORK DIAGNOSTICS (REPEATED MEASUREMENTS & LAYER SEPARATION)
    // =========================================================================

    public async Task<WifiGamingDiagnosticsReport> RunGamingNetworkDiagnosticsAsync(
        WifiAdapterDiagnostics diag,
        bool isVpnConnected,
        string? activeVpnServerName,
        string? vpnEndpointHost,
        int vpnEndpointPort,
        int probeCount = 8,
        CancellationToken ct = default)
    {
        probeCount = Math.Clamp(probeCount, 4, 20);

        // 1. Local Wi-Fi Gateway Latency
        RepeatedLatencyStats? gatewayStats = null;
        string? gatewayIp = diag.GatewayAddress
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(gatewayIp) && gatewayIp != "—")
        {
            var gw = await _networkDiagnostics.ProbeLatencyAsync(gatewayIp, 0, null, count: probeCount, timeoutMs: 1200, intervalMs: 100, ct: ct);
            gatewayStats = ToRepeatedStats("Local Wi-Fi Gateway", gatewayIp, "Local Wi-Fi Hop (Laptop -> Router)", gw);
        }

        // 2. Internet Target Latency (1.1.1.1)
        var inet = await _networkDiagnostics.ProbeLatencyAsync("1.1.1.1", 443, null, count: probeCount, timeoutMs: 1500, intervalMs: 100, ct: ct);
        var internetStats = ToRepeatedStats("Internet Target", "1.1.1.1", "General Internet Latency (Cloudflare Anycast)", inet);

        // 3. VPN Endpoint Latency (when VPN is active)
        RepeatedLatencyStats? vpnStats = null;
        if (isVpnConnected && !string.IsNullOrWhiteSpace(vpnEndpointHost))
        {
            var vpnProbe = await _networkDiagnostics.ProbeLatencyAsync(vpnEndpointHost, vpnEndpointPort, VpnProtocol.WireGuard, count: probeCount, timeoutMs: 1500, intervalMs: 100, ct: ct);
            vpnStats = ToRepeatedStats("VPN Endpoint", $"{vpnEndpointHost}:{vpnEndpointPort}", "VPN Server Endpoint Latency", vpnProbe);
        }

        // 4. Roblox Web / API Edge Connectivity (clearly distinguished from in-game RakNet server ping)
        var rbx = await _networkDiagnostics.ProbeLatencyAsync("www.roblox.com", 443, VpnProtocol.OpenVpnTcp, count: Math.Min(probeCount, 6), timeoutMs: 2000, intervalMs: 120, ct: ct);
        var robloxStats = ToRepeatedStats("Roblox Web/API Edge", "www.roblox.com:443", "Roblox Web/API Reachability (NOT in-game RakNet server ping)", rbx);

        // 5. DNS Resolution Test
        var dnsRes = await _networkDiagnostics.TestDnsResolutionAsync("www.roblox.com", null, 3000, ct);

        // 6. Traceroute (12 hops for crisp path inspection)
        var hops = await _networkDiagnostics.RunTracerouteAsync("1.1.1.1", maxHops: 12, timeoutMs: 1500, ct: ct);

        string summary = BuildDiagnosticsSummary(gatewayStats, internetStats, vpnStats, isVpnConnected);

        return new WifiGamingDiagnosticsReport
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            WasVpnConnected = isVpnConnected,
            ActiveVpnServerName = activeVpnServerName,
            LocalWifiGatewayStats = gatewayStats,
            InternetTargetStats = internetStats,
            VpnEndpointStats = vpnStats,
            RobloxConnectivityStats = robloxStats,
            DnsResolution = dnsRes,
            TracerouteHops = hops,
            StabilitySummary = summary
        };
    }

    public static RepeatedLatencyStats ComputeRepeatedStats(
        string label,
        string target,
        string layerDescription,
        IReadOnlyList<double?> sampleRttsMs)
    {
        var valid = sampleRttsMs.Where(s => s.HasValue).Select(s => s!.Value).OrderBy(v => v).ToList();
        int sent = sampleRttsMs.Count;
        int received = valid.Count;
        double loss = sent > 0 ? Math.Round((sent - received) * 100.0 / sent, 1) : 100.0;

        if (received == 0)
        {
            return new RepeatedLatencyStats
            {
                Label = label,
                Target = target,
                LayerDescription = layerDescription,
                SamplesSent = sent,
                SamplesReceived = 0,
                PacketLossPercent = loss,
                IsReachable = false
            };
        }

        double avg = valid.Average();
        double median = received % 2 == 1
            ? valid[received / 2]
            : (valid[(received / 2) - 1] + valid[received / 2]) / 2.0;

        double jitter = 0;
        var orderedRaw = sampleRttsMs.Where(s => s.HasValue).Select(s => s!.Value).ToList();
        if (orderedRaw.Count >= 2)
        {
            double diffSum = 0;
            for (int i = 1; i < orderedRaw.Count; i++)
                diffSum += Math.Abs(orderedRaw[i] - orderedRaw[i - 1]);
            jitter = diffSum / (orderedRaw.Count - 1);
        }

        return new RepeatedLatencyStats
        {
            Label = label,
            Target = target,
            LayerDescription = layerDescription,
            SamplesSent = sent,
            SamplesReceived = received,
            AverageMs = Math.Round(avg, 1),
            MedianMs = Math.Round(median, 1),
            MinMs = Math.Round(valid.First(), 1),
            MaxMs = Math.Round(valid.Last(), 1),
            JitterMs = Math.Round(jitter, 1),
            PacketLossPercent = loss,
            IsReachable = true
        };
    }

    private static RepeatedLatencyStats ToRepeatedStats(string label, string target, string layerDesc, LatencySummary s) => new()
    {
        Label = label,
        Target = target,
        LayerDescription = layerDesc,
        SamplesSent = s.Sent,
        SamplesReceived = s.Received,
        AverageMs = Math.Round(s.AverageMs ?? 0, 1),
        MedianMs = Math.Round(s.MedianMs ?? 0, 1),
        MinMs = Math.Round(s.MinMs ?? 0, 1),
        MaxMs = Math.Round(s.MaxMs ?? 0, 1),
        JitterMs = Math.Round(s.JitterMs ?? 0, 1),
        PacketLossPercent = Math.Round(s.PacketLossPercent, 1),
        IsReachable = s.Received > 0
    };

    private static string BuildDiagnosticsSummary(
        RepeatedLatencyStats? gw,
        RepeatedLatencyStats? inet,
        RepeatedLatencyStats? vpn,
        bool isVpn)
    {
        var parts = new List<string>();
        if (gw is { IsReachable: true })
        {
            string gwHealth = gw.MedianMs <= 4 && gw.JitterMs <= 3 && gw.PacketLossPercent == 0
                ? "Clean local Wi-Fi link"
                : gw.PacketLossPercent > 0 || gw.JitterMs > 8
                    ? "Local Wi-Fi jitter/loss detected — check signal strength or interference"
                    : "Acceptable local Wi-Fi hop";
            parts.Add($"Wi-Fi Gateway: med {gw.MedianMs:F1}ms (jitter {gw.JitterMs:F1}ms, loss {gw.PacketLossPercent:F0}%) — {gwHealth}.");
        }
        if (inet is { IsReachable: true })
            parts.Add($"Internet (1.1.1.1): med {inet.MedianMs:F1}ms, avg {inet.AverageMs:F1}ms, min/max {inet.MinMs:F1}/{inet.MaxMs:F1}ms.");
        if (isVpn && vpn is { IsReachable: true })
            parts.Add($"VPN Endpoint: med {vpn.MedianMs:F1}ms (jitter {vpn.JitterMs:F1}ms).");

        return parts.Count > 0 ? string.Join(" ", parts) : "Network targets could not be reached.";
    }

    private async Task<RepeatedLatencyStats?> RunQuickGatewayVerificationAsync(CancellationToken ct)
    {
        var diag = await GetWifiDiagnosticsAsync(ct);
        string? gw = diag.GatewayAddress
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(gw) || gw == "—") return null;

        var probe = await _networkDiagnostics.ProbeLatencyAsync(gw, 0, null, count: 4, timeoutMs: 1200, intervalMs: 100, ct: ct);
        return ToRepeatedStats("Post-Change Gateway Check", gw, "Local Wi-Fi Verification", probe);
    }

    private static string BuildWifiBackupKey(string interfaceName, string registryKeyword) =>
        $"wifi_prop_{interfaceName}_{registryKeyword}";

    private static Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellEncodedAsync(string script, CancellationToken ct)
    {
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        return RunCommandAsync("powershell", $"-NoProfile -NonInteractive -EncodedCommand {encoded}", ct);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCommandAsync(string exe, string args, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await outTask, await errTask);
    }

    [GeneratedRegex(@"^SSID\s+\d+\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SsidHeaderRegex();

    [GeneratedRegex(@"^BSSID\s+\d+\s*:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex BssidHeaderRegex();
}
