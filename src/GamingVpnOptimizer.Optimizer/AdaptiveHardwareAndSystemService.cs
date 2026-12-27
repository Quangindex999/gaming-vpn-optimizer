using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using Microsoft.Win32;

namespace GamingVpnOptimizer.Optimizer;

/// <summary>
/// Implements Modules 1, 2, 3, 4 &amp; 8 of the Adaptive Performance Optimizer:
/// - Lightweight local Windows-native hardware detection (zero external upload, zero heavy benchmark)
/// - Safe Startup Application Manager (StartupApproved toggle with backup/restore; never deletes; locks security/drivers/VPN)
/// - Safe Memory Diagnostics (GlobalMemoryStatusEx + GetPerformanceInfo; no forced RAM cleaners; preserves Page File)
/// - Storage Optimization (HDD/SSD/NVMe detection + Windows-compatible ReTrim/Optimize; never indiscriminate SSD defrag)
/// - Actionable Performance Recommendations with strict status classification
/// </summary>
public sealed class AdaptiveHardwareAndSystemService : IAdaptivePerformanceService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string StartupApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    private const string StartupBackupPrefix = "startup_mgr::";

    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "smss", "csrss", "wininit", "services", "lsass",
        "svchost", "dwm", "explorer", "Memory Compression", "MsMpEng", "NisSrv",
        "SecurityHealthService", "SearchIndexer", "sihost", "ctfmon", "GamingVpnOptimizer"
    };

    private static readonly HashSet<string> ClosableHeavyUserApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave", "Discord", "Teams", "ms-teams",
        "Slack", "Spotify", "Steam", "steamwebhelper", "EpicGamesLauncher", "Battle.net",
        "OneDrive", "AdobeIPCBroker", "CCXProcess", "Notion", "WhatsApp", "Telegram"
    };

    private readonly IOptimizationBackupRepository _backupRepo;
    private long _prevIdleTicks;
    private long _prevKernelTicks;
    private long _prevUserTicks;

    // Cache slow-changing static hardware strings locally for the process lifetime (never uploaded)
    private string? _cachedGpuModel;
    private double? _cachedGpuVramGb;
    private int _cachedPhysicalCores;
    private Dictionary<string, (DiskMediaType MediaType, string HealthStatus)>? _cachedDriveMediaMap;

    public AdaptiveHardwareAndSystemService(IOptimizationBackupRepository backupRepo)
    {
        _backupRepo = backupRepo;
    }

    public static bool IsElevatedAdministrator()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    // =========================================================================
    // MODULE 1: LIGHTWEIGHT LOCAL HARDWARE DETECTION
    // =========================================================================

    public async Task<HardwareProfileSnapshot> DetectHardwareProfileAsync(CancellationToken ct = default)
    {
        string cpuModel = ReadCpuModelFromRegistry();
        int logicalProcs = Environment.ProcessorCount;
        var memInfo = ReadNativeMemoryAndCommit();
        var (hasBattery, onAc, batteryPct, powerSummary) = ReadNativePowerStatus();
        var (winVersion, winBuild) = ReadWindowsVersionFromRegistry();
        double cpuPct = SampleCpuPercentLightweight();

        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        string sysLetter = sysRoot.TrimEnd('\\', ':');
        double diskTotalGb = 0, diskFreeGb = 0, diskUsedPct = 0;
        try
        {
            var di = new DriveInfo(sysRoot);
            if (di.IsReady && di.TotalSize > 0)
            {
                diskTotalGb = Math.Round(di.TotalSize / 1_073_741_824.0, 1);
                diskFreeGb = Math.Round(di.AvailableFreeSpace / 1_073_741_824.0, 1);
                diskUsedPct = Math.Round(((di.TotalSize - di.AvailableFreeSpace) / (double)di.TotalSize) * 100.0, 1);
            }
        }
        catch { }

        // Single lightweight combined CIM query (cached after first run) for Physical Cores, GPU + VRAM, and Physical Disk MediaType/BusType
        await EnsureStaticHardwareDetailsCachedAsync(ct);

        DiskMediaType sysDiskType = DiskMediaType.Unknown;
        if (_cachedDriveMediaMap is not null &&
            _cachedDriveMediaMap.TryGetValue(sysLetter, out var sysDriveMeta))
        {
            sysDiskType = sysDriveMeta.MediaType;
        }

        return new HardwareProfileSnapshot
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            CpuModel = cpuModel,
            LogicalProcessorCount = logicalProcs,
            PhysicalCoreCount = _cachedPhysicalCores > 0 ? _cachedPhysicalCores : Math.Max(1, logicalProcs / 2),
            TotalRamGb = Math.Round(memInfo.TotalPhysGb, 1),
            AvailableRamGb = Math.Round(memInfo.AvailPhysGb, 1),
            GpuModel = _cachedGpuModel ?? "Windows Display Adapter",
            GpuDedicatedMemoryGb = _cachedGpuVramGb,
            SystemDiskType = sysDiskType,
            SystemDiskFreeGb = diskFreeGb,
            SystemDiskTotalGb = diskTotalGb,
            WindowsVersionSummary = winVersion,
            WindowsBuildNumber = winBuild,
            HasBattery = hasBattery,
            IsOnAcPower = onAc,
            BatteryPercent = batteryPct,
            PowerStateSummary = powerSummary,
            CurrentCpuUtilizationPercent = Math.Round(cpuPct, 1),
            CurrentMemoryPressurePercent = Math.Round(memInfo.MemoryLoadPercent, 1),
            CurrentDiskUtilizationPercent = diskUsedPct
        };
    }

    // =========================================================================
    // MODULE 2: WINDOWS STARTUP APPLICATION MANAGER
    // =========================================================================

    public async Task<IReadOnlyList<EnhancedStartupAppItem>> EnumerateStartupAppsAsync(CancellationToken ct = default)
    {
        var results = new List<EnhancedStartupAppItem>();
        var allBackups = await _backupRepo.GetAllBackupsAsync(ct);
        var backupMap = allBackups
            .Where(b => b.OptimizationId.StartsWith(StartupBackupPrefix, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(b => b.OptimizationId, b => b.OriginalValueJson, StringComparer.OrdinalIgnoreCase);

        // 1. HKCU Run
        EnumerateRegistryRunKey(Registry.CurrentUser, "HKCU Run", requiresAdmin: false, results, backupMap);

        // 2. HKLM Run
        EnumerateRegistryRunKey(Registry.LocalMachine, "HKLM Run", requiresAdmin: true, results, backupMap);

        // 3. User Startup Folder
        EnumerateStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "User Startup Folder",
            Registry.CurrentUser,
            requiresAdmin: false,
            results,
            backupMap);

        // 4. Common Startup Folder
        EnumerateStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            "All Users Startup Folder",
            Registry.LocalMachine,
            requiresAdmin: true,
            results,
            backupMap);

        return results
            .OrderBy(r => r.IsProtectedSystemOrSecurity ? 1 : 0)
            .ThenByDescending(r => r.IsEnabled)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void EnumerateRegistryRunKey(
        RegistryKey root,
        string sourceLabel,
        bool requiresAdmin,
        List<EnhancedStartupAppItem> output,
        Dictionary<string, string> backupMap)
    {
        try
        {
            using var runKey = root.OpenSubKey(RunSubKey, writable: false);
            if (runKey is null) return;

            using var approvedKey = root.OpenSubKey(StartupApprovedRunSubKey, writable: false);
            foreach (string valueName in runKey.GetValueNames())
            {
                string cmd = runKey.GetValue(valueName)?.ToString() ?? string.Empty;
                string exePath = ExtractExecutablePath(cmd);
                string publisher = ReadFilePublisher(exePath);
                bool enabled = ReadStartupApprovedEnabled(approvedKey, valueName, defaultEnabled: true);
                string impact = EstimateStartupImpact(exePath, cmd);
                var (isProtected, protReason) = AdaptivePerformanceEngine.ClassifyStartupProtection(valueName, cmd, publisher, sourceLabel);

                string entryId = $"{sourceLabel}|{valueName}";
                string backupKey = StartupBackupPrefix + entryId;
                bool hasBackup = backupMap.TryGetValue(backupKey, out string? backupJson);
                bool? originalEnabled = null;
                if (hasBackup && !string.IsNullOrWhiteSpace(backupJson))
                {
                    try { originalEnabled = JsonSerializer.Deserialize<bool>(backupJson); } catch { }
                }

                output.Add(new EnhancedStartupAppItem
                {
                    EntryId = entryId,
                    Name = valueName,
                    Publisher = publisher,
                    ExecutablePath = exePath,
                    Command = cmd,
                    StartupSource = sourceLabel,
                    IsEnabled = enabled,
                    EstimatedImpact = impact,
                    IsProtectedSystemOrSecurity = isProtected,
                    ProtectionReason = protReason,
                    RequiresAdminToModify = requiresAdmin,
                    HasBackup = hasBackup,
                    OriginalEnabledState = originalEnabled
                });
            }
        }
        catch { }
    }

    private static void EnumerateStartupFolder(
        string folderPath,
        string sourceLabel,
        RegistryKey approvedRoot,
        bool requiresAdmin,
        List<EnhancedStartupAppItem> output,
        Dictionary<string, string> backupMap)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        try
        {
            using var approvedKey = approvedRoot.OpenSubKey(StartupApprovedFolderSubKey, writable: false);
            foreach (string file in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    continue;

                string name = Path.GetFileNameWithoutExtension(file);
                string publisher = ReadFilePublisher(file);
                bool enabled = ReadStartupApprovedEnabled(approvedKey, fileName, defaultEnabled: true);
                var (isProtected, protReason) = AdaptivePerformanceEngine.ClassifyStartupProtection(name, file, publisher, sourceLabel);

                string entryId = $"{sourceLabel}|{fileName}";
                string backupKey = StartupBackupPrefix + entryId;
                bool hasBackup = backupMap.TryGetValue(backupKey, out string? backupJson);
                bool? originalEnabled = null;
                if (hasBackup && !string.IsNullOrWhiteSpace(backupJson))
                {
                    try { originalEnabled = JsonSerializer.Deserialize<bool>(backupJson); } catch { }
                }

                output.Add(new EnhancedStartupAppItem
                {
                    EntryId = entryId,
                    Name = name,
                    Publisher = publisher,
                    ExecutablePath = file,
                    Command = file,
                    StartupSource = sourceLabel,
                    IsEnabled = enabled,
                    EstimatedImpact = "Not measured",
                    IsProtectedSystemOrSecurity = isProtected,
                    ProtectionReason = protReason,
                    RequiresAdminToModify = requiresAdmin,
                    HasBackup = hasBackup,
                    OriginalEnabledState = originalEnabled
                });
            }
        }
        catch { }
    }

    public async Task<OptimizationExecutionResult> SetStartupAppEnabledAsync(
        EnhancedStartupAppItem item,
        bool enabled,
        CancellationToken ct = default)
    {
        // Mandatory safety restriction: never disable protected security, AV, firewall, VPN, driver, or system entries
        if (!enabled && item.IsProtectedSystemOrSecurity)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = item.EntryId,
                OptimizationName = $"Startup: {item.Name}",
                Outcome = OptimizationApplyOutcome.Unsupported,
                Message = $"Protected entry cannot be disabled: {item.ProtectionReason ?? "System or security component"}."
            };
        }

        if (item.RequiresAdminToModify && !IsElevatedAdministrator())
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = item.EntryId,
                OptimizationName = $"Startup: {item.Name}",
                Outcome = OptimizationApplyOutcome.RequiresAdmin,
                Message = $"Administrator privileges are required to modify '{item.StartupSource}' entries."
            };
        }

        try
        {
            var root = item.RequiresAdminToModify ? Registry.LocalMachine : Registry.CurrentUser;
            bool isFolder = item.StartupSource.Contains("Folder", StringComparison.OrdinalIgnoreCase);
            string approvedPath = isFolder ? StartupApprovedFolderSubKey : StartupApprovedRunSubKey;
            string valueName = item.EntryId.Contains('|') ? item.EntryId[(item.EntryId.IndexOf('|') + 1)..] : item.Name;

            // Back up original state once before first modification (never deletes startup entries)
            string backupKey = StartupBackupPrefix + item.EntryId;
            var existingBackup = await _backupRepo.GetBackupAsync(backupKey, ct);
            if (existingBackup is null)
            {
                await _backupRepo.SaveBackupAsync(new OptimizationBackupRecord
                {
                    OptimizationId = backupKey,
                    OriginalValueJson = JsonSerializer.Serialize(item.IsEnabled)
                }, ct);
            }

            using var approvedKey = root.CreateSubKey(approvedPath, writable: true);
            byte[] payload = new byte[12];
            payload[0] = enabled ? (byte)0x02 : (byte)0x03;
            if (!enabled)
            {
                byte[] ft = BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc());
                Array.Copy(ft, 0, payload, 4, 8);
            }
            approvedKey.SetValue(valueName, payload, RegistryValueKind.Binary);

            item.IsEnabled = enabled;
            item.HasBackup = true;

            return new OptimizationExecutionResult
            {
                OptimizationId = item.EntryId,
                OptimizationName = $"Startup: {item.Name}",
                Outcome = OptimizationApplyOutcome.Success,
                Message = enabled
                    ? $"Enabled '{item.Name}' at Windows sign-in (original entry preserved)."
                    : $"Disabled '{item.Name}' via Windows StartupApproved (entry preserved, reversible anytime)."
            };
        }
        catch (Exception ex)
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = item.EntryId,
                OptimizationName = $"Startup: {item.Name}",
                Outcome = OptimizationApplyOutcome.Failed,
                Message = ex.Message
            };
        }
    }

    public async Task<IReadOnlyList<OptimizationExecutionResult>> RestoreStartupAppsAsync(CancellationToken ct = default)
    {
        var results = new List<OptimizationExecutionResult>();
        var current = await EnumerateStartupAppsAsync(ct);
        var backups = (await _backupRepo.GetAllBackupsAsync(ct))
            .Where(b => b.OptimizationId.StartsWith(StartupBackupPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var backup in backups)
        {
            string entryId = backup.OptimizationId[StartupBackupPrefix.Length..];
            var match = current.FirstOrDefault(c => c.EntryId.Equals(entryId, StringComparison.OrdinalIgnoreCase));
            if (match is null) continue;

            bool originalEnabled = true;
            try { originalEnabled = JsonSerializer.Deserialize<bool>(backup.OriginalValueJson); } catch { }

            var res = await SetStartupAppEnabledAsync(match, originalEnabled, ct);
            if (res.Outcome == OptimizationApplyOutcome.Success)
            {
                await _backupRepo.DeleteBackupAsync(backup.OptimizationId, ct);
                res.Message = $"Restored '{match.Name}' to original state ({(originalEnabled ? "Enabled" : "Disabled")}).";
            }
            results.Add(res);
        }

        return results;
    }

    // =========================================================================
    // MODULE 3: SAFE MEMORY DIAGNOSTICS (NO RAM CLEANERS / NO PAGE FILE DISABLE)
    // =========================================================================

    public Task<MemoryDiagnosticsReport> CaptureMemoryDiagnosticsAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var mem = ReadNativeMemoryAndCommit();

            double appWorkingMb = 0;
            double appPrivateMb = 0;
            try
            {
                using var self = Process.GetCurrentProcess();
                self.Refresh();
                appWorkingMb = Math.Round(self.WorkingSet64 / 1_048_576.0, 1);
                appPrivateMb = Math.Round(self.PrivateMemorySize64 / 1_048_576.0, 1);
            }
            catch { }

            var rawApps = new List<ResourceHeavyAppItem>();
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (ProtectedProcesses.Contains(p.ProcessName)) continue;
                        double mb = p.WorkingSet64 / 1_048_576.0;
                        if (mb < 60) continue;

                        double cpuSec = 0;
                        try { cpuSec = p.TotalProcessorTime.TotalSeconds; } catch { }

                        bool closable = ClosableHeavyUserApps.Contains(p.ProcessName);
                        rawApps.Add(new ResourceHeavyAppItem
                        {
                            ProcessId = p.Id,
                            ProcessName = p.ProcessName,
                            MemoryMb = Math.Round(mb, 1),
                            CpuSeconds = Math.Round(cpuSec, 1),
                            CategoryHint = closable ? "User App / Browser / Launcher" : "Application",
                            IsPotentiallyUnnecessaryForGaming = closable && mb >= 200,
                            Recommendation = closable && mb >= 200
                                ? "Optional: close unused windows/tabs manually before gaming to free RAM."
                                : "Active user process — never closed automatically."
                        });
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }

            var topApps = rawApps
                .GroupBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ResourceHeavyAppItem
                {
                    ProcessId = g.First().ProcessId,
                    ProcessName = g.Count() > 1 ? $"{g.Key} ({g.Count()} processes)" : g.Key,
                    MemoryMb = Math.Round(g.Sum(x => x.MemoryMb), 1),
                    CpuSeconds = Math.Round(g.Sum(x => x.CpuSeconds), 1),
                    CategoryHint = g.First().CategoryHint,
                    IsPotentiallyUnnecessaryForGaming = g.Any(x => x.IsPotentiallyUnnecessaryForGaming) || (ClosableHeavyUserApps.Contains(g.Key) && g.Sum(x => x.MemoryMb) >= 300),
                    Recommendation = g.First().Recommendation
                })
                .OrderByDescending(a => a.MemoryMb)
                .Take(12)
                .ToList();

            var suggestions = new List<string>();
            foreach (var heavy in topApps.Where(a => a.IsPotentiallyUnnecessaryForGaming).Take(4))
            {
                suggestions.Add($"Consider closing {heavy.ProcessName} ({heavy.MemoryMb:F0} MB) manually if not needed during gameplay.");
            }
            if (suggestions.Count == 0)
            {
                suggestions.Add("No unusually heavy optional background apps detected right now.");
            }

            ResourcePressureLevel level = mem.MemoryLoadPercent >= 88.0 || mem.AvailPhysGb <= 1.0
                ? ResourcePressureLevel.High
                : (mem.MemoryLoadPercent >= 75.0 || mem.AvailPhysGb <= 2.0 ? ResourcePressureLevel.Elevated : ResourcePressureLevel.Normal);

            string pressureWarning = level switch
            {
                ResourcePressureLevel.High => $"High memory pressure ({mem.MemoryLoadPercent:F0}% used, only {mem.AvailPhysGb:F1} GB available). Closing heavy browser tabs or enabling Lite Mode is recommended.",
                ResourcePressureLevel.Elevated => $"Moderate memory load ({mem.MemoryLoadPercent:F0}% used, {mem.AvailPhysGb:F1} GB available). Monitor heavy background apps before launching games.",
                _ => $"Healthy memory headroom ({mem.AvailPhysGb:F1} GB available of {mem.TotalPhysGb:F1} GB installed)."
            };

            string pageFileStatus = mem.PageFileTotalGb > 0.05
                ? $"Active ({mem.PageFileUsedGb:F1} / {mem.PageFileTotalGb:F1} GB allocated — Windows-managed virtual memory preserved)"
                : "Minimal or disabled (Windows-managed Page File is recommended for stability)";

            bool possibleLeak = appWorkingMb >= 420.0;
            string appMemNote = possibleLeak
                ? $"Gaming VPN Optimizer is using {appWorkingMb:F0} MB working set (elevated — consider switching to Lite Mode or clearing long chart history)."
                : $"Gaming VPN Optimizer footprint is healthy ({appWorkingMb:F0} MB working set, {appPrivateMb:F0} MB private).";

            return new MemoryDiagnosticsReport
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                InstalledRamGb = Math.Round(mem.TotalPhysGb, 1),
                AvailableRamGb = Math.Round(mem.AvailPhysGb, 1),
                UsedRamGb = Math.Round(mem.UsedPhysGb, 1),
                MemoryUtilizationPercent = Math.Round(mem.MemoryLoadPercent, 1),
                PageFileTotalGb = Math.Round(mem.PageFileTotalGb, 1),
                PageFileUsedGb = Math.Round(mem.PageFileUsedGb, 1),
                PageFileStatus = pageFileStatus,
                SystemCommitUsedGb = Math.Round(mem.CommitUsedGb, 1),
                SystemCommitLimitGb = Math.Round(mem.CommitLimitGb, 1),
                PressureLevel = level,
                MemoryPressureWarning = pressureWarning,
                AppWorkingSetMb = appWorkingMb,
                AppPrivateMemoryMb = appPrivateMb,
                PossibleAppMemoryLeakDetected = possibleLeak,
                AppMemoryHealthNote = appMemNote,
                TopMemoryApps = topApps,
                CloseSuggestions = suggestions
            };
        }, ct);
    }

    // =========================================================================
    // MODULE 4: STORAGE OPTIMIZATION (HDD / SSD / NVMe + TRIM RESPECT)
    // =========================================================================

    public async Task<IReadOnlyList<StorageOptimizationDriveInfo>> InspectStorageDrivesAsync(CancellationToken ct = default)
    {
        await EnsureStaticHardwareDetailsCachedAsync(ct);

        var drives = new List<StorageOptimizationDriveInfo>();
        foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed))
        {
            double totalGb = d.TotalSize / 1_073_741_824.0;
            double freeGb = d.AvailableFreeSpace / 1_073_741_824.0;
            double usedPct = totalGb > 0 ? ((totalGb - freeGb) / totalGb) * 100.0 : 0;

            string letter = d.Name.TrimEnd('\\', ':');
            DiskMediaType mediaType = DiskMediaType.Unknown;
            string health = freeGb < 10 ? "Low Free Space (<10 GB)" : (usedPct > 90 ? "Nearly Full (>90%)" : "Healthy");

            if (_cachedDriveMediaMap is not null && _cachedDriveMediaMap.TryGetValue(letter, out var meta))
            {
                mediaType = meta.MediaType;
                if (!string.IsNullOrWhiteSpace(meta.HealthStatus) && !meta.HealthStatus.Equals("Healthy", StringComparison.OrdinalIgnoreCase))
                    health = $"{meta.HealthStatus} · {health}";
            }

            string guidance = mediaType switch
            {
                DiskMediaType.NVMe => "NVMe SSD detected: uses Windows TRIM (ReTrim) only. Indiscriminate defragmentation is blocked.",
                DiskMediaType.SSD => "SSD detected: uses Windows TRIM (ReTrim) only. Indiscriminate defragmentation is blocked.",
                DiskMediaType.HDD => "Mechanical HDD detected: Windows Optimize Drives (Defragment) is supported when fragmented.",
                _ => "Uses Windows built-in Optimize Drives mechanism safely."
            };

            drives.Add(new StorageOptimizationDriveInfo
            {
                DriveName = d.Name,
                VolumeLabel = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                FileSystem = d.DriveFormat,
                MediaType = mediaType,
                TotalGb = Math.Round(totalGb, 1),
                FreeGb = Math.Round(freeGb, 1),
                UsedPercent = Math.Round(usedPct, 1),
                HealthStatus = health,
                TrimOrOptimizeGuidance = guidance
            });
        }

        return drives;
    }

    public async Task<OptimizationExecutionResult> RunWindowsOptimizeDriveAsync(
        StorageOptimizationDriveInfo drive,
        CancellationToken ct = default)
    {
        if (!IsElevatedAdministrator())
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = $"optimize_drive_{drive.DriveName}",
                OptimizationName = $"Optimize Drive {drive.DriveName}",
                Outcome = OptimizationApplyOutcome.RequiresAdmin,
                Message = $"Administrator privileges are required to invoke Windows Optimize-Volume on {drive.DriveName}."
            };
        }

        string letter = drive.DriveName.TrimEnd('\\', ':');
        if (letter.Length != 1 || !char.IsLetter(letter[0]))
        {
            return new OptimizationExecutionResult
            {
                OptimizationId = $"optimize_drive_{drive.DriveName}",
                OptimizationName = $"Optimize Drive {drive.DriveName}",
                Outcome = OptimizationApplyOutcome.Failed,
                Message = "Invalid drive letter."
            };
        }

        // Strict safety rule: NEVER indiscriminately defragment SSD or NVMe! Use ReTrim on SSD/NVMe.
        string psScript = drive.IsSolidState
            ? $"Optimize-Volume -DriveLetter '{letter}' -ReTrim -ErrorAction Stop | Out-Null; Write-Output 'ReTrim completed on {letter}:'"
            : (drive.MediaType == DiskMediaType.HDD
                ? $"Optimize-Volume -DriveLetter '{letter}' -Defrag -ErrorAction Stop | Out-Null; Write-Output 'Optimize/Defrag completed on {letter}:'"
                : $"Optimize-Volume -DriveLetter '{letter}' -Analyze -ErrorAction Stop | Out-Null; Write-Output 'Windows Optimize Drives analysis completed on {letter}:'");

        var (code, output, err) = await RunEncodedPowerShellAsync(psScript, timeoutMs: 120000, ct);
        return new OptimizationExecutionResult
        {
            OptimizationId = $"optimize_drive_{letter}",
            OptimizationName = $"Windows Optimize Drive ({letter}: · {drive.MediaType})",
            Outcome = code == 0 ? OptimizationApplyOutcome.Success : OptimizationApplyOutcome.Failed,
            Message = code == 0
                ? (string.IsNullOrWhiteSpace(output) ? $"Completed {drive.RecommendedWindowsAction} on {letter}:." : output.Trim())
                : $"Optimize-Volume failed: {err.Trim()}"
        };
    }

    // =========================================================================
    // MODULE 8: ACTIONABLE RECOMMENDATIONS WITH STRICT STATUS CLASSIFICATION
    // =========================================================================

    public Task<IReadOnlyList<PerformanceRecommendationItem>> BuildRecommendationsAsync(
        HardwareProfileSnapshot hardware,
        MemoryDiagnosticsReport memory,
        IReadOnlyList<OptimizationItem> systemItems,
        IReadOnlyList<EnhancedStartupAppItem> startupApps,
        CancellationToken ct = default)
    {
        var recs = new List<PerformanceRecommendationItem>();

        foreach (var item in systemItems)
        {
            RecommendationStatus status;
            if (!item.IsSupportedOnSystem)
            {
                status = RecommendationStatus.Unsupported;
            }
            else if (item.IsCurrentlyEnabled)
            {
                status = item.RequiresReboot && item.HasBackup
                    ? RecommendationStatus.RequiresRestart
                    : RecommendationStatus.Applied;
            }
            else
            {
                // Recommend safe user-level responsiveness items based on real hardware/system state
                bool isRecommended = item.Id switch
                {
                    "game_mode" => true,
                    "xbox_game_dvr" => true,
                    "visual_effects" => hardware.TotalRamGb <= 8.5 || hardware.SystemDiskType == DiskMediaType.HDD || memory.PressureLevel != ResourcePressureLevel.Normal,
                    "bg_apps" => memory.PressureLevel != ResourcePressureLevel.Normal || hardware.LogicalProcessorCount <= 4,
                    "clear_temp" => hardware.SystemDiskFreeGb < 30,
                    _ => false
                };

                status = isRecommended ? RecommendationStatus.Recommended : RecommendationStatus.NotApplied;
            }

            recs.Add(new PerformanceRecommendationItem
            {
                Id = item.Id,
                Title = item.Name,
                Description = item.IsSupportedOnSystem ? item.Description : (item.UnsupportedReason ?? item.Description),
                Category = item.Category.ToString(),
                Status = status,
                LinkedOptimizationId = item.Id,
                RequiresAdmin = item.RequiresAdmin,
                RequiresRestart = item.RequiresReboot,
                IsSelectable = item.IsSupportedOnSystem && status is RecommendationStatus.Recommended or RecommendationStatus.NotApplied,
                IsSelected = status == RecommendationStatus.Recommended && !item.RequiresAdmin
            });
        }

        // Advisory recommendations (non-destructive, user-reviewed)
        int nonProtectedEnabledStartup = startupApps.Count(s => s.IsEnabled && !s.IsProtectedSystemOrSecurity);
        if (nonProtectedEnabledStartup >= 5)
        {
            recs.Add(new PerformanceRecommendationItem
            {
                Id = "advisory_startup",
                Title = $"Review {nonProtectedEnabledStartup} enabled non-system startup apps",
                Description = "Open the Startup Manager tab to disable unused third-party apps at sign-in (security, VPN, and driver entries are locked safely).",
                Category = "Startup",
                Status = RecommendationStatus.Recommended,
                IsSelectable = false
            });
        }

        if (memory.PressureLevel == ResourcePressureLevel.High)
        {
            recs.Add(new PerformanceRecommendationItem
            {
                Id = "advisory_memory",
                Title = "High RAM pressure detected — consider Lite Mode & closing unused apps",
                Description = memory.MemoryPressureWarning,
                Category = "Memory",
                Status = RecommendationStatus.Recommended,
                IsSelectable = false
            });
        }

        if (hardware.SystemDiskFreeGb > 0 && hardware.SystemDiskFreeGb < 15)
        {
            recs.Add(new PerformanceRecommendationItem
            {
                Id = "advisory_disk_space",
                Title = $"Low free space on system drive ({hardware.SystemDiskFreeGb:F1} GB remaining)",
                Description = "Run Safe Temporary File Scan in Storage Optimization to preview and clear stale temp/log files safely.",
                Category = "Storage",
                Status = RecommendationStatus.Recommended,
                IsSelectable = false
            });
        }

        return Task.FromResult<IReadOnlyList<PerformanceRecommendationItem>>(recs);
    }

    // =========================================================================
    // LOW-LEVEL WINDOWS NATIVE HELPERS
    // =========================================================================

    private async Task EnsureStaticHardwareDetailsCachedAsync(CancellationToken ct)
    {
        if (_cachedGpuModel is not null && _cachedDriveMediaMap is not null)
            return;

        // Lightweight read-only CIM snapshot (runs once per app session, 8s timeout)
        const string ps = """
            $cores = 0
            try { $cores = (Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum } catch {}
            $gpus = @()
            try {
                foreach ($g in (Get-CimInstance Win32_VideoController)) {
                    $gpus += [PSCustomObject]@{ Name = [string]$g.Name; AdapterRAM = [double]$g.AdapterRAM }
                }
            } catch {}
            $disks = @()
            try {
                $phys = Get-PhysicalDisk -ErrorAction SilentlyContinue
                foreach ($p in (Get-Partition -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter })) {
                    $pd = $phys | Where-Object { $_.DeviceId -eq ([string]$p.DiskNumber) } | Select-Object -First 1
                    $disks += [PSCustomObject]@{
                        DriveLetter = [string]$p.DriveLetter
                        MediaType = if ($pd) { [string]$pd.MediaType } else { 'Unknown' }
                        BusType = if ($pd) { [string]$pd.BusType } else { 'Unknown' }
                        HealthStatus = if ($pd) { [string]$pd.HealthStatus } else { 'Healthy' }
                    }
                }
            } catch {}
            [PSCustomObject]@{ Cores = $cores; Gpus = $gpus; Disks = $disks } | ConvertTo-Json -Depth 4 -Compress
            """;

        var driveMap = new Dictionary<string, (DiskMediaType, string)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var (code, output, _) = await RunEncodedPowerShellAsync(ps, timeoutMs: 8000, ct);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                using var doc = JsonDocument.Parse(output.Trim());
                var root = doc.RootElement;

                if (root.TryGetProperty("Cores", out var coresEl) && coresEl.TryGetInt32(out int cores) && cores > 0)
                    _cachedPhysicalCores = cores;

                if (root.TryGetProperty("Gpus", out var gpusEl))
                {
                    var gpuNames = new List<string>();
                    double maxVramGb = 0;
                    IEnumerable<JsonElement> gpuItems = gpusEl.ValueKind == JsonValueKind.Array
                        ? gpusEl.EnumerateArray()
                        : new[] { gpusEl };

                    foreach (var g in gpuItems)
                    {
                        if (g.ValueKind != JsonValueKind.Object) continue;
                        string name = g.TryGetProperty("Name", out var nEl) ? (nEl.GetString() ?? string.Empty).Trim() : string.Empty;
                        if (!string.IsNullOrWhiteSpace(name))
                            gpuNames.Add(name);
                        if (g.TryGetProperty("AdapterRAM", out var rEl) && rEl.TryGetDouble(out double ramBytes) && ramBytes > 0)
                            maxVramGb = Math.Max(maxVramGb, ramBytes / 1_073_741_824.0);
                    }

                    if (gpuNames.Count > 0)
                        _cachedGpuModel = string.Join(" + ", gpuNames.Distinct(StringComparer.OrdinalIgnoreCase));

                    // Prefer 64-bit qwMemorySize from display driver registry so GPUs > 4GB VRAM report accurately
                    double? regVram = ReadMaxGpuDedicatedVramGbFromRegistry();
                    if (regVram.HasValue && regVram.Value > maxVramGb)
                        maxVramGb = regVram.Value;

                    _cachedGpuVramGb = maxVramGb > 0.1 ? Math.Round(maxVramGb, 1) : null;
                }

                if (root.TryGetProperty("Disks", out var disksEl))
                {
                    IEnumerable<JsonElement> diskItems = disksEl.ValueKind == JsonValueKind.Array
                        ? disksEl.EnumerateArray()
                        : new[] { disksEl };

                    foreach (var d in diskItems)
                    {
                        if (d.ValueKind != JsonValueKind.Object) continue;
                        string letter = d.TryGetProperty("DriveLetter", out var dl) ? (dl.GetString() ?? string.Empty).Trim() : string.Empty;
                        if (string.IsNullOrWhiteSpace(letter)) continue;

                        string media = d.TryGetProperty("MediaType", out var mt) ? (mt.GetString() ?? string.Empty) : string.Empty;
                        string bus = d.TryGetProperty("BusType", out var bt) ? (bt.GetString() ?? string.Empty) : string.Empty;
                        string health = d.TryGetProperty("HealthStatus", out var hs) ? (hs.GetString() ?? "Healthy") : "Healthy";

                        DiskMediaType parsed = ParseDiskMediaType(media, bus);
                        driveMap[letter] = (parsed, health);
                    }
                }
            }
        }
        catch { }

        _cachedGpuModel ??= "Windows Display Adapter";
        _cachedDriveMediaMap = driveMap;
    }

    public static DiskMediaType ParseDiskMediaType(string? mediaType, string? busType)
    {
        if (!string.IsNullOrWhiteSpace(busType) &&
            (busType.Equals("NVMe", StringComparison.OrdinalIgnoreCase) || busType == "17"))
            return DiskMediaType.NVMe;

        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            if (mediaType.Contains("SSD", StringComparison.OrdinalIgnoreCase) || mediaType == "4")
                return DiskMediaType.SSD;
            if (mediaType.Contains("HDD", StringComparison.OrdinalIgnoreCase) || mediaType == "3")
                return DiskMediaType.HDD;
        }

        return DiskMediaType.Unknown;
    }

    private static string ReadCpuModelFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            string? name = key?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(name))
                return System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ");
        }
        catch { }
        return $"Windows CPU ({Environment.ProcessorCount} threads)";
    }

    private static (string Summary, int Build) ReadWindowsVersionFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            string displayVer = key?.GetValue("DisplayVersion")?.ToString() ?? string.Empty;
            string buildStr = key?.GetValue("CurrentBuild")?.ToString() ?? Environment.OSVersion.Version.Build.ToString();
            int.TryParse(buildStr, out int build);
            string edition = build >= 22000 ? "Windows 11" : "Windows 10";
            string summary = string.IsNullOrWhiteSpace(displayVer)
                ? $"{edition} (Build {build})"
                : $"{edition} {displayVer} (Build {build})";
            return (summary, build);
        }
        catch
        {
            return (Environment.OSVersion.VersionString, Environment.OSVersion.Version.Build);
        }
    }

    private static double? ReadMaxGpuDedicatedVramGbFromRegistry()
    {
        double maxGb = 0;
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\ControlSet001\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", writable: false);
            if (classKey is null) return null;
            foreach (string sub in classKey.GetSubKeyNames())
            {
                if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                try
                {
                    using var gpuKey = classKey.OpenSubKey(sub, writable: false);
                    object? qw = gpuKey?.GetValue("HardwareInformation.qwMemorySize");
                    if (qw is long l && l > 0)
                        maxGb = Math.Max(maxGb, l / 1_073_741_824.0);
                    else if (qw is byte[] bytes && bytes.Length >= 8)
                    {
                        ulong u = BitConverter.ToUInt64(bytes, 0);
                        if (u > 0) maxGb = Math.Max(maxGb, u / 1_073_741_824.0);
                    }
                }
                catch { }
            }
        }
        catch { }
        return maxGb > 0.1 ? maxGb : null;
    }

    private static (bool HasBattery, bool OnAc, int? BatteryPct, string Summary) ReadNativePowerStatus()
    {
        if (!GetSystemPowerStatus(out var st))
            return (false, true, null, "AC Power");

        bool hasBattery = (st.BatteryFlag & 128) == 0 && st.BatteryFlag != 255;
        bool onAc = st.ACLineStatus == 1 || !hasBattery;
        int? pct = st.BatteryLifePercent <= 100 ? st.BatteryLifePercent : null;

        string summary = !hasBattery
            ? "Desktop / AC Power"
            : onAc
                ? $"Plugged In (AC{(pct.HasValue ? $", {pct}%" : "")})"
                : $"On Battery ({(pct.HasValue ? $"{pct}%" : "Unknown")})";
        return (hasBattery, onAc, pct, summary);
    }

    private readonly record struct NativeMemoryInfo(
        double TotalPhysGb,
        double AvailPhysGb,
        double UsedPhysGb,
        double MemoryLoadPercent,
        double PageFileTotalGb,
        double PageFileUsedGb,
        double CommitUsedGb,
        double CommitLimitGb);

    private static NativeMemoryInfo ReadNativeMemoryAndCommit()
    {
        double totalPhys = 0, availPhys = 0, usedPhys = 0, loadPct = 0;
        double pfTotal = 0, pfUsed = 0, commitUsed = 0, commitLimit = 0;

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            totalPhys = mem.ullTotalPhys / 1_073_741_824.0;
            availPhys = mem.ullAvailPhys / 1_073_741_824.0;
            usedPhys = Math.Max(0, totalPhys - availPhys);
            loadPct = totalPhys > 0 ? (usedPhys / totalPhys) * 100.0 : mem.dwMemoryLoad;

            // TotalPageFile in MEMORYSTATUSEX is actually System Commit Limit (RAM + PageFile)
            commitLimit = mem.ullTotalPageFile / 1_073_741_824.0;
            commitUsed = Math.Max(0, (mem.ullTotalPageFile - mem.ullAvailPageFile) / 1_073_741_824.0);
            pfTotal = Math.Max(0, commitLimit - totalPhys);
            pfUsed = Math.Max(0, commitUsed - usedPhys);
        }

        var perf = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (GetPerformanceInfo(out perf, perf.cb) && perf.PageSize > 0)
        {
            double pageSize = perf.PageSize;
            commitUsed = (perf.CommitTotal * pageSize) / 1_073_741_824.0;
            commitLimit = (perf.CommitLimit * pageSize) / 1_073_741_824.0;
            pfTotal = Math.Max(0, commitLimit - totalPhys);
        }

        return new NativeMemoryInfo(totalPhys, availPhys, usedPhys, loadPct, pfTotal, pfUsed, commitUsed, commitLimit);
    }

    private double SampleCpuPercentLightweight()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        long i = ToLong(idle), k = ToLong(kernel), u = ToLong(user);
        if (_prevKernelTicks == 0 && _prevUserTicks == 0)
        {
            _prevIdleTicks = i; _prevKernelTicks = k; _prevUserTicks = u;
            Thread.Sleep(100);
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            i = ToLong(idle); k = ToLong(kernel); u = ToLong(user);
        }

        long dIdle = i - _prevIdleTicks;
        long dKernel = k - _prevKernelTicks;
        long dUser = u - _prevUserTicks;
        _prevIdleTicks = i; _prevKernelTicks = k; _prevUserTicks = u;

        long total = dKernel + dUser;
        return total <= 0 ? 0 : Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
    }

    private static bool ReadStartupApprovedEnabled(RegistryKey? approvedKey, string valueName, bool defaultEnabled)
    {
        try
        {
            if (approvedKey?.GetValue(valueName) is byte[] bytes && bytes.Length >= 4)
            {
                // Windows StartupApproved: 0x02 / 0x06 = enabled; odd values (0x03 / 0x07 / etc.) = disabled
                return (bytes[0] & 0x01) == 0;
            }
        }
        catch { }
        return defaultEnabled;
    }

    private static string ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return string.Empty;
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1) return Environment.ExpandEnvironmentVariables(trimmed[1..endQuote]);
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
            return Environment.ExpandEnvironmentVariables(trimmed[..(exeIdx + 4)].Trim('"'));

        int space = trimmed.IndexOf(' ');
        return Environment.ExpandEnvironmentVariables(space > 0 ? trimmed[..space] : trimmed);
    }

    private static string ReadFilePublisher(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.CompanyName))
                    return info.CompanyName.Trim();
            }
        }
        catch { }
        return "Unknown";
    }

    private static string EstimateStartupImpact(string exePath, string command)
    {
        string lower = $"{exePath} {command}".ToLowerInvariant();
        if (lower.Contains("electron") || lower.Contains("discord") || lower.Contains("teams") ||
            lower.Contains("steam") || lower.Contains("epicgames") || lower.Contains("adobe") ||
            lower.Contains("onedrive") || lower.Contains("spotify") || lower.Contains("chrome") || lower.Contains("msedge"))
            return "High (estimated)";

        try
        {
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                long sizeMb = new FileInfo(exePath).Length / 1_048_576;
                if (sizeMb >= 30) return "Medium (estimated)";
                return "Low (estimated)";
            }
        }
        catch { }
        return "Not measured";
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunEncodedPowerShellAsync(
        string script, int timeoutMs, CancellationToken ct)
    {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        proc.Start();
        var stdOutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = proc.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-1, string.Empty, "Timed out");
        }

        return (proc.ExitCode, await stdOutTask, await stdErrTask);
    }

    private static long ToLong(FILETIME ft) => ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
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
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);
}

