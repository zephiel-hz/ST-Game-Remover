using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.API
{
    public static class SteamDlcNameFetcher
    {
        private const string SteamApiUrl = "https://store.steampowered.com/api/appdetails";
        private const int MaxConcurrentRequests = 4;
        private const int MaxLookupsPerBatch = 60;

        public static async Task<HashSet<int>?> FetchOfficialDlcAppIdsAsync(int gameAppId, CancellationToken ct = default)
        {
            if (gameAppId <= 0)
                return null;

            try
            {
                string url = $"{SteamApiUrl}?appids={gameAppId}&filters=basic&l=english";
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(6));

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");

                using var response = await SharedHttpClient.Instance.SendAsync(req, reqCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return null;

                var content = await response.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(content);
                if (!document.RootElement.TryGetProperty(gameAppId.ToString(), out var appElement))
                    return null;

                if (!appElement.TryGetProperty("success", out var successElement) || !successElement.GetBoolean())
                    return null;

                if (!appElement.TryGetProperty("data", out var dataElement))
                    return null;

                var dlcIds = new HashSet<int>();
                if (dataElement.TryGetProperty("dlc", out var dlcElement) && dlcElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in dlcElement.EnumerateArray())
                    {
                        if (el.TryGetInt32(out int id) && id > 0)
                            dlcIds.Add(id);
                    }
                }

                return dlcIds;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<Dictionary<int, string>> FetchDlcNamesAsync(IEnumerable<int> dlcAppIds, CancellationToken ct = default)
        {
            var result = new ConcurrentDictionary<int, string>();
            // ponytail: cap unnamed Steam lookups at 60 per manifest to prevent rate-limiting on large catalogs
            var ids = dlcAppIds.Where(id => id > 0).Distinct().Take(MaxLookupsPerBatch).ToList();
            if (ids.Count == 0)
                return new Dictionary<int, string>();

            var httpClient = SharedHttpClient.Instance;
            using var gate = new SemaphoreSlim(MaxConcurrentRequests);

            var tasks = ids.Select(async id =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string url = $"{SteamApiUrl}?appids={id}&filters=basic&l=english";
                    using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    reqCts.CancelAfter(TimeSpan.FromSeconds(5));

                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");

                    using var response = await httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        return;

                    var content = await response.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
                    using var document = JsonDocument.Parse(content);
                    if (!document.RootElement.TryGetProperty(id.ToString(), out var appElement))
                        return;

                    if (!appElement.TryGetProperty("success", out var successElement) || !successElement.GetBoolean())
                        return;

                    if (!appElement.TryGetProperty("data", out var dataElement))
                        return;

                    // Only accept true Steam DLC entries (exclude base games, demos, tools, configs, etc.)
                    if (dataElement.TryGetProperty("type", out var typeElement))
                    {
                        var appType = typeElement.GetString();
                        if (!string.IsNullOrWhiteSpace(appType) &&
                            !string.Equals(appType, "dlc", StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                    }

                    if (dataElement.TryGetProperty("name", out var nameElement))
                    {
                        var name = nameElement.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(name))
                            result[id] = name;
                    }
                }
                catch
                {
                    // Safely ignore timeouts/rate limits
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
            return new Dictionary<int, string>(result);
        }
    }
}
