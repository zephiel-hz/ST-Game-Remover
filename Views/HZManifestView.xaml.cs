#pragma warning disable CS0103 // The name does not exist
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Globalization;
using System.Management;
using SteamPluginManager.Helpers;
using SteamPluginManager.Services.Security;
using SteamPluginManager.UI.Controls;

namespace SteamPluginManager.Views
{
    public class ManifestFile : System.ComponentModel.INotifyPropertyChanged
    {
        public int? Id { get; set; }
        [JsonPropertyName("app_id")]
        public int? AppId { get; set; }
        [JsonPropertyName("file_name")]
        public string FileName { get; set; } = "";
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string FileSize { get; set; } = "";
        public string UpdatedDate { get; set; } = "";
        [JsonPropertyName("url")]
        public string FileUrl { get; set; } = "";
        [JsonPropertyName("storage_type")]
        public string StorageType { get; set; } = "zip";
        [JsonPropertyName("folder_path")]
        public string FolderPath { get; set; } = "";
        public bool IsFolderStorage =>
            StorageType?.Equals("folder", StringComparison.OrdinalIgnoreCase) == true ||
            IsValidFolderPath(FolderPath);

        private static bool IsValidFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            var trimmed = path.Trim();
            if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }

        public string Description { get; set; } = "";
        public string Genre { get; set; } = "";
        public string GenreBadgeDisplay => Genre;
        public string CardSubtitleDisplay => !string.IsNullOrWhiteSpace(Genre)
            ? Genre
            : (AppId.HasValue && AppId.Value > 0 ? $"AppID {AppId.Value}" : "Manifest");
        private int? _downloadCount;
        [JsonPropertyName("download_count")]
        public int? DownloadCount
        {
            get => _downloadCount;
            set
            {
                if (_downloadCount != value)
                {
                    _downloadCount = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadCount)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadCountDisplay)));
                }
            }
        }
        public string DownloadCountDisplay => DownloadCount.HasValue && DownloadCount.Value >= 0 ? $"{DownloadCount.Value}" : "0";

        [JsonPropertyName("minimum_requirements")]
        public string MinimumRequirements { get; set; } = "";
        [JsonPropertyName("recommended_requirements")]
        public string RecommendedRequirements { get; set; } = "";
        [JsonIgnore]
        public bool IsAdult { get; set; } = false;

        [JsonPropertyName("is_version_locked")]
        public bool IsVersionLocked { get; set; } = false;

        [JsonPropertyName("is_adult")]
        public object? IsAdultValue
        {
            set
            {
                if (value is bool boolValue)
                {
                    IsAdult = boolValue;
                    return;
                }

                if (value is string stringValue && bool.TryParse(stringValue, out var parsedStringValue))
                {
                    IsAdult = parsedStringValue;
                    return;
                }

                if (value is JsonElement element)
                {
                    switch (element.ValueKind)
                    {
                        case JsonValueKind.True:
                            IsAdult = true;
                            break;
                        case JsonValueKind.False:
                            IsAdult = false;
                            break;
                        case JsonValueKind.String:
                            if (bool.TryParse(element.GetString(), out var parsedElementValue))
                                IsAdult = parsedElementValue;
                            break;
                        case JsonValueKind.Number:
                            if (element.TryGetInt32(out var intValue))
                                IsAdult = intValue != 0;
                            break;
                    }
                }
            }
        }

        [JsonPropertyName("created_at")]
        public DateTime? CreatedAt { get; set; }

        private string? _thumbnailPath = null;
        [JsonPropertyName("thumbnail_path")]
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

        private bool _isInLibrary = false;
        [JsonIgnore]
        public bool IsInLibrary
        {
            get => _isInLibrary;
            set
            {
                if (_isInLibrary != value)
                {
                    _isInLibrary = value;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsInLibrary)));
                }
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    public class CategoryFilterItem
    {
        public string Category { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public int Count { get; set; }
    }

    public partial class HZManifestView : UserControl
    {
        // Static cache to prevent refetching data when navigating back
        private static List<ManifestFile>? _cachedFiles = null;
        private static int _cachedPage = 0;
        private static double _cachedScrollOffset = 0;
        private static DateTime _lastFetchTime = DateTime.MinValue;
        private static readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(5); // Cache for 5 minutes

        // Property yang di-expose untuk binding - ini yang ItemsControl bind ke
        public ObservableCollection<ManifestFile> Files { get; set; }
        public ObservableCollection<ManifestFile> NewManifestFiles { get; } = new();

        // CollectionViewSource untuk search filtering
        private System.ComponentModel.ICollectionView _filesView;

        private readonly HttpClient _httpClient = new();
        private readonly HashSet<string> _thumbnailLoadRequestedKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _thumbnailLoadFailedKeys = new(StringComparer.OrdinalIgnoreCase);
        private System.Windows.Threading.DispatcherTimer? _thumbnailLoadDebounceTimer;
        private const int MIN_VISIBLE_THUMBNAILS_PER_PASS = 24;

        // Cache folder untuk Steam thumbnails
        private readonly string _thumbnailCacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager", "ThumbnailCache");

        // Pagination fields
        private int _currentPage = 0;
        private int _pageSize = ROWS_PER_PAGE * 3;
        private int _totalFiles = 0;
        private List<ManifestFile> _allFiles = new(); // Store all files from Supabase
        private HashSet<int> _newManifestIds = new();
        private bool _showNewManifestsOnly;
        private System.Windows.Threading.DispatcherTimer? _manifestNotificationTimer;

        // Category filtering
        private static string _currentCategory = "All";
        private static string _currentFilterCategory = "All"; // For dropdown filter
        private static string _currentSortOrder = "NameAsc"; // Default sort
        private static string _currentSearchText = string.Empty;
        private List<string> _availableCategories = new();
        private Dictionary<string, Button> _categoryButtons = new();
        private ObservableCollection<CategoryFilterItem> _categoryFilterItems = new();

        // Auto-refresh timer
        private System.Windows.Threading.DispatcherTimer? _autoRefreshTimer;
        private bool _forceRefreshOnLoad = true; // Default to true for backward compatibility
        private bool _requiresDeviceVerificationOnLoad = false;
        private bool _hasRestoredScrollPosition = false;

        // Concurrency & single-flight refresh guards
        private readonly object _refreshLock = new();
        private Task<bool>? _inFlightLoadTask;
        private bool _inFlightIsForceRefresh;
        private long _inFlightGeneration = 0;
        private long _refreshGeneration = 0;

        // Debounce timer for SizeChanged to prevent multiple rapid refreshes during window state transitions
        private System.Windows.Threading.DispatcherTimer? _sizeChangeDebounceTimer;
        // Debounce timer for search text box to eliminate UI stutter while typing
        private System.Windows.Threading.DispatcherTimer? _searchDebounceTimer;
        private const double MIN_CARD_WIDTH = 230;
        private const int ROWS_PER_PAGE = 10;
        // Runtime reference to the generated WrapPanel from the ItemsControl template
        private WrapPanel? CardPanel;
        // Auto-paging state
        private const double AUTO_PAGING_THRESHOLD = 200; // px from bottom to trigger load

        private static HZManifestView? _activeManifestView;

        public static IReadOnlyList<ManifestFile> GetCachedManifestFiles()
            => (IReadOnlyList<ManifestFile>?)_cachedFiles ?? Array.Empty<ManifestFile>();

        public HZManifestView()
        {
            try
            {
                InitializeComponent(); // Initialize XAML UI
                LogDebug("InitializeComponent succeeded");
            }
            catch (Exception ex)
            {
                LogDebug($"InitializeComponent error: {ex.GetType().Name} - {ex.Message}");
                // Continue anyway - UI might be partially loaded
            }

            // Initialize the collection FIRST
            Files = new ObservableCollection<ManifestFile>();
            LogDebug("Files collection initialized");

            // Set DataContext FIRST before anything else so bindings establish
            DataContext = this;
            LogDebug("DataContext set");

            // Restore the last known page when returning from detail
            _currentPage = Math.Max(0, _cachedPage);

            // Setup ICollectionView untuk search filtering
            _filesView = CollectionViewSource.GetDefaultView(Files);
            _filesView.Filter = FileFilterPredicate;
            LogDebug("ICollectionView setup completed for search filtering");

            // Initialize thumbnail cache folder
            Directory.CreateDirectory(_thumbnailCacheFolder);
            LogDebug($"Thumbnail cache folder initialized: {_thumbnailCacheFolder}");

            // Note: Auto-refresh timer disabled - refresh happens when view is loaded instead
            // SetupAutoRefreshTimer();

            // Check requests timer disabled - webhook cleanup is handled by Discord bot now
            LogDebug("HZManifestView constructor completed");

            _activeManifestView = this;

            Loaded += HZManifestView_Loaded;
            Unloaded += HZManifestView_Unloaded;
            SizeChanged += UserControl_SizeChanged;
            InitializeThumbnailLoadDebounceTimer();

            // Capture generated ItemsPanel (WrapPanel) at runtime
            FileCards.Loaded += (s, e) =>
            {
                try
                {
                    CardPanel = FindVisualChild<WrapPanel>(FileCards);
                    UpdateCardPanelLayout();
                    if (CardsScrollViewer != null)
                    {
                        CardsScrollViewer.ScrollChanged += CardsScrollViewer_ScrollChanged;
                    }
                }
                catch { }
            };

            // 18+ content setting change subscription is managed in Loaded and Unloaded

            LogDebug("HZManifestView constructor completed");
        }

        private void InitializeThumbnailLoadDebounceTimer()
        {
            _thumbnailLoadDebounceTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            _thumbnailLoadDebounceTimer.Tick += ThumbnailLoadDebounceTimer_Tick;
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

        private static bool _forceRefreshOnNextLoad = false;

        public static void InvalidateCache()
        {
            _cachedFiles = null;
            _lastFetchTime = DateTime.MinValue;
            _forceRefreshOnNextLoad = true;
            CacheManager.ClearHzmCache("hzm_manifest_data");
            if (_activeManifestView != null)
            {
                _activeManifestView._forceRefreshOnLoad = true;
            }
        }

        public static async Task RefreshActiveManifestViewAsync(bool forceRefresh = true)
        {
            if (_activeManifestView != null)
            {
                await _activeManifestView.RefreshManifestDataAsync(forceRefresh);
            }
            else
            {
                _cachedFiles = null;
                _lastFetchTime = DateTime.MinValue;
            }
        }

        public async Task RefreshManifestDataAsync(bool forceRefresh = true)
        {
            try
            {
                _forceRefreshOnLoad = false;
                if (forceRefresh)
                {
                    _thumbnailLoadFailedKeys.Clear();
                    _thumbnailLoadRequestedKeys.Clear();
                }
                await LoadFilesFromSupabase(forceRefresh: forceRefresh);
            }
            catch (Exception ex)
            {
                LogDebug($"[HZManifestView] Hot reload failed: {ex.Message}");
            }
        }

        private void Allow18PlusContentPreferences_Changed(object? sender, bool isEnabled)
        {
            try
            {
                LogDebug($"[Allow18PlusContentPreferences_Changed] Setting changed to: {isEnabled}");
                Dispatcher.InvokeAsync(() =>
                {
                    if (!IsLoaded)
                        return;

                    if (!isEnabled && string.Equals(_currentFilterCategory, "Adult", StringComparison.OrdinalIgnoreCase))
                    {
                        _currentCategory = "All";
                        _currentFilterCategory = "All";
                    }

                    SetupCategoryTabs();
                    DisplayCurrentPage();
                    LogDebug("[Allow18PlusContentPreferences_Changed] Display refreshed");
                });
            }
            catch (Exception ex)
            {
                LogDebug($"[Allow18PlusContentPreferences_Changed] Error: {ex.Message}");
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

        private async void HZManifestView_Loaded(object sender, RoutedEventArgs e)
        {
            _activeManifestView = this;
            try
            {
                // Subscribe idempotently to 18+ content setting changes
                Allow18PlusContentPreferences.Allow18PlusContentChanged -= Allow18PlusContentPreferences_Changed;
                Allow18PlusContentPreferences.Allow18PlusContentChanged += Allow18PlusContentPreferences_Changed;

                // Load files from Supabase - capture and consume force refresh exactly once
                bool shouldForceRefresh = _forceRefreshOnLoad || _forceRefreshOnNextLoad;
                _forceRefreshOnLoad = false;
                _forceRefreshOnNextLoad = false;
                bool hasCachedData = !shouldForceRefresh && ((_cachedFiles != null && (DateTime.Now - _lastFetchTime) < _cacheDuration) ||
                                     CacheManager.GetHzmCache("hzm_manifest_data") != null);

                // Match GameBypassView: keep the view interactive and show loading only inside the list area.
                var loadingOverlay = FindName("LoadingOverlay") as Grid;
                if (loadingOverlay != null)
                {
                    StopContinuousLoadingAnimation();
                    loadingOverlay.Visibility = Visibility.Collapsed;
                }
                if (shouldForceRefresh || !hasCachedData)
                    StartInlineListLoading();

                if (_requiresDeviceVerificationOnLoad)
                {
                    LogDebug("[HZManifestView_Loaded] Checking device token verification...");

                    // Check if device token is verified
                    bool isTokenVerified = await CheckDeviceTokenAsync();

                    if (!isTokenVerified)
                    {
                        LogDebug("[HZManifestView_Loaded] Device token not verified, redirecting to VerifyTokenView");
                        WindowNavigator.NextViewAfterVerify = "HZManifest";
                        StopInlineListLoading();
                        WindowNavigator.NavigateToVerifyToken();
                        return; // Don't load manifest, user needs to verify token first
                    }

                    LogDebug("[HZManifestView_Loaded] Device token verified, proceeding with manifest load");
                    _requiresDeviceVerificationOnLoad = false;
                }
                else
                {
                    LogDebug("[HZManifestView_Loaded] Skipping device token verification because HZManifest was not explicitly requested for gated access.");
                }

                var debugInfo = FindName("DebugInfo") as TextBlock;
                if (debugInfo != null)
                    debugInfo.Text = $"DEBUG: Files count before load = {Files.Count}";

                // Register text elements for localization
                RegisterTextElements();
                HideManifestNotificationBanner();

                // Setup search box event handler
                if (FindName("SearchBox") is TextBox searchBox)
                {
                    searchBox.TextChanged -= SearchBox_TextChanged;
                    searchBox.TextChanged += SearchBox_TextChanged;
                    searchBox.KeyDown -= SearchBox_KeyDown;
                    searchBox.KeyDown += SearchBox_KeyDown;
                    searchBox.Foreground = Application.Current.FindResource("ForegroundBrush") as System.Windows.Media.Brush;
                    if (!string.IsNullOrWhiteSpace(_currentSearchText))
                    {
                        searchBox.Text = _currentSearchText;
                    }
                }

                LogDebug($"[HZManifestView_Loaded] Force refresh: {shouldForceRefresh}, Cache status: {_cachedFiles?.Count ?? 0} items, age: {(DateTime.Now - _lastFetchTime).TotalMinutes:F1} min");
                await LoadFilesFromSupabase(forceRefresh: shouldForceRefresh);
                StopInlineListLoading();

                if (!IsLoaded)
                {
                    LogDebug("[HZManifestView_Loaded] View unloaded during load, aborting post-load UI setup");
                    return;
                }

                if (debugInfo != null)
                    debugInfo.Text = $"DEBUG: Files count after load = {Files.Count}";

                LogDebug($"HZManifestView_Loaded completed. Files in collection: {Files.Count}");

                // Hide loading overlay
                if (loadingOverlay != null)
                {
                    StopContinuousLoadingAnimation();
                    loadingOverlay.Visibility = Visibility.Collapsed;
                }

                // If loaded cleanly from cache, silently check for newly added manifests in background
                if (!shouldForceRefresh && _allFiles.Count > 0)
                {
                    _ = CheckForNewManifestsAsync();
                }

                // Start auto-detection for newly added lua/manifest files
                SetupAutoRefreshTimer();
            }
            catch (Exception ex)
            {
                ShowError($"Error loading manifest view: {ex.Message}");
                Logger.Log($"[HZManifestView] Error: {ex.Message}");

                var debugInfo = FindName("DebugInfo") as TextBlock;
                if (debugInfo != null)
                    debugInfo.Text = $"ERROR: {ex.Message}";

                // Hide loading overlay on error
                var loadingOverlay = FindName("LoadingOverlay") as Grid;
                if (loadingOverlay != null)
                {
                    StopContinuousLoadingAnimation();
                    loadingOverlay.Visibility = Visibility.Collapsed;
                }
                StopInlineListLoading();
            }
        }

        private void StartInlineListLoading()
        {
            if (InlineListLoadingPanel == null) return;
            InlineListLoadingPanel.Visibility = Visibility.Visible;
            var spin = new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9))
            {
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
            };
            InlineSpinnerRotate?.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, spin);
        }

        private void StopInlineListLoading()
        {
            InlineSpinnerRotate?.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
            if (InlineListLoadingPanel != null)
                InlineListLoadingPanel.Visibility = Visibility.Collapsed;
        }

        private bool _isCheckingForNewManifests = false;

        private void SetupAutoRefreshTimer()
        {
            try
            {
                StopAutoRefreshTimer();
                _autoRefreshTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(25) // Auto-detect every 25 seconds
                };
                _autoRefreshTimer.Tick += AutoRefreshTimer_Tick;
                _autoRefreshTimer.Start();
                LogDebug("[AUTO-DETECTION] Timer started - will check for new lua/manifest files every 25 seconds");
            }
            catch (Exception ex)
            {
                LogDebug($"[AUTO-DETECTION] Error setting up timer: {ex.Message}");
            }
        }

        private void StopAutoRefreshTimer()
        {
            try
            {
                if (_autoRefreshTimer != null)
                {
                    _autoRefreshTimer.Stop();
                    _autoRefreshTimer.Tick -= AutoRefreshTimer_Tick;
                    _autoRefreshTimer = null;
                    LogDebug("[AUTO-DETECTION] Timer stopped");
                }
            }
            catch (Exception ex)
            {
                LogDebug($"[AUTO-DETECTION] Error stopping timer: {ex.Message}");
            }
        }

        private async void AutoRefreshTimer_Tick(object? sender, EventArgs e)
        {
            lock (_refreshLock)
            {
                if (_isCheckingForNewManifests || (_inFlightLoadTask != null && !_inFlightLoadTask.IsCompleted && _inFlightGeneration == _refreshGeneration))
                    return;
            }

            _isCheckingForNewManifests = true;
            try
            {
                await CheckForNewManifestsAsync();
            }
            catch (Exception ex)
            {
                LogDebug($"[AUTO-DETECTION] Error during auto-detection: {ex.Message}");
            }
            finally
            {
                _isCheckingForNewManifests = false;
            }
        }

        private async Task CheckForNewManifestsAsync()
        {
            try
            {
                List<int> knownIdsSnapshot;
                lock (_refreshLock)
                {
                    if (!IsLoaded || _allFiles.Count == 0 || (_inFlightLoadTask != null && !_inFlightLoadTask.IsCompleted && _inFlightGeneration == _refreshGeneration))
                        return;

                    knownIdsSnapshot = _allFiles
                        .Where(f => f.Id.HasValue)
                        .Select(f => f.Id!.Value)
                        .Distinct()
                        .ToList();
                }

                if (knownIdsSnapshot.Count == 0)
                    return;

                var persistedState = CacheManager.GetLastSeenManifestState();
                var knownIds = new HashSet<int>(knownIdsSnapshot);
                if (persistedState.LastSeenManifestIds?.Count > 0)
                {
                    foreach (int seenId in persistedState.LastSeenManifestIds)
                        knownIds.Add(seenId);
                }

                int maxKnownId = knownIds.Max();

                // Lightweight query: check the top 10 newest entries by id
                string url = $"{SupabaseConfig.SupabaseUrl}/rest/v1/hzmanifest_files?select=id,name,app_id,file_name,created_at&order=id.desc&limit=10";
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("apikey", SupabaseConfig.SupabaseKey);
                request.Headers.Add("Authorization", $"Bearer {SupabaseConfig.SupabaseKey}");
                request.Headers.Add("Prefer", "count=exact");
                request.Headers.Add("Accept", "application/json");

                using var response = await _httpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                    return;

                int remoteCount = -1;
                if (response.Content.Headers.TryGetValues("Content-Range", out var rangeValues)
                    || response.Headers.TryGetValues("Content-Range", out rangeValues))
                {
                    var rangeHeader = rangeValues.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(rangeHeader))
                    {
                        var parts = rangeHeader.Split('/');
                        if (parts.Length == 2 && int.TryParse(parts[1], out int parsedTotal))
                            remoteCount = parsedTotal;
                    }
                }

                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return;

                var newDetectedItems = new List<ManifestFile>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    int? id = el.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out int idVal) ? idVal : null;
                    if (!id.HasValue || id.Value <= maxKnownId || knownIds.Contains(id.Value))
                        continue;

                    string name = el.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? "") : "";
                    int? appId = el.TryGetProperty("app_id", out var aProp) && aProp.TryGetInt32(out int aVal) ? aVal : null;
                    string fileName = el.TryGetProperty("file_name", out var fnProp) ? (fnProp.GetString() ?? "") : "";
                    DateTime? createdAt = el.TryGetProperty("created_at", out var cProp) && cProp.TryGetDateTime(out var dt) ? dt : null;

                    newDetectedItems.Add(new ManifestFile
                    {
                        Id = id,
                        Name = name,
                        AppId = appId,
                        FileName = fileName,
                        CreatedAt = createdAt
                    });
                }

                // Only trigger refresh & notification when genuinely newer IDs (> maxKnownId) exist
                if (newDetectedItems.Count > 0)
                {
                    LogDebug($"[AUTO-DETECTION] {newDetectedItems.Count} new game(s) detected (remote total={remoteCount}, local total={_allFiles.Count}, maxKnownId={maxKnownId})");

                    InvalidateCache();
                    DashboardView.InvalidateCache();
                    _ = DashboardView.RefreshNewestManifestsAsync();
                    // LoadFilesFromSupabase calls NotifyIfNewManifestDataAsync once and displays the banner/modal consistently.
                    await LoadFilesFromSupabase(forceRefresh: true);
                }
            }
            catch (Exception ex)
            {
                LogDebug($"[AUTO-DETECTION] CheckForNewManifestsAsync error: {ex.Message}");
            }
        }

        private void HZManifestView_Unloaded(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(_activeManifestView, this))
                _activeManifestView = null;
            try
            {
                LogDebug("[HZManifestView_Unloaded] View unloaded");

                // Invalidate any in-flight loads so they do not touch UI
                lock (_refreshLock)
                {
                    Interlocked.Increment(ref _refreshGeneration);
                }

                // Clean up auto-detection timer
                StopAutoRefreshTimer();

                // Clean up debounce timer
                if (_sizeChangeDebounceTimer != null)
                {
                    _sizeChangeDebounceTimer.Stop();
                    _sizeChangeDebounceTimer = null;
                }

                _manifestNotificationTimer?.Stop();
                _manifestNotificationTimer = null;

                // Unsubscribe from 18+ content setting changes to prevent memory leak
                Allow18PlusContentPreferences.Allow18PlusContentChanged -= Allow18PlusContentPreferences_Changed;
            }
            catch (Exception ex)
            {
                LogDebug($"[HZManifestView_Unloaded] Error: {ex.Message}");
            }
        }


        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            try
            {
                _showNewManifestsOnly = false;
                string newSearchText = (sender as TextBox)?.Text?.Trim() ?? string.Empty;

                // Ignore if search string hasn't changed
                if (string.Equals(newSearchText, _currentSearchText, StringComparison.OrdinalIgnoreCase))
                    return;

                _currentSearchText = newSearchText;

                // Stop any running timer
                _searchDebounceTimer?.Stop();

                // If search was cleared, update immediately without debounce delay
                if (string.IsNullOrWhiteSpace(_currentSearchText))
                {
                    LogDebug("Search cleared, returning to paginated view");
                    _currentPage = 0;
                    DisplayCurrentPage();
                    return;
                }

                // Debounce search by 200ms to eliminate typing stutter
                if (_searchDebounceTimer == null)
                {
                    _searchDebounceTimer = new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(200)
                    };
                    _searchDebounceTimer.Tick += (s, args) =>
                    {
                        _searchDebounceTimer.Stop();
                        _currentPage = 0;
                        DisplayCurrentPage();
                    };
                }

                _searchDebounceTimer.Start();
            }
            catch (Exception ex)
            {
                LogDebug($"Error in SearchBox_TextChanged: {ex.Message}");
            }
        }

        private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                _searchDebounceTimer?.Stop();
                _currentPage = 0;
                DisplayCurrentPage();
                e.Handled = true;
            }
        }

        private void SetupCategoryTabs()
        {
            try
            {
                if (FindName("CategoryTabs") is not StackPanel categoryTabs)
                    return;

                // Clear existing category buttons (except All)
                categoryTabs.Children.Clear();
                _categoryButtons.Clear();
                _categoryFilterItems.Clear();

                // Predefined categories based on user specification
                var predefinedCategories = new List<string>
                {
                    // Genre Utama (Top-Level Genres)
                    "Action",
                    "Indie",
                    "Adventure",
                    "RPG",
                    "Simulation",
                    "Strategy",
                    "Casual",
                    "Racing",
                    "Sport",
                    // Sub-genre & Tag Populer
                    "Survival Craft",
                    "Roguelike/Roguelite",
                    "Roguelike",
                    "Souls-like",
                    "Horror",
                    "Bullet Heavens",
                    "4X Strategy",
                    "Puzzle & Platformer",
                    "Co-op/Multiplayer",
                    "Co-op",
                    "Local Co-op",
                    // Genre Berdasarkan Model Bisnis
                    "Free to Play (F2P)",
                    "Early Access",
                    "Split Screen"
                };

                bool allow18Plus = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
                if (!allow18Plus && string.Equals(_currentFilterCategory, "Adult", StringComparison.OrdinalIgnoreCase))
                {
                    _currentFilterCategory = "All";
                    _currentCategory = "All";
                }

                if (allow18Plus)
                {
                    predefinedCategories.Add("Adult");
                }

                var visibleFiles = allow18Plus
                    ? _allFiles
                    : _allFiles.Where(f => !Is18PlusContent(f)).ToList();

                // Add "All" to filter dropdown
                _categoryFilterItems.Add(new CategoryFilterItem
                {
                    Category = "All",
                    DisplayName = $"All Categories ({visibleFiles.Count})",
                    Count = visibleFiles.Count
                });

                // Sort categories alphabetically
                var sortedCategories = predefinedCategories.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();

                // Add predefined categories to filter dropdown
                foreach (var category in sortedCategories)
                {
                    bool isAdultCategory = string.Equals(category, "Adult", StringComparison.OrdinalIgnoreCase);
                    var count = visibleFiles.Count(f => MatchesCategory(f, category));

                        if (count > 0 || isAdultCategory) // Only add categories that have files (always show Adult when 18+ mode is on)
                        {
                            _categoryFilterItems.Add(new CategoryFilterItem
                            {
                                Category = category,
                                DisplayName = $"{category} ({count})",
                                Count = count
                            });
                        }
                }

                // Setup dropdown (don't change current selection)
                if (FindName("CategoryFilterComboBox") is ComboBox comboBox)
                {
                    comboBox.ItemsSource = _categoryFilterItems;
                    var selectedItem = _categoryFilterItems.FirstOrDefault(item => item.Category == _currentFilterCategory);
                    if (selectedItem != null)
                    {
                        comboBox.SelectedItem = selectedItem;
                    }
                    else if (comboBox.SelectedIndex < 0)
                    {
                        comboBox.SelectedIndex = 0; // Select "All" by default
                    }
                }

                // Setup sort dropdown
                if (FindName("SortComboBox") is ComboBox sortComboBox)
                {
                    // Set default sort to "Name A-Z"
                    foreach (ComboBoxItem item in sortComboBox.Items)
                    {
                        if (item.Tag as string == _currentSortOrder)
                        {
                            sortComboBox.SelectedItem = item;
                            break;
                        }
                    }
                }

                // Add All button
                var allButton = new Button
                {
                    Content = $"All ({visibleFiles.Count})",
                    MinWidth = 80,
                    Height = 28,
                    Background = Application.Current.TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DarkOrange,
                    Foreground = System.Windows.Media.Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 6, 0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Style = Application.Current.TryFindResource("RoundedButtonStyle") as Style,
                    ToolTip = $"All categories ({visibleFiles.Count} items)"
                };
                allButton.Click += CategoryButton_Click;
                categoryTabs.Children.Add(allButton);
                _categoryButtons["All"] = allButton;

                // Create category buttons reusing computed counts from _categoryFilterItems
                foreach (var filterItem in _categoryFilterItems)
                {
                    if (filterItem.Category == "All")
                        continue;

                    var category = filterItem.Category;
                    var count = filterItem.Count;
                    var displayText = category.Length > 16 ? category.Substring(0, 14) + "..." : category;
                    var buttonText = $"{displayText} ({count})";

                    var categoryButton = new Button
                    {
                        Content = buttonText,
                        MinWidth = 90,
                        Height = 28,
                        Background = Application.Current.TryFindResource("CardBackgroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent,
                        Foreground = Application.Current.TryFindResource("ForegroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White,
                        FontWeight = FontWeights.Normal,
                        FontSize = 10.5,
                        Margin = new Thickness(0, 0, 6, 0),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Style = Application.Current.TryFindResource("RoundedButtonStyle") as Style,
                        ToolTip = $"{category} ({count} items)"
                    }
            ;
                    categoryButton.Click += CategoryButton_Click;
                    categoryTabs.Children.Add(categoryButton);
                    _categoryButtons[category] = categoryButton;
                }

                // Set initial selection based on previous state if available
                var initialSelection = _categoryButtons.ContainsKey(_currentCategory)
                    ? _currentCategory
                    : _currentFilterCategory;

                if (string.IsNullOrWhiteSpace(initialSelection) || !_categoryButtons.ContainsKey(initialSelection))
                    initialSelection = "All";

                UpdateCategorySelection(initialSelection);
            }
            catch (Exception ex)
            {
                LogDebug($"Error setting up category tabs: {ex.Message}");
            }
        }

        private void UpdateCategorySelection(string selectedCategory)
        {
            _showNewManifestsOnly = false;
            _currentCategory = selectedCategory;
            _currentFilterCategory = selectedCategory; // Sync with filter category

            var accentBrush = Application.Current.TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DarkOrange;
            var defaultBg = Application.Current.TryFindResource("CardBackgroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent;
            var defaultFg = Application.Current.TryFindResource("ForegroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;

            foreach (var kvp in _categoryButtons)
            {
                var button = kvp.Value;
                if (kvp.Key == selectedCategory)
                {
                    button.Background = accentBrush;
                    button.Foreground = System.Windows.Media.Brushes.White;
                    button.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    button.Background = defaultBg;
                    button.Foreground = defaultFg;
                    button.FontWeight = FontWeights.Normal;
                }
            }

            // Sync with ComboBox dropdown without triggering recursive events
            if (FindName("CategoryFilterComboBox") is ComboBox comboBox)
            {
                var match = _categoryFilterItems.FirstOrDefault(item => item.Category == selectedCategory);
                if (match != null && !ReferenceEquals(comboBox.SelectedItem, match))
                {
                    comboBox.SelectedItem = match;
                }
            }

            // Refresh display with new category filter
            DisplayCurrentPage();
        }

        private void UpdateFilterCategory(string selectedCategory)
        {
            _currentFilterCategory = selectedCategory;

            // Update dropdown selection without triggering event
            if (FindName("CategoryFilterComboBox") is ComboBox comboBox)
            {
                var selectedItem = _categoryFilterItems.FirstOrDefault(item => item.Category == selectedCategory);
                if (selectedItem != null)
                {
                    comboBox.SelectedItem = selectedItem;
                }
            }

            // Refresh display with new filter
            DisplayCurrentPage();
        }

        private List<ManifestFile> ApplySorting(List<ManifestFile> files)
        {
            return _currentSortOrder switch
            {
                "NameAsc" => files
                    .OrderBy(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(f => f.CreatedAt ?? DateTime.MinValue)
                    .ToList(),
                "NameDesc" => files
                    .OrderByDescending(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(f => f.CreatedAt ?? DateTime.MinValue)
                    .ToList(),
                "DateDesc" => files
                    .OrderByDescending(f => f.CreatedAt ?? DateTime.MinValue)
                    .ThenBy(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                "DateAsc" => files
                    .OrderBy(f => f.CreatedAt ?? DateTime.MinValue)
                    .ThenBy(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                "CategoryAsc" => files
                    .OrderBy(f => f.Genre ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                "CategoryDesc" => files
                    .OrderByDescending(f => f.Genre ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                _ => files.OrderBy(f => f.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToList()
            };
        }

        private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox comboBox && comboBox.SelectedItem is ComboBoxItem selectedItem)
            {
                if (selectedItem.Tag is string sortOrder)
                {
                    _showNewManifestsOnly = false;
                    _currentSortOrder = sortOrder;
                    DisplayCurrentPage();
                }
            }
        }

        public void SetSortOrder(string sortOrder)
        {
            _currentSortOrder = sortOrder;
            _showNewManifestsOnly = false;
            _currentFilterCategory = "All";
            _currentSearchText = "";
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

            UpdateCategorySelection("All");

            if (_allFiles != null && _allFiles.Count > 0)
            {
                DisplayCurrentPage();
            }
        }

        private void CategoryFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox comboBox && comboBox.SelectedItem is CategoryFilterItem selectedItem)
            {
                UpdateCategorySelection(selectedItem.Category);
            }
        }

        private void CategoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Content is string buttonText)
            {
                // Extract category name from button text (remove count)
                var category = buttonText;
                if (category.Contains(" ("))
                {
                    category = category.Substring(0, category.LastIndexOf(" ("));
                }

                // Handle truncated category names
                if (category.EndsWith("..."))
                {
                    var fullCategory = _categoryButtons.FirstOrDefault(kvp =>
                        kvp.Value == button && kvp.Key.Length > 12 && kvp.Key.StartsWith(category.Substring(0, category.Length - 3))).Key;
                    if (!string.IsNullOrEmpty(fullCategory))
                        category = fullCategory;
                }

                UpdateCategorySelection(category);
            }
        }

        private static bool MatchesCategory(ManifestFile file, string category)
        {
            if (string.IsNullOrWhiteSpace(category) || string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(category, "Adult", StringComparison.OrdinalIgnoreCase))
                return file.IsAdult || GenreMatchesCategory(file.Genre, category);

            return GenreMatchesCategory(file.Genre, category);
        }

        private static bool GenreMatchesCategory(string? genre, string category)
        {
            if (string.IsNullOrWhiteSpace(genre) || string.IsNullOrWhiteSpace(category))
                return false;

            var categoryOptions = category.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var genreItems = genre.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return genreItems.Any(genreItem => categoryOptions.Any(categoryOption =>
                string.Equals(genreItem, categoryOption, StringComparison.OrdinalIgnoreCase)));
        }

        private bool FileFilterPredicate(object obj)
        {
            if (obj is not ManifestFile file)
                return false;

                if (_currentFilterCategory != "All" && !MatchesCategory(file, _currentFilterCategory))
                    return false;

            if (FindName("SearchBox") is not TextBox searchBox)
                return true;

            string searchText = searchBox.Text?.ToLower() ?? "";
            if (string.IsNullOrWhiteSpace(searchText))
                return true;

            // Search di Name dan FileName
            return (file.Name?.ToLower().Contains(searchText) ?? false) ||
                   (file.FileName?.ToLower().Contains(searchText) ?? false);
        }

        private void RegisterTextElements()
        {
            try
            {
                if (FindName("ManifestTitle") is TextBlock manifestTitle)
                    manifestTitle.Text = Application.Current.FindResource("Dashboard.HZManifest")?.ToString() ?? "HZ Manifest";
                if (FindName("ManifestSubtitle") is TextBlock manifestSubtitle)
                    manifestSubtitle.Text = "Download lua scripts and manifest files";
                if (FindName("BackButtonText") is TextBlock backButtonText)
                    backButtonText.Text = "Back";
            }
            catch (Exception ex)
            {
                LogDebug($"[HZManifestView] RegisterTextElements error: {ex.Message}");
            }
        }

        private async Task LoadFilesFromSupabase(bool forceRefresh = false)
        {
            Task<bool> taskToAwait;
            lock (_refreshLock)
            {
                if (_inFlightLoadTask != null && !_inFlightLoadTask.IsCompleted && _inFlightGeneration == _refreshGeneration)
                {
                    if (!forceRefresh || _inFlightIsForceRefresh)
                    {
                        LogDebug($"[CONCURRENCY] Joining existing in-flight fetch (gen={_inFlightGeneration}, forceRefresh={_inFlightIsForceRefresh})");
                        taskToAwait = _inFlightLoadTask;
                        goto AwaitSection;
                    }
                }

                long gen = unchecked(++_refreshGeneration);
                _inFlightGeneration = gen;
                _inFlightIsForceRefresh = forceRefresh;
                taskToAwait = StartLoadTask(forceRefresh, gen);
                _inFlightLoadTask = taskToAwait;
            }

        AwaitSection:
            try
            {
                await taskToAwait;
            }
            catch (Exception ex)
            {
                LogDebug($"[CONCURRENCY] LoadFilesFromSupabase error: {ex.Message}");
            }
        }

        private Task<bool> StartLoadTask(bool forceRefresh, long generation)
        {
            var task = ExecuteLoadFilesFromSupabaseAsync(forceRefresh, generation);
            _ = task.ContinueWith(t =>
            {
                lock (_refreshLock)
                {
                    if (ReferenceEquals(_inFlightLoadTask, task))
                    {
                        _inFlightLoadTask = null;
                        _inFlightIsForceRefresh = false;
                        _inFlightGeneration = 0;
                    }
                }
            }, TaskScheduler.Default);
            return task;
        }

        private async Task<bool> ExecuteLoadFilesFromSupabaseAsync(bool forceRefresh, long generation)
        {
            try
            {
                LogDebug($"=== HZManifestView.LoadFilesFromSupabase STARTED (gen {generation}, forceRefresh={forceRefresh}) ===");
                if (forceRefresh)
                    LogDebug("**FORCE REFRESH MODE - Cache will be bypassed**");
                LogDebug($"Files before load: {Files.Count} items");

                var debugInfo = FindName("DebugInfo") as TextBlock;
                var loadingStatusText = FindName("LoadingStatusText") as TextBlock;

                // Lifecycle & generation guard
                if (!IsLoaded || generation != Volatile.Read(ref _refreshGeneration))
                {
                    LogDebug($"[CONCURRENCY] Aborting load: view unloaded or superseded (gen {generation}, current {_refreshGeneration}, IsLoaded={IsLoaded})");
                    return false;
                }

                // Check if we have valid cached data and not forcing refresh
                bool hasValidCache = _cachedFiles != null &&
                                   (DateTime.Now - _lastFetchTime) < _cacheDuration &&
                                   !forceRefresh;

                if (hasValidCache)
                {
                    LogDebug("✓ Using cached HZManifest data to avoid refetching");

                    if (!IsLoaded || generation != Volatile.Read(ref _refreshGeneration))
                        return false;

                        // If this view instance already has the cached list & matching category tabs built, skip redundant rebuilds
                        bool allow18Plus = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
                    bool hasAdultOption = _categoryFilterItems.Any(item => string.Equals(item.Category, "Adult", StringComparison.OrdinalIgnoreCase));
                    if (_allFiles.Count == _cachedFiles!.Count && Files.Count > 0 && _categoryButtons.Count > 0 && hasAdultOption == allow18Plus)
                    {
                        SetupLazyThumbnailLoading();
                        return true;
                    }

                    // Load from cache and reapply current sort/filter before display
                    _allFiles.Clear();
                    _allFiles.AddRange(_cachedFiles!);
                    _currentPage = Math.Max(0, Math.Min(_cachedPage, (int)Math.Ceiling((double)_cachedFiles!.Count / _pageSize) - 1));
                    DisplayCurrentPage();

                    if (debugInfo != null)
                        debugInfo.Text = $"DEBUG: Loaded {Files.Count} files from cache ✓";

                    if (loadingStatusText != null)
                        loadingStatusText.Text = "Loading thumbnails...";

                    SetupLazyThumbnailLoading();
                    SetupCategoryTabs();

                    LogDebug($"Final result: {Files.Count} files loaded from cache");
                    LogDebug("=== HZManifestView.LoadFilesFromSupabase COMPLETED (FROM CACHE) ===");
                    return true;
                }

                if (loadingStatusText != null)
                    loadingStatusText.Text = "Fetching data from database...";
                if (debugInfo != null)
                    debugInfo.Text = "DEBUG: Fetching from Supabase...";

                LogDebug("Attempting to fetch from Supabase...");
                bool success = await FetchStorageFiles(forceRefresh, generation);

                // Lifecycle & generation guard AFTER network fetch
                if (!IsLoaded || generation != Volatile.Read(ref _refreshGeneration))
                {
                    LogDebug($"[CONCURRENCY] Discarding fetch result: view unloaded or superseded (gen {generation}, current {_refreshGeneration}, IsLoaded={IsLoaded})");
                    return false;
                }

                if (success && Files.Count > 0)
                {
                    LogDebug($"✓ Successfully fetched {Files.Count} files from Supabase!");

                    await NotifyIfNewManifestDataAsync(_allFiles.Count);

                    // Cache the fetched data
                    _cachedFiles = new List<ManifestFile>(_allFiles);
                    _cachedPage = _currentPage;
                    _lastFetchTime = DateTime.Now;
                    LogDebug("✓ Data cached for future use");

                    SetupCategoryTabs();

                    if (debugInfo != null)
                        debugInfo.Text = $"DEBUG: Loaded {Files.Count} files from Supabase ✓";

                    if (loadingStatusText != null)
                        loadingStatusText.Text = "Loading thumbnails...";

                    LogDebug("Setting up thumbnail loading for newly loaded files...");
                    SetupLazyThumbnailLoading();

                    LogDebug($"Final result: {Files.Count} files ready to display");
                    LogDebug("=== HZManifestView.LoadFilesFromSupabase COMPLETED ===");
                    return true;
                }
                else
                {
                    LogDebug("⚠️  Supabase fetch failed or returned 0 items");
                    LogDebug($"Files currently in collection: {Files.Count}");

                    if (debugInfo != null)
                        debugInfo.Text = $"DEBUG: No data loaded (waiting for Supabase)";
                    return false;
                }
            }
            catch (Exception ex)
            {
                LogDebug("=== EXCEPTION in LoadFilesFromSupabase ===");
                LogDebug($"Type: {ex.GetType().Name}");
                LogDebug($"Message: {ex.Message}");
                LogDebug($"Stack:\n{ex.StackTrace}");

                var loadingStatusText = FindName("LoadingStatusText") as TextBlock;
                if (loadingStatusText != null)
                    loadingStatusText.Text = "Error loading data";

                var debugInfo = FindName("DebugInfo") as TextBlock;
                if (debugInfo != null)
                    debugInfo.Text = $"DEBUG: ERROR - {ex.Message}";
                return false;
            }
        }

        private Task NotifyIfNewManifestDataAsync(int currentCount)
        {
            try
            {
                var currentIds = _allFiles
                    .Where(file => file.Id.HasValue)
                    .Select(file => file.Id!.Value)
                    .Distinct()
                    .ToHashSet();

                if (currentIds.Count == 0)
                    return Task.CompletedTask;

                var previousState = CacheManager.GetLastSeenManifestState();
                var previousIds = previousState.LastSeenManifestIds?
                    .Distinct()
                    .ToHashSet() ?? new HashSet<int>();

                // Seed baseline silently whenever count or ID history was never initialized (prevents false "all games are new" alerts).
                if (previousState.LastSeenManifestCount < 0 || previousIds.Count == 0)
                {
                    LogDebug($"Initializing last seen game state silently: Count={currentCount}, IDs={currentIds.Count}");
                    previousState.LastSeenManifestCount = currentCount;
                    previousState.LastSeenManifestIds = currentIds.ToList();
                    CacheManager.SetLastSeenManifestState(previousState);
                    Dispatcher.Invoke(HideManifestNotificationBanner);
                    return Task.CompletedTask;
                }

                // Only treat strictly newer DB IDs (> previous max ID) as newly added games.
                int previousMaxId = previousIds.Max();
                var newFiles = _allFiles
                    .Where(file => file.Id.HasValue && file.Id.Value > previousMaxId && !previousIds.Contains(file.Id.Value))
                    .OrderByDescending(file => file.Id!.Value)
                    .ToList();

                previousState.LastSeenManifestCount = currentCount;
                previousState.LastSeenManifestIds = currentIds.Union(previousIds).ToList();
                CacheManager.SetLastSeenManifestState(previousState);

                if (newFiles.Count > 0)
                {
                    LogDebug($"Detected {newFiles.Count} new game(s) added since last visit");
                    Dispatcher.Invoke(() => UpdateManifestNotificationBanner(newFiles));
                }
                else
                {
                    LogDebug("No new games detected");
                    Dispatcher.Invoke(HideManifestNotificationBanner);
                }
            }
            catch (Exception ex)
            {
                LogDebug($"Error checking new game notifications: {ex.Message}");
            }

            return Task.CompletedTask;
        }

        private void UpdateManifestNotificationBanner(IEnumerable<ManifestFile> newManifestFiles)
        {
            try
            {
                var banner = FindName("NotificationBanner") as Border;
                var title = FindName("NotificationBannerTitle") as TextBlock;
                var details = FindName("NotificationBannerDetails") as TextBlock;
                var popupSubtitle = FindName("NewManifestPopupSubtitle") as TextBlock;

                if (banner == null || title == null || details == null)
                    return;

                var files = newManifestFiles.Where(file => file != null).ToList();
                var names = files.Select(file => file.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
                if (!names.Any())
                {
                    banner.Visibility = Visibility.Collapsed;
                    return;
                }

                _newManifestIds = files.Where(file => file.Id.HasValue)
                    .Select(file => file.Id!.Value)
                    .ToHashSet();
                NewManifestFiles.Clear();
                foreach (var file in files)
                    NewManifestFiles.Add(file);
                _showNewManifestsOnly = false;

                title.Text = names.Count == 1
                    ? "New game added"
                    : $"{names.Count} new games added";

                if (FindName("NewManifestPopupTitle") is TextBlock popupTitle)
                    popupTitle.Text = title.Text;

                if (popupSubtitle != null)
                {
                    popupSubtitle.Text = files.Count == 1
                        ? "1 game recently added"
                        : $"{files.Count} games recently added";
                }

                var displayNames = names.Take(5).ToList();
                var detailsText = string.Join(", ", displayNames);
                if (names.Count > displayNames.Count)
                {
                    detailsText += $" and {names.Count - displayNames.Count} other games";
                }

                details.Text = detailsText;
                banner.Visibility = Visibility.Visible;

                _manifestNotificationTimer ??= new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(5)
                };
                _manifestNotificationTimer.Stop();
                _manifestNotificationTimer.Tick -= ManifestNotificationTimer_Tick;
                _manifestNotificationTimer.Tick += ManifestNotificationTimer_Tick;
                _manifestNotificationTimer.Start();
            }
            catch (Exception ex)
            {
                LogDebug($"Error updating notification banner: {ex.Message}");
            }
        }

        private void HideManifestNotificationBanner()
        {
            try
            {
                _manifestNotificationTimer?.Stop();
                var banner = FindName("NotificationBanner") as Border;
                if (banner != null)
                    banner.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                LogDebug($"Error hiding notification banner: {ex.Message}");
            }
        }

        private void ManifestNotificationTimer_Tick(object? sender, EventArgs e)
        {
            HideManifestNotificationBanner();
        }

        public void SetForceRefresh(bool forceRefresh)
        {
            _forceRefreshOnLoad = forceRefresh;
        }

        public void SetRequiresDeviceVerificationOnLoad(bool requiresVerification)
        {
            _requiresDeviceVerificationOnLoad = requiresVerification;
        }

        private async Task FetchAllThumbnails()
        {
            try
            {
                LogDebug("=== STARTING THUMBNAIL FETCH FOR ALL FILES ===");
                int successCount = 0;

                foreach (var file in Files)
                {
                    if (file.AppId.HasValue && file.AppId.Value > 0)
                    {
                        bool success = await FetchAndCacheSteamThumbnail(file);
                        if (success) successCount++;
                    }
                }

                LogDebug($"✓ Completed thumbnail fetch: {successCount}/{Files.Count} successful");
            }
            catch (Exception ex)
            {
                LogDebug($"Error fetching thumbnails: {ex.Message}");
            }
        }

        private void SetupLazyThumbnailLoading()
        {
            try
            {
                if (_thumbnailLoadDebounceTimer == null)
                {
                    InitializeThumbnailLoadDebounceTimer();
                }

                _thumbnailLoadDebounceTimer?.Stop();
                _thumbnailLoadDebounceTimer?.Start();
            }
            catch (Exception ex)
            {
                LogDebug($"Error setting up thumbnail loading: {ex.Message}");
            }
        }

        private async void ThumbnailLoadDebounceTimer_Tick(object? sender, EventArgs e)
        {
            try
            {
                _thumbnailLoadDebounceTimer?.Stop();
                await LoadVisiblePageThumbnailsAsync();
            }
            catch (Exception ex)
            {
                LogDebug($"Error loading visible thumbnails: {ex.Message}");
            }
        }

        private async Task LoadVisiblePageThumbnailsAsync()
        {
            try
            {
                var visibleFiles = new List<ManifestFile>();
                if (_lastFilteredFiles.Count > 0)
                {
                    int startIndex = Math.Max(0, _currentPage * _pageSize);
                    visibleFiles = _lastFilteredFiles.Skip(startIndex).Take(Math.Max(1, _pageSize)).ToList();
                }
                else
                {
                    visibleFiles = Files.ToList();
                }

                int started = 0;
                int thumbnailLimit = Math.Max(MIN_VISIBLE_THUMBNAILS_PER_PASS, _pageSize);
                foreach (var file in visibleFiles)
                {
                    if (started >= thumbnailLimit)
                    {
                        break;
                    }

                    if (!file.AppId.HasValue || file.AppId.Value <= 0)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(file.ThumbnailPath))
                    {
                        continue;
                    }

                    string thumbnailKey = GetThumbnailKey(file);
                    if (string.IsNullOrEmpty(thumbnailKey) ||
                        _thumbnailLoadRequestedKeys.Contains(thumbnailKey) ||
                        _thumbnailLoadFailedKeys.Contains(thumbnailKey))
                    {
                        continue;
                    }

                    _thumbnailLoadRequestedKeys.Add(thumbnailKey);
                    started++;
                    _ = FetchAndCacheSteamThumbnail(file, thumbnailKey);
                }
            }
            catch (Exception ex)
            {
                LogDebug($"Error queueing visible thumbnails: {ex.Message}");
            }
        }

        private static string GetThumbnailKey(ManifestFile file)
        {
            if (file.AppId.HasValue && file.AppId.Value > 0)
            {
                return $"app:{file.AppId.Value}";
            }

            if (file.Id.HasValue && file.Id.Value > 0)
            {
                return $"id:{file.Id.Value}";
            }

            return $"name:{file.FileName}";
        }

        private async Task<bool> FetchAndCacheSteamThumbnail(ManifestFile file, string? thumbnailKey = null)
        {
            bool success = false;
            try
            {
                if (!file.AppId.HasValue || file.AppId.Value <= 0)
                    return false;

                string cacheFileName = $"{file.AppId}_portrait.jpg";
                string cachedPath = Path.Combine(_thumbnailCacheFolder, cacheFileName);

                // Prioritize portrait disk cache first before any network fetch
                string? existingPortraitUri = SharedHttpClient.TryGetCachedPortraitUri(file.AppId.Value, _thumbnailCacheFolder);
                if (!string.IsNullOrEmpty(existingPortraitUri))
                {
                    file.ThumbnailPath = existingPortraitUri;
                    success = true;
                    return true;
                }

                if (!string.IsNullOrEmpty(file.ThumbnailPath) &&
                    file.ThumbnailPath.EndsWith("_portrait.jpg", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // Prefer Steam 600x900 vertical library cover art for portrait cards
                success = await SharedHttpClient.RunThrottledThumbnailFetchAsync(cacheFileName, async () =>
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

                    // Try each portrait format
                    foreach (var steamImageUrl in imageFormats)
                    {
                        try
                        {
                            using var request = new HttpRequestMessage(HttpMethod.Get, steamImageUrl);
                            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                            using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                            using (var response = await _httpClient.SendAsync(request, cts.Token))
                            {
                                if (response.IsSuccessStatusCode)
                                {
                                    downloadedData = await response.Content.ReadAsByteArrayAsync();
                                    if (downloadedData != null && downloadedData.Length > 0)
                                    {
                                        LogDebug($"Downloaded portrait cover for {file.Name} (AppID: {file.AppId}) from {steamImageUrl.Split('/').Last()}");
                                        break;
                                    }
                                }
                            }
                        }
                        catch
                        {
                            continue;
                        }
                    }

                    // Fallback to Steam IStoreBrowseService hashed asset URLs (library_capsule_2x / library_capsule / hero_capsule / header)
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
                                        foreach (var key in new[] { "library_capsule_2x", "library_capsule", "hero_capsule_2x", "hero_capsule", "header_2x", "header" })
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

                    // Fallback to standard header.jpg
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

                    // If we got image data, save and return true
                    if (downloadedData != null && downloadedData.Length > 0)
                    {
                        await File.WriteAllBytesAsync(cachedPath, downloadedData);
                        return true;
                    }

                    LogDebug($"Failed to download thumbnail for AppID {file.AppId}: All formats returned 404. Trying store page scrape...");
                    // Try to scrape the Steam store page for the asset URL (og:image)
                    try
                    {
                        string storeUrl = $"https://store.steampowered.com/app/{file.AppId}";
                        using var resp = await _httpClient.GetAsync(storeUrl);
                        if (resp.IsSuccessStatusCode)
                        {
                            var html = await resp.Content.ReadAsStringAsync();
                            // look for og:image meta
                            var m = System.Text.RegularExpressions.Regex.Match(html, "<meta[^>]*property=[\"']og:image[\"'][^>]*content=[\"']([^\"']+)[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (!m.Success)
                            {
                                // alternate attribute order
                                m = System.Text.RegularExpressions.Regex.Match(html, "<meta[^>]*content=[\"']([^\"']+)[\"'][^>]*property=[\"']og:image[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            }

                            if (m.Success && Uri.IsWellFormedUriString(m.Groups[1].Value, UriKind.Absolute))
                            {
                                var assetUrl = m.Groups[1].Value;
                                LogDebug($"Found store asset URL: {assetUrl}");
                                try
                                {
                                    using var cts2 = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
                                    using var assetResp = await _httpClient.GetAsync(assetUrl, cts2.Token);
                                    if (assetResp.IsSuccessStatusCode)
                                    {
                                        var bytes = await assetResp.Content.ReadAsByteArrayAsync();
                                        if (bytes != null && bytes.Length > 0)
                                        {
                                            await File.WriteAllBytesAsync(cachedPath, bytes);
                                            LogDebug($"Downloaded thumbnail from store asset for {file.Name} (AppID: {file.AppId})");
                                            return true;
                                        }
                                    }
                                    else
                                    {
                                        LogDebug($"Failed to download store asset URL: HTTP {(int)assetResp.StatusCode}");
                                    }
                                }
                                catch (Exception ex)
                                {
                                    LogDebug($"Error downloading store asset URL for AppID {file.AppId}: {ex.Message}");
                                }
                            }
                            else
                            {
                                LogDebug($"No og:image found on store page for AppID {file.AppId}");
                            }
                        }
                        else
                        {
                            LogDebug($"Failed to fetch store page for AppID {file.AppId}: HTTP {(int)resp.StatusCode}");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogDebug($"Error scraping store page for AppID {file.AppId}: {ex.Message}");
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
            finally
            {
                if (!string.IsNullOrEmpty(thumbnailKey))
                {
                    _thumbnailLoadRequestedKeys.Remove(thumbnailKey);
                    if (!success)
                    {
                        _thumbnailLoadFailedKeys.Add(thumbnailKey);
                    }
                }
            }
        }

        private async Task<bool> FetchStorageFiles(bool forceRefresh = false, long? generation = null)
        {
            try
            {
                LogDebug("=== STARTING FETCH FROM SUPABASE TABLE ===");

                string cacheStatus = CacheManager.GetHzmCacheStatus("hzm_manifest_data");
                LogDebug($"Cache Status: {cacheStatus}");

                if (!forceRefresh)
                {
                    var cachedData = CacheManager.GetHzmCache("hzm_manifest_data");
                    if (cachedData != null)
                    {
                        LogDebug("✓ Found HZM data in cache. Parsing cached data...");
                        bool parsed = await ParseSupabaseTableResponseAsync(cachedData, generation);
                        if (parsed)
                        {
                            LogDebug("✓ Successfully parsed cached HZM data.");
                            return true;
                        }
                        LogDebug("⚠️ Cached HZM data parsing failed. Fetching from source...");
                    }
                }
                else
                {
                    LogDebug("[FORCE REFRESH] Bypassing cache, fetching from network...");
                }

                LogDebug($"Endpoint: {SupabaseConfig.SupabaseUrl}/rest/v1/hzmanifest_files");

                List<string> allJsonArrays = new();
                const int limit = 1000;

                async Task<(bool Ok, string Content, int? TotalCount)> FetchBatchAsync(int batchOffset)
                {
                    string url = $"{SupabaseConfig.SupabaseUrl}/rest/v1/hzmanifest_files?select=*&order=id.asc&limit={limit}&offset={batchOffset}";
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Add("apikey", SupabaseConfig.SupabaseKey);
                    request.Headers.Add("Authorization", $"Bearer {SupabaseConfig.SupabaseKey}");
                    request.Headers.Add("Prefer", "count=exact");

                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                    using var response = await _httpClient.SendAsync(request, cts.Token);
                    string content = await response.Content.ReadAsStringAsync();

                    int? totalCount = null;
                    if (response.Content.Headers.TryGetValues("Content-Range", out var rangeValues))
                    {
                        var parts = (rangeValues.FirstOrDefault() ?? string.Empty).Split('/');
                        if (parts.Length == 2 && int.TryParse(parts[1], out int parsedTotal))
                            totalCount = parsedTotal;
                    }

                    return (response.IsSuccessStatusCode, content, totalCount);
                }

                var firstBatch = await FetchBatchAsync(0);
                if (!firstBatch.Ok)
                {
                    LogDebug("Batch 1 failed, attempting cache fallback...");
                    var fallbackCache = CacheManager.GetHzmCache("hzm_manifest_data");
                    if (fallbackCache != null)
                    {
                        LogDebug("✓ Using fallback cache due to API failure");
                        return await ParseSupabaseTableResponseAsync(fallbackCache, generation);
                    }
                    return false;
                }

                if (string.IsNullOrWhiteSpace(firstBatch.Content) || firstBatch.Content == "[]")
                    return false;

                allJsonArrays.Add(firstBatch.Content);
                int firstItemCount;
                using (var firstDoc = JsonDocument.Parse(firstBatch.Content))
                    firstItemCount = firstDoc.RootElement.GetArrayLength();

                if (firstItemCount >= limit)
                {
                    if (firstBatch.TotalCount.HasValue && firstBatch.TotalCount.Value > limit)
                    {
                        var remainingOffsets = new List<int>();
                        for (int off = limit; off < firstBatch.TotalCount.Value; off += limit)
                            remainingOffsets.Add(off);

                        var parallelResults = await Task.WhenAll(remainingOffsets.Select(FetchBatchAsync));
                        foreach (var batch in parallelResults)
                        {
                            if (batch.Ok && !string.IsNullOrWhiteSpace(batch.Content) && batch.Content != "[]")
                                allJsonArrays.Add(batch.Content);
                        }
                    }
                    else
                    {
                        int offset = limit;
                        while (true)
                        {
                            if (generation.HasValue && (!IsLoaded || generation.Value != Volatile.Read(ref _refreshGeneration)))
                                return false;

                            var nextBatch = await FetchBatchAsync(offset);
                            if (!nextBatch.Ok || string.IsNullOrWhiteSpace(nextBatch.Content) || nextBatch.Content == "[]")
                                break;

                            allJsonArrays.Add(nextBatch.Content);
                            int count;
                            using (var nextDoc = JsonDocument.Parse(nextBatch.Content))
                                count = nextDoc.RootElement.GetArrayLength();
                            if (count < limit)
                                break;

                            offset += limit;
                        }
                    }
                }

                LogDebug($"✓ Pagination complete - fetched {allJsonArrays.Count} batches");

                if (allJsonArrays.Count == 0)
                {
                    LogDebug("✗ No data fetched");
                    return false;
                }

                if (generation.HasValue && (!IsLoaded || generation.Value != Volatile.Read(ref _refreshGeneration)))
                {
                    LogDebug($"[CONCURRENCY] Aborting response processing: superseded or view unloaded (gen {generation.Value}, current {_refreshGeneration}, IsLoaded={IsLoaded})");
                    return false;
                }

                string mergedContent = await Task.Run(() => MergeJsonArrays(allJsonArrays));
                LogDebug($"✓ Merged {allJsonArrays.Count} batches into single JSON response");
                LogDebug($"✓ Merged content length: {mergedContent.Length} bytes");

                LogDebug("✓ SUCCESS! Parsing merged response...");
                bool parsedResponse = await ParseSupabaseTableResponseAsync(mergedContent, generation);
                LogDebug($"Parse result: {parsedResponse}, items loaded: {_totalFiles}");

                if (parsedResponse)
                {
                    CacheManager.SaveHzmCache("hzm_manifest_data", mergedContent);
                    LogDebug("✓ Saved merged HZM data to cache.");
                }

                return parsedResponse;
            }
            catch (System.Threading.Tasks.TaskCanceledException ex)
            {
                LogDebug("=== TIMEOUT IN FetchStorageFiles ===");
                LogDebug($"Request timed out after 15 seconds: {ex.Message}");
                LogDebug("Attempting to fall back to cache...");

                var cachedData = CacheManager.GetHzmCache("hzm_manifest_data");
                if (cachedData != null)
                {
                    LogDebug("✓ Using cache due to timeout");
                    return await ParseSupabaseTableResponseAsync(cachedData, generation);
                }

                LogDebug("✗ No cache available to use as fallback");
                return false;
            }
            catch (Exception ex)
            {
                LogDebug("=== EXCEPTION IN FetchStorageFiles ===");
                LogDebug($"Type: {ex.GetType().Name}");
                LogDebug($"Message: {ex.Message}");

                LogDebug("Attempting to use cache as fallback...");
                var fallbackData = CacheManager.GetHzmCache("hzm_manifest_data");
                if (fallbackData != null)
                {
                    LogDebug("✓ Using cache due to exception");
                    return await ParseSupabaseTableResponseAsync(fallbackData, generation);
                }

                return false;
            }
        }

        private async Task<bool> ParseSupabaseTableResponseAsync(string content, long? generation = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(content))
                {
                    LogDebug("✗ Empty response content");
                    return false;
                }

                var sortedFiles = await Task.Run(() =>
                {
                    using var jsonDoc = JsonDocument.Parse(content);
                    var root = jsonDoc.RootElement;
                    if (root.ValueKind != JsonValueKind.Array)
                        return null;

                    var parsed = new List<ManifestFile>(root.GetArrayLength());
                    foreach (var item in root.EnumerateArray())
                    {
                        try
                        {
                            var dbName = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
                            var appId = item.TryGetProperty("app_id", out var appIdElement) && appIdElement.TryGetInt32(out int aid) ? aid : 0;
                            var description = item.TryGetProperty("description", out var descElement) ? descElement.GetString() ?? "" : "";
                            var genre = item.TryGetProperty("genre", out var genreElement) ? genreElement.GetString() ?? "" : "";

                            bool isAdult = false;
                            if (item.TryGetProperty("is_adult", out var isAdultElement))
                            {
                                if (isAdultElement.ValueKind == JsonValueKind.True)
                                    isAdult = true;
                                else if (isAdultElement.ValueKind == JsonValueKind.String)
                                    isAdult = string.Equals(isAdultElement.GetString(), "true", StringComparison.OrdinalIgnoreCase);
                            }

                            string storageType = "zip";
                            if (item.TryGetProperty("storage_type", out var storageTypeElement))
                            {
                                if (storageTypeElement.ValueKind == JsonValueKind.String)
                                    storageType = storageTypeElement.GetString() ?? "zip";
                                else if (storageTypeElement.ValueKind == JsonValueKind.True || storageTypeElement.ValueKind == JsonValueKind.False)
                                    storageType = storageTypeElement.GetBoolean() ? "true" : "false";
                            }

                            string folderPath = item.TryGetProperty("folder_path", out var folderPathElement) && folderPathElement.ValueKind == JsonValueKind.String
                                ? (folderPathElement.GetString() ?? string.Empty)
                                : string.Empty;

                            var file = new ManifestFile
                            {
                                Id = item.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out int id) ? id : null,
                                AppId = appId,
                                FileName = item.TryGetProperty("file_name", out var fnElement) ? fnElement.GetString() ?? "" : "",
                                Name = dbName,
                                Description = description,
                                Genre = genre,
                                MinimumRequirements = item.TryGetProperty("minimum_requirements", out var minReqElement) ? minReqElement.GetString() ?? "" : "",
                                RecommendedRequirements = item.TryGetProperty("recommended_requirements", out var recReqElement) ? recReqElement.GetString() ?? "" : "",
                                IsAdult = isAdult,
                                FileSize = item.TryGetProperty("file_size", out var sizeElement) ? sizeElement.GetString() ?? "Unknown" : "Unknown",
                                FileUrl = item.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "",
                                StorageType = storageType,
                                FolderPath = folderPath,
                                DownloadCount = item.TryGetProperty("download_count", out var downloadCountElement) && downloadCountElement.TryGetInt32(out int downloadCount) ? downloadCount : 0
                            };

                            if (item.TryGetProperty("created_at", out var createdAtElement) &&
                                DateTime.TryParse(createdAtElement.GetString(), out var createdAt))
                            {
                                file.CreatedAt = createdAt;
                                file.UpdatedDate = createdAt.ToString("yyyy-MM-dd");
                            }
                            else if (item.TryGetProperty("updated_at", out var updatedAtElement) &&
                    DateTime.TryParse(updatedAtElement.GetString(), out var updatedAt))
                            {
                                file.CreatedAt = updatedAt;
                                file.UpdatedDate = updatedAt.ToString("yyyy-MM-dd");
                            }

                            parsed.Add(file);
                        }
                        catch { }
                    }

                    return parsed.OrderBy(f => f.Name ?? "").ToList();
                });

                if (sortedFiles == null)
                    return false;

                if (generation.HasValue && (!IsLoaded || generation.Value != Volatile.Read(ref _refreshGeneration)))
                {
                    LogDebug($"[CONCURRENCY] Discarding parsed manifests: superseded or view unloaded (gen {generation.Value}, current {_refreshGeneration}, IsLoaded={IsLoaded})");
                    return false;
                }

                _allFiles = sortedFiles;
                _totalFiles = _allFiles.Count;
                _currentPage = 0;
                LogDebug($"✓ Parsed and sorted {_totalFiles} files off-thread");

                DisplayCurrentPage();

                return _totalFiles > 0;
            }
            catch (Exception ex)
            {
                LogDebug($"✗ Exception parsing JSON: {ex.GetType().Name} - {ex.Message}");
                return false;
            }
        }

        private void LogDebug(string message)
        {
            Logger.Log($"[HZManifestView] {message}");
        }

        private string FormatFileSize(long bytes)
        {
            const long KB = 1024;
            const long MB = KB * 1024;
            const long GB = MB * 1024;

            if (bytes >= GB)
                return Math.Round((double)bytes / GB, 2) + " GB";
            else if (bytes >= MB)
                return Math.Round((double)bytes / MB, 2) + " MB";
            else if (bytes >= KB)
                return Math.Round((double)bytes / KB, 2) + " KB";
            else
                return bytes + " B";
        }



        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            var loadingText = FindName("LoadingText") as TextBlock;
            if (loadingText != null)
                loadingText.Visibility = Visibility.Visible;
            try
            {
                await LoadFilesFromSupabase(forceRefresh: true);
            }
            catch (Exception ex)
            {
                ShowError($"Refresh failed: {ex.Message}");
            }
            finally
            {
                if (loadingText != null)
                    loadingText.Visibility = Visibility.Collapsed;
            }
        }

        private void RequestButton_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.ShowRequestGameModal(
                isGameAvailableInApp: (appId) => _allFiles != null && _allFiles.Any(f => f.AppId == appId),
                onGameAddedOrRequested: async () =>
                {
                    InvalidateCache();
                    DashboardView.InvalidateCache();
                    await RefreshActiveManifestViewAsync(forceRefresh: true);
                    _ = DashboardView.RefreshNewestManifestsAsync();
                });
        }

        private void DownloadFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button button && button.DataContext is ManifestFile file)
                {
                    ModernMessageBox.Show($"Downloading: {file.FileName}", "Download", MessageBoxButton.OK, MessageBoxImage.Information);
                    // TODO: Implement real download functionality
                }
            }
            catch (Exception ex)
            {
                ShowError($"Download failed: {ex.Message}");
            }
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // TODO: Open download folder in file explorer
                ModernMessageBox.Show("Opening download folder...", "Open Folder", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ShowError($"Failed to open folder: {ex.Message}");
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
                if (sender is Border border && border.DataContext is ManifestFile file)
                {
                    // Find ThumbnailImage in this card
                    var thumbnailImage = border.FindName("ThumbnailImage") as Image;
                    if (thumbnailImage == null)
                    {
                        // Try finding it in visual tree instead
                        foreach (var child in GetVisualChildren(border))
                        {
                            if (child is Image img && img.Name == "ThumbnailImage")
                            {
                                thumbnailImage = img;
                                break;
                            }
                        }
                    }

                    // Attach property changed handler untuk mendeteksi perubahan ThumbnailPath
                    if (file != null && thumbnailImage != null)
                    {
                        if (thumbnailImage.Tag is Tuple<ManifestFile, PropertyChangedEventHandler> existingBinding)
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
                            if (args.PropertyName == nameof(ManifestFile.ThumbnailPath))
                            {
                                LoadThumbnailImage(file, thumbnailImage);
                            }
                        };

                        file.PropertyChanged += thumbnailChangedHandler;
                        thumbnailImage.Tag = Tuple.Create(file, thumbnailChangedHandler);

                        // Prioritize local portrait disk cache first (even if stale non-portrait path was set)
                        if (file.AppId.HasValue && file.AppId.Value > 0)
                        {
                            string? cachedPortraitUri = SharedHttpClient.TryGetCachedPortraitUri(file.AppId.Value, _thumbnailCacheFolder);
                            if (!string.IsNullOrEmpty(cachedPortraitUri) &&
                                !string.Equals(file.ThumbnailPath, cachedPortraitUri, StringComparison.OrdinalIgnoreCase))
                            {
                                file.ThumbnailPath = cachedPortraitUri;
                            }
                        }

                        // Load image jika sudah ada path
                        LoadThumbnailImage(file, thumbnailImage);

                        // If portrait thumbnail path is still not populated, fetch and cache it
                        if ((string.IsNullOrEmpty(file.ThumbnailPath) ||
                             !file.ThumbnailPath.EndsWith("_portrait.jpg", StringComparison.OrdinalIgnoreCase)) &&
                            file.AppId.HasValue && file.AppId.Value > 0)
                        {
                            string thumbnailKey = GetThumbnailKey(file);
                            if (!string.IsNullOrEmpty(thumbnailKey) &&
                                !_thumbnailLoadRequestedKeys.Contains(thumbnailKey) &&
                                !_thumbnailLoadFailedKeys.Contains(thumbnailKey))
                            {
                                _thumbnailLoadRequestedKeys.Add(thumbnailKey);
                                _ = FetchAndCacheSteamThumbnail(file, thumbnailKey);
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

                    if (thumbnailImage?.Tag is Tuple<ManifestFile, PropertyChangedEventHandler> binding)
                    {
                        binding.Item1.PropertyChanged -= binding.Item2;
                        thumbnailImage.Tag = null;
                    }
                }
            }
            catch { }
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
            border.Clip = new System.Windows.Media.RectangleGeometry(new System.Windows.Rect(0, 0, width, height), 10, 10);
        }

        private void LoadThumbnailImage(ManifestFile file, Image thumbnailImage)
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

                // Ensure thumbnail image always fills the rounded border container
                thumbnailImage.Stretch = System.Windows.Media.Stretch.UniformToFill;
                thumbnailImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                thumbnailImage.VerticalAlignment = VerticalAlignment.Stretch;

                string? path = file.ThumbnailPath;
                if (file.AppId.HasValue && file.AppId.Value > 0)
                {
                    string? cachedPortraitUri = SharedHttpClient.TryGetCachedPortraitUri(file.AppId.Value, _thumbnailCacheFolder);
                    if (!string.IsNullOrEmpty(cachedPortraitUri))
                    {
                        path = cachedPortraitUri;
                        file.ThumbnailPath = cachedPortraitUri;
                    }
                }

                // If already showing the requested source bitmap, leave it intact
                if (thumbnailImage.Source is System.Windows.Media.Imaging.BitmapImage existingBitmap &&
                    !string.IsNullOrEmpty(path) &&
                    existingBitmap.UriSource?.OriginalString == path)
                {
                    return;
                }

                thumbnailImage.Source = null;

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
                            bitmap.DecodePixelWidth = 300;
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
                if (sender is Border border && border.DataContext is ManifestFile file)
                {
                    WindowNavigator.NavigateToHZManifestDetail(file, source: "HZManifest");
                }
            }
            catch (Exception ex)
            {
                ShowError($"Error opening file details: {ex.Message}");
                Logger.Log($"[HZManifestView] Card click error: {ex.Message}");
            }
        }

        private void ShowError(string message)
        {
            ModernMessageBox.Show(message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void PaginationFooter_PageChanged(object? sender, PageChangedEventArgs e)
        {
            if (_currentPage == e.PageIndex)
                return;

            _currentPage = e.PageIndex;
            DisplayCurrentPage();
            ResetCardsScrollToTop();
        }

        private void NextPage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Move to next page if possible
                int totalPages = Math.Max(1, (int)Math.Ceiling((double)(_lastFilteredFiles?.Count ?? _allFiles.Count) / _pageSize));
                if (_currentPage < totalPages - 1)
                {
                    _currentPage++;
                    DisplayCurrentPage();
                    ResetCardsScrollToTop();
                }
            }
            catch (Exception ex)
            {
                LogDebug($"NextPage_Click error: {ex.Message}");
            }
        }

        private void PreviousPage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_currentPage > 0)
                {
                    _currentPage--;
                    DisplayCurrentPage();
                    ResetCardsScrollToTop();
                }
            }
            catch (Exception ex)
            {
                LogDebug($"PreviousPage_Click error: {ex.Message}");
            }
        }

        private void JumpToPage_Click(object sender, RoutedEventArgs e)
        {
            TryJumpToPage();
        }

        private void JumpToPageTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
                TryJumpToPage();
        }

        private void TryJumpToPage()
        {
            try
            {
                if (FindName("JumpToPageTextBox") is not TextBox pageTextBox)
                    return;

                var text = pageTextBox.Text?.Trim();
                if (!int.TryParse(text, out int pageNumber))
                    return;

                int totalPages = Math.Max(1, (int)Math.Ceiling((double)(_lastFilteredFiles?.Count ?? _allFiles.Count) / _pageSize));
                pageNumber = Math.Clamp(pageNumber, 1, totalPages);

                if (_currentPage != pageNumber - 1)
                {
                    _currentPage = pageNumber - 1;
                    DisplayCurrentPage();
                    ResetCardsScrollToTop();
                }
            }
            catch (Exception ex)
            {
                LogDebug($"JumpToPage error: {ex.Message}");
            }
        }

        private string MergeJsonArrays(List<string> jsonArrays)
        {
            if (jsonArrays.Count == 0)
                return "[]";

            if (jsonArrays.Count == 1)
                return jsonArrays[0];

            try
            {
                var mergedArray = new System.Collections.Generic.List<System.Text.Json.JsonElement>();

                foreach (var jsonArray in jsonArrays)
                {
                    var doc = JsonDocument.Parse(jsonArray);
                    foreach (var element in doc.RootElement.EnumerateArray())
                    {
                        mergedArray.Add(element.Clone());
                    }
                }

                // Convert list back to JSON array string
                using (var stream = new System.IO.MemoryStream())
                {
                    using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
                    {
                        writer.WriteStartArray();
                        foreach (var element in mergedArray)
                        {
                            element.WriteTo(writer);
                        }
                        writer.WriteEndArray();
                    }

                    return System.Text.Encoding.UTF8.GetString(stream.ToArray());
                }
            }
            catch (Exception ex)
            {
                LogDebug($"Error merging JSON arrays: {ex.Message}");
                return jsonArrays[0]; // Return first array as fallback
            }
        }

        private static HashSet<int> GetInstalledLibraryAppIds()
        {
            var result = new HashSet<int>();
            try
            {
                foreach (var dir in new[] { SteamHelper.GetPluginFolder(), SteamHelper.GetLuaFolder() })
                {
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                    foreach (var file in Directory.EnumerateFiles(dir, "*.lua", SearchOption.TopDirectoryOnly))
                    {
                        if (int.TryParse(Path.GetFileNameWithoutExtension(file), out int appId) && appId > 0)
                            result.Add(appId);
                    }
                }
            }
            catch { }
            return result;
        }

        private void DisplayCurrentPage()
        {
            try
            {
                // Determine search and filter states
                bool allow18Plus = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
                if (!allow18Plus && string.Equals(_currentFilterCategory, "Adult", StringComparison.OrdinalIgnoreCase))
                {
                    _currentFilterCategory = "All";
                    _currentCategory = "All";
                }
                var searchText = _currentSearchText;
                LogDebug($"[DisplayCurrentPage] FILTER STATUS: Allow18Plus = {allow18Plus}");
                LogDebug($"[DisplayCurrentPage] Total files in _allFiles: {_allFiles.Count}");
                LogDebug($"[DisplayCurrentPage] Current filter category: {_currentFilterCategory}");
                LogDebug($"[DisplayCurrentPage] Current sort order: {_currentSortOrder}");
                bool hasSearch = !string.IsNullOrWhiteSpace(searchText);
                if (hasSearch)
                {
                    LogDebug($"[DisplayCurrentPage] Search text active: {searchText}");
                }

                // Filter files based on search, category, and 18+ content settings
                List<ManifestFile> filesToDisplay = new();
                foreach (var file in _allFiles)
                {
                    if (!allow18Plus && Is18PlusContent(file))
                        continue;

                    if (_showNewManifestsOnly && (!file.Id.HasValue || !_newManifestIds.Contains(file.Id.Value)))
                        continue;

                        if (_currentFilterCategory != "All" && !MatchesCategory(file, _currentFilterCategory))
                            continue;

                    if (hasSearch)
                    {
                        bool matchName = file.Name != null && file.Name.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0;
                        bool matchFile = file.FileName != null && file.FileName.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0;
                        bool matchAppId = file.AppId.HasValue && file.AppId.Value.ToString().IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0;

                        if (!matchName && !matchFile && !matchAppId)
                            continue;
                    }

                    filesToDisplay.Add(file);
                }

                // Apply sorting
                filesToDisplay = ApplySorting(filesToDisplay);

                LogDebug($"[DisplayCurrentPage] Files to display after filter+sort: {filesToDisplay.Count} (filtered from {_allFiles.Count})");

                // Store last filtered list for paging
                _lastFilteredFiles = filesToDisplay;

                // CRITICAL PERFORMANCE FIX: Always paginate when count > _pageSize, including during search!
                // Rendering hundreds of cards at once into a non-virtualized WrapPanel causes severe UI freezing.
                bool isPagedMode = filesToDisplay.Count > _pageSize;

                // Compute total pages and clamp current page
                int totalPagesCount = Math.Max(1, (int)Math.Ceiling((double)filesToDisplay.Count / _pageSize));
                if (_currentPage < 0) _currentPage = 0;
                if (_currentPage > totalPagesCount - 1) _currentPage = totalPagesCount - 1;

                int startIndex = isPagedMode ? _currentPage * _pageSize : 0;
                int endIndex = isPagedMode ? Math.Min(startIndex + _pageSize, filesToDisplay.Count) : filesToDisplay.Count;

                var installedAppIds = GetInstalledLibraryAppIds();
                var pageItems = new List<ManifestFile>(endIndex - startIndex);
                for (int i = startIndex; i < endIndex; i++)
                {
                    var item = filesToDisplay[i];
                    if (string.IsNullOrEmpty(item.ThumbnailPath) && item.AppId is int aid && aid > 0)
                    {
                        item.ThumbnailPath = SharedHttpClient.TryGetCachedPortraitUri(aid, _thumbnailCacheFolder);
                    }
                    item.IsInLibrary = item.AppId.HasValue && installedAppIds.Contains(item.AppId.Value);
                    pageItems.Add(item);
                }

                // Fast update: only modify Files collection if items changed to avoid redundant layout passes
                if (!Files.SequenceEqual(pageItems))
                {
                    Files.Clear();
                    foreach (var file in pageItems)
                    {
                        Files.Add(file);
                    }
                }

                PaginationFooter.UpdatePage(_currentPage, filesToDisplay.Count, _pageSize, "games");

                // Persist the current page so returning from detail restores it
                _cachedPage = _currentPage;

                LogDebug($"[DisplayCurrentPage] Displayed {filesToDisplay.Count} of {_totalFiles} files (18+ content: {(allow18Plus ? "ALLOWED" : "FILTERED")})");

                // Setup thumbnail loading untuk semua items
                SetupLazyThumbnailLoading();

                // Restore saved scroll position when returning to this view, otherwise scroll to top on first load
                if (CardsScrollViewer != null)
                {
                    if (_cachedScrollOffset > 0 && !_hasRestoredScrollPosition)
                    {
                        CardsScrollViewer.ScrollToVerticalOffset(_cachedScrollOffset);
                        _hasRestoredScrollPosition = true;
                    }
                    else if (!_hasRestoredScrollPosition)
                    {
                        CardsScrollViewer.ScrollToTop();
                    }
                }
            }
            catch (Exception ex)
            {
                LogDebug($"Error displaying files: {ex.Message}");
            }
        }

        /// <summary>
        /// Checks if a manifest file contains 18+ content based on the is_adult flag from database
        /// </summary>
        private bool Is18PlusContent(ManifestFile file)
        {
            try
            {
                if (file == null)
                    return false;

                // Use the is_adult flag from database (fetched from Steam API content descriptors)
                if (file.IsAdult)
                {
                    LogDebug($"[Is18PlusContent] File '{file.Name}' marked as 18+ (is_adult=true in database)");
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                LogDebug($"[Is18PlusContent] Error checking file: {ex.Message}");
                return false;
            }
        }

        // Ensure pagination recalculates when layout changes
        // Debounced to prevent multiple rapid updates during window state transitions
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

        // Stores the most recent filtered+sorted list so paging can append additional items
        private List<ManifestFile> _lastFilteredFiles = new();

        private void CardsScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            try
            {
                if (sender is ScrollViewer scrollViewer)
                {
                    _cachedScrollOffset = scrollViewer.VerticalOffset;
                    if (e.ViewportWidthChange != 0)
                    {
                        UpdateCardPanelLayout();
                    }
                }
            }
            catch { }

            // Auto paging on scroll disabled per user request.
        }

        private void ResetCardsScrollToTop()
        {
            if (CardsScrollViewer == null)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                CardsScrollViewer.UpdateLayout();
                CardsScrollViewer.ScrollToTop();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void LoadNextPage()
        {
            // No-op: manual paging is used instead of incremental loading.
            return;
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

                CardPanel.ItemWidth = computedWidth;
                CardPanel.ItemHeight = 300; // 284 Epic/Stardust portrait card height + 16 bottom margin

                int previousPageSize = _pageSize;

                try
                {
                    // Fix rows per page to ROWS_PER_PAGE; page size depends on the number of visible columns
                    _pageSize = columns * ROWS_PER_PAGE;

                    // Ensure current page is within range after pageSize change
                    if (_lastFilteredFiles != null)
                    {
                        int totalPages = Math.Max(1, (int)Math.Ceiling((double)_lastFilteredFiles.Count / _pageSize));
                        if (_currentPage > totalPages - 1) _currentPage = totalPages - 1;
                    }

                    if (_lastFilteredFiles != null && _lastFilteredFiles.Count > 0 && _pageSize != previousPageSize)
                    {
                        DisplayCurrentPage();
                    }
                }
                catch (Exception ex)
                {
                    LogDebug($"[UpdateCardPanelLayout] pageSize adjustment error: {ex.Message}");
                }
            }
            catch (Exception ex)
            {
                LogDebug($"UpdateCardPanelLayout error: {ex.Message}");
            }
        }

        private async Task<bool> CheckDeviceTokenAsync()
        {
            return await DashboardView.CheckDeviceTokenAsync();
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

        private void NotificationBannerClose_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            HideManifestNotificationBanner();
        }

        private void NotificationBanner_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (NewManifestFiles.Count == 0)
                return;

            if (FindName("NewManifestPopupOverlay") is Grid popup)
                popup.Visibility = Visibility.Visible;

            e.Handled = true;
        }

        private void NewManifestPopupClose_Click(object sender, RoutedEventArgs e)
        {
            if (FindName("NewManifestPopupOverlay") is Grid popup)
                popup.Visibility = Visibility.Collapsed;

            e.Handled = true;
        }

        private void NewManifestPopupOverlay_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (FindName("NewManifestPopupOverlay") is Grid popup)
                popup.Visibility = Visibility.Collapsed;
        }

        private void NewManifestPopupCard_SwallowClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void NewManifestRow_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ManifestFile file })
            {
                if (FindName("NewManifestPopupOverlay") is Grid popup)
                    popup.Visibility = Visibility.Collapsed;
                WindowNavigator.NavigateToHZManifestDetail(file, source: "HZManifest");
                e.Handled = true;
            }
        }

        private async void NewManifestThumb_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Image img || img.DataContext is not ManifestFile file || !file.AppId.HasValue || file.AppId.Value <= 0)
                return;

            try
            {
                int appId = file.AppId.Value;
                var (cachedHero, _) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(appId, _thumbnailCacheFolder);
                if (!string.IsNullOrWhiteSpace(cachedHero))
                {
                    var bmp = SharedHttpClient.LoadFrozenBitmap(cachedHero, decodePixelWidth: 200);
                    if (bmp != null)
                        img.Source = bmp;
                }

                if (!SharedHttpClient.IsHighResHeroCachePath(cachedHero))
                {
                    string? heroPath = await SharedHttpClient.EnsureHeroCachedAsync(appId, _thumbnailCacheFolder);
                    if (!string.IsNullOrWhiteSpace(heroPath) && !string.Equals(heroPath, cachedHero, StringComparison.OrdinalIgnoreCase))
                    {
                        var bmp = SharedHttpClient.LoadFrozenBitmap(heroPath, decodePixelWidth: 200);
                        if (bmp != null && img.DataContext == file)
                            img.Source = bmp;
                    }
                }
            }
            catch { }
        }
    }
}
#pragma warning restore CS0103 // The name does not exist
