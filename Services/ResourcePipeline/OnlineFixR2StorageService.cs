using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Services.ResourcePipeline
{
    public class OnlineFixR2StorageService : IStorageService
    {
        public string ProviderName => "Cloudflare R2 (OnlineFix)";

        public Task<string> UploadFileAsync(
            string localFilePath,
            string remoteKey,
            string contentType = "application/zip",
            IProgress<ResourceWorkflowProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var pctProgress = progress == null
                ? null
                : new Progress<int>(pct => progress.Report(
                    new ResourceWorkflowProgress(WorkflowStage.Uploading, pct, $"Uploading to Cloudflare R2 (OnlineFix) ({pct}%)...")));

            if (!AdminSessionService.HasAdminSecret &&
                TryParseOnlineFixAppId(remoteKey, out int appId))
            {
                return OnlineFixR2Config.UploadRequestedArchiveAsync(
                    appId,
                    localFilePath,
                    remoteKey,
                    pctProgress,
                    cancellationToken);
            }

            return OnlineFixR2Config.UploadFileAsync(
                localFilePath,
                remoteKey,
                contentType,
                pctProgress,
                cancellationToken);
        }

        public async Task<bool> FileExistsAsync(string remoteKey, CancellationToken cancellationToken = default)
        {
            try
            {
                var files = await OnlineFixR2Config.ListFilesAsync("onlinefix/");
                return files.Any(f => string.Equals(f.Key, remoteKey, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        private static bool TryParseOnlineFixAppId(string remoteKey, out int appId)
        {
            appId = 0;
            if (string.IsNullOrWhiteSpace(remoteKey) ||
                !remoteKey.StartsWith("onlinefix/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string stem = Path.GetFileNameWithoutExtension(remoteKey);
            return int.TryParse(stem, out appId) && appId > 0;
        }
    }
}
