using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using SteamPluginManager.Services.Updates;

namespace SteamPluginManager
{
    public static class UpdateChecker
    {
        private const string GitHubOwner = "zephiel-hz"; // Change this to your GitHub username
        private const string GitHubRepo = "ST-Game-Remover"; // Change this to your repo name
        // NOTE: Cannot use const with string interpolation; using readonly to allow proper string interpolation
        private static readonly string GitHubApiUrl = $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";
        private static readonly string GitHubChangelogFileUrl = $"https://raw.githubusercontent.com/{GitHubOwner}/{GitHubRepo}/main/CHANGELOG.md";

        public static async Task<UpdateInfo> CheckForUpdatesAsync()
        {
            try
            {
                Logger.Log("[UpdateChecker] Starting update check...");
                var currentVersion = GetCurrentVersion();
                Logger.Log($"[UpdateChecker] Current version: {currentVersion}");
                
                var release = await GetLatestReleaseAsync();
                if (release == null)
                {
                    Logger.Log("[UpdateChecker] Failed to fetch release info from GitHub");
                    return new UpdateInfo
                    {
                        CurrentVersion = currentVersion,
                        HasUpdate = false,
                        ErrorMessage = "Failed to fetch release info"
                    };
                }

                // Skip draft and prerelease versions
                if (release.Draft || release.Prerelease)
                {
                    Logger.Log($"[UpdateChecker] Latest release is a pre-release: {release.TagName}");
                    return new UpdateInfo
                    {
                        CurrentVersion = currentVersion,
                        LatestVersion = release.TagName,
                        HasUpdate = false,
                        ErrorMessage = "Latest release is a pre-release version"
                    };
                }

                var latestVersion = release.TagName?.TrimStart('v') ?? "0.0.0";
                Logger.Log($"[UpdateChecker] Latest version: {latestVersion}");
                var hasUpdate = CompareVersions(currentVersion, latestVersion) < 0;
                Logger.Log($"[UpdateChecker] Has update: {hasUpdate}");

                // Prefer ZIP archive for in-place self-update, falling back to Setup EXE if needed.
                var selectedAsset = UpdatePackageHelper.SelectBestUpdateAsset(release.Assets);
                string? downloadUrl = selectedAsset?.DownloadUrl;
                if (selectedAsset != null)
                {
                    Logger.Log($"[UpdateChecker] Selected update asset: {selectedAsset.Name} (zip={selectedAsset.IsZipPackage})");
                }

                var releaseNotes = !string.IsNullOrWhiteSpace(release.Body)
                    ? release.Body
                    : await GetLatestChangelogAsync();

                // If no valid download URL found, still return update info.
                // Don't treat missing asset as fatal when a newer release exists;
                // dashboard can still notify the user even if `DownloadUrl` is null.
                if (string.IsNullOrEmpty(downloadUrl))
                {
                    Logger.Log("[UpdateChecker] No valid download URL found in release assets");
                    return new UpdateInfo
                    {
                        CurrentVersion = currentVersion,
                        LatestVersion = latestVersion,
                        HasUpdate = hasUpdate,
                        ReleaseNotes = releaseNotes,
                        DownloadUrl = null,
                        ErrorMessage = hasUpdate ? null : "No valid download URL found in release assets"
                    };
                }

                Logger.Log("[UpdateChecker] Update check completed successfully");
                return new UpdateInfo
                {
                    CurrentVersion = currentVersion,
                    LatestVersion = latestVersion,
                    HasUpdate = hasUpdate,
                    ReleaseNotes = releaseNotes,
                    DownloadUrl = downloadUrl,
                    AssetName = selectedAsset?.Name,
                    IsZipPackage = selectedAsset?.IsZipPackage ?? false
                };
            }
            catch (HttpRequestException ex)
            {
                Logger.Log($"[UpdateChecker] Network error: {ex.Message}");
                return new UpdateInfo
                {
                    HasUpdate = false,
                    ErrorMessage = $"Network error: {ex.Message}"
                };
            }
            catch (TaskCanceledException)
            {
                Logger.Log("[UpdateChecker] Request timeout");
                return new UpdateInfo
                {
                    HasUpdate = false,
                    ErrorMessage = "Request timeout"
                };
            }
            catch (Exception ex)
            {
                Logger.Log($"[UpdateChecker] Error: {ex.GetType().Name}: {ex.Message}");
                return new UpdateInfo
                {
                    HasUpdate = false,
                    ErrorMessage = $"Error checking for updates: {ex.Message}"
                };
            }
        }

        public static string GetCurrentVersion()
        {
            return AppInfo.Version;
        }

        /// <summary>
        /// Compares two version strings.
        /// Returns: -1 if v1 < v2, 0 if v1 == v2, 1 if v1 > v2
        /// </summary>
        private static int CompareVersions(string v1, string v2)
        {
            try
            {
                v1 = NormalizeVersionString(v1);
                v2 = NormalizeVersionString(v2);

                // Try normal Version parsing first
                if (Version.TryParse(v1, out var ver1) && Version.TryParse(v2, out var ver2))
                {
                    return ver1.CompareTo(ver2);
                }

                // Fallback: extract numeric parts and compare component-wise
                int[] p1 = ParseVersionParts(v1);
                int[] p2 = ParseVersionParts(v2);
                int len = Math.Max(p1.Length, p2.Length);
                for (int i = 0; i < len; i++)
                {
                    int a = i < p1.Length ? p1[i] : 0;
                    int b = i < p2.Length ? p2[i] : 0;
                    if (a < b) return -1;
                    if (a > b) return 1;
                }

                return 0;
            }
            catch
            {
                return 0; // If anything unexpected happens, treat as equal
            }
        }

        private static int[] ParseVersionParts(string v)
        {
            try
            {
                if (string.IsNullOrEmpty(v)) return new int[0];
                // Remove leading 'v' or other non-digit prefixes
                var cleaned = v.Trim();
                if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned.Substring(1);
                // Keep only digits and dots
                var parts = cleaned.Split(new[] { '.', '-' , '+' }, StringSplitOptions.RemoveEmptyEntries);
                var nums = parts.Select(p => {
                    // extract leading number
                    var digits = new string(p.TakeWhile(c => char.IsDigit(c)).ToArray());
                    if (int.TryParse(digits, out var n)) return n;
                    return 0;
                }).ToArray();
                return nums;
            }
            catch
            {
                return new int[0];
            }
        }

        private static string NormalizeVersionString(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "0.0.0";
            }

            var cleaned = value.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(1);
            }

            // Take only the first numeric portion and dots, remove prerelease suffixes
            var match = Regex.Match(cleaned, "^(\\d+(?:\\.\\d+){0,3})");
            if (match.Success)
            {
                return match.Groups[1].Value;
            }

            return cleaned;
        }

        private static async Task<GitHubRelease?> GetLatestReleaseAsync()
        {
            try
            {
                var client = SharedHttpClient.Instance;
                // Ensure User-Agent is set (required by GitHub API)
                if (!client.DefaultRequestHeaders.Contains("User-Agent"))
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "SteamPluginManager");
                }

                Logger.Log($"[UpdateChecker] Fetching latest release from: {GitHubApiUrl}");
                var response = await client.GetAsync(GitHubApiUrl);
                
                if (!response.IsSuccessStatusCode)
                {
                    Logger.Log($"[UpdateChecker] GitHub API error: {response.StatusCode} {response.ReasonPhrase}");
                    if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        Logger.Log("[UpdateChecker] Possibly rate limited by GitHub API (60 requests/hour for unauthenticated)");
                    }
                    return null;
                }

                var content = await response.Content.ReadAsStringAsync();
                Logger.Log("[UpdateChecker] Successfully fetched release info from GitHub");
                return JsonSerializer.Deserialize<GitHubRelease>(content);
            }
            catch (HttpRequestException ex)
            {
                Logger.Log($"[UpdateChecker] Network error fetching release: {ex.Message}");
                return null;
            }
            catch (Exception ex)
            {
                Logger.Log($"[UpdateChecker] Error fetching release: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        public static async Task<string?> GetLatestChangelogAsync()
        {
            try
            {
                var release = await GetLatestReleaseAsync();
                if (release != null && !string.IsNullOrWhiteSpace(release.Body))
                {
                    Logger.Log("[UpdateChecker] Using release notes from GitHub release body");
                    return release.Body.Trim();
                }

                Logger.Log($"[UpdateChecker] Fetching changelog from: {GitHubChangelogFileUrl}");
                var client = SharedHttpClient.Instance;
                if (!client.DefaultRequestHeaders.Contains("User-Agent"))
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "SteamPluginManager");
                }

                var response = await client.GetAsync(GitHubChangelogFileUrl);
                if (!response.IsSuccessStatusCode)
                {
                    Logger.Log($"[UpdateChecker] Failed to fetch changelog: {response.StatusCode} {response.ReasonPhrase}");
                    return null;
                }

                var changelog = await response.Content.ReadAsStringAsync();
                Logger.Log("[UpdateChecker] Successfully fetched changelog from repository");
                return string.IsNullOrWhiteSpace(changelog) ? null : changelog.Trim();
            }
            catch (HttpRequestException ex)
            {
                Logger.Log($"[UpdateChecker] Network error fetching changelog: {ex.Message}");
                return null;
            }
            catch (Exception ex)
            {
                Logger.Log($"[UpdateChecker] Error fetching changelog: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        public static async Task<bool> DownloadUpdateAsync(string downloadUrl, string savePath, Action<long, long>? progressCallback = null)
        {
            try
            {
                // Validate input
                if (string.IsNullOrEmpty(downloadUrl) || string.IsNullOrEmpty(savePath))
                {
                    return false;
                }

                var client = SharedHttpClient.Instance;
                if (!client.DefaultRequestHeaders.Contains("User-Agent"))
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "SteamPluginManager");
                }

                using (var response = await client.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        return false;
                    }

                    var totalBytes = response.Content.Headers.ContentLength ?? -1L;
                    using (var contentStream = await response.Content.ReadAsStreamAsync())
                    using (var fileStream = new FileStream(savePath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true))
                    {
                        var totalRead = 0L;
                        var buffer = new byte[8192];
                        int read;

                        while ((read = await contentStream.ReadAsync(buffer, 0, buffer.Length)) != 0)
                        {
                            await fileStream.WriteAsync(buffer, 0, read);
                            totalRead += read;
                            progressCallback?.Invoke(totalRead, totalBytes);
                        }
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                // Log the exception for debugging
                System.Diagnostics.Debug.WriteLine($"Download failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Downloads and installs an update. ZIP packages are extracted and applied in-place without Setup.exe;
        /// EXE packages fall back to running the installer executable directly.
        /// </summary>
        public static async Task<(bool success, string message)> DownloadAndInstallUpdateAsync(
            string downloadUrl,
            Action<long, long>? progressCallback = null,
            Action<string>? statusCallback = null)
        {
            try
            {
                string updateRoot = Path.Combine(Path.GetTempPath(), "SteamPluginManagerUpdate");
                CleanupStaleTempSessions(updateRoot);

                string sessionDir = Path.Combine(updateRoot, DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
                Directory.CreateDirectory(sessionDir);

                var uri = new Uri(downloadUrl);
                string fileName = Path.GetFileName(uri.LocalPath);
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = "update.zip";
                }

                string tempPath = Path.Combine(sessionDir, fileName);
                Logger.Log($"[UpdateChecker] Downloading update asset '{fileName}' from {downloadUrl}");

                bool downloadSuccess = await DownloadUpdateAsync(downloadUrl, tempPath, progressCallback);
                if (!downloadSuccess)
                {
                    return (false, "Failed to download update file");
                }

                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0)
                {
                    return (false, "Downloaded file is invalid or empty");
                }

                bool isZip = fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                             UpdatePackageHelper.IsZipArchiveFile(tempPath);

                if (isZip)
                {
                    return await ApplyZipSelfUpdateAsync(tempPath, sessionDir, statusCallback);
                }

                Logger.Log($"[UpdateChecker] Launching fallback installer executable: {tempPath}");
                statusCallback?.Invoke("Launching update installer...");
                var installerInfo = new ProcessStartInfo
                {
                    FileName = tempPath,
                    UseShellExecute = true,
                    Verb = "runas"
                };

                Process.Start(installerInfo);
                TerminateAndExitForUpdate();
                return (true, "Update installer started successfully");
            }
            catch (Exception ex)
            {
                Logger.Log($"[UpdateChecker] DownloadAndInstallUpdateAsync error: {ex.Message}");
                return (false, $"Error: {ex.Message}");
            }
        }

        private static async Task<(bool success, string message)> ApplyZipSelfUpdateAsync(
            string zipPath,
            string sessionDir,
            Action<string>? statusCallback)
        {
            statusCallback?.Invoke("Extracting update package...");
            string extractDir = Path.Combine(sessionDir, "extracted");
            if (Directory.Exists(extractDir))
            {
                Directory.Delete(extractDir, recursive: true);
            }
            Directory.CreateDirectory(extractDir);

            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true));

            string targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(targetDir) ||
                string.Equals(targetDir, Path.GetPathRoot(targetDir)?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Invalid application installation directory.");
            }

            string? currentExePath = Environment.ProcessPath;
            string exeFileName = !string.IsNullOrWhiteSpace(currentExePath)
                ? Path.GetFileName(currentExePath)
                : "SGR.exe";
            if (!exeFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                exeFileName = "SGR.exe";
            }

            string? payloadRoot = UpdatePackageHelper.ResolveZipPayloadRoot(extractDir, exeFileName)
                                  ?? (!string.Equals(exeFileName, "SGR.exe", StringComparison.OrdinalIgnoreCase)
                                      ? UpdatePackageHelper.ResolveZipPayloadRoot(extractDir, "SGR.exe")
                                      : null);

            if (string.IsNullOrWhiteSpace(payloadRoot))
            {
                Logger.Log($"[UpdateChecker] Extracted archive missing {exeFileName}");
                return (false, $"Update archive does not contain {exeFileName}.");
            }

            string targetExePath = Path.Combine(targetDir, exeFileName);
            if (!File.Exists(targetExePath) && File.Exists(Path.Combine(payloadRoot, "SGR.exe")))
            {
                targetExePath = Path.Combine(targetDir, "SGR.exe");
            }

            string logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SteamPluginManager",
                "updater.log");

            string scriptPath = Path.Combine(sessionDir, "apply_update.ps1");
            string scriptContent = UpdatePackageHelper.BuildSelfUpdatePowerShellScript(
                Environment.ProcessId,
                payloadRoot,
                targetDir,
                targetExePath,
                sessionDir,
                logPath);

            await File.WriteAllTextAsync(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            string psExePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExePath))
            {
                psExePath = "powershell.exe";
            }

            statusCallback?.Invoke("Restarting to apply update...");
            Logger.Log($"[UpdateChecker] Starting external updater script for PID {Environment.ProcessId}: {scriptPath}");

            var updaterProcess = Process.Start(new ProcessStartInfo
            {
                FileName = psExePath,
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = sessionDir
            });

            if (updaterProcess == null)
            {
                return (false, "Failed to start background updater process.");
            }

            TerminateAndExitForUpdate();
            return (true, "In-place update started successfully");
        }

        private static void CleanupStaleTempSessions(string updateRoot)
        {
            try
            {
                if (!Directory.Exists(updateRoot))
                {
                    return;
                }

                foreach (var entry in Directory.EnumerateFileSystemEntries(updateRoot))
                {
                    try
                    {
                        if (Directory.Exists(entry))
                        {
                            Directory.Delete(entry, recursive: true);
                        }
                        else if (File.Exists(entry))
                        {
                            File.Delete(entry);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void TerminateAndExitForUpdate()
        {
            try { Helpers.WebViewHelper.TerminateAllTrackedProcesses(); } catch { }
            try { CacheManager.FlushCache(); } catch { }
            try { App.ReleaseSingleInstanceMutexForUpdate(); } catch { }

            try
            {
                Application.Current?.Dispatcher?.Invoke(() =>
                {
                    try { Application.Current.Shutdown(0); } catch { }
                });
            }
            catch { }

            try
            {
                Process.GetCurrentProcess().Kill();
            }
            catch
            {
                Environment.Exit(0);
            }
        }
    }
}
