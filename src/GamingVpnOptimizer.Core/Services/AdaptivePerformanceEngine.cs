using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Services;

/// <summary>
/// Pure, unit-testable adaptive performance heuristics:
/// - Module 1: Multi-factor hardware classification (Lite / Balanced / Performance)
/// - Module 2: Startup safety protection guard (never disables Defender/AV/Firewall/VPN/Drivers/Accessibility)
/// - Module 6: Adaptive application runtime tuning (visible vs hidden/tray vs pressure-throttled)
/// - Module 7: Resource pressure detection with hysteresis (prevents flapping on short CPU spikes)
/// </summary>
public static class AdaptivePerformanceEngine
{
    private static readonly string[] ProtectedSecurityAndSystemKeywords =
    {
        "windows defender", "securityhealth", "msmpeng", "mpcmdrun", "windefend",
        "malwarebytes", "kaspersky", "bitdefender", "eset", "avast", "avg", "norton", "mcafee", "crowdstrike", "sentinelone",
        "firewall", "wireguard", "openvpn", "tap-windows", "wintun", "tailscale", "zerotier", "cloudflare warp", "protonvpn", "nordvpn",
        "realtek", "intel", "igfx", "igcc", "mediatek", "qualcomm", "atheros", "broadcom", "killer network",
        "nvidia", "nvcontainer", "amd", "radeon", "synaptics", "elan", "hid", "bluetooth", "audio", "waves", "dolby",
        "narrator", "magnify", "osk.exe", "ctfmon", "sihost", "explorer.exe", "dwm.exe", "csrss", "lsass", "winlogon",
        "gamingvpnoptimizer"
    };

    /// <summary>
    /// Classifies hardware using multiple weighted factors (RAM, CPU threads/cores, disk type, memory pressure)
    /// rather than relying solely on RAM.
    /// </summary>
    public static HardwareClassificationResult ClassifyHardware(HardwareProfileSnapshot hw)
    {
        var factors = new List<string>();

        bool isLowRam = hw.TotalRamGb > 0 && hw.TotalRamGb <= 4.5;
        bool isEntryRam = hw.TotalRamGb > 4.5 && hw.TotalRamGb < 14.5;
        bool isHighRam = hw.TotalRamGb >= 14.5;

        bool isLowCpu = hw.LogicalProcessorCount <= 2;
        bool isModernMultiCore = hw.LogicalProcessorCount >= 8 || hw.PhysicalCoreCount >= 6;
        bool isHdd = hw.SystemDiskType == DiskMediaType.HDD;
        bool isFastSolidState = hw.SystemDiskType is DiskMediaType.SSD or DiskMediaType.NVMe;
        bool isMemoryPressured = hw.CurrentMemoryPressurePercent >= 85.0 ||
                                 (hw.AvailableRamGb > 0 && hw.AvailableRamGb <= 1.2);

        int score = 0;

        // Factor 1: Total RAM (0–40 pts)
        if (isHighRam)
        {
            score += 40;
            factors.Add($"RAM: {hw.TotalRamGb:F1} GB (High capacity)");
        }
        else if (isEntryRam)
        {
            score += 22;
            factors.Add($"RAM: {hw.TotalRamGb:F1} GB (Mainstream)");
        }
        else
        {
            score += 5;
            factors.Add($"RAM: {hw.TotalRamGb:F1} GB (Low-memory system)");
        }

        // Factor 2: CPU Logical Processors / Cores (0–30 pts)
        if (isModernMultiCore)
        {
            score += 30;
            factors.Add($"CPU: {hw.LogicalProcessorCount} logical threads ({(hw.PhysicalCoreCount > 0 ? hw.PhysicalCoreCount + " cores" : "multi-core")})");
        }
        else if (hw.LogicalProcessorCount >= 4)
        {
            score += 18;
            factors.Add($"CPU: {hw.LogicalProcessorCount} logical threads (Mainstream)");
        }
        else
        {
            score += 4;
            factors.Add($"CPU: {hw.LogicalProcessorCount} logical thread(s) (Low-thread CPU)");
        }

        // Factor 3: System Storage Type (0–20 pts)
        if (hw.SystemDiskType == DiskMediaType.NVMe)
        {
            score += 20;
            factors.Add("System Disk: NVMe SSD");
        }
        else if (hw.SystemDiskType == DiskMediaType.SSD)
        {
            score += 16;
            factors.Add("System Disk: SSD");
        }
        else if (isHdd)
        {
            score += 3;
            factors.Add("System Disk: Mechanical HDD (higher I/O latency)");
        }
        else
        {
            score += 10;
            factors.Add("System Disk: Type not reported by firmware");
        }

        // Factor 4: Current Memory Pressure (0–10 pts)
        if (isMemoryPressured)
        {
            score -= 10;
            factors.Add($"Memory Pressure: High ({hw.CurrentMemoryPressurePercent:F0}% used, {hw.AvailableRamGb:F1} GB available)");
        }
        else
        {
            score += 10;
            factors.Add($"Memory Headroom: Healthy ({hw.AvailableRamGb:F1} GB available)");
        }

        // Multi-factor decision (hard guards for truly low-end PCs, weighted score for borderline cases)
        AdaptivePerformanceProfile profile;
        string reason;

        if (isLowRam || isLowCpu || (isHdd && !isHighRam) || (isMemoryPressured && !isHighRam))
        {
            profile = AdaptivePerformanceProfile.Lite;
            var triggers = new List<string>();
            if (isLowRam) triggers.Add($"<= 4GB RAM ({hw.TotalRamGb:F1} GB)");
            if (isLowCpu) triggers.Add($"<= 2 CPU threads ({hw.LogicalProcessorCount})");
            if (isHdd && !isHighRam) triggers.Add("HDD system drive");
            if (isMemoryPressured && !isHighRam) triggers.Add($"high memory pressure ({hw.CurrentMemoryPressurePercent:F0}%)");
            reason = $"Lite Mode recommended to keep CPU, RAM, and disk overhead minimal ({string.Join(", ", triggers)}).";
        }
        else if (isHighRam && isModernMultiCore && isFastSolidState && !isMemoryPressured && score >= 80)
        {
            profile = AdaptivePerformanceProfile.Performance;
            reason = $"Performance Mode recommended ({hw.TotalRamGb:F1} GB RAM, {hw.LogicalProcessorCount} CPU threads, {hw.SystemDiskType} storage).";
        }
        else
        {
            profile = AdaptivePerformanceProfile.Balanced;
            reason = $"Balanced Mode recommended for steady responsiveness and moderate background usage ({hw.TotalRamGb:F1} GB RAM, {hw.LogicalProcessorCount} CPU threads, {hw.SystemDiskType}).";
        }

        return new HardwareClassificationResult
        {
            RecommendedProfile = profile,
            ClassificationReason = reason,
            CompositeHardwareScore = Math.Clamp(score, 0, 100),
            IsLowRam = isLowRam,
            IsLowCpu = isLowCpu,
            IsHddSystem = isHdd,
            IsUnderMemoryPressure = isMemoryPressured,
            FactorSummaries = factors
        };
    }

    /// <summary>
    /// Computes effective runtime tuning for Gaming VPN Optimizer itself, respecting
    /// Lite/Balanced/Performance defaults, user overrides, hidden-in-tray throttling, and resource pressure.
    /// </summary>
    public static AdaptiveRuntimeTuning ComputeEffectiveTuning(
        AdaptivePerformanceProfile profile,
        bool isWindowHiddenOrMinimized,
        bool isPressureThrottled,
        int? customScanConcurrency = null,
        int? customMonitorIntervalSec = null)
    {
        (int baseInterval, bool passiveNet, int baseConcurrency, int baseChartPoints, bool baseAnim, bool lazyLoad, int maxLogs) =
            profile switch
            {
                AdaptivePerformanceProfile.Lite => (5, false, 2, 120, false, true, 5),
                AdaptivePerformanceProfile.Balanced => (3, true, 4, 300, true, true, 10),
                AdaptivePerformanceProfile.Performance => (2, true, 8, 600, true, false, 14),
                _ => (3, true, 4, 300, true, true, 10)
            };

        int interval = customMonitorIntervalSec.HasValue
            ? Math.Clamp(customMonitorIntervalSec.Value, 1, 30)
            : baseInterval;
        int concurrency = customScanConcurrency.HasValue
            ? Math.Clamp(customScanConcurrency.Value, 1, 12)
            : baseConcurrency;
        int chartPoints = baseChartPoints;
        bool animations = baseAnim;
        bool passiveMonitoring = passiveNet;

        // Module 6D: Adaptive Background Management when minimized or hidden in tray
        if (isWindowHiddenOrMinimized)
        {
            animations = false;
            passiveMonitoring = false;
            interval = Math.Max(interval, 15); // Avoid frequent CPU wake-ups while hidden
        }

        // Module 7: Automatic Resource Pressure throttling (never throttles VPN tunnel/kill-switch)
        if (isPressureThrottled)
        {
            animations = false;
            passiveMonitoring = false;
            interval = Math.Max(interval, 8);
            concurrency = Math.Min(concurrency, 2);
            chartPoints = Math.Min(chartPoints, 120);
        }

        return new AdaptiveRuntimeTuning(
            profile,
            interval,
            passiveMonitoring,
            concurrency,
            chartPoints,
            animations,
            lazyLoad,
            maxLogs,
            isWindowHiddenOrMinimized,
            isPressureThrottled);
    }

    /// <summary>
    /// Module 2: Determines whether a startup entry belongs to Windows security, antivirus,
    /// firewall, VPN, network/hardware drivers, accessibility, or system-critical paths.
    /// Protected entries are locked from being disabled automatically or accidentally.
    /// </summary>
    public static (bool IsProtected, string? Reason) ClassifyStartupProtection(
        string name,
        string command,
        string publisher,
        string startupSource)
    {
        string combined = $"{name} {command} {publisher}".ToLowerInvariant();

        if (combined.Contains("windows defender") || combined.Contains("securityhealth") ||
            combined.Contains("msmpeng") || combined.Contains("windefend"))
            return (true, "Windows Security component (protected)");

        if (combined.Contains("antivirus") || combined.Contains("malwarebytes") ||
            combined.Contains("kaspersky") || combined.Contains("bitdefender") ||
            combined.Contains("eset") || combined.Contains("avast") || combined.Contains("norton") ||
            combined.Contains("mcafee") || combined.Contains("crowdstrike") || combined.Contains("sentinelone"))
            return (true, "Antivirus / endpoint security (protected)");

        if (combined.Contains("firewall"))
            return (true, "Firewall component (protected)");

        if (combined.Contains("wireguard") || combined.Contains("openvpn") ||
            combined.Contains("wintun") || combined.Contains("tailscale") ||
            combined.Contains("gamingvpnoptimizer") || combined.Contains("vpn"))
            return (true, "VPN service or tunnel component (protected)");

        if (combined.Contains("narrator") || combined.Contains("magnify") ||
            combined.Contains("osk.exe") || combined.Contains("ctfmon"))
            return (true, "Essential accessibility / input service (protected)");

        if (combined.Contains("realtek") || combined.Contains("intel") || combined.Contains("mediatek") ||
            combined.Contains("qualcomm") || combined.Contains("broadcom") || combined.Contains("nvidia") ||
            combined.Contains("radeon") || combined.Contains("synaptics") || combined.Contains("elan") ||
            combined.Contains("killer network") || combined.Contains("bluetooth") || combined.Contains("audio"))
            return (true, "Hardware or network driver utility (protected)");

        string cmdLower = (command ?? string.Empty).ToLowerInvariant();
        if (cmdLower.Contains(@"\windows\system32\") || cmdLower.Contains(@"\windows\syswow64\"))
            return (true, "Windows system binary path (protected)");

        foreach (string kw in ProtectedSecurityAndSystemKeywords)
        {
            if (combined.Contains(kw))
                return (true, "System-critical or protected component");
        }

        // Unknown publisher inside HKLM is treated cautiously
        if (startupSource.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(publisher) || publisher.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) &&
            string.IsNullOrWhiteSpace(command))
        {
            return (true, "Unknown machine-wide system entry (protected)");
        }

        return (false, null);
    }
}

/// <summary>
/// Module 7: Stateful resource pressure evaluator with strict hysteresis.
/// Requires 3 consecutive high-pressure readings to engage throttling (ignores short CPU spikes)
/// and 4 consecutive calm readings below lower recovery thresholds to release throttling.
/// </summary>
public sealed class ResourcePressureHysteresisTracker
{
    public const int TriggerConsecutiveSamples = 3;
    public const int ReleaseConsecutiveSamples = 4;

    private int _highStreak;
    private int _calmStreak;
    private readonly Queue<double> _recentAppMemoryMb = new();

    public bool IsPressureThrottleActive { get; private set; }
    public ResourcePressureLevel CurrentLevel { get; private set; } = ResourcePressureLevel.Normal;
    public string StatusSummary { get; private set; } = "Normal — Resource usage is healthy.";
    public bool PossibleAppMemoryLeakDetected { get; private set; }

    public ResourcePressureLevel EvaluateSample(
        double availableRamGb,
        double memoryUsagePercent,
        double systemCpuPercent,
        double systemDiskPercent,
        double appMemoryMb)
    {
        // Track own app memory trend (last 20 samples) to spot monotonic leak growth > +120 MB above 350 MB
        _recentAppMemoryMb.Enqueue(appMemoryMb);
        while (_recentAppMemoryMb.Count > 20)
            _recentAppMemoryMb.Dequeue();

        if (_recentAppMemoryMb.Count >= 12)
        {
            double oldest = _recentAppMemoryMb.First();
            double newest = appMemoryMb;
            PossibleAppMemoryLeakDetected = newest >= 380.0 && (newest - oldest) >= 120.0;
        }
        else
        {
            PossibleAppMemoryLeakDetected = false;
        }

        var reasons = new List<string>();
        bool highTrigger = false;

        if (availableRamGb <= 0.9 || memoryUsagePercent >= 90.0)
        {
            highTrigger = true;
            reasons.Add($"Low available RAM ({availableRamGb:F1} GB free, {memoryUsagePercent:F0}% used)");
        }
        if (systemCpuPercent >= 88.0)
        {
            highTrigger = true;
            reasons.Add($"Sustained high CPU ({systemCpuPercent:F0}%)");
        }
        if (systemDiskPercent >= 92.0)
        {
            highTrigger = true;
            reasons.Add($"High disk utilization ({systemDiskPercent:F0}%)");
        }
        if (appMemoryMb >= 450.0)
        {
            highTrigger = true;
            reasons.Add($"Elevated app memory ({appMemoryMb:F0} MB)");
        }

        bool clearlyCalm = availableRamGb >= 1.5 &&
                           memoryUsagePercent <= 80.0 &&
                           systemCpuPercent <= 72.0 &&
                           systemDiskPercent <= 80.0 &&
                           appMemoryMb <= 340.0;

        if (highTrigger)
        {
            _highStreak++;
            _calmStreak = 0;

            if (_highStreak >= TriggerConsecutiveSamples)
            {
                IsPressureThrottleActive = true;
                CurrentLevel = ResourcePressureLevel.High;
                StatusSummary = $"High resource pressure ({string.Join("; ", reasons)}). Nonessential UI tasks throttled; VPN tunnel remains full priority.";
            }
            else
            {
                CurrentLevel = ResourcePressureLevel.Elevated;
                StatusSummary = $"Elevated load detected ({_highStreak}/{TriggerConsecutiveSamples} hysteresis samples — waiting to confirm sustained pressure).";
            }
        }
        else if (IsPressureThrottleActive)
        {
            _highStreak = 0;
            if (clearlyCalm)
            {
                _calmStreak++;
                if (_calmStreak >= ReleaseConsecutiveSamples)
                {
                    IsPressureThrottleActive = false;
                    _calmStreak = 0;
                    CurrentLevel = ResourcePressureLevel.Normal;
                    StatusSummary = "Resource pressure subsided — normal adaptive profile restored.";
                }
                else
                {
                    CurrentLevel = ResourcePressureLevel.Elevated;
                    StatusSummary = $"Recovering from resource pressure ({_calmStreak}/{ReleaseConsecutiveSamples} calm samples).";
                }
            }
            else
            {
                _calmStreak = 0;
                CurrentLevel = ResourcePressureLevel.High;
            }
        }
        else
        {
            _highStreak = 0;
            _calmStreak = 0;
            CurrentLevel = clearlyCalm ? ResourcePressureLevel.Normal : ResourcePressureLevel.Elevated;
            StatusSummary = CurrentLevel == ResourcePressureLevel.Normal
                ? "Normal — System and application resources are healthy."
                : $"Moderate load (RAM {memoryUsagePercent:F0}%, CPU {systemCpuPercent:F0}%) — monitoring normally.";
        }

        return CurrentLevel;
    }
}

