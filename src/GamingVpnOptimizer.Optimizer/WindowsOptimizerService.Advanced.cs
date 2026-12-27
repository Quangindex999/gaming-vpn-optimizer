using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using GamingVpnOptimizer.Core.Models;
using Microsoft.Win32;

namespace GamingVpnOptimizer.Optimizer;

public sealed partial class WindowsOptimizerService
{
    private long _prevIdleTicks;
    private long _prevKernelTicks;
    private long _prevUserTicks;
    private string? _cachedGpuName;

    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "services", "lsass",
        "svchost", "dwm", "explorer", "Memory Compression", "MsMpEng", "NisSrv",
        "SecurityHealthService", "SearchIndexer", "GamingVpnOptimizer", "RobloxPlayerBeta"
    };

    private static readonly HashSet<string> GamingBackgroundChatterApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave", "discord", "steamwebhelper",
        "epicgameslauncher", "OneDrive", "Teams", "ms-teams", "Spotify", "AdobeUpdateService",
        "CCXProcess", "Creative Cloud", "PhoneExperienceHost", "Widgets", "GameBar", "XboxPcApp"
    };

    private async Task<OptimizationExecutionResult> ApplyDisableXboxGameDvrAsync(CancellationToken ct)
    {
        try
        {
            int? origAppCapture = ReadDword(Registry.CurrentUser, GameDvrRegPath, "AppCaptureEnabled");
            int? origGameDvr = ReadDword(Registry.CurrentUser, GameConfigStoreRegPath, "GameDVR_Enabled");

            await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
            {
                OptimizationId = "xbox_game_dvr",
                OriginalValueJson = JsonSerializer.Serialize(new
                {
                    AppCaptureExisted = origAppCapture.HasValue,
                    AppCaptureValue = origAppCapture ?? 1,
                    GameDvrExisted = origGameDvr.HasValue,
                    GameDvrValue = origGameDvr ?? 1
                })
            }, ct);

            using (var k1 = Registry.CurrentUser.CreateSubKey(GameDvrRegPath, writable: true))
                k1.SetValue("AppCaptureEnabled", 0, RegistryValueKind.DWord);

            using (var k2 = Registry.CurrentUser.CreateSubKey(GameConfigStoreRegPath, writable: true))
                k2.SetValue("GameDVR_Enabled", 0, RegistryValueKind.DWord);

            return new OptimizationExecutionResult
            {
                OptimizationId = "xbox_game_dvr",
                OptimizationName = "Disable Xbox Background Recording (Game DVR)",
                Outcome = OptimizationApplyOutcome.Success,
                Message = "Disabled Xbox background gameplay capture (HKCU). Reversible via Restore."
            };
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = "xbox_game_dvr",
                OptimizationName = "Disable Xbox Background Recording (Game DVR)",
                Outcome = OptimizationApplyOutcome.Failed,
                Message = ex.Message
            };
        }
    }

    private OptimizationExecutionResult RestoreXboxGameDvr(string backupJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(backupJson);
            var root = doc.RootElement;
            bool acExisted = root.GetProperty("AppCaptureExisted").GetBoolean();
            int acVal = root.GetProperty("AppCaptureValue").GetInt32();
            bool gdExisted = root.GetProperty("GameDvrExisted").GetBoolean();
            int gdVal = root.GetProperty("GameDvrValue").GetInt32();

            using (var k1 = Registry.CurrentUser.CreateSubKey(GameDvrRegPath, writable: true))
            {
                if (acExisted) k1.SetValue("AppCaptureEnabled", acVal, RegistryValueKind.DWord);
                else k1.DeleteValue("AppCaptureEnabled", throwOnMissingValue: false);
            }

            using (var k2 = Registry.CurrentUser.CreateSubKey(GameConfigStoreRegPath, writable: true))
            {
                if (gdExisted) k2.SetValue("GameDVR_Enabled", gdVal, RegistryValueKind.DWord);
                else k2.DeleteValue("GameDVR_Enabled", throwOnMissingValue: false);
            }

            return new OptimizationExecutionResult
            {
                OptimizationId = "xbox_game_dvr",
                OptimizationName = "Disable Xbox Background Recording (Game DVR)",
                Outcome = OptimizationApplyOutcome.Success,
                Message = "Restored Xbox Game DVR settings to their previous values."
            };
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = "xbox_game_dvr",
                OptimizationName = "Disable Xbox Background Recording (Game DVR)",
                Outcome = OptimizationApplyOutcome.Failed,
                Message = ex.Message
            };
        }
    }

    // =========================================================================
    // LAPTOP-AWARE POWER OPTIMIZATION
    // =========================================================================

    public async Task<PowerStatusSnapshot> GetPowerStatusAsync(CancellationToken ct = default)
    {
        var (activeGuid, activeName, hasHighPerf, hasPowerSaver) = await InspectAllPowerPlansAsync(ct);
        var backup = await _backupRepo.GetBackupAsync("laptop_power_plan", ct);

        bool hasBattery = false;
        bool isOnAc = true;
        int? batteryPct = null;
        string chargeState = "AC Power (Desktop / No Battery)";

        if (GetSystemPowerStatus(out var sps))
        {
            hasBattery = (sps.BatteryFlag & 128) == 0 && sps.BatteryFlag != 255;
            isOnAc = sps.ACLineStatus != 0;
            batteryPct = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : null;

            if (!hasBattery)
            {
                chargeState = "AC Power (Desktop / No Battery)";
            }
            else if (isOnAc)
            {
                bool charging = (sps.BatteryFlag & 8) != 0;
                chargeState = charging
                    ? $"Plugged In, Charging ({batteryPct?.ToString() ?? "?"}%)"
                    : $"Plugged In ({batteryPct?.ToString() ?? "?"}%)";
            }
            else
            {
                chargeState = $"On Battery ({batteryPct?.ToString() ?? "?"}%)";
            }
        }

        string recommendedHint = !isOnAc && hasBattery
            ? "On Battery: Balanced (or Battery Saver) is recommended. High Performance increases heat and drains battery rapidly."
            : "On AC Power: Gaming Performance or Balanced can be used safely. Monitor laptop thermals during extended gaming.";

        return new PowerStatusSnapshot
        {
            HasBattery = hasBattery,
            IsOnAcPower = isOnAc,
            BatteryPercent = batteryPct,
            BatteryChargeState = chargeState,
            ActivePowerPlanGuid = activeGuid ?? string.Empty,
            ActivePowerPlanName = activeName ?? "Unknown",
            SupportsHighPerformancePlan = hasHighPerf,
            SupportsPowerSaverPlan = hasPowerSaver,
            HasBackedUpPowerPlan = backup is not null,
            RecommendedProfileHint = recommendedHint
        };
    }

    public async Task<OptimizationExecutionResult> ApplyLaptopPowerProfileAsync(
        LaptopPowerProfileType profile,
        bool explicitBatteryConsent = false,
        CancellationToken ct = default)
    {
        var powerStatus = await GetPowerStatusAsync(ct);
        return await ApplyLaptopPowerProfileCoreAsync(profile, powerStatus, explicitBatteryConsent, ct);
    }

    /// <summary>
    /// Testable core rule evaluator for laptop-aware power profile selection.
    /// Never forces Gaming Performance on battery without explicit user consent.
    /// </summary>
    public async Task<OptimizationExecutionResult> ApplyLaptopPowerProfileCoreAsync(
        LaptopPowerProfileType profile,
        PowerStatusSnapshot powerStatus,
        bool explicitBatteryConsent,
        CancellationToken ct = default)
    {
        if (profile == LaptopPowerProfileType.Custom)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = "laptop_power_plan",
                OptimizationName = "Laptop Power Profile (Custom)",
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "Custom profile selected — your current Windows power plan was preserved."
            };
        }

        // Mandatory laptop safety rule: never force Gaming/Max Performance on battery without explicit consent
        if (profile == LaptopPowerProfileType.GamingPerformance && powerStatus.HasBattery && !powerStatus.IsOnAcPower && !explicitBatteryConsent)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = "laptop_power_plan",
                OptimizationName = "Laptop Power Profile",
                Outcome = OptimizationApplyOutcome.NoChangeNeeded,
                Message = "Blocked: Laptop is running on Battery. Balanced mode is enforced by default to prevent excessive heat and rapid battery drain unless you explicitly consent."
            };
        }

        string targetGuid;
        string targetName;
        if (profile == LaptopPowerProfileType.GamingPerformance)
        {
            if (!powerStatus.SupportsHighPerformancePlan)
            {
                return new OptimizationExecutionResult
                {
                    OptimizationId = "laptop_power_plan",
                    OptimizationName = "Laptop Power Profile (Gaming Performance)",
                    Outcome = OptimizationApplyOutcome.Unsupported,
                    Message = "This laptop uses Modern Standby (S0ix) where Windows hides the legacy High Performance scheme. Use Windows Settings -> System -> Power & battery -> Power mode -> Best Performance."
                };
            }
            targetGuid = HighPerfGuid;
            targetName = "Gaming Performance (High Performance)";
        }
        else if (profile == LaptopPowerProfileType.BatterySaver)
        {
            if (!powerStatus.SupportsPowerSaverPlan)
            {
                targetGuid = BalancedPowerGuid;
                targetName = "Balanced (Power Saver scheme not exposed on Modern Standby)";
            }
            else
            {
                targetGuid = PowerSaverGuid;
                targetName = "Battery Saver (Power Saver)";
            }
        }
        else
        {
            targetGuid = BalancedPowerGuid;
            targetName = "Balanced";
        }

        // Preserve original power plan if not already backed up
        var existingBackup = await _backupRepo.GetBackupAsync("laptop_power_plan", ct);
        if (existingBackup is null && !string.IsNullOrWhiteSpace(powerStatus.ActivePowerPlanGuid))
        {
            await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
            {
                OptimizationId = "laptop_power_plan",
                OriginalValueJson = JsonSerializer.Serialize(powerStatus.ActivePowerPlanGuid)
            }, ct);
        }

        var (code, _, err) = await RunCommandAsync("powercfg", $"/setactive {targetGuid}", ct);
        if (code != 0)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = "laptop_power_plan",
                OptimizationName = $"Laptop Power Profile ({targetName})",
                Outcome = OptimizationApplyOutcome.Failed,
                Message = $"powercfg /setactive failed: {err.Trim()}"
            };
        }

        string thermalWarning = profile == LaptopPowerProfileType.GamingPerformance
            ? " Note: Higher CPU clocks increase heat, fan noise, and power draw."
            : string.Empty;

        return new OptimizationExecutionResult
        {
            OptimizationId = "laptop_power_plan",
            OptimizationName = $"Laptop Power Profile ({targetName})",
            Outcome = OptimizationApplyOutcome.Success,
            Message = $"Activated '{targetName}' power plan.{thermalWarning}"
        };
    }

    public async Task<OptimizationExecutionResult> RestorePreviousPowerPlanAsync(CancellationToken ct = default)
    {
        return await RestoreSingleAsync("laptop_power_plan", ct);
    }

    // =========================================================================
    // SYSTEM RESOURCE MONITOR & RESOURCE-HEAVY APP DETECTOR
    // =========================================================================

    public async Task<SystemResourceSnapshot> CaptureResourceSnapshotAsync(CancellationToken ct = default)
    {
        double cpuPct = SampleSystemCpuPercent();
        var (usedGb, totalGb, memPct) = ReadMemoryUsage();
        var (diskUsedPct, diskFreeGb, diskTotalGb) = ReadSystemDiskSummary();
        string gpuName = await GetGpuNameCachedAsync(ct);

        var heavyApps = new List<ResourceHeavyAppItem>();
        try
        {
            var procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                try
                {
                    if (ProtectedSystemProcesses.Contains(p.ProcessName))
                        continue;

                    double memMb = p.WorkingSet64 / (1024.0 * 1024.0);
                    if (memMb < 120) continue;

                    double cpuSec = 0;
                    try { cpuSec = p.TotalProcessorTime.TotalSeconds; } catch { }

                    bool isChatter = GamingBackgroundChatterApps.Contains(p.ProcessName);
                    string category = isChatter ? "Background / Browser / Launcher" : "Application";
                    string rec = isChatter && memMb >= 250
                        ? "Consider closing unused tabs/windows before gaming to free RAM and reduce network chatter."
                        : "Normal memory usage; close only if unused during gameplay.";

                    heavyApps.Add(new ResourceHeavyAppItem
                    {
                        ProcessId = p.Id,
                        ProcessName = p.ProcessName,
                        MemoryMb = Math.Round(memMb, 1),
                        CpuSeconds = Math.Round(cpuSec, 1),
                        CategoryHint = category,
                        IsPotentiallyUnnecessaryForGaming = isChatter && memMb >= 200,
                        Recommendation = rec
                    });
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch { }

        // Group duplicate multi-process apps (e.g., chrome / msedge) for clean display
        var grouped = heavyApps
            .GroupBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                double totalMem = Math.Round(g.Sum(x => x.MemoryMb), 1);
                double totalCpu = Math.Round(g.Sum(x => x.CpuSeconds), 1);
                var first = g.First();
                bool unnecessary = GamingBackgroundChatterApps.Contains(first.ProcessName) && totalMem >= 250;
                return new ResourceHeavyAppItem
                {
                    ProcessId = first.ProcessId,
                    ProcessName = g.Count() > 1 ? $"{first.ProcessName} ({g.Count()} procs)" : first.ProcessName,
                    MemoryMb = totalMem,
                    CpuSeconds = totalCpu,
                    CategoryHint = first.CategoryHint,
                    IsPotentiallyUnnecessaryForGaming = unnecessary,
                    Recommendation = unnecessary
                        ? "High background memory/process count; closing while gaming may improve stability."
                        : "Active user application."
                };
            })
            .OrderByDescending(a => a.MemoryMb)
            .Take(12)
            .ToList();

        return new SystemResourceSnapshot
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            CpuUsagePercent = Math.Round(cpuPct, 1),
            MemoryUsedGb = Math.Round(usedGb, 2),
            MemoryTotalGb = Math.Round(totalGb, 2),
            MemoryUsagePercent = Math.Round(memPct, 1),
            GpuName = gpuName,
            GpuUsagePercent = null, // Honest: exact 3D engine % requires continuous D3DKMT / PDH counter sampling
            DiskSystemUsedPercent = Math.Round(diskUsedPct, 1),
            DiskSystemFreeGb = Math.Round(diskFreeGb, 1),
            DiskSystemTotalGb = Math.Round(diskTotalGb, 1),
            HeavyProcesses = grouped
        };
    }

    private double SampleSystemCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        long i = ToLong(idle);
        long k = ToLong(kernel);
        long u = ToLong(user);

        if (_prevKernelTicks == 0 && _prevUserTicks == 0)
        {
            _prevIdleTicks = i;
            _prevKernelTicks = k;
            _prevUserTicks = u;
            Thread.Sleep(120);
            if (!GetSystemTimes(out idle, out kernel, out user))
                return 0;
            i = ToLong(idle);
            k = ToLong(kernel);
            u = ToLong(user);
        }

        long deltaIdle = i - _prevIdleTicks;
        long deltaKernel = k - _prevKernelTicks;
        long deltaUser = u - _prevUserTicks;

        _prevIdleTicks = i;
        _prevKernelTicks = k;
        _prevUserTicks = u;

        long total = deltaKernel + deltaUser;
        if (total <= 0) return 0;
        double busy = Math.Clamp((total - deltaIdle) * 100.0 / total, 0, 100);
        return busy;
    }

    private static (double UsedGb, double TotalGb, double UsedPercent) ReadMemoryUsage()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem))
            return (0, 0, 0);

        double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double availGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = Math.Max(0, totalGb - availGb);
        double pct = totalGb > 0 ? (usedGb / totalGb) * 100.0 : 0;
        return (usedGb, totalGb, pct);
    }

    private static (double UsedPercent, double FreeGb, double TotalGb) ReadSystemDiskSummary()
    {
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var d = new DriveInfo(sysRoot);
            if (d.IsReady && d.TotalSize > 0)
            {
                double total = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double free = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double usedPct = ((total - free) / total) * 100.0;
                return (usedPct, free, total);
            }
        }
        catch { }
        return (0, 0, 0);
    }

    private async Task<string> GetGpuNameCachedAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_cachedGpuName))
            return _cachedGpuName;

        try
        {
            var (code, output, _) = await RunCommandAsync("powershell",
                "-NoProfile -Command \"(Get-CimInstance Win32_VideoController | Select-Object -ExpandProperty Name) -join ' + '\"", ct);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                _cachedGpuName = output.Trim();
                return _cachedGpuName;
            }
        }
        catch { }

        return "Detected via DirectX / Windows Display Driver";
    }

    // =========================================================================
    // 6-STEP SAFE SYSTEM CLEANUP (NEVER TOUCHES PERSONAL FOLDERS)
    // =========================================================================

    /// <summary>
    /// Guards against ever scanning or deleting personal directories
    /// (Downloads, Documents, Desktop, Pictures, Videos, Browser Profiles).
    /// </summary>
    public static bool IsSafeCleanupDirectory(string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
            return false;

        string full;
        try { full = Path.GetFullPath(candidatePath).TrimEnd('\\'); }
        catch { return false; }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] forbiddenSubpaths =
        {
            Path.Combine(userProfile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles")
        };

        foreach (string forbidden in forbiddenSubpaths)
        {
            if (string.IsNullOrWhiteSpace(forbidden)) continue;
            string normForbidden = Path.GetFullPath(forbidden).TrimEnd('\\');
            if (full.Equals(normForbidden, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(normForbidden + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // Explicit allowlist of safe Windows cache/temp roots (never touches app SQLite databases or vault!)
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] allowedRoots =
        {
            Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),
            Path.Combine(localAppData, "CrashDumps"),
            Path.Combine(localAppData, "Microsoft", "Windows", "WER"),
            Path.Combine(localAppData, "D3DSCache"),
            Path.Combine(localAppData, "GamingVpnOptimizer", "logs"),
            Path.Combine(localAppData, "GamingVpnOptimizer", "runtime"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
        };

        return allowedRoots.Any(root =>
            full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record CleanupTargetSpec(
        string Id, string Name, string Description, string PathDisplay,
        string[] Directories, int MinAgeHours, bool DefaultSelected, bool RequiresAdmin);

    private static IReadOnlyList<CleanupTargetSpec> GetCleanupSpecs()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string winTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

        return new[]
        {
            new CleanupTargetSpec(
                "user_temp",
                "User Temporary Files (>24h old)",
                "Stale temporary files older than 24 hours in your Windows %TEMP% folder. Active files are skipped automatically.",
                "%TEMP%",
                new[] { Path.GetTempPath() },
                MinAgeHours: 24,
                DefaultSelected: true,
                RequiresAdmin: false),

            new CleanupTargetSpec(
                "wer_crash_dumps",
                "Windows Error Reports & Crash Dumps",
                "Archived crash dumps and WER diagnostic logs generated by past application crashes.",
                "%LOCALAPPDATA%\\CrashDumps & WER",
                new[]
                {
                    Path.Combine(localAppData, "CrashDumps"),
                    Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportQueue")
                },
                MinAgeHours: 1,
                DefaultSelected: true,
                RequiresAdmin: false),

            new CleanupTargetSpec(
                "d3d_shader_cache",
                "DirectX Shader Cache (Optional)",
                "Compiled DirectX shader cache. Windows and games will rebuild shaders automatically if cleared.",
                "%LOCALAPPDATA%\\D3DSCache",
                new[] { Path.Combine(localAppData, "D3DSCache") },
                MinAgeHours: 24,
                DefaultSelected: false,
                RequiresAdmin: false),

            new CleanupTargetSpec(
                "app_logs_and_cache",
                "Gaming VPN Optimizer Rotated Logs & Runtime Cache (>24h)",
                "Old diagnostic log files and stale temporary tunnel files inside Gaming VPN Optimizer. Databases, VPN configs, and settings are never touched.",
                "%LOCALAPPDATA%\\GamingVpnOptimizer\\logs & runtime",
                new[]
                {
                    Path.Combine(localAppData, "GamingVpnOptimizer", "logs"),
                    Path.Combine(localAppData, "GamingVpnOptimizer", "runtime")
                },
                MinAgeHours: 24,
                DefaultSelected: true,
                RequiresAdmin: false),

            new CleanupTargetSpec(
                "windows_temp",
                "Windows System Temp (>24h old)",
                "Stale temporary files older than 24 hours in C:\\Windows\\Temp. Requires Administrator privileges.",
                "C:\\Windows\\Temp",
                new[] { winTemp },
                MinAgeHours: 24,
                DefaultSelected: false,
                RequiresAdmin: true)
        };
    }

    public Task<CleanupScanResult> ScanSafeCleanupAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var categories = new List<CleanupCategoryItem>();
            foreach (var spec in GetCleanupSpecs())
            {
                ct.ThrowIfCancellationRequested();
                int count = 0;
                long bytes = 0;
                var cutoff = DateTime.UtcNow.AddHours(-spec.MinAgeHours);

                foreach (string dir in spec.Directories)
                {
                    if (!IsSafeCleanupDirectory(dir) || !Directory.Exists(dir))
                        continue;

                    try
                    {
                        foreach (string file in EnumerateFilesSafe(dir))
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                var fi = new FileInfo(file);
                                if (fi.LastWriteTimeUtc <= cutoff)
                                {
                                    count++;
                                    bytes += fi.Length;
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                categories.Add(new CleanupCategoryItem
                {
                    Id = spec.Id,
                    Name = spec.Name,
                    Description = spec.Description,
                    TargetPathDisplay = spec.PathDisplay,
                    FileCount = count,
                    TotalBytes = bytes,
                    IsSelected = spec.DefaultSelected && count > 0,
                    RequiresAdmin = spec.RequiresAdmin
                });
            }

            return new CleanupScanResult
            {
                ScannedAtUtc = DateTimeOffset.UtcNow,
                Categories = categories
            };
        }, ct);
    }

    public Task<CleanupExecutionReport> ExecuteSafeCleanupAsync(IEnumerable<string> selectedCategoryIds, CancellationToken ct = default)
    {
        var selected = selectedCategoryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Task.Run(() =>
        {
            int deleted = 0;
            int skipped = 0;
            long bytesFreed = 0;
            var summaries = new List<string>();

            foreach (var spec in GetCleanupSpecs().Where(s => selected.Contains(s.Id)))
            {
                ct.ThrowIfCancellationRequested();
                if (spec.RequiresAdmin && !IsElevatedAdministrator())
                {
                    summaries.Add($"{spec.Name}: Skipped (requires Administrator privileges).");
                    continue;
                }

                int catDeleted = 0;
                int catSkipped = 0;
                long catBytes = 0;
                var cutoff = DateTime.UtcNow.AddHours(-spec.MinAgeHours);

                foreach (string dir in spec.Directories)
                {
                    if (!IsSafeCleanupDirectory(dir) || !Directory.Exists(dir))
                        continue;

                    foreach (string file in EnumerateFilesSafe(dir))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var fi = new FileInfo(file);
                            if (fi.LastWriteTimeUtc <= cutoff)
                            {
                                long len = fi.Length;
                                fi.Delete();
                                catDeleted++;
                                catBytes += len;
                            }
                        }
                        catch
                        {
                            catSkipped++;
                        }
                    }
                }

                deleted += catDeleted;
                skipped += catSkipped;
                bytesFreed += catBytes;
                summaries.Add($"{spec.Name}: Deleted {catDeleted} file(s), freed {catBytes / 1_048_576.0:F2} MB ({catSkipped} in-use skipped).");
            }

            return new CleanupExecutionReport
            {
                ExecutedAtUtc = DateTimeOffset.UtcNow,
                FilesDeleted = deleted,
                FilesSkippedInUse = skipped,
                BytesFreed = bytesFreed,
                CategorySummaries = summaries
            };
        }, ct);
    }

    private static IEnumerable<string> EnumerateFilesSafe(string rootDir)
    {
        var pending = new Stack<string>();
        pending.Push(rootDir);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            string[] files = Array.Empty<string>();
            try { files = Directory.GetFiles(current); } catch { }
            foreach (string f in files) yield return f;

            string[] subDirs = Array.Empty<string>();
            try { subDirs = Directory.GetDirectories(current); } catch { }
            foreach (string d in subDirs) pending.Push(d);
        }
    }

    // =========================================================================
    // STORAGE DIAGNOSTICS, WINDOWS UPDATE STATUS & DEVICE DRIVERS
    // =========================================================================

    public IReadOnlyList<StorageDriveInfo> GetStorageDiagnostics()
    {
        var drives = new List<StorageDriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0)
                    continue;

                double totalGb = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGb = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double usedPct = ((totalGb - freeGb) / totalGb) * 100.0;

                string health = freeGb < 10 || usedPct >= 92
                    ? "Low Free Space (<10 GB or >92% full — may impact Windows paging/shader cache)"
                    : usedPct >= 82
                        ? "Moderate Space Usage (>82% used)"
                        : "Healthy Free Space";

                drives.Add(new StorageDriveInfo
                {
                    Name = d.Name,
                    VolumeLabel = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                    DriveFormat = d.DriveFormat,
                    TotalGb = Math.Round(totalGb, 1),
                    FreeGb = Math.Round(freeGb, 1),
                    UsedPercent = Math.Round(usedPct, 1),
                    HealthNote = health
                });
            }
            catch { }
        }
        return drives;
    }

    public async Task<WindowsUpdateStatusInfo> GetWindowsUpdateStatusAsync(CancellationToken ct = default)
    {
        bool rebootPending = false;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired", false);
            rebootPending = k is not null;
        }
        catch { }

        string serviceStatus = "Unknown";
        string latestHotfix = "Unknown";
        string latestDate = "Unknown";

        try
        {
            const string ps =
                "$svc=(Get-Service wuauserv -ErrorAction SilentlyContinue).Status; " +
                "$hf=Get-HotFix -ErrorAction SilentlyContinue | Sort-Object InstalledOn -Descending | Select-Object -First 1; " +
                "[PSCustomObject]@{Service=[string]$svc; HotFixId=[string]$hf.HotFixID; InstalledOn=if($hf.InstalledOn){$hf.InstalledOn.ToString('yyyy-MM-dd')}else{'Unknown'}} | ConvertTo-Json -Compress";
            var (code, output, _) = await RunPowerShellEncodedAsync(ps, ct);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                using var doc = JsonDocument.Parse(output.Trim());
                serviceStatus = doc.RootElement.TryGetProperty("Service", out var sv) ? sv.GetString() ?? "Unknown" : "Unknown";
                latestHotfix = doc.RootElement.TryGetProperty("HotFixId", out var hf) ? hf.GetString() ?? "Unknown" : "Unknown";
                latestDate = doc.RootElement.TryGetProperty("InstalledOn", out var dt) ? dt.GetString() ?? "Unknown" : "Unknown";
            }
        }
        catch { }

        return new WindowsUpdateStatusInfo
        {
            ServiceStatus = string.IsNullOrWhiteSpace(serviceStatus) ? "Unknown" : serviceStatus,
            LatestInstalledHotfix = string.IsNullOrWhiteSpace(latestHotfix) ? "None / Managed" : latestHotfix,
            LatestHotfixDate = string.IsNullOrWhiteSpace(latestDate) ? "Unknown" : latestDate,
            RebootPending = rebootPending,
            OsVersionSummary = $"Windows {Environment.OSVersion.Version} (Build {Environment.OSVersion.Version.Build})"
        };
    }

    public async Task<IReadOnlyList<DeviceDriverInfo>> GetKeyDeviceDriversAsync(CancellationToken ct = default)
    {
        var results = new List<DeviceDriverInfo>();
        try
        {
            const string ps =
                "$devs = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceClass -in @('DISPLAY','NET','MEDIA') -and $_.DeviceName -and $_.DriverVersion } | " +
                "Select-Object DeviceClass, DeviceName, Manufacturer, DriverVersion, @{N='DriverDate';E={if($_.DriverDate){$_.DriverDate.ToString('yyyy-MM-dd')}else{'Unknown'}}}; " +
                "$devs | ConvertTo-Json -Compress";
            var (code, output, _) = await RunPowerShellEncodedAsync(ps, ct);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                using var doc = JsonDocument.Parse(output.Trim());
                var elements = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().ToList()
                    : new List<JsonElement> { doc.RootElement };

                foreach (var el in elements)
                {
                    string cls = el.TryGetProperty("DeviceClass", out var c) ? c.GetString() ?? "" : "";
                    string name = el.TryGetProperty("DeviceName", out var n) ? n.GetString() ?? "" : "";
                    string mfg = el.TryGetProperty("Manufacturer", out var m) ? m.GetString() ?? "" : "";
                    string ver = el.TryGetProperty("DriverVersion", out var v) ? v.GetString() ?? "" : "";
                    string dt = el.TryGetProperty("DriverDate", out var d) ? d.GetString() ?? "Unknown" : "Unknown";

                    // Filter out virtual WAN miniports for clarity
                    if (name.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string category = cls switch
                    {
                        "DISPLAY" => "GPU / Display",
                        "NET" => name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || name.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ? "Wi-Fi Adapter" : "Network",
                        "MEDIA" => "Audio / Media",
                        _ => cls
                    };

                    string statusNote = "Installed";
                    if (DateTime.TryParse(dt, out var parsedDate))
                    {
                        double ageYears = (DateTime.UtcNow - parsedDate).TotalDays / 365.25;
                        if (ageYears > 2.5 && cls is "DISPLAY" or "NET")
                            statusNote = $"Older driver ({dt}) — check vendor site for updates";
                        else
                            statusNote = "Current / Recent";
                    }

                    results.Add(new DeviceDriverInfo
                    {
                        Category = category,
                        DeviceName = name,
                        Manufacturer = mfg,
                        DriverVersion = ver,
                        DriverDate = dt,
                        StatusNote = statusNote
                    });
                }
            }
        }
        catch { }

        return results.OrderBy(r => r.Category).ThenBy(r => r.DeviceName).ToList();
    }

    // =========================================================================
    // STRUCTURED OPTIMIZATION REPORT GENERATOR
    // =========================================================================

    public async Task<OptimizationReport> GenerateOptimizationReportAsync(
        IReadOnlyList<OptimizationReportEntry> originalSnapshot,
        IReadOnlyList<OptimizationReportEntry> appliedChanges,
        IReadOnlyList<OptimizationReportEntry> rollbackResults,
        string? wifiSummary = null,
        CancellationToken ct = default)
    {
        var currentItems = await InspectSystemAsync(ct);
        var power = await GetPowerStatusAsync(ct);

        var finalConfig = currentItems.Select(i => new OptimizationReportEntry
        {
            SettingId = i.Id,
            SettingName = i.Name,
            Category = i.Category.ToString(),
            FinalValue = i.CurrentStateSummary,
            Outcome = i.IsSupportedOnSystem ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Unsupported,
            Details = i.IsSupportedOnSystem ? $"BackedUp={i.HasBackup}, RequiresAdmin={i.RequiresAdmin}" : (i.UnsupportedReason ?? "Unsupported")
        }).ToList();

        var unsupported = currentItems
            .Where(i => !i.IsSupportedOnSystem)
            .Select(i => new OptimizationReportEntry
            {
                SettingId = i.Id,
                SettingName = i.Name,
                Category = i.Category.ToString(),
                Outcome = OptimizationApplyOutcome.Unsupported,
                Details = i.UnsupportedReason ?? "Not supported on this system."
            }).ToList();

        var failed = appliedChanges
            .Concat(rollbackResults)
            .Where(e => e.Outcome is OptimizationApplyOutcome.Failed or OptimizationApplyOutcome.RequiresAdmin)
            .ToList();

        return new OptimizationReport
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            HostOsVersion = Environment.OSVersion.VersionString,
            IsElevatedAdmin = IsElevatedAdministrator(),
            PowerSourceSummary = $"{power.BatteryChargeState} | Plan: {power.ActivePowerPlanName}",
            WifiAdapterSummary = wifiSummary ?? "Inspect in Wi-Fi Optimizer tab",
            OriginalConfiguration = originalSnapshot,
            AppliedChanges = appliedChanges,
            FinalConfiguration = finalConfig,
            FailedOperations = failed,
            UnsupportedFeatures = unsupported,
            RollbackResults = rollbackResults
        };
    }

    private static async Task<(string? ActiveGuid, string? ActiveName, bool HasHighPerf, bool HasPowerSaver)> InspectAllPowerPlansAsync(CancellationToken ct)
    {
        var (code, output, _) = await RunCommandAsync("powercfg", "/list", ct);
        if (code != 0)
            return (null, null, false, false);

        string? activeGuid = null;
        string? activeName = null;
        bool hasHighPerf = output.Contains(HighPerfGuid, StringComparison.OrdinalIgnoreCase);
        bool hasPowerSaver = output.Contains(PowerSaverGuid, StringComparison.OrdinalIgnoreCase);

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
        return (activeGuid, activeName, hasHighPerf, hasPowerSaver);
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellEncodedAsync(string script, CancellationToken ct)
    {
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        return RunCommandAsync("powershell", $"-NoProfile -NonInteractive -EncodedCommand {encoded}", ct);
    }

    // Native Win32 P/Invoke for zero-overhead CPU, RAM, and Battery status
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    private static long ToLong(FILETIME ft) => ((long)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}

