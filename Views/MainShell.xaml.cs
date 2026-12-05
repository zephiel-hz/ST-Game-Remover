using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Profile;
using SteamPluginManager.Services.Security;
using SteamPluginManager.Services.SystemTray;
using SteamPluginManager.Views.Recomp;

namespace SteamPluginManager.Views
{
    public partial class MainShell : Window
    {
        private SystemTrayService? _systemTrayService;
        private bool _isExplicitExit = false;
        private bool _isTransitioning = false;
        private bool _isInspectorMaximized = false;
        private Point _mouseDownScreenPoint = new();
        private readonly bool? _startupLicenseVerified;
        private int? _currentUserId;
        private int _unreadMentionCount;

        // View instance caching for instant (0 ms) tab switching without losing state or scroll position
        private readonly Dictionary<string, object> _viewCache = new(StringComparer.OrdinalIgnoreCase);
        private object? _gameBypassDetailSourceView;
        private object? _hzManifestDetailSourceView;
        private object? _onlineFixDetailSourceView;

        // System monitoring
        private DispatcherTimer? _steamMonitorTimer;
        private FileSystemWatcher? _unlockerWatcher;
        private DispatcherTimer? _unlockerDebounceTimer;
        private bool _isSyncingUnlockerToggle;
        private bool _hasActiveDeviceToken;
        private FileSystemWatcher? _configLuaWatcher;
        private FileSystemWatcher? _depotcacheWatcher;
        private DispatcherTimer? _libraryWatcherDebounceTimer;
        private System.Windows.Media.Effects.Effect? _originalMainBorderEffect;

        // Theme switching cycle reuses ThemePreferences.AvailableThemes
        private int _currentThemeIndex = Math.Max(0, Array.IndexOf(ThemePreferences.AvailableThemes, ThemePreferences.GetSavedThemePreference() ?? "Dark"));
        private BroadcastAnnouncement? _activeMainShellBroadcast;
        private static readonly Regex MainShellBroadcastUrlRegex = new(
            @"(https?://[^\s]+|www\.[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public MainShell(bool? startupLicenseVerified = null)
        {
            InitializeComponent();
            VersionBadgeText.Text = AppInfo.FormattedVersion;
            ApplyThemeIcon();
            App.ThemeChanged += ThemeChanged_Handler;
            _startupLicenseVerified = startupLicenseVerified;
            Closing += MainShell_Closing;
            Closed += MainShell_Closed;
        }

        private bool _isClosingHandled = false;

        private async void MainShell_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isClosingHandled) return;

            // Check if minimize to system tray is enabled and this is not an explicit exit
            if (!_isExplicitExit && SystemTrayPreferences.IsCloseToTrayEnabled())
            {
                e.Cancel = true;

                // First time notice dialog
                if (!SystemTrayPreferences.HasShownCloseToTrayNotice())
                {
                    SystemTrayPreferences.SaveShownCloseToTrayNotice(true);

                    ModernMessageBox.Show(
                        "HZ Lua Manager is now running in the background (System Tray).\n\n" +
                        "The application remains active for library sync and community chat.\n\n" +
                        "• Click the icon in the system tray (bottom-right taskbar) to reopen the app.\n" +
                        "• To close completely, right-click the system tray icon and select 'Exit Application'.\n\n" +
                        "You can disable this behavior anytime in Settings.",
                        "Running in System Tray",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information
                    );
                }

                HideToTray();
                return;
            }

            e.Cancel = true;
            _isClosingHandled = true;

            try
            {
                _systemTrayService?.RemoveTrayIcon();

                string deviceId = DeviceIdentifier.GetDeviceId();
                string? currentUsername = HeaderProfileName?.Text;

                // 1. Untrack presence and broadcast user offline immediately to connected peers
                using var cts = new System.Threading.CancellationTokenSource(800);
                await CommunityChatRealtimeClient.BroadcastUserOfflineAsync(currentUsername, deviceId, cts.Token);

                // 2. Set last_seen to past timestamp in Supabase so subsequent queries see user offline immediately
                await CommunityChatService.SetUserOfflineAsync(deviceId, cts.Token);
                CommunityChatRealtimeClient.Stop();
            }
            catch { }
            finally
            {
                Close();
            }
        }

        public void RestoreFromTray()
        {
            try
            {
                if (Visibility != Visibility.Visible)
                {
                    Show();
                }

                if (WindowState == WindowState.Minimized)
                {
                    WindowState = WindowState.Normal;
                }

                Activate();
                Topmost = true;
                Topmost = false;
                Focus();

                UpdateUnlockerToggleState();
            }
            catch (Exception ex)
            {
                Logger.Log($"[MainShell] RestoreFromTray error: {ex.Message}");
            }
        }

        public void HideToTray()
        {
            try
            {
                Hide();
                _systemTrayService?.UpdateTrayIcon();
            }
            catch (Exception ex)
            {
                Logger.Log($"[MainShell] HideToTray error: {ex.Message}");
            }
        }

        public void ExitApplication()
        {
            _isExplicitExit = true;
            _systemTrayService?.RemoveTrayIcon();
            Close();
        }

        private void MainShell_Closed(object? sender, EventArgs e)
        {
            try
            {
                _systemTrayService?.Dispose();
                _systemTrayService = null;
                CommunityChatRealtimeClient.OnMessageReceived -= HandleChatNotification;
                CommunityChatRealtimeClient.OnMessageReceived -= HandleMainShellBroadcastReceived;
                CommunityChatRealtimeClient.OnMessageDeleted -= HandleMainShellBroadcastDeleted;
                _notificationToastTimer?.Stop();
                _steamMonitorTimer?.Stop();
                _libraryWatcherDebounceTimer?.Stop();
                _unlockerDebounceTimer?.Stop();
                _unlockerWatcher?.Dispose();
                _configLuaWatcher?.Dispose();
                _depotcacheWatcher?.Dispose();
            }
            catch { }

            if (_isExplicitExit || !SystemTrayPreferences.IsCloseToTrayEnabled())
            {
                try { Application.Current.Shutdown(); } catch { }
            }
        }

        private void ThemeChanged_Handler(object? sender, EventArgs e)
        {
            ApplyThemeIcon();
        }

        private void ApplyThemeIcon()
        {
            try
            {
                var icon = new BitmapImage();
                icon.BeginInit();
                icon.UriSource = new Uri(App.GetThemeIconPath(), UriKind.Absolute);
                icon.CacheOption = BitmapCacheOption.OnLoad;
                icon.EndInit();
                icon.Freeze();
                MainShellLogoImage.Source = icon;
                Icon = BitmapFrame.Create(icon);
            }
            catch { }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _originalMainBorderEffect = MainShellBorder?.Effect;
            WindowNavigator.RegisterMainShell(this);
            this.StateChanged += (s, args) => UpdateMaximizeButton();

            // Hidden MainWindow for legacy DataContext
            if (this.DataContext == null)
            {
                try
                {
                    var hiddenMain = new MainWindow();
                    hiddenMain.Hide();
                    WindowNavigator.RegisterMainWindow(hiddenMain);
                    this.DataContext = hiddenMain;
                }
                catch (Exception ex)
                {
                    try { Logger.Log($"[MainShell] Failed to create hidden MainWindow for DataContext: {ex.Message}"); } catch { }
                }
            }

            // Initialize monitors
            InitializeSteamMonitor();
            StartUnlockerWatcher();
            StartLibraryWatcher();
            UpdateUnlockerToggleState();
            InitializeChatNotificationListener();
            CommunityChatRealtimeClient.OnMessageReceived -= HandleMainShellBroadcastReceived;
            CommunityChatRealtimeClient.OnMessageReceived += HandleMainShellBroadcastReceived;
            CommunityChatRealtimeClient.OnMessageDeleted -= HandleMainShellBroadcastDeleted;
            CommunityChatRealtimeClient.OnMessageDeleted += HandleMainShellBroadcastDeleted;

            ProfilePictureCacheService.OnAvatarUpdated -= HandleAvatarUpdated;
            ProfilePictureCacheService.OnAvatarUpdated += HandleAvatarUpdated;

            _ = LoadUserProfileHeaderAsync();

            // Initialize System Tray service
            try
            {
                _systemTrayService = new SystemTrayService(
                    this,
                    onRestoreAction: () => RestoreFromTray(),
                    onOpenSettingsAction: () =>
                    {
                        RestoreFromTray();
                        NavigateToSettings();
                    },
                    onExitAction: () => ExitApplication(),
                    onNotificationClickAction: () =>
                    {
                        RestoreFromTray();
                        OpenCommunityChat();
                        if (_lastNotificationTargetId.HasValue)
                        {
                            GlobalChatWidget?.ScrollToAndHighlightMessage(_lastNotificationTargetId.Value);
                        }
                    }
                );
                _systemTrayService.Initialize();
            }
            catch (Exception ex)
            {
                Logger.Log($"[MainShell] Failed to initialize SystemTrayService: {ex.Message}");
            }

            await CheckStartupActivationAsync();
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            GlobalChatWidget?.CloseEmojiPicker();
        }

        public void UpdateHeaderProfileVisibility(bool isVisible)
        {
            Dispatcher.Invoke(() =>
            {
                bool wasActive = _hasActiveDeviceToken;
                _hasActiveDeviceToken = isVisible;

                if (HeaderProfilePill != null)
                {
                    HeaderProfilePill.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
                }

                SyncWorkspaceSwitcherVisibility();

                if (CommunityChatPod != null)
                {
                    CommunityChatPod.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
                }

                if (GlobalChatWidget != null)
                {
                    GlobalChatWidget.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
                    if (!isVisible)
                    {
                        GlobalChatWidget.Collapse();
                    }
                }

                if (!isVisible)
                {
                    _activeMainShellBroadcast = null;
                    MainShellBroadcastCard.Visibility = Visibility.Collapsed;
                }
                else if (!wasActive)
                {
                    _ = RefreshMainShellBroadcastAsync();
                }
            });
        }

        private void HandleMainShellBroadcastReceived(ChatMessage message)
        {
            if (!string.Equals(message.DeviceId, "SYSTEM_BROADCAST", StringComparison.OrdinalIgnoreCase))
                return;

            Dispatcher.BeginInvoke(new Action(() => _ = RefreshMainShellBroadcastAsync()));
        }

        private void HandleMainShellBroadcastDeleted(long deletedId)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_activeMainShellBroadcast?.Id != deletedId)
                    return;

                _activeMainShellBroadcast = null;
                MainShellBroadcastCard.Visibility = Visibility.Collapsed;
            }));
        }

        private async Task RefreshMainShellBroadcastAsync()
        {
            try
            {
                if (!await DashboardView.CheckDeviceTokenAsync())
                {
                    UpdateHeaderProfileVisibility(false);
                    return;
                }

                var announcement = await CommunityChatService.GetActiveBroadcastAsync();
                _activeMainShellBroadcast = announcement;
                RenderMainShellBroadcastMessage(announcement?.Title ?? string.Empty, announcement?.Message ?? string.Empty);
                MainShellBroadcastTimeText.Text = announcement?.FormattedTime ?? string.Empty;
                MainShellBroadcastCard.Visibility =
                    _hasActiveDeviceToken && announcement != null ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                MainShellBroadcastCard.Visibility = Visibility.Collapsed;
                Logger.Log($"[MainShell] Error loading pinned announcement: {ex.Message}");
            }
        }

        private void RenderMainShellBroadcastMessage(string title, string message)
        {
            MainShellBroadcastText.Inlines.Clear();
            if (!string.IsNullOrWhiteSpace(title))
            {
                MainShellBroadcastText.Inlines.Add(new Run(title) { FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrWhiteSpace(message))
                    MainShellBroadcastText.Inlines.Add(new Run(" — "));
            }

            foreach (var part in MainShellBroadcastUrlRegex.Split(message))
            {
                if (string.IsNullOrEmpty(part))
                    continue;

                if (part.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    part.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    part.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                {
                    string cleanUrl = part;
                    string trailingPunctuation = string.Empty;
                    while (cleanUrl.Length > 0 && ".,;:!?)'\"".IndexOf(cleanUrl[^1]) >= 0)
                    {
                        trailingPunctuation = cleanUrl[^1] + trailingPunctuation;
                        cleanUrl = cleanUrl.Substring(0, cleanUrl.Length - 1);
                    }

                    if (cleanUrl.Length > 0)
                    {
                        string navigationUrl = cleanUrl.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                            ? "https://" + cleanUrl
                            : cleanUrl;
                        var hyperlink = new Hyperlink(new Run(cleanUrl))
                        {
                            Foreground = Application.Current?.TryFindResource("AccentBrush") as Brush,
                            Cursor = Cursors.Hand,
                            ToolTip = $"Open link: {navigationUrl}"
                        };
                        hyperlink.Click += (_, _) =>
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo(navigationUrl) { UseShellExecute = true });
                            }
                            catch (Exception ex)
                            {
                                Logger.Log($"[MainShell] Failed to open announcement URL '{navigationUrl}': {ex.Message}");
                            }
                        };
                        MainShellBroadcastText.Inlines.Add(hyperlink);
                    }

                    if (!string.IsNullOrEmpty(trailingPunctuation))
                        MainShellBroadcastText.Inlines.Add(new Run(trailingPunctuation));
                }
                else
                {
                    MainShellBroadcastText.Inlines.Add(new Run(part));
                }
            }
        }

        public async Task LoadUserProfileHeaderAsync()
        {
            try
            {
                bool hasActiveToken = await DashboardView.CheckDeviceTokenAsync();
                if (!hasActiveToken)
                {
                    UpdateHeaderProfileVisibility(false);
                    return;
                }

                UpdateHeaderProfileVisibility(true);

                var profile = await DashboardView.LoadUserProfileForEditingAsync();
                if (profile != null)
                {
                    _currentUserId = profile.Id;
                    GlobalSidebar?.SetAdminVisibility(profile.IsAdmin);

                    if (!string.IsNullOrWhiteSpace(profile.DisplayName))
                    {
                        System.Windows.Media.ImageSource? avatarImg = null;
                        bool hasAvatarUrl = profile.Id.HasValue && !string.IsNullOrWhiteSpace(profile.AvatarUrl);
                        if (profile.Id.HasValue && !string.IsNullOrWhiteSpace(profile.AvatarUrl))
                        {
                            avatarImg = await Services.Profile.ProfilePictureCacheService.GetAvatarAsync(profile.Id.Value, profile.AvatarUrl);
                        }
                        SetHeaderProfile(profile.DisplayName, avatarImg, clearAvatar: !hasAvatarUrl);
                    }
                }
            }
            catch (Exception ex)
            {
                try { Logger.Log($"[MainShell] Failed to load user profile: {ex.Message}"); } catch { }
            }
        }

        private async Task CheckStartupActivationAsync()
        {
            try
            {
                bool isVerified = _startupLicenseVerified ?? await DashboardView.CheckDeviceTokenAsync();
                if (!isVerified)
                {
                    UpdateHeaderProfileVisibility(false);
                    WindowNavigator.NextViewAfterVerify = "Dashboard";
                    WindowNavigator.NavigateToVerifyToken();
                    _ = CheckForUpdatesOnStartupAsync();
                    return;
                }

                UpdateHeaderProfileVisibility(true);
                bool savedRecompMode = RecompService.GetSavedRecompMode();
                ApplyAppMode(savedRecompMode, navigate: true);

                _ = CheckForUpdatesOnStartupAsync();

                if (this.DataContext is MainWindow mw)
                {
                    Task.Delay(500).ContinueWith(_ => Dispatcher.Invoke(() => mw.ShowWelcomeScreenIfNeeded()));
                }
            }
            catch (Exception ex)
            {
                try { Logger.Log($"[MainShell] Failed startup activation check: {ex.Message}"); } catch { }
                UpdateHeaderProfileVisibility(false);
                NavigateToDashboard();
                _ = CheckForUpdatesOnStartupAsync();
            }
        }

        #region Navigation Methods (Cached for Instant Switching)

        private bool _isSyncingAppMode;

        private void AppModeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingAppMode || !IsInitialized || ContentArea == null)
                return;

            bool isRecomp = RecompModeRadioButton?.IsChecked == true;
            if (isRecomp && !EnsureRecompDisclaimerAccepted())
                return;

            RecompService.SaveRecompMode(isRecomp);
            ApplyAppMode(isRecomp, navigate: true);
        }

        private bool EnsureRecompDisclaimerAccepted(string? targetSection = null)
        {
            var settings = RecompService.LoadSettings();
            if (settings.HasAcceptedDisclaimer)
                return true;

            if (GlobalModalContent?.Content is not RecompDisclaimerModalView)
            {
                RecompService.SaveRecompMode(false);
                ApplyAppMode(false, navigate: false);
                if (ContentArea?.Content == null)
                    NavigateToDashboard();

                ShowGlobalModal(new RecompDisclaimerModalView(
                    onAccepted: () =>
                    {
                        var updated = RecompService.LoadSettings();
                        updated.HasAcceptedDisclaimer = true;
                        RecompService.SaveSettings(updated);
                        HideGlobalModal();
                        RecompService.SaveRecompMode(true);
                        ApplyAppMode(true, navigate: false);
                        string sec = string.IsNullOrWhiteSpace(targetSection)
                            ? (string.IsNullOrWhiteSpace(updated.StartPage) ? "home" : updated.StartPage)
                            : targetSection;
                        NavigateToRecompSection(sec);
                    },
                    onDeclined: () =>
                    {
                        HideGlobalModal();
                        RecompService.SaveRecompMode(false);
                        ApplyAppMode(false, navigate: ContentArea?.Content == null);
                    }));
            }

            return false;
        }

        public void ApplyAppMode(bool isRecomp, bool navigate)
        {
            if (isRecomp && !EnsureRecompDisclaimerAccepted())
                return;

            _isSyncingAppMode = true;
            try
            {
                if (LuaModeRadioButton != null)
                    LuaModeRadioButton.IsChecked = !isRecomp;
                if (RecompModeRadioButton != null)
                    RecompModeRadioButton.IsChecked = isRecomp;
            }
            finally
            {
                _isSyncingAppMode = false;
            }

            GlobalSidebar?.SetAppMode(isRecomp);
            if (!navigate)
                return;

            if (isRecomp)
            {
                string startSection = RecompService.LoadSettings().StartPage;
                NavigateToRecompSection(string.IsNullOrWhiteSpace(startSection) ? "home" : startSection);
            }
            else
                NavigateToDashboard();
        }

        public void NavigateToRecompSection(string section)
        {
            if (!EnsureRecompDisclaimerAccepted(section))
                return;
            TitleText.Text = section.ToLowerInvariant() switch
            {
                "discover" => "Catalog",
                "soon" => "Coming Soon",
                "library" => "Library",
                "downloads" => "Downloads",
                "screenshots" => "Screenshots",
                "saves" => "Saves",
                "settings" => "Settings",
                _ => "Home"
            };
            if (!_viewCache.TryGetValue("Recomp", out var view) || view is not RecompView)
            {
                view = new RecompView();
                _viewCache["Recomp"] = view;
            }

            if (view is RecompView rv)
                rv.SetSection(section);

            TransitionToView(view);
            string activeKey = section.ToLowerInvariant() switch
            {
                "discover" => "recomp_discover",
                "soon" => "recomp_soon",
                "library" => "recomp_library",
                "downloads" => "recomp_downloads",
                "screenshots" => "recomp_screenshots",
                "saves" => "recomp_saves",
                "settings" => "settings",
                _ => "recomp_home"
            };
            try { GlobalSidebar?.SetActiveMenu(activeKey); } catch { }
        }

        public void UpdateRecompDownloadsBadge(int count)
        {
            try { GlobalSidebar?.SetRecompDownloadsBadge(count); } catch { }
        }

        public void NavigateToDashboard()
        {
            TitleText.Text = "Dashboard";
            if (!_viewCache.TryGetValue("Dashboard", out var view))
            {
                var db = new DashboardView();
                db.DataContext = this.DataContext;
                view = db;
                _viewCache["Dashboard"] = view;
            }
            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("Dashboard"); } catch { }
        }

        public void NavigateToGameLibrary()
        {
            TitleText.Text = "Game Library";
            if (!_viewCache.TryGetValue("Library", out var view))
            {
                var lv = new GameLibraryView();
                lv.DataContext = this.DataContext;
                view = lv;
                _viewCache["Library"] = view;
            }
            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("Library"); } catch { }
        }

        public void NavigateToGameLibraryDetail(GameEntry game)
        {
            if (game == null) return;
            CloseInspector();
            TitleText.Text = game.Name;
            var detailView = new GameLibraryDetailView(game);
            TransitionToView(detailView);
            try { GlobalSidebar?.SetActiveMenu("Library"); } catch { }
        }

        public void NavigateToSettings()
        {
            TitleText.Text = "Settings";
            if (!_viewCache.TryGetValue("Settings", out var view))
            {
                var sv = new SettingsView();
                sv.DataContext = this.DataContext;
                view = sv;
                _viewCache["Settings"] = view;
            }
            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("Settings"); } catch { }
        }

        public void NavigateToTools()
        {
            TitleText.Text = "Tools";
            if (!_viewCache.TryGetValue("Tools", out var view))
            {
                var toolsView = new ToolsView();
                toolsView.DataContext = this.DataContext;
                view = toolsView;
                _viewCache["Tools"] = view;
            }
            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("Tools"); } catch { }
        }

        public void NavigateToDev()
        {
            TitleText.Text = "Developer Console";
            if (!_viewCache.TryGetValue("Dev", out var view))
            {
                var dv = new DevView();
                dv.DataContext = this.DataContext;
                view = dv;
                _viewCache["Dev"] = view;
            }
            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("Dev"); } catch { }
        }

        public void NavigateToSaweria()
        {
            TitleText.Text = "Saweria";
            TransitionToView(new SaweriaView());
            try { GlobalSidebar?.SetActiveMenu("Saweria"); } catch { }
        }

        public void NavigateToGenerateToken()
        {
            TitleText.Text = "Get Token";
            TransitionToView(new GenerateTokenView());
            try { GlobalSidebar?.SetActiveMenu("GetToken"); } catch { }
        }

        public void NavigateToHZManifest()
        {
            NavigateToHZManifest(forceRefresh: false);
        }

        public void NavigateToHZManifest(bool forceRefresh)
        {
            TitleText.Text = "HZ Manifest";
            if (!_viewCache.TryGetValue("HZManifest", out var view))
            {
                var hzManifestView = new HZManifestView();
                hzManifestView.SetRequiresDeviceVerificationOnLoad(true);
                view = hzManifestView;
                _viewCache["HZManifest"] = view;
            }
            else if (view is HZManifestView mv)
            {
                if (forceRefresh)
                {
                    if (ContentArea.Content == mv)
                    {
                        _ = mv.RefreshManifestDataAsync(forceRefresh: true);
                    }
                    else
                    {
                        mv.SetForceRefresh(true);
                    }
                }
            }

            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("HZManifest"); } catch { }
        }

        public void NavigateToHZManifestWithSort(string sortOrder, bool forceRefresh = false)
        {
            TitleText.Text = "HZ Manifest";
            if (!_viewCache.TryGetValue("HZManifest", out var view))
            {
                var hzManifestView = new HZManifestView();
                hzManifestView.SetRequiresDeviceVerificationOnLoad(true);
                view = hzManifestView;
                _viewCache["HZManifest"] = view;
            }

            if (view is HZManifestView mv)
            {
                mv.SetSortOrder(sortOrder);
                if (forceRefresh)
                {
                    if (ContentArea.Content == mv)
                    {
                        _ = mv.RefreshManifestDataAsync(forceRefresh: true);
                    }
                    else
                    {
                        mv.SetForceRefresh(true);
                    }
                }
            }

            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("HZManifest"); } catch { }
        }

        public void NavigateToHZManifestDetail(ManifestFile file, string source = "HZManifest")
        {
            if (file == null) return;
            CloseInspector();
            if (ContentArea?.Content is not HZManifestDetailView)
                _hzManifestDetailSourceView = ContentArea?.Content;

            TitleText.Text = !string.IsNullOrWhiteSpace(file.Name) ? file.Name : "HZ Manifest";
            var detailView = new HZManifestDetailView();
            detailView.SetFile(file);
            TransitionToView(detailView);
            try { GlobalSidebar?.SetActiveMenu("HZManifest"); } catch { }
        }

        public void NavigateBackFromHZManifestDetail()
        {
            if (_hzManifestDetailSourceView is DashboardView dashView)
            {
                _hzManifestDetailSourceView = null;
                TitleText.Text = "Dashboard";
                TransitionToView(dashView);
                try { GlobalSidebar?.SetActiveMenu("Dashboard"); } catch { }
                return;
            }

            if (_hzManifestDetailSourceView is HZManifestView mv)
            {
                _hzManifestDetailSourceView = null;
                TitleText.Text = "HZ Manifest";
                TransitionToView(mv);
                try { GlobalSidebar?.SetActiveMenu("HZManifest"); } catch { }
                return;
            }

            _hzManifestDetailSourceView = null;
            NavigateToHZManifest(forceRefresh: false);
        }

        public void NavigateToOnlineFix()
        {
            NavigateToOnlineFixWithSort("NameAsc");
        }

        public void NavigateToOnlineFixWithSort(string sortOrder)
        {
            TitleText.Text = "Online Fix";
            if (!_viewCache.TryGetValue("OnlineFix", out var view))
            {
                view = new OnlineFixView();
                _viewCache["OnlineFix"] = view;
            }

            if (view is OnlineFixView ofView)
            {
                ofView.SetSortOrder(sortOrder);
            }

            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("OnlineFix"); } catch { }
        }

        public void RefreshOnlineFixView()
        {
            Dispatcher.Invoke(async () =>
            {
                try
                {
                    OnlineFixView.InvalidateCache();
                    if (_viewCache.TryGetValue("OnlineFix", out var cachedView) && cachedView is OnlineFixView ofView)
                    {
                        await ofView.ReloadFilesAsync(forceRefresh: true);
                    }
                    else if (OnlineFixView.ActiveInstance != null)
                    {
                        await OnlineFixView.ActiveInstance.ReloadFilesAsync(forceRefresh: true);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[MainShell] RefreshOnlineFixView error: {ex.Message}");
                }
            });
        }

        public void NavigateToGameBypass()
        {
            NavigateToGameBypassWithSort("NameAsc");
        }

        public void NavigateToMods()
        {
            TitleText.Text = "Mod Manager";
            if (!_viewCache.TryGetValue("Mods", out var view))
            {
                view = new ModsView();
                _viewCache["Mods"] = view;
            }

            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("Mods"); } catch { }
        }

        public void NavigateToGameBypassWithSort(string sortOrder)
        {
            TitleText.Text = "Game Bypass";
            if (!_viewCache.TryGetValue("GameBypass", out var view))
            {
                view = new GameBypassView();
                _viewCache["GameBypass"] = view;
            }

            if (view is GameBypassView gbView)
            {
                gbView.SetSortOrder(sortOrder);
            }

            TransitionToView(view);
            try { GlobalSidebar?.SetActiveMenu("GameBypass"); } catch { }
        }

        public void NavigateToGameBypassDetail(BypassFile file)
        {
            if (file == null) return;
            CloseInspector();
            if (ContentArea?.Content is not GameBypassDetailView)
                _gameBypassDetailSourceView = ContentArea?.Content;

            TitleText.Text = !string.IsNullOrWhiteSpace(file.Name) ? file.Name : "Game Bypass";
            var detailView = new GameBypassDetailView();
            detailView.SetFile(file);
            TransitionToView(detailView);
            try { GlobalSidebar?.SetActiveMenu("GameBypass"); } catch { }
        }

        public void NavigateBackFromGameBypassDetail()
        {
            if (_gameBypassDetailSourceView is DashboardView dashView)
            {
                _gameBypassDetailSourceView = null;
                TitleText.Text = "Dashboard";
                TransitionToView(dashView);
                try { GlobalSidebar?.SetActiveMenu("Dashboard"); } catch { }
                return;
            }

            if (_gameBypassDetailSourceView is GameBypassView gbView)
            {
                _gameBypassDetailSourceView = null;
                TitleText.Text = "Game Bypass";
                TransitionToView(gbView);
                try { GlobalSidebar?.SetActiveMenu("GameBypass"); } catch { }
                return;
            }

            _gameBypassDetailSourceView = null;
            NavigateToGameBypass();
        }

        public void NavigateToOnlineFixDetail(OnlineFixFile file)
        {
            if (file == null) return;
            CloseInspector();
            if (ContentArea?.Content is not OnlineFixDetailView)
                _onlineFixDetailSourceView = ContentArea?.Content;

            TitleText.Text = !string.IsNullOrWhiteSpace(file.Name) ? file.Name : "Online Fix";
            var detailView = new OnlineFixDetailView();
            detailView.SetFile(file);
            TransitionToView(detailView);
            try { GlobalSidebar?.SetActiveMenu("OnlineFix"); } catch { }
        }

        public void NavigateBackFromOnlineFixDetail()
        {
            if (_onlineFixDetailSourceView is DashboardView dashView)
            {
                _onlineFixDetailSourceView = null;
                TitleText.Text = "Dashboard";
                TransitionToView(dashView);
                try { GlobalSidebar?.SetActiveMenu("Dashboard"); } catch { }
                return;
            }

            if (_onlineFixDetailSourceView is OnlineFixView fixView)
            {
                _onlineFixDetailSourceView = null;
                TitleText.Text = "Online Fix";
                TransitionToView(fixView);
                try { GlobalSidebar?.SetActiveMenu("OnlineFix"); } catch { }
                return;
            }

            _onlineFixDetailSourceView = null;
            NavigateToOnlineFix();
        }

        public void RefreshGameLibrary()
        {
            if (_viewCache.TryGetValue("Library", out var view) && view is GameLibraryView glv)
            {
                glv.Refresh();
            }
            else if (ContentArea.Content is GameLibraryView currentGlv)
            {
                currentGlv.Refresh();
            }
        }

        #endregion

        #region Master-Detail Sliding Inspector Drawer

        public void OpenInspector(object detailView, string? subtitleBadge = null, string title = "Game Details")
        {
            if (InspectorDrawer == null || InspectorContent == null) return;

            InspectorTitleText.Text = !string.IsNullOrWhiteSpace(title) ? title : "Game Details";

            if (!string.IsNullOrWhiteSpace(subtitleBadge))
            {
                var cleanBadge = subtitleBadge.Trim();
                if (cleanBadge.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    cleanBadge = cleanBadge.Substring(0, cleanBadge.Length - 4);
                }
                InspectorBadgeText.Text = cleanBadge;
                InspectorBadgeBorder.Visibility = Visibility.Visible;
            }
            else
            {
                InspectorBadgeBorder.Visibility = Visibility.Collapsed;
            }

            InspectorContent.Content = detailView;
            InspectorDrawer.Visibility = Visibility.Visible;
            if (InspectorColumn != null)
            {
                InspectorColumn.Width = _isInspectorMaximized ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }
        }

        public void CloseInspector()
        {
            if (InspectorDrawer == null) return;

            // Reset full view if it was maximized
            if (_isInspectorMaximized)
            {
                ToggleInspectorMaximized();
            }

            InspectorDrawer.Visibility = Visibility.Collapsed;
            if (InspectorColumn != null)
            {
                InspectorColumn.Width = GridLength.Auto;
            }
            if (InspectorContent != null)
            {
                InspectorContent.Content = null;
            }
        }

        private void InspectorCloseBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseInspector();
        }

        private void InspectorMaximizeBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleInspectorMaximized();
        }

        private void ToggleInspectorMaximized()
        {
            _isInspectorMaximized = !_isInspectorMaximized;
            if (MainViewColumn != null)
            {
                MainViewColumn.Width = _isInspectorMaximized ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            }
            if (InspectorColumn != null)
            {
                InspectorColumn.Width = _isInspectorMaximized ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }
            if (InspectorDrawer != null)
            {
                InspectorDrawer.Width = _isInspectorMaximized ? double.NaN : 420;
                InspectorDrawer.HorizontalAlignment = _isInspectorMaximized ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            }
            if (InspectorMaximizeBtn != null)
            {
                InspectorMaximizeBtn.Content = _isInspectorMaximized ? "❐" : "⛶";
                InspectorMaximizeBtn.ToolTip = _isInspectorMaximized ? "Restore Split View" : "Maximize to Full View";
            }
        }

        #endregion

        #region Global Centered Modal System

        public OperationProgressModalView GlobalProgressModal { get; } = new OperationProgressModalView();
        public RequestGameModalView GlobalRequestModal { get; } = new RequestGameModalView();
        public CustomizeProfileModalView GlobalProfileModal { get; } = new CustomizeProfileModalView();

        public void ShowGlobalModal(UIElement modalContent)
        {
            Dispatcher.Invoke(() =>
            {
                if (GlobalModalContent != null && GlobalModalHost != null)
                {
                    GlobalModalContent.Content = modalContent;
                    GlobalModalHost.Visibility = Visibility.Visible;
                }
            });
        }

        public void HideGlobalModal()
        {
            Dispatcher.Invoke(() =>
            {
                if (GlobalModalHost != null)
                {
                    GlobalModalHost.Visibility = Visibility.Collapsed;
                }
                if (GlobalModalContent != null)
                {
                    GlobalModalContent.Content = null;
                }
            });
        }

        #endregion



        #region Steam Monitoring & Unlocker Sync

        private void InitializeSteamMonitor()
        {
            _steamMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _steamMonitorTimer.Tick += (s, e) => UpdateSteamStatus();
            _steamMonitorTimer.Start();
            UpdateSteamStatus();
        }

        private async void UpdateSteamStatus()
        {
            try
            {
                bool isRunning = await Task.Run(() => SteamHelper.IsSteamRunning());
                Dispatcher.Invoke(() =>
                {
                    if (SteamStatusDot != null)
                    {
                        SteamStatusDot.Fill = new SolidColorBrush(isRunning ? Color.FromRgb(16, 185, 129) : Color.FromRgb(239, 68, 68));
                    }
                    if (SteamStatusText != null)
                    {
                        SteamStatusText.Text = isRunning ? "Steam Active" : "Steam Inactive";
                    }
                    if (SteamStatusPod != null)
                    {
                        SteamStatusPod.ToolTip = isRunning ? "Steam is running (Click to Restart)" : "Steam is not running (Click to Launch)";
                    }
                });
            }
            catch { }
        }

        private void SteamStatusPod_Click(object sender, MouseButtonEventArgs e)
        {
            if (SteamHelper.IsSteamRunning())
            {
                RestartSteam();
            }
            else
            {
                SteamHelper.LaunchSteam();
                UpdateSteamStatus();
            }
        }

        private void StartUnlockerWatcher()
        {
            try
            {
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
                    return;

                _unlockerDebounceTimer?.Stop();
                _unlockerDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(100)
                };
                _unlockerDebounceTimer.Tick += (_, _) =>
                {
                    _unlockerDebounceTimer.Stop();
                    UpdateUnlockerToggleState();
                };

                _unlockerWatcher?.Dispose();
                _unlockerWatcher = new FileSystemWatcher(steamPath)
                {
                    Filter = "OpenSteamTool.dll*",
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                    IncludeSubdirectories = false
                };

                void TriggerDebouncedUpdate()
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _unlockerDebounceTimer.Stop();
                        _unlockerDebounceTimer.Start();
                    }));
                }

                _unlockerWatcher.Created += (_, _) => TriggerDebouncedUpdate();
                _unlockerWatcher.Deleted += (_, _) => TriggerDebouncedUpdate();
                _unlockerWatcher.Changed += (_, _) => TriggerDebouncedUpdate();
                _unlockerWatcher.Renamed += (_, _) => TriggerDebouncedUpdate();
                _unlockerWatcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        private void StartLibraryWatcher()
        {
            try
            {
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
                    return;

                string configPath = Path.Combine(steamPath, "config");
                string depotcachePath = Path.Combine(steamPath, "depotcache");

                Directory.CreateDirectory(configPath);
                Directory.CreateDirectory(depotcachePath);

                _libraryWatcherDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(800)
                };
                _libraryWatcherDebounceTimer.Tick += (s, e) =>
                {
                    _libraryWatcherDebounceTimer.Stop();
                    Logger.Log("[LibraryWatcher] Lua/Manifest file changes detected on disk. Auto-refreshing library...");
                    WindowNavigator.RefreshGameList();
                };

                Action triggerDebounce = () =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _libraryWatcherDebounceTimer.Stop();
                        _libraryWatcherDebounceTimer.Start();
                    }));
                };

                FileSystemEventHandler onFileChanged = (s, e) =>
                {
                    string ext = Path.GetExtension(e.FullPath);
                    if (ext.Equals(".lua", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".manifest", StringComparison.OrdinalIgnoreCase))
                    {
                        triggerDebounce();
                    }
                };

                RenamedEventHandler onFileRenamed = (s, e) =>
                {
                    string ext = Path.GetExtension(e.FullPath);
                    string oldExt = Path.GetExtension(e.OldFullPath);
                    if (ext.Equals(".lua", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".manifest", StringComparison.OrdinalIgnoreCase) ||
                        oldExt.Equals(".lua", StringComparison.OrdinalIgnoreCase) ||
                        oldExt.Equals(".manifest", StringComparison.OrdinalIgnoreCase))
                    {
                        triggerDebounce();
                    }
                };

                // Watch config directory (includes config/stplug-in, config/lua, config/depotcache)
                _configLuaWatcher?.Dispose();
                _configLuaWatcher = new FileSystemWatcher(configPath)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                    IncludeSubdirectories = true
                };

                _configLuaWatcher.Created += onFileChanged;
                _configLuaWatcher.Changed += onFileChanged;
                _configLuaWatcher.Deleted += onFileChanged;
                _configLuaWatcher.Renamed += onFileRenamed;
                _configLuaWatcher.EnableRaisingEvents = true;

                // Watch depotcache directory (depotcache/*.manifest)
                _depotcacheWatcher?.Dispose();
                _depotcacheWatcher = new FileSystemWatcher(depotcachePath)
                {
                    Filter = "*.manifest",
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                    IncludeSubdirectories = false
                };

                _depotcacheWatcher.Created += onFileChanged;
                _depotcacheWatcher.Changed += onFileChanged;
                _depotcacheWatcher.Deleted += onFileChanged;
                _depotcacheWatcher.Renamed += onFileRenamed;
                _depotcacheWatcher.EnableRaisingEvents = true;

                Logger.Log("[LibraryWatcher] FileSystemWatchers started for Steam lua and manifest directories");
            }
            catch (Exception ex)
            {
                Logger.Log($"[LibraryWatcher] Failed to start watchers: {ex.Message}");
            }
        }

        private void UpdateUnlockerToggleState()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateUnlockerToggleState));
                return;
            }

            try
            {
                bool isEnabled = UnlockerRegistryHelper.IsUnlockerEnabled();

                if (HeaderUnlockerToggle != null && HeaderUnlockerToggle.IsChecked != isEnabled)
                {
                    _isSyncingUnlockerToggle = true;
                    try
                    {
                        HeaderUnlockerToggle.IsChecked = isEnabled;
                    }
                    finally
                    {
                        _isSyncingUnlockerToggle = false;
                    }
                }

                GlobalSidebar?.SetUnlockerToggleState(isEnabled);
            }
            catch { }
        }

        private void HeaderUnlockerToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingUnlockerToggle) return;

            try
            {
                UnlockerRegistryHelper.SetUnlockerEnabled(true);
                GlobalSidebar?.SetUnlockerToggleState(true);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to enable unlocker: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void HeaderUnlockerToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingUnlockerToggle) return;

            try
            {
                UnlockerRegistryHelper.SetUnlockerEnabled(false);
                GlobalSidebar?.SetUnlockerToggleState(false);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to disable unlocker: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void HeaderThemeBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var themes = ThemePreferences.AvailableThemes;
                _currentThemeIndex = (_currentThemeIndex + 1) % themes.Length;
                string theme = themes[_currentThemeIndex];
                ThemePreferences.SaveThemePreference(theme);

                var app = Application.Current;
                ResourceDictionary? existing = null;
                foreach (var dict in app.Resources.MergedDictionaries)
                {
                    if (dict.Source?.OriginalString?.Contains("Themes/") == true)
                    {
                        existing = dict;
                        break;
                    }
                }
                if (existing != null) app.Resources.MergedDictionaries.Remove(existing);

                string themeFile = $"Themes/{theme}.xaml";
                App.SetThemeIcon(theme);
                var themeDict = new ResourceDictionary { Source = new Uri(themeFile, UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(themeDict);
                App.RaiseThemeChanged();
            }
            catch (Exception ex)
            {
                Logger.Log($"[MainShell] Failed to cycle theme: {ex.Message}");
            }
        }

        private async void HeaderProfilePill_Click(object sender, MouseButtonEventArgs e)
        {
            await DashboardView.OpenProfileEditorAsync();
        }

        public void SetHeaderProfile(string displayName, System.Windows.Media.ImageSource? avatarImage = null, bool clearAvatar = false)
        {
            if (string.IsNullOrWhiteSpace(displayName)) return;
            Dispatcher.Invoke(() =>
            {
                if (HeaderProfileName != null) HeaderProfileName.Text = displayName;
                if (HeaderAvatarText != null && displayName.Length > 0) HeaderAvatarText.Text = displayName[0].ToString().ToUpperInvariant();
                if (HeaderAvatarImage != null)
                {
                    if (avatarImage != null)
                    {
                        HeaderAvatarImage.Source = avatarImage;
                        HeaderAvatarImage.Visibility = Visibility.Visible;
                        if (HeaderAvatarText != null) HeaderAvatarText.Visibility = Visibility.Collapsed;
                    }
                    else if (clearAvatar)
                    {
                        HeaderAvatarImage.Source = null;
                        HeaderAvatarImage.Visibility = Visibility.Collapsed;
                        if (HeaderAvatarText != null) HeaderAvatarText.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        // avatarImage == null && !clearAvatar: preserve existing avatar state
                        if (HeaderAvatarImage.Source == null)
                        {
                            HeaderAvatarImage.Visibility = Visibility.Collapsed;
                            if (HeaderAvatarText != null) HeaderAvatarText.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            HeaderAvatarImage.Visibility = Visibility.Visible;
                            if (HeaderAvatarText != null) HeaderAvatarText.Visibility = Visibility.Collapsed;
                        }
                    }
                }
            });
        }

        private void HandleAvatarUpdated(int userId, System.Windows.Media.ImageSource? newAvatar)
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    // If current user ID is already resolved and matches, update header immediately without redundant network query
                    if (_currentUserId.HasValue)
                    {
                        if (_currentUserId.Value == userId)
                        {
                            string displayName = HeaderProfileName?.Text ?? "User";
                            SetHeaderProfile(displayName, newAvatar, clearAvatar: newAvatar == null);
                        }
                        return;
                    }

                    // Fallback when _currentUserId has not yet been resolved: verify profile ownership once
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var profile = await DashboardView.LoadUserProfileForEditingAsync();
                            if (profile != null && profile.Id == userId)
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    _currentUserId = profile.Id;
                                    SetHeaderProfile(profile.DisplayName, newAvatar, clearAvatar: newAvatar == null);
                                });
                            }
                        }
                        catch { }
                    });
                }
                catch { }
            });
        }

        #endregion

        #region Keyboard Shortcuts

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (GlobalModalHost?.Visibility == Visibility.Visible &&
                GlobalModalContent?.Content is RecompDisclaimerModalView &&
                e.Key == Key.Escape)
            {
                e.Handled = true;
                return;
            }

            // Escape closes inspector
            if (e.Key == Key.Escape && InspectorDrawer != null && InspectorDrawer.Visibility == Visibility.Visible)
            {
                CloseInspector();
                e.Handled = true;
                return;
            }
        }

        #endregion

        #region Steam & Updates Utilities

        public void RestartSteam()
        {
            try
            {
                if (SteamHelper.IsSteamRunning())
                {
                    SteamHelper.RestartSteam();
                }
                else
                {
                    SteamHelper.LaunchSteam();
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to restart Steam: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool _startupUpdateCheckStarted;

        public void CheckForUpdates()
        {
            _ = CheckForUpdatesAsync(isAutoUpdate: false);
        }

        private async Task CheckForUpdatesOnStartupAsync()
        {
            if (_startupUpdateCheckStarted) return;
            _startupUpdateCheckStarted = true;

            try
            {
                string appDataPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamPluginManager");
                string autoUpdateFile = System.IO.Path.Combine(appDataPath, "autoupdate.txt");

                bool autoUpdateEnabled = true;
                if (System.IO.File.Exists(autoUpdateFile))
                {
                    string content = System.IO.File.ReadAllText(autoUpdateFile).Trim().ToLowerInvariant();
                    autoUpdateEnabled = (content == "true" || content == "1");
                }

                if (!autoUpdateEnabled) return;

                await Task.Delay(500);
                await CheckForUpdatesAsync(isAutoUpdate: true);
            }
            catch (Exception ex)
            {
                Logger.Log($"[MainShell] Startup update check error: {ex.Message}");
            }
        }

        public void ShowAboutDialog()
        {
            var version = UpdateChecker.GetCurrentVersion();
            var dialog = new StyledMessageDialog("About HZ Lua Manager", $"HZ Lua Manager\nVersion {version}\n\nYour comprehensive lua management solution.");
            dialog.Owner = this;
            dialog.ShowDialog();
        }

        private async Task CheckForUpdatesAsync(bool isAutoUpdate = false)
        {
            try
            {
                var updateInfo = await UpdateChecker.CheckForUpdatesAsync();
                if (updateInfo.ErrorMessage != null)
                {
                    if (!isAutoUpdate)
                        ModernMessageBox.Show($"Failed to check for updates: {updateInfo.ErrorMessage}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (updateInfo.HasUpdate)
                {
                    bool shouldUpdate = UpdateAvailableDialog.ShowUpdate(this, updateInfo);
                    if (shouldUpdate && !string.IsNullOrEmpty(updateInfo.DownloadUrl))
                        await DownloadAndInstallUpdateWithProgressAsync(updateInfo.DownloadUrl);
                }
                else if (!isAutoUpdate)
                {
                    var dialog = new StyledMessageDialog("Up to Date", "You are already running the latest version.");
                    dialog.Owner = this;
                    dialog.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                if (!isAutoUpdate)
                    ModernMessageBox.Show($"An error occurred while checking for updates: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task DownloadAndInstallUpdateWithProgressAsync(string downloadUrl)
        {
            Window? progressWindow = null;
            try
            {
                progressWindow = new Window
                {
                    Title = "Downloading Update",
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    Width = 400,
                    Height = 150,
                    WindowStyle = WindowStyle.ToolWindow,
                    ShowInTaskbar = false,
                    Background = Application.Current.Resources["CardBackgroundBrush"] as System.Windows.Media.Brush
                };

                var textBlock = new TextBlock
                {
                    Text = "Downloading update...",
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Foreground = Application.Current.Resources["ForegroundBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White,
                    Margin = new Thickness(20, 0, 20, 20)
                };

                var progressBar = new ProgressBar { Height = 20, IsIndeterminate = true, Margin = new Thickness(20, 50, 20, 20) };
                var panel = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };
                panel.Children.Add(textBlock);
                panel.Children.Add(progressBar);
                progressWindow.Content = panel;
                progressWindow.Show();

                void OnProgressChanged(long downloaded, long total)
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (total > 0)
                        {
                            progressBar.IsIndeterminate = false;
                            progressBar.Maximum = total;
                            progressBar.Value = downloaded;
                            textBlock.Text = $"Downloading update... ({((double)downloaded / total):P0})";
                        }
                    });
                }

                var (success, message) = await UpdateChecker.DownloadAndInstallUpdateAsync(downloadUrl, OnProgressChanged);
                progressWindow.Close();
                progressWindow = null;

                if (!success)
                    ModernMessageBox.Show($"Failed to download and install update: {message}", "Update Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                try { progressWindow?.Close(); } catch { }
                ModernMessageBox.Show($"Error during update: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region View Transition & Layout

        public void TransitionToView(object newContent)
        {
            if (_isTransitioning) return;
            _isTransitioning = true;

            try
            {
                ApplyLayoutForContent(newContent);

                if (ContentArea.Content != null && ContentArea.Content != newContent)
                {
                    var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
                    fadeOut.Completed += async (s, e) =>
                    {
                        try
                        {
                            ContentArea.Content = newContent;
                            ContentArea.UpdateLayout();
                            TriggerViewLayoutRecalculation(newContent);
                            await Task.Delay(10);

                            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
                            fadeIn.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
                            fadeIn.Completed += (s2, e2) =>
                            {
                                ContentArea.Opacity = 1.0;
                                ContentArea.BeginAnimation(OpacityProperty, null);
                                _isTransitioning = false;
                            };
                            ContentArea.BeginAnimation(OpacityProperty, fadeIn);
                        }
                        catch
                        {
                            _isTransitioning = false;
                        }
                    };
                    ContentArea.BeginAnimation(OpacityProperty, fadeOut);
                }
                else
                {
                    ContentArea.Content = newContent;
                    ContentArea.UpdateLayout();
                    TriggerViewLayoutRecalculation(newContent);
                    ContentArea.Opacity = 0;
                    var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
                    fadeIn.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
                    fadeIn.Completed += (s, e) =>
                    {
                        ContentArea.Opacity = 1.0;
                        ContentArea.BeginAnimation(OpacityProperty, null);
                        _isTransitioning = false;
                    };
                    ContentArea.BeginAnimation(OpacityProperty, fadeIn);
                }
            }
            catch
            {
                _isTransitioning = false;
            }
        }

        private void SyncWorkspaceSwitcherVisibility(object? content = null)
        {
            if (WorkspaceSwitcherBorder == null) return;
            object? effectiveContent = content ?? ContentArea?.Content;
            bool isTokenScreen = effectiveContent is VerifyTokenView or GenerateTokenView;
            WorkspaceSwitcherBorder.Visibility = (_hasActiveDeviceToken && !isTokenScreen)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void ApplyLayoutForContent(object newContent)
        {
            bool isVerifyView = newContent is VerifyTokenView;
            bool isGenerateTokenView = newContent is GenerateTokenView;
            bool isDevView = newContent is DevView;

            SyncWorkspaceSwitcherVisibility(newContent);

            if (isVerifyView && TitleText != null)
                TitleText.Text = "HZ Lua Manager";

            if (GlobalChatWidget != null)
            {
                if (isDevView || isVerifyView || isGenerateTokenView)
                {
                    GlobalChatWidget.Visibility = Visibility.Collapsed;
                    GlobalChatWidget.Collapse();
                }
                else
                {
                    GlobalChatWidget.Visibility = Visibility.Visible;
                }
            }

            if (isVerifyView || isGenerateTokenView)
            {
                try
                {
                    GlobalSidebar.Visibility = Visibility.Collapsed;
                    if (MainContentGrid != null)
                    {
                        NavRailColumn.Width = new GridLength(0);
                        MainViewColumn.Width = new GridLength(1, GridUnitType.Star);
                    }
                    if (ContentBorder != null)
                    {
                        ContentBorder.SetValue(Grid.ColumnProperty, 0);
                        ContentBorder.SetValue(Grid.ColumnSpanProperty, 2);
                    }
                }
                catch { }
                return;
            }

            try
            {
                GlobalSidebar.Visibility = Visibility.Visible;
                if (MainContentGrid != null)
                {
                    NavRailColumn.Width = new GridLength(74);
                    MainViewColumn.Width = new GridLength(1, GridUnitType.Star);
                }

                if (ContentBorder != null)
                {
                    ContentBorder.SetValue(Grid.ColumnProperty, 1);
                    ContentBorder.SetValue(Grid.ColumnSpanProperty, 1);
                }
            }
            catch { }
        }

        private void MainShellBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                if (sender is Border border && border.ActualWidth > 0 && border.ActualHeight > 0)
                {
                    if (border.Clip is RectangleGeometry existing &&
                        Math.Abs(existing.Rect.Width - border.ActualWidth) < 0.1 &&
                        Math.Abs(existing.Rect.Height - border.ActualHeight) < 0.1)
                    {
                        return;
                    }

                    var geom = new RectangleGeometry
                    {
                        Rect = new Rect(0, 0, border.ActualWidth, border.ActualHeight),
                        RadiusX = 18,
                        RadiusY = 18
                    };
                    geom.Freeze();
                    border.Clip = geom;
                }
            }
            catch { }
        }

        #endregion

        #region Window Controls

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximizeRestore();
            }
            else
            {
                DragMove();
            }
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximizeRestore();
        }

        private void ToggleMaximizeRestore()
        {
            if (WindowState == WindowState.Normal)
            {
                WindowState = WindowState.Maximized;
                UpdateMaximizeButton();
            }
            else
            {
                WindowState = WindowState.Normal;
                UpdateMaximizeButton();
            }
        }

        private void UpdateMaximizeButton()
        {
            if (MaximizeBtn != null)
            {
                MaximizeBtn.Content = WindowState == WindowState.Maximized ? "🗗" : "🔲";
                MaximizeBtn.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
            }

            if (MainShellBorder != null)
            {
                if (WindowState == WindowState.Maximized)
                {
                    MainShellBorder.Effect = null;
                    MainShellBorder.Margin = new Thickness(0);
                    MainShellBorder.CornerRadius = new CornerRadius(0);
                    if (TitleBar != null) TitleBar.CornerRadius = new CornerRadius(0);
                }
                else
                {
                    MainShellBorder.Effect = _originalMainBorderEffect;
                    MainShellBorder.Margin = new Thickness(8);
                    MainShellBorder.CornerRadius = new CornerRadius(18);
                    if (TitleBar != null) TitleBar.CornerRadius = new CornerRadius(18, 18, 0, 0);
                }
            }

            TriggerViewLayoutRecalculation(ContentArea?.Content);
        }

        private static void TriggerViewLayoutRecalculation(object? content)
        {
            try
            {
                if (content is HZManifestView hzView)
                {
                    hzView.Dispatcher.BeginInvoke(new Action(() => hzView.RecalculateActiveLayout()), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                else if (content is GameBypassView gbView)
                {
                    gbView.Dispatcher.BeginInvoke(new Action(() => gbView.RecalculateActiveLayout()), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                else if (content is OnlineFixView ofView)
                {
                    ofView.Dispatcher.BeginInvoke(new Action(() => ofView.RecalculateActiveLayout()), System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
            catch { }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource == this || e.OriginalSource is Border)
            {
                if (e.ClickCount == 2)
                {
                    ToggleMaximizeRestore();
                }
                else if (WindowState == WindowState.Maximized)
                {
                    _mouseDownScreenPoint = e.GetPosition(this);
                }
            }
        }

        #endregion

        public void ToggleCommunityChat()
        {
            if (GlobalChatWidget == null)
                return;

            if (GlobalChatWidget.IsExpanded)
            {
                GlobalChatWidget.Collapse();
            }
            else
            {
                OpenCommunityChat();
            }
        }

        public void OpenCommunityChat()
        {
            if (GlobalChatWidget == null)
                return;

            _unreadMentionCount = 0;
            UpdateUnreadMentionBadge();
            GlobalChatWidget.Visibility = Visibility.Visible;
            GlobalChatWidget.Expand();
        }

        private void CommunityChatPod_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ToggleCommunityChat();
        }

        #region In-App Chat Notification Toast
        private DispatcherTimer? _notificationToastTimer;
        private long? _lastNotificationTargetId;

        private void InitializeChatNotificationListener()
        {
            CommunityChatRealtimeClient.OnMessageReceived -= HandleChatNotification;
            CommunityChatRealtimeClient.OnMessageReceived += HandleChatNotification;
        }

        private void HandleChatNotification(ChatMessage msg)
        {
            Dispatcher.Invoke(async () =>
            {
                if (msg == null || msg.Id <= 0 || string.IsNullOrWhiteSpace(msg.Message)) return;

                // Load current profile
                var profile = await DashboardView.LoadUserProfileForEditingAsync();
                if (profile == null || string.IsNullOrWhiteSpace(profile.DisplayName)) return;

                // Ignore messages from self
                if (string.Equals(msg.DeviceId, profile.DeviceId, StringComparison.OrdinalIgnoreCase)) return;

                string currentName = profile.DisplayName.Trim();
                bool isMentioned = msg.Message.Contains($"@{currentName}", StringComparison.OrdinalIgnoreCase);
                bool isReplied = !string.IsNullOrWhiteSpace(msg.ReplyToSender) &&
                                 string.Equals(msg.ReplyToSender.Trim(), currentName, StringComparison.OrdinalIgnoreCase);

                if (isMentioned && GlobalChatWidget?.IsExpanded != true)
                {
                    _unreadMentionCount++;
                    UpdateUnreadMentionBadge();
                }

                _lastNotificationTargetId = msg.Id;

                string notificationTitle = isReplied
                    ? $"@{msg.SenderName} replied to your message"
                    : $"@{msg.SenderName} mentioned you";

                string notificationBody = msg.Message.Length > 120
                    ? msg.Message.Substring(0, 117) + "..."
                    : msg.Message;

                // Check if application is in system tray mode (hidden or minimized)
                bool isHiddenOrMinimized = Visibility != Visibility.Visible || WindowState == WindowState.Minimized || !IsVisible;

                if (isHiddenOrMinimized)
                {
                    if (SystemTrayPreferences.IsTrayChatNotificationEnabled())
                    {
                        _systemTrayService?.ShowNotification(notificationTitle, notificationBody);
                    }
                    return;
                }

                // Also show desktop notification if window is open but unfocused (user working/gaming elsewhere)
                if (!IsActive && SystemTrayPreferences.IsTrayChatNotificationEnabled())
                {
                    _systemTrayService?.ShowNotification(notificationTitle, notificationBody);
                }

                if (msg.AvatarImage != null)
                {
                    ToastAvatarImage.Source = msg.AvatarImage;
                    ToastAvatarImage.Visibility = Visibility.Visible;
                    ToastAvatarInitial.Visibility = Visibility.Collapsed;
                }
                else
                {
                    ToastAvatarImage.Source = null;
                    ToastAvatarImage.Visibility = Visibility.Collapsed;
                    ToastAvatarInitial.Text = msg.AvatarInitial;
                    ToastAvatarInitial.Visibility = Visibility.Visible;
                }

                ToastTitleText.Text = isReplied
                    ? $"↩ @{msg.SenderName} replied to your message"
                    : $"💬 @{msg.SenderName} mentioned you";

                ToastBodyText.Text = msg.Message.Length > 60 ? msg.Message.Substring(0, 57) + "..." : msg.Message;

                InAppNotificationToast.Visibility = Visibility.Visible;

                _notificationToastTimer?.Stop();
                _notificationToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                _notificationToastTimer.Tick += (s, e) =>
                {
                    _notificationToastTimer?.Stop();
                    InAppNotificationToast.Visibility = Visibility.Collapsed;
                };
                _notificationToastTimer.Start();
            });
        }

        private void InAppNotificationToast_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _notificationToastTimer?.Stop();
            InAppNotificationToast.Visibility = Visibility.Collapsed;

            OpenCommunityChat();
            if (_lastNotificationTargetId.HasValue)
            {
                GlobalChatWidget?.ScrollToAndHighlightMessage(_lastNotificationTargetId.Value);
            }
        }

        private void UpdateUnreadMentionBadge()
        {
            if (UnreadMentionBadge == null || UnreadMentionCountText == null)
                return;

            UnreadMentionBadge.Visibility = _unreadMentionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            UnreadMentionCountText.Text = _unreadMentionCount > 99 ? "99+" : _unreadMentionCount.ToString();
        }

        private void CloseToastBtn_Click(object sender, RoutedEventArgs e)
        {
            _notificationToastTimer?.Stop();
            InAppNotificationToast.Visibility = Visibility.Collapsed;
        }
        #endregion
    }
}
