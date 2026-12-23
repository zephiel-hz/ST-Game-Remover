using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SteamPluginManager.Helpers;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Steam;
using SteamPluginManager.UI.Dialogs;
using SteamPluginManager;
using System.Windows.Input;
using System.Windows.Threading;
using System.Diagnostics;

namespace SteamPluginManager.Views
{
    public partial class GameLibraryDetailView : UserControl
    {
        private readonly GameEntry _game;
        private static readonly HttpClient _httpClient = new HttpClient();
        private DispatcherTimer? _downloadTrackerTimer;
        private long _liveBytesDownloaded = 0;
        private long _totalBytes = 0;
        private double _currentSpeedMBps = 0.0;
        private SteamAppState _currentAppState = SteamAppState.NotInstalled;
        private int _syncCounter = 0;

        private Process? _runningProcess;
        private bool _isGameRunning = false;
        private bool _isPlayStopTransitioning = false;
        private DispatcherTimer? _gameRunningMonitorTimer;
        private HashSet<string>? _cachedGameExeNames;

        public GameLibraryDetailView(GameEntry game)
        {
            InitializeComponent();
            _game = game ?? throw new ArgumentNullException(nameof(game));
            Loaded += GameLibraryDetailView_Loaded;
            Unloaded += GameLibraryDetailView_Unloaded;
        }

        private void GameLibraryDetailView_Unloaded(object sender, RoutedEventArgs e)
        {
            StopDownloadTracker();
            StopGameRunningMonitor();
        }

        private async void GameLibraryDetailView_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                RefreshInstallationState();
                PopulateBasicInfo();
                LoadBackgroundArtwork();
                var detailsTask = LoadDetailsAsync();
                var dlcTask = LoadDlcListAsync();
                await Task.WhenAll(detailsTask, dlcTask);
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Error in loaded event: {ex.Message}");
            }
        }

        private void RefreshInstallationState()
        {
            var progress = SteamHelper.GetGameDownloadProgress(_game.AppId);

            if (progress.ParentAppId.HasValue && !_game.ParentAppId.HasValue)
            {
                _game.ParentAppId = progress.ParentAppId;
                PopulateBasicInfo();
            }

            var playnite = SteamHelper.GetPlayniteInstallStatus(_game.AppId, _game.ParentAppId);
            if (progress.State == SteamAppState.NotInstalled && playnite.State != SteamAppState.NotInstalled)
            {
                progress.State = playnite.State;
                if (string.IsNullOrWhiteSpace(progress.InstallPath))
                    progress.InstallPath = playnite.InstallPath;
            }

            bool hasInstallFolder = !string.IsNullOrWhiteSpace(progress.InstallPath) && Directory.Exists(progress.InstallPath);
            bool isManifestInstalled = (progress.StateFlags & 4) != 0;
            _game.InstallState = progress.State;
            _game.IsRunning = playnite.IsRunning;

            if (progress.State == SteamAppState.Installed || (hasInstallFolder && isManifestInstalled))
            {
                _game.IsInstalled = true;
                _game.InstallationPath = progress.InstallPath;
                StopDownloadTracker();
                ApplyInstalledState(progress.InstallPath);
            }
            else if (progress.State == SteamAppState.Downloading || progress.State == SteamAppState.Paused || progress.State == SteamAppState.Validating)
            {
                // If game files already exist on disk, do not clear IsInstalled
                if (hasInstallFolder)
                {
                    _game.IsInstalled = true;
                    _game.InstallationPath = progress.InstallPath;
                }
                else
                {
                    _game.IsInstalled = false;
                    _game.InstallationPath = progress.InstallPath;
                }
                ApplyDownloadingState(progress);
                StartDownloadTracker();
            }
            else
            {
                // Before marking as not installed, verify directly on disk to prevent transient state issues during game exit / cloud sync
                string? fallbackPath = !string.IsNullOrWhiteSpace(_game.InstallationPath) && Directory.Exists(_game.InstallationPath)
                    ? _game.InstallationPath
                    : SteamHelper.GetGameInstallationPath(_game.AppId, _game.Name);

                if (!string.IsNullOrWhiteSpace(fallbackPath) && Directory.Exists(fallbackPath))
                {
                    _game.IsInstalled = true;
                    _game.InstallationPath = fallbackPath;
                    StopDownloadTracker();
                    ApplyInstalledState(fallbackPath);
                }
                else
                {
                    _game.IsInstalled = false;
                    _game.InstallationPath = null;
                    StopDownloadTracker();
                    ApplyNotInstalledState();
                }
            }
        }

        private void ApplyInstalledState(string? foundPath)
        {
            PlayButton.Visibility = Visibility.Visible;
            InstallButton.Visibility = Visibility.Collapsed;
            DownloadProgressPanel.Visibility = Visibility.Collapsed;

            // Show relevant action buttons when game is installed
            BrowseFilesBtn.Visibility = Visibility.Visible;
            BrowseFilesBtn.IsEnabled = true;
            VerifyFilesBtn.Visibility = Visibility.Visible;
            VerifyFilesBtn.IsEnabled = true;
            CreateShortcutBtn.Visibility = Visibility.Visible;
            CreateShortcutBtn.IsEnabled = true;
            CustomLaunchBtn.Visibility = Visibility.Visible;
            CustomLaunchBtn.IsEnabled = true;
            CustomLaunchBtn.ToolTip = "Edit the launch entries Steam uses for this game";
            UninstallBtn.Visibility = Visibility.Visible;

            InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 16, 185, 129));
            InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            InstalledStatusText.Text = "INSTALLED";
            InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            InstalledStatusIcon.Text = "▶";
            InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));

            InstallLocationPanel.Visibility = Visibility.Visible;
            InstallPathText.Text = foundPath ?? "-";
            if (_game.ParentAppId.HasValue)
            {
                InstallPathText.ToolTip = $"Installed under Base Game (AppID: {_game.ParentAppId.Value})\nPath: {foundPath}";
            }
            SpecInstallPath.Text = foundPath ?? "-";

            UpdateCustomLaunchVisualState();

            // Cache game executable names in background for fast process matching
            if (_cachedGameExeNames == null && !string.IsNullOrWhiteSpace(foundPath))
            {
                Task.Run(() =>
                {
                    var names = GameProcessService.GetGameExecutableNames(foundPath);
                    Dispatcher.Invoke(() => _cachedGameExeNames = names);
                });
            }

            StartGameRunningMonitor();
            CheckAndUpdateRunningState();
        }

        private void ApplyNotInstalledState()
        {
            StopGameRunningMonitor();
            _isGameRunning = false;

            PlayButton.Visibility = Visibility.Collapsed;
            InstallButton.Visibility = Visibility.Visible;
            DownloadProgressPanel.Visibility = Visibility.Collapsed;

            // Completely hide unneeded buttons when not installed to eliminate clutter
            BrowseFilesBtn.Visibility = Visibility.Collapsed;
            VerifyFilesBtn.Visibility = Visibility.Collapsed;
            CreateShortcutBtn.Visibility = Visibility.Collapsed;
            CustomLaunchBtn.Visibility = Visibility.Visible;
            CustomLaunchBtn.IsEnabled = true;
            CustomLaunchBtn.ToolTip = "Edit the launch entries Steam uses for this game, even before installation";
            UninstallBtn.Visibility = Visibility.Collapsed;

            InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 156, 163, 175));
            InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(156, 163, 175));
            InstalledStatusText.Text = "NOT INSTALLED";
            InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(156, 163, 175));
            InstalledStatusIcon.Text = "📥";
            InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(156, 163, 175));

            InstallLocationPanel.Visibility = Visibility.Collapsed;
            SpecInstallPath.Text = "Not Installed";
            UpdateCustomLaunchVisualState();
        }

        private void ApplyDownloadingState(SteamDownloadProgress progress)
        {
            StopGameRunningMonitor();
            _isGameRunning = false;

            PlayButton.Visibility = Visibility.Collapsed;
            InstallButton.Visibility = Visibility.Collapsed;
            DownloadProgressPanel.Visibility = Visibility.Visible;

            // Keep Steam launch and uninstall actions available while download progress is active.
            BrowseFilesBtn.Visibility = Visibility.Collapsed;
            VerifyFilesBtn.Visibility = Visibility.Collapsed;
            CreateShortcutBtn.Visibility = Visibility.Collapsed;
            CustomLaunchBtn.Visibility = Visibility.Visible;
            CustomLaunchBtn.IsEnabled = true;
            CustomLaunchBtn.ToolTip = "Edit the launch entries Steam uses for this game";
            CustomLaunchIndicatorBadge.Visibility = Visibility.Collapsed;
            UninstallBtn.Visibility = Visibility.Visible;

            InstallLocationPanel.Visibility = Visibility.Collapsed;
            SpecInstallPath.Text = progress.State == SteamAppState.Paused ? "Download Paused" : "Downloading...";

            _totalBytes = progress.BytesTotal;
            _currentAppState = progress.State;
            UpdateCustomLaunchVisualState();

            if (progress.BytesDownloaded > _liveBytesDownloaded || _liveBytesDownloaded == 0)
            {
                _liveBytesDownloaded = progress.BytesDownloaded;
            }

            if (progress.State == SteamAppState.Downloading && progress.DownloadRateMBps > 0.05)
            {
                _currentSpeedMBps = progress.DownloadRateMBps;
            }

            UpdateDownloadPanelStatus(progress.State);
            UpdateDownloadProgressUI();
        }

        private void UpdateDownloadPanelStatus(SteamAppState state)
        {
            _currentAppState = state;
            if (state == SteamAppState.Paused)
            {
                InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 234, 179, 8));
                InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(234, 179, 8));
                InstalledStatusText.Text = "DOWNLOAD PAUSED";
                InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(250, 204, 21));
                InstalledStatusIcon.Text = "\uE769";
                InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(250, 204, 21));

                DownloadStatusIcon.Text = "\uE769";
                DownloadStatusLabel.Text = "Download paused on Steam";
            }
            else if (state == SteamAppState.Validating)
            {
                InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 168, 85, 247));
                InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(168, 85, 247));
                InstalledStatusText.Text = "VALIDATING FILES";
                InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252));
                InstalledStatusIcon.Text = "\uE72C";
                InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252));

                DownloadStatusIcon.Text = "\uE72C";
                DownloadStatusLabel.Text = "Validating files on Steam...";
            }
            else
            {
                InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 2, 132, 199));
                InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(2, 132, 199));
                InstalledStatusText.Text = "DOWNLOADING";
                InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
                InstalledStatusIcon.Text = "\uE896";
                InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));

                DownloadStatusIcon.Text = "\uE896";
                DownloadStatusLabel.Text = "Downloading via Steam...";
            }
        }

        private void UpdateDownloadProgressUI()
        {
            double pct = _totalBytes > 0
                ? Math.Min(100.0, Math.Round((double)_liveBytesDownloaded / _totalBytes * 100.0, 1))
                : 0.0;

            DownloadProgressBar.Value = pct;
            DownloadPercentText.Text = $"{pct:F1}%";
            DownloadBytesText.Text = $"{SteamDownloadProgress.FormatBytes(_liveBytesDownloaded)} / {SteamDownloadProgress.FormatBytes(_totalBytes)}";

            if (_currentAppState == SteamAppState.Paused)
            {
                DownloadSpeedText.Text = "• PAUSED";
                DownloadSpeedText.Foreground = new SolidColorBrush(Color.FromRgb(250, 204, 21));
                DownloadEtaText.Text = "";
            }
            else if (_currentAppState == SteamAppState.Validating)
            {
                DownloadSpeedText.Text = "• VALIDATING";
                DownloadSpeedText.Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252));
                DownloadEtaText.Text = "";
            }
            else if (_currentSpeedMBps > 0.05)
            {
                DownloadSpeedText.Text = $"• ↓ {_currentSpeedMBps:F1} MB/s";
                DownloadSpeedText.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));

                long remaining = Math.Max(0, _totalBytes - _liveBytesDownloaded);
                double bytesPerSec = _currentSpeedMBps * 1024.0 * 1024.0;
                if (bytesPerSec > 0 && remaining > 0)
                {
                    var eta = TimeSpan.FromSeconds(remaining / bytesPerSec);
                    if (eta.TotalHours >= 1)
                    {
                        DownloadEtaText.Text = $"• ETA: {(int)eta.TotalHours}h {eta.Minutes}m";
                    }
                    else
                    {
                        DownloadEtaText.Text = $"• ETA: {eta.Minutes}m {eta.Seconds:D2}s";
                    }
                }
                else
                {
                    DownloadEtaText.Text = "";
                }
            }
            else
            {
                DownloadSpeedText.Text = "• STARTING...";
                DownloadSpeedText.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
                DownloadEtaText.Text = "";
            }
        }

        private void StartDownloadTracker()
        {
            if (_downloadTrackerTimer == null)
            {
                _downloadTrackerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _downloadTrackerTimer.Tick += (s, e) =>
                {
                    try
                    {
                        _syncCounter++;

                        // 1. Every 2 seconds, check Steam manifest & logs for state changes
                        if (_syncCounter >= 2)
                        {
                            _syncCounter = 0;
                            var p = SteamHelper.GetGameDownloadProgress(_game.AppId);
                            if (p.State == SteamAppState.Installed)
                            {
                                RefreshInstallationState();
                                return;
                            }

                            if (p.State == SteamAppState.NotInstalled && _liveBytesDownloaded == 0)
                            {
                                RefreshInstallationState();
                                return;
                            }

                            if (p.BytesDownloaded > _liveBytesDownloaded)
                            {
                                _liveBytesDownloaded = p.BytesDownloaded;
                            }
                            _totalBytes = p.BytesTotal;
                            _currentAppState = p.State;
                            UpdateDownloadPanelStatus(p.State);
                        }

                        // 2. Real-time sub-second traffic tracking
                        if (_currentAppState == SteamAppState.Downloading)
                        {
                            (double speedMBps, long bytesDelta) = SteamProcessMonitor.SampleDownloadTraffic();
                            if (speedMBps > 0.05)
                            {
                                _currentSpeedMBps = speedMBps;
                                _liveBytesDownloaded += bytesDelta;
                                _liveBytesDownloaded = Math.Min(_totalBytes, _liveBytesDownloaded);
                            }
                            else
                            {
                                // Fallback: check log download rate
                                double logMbps = SteamHelper.GetLiveDownloadRateMbps();
                                if (logMbps > 0.05)
                                {
                                    double logMBps = (logMbps * 1_000_000.0) / (8.0 * 1024.0 * 1024.0);
                                    _currentSpeedMBps = logMBps;
                                    long logBytesSec = (long)((logMbps * 1_000_000.0) / 8.0);
                                    _liveBytesDownloaded += logBytesSec;
                                    _liveBytesDownloaded = Math.Min(_totalBytes, _liveBytesDownloaded);
                                }
                                else
                                {
                                    _currentSpeedMBps = 0.0;
                                }
                            }
                        }
                        else
                        {
                            _currentSpeedMBps = 0.0;
                        }

                        UpdateDownloadProgressUI();
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[GameLibraryDetailView] Download tracker tick error: {ex.Message}");
                    }
                };
            }

            if (!_downloadTrackerTimer.IsEnabled)
            {
                _syncCounter = 0;
                _downloadTrackerTimer.Start();
            }
        }

        private void StopDownloadTracker()
        {
            _downloadTrackerTimer?.Stop();
        }

        private void PopulateBasicInfo()
        {
            GameTitleText.Text = _game.Name;
            HeroAppIdText.Text = $"AppID: {_game.AppId}";

            if (!string.IsNullOrWhiteSpace(_game.Genre) && _game.Genre != "Loading...")
            {
                HeroGenreText.Text = _game.Genre;
                HeroGenreBorder.Visibility = Visibility.Visible;
            }
            else
            {
                HeroGenreBorder.Visibility = Visibility.Collapsed;
            }

            if (_game.ParentAppId.HasValue)
            {
                string? parentName = CacheManager.GetGameName(_game.ParentAppId.Value, "en");
                HeroBaseGameText.Text = !string.IsNullOrWhiteSpace(parentName)
                    ? $"Base Game: {parentName}"
                    : $"Base Game: {_game.ParentAppId.Value}";
                HeroBaseGameBorder.Visibility = Visibility.Visible;
            }
            else
            {
                HeroBaseGameBorder.Visibility = Visibility.Collapsed;
            }

            SpecLuaPath.Text = string.IsNullOrWhiteSpace(_game.FilePath) ? "Not available" : _game.FilePath;
        }

        private void LoadBackgroundArtwork()
        {
            try
            {
                string thumbnailCacheFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SteamPluginManager",
                    "ThumbnailCache");
                Directory.CreateDirectory(thumbnailCacheFolder);

                var (cachedHero, _) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(
                    _game.AppId,
                    thumbnailCacheFolder,
                    _game.ParentAppId);

                if (cachedHero != null)
                {
                    SetHeroImageFromFile(cachedHero);
                }
                else
                {
                    string legacyImagesDir = Path.Combine(CacheManager.CacheDirectory, "Images");
                    var (legacyHero, _) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(
                        _game.AppId,
                        legacyImagesDir,
                        _game.ParentAppId);

                    if (legacyHero != null)
                    {
                        SetHeroImageFromFile(legacyHero);
                    }
                    else if (!string.IsNullOrWhiteSpace(_game.ScreenshotUrl) && File.Exists(_game.ScreenshotUrl))
                    {
                        SetHeroImageFromFile(_game.ScreenshotUrl);
                    }
                }

                if (SharedHttpClient.IsHighResHeroCachePath(cachedHero))
                {
                    Logger.Log($"[GameLibraryDetailView] Using cached hero artwork for '{_game.Name}' ({_game.AppId})");
                    return;
                }

                int targetAppId = _game.AppId;
                int? parentAppId = _game.ParentAppId;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (heroPath, _) = await SharedHttpClient.EnsureHeroAndLogoCachedAsync(
                            targetAppId,
                            thumbnailCacheFolder,
                            parentAppId).ConfigureAwait(false);

                        if (!string.IsNullOrEmpty(heroPath) && !string.Equals(heroPath, cachedHero, StringComparison.OrdinalIgnoreCase))
                        {
                            Dispatcher.Invoke(() => SetHeroImageFromFile(heroPath));
                            Logger.Log($"[GameLibraryDetailView] Downloaded & cached hero artwork for '{_game.Name}' ({targetAppId})");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[GameLibraryDetailView] Background hero fetch error: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Background image error: {ex.Message}");
            }
        }

        private void SetHeroImageFromFile(string filePath)
        {
            try
            {
                var bmp = SharedHttpClient.LoadFrozenBitmap(filePath);
                if (bmp != null)
                    BackgroundHeroImage.Source = bmp;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Error setting hero image from {filePath}: {ex.Message}");
            }
        }

        private async Task LoadDetailsAsync()
        {
            try
            {
                // 1. Try from local cache first
                string? cachedDesc = CacheManager.GetGameDescription(_game.AppId, "en");
                string? cachedRelease = CacheManager.GetGameReleaseDate(_game.AppId);
                string? cachedPub = CacheManager.GetGamePublisher(_game.AppId);
                string? cachedDrm = CacheManager.GetGameDRM(_game.AppId);
                string? cachedAntiCheat = CacheManager.GetGameAntiCheat(_game.AppId);

                // If sub-DLC has no description in cache, check parent game cache as fallback
                if (string.IsNullOrWhiteSpace(cachedDesc) && _game.ParentAppId.HasValue)
                {
                    cachedDesc = CacheManager.GetGameDescription(_game.ParentAppId.Value, "en");
                    cachedRelease ??= CacheManager.GetGameReleaseDate(_game.ParentAppId.Value);
                    cachedPub ??= CacheManager.GetGamePublisher(_game.ParentAppId.Value);
                    cachedDrm ??= CacheManager.GetGameDRM(_game.ParentAppId.Value);
                    cachedAntiCheat ??= CacheManager.GetGameAntiCheat(_game.ParentAppId.Value);
                }

                if (!string.IsNullOrWhiteSpace(cachedDesc))
                {
                    ApplyDetailsUI(cachedDesc, cachedRelease, cachedPub, cachedDrm, cachedAntiCheat);
                    return; // Loaded instantly from cache!
                }

                // 2. Fetch from Steam Store API (Only when not in cache)
                int fetchAppId = _game.AppId;
                string url = $"https://store.steampowered.com/api/appdetails?appids={fetchAppId}&l=english";
                string json;
                try
                {
                    json = await _httpClient.GetStringAsync(url);
                }
                catch
                {
                    if (_game.ParentAppId.HasValue)
                    {
                        fetchAppId = _game.ParentAppId.Value;
                        url = $"https://store.steampowered.com/api/appdetails?appids={fetchAppId}&l=english";
                        json = await _httpClient.GetStringAsync(url);
                    }
                    else
                    {
                        throw;
                    }
                }

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(fetchAppId.ToString(), out var appProp) &&
                    appProp.TryGetProperty("success", out var successProp) && successProp.GetBoolean() &&
                    appProp.TryGetProperty("data", out var data))
                {
                    string desc = "";
                    if (data.TryGetProperty("short_description", out var shortDesc))
                    {
                        desc = shortDesc.GetString() ?? "";
                    }
                    else if (data.TryGetProperty("detailed_description", out var detailedDesc))
                    {
                        desc = System.Text.RegularExpressions.Regex.Replace(detailedDesc.GetString() ?? "", "<.*?>", string.Empty);
                    }

                    string releaseDate = "";
                    if (data.TryGetProperty("release_date", out var releaseObj) && releaseObj.TryGetProperty("date", out var dateProp))
                    {
                        releaseDate = dateProp.GetString() ?? "";
                    }

                    string publisher = "";
                    if (data.TryGetProperty("publishers", out var pubArr) && pubArr.ValueKind == JsonValueKind.Array && pubArr.GetArrayLength() > 0)
                    {
                        var firstPub = pubArr[0];
                        publisher = firstPub.ValueKind == JsonValueKind.String ? firstPub.GetString() ?? "" : firstPub.ToString();
                    }

                    string drm = "";
                    if (data.TryGetProperty("drm_notice", out var drmNotice))
                    {
                        drm = drmNotice.GetString() ?? "";
                    }

                    string antiCheat = "";
                    if (data.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                    {
                        var acList = new List<string>();
                        foreach (var cat in cats.EnumerateArray())
                        {
                            if (cat.TryGetProperty("description", out var catDesc))
                            {
                                string? text = catDesc.GetString();
                                if (text != null && (text.Contains("Anti-Cheat") || text.Contains("VAC")))
                                {
                                    acList.Add(text);
                                }
                            }
                        }
                        if (acList.Count > 0) antiCheat = string.Join(", ", acList);
                    }

                    CacheManager.SaveGameDetails(_game.AppId, desc, _game.ScreenshotUrl ?? "", releaseDate, publisher, drm, antiCheat, "en");
                    ApplyDetailsUI(desc, releaseDate, publisher, drm, antiCheat);
                }
                else
                {
                    // Fallback to parent if primary app has no data
                    if (_game.ParentAppId.HasValue && fetchAppId != _game.ParentAppId.Value)
                    {
                        string pUrl = $"https://store.steampowered.com/api/appdetails?appids={_game.ParentAppId.Value}&l=english";
                        var pJson = await _httpClient.GetStringAsync(pUrl);
                        using var pDoc = JsonDocument.Parse(pJson);
                        if (pDoc.RootElement.TryGetProperty(_game.ParentAppId.Value.ToString(), out var pAppProp) &&
                            pAppProp.TryGetProperty("success", out var pSuccess) && pSuccess.GetBoolean() &&
                            pAppProp.TryGetProperty("data", out var pData))
                        {
                            string pDesc = pData.TryGetProperty("short_description", out var sd) ? sd.GetString() ?? "" : "";
                            CacheManager.SaveGameDetails(_game.AppId, pDesc, _game.ScreenshotUrl ?? "", "", "", "", "", "en");
                            ApplyDetailsUI(pDesc, "", "", "", "");
                            return;
                        }
                    }
                    GameDescriptionText.Text = "No description available for this title.";
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Failed to load details: {ex.Message}");
                if (string.IsNullOrWhiteSpace(GameDescriptionText.Text) || GameDescriptionText.Text == "Loading game description...")
                {
                    GameDescriptionText.Text = "No description available for this title.";
                }
            }
        }

        private void ApplyDetailsUI(string? desc, string? releaseDate, string? publisher, string? drm, string? antiCheat)
        {
            Dispatcher.Invoke(() =>
            {
                GameDescriptionText.Text = string.IsNullOrWhiteSpace(desc) ? "No description available for this title." : desc;
                SpecReleaseDate.Text = string.IsNullOrWhiteSpace(releaseDate) ? "-" : releaseDate;
                SpecPublisher.Text = string.IsNullOrWhiteSpace(publisher) ? "-" : publisher;
                SpecDrm.Text = string.IsNullOrWhiteSpace(drm) ? "Standard Steam DRM" : drm;
                SpecAntiCheat.Text = string.IsNullOrWhiteSpace(antiCheat) ? "None reported" : antiCheat;
            });
        }

        private async Task LoadDlcListAsync()
        {
            try
            {
                // 1. INSTANT LOCAL CACHE DISPLAY (0ms)
                var rawCachedDlc = CacheManager.GetCachedDlcItems(_game.AppId);
                if ((rawCachedDlc == null || rawCachedDlc.Count == 0) && _game.ParentAppId.HasValue)
                {
                    rawCachedDlc = CacheManager.GetCachedDlcItems(_game.ParentAppId.Value);
                }
                var cachedDlc = rawCachedDlc != null
                    ? SupabaseDlcService.FilterValidDlcItems(rawCachedDlc, _game.AppId, _game.Name)
                    : null;

                if (cachedDlc != null && cachedDlc.Count > 0)
                {
                    ApplyDlcListUI(cachedDlc);
                }

                // 2. BACKGROUND FRESH FETCH FROM SUPABASE (with lazy .lua storage fallback)
                var dlcItems = await SupabaseDlcService.GetOrFetchDlcItemsAsync(_game.AppId, baseGameName: _game.Name);
                if ((dlcItems == null || dlcItems.Count == 0) && _game.ParentAppId.HasValue)
                {
                    dlcItems = await SupabaseDlcService.GetOrFetchDlcItemsAsync(_game.ParentAppId.Value, baseGameName: _game.Name);
                }

                if (dlcItems != null && dlcItems.Count > 0)
                {
                    CacheManager.SaveCachedDlcItems(_game.AppId, dlcItems);
                    ApplyDlcListUI(dlcItems);
                }
                else if (cachedDlc == null || cachedDlc.Count == 0)
                {
                    ApplyDlcListUI(new List<DLCItem>());
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Error loading DLCs: {ex.Message}");
            }
        }

        private void ApplyDlcListUI(List<DLCItem> dlcItems)
        {
            Dispatcher.Invoke(() =>
            {
                if (dlcItems != null && dlcItems.Count > 0)
                {
                    DlcItemsControl.ItemsSource = dlcItems;
                    DlcCountBadge.Text = $"{dlcItems.Count} DLCs";
                    NoDlcPlaceholder.Visibility = Visibility.Collapsed;
                }
                else
                {
                    DlcItemsControl.ItemsSource = null;
                    DlcCountBadge.Text = "0 DLCs";
                    NoDlcPlaceholder.Visibility = Visibility.Visible;
                }
            });
        }

        #region Game Running State & Process Monitoring

        private void StartGameRunningMonitor()
        {
            if (_gameRunningMonitorTimer == null)
            {
                _gameRunningMonitorTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1.5)
                };
                _gameRunningMonitorTimer.Tick += GameRunningMonitorTimer_Tick;
            }

            if (!_gameRunningMonitorTimer.IsEnabled)
            {
                _gameRunningMonitorTimer.Start();
            }
        }

        private void StopGameRunningMonitor()
        {
            _gameRunningMonitorTimer?.Stop();
        }

        private void GameRunningMonitorTimer_Tick(object? sender, EventArgs e)
        {
            CheckAndUpdateRunningState();
        }

        private void CheckAndUpdateRunningState()
        {
            if (_isPlayStopTransitioning)
                return;

            if (!_game.IsInstalled)
            {
                if (_isGameRunning) SetRunningVisualState(false);
                return;
            }

            bool isRunning = GameProcessService.IsGameRunning(
                _game.AppId,
                _game.ParentAppId,
                _game.InstallationPath,
                _runningProcess,
                _cachedGameExeNames
            );

            if (isRunning != _isGameRunning)
            {
                SetRunningVisualState(isRunning);
            }
        }

        private void SetRunningVisualState(bool isRunning)
        {
            _isGameRunning = isRunning;
            if (isRunning)
            {
                // STOP State
                if (TryFindResource("LauncherPrimaryStopButton") is Style stopStyle)
                {
                    PlayButton.Style = stopStyle;
                }
                PlayButtonIcon.Text = "⏹";
                PlayButtonText.Text = "Stop";
                PlayButton.ToolTip = "Stop running game";
                PlayButton.IsEnabled = true;

                // Keep launch options visible, but do not modify Steam while the game is running.
                VerifyFilesBtn.Visibility = Visibility.Collapsed;
                CustomLaunchBtn.Visibility = Visibility.Visible;
                CustomLaunchBtn.IsEnabled = false;
                CustomLaunchBtn.ToolTip = "Close the game before editing launch options";
                CustomLaunchIndicatorBadge.Visibility = Visibility.Collapsed;
                UninstallBtn.Visibility = Visibility.Collapsed;

                // Status badge
                InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 59, 130, 246));
                InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
                InstalledStatusText.Text = "RUNNING";
                InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(96, 165, 250));
                InstalledStatusIcon.Text = "⚡";
                InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(96, 165, 250));
            }
            else
            {
                // PLAY State
                if (TryFindResource("LauncherPrimaryPlayButton") is Style playStyle)
                {
                    PlayButton.Style = playStyle;
                }
                PlayButtonIcon.Text = "▶";
                PlayButtonText.Text = "Play";
                PlayButton.IsEnabled = true;

                // Restore actions when game stops
                VerifyFilesBtn.Visibility = Visibility.Visible;
                CustomLaunchBtn.Visibility = Visibility.Visible;
                CustomLaunchBtn.IsEnabled = true;
                CustomLaunchBtn.ToolTip = "Edit the launch entries Steam uses for this game";
                UninstallBtn.Visibility = Visibility.Visible;

                // Status badge
                InstalledStatusBadge.Background = new SolidColorBrush(Color.FromArgb(45, 16, 185, 129));
                InstalledStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                InstalledStatusText.Text = "INSTALLED";
                InstalledStatusText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                InstalledStatusIcon.Text = "▶";
                InstalledStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));

                UpdateCustomLaunchVisualState();
            }
        }

        #endregion

        #region User Actions

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToGameLibrary();
        }

        private async void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isPlayStopTransitioning)
                return;

            _isPlayStopTransitioning = true;
            PlayButton.IsEnabled = false;
            BigPictureMotion.SetSpinning(PlayButtonSpinner, PlayButtonSpinnerRotate, true, PlayButtonIcon);
            StopGameRunningMonitor();

            try
            {
                if (_isGameRunning)
                {
                    PlayButtonText.Text = "Stopping...";
                    await Task.Run(() =>
                    {
                        GameProcessService.StopGame(
                            _game.AppId,
                            _game.ParentAppId,
                            _game.InstallationPath,
                            _runningProcess,
                            _cachedGameExeNames
                        );
                        _runningProcess = null;
                    });

                    PlayButtonText.Text = "Waiting for exit...";
                    await GameProcessService.WaitForRunningStateAsync(
                        _game.AppId,
                        _game.ParentAppId,
                        _game.InstallationPath,
                        expectedRunning: false,
                        TimeSpan.FromSeconds(12),
                        _cachedGameExeNames);
                }
                else
                {
                    PlayButtonText.Text = "Checking game folder...";
                    var progress = new Progress<string>(status =>
                    {
                        if (!string.IsNullOrWhiteSpace(status))
                            PlayButtonText.Text = status;
                    });

                    var (success, msg) = await Task.Run(() =>
                        GameProcessService.LaunchGame(_game.AppId, _game.ParentAppId, _game.InstallationPath, progress));

                    if (!success)
                    {
                        ModernMessageBox.Show($"Failed to launch game: {msg}", "Launch Error", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    _runningProcess = null;
                    PlayButtonText.Text = "Waiting for game...";
                    await GameProcessService.WaitForRunningStateAsync(
                        _game.AppId,
                        _game.ParentAppId,
                        _game.InstallationPath,
                        expectedRunning: true,
                        TimeSpan.FromSeconds(25),
                        _cachedGameExeNames);
                }
            }
            finally
            {
                _isPlayStopTransitioning = false;
                BigPictureMotion.SetSpinning(PlayButtonSpinner, PlayButtonSpinnerRotate, false, PlayButtonIcon);
                if (this.IsLoaded)
                {
                    CheckAndUpdateRunningState();
                    PlayButton.IsEnabled = true;
                    StartGameRunningMonitor();
                }
            }
        }

        private void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            string msg = $"[GameLibraryDetailView] Clicked Install button for '{_game.Name}' (AppID: {_game.AppId})";
            System.Diagnostics.Debug.WriteLine(msg);
            Logger.Log(msg);

            SteamHelper.InstallGame(_game.AppId);
            StartDownloadTracker();
        }

        private void OpenSteamDownloads_Click(object sender, RoutedEventArgs e)
        {
            SteamHelper.OpenSteamDownloads();
        }

        private void BrowseFiles_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_game.InstallationPath))
            {
                SteamHelper.OpenGameFolder(_game.InstallationPath);
            }
        }

        private void VerifyFiles_Click(object sender, RoutedEventArgs e)
        {
            SteamHelper.VerifyGame(_game.AppId);
        }

        private void StorePage_Click(object sender, RoutedEventArgs e)
        {
            SteamHelper.OpenSteamStore(_game.AppId);
        }

        private void SteamDb_Click(object sender, RoutedEventArgs e)
        {
            SteamHelper.OpenSteamDb(_game.AppId);
        }

        private void CreateShortcut_Click(object sender, RoutedEventArgs e)
        {
            var (success, msg) = GameProcessService.CreateDesktopShortcut(_game.AppId, _game.Name);
            if (success)
            {
                ModernMessageBox.Show(msg, "Shortcut Created", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                ModernMessageBox.Show(msg, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CustomLaunch_Click(object sender, RoutedEventArgs e)
        {
            OpenCustomLaunchDialog();
        }

        private void CustomLaunchIndicatorBadge_Click(object sender, MouseButtonEventArgs e)
        {
            OpenCustomLaunchDialog();
        }

        private void OpenCustomLaunchDialog()
        {
            try
            {
                var window = Window.GetWindow(this);
                var dialog = new CustomLaunchDialog(_game)
                {
                    Owner = window
                };

                dialog.ShowDialog();

                if (dialog.ConfigChanged)
                {
                    UpdateCustomLaunchVisualState();
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Error opening custom launch dialog: {ex.Message}");
                ModernMessageBox.Show(
                    $"Steam launch options could not be opened: {ex.Message}",
                    "Launch Options Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void UpdateCustomLaunchVisualState()
        {
            try
            {
                bool isCustomActive = SteamLaunchOptionsService.Shared.IsModified(_game.AppId);

                if (isCustomActive)
                {
                    CustomLaunchBtn.Visibility = Visibility.Visible;
                    CustomLaunchIndicatorBadge.Visibility = Visibility.Visible;
                    CustomLaunchBadgeText.Text = "Steam launch edited";
                    CustomLaunchActiveDot.Visibility = Visibility.Visible;
                    CustomLaunchBtnText.Text = "Launch Options";

                    if (!_isGameRunning)
                    {
                        PlayButton.ToolTip = $"Launch {_game.Name} with its edited Steam launch options";
                    }
                }
                else
                {
                    CustomLaunchBtn.Visibility = Visibility.Visible;
                    CustomLaunchIndicatorBadge.Visibility = Visibility.Collapsed;
                    CustomLaunchActiveDot.Visibility = Visibility.Collapsed;
                    CustomLaunchBtnText.Text = "Launch Options";

                    if (!_isGameRunning)
                    {
                        PlayButton.ToolTip = "Launch game using Steam's current launch entries";
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryDetailView] Error updating custom launch UI: {ex.Message}");
            }
        }

        private void UninstallGame_Click(object sender, RoutedEventArgs e)
        {
            var result = ModernMessageBox.Show($"Are you sure you want to uninstall {_game.Name} via Steam?\n\nThis will also cleanly remove leftover files and the game installation folder.", "Uninstall Game", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                string? gameFolder = SteamHelper.GetGameInstallationPath(_game.AppId, _game.Name);
                int appId = _game.AppId;

                SteamHelper.UninstallGame(appId);

                _ = Task.Run(async () =>
                {
                    Logger.Log($"[GameLibraryDetailView] Waiting for Steam uninstall of {appId} ({_game.Name})...");
                    var sw = Stopwatch.StartNew();
                    var timeout = TimeSpan.FromMinutes(10);
                    bool uninstalled = false;

                    // Initial wait for Steam protocol to trigger
                    await Task.Delay(2500);

                    while (sw.Elapsed < timeout)
                    {
                        if (!SteamHelper.IsSteamAppInstalled(appId))
                        {
                            uninstalled = true;
                            break;
                        }
                        await Task.Delay(1500);
                    }

                    if (uninstalled)
                    {
                        Logger.Log($"[GameLibraryDetailView] Steam reported uninstall complete for AppID {appId}. Cleaning leftover folder: {gameFolder}");
                        if (!string.IsNullOrEmpty(gameFolder) && Directory.Exists(gameFolder))
                        {
                            SteamHelper.DeleteGameFolderCleanly(gameFolder);
                        }

                        // Clean tracking records
                        OnlineFixTrackerService.DeleteInstallRecord(appId);
                        OnlineFixTrackerService.DeleteBypassRecord(appId);

                        Logger.Log($"[GameLibraryDetailView] Game {appId} uninstalled and folder cleaned.");
                    }
                    else
                    {
                        Logger.Log($"[GameLibraryDetailView] Timed out waiting for Steam uninstall of {appId}.");
                    }

                    Dispatcher.Invoke(() =>
                    {
                        RefreshInstallationState();
                        WindowNavigator.RefreshGameList();
                    });
                });
            }
        }

        private void RemoveFromLibrary_Click(object sender, RoutedEventArgs e)
        {
            var result = ModernMessageBox.Show(
                $"Remove '{_game.Name}' from your Steam library?",
                "Remove from Library",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    // Cleanly delete all candidate Lua files (both stplug-in and lua folders) and associated manifests
                    SteamHelper.DeleteGameUnlockerFilesCleanly(_game.AppId, _game.FilePath);

                    // Remove from active Games collection immediately so UI updates instantly
                    var mw = WindowNavigator.GetMainWindow();
                    if (mw?.Games != null)
                    {
                        var entry = System.Linq.Enumerable.FirstOrDefault(mw.Games, g => g.AppId == _game.AppId);
                        if (entry != null)
                        {
                            mw.Games.Remove(entry);
                        }
                    }

                    ModernMessageBox.Show($"Removed '{_game.Name}' from your library.", "Removed from Library", MessageBoxButton.OK, MessageBoxImage.Information);

                    WindowNavigator.RefreshGameLibraryView();
                    WindowNavigator.NavigateToGameLibrary();
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show($"Failed to delete file: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        #endregion
    }
}
