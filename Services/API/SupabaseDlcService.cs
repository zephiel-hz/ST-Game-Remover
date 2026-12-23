using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Models;
using SteamPluginManager.Services.Parsing;

namespace SteamPluginManager.Services.API
{
    public static class SupabaseDlcService
    {
        private static readonly ConcurrentDictionary<int, DateTime> _emptyLuaCheckedAt = new();
        private static readonly ConcurrentDictionary<int, Task<List<DLCItem>>> _inFlightLuaFetches = new();
        private static readonly TimeSpan EmptyLuaTtl = TimeSpan.FromMinutes(30);

        public static List<DLCItem> FilterValidDlcItems(
            IEnumerable<DLCItem>? items,
            int? baseAppId = null,
            string? baseGameName = null)
        {
            if (items == null)
                return new List<DLCItem>();

            var seen = new Dictionary<int, DLCItem>();
            foreach (var item in items)
            {
                if (item == null || item.AppId <= 0)
                    continue;

                if (LuaManifestParser.IsPlaceholderDlcName(item.AppId, item.Name))
                    continue;

                if (LuaManifestParser.IsNonDlcEntry(item.AppId, item.Name, baseAppId, baseGameName))
                    continue;

                if (!seen.ContainsKey(item.AppId))
                    seen[item.AppId] = item;
            }

            return seen.Values.OrderBy(i => i.AppId).ToList();
        }

        public static async Task<List<DLCItem>> GetDlcItemsAsync(
            int gameAppId,
            CancellationToken ct = default,
            string? baseGameName = null)
        {
            try
            {
                string url = $"{SupabaseConfig.SupabaseUrl}/rest/v1/games_dlc?select=dlc_app_id,dlc_name,dlc_fetch_date&game_app_id=eq.{gameAppId}";
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {SupabaseConfig.SupabaseKey}");
                request.Headers.TryAddWithoutValidation("apikey", SupabaseConfig.SupabaseKey);

                using var response = await SharedHttpClient.Instance.SendAsync(request, ct).ConfigureAwait(false);
                var content = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    Logger.Log($"[SupabaseDlcService] GetDlcItemsAsync failed: {(int)response.StatusCode} - {response.ReasonPhrase}");
                    return new List<DLCItem>();
                }

                if (string.IsNullOrWhiteSpace(content) || content == "[]")
                {
                    return new List<DLCItem>();
                }

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var rawItems = JsonSerializer.Deserialize<List<DLCItem>>(content, options) ?? new List<DLCItem>();

                // Strip obvious non-DLC junk first (base game, empty depots, VC redist, language packs)
                var candidateItems = rawItems
                    .Where(i => i != null && i.AppId > 0 && !LuaManifestParser.IsNonDlcEntry(i.AppId, i.Name, gameAppId, baseGameName))
                    .ToList();

                // Try resolving real Steam names for any unnamed/placeholder rows (e.g. "DLC 1495710")
                var unnamedIds = candidateItems
                    .Where(i => LuaManifestParser.IsPlaceholderDlcName(i.AppId, i.Name))
                    .Select(i => i.AppId)
                    .Distinct()
                    .ToList();

                if (unnamedIds.Count > 0)
                {
                    var officialIds = await SteamDlcNameFetcher.FetchOfficialDlcAppIdsAsync(gameAppId, ct).ConfigureAwait(false);
                    var idsToLookup = officialIds != null
                        ? unnamedIds.Where(id => officialIds.Contains(id)).ToList()
                        : unnamedIds;

                    if (idsToLookup.Count > 0)
                    {
                        var fetchedNames = await SteamDlcNameFetcher.FetchDlcNamesAsync(idsToLookup, ct).ConfigureAwait(false);
                        foreach (var item in candidateItems)
                        {
                            if (LuaManifestParser.IsPlaceholderDlcName(item.AppId, item.Name) &&
                                fetchedNames.TryGetValue(item.AppId, out var realName) &&
                                !string.IsNullOrWhiteSpace(realName))
                            {
                                item.Name = realName;
                            }
                        }
                    }
                }

                var cleaned = FilterValidDlcItems(candidateItems, gameAppId, baseGameName);
                if (cleaned.Count > 0)
                {
                    CacheManager.SaveCachedDlcItems(gameAppId, cleaned);
                }
                return cleaned;
            }
            catch
            {
                return new List<DLCItem>();
            }
        }

        public static async Task<List<DLCItem>> GetOrFetchDlcItemsAsync(
            int gameAppId,
            string? folderPath = null,
            bool allowLuaFallback = true,
            CancellationToken ct = default,
            string? baseGameName = null)
        {
            var items = await GetDlcItemsAsync(gameAppId, ct, baseGameName).ConfigureAwait(false);
            if (items.Count > 0 || !allowLuaFallback || gameAppId <= 0)
                return items;

            if (_emptyLuaCheckedAt.TryGetValue(gameAppId, out var lastEmptyUtc) &&
                DateTime.UtcNow - lastEmptyUtc < EmptyLuaTtl)
            {
                return new List<DLCItem>();
            }

            Task<List<DLCItem>> sharedTask = _inFlightLuaFetches.GetOrAdd(
                gameAppId,
                _ => FetchDlcFromStorageLuaInternalAsync(gameAppId, folderPath, baseGameName));

            try
            {
                var fetched = await sharedTask.WaitAsync(ct).ConfigureAwait(false);
                return FilterValidDlcItems(fetched, gameAppId, baseGameName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Log($"[SupabaseDlcService] Lazy Lua DLC fetch failed for {gameAppId}: {ex.Message}");
                return new List<DLCItem>();
            }
            finally
            {
                if (sharedTask.IsCompleted)
                    _inFlightLuaFetches.TryRemove(new KeyValuePair<int, Task<List<DLCItem>>>(gameAppId, sharedTask));
            }
        }

        private static async Task<List<DLCItem>> FetchDlcFromStorageLuaInternalAsync(int gameAppId, string? folderPath, string? baseGameName)
        {
            try
            {
                string cleanFolder = (folderPath ?? string.Empty).Trim();
                bool isBooleanLiteral = string.Equals(cleanFolder, "true", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(cleanFolder, "false", StringComparison.OrdinalIgnoreCase);

                string prefix = !string.IsNullOrWhiteSpace(cleanFolder) && !isBooleanLiteral
                    ? cleanFolder.TrimEnd('/', '\\') + "/"
                    : $"{gameAppId}/";

                var files = await SupabaseConfig.ListBucketFilesAsync(prefix).ConfigureAwait(false);
                if (files.Count == 0 && !string.Equals(prefix, $"{gameAppId}/", StringComparison.OrdinalIgnoreCase))
                {
                    prefix = $"{gameAppId}/";
                    files = await SupabaseConfig.ListBucketFilesAsync(prefix).ConfigureAwait(false);
                }

                var luaObjects = files
                    .Where(f => f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (luaObjects.Count == 0)
                {
                    _emptyLuaCheckedAt[gameAppId] = DateTime.UtcNow;
                    return new List<DLCItem>();
                }

                string exactName = $"{gameAppId}.lua";
                string targetObject = luaObjects.FirstOrDefault(f =>
                    string.Equals(Path.GetFileName(f), exactName, StringComparison.OrdinalIgnoreCase))
                    ?? luaObjects[0];

                string encodedName = string.Join("/", targetObject
                    .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(Uri.EscapeDataString));
                string fileUrl = $"{SupabaseConfig.SupabaseUrl}/storage/v1/object/public/{SupabaseConfig.StorageBucketName}/{encodedName}";

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var req = new HttpRequestMessage(HttpMethod.Get, fileUrl);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");

                using var resp = await SharedHttpClient.StorageInstance.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Logger.Log($"[SupabaseDlcService] Failed to download '{targetObject}' for DLC scan: {(int)resp.StatusCode}");
                    return new List<DLCItem>();
                }

                string luaContent = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(luaContent))
                {
                    _emptyLuaCheckedAt[gameAppId] = DateTime.UtcNow;
                    return new List<DLCItem>();
                }

                Logger.Log($"[SupabaseDlcService] Lazy-parsed '{targetObject}' ({luaContent.Length} chars) for AppID {gameAppId}");
                return await SyncDlcItemsFromLuaContentAsync(gameAppId, luaContent, cts.Token, baseGameName).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Log($"[SupabaseDlcService] FetchDlcFromStorageLuaInternalAsync error for {gameAppId}: {ex.Message}");
                return new List<DLCItem>();
            }
        }

        public static async Task<List<DLCItem>> SyncDlcItemsFromLuaContentAsync(
            int gameAppId,
            string luaContent,
            CancellationToken ct = default,
            string? baseGameName = null)
        {
            if (gameAppId <= 0 || string.IsNullOrWhiteSpace(luaContent))
                return new List<DLCItem>();

            var dlcEntries = LuaManifestParser.ExtractDlcEntries(luaContent, excludeBaseAppId: gameAppId, baseGameName: baseGameName);
            if (dlcEntries.Count == 0)
            {
                _emptyLuaCheckedAt[gameAppId] = DateTime.UtcNow;
                return new List<DLCItem>();
            }

            var unnamedIds = dlcEntries
                .Where(e => string.IsNullOrWhiteSpace(e.Name))
                .Select(e => e.AppId)
                .ToList();

            var steamNames = new Dictionary<int, string>();
            if (unnamedIds.Count > 0)
            {
                var officialDlcIds = await SteamDlcNameFetcher.FetchOfficialDlcAppIdsAsync(gameAppId, ct).ConfigureAwait(false);
                var idsToLookup = officialDlcIds != null
                    ? unnamedIds.Where(id => officialDlcIds.Contains(id)).ToList()
                    : unnamedIds;

                if (idsToLookup.Count > 0)
                    steamNames = await SteamDlcNameFetcher.FetchDlcNamesAsync(idsToLookup, ct).ConfigureAwait(false);
            }

            var dlcItems = new List<DLCItem>(dlcEntries.Count);
            var now = DateTime.UtcNow;
            foreach (var entry in dlcEntries)
            {
                string dlcName = !string.IsNullOrWhiteSpace(entry.Name)
                    ? entry.Name
                    : (steamNames.TryGetValue(entry.AppId, out var fetchedName) && !string.IsNullOrWhiteSpace(fetchedName)
                        ? fetchedName
                        : string.Empty);

                if (LuaManifestParser.IsPlaceholderDlcName(entry.AppId, dlcName))
                    continue;

                if (LuaManifestParser.IsNonDlcEntry(entry.AppId, dlcName, gameAppId, baseGameName))
                    continue;

                dlcItems.Add(new DLCItem
                {
                    AppId = entry.AppId,
                    Name = dlcName,
                    FetchDate = now
                });
            }

            dlcItems = FilterValidDlcItems(dlcItems, gameAppId, baseGameName);

            if (dlcItems.Count > 0)
            {
                _emptyLuaCheckedAt.TryRemove(gameAppId, out _);
                CacheManager.SaveCachedDlcItems(gameAppId, new List<DLCItem>(dlcItems));
                await UpsertDlcItemsAsync(gameAppId, dlcItems).ConfigureAwait(false);
            }
            else
            {
                _emptyLuaCheckedAt[gameAppId] = DateTime.UtcNow;
            }

            return dlcItems;
        }

        public static async Task<bool> UpsertDlcItemsAsync(int gameAppId, IEnumerable<DLCItem> dlcItems)
        {
            try
            {
                var itemList = new List<object>();
                foreach (var item in dlcItems)
                {
                    itemList.Add(new
                    {
                        game_app_id = gameAppId,
                        dlc_app_id = item.AppId,
                        dlc_name = item.Name,
                        dlc_fetch_date = item.FetchDate
                    });
                }

                string url = $"{SupabaseConfig.SupabaseUrl}/rest/v1/rpc/sync_game_dlc_items";
                var rpcPayload = new
                {
                    p_game_app_id = gameAppId,
                    p_items = itemList
                };
                var contentJson = JsonSerializer.Serialize(rpcPayload);
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(contentJson, Encoding.UTF8, "application/json")
                };
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {SupabaseConfig.AnonKey}");
                request.Headers.TryAddWithoutValidation("apikey", SupabaseConfig.AnonKey);

                using var response = await SharedHttpClient.Instance.SendAsync(request).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    _emptyLuaCheckedAt.TryRemove(gameAppId, out _);
                    CacheManager.SaveCachedDlcItems(gameAppId, new List<DLCItem>(dlcItems));
                }
                return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }
}
