using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Thread-safe VPN orchestration engine supporting Auto Lowest Ping (default), Smart Connect,
/// Automatic Fallback across ranked servers, connection verification, Auto Reconnect,
/// Kill Switch integration, and hysteresis-guarded Auto Server Switch.
/// </summary>
public sealed class VpnConnectionManager : IVpnEngine, IDisposable
{
    private readonly IServerRepository _serverRepo;
    private readonly ISessionHistoryRepository _historyRepo;
    private readonly ISecretStore _secretStore;
    private readonly ISettingsStore _settingsStore;
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly ISmartServerSelector _selector;
    private readonly IKillSwitchService _killSwitch;
    private readonly IReadOnlyDictionary<VpnProtocol, IVpnProtocolAdapter> _adapters;

    private readonly SemaphoreSlim _opLock = new(1, 1);
    private CancellationTokenSource? _monitorCts;
    private ConnectionSession? _activeSession;
    private IVpnProtocolAdapter? _activeAdapter;
    private int _consecutiveDegradedChecks;

    public VpnTunnelStatus CurrentStatus { get; private set; } = new();
    public string? ActiveSessionId => _activeSession?.Id;
    public event EventHandler<VpnTunnelStatus>? StatusChanged;

    public VpnConnectionManager(
        IServerRepository serverRepo,
        ISessionHistoryRepository historyRepo,
        ISecretStore secretStore,
        ISettingsStore settingsStore,
        INetworkDiagnosticsService diagnostics,
        ISmartServerSelector selector,
        IKillSwitchService killSwitch,
        IEnumerable<IVpnProtocolAdapter> adapters)
    {
        _serverRepo = serverRepo;
        _historyRepo = historyRepo;
        _secretStore = secretStore;
        _settingsStore = settingsStore;
        _diagnostics = diagnostics;
        _selector = selector;
        _killSwitch = killSwitch;
        _adapters = adapters.ToDictionary(a => a.Protocol);
    }

    public async Task<(bool WireGuardInstalled, string? WireGuardPath, bool OpenVpnInstalled, string? OpenVpnPath)> GetEngineReadinessAsync(CancellationToken ct = default)
    {
        var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
        string? wgPath = null;
        bool wgOk = _adapters.TryGetValue(VpnProtocol.WireGuard, out var wg) &&
                    wg.IsEngineInstalled(settings, out wgPath, out _);

        string? ovpnPath = null;
        bool ovpnOk = _adapters.TryGetValue(VpnProtocol.OpenVpnUdp, out var ovpn) &&
                      ovpn.IsEngineInstalled(settings, out ovpnPath, out _);

        return (wgOk, wgPath, ovpnOk, ovpnPath);
    }

    public async Task<IReadOnlyList<VpnServer>> FindBestServersAsync(
        SmartConnectOptions options,
        IProgress<SmartConnectProgress>? progress = null,
        CancellationToken ct = default)
    {
        var allServers = await _serverRepo.GetAllAsync(ct);
        return await _selector.ScanAndRankServersAsync(allServers, options, progress, ct);
    }

    public async Task<SmartConnectResult> ConnectSmartAsync(
        SmartConnectOptions options,
        IProgress<SmartConnectProgress>? progress = null,
        CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct);
        try
        {
            var allServers = await _serverRepo.GetAllAsync(ct);
            if (allServers.Count == 0)
            {
                UpdateStatus(ConnectionState.Failed, "No VPN servers configured. Import a WireGuard (.conf) or OpenVPN (.ovpn) profile first.");
                return new SmartConnectResult
                {
                    Success = false,
                    Message = "No VPN servers configured. Import a WireGuard (.conf) or OpenVPN (.ovpn) server in VPN Servers."
                };
            }

            // Respect Manual Server Selection when explicitly chosen
            if (options.SelectionMode == ServerSelectionMode.Manual && !options.AutoSelectLowestPing)
            {
                var manualServer = allServers.FirstOrDefault(s => s.Id == options.ManualSelectedServerId);
                if (manualServer is null)
                {
                    UpdateStatus(ConnectionState.Failed, "Manual Server Selection is active, but no server is selected.");
                    return new SmartConnectResult
                    {
                        Success = false,
                        Message = "Please select a VPN server in Server Explorer before connecting in Manual mode."
                    };
                }

                // Always perform a fresh probe before connecting
                var freshList = await _selector.ScanAndRankServersAsync(new[] { manualServer }, options, progress, ct);
                return await ConnectCandidateSequenceAsync(
                    freshList.Count > 0 ? freshList : new[] { manualServer },
                    allowFallback: false,
                    progress,
                    ct);
            }

            // AUTO LOWEST PING / SMART SCORE — Always performs fresh scan (never trusts stale ping)
            UpdateStatus(ConnectionState.Scanning, "Scanning VPN servers for lowest real latency...");
            var ranked = await _selector.ScanAndRankServersAsync(allServers, options, progress, ct);

            if (ranked.Count == 0)
            {
                UpdateStatus(ConnectionState.Failed, "No reachable VPN servers met latency and packet-loss criteria.");
                return new SmartConnectResult
                {
                    Success = false,
                    Message = $"No available VPN servers met criteria (Max Ping <= {options.MaxAcceptablePingMs} ms, Max Loss <= {options.MaxAcceptablePacketLossPercent}%)."
                };
            }

            return await ConnectCandidateSequenceAsync(ranked, options.AutomaticFallback, progress, ct);
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<SmartConnectResult> ConnectSpecificServerAsync(VpnServer server, CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct);
        try
        {
            var settings = await _settingsStore.LoadAsync(ct);
            var probe = await _diagnostics.ProbeLatencyAsync(server.EndpointAddress, server.EndpointPort, server.Protocol, count: 3, timeoutMs: settings.SmartConnect.ScanTimeoutMs, ct: ct);
            server.LastMetrics = new ServerMetrics
            {
                AveragePingMs = probe.AverageMs,
                MedianPingMs = probe.MedianMs,
                MinPingMs = probe.MinMs,
                MaxPingMs = probe.MaxMs,
                JitterMs = probe.JitterMs,
                PacketLossPercent = probe.PacketLossPercent,
                ProbeMethod = probe.ProbeMethod,
                IsReachable = probe.Received > 0,
                MeasuredAtUtc = DateTimeOffset.UtcNow,
                DiagnosticNote = probe.Note
            };
            await _serverRepo.UpdateMetricsAsync(server.Id, server.LastMetrics, ct);

            return await ConnectCandidateSequenceAsync(new[] { server }, allowFallback: false, null, ct);
        }
        finally
        {
            _opLock.Release();
        }
    }

    private async Task<SmartConnectResult> ConnectCandidateSequenceAsync(
        IReadOnlyList<VpnServer> candidates,
        bool allowFallback,
        IProgress<SmartConnectProgress>? progress,
        CancellationToken ct)
    {
        var settings = await _settingsStore.LoadAsync(ct);
        var failures = new List<string>();
        int maxAttempts = allowFallback ? candidates.Count : 1;

        for (int i = 0; i < maxAttempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            var server = candidates[i];
            double? prePing = server.LastMetrics?.MedianPingMs;

            progress?.Report(new SmartConnectProgress
            {
                Phase = i == 0 ? $"Connecting to {server.Name}..." : $"Fallback #{i + 1}: Connecting to {server.Name}...",
                TotalServers = candidates.Count,
                TestedServers = candidates.Count,
                CurrentBestServerName = server.Name,
                CurrentBestPingMs = prePing,
                DetailMessage = $"Attempting {server.Protocol} tunnel to {server.EndpointAddress}:{server.EndpointPort}"
            });

            UpdateStatus(ConnectionState.Connecting, $"Connecting to {server.Name} ({server.Country})...", server, prePing);

            if (!_adapters.TryGetValue(server.Protocol, out var adapter))
            {
                string err = $"{server.Name}: No protocol adapter registered for {server.Protocol}.";
                failures.Add(err);
                continue;
            }

            if (string.IsNullOrWhiteSpace(server.ConfigSecretKey))
            {
                string err = $"{server.Name}: Missing VPN configuration file. Import a valid .conf or .ovpn configuration.";
                failures.Add(err);
                continue;
            }

            string? rawConfig = _secretStore.GetSecret(server.ConfigSecretKey);
            if (string.IsNullOrWhiteSpace(rawConfig))
            {
                string err = $"{server.Name}: Stored configuration could not be decrypted from Windows vault.";
                failures.Add(err);
                continue;
            }

            string? rawAuth = !string.IsNullOrWhiteSpace(server.AuthSecretKey)
                ? _secretStore.GetSecret(server.AuthSecretKey)
                : null;

            // Disconnect any previous active tunnel cleanly first
            await DisconnectInternalAsync("Switching Server", ct);

            var (ok, tunnelIp, error) = await adapter.ConnectAsync(server, rawConfig, rawAuth, settings, ct);
            if (!ok)
            {
                string err = $"{server.Name}: {error}";
                failures.Add(err);
                continue;
            }

            // Step 9: Verify tunnel connection, Public IP & DNS
            UpdateStatus(ConnectionState.Verifying, $"Verifying VPN tunnel and Public IP for {server.Name}...", server, prePing);
            var (pubIpv4, _, geoHint) = await _diagnostics.GetPublicIpInfoAsync(ct);
            var leakCheck = await _diagnostics.RunDnsAndLeakTestAsync(true, server.EndpointAddress, ct);

            if (settings.KillSwitchEnabled)
            {
                await _killSwitch.EnableAsync(server.EndpointAddress, server.EndpointPort, ct);
            }

            _activeAdapter = adapter;
            _activeSession = new ConnectionSession
            {
                ServerId = server.Id,
                ServerName = server.Name,
                Country = server.Country,
                Protocol = server.Protocol,
                StartedUtc = DateTimeOffset.UtcNow,
                AverageLatencyMs = prePing,
                PacketLossPercent = server.LastMetrics?.PacketLossPercent,
                AssignedPublicIp = pubIpv4,
                EndReason = "Active"
            };
            await _historyRepo.SaveConnectionSessionAsync(_activeSession, ct);

            CurrentStatus = new VpnTunnelStatus
            {
                State = ConnectionState.Connected,
                ActiveServer = server,
                ConnectedSinceUtc = DateTimeOffset.UtcNow,
                PublicIp = pubIpv4,
                TunnelIp = tunnelIp,
                PreConnectPingMs = prePing,
                CurrentLatencyMs = prePing,
                CurrentJitterMs = server.LastMetrics?.JitterMs,
                CurrentPacketLossPercent = server.LastMetrics?.PacketLossPercent,
                StatusMessage = $"Connected to {server.Name} ({server.Country})" + (geoHint is not null ? $" · {geoHint}" : "")
            };
            StatusChanged?.Invoke(this, CurrentStatus);

            StartHealthMonitor(server);

            return new SmartConnectResult
            {
                Success = true,
                SelectedServer = server,
                PreConnectMetrics = server.LastMetrics,
                RankedCandidates = candidates,
                AttemptedFailures = failures,
                VerifiedPublicIp = pubIpv4,
                VerifiedDnsSummary = leakCheck.Summary,
                Message = failures.Count > 0
                    ? $"Connected via fallback to {server.Name} ({prePing:F1} ms) after {failures.Count} prior failure(s)."
                    : $"Connected to {server.Name} ({prePing:F1} ms median)."
            };
        }

        string finalError = failures.Count > 0
            ? string.Join(" | ", failures)
            : "Connection failed: no eligible servers succeeded.";
        UpdateStatus(ConnectionState.Failed, finalError);

        if (candidates.Count > 0)
        {
            var first = candidates[0];
            try
            {
                await _historyRepo.SaveConnectionSessionAsync(new ConnectionSession
                {
                    ServerId = first.Id,
                    ServerName = first.Name,
                    Country = first.Country,
                    Protocol = first.Protocol,
                    StartedUtc = DateTimeOffset.UtcNow,
                    EndedUtc = DateTimeOffset.UtcNow,
                    AverageLatencyMs = first.LastMetrics?.MedianPingMs,
                    PacketLossPercent = first.LastMetrics?.PacketLossPercent,
                    EndReason = $"Failed: {finalError}"
                }, ct);
            }
            catch { }
        }

        return new SmartConnectResult
        {
            Success = false,
            RankedCandidates = candidates,
            AttemptedFailures = failures,
            Message = finalError
        };
    }

    public async Task DisconnectAsync(string reason = "User Disconnected", CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct);
        try
        {
            await DisconnectInternalAsync(reason, ct);
        }
        finally
        {
            _opLock.Release();
        }
    }

    private async Task DisconnectInternalAsync(string reason, CancellationToken ct)
    {
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        _monitorCts = null;
        _consecutiveDegradedChecks = 0;

        if (_activeAdapter is not null)
        {
            UpdateStatus(ConnectionState.Disconnecting, "Disconnecting VPN tunnel...", CurrentStatus.ActiveServer, CurrentStatus.PreConnectPingMs);
            try
            {
                await _activeAdapter.DisconnectAsync(ct);
            }
            catch { }
            _activeAdapter = null;
        }

        if (_killSwitch.IsActive)
        {
            await _killSwitch.DisableAsync(ct);
        }

        if (_activeSession is not null)
        {
            _activeSession.EndedUtc = DateTimeOffset.UtcNow;
            _activeSession.EndReason = reason;
            await _historyRepo.SaveConnectionSessionAsync(_activeSession, ct);
            _activeSession = null;
        }

        CurrentStatus = new VpnTunnelStatus
        {
            State = ConnectionState.Disconnected,
            StatusMessage = "Disconnected"
        };
        StatusChanged?.Invoke(this, CurrentStatus);
    }

    private void StartHealthMonitor(VpnServer server)
    {
        _monitorCts?.Cancel();
        _monitorCts = new CancellationTokenSource();
        var token = _monitorCts.Token;

        _ = Task.Run(async () =>
        {
            long prevRx = 0, prevTx = 0;
            var prevTick = DateTimeOffset.UtcNow;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                    if (_activeAdapter is null)
                        break;

                    var (alive, rx, tx, tunnelIp) = await _activeAdapter.QueryStatusAsync(token);
                    var settings = await _settingsStore.LoadAsync(token);

                    if (!alive)
                    {
                        if (settings.AutoReconnect)
                        {
                            // Section 4: Bounded exponential backoff (3s -> 6s -> 12s -> 24s, max 4 attempts) prevents reconnect storms
                            bool reconnected = false;
                            for (int attempt = 1; attempt <= 4 && !token.IsCancellationRequested; attempt++)
                            {
                                int delayMs = GamingVpnOptimizer.Core.Services.AdaptiveWorkloadScheduler.ComputeExponentialBackoffMs(3000, attempt);
                                UpdateStatus(
                                    ConnectionState.Reconnecting,
                                    $"Connection to {server.Name} dropped. Reconnect attempt {attempt}/4 in {delayMs / 1000.0:F0}s (backoff guard)...",
                                    server,
                                    CurrentStatus.PreConnectPingMs);

                                await Task.Delay(delayMs, token);
                                var retryRes = await ConnectSpecificServerAsync(server, token);
                                if (retryRes.Success)
                                {
                                    reconnected = true;
                                    break;
                                }
                            }

                            if (!reconnected && !token.IsCancellationRequested)
                            {
                                UpdateStatus(ConnectionState.Failed, $"Auto-reconnect paused after 4 attempts to avoid repeated reconnect storms. Verify Internet connectivity and retry.", server);
                            }
                            break;
                        }
                        else
                        {
                            await DisconnectAsync("Tunnel Dropped", token);
                            break;
                        }
                    }

                    // Measure live latency to reliable endpoint through tunnel
                    var probe = await _diagnostics.ProbeLatencyAsync("1.1.1.1", 443, null, count: 2, timeoutMs: 1200, intervalMs: 100, ct: token);
                    var now = DateTimeOffset.UtcNow;
                    double dtSec = Math.Max(0.5, (now - prevTick).TotalSeconds);
                    double dlMbps = prevRx > 0 && rx >= prevRx ? Math.Round(((rx - prevRx) * 8.0) / (dtSec * 1_000_000.0), 2) : 0;
                    double ulMbps = prevTx > 0 && tx >= prevTx ? Math.Round(((tx - prevTx) * 8.0) / (dtSec * 1_000_000.0), 2) : 0;
                    prevRx = rx;
                    prevTx = tx;
                    prevTick = now;

                    CurrentStatus.TunnelIp = tunnelIp ?? CurrentStatus.TunnelIp;
                    CurrentStatus.BytesReceived = rx;
                    CurrentStatus.BytesSent = tx;
                    CurrentStatus.CurrentDownloadMbps = dlMbps;
                    CurrentStatus.CurrentUploadMbps = ulMbps;
                    CurrentStatus.CurrentLatencyMs = probe.MedianMs ?? CurrentStatus.CurrentLatencyMs;
                    CurrentStatus.CurrentJitterMs = probe.JitterMs ?? CurrentStatus.CurrentJitterMs;
                    CurrentStatus.CurrentPacketLossPercent = probe.PacketLossPercent;
                    StatusChanged?.Invoke(this, CurrentStatus);

                    // Hysteresis-guarded Auto Server Switch: requires 4 consecutive degraded intervals (~20s) before switching
                    if (settings.AutoServerSwitchEnabled &&
                        ((probe.MedianMs.HasValue && probe.MedianMs.Value > settings.AutoSwitchLatencyThresholdMs) ||
                         probe.PacketLossPercent > settings.AutoSwitchPacketLossThresholdPercent))
                    {
                        _consecutiveDegradedChecks++;
                        if (_consecutiveDegradedChecks >= 4)
                        {
                            _consecutiveDegradedChecks = 0;
                            await ConnectSmartAsync(settings.SmartConnect, null, token);
                            break;
                        }
                    }
                    else
                    {
                        _consecutiveDegradedChecks = 0;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Never crash background monitor on transient network error
                }
            }
        }, token);
    }

    private void UpdateStatus(ConnectionState state, string message, VpnServer? server = null, double? prePing = null)
    {
        CurrentStatus = new VpnTunnelStatus
        {
            State = state,
            ActiveServer = server ?? CurrentStatus.ActiveServer,
            PreConnectPingMs = prePing ?? CurrentStatus.PreConnectPingMs,
            LastError = state == ConnectionState.Failed ? message : null,
            StatusMessage = message
        };
        StatusChanged?.Invoke(this, CurrentStatus);
    }

    public void Dispose()
    {
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        _opLock.Dispose();
    }
}
