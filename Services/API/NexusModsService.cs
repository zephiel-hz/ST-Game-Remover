using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SteamPluginManager.Services.API
{
    public sealed class NexusGame
    {
        public string Name { get; set; } = string.Empty;
        public string DomainName { get; set; } = string.Empty;
        public int ModCount { get; set; }
        public int InstalledAppId { get; set; }
        public string InstalledGamePath { get; set; } = string.Empty;
    }

    public sealed class NexusMod
    {
        public int ModId { get; set; }
        public int GameId { get; set; }
        public string DomainName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Uploader { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public long Downloads { get; set; }
        public int Endorsements { get; set; }
        public long FileSizeKb { get; set; }
        public string PictureUrl { get; set; } = string.Empty;
        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public List<string> Tags { get; set; } = new();

        public string PageUrl => $"https://www.nexusmods.com/{DomainName}/mods/{ModId}";
        public string FilesPageUrl => $"{PageUrl}?tab=files";

        public string FormattedDownloads => FormatCount(Downloads);
        public string FormattedEndorsements => FormatCount(Endorsements);
        public string FormattedSize => FileSizeKb >= 1024
            ? $"{FileSizeKb / 1024.0:F1} MB"
            : FileSizeKb > 0 ? $"{FileSizeKb} KB" : "-";

        private static string FormatCount(long value) => value >= 1_000_000
            ? $"{value / 1_000_000.0:F1}M"
            : value >= 1_000
                ? $"{value / 1_000.0:F1}K"
                : value.ToString();
    }

    public sealed class NexusModFile
    {
        public int FileId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public long SizeKb { get; set; }
        public string CategoryName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DateTime? UploadedAt { get; set; }
        public string SizeLabel => SizeKb >= 1024 ? $"{SizeKb / 1024.0:F1} MB" : $"{SizeKb} KB";
    }

    public sealed class NexusModRequirement
    {
        public int ModId { get; set; }
        public string ModName { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
    }

    public sealed class NexusInstalledModEntry
    {
        public string ModKey { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public List<string> Files { get; set; } = new();
    }

    public sealed class NexusArchiveInstallPlan
    {
        public string TargetRelativeDir { get; set; } = string.Empty;
        public string StripPrefix { get; set; } = string.Empty;
        public string DetectedReason { get; set; } = string.Empty;
        public string ReadmeSnippet { get; set; } = string.Empty;
    }

    public static class NexusModsService
    {
        private const string GraphQlEndpoint = "https://api.nexusmods.com/v2/graphql";
        private const string RestBaseUrl = "https://api.nexusmods.com/v1";
        private const string InstalledManifestFileName = ".hz_nexus_mods.json";

        private static readonly string AppDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager");

        private static readonly string ApiKeyFilePath = Path.Combine(AppDataFolder, "nexus_api_key.txt");

        private static readonly HttpClient Http = new(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true
        })
        {
            Timeout = TimeSpan.FromSeconds(45)
        };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        static NexusModsService()
        {
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HZLuaManager/1.0");
        }

        public static string GetSavedApiKey()
        {
            try
            {
                return File.Exists(ApiKeyFilePath) ? File.ReadAllText(ApiKeyFilePath).Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static void SaveApiKey(string? apiKey)
        {
            Directory.CreateDirectory(AppDataFolder);
            string trimmed = apiKey?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(trimmed))
            {
                if (File.Exists(ApiKeyFilePath))
                    File.Delete(ApiKeyFilePath);
            }
            else
            {
                File.WriteAllText(ApiKeyFilePath, trimmed);
            }
        }

        public static async Task<List<NexusGame>> FindGamesForInstalledAsync(
            IReadOnlyDictionary<int, (string Name, string InstallPath)> installedGames,
            CancellationToken cancellationToken = default)
        {
            var matched = new ConcurrentBag<NexusGame>();
            using var gate = new SemaphoreSlim(5);

            var tasks = installedGames.Select(async kvp =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    string searchName = Regex.Replace(kvp.Value.Name, @"[™®©:]", " ").Trim();
                    if (string.IsNullOrWhiteSpace(searchName))
                        return;

                    string query = "{ games(count: 5, filter: { name: { value: " +
                                   JsonSerializer.Serialize(searchName) +
                                   ", op: WILDCARD } }) { nodes { name domainName modCount } } }";

                    using var doc = await PostGraphQlAsync(query, cancellationToken);
                    if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
                        !dataEl.TryGetProperty("games", out var gamesEl) ||
                        !gamesEl.TryGetProperty("nodes", out var nodesEl) ||
                        nodesEl.ValueKind != JsonValueKind.Array)
                    {
                        return;
                    }

                    string targetNorm = NormalizeName(kvp.Value.Name);
                    foreach (var node in nodesEl.EnumerateArray())
                    {
                        string gName = node.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty;
                        string domain = node.TryGetProperty("domainName", out var dEl) ? (dEl.GetString() ?? string.Empty) : string.Empty;
                        int modCount = node.TryGetProperty("modCount", out var mEl) && mEl.TryGetInt32(out int mc) ? mc : 0;

                        if (string.IsNullOrWhiteSpace(domain) || modCount <= 0)
                            continue;

                        if (string.Equals(NormalizeName(gName), targetNorm, StringComparison.Ordinal))
                        {
                            matched.Add(new NexusGame
                            {
                                Name = gName,
                                DomainName = domain,
                                ModCount = modCount,
                                InstalledAppId = kvp.Key,
                                InstalledGamePath = kvp.Value.InstallPath
                            });
                            break;
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks);

            return matched
                .GroupBy(g => g.DomainName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static async Task<(int TotalCount, List<NexusMod> Mods)> GetModsAsync(
            string domainName,
            string searchQuery,
            string sortKey,
            int offset,
            int count,
            CancellationToken cancellationToken = default)
        {
            string sortClause = sortKey switch
            {
                "endorsements" => "[{ endorsements: { direction: DESC } }]",
                "updated" => "[{ updatedAt: { direction: DESC } }]",
                _ => "[{ downloads: { direction: DESC } }]"
            };

            string filterClause = string.IsNullOrWhiteSpace(searchQuery)
                ? $"{{ gameDomainName: {{ value: {JsonSerializer.Serialize(domainName)} }} }}"
                : $"{{ gameDomainName: {{ value: {JsonSerializer.Serialize(domainName)} }}, name: {{ value: {JsonSerializer.Serialize(searchQuery.Trim())}, op: WILDCARD }} }}";

            string query =
                $"{{ mods(count: {count}, offset: {offset}, filter: {filterClause}, sort: {sortClause}) {{ " +
                "totalCount nodes { name summary modId gameId category fileSize downloads endorsements pictureUrl version author createdAt updatedAt uploader { name } tags { name } } } }";

            using var doc = await PostGraphQlAsync(query, cancellationToken);
            if (!doc.RootElement.TryGetProperty("data", out var dataEl) ||
                !dataEl.TryGetProperty("mods", out var modsEl))
            {
                return (0, new List<NexusMod>());
            }

            int total = modsEl.TryGetProperty("totalCount", out var totalEl) && totalEl.TryGetInt32(out int t) ? t : 0;
            var list = new List<NexusMod>();

            if (modsEl.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in nodesEl.EnumerateArray())
                {
                    DateTime? updated = n.TryGetProperty("updatedAt", out var uEl) && uEl.ValueKind == JsonValueKind.String &&
                        DateTime.TryParse(uEl.GetString(), out var parsedDate)
                        ? parsedDate
                        : null;
                    DateTime? created = n.TryGetProperty("createdAt", out var cEl) && cEl.ValueKind == JsonValueKind.String &&
                        DateTime.TryParse(cEl.GetString(), out var parsedCreated)
                        ? parsedCreated
                        : null;
                    string uploader = n.TryGetProperty("uploader", out var upEl) && upEl.ValueKind == JsonValueKind.Object &&
                        upEl.TryGetProperty("name", out var upNameEl)
                        ? (upNameEl.GetString() ?? string.Empty)
                        : string.Empty;

                    list.Add(new NexusMod
                    {
                        ModId = n.TryGetProperty("modId", out var idEl) && idEl.TryGetInt32(out int mid) ? mid : 0,
                        GameId = n.TryGetProperty("gameId", out var gidEl) && gidEl.TryGetInt32(out int gid) ? gid : 0,
                        DomainName = domainName,
                        Name = n.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? string.Empty) : string.Empty,
                        Summary = n.TryGetProperty("summary", out var sumEl) ? (sumEl.GetString() ?? string.Empty) : string.Empty,
                        Description = n.TryGetProperty("description", out var descEl) ? (descEl.GetString() ?? string.Empty) : string.Empty,
                        Author = n.TryGetProperty("author", out var authEl) ? (authEl.GetString() ?? string.Empty) : string.Empty,
                        Uploader = uploader,
                        Category = n.TryGetProperty("category", out var catEl) ? (catEl.GetString() ?? string.Empty) : string.Empty,
                        Version = n.TryGetProperty("version", out var verEl) ? (verEl.GetString() ?? string.Empty) : string.Empty,
                        Downloads = n.TryGetProperty("downloads", out var dlEl) && dlEl.TryGetInt64(out long dl) ? dl : 0,
                        Endorsements = n.TryGetProperty("endorsements", out var endEl) && endEl.TryGetInt32(out int end) ? end : 0,
                        FileSizeKb = n.TryGetProperty("fileSize", out var fsEl) && fsEl.TryGetInt64(out long fskb) ? fskb : 0,
                        PictureUrl = n.TryGetProperty("pictureUrl", out var picEl) ? (picEl.GetString() ?? string.Empty) : string.Empty,
                        CreatedAt = created,
                        UpdatedAt = updated,
                        Tags = n.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array
                            ? tagsEl.EnumerateArray()
                                .Select(t => t.TryGetProperty("name", out var tn) ? (tn.GetString() ?? string.Empty) : string.Empty)
                                .Where(s => !string.IsNullOrWhiteSpace(s))
                                .ToList()
                            : new List<string>()
                    });
                }
            }

            return (total, list);
        }

        public static async Task<(List<NexusModFile> Files, List<NexusModRequirement> Requirements, string Description)> GetModWebDetailsAsync(
            string domainName,
            int gameId,
            int modId,
            CancellationToken cancellationToken = default)
        {
            if (gameId <= 0 || modId <= 0)
                return (new List<NexusModFile>(), new List<NexusModRequirement>(), string.Empty);

            string filesPart = $"modFiles(modId: \"{modId}\", gameId: \"{gameId}\") {{ fileId name version sizeInBytes category date description }}";
            string reqPart = $"mods(count: 1, filter: {{ gameId: {{ value: \"{gameId}\" }}, modId: {{ value: \"{modId}\" }} }}) {{ nodes {{ description modRequirements {{ nexusRequirements {{ nodes {{ modId modName url notes }} }} }} }} }}";

            string query = $"{{ {filesPart} {reqPart} }}";
            using var doc = await PostGraphQlAsync(query, cancellationToken);

            var files = new List<NexusModFile>();
            var reqs = new List<NexusModRequirement>();
            string description = string.Empty;

            if (!doc.RootElement.TryGetProperty("data", out var dataEl))
                return (files, reqs, description);

            if (dataEl.TryGetProperty("modFiles", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in filesEl.EnumerateArray())
                {
                    long bytes = 0;
                    if (f.TryGetProperty("sizeInBytes", out var sEl))
                    {
                        if (sEl.ValueKind == JsonValueKind.Number)
                            sEl.TryGetInt64(out bytes);
                        else if (sEl.ValueKind == JsonValueKind.String)
                            long.TryParse(sEl.GetString(), out bytes);
                    }

                    DateTime? uploaded = f.TryGetProperty("date", out var dEl) && dEl.TryGetInt64(out long unix) && unix > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime
                        : null;

                    files.Add(new NexusModFile
                    {
                        FileId = f.TryGetProperty("fileId", out var idEl) && idEl.TryGetInt32(out int fid) ? fid : 0,
                        Name = f.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty,
                        Version = f.TryGetProperty("version", out var vEl) ? (vEl.GetString() ?? string.Empty) : string.Empty,
                        SizeKb = Math.Max(0, bytes / 1024),
                        CategoryName = f.TryGetProperty("category", out var cEl) ? (cEl.GetString() ?? string.Empty) : string.Empty,
                        Description = f.TryGetProperty("description", out var descEl) ? (descEl.GetString() ?? string.Empty) : string.Empty,
                        UploadedAt = uploaded
                    });
                }
            }

            if (dataEl.TryGetProperty("mods", out var modsEl) &&
                modsEl.TryGetProperty("nodes", out var modNodesEl) &&
                modNodesEl.ValueKind == JsonValueKind.Array &&
                modNodesEl.GetArrayLength() > 0)
            {
                var firstMod = modNodesEl[0];
                if (firstMod.TryGetProperty("description", out var descEl))
                    description = descEl.GetString() ?? string.Empty;

                if (firstMod.TryGetProperty("modRequirements", out var modReqEl) &&
                    modReqEl.TryGetProperty("nexusRequirements", out var nexusReqEl) &&
                    nexusReqEl.TryGetProperty("nodes", out var reqNodesEl) &&
                    reqNodesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in reqNodesEl.EnumerateArray())
                    {
                        string modName = r.TryGetProperty("modName", out var mnEl) ? (mnEl.GetString() ?? string.Empty) : string.Empty;
                        if (string.IsNullOrWhiteSpace(modName))
                            continue;

                        int reqModId = 0;
                        if (r.TryGetProperty("modId", out var rIdEl))
                        {
                            if (rIdEl.ValueKind == JsonValueKind.Number)
                                rIdEl.TryGetInt32(out reqModId);
                            else if (rIdEl.ValueKind == JsonValueKind.String)
                                int.TryParse(rIdEl.GetString(), out reqModId);
                        }

                        reqs.Add(new NexusModRequirement
                        {
                            ModId = reqModId,
                            ModName = modName,
                            Url = r.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? string.Empty) : string.Empty,
                            Notes = r.TryGetProperty("notes", out var noteEl) ? (noteEl.GetString() ?? string.Empty) : string.Empty
                        });
                    }
                }
            }

            return (files, reqs, description);
        }

        public static async Task<List<NexusModFile>> GetModFilesAsync(
            string domainName,
            int modId,
            string apiKey,
            CancellationToken cancellationToken = default)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{RestBaseUrl}/games/{Uri.EscapeDataString(domainName)}/mods/{modId}/files.json");
            req.Headers.TryAddWithoutValidation("apikey", apiKey);

            using var res = await Http.SendAsync(req, cancellationToken);
            if (!res.IsSuccessStatusCode)
                throw new HttpRequestException($"NexusMods API returned HTTP {(int)res.StatusCode}.");

            using var stream = await res.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var files = new List<NexusModFile>();

            if (doc.RootElement.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in filesEl.EnumerateArray())
                {
                    files.Add(new NexusModFile
                    {
                        FileId = f.TryGetProperty("file_id", out var idEl) && idEl.TryGetInt32(out int fid) ? fid : 0,
                        Name = f.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty,
                        Version = f.TryGetProperty("version", out var vEl) ? (vEl.GetString() ?? string.Empty) : string.Empty,
                        SizeKb = f.TryGetProperty("size_kb", out var sEl) && sEl.TryGetInt64(out long skb) ? skb : 0,
                        CategoryName = f.TryGetProperty("category_name", out var cEl) ? (cEl.GetString() ?? string.Empty) : string.Empty
                    });
                }
            }

            return files;
        }

        public static async Task<string> GetDirectDownloadUrlAsync(
            string domainName,
            int modId,
            int fileId,
            string apiKey,
            CancellationToken cancellationToken = default)
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"{RestBaseUrl}/games/{Uri.EscapeDataString(domainName)}/mods/{modId}/files/{fileId}/download_link.json");
            req.Headers.TryAddWithoutValidation("apikey", apiKey);

            using var res = await Http.SendAsync(req, cancellationToken);
            if (res.StatusCode == HttpStatusCode.Forbidden)
                throw new InvalidOperationException("Direct API download requires a NexusMods Premium account. Please download from the NexusMods web page and use 'Install Archive'.");
            if (res.StatusCode == HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("Invalid NexusMods API Key.");

            res.EnsureSuccessStatusCode();
            using var stream = await res.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var first = doc.RootElement[0];
                if (first.TryGetProperty("URI", out var uriEl))
                    return uriEl.GetString() ?? string.Empty;
            }

            throw new InvalidDataException("No download URL returned by NexusMods.");
        }

        public static async Task<int> DownloadAndInstallFileAsync(
            string directUrl,
            string gameInstallDir,
            string modName,
            string version,
            string modKey,
            CancellationToken cancellationToken = default)
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"hz_nexus_{Guid.NewGuid():N}.zip");
            try
            {
                using (var res = await Http.GetAsync(directUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                {
                    res.EnsureSuccessStatusCode();
                    await using var netStream = await res.Content.ReadAsStreamAsync(cancellationToken);
                    await using var fs = File.Create(tempFile);
                    await netStream.CopyToAsync(fs, cancellationToken);
                }

                return await Task.Run(() => InstallArchiveToGameFolder(tempFile, gameInstallDir, modName, version, modKey), cancellationToken);
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        public static NexusArchiveInstallPlan InspectArchiveInstallPlan(
            string archivePath,
            string gameInstallDir,
            string? modDescription = null)
        {
            if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
                throw new FileNotFoundException("Archive file not found.", archivePath);
            if (string.IsNullOrWhiteSpace(gameInstallDir) || !Directory.Exists(gameInstallDir))
                throw new DirectoryNotFoundException("Game installation folder was not found.");

            var entryPaths = new List<string>();
            var readmeTexts = new List<string>();

            using (var archive = ArchiveFactory.Open(archivePath))
            {
                foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
                {
                    string rel = entry.Key?.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(rel))
                        continue;

                    entryPaths.Add(rel);

                    string fileName = Path.GetFileName(rel);
                    if ((fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                         fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                         fileName.Contains("readme", StringComparison.OrdinalIgnoreCase)) &&
                        entry.Size > 0 && entry.Size <= 65536)
                    {
                        try
                        {
                            using var ms = new MemoryStream();
                            entry.WriteTo(ms);
                            ms.Position = 0;
                            using var sr = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                            string text = sr.ReadToEnd().Trim();
                            if (!string.IsNullOrWhiteSpace(text))
                                readmeTexts.Add($"[{fileName}]\n{text}");
                        }
                        catch { }
                    }
                }
            }

            var plan = new NexusArchiveInstallPlan();
            string combinedReadmes = string.Join("\n\n", readmeTexts);
            string plainDesc = string.IsNullOrWhiteSpace(modDescription)
                ? string.Empty
                : Regex.Replace(modDescription, @"\[/?[^\]]+\]", " ").Trim();

            if (!string.IsNullOrWhiteSpace(combinedReadmes))
            {
                plan.ReadmeSnippet = combinedReadmes.Length > 700 ? combinedReadmes[..700] + "..." : combinedReadmes;
            }
            else if (!string.IsNullOrWhiteSpace(plainDesc))
            {
                plan.ReadmeSnippet = plainDesc.Length > 500 ? plainDesc[..500] + "..." : plainDesc;
            }

            var gameRootDirs = new HashSet<string>(
                Directory.GetDirectories(gameInstallDir).Select(Path.GetFileName).Where(n => !string.IsNullOrWhiteSpace(n))!,
                StringComparer.OrdinalIgnoreCase);

            var topDirsInArchive = entryPaths
                .Select(p => p.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                .Where(parts => parts.Length > 1)
                .Select(parts => parts[0])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // 1. Archive top-level folder directly matches a folder in the game root (e.g. Content\..., BepInEx\..., APK\...)
            if (topDirsInArchive.Any(d => gameRootDirs.Contains(d)))
            {
                plan.DetectedReason = "Archive folder structure matches game root.";
                return plan;
            }

            // 2. Archive wraps everything in a single folder whose subfolder matches a game root folder (e.g. ModName\BepInEx\...)
            if (topDirsInArchive.Count == 1 && entryPaths.All(p => p.StartsWith(topDirsInArchive[0] + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                string wrapper = topDirsInArchive[0];
                var secondDirs = entryPaths
                    .Select(p => p.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                    .Where(parts => parts.Length > 2)
                    .Select(parts => parts[1])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (secondDirs.Any(d => gameRootDirs.Contains(d)))
                {
                    plan.StripPrefix = wrapper + Path.DirectorySeparatorChar;
                    plan.DetectedReason = $"Unwrapped '{wrapper}' to match game root.";
                    return plan;
                }
            }

            // 3. Parse target path hints from archive README/.txt and mod description
            string hintSource = $"{combinedReadmes}\n{plainDesc}";
            string? unrealPaksRel = FindUnrealPaksRelativePath(gameInstallDir);

            if (!string.IsNullOrWhiteSpace(hintSource))
            {
                // Unreal Engine ~mods hint
                if (Regex.IsMatch(hintSource, @"(?:Content[\\/]+Paks[\\/]+~mods|Paks[\\/]+~mods|\b~mods\b)", RegexOptions.IgnoreCase) &&
                    !string.IsNullOrWhiteSpace(unrealPaksRel))
                {
                    plan.TargetRelativeDir = Path.Combine(unrealPaksRel, "~mods");
                    plan.DetectedReason = "Detected Unreal ~mods target from README/description.";
                    return plan;
                }

                // BepInEx hint
                var bepMatch = Regex.Match(hintSource, @"\b(BepInEx[\\/]+(?:plugins|patchers|core|config))\b", RegexOptions.IgnoreCase);
                if (bepMatch.Success && Directory.Exists(Path.Combine(gameInstallDir, "BepInEx")))
                {
                    plan.TargetRelativeDir = bepMatch.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar);
                    plan.DetectedReason = $"Detected '{plan.TargetRelativeDir}' from README/description.";
                    return plan;
                }

                // Explicit steamapps/common/<Game>/<SubPath> hint
                var steamPathMatch = Regex.Match(hintSource, @"steamapps[\\/]+common[\\/]+[^\\/\r\n]+[\\/]+([^\r\n""'<>|]+)", RegexOptions.IgnoreCase);
                if (steamPathMatch.Success)
                {
                    string sub = steamPathMatch.Groups[1].Value.Trim().TrimEnd('\\', '/').Replace('/', Path.DirectorySeparatorChar);
                    if (!string.IsNullOrWhiteSpace(sub))
                    {
                        plan.TargetRelativeDir = sub;
                        plan.DetectedReason = $"Detected path '{sub}' from README/description.";
                        return plan;
                    }
                }
            }

            // 4. File-extension + game-engine heuristic fallback
            bool hasUnrealFiles = entryPaths.Any(p =>
                p.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) ||
                p.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) ||
                p.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase));
            if (hasUnrealFiles && !string.IsNullOrWhiteSpace(unrealPaksRel))
            {
                plan.TargetRelativeDir = Path.Combine(unrealPaksRel, "~mods");
                plan.DetectedReason = $"Detected Unreal Engine Paks folder for .pak mod.";
                return plan;
            }

            if (entryPaths.Any(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) &&
                Directory.Exists(Path.Combine(gameInstallDir, "BepInEx", "plugins")))
            {
                plan.TargetRelativeDir = Path.Combine("BepInEx", "plugins");
                plan.DetectedReason = "Detected BepInEx\\plugins folder for .dll mod.";
                return plan;
            }

            plan.DetectedReason = "No subfolder rule matched; defaulting to game root (you can change it below).";
            return plan;
        }

        private static string? FindUnrealPaksRelativePath(string gameInstallDir)
        {
            try
            {
                foreach (var paksDir in Directory.EnumerateDirectories(gameInstallDir, "Paks", SearchOption.AllDirectories))
                {
                    string? parentName = Path.GetFileName(Path.GetDirectoryName(paksDir));
                    if (string.Equals(parentName, "Content", StringComparison.OrdinalIgnoreCase))
                        return Path.GetRelativePath(gameInstallDir, paksDir);
                }
            }
            catch
            {
            }
            return null;
        }

        public static int InstallArchiveToGameFolder(
            string archivePath,
            string gameInstallDir,
            string modName,
            string version,
            string? modKey = null,
            string? targetRelativeDir = null,
            string? stripPrefix = null)
        {
            if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
                throw new FileNotFoundException("Archive file not found.", archivePath);
            if (string.IsNullOrWhiteSpace(gameInstallDir) || !Directory.Exists(gameInstallDir))
                throw new DirectoryNotFoundException("Game installation folder was not found.");

            string rootFull = Path.GetFullPath(gameInstallDir);
            string cleanTargetRel = (targetRelativeDir ?? string.Empty).Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar, ' ');
            string targetFull = string.IsNullOrWhiteSpace(cleanTargetRel)
                ? rootFull
                : Path.GetFullPath(Path.Combine(rootFull, cleanTargetRel));

            if (!targetFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Target installation folder must be inside the game directory.");

            Directory.CreateDirectory(targetFull);
            var trackedRelPaths = new List<string>();

            using (var archive = ArchiveFactory.Open(archivePath))
            {
                foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
                {
                    string relPath = entry.Key?.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar) ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(stripPrefix) &&
                        relPath.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        relPath = relPath[stripPrefix.Length..];
                    }

                    if (string.IsNullOrWhiteSpace(relPath))
                        continue;

                    string destPath = Path.GetFullPath(Path.Combine(targetFull, relPath));
                    if (!destPath.StartsWith(targetFull, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string? dir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrWhiteSpace(dir))
                        Directory.CreateDirectory(dir);

                    entry.WriteToFile(destPath, new ExtractionOptions { ExtractFullPath = false, Overwrite = true });
                    trackedRelPaths.Add(Path.GetRelativePath(rootFull, destPath));
                }
            }

            var installed = LoadInstalledMods(gameInstallDir);
            string resolvedKey = string.IsNullOrWhiteSpace(modKey) ? Path.GetFileNameWithoutExtension(archivePath) : modKey;
            installed.RemoveAll(m => string.Equals(m.ModKey, resolvedKey, StringComparison.OrdinalIgnoreCase));
            installed.Add(new NexusInstalledModEntry
            {
                ModKey = resolvedKey,
                Name = modName,
                Version = string.IsNullOrWhiteSpace(version) ? "archive" : version,
                Files = trackedRelPaths
            });

            File.WriteAllText(Path.Combine(rootFull, InstalledManifestFileName), JsonSerializer.Serialize(installed, JsonOptions));
            return trackedRelPaths.Count;
        }

        public static List<NexusInstalledModEntry> LoadInstalledMods(string gameInstallDir)
        {
            if (string.IsNullOrWhiteSpace(gameInstallDir) || !Directory.Exists(gameInstallDir))
                return new List<NexusInstalledModEntry>();

            string path = Path.Combine(gameInstallDir, InstalledManifestFileName);
            if (!File.Exists(path))
                return new List<NexusInstalledModEntry>();

            try
            {
                return JsonSerializer.Deserialize<List<NexusInstalledModEntry>>(File.ReadAllText(path), JsonOptions)
                    ?? new List<NexusInstalledModEntry>();
            }
            catch
            {
                return new List<NexusInstalledModEntry>();
            }
        }

        public static void UninstallMod(string gameInstallDir, string modKey)
        {
            var installed = LoadInstalledMods(gameInstallDir);
            var entry = installed.FirstOrDefault(m => string.Equals(m.ModKey, modKey, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return;

            foreach (var relPath in entry.Files)
            {
                try
                {
                    string full = Path.Combine(gameInstallDir, relPath);
                    if (File.Exists(full))
                        File.Delete(full);
                }
                catch { }
            }

            installed.Remove(entry);
            File.WriteAllText(Path.Combine(gameInstallDir, InstalledManifestFileName), JsonSerializer.Serialize(installed, JsonOptions));
        }

        public static string ConvertBbCodeToHtml(string bbCode)
        {
            if (string.IsNullOrWhiteSpace(bbCode))
                return string.Empty;

            string text = bbCode.Replace("\r\n", "\n").Replace('\r', '\n');
            text = Regex.Replace(text, @"\[heading\](.*?)\[/heading\]", "<h2>$1</h2>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[size=[4-7]\](.*?)\[/size\]", "<h2>$1</h2>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[size=\d+\](.*?)\[/size\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[color=[^\]]+\](.*?)\[/color\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[font=[^\]]+\](.*?)\[/font\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[b\](.*?)\[/b\]", "<strong>$1</strong>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[i\](.*?)\[/i\]", "<em>$1</em>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[u\](.*?)\[/u\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[s\](.*?)\[/s\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[code\](.*?)\[/code\]", "<pre>$1</pre>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[quote[^\]]*\](.*?)\[/quote\]", "<blockquote>$1</blockquote>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[spoiler[^\]]*\](.*?)\[/spoiler\]", "<blockquote>$1</blockquote>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[img\](https?://[^\[]+?)\[/img\]", "<img src=\"$1\" />", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[url=([^\]]+)\](.*?)\[/url\]", "<a href=\"$1\">$2</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[url\](.*?)\[/url\]", "<a href=\"$1\">$1</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[line\]|\[hr\]", "<hr/>", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"\[list=1\](.*?)\[/list\]", "<ol>$1</ol>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[list\](.*?)\[/list\]", "<ul>$1</ul>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[\*\]([^\n\[]+)", "<li>$1</li>", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"\[/?[a-z]+(?:=[^\]]*)?\]", string.Empty, RegexOptions.IgnoreCase);
            return text;
        }

        private static async Task<JsonDocument> PostGraphQlAsync(string query, CancellationToken cancellationToken)
        {
            string payload = JsonSerializer.Serialize(new { query });
            using var req = new HttpRequestMessage(HttpMethod.Post, GraphQlEndpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var res = await Http.SendAsync(req, cancellationToken);
            res.EnsureSuccessStatusCode();

            await using var stream = await res.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }

        private static string NormalizeName(string value)
            => Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);
    }
}
