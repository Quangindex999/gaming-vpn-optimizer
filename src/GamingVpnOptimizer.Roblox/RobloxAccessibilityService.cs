using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.Roblox;

/// <summary>
/// Safe, read-only Roblox Experience & Platform accessibility diagnostic tool.
/// Does NOT inject DLLs, read client memory, or bypass account/policy restrictions.
/// </summary>
public sealed partial class RobloxAccessibilityService : IRobloxAccessibilityService
{
    private readonly IRegionDatabaseRepository _regionRepo;
    private readonly HttpClient _httpClient;

    public RobloxAccessibilityService(IRegionDatabaseRepository regionRepo)
    {
        _regionRepo = regionRepo;
        _httpClient = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(8),
            AllowAutoRedirect = true
        })
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("GamingVpnOptimizer/1.0");
    }

    public long? TryParsePlaceId(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        string trimmed = input.Trim();
        if (long.TryParse(trimmed, out long directId) && directId > 0)
            return directId;

        var match = PlaceIdUrlRegex().Match(trimmed);
        if (match.Success && long.TryParse(match.Groups[1].Value, out long urlId) && urlId > 0)
            return urlId;

        return null;
    }

    public async Task<RobloxExperienceCheckResult> CheckExperienceAsync(string urlOrPlaceId, CancellationToken ct = default)
    {
        var result = new RobloxExperienceCheckResult
        {
            Input = urlOrPlaceId?.Trim() ?? string.Empty,
            CheckedAtUtc = DateTimeOffset.UtcNow
        };

        long? placeId = TryParsePlaceId(result.Input);
        result.ParsedPlaceId = placeId;

        // Step 1: Check base Roblox platform connectivity (DNS + HTTPS)
        var platformSw = Stopwatch.StartNew();
        try
        {
            using var platformReq = new HttpRequestMessage(HttpMethod.Head, "https://www.roblox.com/");
            using var platformResp = await _httpClient.SendAsync(platformReq, ct);
            platformSw.Stop();
            result.PlatformLatencyMs = Math.Round(platformSw.Elapsed.TotalMilliseconds, 1);
            result.RobloxPlatformReachable = (int)platformResp.StatusCode < 500 && platformResp.StatusCode != HttpStatusCode.UnavailableForLegalReasons;

            if (platformResp.StatusCode == HttpStatusCode.UnavailableForLegalReasons)
            {
                result.HttpStatusCode = 451;
                result.Classification = "Network / Legal Restriction (HTTP 451)";
                result.DiagnosticDetails = "www.roblox.com returned HTTP 451 (Unavailable For Legal Reasons) on the current network route.";
                return result;
            }
        }
        catch (HttpRequestException ex)
        {
            platformSw.Stop();
            result.RobloxPlatformReachable = false;
            result.Classification = "Network / DNS / TLS Failure";
            result.DiagnosticDetails = $"Unable to reach www.roblox.com from current route: {ex.Message}";
            return result;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            platformSw.Stop();
            result.RobloxPlatformReachable = false;
            result.Classification = "Connection Timeout";
            result.DiagnosticDetails = "Timed out connecting to www.roblox.com (possible routing issue, ISP block, or firewall drop).";
            return result;
        }

        if (!placeId.HasValue)
        {
            result.Classification = "Invalid Input";
            result.DiagnosticDetails = "Could not extract a numeric Roblox Place ID. Enter a Place ID (e.g., 2753915549) or URL (https://www.roblox.com/games/2753915549/...).";
            return result;
        }

        // Step 2: Query public Roblox Universe resolution endpoint for the Place ID
        try
        {
            using var univResp = await _httpClient.GetAsync($"https://apis.roblox.com/universes/v1/places/{placeId.Value}/universe", ct);
            result.HttpStatusCode = (int)univResp.StatusCode;

            if (univResp.StatusCode == HttpStatusCode.NotFound)
            {
                result.ExperienceEndpointReachable = false;
                result.Classification = "Place Not Found (HTTP 404)";
                result.DiagnosticDetails = $"Place ID {placeId.Value} was not found on apis.roblox.com.";
                return result;
            }

            if (univResp.StatusCode == HttpStatusCode.Forbidden || univResp.StatusCode == HttpStatusCode.UnavailableForLegalReasons)
            {
                result.ExperienceEndpointReachable = false;
                result.Classification = $"Access Denied (HTTP {(int)univResp.StatusCode})";
                result.DiagnosticDetails = $"Public metadata endpoint returned HTTP {(int)univResp.StatusCode}. This may indicate rate limiting, network/regional policy, or experience privacy settings; exact account-level causes cannot be determined without authentication.";
                return result;
            }

            if (univResp.IsSuccessStatusCode)
            {
                string univJson = await univResp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(univJson);
                if (doc.RootElement.TryGetProperty("universeId", out var uProp) && uProp.ValueKind == JsonValueKind.Number)
                {
                    long universeId = uProp.GetInt64();
                    result.UniverseId = universeId;

                    // Fetch public experience details
                    using var gameResp = await _httpClient.GetAsync($"https://games.roblox.com/v1/games?universeIds={universeId}", ct);
                    result.HttpStatusCode = (int)gameResp.StatusCode;
                    if (gameResp.IsSuccessStatusCode)
                    {
                        string gameJson = await gameResp.Content.ReadAsStringAsync(ct);
                        using var gDoc = JsonDocument.Parse(gameJson);
                        if (gDoc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.GetArrayLength() > 0)
                        {
                            var game = dataArr[0];
                            result.ExperienceName = game.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                            int playing = game.TryGetProperty("playing", out var plEl) && plEl.TryGetInt32(out int pv) ? pv : 0;
                            result.ExperienceEndpointReachable = true;
                            result.Classification = "Reachable (Public Metadata OK)";
                            result.DiagnosticDetails = $"Experience '{result.ExperienceName ?? $"Place {placeId}"}' (Universe {universeId}) metadata is reachable over current route (reported active players: {playing:N0}). Note: In-account eligibility (age/parental/policy) is evaluated by Roblox servers upon login.";
                            return result;
                        }
                    }
                }
            }

            // Fallback: check experience web page HEAD/GET
            using var pageResp = await _httpClient.GetAsync($"https://www.roblox.com/games/{placeId.Value}", ct);
            result.HttpStatusCode = (int)pageResp.StatusCode;
            result.ExperienceEndpointReachable = pageResp.IsSuccessStatusCode;
            result.Classification = pageResp.IsSuccessStatusCode
                ? "Experience Web Page Reachable"
                : $"HTTP {(int)pageResp.StatusCode} ({pageResp.ReasonPhrase})";
            result.DiagnosticDetails = pageResp.IsSuccessStatusCode
                ? $"https://www.roblox.com/games/{placeId.Value} responded HTTP 200 on the current route."
                : $"https://www.roblox.com/games/{placeId.Value} returned HTTP {(int)pageResp.StatusCode}.";
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.ExperienceEndpointReachable = false;
            result.Classification = "Network Error During Experience Check";
            result.DiagnosticDetails = $"Network exception while checking Place ID {placeId.Value}: {ex.Message}";
            return result;
        }
    }

    public async Task<(bool Success, int UpdatedCount, string Message)> SyncRegionDatabaseFromUrlAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return (false, 0, "Invalid Region Database JSON URL.");

        try
        {
            string json = await _httpClient.GetStringAsync(uri, ct);
            int updated = await _regionRepo.ImportJsonAsync(json, ct);
            return (true, updated, $"Synchronized {updated} region record(s) from external JSON feed.");
        }
        catch (Exception ex)
        {
            return (false, 0, $"Region database sync failed: {ex.Message}");
        }
    }

    [GeneratedRegex(@"roblox\.com/(?:[a-z]{2}/)?games/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceIdUrlRegex();
}

