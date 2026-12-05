using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SteamPluginManager;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views
{
    public partial class Sidebar : UserControl
    {
        private bool _isSyncingUnlockerToggle;
        private readonly DispatcherTimer _visibilityRefreshTimer;

        public Sidebar()
        {
            InitializeComponent();
            _visibilityRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(2)
            };
            _visibilityRefreshTimer.Tick += SidebarVisibilityRefreshTimer_Tick;
            Loaded += Sidebar_Loaded;
            Unloaded += Sidebar_Unloaded;
        }

        private void Sidebar_Loaded(object sender, RoutedEventArgs e)
        {
            LoadUnlockerToggleState();
            SidebarVisibilityConfigService.SettingsChanged -= HandleSidebarSettingsChanged;
            SidebarVisibilityConfigService.SettingsChanged += HandleSidebarSettingsChanged;
            _visibilityRefreshTimer.Start();
            _ = RefreshFeatureVisibilityAsync();
        }

        private void Sidebar_Unloaded(object sender, RoutedEventArgs e)
        {
            _visibilityRefreshTimer.Stop();
            SidebarVisibilityConfigService.SettingsChanged -= HandleSidebarSettingsChanged;
        }

        private async void SidebarVisibilityRefreshTimer_Tick(object? sender, EventArgs e)
        {
            await RefreshFeatureVisibilityAsync();
        }

        private async Task RefreshFeatureVisibilityAsync()
        {
            try
            {
                var settings = await SidebarVisibilityConfigService.LoadAsync();
                ApplyFeatureVisibility(settings.ToDictionary(item => item.Key, item => item.IsVisible));
            }
            catch (Exception ex)
            {
                Logger.Log($"[Sidebar] Failed to refresh global button visibility: {ex.Message}");
            }
        }

        private void HandleSidebarSettingsChanged(IReadOnlyDictionary<string, bool> settings)
        {
            Dispatcher.BeginInvoke(new Action(() => ApplyFeatureVisibility(settings)));
        }

        private void ApplyFeatureVisibility(IReadOnlyDictionary<string, bool> settings)
        {
            bool IsVisible(string key) => !settings.TryGetValue(key, out bool isVisible) || isVisible;

            HZManifestButton.Visibility = IsVisible(SidebarVisibilityConfigService.ManifestKey)
                ? Visibility.Visible : Visibility.Collapsed;
            GameBypassButton.Visibility = IsVisible(SidebarVisibilityConfigService.GameBypassKey)
                ? Visibility.Visible : Visibility.Collapsed;
            OnlineFixButton.Visibility = IsVisible(SidebarVisibilityConfigService.OnlineFixKey)
                ? Visibility.Visible : Visibility.Collapsed;
            LibraryButton.Visibility = IsVisible(SidebarVisibilityConfigService.LibraryKey)
                ? Visibility.Visible : Visibility.Collapsed;
            ToolsButton.Visibility = IsVisible(SidebarVisibilityConfigService.ToolsKey)
                ? Visibility.Visible : Visibility.Collapsed;
            SaweriaButton.Visibility = IsVisible(SidebarVisibilityConfigService.SaweriaKey)
                ? Visibility.Visible : Visibility.Collapsed;
            FeatureSeparator.Visibility = new[]
            {
                HZManifestButton, GameBypassButton, OnlineFixButton, LibraryButton, ToolsButton
            }.Any(button => button.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Expander_Expanded(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander expanded)
                return;

            if (MainMenuExpander is not null && !ReferenceEquals(expanded, MainMenuExpander))
                MainMenuExpander.IsExpanded = false;
            if (ToolsExpander is not null && !ReferenceEquals(expanded, ToolsExpander))
                ToolsExpander.IsExpanded = false;
            if (SettingsExpander is not null && !ReferenceEquals(expanded, SettingsExpander))
                SettingsExpander.IsExpanded = false;
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (RecompNavPanel?.Visibility == Visibility.Visible)
                WindowNavigator.NavigateToRecompSection("settings");
            else
                WindowNavigator.NavigateToSettings();
        }

        private void Dev_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToDev();
        }

        private void RecompHome_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("home");
        private void RecompDiscover_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("discover");
        private void RecompComingSoon_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("soon");
        private void RecompLibrary_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("library");
        private void RecompDownloads_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("downloads");
        private void RecompScreenshots_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("screenshots");
        private void RecompSaves_Click(object sender, RoutedEventArgs e) => WindowNavigator.NavigateToRecompSection("saves");

        public void SetRecompDownloadsBadge(int count)
        {
            Dispatcher.Invoke(() =>
            {
                if (RecompDownloadsBadge == null || RecompDownloadsBadgeText == null)
                    return;

                RecompDownloadsBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                RecompDownloadsBadgeText.Text = count > 99 ? "99+" : count.ToString();
            });
        }

        public void SetAppMode(bool isRecompMode)
        {
            Dispatcher.Invoke(() =>
            {
                if (LuaManagerNavPanel != null)
                    LuaManagerNavPanel.Visibility = isRecompMode ? Visibility.Collapsed : Visibility.Visible;
                if (RecompNavPanel != null)
                    RecompNavPanel.Visibility = isRecompMode ? Visibility.Visible : Visibility.Collapsed;
            });
        }

        public void SetAdminVisibility(bool isAdmin)
        {
            Dispatcher.Invoke(() =>
            {
                if (DevButton != null)
                {
                    DevButton.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
                }
            });
        }

        private void Library_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToGameLibrary();
        }

        private void Mods_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToMods();
        }

        private void Tools_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToTools();
        }

        private void HZManifest_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToHZManifest();
        }

        private void Dashboard_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToDashboard();
        }

        private void GameBypass_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToGameBypass();
        }

        private void OnlineFix_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToOnlineFix();
        }

        private void RestartSteam_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.RestartSteam();
        }

        private void UnlockerToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingUnlockerToggle) return;

            try
            {
                bool isEnabled = UnlockerToggle?.IsChecked ?? false;
                UnlockerRegistryHelper.SetUnlockerEnabled(isEnabled);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to update Unlocker toggle: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void LoadUnlockerToggleState()
        {
            SetUnlockerToggleState(UnlockerRegistryHelper.IsUnlockerEnabled());
        }

        public void SetUnlockerToggleState(bool isEnabled)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => SetUnlockerToggleState(isEnabled)));
                return;
            }

            try
            {
                if (UnlockerToggle != null && UnlockerToggle.IsChecked != isEnabled)
                {
                    _isSyncingUnlockerToggle = true;
                    try
                    {
                        UnlockerToggle.IsChecked = isEnabled;
                    }
                    finally
                    {
                        _isSyncingUnlockerToggle = false;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[Sidebar] Failed to set unlocker toggle state: {ex.Message}");
            }
        }

        private void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.CheckForUpdates();
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToAbout();
        }

        private void Saweria_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToSaweria();
        }

        private async void ProfileNameText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            await DashboardView.OpenProfileEditorAsync();
        }

        // Allow other views to update sidebar content
        public void SetProfile(string displayName, string status, System.Windows.Media.ImageSource? avatarImage = null)
        {
            Dispatcher.Invoke(() =>
            {
                if (!string.IsNullOrWhiteSpace(displayName))
                    ProfileNameText.Text = displayName;
                if (ProfileStatusText != null)
                {
                    ProfileStatusText.Text = status ?? string.Empty;
                    ProfileStatusText.Visibility = string.IsNullOrWhiteSpace(status) ? Visibility.Collapsed : Visibility.Visible;
                }
            });
        }

        public void SetTip(string tip)
        {
            // Tip area removed from sidebar UI.
        }

        // Set the visual active menu by key. This only updates visuals.
        public void SetActiveMenu(string key)
        {
            Dispatcher.Invoke(() =>
            {
                // Clear all
                void Clear(Button? b)
                {
                    if (b == null) return;
                    b.ClearValue(BackgroundProperty);
                    b.ClearValue(BorderBrushProperty);
                    b.ClearValue(BorderThicknessProperty);
                    b.ClearValue(ForegroundProperty);
                    b.ClearValue(FontWeightProperty);
                }

                Clear(DashboardButton);
                Clear(LibraryButton);
                Clear(ModsButton);
                Clear(ToolsButton);
                Clear(HZManifestButton);
                Clear(GameBypassButton);
                Clear(OnlineFixButton);
                Clear(RecompHomeButton);
                Clear(RecompDiscoverButton);
                Clear(RecompComingSoonButton);
                Clear(RecompLibraryButton);
                Clear(RecompDownloadsButton);
                Clear(RecompScreenshotsButton);
                Clear(RecompSavesButton);
                Clear(RestartSteamButton);
                Clear(SettingsButton);
                Clear(DevButton);
                Clear(CheckUpdatesButton);
                Clear(AboutButton);
                Clear(SaweriaButton);
                if (SaweriaCard != null)
                {
                    SaweriaCard.SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
                    SaweriaCard.SetResourceReference(BorderBrushProperty, "BorderBrush");
                    SaweriaCard.BorderThickness = new Thickness(1);
                }

                Button? select = key?.ToLowerInvariant() switch
                {
                    "dashboard" => DashboardButton,
                    "library" => LibraryButton,
                    "mods" => ModsButton,
                    "tools" => ToolsButton,
                    "hzmanifest" => HZManifestButton,
                    "gamebypass" => GameBypassButton,
                    "onlinefix" => OnlineFixButton,
                    "recomp_home" => RecompHomeButton,
                    "recomp_discover" => RecompDiscoverButton,
                    "recomp_soon" => RecompComingSoonButton,
                    "recomp_library" => RecompLibraryButton,
                    "recomp_downloads" => RecompDownloadsButton,
                    "recomp_screenshots" => RecompScreenshotsButton,
                    "recomp_saves" => RecompSavesButton,
                    "restartsteam" => RestartSteamButton,
                    "settings" => SettingsButton,
                    "dev" => DevButton,
                    "checkupdates" => CheckUpdatesButton,
                    "about" => AboutButton,
                    "saweria" => SaweriaButton,
                    _ => null
                };

                if (select != null)
                {
                    // Apply selected visuals using dynamic resources defined in themes
                    select.SetResourceReference(BackgroundProperty, "SelectedBrush");
                    select.SetResourceReference(BorderBrushProperty, "AccentBrush");
                    select.BorderThickness = new Thickness(3, 0, 0, 0);
                }
            });
        }
    }
}
