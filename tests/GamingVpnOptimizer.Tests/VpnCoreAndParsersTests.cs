using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.VpnCore;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class VpnCoreAndParsersTests
{
    [Fact]
    public void WireGuardParser_ValidConfig_ExtractsEndpointAndPort()
    {
        string conf = """
            [Interface]
            PrivateKey = EXAMPLE_TEST_KEY_NOT_REAL_000000000000000000=
            Address = 10.66.0.2/32
            DNS = 1.1.1.1

            [Peer]
            PublicKey = EXAMPLE_PEER_PUB_NOT_REAL_000000000000000000=
            Endpoint = sg1.example-vpn.invalid:51820
            AllowedIPs = 0.0.0.0/0, ::/0
            """;

        var parsed = WireGuardConfigParser.Parse(conf);
        Assert.True(parsed.IsValid);
        Assert.Equal("sg1.example-vpn.invalid", parsed.EndpointHost);
        Assert.Equal(51820, parsed.EndpointPort);
    }

    [Fact]
    public void WireGuardParser_Ipv6Endpoint_ParsesCorrectly()
    {
        string conf = """
            [Interface]
            PrivateKey = TESTKEY
            [Peer]
            PublicKey = PUBKEY
            Endpoint = [2001:db8::1]:51821
            """;

        var parsed = WireGuardConfigParser.Parse(conf);
        Assert.True(parsed.IsValid);
        Assert.Equal("2001:db8::1", parsed.EndpointHost);
        Assert.Equal(51821, parsed.EndpointPort);
    }

    [Fact]
    public void WireGuardParser_MissingPrivateKey_ReturnsInvalid()
    {
        string conf = """
            [Interface]
            Address = 10.0.0.2/32
            [Peer]
            PublicKey = PUB
            Endpoint = 1.2.3.4:51820
            """;

        var parsed = WireGuardConfigParser.Parse(conf);
        Assert.False(parsed.IsValid);
        Assert.Contains("PrivateKey", parsed.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WireGuardParser_ApplyRuntimeOverrides_UpdatesDnsAndAllowedIps()
    {
        string conf = """
            [Interface]
            PrivateKey = TESTKEY
            DNS = 8.8.8.8

            [Peer]
            PublicKey = PUBKEY
            Endpoint = 1.2.3.4:51820
            AllowedIPs = 0.0.0.0/0
            """;

        var settings = new AppSettings
        {
            CustomDnsPrimary = "1.1.1.1",
            CustomDnsSecondary = "1.0.0.1",
            SplitTunneling = new SplitTunnelConfig
            {
                EnableWireGuardSubnetSplit = true,
                IncludedCidrs = "128.116.0.0/16"
            }
        };

        string updated = WireGuardConfigParser.ApplyRuntimeOverrides(conf, settings);
        Assert.Contains("DNS = 1.1.1.1, 1.0.0.1", updated);
        Assert.Contains("AllowedIPs = 128.116.0.0/16", updated);
    }

    [Fact]
    public void OpenVpnParser_ValidUdpAndAuth_ParsesCorrectly()
    {
        string ovpn = """
            client
            dev tun
            proto udp
            remote hk1.example-vpn.invalid 1194
            auth-user-pass
            """;

        var parsed = OpenVpnConfigParser.Parse(ovpn);
        Assert.True(parsed.IsValid);
        Assert.Equal("hk1.example-vpn.invalid", parsed.EndpointHost);
        Assert.Equal(1194, parsed.EndpointPort);
        Assert.Equal(VpnProtocol.OpenVpnUdp, parsed.Protocol);
        Assert.True(parsed.RequiresAuthUserPass);
    }

    [Fact]
    public void OpenVpnParser_MissingRemote_ReturnsInvalid()
    {
        var parsed = OpenVpnConfigParser.Parse("client\ndev tun\nproto tcp\n");
        Assert.False(parsed.IsValid);
    }

    [Fact]
    public async Task VpnConnectionManager_AutoLowestPing_PicksLowestAndFallsBackOnFailure()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            await db.InitializeSchemaAsync();
            var serverRepo = new SqliteServerRepository(db);
            var historyRepo = new SqliteSessionHistoryRepository(db);
            var settingsStore = new JsonSettingsStore(paths);
            var secretStore = new InMemorySecretStore();

            var srvSlow = new VpnServer { Id = "SRV1", Name = "Tokyo-1", CountryCode = "JP", Country = "Japan", City = "Tokyo", Protocol = VpnProtocol.WireGuard, EndpointAddress = "10.0.0.1", EndpointPort = 51820, ConfigSecretKey = "k1" };
            var srvFastFails = new VpnServer { Id = "SRV2", Name = "Singapore-1", CountryCode = "SG", Country = "Singapore", City = "Singapore", Protocol = VpnProtocol.WireGuard, EndpointAddress = "10.0.0.2", EndpointPort = 51820, ConfigSecretKey = "k2" };
            var srvSecondBest = new VpnServer { Id = "SRV3", Name = "HongKong-1", CountryCode = "HK", Country = "Hong Kong", City = "Hong Kong", Protocol = VpnProtocol.WireGuard, EndpointAddress = "10.0.0.3", EndpointPort = 51820, ConfigSecretKey = "k3" };

            secretStore.SaveSecret("k1", "[Interface]\nPrivateKey=a\n[Peer]\nPublicKey=b\nEndpoint=10.0.0.1:51820");
            secretStore.SaveSecret("k2", "[Interface]\nPrivateKey=a\n[Peer]\nPublicKey=b\nEndpoint=10.0.0.2:51820");
            secretStore.SaveSecret("k3", "[Interface]\nPrivateKey=a\n[Peer]\nPublicKey=b\nEndpoint=10.0.0.3:51820");

            await serverRepo.UpsertAsync(srvSlow);
            await serverRepo.UpsertAsync(srvFastFails);
            await serverRepo.UpsertAsync(srvSecondBest);

            var fakeDiag = new StubDiagnosticsService(new Dictionary<string, double>
            {
                ["10.0.0.1"] = 78.0, // Tokyo
                ["10.0.0.2"] = 28.0, // Singapore (lowest ping, but adapter fails it)
                ["10.0.0.3"] = 36.0  // Hong Kong (2nd lowest, succeeds on fallback!)
            });

            var selector = new SmartServerSelector(fakeDiag, serverRepo);
            var adapter = new StubWireGuardAdapter(failingServerId: "SRV2");
            var ks = new StubKillSwitch();

            using var manager = new VpnConnectionManager(serverRepo, historyRepo, secretStore, settingsStore, fakeDiag, selector, ks, new[] { adapter });

            var opts = new SmartConnectOptions { AutoSelectLowestPing = true, AutomaticFallback = true, ProbesPerServer = 3 };
            var res = await manager.ConnectSmartAsync(opts);

            Assert.True(res.Success);
            Assert.Equal("SRV3", res.SelectedServer?.Id);
            Assert.Single(res.AttemptedFailures);
            Assert.Contains("Singapore-1", res.AttemptedFailures[0]);
            Assert.Equal(ConnectionState.Connected, manager.CurrentStatus.State);

            await manager.DisconnectAsync();
            Assert.Equal(ConnectionState.Disconnected, manager.CurrentStatus.State);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task VpnConnectionManager_ManualMode_HonorsSelectedServerOnly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            await db.InitializeSchemaAsync();
            var serverRepo = new SqliteServerRepository(db);
            var historyRepo = new SqliteSessionHistoryRepository(db);
            var settingsStore = new JsonSettingsStore(paths);
            var secretStore = new InMemorySecretStore();

            var srvFast = new VpnServer { Id = "FAST", Name = "SG-Fast", CountryCode = "SG", Country = "Singapore", City = "Singapore", Protocol = VpnProtocol.WireGuard, EndpointAddress = "10.0.0.10", EndpointPort = 51820, ConfigSecretKey = "kf" };
            var srvManual = new VpnServer { Id = "MAN", Name = "JP-Manual", CountryCode = "JP", Country = "Japan", City = "Tokyo", Protocol = VpnProtocol.WireGuard, EndpointAddress = "10.0.0.20", EndpointPort = 51820, ConfigSecretKey = "km" };

            secretStore.SaveSecret("kf", "[Interface]\nPrivateKey=a\n[Peer]\nPublicKey=b\nEndpoint=10.0.0.10:51820");
            secretStore.SaveSecret("km", "[Interface]\nPrivateKey=a\n[Peer]\nPublicKey=b\nEndpoint=10.0.0.20:51820");
            await serverRepo.UpsertAsync(srvFast);
            await serverRepo.UpsertAsync(srvManual);

            var fakeDiag = new StubDiagnosticsService(new Dictionary<string, double> { ["10.0.0.10"] = 22.0, ["10.0.0.20"] = 85.0 });
            var selector = new SmartServerSelector(fakeDiag, serverRepo);
            var adapter = new StubWireGuardAdapter(null);
            using var manager = new VpnConnectionManager(serverRepo, historyRepo, secretStore, settingsStore, fakeDiag, selector, new StubKillSwitch(), new[] { adapter });

            var opts = new SmartConnectOptions
            {
                AutoSelectLowestPing = false,
                SelectionMode = ServerSelectionMode.Manual,
                ManualSelectedServerId = "MAN"
            };
            var res = await manager.ConnectSmartAsync(opts);

            Assert.True(res.Success);
            Assert.Equal("MAN", res.SelectedServer?.Id);
            await manager.DisconnectAsync();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task VpnConnectionManager_ConcurrentConnectCalls_AreSerializedSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_conc_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            await db.InitializeSchemaAsync();
            var serverRepo = new SqliteServerRepository(db);
            var historyRepo = new SqliteSessionHistoryRepository(db);
            var settingsStore = new JsonSettingsStore(paths);
            var secretStore = new InMemorySecretStore();

            var srv = new VpnServer { Id = "S1", Name = "SG-1", CountryCode = "SG", Country = "Singapore", City = "Singapore", Protocol = VpnProtocol.WireGuard, EndpointAddress = "10.0.0.5", EndpointPort = 51820, ConfigSecretKey = "ks1" };
            secretStore.SaveSecret("ks1", "[Interface]\nPrivateKey=a\n[Peer]\nPublicKey=b\nEndpoint=10.0.0.5:51820");
            await serverRepo.UpsertAsync(srv);

            var fakeDiag = new StubDiagnosticsService(new Dictionary<string, double> { ["10.0.0.5"] = 25.0 });
            var selector = new SmartServerSelector(fakeDiag, serverRepo);
            var adapter = new StubWireGuardAdapter(null);
            using var manager = new VpnConnectionManager(serverRepo, historyRepo, secretStore, settingsStore, fakeDiag, selector, new StubKillSwitch(), new[] { adapter });

            var t1 = manager.ConnectSmartAsync(new SmartConnectOptions());
            var t2 = manager.ConnectSmartAsync(new SmartConnectOptions());
            var results = await Task.WhenAll(t1, t2);

            Assert.All(results, r => Assert.True(r.Success));
            Assert.Equal(ConnectionState.Connected, manager.CurrentStatus.State);
            await manager.DisconnectAsync();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _d = new();
        public void SaveSecret(string key, string val) => _d[key] = val;
        public string? GetSecret(string key) => _d.TryGetValue(key, out var v) ? v : null;
        public void DeleteSecret(string key) => _d.Remove(key);
        public bool ContainsSecret(string key) => _d.ContainsKey(key);
    }

    private sealed class StubKillSwitch : IKillSwitchService
    {
        public bool IsActive { get; private set; }
        public Task<(bool Success, string Message)> EnableAsync(string ip, int port, CancellationToken ct = default) { IsActive = true; return Task.FromResult((true, "OK")); }
        public Task<(bool Success, string Message)> DisableAsync(CancellationToken ct = default) { IsActive = false; return Task.FromResult((true, "OK")); }
    }

    private sealed class StubWireGuardAdapter : IVpnProtocolAdapter
    {
        private readonly string? _failId;
        private bool _connected;
        public StubWireGuardAdapter(string? failingServerId) => _failId = failingServerId;
        public VpnProtocol Protocol => VpnProtocol.WireGuard;
        public string ProtocolDisplayName => "WireGuard (Test)";
        public bool IsEngineInstalled(AppSettings s, out string? p, out string g) { p = "test"; g = "ok"; return true; }
        public (bool IsValid, string? EndpointHost, int EndpointPort, string? ErrorMessage) ValidateAndParseConfig(string rawConfig) => (true, "10.0.0.1", 51820, null);
        public Task<(bool Success, string? TunnelIp, string? ErrorMessage)> ConnectAsync(VpnServer srv, string cfg, string? auth, AppSettings s, CancellationToken ct = default)
        {
            if (srv.Id == _failId) return Task.FromResult<(bool, string?, string?)>((false, null, "Simulated handshake failure"));
            _connected = true;
            return Task.FromResult<(bool, string?, string?)>((true, "10.66.0.2", null));
        }
        public Task DisconnectAsync(CancellationToken ct = default) { _connected = false; return Task.CompletedTask; }
        public Task<(bool IsAlive, long BytesReceived, long BytesSent, string? TunnelIp)> QueryStatusAsync(CancellationToken ct = default) => Task.FromResult((_connected, 1024L, 512L, _connected ? "10.66.0.2" : null));
    }

    private sealed class StubDiagnosticsService : INetworkDiagnosticsService
    {
        private readonly Dictionary<string, double> _latencies;
        public StubDiagnosticsService(Dictionary<string, double> latencies) => _latencies = latencies;

        public Task<LatencySummary> ProbeLatencyAsync(string host, int port, VpnProtocol? protocolHint = null, int count = 4, int timeoutMs = 1500, int intervalMs = 150, IProgress<LatencySample>? progress = null, CancellationToken ct = default)
        {
            if (_latencies.TryGetValue(host, out double ms))
            {
                return Task.FromResult(new LatencySummary
                {
                    Target = host,
                    ProbeMethod = ProbeMethod.IcmpEcho,
                    Sent = count,
                    Received = count,
                    MinMs = ms - 1,
                    MaxMs = ms + 1,
                    AverageMs = ms,
                    MedianMs = ms,
                    JitterMs = 1.5
                });
            }
            return Task.FromResult(new LatencySummary { Target = host, ProbeMethod = ProbeMethod.Unreachable, Sent = count, Received = 0 });
        }

        public Task<IReadOnlyList<TracerouteHop>> RunTracerouteAsync(string host, int maxHops = 24, int timeoutMs = 2000, IProgress<TracerouteHop>? progress = null, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TracerouteHop>>(Array.Empty<TracerouteHop>());
        public Task<DnsResolutionResult> TestDnsResolutionAsync(string hostname, string? customDnsServerIp = null, int timeoutMs = 3000, CancellationToken ct = default) => Task.FromResult(new DnsResolutionResult { Hostname = hostname, Success = true });
        public Task<DnsLeakReport> RunDnsAndLeakTestAsync(bool isVpnConnected, string? expectedVpnExitIp, CancellationToken ct = default) => Task.FromResult(new DnsLeakReport { IsVpnConnected = isVpnConnected, IsRoutedThroughVpn = isVpnConnected, PublicIpv4 = "198.51.100.10", Summary = "OK" });
        public Task<StabilityTestResult> RunStabilityTestAsync(string targetHost, int port, string? serverId, string? serverName, int durationSeconds, int intervalMs = 1000, IProgress<StabilityTestPoint>? progress = null, CancellationToken ct = default) => Task.FromResult(new StabilityTestResult());
        public Task<(string? PublicIpv4, string? PublicIpv6, string? GeoHint)> GetPublicIpInfoAsync(CancellationToken ct = default) => Task.FromResult<(string?, string?, string?)>(("198.51.100.10", null, "HK"));
        public IReadOnlyList<NetworkAdapterInfo> GetNetworkAdapters() => Array.Empty<NetworkAdapterInfo>();
    }
}
