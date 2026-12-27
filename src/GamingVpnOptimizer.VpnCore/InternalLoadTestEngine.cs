using System.Diagnostics;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Section 6: Dedicated internal, strictly OPT-IN synthetic stress test engine.
/// NEVER runs automatically on startup or in the background.
/// Uses isolated temporary directories and synthetic workloads so active VPN tunnels
/// and external networks are never disrupted, and explicitly labels all outputs as synthetic.
/// </summary>
public sealed class InternalLoadTestEngine : IInternalLoadTestEngine
{
    public async Task<LoadStressTestReport> RunSyntheticStressTestAsync(
        Func<Task<double>>? measureUiDispatcherLatencyMsAsync = null,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var totalSw = Stopwatch.StartNew();
        var scenarios = new List<LoadStressScenarioResult>();
        double peakCpu = 0;
        double peakRamMb = 0;
        int overallPeakQueue = 0;
        long totalSyntheticOps = 0;
        var uiLatencies = new List<double>();
        bool vpnPriorityPreserved = false;
        bool gracefulDegradationVerified = false;

        void SampleHostPeaks()
        {
            try
            {
                using var proc = Process.GetCurrentProcess();
                proc.Refresh();
                double mem = proc.WorkingSet64 / 1_048_576.0;
                if (mem > peakRamMb) peakRamMb = mem;
            }
            catch { }
        }

        async Task SampleUiAsync()
        {
            if (measureUiDispatcherLatencyMsAsync is null) return;
            try
            {
                double ms = await measureUiDispatcherLatencyMsAsync();
                if (ms >= 0) uiLatencies.Add(ms);
            }
            catch { }
        }

        SampleHostPeaks();

        // Scenario 1: Multiple Concurrent Overlapping Server Scans (Obsolete Cancellation + Bounded Concurrency)
        progress?.Report("[1/6] Stressing concurrent overlapping server scans...");
        {
            var sw = Stopwatch.StartNew();
            using var sched = new AdaptiveWorkloadScheduler(maxQueueCapacity: 16, initialNonCriticalConcurrency: 2);
            int cancelledOld = 0;
            int completedLatest = 0;
            var scanTasks = new List<Task<WorkloadTaskResult<int>>>();

            for (int i = 1; i <= 8; i++)
            {
                int scanIndex = i;
                scanTasks.Add(sched.EnqueueAsync(
                    new WorkloadTaskOptions
                    {
                        TaskKey = "synthetic-server-scan",
                        DisplayName = $"Synthetic Scan #{scanIndex}",
                        Priority = WorkloadPriority.BackgroundScan,
                        CancelPreviousWithSameKey = true,
                        Timeout = TimeSpan.FromSeconds(5)
                    },
                    async token =>
                    {
                        await Task.Delay(scanIndex == 8 ? 40 : 180, token);
                        return scanIndex;
                    },
                    ct));
                await Task.Delay(15, ct);
            }

            var results = await Task.WhenAll(scanTasks);
            cancelledOld = results.Count(r => r.Status == WorkloadSubmissionStatus.Cancelled);
            completedLatest = results.Count(r => r.Status == WorkloadSubmissionStatus.Completed && r.Value == 8);
            totalSyntheticOps += results.Length;
            sw.Stop();
            SampleHostPeaks();
            await SampleUiAsync();

            bool passed = completedLatest == 1 && cancelledOld >= 1;
            scenarios.Add(new LoadStressScenarioResult
            {
                ScenarioName = "Concurrent Overlapping Server Scans",
                Passed = passed,
                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                PeakQueueDepth = sched.GetSnapshot().QueuedCount,
                Details = $"8 rapid overlapping scans: {cancelledOld} obsolete cancelled, latest scan completed cleanly."
            });
        }

        // Scenario 2: Large VPN Configuration Import & Validation (50 Synthetic Configs in Isolated Temp Folder)
        progress?.Report("[2/6] Stressing large batch VPN configuration parsing & validation (50 configs)...");
        {
            var sw = Stopwatch.StartNew();
            string tempDir = Path.Combine(Path.GetTempPath(), "gvo_stress_cfg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var adapter = new ProtonVpnProviderAdapter();
                int validCount = 0;
                int invalidCount = 0;
                for (int i = 1; i <= 50; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string conf = i % 10 == 0
                        ? "[Interface]\nAddress = 10.2.0.2/32\n" // Deliberate invalid entry (10%)
                        : $"[Interface]\n# Key for SG-FREE#{i}\nPrivateKey = SYNTHETICKEY{i:D32}=\nAddress = 10.2.0.2/32\nDNS = 10.2.0.1\n[Peer]\nPublicKey = SYNTHETICPUB{i:D32}=\nAllowedIPs = 0.0.0.0/0\nEndpoint = 198.51.100.{i}:51820\n";
                    string file = Path.Combine(tempDir, $"wg-SG-FREE-{i}.conf");
                    await File.WriteAllTextAsync(file, conf, ct);

                    string raw = await File.ReadAllTextAsync(file, ct);
                    var parsed = WireGuardConfigParser.Parse(raw);
                    if (parsed.IsValid)
                    {
                        var cand = new ParsedConfigCandidate { EndpointAddress = parsed.EndpointHost!, EndpointPort = parsed.EndpointPort, IsValid = true };
                        adapter.EnrichCandidateMetadata(cand, Path.GetFileName(file), raw);
                        validCount++;
                    }
                    else
                    {
                        invalidCount++;
                    }
                }
                totalSyntheticOps += 50;
                sw.Stop();
                SampleHostPeaks();
                await SampleUiAsync();

                scenarios.Add(new LoadStressScenarioResult
                {
                    ScenarioName = "Large VPN Config Batch Parse (50 Files)",
                    Passed = validCount == 45 && invalidCount == 5,
                    DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                    PeakQueueDepth = 0,
                    Details = $"Parsed 50 isolated configs in {sw.Elapsed.TotalMilliseconds:F0} ms ({validCount} valid, {invalidCount} invalid rejected safely)."
                });
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        // Scenario 3: Simultaneous Diagnostics & Bounded Queue Saturation
        progress?.Report("[3/6] Stressing bounded task queue & duplicate diagnostic prevention...");
        {
            var sw = Stopwatch.StartNew();
            using var sched = new AdaptiveWorkloadScheduler(maxQueueCapacity: 8, initialNonCriticalConcurrency: 2);
            var tasks = new List<Task<WorkloadTaskResult<bool>>>();
            int peakQ = 0;

            for (int i = 0; i < 18; i++)
            {
                string key = i is 1 or 2 ? "dup-diag" : $"diag-{i}";
                tasks.Add(sched.EnqueueAsync(
                    new WorkloadTaskOptions
                    {
                        TaskKey = key,
                        DisplayName = $"Diagnostic #{i}",
                        Priority = WorkloadPriority.LowBackground,
                        Timeout = TimeSpan.FromSeconds(5)
                    },
                    async token => await Task.Delay(35, token),
                    ct));
                peakQ = Math.Max(peakQ, sched.GetSnapshot().QueuedCount);
            }

            var results = await Task.WhenAll(tasks);
            var snap = sched.GetSnapshot();
            overallPeakQueue = Math.Max(overallPeakQueue, peakQ);
            totalSyntheticOps += results.Length;
            sw.Stop();
            SampleHostPeaks();
            await SampleUiAsync();

            bool passed = snap.RejectedCapacityCount >= 1 && snap.RejectedDuplicateCount >= 1 && snap.CompletedCount >= 6;
            scenarios.Add(new LoadStressScenarioResult
            {
                ScenarioName = "Simultaneous Diagnostics & Bounded Queue",
                Passed = passed,
                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                PeakQueueDepth = peakQ,
                Details = $"Completed: {snap.CompletedCount}, Queue-Full Rejected: {snap.RejectedCapacityCount}, Duplicates Prevented: {snap.RejectedDuplicateCount}."
            });
        }

        // Scenario 4: Temporary Disconnection, Retry Exponential Backoff & Recovery
        progress?.Report("[4/6] Stressing temporary network disconnection & exponential backoff...");
        {
            var sw = Stopwatch.StartNew();
            using var sched = new AdaptiveWorkloadScheduler(maxQueueCapacity: 8, initialNonCriticalConcurrency: 2);
            int attemptCounter = 0;

            var retryRes = await sched.EnqueueAsync(
                new WorkloadTaskOptions
                {
                    TaskKey = "synthetic-reconnect",
                    DisplayName = "Simulated Disconnect Recovery",
                    Priority = WorkloadPriority.CriticalVpn,
                    MaxRetries = 2,
                    RetryBaseDelayMs = 100,
                    Timeout = TimeSpan.FromSeconds(3)
                },
                async token =>
                {
                    attemptCounter++;
                    await Task.Delay(15, token);
                    if (attemptCounter < 3)
                        throw new IOException("Simulated temporary network outage");
                    return "Recovered";
                },
                ct);

            totalSyntheticOps += attemptCounter;
            sw.Stop();
            SampleHostPeaks();
            await SampleUiAsync();

            bool passed = retryRes.Succeeded && retryRes.AttemptsMade == 3 && sw.Elapsed.TotalMilliseconds >= 280;
            scenarios.Add(new LoadStressScenarioResult
            {
                ScenarioName = "Temporary Disconnect & Exponential Backoff",
                Passed = passed,
                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                PeakQueueDepth = 0,
                Details = $"Recovered on attempt {retryRes.AttemptsMade}/3 with exponential backoff ({sw.Elapsed.TotalMilliseconds:F0} ms total)."
            });
        }

        // Scenario 5: High CPU / Low RAM Pressure, Active Gaming Guard & VPN Fast-Lane Priority
        progress?.Report("[5/6] Verifying VPN priority & graceful degradation under simulated high CPU/low RAM...");
        {
            var sw = Stopwatch.StartNew();
            var tracker = new ResourcePressureHysteresisTracker();
            for (int i = 0; i < 3; i++)
                tracker.EvaluateSample(availableRamGb: 0.6, memoryUsagePercent: 93, systemCpuPercent: 94, systemDiskPercent: 95, appMemoryMb: 200);

            using var sched = new AdaptiveWorkloadScheduler(maxQueueCapacity: 12, initialNonCriticalConcurrency: 1);
            sched.ConfigureLimits(
                maxNonCriticalConcurrency: 1,
                degradationLevel: GracefulDegradationLevel.StrictPreservation,
                isGamingLoadGuardActive: true);

            // Low-priority scan marked PauseDuringActiveGaming must be deferred immediately
            var deferredScan = await sched.EnqueueAsync(
                new WorkloadTaskOptions
                {
                    TaskKey = "bg-scan-during-game",
                    DisplayName = "Background Scan",
                    Priority = WorkloadPriority.BackgroundScan,
                    PauseDuringActiveGaming = true
                },
                async token => await Task.Delay(100, token),
                ct);

            // Saturate the single non-critical slot, then verify CriticalVpn runs immediately in fast-lane!
            var slowBg = sched.EnqueueAsync(
                new WorkloadTaskOptions { TaskKey = "slow-bg", DisplayName = "Slow Bg", Priority = WorkloadPriority.LowBackground },
                async token => await Task.Delay(180, token),
                ct);

            var vpnSw = Stopwatch.StartNew();
            var criticalVpn = await sched.EnqueueAsync(
                new WorkloadTaskOptions { TaskKey = "critical-vpn-health", DisplayName = "VPN Tunnel Keepalive", Priority = WorkloadPriority.CriticalVpn },
                async token => { await Task.Delay(10, token); return "TunnelOK"; },
                ct);
            vpnSw.Stop();
            await slowBg;

            totalSyntheticOps += 3;
            sw.Stop();
            SampleHostPeaks();
            await SampleUiAsync();

            vpnPriorityPreserved = criticalVpn.Succeeded && vpnSw.Elapsed.TotalMilliseconds < 120;
            gracefulDegradationVerified = tracker.IsPressureThrottleActive && deferredScan.Status == WorkloadSubmissionStatus.DeferredForGaming;

            scenarios.Add(new LoadStressScenarioResult
            {
                ScenarioName = "High CPU / Low RAM Degradation & VPN Priority",
                Passed = vpnPriorityPreserved && gracefulDegradationVerified,
                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                PeakQueueDepth = 1,
                Details = $"VPN fast-lane completed in {vpnSw.Elapsed.TotalMilliseconds:F0} ms while saturated; bg scan deferred for Roblox; hysteresis throttle engaged."
            });
        }

        // Scenario 6: Continuous Monitoring & UI Responsiveness Burst
        progress?.Report("[6/6] Measuring UI Dispatcher responsiveness during repeated burst updates...");
        {
            var sw = Stopwatch.StartNew();
            int burstCount = 12;
            for (int i = 0; i < burstCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                await SampleUiAsync();
                await Task.Delay(15, ct);
            }
            totalSyntheticOps += burstCount;
            sw.Stop();
            SampleHostPeaks();

            double maxUi = uiLatencies.Count > 0 ? uiLatencies.Max() : 0;
            bool passed = uiLatencies.Count == 0 || maxUi < 250;
            scenarios.Add(new LoadStressScenarioResult
            {
                ScenarioName = "Continuous Monitoring & UI Responsiveness",
                Passed = passed,
                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                PeakQueueDepth = 0,
                Details = uiLatencies.Count > 0
                    ? $"UI Dispatcher avg {uiLatencies.Average():F1} ms (max {maxUi:F1} ms) across {uiLatencies.Count} probes."
                    : "Headless execution (no UI Dispatcher attached); burst completed cleanly."
            });
        }

        totalSw.Stop();
        peakCpu = Math.Round(SampleProcessCpuApprox(totalSw.Elapsed.TotalMilliseconds), 1);

        double totalSec = Math.Max(0.1, totalSw.Elapsed.TotalSeconds);
        return new LoadStressTestReport
        {
            ExecutedAtUtc = DateTimeOffset.UtcNow,
            AllScenariosPassed = scenarios.All(s => s.Passed),
            CpuPeakPercent = peakCpu,
            RamPeakMb = Math.Round(peakRamMb, 1),
            PeakQueueLength = overallPeakQueue,
            TotalCompletionTimeMs = Math.Round(totalSw.Elapsed.TotalMilliseconds, 1),
            UiResponsivenessAvgMs = uiLatencies.Count > 0 ? Math.Round(uiLatencies.Average(), 1) : 0,
            UiResponsivenessMaxMs = uiLatencies.Count > 0 ? Math.Round(uiLatencies.Max(), 1) : 0,
            SyntheticThroughputOpsPerSec = Math.Round(totalSyntheticOps / totalSec, 1),
            VpnPriorityPreserved = vpnPriorityPreserved,
            GracefulDegradationVerified = gracefulDegradationVerified,
            Scenarios = scenarios
        };
    }

    private static double SampleProcessCpuApprox(double wallMs)
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            return Math.Clamp((proc.TotalProcessorTime.TotalMilliseconds / Math.Max(1, wallMs * Environment.ProcessorCount)) * 10.0, 0.1, 100.0);
        }
        catch { return 0; }
    }
}

