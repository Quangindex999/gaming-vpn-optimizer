using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Security;

namespace GamingVpnOptimizer.VpnCore;

/// <summary>
/// Automatic VPN Configuration Import &amp; Maintenance Manager:
/// - Monitors user-selected Downloads folder for newly dropped .conf / .ovpn files (never deletes originals)
/// - Parses safely without ever exposing PrivateKey or credentials in preview metadata or logs
/// - Detects duplicates reliably and NEVER silently overwrites existing configurations
/// - Stores imported configurations encrypted via ISecretStore (Windows DPAPI + current-user ACL)
/// - Supports single/batch import, replacement, health validation, and DPAPI-encrypted backup/restore
/// </summary>
public sealed class ConfigurationImportManager : IConfigurationImportManager
{
    private static readonly byte[] BackupEntropy = Encoding.UTF8.GetBytes("GamingVpnOptimizer.ConfigBackup.v1.Entropy");

    private readonly IServerRepository _serverRepo;
    private readonly ISecretStore _secretStore;
    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly IReadOnlyList<IProviderProfileAdapter> _adapters;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _recentEvents = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private bool _disposed;

    public string ActiveWatchedFolder { get; private set; } = string.Empty;
    public bool IsWatching => _watcher is not null && _watcher.EnableRaisingEvents;
    public event Action<ParsedConfigCandidate>? NewConfigurationDetected;

    public ConfigurationImportManager(
        IServerRepository serverRepo,
        ISecretStore secretStore,
        INetworkDiagnosticsService diagnostics,
        IEnumerable<IProviderProfileAdapter>? adapters = null)
    {
        _serverRepo = serverRepo;
        _secretStore = secretStore;
        _diagnostics = diagnostics;
        _adapters = (adapters?.ToList() is { Count: > 0 } custom)
            ? custom
            : new IProviderProfileAdapter[]
            {
                new ProtonVpnProviderAdapter(),
                new GenericManualProviderAdapter()
            };
    }

    public static string GetDefaultDownloadsFolder()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(userProfile, "Downloads");
        return Directory.Exists(downloads) ? downloads : userProfile;
    }

    public async Task<ParsedConfigCandidate> InspectFileAsync(string filePath, CancellationToken ct = default)
    {
        string fileName = Path.GetFileName(filePath ?? string.Empty);
        var candidate = new ParsedConfigCandidate
        {
            SourceFilePath = filePath ?? string.Empty,
            FileName = fileName
        };

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            candidate.IsValid = false;
            candidate.ValidationError = "Configuration file does not exist or cannot be accessed.";
            return candidate;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext != ".conf" && ext != ".ovpn")
        {
            candidate.IsValid = false;
            candidate.ValidationError = $"Unsupported file extension '{ext}'. Only .conf (WireGuard) and .ovpn (OpenVPN) are supported.";
            return candidate;
        }

        string rawConfig;
        try
        {
            var fi = new FileInfo(filePath);
            if (fi.Length == 0 || fi.Length > 2_000_000)
            {
                candidate.IsValid = false;
                candidate.ValidationError = fi.Length == 0 ? "Configuration file is empty." : "Configuration file exceeds 2 MB safety limit.";
                return candidate;
            }
            rawConfig = await File.ReadAllTextAsync(filePath, ct);
        }
        catch (Exception ex)
        {
            candidate.IsValid = false;
            candidate.ValidationError = $"Unable to read file: {ex.Message}";
            return candidate;
        }

        if (ext == ".conf")
        {
            var wg = WireGuardConfigParser.Parse(rawConfig);
            candidate.DetectedProtocol = VpnProtocol.WireGuard;
            candidate.IsValid = wg.IsValid;
            candidate.ValidationError = wg.ErrorMessage;
            candidate.EndpointAddress = wg.EndpointHost ?? string.Empty;
            candidate.EndpointPort = wg.EndpointPort;
            candidate.DnsServers = string.IsNullOrWhiteSpace(wg.Dns) ? "Default" : wg.Dns!;
            candidate.InterfaceAddress = wg.InterfaceAddress ?? string.Empty;
            candidate.ContainsPrivateKey = wg.IsValid;
        }
        else
        {
            var ovpn = OpenVpnConfigParser.Parse(rawConfig);
            candidate.DetectedProtocol = ovpn.Protocol;
            candidate.IsValid = ovpn.IsValid;
            candidate.ValidationError = ovpn.ErrorMessage;
            candidate.EndpointAddress = ovpn.EndpointHost ?? string.Empty;
            candidate.EndpointPort = ovpn.EndpointPort;
            candidate.RequiresAuthUserPass = ovpn.RequiresAuthUserPass;
            candidate.DnsServers = ExtractOpenVpnDnsHint(rawConfig);
        }

        if (!candidate.IsValid)
            return candidate;

        // Run modular provider adapter enrichment (specific providers first, generic fallback last)
        var matchedAdapter = _adapters.FirstOrDefault(a => a.ProviderId != "manual-import" && a.MatchesFile(fileName, rawConfig))
                             ?? _adapters.FirstOrDefault(a => a.MatchesFile(fileName, rawConfig))
                             ?? new GenericManualProviderAdapter();

        matchedAdapter.EnrichCandidateMetadata(candidate, fileName, rawConfig);

        // Non-secret deterministic fingerprint (endpoint + port + protocol + public key/identity — NEVER hashes PrivateKey)
        string publicKeyHint = ExtractNonSecretPublicKeyHint(rawConfig);
        candidate.ContentFingerprint = ComputeFingerprint($"{candidate.DetectedProtocol}|{candidate.EndpointAddress.ToLowerInvariant()}|{candidate.EndpointPort}|{publicKeyHint}");

        // Duplicate detection against existing stored servers
        var existingServers = await _serverRepo.GetAllAsync(ct);
        var duplicate = existingServers.FirstOrDefault(s =>
            (s.EndpointAddress.Equals(candidate.EndpointAddress, StringComparison.OrdinalIgnoreCase) &&
             s.EndpointPort == candidate.EndpointPort &&
             s.Protocol == candidate.DetectedProtocol) ||
            (s.ProviderName.Equals(candidate.DetectedProviderName, StringComparison.OrdinalIgnoreCase) &&
             s.Name.Equals(candidate.ConfiguredServerName, StringComparison.OrdinalIgnoreCase) &&
             s.Protocol == candidate.DetectedProtocol));

        if (duplicate is not null)
        {
            candidate.IsDuplicate = true;
            candidate.DuplicateServerId = duplicate.Id;
            candidate.DuplicateServerName = duplicate.Name;
        }

        return candidate;
    }

    public async Task<IReadOnlyList<ParsedConfigCandidate>> ScanFolderAsync(string folderPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return Array.Empty<ParsedConfigCandidate>();

        var files = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(100)
            .ToList();

        var results = new List<ParsedConfigCandidate>(files.Count);
        foreach (string file in files)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await InspectFileAsync(file, ct));
        }

        return results;
    }

    public async Task<ConfigImportResult> ImportCandidateAsync(
        ParsedConfigCandidate candidate,
        bool allowReplaceDuplicate = false,
        bool runConnectivityCheck = true,
        string? openVpnAuthPayload = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(candidate.SourceFilePath) || !File.Exists(candidate.SourceFilePath))
        {
            return new ConfigImportResult
            {
                Outcome = ConfigImportOutcome.MissingFile,
                Candidate = candidate,
                Message = $"Source file missing: {candidate.FileName}"
            };
        }

        // Re-inspect freshly so duplicate status & validity are always current
        var fresh = await InspectFileAsync(candidate.SourceFilePath, ct);
        if (!fresh.IsValid)
        {
            return new ConfigImportResult
            {
                Outcome = ConfigImportOutcome.Invalid,
                Candidate = fresh,
                Message = $"Invalid configuration '{fresh.FileName}': {fresh.ValidationError}"
            };
        }

        // Never silently overwrite an existing duplicate configuration!
        if (fresh.IsDuplicate && !allowReplaceDuplicate)
        {
            return new ConfigImportResult
            {
                Outcome = ConfigImportOutcome.SkippedDuplicate,
                Candidate = fresh,
                Message = $"Skipped duplicate '{fresh.ConfiguredServerName}' (matches existing server '{fresh.DuplicateServerName}')."
            };
        }

        string rawConfig = await File.ReadAllTextAsync(fresh.SourceFilePath, ct);

        VpnServer server;
        ConfigImportOutcome outcome;

        if (fresh.IsDuplicate && allowReplaceDuplicate && !string.IsNullOrWhiteSpace(fresh.DuplicateServerId))
        {
            var existing = await _serverRepo.GetByIdAsync(fresh.DuplicateServerId, ct);
            server = existing ?? new VpnServer();
            server.Name = fresh.ConfiguredServerName;
            server.ProviderName = fresh.DetectedProviderName;
            server.Protocol = fresh.DetectedProtocol;
            server.EndpointAddress = fresh.EndpointAddress;
            server.EndpointPort = fresh.EndpointPort;
            if (!string.IsNullOrWhiteSpace(fresh.InferredCountryCode))
            {
                server.CountryCode = fresh.InferredCountryCode;
                server.Country = fresh.InferredCountry;
            }
            server.IsEnabled = true;
            outcome = ConfigImportOutcome.Replaced;
        }
        else
        {
            server = new VpnServer
            {
                Id = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),
                Name = fresh.ConfiguredServerName,
                ProviderName = fresh.DetectedProviderName,
                ProviderServerId = fresh.ContentFingerprint[..16],
                CountryCode = fresh.InferredCountryCode,
                Country = string.IsNullOrWhiteSpace(fresh.InferredCountry) ? "Unknown" : fresh.InferredCountry,
                City = fresh.InferredCity,
                Protocol = fresh.DetectedProtocol,
                EndpointAddress = fresh.EndpointAddress,
                EndpointPort = fresh.EndpointPort,
                IsEnabled = true,
                ConnectionStatusText = "Imported (Not Connected)",
                CreatedUtc = DateTimeOffset.UtcNow
            };
            outcome = ConfigImportOutcome.Imported;
        }

        // Store sensitive configuration strictly in encrypted DPAPI / Credential Manager vault
        server.ConfigSecretKey = $"server_cfg_{server.Id}";
        _secretStore.SaveSecret(server.ConfigSecretKey, rawConfig);

        if (!string.IsNullOrWhiteSpace(openVpnAuthPayload))
        {
            server.AuthSecretKey = $"server_auth_{server.Id}";
            _secretStore.SaveSecret(server.AuthSecretKey, openVpnAuthPayload);
        }

        bool reachable = false;
        double? medianMs = null;

        if (runConnectivityCheck)
        {
            try
            {
                var probe = await _diagnostics.ProbeLatencyAsync(
                    server.EndpointAddress,
                    server.EndpointPort,
                    server.Protocol,
                    count: 2,
                    timeoutMs: 1200,
                    intervalMs: 80,
                    ct: ct);

                reachable = probe.Received > 0 && probe.MedianMs.HasValue;
                medianMs = probe.MedianMs;

                // Explicitly distinguish endpoint reachability from confirmed VPN tunnel establishment
                server.LastMetrics = new ServerMetrics
                {
                    AveragePingMs = probe.AverageMs,
                    MedianPingMs = probe.MedianMs,
                    MinPingMs = probe.MinMs,
                    MaxPingMs = probe.MaxMs,
                    JitterMs = probe.JitterMs,
                    PacketLossPercent = probe.PacketLossPercent,
                    ProbeMethod = probe.ProbeMethod,
                    IsReachable = reachable,
                    HealthStatus = reachable ? ServerHealthStatus.Good : ServerHealthStatus.Unknown,
                    MeasuredAtUtc = DateTimeOffset.UtcNow,
                    DiagnosticNote = reachable
                        ? "Endpoint reachable (eligibility check passed; VPN tunnel not yet established)."
                        : "Endpoint did not respond to pre-connect probe (UDP WireGuard endpoints may still connect via tunnel handshake)."
                };
            }
            catch { }
        }

        await _serverRepo.UpsertAsync(server, ct);
        if (server.LastMetrics is not null)
            await _serverRepo.UpdateMetricsAsync(server.Id, server.LastMetrics, ct);

        string reachNote = runConnectivityCheck
            ? (reachable ? $" · Endpoint reachable ({medianMs:F1} ms, tunnel not yet active)" : " · Endpoint probe silent (ready for Smart Connect)")
            : string.Empty;

        return new ConfigImportResult
        {
            Outcome = outcome,
            Server = server,
            Candidate = fresh,
            EndpointReachable = reachable,
            InitialMedianPingMs = medianMs,
            Message = $"{(outcome == ConfigImportOutcome.Replaced ? "Replaced" : "Imported")} '{server.Name}' ({server.Protocol}) securely{reachNote}."
        };
    }

    public async Task<IReadOnlyList<ConfigImportResult>> BatchImportFolderAsync(
        string folderPath,
        bool allowReplaceDuplicates = false,
        bool runConnectivityCheck = true,
        CancellationToken ct = default)
    {
        var candidates = await ScanFolderAsync(folderPath, ct);
        var results = new List<ConfigImportResult>(candidates.Count);

        foreach (var c in candidates)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await ImportCandidateAsync(c, allowReplaceDuplicates, runConnectivityCheck, null, ct));
        }

        return results;
    }

    public async Task<ConfigImportResult> ReplaceServerConfigAsync(
        VpnServer existingServer,
        string newConfigFilePath,
        CancellationToken ct = default)
    {
        var candidate = await InspectFileAsync(newConfigFilePath, ct);
        if (!candidate.IsValid)
        {
            return new ConfigImportResult
            {
                Outcome = ConfigImportOutcome.Invalid,
                Candidate = candidate,
                Message = $"Replacement rejected — invalid config: {candidate.ValidationError}"
            };
        }

        string rawConfig = await File.ReadAllTextAsync(newConfigFilePath, ct);

        existingServer.Protocol = candidate.DetectedProtocol;
        existingServer.EndpointAddress = candidate.EndpointAddress;
        existingServer.EndpointPort = candidate.EndpointPort;
        existingServer.ProviderName = candidate.DetectedProviderName;
        if (!string.IsNullOrWhiteSpace(candidate.InferredCountryCode))
        {
            existingServer.CountryCode = candidate.InferredCountryCode;
            existingServer.Country = candidate.InferredCountry;
        }

        existingServer.ConfigSecretKey = string.IsNullOrWhiteSpace(existingServer.ConfigSecretKey)
            ? $"server_cfg_{existingServer.Id}"
            : existingServer.ConfigSecretKey;
        _secretStore.SaveSecret(existingServer.ConfigSecretKey, rawConfig);

        await _serverRepo.UpsertAsync(existingServer, ct);

        return new ConfigImportResult
        {
            Outcome = ConfigImportOutcome.Replaced,
            Server = existingServer,
            Candidate = candidate,
            Message = $"Replaced encrypted configuration for '{existingServer.Name}' ({existingServer.EndpointAddress}:{existingServer.EndpointPort})."
        };
    }

    public async Task<IReadOnlyList<ConfigValidationStatus>> ValidateAllStoredServersAsync(CancellationToken ct = default)
    {
        var servers = await _serverRepo.GetAllAsync(ct);
        var statuses = new List<ConfigValidationStatus>(servers.Count);

        foreach (var s in servers)
        {
            if (string.IsNullOrWhiteSpace(s.ConfigSecretKey))
            {
                statuses.Add(new ConfigValidationStatus
                {
                    ServerId = s.Id,
                    ServerName = s.Name,
                    IsValid = false,
                    RequiresReplacement = true,
                    Details = "Missing encrypted configuration reference — re-import or replace configuration."
                });
                continue;
            }

            string? raw = _secretStore.GetSecret(s.ConfigSecretKey);
            if (string.IsNullOrWhiteSpace(raw))
            {
                statuses.Add(new ConfigValidationStatus
                {
                    ServerId = s.Id,
                    ServerName = s.Name,
                    IsValid = false,
                    RequiresReplacement = true,
                    Details = "Configuration secret missing or unreadable from Windows vault — requires replacement."
                });
                continue;
            }

            bool valid;
            string? err;
            if (s.Protocol == VpnProtocol.WireGuard)
            {
                var wg = WireGuardConfigParser.Parse(raw);
                valid = wg.IsValid;
                err = wg.ErrorMessage;
            }
            else
            {
                var ovpn = OpenVpnConfigParser.Parse(raw);
                valid = ovpn.IsValid;
                err = ovpn.ErrorMessage;
            }

            statuses.Add(new ConfigValidationStatus
            {
                ServerId = s.Id,
                ServerName = s.Name,
                IsValid = valid,
                RequiresReplacement = !valid,
                Details = valid ? "Encrypted configuration is valid and ready." : $"Invalid stored config ({err}) — replacement required."
            });
        }

        return statuses;
    }

    private sealed class EncryptedBackupEnvelope
    {
        public int FormatVersion { get; set; } = 1;
        public DateTimeOffset ExportedAtUtc { get; set; } = DateTimeOffset.UtcNow;
        public List<BackupServerEntry> Servers { get; set; } = new();
    }

    private sealed class BackupServerEntry
    {
        public VpnServer Server { get; set; } = new();
        public string RawConfig { get; set; } = string.Empty;
        public string? RawAuth { get; set; }
    }

    public async Task<(bool Success, int ExportedCount, string Message)> BackupConfigurationsAsync(
        string backupFilePath,
        CancellationToken ct = default)
    {
        try
        {
            var servers = await _serverRepo.GetAllAsync(ct);
            var envelope = new EncryptedBackupEnvelope();

            foreach (var s in servers)
            {
                if (string.IsNullOrWhiteSpace(s.ConfigSecretKey)) continue;
                string? rawCfg = _secretStore.GetSecret(s.ConfigSecretKey);
                if (string.IsNullOrWhiteSpace(rawCfg)) continue;
                string? rawAuth = !string.IsNullOrWhiteSpace(s.AuthSecretKey) ? _secretStore.GetSecret(s.AuthSecretKey) : null;

                envelope.Servers.Add(new BackupServerEntry
                {
                    Server = s,
                    RawConfig = rawCfg,
                    RawAuth = rawAuth
                });
            }

            if (envelope.Servers.Count == 0)
                return (false, 0, "No valid server configurations available to back up.");

            byte[] plainJson = JsonSerializer.SerializeToUtf8Bytes(envelope);
            byte[] protectedBlob = ProtectedData.Protect(plainJson, BackupEntropy, DataProtectionScope.CurrentUser);

            string? dir = Path.GetDirectoryName(backupFilePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(backupFilePath, protectedBlob, ct);
            WindowsCredentialSecretStore.RestrictFileToCurrentUser(backupFilePath);

            // Zero plaintext buffer
            Array.Clear(plainJson);

            return (true, envelope.Servers.Count, $"Backed up {envelope.Servers.Count} configuration(s) into DPAPI-encrypted archive (zero plaintext keys).");
        }
        catch (Exception ex)
        {
            return (false, 0, $"Backup failed: {ex.Message}");
        }
    }

    public async Task<(bool Success, int RestoredCount, int SkippedDuplicates, string Message)> RestoreConfigurationsAsync(
        string backupFilePath,
        bool overwriteExisting = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath) || !File.Exists(backupFilePath))
            return (false, 0, 0, "Backup file not found.");

        try
        {
            byte[] protectedBlob = await File.ReadAllBytesAsync(backupFilePath, ct);
            byte[] plainJson = ProtectedData.Unprotect(protectedBlob, BackupEntropy, DataProtectionScope.CurrentUser);
            var envelope = JsonSerializer.Deserialize<EncryptedBackupEnvelope>(plainJson);
            Array.Clear(plainJson);

            if (envelope is null || envelope.Servers.Count == 0)
                return (false, 0, 0, "Backup archive is empty or corrupted.");

            var existing = (await _serverRepo.GetAllAsync(ct)).ToList();
            int restored = 0;
            int skipped = 0;

            foreach (var entry in envelope.Servers)
            {
                var srv = entry.Server;
                var dup = existing.FirstOrDefault(e =>
                    e.Id.Equals(srv.Id, StringComparison.OrdinalIgnoreCase) ||
                    (e.EndpointAddress.Equals(srv.EndpointAddress, StringComparison.OrdinalIgnoreCase) &&
                     e.EndpointPort == srv.EndpointPort &&
                     e.Protocol == srv.Protocol));

                if (dup is not null && !overwriteExisting)
                {
                    skipped++;
                    continue;
                }

                if (dup is not null)
                    srv.Id = dup.Id;

                srv.ConfigSecretKey = $"server_cfg_{srv.Id}";
                _secretStore.SaveSecret(srv.ConfigSecretKey, entry.RawConfig);

                if (!string.IsNullOrWhiteSpace(entry.RawAuth))
                {
                    srv.AuthSecretKey = $"server_auth_{srv.Id}";
                    _secretStore.SaveSecret(srv.AuthSecretKey, entry.RawAuth);
                }

                await _serverRepo.UpsertAsync(srv, ct);
                restored++;
            }

            return (true, restored, skipped, $"Restored {restored} configuration(s) securely ({skipped} duplicate(s) preserved).");
        }
        catch (CryptographicException)
        {
            return (false, 0, 0, "Failed to decrypt backup: DPAPI backups can only be restored under the same Windows user account.");
        }
        catch (Exception ex)
        {
            return (false, 0, 0, $"Restore failed: {ex.Message}");
        }
    }

    public void StartWatchingFolder(string folderPath)
    {
        StopWatching();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        ActiveWatchedFolder = folderPath;
        try
        {
            _watcher = new FileSystemWatcher(folderPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnFileActivity;
            _watcher.Renamed += OnFileRenamed;
        }
        catch
        {
            StopWatching();
        }
    }

    public void StopWatching()
    {
        if (_watcher is not null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnFileActivity;
                _watcher.Renamed -= OnFileRenamed;
                _watcher.Dispose();
            }
            catch { }
            _watcher = null;
        }
    }

    private void OnFileActivity(object sender, FileSystemEventArgs e) => HandlePotentialNewFile(e.FullPath);
    private void OnFileRenamed(object sender, RenamedEventArgs e) => HandlePotentialNewFile(e.FullPath);

    private void HandlePotentialNewFile(string fullPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(fullPath)) return;
        if (!fullPath.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) &&
            !fullPath.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase))
            return;

        var now = DateTimeOffset.UtcNow;
        if (_recentEvents.TryGetValue(fullPath, out var prev) && (now - prev) < TimeSpan.FromSeconds(3))
            return;
        _recentEvents[fullPath] = now;

        // Debounce 650ms so browsers finish writing/renaming .crdownload -> .conf before parsing
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(650);
                if (!File.Exists(fullPath)) return;
                var candidate = await InspectFileAsync(fullPath);
                NewConfigurationDetected?.Invoke(candidate);
            }
            catch { }
        });
    }

    private static string ExtractOpenVpnDnsHint(string rawConfig)
    {
        foreach (string line in rawConfig.Split('\n'))
        {
            string t = line.Trim();
            if (t.StartsWith("dhcp-option DNS ", StringComparison.OrdinalIgnoreCase))
                return t[16..].Trim();
        }
        return "Provider Push / Default";
    }

    private static string ExtractNonSecretPublicKeyHint(string rawConfig)
    {
        foreach (string line in rawConfig.Split('\n'))
        {
            string t = line.Trim();
            if (t.StartsWith("PublicKey", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
            {
                return t[(t.IndexOf('=') + 1)..].Trim();
            }
        }
        return string.Empty;
    }

    private static string ComputeFingerprint(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWatching();
    }
}

