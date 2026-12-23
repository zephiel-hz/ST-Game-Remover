#pragma warning disable CS0103 // The name does not exist

using System;

using System.Collections.Generic;

using System.Collections.ObjectModel;

using System.ComponentModel;

using System.IO;

using System.Linq;

using System.Net.Http;

using System.Text.Json;

using System.Threading.Tasks;

using System.Windows;

using System.Windows.Controls;

using System.Windows.Data;

using System.Windows.Media;

using System.Windows.Media.Animation;

using System.Globalization;
using SteamPluginManager.Helpers;
using SteamPluginManager.Services.API;
using SteamPluginManager.UI.Controls;



namespace SteamPluginManager.Views

{

    public class BypassFile : System.ComponentModel.INotifyPropertyChanged

    {

        public int? Id { get; set; }

        public int? AppId { get; set; }

        public string FileName { get; set; } = "";

        private string _name = "";

        public string Name

        {

            get => _name;

            set

            {

                if (_name != value)

                {

                    _name = value;

                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));

                }

            }

        }

        public string Version { get; set; } = "";

        public string FileSize { get; set; } = "";

        public string UpdatedDate { get; set; } = "";

        public string FileUrl { get; set; } = "";

        public string StorageProvider { get; set; } = "r2";

        public long? GitHubAssetId { get; set; }

        public string Description { get; set; } = "";

        public string Genre { get; set; } = "";
        public DateTime? CreatedAt { get; set; }
        public string Category { get; set; } = "OTHERS";
        public string CardSubtitleDisplay => !string.IsNullOrWhiteSpace(Genre)
            ? Genre
            : (AppId.HasValue && AppId.Value > 0
                ? $"AppID {AppId.Value}"
                : (!string.IsNullOrWhiteSpace(Category) ? Category : "Bypass"));



        private string? _thumbnailPath = null;

        public string? ThumbnailPath

        {

            get => string.IsNullOrWhiteSpace(_thumbnailPath) ? null : _thumbnailPath;

            set

            {

                var normalized = string.IsNullOrWhiteSpace(value) ? null : value;

                if (_thumbnailPath != normalized)

                {

                    _thumbnailPath = normalized;

                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ThumbnailPath)));

                }

            }

        }



        private bool _isSelected = false;

        public bool IsSelected

        {

            get => _isSelected;

            set

            {

                if (_isSelected != value)

                {

                    _isSelected = value;

                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));

                }

            }

        }



        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    }



    public partial class GameBypassView : UserControl

    {

        // Static cache to prevent refetching data when navigating back

        private static List<BypassFile>? _cachedFiles = null;
        private static bool _forceRefreshOnNextLoad = false;

        public static void InvalidateCache()
        {
            _cachedFiles = null;
            _lastFetchTime = DateTime.MinValue;
            _forceRefreshOnNextLoad = true;
            SteamPluginManager.R2Config.InvalidateListCache();
        }

        private static DateTime _lastFetchTime = DateTime.MinValue;

        private static readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(5); // Cache for 5 minutes



        public ObservableCollection<BypassFile> Files { get; set; }



        private System.ComponentModel.ICollectionView _filesView;



        private readonly HttpClient _httpClient = new();



        private readonly string _thumbnailCacheFolder = Path.Combine(

            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),

            "SteamPluginManager", "ThumbnailCache");



        private List<BypassFile> _allFiles = new();

        private int _currentPage = 0;

        private const int ROWS_PER_PAGE = 10;

        private int _pageSize = ROWS_PER_PAGE;

        private List<BypassFile> _lastFilteredFiles = new();

        private string _selectedCategory = string.Empty;

        private string _currentSortOrder = "NameAsc";



        private static readonly HashSet<int> KnownRockstarAppIds = new()

        {

            271590,  // Grand Theft Auto V

            1174180, // Red Dead Redemption 2

            1404210, // Red Dead Redemption

            12170,   // Grand Theft Auto: San Andreas

            12180,   // Grand Theft Auto: Vice City

            12190,   // Grand Theft Auto III

            1546970, // Grand Theft Auto: The Trilogy

            1546990, // Grand Theft Auto: San Andreas - The Definitive Edition

            1547000, // Grand Theft Auto: Vice City - The Definitive Edition

            1546980, // Grand Theft Auto III - The Definitive Edition

            12200,   // Bully: Scholarship Edition

            204100,  // Max Payne 3

            12140,   // Max Payne 2

            12150,   // Max Payne

            110800,  // L.A. Noire

            266850   // Grand Theft Auto IV

        };



        private static readonly HashSet<int> KnownEaAppIds = new()

        {

            1222680, // Need for Speed Heat

            1693980, // Dead Space

            1845910, // Dragon Age: The Veilguard

            3654560, // Plants vs. Zombies: Replanted

            1238810, // Battlefield V

            1238840, // Battlefield 1

            1238860, // Battlefield 4

            1517290, // Battlefield 2042

            1794680, // EA SPORTS FC 24

            2195250, // EA SPORTS FC 25

            1172380, // STAR WARS Jedi: Fallen Order

            1774580, // STAR WARS Jedi: Survivor

            1849250, // WILD HEARTS

            1426210, // It Takes Two

            1225570, // Unravel Two

            1262560, // Need for Speed Unbound

            1262540, // Need for Speed Payback

            1222670, // The Sims 4

            1237950, // STAR WARS: Squadrons

            1237970, // Titanfall 2

            1172470, // Apex Legends

            1328670, // Mass Effect Legendary Edition

            24720,   // Command & Conquer 3

            17460,   // Mass Effect (2007)

            24980,   // Mass Effect 2

            997010,  // EA SPORTS WRC

            1846380, // F1 23

            2488620  // F1 24

        };



        private static readonly HashSet<int> KnownUbisoftAppIds = new()

        {

            3159330, // Assassin's Creed Shadows

            3193030, // Assassin's Creed Shadows (alt)

            208480,  // Assassin's Creed® III

            2063840, // Assassin's Creed® III (alt)

            3751950, // Assassin's Creed Black Flag Resynced

            2208920, // Assassin's Creed Valhalla

            289650,  // Assassin's Creed® Unity

            582160,  // Assassin's Creed Origins

            812140,  // Assassin's Creed Odyssey

            33230,   // Assassin's Creed 2

            3035570, // Assassin's Creed Mirage

            15100,   // Assassin's Creed Director's Cut

            2840770, // Avatar: Frontiers of Pandora

            2842040, // Star Wars Outlaws

            2751000, // Prince of Persia The Lost Crown

            646910,  // The Crew 2

            1934680, // The Crew 2 (alt)

            241560,  // The Crew

            2668510, // The Crew Motorfest

            552520,  // Far Cry 5

            962130,  // Far Cry New Dawn

            2225070, // Far Cry 6

            2420110, // Watch Dogs: Legion

            447040,  // Watch_Dogs 2

            243470,  // Watch_Dogs

            359550,  // Tom Clancy's Rainbow Six Siege

            2231380, // Tom Clancy's Ghost Recon Breakpoint

            460930,  // Tom Clancy's Ghost Recon Wildlands

            2229850, // Tom Clancy's The Division 2

            365590,  // Tom Clancy's The Division

            2225080, // Riders Republic

            544920,  // For Honor

            2420510, // Skull and Bones

            982700,  // The Settlers

            916440,  // Anno 1800

            219990   // Rayman Legends

        };



        private static readonly HashSet<int> KnownDenuvoAppIds = new()

        {

            1113000, // Persona 4 Golden

            1237320, // Sonic Frontiers

            1382330, // Persona 5 Strikers

            1659040, // HITMAN World of Assassination

            1687950, // Persona 5 Royal

            1941540, // Mafia: The Old Country

            1971870, // Mortal Kombat 1

            2161700, // Persona 3 Reload

            2215200, // LEGO Batman: Legacy of the Dark Knight

            2358720, // Black Myth: Wukong

            2373990, // Solo Leveling: ARISE OVERDRIVE

            2680010, // The First Berserker: Khazan

            287700,  // METAL GEAR SOLID V: THE PHANTOM PAIN

            3357650, // PRAGMATA

            3764200, // Resident Evil Requiem

            637650,  // FINAL FANTASY XV WINDOWS EDITION

            779340,  // Total War: THREE KINGDOMS

            990080,  // Hogwarts Legacy

            1875830, // Shin Megami Tensei V: Vengeance

            2620600, // Metaphor: ReFantazio

            2022370, // Sonic Superstars

            1142710, // Total War: WARHAMMER III

            594570,  // Total War: WARHAMMER II

            2072450, // Like a Dragon: Infinite Wealth

            2375550, // Like a Dragon Gaiden

            2058190, // Lost Judgment

            2058180, // Judgment

            1364780, // Street Fighter 6

            2050650, // Resident Evil 4 Remake

            1196590, // Resident Evil Village

            883710,  // Resident Evil 2 Remake

            2186320, // Dead Island 2

            668580,  // Atomic Heart

            1026300, // Sniper Elite 5

            1030830, // Mafia: Definitive Edition

            1490890, // Demon Slayer: Kimetsu no Yaiba

            1599340, // Lies of P

            2239550, // Monster Hunter Wilds

            2246340, // Company of Heroes 3

            1675200, // Monster Hunter Rise

            1824220, // Gotham Knights

            1962700, // Football Manager 2024

            1778820  // TEKKEN 8

        };



        // Debounce timer for SizeChanged to prevent multiple rapid refreshes during window state transitions

        private System.Windows.Threading.DispatcherTimer? _sizeChangeDebounceTimer;

        private System.Windows.Threading.DispatcherTimer? _thumbnailLoadDebounceTimer;

        private readonly HashSet<string> _thumbnailLoadRequestedKeys = new(StringComparer.OrdinalIgnoreCase);

        private const double MIN_CARD_WIDTH = 250;

        private const int MAX_THUMBNAILS_TO_LOAD = 48;

        // Runtime reference to the generated WrapPanel from the ItemsControl template

        private WrapPanel? CardPanel;

        private static double _cachedScrollOffset = 0;

        private bool _hasRestoredScrollPosition = false;



        public GameBypassView()

        {

            try

            {

                InitializeComponent();

                LogDebug("InitializeComponent succeeded");

            }

            catch (Exception ex)

            {

                LogDebug($"InitializeComponent error: {ex.GetType().Name} - {ex.Message}");

            }



            Files = new ObservableCollection<BypassFile>();

            LogDebug("Files collection initialized");



            DataContext = this;

            LogDebug("DataContext set");



            _filesView = CollectionViewSource.GetDefaultView(Files);

            _filesView.Filter = FileFilterPredicate;

            LogDebug("ICollectionView setup completed for search filtering");



            Directory.CreateDirectory(_thumbnailCacheFolder);

            LogDebug($"Thumbnail cache folder initialized: {_thumbnailCacheFolder}");



            Loaded += GameBypassView_Loaded;

            Unloaded += GameBypassView_Unloaded;

            SizeChanged += UserControl_SizeChanged;

            InitializeThumbnailLoadDebounceTimer();



            // ItemsControl creates its items panel at runtime; capture it once loaded

            FileCards.Loaded += (s, e) =>

            {

                try

                {

                    CardPanel = FindVisualChild<WrapPanel>(FileCards);

                    UpdateCardPanelLayout();

                }

                catch { }

            };

            LogDebug("GameBypassView constructor completed");

        }



        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject

        {

            if (parent == null) return null;

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);

            for (int i = 0; i < count; i++)

            {

                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);

                if (child is T typed) return typed;

                var result = FindVisualChild<T>(child);

                if (result != null) return result;

            }

            return null;

        }



        private void InitializeThumbnailLoadDebounceTimer()

        {

            _thumbnailLoadDebounceTimer = new System.Windows.Threading.DispatcherTimer

            {

                Interval = TimeSpan.FromMilliseconds(80)

            };

            _thumbnailLoadDebounceTimer.Tick += ThumbnailLoadDebounceTimer_Tick;

        }



        private void ThumbnailLoadDebounceTimer_Tick(object? sender, EventArgs e)

        {

            try

            {

                _thumbnailLoadDebounceTimer?.Stop();



                int queued = 0;

                foreach (var file in Files)

                {

                    if (queued >= MAX_THUMBNAILS_TO_LOAD)

                        break;



                    if (file.AppId.HasValue && file.AppId > 0 && string.IsNullOrEmpty(file.ThumbnailPath))

                    {

                        string requestKey = file.AppId?.ToString() ?? file.FileName;

                        if (_thumbnailLoadRequestedKeys.Add(requestKey))

                        {

                            _ = FetchAndCacheSteamThumbnailWithRetry(file);

                            queued++;

                        }

                    }

                }



                LogDebug($"Queued thumbnail loads for {queued} active bypass cards");

            }

            catch (Exception ex)

            {

                LogDebug($"Thumbnail debounce handler error: {ex.Message}");

            }

        }



        private void StartSpinnerAnimation()

        {

            try

            {

                var spinnerRotate = FindName("SpinnerRotate") as System.Windows.Media.RotateTransform;

                if (spinnerRotate != null)

                {

                    var animation = new System.Windows.Media.Animation.DoubleAnimation

                    {

                        From = 0,

                        To = 360,

                        Duration = new System.Windows.Duration(System.TimeSpan.FromSeconds(2)),

                        RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever

                    };

                    spinnerRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, animation);

                }

            }

            catch (Exception ex)

            {

                LogDebug($"Error starting spinner animation: {ex.Message}");

            }

        }



        private async void GameBypassView_Loaded(object sender, RoutedEventArgs e)

        {

            try

            {

                var loadingOverlay = FindName("LoadingOverlay") as Grid;
                if (loadingOverlay != null)
                {
                    StopContinuousLoadingAnimation();
                    loadingOverlay.Visibility = Visibility.Collapsed;
                }



                LogDebug("[GameBypassView_Loaded] View loaded");



                var debugInfo = FindName("DebugInfo") as TextBlock;

                if (debugInfo != null)

                    debugInfo.Text = $"DEBUG: Files count before load = {Files.Count}";



                RegisterTextElements();



                if (FindName("SortComboBox") is ComboBox sortComboBox)

                {

                    foreach (ComboBoxItem item in sortComboBox.Items)

                    {

                        if (item.Tag as string == _currentSortOrder)

                        {

                            sortComboBox.SelectedItem = item;

                            break;

                        }

                    }

                }



                if (FindName("SearchBox") is TextBox searchBox)

                {

                    searchBox.Foreground = Application.Current.FindResource("ForegroundBrush") as System.Windows.Media.Brush;

                }



                // Prepare scroll handlers for restore/caching

                if (FindName("CardsScrollViewer") is ScrollViewer sc)

                {

                    sc.ScrollChanged -= CardsScrollViewer_ScrollChanged;

                    sc.ScrollChanged += CardsScrollViewer_ScrollChanged;

                }

                _hasRestoredScrollPosition = false;



                bool forceRefresh = _forceRefreshOnNextLoad;
                _forceRefreshOnNextLoad = false;
                if (_isCategoryRevealed && (!_hasLoadedBypassData || forceRefresh))
                {
                    await EnsureBypassDataLoadedAsync(forceRefresh);
                }
                else if (forceRefresh && _hasLoadedBypassData)
                {
                    _hasLoadedBypassData = false;
                }
                else if (_isCategoryRevealed && _hasLoadedBypassData)
                {
                    RecalculateActiveLayout();
                    RestoreScrollPosition();
                }

                LogDebug($"GameBypassView_Loaded completed. Instant ready (revealed={_isCategoryRevealed}).");

            }

            catch (Exception ex)

            {

                ShowError($"Error loading view: {ex.Message}");

                Logger.Log($"[GameBypassView] Error: {ex.Message}");



                var debugInfo = FindName("DebugInfo") as TextBlock;

                if (debugInfo != null)

                    debugInfo.Text = $"ERROR: {ex.Message}";



                var loadingOverlay = FindName("LoadingOverlay") as Grid;

                if (loadingOverlay != null)

                {

                    StopContinuousLoadingAnimation();

                    loadingOverlay.Visibility = Visibility.Collapsed;

                }

            }

        }



        private void HideLoadingOverlayWhenLayoutReady()

        {

            try

            {

                var overlay = FindName("LoadingOverlay") as Grid;

                var fileCards = FindName("FileCards") as ItemsControl;



                // Hide content initially to avoid flicker while layout stabilizes

                if (fileCards != null)

                    fileCards.Visibility = Visibility.Hidden;



                if (!_isCategoryRevealed || FindName("CardsScrollViewer") is not ScrollViewer viewer || viewer.Visibility != Visibility.Visible)

                {

                    // Fallback: nothing to wait for

                    if (overlay != null)

                    {

                        StopContinuousLoadingAnimation();

                        overlay.Visibility = Visibility.Collapsed;

                    }

                    if (fileCards != null)

                        fileCards.Visibility = Visibility.Visible;

                    return;

                }



                EventHandler? layoutHandler = null;

                layoutHandler = (s, e) =>

                {

                    try

                    {

                        // Ensure item widths are computed

                        UpdateCardPanelLayout();



                        if (CardPanel != null && CardPanel.ItemWidth > 0)

                        {

                            viewer.LayoutUpdated -= layoutHandler;

                            // Restore scroll after measurement

                            RestoreScrollPosition();



                            if (fileCards != null)

                                fileCards.Visibility = Visibility.Visible;



                            if (overlay != null)

                            {

                                StopContinuousLoadingAnimation();

                                overlay.Visibility = Visibility.Collapsed;

                            }

                        }

                    }

                    catch { }

                };



                viewer.LayoutUpdated += layoutHandler;



                // Kick one render pass to encourage layout

                viewer.Dispatcher.BeginInvoke(new Action(() => UpdateCardPanelLayout()), System.Windows.Threading.DispatcherPriority.Render);

            }

            catch (Exception ex)

            {

                LogDebug($"HideLoadingOverlayWhenLayoutReady error: {ex.Message}");

            }

        }



        private void GameBypassView_Unloaded(object sender, RoutedEventArgs e)

        {

            try

            {

                // Clean up debounce timer

                if (_sizeChangeDebounceTimer != null)

                {

                    _sizeChangeDebounceTimer.Stop();

                    _sizeChangeDebounceTimer = null;

                }



                if (_thumbnailLoadDebounceTimer != null)

                {

                    _thumbnailLoadDebounceTimer.Stop();

                    _thumbnailLoadDebounceTimer = null;

                }

                if (FindName("CardsScrollViewer") is ScrollViewer sc2)

                {

                    sc2.ScrollChanged -= CardsScrollViewer_ScrollChanged;

                    sc2.LayoutUpdated -= CardsScrollViewer_LayoutUpdated;

                }

            }

            catch (Exception ex)

            {

                LogDebug($"[GameBypassView_Unloaded] Error: {ex.Message}");

            }

        }



        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)

        {

            ApplyFilters();

        }



        private bool _isCategoryRevealed = false;
        private bool _hasLoadedBypassData = false;
        private bool _isLoadingBypassData = false;

        private async void CategoryFilter_Checked(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is RadioButton rb && rb.Tag is string tag)
                {
                    _selectedCategory = tag.ToUpperInvariant();
                    LogDebug($"Category selected: {_selectedCategory}");

                    RevealCategoryList();

                    if (_hasLoadedBypassData)
                    {
                        ApplyFilters();
                    }
                    else
                    {
                        await EnsureBypassDataLoadedAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                LogDebug($"CategoryFilter_Checked error: {ex.Message}");
            }
        }

        private async Task EnsureBypassDataLoadedAsync(bool forceRefresh = false)
        {
            if (_isLoadingBypassData) return;
            _isLoadingBypassData = true;

            try
            {
                if (InlineListLoadingPanel != null)
                {
                    InlineListLoadingPanel.Visibility = Visibility.Visible;
                    var spin = new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9))
                    {
                        RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
                    };
                    InlineSpinnerRotate?.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, spin);
                }

                await LoadFilesFromSource(forceRefresh);
                _hasLoadedBypassData = true;
                ApplyFilters();
                SetupLazyThumbnailLoading();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassView] EnsureBypassDataLoadedAsync error: {ex.Message}");
            }
            finally
            {
                if (InlineListLoadingPanel != null)
                {
                    InlineSpinnerRotate?.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
                    InlineListLoadingPanel.Visibility = Visibility.Collapsed;
                }
                _isLoadingBypassData = false;
            }
        }

        private void RevealCategoryList()
        {
            if (_isCategoryRevealed) return;
            _isCategoryRevealed = true;

            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };

            if (ProviderShowcaseGrid != null)
            {
                Grid.SetRowSpan(ProviderShowcaseGrid, 1);
                ProviderShowcaseGrid.VerticalAlignment = VerticalAlignment.Top;

                var slideUp = new System.Windows.Media.Animation.DoubleAnimation(150, 0, TimeSpan.FromMilliseconds(260))
                {
                    EasingFunction = ease
                };
                ProviderShowcaseTranslate?.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideUp);
            }

            if (BypassSearchBar != null)
            {
                BypassSearchBar.Visibility = Visibility.Visible;
                var fadeBar = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                {
                    BeginTime = TimeSpan.FromMilliseconds(160)
                };
                BypassSearchBar.BeginAnimation(OpacityProperty, fadeBar);
            }

            if (BypassListGrid != null)
            {
                BypassListGrid.Visibility = Visibility.Visible;
                var fadeList = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
                {
                    BeginTime = TimeSpan.FromMilliseconds(160)
                };
                var slideList = new System.Windows.Media.Animation.DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(240))
                {
                    BeginTime = TimeSpan.FromMilliseconds(160),
                    EasingFunction = ease
                };
                BypassListGrid.BeginAnimation(OpacityProperty, fadeList);
                BypassListTranslate?.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideList);
            }
        }



        private static bool IsEaGame(BypassFile file)

        {

            if (file.AppId.HasValue && KnownEaAppIds.Contains(file.AppId.Value))

                return true;



            string name = file.Name ?? "";

            string fileName = file.FileName ?? "";



            string[] eaKeywords = new[]

            {

                "need for speed", "dead space", "dragon age", "plants vs", "pvz",

                "battlefield", "ea sports", "fifa", "mass effect", "the sims",

                "sims 4", "star wars jedi", "jedi: fallen", "jedi: survivor",

                "titanfall", "apex legends", "wild hearts", "it takes two",

                "unravel", "electronic arts", "burnout", "crysis"

            };



            foreach (var kw in eaKeywords)

            {

                if (name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||

                    fileName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)

                {

                    return true;

                }

            }



            return false;

        }



        private static bool IsUbisoftGame(BypassFile file)

        {

            if (file.AppId.HasValue && KnownUbisoftAppIds.Contains(file.AppId.Value))

                return true;



            string name = file.Name ?? "";

            string fileName = file.FileName ?? "";



            string[] ubiKeywords = new[]

            {

                "assassin", "creed", "avatar", "star wars outlaws", "outlaws",

                "prince of persia", "the crew", "far cry", "watch dogs", "watch_dogs",

                "tom clancy", "ghost recon", "rainbow six", "the division", "division 2",

                "splinter cell", "rayman", "immortals fenyx", "skull and bones",

                "riders republic", "for honor", "ubisoft", "anno 1800"

            };



            foreach (var kw in ubiKeywords)

            {

                if (name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||

                    fileName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)

                {

                    return true;

                }

            }



            return false;

        }



        private static bool IsDenuvoGame(BypassFile file)

        {

            if (file.AppId.HasValue && KnownDenuvoAppIds.Contains(file.AppId.Value))

                return true;



            string name = file.Name ?? "";

            string desc = file.Description ?? "";

            string genre = file.Genre ?? "";



            if (desc.IndexOf("denuvo", StringComparison.OrdinalIgnoreCase) >= 0 ||

                genre.IndexOf("denuvo", StringComparison.OrdinalIgnoreCase) >= 0 ||

                name.IndexOf("denuvo", StringComparison.OrdinalIgnoreCase) >= 0)

            {

                return true;

            }



            string[] denuvoKeywords = new[]

            {

                "black myth", "wukong", "persona", "shin megami tensei", "metaphor",

                "sonic frontiers", "sonic superstars", "mortal kombat", "hogwarts legacy",

                "three kingdoms", "warhammer iii", "infinite wealth", "like a dragon",

                "lost judgment", "judgment", "street fighter", "dead island", "atomic heart",

                "sniper elite", "final fantasy xv", "mafia", "hitman", "metal gear",

                "phantom pain", "khazan", "berserker", "requiem", "pragmata",

                "solo leveling", "batman"

            };



            foreach (var kw in denuvoKeywords)

            {

                if (name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)

                    return true;

            }



            return false;

        }



        private static bool IsRockstarGame(BypassFile file)

        {

            if (file.AppId.HasValue && KnownRockstarAppIds.Contains(file.AppId.Value))

                return true;



            string name = file.Name ?? "";

            string fileName = file.FileName ?? "";



            string[] rockstarKeywords = new[]

            {

                "rockstar", "grand theft auto", "gta ", "gta:", "gta-", "gta v", "gta iv", "gta iii",

                "red dead", "max payne", "l.a. noire", "la noire", "bully"

            };



            foreach (var kw in rockstarKeywords)

            {

                if (name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||

                    fileName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)

                {

                    return true;

                }

            }



            return false;

        }



        public string GetGameCategory(BypassFile file) => ResolveBypassCategoryStatic(file);

        internal static string ResolveBypassCategoryStatic(BypassFile file)
        {
            if (file == null)
                return "OTHERS";

            if (!string.IsNullOrWhiteSpace(file.Category))
            {
                var upper = file.Category.Trim().ToUpperInvariant();
                if (upper == "DENUVO" || upper == "UBISOFT" || upper == "EA" || upper == "ROCKSTAR")
                {
                    return upper;
                }
            }

            // Fallback hierarchy if category not explicitly populated from R2 folder
            if (IsRockstarGame(file))
                return "ROCKSTAR";

            if (IsEaGame(file))
                return "EA";

            if (IsUbisoftGame(file))
                return "UBISOFT";

            if (IsDenuvoGame(file))
                return "DENUVO";

            return "OTHERS";
        }



        private void ApplyFilters()
        {
            if (!_isCategoryRevealed) return;

            try

            {

                string searchText = SearchBox?.Text?.Trim().ToLowerInvariant() ?? "";



                var query = _allFiles.AsEnumerable();



                // 1. Filter by Category

                if (!string.IsNullOrWhiteSpace(_selectedCategory) && !string.Equals(_selectedCategory, "ALL", StringComparison.OrdinalIgnoreCase))

                {

                    query = query.Where(f => string.Equals(GetGameCategory(f), _selectedCategory, StringComparison.OrdinalIgnoreCase));

                }



                // 2. Filter by Search Query

                if (!string.IsNullOrWhiteSpace(searchText))

                {

                    query = query.Where(f =>

                        (f.Name?.ToLowerInvariant().Contains(searchText) ?? false) ||

                        (f.FileName?.ToLowerInvariant().Contains(searchText) ?? false) ||

                        (f.AppId.HasValue && f.AppId.Value.ToString().Contains(searchText))

                    );

                }



                var filteredFiles = ApplySortOrder(query).ToList();



                _lastFilteredFiles = filteredFiles;

                _currentPage = 0;

                DisplayCurrentPage();

            }

            catch (Exception ex)

            {

                LogDebug($"Error in ApplyFilters: {ex.Message}");

            }

        }



        private IEnumerable<BypassFile> ApplySortOrder(IEnumerable<BypassFile> query)

        {

            return _currentSortOrder switch

            {

                "NameDesc" => query.OrderByDescending(f => f.Name ?? ""),

                "DateDesc" => query.OrderByDescending(f => f.CreatedAt ?? DateTime.MinValue).ThenBy(f => f.Name ?? ""),

                "DateAsc" => query.OrderBy(f => f.CreatedAt ?? DateTime.MaxValue).ThenBy(f => f.Name ?? ""),

                _ => query.OrderBy(f => f.Name ?? "")

            };

        }



        private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)

        {

            if (sender is ComboBox comboBox && comboBox.SelectedItem is ComboBoxItem selectedItem)

            {

                if (selectedItem.Tag is string sortOrder)

                {

                    _currentSortOrder = sortOrder;

                    ApplyFilters();

                }

            }

        }



        public void SetSortOrder(string sortOrder)

        {

            _currentSortOrder = sortOrder;

            _selectedCategory = string.Empty;

            _currentPage = 0;



            if (FindName("SearchBox") is TextBox searchBox)

            {

                searchBox.Text = "";

            }



            if (FindName("SortComboBox") is ComboBox sortComboBox)

            {

                foreach (ComboBoxItem item in sortComboBox.Items)

                {

                    if (item.Tag as string == sortOrder)

                    {

                        sortComboBox.SelectedItem = item;

                        break;

                    }

                }

            }



            _isCategoryRevealed = false;
            _selectedCategory = string.Empty;
            foreach (var name in new[] { "CategoryAll", "CategoryDenuvo", "CategoryUbisoft", "CategoryEA", "CategoryRockstar", "CategoryOthers" })
            {
                if (FindName(name) is RadioButton rb)
                    rb.IsChecked = false;
            }
            if (ProviderShowcaseGrid != null)
            {
                Grid.SetRowSpan(ProviderShowcaseGrid, 3);
                ProviderShowcaseGrid.VerticalAlignment = VerticalAlignment.Center;
                ProviderShowcaseTranslate?.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
                if (ProviderShowcaseTranslate != null) ProviderShowcaseTranslate.Y = 0;
            }
            if (BypassSearchBar != null)
            {
                BypassSearchBar.Visibility = Visibility.Collapsed;
                BypassSearchBar.BeginAnimation(OpacityProperty, null);
                BypassSearchBar.Opacity = 0;
            }
            if (BypassListGrid != null)
            {
                BypassListGrid.Visibility = Visibility.Collapsed;
                BypassListGrid.BeginAnimation(OpacityProperty, null);
                BypassListGrid.Opacity = 0;
            }



            if (_allFiles != null && _allFiles.Count > 0)

            {

                ApplyFilters();

            }

        }



        private bool FileFilterPredicate(object obj)

        {

            if (obj is not BypassFile file)

                return false;



            if (FindName("SearchBox") is not TextBox searchBox)

                return true;



            string searchText = searchBox.Text?.ToLower() ?? "";

            if (string.IsNullOrWhiteSpace(searchText))

                return true;



            return (file.Name?.ToLower().Contains(searchText) ?? false) ||

                   (file.FileName?.ToLower().Contains(searchText) ?? false);

        }



        private void RegisterTextElements()

        {

            try

            {

                if (FindName("BypassTitle") is TextBlock bypassTitle)

                    bypassTitle.Text = "Game Bypass";

                if (FindName("BypassSubtitle") is TextBlock bypassSubtitle)

                    bypassSubtitle.Text = "DRM Protection Bypass Tools";

                if (FindName("BackButtonText") is TextBlock backButtonText)

                    backButtonText.Text = "Back";

            }

            catch (Exception ex)

            {

                LogDebug($"[GameBypassView] RegisterTextElements error: {ex.Message}");

            }

        }



        private async Task LoadFilesFromSource(bool forceRefresh = false)

        {

            try

            {

                LogDebug("=== GameBypassView.LoadFilesFromSource STARTED ===");

                LogDebug($"Files before load: {Files.Count} items");



                // Check if we have valid cached data

                bool hasValidCache = !forceRefresh && _cachedFiles != null &&

                                   (DateTime.Now - _lastFetchTime) < _cacheDuration;



                if (hasValidCache)

                {

                    LogDebug("✓ Using cached GameBypass data to avoid refetching");

                    // Load from cache

                    _allFiles.Clear();

                    _allFiles.AddRange(_cachedFiles);

                    ApplyFilters();



                    var debugInfoCache = FindName("DebugInfo") as TextBlock;

                    if (debugInfoCache != null)

                        debugInfoCache.Text = $"DEBUG: Loaded {Files.Count} files from cache ✓";



                    LogDebug($"Final result: {Files.Count} files loaded from cache");

                    LogDebug("=== GameBypassView.LoadFilesFromSource COMPLETED (FROM CACHE) ===");

                    return;

                }



                var debugInfo = FindName("DebugInfo") as TextBlock;

                var loadingStatusText = FindName("LoadingStatusText") as TextBlock;



                if (loadingStatusText != null)

                    loadingStatusText.Text = "Fetching data from database...";

                if (debugInfo != null)

                    debugInfo.Text = "DEBUG: Fetching data from R2...";



                string thumbFolder = _thumbnailCacheFolder;
                var loadedFiles = await Task.Run(async () =>
                {
                    var r2Task = SteamPluginManager.R2Config.ListFilesAsync(forceRefresh: forceRefresh);
                    var githubTask = GitHubReleaseStorageService.TryListGameBypassAssetsAsync();
                    var supaTask = SteamPluginManager.SteamDataUpdater.GetAllRecordsAsync();
                    await Task.WhenAll(r2Task, githubTask, supaTask);

                    var r2Files = r2Task.Result;
                    var githubFiles = githubTask.Result;
                    var supabaseRecords = supaTask.Result;

                    var byAppId = new Dictionary<int, SteamPluginManager.SteamDataUpdater.Record>();
                    var byFileName = new Dictionary<string, SteamPluginManager.SteamDataUpdater.Record>(StringComparer.OrdinalIgnoreCase);
                    foreach (var rec in supabaseRecords)
                    {
                        if (rec.AppId > 0 && !byAppId.ContainsKey(rec.AppId))
                            byAppId[rec.AppId] = rec;
                        if (!string.IsNullOrWhiteSpace(rec.FileName) && !byFileName.ContainsKey(rec.FileName))
                            byFileName[rec.FileName] = rec;
                    }

                    var result = new List<BypassFile>(r2Files.Count + githubFiles.Count);
                    foreach (var r2file in r2Files)
                    {
                        if (string.IsNullOrWhiteSpace(r2file.Key) || r2file.Key.EndsWith("/") || !r2file.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string r2FileName = System.IO.Path.GetFileName(r2file.Key);
                        int? appId = SteamPluginManager.SteamManifestHelper.ExtractAppIdFromFilename(r2FileName);

                        string category = "OTHERS";
                        var pathParts = r2file.Key.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                        if (pathParts.Length >= 3 && string.Equals(pathParts[0], "gamebypass", StringComparison.OrdinalIgnoreCase))
                            category = pathParts[1].Trim().ToUpperInvariant();
                        else if (pathParts.Length == 2 && !string.Equals(pathParts[0], "gamebypass", StringComparison.OrdinalIgnoreCase))
                            category = pathParts[0].Trim().ToUpperInvariant();

                        SteamPluginManager.SteamDataUpdater.Record? meta = null;
                        if (appId.HasValue && byAppId.TryGetValue(appId.Value, out var mById))
                            meta = mById;
                        else if (byFileName.TryGetValue(r2FileName, out var mByName))
                            meta = mByName;
                        else if (byFileName.TryGetValue(r2file.Key, out var mByKey))
                            meta = mByKey;

                        if (meta != null && meta.AppId > 0)
                            appId = meta.AppId;

                        string? cachedGameName = appId.HasValue ? CacheManager.GetGameName(appId.Value) : null;
                        string cachedGenre = appId.HasValue ? CacheManager.GetGameGenre(appId.Value) ?? string.Empty : string.Empty;
                        var bypassFile = new BypassFile
                        {
                            FileName = r2file.Key,
                            FileUrl = r2file.Url,
                            StorageProvider = "r2",
                            Name = !string.IsNullOrWhiteSpace(meta?.Name) && !long.TryParse(meta.Name.Trim(), out _) && !meta.Name.StartsWith("App ")
                                        ? meta.Name
                                        : (!string.IsNullOrWhiteSpace(cachedGameName)
                                            ? cachedGameName
                                            : System.IO.Path.GetFileNameWithoutExtension(r2FileName)),
                            AppId = appId,
                            Id = meta?.Id,
                            Description = meta?.Description ?? string.Empty,
                            Genre = !string.IsNullOrWhiteSpace(meta?.Genre) ? meta.Genre : cachedGenre,
                            Category = category,
                            CreatedAt = r2file.LastModified
                        };

                        if (appId.HasValue && appId.Value > 0)
                        {
                            string? portraitUri = SharedHttpClient.TryGetCachedPortraitUri(appId.Value, thumbFolder);
                            if (!string.IsNullOrEmpty(portraitUri))
                                bypassFile.ThumbnailPath = portraitUri;
                        }

                        result.Add(bypassFile);
                    }

                    var existingKeys = result
                        .Select(f => $"{f.Category}|{Path.GetFileName(f.FileName)}")
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var githubFile in githubFiles)
                    {
                        string dedupeKey = $"{githubFile.Category}|{githubFile.Name}";
                        if (!existingKeys.Add(dedupeKey))
                            continue;

                        int? appId = SteamPluginManager.SteamManifestHelper.ExtractAppIdFromFilename(githubFile.Name);
                        SteamPluginManager.SteamDataUpdater.Record? meta = null;
                        if (appId.HasValue && byAppId.TryGetValue(appId.Value, out var mById))
                            meta = mById;
                        else if (byFileName.TryGetValue(githubFile.Name, out var mByName))
                            meta = mByName;
                        if (meta != null && meta.AppId > 0)
                            appId = meta.AppId;

                        string? cachedGameName = appId.HasValue ? CacheManager.GetGameName(appId.Value) : null;
                        string cachedGenre = appId.HasValue ? CacheManager.GetGameGenre(appId.Value) ?? string.Empty : string.Empty;
                        var bypassFile = new BypassFile
                        {
                            FileName = $"github/{githubFile.Category}/{githubFile.Name}",
                            FileUrl = githubFile.DownloadUrl,
                            StorageProvider = "github",
                            GitHubAssetId = githubFile.Id,
                            Name = !string.IsNullOrWhiteSpace(meta?.Name) && !long.TryParse(meta.Name.Trim(), out _) && !meta.Name.StartsWith("App ")
                                ? meta.Name
                                : (!string.IsNullOrWhiteSpace(cachedGameName)
                                    ? cachedGameName
                                    : Path.GetFileNameWithoutExtension(githubFile.Name)),
                            AppId = appId,
                            Id = meta?.Id,
                            Description = meta?.Description ?? string.Empty,
                            Genre = !string.IsNullOrWhiteSpace(meta?.Genre) ? meta.Genre : cachedGenre,
                            Category = githubFile.Category,
                            CreatedAt = githubFile.UpdatedAt,
                            FileSize = DevView.FormatStorageBytes(githubFile.Size)
                        };
                        if (appId.HasValue && appId.Value > 0)
                        {
                            string? portraitUri = SharedHttpClient.TryGetCachedPortraitUri(appId.Value, thumbFolder);
                            if (!string.IsNullOrEmpty(portraitUri))
                                bypassFile.ThumbnailPath = portraitUri;
                        }

                        if (appId.HasValue && appId.Value > 0 && string.IsNullOrWhiteSpace(bypassFile.Genre))
                        {
                            try
                            {
                                var steamInfo = await SteamPluginManager.SteamManifestHelper.GetGameInfoFromSteamAsync(appId.Value);
                                if (steamInfo != null)
                                {
                                    if (!string.IsNullOrWhiteSpace(steamInfo.Name) &&
                                        (string.IsNullOrWhiteSpace(bypassFile.Name) || long.TryParse(bypassFile.Name, out _)))
                                    {
                                        bypassFile.Name = steamInfo.Name;
                                    }
                                    bypassFile.Genre = steamInfo.Genre ?? string.Empty;
                                    CacheManager.SaveGameData(appId.Value, bypassFile.Name, bypassFile.Genre);
                                }
                            }
                            catch (Exception ex)
                            {
                                Logger.Log($"[GameBypassView] Steam metadata fallback failed for AppID {appId.Value}: {ex.Message}");
                            }
                        }
                        result.Add(bypassFile);
                    }

                    return result;
                });

                Files.Clear();
                _allFiles.Clear();
                _allFiles.AddRange(loadedFiles);



                // Cache the fetched data

                _cachedFiles = new List<BypassFile>(_allFiles);

                _lastFetchTime = DateTime.Now;

                LogDebug("✓ GameBypass data cached for future use");



                if (loadingStatusText != null)

                    loadingStatusText.Text = "Preparing display...";



                LogDebug("=== GameBypassView.LoadFilesFromSource COMPLETED ===");

                ApplyFilters();

            }

            catch (Exception ex)

            {

                LogDebug("=== EXCEPTION in LoadFilesFromSource ===");

                LogDebug($"Type: {ex.GetType().Name}");

                LogDebug($"Message: {ex.Message}");



                var loadingStatusText = FindName("LoadingStatusText") as TextBlock;

                if (loadingStatusText != null)

                    loadingStatusText.Text = "Error loading data";



                var debugInfo = FindName("DebugInfo") as TextBlock;

                if (debugInfo != null)

                    debugInfo.Text = $"DEBUG: ERROR - {ex.Message}";

            }

        }



        private void SetupLazyThumbnailLoading()

        {

            try

            {

                if (_thumbnailLoadDebounceTimer == null)

                    InitializeThumbnailLoadDebounceTimer();



                _thumbnailLoadDebounceTimer?.Stop();

                _thumbnailLoadDebounceTimer?.Start();

                LogDebug($"Queued thumbnail loading for visible bypass cards (max {MAX_THUMBNAILS_TO_LOAD})");

            }

            catch (Exception ex)

            {

                LogDebug($"Error setting up thumbnail loading: {ex.Message}");

            }

        }



        private async Task<bool> FetchAndCacheSteamThumbnailWithRetry(BypassFile file, int maxRetries = 2)

        {

            string requestKey = file.AppId?.ToString() ?? file.FileName;

            for (int attempt = 0; attempt <= maxRetries; attempt++)

            {

                try

                {

                    var result = await FetchAndCacheSteamThumbnail(file);

                    if (result) return true;



                    if (attempt < maxRetries)

                    {

                        await Task.Delay((int)Math.Pow(2, attempt) * 500);

                    }

                }

                catch

                {

                    if (attempt == maxRetries) break;

                    await Task.Delay((int)Math.Pow(2, attempt) * 500);

                }

            }



            _thumbnailLoadRequestedKeys.Remove(requestKey);

            return false;

        }



        private async Task<bool> FetchAndCacheSteamThumbnail(BypassFile file)

        {

            try

            {

                if (!file.AppId.HasValue || file.AppId.Value <= 0)

                    return false;



                string cacheFileName = $"{file.AppId}_portrait.jpg";
                string cachedPath = Path.Combine(_thumbnailCacheFolder, cacheFileName);

                // Return cached portrait file immediately if already on disk
                string? existingUri = SharedHttpClient.TryGetCachedPortraitUri(file.AppId.Value, _thumbnailCacheFolder);
                if (!string.IsNullOrEmpty(existingUri))
                {
                    file.ThumbnailPath = existingUri;
                    return true;
                }

                bool success = await SharedHttpClient.RunThrottledThumbnailFetchAsync(cacheFileName, async () =>
                {
                    if (File.Exists(cachedPath))
                    {
                        return true;
                    }

                    string[] imageFormats = new[]
                    {
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{file.AppId}/library_600x900_2x.jpg",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{file.AppId}/library_600x900_2x.jpg",
                        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{file.AppId}/library_600x900.jpg",
                        $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{file.AppId}/library_capsule.jpg"
                    };

                    byte[]? downloadedData = null;

                    foreach (var steamImageUrl in imageFormats)
                    {
                        try
                        {
                            using var request = new HttpRequestMessage(HttpMethod.Get, steamImageUrl);
                            request.Headers.Add("User-Agent", "Mozilla/5.0");
                            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
                            using var response = await _httpClient.SendAsync(request, cts.Token);
                            if (response.IsSuccessStatusCode)
                            {
                                downloadedData = await response.Content.ReadAsByteArrayAsync();
                                if (downloadedData != null && downloadedData.Length > 0)
                                    break;
                            }
                        }
                        catch { }
                    }

                    if (downloadedData == null || downloadedData.Length == 0)
                    {
                        try
                        {
                            string apiUrl = $"https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json={{\"ids\":[{{\"appid\":{file.AppId}}}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}";
                            using var apiCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
                            using var apiResp = await _httpClient.GetAsync(apiUrl, apiCts.Token);
                            if (apiResp.IsSuccessStatusCode)
                            {
                                string json = await apiResp.Content.ReadAsStringAsync(apiCts.Token);
                                using var doc = System.Text.Json.JsonDocument.Parse(json);
                                if (doc.RootElement.TryGetProperty("response", out var respEl) &&
                                    respEl.TryGetProperty("store_items", out var itemsEl) &&
                                    itemsEl.GetArrayLength() > 0 &&
                                    itemsEl[0].TryGetProperty("assets", out var assetsEl))
                                {
                                    string? format = assetsEl.TryGetProperty("asset_url_format", out var fmtEl) ? fmtEl.GetString() : null;
                                    if (!string.IsNullOrWhiteSpace(format))
                                    {
                                        string[] candidateKeys = { "library_capsule_2x", "library_capsule", "hero_capsule_2x", "hero_capsule", "header_2x", "header" };
                                        foreach (var key in candidateKeys)
                                        {
                                            if (assetsEl.TryGetProperty(key, out var valEl))
                                            {
                                                string? assetFile = valEl.GetString();
                                                if (!string.IsNullOrWhiteSpace(assetFile))
                                                {
                                                    string resolvedUrl = "https://shared.fastly.steamstatic.com/store_item_assets/" + format.Replace("${FILENAME}", assetFile);
                                                    using var imgCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                                                    using var imgResp = await _httpClient.GetAsync(resolvedUrl, imgCts.Token);
                                                    if (imgResp.IsSuccessStatusCode)
                                                    {
                                                        downloadedData = await imgResp.Content.ReadAsByteArrayAsync(imgCts.Token);
                                                        if (downloadedData != null && downloadedData.Length > 0)
                                                            break;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    if (downloadedData == null || downloadedData.Length == 0)
                    {
                        try
                        {
                            using var fbCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                            using var fbResp = await _httpClient.GetAsync($"https://cdn.cloudflare.steamstatic.com/steam/apps/{file.AppId}/header.jpg", fbCts.Token);
                            if (fbResp.IsSuccessStatusCode)
                                downloadedData = await fbResp.Content.ReadAsByteArrayAsync(fbCts.Token);
                        }
                        catch { }
                    }


                    if (downloadedData != null && downloadedData.Length > 0)
                    {
                        LogDebug($"✓ Downloaded thumbnail for {file.Name} (AppID: {file.AppId})");
                    }



                    // Save downloaded data to cache

                    if (downloadedData != null && downloadedData.Length > 0)

                    {

                        try

                        {

                            Directory.CreateDirectory(Path.GetDirectoryName(cachedPath)!);

                            await File.WriteAllBytesAsync(cachedPath, downloadedData);

                            return true;

                        }

                        catch

                        {

                            return false;

                        }

                    }



                    // Fallback: Try store page scrape for og:image

                    try

                    {

                        string storeUrl = $"https://store.steampowered.com/app/{file.AppId}";

                        using var resp = await _httpClient.GetAsync(storeUrl);

                        if (resp.IsSuccessStatusCode)

                        {

                            var html = await resp.Content.ReadAsStringAsync();

                            var m = System.Text.RegularExpressions.Regex.Match(html, "<meta[^>]*property=[\"']og:image[\"'][^>]*content=[\"']([^\"']+)[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                            if (!m.Success)

                            {

                                m = System.Text.RegularExpressions.Regex.Match(html, "<meta[^>]*content=[\"']([^\"']+)[\"'][^>]*property=[\"']og:image[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                            }



                            if (m.Success && Uri.IsWellFormedUriString(m.Groups[1].Value, UriKind.Absolute))

                            {

                                var assetUrl = m.Groups[1].Value;

                                using var cts2 = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));

                                using var assetResp = await _httpClient.GetAsync(assetUrl, cts2.Token);

                                if (assetResp.IsSuccessStatusCode)

                                {

                                    var bytes = await assetResp.Content.ReadAsByteArrayAsync();

                                    if (bytes != null && bytes.Length > 0)

                                    {

                                        Directory.CreateDirectory(Path.GetDirectoryName(cachedPath)!);

                                        await File.WriteAllBytesAsync(cachedPath, bytes);

                                        LogDebug($"✓ Downloaded thumbnail from store asset for {file.Name} (AppID: {file.AppId})");

                                        return true;

                                    }

                                }

                            }

                        }

                    }

                    catch (Exception scrapeEx)

                    {

                        LogDebug($"Store asset scrape failed for AppID {file.AppId}: {scrapeEx.Message}");

                    }



                    return false;

                });



                if (success && File.Exists(cachedPath))

                {

                    file.ThumbnailPath = new Uri(cachedPath, UriKind.Absolute).ToString();

                    return true;

                }



                return false;

            }

            catch (Exception ex)

            {

                LogDebug($"Error fetching thumbnail for AppID {file.AppId}: {ex.Message}");

                return false;

            }

        }



        private void LogDebug(string message)

        {

            Logger.Log($"[GameBypassView] {message}");

        }



        private async void Refresh_Click(object sender, RoutedEventArgs e)

        {

            try

            {

                _cachedFiles = null;

                await LoadFilesFromSource(forceRefresh: true);

            }

            catch (Exception ex)

            {

                ShowError($"Refresh failed: {ex.Message}");

            }

        }



        private void BackToDashboard_Click(object sender, RoutedEventArgs e)

        {

            try

            {

                WindowNavigator.NavigateToDashboard();

            }

            catch (Exception ex)

            {

                ShowError($"Navigation failed: {ex.Message}");

            }

        }



        private void CardBorder_Loaded(object sender, RoutedEventArgs e)

        {

            try

            {

                if (sender is Border border && border.DataContext is BypassFile file)

                {

                    var thumbnailImage = border.FindName("ThumbnailImage") as Image;

                    if (thumbnailImage == null)

                    {

                        foreach (var child in GetVisualChildren(border))

                        {

                            if (child is Image img && img.Name == "ThumbnailImage")

                            {

                                thumbnailImage = img;

                                break;

                            }

                        }

                    }



                    if (file != null && thumbnailImage != null)

                    {

                        if (thumbnailImage.Tag is Tuple<BypassFile, PropertyChangedEventHandler> existingBinding)

                        {

                            if (ReferenceEquals(existingBinding.Item1, file))

                            {

                                LoadThumbnailImage(file, thumbnailImage);

                                return;

                            }



                            existingBinding.Item1.PropertyChanged -= existingBinding.Item2;

                        }



                        PropertyChangedEventHandler thumbnailChangedHandler = (s, args) =>

                        {

                            if (args.PropertyName == nameof(BypassFile.ThumbnailPath))

                            {

                                LoadThumbnailImage(file, thumbnailImage);

                            }

                        };



                        file.PropertyChanged += thumbnailChangedHandler;

                        thumbnailImage.Tag = Tuple.Create(file, thumbnailChangedHandler);



                        if (file.AppId.HasValue && file.AppId.Value > 0)
                        {
                            string? cachedPortraitUri = SharedHttpClient.TryGetCachedPortraitUri(file.AppId.Value, _thumbnailCacheFolder);
                            if (!string.IsNullOrEmpty(cachedPortraitUri) &&
                                !string.Equals(file.ThumbnailPath, cachedPortraitUri, StringComparison.OrdinalIgnoreCase))
                            {
                                file.ThumbnailPath = cachedPortraitUri;
                            }
                        }

                        LoadThumbnailImage(file, thumbnailImage);

                        if ((string.IsNullOrEmpty(file.ThumbnailPath) ||
                             !file.ThumbnailPath.EndsWith("_portrait.jpg", StringComparison.OrdinalIgnoreCase)) &&
                            file.AppId.HasValue && file.AppId.Value > 0)

                        {

                            string requestKey = file.AppId?.ToString() ?? file.FileName;

                            if (_thumbnailLoadRequestedKeys.Add(requestKey))

                            {

                                _ = FetchAndCacheSteamThumbnailWithRetry(file);

                            }

                        }

                    }

                }

            }

            catch (Exception ex)

            {

                LogDebug($"CardBorder_Loaded error: {ex.Message}");

            }

        }



        private void CardBorder_Unloaded(object sender, RoutedEventArgs e)

        {

            try

            {

                if (sender is Border border)

                {

                    var thumbnailImage = border.FindName("ThumbnailImage") as Image;

                    if (thumbnailImage?.Tag is Tuple<BypassFile, PropertyChangedEventHandler> binding)

                    {

                        binding.Item1.PropertyChanged -= binding.Item2;

                        thumbnailImage.Tag = null;

                    }

                }

            }

            catch { }

        }



        private void LoadThumbnailImage(BypassFile file, Image thumbnailImage)

        {

            try

            {

                if (thumbnailImage == null || file == null)

                    return;



                if (!thumbnailImage.Dispatcher.CheckAccess())

                {

                    thumbnailImage.Dispatcher.BeginInvoke(new Action(() => LoadThumbnailImage(file, thumbnailImage)));

                    return;

                }



                thumbnailImage.Stretch = Stretch.UniformToFill;

                thumbnailImage.HorizontalAlignment = HorizontalAlignment.Stretch;

                thumbnailImage.VerticalAlignment = VerticalAlignment.Stretch;



                // Clear existing source only when the image is changing to a different path

                if (thumbnailImage.Source is System.Windows.Media.Imaging.BitmapImage existingBitmap &&

                    existingBitmap.UriSource?.OriginalString == file.ThumbnailPath)

                {

                    return;

                }



                thumbnailImage.Source = null;



                string? path = file.ThumbnailPath;
                if (file.AppId.HasValue && file.AppId.Value > 0)
                {
                    string? portraitUri = SharedHttpClient.TryGetCachedPortraitUri(file.AppId.Value, _thumbnailCacheFolder);
                    if (!string.IsNullOrEmpty(portraitUri))
                    {
                        path = portraitUri;
                        file.ThumbnailPath = portraitUri;
                    }
                }

                if (!string.IsNullOrEmpty(path))

                {

                    // PERF-8.8A: Decode BitmapImage on a background thread with Freeze()

                    // to prevent synchronous disk I/O and WIC decoding from stalling the UI Dispatcher.

                    _ = System.Threading.Tasks.Task.Run(() =>

                    {

                        try

                        {

                            var bitmap = new System.Windows.Media.Imaging.BitmapImage();

                            bitmap.BeginInit();

                            bitmap.UriSource = new Uri(path, UriKind.Absolute);

                            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;

                            bitmap.DecodePixelWidth = 280;

                            bitmap.EndInit();

                            bitmap.Freeze();



                            thumbnailImage.Dispatcher.BeginInvoke(new Action(() =>

                            {

                                if (file.ThumbnailPath == path)

                                {

                                    thumbnailImage.Source = bitmap;

                                }

                            }), System.Windows.Threading.DispatcherPriority.Background);

                        }

                        catch (Exception imgEx)

                        {

                            LogDebug($"Failed to decode image for {file.Name}: {imgEx.Message}");

                        }

                    });

                }

            }

            catch (Exception ex)

            {

                LogDebug($"LoadThumbnailImage error: {ex.Message}");

            }

        }



        private void ThumbnailBorder_Loaded(object sender, RoutedEventArgs e)

        {

            if (sender is Border thumbnailBorder && thumbnailBorder.ActualWidth > 0 && thumbnailBorder.ActualHeight > 0)

            {

                ApplyThumbnailClip(thumbnailBorder, thumbnailBorder.ActualWidth, thumbnailBorder.ActualHeight);

            }

        }



        private void ThumbnailBorder_SizeChanged(object sender, SizeChangedEventArgs e)

        {

            if (sender is Border thumbnailBorder && e.NewSize.Width > 0 && e.NewSize.Height > 0)

            {

                ApplyThumbnailClip(thumbnailBorder, e.NewSize.Width, e.NewSize.Height);

            }

        }



        private static void ApplyThumbnailClip(Border border, double width, double height)
        {
            var geom = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, width, height), 10, 10);
            geom.Freeze();
            border.Clip = geom;
        }



        private System.Collections.Generic.IEnumerable<System.Windows.DependencyObject> GetVisualChildren(System.Windows.DependencyObject parent)

        {

            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)

            {

                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);

                yield return child;

                foreach (var grandchild in GetVisualChildren(child))

                {

                    yield return grandchild;

                }

            }

        }



        private void FileCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)

        {

            try

            {

                if (sender is Border border && border.DataContext is BypassFile file)

                {

                    WindowNavigator.NavigateToGameBypassDetail(file);

                }

            }

            catch (Exception ex)

            {

                ShowError($"Error opening file details: {ex.Message}");

                Logger.Log($"[GameBypassView] Card click error: {ex.Message}");

            }

        }



        private void ShowError(string message)

        {

            ModernMessageBox.Show(message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);

        }





        private void NextPage_Click(object sender, RoutedEventArgs e)

        {

            int totalFiles = _lastFilteredFiles?.Count ?? _allFiles.Count;

            int totalPages = Math.Max(1, (int)Math.Ceiling((double)totalFiles / _pageSize));

            if (_currentPage < totalPages - 1)

            {

                _currentPage++;

                DisplayCurrentPage();

                CardsScrollViewer?.ScrollToTop();

            }

        }



        private void PaginationFooter_PageChanged(object? sender, PageChangedEventArgs e)
        {
            if (_currentPage == e.PageIndex)
                return;

            _currentPage = e.PageIndex;
            DisplayCurrentPage();
            CardsScrollViewer?.ScrollToTop();
        }

        private void PreviousPage_Click(object sender, RoutedEventArgs e)

        {

            if (_currentPage > 0)

            {

                _currentPage--;

                DisplayCurrentPage();

                CardsScrollViewer?.ScrollToTop();

            }

        }



        private void DisplayCurrentPage()

        {

            if (_lastFilteredFiles == null || _lastFilteredFiles.Count == 0 && _allFiles.Count > 0)

            {

                _lastFilteredFiles = _allFiles.OrderBy(f => f.Name ?? "").ToList();

            }



            int totalFiles = _lastFilteredFiles?.Count ?? 0;

            int totalPages = Math.Max(1, (int)Math.Ceiling((double)totalFiles / _pageSize));

            _currentPage = Math.Clamp(_currentPage, 0, totalPages - 1);



            var pageItems = (_lastFilteredFiles ?? _allFiles)

                .Skip(_currentPage * _pageSize)

                .Take(_pageSize)

                .ToList();



            Files.Clear();

            foreach (var file in pageItems)

            {

                Files.Add(file);

            }



            PaginationFooter.UpdatePage(_currentPage, totalFiles, _pageSize, "files");



            SetupLazyThumbnailLoading();

            RestoreScrollPosition();

        }



        private void UserControl_SizeChanged(object sender, SizeChangedEventArgs e)

        {

            try

            {

                if (e.WidthChanged)

                {

                    UpdateCardPanelLayout();

                }



                // Cancel previous debounce timer

                if (_sizeChangeDebounceTimer != null)

                {

                    _sizeChangeDebounceTimer.Stop();

                }



                // Debounce timer for smooth resize

                _sizeChangeDebounceTimer = new System.Windows.Threading.DispatcherTimer

                {

                    Interval = TimeSpan.FromMilliseconds(50)

                };



                _sizeChangeDebounceTimer.Tick += (s, args) =>

                {

                    try

                    {

                        _sizeChangeDebounceTimer.Stop();

                        RecalculateLayout();

                    }

                    catch (Exception ex)

                    {

                        LogDebug($"SizeChanged debounce handler error: {ex.Message}");

                    }

                };



                _sizeChangeDebounceTimer.Start();

            }

            catch (Exception ex)

            {

                LogDebug($"SizeChanged handler error: {ex.Message}");

            }

        }



        private void CardsScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)

        {

            try

            {

                if (sender is ScrollViewer scrollViewer)

                {

                    if (e.VerticalChange != 0)

                    {

                        _cachedScrollOffset = scrollViewer.VerticalOffset;

                    }



                    if (e.ViewportWidthChange != 0)

                    {

                        UpdateCardPanelLayout();

                    }

                }

            }

            catch { }

        }



        private void RestoreScrollPosition()

        {

            if (FindName("CardsScrollViewer") is not ScrollViewer viewer)

                return;



            if (_hasRestoredScrollPosition)

                return;



            viewer.Dispatcher.BeginInvoke(new Action(() =>

            {

                try

                {

                    if (viewer == null)

                        return;



                    if (_cachedScrollOffset > 0 && viewer.ScrollableHeight > 0)

                    {

                        double targetOffset = Math.Min(_cachedScrollOffset, viewer.ScrollableHeight);

                        viewer.ScrollToVerticalOffset(targetOffset);

                        _hasRestoredScrollPosition = true;

                    }

                    else if (_cachedScrollOffset > 0)

                    {

                        viewer.LayoutUpdated += CardsScrollViewer_LayoutUpdated;

                    }

                    else

                    {

                        viewer.ScrollToTop();

                        _hasRestoredScrollPosition = true;

                    }

                }

                catch { }

            }), System.Windows.Threading.DispatcherPriority.Loaded);

        }



        private void CardsScrollViewer_LayoutUpdated(object? sender, EventArgs e)

        {

            if (FindName("CardsScrollViewer") is not ScrollViewer viewer || _hasRestoredScrollPosition)

                return;



            if (viewer.ScrollableHeight <= 0)

                return;



            viewer.LayoutUpdated -= CardsScrollViewer_LayoutUpdated;

            double targetOffset = Math.Min(_cachedScrollOffset, viewer.ScrollableHeight);

            viewer.ScrollToVerticalOffset(targetOffset);

            _hasRestoredScrollPosition = true;

        }



        /// <summary>

        /// Public method to force layout recalculation when window state changes (e.g. Maximize/Restore)

        /// </summary>

        public void RecalculateActiveLayout()

        {

            RecalculateLayout();

        }



        /// <summary>

        /// Recalculate layout on size changes without reloading data.

        /// This prevents excessive data refresh during window state transitions.

        /// </summary>

        private void RecalculateLayout()

        {

            try

            {

                UpdateCardPanelLayout();



                if (FindName("CardsScrollViewer") is ScrollViewer viewer && viewer.ScrollableHeight > 0)

                {

                    viewer.UpdateLayout();

                }



                LogDebug("Layout recalculated without data reload");

            }

            catch (Exception ex)

            {

                LogDebug($"RecalculateLayout error: {ex.Message}");

            }

        }



        private void UpdateCardPanelLayout()

        {

            try

            {

                if (CardPanel == null && FileCards != null)

                {

                    CardPanel = FindVisualChild<WrapPanel>(FileCards);

                }



                if (CardsScrollViewer == null || CardPanel == null)

                    return;



                double marginInset = (FileCards?.Margin.Left ?? 0) + (FileCards?.Margin.Right ?? 0);
                double paddingInset = CardsScrollViewer.Padding.Left + CardsScrollViewer.Padding.Right;
                double panelWidth = CardsScrollViewer.ViewportWidth > 0
                    ? CardsScrollViewer.ViewportWidth - marginInset
                    : CardsScrollViewer.ActualWidth - paddingInset - marginInset - 12;
                if (panelWidth <= 0)
                    return;

                const double cardMarginRight = 14;
                const double targetCardWidth = 165;
                const double minSlotWidth = targetCardWidth + cardMarginRight;

                int columns = Math.Max(1, (int)(panelWidth / minSlotWidth));
                double computedWidth = Math.Max(1, Math.Floor((panelWidth - columns) / columns));
                int pageSize = columns * ROWS_PER_PAGE;
                bool pageSizeChanged = pageSize != _pageSize;
                _pageSize = pageSize;

                CardPanel.ItemWidth = computedWidth;

                CardPanel.ItemHeight = 300; // 284 Epic/Stardust portrait card height + 16 bottom margin

                if (pageSizeChanged)
                {
                    int totalFiles = _lastFilteredFiles.Count;
                    int totalPages = Math.Max(1, (int)Math.Ceiling((double)totalFiles / _pageSize));
                    _currentPage = Math.Clamp(_currentPage, 0, totalPages - 1);
                    if (totalFiles > 0)
                        DisplayCurrentPage();
                    else
                        PaginationFooter.UpdatePage(0, 0, _pageSize, "files");
                }

            }

            catch (Exception ex)

            {

                LogDebug($"UpdateCardPanelLayout error: {ex.Message}");

            }

        }



        /// <summary>

        /// Starts continuous loading animation

        /// </summary>

        private void StartContinuousLoadingAnimation()

        {

            try

            {

                var continuousRotate = FindName("ContinuousRotate") as System.Windows.Media.RotateTransform;

                if (continuousRotate != null)

                {

                    var animation = new DoubleAnimation

                    {

                        From = 0,

                        To = 360,

                        Duration = new System.Windows.Duration(System.TimeSpan.FromSeconds(1)),

                        RepeatBehavior = RepeatBehavior.Forever

                    };

                    continuousRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, animation);

                }

            }

            catch (Exception ex)

            {

                LogDebug($"StartContinuousLoadingAnimation error: {ex.Message}");

            }

        }



        /// <summary>

        /// Stops continuous loading animation

        /// </summary>

        private void StopContinuousLoadingAnimation()

        {

            try

            {

                var continuousRotate = FindName("ContinuousRotate") as System.Windows.Media.RotateTransform;

                if (continuousRotate != null)

                {

                    continuousRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);

                }

            }

            catch (Exception ex)

            {

                LogDebug($"StopContinuousLoadingAnimation error: {ex.Message}");

            }

        }



        /// <summary>

        /// Updates loading status text

        /// </summary>

        private void UpdateLoadingStatus(string status)

        {

            try

            {

                var statusText = FindName("LoadingStatusText") as TextBlock;

                if (statusText != null)

                    statusText.Text = status;

            }

            catch (Exception ex)

            {

                LogDebug($"UpdateLoadingStatus error: {ex.Message}");

            }

        }

    }

}

#pragma warning restore CS0103 // The name does not exist

