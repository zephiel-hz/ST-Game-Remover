using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SteamPluginManager.Helpers;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Input;
using SteamPluginManager.Services.Steam;
using SteamPluginManager.Services.SystemCheck;
using SteamPluginManager.Views.BigPicture;
using SteamPluginManager.Views.Recomp;

namespace SteamPluginManager.Views
{
    public sealed class BigPictureGameItem : INotifyPropertyChanged
    {
        private bool _isFocused;
        private bool _isSelected;
        private bool _isInstalled;
        private bool _isRunning;
        private SteamAppState _steamInstallState = SteamAppState.NotInstalled;
        private ImageSource? _coverSource;

        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public bool IsRecomp { get; init; }
        public int? SteamAppId { get; init; }
        public string SourceLabel { get; init; } = "STEAM";
        public string Genre { get; init; } = string.Empty;
        public string MetaBadge { get; init; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? InstallPath { get; set; }
        public string? HeroUrl { get; set; }
        public string? LogoUrl { get; set; }
        public string? CoverUrl { get; set; }
        public string PrimaryActionKind { get; set; } = "Play"; // Play, Stop, Install, ApplyManifest, RemoveManifest, ApplyBypass, ApplyOnlineFix, RestoreOnlineFix, OpenDetail, ComingSoon
        public string StatusBadgeLabel { get; init; } = string.Empty;
        public string InstalledBadgeLabel { get; init; } = string.Empty;

        public GameEntry? SteamEntry { get; init; }
        public ManifestFile? ManifestEntry { get; init; }
        public BypassFile? BypassEntry { get; init; }
        public OnlineFixFile? OnlineFixEntry { get; init; }
        public InstalledRecompEntry? RecompInstalledEntry { get; set; }
        public RecompApp? RecompAppEntry { get; init; }

        public DateTime CreatedDate => ManifestEntry?.CreatedAt
            ?? BypassEntry?.CreatedAt
            ?? OnlineFixEntry?.CreatedAt
            ?? DateTime.MinValue;

        public long DownloadsCount => ManifestEntry?.DownloadCount
            ?? RecompAppEntry?.Downloads
            ?? 0;

        public bool IsInstalled
        {
            get => _isInstalled;
            set
            {
                if (_isInstalled == value) return;
                _isInstalled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
            }
        }

        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                if (_isRunning == value) return;
                _isRunning = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
            }
        }

        public SteamAppState SteamInstallState
        {
            get => _steamInstallState;
            set
            {
                if (_steamInstallState == value) return;
                _steamInstallState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsInstallingOrUpdating));
                OnPropertyChanged(nameof(StatusText));
            }
        }

        public bool IsInstallingOrUpdating =>
            _steamInstallState is SteamAppState.Downloading or SteamAppState.Paused or SteamAppState.Validating;

        public string StatusText
        {
            get
            {
                if (IsRunning) return "Running";
                if (_steamInstallState == SteamAppState.Downloading) return "Installing";
                if (_steamInstallState == SteamAppState.Paused) return "Paused";
                if (_steamInstallState == SteamAppState.Validating) return "Validating";
                if (IsInstalled) return !string.IsNullOrWhiteSpace(InstalledBadgeLabel) ? InstalledBadgeLabel : "Installed";
                return !string.IsNullOrWhiteSpace(StatusBadgeLabel) ? StatusBadgeLabel : "Not Installed";
            }
        }

        public ImageSource? CoverSource
        {
            get => _coverSource;
            set { _coverSource = value; OnPropertyChanged(); }
        }

        public bool IsFocused
        {
            get => _isFocused;
            set { _isFocused = value; OnPropertyChanged(); }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class BigPictureGridRow
    {
        public IReadOnlyList<BigPictureGameItem> Items { get; init; } = Array.Empty<BigPictureGameItem>();
    }

    public partial class BigPictureWindow : Window
    {
        private const int ManifestGridColumns = 7;
        private const int ManifestGridPageJump = 21;

        public static readonly DependencyProperty ManifestCardHeightProperty =
            DependencyProperty.Register(
                nameof(ManifestCardHeight),
                typeof(double),
                typeof(BigPictureWindow),
                new PropertyMetadata(280.0));

        public double ManifestCardHeight
        {
            get => (double)GetValue(ManifestCardHeightProperty);
            set => SetValue(ManifestCardHeightProperty, value);
        }

        public static readonly DependencyProperty HomeStageViewportHeightProperty =
            DependencyProperty.Register(
                nameof(HomeStageViewportHeight),
                typeof(double),
                typeof(BigPictureWindow),
                new PropertyMetadata(360.0));

        public double HomeStageViewportHeight
        {
            get => (double)GetValue(HomeStageViewportHeightProperty);
            set => SetValue(HomeStageViewportHeightProperty, value);
        }

        private readonly MainShell? _ownerShell;
        private readonly MainWindow? _mainWindow;
        private bool _isRecompWorkspace;

        private readonly ObservableCollection<BigPictureGameItem> _visibleGames = new();
        private readonly ObservableCollection<BigPictureGridRow> _manifestGridRows = new();
        private readonly List<BigPictureGameItem> _activeTabSourceGames = new();
        private readonly Dictionary<int, List<BigPictureGameItem>> _tabItemsCache = new();
        private readonly ConcurrentDictionary<string, byte> _portraitLoadedIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte> _inFlightCoverIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _coverFetchGate = new(6, 6);
        private bool _carouselScrollHooked;
        private bool _manifestGridScrollHooked;
        private int _lastScrollPreloadIndex = -1;
        private List<TrainerSourceMatch> _activeManifestTrainers = new();
        private IReadOnlyList<ManifestFile>? _similarGamesCatalog;

        private SdlGamepadService? _gamepadService;
        private DispatcherTimer? _clockTimer;
        private DispatcherTimer? _processPollTimer;
        private DispatcherTimer? _toastHideTimer;
        private DispatcherTimer? _inlineProgressClearTimer;
        private DispatcherTimer? _cursorHideTimer;
        private DispatcherTimer? _fastJumpHudTimer;
        private readonly OperationProgressModalView _inlineProgressAdapter = new()
        {
            IsStandaloneHost = true,
            SuppressPopupPresentation = true
        };
        private Action? _inlinePauseAction;
        private Action? _inlineCancelAction;
        private CancellationTokenSource? _heroCts;
        private CancellationTokenSource? _coverBatchCts;
        private CancellationTokenSource? _tabLoadCts;
        private CancellationTokenSource? _recompInstallCts;
        private CancellationTokenSource? _manifestDetailCts;
        private ScrollViewer? _carouselScrollViewer;
        private ScrollViewer? _manifestGridScrollViewer;

        private FrameworkElement? _focusedElement;
        private FrameworkElement? _preOverlayFocusElement;
        private FrameworkElement? _preMediaFocusElement;
        private FrameworkElement? _prePickerFocusElement;
        private FrameworkElement? _preKeyboardFocusElement;
        private List<BigPictureMediaItem> _activeMediaItems = new();
        private int _activeMediaIndex = -1;
        private Point _lastMousePos;
        private bool _hasMousePos;
        private bool _isCursorHidden;
        private bool _lastInputWasGamepad;

        private const int TabCount = 5;
        private const int TabHome = 0;
        private const int TabLibrary = 1;
        private const int TabManifestOrCatalog = 2;
        private const int TabBypassOrTrending = 3;
        private const int TabOnlineFixOrSoon = 4;

        private int _activeTabIndex = TabHome;
        private int _selectedIndex = -1;
        private bool _isOptionsOpen = false;
        private bool _isSystemMenuOpen = false;
        private bool _isSearchOpen = false;
        private bool _isPickerOpen = false;
        private bool _isVideoActive = false;
        private bool _isVideoPlaying = false;
        private bool _isVideoMuted = false;
        private int _sortModeIndex = 0; // 0=Default, 1=Name A-Z, 2=Newest, 3=Most Downloaded
        private string _activeCategoryFilter = "All";
        private readonly Dictionary<int, int> _tabSortModes = new();
        private List<string> _availableCategories = new() { "All" };
        private readonly Dictionary<string, int> _categoryCounts = new(StringComparer.OrdinalIgnoreCase);

        private List<BigPictureGameItem> _homeFeaturedItems = new();
        private int _homeFeaturedIndex = 0;
        private DispatcherTimer? _homeFeaturedTimer;
        private CancellationTokenSource? _homeHeroCts;
        private CancellationTokenSource? _homeLogoCts;
        private string? _lastHomeBackdropId;
        private string? _pendingSwitchSelectId;
        private List<BigPictureGameItem> _homeDockItems = new();
        private BigPictureGameItem? _activeHomeStageItem;
        private bool _isHomeSpotlightSelected = true;
        private FrameworkElement? _activeHomeDockElement;
        private readonly Dictionary<int, SteamTrendingEntry> _homeTrendingByAppId = new();
        private DispatcherTimer? _librarySyncTimer;

        private bool IsHomeActive => _activeTabIndex == TabHome;
        private bool IsManifestGridActive => !_isRecompWorkspace && _activeTabIndex == TabManifestOrCatalog;
        private bool IsBypassTabActive => !_isRecompWorkspace && _activeTabIndex == TabBypassOrTrending;
        private int GetDefaultSortForTab(int tabIndex) => (!_isRecompWorkspace && tabIndex == TabManifestOrCatalog) ? 1 : 0;

        private sealed record ConsolePickerOption(
            string Label,
            string? Subtitle,
            string? IconGlyph,
            bool IsSelected,
            bool IsDanger,
            Action OnSelect);
        private bool _isDetailOpen = false;
        private bool _isActionRunning = false;
        private bool _isBackdropAVisible = false;
        private bool _isAnyGameRunning = false;
        private bool _isInstallingRecomp = false;
        private ControllerGlyphStyle _currentGlyphStyle = ControllerGlyphStyle.Keyboard;
        private ControllerGlyphStyle _connectedGamepadGlyphStyle = ControllerGlyphStyle.Keyboard;

        private BigPictureGameItem? _activeRecompDetailItem;
        private BigPictureGameItem? _activeManifestDetailItem;
        private Process? _trackedRecompProcess;
        private string? _trackedRecompId;
        private readonly Dictionary<int, HashSet<string>> _exeCache = new();
        private readonly Dictionary<string, BitmapImage> _heroBitmapCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _heroCacheOrder = new();
        private readonly Dictionary<string, BitmapImage> _logoBitmapCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _logoCacheOrder = new();
        private int _isPollingProcess = 0;
        private string _lastAppliedPrimaryGlyph = string.Empty;
        private int _detailAnimGen, _sysMenuAnimGen, _optionsAnimGen, _searchAnimGen, _pickerAnimGen, _toastAnimGen, _fastJumpAnimGen;
        private FrameworkElement? _lastAnimatedFocusElement;
        private bool _focusPulseActive;
        private string? _lastAnimatedHeroItemId;
        private int _previousTabIndex = -1;
        private bool _lastHighlightVisible;
        private double _lastHighlightLeft, _lastHighlightTop, _lastHighlightWidth, _lastHighlightHeight, _lastHighlightRadius;
        private FrameworkElement? _lastHighlightElement;
        private int _focusTrackActiveCount;
        private bool _entryTransitionStarted;
        private DispatcherTimer? _entryTransitionKickTimer;
        private DispatcherTimer? _entryTransitionFallbackTimer;
        private DispatcherTimer? _entryCurtainGuardTimer;

        private static readonly Brush PlayBtnConfirmBg = CreateFrozenBrush(0x18, 0, 0, 0);
        private static readonly Brush DarkBtnConfirmBg = CreateFrozenBrush(0x2E, 255, 255, 255);
        private static readonly Brush PlayBtnFg = CreateFrozenBrush(0xFF, 0x0B, 0x0D, 0x12);
        private static readonly Brush LightFg = Brushes.White;
        private static readonly Brush RunningBadgeBg = CreateFrozenBrush(40, 56, 189, 248);
        private static readonly Brush RunningBadgeBorder = CreateFrozenBrush(110, 56, 189, 248);
        private static readonly Brush RunningBadgeFg = CreateFrozenBrush(255, 125, 211, 252);
        private static readonly Brush InstalledBadgeBg = CreateFrozenBrush(30, 16, 185, 129);
        private static readonly Brush InstalledBadgeBorder = CreateFrozenBrush(80, 16, 185, 129);
        private static readonly Brush InstalledBadgeFg = CreateFrozenBrush(255, 52, 211, 153);
        private static readonly Brush AccentBadgeBg = CreateFrozenBrush(34, 249, 115, 22);
        private static readonly Brush AccentBadgeBorder = CreateFrozenBrush(90, 249, 115, 22);
        private static readonly Brush AccentBadgeFg = CreateFrozenBrush(255, 253, 186, 116);

        private static Brush CreateFrozenBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static string ImagesCacheDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager",
            "ThumbnailCache");

        public OperationProgressModalView ProgressModal => _inlineProgressAdapter;

        public BigPictureWindow(
            MainShell? ownerShell = null,
            MainWindow? mainWindow = null,
            string? profileName = null,
            ImageSource? profileAvatar = null,
            string? steamStatusText = null,
            bool isRecompWorkspace = false)
        {
            InitializeComponent();
            PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.XButton1)
                {
                    HandleConsoleAction(GamepadAction.Back);
                    e.Handled = true;
                }
            };
            _ownerShell = ownerShell;
            _mainWindow = mainWindow;
            _isRecompWorkspace = isRecompWorkspace;

            try
            {
                var icon = new BitmapImage();
                icon.BeginInit();
                icon.UriSource = new Uri(App.GetThemeIconPath(), UriKind.Absolute);
                icon.CacheOption = BitmapCacheOption.OnLoad;
                icon.EndInit();
                icon.Freeze();
                Icon = BitmapFrame.Create(icon);
            }
            catch { }

            DataContext = _mainWindow;
            GamesListBox.ItemsSource = _visibleGames;
            GamesListBox.PreviewMouseWheel += (_, e) =>
            {
                if ((_carouselScrollViewer ??= FindVisualChild<ScrollViewer>(GamesListBox)) is ScrollViewer sv && sv.ScrollableWidth > 0)
                {
                    if (e.Delta > 0)
                    {
                        sv.LineLeft();
                        sv.LineLeft();
                    }
                    else if (e.Delta < 0)
                    {
                        sv.LineRight();
                        sv.LineRight();
                    }
                    e.Handled = true;
                }
            };
            ManifestGridListBox.ItemsSource = _manifestGridRows;

            void ForwardVerticalWheelToManifestDetail(object? _, MouseWheelEventArgs e)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                    return;
                if (ManifestDetailScroll != null && ManifestDetailScroll.ScrollableHeight > 0)
                {
                    ManifestDetailScroll.ScrollToVerticalOffset(
                        Math.Clamp(ManifestDetailScroll.VerticalOffset - e.Delta * 0.85, 0, ManifestDetailScroll.ScrollableHeight));
                    e.Handled = true;
                }
            }
            ManifestDetailMediaScroll.PreviewMouseWheel += ForwardVerticalWheelToManifestDetail;
            ManifestDetailSimilarScroll.PreviewMouseWheel += ForwardVerticalWheelToManifestDetail;

            ConfigureWorkspaceTabs();
            ApplyHeaderIdentity(profileName, profileAvatar, steamStatusText);
            UpdateTabButtonVisuals();
            UpdateAudioIcon();
            ApplyControllerGlyphs(ControllerGlyphStyle.Keyboard);

            SizeChanged += (_, _) =>
            {
                UpdateFocusHighlightVisual(animateGlide: false);
                UpdateManifestCardHeight();
                UpdateHomeStageViewportHeight();
            };
            _inlineProgressAdapter.InlineProgressChanged += OnInlineProgressChanged;
            Allow18PlusContentPreferences.Allow18PlusContentChanged += OnAllow18PlusContentChanged;
            if (_mainWindow?.Games != null)
                _mainWindow.Games.CollectionChanged += OnMainWindowGamesCollectionChanged;
            AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => UpdateFocusHighlightVisual(animateGlide: false)));
            LayoutUpdated += OnWindowLayoutUpdated;
            ContentRendered += Window_ContentRendered;
            VirtualKeyboardOverlay.Closed += OnVirtualKeyboardClosed;
            InitializeHomeMouseScrolling();
        }

        private void UpdateManifestCardHeight()
        {
            double availW = ActualWidth > 200.0 ? ActualWidth - 104.0 : 1262.0;
            double cellW = Math.Max(120.0, (availW / ManifestGridColumns) - 14.0);
            ManifestCardHeight = Math.Clamp(Math.Round(cellW * 1.44), 210.0, 324.0);
        }

        private void UpdateHomeStageViewportHeight()
        {
            // Compact PS5 stage (~60% of viewport height) so Recently Updated is immediately noticeable below.
            double viewportH = ActualHeight > 300.0 ? ActualHeight - 124.0 : 596.0;
            HomeStageViewportHeight = Math.Clamp(Math.Round(viewportH * 0.60), 336.0, 500.0);
        }

        private void ConfigureWorkspaceTabs()
        {
            if (_isRecompWorkspace)
            {
                WorkspaceModeBadgeText.Text = "HZ RECOMP";
                Tab0Button.Content = "Home";
                Tab1Button.Content = "Library";
                Tab2Button.Content = "Catalog";
                Tab3Button.Content = "Trending";
                Tab4Button.Content = "Coming Soon";
            }
            else
            {
                WorkspaceModeBadgeText.Text = "HZ LUA MANAGER";
                Tab0Button.Content = "Home";
                Tab1Button.Content = "Library";
                Tab2Button.Content = "Manifests";
                Tab3Button.Content = "Bypass";
                Tab4Button.Content = "Online Fix";
            }
        }

        private void ApplyHeaderIdentity(string? profileName, ImageSource? profileAvatar, string? steamStatusText)
        {
            UpdateProfileBadge(profileName ?? "Player", profileAvatar, clearAvatar: profileAvatar == null);

            bool steamActive = !string.IsNullOrWhiteSpace(steamStatusText)
                               && steamStatusText.Contains("Active", StringComparison.OrdinalIgnoreCase);
            SteamText.Text = steamActive ? "Steam Ready" : "Steam Offline";
            SysSteamStatusText.Text = SteamText.Text;
            SysSteamActionLabel.Text = steamActive ? "Restart Steam" : "Launch Steam";
            var steamColor = new SolidColorBrush(steamActive
                ? Color.FromRgb(16, 185, 129)
                : Color.FromRgb(148, 163, 184));
            SteamDot.Fill = steamColor;
        }

        public void UpdateProfileBadge(string? displayName, ImageSource? avatarImage = null, bool clearAvatar = false)
        {
            void Apply()
            {
                string safeName = string.IsNullOrWhiteSpace(displayName) ? "Player" : displayName.Trim();
                ProfileNameText.Text = safeName;
                ProfileAvatarText.Text = safeName[0].ToString().ToUpperInvariant();
                SysProfileNameText.Text = safeName;
                SysProfileAvatarText.Text = safeName[0].ToString().ToUpperInvariant();

                if (avatarImage != null)
                {
                    ProfileAvatarImage.Source = avatarImage;
                    ProfileAvatarImage.Visibility = Visibility.Visible;
                    SysProfileAvatarImage.Source = avatarImage;
                    SysProfileAvatarImage.Visibility = Visibility.Visible;
                }
                else if (clearAvatar)
                {
                    ProfileAvatarImage.Source = null;
                    ProfileAvatarImage.Visibility = Visibility.Collapsed;
                    SysProfileAvatarImage.Source = null;
                    SysProfileAvatarImage.Visibility = Visibility.Collapsed;
                }
            }

            if (Dispatcher.CheckAccess())
                Apply();
            else
                Dispatcher.BeginInvoke(new Action(Apply));
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            WindowNavigator.RegisterBigPicture(this);
            Activate();
            Focus();
            UpdateManifestCardHeight();
            UpdateHomeStageViewportHeight();

            ClockText.Text = DateTime.Now.ToString("HH:mm");
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _clockTimer.Tick += (_, _) => ClockText.Text = DateTime.Now.ToString("HH:mm");
            _clockTimer.Start();

            _processPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _processPollTimer.Tick += (_, _) => PollRunningGameState();
            _processPollTimer.Start();

            _cursorHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _cursorHideTimer.Tick += (_, _) =>
            {
                if (IsVisible && IsActive && !TryGetActiveOwnedDialog(out _))
                    HideMouseCursor();
            };
            _cursorHideTimer.Start();

            PrepareForEntryTransition();
            BigPictureSoundPlayer.StartAudio();
            StartGamepadService();

            _entryTransitionFallbackTimer?.Stop();
            _entryTransitionFallbackTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(220)
            };
            _entryTransitionFallbackTimer.Tick += (_, _) =>
            {
                _entryTransitionFallbackTimer?.Stop();
                StartEntryTransitionOnce();
            };
            _entryTransitionFallbackTimer.Start();

            await SwitchTabAsync(0, forceReload: false, playSound: false);
        }

        private void Window_ContentRendered(object? sender, EventArgs e)
        {
            if (_entryTransitionStarted)
                return;

            _entryTransitionKickTimer?.Stop();
            _entryTransitionKickTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(70)
            };
            _entryTransitionKickTimer.Tick += (_, _) =>
            {
                _entryTransitionKickTimer?.Stop();
                StartEntryTransitionOnce();
            };
            _entryTransitionKickTimer.Start();
        }

        private void StartEntryTransitionOnce()
        {
            if (_entryTransitionStarted)
                return;

            _entryTransitionStarted = true;
            _entryTransitionKickTimer?.Stop();
            _entryTransitionFallbackTimer?.Stop();
            BigPictureSoundPlayer.PlayEnterBigPicture();
            PlayEntryTransition();
        }

        public void PrepareForEntryTransition()
        {
            _entryTransitionStarted = false;
            _entryTransitionKickTimer?.Stop();
            _entryTransitionFallbackTimer?.Stop();
            _entryCurtainGuardTimer?.Stop();

            EntryWorkspaceTitle.Text = _isRecompWorkspace ? "HZ RECOMP" : "HZ LUA MANAGER";
            EntryTransitionOverlay.BeginAnimation(OpacityProperty, null);
            EntryTransitionOverlay.Opacity = 1.0;
            EntryTransitionOverlay.Visibility = Visibility.Visible;

            var (curtainScale, curtainTranslate) = BigPictureMotion.EnsureTransformGroup(EntryCurtainContent);
            curtainScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            curtainScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            curtainScale.ScaleX = 0.86;
            curtainScale.ScaleY = 0.86;
            curtainTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            curtainTranslate.Y = 18.0;
            EntryCurtainContent.BeginAnimation(OpacityProperty, null);
            EntryCurtainContent.Opacity = 0.0;

            var (sweepScale, _) = BigPictureMotion.EnsureTransformGroup(EntryLightSweep);
            sweepScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            sweepScale.ScaleX = 0.0;

            var (glowScale, _) = BigPictureMotion.EnsureTransformGroup(EntryAmbientGlow);
            glowScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            glowScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            glowScale.ScaleX = 0.72;
            glowScale.ScaleY = 0.72;
            EntryAmbientGlow.BeginAnimation(OpacityProperty, null);
            EntryAmbientGlow.Opacity = 0.0;
        }

        private void PlayEntryTransition()
        {
            if (EntryTransitionOverlay.Visibility != Visibility.Visible)
                PrepareForEntryTransition();

            BigPictureMotion.Fade(EntryAmbientGlow, 0.0, 1.0, 420);
            BigPictureMotion.AnimateScale(EntryAmbientGlow, 0.72, 1.08, 580);
            BigPictureMotion.ScaleFadeIn(EntryCurtainContent, 0.86, 18, 460, fromOpacity: 0.0);
            BigPictureMotion.AnimateScaleX(EntryLightSweep, 0.0, 1.0, 500, delayMs: 150);

            void FinishEntryCurtain()
            {
                _entryCurtainGuardTimer?.Stop();
                if (EntryTransitionOverlay.Visibility != Visibility.Visible)
                    return;
                EntryTransitionOverlay.BeginAnimation(OpacityProperty, null);
                EntryTransitionOverlay.Visibility = Visibility.Collapsed;
                BigPictureMotion.ResetVisibleState(EntryTransitionOverlay);
                BigPictureMotion.ResetVisibleState(EntryCurtainContent);
                BigPictureMotion.ResetVisibleState(EntryAmbientGlow);
                UpdateFocusHighlightVisual(animateGlide: false);
            }

            BigPictureMotion.AnimateScale(EntryTransitionOverlay, 1.0, 1.06, 420, delayMs: 800);
            BigPictureMotion.Fade(EntryTransitionOverlay, 1.0, 0.0, 420, delayMs: 800, onCompleted: FinishEntryCurtain);
            _entryCurtainGuardTimer?.Stop();
            _entryCurtainGuardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1550) };
            _entryCurtainGuardTimer.Tick += (_, _) =>
            {
                _entryCurtainGuardTimer?.Stop();
                FinishEntryCurtain();
            };
            _entryCurtainGuardTimer.Start();

            BigPictureMotion.AnimateScale(BackdropHost, 1.06, 1.0, 560, delayMs: 780);
            BigPictureMotion.SlideFadeIn(TopBarGrid, 0, -20, 380, delayMs: 800, fromOpacity: 1.0, onCompleted: BeginFocusTrackForAnimation());
            if (IsHomeActive)
            {
                BigPictureMotion.SlideFadeIn(HomeHostGrid, 0, 26, 440, delayMs: 820, fromOpacity: 1.0, onCompleted: BeginFocusTrackForAnimation());
            }
            else
            {
                UIElement activeListHost = IsManifestGridActive ? (UIElement)ManifestGridHost : CarouselHostGrid;
                BigPictureMotion.SlideFadeIn(activeListHost, 0, 22, 420, delayMs: 820, fromOpacity: 1.0, onCompleted: BeginFocusTrackForAnimation());
                BigPictureMotion.SlideFadeIn(HeroAreaGrid, 0, 26, 440, delayMs: 850, fromOpacity: 1.0, onCompleted: BeginFocusTrackForAnimation());
            }
            BigPictureMotion.SlideFadeIn(BottomLegendBar, 0, 14, 340, delayMs: 880, fromOpacity: 1.0);
        }

        private void Window_Activated(object sender, EventArgs e)
        {
            if (_gamepadService != null)
                _gamepadService.IsPaused = _isAnyGameRunning;
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            ShowMouseCursor();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_gamepadService != null && !IsActive && !HasActiveOwnedDialog())
                    _gamepadService.IsPaused = true;
            }));
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            ShowMouseCursor();
            LayoutUpdated -= OnWindowLayoutUpdated;
            ContentRendered -= Window_ContentRendered;
            if (_focusTrackActiveCount > 0)
            {
                _focusTrackActiveCount = 0;
                CompositionTarget.Rendering -= OnFocusTrackRendering;
            }
            _entryTransitionKickTimer?.Stop();
            _entryTransitionFallbackTimer?.Stop();
            _entryCurtainGuardTimer?.Stop();
            _cursorHideTimer?.Stop();
            _fastJumpHudTimer?.Stop();
            WindowNavigator.RegisterBigPicture(null);
            _clockTimer?.Stop();
            _processPollTimer?.Stop();
            _toastHideTimer?.Stop();
            _homeFeaturedTimer?.Stop();
            _inlineProgressClearTimer?.Stop();
            _librarySyncTimer?.Stop();
            foreach (var t in _stripScrollTimers.Values)
                t.Stop();
            _stripScrollTimers.Clear();
            _stripTargetOffsets.Clear();
            _inlineProgressAdapter.InlineProgressChanged -= OnInlineProgressChanged;
            Allow18PlusContentPreferences.Allow18PlusContentChanged -= OnAllow18PlusContentChanged;
            if (_mainWindow?.Games != null)
                _mainWindow.Games.CollectionChanged -= OnMainWindowGamesCollectionChanged;
            VirtualKeyboardOverlay.Closed -= OnVirtualKeyboardClosed;
            _heroCts?.Cancel();
            _homeHeroCts?.Cancel();
            _homeLogoCts?.Cancel();
            _coverBatchCts?.Cancel();
            _tabLoadCts?.Cancel();
            _recompInstallCts?.Cancel();
            _manifestDetailCts?.Cancel();

            try { BigPictureTrailerWebView.CoreWebView2?.Navigate("about:blank"); } catch { }
            EmbeddedDetailHost.Content = null;

            if (_gamepadService != null)
            {
                _gamepadService.ActionTriggered -= Gamepad_ActionTriggered;
                _gamepadService.ControllerStatusChanged -= Gamepad_StatusChanged;
                _gamepadService.Dispose();
                _gamepadService = null;
            }

            BigPictureSoundPlayer.StopAudio();
        }

        #region SDL2 & XInput Controller Wiring

        private void StartGamepadService()
        {
            try
            {
                var (r, g, b) = GetAccentRgb();
                _gamepadService = new SdlGamepadService(r, g, b);
                _gamepadService.ActionTriggered += Gamepad_ActionTriggered;
                _gamepadService.ControllerStatusChanged += Gamepad_StatusChanged;
                // Explicitly start unpaused; Window_Deactivated/PollRunningGameState handle pausing.
                _gamepadService.IsPaused = false;
                _gamepadService.Start();
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] Could not start gamepad service: {ex.Message}");
            }
        }

        private (byte R, byte G, byte B) GetAccentRgb()
        {
            try
            {
                if (Application.Current.Resources["AccentBrush"] is SolidColorBrush brush)
                {
                    var c = brush.Color;
                    return (c.R, c.G, c.B);
                }
            }
            catch { }
            return (249, 115, 22);
        }

        private void Gamepad_StatusChanged(bool isConnected, string displayName, ControllerGlyphStyle glyphStyle)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ControllerStatusText.Text = displayName;
                ControllerStatusDot.Fill = new SolidColorBrush(isConnected
                    ? Color.FromRgb(16, 185, 129)
                    : Color.FromRgb(100, 116, 139));

                _connectedGamepadGlyphStyle = isConnected ? glyphStyle : ControllerGlyphStyle.Keyboard;
                if (!isConnected)
                {
                    ApplyControllerGlyphs(ControllerGlyphStyle.Keyboard);
                }
                else
                {
                    if (_lastInputWasGamepad)
                        ApplyControllerGlyphs(glyphStyle);
                    ShowToast($"{displayName} connected");
                }
            }));
        }

        private void SwitchToKeyboardInputGlyphs()
        {
            _lastInputWasGamepad = false;
            if (_currentGlyphStyle != ControllerGlyphStyle.Keyboard)
                ApplyControllerGlyphs(ControllerGlyphStyle.Keyboard);
        }

        private void SwitchToGamepadInputGlyphs()
        {
            _lastInputWasGamepad = true;
            ControllerGlyphStyle target = _connectedGamepadGlyphStyle != ControllerGlyphStyle.Keyboard
                ? _connectedGamepadGlyphStyle
                : ControllerGlyphStyle.Xbox;
            if (_currentGlyphStyle != target)
                ApplyControllerGlyphs(target);
        }

        private void Gamepad_ActionTriggered(GamepadAction action)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SwitchToGamepadInputGlyphs();
                if (IsVisible && IsActive && !TryGetActiveOwnedDialog(out _))
                    HideMouseCursor();

                if (TryGetActiveOwnedDialog(out var dialog) && dialog != null)
                {
                    dialog.HandleGamepadAction(action);
                    return;
                }
                foreach (Window w in OwnedWindows)
                {
                    if (w is SteamPluginManager.UI.Dialogs.TrainerPickerDialog picker && picker.IsVisible)
                    {
                        picker.HandleGamepadAction(action);
                        return;
                    }
                }
                HandleConsoleAction(action);
            }));
        }

        private void HideMouseCursor()
        {
            if (_isCursorHidden)
                return;
            _isCursorHidden = true;
            try { Mouse.OverrideCursor = Cursors.None; } catch { }
        }

        private void ShowMouseCursor()
        {
            if (!_isCursorHidden && Mouse.OverrideCursor != Cursors.None)
                return;
            _isCursorHidden = false;
            try
            {
                if (Mouse.OverrideCursor == Cursors.None)
                    Mouse.OverrideCursor = null;
            }
            catch { }
        }

        private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            Point pos = e.GetPosition(this);
            if (_hasMousePos && Math.Abs(pos.X - _lastMousePos.X) < 3.0 && Math.Abs(pos.Y - _lastMousePos.Y) < 3.0)
                return;

            _lastMousePos = pos;
            _hasMousePos = true;
            SwitchToKeyboardInputGlyphs();
            ShowMouseCursor();
            _cursorHideTimer?.Stop();
            _cursorHideTimer?.Start();
        }

        private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            SwitchToKeyboardInputGlyphs();
            ShowMouseCursor();
            _cursorHideTimer?.Stop();
            _cursorHideTimer?.Start();
        }

        private bool HasActiveOwnedDialog()
        {
            if (TryGetActiveOwnedDialog(out _))
                return true;
            foreach (Window w in OwnedWindows)
            {
                if (w is SteamPluginManager.UI.Dialogs.TrainerPickerDialog picker && picker.IsVisible)
                    return true;
            }
            return false;
        }

        private bool TryGetActiveOwnedDialog(out ModernDialogWindow? dialog)
        {
            foreach (Window w in OwnedWindows)
            {
                if (w is ModernDialogWindow mdw && mdw.IsVisible)
                {
                    dialog = mdw;
                    return true;
                }
            }
            dialog = null;
            return false;
        }

        private void ApplyControllerGlyphs(ControllerGlyphStyle style)
        {
            _currentGlyphStyle = style;
            ControllerPrompts p = ControllerPromptMap.GetPrompts(style);

            TopPrevTabGlyph.Text = p.PrevTab;
            TopNextTabGlyph.Text = p.NextTab;
            TopSearchGlyph.Text = p.Tertiary;
            TopMenuGlyph.Text = p.Menu;

            DetailLegendConfirmGlyph.Text = p.Confirm;
            DetailLegendBackGlyph.Text = p.Back;
            DetailLegendMenuGlyph.Text = style == ControllerGlyphStyle.Keyboard ? "M" : p.Menu;
            DetailLegendNavGlyph.Text = p.Navigate;
            BigPictureMediaCloseGlyph.Text = p.Back;
            PickerHintText.Text = $"{p.Navigate}: Move  ·  {p.Confirm}: Select  ·  {p.Back}: Close";

            LegendConfirmGlyph.Text = p.Confirm;
            LegendMenuGlyph.Text = p.Menu;
            LegendViewGlyph.Text = p.View;
            LegendSecondaryGlyph.Text = p.Secondary;
            LegendTertiaryGlyph.Text = p.Tertiary;
            LegendPrevTabGlyph.Text = p.PrevTab;
            LegendNextTabGlyph.Text = p.NextTab;
            LegendPrevTriggerGlyph.Text = p.PrevTrigger;
            LegendNextTriggerGlyph.Text = p.NextTrigger;
            BypassPrevTriggerGlyph.Text = p.PrevTrigger;
            BypassNextTriggerGlyph.Text = p.NextTrigger;
            HomeStagePrimaryGlyph.Text = p.Confirm;
            HomeStageMoreGlyph.Text = p.Secondary;
            LegendNavGlyph.Text = p.Navigate;

            VirtualKeyboardOverlay.UpdateGlyphs(style);
            BigPictureVideoHintText.Text = $"{p.Confirm}/{p.Secondary}: Play/Pause  ·  {p.PrevTrigger}/{p.NextTrigger}: ±10s  ·  {p.Tertiary}: Mute  ·  {p.PrevTab}/{p.NextTab}: Prev/Next  ·  {p.Back}: Close";

            _lastAppliedPrimaryGlyph = p.Confirm;
            UpdatePrimaryButtonVisual();
        }

        private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            SwitchToKeyboardInputGlyphs();
            if (VirtualKeyboardOverlay.IsOpen && !string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
            {
                VirtualKeyboardOverlay.AppendText(e.Text);
                e.Handled = true;
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            SwitchToKeyboardInputGlyphs();
            if (VirtualKeyboardOverlay.IsOpen)
            {
                switch (e.Key)
                {
                    case Key.Escape:
                    case Key.Enter:
                        VirtualKeyboardOverlay.Close();
                        e.Handled = true;
                        break;
                    case Key.Back:
                        VirtualKeyboardOverlay.Backspace();
                        e.Handled = true;
                        break;
                    case Key.Left:
                        VirtualKeyboardOverlay.HandleAction(GamepadAction.Left);
                        e.Handled = true;
                        break;
                    case Key.Right:
                        VirtualKeyboardOverlay.HandleAction(GamepadAction.Right);
                        e.Handled = true;
                        break;
                    case Key.Up:
                        VirtualKeyboardOverlay.HandleAction(GamepadAction.Up);
                        e.Handled = true;
                        break;
                    case Key.Down:
                        VirtualKeyboardOverlay.HandleAction(GamepadAction.Down);
                        e.Handled = true;
                        break;
                }
                return;
            }

            if (_isSearchOpen)
            {
                if (e.Key == Key.Escape || e.Key == Key.Down)
                {
                    CloseSearchOverlay();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    if (_focusedElement == SearchClearButton || _focusedElement == SearchCloseButton || _focusedElement == SearchKeyboardButton)
                        ActivateFocusedElement(_focusedElement);
                    else
                        CloseSearchOverlay();
                    e.Handled = true;
                }
                return;
            }

            // Never swallow typing inside embedded desktop TextBoxes (Profile, Request Game, Mods, Tools, Settings)
            if (Keyboard.FocusedElement is TextBoxBase && e.Key != Key.Escape)
                return;

            bool anyOverlayOpen = _isSystemMenuOpen
                || _isDetailOpen
                || _isOptionsOpen
                || _isPickerOpen
                || _isDlcModalOpen
                || BigPictureMediaOverlay.Visibility == Visibility.Visible;

            GamepadAction action = e.Key switch
            {
                Key.Left or Key.A => GamepadAction.Left,
                Key.Right or Key.D => GamepadAction.Right,
                Key.Up or Key.W => GamepadAction.Up,
                Key.Down or Key.S => GamepadAction.Down,
                Key.Enter or Key.Space => GamepadAction.Confirm,
                Key.Escape => anyOverlayOpen ? GamepadAction.Back : GamepadAction.Menu,
                Key.Back => GamepadAction.Back,
                Key.Tab => GamepadAction.SecondaryAction,
                Key.F => GamepadAction.TertiaryAction,
                Key.Q => GamepadAction.PrevTab,
                Key.E => GamepadAction.NextTab,
                Key.PageUp => GamepadAction.PrevTrigger,
                Key.PageDown => GamepadAction.NextTrigger,
                Key.Home => GamepadAction.LeftStickClick,
                Key.F5 => GamepadAction.RightStickClick,
                Key.F1 or Key.M or Key.F11 => GamepadAction.Menu,
                Key.V => GamepadAction.View,
                _ => GamepadAction.None
            };

            if (action != GamepadAction.None)
            {
                HandleConsoleAction(action);
                e.Handled = true;
            }
        }

        private void HandleConsoleAction(GamepadAction action)
        {
            if (_isActionRunning)
            {
                HandleInlineActionRunningInput(action);
                return;
            }

            if (VirtualKeyboardOverlay.IsOpen)
            {
                if (VirtualKeyboardOverlay.HandleAction(action))
                    BigPictureSoundPlayer.PlayMove();
                return;
            }

            if (action == GamepadAction.View)
            {
                ToggleQuickSettings();
                return;
            }

            if (_isDlcModalOpen)
            {
                switch (action)
                {
                    case GamepadAction.Up:
                        ManifestDlcModalScroll.ScrollToVerticalOffset(Math.Max(0, ManifestDlcModalScroll.VerticalOffset - 90));
                        break;
                    case GamepadAction.Down:
                        ManifestDlcModalScroll.ScrollToVerticalOffset(Math.Min(ManifestDlcModalScroll.ScrollableHeight, ManifestDlcModalScroll.VerticalOffset + 90));
                        break;
                    case GamepadAction.PrevTrigger:
                        ManifestDlcModalScroll.ScrollToVerticalOffset(Math.Max(0, ManifestDlcModalScroll.VerticalOffset - 360));
                        break;
                    case GamepadAction.NextTrigger:
                        ManifestDlcModalScroll.ScrollToVerticalOffset(Math.Min(ManifestDlcModalScroll.ScrollableHeight, ManifestDlcModalScroll.VerticalOffset + 360));
                        break;
                    case GamepadAction.Back:
                    case GamepadAction.Confirm:
                        CloseManifestDlcModal();
                        break;
                }
                return;
            }

            if (BigPictureMediaOverlay.Visibility == Visibility.Visible)
            {
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Up:
                    case GamepadAction.Down:
                        MoveSpatialFocusInScope(BigPictureMediaOverlay, action);
                        break;
                    case GamepadAction.PrevTab:
                        BigPictureMediaPrevButton_Click(this, new RoutedEventArgs());
                        break;
                    case GamepadAction.NextTab:
                        BigPictureMediaNextButton_Click(this, new RoutedEventArgs());
                        break;
                    case GamepadAction.PrevTrigger:
                        if (_isVideoActive)
                            BigPictureVideoRewindButton_Click(this, new RoutedEventArgs());
                        else
                            BigPictureMediaPrevButton_Click(this, new RoutedEventArgs());
                        break;
                    case GamepadAction.NextTrigger:
                        if (_isVideoActive)
                            BigPictureVideoForwardButton_Click(this, new RoutedEventArgs());
                        else
                            BigPictureMediaNextButton_Click(this, new RoutedEventArgs());
                        break;
                    case GamepadAction.SecondaryAction:
                        if (_isVideoActive)
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            BigPictureVideoPlayPauseButton_Click(this, new RoutedEventArgs());
                        }
                        break;
                    case GamepadAction.TertiaryAction:
                    case GamepadAction.RightStickClick:
                        if (_isVideoActive)
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            BigPictureVideoMuteButton_Click(this, new RoutedEventArgs());
                        }
                        break;
                    case GamepadAction.Confirm:
                        BigPictureSoundPlayer.PlayConfirm();
                        if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, BigPictureMediaOverlay))
                            ActivateFocusedElement(_focusedElement);
                        else if (_isVideoActive)
                            BigPictureVideoPlayPauseButton_Click(this, new RoutedEventArgs());
                        else
                            CloseBigPictureMediaPreview();
                        break;
                    case GamepadAction.Back:
                    case GamepadAction.Menu:
                    case GamepadAction.Guide:
                        CloseBigPictureMediaPreview();
                        BigPictureSoundPlayer.PlayBack();
                        break;
                }
                return;
            }

            if (_isPickerOpen)
            {
                ScrollViewer? pickerScroll = FindVisualChild<ScrollViewer>(ConsolePickerOverlay);
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Up:
                    case GamepadAction.Down:
                        MoveSpatialFocusInScope(ConsolePickerOverlay, action, pickerScroll);
                        break;
                    case GamepadAction.ScrollUp:
                    case GamepadAction.ScrollDown:
                        TryScrollFallback(pickerScroll, action, 140.0);
                        break;
                    case GamepadAction.PrevTrigger:
                    case GamepadAction.NextTrigger:
                        TryScrollFallback(pickerScroll, action, 320.0);
                        break;
                    case GamepadAction.Confirm:
                        if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, ConsolePickerOverlay))
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            ActivateFocusedElement(_focusedElement);
                        }
                        break;
                    case GamepadAction.Back:
                        CloseConsolePicker(restoreFocus: true);
                        BigPictureSoundPlayer.PlayBack();
                        break;
                    case GamepadAction.Menu:
                    case GamepadAction.Guide:
                        CloseConsolePicker(restoreFocus: false);
                        BigPictureSoundPlayer.PlayConfirm();
                        OpenSystemMenuOverlay();
                        break;
                }
                return;
            }

            if (_isSystemMenuOpen)
            {
                ScrollViewer? sysScroll = FindVisualChild<ScrollViewer>(SystemMenuOverlay);
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Up:
                    case GamepadAction.Down:
                        MoveSpatialFocusInScope(SystemMenuOverlay, action, sysScroll);
                        break;
                    case GamepadAction.ScrollUp:
                    case GamepadAction.ScrollDown:
                        TryScrollFallback(sysScroll, action, 140.0);
                        break;
                    case GamepadAction.PrevTrigger:
                    case GamepadAction.NextTrigger:
                        TryScrollFallback(sysScroll, action, 300.0);
                        break;
                    case GamepadAction.Confirm:
                        if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, SystemMenuOverlay))
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            ActivateFocusedElement(_focusedElement);
                        }
                        break;
                    case GamepadAction.Back:
                    case GamepadAction.Menu:
                    case GamepadAction.Guide:
                        CloseSystemMenuOverlay();
                        BigPictureSoundPlayer.PlayBack();
                        break;
                }
                return;
            }

            if (_isSearchOpen)
            {
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Up:
                        MoveSpatialFocusInScope(SearchOverlay, action);
                        break;
                    case GamepadAction.SecondaryAction:
                        BigPictureSoundPlayer.PlayConfirm();
                        OpenVirtualKeyboard(BigPictureSearchBox, "Search Games");
                        break;
                    case GamepadAction.TertiaryAction:
                        SearchClearButton_Click(this, new RoutedEventArgs());
                        BigPictureSoundPlayer.PlayMove();
                        break;
                    case GamepadAction.Confirm:
                        if (_focusedElement == SearchClearButton || _focusedElement == SearchCloseButton || _focusedElement == SearchKeyboardButton)
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            ActivateFocusedElement(_focusedElement);
                        }
                        else
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            OpenVirtualKeyboard(BigPictureSearchBox, "Search Games");
                        }
                        break;
                    case GamepadAction.Back:
                    case GamepadAction.Down:
                        CloseSearchOverlay();
                        BigPictureSoundPlayer.PlayBack();
                        break;
                    case GamepadAction.Menu:
                    case GamepadAction.Guide:
                        CloseSearchOverlay();
                        BigPictureSoundPlayer.PlayConfirm();
                        OpenSystemMenuOverlay();
                        break;
                }
                return;
            }

            if (_isDetailOpen)
            {
                ScrollViewer? detailScroll = GetActiveDetailScrollViewer();
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Up:
                    case GamepadAction.Down:
                        MoveSpatialFocusInScope(DetailOverlay, action, detailScroll);
                        break;
                    case GamepadAction.ScrollUp:
                    case GamepadAction.ScrollDown:
                        TryScrollFallback(detailScroll, action, 140.0);
                        break;
                    case GamepadAction.LeftStickClick:
                        if (detailScroll != null && detailScroll.VerticalOffset > 0.5)
                        {
                            detailScroll.ScrollToTop();
                            UpdateFocusHighlightVisual(animateGlide: false);
                            BigPictureSoundPlayer.PlayMove();
                        }
                        break;
                    case GamepadAction.PrevTab:
                    case GamepadAction.NextTab:
                        if (BigPictureFeatureHost.Visibility == Visibility.Visible)
                        {
                            if (EmbeddedDetailHost.Content is BigPictureModsView modsTabs && modsTabs.HandleConsoleShortcut(action))
                            {
                                BigPictureSoundPlayer.PlayMove();
                                FocusFirstInScope(EmbeddedDetailHost);
                            }
                            else if (EmbeddedDetailHost.Content is BigPictureRecompUtilityView recompTabs && recompTabs.HandleConsoleShortcut(action))
                            {
                                BigPictureSoundPlayer.PlayMove();
                                FocusFirstInScope(EmbeddedDetailHost);
                            }
                        }
                        break;
                    case GamepadAction.PrevTrigger:
                    case GamepadAction.NextTrigger:
                        if (BigPictureFeatureHost.Visibility == Visibility.Visible
                            && EmbeddedDetailHost.Content is BigPictureModsView modsTrig
                            && modsTrig.HandleConsoleShortcut(action))
                        {
                            BigPictureSoundPlayer.PlayMove();
                        }
                        else
                        {
                            TryScrollFallback(detailScroll, action, 340.0);
                        }
                        break;
                    case GamepadAction.TertiaryAction:
                        if (BigPictureFeatureHost.Visibility == Visibility.Visible
                            && EmbeddedDetailHost.Content is BigPictureModsView modsSearch
                            && modsSearch.GetQuickSearchBox() is TextBox modsSearchBox)
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            OpenVirtualKeyboard(modsSearchBox, "Search Mods");
                        }
                        break;
                    case GamepadAction.RightStickClick:
                        if (BigPictureFeatureHost.Visibility == Visibility.Visible
                            && EmbeddedDetailHost.Content is BigPictureModsView modsRefresh
                            && modsRefresh.HandleConsoleShortcut(action))
                        {
                            BigPictureSoundPlayer.PlayMove();
                        }
                        else if (ManifestDetailHost.Visibility == Visibility.Visible
                            && _activeManifestDetailItem?.ManifestEntry != null)
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            ShowToast("Refreshing PC specs...");
                            _ = EvaluateAndRenderManifestCompatibilityAsync(
                                _activeManifestDetailItem.ManifestEntry,
                                _activeManifestDetailItem,
                                _manifestDetailCts?.Token ?? CancellationToken.None,
                                forceRefreshSpecs: true);
                        }
                        break;
                    case GamepadAction.Confirm:
                        BigPictureSoundPlayer.PlayConfirm();
                        if (_focusedElement != null
                            && GamepadFocus.IsDescendantOf(_focusedElement, DetailOverlay)
                            && _focusedElement.IsVisible
                            && _focusedElement.IsEnabled)
                        {
                            ActivateFocusedElement(_focusedElement);
                        }
                        else if (ManifestDetailHost.Visibility == Visibility.Visible)
                        {
                            ManifestDetailPrimaryButton_Click(this, new RoutedEventArgs());
                        }
                        else if (RecompDetailHost.Visibility == Visibility.Visible)
                        {
                            RecompDetailPrimaryButton_Click(this, new RoutedEventArgs());
                        }
                        break;
                    case GamepadAction.SecondaryAction:
                        if (ManifestDetailHost.Visibility == Visibility.Visible
                            && ManifestDetailSecondaryButton.Visibility == Visibility.Visible)
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            ManifestDetailSecondaryButton_Click(this, new RoutedEventArgs());
                        }
                        else if (BigPictureFeatureHost.Visibility == Visibility.Visible
                            && EmbeddedDetailHost.Content is BigPictureModsView modsSec
                            && modsSec.HandleConsoleShortcut(action))
                        {
                            BigPictureSoundPlayer.PlayMove();
                        }
                        break;
                    case GamepadAction.Back:
                        if (CloseEmbeddedDetail())
                            BigPictureSoundPlayer.PlayBack();
                        break;
                    case GamepadAction.Menu:
                    case GamepadAction.Guide:
                        BigPictureSoundPlayer.PlayConfirm();
                        OpenSystemMenuOverlay();
                        break;
                }
                return;
            }

            if (_isOptionsOpen)
            {
                ScrollViewer? optScroll = FindVisualChild<ScrollViewer>(OptionsOverlay);
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Up:
                    case GamepadAction.Down:
                        MoveSpatialFocusInScope(OptionsOverlay, action, optScroll);
                        break;
                    case GamepadAction.ScrollUp:
                    case GamepadAction.ScrollDown:
                        TryScrollFallback(optScroll, action, 140.0);
                        break;
                    case GamepadAction.Confirm:
                        if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, OptionsOverlay))
                        {
                            BigPictureSoundPlayer.PlayConfirm();
                            ActivateFocusedElement(_focusedElement);
                        }
                        break;
                    case GamepadAction.Back:
                    case GamepadAction.SecondaryAction:
                        CloseOptionsOverlay();
                        BigPictureSoundPlayer.PlayBack();
                        break;
                    case GamepadAction.Menu:
                    case GamepadAction.Guide:
                        CloseOptionsOverlay(restoreFocus: true);
                        BigPictureSoundPlayer.PlayConfirm();
                        OpenSystemMenuOverlay();
                        break;
                }
                return;
            }

            HandleMainScreenAction(action);
        }

        private void HandleInlineActionRunningInput(GamepadAction action)
        {
            StackPanel? panel = _isDetailOpen
                ? (ManifestDetailHost.Visibility == Visibility.Visible
                    ? ManifestDetailInlineControlsPanel
                    : (BigPictureFeatureHost.Visibility == Visibility.Visible ? FeatureInlineControlsPanel : null))
                : HeroInlineControlsPanel;

            if (panel == null || panel.Visibility != Visibility.Visible)
                return;

            switch (action)
            {
                case GamepadAction.Left:
                case GamepadAction.Right:
                case GamepadAction.Up:
                case GamepadAction.Down:
                    MoveSpatialFocusInScope(panel, action);
                    break;
                case GamepadAction.Confirm:
                    if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, panel))
                    {
                        BigPictureSoundPlayer.PlayConfirm();
                        ActivateFocusedElement(_focusedElement);
                    }
                    else
                    {
                        FocusFirstInScope(panel);
                    }
                    break;
            }
        }

        private void HandleMainScreenAction(GamepadAction action)
        {
            switch (action)
            {
                case GamepadAction.Menu:
                case GamepadAction.Guide:
                    BigPictureSoundPlayer.PlayConfirm();
                    OpenSystemMenuOverlay();
                    return;
                case GamepadAction.SecondaryAction:
                    BigPictureSoundPlayer.PlayConfirm();
                    OpenOptionsOverlay();
                    return;
                case GamepadAction.TertiaryAction:
                    BigPictureSoundPlayer.PlayConfirm();
                    OpenSearchOverlay();
                    return;
                case GamepadAction.PrevTab:
                    _ = SwitchTabAsync((_activeTabIndex + TabCount - 1) % TabCount, forceReload: false, playSound: true);
                    if (_focusedElement != null && (GamepadFocus.IsDescendantOf(_focusedElement, HeroAreaGrid)
                        || GamepadFocus.IsDescendantOf(_focusedElement, BypassCategoryStrip)
                        || GamepadFocus.IsDescendantOf(_focusedElement, HomeHostGrid)))
                    {
                        SetFocusedElement(null, bringIntoView: false, playSound: false);
                    }
                    return;
                case GamepadAction.NextTab:
                    _ = SwitchTabAsync((_activeTabIndex + 1) % TabCount, forceReload: false, playSound: true);
                    if (_focusedElement != null && (GamepadFocus.IsDescendantOf(_focusedElement, HeroAreaGrid)
                        || GamepadFocus.IsDescendantOf(_focusedElement, BypassCategoryStrip)
                        || GamepadFocus.IsDescendantOf(_focusedElement, HomeHostGrid)))
                    {
                        SetFocusedElement(null, bringIntoView: false, playSound: false);
                    }
                    return;
                case GamepadAction.PrevTrigger:
                    if (IsHomeActive)
                        CycleHomeFeatured(isNext: false);
                    else
                        HandleTriggerJump(isNext: false);
                    return;
                case GamepadAction.NextTrigger:
                    if (IsHomeActive)
                        CycleHomeFeatured(isNext: true);
                    else
                        HandleTriggerJump(isNext: true);
                    return;
                case GamepadAction.ScrollUp:
                case GamepadAction.ScrollDown:
                    if (IsHomeActive)
                        TryScrollFallback(HomeScrollViewer, action, 140.0);
                    else if (IsManifestGridActive && ManifestGridHost.Visibility == Visibility.Visible)
                        TryScrollFallback(_manifestGridScrollViewer ??= FindVisualChild<ScrollViewer>(ManifestGridListBox), action, 140.0);
                    return;
                case GamepadAction.RightStickClick:
                    BigPictureSoundPlayer.PlayMove();
                    ShowToast("Refreshing...");
                    _ = SwitchTabAsync(_activeTabIndex, forceReload: true, playSound: false);
                    return;
                case GamepadAction.LeftStickClick:
                    if (IsHomeActive)
                    {
                        HomeScrollViewer.ScrollToTop();
                        SetFocusedElement(GetResolvedActiveHomeDockElement(), bringIntoView: true, playSound: true);
                    }
                    else if (_visibleGames.Count > 0)
                    {
                        SetFocusedElement(null, bringIntoView: false, playSound: false);
                        SelectIndex(0, playSound: true);
                    }
                    return;
            }

            // Home Hub 2D PS5 console navigation (Dock strip -> Bottom-Left Stage CTAs -> Explore Shelves)
            if (IsHomeActive && (_focusedElement == null || GamepadFocus.IsDescendantOf(_focusedElement, HomeHostGrid)))
            {
                if (_focusedElement == null)
                {
                    FocusHomeDefault();
                    return;
                }

                if (action == GamepadAction.Confirm)
                {
                    BigPictureSoundPlayer.PlayConfirm();
                    ActivateFocusedElement(_focusedElement);
                    return;
                }

                if (action == GamepadAction.Back)
                {
                    HomeScrollViewer.ScrollToTop();
                    SetFocusedElement(GetResolvedActiveHomeDockElement(), bringIntoView: true, playSound: true);
                    return;
                }

                bool inDock = GamepadFocus.IsDescendantOf(_focusedElement, HomeDockScrollViewer);
                bool inStage = GamepadFocus.IsDescendantOf(_focusedElement, HomeStageInfoPanel);
                bool inExplore = GamepadFocus.IsDescendantOf(_focusedElement, HomeExploreSection);

                if (inDock)
                {
                    switch (action)
                    {
                        case GamepadAction.Left:
                        case GamepadAction.Right:
                            MoveSpatialFocusInScope(HomeDockScrollViewer, action, HomeDockScrollViewer);
                            break;
                        case GamepadAction.Up:
                            HomeScrollViewer.ScrollToTop();
                            SetFocusedElement(Tab0Button, bringIntoView: false, playSound: true);
                            break;
                        case GamepadAction.Down:
                            SetFocusedElement(HomeStagePrimaryButton, bringIntoView: false, playSound: true);
                            break;
                    }
                    return;
                }

                if (inStage)
                {
                    switch (action)
                    {
                        case GamepadAction.Left:
                        case GamepadAction.Right:
                            MoveSpatialFocusInScope(HomeStageInfoPanel, action);
                            break;
                        case GamepadAction.Up:
                            HomeScrollViewer.ScrollToTop();
                            SetFocusedElement(GetResolvedActiveHomeDockElement(), bringIntoView: true, playSound: true);
                            break;
                        case GamepadAction.Down:
                            if (HomeExploreSection.Visibility == Visibility.Visible)
                            {
                                var exploreItems = GamepadFocus.CollectFocusableElements(HomeExploreSection, this);
                                if (exploreItems.Count > 0)
                                    SetFocusedElement(exploreItems[0].Element, bringIntoView: true, playSound: true);
                            }
                            break;
                    }
                    return;
                }

                if (inExplore)
                {
                    switch (action)
                    {
                        case GamepadAction.Left:
                        case GamepadAction.Right:
                        case GamepadAction.Down:
                            MoveSpatialFocusInScope(HomeExploreSection, action, HomeScrollViewer);
                            break;
                        case GamepadAction.Up:
                            if (!MoveSpatialFocusInScope(HomeExploreSection, GamepadAction.Up, HomeScrollViewer))
                            {
                                HomeScrollViewer.ScrollToTop();
                                SetFocusedElement(HomeStagePrimaryButton, bringIntoView: false, playSound: true);
                            }
                            break;
                    }
                    return;
                }

                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                    case GamepadAction.Down:
                        MoveSpatialFocusInScope(HomeHostGrid, action, HomeScrollViewer);
                        break;
                    case GamepadAction.Up:
                        if (!MoveSpatialFocusInScope(HomeHostGrid, action, HomeScrollViewer))
                        {
                            HomeScrollViewer.ScrollToTop();
                            SetFocusedElement(Tab0Button, bringIntoView: false, playSound: true);
                        }
                        break;
                }
                return;
            }

            // Carousel / 2D Manifest Grid state (_focusedElement == null) when games exist; B/Back never exits Big Picture
            if (_focusedElement == null && _visibleGames.Count > 0)
            {
                if (IsManifestGridActive && ManifestGridHost.Visibility == Visibility.Visible)
                {
                    switch (action)
                    {
                        case GamepadAction.Left:
                            MoveSelection(-1);
                            break;
                        case GamepadAction.Right:
                            MoveSelection(1);
                            break;
                        case GamepadAction.Down:
                            if (_selectedIndex + ManifestGridColumns < _visibleGames.Count)
                                MoveSelection(ManifestGridColumns);
                            else if ((_selectedIndex / ManifestGridColumns) < ((_visibleGames.Count - 1) / ManifestGridColumns))
                                SelectIndex(_visibleGames.Count - 1, playSound: true);
                            break;
                        case GamepadAction.Up:
                            if (_selectedIndex >= ManifestGridColumns)
                                MoveSelection(-ManifestGridColumns);
                            else
                                FocusNearestTopBarElementFromCarousel();
                            break;
                        case GamepadAction.Confirm:
                            BigPictureSoundPlayer.PlayConfirm();
                            ExecutePrimaryAction();
                            break;
                        case GamepadAction.Back:
                            if (!string.IsNullOrWhiteSpace(BigPictureSearchBox.Text) || !string.Equals(_activeCategoryFilter, "All", StringComparison.OrdinalIgnoreCase))
                            {
                                ResetFilterButton_Click(this, new RoutedEventArgs());
                                BigPictureSoundPlayer.PlayBack();
                            }
                            else if (_selectedIndex > 0)
                            {
                                SelectIndex(0, playSound: true);
                            }
                            break;
                    }
                    return;
                }

                switch (action)
                {
                    case GamepadAction.Left:
                        MoveSelection(-1);
                        break;
                    case GamepadAction.Right:
                        MoveSelection(1);
                        break;
                    case GamepadAction.Up:
                        if (BypassCategoryScroller.Visibility == Visibility.Visible)
                            FocusNearestBypassCategoryFromCarousel();
                        else
                            FocusNearestTopBarElementFromCarousel();
                        break;
                    case GamepadAction.Down:
                        SetFocusedElement(PrimaryActionButton, bringIntoView: false, playSound: true);
                        break;
                    case GamepadAction.Confirm:
                        BigPictureSoundPlayer.PlayConfirm();
                        ExecutePrimaryAction();
                        break;
                    case GamepadAction.Back:
                        if (!string.IsNullOrWhiteSpace(BigPictureSearchBox.Text) || !string.Equals(_activeCategoryFilter, "All", StringComparison.OrdinalIgnoreCase))
                        {
                            ResetFilterButton_Click(this, new RoutedEventArgs());
                            BigPictureSoundPlayer.PlayBack();
                        }
                        else if (_selectedIndex > 0)
                        {
                            SelectIndex(0, playSound: true);
                        }
                        break;
                }
                return;
            }

            if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, BypassCategoryStrip))
            {
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                        MoveSpatialFocusInScope(BypassCategoryStrip, action);
                        break;
                    case GamepadAction.Up:
                        FocusNearestTopBarElementFromCarousel();
                        break;
                    case GamepadAction.Down:
                        if (_visibleGames.Count > 0)
                            SetFocusedElement(null, bringIntoView: false, playSound: true);
                        else
                            SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: true);
                        break;
                    case GamepadAction.Confirm:
                        BigPictureSoundPlayer.PlayConfirm();
                        ActivateFocusedElement(_focusedElement);
                        break;
                    case GamepadAction.Back:
                        if (_visibleGames.Count > 0)
                        {
                            SetFocusedElement(null, bringIntoView: false, playSound: false);
                            BigPictureSoundPlayer.PlayBack();
                        }
                        break;
                }
                return;
            }

            if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, TopBarGrid))
            {
                switch (action)
                {
                    case GamepadAction.Left:
                    case GamepadAction.Right:
                        MoveSpatialFocusInScope(TopBarGrid, action);
                        break;
                    case GamepadAction.Down:
                        if (IsHomeActive)
                            FocusHomeDefault(playSound: true);
                        else if (BypassCategoryScroller.Visibility == Visibility.Visible)
                            FocusNearestBypassCategoryFromCarousel();
                        else if (_visibleGames.Count > 0)
                            SetFocusedElement(null, bringIntoView: false, playSound: true);
                        else
                            SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: true);
                        break;
                    case GamepadAction.Confirm:
                        BigPictureSoundPlayer.PlayConfirm();
                        ActivateFocusedElement(_focusedElement);
                        break;
                    case GamepadAction.Back:
                        if (IsHomeActive)
                        {
                            FocusHomeDefault(playSound: false);
                            BigPictureSoundPlayer.PlayBack();
                        }
                        else if (_visibleGames.Count > 0)
                        {
                            SetFocusedElement(null, bringIntoView: false, playSound: false);
                            BigPictureSoundPlayer.PlayBack();
                        }
                        break;
                }
                return;
            }

            // Hero CTA / EmptyState area
            if (_focusedElement == null && _visibleGames.Count == 0)
            {
                SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
            }

            switch (action)
            {
                case GamepadAction.Left:
                case GamepadAction.Right:
                    MoveSpatialFocusInScope(HeroAreaGrid, action);
                    break;
                case GamepadAction.Up:
                    if (_visibleGames.Count > 0)
                        SetFocusedElement(null, bringIntoView: false, playSound: true);
                    else
                        FocusNearestTopBarElementFromCarousel();
                    break;
                case GamepadAction.Confirm:
                    if (_focusedElement != null)
                    {
                        BigPictureSoundPlayer.PlayConfirm();
                        ActivateFocusedElement(_focusedElement);
                    }
                    break;
                case GamepadAction.Back:
                    if (_visibleGames.Count > 0)
                    {
                        SetFocusedElement(null, bringIntoView: false, playSound: false);
                        BigPictureSoundPlayer.PlayBack();
                    }
                    break;
            }
        }

        private void FocusNearestTopBarElementFromCarousel()
        {
            var topCandidates = GamepadFocus.CollectFocusableElements(TopBarGrid, this);
            if (topCandidates.Count == 0)
                return;

            double targetX = ActualWidth > 0 ? ActualWidth * 0.25 : 240.0;
            if (_selectedIndex >= 0 && _selectedIndex < _visibleGames.Count)
            {
                if (GamesListBox.ItemContainerGenerator.ContainerFromIndex(_selectedIndex) is FrameworkElement tileContainer
                    && GamepadFocus.TryGetBoundsRelativeTo(tileContainer, this, out var tileRect))
                {
                    targetX = tileRect.CenterX;
                }
                else
                {
                    Button activeTab = _activeTabIndex switch
                    {
                        TabLibrary => Tab1Button,
                        TabManifestOrCatalog => Tab2Button,
                        TabBypassOrTrending => Tab3Button,
                        TabOnlineFixOrSoon => Tab4Button,
                        _ => Tab0Button
                    };
                    if (GamepadFocus.TryGetBoundsRelativeTo(activeTab, this, out var tabRect))
                        targetX = tabRect.CenterX;
                }
            }

            var spatial = new List<SpatialCandidate>(topCandidates.Count);
            for (int i = 0; i < topCandidates.Count; i++)
                spatial.Add(new SpatialCandidate(i, topCandidates[i].Bounds));

            int pick = SpatialFocusEngine.FindClosestByCenterX(targetX, spatial);
            if (pick >= 0 && pick < topCandidates.Count)
                SetFocusedElement(topCandidates[pick].Element, bringIntoView: false, playSound: true);
        }

        private void FocusNearestBypassCategoryFromCarousel()
        {
            var pills = GamepadFocus.CollectFocusableElements(BypassCategoryStrip, this);
            if (pills.Count == 0)
            {
                FocusNearestTopBarElementFromCarousel();
                return;
            }

            foreach (var p in pills)
            {
                if (p.Element is Button b && Equals(b.Tag, "Selected"))
                {
                    SetFocusedElement(b, bringIntoView: true, playSound: true);
                    return;
                }
            }

            SetFocusedElement(pills[0].Element, bringIntoView: true, playSound: true);
        }

        private ScrollViewer? GetActiveDetailScrollViewer()
        {
            if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, DetailOverlay))
            {
                DependencyObject? cur = VisualTreeHelper.GetParent(_focusedElement);
                while (cur != null && !ReferenceEquals(cur, DetailOverlay))
                {
                    if (cur is ScrollViewer sv && sv.ScrollableHeight > 0.5)
                        return sv;
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }

            if (ManifestDetailHost.Visibility == Visibility.Visible)
                return ManifestDetailScroll;
            if (RecompDetailHost.Visibility == Visibility.Visible)
                return RecompDetailScroll;
            return FindVisualChild<ScrollViewer>(EmbeddedDetailHost);
        }

        private void OnInlineProgressChanged(InlineProgressSnapshot snap)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => ApplyInlineProgress(snap)));
                return;
            }
            ApplyInlineProgress(snap);
        }

        private void ApplyInlineProgress(InlineProgressSnapshot snap)
        {
            _inlineProgressClearTimer?.Stop();

            if (!snap.IsVisible)
            {
                _inlinePauseAction = null;
                _inlineCancelAction = null;
                CollapseAllInlineProgressPanels();
                return;
            }

            _inlinePauseAction = snap.OnPauseResume;
            _inlineCancelAction = snap.OnCancel;

            bool toManifest = _isDetailOpen && ManifestDetailHost.Visibility == Visibility.Visible;
            bool toFeature = _isDetailOpen && BigPictureFeatureHost.Visibility == Visibility.Visible;

            HeroInlineProgressPanel.Visibility = (!toManifest && !toFeature) ? Visibility.Visible : Visibility.Collapsed;
            ManifestDetailProgressPanel.Visibility = toManifest ? Visibility.Visible : Visibility.Collapsed;
            FeatureInlineProgressPanel.Visibility = toFeature ? Visibility.Visible : Visibility.Collapsed;

            string statusText = string.IsNullOrWhiteSpace(snap.Status) ? snap.Title : snap.Status;
            Brush statusBrush = snap.IsSuccess
                ? CreateFrozenBrush(255, 52, 211, 153)
                : (snap.IsError ? CreateFrozenBrush(255, 248, 113, 113) : CreateFrozenBrush(255, 248, 250, 252));
            string percentText = snap.ShowProgressBar && !snap.IsResult
                ? (snap.IsIndeterminate ? "..." : $"{Math.Round(snap.Percent)}%")
                : string.Empty;
            Visibility detailVis = string.IsNullOrWhiteSpace(snap.Detail) ? Visibility.Collapsed : Visibility.Visible;
            Visibility barVis = snap.ShowProgressBar && !snap.IsResult ? Visibility.Visible : Visibility.Collapsed;
            Visibility controlsVis = (snap.CanPauseResume || snap.CanCancel) ? Visibility.Visible : Visibility.Collapsed;
            Visibility pauseVis = snap.CanPauseResume ? Visibility.Visible : Visibility.Collapsed;
            Visibility cancelVis = snap.CanCancel ? Visibility.Visible : Visibility.Collapsed;
            string pauseText = snap.IsPaused ? "Resume" : "Pause";

            if (!toManifest && !toFeature)
            {
                HeroInlineStatusText.Text = statusText;
                HeroInlineStatusText.Foreground = statusBrush;
                HeroInlineDetailText.Text = snap.Detail;
                HeroInlineDetailText.Visibility = detailVis;
                HeroInlinePercentText.Text = percentText;
                HeroInlineProgressBar.Visibility = barVis;
                HeroInlineProgressBar.IsIndeterminate = snap.IsIndeterminate;
                HeroInlineProgressBar.Value = snap.Percent;
                HeroInlineControlsPanel.Visibility = controlsVis;
                HeroInlinePauseButton.Visibility = pauseVis;
                HeroInlinePauseButton.Content = pauseText;
                HeroInlineCancelButton.Visibility = cancelVis;
            }
            else if (toManifest)
            {
                ManifestDetailInlineStatusText.Text = statusText;
                ManifestDetailInlineStatusText.Foreground = statusBrush;
                ManifestDetailInlineDetailText.Text = snap.Detail;
                ManifestDetailInlineDetailText.Visibility = detailVis;
                ManifestDetailInlinePercentText.Text = percentText;
                ManifestDetailInlineProgressBar.Visibility = barVis;
                ManifestDetailInlineProgressBar.IsIndeterminate = snap.IsIndeterminate;
                ManifestDetailInlineProgressBar.Value = snap.Percent;
                ManifestDetailInlineControlsPanel.Visibility = controlsVis;
                ManifestDetailInlinePauseButton.Visibility = pauseVis;
                ManifestDetailInlinePauseButton.Content = pauseText;
                ManifestDetailInlineCancelButton.Visibility = cancelVis;
            }
            else
            {
                FeatureInlineStatusText.Text = statusText;
                FeatureInlineStatusText.Foreground = statusBrush;
                FeatureInlineDetailText.Text = snap.Detail;
                FeatureInlineDetailText.Visibility = detailVis;
                FeatureInlinePercentText.Text = percentText;
                FeatureInlineProgressBar.Visibility = barVis;
                FeatureInlineProgressBar.IsIndeterminate = snap.IsIndeterminate;
                FeatureInlineProgressBar.Value = snap.Percent;
                FeatureInlineControlsPanel.Visibility = controlsVis;
                FeatureInlinePauseButton.Visibility = pauseVis;
                FeatureInlinePauseButton.Content = pauseText;
                FeatureInlineCancelButton.Visibility = cancelVis;
            }

            if (snap.IsResult)
            {
                if (!string.IsNullOrWhiteSpace(snap.Status))
                    ShowToast(snap.Status);

                if (_inlineProgressClearTimer == null)
                {
                    _inlineProgressClearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.6) };
                    _inlineProgressClearTimer.Tick += (_, _) =>
                    {
                        _inlineProgressClearTimer.Stop();
                        CollapseAllInlineProgressPanels();
                    };
                }
                _inlineProgressClearTimer.Stop();
                _inlineProgressClearTimer.Start();
            }
        }

        private void CollapseAllInlineProgressPanels()
        {
            HeroInlineProgressPanel.Visibility = Visibility.Collapsed;
            ManifestDetailProgressPanel.Visibility = Visibility.Collapsed;
            FeatureInlineProgressPanel.Visibility = Visibility.Collapsed;
        }

        private void InlineProgressPauseButton_Click(object sender, RoutedEventArgs e) => _inlinePauseAction?.Invoke();

        private void InlineProgressCancelButton_Click(object sender, RoutedEventArgs e) => _inlineCancelAction?.Invoke();

        private void RefreshCarouselItemFocusState()
        {
            bool carouselHasFocus = _focusedElement == null
                && !_isDetailOpen
                && !_isOptionsOpen
                && !_isSystemMenuOpen
                && !_isSearchOpen
                && !_isPickerOpen
                && !VirtualKeyboardOverlay.IsOpen
                && BigPictureMediaOverlay.Visibility != Visibility.Visible;

            if (SelectedItem != null)
                SelectedItem.IsFocused = carouselHasFocus;
        }

        private void SetFocusedElement(FrameworkElement? element, bool bringIntoView = true, bool playSound = false)
        {
            _focusedElement = element;
            RefreshCarouselItemFocusState();

            if (playSound)
                BigPictureSoundPlayer.PlayMove();

            if (element != null && bringIntoView)
                GamepadFocus.BringElementIntoView(element);

            if (IsHomeActive && element != null)
            {
                if (ReferenceEquals(element, HomeSpotlightDockTile))
                {
                    if (!_isHomeSpotlightSelected)
                        SelectHomeSpotlightOnStage(animateStage: true);
                }
                else if (GamepadFocus.IsDescendantOf(element, HomeDockScrollViewer)
                         && element.DataContext is BigPictureGameItem dockItem)
                {
                    if (_isHomeSpotlightSelected || !ReferenceEquals(_activeHomeStageItem, dockItem) || !ReferenceEquals(_activeHomeDockElement, element))
                        SelectHomeDockItemOnStage(dockItem, element, animateStage: true);
                }
                else if (element.DataContext is BigPictureGameItem homeCardItem)
                {
                    if (_isHomeSpotlightSelected || !ReferenceEquals(_activeHomeStageItem, homeCardItem))
                        SelectHomeExploreItemOnStage(homeCardItem, animateStage: true);
                    else
                        StopHomeFeaturedAutoAdvance();
                }
            }

            UpdateFocusHighlightVisual();
            if (element != null && bringIntoView)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateFocusHighlightVisual));
            }
        }

        private void FocusFirstInScope(DependencyObject scopeRoot, FrameworkElement? fallback = null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var items = GamepadFocus.CollectFocusableElements(scopeRoot, this);
                if (items.Count > 0)
                    SetFocusedElement(items[0].Element, bringIntoView: true, playSound: false);
                else if (fallback != null && fallback.IsVisible)
                    SetFocusedElement(fallback, bringIntoView: false, playSound: false);
            }));
        }

        private void UpdateFocusHighlightVisual() => UpdateFocusHighlightVisual(animateGlide: true);

        private bool TryComputeHighlightRect(FrameworkElement target, out double left, out double top, out double width, out double height)
        {
            left = 0;
            top = 0;
            width = 0;
            height = 0;
            if (!GamepadFocus.TryGetBoundsRelativeTo(target, this, out var rect) || rect.IsEmpty)
                return false;

            left = Math.Max(0.0, rect.Left - 4.0);
            top = Math.Max(0.0, rect.Top - 4.0);
            double right = ActualWidth > 0.0 ? Math.Min(ActualWidth, rect.Right + 4.0) : rect.Right + 4.0;
            double bottom = ActualHeight > 0.0 ? Math.Min(ActualHeight, rect.Bottom + 4.0) : rect.Bottom + 4.0;
            width = Math.Max(8.0, right - left);
            height = Math.Max(8.0, bottom - top);
            return true;
        }

        private void OnWindowLayoutUpdated(object? sender, EventArgs e) => SyncFocusHighlightIfChanged();

        private void OnFocusTrackRendering(object? sender, EventArgs e) => SyncFocusHighlightIfChanged();

        private Action BeginFocusTrackForAnimation()
        {
            if (_focusTrackActiveCount++ == 0)
                CompositionTarget.Rendering += OnFocusTrackRendering;

            bool released = false;
            return () =>
            {
                if (released)
                    return;
                released = true;
                if (_focusTrackActiveCount > 0 && --_focusTrackActiveCount == 0)
                    CompositionTarget.Rendering -= OnFocusTrackRendering;
                UpdateFocusHighlightVisual(animateGlide: false);
            };
        }

        private void SyncFocusHighlightIfChanged()
        {
            if (_focusedElement == null && FocusHighlightOuter.Visibility != Visibility.Visible)
                return;

            if (_focusedElement == null
                || !GamepadFocus.IsVisibleInViewport(_focusedElement, this)
                || !TryComputeHighlightRect(_focusedElement, out double left, out double top, out double width, out double height))
            {
                if (FocusHighlightOuter.Visibility == Visibility.Visible)
                    UpdateFocusHighlightVisual(animateGlide: false);
                return;
            }

            if (_lastHighlightVisible
                && ReferenceEquals(_lastHighlightElement, _focusedElement)
                && Math.Abs(left - _lastHighlightLeft) < 0.5
                && Math.Abs(top - _lastHighlightTop) < 0.5
                && Math.Abs(width - _lastHighlightWidth) < 0.5
                && Math.Abs(height - _lastHighlightHeight) < 0.5)
            {
                return;
            }

            UpdateFocusHighlightVisual(animateGlide: false);
        }

        private void UpdateFocusHighlightVisual(bool animateGlide)
        {
            if (_focusedElement == null
                || !GamepadFocus.IsVisibleInViewport(_focusedElement, this)
                || !TryComputeHighlightRect(_focusedElement, out double left, out double top, out double width, out double height))
            {
                FocusHighlightOuter.Visibility = Visibility.Collapsed;
                _lastAnimatedFocusElement = null;
                _lastHighlightVisible = false;
                _lastHighlightElement = null;
                if (_focusPulseActive)
                {
                    FocusHighlightOuter.BeginAnimation(OpacityProperty, null);
                    _focusPulseActive = false;
                }
                BigPictureMotion.StopCanvasRectAnimations(FocusHighlightOuter);
                return;
            }

            double baseRadius = GamepadFocus.ResolveCornerRadius(_focusedElement);
            double outerRadius = Math.Max(6.0, baseRadius + 3.0);
            double innerRadius = Math.Max(4.0, outerRadius - 2.0);
            FocusHighlightOuter.CornerRadius = new CornerRadius(outerRadius);
            FocusHighlightInner.CornerRadius = new CornerRadius(innerRadius);

            bool wasCollapsed = FocusHighlightOuter.Visibility != Visibility.Visible;
            if (wasCollapsed)
            {
                BigPictureMotion.StopCanvasRectAnimations(FocusHighlightOuter);
                Canvas.SetLeft(FocusHighlightOuter, left);
                Canvas.SetTop(FocusHighlightOuter, top);
                FocusHighlightOuter.Width = width;
                FocusHighlightOuter.Height = height;
                FocusHighlightOuter.Visibility = Visibility.Visible;
                BigPictureMotion.Fade(FocusHighlightOuter, 0.0, 1.0, 110, onCompleted: StartFocusHaloPulse);
            }
            else if (animateGlide && !ReferenceEquals(_lastAnimatedFocusElement, _focusedElement))
            {
                BigPictureMotion.GlideCanvasRect(FocusHighlightOuter, left, top, width, height, 145);
                if (!_focusPulseActive)
                    StartFocusHaloPulse();
            }
            else
            {
                BigPictureMotion.StopCanvasRectAnimations(FocusHighlightOuter);
                Canvas.SetLeft(FocusHighlightOuter, left);
                Canvas.SetTop(FocusHighlightOuter, top);
                FocusHighlightOuter.Width = width;
                FocusHighlightOuter.Height = height;
                if (!_focusPulseActive)
                    StartFocusHaloPulse();
            }

            _lastAnimatedFocusElement = _focusedElement;
            _lastHighlightVisible = true;
            _lastHighlightElement = _focusedElement;
            _lastHighlightLeft = left;
            _lastHighlightTop = top;
            _lastHighlightWidth = width;
            _lastHighlightHeight = height;
            _lastHighlightRadius = outerRadius;
        }

        private void StartFocusHaloPulse()
        {
            if (FocusHighlightOuter.Visibility != Visibility.Visible)
                return;

            _focusPulseActive = true;
            var pulse = new DoubleAnimation(1.0, 0.78, TimeSpan.FromMilliseconds(1350))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            FocusHighlightOuter.BeginAnimation(OpacityProperty, pulse, HandoffBehavior.SnapshotAndReplace);
        }

        private bool MoveSpatialFocusInScope(DependencyObject scopeRoot, GamepadAction direction, ScrollViewer? fallbackScrollViewer = null)
        {
            bool isHorizontal = direction == GamepadAction.Left || direction == GamepadAction.Right;
            bool isVertical = direction == GamepadAction.Up || direction == GamepadAction.Down;
            if (!isHorizontal && !isVertical)
                return false;

            ScrollViewer? allowedHoriz = isHorizontal
                ? GamepadFocus.FindAncestorHorizontalScrollViewer(_focusedElement)
                : null;

            var discovered = GamepadFocus.CollectFocusableElements(
                scopeRoot,
                this,
                clipHiddenInHorizontalScrollers: isVertical,
                allowedHorizontalScroller: allowedHoriz);

            if (discovered.Count == 0)
            {
                return fallbackScrollViewer != null && isVertical && TryScrollFallback(fallbackScrollViewer, direction);
            }

            if (fallbackScrollViewer != null
                && _focusedElement != null
                && direction == GamepadAction.Up
                && GamepadFocus.IsScrolledAboveViewport(_focusedElement, fallbackScrollViewer)
                && fallbackScrollViewer.VerticalOffset > 0.5)
            {
                TryScrollFallback(fallbackScrollViewer, GamepadAction.Up);
                return true;
            }

            int currentIdx = _focusedElement != null
                ? discovered.FindIndex(c => ReferenceEquals(c.Element, _focusedElement))
                : -1;

            if (currentIdx < 0)
            {
                FrameworkElement pick = direction == GamepadAction.Up
                    ? discovered[^1].Element
                    : discovered[0].Element;
                SetFocusedElement(pick, bringIntoView: true, playSound: true);
                return true;
            }

            var candidates = new List<SpatialCandidate>(discovered.Count - 1);
            for (int i = 0; i < discovered.Count; i++)
            {
                if (i == currentIdx) continue;
                candidates.Add(new SpatialCandidate(i, discovered[i].Bounds));
            }

            int nextIdx = SpatialFocusEngine.FindNext(discovered[currentIdx].Bounds, candidates, direction);
            if (nextIdx >= 0 && nextIdx < discovered.Count)
            {
                SetFocusedElement(discovered[nextIdx].Element, bringIntoView: true, playSound: true);
                return true;
            }

            if (fallbackScrollViewer != null && isVertical)
                return TryScrollFallback(fallbackScrollViewer, direction);

            return false;
        }

        private bool TryScrollFallback(ScrollViewer? sv, GamepadAction direction, double step = 220.0)
        {
            if (sv == null || sv.ScrollableHeight <= 0.5)
                return false;

            bool isDown = direction is GamepadAction.Down or GamepadAction.ScrollDown or GamepadAction.NextTrigger;
            bool isUp = direction is GamepadAction.Up or GamepadAction.ScrollUp or GamepadAction.PrevTrigger;
            if (!isDown && !isUp)
                return false;

            double delta = isDown ? step : -step;
            double next = Math.Clamp(sv.VerticalOffset + delta, 0.0, sv.ScrollableHeight);
            if (Math.Abs(next - sv.VerticalOffset) < 0.5)
                return false;

            sv.ScrollToVerticalOffset(next);
            UpdateFocusHighlightVisual();
            return true;
        }

        private void ActivateFocusedElement(FrameworkElement element)
        {
            if (element == null || !element.IsEnabled)
                return;

            if (ReferenceEquals(element, TopWorkspacePill))
            {
                SwitchWorkspace(!_isRecompWorkspace);
                return;
            }
            if (ReferenceEquals(element, TopSearchPill))
            {
                OpenSearchOverlay();
                return;
            }
            if (ReferenceEquals(element, AudioTogglePill))
            {
                ToggleUiSounds();
                return;
            }
            if (ReferenceEquals(element, TopSteamDownloadPill))
            {
                OpenSteamDownloadsFromUi();
                return;
            }
            if (ReferenceEquals(element, TopSteamPill))
            {
                HandleSteamPillAction();
                return;
            }
            if (ReferenceEquals(element, TopProfilePill))
            {
                OpenSystemMenuOverlay();
                return;
            }
            if (element is Border row
                && (ReferenceEquals(row, OptPlayRow)
                    || ReferenceEquals(row, OptSecondaryRow)
                    || ReferenceEquals(row, OptOpenFolderRow)
                    || ReferenceEquals(row, OptSortRow)
                    || ReferenceEquals(row, OptCategoryRow)
                    || ReferenceEquals(row, OptRefreshRow)
                    || ReferenceEquals(row, OptSoundRow)
                    || ReferenceEquals(row, OptRemoveGameRow)))
            {
                ExecuteOptionsRow(row);
                return;
            }
            if (element is Border sysRow && GamepadFocus.IsDescendantOf(sysRow, SystemMenuOverlay))
            {
                ExecuteSystemMenuRow(sysRow);
                return;
            }
            if (element is TextBox tb)
            {
                OpenVirtualKeyboard(tb, ResolveTextBoxPromptTitle(tb));
                return;
            }
            if (element.DataContext is BigPictureMediaItem media)
            {
                _ = OpenBigPictureMediaItemAsync(media);
                return;
            }
            if (element.DataContext is ManifestFile similarFile)
            {
                ShowManifestDetail(similarFile);
                return;
            }

            GamepadFocus.ActivateStandardControl(element);
        }

        private string ResolveTextBoxPromptTitle(TextBox tb)
        {
            if (ReferenceEquals(tb, BigPictureSearchBox)) return "Search Games";
            if (string.Equals(tb.Name, "RequestUrlTextBox", StringComparison.Ordinal)) return "Steam AppID or Store URL";
            if (string.Equals(tb.Name, "DisplayNameTextBox", StringComparison.Ordinal)) return "Display Name";
            if (string.Equals(tb.Name, "BioTextBox", StringComparison.Ordinal)) return "Profile Bio";
            if (string.Equals(tb.Name, "ChangelogSearchBox", StringComparison.Ordinal)) return "Filter Changelog";
            if (string.Equals(tb.Name, "NexusApiKeyBox", StringComparison.Ordinal)) return "NexusMods API Key";
            if (string.Equals(tb.Name, "NexusArchiveTargetDirBox", StringComparison.Ordinal)) return "Target Subfolder";
            if (string.Equals(tb.Name, "SearchBox", StringComparison.Ordinal)) return "Search";
            return "Text Input";
        }

        private void OpenVirtualKeyboard(TextBox target, string? title = null)
        {
            if (target == null) return;
            _preKeyboardFocusElement = _focusedElement ?? target;
            FocusHighlightOuter.Visibility = Visibility.Collapsed;
            VirtualKeyboardOverlay.Open(target, title, _currentGlyphStyle);
            RefreshCarouselItemFocusState();
        }

        private void OnVirtualKeyboardClosed(TextBox? target)
        {
            RefreshCarouselItemFocusState();
            if (_isSearchOpen)
            {
                BigPictureSearchBox.Focus();
                BigPictureSearchBox.CaretIndex = BigPictureSearchBox.Text?.Length ?? 0;
                SetFocusedElement(BigPictureSearchBox, bringIntoView: false, playSound: false);
            }
            else if (target != null && target.IsVisible && target.IsEnabled)
            {
                SetFocusedElement(target, bringIntoView: true, playSound: false);
            }
            else if (_preKeyboardFocusElement != null && _preKeyboardFocusElement.IsVisible && _preKeyboardFocusElement.IsEnabled)
            {
                SetFocusedElement(_preKeyboardFocusElement, bringIntoView: false, playSound: false);
            }
            _preKeyboardFocusElement = null;
            Focus();
        }

        #endregion

        #region Workspace-Separated Data Loading & Windowed Covers

        private async Task SwitchTabAsync(int tabIndex, bool forceReload, bool playSound)
        {
            tabIndex = Math.Clamp(tabIndex, 0, TabCount - 1);
            if (!forceReload && tabIndex == _activeTabIndex && _tabItemsCache.ContainsKey(tabIndex))
                return;

            int prevTab = _previousTabIndex;
            _activeTabIndex = tabIndex;
            if (playSound)
                BigPictureSoundPlayer.PlayMove();

            UpdateTabButtonVisuals();

            if (!IsHomeActive)
            {
                StopHomeFeaturedAutoAdvance();
                _homeHeroCts?.Cancel();
                _homeLogoCts?.Cancel();
            }

            _tabLoadCts?.Cancel();
            _tabLoadCts = new CancellationTokenSource();
            var ct = _tabLoadCts.Token;

            _coverBatchCts?.Cancel();
            _coverBatchCts = new CancellationTokenSource();
            _inFlightCoverIds.Clear();
            _lastScrollPreloadIndex = -1;
            _activeCategoryFilter = "All";
            _sortModeIndex = _tabSortModes.TryGetValue(tabIndex, out int savedSort) ? savedSort : GetDefaultSortForTab(tabIndex);
            if (forceReload)
                _portraitLoadedIds.Clear();

            UpdatePresentationLayoutMode();

            if (prevTab >= 0 && prevTab != tabIndex)
            {
                double dir = tabIndex > prevTab ? 1.0 : -1.0;
                if (IsHomeActive)
                {
                    BigPictureMotion.SlideFadeIn(HomeHostGrid, dir * 24, 0, 195, fromOpacity: 0.78, onCompleted: BeginFocusTrackForAnimation());
                }
                else if (ManifestGridHost.Visibility == Visibility.Visible)
                {
                    BigPictureMotion.SlideFadeIn(ManifestGridHost, dir * 22, 0, 180, fromOpacity: 0.78, onCompleted: BeginFocusTrackForAnimation());
                }
                else
                {
                    BigPictureMotion.SlideFadeIn(CarouselHostGrid, dir * 22, 0, 180, fromOpacity: 0.78, onCompleted: BeginFocusTrackForAnimation());
                    BigPictureMotion.SlideFadeIn(HeroAreaGrid, dir * 16, 0, 195, fromOpacity: 0.78, onCompleted: BeginFocusTrackForAnimation());
                }
            }
            _previousTabIndex = tabIndex;

            if (IsHomeActive)
            {
                EmptyStatePanel.Visibility = Visibility.Collapsed;
                TabLoadingText.Visibility = Visibility.Collapsed;
                await LoadHomeHubAsync(forceReload, ct);
                return;
            }

            string? pendingSelect = _pendingSwitchSelectId;
            _pendingSwitchSelectId = null;

            if (!forceReload && _tabItemsCache.TryGetValue(tabIndex, out var cachedList))
            {
                TabLoadingText.Visibility = Visibility.Collapsed;
                _activeTabSourceGames.Clear();
                _activeTabSourceGames.AddRange(cachedList);
                RebuildAvailableCategories();
                ApplyFilterAndSelect(preserveSelectionId: pendingSelect);
                return;
            }

            TabLoadingText.Visibility = Visibility.Visible;
            _activeTabSourceGames.Clear();
            _visibleGames.Clear();
            _manifestGridRows.Clear();
            _availableCategories = new List<string> { "All" };
            UpdateBypassCategoryStrip();
            CarouselCounterText.Text = "0 / 0";

            try
            {
                List<BigPictureGameItem> loaded = _isRecompWorkspace
                    ? await LoadRecompTabAsync(tabIndex, forceReload, ct)
                    : await LoadLuaManagerTabAsync(tabIndex, forceReload, ct);

                if (ct.IsCancellationRequested || tabIndex != _activeTabIndex)
                    return;

                _tabItemsCache[tabIndex] = loaded;
                _activeTabSourceGames.Clear();
                _activeTabSourceGames.AddRange(loaded);
                RebuildAvailableCategories();
                ApplyFilterAndSelect(preserveSelectionId: pendingSelect);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] SwitchTabAsync({tabIndex}) error: {ex.Message}");
                ShowToast("Failed to load section");
            }
            finally
            {
                if (tabIndex == _activeTabIndex)
                    TabLoadingText.Visibility = Visibility.Collapsed;
            }
        }

        private async Task<List<BigPictureGameItem>> LoadLuaManagerTabAsync(int tabIndex, bool forceRefresh, CancellationToken ct)
        {
            return tabIndex switch
            {
                TabLibrary => await LoadSteamLibraryItemsAsync(forceRefresh),
                TabManifestOrCatalog => await LoadManifestTabItemsAsync(forceRefresh, ct),
                TabBypassOrTrending => await LoadBypassTabItemsAsync(forceRefresh, ct),
                TabOnlineFixOrSoon => await LoadOnlineFixTabItemsAsync(forceRefresh, ct),
                _ => new List<BigPictureGameItem>()
            };
        }

        private async Task<List<BigPictureGameItem>> LoadRecompTabAsync(int tabIndex, bool forceRefresh, CancellationToken ct)
        {
            var installedList = await Task.Run(() => RecompService.LoadInstalledRecomps(), ct);
            List<RecompApp> catalog = new();
            try { catalog = await RecompService.GetCatalogAsync(forceRefresh, ct); } catch { }

            var catalogById = catalog.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
            var installedById = installedList.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

            if (tabIndex == TabLibrary)
            {
                return installedList
                    .OrderByDescending(i => i.LastPlayed ?? i.InstalledAt)
                    .Select(recomp =>
                    {
                        catalogById.TryGetValue(recomp.Id, out var meta);
                        return new BigPictureGameItem
                        {
                            Id = $"recomp_{recomp.Id}",
                            Title = string.IsNullOrWhiteSpace(recomp.Name) ? recomp.Id : recomp.Name,
                            IsRecomp = true,
                            SourceLabel = "RECOMP",
                            Genre = string.IsNullOrWhiteSpace(meta?.Genre) ? "RECOMP" : meta.Genre.ToUpperInvariant(),
                            MetaBadge = !string.IsNullOrWhiteSpace(recomp.OriginDisplayName)
                                ? recomp.OriginDisplayName
                                : (meta?.OriginDisplayName ?? "PC PORT"),
                            Description = meta?.Blurb ?? $"Installed at {recomp.InstallPath}",
                            IsInstalled = true,
                            InstallPath = recomp.InstallPath,
                            CoverUrl = !string.IsNullOrWhiteSpace(recomp.CoverUrl) ? recomp.CoverUrl : meta?.CoverUrl,
                            HeroUrl = meta?.HeroUrl,
                            LogoUrl = meta?.LogoUrl,
                            PrimaryActionKind = "Play",
                            StatusBadgeLabel = "Installed",
                            RecompInstalledEntry = recomp,
                            RecompAppEntry = meta
                        };
                    })
                    .ToList();
            }

            if (tabIndex == TabBypassOrTrending)
            {
                var trending = await RecompService.GetTrendingAsync(forceRefresh, ct);
                var result = new List<BigPictureGameItem>();
                foreach (var entry in trending.OrderBy(t => t.Rank))
                {
                    if (!catalogById.TryGetValue(entry.Id, out var app) || !app.SupportsWindows)
                        continue;
                    installedById.TryGetValue(app.Id, out var installed);
                    result.Add(BuildRecompCatalogItem(app, installed, $"#{entry.Rank}  ·  {app.OriginDisplayName}"));
                }
                return result;
            }

            bool wantSoon = tabIndex == TabOnlineFixOrSoon;
            return catalog
                .Where(c => c.SupportsWindows && c.IsComingSoon == wantSoon)
                .OrderByDescending(c => installedById.ContainsKey(c.Id))
                .ThenByDescending(c => c.Downloads)
                .Select(app =>
                {
                    installedById.TryGetValue(app.Id, out var installed);
                    return BuildRecompCatalogItem(app, installed, app.OriginDisplayName);
                })
                .ToList();
        }

        #region Home Hub

        private BigPictureGameItem? _observedSpotlightCoverItem;

        private async Task<List<BigPictureGameItem>> GetOrLoadCachedTabAsync(int tabIndex, bool forceRefresh, CancellationToken ct)
        {
            if (!forceRefresh && _tabItemsCache.TryGetValue(tabIndex, out var cached))
                return cached;

            try
            {
                var loaded = _isRecompWorkspace
                    ? await LoadRecompTabAsync(tabIndex, forceRefresh, ct)
                    : await LoadLuaManagerTabAsync(tabIndex, forceRefresh, ct);

                if (!ct.IsCancellationRequested && loaded.Count > 0)
                    _tabItemsCache[tabIndex] = loaded;

                return loaded;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] Home shelf load error (tab {tabIndex}): {ex.Message}");
                return new List<BigPictureGameItem>();
            }
        }

        private async Task LoadHomeHubAsync(bool forceRefresh, CancellationToken ct)
        {
            try
            {
                HomeScrollViewer.ScrollToTop();
                HomeDockScrollViewer.ScrollToHorizontalOffset(0);
                bool hasCachedAll = !forceRefresh &&
                                    _tabItemsCache.ContainsKey(TabLibrary) &&
                                    _tabItemsCache.ContainsKey(TabManifestOrCatalog) &&
                                    _tabItemsCache.ContainsKey(TabBypassOrTrending) &&
                                    _tabItemsCache.ContainsKey(TabOnlineFixOrSoon);

                HomeLoadingText.Visibility = hasCachedAll ? Visibility.Collapsed : Visibility.Visible;

                var libTask = GetOrLoadCachedTabAsync(TabLibrary, forceRefresh, ct);
                var catTask = GetOrLoadCachedTabAsync(TabManifestOrCatalog, forceRefresh, ct);
                var tab3Task = GetOrLoadCachedTabAsync(TabBypassOrTrending, forceRefresh, ct);
                var tab4Task = GetOrLoadCachedTabAsync(TabOnlineFixOrSoon, forceRefresh, ct);
                var trendingTask = _isRecompWorkspace
                    ? Task.FromResult<IReadOnlyList<SteamTrendingEntry>>(Array.Empty<SteamTrendingEntry>())
                    : SteamTrendingService.GetTrendingGamesAsync(forceRefresh, ct);

                await Task.WhenAll(libTask, catTask, tab3Task, tab4Task, trendingTask);
                if (ct.IsCancellationRequested || !IsHomeActive)
                    return;

                var lib = libTask.Result;
                var cat = catTask.Result;
                var tab3 = tab3Task.Result;
                var tab4 = tab4Task.Result;
                var trendingSnapshot = trendingTask.Result;

                List<BigPictureGameItem> continueList;
                List<BigPictureGameItem> shelf1;
                List<BigPictureGameItem> shelf2;
                List<BigPictureGameItem> shelf3;
                List<BigPictureGameItem> featured;
                _homeTrendingByAppId.Clear();

                if (_isRecompWorkspace)
                {
                    HomeShelf1HeaderText.Text = "TRENDING THIS WEEK";
                    HomeShelf1SeeAllLabel.Text = "See All Trending";
                    HomeShelf2HeaderText.Text = "POPULAR CATALOG";
                    HomeShelf2SeeAllLabel.Text = "See All Catalog";
                    HomeShelf3HeaderText.Text = "COMING SOON";
                    HomeShelf3SeeAllLabel.Text = "See All Coming Soon";
                    HomeSpotlightDockBadgeText.Text = "TRENDING";

                    continueList = lib.Take(10).ToList();
                    shelf1 = tab3.Take(12).ToList();
                    shelf2 = cat.OrderByDescending(g => g.DownloadsCount).Take(12).ToList();
                    shelf3 = tab4.Take(12).ToList();
                    featured = (shelf1.Count > 0 ? shelf1 : cat).Take(6).ToList();
                }
                else
                {
                    HomeShelf1HeaderText.Text = "RECENTLY UPDATED";
                    HomeShelf1SeeAllLabel.Text = "See All Manifests";
                    HomeShelf2HeaderText.Text = "RECENT ONLINE FIXES";
                    HomeShelf2SeeAllLabel.Text = "See All OnlineFix";
                    HomeShelf3HeaderText.Text = "RECENT GAME BYPASSES";
                    HomeShelf3SeeAllLabel.Text = "See All Bypasses";
                    HomeSpotlightDockBadgeText.Text = "TRENDING";

                    continueList = lib.Where(g => g.IsInstalled || g.IsInstallingOrUpdating).Take(10).ToList();
                    shelf1 = cat.OrderByDescending(g => g.CreatedDate).Take(12).ToList();
                    shelf2 = tab4.OrderByDescending(g => g.CreatedDate).Take(12).ToList();
                    shelf3 = tab3.OrderByDescending(g => g.CreatedDate).Take(12).ToList();

                    var trendingMatches = SteamTrendingMatcher.SelectTrendingMatches(
                        cat,
                        g => g.SteamAppId,
                        trendingSnapshot,
                        maxCount: 8,
                        fallbackOrder: list => list
                            .OrderByDescending(g => g.DownloadsCount)
                            .ThenByDescending(g => g.CreatedDate));

                    featured = new List<BigPictureGameItem>(trendingMatches.Count);
                    foreach (var m in trendingMatches)
                    {
                        featured.Add(m.Item);
                        if (m.Trending != null && m.Item.SteamAppId.HasValue && m.Item.SteamAppId.Value > 0)
                            _homeTrendingByAppId[m.Item.SteamAppId.Value] = m.Trending;
                    }

                    if (featured.Count == 0 && lib.Count > 0)
                        featured = lib.Take(6).ToList();
                }

                _homeFeaturedItems = featured;
                _homeFeaturedIndex = 0;
                _homeDockItems = continueList;

                HomeDockItems.ItemsSource = continueList;

                HomeShelf1Items.ItemsSource = shelf1;
                HomeShelf1Section.Visibility = shelf1.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                HomeShelf2Items.ItemsSource = shelf2;
                HomeShelf2Section.Visibility = shelf2.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                HomeShelf3Items.ItemsSource = shelf3;
                HomeShelf3Section.Visibility = shelf3.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                bool hasExplore = shelf1.Count > 0 || shelf2.Count > 0 || shelf3.Count > 0;
                HomeExploreSection.Visibility = hasExplore ? Visibility.Visible : Visibility.Collapsed;

                HomeLoadingText.Visibility = Visibility.Collapsed;

                _isHomeSpotlightSelected = true;
                _activeHomeDockElement = HomeSpotlightDockTile;
                _activeHomeStageItem = _homeFeaturedItems.Count > 0
                    ? _homeFeaturedItems[0]
                    : (_homeDockItems.Count > 0 ? _homeDockItems[0] : null);

                UpdateHomeStageUi(animateStage: false);
                UpdateHomeDockActiveVisuals();
                ScheduleHomeStripArrowRefresh();
                StartHomeFeaturedAutoAdvance();

                var allCovers = featured
                    .Concat(continueList)
                    .Concat(shelf1)
                    .Concat(shelf2)
                    .Concat(shelf3)
                    .GroupBy(i => i.Id, StringComparer.Ordinal)
                    .Select(g => g.First())
                    .ToList();

                HydrateCoversForItems(allCovers, _coverBatchCts?.Token ?? ct);

                if (!_isDetailOpen && !_isSystemMenuOpen && !_isOptionsOpen && !_isSearchOpen && !_isPickerOpen)
                    FocusHomeDefault(playSound: false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] LoadHomeHubAsync error: {ex.Message}");
                HomeLoadingText.Visibility = Visibility.Collapsed;
            }
        }

        private FrameworkElement GetResolvedActiveHomeDockElement()
        {
            if (_isHomeSpotlightSelected)
                return HomeSpotlightDockTile;

            if (_activeHomeDockElement != null && _activeHomeDockElement.IsVisible)
                return _activeHomeDockElement;

            if (_activeHomeStageItem != null)
            {
                for (int i = 0; i < _homeDockItems.Count; i++)
                {
                    if (ReferenceEquals(_homeDockItems[i], _activeHomeStageItem)
                        && HomeDockItems.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject container)
                    {
                        var btn = FindVisualChild<Button>(container);
                        if (btn != null && btn.IsVisible)
                        {
                            _activeHomeDockElement = btn;
                            return btn;
                        }
                    }
                }
            }

            return HomeSpotlightDockTile;
        }

        private void FocusHomeDefault(bool playSound = false)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (IsHomeActive && !_isDetailOpen && !_isSystemMenuOpen && !_isOptionsOpen && !_isSearchOpen && !_isPickerOpen)
                {
                    UpdateHomeDockActiveVisuals();
                    SetFocusedElement(GetResolvedActiveHomeDockElement(), bringIntoView: false, playSound: playSound);
                }
            }));
        }

        private void SelectHomeSpotlightOnStage(bool animateStage = true)
        {
            _isHomeSpotlightSelected = true;
            _activeHomeDockElement = HomeSpotlightDockTile;
            UpdateHomeStageUi(animateStage);
            UpdateHomeDockActiveVisuals();
            StartHomeFeaturedAutoAdvance();
        }

        private void SelectHomeDockItemOnStage(BigPictureGameItem item, FrameworkElement? dockButton, bool animateStage = true)
        {
            _isHomeSpotlightSelected = false;
            _activeHomeStageItem = item;
            if (dockButton != null)
                _activeHomeDockElement = dockButton;
            StopHomeFeaturedAutoAdvance();
            UpdateHomeStageUi(animateStage);
            UpdateHomeDockActiveVisuals();
        }

        private void SelectHomeExploreItemOnStage(BigPictureGameItem item, bool animateStage = true)
        {
            _isHomeSpotlightSelected = false;
            _activeHomeStageItem = item;
            StopHomeFeaturedAutoAdvance();
            UpdateHomeStageUi(animateStage);
            UpdateHomeDockActiveVisuals();
        }

        private void UpdateHomeDockActiveVisuals()
        {
            HomeSpotlightDockTile.Tag = _isHomeSpotlightSelected ? "Active" : null;

            for (int i = 0; i < _homeDockItems.Count; i++)
            {
                if (HomeDockItems.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject container)
                {
                    var btn = FindVisualChild<Button>(container);
                    if (btn != null)
                    {
                        bool isActive = !_isHomeSpotlightSelected && ReferenceEquals(_homeDockItems[i], _activeHomeStageItem);
                        btn.Tag = isActive ? "Active" : null;
                        if (isActive)
                            _activeHomeDockElement = btn;
                    }
                }
            }
        }

        private void CycleHomeFeatured(bool isNext)
        {
            if (_homeFeaturedItems.Count <= 1)
                return;

            _homeFeaturedIndex = (_homeFeaturedIndex + (isNext ? 1 : -1) + _homeFeaturedItems.Count) % _homeFeaturedItems.Count;
            _isHomeSpotlightSelected = true;
            _activeHomeDockElement = HomeSpotlightDockTile;
            BigPictureSoundPlayer.PlayMove();
            UpdateHomeStageUi(animateStage: true);
            UpdateHomeDockActiveVisuals();
            var item = _homeFeaturedItems[_homeFeaturedIndex];
            ShowFastJumpHud($"TRENDING {_homeFeaturedIndex + 1} / {_homeFeaturedItems.Count}", item.Title);
            StartHomeFeaturedAutoAdvance();
        }

        private void StartHomeFeaturedAutoAdvance()
        {
            if (_homeFeaturedTimer == null)
            {
                _homeFeaturedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                _homeFeaturedTimer.Tick += (_, _) =>
                {
                    if (!IsHomeActive
                        || !_isHomeSpotlightSelected
                        || HomeScrollViewer.VerticalOffset > 20.0
                        || _homeFeaturedItems.Count <= 1
                        || _isDetailOpen
                        || _isSystemMenuOpen
                        || _isOptionsOpen
                        || _isSearchOpen
                        || _isPickerOpen)
                    {
                        return;
                    }

                    _homeFeaturedIndex = (_homeFeaturedIndex + 1) % _homeFeaturedItems.Count;
                    UpdateHomeStageUi(animateStage: true);
                };
            }

            _homeFeaturedTimer.Stop();
            if (IsHomeActive && _isHomeSpotlightSelected && _homeFeaturedItems.Count > 1)
                _homeFeaturedTimer.Start();
        }

        private void StopHomeFeaturedAutoAdvance()
        {
            _homeFeaturedTimer?.Stop();
        }

        private void UpdateHomeStageUi(bool animateStage)
        {
            if (_observedSpotlightCoverItem != null)
            {
                _observedSpotlightCoverItem.PropertyChanged -= OnObservedSpotlightItemChanged;
                _observedSpotlightCoverItem = null;
            }

            if (_homeFeaturedItems.Count > 0)
            {
                _homeFeaturedIndex = Math.Clamp(_homeFeaturedIndex, 0, _homeFeaturedItems.Count - 1);
                var featuredHead = _homeFeaturedItems[_homeFeaturedIndex];
                _observedSpotlightCoverItem = featuredHead;
                _observedSpotlightCoverItem.PropertyChanged += OnObservedSpotlightItemChanged;
                HomeSpotlightDockCoverBrush.ImageSource = featuredHead.CoverSource;
                if (_isHomeSpotlightSelected)
                    _activeHomeStageItem = featuredHead;
            }
            else
            {
                HomeSpotlightDockCoverBrush.ImageSource = null;
            }

            var item = _activeHomeStageItem;
            if (item == null)
            {
                _homeLogoCts?.Cancel();
                HomeStageLogoImage.Source = null;
                HomeStageLogoImage.Visibility = Visibility.Collapsed;
                HomeStageTitleText.Text = _isRecompWorkspace ? "HZ Recomp Home" : "HZ Lua Manager Home";
                HomeStageTitleText.Visibility = Visibility.Visible;
                HomeStageStatusDot.Visibility = Visibility.Collapsed;
                HomeStageMetaText.Text = _isRecompWorkspace ? "RECOMP HUB" : "CONSOLE HUB";
                HomeFeaturedDotsPanel.Children.Clear();
                HomeFeaturedDotsPanel.Visibility = Visibility.Collapsed;
                HomeStageDescText.Text = "Explore your installed games above or browse catalogs below.";
                ApplyHomeStagePrimaryButtonStyle(
                    _isRecompWorkspace ? "OPEN CATALOG" : "OPEN MANIFESTS",
                    tagState: "Play",
                    isDarkButton: false);
                return;
            }

            HomeStageTitleText.Text = item.Title;
            LoadHomeStageLogoAsync(item);

            // Quiet single-line metadata + flat status dot
            var metaParts = new List<string>(3);
            if (_isHomeSpotlightSelected && _homeFeaturedItems.Count > 0)
            {
                if (!_isRecompWorkspace
                    && item.SteamAppId.HasValue
                    && _homeTrendingByAppId.TryGetValue(item.SteamAppId.Value, out var trendInfo))
                {
                    metaParts.Add($"TRENDING {_homeFeaturedIndex + 1}/{_homeFeaturedItems.Count}");
                    metaParts.Add(trendInfo.BadgeText);
                    if (item.IsInstallingOrUpdating)
                        metaParts.Add(item.StatusText);
                    else if (item.IsInstalled)
                        metaParts.Add("In Library");
                    else
                        metaParts.Add(item.SourceLabel);
                }
                else
                {
                    metaParts.Add($"{(_isRecompWorkspace ? "TRENDING" : "FEATURED")} {_homeFeaturedIndex + 1}/{_homeFeaturedItems.Count}");
                    metaParts.Add(item.SourceLabel);
                    if (item.IsInstallingOrUpdating)
                        metaParts.Add(item.StatusText);
                    else if (item.IsInstalled)
                        metaParts.Add("In Library");
                    else if (item.DownloadsCount > 0)
                        metaParts.Add($"{item.DownloadsCount:N0} Downloads");
                }
            }
            else
            {
                void AddUniqueMeta(string? val)
                {
                    if (!string.IsNullOrWhiteSpace(val) && !metaParts.Any(p => string.Equals(p, val, StringComparison.OrdinalIgnoreCase)))
                        metaParts.Add(val);
                }

                if (item.IsRunning)
                    AddUniqueMeta("Running");
                else if (item.IsInstallingOrUpdating)
                    AddUniqueMeta(item.StatusText);
                else if (item.IsInstalled)
                    AddUniqueMeta(!string.IsNullOrWhiteSpace(item.InstalledBadgeLabel) ? item.InstalledBadgeLabel : "Installed");
                else
                    AddUniqueMeta(item.StatusText);

                AddUniqueMeta(item.SourceLabel);
                AddUniqueMeta(item.Genre);
                AddUniqueMeta(item.MetaBadge);
            }

            HomeStageMetaText.Text = string.Join("  ·  ", metaParts.Where(s => !string.IsNullOrWhiteSpace(s)));

            if (item.IsRunning)
            {
                HomeStageStatusDot.Fill = RunningBadgeFg;
                HomeStageStatusDot.Visibility = Visibility.Visible;
            }
            else if (item.IsInstallingOrUpdating)
            {
                HomeStageStatusDot.Fill = RunningBadgeFg;
                HomeStageStatusDot.Visibility = Visibility.Visible;
            }
            else if (item.IsInstalled)
            {
                HomeStageStatusDot.Fill = InstalledBadgeFg;
                HomeStageStatusDot.Visibility = Visibility.Visible;
            }
            else
            {
                HomeStageStatusDot.Visibility = Visibility.Collapsed;
            }

            // Carousel dots only when Spotlight tile is active with >1 slide
            HomeFeaturedDotsPanel.Children.Clear();
            if (_isHomeSpotlightSelected && _homeFeaturedItems.Count > 1)
            {
                for (int i = 0; i < _homeFeaturedItems.Count; i++)
                {
                    bool isCur = i == _homeFeaturedIndex;
                    HomeFeaturedDotsPanel.Children.Add(new Border
                    {
                        Width = isCur ? 18 : 6,
                        Height = 4,
                        CornerRadius = new CornerRadius(2),
                        Margin = new Thickness(0, 0, i == _homeFeaturedItems.Count - 1 ? 0 : 5, 0),
                        Background = isCur ? LightFg : DarkBtnConfirmBg
                    });
                }
                HomeFeaturedDotsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                HomeFeaturedDotsPanel.Visibility = Visibility.Collapsed;
            }

            HomeStageDescText.Text = !string.IsNullOrWhiteSpace(item.Description)
                ? item.Description
                : "Open full details, screenshots, and system requirements check.";

            string primaryLabel;
            string tagState;
            bool isDarkBtn;

            if (item.IsRunning)
            {
                primaryLabel = "STOP GAME";
                tagState = "Stop";
                isDarkBtn = true;
            }
            else if (item.IsInstallingOrUpdating)
            {
                primaryLabel = item.SteamInstallState switch
                {
                    SteamAppState.Paused => "PAUSED",
                    SteamAppState.Validating => "VALIDATING",
                    _ => "INSTALLING..."
                };
                tagState = "Install";
                isDarkBtn = true;
            }
            else
            {
                primaryLabel = item.PrimaryActionKind switch
                {
                    "ManifestDetail" or "ComingSoon" => "VIEW DETAILS",
                    "ApplyManifest" => "ADD TO LIBRARY",
                    "RemoveManifest" => "REMOVE FROM LIBRARY",
                    "ApplyBypass" => "APPLY BYPASS",
                    "ApplyOnlineFix" => "APPLY ONLINE FIX",
                    "RestoreOnlineFix" => "RESTORE ORIGINAL",
                    "Play" => "PLAY",
                    "Stop" => "STOP GAME",
                    "Install" => "INSTALL",
                    _ => item.IsRecomp && !item.IsInstalled ? "VIEW & INSTALL" : (item.IsInstalled ? "PLAY" : "OPEN ITEM")
                };

                if (item.PrimaryActionKind is "RemoveManifest" or "RestoreOnlineFix" or "Stop")
                {
                    tagState = "Stop";
                    isDarkBtn = true;
                }
                else if (item.PrimaryActionKind is "Install" or "ApplyManifest" or "ApplyBypass" or "ApplyOnlineFix"
                         || (item.IsRecomp && !item.IsInstalled))
                {
                    tagState = "Install";
                    isDarkBtn = true;
                }
                else
                {
                    tagState = "Play";
                    isDarkBtn = false;
                }
            }

            ApplyHomeStagePrimaryButtonStyle(primaryLabel, tagState, isDarkBtn);

            if (animateStage)
                BigPictureMotion.SlideFadeIn(HomeStageInfoPanel, 0, 12, 185, fromOpacity: 0.72, onCompleted: BeginFocusTrackForAnimation());

            UpdateHomeBackdropForItem(item);
        }

        private void ApplyHomeStagePrimaryButtonStyle(string labelText, string tagState, bool isDarkButton)
        {
            HomeStagePrimaryButton.Tag = tagState;
            HomeStagePrimaryLabel.Text = labelText;
            HomeStagePrimaryGlyphWrap.Background = isDarkButton ? DarkBtnConfirmBg : PlayBtnConfirmBg;
            HomeStagePrimaryGlyph.Foreground = isDarkButton ? LightFg : PlayBtnFg;
            HomeStagePrimaryLabel.Foreground = isDarkButton ? LightFg : PlayBtnFg;
        }

        private void LoadHomeStageLogoAsync(BigPictureGameItem item)
        {
            _homeLogoCts?.Cancel();

            if (_logoBitmapCache.TryGetValue(item.Id, out var memLogo))
            {
                HomeStageLogoImage.Source = memLogo;
                HomeStageLogoImage.Visibility = Visibility.Visible;
                HomeStageTitleText.Visibility = Visibility.Collapsed;
                return;
            }

            HomeStageLogoImage.Source = null;
            HomeStageLogoImage.Visibility = Visibility.Collapsed;
            HomeStageTitleText.Visibility = Visibility.Visible;

            _homeLogoCts = new CancellationTokenSource();
            var ct = _homeLogoCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    string? logoPathOrUrl = item.IsRecomp ? NormalizeLocalPath(item.LogoUrl) : null;
                    int? lookupAppId = item.SteamAppId ?? item.SteamEntry?.AppId;
                    int? parentAppId = item.SteamEntry?.ParentAppId;

                    if (!item.IsRecomp && string.IsNullOrWhiteSpace(logoPathOrUrl) && lookupAppId.HasValue && lookupAppId.Value > 0)
                    {
                        var (_, cachedLogo) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(lookupAppId.Value, ImagesCacheDirectory, parentAppId);
                        logoPathOrUrl = cachedLogo ?? await SharedHttpClient.EnsureLogoCachedAsync(lookupAppId.Value, ImagesCacheDirectory, parentAppId, ct);
                    }

                    if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(logoPathOrUrl))
                        return;

                    var logoBmp = await LoadFrozenBitmapAsync(logoPathOrUrl, decodeWidth: 640, ct);
                    if (logoBmp == null || ct.IsCancellationRequested)
                        return;

                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || !IsHomeActive || !ReferenceEquals(_activeHomeStageItem, item))
                            return;

                        CacheBoundedBitmap(_logoBitmapCache, _logoCacheOrder, item.Id, logoBmp, 24);
                        HomeStageLogoImage.Source = logoBmp;
                        HomeStageLogoImage.Visibility = Visibility.Visible;
                        HomeStageTitleText.Visibility = Visibility.Collapsed;
                        BigPictureMotion.Fade(HomeStageLogoImage, 0.0, 1.0, 170);
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
            }, ct);
        }

        private void OnObservedSpotlightItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(BigPictureGameItem.CoverSource) && sender is BigPictureGameItem item && ReferenceEquals(item, _observedSpotlightCoverItem))
                HomeSpotlightDockCoverBrush.ImageSource = item.CoverSource;
        }

        private void UpdateHomeBackdropForItem(BigPictureGameItem item)
        {
            if (item == null || string.Equals(_lastHomeBackdropId, item.Id, StringComparison.Ordinal))
                return;

            _lastHomeBackdropId = item.Id;

            if (_heroBitmapCache.TryGetValue(item.Id, out var memHero))
            {
                CrossFadeBackdrop(memHero);
                return;
            }

            _homeHeroCts?.Cancel();
            _homeHeroCts = new CancellationTokenSource();
            var ct = _homeHeroCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    int? lookupAppId = item.SteamAppId ?? item.SteamEntry?.AppId;
                    int? parentAppId = item.SteamEntry?.ParentAppId;
                    string? heroPathOrUrl = NormalizeLocalPath(item.HeroUrl);

                    if (!item.IsRecomp && string.IsNullOrWhiteSpace(heroPathOrUrl) && lookupAppId.HasValue && lookupAppId.Value > 0)
                    {
                        var (cachedHero, _) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(lookupAppId.Value, ImagesCacheDirectory, parentAppId);
                        bool isHighResCached = SharedHttpClient.IsHighResHeroCachePath(cachedHero);

                        if (!string.IsNullOrWhiteSpace(cachedHero))
                        {
                            var fallbackBmp = await LoadFrozenBitmapAsync(cachedHero, decodeWidth: 1920, ct);
                            if (fallbackBmp != null && !ct.IsCancellationRequested)
                            {
                                await Dispatcher.InvokeAsync(() =>
                                {
                                    if (ct.IsCancellationRequested || !IsHomeActive)
                                        return;
                                    if (isHighResCached)
                                        CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, item.Id, fallbackBmp, 24);
                                    CrossFadeBackdrop(fallbackBmp);
                                });
                            }

                            if (isHighResCached)
                                return;
                        }

                        heroPathOrUrl = await SharedHttpClient.EnsureHeroCachedAsync(lookupAppId.Value, ImagesCacheDirectory, parentAppId, ct);
                        if (string.IsNullOrWhiteSpace(heroPathOrUrl) || string.Equals(heroPathOrUrl, cachedHero, StringComparison.OrdinalIgnoreCase))
                            return;
                    }

                    if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(heroPathOrUrl))
                        return;

                    var bmp = await LoadFrozenBitmapAsync(heroPathOrUrl, decodeWidth: 1920, ct);
                    if (bmp == null || ct.IsCancellationRequested)
                        return;

                    bool cacheHero = item.IsRecomp || SharedHttpClient.IsHighResHeroCachePath(heroPathOrUrl);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || !IsHomeActive)
                            return;
                        if (cacheHero)
                            CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, item.Id, bmp, 24);
                        CrossFadeBackdrop(bmp);
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
            }, ct);
        }

        private void ActivateHomeCard(BigPictureGameItem? item)
        {
            if (item == null)
            {
                _ = SwitchTabAsync(TabManifestOrCatalog, forceReload: false, playSound: true);
                return;
            }

            if (item.ManifestEntry != null)
            {
                ShowNativeManifestDetail(item);
                return;
            }

            if (item.IsRecomp)
            {
                if (item.IsInstalled && item.RecompInstalledEntry != null)
                    LaunchOrStopInstalledRecomp(item);
                else if (item.RecompAppEntry != null)
                    ShowRecompDetail(item);
                return;
            }

            if (item.SteamEntry != null)
            {
                _ = ExecutePrimaryActionForItem(item);
                return;
            }

            if (item.BypassEntry != null)
            {
                _pendingSwitchSelectId = item.Id;
                SetFocusedElement(null, bringIntoView: false, playSound: false);
                _ = SwitchTabAsync(TabBypassOrTrending, forceReload: false, playSound: true);
                return;
            }

            if (item.OnlineFixEntry != null)
            {
                _pendingSwitchSelectId = item.Id;
                SetFocusedElement(null, bringIntoView: false, playSound: false);
                _ = SwitchTabAsync(TabOnlineFixOrSoon, forceReload: false, playSound: true);
            }
        }

        private void HomeSpotlightDockTile_Click(object sender, RoutedEventArgs e)
        {
            if (_homeFeaturedItems.Count == 0)
            {
                _ = SwitchTabAsync(TabManifestOrCatalog, forceReload: false, playSound: true);
                return;
            }
            ActivateHomeCard(_homeFeaturedItems[Math.Clamp(_homeFeaturedIndex, 0, _homeFeaturedItems.Count - 1)]);
        }

        private void HomeSpotlightDockTile_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!_isHomeSpotlightSelected)
                SelectHomeSpotlightOnStage(animateStage: true);
        }

        private void HomeDockTile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureGameItem item)
                ActivateHomeCard(item);
        }

        private void HomeDockTile_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureGameItem item)
            {
                if (_isHomeSpotlightSelected || !ReferenceEquals(_activeHomeStageItem, item))
                    SelectHomeDockItemOnStage(item, fe, animateStage: true);
            }
        }

        private void HomeLibraryDockTile_Click(object sender, RoutedEventArgs e)
        {
            SetFocusedElement(null, bringIntoView: false, playSound: false);
            _ = SwitchTabAsync(TabLibrary, forceReload: false, playSound: true);
        }

        private void HomeStagePrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeHomeStageItem != null)
            {
                ActivateHomeCard(_activeHomeStageItem);
                return;
            }

            if (_homeFeaturedItems.Count == 0)
            {
                _ = SwitchTabAsync(TabManifestOrCatalog, forceReload: false, playSound: true);
                return;
            }

            ActivateHomeCard(_homeFeaturedItems[Math.Clamp(_homeFeaturedIndex, 0, _homeFeaturedItems.Count - 1)]);
        }

        private void HomeStageMoreButton_Click(object sender, RoutedEventArgs e) => OpenOptionsOverlay();

        private void HomeShelf1SeeAllButton_Click(object sender, RoutedEventArgs e)
        {
            SetFocusedElement(null, bringIntoView: false, playSound: false);
            _ = SwitchTabAsync(_isRecompWorkspace ? TabBypassOrTrending : TabManifestOrCatalog, forceReload: false, playSound: true);
        }

        private void HomeShelf2SeeAllButton_Click(object sender, RoutedEventArgs e)
        {
            SetFocusedElement(null, bringIntoView: false, playSound: false);
            _ = SwitchTabAsync(_isRecompWorkspace ? TabManifestOrCatalog : TabOnlineFixOrSoon, forceReload: false, playSound: true);
        }

        private void HomeShelf3SeeAllButton_Click(object sender, RoutedEventArgs e)
        {
            SetFocusedElement(null, bringIntoView: false, playSound: false);
            _ = SwitchTabAsync(_isRecompWorkspace ? TabOnlineFixOrSoon : TabBypassOrTrending, forceReload: false, playSound: true);
        }

        private void HomeShelfCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureGameItem item)
                ActivateHomeCard(item);
        }

        private void HomeShelfCard_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureGameItem item)
            {
                if (_isHomeSpotlightSelected || !ReferenceEquals(_activeHomeStageItem, item))
                    SelectHomeExploreItemOnStage(item, animateStage: true);
            }
        }

        private void HomeScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (IsHomeActive && _focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, HomeHostGrid))
                UpdateFocusHighlightVisual(animateGlide: false);
        }

        #endregion

        private static BigPictureGameItem BuildRecompCatalogItem(RecompApp app, InstalledRecompEntry? installed, string metaBadge)
        {
            bool isInstalled = installed != null;
            return new BigPictureGameItem
            {
                Id = $"recomp_{app.Id}",
                Title = string.IsNullOrWhiteSpace(app.Name) ? app.Id : app.Name,
                IsRecomp = true,
                SourceLabel = "RECOMP",
                Genre = string.IsNullOrWhiteSpace(app.Genre) ? "RECOMP" : app.Genre.ToUpperInvariant(),
                MetaBadge = metaBadge,
                Description = !string.IsNullOrWhiteSpace(app.Blurb)
                    ? app.Blurb
                    : (app.IsComingSoon ? "Upcoming PC recompilation tracked in HZ Recomp." : $"PC recompilation ({app.SubtitleLine})."),
                IsInstalled = isInstalled,
                InstallPath = installed?.InstallPath,
                CoverUrl = app.CoverUrl,
                HeroUrl = app.HeroUrl,
                LogoUrl = app.LogoUrl,
                PrimaryActionKind = isInstalled ? "Play" : (app.IsComingSoon ? "ComingSoon" : "OpenDetail"),
                StatusBadgeLabel = app.IsComingSoon ? "Coming Soon" : "Available",
                RecompInstalledEntry = installed,
                RecompAppEntry = app
            };
        }

        private void OnMainWindowGamesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_librarySyncTimer == null)
                {
                    _librarySyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                    _librarySyncTimer.Tick += async (_, _) =>
                    {
                        _librarySyncTimer.Stop();
                        await RefreshLibraryFromGamesChangeAsync();
                    };
                }

                _librarySyncTimer.Stop();
                _librarySyncTimer.Start();
            }));
        }

        private async Task RefreshLibraryFromGamesChangeAsync()
        {
            if (_isRecompWorkspace || _mainWindow?.Games == null)
                return;

            _tabItemsCache.Remove(TabLibrary);

            if (IsHomeActive)
            {
                try
                {
                    var lib = await LoadSteamLibraryItemsAsync(forceRefresh: false);
                    if (!IsHomeActive || _isRecompWorkspace) return;
                    if (lib.Count > 0)
                        _tabItemsCache[TabLibrary] = lib;

                    var continueList = lib.Where(g => g.IsInstalled || g.IsInstallingOrUpdating).Take(10).ToList();
                    bool sameOrder = continueList.Count == _homeDockItems.Count &&
                                     continueList.Zip(_homeDockItems, (a, b) => string.Equals(a.Id, b.Id, StringComparison.Ordinal)).All(x => x);
                    if (!sameOrder)
                    {
                        _homeDockItems = continueList;
                        HomeDockItems.ItemsSource = continueList;
                        UpdateHomeDockActiveVisuals();
                        ScheduleHomeStripArrowRefresh();
                        if (continueList.Count > 0)
                            HydrateCoversForItems(continueList, _coverBatchCts?.Token ?? CancellationToken.None);
                    }
                }
                catch { }
            }
            else if (_activeTabIndex == TabLibrary)
            {
                _ = SwitchTabAsync(TabLibrary, forceReload: false, playSound: false);
            }
        }

        private async Task<List<BigPictureGameItem>> LoadSteamLibraryItemsAsync(bool forceRefresh)
        {
            if (_mainWindow == null)
                return new List<BigPictureGameItem>();

            await _mainWindow.EnsureGamesLoadedAsync();
            if (_mainWindow.Games == null)
                return new List<BigPictureGameItem>();

            var installedMap = await SteamHelper.GetInstalledGamesMapAsync(forceRefresh);
            var updatingApps = await Task.Run(() =>
                SteamHelper.GetActiveSteamUpdatingApps().Select(a => a.AppId).ToHashSet());
            return _mainWindow.Games.ToList()
                .Select(entry =>
                {
                    bool isInstalled = installedMap.TryGetValue(entry.AppId, out string? installPath);
                    if (!isInstalled && entry.ParentAppId.HasValue && installedMap.TryGetValue(entry.ParentAppId.Value, out var parentPath))
                    {
                        isInstalled = true;
                        installPath = parentPath;
                    }
                    if (!isInstalled && entry.IsInstalled && !string.IsNullOrWhiteSpace(entry.InstallationPath) && Directory.Exists(entry.InstallationPath))
                    {
                        isInstalled = true;
                        installPath = entry.InstallationPath;
                    }

                    bool isUpdating = updatingApps.Contains(entry.AppId);
                    var installState = isUpdating
                        ? SteamAppState.Downloading
                        : (isInstalled ? SteamAppState.Installed : SteamAppState.NotInstalled);

                    return new BigPictureGameItem
                    {
                        Id = $"steam_{entry.AppId}",
                        Title = string.IsNullOrWhiteSpace(entry.Name) ? $"App {entry.AppId}" : entry.Name,
                        IsRecomp = false,
                        SteamAppId = entry.AppId,
                        SourceLabel = "STEAM",
                        Genre = string.IsNullOrWhiteSpace(entry.Genre) ? "STEAM" : entry.Genre.ToUpperInvariant(),
                        MetaBadge = $"APP {entry.AppId}",
                        Description = CacheManager.GetGameDescription(entry.AppId, "en")
                                      ?? (entry.ParentAppId.HasValue ? CacheManager.GetGameDescription(entry.ParentAppId.Value, "en") : null)
                                      ?? string.Empty,
                        IsInstalled = isInstalled,
                        InstallPath = installPath,
                        SteamInstallState = installState,
                        CoverUrl = !string.IsNullOrWhiteSpace(entry.PortraitUrl)
                            ? entry.PortraitUrl
                            : (SharedHttpClient.TryGetCachedPortraitUri(entry.AppId, ImagesCacheDirectory)
                               ?? (entry.ParentAppId.HasValue ? SharedHttpClient.TryGetCachedPortraitUri(entry.ParentAppId.Value, ImagesCacheDirectory) : null)),
                        PrimaryActionKind = isInstalled ? "Play" : "Install",
                        StatusBadgeLabel = "Not Installed",
                        SteamEntry = entry
                    };
                })
                .OrderByDescending(g => g.IsInstalled)
                .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static HashSet<int> GetInstalledLuaAppIds()
        {
            var result = new HashSet<int>();
            try
            {
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrWhiteSpace(steamPath)) return result;

                foreach (var subDir in new[]
                {
                    Path.Combine(steamPath, "config", "stplug-in"),
                    Path.Combine(steamPath, "config", "lua")
                })
                {
                    if (!Directory.Exists(subDir)) continue;
                    foreach (var file in Directory.EnumerateFiles(subDir, "*.lua", SearchOption.TopDirectoryOnly))
                    {
                        if (int.TryParse(Path.GetFileNameWithoutExtension(file), out int appId) && appId > 0)
                            result.Add(appId);
                    }
                }
            }
            catch { }
            return result;
        }

        private static bool IsLuaManifestInstalled(int appId)
        {
            if (appId <= 0) return false;
            try
            {
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrWhiteSpace(steamPath)) return false;

                return File.Exists(Path.Combine(steamPath, "config", "stplug-in", $"{appId}.lua"))
                    || File.Exists(Path.Combine(steamPath, "config", "lua", $"{appId}.lua"));
            }
            catch { return false; }
        }

        private static HashSet<int> GetAppliedOnlineFixAppIds()
        {
            var result = new HashSet<int>();
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamPluginManager",
                    "OnlineFixManifests");
                if (!Directory.Exists(dir)) return result;

                foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    if (int.TryParse(Path.GetFileNameWithoutExtension(file), out int appId) && appId > 0)
                        result.Add(appId);
                }
            }
            catch { }
            return result;
        }

        private async Task<List<BigPictureGameItem>> LoadManifestTabItemsAsync(bool forceRefresh, CancellationToken ct)
        {
            var manifestsTask = Task.Run<IReadOnlyList<ManifestFile>>(async () =>
            {
                if (!forceRefresh)
                {
                    var memCached = HZManifestView.GetCachedManifestFiles();
                    if (memCached.Count > 0)
                        return memCached;
                }
                return await SupabaseConfig.GetAllManifestFilesAsync(forceRefresh, ct);
            }, ct);
            var luaIdsTask = Task.Run(GetInstalledLuaAppIds, ct);
            await Task.WhenAll(manifestsTask, luaIdsTask);
            ct.ThrowIfCancellationRequested();

            var manifests = manifestsTask.Result;
            var installedLuaIds = luaIdsTask.Result;
            bool allowAdult = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
            var list = new List<BigPictureGameItem>();

            foreach (var mf in manifests)
            {
                if (!allowAdult && mf.IsAdult)
                    continue;

                int? appId = mf.AppId ?? SteamManifestHelper.ExtractAppIdFromFilename(mf.FileName);
                string title = !string.IsNullOrWhiteSpace(mf.Name) ? mf.Name : Path.GetFileNameWithoutExtension(mf.FileName);
                string? coverUri = (appId.HasValue && appId.Value > 0)
                    ? SharedHttpClient.TryGetCachedPortraitUri(appId.Value, ImagesCacheDirectory)
                    : null;
                bool inLib = appId.HasValue && appId.Value > 0 && installedLuaIds.Contains(appId.Value);

                list.Add(new BigPictureGameItem
                {
                    Id = $"manifest_{mf.Id ?? appId ?? list.Count}_{mf.FileName}",
                    Title = title,
                    IsRecomp = false,
                    SteamAppId = appId,
                    SourceLabel = "MANIFEST",
                    Genre = string.IsNullOrWhiteSpace(mf.Genre) ? "MANIFEST" : mf.Genre.ToUpperInvariant(),
                    MetaBadge = appId.HasValue && appId.Value > 0 ? $"APP {appId.Value}" : "LUA MANIFEST",
                    Description = !string.IsNullOrWhiteSpace(mf.Description) ? mf.Description : "View included DLCs, requirements, and apply Lua/Manifest files in Big Picture.",
                    CoverUrl = coverUri,
                    IsInstalled = inLib,
                    InstalledBadgeLabel = "In Library",
                    PrimaryActionKind = "ManifestDetail",
                    StatusBadgeLabel = "Manifest",
                    ManifestEntry = mf
                });
            }

            return list;
        }

        private void OnAllow18PlusContentChanged(object? sender, bool isEnabled)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _tabItemsCache.Remove(TabHome);
                _tabItemsCache.Remove(TabManifestOrCatalog);
                _tabItemsCache.Remove(TabBypassOrTrending);
                _tabItemsCache.Remove(TabOnlineFixOrSoon);

                if (!isEnabled)
                {
                    if (string.Equals(_activeCategoryFilter, "Adult", StringComparison.OrdinalIgnoreCase))
                        _activeCategoryFilter = "All";

                    if (_isDetailOpen
                        && ManifestDetailHost.Visibility == Visibility.Visible
                        && _activeManifestDetailItem?.ManifestEntry?.IsAdult == true)
                    {
                        CloseEmbeddedDetail();
                    }
                }

                if (!_isRecompWorkspace)
                    _ = SwitchTabAsync(_activeTabIndex, forceReload: true, playSound: false);
            }));
        }

        private static async Task<HashSet<int>> GetAdultManifestAppIdsAsync(CancellationToken ct)
        {
            var adultIds = new HashSet<int>();
            try
            {
                IReadOnlyList<ManifestFile> manifests = HZManifestView.GetCachedManifestFiles();
                if (manifests.Count == 0)
                    manifests = await SupabaseConfig.GetAllManifestFilesAsync(false, ct);

                foreach (var mf in manifests)
                {
                    if (!mf.IsAdult)
                        continue;

                    int? aid = mf.AppId ?? SteamManifestHelper.ExtractAppIdFromFilename(mf.FileName);
                    if (aid.HasValue && aid.Value > 0)
                        adultIds.Add(aid.Value);
                }
            }
            catch { }
            return adultIds;
        }

        private async Task<List<BigPictureGameItem>> LoadBypassTabItemsAsync(bool forceRefresh, CancellationToken ct)
        {
            bool allowAdult = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
            var r2Task = R2Config.ListFilesAsync("gamebypass/", forceRefresh: forceRefresh);
            var githubTask = GitHubReleaseStorageService.TryListGameBypassAssetsAsync(ct);
            var supaTask = SteamDataUpdater.GetAllRecordsAsync();
            var installedTask = Task.Run(() => SteamHelper.GetInstalledGamesMapAsync(false), ct);
            var adultIdsTask = allowAdult ? Task.FromResult(new HashSet<int>()) : GetAdultManifestAppIdsAsync(ct);
            await Task.WhenAll(r2Task, githubTask, supaTask, installedTask, adultIdsTask);
            ct.ThrowIfCancellationRequested();

            var r2Files = r2Task.Result ?? new List<R2Config.R2FileInfo>();
            var githubFiles = githubTask.Result;
            var records = supaTask.Result ?? new List<SteamDataUpdater.Record>();
            var installedMap = installedTask.Result ?? new Dictionary<int, string>();
            var adultIds = adultIdsTask.Result;

            var byAppId = new Dictionary<int, SteamDataUpdater.Record>();
            var byFile = new Dictionary<string, SteamDataUpdater.Record>(StringComparer.OrdinalIgnoreCase);
            foreach (var rec in records)
            {
                if (rec.AppId > 0) byAppId[rec.AppId] = rec;
                if (!string.IsNullOrWhiteSpace(rec.FileName)) byFile[rec.FileName] = rec;
            }

            var sources = r2Files
                .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !x.Key.EndsWith("/") && x.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .Select(x => (
                    Key: x.Key,
                    Name: Path.GetFileName(x.Key),
                    Url: x.Url,
                    Category: string.Empty,
                    UpdatedAt: x.LastModified,
                    Provider: "r2",
                    AssetId: (long?)null))
                .Concat(githubFiles.Select(x => (
                    Key: $"github/{x.Category}/{x.Name}",
                    Name: x.Name,
                    Url: x.DownloadUrl,
                    Category: x.Category,
                    UpdatedAt: x.UpdatedAt,
                    Provider: "github",
                    AssetId: (long?)x.Id)))
                .OrderByDescending(x => x.UpdatedAt ?? DateTime.MinValue)
                .ToList();

            var list = new List<BigPictureGameItem>(sources.Count);
            var seenAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                string fileName = source.Name;
                int? appId = SteamManifestHelper.ExtractAppIdFromFilename(fileName);

                string category = source.Category;
                if (string.IsNullOrWhiteSpace(category))
                {
                    var parts = source.Key.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3 && string.Equals(parts[0], "gamebypass", StringComparison.OrdinalIgnoreCase))
                        category = parts[1].Trim().ToUpperInvariant();
                    else if (parts.Length == 2 && !string.Equals(parts[0], "gamebypass", StringComparison.OrdinalIgnoreCase))
                        category = parts[0].Trim().ToUpperInvariant();
                }

                if (!seenAssets.Add($"{category}|{fileName}"))
                    continue;

                SteamDataUpdater.Record? meta = null;
                if (appId.HasValue && byAppId.TryGetValue(appId.Value, out var mById)) meta = mById;
                else if (byFile.TryGetValue(fileName, out var mByName)) meta = mByName;
                else if (byFile.TryGetValue(source.Key, out var mByKey)) meta = mByKey;

                if (meta != null && meta.AppId > 0)
                    appId = meta.AppId;

                if (!allowAdult && appId.HasValue && adultIds.Contains(appId.Value))
                    continue;

                string displayName = meta?.Name ?? string.Empty;
                string genre = meta?.Genre ?? string.Empty;
                if (string.IsNullOrWhiteSpace(displayName) && appId.HasValue && appId.Value > 0)
                    displayName = CacheManager.GetGameName(appId.Value) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(genre) && appId.HasValue && appId.Value > 0)
                    genre = CacheManager.GetGameGenre(appId.Value) ?? string.Empty;
                if (appId.HasValue && appId.Value > 0 && (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(genre)))
                {
                    try
                    {
                        var steamInfo = await SteamManifestHelper.GetGameInfoFromSteamAsync(appId.Value);
                        if (steamInfo != null)
                        {
                            if (string.IsNullOrWhiteSpace(displayName))
                                displayName = steamInfo.Name ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(genre))
                                genre = steamInfo.Genre ?? string.Empty;
                            if (!string.IsNullOrWhiteSpace(displayName))
                                CacheManager.SaveGameData(appId.Value, displayName, genre);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[BigPicture] Steam metadata fallback failed for bypass AppID {appId.Value}: {ex.Message}");
                    }
                }
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = Path.GetFileNameWithoutExtension(fileName);

                var bypass = new BypassFile
                {
                    FileName = source.Key,
                    FileUrl = source.Url,
                    StorageProvider = source.Provider,
                    GitHubAssetId = source.AssetId,
                    Name = displayName,
                    AppId = appId,
                    Id = meta?.Id,
                    Description = meta?.Description ?? string.Empty,
                    Genre = genre,
                    Category = category,
                    CreatedAt = source.UpdatedAt
                };
                bypass.Category = GameBypassView.ResolveBypassCategoryStatic(bypass);
                category = bypass.Category;

                string? coverUri = (appId.HasValue && appId.Value > 0)
                    ? SharedHttpClient.TryGetCachedPortraitUri(appId.Value, ImagesCacheDirectory)
                    : null;
                bypass.ThumbnailPath = coverUri;

                string? installPath = (appId.HasValue && installedMap.TryGetValue(appId.Value, out var path)) ? path : null;

                list.Add(new BigPictureGameItem
                {
                    Id = $"bypass_{source.Provider}_{source.Key}",
                    Title = displayName,
                    IsRecomp = false,
                    SteamAppId = appId,
                    SourceLabel = category,
                    Genre = !string.IsNullOrWhiteSpace(bypass.Genre) ? bypass.Genre.ToUpperInvariant() : "GAME BYPASS",
                    MetaBadge = appId.HasValue && appId.Value > 0 ? $"APP {appId.Value}" : category,
                    Description = !string.IsNullOrWhiteSpace(bypass.Description) ? bypass.Description : $"Download and apply Game Bypass directly to your installed Steam game folder.",
                    InstallPath = installPath,
                    CoverUrl = coverUri,
                    PrimaryActionKind = "ApplyBypass",
                    StatusBadgeLabel = "Bypass",
                    BypassEntry = bypass
                });
            }

            return list;
        }

        private async Task<List<BigPictureGameItem>> LoadOnlineFixTabItemsAsync(bool forceRefresh, CancellationToken ct)
        {
            bool allowAdult = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
            var r2Task = OnlineFixR2Config.ListFilesAsync("onlinefix/", forceRefresh: forceRefresh);
            var supaTask = SteamDataUpdater.GetAllRecordsAsync();
            var installedTask = Task.Run(() => SteamHelper.GetInstalledGamesMapAsync(false), ct);
            var appliedFixTask = Task.Run(GetAppliedOnlineFixAppIds, ct);
            var adultIdsTask = allowAdult ? Task.FromResult(new HashSet<int>()) : GetAdultManifestAppIdsAsync(ct);
            await Task.WhenAll(r2Task, supaTask, installedTask, appliedFixTask, adultIdsTask);
            ct.ThrowIfCancellationRequested();

            var files = r2Task.Result ?? new List<R2Config.R2FileInfo>();
            var records = supaTask.Result ?? new List<SteamDataUpdater.Record>();
            var installedMap = installedTask.Result ?? new Dictionary<int, string>();
            var appliedFixIds = appliedFixTask.Result;
            var adultIds = adultIdsTask.Result;

            var byAppId = new Dictionary<int, SteamDataUpdater.Record>();
            var byFile = new Dictionary<string, SteamDataUpdater.Record>(StringComparer.OrdinalIgnoreCase);
            foreach (var rec in records)
            {
                if (rec.AppId > 0) byAppId[rec.AppId] = rec;
                if (!string.IsNullOrWhiteSpace(rec.FileName)) byFile[rec.FileName] = rec;
            }

            var list = new List<BigPictureGameItem>();
            foreach (var f in files.Where(x => !string.IsNullOrWhiteSpace(x.Key) && !x.Key.EndsWith("/"))
                                   .OrderByDescending(x => x.LastModified ?? DateTime.MinValue))
            {
                string fileName = Path.GetFileName(f.Key);
                int? appId = SteamManifestHelper.ExtractAppIdFromFilename(fileName);

                SteamDataUpdater.Record? meta = null;
                if (appId.HasValue && byAppId.TryGetValue(appId.Value, out var mById)) meta = mById;
                else if (byFile.TryGetValue(fileName, out var mByName)) meta = mByName;

                if (meta != null && meta.AppId > 0)
                    appId = meta.AppId;

                if (!allowAdult && appId.HasValue && adultIds.Contains(appId.Value))
                    continue;

                string displayName = meta?.Name ?? string.Empty;
                if (string.IsNullOrWhiteSpace(displayName) && appId.HasValue && appId.Value > 0)
                    displayName = CacheManager.GetGameName(appId.Value) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = Path.GetFileNameWithoutExtension(fileName);

                var fix = new OnlineFixFile
                {
                    FileName = f.Key,
                    FileUrl = f.Url,
                    Name = displayName,
                    AppId = appId,
                    Id = meta?.Id,
                    Description = meta?.Description ?? string.Empty,
                    Genre = meta?.Genre ?? string.Empty,
                    CreatedAt = f.LastModified
                };

                string? coverUri = (appId.HasValue && appId.Value > 0)
                    ? SharedHttpClient.TryGetCachedPortraitUri(appId.Value, ImagesCacheDirectory)
                    : null;
                fix.ThumbnailPath = coverUri;

                string? installPath = (appId.HasValue && installedMap.TryGetValue(appId.Value, out var path)) ? path : null;
                bool isApplied = appId.HasValue && appId.Value > 0 && appliedFixIds.Contains(appId.Value);

                list.Add(new BigPictureGameItem
                {
                    Id = $"onlinefix_{f.Key}",
                    Title = displayName,
                    IsRecomp = false,
                    SteamAppId = appId,
                    SourceLabel = "ONLINEFIX",
                    Genre = !string.IsNullOrWhiteSpace(fix.Genre) ? fix.Genre.ToUpperInvariant() : "MULTIPLAYER",
                    MetaBadge = appId.HasValue && appId.Value > 0 ? $"APP {appId.Value}" : "ONLINE FIX",
                    Description = !string.IsNullOrWhiteSpace(fix.Description) ? fix.Description : $"Apply Online-Fix multiplayer patch directly to your installed Steam game.",
                    InstallPath = installPath,
                    CoverUrl = coverUri,
                    IsInstalled = isApplied,
                    InstalledBadgeLabel = "Applied",
                    PrimaryActionKind = isApplied ? "RestoreOnlineFix" : "ApplyOnlineFix",
                    StatusBadgeLabel = "OnlineFix",
                    OnlineFixEntry = fix
                });
            }

            return list;
        }

        private void PreloadCoversAroundIndex(int centerIndex)
        {
            if (_visibleGames.Count == 0) return;

            // Keep tab-scoped CTS alive across tile navigation so in-flight cover downloads aren't aborted
            _coverBatchCts ??= new CancellationTokenSource();
            var ct = _coverBatchCts.Token;

            int backSpan = IsManifestGridActive ? 14 : 8;
            int forwardSpan = IsManifestGridActive ? 28 : 18;
            int start = Math.Max(0, centerIndex - backSpan);
            int end = Math.Min(_visibleGames.Count - 1, centerIndex + forwardSpan);

            // Order center-outward so the currently visible & next tiles resolve first
            var orderedIndices = new List<int>(end - start + 1) { centerIndex };
            int maxSpan = Math.Max(centerIndex - start, end - centerIndex);
            for (int offset = 1; offset <= maxSpan; offset++)
            {
                if (centerIndex + offset <= end) orderedIndices.Add(centerIndex + offset);
                if (centerIndex - offset >= start) orderedIndices.Add(centerIndex - offset);
            }

            var targets = new List<BigPictureGameItem>(orderedIndices.Count);
            foreach (int i in orderedIndices)
            {
                if (i < 0 || i >= _visibleGames.Count) continue;
                var item = _visibleGames[i];
                if ((_portraitLoadedIds.ContainsKey(item.Id) && item.CoverSource != null)
                    || _inFlightCoverIds.ContainsKey(item.Id)
                    || (item.IsRecomp && item.CoverSource != null))
                {
                    continue;
                }
                targets.Add(item);
            }

            if (targets.Count == 0) return;
            HydrateCoversForItems(targets, ct);
        }

        private void HydrateCoversForItems(IList<BigPictureGameItem> targets, CancellationToken ct)
        {
            if (targets == null || targets.Count == 0) return;

            _ = Task.Run(async () =>
            {
                var networkTargets = new List<BigPictureGameItem>();

                // Phase A: Instant local disk cache hits (portrait first, cached hero/header/screenshot fallback as placeholder)
                foreach (var item in targets)
                {
                    if (ct.IsCancellationRequested) return;

                    try
                    {
                        string? diskPath = NormalizeLocalPath(item.CoverUrl);
                        int? lookupAppId = item.SteamAppId ?? item.SteamEntry?.AppId;
                        int? parentAppId = item.SteamEntry?.ParentAppId;

                        if (!item.IsRecomp && lookupAppId.HasValue && lookupAppId.Value > 0)
                        {
                            if (string.IsNullOrWhiteSpace(diskPath) || !File.Exists(diskPath))
                            {
                                diskPath = NormalizeLocalPath(
                                    SharedHttpClient.TryGetCachedPortraitUri(lookupAppId.Value, ImagesCacheDirectory)
                                    ?? (parentAppId.HasValue ? SharedHttpClient.TryGetCachedPortraitUri(parentAppId.Value, ImagesCacheDirectory) : null));
                            }

                            if (!string.IsNullOrWhiteSpace(diskPath) && File.Exists(diskPath))
                            {
                                var bmp = await LoadFrozenBitmapAsync(diskPath, decodeWidth: 280, ct);
                                if (bmp != null && !ct.IsCancellationRequested)
                                {
                                    _portraitLoadedIds[item.Id] = 1;
                                    await Dispatcher.InvokeAsync(() => item.CoverSource = bmp, DispatcherPriority.Loaded, ct);
                                }
                                continue;
                            }

                            if (item.CoverSource == null)
                            {
                                var (cachedHero, _) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(lookupAppId.Value, ImagesCacheDirectory, parentAppId);
                                string? placeholderPath = (!string.IsNullOrWhiteSpace(cachedHero) && File.Exists(cachedHero))
                                    ? cachedHero
                                    : NormalizeLocalPath(item.SteamEntry?.ScreenshotUrl);

                                if (!string.IsNullOrWhiteSpace(placeholderPath) && File.Exists(placeholderPath))
                                {
                                    var phBmp = await LoadFrozenBitmapAsync(placeholderPath, decodeWidth: 280, ct);
                                    if (phBmp != null && !ct.IsCancellationRequested)
                                    {
                                        await Dispatcher.InvokeAsync(() =>
                                        {
                                            if (item.CoverSource == null)
                                                item.CoverSource = phBmp;
                                        }, DispatcherPriority.Background, ct);
                                    }
                                }
                            }

                            networkTargets.Add(item);
                        }
                        else if (!string.IsNullOrWhiteSpace(diskPath))
                        {
                            if (File.Exists(diskPath))
                            {
                                var bmp = await LoadFrozenBitmapAsync(diskPath, decodeWidth: 280, ct);
                                if (bmp != null && !ct.IsCancellationRequested)
                                {
                                    _portraitLoadedIds[item.Id] = 1;
                                    await Dispatcher.InvokeAsync(() => item.CoverSource = bmp, DispatcherPriority.Loaded, ct);
                                }
                            }
                            else
                            {
                                networkTargets.Add(item);
                            }
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch { }
                }

                if (networkTargets.Count == 0 || ct.IsCancellationRequested)
                    return;

                // Phase B: Network fetch for missing covers, center-outward via shared tab gate
                var tasks = networkTargets.Select(async item =>
                {
                    if (!_inFlightCoverIds.TryAdd(item.Id, 1))
                        return;

                    try
                    {
                        await _coverFetchGate.WaitAsync(ct);
                        try
                        {
                            if (ct.IsCancellationRequested) return;
                            BitmapImage? bmp = await LoadCoverBitmapAsync(item, ct);
                            if (bmp != null && !ct.IsCancellationRequested)
                            {
                                _portraitLoadedIds[item.Id] = 1;
                                await Dispatcher.InvokeAsync(() => item.CoverSource = bmp, DispatcherPriority.Background, ct);
                            }
                        }
                        finally
                        {
                            _coverFetchGate.Release();
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch { }
                    finally
                    {
                        _inFlightCoverIds.TryRemove(item.Id, out _);
                    }
                });

                try { await Task.WhenAll(tasks); } catch { }
            }, ct);
        }

        private static string? NormalizeLocalPath(string? pathOrUrl)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl))
                return null;
            if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri) && uri.IsFile)
                return uri.LocalPath;
            return pathOrUrl;
        }

        private static async Task<BitmapImage?> LoadCoverBitmapAsync(BigPictureGameItem item, CancellationToken ct)
        {
            string? pathOrUrl = NormalizeLocalPath(item.CoverUrl);
            int? lookupAppId = item.SteamAppId ?? item.SteamEntry?.AppId;
            int? parentAppId = item.SteamEntry?.ParentAppId;

            if (!item.IsRecomp && lookupAppId.HasValue && lookupAppId.Value > 0)
            {
                bool hasLocalFile = !string.IsNullOrWhiteSpace(pathOrUrl) && File.Exists(pathOrUrl);
                if (!hasLocalFile)
                {
                    pathOrUrl = NormalizeLocalPath(await SharedHttpClient.EnsurePortraitCoverCachedAsync(lookupAppId.Value, ImagesCacheDirectory));
                    if (string.IsNullOrWhiteSpace(pathOrUrl) && parentAppId.HasValue)
                        pathOrUrl = NormalizeLocalPath(await SharedHttpClient.EnsurePortraitCoverCachedAsync(parentAppId.Value, ImagesCacheDirectory));
                    if (string.IsNullOrWhiteSpace(pathOrUrl))
                        pathOrUrl = NormalizeLocalPath(item.SteamEntry?.ScreenshotUrl) ?? NormalizeLocalPath(item.CoverUrl);
                }
            }

            if (string.IsNullOrWhiteSpace(pathOrUrl))
                return null;

            return await LoadFrozenBitmapAsync(pathOrUrl, decodeWidth: 280, ct);
        }

        private static async Task<BitmapImage?> LoadFrozenBitmapAsync(string pathOrUrl, int decodeWidth, CancellationToken ct)
        {
            try
            {
                string? localPath = NormalizeLocalPath(pathOrUrl);
                if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                    bmp.UriSource = new Uri(localPath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }

                if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var remoteUri)
                    && (remoteUri.Scheme == Uri.UriSchemeHttp || remoteUri.Scheme == Uri.UriSchemeHttps))
                {
                    byte[] data = await SharedHttpClient.Instance.GetByteArrayAsync(remoteUri, ct);
                    if (data.Length == 0) return null;

                    using var ms = new MemoryStream(data);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { }
            return null;
        }

        #endregion

        #region Carousel Selection, Filter & Centered Full-Screen Hero Showcase

        private void ApplyFilterAndSelect(string? preserveSelectionId)
        {
            string query = BigPictureSearchBox.Text?.Trim() ?? string.Empty;

            IEnumerable<BigPictureGameItem> filtered = _activeTabSourceGames;
            if (!string.IsNullOrWhiteSpace(query))
            {
                filtered = filtered.Where(g =>
                    g.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || g.Genre.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || g.MetaBadge.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || g.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(_activeCategoryFilter)
                && !string.Equals(_activeCategoryFilter, "All", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(g => MatchesCategoryFilter(g, _activeCategoryFilter));
            }

            filtered = _sortModeIndex switch
            {
                1 => filtered.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
                2 => filtered.OrderByDescending(g => g.CreatedDate).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
                3 => filtered.OrderByDescending(g => g.DownloadsCount).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
                _ => filtered
            };

            UpdateActiveFilterBadge();

            foreach (var item in _activeTabSourceGames)
            {
                item.IsFocused = false;
                item.IsSelected = false;
            }

            _visibleGames.Clear();
            foreach (var item in filtered)
                _visibleGames.Add(item);

            _manifestGridRows.Clear();
            if (IsManifestGridActive && _visibleGames.Count > 0)
            {
                for (int i = 0; i < _visibleGames.Count; i += ManifestGridColumns)
                {
                    int take = Math.Min(ManifestGridColumns, _visibleGames.Count - i);
                    var slice = new BigPictureGameItem[take];
                    for (int k = 0; k < take; k++)
                        slice[k] = _visibleGames[i + k];
                    _manifestGridRows.Add(new BigPictureGridRow { Items = slice });
                }
            }

            UpdatePresentationLayoutMode();

            if (_visibleGames.Count == 0)
            {
                _selectedIndex = -1;
                HeroContentPanel.Visibility = Visibility.Collapsed;
                EmptyStatePanel.Visibility = Visibility.Visible;
                CarouselCounterText.Text = "0 / 0";
                CrossFadeBackdrop(null);
                if (!_isSearchOpen && !_isDetailOpen && !_isOptionsOpen && !_isSystemMenuOpen && !_isPickerOpen && !VirtualKeyboardOverlay.IsOpen && HeroInlineProgressPanel.Visibility != Visibility.Visible)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (_visibleGames.Count == 0 && !_isSearchOpen && !_isDetailOpen && !_isOptionsOpen && !_isSystemMenuOpen && !_isPickerOpen)
                            SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
                    }));
                }
                return;
            }

            if (ReferenceEquals(_focusedElement, ResetFilterButton))
                SetFocusedElement(null, bringIntoView: false, playSound: false);

            HeroContentPanel.Visibility = Visibility.Visible;
            EmptyStatePanel.Visibility = Visibility.Collapsed;

            int idx = 0;
            if (!string.IsNullOrWhiteSpace(preserveSelectionId))
            {
                int found = _visibleGames.ToList().FindIndex(g => g.Id == preserveSelectionId);
                if (found >= 0) idx = found;
            }

            SelectIndex(idx, playSound: false);
        }

        private static bool MatchesCategoryFilter(BigPictureGameItem item, string category)
        {
            if (string.Equals(category, "Adult", StringComparison.OrdinalIgnoreCase))
            {
                if (item.ManifestEntry?.IsAdult == true)
                    return true;
                if (string.IsNullOrWhiteSpace(item.Genre))
                    return false;

                var tokens = item.Genre.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < tokens.Length; i++)
                {
                    string tok = tokens[i].Trim();
                    if (string.Equals(tok, "Adult", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(tok, "Sexual Content", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(tok, "Nudity", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }

            if (string.Equals(item.SourceLabel, category, StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.IsNullOrWhiteSpace(item.Genre))
                return false;

            var parts = item.Genre.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i].Trim(), category, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void RebuildAvailableCategories()
        {
            _categoryCounts.Clear();

            if (IsBypassTabActive)
            {
                string[] canonicalBypass = { "UBISOFT", "EA", "ROCKSTAR", "DENUVO", "OTHERS" };
                foreach (var c in canonicalBypass)
                    _categoryCounts[c] = 0;

                foreach (var g in _activeTabSourceGames)
                {
                    string cat = string.IsNullOrWhiteSpace(g.SourceLabel) ? "OTHERS" : g.SourceLabel.Trim().ToUpperInvariant();
                    if (!_categoryCounts.ContainsKey(cat))
                        _categoryCounts[cat] = 0;
                    _categoryCounts[cat]++;
                }

                _categoryCounts["All"] = _activeTabSourceGames.Count;
                var nextBypass = new List<string> { "All" };
                foreach (var c in canonicalBypass)
                    nextBypass.Add(c);
                foreach (var extra in _categoryCounts.Keys.Where(k =>
                             !string.Equals(k, "All", StringComparison.OrdinalIgnoreCase) &&
                             !canonicalBypass.Contains(k, StringComparer.OrdinalIgnoreCase)))
                {
                    nextBypass.Add(extra);
                }

                _availableCategories = nextBypass;
                if (!_availableCategories.Contains(_activeCategoryFilter, StringComparer.OrdinalIgnoreCase))
                    _activeCategoryFilter = "All";

                UpdateBypassCategoryStrip();
                return;
            }

            foreach (var g in _activeTabSourceGames)
            {
                if (!string.IsNullOrWhiteSpace(g.SourceLabel)
                    && !string.Equals(g.SourceLabel, "MANIFEST", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(g.SourceLabel, "STEAM", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(g.SourceLabel, "ONLINEFIX", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(g.SourceLabel, "RECOMP", StringComparison.OrdinalIgnoreCase))
                {
                    _categoryCounts[g.SourceLabel] = _categoryCounts.TryGetValue(g.SourceLabel, out int c) ? c + 1 : 1;
                }

                if (!string.IsNullOrWhiteSpace(g.Genre))
                {
                    foreach (var raw in g.Genre.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string token = raw.Trim();
                        if (token.Length < 2
                            || string.Equals(token, "MANIFEST", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(token, "STEAM", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(token, "GAME BYPASS", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(token, "MULTIPLAYER", StringComparison.OrdinalIgnoreCase))
                            continue;
                        _categoryCounts[token] = _categoryCounts.TryGetValue(token, out int gc) ? gc + 1 : 1;
                    }
                }
            }

            bool allowAdult = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
            if (!allowAdult)
            {
                _categoryCounts.Remove("Adult");
                if (string.Equals(_activeCategoryFilter, "Adult", StringComparison.OrdinalIgnoreCase))
                    _activeCategoryFilter = "All";
            }

            _categoryCounts["All"] = _activeTabSourceGames.Count;
            var top = _categoryCounts
                .Where(kv => !string.Equals(kv.Key, "All", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(14)
                .Select(kv => kv.Key)
                .ToList();

            if (allowAdult && IsManifestGridActive)
            {
                _categoryCounts["Adult"] = _activeTabSourceGames.Count(g => MatchesCategoryFilter(g, "Adult"));
                if (!top.Contains("Adult", StringComparer.OrdinalIgnoreCase))
                    top.Add("Adult");
            }

            var next = new List<string>(top.Count + 1) { "All" };
            next.AddRange(top);
            _availableCategories = next;
            if (!_availableCategories.Contains(_activeCategoryFilter, StringComparer.OrdinalIgnoreCase))
                _activeCategoryFilter = "All";

            UpdateBypassCategoryStrip();
        }

        private Button BuildConsoleFilterPillButton(string labelText, bool selected, Action onClick)
        {
            var pillBorder = new Border
            {
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 0, 14, 0),
                Background = selected ? CreateFrozenBrush(0xFF, 0xFF, 0xFF, 0xFF) : CreateFrozenBrush(0xCC, 0x11, 0x13, 0x18),
                BorderBrush = selected ? CreateFrozenBrush(0xFF, 0xFF, 0xFF, 0xFF) : CreateFrozenBrush(0x2E, 0xFF, 0xFF, 0xFF),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = labelText,
                    FontSize = 12,
                    FontWeight = selected ? FontWeights.ExtraBold : FontWeights.SemiBold,
                    Foreground = selected ? PlayBtnFg : LightFg,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var tpl = new ControlTemplate(typeof(Button));
            tpl.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));

            var pillBtn = new Button
            {
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand,
                Focusable = false,
                Tag = selected ? "Selected" : null,
                Template = tpl,
                Content = pillBorder
            };
            pillBtn.Click += (_, _) => onClick();
            return pillBtn;
        }

        private void UpdateBypassCategoryStrip()
        {
            if (!IsBypassTabActive)
            {
                BypassCategoryScroller.Visibility = Visibility.Collapsed;
                BypassCategoryStrip.Children.Clear();
                return;
            }

            BypassCategoryStrip.Children.Clear();
            foreach (string category in _availableCategories)
            {
                bool selected = string.Equals(category, _activeCategoryFilter, StringComparison.OrdinalIgnoreCase);
                int count = _categoryCounts.TryGetValue(category, out int cnt) ? cnt : 0;
                string labelText = category == "All" ? $"All ({count})" : $"{category} ({count})";
                string captured = category;

                BypassCategoryStrip.Children.Add(BuildConsoleFilterPillButton(labelText, selected, () =>
                {
                    _activeCategoryFilter = captured;
                    OptCategoryLabel.Text = $"Category: {_activeCategoryFilter}";
                    UpdateBypassCategoryStrip();
                    ApplyFilterAndSelect(SelectedItem?.Id);
                    if (_focusedElement != null && GamepadFocus.IsDescendantOf(_focusedElement, BypassCategoryStrip))
                        FocusNearestBypassCategoryFromCarousel();
                }));
            }

            BypassCategoryScroller.Visibility = Visibility.Visible;
        }

        private void UpdatePresentationLayoutMode()
        {
            if (IsHomeActive)
            {
                HomeHostGrid.Visibility = Visibility.Visible;
                ManifestGridHost.Visibility = Visibility.Collapsed;
                CarouselHostGrid.Visibility = Visibility.Collapsed;
                HeroAreaGrid.Visibility = Visibility.Collapsed;
                BypassCategoryScroller.Visibility = Visibility.Collapsed;
                LegendTriggerPanel.Visibility = Visibility.Visible;
                LegendTriggerLabel.Text = "Featured";
                LegendConfirmLabel.Text = "Open / Play";
                return;
            }

            HomeHostGrid.Visibility = Visibility.Collapsed;
            bool showGrid = IsManifestGridActive && _visibleGames.Count > 0;
            ManifestGridHost.Visibility = showGrid ? Visibility.Visible : Visibility.Collapsed;
            CarouselHostGrid.Visibility = showGrid ? Visibility.Collapsed : Visibility.Visible;
            HeroAreaGrid.Visibility = showGrid ? Visibility.Collapsed : Visibility.Visible;
            LegendConfirmLabel.Text = "Play / Select";

            if (IsManifestGridActive)
            {
                LegendTriggerPanel.Visibility = Visibility.Visible;
                LegendTriggerLabel.Text = _sortModeIndex == 1 ? "Jump A-Z" : "Jump Page";
            }
            else if (IsBypassTabActive)
            {
                LegendTriggerPanel.Visibility = Visibility.Visible;
                LegendTriggerLabel.Text = "Switch Category";
            }
            else
            {
                LegendTriggerPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void HandleTriggerJump(bool isNext)
        {
            if (IsBypassTabActive)
            {
                if (_availableCategories.Count <= 1)
                    return;

                int curIdx = _availableCategories.FindIndex(c => string.Equals(c, _activeCategoryFilter, StringComparison.OrdinalIgnoreCase));
                if (curIdx < 0) curIdx = 0;
                int nextIdx = (curIdx + (isNext ? 1 : -1) + _availableCategories.Count) % _availableCategories.Count;
                _activeCategoryFilter = _availableCategories[nextIdx];
                OptCategoryLabel.Text = $"Category: {_activeCategoryFilter}";
                UpdateBypassCategoryStrip();
                ApplyFilterAndSelect(preserveSelectionId: null);
                BigPictureSoundPlayer.PlayMove();
                ShowFastJumpHud(_activeCategoryFilter, _visibleGames.Count == 1 ? "1 title" : $"{_visibleGames.Count} titles");
                return;
            }

            if (_visibleGames.Count == 0)
                return;

            if (IsManifestGridActive && _sortModeIndex == 1)
            {
                static string GetLetterBucket(string title)
                {
                    if (string.IsNullOrWhiteSpace(title)) return "#";
                    char ch = char.ToUpperInvariant(title.TrimStart()[0]);
                    return char.IsLetter(ch) ? ch.ToString() : "#";
                }

                var buckets = new List<(string Bucket, int FirstIndex)>();
                string? lastBucket = null;
                for (int i = 0; i < _visibleGames.Count; i++)
                {
                    string b = GetLetterBucket(_visibleGames[i].Title);
                    if (!string.Equals(b, lastBucket, StringComparison.Ordinal))
                    {
                        buckets.Add((b, i));
                        lastBucket = b;
                    }
                }

                if (buckets.Count == 0)
                    return;

                string currentBucket = SelectedItem != null ? GetLetterBucket(SelectedItem.Title) : buckets[0].Bucket;
                int curBIdx = buckets.FindIndex(b => string.Equals(b.Bucket, currentBucket, StringComparison.Ordinal));
                if (curBIdx < 0) curBIdx = 0;

                int targetBIdx = (curBIdx + (isNext ? 1 : -1) + buckets.Count) % buckets.Count;
                var target = buckets[targetBIdx];
                SetFocusedElement(null, bringIntoView: false, playSound: false);
                SelectIndex(target.FirstIndex, playSound: true);
                ShowFastJumpHud(target.Bucket, $"{SelectedItem?.Title}  ·  {_selectedIndex + 1} / {_visibleGames.Count}");
                return;
            }

            if (IsManifestGridActive)
            {
                int delta = isNext ? ManifestGridPageJump : -ManifestGridPageJump;
                int targetIdx = Math.Clamp((_selectedIndex < 0 ? 0 : _selectedIndex) + delta, 0, _visibleGames.Count - 1);
                SetFocusedElement(null, bringIntoView: false, playSound: false);
                SelectIndex(targetIdx, playSound: true);
                int page = (_selectedIndex / ManifestGridPageJump) + 1;
                int totalPages = Math.Max(1, (_visibleGames.Count + ManifestGridPageJump - 1) / ManifestGridPageJump);
                ShowFastJumpHud($"PAGE {page} / {totalPages}", $"{SelectedItem?.Title}  ·  {_selectedIndex + 1} / {_visibleGames.Count}");
                return;
            }

            MoveSelection(isNext ? 6 : -6);
        }

        private void ShowFastJumpHud(string primary, string subtitle)
        {
            int gen = ++_fastJumpAnimGen;
            FastJumpHudPrimaryText.Text = primary;
            FastJumpHudSubtitleText.Text = subtitle;
            FastJumpHudOverlay.Visibility = Visibility.Visible;
            BigPictureMotion.ScaleFadeIn(FastJumpHudOverlay, 0.90, 0, 135, fromOpacity: 0.0);

            if (_fastJumpHudTimer == null)
            {
                _fastJumpHudTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.25) };
                _fastJumpHudTimer.Tick += (_, _) =>
                {
                    _fastJumpHudTimer.Stop();
                    int hideGen = _fastJumpAnimGen;
                    BigPictureMotion.ScaleFadeOut(FastJumpHudOverlay, 0.94, 0, 170, onCompleted: () =>
                    {
                        if (_fastJumpAnimGen == hideGen)
                        {
                            FastJumpHudOverlay.Visibility = Visibility.Collapsed;
                            BigPictureMotion.ResetVisibleState(FastJumpHudOverlay);
                        }
                    });
                };
            }

            _fastJumpHudTimer.Stop();
            _fastJumpHudTimer.Start();
            _ = gen;
        }

        private string GetSortLabel() => _sortModeIndex switch
        {
            1 => "Name A-Z",
            2 => "Newest",
            3 => "Most Downloaded",
            _ => "Default"
        };

        private void UpdateActiveFilterBadge()
        {
            var parts = new List<string>(2);
            if (_sortModeIndex != GetDefaultSortForTab(_activeTabIndex))
                parts.Add($"Sort: {GetSortLabel()}");
            if (!string.Equals(_activeCategoryFilter, "All", StringComparison.OrdinalIgnoreCase))
                parts.Add(_activeCategoryFilter);

            if (parts.Count > 0)
            {
                ActiveFilterText.Text = string.Join("  ·  ", parts);
                ActiveFilterBadge.Visibility = Visibility.Visible;
            }
            else
            {
                ActiveFilterBadge.Visibility = Visibility.Collapsed;
            }
        }

        private void MoveSelection(int delta)
        {
            if (_visibleGames.Count == 0) return;
            int next = Math.Clamp(_selectedIndex + delta, 0, _visibleGames.Count - 1);
            if (next != _selectedIndex)
            {
                SelectIndex(next, playSound: true);
            }
        }

        private void SelectIndex(int index, bool playSound)
        {
            if (index < 0 || index >= _visibleGames.Count) return;

            if (_selectedIndex >= 0 && _selectedIndex < _visibleGames.Count)
            {
                _visibleGames[_selectedIndex].IsFocused = false;
                _visibleGames[_selectedIndex].IsSelected = false;
            }

            _selectedIndex = index;
            var item = _visibleGames[_selectedIndex];
            item.IsSelected = true;
            RefreshCarouselItemFocusState();

            if (playSound)
                BigPictureSoundPlayer.PlayMove();

            CarouselCounterText.Text = $"{_selectedIndex + 1} / {_visibleGames.Count}";

            if (IsManifestGridActive && ManifestGridHost.Visibility == Visibility.Visible)
                ScrollGridItemIntoView(_selectedIndex);
            else
                ScrollTileIntoView(_selectedIndex);

            PreloadCoversAroundIndex(_selectedIndex);
            UpdateHeroForItem(item);
        }

        private void ScrollGridItemIntoView(int index)
        {
            int rowIdx = index / ManifestGridColumns;
            if (rowIdx < 0 || rowIdx >= _manifestGridRows.Count)
                return;

            _manifestGridScrollViewer ??= FindVisualChild<ScrollViewer>(ManifestGridListBox);
            if (_manifestGridScrollViewer != null && !_manifestGridScrollHooked)
            {
                _manifestGridScrollHooked = true;
                _manifestGridScrollViewer.ScrollChanged += ManifestGridScrollViewer_ScrollChanged;
            }

            ManifestGridListBox.ScrollIntoView(_manifestGridRows[rowIdx]);
        }

        private void ManifestGridScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange == 0 && e.ViewportHeightChange == 0)
                return;
            if (_manifestGridScrollViewer == null || _visibleGames.Count == 0)
                return;

            double rowHeight = Math.Max(180.0, ManifestCardHeight + 16.0);
            int firstRow = Math.Max(0, (int)Math.Floor(_manifestGridScrollViewer.VerticalOffset / rowHeight));
            int visibleCenter = Math.Clamp((firstRow + 1) * ManifestGridColumns, 0, _visibleGames.Count - 1);

            if (Math.Abs(visibleCenter - _lastScrollPreloadIndex) >= ManifestGridColumns)
            {
                _lastScrollPreloadIndex = visibleCenter;
                PreloadCoversAroundIndex(visibleCenter);
            }
        }

        private void ScrollTileIntoView(int index)
        {
            _carouselScrollViewer ??= FindVisualChild<ScrollViewer>(GamesListBox);
            if (_carouselScrollViewer == null) return;

            if (!_carouselScrollHooked)
            {
                _carouselScrollHooked = true;
                _carouselScrollViewer.ScrollChanged += CarouselScrollViewer_ScrollChanged;
            }

            const double itemPitch = 148.0; // 136 width + 12 margin
            double viewportWidth = _carouselScrollViewer.ViewportWidth;
            if (viewportWidth <= 0) return;

            double itemCenter = 52.0 + index * itemPitch + itemPitch * 0.5;
            double desiredAnchor = viewportWidth * 0.24;
            double targetOffset = Math.Max(0, itemCenter - desiredAnchor);
            double maxOffset = Math.Max(0, _carouselScrollViewer.ExtentWidth - viewportWidth);
            targetOffset = Math.Min(targetOffset, maxOffset);

            _carouselScrollViewer.ScrollToHorizontalOffset(targetOffset);
        }

        private void CarouselScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.HorizontalChange == 0 && e.ViewportWidthChange == 0)
                return;
            if (_carouselScrollViewer == null || _visibleGames.Count == 0)
                return;

            int visibleCenter = Math.Clamp(
                (int)Math.Round((_carouselScrollViewer.HorizontalOffset + (_carouselScrollViewer.ViewportWidth * 0.5)) / 148.0),
                0,
                _visibleGames.Count - 1);

            if (Math.Abs(visibleCenter - _lastScrollPreloadIndex) >= 2)
            {
                _lastScrollPreloadIndex = visibleCenter;
                PreloadCoversAroundIndex(visibleCenter);
            }
        }

        private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed)
                    return typed;
                var nested = FindVisualChild<T>(child);
                if (nested != null)
                    return nested;
            }
            return null;
        }

        private void UpdateHeroForItem(BigPictureGameItem item)
        {
            bool changedItem = !string.Equals(_lastAnimatedHeroItemId, item.Id, StringComparison.Ordinal);
            _lastAnimatedHeroItemId = item.Id;

            HeroTitleText.Text = item.Title;
            HeroTitleText.Visibility = Visibility.Visible;
            HeroLogoImage.Source = null;
            HeroLogoImage.Visibility = Visibility.Collapsed;

            HeroSourceBadge.Text = item.SourceLabel;
            HeroMetaText.Text = string.IsNullOrWhiteSpace(item.MetaBadge)
                ? item.Genre
                : $"{item.Genre}  ·  {item.MetaBadge}";

            HeroDescriptionText.Text = !string.IsNullOrWhiteSpace(item.Description)
                ? item.Description
                : (item.IsRecomp
                    ? "Installed PC recompilation ready to launch in fullscreen."
                    : "Select primary action to launch or open full details.");

            UpdatePrimaryButtonVisual();

            if (changedItem && ManifestDetailHost.Visibility != Visibility.Visible && EntryTransitionOverlay.Visibility != Visibility.Visible)
                BigPictureMotion.SlideFadeIn(HeroContentPanel, 0, 10, 170, fromOpacity: 0.78, onCompleted: BeginFocusTrackForAnimation());

            _heroCts?.Cancel();
            _heroCts = new CancellationTokenSource();
            var ct = _heroCts.Token;
            _ = LoadHeroAssetsAsync(item, ct);
        }

        private async Task LoadHeroAssetsAsync(BigPictureGameItem item, CancellationToken ct)
        {
            try
            {
                int? lookupAppId = item.SteamAppId ?? item.SteamEntry?.AppId;
                int? parentAppId = item.SteamEntry?.ParentAppId;

                if (_heroBitmapCache.TryGetValue(item.Id, out var memHero))
                {
                    CrossFadeBackdrop(memHero);
                    if (_logoBitmapCache.TryGetValue(item.Id, out var memLogo))
                    {
                        HeroLogoImage.Source = memLogo;
                        HeroLogoImage.Visibility = Visibility.Visible;
                        HeroTitleText.Visibility = Visibility.Collapsed;
                    }
                    else if (!item.IsRecomp && lookupAppId.HasValue && lookupAppId.Value > 0)
                    {
                        _ = LoadHeroLogoAsync(item, lookupAppId.Value, parentAppId, null, ct);
                    }
                    _ = PrewarmNeighborHeroesAsync(_selectedIndex, ct);
                    return;
                }

                string? heroPathOrUrl = item.HeroUrl;
                bool displayedDiskFallback = false;

                if (!item.IsRecomp && lookupAppId.HasValue && lookupAppId.Value > 0)
                {
                    var (cachedHero, cachedLogo) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(
                        lookupAppId.Value, ImagesCacheDirectory, parentAppId);

                    // Logo never blocks hero backdrop
                    _ = LoadHeroLogoAsync(item, lookupAppId.Value, parentAppId, cachedLogo, ct);

                    if (!string.IsNullOrWhiteSpace(cachedHero))
                    {
                        var diskHeroBmp = await Task.Run(() => LoadFrozenBitmapAsync(cachedHero, decodeWidth: 1920, ct), ct);
                        if (ct.IsCancellationRequested || SelectedItem != item) return;

                        if (diskHeroBmp != null)
                        {
                            CrossFadeBackdrop(diskHeroBmp);
                            displayedDiskFallback = true;

                            if (SharedHttpClient.IsHighResHeroCachePath(cachedHero))
                            {
                                CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, item.Id, diskHeroBmp, 24);
                                _ = PrewarmNeighborHeroesAsync(_selectedIndex, ct);
                                return;
                            }
                        }
                    }

                    await Task.Delay(80, ct);
                    if (ct.IsCancellationRequested || SelectedItem != item) return;

                    heroPathOrUrl = await SharedHttpClient.EnsureHeroCachedAsync(
                        lookupAppId.Value, ImagesCacheDirectory, parentAppId, ct) ?? cachedHero ?? item.SteamEntry?.ScreenshotUrl ?? item.CoverUrl;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(heroPathOrUrl))
                    {
                        string? localHero = NormalizeLocalPath(heroPathOrUrl);
                        if (!string.IsNullOrWhiteSpace(localHero) && File.Exists(localHero))
                        {
                            var localBmp = await Task.Run(() => LoadFrozenBitmapAsync(localHero, decodeWidth: 1920, ct), ct);
                            if (ct.IsCancellationRequested || SelectedItem != item) return;
                            if (localBmp != null)
                            {
                                CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, item.Id, localBmp, 24);
                                CrossFadeBackdrop(localBmp);
                                _ = PrewarmNeighborHeroesAsync(_selectedIndex, ct);
                                return;
                            }
                        }
                    }

                    await Task.Delay(80, ct);
                    if (ct.IsCancellationRequested || SelectedItem != item) return;
                }

                BitmapImage? fullHeroBmp = !string.IsNullOrWhiteSpace(heroPathOrUrl)
                    ? await Task.Run(() => LoadFrozenBitmapAsync(heroPathOrUrl, decodeWidth: 1920, ct), ct)
                    : null;

                if (ct.IsCancellationRequested || SelectedItem != item) return;

                if (fullHeroBmp != null)
                {
                    if (item.IsRecomp || SharedHttpClient.IsHighResHeroCachePath(heroPathOrUrl))
                        CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, item.Id, fullHeroBmp, 24);
                    CrossFadeBackdrop(fullHeroBmp);
                }
                else if (!displayedDiskFallback)
                {
                    CrossFadeBackdrop(null);
                }

                _ = PrewarmNeighborHeroesAsync(_selectedIndex, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] LoadHeroAssetsAsync error: {ex.Message}");
            }
        }

        private async Task LoadHeroLogoAsync(BigPictureGameItem item, int appId, int? parentAppId, string? diskLogoPath, CancellationToken ct)
        {
            try
            {
                if (_logoBitmapCache.TryGetValue(item.Id, out var memLogo))
                {
                    if (!ct.IsCancellationRequested && SelectedItem == item)
                    {
                        HeroLogoImage.Source = memLogo;
                        HeroLogoImage.Visibility = Visibility.Visible;
                        HeroTitleText.Visibility = Visibility.Collapsed;
                        BigPictureMotion.Fade(HeroLogoImage, 0.0, 1.0, 180);
                    }
                    return;
                }

                string? resolvedLogo = diskLogoPath;
                if (string.IsNullOrWhiteSpace(resolvedLogo))
                {
                    await Task.Delay(80, ct);
                    if (ct.IsCancellationRequested || SelectedItem != item) return;
                    resolvedLogo = await SharedHttpClient.EnsureLogoCachedAsync(appId, ImagesCacheDirectory, parentAppId, ct);
                }

                if (string.IsNullOrWhiteSpace(resolvedLogo) || ct.IsCancellationRequested || SelectedItem != item)
                    return;

                var logoBmp = await Task.Run(() => LoadFrozenBitmapAsync(resolvedLogo, decodeWidth: 640, ct), ct);
                if (logoBmp == null || ct.IsCancellationRequested || SelectedItem != item)
                    return;

                CacheBoundedBitmap(_logoBitmapCache, _logoCacheOrder, item.Id, logoBmp, 24);
                HeroLogoImage.Source = logoBmp;
                HeroLogoImage.Visibility = Visibility.Visible;
                HeroTitleText.Visibility = Visibility.Collapsed;
                BigPictureMotion.Fade(HeroLogoImage, 0.0, 1.0, 180);
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private async Task PrewarmNeighborHeroesAsync(int centerIndex, CancellationToken ct)
        {
            try
            {
                int[] neighborIndices = { centerIndex + 1, centerIndex - 1 };
                foreach (int idx in neighborIndices)
                {
                    if (ct.IsCancellationRequested || idx < 0 || idx >= _visibleGames.Count)
                        continue;

                    var neighbor = _visibleGames[idx];
                    if (_heroBitmapCache.ContainsKey(neighbor.Id))
                        continue;

                    int? appId = neighbor.SteamAppId ?? neighbor.SteamEntry?.AppId;
                    if (neighbor.IsRecomp || !appId.HasValue || appId.Value <= 0)
                        continue;

                    var (cachedHero, _) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(
                        appId.Value, ImagesCacheDirectory, neighbor.SteamEntry?.ParentAppId);

                    if (string.IsNullOrWhiteSpace(cachedHero)
                        || !SharedHttpClient.IsHighResHeroCachePath(cachedHero))
                        continue;

                    var bmp = await Task.Run(() => LoadFrozenBitmapAsync(cachedHero, decodeWidth: 1920, ct), ct);
                    if (bmp != null && !ct.IsCancellationRequested)
                        CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, neighbor.Id, bmp, 24);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private static void CacheBoundedBitmap(
            Dictionary<string, BitmapImage> cache,
            Queue<string> order,
            string key,
            BitmapImage value,
            int maxEntries)
        {
            if (cache.ContainsKey(key)) return;
            while (order.Count >= maxEntries && order.Count > 0)
            {
                string oldest = order.Dequeue();
                cache.Remove(oldest);
            }
            cache[key] = value;
            order.Enqueue(key);
        }

        private void CrossFadeBackdrop(BitmapImage? nextSource)
        {
            var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = BigPictureMotion.EaseOut };
            var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = BigPictureMotion.EaseOut };

            if (_isBackdropAVisible)
            {
                BackdropBrushB.ImageSource = nextSource;
                BackdropBorderB.BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
                BackdropBorderA.BeginAnimation(OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
                if (nextSource != null)
                    BigPictureMotion.AnimateScale(BackdropBorderB, 1.035, 1.0, 460);
                _isBackdropAVisible = false;
            }
            else
            {
                BackdropBrushA.ImageSource = nextSource;
                BackdropBorderA.BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
                BackdropBorderB.BeginAnimation(OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
                if (nextSource != null)
                    BigPictureMotion.AnimateScale(BackdropBorderA, 1.035, 1.0, 460);
                _isBackdropAVisible = true;
            }
        }

        private void UpdatePrimaryButtonVisual()
        {
            var item = SelectedItem;
            if (item == null) return;

            string labelText;
            string tagState;
            bool isDarkButton;
            string legendConfirm;

            if (item.IsRunning)
            {
                labelText = "STOP";
                tagState = "Stop";
                isDarkButton = true;
                legendConfirm = "Stop Game";
                HeroStatusBadge.Background = RunningBadgeBg;
                HeroStatusBadge.BorderBrush = RunningBadgeBorder;
                HeroStatusBadgeText.Text = "Running";
                HeroStatusBadgeText.Foreground = RunningBadgeFg;
            }
            else if (item.IsInstallingOrUpdating)
            {
                labelText = item.SteamInstallState switch
                {
                    SteamAppState.Paused => "PAUSED",
                    SteamAppState.Validating => "VALIDATING",
                    _ => "INSTALLING..."
                };
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "Open Steam Downloads";
                HeroStatusBadge.Background = RunningBadgeBg;
                HeroStatusBadge.BorderBrush = RunningBadgeBorder;
                HeroStatusBadgeText.Text = item.StatusText;
                HeroStatusBadgeText.Foreground = RunningBadgeFg;
            }
            else if (item.PrimaryActionKind == "ManifestDetail")
            {
                labelText = "VIEW DETAILS";
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "View Manifest Details";
                HeroStatusBadge.Background = item.IsInstalled ? InstalledBadgeBg : AccentBadgeBg;
                HeroStatusBadge.BorderBrush = item.IsInstalled ? InstalledBadgeBorder : AccentBadgeBorder;
                HeroStatusBadgeText.Text = item.IsInstalled ? item.StatusText : "Manifest";
                HeroStatusBadgeText.Foreground = item.IsInstalled ? InstalledBadgeFg : AccentBadgeFg;
            }
            else if (item.PrimaryActionKind == "ApplyManifest")
            {
                labelText = "ADD TO LIBRARY";
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "Add to Library";
                HeroStatusBadge.Background = AccentBadgeBg;
                HeroStatusBadge.BorderBrush = AccentBadgeBorder;
                HeroStatusBadgeText.Text = "Manifest";
                HeroStatusBadgeText.Foreground = AccentBadgeFg;
            }
            else if (item.PrimaryActionKind == "RemoveManifest")
            {
                labelText = "REMOVE FROM LIBRARY";
                tagState = "Stop";
                isDarkButton = true;
                legendConfirm = "Remove from Library";
                HeroStatusBadge.Background = InstalledBadgeBg;
                HeroStatusBadge.BorderBrush = InstalledBadgeBorder;
                HeroStatusBadgeText.Text = item.StatusText;
                HeroStatusBadgeText.Foreground = InstalledBadgeFg;
            }
            else if (item.PrimaryActionKind == "ApplyBypass")
            {
                labelText = "APPLY BYPASS";
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "Apply Bypass";
                HeroStatusBadge.Background = AccentBadgeBg;
                HeroStatusBadge.BorderBrush = AccentBadgeBorder;
                HeroStatusBadgeText.Text = "Bypass";
                HeroStatusBadgeText.Foreground = AccentBadgeFg;
            }
            else if (item.PrimaryActionKind == "ApplyOnlineFix")
            {
                labelText = "APPLY ONLINE FIX";
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "Apply OnlineFix";
                HeroStatusBadge.Background = AccentBadgeBg;
                HeroStatusBadge.BorderBrush = AccentBadgeBorder;
                HeroStatusBadgeText.Text = "OnlineFix";
                HeroStatusBadgeText.Foreground = AccentBadgeFg;
            }
            else if (item.PrimaryActionKind == "RestoreOnlineFix")
            {
                labelText = "RESTORE ORIGINAL";
                tagState = "Stop";
                isDarkButton = true;
                legendConfirm = "Restore Game";
                HeroStatusBadge.Background = InstalledBadgeBg;
                HeroStatusBadge.BorderBrush = InstalledBadgeBorder;
                HeroStatusBadgeText.Text = item.StatusText;
                HeroStatusBadgeText.Foreground = InstalledBadgeFg;
            }
            else if (item.PrimaryActionKind == "Play" || item.IsInstalled)
            {
                labelText = "PLAY";
                tagState = "Play";
                isDarkButton = false;
                legendConfirm = "Play Game";
                HeroStatusBadge.Background = InstalledBadgeBg;
                HeroStatusBadge.BorderBrush = InstalledBadgeBorder;
                HeroStatusBadgeText.Text = "Installed";
                HeroStatusBadgeText.Foreground = InstalledBadgeFg;
            }
            else if (item.PrimaryActionKind == "Install")
            {
                labelText = "INSTALL";
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "Install";
                HeroStatusBadge.Background = AccentBadgeBg;
                HeroStatusBadge.BorderBrush = AccentBadgeBorder;
                HeroStatusBadgeText.Text = "Not Installed";
                HeroStatusBadgeText.Foreground = AccentBadgeFg;
            }
            else
            {
                labelText = "VIEW DETAILS";
                tagState = "Install";
                isDarkButton = true;
                legendConfirm = "Open Details";
                HeroStatusBadge.Background = AccentBadgeBg;
                HeroStatusBadge.BorderBrush = AccentBadgeBorder;
                HeroStatusBadgeText.Text = string.IsNullOrWhiteSpace(item.StatusBadgeLabel) ? item.SourceLabel : item.StatusBadgeLabel;
                HeroStatusBadgeText.Foreground = AccentBadgeFg;
            }

            PrimaryActionButton.Tag = tagState;
            PrimaryLabelText.Text = labelText;
            PrimaryGlyphText.Text = _lastAppliedPrimaryGlyph;
            PrimaryConfirmBadge.Background = isDarkButton ? DarkBtnConfirmBg : PlayBtnConfirmBg;
            PrimaryGlyphText.Foreground = isDarkButton ? LightFg : PlayBtnFg;
            PrimaryLabelText.Foreground = isDarkButton ? LightFg : PlayBtnFg;

            string? secondaryLabel = GetHeroSecondaryButtonLabel(item);
            if (!string.IsNullOrWhiteSpace(secondaryLabel))
            {
                SecondaryLabelText.Text = secondaryLabel;
                SecondaryActionButton.Visibility = Visibility.Visible;
            }
            else
            {
                SecondaryActionButton.Visibility = Visibility.Collapsed;
            }

            OptionsGlyphText.Text = ControllerPromptMap.GetPrompts(_currentGlyphStyle).Secondary;
            LegendConfirmLabel.Text = legendConfirm;
        }

        private static string GetActionMenuIconGlyph(string? label)
        {
            return label switch
            {
                "Add to Library" or "Apply Bypass" or "Apply Online Fix" or "Install Game" => "\uE896",
                "Remove from Library" => "\uE74D",
                "Restore Game" => "\uE777",
                "Re-Add to Library" or "Re-Apply Fix" => "\uE72C",
                "View Manifest Details" or "View Full Details" => "\uE946",
                "Stop Game" => "\uE71A",
                _ => "\uE768"
            };
        }

        private static string? GetHeroSecondaryButtonLabel(BigPictureGameItem? item)
        {
            if (item == null || item.SteamEntry != null)
                return null;
            if (item.PrimaryActionKind == "ApplyOnlineFix")
                return null;
            return GetSecondaryActionMenuLabel(item);
        }

        private static string GetPrimaryActionMenuLabel(BigPictureGameItem? item)
        {
            if (item == null) return "Select Item";
            if (item.IsRunning) return "Stop Game";

            return item.PrimaryActionKind switch
            {
                "ManifestDetail" => "View Manifest Details",
                "ApplyManifest" => "Add to Library",
                "RemoveManifest" => "Remove from Library",
                "ApplyBypass" => "Apply Bypass",
                "ApplyOnlineFix" => "Apply OnlineFix",
                "RestoreOnlineFix" => "Restore Game",
                "Install" => "Install Game",
                "Play" => "Play Game",
                _ => item.IsInstalled ? "Play Game" : "View Full Details"
            };
        }

        private static string? GetSecondaryActionMenuLabel(BigPictureGameItem? item)
        {
            if (item == null || item.SteamEntry != null) return null;
            return item.PrimaryActionKind switch
            {
                "ManifestDetail" => item.IsInstalled ? "Remove from Library" : "Add to Library",
                "RemoveManifest" => "Re-Add to Library",
                "ApplyOnlineFix" => "Restore Game",
                "RestoreOnlineFix" => "Re-Apply Fix",
                _ => null
            };
        }

        private BigPictureGameItem? SelectedItem =>
            _selectedIndex >= 0 && _selectedIndex < _visibleGames.Count
                ? _visibleGames[_selectedIndex]
                : null;

        #endregion

        #region Embedded In-Big-Picture Detail Views (Manifest / Bypass / OnlineFix / Recomp)

        public void ShowManifestDetail(ManifestFile file)
        {
            if (file == null) return;
            if (!Allow18PlusContentPreferences.IsAllow18PlusContentEnabled() && file.IsAdult)
            {
                ShowToast("Enable 18+ Adult Content in Settings to view this title");
                return;
            }

            var matching = SelectedItem != null && ReferenceEquals(SelectedItem.ManifestEntry, file)
                ? SelectedItem
                : new BigPictureGameItem
                {
                    Id = $"manifest_{file.Id ?? file.AppId ?? 0}_{file.FileName}",
                    Title = !string.IsNullOrWhiteSpace(file.Name) ? file.Name : Path.GetFileNameWithoutExtension(file.FileName),
                    SteamAppId = file.AppId,
                    SourceLabel = "MANIFEST",
                    Genre = string.IsNullOrWhiteSpace(file.Genre) ? "MANIFEST" : file.Genre.ToUpperInvariant(),
                    MetaBadge = file.AppId.HasValue && file.AppId.Value > 0 ? $"APP {file.AppId.Value}" : "LUA MANIFEST",
                    Description = file.Description ?? string.Empty,
                    IsInstalled = file.AppId.HasValue && file.AppId.Value > 0 && IsLuaManifestInstalled(file.AppId.Value),
                    InstalledBadgeLabel = "In Library",
                    PrimaryActionKind = "ManifestDetail",
                    StatusBadgeLabel = "Manifest",
                    ManifestEntry = file
                };

            ShowNativeManifestDetail(matching);
        }

        private sealed class BigPictureMediaItem
        {
            public string Title { get; init; } = string.Empty;
            public string ThumbnailUrl { get; init; } = string.Empty;
            public string FullUrl { get; init; } = string.Empty;
            public string VideoUrl { get; init; } = string.Empty;
            public Visibility VideoVisibility => string.IsNullOrWhiteSpace(VideoUrl) ? Visibility.Collapsed : Visibility.Visible;
            public Visibility TitleVisibility => string.IsNullOrWhiteSpace(Title) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowNativeManifestDetail(BigPictureGameItem item)
        {
            var file = item.ManifestEntry;
            if (file == null) return;
            if (!Allow18PlusContentPreferences.IsAllow18PlusContentEnabled() && file.IsAdult)
            {
                ShowToast("Enable 18+ Adult Content in Settings to view this title");
                return;
            }

            if (!_isDetailOpen)
                _preOverlayFocusElement = _focusedElement;

            _manifestDetailCts?.Cancel();
            _manifestDetailCts = new CancellationTokenSource();
            var ct = _manifestDetailCts.Token;

            _activeManifestDetailItem = item;
            _activeRecompDetailItem = null;
            _activeManifestTrainers = new();
            _activeMediaItems.Clear();
            _activeMediaIndex = -1;

            ManifestDetailTitleText.Text = item.Title;
            ManifestDetailTitleText.Visibility = Visibility.Visible;
            ManifestDetailHeroLogoImage.Source = null;
            ManifestDetailHeroLogoImage.Visibility = Visibility.Collapsed;

            string appIdStr = item.SteamAppId.HasValue && item.SteamAppId.Value > 0
                ? $"APP {item.SteamAppId.Value}"
                : "LUA MANIFEST";
            string dlStr = file.DownloadCount.HasValue ? $"{file.DownloadCount.Value} Downloads" : "0 Downloads";
            string storageStr = file.IsFolderStorage ? "Folder Storage" : (!string.IsNullOrWhiteSpace(file.FileSize) ? file.FileSize : "Archive");
            DetailBottomContextText.Text = $"HZ MANIFEST  ·  {appIdStr}";
            ManifestDetailMetaText.Text = $"{appIdStr}  ·  {dlStr}  ·  {storageStr}";

            string? desc = !string.IsNullOrWhiteSpace(file.Description)
                ? file.Description
                : (item.SteamAppId.HasValue && item.SteamAppId.Value > 0
                    ? CacheManager.GetGameDescription(item.SteamAppId.Value, "en")
                    : null);
            ManifestDetailDescriptionText.Text = !string.IsNullOrWhiteSpace(desc)
                ? desc
                : "Apply Lua and manifest files directly to your Steam library.";

            if (_logoBitmapCache.TryGetValue(item.Id, out var cachedLogoBmp))
            {
                ManifestDetailHeroLogoImage.Source = cachedLogoBmp;
                ManifestDetailHeroLogoImage.Visibility = Visibility.Visible;
                ManifestDetailTitleText.Visibility = Visibility.Collapsed;
            }

            ManifestDetailBackdropBrush.ImageSource = _heroBitmapCache.TryGetValue(item.Id, out var cachedHeroBmp)
                ? cachedHeroBmp
                : (BackdropBrushA.ImageSource ?? BackdropBrushB.ImageSource);

            // Reset parity sections immediately before async population
            ManifestDetailReviewPanel.Visibility = Visibility.Collapsed;
            ManifestDetailMetacriticBadge.Visibility = Visibility.Collapsed;
            ManifestDetailCompatBadge.Visibility = Visibility.Collapsed;
            ManifestDetailStudioGrid.Visibility = Visibility.Collapsed;
            ManifestDetailOnlineFixBadge.Visibility = Visibility.Collapsed;
            ManifestDetailBypassBadge.Visibility = Visibility.Collapsed;
            ManifestDetailTrainerButton.Visibility = Visibility.Collapsed;
            ManifestDetailTrainerButton.IsEnabled = true;
            ManifestDetailTrainerLabel.Text = "TRAINER";
            ManifestDetailMediaSection.Visibility = Visibility.Collapsed;
            ManifestDetailMediaItems.ItemsSource = null;
            ManifestDetailSimilarSection.Visibility = Visibility.Collapsed;
            ManifestDetailSimilarItems.ItemsSource = null;

            ManifestDetailDownloadsText.Text = $"{file.DownloadCount ?? 0}";
            ManifestDetailMetacriticText.Text = "-";
            ManifestDetailPlatformWin.Visibility = Visibility.Visible;
            ManifestDetailPlatformMac.Visibility = Visibility.Collapsed;
            ManifestDetailPlatformLinux.Visibility = Visibility.Collapsed;
            ApplyManifestAgeRatingBadge(file.IsAdult ? 18 : 0);

            if (!string.IsNullOrWhiteSpace(file.Genre))
            {
                var genres = file.Genre.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(g => g.Trim())
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Take(4);
                string formattedGenres = string.Join(" · ", genres);
                ManifestDetailGenresText.Text = string.IsNullOrWhiteSpace(formattedGenres) ? "—" : formattedGenres;
            }
            else
            {
                ManifestDetailGenresText.Text = "—";
            }

            ManifestDetailMinRows.ItemsSource = null;
            ManifestDetailRecRows.ItemsSource = null;
            ManifestDetailMinReqText.Visibility = Visibility.Collapsed;
            ManifestDetailRecReqText.Visibility = Visibility.Collapsed;
            ManifestDetailMinStatusBadge.Visibility = Visibility.Collapsed;
            ManifestDetailRecStatusBadge.Visibility = Visibility.Collapsed;
            ManifestDetailUserSpecsText.Text = string.Empty;
            ManifestDetailReqPanel.Visibility = Visibility.Collapsed;

            _ = EvaluateAndRenderManifestCompatibilityAsync(file, item, ct);

            UpdateManifestDetailButtons();

            _detailAnimGen++;
            ManifestDetailProgressPanel.Visibility = Visibility.Collapsed;
            BigPictureFeatureHost.Visibility = Visibility.Collapsed;
            EmbeddedDetailHost.Content = null;
            RecompDetailHost.Visibility = Visibility.Collapsed;
            ManifestDetailHost.Visibility = Visibility.Visible;
            DetailOverlay.Visibility = Visibility.Visible;
            _isDetailOpen = true;
            ManifestDetailScroll.ScrollToTop();
            RefreshCarouselItemFocusState();
            BigPictureMotion.Fade(DetailOverlay, 0.0, 1.0, 200);
            BigPictureMotion.ScaleFadeIn(ManifestDetailHost, 0.98, 24, 250, fromOpacity: 0.0, onCompleted: BeginFocusTrackForAnimation());
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_isDetailOpen && ManifestDetailHost.Visibility == Visibility.Visible)
                    SetFocusedElement(ManifestDetailPrimaryButton, bringIntoView: true, playSound: false);
            }));

            // Load cover/hero/DLCs + rich metadata + media gallery + similar games + badges + trainer asynchronously
            _ = LoadManifestDetailAssetsAsync(item, ct);
            if (item.SteamAppId is int richAppId && richAppId > 0)
            {
                _ = LoadManifestRichMetadataAsync(richAppId, file, item, ct);
                _ = LoadManifestRelatedAvailabilityAsync(richAppId, item, ct);
            }
            _ = LoadManifestTrainerAvailabilityAsync(item.Title, item.SteamAppId, item, ct);
            _ = LoadManifestSimilarGamesAsync(file, item, ct);
        }

        private void ApplyManifestAgeRatingBadge(int age)
        {
            ManifestDetailAgeText.Text = age > 0 ? $"{age}+" : "ALL";
            if (age >= 18)
            {
                ManifestDetailAgeBorder.Background = new SolidColorBrush(Color.FromRgb(0x45, 0x0A, 0x0A));
                ManifestDetailAgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            }
            else
            {
                ManifestDetailAgeBorder.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x3F, 0x1A));
                ManifestDetailAgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
            }
        }

        private async Task EvaluateAndRenderManifestCompatibilityAsync(ManifestFile file, BigPictureGameItem item, CancellationToken ct, bool forceRefreshSpecs = false)
        {
            try
            {
                string minReq = file.MinimumRequirements?.Trim() ?? string.Empty;
                string recReq = file.RecommendedRequirements?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(minReq) && string.IsNullOrEmpty(recReq))
                    return;

                var specs = await LocalSystemSpecsService.GetSpecsAsync(forceRefreshSpecs);
                if (ct.IsCancellationRequested)
                    return;

                var report = SystemRequirementsEvaluator.Evaluate(minReq, recReq, specs);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || _activeManifestDetailItem != item)
                        return;

                    if (report.OverallStatus == RequirementStatus.Unknown)
                    {
                        ManifestDetailCompatBadge.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        HZManifestDetailView.ApplyStatusVisuals(
                            report.OverallStatus,
                            ManifestDetailCompatIcon,
                            ManifestDetailCompatText,
                            report.OverallBadgeText,
                            ManifestDetailCompatBadge);
                    }

                    ManifestDetailUserSpecsText.Text = $"YOUR PC: {specs.FormatCompactSummary()}";

                    RenderManifestTierCard(
                        report.Minimum,
                        ManifestDetailMinRows,
                        ManifestDetailMinReqText,
                        ManifestDetailMinStatusIcon,
                        ManifestDetailMinStatusText,
                        ManifestDetailMinStatusBadge);

                    RenderManifestTierCard(
                        report.Recommended,
                        ManifestDetailRecRows,
                        ManifestDetailRecReqText,
                        ManifestDetailRecStatusIcon,
                        ManifestDetailRecStatusText,
                        ManifestDetailRecStatusBadge);

                    ManifestDetailReqPanel.Visibility = Visibility.Visible;
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] EvaluateAndRenderManifestCompatibilityAsync error: {ex.Message}");
            }
        }

        private static void RenderManifestTierCard(
            RequirementTierEvaluation tier,
            ItemsControl rowsControl,
            TextBlock notesText,
            TextBlock statusIcon,
            TextBlock statusLabel,
            Border statusBadge)
        {
            if (!tier.HasRequirements)
            {
                rowsControl.ItemsSource = null;
                rowsControl.Visibility = Visibility.Collapsed;
                notesText.Text = "Not specified.";
                notesText.Visibility = Visibility.Visible;
                statusBadge.Visibility = Visibility.Collapsed;
                return;
            }

            HZManifestDetailView.ApplyStatusVisuals(tier.OverallStatus, statusIcon, statusLabel, tier.Headline, statusBadge);

            var displayRows = HZManifestDetailView.BuildDisplayRows(tier);
            rowsControl.ItemsSource = displayRows;
            rowsControl.Visibility = displayRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            string? fallbackNotes = displayRows.Count > 0 ? tier.AdditionalNotes : tier.FormattedRawText;
            if (!string.IsNullOrWhiteSpace(fallbackNotes))
            {
                notesText.Text = fallbackNotes;
                notesText.Visibility = Visibility.Visible;
            }
            else
            {
                notesText.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadManifestRichMetadataAsync(int appId, ManifestFile file, BigPictureGameItem item, CancellationToken ct)
        {
            try
            {
                var http = SharedHttpClient.Instance;
                string detailsUrl = $"https://store.steampowered.com/api/appdetails?appids={appId}&json=1";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                using var resp = await http.GetAsync(detailsUrl, cts.Token);
                if (resp.IsSuccessStatusCode && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                {
                    string json = await resp.Content.ReadAsStringAsync(cts.Token);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty(appId.ToString(), out var appEl) &&
                        appEl.TryGetProperty("success", out var okEl) && okEl.GetBoolean() &&
                        appEl.TryGetProperty("data", out var dataEl))
                    {
                        int? metacriticScore = null;
                        if (dataEl.TryGetProperty("metacritic", out var metaEl) &&
                            metaEl.TryGetProperty("score", out var scoreEl) &&
                            scoreEl.TryGetInt32(out int mcScore))
                        {
                            metacriticScore = mcScore;
                        }

                        bool win = true, mac = false, linux = false;
                        if (dataEl.TryGetProperty("platforms", out var platEl))
                        {
                            win = platEl.TryGetProperty("windows", out var wEl) && wEl.ValueKind == JsonValueKind.True;
                            mac = platEl.TryGetProperty("mac", out var mEl) && mEl.ValueKind == JsonValueKind.True;
                            linux = platEl.TryGetProperty("linux", out var lEl) && lEl.ValueKind == JsonValueKind.True;
                        }

                        int age = 0;
                        if (dataEl.TryGetProperty("required_age", out var ageEl))
                        {
                            if (ageEl.ValueKind == JsonValueKind.Number)
                            {
                                ageEl.TryGetInt32(out age);
                            }
                            else if (ageEl.ValueKind == JsonValueKind.String)
                            {
                                var ageMatch = Regex.Match(ageEl.GetString() ?? string.Empty, @"\d+");
                                if (ageMatch.Success)
                                    int.TryParse(ageMatch.Value, out age);
                            }
                        }

                        if (dataEl.TryGetProperty("content_descriptors", out var cdEl) &&
                            cdEl.TryGetProperty("ids", out var cdIdsEl) &&
                            cdIdsEl.ValueKind == JsonValueKind.Array &&
                            cdIdsEl.EnumerateArray().Any(idEl => idEl.TryGetInt32(out int id) && id == 3))
                        {
                            age = Math.Max(age, 18);
                        }

                        string? developer = null;
                        if (dataEl.TryGetProperty("developers", out var devsEl) && devsEl.ValueKind == JsonValueKind.Array)
                        {
                            developer = string.Join(", ", devsEl.EnumerateArray().Select(d => d.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Take(2));
                        }

                        string? releaseDate = null;
                        if (dataEl.TryGetProperty("release_date", out var relEl) &&
                            relEl.TryGetProperty("date", out var relDateEl))
                        {
                            releaseDate = relDateEl.GetString();
                        }

                        var mediaItems = new List<BigPictureMediaItem>();
                        if (dataEl.TryGetProperty("movies", out var moviesEl) && moviesEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var mv in moviesEl.EnumerateArray().Take(4))
                            {
                                string title = mv.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "TRAILER").ToUpperInvariant() : "TRAILER";
                                string thumb = mv.TryGetProperty("thumbnail", out var tEl) ? (tEl.GetString() ?? string.Empty) : string.Empty;
                                string videoUrl = string.Empty;
                                if (mv.TryGetProperty("mp4", out var mp4El))
                                {
                                    if (mp4El.TryGetProperty("max", out var maxEl))
                                        videoUrl = maxEl.GetString() ?? string.Empty;
                                    else if (mp4El.TryGetProperty("480", out var p480El))
                                        videoUrl = p480El.GetString() ?? string.Empty;
                                }
                                if (string.IsNullOrWhiteSpace(videoUrl) && mv.TryGetProperty("webm", out var webmEl))
                                {
                                    if (webmEl.TryGetProperty("max", out var wMaxEl))
                                        videoUrl = wMaxEl.GetString() ?? string.Empty;
                                    else if (webmEl.TryGetProperty("480", out var w480El))
                                        videoUrl = w480El.GetString() ?? string.Empty;
                                }
                                if (string.IsNullOrWhiteSpace(videoUrl) && mv.TryGetProperty("hls_h264", out var hlsEl))
                                {
                                    videoUrl = hlsEl.GetString() ?? string.Empty;
                                }
                                if (string.IsNullOrWhiteSpace(videoUrl) && mv.TryGetProperty("dash_h264", out var dashEl))
                                {
                                    videoUrl = dashEl.GetString() ?? string.Empty;
                                }
                                if (videoUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                                {
                                    videoUrl = "https://" + videoUrl[7..];
                                }

                                if (!string.IsNullOrWhiteSpace(thumb))
                                    mediaItems.Add(new BigPictureMediaItem { Title = title, ThumbnailUrl = thumb, VideoUrl = videoUrl });
                            }
                        }

                        if (dataEl.TryGetProperty("screenshots", out var shotsEl) && shotsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var sh in shotsEl.EnumerateArray().Take(8))
                            {
                                string thumb = sh.TryGetProperty("path_thumbnail", out var thEl) ? (thEl.GetString() ?? string.Empty) : string.Empty;
                                string full = sh.TryGetProperty("path_full", out var flEl) ? (flEl.GetString() ?? thumb) : thumb;
                                if (!string.IsNullOrWhiteSpace(thumb))
                                    mediaItems.Add(new BigPictureMediaItem { ThumbnailUrl = thumb, FullUrl = full });
                            }
                        }

                        string? fetchedMinReq = null;
                        string? fetchedRecReq = null;
                        if (dataEl.TryGetProperty("pc_requirements", out var pcReqEl) && pcReqEl.ValueKind == JsonValueKind.Object)
                        {
                            if (pcReqEl.TryGetProperty("minimum", out var minEl))
                                fetchedMinReq = SystemRequirementsEvaluator.CleanAndFormatRequirements(minEl.GetString());
                            if (pcReqEl.TryGetProperty("recommended", out var recEl))
                                fetchedRecReq = SystemRequirementsEvaluator.CleanAndFormatRequirements(recEl.GetString());
                        }

                        bool reqUpdated = false;
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (ct.IsCancellationRequested || _activeManifestDetailItem != item) return;

                            ManifestDetailMetacriticText.Text = metacriticScore.HasValue ? metacriticScore.Value.ToString() : "-";
                            ManifestDetailMetacriticBadge.Visibility = metacriticScore.HasValue ? Visibility.Visible : Visibility.Collapsed;

                            if (!string.IsNullOrWhiteSpace(developer) || !string.IsNullOrWhiteSpace(releaseDate))
                            {
                                ManifestDetailDeveloperText.Text = !string.IsNullOrWhiteSpace(developer) ? developer : "-";
                                ManifestDetailReleaseDateText.Text = !string.IsNullOrWhiteSpace(releaseDate) ? releaseDate : "-";
                                ManifestDetailStudioGrid.Visibility = Visibility.Visible;
                            }

                            ManifestDetailPlatformWin.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
                            ManifestDetailPlatformMac.Visibility = mac ? Visibility.Visible : Visibility.Collapsed;
                            ManifestDetailPlatformLinux.Visibility = linux ? Visibility.Visible : Visibility.Collapsed;

                            if (file.IsAdult && age < 18)
                                age = 18;
                            ApplyManifestAgeRatingBadge(age);

                            if (mediaItems.Count > 0)
                            {
                                _activeMediaItems = mediaItems;
                                ManifestDetailMediaItems.ItemsSource = mediaItems;
                                ManifestDetailMediaSection.Visibility = Visibility.Visible;
                            }

                            if (string.IsNullOrWhiteSpace(file.MinimumRequirements) &&
                                string.IsNullOrWhiteSpace(file.RecommendedRequirements) &&
                                (!string.IsNullOrWhiteSpace(fetchedMinReq) || !string.IsNullOrWhiteSpace(fetchedRecReq)))
                            {
                                file.MinimumRequirements = fetchedMinReq;
                                file.RecommendedRequirements = fetchedRecReq;
                                reqUpdated = true;
                            }
                        });

                        if (reqUpdated && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                        {
                            _ = EvaluateAndRenderManifestCompatibilityAsync(file, item, ct);
                        }
                    }
                }

                // 2. Steam Store user review percentage summary
                string revUrl = $"https://store.steampowered.com/appreviews/{appId}?json=1&language=all&purchase_type=all";
                using var revCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                revCts.CancelAfter(TimeSpan.FromSeconds(5));
                using var revResp = await http.GetAsync(revUrl, revCts.Token);
                if (revResp.IsSuccessStatusCode && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                {
                    string revJson = await revResp.Content.ReadAsStringAsync(revCts.Token);
                    using var revDoc = JsonDocument.Parse(revJson);
                    if (revDoc.RootElement.TryGetProperty("query_summary", out var qsEl))
                    {
                        int pos = qsEl.TryGetProperty("total_positive", out var pEl) ? pEl.GetInt32() : 0;
                        int total = qsEl.TryGetProperty("total_reviews", out var totEl) ? totEl.GetInt32() : 0;
                        if (total > 0)
                        {
                            int pct = (int)Math.Round((pos * 100.0) / total);
                            int starCount = Math.Clamp((int)Math.Round(pct / 20.0), 1, 5);
                            string stars = new string('★', starCount) + new string('☆', 5 - starCount);

                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (ct.IsCancellationRequested || _activeManifestDetailItem != item) return;
                                ManifestDetailReviewStars.Text = stars;
                                ManifestDetailReviewScore.Text = pct.ToString();
                                ManifestDetailReviewCount.Text = $"({total:N0})";
                                ManifestDetailReviewPanel.Visibility = Visibility.Visible;
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private async Task LoadManifestRelatedAvailabilityAsync(int appId, BigPictureGameItem item, CancellationToken ct)
        {
            try
            {
                var bypassTask = R2Config.ListFilesAsync(forceRefresh: false);
                var githubBypassTask = GitHubReleaseStorageService.TryListGameBypassAssetsAsync(ct);
                var onlineFixTask = OnlineFixR2Config.ListFilesAsync("onlinefix/");
                var recordsTask = SteamDataUpdater.GetAllRecordsAsync();
                await Task.WhenAll(bypassTask, githubBypassTask, onlineFixTask, recordsTask);
                if (ct.IsCancellationRequested || _activeManifestDetailItem != item) return;

                var records = recordsTask.Result ?? new List<SteamDataUpdater.Record>();
                int? ResolveAppId(string key)
                {
                    string fileName = Path.GetFileName(key);
                    int? parsed = SteamManifestHelper.ExtractAppIdFromFilename(fileName);
                    var meta = records.FirstOrDefault(r =>
                        (parsed.HasValue && r.AppId == parsed.Value) ||
                        string.Equals(r.FileName, fileName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(r.FileName, key, StringComparison.OrdinalIgnoreCase));
                    return meta?.AppId > 0 ? meta.AppId : parsed;
                }

                bool hasBypass = (bypassTask.Result ?? new List<R2Config.R2FileInfo>()).Any(f =>
                    f.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    ResolveAppId(f.Key) == appId) ||
                    githubBypassTask.Result.Any(f => ResolveAppId(f.Name) == appId);
                bool hasOnlineFix = (onlineFixTask.Result ?? new List<R2Config.R2FileInfo>()).Any(f =>
                    ResolveAppId(f.Key) == appId);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || _activeManifestDetailItem != item) return;
                    ManifestDetailOnlineFixBadge.Visibility = hasOnlineFix ? Visibility.Visible : Visibility.Collapsed;
                    ManifestDetailBypassBadge.Visibility = hasBypass ? Visibility.Visible : Visibility.Collapsed;
                });
            }
            catch { }
        }

        private async Task LoadManifestTrainerAvailabilityAsync(string gameName, int? appId, BigPictureGameItem item, CancellationToken ct)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(gameName) || string.Equals(gameName, "Unknown Game", StringComparison.OrdinalIgnoreCase))
                    return;

                ManifestDetailTrainerLabel.Text = "CHECKING TRAINER...";
                ManifestDetailTrainerButton.IsEnabled = false;
                ManifestDetailTrainerButton.ToolTip = "Checking FLiNG & H4xMod for available trainers...";
                ManifestDetailTrainerButton.Visibility = Visibility.Visible;

                var flingTask = FlingTrainerService.FindTrainerForGameAsync(gameName, ct);
                var h4xTask = H4xModTrainerService.FindTrainersForGameAsync(gameName, ct);
                await Task.WhenAll(flingTask, h4xTask);

                if (ct.IsCancellationRequested || _activeManifestDetailItem != item)
                    return;

                var matches = new List<TrainerSourceMatch>();
                if (flingTask.Result != null)
                {
                    matches.Add(new TrainerSourceMatch
                    {
                        SourceName = "FLiNG",
                        Title = flingTask.Result.Title,
                        PostUrl = flingTask.Result.PostUrl,
                        Summary = flingTask.Result.Summary
                    });
                }
                matches.AddRange(h4xTask.Result);

                if (matches.Count == 0)
                {
                    ManifestDetailTrainerButton.Visibility = Visibility.Collapsed;
                    return;
                }

                _activeManifestTrainers = matches;
                var sources = string.Join(", ", matches.Select(m => m.SourceName).Distinct(StringComparer.OrdinalIgnoreCase));
                ManifestDetailTrainerLabel.Text = "TRAINER";
                ManifestDetailTrainerButton.IsEnabled = true;
                ManifestDetailTrainerButton.ToolTip = $"Download Trainer ({sources})";
                ManifestDetailTrainerButton.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!ct.IsCancellationRequested && _activeManifestDetailItem == item)
                    ManifestDetailTrainerButton.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadManifestSimilarGamesAsync(ManifestFile currentFile, BigPictureGameItem item, CancellationToken ct)
        {
            try
            {
                var cached = HZManifestView.GetCachedManifestFiles();
                if (cached.Count == 0 && _tabItemsCache.TryGetValue(TabManifestOrCatalog, out var manifestTabItems))
                {
                    cached = manifestTabItems
                        .Select(m => m.ManifestEntry)
                        .Where(m => m != null)
                        .Cast<ManifestFile>()
                        .ToList();
                }

                if (cached.Count == 0)
                    cached = _similarGamesCatalog ?? Array.Empty<ManifestFile>();

                if (cached.Count == 0)
                {
                    cached = await Task.Run(() =>
                    {
                        var diskJson = CacheManager.GetHzmCache("hzm_manifest_data");
                        return string.IsNullOrWhiteSpace(diskJson)
                            ? (IReadOnlyList<ManifestFile>)Array.Empty<ManifestFile>()
                            : SupabaseConfig.ParseManifestFilesFromJson(diskJson);
                    }, ct);

                    if (cached.Count == 0 && !ct.IsCancellationRequested)
                        cached = await SupabaseConfig.GetMostDownloadedManifestFilesAsync(500);

                    if (cached.Count > 0)
                        _similarGamesCatalog = cached;
                }

                if (ct.IsCancellationRequested || _activeManifestDetailItem != item || cached.Count == 0)
                    return;

                var currentGenres = (currentFile.Genre ?? string.Empty)
                    .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(g => g.Trim())
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                bool allowAdult = Allow18PlusContentPreferences.IsAllow18PlusContentEnabled();
                var matches = cached
                    .Where(m => m.AppId != currentFile.AppId && !string.IsNullOrWhiteSpace(m.Name) && (allowAdult || !m.IsAdult))
                    .Select(m =>
                    {
                        var mGenres = (m.Genre ?? string.Empty)
                            .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(g => g.Trim());
                        int overlap = currentGenres.Count == 0 ? 0 : mGenres.Count(g => currentGenres.Contains(g));
                        return new { File = m, Overlap = overlap };
                    })
                    .Where(x => currentGenres.Count == 0 || x.Overlap > 0)
                    .OrderByDescending(x => x.Overlap)
                    .ThenByDescending(x => x.File.DownloadCount ?? 0)
                    .Take(10)
                    .Select(x =>
                    {
                        if (x.File.AppId is int simAppId && simAppId > 0)
                        {
                            string? cachedPortrait = SharedHttpClient.TryGetCachedPortraitUri(simAppId, ImagesCacheDirectory);
                            if (!string.IsNullOrEmpty(cachedPortrait))
                            {
                                x.File.ThumbnailPath = cachedPortrait;
                            }
                            else
                            {
                                var targetFile = x.File;
                                _ = Task.Run(async () =>
                                {
                                    string? downloadedUri = await SharedHttpClient.EnsurePortraitCoverCachedAsync(simAppId, ImagesCacheDirectory);
                                    if (!string.IsNullOrEmpty(downloadedUri) && !ct.IsCancellationRequested)
                                    {
                                        await Dispatcher.InvokeAsync(() => targetFile.ThumbnailPath = downloadedUri);
                                    }
                                }, ct);
                            }
                        }
                        return x.File;
                    })
                    .ToList();

                if (matches.Count > 0 && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                {
                    ManifestDetailSimilarItems.ItemsSource = matches;
                    ManifestDetailSimilarSection.Visibility = Visibility.Visible;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private async void ManifestDetailTrainerButton_Click(object sender, RoutedEventArgs e)
        {
            var trainers = _activeManifestTrainers;
            if (trainers == null || trainers.Count == 0) return;

            ManifestDetailTrainerButton.IsEnabled = false;
            ManifestDetailTrainerLabel.Text = "CHECKING...";
            try
            {
                var resolveTasks = trainers.Select(t =>
                    string.Equals(t.SourceName, "H4xMod", StringComparison.OrdinalIgnoreCase)
                        ? H4xModTrainerService.ResolveVersionsAsync(t.PostUrl, t.Title)
                        : FlingTrainerService.ResolveAllVersionsAsync(t.PostUrl)).ToList();

                var resolvedGroups = await Task.WhenAll(resolveTasks);
                var allVersions = resolvedGroups.SelectMany(g => g).ToList();

                if (allVersions.Count == 0)
                {
                    Process.Start(new ProcessStartInfo(trainers[0].PostUrl) { UseShellExecute = true });
                    return;
                }

                var picker = new SteamPluginManager.UI.Dialogs.TrainerPickerDialog(_activeManifestDetailItem?.Title ?? trainers[0].Title, allVersions)
                {
                    Owner = this
                };

                if (picker.ShowDialog() != true || picker.SelectedVersion == null)
                    return;

                var chosen = picker.SelectedVersion;
                string suggestedFileName = !string.IsNullOrWhiteSpace(chosen.FileNameHint)
                    ? chosen.FileNameHint
                    : await FlingTrainerService.GetSuggestedFileNameAsync(chosen.DownloadUrl, chosen.Title, chosen.RefererUrl);

                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = $"Save {chosen.SourceName} Trainer",
                    FileName = suggestedFileName,
                    DefaultExt = Path.GetExtension(suggestedFileName),
                    Filter = "Trainer Files (*.exe;*.zip;*.rar;*.7z)|*.exe;*.zip;*.rar;*.7z|All Files (*.*)|*.*",
                    InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                };

                if (saveDialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
                    return;

                ManifestDetailTrainerLabel.Text = "DOWNLOADING...";
                await FlingTrainerService.DownloadTrainerToFileAsync(chosen.DownloadUrl, saveDialog.FileName, chosen.RefererUrl);
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{saveDialog.FileName}\"") { UseShellExecute = true });
                ModernMessageBox.Show(
                    this,
                    $"Trainer downloaded to:\n{saveDialog.FileName}\n\nNote: If Windows Defender flags the trainer, restore/allow it manually before running/extracting.",
                    "Trainer Downloaded",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureWindow] Trainer download failed: {ex.Message}");
                ModernMessageBox.Show(
                    this,
                    $"Failed to download trainer directly ({ex.Message}). Opening trainer page in browser.",
                    "Trainer Download",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Process.Start(new ProcessStartInfo(trainers[0].PostUrl) { UseShellExecute = true });
            }
            finally
            {
                ManifestDetailTrainerButton.IsEnabled = true;
                ManifestDetailTrainerLabel.Text = "TRAINER";
            }
        }

        private void ManifestDetailMediaItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureMediaItem media)
            {
                _ = OpenBigPictureMediaItemAsync(media, preserveFocus: false);
            }
        }

        private async Task OpenBigPictureMediaItemAsync(BigPictureMediaItem media, bool preserveFocus = false)
        {
            bool wasClosed = BigPictureMediaOverlay.Visibility != Visibility.Visible;
            if (wasClosed)
                _preMediaFocusElement = _focusedElement;

            _activeMediaIndex = _activeMediaItems.IndexOf(media);
            var navVis = _activeMediaItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            BigPictureMediaPrevButton.Visibility = navVis;
            BigPictureMediaNextButton.Visibility = navVis;

            BigPictureMediaTitle.Text = !string.IsNullOrWhiteSpace(media.Title)
                ? media.Title
                : (_activeManifestDetailItem?.Title ?? "Media Preview");

            if (!string.IsNullOrWhiteSpace(media.VideoUrl))
            {
                _isVideoActive = true;
                _isVideoPlaying = true;
                _isVideoMuted = false;
                BigPictureVideoPlayPauseButton.Content = "Pause";
                BigPictureVideoMuteButton.Content = "Mute";
                BigPictureVideoControlsBar.Visibility = Visibility.Visible;

                BigPictureMediaImage.Source = null;
                BigPictureMediaImage.Visibility = Visibility.Collapsed;
                BigPictureTrailerWebView.Visibility = Visibility.Visible;
                BigPictureMediaOverlay.Visibility = Visibility.Visible;
                if (!preserveFocus || wasClosed)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (BigPictureMediaOverlay.Visibility == Visibility.Visible)
                            SetFocusedElement(BigPictureVideoPlayPauseButton, bringIntoView: false, playSound: false);
                    }));
                }

                try
                {
                    if (BigPictureTrailerWebView.CoreWebView2 == null)
                    {
                        string userDataFolder = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "SteamPluginManager",
                            "WebView2_BigPicture");
                        CoreWebView2Environment env;
                        try
                        {
                            var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
                            env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, opts);
                        }
                        catch
                        {
                            env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                        }
                        await BigPictureTrailerWebView.EnsureCoreWebView2Async(env);
                    }

                    string safeVideoJson = JsonSerializer.Serialize(media.VideoUrl);
                    string safePosterJson = JsonSerializer.Serialize(media.ThumbnailUrl ?? string.Empty);
                    bool isHls = media.VideoUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);

                    string html = $$"""
                        <!DOCTYPE html>
                        <html>
                        <head>
                          <meta charset="utf-8" />
                          <style>
                            html, body { margin:0; padding:0; width:100%; height:100%; background:#000; display:flex; align-items:center; justify-content:center; overflow:hidden; font-family:Segoe UI,sans-serif; }
                            video { width:100%; height:100%; max-height:100vh; background:#000; outline:none; }
                          </style>
                          {{(isHls ? "<script src=\"https://cdn.jsdelivr.net/npm/hls.js@1/dist/hls.min.js\"></script>" : "")}}
                        </head>
                        <body>
                          <video id="player" controls autoplay playsinline poster={{safePosterJson}}></video>
                          <script>
                            (function() {
                              var video = document.getElementById('player');
                              var url = {{safeVideoJson}};
                              function tryPlay() {
                                var p = video.play();
                                if (p && p.catch) {
                                  p.catch(function() {
                                    video.muted = true;
                                    video.play().catch(function(){});
                                  });
                                }
                              }
                              window.__bpTogglePlay = function() {
                                if (!video) return false;
                                if (video.paused || video.ended) { tryPlay(); return true; }
                                video.pause();
                                return false;
                              };
                              window.__bpSeek = function(sec) {
                                if (!video) return;
                                try { video.currentTime = Math.max(0, Math.min((video.duration || 99999), video.currentTime + sec)); } catch(e) {}
                              };
                              window.__bpToggleMute = function() {
                                if (!video) return false;
                                video.muted = !video.muted;
                                return !!video.muted;
                              };
                              if ({{(isHls ? "true" : "false")}} && window.Hls && Hls.isSupported()) {
                                var hls = new Hls();
                                hls.loadSource(url);
                                hls.attachMedia(video);
                                hls.on(Hls.Events.MANIFEST_PARSED, function() { tryPlay(); });
                              } else {
                                video.src = url;
                                tryPlay();
                              }
                            })();
                          </script>
                        </body>
                        </html>
                        """;

                    BigPictureTrailerWebView.NavigateToString(html);
                    Focus();
                    return;
                }
                catch (Exception ex)
                {
                    Logger.Log($"[BigPictureWindow] Trailer WebView2 playback error: {ex.Message}");
                }

                CloseBigPictureMediaPreview();
                if (_activeManifestDetailItem?.SteamAppId is int steamAppId && steamAppId > 0)
                {
                    try { Process.Start(new ProcessStartInfo($"https://store.steampowered.com/app/{steamAppId}") { UseShellExecute = true }); } catch { }
                }
                return;
            }

            if (!string.IsNullOrWhiteSpace(media.FullUrl))
            {
                _isVideoActive = false;
                BigPictureVideoControlsBar.Visibility = Visibility.Collapsed;
                BigPictureTrailerWebView.Visibility = Visibility.Collapsed;
                try { BigPictureTrailerWebView.CoreWebView2?.Navigate("about:blank"); } catch { }
                var bmp = await LoadFrozenBitmapAsync(media.FullUrl, 0, CancellationToken.None);
                if (bmp != null)
                {
                    BigPictureMediaImage.Source = bmp;
                    BigPictureMediaImage.Visibility = Visibility.Visible;
                    BigPictureMediaOverlay.Visibility = Visibility.Visible;
                    if (!preserveFocus || wasClosed)
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                        {
                            if (BigPictureMediaOverlay.Visibility == Visibility.Visible)
                                SetFocusedElement(BigPictureMediaCloseButton, bringIntoView: false, playSound: false);
                        }));
                    }
                }
            }
        }

        private async void BigPictureVideoPlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (BigPictureTrailerWebView.CoreWebView2 == null) return;
            try
            {
                string res = await BigPictureTrailerWebView.CoreWebView2.ExecuteScriptAsync("window.__bpTogglePlay ? window.__bpTogglePlay() : false");
                _isVideoPlaying = string.Equals(res?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
                BigPictureVideoPlayPauseButton.Content = _isVideoPlaying ? "Pause" : "Play";
            }
            catch { }
        }

        private async void BigPictureVideoRewindButton_Click(object sender, RoutedEventArgs e)
        {
            if (BigPictureTrailerWebView.CoreWebView2 == null) return;
            try { await BigPictureTrailerWebView.CoreWebView2.ExecuteScriptAsync("window.__bpSeek && window.__bpSeek(-10)"); } catch { }
        }

        private async void BigPictureVideoForwardButton_Click(object sender, RoutedEventArgs e)
        {
            if (BigPictureTrailerWebView.CoreWebView2 == null) return;
            try { await BigPictureTrailerWebView.CoreWebView2.ExecuteScriptAsync("window.__bpSeek && window.__bpSeek(10)"); } catch { }
        }

        private async void BigPictureVideoMuteButton_Click(object sender, RoutedEventArgs e)
        {
            if (BigPictureTrailerWebView.CoreWebView2 == null) return;
            try
            {
                string res = await BigPictureTrailerWebView.CoreWebView2.ExecuteScriptAsync("window.__bpToggleMute ? window.__bpToggleMute() : false");
                _isVideoMuted = string.Equals(res?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
                BigPictureVideoMuteButton.Content = _isVideoMuted ? "Unmute" : "Mute";
            }
            catch { }
        }

        private void BigPictureMediaPrevButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeMediaItems.Count <= 1) return;
            int next = (_activeMediaIndex - 1 + _activeMediaItems.Count) % _activeMediaItems.Count;
            _ = OpenBigPictureMediaItemAsync(_activeMediaItems[next], preserveFocus: true);
        }

        private void BigPictureMediaNextButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeMediaItems.Count <= 1) return;
            int next = (_activeMediaIndex + 1) % _activeMediaItems.Count;
            _ = OpenBigPictureMediaItemAsync(_activeMediaItems[next], preserveFocus: true);
        }

        private void CloseBigPictureMediaPreview()
        {
            bool wasOpen = BigPictureMediaOverlay.Visibility == Visibility.Visible;
            _isVideoActive = false;
            BigPictureVideoControlsBar.Visibility = Visibility.Collapsed;
            BigPictureMediaOverlay.Visibility = Visibility.Collapsed;
            BigPictureMediaImage.Source = null;
            BigPictureMediaImage.Visibility = Visibility.Collapsed;
            BigPictureTrailerWebView.Visibility = Visibility.Collapsed;
            try { BigPictureTrailerWebView.CoreWebView2?.Navigate("about:blank"); } catch { }

            if (wasOpen)
            {
                var prev = _preMediaFocusElement;
                _preMediaFocusElement = null;
                if (_isDetailOpen && prev != null && prev.IsVisible && prev.IsEnabled)
                    SetFocusedElement(prev, bringIntoView: true, playSound: false);
                else if (_isDetailOpen && ManifestDetailHost.Visibility == Visibility.Visible)
                    SetFocusedElement(ManifestDetailPrimaryButton, bringIntoView: false, playSound: false);
                else
                    SetFocusedElement(null, bringIntoView: false, playSound: false);
            }
        }

        private void CloseBigPictureMediaPreview_Click(object sender, RoutedEventArgs e) => CloseBigPictureMediaPreview();

        private void ManifestDetailSimilarCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ManifestFile similarFile)
            {
                BigPictureSoundPlayer.PlayConfirm();
                ShowManifestDetail(similarFile);
            }
        }

        private void ManifestDetailMediaLeftBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollManifestStrip(ManifestDetailMediaScroll, -560);

        private void ManifestDetailMediaRightBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollManifestStrip(ManifestDetailMediaScroll, 560);

        private void ManifestDetailSimilarLeftBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollManifestStrip(ManifestDetailSimilarScroll, -500);

        private void ManifestDetailSimilarRightBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollManifestStrip(ManifestDetailSimilarScroll, 500);

        private void ManifestDetailScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
            UpdateFocusHighlightVisual();

        private void RecompDetailScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
            UpdateFocusHighlightVisual();

        private void ManifestDetailMediaScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateManifestStripArrows(ManifestDetailMediaScroll, ManifestDetailMediaLeftBtn, ManifestDetailMediaRightBtn);
            UpdateFocusHighlightVisual();
        }

        private void ManifestDetailSimilarScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateManifestStripArrows(ManifestDetailSimilarScroll, ManifestDetailSimilarLeftBtn, ManifestDetailSimilarRightBtn);
            UpdateFocusHighlightVisual();
        }

        private static void UpdateManifestStripArrows(ScrollViewer? sv, UIElement? leftBtn, UIElement? rightBtn)
        {
            if (sv == null) return;
            if (leftBtn != null)
                leftBtn.Visibility = sv.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (rightBtn != null)
                rightBtn.Visibility = sv.ScrollableWidth > 1 && sv.HorizontalOffset < sv.ScrollableWidth - 1
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private static void ScrollManifestStrip(ScrollViewer? sv, double delta)
        {
            if (sv == null || sv.ScrollableWidth <= 0) return;
            double next = Math.Clamp(sv.HorizontalOffset + delta, 0, sv.ScrollableWidth);
            sv.ScrollToHorizontalOffset(next);
        }

        private ScrollViewer? _dragScrollViewer;
        private Point _dragStartPoint;
        private double _dragStartOffset;
        private bool _isHorizontalDragging;
        private readonly Dictionary<ScrollViewer, DispatcherTimer> _stripScrollTimers = new();
        private readonly Dictionary<ScrollViewer, double> _stripTargetOffsets = new();

        private void InitializeHomeMouseScrolling()
        {
            AttachHomeHorizontalStripMouse(HomeDockScrollViewer, HomeDockLeftBtn, HomeDockRightBtn, step: 360, allowPlainWheel: false);
            AttachHomeHorizontalStripMouse(HomeShelf1Scroll, HomeShelf1LeftBtn, HomeShelf1RightBtn, step: 560, allowPlainWheel: false);
            AttachHomeHorizontalStripMouse(HomeShelf2Scroll, HomeShelf2LeftBtn, HomeShelf2RightBtn, step: 560, allowPlainWheel: false);
            AttachHomeHorizontalStripMouse(HomeShelf3Scroll, HomeShelf3LeftBtn, HomeShelf3RightBtn, step: 560, allowPlainWheel: false);
        }

        private void ScheduleHomeStripArrowRefresh()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                UpdateManifestStripArrows(HomeDockScrollViewer, HomeDockLeftBtn, HomeDockRightBtn);
                UpdateManifestStripArrows(HomeShelf1Scroll, HomeShelf1LeftBtn, HomeShelf1RightBtn);
                UpdateManifestStripArrows(HomeShelf2Scroll, HomeShelf2LeftBtn, HomeShelf2RightBtn);
                UpdateManifestStripArrows(HomeShelf3Scroll, HomeShelf3LeftBtn, HomeShelf3RightBtn);
            }));
        }

        private void AttachHomeHorizontalStripMouse(ScrollViewer? sv, Button? leftBtn, Button? rightBtn, double step, bool allowPlainWheel)
        {
            if (sv == null) return;

            if (leftBtn != null)
                leftBtn.Click += (_, _) => SmoothScrollStripHorizontal(sv, -step);
            if (rightBtn != null)
                rightBtn.Click += (_, _) => SmoothScrollStripHorizontal(sv, step);

            sv.ScrollChanged += (_, _) => UpdateManifestStripArrows(sv, leftBtn, rightBtn);
            sv.SizeChanged += (_, _) => UpdateManifestStripArrows(sv, leftBtn, rightBtn);

            sv.PreviewMouseWheel += (_, e) =>
            {
                bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (!allowPlainWheel && !shiftHeld)
                {
                    if (HomeScrollViewer != null && HomeScrollViewer.ScrollableHeight > 0)
                    {
                        HomeScrollViewer.ScrollToVerticalOffset(
                            Math.Clamp(HomeScrollViewer.VerticalOffset - e.Delta * 0.85, 0, HomeScrollViewer.ScrollableHeight));
                        e.Handled = true;
                    }
                    return;
                }

                if (sv.ScrollableWidth <= 0)
                    return;

                SmoothScrollStripHorizontal(sv, -e.Delta * 1.15);
                e.Handled = true;
            };

            sv.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (sv.ScrollableWidth <= 0) return;
                _dragScrollViewer = sv;
                _dragStartPoint = e.GetPosition(sv);
                _dragStartOffset = sv.HorizontalOffset;
                _isHorizontalDragging = false;
            };

            sv.PreviewMouseMove += (_, e) =>
            {
                if (_dragScrollViewer != sv || e.LeftButton != MouseButtonState.Pressed)
                    return;

                Point current = e.GetPosition(sv);
                double dx = current.X - _dragStartPoint.X;
                double dy = current.Y - _dragStartPoint.Y;

                if (!_isHorizontalDragging && Math.Abs(dx) > 6 && Math.Abs(dx) > Math.Abs(dy))
                {
                    _isHorizontalDragging = true;
                    sv.CaptureMouse();
                    sv.Cursor = Cursors.ScrollWE;
                }

                if (_isHorizontalDragging)
                {
                    sv.ScrollToHorizontalOffset(Math.Clamp(_dragStartOffset - dx, 0, sv.ScrollableWidth));
                    e.Handled = true;
                }
            };

            sv.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (_dragScrollViewer != sv)
                    return;

                bool wasDragging = _isHorizontalDragging;
                EndHorizontalDrag(sv);
                if (wasDragging)
                    e.Handled = true;
            };

            sv.LostMouseCapture += (_, _) =>
            {
                if (_dragScrollViewer == sv)
                    EndHorizontalDrag(sv);
            };
        }

        private void EndHorizontalDrag(ScrollViewer sv)
        {
            _dragScrollViewer = null;
            _isHorizontalDragging = false;
            sv.Cursor = null;
            if (sv.IsMouseCaptured)
                sv.ReleaseMouseCapture();
        }

        private void SmoothScrollStripHorizontal(ScrollViewer sv, double delta)
        {
            if (sv.ScrollableWidth <= 0) return;

            bool isAnimating = _stripScrollTimers.TryGetValue(sv, out var oldTimer) && oldTimer.IsEnabled;
            if (oldTimer != null)
                oldTimer.Stop();

            double start = sv.HorizontalOffset;
            double baseTarget = isAnimating && _stripTargetOffsets.TryGetValue(sv, out var prevTarget)
                ? prevTarget
                : start;
            double target = Math.Clamp(baseTarget + delta, 0, sv.ScrollableWidth);
            if (Math.Abs(target - start) < 1)
            {
                _stripTargetOffsets.Remove(sv);
                return;
            }
            _stripTargetOffsets[sv] = target;

            var sw = Stopwatch.StartNew();
            const double durationMs = 200.0;
            var timer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            timer.Tick += (_, _) =>
            {
                double t = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                sv.ScrollToHorizontalOffset(start + ((target - start) * eased));
                if (t >= 1.0)
                {
                    timer.Stop();
                    _stripTargetOffsets.Remove(sv);
                }
            };
            _stripScrollTimers[sv] = timer;
            timer.Start();
        }

        private void UpdateManifestDetailButtons()
        {
            var item = _activeManifestDetailItem;
            if (item == null) return;

            bool inLib = item.IsInstalled;
            if (inLib)
            {
                ManifestDetailStatusBadge.Background = InstalledBadgeBg;
                ManifestDetailStatusBadge.BorderBrush = InstalledBadgeBorder;
                ManifestDetailStatusText.Text = "In Library";
                ManifestDetailStatusText.Foreground = InstalledBadgeFg;

                ManifestDetailPrimaryButton.Tag = "Stop";
                ManifestDetailPrimaryLabel.Text = "REMOVE FROM LIBRARY";
                ManifestDetailSecondaryButton.Visibility = Visibility.Visible;
                ManifestDetailSecondaryLabel.Text = "Re-Add to Library";
            }
            else
            {
                ManifestDetailStatusBadge.Background = AccentBadgeBg;
                ManifestDetailStatusBadge.BorderBrush = AccentBadgeBorder;
                ManifestDetailStatusText.Text = "Manifest";
                ManifestDetailStatusText.Foreground = AccentBadgeFg;

                ManifestDetailPrimaryButton.Tag = "Install";
                ManifestDetailPrimaryLabel.Text = "ADD TO LIBRARY";
                ManifestDetailSecondaryButton.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadManifestDetailAssetsAsync(BigPictureGameItem item, CancellationToken ct)
        {
            try
            {
                if (item.SteamAppId is int appId && appId > 0)
                {
                    if (!_logoBitmapCache.ContainsKey(item.Id))
                    {
                        var (_, cachedLogo) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(appId, ImagesCacheDirectory, null);
                        string? resolvedLogo = cachedLogo ?? await SharedHttpClient.EnsureLogoCachedAsync(appId, ImagesCacheDirectory, null, ct);
                        if (!string.IsNullOrWhiteSpace(resolvedLogo) && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                        {
                            var logoBmp = await Task.Run(() => LoadFrozenBitmapAsync(resolvedLogo, decodeWidth: 640, ct), ct);
                            if (logoBmp != null && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                            {
                                CacheBoundedBitmap(_logoBitmapCache, _logoCacheOrder, item.Id, logoBmp, 24);
                                ManifestDetailHeroLogoImage.Source = logoBmp;
                                ManifestDetailHeroLogoImage.Visibility = Visibility.Visible;
                                ManifestDetailTitleText.Visibility = Visibility.Collapsed;
                            }
                        }
                    }

                    if (!_heroBitmapCache.ContainsKey(item.Id))
                    {
                        string? heroPath = await SharedHttpClient.EnsureHeroCachedAsync(
                            appId, ImagesCacheDirectory, item.SteamEntry?.ParentAppId, ct);
                        if (!string.IsNullOrWhiteSpace(heroPath) && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                        {
                            var heroBmp = await Task.Run(() => LoadFrozenBitmapAsync(heroPath, 1920, ct), ct);
                            if (heroBmp != null && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                            {
                                ManifestDetailBackdropBrush.ImageSource = heroBmp;
                                if (SharedHttpClient.IsHighResHeroCachePath(heroPath))
                                    CacheBoundedBitmap(_heroBitmapCache, _heroCacheOrder, item.Id, heroBmp, 24);
                            }
                        }
                    }

                    var rawCachedDlc = CacheManager.GetCachedDlcItems(appId);
                    var cachedDlc = rawCachedDlc != null
                        ? SupabaseDlcService.FilterValidDlcItems(rawCachedDlc, appId, item.Title)
                        : null;
                    if (cachedDlc != null && cachedDlc.Count > 0 && !ct.IsCancellationRequested && _activeManifestDetailItem == item)
                    {
                        ApplyManifestDlcDisplay(cachedDlc);
                    }
                    else
                    {
                        _activeManifestDlcItems = new List<DLCItem>();
                        ManifestDetailDlcList.ItemsSource = null;
                        ManifestDetailDlcHeaderText.Text = "INCLUDED DLCs";
                        ManifestDetailDlcStatusText.Text = "Loading DLC list...";
                        ManifestDetailDlcStatusText.Visibility = Visibility.Visible;
                        ManifestDetailDlcShowMoreButton.Visibility = Visibility.Collapsed;
                    }

                    string? manifestFolderPath = item.ManifestEntry?.FolderPath;
                    bool allowLuaFallback = item.ManifestEntry == null ||
                                            item.ManifestEntry.IsFolderStorage ||
                                            string.IsNullOrWhiteSpace(item.ManifestEntry.FileUrl) ||
                                            item.ManifestEntry.FileUrl.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);

                    var freshDlc = await SupabaseDlcService.GetOrFetchDlcItemsAsync(
                        appId,
                        manifestFolderPath,
                        allowLuaFallback,
                        ct,
                        baseGameName: item.Title);
                    if (ct.IsCancellationRequested || _activeManifestDetailItem != item) return;

                    var effectiveDlc = freshDlc.Count > 0 ? freshDlc : (cachedDlc ?? new List<DLCItem>());
                    if (effectiveDlc.Count > 0)
                    {
                        ApplyManifestDlcDisplay(effectiveDlc);
                    }
                    else
                    {
                        _activeManifestDlcItems = new List<DLCItem>();
                        ManifestDetailDlcList.ItemsSource = null;
                        ManifestDetailDlcHeaderText.Text = "INCLUDED DLCs (0)";
                        ManifestDetailDlcStatusText.Text = "No DLCs listed for this manifest.";
                        ManifestDetailDlcStatusText.Visibility = Visibility.Visible;
                        ManifestDetailDlcShowMoreButton.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    _activeManifestDlcItems = new List<DLCItem>();
                    ManifestDetailDlcList.ItemsSource = null;
                    ManifestDetailDlcHeaderText.Text = "INCLUDED DLCs (0)";
                    ManifestDetailDlcStatusText.Text = "No AppID associated with this entry.";
                    ManifestDetailDlcStatusText.Visibility = Visibility.Visible;
                    ManifestDetailDlcShowMoreButton.Visibility = Visibility.Collapsed;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private List<DLCItem> _activeManifestDlcItems = new();

        private void ApplyManifestDlcDisplay(List<DLCItem> items)
        {
            _activeManifestDlcItems = items;
            ManifestDetailDlcList.ItemsSource = items.Take(4).ToList();
            ManifestDetailDlcHeaderText.Text = $"INCLUDED DLCs ({items.Count})";
            ManifestDetailDlcStatusText.Visibility = Visibility.Collapsed;
            if (items.Count > 4)
            {
                ManifestDetailDlcShowMoreButton.Content = $"Show More ({items.Count - 4} more)";
                ManifestDetailDlcShowMoreButton.Visibility = Visibility.Visible;
            }
            else
            {
                ManifestDetailDlcShowMoreButton.Visibility = Visibility.Collapsed;
            }
        }

        private bool _isDlcModalOpen => ManifestDlcModalOverlay.Visibility == Visibility.Visible;

        private void ManifestDetailDlcShowMoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeManifestDlcItems.Count == 0)
                return;

            ManifestDlcModalCountText.Text = _activeManifestDlcItems.Count.ToString();
            ManifestDlcModalList.ItemsSource = _activeManifestDlcItems;
            ManifestDlcModalScroll.ScrollToTop();
            ManifestDlcModalOverlay.Visibility = Visibility.Visible;
            BigPictureSoundPlayer.PlayConfirm();
        }

        private void CloseManifestDlcModal()
        {
            if (!_isDlcModalOpen) return;
            ManifestDlcModalOverlay.Visibility = Visibility.Collapsed;
            BigPictureSoundPlayer.PlayBack();
        }

        private void CloseManifestDlcModal_Click(object sender, RoutedEventArgs e) => CloseManifestDlcModal();

        private void ManifestDlcModalOverlay_BackdropClick(object sender, MouseButtonEventArgs e) => CloseManifestDlcModal();

        private async void ManifestDetailPrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            var item = _activeManifestDetailItem;
            if (item == null || _isActionRunning) return;
            await ExecuteManifestActionAsync(item, isRemove: item.IsInstalled);
            UpdateManifestDetailButtons();
        }

        private async void ManifestDetailSecondaryButton_Click(object sender, RoutedEventArgs e)
        {
            var item = _activeManifestDetailItem;
            if (item == null || _isActionRunning || !item.IsInstalled) return;
            await ExecuteManifestActionAsync(item, isRemove: false);
            UpdateManifestDetailButtons();
        }

        public void ShowBypassDetail(BypassFile file)
        {
            if (file == null) return;
            var view = new GameBypassDetailView { DataContext = _mainWindow };
            view.SetFile(file);
            OpenEmbeddedDetailControl(file.Name, view);
        }

        public void ShowOnlineFixDetail(OnlineFixFile file)
        {
            if (file == null) return;
            var view = new OnlineFixDetailView { DataContext = _mainWindow };
            view.SetFile(file);
            OpenEmbeddedDetailControl(file.Name, view);
        }

        public void ShowBigPictureToast(string message) => ShowToast(message);

        public void ShowBigPictureMediaLightbox(string title, string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath))
                return;

            _preMediaFocusElement = _focusedElement;
            _activeMediaItems = new List<BigPictureMediaItem>
            {
                new BigPictureMediaItem { Title = title, ThumbnailUrl = imagePath, FullUrl = imagePath }
            };
            _activeMediaIndex = 0;
            BigPictureMediaPrevButton.Visibility = Visibility.Collapsed;
            BigPictureMediaNextButton.Visibility = Visibility.Collapsed;
            _ = OpenBigPictureMediaItemAsync(_activeMediaItems[0], preserveFocus: false);
        }

        public void OpenEmbeddedFeatureView(string? title, object featureView)
            => OpenEmbeddedDetailControl(title, featureView);

        private void ToggleQuickSettings()
        {
            if (_isDetailOpen
                && BigPictureFeatureHost.Visibility == Visibility.Visible
                && EmbeddedDetailHost.Content is BigPictureSettingsView)
            {
                if (CloseEmbeddedDetail())
                    BigPictureSoundPlayer.PlayBack();
                return;
            }

            if (BigPictureMediaOverlay.Visibility == Visibility.Visible)
                CloseBigPictureMediaPreview();
            if (_isPickerOpen)
                CloseConsolePicker(restoreFocus: false);
            if (_isSystemMenuOpen)
                CloseSystemMenuOverlay(restoreFocus: false);
            if (_isSearchOpen)
                CloseSearchOverlay();
            if (_isOptionsOpen)
                CloseOptionsOverlay(restoreFocus: false);

            BigPictureSoundPlayer.PlayConfirm();
            OpenEmbeddedFeatureView("Settings", new BigPictureSettingsView());
        }

        private void OpenEmbeddedDetailControl(string? title, object detailView)
        {
            if (!_isDetailOpen)
                _preOverlayFocusElement = _focusedElement;

            DetailBottomContextText.Text = string.IsNullOrWhiteSpace(title)
                ? "CONSOLE"
                : title.Trim().ToUpperInvariant();
            FeatureBackdropBrush.ImageSource = (_isBackdropAVisible ? BackdropBrushA.ImageSource : BackdropBrushB.ImageSource)
                ?? BackdropBrushA.ImageSource
                ?? BackdropBrushB.ImageSource;
            _detailAnimGen++;
            FeatureInlineProgressPanel.Visibility = Visibility.Collapsed;
            RecompDetailHost.Visibility = Visibility.Collapsed;
            ManifestDetailHost.Visibility = Visibility.Collapsed;
            BigPictureFeatureHost.Visibility = Visibility.Visible;
            EmbeddedDetailHost.Content = detailView;
            DetailOverlay.Visibility = Visibility.Visible;
            _isDetailOpen = true;
            RefreshCarouselItemFocusState();
            BigPictureMotion.Fade(DetailOverlay, 0.0, 1.0, 200);
            BigPictureMotion.ScaleFadeIn(BigPictureFeatureHost, 0.98, 24, 240, fromOpacity: 0.0, onCompleted: BeginFocusTrackForAnimation());
            FocusFirstInScope(EmbeddedDetailHost);
        }

        private void ShowRecompDetail(BigPictureGameItem item)
        {
            var app = item.RecompAppEntry;
            if (app == null) return;

            if (!_isDetailOpen)
                _preOverlayFocusElement = _focusedElement;

            _manifestDetailCts?.Cancel();
            _manifestDetailCts = new CancellationTokenSource();
            var ct = _manifestDetailCts.Token;

            _activeRecompDetailItem = item;
            _activeManifestDetailItem = null;
            string originLabel = string.IsNullOrWhiteSpace(app.OriginDisplayName) ? "PC RECOMP" : app.OriginDisplayName.ToUpperInvariant();
            DetailBottomContextText.Text = $"HZ RECOMP  ·  {originLabel}";
            RecompDetailOriginText.Text = originLabel;
            RecompDetailTitleText.Text = item.Title;
            RecompDetailTitleText.Visibility = Visibility.Visible;
            RecompDetailHeroLogoImage.Source = null;
            RecompDetailHeroLogoImage.Visibility = Visibility.Collapsed;
            RecompDetailMetaText.Text = $"Version {app.Version}  ·  {app.FormattedDownloads} Downloads  ·  {app.Size}";
            RecompDetailBlurbText.Text = app.AboutParagraphs.Count > 0 ? string.Join("\n\n", app.AboutParagraphs) : item.Description;

            if (_logoBitmapCache.TryGetValue(item.Id, out var cachedLogo))
            {
                RecompDetailHeroLogoImage.Source = cachedLogo;
                RecompDetailHeroLogoImage.Visibility = Visibility.Visible;
                RecompDetailTitleText.Visibility = Visibility.Collapsed;
            }
            else if (!string.IsNullOrWhiteSpace(item.LogoUrl))
            {
                _ = LoadRecompDetailLogoAsync(item, ct);
            }

            RecompDetailBackdropBrush.ImageSource = _heroBitmapCache.TryGetValue(item.Id, out var hero)
                ? hero
                : (BackdropBrushA.ImageSource ?? BackdropBrushB.ImageSource);

            RecompDetailProgressPanel.Visibility = Visibility.Collapsed;
            UpdateRecompDetailButton();

            _detailAnimGen++;
            BigPictureFeatureHost.Visibility = Visibility.Collapsed;
            EmbeddedDetailHost.Content = null;
            ManifestDetailHost.Visibility = Visibility.Collapsed;
            RecompDetailHost.Visibility = Visibility.Visible;
            DetailOverlay.Visibility = Visibility.Visible;
            _isDetailOpen = true;
            RecompDetailScroll.ScrollToTop();
            RefreshCarouselItemFocusState();
            BigPictureMotion.Fade(DetailOverlay, 0.0, 1.0, 200);
            BigPictureMotion.ScaleFadeIn(RecompDetailHost, 0.98, 24, 250, fromOpacity: 0.0, onCompleted: BeginFocusTrackForAnimation());
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_isDetailOpen && RecompDetailHost.Visibility == Visibility.Visible)
                    SetFocusedElement(RecompDetailPrimaryButton, bringIntoView: true, playSound: false);
            }));
        }

        private async Task LoadRecompDetailLogoAsync(BigPictureGameItem item, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(item.LogoUrl))
                return;
            try
            {
                var logoBmp = await Task.Run(() => LoadFrozenBitmapAsync(item.LogoUrl, decodeWidth: 640, ct), ct);
                if (logoBmp != null && !ct.IsCancellationRequested && _activeRecompDetailItem == item)
                {
                    CacheBoundedBitmap(_logoBitmapCache, _logoCacheOrder, item.Id, logoBmp, 24);
                    RecompDetailHeroLogoImage.Source = logoBmp;
                    RecompDetailHeroLogoImage.Visibility = Visibility.Visible;
                    RecompDetailTitleText.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private void UpdateRecompDetailButton()
        {
            var item = _activeRecompDetailItem;
            if (item == null) return;

            if (_isInstallingRecomp)
            {
                RecompDetailPrimaryButton.Content = "CANCEL INSTALL";
                RecompDetailPrimaryButton.IsEnabled = true;
                return;
            }

            if (item.IsInstalled && item.RecompInstalledEntry != null)
            {
                RecompDetailPrimaryButton.Content = item.IsRunning ? "STOP GAME" : "PLAY GAME";
                RecompDetailPrimaryButton.IsEnabled = true;
            }
            else if (item.RecompAppEntry?.IsComingSoon == true)
            {
                RecompDetailPrimaryButton.Content = "COMING SOON";
                RecompDetailPrimaryButton.IsEnabled = false;
            }
            else
            {
                RecompDetailPrimaryButton.Content = "INSTALL";
                RecompDetailPrimaryButton.IsEnabled = true;
            }
        }

        private async void RecompDetailPrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            var item = _activeRecompDetailItem;
            if (item?.RecompAppEntry == null) return;

            if (_isInstallingRecomp)
            {
                _recompInstallCts?.Cancel();
                return;
            }

            if (item.IsInstalled && item.RecompInstalledEntry != null)
            {
                LaunchOrStopInstalledRecomp(item);
                UpdateRecompDetailButton();
                return;
            }

            if (item.RecompAppEntry.IsComingSoon)
                return;

            _isInstallingRecomp = true;
            _recompInstallCts = new CancellationTokenSource();
            var ct = _recompInstallCts.Token;
            RecompDetailProgressPanel.Visibility = Visibility.Visible;
            RecompInstallProgressBar.IsIndeterminate = true;
            RecompInstallStatusText.Text = "Fetching Windows release assets...";
            UpdateRecompDetailButton();

            try
            {
                var assets = await RecompService.GetLatestWindowsAssetsAsync(item.RecompAppEntry.Repo, ct);
                if (assets.Count == 0)
                {
                    ShowToast("No Windows release build found");
                    return;
                }

                var asset = assets[0];
                string installDir = Path.Combine(
                    RecompService.GetDefaultInstallBaseDir(),
                    RecompService.GetSafePathSegment(item.RecompAppEntry.Name, item.RecompAppEntry.Id));

                RecompInstallProgressBar.IsIndeterminate = false;
                var installed = await RecompService.DownloadAndInstallAsync(
                    item.RecompAppEntry,
                    asset,
                    installDir,
                    update => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        RecompInstallProgressBar.Value = Math.Clamp(update.Percent, 0, 100);
                        RecompInstallStatusText.Text = $"{update.Status} ({update.Percent:F0}%)";
                    })),
                    ct);

                item.RecompInstalledEntry = installed;
                item.InstallPath = installed.InstallPath;
                item.IsInstalled = true;
                item.PrimaryActionKind = "Play";
                _tabItemsCache.Remove(TabHome);
                _tabItemsCache.Remove(TabLibrary);
                UpdatePrimaryButtonVisual();
                RecompInstallStatusText.Text = "Installed cleanly! Ready to play.";
                ShowToast($"{item.Title} installed");
            }
            catch (OperationCanceledException)
            {
                RecompInstallStatusText.Text = "Install cancelled.";
            }
            catch (Exception ex)
            {
                RecompInstallStatusText.Text = $"Install failed: {ex.Message}";
                ShowToast("Install failed");
            }
            finally
            {
                _isInstallingRecomp = false;
                RecompInstallProgressBar.IsIndeterminate = false;
                UpdateRecompDetailButton();
            }
        }

        public bool CloseEmbeddedDetail()
        {
            if (!_isDetailOpen)
                return false;

            if (_isInstallingRecomp)
                _recompInstallCts?.Cancel();

            CloseBigPictureMediaPreview();
            _manifestDetailCts?.Cancel();
            _isDetailOpen = false;
            _activeRecompDetailItem = null;
            _activeManifestDetailItem = null;
            _activeManifestTrainers = new();
            _activeMediaItems.Clear();
            _activeMediaIndex = -1;

            int gen = ++_detailAnimGen;
            UIElement activeHost = ManifestDetailHost.Visibility == Visibility.Visible
                ? ManifestDetailHost
                : (RecompDetailHost.Visibility == Visibility.Visible ? RecompDetailHost : BigPictureFeatureHost);

            BigPictureMotion.SlideFadeOut(activeHost, 0, 18, 150);
            BigPictureMotion.Fade(DetailOverlay, 1.0, 0.0, 155, onCompleted: () =>
            {
                if (_detailAnimGen != gen || _isDetailOpen)
                    return;

                DetailOverlay.Visibility = Visibility.Collapsed;
                BigPictureMotion.ResetVisibleState(DetailOverlay);
                BigPictureMotion.ResetVisibleState(activeHost);
                EmbeddedDetailHost.Content = null;
                BigPictureFeatureHost.Visibility = Visibility.Collapsed;
                ManifestDetailHost.Visibility = Visibility.Collapsed;
                RecompDetailHost.Visibility = Visibility.Collapsed;
            });

            var prev = _preOverlayFocusElement;
            _preOverlayFocusElement = null;
            if (!IsHomeActive && _visibleGames.Count == 0)
                SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
            else if (prev != null && !GamepadFocus.IsDescendantOf(prev, DetailOverlay) && prev.IsVisible && prev.IsEnabled)
                SetFocusedElement(prev, bringIntoView: false, playSound: false);
            else if (IsHomeActive)
                FocusHomeDefault(playSound: false);
            else
                SetFocusedElement(null, bringIntoView: false, playSound: false);

            Focus();
            return true;
        }

        private void ScrollEmbeddedDetail(double deltaY)
        {
            DependencyObject? root = ManifestDetailHost.Visibility == Visibility.Visible
                ? ManifestDetailScroll
                : (RecompDetailHost.Visibility == Visibility.Visible
                    ? RecompDetailScroll
                    : FindVisualChild<ScrollViewer>(EmbeddedDetailHost));

            if (root is ScrollViewer sv)
            {
                double next = Math.Clamp(sv.VerticalOffset + deltaY, 0, sv.ScrollableHeight);
                sv.ScrollToVerticalOffset(next);
            }
        }

        private void DetailBackLegend_Click(object sender, MouseButtonEventArgs e)
        {
            if (CloseEmbeddedDetail())
                BigPictureSoundPlayer.PlayBack();
        }

        #endregion

        #region Game Launch & Process Auto-Pause

        private async void ExecutePrimaryAction() => await ExecutePrimaryActionForItem(SelectedItem);

        private async Task ExecutePrimaryActionForItem(BigPictureGameItem? item)
        {
            if (item == null || _isActionRunning) return;

            if (item.ManifestEntry != null)
            {
                if (item.PrimaryActionKind == "ManifestDetail")
                    ShowNativeManifestDetail(item);
                else
                    await ExecuteManifestActionAsync(item, isRemove: item.PrimaryActionKind == "RemoveManifest");
                return;
            }

            if (item.BypassEntry != null)
            {
                await ExecuteBypassApplyAsync(item);
                return;
            }

            if (item.OnlineFixEntry != null)
            {
                await ExecuteOnlineFixActionAsync(item, isRestore: item.PrimaryActionKind == "RestoreOnlineFix");
                return;
            }

            if (item.IsRecomp)
            {
                if (item.IsInstalled && item.RecompInstalledEntry != null)
                {
                    LaunchOrStopInstalledRecomp(item);
                }
                else if (item.RecompAppEntry != null)
                {
                    ShowRecompDetail(item);
                }
                return;
            }

            if (item.SteamEntry == null) return;
            var steamGame = item.SteamEntry;

            if (item.IsInstallingOrUpdating)
            {
                OpenSteamDownloadsFromUi();
                return;
            }

            if (item.IsInstalled)
            {
                _isActionRunning = true;
                _exeCache.TryGetValue(steamGame.AppId, out var cachedExes);
                string? path = item.InstallPath;
                try
                {
                    if (item.IsRunning)
                    {
                        SetPrimaryButtonsLoading(true, "STOPPING...");
                        ShowToast($"Stopping {item.Title}...", persist: true);
                        await Task.Run(() =>
                        {
                            cachedExes ??= (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)
                                ? GameProcessService.GetGameExecutableNames(path)
                                : null);
                            GameProcessService.StopGame(steamGame.AppId, steamGame.ParentAppId, path, null, cachedExes);
                        });
                        SetPrimaryButtonsLoading(true, "WAITING FOR EXIT...");
                        ShowToast($"Waiting for {item.Title} to close...", persist: true);
                        bool stopped = await GameProcessService.WaitForRunningStateAsync(
                            steamGame.AppId, steamGame.ParentAppId, path,
                            expectedRunning: false, TimeSpan.FromSeconds(12), cachedExes);
                        if (stopped)
                        {
                            item.IsRunning = false;
                            steamGame.IsRunning = false;
                        }
                        ShowToast(stopped ? $"{item.Title} stopped" : $"{item.Title}: exit check timed out");
                    }
                    else
                    {
                        SetPrimaryButtonsLoading(true, "TRACKING...");
                        ShowToast($"Checking {item.Title}...", persist: true);
                        var progress = new Progress<string>(status =>
                        {
                            if (string.IsNullOrWhiteSpace(status)) return;
                            SetPrimaryButtonsLoading(true, status.ToUpperInvariant());
                            ShowToast($"{item.Title}: {status}", persist: true);
                        });

                        var (success, message) = await Task.Run(() =>
                            GameProcessService.LaunchGame(steamGame.AppId, steamGame.ParentAppId, path, progress));
                        if (!success)
                        {
                            ShowToast($"Launch failed: {message}");
                        }
                        else
                        {
                            SetPrimaryButtonsLoading(true, "WAITING FOR GAME...");
                            ShowToast($"{item.Title}: Waiting for game to start...", persist: true);
                            bool started = await GameProcessService.WaitForRunningStateAsync(
                                steamGame.AppId, steamGame.ParentAppId, path,
                                expectedRunning: true, TimeSpan.FromSeconds(25), cachedExes);
                            if (started)
                            {
                                item.IsRunning = true;
                                steamGame.IsRunning = true;
                            }
                            ShowToast(started ? $"{item.Title} is running" : $"{item.Title}: {message}");
                        }
                    }
                }
                finally
                {
                    SetPrimaryButtonsLoading(false);
                    _isActionRunning = false;
                    UpdatePrimaryButtonVisual();
                    if (IsHomeActive)
                        UpdateHomeStageUi(animateStage: false);
                    PollRunningGameState();
                }
            }
            else
            {
                ShowToast($"Opening Steam install for {item.Title}...");
                SteamHelper.InstallGame(steamGame.AppId);
                await Task.Delay(1200);
                PollRunningGameState();
            }
        }

        private async void ExecuteSecondaryAction()
        {
            var item = IsHomeActive ? GetActiveHomeTargetItem() : SelectedItem;
            if (item == null || _isActionRunning) return;

            if (item.SteamEntry != null)
            {
                OpenLibraryManagePicker(item);
                return;
            }

            if (item.ManifestEntry != null)
            {
                if (item.PrimaryActionKind == "ManifestDetail")
                    await ExecuteManifestActionAsync(item, isRemove: item.IsInstalled);
                else if (item.PrimaryActionKind == "RemoveManifest")
                    await ExecuteManifestActionAsync(item, isRemove: false);
                return;
            }

            if (item.OnlineFixEntry != null)
            {
                bool isRestore = item.PrimaryActionKind == "ApplyOnlineFix";
                await ExecuteOnlineFixActionAsync(item, isRestore);
            }
        }

        private async Task ExecuteManifestActionAsync(BigPictureGameItem item, bool isRemove)
        {
            if (item.ManifestEntry == null || _isActionRunning) return;
            _isActionRunning = true;
            try
            {
                var view = new HZManifestDetailView { DataContext = _mainWindow };
                view.SetFile(item.ManifestEntry);

                if (isRemove)
                    await view.DeleteFilesAsync();
                else
                    await view.ApplyManifestAsync();

                if (item.SteamAppId.HasValue && item.SteamAppId.Value > 0)
                {
                    bool inLib = IsLuaManifestInstalled(item.SteamAppId.Value);
                    bool changed = inLib != item.IsInstalled;
                    item.IsInstalled = inLib;
                    if (item.PrimaryActionKind != "ManifestDetail")
                        item.PrimaryActionKind = inLib ? "RemoveManifest" : "ApplyManifest";
                    if (changed || !isRemove)
                    {
                        _tabItemsCache.Remove(TabHome);
                        _tabItemsCache.Remove(TabLibrary);
                        _mainWindow?.RefreshGameList();
                    }
                }
                UpdatePrimaryButtonVisual();
                if (_activeManifestDetailItem == item)
                    UpdateManifestDetailButtons();
            }
            catch (Exception ex)
            {
                ShowToast($"Manifest action failed: {ex.Message}");
            }
            finally
            {
                if (!_inlineProgressAdapter.IsShowingResult)
                    _inlineProgressAdapter.HideModal();
                _isActionRunning = false;
                Focus();
            }
        }

        private async Task ExecuteBypassApplyAsync(BigPictureGameItem item)
        {
            if (item.BypassEntry == null || _isActionRunning) return;
            _isActionRunning = true;
            try
            {
                var view = new GameBypassDetailView { DataContext = _mainWindow };
                view.SetFile(item.BypassEntry);
                await view.ApplyBypassAsync();
            }
            catch (Exception ex)
            {
                ShowToast($"Bypass action failed: {ex.Message}");
            }
            finally
            {
                if (!_inlineProgressAdapter.IsShowingResult)
                    _inlineProgressAdapter.HideModal();
                _isActionRunning = false;
                Focus();
            }
        }

        private async Task ExecuteOnlineFixActionAsync(BigPictureGameItem item, bool isRestore)
        {
            if (item.OnlineFixEntry == null || _isActionRunning) return;
            _isActionRunning = true;
            try
            {
                var view = new OnlineFixDetailView { DataContext = _mainWindow };
                view.SetFile(item.OnlineFixEntry);

                if (isRestore)
                    await view.RestoreGameAsync();
                else
                    await view.ApplyOnlineFixAsync();

                if (item.SteamAppId.HasValue && item.SteamAppId.Value > 0)
                {
                    bool isApplied = OnlineFixTrackerService.GetInstallRecord(item.SteamAppId.Value, item.InstallPath) != null;
                    item.IsInstalled = isApplied;
                    item.PrimaryActionKind = isApplied ? "RestoreOnlineFix" : "ApplyOnlineFix";
                }
                UpdatePrimaryButtonVisual();
            }
            catch (Exception ex)
            {
                ShowToast($"OnlineFix action failed: {ex.Message}");
            }
            finally
            {
                if (!_inlineProgressAdapter.IsShowingResult)
                    _inlineProgressAdapter.HideModal();
                _isActionRunning = false;
                Focus();
            }
        }

        private void LaunchOrStopInstalledRecomp(BigPictureGameItem item)
        {
            if (item.RecompInstalledEntry == null) return;

            if (item.IsRunning && _trackedRecompProcess != null)
            {
                try
                {
                    if (!_trackedRecompProcess.HasExited)
                        _trackedRecompProcess.Kill(entireProcessTree: true);
                    ShowToast($"Stopped {item.Title}");
                }
                catch (Exception ex)
                {
                    ShowToast($"Failed to stop: {ex.Message}");
                }
                PollRunningGameState();
                return;
            }

            try
            {
                ShowToast($"Launching {item.Title}...");
                RecompService.LaunchRecomp(item.RecompInstalledEntry);
                string exeName = Path.GetFileNameWithoutExtension(item.RecompInstalledEntry.ExecutablePath);
                _trackedRecompId = item.Id;
                _trackedRecompProcess = Process.GetProcessesByName(exeName).FirstOrDefault();
                PollRunningGameState();
            }
            catch (Exception ex)
            {
                ShowToast($"Launch failed: {ex.Message}");
            }
        }

        private void SetPrimaryButtonsLoading(bool isLoading, string? label = null)
        {
            BigPictureMotion.SetSpinning(PrimaryActionSpinner, PrimaryActionSpinnerRotate, isLoading, PrimaryConfirmBadge);
            BigPictureMotion.SetSpinning(HomeStagePrimarySpinner, HomeStagePrimarySpinnerRotate, isLoading, HomeStagePrimaryGlyphWrap);
            if (isLoading && !string.IsNullOrWhiteSpace(label))
            {
                PrimaryLabelText.Text = label;
                HomeStagePrimaryLabel.Text = label;
            }
        }

        private void OpenSteamDownloadsFromUi()
        {
            ShowToast("Opening Steam Downloads...");
            SteamHelper.OpenSteamDownloads();
        }

        private async void PollRunningGameState()
        {
            if (Interlocked.CompareExchange(ref _isPollingProcess, 1, 0) != 0)
                return;

            try
            {
                var selected = SelectedItem;
                BigPictureGameItem? homeStage = IsHomeActive ? _activeHomeStageItem : null;

                // Collect candidate Steam items on UI thread so background thread only inspects snapshots.
                var trackedItems = new List<BigPictureGameItem>();
                void TrackCandidate(BigPictureGameItem? candidate)
                {
                    if (candidate?.SteamEntry != null && !trackedItems.Contains(candidate))
                        trackedItems.Add(candidate);
                }

                TrackCandidate(selected);
                TrackCandidate(homeStage);
                foreach (var dockItem in _homeDockItems)
                {
                    if (dockItem.SteamEntry != null)
                        TrackCandidate(dockItem);
                }
                if (_tabItemsCache.TryGetValue(TabLibrary, out var cachedLib))
                {
                    foreach (var libItem in cachedLib)
                    {
                        if (libItem.IsInstallingOrUpdating)
                            TrackCandidate(libItem);
                    }
                }
                foreach (var visItem in _visibleGames)
                {
                    if (visItem.IsInstallingOrUpdating)
                        TrackCandidate(visItem);
                }

                var libraryAppLookup = new Dictionary<int, List<BigPictureGameItem>>();
                void IndexItem(BigPictureGameItem? candidate)
                {
                    if (candidate?.SteamEntry == null) return;
                    int aid = candidate.SteamEntry.AppId;
                    if (!libraryAppLookup.TryGetValue(aid, out var list))
                    {
                        list = new List<BigPictureGameItem>();
                        libraryAppLookup[aid] = list;
                    }
                    if (!list.Contains(candidate))
                        list.Add(candidate);
                }

                if (_tabItemsCache.TryGetValue(TabLibrary, out var libForIndex))
                {
                    foreach (var libItem in libForIndex)
                        IndexItem(libItem);
                }
                foreach (var dockItem in _homeDockItems)
                    IndexItem(dockItem);
                foreach (var visItem in _visibleGames)
                    IndexItem(visItem);
                IndexItem(selected);
                IndexItem(homeStage);

                var gameNameLookup = new Dictionary<int, string>();
                if (_mainWindow?.Games != null)
                {
                    foreach (var g in _mainWindow.Games)
                    {
                        if (g.AppId > 0 && !string.IsNullOrWhiteSpace(g.Name) && !gameNameLookup.ContainsKey(g.AppId))
                            gameNameLookup[g.AppId] = g.Name;
                    }
                }

                var checkTargets = new Dictionary<int, int?>();
                foreach (var t in trackedItems)
                {
                    if (t.SteamEntry != null)
                        checkTargets.TryAdd(t.SteamEntry.AppId, t.SteamEntry.ParentAppId);
                }

                bool selectedIsRecomp = selected != null && selected.IsRecomp && selected.IsInstalled;
                var proc = _trackedRecompProcess;
                bool sameRecompId = selected != null && string.Equals(_trackedRecompId, selected.Id, StringComparison.Ordinal);
                GameEntry? selectedSteam = selected != null && !selected.IsRecomp ? selected.SteamEntry : null;
                string? selectedInstallPath = selected?.InstallPath;
                HashSet<string>? cachedExes = null;
                if (selectedSteam != null)
                    _exeCache.TryGetValue(selectedSteam.AppId, out cachedExes);

                var libraryKnownAppIds = libraryAppLookup.ToDictionary(kv => kv.Key, kv => kv.Value[0].SteamEntry?.ParentAppId);

                var bgResult = await Task.Run(() =>
                {
                    var updatingApps = SteamHelper.GetActiveSteamUpdatingApps();
                    foreach (var kv in libraryAppLookup)
                    {
                        checkTargets.TryAdd(kv.Key, kv.Value[0].SteamEntry?.ParentAppId);
                    }
                    foreach (var upd in updatingApps)
                    {
                        if (libraryKnownAppIds.TryGetValue(upd.AppId, out var pId))
                            checkTargets.TryAdd(upd.AppId, pId);
                    }

                    var statusByAppId = SteamHelper.GetPlayniteLibraryStatuses(checkTargets.Select(kv => (kv.Key, kv.Value)));

                    bool running = false;
                    HashSet<string>? resolvedExes = null;
                    if (selectedIsRecomp)
                    {
                        if (proc != null && sameRecompId)
                        {
                            try { running = !proc.HasExited; }
                            catch { running = false; }
                        }
                    }
                    else if (selectedSteam != null)
                    {
                        statusByAppId.TryGetValue(selectedSteam.AppId, out var selStatus);
                        resolvedExes = cachedExes;
                        string? effectivePath = !string.IsNullOrWhiteSpace(selStatus.InstallPath) ? selStatus.InstallPath : selectedInstallPath;
                        if (resolvedExes == null && !string.IsNullOrWhiteSpace(effectivePath) && Directory.Exists(effectivePath))
                            resolvedExes = GameProcessService.GetGameExecutableNames(effectivePath);

                        running = selStatus.IsRunning ||
                                  GameProcessService.IsGameRunning(selectedSteam.AppId, selectedSteam.ParentAppId, effectivePath, null, resolvedExes);
                    }

                    return (updatingApps, statusByAppId, running, resolvedExes);
                });

                if (selectedIsRecomp && !bgResult.running && sameRecompId)
                    _trackedRecompProcess = null;
                if (selectedSteam != null && bgResult.resolvedExes != null && cachedExes == null)
                    _exeCache[selectedSteam.AppId] = bgResult.resolvedExes;

                // Update top-bar Playnite-style updating pill
                if (bgResult.updatingApps.Count == 0)
                {
                    TopSteamDownloadPill.Visibility = Visibility.Collapsed;
                }
                else if (bgResult.updatingApps.Count == 1)
                {
                    var only = bgResult.updatingApps[0];
                    string? displayName = !string.IsNullOrWhiteSpace(only.Name)
                        ? only.Name
                        : (gameNameLookup.TryGetValue(only.AppId, out var knownName) ? knownName : null);
                    TopSteamDownloadText.Text = string.IsNullOrWhiteSpace(displayName)
                        ? "Steam: Installing..."
                        : $"Installing: {displayName}";
                    TopSteamDownloadPill.Visibility = Visibility.Visible;
                }
                else
                {
                    TopSteamDownloadText.Text = $"Steam: Installing ({bgResult.updatingApps.Count})";
                    TopSteamDownloadPill.Visibility = Visibility.Visible;
                }

                // Reconcile resolved Steam statuses across Library / Hero / Home Featured
                bool refreshSelectedUi = false;
                bool refreshHomeUi = false;
                foreach (var kv in bgResult.statusByAppId)
                {
                    if (!libraryAppLookup.TryGetValue(kv.Key, out var itemsForApp))
                        continue;

                    foreach (var targetItem in itemsForApp)
                    {
                        var (changed, justInstalled) = ApplyPlayniteInstallStatus(targetItem, kv.Value);
                        bool targetIsSelected = ReferenceEquals(targetItem, selected);
                        if (!targetIsSelected && !targetItem.IsRecomp && targetItem.IsRunning != kv.Value.IsRunning)
                        {
                            targetItem.IsRunning = kv.Value.IsRunning;
                            if (targetItem.SteamEntry != null)
                                targetItem.SteamEntry.IsRunning = kv.Value.IsRunning;
                            changed = true;
                        }
                        if (!changed)
                            continue;

                        if (justInstalled)
                            ShowToast($"{targetItem.Title} is ready to play");
                        if (ReferenceEquals(targetItem, SelectedItem))
                            refreshSelectedUi = true;
                        if (IsHomeActive && ReferenceEquals(targetItem, homeStage))
                            refreshHomeUi = true;
                    }
                }

                if (selected != null && SelectedItem == selected && selected.IsRunning != bgResult.running)
                {
                    selected.IsRunning = bgResult.running;
                    if (selected.SteamEntry != null)
                        selected.SteamEntry.IsRunning = bgResult.running;
                    refreshSelectedUi = true;
                }

                if (refreshSelectedUi && !_isActionRunning)
                    UpdatePrimaryButtonVisual();
                if (refreshHomeUi && !_isActionRunning)
                    UpdateHomeStageUi(animateStage: false);

                if (_isAnyGameRunning != bgResult.running)
                {
                    _isAnyGameRunning = bgResult.running;
                    if (_gamepadService != null)
                        _gamepadService.IsPaused = bgResult.running || (!IsActive && !HasActiveOwnedDialog());
                    if (bgResult.running)
                        ShowToast("Controller paused while game is running");
                }
                else if (_gamepadService != null && !_isAnyGameRunning && (IsActive || HasActiveOwnedDialog()) && _gamepadService.IsPaused)
                {
                    _gamepadService.IsPaused = false;
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _isPollingProcess, 0);
            }
        }

        private static (bool Changed, bool JustInstalled) ApplyPlayniteInstallStatus(BigPictureGameItem item, SteamInstallStatus status)
        {
            bool wasInstalled = item.IsInstalled;
            var prevState = item.SteamInstallState;
            string? prevPath = item.InstallPath;

            item.SteamInstallState = status.State;
            bool justInstalled = false;

            if (status.State == SteamAppState.Installed)
            {
                if (!item.IsInstalled || !string.Equals(item.InstallPath, status.InstallPath, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsInstalled = true;
                    item.InstallPath = status.InstallPath;
                    if (item.PrimaryActionKind != "ManifestDetail")
                        item.PrimaryActionKind = "Play";
                    if (item.SteamEntry != null)
                    {
                        item.SteamEntry.IsInstalled = true;
                        item.SteamEntry.InstallState = SteamAppState.Installed;
                        item.SteamEntry.InstallationPath = status.InstallPath;
                    }
                    if (!wasInstalled)
                        justInstalled = true;
                }
            }
            else
            {
                if (item.SteamEntry != null)
                    item.SteamEntry.InstallState = status.State;

                if (status.State == SteamAppState.NotInstalled
                    && item.IsInstalled
                    && (string.IsNullOrWhiteSpace(item.InstallPath) || !Directory.Exists(item.InstallPath)))
                {
                    item.IsInstalled = false;
                    item.InstallPath = null;
                    if (item.PrimaryActionKind != "ManifestDetail")
                        item.PrimaryActionKind = "Install";
                    if (item.SteamEntry != null)
                    {
                        item.SteamEntry.IsInstalled = false;
                        item.SteamEntry.InstallationPath = null;
                    }
                }
            }

            bool changed = prevState != item.SteamInstallState
                || wasInstalled != item.IsInstalled
                || !string.Equals(prevPath, item.InstallPath, StringComparison.OrdinalIgnoreCase);

            return (changed, justInstalled);
        }

        #endregion

        #region Overlays (Tabs, Search, Options, Audio, Toast)

        private void UpdateTabButtonVisuals()
        {
            Tab0Button.Tag = _activeTabIndex == 0 ? "Active" : null;
            Tab1Button.Tag = _activeTabIndex == 1 ? "Active" : null;
            Tab2Button.Tag = _activeTabIndex == 2 ? "Active" : null;
            Tab3Button.Tag = _activeTabIndex == 3 ? "Active" : null;
            Tab4Button.Tag = _activeTabIndex == 4 ? "Active" : null;
        }

        private void OpenSearchOverlay()
        {
            if (!_isSearchOpen)
                _preOverlayFocusElement = _focusedElement;

            _searchAnimGen++;
            _isSearchOpen = true;
            SearchOverlay.Visibility = Visibility.Visible;
            BigPictureMotion.Fade(SearchOverlay, 0.0, 1.0, 160);
            BigPictureMotion.SlideFadeIn(SearchSheetCard, 0, -48, 200, fromOpacity: 0.0, onCompleted: BeginFocusTrackForAnimation());
            SearchClearButton.Visibility = string.IsNullOrEmpty(BigPictureSearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
            BigPictureSearchBox.Focus();
            BigPictureSearchBox.SelectAll();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_isSearchOpen) return;
                SetFocusedElement(BigPictureSearchBox, bringIntoView: false, playSound: false);
                if (_lastInputWasGamepad || _currentGlyphStyle != ControllerGlyphStyle.Keyboard)
                    OpenVirtualKeyboard(BigPictureSearchBox, "Search Games");
            }));
        }

        private void CloseSearchOverlay()
        {
            if (VirtualKeyboardOverlay.IsOpen)
                VirtualKeyboardOverlay.Close();

            int gen = ++_searchAnimGen;
            _isSearchOpen = false;
            BigPictureMotion.SlideFadeOut(SearchSheetCard, 0, -32, 135);
            BigPictureMotion.Fade(SearchOverlay, 1.0, 0.0, 140, onCompleted: () =>
            {
                if (_searchAnimGen == gen && !_isSearchOpen)
                {
                    SearchOverlay.Visibility = Visibility.Collapsed;
                    BigPictureMotion.ResetVisibleState(SearchOverlay);
                    BigPictureMotion.ResetVisibleState(SearchSheetCard);
                }
            });

            _preOverlayFocusElement = null;
            if (IsHomeActive)
                FocusHomeDefault(playSound: false);
            else if (_visibleGames.Count > 0)
                SetFocusedElement(null, bringIntoView: false, playSound: false);
            else
                SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
            Focus();
        }

        private BigPictureGameItem? GetActiveHomeTargetItem()
        {
            if (_focusedElement?.DataContext is BigPictureGameItem cardItem)
                return cardItem;
            if (_activeHomeStageItem != null)
                return _activeHomeStageItem;
            if (_homeFeaturedItems.Count > 0)
                return _homeFeaturedItems[Math.Clamp(_homeFeaturedIndex, 0, _homeFeaturedItems.Count - 1)];
            return null;
        }

        private void OpenOptionsOverlay()
        {
            if (!_isOptionsOpen)
                _preOverlayFocusElement = _focusedElement;

            _optionsAnimGen++;
            var item = IsHomeActive ? GetActiveHomeTargetItem() : SelectedItem;
            OptionsGameTitleText.Text = item?.Title ?? "Big Picture";
            OptPlayLabel.Text = GetPrimaryActionMenuLabel(item);
            OptPlayIcon.Text = GetActionMenuIconGlyph(OptPlayLabel.Text);

            bool hasManageRow = item?.SteamEntry != null;
            OptRemoveGameRow.Visibility = hasManageRow ? Visibility.Visible : Visibility.Collapsed;

            string? secondaryLabel = GetSecondaryActionMenuLabel(item);
            if (!hasManageRow && !string.IsNullOrWhiteSpace(secondaryLabel))
            {
                OptSecondaryIcon.Text = GetActionMenuIconGlyph(secondaryLabel);
                OptSecondaryLabel.Text = secondaryLabel;
                OptSecondaryRow.Visibility = Visibility.Visible;
            }
            else
            {
                OptSecondaryRow.Visibility = Visibility.Collapsed;
            }

            bool hasFolder = item != null && !string.IsNullOrWhiteSpace(item.InstallPath) && Directory.Exists(item.InstallPath);
            OptOpenFolderRow.Opacity = hasFolder ? 1.0 : 0.45;
            OptSortRow.Visibility = IsHomeActive ? Visibility.Collapsed : Visibility.Visible;
            OptSortLabel.Text = $"Sort: {GetSortLabel()}";
            OptCategoryLabel.Text = $"Category: {_activeCategoryFilter}";
            OptCategoryRow.Visibility = !IsHomeActive && _availableCategories.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            OptSoundLabel.Text = BigPictureSoundPlayer.IsMuted ? "UI Sounds: Off" : "UI Sounds: On";

            _isOptionsOpen = true;
            OptionsOverlay.Visibility = Visibility.Visible;
            BigPictureMotion.Fade(OptionsOverlay, 0.0, 1.0, 180);
            BigPictureMotion.SlideFadeIn(OptionsDrawerCard, 360, 0, 220, fromOpacity: 0.78, onCompleted: BeginFocusTrackForAnimation());
            RefreshCarouselItemFocusState();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_isOptionsOpen)
                    SetFocusedElement(OptPlayRow, bringIntoView: false, playSound: false);
            }));
        }

        private void CloseOptionsOverlay(bool restoreFocus = true)
        {
            int gen = ++_optionsAnimGen;
            _isOptionsOpen = false;
            BigPictureMotion.SlideFadeOut(OptionsDrawerCard, 360, 0, 155);
            BigPictureMotion.Fade(OptionsOverlay, 1.0, 0.0, 160, onCompleted: () =>
            {
                if (_optionsAnimGen == gen && !_isOptionsOpen)
                {
                    OptionsOverlay.Visibility = Visibility.Collapsed;
                    BigPictureMotion.ResetVisibleState(OptionsOverlay);
                    BigPictureMotion.ResetVisibleState(OptionsDrawerCard);
                }
            });

            var prev = _preOverlayFocusElement;
            _preOverlayFocusElement = null;
            if (restoreFocus)
            {
                if (!IsHomeActive && _visibleGames.Count == 0)
                    SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
                else if (prev != null && !GamepadFocus.IsDescendantOf(prev, OptionsOverlay) && prev.IsVisible && prev.IsEnabled)
                    SetFocusedElement(prev, bringIntoView: false, playSound: false);
                else if (IsHomeActive)
                    FocusHomeDefault(playSound: false);
                else
                    SetFocusedElement(null, bringIntoView: false, playSound: false);
            }
            else
            {
                RefreshCarouselItemFocusState();
            }
        }

        private void ExecuteOptionsRow(Border row)
        {
            if (row == OptPlayRow)
            {
                var target = IsHomeActive ? GetActiveHomeTargetItem() : SelectedItem;
                CloseOptionsOverlay(restoreFocus: true);
                if (IsHomeActive) ActivateHomeCard(target);
                else ExecutePrimaryAction();
            }
            else if (row == OptSecondaryRow)
            {
                CloseOptionsOverlay(restoreFocus: true);
                ExecuteSecondaryAction();
            }
            else if (row == OptOpenFolderRow)
            {
                var target = IsHomeActive ? GetActiveHomeTargetItem() : SelectedItem;
                CloseOptionsOverlay(restoreFocus: true);
                if (target != null && !string.IsNullOrWhiteSpace(target.InstallPath) && Directory.Exists(target.InstallPath))
                    try { Process.Start(new ProcessStartInfo("explorer.exe", target.InstallPath) { UseShellExecute = true }); } catch { }
                else
                    ShowToast("Game folder not found on disk");
            }
            else if (row == OptSortRow)
            {
                OpenSortPicker();
            }
            else if (row == OptCategoryRow)
            {
                OpenCategoryPicker();
            }
            else if (row == OptRefreshRow)
            {
                CloseOptionsOverlay(restoreFocus: false);
                SetFocusedElement(null, bringIntoView: false, playSound: false);
                ShowToast("Refreshing section...");
                if (IsHomeActive)
                    _tabItemsCache.Clear();
                else
                    _tabItemsCache.Remove(_activeTabIndex);
                _ = SwitchTabAsync(_activeTabIndex, forceReload: true, playSound: false);
            }
            else if (row == OptSoundRow)
            {
                ToggleUiSounds();
                OptSoundLabel.Text = BigPictureSoundPlayer.IsMuted ? "UI Sounds: Off" : "UI Sounds: On";
            }
            else if (row == OptRemoveGameRow)
            {
                var current = SelectedItem;
                CloseOptionsOverlay(restoreFocus: false);
                if (current != null)
                    OpenLibraryManagePicker(current);
            }
        }

        private void OpenConsolePicker(
            string eyebrow,
            string title,
            string? subtitle,
            IReadOnlyList<ConsolePickerOption> options,
            FrameworkElement? returnFocusTarget)
        {
            _prePickerFocusElement = returnFocusTarget ?? _focusedElement;
            PickerHeaderEyebrow.Text = eyebrow;
            PickerTitleText.Text = title;
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                PickerSubtitleText.Text = subtitle;
                PickerSubtitleText.Visibility = Visibility.Visible;
            }
            else
            {
                PickerSubtitleText.Visibility = Visibility.Collapsed;
            }

            PickerItemsPanel.Children.Clear();
            Button? selectedBtn = null;
            Button? firstBtn = null;

            foreach (var opt in options)
            {
                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                if (!string.IsNullOrWhiteSpace(opt.IconGlyph))
                {
                    var glyph = new TextBlock
                    {
                        Text = opt.IconGlyph,
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 15,
                        Width = 28,
                        Foreground = opt.IsDanger ? CreateFrozenBrush(0xFF, 0xFC, 0xA5, 0xA5) : CreateFrozenBrush(0xFF, 0xE2, 0xE8, 0xF0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(glyph, 0);
                    rowGrid.Children.Add(glyph);
                }

                var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(new TextBlock
                {
                    Text = opt.Label,
                    FontSize = 14.5,
                    FontWeight = opt.IsSelected ? FontWeights.ExtraBold : FontWeights.Bold,
                    Foreground = opt.IsDanger ? CreateFrozenBrush(0xFF, 0xFC, 0xA5, 0xA5) : Brushes.White
                });
                if (!string.IsNullOrWhiteSpace(opt.Subtitle))
                {
                    labels.Children.Add(new TextBlock
                    {
                        Text = opt.Subtitle,
                        FontSize = 12,
                        Foreground = CreateFrozenBrush(0xFF, 0x94, 0xA3, 0xB8),
                        Margin = new Thickness(0, 2, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                Grid.SetColumn(labels, 1);
                rowGrid.Children.Add(labels);

                if (opt.IsSelected)
                {
                    var badge = new Border
                    {
                        Background = InstalledBadgeBg,
                        BorderBrush = InstalledBadgeBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(8, 3, 8, 3),
                        Margin = new Thickness(12, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = "ACTIVE",
                            FontSize = 10,
                            FontWeight = FontWeights.ExtraBold,
                            Foreground = InstalledBadgeFg
                        }
                    };
                    Grid.SetColumn(badge, 2);
                    rowGrid.Children.Add(badge);
                }

                var cardBorder = new Border
                {
                    Background = opt.IsSelected
                        ? CreateFrozenBrush(0x22, 0xFF, 0xFF, 0xFF)
                        : (opt.IsDanger ? CreateFrozenBrush(0x20, 0xEF, 0x44, 0x44) : CreateFrozenBrush(0xFF, 0x12, 0x15, 0x1C)),
                    BorderBrush = opt.IsSelected
                        ? CreateFrozenBrush(0x88, 0xFF, 0xFF, 0xFF)
                        : (opt.IsDanger ? CreateFrozenBrush(0x55, 0xEF, 0x44, 0x44) : CreateFrozenBrush(0x20, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16, 13, 16, 13),
                    Child = rowGrid
                };

                var tpl = new ControlTemplate(typeof(Button));
                tpl.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));

                var btn = new Button
                {
                    Margin = new Thickness(0, 0, 0, 10),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    Template = tpl,
                    Content = cardBorder
                };

                var capturedOpt = opt;
                btn.Click += (_, _) => capturedOpt.OnSelect?.Invoke();

                firstBtn ??= btn;
                if (opt.IsSelected && selectedBtn == null)
                    selectedBtn = btn;

                PickerItemsPanel.Children.Add(btn);
            }

            _pickerAnimGen++;
            _isPickerOpen = true;
            ConsolePickerOverlay.Visibility = Visibility.Visible;
            BigPictureMotion.Fade(ConsolePickerOverlay, 0.0, 1.0, 165);
            BigPictureMotion.ScaleFadeIn(ConsolePickerCard, 0.94, 14, 200, fromOpacity: 0.0, onCompleted: BeginFocusTrackForAnimation());
            RefreshCarouselItemFocusState();

            var initialFocus = selectedBtn ?? firstBtn;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_isPickerOpen && initialFocus != null)
                    SetFocusedElement(initialFocus, bringIntoView: true, playSound: false);
            }));
        }

        private void CloseConsolePicker(bool restoreFocus = true)
        {
            int gen = ++_pickerAnimGen;
            _isPickerOpen = false;
            BigPictureMotion.ScaleFadeOut(ConsolePickerCard, 0.95, 10, 135);
            BigPictureMotion.Fade(ConsolePickerOverlay, 1.0, 0.0, 140, onCompleted: () =>
            {
                if (_pickerAnimGen == gen && !_isPickerOpen)
                {
                    ConsolePickerOverlay.Visibility = Visibility.Collapsed;
                    BigPictureMotion.ResetVisibleState(ConsolePickerOverlay);
                    BigPictureMotion.ResetVisibleState(ConsolePickerCard);
                }
            });
            var prev = _prePickerFocusElement;
            _prePickerFocusElement = null;

            if (restoreFocus)
            {
                if (prev != null && prev.IsVisible && prev.IsEnabled)
                    SetFocusedElement(prev, bringIntoView: true, playSound: false);
                else if (_isOptionsOpen && OptPlayRow.IsVisible)
                    SetFocusedElement(OptPlayRow, bringIntoView: false, playSound: false);
                else if (_isSystemMenuOpen && SysProfileRow.IsVisible)
                    SetFocusedElement(SysProfileRow, bringIntoView: false, playSound: false);
                else if (!IsHomeActive && _visibleGames.Count == 0)
                    SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
                else if (IsHomeActive)
                    FocusHomeDefault(playSound: false);
                else
                    SetFocusedElement(null, bringIntoView: false, playSound: false);
            }
            else
            {
                RefreshCarouselItemFocusState();
            }
        }

        private void OpenSortPicker()
        {
            var sortDefs = new[]
            {
                (Index: 0, Label: "Default", Subtitle: "Original section order", Icon: "\uE8CB"),
                (Index: 1, Label: "Name A-Z", Subtitle: "Alphabetical ascending by game title", Icon: "\uE8C8"),
                (Index: 2, Label: "Newest", Subtitle: "Most recently added or updated entries first", Icon: "\uE823"),
                (Index: 3, Label: "Most Downloaded", Subtitle: "Sorted by community download count", Icon: "\uE896")
            };

            var opts = new List<ConsolePickerOption>(sortDefs.Length);
            foreach (var def in sortDefs)
            {
                int idx = def.Index;
                string label = def.Label;
                opts.Add(new ConsolePickerOption(
                    def.Label,
                    def.Subtitle,
                    def.Icon,
                    IsSelected: _sortModeIndex == idx,
                    IsDanger: false,
                    OnSelect: () =>
                    {
                        _sortModeIndex = idx;
                        _tabSortModes[_activeTabIndex] = idx;
                        OptSortLabel.Text = $"Sort: {GetSortLabel()}";
                        CloseConsolePicker(restoreFocus: true);
                        ApplyFilterAndSelect(SelectedItem?.Id);
                        ShowToast($"Sorted by {label}");
                    }));
            }

            OpenConsolePicker("SORT ORDER", "Sort Titles", "Choose how entries in this section are ordered.", opts, OptSortRow);
        }

        private void OpenCategoryPicker()
        {
            var opts = new List<ConsolePickerOption>(_availableCategories.Count);
            foreach (string cat in _availableCategories)
            {
                string captured = cat;
                int count = _categoryCounts.TryGetValue(cat, out int cnt) ? cnt : _activeTabSourceGames.Count;
                string subtitle = count == 1 ? "1 title" : $"{count} titles";
                opts.Add(new ConsolePickerOption(
                    cat,
                    subtitle,
                    "\uE71C",
                    IsSelected: string.Equals(_activeCategoryFilter, cat, StringComparison.OrdinalIgnoreCase),
                    IsDanger: false,
                    OnSelect: () =>
                    {
                        _activeCategoryFilter = captured;
                        OptCategoryLabel.Text = $"Category: {_activeCategoryFilter}";
                        UpdateBypassCategoryStrip();
                        CloseConsolePicker(restoreFocus: true);
                        ApplyFilterAndSelect(SelectedItem?.Id);
                        ShowToast($"Category: {captured}");
                    }));
            }

            OpenConsolePicker("CATEGORY FILTER", "Filter by Category", "Select a category or DRM publisher group.", opts, OptCategoryRow);
        }

        private void OpenPowerMenuPicker()
        {
            var opts = new List<ConsolePickerOption>
            {
                new(
                    "Exit Big Picture",
                    "Return to HZ Lua Manager desktop window",
                    "\uE8A7",
                    IsSelected: false,
                    IsDanger: false,
                    OnSelect: () =>
                    {
                        CloseConsolePicker(restoreFocus: false);
                        CloseSystemMenuOverlay(restoreFocus: false);
                        Close();
                    }),
                new(
                    "Close HZ Lua Manager",
                    "Shut down HZ Lua Manager completely",
                    "\uE7E8",
                    IsSelected: false,
                    IsDanger: true,
                    OnSelect: () =>
                    {
                        CloseConsolePicker(restoreFocus: false);
                        CloseSystemMenuOverlay(restoreFocus: false);
                        if (_ownerShell != null)
                        {
                            _ownerShell.ExitApplication();
                        }
                        else
                        {
                            Close();
                            try { Application.Current?.Shutdown(); } catch { }
                        }
                    })
            };

            OpenConsolePicker("POWER", "Power Options", "Choose how you want to leave Big Picture Mode.", opts, SysExitRow);
        }

        private void OpenLibraryManagePicker(BigPictureGameItem item)
        {
            if (item.SteamEntry == null)
                return;

            var opts = new List<ConsolePickerOption>
            {
                new(
                    "Delete Manifest & Lua",
                    "Remove Lua & Manifest from HZ Library (keeps installed Steam game files)",
                    "\uE74D",
                    IsSelected: false,
                    IsDanger: false,
                    OnSelect: () =>
                    {
                        CloseConsolePicker(restoreFocus: false);
                        _ = ExecuteLibraryDeleteAsync(item, DeleteChoiceDialog.DeleteAction.ManifestAndLua);
                    })
            };

            if (item.IsInstalled)
            {
                opts.Add(new ConsolePickerOption(
                    "Uninstall Game (Steam)",
                    "Trigger Steam uninstall & remove game folder (keeps Lua & Manifest)",
                    "\uE74D",
                    IsSelected: false,
                    IsDanger: false,
                    OnSelect: () =>
                    {
                        CloseConsolePicker(restoreFocus: false);
                        _ = ExecuteLibraryDeleteAsync(item, DeleteChoiceDialog.DeleteAction.Uninstall);
                    }));

                opts.Add(new ConsolePickerOption(
                    "Delete Manifest & Uninstall Game",
                    "Remove Lua & Manifest files and completely uninstall game from Steam",
                    "\uE74D",
                    IsSelected: false,
                    IsDanger: true,
                    OnSelect: () =>
                    {
                        CloseConsolePicker(restoreFocus: false);
                        _ = ExecuteLibraryDeleteAsync(item, DeleteChoiceDialog.DeleteAction.Both);
                    }));
            }

            OpenConsolePicker(
                "LIBRARY MANAGEMENT",
                item.Title,
                "Choose whether to remove the Manifest/Lua, uninstall from Steam, or both.",
                opts,
                null);
        }

        private async Task ExecuteLibraryDeleteAsync(BigPictureGameItem item, DeleteChoiceDialog.DeleteAction action)
        {
            if (_mainWindow == null || item.SteamEntry == null || _isActionRunning)
                return;

            string confirmMsg = action switch
            {
                DeleteChoiceDialog.DeleteAction.ManifestAndLua => $"Remove '{item.Title}' from your Steam library? Your installed game files will remain untouched.",
                DeleteChoiceDialog.DeleteAction.Uninstall => $"Uninstall '{item.Title}'? It will remain in your library.",
                DeleteChoiceDialog.DeleteAction.Both => $"Remove '{item.Title}' from your Steam library AND uninstall it from Steam?",
                _ => string.Empty
            };

            if (string.IsNullOrEmpty(confirmMsg))
                return;

            if (ModernMessageBox.Show(this, confirmMsg, "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            _isActionRunning = true;
            try
            {
                string title = action switch
                {
                    DeleteChoiceDialog.DeleteAction.Uninstall => "Uninstalling Game",
                    DeleteChoiceDialog.DeleteAction.Both => "Removing & Uninstalling",
                    _ => "Removing from Library"
                };

                _inlineProgressAdapter.ResetModalState();
                _inlineProgressAdapter.ShowModal(title, $"Processing {item.Title}...");
                _inlineProgressAdapter.SetProgress(0, 100, isIndeterminate: true);

                await _mainWindow.DeleteGamesCoreAsync(
                    new[] { item.SteamEntry },
                    action,
                    status => Dispatcher.BeginInvoke(new Action(() => _inlineProgressAdapter.UpdateStatus(status))),
                    showErrorsInDialog: false);

                string doneMsg = action switch
                {
                    DeleteChoiceDialog.DeleteAction.Uninstall => $"Uninstalled {item.Title}",
                    DeleteChoiceDialog.DeleteAction.Both => $"Removed & uninstalled {item.Title}",
                    _ => $"Removed {item.Title} from Library"
                };

                _inlineProgressAdapter.ShowResultNotification(true, doneMsg);
                _tabItemsCache.Remove(TabHome);
                _tabItemsCache.Remove(TabLibrary);
                _tabItemsCache.Remove(TabManifestOrCatalog);
                await SwitchTabAsync(_activeTabIndex, forceReload: true, playSound: false);
            }
            catch (Exception ex)
            {
                _inlineProgressAdapter.ShowResultNotification(false, $"Failed: {ex.Message}");
                ShowToast($"Action failed: {ex.Message}");
            }
            finally
            {
                _isActionRunning = false;
                Focus();
            }
        }

        private void OpenSystemMenuOverlay()
        {
            if (_isOptionsOpen)
                CloseOptionsOverlay(restoreFocus: false);

            if (!_isSystemMenuOpen)
                _preOverlayFocusElement = _focusedElement;

            _sysMenuAnimGen++;
            ConfigureSystemMenuForWorkspace();
            _isSystemMenuOpen = true;
            SystemMenuOverlay.Visibility = Visibility.Visible;
            BigPictureMotion.Fade(SystemMenuOverlay, 0.0, 1.0, 180);
            BigPictureMotion.SlideFadeIn(SystemMenuCard, -390, 0, 220, fromOpacity: 0.25, onCompleted: BeginFocusTrackForAnimation());
            RefreshCarouselItemFocusState();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_isSystemMenuOpen)
                    SetFocusedElement(SysProfileRow, bringIntoView: false, playSound: false);
            }));
        }

        private void CloseSystemMenuOverlay(bool restoreFocus = true)
        {
            int gen = ++_sysMenuAnimGen;
            _isSystemMenuOpen = false;
            BigPictureMotion.SlideFadeOut(SystemMenuCard, -390, 0, 155);
            BigPictureMotion.Fade(SystemMenuOverlay, 1.0, 0.0, 160, onCompleted: () =>
            {
                if (_sysMenuAnimGen == gen && !_isSystemMenuOpen)
                {
                    SystemMenuOverlay.Visibility = Visibility.Collapsed;
                    BigPictureMotion.ResetVisibleState(SystemMenuOverlay);
                    BigPictureMotion.ResetVisibleState(SystemMenuCard);
                }
            });
            var prev = _preOverlayFocusElement;
            _preOverlayFocusElement = null;
            if (restoreFocus)
            {
                if (_isDetailOpen)
                {
                    if (prev != null && !GamepadFocus.IsDescendantOf(prev, SystemMenuOverlay) && prev.IsVisible && prev.IsEnabled)
                        SetFocusedElement(prev, bringIntoView: false, playSound: false);
                    else if (ManifestDetailHost.Visibility == Visibility.Visible)
                        SetFocusedElement(ManifestDetailPrimaryButton, bringIntoView: false, playSound: false);
                    else if (RecompDetailHost.Visibility == Visibility.Visible)
                        SetFocusedElement(RecompDetailPrimaryButton, bringIntoView: false, playSound: false);
                    else
                        FocusFirstInScope(EmbeddedDetailHost);
                }
                else if (!IsHomeActive && _visibleGames.Count == 0)
                {
                    SetFocusedElement(ResetFilterButton, bringIntoView: false, playSound: false);
                }
                else if (prev != null && !GamepadFocus.IsDescendantOf(prev, SystemMenuOverlay) && prev.IsVisible && prev.IsEnabled)
                {
                    SetFocusedElement(prev, bringIntoView: false, playSound: false);
                }
                else if (IsHomeActive)
                {
                    FocusHomeDefault(playSound: false);
                }
                else
                {
                    SetFocusedElement(null, bringIntoView: false, playSound: false);
                }
            }
            else
            {
                RefreshCarouselItemFocusState();
            }
        }

        private void ConfigureSystemMenuForWorkspace()
        {
            SysWorkspaceLabelText.Text = _isRecompWorkspace ? "HZ Recomp" : "HZ Lua Manager";
            SysRecompSettingsRow.Visibility = _isRecompWorkspace ? Visibility.Visible : Visibility.Collapsed;
            SysLuaFeaturesPanel.Visibility = _isRecompWorkspace ? Visibility.Collapsed : Visibility.Visible;
            SysRecompFeaturesPanel.Visibility = _isRecompWorkspace ? Visibility.Visible : Visibility.Collapsed;
            SysSwitchWorkspaceLabel.Text = _isRecompWorkspace ? "Switch to HZ Lua Manager" : "Switch to HZ Recomp";

            bool steamRunning = false;
            try { steamRunning = SteamHelper.IsSteamRunning(); } catch { }
            SysSteamStatusText.Text = steamRunning ? "Steam Ready" : "Steam Offline";
            SysSteamActionLabel.Text = steamRunning ? "Restart Steam" : "Launch Steam";
            SteamText.Text = SysSteamStatusText.Text;
            SteamDot.Fill = new SolidColorBrush(steamRunning ? Color.FromRgb(16, 185, 129) : Color.FromRgb(148, 163, 184));
        }

        private void ExecuteSystemMenuRow(Border row)
        {
            if (row == SysProfileRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenStandaloneProfileEditor();
            }
            else if (row == SysSettingsRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Settings", new BigPictureSettingsView());
            }
            else if (row == SysRecompSettingsRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Recomp Settings", new BigPictureRecompUtilityView(BigPictureRecompSection.Settings));
            }
            else if (row == SysModsRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Mod Manager", new BigPictureModsView());
            }
            else if (row == SysToolsRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Tools & Resources", new BigPictureToolsView());
            }
            else if (row == SysRequestRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenStandaloneRequestModal();
            }
            else if (row == SysSteamRow)
            {
                CloseSystemMenuOverlay(restoreFocus: true);
                HandleSteamPillAction();
            }
            else if (row == SysRecompDownloadsRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Downloads", new BigPictureRecompUtilityView(BigPictureRecompSection.Downloads));
            }
            else if (row == SysRecompShotsRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Screenshots", new BigPictureRecompUtilityView(BigPictureRecompSection.Screenshots));
            }
            else if (row == SysRecompSavesRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                OpenEmbeddedFeatureView("Save Backups", new BigPictureRecompUtilityView(BigPictureRecompSection.Saves));
            }
            else if (row == SysSwitchWorkspaceRow)
            {
                CloseSystemMenuOverlay(restoreFocus: false);
                SwitchWorkspace(!_isRecompWorkspace);
            }
            else if (row == SysExitRow)
            {
                OpenPowerMenuPicker();
            }
        }

        private void OpenStandaloneProfileEditor()
        {
            var view = new BigPictureProfileView(
                onSaved: () =>
                {
                    if (_ownerShell != null)
                    {
                        ImageSource? avatar = _ownerShell.HeaderAvatarImage?.Visibility == Visibility.Visible
                            ? _ownerShell.HeaderAvatarImage.Source
                            : null;
                        ApplyHeaderIdentity(_ownerShell.HeaderProfileName?.Text, avatar, _ownerShell.SteamStatusText?.Text);
                    }
                },
                onClosed: () => CloseEmbeddedDetail());
            OpenEmbeddedFeatureView("Profile", view);
        }

        private void OpenStandaloneRequestModal()
        {
            var view = new BigPictureRequestView(
                isGameAvailableInApp: appId => _tabItemsCache.TryGetValue(TabManifestOrCatalog, out var list) && list.Any(g => g.SteamAppId == appId),
                onGameAddedOrRequested: () => _tabItemsCache.Remove(TabManifestOrCatalog),
                onClosed: () => CloseEmbeddedDetail());
            OpenEmbeddedFeatureView("Request Game", view);
        }

        private void SwitchWorkspace(bool toRecomp)
        {
            if (_isRecompWorkspace == toRecomp)
                return;

            _isRecompWorkspace = toRecomp;
            _tabItemsCache.Clear();
            _activeTabIndex = -1;
            _activeCategoryFilter = "All";
            _sortModeIndex = 0;
            _tabSortModes.Clear();

            ConfigureWorkspaceTabs();
            ConfigureSystemMenuForWorkspace();
            SetFocusedElement(null, bringIntoView: false, playSound: false);
            _ = SwitchTabAsync(0, forceReload: true, playSound: true);
            ShowToast(_isRecompWorkspace ? "Switched to HZ Recomp" : "Switched to HZ Lua Manager");
        }

        private void HandleSteamPillAction()
        {
            try
            {
                bool running = SteamHelper.IsSteamRunning();
                if (running)
                {
                    ShowToast("Restarting Steam...");
                    _ = Task.Run(() => SteamHelper.RestartSteam());
                }
                else
                {
                    ShowToast("Launching Steam...");
                    _ = Task.Run(() => SteamHelper.LaunchSteam());
                }
            }
            catch (Exception ex)
            {
                ShowToast($"Steam action failed: {ex.Message}");
            }
        }

        private void OpenSelectedGameFolder()
        {
            var item = SelectedItem;
            if (item == null || string.IsNullOrWhiteSpace(item.InstallPath) || !Directory.Exists(item.InstallPath))
            {
                ShowToast("Game folder not found on disk");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.InstallPath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowToast($"Could not open folder: {ex.Message}");
            }
        }

        private void ToggleUiSounds()
        {
            BigPictureSoundPlayer.IsMuted = !BigPictureSoundPlayer.IsMuted;
            UpdateAudioIcon();
            ShowToast(BigPictureSoundPlayer.IsMuted ? "UI Sounds muted" : "UI Sounds enabled");
        }

        private void UpdateAudioIcon()
        {
            AudioToggleIcon.Text = BigPictureSoundPlayer.IsMuted ? "\uE74F" : "\uE767";
        }

        private void ShowToast(string message, bool persist = false)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            _toastAnimGen++;
            bool alreadyVisible = ToastBanner.Visibility == Visibility.Visible;
            ToastText.Text = message;
            if (!alreadyVisible)
            {
                ToastBanner.Visibility = Visibility.Visible;
                BigPictureMotion.SlideFadeIn(ToastBanner, 0, -14, 190, fromOpacity: 0.0);
            }

            if (_toastHideTimer == null)
            {
                _toastHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
                _toastHideTimer.Tick += (_, _) =>
                {
                    _toastHideTimer.Stop();
                    int hideGen = _toastAnimGen;
                    BigPictureMotion.SlideFadeOut(ToastBanner, 0, -10, 170, onCompleted: () =>
                    {
                        if (_toastAnimGen == hideGen)
                        {
                            ToastBanner.Visibility = Visibility.Collapsed;
                            BigPictureMotion.ResetVisibleState(ToastBanner);
                        }
                    });
                };
            }

            _toastHideTimer.Stop();
            if (!persist)
                _toastHideTimer.Start();
        }

        #endregion

        #region Mouse / Click Event Handlers

        private void Tab0_Click(object sender, RoutedEventArgs e) => _ = SwitchTabAsync(TabHome, forceReload: false, playSound: true);
        private void Tab1_Click(object sender, RoutedEventArgs e) => _ = SwitchTabAsync(TabLibrary, forceReload: false, playSound: true);
        private void Tab2_Click(object sender, RoutedEventArgs e) => _ = SwitchTabAsync(TabManifestOrCatalog, forceReload: false, playSound: true);
        private void Tab3_Click(object sender, RoutedEventArgs e) => _ = SwitchTabAsync(TabBypassOrTrending, forceReload: false, playSound: true);
        private void Tab4_Click(object sender, RoutedEventArgs e) => _ = SwitchTabAsync(TabOnlineFixOrSoon, forceReload: false, playSound: true);

        private void SearchPill_Click(object sender, MouseButtonEventArgs e) => OpenSearchOverlay();
        private void AudioTogglePill_Click(object sender, MouseButtonEventArgs e) => ToggleUiSounds();
        private void TopSteamDownloadPill_Click(object sender, MouseButtonEventArgs e) => OpenSteamDownloadsFromUi();
        private void SteamPill_Click(object sender, MouseButtonEventArgs e) => HandleSteamPillAction();
        private void WorkspacePill_Click(object sender, MouseButtonEventArgs e) => SwitchWorkspace(!_isRecompWorkspace);
        private void SystemMenuPill_Click(object sender, MouseButtonEventArgs e) => OpenSystemMenuOverlay();
        private void PrimaryActionButton_Click(object sender, RoutedEventArgs e) => ExecutePrimaryAction();
        private void SecondaryActionButton_Click(object sender, RoutedEventArgs e) => ExecuteSecondaryAction();
        private void OptionsButton_Click(object sender, RoutedEventArgs e) => OpenOptionsOverlay();

        private void ResetFilterButton_Click(object sender, RoutedEventArgs e)
        {
            BigPictureSearchBox.Text = string.Empty;
            _activeCategoryFilter = "All";
            _tabSortModes.Remove(_activeTabIndex);
            _sortModeIndex = GetDefaultSortForTab(_activeTabIndex);
            UpdateBypassCategoryStrip();
            ApplyFilterAndSelect(preserveSelectionId: null);
        }

        private void ManifestCard_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!IsManifestGridActive) return;
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureGameItem item)
            {
                int idx = _visibleGames.IndexOf(item);
                if (idx >= 0 && idx != _selectedIndex)
                    SelectIndex(idx, playSound: false);
            }
        }

        private void GameTile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BigPictureGameItem item)
            {
                int idx = _visibleGames.IndexOf(item);
                if (idx >= 0)
                {
                    SetFocusedElement(null, bringIntoView: false, playSound: false);
                    if (IsManifestGridActive || idx == _selectedIndex)
                    {
                        if (idx != _selectedIndex)
                            SelectIndex(idx, playSound: false);
                        BigPictureSoundPlayer.PlayConfirm();
                        ExecutePrimaryAction();
                    }
                    else
                    {
                        SelectIndex(idx, playSound: idx != _selectedIndex);
                    }
                }
            }
        }

        private void BigPictureSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchClearButton.Visibility = string.IsNullOrEmpty(BigPictureSearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
            if (IsHomeActive && !string.IsNullOrWhiteSpace(BigPictureSearchBox.Text))
            {
                _ = SwitchTabAsync(TabManifestOrCatalog, forceReload: false, playSound: false);
                return;
            }
            ApplyFilterAndSelect(SelectedItem?.Id);
        }

        private void SearchClearButton_Click(object sender, RoutedEventArgs e)
        {
            BigPictureSearchBox.Text = string.Empty;
            BigPictureSearchBox.Focus();
            SetFocusedElement(BigPictureSearchBox, bringIntoView: false, playSound: false);
        }

        private void SearchKeyboardButton_Click(object sender, RoutedEventArgs e) =>
            OpenVirtualKeyboard(BigPictureSearchBox, "Search Games");

        private void SearchCloseButton_Click(object sender, RoutedEventArgs e)
        {
            CloseSearchOverlay();
            BigPictureSoundPlayer.PlayBack();
        }

        private void SearchOverlay_BackdropClick(object sender, MouseButtonEventArgs e) => CloseSearchOverlay();
        private void OptionsOverlay_BackdropClick(object sender, MouseButtonEventArgs e) => CloseOptionsOverlay();
        private void SystemMenuOverlay_BackdropClick(object sender, MouseButtonEventArgs e) => CloseSystemMenuOverlay();
        private void ConsolePickerOverlay_BackdropClick(object sender, MouseButtonEventArgs e) => CloseConsolePicker(restoreFocus: true);
        private void SwallowOverlayClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

        private void OptPlayRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptPlayRow);
        private void OptSecondaryRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptSecondaryRow);
        private void OptOpenFolderRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptOpenFolderRow);
        private void OptSortRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptSortRow);
        private void OptCategoryRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptCategoryRow);
        private void OptRefreshRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptRefreshRow);
        private void OptSoundRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptSoundRow);
        private void OptRemoveGameRow_Click(object sender, MouseButtonEventArgs e) => ExecuteOptionsRow(OptRemoveGameRow);

        private void SysProfileRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysProfileRow);
        private void SysSettingsRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysSettingsRow);
        private void SysRecompSettingsRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysRecompSettingsRow);
        private void SysModsRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysModsRow);
        private void SysToolsRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysToolsRow);
        private void SysRequestRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysRequestRow);
        private void SysSteamRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysSteamRow);
        private void SysRecompDownloadsRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysRecompDownloadsRow);
        private void SysRecompShotsRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysRecompShotsRow);
        private void SysRecompSavesRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysRecompSavesRow);
        private void SysSwitchWorkspaceRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysSwitchWorkspaceRow);
        private void SysExitRow_Click(object sender, MouseButtonEventArgs e) => ExecuteSystemMenuRow(SysExitRow);

        #endregion
    }
}
