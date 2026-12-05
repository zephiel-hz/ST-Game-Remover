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

        public static async Task<int> InstallPackageWithDependenciesAsync(
            ThunderstorePackage rootPackage,
            IReadOnlyList<ThunderstorePackage> catalog,
            string gameInstallDir,
            Action<string>? statusCallback = null,
            ThunderstoreVersion? targetVersion = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(gameInstallDir) || !Directory.Exists(gameInstallDir))
                throw new DirectoryNotFoundException("Game installation folder was not found.");

            var packageLookup = catalog
                .Where(p => !string.IsNullOrWhiteSpace(p.FullName))
                .GroupBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var installQueue = new List<(ThunderstorePackage Package, ThunderstoreVersion? Version)>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Collect(ThunderstorePackage pkg, ThunderstoreVersion? versionOverride)
            {
                if (!visited.Add(pkg.FullName))
                    return;

                var resolvedVersion = versionOverride ?? pkg.Latest;
                foreach (var dep in resolvedVersion?.Dependencies ?? Enumerable.Empty<string>())
                {
                    string depFullName = ExtractDependencyFullName(dep);
                    if (string.IsNullOrWhiteSpace(depFullName) ||
                        depFullName.Equals("ebkr-r2modman", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (packageLookup.TryGetValue(depFullName, out var depPkg))
                        Collect(depPkg, null);
                }

                installQueue.Add((pkg, resolvedVersion));
            }

            Collect(rootPackage, targetVersion);

            var installed = LoadTrackedManifestOnly(gameInstallDir);
            int installedCount = 0;

            foreach (var (pkg, resolvedVersion) in installQueue)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string versionNumber = resolvedVersion?.VersionNumber ?? pkg.LatestVersion;
                string downloadUrl = resolvedVersion?.DownloadUrl ?? pkg.DownloadUrl;

                var existing = installed.FirstOrDefault(m =>
                    string.Equals(m.FullName, pkg.FullName, StringComparison.OrdinalIgnoreCase));
                if (existing != null && string.Equals(existing.Version, versionNumber, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(downloadUrl))
                    continue;

                statusCallback?.Invoke($"Downloading {pkg.Name} v{versionNumber}...");
                var trackedFiles = await DownloadAndExtractPackageAsync(pkg.FullName, downloadUrl, gameInstallDir, cancellationToken);

                if (existing != null)
                    installed.Remove(existing);

                installed.Add(new InstalledModEntry
                {
                    FullName = pkg.FullName,
                    Name = pkg.Name,
                    Version = versionNumber,
                    IsEnabled = true,
                    Files = trackedFiles
                });
                installedCount++;
            }

            SaveInstalledMods(gameInstallDir, installed);
            return installedCount;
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
            CancellationToken cancellationToken)
        {
            string tempZip = Path.Combine(Path.GetTempPath(), $"hz_mod_{Guid.NewGuid():N}.zip");
            var extractedRelPaths = new List<string>();

            try
            {
                using (var response = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                {
                    response.EnsureSuccessStatusCode();
                    await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    await using var fs = File.Create(tempZip);
                    await netStream.CopyToAsync(fs, cancellationToken);
                }

                using var archive = ZipFile.OpenRead(tempZip);
                bool isPackRoot = archive.Entries.Any(e =>
                    e.FullName.StartsWith("BepInExPack/", StringComparison.OrdinalIgnoreCase) ||
                    e.FullName.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Name, "winhttp.dll", StringComparison.OrdinalIgnoreCase));

                string rootFull = Path.GetFullPath(gameInstallDir);

                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;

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
                }
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }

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

        private static string ExtractDependencyFullName(string dependencyString)
        {
            var parts = dependencyString.Split('-', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? $"{parts[0]}-{parts[1]}" : dependencyString.Trim();
        }
    }
}
