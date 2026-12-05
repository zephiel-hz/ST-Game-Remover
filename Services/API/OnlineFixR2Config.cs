using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager
{
    public static class OnlineFixR2Config
    {
        private const string BucketType = "onlinefix";

        private sealed class SignedUploadResponse
        {
            [JsonPropertyName("uploadUrl")]
            public string UploadUrl { get; set; } = string.Empty;
        }

        public static string Endpoint => ServiceConfiguration.Current.OnlineFixCloudflareR2.Endpoint;
        public static string Bucket => ServiceConfiguration.Current.OnlineFixCloudflareR2.Bucket;

        public static void InvalidateListCache() => R2Config.InvalidateListCache(BucketType);

        public static Task<List<R2Config.R2FileInfo>> ListFilesAsync(string folderPrefix = "onlinefix/", bool forceRefresh = false) =>
            R2Config.ListFilesForBucketAsync(BucketType, folderPrefix, forceRefresh);

        public static Task<string> UploadFileAsync(
            string localFilePath,
            string remoteKey,
            string contentType = "application/zip",
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            R2Config.UploadFileForBucketAsync(BucketType, localFilePath, remoteKey, contentType, progress, cancellationToken);

        public static async Task<string> UploadRequestedArchiveAsync(
            int appId,
            string localFilePath,
            string remoteKey,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var signed = await EdgeFunctionClient.PostJsonAsync<SignedUploadResponse>(
                "r2-storage",
                new
                {
                    action = "sign-onlinefix-request-upload",
                    bucketType = BucketType,
                    appId,
                    deviceId = DeviceIdentifier.GetDeviceId()
                },
                requireAdminSecret: false,
                cancellationToken: cancellationToken);

            await R2Config.UploadFileToPresignedUrlAsync(
                signed.UploadUrl,
                localFilePath,
                "application/zip",
                progress,
                cancellationToken);

            InvalidateListCache();
            return remoteKey;
        }

        public static Task<string> UploadBytesAsync(
            string key,
            byte[] data,
            string contentType = "application/octet-stream",
            CancellationToken cancellationToken = default) =>
            R2Config.UploadBytesForBucketAsync(BucketType, key, data, contentType, cancellationToken);

        public static Task<byte[]> DownloadFileAsync(
            string key,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            Func<Task>? pauseCheck = null) =>
            R2Config.DownloadFileForBucketAsync(BucketType, key, progress, cancellationToken, pauseCheck);

        public static Task DownloadFileToPathAsync(
            string key,
            string destinationFilePath,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default,
            Func<Task>? pauseCheck = null) =>
            R2Config.DownloadFileToPathForBucketAsync(BucketType, key, destinationFilePath, progress, cancellationToken, pauseCheck);

        public static Task<bool> DeleteFileAsync(string key, CancellationToken cancellationToken = default) =>
            R2Config.DeleteFileForBucketAsync(BucketType, key, cancellationToken);
    }
}
