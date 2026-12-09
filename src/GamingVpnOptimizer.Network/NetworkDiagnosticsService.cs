using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Core.Services;

namespace GamingVpnOptimizer.Network;

public sealed class NetworkDiagnosticsService : INetworkDiagnosticsService
{
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    public async Task<LatencySummary> ProbeLatencyAsync(
        string host,
        int port,
        VpnProtocol? protocolHint = null,
        int count = 4,
        int timeoutMs = 1500,
        int intervalMs = 150,
        IProgress<LatencySample>? progress = null,
        CancellationToken ct = default)
    {
        count = Math.Clamp(count, 1, 500);
        timeoutMs = Math.Clamp(timeoutMs, 250, 10000);
        var samples = new List<LatencySample>(count);

        if (string.IsNullOrWhiteSpace(host))
        {
            return new LatencySummary
            {
                Target = host,
                ProbeMethod = ProbeMethod.Unreachable,
                Sent = count,
                Received = 0,
                Note = "Target host is empty."
            };
        }

        // Resolve target once to avoid skewing ping with DNS time
        IPAddress? resolvedIp = null;
        if (!IPAddress.TryParse(host, out resolvedIp))
        {
            try
            {
                var ips = await Dns.GetHostAddressesAsync(host, ct);
                resolvedIp = ips.FirstOrDefault(i => i.AddressFamily == AddressFamily.InterNetwork) ?? ips.FirstOrDefault();
            }
            catch (Exception ex)
            {
                return new LatencySummary
                {
                    Target = host,
                    ProbeMethod = ProbeMethod.Unreachable,
                    Sent = count,
                    Received = 0,
                    Note = $"DNS resolution failed: {ex.Message}"
                };
            }
        }

        if (resolvedIp is null)
        {
            return new LatencySummary
            {
                Target = host,
                ProbeMethod = ProbeMethod.Unreachable,
                Sent = count,
                Received = 0,
                Note = "Unable to resolve host IP address."
            };
        }

        // Choose protocol-aware probe order:
        // - For OpenVPN TCP or when port is standard TCP (443, 80, etc.), try TCP connect first if ICMP fails or protocol is TCP.
        // - Default: try ICMP echo first; if first probe is filtered/timed out, probe TCP port as honest fallback.
        bool preferTcp = protocolHint == VpnProtocol.OpenVpnTcp;
        ProbeMethod activeMethod = preferTcp ? ProbeMethod.TcpConnect : ProbeMethod.IcmpEcho;

        for (int i = 1; i <= count; i++)
        {
            ct.ThrowIfCancellationRequested();

            LatencySample sample;
            if (activeMethod == ProbeMethod.IcmpEcho)
            {
                sample = await ProbeIcmpOnceAsync(resolvedIp, i, timeoutMs, ct);
                // If ICMP fails on first try and we have a port, check if TCP handshake succeeds (e.g., ICMP blocked by firewall)
                if (!sample.Success && i == 1 && port > 0 && port <= 65535)
                {
                    var tcpFallback = await ProbeTcpOnceAsync(resolvedIp, port, i, timeoutMs, ct);
                    if (tcpFallback.Success)
                    {
                        activeMethod = ProbeMethod.TcpConnect;
                        sample = tcpFallback;
                    }
                }
            }
            else
            {
                sample = await ProbeTcpOnceAsync(resolvedIp, port > 0 ? port : 443, i, timeoutMs, ct);
                if (!sample.Success && i == 1)
                {
                    var icmpFallback = await ProbeIcmpOnceAsync(resolvedIp, i, timeoutMs, ct);
                    if (icmpFallback.Success)
                    {
                        activeMethod = ProbeMethod.IcmpEcho;
                        sample = icmpFallback;
                    }
                }
            }

            samples.Add(sample);
            progress?.Report(sample);

            if (i < count && intervalMs > 0)
            {
                await Task.Delay(intervalMs, ct);
            }
        }

        var rtts = samples.Where(s => s.Success && s.RoundTripMs.HasValue).Select(s => s.RoundTripMs!.Value).ToList();
        var summary = new LatencySummary
        {
            Target = host,
            ProbeMethod = rtts.Count > 0 ? activeMethod : ProbeMethod.Unreachable,
            Sent = samples.Count,
            Received = rtts.Count,
            Samples = samples
        };

        if (rtts.Count > 0)
        {
            summary.MinMs = Math.Round(rtts.Min(), 2);
            summary.MaxMs = Math.Round(rtts.Max(), 2);
            summary.AverageMs = Math.Round(rtts.Average(), 2);
            summary.MedianMs = ServerScoringEngine.CalculateMedian(rtts);
            summary.JitterMs = ServerScoringEngine.CalculateJitter(rtts);
            summary.Note = activeMethod == ProbeMethod.TcpConnect
                ? $"Measured via TCP connect to port {port} (ICMP filtered or TCP protocol)."
                : "Measured via ICMP echo.";
        }
        else
        {
            summary.Note = "Endpoint did not respond to ICMP or TCP probes (offline, firewalled, or UDP-only endpoint blocking ICMP).";
        }

        return summary;
    }

    private static async Task<LatencySample> ProbeIcmpOnceAsync(IPAddress ip, int seq, int timeoutMs, CancellationToken ct)
    {
        using var ping = new Ping();
        try
        {
            var sw = Stopwatch.StartNew();
            var reply = await ping.SendPingAsync(ip, timeoutMs).WaitAsync(ct);
            sw.Stop();

            if (reply.Status == IPStatus.Success)
            {
                double rtt = reply.RoundtripTime > 0 ? reply.RoundtripTime : Math.Round(sw.Elapsed.TotalMilliseconds, 2);
                return new LatencySample
                {
                    Sequence = seq,
                    Success = true,
                    RoundTripMs = rtt,
                    Method = ProbeMethod.IcmpEcho
                };
            }

            return new LatencySample
            {
                Sequence = seq,
                Success = false,
                Method = ProbeMethod.IcmpEcho,
                ErrorMessage = reply.Status.ToString()
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new LatencySample
            {
                Sequence = seq,
                Success = false,
                Method = ProbeMethod.IcmpEcho,
                ErrorMessage = ex.Message
            };
        }
    }

    private static async Task<LatencySample> ProbeTcpOnceAsync(IPAddress ip, int port, int seq, int timeoutMs, CancellationToken ct)
    {
        using var client = new TcpClient(ip.AddressFamily);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        var sw = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(ip, port, timeoutCts.Token);
            sw.Stop();
            return new LatencySample
            {
                Sequence = seq,
                Success = true,
                RoundTripMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Method = ProbeMethod.TcpConnect
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            return new LatencySample
            {
                Sequence = seq,
                Success = false,
                Method = ProbeMethod.TcpConnect,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<IReadOnlyList<TracerouteHop>> RunTracerouteAsync(
        string host,
        int maxHops = 24,
        int timeoutMs = 2000,
        IProgress<TracerouteHop>? progress = null,
        CancellationToken ct = default)
    {
        var hops = new List<TracerouteHop>();
        if (string.IsNullOrWhiteSpace(host))
            return hops;

        IPAddress? targetIp;
        if (!IPAddress.TryParse(host, out targetIp))
        {
            var ips = await Dns.GetHostAddressesAsync(host, ct);
            targetIp = ips.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? ips.FirstOrDefault();
        }

        if (targetIp is null)
            return hops;

        byte[] buffer = Encoding.ASCII.GetBytes("GamingVpnOptimizerTrace012345678");

        for (int ttl = 1; ttl <= Math.Clamp(maxHops, 1, 40); ttl++)
        {
            ct.ThrowIfCancellationRequested();
            using var ping = new Ping();
            var options = new PingOptions(ttl, true);
            var sw = Stopwatch.StartNew();
            PingReply reply;

            try
            {
                reply = await ping.SendPingAsync(targetIp, timeoutMs, buffer, options).WaitAsync(ct);
                sw.Stop();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var errHop = new TracerouteHop { HopNumber = ttl, Address = "*", Status = ex.Message };
                hops.Add(errHop);
                progress?.Report(errHop);
                continue;
            }

            string addr = reply.Address?.ToString() ?? "*";
            string? resolvedHost = null;
            if (reply.Address is not null && !reply.Address.Equals(IPAddress.Any))
            {
                try
                {
                    using var dnsCts = new CancellationTokenSource(400);
                    var entry = await Dns.GetHostEntryAsync(reply.Address.ToString(), dnsCts.Token);
                    resolvedHost = entry.HostName;
                }
                catch
                {
                    // Reverse DNS optional
                }
            }

            var hop = new TracerouteHop
            {
                HopNumber = ttl,
                Address = reply.Status is IPStatus.Success or IPStatus.TtlExpired ? addr : "*",
                Hostname = resolvedHost,
                RoundTripMs = reply.Status is IPStatus.Success or IPStatus.TtlExpired
                    ? (reply.RoundtripTime > 0 ? reply.RoundtripTime : Math.Round(sw.Elapsed.TotalMilliseconds, 2))
                    : null,
                Status = reply.Status.ToString()
            };

            hops.Add(hop);
            progress?.Report(hop);

            if (reply.Status == IPStatus.Success)
                break;
        }

        return hops;
    }

    public async Task<DnsResolutionResult> TestDnsResolutionAsync(
        string hostname,
        string? customDnsServerIp = null,
        int timeoutMs = 3000,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (string.IsNullOrWhiteSpace(customDnsServerIp))
            {
                var ips = await Dns.GetHostAddressesAsync(hostname, ct);
                sw.Stop();
                return new DnsResolutionResult
                {
                    Hostname = hostname,
                    ResolverUsed = "System DNS",
                    Success = ips.Length > 0,
                    ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                    ResolvedAddresses = ips.Select(i => i.ToString()).Distinct().ToList()
                };
            }

            // Send real UDP DNS A-record query directly to specified resolver IP
            var resolved = await QueryDnsUdpAsync(hostname, IPAddress.Parse(customDnsServerIp), timeoutMs, ct);
            sw.Stop();
            return new DnsResolutionResult
            {
                Hostname = hostname,
                ResolverUsed = customDnsServerIp,
                Success = resolved.Count > 0,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                ResolvedAddresses = resolved,
                ErrorMessage = resolved.Count == 0 ? "No A records returned." : null
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new DnsResolutionResult
            {
                Hostname = hostname,
                ResolverUsed = string.IsNullOrWhiteSpace(customDnsServerIp) ? "System DNS" : customDnsServerIp,
                Success = false,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                ErrorMessage = ex.Message
            };
        }
    }

    private static async Task<List<string>> QueryDnsUdpAsync(string hostname, IPAddress dnsServer, int timeoutMs, CancellationToken ct)
    {
        // Construct RFC 1035 DNS standard A-record query
        ushort txId = (ushort)Random.Shared.Next(1, 65535);
        using var ms = new MemoryStream();
        ms.WriteByte((byte)(txId >> 8));
        ms.WriteByte((byte)(txId & 0xFF));
        ms.Write(new byte[] { 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }); // RD=1, QDCOUNT=1

        foreach (string label in hostname.Trim('.').Split('.'))
        {
            byte[] labelBytes = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)labelBytes.Length);
            ms.Write(labelBytes);
        }
        ms.WriteByte(0x00); // root label
        ms.Write(new byte[] { 0x00, 0x01, 0x00, 0x01 }); // QTYPE=A, QCLASS=IN

        byte[] query = ms.ToArray();

        using var udp = new UdpClient();
        udp.Connect(dnsServer, 53);
        await udp.SendAsync(query, ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        var recv = await udp.ReceiveAsync(timeoutCts.Token);
        byte[] resp = recv.Buffer;

        var results = new List<string>();
        if (resp.Length < 12)
            return results;

        int anCount = (resp[6] << 8) | resp[7];
        int offset = 12;
        // Skip question section
        while (offset < resp.Length && resp[offset] != 0)
            offset += resp[offset] + 1;
        offset += 5; // null byte + QTYPE(2) + QCLASS(2)

        for (int i = 0; i < anCount && offset + 12 <= resp.Length; i++)
        {
            // Name pointer or labels
            if ((resp[offset] & 0xC0) == 0xC0)
                offset += 2;
            else
            {
                while (offset < resp.Length && resp[offset] != 0)
                    offset += resp[offset] + 1;
                offset++;
            }

            if (offset + 10 > resp.Length)
                break;

            int type = (resp[offset] << 8) | resp[offset + 1];
            int rdLen = (resp[offset + 8] << 8) | resp[offset + 9];
            offset += 10;

            if (type == 1 && rdLen == 4 && offset + 4 <= resp.Length)
            {
                results.Add(new IPAddress(resp.AsSpan(offset, 4)).ToString());
            }
            offset += rdLen;
        }

        return results;
    }

    public async Task<(string? PublicIpv4, string? PublicIpv6, string? GeoHint)> GetPublicIpInfoAsync(CancellationToken ct = default)
    {
        string? ipv4 = null;
        string? ipv6 = null;
        string? geo = null;

        try
        {
            string trace = await SharedHttpClient.GetStringAsync("https://1.1.1.1/cdn-cgi/trace", ct);
            var map = trace.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split('=', 2))
                .Where(p => p.Length == 2)
                .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);

            if (map.TryGetValue("ip", out var ipVal))
            {
                if (IPAddress.TryParse(ipVal, out var parsed))
                {
                    if (parsed.AddressFamily == AddressFamily.InterNetwork) ipv4 = ipVal;
                    else ipv6 = ipVal;
                }
            }
            if (map.TryGetValue("loc", out var loc))
            {
                geo = map.TryGetValue("colo", out var colo) ? $"{loc} (Edge: {colo})" : loc;
            }
        }
        catch
        {
            // Fallback below
        }

        if (ipv4 is null)
        {
            try
            {
                string json = await SharedHttpClient.GetStringAsync("https://api.ipify.org?format=json", ct);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("ip", out var prop))
                    ipv4 = prop.GetString();
            }
            catch { }
        }

        if (ipv6 is null)
        {
            try
            {
                using var v6Cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                v6Cts.CancelAfter(3000);
                string json = await SharedHttpClient.GetStringAsync("https://api6.ipify.org?format=json", v6Cts.Token);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("ip", out var prop))
                {
                    string? candidate = prop.GetString();
                    if (IPAddress.TryParse(candidate, out var addr) && addr.AddressFamily == AddressFamily.InterNetworkV6)
                        ipv6 = candidate;
                }
            }
            catch { }
        }

        return (ipv4, ipv6, geo);
    }

    public async Task<DnsLeakReport> RunDnsAndLeakTestAsync(
        bool isVpnConnected,
        string? expectedVpnExitIp,
        CancellationToken ct = default)
    {
        var (ipv4, ipv6, geo) = await GetPublicIpInfoAsync(ct);
        var adapters = GetNetworkAdapters();
        var activeAdapters = adapters.Where(a => a.OperationalStatus.Equals("Up", StringComparison.OrdinalIgnoreCase)).ToList();
        var vpnAdapters = activeAdapters.Where(a => a.IsVpnTunnel).ToList();
        var nonVpnDns = activeAdapters.Where(a => !a.IsVpnTunnel).SelectMany(a => a.DnsServers).Distinct().ToList();
        var allDns = activeAdapters.SelectMany(a => a.DnsServers).Distinct().ToList();

        var warnings = new List<string>();
        bool routedThroughVpn = isVpnConnected && (vpnAdapters.Count > 0 || (!string.IsNullOrWhiteSpace(expectedVpnExitIp) && string.Equals(ipv4, expectedVpnExitIp, StringComparison.OrdinalIgnoreCase)));
        bool dnsLeak = false;
        bool ipv6Leak = false;

        if (isVpnConnected)
        {
            if (vpnAdapters.Count == 0)
            {
                warnings.Add("VPN is marked connected, but no active VPN tunnel adapter was detected on Windows.");
                routedThroughVpn = false;
            }
            if (!string.IsNullOrWhiteSpace(expectedVpnExitIp) && !string.IsNullOrWhiteSpace(ipv4) &&
                !string.Equals(ipv4, expectedVpnExitIp, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Public IPv4 ({ipv4}) differs from configured VPN endpoint ({expectedVpnExitIp}). Verify multi-hop exit IP or routing.");
            }
            if (nonVpnDns.Any(d => d.StartsWith("192.168.") || d.StartsWith("10.") || d.StartsWith("172.")))
            {
                dnsLeak = true;
                warnings.Add("Local router/ISP DNS server is still bound on a non-VPN interface. Potential DNS leak if Windows Smart Multi-Homed Name Resolution is active.");
            }
            if (!string.IsNullOrWhiteSpace(ipv6) && vpnAdapters.All(a => !a.IpAddresses.Any(ip => ip.Contains(':'))))
            {
                ipv6Leak = true;
                warnings.Add($"Public IPv6 address ({ipv6}) is reachable while the VPN tunnel appears IPv4-only. Potential IPv6 leak detected.");
            }
        }
        else
        {
            warnings.Add("VPN is currently disconnected. Traffic is using your direct ISP connection.");
        }

        return new DnsLeakReport
        {
            CheckedAtUtc = DateTimeOffset.UtcNow,
            PublicIpv4 = ipv4,
            PublicIpv6 = ipv6,
            ExpectedVpnExitIp = expectedVpnExitIp,
            GeoLocationHint = geo,
            IsVpnConnected = isVpnConnected,
            IsRoutedThroughVpn = routedThroughVpn,
            PotentialDnsLeakDetected = dnsLeak,
            PotentialIpv6LeakDetected = ipv6Leak,
            ActiveSystemDnsServers = allDns,
            Warnings = warnings,
            Summary = warnings.Count == 0
                ? "Protected: Traffic and DNS configuration look consistent with active VPN tunnel."
                : string.Join(" ", warnings)
        };
    }

    public async Task<StabilityTestResult> RunStabilityTestAsync(
        string targetHost,
        int port,
        string? serverId,
        string? serverName,
        int durationSeconds,
        int intervalMs = 1000,
        IProgress<StabilityTestPoint>? progress = null,
        CancellationToken ct = default)
    {
        durationSeconds = Math.Clamp(durationSeconds, 5, 1800);
        intervalMs = Math.Clamp(intervalMs, 250, 5000);

        var started = DateTimeOffset.UtcNow;
        var deadline = started.AddSeconds(durationSeconds);
        var points = new List<StabilityTestPoint>();
        int disconnectionEvents = 0;
        var reconnectDurations = new List<double>();
        DateTimeOffset? outageStart = null;

        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var probe = await ProbeLatencyAsync(targetHost, port, null, count: 1, timeoutMs: 1200, intervalMs: 0, ct: ct);
            bool dropped = probe.Received == 0;
            double? rtt = probe.MedianMs;
            var now = DateTimeOffset.UtcNow;

            if (dropped)
            {
                if (outageStart is null)
                {
                    outageStart = now;
                    disconnectionEvents++;
                }
            }
            else if (outageStart is not null)
            {
                reconnectDurations.Add((now - outageStart.Value).TotalSeconds);
                outageStart = null;
            }

            var pt = new StabilityTestPoint
            {
                TimestampUtc = now,
                PingMs = rtt,
                Dropped = dropped
            };
            points.Add(pt);
            progress?.Report(pt);

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(intervalMs, remaining.TotalMilliseconds)), ct);
            }
        }

        var completed = DateTimeOffset.UtcNow;
        var rtts = points.Where(p => !p.Dropped && p.PingMs.HasValue).Select(p => p.PingMs!.Value).ToList();
        int lost = points.Count(p => p.Dropped);
        double lossPct = points.Count == 0 ? 100.0 : (double)lost / points.Count * 100.0;
        double jitter = ServerScoringEngine.CalculateJitter(rtts);
        double stdDev = ServerScoringEngine.CalculateStdDev(rtts);

        double stabilityScore = rtts.Count == 0
            ? 0.0
            : Math.Clamp(100.0 - (lossPct * 4.5) - (jitter * 1.2) - (disconnectionEvents * 8.0), 0.0, 100.0);

        return new StabilityTestResult
        {
            Target = targetHost,
            ServerId = serverId,
            ServerName = serverName,
            StartedUtc = started,
            CompletedUtc = completed,
            DurationSeconds = (int)Math.Max(1, (completed - started).TotalSeconds),
            TotalProbes = points.Count,
            LostProbes = lost,
            AveragePingMs = rtts.Count > 0 ? Math.Round(rtts.Average(), 2) : null,
            PingFluctuationStdDevMs = rtts.Count > 0 ? stdDev : null,
            JitterMs = rtts.Count > 0 ? jitter : null,
            DisconnectionEvents = disconnectionEvents,
            AverageReconnectionSeconds = reconnectDurations.Count > 0 ? Math.Round(reconnectDurations.Average(), 2) : null,
            StabilityScorePercent = Math.Round(stabilityScore, 1),
            Timeline = points
        };
    }

    public IReadOnlyList<NetworkAdapterInfo> GetNetworkAdapters()
    {
        var list = new List<NetworkAdapterInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var ipProps = ni.GetIPProperties();
            string descLower = (ni.Description + " " + ni.Name).ToLowerInvariant();
            bool isVpn = descLower.Contains("wireguard") ||
                         descLower.Contains("wintun") ||
                         descLower.Contains("tap-windows") ||
                         descLower.Contains("openvpn") ||
                         descLower.Contains("vpn") ||
                         ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel;

            list.Add(new NetworkAdapterInfo
            {
                Id = ni.Id,
                Name = ni.Name,
                Description = ni.Description,
                InterfaceType = ni.NetworkInterfaceType.ToString(),
                OperationalStatus = ni.OperationalStatus.ToString(),
                SpeedMbps = ni.Speed > 0 ? ni.Speed / 1_000_000 : 0,
                MacAddress = ni.GetPhysicalAddress().ToString(),
                IpAddresses = ipProps.UnicastAddresses.Select(u => u.Address.ToString()).ToList(),
                Gateways = ipProps.GatewayAddresses.Select(g => g.Address.ToString()).ToList(),
                DnsServers = ipProps.DnsAddresses.Select(d => d.ToString()).ToList(),
                IsVpnTunnel = isVpn
            });
        }
        return list;
    }
}

