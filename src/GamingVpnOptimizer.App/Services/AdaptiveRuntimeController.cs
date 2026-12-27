using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using Serilog;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Modules 1, 6 &amp; 7: Live Adaptive Application Performance Controller for Gaming VPN Optimizer.
/// - Runs lightweight first-launch hardware assessment &amp; automatic profile classification (Lite / Balanced / Performance)
/// - Adjusts internal monitoring intervals, chart point caps, UI animations, lazy loading, and Smart Connect scan concurrency
/// - Throttles nonessential UI work when minimized or hidden in System Tray, or under sustained resource pressure (with hysteresis)
/// - NEVER throttles VPN tunnel connectivity, routing, Kill Switch, health checks, or auto-reconnect
/// </summary>
public sealed class AdaptiveRuntimeController : IDisposable
{
    private readonly IAdaptivePerformanceService _perfService;
    private readonly ISettingsStore _settingsStore;
    private readonly IVpnEngine _vpnEngine;
    private readonly IRobloxMonitorService _robloxMonitor;
    private readonly IWorkloadScheduler _scheduler;
    private readonly ResourcePressureHysteresisTracker _pressureTracker = new();
    private readonly DispatcherTimer _selfMonitorTimer;

    private TimeSpan _prevAppCpuTime;
    private DateTimeOffset _prevAppCpuSampleUtc;
    private long _prevSysIdle;
    private long _prevSysKernel;
    private long _prevSysUser;
    private long _prevNetBytes;
    private DateTimeOffset _prevNetSampleUtc;
    private double _lastNetworkThroughputKbps;
    private double _lastUiDispatcherLatencyMs;
    private double _peakAppMemoryMb;
    private int? _customScanConcurrency;
    private int? _customMonitorIntervalSec;
    private bool _isWindowHiddenOrMinimized;
    private bool _disposed;

    public double StartupTimeMs { get; private set; }
    public AdaptivePerformanceProfile ActiveProfile { get; private set; } = AdaptivePerformanceProfile.Balanced;
    public bool IsUserOverride { get; private set; }
    public HardwareProfileSnapshot? HardwareSnapshot { get; private set; }
    public HardwareClassificationResult? Classification { get; private set; }
    public AdaptiveRuntimeTuning EffectiveTuning { get; private set; }
    public AppSelfTelemetrySnapshot LatestTelemetry { get; private set; } = new();

    public event Action<AdaptiveRuntimeTuning>? TuningChanged;
    public event Action<AppSelfTelemetrySnapshot>? TelemetryUpdated;

    public AdaptiveRuntimeController(
        IAdaptivePerformanceService perfService,
        ISettingsStore settingsStore,
        IVpnEngine vpnEngine,
        IRobloxMonitorService robloxMonitor,
        IWorkloadScheduler scheduler)
    {
        _perfService = perfService;
        _settingsStore = settingsStore;
        _vpnEngine = vpnEngine;
        _robloxMonitor = robloxMonitor;
        _scheduler = scheduler;

        EffectiveTuning = AdaptivePerformanceEngine.ComputeEffectiveTuning(
            ActiveProfile, isWindowHiddenOrMinimized: false, isPressureThrottled: false);

        try
        {
            using var proc = Process.GetCurrentProcess();
            _prevAppCpuTime = proc.TotalProcessorTime;
            _prevAppCpuSampleUtc = DateTimeOffset.UtcNow;
            _peakAppMemoryMb = Math.Round(proc.WorkingSet64 / 1_048_576.0, 1);
        }
        catch { }

        _selfMonitorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(EffectiveTuning.ResourceMonitorIntervalSeconds)
        };
        _selfMonitorTimer.Tick += async (_, _) => await SampleSelfTelemetryAsync();
    }

    public void RecordStartupDurationMs(double elapsedMs)
    {
        StartupTimeMs = Math.Round(elapsedMs, 1);
    }

    /// <summary>
    /// Lightweight startup initialization: applies saved profile immediately and runs
    /// first-launch local hardware assessment off the UI thread (zero intensive benchmark, zero external upload).
    /// </summary>
    public async Task InitializeAsync(AppSettings loadedSettings, CancellationToken ct = default)
    {
        ActiveProfile = loadedSettings.PerformanceProfile;
        IsUserOverride = loadedSettings.AdaptiveProfileUserOverride;
        _customScanConcurrency = loadedSettings.CustomScanConcurrency;
        _customMonitorIntervalSec = loadedSettings.CustomResourceMonitorSeconds;

        RecomputeAndBroadcastTuning();
        _selfMonitorTimer.Start();

        // Run lightweight hardware assessment asynchronously so startup stays crisp on weak PCs
        try
        {
            var hw = await Task.Run(() => _perfService.DetectHardwareProfileAsync(ct), ct);
            var cls = AdaptivePerformanceEngine.ClassifyHardware(hw);
            HardwareSnapshot = hw;
            Classification = cls;

            bool needsSave = false;
            if (!loadedSettings.HasCompletedHardwareAssessment)
            {
                loadedSettings.HasCompletedHardwareAssessment = true;
                loadedSettings.DetectedRecommendedProfile = cls.RecommendedProfile;
                loadedSettings.HardwareAssessmentReason = cls.ClassificationReason;
                if (!loadedSettings.AdaptiveProfileUserOverride)
                {
                    loadedSettings.PerformanceProfile = cls.RecommendedProfile;
                    ActiveProfile = cls.RecommendedProfile;
                }
                needsSave = true;
            }
            else if (loadedSettings.DetectedRecommendedProfile != cls.RecommendedProfile ||
                     loadedSettings.HardwareAssessmentReason != cls.ClassificationReason)
            {
                loadedSettings.DetectedRecommendedProfile = cls.RecommendedProfile;
                loadedSettings.HardwareAssessmentReason = cls.ClassificationReason;
                if (!loadedSettings.AdaptiveProfileUserOverride)
                {
                    loadedSettings.PerformanceProfile = cls.RecommendedProfile;
                    ActiveProfile = cls.RecommendedProfile;
                }
                needsSave = true;
            }

            if (needsSave)
                await _settingsStore.SaveAsync(loadedSettings, ct);

            RecomputeAndBroadcastTuning();
            await SampleSelfTelemetryAsync();

            Log.Information(
                "Hardware assessment complete: Profile={Profile} (Recommended={Rec}, Override={Override}), CPU={Cpu} ({Threads}T), RAM={Ram}GB, Disk={Disk}",
                ActiveProfile, cls.RecommendedProfile, IsUserOverride, hw.CpuModel, hw.LogicalProcessorCount, hw.TotalRamGb, hw.SystemDiskType);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Lightweight hardware assessment failed; continuing with saved profile {Profile}.", ActiveProfile);
        }
    }

    public async Task SetProfileOverrideAsync(AdaptivePerformanceProfile profile, bool isUserOverride = true, CancellationToken ct = default)
    {
        ActiveProfile = profile;
        IsUserOverride = isUserOverride;

        var s = await _settingsStore.LoadAsync(ct);
        s.PerformanceProfile = profile;
        s.AdaptiveProfileUserOverride = isUserOverride;
        await _settingsStore.SaveAsync(s, ct);

        RecomputeAndBroadcastTuning();
        await SampleSelfTelemetryAsync();
    }

    public async Task ResetToAutoClassificationAsync(CancellationToken ct = default)
    {
        var hw = HardwareSnapshot ?? await _perfService.DetectHardwareProfileAsync(ct);
        var cls = AdaptivePerformanceEngine.ClassifyHardware(hw);
        HardwareSnapshot = hw;
        Classification = cls;

        await SetProfileOverrideAsync(cls.RecommendedProfile, isUserOverride: false, ct);
    }

    public async Task UpdateCustomOverridesAsync(int? scanConcurrency, int? monitorIntervalSec, CancellationToken ct = default)
    {
        _customScanConcurrency = scanConcurrency;
        _customMonitorIntervalSec = monitorIntervalSec;

        var s = await _settingsStore.LoadAsync(ct);
        s.CustomScanConcurrency = scanConcurrency;
        s.CustomResourceMonitorSeconds = monitorIntervalSec;
        await _settingsStore.SaveAsync(s, ct);

        RecomputeAndBroadcastTuning();
    }

    /// <summary>
    /// Module 6D: Notified by MainWindow whenever hidden to tray, minimized, or restored.
    /// Suspends decorative animations and slows nonessential UI timers without ever throttling VPN.
    /// </summary>
    public void SetWindowHiddenOrMinimized(bool isHiddenOrMinimized)
    {
        if (_isWindowHiddenOrMinimized == isHiddenOrMinimized)
            return;

        _isWindowHiddenOrMinimized = isHiddenOrMinimized;
        RecomputeAndBroadcastTuning();
    }

    public async Task<AppSelfTelemetrySnapshot> SampleSelfTelemetryAsync()
    {
        if (_disposed) return LatestTelemetry;

        var snapshot = await Task.Run(() =>
        {
            double appMemMb = 0;
            double appCpuPct = 0;
            try
            {
                using var proc = Process.GetCurrentProcess();
                proc.Refresh();
                appMemMb = Math.Round(proc.WorkingSet64 / 1_048_576.0, 1);
                if (appMemMb > _peakAppMemoryMb) _peakAppMemoryMb = appMemMb;

                var now = DateTimeOffset.UtcNow;
                var curCpu = proc.TotalProcessorTime;
                double wallMs = (now - _prevAppCpuSampleUtc).TotalMilliseconds;
                if (wallMs >= 200)
                {
                    double cpuDeltaMs = (curCpu - _prevAppCpuTime).TotalMilliseconds;
                    appCpuPct = Math.Clamp((cpuDeltaMs / (wallMs * Math.Max(1, Environment.ProcessorCount))) * 100.0, 0, 100);
                    _prevAppCpuTime = curCpu;
                    _prevAppCpuSampleUtc = now;
                }
            }
            catch { }

            var (availRamGb, memUsagePct) = ReadQuickSystemMemory();
            double sysCpuPct = ReadQuickSystemCpuPercent();
            double sysDiskUsedPct = ReadQuickSystemDiskUsedPercent();
            double netKbps = ReadQuickNetworkThroughputKbps();
            _lastNetworkThroughputKbps = netKbps;

            bool prevThrottle = _pressureTracker.IsPressureThrottleActive;
            var level = _pressureTracker.EvaluateSample(
                availRamGb,
                memUsagePct,
                sysCpuPct,
                sysDiskUsedPct,
                appMemMb);

            bool throttleChanged = prevThrottle != _pressureTracker.IsPressureThrottleActive;
            if (throttleChanged)
            {
                Log.Information("Resource pressure state changed: Throttle={Active}, Summary={Summary}",
                    _pressureTracker.IsPressureThrottleActive, _pressureTracker.StatusSummary);
            }

            // Compute Graceful Degradation Level (Section 2 & 7) and sync bounded Task Scheduler limits
            bool robloxRunning = _robloxMonitor.CurrentStatus.IsRobloxRunning;
            GracefulDegradationLevel degradation = _pressureTracker.IsPressureThrottleActive
                ? GracefulDegradationLevel.StrictPreservation
                : (robloxRunning || level == ResourcePressureLevel.Elevated || _isWindowHiddenOrMinimized
                    ? GracefulDegradationLevel.ReducedBackground
                    : GracefulDegradationLevel.None);

            var tuning = AdaptivePerformanceEngine.ComputeEffectiveTuning(
                ActiveProfile,
                _isWindowHiddenOrMinimized,
                _pressureTracker.IsPressureThrottleActive,
                _customScanConcurrency,
                _customMonitorIntervalSec);

            int effectiveSchedulerConcurrency = degradation switch
            {
                GracefulDegradationLevel.StrictPreservation => 1,
                GracefulDegradationLevel.ReducedBackground => Math.Min(2, tuning.MaxServerScanConcurrency),
                _ => Math.Min(6, tuning.MaxServerScanConcurrency)
            };

            _scheduler.ConfigureLimits(
                effectiveSchedulerConcurrency,
                degradation,
                isGamingLoadGuardActive: robloxRunning,
                uiDispatcherLatencyMs: _lastUiDispatcherLatencyMs,
                networkThroughputKbps: netKbps);

            // Count active background loops + live scheduler workers honestly
            var schedSnap = _scheduler.GetSnapshot();
            int bgTasks = 2 + schedSnap.RunningNonCriticalCount + schedSnap.RunningCriticalCount;
            if (_vpnEngine.CurrentStatus.State == ConnectionState.Connected) bgTasks++;
            if (robloxRunning) bgTasks++;
            if (!_isWindowHiddenOrMinimized && tuning.PassiveNetworkMonitoringEnabled) bgTasks++;

            return (new AppSelfTelemetrySnapshot
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                ActiveProfile = ActiveProfile,
                AppMemoryMb = appMemMb,
                AppCpuPercent = Math.Round(appCpuPct, 1),
                ActiveBackgroundTaskCount = bgTasks,
                IsWindowHiddenOrMinimized = _isWindowHiddenOrMinimized,
                IsVpnTunnelProtected = true,
                IsRobloxMonitoringProtected = _robloxMonitor.CurrentStatus.IsRobloxRunning,
                PressureLevel = level,
                PressureThrottleActive = _pressureTracker.IsPressureThrottleActive,
                PressureStatusSummary = _pressureTracker.StatusSummary,
                PossibleMemoryLeakDetected = _pressureTracker.PossibleAppMemoryLeakDetected,
                EffectiveTuning = tuning
            }, throttleChanged);
        });

        LatestTelemetry = snapshot.Item1;
        // Measure real UI Dispatcher round-trip responsiveness (non-blocking)
        _ = MeasureUiDispatcherResponsivenessAsync();
        if (snapshot.throttleChanged)
        {
            RecomputeAndBroadcastTuning();
        }

        TelemetryUpdated?.Invoke(LatestTelemetry);
        return LatestTelemetry;
    }

    public async Task<double> MeasureUiDispatcherResponsivenessAsync()
    {
        var app = Application.Current;
        if (app is null) return 0;
        var sw = Stopwatch.StartNew();
        try
        {
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            sw.Stop();
            _lastUiDispatcherLatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            return _lastUiDispatcherLatencyMs;
        }
        catch
        {
            return 0;
        }
    }

    private double ReadQuickNetworkThroughputKbps()
    {
        try
        {
            long totalBytes = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                var stats = ni.GetIPv4Statistics();
                totalBytes += stats.BytesReceived + stats.BytesSent;
            }

            var now = DateTimeOffset.UtcNow;
            if (_prevNetBytes == 0)
            {
                _prevNetBytes = totalBytes;
                _prevNetSampleUtc = now;
                return 0;
            }

            double dtSec = Math.Max(0.25, (now - _prevNetSampleUtc).TotalSeconds);
            long delta = Math.Max(0, totalBytes - _prevNetBytes);
            _prevNetBytes = totalBytes;
            _prevNetSampleUtc = now;
            return Math.Round((delta / 1024.0) / dtSec, 1);
        }
        catch { return 0; }
    }

    /// <summary>
    /// Module 10: Repeatable local self-overhead measurement on this host PC (real measured values only).
    /// </summary>
    public async Task<LocalAppBenchmarkReport> MeasureLocalAppOverheadAsync(CancellationToken ct = default)
    {
        var hw = HardwareSnapshot ?? await _perfService.DetectHardwareProfileAsync(ct);
        var samples = new List<AppSelfTelemetrySnapshot>();
        for (int i = 0; i < 3; i++)
        {
            ct.ThrowIfCancellationRequested();
            samples.Add(await SampleSelfTelemetryAsync());
            if (i < 2) await Task.Delay(350, ct);
        }

        return new LocalAppBenchmarkReport
        {
            MeasuredAtUtc = DateTimeOffset.UtcNow,
            HardwareSummary = $"{hw.CpuModel} ({hw.LogicalProcessorCount}T) · {hw.TotalRamGb:F1} GB RAM · {hw.SystemDiskType}",
            OsVersionSummary = hw.WindowsVersionSummary,
            ActiveProfile = ActiveProfile,
            StartupTimeMs = StartupTimeMs,
            IdleAppMemoryMb = Math.Round(samples.Average(s => s.AppMemoryMb), 1),
            PeakAppMemoryMb = Math.Round(Math.Max(_peakAppMemoryMb, samples.Max(s => s.AppMemoryMb)), 1),
            MeasuredAppCpuPercent = Math.Round(samples.Average(s => s.AppCpuPercent), 2),
            EffectiveScanConcurrency = EffectiveTuning.MaxServerScanConcurrency,
            EffectiveChartCap = EffectiveTuning.MaxChartPoints,
            EffectiveMonitorIntervalSec = EffectiveTuning.ResourceMonitorIntervalSeconds
        };
    }

    private void RecomputeAndBroadcastTuning()
    {
        var next = AdaptivePerformanceEngine.ComputeEffectiveTuning(
            ActiveProfile,
            _isWindowHiddenOrMinimized,
            _pressureTracker.IsPressureThrottleActive,
            _customScanConcurrency,
            _customMonitorIntervalSec);

        EffectiveTuning = next;

        void UpdateTimer()
        {
            if (_disposed) return;
            _selfMonitorTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, next.ResourceMonitorIntervalSeconds));
            TuningChanged?.Invoke(next);
        }

        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess())
            UpdateTimer();
        else
            app.Dispatcher.BeginInvoke(UpdateTimer);
    }

    private static (double AvailGb, double UsedPercent) ReadQuickSystemMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
            return (4.0, 50.0);

        double totalGb = mem.ullTotalPhys / 1_073_741_824.0;
        double availGb = mem.ullAvailPhys / 1_073_741_824.0;
        double usedPct = ((totalGb - availGb) / totalGb) * 100.0;
        return (availGb, usedPct);
    }

    private double ReadQuickSystemCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        long i = ((long)idle.dwHighDateTime << 32) | (uint)idle.dwLowDateTime;
        long k = ((long)kernel.dwHighDateTime << 32) | (uint)kernel.dwLowDateTime;
        long u = ((long)user.dwHighDateTime << 32) | (uint)user.dwLowDateTime;

        if (_prevSysKernel == 0 && _prevSysUser == 0)
        {
            _prevSysIdle = i; _prevSysKernel = k; _prevSysUser = u;
            return 0;
        }

        long di = i - _prevSysIdle;
        long dk = k - _prevSysKernel;
        long du = u - _prevSysUser;
        _prevSysIdle = i; _prevSysKernel = k; _prevSysUser = u;

        long total = dk + du;
        return total <= 0 ? 0 : Math.Clamp((total - di) * 100.0 / total, 0, 100);
    }

    private static double ReadQuickSystemDiskUsedPercent()
    {
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var di = new DriveInfo(sysRoot);
            if (di.IsReady && di.TotalSize > 0)
                return ((di.TotalSize - di.AvailableFreeSpace) / (double)di.TotalSize) * 100.0;
        }
        catch { }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _selfMonitorTimer.Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}

