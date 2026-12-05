using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SteamPluginManager.Models;

namespace SteamPluginManager.Services.API
{
    public static class RecompService
    {
        private const string CatalogUrl = "https://recomplauncher.com/pc-catalog-web.json";
        private const string TrendingUrl = "https://recomplauncher.com/trending.json";
        private const string MediaBaseUrl = "https://recomplauncher.com";

        private static readonly string AppDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager");

        public const string DefaultRootDir = @"C:\HZ Recomp";

        private static readonly string CatalogCacheFile = Path.Combine(AppDataFolder, "recomp_catalog_cache.json");
        private static readonly string TrendingCacheFile = Path.Combine(AppDataFolder, "recomp_trending_cache.json");
        private static readonly string RomFoldersFile = Path.Combine(AppDataFolder, "recomp_rom_dirs.json");
        private static readonly string InstalledFile = Path.Combine(AppDataFolder, "recomp_installed.json");
        private static readonly string SavedLibraryFile = Path.Combine(AppDataFolder, "recomp_library_saved.json");
        private static readonly string DownloadHistoryFile = Path.Combine(AppDataFolder, "recomp_download_history.json");
        private static readonly string SettingsFile = Path.Combine(AppDataFolder, "recomp_settings.json");
        private static readonly string ModePreferenceFile = Path.Combine(AppDataFolder, "app_mode.txt");
        private static readonly string LastInstallDirFile = Path.Combine(AppDataFolder, "recomp_last_install_dir.txt");

        public static string ScreenshotsFolder => Path.Combine(GetDefaultInstallBaseDir(), "Screenshots");

        public static string SavesBackupFolder
        {
            get
            {
                var settings = LoadSettings();
                if (!string.IsNullOrWhiteSpace(settings.SaveBackupDir))
                    return settings.SaveBackupDir.Trim();
                return Path.Combine(GetDefaultInstallBaseDir(), ".backups");
            }
        }

        private static readonly HttpClient Http = new(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        private static List<RecompApp>? _memoryCatalog;

        static RecompService()
        {
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HZRecompLauncher/1.0");
        }

        public static bool GetSavedRecompMode()
        {
            try
            {
                return File.Exists(ModePreferenceFile) &&
                       string.Equals(File.ReadAllText(ModePreferenceFile).Trim(), "recomp", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void SaveRecompMode(bool isRecomp)
        {
            try
            {
                Directory.CreateDirectory(AppDataFolder);
                File.WriteAllText(ModePreferenceFile, isRecomp ? "recomp" : "lua");
            }
            catch { }
        }

        public static RecompSettings LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    var s = JsonSerializer.Deserialize<RecompSettings>(File.ReadAllText(SettingsFile), JsonOptions) ?? new RecompSettings();
                    if (string.IsNullOrWhiteSpace(s.DefaultLibraryDir))
                        s.DefaultLibraryDir = DefaultRootDir;
                    s.LibraryDirs ??= new List<string>();
                    if (!s.LibraryDirs.Any(d => string.Equals(d, s.DefaultLibraryDir, StringComparison.OrdinalIgnoreCase)))
                        s.LibraryDirs.Insert(0, s.DefaultLibraryDir);
                    return s;
                }
            }
            catch { }

            return new RecompSettings();
        }

        public static void SaveSettings(RecompSettings settings)
        {
            Directory.CreateDirectory(AppDataFolder);
            if (string.IsNullOrWhiteSpace(settings.DefaultLibraryDir))
                settings.DefaultLibraryDir = DefaultRootDir;
            settings.LibraryDirs = settings.LibraryDirs
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => d.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!settings.LibraryDirs.Any(d => string.Equals(d, settings.DefaultLibraryDir, StringComparison.OrdinalIgnoreCase)))
                settings.LibraryDirs.Insert(0, settings.DefaultLibraryDir);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
        }

        public static RecompSettings ResetSettings()
        {
            var prev = LoadSettings();
            var fresh = new RecompSettings
            {
                HasAcceptedDisclaimer = prev.HasAcceptedDisclaimer
            };
            SaveSettings(fresh);
            try { if (File.Exists(LastInstallDirFile)) File.Delete(LastInstallDirFile); } catch { }
            return fresh;
        }

        public static string GetDefaultInstallBaseDir()
        {
            var settings = LoadSettings();
            string dir = !string.IsNullOrWhiteSpace(settings.DefaultLibraryDir)
                ? settings.DefaultLibraryDir.Trim()
                : DefaultRootDir;
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static void SaveLastInstallBaseDir(string folderPath)
        {
            try
            {
                Directory.CreateDirectory(AppDataFolder);
                if (!string.IsNullOrWhiteSpace(folderPath))
                    File.WriteAllText(LastInstallDirFile, folderPath.Trim());
            }
            catch { }
        }

        public static async Task<List<RecompApp>> GetCatalogAsync(bool forceRefresh = false, CancellationToken ct = default)
        {
            if (!forceRefresh && _memoryCatalog != null && _memoryCatalog.Count > 0)
                return _memoryCatalog;

            string? json = null;
            if (!forceRefresh && File.Exists(CatalogCacheFile))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(CatalogCacheFile);
                if (age < TimeSpan.FromMinutes(30))
                {
                    try { json = await File.ReadAllTextAsync(CatalogCacheFile, ct); } catch { }
                }
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    json = await Http.GetStringAsync(CatalogUrl, ct);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        Directory.CreateDirectory(AppDataFolder);
                        await File.WriteAllTextAsync(CatalogCacheFile, json, ct);
                    }
                }
                catch when (File.Exists(CatalogCacheFile))
                {
                    json = await File.ReadAllTextAsync(CatalogCacheFile, ct);
                }
            }

            if (string.IsNullOrWhiteSpace(json))
                return new List<RecompApp>();

            var parsed = await Task.Run(() => ParseCatalogJson(json), ct);
            _memoryCatalog = parsed;
            return parsed;
        }

        public static async Task<List<RecompTrendingEntry>> GetTrendingAsync(bool forceRefresh = false, CancellationToken ct = default)
        {
            string? json = null;
            if (!forceRefresh && File.Exists(TrendingCacheFile))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(TrendingCacheFile);
                if (age < TimeSpan.FromMinutes(15))
                {
                    try { json = await File.ReadAllTextAsync(TrendingCacheFile, ct); } catch { }
                }
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    json = await Http.GetStringAsync(TrendingUrl, ct);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        Directory.CreateDirectory(AppDataFolder);
                        await File.WriteAllTextAsync(TrendingCacheFile, json, ct);
                    }
                }
                catch when (File.Exists(TrendingCacheFile))
                {
                    try { json = await File.ReadAllTextAsync(TrendingCacheFile, ct); } catch { }
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(json))
                return new List<RecompTrendingEntry>();

            try
            {
                using var doc = JsonDocument.Parse(json);
                var result = new List<RecompTrendingEntry>();
                if (doc.RootElement.TryGetProperty("entries", out var entriesEl) && entriesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in entriesEl.EnumerateArray())
                    {
                        string id = GetStr(el, "id");
                        int rank = el.TryGetProperty("rank", out var rEl) && rEl.TryGetInt32(out int rk) ? rk : 0;
                        if (string.IsNullOrWhiteSpace(id) || rank <= 0)
                            continue;

                        result.Add(new RecompTrendingEntry
                        {
                            Id = id,
                            Rank = rank,
                            Last = el.TryGetProperty("last", out var lEl) && lEl.TryGetInt32(out int lst) ? lst : 0,
                            Move = GetStr(el, "move")
                        });
                    }
                }
                return result.OrderBy(e => e.Rank).ToList();
            }
            catch
            {
                return new List<RecompTrendingEntry>();
            }
        }

        private static List<RecompApp> ParseCatalogJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var originNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("origins", out var originsEl) && originsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in originsEl.EnumerateObject())
                {
                    string label = prop.Value.ValueKind == JsonValueKind.Object && prop.Value.TryGetProperty("name", out var nEl)
                        ? (nEl.GetString() ?? prop.Name)
                        : (prop.Value.ValueKind == JsonValueKind.String ? (prop.Value.GetString() ?? prop.Name) : prop.Name);
                    originNames[prop.Name] = label;
                }
            }

            var developers = new Dictionary<string, (string Name, bool Verified)>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("developers", out var devsEl) && devsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in devsEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object)
                        continue;
                    string dName = GetStr(prop.Value, "name");
                    bool dVer = prop.Value.TryGetProperty("verified", out var vEl) && vEl.ValueKind == JsonValueKind.True;
                    developers[prop.Name] = (dName, dVer);
                }
            }

            var bannerOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("banners", out var bannersEl) &&
                bannersEl.ValueKind == JsonValueKind.Object &&
                bannersEl.TryGetProperty("windows", out var winBannersEl) &&
                winBannersEl.ValueKind == JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var b in winBannersEl.EnumerateArray())
                {
                    string? bid = b.GetString();
                    if (!string.IsNullOrWhiteSpace(bid) && !bannerOrder.ContainsKey(bid))
                        bannerOrder[bid] = idx++;
                }
            }

            var list = new List<RecompApp>();
            if (!root.TryGetProperty("apps", out var appsEl) || appsEl.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var a in appsEl.EnumerateArray())
            {
                string id = GetStr(a, "id");
                string name = GetStr(a, "name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                    continue;

                string origin = GetStr(a, "origin");
                string originLabel = originNames.TryGetValue(origin, out var mapped)
                    ? mapped
                    : origin.ToUpperInvariant();

                var systems = GetStringList(a, "systems");
                var tags = GetStringList(a, "tags");
                var about = new List<string>();
                if (a.TryGetProperty("about", out var aboutEl) && aboutEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in aboutEl.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                        {
                            string val = p.Value.GetString() ?? string.Empty;
                            if (!string.IsNullOrWhiteSpace(val))
                                about.Add(val);
                        }
                        else if (p.Value.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in p.Value.EnumerateArray())
                            {
                                if (item.ValueKind == JsonValueKind.String)
                                {
                                    string val = item.GetString() ?? string.Empty;
                                    if (!string.IsNullOrWhiteSpace(val))
                                        about.Add(val);
                                }
                            }
                        }
                    }
                }

                string devSlug = GetStr(a, "dev");
                developers.TryGetValue(devSlug, out var devInfo);
                string author = GetStr(a, "author");
                bool handheldOk = a.TryGetProperty("handheld", out var hhEl) &&
                                  hhEl.ValueKind == JsonValueKind.Object &&
                                  hhEl.TryGetProperty("ok", out var hhOkEl) &&
                                  hhOkEl.ValueKind == JsonValueKind.True;
                bool isAi = a.TryGetProperty("ai", out var aiEl) && aiEl.ValueKind != JsonValueKind.Null;
                string projectState = GetStr(a, "state");
                if (string.IsNullOrEmpty(projectState))
                    projectState = GetStr(a, "project_state");
                bool isEnded = string.Equals(projectState, "ended", StringComparison.OrdinalIgnoreCase);
                bool isMp = (a.TryGetProperty("multiplayer", out var mpEl) && mpEl.ValueKind == JsonValueKind.True) ||
                            tags.Exists(t => t.Contains("Multiplayer", StringComparison.OrdinalIgnoreCase) ||
                                             t.Contains("Online", StringComparison.OrdinalIgnoreCase) ||
                                             t.Contains("Co-op", StringComparison.OrdinalIgnoreCase) ||
                                             t.Contains("Coop", StringComparison.OrdinalIgnoreCase));

                list.Add(new RecompApp
                {
                    Id = id,
                    Name = name,
                    Game = GetStr(a, "game"),
                    Origin = origin,
                    OriginDisplayName = originLabel,
                    Repo = GetStr(a, "repo"),
                    Version = GetStr(a, "version"),
                    Released = GetStr(a, "released"),
                    FirstReleased = GetStr(a, "first"),
                    ReleasedAt = DateTime.TryParse(GetStr(a, "released_at"), out var relDt) ? relDt : (DateTime.TryParse(GetStr(a, "released"), out var relD) ? relD : null),
                    Added = GetStr(a, "added"),
                    AddedAt = DateTime.TryParse(GetStr(a, "added"), out var addDt) ? addDt : null,
                    Size = GetStr(a, "size"),
                    Downloads = a.TryGetProperty("downloads", out var dlEl) && dlEl.TryGetInt64(out long dl) ? dl : 0,
                    Stars = a.TryGetProperty("stars", out var stEl) && stEl.TryGetInt32(out int st) ? st : 0,
                    Players = a.TryGetProperty("players", out var plEl) && plEl.TryGetInt32(out int pl) ? pl : 0,
                    Blurb = GetStr(a, "blurb"),
                    Author = author,
                    DevSlug = devSlug,
                    DevDisplayName = !string.IsNullOrWhiteSpace(devInfo.Name) ? devInfo.Name : author,
                    IsDeveloperVerified = devInfo.Verified,
                    IsGreatOnHandhelds = handheldOk,
                    IsAiAssisted = isAi,
                    IsEnded = isEnded,
                    IsMultiplayer = isMp,
                    Genre = GetStr(a, "genre"),
                    ReleasesCount = a.TryGetProperty("releases", out var relEl) && relEl.TryGetInt32(out int rc) ? rc : 0,
                    IsSoonFlag = a.TryGetProperty("soon", out var soonEl) && soonEl.ValueKind == JsonValueKind.True,
                    IsLite = a.TryGetProperty("lite", out var liteEl) && liteEl.ValueKind == JsonValueKind.True,
                    IsEasySetup = a.TryGetProperty("ez", out var ezEl) && ((ezEl.ValueKind == JsonValueKind.Number && ezEl.TryGetInt32(out int ezv) && ezv > 0) || ezEl.ValueKind == JsonValueKind.True),
                    TitleSlug = GetStr(a, "title"),
                    WindowsBannerOrder = bannerOrder.TryGetValue(id, out int bOrd) ? bOrd : -1,
                    IconUrl = ResolveMediaUrl(GetStr(a, "icon")),
                    CoverUrl = ResolveMediaUrl(GetStr(a, "cover")),
                    HeroUrl = ResolveMediaUrl(GetStr(a, "hero")),
                    LogoUrl = ResolveMediaUrl(GetStr(a, "logo")),
                    Systems = systems,
                    Tags = tags,
                    AboutParagraphs = about
                });
            }

            var titleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var soonTitleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                if (!string.IsNullOrWhiteSpace(item.TitleSlug))
                {
                    if (item.IsComingSoon)
                        soonTitleCounts[item.TitleSlug] = soonTitleCounts.TryGetValue(item.TitleSlug, out int sc) ? sc + 1 : 1;
                    else if (item.SupportsWindows)
                        titleCounts[item.TitleSlug] = titleCounts.TryGetValue(item.TitleSlug, out int c) ? c + 1 : 1;
                }
            }
            foreach (var item in list)
            {
                if (string.IsNullOrWhiteSpace(item.TitleSlug))
                    continue;
                if (item.IsComingSoon && soonTitleCounts.TryGetValue(item.TitleSlug, out int sc))
                    item.TitleVariantCount = sc;
                else if (titleCounts.TryGetValue(item.TitleSlug, out int c))
                    item.TitleVariantCount = c;
            }

            return list;
        }

        private static string ResolveMediaUrl(string rel)
        {
            if (string.IsNullOrWhiteSpace(rel))
                return string.Empty;
            if (rel.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return rel;
            return MediaBaseUrl + (rel.StartsWith("/") ? rel : "/" + rel);
        }

        private static string GetStr(JsonElement el, string prop)
            => el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
                ? (val.GetString() ?? string.Empty)
                : string.Empty;

        private static List<string> GetStringList(JsonElement el, string prop)
        {
            var res = new List<string>();
            if (el.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string s = item.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(s))
                            res.Add(s);
                    }
                }
            }
            return res;
        }

        private const string GitHubReleasesProxyUrl = "https://recomplauncher.com/api/gh.php?repo=";

        private static readonly HashSet<string> WindowsAssetTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "win", "win64", "win32", "win10", "msvc", "pc"
        };

        private static readonly HashSet<string> OtherPlatformAssetTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "linux", "appimage", "ubuntu", "debian", "flatpak", "steamdeck",
            "macos", "mac", "osx", "darwin", "dmg",
            "android", "apk", "ios", "ipa",
            "switch", "nx", "ps4", "ps5"
        };

        private static readonly HashSet<string> NonBuildAssetTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "symbols", "pdb", "debug", "dbg", "source", "sources", "src", "deps", "sdk"
        };

        public static async Task<List<RecompReleaseAsset>> GetLatestWindowsAssetsAsync(string repo, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
                return new List<RecompReleaseAsset>();

            string cleanRepo = repo.Trim().Trim('/');
            string[] releaseEndpoints =
            {
                $"{GitHubReleasesProxyUrl}{Uri.EscapeDataString(cleanRepo)}",
                $"https://api.github.com/repos/{cleanRepo}/releases?per_page=30"
            };

            foreach (string url in releaseEndpoints)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                    using var res = await Http.SendAsync(req, ct);
                    if (!res.IsSuccessStatusCode)
                        continue;

                    await using var stream = await res.Content.ReadAsStreamAsync(ct);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                    var assets = SelectWindowsAssetsFromReleasesJson(doc.RootElement);
                    if (assets.Count > 0 || doc.RootElement.ValueKind == JsonValueKind.Array)
                        return assets;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Fall back to the next endpoint if the cached proxy fails or times out.
                }
            }

            return new List<RecompReleaseAsset>();
        }

        public static List<RecompReleaseAsset> SelectWindowsAssetsFromReleasesJson(JsonElement root)
        {
            IEnumerable<JsonElement> releases = root.ValueKind switch
            {
                JsonValueKind.Array => root.EnumerateArray(),
                JsonValueKind.Object => new[] { root },
                _ => Array.Empty<JsonElement>()
            };

            List<RecompReleaseAsset>? firstStable = null;
            List<RecompReleaseAsset>? firstPrerelease = null;

            foreach (var release in releases)
            {
                bool isDraft = release.TryGetProperty("draft", out var draftEl) && draftEl.ValueKind == JsonValueKind.True;
                if (isDraft)
                    continue;

                bool isPrerelease = release.TryGetProperty("prerelease", out var preEl) && preEl.ValueKind == JsonValueKind.True;
                if (!isPrerelease && firstStable != null)
                    continue;
                if (isPrerelease && (firstStable != null || firstPrerelease != null))
                    continue;

                string tag = GetStr(release, "tag_name");
                if (string.IsNullOrWhiteSpace(tag))
                    tag = GetStr(release, "name");

                var windowsAssets = ExtractWindowsAssets(release, tag);
                if (windowsAssets.Count == 0)
                    continue;

                if (!isPrerelease)
                {
                    firstStable = windowsAssets;
                    break;
                }

                firstPrerelease = windowsAssets;
            }

            return firstStable ?? firstPrerelease ?? new List<RecompReleaseAsset>();
        }

        private static List<RecompReleaseAsset> ExtractWindowsAssets(JsonElement release, string tag)
        {
            var result = new List<RecompReleaseAsset>();
            if (!release.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var a in assetsEl.EnumerateArray())
            {
                string name = GetStr(a, "name");
                string dlUrl = GetStr(a, "browser_download_url");
                long size = a.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out long sb) ? sb : 0;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dlUrl))
                    continue;

                if (!IsWindowsBuildAsset(name))
                    continue;

                result.Add(new RecompReleaseAsset
                {
                    Name = name,
                    DownloadUrl = dlUrl,
                    SizeBytes = size,
                    Version = tag
                });
            }

            return result
                .OrderByDescending(a => ContainsAnyToken(a.Name, WindowsAssetTokens))
                .ThenByDescending(a => !ContainsToken(a.Name, "arm64") && !ContainsToken(a.Name, "aarch64"))
                .ThenByDescending(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || a.Name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(a => !a.Name.Contains("NoAVX2", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static bool IsWindowsBuildAsset(string name)
        {
            string lower = name.ToLowerInvariant();
            if (lower.EndsWith(".sha256") || lower.EndsWith(".sig") || lower.EndsWith(".asc") ||
                lower.EndsWith(".pdb") || lower.EndsWith(".txt") || lower.EndsWith(".md"))
                return false;

            var tokens = TokenizeAssetName(lower);
            if (tokens.Any(t => NonBuildAssetTokens.Contains(t)))
                return false;

            bool hasWinToken = tokens.Any(t => WindowsAssetTokens.Contains(t));
            bool isTarGz = lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz");
            if (isTarGz)
                return hasWinToken;

            bool supportedExt = lower.EndsWith(".zip") || lower.EndsWith(".7z") ||
                                lower.EndsWith(".rar") || lower.EndsWith(".exe");
            if (!supportedExt)
                return false;

            bool hasOtherPlatform = tokens.Any(t => OtherPlatformAssetTokens.Contains(t));
            return hasWinToken || !hasOtherPlatform;
        }

        private static bool ContainsAnyToken(string name, HashSet<string> targetTokens)
            => TokenizeAssetName(name.ToLowerInvariant()).Any(targetTokens.Contains);

        private static bool ContainsToken(string name, string token)
            => TokenizeAssetName(name.ToLowerInvariant()).Any(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));

        private static List<string> TokenizeAssetName(string lowerName)
        {
            string normalized = lowerName.Replace("x86_64", "x64").Replace("x86-64", "x64");
            var tokens = new List<string>();
            int start = -1;
            for (int i = 0; i <= normalized.Length; i++)
            {
                bool isAlnum = i < normalized.Length && char.IsAsciiLetterOrDigit(normalized[i]);
                if (isAlnum && start < 0)
                {
                    start = i;
                }
                else if (!isAlnum && start >= 0)
                {
                    tokens.Add(normalized.Substring(start, i - start));
                    start = -1;
                }
            }
            return tokens;
        }

        public readonly record struct DownloadProgressUpdate(
            double Percent,
            long ReceivedBytes,
            long TotalBytes,
            double BytesPerSecond,
            string Status);

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
            if (bytes >= 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
            if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
            return $"{bytes} B";
        }

        public static string GetSafePathSegment(string? raw, string? fallback = null)
        {
            string source = string.IsNullOrWhiteSpace(raw) ? (fallback ?? string.Empty) : raw;
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new System.Text.StringBuilder(source.Length);
            bool prevDash = false;
            foreach (char ch in source.Trim())
            {
                bool bad = ch == '/' || ch == '\\' || ch == ':' || Array.IndexOf(invalid, ch) >= 0;
                if (bad)
                {
                    if (!prevDash)
                    {
                        sb.Append('-');
                        prevDash = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    prevDash = ch == '-';
                }
            }

            string clean = sb.ToString().Trim(' ', '.', '-');
            if (string.IsNullOrWhiteSpace(clean))
                clean = string.IsNullOrWhiteSpace(fallback) ? "recomp" : GetSafePathSegment(fallback, "recomp");

            return clean;
        }

        public static async Task<InstalledRecompEntry> DownloadAndInstallAsync(
            RecompApp app,
            RecompReleaseAsset asset,
            string targetInstallDir,
            Action<DownloadProgressUpdate>? onProgress = null,
            CancellationToken ct = default,
            string? tempFilePath = null,
            Func<bool>? shouldPreserveTempOnCancel = null,
            bool keepDownloadedArchive = false)
        {
            Directory.CreateDirectory(targetInstallDir);
            string tempFile = string.IsNullOrWhiteSpace(tempFilePath)
                ? Path.Combine(Path.GetTempPath(), $"hz_recomp_{Guid.NewGuid():N}{Path.GetExtension(asset.Name)}")
                : tempFilePath;

            try
            {
                long existingBytes = File.Exists(tempFile) ? new FileInfo(tempFile).Length : 0;
                bool needDownload = !(existingBytes > 0 && asset.SizeBytes > 0 && existingBytes >= asset.SizeBytes);

                if (needDownload)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
                    if (existingBytes > 0)
                        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existingBytes, null);

                    using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    res.EnsureSuccessStatusCode();

                    bool append = res.StatusCode == HttpStatusCode.PartialContent && existingBytes > 0;
                    long total = append
                        ? (res.Content.Headers.ContentRange?.Length ?? (existingBytes + (res.Content.Headers.ContentLength ?? 0)))
                        : (res.Content.Headers.ContentLength ?? asset.SizeBytes);

                    await using var netStream = await res.Content.ReadAsStreamAsync(ct);
                    await using var fs = new FileStream(tempFile, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None);

                    var buffer = new byte[81920];
                    long received = append ? existingBytes : 0;
                    long sessionReceived = 0;
                    int read;
                    var sw = Stopwatch.StartNew();
                    long lastReportMs = -200;

                    while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                        received += read;
                        sessionReceived += read;
                        long elapsedMs = sw.ElapsedMilliseconds;
                        if (elapsedMs - lastReportMs >= 120 || (total > 0 && received >= total))
                        {
                            lastReportMs = elapsedMs;
                            double pct = total > 0 ? Math.Min(100, received * 100.0 / total) : 0;
                            double bps = elapsedMs > 0 ? sessionReceived * 1000.0 / elapsedMs : 0;
                            onProgress?.Invoke(new DownloadProgressUpdate(pct, received, total, bps, "Downloading..."));
                        }
                    }
                }

                onProgress?.Invoke(new DownloadProgressUpdate(100, asset.SizeBytes, asset.SizeBytes, 0, $"Extracting {asset.Name}..."));
                if (asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    string destExe = Path.Combine(targetInstallDir, asset.Name);
                    File.Copy(tempFile, destExe, overwrite: true);
                }
                else
                {
                    await Task.Run(() =>
                    {
                        using var archive = ArchiveFactory.Open(tempFile);
                        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
                        {
                            entry.WriteToDirectory(targetInstallDir, new ExtractionOptions
                            {
                                ExtractFullPath = true,
                                Overwrite = true
                            });
                        }
                    }, ct);
                }

                string exePath = FindMainExecutable(targetInstallDir, app.Name);
                var installed = LoadInstalledRecomps();
                installed.RemoveAll(x => string.Equals(x.Id, app.Id, StringComparison.OrdinalIgnoreCase));
                var entry = new InstalledRecompEntry
                {
                    Id = app.Id,
                    Name = app.Name,
                    Version = string.IsNullOrWhiteSpace(asset.Version) ? app.Version : asset.Version,
                    InstallPath = targetInstallDir,
                    ExecutablePath = exePath,
                    CoverUrl = app.CoverUrl,
                    OriginDisplayName = app.OriginDisplayName,
                    InstalledAt = DateTime.UtcNow
                };
                installed.Add(entry);
                SaveInstalledRecomps(installed);
                EnsureSavedInLibrary(app);

                if (keepDownloadedArchive && File.Exists(tempFile))
                {
                    try
                    {
                        string baseDir = Path.GetDirectoryName(targetInstallDir) ?? GetDefaultInstallBaseDir();
                        string keptDir = Path.Combine(baseDir, ".downloads");
                        Directory.CreateDirectory(keptDir);
                        File.Copy(tempFile, Path.Combine(keptDir, GetSafePathSegment(asset.Name, "archive")), overwrite: true);
                    }
                    catch { }
                }

                return entry;
            }
            finally
            {
                bool keepTemp = ct.IsCancellationRequested && (shouldPreserveTempOnCancel?.Invoke() ?? false);
                if (!keepTemp)
                {
                    try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                }
            }
        }

        private static string FindMainExecutable(string installDir, string appName)
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
                return string.Empty;

            var exes = Directory.GetFiles(installDir, "*.exe", SearchOption.AllDirectories)
                .Where(p =>
                {
                    string fn = Path.GetFileName(p);
                    return !fn.Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                           !fn.Contains("crash", StringComparison.OrdinalIgnoreCase) &&
                           !fn.Contains("vcredist", StringComparison.OrdinalIgnoreCase) &&
                           !fn.Contains("dxsetup", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            if (exes.Count == 0)
                return string.Empty;

            return exes
                .OrderByDescending(p => ScoreExecutable(installDir, p, appName))
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .First();
        }

        private static int ScoreExecutable(string installDir, string exePath, string appName)
        {
            string rel = Path.GetRelativePath(installDir, exePath);
            int depth = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries).Length - 1;
            int score = Math.Max(0, 100 - depth * 25);

            string relLower = rel.ToLowerInvariant();
            string fileNoExt = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
            string fileNorm = new string(fileNoExt.Where(char.IsLetterOrDigit).ToArray());
            string appNorm = new string((appName ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

            if (!string.IsNullOrEmpty(appNorm))
            {
                string key = appNorm.Length >= 4 ? appNorm[..4] : appNorm;
                if (fileNorm.Contains(key, StringComparison.Ordinal))
                    score += 65;
            }

            if (fileNoExt.Contains("launcher", StringComparison.Ordinal))
                score += 50;
            else if (fileNoExt.Contains("start", StringComparison.Ordinal) || fileNoExt.Contains("play", StringComparison.Ordinal))
                score += 20;

            if (relLower.Contains("tools\\", StringComparison.Ordinal) ||
                relLower.Contains("server\\", StringComparison.Ordinal) ||
                relLower.Contains("redist\\", StringComparison.Ordinal) ||
                relLower.Contains("_internal\\", StringComparison.Ordinal) ||
                fileNoExt.Contains("server", StringComparison.Ordinal) ||
                fileNoExt.Contains("mapper", StringComparison.Ordinal) ||
                fileNoExt.Contains("detect", StringComparison.Ordinal) ||
                fileNoExt.Contains("update", StringComparison.Ordinal))
            {
                score -= 45;
            }

            return score;
        }

        public static void UpdateInstalledExecutable(string appId, string executablePath)
        {
            var list = LoadInstalledRecomps();
            var match = list.FirstOrDefault(x => string.Equals(x.Id, appId, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return;

            match.ExecutablePath = executablePath;
            match.HasCustomExecutable = true;
            SaveInstalledRecomps(list);
        }

        public static List<InstalledRecompEntry> LoadInstalledRecomps()
        {
            try
            {
                if (!File.Exists(InstalledFile))
                    return new List<InstalledRecompEntry>();
                return JsonSerializer.Deserialize<List<InstalledRecompEntry>>(File.ReadAllText(InstalledFile), JsonOptions)
                    ?? new List<InstalledRecompEntry>();
            }
            catch
            {
                return new List<InstalledRecompEntry>();
            }
        }

        public static void SaveInstalledRecomps(List<InstalledRecompEntry> items)
        {
            Directory.CreateDirectory(AppDataFolder);
            File.WriteAllText(InstalledFile, JsonSerializer.Serialize(items, JsonOptions));
        }

        public static List<string> LoadRomFolders()
        {
            try
            {
                if (!File.Exists(RomFoldersFile))
                    return new List<string>();
                return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RomFoldersFile), JsonOptions)
                    ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }

        public static int AddRomFolderAndCountImages(string folderPath)
        {
            var list = LoadRomFolders();
            if (!list.Contains(folderPath, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(folderPath);
                Directory.CreateDirectory(AppDataFolder);
                File.WriteAllText(RomFoldersFile, JsonSerializer.Serialize(list, JsonOptions));
            }

            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".iso", ".chd", ".rvz", ".wbfs", ".cso", ".bin", ".cue",
                ".z64", ".n64", ".v64", ".rom", ".gba", ".gbc", ".gb", ".nds", ".3ds",
                ".sfc", ".smc", ".nes", ".nsp", ".xci", ".xex", ".pkg"
            };

            int count = 0;
            try
            {
                foreach (var dir in list.Where(Directory.Exists))
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                    {
                        if (exts.Contains(Path.GetExtension(f)))
                            count++;
                    }
                }
            }
            catch { }

            return count;
        }

        public static void LaunchRecomp(InstalledRecompEntry entry)
        {
            if (Directory.Exists(entry.InstallPath))
            {
                string best = FindMainExecutable(entry.InstallPath, entry.Name);
                bool missing = string.IsNullOrWhiteSpace(entry.ExecutablePath) || !File.Exists(entry.ExecutablePath);
                bool betterLauncher = !entry.HasCustomExecutable &&
                                      !string.IsNullOrWhiteSpace(best) &&
                                      !string.Equals(best, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
                                      ScoreExecutable(entry.InstallPath, best, entry.Name) > ScoreExecutable(entry.InstallPath, entry.ExecutablePath, entry.Name);

                if ((missing || betterLauncher) && !string.IsNullOrWhiteSpace(best) && File.Exists(best))
                {
                    entry.ExecutablePath = best;
                    var installedList = LoadInstalledRecomps();
                    var savedEntry = installedList.FirstOrDefault(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
                    if (savedEntry != null)
                    {
                        savedEntry.ExecutablePath = best;
                        SaveInstalledRecomps(installedList);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(entry.ExecutablePath) || !File.Exists(entry.ExecutablePath))
                throw new FileNotFoundException("Executable not found for this recomp.", entry.ExecutablePath);

            var proc = Process.Start(new ProcessStartInfo(entry.ExecutablePath)
            {
                WorkingDirectory = Path.GetDirectoryName(entry.ExecutablePath) ?? entry.InstallPath,
                UseShellExecute = true
            });

            if (proc != null)
            {
                try
                {
                    proc.EnableRaisingEvents = true;
                    proc.Exited += (_, _) =>
                    {
                        try { CreateSaveBackup(entry, throwIfEmpty: false); } catch { }
                    };
                }
                catch { }
            }

            var list = LoadInstalledRecomps();
            var match = list.FirstOrDefault(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                match.LastPlayed = DateTime.UtcNow;
                SaveInstalledRecomps(list);
            }
        }

        public static void UninstallRecomp(InstalledRecompEntry entry, bool deleteFiles = false)
        {
            var list = LoadInstalledRecomps();
            list.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            SaveInstalledRecomps(list);

            if (!deleteFiles || string.IsNullOrWhiteSpace(entry.InstallPath) || !Directory.Exists(entry.InstallPath))
                return;

            try
            {
                string full = Path.GetFullPath(entry.InstallPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string root = (Path.GetPathRoot(full) ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
                if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(full, profile, StringComparison.OrdinalIgnoreCase) &&
                    full.Length > root.Length + 3)
                {
                    Directory.Delete(full, recursive: true);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[RecompService] Failed to delete install folder '{entry.InstallPath}': {ex.Message}");
            }
        }

        public static List<SavedLibraryEntry> LoadSavedLibrary()
        {
            try
            {
                if (!File.Exists(SavedLibraryFile))
                    return new List<SavedLibraryEntry>();
                return JsonSerializer.Deserialize<List<SavedLibraryEntry>>(File.ReadAllText(SavedLibraryFile), JsonOptions)
                    ?? new List<SavedLibraryEntry>();
            }
            catch
            {
                return new List<SavedLibraryEntry>();
            }
        }

        public static void SaveSavedLibrary(List<SavedLibraryEntry> items)
        {
            Directory.CreateDirectory(AppDataFolder);
            File.WriteAllText(SavedLibraryFile, JsonSerializer.Serialize(items, JsonOptions));
        }

        public static bool IsInSavedLibrary(string id) =>
            !string.IsNullOrWhiteSpace(id) &&
            LoadSavedLibrary().Any(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

        public static bool ToggleSavedInLibrary(RecompApp app)
        {
            var list = LoadSavedLibrary();
            int idx = list.FindIndex(x => string.Equals(x.Id, app.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                list.RemoveAt(idx);
                SaveSavedLibrary(list);
                return false;
            }

            list.Add(new SavedLibraryEntry
            {
                Id = app.Id,
                Name = app.Name,
                Game = app.Game,
                OriginDisplayName = app.OriginDisplayName,
                CoverUrl = app.CoverUrl,
                Repo = app.Repo,
                AddedAt = DateTime.UtcNow
            });
            SaveSavedLibrary(list);
            return true;
        }

        public static void EnsureSavedInLibrary(SavedLibraryEntry entry)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
                return;

            var list = LoadSavedLibrary();
            if (list.Any(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase)))
                return;

            list.Add(entry);
            SaveSavedLibrary(list);
        }

        public static void EnsureSavedInLibrary(RecompApp app)
        {
            EnsureSavedInLibrary(new SavedLibraryEntry
            {
                Id = app.Id,
                Name = app.Name,
                Game = app.Game,
                OriginDisplayName = app.OriginDisplayName,
                CoverUrl = app.CoverUrl,
                Repo = app.Repo,
                AddedAt = DateTime.UtcNow
            });
        }

        public static void AddSavedLibraryEntry(SavedLibraryEntry entry)
        {
            var list = LoadSavedLibrary();
            list.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            list.Add(entry);
            SaveSavedLibrary(list);
        }

        public static void RemoveSavedFromLibrary(string id)
        {
            var list = LoadSavedLibrary();
            if (list.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) > 0)
                SaveSavedLibrary(list);
        }

        public static List<RecompDownloadHistoryEntry> LoadDownloadHistory()
        {
            try
            {
                if (!File.Exists(DownloadHistoryFile))
                    return new List<RecompDownloadHistoryEntry>();
                return JsonSerializer.Deserialize<List<RecompDownloadHistoryEntry>>(File.ReadAllText(DownloadHistoryFile), JsonOptions)
                    ?? new List<RecompDownloadHistoryEntry>();
            }
            catch
            {
                return new List<RecompDownloadHistoryEntry>();
            }
        }

        public static void AddDownloadHistory(RecompDownloadHistoryEntry entry)
        {
            var list = LoadDownloadHistory();
            list.Insert(0, entry);
            Directory.CreateDirectory(AppDataFolder);
            File.WriteAllText(DownloadHistoryFile, JsonSerializer.Serialize(list, JsonOptions));
        }

        public static void ClearDownloadHistory()
        {
            try
            {
                if (File.Exists(DownloadHistoryFile))
                    File.Delete(DownloadHistoryFile);
            }
            catch { }
        }

        public static InstalledRecompEntry AddLocalInstalledRecomp(
            string name,
            string exePath,
            string coverUrl = "",
            string origin = "PC",
            string? catalogId = null,
            string? gameTitle = null,
            string? repo = null)
        {
            var list = LoadInstalledRecomps();
            string cleanName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exePath) : name.Trim();
            string slug = new string(cleanName.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            string id = !string.IsNullOrWhiteSpace(catalogId)
                ? catalogId.Trim()
                : (string.IsNullOrWhiteSpace(slug) ? $"local-{Guid.NewGuid():N}" : $"local-{slug}");

            list.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(x.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase));

            var entry = new InstalledRecompEntry
            {
                Id = id,
                Name = cleanName,
                Version = "Local",
                InstallPath = Path.GetDirectoryName(exePath) ?? string.Empty,
                ExecutablePath = exePath,
                CoverUrl = coverUrl,
                OriginDisplayName = origin,
                InstalledAt = DateTime.UtcNow
            };
            list.Add(entry);
            SaveInstalledRecomps(list);
            EnsureSavedInLibrary(new SavedLibraryEntry
            {
                Id = id,
                Name = cleanName,
                Game = string.IsNullOrWhiteSpace(gameTitle) ? cleanName : gameTitle,
                OriginDisplayName = origin,
                CoverUrl = coverUrl,
                Repo = repo ?? string.Empty,
                AddedAt = DateTime.UtcNow
            });
            return entry;
        }

        public static List<RecompScreenshotItem> LoadLocalScreenshots()
        {
            Directory.CreateDirectory(ScreenshotsFolder);
            return Directory.GetFiles(ScreenshotsFolder, "*.*")
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetCreationTimeUtc)
                .Select(f => new RecompScreenshotItem
                {
                    FilePath = f,
                    FileName = Path.GetFileName(f),
                    CreatedAt = File.GetCreationTime(f)
                })
                .ToList();
        }

        public static List<RecompSaveBackupItem> LoadSaveBackups()
        {
            string primary = SavesBackupFolder;
            Directory.CreateDirectory(primary);
            var files = new List<string>(Directory.GetFiles(primary, "*.zip"));

            string legacy = Path.Combine(GetDefaultInstallBaseDir(), "SaveBackups");
            if (!string.Equals(primary, legacy, StringComparison.OrdinalIgnoreCase) && Directory.Exists(legacy))
                files.AddRange(Directory.GetFiles(legacy, "*.zip"));

            return files
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(File.GetCreationTimeUtc)
                .Select(f =>
                {
                    var fi = new FileInfo(f);
                    string name = Path.GetFileNameWithoutExtension(f);
                    string gameId = System.Text.RegularExpressions.Regex.Replace(name, @"_\d{8}_\d{6}$", string.Empty);
                    return new RecompSaveBackupItem
                    {
                        GameId = gameId,
                        GameName = gameId,
                        BackupFilePath = f,
                        FileName = fi.Name,
                        CreatedAt = fi.CreationTime,
                        SizeBytes = fi.Length,
                        SizeLabel = fi.Length >= 1024 * 1024 ? $"{fi.Length / (1024.0 * 1024.0):F1} MB" : $"{Math.Max(1, fi.Length / 1024)} KB"
                    };
                })
                .ToList();
        }

        public static string CreateSaveBackup(InstalledRecompEntry entry, bool throwIfEmpty = true)
        {
            if (string.IsNullOrWhiteSpace(entry.InstallPath) || !Directory.Exists(entry.InstallPath))
            {
                if (throwIfEmpty)
                    throw new DirectoryNotFoundException("Recomp installation folder was not found.");
                return string.Empty;
            }

            var saveFiles = Directory.GetFiles(entry.InstallPath, "*.*", SearchOption.AllDirectories)
                .Where(p => p.Contains("save", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".sav", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".eep", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".sra", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".fla", StringComparison.OrdinalIgnoreCase) ||
                            p.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (saveFiles.Count == 0)
            {
                if (throwIfEmpty)
                    throw new InvalidOperationException("No save files found in this game's folder yet.");
                return string.Empty;
            }

            Directory.CreateDirectory(SavesBackupFolder);
            string safeId = GetSafePathSegment(entry.Id, entry.Name);
            string zipPath = Path.Combine(SavesBackupFolder, $"{safeId}_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var f in saveFiles)
                {
                    string rel = Path.GetRelativePath(entry.InstallPath, f);
                    archive.CreateEntryFromFile(f, rel);
                }
            }

            // Keep only the newest 10 save backups per game
            var stale = Directory.GetFiles(SavesBackupFolder, $"{safeId}_*.zip")
                .OrderByDescending(File.GetCreationTimeUtc)
                .Skip(10);
            foreach (var oldZip in stale)
            {
                try { File.Delete(oldZip); } catch { }
            }

            return zipPath;
        }

        public static void RestoreSaveBackup(RecompSaveBackupItem backup, InstalledRecompEntry target)
        {
            if (string.IsNullOrWhiteSpace(backup.BackupFilePath) || !File.Exists(backup.BackupFilePath))
                throw new FileNotFoundException("Backup ZIP file was not found.", backup.BackupFilePath);
            if (string.IsNullOrWhiteSpace(target.InstallPath) || !Directory.Exists(target.InstallPath))
                throw new DirectoryNotFoundException("Game installation folder was not found.");

            string baseFull = Path.GetFullPath(target.InstallPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            using var archive = ZipFile.OpenRead(backup.BackupFilePath);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string destFull = Path.GetFullPath(Path.Combine(baseFull, entry.FullName));
                if (!destFull.StartsWith(baseFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(destFull)!);
                entry.ExtractToFile(destFull, overwrite: true);
            }
        }

        public static async Task<(bool Ok, string Message)> SendRecompRequestAsync(string projectUrl, string? note, CancellationToken ct = default)
        {
            string url = (projectUrl ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(url))
                return (false, "Paste a project link first.");

            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return (false, "Enter a valid URL (for example https://github.com/user/repo).");
            }

            string cleanNote = (note ?? string.Empty).Trim();
            if (cleanNote.Length > 500)
                cleanNote = cleanNote[..500];

            string installIdFile = Path.Combine(AppDataFolder, "recomp_install_id.txt");
            string installId;
            try
            {
                Directory.CreateDirectory(AppDataFolder);
                if (File.Exists(installIdFile))
                {
                    installId = File.ReadAllText(installIdFile).Trim();
                    if (string.IsNullOrWhiteSpace(installId))
                        throw new InvalidOperationException();
                }
                else
                {
                    installId = Guid.NewGuid().ToString("N");
                    File.WriteAllText(installIdFile, installId);
                }
            }
            catch
            {
                installId = Guid.NewGuid().ToString("N");
            }

            var payload = new
            {
                a = "recomp-request",
                install = installId,
                url,
                note = cleanNote,
                version = "1.0.0"
            };

            const string api = "https://recomplauncher.com/api/pc.php?a=recomp-request";
            using var content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json");
            using var res = await Http.PostAsync(api, content, ct);
            string body = await res.Content.ReadAsStringAsync(ct);

            try
            {
                using var doc = JsonDocument.Parse(body);
                bool ok = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                string err = doc.RootElement.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
                    ? (errEl.GetString() ?? string.Empty)
                    : string.Empty;

                if (res.IsSuccessStatusCode && ok)
                    return (true, "Request sent. Thanks! It'll be looked at soon.");

                return (false, !string.IsNullOrWhiteSpace(err) ? err : "Unable to submit the request right now. Try again later.");
            }
            catch
            {
                return res.IsSuccessStatusCode
                    ? (true, "Request sent. Thanks! It'll be looked at soon.")
                    : (false, $"Request failed ({(int)res.StatusCode}). Try again later.");
            }
        }
    }
}
