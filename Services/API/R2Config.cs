using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager
{
    public static class R2Config
    {
        public static string R2Endpoint => ServiceConfiguration.Current.CloudflareR2.Endpoint;
        public static string R2Bucket => ServiceConfiguration.Current.CloudflareR2.Bucket;

        private static readonly ConcurrentDictionary<string, (List<R2FileInfo> Files, DateTime Timestamp)> _listCache =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan ListCacheDuration = TimeSpan.FromMinutes(5);

        private sealed class R2ListResponse
        {
            [JsonPropertyName("files")]
            public List<R2ListItem> Files { get; set; } = new();
        }

        private sealed class R2ListItem
        {
            [JsonPropertyName("key")]
            public string Key { get; set; } = string.Empty;

            [JsonPropertyName("size")]
            public long Size { get; set; }

            [JsonPropertyName("lastModified")]
            public string? LastModified { get; set; }
        }

        private sealed class SignedUrlResponse
        {
            [JsonPropertyName("url")]
            public string Url { get; set; } = string.Empty;

            [JsonPropertyName("uploadUrl")]
            public string UploadUrl { get; set; } = string.Empty;
        }

        public static void InvalidateListCache(CloudflareR2Settings? settings = null)
        {
            if (settings == null)
            {
                _listCache.Clear();
                return;
            }

            InvalidateListCache(ResolveBucketType(settings));
        }

        public static void InvalidateListCache(string bucketType)
        {
            var prefix = $"{bucketType}|";
            foreach (var key in _listCache.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    _listCache.TryRemove(key, out _);
            }
        }

        private static string ResolveBucketType(CloudflareR2Settings? settings)
        {
            if (settings != null && ReferenceEquals(settings, ServiceConfiguration.Current.OnlineFixCloudflareR2))
                return "onlinefix";
            return "bypass";
        }

        public static Task<List<R2FileInfo>> ListFilesAsync(
            string folderPrefix = "gamebypass/",
            bool forceRefresh = false,
            CloudflareR2Settings? settings = null) =>
            ListFilesForBucketAsync(ResolveBucketType(settings), folderPrefix, forceRefresh);

        internal static async Task<List<R2FileInfo>> ListFilesForBucketAsync(
            string bucketType,
            string folderPrefix = "gamebypass/",
            bool forceRefresh = false)
        {
            var normalizedPrefix = folderPrefix ?? string.Empty;
            var cacheKey = $"{bucketType}|{normalizedPrefix}";
            if (!forceRefresh && _listCache.TryGetValue(cacheKey, out var cached) && (DateTime.UtcNow - cached.Timestamp) < ListCacheDuration)
            {
                return new List<R2FileInfo>(cached.Files);
            }

            bool isPing = normalizedPrefix.StartsWith("test_ping/", StringComparison.OrdinalIgnoreCase);
            var response = await EdgeFunctionClient.PostJsonAsync<R2ListResponse>(
                "r2-storage",
                new
                {
                    action = "list",
                    bucketType,
                    folderPrefix = normalizedPrefix,
                    deviceId = DeviceIdentifier.GetDeviceId()
                },
                requireAdminSecret: isPing);

            var files = response.Files.Select(item => new R2FileInfo
            {
                Key = item.Key,
                Url = item.Key,
                Size = item.Size,
                LastModified = DateTime.TryParse(item.LastModified, out var dt) ? dt : null
            }).ToList();

            _listCache[cacheKey] = (new List<R2FileInfo>(files), DateTime.UtcNow);
            return files;
        }

        public static async Task<string> GetPresignedDownloadUrlAsync(
            string key,
            string bucketType = "bypass",
            CancellationToken cancellationToken = default)
        {
            var response = await EdgeFunctionClient.PostJsonAsync<SignedUrlResponse>(
                "r2-storage",
                new
                {
                    action = "sign-download",
                    bucketType,
                    key,
                    deviceId = DeviceIdentifier.GetDeviceId()
                },
                requireAdminSecret: false,
                cancellationToken: cancellationToken);

            if (string.IsNullOrWhiteSpace(response.Url))
                throw new InvalidOperationException("Storage service returned an empty download URL.");

            return response.Url;
        }

        public static Task<string> UploadFileAsync(
            string localFilePath,
            string remoteKey,
            string contentType = "application/zip",
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            CloudflareR2Settings? settings = null) =>
            UploadFileForBucketAsync(ResolveBucketType(settings), localFilePath, remoteKey, contentType, progress, cancellationToken);

        internal static async Task<string> UploadFileForBucketAsync(
            string bucketType,
            string localFilePath,
            string remoteKey,
            string contentType = "application/zip",
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var signed = await EdgeFunctionClient.PostJsonAsync<SignedUrlResponse>(
                "r2-storage",
                new
                {
                    action = "sign-upload",
                    bucketType,
                    key = remoteKey,
                    deviceId = DeviceIdentifier.GetDeviceId()
                },
                requireAdminSecret: true,
                cancellationToken: cancellationToken);

            await UploadFileToPresignedUrlAsync(signed.UploadUrl, localFilePath, contentType, progress, cancellationToken);
            InvalidateListCache(bucketType);
            return remoteKey;
        }

        internal static async Task UploadFileToPresignedUrlAsync(
            string uploadUrl,
            string localFilePath,
            string contentType,
            IProgress<int>? progress,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(uploadUrl))
                throw new InvalidOperationException("Storage service returned an empty upload URL.");

            var fileInfo = new FileInfo(localFilePath);
            if (!fileInfo.Exists)
                throw new FileNotFoundException($"File to upload was not found: {localFilePath}");

            using var fileStream = File.OpenRead(localFilePath);
            var totalBytes = fileStream.Length;

            using var progressStream = new StorageProgressStream(fileStream, totalBytes, sentBytes =>
            {
                if (progress != null && totalBytes > 0)
                {
                    int pct = (int)((sentBytes * 100L) / totalBytes);
                    progress.Report(pct);
                }
            });

            using var content = new StreamContent(progressStream, 81920);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

            using var req = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = content };
            using var response = await SharedHttpClient.StorageInstance.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException($"R2 Upload failed with status {response.StatusCode}: {errorBody}");
            }
        }

        public static Task<string> UploadBytesAsync(
            string key,
            byte[] data,
            string contentType = "application/octet-stream",
            CancellationToken cancellationToken = default,
            CloudflareR2Settings? settings = null) =>
            UploadBytesForBucketAsync(ResolveBucketType(settings), key, data, contentType, cancellationToken);

        internal static async Task<string> UploadBytesForBucketAsync(
            string bucketType,
            string key,
            byte[] data,
            string contentType = "application/octet-stream",
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(data);

            var signed = await EdgeFunctionClient.PostJsonAsync<SignedUrlResponse>(
                "r2-storage",
                new
                {
                    action = "sign-upload",
                    bucketType,
                    key,
                    deviceId = DeviceIdentifier.GetDeviceId()
                },
                requireAdminSecret: true,
                cancellationToken: cancellationToken);

            using var content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

            using var req = new HttpRequestMessage(HttpMethod.Put, signed.UploadUrl) { Content = content };
            using var response = await SharedHttpClient.StorageInstance.SendAsync(req, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException($"R2 UploadBytesAsync failed with status {response.StatusCode}: {errorBody}");
            }

            InvalidateListCache(bucketType);
            return key;
        }

        public static Task DownloadFileToPathAsync(
            string key,
            string destinationFilePath,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            Func<Task>? pauseCheck = null,
            CloudflareR2Settings? settings = null) =>
            DownloadFileToPathForBucketAsync(ResolveBucketType(settings), key, destinationFilePath, progress, cancellationToken, pauseCheck);

        internal static async Task DownloadFileToPathForBucketAsync(
            string bucketType,
            string key,
            string destinationFilePath,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            Func<Task>? pauseCheck = null)
        {
            var downloadUrl = await GetPresignedDownloadUrlAsync(key, bucketType, cancellationToken);
            using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            using var response = await SharedHttpClient.StorageInstance.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new Exception($"R2 Download error: {response.StatusCode} {err}");
            }

            var contentLength = response.Content.Headers.ContentLength ?? -1L;
            var tempPath = $"{destinationFilePath}.{Guid.NewGuid():N}.tmp";
            string? dir = Path.GetDirectoryName(destinationFilePath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            try
            {
                using (var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken))
                using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    long totalRead = 0;
                    int read;
                    while ((read = await responseStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                    {
                        if (pauseCheck != null)
                        {
                            await pauseCheck();
                        }

                        await fileStream.WriteAsync(buffer, 0, read, cancellationToken);
                        totalRead += read;
                        if (contentLength > 0 && progress != null)
                        {
                            int percent = (int)((totalRead * 100L) / contentLength);
                            if (percent < 100)
                            {
                                progress.Report(percent);
                            }
                        }
                    }

                    if (contentLength > 0 && totalRead != contentLength)
                    {
                        throw new IOException($"Download incomplete: received {totalRead} of {contentLength} bytes.");
                    }
                }

                File.Move(tempPath, destinationFilePath, overwrite: true);
                progress?.Report(100);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore cleanup failure of temporary file
                }
                throw;
            }
        }

        public static Task<byte[]> DownloadFileAsync(
            string key,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            Func<Task>? pauseCheck = null,
            CloudflareR2Settings? settings = null) =>
            DownloadFileForBucketAsync(ResolveBucketType(settings), key, progress, cancellationToken, pauseCheck);

        internal static async Task<byte[]> DownloadFileForBucketAsync(
            string bucketType,
            string key,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            Func<Task>? pauseCheck = null)
        {
            var downloadUrl = await GetPresignedDownloadUrlAsync(key, bucketType, cancellationToken);
            using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            using var response = await SharedHttpClient.Instance.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new Exception($"R2 DownloadFileAsync error: {response.StatusCode} {err}");
            }

            var contentLength = response.Content.Headers.ContentLength ?? -1L;
            using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            long totalRead = 0;
            int read;
            while ((read = await responseStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
            {
                if (pauseCheck != null)
                {
                    await pauseCheck();
                }

                ms.Write(buffer, 0, read);
                totalRead += read;
                if (contentLength > 0 && progress != null)
                {
                    int percent = (int)((totalRead * 100L) / contentLength);
                    progress.Report(percent);
                }
            }
            progress?.Report(100);
            return ms.ToArray();
        }

        public static Task<bool> DeleteFileAsync(
            string key,
            CancellationToken cancellationToken = default,
            CloudflareR2Settings? settings = null) =>
            DeleteFileForBucketAsync(ResolveBucketType(settings), key, cancellationToken);

        internal static async Task<bool> DeleteFileForBucketAsync(
            string bucketType,
            string key,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await EdgeFunctionClient.PostJsonAsync(
                    "r2-storage",
                    new
                    {
                        action = "delete",
                        bucketType,
                        key,
                        deviceId = DeviceIdentifier.GetDeviceId()
                    },
                    requireAdminSecret: true,
                    cancellationToken: cancellationToken);

                InvalidateListCache(bucketType);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"R2 DeleteFileAsync error: {ex.Message}");
                return false;
            }
        }

        public class R2FileInfo
        {
            public string Key { get; set; } = string.Empty;
            public string Url { get; set; } = string.Empty;
            public long Size { get; set; } = -1;
            public DateTime? LastModified { get; set; }
        }
    }
}
