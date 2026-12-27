using System.Diagnostics;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Core.Services;

/// <summary>
/// Section 1, 3 &amp; 7: Centralized, bounded, priority-aware background workload scheduler.
/// - Hard-bounded queue prevents unlimited background task accumulation
/// - Dedicated fast-lane for CriticalVpn &amp; ActiveGaming so VPN/Kill Switch/Roblox are NEVER starved
/// - Duplicate task prevention (reject or cancel-previous-obsolete by TaskKey)
/// - Per-task timeout, cancellation, retry policies with exponential backoff
/// - Dynamic concurrency throttling &amp; active gaming guard for graceful degradation
/// - Graceful shutdown with clean cancellation
/// </summary>
public sealed class AdaptiveWorkloadScheduler : IWorkloadScheduler
{
    private readonly object _lock = new();
    private readonly PriorityQueue<ScheduledItem, long> _queue = new();
    private readonly Dictionary<string, ScheduledItem> _activeByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Task> _inflightRunners = new();
    private readonly CancellationTokenSource _shutdownCts = new();

    private int _maxQueueCapacity;
    private int _maxNonCriticalConcurrency;
    private int _runningNonCritical;
    private int _runningCritical;
    private long _sequence;

    private long _completedCount;
    private long _rejectedDuplicateCount;
    private long _rejectedCapacityCount;
    private long _deferredForGamingCount;
    private long _retriedCount;
    private long _timedOutCount;
    private long _cancelledCount;

    private GracefulDegradationLevel _degradationLevel = GracefulDegradationLevel.None;
    private bool _isGamingLoadGuardActive;
    private double _uiDispatcherLatencyMs;
    private double _networkThroughputKbps;
    private bool _isShuttingDown;
    private bool _disposed;

    public event Action<WorkloadSchedulerSnapshot>? SnapshotUpdated;

    public AdaptiveWorkloadScheduler(int maxQueueCapacity = 32, int initialNonCriticalConcurrency = 4)
    {
        _maxQueueCapacity = Math.Clamp(maxQueueCapacity, 4, 256);
        _maxNonCriticalConcurrency = Math.Clamp(initialNonCriticalConcurrency, 1, 12);
    }

    public void ConfigureLimits(
        int maxNonCriticalConcurrency,
        GracefulDegradationLevel degradationLevel,
        bool isGamingLoadGuardActive,
        double uiDispatcherLatencyMs = 0,
        double networkThroughputKbps = 0)
    {
        lock (_lock)
        {
            _maxNonCriticalConcurrency = Math.Clamp(maxNonCriticalConcurrency, 1, 12);
            _degradationLevel = degradationLevel;
            _isGamingLoadGuardActive = isGamingLoadGuardActive;
            if (uiDispatcherLatencyMs >= 0) _uiDispatcherLatencyMs = Math.Round(uiDispatcherLatencyMs, 2);
            if (networkThroughputKbps >= 0) _networkThroughputKbps = Math.Round(networkThroughputKbps, 1);
            PumpQueueLocked();
        }
        NotifySnapshot();
    }

    public WorkloadSchedulerSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            return new WorkloadSchedulerSnapshot
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                QueuedCount = _queue.Count,
                MaxQueueCapacity = _maxQueueCapacity,
                RunningNonCriticalCount = _runningNonCritical,
                RunningCriticalCount = _runningCritical,
                MaxNonCriticalConcurrency = _maxNonCriticalConcurrency,
                CompletedCount = Interlocked.Read(ref _completedCount),
                RejectedDuplicateCount = Interlocked.Read(ref _rejectedDuplicateCount),
                RejectedCapacityCount = Interlocked.Read(ref _rejectedCapacityCount),
                DeferredForGamingCount = Interlocked.Read(ref _deferredForGamingCount),
                RetriedCount = Interlocked.Read(ref _retriedCount),
                TimedOutCount = Interlocked.Read(ref _timedOutCount),
                CancelledCount = Interlocked.Read(ref _cancelledCount),
                DegradationLevel = _degradationLevel,
                IsGamingLoadGuardActive = _isGamingLoadGuardActive,
                UiDispatcherLatencyMs = _uiDispatcherLatencyMs,
                NetworkThroughputKbps = _networkThroughputKbps,
                ActiveTaskNames = _activeByKey.Values
                    .Select(v => $"[{v.Options.Priority}] {v.Options.DisplayName}")
                    .Take(10)
                    .ToList()
            };
        }
    }

    public Task<WorkloadTaskResult<bool>> EnqueueAsync(
        WorkloadTaskOptions options,
        Func<CancellationToken, Task> work,
        CancellationToken ct = default)
    {
        return EnqueueAsync(options, async token =>
        {
            await work(token).ConfigureAwait(false);
            return true;
        }, ct);
    }

    public Task<WorkloadTaskResult<T>> EnqueueAsync<T>(
        WorkloadTaskOptions options,
        Func<CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(work);

        bool isCriticalLane = options.Priority is WorkloadPriority.CriticalVpn or WorkloadPriority.ActiveGaming;
        string key = string.IsNullOrWhiteSpace(options.TaskKey)
            ? $"anon_{Guid.NewGuid():N}"
            : options.TaskKey.Trim();
        string displayName = string.IsNullOrWhiteSpace(options.DisplayName) ? key : options.DisplayName;

        var effectiveOptions = new WorkloadTaskOptions
        {
            TaskKey = key,
            DisplayName = displayName,
            Priority = options.Priority,
            Timeout = options.Timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : options.Timeout,
            MaxRetries = Math.Clamp(options.MaxRetries, 0, 5),
            RetryBaseDelayMs = Math.Clamp(options.RetryBaseDelayMs, 100, 10000),
            CancelPreviousWithSameKey = options.CancelPreviousWithSameKey,
            PauseDuringActiveGaming = options.PauseDuringActiveGaming
        };

        var tcs = new TaskCompletionSource<WorkloadTaskResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_lock)
        {
            if (_isShuttingDown || _disposed)
            {
                Interlocked.Increment(ref _cancelledCount);
                return Task.FromResult(new WorkloadTaskResult<T>
                {
                    Status = WorkloadSubmissionStatus.Cancelled,
                    Message = "Scheduler is shutting down."
                });
            }

            // Section 3 & 4: Pause/defer non-essential background tasks while Roblox gaming is active
            if (!isCriticalLane && _isGamingLoadGuardActive && effectiveOptions.PauseDuringActiveGaming)
            {
                Interlocked.Increment(ref _deferredForGamingCount);
                NotifySnapshotAsync();
                return Task.FromResult(new WorkloadTaskResult<T>
                {
                    Status = WorkloadSubmissionStatus.DeferredForGaming,
                    Message = $"Deferred '{displayName}' while active Roblox gaming session is in progress."
                });
            }

            // Section 1: Duplicate task prevention (reject OR cancel obsolete previous task with same key)
            if (_activeByKey.TryGetValue(key, out var existing))
            {
                if (effectiveOptions.CancelPreviousWithSameKey)
                {
                    existing.CancelInternal();
                    _activeByKey.Remove(key);
                }
                else
                {
                    Interlocked.Increment(ref _rejectedDuplicateCount);
                    NotifySnapshotAsync();
                    return Task.FromResult(new WorkloadTaskResult<T>
                    {
                        Status = WorkloadSubmissionStatus.RejectedDuplicate,
                        Message = $"Task '{displayName}' is already queued or running."
                    });
                }
            }

            // Section 1: Bounded queue capacity (CriticalVpn & ActiveGaming ALWAYS bypass non-critical capacity rejections!)
            if (!isCriticalLane && _queue.Count >= _maxQueueCapacity)
            {
                Interlocked.Increment(ref _rejectedCapacityCount);
                NotifySnapshotAsync();
                return Task.FromResult(new WorkloadTaskResult<T>
                {
                    Status = WorkloadSubmissionStatus.RejectedQueueFull,
                    Message = $"Bounded workload queue is full ({_queue.Count}/{_maxQueueCapacity}); low-priority task '{displayName}' rejected to preserve responsiveness."
                });
            }

            var itemCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, ct);
            var item = new ScheduledItem(
                effectiveOptions,
                isCriticalLane,
                itemCts,
                async token =>
                {
                    var sw = Stopwatch.StartNew();
                    int attempts = 0;
                    int maxAttempts = effectiveOptions.MaxRetries + 1;

                    while (attempts < maxAttempts)
                    {
                        attempts++;
                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeoutCts.CancelAfter(effectiveOptions.Timeout);

                        try
                        {
                            T val = await work(timeoutCts.Token).ConfigureAwait(false);
                            sw.Stop();
                            Interlocked.Increment(ref _completedCount);
                            tcs.TrySetResult(new WorkloadTaskResult<T>
                            {
                                Status = WorkloadSubmissionStatus.Completed,
                                Value = val,
                                AttemptsMade = attempts,
                                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                                Message = "Completed"
                            });
                            return;
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            sw.Stop();
                            Interlocked.Increment(ref _cancelledCount);
                            tcs.TrySetResult(new WorkloadTaskResult<T>
                            {
                                Status = WorkloadSubmissionStatus.Cancelled,
                                AttemptsMade = attempts,
                                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                                Message = "Cancelled"
                            });
                            return;
                        }
                        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
                        {
                            if (attempts >= maxAttempts)
                            {
                                sw.Stop();
                                Interlocked.Increment(ref _timedOutCount);
                                tcs.TrySetResult(new WorkloadTaskResult<T>
                                {
                                    Status = WorkloadSubmissionStatus.TimedOut,
                                    AttemptsMade = attempts,
                                    DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                                    Message = $"Timed out after {effectiveOptions.Timeout.TotalSeconds:F1}s."
                                });
                                return;
                            }

                            Interlocked.Increment(ref _retriedCount);
                            int backoffMs = ComputeExponentialBackoffMs(effectiveOptions.RetryBaseDelayMs, attempts);
                            try { await Task.Delay(backoffMs, token).ConfigureAwait(false); }
                            catch (OperationCanceledException)
                            {
                                sw.Stop();
                                Interlocked.Increment(ref _cancelledCount);
                                tcs.TrySetResult(new WorkloadTaskResult<T> { Status = WorkloadSubmissionStatus.Cancelled, AttemptsMade = attempts, DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1) });
                                return;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (attempts >= maxAttempts)
                            {
                                sw.Stop();
                                tcs.TrySetResult(new WorkloadTaskResult<T>
                                {
                                    Status = WorkloadSubmissionStatus.Failed,
                                    AttemptsMade = attempts,
                                    DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                                    Message = ex.Message
                                });
                                return;
                            }

                            Interlocked.Increment(ref _retriedCount);
                            int backoffMs = ComputeExponentialBackoffMs(effectiveOptions.RetryBaseDelayMs, attempts);
                            try { await Task.Delay(backoffMs, token).ConfigureAwait(false); }
                            catch (OperationCanceledException)
                            {
                                sw.Stop();
                                Interlocked.Increment(ref _cancelledCount);
                                tcs.TrySetResult(new WorkloadTaskResult<T> { Status = WorkloadSubmissionStatus.Cancelled, AttemptsMade = attempts, DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1) });
                                return;
                            }
                        }
                    }
                },
                () =>
                {
                    Interlocked.Increment(ref _cancelledCount);
                    tcs.TrySetResult(new WorkloadTaskResult<T>
                    {
                        Status = WorkloadSubmissionStatus.Cancelled,
                        Message = "Cancelled while queued."
                    });
                });

            _activeByKey[key] = item;

            // Fast-lane immediate execution for CriticalVpn / ActiveGaming so VPN never waits behind background scans!
            if (isCriticalLane)
            {
                LaunchRunnerLocked(item);
            }
            else
            {
                long prioKey = ((long)(int)effectiveOptions.Priority << 40) | (++_sequence & 0xFFFFFFFFFF);
                _queue.Enqueue(item, prioKey);
                PumpQueueLocked();
            }
        }

        NotifySnapshot();
        return tcs.Task;
    }

    public static int ComputeExponentialBackoffMs(int baseDelayMs, int attemptNumber)
    {
        int shift = Math.Clamp(attemptNumber - 1, 0, 5);
        long delay = (long)baseDelayMs * (1L << shift);
        return (int)Math.Clamp(delay, 100, 30000);
    }

    public bool CancelByKey(string taskKey)
    {
        if (string.IsNullOrWhiteSpace(taskKey)) return false;
        lock (_lock)
        {
            if (_activeByKey.TryGetValue(taskKey.Trim(), out var item))
            {
                item.CancelInternal();
                return true;
            }
        }
        return false;
    }

    public async Task ShutdownGracefullyAsync(TimeSpan? waitTimeout = null)
    {
        List<Task> runnersSnapshot;
        lock (_lock)
        {
            if (_isShuttingDown) return;
            _isShuttingDown = true;

            while (_queue.TryDequeue(out var queued, out _))
            {
                queued.CancelInternal();
                queued.CompleteAsCancelledWhileQueued();
                if (_activeByKey.TryGetValue(queued.Options.TaskKey, out var cur) && ReferenceEquals(cur, queued))
                    _activeByKey.Remove(queued.Options.TaskKey);
            }

            runnersSnapshot = _inflightRunners.ToList();
        }

        try { _shutdownCts.Cancel(); } catch { }

        if (runnersSnapshot.Count > 0)
        {
            var timeout = waitTimeout ?? TimeSpan.FromSeconds(2);
            try { await Task.WhenAny(Task.WhenAll(runnersSnapshot), Task.Delay(timeout)).ConfigureAwait(false); } catch { }
        }

        NotifySnapshot();
    }

    private void PumpQueueLocked()
    {
        if (_isShuttingDown) return;

        while (_runningNonCritical < _maxNonCriticalConcurrency && _queue.Count > 0)
        {
            if (!_queue.TryDequeue(out var next, out _))
                break;

            if (next.IsCancelled)
            {
                next.CompleteAsCancelledWhileQueued();
                if (_activeByKey.TryGetValue(next.Options.TaskKey, out var cur) && ReferenceEquals(cur, next))
                    _activeByKey.Remove(next.Options.TaskKey);
                continue;
            }

            LaunchRunnerLocked(next);
        }
    }

    private void LaunchRunnerLocked(ScheduledItem item)
    {
        if (item.IsCriticalLane) _runningCritical++;
        else _runningNonCritical++;

        Task? runner = null;
        runner = Task.Run(async () =>
        {
            try
            {
                await item.ExecuteAsync().ConfigureAwait(false);
            }
            finally
            {
                lock (_lock)
                {
                    if (item.IsCriticalLane) _runningCritical = Math.Max(0, _runningCritical - 1);
                    else _runningNonCritical = Math.Max(0, _runningNonCritical - 1);

                    if (_activeByKey.TryGetValue(item.Options.TaskKey, out var cur) && ReferenceEquals(cur, item))
                        _activeByKey.Remove(item.Options.TaskKey);

                    if (runner is not null)
                        _inflightRunners.Remove(runner);

                    item.Dispose();
                    PumpQueueLocked();
                }

                NotifySnapshot();
            }
        });

        _inflightRunners.Add(runner);
    }

    private void NotifySnapshot()
    {
        var handler = SnapshotUpdated;
        if (handler is null) return;
        try { handler.Invoke(GetSnapshot()); } catch { }
    }

    private void NotifySnapshotAsync()
    {
        var handler = SnapshotUpdated;
        if (handler is null) return;
        _ = Task.Run(() => { try { handler.Invoke(GetSnapshot()); } catch { } });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { ShutdownGracefullyAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult(); } catch { }
        _shutdownCts.Dispose();
    }

    private sealed class ScheduledItem : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private readonly Func<CancellationToken, Task> _runner;
        private readonly Action _onQueuedCancelled;
        private int _cancelledFlag;

        public WorkloadTaskOptions Options { get; }
        public bool IsCriticalLane { get; }
        public bool IsCancelled => Volatile.Read(ref _cancelledFlag) == 1 || _cts.IsCancellationRequested;

        public ScheduledItem(
            WorkloadTaskOptions options,
            bool isCriticalLane,
            CancellationTokenSource cts,
            Func<CancellationToken, Task> runner,
            Action onQueuedCancelled)
        {
            Options = options;
            IsCriticalLane = isCriticalLane;
            _cts = cts;
            _runner = runner;
            _onQueuedCancelled = onQueuedCancelled;
        }

        public void CancelInternal()
        {
            Interlocked.Exchange(ref _cancelledFlag, 1);
            try { _cts.Cancel(); } catch { }
        }

        public void CompleteAsCancelledWhileQueued()
        {
            _onQueuedCancelled();
            Dispose();
        }

        public Task ExecuteAsync() => _runner(_cts.Token);

        public void Dispose()
        {
            try { _cts.Dispose(); } catch { }
        }
    }
}

