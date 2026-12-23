using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager
{
    /// <summary>
    /// Centralized HttpClient for reuse across the application.
    /// HttpClient should be reused to avoid socket exhaustion and improve performance.
    /// This class provides a singleton instance of HttpClient with optimized settings.
    /// </summary>
    public static class SharedHttpClient
    {
        private static readonly Lazy<HttpClient> _instance = new Lazy<HttpClient>(() =>
        {
            var client = new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
                UseCookies = false,
                AllowAutoRedirect = true,
                MaxConnectionsPerServer = 10
            })
            {
                Timeout = TimeSpan.FromMinutes(2)
            };

            client.DefaultRequestHeaders.Add("User-Agent", AppInfo.UserAgent);
            return client;
        });

        private static readonly Lazy<HttpClient> _storageInstance = new Lazy<HttpClient>(() =>
        {
            var client = new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.None,
                UseCookies = false,
                AllowAutoRedirect = true,
                MaxConnectionsPerServer = 10,
                PooledConnectionLifetime = TimeSpan.FromMinutes(15)
            })
            {
                // Generous timeout for large file uploads & downloads over slow connections
                Timeout = TimeSpan.FromMinutes(10)
            };

            client.DefaultRequestHeaders.Add("User-Agent", AppInfo.UserAgent);
            return client;
        });

        public static HttpClient Instance => _instance.Value;
        public static HttpClient StorageInstance => _storageInstance.Value;

        /// <summary>
        /// Shared throttle for thumbnail downloads across all views (max 6 concurrent requests).
        /// </summary>
        public static SemaphoreSlim ThumbnailThrottle { get; } = new SemaphoreSlim(6, 6);

        private static readonly System.Collections.Generic.Dictionary<string, Task<bool>> _inFlightThumbnailTasks = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object _thumbnailLock = new();
        private static readonly ConcurrentDictionary<int, byte> _missingLogoAppIds = new();
        private static readonly ConcurrentDictionary<int, byte> _missingPortraitAppIds = new();
        private static readonly ConcurrentDictionary<int, Task<string?>> _inFlightHeroTasks = new();
        private static readonly ConcurrentDictionary<int, Task<string?>> _inFlightLogoTasks = new();

        /// <summary>
        /// Executes a thumbnail fetch action under the shared 4-worker throttle.
        /// Deduplicates simultaneous requests for the exact same cache key so duplicate downloads are eliminated.
        /// </summary>
        public static async Task<bool> RunThrottledThumbnailFetchAsync(string key, Func<Task<bool>> fetchAction)
        {
            string normKey = key?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normKey))
            {
                await ThumbnailThrottle.WaitAsync().ConfigureAwait(false);
                try
                {
                    return await fetchAction().ConfigureAwait(false);
                }
                finally
                {
                    ThumbnailThrottle.Release();
                }
            }

            TaskCompletionSource<bool>? tcs = null;
            Task<bool> taskToAwait;

            lock (_thumbnailLock)
            {
                if (_inFlightThumbnailTasks.TryGetValue(normKey, out var existingTask))
                {
                    taskToAwait = existingTask;
                }
                else
                {
                    tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    // Prevent any unobserved task exception on the shared task if no follower awaits it
                    _ = tcs.Task.ContinueWith(static t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    _inFlightThumbnailTasks[normKey] = tcs.Task;
                    taskToAwait = tcs.Task;
                }
            }

            // Another worker is already performing this fetch. Just await the shared task.
            if (tcs == null)
            {
                return await taskToAwait.ConfigureAwait(false);
            }

            // This invocation is the elected leader for 'normKey'
            try
            {
                await ThumbnailThrottle.WaitAsync().ConfigureAwait(false);
                try
                {
                    bool result = await fetchAction().ConfigureAwait(false);
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    ThumbnailThrottle.Release();
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                lock (_thumbnailLock)
                {
                    // Only remove if this exact leader task is still the registered task
                    if (_inFlightThumbnailTasks.TryGetValue(normKey, out var currentTask) && ReferenceEquals(currentTask, tcs.Task))
                    {
                        _inFlightThumbnailTasks.Remove(normKey);
                    }
                }
            }

            return await tcs.Task.ConfigureAwait(false);
        }

        /// <summary>
        /// Returns the file:// URI for the cached vertical portrait cover ({appId}_portrait.jpg)
        /// if it exists on disk and is non-empty; otherwise null.
        /// </summary>
        public static string? TryGetCachedPortraitUri(int appId, string cacheFolder)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(cacheFolder))
                return null;

            string cachedPath = Path.Combine(cacheFolder, $"{appId}_portrait.jpg");
            try
            {
                var info = new FileInfo(cachedPath);
                if (info.Exists && info.Length > 0)
                    return new Uri(cachedPath, UriKind.Absolute).ToString();
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Always checks the local portrait cache ({appId}_portrait.jpg) first before downloading
        /// vertical Steam cover art (with IStoreBrowseService and header.jpg fallbacks).
        /// </summary>
        public static async Task<string?> EnsurePortraitCoverCachedAsync(int appId, string cacheFolder)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(cacheFolder))
                return null;

            string? existingUri = TryGetCachedPortraitUri(appId, cacheFolder);
            if (!string.IsNullOrEmpty(existingUri))
                return existingUri;

            if (_missingPortraitAppIds.ContainsKey(appId))
                return null;

            string cacheFileName = $"{appId}_portrait.jpg";
            string cachedPath = Path.Combine(cacheFolder, cacheFileName);

            bool success = await RunThrottledThumbnailFetchAsync(cacheFileName, async () =>
            {
                if (!string.IsNullOrEmpty(TryGetCachedPortraitUri(appId, cacheFolder)))
                    return true;
                if (_missingPortraitAppIds.ContainsKey(appId))
                    return false;

                string[] portraitUrls =
                {
                    $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg",
                    $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg",
                    $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_capsule.jpg",
                    $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900_2x.jpg"
                };

                bool hadNetworkError = false;
                byte[]? downloadedData = null;
                foreach (var url in portraitUrls)
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        using var resp = await Instance.SendAsync(req, cts.Token).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            downloadedData = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                            if (downloadedData != null && downloadedData.Length > 0)
                                break;
                        }
                    }
                    catch { hadNetworkError = true; }
                }

                if (downloadedData == null || downloadedData.Length == 0)
                {
                    try
                    {
                        string apiUrl = $"https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json={{\"ids\":[{{\"appid\":{appId}}}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}";
                        using var apiCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        using var apiResp = await Instance.GetAsync(apiUrl, apiCts.Token).ConfigureAwait(false);
                        if (apiResp.IsSuccessStatusCode)
                        {
                            string json = await apiResp.Content.ReadAsStringAsync(apiCts.Token).ConfigureAwait(false);
                            using var doc = System.Text.Json.JsonDocument.Parse(json);
                            if (doc.RootElement.TryGetProperty("response", out var respEl) &&
                                respEl.TryGetProperty("store_items", out var itemsEl) &&
                                itemsEl.GetArrayLength() > 0 &&
                                itemsEl[0].TryGetProperty("assets", out var assetsEl))
                            {
                                string? format = assetsEl.TryGetProperty("asset_url_format", out var fmtEl) ? fmtEl.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(format))
                                {
                                    foreach (var key in new[] { "library_capsule", "library_capsule_2x", "hero_capsule", "hero_capsule_2x", "header", "header_2x" })
                                    {
                                        if (assetsEl.TryGetProperty(key, out var valEl))
                                        {
                                            string? assetFile = valEl.GetString();
                                            if (!string.IsNullOrWhiteSpace(assetFile))
                                            {
                                                string resolvedUrl = "https://shared.fastly.steamstatic.com/store_item_assets/" + format.Replace("${FILENAME}", assetFile);
                                                using var imgCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                                                using var imgResp = await Instance.GetAsync(resolvedUrl, imgCts.Token).ConfigureAwait(false);
                                                if (imgResp.IsSuccessStatusCode)
                                                {
                                                    downloadedData = await imgResp.Content.ReadAsByteArrayAsync(imgCts.Token).ConfigureAwait(false);
                                                    if (downloadedData != null && downloadedData.Length > 0)
                                                        break;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { hadNetworkError = true; }
                }

                if (downloadedData == null || downloadedData.Length == 0)
                {
                    string[] headerFallbacks =
                    {
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg"
                    };

                    foreach (var fbUrl in headerFallbacks)
                    {
                        try
                        {
                            using var fbCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            using var fbResp = await Instance.GetAsync(fbUrl, fbCts.Token).ConfigureAwait(false);
                            if (fbResp.IsSuccessStatusCode)
                            {
                                var bytes = await fbResp.Content.ReadAsByteArrayAsync(fbCts.Token).ConfigureAwait(false);
                                if (bytes != null && bytes.Length > 0)
                                {
                                    downloadedData = bytes;
                                    break;
                                }
                            }
                        }
                        catch { hadNetworkError = true; }
                    }
                }

                if (downloadedData != null && downloadedData.Length > 0)
                {
                    Directory.CreateDirectory(cacheFolder);
                    await File.WriteAllBytesAsync(cachedPath, downloadedData).ConfigureAwait(false);
                    return true;
                }

                if (!hadNetworkError)
                    _missingPortraitAppIds[appId] = 1;

                return false;
            }).ConfigureAwait(false);

            return success ? TryGetCachedPortraitUri(appId, cacheFolder) : null;
        }

        private static string? FirstExistingNonEmptyPath(params string?[] candidates)
        {
            foreach (var path in candidates)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > 0)
                        return path;
                }
                catch { }
            }
            return null;
        }

        private static async Task<(byte[]? Bytes, bool HadNetworkError)> TryDownloadBytesInternalAsync(string url, CancellationToken ct)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                using var resp = await Instance.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                    if (bytes != null && bytes.Length > 0)
                        return (bytes, false);
                }
                return (null, false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return (null, true);
            }
        }

        private static async Task<byte[]?> TryDownloadBytesAsync(string url, CancellationToken ct)
        {
            var (bytes, _) = await TryDownloadBytesInternalAsync(url, ct).ConfigureAwait(false);
            return bytes;
        }

        /// <summary>
        /// <summary>
        /// Returns true when the cached artwork path points to a dedicated high-resolution hero/background file
        /// rather than a low-resolution capsule or 460x215 header fallback.
        /// </summary>
        public static bool IsHighResHeroCachePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            return path.EndsWith("_hero_detail.jpg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("_hero.jpg", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns locally cached hero artwork and transparent logo paths if available on disk
        /// (using the unified {appId}_hero_detail.jpg and {appId}_logo_detail.png cache files).
        /// </summary>
        public static (string? HeroPath, string? LogoPath) TryGetCachedHeroAndLogoPaths(
            int appId, string cacheFolder, int? parentAppId = null)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(cacheFolder))
                return (null, null);

            string? heroPath = FirstExistingNonEmptyPath(
                Path.Combine(cacheFolder, $"{appId}_hero_detail.jpg"),
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_hero_detail.jpg") : null,
                Path.Combine(cacheFolder, $"{appId}_hero.jpg"),
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_hero.jpg") : null,
                Path.Combine(cacheFolder, $"{appId}.jpg"),
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}.jpg") : null,
                Path.Combine(cacheFolder, $"{appId}_header.jpg"),
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_header.jpg") : null);

            string? logoPath = FirstExistingNonEmptyPath(
                Path.Combine(cacheFolder, $"{appId}_logo_detail.png"),
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_logo_detail.png") : null,
                Path.Combine(cacheFolder, $"{appId}_logo.png"),
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_logo.png") : null);

            return (heroPath, logoPath);
        }

        public static async Task<string?> EnsureHeroCachedAsync(
            int appId, string cacheFolder, int? parentAppId = null, CancellationToken ct = default)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(cacheFolder))
                return null;

            string heroCachePath = Path.Combine(cacheFolder, $"{appId}_hero_detail.jpg");
            string? existingHero = FirstExistingNonEmptyPath(
                heroCachePath,
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_hero_detail.jpg") : null);
            if (existingHero != null)
                return existingHero;

            var task = _inFlightHeroTasks.GetOrAdd(appId, _ => FetchHeroCoreAsync(appId, cacheFolder, parentAppId));
            return ct.CanBeCanceled ? await task.WaitAsync(ct).ConfigureAwait(false) : await task.ConfigureAwait(false);
        }

        private static async Task<string?> FetchHeroCoreAsync(int appId, string cacheFolder, int? parentAppId)
        {
            try
            {
                Directory.CreateDirectory(cacheFolder);
                string heroCachePath = Path.Combine(cacheFolder, $"{appId}_hero_detail.jpg");
                string headerCachePath = Path.Combine(cacheFolder, $"{appId}.jpg");

                string? existingHero = FirstExistingNonEmptyPath(heroCachePath);
                if (existingHero != null)
                    return existingHero;

                int[] lookupIds = parentAppId.HasValue && parentAppId.Value > 0 && parentAppId.Value != appId
                    ? new[] { appId, parentAppId.Value }
                    : new[] { appId };

                byte[]? heroBytes = null;
                foreach (int id in lookupIds)
                {
                    foreach (var url in new[]
                    {
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{id}/library_hero_2x.jpg",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_hero_2x.jpg",
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{id}/library_hero.jpg",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_hero.jpg",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/page_bg_generated_v6b.jpg"
                    })
                    {
                        heroBytes = await TryDownloadBytesAsync(url, CancellationToken.None).ConfigureAwait(false);
                        if (heroBytes != null) break;
                    }

                    if (heroBytes == null)
                    {
                        try
                        {
                            string apiUrl = $"https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json={{\"ids\":[{{\"appid\":{id}}}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}";
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                            using var resp = await Instance.GetAsync(apiUrl, cts.Token).ConfigureAwait(false);
                            if (resp.IsSuccessStatusCode)
                            {
                                string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                                using var doc = System.Text.Json.JsonDocument.Parse(json);
                                if (doc.RootElement.TryGetProperty("response", out var respEl) &&
                                    respEl.TryGetProperty("store_items", out var itemsEl) &&
                                    itemsEl.GetArrayLength() > 0 &&
                                    itemsEl[0].TryGetProperty("assets", out var assetsEl) &&
                                    assetsEl.TryGetProperty("asset_url_format", out var fmtEl))
                                {
                                    string? fmt = fmtEl.GetString();
                                    if (!string.IsNullOrWhiteSpace(fmt))
                                    {
                                        foreach (var key in new[] { "library_hero_2x", "library_hero", "raw_page_background", "page_background", "header_2x" })
                                        {
                                            if (assetsEl.TryGetProperty(key, out var valEl) && !string.IsNullOrWhiteSpace(valEl.GetString()))
                                            {
                                                heroBytes = await TryDownloadBytesAsync("https://shared.fastly.steamstatic.com/store_item_assets/" + fmt.Replace("${FILENAME}", valEl.GetString()), CancellationToken.None).ConfigureAwait(false);
                                                if (heroBytes != null) break;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    if (heroBytes == null)
                    {
                        try
                        {
                            string detailsUrl = $"https://store.steampowered.com/api/appdetails?appids={id}&filters=basic,screenshots,background";
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                            using var resp = await Instance.GetAsync(detailsUrl, cts.Token).ConfigureAwait(false);
                            if (resp.IsSuccessStatusCode)
                            {
                                string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                                using var doc = System.Text.Json.JsonDocument.Parse(json);
                                if (doc.RootElement.TryGetProperty(id.ToString(), out var appEl) &&
                                    appEl.TryGetProperty("success", out var okEl) && okEl.ValueKind == System.Text.Json.JsonValueKind.True &&
                                    appEl.TryGetProperty("data", out var dataEl))
                                {
                                    foreach (var bgKey in new[] { "background_raw", "background" })
                                    {
                                        if (dataEl.TryGetProperty(bgKey, out var bgEl))
                                        {
                                            string? bgUrl = bgEl.GetString();
                                            if (!string.IsNullOrWhiteSpace(bgUrl))
                                            {
                                                heroBytes = await TryDownloadBytesAsync(bgUrl, CancellationToken.None).ConfigureAwait(false);
                                                if (heroBytes != null) break;
                                            }
                                        }
                                    }

                                    if (heroBytes == null &&
                                        dataEl.TryGetProperty("screenshots", out var shotsEl) &&
                                        shotsEl.ValueKind == System.Text.Json.JsonValueKind.Array &&
                                        shotsEl.GetArrayLength() > 0 &&
                                        shotsEl[0].TryGetProperty("path_full", out var fullEl))
                                    {
                                        string? shotUrl = fullEl.GetString();
                                        if (!string.IsNullOrWhiteSpace(shotUrl))
                                            heroBytes = await TryDownloadBytesAsync(shotUrl, CancellationToken.None).ConfigureAwait(false);
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    if (heroBytes != null) break;
                }

                if (heroBytes != null)
                {
                    try { await File.WriteAllBytesAsync(heroCachePath, heroBytes).ConfigureAwait(false); } catch { }
                    return FirstExistingNonEmptyPath(heroCachePath);
                }

                string? existingHeader = FirstExistingNonEmptyPath(
                    headerCachePath,
                    Path.Combine(cacheFolder, $"{appId}_header.jpg"));
                if (existingHeader != null)
                    return existingHeader;

                var fbBytes = await TryDownloadBytesAsync($"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg", CancellationToken.None).ConfigureAwait(false);
                if (fbBytes != null)
                {
                    try { await File.WriteAllBytesAsync(headerCachePath, fbBytes).ConfigureAwait(false); } catch { }
                    return FirstExistingNonEmptyPath(headerCachePath);
                }

                return TryGetCachedHeroAndLogoPaths(appId, cacheFolder, parentAppId).HeroPath;
            }
            finally
            {
                _inFlightHeroTasks.TryRemove(appId, out _);
            }
        }

        public static async Task<string?> EnsureLogoCachedAsync(
            int appId, string cacheFolder, int? parentAppId = null, CancellationToken ct = default)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(cacheFolder))
                return null;

            string logoCachePath = Path.Combine(cacheFolder, $"{appId}_logo_detail.png");
            string? existingLogo = FirstExistingNonEmptyPath(
                logoCachePath,
                parentAppId.HasValue ? Path.Combine(cacheFolder, $"{parentAppId.Value}_logo_detail.png") : null);
            if (existingLogo != null)
                return existingLogo;

            if (_missingLogoAppIds.ContainsKey(appId))
                return null;

            var task = _inFlightLogoTasks.GetOrAdd(appId, _ => FetchLogoCoreAsync(appId, cacheFolder, parentAppId));
            return ct.CanBeCanceled ? await task.WaitAsync(ct).ConfigureAwait(false) : await task.ConfigureAwait(false);
        }

        private static async Task<string?> FetchLogoCoreAsync(int appId, string cacheFolder, int? parentAppId)
        {
            try
            {
                Directory.CreateDirectory(cacheFolder);
                string logoCachePath = Path.Combine(cacheFolder, $"{appId}_logo_detail.png");
                string? existingLogo = FirstExistingNonEmptyPath(logoCachePath);
                if (existingLogo != null)
                    return existingLogo;

                int[] lookupIds = parentAppId.HasValue && parentAppId.Value > 0 && parentAppId.Value != appId
                    ? new[] { appId, parentAppId.Value }
                    : new[] { appId };

                bool hadNetworkError = false;
                byte[]? logoBytes = null;

                foreach (int id in lookupIds)
                {
                    foreach (var url in new[]
                    {
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{id}/logo.png",
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{id}/logo_2x.png",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/logo.png"
                    })
                    {
                        var (bytes, netErr) = await TryDownloadBytesInternalAsync(url, CancellationToken.None).ConfigureAwait(false);
                        if (netErr) hadNetworkError = true;
                        if (bytes != null)
                        {
                            logoBytes = bytes;
                            break;
                        }
                    }

                    if (logoBytes == null)
                    {
                        try
                        {
                            string apiUrl = $"https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json={{\"ids\":[{{\"appid\":{id}}}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}";
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                            using var resp = await Instance.GetAsync(apiUrl, cts.Token).ConfigureAwait(false);
                            if (resp.IsSuccessStatusCode)
                            {
                                string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                                using var doc = System.Text.Json.JsonDocument.Parse(json);
                                if (doc.RootElement.TryGetProperty("response", out var respEl) &&
                                    respEl.TryGetProperty("store_items", out var itemsEl) &&
                                    itemsEl.GetArrayLength() > 0 &&
                                    itemsEl[0].TryGetProperty("assets", out var assetsEl) &&
                                    assetsEl.TryGetProperty("asset_url_format", out var fmtEl))
                                {
                                    string? fmt = fmtEl.GetString();
                                    if (!string.IsNullOrWhiteSpace(fmt))
                                    {
                                        foreach (var key in new[] { "library_logo", "library_logo_2x" })
                                        {
                                            if (assetsEl.TryGetProperty(key, out var valEl) && !string.IsNullOrWhiteSpace(valEl.GetString()))
                                            {
                                                var (bytes, netErr) = await TryDownloadBytesInternalAsync("https://shared.fastly.steamstatic.com/store_item_assets/" + fmt.Replace("${FILENAME}", valEl.GetString()), CancellationToken.None).ConfigureAwait(false);
                                                if (netErr) hadNetworkError = true;
                                                if (bytes != null)
                                                {
                                                    logoBytes = bytes;
                                                    break;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch { hadNetworkError = true; }
                    }

                    if (logoBytes != null) break;
                }

                if (logoBytes != null)
                {
                    try { await File.WriteAllBytesAsync(logoCachePath, logoBytes).ConfigureAwait(false); } catch { }
                    return FirstExistingNonEmptyPath(logoCachePath);
                }

                if (!hadNetworkError)
                    _missingLogoAppIds[appId] = 1;

                return TryGetCachedHeroAndLogoPaths(appId, cacheFolder, parentAppId).LogoPath;
            }
            finally
            {
                _inFlightLogoTasks.TryRemove(appId, out _);
            }
        }

        /// <summary>
        /// Ensures high-res hero artwork ({appId}_hero_detail.jpg) and transparent title logo ({appId}_logo_detail.png)
        /// are cached in cacheFolder in parallel.
        /// </summary>
        public static async Task<(string? HeroPath, string? LogoPath)> EnsureHeroAndLogoCachedAsync(
            int appId, string cacheFolder, int? parentAppId = null, CancellationToken ct = default)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(cacheFolder))
                return (null, null);

            var heroTask = EnsureHeroCachedAsync(appId, cacheFolder, parentAppId, ct);
            var logoTask = EnsureLogoCachedAsync(appId, cacheFolder, parentAppId, ct);
            await Task.WhenAll(heroTask, logoTask).ConfigureAwait(false);
            return (heroTask.Result, logoTask.Result);
        }

        public static System.Windows.Media.Imaging.BitmapImage? LoadFrozenBitmap(string? filePath, int? decodePixelWidth = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            if (decodePixelWidth.HasValue && decodePixelWidth.Value > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth.Value;
            }
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}
