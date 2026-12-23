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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SteamPluginManager;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Input;

namespace SteamPluginManager.Views.BigPicture
{
    public partial class BigPictureModsView : UserControl
    {
        private enum BpModProvider
        {
            Thunderstore,
            NexusMods
        }

        private sealed class BpModGameItem
        {
            public string Name { get; init; } = string.Empty;
            public string Identifier { get; init; } = string.Empty;
            public int InstalledAppId { get; init; }
            public string InstalledGamePath { get; init; } = string.Empty;
            public string CoverImageUrl { get; init; } = string.Empty;
            public string SubLabel { get; init; } = "OPEN MODS";
            public ThunderstoreCommunity? Community { get; init; }
            public NexusGame? Nexus { get; init; }
        }

        private sealed class BpModRowItem
        {
            public ThunderstorePackage? Package { get; init; }
            public InstalledModEntry? InstalledEntry { get; init; }
            public NexusMod? NexusMod { get; init; }
            public NexusInstalledModEntry? NexusInstalledEntry { get; init; }
            public bool IsNexus { get; init; }
            public string Name { get; init; } = string.Empty;
            public string FullName { get; init; } = string.Empty;
            public string MetaLine { get; init; } = string.Empty;
            public string Description { get; init; } = string.Empty;
            public string IconUrl { get; init; } = string.Empty;
            public bool IsInstalled { get; init; }
            public string InstalledBadgeText { get; init; } = "Installed";
            public Visibility InstalledBadgeVisibility => IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string ImagesCacheDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager",
            "ThumbnailCache");

        private BpModProvider _activeProvider = BpModProvider.Thunderstore;
        private List<BpModGameItem> _games = new();
        private List<BpModGameItem>? _thunderstoreGamesCache;
        private List<BpModGameItem>? _nexusGamesCache;
        private BpModGameItem? _selectedGame;

        private List<ThunderstorePackage> _packages = new();
        private List<InstalledModEntry> _installedMods = new();
        private List<NexusMod> _nexusMods = new();
        private int _nexusTotalCount;
        private List<NexusInstalledModEntry> _installedNexusMods = new();
        private NexusModFile? _selectedNexusPrimaryFile;

        private List<BpModRowItem> _filteredItems = new();
        private BpModRowItem? _selectedItem;
        private ThunderstoreInstallPlan? _pendingConfirmPlan;
        private ThunderstorePackage? _pendingConfirmPackage;

        private string? _pendingArchivePath;
        private NexusArchiveInstallPlan? _pendingArchivePlan;
        private string _pendingArchiveModName = string.Empty;
        private string _pendingArchiveVersion = string.Empty;
        private string _pendingArchiveModKey = string.Empty;

        private bool _isInstalledTab;
        private int _sortMode; // Thunderstore: 0=DLs, 1=Updated, 2=A-Z | Nexus: 0=DLs, 1=Endorsed, 2=Updated
        private int _currentPage = 1;
        private const int PageSize = 18;
        private bool _isBusy;
        private CancellationTokenSource? _loadCts;
        private CancellationTokenSource? _nexusDetailCts;
        private DispatcherTimer? _nexusSearchDebounceTimer;

        public BigPictureModsView()
        {
            InitializeComponent();
            Loaded += BigPictureModsView_Loaded;
            Unloaded += BigPictureModsView_Unloaded;
        }

        private async void BigPictureModsView_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateProviderHeaderVisuals();
            if (_games.Count == 0)
                await LoadGamesAsync(forceRefresh: false);
        }

        private void BigPictureModsView_Unloaded(object sender, RoutedEventArgs e)
        {
            _loadCts?.Cancel();
            _nexusDetailCts?.Cancel();
            _nexusSearchDebounceTimer?.Stop();
        }

        private bool IsNexusActive => _activeProvider == BpModProvider.NexusMods;

        public TextBox? GetQuickSearchBox() => SearchBox;

        public bool HandleConsoleShortcut(GamepadAction action)
        {
            switch (action)
            {
                case GamepadAction.PrevTab:
                case GamepadAction.NextTab:
                    if (_selectedGame != null)
                    {
                        ModeTabButton_Click(_isInstalledTab ? BrowseTabButton : InstalledTabButton, new RoutedEventArgs());
                        return true;
                    }
                    if (_isBusy)
                        return false;
                    ProviderButton_Click(IsNexusActive ? ThunderstoreProviderButton : NexusProviderButton, new RoutedEventArgs());
                    return true;

                case GamepadAction.PrevTrigger:
                    if (_selectedGame != null && PrevPageButton.IsEnabled)
                    {
                        PrevPageButton_Click(this, new RoutedEventArgs());
                        return true;
                    }
                    return false;

                case GamepadAction.NextTrigger:
                    if (_selectedGame != null && NextPageButton.IsEnabled)
                    {
                        NextPageButton_Click(this, new RoutedEventArgs());
                        return true;
                    }
                    return false;

                case GamepadAction.SecondaryAction:
                    if (_selectedGame != null && SortButton.Visibility == Visibility.Visible)
                    {
                        SortButton_Click(this, new RoutedEventArgs());
                        return true;
                    }
                    if (IsNexusActive && NexusApiKeyButton.Visibility == Visibility.Visible)
                    {
                        NexusApiKeyButton_Click(this, new RoutedEventArgs());
                        return true;
                    }
                    return false;

                case GamepadAction.RightStickClick:
                    if (!_isBusy)
                    {
                        RefreshButton_Click(this, new RoutedEventArgs());
                        return true;
                    }
                    return false;

                default:
                    return false;
            }
        }

        private void UpdateProviderHeaderVisuals()
        {
            bool isNexus = IsNexusActive;
            ThunderstoreProviderButton.Tag = isNexus ? null : "Selected";
            NexusProviderButton.Tag = isNexus ? "Selected" : null;

            bool hasApiKey = !string.IsNullOrWhiteSpace(NexusModsService.GetSavedApiKey());
            NexusApiKeyButton.Content = hasApiKey ? "API Key: Set" : "API Key";
            NexusApiKeyButton.Visibility = isNexus ? Visibility.Visible : Visibility.Collapsed;
            NexusInstallArchiveHeaderButton.Visibility = isNexus && _selectedGame != null ? Visibility.Visible : Visibility.Collapsed;

            if (!isNexus)
                NexusApiKeyInlineCard.Visibility = Visibility.Collapsed;

            if (_selectedGame == null)
            {
                SubtitleText.Text = isNexus
                    ? "Select an installed Steam game to browse NexusMods and install archives."
                    : "Select an installed Steam game to browse and install Thunderstore mods.";
            }
            else
            {
                SubtitleText.Text = isNexus
                    ? $"NexusMods catalog for {_selectedGame.Name}"
                    : $"Thunderstore mod catalog for {_selectedGame.Name}";
            }

            UpdateSortButtonLabel();
        }

        private void UpdateSortButtonLabel()
        {
            if (IsNexusActive)
            {
                SortButton.Content = _sortMode switch
                {
                    1 => "Sort: Most Endorsed",
                    2 => "Sort: Recently Updated",
                    _ => "Sort: Most Downloaded"
                };
            }
            else
            {
                SortButton.Content = _sortMode switch
                {
                    1 => "Sort: Recently Updated",
                    2 => "Sort: Name A-Z",
                    _ => "Sort: Most Downloaded"
                };
            }
        }

        private async void ProviderButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
                return;

            BpModProvider target = ReferenceEquals(sender, NexusProviderButton)
                ? BpModProvider.NexusMods
                : BpModProvider.Thunderstore;

            if (target == _activeProvider)
                return;

            _activeProvider = target;
            _loadCts?.Cancel();
            _nexusDetailCts?.Cancel();
            _nexusSearchDebounceTimer?.Stop();

            _selectedGame = null;
            _selectedItem = null;
            _pendingConfirmPlan = null;
            _pendingConfirmPackage = null;
            _pendingArchivePath = null;
            _pendingArchivePlan = null;
            _isInstalledTab = false;
            _sortMode = 0;
            _currentPage = 1;
            BrowseTabButton.Tag = "Selected";
            InstalledTabButton.Tag = null;
            SearchBox.Text = string.Empty;

            ActiveGameChip.Visibility = Visibility.Collapsed;
            SwitchGameButton.Visibility = Visibility.Collapsed;
            BrowseTabButton.Visibility = Visibility.Collapsed;
            InstalledTabButton.Visibility = Visibility.Collapsed;
            SortButton.Visibility = Visibility.Collapsed;
            ModsBrowserStage.Visibility = Visibility.Collapsed;
            GamePickerStage.Visibility = Visibility.Visible;
            NexusArchiveConfirmCard.Visibility = Visibility.Collapsed;
            DepConfirmInlineCard.Visibility = Visibility.Collapsed;
            ModInstallInlinePanel.Visibility = Visibility.Collapsed;

            UpdateProviderHeaderVisuals();
            await LoadGamesAsync(forceRefresh: false);
        }

        private async Task LoadGamesAsync(bool forceRefresh)
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            BpModProvider provider = _activeProvider;
            if (!forceRefresh)
            {
                var cached = provider == BpModProvider.NexusMods ? _nexusGamesCache : _thunderstoreGamesCache;
                if (cached != null)
                {
                    _games = cached;
                    ApplyGamesFilter();
                    return;
                }
            }

            GamesLoadingText.Text = provider == BpModProvider.NexusMods
                ? "Scanning installed Steam games on NexusMods..."
                : "Scanning installed Steam games for Thunderstore communities...";
            GamesLoadingPanel.Visibility = Visibility.Visible;
            GamesEmptyText.Visibility = Visibility.Collapsed;
            GamesGridItems.ItemsSource = null;

            try
            {
                var installedMap = await SteamHelper.GetInstalledGamesMapAsync(forceRefresh);
                if (ct.IsCancellationRequested || provider != _activeProvider)
                    return;

                var byPath = new Dictionary<string, (int AppId, string Name, bool HasManifest)>(StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in installedMap)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Value))
                        continue;

                    string normPath = kvp.Value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string folderName = Path.GetFileName(normPath);
                    string? acfName = ModsView.TryReadSteamAppManifestName(kvp.Key, kvp.Value);
                    bool hasManifest = !string.IsNullOrWhiteSpace(acfName);
                    string resolved = hasManifest ? acfName! : folderName;
                    if (string.IsNullOrWhiteSpace(resolved))
                        continue;

                    if (!byPath.TryGetValue(normPath, out var existing) || (!existing.HasManifest && hasManifest))
                        byPath[normPath] = (kvp.Key, resolved, hasManifest);
                }

                var gameEntries = byPath.ToDictionary(k => k.Value.AppId, k => (k.Value.Name, Path: k.Key));
                var matched = new List<BpModGameItem>();

                if (provider == BpModProvider.NexusMods)
                {
                    var nexusGames = await NexusModsService.FindGamesForInstalledAsync(gameEntries, ct);
                    if (ct.IsCancellationRequested || provider != _activeProvider)
                        return;

                    string cacheDir = ImagesCacheDirectory;
                    foreach (var g in nexusGames)
                    {
                        string cover = g.InstalledAppId > 0
                            ? (SharedHttpClient.TryGetCachedPortraitUri(g.InstalledAppId, cacheDir)
                               ?? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{g.InstalledAppId}/library_600x900_2x.jpg")
                            : string.Empty;

                        matched.Add(new BpModGameItem
                        {
                            Name = g.Name,
                            Identifier = g.DomainName,
                            InstalledAppId = g.InstalledAppId,
                            InstalledGamePath = g.InstalledGamePath,
                            CoverImageUrl = cover,
                            SubLabel = $"{g.ModCount:N0} MODS",
                            Nexus = g
                        });
                    }

                    _nexusGamesCache = matched.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    _games = _nexusGamesCache;
                }
                else
                {
                    var byNormName = new Dictionary<string, (int AppId, string Path)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kvp in gameEntries)
                    {
                        string normFolder = ModsView.NormalizeName(Path.GetFileName(kvp.Value.Path));
                        if (!string.IsNullOrWhiteSpace(normFolder) && !byNormName.ContainsKey(normFolder))
                            byNormName[normFolder] = (kvp.Key, kvp.Value.Path);

                        string normTitle = ModsView.NormalizeName(kvp.Value.Name);
                        if (!string.IsNullOrWhiteSpace(normTitle) && !byNormName.ContainsKey(normTitle))
                            byNormName[normTitle] = (kvp.Key, kvp.Value.Path);
                    }

                    var allCommunities = await ThunderstoreService.GetCommunitiesAsync(forceRefresh);
                    if (ct.IsCancellationRequested || provider != _activeProvider)
                        return;

                    foreach (var c in allCommunities)
                    {
                        if (byNormName.TryGetValue(ModsView.NormalizeName(c.Name), out var info)
                            || byNormName.TryGetValue(ModsView.NormalizeName(c.Identifier), out info))
                        {
                            c.InstalledAppId = info.AppId;
                            c.InstalledGamePath = info.Path;
                            matched.Add(new BpModGameItem
                            {
                                Name = c.Name,
                                Identifier = c.Identifier,
                                InstalledAppId = info.AppId,
                                InstalledGamePath = info.Path,
                                CoverImageUrl = c.CoverImageUrl,
                                SubLabel = "OPEN MODS",
                                Community = c
                            });
                        }
                    }

                    _thunderstoreGamesCache = matched.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    _games = _thunderstoreGamesCache;
                }

                ApplyGamesFilter();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (provider == _activeProvider)
                {
                    GamesEmptyText.Text = $"Could not load installed games: {ex.Message}";
                    GamesEmptyText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                GamesLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyGamesFilter()
        {
            string query = SearchBox.Text?.Trim() ?? string.Empty;
            var list = string.IsNullOrWhiteSpace(query)
                ? _games
                : _games.Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            GamesGridItems.ItemsSource = list;
            GamesEmptyText.Text = _games.Count == 0
                ? (IsNexusActive
                    ? "No installed Steam games matched a NexusMods catalog."
                    : "No installed Steam games matched a Thunderstore community.")
                : "No games match your search.";
            GamesEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void GameCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BpModGameItem game)
                _ = OpenGameAsync(game, forceRefresh: false);
        }

        private async Task OpenGameAsync(BpModGameItem game, bool forceRefresh)
        {
            _selectedGame = game;
            _currentPage = 1;
            _selectedItem = null;
            _pendingConfirmPlan = null;
            _pendingConfirmPackage = null;
            _pendingArchivePath = null;
            _pendingArchivePlan = null;
            _nexusDetailCts?.Cancel();

            ActiveGameChip.Visibility = Visibility.Visible;
            ActiveGameNameText.Text = game.Name;
            SwitchGameButton.Visibility = Visibility.Visible;
            BrowseTabButton.Visibility = Visibility.Visible;
            InstalledTabButton.Visibility = Visibility.Visible;
            SortButton.Visibility = Visibility.Visible;
            UpdateProviderHeaderVisuals();

            GamePickerStage.Visibility = Visibility.Collapsed;
            ModsBrowserStage.Visibility = Visibility.Visible;
            InspectorScrollViewer.Visibility = Visibility.Collapsed;
            InspectorEmptyText.Visibility = Visibility.Visible;
            DepConfirmInlineCard.Visibility = Visibility.Collapsed;
            NexusArchiveConfirmCard.Visibility = Visibility.Collapsed;
            ModInstallInlinePanel.Visibility = Visibility.Collapsed;

            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            ReloadInstalledMods();

            if (game.Nexus != null)
            {
                if (_isInstalledTab)
                {
                    RenderNexusInstalledModsPage();
                }
                else
                {
                    await LoadNexusModsPageAsync(ct);
                }
                return;
            }

            if (game.Community == null)
                return;

            ModsLoadingText.Text = "Loading Thunderstore packages...";
            ModsLoadingPanel.Visibility = Visibility.Visible;
            ModsEmptyText.Visibility = Visibility.Collapsed;
            ModsGridItems.ItemsSource = null;

            try
            {
                _packages = await ThunderstoreService.GetPackagesAsync(game.Community.Identifier, forceRefresh, ct);
                ReloadInstalledMods();
                ApplyThunderstoreFilterAndPage();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                ModsEmptyText.Text = $"Could not load Thunderstore mods: {ex.Message}";
                ModsEmptyText.Visibility = Visibility.Visible;
            }
            finally
            {
                ModsLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private async Task LoadNexusModsPageAsync(CancellationToken ct)
        {
            if (_selectedGame?.Nexus == null)
                return;

            ModsLoadingText.Text = "Loading NexusMods catalog...";
            ModsLoadingPanel.Visibility = Visibility.Visible;
            ModsEmptyText.Visibility = Visibility.Collapsed;
            ModsGridItems.ItemsSource = null;

            try
            {
                string sortKey = _sortMode switch
                {
                    1 => "endorsements",
                    2 => "updated",
                    _ => "downloads"
                };

                int offset = (_currentPage - 1) * PageSize;
                string search = SearchBox.Text?.Trim() ?? string.Empty;
                var (total, mods) = await NexusModsService.GetModsAsync(
                    _selectedGame.Identifier,
                    search,
                    sortKey,
                    offset,
                    PageSize,
                    ct);

                if (ct.IsCancellationRequested || !IsNexusActive || _selectedGame == null)
                    return;

                _nexusTotalCount = total;
                _nexusMods = mods;

                if (!_isInstalledTab)
                    RenderNexusBrowsePage();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_isInstalledTab)
                {
                    ModsEmptyText.Text = $"Could not load NexusMods catalog: {ex.Message}";
                    ModsEmptyText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                ModsLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private NexusInstalledModEntry? FindInstalledNexusMatch(NexusMod mod)
        {
            string prefix = $"nexus:{mod.ModId}:";
            var byId = _installedNexusMods.FirstOrDefault(m =>
                !string.IsNullOrWhiteSpace(m.ModKey)
                && m.ModKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (byId != null)
                return byId;

            string normModName = ModsView.NormalizeName(mod.Name);
            if (string.IsNullOrWhiteSpace(normModName))
                return null;

            return _installedNexusMods.FirstOrDefault(m =>
                string.Equals(ModsView.NormalizeName(m.Name), normModName, StringComparison.Ordinal));
        }

        private void RenderNexusBrowsePage()
        {
            var rows = _nexusMods.Select(mod =>
            {
                var inst = FindInstalledNexusMatch(mod);
                string author = !string.IsNullOrWhiteSpace(mod.Author) ? mod.Author : mod.Uploader;
                if (string.IsNullOrWhiteSpace(author)) author = "Nexus Author";

                string desc = StripBbCode(string.IsNullOrWhiteSpace(mod.Summary) ? mod.Description : mod.Summary);
                if (string.IsNullOrWhiteSpace(desc)) desc = "No description provided.";

                return new BpModRowItem
                {
                    NexusMod = mod,
                    NexusInstalledEntry = inst,
                    IsNexus = true,
                    Name = mod.Name,
                    FullName = $"nexus:{mod.ModId}",
                    MetaLine = $"{author}  ·  v{(string.IsNullOrWhiteSpace(mod.Version) ? "1.0" : mod.Version)}  ·  {mod.FormattedDownloads} DLs  ·  {mod.FormattedSize}",
                    Description = desc,
                    IconUrl = mod.PictureUrl,
                    IsInstalled = inst != null,
                    InstalledBadgeText = "Installed"
                };
            }).ToList();

            _filteredItems = rows;
            int totalPages = Math.Max(1, (int)Math.Ceiling(_nexusTotalCount / (double)PageSize));
            _currentPage = Math.Clamp(_currentPage, 1, totalPages);

            ModsGridItems.ItemsSource = rows;
            ModsEmptyText.Text = "No mods matched your search on NexusMods.";
            ModsEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PageSummaryText.Text = $"Showing {rows.Count} of {_nexusTotalCount:N0} mods";
            PageNumberText.Text = $"{_currentPage} / {totalPages}";
            PrevPageButton.IsEnabled = _currentPage > 1;
            NextPageButton.IsEnabled = _currentPage < totalPages;
        }

        private void RenderNexusInstalledModsPage()
        {
            string q = SearchBox.Text?.Trim() ?? string.Empty;
            var modById = _nexusMods.ToDictionary(m => m.ModId);

            IEnumerable<BpModRowItem> source = _installedNexusMods.Select(entry =>
            {
                NexusMod? matchedMod = null;
                if (TryParseNexusModId(entry.ModKey, out int mid))
                    modById.TryGetValue(mid, out matchedMod);

                return new BpModRowItem
                {
                    NexusMod = matchedMod,
                    NexusInstalledEntry = entry,
                    IsNexus = true,
                    Name = entry.Name,
                    FullName = entry.ModKey,
                    MetaLine = $"v{entry.Version}  ·  {entry.Files.Count} file(s) tracked",
                    Description = matchedMod != null
                        ? StripBbCode(string.IsNullOrWhiteSpace(matchedMod.Summary) ? matchedMod.Description : matchedMod.Summary)
                        : "Installed via NexusMods archive or API Key.",
                    IconUrl = matchedMod?.PictureUrl ?? string.Empty,
                    IsInstalled = true,
                    InstalledBadgeText = "Installed"
                };
            });

            if (!string.IsNullOrWhiteSpace(q))
                source = source.Where(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase));

            _filteredItems = source.ToList();
            int totalPages = Math.Max(1, (int)Math.Ceiling(_filteredItems.Count / (double)PageSize));
            _currentPage = Math.Clamp(_currentPage, 1, totalPages);
            var pageItems = _filteredItems.Skip((_currentPage - 1) * PageSize).Take(PageSize).ToList();

            ModsGridItems.ItemsSource = pageItems;
            ModsEmptyText.Text = "No NexusMods packages installed for this game yet.";
            ModsEmptyText.Visibility = pageItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PageSummaryText.Text = $"Showing {pageItems.Count} of {_filteredItems.Count} installed mods";
            PageNumberText.Text = $"{_currentPage} / {totalPages}";
            PrevPageButton.IsEnabled = _currentPage > 1;
            NextPageButton.IsEnabled = _currentPage < totalPages;
        }

        private static bool TryParseNexusModId(string? modKey, out int modId)
        {
            modId = 0;
            if (string.IsNullOrWhiteSpace(modKey) || !modKey.StartsWith("nexus:", StringComparison.OrdinalIgnoreCase))
                return false;

            string[] parts = modKey.Split(':');
            return parts.Length >= 2 && int.TryParse(parts[1], out modId) && modId > 0;
        }

        private void ReloadInstalledMods()
        {
            string? installDir = _selectedGame?.InstalledGamePath;
            if (IsNexusActive)
            {
                _installedNexusMods = !string.IsNullOrWhiteSpace(installDir)
                    ? NexusModsService.LoadInstalledMods(installDir)
                    : new List<NexusInstalledModEntry>();
                InstalledTabButton.Content = $"Installed ({_installedNexusMods.Count})";
            }
            else
            {
                _installedMods = !string.IsNullOrWhiteSpace(installDir)
                    ? ThunderstoreService.LoadInstalledMods(installDir)
                    : new List<InstalledModEntry>();
                InstalledTabButton.Content = $"Installed ({_installedMods.Count})";
            }
        }

        private void ApplyModsFilterAndPage()
        {
            if (_selectedGame == null)
                return;

            if (IsNexusActive)
            {
                if (_isInstalledTab)
                    RenderNexusInstalledModsPage();
                else
                    RenderNexusBrowsePage();
                return;
            }

            ApplyThunderstoreFilterAndPage();
        }

        private void ApplyThunderstoreFilterAndPage()
        {
            if (_selectedGame == null)
                return;

            string q = SearchBox.Text?.Trim() ?? string.Empty;
            var installedByFull = _installedMods.ToDictionary(m => m.FullName, StringComparer.OrdinalIgnoreCase);

            IEnumerable<BpModRowItem> source;
            if (_isInstalledTab)
            {
                var pkgByFull = _packages.ToDictionary(p => p.FullName, StringComparer.OrdinalIgnoreCase);
                source = _installedMods.Select(m =>
                {
                    pkgByFull.TryGetValue(m.FullName, out var pkg);
                    return new BpModRowItem
                    {
                        Package = pkg,
                        InstalledEntry = m,
                        Name = m.Name,
                        FullName = m.FullName,
                        MetaLine = $"v{m.Version}  ·  {(m.IsEnabled ? "Enabled" : "Disabled")}",
                        Description = pkg?.Description ?? "Installed locally via Thunderstore",
                        IconUrl = pkg?.IconUrl ?? string.Empty,
                        IsInstalled = true,
                        InstalledBadgeText = m.IsEnabled ? "Enabled" : "Disabled"
                    };
                });
            }
            else
            {
                IEnumerable<ThunderstorePackage> sorted = _sortMode switch
                {
                    1 => _packages.OrderByDescending(p => p.Latest?.DateCreated ?? DateTime.MinValue),
                    2 => _packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
                    _ => _packages.OrderByDescending(p => p.TotalDownloads)
                };

                source = sorted.Select(p =>
                {
                    bool isInst = installedByFull.TryGetValue(p.FullName, out var entry);
                    return new BpModRowItem
                    {
                        Package = p,
                        InstalledEntry = entry,
                        Name = p.Name,
                        FullName = p.FullName,
                        MetaLine = $"{p.Owner}  ·  v{p.LatestVersion}  ·  {p.FormattedDownloads} DLs  ·  {p.FormattedSize}",
                        Description = string.IsNullOrWhiteSpace(p.Description) ? "No description provided." : p.Description,
                        IconUrl = p.IconUrl,
                        IsInstalled = isInst,
                        InstalledBadgeText = isInst && entry != null ? (entry.IsEnabled ? "Installed" : "Disabled") : "Installed"
                    };
                });
            }

            if (!string.IsNullOrWhiteSpace(q))
                source = source.Where(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Description.Contains(q, StringComparison.OrdinalIgnoreCase));

            _filteredItems = source.ToList();
            int totalPages = Math.Max(1, (int)Math.Ceiling(_filteredItems.Count / (double)PageSize));
            _currentPage = Math.Clamp(_currentPage, 1, totalPages);

            var pageItems = _filteredItems.Skip((_currentPage - 1) * PageSize).Take(PageSize).ToList();
            ModsGridItems.ItemsSource = pageItems;
            ModsEmptyText.Text = "No mods match your current filter.";
            ModsEmptyText.Visibility = pageItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PageSummaryText.Text = $"Showing {pageItems.Count} of {_filteredItems.Count} mods";
            PageNumberText.Text = $"{_currentPage} / {totalPages}";
            PrevPageButton.IsEnabled = _currentPage > 1;
            NextPageButton.IsEnabled = _currentPage < totalPages;
        }

        private void SwitchGameButton_Click(object sender, RoutedEventArgs e)
        {
            _selectedGame = null;
            _selectedItem = null;
            _pendingArchivePath = null;
            _pendingArchivePlan = null;
            _nexusDetailCts?.Cancel();

            ActiveGameChip.Visibility = Visibility.Collapsed;
            SwitchGameButton.Visibility = Visibility.Collapsed;
            BrowseTabButton.Visibility = Visibility.Collapsed;
            InstalledTabButton.Visibility = Visibility.Collapsed;
            SortButton.Visibility = Visibility.Collapsed;
            NexusArchiveConfirmCard.Visibility = Visibility.Collapsed;
            ModsBrowserStage.Visibility = Visibility.Collapsed;
            GamePickerStage.Visibility = Visibility.Visible;
            UpdateProviderHeaderVisuals();
            ApplyGamesFilter();
        }

        private void ModeTabButton_Click(object sender, RoutedEventArgs e)
        {
            _isInstalledTab = ReferenceEquals(sender, InstalledTabButton);
            BrowseTabButton.Tag = _isInstalledTab ? null : "Selected";
            InstalledTabButton.Tag = _isInstalledTab ? "Selected" : null;
            _currentPage = 1;

            if (IsNexusActive && !_isInstalledTab && _selectedGame != null && _nexusMods.Count == 0)
            {
                _loadCts?.Cancel();
                _loadCts = new CancellationTokenSource();
                _ = LoadNexusModsPageAsync(_loadCts.Token);
                return;
            }

            ApplyModsFilterAndPage();
        }

        private void SortButton_Click(object sender, RoutedEventArgs e)
        {
            _sortMode = (_sortMode + 1) % 3;
            UpdateSortButtonLabel();
            _currentPage = 1;

            if (IsNexusActive && !_isInstalledTab && _selectedGame != null)
            {
                _loadCts?.Cancel();
                _loadCts = new CancellationTokenSource();
                _ = LoadNexusModsPageAsync(_loadCts.Token);
                return;
            }

            ApplyModsFilterAndPage();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            _currentPage = 1;

            if (_selectedGame == null)
            {
                ApplyGamesFilter();
                return;
            }

            if (IsNexusActive && !_isInstalledTab)
            {
                if (_nexusSearchDebounceTimer == null)
                {
                    _nexusSearchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                    _nexusSearchDebounceTimer.Tick += (_, _) =>
                    {
                        _nexusSearchDebounceTimer?.Stop();
                        if (_selectedGame != null && IsNexusActive && !_isInstalledTab)
                        {
                            _loadCts?.Cancel();
                            _loadCts = new CancellationTokenSource();
                            _ = LoadNexusModsPageAsync(_loadCts.Token);
                        }
                    };
                }
                _nexusSearchDebounceTimer.Stop();
                _nexusSearchDebounceTimer.Start();
                return;
            }

            ApplyModsFilterAndPage();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGame == null)
                _ = LoadGamesAsync(forceRefresh: true);
            else
                _ = OpenGameAsync(_selectedGame, forceRefresh: true);
        }

        private void PrevPageButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPage <= 1)
                return;

            _currentPage--;
            if (IsNexusActive && !_isInstalledTab && _selectedGame != null)
            {
                _loadCts?.Cancel();
                _loadCts = new CancellationTokenSource();
                _ = LoadNexusModsPageAsync(_loadCts.Token);
            }
            else
            {
                ApplyModsFilterAndPage();
            }
            ModsScrollViewer.ScrollToTop();
        }

        private void NextPageButton_Click(object sender, RoutedEventArgs e)
        {
            int totalCount = IsNexusActive && !_isInstalledTab ? _nexusTotalCount : _filteredItems.Count;
            int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)PageSize));
            if (_currentPage >= totalPages)
                return;

            _currentPage++;
            if (IsNexusActive && !_isInstalledTab && _selectedGame != null)
            {
                _loadCts?.Cancel();
                _loadCts = new CancellationTokenSource();
                _ = LoadNexusModsPageAsync(_loadCts.Token);
            }
            else
            {
                ApplyModsFilterAndPage();
            }
            ModsScrollViewer.ScrollToTop();
        }

        private void ModCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BpModRowItem item)
                ShowInspector(item);
        }

        private void ShowInspector(BpModRowItem item)
        {
            _selectedItem = item;
            _pendingConfirmPlan = null;
            _pendingConfirmPackage = null;
            _pendingArchivePath = null;
            _pendingArchivePlan = null;
            _selectedNexusPrimaryFile = null;
            _nexusDetailCts?.Cancel();

            DepConfirmInlineCard.Visibility = Visibility.Collapsed;
            NexusArchiveConfirmCard.Visibility = Visibility.Collapsed;

            InspectorEmptyText.Visibility = Visibility.Collapsed;
            InspectorScrollViewer.Visibility = Visibility.Visible;

            InspectorTitleText.Text = item.Name;
            InspectorMetaText.Text = item.MetaLine;
            InspectorDescriptionText.Text = item.Description;

            if (!string.IsNullOrWhiteSpace(item.IconUrl) && Uri.TryCreate(item.IconUrl, UriKind.Absolute, out var iconUri))
            {
                try { InspectorIconImage.Source = new System.Windows.Media.Imaging.BitmapImage(iconUri); }
                catch { InspectorIconImage.Source = null; }
            }
            else
            {
                InspectorIconImage.Source = null;
            }

            InspectorDepsPanel.Children.Clear();

            if (item.IsNexus)
            {
                InspectorDepsHeaderText.Text = "NEXUS REQUIREMENTS";
                InspectorDepsSection.Visibility = Visibility.Collapsed;

                bool hasApiKey = !string.IsNullOrWhiteSpace(NexusModsService.GetSavedApiKey());
                if (item.NexusMod != null)
                {
                    PrimaryInstallButton.Visibility = Visibility.Visible;
                    PrimaryInstallButton.Content = hasApiKey
                        ? "DIRECT INSTALL (API KEY)"
                        : "INSTALL ARCHIVE (.ZIP / .7Z / .RAR)";
                    NexusSecondaryActionsPanel.Visibility = Visibility.Visible;
                    NexusArchiveActionButton.Visibility = hasApiKey ? Visibility.Visible : Visibility.Collapsed;
                    NexusOpenWebButton.Visibility = Visibility.Visible;

                    _nexusDetailCts = new CancellationTokenSource();
                    _ = LoadNexusInspectorDetailsAsync(item.NexusMod, _nexusDetailCts.Token);
                }
                else
                {
                    PrimaryInstallButton.Visibility = Visibility.Collapsed;
                    NexusSecondaryActionsPanel.Visibility = Visibility.Collapsed;
                }

                if (item.IsInstalled && item.NexusInstalledEntry != null)
                {
                    InstalledActionsPanel.Visibility = Visibility.Visible;
                    ToggleEnableButton.Visibility = Visibility.Collapsed;
                    UninstallModButton.Visibility = Visibility.Visible;
                }
                else
                {
                    InstalledActionsPanel.Visibility = Visibility.Collapsed;
                }
                return;
            }

            // Thunderstore Inspector
            InspectorDepsHeaderText.Text = "REQUIRED DEPENDENCIES";
            NexusSecondaryActionsPanel.Visibility = Visibility.Collapsed;

            var deps = item.Package?.Latest?.Dependencies;
            if (deps != null && deps.Count > 0)
            {
                InspectorDepsSection.Visibility = Visibility.Visible;
                foreach (string dep in deps)
                {
                    var (fullName, minVer) = ThunderstoreService.ParseDependency(dep);
                    var installedDep = ThunderstoreService.FindInstalledMod(_installedMods, fullName, fullName);
                    bool satisfied = installedDep != null && ThunderstoreService.MeetsMinimumVersion(installedDep.Version, minVer);
                    string stateLabel = installedDep == null
                        ? "Missing"
                        : (satisfied ? $"v{installedDep.Version}" : $"v{installedDep.Version} < {minVer}");

                    AddInspectorBadgeRow(
                        string.IsNullOrWhiteSpace(minVer) ? fullName : $"{fullName} (>= {minVer})",
                        stateLabel,
                        satisfied);
                }
            }
            else
            {
                InspectorDepsSection.Visibility = Visibility.Collapsed;
            }

            if (item.IsInstalled && item.InstalledEntry != null)
            {
                PrimaryInstallButton.Visibility = item.Package != null ? Visibility.Visible : Visibility.Collapsed;
                PrimaryInstallButton.Content = item.Package != null ? $"REINSTALL / UPDATE (v{item.Package.LatestVersion})" : "INSTALLED";
                InstalledActionsPanel.Visibility = Visibility.Visible;
                ToggleEnableButton.Visibility = Visibility.Visible;
                ToggleEnableButton.Content = item.InstalledEntry.IsEnabled ? "Disable" : "Enable";
                UninstallModButton.Visibility = Visibility.Visible;
            }
            else
            {
                PrimaryInstallButton.Visibility = Visibility.Visible;
                PrimaryInstallButton.Content = "INSTALL MOD";
                InstalledActionsPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void AddInspectorBadgeRow(string leftText, string rightText, bool isPositive)
        {
            var row = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x12, 0x15, 0x1C)),
                BorderBrush = new SolidColorBrush(isPositive ? Color.FromArgb(0x44, 0x10, 0xB9, 0x81) : Color.FromArgb(0x44, 0xF5, 0x9E, 0x0B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var grid = new Grid();
            grid.Children.Add(new TextBlock
            {
                Text = leftText,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 96, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            grid.Children.Add(new TextBlock
            {
                Text = rightText,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(isPositive ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0xFB, 0xBF, 0x24)),
                HorizontalAlignment = HorizontalAlignment.Right,
                MaxWidth = 92,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            row.Child = grid;
            InspectorDepsPanel.Children.Add(row);
        }

        private async Task LoadNexusInspectorDetailsAsync(NexusMod mod, CancellationToken ct)
        {
            try
            {
                var (files, reqs, description) = await NexusModsService.GetModWebDetailsAsync(mod.DomainName, mod.GameId, mod.ModId, ct);
                if (ct.IsCancellationRequested || _selectedItem?.NexusMod != mod)
                    return;

                _selectedNexusPrimaryFile = files.FirstOrDefault(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                    ?? files.FirstOrDefault();

                if (!string.IsNullOrWhiteSpace(description) && string.IsNullOrWhiteSpace(mod.Summary))
                {
                    string clean = StripBbCode(description);
                    if (!string.IsNullOrWhiteSpace(clean))
                        InspectorDescriptionText.Text = clean.Length > 800 ? clean[..800] + "..." : clean;
                }

                InspectorDepsPanel.Children.Clear();
                if (reqs.Count > 0)
                {
                    InspectorDepsSection.Visibility = Visibility.Visible;
                    foreach (var req in reqs)
                    {
                        string rightLabel = !string.IsNullOrWhiteSpace(req.Notes) ? req.Notes : "Required";
                        AddInspectorBadgeRow(req.ModName, rightLabel, isPositive: false);
                    }
                }
                else
                {
                    InspectorDepsSection.Visibility = Visibility.Collapsed;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private static string StripBbCode(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return string.Empty;

            string stripped = Regex.Replace(input, @"\[/?[^\]]+\]", " ");
            stripped = Regex.Replace(stripped, @"[ \t]+", " ");
            return stripped.Trim();
        }

        private async void PrimaryInstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _selectedGame == null || string.IsNullOrWhiteSpace(_selectedGame.InstalledGamePath) || _selectedItem == null)
                return;

            if (_selectedItem.IsNexus)
            {
                if (_selectedItem.NexusMod == null)
                    return;

                if (!string.IsNullOrWhiteSpace(NexusModsService.GetSavedApiKey()))
                    await ExecuteNexusDirectInstallAsync(_selectedItem.NexusMod);
                else
                    NexusInstallArchiveButton_Click(sender, e);
                return;
            }

            if (_selectedItem.Package == null)
                return;

            var pkg = _selectedItem.Package;
            var plan = ThunderstoreService.ResolveInstallPlan(pkg, _packages, _installedMods);
            var requiredDeps = plan.Steps.Where(s => s.IsDependency).ToList();

            if (requiredDeps.Count > 0)
            {
                _pendingConfirmPlan = plan;
                _pendingConfirmPackage = pkg;
                string depList = string.Join("\n", requiredDeps.Select(d => $"• {d.Package.FullName} v{d.Version.VersionNumber}"));
                DepConfirmTitleText.Text = $"Install {requiredDeps.Count} Required Mod(s) First?";
                DepConfirmBodyText.Text = $"{pkg.Name} requires the following mods before installing:\n\n{depList}";
                ConfirmDepsInstallButton.Content = $"Install Required + Mod ({plan.Steps.Count})";
                DepConfirmInlineCard.Visibility = Visibility.Visible;
                return;
            }

            await ExecuteInstallInlineAsync(pkg, plan);
        }

        private async void ConfirmDepsInstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pendingConfirmPackage == null || _pendingConfirmPlan == null)
                return;

            var pkg = _pendingConfirmPackage;
            var plan = _pendingConfirmPlan;
            _pendingConfirmPackage = null;
            _pendingConfirmPlan = null;
            DepConfirmInlineCard.Visibility = Visibility.Collapsed;
            await ExecuteInstallInlineAsync(pkg, plan);
        }

        private void CancelDepsInstallButton_Click(object sender, RoutedEventArgs e)
        {
            _pendingConfirmPackage = null;
            _pendingConfirmPlan = null;
            DepConfirmInlineCard.Visibility = Visibility.Collapsed;
        }

        private void SetNexusControlsBusy(bool busy)
        {
            _isBusy = busy;
            PrimaryInstallButton.IsEnabled = !busy;
            NexusArchiveActionButton.IsEnabled = !busy;
            NexusOpenWebButton.IsEnabled = !busy;
            NexusInstallArchiveHeaderButton.IsEnabled = !busy;
            ToggleEnableButton.IsEnabled = !busy;
            UninstallModButton.IsEnabled = !busy;
            ConfirmNexusArchiveButton.IsEnabled = !busy;
        }

        private async Task ExecuteNexusDirectInstallAsync(NexusMod mod)
        {
            string? installDir = _selectedGame?.InstalledGamePath;
            string apiKey = NexusModsService.GetSavedApiKey();
            if (string.IsNullOrWhiteSpace(installDir) || string.IsNullOrWhiteSpace(apiKey))
                return;

            SetNexusControlsBusy(true);
            ModInstallInlinePanel.Visibility = Visibility.Visible;
            ModInstallProgressBar.IsIndeterminate = true;
            ModInstallPercentText.Text = "...";
            ModInstallStatusText.Text = $"Fetching files for {mod.Name}...";
            ModInstallDetailText.Visibility = Visibility.Collapsed;

            try
            {
                var file = _selectedNexusPrimaryFile;
                if (file == null || file.FileId <= 0)
                {
                    var files = await NexusModsService.GetModFilesAsync(mod.DomainName, mod.ModId, apiKey);
                    file = files.FirstOrDefault(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault();
                }

                if (file == null || file.FileId <= 0)
                    throw new InvalidOperationException("No downloadable mod file found on NexusMods.");

                ModInstallStatusText.Text = $"Requesting download link for {file.Name}...";
                string directUrl = await NexusModsService.GetDirectDownloadUrlAsync(mod.DomainName, mod.ModId, file.FileId, apiKey);

                ModInstallStatusText.Text = $"Downloading & installing {file.Name}...";
                ModInstallDetailText.Text = "Extracting into game directory";
                ModInstallDetailText.Visibility = Visibility.Visible;

                int count = await NexusModsService.DownloadAndInstallFileAsync(
                    directUrl,
                    installDir,
                    mod.Name,
                    file.Version,
                    $"nexus:{mod.ModId}:{file.FileId}");

                ModInstallProgressBar.IsIndeterminate = false;
                ModInstallProgressBar.Value = 100;
                ModInstallPercentText.Text = "100%";
                ModInstallStatusText.Text = $"Installed {mod.Name} ({count} file(s)).";
                ModInstallDetailText.Visibility = Visibility.Collapsed;

                ReloadInstalledMods();
                ApplyModsFilterAndPage();
                var updated = _filteredItems.FirstOrDefault(i => i.NexusMod?.ModId == mod.ModId);
                if (updated != null)
                    ShowInspector(updated);

                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"{mod.Name} installed");
            }
            catch (Exception ex)
            {
                ModInstallProgressBar.IsIndeterminate = false;
                ModInstallProgressBar.Value = 0;
                ModInstallPercentText.Text = string.Empty;
                ModInstallStatusText.Text = "Direct install failed";
                ModInstallDetailText.Text = ex.Message;
                ModInstallDetailText.Visibility = Visibility.Visible;
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("NexusMods install failed");
            }
            finally
            {
                SetNexusControlsBusy(false);
            }
        }

        private async void NexusInstallArchiveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _selectedGame == null || string.IsNullOrWhiteSpace(_selectedGame.InstalledGamePath))
                return;

            var dlg = new OpenFileDialog
            {
                Title = "Select Downloaded NexusMods Archive",
                Filter = "Mod Archives (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar|All Files (*.*)|*.*"
            };

            if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrWhiteSpace(dlg.FileName))
                return;

            string archivePath = dlg.FileName;
            string installDir = _selectedGame.InstalledGamePath;
            NexusMod? currentMod = _selectedItem?.NexusMod;
            string? modDesc = currentMod?.Description ?? currentMod?.Summary;

            try
            {
                var plan = await Task.Run(() => NexusModsService.InspectArchiveInstallPlan(archivePath, installDir, modDesc));
                _pendingArchivePath = archivePath;
                _pendingArchivePlan = plan;
                _pendingArchiveModName = currentMod?.Name ?? Path.GetFileNameWithoutExtension(archivePath);
                _pendingArchiveVersion = !string.IsNullOrWhiteSpace(currentMod?.Version) ? currentMod.Version : "archive";
                _pendingArchiveModKey = currentMod != null
                    ? $"nexus:{currentMod.ModId}:archive"
                    : Path.GetFileNameWithoutExtension(archivePath);

                NexusArchiveFileNameText.Text = Path.GetFileName(archivePath);
                NexusArchiveReasonText.Text = plan.DetectedReason;
                NexusArchiveTargetDirBox.Text = plan.TargetRelativeDir;

                if (_selectedItem == null)
                {
                    InspectorEmptyText.Visibility = Visibility.Collapsed;
                    InspectorScrollViewer.Visibility = Visibility.Visible;
                    InspectorTitleText.Text = _pendingArchiveModName;
                    InspectorMetaText.Text = "Local Archive Install";
                    InspectorDescriptionText.Text = string.IsNullOrWhiteSpace(plan.ReadmeSnippet)
                        ? "Confirm target directory below to extract files into your game folder."
                        : plan.ReadmeSnippet;
                    InspectorDepsSection.Visibility = Visibility.Collapsed;
                    PrimaryInstallButton.Visibility = Visibility.Collapsed;
                    NexusSecondaryActionsPanel.Visibility = Visibility.Collapsed;
                    InstalledActionsPanel.Visibility = Visibility.Collapsed;
                }

                NexusArchiveConfirmCard.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Could not inspect archive: {ex.Message}");
            }
        }

        private async void ConfirmNexusArchiveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _selectedGame == null || string.IsNullOrWhiteSpace(_selectedGame.InstalledGamePath)
                || string.IsNullOrWhiteSpace(_pendingArchivePath) || _pendingArchivePlan == null)
            {
                return;
            }

            string archivePath = _pendingArchivePath;
            var plan = _pendingArchivePlan;
            string installDir = _selectedGame.InstalledGamePath;
            string modName = _pendingArchiveModName;
            string version = _pendingArchiveVersion;
            string modKey = _pendingArchiveModKey;
            string targetRel = NexusArchiveTargetDirBox.Text?.Trim() ?? string.Empty;

            _pendingArchivePath = null;
            _pendingArchivePlan = null;
            NexusArchiveConfirmCard.Visibility = Visibility.Collapsed;

            SetNexusControlsBusy(true);
            ModInstallInlinePanel.Visibility = Visibility.Visible;
            ModInstallProgressBar.IsIndeterminate = true;
            ModInstallPercentText.Text = "...";
            ModInstallStatusText.Text = $"Installing {modName}...";
            ModInstallDetailText.Text = string.IsNullOrWhiteSpace(targetRel) ? "Target: game root" : $"Target: {targetRel}";
            ModInstallDetailText.Visibility = Visibility.Visible;

            try
            {
                int count = await Task.Run(() => NexusModsService.InstallArchiveToGameFolder(
                    archivePath,
                    installDir,
                    modName,
                    version,
                    modKey,
                    targetRel,
                    plan.StripPrefix));

                ModInstallProgressBar.IsIndeterminate = false;
                ModInstallProgressBar.Value = 100;
                ModInstallPercentText.Text = "100%";
                ModInstallStatusText.Text = $"Installed {modName} ({count} file(s)).";
                ModInstallDetailText.Visibility = Visibility.Collapsed;

                ReloadInstalledMods();
                ApplyModsFilterAndPage();
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"{modName} installed");
            }
            catch (Exception ex)
            {
                ModInstallProgressBar.IsIndeterminate = false;
                ModInstallStatusText.Text = "Archive install failed";
                ModInstallDetailText.Text = ex.Message;
                ModInstallDetailText.Visibility = Visibility.Visible;
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Archive install failed");
            }
            finally
            {
                SetNexusControlsBusy(false);
            }
        }

        private void CancelNexusArchiveButton_Click(object sender, RoutedEventArgs e)
        {
            _pendingArchivePath = null;
            _pendingArchivePlan = null;
            NexusArchiveConfirmCard.Visibility = Visibility.Collapsed;
        }

        private void NexusOpenWebButton_Click(object sender, RoutedEventArgs e)
        {
            string? url = _selectedItem?.NexusMod?.FilesPageUrl;
            if (string.IsNullOrWhiteSpace(url))
                return;

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Could not open browser: {ex.Message}");
            }
        }

        private void NexusApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            if (NexusApiKeyInlineCard.Visibility == Visibility.Visible)
            {
                NexusApiKeyInlineCard.Visibility = Visibility.Collapsed;
                return;
            }

            NexusApiKeyBox.Text = NexusModsService.GetSavedApiKey();
            NexusApiKeyInlineCard.Visibility = Visibility.Visible;
        }

        private void SaveNexusApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            NexusModsService.SaveApiKey(NexusApiKeyBox.Text);
            NexusApiKeyInlineCard.Visibility = Visibility.Collapsed;
            UpdateProviderHeaderVisuals();
            if (_selectedItem != null && _selectedItem.IsNexus)
                ShowInspector(_selectedItem);
            WindowNavigator.GetBigPicture()?.ShowBigPictureToast("NexusMods API Key saved");
        }

        private void ClearNexusApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            NexusApiKeyBox.Text = string.Empty;
            NexusModsService.SaveApiKey(string.Empty);
            NexusApiKeyInlineCard.Visibility = Visibility.Collapsed;
            UpdateProviderHeaderVisuals();
            if (_selectedItem != null && _selectedItem.IsNexus)
                ShowInspector(_selectedItem);
            WindowNavigator.GetBigPicture()?.ShowBigPictureToast("NexusMods API Key cleared");
        }

        private void CancelNexusApiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            NexusApiKeyInlineCard.Visibility = Visibility.Collapsed;
        }

        private async Task ExecuteInstallInlineAsync(ThunderstorePackage pkg, ThunderstoreInstallPlan plan)
        {
            string? installDir = _selectedGame?.InstalledGamePath;
            if (string.IsNullOrWhiteSpace(installDir))
                return;

            _isBusy = true;
            PrimaryInstallButton.IsEnabled = false;
            ToggleEnableButton.IsEnabled = false;
            UninstallModButton.IsEnabled = false;
            ModInstallInlinePanel.Visibility = Visibility.Visible;
            ModInstallProgressBar.IsIndeterminate = true;
            ModInstallPercentText.Text = string.Empty;
            ModInstallStatusText.Text = $"Preparing {pkg.Name}...";
            ModInstallDetailText.Visibility = Visibility.Collapsed;

            void OnProgress(ThunderstoreInstallProgress p)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ModInstallStatusText.Text = string.IsNullOrWhiteSpace(p.StatusText) ? $"Installing {p.PackageName}..." : p.StatusText;
                    ModInstallDetailText.Text = p.DetailText ?? string.Empty;
                    ModInstallDetailText.Visibility = string.IsNullOrWhiteSpace(p.DetailText) ? Visibility.Collapsed : Visibility.Visible;

                    if (p.Stage == ThunderstoreInstallStage.Downloading && p.TotalBytes is > 0)
                    {
                        double pct = Math.Clamp((double)p.BytesDownloaded / p.TotalBytes.Value * 100.0, 0, 100);
                        ModInstallProgressBar.IsIndeterminate = false;
                        ModInstallProgressBar.Value = pct;
                        ModInstallPercentText.Text = $"{pct:F0}%";
                    }
                    else if (p.Stage == ThunderstoreInstallStage.Extracting && p.TotalFiles > 0)
                    {
                        double pct = Math.Clamp((double)p.ExtractedFiles / p.TotalFiles * 100.0, 0, 100);
                        ModInstallProgressBar.IsIndeterminate = false;
                        ModInstallProgressBar.Value = pct;
                        ModInstallPercentText.Text = $"{pct:F0}%";
                    }
                    else if (p.Stage == ThunderstoreInstallStage.Applying)
                    {
                        ModInstallProgressBar.IsIndeterminate = false;
                        ModInstallProgressBar.Value = 100;
                        ModInstallPercentText.Text = "100%";
                    }
                    else
                    {
                        ModInstallProgressBar.IsIndeterminate = true;
                        ModInstallPercentText.Text = "...";
                    }
                }));
            }

            try
            {
                int installedCount = await ThunderstoreService.InstallPackageWithDependenciesAsync(
                    pkg,
                    _packages,
                    installDir,
                    progressCallback: OnProgress,
                    precomputedPlan: plan);

                ModInstallProgressBar.IsIndeterminate = false;
                ModInstallProgressBar.Value = 100;
                ModInstallPercentText.Text = "100%";
                ModInstallStatusText.Text = $"Installed {pkg.Name} ({installedCount} package(s)).";
                ModInstallDetailText.Visibility = Visibility.Collapsed;

                ReloadInstalledMods();
                ApplyModsFilterAndPage();
                var updated = _filteredItems.FirstOrDefault(i => string.Equals(i.FullName, pkg.FullName, StringComparison.OrdinalIgnoreCase));
                if (updated != null)
                    ShowInspector(updated);

                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"{pkg.Name} installed");
            }
            catch (Exception ex)
            {
                ModInstallProgressBar.IsIndeterminate = false;
                ModInstallStatusText.Text = $"Install failed: {ex.Message}";
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Mod install failed");
            }
            finally
            {
                _isBusy = false;
                PrimaryInstallButton.IsEnabled = true;
                ToggleEnableButton.IsEnabled = true;
                UninstallModButton.IsEnabled = true;
            }
        }

        private void ToggleEnableButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _selectedGame?.InstalledGamePath is not string dir || _selectedItem?.InstalledEntry == null)
                return;

            bool nextState = !_selectedItem.InstalledEntry.IsEnabled;
            ThunderstoreService.SetModEnabled(dir, _selectedItem.InstalledEntry.FullName, nextState);
            ReloadInstalledMods();
            ApplyModsFilterAndPage();
            var updated = _filteredItems.FirstOrDefault(i => string.Equals(i.FullName, _selectedItem.FullName, StringComparison.OrdinalIgnoreCase));
            if (updated != null)
                ShowInspector(updated);
            WindowNavigator.GetBigPicture()?.ShowBigPictureToast(nextState ? "Mod enabled" : "Mod disabled");
        }

        private void UninstallModButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _selectedGame?.InstalledGamePath is not string dir || _selectedItem == null)
                return;

            if (_selectedItem.IsNexus && _selectedItem.NexusInstalledEntry == null)
                return;
            if (!_selectedItem.IsNexus && _selectedItem.InstalledEntry == null)
                return;

            var res = ModernMessageBox.Show(
                Window.GetWindow(this),
                $"Uninstall {_selectedItem.Name} from {_selectedGame.Name}?",
                "Uninstall Mod",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes)
                return;

            string removedName = _selectedItem.Name;
            if (_selectedItem.IsNexus && _selectedItem.NexusInstalledEntry != null)
                NexusModsService.UninstallMod(dir, _selectedItem.NexusInstalledEntry.ModKey);
            else if (_selectedItem.InstalledEntry != null)
                ThunderstoreService.UninstallMod(dir, _selectedItem.InstalledEntry.FullName);

            ReloadInstalledMods();
            ApplyModsFilterAndPage();
            InspectorScrollViewer.Visibility = Visibility.Collapsed;
            InspectorEmptyText.Visibility = Visibility.Visible;
            WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"{removedName} uninstalled");
        }
    }
}
