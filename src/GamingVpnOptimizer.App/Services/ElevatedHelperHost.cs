using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Network;
using GamingVpnOptimizer.Optimizer;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Headless single-operation elevated helper runner invoked via:
///   GamingVpnOptimizer.exe --elevated-helper &lt;pipeName&gt; &lt;dpapiTokenFile&gt;
/// Verifies Administrator privileges and the DPAPI-protected one-time auth token,
/// performs ONLY the single allowlisted operation, writes JSON result, and exits.
/// </summary>
public static class ElevatedHelperHost
{
    public static async Task<int> RunAsync(string pipeName, string tokenFile)
    {
        try
        {
            // Verify we are actually running elevated
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
                return 5; // ACCESS_DENIED

            if (!File.Exists(tokenFile))
                return 2;

            byte[] protectedBytes = await File.ReadAllBytesAsync(tokenFile);
            string expectedToken = Encoding.UTF8.GetString(
                ProtectedData.Unprotect(protectedBytes, Encoding.UTF8.GetBytes(pipeName), DataProtectionScope.CurrentUser));

            // Immediately delete one-time token file after reading
            try { File.Delete(tokenFile); } catch { }

            using var pipeClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipeClient.ConnectAsync(15000);

            using var reader = new StreamReader(pipeClient, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(pipeClient, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

            string? line = await reader.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(line))
                return 1;

            var req = JsonSerializer.Deserialize<ElevatedOperationRequest>(line);
            if (req is null || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(req.AuthToken),
                    Encoding.UTF8.GetBytes(expectedToken)))
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new ElevatedOperationResponse
                {
                    Success = false,
                    Outcome = OptimizationApplyOutcome.RequiresAdmin,
                    Message = "Elevated helper authentication failed."
                }));
                return 5;
            }

            var response = await ExecuteAllowlistedOperationAsync(req);
            await writer.WriteLineAsync(JsonSerializer.Serialize(response));
            return response.Success ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }

    private static async Task<ElevatedOperationResponse> ExecuteAllowlistedOperationAsync(ElevatedOperationRequest req)
    {
        var paths = new AppPaths();
        var db = new SqliteDatabaseContext(paths);
        await db.InitializeSchemaAsync();
        var backupRepo = new SqliteOptimizationBackupRepository(db);
        var optimizer = new WindowsOptimizerService(backupRepo);
        var netDiag = new NetworkDiagnosticsService();
        var wifi = new WifiOptimizerService(backupRepo, netDiag);

        switch (req.Operation)
        {
            case "apply_optimization":
            {
                string id = req.Parameters.GetValueOrDefault("id", string.Empty);
                var res = await optimizer.ApplySingleAsync(id);
                return FromExecutionResult(res);
            }
            case "restore_optimization":
            {
                string id = req.Parameters.GetValueOrDefault("id", string.Empty);
                var res = await optimizer.RestoreSingleAsync(id);
                return FromExecutionResult(res);
            }
            case "apply_dns":
            {
                string adapter = req.Parameters.GetValueOrDefault("adapter", string.Empty);
                var preset = new DnsProviderPreset
                {
                    Id = req.Parameters.GetValueOrDefault("presetId", "custom"),
                    Name = req.Parameters.GetValueOrDefault("presetName", "DNS"),
                    PrimaryIpv4 = req.Parameters.GetValueOrDefault("primary", string.Empty),
                    SecondaryIpv4 = req.Parameters.GetValueOrDefault("secondary", string.Empty)
                };
                var res = await optimizer.ApplyDnsPresetAsync(adapter, preset);
                return FromExecutionResult(res);
            }
            case "restore_dns":
            {
                string adapter = req.Parameters.GetValueOrDefault("adapter", string.Empty);
                var res = await optimizer.RestoreDnsAsync(adapter);
                return FromExecutionResult(res);
            }
            case "network_reset":
            {
                var res = await optimizer.ExecuteNetworkResetAsync();
                return FromExecutionResult(res);
            }
            case "cleanup_categories":
            {
                string csv = req.Parameters.GetValueOrDefault("categories", string.Empty);
                var ids = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var report = await optimizer.ExecuteSafeCleanupAsync(ids);
                return new ElevatedOperationResponse
                {
                    Success = true,
                    Outcome = OptimizationApplyOutcome.Success,
                    Message = $"Cleaned {report.FilesDeleted} file(s), freed {report.MegabytesFreed:F2} MB.",
                    DetailsJson = JsonSerializer.Serialize(report)
                };
            }
            case "set_wifi_property":
            {
                string iface = req.Parameters.GetValueOrDefault("interfaceName", "Wi-Fi");
                string keyword = req.Parameters.GetValueOrDefault("keyword", string.Empty);
                string displayName = req.Parameters.GetValueOrDefault("displayName", keyword);
                string currentVal = req.Parameters.GetValueOrDefault("currentValue", string.Empty);
                string newVal = req.Parameters.GetValueOrDefault("newValue", string.Empty);
                var setting = new WifiAdvancedSettingItem
                {
                    RegistryKeyword = keyword,
                    DisplayName = displayName,
                    CurrentDisplayValue = currentVal
                };
                var (res, postTest) = await wifi.ApplyAdapterSettingAsync(iface, setting, newVal);
                var resp = FromExecutionResult(res);
                if (postTest is not null)
                    resp.DetailsJson = JsonSerializer.Serialize(postTest);
                return resp;
            }
            case "restore_wifi_property":
            {
                string iface = req.Parameters.GetValueOrDefault("interfaceName", "Wi-Fi");
                string keyword = req.Parameters.GetValueOrDefault("keyword", string.Empty);
                var (res, postTest) = await wifi.RestoreAdapterSettingAsync(iface, keyword);
                var resp = FromExecutionResult(res);
                if (postTest is not null)
                    resp.DetailsJson = JsonSerializer.Serialize(postTest);
                return resp;
            }
            case "restore_all_wifi_defaults":
            {
                string iface = req.Parameters.GetValueOrDefault("interfaceName", "Wi-Fi");
                var results = await wifi.RestoreAllWifiAdapterDefaultsAsync(iface);
                bool anyOk = results.Any(r => r.Outcome == OptimizationApplyOutcome.Success);
                return new ElevatedOperationResponse
                {
                    Success = results.Count == 0 || anyOk,
                    Outcome = results.Count == 0 ? OptimizationApplyOutcome.NoChangeNeeded : (anyOk ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed),
                    Message = results.Count == 0 ? "No backed-up Wi-Fi adapter settings found." : $"Processed {results.Count} Wi-Fi adapter setting(s).",
                    DetailsJson = JsonSerializer.Serialize(results)
                };
            }
            case "apply_wifi_profile":
            {
                string iface = req.Parameters.GetValueOrDefault("interfaceName", "Wi-Fi");
                Enum.TryParse<WifiGamingProfileType>(req.Parameters.GetValueOrDefault("profile", "BalancedWifi"), out var profile);
                bool isOnAc = bool.TryParse(req.Parameters.GetValueOrDefault("isOnAc", "true"), out bool ac) && ac;
                bool consent = bool.TryParse(req.Parameters.GetValueOrDefault("batteryConsent", "false"), out bool bc) && bc;
                var (results, postTest) = await wifi.ApplyWifiGamingProfileAsync(iface, profile, isOnAc, consent);
                bool allOk = results.All(r => r.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.NoChangeNeeded or OptimizationApplyOutcome.Unsupported);
                return new ElevatedOperationResponse
                {
                    Success = allOk,
                    Outcome = allOk ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
                    Message = $"Applied Wi-Fi profile '{profile}' ({results.Count} item(s)).",
                    DetailsJson = JsonSerializer.Serialize(new { Results = results, PostChangeTest = postTest })
                };
            }
            default:
                return new ElevatedOperationResponse
                {
                    Success = false,
                    Outcome = OptimizationApplyOutcome.Unsupported,
                    Message = $"Unknown elevated operation '{req.Operation}'."
                };
        }
    }

    private static ElevatedOperationResponse FromExecutionResult(OptimizationExecutionResult res) => new()
    {
        Success = res.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.NoChangeNeeded or OptimizationApplyOutcome.RebootRequired,
        Outcome = res.Outcome,
        Message = res.Message,
        DetailsJson = JsonSerializer.Serialize(res)
    };
}
