using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace SteamPluginManager.Services.API
{
    public sealed record SteamTrendingSignal(
        int AppId,
        string SourceKind,
        int Rank,
        int ConcurrentPlayers = 0,
        int PeakPlayers = 0);

    public sealed record SteamTrendingEntry(
        int AppId,
        double Score,
        string PrimarySource,
        int BestRank,
        int ConcurrentPlayers,
        int PeakPlayers,
        int SourceCount,
        string BadgeText);

    public sealed record TrendingMatchResult<T>(T Item, SteamTrendingEntry? Trending);

    public static class SteamTrendingMatcher
    {
        public const string SourceTopSeller = "TopSeller";
        public const string SourceConcurrent = "Concurrent";
        public const string SourceMostPlayed = "MostPlayed";
        public const string SourceNewRelease = "NewRelease";
        public const string SourceSteamSpy2Weeks = "SteamSpy2Weeks";
        public const string SourceSpecial = "Special";

        public static List<SteamTrendingSignal> ParseSteamFeaturedCategoriesJson(string? json)
        {
            var signals = new List<SteamTrendingSignal>();
            if (string.IsNullOrWhiteSpace(json))
                return signals;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return signals;

                ParseFeaturedBucket(doc.RootElement, "top_sellers", SourceTopSeller, signals);
                ParseFeaturedBucket(doc.RootElement, "new_releases", SourceNewRelease, signals);
                ParseFeaturedBucket(doc.RootElement, "specials", SourceSpecial, signals);
            }
            catch { }

            return signals;
        }

        private static void ParseFeaturedBucket(JsonElement root, string sectionKey, string sourceKind, List<SteamTrendingSignal> target)
        {
            if (!root.TryGetProperty(sectionKey, out var section)
                || section.ValueKind != JsonValueKind.Object
                || !section.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var seen = new HashSet<int>();
            int rank = 1;
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                if (item.TryGetProperty("id", out var idEl) && TryReadInt(idEl, out int appId) && appId > 0 && seen.Add(appId))
                {
                    target.Add(new SteamTrendingSignal(appId, sourceKind, rank++));
                }
            }
        }

        public static List<SteamTrendingSignal> ParseSteamChartsRanksJson(string? json, string sourceKind)
        {
            var signals = new List<SteamTrendingSignal>();
            if (string.IsNullOrWhiteSpace(json))
                return signals;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("response", out var resp)
                    || resp.ValueKind != JsonValueKind.Object
                    || !resp.TryGetProperty("ranks", out var ranks)
                    || ranks.ValueKind != JsonValueKind.Array)
                {
                    return signals;
                }

                int fallbackRank = 1;
                foreach (var row in ranks.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object)
                        continue;

                    if (!row.TryGetProperty("appid", out var appEl) || !TryReadInt(appEl, out int appId) || appId <= 0)
                        continue;

                    int rank = row.TryGetProperty("rank", out var rankEl) && TryReadInt(rankEl, out int r) && r > 0
                        ? r
                        : fallbackRank;
                    fallbackRank++;

                    int concurrent = row.TryGetProperty("concurrent_in_game", out var ccuEl) && TryReadInt(ccuEl, out int ccu) && ccu > 0
                        ? ccu
                        : 0;
                    int peak = row.TryGetProperty("peak_in_game", out var peakEl) && TryReadInt(peakEl, out int p) && p > 0
                        ? p
                        : 0;

                    signals.Add(new SteamTrendingSignal(appId, sourceKind, rank, concurrent, peak));
                }
            }
            catch { }

            return signals;
        }

        public static List<SteamTrendingSignal> ParseSteamSpyTop100Json(string? json)
        {
            var signals = new List<SteamTrendingSignal>();
            if (string.IsNullOrWhiteSpace(json))
                return signals;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return signals;

                int rank = 1;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!int.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int appId) || appId <= 0)
                        continue;

                    int concurrent = 0;
                    if (prop.Value.ValueKind == JsonValueKind.Object
                        && prop.Value.TryGetProperty("ccu", out var ccuEl)
                        && TryReadInt(ccuEl, out int ccu)
                        && ccu > 0)
                    {
                        concurrent = ccu;
                    }

                    signals.Add(new SteamTrendingSignal(appId, SourceSteamSpy2Weeks, rank++, concurrent));
                }
            }
            catch { }

            return signals;
        }

        public static List<SteamTrendingEntry> MergeAndRank(IEnumerable<SteamTrendingSignal> signals)
        {
            if (signals == null)
                return new List<SteamTrendingEntry>();

            var byApp = new Dictionary<int, List<SteamTrendingSignal>>();
            foreach (var sig in signals)
            {
                if (sig.AppId <= 0 || string.IsNullOrWhiteSpace(sig.SourceKind))
                    continue;
                if (!byApp.TryGetValue(sig.AppId, out var list))
                {
                    list = new List<SteamTrendingSignal>();
                    byApp[sig.AppId] = list;
                }
                list.Add(sig);
            }

            var results = new List<SteamTrendingEntry>(byApp.Count);
            foreach (var (appId, appSignals) in byApp)
            {
                var bestBySource = new Dictionary<string, SteamTrendingSignal>(StringComparer.Ordinal);
                int maxConcurrent = 0;
                int maxPeak = 0;
                int bestRank = int.MaxValue;

                foreach (var s in appSignals)
                {
                    int rank = Math.Max(1, s.Rank);
                    if (rank < bestRank) bestRank = rank;
                    if (s.ConcurrentPlayers > maxConcurrent) maxConcurrent = s.ConcurrentPlayers;
                    if (s.PeakPlayers > maxPeak) maxPeak = s.PeakPlayers;

                    if (!bestBySource.TryGetValue(s.SourceKind, out var existing) || rank < Math.Max(1, existing.Rank))
                        bestBySource[s.SourceKind] = s;
                }

                double score = 0;
                string primarySource = SourceSteamSpy2Weeks;
                double highestContribution = -1;

                foreach (var (kind, sig) in bestBySource)
                {
                    int rank = Math.Max(1, sig.Rank);
                    double contrib = kind switch
                    {
                        SourceTopSeller => Math.Max(200.0, 1000.0 - (rank - 1) * 18.0),
                        SourceConcurrent => Math.Max(150.0, 820.0 - (rank - 1) * 6.0) + Math.Min(120.0, Math.Max(maxConcurrent, sig.ConcurrentPlayers) / 1000.0),
                        SourceMostPlayed => Math.Max(120.0, 760.0 - (rank - 1) * 5.0),
                        SourceNewRelease => Math.Max(150.0, 680.0 - (rank - 1) * 12.0),
                        SourceSteamSpy2Weeks => Math.Max(100.0, 520.0 - (rank - 1) * 3.0),
                        SourceSpecial => Math.Max(80.0, 380.0 - (rank - 1) * 10.0),
                        _ => Math.Max(60.0, 300.0 - (rank - 1) * 10.0)
                    };

                    score += contrib;
                    if (contrib > highestContribution)
                    {
                        highestContribution = contrib;
                        primarySource = kind;
                    }
                }

                if (bestBySource.Count > 1)
                    score += (bestBySource.Count - 1) * 140.0;

                string badgeText = FormatBadgeText(primarySource, maxConcurrent, maxPeak);
                results.Add(new SteamTrendingEntry(
                    appId,
                    Math.Round(score, 2),
                    primarySource,
                    bestRank == int.MaxValue ? 999 : bestRank,
                    maxConcurrent,
                    maxPeak,
                    bestBySource.Count,
                    badgeText));
            }

            results.Sort((a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0) return cmp;
                cmp = a.BestRank.CompareTo(b.BestRank);
                if (cmp != 0) return cmp;
                return a.AppId.CompareTo(b.AppId);
            });

            return results;
        }

        public static string FormatBadgeText(string primarySource, int concurrentPlayers, int peakPlayers)
        {
            if (concurrentPlayers >= 1000)
                return string.Create(CultureInfo.InvariantCulture, $"{concurrentPlayers / 1000.0:0.#}K Playing");

            if (primarySource == SourceTopSeller)
                return "Steam Top Seller";

            if (primarySource == SourceNewRelease)
                return "New on Steam";

            if (peakPlayers >= 1000)
                return string.Create(CultureInfo.InvariantCulture, $"{peakPlayers / 1000.0:0.#}K Peak");

            if (primarySource == SourceMostPlayed)
                return "Most Played";

            return "Trending on Steam";
        }

        public static List<TrendingMatchResult<T>> SelectTrendingMatches<T>(
            IEnumerable<T> availableCatalog,
            Func<T, int?> appIdSelector,
            IReadOnlyList<SteamTrendingEntry>? trendingEntries,
            int maxCount,
            Func<IEnumerable<T>, IEnumerable<T>>? fallbackOrder = null)
        {
            var results = new List<TrendingMatchResult<T>>();
            if (availableCatalog == null || appIdSelector == null || maxCount <= 0)
                return results;

            var catalogList = availableCatalog as IList<T> ?? availableCatalog.ToList();
            if (catalogList.Count == 0)
                return results;

            var byAppId = new Dictionary<int, T>();
            foreach (var item in catalogList)
            {
                int? aid = appIdSelector(item);
                if (aid.HasValue && aid.Value > 0 && !byAppId.ContainsKey(aid.Value))
                    byAppId[aid.Value] = item;
            }

            var pickedAppIds = new HashSet<int>();
            var pickedItems = new HashSet<T>();

            if (trendingEntries != null)
            {
                foreach (var entry in trendingEntries)
                {
                    if (results.Count >= maxCount)
                        break;
                    if (entry.AppId <= 0 || pickedAppIds.Contains(entry.AppId))
                        continue;

                    if (byAppId.TryGetValue(entry.AppId, out var matched))
                    {
                        pickedAppIds.Add(entry.AppId);
                        pickedItems.Add(matched);
                        results.Add(new TrendingMatchResult<T>(matched, entry));
                    }
                }
            }

            if (results.Count < maxCount)
            {
                IEnumerable<T> orderedFallback = fallbackOrder != null ? fallbackOrder(catalogList) : catalogList;
                foreach (var item in orderedFallback)
                {
                    if (results.Count >= maxCount)
                        break;
                    if (pickedItems.Contains(item))
                        continue;

                    int? aid = appIdSelector(item);
                    if (aid.HasValue && aid.Value > 0 && pickedAppIds.Contains(aid.Value))
                        continue;

                    if (aid.HasValue && aid.Value > 0)
                        pickedAppIds.Add(aid.Value);
                    pickedItems.Add(item);
                    results.Add(new TrendingMatchResult<T>(item, null));
                }
            }

            return results;
        }

        private static bool TryReadInt(JsonElement element, out int value)
        {
            if (element.ValueKind == JsonValueKind.Number)
            {
                if (element.TryGetInt32(out value))
                    return true;
                if (element.TryGetInt64(out long l) && l >= int.MinValue && l <= int.MaxValue)
                {
                    value = (int)l;
                    return true;
                }
            }
            else if (element.ValueKind == JsonValueKind.String)
            {
                if (int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                    return true;
            }

            value = 0;
            return false;
        }
    }
}
