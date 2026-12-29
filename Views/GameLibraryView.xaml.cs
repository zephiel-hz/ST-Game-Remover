using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SteamPluginManager.Helpers;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Parsing;
using SteamPluginManager.Services.Security;
using SteamPluginManager.Services.Steam;
using SteamPluginManager.UI.Dialogs;

namespace SteamPluginManager.Views
{
    public partial class GameLibraryView : UserControl
    {
        private MainWindow? _mainWindow;
        private string _lastSearchTerm = "";
        private ScrollViewer? _cardsScrollViewer;
        private bool _isInitialized = false;
        private bool _isAdmin = false;
        private bool _isUpdatingSearchBox = false;
        private bool _isUpdatingSelectionBatch = false;
        private string _selectedCategory = "All";
        private GameEntry? _selectedHeroGame;
        private bool _isHeroGameRunning = false;
        private int _transitioningHeroAppId = 0;
        private HashSet<string>? _cachedHeroExeNames;
        private CancellationTokenSource? _heroLoadCts;
        private CancellationTokenSource? _portraitLoadCts;

        public ObservableCollection<GameEntry> FilteredGames { get; } = new();

        // Long-press / Hold gesture for selection mode
        private readonly DispatcherTimer _holdTimer = new();
        private DispatcherTimer? _collectionChangedDebounceTimer;
        private DispatcherTimer? _searchDebounceTimer;
        private DispatcherTimer? _heroStateTimer;
        private GameEntry? _holdTargetGame;
        private Border? _holdTargetBorder;
        private Point _holdStartPoint;
        private bool _isHoldTriggered;

        private static string ImagesCacheDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager", "ThumbnailCache");

        public static readonly DependencyProperty IsSelectionModeProperty =
            DependencyProperty.Register(
                nameof(IsSelectionMode),
                typeof(bool),
                typeof(GameLibraryView),
                new PropertyMetadata(false, OnIsSelectionModeChanged));

        public bool IsSelectionMode
        {
            get => (bool)GetValue(IsSelectionModeProperty);
            set => SetValue(IsSelectionModeProperty, value);
        }

        private static void OnIsSelectionModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is GameLibraryView view)
            {
                view.UpdateInfoPanel(autoExitIfEmpty: false);
            }
        }

        public GameLibraryView()
        {
            InitializeComponent();
            _holdTimer.Interval = TimeSpan.FromMilliseconds(450);
            _holdTimer.Tick += HoldTimer_Tick;
            Loaded += GameLibraryView_Loaded;
            Unloaded += GameLibraryView_Unloaded;
        }

        private void GameLibraryView_Loaded(object sender, RoutedEventArgs e)
        {
            LoadGameLibrary();
            StartHeroStateTimer();
            App.LanguageChanged += LanguageChanged_Handler;
        }

        private void GameLibraryView_Unloaded(object sender, RoutedEventArgs e)
        {
            CancelHoldGesture();
            _collectionChangedDebounceTimer?.Stop();
            _searchDebounceTimer?.Stop();
            _heroStateTimer?.Stop();
            _heroLoadCts?.Cancel();
            _portraitLoadCts?.Cancel();
            _cardsScrollViewer = null;
            App.LanguageChanged -= LanguageChanged_Handler;

            if (_mainWindow?.Games != null)
            {
                _mainWindow.Games.CollectionChanged -= Games_CollectionChanged;
            }
        }

        private void LanguageChanged_Handler(object? sender, EventArgs e)
        {
            RefreshLanguageUI();
        }

        public async Task RefreshAsync()
        {
            if (_mainWindow != null)
            {
                await _mainWindow.RefreshGameListAsync();
            }

            await RefreshInstallationStatusAsync();

            if (_mainWindow != null)
            {
                ApplyCollectionFilters();
                UpdateInfoPanel();
            }
            else
            {
                LoadGameLibrary();
            }
        }

        public void Refresh()
        {
            _ = RefreshAsync();
        }

        public void SetAdminVisibility(bool isAdmin)
        {
            Dispatcher.Invoke(() =>
            {
                _isAdmin = isAdmin;
                if (ExportZipMenuItem != null)
                    ExportZipMenuItem.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;

                int selectedCount = _mainWindow?.Games.Count(g => g.IsSelected) ?? 0;
                UpdateActionButtons(selectedCount);
            });
        }

        private long _installStatusGeneration;
        private int _isPollingPlaynite;

        private async Task RefreshInstallationStatusAsync(bool forceRefresh = false, CancellationToken ct = default)
        {
            if (Interlocked.CompareExchange(ref _isPollingPlaynite, 1, 0) != 0)
            {
                if (!forceRefresh) return;
            }

            long generation = Interlocked.Increment(ref _installStatusGeneration);

            try
            {
                if (_mainWindow?.Games == null) return;

                var targets = _mainWindow.Games
                    .Where(g => g.AppId > 0)
                    .Select(g => (g.AppId, g.ParentAppId))
                    .ToList();

                var heroGame = _selectedHeroGame;
                var cachedExes = _cachedHeroExeNames;

                var snapshot = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var statusMap = SteamHelper.GetPlayniteLibraryStatuses(targets);

                    bool heroRunning = false;
                    HashSet<string>? resolvedHeroExes = cachedExes;
                    if (heroGame != null && statusMap.TryGetValue(heroGame.AppId, out var heroStatus))
                    {
                        bool heroInstalled = heroStatus.State == SteamAppState.Installed ||
                                             (!string.IsNullOrWhiteSpace(heroStatus.InstallPath) && Directory.Exists(heroStatus.InstallPath));
                        if (heroStatus.IsRunning)
                        {
                            heroRunning = true;
                        }
                        else if (heroInstalled)
                        {
                            string? path = !string.IsNullOrWhiteSpace(heroStatus.InstallPath) ? heroStatus.InstallPath : heroGame.InstallationPath;
                            if (resolvedHeroExes == null && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                                resolvedHeroExes = GameProcessService.GetGameExecutableNames(path);
                            heroRunning = GameProcessService.IsGameRunning(heroGame.AppId, heroGame.ParentAppId, path, null, resolvedHeroExes);
                        }
                    }

                    return (statusMap, heroRunning, resolvedHeroExes);
                }, ct);

                if (generation != Volatile.Read(ref _installStatusGeneration))
                    return;

                if (heroGame != null && ReferenceEquals(_selectedHeroGame, heroGame) && snapshot.resolvedHeroExes != null && _cachedHeroExeNames == null)
                    _cachedHeroExeNames = snapshot.resolvedHeroExes;

                bool anyFilterStateChanged = false;
                foreach (var game in _mainWindow.Games)
                {
                    if (!snapshot.statusMap.TryGetValue(game.AppId, out var st))
                        continue;

                    bool isInstalled = st.State == SteamAppState.Installed;
                    bool effectiveRunning = (heroGame != null && ReferenceEquals(game, heroGame))
                        ? (st.IsRunning || snapshot.heroRunning)
                        : st.IsRunning;

                    if (game.IsInstalled != isInstalled ||
                        game.InstallState != st.State ||
                        !string.Equals(game.InstallationPath, st.InstallPath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (game.IsInstalled != isInstalled)
                            anyFilterStateChanged = true;

                        game.IsInstalled = isInstalled;
                        game.InstallState = st.State;
                        game.InstallationPath = st.InstallPath;
                    }

                    if (game.IsRunning != effectiveRunning)
                    {
                        game.IsRunning = effectiveRunning;
                    }
                }

                if (anyFilterStateChanged)
                {
                    ApplyCollectionFilters();
                    UpdateInfoPanel();
                }

                if (heroGame != null && ReferenceEquals(_selectedHeroGame, heroGame))
                {
                    snapshot.statusMap.TryGetValue(heroGame.AppId, out var heroStatus);
                    ApplyHeroActionState(heroGame, heroStatus, snapshot.heroRunning || heroStatus.IsRunning);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error in RefreshInstallationStatusAsync: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _isPollingPlaynite, 0);
            }
        }

        private void LoadGameLibrary()
        {
            try
            {
                if (this.DataContext is MainWindow mainWindow)
                {
                    _mainWindow = mainWindow;
                    _ = RefreshInstallationStatusAsync();
                    SetupCollectionView();

                    _mainWindow.Games.CollectionChanged -= Games_CollectionChanged;
                    _mainWindow.Games.CollectionChanged += Games_CollectionChanged;

                    if (SearchBox != null && !_isInitialized)
                    {
                        _isUpdatingSearchBox = true;
                        SearchBox.Text = "";
                        _isUpdatingSearchBox = false;
                    }
                    _isInitialized = true;

                    RegisterGameLibraryElements();
                    RefreshLanguageUI();
                }
                else
                {
                    Logger.Log("[GameLibraryView] ERROR: DataContext is not MainWindow!");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Exception in LoadGameLibrary: {ex.Message}\n{ex.StackTrace}");
                ModernMessageBox.Show($"Failed to load games: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Games_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            try
            {
                if (_collectionChangedDebounceTimer == null)
                {
                    _collectionChangedDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(50)
                    };
                    _collectionChangedDebounceTimer.Tick += (_, _) =>
                    {
                        _collectionChangedDebounceTimer.Stop();
                        ApplyCollectionFilters();
                        UpdateInfoPanel();
                    };
                }

                _collectionChangedDebounceTimer.Stop();
                _collectionChangedDebounceTimer.Start();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error in Games_CollectionChanged: {ex.Message}");
            }
        }

        private void SetupCollectionView()
        {
            if (_mainWindow == null) return;
            ApplyCollectionFilters();
        }

        public void RefreshCollectionView()
        {
            try
            {
                ApplyCollectionFilters();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error refreshing collection view: {ex.Message}");
            }
        }

        private void RegisterGameLibraryElements()
        {
            try
            {
                if (SelectAllText != null)
                    LanguageHelper.RegisterTextBlock(SelectAllText, "GameLibrary.SelectAll");
                if (RefreshText != null)
                    LanguageHelper.RegisterTextBlock(RefreshText, "GameLibrary.Refresh");
                if (ImportText != null)
                    LanguageHelper.RegisterTextBlock(ImportText, "GameLibrary.Import");
                if (BackButtonText != null)
                    LanguageHelper.RegisterTextBlock(BackButtonText, "GameLibrary.Back");
                if (HeaderSelectionCounterText != null)
                    LanguageHelper.RegisterTextBlock(HeaderSelectionCounterText, "GameLibrary.SelectionCounter");
                if (BackupBtnText != null)
                    LanguageHelper.RegisterTextBlock(BackupBtnText, "GameLibrary.Backup");
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error registering text elements: {ex.Message}");
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild)
                    return typedChild;
                var result = FindVisualChild<T>(child);
                if (result != null)
                    return result;
            }
            return null;
        }

        #region Hero Showcase Selection & Artwork

        private void SelectHeroGame(GameEntry? game)
        {
            if (game == null)
            {
                if (_selectedHeroGame != null)
                {
                    _selectedHeroGame.IsHeroSelected = false;
                    _selectedHeroGame = null;
                }
                _heroLoadCts?.Cancel();
                HeroContentPanel.Visibility = Visibility.Collapsed;
                EmptyLibraryPanel.Visibility = Visibility.Visible;
                HeroBackgroundImage.Source = null;
                return;
            }

            HeroContentPanel.Visibility = Visibility.Visible;
            EmptyLibraryPanel.Visibility = Visibility.Collapsed;

            if (!ReferenceEquals(_selectedHeroGame, game))
            {
                if (_selectedHeroGame != null)
                    _selectedHeroGame.IsHeroSelected = false;

                _selectedHeroGame = game;
                _selectedHeroGame.IsHeroSelected = true;
                _cachedHeroExeNames = null;
                _isHeroGameRunning = false;
            }

            HeroTitleText.Text = string.IsNullOrWhiteSpace(game.Name) ? $"App {game.AppId}" : game.Name;
            HeroTitleText.Visibility = Visibility.Visible;
            HeroLogoImage.Source = null;
            HeroLogoImage.Visibility = Visibility.Collapsed;

            string? cachedDesc = CacheManager.GetGameDescription(game.AppId, "en");
            if (string.IsNullOrWhiteSpace(cachedDesc) && game.ParentAppId.HasValue)
                cachedDesc = CacheManager.GetGameDescription(game.ParentAppId.Value, "en");

            HeroDescriptionText.Text = !string.IsNullOrWhiteSpace(cachedDesc)
                ? cachedDesc
                : "Select PLAY or INSTALL to launch via Steam, or open Manage for game options.";

            UpdateHeroMetadataLine(game);
            UpdateHeroActionState();

            _heroLoadCts?.Cancel();
            _heroLoadCts = new CancellationTokenSource();
            var ct = _heroLoadCts.Token;

            _ = LoadHeroAssetsAndDescriptionAsync(game, ct);
        }

        private void UpdateHeroMetadataLine(GameEntry game)
        {
            string genrePart = !string.IsNullOrWhiteSpace(game.Genre) &&
                               !game.Genre.Equals("Loading...", StringComparison.OrdinalIgnoreCase)
                ? game.Genre.ToUpperInvariant()
                : "STEAM";
            HeroMetaText.Text = $"—  {genrePart}  •  APP {game.AppId}";
        }

        private async Task LoadHeroAssetsAndDescriptionAsync(GameEntry game, CancellationToken ct)
        {
            try
            {
                string imagesDir = ImagesCacheDirectory;
                var (cachedHero, cachedLogo) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(
                    game.AppId, imagesDir, game.ParentAppId);

                if (ct.IsCancellationRequested) return;

                if (cachedHero != null)
                {
                    ApplyHeroBitmap(cachedHero, isLogo: false);
                }
                else if (!string.IsNullOrWhiteSpace(game.ScreenshotUrl) && File.Exists(game.ScreenshotUrl))
                {
                    ApplyHeroBitmap(game.ScreenshotUrl, isLogo: false);
                }
                else
                {
                    HeroBackgroundImage.Source = null;
                }

                if (cachedLogo != null)
                    ApplyHeroBitmap(cachedLogo, isLogo: true);

                var assetTask = SharedHttpClient.EnsureHeroAndLogoCachedAsync(
                    game.AppId, imagesDir, game.ParentAppId, ct);
                var descTask = EnsureGameDescriptionAsync(game, ct);

                await Task.WhenAll(assetTask, descTask);
                if (ct.IsCancellationRequested || !ReferenceEquals(_selectedHeroGame, game))
                    return;

                var (heroPath, logoPath) = assetTask.Result;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(_selectedHeroGame, game))
                        return;

                    if (heroPath != null && heroPath != cachedHero)
                        ApplyHeroBitmap(heroPath, isLogo: false);

                    if (logoPath != null && logoPath != cachedLogo)
                        ApplyHeroBitmap(logoPath, isLogo: true);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] LoadHeroAssetsAndDescriptionAsync error: {ex.Message}");
            }
        }

        private void ApplyHeroBitmap(string filePath, bool isLogo)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(filePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                if (isLogo)
                {
                    HeroLogoImage.Source = bmp;
                    HeroLogoImage.Visibility = Visibility.Visible;
                    HeroTitleText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    HeroBackgroundImage.Source = bmp;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error loading bitmap {filePath}: {ex.Message}");
            }
        }

        private async Task EnsureGameDescriptionAsync(GameEntry game, CancellationToken ct)
        {
            string? cachedDesc = CacheManager.GetGameDescription(game.AppId, "en");
            if (string.IsNullOrWhiteSpace(cachedDesc) && game.ParentAppId.HasValue)
                cachedDesc = CacheManager.GetGameDescription(game.ParentAppId.Value, "en");

            if (!string.IsNullOrWhiteSpace(cachedDesc))
                return;

            try
            {
                int fetchAppId = game.AppId;
                string url = $"https://store.steampowered.com/api/appdetails?appids={fetchAppId}&l=english";
                using var resp = await SharedHttpClient.Instance.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;

                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty(fetchAppId.ToString(), out var appProp) ||
                    !appProp.TryGetProperty("success", out var ok) || !ok.GetBoolean() ||
                    !appProp.TryGetProperty("data", out var data))
                {
                    return;
                }

                string desc = "";
                if (data.TryGetProperty("short_description", out var shortDesc))
                    desc = shortDesc.GetString() ?? "";
                else if (data.TryGetProperty("detailed_description", out var detailedDesc))
                    desc = System.Text.RegularExpressions.Regex.Replace(detailedDesc.GetString() ?? "", "<.*?>", string.Empty);

                if (string.IsNullOrWhiteSpace(desc))
                    return;

                CacheManager.SaveGameDetails(game.AppId, desc, game.ScreenshotUrl ?? "", "", "", "", "", "en");
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!ct.IsCancellationRequested && ReferenceEquals(_selectedHeroGame, game))
                        HeroDescriptionText.Text = desc;
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private void PopulatePortraitCoversAsync(IReadOnlyList<GameEntry> games)
        {
            _portraitLoadCts?.Cancel();
            _portraitLoadCts = new CancellationTokenSource();
            var ct = _portraitLoadCts.Token;

            string imagesDir = ImagesCacheDirectory;
            var pendingFetch = new List<GameEntry>();

            foreach (var game in games)
            {
                string? cachedPortrait = SharedHttpClient.TryGetCachedPortraitUri(game.AppId, imagesDir);
                if (!string.IsNullOrEmpty(cachedPortrait))
                {
                    if (!string.Equals(game.PortraitUrl, cachedPortrait, StringComparison.OrdinalIgnoreCase))
                        game.PortraitUrl = cachedPortrait;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(game.PortraitUrl))
                        game.PortraitUrl = game.ScreenshotUrl;
                    pendingFetch.Add(game);
                }
            }

            if (pendingFetch.Count == 0)
                return;

            _ = Task.Run(async () =>
            {
                foreach (var game in pendingFetch)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        string? uri = await SharedHttpClient.EnsurePortraitCoverCachedAsync(game.AppId, imagesDir).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(uri) && game.ParentAppId.HasValue)
                            uri = await SharedHttpClient.EnsurePortraitCoverCachedAsync(game.ParentAppId.Value, imagesDir).ConfigureAwait(false);

                        if (!string.IsNullOrEmpty(uri) && !ct.IsCancellationRequested)
                        {
                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (!ct.IsCancellationRequested)
                                    game.PortraitUrl = uri;
                            });
                        }
                    }
                    catch { }
                }
            }, ct);
        }

        #endregion

        #region Hero Live State & Actions

        private void StartHeroStateTimer()
        {
            if (_heroStateTimer == null)
            {
                _heroStateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
                _heroStateTimer.Tick += (_, _) =>
                {
                    if (IsVisible)
                        _ = RefreshInstallationStatusAsync();
                };
            }

            if (!_heroStateTimer.IsEnabled)
                _heroStateTimer.Start();
        }

        private void UpdateHeroActionState()
        {
            if (_selectedHeroGame == null) return;

            var game = _selectedHeroGame;
            var status = SteamHelper.GetPlayniteInstallStatus(game.AppId, game.ParentAppId);

            if (_cachedHeroExeNames == null && !string.IsNullOrWhiteSpace(status.InstallPath) && Directory.Exists(status.InstallPath))
            {
                string installPath = status.InstallPath;
                _ = Task.Run(() =>
                {
                    var names = GameProcessService.GetGameExecutableNames(installPath);
                    Dispatcher.InvokeAsync(() => _cachedHeroExeNames = names);
                });
            }

            bool isRunning = status.IsRunning ||
                             (status.State == SteamAppState.Installed &&
                              GameProcessService.IsGameRunning(game.AppId, game.ParentAppId, status.InstallPath ?? game.InstallationPath, null, _cachedHeroExeNames));

            ApplyHeroActionState(game, status, isRunning);
        }

        private void ApplyHeroActionState(GameEntry game, SteamInstallStatus status, bool isRunning)
        {
            if (_transitioningHeroAppId == game.AppId)
                return;

            BigPictureMotion.SetSpinning(HeroPrimarySpinner, HeroPrimarySpinnerRotate, false, HeroPrimaryIcon);
            if (HeroPrimaryActionBtn != null) HeroPrimaryActionBtn.IsEnabled = true;

            if (status.State == SteamAppState.Installed)
            {
                game.IsInstalled = true;
                game.InstallState = SteamAppState.Installed;
                game.InstallationPath = status.InstallPath ?? game.InstallationPath;
                game.IsRunning = isRunning;
                _isHeroGameRunning = isRunning;

                if (isRunning)
                {
                    SetHeroPrimaryButton("#EF4444", "#FFFFFF", "\uE71A", "STOP", "Stop running game");
                    HeroStatusIcon.Text = "\uE945";
                    HeroStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(96, 165, 250));
                    HeroStatusText.Text = "Running";
                    HeroStatusText.Foreground = new SolidColorBrush(Color.FromRgb(96, 165, 250));
                }
                else
                {
                    SetHeroPrimaryButton("#FFFFFF", "#0B0D12", "\uE768", "PLAY", $"Play {game.Name}");
                    HeroStatusIcon.Text = "\uE73E";
                    HeroStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                    HeroStatusText.Text = "Installed";
                    HeroStatusText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                }
            }
            else if (status.State is SteamAppState.Downloading or SteamAppState.Paused or SteamAppState.Validating)
            {
                game.InstallState = status.State;
                game.IsRunning = false;
                _isHeroGameRunning = false;
                string label = status.State switch
                {
                    SteamAppState.Paused => "PAUSED",
                    SteamAppState.Validating => "VALIDATING",
                    _ => "DOWNLOADING"
                };
                SetHeroPrimaryButton("#0284C7", "#FFFFFF", "\uE896", label, "Open Steam Downloads");
                HeroStatusIcon.Text = "\uE896";
                HeroStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
                HeroStatusText.Text = label;
                HeroStatusText.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            }
            else
            {
                game.IsInstalled = false;
                game.InstallState = SteamAppState.NotInstalled;
                game.InstallationPath = null;
                game.IsRunning = isRunning;
                _isHeroGameRunning = isRunning;

                if (isRunning)
                {
                    SetHeroPrimaryButton("#EF4444", "#FFFFFF", "\uE71A", "STOP", "Stop running game");
                    HeroStatusIcon.Text = "\uE945";
                    HeroStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(96, 165, 250));
                    HeroStatusText.Text = "Running";
                    HeroStatusText.Foreground = new SolidColorBrush(Color.FromRgb(96, 165, 250));
                }
                else
                {
                    SetHeroPrimaryButton("#FFFFFF", "#0B0D12", "\uE896", "INSTALL", $"Install {game.Name} via Steam");
                    HeroStatusIcon.Text = "\uE823";
                    HeroStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(249, 115, 22));
                    HeroStatusText.Text = "Not Installed";
                    HeroStatusText.Foreground = new SolidColorBrush(Color.FromRgb(249, 115, 22));
                }
            }

            if (BrowseFilesMenuItem != null) BrowseFilesMenuItem.IsEnabled = game.IsInstalled;
            if (VerifyFilesMenuItem != null) VerifyFilesMenuItem.IsEnabled = game.IsInstalled;
            if (CreateShortcutMenuItem != null) CreateShortcutMenuItem.IsEnabled = game.IsInstalled;
            if (ExportZipMenuItem != null) ExportZipMenuItem.Visibility = _isAdmin ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetHeroPrimaryButton(string bgHex, string fgHex, string iconGlyph, string label, string tooltip)
        {
            if (HeroPrimaryActionBtn == null) return;
            HeroPrimaryActionBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
            HeroPrimaryActionBtn.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
            HeroPrimaryIcon.Text = iconGlyph;
            HeroPrimaryText.Text = label;
            HeroPrimaryActionBtn.ToolTip = tooltip;
        }

        private void SetHeroTransitionLoading(bool isLoading, string? label = null)
        {
            if (HeroPrimaryActionBtn == null) return;
            HeroPrimaryActionBtn.IsEnabled = !isLoading;
            BigPictureMotion.SetSpinning(HeroPrimarySpinner, HeroPrimarySpinnerRotate, isLoading, HeroPrimaryIcon);
            if (isLoading && !string.IsNullOrWhiteSpace(label))
                HeroPrimaryText.Text = label;
        }

        private async void HeroPrimaryActionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHeroGame == null || _transitioningHeroAppId != 0) return;
            var game = _selectedHeroGame;

            var status = SteamHelper.GetPlayniteInstallStatus(game.AppId, game.ParentAppId);
            if (status.State is SteamAppState.Downloading or SteamAppState.Paused or SteamAppState.Validating)
            {
                SteamHelper.OpenSteamDownloads();
                return;
            }

            if (game.IsInstalled || status.State == SteamAppState.Installed)
            {
                _transitioningHeroAppId = game.AppId;
                var cachedExes = _cachedHeroExeNames;
                try
                {
                    if (_isHeroGameRunning)
                    {
                        SetHeroTransitionLoading(true, "STOPPING...");
                        await Task.Run(() =>
                            GameProcessService.StopGame(game.AppId, game.ParentAppId, game.InstallationPath, null, cachedExes));
                        if (_selectedHeroGame?.AppId == game.AppId)
                            HeroPrimaryText.Text = "WAITING FOR EXIT...";
                        await GameProcessService.WaitForRunningStateAsync(
                            game.AppId, game.ParentAppId, game.InstallationPath,
                            expectedRunning: false, TimeSpan.FromSeconds(12), cachedExes);
                    }
                    else
                    {
                        SetHeroTransitionLoading(true, "CHECKING FOLDER...");
                        var progress = new Progress<string>(statusMsg =>
                        {
                            if (_selectedHeroGame?.AppId == game.AppId && !string.IsNullOrWhiteSpace(statusMsg))
                                HeroPrimaryText.Text = statusMsg.ToUpperInvariant();
                        });
                        var (success, msg) = await Task.Run(() =>
                            GameProcessService.LaunchGame(game.AppId, game.ParentAppId, game.InstallationPath, progress));
                        if (!success)
                        {
                            ModernMessageBox.Show($"Failed to launch game: {msg}", "Launch Error", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }
                        if (_selectedHeroGame?.AppId == game.AppId)
                            HeroPrimaryText.Text = "WAITING FOR GAME...";
                        await GameProcessService.WaitForRunningStateAsync(
                            game.AppId, game.ParentAppId, game.InstallationPath,
                            expectedRunning: true, TimeSpan.FromSeconds(25), cachedExes);
                    }
                }
                finally
                {
                    _transitioningHeroAppId = 0;
                    SetHeroTransitionLoading(false);
                    UpdateHeroActionState();
                }
            }
            else
            {
                SteamHelper.InstallGame(game.AppId);
                UpdateHeroActionState();
            }
        }

        private void HeroDetailsBtn_Click(object sender, RoutedEventArgs e)
        {
            // ponytail: temporarily disabled GameLibraryDetailView navigation; restore NavigateToGameLibraryDetail when ready
        }

        private void HeroManageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHeroGame == null || HeroManageBtn.ContextMenu == null) return;
            UpdateHeroActionState();
            HeroManageBtn.ContextMenu.PlacementTarget = HeroManageBtn;
            HeroManageBtn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
            HeroManageBtn.ContextMenu.HorizontalOffset = 8;
            HeroManageBtn.ContextMenu.VerticalOffset = 0;
            HeroManageBtn.ContextMenu.IsOpen = true;
        }

        private void HeroDetailsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            // ponytail: temporarily disabled GameLibraryDetailView navigation; restore NavigateToGameLibraryDetail when ready
        }

        private void HeroCustomLaunchMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHeroGame == null) return;
            try
            {
                var dialog = new CustomLaunchDialog(_selectedHeroGame)
                {
                    Owner = Window.GetWindow(this)
                };
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error opening custom launch dialog: {ex.Message}");
                ModernMessageBox.Show($"Steam launch options could not be opened: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void HeroBrowseFilesMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHeroGame != null && !string.IsNullOrWhiteSpace(_selectedHeroGame.InstallationPath))
                SteamHelper.OpenGameFolder(_selectedHeroGame.InstallationPath);
        }

        private void HeroVerifyFilesMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHeroGame != null)
                SteamHelper.VerifyGame(_selectedHeroGame.AppId);
        }

        private void HeroShortcutMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHeroGame == null) return;
            var (success, msg) = GameProcessService.CreateDesktopShortcut(_selectedHeroGame.AppId, _selectedHeroGame.Name);
            ModernMessageBox.Show(msg, success ? "Shortcut Created" : "Error", MessageBoxButton.OK, success ? MessageBoxImage.Information : MessageBoxImage.Error);
        }

        private async void HeroExportZipMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdmin || _selectedHeroGame == null) return;
            await ExportGamesToZipAsync(new[] { _selectedHeroGame });
        }

        private async void HeroDeleteGameMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null || _selectedHeroGame == null) return;

            _isUpdatingSelectionBatch = true;
            try
            {
                foreach (var g in _mainWindow.Games)
                    g.IsSelected = ReferenceEquals(g, _selectedHeroGame);
            }
            finally
            {
                _isUpdatingSelectionBatch = false;
            }

            await ExecuteDeleteSelectedAsync();
        }

        #endregion

        #region Selection, Toolbar & Filtering

        private void SelectToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            IsSelectionMode = !IsSelectionMode;
            if (!IsSelectionMode && _mainWindow != null)
            {
                _isUpdatingSelectionBatch = true;
                try
                {
                    foreach (var g in _mainWindow.Games)
                        g.IsSelected = false;
                }
                finally
                {
                    _isUpdatingSelectionBatch = false;
                }
                UpdateInfoPanel(autoExitIfEmpty: false);
            }
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow != null)
            {
                _isUpdatingSelectionBatch = true;
                try
                {
                    foreach (var game in FilteredGames)
                    {
                        game.IsSelected = true;
                    }
                }
                finally
                {
                    _isUpdatingSelectionBatch = false;
                }
            }

            if (!IsSelectionMode)
                IsSelectionMode = true;
            else
                UpdateInfoPanel();
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null) return;
            if (RefreshBtn != null) RefreshBtn.IsEnabled = false;
            try
            {
                await RefreshAsync();
                UpdateActivityLog("Game list refreshed");
            }
            finally
            {
                if (RefreshBtn != null) RefreshBtn.IsEnabled = true;
            }
        }

        private void ImportButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var openFileDialog = new OpenFileDialog
                {
                    Title = "Import Lua, Manifest, Zip, or Backup files",
                    Multiselect = true,
                    Filter = "Supported Files (*.lua;*.manifest;*.zip;*.hzbak;*.spmb)|*.lua;*.manifest;*.zip;*.hzbak;*.spmb|HZ Backup (*.hzbak)|*.hzbak|SPM Backup (*.spmb)|*.spmb|Lua Files (*.lua)|*.lua|Manifest Files (*.manifest)|*.manifest|Zip Files (*.zip)|*.zip|All Files (*.*)|*.*"
                };

                if (openFileDialog.ShowDialog() != true) return;
                if (openFileDialog.FileNames == null || openFileDialog.FileNames.Length == 0) return;

                ProcessDroppedFiles(openFileDialog.FileNames);
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error in ImportButton_Click: {ex.Message}");
                ModernMessageBox.Show($"Error opening import dialog: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ClearAllSelectionsAndExitSelectionMode()
        {
            if (_mainWindow != null)
            {
                _isUpdatingSelectionBatch = true;
                try
                {
                    foreach (var game in _mainWindow.Games)
                        game.IsSelected = false;
                }
                finally
                {
                    _isUpdatingSelectionBatch = false;
                }
            }

            IsSelectionMode = false;
            UpdateInfoPanel(autoExitIfEmpty: false);
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null) return;

            ClearAllSelectionsAndExitSelectionMode();
            UpdateActivityLog("Cleared all selections");
        }

        private void BackupSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null) return;

            var selected = _mainWindow.Games.Where(g => g.IsSelected).ToList();
            if (selected.Count == 0)
            {
                ModernMessageBox.Show("Please select games to backup", "No Selection", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var saveFileDialog = new SaveFileDialog
                {
                    Filter = "HZ Backup (*.hzbak)|*.hzbak|SPM Backup (*.spmb)|*.spmb|All Files (*.*)|*.*",
                    Title = "Save Backup",
                    FileName = $"HZBackup_{DateTime.Now:yyyyMMdd}.hzbak"
                };

                if (saveFileDialog.ShowDialog() != true) return;

                using (var memoryStream = new MemoryStream())
                {
                    using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
                    {
                        foreach (var game in selected)
                        {
                            if (File.Exists(game.FilePath))
                                archive.CreateEntryFromFile(game.FilePath, Path.GetFileName(game.FilePath));

                            foreach (var manifest in GetManifestsForLuaFile(game.FilePath, game.AppId))
                            {
                                if (File.Exists(manifest))
                                    archive.CreateEntryFromFile(manifest, Path.GetFileName(manifest));
                            }
                        }
                    }

                    BackupCryptoService.EncryptStream(memoryStream, saveFileDialog.FileName);
                }

                ModernMessageBox.Show(
                    $"Backup created successfully!\n\nGames: {selected.Count}\nFile: {Path.GetFileName(saveFileDialog.FileName)}",
                    "Backup Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Backup failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ExportZipSelected_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdmin || _mainWindow == null) return;

            var selected = _mainWindow.Games.Where(g => g.IsSelected).ToList();
            if (selected.Count == 0)
            {
                ModernMessageBox.Show("Please select games to export", "No Selection", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await ExportGamesToZipAsync(selected);
        }

        private async Task ExportGamesToZipAsync(IReadOnlyList<GameEntry> games)
        {
            if (!_isAdmin || games.Count == 0) return;

            try
            {
                string defaultFileName = games.Count == 1
                    ? $"{games[0].AppId}.zip"
                    : $"HZExport_{games.Count}games_{DateTime.Now:yyyyMMdd_HHmmss}.zip";

                var saveFileDialog = new SaveFileDialog
                {
                    Filter = "Zip Archive (*.zip)|*.zip|All Files (*.*)|*.*",
                    Title = "Export Lua & Manifest as ZIP",
                    FileName = defaultFileName
                };

                if (saveFileDialog.ShowDialog() != true) return;

                string targetPath = saveFileDialog.FileName;
                string tempPath = targetPath + $".{Guid.NewGuid():N}.tmp";

                if (ExportZipBtn != null) ExportZipBtn.IsEnabled = false;
                try
                {
                    var (luaCount, manifestCount, missingGames) = await Task.Run(() =>
                    {
                        int exportedLua = 0;
                        int exportedManifest = 0;
                        int missing = 0;
                        var addedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        string steamPath = SteamHelper.GetSteamPath();
                        string pluginPath = string.IsNullOrEmpty(steamPath) ? "" : Path.Combine(steamPath, "config", "stplug-in");
                        string luaFolderPath = string.IsNullOrEmpty(steamPath) ? "" : Path.Combine(steamPath, "config", "lua");

                        try
                        {
                            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                            {
                                foreach (var game in games)
                                {
                                    string? resolvedLua = File.Exists(game.FilePath) ? game.FilePath : null;
                                    if (resolvedLua == null && game.AppId > 0 && !string.IsNullOrEmpty(steamPath))
                                    {
                                        string p1 = Path.Combine(pluginPath, $"{game.AppId}.lua");
                                        string p2 = Path.Combine(luaFolderPath, $"{game.AppId}.lua");
                                        if (File.Exists(p1)) resolvedLua = p1;
                                        else if (File.Exists(p2)) resolvedLua = p2;
                                    }

                                    bool foundAny = false;
                                    if (resolvedLua != null)
                                    {
                                        string luaEntry = Path.GetFileName(resolvedLua);
                                        if (addedEntries.Add(luaEntry))
                                        {
                                            archive.CreateEntryFromFile(resolvedLua, luaEntry);
                                            exportedLua++;
                                        }
                                        foundAny = true;

                                        foreach (var manifest in GetManifestsForLuaFile(resolvedLua, game.AppId))
                                        {
                                            string manifestEntry = Path.GetFileName(manifest);
                                            if (File.Exists(manifest) && addedEntries.Add(manifestEntry))
                                            {
                                                archive.CreateEntryFromFile(manifest, manifestEntry);
                                                exportedManifest++;
                                            }
                                        }
                                    }
                                    else if (game.AppId > 0)
                                    {
                                        foreach (var manifest in GetManifestsForLuaFile("", game.AppId))
                                        {
                                            string manifestEntry = Path.GetFileName(manifest);
                                            if (File.Exists(manifest) && addedEntries.Add(manifestEntry))
                                            {
                                                archive.CreateEntryFromFile(manifest, manifestEntry);
                                                exportedManifest++;
                                                foundAny = true;
                                            }
                                        }
                                    }

                                    if (!foundAny) missing++;
                                }
                            }

                            if (exportedLua == 0 && exportedManifest == 0)
                            {
                                File.Delete(tempPath);
                                return (0, 0, missing);
                            }

                            File.Move(tempPath, targetPath, overwrite: true);
                            return (exportedLua, exportedManifest, missing);
                        }
                        catch
                        {
                            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                            throw;
                        }
                    });

                    if (luaCount == 0 && manifestCount == 0)
                    {
                        ModernMessageBox.Show(
                            "No .lua or .manifest files were found for the selected game(s).",
                            "Export Empty",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        return;
                    }

                    string summary =
                        $"ZIP exported successfully!\n\n" +
                        $"Games: {games.Count}\n" +
                        $"Lua files: {luaCount}\n" +
                        $"Manifest files: {manifestCount}\n" +
                        $"File: {Path.GetFileName(targetPath)}";

                    if (missingGames > 0)
                        summary += $"\n\nNote: {missingGames} game(s) had no files found.";

                    ModernMessageBox.Show(summary, "Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                    UpdateActivityLog($"Exported ZIP: {Path.GetFileName(targetPath)}");
                }
                finally
                {
                    if (ExportZipBtn != null) ExportZipBtn.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Export ZIP failed: {ex.Message}");
                ModernMessageBox.Show($"Export failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool ProcessBackupFile(string backupFilePath, string pluginPath, string luaPath, string depotCachePath, string depotCachePathOld)
        {
            try
            {
                using var memoryStream = BackupCryptoService.DecryptStream(backupFilePath);
                int luaFiles = 0;
                int manifestFiles = 0;

                using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;

                        if (entry.FullName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        {
                            entry.ExtractToFile(Path.Combine(pluginPath, entry.Name), overwrite: true);
                            entry.ExtractToFile(Path.Combine(luaPath, entry.Name), overwrite: true);
                            luaFiles++;
                        }
                        else if (entry.FullName.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase))
                        {
                            entry.ExtractToFile(Path.Combine(depotCachePath, entry.Name), overwrite: true);
                            entry.ExtractToFile(Path.Combine(depotCachePathOld, entry.Name), overwrite: true);
                            manifestFiles++;
                        }
                    }
                }

                return luaFiles > 0 || manifestFiles > 0;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Failed to process backup file {backupFilePath}: {ex.Message}");
                return false;
            }
        }

        private IEnumerable<string> GetManifestsForLuaFile(string luaFilePath, int appId = 0)
        {
            var manifests = new List<string>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            static void TryAdd(string path, List<string> target, HashSet<string> seen)
            {
                string fileName = Path.GetFileName(path);
                if (!seen.Contains(fileName) && File.Exists(path))
                {
                    seen.Add(fileName);
                    target.Add(path);
                }
            }

            try
            {
                string steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrEmpty(steamPath))
                    return manifests;

                string depotCachePath = Path.Combine(steamPath, "depotcache");
                string depotCachePathOld = Path.Combine(steamPath, "config", "depotcache");

                if (!string.IsNullOrEmpty(luaFilePath) && File.Exists(luaFilePath))
                {
                    string content = File.ReadAllText(luaFilePath);
                    foreach (var mRef in LuaManifestParser.ExtractManifestRefs(content))
                    {
                        string steamFormatName = $"{mRef.DepotId}_{mRef.ManifestId}.manifest";
                        string legacyName = $"{mRef.ManifestId}.manifest";

                        TryAdd(Path.Combine(depotCachePath, steamFormatName), manifests, seenNames);
                        TryAdd(Path.Combine(depotCachePathOld, steamFormatName), manifests, seenNames);

                        if (!seenNames.Contains(steamFormatName))
                        {
                            TryAdd(Path.Combine(depotCachePath, legacyName), manifests, seenNames);
                            TryAdd(Path.Combine(depotCachePathOld, legacyName), manifests, seenNames);
                        }
                    }
                }

                if (appId > 0)
                {
                    string directName = $"{appId}.manifest";
                    TryAdd(Path.Combine(depotCachePath, directName), manifests, seenNames);
                    TryAdd(Path.Combine(depotCachePathOld, directName), manifests, seenNames);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error resolving manifests for {luaFilePath}: {ex.Message}");
            }

            return manifests;
        }

        private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteDeleteSelectedAsync();
        }

        private async Task ExecuteDeleteSelectedAsync()
        {
            if (_mainWindow == null) return;

            var selected = _mainWindow.Games.Where(g => g.IsSelected).ToList();
            if (selected.Count == 0)
            {
                ModernMessageBox.Show("Please select games to delete", "No Selection", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var dlg = new DeleteChoiceDialog(selected.Count) { Owner = Window.GetWindow(this) };
                if (dlg.ShowDialog() != true)
                {
                    _isUpdatingSelectionBatch = true;
                    try
                    {
                        if (!IsSelectionMode)
                        {
                            foreach (var g in _mainWindow.Games)
                                g.IsSelected = false;
                        }
                    }
                    finally { _isUpdatingSelectionBatch = false; }
                    return;
                }

                string titleText = dlg.SelectedAction switch
                {
                    DeleteChoiceDialog.DeleteAction.ManifestAndLua => "Removing from Library",
                    DeleteChoiceDialog.DeleteAction.Uninstall => "Uninstalling Games",
                    DeleteChoiceDialog.DeleteAction.Both => "Removing & Uninstalling",
                    _ => "Processing"
                };

                string actionText = dlg.SelectedAction switch
                {
                    DeleteChoiceDialog.DeleteAction.ManifestAndLua => $"Removing {selected.Count} game(s) from library...",
                    DeleteChoiceDialog.DeleteAction.Uninstall => $"Triggering uninstall for {selected.Count} game(s)...",
                    DeleteChoiceDialog.DeleteAction.Both => $"Removing from library and uninstalling {selected.Count} game(s)...",
                    _ => "Processing..."
                };


                ShowDeleteProgressOverlay(true, actionText, titleText);
                UpdateDeleteProgressStatus(actionText, 2);

                await _mainWindow.DeleteSelectedGamesAsync(dlg.SelectedAction);

                ClearAllSelectionsAndExitSelectionMode();
                UpdateDeleteProgressStatus("Refreshing library...", 4);
                await RefreshInstallationStatusAsync();
                ApplyCollectionFilters();
                UpdateInfoPanel(autoExitIfEmpty: false);

                await Task.Delay(500);
                ShowDeleteProgressOverlay(false);
            }
            catch (Exception ex)
            {
                ShowDeleteProgressOverlay(false);
                ModernMessageBox.Show($"Delete failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isUpdatingSearchBox) return;

            if (sender is TextBox textBox && _mainWindow != null)
            {
                _lastSearchTerm = textBox.Text?.Trim() ?? "";

                if (_searchDebounceTimer == null)
                {
                    _searchDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(220)
                    };
                    _searchDebounceTimer.Tick += (_, _) =>
                    {
                        _searchDebounceTimer.Stop();
                        ExecuteSearchFilter();
                    };
                }

                _searchDebounceTimer.Stop();
                _searchDebounceTimer.Start();
            }
        }

        private void ExecuteSearchFilter()
        {
            if (_mainWindow == null) return;
            ApplyCollectionFilters();
        }

        private void SearchBox_GotFocus(object sender, RoutedEventArgs e) { }
        private void SearchBox_LostFocus(object sender, RoutedEventArgs e) { }

        private void CategoryFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox combo && combo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                _selectedCategory = tag;
                ApplyCollectionFilters();
            }
        }

        private void ApplyCollectionFilters()
        {
            if (_mainWindow?.Games == null) return;

            if (CategoryFilterComboBox?.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                _selectedCategory = tag;

            try
            {
                string effectiveSearch = _lastSearchTerm;
                var filtered = _mainWindow.Games
                    .Where(game =>
                    {
                        if (game == null) return false;

                        bool matchesSearch = string.IsNullOrWhiteSpace(effectiveSearch) ||
                                             (!string.IsNullOrEmpty(game.Name) && game.Name.Contains(effectiveSearch, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(game.Genre) && game.Genre.Contains(effectiveSearch, StringComparison.OrdinalIgnoreCase)) ||
                        game.AppId.ToString().Contains(effectiveSearch, StringComparison.Ordinal);

                        bool matchesCategory = _selectedCategory switch
                        {
                            "Installed" => game.IsInstalled,
                            "NotInstalled" => !game.IsInstalled,
                            _ => true,
                        };

                        return matchesSearch && matchesCategory;
                    })
                    .OrderByDescending(game => game.IsInstalled)
                    .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                FilteredGames.Clear();
                foreach (var game in filtered)
                    FilteredGames.Add(game);

                if (LibraryCountText != null)
                    LibraryCountText.Text = filtered.Count == 1 ? "1 game" : $"{filtered.Count} games";

                PopulatePortraitCoversAsync(filtered);

                if (_selectedHeroGame != null && filtered.Contains(_selectedHeroGame))
                {
                    SelectHeroGame(_selectedHeroGame);
                }
                else
                {
                    SelectHeroGame(filtered.FirstOrDefault());
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error applying collection filters: {ex.Message}");
            }

            try
            {
                UpdateInfoPanel();
            }
            catch { }
        }

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.NavigateToDashboard();
        }

        #endregion

        #region Portrait Strip Scroll & Card Interactions

        private void GameCards_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var scrollViewer = _cardsScrollViewer ??= FindVisualChild<ScrollViewer>(GameCards);
            if (scrollViewer == null) return;

            double offset = scrollViewer.HorizontalOffset - (e.Delta * 0.7);
            scrollViewer.ScrollToHorizontalOffset(Math.Clamp(offset, 0, scrollViewer.ScrollableWidth));
            e.Handled = true;
        }

        private void StripScrollLeftBtn_Click(object sender, RoutedEventArgs e)
        {
            var scrollViewer = _cardsScrollViewer ??= FindVisualChild<ScrollViewer>(GameCards);
            if (scrollViewer == null) return;
            scrollViewer.ScrollToHorizontalOffset(Math.Max(0, scrollViewer.HorizontalOffset - 486));
        }

        private void StripScrollRightBtn_Click(object sender, RoutedEventArgs e)
        {
            var scrollViewer = _cardsScrollViewer ??= FindVisualChild<ScrollViewer>(GameCards);
            if (scrollViewer == null) return;
            scrollViewer.ScrollToHorizontalOffset(Math.Min(scrollViewer.ScrollableWidth, scrollViewer.HorizontalOffset + 486));
        }

        private void CancelHoldGesture()
        {
            if (_holdTimer.IsEnabled)
                _holdTimer.Stop();

            _holdTargetBorder = null;
            _holdTargetGame = null;
            _isHoldTriggered = false;
        }

        private void GameCard_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is Border border && ReferenceEquals(border, _holdTargetBorder))
                CancelHoldGesture();
        }

        private void HoldTimer_Tick(object? sender, EventArgs e)
        {
            _holdTimer.Stop();

            if (_holdTargetBorder != null && _holdTargetGame != null)
            {
                if (!ReferenceEquals(_holdTargetBorder.DataContext, _holdTargetGame) || !_holdTargetBorder.IsLoaded)
                {
                    CancelHoldGesture();
                    return;
                }

                _isHoldTriggered = true;
                _holdTargetGame.IsSelected = true;
                if (!IsSelectionMode)
                    IsSelectionMode = true;

                UpdateInfoPanel();
            }
        }

        private void GameCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isHoldTriggered = false;

            if (sender is Border border && border.DataContext is GameEntry game)
            {
                // ponytail: double-click navigation to GameLibraryDetailView temporarily disabled
                if (!IsSelectionMode)
                {
                    _holdTargetBorder = border;
                    _holdTargetGame = game;
                    _holdStartPoint = e.GetPosition(border);
                    _holdTimer.Stop();
                    _holdTimer.Start();
                }
            }
        }

        private void GameCard_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_holdTimer.IsEnabled && _holdTargetBorder != null)
            {
                var diff = e.GetPosition(_holdTargetBorder) - _holdStartPoint;
                if (Math.Abs(diff.X) > 8 || Math.Abs(diff.Y) > 8)
                    CancelHoldGesture();
            }
        }

        private void GameCard_MouseLeave(object sender, MouseEventArgs e)
        {
            CancelHoldGesture();
        }

        private void GameCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool holdTriggered = _isHoldTriggered;
            CancelHoldGesture();

            if (holdTriggered)
            {
                e.Handled = true;
                return;
            }

            if (sender is Border border && border.DataContext is GameEntry game)
            {
                if (IsSelectionMode)
                {
                    game.IsSelected = !game.IsSelected;
                    UpdateInfoPanel();
                }
                else
                {
                    SelectHeroGame(game);
                }
            }
        }

        private void ItemCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingSelectionBatch) return;
            UpdateInfoPanel();
        }

        #endregion

        #region Status & Language Updates

        public void UpdateActivityLog(string message) { }

        private void UpdateActionButtons(int selectedCount)
        {
            bool hasSelection = selectedCount > 0;

            if (BackupBtn != null) BackupBtn.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            if (ExportZipBtn != null) ExportZipBtn.Visibility = (_isAdmin && hasSelection) ? Visibility.Visible : Visibility.Collapsed;
            if (DeleteBtn != null) DeleteBtn.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            if (ClearAllBtn != null) ClearAllBtn.Visibility = IsSelectionMode ? Visibility.Visible : Visibility.Collapsed;
            if (SelectAllBtn != null) SelectAllBtn.Visibility = IsSelectionMode ? Visibility.Visible : Visibility.Collapsed;
            if (SelectToggleBtn != null) SelectToggleBtn.Visibility = IsSelectionMode ? Visibility.Collapsed : Visibility.Visible;

            var defaultActionsVisibility = IsSelectionMode ? Visibility.Collapsed : Visibility.Visible;
            if (RefreshBtn != null) RefreshBtn.Visibility = defaultActionsVisibility;
            if (ImportBtn != null) ImportBtn.Visibility = defaultActionsVisibility;
        }

        private void UpdateInfoPanel(bool autoExitIfEmpty = true)
        {
            if (_mainWindow == null) return;

            var selectedCount = _mainWindow.Games.Count(g => g.IsSelected);
            var totalCount = _mainWindow.Games.Count;

            if (autoExitIfEmpty && IsSelectionMode && selectedCount == 0)
            {
                IsSelectionMode = false;
                return;
            }

            UpdateSelectionCounterText(selectedCount, totalCount);
            UpdateActionButtons(selectedCount);
        }

        private void UpdateSelectionCounterText(int selectedCount, int totalCount)
        {
            try
            {
                string counterText = string.Format(
                    Application.Current.Resources["GameLibrary.SelectionCounter"]?.ToString() ?? "{0}/{1} games selected",
                    selectedCount,
                totalCount);

                if (HeaderSelectionCounterText != null)
                    HeaderSelectionCounterText.Text = counterText;

                if (HeaderSelectionBadge != null)
                    HeaderSelectionBadge.Visibility = selectedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Logger.Log($"Error updating selection counter: {ex.Message}");
            }
        }

        public void RefreshLanguageUI()
        {
            try
            {
                LanguageHelper.UpdateAllRegisteredTextBlocks();
                if (_mainWindow != null)
                {
                    var selectedCount = _mainWindow.Games.Count(g => g.IsSelected);
                    var totalCount = _mainWindow.Games.Count;
                    UpdateSelectionCounterText(selectedCount, totalCount);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Error refreshing language UI: {ex.Message}");
            }
        }

        #endregion

        #region Progress Overlays & Drag-Drop Import

        private void ShowDeleteProgressOverlay(bool show, string status = "Processing...", string title = "Deleting Games")
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    if (show)
                    {
                        string step1 = "Analyze Games";
                        string step2 = "Remove Entry";
                        string step3 = "Clean Cache";
                        string step4 = "Update Library";
                        string glyph = "\uE74D";

                        if (status.Contains("Both", StringComparison.OrdinalIgnoreCase) ||
                            status.Contains("&", StringComparison.OrdinalIgnoreCase) ||
                            status.Contains("and uninstalling", StringComparison.OrdinalIgnoreCase))
                        {
                            title = "Remove & Uninstall";
                            step1 = "Trigger Steam";
                            step2 = "Remove Entry";
                            step3 = "Clean Cache";
                            step4 = "Update Library";
                        }
                        else if (status.Contains("Uninstall", StringComparison.OrdinalIgnoreCase))
                        {
                            title = "Uninstalling Games";
                            step1 = "Verify Install";
                            step2 = "Trigger Steam";
                            step3 = "Clean Directory";
                            step4 = "Update Library";
                        }

                        modal.Configure(title, step1, step2, step3, step4, glyph);
                        modal.ShowModal(status, "Please wait while the operation completes...");
                        modal.UpdateProgressStep(1);
                    }
                    else
                    {
                        modal.HideModal();
                    }
                }

                if (DeleteProgressOverlay != null)
                    DeleteProgressOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

                if (show)
                {
                    if (DeleteProgressStatus != null) DeleteProgressStatus.Text = status;
                    if (DeleteProgressTitle != null && !string.IsNullOrWhiteSpace(title)) DeleteProgressTitle.Text = title;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Exception in ShowDeleteProgressOverlay: {ex.Message}");
            }
        }

        private void UpdateDeleteProgressStatus(string message, int step = 0)
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null && modal.IsOpen)
                {
                    if (step > 0) modal.UpdateProgressStep(step);
                    modal.UpdateStatus(message, message);
                    modal.SetProgress(step > 0 ? (step * 25) : 50, 100, step == 0);
                }

                if (DeleteProgressStatus != null)
                    DeleteProgressStatus.Text = message;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error updating delete progress status: {ex.Message}");
            }
        }

        private void ShowImportProgressOverlay(bool show, string status = "Processing...")
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    if (show)
                    {
                        modal.Configure("Importing Files", "Validate Files", "Extract Archives", "Deploy Lua & Manifest", "Update Library", "\uE896");
                        modal.ShowModal(status, "Please wait while files are processed and deployed...");
                        modal.UpdateProgressStep(1);
                    }
                    else
                    {
                        modal.HideModal();
                    }
                }

                if (ImportProgressOverlay != null)
                    ImportProgressOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

                if (show && ImportProgressStatus != null)
                    ImportProgressStatus.Text = status;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Exception in ShowImportProgressOverlay: {ex.Message}");
            }
        }

        private void UpdateImportProgressStatus(string message, int step = 0)
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null && modal.IsOpen)
                {
                    if (step > 0) modal.UpdateProgressStep(step);
                    modal.UpdateStatus(message, message);
                    modal.SetProgress(step > 0 ? (step * 25) : 50, 100, step == 0);
                }

                if (ImportProgressStatus != null)
                    ImportProgressStatus.Text = message;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error updating import progress status: {ex.Message}");
            }
        }

        private void UserControl_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                bool hasValidFiles = files.Any(f =>
                    f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".hzbak", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".spmb", StringComparison.OrdinalIgnoreCase));

                e.Effects = hasValidFiles ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }
        }

        private void UserControl_Drop(object sender, DragEventArgs e)
        {
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    ProcessDroppedFiles(files);
                    e.Handled = true;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error in Drop handler: {ex.Message}");
                ModernMessageBox.Show($"Error processing dropped files: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ProcessDroppedFiles(string[] files)
        {
            try
            {
                ShowImportProgressOverlay(true, "Validating dropped files...");
                UpdateImportProgressStatus("Validating dropped files...", 1);


                string steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrEmpty(steamPath))
                {
                    ModernMessageBox.Show("Steam path not found", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    ShowImportProgressOverlay(false);
                    return;
                }

                string pluginPath = Path.Combine(steamPath, "config", "stplug-in");
                string luaPath = Path.Combine(steamPath, "config", "lua");
                string depotCachePath = Path.Combine(steamPath, "depotcache");
                string depotCachePathOld = Path.Combine(steamPath, "config", "depotcache");

                Directory.CreateDirectory(pluginPath);
                Directory.CreateDirectory(luaPath);
                Directory.CreateDirectory(depotCachePath);
                Directory.CreateDirectory(depotCachePathOld);

                var (successCount, failureCount, processedFiles) = await Task.Run(() =>
                {
                    int sCount = 0;
                    int fCount = 0;
                    var pFiles = new List<string>();

                    foreach (string file in files)
                    {
                        try
                        {
                            if (file.EndsWith(".hzbak", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".spmb", StringComparison.OrdinalIgnoreCase))
                            {
                                Dispatcher.Invoke(() => UpdateImportProgressStatus($"Restoring backup: {Path.GetFileName(file)}...", 2));
                                if (ProcessBackupFile(file, pluginPath, luaPath, depotCachePath, depotCachePathOld))
                                {
                                    pFiles.Add(Path.GetFileName(file));
                                    sCount++;
                                }
                                else fCount++;
                            }
                            else if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            {
                                Dispatcher.Invoke(() => UpdateImportProgressStatus($"Extracting archive: {Path.GetFileName(file)}...", 2));
                                if (ProcessZipFile(file, pluginPath, luaPath, depotCachePath, depotCachePathOld))
                                {
                                    pFiles.Add(Path.GetFileName(file));
                                    sCount++;
                                }
                                else fCount++;
                            }
                            else if (file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                            {
                                Dispatcher.Invoke(() => UpdateImportProgressStatus($"Deploying: {Path.GetFileName(file)}...", 3));
                                File.Copy(file, Path.Combine(pluginPath, Path.GetFileName(file)), true);
                                File.Copy(file, Path.Combine(luaPath, Path.GetFileName(file)), true);
                                pFiles.Add(Path.GetFileName(file));
                                sCount++;
                            }
                            else if (file.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase))
                            {
                                Dispatcher.Invoke(() => UpdateImportProgressStatus($"Deploying: {Path.GetFileName(file)}...", 3));
                                File.Copy(file, Path.Combine(depotCachePath, Path.GetFileName(file)), true);
                                File.Copy(file, Path.Combine(depotCachePathOld, Path.GetFileName(file)), true);
                                pFiles.Add(Path.GetFileName(file));
                                sCount++;
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[GameLibraryView] Error processing file {file}: {ex.Message}");
                            fCount++;
                        }
                    }

                    return (sCount, fCount, pFiles);
                });

                UpdateImportProgressStatus("Refreshing library...", 4);
                await RefreshAsync();
                ShowImportProgressOverlay(false);

                if (failureCount == 0 && successCount > 0)
                {
                    string message = "Successfully processed " + successCount + " file(s):\n" +
                                     string.Join("\n", processedFiles.Select(f => $"  • {f}"));
                    ModernMessageBox.Show(message, "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else if (failureCount > 0)
                {
                    ModernMessageBox.Show(
                        $"Operation failed: {failureCount} file(s) could not be processed.\n\n" +
                        "Valid files must be .lua, .manifest, .zip, .hzbak, or .spmb files.",
                        "Operation Failed",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Exception in ProcessDroppedFiles: {ex.Message}");
                ShowImportProgressOverlay(false);
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool ProcessZipFile(string zipFilePath, string pluginPath, string luaPath, string depotCachePath, string depotCachePathOld)
        {
            try
            {
                string tempExtractPath = Path.Combine(Path.GetTempPath(), $"spm_extract_{Guid.NewGuid()}");
                Directory.CreateDirectory(tempExtractPath);

                try
                {
                    ZipFile.ExtractToDirectory(zipFilePath, tempExtractPath);
                    var luaFiles = Directory.GetFiles(tempExtractPath, "*.lua", SearchOption.AllDirectories);
                    var manifestFiles = Directory.GetFiles(tempExtractPath, "*.manifest", SearchOption.AllDirectories);

                    if (luaFiles.Length == 0 && manifestFiles.Length == 0)
                        return false;

                    foreach (var luaFile in luaFiles)
                    {
                        File.Copy(luaFile, Path.Combine(pluginPath, Path.GetFileName(luaFile)), true);
                        File.Copy(luaFile, Path.Combine(luaPath, Path.GetFileName(luaFile)), true);
                    }

                    foreach (var manifestFile in manifestFiles)
                    {
                        File.Copy(manifestFile, Path.Combine(depotCachePath, Path.GetFileName(manifestFile)), true);
                        File.Copy(manifestFile, Path.Combine(depotCachePathOld, Path.GetFileName(manifestFile)), true);
                    }

                    return true;
                }
                finally
                {
                    try
                    {
                        if (Directory.Exists(tempExtractPath))
                            Directory.Delete(tempExtractPath, true);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameLibraryView] Error processing zip file: {ex.Message}");
                return false;
            }
        }

        #endregion
    }
}
