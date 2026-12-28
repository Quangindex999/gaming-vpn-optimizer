using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;
using GamingVpnOptimizer.Network;
using GamingVpnOptimizer.Security;
using GamingVpnOptimizer.VpnCore;
using Xunit;

namespace GamingVpnOptimizer.Tests;

public sealed class ProviderAndWireGuardTests
{
    private const string SampleProtonSgWg = """
        [Interface]
        # Key for SG-FREE#24
        # Bouncing = 4
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Address = 10.2.0.2/32
        DNS = 10.2.0.1

        [Peer]
        # SG-FREE#24
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        AllowedIPs = 0.0.0.0/0
        Endpoint = 185.159.157.24:51820
        """;

    private const string SampleProtonJpWg = """
        [Interface]
        # Key for JP-FREE#3
        PrivateKey = CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC=
        Address = 10.2.0.2/32
        DNS = 10.2.0.1

        [Peer]
        PublicKey = DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD=
        AllowedIPs = 0.0.0.0/0
        Endpoint = 185.159.158.10:51820
        """;

    private const string SampleOpenVpn = """
        client
        dev tun
        proto udp
        remote sg-free-14.protonvpn.net 1194
        resolv-retry infinite
        nobind
        auth-user-pass
        """;

    private sealed class StubDiagnostics : INetworkDiagnosticsService
    {
        private readonly Dictionary<string, double> _latencies;
        public StubDiagnostics(Dictionary<string, double>? latencies = null) => _latencies = latencies ?? new();

        public Task<LatencySummary> ProbeLatencyAsync(string host, int port, VpnProtocol? protocolHint = null, int count = 4, int timeoutMs = 1500, int intervalMs = 150, IProgress<LatencySample>? progress = null, CancellationToken ct = default)
        {
            double ms = _latencies.TryGetValue(host, out double v) ? v : 32.0;
            return Task.FromResult(new LatencySummary
            {
                Sent = count,
                Received = count,
                AverageMs = ms,
                MedianMs = ms,
                MinMs = ms - 1,
                MaxMs = ms + 1,
                JitterMs = 1.2,
                ProbeMethod = ProbeMethod.TcpConnect
            });
        }

        public Task<IReadOnlyList<TracerouteHop>> RunTracerouteAsync(string host, int maxHops = 24, int timeoutMs = 2000, IProgress<TracerouteHop>? progress = null, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TracerouteHop>>(Array.Empty<TracerouteHop>());
        public Task<DnsResolutionResult> TestDnsResolutionAsync(string hostname, string? customDnsServerIp = null, int timeoutMs = 3000, CancellationToken ct = default) => Task.FromResult(new DnsResolutionResult());
        public Task<DnsLeakReport> RunDnsAndLeakTestAsync(bool isVpnConnected, string? expectedVpnExitIp, CancellationToken ct = default) => Task.FromResult(new DnsLeakReport());
        public Task<StabilityTestResult> RunStabilityTestAsync(string targetHost, int port, string? serverId, string? serverName, int durationSeconds, int intervalMs = 1000, IProgress<StabilityTestPoint>? progress = null, CancellationToken ct = default) => Task.FromResult(new StabilityTestResult());
        public Task<(string? PublicIpv4, string? PublicIpv6, string? GeoHint)> GetPublicIpInfoAsync(CancellationToken ct = default) => Task.FromResult<(string?, string?, string?)>(("1.2.3.4", null, "SG"));
        public IReadOnlyList<NetworkAdapterInfo> GetNetworkAdapters() => Array.Empty<NetworkAdapterInfo>();
    }

    private sealed class StubFailingFirstWireGuardAdapter : IVpnProtocolAdapter
    {
        private readonly string _failEndpoint;
        public List<string> AttemptedEndpoints { get; } = new();

        public StubFailingFirstWireGuardAdapter(string failEndpoint) => _failEndpoint = failEndpoint;
        public VpnProtocol Protocol => VpnProtocol.WireGuard;
        public string ProtocolDisplayName => "WireGuard";
        public bool IsEngineInstalled(AppSettings settings, out string? detectedPath, out string guidanceMessage) { detectedPath = "wg.exe"; guidanceMessage = "OK"; return true; }
        public (bool IsValid, string? EndpointHost, int EndpointPort, string? ErrorMessage) ValidateAndParseConfig(string rawConfig) => (true, "1.1.1.1", 51820, null);
        public Task<(bool Success, string? TunnelIp, string? ErrorMessage)> ConnectAsync(VpnServer server, string decryptedConfig, string? decryptedAuth, AppSettings settings, CancellationToken ct = default)
        {
            AttemptedEndpoints.Add(server.EndpointAddress);
            if (server.EndpointAddress == _failEndpoint)
                return Task.FromResult<(bool, string?, string?)>((false, null, "Simulated tunnel failure"));
            return Task.FromResult<(bool, string?, string?)>((true, "10.2.0.2", null));
        }
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<(bool IsAlive, long BytesReceived, long BytesSent, string? TunnelIp)> QueryStatusAsync(CancellationToken ct = default) => Task.FromResult<(bool, long, long, string?)>((true, 1024, 512, "10.2.0.2"));
    }

    private sealed class NoOpKillSwitch : IKillSwitchService
    {
        public bool IsActive => false;
        public Task<(bool Success, string Message)> EnableAsync(string allowedEndpointIp, int allowedPort, CancellationToken ct = default) => Task.FromResult((true, "OK"));
        public Task<(bool Success, string Message)> DisableAsync(CancellationToken ct = default) => Task.FromResult((true, "OK"));
    }

    [Fact]
    public async Task ConfigImportManager_HandlesWireGuard_OpenVpn_Duplicates_Invalid_Missing_AndSecretIsolation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_imp_" + Guid.NewGuid().ToString("N"));
        string dlDir = Path.Combine(tempDir, "downloads");
        Directory.CreateDirectory(dlDir);

        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            var repo = new SqliteServerRepository(db);
            await repo.InitializeAsync();
            var secretStore = new WindowsCredentialSecretStore(paths.VaultDirectory);
            using var mgr = new ConfigurationImportManager(repo, secretStore, new StubDiagnostics());

            // 1. New Proton WireGuard import
            string sgFile = Path.Combine(dlDir, "wg-SG-FREE-24.conf");
            await File.WriteAllTextAsync(sgFile, SampleProtonSgWg);

            var preview = await mgr.InspectFileAsync(sgFile);
            Assert.True(preview.IsValid);
            Assert.Equal("Proton VPN", preview.DetectedProviderName);
            Assert.Equal("SG", preview.InferredCountryCode);
            Assert.Equal("Singapore", preview.InferredCountry);
            Assert.Equal(string.Empty, preview.InferredCity); // Never fabricates city!
            Assert.Equal("185.159.157.24", preview.EndpointAddress);
            Assert.Equal(51820, preview.EndpointPort);
            Assert.Equal("10.2.0.1", preview.DnsServers);
            // Secret isolation: PrivateKey must NEVER appear in PreviewSummary or metadata
            Assert.DoesNotContain("AAAAAAAAAAA", preview.PreviewSummary);
            Assert.DoesNotContain("AAAAAAAAAAA", preview.MetadataNote);

            var imp1 = await mgr.ImportCandidateAsync(preview, allowReplaceDuplicate: false, runConnectivityCheck: true);
            Assert.Equal(ConfigImportOutcome.Imported, imp1.Outcome);
            Assert.NotNull(imp1.Server);
            Assert.True(File.Exists(sgFile)); // Original download is NEVER deleted!

            // 2. Duplicate detection (refuses silent overwrite!)
            var dupPreview = await mgr.InspectFileAsync(sgFile);
            Assert.True(dupPreview.IsDuplicate);
            var dupRes = await mgr.ImportCandidateAsync(dupPreview, allowReplaceDuplicate: false, runConnectivityCheck: false);
            Assert.Equal(ConfigImportOutcome.SkippedDuplicate, dupRes.Outcome);

            // 3. New OpenVPN import
            string ovpnFile = Path.Combine(dlDir, "sg-free-14.protonvpn.udp.ovpn");
            await File.WriteAllTextAsync(ovpnFile, SampleOpenVpn);
            var ovpnPreview = await mgr.InspectFileAsync(ovpnFile);
            Assert.True(ovpnPreview.IsValid);
            Assert.Equal(VpnProtocol.OpenVpnUdp, ovpnPreview.DetectedProtocol);
            Assert.True(ovpnPreview.RequiresAuthUserPass);
            var imp2 = await mgr.ImportCandidateAsync(ovpnPreview, allowReplaceDuplicate: false, runConnectivityCheck: true);
            Assert.Equal(ConfigImportOutcome.Imported, imp2.Outcome);

            // 4. Invalid configuration rejected cleanly
            string badFile = Path.Combine(dlDir, "broken.conf");
            await File.WriteAllTextAsync(badFile, "[Interface]\nAddress = 10.0.0.2/32\n");
            var badPreview = await mgr.InspectFileAsync(badFile);
            Assert.False(badPreview.IsValid);
            var badRes = await mgr.ImportCandidateAsync(badPreview);
            Assert.Equal(ConfigImportOutcome.Invalid, badRes.Outcome);

            // 5. Missing file handled gracefully
            var missingRes = await mgr.ImportCandidateAsync(new ParsedConfigCandidate { SourceFilePath = Path.Combine(dlDir, "does-not-exist.conf") });
            Assert.Equal(ConfigImportOutcome.MissingFile, missingRes.Outcome);

            // 6. Replacement preserves server ID & favorite status
            imp1.Server!.IsFavorite = true;
            await repo.SetFavoriteAsync(imp1.Server.Id, true);
            string jpFile = Path.Combine(dlDir, "wg-JP-FREE-3.conf");
            await File.WriteAllTextAsync(jpFile, SampleProtonJpWg);
            var repRes = await mgr.ReplaceServerConfigAsync(imp1.Server, jpFile);
            Assert.Equal(ConfigImportOutcome.Replaced, repRes.Outcome);
            var reloadedSrv = await repo.GetByIdAsync(imp1.Server.Id);
            Assert.NotNull(reloadedSrv);
            Assert.Equal("185.159.158.10", reloadedSrv!.EndpointAddress);
            Assert.True(reloadedSrv.IsFavorite);

            // 7. Missing vault secret detected by ValidateAllStoredServersAsync
            secretStore.DeleteSecret(reloadedSrv.ConfigSecretKey!);
            var validations = await mgr.ValidateAllStoredServersAsync();
            var brokenCheck = validations.First(v => v.ServerId == reloadedSrv.Id);
            Assert.False(brokenCheck.IsValid);
            Assert.True(brokenCheck.RequiresReplacement);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ConfigImportManager_BatchImport_EncryptedBackupRestore_RestartPersistence_AndSmartConnectFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_batch_" + Guid.NewGuid().ToString("N"));
        string dlDir = Path.Combine(tempDir, "downloads");
        Directory.CreateDirectory(dlDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(dlDir, "wg-SG-FREE-24.conf"), SampleProtonSgWg);
            await File.WriteAllTextAsync(Path.Combine(dlDir, "wg-JP-FREE-3.conf"), SampleProtonJpWg);

            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            var repo = new SqliteServerRepository(db);
            await repo.InitializeAsync();
            var history = new SqliteSessionHistoryRepository(db);
            var settingsStore = new JsonSettingsStore(paths);
            var secretStore = new WindowsCredentialSecretStore(paths.VaultDirectory);
            var diag = new StubDiagnostics(new Dictionary<string, double>
            {
                ["185.159.157.24"] = 25.0, // SG faster, will simulate tunnel fail
                ["185.159.158.10"] = 55.0  // JP fallback succeeds!
            });

            using var mgr = new ConfigurationImportManager(repo, secretStore, diag);

            // 1. Batch import multiple servers
            var batch = await mgr.BatchImportFolderAsync(dlDir, allowReplaceDuplicates: false, runConnectivityCheck: true);
            Assert.Equal(2, batch.Count(r => r.Outcome == ConfigImportOutcome.Imported));

            // 2. DPAPI Encrypted Backup — verify ZERO plaintext private key in backup file!
            string backupFile = Path.Combine(tempDir, "backup.gvobackup");
            var (bakOk, exportedCount, _) = await mgr.BackupConfigurationsAsync(backupFile);
            Assert.True(bakOk);
            Assert.Equal(2, exportedCount);
            string rawBackupText = await File.ReadAllTextAsync(backupFile);
            Assert.DoesNotContain("AAAAAAAAAAA", rawBackupText);
            Assert.DoesNotContain("CCCCCCCCCCC", rawBackupText);

            // 3. Wipe DB & Vault, then Restore from encrypted backup
            foreach (var s in await repo.GetAllAsync())
            {
                if (!string.IsNullOrWhiteSpace(s.ConfigSecretKey)) secretStore.DeleteSecret(s.ConfigSecretKey);
                await repo.DeleteAsync(s.Id);
            }
            Assert.Empty(await repo.GetAllAsync());

            var (resOk, restoredCount, skipped, _) = await mgr.RestoreConfigurationsAsync(backupFile);
            Assert.True(resOk);
            Assert.Equal(2, restoredCount);
            Assert.Equal(0, skipped);

            // 4. Simulate application restart (fresh repo + fresh secretStore reading same persisted SQLite & DPAPI vault)
            var dbRestart = new SqliteDatabaseContext(paths);
            var repoRestart = new SqliteServerRepository(dbRestart);
            await repoRestart.InitializeAsync();
            var secretRestart = new WindowsCredentialSecretStore(paths.VaultDirectory);
            var afterRestart = await repoRestart.GetAllAsync();
            Assert.Equal(2, afterRestart.Count);
            Assert.All(afterRestart, s => Assert.False(string.IsNullOrWhiteSpace(secretRestart.GetSecret(s.ConfigSecretKey!))));

            // 5. Smart Connect integration & automatic fallback using imported configs!
            var selector = new SmartServerSelector(diag, repoRestart);
            var stubWg = new StubFailingFirstWireGuardAdapter(failEndpoint: "185.159.157.24");
            var vpnEngine = new VpnConnectionManager(
                repoRestart, history, secretRestart, settingsStore,
                diag, selector, new NoOpKillSwitch(), new IVpnProtocolAdapter[] { stubWg });

            var connectResult = await vpnEngine.ConnectSmartAsync(new SmartConnectOptions
            {
                AutoSelectLowestPing = true,
                AutomaticFallback = true,
                ProbesPerServer = 3
            });

            Assert.True(connectResult.Success);
            Assert.Equal(new[] { "185.159.157.24", "185.159.158.10" }, stubWg.AttemptedEndpoints);
            Assert.Equal("185.159.158.10", connectResult.SelectedServer?.EndpointAddress);
            await vpnEngine.DisconnectAsync();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ConfigImportManager_DownloadsWatcher_AutoDetectsNewlyDroppedFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_watch_" + Guid.NewGuid().ToString("N"));
        string watchDir = Path.Combine(tempDir, "Downloads");
        Directory.CreateDirectory(watchDir);

        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            var repo = new SqliteServerRepository(db);
            await repo.InitializeAsync();
            var secretStore = new WindowsCredentialSecretStore(paths.VaultDirectory);
            using var mgr = new ConfigurationImportManager(repo, secretStore, new StubDiagnostics());

            var detectedTcs = new TaskCompletionSource<ParsedConfigCandidate>(TaskCreationOptions.RunContinuationsAsynchronously);
            mgr.NewConfigurationDetected += c => detectedTcs.TrySetResult(c);
            mgr.StartWatchingFolder(watchDir);
            Assert.True(mgr.IsWatching);

            string newConf = Path.Combine(watchDir, "Proton-SG-SG-FREE-6.conf");
            await File.WriteAllTextAsync(newConf, SampleProtonSgWg);

            var winner = await Task.WhenAny(detectedTcs.Task, Task.Delay(5000));
            Assert.Same(detectedTcs.Task, winner);
            var detected = await detectedTcs.Task;
            Assert.True(detected.IsValid);
            Assert.Equal("Proton VPN", detected.DetectedProviderName);
            Assert.Equal("Proton SG-FREE-6", detected.ConfiguredServerName);
            Assert.Equal("SG", detected.InferredCountryCode);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task WireGuardEngineManager_DetectsRealHostInstallation_AndEnforcesOfficialHttpsOriginOnly()
    {
        Assert.True(WireGuardEngineManager.IsTrustedOfficialInstallerUrl("https://download.wireguard.com/windows-client/wireguard-installer.exe"));
        Assert.False(WireGuardEngineManager.IsTrustedOfficialInstallerUrl("http://download.wireguard.com/windows-client/wireguard-installer.exe"));
        Assert.False(WireGuardEngineManager.IsTrustedOfficialInstallerUrl("https://evil-mirror.example.com/wireguard-installer.exe"));

        var wgMgr = new WireGuardEngineManager();
        var status = await wgMgr.InspectInstallationAsync(new AppSettings());
        Assert.NotNull(status.StatusMessage);
        if (status.IsInstalled)
        {
            Assert.False(string.IsNullOrWhiteSpace(status.ExecutablePath));
            Assert.NotEqual("Not Installed", status.InstalledVersion);
        }
    }

    [Fact]
    public async Task ProtonAdapter_SupportsBothFreeAndPaidAccounts_IncludingSecureCore_WithoutRestriction()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_tiers_" + Guid.NewGuid().ToString("N"));
        string dlDir = Path.Combine(tempDir, "downloads");
        Directory.CreateDirectory(dlDir);

        try
        {
            const string paidSgPlusWg = """
                [Interface]
                # Key for SG#12
                PrivateKey = EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE=
                Address = 10.2.0.2/32
                DNS = 10.2.0.1

                [Peer]
                PublicKey = FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF=
                AllowedIPs = 0.0.0.0/0
                Endpoint = 185.159.157.12:51820
                """;

            const string paidSecureCoreWg = """
                [Interface]
                # Key for CH-SG#1
                PrivateKey = GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG=
                Address = 10.2.0.2/32
                DNS = 10.2.0.1

                [Peer]
                PublicKey = HHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHH=
                AllowedIPs = 0.0.0.0/0
                Endpoint = 185.159.156.9:51820
                """;

            string freeFile = Path.Combine(dlDir, "wg-SG-FREE-24.conf");
            string paidFile = Path.Combine(dlDir, "wg-SG-12.conf");
            string scFile = Path.Combine(dlDir, "wg-CH-SG-1.conf");
            await File.WriteAllTextAsync(freeFile, SampleProtonSgWg);
            await File.WriteAllTextAsync(paidFile, paidSgPlusWg);
            await File.WriteAllTextAsync(scFile, paidSecureCoreWg);

            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            var repo = new SqliteServerRepository(db);
            await repo.InitializeAsync();
            var secretStore = new WindowsCredentialSecretStore(paths.VaultDirectory);
            using var mgr = new ConfigurationImportManager(repo, secretStore, new StubDiagnostics());

            var freePreview = await mgr.InspectFileAsync(freeFile);
            Assert.True(freePreview.IsValid);
            Assert.Equal("Proton VPN", freePreview.DetectedProviderName);
            Assert.Equal("Free Plan", freePreview.AccountTierHint);
            Assert.Equal("SG", freePreview.InferredCountryCode);

            var paidPreview = await mgr.InspectFileAsync(paidFile);
            Assert.True(paidPreview.IsValid);
            Assert.Equal("Proton VPN", paidPreview.DetectedProviderName);
            Assert.Equal("Paid / Account-Authorized", paidPreview.AccountTierHint);
            Assert.Equal("SG", paidPreview.InferredCountryCode);
            Assert.Equal("Singapore", paidPreview.InferredCountry);

            var scPreview = await mgr.InspectFileAsync(scFile);
            Assert.True(scPreview.IsValid);
            Assert.Equal("Proton VPN", scPreview.DetectedProviderName);
            Assert.Equal("Paid (Secure Core)", scPreview.AccountTierHint);
            Assert.Equal("SG", scPreview.InferredCountryCode); // Exit country SG, not entry CH!
            Assert.Equal("Singapore", scPreview.InferredCountry);

            // All 3 (Free, Paid Plus, Paid Secure Core) import cleanly with zero Free-only restriction!
            var results = await mgr.BatchImportFolderAsync(dlDir, allowReplaceDuplicates: false, runConnectivityCheck: true);
            Assert.Equal(3, results.Count(r => r.Outcome == ConfigImportOutcome.Imported));
            Assert.Equal(3, (await repo.GetAllAsync()).Count);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task GlobalConfigDiscovery_MonitorsMultipleFolders_AndBlocksSystemOrOtherUserPaths()
    {
        // Security guard: strictly blocks Windows, Program Files, ProgramData, AppData, and other user profiles
        Assert.False(ConfigurationImportManager.IsSafeDirectoryToScan(@"C:\Windows\System32"));
        Assert.False(ConfigurationImportManager.IsSafeDirectoryToScan(@"C:\Program Files\WireGuard"));
        Assert.False(ConfigurationImportManager.IsSafeDirectoryToScan(@"C:\Program Files (x86)\Common Files"));
        Assert.False(ConfigurationImportManager.IsSafeDirectoryToScan(@"C:\ProgramData\Microsoft"));
        Assert.False(ConfigurationImportManager.IsSafeDirectoryToScan(@"C:\Users\SomeOtherWindowsAccount\Downloads"));
        Assert.True(ConfigurationImportManager.IsSafeDirectoryToScan(ConfigurationImportManager.GetDefaultDownloadsFolder()));
        Assert.True(ConfigurationImportManager.IsSafeDirectoryToScan(@"D:\MyVpnConfigs"));

        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_multiwatch_" + Guid.NewGuid().ToString("N"));
        string dirA = Path.Combine(tempDir, "FolderA");
        string dirB = Path.Combine(tempDir, "FolderB");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        try
        {
            var paths = new AppPaths(tempDir);
            var db = new SqliteDatabaseContext(paths);
            var repo = new SqliteServerRepository(db);
            await repo.InitializeAsync();
            var secretStore = new WindowsCredentialSecretStore(paths.VaultDirectory);
            using var mgr = new ConfigurationImportManager(repo, secretStore, new StubDiagnostics());

            var detectedNames = new System.Collections.Concurrent.ConcurrentBag<string>();
            var twoDetected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            mgr.NewConfigurationDetected += c =>
            {
                detectedNames.Add(c.FileName);
                if (detectedNames.Count >= 2) twoDetected.TrySetResult(true);
            };

            mgr.StartWatchingFolders(new[] { dirA, dirB });
            Assert.True(mgr.IsWatching);
            Assert.Equal(2, mgr.ActiveWatchedFolders.Count);

            await File.WriteAllTextAsync(Path.Combine(dirA, "wg-SG-FREE-24.conf"), SampleProtonSgWg);
            await File.WriteAllTextAsync(Path.Combine(dirB, "proton-jp.ovpn"), "client\ndev tun\nproto udp\nremote 185.159.158.20 1194\n");

            var winner = await Task.WhenAny(twoDetected.Task, Task.Delay(7000));
            Assert.Same(twoDetected.Task, winner);
            Assert.Contains("wg-SG-FREE-24.conf", detectedNames);
            Assert.Contains("proton-jp.ovpn", detectedNames);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task WireGuardEngineManager_NeverReportsReadyForTinyDummyExecutable()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "gvo_wgfake_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string fakeExe = Path.Combine(tempDir, "wireguard.exe");
        await File.WriteAllTextAsync(fakeExe, "not a real wireguard binary");

        try
        {
            var wgMgr = new WireGuardEngineManager();
            var status = await wgMgr.InspectInstallationAsync(new AppSettings { CustomWireGuardExePath = fakeExe });
            Assert.NotEqual(WireGuardRuntimeState.Ready, status.RuntimeState);
            Assert.Equal(WireGuardRuntimeState.Error, status.RuntimeState);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
