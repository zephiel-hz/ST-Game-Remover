using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using SteamPluginManager;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views
{
    public partial class Sidebar : UserControl
    {
        public static readonly DependencyProperty IsSidebarCollapsedProperty = DependencyProperty.Register(
            nameof(IsSidebarCollapsed),
            typeof(bool),
            typeof(Sidebar),
            new PropertyMetadata(false, OnIsSidebarCollapsedChanged));

        public bool IsSidebarCollapsed
        {
            get => (bool)GetValue(IsSidebarCollapsedProperty);
            set => SetValue(IsSidebarCollapsedProperty, value);
        }

        public event EventHandler? SidebarWidthChanged;
        public event EventHandler<bool>? WorkspaceModeRequested;

        private const string RegistryKeyPath = @"Software\SteamPluginManager";
        private const string SidebarCollapsedValueName = "SidebarCollapsed";

        private bool _isSyncingUnlockerToggle;
        private bool _isRecompMode;
        private readonly DispatcherTimer _visibilityRefreshTimer;

        public Sidebar()
        {
            InitializeComponent();
            IsSidebarCollapsed = LoadCollapsedPreference();
            _visibilityRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(2)
            };
            _visibilityRefreshTimer.Tick += SidebarVisibilityRefreshTimer_Tick;
            Loaded += Sidebar_Loaded;
            Unloaded += Sidebar_Unloaded;
        }

        private static void OnIsSidebarCollapsedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Sidebar sidebar)
                sidebar.ApplyCollapsedState((bool)e.NewValue);
        }

        private void SidebarCollapseButton_Click(object sender, RoutedEventArgs e)
        {
            bool nextState = !IsSidebarCollapsed;
            IsSidebarCollapsed = nextState;
            SaveCollapsedPreference(nextState);
        }

        private static bool LoadCollapsedPreference()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath);
                if (key?.GetValue(SidebarCollapsedValueName) is int value)
                    return value == 1;
            }
            catch (Exception ex)
            {
                Logger.Log($"[Sidebar] Failed to load collapsed preference: {ex.Message}");
            }
            return false;
        }

        private static void SaveCollapsedPreference(bool collapsed)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath);
                key?.SetValue(SidebarCollapsedValueName, collapsed ? 1 : 0);
            }
            catch (Exception ex)
            {
                Logger.Log($"[Sidebar] Failed to save collapsed preference: {ex.Message}");
            }
        }

        private void ApplyCollapsedState(bool collapsed)
        {
            Width = collapsed ? 64 : 196;
            var labelVisibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            if (SidebarMenuLabel != null) SidebarMenuLabel.Visibility = labelVisibility;
            if (DiscoverGroupLabel != null) DiscoverGroupLabel.Visibility = labelVisibility;
            if (CollectionGroupLabel != null) CollectionGroupLabel.Visibility = labelVisibility;
            if (RecompGroupLabel != null) RecompGroupLabel.Visibility = labelVisibility;
            if (SystemGroupLabel != null) SystemGroupLabel.Visibility = labelVisibility;
            if (SidebarCollapseButton != null)
                SidebarCollapseButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;

            SidebarWidthChanged?.Invoke(this, EventArgs.Empty);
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

        public void SetWorkspaceSwitcherVisible(bool visible)
        {
            void Apply()
            {
                if (WorkspaceSwitchButton != null)
                    WorkspaceSwitchButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }

            if (Dispatcher.CheckAccess())
                Apply();
            else
                Dispatcher.Invoke(Apply);
        }

        public void SetAppMode(bool isRecompMode)
        {
            void Apply()
            {
                _isRecompMode = isRecompMode;
                string targetName = isRecompMode ? "HZ Lua Manager" : "HZ Recomp";
                if (WorkspaceSwitchLabel != null)
                    WorkspaceSwitchLabel.Text = targetName;
                if (WorkspaceSwitchButton != null)
                {
                    WorkspaceSwitchButton.ToolTip = $"Switch to {targetName}";
                    System.Windows.Automation.AutomationProperties.SetName(WorkspaceSwitchButton, $"Switch to {targetName}");
                }

                if (LuaManagerNavPanel != null)
                    LuaManagerNavPanel.Visibility = isRecompMode ? Visibility.Collapsed : Visibility.Visible;
                if (RecompNavPanel != null)
                    RecompNavPanel.Visibility = isRecompMode ? Visibility.Visible : Visibility.Collapsed;
            }

            if (Dispatcher.CheckAccess())
                Apply();
            else
                Dispatcher.Invoke(Apply);
        }

        private void WorkspaceSwitchButton_Click(object sender, RoutedEventArgs e)
        {
            WorkspaceModeRequested?.Invoke(this, !_isRecompMode);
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
                    b.Tag = null;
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
                    select.Tag = "Active";
                }
            });
        }
    }
}
