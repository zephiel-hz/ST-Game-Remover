using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.API
{
    public sealed class ThunderstoreCommunity
    {
        [JsonPropertyName("identifier")]
        public string Identifier { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonIgnore]
        public int InstalledAppId { get; set; }

        [JsonIgnore]
        public string? InstalledGamePath { get; set; }

        [JsonIgnore]
        public bool IsInstalled => !string.IsNullOrWhiteSpace(InstalledGamePath);

        [JsonIgnore]
        public string CoverImageUrl => InstalledAppId > 0
            ? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{InstalledAppId}/library_600x900.jpg"
            : string.Empty;

        [JsonIgnore]
        public string DisplayLabel => IsInstalled ? $"{Name} (Installed)" : Name;
    }

    public sealed class ThunderstoreVersion
    {
        [JsonPropertyName("version_number")]
        public string VersionNumber { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("icon")]
        public string Icon { get; set; } = string.Empty;

        [JsonPropertyName("download_url")]
        public string DownloadUrl { get; set; } = string.Empty;

        [JsonPropertyName("downloads")]
        public long Downloads { get; set; }

        [JsonPropertyName("file_size")]
        public long FileSize { get; set; }

        [JsonPropertyName("date_created")]
        public DateTime? DateCreated { get; set; }

        [JsonPropertyName("dependencies")]
        public List<string> Dependencies { get; set; } = new();
    }

    public sealed class ThunderstorePackage
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("full_name")]
        public string FullName { get; set; } = string.Empty;

        [JsonPropertyName("owner")]
        public string Owner { get; set; } = string.Empty;

        [JsonPropertyName("package_url")]
        public string PackageUrl { get; set; } = string.Empty;

        [JsonPropertyName("categories")]
        public List<string> Categories { get; set; } = new();

        [JsonPropertyName("rating_score")]
        public int RatingScore { get; set; }

        [JsonPropertyName("is_deprecated")]
        public bool IsDeprecated { get; set; }

        [JsonPropertyName("versions")]
        public List<ThunderstoreVersion> Versions { get; set; } = new();

        [JsonIgnore]
        public ThunderstoreVersion? Latest => Versions.FirstOrDefault();

        [JsonIgnore]
        public string LatestVersion => Latest?.VersionNumber ?? "1.0.0";

        [JsonIgnore]
        public string Description => Latest?.Description ?? string.Empty;

        [JsonIgnore]
        public string IconUrl => Latest?.Icon ?? string.Empty;

        [JsonIgnore]
        public string DownloadUrl => Latest?.DownloadUrl ?? string.Empty;

        [JsonIgnore]
        public long TotalDownloads => Versions.Sum(v => v.Downloads);

        [JsonIgnore]
        public int DependencyCount => Latest?.Dependencies?.Count ?? 0;

        [JsonIgnore]
        public string FormattedDownloads => TotalDownloads >= 1_000_000
            ? $"{TotalDownloads / 1_000_000.0:F1}M"
            : TotalDownloads >= 1_000
                ? $"{TotalDownloads / 1_000.0:F1}K"
                : TotalDownloads.ToString();

        [JsonIgnore]
        public string FormattedSize
        {
            get
            {
                long bytes = Latest?.FileSize ?? 0;
                if (bytes <= 0) return "-";
                if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
                if (bytes >= 1024) return $"{bytes / 1024.0:F0} KB";
                return $"{bytes} B";
            }
        }
    }

    public sealed class InstalledModEntry
    {
        public string FullName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public bool IsEnabled { get; set; } = true;
        public List<string> Files { get; set; } = new();

        [JsonIgnore]
        public bool IsPreExisting { get; set; }
    }

    public sealed class ThunderstoreInstallStep
    {
        public ThunderstorePackage Package { get; init; } = null!;
        public ThunderstoreVersion Version { get; init; } = null!;
        public bool IsDependency { get; init; }
        public string? RequiredMinVersion { get; init; }
        public string? InstalledVersion { get; init; }
    }

    public sealed class ThunderstoreInstallPlan
    {
        public List<ThunderstoreInstallStep> Steps { get; } = new();
        public List<string> DependenciesToEnable { get; } = new();
        public List<string> MissingDependencies { get; } = new();
    }

    public enum ThunderstoreInstallStage
    {
        Preparing,
        Downloading,
        Extracting,
        Applying
    }

    public sealed class ThunderstoreInstallProgress
    {
        public ThunderstoreInstallStage Stage { get; init; }
        public string PackageName { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
        public bool IsDependency { get; init; }
        public int StepIndex { get; init; }
        public int TotalSteps { get; init; }
        public int DependencyIndex { get; init; }
        public int TotalDependencies { get; init; }
        public long BytesDownloaded { get; init; }
        public long? TotalBytes { get; init; }
        public double BytesPerSecond { get; init; }
        public int ExtractedFiles { get; init; }
        public int TotalFiles { get; init; }
        public string StatusText { get; init; } = string.Empty;
        public string DetailText { get; init; } = string.Empty;
    }

    public static class ThunderstoreService
    {
        private const string CommunityEndpoint = "https://thunderstore.io/api/experimental/community/";
        private const string ManifestFileName = ".hz_mods.json";
        private static readonly string CacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager",
            "ThunderstoreCache");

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

        private static readonly HashSet<string> MetadataOnlyFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "README.md",
            "manifest.json",
            "icon.png",
            "CHANGELOG.md"
        };

        private static List<ThunderstoreCommunity>? _communitiesCache;
        private static readonly ConcurrentDictionary<string, List<ThunderstorePackage>> PackagesMemoryCache =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string> ReadmeMemoryCache =
            new(StringComparer.OrdinalIgnoreCase);

        static ThunderstoreService()
        {
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HZLuaManager/1.0");
        }

        public static async Task<List<ThunderstoreCommunity>> GetCommunitiesAsync(
            bool forceRefresh = false,
            CancellationToken cancellationToken = default)
        {
            if (!forceRefresh && _communitiesCache != null)
                return _communitiesCache;

            Directory.CreateDirectory(CacheFolder);
            string cachePath = Path.Combine(CacheFolder, "communities.json");

            if (!forceRefresh && File.Exists(cachePath) &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < TimeSpan.FromHours(24))
            {
                try
                {
                    var cachedJson = await File.ReadAllTextAsync(cachePath, cancellationToken);
                    var cached = JsonSerializer.Deserialize<List<ThunderstoreCommunity>>(cachedJson, JsonOptions);
                    if (cached != null && cached.Count > 0)
                    {
                        _communitiesCache = cached;
                        return cached;
                    }
                }
                catch { }
            }

            var all = new List<ThunderstoreCommunity>();
            string? nextUrl = $"{CommunityEndpoint}?limit=500";
            int safetyPages = 0;

            while (!string.IsNullOrWhiteSpace(nextUrl) && safetyPages < 20)
            {
                safetyPages++;
                using var response = await Http.GetAsync(nextUrl, cancellationToken);
                response.EnsureSuccessStatusCode();

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

                if (doc.RootElement.TryGetProperty("results", out var resultsEl) &&
                    resultsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in resultsEl.EnumerateArray())
                    {
                        string id = item.TryGetProperty("identifier", out var idEl) ? (idEl.GetString() ?? string.Empty) : string.Empty;
                        string name = item.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? string.Empty) : string.Empty;
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                        {
                            all.Add(new ThunderstoreCommunity { Identifier = id, Name = name });
                        }
                    }
                }

                nextUrl = doc.RootElement.TryGetProperty("pagination", out var pagEl) &&
                    pagEl.TryGetProperty("next_link", out var nextEl) &&
                    nextEl.ValueKind == JsonValueKind.String
                    ? nextEl.GetString()
                    : null;
            }

            var ordered = all
                .GroupBy(c => c.Identifier, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            try
            {
                await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(ordered, JsonOptions), cancellationToken);
            }
            catch { }

            _communitiesCache = ordered;
            return ordered;
        }

        public static async Task<List<ThunderstorePackage>> GetPackagesAsync(
            string communityIdentifier,
            bool forceRefresh = false,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(communityIdentifier))
                return new List<ThunderstorePackage>();

            if (!forceRefresh && PackagesMemoryCache.TryGetValue(communityIdentifier, out var memCached))
                return memCached;

            Directory.CreateDirectory(CacheFolder);
            string safeId = string.Concat(communityIdentifier.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_'));
            string cachePath = Path.Combine(CacheFolder, $"pkg_{safeId}.json");

            if (!forceRefresh && File.Exists(cachePath) &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < TimeSpan.FromHours(2))
            {
                try
                {
                    await using var fs = File.OpenRead(cachePath);
                    var cached = await JsonSerializer.DeserializeAsync<List<ThunderstorePackage>>(fs, JsonOptions, cancellationToken);
                    if (cached != null)
                    {
                        PackagesMemoryCache[communityIdentifier] = cached;
                        return cached;
                    }
                }
                catch { }
            }

            string url = $"https://thunderstore.io/c/{Uri.EscapeDataString(communityIdentifier)}/api/v1/package/";
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var packages = await JsonSerializer.DeserializeAsync<List<ThunderstorePackage>>(stream, JsonOptions, cancellationToken)
                ?? new List<ThunderstorePackage>();

            try
            {
                await using var outStream = File.Create(cachePath);
                await JsonSerializer.SerializeAsync(outStream, packages, JsonOptions, cancellationToken);
            }
            catch { }

            PackagesMemoryCache[communityIdentifier] = packages;
            return packages;
        }

        public static List<InstalledModEntry> LoadInstalledMods(string gameInstallDir)
        {
            if (string.IsNullOrWhiteSpace(gameInstallDir) || !Directory.Exists(gameInstallDir))
                return new List<InstalledModEntry>();

            var tracked = LoadTrackedManifestOnly(gameInstallDir);
            var trackedFiles = new HashSet<string>(
                tracked.SelectMany(m => m.Files).Select(NormalizeRelPath),
                StringComparer.OrdinalIgnoreCase);

            var result = new List<InstalledModEntry>(tracked);
            string rootFull = Path.GetFullPath(gameInstallDir);

            // Detect pre-existing BepInEx core if not already tracked
            string winhttp = Path.Combine(rootFull, "winhttp.dll");
            string bepinexCoreDll = Path.Combine(rootFull, "BepInEx", "core", "BepInEx.dll");
            if ((File.Exists(winhttp) || File.Exists(bepinexCoreDll)) &&
                !tracked.Any(m => m.FullName.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase)))
            {
                var coreFiles = new List<string>();
                if (File.Exists(winhttp))
                {
                    string rel = Path.GetRelativePath(rootFull, winhttp);
                    if (!trackedFiles.Contains(NormalizeRelPath(rel)))
                        coreFiles.Add(rel);
                }
                if (File.Exists(bepinexCoreDll))
                {
                    string rel = Path.GetRelativePath(rootFull, bepinexCoreDll);
                    if (!trackedFiles.Contains(NormalizeRelPath(rel)))
                        coreFiles.Add(rel);
                }

                if (coreFiles.Count > 0)
                {
                    string? coreVersion = File.Exists(bepinexCoreDll) ? TryReadDllVersion(bepinexCoreDll) : null;
                    result.Add(new InstalledModEntry
                    {
                        FullName = "external:BepInEx",
                        Name = "BepInEx (Pre-installed)",
                        Version = !string.IsNullOrWhiteSpace(coreVersion) ? coreVersion : "detected",
                        IsEnabled = File.Exists(winhttp),
                        Files = coreFiles,
                        IsPreExisting = true
                    });
                }
            }

            // Detect pre-existing mods in BepInEx\plugins and BepInEx\patchers
            foreach (string subFolderName in new[] { "plugins", "patchers" })
            {
                string scanDir = Path.Combine(rootFull, "BepInEx", subFolderName);
                if (!Directory.Exists(scanDir))
                    continue;

                try
                {
                    // 1. Subfolder-grouped mods (e.g. BepInEx\plugins\Author-ModName\...)
                    foreach (string modDir in Directory.GetDirectories(scanDir))
                    {
                        var dlls = Directory.GetFiles(modDir, "*.*", SearchOption.AllDirectories)
                            .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase))
                            .Select(f => Path.GetRelativePath(rootFull, f))
                            .Where(rel => !trackedFiles.Contains(NormalizeRelPath(rel)))
                            .ToList();

                        if (dlls.Count == 0)
                            continue;

                        foreach (var rel in dlls)
                            trackedFiles.Add(NormalizeRelPath(rel));

                        string folderTitle = Path.GetFileName(modDir);
                        var (manifestName, manifestVersion) = TryReadThunderstoreManifest(modDir);
                        string displayName = !string.IsNullOrWhiteSpace(manifestName) ? manifestName : folderTitle;
                        string? dllVersion = !string.IsNullOrWhiteSpace(manifestVersion)
                            ? manifestVersion
                            : TryReadDllVersion(Path.Combine(rootFull, dlls[0]));
                        string version = !string.IsNullOrWhiteSpace(dllVersion) ? dllVersion : "detected";

                        result.Add(new InstalledModEntry
                        {
                            FullName = $"external:{subFolderName}/{folderTitle}",
                            Name = displayName,
                            Version = version,
                            IsEnabled = dlls.Any(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)),
                            Files = dlls,
                            IsPreExisting = true
                        });
                    }

                    // 2. Loose DLLs directly inside BepInEx\plugins\ or BepInEx\patchers\
                    foreach (string file in Directory.GetFiles(scanDir, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        bool isDll = file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                        bool isDisabledDll = file.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase);
                        if (!isDll && !isDisabledDll)
                            continue;

                        string rel = Path.GetRelativePath(rootFull, file);
                        if (!trackedFiles.Add(NormalizeRelPath(rel)))
                            continue;

                        string baseName = isDisabledDll
                            ? Path.GetFileNameWithoutExtension(file[..^".disabled".Length])
                            : Path.GetFileNameWithoutExtension(file);
                        string? dllVersion = TryReadDllVersion(file);

                        result.Add(new InstalledModEntry
                        {
                            FullName = $"external:{rel}",
                            Name = baseName,
                            Version = !string.IsNullOrWhiteSpace(dllVersion) ? dllVersion : "detected",
                            IsEnabled = isDll,
                            Files = new List<string> { rel },
                            IsPreExisting = true
                        });
                    }
                }
                catch { }
            }

            return result;
        }

        private static List<InstalledModEntry> LoadTrackedManifestOnly(string gameInstallDir)
        {
            string manifestPath = Path.Combine(gameInstallDir, ManifestFileName);
            if (!File.Exists(manifestPath))
                return new List<InstalledModEntry>();

            try
            {
                var json = File.ReadAllText(manifestPath);
                return JsonSerializer.Deserialize<List<InstalledModEntry>>(json, JsonOptions) ?? new List<InstalledModEntry>();
            }
            catch
            {
                return new List<InstalledModEntry>();
            }
        }

        private static (string? Name, string? Version) TryReadThunderstoreManifest(string modDir)
        {
            try
            {
                string manifestFile = Path.Combine(modDir, "manifest.json");
                if (!File.Exists(manifestFile))
                    return (null, null);

                using var doc = JsonDocument.Parse(File.ReadAllText(manifestFile));
                string? name = doc.RootElement.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                string? ver = doc.RootElement.TryGetProperty("version_number", out var vEl) ? vEl.GetString() : null;
                return (name, ver);
            }
            catch
            {
                return (null, null);
            }
        }

        private static string? TryReadDllVersion(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return null;

                var info = FileVersionInfo.GetVersionInfo(filePath);
                string? ver = !string.IsNullOrWhiteSpace(info.FileVersion)
                    ? info.FileVersion.Trim()
                    : info.ProductVersion?.Trim();

                if (string.IsNullOrWhiteSpace(ver) || ver == "0.0.0.0")
                    return null;

                int plusIdx = ver.IndexOf('+');
                return plusIdx > 0 ? ver[..plusIdx] : ver;
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeRelPath(string relPath)
            => relPath.Replace('\\', '/').TrimStart('/');

        private static void SaveInstalledMods(string gameInstallDir, List<InstalledModEntry> entries)
        {
            string manifestPath = Path.Combine(gameInstallDir, ManifestFileName);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(entries, JsonOptions));
        }

        public static (string FullName, string? MinVersion) ParseDependency(string dependencyString)
        {
            if (string.IsNullOrWhiteSpace(dependencyString))
                return (string.Empty, null);

            string trimmed = dependencyString.Trim();
            var parts = trimmed.Split('-', 3, StringSplitOptions.TrimEntries);
            if (parts.Length < 2)
                return (trimmed, null);

            string fullName = $"{parts[0]}-{parts[1]}";
            string? minVersion = parts.Length == 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : null;
            return (fullName, minVersion);
        }

        public static int? TryCompareVersions(string? left, string? right)
        {
            if (!TryParseVersion(left, out var leftCore, out var leftPre) ||
                !TryParseVersion(right, out var rightCore, out var rightPre))
            {
                return null;
            }

            int maxLen = Math.Max(leftCore.Length, rightCore.Length);
            for (int i = 0; i < maxLen; i++)
            {
                int l = i < leftCore.Length ? leftCore[i] : 0;
                int r = i < rightCore.Length ? rightCore[i] : 0;
                if (l != r)
                    return l.CompareTo(r);
            }

            bool leftHasPre = !string.IsNullOrEmpty(leftPre);
            bool rightHasPre = !string.IsNullOrEmpty(rightPre);
            if (!leftHasPre && !rightHasPre)
                return 0;
            if (!leftHasPre)
                return 1;
            if (!rightHasPre)
                return -1;
            return StringComparer.OrdinalIgnoreCase.Compare(leftPre, rightPre);
        }

        public static bool MeetsMinimumVersion(string? installedVersion, string? minVersion)
        {
            if (string.IsNullOrWhiteSpace(minVersion))
                return !string.IsNullOrWhiteSpace(installedVersion);

            if (string.IsNullOrWhiteSpace(installedVersion))
                return false;

            string normLeft = installedVersion.Trim().TrimStart('v', 'V');
            string normRight = minVersion.Trim().TrimStart('v', 'V');
            if (string.Equals(normLeft, normRight, StringComparison.OrdinalIgnoreCase))
                return true;

            int? cmp = TryCompareVersions(installedVersion, minVersion);
            return cmp.HasValue && cmp.Value >= 0;
        }

        public static InstalledModEntry? FindInstalledMod(
            IReadOnlyList<InstalledModEntry> installedMods,
            ThunderstorePackage package)
            => FindInstalledMod(installedMods, package.FullName, package.Name);

        public static InstalledModEntry? FindInstalledMod(
            IReadOnlyList<InstalledModEntry> installedMods,
            string fullName,
            string? packageName = null)
        {
            if (installedMods.Count == 0)
                return null;

            if (!string.IsNullOrWhiteSpace(fullName))
            {
                var exactTracked = installedMods.FirstOrDefault(m =>
                    !m.IsPreExisting &&
                    string.Equals(m.FullName, fullName, StringComparison.OrdinalIgnoreCase));
                if (exactTracked != null)
                    return exactTracked;

                var exactAny = installedMods.FirstOrDefault(m =>
                    string.Equals(m.FullName, fullName, StringComparison.OrdinalIgnoreCase));
                if (exactAny != null)
                    return exactAny;

                var preFolder = installedMods.FirstOrDefault(m =>
                    m.IsPreExisting &&
                    m.FullName.EndsWith("/" + fullName, StringComparison.OrdinalIgnoreCase));
                if (preFolder != null)
                    return preFolder;

                if (fullName.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase))
                {
                    var preBepInEx = installedMods.FirstOrDefault(m =>
                        m.IsPreExisting &&
                        string.Equals(m.FullName, "external:BepInEx", StringComparison.OrdinalIgnoreCase));
                    if (preBepInEx != null)
                        return preBepInEx;
                }
            }

            string normTarget = NormalizePackageName(packageName);
            if (!string.IsNullOrWhiteSpace(normTarget))
            {
                var preByName = installedMods.FirstOrDefault(m =>
                    m.IsPreExisting &&
                    string.Equals(NormalizePackageName(m.Name), normTarget, StringComparison.Ordinal));
                if (preByName != null)
                    return preByName;
            }

            return null;
        }

        public static ThunderstoreInstallPlan ResolveInstallPlan(
            ThunderstorePackage rootPackage,
            IReadOnlyList<ThunderstorePackage> catalog,
            IReadOnlyList<InstalledModEntry> installedMods,
            ThunderstoreVersion? targetVersion = null)
        {
            var plan = new ThunderstoreInstallPlan();

            var packageLookup = catalog
                .Where(p => !string.IsNullOrWhiteSpace(p.FullName))
                .GroupBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(rootPackage.FullName) && !packageLookup.ContainsKey(rootPackage.FullName))
                packageLookup[rootPackage.FullName] = rootPackage;

            var rootVersion = targetVersion ?? SelectBestVersion(rootPackage, minVersion: null) ?? rootPackage.Latest;
            if (rootVersion == null)
                return plan;

            var requiredMinVersions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var adjacency = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var expandedVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var missingMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(string FullName, ThunderstoreVersion Version)>();

            queue.Enqueue((rootPackage.FullName, rootVersion));

            while (queue.Count > 0)
            {
                var (pkgFullName, version) = queue.Dequeue();
                expandedVersion[pkgFullName] = version.VersionNumber;

                var depsList = new List<string>();
                adjacency[pkgFullName] = depsList;

                foreach (var dep in version.Dependencies ?? Enumerable.Empty<string>())
                {
                    var (depFullName, minVer) = ParseDependency(dep);
                    if (string.IsNullOrWhiteSpace(depFullName) ||
                        depFullName.Equals("ebkr-r2modman", StringComparison.OrdinalIgnoreCase) ||
                        depFullName.Equals(rootPackage.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!depsList.Contains(depFullName, StringComparer.OrdinalIgnoreCase))
                        depsList.Add(depFullName);

                    if (!requiredMinVersions.TryGetValue(depFullName, out var curMin))
                    {
                        requiredMinVersions[depFullName] = minVer;
                    }
                    else if (!string.IsNullOrWhiteSpace(minVer))
                    {
                        if (string.IsNullOrWhiteSpace(curMin) ||
                            (TryCompareVersions(minVer, curMin) is int cmp && cmp > 0))
                        {
                            requiredMinVersions[depFullName] = minVer;
                        }
                    }

                    string? effectiveMin = requiredMinVersions[depFullName];

                    if (!packageLookup.TryGetValue(depFullName, out var depPkg))
                    {
                        var existingUntracked = FindInstalledMod(installedMods, depFullName, ExtractNameFromFullName(depFullName));
                        if (existingUntracked != null && MeetsMinimumVersion(existingUntracked.Version, effectiveMin))
                        {
                            missingMap.Remove(depFullName);
                        }
                        else
                        {
                            missingMap[depFullName] = string.IsNullOrWhiteSpace(effectiveMin)
                                ? $"{depFullName} (not found in catalog)"
                                : $"{depFullName} (requires >= v{effectiveMin}, not found in catalog)";
                        }
                        continue;
                    }

                    var existing = FindInstalledMod(installedMods, depPkg);
                    if (existing != null && MeetsMinimumVersion(existing.Version, effectiveMin))
                    {
                        missingMap.Remove(depFullName);
                        var matchedInstalledVer = depPkg.Versions.FirstOrDefault(v =>
                            string.Equals(v.VersionNumber, existing.Version, StringComparison.OrdinalIgnoreCase) ||
                            TryCompareVersions(v.VersionNumber, existing.Version) == 0);
                        if (matchedInstalledVer != null &&
                            (!expandedVersion.TryGetValue(depPkg.FullName, out var prevVer) ||
                             !string.Equals(prevVer, matchedInstalledVer.VersionNumber, StringComparison.OrdinalIgnoreCase)))
                        {
                            queue.Enqueue((depPkg.FullName, matchedInstalledVer));
                        }
                    }
                    else
                    {
                        var chosen = SelectBestVersion(depPkg, effectiveMin);
                        if (chosen == null)
                        {
                            missingMap[depFullName] = string.IsNullOrWhiteSpace(effectiveMin)
                                ? $"{depPkg.Name} (no downloadable version available)"
                                : $"{depPkg.Name} (requires >= v{effectiveMin}, latest available is v{depPkg.LatestVersion})";
                            continue;
                        }

                        missingMap.Remove(depFullName);
                        if (!expandedVersion.TryGetValue(depPkg.FullName, out var prevVer) ||
                            !string.Equals(prevVer, chosen.VersionNumber, StringComparison.OrdinalIgnoreCase))
                        {
                            queue.Enqueue((depPkg.FullName, chosen));
                        }
                    }
                }
            }

            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var enableSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Visit(string pkgFullName)
            {
                if (visited.Contains(pkgFullName) || !visiting.Add(pkgFullName))
                    return;

                if (adjacency.TryGetValue(pkgFullName, out var children))
                {
                    foreach (var child in children)
                        Visit(child);
                }

                visiting.Remove(pkgFullName);
                visited.Add(pkgFullName);

                if (string.Equals(pkgFullName, rootPackage.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    var existingRoot = FindInstalledMod(installedMods, rootPackage);
                    bool rootSameVersion = existingRoot != null &&
                        !existingRoot.IsPreExisting &&
                        TryCompareVersions(existingRoot.Version, rootVersion.VersionNumber) == 0;

                    if (rootSameVersion && !existingRoot!.IsEnabled)
                    {
                        if (enableSet.Add(existingRoot.FullName))
                            plan.DependenciesToEnable.Add(existingRoot.FullName);
                    }
                    else if (!(rootSameVersion && existingRoot!.IsEnabled) &&
                             !string.IsNullOrWhiteSpace(rootVersion.DownloadUrl))
                    {
                        plan.Steps.Add(new ThunderstoreInstallStep
                        {
                            Package = rootPackage,
                            Version = rootVersion,
                            IsDependency = false,
                            InstalledVersion = existingRoot?.Version
                        });
                    }
                    return;
                }

                if (!packageLookup.TryGetValue(pkgFullName, out var depPkg))
                    return;

                requiredMinVersions.TryGetValue(pkgFullName, out var reqMin);
                var existing = FindInstalledMod(installedMods, depPkg);
                if (existing != null && MeetsMinimumVersion(existing.Version, reqMin))
                {
                    if (!existing.IsPreExisting && !existing.IsEnabled && enableSet.Add(existing.FullName))
                        plan.DependenciesToEnable.Add(existing.FullName);
                }
                else
                {
                    var chosen = SelectBestVersion(depPkg, reqMin);
                    if (chosen != null)
                    {
                        plan.Steps.Add(new ThunderstoreInstallStep
                        {
                            Package = depPkg,
                            Version = chosen,
                            IsDependency = true,
                            RequiredMinVersion = reqMin,
                            InstalledVersion = existing?.Version
                        });
                    }
                    else if (!missingMap.ContainsKey(pkgFullName))
                    {
                        missingMap[pkgFullName] = string.IsNullOrWhiteSpace(reqMin)
                            ? $"{depPkg.Name} (no downloadable version available)"
                            : $"{depPkg.Name} (requires >= v{reqMin}, latest available is v{depPkg.LatestVersion})";
                    }
                }
            }

            Visit(rootPackage.FullName);
            plan.MissingDependencies.AddRange(missingMap.Values);
            return plan;
        }

        public static Task<int> InstallPackageWithDependenciesAsync(
            ThunderstorePackage rootPackage,
            IReadOnlyList<ThunderstorePackage> catalog,
            string gameInstallDir,
            Action<string>? statusCallback = null,
            ThunderstoreVersion? targetVersion = null,
            CancellationToken cancellationToken = default)
            => InstallPackageWithDependenciesAsync(
                rootPackage,
                catalog,
                gameInstallDir,
                precomputedPlan: null,
                statusCallback,
                targetVersion,
                progressCallback: null,
                downloadAndExtractOverride: null,
                cancellationToken);

        public static Task<int> InstallPackageWithDependenciesAsync(
            ThunderstorePackage rootPackage,
            IReadOnlyList<ThunderstorePackage> catalog,
            string gameInstallDir,
            ThunderstoreInstallPlan? precomputedPlan,
            Action<string>? statusCallback = null,
            ThunderstoreVersion? targetVersion = null,
            Action<ThunderstoreInstallProgress>? progressCallback = null,
            CancellationToken cancellationToken = default)
            => InstallPackageWithDependenciesAsync(
                rootPackage,
                catalog,
                gameInstallDir,
                precomputedPlan,
                statusCallback,
                targetVersion,
                progressCallback,
                downloadAndExtractOverride: null,
                cancellationToken);

        internal static async Task<int> InstallPackageWithDependenciesAsync(
            ThunderstorePackage rootPackage,
            IReadOnlyList<ThunderstorePackage> catalog,
            string gameInstallDir,
            ThunderstoreInstallPlan? precomputedPlan,
            Action<string>? statusCallback,
            ThunderstoreVersion? targetVersion,
            Action<ThunderstoreInstallProgress>? progressCallback,
            Func<string, string, string, CancellationToken, Task<List<string>>>? downloadAndExtractOverride,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(gameInstallDir) || !Directory.Exists(gameInstallDir))
                throw new DirectoryNotFoundException("Game installation folder was not found.");

            var plan = precomputedPlan ?? ResolveInstallPlan(
                rootPackage,
                catalog,
                LoadInstalledMods(gameInstallDir),
                targetVersion);

            int totalSteps = plan.Steps.Count;
            int depTotal = plan.Steps.Count(s => s.IsDependency);

            if (plan.DependenciesToEnable.Count > 0)
            {
                statusCallback?.Invoke("Enabling required mods...");
                progressCallback?.Invoke(new ThunderstoreInstallProgress
                {
                    Stage = ThunderstoreInstallStage.Preparing,
                    PackageName = rootPackage.Name,
                    Version = targetVersion?.VersionNumber ?? rootPackage.LatestVersion,
                    TotalSteps = totalSteps,
                    TotalDependencies = depTotal,
                    StatusText = "Enabling required mods...",
                    DetailText = $"{plan.DependenciesToEnable.Count} required mod(s)"
                });

                foreach (var fullName in plan.DependenciesToEnable)
                    SetModEnabled(gameInstallDir, fullName, true);
            }

            var installed = LoadTrackedManifestOnly(gameInstallDir);
            int depIndex = 0;
            int stepIndex = 0;
            int installedCount = 0;

            foreach (var step in plan.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string versionNumber = step.Version.VersionNumber;
                string downloadUrl = step.Version.DownloadUrl;
                if (string.IsNullOrWhiteSpace(downloadUrl))
                    continue;

                stepIndex++;
                if (step.IsDependency)
                    depIndex++;

                string stepTitle = step.IsDependency
                    ? (!string.IsNullOrWhiteSpace(step.InstalledVersion)
                        ? $"Updating required mod ({depIndex}/{depTotal}): {step.Package.Name} v{step.InstalledVersion} -> v{versionNumber}"
                        : $"Installing required mod ({depIndex}/{depTotal}): {step.Package.Name} v{versionNumber}")
                    : $"Downloading {step.Package.Name} v{versionNumber}";

                statusCallback?.Invoke($"{stepTitle}...");

                List<string> trackedFiles;
                if (downloadAndExtractOverride != null)
                {
                    progressCallback?.Invoke(new ThunderstoreInstallProgress
                    {
                        Stage = ThunderstoreInstallStage.Downloading,
                        PackageName = step.Package.Name,
                        Version = versionNumber,
                        IsDependency = step.IsDependency,
                        StepIndex = stepIndex,
                        TotalSteps = totalSteps,
                        DependencyIndex = step.IsDependency ? depIndex : 0,
                        TotalDependencies = depTotal,
                        TotalBytes = step.Version.FileSize > 0 ? step.Version.FileSize : null,
                        StatusText = $"{stepTitle}...",
                        DetailText = totalSteps > 1 ? $"Step {stepIndex}/{totalSteps}" : string.Empty
                    });
                    trackedFiles = await downloadAndExtractOverride(step.Package.FullName, downloadUrl, gameInstallDir, cancellationToken);
                }
                else
                {
                    long? expectedSize = step.Version.FileSize > 0 ? step.Version.FileSize : null;
                    trackedFiles = await DownloadAndExtractPackageAsync(
                        step.Package.FullName,
                        downloadUrl,
                        gameInstallDir,
                        expectedSize,
                        (bytes, total, speed) =>
                        {
                            string speedText = FormatTransferSpeed(speed);
                            string sizeText = total is > 0
                                ? $"{FormatByteSize(bytes)} / {FormatByteSize(total.Value)} · {Math.Clamp((double)bytes / total.Value * 100.0, 0, 100):F0}%"
                                : FormatByteSize(bytes);
                            string detail = string.IsNullOrEmpty(speedText) ? sizeText : $"{sizeText} · {speedText}";
                            if (totalSteps > 1)
                                detail = $"Step {stepIndex}/{totalSteps} · {detail}";

                            progressCallback?.Invoke(new ThunderstoreInstallProgress
                            {
                                Stage = ThunderstoreInstallStage.Downloading,
                                PackageName = step.Package.Name,
                                Version = versionNumber,
                                IsDependency = step.IsDependency,
                                StepIndex = stepIndex,
                                TotalSteps = totalSteps,
                                DependencyIndex = step.IsDependency ? depIndex : 0,
                                TotalDependencies = depTotal,
                                BytesDownloaded = bytes,
                                TotalBytes = total,
                                BytesPerSecond = speed,
                                StatusText = $"{stepTitle}...",
                                DetailText = detail
                            });
                        },
                        (done, totalFiles) =>
                        {
                            string detail = totalFiles > 0
                                ? $"Extracting files ({done}/{totalFiles})..."
                                : "Extracting files...";
                            if (totalSteps > 1)
                                detail = $"Step {stepIndex}/{totalSteps} · {detail}";

                            progressCallback?.Invoke(new ThunderstoreInstallProgress
                            {
                                Stage = ThunderstoreInstallStage.Extracting,
                                PackageName = step.Package.Name,
                                Version = versionNumber,
                                IsDependency = step.IsDependency,
                                StepIndex = stepIndex,
                                TotalSteps = totalSteps,
                                DependencyIndex = step.IsDependency ? depIndex : 0,
                                TotalDependencies = depTotal,
                                ExtractedFiles = done,
                                TotalFiles = totalFiles,
                                StatusText = $"Extracting {step.Package.Name} v{versionNumber}...",
                                DetailText = detail
                            });
                        },
                        cancellationToken);
                }

                var existing = installed.FirstOrDefault(m =>
                    string.Equals(m.FullName, step.Package.FullName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    var protectedFiles = new HashSet<string>(
                        trackedFiles.Select(NormalizeRelPath),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var other in installed)
                    {
                        if (ReferenceEquals(other, existing))
                            continue;
                        foreach (var rel in other.Files)
                            protectedFiles.Add(NormalizeRelPath(rel));
                    }

                    foreach (var oldRel in existing.Files)
                    {
                        if (protectedFiles.Contains(NormalizeRelPath(oldRel)))
                            continue;
                        try
                        {
                            string oldPath = Path.Combine(gameInstallDir, oldRel);
                            if (File.Exists(oldPath))
                                File.Delete(oldPath);
                        }
                        catch { }
                    }

                    installed.Remove(existing);
                }

                installed.Add(new InstalledModEntry
                {
                    FullName = step.Package.FullName,
                    Name = step.Package.Name,
                    Version = versionNumber,
                    IsEnabled = true,
                    Files = trackedFiles
                });
                SaveInstalledMods(gameInstallDir, installed);
                installedCount++;

                progressCallback?.Invoke(new ThunderstoreInstallProgress
                {
                    Stage = ThunderstoreInstallStage.Applying,
                    PackageName = step.Package.Name,
                    Version = versionNumber,
                    IsDependency = step.IsDependency,
                    StepIndex = stepIndex,
                    TotalSteps = totalSteps,
                    DependencyIndex = step.IsDependency ? depIndex : 0,
                    TotalDependencies = depTotal,
                    StatusText = $"Finalizing {step.Package.Name} v{versionNumber}...",
                    DetailText = totalSteps > 1 ? $"Step {stepIndex}/{totalSteps} complete" : "Saved mod manifest"
                });
            }

            return installedCount;
        }

        internal static string FormatByteSize(long bytes)
        {
            if (bytes >= 1024 * 1024)
                return $"{bytes / (1024.0 * 1024.0):F1} MB";
            if (bytes >= 1024)
                return $"{bytes / 1024.0:F0} KB";
            return $"{Math.Max(0, bytes)} B";
        }

        internal static string FormatTransferSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0)
                return string.Empty;
            return $"{FormatByteSize((long)bytesPerSecond)}/s";
        }

        private static ThunderstoreVersion? SelectBestVersion(ThunderstorePackage package, string? minVersion)
        {
            ThunderstoreVersion? best = null;
            foreach (var v in package.Versions)
            {
                if (string.IsNullOrWhiteSpace(v.DownloadUrl) || !MeetsMinimumVersion(v.VersionNumber, minVersion))
                    continue;

                if (best == null || (TryCompareVersions(v.VersionNumber, best.VersionNumber) is int cmp && cmp > 0))
                    best = v;
            }
            return best;
        }

        private static bool TryParseVersion(string? raw, out int[] core, out string prerelease)
        {
            core = Array.Empty<int>();
            prerelease = string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string v = raw.Trim();
            if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                v = v[1..].Trim();

            int plusIdx = v.IndexOf('+');
            if (plusIdx >= 0)
                v = v[..plusIdx];

            int dashIdx = v.IndexOf('-');
            if (dashIdx >= 0)
            {
                prerelease = v[(dashIdx + 1)..].Trim();
                v = v[..dashIdx];
            }

            var segments = v.Split('.');
            if (segments.Length == 0)
                return false;

            var parsed = new int[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                if (!int.TryParse(segments[i], out parsed[i]))
                    return false;
            }

            core = parsed;
            return true;
        }

        private static string NormalizePackageName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            return new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        private static string ExtractNameFromFullName(string fullName)
        {
            int dashIdx = fullName.IndexOf('-');
            return dashIdx >= 0 && dashIdx + 1 < fullName.Length ? fullName[(dashIdx + 1)..] : fullName;
        }

        public static void SetModEnabled(string gameInstallDir, string fullName, bool enable)
        {
            var installed = LoadTrackedManifestOnly(gameInstallDir);
            var entry = installed.FirstOrDefault(m =>
                string.Equals(m.FullName, fullName, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return;

            var updatedFiles = new List<string>(entry.Files.Count);
            foreach (var relPath in entry.Files)
            {
                string currentPath = Path.Combine(gameInstallDir, relPath);
                if (enable && relPath.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase))
                {
                    string newRel = relPath[..^".disabled".Length];
                    string targetPath = Path.Combine(gameInstallDir, newRel);
                    if (File.Exists(currentPath))
                        File.Move(currentPath, targetPath, overwrite: true);
                    updatedFiles.Add(newRel);
                }
                else if (!enable && relPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    string newRel = relPath + ".disabled";
                    string targetPath = Path.Combine(gameInstallDir, newRel);
                    if (File.Exists(currentPath))
                        File.Move(currentPath, targetPath, overwrite: true);
                    updatedFiles.Add(newRel);
                }
                else
                {
                    updatedFiles.Add(relPath);
                }
            }

            entry.Files = updatedFiles;
            entry.IsEnabled = enable;
            entry.IsPreExisting = false;
            SaveInstalledMods(gameInstallDir, installed.Where(m => !m.IsPreExisting).ToList());
        }

        public static void UninstallMod(string gameInstallDir, string fullName)
        {
            var installed = LoadInstalledMods(gameInstallDir);
            var entry = installed.FirstOrDefault(m =>
                string.Equals(m.FullName, fullName, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return;

            foreach (var relPath in entry.Files)
            {
                try
                {
                    string fullPath = Path.Combine(gameInstallDir, relPath);
                    if (File.Exists(fullPath))
                        File.Delete(fullPath);
                }
                catch { }
            }

            installed.Remove(entry);
            SaveInstalledMods(gameInstallDir, installed.Where(m => !m.IsPreExisting).ToList());
        }

        private static async Task<List<string>> DownloadAndExtractPackageAsync(
            string packageFullName,
            string downloadUrl,
            string gameInstallDir,
            long? expectedFileSize = null,
            Action<long, long?, double>? onDownloadProgress = null,
            Action<int, int>? onExtractProgress = null,
            CancellationToken cancellationToken = default)
        {
            string tempZip = Path.Combine(Path.GetTempPath(), $"hz_mod_{Guid.NewGuid():N}.zip");

            try
            {
                using (var response = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    long? totalBytes = response.Content.Headers.ContentLength is > 0
                        ? response.Content.Headers.ContentLength
                        : (expectedFileSize is > 0 ? expectedFileSize : null);

                    onDownloadProgress?.Invoke(0, totalBytes, 0);

                    await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using var fs = File.Create(tempZip);

                    byte[] buffer = new byte[81920];
                    long totalRead = 0;
                    var sw = Stopwatch.StartNew();
                    long lastReportMs = 0;

                    while (true)
                    {
                        int read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                        if (read <= 0)
                            break;

                        await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        totalRead += read;

                        long elapsedMs = sw.ElapsedMilliseconds;
                        if (elapsedMs - lastReportMs >= 100)
                        {
                            double speed = elapsedMs > 0 ? totalRead * 1000.0 / elapsedMs : 0;
                            onDownloadProgress?.Invoke(totalRead, totalBytes, speed);
                            lastReportMs = elapsedMs;
                        }
                    }

                    double finalElapsedSec = sw.Elapsed.TotalSeconds;
                    double finalSpeed = finalElapsedSec > 0 ? totalRead / finalElapsedSec : 0;
                    onDownloadProgress?.Invoke(totalRead, totalBytes ?? totalRead, finalSpeed);
                }

                return ExtractArchiveToGameDir(tempZip, packageFullName, gameInstallDir, onExtractProgress, cancellationToken);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        internal static List<string> ExtractArchiveToGameDir(
            string zipPath,
            string packageFullName,
            string gameInstallDir,
            Action<int, int>? onExtractProgress = null,
            CancellationToken cancellationToken = default)
        {
            var extractedRelPaths = new List<string>();
            using var archive = ZipFile.OpenRead(zipPath);
            bool isPackRoot = archive.Entries.Any(e =>
                e.FullName.StartsWith("BepInExPack/", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Name, "winhttp.dll", StringComparison.OrdinalIgnoreCase));

            string rootFull = Path.GetFullPath(gameInstallDir);
            int totalFiles = archive.Entries.Count(e => !string.IsNullOrEmpty(e.Name));
            int processed = 0;
            var sw = Stopwatch.StartNew();
            long lastReportMs = 0;

            onExtractProgress?.Invoke(0, totalFiles);

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                processed++;
                string entryPath = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (!entryPath.Contains('/') && MetadataOnlyFiles.Contains(entry.Name))
                    continue;

                string relativeTarget = MapArchiveEntryTarget(entryPath, packageFullName, isPackRoot);
                if (string.IsNullOrWhiteSpace(relativeTarget))
                    continue;

                string destPath = Path.GetFullPath(Path.Combine(rootFull, relativeTarget));
                if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    continue;

                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(destDir))
                    Directory.CreateDirectory(destDir);

                entry.ExtractToFile(destPath, overwrite: true);
                extractedRelPaths.Add(Path.GetRelativePath(rootFull, destPath));

                long elapsedMs = sw.ElapsedMilliseconds;
                if (elapsedMs - lastReportMs >= 50)
                {
                    onExtractProgress?.Invoke(processed, totalFiles);
                    lastReportMs = elapsedMs;
                }
            }

            onExtractProgress?.Invoke(processed, totalFiles);
            return extractedRelPaths;
        }

        private static string MapArchiveEntryTarget(string entryPath, string packageFullName, bool isPackRoot)
        {
            if (entryPath.StartsWith("BepInExPack/", StringComparison.OrdinalIgnoreCase))
                return entryPath["BepInExPack/".Length..];

            if (isPackRoot || entryPath.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase))
                return entryPath;

            if (entryPath.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) ||
                entryPath.StartsWith("patchers/", StringComparison.OrdinalIgnoreCase) ||
                entryPath.StartsWith("config/", StringComparison.OrdinalIgnoreCase) ||
                entryPath.StartsWith("core/", StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine("BepInEx", entryPath);
            }

            return Path.Combine("BepInEx", "plugins", packageFullName, entryPath);
        }

        public static async Task<string> GetPackageReadmeHtmlAsync(
            string owner,
            string name,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(name))
                return string.Empty;

            string key = $"{owner}/{name}";
            if (ReadmeMemoryCache.TryGetValue(key, out string? cached))
                return cached;

            try
            {
                string url = $"https://thunderstore.io/api/cyberstorm/package/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}/latest/readme/";
                using var response = await Http.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return string.Empty;

                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                string html = doc.RootElement.TryGetProperty("html", out var htmlEl) ? (htmlEl.GetString() ?? string.Empty) : string.Empty;
                ReadmeMemoryCache[key] = html;
                return html;
            }
            catch
            {
                return string.Empty;
            }
        }


    }
}
