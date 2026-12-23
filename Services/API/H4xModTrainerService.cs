using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.API
{
    public static class H4xModTrainerService
    {
        private const string BaseUrl = "https://h4xmod.com";
        private const string SitemapUrl = "https://h4xmod.com/sitemap.xml";
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private static readonly TimeSpan SitemapCacheTtl = TimeSpan.FromMinutes(30);
        private static readonly SemaphoreSlim SitemapLock = new(1, 1);
        private static readonly HttpClient Http = new(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(25)
        };

        private sealed record SitemapEntry(int Id, string Slug, string Url, string LastMod);

        private static List<SitemapEntry>? _sitemapEntries;
        private static DateTime _sitemapFetchedAt = DateTime.MinValue;
        private static readonly ConcurrentDictionary<string, List<TrainerSourceMatch>> MatchCache = new(StringComparer.OrdinalIgnoreCase);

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

        public static async Task<List<TrainerSourceMatch>> FindTrainersForGameAsync(
            string gameName,
            CancellationToken cancellationToken = default)
        {
            string normalizedTarget = NormalizeForMatch(CleanGameName(gameName));
            if (string.IsNullOrWhiteSpace(normalizedTarget))
                return new List<TrainerSourceMatch>();

            if (MatchCache.TryGetValue(normalizedTarget, out var cached))
                return cached;

            try
            {
                var entries = await GetSitemapEntriesAsync(cancellationToken);
                if (entries.Count == 0)
                    return new List<TrainerSourceMatch>();

                string targetWithoutEdition = NormalizeForMatch(StripEditionSuffix(CleanGameName(gameName)));

                var matched = entries
                    .Select(e => new { Entry = e, Score = ScoreMatch(normalizedTarget, targetWithoutEdition, NormalizeForMatch(e.Slug.Replace('-', ' '))) })
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .ThenByDescending(x => x.Entry.Id)
                    .Take(5)
                    .Select(x => new TrainerSourceMatch
                    {
                        SourceName = "H4xMod",
                        Title = FormatSlugTitle(x.Entry.Slug),
                        PostUrl = x.Entry.Url,
                        Summary = string.IsNullOrWhiteSpace(x.Entry.LastMod)
                            ? "Offline trainer on h4xmod.com"
                            : $"Updated {x.Entry.LastMod} · h4xmod.com",
                        MetaText = x.Entry.LastMod
                    })
                    .ToList();

                MatchCache[normalizedTarget] = matched;
                return matched;
            }
            catch (OperationCanceledException)
            {
                return new List<TrainerSourceMatch>();
            }
            catch (Exception ex)
            {
                Logger.Log($"[H4xModTrainerService] Lookup failed for '{gameName}': {ex.Message}");
                return new List<TrainerSourceMatch>();
            }
        }

        public static async Task<List<TrainerVersionEntry>> ResolveVersionsAsync(
            string postUrl,
            string fallbackTitle,
            CancellationToken cancellationToken = default)
        {
            var results = new List<TrainerVersionEntry>();
            if (string.IsNullOrWhiteSpace(postUrl))
                return results;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, postUrl);
                request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

                using var response = await Http.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return results;

                string html = await response.Content.ReadAsStringAsync(cancellationToken);

                var dlMatch = Regex.Match(html, @"href=[""'](/download\?id=\d+)[""']", RegexOptions.IgnoreCase);
                if (!dlMatch.Success)
                    return results;

                string downloadUrl = $"{BaseUrl}{WebUtility.HtmlDecode(dlMatch.Groups[1].Value)}";
                string title = fallbackTitle;
                string versionLabel = "Latest";
                string fileSize = string.Empty;
                string lastMod = string.Empty;
                string fileNameHint = string.Empty;

                var ldMatch = Regex.Match(
                    html,
                    @"<script[^>]+type=[""']application/ld\+json[""'][^>]*>(.*?)</script>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (ldMatch.Success)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(ldMatch.Groups[1].Value);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                            title = WebUtility.HtmlDecode(nameEl.GetString()!).Trim();
                        if (root.TryGetProperty("softwareVersion", out var verEl) && !string.IsNullOrWhiteSpace(verEl.GetString()))
                            versionLabel = verEl.GetString()!.Trim();
                        if (root.TryGetProperty("fileSize", out var sizeEl) && !string.IsNullOrWhiteSpace(sizeEl.GetString()))
                            fileSize = sizeEl.GetString()!.Trim();
                        if (root.TryGetProperty("dateModified", out var dateEl) && !string.IsNullOrWhiteSpace(dateEl.GetString()))
                        {
                            var rawDate = dateEl.GetString()!;
                            lastMod = rawDate.Length >= 10 ? rawDate[..10] : rawDate;
                        }
                    }
                    catch { }
                }

                var fileMatch = Regex.Match(html, @"<div[^>]*class=[""']small dim[""'][^>]*>([^<]+)</div>", RegexOptions.IgnoreCase);
                if (fileMatch.Success)
                {
                    string metaLine = WebUtility.HtmlDecode(fileMatch.Groups[1].Value).Trim();
                    string firstPart = metaLine.Split('·')[0].Trim();
                    if (firstPart.Contains('.'))
                        fileNameHint = firstPart;
                }

                var metaParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(fileSize)) metaParts.Add(fileSize);
                if (!string.IsNullOrWhiteSpace(lastMod)) metaParts.Add(lastMod);
                metaParts.Add("Offline");

                results.Add(new TrainerVersionEntry
                {
                    SourceName = "H4xMod",
                    Title = title,
                    VersionLabel = versionLabel,
                    DownloadUrl = downloadUrl,
                    RefererUrl = postUrl,
                    FileNameHint = fileNameHint,
                    MetaText = string.Join(" · ", metaParts)
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[H4xModTrainerService] Resolve failed for '{postUrl}': {ex.Message}");
            }

            return results;
        }

        private static async Task<List<SitemapEntry>> GetSitemapEntriesAsync(CancellationToken cancellationToken)
        {
            if (_sitemapEntries != null && (DateTime.UtcNow - _sitemapFetchedAt) < SitemapCacheTtl)
                return _sitemapEntries;

            await SitemapLock.WaitAsync(cancellationToken);
            try
            {
                if (_sitemapEntries != null && (DateTime.UtcNow - _sitemapFetchedAt) < SitemapCacheTtl)
                    return _sitemapEntries;

                using var request = new HttpRequestMessage(HttpMethod.Get, SitemapUrl);
                request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

                using var response = await Http.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return _sitemapEntries ?? new List<SitemapEntry>();

                string xml = await response.Content.ReadAsStringAsync(cancellationToken);
                var list = new List<SitemapEntry>();

                foreach (Match urlBlock in Regex.Matches(xml, @"<url>(.*?)</url>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
                {
                    string block = urlBlock.Groups[1].Value;
                    var locMatch = Regex.Match(block, @"<loc>\s*(https://h4xmod\.com/trainer\?id=(\d+)(?:&amp;|&)n=([^<&\s]+))\s*</loc>", RegexOptions.IgnoreCase);
                    if (!locMatch.Success)
                        continue;

                    int id = int.Parse(locMatch.Groups[2].Value);
                    string slug = WebUtility.HtmlDecode(locMatch.Groups[3].Value).Trim();
                    string url = WebUtility.HtmlDecode(locMatch.Groups[1].Value).Trim();
                    var modMatch = Regex.Match(block, @"<lastmod>\s*([^<\s]+)\s*</lastmod>", RegexOptions.IgnoreCase);
                    string lastMod = modMatch.Success ? modMatch.Groups[1].Value.Trim() : string.Empty;

                    list.Add(new SitemapEntry(id, slug, url, lastMod));
                }

                _sitemapEntries = list;
                _sitemapFetchedAt = DateTime.UtcNow;
                return list;
            }
            finally
            {
                SitemapLock.Release();
            }
        }

        private static int ScoreMatch(string targetExact, string targetWithoutEdition, string slugNorm)
        {
            if (string.IsNullOrWhiteSpace(slugNorm))
                return 0;

            if (string.Equals(slugNorm, targetExact, StringComparison.Ordinal))
                return 100;

            if (!string.IsNullOrWhiteSpace(targetWithoutEdition) &&
                string.Equals(slugNorm, targetWithoutEdition, StringComparison.Ordinal))
                return 90;

            // Match DLC/update slug variants (e.g. "hollow knight silksong" -> "hollow knight silksong sea of sorrow")
            if (targetExact.Length >= 4 && slugNorm.StartsWith(targetExact + " ", StringComparison.Ordinal))
                return 75;

            if (!string.IsNullOrWhiteSpace(targetWithoutEdition) &&
                targetWithoutEdition.Length >= 4 &&
                slugNorm.StartsWith(targetWithoutEdition + " ", StringComparison.Ordinal))
                return 65;

            return 0;
        }

        private static string FormatSlugTitle(string slug)
        {
            string spaced = Regex.Replace(slug, @"[-_]+", " ").Trim();
            return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spaced);
        }

        private static string CleanGameName(string name)
            => string.IsNullOrWhiteSpace(name) ? string.Empty : Regex.Replace(name, @"[™®©]", string.Empty).Trim();

        private static string StripEditionSuffix(string value)
        {
            string result = value.Trim();
            foreach (var suffix in EditionSuffixes)
                result = Regex.Replace(result, $@"\b{Regex.Escape(suffix)}\b", string.Empty, RegexOptions.IgnoreCase).Trim();
            return result;
        }

        private static string NormalizeForMatch(string value)
            => Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
    }
}
