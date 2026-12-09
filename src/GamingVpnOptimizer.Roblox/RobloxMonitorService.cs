using System.Diagnostics;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Roblox;

/// <summary>
/// Safe, read-only Roblox process & network monitor.
/// Never performs DLL injection, memory reading/modification, or anti-cheat interaction.
/// Clearly separates VPN Endpoint Latency from optional log-derived Roblox Server Latency.
/// </summary>
public sealed partial class RobloxMonitorService : IRobloxMonitorService
{
    private readonly IVpnEngine _vpnEngine;
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly ISettingsStore _settingsStore;
    private readonly ISessionHistoryRepository _historyRepo;

    private CancellationTokenSource? _cts;
    private bool _wasRunning;
    private DateTimeOffset? _exitedAtUtc;
    private bool _autoConnectedByRoblox;
    private RobloxSessionRecord? _activeSession;
    private readonly List<double> _sessionLatencies = new();
    private readonly List<double> _sessionLosses = new();

    public RobloxRuntimeStatus CurrentStatus { get; private set; } = new();
    public event EventHandler<RobloxRuntimeStatus>? StatusUpdated;

    public RobloxMonitorService(
        IVpnEngine vpnEngine,
        INetworkDiagnosticsService diagnostics,
        ISettingsStore settingsStore,
        ISessionHistoryRepository historyRepo)
    {
        _vpnEngine = vpnEngine;
        _diagnostics = diagnostics;
        _settingsStore = settingsStore;
        _historyRepo = historyRepo;
    }

    public void StartMonitoring()
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => MonitorLoopAsync(token), token);
    }

    public void StopMonitoring()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var settings = await _settingsStore.LoadAsync(ct);
                var (isRunning, pid, procName) = DetectRobloxProcess();
                var vpnStatus = _vpnEngine.CurrentStatus;

                // Handle Roblox launch event
                if (isRunning && !_wasRunning)
                {
                    _wasRunning = true;
                    _exitedAtUtc = null;
                    _sessionLatencies.Clear();
                    _sessionLosses.Clear();

                    _activeSession = new RobloxSessionRecord
                    {
                        StartedUtc = DateTimeOffset.UtcNow,
                        VpnServerName = vpnStatus.ActiveServer?.Name,
                        PublicIp = vpnStatus.PublicIp,
                        Notes = "Session started"
                    };

                    if (settings.RobloxModeEnabled && settings.RobloxAutoConnectVpn &&
                        vpnStatus.State == ConnectionState.Disconnected)
                    {
                        var res = await _vpnEngine.ConnectSmartAsync(settings.SmartConnect, null, ct);
                        if (res.Success)
                        {
                            _autoConnectedByRoblox = true;
                            _activeSession.VpnServerName = res.SelectedServer?.Name;
                            _activeSession.PublicIp = res.VerifiedPublicIp;
                        }
                    }
                }
                else if (!isRunning && _wasRunning)
                {
                    _wasRunning = false;
                    _exitedAtUtc = DateTimeOffset.UtcNow;

                    if (_activeSession is not null)
                    {
                        _activeSession.EndedUtc = DateTimeOffset.UtcNow;
                        _activeSession.AverageVpnLatencyMs = _sessionLatencies.Count > 0 ? Math.Round(_sessionLatencies.Average(), 2) : null;
                        _activeSession.AveragePacketLossPercent = _sessionLosses.Count > 0 ? Math.Round(_sessionLosses.Average(), 2) : null;
                        await _historyRepo.SaveRobloxSessionAsync(_activeSession, ct);
                        _activeSession = null;
                    }
                }

                // Auto-disconnect VPN after grace period if Roblox closed
                if (!isRunning && _exitedAtUtc.HasValue && settings.RobloxModeEnabled &&
                    settings.RobloxAutoDisconnectVpn && _autoConnectedByRoblox &&
                    (DateTimeOffset.UtcNow - _exitedAtUtc.Value).TotalSeconds >= Math.Max(5, settings.RobloxDisconnectGraceSeconds))
                {
                    _autoConnectedByRoblox = false;
                    _exitedAtUtc = null;
                    if (_vpnEngine.CurrentStatus.State == ConnectionState.Connected)
                    {
                        await _vpnEngine.DisconnectAsync("Roblox Closed (Auto Disconnect)", ct);
                    }
                }

                vpnStatus = _vpnEngine.CurrentStatus;
                double? vpnLatency = vpnStatus.CurrentLatencyMs;
                double? packetLoss = vpnStatus.CurrentPacketLossPercent;
                double? robloxDirectLatency = null;
                RobloxLogEndpointInfo? logEndpoint = null;

                // Optional safe read-only log inspection when Roblox is running
                if (isRunning && settings.ReadRobloxLocalLogsForDiagnostics)
                {
                    logEndpoint = TryReadLatestRobloxLogEndpoint();
                    if (logEndpoint is { ServerIp: not null })
                    {
                        var probe = await _diagnostics.ProbeLatencyAsync(
                            logEndpoint.ServerIp,
                            logEndpoint.ServerPort ?? 443,
                            null,
                            count: 2,
                            timeoutMs: 1200,
                            intervalMs: 100,
                            ct: ct);
                        if (probe.Received > 0 && probe.MedianMs.HasValue)
                        {
                            robloxDirectLatency = probe.MedianMs.Value;
                        }
                    }
                }

                string? alert = null;
                if (isRunning)
                {
                    if (vpnLatency.HasValue) _sessionLatencies.Add(vpnLatency.Value);
                    if (packetLoss.HasValue) _sessionLosses.Add(packetLoss.Value);

                    if (vpnLatency.HasValue && vpnLatency.Value > settings.RobloxPingAlertThresholdMs)
                    {
                        alert = $"High VPN latency detected ({vpnLatency:F0} ms > {settings.RobloxPingAlertThresholdMs:F0} ms threshold).";
                        if (_activeSession is not null) _activeSession.AnomalyAlertCount++;
                    }
                    else if (packetLoss.HasValue && packetLoss.Value > 5.0)
                    {
                        alert = $"Packet loss detected ({packetLoss:F1}%). Connection stability degraded.";
                        if (_activeSession is not null) _activeSession.AnomalyAlertCount++;
                    }
                }

                string stability = packetLoss switch
                {
                    null => vpnStatus.State == ConnectionState.Connected ? "Monitoring" : "Idle",
                    <= 1.0 when (vpnLatency ?? 0) <= 60 => "Excellent",
                    <= 2.5 when (vpnLatency ?? 0) <= 110 => "Good",
                    <= 6.0 => "Unstable",
                    _ => "Poor"
                };

                CurrentStatus = new RobloxRuntimeStatus
                {
                    IsRobloxRunning = isRunning,
                    ProcessId = pid,
                    ProcessName = procName,
                    SessionStartedUtc = _activeSession?.StartedUtc,
                    VpnState = vpnStatus.State,
                    CurrentVpnServerName = vpnStatus.ActiveServer?.Name,
                    CurrentPublicIp = vpnStatus.PublicIp,
                    VpnEndpointLatencyMs = vpnLatency,
                    RobloxMeasuredLatencyMs = robloxDirectLatency,
                    DetectedRobloxEndpoint = logEndpoint,
                    PacketLossPercent = packetLoss,
                    StabilityLabel = stability,
                    AlertMessage = alert
                };

                StatusUpdated?.Invoke(this, CurrentStatus);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep monitor resilient
            }

            await Task.Delay(TimeSpan.FromSeconds(4), ct);
        }
    }

    public static (bool IsRunning, int? Pid, string? ProcessName) DetectRobloxProcess()
    {
        try
        {
            var players = Process.GetProcessesByName("RobloxPlayerBeta");
            if (players.Length > 0)
            {
                var p = players[0];
                int pid = p.Id;
                string name = p.ProcessName;
                foreach (var proc in players) proc.Dispose();
                return (true, pid, name);
            }

            // Also check Microsoft Store Roblox UWP safely by main window title (no memory access)
            var uwp = Process.GetProcessesByName("Windows10Universal");
            try
            {
                foreach (var proc in uwp)
                {
                    if (proc.MainWindowTitle.Contains("Roblox", StringComparison.OrdinalIgnoreCase))
                        return (true, proc.Id, "Roblox (Microsoft Store)");
                }
            }
            finally
            {
                foreach (var proc in uwp) proc.Dispose();
            }
        }
        catch
        {
            // Ignore access errors
        }
        return (false, null, null);
    }

    /// <summary>
    /// Strictly read-only inspection of the most recent local Roblox log file to locate public UDMUX / game server IP if present.
    /// Returns null if directory/log is unavailable or format does not contain a server IP.
    /// </summary>
    public RobloxLogEndpointInfo? TryReadLatestRobloxLogEndpoint()
    {
        try
        {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Roblox",
                "logs");

            if (!Directory.Exists(logDir))
                return null;

            var latestFile = new DirectoryInfo(logDir)
                .GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (latestFile is null || (DateTime.UtcNow - latestFile.LastWriteTimeUtc).TotalHours > 4)
                return null;

            using var fs = new FileStream(latestFile.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            // Read only tail (up to 128 KB) for speed and safety
            if (fs.Length > 131072)
                fs.Seek(-131072, SeekOrigin.End);

            using var reader = new StreamReader(fs);
            string tail = reader.ReadToEnd();

            var matches = RobloxServerIpRegex().Matches(tail);
            if (matches.Count == 0)
                return null;

            var last = matches[^1];
            string ip = last.Groups[1].Value;
            int? port = int.TryParse(last.Groups[2].Value, out int p) ? p : null;

            return new RobloxLogEndpointInfo
            {
                ServerIp = ip,
                ServerPort = port,
                SourceLogFile = latestFile.Name,
                DetectedAtUtc = DateTimeOffset.UtcNow
            };
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => StopMonitoring();

    [GeneratedRegex(@"(?:UDMUX Address\s*=\s*|Connection accepted from\s+)(\d{1,3}(?:\.\d{1,3}){3})(?:[|:](\d{2,5}))?", RegexOptions.IgnoreCase)]
    private static partial Regex RobloxServerIpRegex();
}

