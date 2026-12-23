using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.API
{
    public static class SteamTrendingService
    {
        private const string FeaturedCategoriesUrl = "https://store.steampowered.com/api/featuredcategories/?cc=us&l=en";
        private const string ConcurrentPlayersUrl = "https://api.steampowered.com/ISteamChartsService/GetGamesByConcurrentPlayers/v1/";
        private const string MostPlayedUrl = "https://api.steampowered.com/ISteamChartsService/GetMostPlayedGames/v1/";
        private const string SteamSpyTop100Url = "https://steamspy.com/api.php?request=top100in2weeks";

        private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(2);
        private static readonly TimeSpan EndpointTimeout = TimeSpan.FromSeconds(6);
        private static readonly SemaphoreSlim FetchLock = new(1, 1);

        private static readonly string CacheFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager",
            "steam_trending_cache.json");

        private static List<SteamTrendingEntry> _memoryCache = new();
        private static DateTime _memoryCachedAtUtc = DateTime.MinValue;

        private sealed class SteamTrendingCacheEnvelope
        {
            public DateTime CachedAtUtc { get; set; }
            public List<SteamTrendingEntry> Entries { get; set; } = new();
        }

        public static async Task<IReadOnlyList<SteamTrendingEntry>> GetTrendingGamesAsync(
            bool forceRefresh = false,
            CancellationToken ct = default)
        {
            if (!forceRefresh
                && _memoryCache.Count > 0
                && (DateTime.UtcNow - _memoryCachedAtUtc) < CacheDuration)
            {
                return _memoryCache;
            }

            await FetchLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!forceRefresh
                    && _memoryCache.Count > 0
                    && (DateTime.UtcNow - _memoryCachedAtUtc) < CacheDuration)
                {
                    return _memoryCache;
                }

                SteamTrendingCacheEnvelope? diskEnvelope = TryReadDiskCache();
                if (!forceRefresh
                    && diskEnvelope != null
                    && diskEnvelope.Entries.Count > 0
                    && (DateTime.UtcNow - diskEnvelope.CachedAtUtc) < CacheDuration)
                {
                    _memoryCache = diskEnvelope.Entries;
                    _memoryCachedAtUtc = diskEnvelope.CachedAtUtc;
                    return _memoryCache;
                }

                var tFeatured = FetchStringSafeAsync(FeaturedCategoriesUrl, ct);
                var tConcurrent = FetchStringSafeAsync(ConcurrentPlayersUrl, ct);
                var tMostPlayed = FetchStringSafeAsync(MostPlayedUrl, ct);
                var tSteamSpy = FetchStringSafeAsync(SteamSpyTop100Url, ct);

                await Task.WhenAll(tFeatured, tConcurrent, tMostPlayed, tSteamSpy).ConfigureAwait(false);

                var signals = new List<SteamTrendingSignal>(400);
                signals.AddRange(SteamTrendingMatcher.ParseSteamFeaturedCategoriesJson(tFeatured.Result));
                signals.AddRange(SteamTrendingMatcher.ParseSteamChartsRanksJson(tConcurrent.Result, SteamTrendingMatcher.SourceConcurrent));
                signals.AddRange(SteamTrendingMatcher.ParseSteamChartsRanksJson(tMostPlayed.Result, SteamTrendingMatcher.SourceMostPlayed));
                signals.AddRange(SteamTrendingMatcher.ParseSteamSpyTop100Json(tSteamSpy.Result));

                if (signals.Count > 0)
                {
                    var ranked = SteamTrendingMatcher.MergeAndRank(signals).Take(250).ToList();
                    _memoryCache = ranked;
                    _memoryCachedAtUtc = DateTime.UtcNow;
                    TryWriteDiskCache(ranked, _memoryCachedAtUtc);
                    return ranked;
                }

                if (diskEnvelope != null && diskEnvelope.Entries.Count > 0)
                {
                    _memoryCache = diskEnvelope.Entries;
                    _memoryCachedAtUtc = diskEnvelope.CachedAtUtc;
                    return _memoryCache;
                }

                return Array.Empty<SteamTrendingEntry>();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Log($"[SteamTrendingService] Unexpected error: {ex.Message}");
                return _memoryCache.Count > 0 ? _memoryCache : Array.Empty<SteamTrendingEntry>();
            }
            finally
            {
                FetchLock.Release();
            }
        }

        private static async Task<string?> FetchStringSafeAsync(string url, CancellationToken outerCt)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            linkedCts.CancelAfter(EndpointTimeout);

            try
            {
                using var resp = await SharedHttpClient.Instance.GetAsync(url, linkedCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return null;
                return await resp.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (outerCt.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static SteamTrendingCacheEnvelope? TryReadDiskCache()
        {
            try
            {
                if (!File.Exists(CacheFilePath))
                    return null;

                string json = File.ReadAllText(CacheFilePath);
                if (string.IsNullOrWhiteSpace(json))
                    return null;

                return JsonSerializer.Deserialize<SteamTrendingCacheEnvelope>(json);
            }
            catch
            {
                return null;
            }
        }

        private static void TryWriteDiskCache(List<SteamTrendingEntry> entries, DateTime cachedAtUtc)
        {
            try
            {
                string? dir = Path.GetDirectoryName(CacheFilePath);
                if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var envelope = new SteamTrendingCacheEnvelope
                {
                    CachedAtUtc = cachedAtUtc,
                    Entries = entries
                };

                string json = JsonSerializer.Serialize(envelope);
                File.WriteAllText(CacheFilePath, json);
            }
            catch { }
        }
    }
}
