using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Optimizer;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class AdaptivePerformanceOptimizerTests
{
    [Fact]
    public void HardwareClassifier_ClassifiesAllFourReferenceProfilesUsingMultiFactorHeuristics()
    {
        // Profile 1: Low-end (4GB RAM, 2 logical CPU threads, HDD) -> LITE MODE
        var lowEnd = AdaptivePerformanceEngine.ClassifyHardware(new HardwareProfileSnapshot
        {
            CpuModel = "Intel Celeron N4020",
            LogicalProcessorCount = 2,
            PhysicalCoreCount = 2,
            TotalRamGb = 4.0,
            AvailableRamGb = 1.3,
            SystemDiskType = DiskMediaType.HDD,
            CurrentMemoryPressurePercent = 67.5
        });
        Assert.Equal(AdaptivePerformanceProfile.Lite, lowEnd.RecommendedProfile);
        Assert.True(lowEnd.IsLowRam);
        Assert.True(lowEnd.IsLowCpu);
        Assert.True(lowEnd.IsHddSystem);

        // Profile 2: Entry-level (8GB RAM, 4 logical CPU threads, SSD) -> BALANCED MODE
        var entry = AdaptivePerformanceEngine.ClassifyHardware(new HardwareProfileSnapshot
        {
            CpuModel = "Intel Core i3-10100",
            LogicalProcessorCount = 4,
            PhysicalCoreCount = 4,
            TotalRamGb = 8.0,
            AvailableRamGb = 3.8,
            SystemDiskType = DiskMediaType.SSD,
            CurrentMemoryPressurePercent = 52.5
        });
        Assert.Equal(AdaptivePerformanceProfile.Balanced, entry.RecommendedProfile);

        // Multi-factor check: 8GB RAM + 4 threads + HDD + high memory pressure -> LITE MODE (not RAM-only!)
        var entryPressuredHdd = AdaptivePerformanceEngine.ClassifyHardware(new HardwareProfileSnapshot
        {
            CpuModel = "Intel Core i3-8130U",
            LogicalProcessorCount = 4,
            PhysicalCoreCount = 2,
            TotalRamGb = 8.0,
            AvailableRamGb = 0.9,
            SystemDiskType = DiskMediaType.HDD,
            CurrentMemoryPressurePercent = 88.8
        });
        Assert.Equal(AdaptivePerformanceProfile.Lite, entryPressuredHdd.RecommendedProfile);
        Assert.True(entryPressuredHdd.IsUnderMemoryPressure);

        // Profile 3: Mainstream (16GB RAM, modern 12-thread CPU, SSD) -> PERFORMANCE MODE
        var mainstream = AdaptivePerformanceEngine.ClassifyHardware(new HardwareProfileSnapshot
        {
            CpuModel = "AMD Ryzen 5 5600H",
            LogicalProcessorCount = 12,
            PhysicalCoreCount = 6,
            TotalRamGb = 16.0,
            AvailableRamGb = 9.5,
            SystemDiskType = DiskMediaType.SSD,
            CurrentMemoryPressurePercent = 40.6
        });
        Assert.Equal(AdaptivePerformanceProfile.Performance, mainstream.RecommendedProfile);

        // Profile 4: High-end (32GB RAM, 16-thread CPU, NVMe) -> PERFORMANCE MODE
        var highEnd = AdaptivePerformanceEngine.ClassifyHardware(new HardwareProfileSnapshot
        {
            CpuModel = "Intel Core i7-13700H",
            LogicalProcessorCount = 20,
            PhysicalCoreCount = 14,
            TotalRamGb = 32.0,
            AvailableRamGb = 22.0,
            SystemDiskType = DiskMediaType.NVMe,
            CurrentMemoryPressurePercent = 31.2
        });
        Assert.Equal(AdaptivePerformanceProfile.Performance, highEnd.RecommendedProfile);
        Assert.True(highEnd.CompositeHardwareScore >= 90);
    }

    [Fact]
    public void AdaptiveRuntimeTuning_EnforcesProfileDefaults_TrayThrottle_AndPressureThrottle()
    {
        var lite = AdaptivePerformanceEngine.ComputeEffectiveTuning(AdaptivePerformanceProfile.Lite, false, false);
        Assert.Equal(5, lite.ResourceMonitorIntervalSeconds);
        Assert.False(lite.PassiveNetworkMonitoringEnabled);
        Assert.Equal(2, lite.MaxServerScanConcurrency);
        Assert.Equal(120, lite.MaxChartPoints);
        Assert.False(lite.EnableUiAnimations);
        Assert.True(lite.LazyPageLoading);

        var balanced = AdaptivePerformanceEngine.ComputeEffectiveTuning(AdaptivePerformanceProfile.Balanced, false, false);
        Assert.Equal(3, balanced.ResourceMonitorIntervalSeconds);
        Assert.True(balanced.PassiveNetworkMonitoringEnabled);
        Assert.Equal(4, balanced.MaxServerScanConcurrency);
        Assert.Equal(300, balanced.MaxChartPoints);
        Assert.True(balanced.EnableUiAnimations);

        var perf = AdaptivePerformanceEngine.ComputeEffectiveTuning(AdaptivePerformanceProfile.Performance, false, false);
        Assert.Equal(2, perf.ResourceMonitorIntervalSeconds);
        Assert.Equal(8, perf.MaxServerScanConcurrency);
        Assert.Equal(600, perf.MaxChartPoints);

        // Hidden in tray -> pauses animations & passive network monitoring, slows UI timer >= 15s
        var hiddenPerf = AdaptivePerformanceEngine.ComputeEffectiveTuning(AdaptivePerformanceProfile.Performance, isWindowHiddenOrMinimized: true, isPressureThrottled: false);
        Assert.False(hiddenPerf.EnableUiAnimations);
        Assert.False(hiddenPerf.PassiveNetworkMonitoringEnabled);
        Assert.True(hiddenPerf.ResourceMonitorIntervalSeconds >= 15);

        // High resource pressure -> clamps concurrency <= 2, chart cap <= 120, animations OFF
        var pressuredPerf = AdaptivePerformanceEngine.ComputeEffectiveTuning(AdaptivePerformanceProfile.Performance, isWindowHiddenOrMinimized: false, isPressureThrottled: true);
        Assert.Equal(2, pressuredPerf.MaxServerScanConcurrency);
        Assert.Equal(120, pressuredPerf.MaxChartPoints);
        Assert.False(pressuredPerf.EnableUiAnimations);
    }

    [Fact]
    public void ResourcePressureTracker_UsesHysteresisToIgnoreShortSpikesAndPreventFlapping()
    {
        var tracker = new ResourcePressureHysteresisTracker();

        // 2 short CPU spikes must NOT trigger throttling
        tracker.EvaluateSample(availableRamGb: 6.0, memoryUsagePercent: 60, systemCpuPercent: 95, systemDiskPercent: 40, appMemoryMb: 120);
        Assert.False(tracker.IsPressureThrottleActive);
        tracker.EvaluateSample(availableRamGb: 6.0, memoryUsagePercent: 60, systemCpuPercent: 96, systemDiskPercent: 40, appMemoryMb: 120);
        Assert.False(tracker.IsPressureThrottleActive);

        // Brief recovery resets high streak
        tracker.EvaluateSample(availableRamGb: 6.0, memoryUsagePercent: 55, systemCpuPercent: 30, systemDiskPercent: 40, appMemoryMb: 120);
        Assert.False(tracker.IsPressureThrottleActive);

        // 3 consecutive sustained high samples MUST trigger throttling
        for (int i = 0; i < 3; i++)
            tracker.EvaluateSample(availableRamGb: 0.7, memoryUsagePercent: 92, systemCpuPercent: 91, systemDiskPercent: 50, appMemoryMb: 140);
        Assert.True(tracker.IsPressureThrottleActive);
        Assert.Equal(ResourcePressureLevel.High, tracker.CurrentLevel);

        // 3 calm samples are not enough yet (needs 4 consecutive calm samples to release -> hysteresis)
        for (int i = 0; i < 3; i++)
            tracker.EvaluateSample(availableRamGb: 5.0, memoryUsagePercent: 55, systemCpuPercent: 25, systemDiskPercent: 30, appMemoryMb: 120);
        Assert.True(tracker.IsPressureThrottleActive);

        // 4th consecutive calm sample cleanly releases throttling
        tracker.EvaluateSample(availableRamGb: 5.0, memoryUsagePercent: 55, systemCpuPercent: 25, systemDiskPercent: 30, appMemoryMb: 120);
        Assert.False(tracker.IsPressureThrottleActive);
        Assert.Equal(ResourcePressureLevel.Normal, tracker.CurrentLevel);
    }

    [Fact]
    public void StartupProtectionGuard_StrictlyLocksSecurityAntivirusVpnDriversAndSystemPaths()
    {
        Assert.True(AdaptivePerformanceEngine.ClassifyStartupProtection("SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe", "Microsoft Corporation", "HKLM Run").IsProtected);
        Assert.True(AdaptivePerformanceEngine.ClassifyStartupProtection("WireGuard", @"C:\Program Files\WireGuard\wireguard.exe", "WireGuard LLC", "HKCU Run").IsProtected);
        Assert.True(AdaptivePerformanceEngine.ClassifyStartupProtection("RtkAudUService", @"C:\Windows\System32\DriverStore\Realtek.exe", "Realtek Semiconductor", "HKLM Run").IsProtected);
        Assert.True(AdaptivePerformanceEngine.ClassifyStartupProtection("NVIDIA App", @"C:\Program Files\NVIDIA Corporation\nvcontainer.exe", "NVIDIA Corporation", "HKLM Run").IsProtected);
        Assert.True(AdaptivePerformanceEngine.ClassifyStartupProtection("Windows Narrator", @"C:\Windows\System32\Narrator.exe", "Microsoft", "HKCU Run").IsProtected);

        // Ordinary third-party user apps are allowed to be toggled by user consent
        Assert.False(AdaptivePerformanceEngine.ClassifyStartupProtection("Discord", @"C:\Users\Test\AppData\Local\Discord\Update.exe --processStart Discord.exe", "Discord Inc.", "HKCU Run").IsProtected);
        Assert.False(AdaptivePerformanceEngine.ClassifyStartupProtection("Spotify", @"C:\Users\Test\AppData\Roaming\Spotify\Spotify.exe", "Spotify AB", "HKCU Run").IsProtected);
    }

    [Fact]
    public void DiskMediaTypeParser_IdentifiesNvmeSsdAndHddAccurately()
    {
        Assert.Equal(DiskMediaType.NVMe, AdaptiveHardwareAndSystemService.ParseDiskMediaType("SSD", "NVMe"));
        Assert.Equal(DiskMediaType.NVMe, AdaptiveHardwareAndSystemService.ParseDiskMediaType("4", "17"));
        Assert.Equal(DiskMediaType.SSD, AdaptiveHardwareAndSystemService.ParseDiskMediaType("SSD", "SATA"));
        Assert.Equal(DiskMediaType.HDD, AdaptiveHardwareAndSystemService.ParseDiskMediaType("HDD", "SATA"));
    }

    [Fact]
    public async Task LiveHostVerification_AdaptiveHardwareMemoryStartupAndStorage_RunCleanlyOnRealPc()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_adapt_" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new SqliteDatabaseContext(new AppPaths(tempDir));
            await db.InitializeSchemaAsync();
            var backupRepo = new SqliteOptimizationBackupRepository(db);
            var svc = new AdaptiveHardwareAndSystemService(backupRepo);

            var hw = await svc.DetectHardwareProfileAsync();
            Assert.False(string.IsNullOrWhiteSpace(hw.CpuModel));
            Assert.True(hw.LogicalProcessorCount >= 1);
            Assert.True(hw.TotalRamGb > 0);
            Assert.True(hw.WindowsBuildNumber >= 10000);

            var cls = AdaptivePerformanceEngine.ClassifyHardware(hw);
            Assert.False(string.IsNullOrWhiteSpace(cls.ClassificationReason));

            var mem = await svc.CaptureMemoryDiagnosticsAsync();
            Assert.True(mem.InstalledRamGb > 0);
            Assert.True(mem.AppWorkingSetMb > 0);
            Assert.False(string.IsNullOrWhiteSpace(mem.PageFileStatus));

            var drives = await svc.InspectStorageDrivesAsync();
            Assert.NotEmpty(drives);

            var startups = await svc.EnumerateStartupAppsAsync();
            Assert.NotNull(startups);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task AdaptiveSettings_PersistProfileOverrideAndCustomLimitsAcrossRestarts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_aset_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(new AppPaths(tempDir));
            var s = await store.LoadAsync();
            s.HasCompletedHardwareAssessment = true;
            s.AdaptiveProfileUserOverride = true;
            s.PerformanceProfile = AdaptivePerformanceProfile.Lite;
            s.DetectedRecommendedProfile = AdaptivePerformanceProfile.Performance;
            s.CustomScanConcurrency = 2;
            s.CustomResourceMonitorSeconds = 6;
            await store.SaveAsync(s);

            var reloaded = await store.LoadAsync();
            Assert.True(reloaded.HasCompletedHardwareAssessment);
            Assert.True(reloaded.AdaptiveProfileUserOverride);
            Assert.Equal(AdaptivePerformanceProfile.Lite, reloaded.PerformanceProfile);
            Assert.Equal(AdaptivePerformanceProfile.Performance, reloaded.DetectedRecommendedProfile);
            Assert.Equal(2, reloaded.CustomScanConcurrency);
            Assert.Equal(6, reloaded.CustomResourceMonitorSeconds);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}

