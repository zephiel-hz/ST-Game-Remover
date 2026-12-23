using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.API
{
    public sealed class FlingTrainerInfo
    {
        public int PostId { get; init; }
        public string Title { get; init; } = string.Empty;
        public string PostUrl { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
    }

    public sealed class TrainerSourceMatch
    {
        public string SourceName { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string PostUrl { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public string MetaText { get; init; } = string.Empty;
    }

    public sealed class TrainerVersionEntry
    {
        public string SourceName { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string VersionLabel { get; init; } = string.Empty;
        public string DownloadUrl { get; init; } = string.Empty;
        public string RefererUrl { get; init; } = string.Empty;
        public string FileNameHint { get; init; } = string.Empty;
        public string MetaText { get; init; } = string.Empty;
    }

    public static class FlingTrainerService
    {
        private const string PostsEndpoint = "https://flingtrainer.com/wp-json/wp/v2/posts";
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private static readonly ConcurrentDictionary<string, FlingTrainerInfo?> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly CookieContainer FlingCookies = new();
        private static readonly HttpClient FlingHttpClient = new(new HttpClientHandler
        {
            CookieContainer = FlingCookies,
            UseCookies = true,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(45)
        };

        private static readonly string[] EditionSuffixes =
        {
            "game of the year edition",
            "definitive edition",
            "complete edition",
            "ultimate edition",
            "deluxe edition",
            "enhanced edition",
            "remastered",
            "goty"
        };

        public static async Task<FlingTrainerInfo?> FindTrainerForGameAsync(
            string gameName,
            CancellationToken cancellationToken = default)
        {
            string normalizedQuery = CleanGameName(gameName);
            if (string.IsNullOrWhiteSpace(normalizedQuery))
                return null;

            if (Cache.TryGetValue(normalizedQuery, out var cached))
                return cached;

            try
            {
                string url = $"{PostsEndpoint}?search={Uri.EscapeDataString(normalizedQuery)}&per_page=10&_fields=id,title,link,excerpt";
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

                using var response = await FlingHttpClient.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return null;

                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return null;

                var candidates = new List<FlingTrainerInfo>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    int id = item.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int parsedId) ? parsedId : 0;
                    string title = item.TryGetProperty("title", out var titleEl) && titleEl.TryGetProperty("rendered", out var titleRendered)
                        ? WebUtility.HtmlDecode(titleRendered.GetString() ?? string.Empty).Trim()
                        : string.Empty;
                    string link = item.TryGetProperty("link", out var linkEl) ? (linkEl.GetString() ?? string.Empty).Trim() : string.Empty;
                    string excerptHtml = item.TryGetProperty("excerpt", out var excEl) && excEl.TryGetProperty("rendered", out var excRendered)
                        ? excRendered.GetString() ?? string.Empty
                        : string.Empty;

                    if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link))
                        continue;

                    string summary = StripHtml(WebUtility.HtmlDecode(excerptHtml));
                    candidates.Add(new FlingTrainerInfo
                    {
                        PostId = id,
                        Title = title,
                        PostUrl = link,
                        Summary = summary
                    });
                }

                var match = SelectBestMatch(normalizedQuery, candidates);
                Cache[normalizedQuery] = match;
                return match;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Logger.Log($"[FlingTrainerService] Lookup failed for '{gameName}': {ex.Message}");
                return null;
            }
        }

        public static async Task<string?> ResolveDownloadUrlAsync(
            string postUrl,
            CancellationToken cancellationToken = default)
        {
            var versions = await ResolveAllVersionsAsync(postUrl, cancellationToken);
            return versions.Count > 0 ? versions[0].DownloadUrl : null;
        }

        public static async Task<List<TrainerVersionEntry>> ResolveAllVersionsAsync(
            string postUrl,
            CancellationToken cancellationToken = default)
        {
            var results = new List<TrainerVersionEntry>();
            if (string.IsNullOrWhiteSpace(postUrl))
                return results;

            using var request = new HttpRequestMessage(HttpMethod.Get, postUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

            using var response = await FlingHttpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return results;

            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match match in Regex.Matches(
                html,
                @"<a[^>]+href=[""'](https://flingtrainer\.com/downloads/[^""']+)[""'][^>]*>(.*?)</a>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                string url = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
                if (string.IsNullOrWhiteSpace(url) || !seen.Add(url))
                    continue;

                string label = StripHtml(WebUtility.HtmlDecode(match.Groups[2].Value));
                if (string.IsNullOrWhiteSpace(label))
                    label = "FLiNG Trainer";

                var verMatch = Regex.Match(label, @"(v\d+(?:\.\d+)+(?:[-+]\w[\w.\-]*)?)", RegexOptions.IgnoreCase);
                string versionLabel = verMatch.Success ? verMatch.Groups[1].Value : (results.Count == 0 ? "Latest" : "Older");

                results.Add(new TrainerVersionEntry
                {
                    SourceName = "FLiNG",
                    Title = label.Replace('.', ' ').Trim(),
                    VersionLabel = versionLabel,
                    DownloadUrl = url,
                    RefererUrl = postUrl,
                    FileNameHint = string.Empty,
                    MetaText = results.Count == 0 ? "Newest on FLiNG" : "Previous version"
                });
            }

            return results;
        }

        public static async Task<string> GetSuggestedFileNameAsync(
            string downloadUrl,
            string fallbackTitle,
            string? refererUrl = null,
            CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            if (!string.IsNullOrWhiteSpace(refererUrl))
                request.Headers.Referrer = new Uri(refererUrl);

            using var response = await FlingHttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            return ResolveDownloadFileName(response, fallbackTitle);
        }

        public static async Task DownloadTrainerToFileAsync(
            string downloadUrl,
            string destinationFilePath,
            string? refererUrl = null,
            CancellationToken cancellationToken = default)
        {
            string? directory = Path.GetDirectoryName(destinationFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            if (!string.IsNullOrWhiteSpace(refererUrl))
                request.Headers.Referrer = new Uri(refererUrl);

            using var response = await FlingHttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var fileStream = new FileStream(destinationFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await sourceStream.CopyToAsync(fileStream, cancellationToken);
        }

        private static FlingTrainerInfo? SelectBestMatch(string targetGameName, List<FlingTrainerInfo> candidates)
        {
            string targetExact = NormalizeForMatch(targetGameName);
            string targetWithoutEdition = NormalizeForMatch(StripEditionSuffix(targetGameName));

            foreach (var candidate in candidates)
            {
                string trainerBase = StripTrainerSuffix(candidate.Title);
                if (string.Equals(NormalizeForMatch(trainerBase), targetExact, StringComparison.Ordinal))
                    return candidate;
            }

            if (!string.IsNullOrWhiteSpace(targetWithoutEdition))
            {
                foreach (var candidate in candidates)
                {
                    string trainerBase = StripEditionSuffix(StripTrainerSuffix(candidate.Title));
                    if (string.Equals(NormalizeForMatch(trainerBase), targetWithoutEdition, StringComparison.Ordinal))
                        return candidate;
                }
            }

            return null;
        }

        private static string CleanGameName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;

            return Regex.Replace(name, @"[™®©]", string.Empty).Trim();
        }

        private static string StripTrainerSuffix(string title)
            => Regex.Replace(title, @"\s+Trainer(?:\s*\(.*\))?$", string.Empty, RegexOptions.IgnoreCase).Trim();

        private static string StripEditionSuffix(string value)
        {
            string result = value.Trim();
            foreach (var suffix in EditionSuffixes)
            {
                result = Regex.Replace(result, $@"\b{Regex.Escape(suffix)}\b", string.Empty, RegexOptions.IgnoreCase).Trim();
            }
            return result;
        }

        private static string NormalizeForMatch(string value)
            => Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

        private static string StripHtml(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return string.Empty;

            string withoutTags = Regex.Replace(html, @"<[^>]+>", " ");
            return Regex.Replace(withoutTags, @"\s+", " ").Trim();
        }

        private static string ResolveDownloadFileName(HttpResponseMessage response, string fallbackTitle)
        {
            string? fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName;

            if (string.IsNullOrWhiteSpace(fileName) && response.RequestMessage?.RequestUri != null)
            {
                string absPath = response.RequestMessage.RequestUri.AbsolutePath;
                string pathFile = Path.GetFileName(Uri.UnescapeDataString(absPath));
                if (!string.IsNullOrWhiteSpace(pathFile) && pathFile.Contains('.'))
                {
                    fileName = pathFile;
                }
                else
                {
                    var query = response.RequestMessage.RequestUri.Query;
                    var pathMatch = Regex.Match(query, @"[?&]path=([^&]+)", RegexOptions.IgnoreCase);
                    if (pathMatch.Success)
                    {
                        string decodedPath = Uri.UnescapeDataString(pathMatch.Groups[1].Value);
                        fileName = Path.GetFileName(decodedPath);
                    }
                }
            }

            fileName = fileName?.Trim('"', ' ');
            if (string.IsNullOrWhiteSpace(fileName))
            {
                string safeBase = string.Concat(fallbackTitle.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
                fileName = string.IsNullOrWhiteSpace(safeBase) ? "FLiNG-Trainer.zip" : $"{safeBase}.zip";
            }

            return Path.GetFileName(fileName);
        }
    }
}
