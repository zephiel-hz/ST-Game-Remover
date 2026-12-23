using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace SteamPluginManager.Services.Steam
{
    public class OnlineFixInstallRecord
    {
        public int AppId { get; set; }
        public string GameName { get; set; } = string.Empty;
        public string TargetFolder { get; set; } = string.Empty;
        public List<string> InstalledRelativePaths { get; set; } = new();
        public List<string> BackedUpRelativePaths { get; set; } = new();
        public DateTime InstalledAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Service to track and manage files installed by Online-Fix packages into game folders.
    /// Supports saving/loading manifests in both AppData and local game directories,
    /// as well as heuristic detection of known Online-Fix signatures.
    /// </summary>
    public static class OnlineFixTrackerService
    {
        private static readonly object _fileLock = new();
        private static readonly string _trackingDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "OnlineFixManifests"
        );

        private static readonly string _backupsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "OnlineFixBackups"
        );

        private static readonly string _bypassTrackingDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "BypassManifests"
        );

        public const string GameFolderManifestFileName = ".onlinefix_manifest.json";
        public const string BypassFolderManifestFileName = ".bypass_manifest.json";

        private static readonly string[] KnownOnlineFixIniFileNames = new[]
        {
            "OnlineFix.ini",
            "OnlineFix64.ini",
            "SteamFix.ini",
            "SteamFix64.ini"
        };

        private static readonly HashSet<string> FastOnlineFixMarkerFileNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "OnlineFix.ini",
            "OnlineFix64.ini",
            "OnlineFix.dll",
            "OnlineFix64.dll",
            "OnlineFix.url",
            "SteamFix.ini",
            "SteamFix64.ini",
            "SteamFix.dll",
            "SteamFix64.dll"
        };

        private static readonly string[] KnownOnlineFixFileNames = new[]
        {
            "OnlineFix.ini",
            "OnlineFix64.ini",
            "OnlineFix.dll",
            "OnlineFix64.dll",
            "SteamFix.ini",
            "SteamFix64.ini",
            "SteamFix.dll",
            "SteamFix64.dll",
            "SteamOverlay.dll",
            "SteamOverlay64.dll",
            "OnlineFix.url",
            "steam_interfaces.txt",
            "steam_settings.ini"
        };

        private static readonly HashSet<string> FastBypassMarkerFileNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "voices38.dll",
            "anadius.cfg",
            "anadius64.dll",
            "anadius32.dll",
            "coldclient.ini",
            "ColdClientLoader.exe",
            "steamclient.dll",
            "steamclient64.dll",
            "emp.dll",
            "1911.dll",
            "ALI213.ini",
            "CODEX.ini",
            "RUNE.ini",
            "FLT.ini",
            "SKIDROW.ini",
            "tenoke.ini",
            "SmartSteamEmu.ini",
            "steam_settings.ini",
            "configs.app.ini",
            "configs.user.ini",
            "configs.main.ini",
            "configs.overlay.ini"
        };

        private static readonly string[] OnlineFixEmbeddedMarkers = new[]
        {
            "OnlineFix",
            "online-fix.me",
            "SteamOverlay64"
        };

        private static readonly string[] BypassSteamEmulatorEmbeddedMarkers = new[]
        {
            "gbe_fork",
            "Goldberg",
            "steam_settings",
            "Nemirtingas",
            "coldclient",
            "SmartSteamEmu",
            "voices38"
        };

        private static readonly string[] KnownOnlineFixDirectories = new[]
        {
            "steam_settings"
        };

        /// <summary>
        /// Saves an install record in AppData and in the game target folder as a hidden file.
        /// </summary>
        public static void SaveInstallRecord(int appId, string gameName, string targetFolder, IEnumerable<string> relativePaths, IEnumerable<string>? backedUpRelativePaths = null) =>
            SaveRecordCore(_trackingDir, GameFolderManifestFileName, appId, gameName, targetFolder, relativePaths, "OnlineFix", backedUpRelativePaths);

        public static void SaveBypassRecord(int appId, string gameName, string targetFolder, IEnumerable<string> relativePaths) =>
            SaveRecordCore(_bypassTrackingDir, BypassFolderManifestFileName, appId, gameName, targetFolder, relativePaths, "Bypass");

        private static void SaveRecordCore(string trackingDir, string folderManifestName, int appId, string gameName, string targetFolder, IEnumerable<string> relativePaths, string kind, IEnumerable<string>? backedUpRelativePaths = null)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(targetFolder))
                return;

            try
            {
                var record = new OnlineFixInstallRecord
                {
                    AppId = appId,
                    GameName = gameName ?? string.Empty,
                    TargetFolder = Path.GetFullPath(targetFolder),
                    InstalledRelativePaths = relativePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    BackedUpRelativePaths = backedUpRelativePaths?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>(),
                    InstalledAtUtc = DateTime.UtcNow
                };

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(record, options);

                lock (_fileLock)
                {
                    if (!Directory.Exists(trackingDir))
                        Directory.CreateDirectory(trackingDir);

                    string appDataPath = Path.Combine(trackingDir, $"{appId}.json");
                    File.WriteAllText(appDataPath, json);
                    Logger.Log($"[OnlineFixTrackerService] Saved {kind} manifest to AppData: {appDataPath}");

                    if (Directory.Exists(targetFolder))
                    {
                        string localPath = Path.Combine(targetFolder, folderManifestName);
                        File.WriteAllText(localPath, json);
                        try { File.SetAttributes(localPath, FileAttributes.Hidden); } catch { }
                        Logger.Log($"[OnlineFixTrackerService] Saved {kind} manifest to game folder: {localPath}");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[OnlineFixTrackerService] Error saving {kind} record for AppID {appId}: {ex.Message}");
            }
        }

        /// <summary>
        /// Retrieves the install record for an AppID from AppData or from the game folder.
        /// </summary>
        public static OnlineFixInstallRecord? GetInstallRecord(int appId, string? gameFolder = null) =>
            GetRecordCore(_trackingDir, GameFolderManifestFileName, appId, gameFolder, requireNonEmptyPaths: true, "OnlineFix");

        public static OnlineFixInstallRecord? GetBypassRecord(int appId, string? gameFolder = null) =>
            GetRecordCore(_bypassTrackingDir, BypassFolderManifestFileName, appId, gameFolder, requireNonEmptyPaths: false, "Bypass");

        private static OnlineFixInstallRecord? GetRecordCore(string trackingDir, string folderManifestName, int appId, string? gameFolder, bool requireNonEmptyPaths, string kind)
        {
            if (appId <= 0) return null;

            lock (_fileLock)
            {
                try
                {
                    string appDataPath = Path.Combine(trackingDir, $"{appId}.json");
                    if (File.Exists(appDataPath))
                    {
                        var record = JsonSerializer.Deserialize<OnlineFixInstallRecord>(File.ReadAllText(appDataPath));
                        if (record != null && (!requireNonEmptyPaths || record.InstalledRelativePaths.Count > 0))
                        {
                            Logger.Log($"[OnlineFixTrackerService] Loaded {kind} record from AppData for AppID {appId} ({record.InstalledRelativePaths.Count} files)");
                            return record;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(gameFolder) && Directory.Exists(gameFolder))
                    {
                        string localPath = Path.Combine(gameFolder, folderManifestName);
                        if (File.Exists(localPath))
                        {
                            var record = JsonSerializer.Deserialize<OnlineFixInstallRecord>(File.ReadAllText(localPath));
                            if (record != null)
                            {
                                Logger.Log($"[OnlineFixTrackerService] Loaded {kind} record from game folder for AppID {appId}");
                                return record;
                            }
                        }

                        try
                        {
                            var matchingFiles = Directory.GetFiles(gameFolder, folderManifestName, SearchOption.AllDirectories);
                            if (matchingFiles.Length > 0)
                            {
                                var record = JsonSerializer.Deserialize<OnlineFixInstallRecord>(File.ReadAllText(matchingFiles[0]));
                                if (record != null)
                                {
                                    Logger.Log($"[OnlineFixTrackerService] Loaded {kind} record from subfolder {matchingFiles[0]}");
                                    return record;
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[OnlineFixTrackerService] Error reading {kind} record for AppID {appId}: {ex.Message}");
                }
            }

            return null;
        }

        /// <summary>
        /// Deletes the install records from AppData and any manifest files in the game folder.
        /// </summary>
        public static void DeleteInstallRecord(int appId, string? gameFolder = null, bool deleteBackups = true)
        {
            DeleteRecordCore(_trackingDir, GameFolderManifestFileName, appId, gameFolder, "OnlineFix");
            if (deleteBackups)
                DeleteBackupFiles(appId);
        }

        public static string GetBackupDirectory(int appId) =>
            Path.Combine(_backupsDir, appId.ToString());

        private static string? GetContainedPath(string rootDir, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || string.IsNullOrWhiteSpace(relativePath))
                return null;

            string fullRoot = Path.GetFullPath(rootDir);
            if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
                fullRoot += Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
            return fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ? fullTarget : null;
        }

        public static List<string> GetBackedUpRelativePaths(int appId)
        {
            if (appId <= 0) return new List<string>();
            string backupDir = GetBackupDirectory(appId);
            if (!Directory.Exists(backupDir)) return new List<string>();

            try
            {
                return Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(backupDir, f))
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        /// <summary>
        /// Backs up an original game file before Online-Fix overwrites it.
        /// Keeps any existing backup intact and refuses to back up files that already carry Online-Fix markers.
        /// Returns true when a valid backup exists for the relative path.
        /// </summary>
        public static bool TryBackupOriginalFile(int appId, string targetFolder, string relativePath)
        {
            if (appId <= 0 || string.IsNullOrWhiteSpace(targetFolder) || string.IsNullOrWhiteSpace(relativePath))
                return false;

            try
            {
                string? sourcePath = GetContainedPath(targetFolder, relativePath);
                string backupDir = GetBackupDirectory(appId);
                string? backupPath = GetContainedPath(backupDir, relativePath);
                if (sourcePath == null || backupPath == null)
                    return false;

                if (File.Exists(backupPath))
                    return true;

                if (!File.Exists(sourcePath))
                    return false;

                // Never overwrite/seed backup with an already-applied Online-Fix file
                if (DoesFileContainOnlineFixMarkers(sourcePath))
                {
                    Logger.Log($"[OnlineFixTrackerService] Skipped backing up suspected Online-Fix file: {relativePath}");
                    return false;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                File.Copy(sourcePath, backupPath, overwrite: false);
                Logger.Log($"[OnlineFixTrackerService] Backed up original file for AppID {appId}: {relativePath}");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"[OnlineFixTrackerService] Failed to back up '{relativePath}' for AppID {appId}: {ex.Message}");
                return false;
            }
        }

        public static (int RestoredCount, int FailedCount, HashSet<string> RestoredFullPaths) RestoreOriginalBackups(int appId, string targetFolder)
        {
            int restored = 0;
            int failed = 0;
            var restoredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (appId <= 0 || string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
                return (restored, failed, restoredPaths);

            string backupDir = GetBackupDirectory(appId);
            if (!Directory.Exists(backupDir))
                return (restored, failed, restoredPaths);

            lock (_fileLock)
            {
                string[] backupFiles;
                try
                {
                    backupFiles = Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories);
                }
                catch (Exception ex)
                {
                    Logger.Log($"[OnlineFixTrackerService] Failed to enumerate backups for AppID {appId}: {ex.Message}");
                    return (0, 1, restoredPaths);
                }

                foreach (string backupFile in backupFiles)
                {
                    try
                    {
                        string relPath = Path.GetRelativePath(backupDir, backupFile);
                        string? destPath = GetContainedPath(targetFolder, relPath);
                        if (destPath == null)
                        {
                            failed++;
                            continue;
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        if (File.Exists(destPath))
                        {
                            var attr = File.GetAttributes(destPath);
                            if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                                File.SetAttributes(destPath, attr & ~FileAttributes.ReadOnly);
                        }

                        File.Copy(backupFile, destPath, overwrite: true);
                        restoredPaths.Add(destPath);
                        restored++;
                        Logger.Log($"[OnlineFixTrackerService] Restored original backup for AppID {appId}: {relPath}");
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        Logger.Log($"[OnlineFixTrackerService] Failed to restore backup '{backupFile}' for AppID {appId}: {ex.Message}");
                    }
                }
            }

            return (restored, failed, restoredPaths);
        }

        public static void DeleteBackupFiles(int appId)
        {
            if (appId <= 0) return;

            lock (_fileLock)
            {
                try
                {
                    string backupDir = GetBackupDirectory(appId);
                    if (Directory.Exists(backupDir))
                    {
                        Directory.Delete(backupDir, recursive: true);
                        Logger.Log($"[OnlineFixTrackerService] Deleted original backups for AppID {appId}: {backupDir}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[OnlineFixTrackerService] Error deleting backups for AppID {appId}: {ex.Message}");
                }
            }
        }

        public static void DeleteBypassRecord(int appId, string? gameFolder = null) =>
            DeleteRecordCore(_bypassTrackingDir, BypassFolderManifestFileName, appId, gameFolder, "Bypass");

        private static void DeleteRecordCore(string trackingDir, string folderManifestName, int appId, string? gameFolder, string kind)
        {
            lock (_fileLock)
            {
                try
                {
                    string appDataPath = Path.Combine(trackingDir, $"{appId}.json");
                    if (File.Exists(appDataPath))
                    {
                        File.Delete(appDataPath);
                        Logger.Log($"[OnlineFixTrackerService] Deleted AppData {kind} manifest: {appDataPath}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[OnlineFixTrackerService] Error deleting AppData {kind} manifest for {appId}: {ex.Message}");
                }

                if (!string.IsNullOrWhiteSpace(gameFolder) && Directory.Exists(gameFolder))
                {
                    try
                    {
                        foreach (var f in Directory.GetFiles(gameFolder, folderManifestName, SearchOption.AllDirectories))
                        {
                            try
                            {
                                File.Delete(f);
                                Logger.Log($"[OnlineFixTrackerService] Deleted game folder {kind} manifest: {f}");
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Checks whether an install record exists for this AppID.
        /// </summary>
        public static bool HasInstallRecord(int appId, string? gameFolder = null)
        {
            return GetInstallRecord(appId, gameFolder) != null;
        }

        public static bool HasOnlineFixInstalled(int appId, string? gameFolder = null, Action<string>? onStatus = null)
        {
            if (HasInstallRecord(appId, gameFolder))
                return true;

            if (string.IsNullOrWhiteSpace(gameFolder) || !Directory.Exists(gameFolder))
                return false;

            try
            {
                onStatus?.Invoke("Checking Online Fix signatures...");
                var steamApiCandidates = new List<string>();
                int scanned = 0;
                long lastReportTick = Environment.TickCount64;
                foreach (string file in Directory.EnumerateFiles(gameFolder, "*", SearchOption.AllDirectories))
                {
                    scanned++;
                    if ((scanned & 0xFF) == 0)
                    {
                        long now = Environment.TickCount64;
                        if (now - lastReportTick >= 150)
                        {
                            lastReportTick = now;
                            onStatus?.Invoke($"Checking Online Fix files ({scanned:N0} scanned)...");
                        }
                    }

                    string fileName = Path.GetFileName(file);
                    if (FastOnlineFixMarkerFileNames.Contains(fileName))
                        return true;

                    if (fileName.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase) &&
                        fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        steamApiCandidates.Add(file);
                    }
                }

                foreach (string dllPath in steamApiCandidates)
                {
                    onStatus?.Invoke($"Checking {Path.GetFileName(dllPath)}...");
                    if (DoesFileContainOnlineFixMarkers(dllPath))
                        return true;
                }
            }
            catch { }

            return false;
        }

        public static bool HasBypassInstalled(int appId, string? gameFolder = null, Action<string>? onStatus = null)
        {
            if (GetBypassRecord(appId, gameFolder) != null)
                return true;

            if (string.IsNullOrWhiteSpace(gameFolder) || !Directory.Exists(gameFolder))
                return false;

            try
            {
                onStatus?.Invoke("Tracking Bypass files in folder...");
                var steamApiCandidates = new List<string>();
                int scanned = 0;
                long lastReportTick = Environment.TickCount64;
                foreach (string entry in Directory.EnumerateFileSystemEntries(gameFolder, "*", SearchOption.AllDirectories))
                {
                    scanned++;
                    if ((scanned & 0xFF) == 0)
                    {
                        long now = Environment.TickCount64;
                        if (now - lastReportTick >= 150)
                        {
                            lastReportTick = now;
                            onStatus?.Invoke($"Tracking Bypass files ({scanned:N0} scanned)...");
                        }
                    }

                    string name = Path.GetFileName(entry);
                    if (name.Equals("steam_settings", StringComparison.OrdinalIgnoreCase) && Directory.Exists(entry))
                        return true;

                    if (FastBypassMarkerFileNames.Contains(name))
                        return true;

                    if (name.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        steamApiCandidates.Add(entry);
                    }
                }

                foreach (string dllPath in steamApiCandidates)
                {
                    onStatus?.Invoke($"Inspecting {Path.GetFileName(dllPath)}...");
                    if (IsBypassSteamEmulatorDll(dllPath))
                        return true;
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Heuristically finds known Online-Fix files and folders in the game installation directory.
        /// Returns a list of absolute file paths and directory paths that match known Online-Fix signatures.
        /// </summary>
        public static (List<string> Files, List<string> Directories) ScanKnownOnlineFixSignatures(string gameFolder)
        {
            var foundFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var foundDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(gameFolder) || !Directory.Exists(gameFolder))
                return (foundFiles.ToList(), foundDirs.ToList());

            try
            {
                // 1. Search for specific known Online-Fix file names
                foreach (var fileName in KnownOnlineFixFileNames)
                {
                    try
                    {
                        var matches = Directory.GetFiles(gameFolder, fileName, SearchOption.AllDirectories);
                        foreach (var m in matches)
                        {
                            foundFiles.Add(m);
                            Logger.Log($"[OnlineFixTrackerService] Identified known Online-Fix file: {m}");
                        }
                    }
                    catch { }
                }

                // 2. Search for known directories (e.g. steam_settings)
                foreach (var dirName in KnownOnlineFixDirectories)
                {
                    try
                    {
                        var matches = Directory.GetDirectories(gameFolder, dirName, SearchOption.AllDirectories);
                        foreach (var m in matches)
                        {
                            foundDirs.Add(m);
                            Logger.Log($"[OnlineFixTrackerService] Identified known Online-Fix directory: {m}");
                        }
                    }
                    catch { }
                }

                // 3. Inspect steam_api.dll / steam_api64.dll to verify if they are Online-Fix crack wrappers
                try
                {
                    var steamApiFiles = Directory.GetFiles(gameFolder, "steam_api*.dll", SearchOption.AllDirectories);
                    foreach (var dllPath in steamApiFiles)
                    {
                        if (DoesFileContainOnlineFixMarkers(dllPath))
                        {
                            foundFiles.Add(dllPath);
                            Logger.Log($"[OnlineFixTrackerService] steam_api DLL contains Online-Fix marker: {dllPath}");
                        }
                    }
                }
                catch { }

                // 4. Inspect proxy DLLs (winmm.dll, version.dll) if OnlineFix.ini is adjacent
                try
                {
                    var proxyCandidates = new[] { "winmm.dll", "version.dll", "d3d11.dll", "dxgi.dll" };
                    foreach (var proxy in proxyCandidates)
                    {
                        var matches = Directory.GetFiles(gameFolder, proxy, SearchOption.AllDirectories);
                        foreach (var m in matches)
                        {
                            string? dir = Path.GetDirectoryName(m);
                            if (dir != null && KnownOnlineFixIniFileNames.Any(ini => File.Exists(Path.Combine(dir, ini))))
                            {
                                foundFiles.Add(m);
                                Logger.Log($"[OnlineFixTrackerService] Proxy DLL next to OnlineFix/SteamFix ini identified: {m}");
                            }
                        }
                    }
                }
                catch { }
            }
            catch (Exception ex)
            {
                Logger.Log($"[OnlineFixTrackerService] Error scanning signatures: {ex.Message}");
            }

            return (foundFiles.ToList(), foundDirs.ToList());
        }

        /// <summary>
        /// Checks whether a DLL is an Online-Fix wrapper using embedded ASCII strings.
        /// </summary>
        public static bool DoesFileContainOnlineFixMarkers(string filePath) =>
            DoesFileContainAnyAsciiMarker(filePath, OnlineFixEmbeddedMarkers, maxReadBytes: 4 * 1024 * 1024);

        /// <summary>
        /// Checks whether a steam_api DLL is a Steam emulator/bypass wrapper (e.g., Goldberg / gbe_fork / ColdClient)
        /// rather than an official Valve binary or Online-Fix wrapper.
        /// </summary>
        public static bool IsBypassSteamEmulatorDll(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return false;

                if (DoesFileContainOnlineFixMarkers(filePath))
                    return false;

                var info = FileVersionInfo.GetVersionInfo(filePath);
                string company = info.CompanyName ?? string.Empty;
                string desc = info.FileDescription ?? string.Empty;
                string product = info.ProductName ?? string.Empty;

                if (!company.Contains("Valve", StringComparison.OrdinalIgnoreCase))
                {
                    if (company.Equals("GSE", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("GSE Client API", StringComparison.OrdinalIgnoreCase) ||
                        product.Contains("GSE Client API", StringComparison.OrdinalIgnoreCase) ||
                        HasBypassVersionTag(company) ||
                        HasBypassVersionTag(desc) ||
                        HasBypassVersionTag(product))
                    {
                        return true;
                    }
                }

                return DoesFileContainAnyAsciiMarker(filePath, BypassSteamEmulatorEmbeddedMarkers);
            }
            catch
            {
                return false;
            }
        }

        private static bool HasBypassVersionTag(string value) =>
            !string.IsNullOrEmpty(value) &&
            (value.Contains("Goldberg", StringComparison.OrdinalIgnoreCase) ||
             value.Contains("Nemirtingas", StringComparison.OrdinalIgnoreCase) ||
             value.Contains("SmartSteamEmu", StringComparison.OrdinalIgnoreCase) ||
             value.Contains("ColdClient", StringComparison.OrdinalIgnoreCase));

        private static bool DoesFileContainAnyAsciiMarker(string filePath, string[] markers, int maxReadBytes = 20 * 1024 * 1024)
        {
            try
            {
                if (!File.Exists(filePath)) return false;
                var fi = new FileInfo(filePath);
                if (fi.Length > 20 * 1024 * 1024) // Skip unusually huge files
                    return false;

                using var fs = File.OpenRead(filePath);
                int bufferSize = (int)Math.Min(fi.Length, maxReadBytes);
                byte[] buffer = new byte[bufferSize];
                int totalRead = 0;
                while (totalRead < bufferSize)
                {
                    int read = fs.Read(buffer, totalRead, bufferSize - totalRead);
                    if (read <= 0) break;
                    totalRead += read;
                }
                if (totalRead <= 0) return false;

                string asciiContent = Encoding.ASCII.GetString(buffer, 0, totalRead);
                foreach (string marker in markers)
                {
                    if (asciiContent.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Cleans empty directories inside rootFolder recursively, but never deletes rootFolder itself.
        /// </summary>
        public static void CleanEmptySubdirectories(string rootFolder)
        {
            if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
                return;

            try
            {
                foreach (var directory in Directory.GetDirectories(rootFolder))
                {
                    CleanEmptySubdirectories(directory);
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        try
                        {
                            Directory.Delete(directory, false);
                            Logger.Log($"[OnlineFixTrackerService] Deleted empty directory: {directory}");
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }
}
