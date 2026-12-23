using System;
using System.IO;
using System.Reflection;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Linq;
using System.Diagnostics;
using Microsoft.Win32;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Security;
using SteamPluginManager.Services.Steam;

namespace SteamPluginManager.Views
{
    public partial class SettingsView : UserControl
    {

        private bool _isInitialized = false;
        private bool _isLoadingSettings = false;
        private bool _isSteamtoolsInstalled = false;
        private SteamtoolsOverlayWindow? _overlayWindow = null;
        private string? _steamtoolsLatestReleaseHtmlUrl = null;
        private string? _steamtoolsLatestVersion = null;
        private bool _steamtoolsUpdateAvailable = false;
        private string? _steamtoolsInstalledVersion = null;

        private static readonly (string ThemeKey, string DisplayName, string HexColor)[] ThemeSwatches =
        {
            ("Dark", "Dark Orange", "#F97316"),
            ("DarkBlue", "Dark Blue", "#3B82F6"),
            ("DarkCyan", "Dark Cyan", "#5ED6E8"),
            ("DarkGreen", "Dark Green", "#22C55E"),
            ("DarkPink", "Dark Pink", "#EC4899"),
            ("DarkPurple", "Dark Purple", "#A855F7"),
            ("DarkYellow", "Dark Yellow", "#EAB308"),
            ("DarkRed", "Dark Red", "#EF4444"),
            ("DarkMint", "Dark Mint", "#8EE8B8"),
            ("DarkSky", "Dark Sky", "#93C5FD"),
            ("DarkLavender", "Dark Lavender", "#C4B5FD"),
            ("DarkRose", "Dark Rose", "#FDA4AF"),
            ("DarkPeach", "Dark Peach", "#FDBA74")
        };

        private readonly System.Collections.Generic.List<Border> _themeSwatchBorders = new();
        private readonly System.Collections.Generic.List<ContentControl> _themeSwatchChecks = new();

        public SettingsView()
        {
            InitializeComponent();
            BuildThemeSwatches();
            SelectSettingsCategory("appearance");
            Loaded += SettingsView_Loaded;
            Unloaded += SettingsView_Unloaded;
        }

        private void SettingsCategoryRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string key && IsInitialized)
                SelectSettingsCategory(key);
        }

        public void SelectSettingsCategory(string categoryKey)
        {
            string key = (categoryKey ?? "appearance").ToLowerInvariant();
            if (SectionAppearance != null) SectionAppearance.Visibility = key == "appearance" ? Visibility.Visible : Visibility.Collapsed;
            if (SectionBehavior != null) SectionBehavior.Visibility = key == "behavior" ? Visibility.Visible : Visibility.Collapsed;
            if (SectionSystem != null) SectionSystem.Visibility = key == "system" ? Visibility.Visible : Visibility.Collapsed;
            if (SectionIntegrations != null) SectionIntegrations.Visibility = key == "integrations" ? Visibility.Visible : Visibility.Collapsed;

            if (ActiveCategoryHeading != null && ActiveCategorySubheading != null)
            {
                (ActiveCategoryHeading.Text, ActiveCategorySubheading.Text) = key switch
                {
                    "behavior" => ("Behavior & Content", "Manage updates, system tray behavior, and content filters."),
                    "system" => ("System & Cache", "Control hardware acceleration and clear unused local cache."),
                    "integrations" => ("Support & Runtime", "Manage Steamtools runtime, bug reports, and release notes."),
                    _ => ("Appearance & Language", "Customize theme accent colors and interface language.")
                };
            }

            SettingsContentScrollViewer?.ScrollToVerticalOffset(0);
        }

        private void BuildThemeSwatches()
        {
            if (ThemeSwatchesPanel == null)
                return;

            ThemeSwatchesPanel.Children.Clear();
            _themeSwatchBorders.Clear();
            _themeSwatchChecks.Clear();

            var lucideStyle = TryFindResource("LucideIconStyle") as Style;
            var checkGeom = TryFindResource("IconGeometry.Check") as System.Windows.Media.Geometry;

            for (int i = 0; i < ThemeSwatches.Length; i++)
            {
                int index = i;
                var entry = ThemeSwatches[i];
                var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(entry.HexColor);

                var checkBrush = (color.R * 0.299 + color.G * 0.587 + color.B * 0.114) > 155
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0A, 0x0B, 0x0E))
                    : System.Windows.Media.Brushes.White;
                var checkIcon = new ContentControl
                {
                    Width = 12,
                    Height = 12,
                    Foreground = checkBrush,
                    Visibility = Visibility.Collapsed
                };
                if (lucideStyle != null) checkIcon.Style = lucideStyle;
                if (checkGeom != null) checkIcon.Content = checkGeom;

                var swatchBorder = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    Background = new System.Windows.Media.SolidColorBrush(color),
                    BorderBrush = System.Windows.Media.Brushes.Transparent,
                    BorderThickness = new Thickness(2),
                    Margin = new Thickness(0, 0, 8, 6),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = entry.DisplayName,
                    Child = checkIcon
                };
                swatchBorder.MouseLeftButtonUp += (_, _) =>
                {
                    if (ThemeSelector != null && index >= 0 && index < ThemeSelector.Items.Count)
                        ThemeSelector.SelectedIndex = index;
                };

                _themeSwatchBorders.Add(swatchBorder);
                _themeSwatchChecks.Add(checkIcon);
                ThemeSwatchesPanel.Children.Add(swatchBorder);
            }
        }

        private void SyncThemeSwatchHighlight()
        {
            int selected = ThemeSelector?.SelectedIndex ?? 0;
            for (int i = 0; i < _themeSwatchBorders.Count; i++)
            {
                bool active = i == selected;
                _themeSwatchBorders[i].BorderBrush = active
                    ? System.Windows.Media.Brushes.White
                    : System.Windows.Media.Brushes.Transparent;
                _themeSwatchChecks[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void SettingsView_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized)
            {
                LoadSettings();
                RegisterTextElements();
                _isInitialized = true;
            }
            try
            {
                SettingsCurrentVersionBadge.Text = AppInfo.FormattedVersion;
                ChangelogModalVersionText.Text = AppInfo.FormattedVersion;
                ChangelogVersionCountText.Text = $"Full version history from v1.0.6 to {AppInfo.FormattedVersion}";
            }
            catch { }
            // Subscribe to language change event
            App.LanguageChanged += LanguageChanged_Handler;
        }

        private void SettingsView_Unloaded(object sender, RoutedEventArgs e)
        {
            // Unsubscribe from language change event to prevent memory leak
            App.LanguageChanged -= LanguageChanged_Handler;
        }

        private void SettingsContentScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange == 0 && e.HorizontalChange == 0)
                return;

            RefreshDropDownPlacement(ThemeSelector);
            RefreshDropDownPlacement(LangSelector);
        }

        private static void RefreshDropDownPlacement(ComboBox comboBox)
        {
            if (comboBox.Template.FindName("PART_Popup", comboBox) is not System.Windows.Controls.Primitives.Popup popup ||
                !popup.IsOpen)
            {
                return;
            }

            double verticalOffset = popup.VerticalOffset;
            popup.VerticalOffset = verticalOffset + 1;
            popup.VerticalOffset = verticalOffset;
        }

        private void LanguageChanged_Handler(object? sender, EventArgs e)
        {
            RefreshLanguageUI();
        }

        private void RegisterTextElements()
        {
            try
            {
                Logger.Log("[SettingsView] Starting RegisterTextElements");

                // Settings title
                LanguageHelper.RegisterTextBlock(SettingsTitle, "Settings.Title");

                // Performance section
                LanguageHelper.RegisterTextBlock(SettingsPerformanceTitle, "Settings.Performance");
                LanguageHelper.RegisterTextBlock(SettingsHardwareAccelLabel, "Settings.HardwareAccel");
                LanguageHelper.RegisterTextBlock(SettingsHardwareAccelDesc, "Settings.HardwareAccelDesc");

                // Auto-update section
                LanguageHelper.RegisterTextBlock(SettingsAutoUpdateTitle, "Settings.AutoUpdate");
                LanguageHelper.RegisterTextBlock(SettingsAutoUpdateLabel, "Settings.AutoUpdateLabel");
                LanguageHelper.RegisterTextBlock(SettingsAutoUpdateDesc, "Settings.AutoUpdateDesc");

                // System Tray section
                LanguageHelper.RegisterTextBlock(SettingsCloseToTrayLabel, "Settings.CloseToTrayLabel");
                LanguageHelper.RegisterTextBlock(SettingsCloseToTrayDesc, "Settings.CloseToTrayDesc");
                LanguageHelper.RegisterTextBlock(SettingsTrayNotificationLabel, "Settings.TrayNotificationLabel");
                LanguageHelper.RegisterTextBlock(SettingsTrayNotificationDesc, "Settings.TrayNotificationDesc");

                // Cache section
                LanguageHelper.RegisterTextBlock(SettingsCacheTitle, "Settings.Cache");
                LanguageHelper.RegisterTextBlock(SettingsCacheDesc, "Settings.CacheInfo");

                // Theme section
                LanguageHelper.RegisterTextBlock(SettingsThemeTitle, "Settings.Theme");
                LanguageHelper.RegisterTextBlock(SettingsThemeDesc, "Settings.ThemeDesc");

                // Language section
                LanguageHelper.RegisterTextBlock(SettingsLanguageTitle, "Settings.Language");
                LanguageHelper.RegisterTextBlock(SettingsLanguageDesc, "Settings.LanguageDesc");

                // Button texts
                if (ClearCacheButtonText != null)
                    LanguageHelper.RegisterTextBlock(ClearCacheButtonText, "Settings.ClearCache");

                // Steamtools section
                LanguageHelper.RegisterTextBlock(SettingsSteamtoolsTitle, "Settings.SteamtoolsTitle");
                LanguageHelper.RegisterTextBlock(SteamtoolsActionButtonText, "Settings.SteamtoolsAction");

                // Allow 18+ Content section
                LanguageHelper.RegisterTextBlock(SettingsAllow18PlusTitle, "Settings.Allow18Plus");
                LanguageHelper.RegisterTextBlock(SettingsAllow18PlusLabel, "Settings.Allow18PlusLabel");
                LanguageHelper.RegisterTextBlock(SettingsAllow18PlusDesc, "Settings.Allow18PlusDesc");

                Logger.Log("[SettingsView] All elements registered, calling RefreshLanguageUI");

                // Apply current language
                RefreshLanguageUI();
            }
            catch (Exception ex)
            {
                Logger.Log($"Error registering text elements: {ex.Message}");
            }
        }

        private void LoadSettings()
        {
            try
            {
                // Load cache size
                UpdateCacheSize();

                // Load hardware acceleration setting
                LoadHardwareAccelerationSetting();

                // Load auto-update setting
                LoadAutoUpdateSetting();

                // Load close to tray setting
                LoadCloseToTraySetting();

                // Load tray notification setting
                LoadTrayNotificationSetting();

                // Load 18+ content setting
                LoadAllow18PlusSetting();

                // Load theme preference
                LoadThemePreference();

                // Load language preference
                LoadLanguagePreference();

                // Check steamtools install status
                Task.Run(() =>
                {
                    try
                    {
                        var installed = CheckSteamtoolsInstalled();

                        // Prefer the newest known version because DLL metadata may lag behind the release tag.
                        try
                        {
                            _steamtoolsInstalledVersion = GetBestKnownSteamtoolsVersion();
                            if (!string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion))
                            {
                                SaveSteamtoolsInstalledVersion(_steamtoolsInstalledVersion);
                            }
                            Logger.Log($"[Steamtools] Resolved installed version: {_steamtoolsInstalledVersion}");
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[Steamtools] Error detecting installed version: {ex.Message}");
                        }

                        Dispatcher.Invoke(() => UpdateSteamtoolsUi(installed));

                        // After checking installation, also check for updates on GitHub
                        Dispatcher.Invoke(async () => await CheckSteamtoolsUpdateAvailabilityAsync());
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[Steamtools] Error checking install status: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to load settings: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CheckSteamtoolsInstalled()
        {
            bool detected = DetectSteamtoolsInstalledStatic();
            if (!detected)
                _isSteamtoolsInstalled = false;
            return detected;
        }

        internal static bool DetectSteamtoolsInstalledStatic()
        {
            bool installed = UnlockerRegistryHelper.IsOpenSteamToolInstalled();
            Logger.Log(installed ? "[Steamtools] Detected via files in Steam directory" : "[Steamtools] Not installed");
            return installed;
        }

        private async Task CheckSteamtoolsUpdateAvailabilityAsync()
        {
            try
            {
                var client = SharedHttpClient.Instance;
                const string latestReleaseApi = "https://api.github.com/repos/madoiscool/BetterSteamTools/releases/latest";
                using var request = new HttpRequestMessage(HttpMethod.Get, latestReleaseApi);
                request.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");

                using var response = await client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Logger.Log($"[Steamtools] GitHub release check failed: {response.StatusCode}");
                    return;
                }

                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var tagName = doc.RootElement.GetProperty("tag_name").GetString();
                var htmlUrl = doc.RootElement.GetProperty("html_url").GetString();

                if (!string.IsNullOrWhiteSpace(tagName))
                {
                    _steamtoolsLatestVersion = tagName?.Trim();
                    _steamtoolsLatestReleaseHtmlUrl = htmlUrl;
                    _steamtoolsUpdateAvailable = _isSteamtoolsInstalled &&
                        (string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion) ||
                         SteamtoolsVersionHelper.IsLess(_steamtoolsInstalledVersion, _steamtoolsLatestVersion));

                    Logger.Log($"[Steamtools] Installed version: {_steamtoolsInstalledVersion}");
                    Logger.Log($"[Steamtools] Latest release version: {_steamtoolsLatestVersion}");
                    Logger.Log($"[Steamtools] Update available: {_steamtoolsUpdateAvailable}");

                    Dispatcher.Invoke(() => UpdateSteamtoolsUi(_isSteamtoolsInstalled));
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Failed to check updates: {ex.Message}");
            }
        }

        private static string? GetInstalledSteamtoolsVersion()
        {
            try
            {
                string? steamPath = null;
                using (var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (regKey != null)
                    {
                        var steamPathValue = regKey.GetValue("SteamPath");
                        if (steamPathValue != null)
                            steamPath = steamPathValue.ToString();
                    }
                }

                if (string.IsNullOrWhiteSpace(steamPath))
                    return null;

                string openSteamToolPath = Path.Combine(steamPath, "OpenSteamTool.dll");
                if (!File.Exists(openSteamToolPath))
                    return null;

                try
                {
                    var ver = FileVersionInfo.GetVersionInfo(openSteamToolPath);
                    var version = ver.ProductVersion ?? ver.FileVersion;
                    if (string.IsNullOrWhiteSpace(version))
                    {
                        try
                        {
                            var assemblyName = AssemblyName.GetAssemblyName(openSteamToolPath);
                            version = assemblyName?.Version?.ToString();
                        }
                        catch (Exception assemblyEx)
                        {
                            Logger.Log($"[Steamtools] Failed to read assembly version fallback: {assemblyEx.Message}");
                        }
                    }

                    if (string.IsNullOrWhiteSpace(version))
                        return null;

                    return version;
                }
                catch (Exception ex)
                {
                    Logger.Log($"[Steamtools] Failed to read DLL version: {ex.Message}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Error getting installed version: {ex.Message}");
                return null;
            }
        }

        private static string? LoadSavedSteamtoolsInstalledVersion()
        {
            try
            {
                var filePath = GetSteamtoolsVersionFilePath();
                if (File.Exists(filePath))
                {
                    var version = File.ReadAllText(filePath).Trim();
                    return string.IsNullOrWhiteSpace(version) ? null : version;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Failed to load saved installed version: {ex.Message}");
            }

            return null;
        }

        internal static void SaveSteamtoolsInstalledVersionStatic(string? version) => SaveSteamtoolsInstalledVersion(version);

        private static void SaveSteamtoolsInstalledVersion(string? version)
        {
            try
            {
                var filePath = GetSteamtoolsVersionFilePath();
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

                if (string.IsNullOrWhiteSpace(version))
                {
                    if (File.Exists(filePath))
                        File.Delete(filePath);
                }
                else
                {
                    File.WriteAllText(filePath, version.Trim());
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Failed to save installed version: {ex.Message}");
            }
        }

        private static string GetSteamtoolsVersionFilePath()
        {
            var appDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamPluginManager");
            return Path.Combine(appDataPath, "steamtools_installed_version.txt");
        }

        internal static string? GetBestKnownSteamtoolsVersionStatic() => GetBestKnownSteamtoolsVersion();

        private static string? GetBestKnownSteamtoolsVersion()
        {
            string? detectedVersion = GetInstalledSteamtoolsVersion();
            string? savedVersion = LoadSavedSteamtoolsInstalledVersion();

            if (string.IsNullOrWhiteSpace(detectedVersion))
                return savedVersion;
            if (string.IsNullOrWhiteSpace(savedVersion))
                return detectedVersion;

            return SteamtoolsVersionHelper.IsLess(detectedVersion, savedVersion)
                ? savedVersion
                : detectedVersion;
        }

        private void UpdateSteamtoolsUi(bool installed)
        {
            try
            {
                _isSteamtoolsInstalled = installed;
                if (installed)
                {
                    // Show installed version if available
                    if (string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion))
                    {
                        _steamtoolsInstalledVersion = GetInstalledSteamtoolsVersion();
                        if (!string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion))
                        {
                            SaveSteamtoolsInstalledVersion(_steamtoolsInstalledVersion);
                            Logger.Log($"[Steamtools] Loaded installed version during UI refresh: {_steamtoolsInstalledVersion}");
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion))
                    {
                        var displayVer = _steamtoolsInstalledVersion!.Trim();
                        displayVer = displayVer.TrimStart('v', 'V').Trim();
                        displayVer = $"v{displayVer}";
                        SteamtoolsStatusText.Text = $"Installed ( {displayVer} )";
                    }
                    else
                    {
                        SteamtoolsStatusText.Text = "Installed";
                    }
                    SteamtoolsActionButtonText.Text = "UNINSTALL";
                    var delIcon = TryFindResource("IconGeometry.Trash");
                    if (delIcon != null)
                        SteamtoolsActionButton.Tag = delIcon;

                    // If installed and update available, show Update button
                    if (_steamtoolsUpdateAvailable)
                    {
                        SteamtoolsUpdateButton.Visibility = Visibility.Visible;
                        SteamtoolsUpdateButtonText.Text = $"UPDATE ({_steamtoolsLatestVersion})";
                    }
                    else
                    {
                        SteamtoolsUpdateButton.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    SteamtoolsStatusText.Text = "Not installed";
                    SteamtoolsActionButtonText.Text = "INSTALL";
                    var plusIcon = TryFindResource("IconGeometry.PlusStroke");
                    if (plusIcon != null)
                        SteamtoolsActionButton.Tag = plusIcon;

                    // Hide update button when not installed
                    SteamtoolsUpdateButton.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Failed to update UI: {ex.Message}");
            }
        }

        private void RefreshSteamtoolsStatusAfterInstall(
            bool installed,
            string? releaseTag,
            bool installationSucceeded,
            string operation)
        {
            _isSteamtoolsInstalled = installed;
            if (installed)
            {
                if (installationSucceeded && !string.IsNullOrWhiteSpace(releaseTag))
                {
                    _steamtoolsInstalledVersion = releaseTag.Trim();
                    _steamtoolsLatestVersion = releaseTag.Trim();
                }
                else
                {
                    string? bestKnownVersion = GetBestKnownSteamtoolsVersion();
                    if (!string.IsNullOrWhiteSpace(bestKnownVersion))
                        _steamtoolsInstalledVersion = bestKnownVersion;
                }

                SaveSteamtoolsInstalledVersion(_steamtoolsInstalledVersion);
                Logger.Log($"[Steamtools] Saved installed version after {operation}: {_steamtoolsInstalledVersion}");
            }

            _steamtoolsUpdateAvailable = installed &&
                (string.IsNullOrWhiteSpace(_steamtoolsInstalledVersion) ||
                 SteamtoolsVersionHelper.IsLess(_steamtoolsInstalledVersion, _steamtoolsLatestVersion));
            UpdateSteamtoolsUi(installed);
        }

        private async void SteamtoolsActionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isSteamtoolsInstalled)
                {
                    // Uninstall: restore Steam to original state
                    var dlg = new StyledMessageDialog("⚠️ Uninstall Steamtools", "Uninstall Steamtools?\n\nThis will remove the modification and restore Steam to original state.\n\nIf Steam is currently running, it will be stopped first.", showCancel: true);
                    dlg.Owner = Window.GetWindow(this);
                    dlg.PrimaryButton.Content = "UNINSTALL";
                    dlg.SecondaryButton.Content = "CANCEL";
                    var res = dlg.ShowDialog();
                    if (res == true)
                    {
                        string? steamPathForRestart = null;
                        bool uninstallCompleted = false;
                        try
                        {
                            _overlayWindow = new SteamtoolsOverlayWindow();
                            _overlayWindow.Owner = Window.GetWindow(this);
                            _overlayWindow.SetTitle("Uninstalling Steamtools...");
                            _overlayWindow.SetStatus("Starting...");

                            // Disable owner window and show overlay non-modally to allow async operations
                            var ownerWindow = Window.GetWindow(this);
                            if (ownerWindow != null) ownerWindow.IsEnabled = false;
                            _overlayWindow.Show();
                            _overlayWindow.Closed += (s, ev) =>
                            {
                                if (ownerWindow != null) ownerWindow.IsEnabled = true;
                            };

                            // Get Steam path from registry
                            string? steamPath = null;
                            try
                            {
                                using (var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                                {
                                    if (regKey != null)
                                    {
                                        var steamPathValue = regKey.GetValue("SteamPath");
                                        if (steamPathValue != null)
                                            steamPath = steamPathValue.ToString();
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Logger.Log($"[Steamtools] Failed to read Steam path from registry: {ex.Message}");
                            }
                            steamPathForRestart = steamPath;

                            // Stop Steam process only if running
                            try
                            {
                                _overlayWindow?.SetStepInProgress(1);
                                _overlayWindow?.SetStatus("Checking Steam process...");
                                bool wasRunning = await StopSteamIfRunningAsync();
                                _overlayWindow?.SetStepComplete(1);
                                _overlayWindow?.SetStatus(wasRunning ? "Steam stopped" : "Steam is not running");
                            }
                            catch (Exception ex)
                            {
                                Logger.Log($"[Steamtools] Error stopping Steam: {ex.Message}");
                                _overlayWindow?.SetStatus("Failed to stop Steam (continuing)");
                            }

                            if (string.IsNullOrWhiteSpace(steamPath))
                                throw new InvalidOperationException("Steam install path was not found.");

                            _overlayWindow?.SetStepInProgress(2);
                            _overlayWindow?.SetStatus("Restoring Steam files...");
                            bool restoredManifest = OpenSteamToolDeploymentService.RestoreOriginalState(steamPath);
                            bool cleanedRemnants = OpenSteamToolDeploymentService.CleanupResidualArtifacts(steamPath);
                            if (!restoredManifest && !cleanedRemnants)
                            {
                                throw new InvalidOperationException(
                                    "No OpenSteamTools deployment record was found. To protect existing Steam files, no untracked files were removed.");
                            }
                            uninstallCompleted = true;
                            _overlayWindow?.SetStepComplete(2);
                            _overlayWindow?.SetStatus("Steam files restored");

                            // Remove registry entries
                            try
                            {
                                _overlayWindow?.SetStepInProgress(3);
                                _overlayWindow?.SetStatus("Cleaning registry...");

                                // Remove entire Steamtools registry key
                                try
                                {
                                    Registry.CurrentUser.DeleteSubKey(@"Software\Valve\Steamtools", false);
                                    Logger.Log("[Steamtools] Removed entire Steamtools registry key");
                                    _overlayWindow?.SetStepComplete(3);
                                    _overlayWindow?.SetStatus("Registry cleaned");
                                }
                                catch
                                {
                                    // If key doesn't exist, just remove iscdkey property if it exists
                                    using (var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steamtools", true))
                                    {
                                        if (regKey != null)
                                        {
                                            regKey.DeleteValue("iscdkey", false);
                                            regKey.DeleteValue("ActivateUnlockMode", false);
                                            regKey.DeleteValue("AlwaysStayUnlocked", false);
                                            regKey.DeleteValue("notUnlockDepot", false);
                                            Logger.Log("[Steamtools] Removed Steamtools registry properties");
                                            _overlayWindow?.SetStepComplete(3);
                                            _overlayWindow?.SetStatus("Registry properties removed");
                                        }
                                        else
                                        {
                                            _overlayWindow?.SetStepComplete(3);
                                            _overlayWindow?.SetStatus("No Steamtools registry found");
                                        }
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Logger.Log($"[Steamtools] Failed to clean registry: {ex.Message}");
                                _overlayWindow?.SetStatus("Failed to clean registry (continuing)");
                            }

                            _overlayWindow?.SetStepComplete(4);
                            _overlayWindow?.SetStatus("Uninstall complete");

                            // show result in overlay and auto-hide
                            _overlayWindow?.ShowResult("Steamtools uninstalled. Steam has been restored to original state.", true);
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[Steamtools] Uninstall error: {ex.Message}");
                            SteamtoolsOverlayGrid.Visibility = Visibility.Collapsed;
                            var errorMsg = new StyledMessageDialog("❌ Error", $"Uninstall error: {ex.Message}");
                            errorMsg.Owner = Window.GetWindow(this);
                            errorMsg.ShowDialog();
                        }
                        finally
                        {
                            // Refresh status
                            if (uninstallCompleted)
                            {
                                SaveSteamtoolsInstalledVersion(null);
                                _steamtoolsInstalledVersion = null;
                                _isSteamtoolsInstalled = false;
                                Logger.Log("[Steamtools] Cleared saved installed version after uninstall");
                                UpdateSteamtoolsUi(false);
                            }
                            else
                            {
                                UpdateSteamtoolsUi(CheckSteamtoolsInstalled());
                            }
                        }
                    }
                }
                else
                {
                    // Install flow: set registry, download and deploy the full GitHub release, then restart Steam.
                    string? releaseTag = null;
                    bool installationSucceeded = false;
                    try
                    {
                        _overlayWindow = new SteamtoolsOverlayWindow();
                        _overlayWindow.Owner = Window.GetWindow(this);
                        _overlayWindow.SetTitle("Installing Steamtools...");
                        _overlayWindow.SetStatus("Initializing...");
                        _overlayWindow.ResetSteps();
                        _overlayWindow.SetStepText(1, "Adding registry...");
                        _overlayWindow.SetStepText(2, "Downloading latest release...");
                        _overlayWindow.SetStepText(3, "Extracting release...");
                        _overlayWindow.SetStepText(4, "Copying release files...");
                        _overlayWindow.SetStepText(5, "Preparing config\\lua...");
                        _overlayWindow.SetStepText(6, "Restarting Steam...");

                        // Disable owner window and show overlay non-modally to allow async operations
                        var ownerWindow = Window.GetWindow(this);
                        if (ownerWindow != null) ownerWindow.IsEnabled = false;
                        _overlayWindow.Show();
                        _overlayWindow.Closed += (s, ev) =>
                        {
                            if (ownerWindow != null) ownerWindow.IsEnabled = true;
                        };

                        string? steamPath = null;
                        try
                        {
                            using (var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                            {
                                if (regKey != null)
                                {
                                    var steamPathValue = regKey.GetValue("SteamPath");
                                    if (steamPathValue != null)
                                        steamPath = steamPathValue.ToString();
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[Steamtools] Failed to read Steam path from registry: {ex.Message}");
                            throw;
                        }

                        if (string.IsNullOrWhiteSpace(steamPath))
                        {
                            throw new InvalidOperationException("Steam install path not found in HKCU\\Software\\Valve\\Steam.");
                        }

                        _overlayWindow?.SetStepInProgress(1);
                        _overlayWindow?.SetStatus("Adding Steamtools registry...");
                        using (var regKey = Registry.CurrentUser.CreateSubKey(@"Software\Valve\Steamtools"))
                        {
                            regKey?.SetValue("iscdkey", "true", RegistryValueKind.String);
                        }
                        _overlayWindow?.SetStepComplete(1);
                        Logger.Log("[Steamtools] Added HKCU\\Software\\Valve\\Steamtools\\iscdkey=true");

                        var client = SharedHttpClient.Instance;
                        const string latestReleaseApi = "https://api.github.com/repos/madoiscool/BetterSteamTools/releases/latest";

                        _overlayWindow?.SetStepInProgress(2);
                        _overlayWindow?.SetStatus("Downloading latest release...");
                        using var request = new HttpRequestMessage(HttpMethod.Get, latestReleaseApi);
                        request.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
                        request.Headers.Accept.ParseAdd("application/vnd.github+json");

                        using var releaseResponse = await client.SendAsync(request);
                        releaseResponse.EnsureSuccessStatusCode();

                        var releaseJson = await releaseResponse.Content.ReadAsStringAsync();
                        using var releaseDoc = JsonDocument.Parse(releaseJson);

                        try { releaseTag = releaseDoc.RootElement.GetProperty("tag_name").GetString(); } catch { }

                        string? assetUrl = null;
                        string? assetName = null;
                        foreach (var asset in releaseDoc.RootElement.GetProperty("assets").EnumerateArray())
                        {
                            var currentName = asset.GetProperty("name").GetString();
                            if (!string.IsNullOrWhiteSpace(currentName) &&
                                currentName.Contains("Release", StringComparison.OrdinalIgnoreCase) &&
                                currentName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            {
                                assetUrl = asset.GetProperty("browser_download_url").GetString();
                                assetName = currentName;
                                break;
                            }
                        }

                        if (string.IsNullOrWhiteSpace(assetUrl) || string.IsNullOrWhiteSpace(assetName))
                        {
                            throw new InvalidOperationException("No matching ZIP release asset found on GitHub.");
                        }

                        string tempZipPath = Path.Combine(Path.GetTempPath(), $"OpenSteamTool_{Guid.NewGuid():N}.zip");
                        string extractDir = Path.Combine(Path.GetTempPath(), $"OpenSteamTool_{Guid.NewGuid():N}");

                        try
                        {
                            _overlayWindow?.SetStatus($"Downloading {assetName}...");
                            using var downloadResponse = await client.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead);
                            downloadResponse.EnsureSuccessStatusCode();

                            using (var remoteStream = await downloadResponse.Content.ReadAsStreamAsync())
                            using (var localStream = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                await remoteStream.CopyToAsync(localStream);
                            }

                            _overlayWindow?.SetStepComplete(2);
                            _overlayWindow?.SetStepInProgress(3);
                            _overlayWindow?.SetStatus("Extracting release...");
                            Directory.CreateDirectory(extractDir);
                            ZipFile.ExtractToDirectory(tempZipPath, extractDir);

                            _overlayWindow?.SetStepComplete(3);
                            _overlayWindow?.SetStatus("Checking Steam process...");
                            if (await StopSteamIfRunningAsync())
                                _overlayWindow?.SetStatus("Steam stopped");

                            _overlayWindow?.SetStepInProgress(4);
                            _overlayWindow?.SetStatus("Copying all release files...");
                            OpenSteamToolDeploymentService.Deploy(
                                steamPath,
                                extractDir,
                                Path.Combine(steamPath, "config", "stplug-in"),
                                Path.Combine("config", "lua"),
                                synchronizeSupplementalFiles: true);

                            _overlayWindow?.SetStepComplete(4);
                            _overlayWindow?.SetStepInProgress(5);
                            _overlayWindow?.SetStatus("OpenSteamTools files installed.");

                            _overlayWindow?.SetStepComplete(5);
                            _overlayWindow?.SetStepComplete(6);
                            _overlayWindow?.ShowResult("Steamtools installed successfully!", true);
                            installationSucceeded = true;
                        }
                        finally
                        {
                            if (File.Exists(tempZipPath))
                                File.Delete(tempZipPath);
                            if (Directory.Exists(extractDir))
                                Directory.Delete(extractDir, true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[Steamtools] Failed to install Steamtools: {ex.Message}");
                        _overlayWindow?.ShowResult($"Failed to install Steamtools: {ex.Message}", false);
                    }
                    finally
                    {
                        var installed = CheckSteamtoolsInstalled();
                        RefreshSteamtoolsStatusAfterInstall(
                            installed,
                            releaseTag,
                            installationSucceeded,
                            "install");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Action button error: {ex.Message}");
            }
        }

        private Task<bool> StopSteamIfRunningAsync() => StopSteamIfRunningStaticAsync();

        internal static Task<bool> StopSteamIfRunningStaticAsync()
        {
            return Task.Run(async () =>
            {
                var processNames = new[] { "steam", "steamwebhelper", "steamerrorreporter", "GameOverlayUI" };
                var killedProcs = new List<Process>();
                bool stoppedAny = false;

                foreach (string procName in processNames)
                {
                    foreach (var proc in Process.GetProcessesByName(procName))
                    {
                        stoppedAny = true;
                        try
                        {
                            if (!proc.HasExited)
                            {
                                try { proc.Kill(entireProcessTree: true); }
                                catch { proc.Kill(); }
                                killedProcs.Add(proc);
                                continue;
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[Steamtools] Failed to stop existing {procName} process: {ex.Message}");
                        }
                        proc.Dispose();
                    }
                }

                if (killedProcs.Count > 0)
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 3500)
                    {
                        bool anyAlive = false;
                        foreach (var proc in killedProcs)
                        {
                            try
                            {
                                if (!proc.HasExited)
                                {
                                    anyAlive = true;
                                    break;
                                }
                            }
                            catch { }
                        }

                        if (!anyAlive)
                            break;

                        await Task.Delay(100).ConfigureAwait(false);
                    }

                    foreach (var proc in killedProcs)
                        proc.Dispose();
                }

                if (stoppedAny)
                {
                    string? steamPath = null;
                    try
                    {
                        using var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                        steamPath = regKey?.GetValue("SteamPath")?.ToString();
                    }
                    catch { }

                    await WaitForSteamFilesUnlockedAsync(steamPath).ConfigureAwait(false);
                }

                return stoppedAny;
            });
        }

        private static async Task WaitForSteamFilesUnlockedAsync(string? steamPath)
        {
            if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
            {
                await Task.Delay(1000);
                return;
            }

            string normalized = Path.GetFullPath(steamPath);
            var candidateDlls = new[] { "dwmapi.dll", "OpenSteamTool.dll", "OpenSteamTool.dll.bak", "xinput1_4.dll", "hid.dll" };
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000)
            {
                bool anyLocked = false;
                foreach (string fileName in candidateDlls)
                {
                    string filePath = Path.Combine(normalized, fileName);
                    if (!File.Exists(filePath))
                        continue;

                    try
                    {
                        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    }
                    catch (IOException)
                    {
                        anyLocked = true;
                        break;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        anyLocked = true;
                        break;
                    }
                }

                if (!anyLocked)
                {
                    await Task.Delay(250);
                    return;
                }

                await Task.Delay(250);
            }
        }

        private bool RestartSteamProcess(string? steamPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(steamPath))
                {
                    Logger.Log("[Steamtools] Steam path is empty, cannot restart Steam.");
                    return false;
                }

                string steamExe = Path.Combine(steamPath, "steam.exe");
                if (!File.Exists(steamExe))
                {
                    Logger.Log($"[Steamtools] Steam executable not found: {steamExe}");
                    return false;
                }

                foreach (var proc in Process.GetProcessesByName("steam"))
                {
                    try
                    {
                        proc.Kill();
                        proc.WaitForExit(5000);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[Steamtools] Failed to stop existing Steam process: {ex.Message}");
                    }
                }

                var startInfo = new ProcessStartInfo(steamExe)
                {
                    WorkingDirectory = steamPath,
                    UseShellExecute = true
                };

                Process.Start(startInfo);
                Logger.Log($"[Steamtools] Started Steam from {steamExe}");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Failed to restart Steam: {ex.Message}");
                try
                {
                    Process.Start(new ProcessStartInfo("steam://open/main") { UseShellExecute = true });
                    Logger.Log("[Steamtools] Fallback restart triggered via steam://open/main");
                    return true;
                }
                catch (Exception fallbackEx)
                {
                    Logger.Log($"[Steamtools] Fallback Steam restart failed: {fallbackEx.Message}");
                    return false;
                }
            }
        }

        private void LoadThemePreference()
        {
            try
            {
                if (ThemeSelector == null) return;

                // First detach any existing handler
                ThemeSelector.SelectionChanged -= ThemeSelector_SelectionChanged;

                // Get saved theme preference
                var savedTheme = ThemePreferences.GetSavedThemePreference();

                var themeNames = ThemePreferences.AvailableThemes;
                var selectedTheme = savedTheme ?? "Dark";
                var selectedIndex = Array.IndexOf(themeNames, selectedTheme);
                ThemeSelector.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
                SyncThemeSwatchHighlight();
                Logger.Log($"[LoadThemePreference] Set to {themeNames[ThemeSelector.SelectedIndex]} theme");

                // Re-attach event handler AFTER setting initial value
                ThemeSelector.SelectionChanged += ThemeSelector_SelectionChanged;
                Logger.Log($"[LoadThemePreference] Event handler re-attached");
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load theme preference: {ex.Message}");
            }
        }

        private void LoadLanguagePreference()
        {
            try
            {
                if (LangSelector == null) return;

                LangSelector.SelectionChanged -= LangSelector_SelectionChanged;
                LangSelector.SelectedIndex = 0; // English (default)
                LangSelector.SelectionChanged += LangSelector_SelectionChanged;
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load language preference: {ex.Message}");
            }
        }

        private void LangSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (LangSelector.SelectedIndex >= 0)
                {
                    ApplyLanguage("en");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Error in LangSelector_SelectionChanged: {ex.Message}");
            }
        }

        private void ThemeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                Logger.Log($"[ThemeSelector] Selection changed event fired");
                Logger.Log($"[ThemeSelector] SelectedIndex: {ThemeSelector.SelectedIndex}");

                if (ThemeSelector.SelectedIndex >= 0)
                {
                    var themeNames = ThemePreferences.AvailableThemes;
                    var themeName = themeNames[ThemeSelector.SelectedIndex];
                    SyncThemeSwatchHighlight();
                    Logger.Log($"[ThemeSelector] Selected theme: {themeName}");
                    ApplyTheme(themeName);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Error in ThemeSelector_SelectionChanged: {ex.Message}");
            }
        }

        private void ApplyLanguage(string languageCode)
        {
            try
            {
                var app = Application.Current;
                if (app == null) return;

                // Find and remove existing language resource
                ResourceDictionary? existingLangDict = null;
                foreach (var dict in app.Resources.MergedDictionaries)
                {
                    if (dict.Source?.OriginalString.Contains("Strings/") == true)
                    {
                        existingLangDict = dict;
                        break;
                    }
                }

                if (existingLangDict != null)
                {
                    app.Resources.MergedDictionaries.Remove(existingLangDict);
                }

                // Load and add English language resource
                string langFileName = "Strings/en.xaml";
                ResourceDictionary newDict = new ResourceDictionary { Source = new Uri(langFileName, UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(newDict);

                // Save language preference
                try
                {
                    string appDataPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SteamPluginManager"
                    );
                    Directory.CreateDirectory(appDataPath);
                    File.WriteAllText(Path.Combine(appDataPath, "language.txt"), "en");
                }
                catch (Exception ex)
                {
                    Logger.Log($"Failed to save language preference: {ex.Message}");
                }

                Logger.Log("Language changed to: English");

                // Raise event to notify all views about language change
                App.RaiseLanguageChanged();
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to apply language: {ex.Message}");
                ModernMessageBox.Show($"Failed to apply language: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyTheme(string themeName) => ApplyThemeByName(themeName);

        internal static void ApplyThemeByName(string themeName)
        {
            try
            {
                var app = Application.Current;
                if (app == null) return;

                Logger.Log($"[Theme Switch] Starting to apply theme: {themeName}");
                Logger.Log($"[Theme Switch] Current merged dictionaries count: {app.Resources.MergedDictionaries.Count}");

                // Find and remove existing theme resource
                ResourceDictionary? existingThemeDict = null;
                foreach (var dict in app.Resources.MergedDictionaries)
                {
                    Logger.Log($"[Theme Switch] Checking dict: {dict.Source?.OriginalString}");
                    if (dict.Source?.OriginalString.Contains("Themes/") == true)
                    {
                        existingThemeDict = dict;
                        Logger.Log($"[Theme Switch] Found existing theme dict: {dict.Source.OriginalString}");
                        break;
                    }
                }

                if (existingThemeDict != null)
                {
                    app.Resources.MergedDictionaries.Remove(existingThemeDict);
                    Logger.Log($"[Theme Switch] Removed old theme dict");
                }

                // Load and add new theme resource
                string themeFileName = $"Themes/{themeName}.xaml";
                Logger.Log($"[Theme Switch] Loading new theme file: {themeFileName}");

                ResourceDictionary newDict = new ResourceDictionary { Source = new Uri(themeFileName, UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(newDict);
                App.SetThemeIcon(themeName);
                App.RaiseThemeChanged();

                Logger.Log($"[Theme Switch] Added new theme dict. New count: {app.Resources.MergedDictionaries.Count}");

                // Save theme preference
                ThemePreferences.SaveThemePreference(themeName);
                Logger.Log($"[Theme Switch] Saved theme preference: {themeName}");

                Logger.Log($"Theme changed to: {themeName}");
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to apply theme: {ex.Message}");
                ModernMessageBox.Show($"Failed to apply theme: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadHardwareAccelerationSetting()
        {
            try
            {
                var savedPreference = HardwareAccelerationPreferences.GetSavedHardwareAccelerationPreference();
                // Default to true (enabled) if no preference is saved
                HardwareAccelerationCheckBox.IsChecked = savedPreference ?? true;

                // Add event handler after loading to prevent firing on initial load
                HardwareAccelerationCheckBox.Checked += HardwareAccelerationCheckBox_Changed;
                HardwareAccelerationCheckBox.Unchecked += HardwareAccelerationCheckBox_Changed;
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load hardware acceleration setting: {ex.Message}");
            }
        }

        private void LoadAutoUpdateSetting()
        {
            try
            {
                _isLoadingSettings = true;

                // Load saved auto-update preference from file
                string appDataPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamPluginManager"
                );
                string autoUpdateFile = Path.Combine(appDataPath, "autoupdate.txt");

                bool autoUpdateEnabled = true; // Default to true
                if (File.Exists(autoUpdateFile))
                {
                    string content = File.ReadAllText(autoUpdateFile).Trim().ToLower();
                    autoUpdateEnabled = (content == "true" || content == "1");
                }

                AutoUpdateCheckBox.IsChecked = autoUpdateEnabled;
                Logger.Log($"[LoadAutoUpdateSetting] Auto-update setting loaded: {autoUpdateEnabled}");

                _isLoadingSettings = false;
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load auto-update setting: {ex.Message}");
                AutoUpdateCheckBox.IsChecked = true; // Default to true on error
                _isLoadingSettings = false;
            }
        }

        private void HardwareAccelerationCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            try
            {
                bool isEnabled = HardwareAccelerationCheckBox.IsChecked ?? true;
                HardwareAccelerationPreferences.SaveHardwareAccelerationPreference(isEnabled);
                if (isEnabled)
                {
                    Services.Diagnostics.RenderStabilityPolicy.ClearFallbackFlag();
                }

                ModernMessageBox.Show(
                    "Hardware acceleration setting saved.\nPlease restart the application for changes to take effect.",
                    "Settings Saved",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to save hardware acceleration setting: {ex.Message}");
                ModernMessageBox.Show($"Failed to save setting: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void AutoUpdateCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            // Don't show message when initially loading settings
            if (_isLoadingSettings)
                return;

            try
            {
                bool isEnabled = AutoUpdateCheckBox.IsChecked ?? true;

                // Save auto-update preference to file
                string appDataPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamPluginManager"
                );
                Directory.CreateDirectory(appDataPath);

                string autoUpdateFile = Path.Combine(appDataPath, "autoupdate.txt");
                File.WriteAllText(autoUpdateFile, isEnabled.ToString());

                Logger.Log($"[AutoUpdateCheckBox_Changed] Auto-update setting saved: {isEnabled}");
                ModernMessageBox.Show(
                    isEnabled ? "Auto-update enabled. The app will check for updates automatically."
                              : "Auto-update disabled. You can still check for updates manually.",
                    "Settings Saved",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to save auto-update setting: {ex.Message}");
                ModernMessageBox.Show($"Failed to save setting: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadCloseToTraySetting()
        {
            try
            {
                _isLoadingSettings = true;
                bool isEnabled = SystemTrayPreferences.IsCloseToTrayEnabled();
                CloseToTrayCheckBox.IsChecked = isEnabled;
                Logger.Log($"[LoadCloseToTraySetting] Close to tray setting loaded: {isEnabled}");
                _isLoadingSettings = false;
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load close to tray setting: {ex.Message}");
                CloseToTrayCheckBox.IsChecked = true;
                _isLoadingSettings = false;
            }
        }

        private void CloseToTrayCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings)
                return;

            try
            {
                bool isEnabled = CloseToTrayCheckBox.IsChecked ?? true;
                SystemTrayPreferences.SaveCloseToTrayPreference(isEnabled);

                ModernMessageBox.Show(
                    isEnabled
                        ? "Minimize to System Tray enabled.\n\nClosing the window will minimize HZ Lua Manager to the system tray so it remains active in the background."
                        : "Minimize to System Tray disabled.\n\nClosing the window will completely exit HZ Lua Manager.",
                    "Settings Saved",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );

                Logger.Log($"[CloseToTrayCheckBox_Changed] Close to tray changed to: {isEnabled}");
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to save close to tray setting: {ex.Message}");
                ModernMessageBox.Show($"Failed to save setting: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadTrayNotificationSetting()
        {
            try
            {
                _isLoadingSettings = true;
                bool isEnabled = SystemTrayPreferences.IsTrayChatNotificationEnabled();
                TrayNotificationCheckBox.IsChecked = isEnabled;
                Logger.Log($"[LoadTrayNotificationSetting] Tray notification setting loaded: {isEnabled}");
                _isLoadingSettings = false;
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load tray notification setting: {ex.Message}");
                TrayNotificationCheckBox.IsChecked = true;
                _isLoadingSettings = false;
            }
        }

        private void TrayNotificationCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings)
                return;

            try
            {
                bool isEnabled = TrayNotificationCheckBox.IsChecked ?? true;
                SystemTrayPreferences.SaveTrayChatNotificationPreference(isEnabled);

                ModernMessageBox.Show(
                    isEnabled
                        ? "Chat notifications in system tray enabled.\n\nYou will receive desktop notifications when mentioned or replied to in chat while minimized to tray."
                        : "Chat notifications in system tray disabled.\n\nDesktop notifications for chat will not be shown while minimized to tray.",
                    "Settings Saved",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );

                Logger.Log($"[TrayNotificationCheckBox_Changed] Tray notification changed to: {isEnabled}");
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to save tray notification setting: {ex.Message}");
                ModernMessageBox.Show($"Failed to save setting: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateCacheSize()
        {
            try
            {
                // Gunakan path yang sama dengan CacheManager (AppData/Local)
                string cacheDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamPluginManager",
                    "Cache"
                );

                long totalBytes = 0;
                if (Directory.Exists(cacheDir))
                {
                    var dir = new DirectoryInfo(cacheDir);
                    foreach (var file in dir.GetFiles("*", System.IO.SearchOption.AllDirectories))
                    {
                        try
                        {
                            totalBytes += file.Length;
                        }
                        catch { }
                    }
                }

                // Format cache size
                string sizeText = FormatBytes(totalBytes);
                CacheSizeText.Text = $"{sizeText} of Cache";
            }
            catch (Exception)
            {
                CacheSizeText.Text = "Unable to determine cache size";
            }
        }

        internal static string FormatByteSize(long bytes) => FormatBytes(bytes);

        private static string FormatBytes(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.##} {sizes[order]}";
        }

        private void ClearCacheButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = ModernMessageBox.Show(
                    "Clear unused/expired cache?\nThis will remove cached game data that is expired (365+ days old) or incomplete.\nValid cached items will be preserved.",
                    "Clear Cache",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question
                );

                if (result == MessageBoxResult.Yes)
                {
                    // Use CacheManager.ClearCache() to handle cache clearing properly
                    CacheManager.ClearCache();

                    // Show result
                    int cacheSize = CacheManager.GetCacheSize();
                    ModernMessageBox.Show(
                        $"Cache cleared successfully.\nRemaining cache items: {cacheSize}",
                        "Cache Cleared",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information
                    );
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Error clearing cache: {ex.Message}");
                ModernMessageBox.Show(
                    $"Error clearing cache: {ex.Message}",
                    "Cache Clear Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error
                );
            }
        }

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToDashboard();
        }

        private async Task PerformSteamtoolsInstallAsync(string title, bool copyStplugInToLua)
        {
            string? releaseTag = null;
            bool installationSucceeded = false;
            try
            {
                _overlayWindow = new SteamtoolsOverlayWindow();
                _overlayWindow.Owner = Window.GetWindow(this);
                _overlayWindow.SetTitle(title);
                _overlayWindow.SetStatus("Initializing...");
                _overlayWindow.ResetSteps();
                _overlayWindow.SetStepText(1, "Adding registry...");
                _overlayWindow.SetStepText(2, "Downloading latest release...");
                _overlayWindow.SetStepText(3, "Extracting release...");
                _overlayWindow.SetStepText(4, "Copying release files...");
                _overlayWindow.SetStepText(5, "Preparing config\\lua...");
                _overlayWindow.SetStepText(6, "Restarting Steam...");

                var ownerWindow = Window.GetWindow(this);
                if (ownerWindow != null) ownerWindow.IsEnabled = false;
                _overlayWindow.Show();
                _overlayWindow.Closed += (s, ev) =>
                {
                    if (ownerWindow != null) ownerWindow.IsEnabled = true;
                };

                string? steamPath = null;
                try
                {
                    using (var regKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    {
                        if (regKey != null)
                        {
                            var steamPathValue = regKey.GetValue("SteamPath");
                            if (steamPathValue != null)
                                steamPath = steamPathValue.ToString();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[Steamtools] Failed to read Steam path from registry: {ex.Message}");
                    throw;
                }

                if (string.IsNullOrWhiteSpace(steamPath))
                {
                    throw new InvalidOperationException("Steam install path not found in HKCU\\Software\\Valve\\Steam.");
                }

                _overlayWindow?.SetStepInProgress(1);
                _overlayWindow?.SetStatus("Adding Steamtools registry...");
                using (var regKey = Registry.CurrentUser.CreateSubKey(@"Software\Valve\Steamtools"))
                {
                    regKey?.SetValue("iscdkey", "true", RegistryValueKind.String);
                }
                _overlayWindow?.SetStepComplete(1);
                Logger.Log("[Steamtools] Added HKCU\\Software\\Valve\\Steamtools\\iscdkey=true");

                var client = SharedHttpClient.Instance;
                const string latestReleaseApi = "https://api.github.com/repos/madoiscool/BetterSteamTools/releases/latest";

                _overlayWindow?.SetStepInProgress(2);
                _overlayWindow?.SetStatus("Downloading latest release...");
                using var request = new HttpRequestMessage(HttpMethod.Get, latestReleaseApi);
                request.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");

                using var releaseResponse = await client.SendAsync(request);
                releaseResponse.EnsureSuccessStatusCode();

                var releaseJson = await releaseResponse.Content.ReadAsStringAsync();
                using var releaseDoc = JsonDocument.Parse(releaseJson);
                try { releaseTag = releaseDoc.RootElement.GetProperty("tag_name").GetString(); } catch { }

                string? assetUrl = null;
                string? assetName = null;
                foreach (var asset in releaseDoc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    var currentName = asset.GetProperty("name").GetString();
                    if (!string.IsNullOrWhiteSpace(currentName) &&
                        currentName.Contains("Release", StringComparison.OrdinalIgnoreCase) &&
                        currentName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = asset.GetProperty("browser_download_url").GetString();
                        assetName = currentName;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(assetUrl) || string.IsNullOrWhiteSpace(assetName))
                {
                    throw new InvalidOperationException("No matching ZIP release asset found on GitHub.");
                }

                string tempZipPath = Path.Combine(Path.GetTempPath(), $"OpenSteamTool_{Guid.NewGuid():N}.zip");
                string extractDir = Path.Combine(Path.GetTempPath(), $"OpenSteamTool_{Guid.NewGuid():N}");

                try
                {
                    _overlayWindow?.SetStatus($"Downloading {assetName}...");
                    using var downloadResponse = await client.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead);
                    downloadResponse.EnsureSuccessStatusCode();

                    using (var remoteStream = await downloadResponse.Content.ReadAsStreamAsync())
                    using (var localStream = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await remoteStream.CopyToAsync(localStream);
                    }

                    _overlayWindow?.SetStepComplete(2);
                    _overlayWindow?.SetStepInProgress(3);
                    _overlayWindow?.SetStatus("Extracting release...");
                    Directory.CreateDirectory(extractDir);
                    ZipFile.ExtractToDirectory(tempZipPath, extractDir);

                    _overlayWindow?.SetStepComplete(3);
                    _overlayWindow?.SetStatus("Checking Steam process...");
                    if (await StopSteamIfRunningAsync())
                        _overlayWindow?.SetStatus("Steam stopped");

                    _overlayWindow?.SetStepInProgress(4);
                    _overlayWindow?.SetStatus("Copying all release files...");
                    OpenSteamToolDeploymentService.Deploy(
                        steamPath,
                        extractDir,
                        copyStplugInToLua ? Path.Combine(steamPath, "config", "stplug-in") : null,
                        Path.Combine("config", "lua"),
                        synchronizeSupplementalFiles: copyStplugInToLua);

                    _overlayWindow?.SetStepComplete(4);
                    _overlayWindow?.SetStepInProgress(5);
                    _overlayWindow?.SetStatus("OpenSteamTools files synchronized.");

                    _overlayWindow?.SetStepComplete(5);
                    _overlayWindow?.SetStepComplete(6);
                    _overlayWindow?.ShowResult(copyStplugInToLua ? "Steamtools installed successfully!" : "Steamtools updated successfully!", true);
                    installationSucceeded = true;
                }
                finally
                {
                    if (File.Exists(tempZipPath))
                        File.Delete(tempZipPath);
                    if (Directory.Exists(extractDir))
                        Directory.Delete(extractDir, true);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Install/update flow failed: {ex.Message}");
                _overlayWindow?.ShowResult($"Failed to {(copyStplugInToLua ? "install" : "update")} Steamtools: {ex.Message}", false);
            }
            finally
            {
                var installed = CheckSteamtoolsInstalled();
                RefreshSteamtoolsStatusAfterInstall(
                    installed,
                    releaseTag,
                    installationSucceeded,
                    copyStplugInToLua ? "install" : "update");
            }
        }

        private async void SteamtoolsUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await PerformSteamtoolsInstallAsync("Updating Steamtools...", copyStplugInToLua: false);
            }
            catch (Exception ex)
            {
                Logger.Log($"[Steamtools] Update button error: {ex.Message}");
            }
        }

        private void SettingsView_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape)
                return;

            if (ChangelogModalOverlay.Visibility == Visibility.Visible)
            {
                ChangelogModalOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
            else if (BugReportPopupOverlay.Visibility == Visibility.Visible)
            {
                HideBugReportPopup();
                e.Handled = true;
            }
        }

        private void ShowBugReportPopup_Click(object sender, RoutedEventArgs e)
        {
            BugReportValidationText.Visibility = Visibility.Collapsed;
            BugReportTitleTextBox.Clear();
            BugReportDescriptionTextBox.Clear();
            BugReportPopupOverlay.Visibility = Visibility.Visible;
            BugReportTitleTextBox.Focus();
        }

        private void CancelBugReportButton_Click(object sender, RoutedEventArgs e)
        {
            HideBugReportPopup();
        }

        private void HideBugReportPopup()
        {
            BugReportPopupOverlay.Visibility = Visibility.Collapsed;
        }

        private void ShowBugReportValidation(string message)
        {
            BugReportValidationText.Text = message;
            BugReportValidationText.Visibility = Visibility.Visible;
        }

        private async void BugReportSubmitButton_Click(object sender, RoutedEventArgs e)
        {
            var title = BugReportTitleTextBox.Text.Trim();
            var description = BugReportDescriptionTextBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description))
            {
                ShowBugReportValidation("Please enter a short title and describe the problem.");
                return;
            }

            BugReportSubmitButton.IsEnabled = false;
            BugReportSubmitButton.Content = "Sending...";

            try
            {
                var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
                var senderName = await DashboardView.GetCurrentDisplayNameAsync();
                if (string.IsNullOrWhiteSpace(senderName))
                {
                    senderName = "Anonymous";
                }

                var fields = new List<object>
                {
                    new { name = "Sender", value = senderName, inline = true },
                    new { name = "App version", value = version, inline = true },
                    new { name = "Reported at", value = DateTimeOffset.UtcNow.ToString("u"), inline = true }
                };

                var payload = new
                {
                    username = "HZ Lua Manager Bug Reports",
                    allowed_mentions = new { parse = Array.Empty<string>() },
                    embeds = new[]
                    {
                        new
                        {
                            title = title,
                            description = description,
                            color = 15158332,
                            fields,
                            footer = new { text = "Submitted from HZ Lua Manager" }
                        }
                    }
                };

                await EdgeFunctionClient.PostJsonAsync(
                    "discord-relay",
                    new
                    {
                        channel = "bug_report",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        payload
                    });

                ModernMessageBox.Show("Bug report sent successfully. Thank you!", "Bug Report Sent", MessageBoxButton.OK, MessageBoxImage.Information);
                HideBugReportPopup();
            }
            catch (Exception ex)
            {
                Logger.Log($"[BugReport] Failed to send report: {ex.Message}");
                ShowBugReportValidation("The bug report could not be sent. Please try again later.");
            }
            finally
            {
                BugReportSubmitButton.IsEnabled = true;
                BugReportSubmitButton.Content = "Send Report";
            }
        }

        private void LoadAllow18PlusSetting()
        {
            try
            {
                _isLoadingSettings = true;

                var savedPreference = Allow18PlusContentPreferences.GetSavedAllow18PlusContentPreference();
                // Default to false (disabled) if no preference is saved
                Allow18PlusCheckBox.IsChecked = savedPreference ?? false;

                // Event handlers are already defined in XAML (Checked and Unchecked attributes)
                // No need to subscribe again here

                Logger.Log($"[LoadAllow18PlusSetting] 18+ content setting loaded: {savedPreference ?? false}");

                _isLoadingSettings = false;
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to load 18+ content setting: {ex.Message}");
                Allow18PlusCheckBox.IsChecked = false; // Default to false on error
                _isLoadingSettings = false;
            }
        }

        private void Allow18PlusCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            // Don't show message when initially loading settings
            if (_isLoadingSettings)
                return;

            try
            {
                bool isEnabled = Allow18PlusCheckBox.IsChecked ?? false;
                Allow18PlusContentPreferences.SaveAllow18PlusContentPreference(isEnabled);

                ModernMessageBox.Show(
                    isEnabled
                        ? "18+ content filter is now enabled.\n\nManifest files with nudity and sexual content are now visible."
                        : "18+ content filter is now disabled.\n\nManifest files with nudity and sexual content are hidden.",
                    "18+ Content Setting",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );

                Logger.Log($"[Allow18PlusCheckBox_Changed] Setting changed to: {isEnabled}");
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to save 18+ content setting: {ex.Message}");
                ModernMessageBox.Show($"Failed to save setting: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void RefreshLanguageUI()
        {
            try
            {
                Logger.Log("[SettingsView] Refreshing language UI");
                LanguageHelper.UpdateAllRegisteredTextBlocks();
                Logger.Log("[SettingsView] Language UI refresh completed");
            }
            catch (Exception ex)
            {
                Logger.Log($"Error refreshing language UI: {ex.Message}");
            }
        }

        #region Full Changelog Modal Handlers

        private string? _fullChangelogMarkdown;
        private bool _isChangelogLoaded = false;

        private void ViewChangelogButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_isChangelogLoaded || string.IsNullOrWhiteSpace(_fullChangelogMarkdown))
                {
                    LoadChangelogMarkdown();
                }

                RenderChangelogContent(_fullChangelogMarkdown);
                ChangelogSearchTextBox.Text = string.Empty;
                ChangelogSearchPlaceholder.Visibility = Visibility.Visible;
                ClearChangelogSearchButton.Visibility = Visibility.Collapsed;

                ChangelogModalOverlay.Visibility = Visibility.Visible;
                ChangelogScrollViewer.ScrollToTop();
            }
            catch (Exception ex)
            {
                Logger.Log($"[SettingsView] Failed to open changelog modal: {ex.Message}");
                ModernMessageBox.Show($"Failed to load changelog: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CloseChangelogModal_Click(object sender, RoutedEventArgs e)
        {
            ChangelogModalOverlay.Visibility = Visibility.Collapsed;
        }

        private void LoadChangelogMarkdown()
        {
            try
            {
                string changelogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CHANGELOG.md");
                if (!File.Exists(changelogPath))
                {
                    // Check parent directories for development/debug environment
                    var currentDir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                    while (currentDir != null && currentDir.Exists)
                    {
                        var testPath = Path.Combine(currentDir.FullName, "CHANGELOG.md");
                        if (File.Exists(testPath))
                        {
                            changelogPath = testPath;
                            break;
                        }
                        currentDir = currentDir.Parent;
                    }
                }

                if (File.Exists(changelogPath))
                {
                    _fullChangelogMarkdown = File.ReadAllText(changelogPath);
                    _isChangelogLoaded = true;
                }
                else
                {
                    _fullChangelogMarkdown = "# Changelog\n\nRelease notes file (CHANGELOG.md) was not found in the application directory.";
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[SettingsView] LoadChangelogMarkdown error: {ex.Message}");
                _fullChangelogMarkdown = $"# Changelog\n\nFailed to read release notes: {ex.Message}";
            }
        }

        private void RenderChangelogContent(string? markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown))
            {
                ChangelogContentHost.Content = new TextBlock
                {
                    Text = "No release notes available.",
                    Foreground = (System.Windows.Media.Brush)FindResource("MutedForegroundBrush"),
                    FontStyle = FontStyles.Italic,
                    FontSize = 12
                };
                return;
            }

            var uiElement = GitHubMarkdownParser.ParseToUIElement(markdown);
            ChangelogContentHost.Content = uiElement;
        }

        private void ChangelogSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string query = ChangelogSearchTextBox.Text?.Trim() ?? string.Empty;
            ChangelogSearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
            ClearChangelogSearchButton.Visibility = string.IsNullOrEmpty(query) ? Visibility.Collapsed : Visibility.Visible;

            if (string.IsNullOrEmpty(query))
            {
                RenderChangelogContent(_fullChangelogMarkdown);
                return;
            }

            if (string.IsNullOrWhiteSpace(_fullChangelogMarkdown)) return;

            // Filter markdown sections by version or keyword
            var lines = _fullChangelogMarkdown.Replace("\r\n", "\n").Split('\n');
            var matchedSections = new System.Text.StringBuilder();
            matchedSections.AppendLine("# Changelog (Filtered)\n");

            var currentSection = new System.Text.StringBuilder();
            bool sectionMatches = false;

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.StartsWith("## [") || line.StartsWith("## "))
                {
                    if (sectionMatches && currentSection.Length > 0)
                    {
                        matchedSections.Append(currentSection);
                        matchedSections.AppendLine("\n---\n");
                    }
                    currentSection.Clear();
                    sectionMatches = false;
                }

                currentSection.AppendLine(line);
                if (!sectionMatches && line.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    sectionMatches = true;
                }
            }

            if (sectionMatches && currentSection.Length > 0)
            {
                matchedSections.Append(currentSection);
            }

            if (matchedSections.Length <= 30) // Only the title
            {
                RenderChangelogContent($"# No Results Found\n\nNo release notes matching **\"{query}\"** were found in the changelog.");
            }
            else
            {
                RenderChangelogContent(matchedSections.ToString());
            }

            ChangelogScrollViewer.ScrollToTop();
        }

        private void ClearChangelogSearchButton_Click(object sender, RoutedEventArgs e)
        {
            ChangelogSearchTextBox.Text = string.Empty;
            ChangelogSearchTextBox.Focus();
        }

        private void OpenGitHubReleases_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://github.com/zephiel-hz/ST-Game-Remover/releases",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"[SettingsView] OpenGitHubReleases error: {ex.Message}");
            }
        }

        #endregion
    }
}

