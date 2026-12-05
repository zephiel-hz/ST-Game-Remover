using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace SteamPluginManager.Services.API
{
    /// <summary>
    /// Shares a persistent WebView2 profile (cookies + optional unpacked browser extension)
    /// between the NexusMods login gate and in-app mod download flow.
    /// </summary>
    public static class NexusWebViewSession
    {
        private static readonly string AppDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager");

        private static readonly string ExtensionPathFile = Path.Combine(AppDataFolder, "nexus_webview_ext.txt");
        private static readonly string LoginStateFile = Path.Combine(AppDataFolder, "nexus_webview_logged_in.txt");

        public static string UserDataFolder { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "NexusWebView2");

        private static readonly string ExtractedExtensionRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "NexusWebViewExtension");

        private static CoreWebView2Environment? _sharedEnvironment;

        public static async Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            if (_sharedEnvironment != null)
                return _sharedEnvironment;

            Directory.CreateDirectory(UserDataFolder);
            var options = new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = true
            };
            _sharedEnvironment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: UserDataFolder,
                options: options);
            return _sharedEnvironment;
        }

        public static string GetSavedExtensionFolder()
        {
            try
            {
                return File.Exists(ExtensionPathFile) ? File.ReadAllText(ExtensionPathFile).Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static void SaveExtensionFolder(string? folderPath)
        {
            Directory.CreateDirectory(AppDataFolder);
            string trimmed = (folderPath ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                if (File.Exists(ExtensionPathFile))
                    File.Delete(ExtensionPathFile);
                return;
            }

            File.WriteAllText(ExtensionPathFile, trimmed);
        }

        public static string InstallExtensionFromZip(string zipPath)
        {
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                throw new FileNotFoundException("Extension archive was not found.", zipPath);

            if (Directory.Exists(ExtractedExtensionRoot))
                Directory.Delete(ExtractedExtensionRoot, recursive: true);

            Directory.CreateDirectory(ExtractedExtensionRoot);
            ZipFile.ExtractToDirectory(zipPath, ExtractedExtensionRoot, overwriteFiles: true);

            string? manifestDir = File.Exists(Path.Combine(ExtractedExtensionRoot, "manifest.json"))
                ? ExtractedExtensionRoot
                : Directory.GetFiles(ExtractedExtensionRoot, "manifest.json", SearchOption.AllDirectories)
                    .Select(Path.GetDirectoryName)
                    .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));

            if (string.IsNullOrWhiteSpace(manifestDir))
                throw new InvalidDataException("The selected ZIP archive does not contain a manifest.json file.");

            SaveExtensionFolder(manifestDir);
            return manifestDir;
        }

        public static async Task<bool> EnsureSavedExtensionLoadedAsync(CoreWebView2 coreWebView)
        {
            string folder = GetSavedExtensionFolder();
            if (string.IsNullOrWhiteSpace(folder) || !File.Exists(Path.Combine(folder, "manifest.json")))
                return false;

            try
            {
                var existing = await coreWebView.Profile.GetBrowserExtensionsAsync();
                if (existing.Any())
                    return true;

                await coreWebView.Profile.AddBrowserExtensionAsync(folder);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void SetLoggedInState(bool loggedIn)
        {
            try
            {
                Directory.CreateDirectory(AppDataFolder);
                if (loggedIn)
                    File.WriteAllText(LoginStateFile, "1");
                else if (File.Exists(LoginStateFile))
                    File.Delete(LoginStateFile);
            }
            catch
            {
            }
        }

        public static async Task<bool> HasActiveSessionAsync(CoreWebView2 coreWebView)
        {
            try
            {
                if (!File.Exists(LoginStateFile))
                    return false;

                var now = DateTime.UtcNow;
                var wwwCookies = await coreWebView.CookieManager.GetCookiesAsync("https://www.nexusmods.com");
                var userCookies = await coreWebView.CookieManager.GetCookiesAsync("https://users.nexusmods.com");

                bool hasExplicitAuthCookie = wwwCookies.Concat(userCookies).Any(c =>
                    !string.IsNullOrWhiteSpace(c.Value) &&
                    (c.IsSession || c.Expires > now) &&
                    ((c.Name.Equals("member_id", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Value, out int mid) && mid > 0) ||
                     c.Name.Equals("sid_develop", StringComparison.OrdinalIgnoreCase) ||
                     c.Name.Equals("pass_hash", StringComparison.OrdinalIgnoreCase) ||
                     c.Name.Equals("jwt_fingerprint", StringComparison.OrdinalIgnoreCase) ||
                     c.Name.Contains("user_session", StringComparison.OrdinalIgnoreCase) ||
                     c.Name.Contains("remember_user", StringComparison.OrdinalIgnoreCase)));

                if (hasExplicitAuthCookie)
                    return true;

                // Fallback: when LoginStateFile is present and nexusmods_session cookie exists (OAuth session)
                return wwwCookies.Any(c =>
                    !string.IsNullOrWhiteSpace(c.Value) &&
                    (c.IsSession || c.Expires > now) &&
                    c.Name.Equals("nexusmods_session", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        public static async Task ClearSessionAsync(CoreWebView2 coreWebView)
        {
            try
            {
                SetLoggedInState(false);
                coreWebView.CookieManager.DeleteAllCookies();
                await coreWebView.Profile.ClearBrowsingDataAsync(
                    CoreWebView2BrowsingDataKinds.Cookies |
                    CoreWebView2BrowsingDataKinds.LocalStorage |
                    CoreWebView2BrowsingDataKinds.IndexedDb);
            }
            catch
            {
            }
        }
    }
}
