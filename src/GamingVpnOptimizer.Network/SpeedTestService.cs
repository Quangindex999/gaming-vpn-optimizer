using System.Diagnostics;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Network;

/// <summary>
/// Measures real download/upload throughput and unloaded/loaded latency using official Cloudflare Speed Test endpoints.
/// Never synthesizes fake speeds or uses untrusted download mirrors.
/// </summary>
public sealed class SpeedTestService : ISpeedTestService
{
    private const string CloudflareDownBase = "https://speed.cloudflare.com/__down?bytes=";
    private const string CloudflareUpUrl = "https://speed.cloudflare.com/__up";
    private const string CloudflareLatencyHost = "1.1.1.1";

    private readonly INetworkDiagnosticsService _diagnostics;
    private readonly HttpClient _httpClient;

    public SpeedTestService(INetworkDiagnosticsService diagnostics)
    {
        _diagnostics = diagnostics;
        _httpClient = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("GamingVpnOptimizer/1.0");
    }

    public async Task<SpeedTestResult> RunSpeedTestAsync(
        IProgress<SpeedTestProgress>? progress = null,
        CancellationToken ct = default)
    {
        var downloadTimeline = new List<double>();
        var uploadTimeline = new List<double>();

        try
        {
            // Stage 1: Unloaded Latency
            progress?.Report(new SpeedTestProgress { Stage = "Measuring Latency...", ProgressPercent = 5 });
            var latencySummary = await _diagnostics.ProbeLatencyAsync(CloudflareLatencyHost, 443, null, count: 5, timeoutMs: 1500, intervalMs: 100, ct: ct);

            // Stage 2: Download throughput (10 MB real stream from Cloudflare Speed Test) + loaded latency probe
            progress?.Report(new SpeedTestProgress { Stage = "Testing Download...", ProgressPercent = 15, CurrentLatencyMs = latencySummary.MedianMs });
            const long downloadBytes = 10_000_000;
            double? loadedLatencyMs = null;

            using var loadedLatencyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var loadedProbeTask = Task.Run(async () =>
            {
                await Task.Delay(400, loadedLatencyCts.Token);
                var loaded = await _diagnostics.ProbeLatencyAsync(CloudflareLatencyHost, 443, null, count: 3, timeoutMs: 1500, intervalMs: 150, ct: loadedLatencyCts.Token);
                return loaded.MedianMs;
            }, loadedLatencyCts.Token);

            double downloadMbps = await MeasureDownloadAsync(downloadBytes, downloadTimeline, progress, ct);
            loadedLatencyCts.Cancel();
            try { loadedLatencyMs = await loadedProbeTask; } catch { }

            // Stage 3: Upload throughput (4 MB real POST to Cloudflare Speed Test)
            progress?.Report(new SpeedTestProgress { Stage = "Testing Upload...", ProgressPercent = 65, CurrentMbps = downloadMbps });
            const int uploadBytes = 4_000_000;
            double uploadMbps = await MeasureUploadAsync(uploadBytes, uploadTimeline, progress, ct);

            progress?.Report(new SpeedTestProgress { Stage = "Completed", ProgressPercent = 100, CurrentMbps = uploadMbps, CurrentLatencyMs = latencySummary.MedianMs });

            return new SpeedTestResult
            {
                Success = true,
                EndpointLabel = "Cloudflare Speed Test (speed.cloudflare.com)",
                UnloadedLatencyMs = latencySummary.MedianMs,
                LoadedDownloadLatencyMs = loadedLatencyMs,
                DownloadMbps = Math.Round(downloadMbps, 2),
                UploadMbps = Math.Round(uploadMbps, 2),
                PacketLossPercent = latencySummary.PacketLossPercent,
                DownloadTimelineMbps = downloadTimeline,
                UploadTimelineMbps = uploadTimeline,
                MeasuredAtUtc = DateTimeOffset.UtcNow
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SpeedTestResult
            {
                Success = false,
                EndpointLabel = "Cloudflare Speed Test (speed.cloudflare.com)",
                ErrorMessage = $"Speed test failed: {ex.Message}",
                MeasuredAtUtc = DateTimeOffset.UtcNow
            };
        }
    }

    private async Task<double> MeasureDownloadAsync(
        long targetBytes,
        List<double> timeline,
        IProgress<SpeedTestProgress>? progress,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, CloudflareDownBase + targetBytes);
        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        byte[] buffer = new byte[65536];
        long totalRead = 0;
        long windowRead = 0;
        var totalSw = Stopwatch.StartNew();
        var windowSw = Stopwatch.StartNew();

        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            totalRead += read;
            windowRead += read;

            if (windowSw.ElapsedMilliseconds >= 250)
            {
                double instMbps = (windowRead * 8.0) / (windowSw.Elapsed.TotalSeconds * 1_000_000.0);
                timeline.Add(Math.Round(instMbps, 2));
                double pct = 15 + Math.Min(45, (double)totalRead / targetBytes * 45.0);
                progress?.Report(new SpeedTestProgress
                {
                    Stage = "Testing Download...",
                    CurrentMbps = Math.Round(instMbps, 2),
                    ProgressPercent = pct
                });
                windowRead = 0;
                windowSw.Restart();
            }
        }

        totalSw.Stop();
        double finalMbps = totalSw.Elapsed.TotalSeconds > 0
            ? (totalRead * 8.0) / (totalSw.Elapsed.TotalSeconds * 1_000_000.0)
            : 0;
        if (timeline.Count == 0)
            timeline.Add(Math.Round(finalMbps, 2));
        return finalMbps;
    }

    private async Task<double> MeasureUploadAsync(
        int totalBytes,
        List<double> timeline,
        IProgress<SpeedTestProgress>? progress,
        CancellationToken ct)
    {
        // Send in 4 real chunks to report live upload progress & timeline
        int chunks = 4;
        int chunkSize = totalBytes / chunks;
        byte[] payload = new byte[chunkSize];
        Random.Shared.NextBytes(payload);

        long totalSent = 0;
        var totalSw = Stopwatch.StartNew();

        for (int i = 0; i < chunks; i++)
        {
            ct.ThrowIfCancellationRequested();
            var chunkSw = Stopwatch.StartNew();
            using var content = new ByteArrayContent(payload);
            using var resp = await _httpClient.PostAsync(CloudflareUpUrl, content, ct);
            resp.EnsureSuccessStatusCode();
            chunkSw.Stop();

            totalSent += chunkSize;
            double instMbps = chunkSw.Elapsed.TotalSeconds > 0
                ? (chunkSize * 8.0) / (chunkSw.Elapsed.TotalSeconds * 1_000_000.0)
                : 0;
            timeline.Add(Math.Round(instMbps, 2));
            progress?.Report(new SpeedTestProgress
            {
                Stage = "Testing Upload...",
                CurrentMbps = Math.Round(instMbps, 2),
                ProgressPercent = 65 + ((i + 1) / (double)chunks) * 30.0
            });
        }

        totalSw.Stop();
        return totalSw.Elapsed.TotalSeconds > 0
            ? (totalSent * 8.0) / (totalSw.Elapsed.TotalSeconds * 1_000_000.0)
            : 0;
    }
}

