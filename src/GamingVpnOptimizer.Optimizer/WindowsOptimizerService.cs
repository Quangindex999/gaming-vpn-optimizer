using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using Microsoft.Win32;

namespace GamingVpnOptimizer.Optimizer;

/// <summary>
/// Safe, reversible Windows 10/11 Gaming &amp; Network Optimizer.
/// Strictly NEVER disables Windows Defender, Windows Firewall, Windows Update, or VBS,
/// and never applies unverified speculative TCP registry hacks.
/// </summary>
public sealed partial class WindowsOptimizerService : IWindowsOptimizerService
{
    private const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string BalancedPowerGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string PowerSaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";
    private const string GameBarRegPath = @"Software\Microsoft\GameBar";
    private const string GameDvrRegPath = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string GameConfigStoreRegPath = @"System\GameConfigStore";
    private const string VisualEffectsRegPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";
    private const string BackgroundAppsRegPath = @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications";
    private const string GraphicsDriversRegPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string GraphicsDriversFeatureUsageRegPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers\FeatureSetUsage";
    private const string UserRunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UserRunDisabledRegPath = @"Software\GamingVpnOptimizer\DisabledStartupBackup";

    private readonly IOptimizationBackupRepository _backupRepo;

    public WindowsOptimizerService(IOptimizationBackupRepository backupRepo)
    {
        _backupRepo = backupRepo;
    }

    public bool IsElevatedAdministrator()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<OptimizationItem>> InspectSystemAsync(CancellationToken ct = default)
    {
        var backups = (await _backupRepo.GetAllBackupsAsync(ct)).ToDictionary(b => b.OptimizationId);
        var items = new List<OptimizationItem>();

        // 1. Windows Game Mode (HKCU - no Admin required)
        int? gameModeVal = ReadDword(Registry.CurrentUser, GameBarRegPath, "AutoGameModeEnabled");
        bool gameModeEnabled = gameModeVal is null or 1;
        items.Add(new OptimizationItem
        {
            Id = "game_mode",
            Name = "Windows Game Mode",
            Description = "Enables Windows built-in Game Mode to prioritize foreground game threads and suppress update restarts during gameplay.",
            ExpectedImpact = "Reduces background scheduling interruptions on supported Windows 10/11 systems.",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = false,
            IsSupportedOnSystem = true,
            IsCurrentlyEnabled = gameModeEnabled,
            CurrentStateSummary = gameModeEnabled ? "Enabled" : "Disabled",
            IsSelected = gameModeEnabled,
            HasBackup = backups.ContainsKey("game_mode"),
            RiskLevel = "Safe"
        });

        // 2. High Performance Power Plan
        var (activeGuid, activeName, hasHighPerf) = await InspectPowerPlansAsync(ct);
        bool highPerfActive = string.Equals(activeGuid, HighPerfGuid, StringComparison.OrdinalIgnoreCase);
        items.Add(new OptimizationItem
        {
            Id = "power_plan_high_perf",
            Name = "High Performance Power Plan",
            Description = "Switches Windows power plan to High Performance to reduce aggressive CPU frequency down-clocking while gaming.",
            ExpectedImpact = "More consistent CPU clock responsiveness (increases power draw on laptops).",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = false,
            IsSupportedOnSystem = hasHighPerf,
            UnsupportedReason = hasHighPerf ? null : "This PC uses Modern Standby (S0ix) where Windows hides the legacy High Performance power scheme.",
            IsCurrentlyEnabled = highPerfActive,
            CurrentStateSummary = activeName ?? "Unknown",
            IsSelected = hasHighPerf && highPerfActive,
            HasBackup = backups.ContainsKey("power_plan_high_perf"),
            RiskLevel = "Safe"
        });

        // 3. Limit Background UWP Apps (HKCU - safe user setting)
        int? bgDisabledVal = ReadDword(Registry.CurrentUser, BackgroundAppsRegPath, "GlobalUserDisabled");
        bool bgLimited = bgDisabledVal == 1;
        items.Add(new OptimizationItem
        {
            Id = "background_apps",
            Name = "Limit Unnecessary Background Apps",
            Description = "Sets the Windows user privacy preference to prevent idle Microsoft Store / UWP apps from running in the background.",
            ExpectedImpact = "Reduces background CPU/network chatter without disabling security or Windows Update.",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = false,
            IsSupportedOnSystem = true,
            IsCurrentlyEnabled = bgLimited,
            CurrentStateSummary = bgLimited ? "Background apps limited" : "Background apps allowed",
            IsSelected = bgLimited,
            HasBackup = backups.ContainsKey("background_apps"),
            RiskLevel = "Safe"
        });

        // 3b. Disable Xbox Game DVR / Background Recording (HKCU - safe user setting)
        int? appCaptureVal = ReadDword(Registry.CurrentUser, GameDvrRegPath, "AppCaptureEnabled");
        int? gameDvrStoreVal = ReadDword(Registry.CurrentUser, GameConfigStoreRegPath, "GameDVR_Enabled");
        bool dvrDisabled = appCaptureVal == 0 || gameDvrStoreVal == 0;
        items.Add(new OptimizationItem
        {
            Id = "xbox_game_dvr",
            Name = "Disable Xbox Background Recording (Game DVR)",
            Description = "Disables passive background gameplay capture in Windows Game DVR when you are not recording clips.",
            ExpectedImpact = "May reduce GPU encoder and memory overhead during gaming; does not guarantee higher FPS on every PC.",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = false,
            IsSupportedOnSystem = true,
            IsCurrentlyEnabled = dvrDisabled,
            CurrentStateSummary = dvrDisabled ? "Background Capture Disabled" : "Enabled / System Default",
            IsSelected = dvrDisabled,
            HasBackup = backups.ContainsKey("xbox_game_dvr"),
            RiskLevel = "Safe"
        });

        // 3c. Configure Windows Visual Effects for Performance (HKCU - safe user setting)
        int? visualFxVal = ReadDword(Registry.CurrentUser, VisualEffectsRegPath, "VisualFXSetting");
        bool visualFxBestPerf = visualFxVal == 2;
        items.Add(new OptimizationItem
        {
            Id = "visual_effects",
            Name = "Windows Visual Effects (Performance Mode)",
            Description = "Sets Windows visual effects preference to Adjust for Best Performance to reduce desktop animation overhead.",
            ExpectedImpact = "May improve desktop responsiveness on lower-spec laptops; results vary and are fully reversible.",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = false,
            IsSupportedOnSystem = true,
            IsCurrentlyEnabled = visualFxBestPerf,
            CurrentStateSummary = visualFxVal switch
            {
                0 => "Let Windows Choose",
                1 => "Best Appearance",
                2 => "Best Performance",
                3 => "Custom",
                _ => "System Default"
            },
            IsSelected = visualFxBestPerf,
            HasBackup = backups.ContainsKey("visual_effects"),
            RiskLevel = "Safe"
        });

        // 4. Hardware-Accelerated GPU Scheduling (HAGS)
        int? wddmMax = ReadDword(Registry.LocalMachine, GraphicsDriversFeatureUsageRegPath, "WddmVersion_Max");
        bool supportsHags = Environment.OSVersion.Version.Build >= 19041 && (wddmMax is null or >= 2700);
        int? hagsVal = ReadDword(Registry.LocalMachine, GraphicsDriversRegPath, "HwSchMode");
        bool win11DefaultEnabled = hagsVal is null && Environment.OSVersion.Version.Build >= 22000 && (wddmMax is >= 2700);
        bool hagsEnabled = hagsVal == 2 || win11DefaultEnabled;
        items.Add(new OptimizationItem
        {
            Id = "hags",
            Name = "Hardware-Accelerated GPU Scheduling (HAGS)",
            Description = "Allows supported WDDM 2.7+ GPUs to manage their own video memory scheduling. Requires a Windows reboot if changed.",
            ExpectedImpact = "May reduce frame-scheduling latency on supported GPUs; results vary by driver and game and are not guaranteed.",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = true,
            RequiresReboot = true,
            IsSupportedOnSystem = supportsHags,
            UnsupportedReason = supportsHags ? null : "Requires Windows 10 version 2004 (Build 19041) or Windows 11 with a WDDM 2.7+ GPU driver.",
            IsCurrentlyEnabled = hagsEnabled,
            CurrentStateSummary = hagsVal switch
            {
                2 => "Enabled",
                1 => "Disabled",
                _ => win11DefaultEnabled ? $"Enabled (Win11 Default, WDDM {wddmMax / 1000.0:F1})" : "System Default"
            },
            IsSelected = supportsHags && hagsEnabled,
            HasBackup = backups.ContainsKey("hags"),
            RiskLevel = "Low (Reboot required)"
        });

        // 5. Disable Network Adapter Power Saving
        var primaryNic = GetPrimaryPhysicalAdapterName();
        items.Add(new OptimizationItem
        {
            Id = "nic_power_saving",
            Name = "Disable Network Adapter Power Saving",
            Description = "Disables Energy-Efficient Ethernet / selective power saving on the primary physical network adapter to avoid idle wake latency spikes.",
            ExpectedImpact = "Prevents adapter sleep micro-stutters on Ethernet/Wi-Fi during gaming.",
            Category = OptimizationCategory.Network,
            RequiresAdmin = true,
            IsSupportedOnSystem = primaryNic is not null,
            UnsupportedReason = primaryNic is null ? "No active physical Ethernet or Wi-Fi adapter detected." : null,
            IsCurrentlyEnabled = backups.ContainsKey("nic_power_saving"),
            CurrentStateSummary = primaryNic is not null ? $"Adapter: {primaryNic}" : "No active adapter",
            IsSelected = primaryNic is not null && backups.ContainsKey("nic_power_saving"),
            HasBackup = backups.ContainsKey("nic_power_saving"),
            RiskLevel = "Safe (Admin)"
        });

        // 6. Flush DNS Cache
        items.Add(new OptimizationItem
        {
            Id = "flush_dns",
            Name = "Flush Windows DNS Resolver Cache",
            Description = "Clears stale cached DNS entries via 'ipconfig /flushdns' so fresh VPN or gaming endpoints resolve cleanly.",
            ExpectedImpact = "Resolves stale hostname routes immediately; zero side effects.",
            Category = OptimizationCategory.Network,
            RequiresAdmin = false,
            IsSupportedOnSystem = true,
            IsActionOnly = true,
            IsCurrentlyEnabled = false,
            CurrentStateSummary = "On-demand maintenance action",
            IsSelected = false,
            HasBackup = false,
            RiskLevel = "Safe"
        });

        // 7. Clear Safe Temporary Files
        var (tempCount, tempMb) = MeasureCleanableTempFiles();
        items.Add(new OptimizationItem
        {
            Id = "clear_temp",
            Name = "Clear Safe Temporary Files",
            Description = "Removes unlocked temporary files older than 24 hours in your user %TEMP% directory.",
            ExpectedImpact = "Frees disk space safely without touching active application files.",
            Category = OptimizationCategory.Gaming,
            RequiresAdmin = false,
            IsSupportedOnSystem = true,
            IsActionOnly = true,
            IsCurrentlyEnabled = false,
            CurrentStateSummary = $"{tempCount} cleanable file(s) (~{tempMb:F1} MB)",
            IsSelected = false,
            HasBackup = false,
            RiskLevel = "Safe"
        });

        return items;
    }

    public IReadOnlyList<string> GetProfileOptimizationIds(OptimizationProfileType profile) => profile switch
    {
        OptimizationProfileType.Balanced => new[] { "game_mode", "flush_dns" },
        OptimizationProfileType.Gaming => new[] { "game_mode", "background_apps", "xbox_game_dvr", "flush_dns", "clear_temp" },
        OptimizationProfileType.MaximumPerformance => new[] { "game_mode", "power_plan_high_perf", "background_apps", "xbox_game_dvr", "visual_effects", "hags", "nic_power_saving", "flush_dns", "clear_temp" },
        _ => Array.Empty<string>()
    };

    public async Task<OptimizationExecutionResult> ApplySingleAsync(string optimizationId, CancellationToken ct = default)
    {
        return optimizationId switch
        {
            "game_mode" => await ApplyRegistryDwordAsync("game_mode", "Windows Game Mode", Registry.CurrentUser, GameBarRegPath, "AutoGameModeEnabled", 1, requiresAdmin: false, requiresReboot: false, ct),
            "background_apps" => await ApplyRegistryDwordAsync("background_apps", "Limit Background Apps", Registry.CurrentUser, BackgroundAppsRegPath, "GlobalUserDisabled", 1, requiresAdmin: false, requiresReboot: false, ct),
            "xbox_game_dvr" => await ApplyDisableXboxGameDvrAsync(ct),
            "visual_effects" => await ApplyRegistryDwordAsync("visual_effects", "Windows Visual Effects (Performance)", Registry.CurrentUser, VisualEffectsRegPath, "VisualFXSetting", 2, requiresAdmin: false, requiresReboot: false, ct),
            "hags" => await ApplyRegistryDwordAsync("hags", "Hardware-Accelerated GPU Scheduling", Registry.LocalMachine, GraphicsDriversRegPath, "HwSchMode", 2, requiresAdmin: true, requiresReboot: true, ct),
            "power_plan_high_perf" => await ApplyHighPerformancePowerPlanAsync(ct),
            "nic_power_saving" => await ApplyDisableNicPowerSavingAsync(ct),
            "flush_dns" => await ApplyFlushDnsAsync(ct),
            "clear_temp" => ApplyClearTempFiles(),
            _ => new OptimizationExecutionResult { OptimizationId = optimizationId, OptimizationName = optimizationId, Outcome = OptimizationApplyOutcome.Unsupported, Message = "Unknown optimization ID." }
        };
    }

    public async Task<OptimizationExecutionResult> RestoreSingleAsync(string optimizationId, CancellationToken ct = default)
    {
        var backup = await _backupRepo.GetBackupAsync(optimizationId, ct);
        if (backup is null)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = optimizationId,
                OptimizationName = optimizationId,
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "No saved backup found for this setting."
            };
        }

        var result = optimizationId switch
        {
            "game_mode" => RestoreRegistryDword(optimizationId, "Windows Game Mode", Registry.CurrentUser, GameBarRegPath, "AutoGameModeEnabled", backup.OriginalValueJson, requiresAdmin: false),
            "background_apps" => RestoreRegistryDword(optimizationId, "Limit Background Apps", Registry.CurrentUser, BackgroundAppsRegPath, "GlobalUserDisabled", backup.OriginalValueJson, requiresAdmin: false),
            "xbox_game_dvr" => RestoreXboxGameDvr(backup.OriginalValueJson),
            "visual_effects" => RestoreRegistryDword(optimizationId, "Windows Visual Effects", Registry.CurrentUser, VisualEffectsRegPath, "VisualFXSetting", backup.OriginalValueJson, requiresAdmin: false),
            "hags" => RestoreRegistryDword(optimizationId, "Hardware-Accelerated GPU Scheduling", Registry.LocalMachine, GraphicsDriversRegPath, "HwSchMode", backup.OriginalValueJson, requiresAdmin: true),
            "power_plan_high_perf" => await RestorePowerPlanAsync(backup.OriginalValueJson, ct),
            "laptop_power_plan" => await RestorePowerPlanAsync(backup.OriginalValueJson, ct),
            "nic_power_saving" => await RestoreNicPowerSavingAsync(backup.OriginalValueJson, ct),
            _ => new OptimizationExecutionResult { OptimizationId = optimizationId, OptimizationName = optimizationId, Outcome = OptimizationApplyOutcome.Unsupported, Message = "Restore not applicable." }
        };

        if (result.Outcome is OptimizationApplyOutcome.Success or OptimizationApplyOutcome.RebootRequired)
        {
            await _backupRepo.DeleteBackupAsync(optimizationId, ct);
        }

        return result;
    }

    public async Task<IReadOnlyList<OptimizationExecutionResult>> ApplyBatchAsync(IEnumerable<string> optimizationIds, CancellationToken ct = default)
    {
        var results = new List<OptimizationExecutionResult>();
        foreach (string id in optimizationIds.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await ApplySingleAsync(id, ct));
        }
        return results;
    }

    public async Task<IReadOnlyList<OptimizationExecutionResult>> RestoreAllBackedUpAsync(CancellationToken ct = default)
    {
        var backups = await _backupRepo.GetAllBackupsAsync(ct);
        var results = new List<OptimizationExecutionResult>();
        foreach (var b in backups)
        {
            if (b.OptimizationId.StartsWith("dns_"))
            {
                string adapter = b.OptimizationId["dns_".Length..];
                results.Add(await RestoreDnsAsync(adapter, ct));
            }
            else
            {
                results.Add(await RestoreSingleAsync(b.OptimizationId, ct));
            }
        }
        return results;
    }

    public IReadOnlyList<DnsProviderPreset> GetTrustedDnsPresets() => new[]
    {
        new DnsProviderPreset { Id = "dhcp", Name = "Automatic (ISP / DHCP Default)", PrimaryIpv4 = "", SecondaryIpv4 = "", Description = "Uses DNS servers automatically assigned by your router or VPN." },
        new DnsProviderPreset { Id = "cloudflare", Name = "Cloudflare DNS (1.1.1.1)", PrimaryIpv4 = "1.1.1.1", SecondaryIpv4 = "1.0.0.1", Description = "Fast, privacy-focused global Anycast DNS with low latency in Asia." },
        new DnsProviderPreset { Id = "google", Name = "Google Public DNS (8.8.8.8)", PrimaryIpv4 = "8.8.8.8", SecondaryIpv4 = "8.8.4.4", Description = "Widely available Anycast DNS with strong SEA peering." },
        new DnsProviderPreset { Id = "quad9", Name = "Quad9 Security DNS (9.9.9.9)", PrimaryIpv4 = "9.9.9.9", SecondaryIpv4 = "149.112.112.112", Description = "Security-filtered DNS blocking known malicious domains." },
        new DnsProviderPreset { Id = "opendns", Name = "Cisco OpenDNS (208.67.222.222)", PrimaryIpv4 = "208.67.222.222", SecondaryIpv4 = "208.67.220.220", Description = "Reliable public DNS resolver." }
    };

    public async Task<OptimizationExecutionResult> ApplyDnsPresetAsync(string adapterName, DnsProviderPreset preset, CancellationToken ct = default)
    {
        if (!IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = $"dns_{adapterName}", OptimizationName = "DNS Configuration", Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges are required to modify adapter DNS settings." };

        if (string.IsNullOrWhiteSpace(adapterName))
            return new OptimizationExecutionResult { OptimizationId = "dns", OptimizationName = "DNS Configuration", Outcome = OptimizationApplyOutcome.Failed, Message = "No network adapter selected." };

        // Backup current DNS for this adapter if not already backed up
        var currentServers = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase))?
            .GetIPProperties().DnsAddresses
            .Where(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(ip => ip.ToString())
            .ToList() ?? new List<string>();

        await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
        {
            OptimizationId = $"dns_{adapterName}",
            OriginalValueJson = JsonSerializer.Serialize(currentServers)
        }, ct);

        if (string.IsNullOrWhiteSpace(preset.PrimaryIpv4))
        {
            var (code, _, err) = await RunCommandAsync("netsh", $"interface ipv4 set dns name=\"{adapterName}\" source=dhcp", ct);
            return new OptimizationExecutionResult
            {
                OptimizationId = $"dns_{adapterName}",
                OptimizationName = $"DNS ({adapterName})",
                Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
                Message = code == 0 ? $"Restored automatic DHCP DNS on '{adapterName}'." : $"netsh failed: {err}"
            };
        }

        var (c1, _, e1) = await RunCommandAsync("netsh", $"interface ipv4 set dns name=\"{adapterName}\" static {preset.PrimaryIpv4}", ct);
        if (c1 != 0)
            return new OptimizationExecutionResult { OptimizationId = $"dns_{adapterName}", OptimizationName = $"DNS ({adapterName})", Outcome = OptimizationApplyOutcome.Failed, Message = $"Failed to set primary DNS: {e1}" };

        if (!string.IsNullOrWhiteSpace(preset.SecondaryIpv4))
        {
            await RunCommandAsync("netsh", $"interface ipv4 add dns name=\"{adapterName}\" {preset.SecondaryIpv4} index=2", ct);
        }

        await RunCommandAsync("ipconfig", "/flushdns", ct);
        return new OptimizationExecutionResult
        {
            OptimizationId = $"dns_{adapterName}",
            OptimizationName = $"DNS ({adapterName})",
            Outcome = OptimizationApplyOutcome.Success,
            Message = $"Applied {preset.Name} ({preset.PrimaryIpv4}, {preset.SecondaryIpv4}) on '{adapterName}' and flushed DNS cache."
        };
    }

    public async Task<OptimizationExecutionResult> RestoreDnsAsync(string adapterName, CancellationToken ct = default)
    {
        if (!IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = $"dns_{adapterName}", OptimizationName = "Restore DNS", Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges required." };

        var (code, _, err) = await RunCommandAsync("netsh", $"interface ipv4 set dns name=\"{adapterName}\" source=dhcp", ct);
        if (code == 0)
        {
            await _backupRepo.DeleteBackupAsync($"dns_{adapterName}", ct);
            await RunCommandAsync("ipconfig", "/flushdns", ct);
        }

        return new OptimizationExecutionResult
        {
            OptimizationId = $"dns_{adapterName}",
            OptimizationName = $"Restore DNS ({adapterName})",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0 ? $"Restored DHCP DNS on '{adapterName}'." : $"Failed to restore DNS: {err}"
        };
    }

    public IReadOnlyList<StartupAppItem> GetUserStartupApps()
    {
        var list = new List<StartupAppItem>();
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(UserRunRegPath, writable: false);
            if (runKey is not null)
            {
                foreach (string name in runKey.GetValueNames())
                {
                    string cmd = runKey.GetValue(name)?.ToString() ?? string.Empty;
                    list.Add(new StartupAppItem { Name = name, Command = cmd, RegistryScope = "HKCU\\Run", IsEnabled = true });
                }
            }

            using var disabledKey = Registry.CurrentUser.OpenSubKey(UserRunDisabledRegPath, writable: false);
            if (disabledKey is not null)
            {
                foreach (string name in disabledKey.GetValueNames())
                {
                    if (list.Any(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    string cmd = disabledKey.GetValue(name)?.ToString() ?? string.Empty;
                    list.Add(new StartupAppItem { Name = name, Command = cmd, RegistryScope = "HKCU\\Run (Paused)", IsEnabled = false });
                }
            }
        }
        catch { }

        return list.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public OptimizationExecutionResult SetUserStartupAppEnabled(string appName, bool enabled)
    {
        try
        {
            if (enabled)
            {
                using var backupKey = Registry.CurrentUser.OpenSubKey(UserRunDisabledRegPath, writable: true);
                string? cmd = backupKey?.GetValue(appName)?.ToString();
                if (cmd is null)
                    return new OptimizationExecutionResult { OptimizationId = $"startup_{appName}", OptimizationName = appName, Outcome = OptimizationApplyOutcome.NoChangeNeeded, Message = "Already enabled or not in paused list." };

                using var runKey = Registry.CurrentUser.CreateSubKey(UserRunRegPath);
                runKey.SetValue(appName, cmd, RegistryValueKind.String);
                backupKey!.DeleteValue(appName, throwOnMissingValue: false);
                return new OptimizationExecutionResult { OptimizationId = $"startup_{appName}", OptimizationName = appName, Outcome = OptimizationApplyOutcome.Success, Message = $"Re-enabled startup entry '{appName}'." };
            }
            else
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(UserRunRegPath, writable: true);
                string? cmd = runKey?.GetValue(appName)?.ToString();
                if (cmd is null)
                    return new OptimizationExecutionResult { OptimizationId = $"startup_{appName}", OptimizationName = appName, Outcome = OptimizationApplyOutcome.NoChangeNeeded, Message = "Startup entry not found." };

                using var backupKey = Registry.CurrentUser.CreateSubKey(UserRunDisabledRegPath);
                backupKey.SetValue(appName, cmd, RegistryValueKind.String);
                runKey!.DeleteValue(appName, throwOnMissingValue: false);
                return new OptimizationExecutionResult { OptimizationId = $"startup_{appName}", OptimizationName = appName, Outcome = OptimizationApplyOutcome.Success, Message = $"Paused user startup entry '{appName}' (reversible)." };
            }
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult { OptimizationId = $"startup_{appName}", OptimizationName = appName, Outcome = OptimizationApplyOutcome.Failed, Message = ex.Message };
        }
    }

    public async Task<TcpIpDiagnosticsReport> CaptureTcpIpDiagnosticsAsync(CancellationToken ct = default)
    {
        var (_, tcpOut, _) = await RunCommandAsync("netsh", "interface tcp show global", ct);
        var (_, activePlanName, _) = await InspectPowerPlansAsync(ct);

        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.NetworkInterfaceType != NetworkInterfaceType.Loopback && ni.OperationalStatus == OperationalStatus.Up)
            .Select(ni =>
            {
                var p = ni.GetIPProperties();
                return new NetworkAdapterInfo
                {
                    Id = ni.Id,
                    Name = ni.Name,
                    Description = ni.Description,
                    InterfaceType = ni.NetworkInterfaceType.ToString(),
                    OperationalStatus = ni.OperationalStatus.ToString(),
                    SpeedMbps = ni.Speed > 0 ? ni.Speed / 1_000_000 : 0,
                    MacAddress = ni.GetPhysicalAddress().ToString(),
                    IpAddresses = p.UnicastAddresses.Select(u => u.Address.ToString()).ToList(),
                    Gateways = p.GatewayAddresses.Select(g => g.Address.ToString()).ToList(),
                    DnsServers = p.DnsAddresses.Select(d => d.ToString()).ToList()
                };
            }).ToList();

        return new TcpIpDiagnosticsReport
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            RawNetshTcpGlobal = tcpOut.Trim(),
            ActiveAdapters = adapters,
            ActivePowerPlan = activePlanName ?? "Unknown",
            IsElevatedAdmin = IsElevatedAdministrator()
        };
    }

    public async Task<OptimizationExecutionResult> ExecuteNetworkResetAsync(CancellationToken ct = default)
    {
        if (!IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = "network_reset", OptimizationName = "Windows Network Reset", Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges are required to reset Winsock and TCP/IP stack." };

        var (c1, _, e1) = await RunCommandAsync("netsh", "winsock reset", ct);
        var (c2, _, e2) = await RunCommandAsync("netsh", "int ip reset", ct);
        await RunCommandAsync("ipconfig", "/flushdns", ct);

        if (c1 == 0 && c2 == 0)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = "network_reset",
                OptimizationName = "Windows Network Reset",
                Outcome = OptimizationApplyOutcome.RebootRequired,
                Message = "Winsock catalog and TCP/IP stack reset succeeded. Restart Windows to complete the reset."
            };
        }

        return new OptimizationExecutionResult
        {
            OptimizationId = "network_reset",
            OptimizationName = "Windows Network Reset",
            Outcome = OptimizationApplyOutcome.Failed,
            Message = $"Network reset encountered errors: {e1} {e2}".Trim()
        };
    }

    private async Task<OptimizationExecutionResult> ApplyRegistryDwordAsync(
        string id, string name, RegistryKey root, string subKey, string valueName, int targetValue,
        bool requiresAdmin, bool requiresReboot, CancellationToken ct)
    {
        if (requiresAdmin && !IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = id, OptimizationName = name, Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges required." };

        try
        {
            int? current = ReadDword(root, subKey, valueName);
            await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
            {
                OptimizationId = id,
                OriginalValueJson = JsonSerializer.Serialize(new { Existed = current.HasValue, Value = current ?? 0 })
            }, ct);

            using var key = root.CreateSubKey(subKey, writable: true);
            key.SetValue(valueName, targetValue, RegistryValueKind.DWord);

            return new OptimizationExecutionResult
            {
                OptimizationId = id,
                OptimizationName = name,
                Outcome = requiresReboot ? OptimizationApplyOutcome.RebootRequired : OptimizationApplyOutcome.Success,
                Message = requiresReboot ? $"{name} enabled. Reboot Windows to apply." : $"{name} enabled successfully."
            };
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult { OptimizationId = id, OptimizationName = name, Outcome = OptimizationApplyOutcome.Failed, Message = ex.Message };
        }
    }

    private OptimizationExecutionResult RestoreRegistryDword(
        string id, string name, RegistryKey root, string subKey, string valueName, string backupJson, bool requiresAdmin)
    {
        if (requiresAdmin && !IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = id, OptimizationName = name, Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges required." };

        try
        {
            using var doc = JsonDocument.Parse(backupJson);
            bool existed = doc.RootElement.GetProperty("Existed").GetBoolean();
            int val = doc.RootElement.GetProperty("Value").GetInt32();

            using var key = root.CreateSubKey(subKey, writable: true);
            if (existed)
                key.SetValue(valueName, val, RegistryValueKind.DWord);
            else
                key.DeleteValue(valueName, throwOnMissingValue: false);

            return new OptimizationExecutionResult { OptimizationId = id, OptimizationName = name, Outcome = OptimizationApplyOutcome.Success, Message = $"Restored {name} to previous value." };
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult { OptimizationId = id, OptimizationName = name, Outcome = OptimizationApplyOutcome.Failed, Message = ex.Message };
        }
    }

    private async Task<OptimizationExecutionResult> ApplyHighPerformancePowerPlanAsync(CancellationToken ct)
    {
        var (activeGuid, _, hasHighPerf) = await InspectPowerPlansAsync(ct);
        if (!hasHighPerf)
            return new OptimizationExecutionResult { OptimizationId = "power_plan_high_perf", OptimizationName = "High Performance Power Plan", Outcome = OptimizationApplyOutcome.Unsupported, Message = "High Performance scheme is not exposed on this Modern Standby PC." };

        if (!string.IsNullOrWhiteSpace(activeGuid))
        {
            await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
            {
                OptimizationId = "power_plan_high_perf",
                OriginalValueJson = JsonSerializer.Serialize(activeGuid)
            }, ct);
        }

        var (code, _, err) = await RunCommandAsync("powercfg", $"/setactive {HighPerfGuid}", ct);
        return new OptimizationExecutionResult
        {
            OptimizationId = "power_plan_high_perf",
            OptimizationName = "High Performance Power Plan",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0 ? "Activated High Performance power plan." : $"powercfg failed: {err}"
        };
    }

    private async Task<OptimizationExecutionResult> RestorePowerPlanAsync(string backupJson, CancellationToken ct)
    {
        string? origGuid = JsonSerializer.Deserialize<string>(backupJson);
        if (string.IsNullOrWhiteSpace(origGuid))
            return new OptimizationExecutionResult { OptimizationId = "power_plan_high_perf", OptimizationName = "Power Plan", Outcome = OptimizationApplyOutcome.Failed, Message = "Invalid power plan backup." };

        var (code, _, err) = await RunCommandAsync("powercfg", $"/setactive {origGuid}", ct);
        return new OptimizationExecutionResult
        {
            OptimizationId = "power_plan_high_perf",
            OptimizationName = "High Performance Power Plan",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0 ? $"Restored previous power plan ({origGuid})." : $"powercfg failed: {err}"
        };
    }

    private async Task<OptimizationExecutionResult> ApplyDisableNicPowerSavingAsync(CancellationToken ct)
    {
        if (!IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = "nic_power_saving", OptimizationName = "Network Adapter Power Saving", Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges required." };

        string? nic = GetPrimaryPhysicalAdapterName();
        if (nic is null)
            return new OptimizationExecutionResult { OptimizationId = "nic_power_saving", OptimizationName = "Network Adapter Power Saving", Outcome = OptimizationApplyOutcome.Unsupported, Message = "No active physical network adapter found." };

        await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
        {
            OptimizationId = "nic_power_saving",
            OriginalValueJson = JsonSerializer.Serialize(nic)
        }, ct);

        string safeNic = nic.Replace("'", "''");
        var (code, _, err) = await RunCommandAsync("powershell",
            $"-NoProfile -Command \"Disable-NetAdapterPowerManagement -Name '{safeNic}' -ErrorAction Stop\"", ct);

        return new OptimizationExecutionResult
        {
            OptimizationId = "nic_power_saving",
            OptimizationName = "Network Adapter Power Saving",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0 ? $"Disabled power saving on adapter '{nic}'." : $"Adapter power setting not supported or failed: {err.Trim()}"
        };
    }

    private async Task<OptimizationExecutionResult> RestoreNicPowerSavingAsync(string backupJson, CancellationToken ct)
    {
        if (!IsElevatedAdministrator())
            return new OptimizationExecutionResult { OptimizationId = "nic_power_saving", OptimizationName = "Network Adapter Power Saving", Outcome = OptimizationApplyOutcome.RequiresAdmin, Message = "Administrator privileges required." };

        string? nic = JsonSerializer.Deserialize<string>(backupJson);
        if (string.IsNullOrWhiteSpace(nic))
            return new OptimizationExecutionResult { OptimizationId = "nic_power_saving", OptimizationName = "Network Adapter Power Saving", Outcome = OptimizationApplyOutcome.Failed, Message = "Invalid backup." };

        string safeNic = nic.Replace("'", "''");
        var (code, _, err) = await RunCommandAsync("powershell",
            $"-NoProfile -Command \"Enable-NetAdapterPowerManagement -Name '{safeNic}' -ErrorAction Stop\"", ct);

        return new OptimizationExecutionResult
        {
            OptimizationId = "nic_power_saving",
            OptimizationName = "Network Adapter Power Saving",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0 ? $"Restored power management on adapter '{nic}'." : err.Trim()
        };
    }

    private static async Task<OptimizationExecutionResult> ApplyFlushDnsAsync(CancellationToken ct)
    {
        var (code, _, err) = await RunCommandAsync("ipconfig", "/flushdns", ct);
        return new OptimizationExecutionResult
        {
            OptimizationId = "flush_dns",
            OptimizationName = "Flush DNS Cache",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0 ? "Successfully flushed the Windows DNS Resolver Cache." : $"ipconfig failed: {err}"
        };
    }

    private static OptimizationExecutionResult ApplyClearTempFiles()
    {
        string tempDir = Path.GetTempPath();
        int deleted = 0;
        long bytes = 0;
        var cutoff = DateTime.UtcNow.AddHours(-24);

        try
        {
            foreach (string file in Directory.EnumerateFiles(tempDir, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.LastWriteTimeUtc < cutoff)
                    {
                        long len = fi.Length;
                        fi.Delete();
                        deleted++;
                        bytes += len;
                    }
                }
                catch { /* Skip locked files safely */ }
            }

            return new OptimizationExecutionResult
            {
                OptimizationId = "clear_temp",
                OptimizationName = "Clear Safe Temporary Files",
                Outcome = OptimizationApplyOutcome.Success,
                Message = $"Removed {deleted} stale temporary file(s) ({bytes / 1_048_576.0:F2} MB freed)."
            };
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult { OptimizationId = "clear_temp", OptimizationName = "Clear Temporary Files", Outcome = OptimizationApplyOutcome.Failed, Message = ex.Message };
        }
    }

    private static (int Count, double Megabytes) MeasureCleanableTempFiles()
    {
        int count = 0;
        long bytes = 0;
        var cutoff = DateTime.UtcNow.AddHours(-24);
        try
        {
            foreach (string file in Directory.EnumerateFiles(Path.GetTempPath(), "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.LastWriteTimeUtc < cutoff)
                    {
                        count++;
                        bytes += fi.Length;
                    }
                }
                catch { }
            }
        }
        catch { }
        return (count, bytes / 1_048_576.0);
    }

    private static async Task<(string? ActiveGuid, string? ActiveName, bool HasHighPerf)> InspectPowerPlansAsync(CancellationToken ct)
    {
        var (code, output, _) = await RunCommandAsync("powercfg", "/list", ct);
        if (code != 0)
            return (null, null, false);

        string? activeGuid = null;
        string? activeName = null;
        bool hasHighPerf = output.Contains(HighPerfGuid, StringComparison.OrdinalIgnoreCase);

        foreach (string line in output.Split('\n'))
        {
            if (line.Contains('*'))
            {
                var m = PowerPlanRegex().Match(line);
                if (m.Success)
                {
                    activeGuid = m.Groups[1].Value;
                    activeName = m.Groups[2].Value.Trim();
                }
            }
        }
        return (activeGuid, activeName, hasHighPerf);
    }

    private static string? GetPrimaryPhysicalAdapterName()
    {
        var ni = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                         n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) &&
                        !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                        !n.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) &&
                        !n.Description.Contains("TAP-Windows", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count)
            .FirstOrDefault();

        return ni?.Name;
    }

    private static int? ReadDword(RegistryKey root, string subKey, string name)
    {
        try
        {
            using var key = root.OpenSubKey(subKey, writable: false);
            object? val = key?.GetValue(name);
            return val is int i ? i : null;
        }
        catch
        {
            return null;
        }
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

    [GeneratedRegex(@"([0-9a-fA-F\-]{36})\s+\(([^)]+)\)")]
    private static partial Regex PowerPlanRegex();
}

