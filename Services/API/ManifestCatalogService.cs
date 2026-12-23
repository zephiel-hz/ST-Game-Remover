using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager
{
    public class DownloadedGameFile
    {
        public string FileName { get; set; } = string.Empty;
        public byte[] Bytes { get; set; } = Array.Empty<byte>();
    }

    public static class ManifestCatalogService
    {
        private class SteamAppDetailsResponse
        {
            public string Name { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string Genre { get; set; } = string.Empty;
            public string MinimumRequirements { get; set; } = string.Empty;
            public string RecommendedRequirements { get; set; } = string.Empty;
            public bool IsAdult { get; set; } = false;
        }

        /// <summary>
        /// Uploads each game file into folder {appId}/ on Supabase Storage,
        /// fetches Steam metadata, and inserts a new record into public.hzmanifest_files.
        /// </summary>
        public static async Task<(bool success, string message, string gameName)> UploadFolderToSupabaseAsync(
            int appId,
            List<DownloadedGameFile> files,
            Action<string>? statusCallback = null,
            string? fallbackGameName = null,
            bool? isDenuvoOverride = null)
        {
            if (files == null || files.Count == 0)
            {
                return (false, "No valid files to upload.", string.Empty);
            }

            // Enforce requirement: non-Denuvo games must only have Lua files uploaded.
            bool isDenuvo = isDenuvoOverride ?? false;
            if (!isDenuvo)
            {
                files = files.Where(f => f.FileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (files.Count == 0)
            {
                return (false, "No valid files to upload.", string.Empty);
            }

            statusCallback?.Invoke("Uploading files & registering catalog on server...");
            try
            {
                using var respJson = System.Text.Json.JsonDocument.Parse(
                    await SteamPluginManager.Services.API.EdgeFunctionClient.PostJsonAsync(
                        "publish-requested-manifest",
                        new
                        {
                            appId,
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            isDenuvo,
                            fallbackGameName = fallbackGameName ?? string.Empty,
                            files = files.Select(f => new
                            {
                                fileName = f.FileName,
                                contentBase64 = Convert.ToBase64String(f.Bytes)
                            }).ToList()
                        }));

                string gameName = respJson.RootElement.TryGetProperty("gameName", out var nameEl)
                    ? (nameEl.GetString() ?? fallbackGameName ?? $"AppID {appId}")
                    : (fallbackGameName ?? $"AppID {appId}");

                Logger.Log($"[ManifestCatalogService] ✓ Successfully published '{gameName}' (AppID: {appId}) via Edge Function");

                try
                {
                    var luaFile = files.FirstOrDefault(f => string.Equals(Path.GetFileName(f.FileName), $"{appId}.lua", StringComparison.OrdinalIgnoreCase))
                                  ?? files.FirstOrDefault(f => f.FileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase));
                    if (luaFile != null && luaFile.Bytes.Length > 0)
                    {
                        string luaText = Encoding.UTF8.GetString(luaFile.Bytes);
                        await SteamPluginManager.Services.API.SupabaseDlcService.SyncDlcItemsFromLuaContentAsync(appId, luaText);
                    }
                }
                catch (Exception dlcEx)
                {
                    Logger.Log($"[ManifestCatalogService] Non-fatal DLC sync error on publish for {appId}: {dlcEx.Message}");
                }

                return (true, "Success", gameName);
            }
            catch (Exception ex)
            {
                Logger.Log($"[ManifestCatalogService] Publish error for AppID {appId}: {ex.Message}");
                return (false, ex.Message, fallbackGameName ?? string.Empty);
            }
        }

        public static async Task<(bool success, string message, string gameName)> RegisterUploadedFolderAsync(
            int appId,
            long totalBytes,
            Action<string>? statusCallback = null,
            string? fallbackGameName = null)
        {
            if (appId <= 0)
            {
                return (false, "Invalid AppID.", string.Empty);
            }

            statusCallback?.Invoke("Fetching game metadata from Steam...");
            var steamData = await FetchSteamDetailsAsync(appId);
            string gameName = string.IsNullOrWhiteSpace(steamData.Name) || steamData.Name == $"AppID {appId}"
                ? (!string.IsNullOrWhiteSpace(fallbackGameName) ? fallbackGameName : $"AppID {appId}")
                : steamData.Name;

            statusCallback?.Invoke("Registering game to catalog...");
            try
            {
                await SteamPluginManager.Services.API.EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "register-manifest-folder",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        appId,
                        totalBytes,
                        gameName,
                        description = steamData.Description,
                        genre = steamData.Genre,
                        isAdult = steamData.IsAdult,
                        minimumRequirements = steamData.MinimumRequirements,
                        recommendedRequirements = steamData.RecommendedRequirements
                    },
                    requireAdminSecret: true);

                Logger.Log($"[ManifestCatalogService] ✓ Successfully registered '{gameName}' (AppID: {appId}) into hzmanifest_files");
                return (true, "Success", gameName);
            }
            catch (Exception ex)
            {
                Logger.Log($"[ManifestCatalogService] Failed to register AppID {appId}: {ex.Message}");
                return (false, $"Failed to save catalog record: {ex.Message}", gameName);
            }
        }

        private static readonly string[] ExcludedCategoryKeywords = new[]
        {
            "achievement", "achievements", "camera", "controller", "cloud",
            "workshop", "trading cards", "anti-cheat", "remote play",
            "vr", "virtual reality", "soundtrack", "stats", "caption",
            "subtitle", "level editor", "mod", "controller support", "steam",
            "in-app purchases", "difficult", "includes", "recommended",
            "early access", "partial controller support", "full controller support",
            "remote play together", "cross-platform", "leaderboard",
            "multi-player", // Exclude generic multiplayer, keep co-op and single-player
            // Input related
            "mouse", "keyboard", "gamepad", "joystick", "touch", "steam controller",
            "partial keyboard support", "full keyboard support", "partial mouse support",
            "full mouse support", "partial gamepad support", "full gamepad support",
            // Audio related
            "volume", "stereo", "surround", "dolby", "mono", "audio", "sound",
            "headphone", "speaker", "volume levels",
            // Other accessibility/feature tags
            "family sharing", "save anytime", "saved anytime", "hdr", "adjustable text size",
            "color blind", "color alternative", "narrated game menus", 
            "playable without timed input", "timed input"
        };

        private static bool IsRelevantCategory(string? description)
        {
            if (string.IsNullOrWhiteSpace(description))
                return false;

            string lower = description.ToLowerInvariant();
            if (lower.Contains("horror"))
                return true;

            foreach (var kw in ExcludedCategoryKeywords)
            {
                if (lower.Contains(kw))
                    return false;
            }

            return true;
        }

        private static async Task<List<string>> GetSteamPageTagsAsync(int appId)
        {
            var tags = new List<string>();
            try
            {
                var client = SharedHttpClient.Instance;
                string url = $"https://store.steampowered.com/app/{appId}/";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("Cookie", "birthtime=568022401; mature_content=1");
                using var res = await client.SendAsync(req);
                if (!res.IsSuccessStatusCode)
                    return tags;

                var html = await res.Content.ReadAsStringAsync();
                var matches = Regex.Matches(html, @"<a\b([^>]*)class=""([^""]*app_tag[^""]*)""([^>]*)>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in matches)
                {
                    string classAttr = m.Groups[2].Value;
                    if (classAttr.IndexOf("add_button", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    string rawText = m.Groups[4].Value;
                    string cleanText = Regex.Replace(rawText, @"<[^>]+>", string.Empty);
                    cleanText = System.Net.WebUtility.HtmlDecode(cleanText).Trim();

                    if (!string.IsNullOrWhiteSpace(cleanText) && cleanText != "+" && !seen.Contains(cleanText))
                    {
                        seen.Add(cleanText);
                        tags.Add(cleanText);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[ManifestCatalogService] Error fetching Steam page tags for {appId}: {ex.Message}");
            }
            return tags;
        }

        private static string CleanHtmlTags(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            // Remove <br/> and <br > tags -> newline (matching fetch_steam_requirements.py)
            string cleaned = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            // Remove all other HTML tags
            cleaned = Regex.Replace(cleaned, @"<[^>]+>", string.Empty);
            // Clean up entities and whitespace
            cleaned = System.Net.WebUtility.HtmlDecode(cleaned);
            return cleaned.Trim();
        }

        private static async Task<SteamAppDetailsResponse> FetchSteamDetailsAsync(int appId)
        {
            var result = new SteamAppDetailsResponse
            {
                Name = $"AppID {appId}"
            };

            var collectedGenres = new List<string>();

            try
            {
                var client = SharedHttpClient.Instance;
                string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&cc=US&l=english";
                using var res = await client.GetAsync(url);
                if (res.IsSuccessStatusCode)
                {
                    var content = await res.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(content);

                    JsonElement appElement = default;
                    bool hasAppElement = false;

                    // 1. Try matching the exact appId string first
                    if (doc.RootElement.TryGetProperty(appId.ToString(), out appElement))
                    {
                        hasAppElement = true;
                    }
                    else
                    {
                        // Fallback: Steam API sometimes redirects regional or bundle appids,
                        // returning a different root key (e.g. 3575180 instead of 2668510 for Red Dead Redemption).
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (prop.Value.TryGetProperty("success", out var sEl) && sEl.GetBoolean())
                            {
                                appElement = prop.Value;
                                hasAppElement = true;
                                break;
                            }
                        }
                    }

                    if (hasAppElement &&
                        appElement.TryGetProperty("success", out var successEl) &&
                        successEl.GetBoolean() &&
                        appElement.TryGetProperty("data", out var dataEl))
                    {
                        if (dataEl.TryGetProperty("name", out var nameEl))
                            result.Name = nameEl.GetString() ?? result.Name;

                        if (dataEl.TryGetProperty("short_description", out var descEl))
                            result.Description = descEl.GetString() ?? "";

                        // 1. Official genres from data.genres (reference: refresh_game_genres.py and update_is_adult_field.py)
                        var officialGenres = new List<string>();
                        if (dataEl.TryGetProperty("genres", out var genresArr) && genresArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var g in genresArr.EnumerateArray())
                            {
                                if (g.TryGetProperty("description", out var gDesc))
                                {
                                    var val = gDesc.GetString()?.Trim();
                                    if (!string.IsNullOrWhiteSpace(val))
                                    {
                                        officialGenres.Add(val);
                                        collectedGenres.Add(val);
                                    }
                                }
                            }
                        }

                        // 2. Categories from data.categories filtered by IsRelevantCategory (reference: refresh_game_genres.py)
                        if (dataEl.TryGetProperty("categories", out var catArr) && catArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var c in catArr.EnumerateArray())
                            {
                                if (c.TryGetProperty("description", out var cDesc))
                                {
                                    var val = cDesc.GetString()?.Trim();
                                    if (!string.IsNullOrWhiteSpace(val) && IsRelevantCategory(val))
                                    {
                                        collectedGenres.Add(val);
                                    }
                                }
                            }
                        }

                        // 3. User-defined tags from store page HTML filtered by IsRelevantCategory (reference: refresh_game_genres.py)
                        var pageTags = await GetSteamPageTagsAsync(appId);
                        foreach (var tag in pageTags)
                        {
                            if (IsRelevantCategory(tag))
                            {
                                collectedGenres.Add(tag);
                            }
                        }

                        // De-duplicate genres while preserving order (reference: refresh_game_genres.py)
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var genresFiltered = new List<string>();
                        foreach (var item in collectedGenres)
                        {
                            if (!string.IsNullOrWhiteSpace(item) && !seen.Contains(item))
                            {
                                genresFiltered.Add(item);
                                seen.Add(item);
                            }
                        }
                        result.Genre = string.Join(", ", genresFiltered);

                        // 4. System requirements (reference: fetch_steam_requirements.py)
                        if (dataEl.TryGetProperty("pc_requirements", out var pcReqEl) && pcReqEl.ValueKind == JsonValueKind.Object)
                        {
                            if (pcReqEl.TryGetProperty("minimum", out var minEl))
                                result.MinimumRequirements = CleanHtmlTags(minEl.GetString());

                            if (pcReqEl.TryGetProperty("recommended", out var recEl))
                                result.RecommendedRequirements = CleanHtmlTags(recEl.GetString());
                        }

                        // 5. Is Adult detection (exact reference: update_is_adult_field.py)
                        // Uses ONLY content_descriptors [3, 4] and official Steam store genres (not community tags)
                        bool isAdult = false;

                        // Check content descriptors: IDs 3 = Sexual Content, 4 = Nudity
                        if (dataEl.TryGetProperty("content_descriptors", out var cdEl) && cdEl.ValueKind == JsonValueKind.Object)
                        {
                            if (cdEl.TryGetProperty("ids", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var id in idsEl.EnumerateArray())
                                {
                                    if (id.TryGetInt32(out int cid) && (cid == 3 || cid == 4))
                                    {
                                        isAdult = true;
                                        break;
                                    }
                                }
                            }
                        }

                        // Check ONLY official genres (not user tags) for adult keywords
                        if (!isAdult && officialGenres.Count > 0)
                        {
                            var adultKeywords = new[] { "nudity", "sexual content", "erotic", "adults only" };
                            string genresLower = string.Join(", ", officialGenres).ToLowerInvariant();
                            if (adultKeywords.Any(kw => genresLower.Contains(kw)))
                            {
                                isAdult = true;
                            }
                        }

                        result.IsAdult = isAdult;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[ManifestCatalogService] Error fetching Steam details for {appId}: {ex.Message}");
            }

            // Fallback: If name or genre is still missing, scrape the Steam store page directly
            if (string.IsNullOrWhiteSpace(result.Name) || result.Name == $"AppID {appId}" || string.IsNullOrWhiteSpace(result.Genre))
            {
                await EnrichFromSteamStorePageAsync(appId, result);
            }

            return result;
        }

        private static async Task EnrichFromSteamStorePageAsync(int appId, SteamAppDetailsResponse result)
        {
            try
            {
                var client = SharedHttpClient.Instance;
                string storeUrl = $"https://store.steampowered.com/app/{appId}/";
                using var req = new HttpRequestMessage(HttpMethod.Get, storeUrl);
                req.Headers.Add("Cookie", "birthtime=568022401; mature_content=1");
                using var res = await client.SendAsync(req);
                if (!res.IsSuccessStatusCode) return;

                var html = await res.Content.ReadAsStringAsync();

                // Extract Game Name if missing
                if (string.IsNullOrWhiteSpace(result.Name) || result.Name == $"AppID {appId}")
                {
                    var nameMatch = Regex.Match(html, @"<div[^>]*class=['""]apphub_AppName['""][^>]*>([^<]+)</div>", RegexOptions.IgnoreCase);
                    if (nameMatch.Success)
                    {
                        result.Name = System.Net.WebUtility.HtmlDecode(nameMatch.Groups[1].Value.Trim());
                    }
                    else
                    {
                        var titleMatch = Regex.Match(html, @"<meta[^>]*property=['""]og:title['""][^>]*content=['""]([^'""]+)['""]", RegexOptions.IgnoreCase);
                        if (titleMatch.Success)
                        {
                            result.Name = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim());
                        }
                    }
                }

                // Extract Description if missing
                if (string.IsNullOrWhiteSpace(result.Description))
                {
                    var descMatch = Regex.Match(html, @"<div[^>]*class=['""]game_description_snippet['""][^>]*>([^<]+)</div>", RegexOptions.IgnoreCase);
                    if (descMatch.Success)
                    {
                        result.Description = System.Net.WebUtility.HtmlDecode(descMatch.Groups[1].Value.Trim());
                    }
                }

                // Extract Genre if missing (using IsRelevantCategory and user-defined tags)
                if (string.IsNullOrWhiteSpace(result.Genre))
                {
                    var pageTags = await GetSteamPageTagsAsync(appId);
                    var relevantTags = pageTags.Where(IsRelevantCategory).ToList();
                    if (relevantTags.Count > 0)
                    {
                        result.Genre = string.Join(", ", relevantTags);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[ManifestCatalogService] Error scraping Steam store page for {appId}: {ex.Message}");
            }
        }

        private static string FormatFileSize(long bytes)
        {
            const long KB = 1024;
            const long MB = KB * 1024;
            const long GB = MB * 1024;

            if (bytes >= GB)
                return $"{(double)bytes / GB:F2} GB";
            if (bytes >= MB)
                return $"{(double)bytes / MB:F2} MB";
            if (bytes >= KB)
                return $"{(double)bytes / KB:F2} KB";

            return $"{bytes} B";
        }
    }
}
