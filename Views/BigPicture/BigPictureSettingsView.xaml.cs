using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SteamPluginManager.Helpers;
using SteamPluginManager.Services;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Diagnostics;
using SteamPluginManager.Services.Security;
using SteamPluginManager.Services.Steam;
using SteamPluginManager;

namespace SteamPluginManager.Views.BigPicture
{
    public partial class BigPictureSettingsView : UserControl
    {
        private bool _autoUpdateEnabled = true;
        private bool _closeToTrayEnabled = true;
        private bool _trayNotificationEnabled = true;
        private bool _allow18PlusEnabled;
        private bool _hardwareAccelEnabled = true;
        private bool _isSteamtoolsInstalled;
        private bool _isSteamtoolsBusy;
        private string? _steamtoolsInstalledVersion;
        private string? _steamtoolsLatestVersion;
        private string? _steamtoolsLatestAssetUrl;
        private string _fullChangelogText = string.Empty;

        private static readonly Dictionary<string, string> ThemeSwatchHex = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Dark"] = "#F97316",
            ["DarkBlue"] = "#3B82F6",
            ["DarkCyan"] = "#06B6D4",
            ["DarkGreen"] = "#10B981",
            ["DarkPink"] = "#EC4899",
            ["DarkPurple"] = "#8B5CF6",
            ["DarkYellow"] = "#EAB308",
            ["DarkRed"] = "#EF4444",
            ["DarkMint"] = "#34D399",
            ["DarkSky"] = "#38BDF8",
            ["DarkLavender"] = "#A78BFA",
            ["DarkRose"] = "#FB7185",
            ["DarkPeach"] = "#FB923C"
        };

        public BigPictureSettingsView()
        {
            InitializeComponent();
            Loaded += BigPictureSettingsView_Loaded;
        }

        private void BigPictureSettingsView_Loaded(object sender, RoutedEventArgs e)
        {
            AppVersionText.Text = $"Version {AppInfo.Version}";
            BuildThemeSwatches();
            LoadGeneralPreferences();
            RefreshCacheSize();
            LoadChangelog();
            _ = RefreshSteamtoolsStateAsync();
        }

        private void CategoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button clicked)
                return;

            foreach (var btn in new[] { CatAppearanceButton, CatGeneralButton, CatSystemButton, CatAboutButton })
                btn.Tag = btn == clicked ? "Selected" : null;

            AppearancePanel.Visibility = clicked == CatAppearanceButton ? Visibility.Visible : Visibility.Collapsed;
            GeneralPanel.Visibility = clicked == CatGeneralButton ? Visibility.Visible : Visibility.Collapsed;
            SystemPanel.Visibility = clicked == CatSystemButton ? Visibility.Visible : Visibility.Collapsed;
            AboutPanel.Visibility = clicked == CatAboutButton ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildThemeSwatches()
        {
            ThemeSwatchesWrap.Children.Clear();
            string activeTheme = ThemePreferences.GetSavedThemePreference() ?? "Dark";

            foreach (string themeName in ThemePreferences.AvailableThemes)
            {
                bool selected = string.Equals(themeName, activeTheme, StringComparison.OrdinalIgnoreCase);
                string hex = ThemeSwatchHex.TryGetValue(themeName, out var h) ? h : "#F97316";
                Color accentColor = (Color)ColorConverter.ConvertFromString(hex);

                var btn = new Button
                {
                    Height = 46,
                    Margin = new Thickness(0, 0, 12, 12),
                    Padding = new Thickness(16, 0, 16, 0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    Tag = themeName
                };

                var bd = new Border
                {
                    Background = new SolidColorBrush(selected ? Color.FromArgb(0x28, accentColor.R, accentColor.G, accentColor.B) : Color.FromRgb(0x0D, 0x0F, 0x14)),
                    BorderBrush = new SolidColorBrush(selected ? accentColor : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(selected ? 2 : 1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 0, 16, 0),
                    Height = 46
                };

                var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(7),
                    Background = new SolidColorBrush(accentColor),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                stack.Children.Add(new TextBlock
                {
                    Text = themeName.Replace("Dark", "Amoled "),
                    FontSize = 13.5,
                    FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center
                });

                bd.Child = stack;
                var tpl = new ControlTemplate(typeof(Button));
                var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
                tpl.VisualTree = contentFactory;
                btn.Template = tpl;
                btn.Content = bd;

                btn.Click += (_, _) =>
                {
                    SettingsView.ApplyThemeByName(themeName);
                    BuildThemeSwatches();
                    WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Theme changed to {themeName}");
                };

                ThemeSwatchesWrap.Children.Add(btn);
            }
        }

        private void LoadGeneralPreferences()
        {
            try
            {
                string autoUpdateFile = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamPluginManager",
                    "autoupdate.txt");
                _autoUpdateEnabled = !File.Exists(autoUpdateFile)
                    || File.ReadAllText(autoUpdateFile).Trim().ToLowerInvariant() is "true" or "1";
            }
            catch { _autoUpdateEnabled = true; }

            _closeToTrayEnabled = SystemTrayPreferences.IsCloseToTrayEnabled();
            _trayNotificationEnabled = SystemTrayPreferences.IsTrayChatNotificationEnabled();
            _allow18PlusEnabled = Allow18PlusContentPreferences.GetSavedAllow18PlusContentPreference() ?? false;
            _hardwareAccelEnabled = HardwareAccelerationPreferences.GetSavedHardwareAccelerationPreference() ?? true;

            ApplyTogglePill(PillAutoUpdate, ValAutoUpdate, _autoUpdateEnabled);
            ApplyTogglePill(PillCloseToTray, ValCloseToTray, _closeToTrayEnabled);
            ApplyTogglePill(PillTrayNotifications, ValTrayNotifications, _trayNotificationEnabled);
            ApplyTogglePill(PillAllow18Plus, ValAllow18Plus, _allow18PlusEnabled);
            ApplyTogglePill(PillHardwareAccel, ValHardwareAccel, _hardwareAccelEnabled);
        }

        private static void ApplyTogglePill(Border pill, TextBlock label, bool isOn)
        {
            if (isOn)
            {
                pill.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x10, 0xB9, 0x81));
                pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x10, 0xB9, 0x81));
                label.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
                label.Text = "ON";
            }
            else
            {
                pill.Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
                pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
                label.Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
                label.Text = "OFF";
            }
        }

        private void ToggleRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button row)
                return;

            var bp = WindowNavigator.GetBigPicture();
            if (row == RowAutoUpdate)
            {
                _autoUpdateEnabled = !_autoUpdateEnabled;
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamPluginManager");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "autoupdate.txt"), _autoUpdateEnabled ? "true" : "false");
                }
                catch { }
                ApplyTogglePill(PillAutoUpdate, ValAutoUpdate, _autoUpdateEnabled);
                bp?.ShowBigPictureToast($"Auto-updates {(_autoUpdateEnabled ? "enabled" : "disabled")}");
            }
            else if (row == RowCloseToTray)
            {
                _closeToTrayEnabled = !_closeToTrayEnabled;
                SystemTrayPreferences.SaveCloseToTrayPreference(_closeToTrayEnabled);
                ApplyTogglePill(PillCloseToTray, ValCloseToTray, _closeToTrayEnabled);
                bp?.ShowBigPictureToast($"Close to tray {(_closeToTrayEnabled ? "enabled" : "disabled")}");
            }
            else if (row == RowTrayNotifications)
            {
                _trayNotificationEnabled = !_trayNotificationEnabled;
                SystemTrayPreferences.SaveTrayChatNotificationPreference(_trayNotificationEnabled);
                ApplyTogglePill(PillTrayNotifications, ValTrayNotifications, _trayNotificationEnabled);
                bp?.ShowBigPictureToast($"Tray notifications {(_trayNotificationEnabled ? "enabled" : "disabled")}");
            }
            else if (row == RowAllow18Plus)
            {
                _allow18PlusEnabled = !_allow18PlusEnabled;
                Allow18PlusContentPreferences.SaveAllow18PlusContentPreference(_allow18PlusEnabled);
                ApplyTogglePill(PillAllow18Plus, ValAllow18Plus, _allow18PlusEnabled);
                bp?.ShowBigPictureToast($"18+ filter {(_allow18PlusEnabled ? "enabled" : "disabled")}");
            }
            else if (row == RowHardwareAccel)
            {
                _hardwareAccelEnabled = !_hardwareAccelEnabled;
                HardwareAccelerationPreferences.SaveHardwareAccelerationPreference(_hardwareAccelEnabled);
                if (_hardwareAccelEnabled)
                    RenderStabilityPolicy.ClearFallbackFlag();
                ApplyTogglePill(PillHardwareAccel, ValHardwareAccel, _hardwareAccelEnabled);
                bp?.ShowBigPictureToast("Hardware acceleration saved (restart app to apply)");
            }
        }

        private void RefreshCacheSize()
        {
            try
            {
                string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamPluginManager", "Cache");
                long totalBytes = 0;
                if (Directory.Exists(cacheDir))
                {
                    foreach (var file in new DirectoryInfo(cacheDir).GetFiles("*", SearchOption.AllDirectories))
                    {
                        try { totalBytes += file.Length; } catch { }
                    }
                }
                CacheSizeText.Text = $"{SettingsView.FormatByteSize(totalBytes)} cached metadata";
            }
            catch
            {
                CacheSizeText.Text = "Unable to determine cache size";
            }
        }

        private void ClearCacheButton_Click(object sender, RoutedEventArgs e)
        {
            var res = ModernMessageBox.Show(
                Window.GetWindow(this),
                "Clear unused or expired cache data?\nValid recent entries are preserved.",
                "Clear Cache",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Yes)
            {
                CacheManager.ClearCache();
                RefreshCacheSize();
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Cache cleared ({CacheManager.GetCacheSize()} valid items kept)");
            }
        }

        private async Task RefreshSteamtoolsStateAsync()
        {
            _isSteamtoolsInstalled = await Task.Run(SettingsView.DetectSteamtoolsInstalledStatic);
            if (_isSteamtoolsInstalled)
                _steamtoolsInstalledVersion = await Task.Run(SettingsView.GetBestKnownSteamtoolsVersionStatic);
            else
                _steamtoolsInstalledVersion = null;

            UpdateSteamtoolsUi();

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/madoiscool/BetterSteamTools/releases/latest");
                req.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await SharedHttpClient.Instance.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("tag_name", out var tagEl))
                        _steamtoolsLatestVersion = tagEl.GetString();
                    _steamtoolsLatestAssetUrl = ExtractReleaseZipAssetUrl(doc.RootElement);
                }
            }
            catch { }

            UpdateSteamtoolsUi();
        }

        private void UpdateSteamtoolsUi()
        {
            if (!_isSteamtoolsInstalled)
            {
                SteamtoolsStatusText.Text = "Not installed";
                SteamtoolsActionButton.Content = "Install Steamtools";
                SteamtoolsUpdateButton.Visibility = Visibility.Collapsed;
                return;
            }

            string verLabel = string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion) ? "Installed" : $"Installed ({_steamtoolsInstalledVersion})";
            bool hasUpdate = !string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion)
                && !string.IsNullOrWhiteSpace(_steamtoolsLatestVersion)
                && SteamtoolsVersionHelper.IsLess(_steamtoolsInstalledVersion, _steamtoolsLatestVersion);

            SteamtoolsStatusText.Text = hasUpdate
                ? $"{verLabel} · Update {_steamtoolsLatestVersion} available"
                : verLabel;
            SteamtoolsActionButton.Content = "Uninstall";
            SteamtoolsUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void SteamtoolsActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isSteamtoolsBusy) return;

            if (_isSteamtoolsInstalled)
            {
                Logger.Log("[BigPictureSettingsView] Uninstall clicked.");
                var confirm = ModernMessageBox.Show(
                    Window.GetWindow(this),
                    "Uninstall Steamtools and restore original Steam files?",
                    "Uninstall Steamtools",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                Logger.Log($"[BigPictureSettingsView] Uninstall confirmation result: {confirm}");
                if (confirm == MessageBoxResult.Yes)
                    await RunSteamtoolsUninstallInlineAsync();
                return;
            }

            await RunSteamtoolsInstallInlineAsync(copyStplugInToLua: true);
        }

        private async void SteamtoolsUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_isSteamtoolsBusy)
                await RunSteamtoolsInstallInlineAsync(copyStplugInToLua: false);
        }

        private static string? ExtractReleaseZipAssetUrl(JsonElement releaseRoot)
        {
            if (!releaseRoot.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var asset in assets.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name) &&
                    name.Contains("Release", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    return asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;
                }
            }
            return null;
        }

        private async Task<(string? Tag, string AssetUrl)> ResolveLatestReleaseAssetAsync()
        {
            if (!string.IsNullOrWhiteSpace(_steamtoolsLatestAssetUrl))
                return (_steamtoolsLatestVersion, _steamtoolsLatestAssetUrl);

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/madoiscool/BetterSteamTools/releases/latest");
                req.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await SharedHttpClient.Instance.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    string? tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
                    string? assetUrl = ExtractReleaseZipAssetUrl(doc.RootElement);
                    if (!string.IsNullOrWhiteSpace(assetUrl))
                        return (tag, assetUrl);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureSettingsView] GitHub API latest release lookup failed, falling back to web redirect: {ex.Message}");
            }

            // Fallback via GitHub web redirect (avoids unauthenticated 60 req/hr API rate limit)
            using var headReq = new HttpRequestMessage(HttpMethod.Head, "https://github.com/madoiscool/BetterSteamTools/releases/latest");
            headReq.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
            using var headResp = await SharedHttpClient.Instance.SendAsync(headReq);
            headResp.EnsureSuccessStatusCode();

            string? finalUrl = headResp.RequestMessage?.RequestUri?.ToString();
            string? resolvedTag = finalUrl?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (string.IsNullOrWhiteSpace(resolvedTag) || resolvedTag.Equals("latest", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("No matching release ZIP asset found.");

            return (resolvedTag, $"https://github.com/madoiscool/BetterSteamTools/releases/download/{resolvedTag}/OpenSteamTool-{resolvedTag}-Release.zip");
        }

        private async Task RunSteamtoolsInstallInlineAsync(bool copyStplugInToLua)
        {
            _isSteamtoolsBusy = true;
            SteamtoolsActionButton.IsEnabled = false;
            SteamtoolsUpdateButton.IsEnabled = false;
            SteamtoolsInlineProgressPanel.Visibility = Visibility.Visible;
            SteamtoolsInlineProgressBar.IsIndeterminate = true;
            SteamtoolsInlineStatusText.Text = "Preparing...";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);

            string? releaseTag = null;
            bool ok = false;
            try
            {
                string? steamPath = ReadSteamInstallPath();
                if (string.IsNullOrWhiteSpace(steamPath))
                    throw new InvalidOperationException("Steam install path not found.");

                SteamtoolsInlineStatusText.Text = "Updating Steamtools registry...";
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Valve\Steamtools"))
                    key?.SetValue("iscdkey", "true", RegistryValueKind.String);

                SteamtoolsInlineStatusText.Text = "Fetching latest OpenSteamTools release...";
                var (resolvedTag, assetUrl) = await ResolveLatestReleaseAssetAsync();
                releaseTag = resolvedTag;

                string tempZip = Path.Combine(Path.GetTempPath(), $"OpenSteamTool_{Guid.NewGuid():N}.zip");
                string extractDir = Path.Combine(Path.GetTempPath(), $"OpenSteamTool_{Guid.NewGuid():N}");
                try
                {
                    SteamtoolsInlineStatusText.Text = "Downloading release archive...";
                    using (var dl = await SharedHttpClient.Instance.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead))
                    {
                        dl.EnsureSuccessStatusCode();
                        await using var remote = await dl.Content.ReadAsStreamAsync();
                        await using var local = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None);
                        await remote.CopyToAsync(local);
                    }

                    SteamtoolsInlineStatusText.Text = "Extracting & stopping Steam if running...";
                    Directory.CreateDirectory(extractDir);
                    await Task.Run(() => ZipFile.ExtractToDirectory(tempZip, extractDir));
                    await SettingsView.StopSteamIfRunningStaticAsync();

                    SteamtoolsInlineStatusText.Text = "Deploying OpenSteamTools files...";
                    await Task.Run(() => OpenSteamToolDeploymentService.Deploy(
                        steamPath,
                        extractDir,
                        copyStplugInToLua ? Path.Combine(steamPath, "config", "stplug-in") : null,
                        Path.Combine("config", "lua"),
                        synchronizeSupplementalFiles: copyStplugInToLua));

                    ok = true;
                    SteamtoolsInlineStatusText.Text = copyStplugInToLua ? "Steamtools installed!" : "Steamtools updated!";
                    WindowNavigator.GetBigPicture()?.ShowBigPictureToast(SteamtoolsInlineStatusText.Text);
                }
                finally
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureSettingsView] Steamtools install/update failed: {ex}");
                SteamtoolsInlineStatusText.Text = $"Failed: {ex.Message}";
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Steamtools failed: {ex.Message}");
            }
            finally
            {
                if (ok && !string.IsNullOrWhiteSpace(releaseTag))
                    SettingsView.SaveSteamtoolsInstalledVersionStatic(releaseTag);

                _isSteamtoolsBusy = false;
                SteamtoolsActionButton.IsEnabled = true;
                SteamtoolsUpdateButton.IsEnabled = true;
                SteamtoolsInlineProgressBar.IsIndeterminate = false;
                SteamtoolsInlineProgressBar.Value = ok ? 100 : 0;
                await RefreshSteamtoolsStateAsync();
            }
        }

        private async Task RunSteamtoolsUninstallInlineAsync()
        {
            _isSteamtoolsBusy = true;
            SteamtoolsActionButton.IsEnabled = false;
            SteamtoolsUpdateButton.IsEnabled = false;
            SteamtoolsInlineProgressPanel.Visibility = Visibility.Visible;
            SteamtoolsInlineProgressBar.IsIndeterminate = true;
            SteamtoolsInlineStatusText.Text = "Preparing...";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);

            try
            {
                string? steamPath = ReadSteamInstallPath();
                if (string.IsNullOrWhiteSpace(steamPath))
                    throw new InvalidOperationException("Steam install path not found.");

                Logger.Log("[BigPictureSettingsView] Stopping Steam before uninstall...");
                SteamtoolsInlineStatusText.Text = "Stopping Steam...";
                await SettingsView.StopSteamIfRunningStaticAsync();

                Logger.Log($"[BigPictureSettingsView] Restoring Steam files in '{steamPath}'...");
                SteamtoolsInlineStatusText.Text = "Restoring Steam files...";
                bool uninstalled = await Task.Run(() =>
                {
                    bool restored = OpenSteamToolDeploymentService.RestoreOriginalState(steamPath);
                    bool cleaned = OpenSteamToolDeploymentService.CleanupResidualArtifacts(steamPath);
                    return restored || cleaned;
                });
                if (!uninstalled)
                    throw new InvalidOperationException("No deployment record found to restore safely.");

                try { Registry.CurrentUser.DeleteSubKey(@"Software\Valve\Steamtools", false); } catch { }
                SettingsView.SaveSteamtoolsInstalledVersionStatic(null);
                SteamtoolsInlineStatusText.Text = "Steamtools uninstalled cleanly.";
                SteamtoolsInlineProgressBar.Value = 100;
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Steamtools uninstalled");
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureSettingsView] Steamtools uninstall failed: {ex}");
                SteamtoolsInlineStatusText.Text = $"Uninstall failed: {ex.Message}";
                SteamtoolsInlineProgressBar.Value = 0;
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Uninstall failed: {ex.Message}");
            }
            finally
            {
                _isSteamtoolsBusy = false;
                SteamtoolsActionButton.IsEnabled = true;
                SteamtoolsUpdateButton.IsEnabled = true;
                SteamtoolsInlineProgressBar.IsIndeterminate = false;
                await RefreshSteamtoolsStateAsync();
            }
        }

        private static string? ReadSteamInstallPath()
        {
            try
            {
                using var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                return regKey?.GetValue("SteamPath")?.ToString();
            }
            catch { return null; }
        }

        private void LoadChangelog()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CHANGELOG.md");
                if (!File.Exists(path))
                    path = Path.Combine(Directory.GetCurrentDirectory(), "CHANGELOG.md");
                _fullChangelogText = File.Exists(path) ? File.ReadAllText(path) : "Changelog not available.";
                ChangelogTextBlock.Text = _fullChangelogText;
            }
            catch
            {
                ChangelogTextBlock.Text = "Could not load CHANGELOG.md.";
            }
        }

        private void ChangelogSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = ChangelogSearchBox.Text?.Trim() ?? string.Empty;
            ChangelogSearchPlaceholder.Visibility = string.IsNullOrEmpty(ChangelogSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (string.IsNullOrWhiteSpace(q))
            {
                ChangelogTextBlock.Text = _fullChangelogText;
                return;
            }

            var matching = _fullChangelogText
                .Split('\n')
                .Where(line => line.Contains(q, StringComparison.OrdinalIgnoreCase) || line.StartsWith("## ", StringComparison.Ordinal));
            ChangelogTextBlock.Text = string.Join("\n", matching);
        }

    }
}
