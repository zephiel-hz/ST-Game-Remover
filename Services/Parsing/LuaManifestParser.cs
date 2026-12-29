using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SteamPluginManager.Services.Parsing
{
    public static class LuaManifestParser
    {
        private static readonly Regex DlcSectionHeaderRegex = new(@"^\s*--\s*DLCS\s+(WITHOUT|WITH)\s+DEDICATED\s+DEPOTS", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        private static readonly Regex AddAppIdWithNameRegex = new(@"addappid\s*\(\s*(\d+)(?:\s*,[^)]*)*\)\s*(?:--\s*(.+))?", RegexOptions.IgnoreCase);
        private static readonly Regex SetManifestIdRegex = new(@"setManifestid\s*\(\s*(\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex SetManifestIdPairRegex = new(@"setManifestid\s*\(\s*(\d+)\s*,\s*[""'](\d+)[""']", RegexOptions.IgnoreCase);
        private static readonly Regex SetManifestIdLineRegex = new(@"^setManifestid\s*\(", RegexOptions.IgnoreCase);
        private static readonly Regex DepotWithKeyRegex = new(@"addappid\s*\(\s*(\d+)\s*,\s*\d+\s*,\s*[""'][^""']+[""']\s*\)", RegexOptions.IgnoreCase);

        private static readonly Regex PlaceholderNameRegex = new(
            @"^(?:dlc|app|appid|depot|item|package|entry)?\s*#?\d+$",
            RegexOptions.IgnoreCase);

        private static readonly Regex EmptyOrJunkDepotRegex = new(
            @"^(?:empty(?:\s+depot)?|unused(?:\s+depot)?|placeholder(?:\s+depot)?|dummy(?:\s+depot)?|blank(?:\s+depot)?|test(?:\s+depot)?|null|none|n/a|tbd|unknown(?:\s+(?:dlc|depot|app))?|unnamed(?:\s+(?:dlc|depot|app))?|depot(?:\s+\d+)?|shared(?:\s+depot|\s+content)?|common(?:\s+depot|\s+content)?|main(?:\s+(?:game|depot|content))?|base(?:\s+(?:game|depot|content))?|game(?:\s+(?:content|depot|files?|binaries?|data))?|content(?:\s+depot)?|core(?:\s+content)?|binaries?|executables?|win(?:32|64)?|windows(?:\s+(?:64|32|content|depot|binaries?))?|linux(?:\s+(?:64|32|content|depot|binaries?))?|mac(?:os|osx)?(?:\s+(?:content|depot|binaries?))?|osx(?:\s+(?:content|depot|binaries?))?|steam\s*deck|crash\s*reporter|cef|launcher)$",
            RegexOptions.IgnoreCase);

        private static readonly Regex EmbeddedJunkDepotRegex = new(
            @"(?:\b(?:empty|unused|dummy|placeholder|blank)\s+depot\b|\(\s*(?:empty|unused|dummy|placeholder)\s*(?:depot)?\s*\)|(?:^|[\s\-–—])depot\s+\d{4,}(?:\s|$|\())",
            RegexOptions.IgnoreCase);

        private static readonly Regex ActivationRegex = new(
            @"\b(?:(?:ubisoft|uplay|ea|origin|rockstar|social\s+club|2k|bethesda|epic|gog|denuvo)\s+activation|activation\s+key)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex RedistNameRegex = new(
            @"\b(?:vc\s*redist|vcredist|vc\s*20\d{2}|visual\s+c\+\+|visual\s+cpp|direct\s*x(?:\s+\d+)?|\.net\s*framework|dotnet|openal|physx|xna\s*framework|steamworks\s+common|common\s+redist|redistributables?|redist|steam\s+linux\s+runtime|proton(?:\s+experimental|\s+\d+)?|easy\s*anti[\s-]*cheat|battleye|punkbuster)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex LanguagePackKeywordRegex = new(
            @"\b(?:language\s+pack|lang(?:uage)?\s+pack|locali[sz]ation(?:\s+pack|\s+files?)?|voice(?:[\s-]*over)?\s+pack|vo\s+pack|audio\s+pack|dub(?:bing)?\s+pack|subtitle(?:s)?\s+pack|text\s+pack|speech\s+pack|dialogue\s+pack|language\s+files?)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex LanguageQualifiedDepotRegex = new(
            @"^(?:(?:audio|voice(?:[\s-]*over)?|vo|text|subtitles?|lang(?:uage)?|locali[sz]ation|dub(?:bing)?|speech|sounds?)\s*[-:/]\s*)?(?:english|japanese|french|german|spanish|italian|portuguese|brazilian(?:\s+portuguese)?|portuguese\s*-?\s*brazil|latin\s+american\s+spanish|spanish\s*-?\s*(?:spain|latin\s+america|latam)|latam|russian|polish|chinese|simplified\s+chinese|traditional\s+chinese|schinese|tchinese|koreana|korean|arabic|turkish|dutch|swedish|norwegian|danish|finnish|czech|hungarian|romanian|greek|thai|vietnamese|indonesian|ukrainian|hindi|hebrew|bulgarian|croatian|slovak|slovenian|serbian|catalan|malay|filipino|tagalog|en|ja|jp|fr|de|es|es-419|it|pt|pt-br|ru|pl|zh|zh-cn|zh-tw|zh-hans|zh-hant|cn|tw|ko|kr|ar|tr|nl|sv|no|da|fi|cs|hu|ro|el|th|vi|id|uk)(?:\s*(?:\([^)]*\)|\[[^\]]*\]))?(?:\s+(?:language|lang|audio|voice(?:[\s-]*over)?|vo|subtitles?|text|dub(?:bing)?|speech|pack|files?|depot|us|uk|eu|jp|cn|tw|br|latam|windows|win32|win64|linux|macos|osx))*$",
            RegexOptions.IgnoreCase);

        private static readonly Regex ExplicitLanguagePackSuffixRegex = new(
            @"\b(?:japanese|english|french|german|spanish|italian|portuguese|brazilian|russian|polish|chinese|simplified\s+chinese|traditional\s+chinese|korean|arabic|turkish|dutch|swedish|norwegian|danish|finnish|czech|hungarian|romanian|greek|thai|vietnamese|indonesian|ukrainian)\s+(?:language|lang|voice(?:[\s-]*over)?|vo|audio|subtitles?|dub(?:bing)?|speech)(?:\s+pack)?$",
            RegexOptions.IgnoreCase);

        public sealed record DlcEntry(int AppId, string Name);
        public sealed record ManifestRef(string DepotId, string ManifestId);

        public static List<ManifestRef> ExtractManifestRefs(string luaContent)
        {
            var refs = new List<ManifestRef>();
            if (string.IsNullOrWhiteSpace(luaContent))
                return refs;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawLine in luaContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("--", StringComparison.Ordinal))
                    continue;

                foreach (Match match in SetManifestIdPairRegex.Matches(line))
                {
                    if (match.Groups.Count < 3)
                        continue;

                    string depotId = match.Groups[1].Value;
                    string manifestId = match.Groups[2].Value;
                    if (seen.Add($"{depotId}_{manifestId}"))
                        refs.Add(new ManifestRef(depotId, manifestId));
                }
            }

            return refs;
        }

        public static string StripSetManifestIdLines(string luaContent)
        {
            if (string.IsNullOrEmpty(luaContent))
                return luaContent ?? string.Empty;

            string newline = luaContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = luaContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            var kept = new List<string>(lines.Length);

            foreach (var line in lines)
            {
                if (SetManifestIdLineRegex.IsMatch(line.TrimStart()))
                    continue;

                kept.Add(line);
            }

            return string.Join(newline, kept);
        }

        public static bool IsRedistAppId(int appId) => appId is >= 228980 and <= 229099;

        public static bool IsPlaceholderDlcName(int appId, string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return true;

            string trimmed = TrimDlcName(name);
            if (string.IsNullOrWhiteSpace(trimmed))
                return true;

            if (PlaceholderNameRegex.IsMatch(trimmed))
                return true;

            if (string.Equals(trimmed, $"DLC {appId}", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, $"App {appId}", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, $"AppID {appId}", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, $"Depot {appId}", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        public static bool IsNonDlcEntry(int appId, string? name, int? baseAppId = null, string? baseGameName = null)
        {
            if (appId <= 0)
                return true;

            if (baseAppId.HasValue && appId == baseAppId.Value)
                return true;

            if (IsRedistAppId(appId))
                return true;

            string trimmed = TrimDlcName(name ?? string.Empty);
            if (string.IsNullOrWhiteSpace(trimmed))
                return false;

            if (EmptyOrJunkDepotRegex.IsMatch(trimmed) ||
                EmbeddedJunkDepotRegex.IsMatch(trimmed) ||
                ActivationRegex.IsMatch(trimmed))
                return true;

            if (RedistNameRegex.IsMatch(trimmed))
                return true;

            if (LanguagePackKeywordRegex.IsMatch(trimmed) ||
                ExplicitLanguagePackSuffixRegex.IsMatch(trimmed) ||
                LanguageQualifiedDepotRegex.IsMatch(trimmed))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(baseGameName))
            {
                string normName = NormalizeForMatch(trimmed);
                string normBase = NormalizeForMatch(baseGameName);
                if (!string.IsNullOrWhiteSpace(normBase))
                {
                    if (string.Equals(normName, normBase, StringComparison.Ordinal))
                        return true;

                    foreach (var suffix in new[]
                    {
                        " base game", " base", " main game", " game content", " content",
                        " depot", " empty depot", " windows", " win64", " win32",
                        " linux", " mac", " macos", " osx", " binaries", " executable",
                        " steamworks", " common"
                    })
                    {
                        if (string.Equals(normName, normBase + suffix, StringComparison.Ordinal))
                            return true;
                    }
                }
            }

            return false;
        }

        public static List<DlcEntry> ExtractDlcEntries(string luaContent, int? excludeBaseAppId = null, string? baseGameName = null)
        {
            if (string.IsNullOrWhiteSpace(luaContent))
                return new List<DlcEntry>();

            var lines = luaContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            var dlcEntries = new Dictionary<int, string>();
            bool hasHeader = DlcSectionHeaderRegex.IsMatch(luaContent);
            bool inDlcSection = !hasHeader;

            HashSet<int>? manifestDepotIds = null;
            if (!hasHeader)
            {
                manifestDepotIds = new HashSet<int>();
                foreach (Match m in SetManifestIdRegex.Matches(luaContent))
                {
                    if (int.TryParse(m.Groups[1].Value, out int depotId))
                        manifestDepotIds.Add(depotId);
                }
            }

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();

                if (DlcSectionHeaderRegex.IsMatch(line))
                {
                    inDlcSection = true;
                    continue;
                }

                if (!inDlcSection)
                    continue;

                if (line.StartsWith("setManifestid", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (line.StartsWith("--", StringComparison.OrdinalIgnoreCase) && !line.Contains("addappid", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!line.Contains("addappid", StringComparison.OrdinalIgnoreCase))
                    continue;

                var match = AddAppIdWithNameRegex.Match(line);
                if (!match.Success)
                    continue;

                if (!int.TryParse(match.Groups[1].Value, out var appId))
                    continue;

                if (excludeBaseAppId.HasValue && appId == excludeBaseAppId.Value)
                    continue;

                if (IsRedistAppId(appId))
                    continue;

                if (!hasHeader && manifestDepotIds != null &&
                    manifestDepotIds.Contains(appId) &&
                    DepotWithKeyRegex.IsMatch(line))
                {
                    continue;
                }

                var dlcName = string.Empty;
                if (match.Groups.Count > 2 && match.Groups[2].Success)
                    dlcName = TrimDlcName(match.Groups[2].Value);

                if (IsNonDlcEntry(appId, dlcName, excludeBaseAppId, baseGameName))
                    continue;

                if (!string.IsNullOrWhiteSpace(dlcName) && IsPlaceholderDlcName(appId, dlcName))
                    dlcName = string.Empty;

                if (dlcEntries.TryGetValue(appId, out var existingName))
                {
                    if (string.IsNullOrWhiteSpace(existingName) && !string.IsNullOrWhiteSpace(dlcName))
                        dlcEntries[appId] = dlcName;
                }
                else
                {
                    dlcEntries[appId] = dlcName;
                }
            }

            return dlcEntries
                .OrderBy(pair => pair.Key)
                .Select(pair => new DlcEntry(pair.Key, pair.Value))
                .ToList();
        }

        private static string TrimDlcName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return string.Empty;

            var trimmed = rawName.Trim();
            if ((trimmed.StartsWith('"') && trimmed.EndsWith('"')) ||
                (trimmed.StartsWith('(') && trimmed.EndsWith(')')))
            {
                trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();
            }

            return trimmed;
        }

        private static string NormalizeForMatch(string value)
            => Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
    }
}
