using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using SteamPluginManager.Helpers;
using SteamPluginManager.Services.API;
using SteamPluginManager.UI.Controls;

namespace SteamPluginManager.Views
{
    public partial class ModsView : UserControl
    {
        private const int RowsPerPage = 3;
        private int _pageSize = 18;
        private readonly string _thumbnailCacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager", "ThumbnailCache");

        public static readonly DependencyProperty GameGridColumnsProperty =
            DependencyProperty.Register(nameof(GameGridColumns), typeof(int), typeof(ModsView), new PropertyMetadata(6));

        public static readonly DependencyProperty ModGridColumnsProperty =
            DependencyProperty.Register(nameof(ModGridColumns), typeof(int), typeof(ModsView), new PropertyMetadata(6));

        public int GameGridColumns
        {
            get => (int)GetValue(GameGridColumnsProperty);
            set => SetValue(GameGridColumnsProperty, value);
        }

        public int ModGridColumns
        {
            get => (int)GetValue(ModGridColumnsProperty);
            set => SetValue(ModGridColumnsProperty, value);
        }

        private enum ModProvider
        {
            Thunderstore,
            NexusMods
        }

        private sealed class ModGameOption
        {
            public string Name { get; init; } = string.Empty;
            public string Identifier { get; init; } = string.Empty;
            public int InstalledAppId { get; init; }
            public string InstalledGamePath { get; init; } = string.Empty;
            public ThunderstoreCommunity? Thunderstore { get; init; }
            public NexusGame? Nexus { get; init; }
        }

        private sealed class ModItemViewModel
        {
            public ThunderstorePackage? Package { get; init; }
            public NexusMod? NexusMod { get; init; }
            public string Name => Package?.Name ?? NexusMod?.Name ?? string.Empty;
            public string VersionLabel => $"v{(Package?.LatestVersion ?? NexusMod?.Version ?? "1.0")}";
            public string CardMetaLabel => Package != null
                ? $"{Package.Owner} · {Package.FormattedDownloads}"
                : $"{NexusMod?.Author} · {NexusMod?.FormattedDownloads}";
            public string Description => Package != null
                ? (string.IsNullOrWhiteSpace(Package.Description) ? "No description provided." : Package.Description)
                : (string.IsNullOrWhiteSpace(NexusMod?.Summary) ? "No description provided." : NexusMod.Summary);
            public string IconUrl => Package?.IconUrl ?? NexusMod?.PictureUrl ?? string.Empty;
            public string PageUrl => Package?.PackageUrl ?? NexusMod?.PageUrl ?? string.Empty;
            public bool IsInstalled { get; set; }
            public bool IsInstalling { get; set; }
            public bool CanInstall => NexusMod != null || (!IsInstalling && !IsInstalled);
            public string ActionButtonText => NexusMod != null
                ? "Open Files"
                : (IsInstalling ? "Installing..." : (IsInstalled ? "Installed" : "Install"));
        }

        private sealed class InstalledModViewModel
        {
            public InstalledModEntry? ThunderstoreEntry { get; init; }
            public NexusInstalledModEntry? NexusEntry { get; init; }
            public string Name => ThunderstoreEntry?.Name ?? NexusEntry?.Name ?? string.Empty;
            public string VersionLabel => $"v{(ThunderstoreEntry?.Version ?? NexusEntry?.Version ?? "1.0")}";
            public string StatusLabel => ThunderstoreEntry != null
                ? (ThunderstoreEntry.IsEnabled ? "Enabled" : "Disabled")
                : "Installed";
            public string ToggleButtonText => ThunderstoreEntry?.IsEnabled == true ? "Disable" : "Enable";
            public Visibility ToggleVisibility => ThunderstoreEntry != null ? Visibility.Visible : Visibility.Collapsed;
            public string FileCountLabel => ThunderstoreEntry != null
                ? $"{ThunderstoreEntry.Files.Count} tracked file(s)"
                : $"{NexusEntry?.Files.Count ?? 0} tracked file(s)";
        }

        private sealed class DependencyRowViewModel
        {
            public string FullDependency { get; init; } = string.Empty;
            public string Name { get; init; } = string.Empty;
            public string Version { get; init; } = string.Empty;
            public ThunderstorePackage? MatchedPackage { get; init; }
        }

        private sealed class VersionRowViewModel
        {
            public ThunderstorePackage? Package { get; init; }
            public ThunderstoreVersion? Version { get; init; }
            public NexusMod? NexusMod { get; init; }
            public NexusModFile? NexusFile { get; init; }
            public string VersionLabel { get; init; } = string.Empty;
            public string MetaLabel { get; init; } = string.Empty;
            public string CategoryLabel { get; init; } = string.Empty;
            public string Description { get; init; } = string.Empty;
            public Visibility HasDescription => string.IsNullOrWhiteSpace(Description) ? Visibility.Collapsed : Visibility.Visible;
            public string? CustomActionText { get; init; }
            public bool IsInstalledVersion { get; init; }
            public bool CanInstall => !IsInstalledVersion;
            public string ActionButtonText => CustomActionText ?? (IsInstalledVersion ? "Installed" : "Install");
        }

        private sealed class NexusFeedItemViewModel
        {
            public string Title { get; init; } = string.Empty;
            public string Meta { get; init; } = string.Empty;
            public string Body { get; init; } = string.Empty;
            public string Badge { get; init; } = string.Empty;
            public string ImageUrl { get; init; } = string.Empty;
            public string Url { get; init; } = string.Empty;
        }

        private ModProvider _activeProvider = ModProvider.Thunderstore;
        private List<ModGameOption> _installedGames = new();
        private ModGameOption? _selectedGame;
        private ThunderstorePackage? _selectedMod;
        private NexusMod? _selectedNexusMod;
        private List<ThunderstorePackage> _allCatalog = new();
        private List<ThunderstorePackage> _currentCatalog = new();
        private IReadOnlyList<ThunderstorePackage> ResolutionCatalog => _allCatalog.Count > 0 ? _allCatalog : _currentCatalog;
        private List<ThunderstorePackage> _filteredCatalog = new();
        private List<NexusMod> _currentNexusMods = new();
        private int _nexusTotalCount;
        private bool _nexusLoginWebViewReady;
        private bool _nexusDownloadWebViewReady;
        private bool _nexusTabWebViewReady;
        private int _pendingNexusScrapeTab = -1;
        private int _pendingNexusScrapeModId;
        private CoreWebView2DownloadOperation? _activeNexusDownloadOp;
        private string? _nexusDownloadTempPath;
        private NexusMod? _nexusDownloadMod;
        private NexusModFile? _nexusDownloadFile;
        private CancellationTokenSource? _nexusDownloadRevealCts;
        private int _currentPage = 0;
        private bool _isShowingInstalledTab;
        private CancellationTokenSource? _loadCts;
        private CancellationTokenSource? _detailCts;
        private CancellationTokenSource? _nexusSearchDebounceCts;

        private string SelectedGameFolder => _selectedGame?.InstalledGamePath ?? string.Empty;

        public ModsView()
        {
            InitializeComponent();
        }

        private async void SelectThunderstoreProvider_Click(object sender, MouseButtonEventArgs e)
        {
            await OpenProviderGamesAsync(ModProvider.Thunderstore, forceRefresh: false);
        }

        private async void SelectNexusModsProvider_Click(object sender, MouseButtonEventArgs e)
        {
            await OpenNexusLoginOrGamesAsync();
        }

        private void BackToProvidersButton_Click(object sender, RoutedEventArgs e)
        {
            _loadCts?.Cancel();
            _detailCts?.Cancel();
            _selectedGame = null;
            _selectedMod = null;
            _selectedNexusMod = null;
            ModDetailPanel.Visibility = Visibility.Collapsed;
            NexusModDetailPanel.Visibility = Visibility.Collapsed;
            NexusLoginPanel.Visibility = Visibility.Collapsed;
            ModsContentPanel.Visibility = Visibility.Collapsed;
            GamesSelectionPanel.Visibility = Visibility.Collapsed;
            ProviderSelectionPanel.Visibility = Visibility.Visible;
        }

        private async Task OpenProviderGamesAsync(ModProvider provider, bool forceRefresh)
        {
            _activeProvider = provider;
            ProviderSelectionPanel.Visibility = Visibility.Collapsed;
            NexusLoginPanel.Visibility = Visibility.Collapsed;
            ModsContentPanel.Visibility = Visibility.Collapsed;
            ModDetailPanel.Visibility = Visibility.Collapsed;
            NexusModDetailPanel.Visibility = Visibility.Collapsed;
            GamesSelectionPanel.Visibility = Visibility.Visible;

            bool isNexus = provider == ModProvider.NexusMods;
            GameSearchPlaceholderText.Text = isNexus
                ? "Select an installed game to browse NexusMods..."
                : "Select an installed game to browse Thunderstore mods...";
            NexusInstallArchiveButton.Visibility = isNexus ? Visibility.Visible : Visibility.Collapsed;
            NexusApiKeyButton.Visibility = isNexus ? Visibility.Visible : Visibility.Collapsed;
            NexusAccountButton.Visibility = isNexus ? Visibility.Visible : Visibility.Collapsed;
            NexusExtensionButton.Visibility = isNexus ? Visibility.Visible : Visibility.Collapsed;

            await LoadInstalledProviderGamesAsync(forceRefresh);
        }

        private async Task OpenNexusLoginOrGamesAsync()
        {
            try
            {
                LoadingStatusText.Text = "Checking NexusMods session...";
                LoadingOverlay.Visibility = Visibility.Visible;

                await EnsureNexusLoginWebViewInitializedAsync();
                bool hasSession = await NexusWebViewSession.HasActiveSessionAsync(NexusLoginWebView.CoreWebView2);

                LoadingOverlay.Visibility = Visibility.Collapsed;
                if (hasSession)
                {
                    await OpenProviderGamesAsync(ModProvider.NexusMods, forceRefresh: false);
                    return;
                }

                ShowNexusLoginPanel();
            }
            catch (Exception ex)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                Logger.Log($"[ModsView] NexusMods WebView2 init failed: {ex.Message}");
                await OpenProviderGamesAsync(ModProvider.NexusMods, forceRefresh: false);
            }
        }

        private void ShowNexusLoginPanel()
        {
            ProviderSelectionPanel.Visibility = Visibility.Collapsed;
            GamesSelectionPanel.Visibility = Visibility.Collapsed;
            ModsContentPanel.Visibility = Visibility.Collapsed;
            ModDetailPanel.Visibility = Visibility.Collapsed;
            NexusModDetailPanel.Visibility = Visibility.Collapsed;
            NexusLoginPanel.Visibility = Visibility.Visible;
            NexusLoginStatusText.Text = "Sign in to enable in-app mod downloads. You will be redirected to the game list automatically.";
            const string loginUrl = "https://users.nexusmods.com/auth/sign_in";
            if (NexusLoginWebView.CoreWebView2 != null)
                NexusLoginWebView.CoreWebView2.Navigate(loginUrl);
            else
                NexusLoginWebView.Source = new Uri(loginUrl);
        }

        private async Task EnsureNexusLoginWebViewInitializedAsync()
        {
            if (_nexusLoginWebViewReady && NexusLoginWebView.CoreWebView2 != null)
            {
                await NexusWebViewSession.EnsureSavedExtensionLoadedAsync(NexusLoginWebView.CoreWebView2);
                return;
            }

            var env = await NexusWebViewSession.GetEnvironmentAsync();
            await NexusLoginWebView.EnsureCoreWebView2Async(env);
            WebViewHelper.TrackBrowserProcess(NexusLoginWebView);
            await NexusWebViewSession.EnsureSavedExtensionLoadedAsync(NexusLoginWebView.CoreWebView2);

            NexusLoginWebView.CoreWebView2.NavigationCompleted -= NexusLoginWebView_NavigationCompleted;
            NexusLoginWebView.CoreWebView2.NavigationCompleted += NexusLoginWebView_NavigationCompleted;
            NexusLoginWebView.CoreWebView2.SourceChanged -= NexusLoginWebView_SourceChanged;
            NexusLoginWebView.CoreWebView2.SourceChanged += NexusLoginWebView_SourceChanged;
            _nexusLoginWebViewReady = true;
        }

        private async void NexusLoginWebView_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
        {
            await TryCompleteNexusLoginAsync();
        }

        private async void NexusLoginWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            await TryCompleteNexusLoginAsync();
        }

        private async Task TryCompleteNexusLoginAsync()
        {
            if (NexusLoginPanel.Visibility != Visibility.Visible || NexusLoginWebView.CoreWebView2 == null)
                return;

            string url = NexusLoginWebView.CoreWebView2.Source ?? string.Empty;
            if (string.IsNullOrWhiteSpace(url) ||
                url.Equals("about:blank", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("users.nexusmods.com/auth", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (url.Contains("nexusmods.com", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(200);
                if (NexusLoginPanel.Visibility != Visibility.Visible)
                    return;

                NexusWebViewSession.SetLoggedInState(true);
                await OpenProviderGamesAsync(ModProvider.NexusMods, forceRefresh: false);
            }
        }

        private void NexusLoginReload_Click(object sender, RoutedEventArgs e)
        {
            NexusLoginWebView.CoreWebView2?.Reload();
        }

        private async void NexusAccountButton_Click(object sender, RoutedEventArgs e)
        {
            var confirm = ModernMessageBox.Show(
                "Sign out and switch your NexusMods account?",
                "NexusMods Account",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;

            await EnsureNexusLoginWebViewInitializedAsync();
            await NexusWebViewSession.ClearSessionAsync(NexusLoginWebView.CoreWebView2);
            ShowNexusLoginPanel();
        }

        private (Window Dialog, StackPanel Body) CreateStyledModalWindow(string title, string subtitle, double width)
        {
            var bg = FindResource("BackgroundBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(18, 20, 26));
            var headerBg = FindResource("HeaderBackgroundBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(24, 27, 34));
            var borderBrush = FindResource("BorderBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(45, 50, 62));
            var fg = FindResource("ForegroundBrush") as Brush ?? Brushes.White;
            var muted = FindResource("MutedForegroundBrush") as Brush ?? Brushes.LightGray;

            var window = new Window
            {
                Title = title,
                Width = width,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Foreground = fg
            };

            var shell = new Border
            {
                Background = bg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(12),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 24,
                    ShadowDepth = 6,
                    Opacity = 0.55,
                    Color = Colors.Black
                }
            };

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Border
            {
                Background = headerBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(12, 12, 0, 0),
                Padding = new Thickness(20, 14, 16, 14)
            };
            var headerGrid = new Grid();
            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 32, 0) };
            titleStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = fg
            });
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                titleStack.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
                    Foreground = muted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            headerGrid.Children.Add(titleStack);

            var closeBtn = new Button
            {
                Content = "\uE8BB",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                Width = 28,
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Style = FindResource("RoundedButtonStyle") as Style
            };
            closeBtn.Click += (_, _) => window.Close();
            headerGrid.Children.Add(closeBtn);
            header.Child = headerGrid;
            Grid.SetRow(header, 0);

            var body = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };
            Grid.SetRow(body, 1);

            rootGrid.Children.Add(header);
            rootGrid.Children.Add(body);
            shell.Child = rootGrid;
            window.Content = shell;
            return (window, body);
        }

        private TextBox CreateStyledInputBox(string text, bool isReadOnly = false)
        {
            var cardBg = FindResource("CardBackgroundBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(26, 29, 38));
            var borderBrush = FindResource("BorderBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(50, 56, 70));
            var fg = FindResource("ForegroundBrush") as Brush ?? Brushes.White;
            var accent = FindResource("AccentBrush") as Brush ?? Brushes.Orange;

            return new TextBox
            {
                Text = text,
                IsReadOnly = isReadOnly,
                Background = cardBg,
                Foreground = fg,
                CaretBrush = accent,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                FontSize = isReadOnly ? 11.5 : 12.5,
                Padding = new Thickness(10, 8, 10, 8)
            };
        }

        private async void NexusExtensionButton_Click(object sender, RoutedEventArgs e)
        {
            string saved = NexusWebViewSession.GetSavedExtensionFolder();
            var (prompt, root) = CreateStyledModalWindow(
                "WebView2 Extension",
                "Load a local WebView2 extension from a .zip archive or an unpacked folder containing manifest.json.",
                490);

            var statusCard = new Border
            {
                Background = FindResource("CardBackgroundBrush") as Brush,
                BorderBrush = FindResource("BorderBrush") as Brush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var statusStack = new StackPanel();
            statusStack.Children.Add(new TextBlock
            {
                Text = "ACTIVE EXTENSION PATH",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = FindResource("MutedForegroundBrush") as Brush ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 4)
            });
            statusStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(saved) ? "None configured" : saved,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = string.IsNullOrWhiteSpace(saved) ? null : saved
            });
            statusCard.Child = statusStack;
            root.Children.Add(statusCard);

            string? chosenFolder = null;
            bool clearRequested = false;

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (!string.IsNullOrWhiteSpace(saved))
            {
                var removeBtn = new Button
                {
                    Content = "Remove",
                    Height = 34,
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(0, 0, 8, 0),
                    Style = FindResource("RoundedButtonStyle") as Style
                };
                removeBtn.Click += (_, _) => { clearRequested = true; prompt.Close(); };
                btnRow.Children.Add(removeBtn);
            }

            var zipBtn = new Button
            {
                Content = "Select .zip",
                Height = 34,
                Padding = new Thickness(16, 0, 16, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Style = FindResource("RoundedButtonStyle") as Style
            };
            zipBtn.Click += (_, _) =>
            {
                var fileDlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select WebView2 Extension Archive (.zip)",
                    Filter = "Extension Archive (*.zip)|*.zip|All Files (*.*)|*.*"
                };
                if (fileDlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(fileDlg.FileName))
                {
                    try
                    {
                        chosenFolder = NexusWebViewSession.InstallExtensionFromZip(fileDlg.FileName);
                        prompt.Close();
                    }
                    catch (Exception ex)
                    {
                        ModernMessageBox.Show($"Failed to extract extension: {ex.Message}", "Extension Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            };

            var folderBtn = new Button
            {
                Content = "Select Folder",
                Height = 34,
                Padding = new Thickness(16, 0, 16, 0),
                Style = FindResource("PrimaryActionButtonStyle") as Style
            };
            folderBtn.Click += (_, _) =>
            {
                var folderDlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Select Unpacked WebView2 Extension Folder (contains manifest.json)"
                };
                if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
                    folderDlg.InitialDirectory = saved;

                if (folderDlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(folderDlg.FolderName))
                {
                    if (!File.Exists(Path.Combine(folderDlg.FolderName, "manifest.json")))
                    {
                        ModernMessageBox.Show("The selected folder does not contain a manifest.json file.", "Invalid Extension Folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    NexusWebViewSession.SaveExtensionFolder(folderDlg.FolderName);
                    chosenFolder = folderDlg.FolderName;
                    prompt.Close();
                }
            };

            btnRow.Children.Add(zipBtn);
            btnRow.Children.Add(folderBtn);
            root.Children.Add(btnRow);

            prompt.ShowDialog();

            if (clearRequested)
            {
                NexusWebViewSession.SaveExtensionFolder(string.Empty);
                ModernMessageBox.Show("Saved WebView2 extension removed. Restart the app for WebView2 profile changes to fully unload.", "WebView2 Extension", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(chosenFolder))
                return;

            bool loaded = false;
            try
            {
                if (NexusLoginWebView.CoreWebView2 != null)
                    loaded = await NexusWebViewSession.EnsureSavedExtensionLoadedAsync(NexusLoginWebView.CoreWebView2);
                else if (NexusDownloadWebView.CoreWebView2 != null)
                    loaded = await NexusWebViewSession.EnsureSavedExtensionLoadedAsync(NexusDownloadWebView.CoreWebView2);
                else
                {
                    await EnsureNexusLoginWebViewInitializedAsync();
                    loaded = await NexusWebViewSession.EnsureSavedExtensionLoadedAsync(NexusLoginWebView.CoreWebView2);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[ModsView] Failed loading extension: {ex.Message}");
            }

            ModernMessageBox.Show(
                loaded
                    ? "WebView2 extension extracted/loaded and saved."
                    : "Extension path saved. Reload or restart WebView2 if it was already initialized.",
                "WebView2 Extension",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private async Task LoadInstalledProviderGamesAsync(bool forceRefresh)
        {
            LoadingStatusText.Text = _activeProvider == ModProvider.NexusMods
                ? "Matching installed Steam games with NexusMods..."
                : "Scanning installed Steam games for Thunderstore...";
            LoadingOverlay.Visibility = Visibility.Visible;
            GamesEmptyStateText.Visibility = Visibility.Collapsed;
            InstalledGamesItemsControl.ItemsSource = null;

            try
            {
                var installedMap = await SteamHelper.GetInstalledGamesMapAsync(forceRefresh);
                var gameEntries = new Dictionary<int, (string Name, string InstallPath)>();

                var byInstallPath = new Dictionary<string, (int AppId, string Name, bool HasManifest)>(StringComparer.OrdinalIgnoreCase);

                foreach (var kvp in installedMap)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Value))
                        continue;

                    string normalizedPath = kvp.Value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string folderName = Path.GetFileName(normalizedPath);
                    string? acfName = TryReadSteamAppManifestName(kvp.Key, kvp.Value);
                    bool hasManifest = !string.IsNullOrWhiteSpace(acfName);
                    string resolvedName = hasManifest ? acfName! : folderName;
                    if (string.IsNullOrWhiteSpace(resolvedName))
                        continue;

                    // ScanInstalledGamesMapCore maps DLC AppIDs to the parent game folder; prefer the manifest-backed base AppID.
                    if (!byInstallPath.TryGetValue(normalizedPath, out var existing) || (!existing.HasManifest && hasManifest))
                        byInstallPath[normalizedPath] = (kvp.Key, resolvedName, hasManifest);
                }

                foreach (var kvp in byInstallPath)
                    gameEntries[kvp.Value.AppId] = (kvp.Value.Name, kvp.Key);

                if (_activeProvider == ModProvider.NexusMods)
                {
                    var nexusGames = await NexusModsService.FindGamesForInstalledAsync(gameEntries);
                    _installedGames = nexusGames.Select(g => new ModGameOption
                    {
                        Name = g.Name,
                        Identifier = g.DomainName,
                        InstalledAppId = g.InstalledAppId,
                        InstalledGamePath = g.InstalledGamePath,
                        Nexus = g
                    }).ToList();
                }
                else
                {
                    var communities = await ThunderstoreService.GetCommunitiesAsync(forceRefresh);
                    var installedByNormalizedName = new Dictionary<string, (int AppId, string Path)>(StringComparer.OrdinalIgnoreCase);

                    foreach (var kvp in gameEntries)
                    {
                        string folderName = Path.GetFileName(kvp.Value.InstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        string normFolder = NormalizeName(folderName);
                        if (!string.IsNullOrWhiteSpace(normFolder) && !installedByNormalizedName.ContainsKey(normFolder))
                            installedByNormalizedName[normFolder] = (kvp.Key, kvp.Value.InstallPath);

                        string normName = NormalizeName(kvp.Value.Name);
                        if (!string.IsNullOrWhiteSpace(normName) && !installedByNormalizedName.ContainsKey(normName))
                            installedByNormalizedName[normName] = (kvp.Key, kvp.Value.InstallPath);
                    }

                    var matched = new List<ModGameOption>();
                    foreach (var community in communities)
                    {
                        string norm = NormalizeName(community.Name);
                        string normId = NormalizeName(community.Identifier);
                        if (installedByNormalizedName.TryGetValue(norm, out var info) ||
                            installedByNormalizedName.TryGetValue(normId, out info))
                        {
                            community.InstalledAppId = info.AppId;
                            community.InstalledGamePath = info.Path;
                            matched.Add(new ModGameOption
                            {
                                Name = community.Name,
                                Identifier = community.Identifier,
                                InstalledAppId = info.AppId,
                                InstalledGamePath = info.Path,
                                Thunderstore = community
                            });
                        }
                    }

                    _installedGames = matched
                        .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }

                ApplyGameSearchFilter();
            }
            catch (Exception ex)
            {
                GamesEmptyStateText.Text = $"Could not load installed games: {ex.Message}";
                GamesEmptyStateText.Visibility = Visibility.Visible;
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyGameSearchFilter()
        {
            string query = GameSearchTextBox.Text?.Trim() ?? string.Empty;
            var filtered = string.IsNullOrWhiteSpace(query)
                ? _installedGames
                : _installedGames.Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            InstalledGamesItemsControl.ItemsSource = filtered;
            GamesScrollViewer.Dispatcher.BeginInvoke(
                new Action(() => UpdateCardPanelLayout(GamesScrollViewer, InstalledModsPanelRef: true)),
                System.Windows.Threading.DispatcherPriority.Render);
            GamesEmptyStateText.Text = filtered.Count == 0
                ? (_installedGames.Count == 0
                    ? $"No installed Steam games matched {_activeProvider}."
                    : "No installed games matched your search.")
                : string.Empty;
            GamesEmptyStateText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void GameCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ModGameOption game })
                return;

            _selectedGame = game;
            SelectedGameTitleText.Text = game.Name;
            ModSearchTextBox.Text = string.Empty;
            _currentPage = 0;

            GamesSelectionPanel.Visibility = Visibility.Collapsed;
            ModsContentPanel.Visibility = Visibility.Visible;
            BrowseScrollViewer.Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    if (UpdateCardPanelLayout(BrowseScrollViewer, InstalledModsPanelRef: false))
                    {
                        if (_activeProvider == ModProvider.Thunderstore && _filteredCatalog.Count > 0)
                            RenderCurrentPage();
                    }
                }),
                System.Windows.Threading.DispatcherPriority.Render);

            ShowBrowseTab();
            RefreshInstalledModsView();
            await LoadActiveGameModsAsync(forceRefresh: false);
        }

        private void BackToGamesButton_Click(object sender, RoutedEventArgs e)
        {
            _loadCts?.Cancel();
            _selectedGame = null;
            ModsContentPanel.Visibility = Visibility.Collapsed;
            GamesSelectionPanel.Visibility = Visibility.Visible;
        }

        private async Task LoadActiveGameModsAsync(bool forceRefresh)
        {
            if (_selectedGame == null)
                return;

            if (_activeProvider == ModProvider.NexusMods)
            {
                await LoadNexusModsPageAsync();
            }
            else
            {
                await LoadCommunityPackagesAsync(_selectedGame.Identifier, forceRefresh);
            }
        }

        private async Task LoadNexusModsPageAsync(bool showOverlay = true)
        {
            if (_selectedGame == null)
                return;

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            var cts = new CancellationTokenSource();
            _loadCts = cts;

            UpdateCardPanelLayout(BrowseScrollViewer, InstalledModsPanelRef: false);
            if (showOverlay)
            {
                LoadingStatusText.Text = $"Loading NexusMods for {_selectedGame.Name}...";
                LoadingOverlay.Visibility = Visibility.Visible;
                ModsItemsControl.ItemsSource = null;
            }
            if (!_isShowingInstalledTab)
                EmptyStateText.Visibility = Visibility.Collapsed;

            try
            {
                string sortKey = SortComboBox.SelectedIndex switch
                {
                    1 => "endorsements",
                    2 => "updated",
                    _ => "downloads"
                };

                var (total, mods) = await NexusModsService.GetModsAsync(
                    _selectedGame.Identifier,
                    ModSearchTextBox.Text?.Trim() ?? string.Empty,
                    sortKey,
                    _currentPage * _pageSize,
                    _pageSize,
                    cts.Token);

                if (cts.IsCancellationRequested)
                    return;

                _nexusTotalCount = total;
                _currentNexusMods = mods;
                ModsItemsControl.ItemsSource = mods.Select(m => new ModItemViewModel { NexusMod = m }).ToList();
                PaginationFooter.UpdatePage(_currentPage, total, _pageSize, "mods");

                if (!_isShowingInstalledTab)
                {
                    EmptyStateText.Text = total == 0 ? "No mods matched your search on NexusMods." : string.Empty;
                    EmptyStateText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_isShowingInstalledTab)
                {
                    EmptyStateText.Text = $"Could not load NexusMods catalog: {ex.Message}";
                    EmptyStateText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (ReferenceEquals(_loadCts, cts))
                    LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadCommunityPackagesAsync(string communityIdentifier, bool forceRefresh)
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            var cts = new CancellationTokenSource();
            _loadCts = cts;

            LoadingStatusText.Text = $"Loading Thunderstore mods for {_selectedGame?.Name ?? communityIdentifier}...";
            LoadingOverlay.Visibility = Visibility.Visible;
            ModsItemsControl.ItemsSource = null;
            if (!_isShowingInstalledTab)
                EmptyStateText.Visibility = Visibility.Collapsed;

            try
            {
                var packages = await ThunderstoreService.GetPackagesAsync(communityIdentifier, forceRefresh, cts.Token);
                if (cts.IsCancellationRequested)
                    return;

                _allCatalog = packages;
                _currentCatalog = packages.Where(p => !p.IsDeprecated).ToList();
                _currentPage = 0;
                ApplyModFilterAndSort();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_isShowingInstalledTab)
                {
                    EmptyStateText.Text = $"Could not load mod catalog: {ex.Message}";
                    EmptyStateText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (ReferenceEquals(_loadCts, cts))
                    LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyModFilterAndSort()
        {
            string query = ModSearchTextBox.Text?.Trim() ?? string.Empty;
            IEnumerable<ThunderstorePackage> items = _currentCatalog;

            if (!string.IsNullOrWhiteSpace(query))
            {
                items = items.Where(p =>
                    p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Owner.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            items = SortComboBox.SelectedIndex switch
            {
                1 => items.OrderByDescending(p => p.RatingScore).ThenByDescending(p => p.TotalDownloads),
                2 => items.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
                _ => items.OrderByDescending(p => p.TotalDownloads)
            };

            _filteredCatalog = items.ToList();
            RenderCurrentPage();
        }

        private void RenderCurrentPage()
        {
            UpdateCardPanelLayout(BrowseScrollViewer, InstalledModsPanelRef: false);

            int total = _filteredCatalog.Count;
            int totalPages = total == 0 ? 1 : (int)Math.Ceiling(total / (double)_pageSize);
            if (_currentPage < 0) _currentPage = 0;
            if (_currentPage >= totalPages) _currentPage = totalPages - 1;

            string installDir = SelectedGameFolder;
            var installedMods = ThunderstoreService.LoadInstalledMods(installDir);
            var installedFullNames = new HashSet<string>(installedMods.Select(m => m.FullName), StringComparer.OrdinalIgnoreCase);
            var installedNames = new HashSet<string>(installedMods.Select(m => NormalizeName(m.Name)), StringComparer.OrdinalIgnoreCase);

            var page = _filteredCatalog
                .Skip(_currentPage * _pageSize)
                .Take(_pageSize)
                .Select(p => new ModItemViewModel
                {
                    Package = p,
                    IsInstalled = installedFullNames.Contains(p.FullName) || installedNames.Contains(NormalizeName(p.Name))
                })
                .ToList();

            ModsItemsControl.ItemsSource = page;
            PaginationFooter.UpdatePage(_currentPage, total, _pageSize, "mods");

            if (!_isShowingInstalledTab)
            {
                EmptyStateText.Text = total == 0 ? "No mods matched your search." : string.Empty;
                EmptyStateText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void RefreshInstalledModsView()
        {
            string installDir = SelectedGameFolder;
            List<InstalledModViewModel> installed;

            if (_activeProvider == ModProvider.NexusMods)
            {
                installed = NexusModsService.LoadInstalledMods(installDir)
                    .Select(entry => new InstalledModViewModel { NexusEntry = entry })
                    .ToList();
            }
            else
            {
                installed = ThunderstoreService.LoadInstalledMods(installDir)
                    .Select(entry => new InstalledModViewModel { ThunderstoreEntry = entry })
                    .ToList();
            }

            InstalledTabButton.Content = $"Installed ({installed.Count})";
            InstalledModsItemsControl.ItemsSource = installed;

            if (_isShowingInstalledTab)
            {
                EmptyStateText.Text = installed.Count == 0
                    ? "No mods installed for this game yet."
                    : string.Empty;
                EmptyStateText.Visibility = installed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async void InstallMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: ModItemViewModel vm })
                return;

            if (vm.NexusMod != null)
            {
                Process.Start(new ProcessStartInfo(vm.NexusMod.FilesPageUrl) { UseShellExecute = true });
                return;
            }

            if (vm.Package == null)
                return;

            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            {
                ModernMessageBox.Show(
                    "Selected game installation folder was not found on disk.",
                    "Game Folder Missing",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var plan = ThunderstoreService.ResolveInstallPlan(
                vm.Package,
                ResolutionCatalog,
                ThunderstoreService.LoadInstalledMods(installDir));
            if (!ConfirmRequiredModsForInstall(vm.Package, plan))
                return;

            vm.IsInstalling = true;
            RenderCurrentPage();

            try
            {
                await ExecuteThunderstoreInstallAsync(vm.Package, targetVersion: null, plan, installDir);
            }
            finally
            {
                vm.IsInstalling = false;
                RefreshInstalledModsView();
                RenderCurrentPage();
            }
        }

        private void ToggleInstalledMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: InstalledModViewModel { ThunderstoreEntry: not null } vm })
                return;

            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
                return;

            try
            {
                ThunderstoreService.SetModEnabled(installDir, vm.ThunderstoreEntry.FullName, !vm.ThunderstoreEntry.IsEnabled);
                RefreshInstalledModsView();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to update mod state: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UninstallInstalledMod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: InstalledModViewModel vm })
                return;

            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
                return;

            try
            {
                if (vm.NexusEntry != null)
                {
                    NexusModsService.UninstallMod(installDir, vm.NexusEntry.ModKey);
                }
                else if (vm.ThunderstoreEntry != null)
                {
                    ThunderstoreService.UninstallMod(installDir, vm.ThunderstoreEntry.FullName);
                }
                RefreshInstalledModsView();
                if (_activeProvider == ModProvider.Thunderstore)
                    RenderCurrentPage();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to uninstall mod: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenModPage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ModItemViewModel vm } && !string.IsNullOrWhiteSpace(vm.PageUrl))
            {
                Process.Start(new ProcessStartInfo(vm.PageUrl) { UseShellExecute = true });
            }
        }

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string dir = SelectedGameFolder;
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
            else
            {
                ModernMessageBox.Show("Game installation folder was not found.", "Folder Not Found", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ShowBrowseTab()
        {
            _isShowingInstalledTab = false;
            BrowseScrollViewer.Visibility = Visibility.Visible;
            InstalledScrollViewer.Visibility = Visibility.Collapsed;
            PaginationFooter.Visibility = Visibility.Visible;
            BrowseTabButton.SetResourceReference(BackgroundProperty, "AccentCtaBrush");
            BrowseTabButton.Foreground = System.Windows.Media.Brushes.White;
            InstalledTabButton.SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
            InstalledTabButton.SetResourceReference(ForegroundProperty, "ForegroundBrush");
        }

        private void BrowseTab_Click(object sender, RoutedEventArgs e)
        {
            ShowBrowseTab();
            if (_activeProvider == ModProvider.Thunderstore)
                RenderCurrentPage();
        }

        private void InstalledTab_Click(object sender, RoutedEventArgs e)
        {
            _isShowingInstalledTab = true;
            BrowseScrollViewer.Visibility = Visibility.Collapsed;
            InstalledScrollViewer.Visibility = Visibility.Visible;
            PaginationFooter.Visibility = Visibility.Collapsed;
            InstalledTabButton.SetResourceReference(BackgroundProperty, "AccentCtaBrush");
            InstalledTabButton.Foreground = System.Windows.Media.Brushes.White;
            BrowseTabButton.SetResourceReference(BackgroundProperty, "CardBackgroundBrush");
            BrowseTabButton.SetResourceReference(ForegroundProperty, "ForegroundBrush");
            RefreshInstalledModsView();
        }

        private void GameSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded)
                return;
            ApplyGameSearchFilter();
        }

        private async void ModSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded)
                return;
            _currentPage = 0;
            if (_activeProvider == ModProvider.NexusMods)
            {
                _nexusSearchDebounceCts?.Cancel();
                _nexusSearchDebounceCts?.Dispose();
                var debounceCts = new CancellationTokenSource();
                _nexusSearchDebounceCts = debounceCts;
                try
                {
                    await Task.Delay(350, debounceCts.Token);
                    if (!debounceCts.IsCancellationRequested)
                        await LoadNexusModsPageAsync(showOverlay: false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            else
            {
                ApplyModFilterAndSort();
            }
        }

        private async void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded)
                return;
            _currentPage = 0;
            if (_activeProvider == ModProvider.NexusMods)
            {
                if (_selectedGame != null)
                    await LoadNexusModsPageAsync();
                return;
            }
            if (_currentCatalog.Count == 0)
                return;
            ApplyModFilterAndSort();
        }

        private async void PaginationFooter_PageChanged(object? sender, PageChangedEventArgs e)
        {
            if (_currentPage == e.PageIndex)
                return;

            _currentPage = e.PageIndex;
            if (_activeProvider == ModProvider.NexusMods)
                await LoadNexusModsPageAsync();
            else
                RenderCurrentPage();
            BrowseScrollViewer.ScrollToTop();
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadInstalledProviderGamesAsync(forceRefresh: true);
        }

        private async void RefreshModsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGame == null)
                return;
            await LoadActiveGameModsAsync(forceRefresh: true);
            RefreshInstalledModsView();
        }

        internal static string? TryReadSteamAppManifestName(int appId, string installDir)
        {
            try
            {
                string acfPath = Path.GetFullPath(Path.Combine(installDir, "..", "..", $"appmanifest_{appId}.acf"));
                if (!File.Exists(acfPath))
                    return null;

                string content = File.ReadAllText(acfPath);
                var match = Regex.Match(content, "\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                return match.Success ? match.Groups[1].Value.Trim() : null;
            }
            catch
            {
                return null;
            }
        }

        internal static string NormalizeName(string value)
            => Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);

        private async void GameCardBorder_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Border border || border.DataContext is not ModGameOption game || game.InstalledAppId <= 0)
                return;

            var imageControl = FindVisualChild<Image>(border, "GameCoverImage");
            if (imageControl == null)
                return;

            int appId = game.InstalledAppId;

            try
            {
                string? cachedUri = SharedHttpClient.TryGetCachedPortraitUri(appId, _thumbnailCacheFolder);
                if (TryApplyCover(imageControl, cachedUri))
                    return;

                string? localPortrait = FindLocalSteamCover(appId, game.InstalledGamePath, portraitOnly: true);
                if (TryApplyCover(imageControl, localPortrait))
                    return;

                string? fetchedUri = await SharedHttpClient.EnsurePortraitCoverCachedAsync(appId, _thumbnailCacheFolder);
                if (border.DataContext is ModGameOption current && current.InstalledAppId == appId)
                {
                    if (!TryApplyCover(imageControl, fetchedUri))
                        TryApplyCover(imageControl, FindLocalSteamCover(appId, game.InstalledGamePath, portraitOnly: false));
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[ModsView] Cover load failed for AppID {appId}: {ex.Message}");
            }
        }

        private static bool TryApplyCover(Image imageControl, string? pathOrUri)
        {
            if (string.IsNullOrWhiteSpace(pathOrUri))
                return false;

            try
            {
                string localPath = Uri.TryCreate(pathOrUri, UriKind.Absolute, out var uri) && uri.IsFile
                    ? uri.LocalPath
                    : pathOrUri;
                var bmp = SharedHttpClient.LoadFrozenBitmap(localPath, decodePixelWidth: 340);
                if (bmp == null)
                    return false;

                imageControl.Source = bmp;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string? FindLocalSteamCover(int appId, string installPath, bool portraitOnly)
        {
            string[] candidates = portraitOnly
                ? new[]
                {
                    Path.GetFullPath(Path.Combine(installPath, "..", "..", "..", "appcache", "librarycache", $"{appId}_library_600x900.jpg")),
                    Path.GetFullPath(Path.Combine(installPath, "..", "..", "..", "appcache", "librarycache", appId.ToString(), "library_600x900.jpg"))
                }
                : new[]
                {
                    Path.Combine(_thumbnailCacheFolder, $"{appId}.jpg"),
                    Path.GetFullPath(Path.Combine(installPath, "..", "..", "..", "appcache", "librarycache", $"{appId}_header.jpg")),
                    Path.GetFullPath(Path.Combine(installPath, "..", "..", "..", "appcache", "librarycache", appId.ToString(), "header.jpg"))
                };

            return candidates.FirstOrDefault(path =>
            {
                try { return File.Exists(path) && new FileInfo(path).Length > 0; }
                catch { return false; }
            });
        }

        private void ThumbnailBorder_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is Border border && border.ActualWidth > 0 && border.ActualHeight > 0)
                ApplyThumbnailClip(border, border.ActualWidth, border.ActualHeight);
        }

        private void ThumbnailBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Border border && e.NewSize.Width > 0 && e.NewSize.Height > 0)
                ApplyThumbnailClip(border, e.NewSize.Width, e.NewSize.Height);
        }

        private static void ApplyThumbnailClip(Border border, double width, double height)
            => border.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 11, 11);

        private void GamesScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (GamesScrollViewer != null)
                UpdateCardPanelLayout(GamesScrollViewer, InstalledModsPanelRef: true);
        }

        private void BrowseScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (BrowseScrollViewer != null &&
                UpdateCardPanelLayout(BrowseScrollViewer, InstalledModsPanelRef: false) &&
                _filteredCatalog.Count > 0)
            {
                RenderCurrentPage();
            }
        }

        private void ModsItemsControl_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged &&
                BrowseScrollViewer != null &&
                UpdateCardPanelLayout(BrowseScrollViewer, InstalledModsPanelRef: false) &&
                _filteredCatalog.Count > 0)
            {
                RenderCurrentPage();
            }
        }

        private bool UpdateCardPanelLayout(ScrollViewer scrollViewer, bool InstalledModsPanelRef)
        {
            if (scrollViewer == null)
                return false;

            double availableWidth = scrollViewer.ViewportWidth > 0 ? scrollViewer.ViewportWidth : scrollViewer.ActualWidth;
            if (availableWidth <= 0)
                return false;

            const double cardSlotWidth = 179; // 165px min card + 14px gap
            int columns = Math.Max(1, (int)(availableWidth / cardSlotWidth));

            if (InstalledModsPanelRef)
            {
                if (GameGridColumns != columns)
                    GameGridColumns = columns;
                return false;
            }

            if (ModGridColumns != columns)
                ModGridColumns = columns;

            int newPageSize = columns * RowsPerPage;
            bool pageSizeChanged = newPageSize != _pageSize;
            _pageSize = newPageSize;
            return pageSizeChanged;
        }

        private async void ModCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ModItemViewModel vm })
                return;

            if (vm.NexusMod != null)
                await OpenNexusModDetailAsync(vm.NexusMod);
            else if (vm.Package != null)
                await OpenModDetailAsync(vm.Package);
        }

        private async Task OpenNexusModDetailAsync(NexusMod mod)
        {
            _detailCts?.Cancel();
            _detailCts?.Dispose();
            var cts = new CancellationTokenSource();
            _detailCts = cts;
            _selectedMod = null;
            _selectedNexusMod = mod;

            NexusDetailTitleText.Text = mod.Name;
            NexusDetailBreadcrumbGameText.Text = _selectedGame?.Name ?? "NexusMods";
            NexusDetailSummaryText.Text = string.IsNullOrWhiteSpace(mod.Summary)
                ? "No summary provided."
                : mod.Summary;
            NexusDetailCategoryText.Text = string.IsNullOrWhiteSpace(mod.Category)
                ? "MOD"
                : mod.Category.ToUpperInvariant();
            NexusDetailAuthorText.Text = string.IsNullOrWhiteSpace(mod.Uploader) || string.Equals(mod.Author, mod.Uploader, StringComparison.OrdinalIgnoreCase)
                ? $"Created by {mod.Author}"
                : $"Created by {mod.Author} · Uploaded by {mod.Uploader}";

            NexusDetailStatEndorsements.Text = mod.FormattedEndorsements;
            NexusDetailStatDownloads.Text = mod.FormattedDownloads;
            NexusDetailStatVersion.Text = string.IsNullOrWhiteSpace(mod.Version) ? "-" : mod.Version;
            NexusDetailStatUpdated.Text = mod.UpdatedAt.HasValue ? mod.UpdatedAt.Value.ToLocalTime().ToString("yyyy-MM-dd") : "-";

            NexusDetailMetaModId.Text = $"Mod ID: #{mod.ModId}";
            NexusDetailMetaCreated.Text = mod.CreatedAt.HasValue
                ? $"Created: {mod.CreatedAt.Value.ToLocalTime():yyyy-MM-dd}"
                : "Created: -";
            NexusDetailMetaSize.Text = $"Size: {mod.FormattedSize}";

            NexusStatsEndorsements.Text = mod.Endorsements.ToString("N0");
            NexusStatsDownloads.Text = mod.Downloads.ToString("N0");
            NexusStatsVersion.Text = string.IsNullOrWhiteSpace(mod.Version) ? "-" : mod.Version;
            NexusStatsSize.Text = mod.FormattedSize;
            NexusStatsModId.Text = $"#{mod.ModId}";
            NexusStatsCategory.Text = string.IsNullOrWhiteSpace(mod.Category) ? "-" : mod.Category;
            NexusStatsCreated.Text = mod.CreatedAt.HasValue ? mod.CreatedAt.Value.ToLocalTime().ToString("yyyy-MM-dd") : "-";
            NexusStatsUpdated.Text = mod.UpdatedAt.HasValue ? mod.UpdatedAt.Value.ToLocalTime().ToString("yyyy-MM-dd") : "-";

            NexusDetailTagsItemsControl.ItemsSource = mod.Tags;
            NexusDetailTagsPanel.Visibility = mod.Tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            NexusDetailBannerImage.Source = !string.IsNullOrWhiteSpace(mod.PictureUrl)
                ? new System.Windows.Media.Imaging.BitmapImage(new Uri(mod.PictureUrl, UriKind.Absolute))
                : null;

            string html = NexusModsService.ConvertBbCodeToHtml(mod.Description);
            NexusDetailDescriptionViewer.Document = !string.IsNullOrWhiteSpace(html)
                ? BuildReadmeFlowDocument(html)
                : CreatePlainFlowDocument("Loading description from NexusMods...");

            NexusDetailFilesItemsControl.ItemsSource = null;
            NexusDetailRequirementsItemsControl.ItemsSource = null;
            NexusDetailImagesItemsControl.ItemsSource = null;
            NexusDetailVideosItemsControl.ItemsSource = null;
            NexusDetailPostsItemsControl.ItemsSource = null;
            NexusDetailBugsItemsControl.ItemsSource = null;
            NexusDetailLogsItemsControl.ItemsSource = null;
            NexusDetailRequirementsPanel.Visibility = Visibility.Collapsed;
            NexusFilesEmptyText.Text = "Loading files from NexusMods...";
            NexusFilesEmptyText.Visibility = Visibility.Visible;
            NexusTabFilesButton.Content = "FILES";
            NexusTabImagesButton.Content = "IMAGES";
            NexusTabVideosButton.Content = "VIDEOS";
            NexusTabPostsButton.Content = "POSTS";
            NexusTabBugsButton.Content = "BUGS";
            NexusTabLogsButton.Content = "LOGS";

            await ShowNexusDetailTabAsync(0);
            ModDetailPanel.Visibility = Visibility.Collapsed;
            ModsContentPanel.Visibility = Visibility.Collapsed;
            NexusModDetailPanel.Visibility = Visibility.Visible;

            try
            {
                var (files, reqs, description) = await NexusModsService.GetModWebDetailsAsync(mod.DomainName, mod.GameId, mod.ModId, cts.Token);
                if (cts.IsCancellationRequested || !ReferenceEquals(_selectedNexusMod, mod))
                    return;

                if (!string.IsNullOrWhiteSpace(description))
                    mod.Description = description;
                string resolvedHtml = NexusModsService.ConvertBbCodeToHtml(mod.Description);
                NexusDetailDescriptionViewer.Document = !string.IsNullOrWhiteSpace(resolvedHtml)
                    ? BuildReadmeFlowDocument(resolvedHtml)
                    : CreatePlainFlowDocument(string.IsNullOrWhiteSpace(mod.Summary) ? "No description provided." : mod.Summary);

                NexusDetailFilesItemsControl.ItemsSource = files.Select(f => new VersionRowViewModel
                {
                    NexusMod = mod,
                    NexusFile = f,
                    VersionLabel = f.Name,
                    CategoryLabel = string.IsNullOrWhiteSpace(f.CategoryName) ? "FILE" : f.CategoryName.ToUpperInvariant(),
                    MetaLabel = f.UploadedAt.HasValue
                        ? $"v{f.Version} · {f.SizeLabel} · Uploaded {f.UploadedAt.Value:yyyy-MM-dd}"
                        : $"v{f.Version} · {f.SizeLabel}",
                    Description = f.Description,
                    CustomActionText = "Download"
                }).ToList();

                NexusFilesEmptyText.Text = "No files listed for this mod.";
                NexusFilesEmptyText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                NexusTabFilesButton.Content = $"FILES {files.Count}";

                NexusDetailRequirementsItemsControl.ItemsSource = reqs;
                NexusDetailRequirementsPanel.Visibility = reqs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                NexusFilesEmptyText.Text = $"Could not load files: {ex.Message}";
                NexusFilesEmptyText.Visibility = Visibility.Visible;
                Logger.Log($"[ModsView] NexusMods web details error: {ex.Message}");
            }
        }

        private async Task OpenModDetailAsync(ThunderstorePackage package)
        {
            _detailCts?.Cancel();
            _detailCts?.Dispose();
            var cts = new CancellationTokenSource();
            _detailCts = cts;
            _selectedNexusMod = null;
            _selectedMod = package;

            DetailTabRequiredButton.Visibility = Visibility.Visible;
            DetailTabVersionsButton.Visibility = Visibility.Visible;

            DetailTitleText.Text = package.Name;
            DetailBreadcrumbGameText.Text = _selectedGame?.Name ?? "Mods";
            DetailSubtitleText.Text = string.IsNullOrWhiteSpace(package.Description)
                ? "No description provided."
                : package.Description;
            DetailAuthorText.Text = $"by {package.Owner}";
            DetailPackageKeyText.Text = $"{package.FullName}-{package.LatestVersion}";

            DetailIconImage.Source = !string.IsNullOrWhiteSpace(package.IconUrl)
                ? new System.Windows.Media.Imaging.BitmapImage(new Uri(package.IconUrl, UriKind.Absolute))
                : null;

            DetailMetaVersion.Text = package.LatestVersion;
            DetailMetaUpdated.Text = package.Latest?.DateCreated is DateTime dt
                ? dt.ToLocalTime().ToString("yyyy-MM-dd")
                : "-";
            DetailMetaDownloads.Text = package.FormattedDownloads;
            DetailMetaRating.Text = package.RatingScore.ToString();
            DetailMetaSize.Text = package.FormattedSize;
            DetailMetaDependencies.Text = package.DependencyCount == 0
                ? "None"
                : $"{package.DependencyCount} mod(s)";

            var categories = package.Categories?.Where(c => !string.IsNullOrWhiteSpace(c)).ToList() ?? new List<string>();
            DetailCategoriesItemsControl.ItemsSource = categories;
            DetailCategoriesCard.Visibility = categories.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            RefreshDetailDependenciesList(package);
            RefreshDetailVersionsList(package);

            RefreshDetailInstallState();
            ShowDetailTab(0);

            ModsContentPanel.Visibility = Visibility.Collapsed;
            ModDetailPanel.Visibility = Visibility.Visible;

            DetailReadmeViewer.Document = CreatePlainFlowDocument("Loading README from Thunderstore...");
            string readmeHtml = await ThunderstoreService.GetPackageReadmeHtmlAsync(package.Owner, package.Name, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_selectedMod, package))
                return;

            DetailReadmeViewer.Document = !string.IsNullOrWhiteSpace(readmeHtml)
                ? BuildReadmeFlowDocument(readmeHtml)
                : CreatePlainFlowDocument(string.IsNullOrWhiteSpace(package.Description) ? "No additional details provided." : package.Description);
        }

        private void RefreshDetailVersionsList(ThunderstorePackage package)
        {
            var installedEntry = FindInstalledEntryForPackage(package);

            var versions = package.Versions
                .Select(v =>
                {
                    string sizeText = v.FileSize >= 1024 * 1024
                        ? $"{v.FileSize / (1024.0 * 1024.0):F1} MB"
                        : v.FileSize >= 1024
                            ? $"{v.FileSize / 1024.0:F0} KB"
                            : "-";
                    string dateText = v.DateCreated.HasValue ? v.DateCreated.Value.ToLocalTime().ToString("yyyy-MM-dd") : string.Empty;
                    bool isInstalled = installedEntry != null &&
                        VersionsMatch(installedEntry.Version, v.VersionNumber);

                    return new VersionRowViewModel
                    {
                        Package = package,
                        Version = v,
                        VersionLabel = $"v{v.VersionNumber}",
                        MetaLabel = string.IsNullOrEmpty(dateText)
                            ? $"{v.Downloads:N0} downloads · {sizeText}"
                            : $"{dateText} · {v.Downloads:N0} downloads · {sizeText}",
                        IsInstalledVersion = isInstalled
                    };
                })
                .ToList();

            DetailVersionsItemsControl.ItemsSource = versions;
            DetailTabVersionsButton.Content = $"Versions ({versions.Count})";
        }

        private void RefreshDetailDependenciesList(ThunderstorePackage package)
        {
            var installedMods = ThunderstoreService.LoadInstalledMods(SelectedGameFolder);
            var deps = (package.Latest?.Dependencies ?? new List<string>())
                .Select(d =>
                {
                    var (fullName, minVer) = ThunderstoreService.ParseDependency(d);
                    var parts = fullName.Split('-', 2);
                    string name = parts.Length == 2 ? $"{parts[0]} / {parts[1]}" : fullName;
                    var matchedPkg = ResolutionCatalog.FirstOrDefault(p =>
                        string.Equals(p.FullName, fullName, StringComparison.OrdinalIgnoreCase));

                    var installed = matchedPkg != null
                        ? ThunderstoreService.FindInstalledMod(installedMods, matchedPkg)
                        : ThunderstoreService.FindInstalledMod(installedMods, fullName, parts.Length == 2 ? parts[1] : fullName);

                    string baseLabel = !string.IsNullOrWhiteSpace(minVer) ? $"Min v{minVer}" : "Latest";
                    string statusSuffix;
                    if (installed == null)
                    {
                        statusSuffix = "Missing";
                    }
                    else if (!ThunderstoreService.MeetsMinimumVersion(installed.Version, minVer))
                    {
                        statusSuffix = $"Update (v{installed.Version})";
                    }
                    else
                    {
                        statusSuffix = installed.IsEnabled ? "Installed" : "Disabled";
                    }

                    return new DependencyRowViewModel
                    {
                        FullDependency = d,
                        Name = name,
                        Version = $"{baseLabel} · {statusSuffix}",
                        MatchedPackage = matchedPkg
                    };
                })
                .ToList();

            DetailDependenciesItemsControl.ItemsSource = deps;
            DetailTabRequiredButton.Content = $"Required ({deps.Count})";
        }

        private InstalledModEntry? FindInstalledEntryForPackage(ThunderstorePackage package)
        {
            return ThunderstoreService.FindInstalledMod(
                ThunderstoreService.LoadInstalledMods(SelectedGameFolder),
                package);
        }

        private static bool VersionsMatch(string? installedVersion, string? packageVersion)
        {
            if (string.IsNullOrWhiteSpace(installedVersion) || string.IsNullOrWhiteSpace(packageVersion))
                return false;

            string normA = NormalizeVersion(installedVersion);
            string normB = NormalizeVersion(packageVersion);
            return string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeVersion(string version)
        {
            string trimmed = version.Trim().TrimStart('v', 'V');
            var parts = trimmed.Split('.');
            if (parts.Length == 4 && parts[3] == "0")
                return $"{parts[0]}.{parts[1]}.{parts[2]}";
            return trimmed;
        }

        private async void DependencyRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: DependencyRowViewModel { MatchedPackage: not null } dep })
                await OpenModDetailAsync(dep.MatchedPackage);
        }

        private async void VersionInstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: VersionRowViewModel vm })
                return;

            if (vm.NexusMod != null && vm.NexusFile != null)
            {
                if (!string.IsNullOrWhiteSpace(NexusModsService.GetSavedApiKey()))
                {
                    await InstallNexusFileAsync(vm.NexusMod, vm.NexusFile);
                    return;
                }

                await DownloadNexusFileViaWebViewAsync(vm.NexusMod, vm.NexusFile);
                return;
            }

            if (vm.Package != null)
                await InstallPackageFromDetailAsync(vm.Package, vm.Version);
        }

        private async Task InstallNexusFileAsync(NexusMod mod, NexusModFile file)
        {
            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
                return;

            string apiKey = NexusModsService.GetSavedApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
                return;

            try
            {
                LoadingStatusText.Text = $"Requesting download link for {file.Name}...";
                LoadingOverlay.Visibility = Visibility.Visible;

                string directUrl = await NexusModsService.GetDirectDownloadUrlAsync(mod.DomainName, mod.ModId, file.FileId, apiKey);
                LoadingStatusText.Text = $"Downloading & extracting {file.Name}...";
                int count = await NexusModsService.DownloadAndInstallFileAsync(
                    directUrl,
                    installDir,
                    mod.Name,
                    file.Version,
                    $"nexus:{mod.ModId}:{file.FileId}");

                RefreshInstalledModsView();
                ModernMessageBox.Show($"Installed {mod.Name} ({count} file(s) extracted).", "Mod Installed", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                Logger.Log($"[ModsView] API download fallback to WebView2: {ex.Message}");
                await DownloadNexusFileViaWebViewAsync(mod, file);
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private async Task DownloadNexusFileViaWebViewAsync(NexusMod mod, NexusModFile? file)
        {
            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            {
                ModernMessageBox.Show("Game installation folder was not found.", "Folder Missing", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _nexusDownloadRevealCts?.Cancel();
            _nexusDownloadRevealCts?.Dispose();
            var revealCts = new CancellationTokenSource();
            _nexusDownloadRevealCts = revealCts;

            _nexusDownloadMod = mod;
            _nexusDownloadFile = file;
            _activeNexusDownloadOp = null;

            string targetUrl = file != null && file.FileId > 0
                ? $"{mod.FilesPageUrl}&file_id={file.FileId}"
                : mod.FilesPageUrl;

            NexusDownloadModalTitle.Text = file != null ? $"Download: {file.Name}" : $"Download: {mod.Name}";
            NexusDownloadModalSubtitle.Text = "Complete any verification or click Download below. This window closes automatically once download starts.";
            LoadingStatusText.Text = $"Starting in-app download for {file?.Name ?? mod.Name}...";
            LoadingOverlay.Visibility = Visibility.Visible;

            // Keep WebView2 invisible while loading silently in the background; reveal only if user action is needed.
            NexusDownloadModalOverlay.Opacity = 0;
            NexusDownloadModalOverlay.IsHitTestVisible = false;
            NexusDownloadModalOverlay.Visibility = Visibility.Visible;

            try
            {
                if (!_nexusDownloadWebViewReady || NexusDownloadWebView.CoreWebView2 == null)
                {
                    var env = await NexusWebViewSession.GetEnvironmentAsync();
                    await NexusDownloadWebView.EnsureCoreWebView2Async(env);
                    WebViewHelper.TrackBrowserProcess(NexusDownloadWebView);
                    NexusDownloadWebView.CoreWebView2.DownloadStarting += NexusDownloadWebView_DownloadStarting;
                    _nexusDownloadWebViewReady = true;
                }

                await NexusWebViewSession.EnsureSavedExtensionLoadedAsync(NexusDownloadWebView.CoreWebView2);
                NexusDownloadWebView.Source = new Uri(targetUrl);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(8), revealCts.Token);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (!revealCts.IsCancellationRequested && _activeNexusDownloadOp == null &&
                                NexusDownloadModalOverlay.Visibility == Visibility.Visible)
                            {
                                LoadingOverlay.Visibility = Visibility.Collapsed;
                                NexusDownloadModalOverlay.Opacity = 1;
                                NexusDownloadModalOverlay.IsHitTestVisible = true;
                            }
                        });
                    }
                    catch (OperationCanceledException)
                    {
                    }
                });
            }
            catch (Exception ex)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                NexusDownloadModalOverlay.Visibility = Visibility.Collapsed;
                ModernMessageBox.Show($"In-app WebView2 download failed: {ex.Message}", "Download Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void NexusDownloadWebView_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            _nexusDownloadRevealCts?.Cancel();

            string suggestedName = Path.GetFileName(e.ResultFilePath);
            string ext = Path.GetExtension(suggestedName);
            if (string.IsNullOrWhiteSpace(ext))
                ext = ".zip";

            string tempPath = Path.Combine(Path.GetTempPath(), $"hz_nexus_dl_{Guid.NewGuid():N}{ext}");
            _nexusDownloadTempPath = tempPath;
            _activeNexusDownloadOp = e.DownloadOperation;

            e.ResultFilePath = tempPath;
            e.Handled = true;

            NexusDownloadModalOverlay.Visibility = Visibility.Collapsed;
            NexusDownloadModalOverlay.Opacity = 1;
            NexusDownloadModalOverlay.IsHitTestVisible = true;
            LoadingStatusText.Text = $"Downloading {suggestedName}...";
            LoadingOverlay.Visibility = Visibility.Visible;

            e.DownloadOperation.BytesReceivedChanged += NexusDownloadOperation_BytesReceivedChanged;
            e.DownloadOperation.StateChanged += NexusDownloadOperation_StateChanged;
        }

        private void NexusDownloadOperation_BytesReceivedChanged(object? sender, object e)
        {
            if (sender is not CoreWebView2DownloadOperation op)
                return;

            Dispatcher.InvokeAsync(() =>
            {
                double receivedMb = op.BytesReceived / (1024.0 * 1024.0);
                double totalMb = (op.TotalBytesToReceive ?? 0) / (1024.0 * 1024.0);
                string fileName = _nexusDownloadFile?.Name ?? _nexusDownloadMod?.Name ?? "mod archive";
                LoadingStatusText.Text = totalMb > 0
                    ? $"Downloading {fileName} ({receivedMb:F1} / {totalMb:F1} MB)..."
                    : $"Downloading {fileName} ({receivedMb:F1} MB)...";
            });
        }

        private async void NexusDownloadOperation_StateChanged(object? sender, object e)
        {
            if (sender is not CoreWebView2DownloadOperation op)
                return;

            if (op.State == CoreWebView2DownloadState.InProgress)
                return;

            await Dispatcher.InvokeAsync(async () =>
            {
                op.BytesReceivedChanged -= NexusDownloadOperation_BytesReceivedChanged;
                op.StateChanged -= NexusDownloadOperation_StateChanged;

                string? tempPath = _nexusDownloadTempPath;
                NexusMod? mod = _nexusDownloadMod;
                NexusModFile? file = _nexusDownloadFile;
                _activeNexusDownloadOp = null;

                try
                {
                    if (op.State == CoreWebView2DownloadState.Completed &&
                        !string.IsNullOrWhiteSpace(tempPath) &&
                        File.Exists(tempPath) &&
                        mod != null)
                    {
                        string installDir = SelectedGameFolder;
                        LoadingOverlay.Visibility = Visibility.Collapsed;
                        await ConfirmAndInstallNexusArchiveAsync(
                            tempPath,
                            installDir,
                            mod.Name,
                            file?.Version ?? mod.Version,
                            file != null ? $"nexus:{mod.ModId}:{file.FileId}" : $"nexus:{mod.ModId}",
                            mod.Description);
                    }
                    else if (op.State == CoreWebView2DownloadState.Interrupted)
                    {
                        ModernMessageBox.Show(
                            $"Download was interrupted ({op.InterruptReason}).",
                            "Download Interrupted",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show($"Failed to extract downloaded mod: {ex.Message}", "Install Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(tempPath) && File.Exists(tempPath))
                            File.Delete(tempPath);
                    }
                    catch { }
                    NexusDownloadWebView.CoreWebView2?.Navigate("about:blank");
                }
            });
        }

        private void CancelNexusWebDownload_Click(object sender, RoutedEventArgs e)
        {
            _nexusDownloadRevealCts?.Cancel();
            try { _activeNexusDownloadOp?.Cancel(); } catch { }
            _activeNexusDownloadOp = null;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            NexusDownloadModalOverlay.Visibility = Visibility.Collapsed;
            NexusDownloadModalOverlay.Opacity = 1;
            NexusDownloadModalOverlay.IsHitTestVisible = true;
            NexusDownloadWebView.CoreWebView2?.Navigate("about:blank");
        }

        private void RefreshDetailInstallState()
        {
            if (_selectedMod == null)
                return;

            var installedEntry = FindInstalledEntryForPackage(_selectedMod);

            if (installedEntry != null)
            {
                DetailInstallButton.Content = "Installed";
                DetailInstallButton.IsEnabled = false;
                DetailInstalledActionsGrid.Visibility = Visibility.Visible;
                DetailToggleEnableButton.Content = installedEntry.IsEnabled ? "Disable" : "Enable";
            }
            else
            {
                DetailInstallButton.Content = "Install";
                DetailInstallButton.IsEnabled = true;
                DetailInstalledActionsGrid.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowDetailTab(int tabIndex)
        {
            DetailReadmeViewer.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailDependenciesItemsControl.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            DetailVersionsItemsControl.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

            void StyleTab(Button btn, bool active)
            {
                btn.Background = Brushes.Transparent;
                if (active)
                {
                    btn.SetResourceReference(ForegroundProperty, "ForegroundBrush");
                    btn.SetResourceReference(BorderBrushProperty, "AccentBrush");
                    btn.BorderThickness = new Thickness(0, 0, 0, 2);
                }
                else
                {
                    btn.SetResourceReference(ForegroundProperty, "MutedForegroundBrush");
                    btn.BorderBrush = Brushes.Transparent;
                    btn.BorderThickness = new Thickness(0, 0, 0, 2);
                }
            }

            StyleTab(DetailTabReadmeButton, tabIndex == 0);
            StyleTab(DetailTabRequiredButton, tabIndex == 1);
            StyleTab(DetailTabVersionsButton, tabIndex == 2);
        }

        private void BackToModsButton_Click(object sender, RoutedEventArgs e)
        {
            _detailCts?.Cancel();
            _selectedMod = null;
            _selectedNexusMod = null;
            ModDetailPanel.Visibility = Visibility.Collapsed;
            NexusModDetailPanel.Visibility = Visibility.Collapsed;
            ModsContentPanel.Visibility = Visibility.Visible;
            if (_nexusTabWebViewReady)
                NexusTabWebView.CoreWebView2?.Navigate("about:blank");
        }

        private async Task ShowNexusDetailTabAsync(int tabIndex)
        {
            NexusDetailDescriptionPanel.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailFilesPanel.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailImagesPanel.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailVideosPanel.Visibility = tabIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailPostsPanel.Visibility = tabIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailBugsPanel.Visibility = tabIndex == 5 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailLogsPanel.Visibility = tabIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
            NexusDetailStatsPanel.Visibility = tabIndex == 7 ? Visibility.Visible : Visibility.Collapsed;

            var nexusAmber = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DA8E35"));
            var cardBg = FindResource("CardBackgroundBrush") as Brush ?? Brushes.Transparent;
            void StyleTab(Button btn, bool active)
            {
                if (active)
                {
                    btn.Background = cardBg;
                    btn.SetResourceReference(ForegroundProperty, "ForegroundBrush");
                    btn.BorderBrush = nexusAmber;
                }
                else
                {
                    btn.Background = Brushes.Transparent;
                    btn.SetResourceReference(ForegroundProperty, "MutedForegroundBrush");
                    btn.BorderBrush = Brushes.Transparent;
                }
            }

            StyleTab(NexusTabDescriptionButton, tabIndex == 0);
            StyleTab(NexusTabFilesButton, tabIndex == 1);
            StyleTab(NexusTabImagesButton, tabIndex == 2);
            StyleTab(NexusTabVideosButton, tabIndex == 3);
            StyleTab(NexusTabPostsButton, tabIndex == 4);
            StyleTab(NexusTabBugsButton, tabIndex == 5);
            StyleTab(NexusTabLogsButton, tabIndex == 6);
            StyleTab(NexusTabStatsButton, tabIndex == 7);

            if (tabIndex is >= 2 and <= 6 && _selectedNexusMod != null)
            {
                await LoadNativeNexusTabAsync(tabIndex, _selectedNexusMod);
            }
        }

        private async Task LoadNativeNexusTabAsync(int tabIndex, NexusMod mod)
        {
            string tabSlug = tabIndex switch
            {
                2 => "images",
                3 => "videos",
                4 => "posts",
                5 => "bugs",
                _ => "logs"
            };

            SetNexusTabEmptyText(tabIndex, $"Loading {tabSlug}...");
            _pendingNexusScrapeTab = tabIndex;
            _pendingNexusScrapeModId = mod.ModId;

            try
            {
                if (!_nexusTabWebViewReady || NexusTabWebView.CoreWebView2 == null)
                {
                    NexusTabWebView.Visibility = Visibility.Visible;
                    var env = await NexusWebViewSession.GetEnvironmentAsync();
                    await NexusTabWebView.EnsureCoreWebView2Async(env);
                    WebViewHelper.TrackBrowserProcess(NexusTabWebView);
                    NexusTabWebView.CoreWebView2.NavigationCompleted -= NexusTabWebView_NavigationCompleted;
                    NexusTabWebView.CoreWebView2.NavigationCompleted += NexusTabWebView_NavigationCompleted;
                    _nexusTabWebViewReady = true;
                }

                NexusTabWebView.Visibility = Visibility.Visible;
                NexusTabWebView.Source = new Uri($"{mod.PageUrl}?tab={tabSlug}");
            }
            catch (Exception ex)
            {
                SetNexusTabEmptyText(tabIndex, $"Could not load {tabSlug}: {ex.Message}");
                Logger.Log($"[ModsView] Silent NexusMods tab fetch failed: {ex.Message}");
            }
        }

        private void SetNexusTabEmptyText(int tabIndex, string? message)
        {
            var tb = tabIndex switch
            {
                2 => NexusImagesEmptyText,
                3 => NexusVideosEmptyText,
                4 => NexusPostsEmptyText,
                5 => NexusBugsEmptyText,
                6 => NexusLogsEmptyText,
                _ => null
            };
            if (tb == null)
                return;

            if (string.IsNullOrWhiteSpace(message))
            {
                tb.Visibility = Visibility.Collapsed;
            }
            else
            {
                tb.Text = message;
                tb.Visibility = Visibility.Visible;
            }
        }

        private async void NexusTabWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            int tabIndex = _pendingNexusScrapeTab;
            int modId = _pendingNexusScrapeModId;
            if (tabIndex is < 2 or > 6 || _selectedNexusMod == null || _selectedNexusMod.ModId != modId || NexusTabWebView.CoreWebView2 == null)
                return;

            try
            {
                string script = tabIndex switch
                {
                    2 => @"(() => {
                        const urls = new Set();
                        document.querySelectorAll('ul.thumbgallery img, .mod-gallery img, #mod_images_list img, a[data-lg-size] img, img[src*=""staticdelivery.nexusmods.com/mods/""]').forEach(img => {
                            const full = img.closest('a')?.href || img.getAttribute('data-src') || img.src || '';
                            if (full && !full.includes('avatars') && !full.includes('header')) urls.add(full.replace('/thumbnails/', '/'));
                        });
                        return JSON.stringify(Array.from(urls).slice(0, 30).map(u => ({ imageUrl: u, url: u })));
                    })()",
                    3 => @"(() => {
                        const items = [];
                        document.querySelectorAll('.video-tile, .mod-video, li.video, iframe[src*=""youtube""]').forEach(el => {
                            const title = el.querySelector('h3, h4, .title, a')?.textContent?.trim() || el.getAttribute('title') || 'Mod Video';
                            const url = el.querySelector('a')?.href || el.src || '';
                            if (url) items.push({ title, meta: url, url });
                        });
                        return JSON.stringify(items.slice(0, 20));
                    })()",
                    4 => @"(() => {
                        const items = [];
                        document.querySelectorAll('.comment, li[id^=""comment-""]').forEach(el => {
                            const author = el.querySelector('.comment-author, .author a, .user-name')?.textContent?.trim() || 'User';
                            const date = el.querySelector('time, .comment-date, .date')?.textContent?.trim() || '';
                            const body = el.querySelector('.comment-content-text, .comment-body, .comment-content')?.innerText?.trim() || '';
                            if (body) items.push({ title: author, meta: date, body });
                        });
                        return JSON.stringify(items.slice(0, 30));
                    })()",
                    5 => @"(() => {
                        const items = [];
                        document.querySelectorAll('.issue-row, .bug-report, tr.issue, .issues-list li').forEach(el => {
                            const title = el.querySelector('.issue-title, a, h3, td')?.textContent?.trim() || '';
                            const badge = el.querySelector('.status, .label, .tag')?.textContent?.trim() || 'OPEN';
                            const meta = el.querySelector('.author, time, .date')?.textContent?.trim() || '';
                            if (title) items.push({ title, badge, meta });
                        });
                        return JSON.stringify(items.slice(0, 30));
                    })()",
                    _ => @"(() => {
                        const items = [];
                        document.querySelectorAll('.mod-changelog li, .changelog-entry, #mod_logs li, .accordion dt').forEach(el => {
                            const title = el.querySelector('h3, strong, .version')?.textContent?.trim() || el.textContent?.trim()?.split('\n')[0] || 'Log';
                            const body = el.nextElementSibling?.innerText?.trim() || el.querySelector('ul, p, .changes')?.innerText?.trim() || '';
                            if (title) items.push({ title, body });
                        });
                        return JSON.stringify(items.slice(0, 30));
                    })()"
                };

                string raw = await NexusTabWebView.CoreWebView2.ExecuteScriptAsync(script);
                string unescaped = System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "[]";
                using var doc = System.Text.Json.JsonDocument.Parse(unescaped);

                var items = new List<NexusFeedItemViewModel>();
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        items.Add(new NexusFeedItemViewModel
                        {
                            Title = el.TryGetProperty("title", out var t) ? (t.GetString() ?? string.Empty) : string.Empty,
                            Meta = el.TryGetProperty("meta", out var m) ? (m.GetString() ?? string.Empty) : string.Empty,
                            Body = el.TryGetProperty("body", out var b) ? (b.GetString() ?? string.Empty) : string.Empty,
                            Badge = el.TryGetProperty("badge", out var bg) ? (bg.GetString() ?? string.Empty) : string.Empty,
                            ImageUrl = el.TryGetProperty("imageUrl", out var iu) ? (iu.GetString() ?? string.Empty) : string.Empty,
                            Url = el.TryGetProperty("url", out var u) ? (u.GetString() ?? string.Empty) : string.Empty
                        });
                    }
                }

                if (tabIndex == 2 && items.Count == 0 && !string.IsNullOrWhiteSpace(_selectedNexusMod.PictureUrl))
                    items.Add(new NexusFeedItemViewModel { ImageUrl = _selectedNexusMod.PictureUrl, Url = _selectedNexusMod.PictureUrl });

                switch (tabIndex)
                {
                    case 2:
                        NexusDetailImagesItemsControl.ItemsSource = items;
                        NexusTabImagesButton.Content = $"IMAGES {items.Count}";
                        SetNexusTabEmptyText(2, items.Count == 0 ? "No images found." : null);
                        break;
                    case 3:
                        NexusDetailVideosItemsControl.ItemsSource = items;
                        NexusTabVideosButton.Content = $"VIDEOS {items.Count}";
                        SetNexusTabEmptyText(3, items.Count == 0 ? "No videos found for this mod." : null);
                        break;
                    case 4:
                        NexusDetailPostsItemsControl.ItemsSource = items;
                        NexusTabPostsButton.Content = $"POSTS {items.Count}";
                        SetNexusTabEmptyText(4, items.Count == 0 ? "No posts found for this mod." : null);
                        break;
                    case 5:
                        NexusDetailBugsItemsControl.ItemsSource = items;
                        NexusTabBugsButton.Content = $"BUGS {items.Count}";
                        SetNexusTabEmptyText(5, items.Count == 0 ? "No bug reports found for this mod." : null);
                        break;
                    case 6:
                        NexusDetailLogsItemsControl.ItemsSource = items;
                        NexusTabLogsButton.Content = $"LOGS {items.Count}";
                        SetNexusTabEmptyText(6, items.Count == 0 ? "No changelog entries found." : null);
                        break;
                }
            }
            catch (Exception ex)
            {
                SetNexusTabEmptyText(tabIndex, $"Failed to parse tab data: {ex.Message}");
                Logger.Log($"[ModsView] NexusMods tab parse failed: {ex.Message}");
            }
            finally
            {
                NexusTabWebView.Visibility = Visibility.Collapsed;
            }
        }

        private void NexusGalleryImage_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: NexusFeedItemViewModel item } && !string.IsNullOrWhiteSpace(item.ImageUrl))
            {
                var (modal, body) = CreateStyledModalWindow(_selectedNexusMod?.Name ?? "Image Preview", string.Empty, 860);
                body.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    ClipToBounds = true,
                    MaxHeight = 560,
                    Child = new Image
                    {
                        Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(item.ImageUrl, UriKind.Absolute)),
                        Stretch = Stretch.Uniform
                    }
                });
                modal.ShowDialog();
            }
        }

        private void NexusVideoItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: NexusFeedItemViewModel item } && !string.IsNullOrWhiteSpace(item.Url))
                Process.Start(new ProcessStartInfo(item.Url) { UseShellExecute = true });
        }

        private async void NexusTabDescription_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(0);
        private async void NexusTabFiles_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(1);
        private async void NexusTabImages_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(2);
        private async void NexusTabVideos_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(3);
        private async void NexusTabPosts_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(4);
        private async void NexusTabBugs_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(5);
        private async void NexusTabLogs_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(6);
        private async void NexusTabStats_Click(object sender, RoutedEventArgs e) => await ShowNexusDetailTabAsync(7);

        private void NexusRequirementRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: NexusModRequirement req })
            {
                string targetUrl = !string.IsNullOrWhiteSpace(req.Url)
                    ? req.Url
                    : (_selectedNexusMod != null && req.ModId > 0
                        ? $"https://www.nexusmods.com/{_selectedNexusMod.DomainName}/mods/{req.ModId}"
                        : string.Empty);

                if (!string.IsNullOrWhiteSpace(targetUrl))
                    Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true });
            }
        }

        private void DetailTabReadme_Click(object sender, RoutedEventArgs e) => ShowDetailTab(0);
        private void DetailTabRequired_Click(object sender, RoutedEventArgs e) => ShowDetailTab(1);
        private void DetailTabVersions_Click(object sender, RoutedEventArgs e) => ShowDetailTab(2);

        private async void DetailInstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedNexusMod != null)
            {
                var files = (NexusDetailFilesItemsControl.ItemsSource as IEnumerable<VersionRowViewModel>)
                    ?.Select(v => v.NexusFile)
                    .Where(f => f != null)
                    .Cast<NexusModFile>()
                    .ToList();
                var mainFile = files?.FirstOrDefault(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                    ?? files?.FirstOrDefault();

                if (mainFile != null && !string.IsNullOrWhiteSpace(NexusModsService.GetSavedApiKey()))
                {
                    await InstallNexusFileAsync(_selectedNexusMod, mainFile);
                    return;
                }

                await DownloadNexusFileViaWebViewAsync(_selectedNexusMod, mainFile);
                return;
            }

            if (_selectedMod != null)
                await InstallPackageFromDetailAsync(_selectedMod, targetVersion: null);
        }

        private async void InstallNexusArchiveButton_Click(object sender, RoutedEventArgs e)
        {
            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            {
                ModernMessageBox.Show("Game installation folder was not found.", "Folder Missing", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Downloaded Mod Archive",
                Filter = "Mod Archives (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar|All Files (*.*)|*.*"
            };
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
                return;

            try
            {
                string modTitle = _selectedNexusMod?.Name ?? Path.GetFileNameWithoutExtension(dialog.FileName);
                string version = _selectedNexusMod?.Version ?? "archive";
                await ConfirmAndInstallNexusArchiveAsync(
                    dialog.FileName,
                    installDir,
                    modTitle,
                    version,
                    _selectedNexusMod != null ? $"nexus:{_selectedNexusMod.ModId}" : null,
                    _selectedNexusMod?.Description);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to install archive: {ex.Message}", "Install Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ConfirmAndInstallNexusArchiveAsync(
            string archivePath,
            string installDir,
            string modName,
            string version,
            string? modKey,
            string? modDescription)
        {
            LoadingStatusText.Text = $"Inspecting {modName} archive...";
            LoadingOverlay.Visibility = Visibility.Visible;
            NexusArchiveInstallPlan plan = await Task.Run(() =>
                NexusModsService.InspectArchiveInstallPlan(archivePath, installDir, modDescription));
            LoadingOverlay.Visibility = Visibility.Collapsed;

            var (prompt, root) = CreateStyledModalWindow(
                "Confirm Install Location",
                $"Target folder inside game directory for {modName}",
                560);

            var detectedBanner = new Border
            {
                Background = FindResource("CardBackgroundBrush") as Brush,
                BorderBrush = FindResource("BorderBrush") as Brush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var detectedStack = new StackPanel();
            detectedStack.Children.Add(new TextBlock
            {
                Text = "DETECTED TARGET",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = FindResource("AccentBrush") as Brush ?? Brushes.Orange,
                Margin = new Thickness(0, 0, 0, 3)
            });
            detectedStack.Children.Add(new TextBlock
            {
                Text = plan.DetectedReason,
                FontSize = 12,
                Foreground = FindResource("ForegroundBrush") as Brush ?? Brushes.White,
                TextWrapping = TextWrapping.Wrap
            });
            detectedBanner.Child = detectedStack;
            root.Children.Add(detectedBanner);

            root.Children.Add(new TextBlock
            {
                Text = "Target Subfolder (leave empty for game root)",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FindResource("MutedForegroundBrush") as Brush ?? Brushes.LightGray,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var pathRow = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var targetBox = CreateStyledInputBox(plan.TargetRelativeDir);
            targetBox.Height = 36;
            targetBox.VerticalContentAlignment = VerticalAlignment.Center;
            targetBox.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(targetBox, 0);

            var browseBtn = new Button
            {
                Content = "Browse...",
                Height = 36,
                Padding = new Thickness(14, 0, 14, 0),
                Style = FindResource("RoundedButtonStyle") as Style
            };
            browseBtn.Click += (_, _) =>
            {
                var folderDlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Select Target Folder Inside Game Directory",
                    InitialDirectory = Directory.Exists(Path.Combine(installDir, targetBox.Text.Trim()))
                        ? Path.Combine(installDir, targetBox.Text.Trim())
                        : installDir
                };
                if (folderDlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(folderDlg.FolderName))
                {
                    string rel = Path.GetRelativePath(installDir, folderDlg.FolderName);
                    if (rel.StartsWith("..", StringComparison.Ordinal))
                    {
                        ModernMessageBox.Show("Please select a folder inside the game installation directory.", "Invalid Folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    targetBox.Text = rel == "." ? string.Empty : rel;
                }
            };
            Grid.SetColumn(browseBtn, 1);

            pathRow.Children.Add(targetBox);
            pathRow.Children.Add(browseBtn);
            root.Children.Add(pathRow);

            if (!string.IsNullOrWhiteSpace(plan.ReadmeSnippet))
            {
                root.Children.Add(new TextBlock
                {
                    Text = "README / Description Hint",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = FindResource("MutedForegroundBrush") as Brush ?? Brushes.LightGray,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                var hintBox = CreateStyledInputBox(plan.ReadmeSnippet, isReadOnly: true);
                hintBox.TextWrapping = TextWrapping.Wrap;
                hintBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                hintBox.MaxHeight = 148;
                hintBox.Margin = new Thickness(0, 0, 0, 16);
                root.Children.Add(hintBox);
            }

            bool confirmed = false;
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button
            {
                Content = "Cancel",
                Height = 36,
                Padding = new Thickness(16, 0, 16, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Style = FindResource("RoundedButtonStyle") as Style
            };
            cancelBtn.Click += (_, _) => prompt.Close();
            var installBtn = new Button
            {
                Content = "Install Here",
                Height = 36,
                Padding = new Thickness(18, 0, 18, 0),
                Style = FindResource("PrimaryActionButtonStyle") as Style
            };
            installBtn.Click += (_, _) => { confirmed = true; prompt.Close(); };
            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(installBtn);
            root.Children.Add(btnRow);

            prompt.ShowDialog();

            if (!confirmed)
                return;

            string confirmedRelDir = targetBox.Text.Trim();
            LoadingStatusText.Text = $"Extracting {modName}...";
            LoadingOverlay.Visibility = Visibility.Visible;
            try
            {
                int count = await Task.Run(() => NexusModsService.InstallArchiveToGameFolder(
                    archivePath,
                    installDir,
                    modName,
                    version,
                    modKey,
                    confirmedRelDir,
                    plan.StripPrefix));

                RefreshInstalledModsView();
                string where = string.IsNullOrWhiteSpace(confirmedRelDir) ? "(game root)" : confirmedRelDir;
                ModernMessageBox.Show(
                    $"Installed '{modName}' ({count} file(s) extracted to {where}).",
                    "Mod Installed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void NexusApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            string current = NexusModsService.GetSavedApiKey();
            var prompt = new Window
            {
                Title = "NexusMods Personal API Key",
                Width = 460,
                Height = 200,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                ResizeMode = ResizeMode.NoResize,
                Background = FindResource("BackgroundBrush") as Brush ?? Brushes.Black,
                Foreground = FindResource("ForegroundBrush") as Brush ?? Brushes.White
            };

            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = "Optional: Enter your NexusMods Personal API Key (for listing files & Premium direct download). Leave blank to clear.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var keyBox = new TextBox
            {
                Text = current,
                Height = 34,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(keyBox);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button { Content = "Cancel", Width = 80, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
            cancelBtn.Click += (_, _) => prompt.Close();
            var saveBtn = new Button { Content = "Save", Width = 80, Height = 30 };
            saveBtn.Click += (_, _) =>
            {
                NexusModsService.SaveApiKey(keyBox.Text);
                prompt.Close();
            };
            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(saveBtn);
            root.Children.Add(btnRow);

            prompt.Content = root;
            prompt.ShowDialog();
        }

        private bool ConfirmRequiredModsForInstall(ThunderstorePackage targetPackage, ThunderstoreInstallPlan plan)
        {
            var depSteps = plan.Steps.Where(s => s.IsDependency).ToList();
            var depsToEnable = plan.DependenciesToEnable
                .Where(fn => !string.Equals(fn, targetPackage.FullName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool hasMissing = plan.MissingDependencies.Count > 0;

            if (!hasMissing && depSteps.Count == 0 && depsToEnable.Count == 0)
                return true;

            string title = hasMissing ? "Required Mods Unavailable" : "Install Required Mods First";
            string subtitle = hasMissing
                ? $"{targetPackage.Name} cannot be installed because some required mods are unavailable or do not meet the minimum version."
                : $"{targetPackage.Name} requires the following mod(s) before it can be installed. If you cancel, {targetPackage.Name} will not be installed.";

            var (prompt, root) = CreateStyledModalWindow(title, subtitle, 520);
            prompt.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Escape)
                    prompt.Close();
            };

            var fg = FindResource("ForegroundBrush") as Brush ?? Brushes.White;
            var muted = FindResource("MutedForegroundBrush") as Brush ?? Brushes.LightGray;
            var accent = FindResource("AccentBrush") as Brush ?? Brushes.Orange;
            var cardBg = FindResource("CardBackgroundBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(26, 29, 38));
            var borderBrush = FindResource("BorderBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(50, 56, 70));
            var danger = FindResource("DangerButtonBrush") as Brush ?? Brushes.IndianRed;

            var listStack = new StackPanel();

            Border CreateItemCard(UIElement child) => new()
            {
                Background = cardBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Child = child
            };

            foreach (var missing in plan.MissingDependencies)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textBlock = new TextBlock
                {
                    Text = missing,
                    FontSize = 12.5,
                    Foreground = fg,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                Grid.SetColumn(textBlock, 0);

                var statusBlock = new TextBlock
                {
                    Text = "Unavailable",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = danger,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(statusBlock, 1);

                row.Children.Add(textBlock);
                row.Children.Add(statusBlock);
                listStack.Children.Add(CreateItemCard(row));
            }

            foreach (var step in depSteps)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                leftStack.Children.Add(new TextBlock
                {
                    Text = step.Package.Name,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = fg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                leftStack.Children.Add(new TextBlock
                {
                    Text = $"by {step.Package.Owner}",
                    FontSize = 11,
                    Foreground = muted,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(leftStack, 0);

                var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
                rightStack.Children.Add(new TextBlock
                {
                    Text = !string.IsNullOrWhiteSpace(step.InstalledVersion)
                        ? $"Update v{step.InstalledVersion} -> v{step.Version.VersionNumber}"
                        : $"Install v{step.Version.VersionNumber}",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accent,
                    HorizontalAlignment = HorizontalAlignment.Right
                });
                if (!string.IsNullOrWhiteSpace(step.RequiredMinVersion))
                {
                    rightStack.Children.Add(new TextBlock
                    {
                        Text = $"Min required: v{step.RequiredMinVersion}",
                        FontSize = 10.5,
                        Foreground = muted,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                }
                Grid.SetColumn(rightStack, 1);

                row.Children.Add(leftStack);
                row.Children.Add(rightStack);
                listStack.Children.Add(CreateItemCard(row));
            }

            foreach (var fullName in depsToEnable)
            {
                var matchedPkg = ResolutionCatalog.FirstOrDefault(p =>
                    string.Equals(p.FullName, fullName, StringComparison.OrdinalIgnoreCase));
                string displayName = matchedPkg?.Name ?? fullName;

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                leftStack.Children.Add(new TextBlock
                {
                    Text = displayName,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = fg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                leftStack.Children.Add(new TextBlock
                {
                    Text = fullName,
                    FontSize = 11,
                    Foreground = muted,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(leftStack, 0);

                var statusBlock = new TextBlock
                {
                    Text = "Enable (currently disabled)",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accent,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(statusBlock, 1);

                row.Children.Add(leftStack);
                row.Children.Add(statusBlock);
                listStack.Children.Add(CreateItemCard(row));
            }

            root.Children.Add(new ScrollViewer
            {
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 0, 0, 16),
                Content = listStack
            });

            bool confirmed = false;
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

            if (hasMissing)
            {
                var closeBtn = new Button
                {
                    Content = "Close",
                    IsCancel = true,
                    IsDefault = true,
                    Height = 36,
                    Padding = new Thickness(18, 0, 18, 0),
                    Style = FindResource("RoundedButtonStyle") as Style
                };
                closeBtn.Click += (_, _) => prompt.Close();
                btnRow.Children.Add(closeBtn);
            }
            else
            {
                var cancelBtn = new Button
                {
                    Content = "Cancel",
                    IsCancel = true,
                    Height = 36,
                    Padding = new Thickness(16, 0, 16, 0),
                    Margin = new Thickness(0, 0, 8, 0),
                    Style = FindResource("RoundedButtonStyle") as Style
                };
                cancelBtn.Click += (_, _) => prompt.Close();

                var installBtn = new Button
                {
                    Content = "Install Required & Continue",
                    IsDefault = true,
                    Height = 36,
                    Padding = new Thickness(18, 0, 18, 0),
                    Style = FindResource("PrimaryActionButtonStyle") as Style
                };
                installBtn.Click += (_, _) => { confirmed = true; prompt.Close(); };

                btnRow.Children.Add(cancelBtn);
                btnRow.Children.Add(installBtn);
            }

            root.Children.Add(btnRow);
            prompt.ShowDialog();
            return confirmed;
        }

        private async Task InstallPackageFromDetailAsync(ThunderstorePackage package, ThunderstoreVersion? targetVersion)
        {
            string installDir = SelectedGameFolder;
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            {
                ModernMessageBox.Show(
                    "Selected game installation folder was not found on disk.",
                    "Game Folder Missing",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var plan = ThunderstoreService.ResolveInstallPlan(
                package,
                ResolutionCatalog,
                ThunderstoreService.LoadInstalledMods(installDir),
                targetVersion);
            if (!ConfirmRequiredModsForInstall(package, plan))
                return;

            try
            {
                DetailInstallButton.IsEnabled = false;
                DetailInstallButton.Content = "Installing...";

                await ExecuteThunderstoreInstallAsync(package, targetVersion, plan, installDir);
            }
            finally
            {
                RefreshInstalledModsView();
                RenderCurrentPage();
                RefreshDetailInstallState();
                RefreshDetailDependenciesList(package);
                RefreshDetailVersionsList(package);
            }
        }

        private async Task ExecuteThunderstoreInstallAsync(
            ThunderstorePackage package,
            ThunderstoreVersion? targetVersion,
            ThunderstoreInstallPlan plan,
            string installDir)
        {
            string targetVer = targetVersion?.VersionNumber ?? package.LatestVersion;
            int depCount = plan.Steps.Count(s => s.IsDependency);
            using var installCts = new CancellationTokenSource();
            bool finished = false;

            var modal = WindowNavigator.GetProgressModal();
            if (modal != null)
            {
                modal.Configure(
                    $"Installing {package.Name}",
                    "Prepare",
                    "Download",
                    "Extract",
                    "Finish",
                    "\uE896",
                    gameTitle: _selectedGame?.Name,
                    appId: _selectedGame?.InstalledAppId > 0 ? _selectedGame.InstalledAppId.ToString() : null);

                modal.ShowModal(
                    $"Preparing {package.Name} v{targetVer}...",
                    depCount > 0 ? $"{depCount} required mod(s) will be installed first" : string.Empty);
                modal.UpdateProgressStep(1);
                modal.SetControlButtons(true, onPauseResume: null, onCancel: () =>
                {
                    try
                    {
                        if (!Volatile.Read(ref finished))
                        {
                            modal.UpdateStatus("Cancelling...", "Stopping installation...");
                            installCts.Cancel();
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                });

                void OnProgress(ThunderstoreInstallProgress p)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (Volatile.Read(ref finished))
                            return;

                        switch (p.Stage)
                        {
                            case ThunderstoreInstallStage.Preparing:
                                modal.UpdateProgressStep(1);
                                modal.UpdateStatus(p.StatusText, p.DetailText);
                                modal.SetProgress(0, 100, isIndeterminate: true);
                                break;

                            case ThunderstoreInstallStage.Downloading:
                                modal.UpdateProgressStep(2);
                                modal.UpdateStatus(p.StatusText, p.DetailText);
                                if (p.TotalBytes is > 0)
                                {
                                    double pct = Math.Clamp((double)p.BytesDownloaded / p.TotalBytes.Value * 100.0, 0, 100);
                                    modal.SetProgress(pct, 100, isIndeterminate: false);
                                }
                                else
                                {
                                    modal.SetProgress(0, 100, isIndeterminate: true);
                                }
                                break;

                            case ThunderstoreInstallStage.Extracting:
                                modal.UpdateProgressStep(3);
                                modal.UpdateStatus(p.StatusText, p.DetailText);
                                if (p.TotalFiles > 0)
                                {
                                    double pct = Math.Clamp((double)p.ExtractedFiles / p.TotalFiles * 100.0, 0, 100);
                                    modal.SetProgress(pct, 100, isIndeterminate: false);
                                }
                                else
                                {
                                    modal.SetProgress(0, 100, isIndeterminate: true);
                                }
                                break;

                            case ThunderstoreInstallStage.Applying:
                                modal.UpdateProgressStep(4);
                                modal.UpdateStatus(p.StatusText, p.DetailText);
                                modal.SetProgress(100, 100, isIndeterminate: false);
                                break;
                        }
                    });
                }

                try
                {
                    await ThunderstoreService.InstallPackageWithDependenciesAsync(
                        package,
                        ResolutionCatalog,
                        installDir,
                        plan,
                        statusCallback: null,
                        targetVersion: targetVersion,
                        progressCallback: OnProgress,
                        cancellationToken: installCts.Token);

                    Volatile.Write(ref finished, true);
                    modal.UpdateProgressStep(4, completed: true);
                    modal.SetProgress(100, 100, isIndeterminate: false);
                    modal.ShowResultNotification(
                        true,
                        depCount > 0
                            ? $"Installed {package.Name} v{targetVer} along with {depCount} required mod(s)."
                            : $"Installed {package.Name} v{targetVer}.",
                        autoCloseMs: 1600);
                }
                catch (OperationCanceledException)
                {
                    Volatile.Write(ref finished, true);
                    modal.HideModal();
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref finished, true);
                    modal.UpdateProgressStep(2, failed: true);
                    modal.ShowResultNotification(false, $"Failed to install {package.Name}: {ex.Message}");
                }
                return;
            }

            try
            {
                LoadingStatusText.Text = $"Installing {package.Name} v{targetVer}...";
                LoadingOverlay.Visibility = Visibility.Visible;

                await ThunderstoreService.InstallPackageWithDependenciesAsync(
                    package,
                    ResolutionCatalog,
                    installDir,
                    plan,
                    statusCallback: null,
                    targetVersion: targetVersion,
                    progressCallback: p => Dispatcher.BeginInvoke(() =>
                    {
                        if (!Volatile.Read(ref finished))
                        {
                            LoadingStatusText.Text = string.IsNullOrWhiteSpace(p.DetailText)
                                ? p.StatusText
                                : $"{p.StatusText}\n{p.DetailText}";
                        }
                    }),
                    cancellationToken: installCts.Token);

                Volatile.Write(ref finished, true);
            }
            catch (OperationCanceledException)
            {
                Volatile.Write(ref finished, true);
            }
            catch (Exception ex)
            {
                Volatile.Write(ref finished, true);
                ModernMessageBox.Show($"Failed to install mod: {ex.Message}", "Install Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void DetailToggleEnableButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedMod == null)
                return;

            string installDir = SelectedGameFolder;
            var installedEntry = FindInstalledEntryForPackage(_selectedMod);
            if (installedEntry == null)
                return;

            ThunderstoreService.SetModEnabled(installDir, installedEntry.FullName, !installedEntry.IsEnabled);
            RefreshInstalledModsView();
            RefreshDetailInstallState();
            RefreshDetailDependenciesList(_selectedMod);
        }

        private void DetailUninstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedMod == null)
                return;

            string installDir = SelectedGameFolder;
            var installedEntry = FindInstalledEntryForPackage(_selectedMod);
            if (installedEntry == null)
                return;

            ThunderstoreService.UninstallMod(installDir, installedEntry.FullName);
            RefreshInstalledModsView();
            RenderCurrentPage();
            RefreshDetailInstallState();
            RefreshDetailDependenciesList(_selectedMod);
            RefreshDetailVersionsList(_selectedMod);
        }

        private void DetailOpenPageButton_Click(object sender, RoutedEventArgs e)
        {
            string? url = _selectedNexusMod?.PageUrl ?? _selectedMod?.PackageUrl;
            if (!string.IsNullOrWhiteSpace(url))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        private void DetailCopyKeyButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(DetailPackageKeyText.Text))
                Clipboard.SetText(DetailPackageKeyText.Text);
        }

        private FlowDocument CreatePlainFlowDocument(string text)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontSize = 13.5,
                FontFamily = FontFamily,
                Foreground = FindResource("ForegroundBrush") as Brush ?? Brushes.White
            };
            doc.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0, 0, 0, 10), LineHeight = 22 });
            return doc;
        }

        private FlowDocument BuildReadmeFlowDocument(string html)
        {
            var fg = FindResource("ForegroundBrush") as Brush ?? Brushes.White;
            var muted = FindResource("MutedForegroundBrush") as Brush ?? Brushes.LightGray;
            var accent = FindResource("AccentBrush") as Brush ?? Brushes.Orange;
            var codeBg = FindResource("CardBackgroundBrush") as Brush ?? Brushes.Transparent;
            var border = FindResource("BorderBrush") as Brush ?? Brushes.Gray;

            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontSize = 13.5,
                FontFamily = FontFamily,
                Foreground = fg
            };

            string cleaned = Regex.Replace(html, @"<script[^>]*>.*?</script>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            cleaned = Regex.Replace(cleaned, @"<style[^>]*>.*?</style>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);

            var blockMatches = Regex.Matches(
                cleaned,
                @"<(h[1-6]|p|pre|blockquote|ul|ol|hr)(?:\s[^>]*)?>(.*?)</\1>|<hr\s*/?>|<img\b[^>]*src=[""']([^""']+)[""'][^>]*/?>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            void AppendLooseText(string segment)
            {
                if (string.IsNullOrWhiteSpace(segment))
                    return;

                foreach (var paraText in Regex.Split(segment.Replace("\r\n", "\n"), @"\n{2,}"))
                {
                    string trimmed = paraText.Trim();
                    if (string.IsNullOrWhiteSpace(trimmed))
                        continue;

                    var lp = new Paragraph { Margin = new Thickness(0, 0, 0, 10), LineHeight = 22 };
                    AppendInlines(lp.Inlines, trimmed, accent, codeBg);
                    if (lp.Inlines.Count > 0)
                        doc.Blocks.Add(lp);
                }
            }

            if (blockMatches.Count == 0)
            {
                AppendLooseText(cleaned);
                return doc;
            }

            int lastIndex = 0;
            foreach (Match m in blockMatches)
            {
                if (m.Index > lastIndex)
                    AppendLooseText(cleaned[lastIndex..m.Index]);
                lastIndex = m.Index + m.Length;

                string imgSrc = m.Groups[3].Value;
                if (!string.IsNullOrWhiteSpace(imgSrc))
                {
                    if (Uri.TryCreate(imgSrc, UriKind.Absolute, out var imgUri) &&
                        (imgUri.Scheme == Uri.UriSchemeHttp || imgUri.Scheme == Uri.UriSchemeHttps))
                    {
                        var imgControl = new Image
                        {
                            Source = new System.Windows.Media.Imaging.BitmapImage(imgUri),
                            MaxHeight = 360,
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Left
                        };
                        doc.Blocks.Add(new BlockUIContainer(new Border
                        {
                            CornerRadius = new CornerRadius(8),
                            ClipToBounds = true,
                            Margin = new Thickness(0, 4, 0, 12),
                            Child = imgControl
                        }));
                    }
                    continue;
                }

                string tag = m.Groups[1].Value.ToLowerInvariant();
                string inner = m.Groups[2].Value;

                if (string.IsNullOrEmpty(tag) || tag == "hr")
                {
                    doc.Blocks.Add(new BlockUIContainer(new Border
                    {
                        Height = 1,
                        Background = border,
                        Margin = new Thickness(0, 10, 0, 12)
                    }));
                    continue;
                }

                if (tag.StartsWith("h") && int.TryParse(tag[1..], out int level))
                {
                    double size = level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 14 };
                    var h = new Paragraph
                    {
                        FontSize = size,
                        FontWeight = FontWeights.Bold,
                        Margin = new Thickness(0, level == 1 ? 4 : 14, 0, 8),
                        LineHeight = size + 6
                    };
                    AppendInlines(h.Inlines, inner, accent, codeBg);
                    doc.Blocks.Add(h);
                }
                else if (tag == "pre")
                {
                    string codeText = System.Net.WebUtility.HtmlDecode(Regex.Replace(inner, @"<[^>]+>", string.Empty)).Trim('\r', '\n');
                    var pre = new Paragraph(new Run(codeText))
                    {
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 12.5,
                        Background = codeBg,
                        Padding = new Thickness(12, 10, 12, 10),
                        Margin = new Thickness(0, 4, 0, 12)
                    };
                    doc.Blocks.Add(pre);
                }
                else if (tag == "blockquote")
                {
                    var bq = new Paragraph
                    {
                        Foreground = muted,
                        BorderBrush = accent,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(12, 2, 0, 2),
                        Margin = new Thickness(0, 4, 0, 12),
                        LineHeight = 22
                    };
                    AppendInlines(bq.Inlines, inner, accent, codeBg);
                    doc.Blocks.Add(bq);
                }
                else if (tag == "ul" || tag == "ol")
                {
                    var list = new List
                    {
                        MarkerStyle = tag == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 2, 0, 12),
                        Padding = new Thickness(20, 0, 0, 0)
                    };
                    foreach (Match li in Regex.Matches(inner, @"<li[^>]*>(.*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
                    {
                        var lp = new Paragraph { Margin = new Thickness(0, 0, 0, 4), LineHeight = 21 };
                        AppendInlines(lp.Inlines, li.Groups[1].Value, accent, codeBg);
                        list.ListItems.Add(new ListItem(lp));
                    }
                    if (list.ListItems.Count > 0)
                        doc.Blocks.Add(list);
                }
                else
                {
                    var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10), LineHeight = 22 };
                    AppendInlines(p.Inlines, inner, accent, codeBg);
                    if (p.Inlines.Count > 0)
                        doc.Blocks.Add(p);
                }
            }

            if (lastIndex < cleaned.Length)
                AppendLooseText(cleaned[lastIndex..]);

            return doc;
        }

        private static void AppendInlines(InlineCollection target, string htmlFragment, Brush accent, Brush codeBg)
        {
            if (string.IsNullOrEmpty(htmlFragment))
                return;

            var tokenRegex = new Regex(
                @"<\s*br\s*/?\s*>|<(strong|b|em|i|code|a)(?:\s+[^>]*)?>(.*?)</\1>|<[^>]+>|[^<]+",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match token in tokenRegex.Matches(htmlFragment))
            {
                string raw = token.Value;
                if (Regex.IsMatch(raw, @"^<\s*br\s*/?\s*>$", RegexOptions.IgnoreCase))
                {
                    target.Add(new LineBreak());
                    continue;
                }

                if (token.Groups[1].Success)
                {
                    string tag = token.Groups[1].Value.ToLowerInvariant();
                    string inner = token.Groups[2].Value;

                    if (tag is "strong" or "b")
                    {
                        var bold = new Bold();
                        AppendInlines(bold.Inlines, inner, accent, codeBg);
                        target.Add(bold);
                    }
                    else if (tag is "em" or "i")
                    {
                        var italic = new Italic();
                        AppendInlines(italic.Inlines, inner, accent, codeBg);
                        target.Add(italic);
                    }
                    else if (tag == "code")
                    {
                        string code = System.Net.WebUtility.HtmlDecode(Regex.Replace(inner, @"<[^>]+>", string.Empty));
                        target.Add(new Run($" {code} ")
                        {
                            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                            FontSize = 12.5,
                            Background = codeBg
                        });
                    }
                    else if (tag == "a")
                    {
                        var hrefMatch = Regex.Match(raw, @"href=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                        var link = new Hyperlink { Foreground = accent };
                        if (hrefMatch.Success && Uri.TryCreate(System.Net.WebUtility.HtmlDecode(hrefMatch.Groups[1].Value), UriKind.Absolute, out var uri))
                        {
                            link.NavigateUri = uri;
                            link.RequestNavigate += (_, args) =>
                            {
                                Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
                                args.Handled = true;
                            };
                        }
                        AppendInlines(link.Inlines, inner, accent, codeBg);
                        target.Add(link);
                    }
                    continue;
                }

                if (raw.StartsWith('<'))
                    continue;

                string decoded = System.Net.WebUtility.HtmlDecode(raw);
                if (!string.IsNullOrEmpty(decoded))
                    target.Add(new Run(decoded));
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent, string? name = null) where T : FrameworkElement
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed && (string.IsNullOrEmpty(name) || typed.Name == name))
                    return typed;

                var nested = FindVisualChild<T>(child, name);
                if (nested != null)
                    return nested;
            }
            return null;
        }
    }
}
