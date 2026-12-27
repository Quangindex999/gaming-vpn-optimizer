using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;
using GamingVpnOptimizer.VpnCore;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class AdaptiveLoadManagementTests
{
    [Fact]
    public async Task WorkloadScheduler_EnforcesBoundedQueue_AndNeverBlocksCriticalVpnFastLane()
    {
        using var scheduler = new AdaptiveWorkloadScheduler(maxQueueCapacity: 4, initialNonCriticalConcurrency: 1);
        var blocker = new TaskCompletionSource();

        // Fill the single non-critical worker + all 4 bounded queue slots
        var runningTask = scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "worker-1", Priority = WorkloadPriority.LowBackground },
            async ct => await blocker.Task.WaitAsync(ct));

        var queuedTasks = new List<Task<WorkloadTaskResult<bool>>>();
        for (int i = 0; i < 4; i++)
        {
            queuedTasks.Add(scheduler.EnqueueAsync(
                new WorkloadTaskOptions { TaskKey = $"q-{i}", Priority = WorkloadPriority.LowBackground },
                async ct => await Task.Delay(10, ct)));
        }

        // 5th queued low-priority task MUST be rejected because bounded queue is full
        var overflow = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "overflow", Priority = WorkloadPriority.LowBackground },
            async ct => await Task.Delay(10, ct));
        Assert.Equal(WorkloadSubmissionStatus.RejectedQueueFull, overflow.Status);

        // CriticalVpn task MUST bypass saturated non-critical queue and complete immediately!
        var critical = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "vpn-tunnel", Priority = WorkloadPriority.CriticalVpn },
            async ct => { await Task.Delay(5, ct); return "TunnelProtected"; });
        Assert.True(critical.Succeeded);
        Assert.Equal("TunnelProtected", critical.Value);

        blocker.SetResult();
        await runningTask;
        await Task.WhenAll(queuedTasks);
    }

    [Fact]
    public async Task WorkloadScheduler_PreventsDuplicates_AndCancelsObsoleteScansWhenConfigured()
    {
        using var scheduler = new AdaptiveWorkloadScheduler(maxQueueCapacity: 10, initialNonCriticalConcurrency: 2);
        var gate = new TaskCompletionSource();

        // 1. Standard duplicate rejection (e.g., overlapping Speed Tests)
        var speed1 = scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "speed-test", Priority = WorkloadPriority.BackgroundScan },
            async ct => await gate.Task.WaitAsync(ct));

        var speed2 = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "speed-test", Priority = WorkloadPriority.BackgroundScan },
            async ct => await Task.Delay(10, ct));
        Assert.Equal(WorkloadSubmissionStatus.RejectedDuplicate, speed2.Status);
        gate.SetResult();
        await speed1;

        // 2. Cancel-previous obsolete task (e.g., overlapping Server Scans)
        var oldScan = scheduler.EnqueueAsync(
            new WorkloadTaskOptions
            {
                TaskKey = "server-scan",
                Priority = WorkloadPriority.BackgroundScan,
                CancelPreviousWithSameKey = true
            },
            async ct => { await Task.Delay(5000, ct); return 1; });

        await Task.Delay(25);
        var newScan = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions
            {
                TaskKey = "server-scan",
                Priority = WorkloadPriority.BackgroundScan,
                CancelPreviousWithSameKey = true
            },
            async ct => { await Task.Delay(15, ct); return 2; });

        var oldRes = await oldScan;
        Assert.Equal(WorkloadSubmissionStatus.Cancelled, oldRes.Status);
        Assert.True(newScan.Succeeded);
        Assert.Equal(2, newScan.Value);
    }

    [Fact]
    public async Task WorkloadScheduler_HandlesTimeout_ExponentialBackoffRetries_AndActiveGamingGuard()
    {
        using var scheduler = new AdaptiveWorkloadScheduler(maxQueueCapacity: 10, initialNonCriticalConcurrency: 2);

        // 1. Timeout handling
        var timedOut = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions
            {
                TaskKey = "slow-op",
                Priority = WorkloadPriority.InteractiveDiagnostics,
                Timeout = TimeSpan.FromMilliseconds(80)
            },
            async ct => await Task.Delay(3000, ct));
        Assert.Equal(WorkloadSubmissionStatus.TimedOut, timedOut.Status);

        // 2. Retry policy with exponential backoff
        int tries = 0;
        var retried = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions
            {
                TaskKey = "flaky-op",
                Priority = WorkloadPriority.CriticalVpn,
                MaxRetries = 2,
                RetryBaseDelayMs = 100
            },
            async ct =>
            {
                tries++;
                await Task.Delay(5, ct);
                if (tries < 3) throw new InvalidOperationException("Transient");
                return "OK";
            });
        Assert.True(retried.Succeeded);
        Assert.Equal(3, retried.AttemptsMade);
        Assert.Equal(200, AdaptiveWorkloadScheduler.ComputeExponentialBackoffMs(100, 2));
        Assert.Equal(400, AdaptiveWorkloadScheduler.ComputeExponentialBackoffMs(100, 3));

        // 3. Active Roblox Gaming Guard defers background scans but preserves ActiveGaming & CriticalVpn
        scheduler.ConfigureLimits(
            maxNonCriticalConcurrency: 1,
            degradationLevel: GracefulDegradationLevel.ReducedBackground,
            isGamingLoadGuardActive: true);

        var deferred = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions
            {
                TaskKey = "bg-scan",
                Priority = WorkloadPriority.BackgroundScan,
                PauseDuringActiveGaming = true
            },
            async ct => await Task.Delay(10, ct));
        Assert.Equal(WorkloadSubmissionStatus.DeferredForGaming, deferred.Status);

        var activeRoblox = await scheduler.EnqueueAsync(
            new WorkloadTaskOptions
            {
                TaskKey = "roblox-monitor",
                Priority = WorkloadPriority.ActiveGaming,
                PauseDuringActiveGaming = true // Ignored for ActiveGaming lane!
            },
            async ct => { await Task.Delay(5, ct); return "RobloxMonitored"; });
        Assert.True(activeRoblox.Succeeded);
    }

    [Fact]
    public async Task WorkloadScheduler_ShutsDownGracefullyAndCancelsQueuedTasks()
    {
        using var scheduler = new AdaptiveWorkloadScheduler(maxQueueCapacity: 8, initialNonCriticalConcurrency: 1);
        var gate = new TaskCompletionSource();

        var running = scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "run-1", Priority = WorkloadPriority.LowBackground },
            async ct => await gate.Task.WaitAsync(ct));

        var queued = scheduler.EnqueueAsync(
            new WorkloadTaskOptions { TaskKey = "queued-1", Priority = WorkloadPriority.LowBackground },
            async ct => await Task.Delay(500, ct));

        await scheduler.ShutdownGracefullyAsync(TimeSpan.FromSeconds(1));

        var queuedRes = await queued;
        var runningRes = await running;
        Assert.Equal(WorkloadSubmissionStatus.Cancelled, queuedRes.Status);
        Assert.Equal(WorkloadSubmissionStatus.Cancelled, runningRes.Status);
    }

    [Fact]
    public async Task InternalLoadTestEngine_ExecutesAllSyntheticStressScenariosCleanlyAndLabelsSynthetic()
    {
        var engine = new InternalLoadTestEngine();
        var report = await engine.RunSyntheticStressTestAsync(
            measureUiDispatcherLatencyMsAsync: () => Task.FromResult(3.5));

        Assert.True(report.IsSyntheticStressTest);
        Assert.Contains("SYNTHETIC", report.ClassificationBanner, StringComparison.OrdinalIgnoreCase);
        Assert.True(report.AllScenariosPassed);
        Assert.Equal(6, report.Scenarios.Count);
        Assert.True(report.VpnPriorityPreserved);
        Assert.True(report.GracefulDegradationVerified);
        Assert.True(report.RamPeakMb > 0);
        Assert.True(report.TotalCompletionTimeMs > 0);
    }
}

