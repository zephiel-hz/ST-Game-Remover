using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Services.API
{
    public class ReplacementFileInfo
    {
        public string LocalFilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public string FormattedSize => FormatSize(FileSizeBytes);

        public string FileType => FileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
            ? "Lua Script"
            : (FileName.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase) ? "Depot Manifest" : "Data File");

        public string Icon => FileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
            ? "📜"
            : (FileName.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase) ? "⚙️" : "📄");

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{(bytes / 1024.0):F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{(bytes / (1024.0 * 1024)):F2} MB";
            return $"{(bytes / (1024.0 * 1024 * 1024)):F2} GB";
        }
    }

    public static class SupabaseStorageService
    {
        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{(bytes / 1024.0):F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{(bytes / (1024.0 * 1024)):F2} MB";
            return $"{(bytes / (1024.0 * 1024 * 1024)):F2} GB";
        }

        public static async Task<List<string>> ListAppIdFilesAsync(int appId)
        {
            if (appId <= 0) return new List<string>();
            return await SupabaseConfig.ListBucketFilesAsync($"{appId}/");
        }

        public static async Task<(bool success, int deletedCount, string message)> DeleteAppIdFolderFilesAsync(int appId)
        {
            if (appId <= 0) return (false, 0, "Invalid AppID.");

            try
            {
                using var doc = JsonDocument.Parse(
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "delete-storage-folder",
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            appId,
                            bucketName = SupabaseConfig.StorageBucketName
                        },
                        requireAdminSecret: true));

                int totalDeleted = doc.RootElement.TryGetProperty("deletedCount", out var countEl) && countEl.TryGetInt32(out int parsed)
                    ? parsed
                    : 0;

                Logger.Log($"[SupabaseStorageService] Successfully deleted {totalDeleted} old files for AppID {appId}.");
                return (true, totalDeleted, totalDeleted == 0 ? "Folder is already empty." : $"Successfully deleted {totalDeleted} old files.");
            }
            catch (Exception ex)
            {
                Logger.Log($"[SupabaseStorageService] Failed to delete folder for AppID {appId}: {ex.Message}");
                return (false, 0, ex.Message);
            }
        }

        public static async Task<(bool success, int uploadedCount, long totalBytes, string message)> UploadReplacementFilesAsync(
            int appId,
            List<ReplacementFileInfo> files,
            IProgress<(int current, int total, string fileName)>? progress = null)
        {
            if (appId <= 0) return (false, 0, 0, "Invalid AppID.");
            if (files == null || files.Count == 0) return (false, 0, 0, "No files to upload.");

            long totalBytes = 0;
            int uploadedCount = 0;
            string? bestLuaContent = null;
            bool hasExactAppIdLua = false;

            for (int i = 0; i < files.Count; i++)
            {
                var file = files[i];
                progress?.Report((i + 1, files.Count, file.FileName));

                if (!File.Exists(file.LocalFilePath))
                {
                    return (false, uploadedCount, totalBytes, $"Local file not found: {file.LocalFilePath}");
                }

                byte[] fileBytes = await File.ReadAllBytesAsync(file.LocalFilePath);
                totalBytes += fileBytes.Length;

                try
                {
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "upload-storage-file",
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            appId,
                            bucketName = SupabaseConfig.StorageBucketName,
                            fileName = file.FileName,
                            contentBase64 = Convert.ToBase64String(fileBytes)
                        },
                        requireAdminSecret: true,
                        client: SharedHttpClient.StorageInstance);

                    uploadedCount++;
                    if (file.FileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                    {
                        bool isExact = string.Equals(Path.GetFileName(file.FileName), $"{appId}.lua", StringComparison.OrdinalIgnoreCase);
                        if (isExact || !hasExactAppIdLua && bestLuaContent == null)
                        {
                            bestLuaContent = System.Text.Encoding.UTF8.GetString(fileBytes);
                            hasExactAppIdLua |= isExact;
                        }
                    }
                    Logger.Log($"[SupabaseStorageService] ✓ Uploaded {appId}/{file.FileName} ({fileBytes.Length} bytes)");
                }
                catch (Exception ex)
                {
                    Logger.Log($"[SupabaseStorageService] Failed to upload {file.FileName}: {ex.Message}");
                    return (false, uploadedCount, totalBytes, $"Failed to upload '{file.FileName}': {ex.Message}");
                }
            }

            if (!string.IsNullOrWhiteSpace(bestLuaContent))
            {
                try
                {
                    await SupabaseDlcService.SyncDlcItemsFromLuaContentAsync(appId, bestLuaContent);
                }
                catch (Exception dlcEx)
                {
                    Logger.Log($"[SupabaseStorageService] Non-fatal DLC sync error on replace for {appId}: {dlcEx.Message}");
                }
            }

            return (true, uploadedCount, totalBytes, $"Successfully uploaded {uploadedCount} files.");
        }

        public static async Task<bool> UpdateCatalogMetadataAsync(int appId, long totalBytes)
        {
            try
            {
                await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "update-catalog-metadata",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        appId,
                        bucketName = SupabaseConfig.StorageBucketName,
                        totalBytes
                    },
                    requireAdminSecret: true);

                Logger.Log($"[SupabaseStorageService] Updated catalog metadata for AppID {appId}: size={FormatSize(totalBytes)}");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"[SupabaseStorageService] Error updating catalog metadata: {ex.Message}");
                return false;
            }
        }

        public static (string tempDir, List<ReplacementFileInfo> files) ExtractAndScanZip(string zipFilePath)
        {
            var list = new List<ReplacementFileInfo>();
            if (!File.Exists(zipFilePath)) return (string.Empty, list);

            string tempDir = Path.Combine(Path.GetTempPath(), "HZ_Replace_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            ZipFile.ExtractToDirectory(zipFilePath, tempDir, true);

            var di = new DirectoryInfo(tempDir);
            var allFiles = di.GetFiles("*.*", SearchOption.AllDirectories);

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fi in allFiles)
            {
                string ext = fi.Extension.ToLowerInvariant();
                if (ext is ".lua" or ".manifest")
                {
                    if (!seenNames.Contains(fi.Name))
                    {
                        seenNames.Add(fi.Name);
                        list.Add(new ReplacementFileInfo
                        {
                            LocalFilePath = fi.FullName,
                            FileName = fi.Name,
                            FileSizeBytes = fi.Length
                        });
                    }
                }
            }

            return (tempDir, list);
        }

        public static List<ReplacementFileInfo> ScanDirectFiles(IEnumerable<string> filePaths)
        {
            var list = new List<ReplacementFileInfo>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var path in filePaths)
            {
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    if (!seenNames.Contains(fi.Name))
                    {
                        seenNames.Add(fi.Name);
                        list.Add(new ReplacementFileInfo
                        {
                            LocalFilePath = fi.FullName,
                            FileName = fi.Name,
                            FileSizeBytes = fi.Length
                        });
                    }
                }
            }
            return list;
        }

        public static List<ReplacementFileInfo> ScanFolderFiles(string folderPath)
        {
            var list = new List<ReplacementFileInfo>();
            if (!Directory.Exists(folderPath)) return list;

            var di = new DirectoryInfo(folderPath);
            var allFiles = di.GetFiles("*.*", SearchOption.AllDirectories);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var fi in allFiles)
            {
                string ext = fi.Extension.ToLowerInvariant();
                if (ext is ".lua" or ".manifest")
                {
                    if (!seenNames.Contains(fi.Name))
                    {
                        seenNames.Add(fi.Name);
                        list.Add(new ReplacementFileInfo
                        {
                            LocalFilePath = fi.FullName,
                            FileName = fi.Name,
                            FileSizeBytes = fi.Length
                        });
                    }
                }
            }
            return list;
        }

        public static void CleanupTempDir(string tempDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
            catch { }
        }
    }
}
