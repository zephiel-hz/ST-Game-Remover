using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.ResourcePipeline
{
    public class CloudflareR2StorageService : IStorageService
    {
        public string ProviderName => "Cloudflare R2";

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
                    new ResourceWorkflowProgress(WorkflowStage.Uploading, pct, $"Uploading to R2 ({pct}%)...")));

            return R2Config.UploadFileAsync(localFilePath, remoteKey, contentType, pctProgress, cancellationToken);
        }

        public async Task<bool> FileExistsAsync(string remoteKey, CancellationToken cancellationToken = default)
        {
            try
            {
                var dir = Path.GetDirectoryName(remoteKey)?.Replace('\\', '/') ?? "gamebypass";
                var prefix = string.IsNullOrWhiteSpace(dir) ? "gamebypass/" : dir.TrimEnd('/') + "/";
                var files = await R2Config.ListFilesAsync(prefix);
                return files.Any(f => string.Equals(f.Key, remoteKey, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }
    }
}
