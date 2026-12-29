#pragma warning disable CS0103 // The name does not exist
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Parsing;
using SteamPluginManager.Services.SystemCheck;

namespace SteamPluginManager.Views
{
    public partial class HZManifestDetailView : UserControl
    {
        private readonly string _thumbnailCacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager", "ThumbnailCache");

        private ManifestFile? _currentFile;
        private List<TrainerSourceMatch> _currentTrainers = new();
        private CancellationTokenSource? _trainerCheckCts;
        private static IReadOnlyList<ManifestFile>? _similarGamesCatalog;
        public ObservableCollection<DLCItem> DLCList { get; } = new ObservableCollection<DLCItem>();

        private sealed record DownloadResult(string Path, bool DirectToLibrary, IEnumerable<string> DownloadedFiles);

        internal sealed class RequirementComponentDisplayRow
        {
            public string Component { get; init; } = string.Empty;
            public string RequiredText { get; init; } = string.Empty;
            public string UserSpecText { get; init; } = string.Empty;
            public string Summary { get; init; } = string.Empty;
            public string StatusGlyph { get; init; } = "\uE9CE";
            public Brush StatusBrush { get; init; } = Brushes.Gray;
            public Brush StatusBgBrush { get; init; } = Brushes.Transparent;
            public Brush StatusBorderBrush { get; init; } = Brushes.Gray;
        }

        private static (string Glyph, Brush TextBrush, Brush BgBrush, Brush BorderBrush) GetStatusVisualPalette(RequirementStatus status)
        {
            return status switch
            {
                RequirementStatus.Pass => (
                    "\uE73E",
                    CreateFrozenBrush(0x34, 0xD3, 0x99),
                    CreateFrozenBrush(0x28, 0x10, 0xB9, 0x81),
                    CreateFrozenBrush(0x55, 0x10, 0xB9, 0x81)),
                RequirementStatus.Warning => (
                    "\uE7BA",
                    CreateFrozenBrush(0xFB, 0xBF, 0x24),
                    CreateFrozenBrush(0x28, 0xF5, 0x9E, 0x0B),
                    CreateFrozenBrush(0x55, 0xF5, 0x9E, 0x0B)),
                RequirementStatus.Fail => (
                    "\uE711",
                    CreateFrozenBrush(0xF8, 0x71, 0x71),
                    CreateFrozenBrush(0x28, 0xEF, 0x44, 0x44),
                    CreateFrozenBrush(0x55, 0xEF, 0x44, 0x44)),
                _ => (
                    "\uE9CE",
                    CreateFrozenBrush(0x94, 0xA3, 0xB8),
                    CreateFrozenBrush(0x22, 0x47, 0x55, 0x69),
                    CreateFrozenBrush(0x44, 0x47, 0x55, 0x69))
            };
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        internal static IReadOnlyList<RequirementComponentDisplayRow> BuildDisplayRows(RequirementTierEvaluation tier)
        {
            return tier.Components.Select(c =>
            {
                var (glyph, fg, bg, border) = GetStatusVisualPalette(c.Status);
                return new RequirementComponentDisplayRow
                {
                    Component = c.Component,
                    RequiredText = c.RequiredText,
                    UserSpecText = c.UserSpecText,
                    Summary = c.Summary,
                    StatusGlyph = glyph,
                    StatusBrush = fg,
                    StatusBgBrush = bg,
                    StatusBorderBrush = border
                };
            }).ToList();
        }

        internal static void ApplyStatusVisuals(RequirementStatus status, TextBlock icon, TextBlock label, string text, Border? badge = null)
        {
            var (glyph, fg, bg, border) = GetStatusVisualPalette(status);
            icon.Text = glyph;
            icon.Foreground = fg;
            label.Text = text;
            label.Foreground = fg;
            if (badge != null)
            {
                badge.Background = bg;
                badge.BorderBrush = border;
                badge.Visibility = Visibility.Visible;
            }
        }

        private void ShowMoreDlcButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var currentWindow = Window.GetWindow(this);
                if (currentWindow == null)
                    return;

                if (DLCList.Count == 0)
                    return;

                string message = string.Join("\n\n", DLCList.Select(item => $"{item.AppId} - {item.Name}"));
                var dialog = new StyledMessageDialog("All DLC Included", message);
                dialog.Owner = currentWindow;
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] ShowMoreDlcButton_Click error: {ex.Message}");
            }
        }

        public HZManifestDetailView()
        {
            try
            {
                Directory.CreateDirectory(_thumbnailCacheFolder);
                InitializeComponent(); // Initialize XAML UI
                DataContext = this;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] InitializeComponent error: {ex.Message}");
            }
            Loaded += HZManifestDetailView_Loaded;
        }

        private void HZManifestDetailView_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                RegisterTextElements();
                DisplayFileDetails();
                UpdateLayoutMode(ActualWidth);
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error: {ex.Message}");
            }
        }

        private void HZManifestDetailView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateLayoutMode(e.NewSize.Width);
        }

        private void UpdateLayoutMode(double availableWidth)
        {
            bool isCompact = availableWidth > 0 && availableWidth < 680;
            bool isNarrowStore = availableWidth > 0 && availableWidth < 920;

            try
            {
                if (FindName("StoreBodyGrid") is Grid storeGrid &&
                    FindName("StoreSidebarColumn") is ColumnDefinition sidebarCol &&
                    FindName("LeftShowcaseStack") is FrameworkElement leftStack &&
                    FindName("RightDetailsCard") is Border rightCard)
                {
                    if (isNarrowStore)
                    {
                        sidebarCol.Width = new GridLength(0);
                        Grid.SetColumn(rightCard, 0);
                        Grid.SetRow(rightCard, 0);
                        rightCard.Margin = new Thickness(0, 0, 0, 16);
                        Grid.SetColumn(leftStack, 0);
                        Grid.SetRow(leftStack, 1);
                    }
                    else
                    {
                        sidebarCol.Width = new GridLength(320);
                        Grid.SetColumn(leftStack, 0);
                        Grid.SetRow(leftStack, 0);
                        Grid.SetColumn(rightCard, 1);
                        Grid.SetRow(rightCard, 0);
                        rightCard.Margin = new Thickness(24, 0, 0, 0);
                    }
                }

                if (FindName("SystemRequirementsGrid") is Grid sysGrid)
                {
                    var minCard = FindName("MinRequirementsCard") as Border;
                    var recCard = FindName("RecRequirementsCard") as Border;

                    if (isCompact)
                    {
                        // In compact / split view (Drawer): stack into 1 column
                        if (sysGrid.ColumnDefinitions.Count > 1)
                        {
                            sysGrid.ColumnDefinitions[1].Width = new GridLength(0);
                        }
                        while (sysGrid.RowDefinitions.Count < 2)
                        {
                            sysGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        }
                        if (minCard != null)
                        {
                            Grid.SetColumn(minCard, 0);
                            Grid.SetRow(minCard, 0);
                            minCard.Margin = new Thickness(0, 0, 0, 12);
                        }
                        if (recCard != null)
                        {
                            Grid.SetColumn(recCard, 0);
                            Grid.SetRow(recCard, 1);
                            recCard.Margin = new Thickness(0);
                        }
                    }
                    else
                    {
                        // In full view: 2 columns side-by-side
                        if (sysGrid.ColumnDefinitions.Count > 1)
                        {
                            sysGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                        }
                        if (minCard != null)
                        {
                            Grid.SetColumn(minCard, 0);
                            Grid.SetRow(minCard, 0);
                            minCard.Margin = new Thickness(0, 0, 6, 0);
                        }
                        if (recCard != null)
                        {
                            Grid.SetColumn(recCard, 1);
                            Grid.SetRow(recCard, 0);
                            recCard.Margin = new Thickness(6, 0, 0, 0);
                        }
                    }
                }

                if (FindName("HeroForegroundGrid") is Grid heroGrid)
                {
                    heroGrid.Margin = isCompact ? new Thickness(20, 16, 20, 20) : new Thickness(44, 24, 44, 26);
                }

                if (FindName("MainContentStackPanel") is StackPanel mainStack)
                {
                    mainStack.Margin = isCompact ? new Thickness(20, 8, 20, 24) : new Thickness(44, 8, 44, 48);
                }
            }
            catch { }
        }

        private void DetailSectionTab_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded)
                return;

            var overview = FindName("OverviewAndMediaBlock") as FrameworkElement;
            var moreInfo = FindName("MoreInfoSection") as FrameworkElement;
            var dlcCard = FindName("DlcSectionCard") as FrameworkElement;
            var specsBlock = FindName("SystemRequirementsBlock") as FrameworkElement;
            if (overview == null || moreInfo == null || dlcCard == null || specsBlock == null)
                return;

            bool showAll = ReferenceEquals(sender, FindName("TabAllRadio"));
            bool showMedia = ReferenceEquals(sender, FindName("TabMediaRadio"));
            bool showDlc = ReferenceEquals(sender, FindName("TabDlcRadio"));
            bool showSpecs = ReferenceEquals(sender, FindName("TabSpecsRadio"));

            overview.Visibility = (showAll || showMedia) ? Visibility.Visible : Visibility.Collapsed;
            dlcCard.Visibility = (showAll || showDlc) ? Visibility.Visible : Visibility.Collapsed;
            specsBlock.Visibility = (showAll || showSpecs) ? Visibility.Visible : Visibility.Collapsed;
            moreInfo.Visibility = (showAll || showDlc || showSpecs) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void MainScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (FindName("ThumbnailBorder") is FrameworkElement backdrop)
            {
                double fade = Math.Clamp(1.0 - (e.VerticalOffset / 520.0) * 0.62, 0.38, 1.0);
                backdrop.Opacity = fade;
            }
        }

        public void SetFile(ManifestFile file)
        {
            _currentFile = file;
            if (IsLoaded)
            {
                DisplayFileDetails();
            }
        }

        private void RegisterTextElements()
        {
            try
            {
                if (FindName("AddToLibraryButton") is Button addToLibraryButton)
                    addToLibraryButton.Content = "ADD TO LIBRARY";
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] RegisterTextElements error: {ex.Message}");
            }
        }

        private void ShowLoadingState(bool show, string status = "Processing...", string detail = "")
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    if (show)
                        modal.ShowModal(status, detail);
                    else
                        modal.HideModal();
                    return;
                }

                if (FindName("ProgressOverlay") is Grid overlay)
                {
                    overlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    Logger.Log($"[HZManifestDetailView] Overlay visibility set to: {overlay.Visibility}");
                }

                if (show && FindName("ProgressStatus") is TextBlock statusText)
                {
                    statusText.Text = status;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error in ShowLoadingState: {ex.Message}");
            }
        }

        private async Task<bool> VerifyFolderAvailabilityAsync(string folderPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folderPath))
                    return false;

                var prefix = folderPath.TrimEnd('/', '\\') + "/";
                var files = await SupabaseConfig.ListBucketFilesAsync(prefix);
                return files.Count > 0;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Folder availability check error: {ex.Message}");
                return false;
            }
        }

        private string ResolveFolderPath()
        {
            if (_currentFile == null)
                return string.Empty;

            if (!string.IsNullOrWhiteSpace(_currentFile.FolderPath) && !IsBooleanLikeFolderPath(_currentFile.FolderPath))
                return _currentFile.FolderPath.TrimEnd('/', '\\') + "/";

            if (!string.IsNullOrWhiteSpace(_currentFile.FileName) && (_currentFile.FileName.Contains("/") || _currentFile.FileName.Contains("\\")))
            {
                var path = _currentFile.FileName.Replace("\\", "/");
                var parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    return string.Join("/", parts.Take(parts.Length - 1)) + "/";
                }
            }

            return _currentFile.AppId.HasValue ? $"{_currentFile.AppId.Value}/" : string.Empty;
        }

        private static bool IsBooleanLikeFolderPath(string path)
        {
            return string.Equals(path?.Trim(), "true", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(path?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<DownloadResult> DownloadFolderStorageAsync(string folderPath, int appId)
        {
            try
            {
                var files = await SupabaseConfig.ListBucketFilesAsync(folderPath);
                if (files.Count == 0)
                    throw new Exception($"No files found in folder path: {folderPath}");

                var httpClient = SharedHttpClient.Instance;
                if (!httpClient.DefaultRequestHeaders.Contains("User-Agent"))
                    httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");

                // Filter out auxiliary/metadata files (like .hzmanifest.json) when determining payload
                var payloadFiles = files.Where(file =>
                {
                    var name = Path.GetFileName(file);
                    return !name.StartsWith(".", StringComparison.OrdinalIgnoreCase) &&
                           !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                }).ToList();

                if (payloadFiles.Count == 0)
                    payloadFiles = files;

                bool directLibrarySave = payloadFiles.All(file =>
                    file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase));

                var downloadedFiles = new List<string>();
                string resultPath;

                if (directLibrarySave)
                {
                    string? steamPath = SteamHelper.GetSteamPath();
                    if (string.IsNullOrEmpty(steamPath))
                        throw new Exception("Steam path not found for direct folder download");

                    string pluginPath = Path.Combine(steamPath, "config", "stplug-in");
                    string luaPath = Path.Combine(steamPath, "config", "lua");
                    string depotCachePath = Path.Combine(steamPath, "depotcache");
                    string depotCachePathOld = Path.Combine(steamPath, "config", "depotcache");

                    Directory.CreateDirectory(pluginPath);
                    Directory.CreateDirectory(luaPath);
                    Directory.CreateDirectory(depotCachePath);
                    Directory.CreateDirectory(depotCachePathOld);

                    bool hasManifestFiles = payloadFiles.Any(file =>
                        file.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase));
                    bool isVersionLocked = await SupabaseConfig.GetVersionLockedAsync(appId)
                        ?? (_currentFile?.IsVersionLocked == true);
                    bool stripSetManifestId = !hasManifestFiles && !isVersionLocked;

                    int totalFiles = payloadFiles.Count;
                    int downloadedCount = 0;
                    foreach (var objectName in payloadFiles)
                    {
                        downloadedCount++;
                        int pct = totalFiles > 0 ? (int)((downloadedCount / (double)totalFiles) * 100) : 100;
                        var modal = WindowNavigator.GetProgressModal();
                        if (modal != null)
                        {
                            modal.SetProgress(pct, 100, false);
                            modal.UpdateStatus($"Downloading files ({downloadedCount}/{totalFiles})", Path.GetFileName(objectName));
                        }

                        var encodedName = string.Join("/", objectName.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(Uri.EscapeDataString));
                        var fileUrl = $"{SupabaseConfig.SupabaseUrl}/storage/v1/object/public/{SupabaseConfig.StorageBucketName}/{encodedName}";

                        string relativePath = objectName;
                        if (relativePath.StartsWith(folderPath, StringComparison.OrdinalIgnoreCase))
                            relativePath = relativePath.Substring(folderPath.Length);

                        relativePath = relativePath.TrimStart('/');
                        var extension = Path.GetExtension(relativePath).ToLowerInvariant();

                        List<string> targetPaths = new();
                        if (extension == ".lua")
                        {
                            targetPaths.Add(Path.Combine(pluginPath, $"{appId}.lua"));
                            targetPaths.Add(Path.Combine(luaPath, $"{appId}.lua"));
                        }
                        else if (extension == ".manifest")
                        {
                            string fileName = Path.GetFileName(relativePath);
                            targetPaths.Add(Path.Combine(depotCachePath, fileName));
                            targetPaths.Add(Path.Combine(depotCachePathOld, fileName));
                        }
                        else
                        {
                            // Skip non-lua/manifest files in direct save mode
                            continue;
                        }

                        Logger.Log($"[HZManifestDetailView] Downloading folder file: {fileUrl}");
                        var response = await httpClient.GetAsync(fileUrl);
                        if (!response.IsSuccessStatusCode)
                            throw new Exception($"Failed to download {fileUrl}: HTTP {(int)response.StatusCode}");

                        var contentBytes = await response.Content.ReadAsByteArrayAsync();
                        if (contentBytes.Length == 0)
                            throw new Exception($"Downloaded file is empty: {fileUrl}");

                        if (extension == ".lua" && stripSetManifestId)
                        {
                            string luaText = System.Text.Encoding.UTF8.GetString(contentBytes);
                            string cleanedLua = LuaManifestParser.StripSetManifestIdLines(luaText);
                            contentBytes = new System.Text.UTF8Encoding(false).GetBytes(cleanedLua);
                            Logger.Log($"[HZManifestDetailView] Stripped setManifestid() lines for AppID {appId} (no manifest & not version-locked).");
                        }
                        else if (extension == ".lua")
                        {
                            Logger.Log($"[HZManifestDetailView] Preserved setManifestid() lines for AppID {appId} (hasManifest={hasManifestFiles}, versionLocked={isVersionLocked}).");
                        }

                        foreach (var destinationPath in targetPaths)
                        {
                            string destinationDir = Path.GetDirectoryName(destinationPath) ?? pluginPath;
                            if (!Directory.Exists(destinationDir))
                                Directory.CreateDirectory(destinationDir);

                            await File.WriteAllBytesAsync(destinationPath, contentBytes);
                            downloadedFiles.Add(destinationPath);
                        }
                    }

                    resultPath = Path.Combine(SteamHelper.GetSteamPath() ?? string.Empty, "config", "stplug-in");
                    return new DownloadResult(resultPath, true, downloadedFiles);
                }

                string tempFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SteamPluginManager", "Downloads", appId.ToString());

                if (Directory.Exists(tempFolder))
                    Directory.Delete(tempFolder, true);

                Directory.CreateDirectory(tempFolder);

                foreach (var objectName in files)
                {
                    var encodedName = string.Join("/", objectName.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(Uri.EscapeDataString));
                    var fileUrl = $"{SupabaseConfig.SupabaseUrl}/storage/v1/object/public/{SupabaseConfig.StorageBucketName}/{encodedName}";

                    string relativePath = objectName;
                    if (relativePath.StartsWith(folderPath, StringComparison.OrdinalIgnoreCase))
                        relativePath = relativePath.Substring(folderPath.Length);

                    relativePath = relativePath.TrimStart('/');
                    string destinationPath = Path.Combine(tempFolder, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    string destinationDir = Path.GetDirectoryName(destinationPath) ?? tempFolder;
                    if (!Directory.Exists(destinationDir))
                        Directory.CreateDirectory(destinationDir);

                    Logger.Log($"[HZManifestDetailView] Downloading folder file: {fileUrl} -> {destinationPath}");

                    var response = await httpClient.GetAsync(fileUrl);
                    if (!response.IsSuccessStatusCode)
                        throw new Exception($"Failed to download {fileUrl}: HTTP {(int)response.StatusCode}");

                    var contentBytes = await response.Content.ReadAsByteArrayAsync();
                    if (contentBytes.Length == 0)
                        throw new Exception($"Downloaded file is empty before writing: {destinationPath}");

                    await File.WriteAllBytesAsync(destinationPath, contentBytes);
                    downloadedFiles.Add(destinationPath);
                }

                return new DownloadResult(tempFolder, false, downloadedFiles);
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Folder download error: {ex.Message}");
                throw;
            }
        }

        private async Task StoreDlcDataAsync(string extractedFolderPath, int gameAppId, IEnumerable<string>? downloadedFiles = null)
        {
            try
            {
                string[] luaFiles;
                if (downloadedFiles != null)
                {
                    luaFiles = downloadedFiles
                        .Where(path => path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                }
                else
                {
                    luaFiles = Directory.GetFiles(extractedFolderPath, "*.lua", SearchOption.AllDirectories);
                }

                if (luaFiles.Length == 0)
                {
                    Logger.Log("[HZManifestDetailView] No lua file found for DLC parsing");
                    return;
                }

                string luaContent = await File.ReadAllTextAsync(luaFiles[0]);
                var dlcItems = await SupabaseDlcService.SyncDlcItemsFromLuaContentAsync(gameAppId, luaContent, baseGameName: _currentFile?.Name);
                if (dlcItems.Count == 0)
                {
                    Logger.Log("[HZManifestDetailView] No DLC app IDs found in lua file");
                    return;
                }

                Logger.Log($"[HZManifestDetailView] Stored {dlcItems.Count} DLC items for game {gameAppId}");
                await LoadDlcListAsync();
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] StoreDlcDataAsync error: {ex.Message}");
            }
        }

        private async Task LoadDlcListAsync()
        {
            try
            {
                var targetFile = _currentFile;
                if (targetFile?.AppId is not int appId || appId <= 0)
                    return;

                var statusText = FindName("DlcStatusText") as TextBlock;
                var emptyText = FindName("DlcEmptyText") as TextBlock;
                var previewItemsControl = FindName("DlcPreviewItemsControl") as ItemsControl;
                var showMoreButton = FindName("ShowMoreDlcButton") as Button;

                void ApplyDlcItemsToUi(IReadOnlyList<DLCItem> items)
                {
                    if (_currentFile != targetFile)
                        return;

                    DLCList.Clear();
                    foreach (var item in items)
                        DLCList.Add(item);

                    if (previewItemsControl != null)
                        previewItemsControl.ItemsSource = DLCList.Take(3).ToList();

                    if (showMoreButton != null)
                        showMoreButton.Visibility = items.Count > 3 ? Visibility.Visible : Visibility.Collapsed;

                    if (emptyText != null)
                        emptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }

                var rawCachedDlc = CacheManager.GetCachedDlcItems(appId);
                var cachedDlc = rawCachedDlc != null
                    ? SupabaseDlcService.FilterValidDlcItems(rawCachedDlc, appId, targetFile.Name)
                    : null;
                if (cachedDlc != null && cachedDlc.Count > 0)
                {
                    ApplyDlcItemsToUi(cachedDlc);
                    if (statusText != null) statusText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    DLCList.Clear();
                    if (previewItemsControl != null) previewItemsControl.ItemsSource = null;
                    if (showMoreButton != null) showMoreButton.Visibility = Visibility.Collapsed;
                    if (emptyText != null) emptyText.Visibility = Visibility.Collapsed;
                    if (statusText != null)
                    {
                        statusText.Text = "Loading DLC list...";
                        statusText.Visibility = Visibility.Visible;
                    }
                }

                bool allowLuaFallback = targetFile.IsFolderStorage ||
                                        string.IsNullOrWhiteSpace(targetFile.FileUrl) ||
                                        targetFile.FileUrl.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);

                var dlcItems = await SupabaseDlcService.GetOrFetchDlcItemsAsync(
                    appId,
                    ResolveFolderPath(),
                    allowLuaFallback,
                    baseGameName: targetFile.Name);

                if (_currentFile != targetFile)
                    return;

                var effectiveDlc = dlcItems.Count > 0
                    ? dlcItems
                    : (cachedDlc ?? new List<DLCItem>());

                ApplyDlcItemsToUi(effectiveDlc);

                if (statusText != null)
                    statusText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] LoadDlcListAsync error: {ex.Message}");
            }
        }

        private void ShowResultNotification(bool isSuccess, string message)
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.ShowResultNotification(isSuccess, message);
                    return;
                }

                if (FindName("ResultNotification") is Border resultBorder)
                {
                    resultBorder.Visibility = Visibility.Visible;
                    resultBorder.BorderBrush = FindResource(isSuccess ? "SuccessButtonBrush" : "DangerButtonBrush") as System.Windows.Media.Brush
                        ?? (isSuccess ? System.Windows.Media.Brushes.Green : System.Windows.Media.Brushes.Red);
                }

                if (FindName("ResultIcon") is TextBlock resultIcon)
                    resultIcon.Text = isSuccess ? "\uE73E" : "\uE711";

                if (FindName("ResultMessage") is TextBlock resultMsg)
                    resultMsg.Text = message;

                if (FindName("ProgressBar") is ProgressBar progressBar)
                    progressBar.Visibility = Visibility.Collapsed;
                if (FindName("StepsPanel") is StackPanel stepsPanel)
                    stepsPanel.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error showing result notification: {ex.Message}");
            }
        }

        private void UpdateProgressStep(int stepNumber, bool completed = false)
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.UpdateProgressStep(stepNumber, completed);
                    return;
                }

                string[] stepIcons = new[] { "Step1Icon", "Step2Icon", "Step3Icon", "Step4Icon" };

                for (int i = 1; i <= 4; i++)
                {
                    if (FindName(stepIcons[i - 1]) is TextBlock stepIcon)
                    {
                        if (i < stepNumber)
                        {
                            // Completed steps show checkmark
                            stepIcon.Text = "\uE73E"; // Icon.Check
                            stepIcon.Foreground = FindResource("SuccessButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Green;
                        }
                        else if (i == stepNumber && stepNumber <= 4)
                        {
                            // Current step shows spinner
                            stepIcon.Text = "\uE7BA"; // Spinner icon
                            stepIcon.Foreground = FindResource("PrimaryButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray;
                        }
                        else
                        {
                            // Future steps show empty circle
                            stepIcon.Text = "\uE7BA";
                            stepIcon.Foreground = FindResource("MutedForegroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LightGray;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error updating progress step: {ex.Message}");
            }
        }

        private void ConfigureOverlayForAddToLibrary()
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.Configure(
                        "Adding to Library...",
                        "Verify Manifest",
                        "Download Files",
                        "Extract Files",
                        "Register in Steam",
                        "\uE896",
                        gameTitle: _currentFile?.Name,
                        appId: _currentFile?.AppId?.ToString());
                    return;
                }

                if (FindName("ProgressTitle") is TextBlock title)
                    title.Text = "Adding to Library...";
                if (FindName("Step1Text") is TextBlock step1)
                    step1.Text = "Verifying file availability...";
                if (FindName("Step2Text") is TextBlock step2)
                    step2.Text = "Downloading file...";
                if (FindName("Step3Text") is TextBlock step3)
                    step3.Text = "Extracting files...";
                if (FindName("Step4Text") is TextBlock step4)
                    step4.Text = "Moving to library...";
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error configuring overlay for add-to-library: {ex.Message}");
            }
        }

        private sealed class MediaGalleryItem
        {
            public string Title { get; init; } = string.Empty;
            public string ThumbnailUrl { get; init; } = string.Empty;
            public string FullUrl { get; init; } = string.Empty;
            public string VideoUrl { get; init; } = string.Empty;
            public Visibility VideoVisibility => string.IsNullOrWhiteSpace(VideoUrl) ? Visibility.Collapsed : Visibility.Visible;
            public Visibility TitleVisibility => string.IsNullOrWhiteSpace(Title) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void DisplayFileDetails()
        {
            try
            {
                if (_currentFile == null)
                {
                    ModernMessageBox.Show("No file selected", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (FindName("TabAllRadio") is RadioButton tabAll)
                    tabAll.IsChecked = true;
                if (FindName("MainScrollViewer") is ScrollViewer sv)
                    sv.ScrollToVerticalOffset(0);
                if (FindName("ThumbnailBorder") is FrameworkElement backdrop)
                    backdrop.Opacity = 1.0;
                if (FindName("GameThumbnail") is Image heroImg)
                    heroImg.Source = null;
                if (FindName("GameLogoWatermark") is Image logoImg)
                {
                    logoImg.Source = null;
                    logoImg.Visibility = Visibility.Collapsed;
                }

                _ = LoadBannerAsync();
                _ = LoadSteamRichMetadataAsync();
                _ = LoadRelatedAvailabilityAsync();
                _ = LoadDlcListAsync();
                _ = LoadSimilarGamesAsync();
                ApplyAgeRatingBadge(_currentFile.IsAdult ? 18 : 0);

                string displayName = string.IsNullOrWhiteSpace(_currentFile.Name) ? "Unknown Game" : _currentFile.Name.Trim();
                _ = LoadTrainerAvailabilityAsync(displayName, _currentFile.AppId);

                if (FindName("GameNameDetail") is TextBlock gameNameDetail)
                    gameNameDetail.Text = displayName;

                if (FindName("GenreDetail") is TextBlock genreDetail)
                {
                    if (!string.IsNullOrWhiteSpace(_currentFile.Genre))
                    {
                        var genres = _currentFile.Genre.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(g => g.Trim())
                            .Where(g => !string.IsNullOrWhiteSpace(g))
                            .Take(4);
                        genreDetail.Text = string.Join("\n", genres);
                    }
                    else
                    {
                        genreDetail.Text = "—";
                    }
                }

                if (FindName("DownloadCountDetailText") is TextBlock downloadCountText)
                    downloadCountText.Text = $"Downloads: {_currentFile.DownloadCount ?? 0}";

                // Display Description (full)

                if (FindName("PrimaryMetricLabel") is TextBlock metricLabel &&
                    FindName("PrimaryMetricValue") is TextBlock metricValue)
                {
                    metricLabel.Text = "METACRITIC SCORE";
                    metricValue.Text = "-";
                }

                string desc = !string.IsNullOrWhiteSpace(_currentFile.Description)
                    ? _currentFile.Description
                    : "No description available for this title.";

                if (FindName("DescriptionDetail") is TextBlock descriptionDetail)
                    descriptionDetail.Text = desc;

                _ = EvaluateAndRenderCompatibilityAsync(_currentFile, forceRefreshSpecs: false);

                UpdateAddToLibraryButton();
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error displaying details: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RefreshSpecsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFile != null)
                await EvaluateAndRenderCompatibilityAsync(_currentFile, forceRefreshSpecs: true);
        }

        private async Task EvaluateAndRenderCompatibilityAsync(ManifestFile targetFile, bool forceRefreshSpecs)
        {
            try
            {
                var specs = await LocalSystemSpecsService.GetSpecsAsync(forceRefreshSpecs);
                var report = SystemRequirementsEvaluator.Evaluate(
                    targetFile.MinimumRequirements,
                    targetFile.RecommendedRequirements,
                    specs);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_currentFile != targetFile)
                        return;

                    if (FindName("YourPcSpecsBanner") is Border banner)
                        banner.Visibility = Visibility.Visible;
                    if (FindName("YourPcSpecsSummaryText") is TextBlock summaryText)
                        summaryText.Text = specs.FormatCompactSummary();

                    var (_, fg, bg, border) = GetStatusVisualPalette(report.OverallStatus);
                    if (FindName("YourPcVerdictPill") is Border pill &&
                        FindName("YourPcVerdictText") is TextBlock pillText)
                    {
                        pill.Background = bg;
                        pill.BorderBrush = border;
                        pillText.Text = report.OverallBadgeText;
                        pillText.Foreground = fg;
                    }

                    if (FindName("CompatVerdictBadge") is Border topBadge &&
                        FindName("CompatVerdictIcon") is TextBlock topIcon &&
                        FindName("CompatVerdictText") is TextBlock topText)
                    {
                        if (report.OverallStatus == RequirementStatus.Unknown)
                        {
                            topBadge.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            ApplyStatusVisuals(report.OverallStatus, topIcon, topText, report.OverallBadgeText, topBadge);
                        }
                    }

                    RenderTierCard(
                        report.Minimum,
                        "MinRequirementsRows",
                        "MinRequirementsBorder",
                        "MinimumRequirementsDetail",
                        "MinRequirementsEmpty",
                        "MinRequirementsStatusIcon",
                        "MinRequirementsStatusText",
                        "MinRequirementsStatusBadge");

                    RenderTierCard(
                        report.Recommended,
                        "RecRequirementsRows",
                        "RecRequirementsBorder",
                        "RecommendedRequirementsDetail",
                        "RecRequirementsEmpty",
                        "RecRequirementsStatusIcon",
                        "RecRequirementsStatusText",
                        "RecRequirementsStatusBadge");
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] EvaluateAndRenderCompatibilityAsync error: {ex.Message}");
            }
        }

        private void RenderTierCard(
            RequirementTierEvaluation tier,
            string rowsName,
            string notesBorderName,
            string notesTextName,
            string emptyName,
            string iconName,
            string statusTextName,
            string statusBadgeName)
        {
            var rowsControl = FindName(rowsName) as ItemsControl;
            var notesBorder = FindName(notesBorderName) as Border;
            var notesText = FindName(notesTextName) as TextBlock;
            var emptyText = FindName(emptyName) as TextBlock;
            var statusIcon = FindName(iconName) as TextBlock;
            var statusLabel = FindName(statusTextName) as TextBlock;
            var statusBadge = FindName(statusBadgeName) as Border;

            if (!tier.HasRequirements)
            {
                if (rowsControl != null)
                {
                    rowsControl.ItemsSource = null;
                    rowsControl.Visibility = Visibility.Collapsed;
                }
                if (notesBorder != null) notesBorder.Visibility = Visibility.Collapsed;
                if (emptyText != null) emptyText.Visibility = Visibility.Visible;
                if (statusBadge != null) statusBadge.Visibility = Visibility.Collapsed;
                return;
            }

            if (emptyText != null) emptyText.Visibility = Visibility.Collapsed;

            if (statusIcon != null && statusLabel != null)
                ApplyStatusVisuals(tier.OverallStatus, statusIcon, statusLabel, tier.Headline, statusBadge);

            var displayRows = BuildDisplayRows(tier);
            if (rowsControl != null)
            {
                rowsControl.ItemsSource = displayRows;
                rowsControl.Visibility = displayRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            string? fallbackNotes = displayRows.Count > 0 ? tier.AdditionalNotes : tier.FormattedRawText;
            if (notesBorder != null && notesText != null)
            {
                if (!string.IsNullOrWhiteSpace(fallbackNotes))
                {
                    notesText.Text = fallbackNotes;
                    notesBorder.Visibility = Visibility.Visible;
                }
                else
                {
                    notesBorder.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void SimilarGameCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ManifestFile similarFile)
            {
                WindowNavigator.NavigateToHZManifestDetail(similarFile, WindowNavigator.CurrentHZManifestDetailSource);
            }
        }

        private void MediaScrollLeftBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollCarousel(FindName("MediaGalleryScrollViewer") as ScrollViewer, -560);

        private void MediaScrollRightBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollCarousel(FindName("MediaGalleryScrollViewer") as ScrollViewer, 560);

        private void SimilarScrollLeftBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollCarousel(FindName("SimilarGamesScrollViewer") as ScrollViewer, -500);

        private void SimilarScrollRightBtn_Click(object sender, RoutedEventArgs e) =>
            ScrollCarousel(FindName("SimilarGamesScrollViewer") as ScrollViewer, 500);

        private void MediaGalleryScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
            UpdateCarouselArrows(sender as ScrollViewer, FindName("MediaScrollLeftBtn") as UIElement, FindName("MediaScrollRightBtn") as UIElement);

        private void SimilarGamesScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
            UpdateCarouselArrows(sender as ScrollViewer, FindName("SimilarScrollLeftBtn") as UIElement, FindName("SimilarScrollRightBtn") as UIElement);

        private static void UpdateCarouselArrows(ScrollViewer? sv, UIElement? leftBtn, UIElement? rightBtn)
        {
            if (sv == null) return;
            if (leftBtn != null)
                leftBtn.Visibility = sv.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (rightBtn != null)
                rightBtn.Visibility = sv.ScrollableWidth > 1 && sv.HorizontalOffset < sv.ScrollableWidth - 1
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private static void ScrollCarousel(ScrollViewer? sv, double delta)
        {
            if (sv == null || sv.ScrollableWidth <= 0) return;

            double start = sv.HorizontalOffset;
            double target = Math.Clamp(start + delta, 0, sv.ScrollableWidth);
            if (Math.Abs(target - start) < 1) return;

            var startTicks = Stopwatch.GetTimestamp();
            const double durationSec = 0.22;

            EventHandler? tick = null;
            tick = (_, _) =>
            {
                double t = Math.Clamp((double)(Stopwatch.GetTimestamp() - startTicks) / Stopwatch.Frequency / durationSec, 0.0, 1.0);
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                sv.ScrollToHorizontalOffset(start + (target - start) * eased);
                if (t >= 1.0 || !sv.IsLoaded)
                    System.Windows.Media.CompositionTarget.Rendering -= tick;
            };
            System.Windows.Media.CompositionTarget.Rendering += tick;
        }

        private async void MediaGalleryItem_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.DataContext is not MediaGalleryItem item)
                return;

            var overlay = FindName("MediaPreviewOverlay") as Grid;
            var previewImg = FindName("MediaPreviewImage") as Image;
            var webView = FindName("TrailerWebView") as WebView2;
            var titleText = FindName("MediaPreviewTitle") as TextBlock;

            if (overlay == null) return;

            if (titleText != null)
                titleText.Text = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : (_currentFile?.Name ?? "Media Preview");

            if (!string.IsNullOrWhiteSpace(item.VideoUrl))
            {
                if (previewImg != null)
                {
                    previewImg.Source = null;
                    previewImg.Visibility = Visibility.Collapsed;
                }

                if (webView != null)
                {
                    webView.Visibility = Visibility.Visible;
                    overlay.Visibility = Visibility.Visible;

                    try
                    {
                        if (webView.CoreWebView2 == null)
                        {
                            string userDataFolder = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "SteamPluginManager",
                                "WebView2");
                            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                            await webView.EnsureCoreWebView2Async(env);
                        }

                        string safeVideoJson = System.Text.Json.JsonSerializer.Serialize(item.VideoUrl);
                        string safePosterJson = System.Text.Json.JsonSerializer.Serialize(item.ThumbnailUrl ?? string.Empty);
                        bool isHls = item.VideoUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);

                        string html = $$"""
                            <!DOCTYPE html>
                            <html>
                            <head>
                              <meta charset="utf-8" />
                              <style>
                                html, body { margin:0; padding:0; width:100%; height:100%; background:#07080C; display:flex; align-items:center; justify-content:center; overflow:hidden; font-family:Segoe UI,sans-serif; }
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
                                  if ({{(isHls ? "true" : "false")}} && window.Hls && Hls.isSupported()) {
                                    var hls = new Hls();
                                    hls.loadSource(url);
                                    hls.attachMedia(video);
                                    hls.on(Hls.Events.MANIFEST_PARSED, function() { video.play().catch(function(){}); });
                                  } else {
                                    video.src = url;
                                    video.play().catch(function(){});
                                  }
                                })();
                              </script>
                            </body>
                            </html>
                            """;

                        webView.NavigateToString(html);
                        return;
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[HZManifestDetailView] Trailer WebView2 playback error: {ex.Message}");
                    }
                }

                // Fallback: open Steam store page in external browser if WebView2 fails
                overlay.Visibility = Visibility.Collapsed;
                if (_currentFile?.AppId is int appId && appId > 0)
                {
                    try { Process.Start(new ProcessStartInfo($"https://store.steampowered.com/app/{appId}") { UseShellExecute = true }); } catch { }
                }
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.FullUrl) && previewImg != null)
            {
                if (webView != null)
                {
                    webView.Visibility = Visibility.Collapsed;
                    try { webView.CoreWebView2?.Navigate("about:blank"); } catch { }
                }

                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(item.FullUrl, UriKind.Absolute));
                    previewImg.Source = bmp;
                    previewImg.Visibility = Visibility.Visible;
                    overlay.Visibility = Visibility.Visible;
                }
                catch { }
            }
        }

        private void MediaPreviewCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void CloseMediaPreview_Click(object sender, RoutedEventArgs e)
        {
            if (FindName("MediaPreviewOverlay") is Grid overlay)
                overlay.Visibility = Visibility.Collapsed;
            if (FindName("MediaPreviewImage") is Image previewImg)
            {
                previewImg.Source = null;
                previewImg.Visibility = Visibility.Collapsed;
            }
            if (FindName("TrailerWebView") is WebView2 webView)
            {
                webView.Visibility = Visibility.Collapsed;
                try { webView.CoreWebView2?.Navigate("about:blank"); } catch { }
            }
        }

        private async Task LoadSimilarGamesAsync()
        {
            try
            {
                var currentFile = _currentFile;
                if (currentFile == null) return;

                var cached = HZManifestView.GetCachedManifestFiles();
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
                    });

                    if (cached.Count == 0)
                        cached = await SupabaseConfig.GetMostDownloadedManifestFilesAsync(500);

                    if (cached.Count > 0)
                        _similarGamesCatalog = cached;
                }

                if (cached.Count == 0 || _currentFile?.AppId != currentFile.AppId)
                    return;

                var currentGenres = (currentFile.Genre ?? string.Empty)
                    .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(g => g.Trim())
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var matches = cached
                    .Where(m => m.AppId != currentFile.AppId && !string.IsNullOrWhiteSpace(m.Name))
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
                        if (x.File.AppId.HasValue && x.File.AppId.Value > 0)
                        {
                            string? cachedPortrait = SharedHttpClient.TryGetCachedPortraitUri(x.File.AppId.Value, _thumbnailCacheFolder);
                            if (!string.IsNullOrEmpty(cachedPortrait))
                            {
                                x.File.ThumbnailPath = cachedPortrait;
                            }
                            else
                            {
                                var targetFile = x.File;
                                int targetAppId = targetFile.AppId.Value;
                                _ = Task.Run(async () =>
                                {
                                    string? downloadedUri = await SharedHttpClient.EnsurePortraitCoverCachedAsync(targetAppId, _thumbnailCacheFolder);
                                    if (!string.IsNullOrEmpty(downloadedUri))
                                    {
                                        await Dispatcher.InvokeAsync(() => targetFile.ThumbnailPath = downloadedUri);
                                    }
                                });
                            }
                        }
                        return x.File;
                    })
                    .ToList();

                if (matches.Count > 0 &&
                    _currentFile?.AppId == currentFile.AppId &&
                    FindName("SimilarGamesItems") is ItemsControl similarControl &&
                    FindName("SimilarGamesSection") is FrameworkElement similarSection)
                {
                    similarControl.ItemsSource = matches;
                    similarSection.Visibility = Visibility.Visible;
                }
            }
            catch { }
        }

        private void ApplyAgeRatingBadge(int age)
        {
            if (FindName("AgeRatingText") is not TextBlock ageText ||
                FindName("AgeRatingBadgeBorder") is not Border ageBorder)
                return;

            ageText.Text = age > 0 ? $"{age}+" : "ALL";
            if (age >= 18)
            {
                ageBorder.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x45, 0x0A, 0x0A));
                ageBorder.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44));
            }
            else
            {
                ageBorder.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1E, 0x3F, 0x1A));
                ageBorder.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0xDE, 0x80));
            }
        }

        private async Task LoadSteamRichMetadataAsync()
        {
            try
            {
                if (_currentFile?.AppId is not int appId || appId <= 0)
                    return;

                var httpClient = SharedHttpClient.Instance;

                // 1. Fetch Steam appdetails for Metacritic, Platforms, Age Rating, Screenshots & Trailers
                string detailsUrl = $"https://store.steampowered.com/api/appdetails?appids={appId}&json=1";
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var resp = await httpClient.GetAsync(detailsUrl, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(cts.Token);
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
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
                            win = platEl.TryGetProperty("windows", out var wEl) && wEl.ValueKind == System.Text.Json.JsonValueKind.True;
                            mac = platEl.TryGetProperty("mac", out var mEl) && mEl.ValueKind == System.Text.Json.JsonValueKind.True;
                            linux = platEl.TryGetProperty("linux", out var lEl) && lEl.ValueKind == System.Text.Json.JsonValueKind.True;
                        }

                        int age = 0;
                        if (dataEl.TryGetProperty("required_age", out var ageEl))
                        {
                            if (ageEl.ValueKind == System.Text.Json.JsonValueKind.Number)
                            {
                                ageEl.TryGetInt32(out age);
                            }
                            else if (ageEl.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                var ageMatch = Regex.Match(ageEl.GetString() ?? string.Empty, @"\d+");
                                if (ageMatch.Success)
                                    int.TryParse(ageMatch.Value, out age);
                            }
                        }

                        if (dataEl.TryGetProperty("content_descriptors", out var cdEl) &&
                            cdEl.TryGetProperty("ids", out var cdIdsEl) &&
                            cdIdsEl.ValueKind == System.Text.Json.JsonValueKind.Array &&
                            cdIdsEl.EnumerateArray().Any(idEl => idEl.TryGetInt32(out int id) && id == 3))
                        {
                            age = Math.Max(age, 18);
                        }

                        string? developer = null;
                        if (dataEl.TryGetProperty("developers", out var devsEl) && devsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            developer = string.Join(", ", devsEl.EnumerateArray().Select(d => d.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Take(2));
                        }

                        string? releaseDate = null;
                        if (dataEl.TryGetProperty("release_date", out var relEl) &&
                            relEl.TryGetProperty("date", out var relDateEl))
                        {
                            releaseDate = relDateEl.GetString();
                        }

                        var mediaItems = new List<MediaGalleryItem>();
                        if (dataEl.TryGetProperty("movies", out var moviesEl) && moviesEl.ValueKind == System.Text.Json.JsonValueKind.Array)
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

                                if (!string.IsNullOrWhiteSpace(thumb))
                                    mediaItems.Add(new MediaGalleryItem { Title = title, ThumbnailUrl = thumb, VideoUrl = videoUrl });
                            }
                        }

                        if (dataEl.TryGetProperty("screenshots", out var shotsEl) && shotsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            foreach (var sh in shotsEl.EnumerateArray().Take(8))
                            {
                                string thumb = sh.TryGetProperty("path_thumbnail", out var thEl) ? (thEl.GetString() ?? string.Empty) : string.Empty;
                                string full = sh.TryGetProperty("path_full", out var flEl) ? (flEl.GetString() ?? thumb) : thumb;
                                if (!string.IsNullOrWhiteSpace(thumb))
                                    mediaItems.Add(new MediaGalleryItem { ThumbnailUrl = thumb, FullUrl = full });
                            }
                        }

                        string? fetchedMinReq = null;
                        string? fetchedRecReq = null;
                        if (dataEl.TryGetProperty("pc_requirements", out var pcReqEl) && pcReqEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                        {
                            if (pcReqEl.TryGetProperty("minimum", out var minEl))
                                fetchedMinReq = SystemRequirementsEvaluator.CleanAndFormatRequirements(minEl.GetString());
                            if (pcReqEl.TryGetProperty("recommended", out var recEl))
                                fetchedRecReq = SystemRequirementsEvaluator.CleanAndFormatRequirements(recEl.GetString());
                        }

                        bool reqUpdated = false;
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (_currentFile?.AppId != appId) return;

                            if (FindName("PrimaryMetricLabel") is TextBlock mLabel &&
                                FindName("PrimaryMetricValue") is TextBlock mVal)
                            {
                                mLabel.Text = "METACRITIC SCORE";
                                mVal.Text = metacriticScore.HasValue ? metacriticScore.Value.ToString() : "-";
                            }

                            if ((!string.IsNullOrWhiteSpace(developer) || !string.IsNullOrWhiteSpace(releaseDate)) &&
                                FindName("StudioMetaGrid") is FrameworkElement studioGrid)
                            {
                                if (FindName("DeveloperDetail") is TextBlock devText)
                                    devText.Text = !string.IsNullOrWhiteSpace(developer) ? developer : "-";
                                if (FindName("ReleaseDateDetail") is TextBlock relText)
                                    relText.Text = !string.IsNullOrWhiteSpace(releaseDate) ? releaseDate : "-";
                                studioGrid.Visibility = Visibility.Visible;
                            }

                            if (FindName("PlatformWinBadge") is FrameworkElement winB)
                                winB.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
                            if (FindName("PlatformMacBadge") is FrameworkElement macB)
                                macB.Visibility = mac ? Visibility.Visible : Visibility.Collapsed;
                            if (FindName("PlatformLinuxBadge") is FrameworkElement linB)
                                linB.Visibility = linux ? Visibility.Visible : Visibility.Collapsed;

                            if (_currentFile?.IsAdult == true && age < 18)
                                age = 18;
                            ApplyAgeRatingBadge(age);

                            if (mediaItems.Count > 0 &&
                                FindName("MediaGalleryItems") is ItemsControl mgItems &&
                                FindName("MediaGallerySection") is FrameworkElement mgSection)
                            {
                                mgItems.ItemsSource = mediaItems;
                                mgSection.Visibility = Visibility.Visible;
                            }

                            if (_currentFile != null &&
                                string.IsNullOrWhiteSpace(_currentFile.MinimumRequirements) &&
                                string.IsNullOrWhiteSpace(_currentFile.RecommendedRequirements) &&
                                (!string.IsNullOrWhiteSpace(fetchedMinReq) || !string.IsNullOrWhiteSpace(fetchedRecReq)))
                            {
                                _currentFile.MinimumRequirements = fetchedMinReq;
                                _currentFile.RecommendedRequirements = fetchedRecReq;
                                reqUpdated = true;
                            }
                        });

                        if (reqUpdated && _currentFile != null)
                        {
                            _ = EvaluateAndRenderCompatibilityAsync(_currentFile, forceRefreshSpecs: false);
                        }
                    }
                }

                // 2. Fetch Steam Store review percentage summary
                string revUrl = $"https://store.steampowered.com/appreviews/{appId}?json=1&language=all&purchase_type=all";
                using var revCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var revResp = await httpClient.GetAsync(revUrl, revCts.Token);
                if (revResp.IsSuccessStatusCode)
                {
                    string revJson = await revResp.Content.ReadAsStringAsync(revCts.Token);
                    using var revDoc = System.Text.Json.JsonDocument.Parse(revJson);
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
                                if (_currentFile?.AppId != appId) return;
                                if (FindName("ReviewStarsText") is TextBlock st) st.Text = stars;
                                if (FindName("ReviewScoreValue") is TextBlock sv) sv.Text = pct.ToString();
                                if (FindName("ReviewCountText") is TextBlock rc) rc.Text = $"({total:N0})";
                                if (FindName("ReviewScorePanel") is FrameworkElement rp) rp.Visibility = Visibility.Visible;
                            });
                        }
                    }
                }
            }
            catch { }
        }

        private async Task LoadRelatedAvailabilityAsync()
        {
            if (FindName("OnlineFixAvailableBadge") is Border onlineFixBadge)
                onlineFixBadge.Visibility = Visibility.Collapsed;
            if (FindName("BypassAvailableBadge") is Border bypassBadge)
                bypassBadge.Visibility = Visibility.Collapsed;

            if (_currentFile?.AppId is not int appId || appId <= 0)
                return;

            try
            {
                var bypassFilesTask = SteamPluginManager.R2Config.ListFilesAsync(forceRefresh: false);
                var onlineFixFilesTask = SteamPluginManager.OnlineFixR2Config.ListFilesAsync("onlinefix/");
                var recordsTask = SteamPluginManager.SteamDataUpdater.GetAllRecordsAsync();

                await Task.WhenAll(new Task[] { bypassFilesTask, onlineFixFilesTask, recordsTask });
                var records = recordsTask.Result;

                int? ResolveAppId(string key)
                {
                    string fileName = Path.GetFileName(key);
                    int? parsedAppId = SteamPluginManager.SteamManifestHelper.ExtractAppIdFromFilename(fileName);
                    var metadata = records.FirstOrDefault(record =>
                        (parsedAppId.HasValue && record.AppId == parsedAppId.Value) ||
                        string.Equals(record.FileName, fileName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(record.FileName, key, StringComparison.OrdinalIgnoreCase));

                    return metadata?.AppId > 0 ? metadata.AppId : parsedAppId;
                }

                bool hasBypass = bypassFilesTask.Result.Any(file =>
                    file.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    ResolveAppId(file.Key) == appId);
                bool hasOnlineFix = onlineFixFilesTask.Result.Any(file => ResolveAppId(file.Key) == appId);

                if (_currentFile?.AppId != appId)
                    return;

                if (FindName("OnlineFixAvailableBadge") is Border onlineFixStatus)
                    onlineFixStatus.Visibility = hasOnlineFix ? Visibility.Visible : Visibility.Collapsed;
                if (FindName("BypassAvailableBadge") is Border bypassStatus)
                    bypassStatus.Visibility = hasBypass ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error checking Online Fix/Bypass availability: {ex.Message}");
            }
        }

        private async Task LoadTrainerAvailabilityAsync(string gameName, int? appId)
        {
            _trainerCheckCts?.Cancel();
            _trainerCheckCts?.Dispose();
            var cts = new CancellationTokenSource();
            _trainerCheckCts = cts;
            _currentTrainers = new();

            if (FindName("TrainerButton") is Button trainerButton)
            {
                trainerButton.Visibility = Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(gameName) && !string.Equals(gameName, "Unknown Game", StringComparison.OrdinalIgnoreCase))
                {
                    trainerButton.Content = "CHECKING TRAINER...";
                    trainerButton.IsEnabled = false;
                    trainerButton.ToolTip = "Checking FLiNG & H4xMod for available trainers...";
                    trainerButton.Visibility = Visibility.Visible;
                }
            }

            if (string.IsNullOrWhiteSpace(gameName) || string.Equals(gameName, "Unknown Game", StringComparison.OrdinalIgnoreCase))
                return;

            var flingTask = FlingTrainerService.FindTrainerForGameAsync(gameName, cts.Token);
            var h4xTask = H4xModTrainerService.FindTrainersForGameAsync(gameName, cts.Token);
            await Task.WhenAll(flingTask, h4xTask);

            if (cts.IsCancellationRequested || _currentFile?.AppId != appId)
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

            if (FindName("TrainerButton") is Button btn)
            {
                if (matches.Count > 0)
                {
                    _currentTrainers = matches;
                    var sources = string.Join(", ", matches.Select(m => m.SourceName).Distinct(StringComparer.OrdinalIgnoreCase));
                    btn.Content = "TRAINER";
                    btn.IsEnabled = true;
                    btn.ToolTip = $"Download Trainer ({sources})";
                    btn.Visibility = Visibility.Visible;
                }
                else
                {
                    btn.Visibility = Visibility.Collapsed;
                }
            }
        }

        private async void TrainerButton_Click(object sender, RoutedEventArgs e)
        {
            var trainers = _currentTrainers;
            if (trainers == null || trainers.Count == 0)
                return;

            var btn = FindName("TrainerButton") as Button;
            if (btn != null)
            {
                btn.IsEnabled = false;
                btn.Content = "CHECKING...";
            }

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

                var picker = new SteamPluginManager.UI.Dialogs.TrainerPickerDialog(_currentFile?.Name ?? trainers[0].Title, allVersions)
                {
                    Owner = Window.GetWindow(this)
                };

                if (picker.ShowDialog() != true || picker.SelectedVersion == null)
                    return;

                var chosen = picker.SelectedVersion;
                string suggestedFileName = !string.IsNullOrWhiteSpace(chosen.FileNameHint)
                    ? chosen.FileNameHint
                    : await FlingTrainerService.GetSuggestedFileNameAsync(
                        chosen.DownloadUrl,
                        chosen.Title,
                        chosen.RefererUrl);

                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = $"Save {chosen.SourceName} Trainer",
                    FileName = suggestedFileName,
                    DefaultExt = Path.GetExtension(suggestedFileName),
                    Filter = "Trainer Files (*.exe;*.zip;*.rar;*.7z)|*.exe;*.zip;*.rar;*.7z|All Files (*.*)|*.*",
                    InitialDirectory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Downloads")
                };

                if (saveDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
                    return;

                if (btn != null)
                    btn.Content = "DOWNLOADING...";

                await FlingTrainerService.DownloadTrainerToFileAsync(
                    chosen.DownloadUrl,
                    saveDialog.FileName,
                    chosen.RefererUrl);

                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{saveDialog.FileName}\"") { UseShellExecute = true });
                ModernMessageBox.Show(
                    $"Trainer downloaded to:\n{saveDialog.FileName}\n\nNote: If Windows Defender flags the trainer, restore/allow it manually before running/extracting.",
                    "Trainer Downloaded",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Trainer download failed: {ex.Message}");
                ModernMessageBox.Show(
                    $"Failed to download trainer directly ({ex.Message}). Opening trainer page in browser.",
                    "Trainer Download",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Process.Start(new ProcessStartInfo(trainers[0].PostUrl) { UseShellExecute = true });
            }
            finally
            {
                if (btn != null)
                {
                    btn.IsEnabled = true;
                    btn.Content = "TRAINER";
                }
            }
        }

        private async Task LoadBannerAsync()
        {
            try
            {
                if (_currentFile?.AppId == null || _currentFile.AppId <= 0)
                    return;

                int appId = _currentFile.AppId.Value;
                var (cachedHero, cachedLogo) = SharedHttpClient.TryGetCachedHeroAndLogoPaths(appId, _thumbnailCacheFolder);

                if (cachedHero != null)
                    ApplyHeroImageFromFile(cachedHero, "GameThumbnail");
                if (cachedLogo != null)
                    ApplyHeroImageFromFile(cachedLogo, "GameLogoWatermark", showElement: true);

                bool hasHighResHero = SharedHttpClient.IsHighResHeroCachePath(cachedHero);
                if (hasHighResHero && cachedLogo != null)
                    return;

                string? heroPath = hasHighResHero
                    ? cachedHero
                    : await SharedHttpClient.EnsureHeroCachedAsync(appId, _thumbnailCacheFolder);
                string? logoPath = cachedLogo ?? await SharedHttpClient.EnsureLogoCachedAsync(appId, _thumbnailCacheFolder);
                if (_currentFile?.AppId != appId)
                    return;

                if (heroPath != null && heroPath != cachedHero)
                    ApplyHeroImageFromFile(heroPath, "GameThumbnail");
                if (logoPath != null && logoPath != cachedLogo)
                    ApplyHeroImageFromFile(logoPath, "GameLogoWatermark", showElement: true);
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] LoadBannerAsync error: {ex.Message}");
            }
        }

        private void ApplyHeroImageFromFile(string filePath, string imageName, bool showElement = false)
        {
            try
            {
                var bitmap = SharedHttpClient.LoadFrozenBitmap(filePath);
                if (bitmap == null) return;

                Dispatcher.InvokeAsync(() =>
                {
                    if (FindName(imageName) is Image img)
                    {
                        img.Source = bitmap;
                        if (showElement)
                            img.Visibility = Visibility.Visible;
                    }
                });
            }
            catch { }
        }

        private void UpdateAddToLibraryButton()
        {
            try
            {
                if (_currentFile == null || _currentFile.AppId == null || _currentFile.AppId == 0)
                    return;

                bool isInLibrary = CheckLuaFileExists(_currentFile.AppId.Value);

                if (FindName("AddToLibraryButton") is Button addBtn)
                {
                    if (isInLibrary)
                    {
                        addBtn.Content = "ON YOUR LIBRARY";
                        addBtn.IsEnabled = false;
                    }
                    else
                    {
                        addBtn.Content = "ADD TO LIBRARY";
                        addBtn.IsEnabled = true;
                    }
                }

                if (FindName("DeleteFilesButton") is Button deleteBtn)
                {
                    deleteBtn.Visibility = isInLibrary ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error updating button state: {ex.Message}");
            }
        }

        private bool CheckLuaFileExists(int appId)
        {
            try
            {
                // Get Steam path - usually at Program Files/Steam or user defined
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrEmpty(steamPath))
                {
                    Logger.Log("[HZManifestDetailView] Steam path not found");
                    return false;
                }

                // Build path to st-plugin folder
                string pluginPath = System.IO.Path.Combine(steamPath, "config", "stplug-in");
                if (!Directory.Exists(pluginPath))
                {
                    Logger.Log($"[HZManifestDetailView] Plugin folder not found at {pluginPath}");
                    return false;
                }

                // Check if lua file with AppId name exists (e.g., "123456.lua")
                string luaFilePath = System.IO.Path.Combine(pluginPath, $"{appId}.lua");
                bool exists = File.Exists(luaFilePath);

                Logger.Log($"[HZManifestDetailView] Checking lua file: {luaFilePath} - {(exists ? "FOUND" : "NOT FOUND")}");
                return exists;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error checking lua file: {ex.Message}");
                return false;
            }
        }

        private async void AddToLibrary_Click(object sender, RoutedEventArgs e)
            => await ApplyManifestAsync();

        public async Task ApplyManifestAsync()
        {
            try
            {
                if (_currentFile == null)
                {
                    ModernMessageBox.Show("No file selected", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                // Validate file data
                if (_currentFile.AppId == null || _currentFile.AppId == 0)
                {
                    ShowLoadingState(false);
                    Logger.Log($"[HZManifestDetailView] AppId is invalid for {_currentFile.Name}");
                    if (FindName("AddToLibraryButton") is Button btn2)
                        btn2.IsEnabled = true;
                    return;
                }

                if (!_currentFile.IsFolderStorage && string.IsNullOrEmpty(_currentFile.FileUrl))
                {
                    ShowLoadingState(false);
                    Logger.Log($"[HZManifestDetailView] FileUrl is empty for {_currentFile.Name} and storage type is not folder");
                    if (FindName("AddToLibraryButton") is Button btn)
                        btn.IsEnabled = true;
                    return;
                }

                if (_currentFile.IsFolderStorage && string.IsNullOrWhiteSpace(_currentFile.FolderPath) && string.IsNullOrWhiteSpace(_currentFile.FileName) && !_currentFile.AppId.HasValue)
                {
                    ShowLoadingState(false);
                    Logger.Log($"[HZManifestDetailView] Folder storage manifest is missing folder path and filename: {_currentFile.Name}");
                    if (FindName("AddToLibraryButton") is Button btn)
                        btn.IsEnabled = true;
                    return;
                }

                // Disable button during operation
                if (FindName("AddToLibraryButton") is Button addBtn)
                    addBtn.IsEnabled = false;

                // Show loading indicator
                ConfigureOverlayForAddToLibrary();
                ShowLoadingState(true, "Verifying manifest availability...", "Connecting to repository storage...");
                UpdateProgressStep(1);

                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.SetProgress(0, 100, true);
                }

                Logger.Log($"[HZManifestDetailView] Starting add to library process for: {_currentFile.Name} (AppID: {_currentFile.AppId})");
                Logger.Log($"[HZManifestDetailView] StorageType: '{_currentFile.StorageType}', FolderPath raw: '{_currentFile.FolderPath}', FileName: '{_currentFile.FileName}'");

                // Pre-check: Verify file or folder storage is accessible before starting download
                Logger.Log($"[HZManifestDetailView] Pre-check: Verifying file availability...");
                bool storageAccessible = false;
                string folderPath = ResolveFolderPath();

                if (_currentFile.IsFolderStorage)
                {
                    Logger.Log($"[HZManifestDetailView] Checking folder storage: '{folderPath}'");
                    storageAccessible = await VerifyFolderAvailabilityAsync(folderPath);

                    // Fallback 1: If folder check failed, try checking FileUrl if provided
                    if (!storageAccessible && !string.IsNullOrWhiteSpace(_currentFile.FileUrl))
                    {
                        Logger.Log($"[HZManifestDetailView] Folder check returned false, trying FileUrl fallback: {_currentFile.FileUrl}");
                        if (await VerifyUrlAsync(_currentFile.FileUrl))
                        {
                            storageAccessible = true;
                            _currentFile.StorageType = "zip";
                        }
                    }

                    // Fallback 2: Check candidate single file URL (e.g. {appId}.zip)
                    if (!storageAccessible && _currentFile.AppId.HasValue)
                    {
                        string candidateZipUrl = $"{SupabaseConfig.SupabaseUrl}/storage/v1/object/public/{SupabaseConfig.StorageBucketName}/{_currentFile.AppId.Value}.zip";
                        Logger.Log($"[HZManifestDetailView] Trying candidate zip URL: {candidateZipUrl}");
                        if (await VerifyUrlAsync(candidateZipUrl))
                        {
                            storageAccessible = true;
                            _currentFile.StorageType = "zip";
                            _currentFile.FileUrl = candidateZipUrl;
                            _currentFile.FileName = $"{_currentFile.AppId.Value}.zip";
                        }
                    }
                }
                else
                {
                    // Check URL first if available
                    if (!string.IsNullOrWhiteSpace(_currentFile.FileUrl))
                    {
                        storageAccessible = await VerifyUrlAsync(_currentFile.FileUrl);
                    }

                    // Fallback 1: If URL check failed or FileUrl was empty, check folder storage
                    if (!storageAccessible && !string.IsNullOrWhiteSpace(folderPath))
                    {
                        Logger.Log($"[HZManifestDetailView] URL check failed/empty, trying folder fallback: {folderPath}");
                        if (await VerifyFolderAvailabilityAsync(folderPath))
                        {
                            storageAccessible = true;
                            _currentFile.StorageType = "folder";
                            _currentFile.FolderPath = folderPath;
                        }
                    }

                    // Fallback 2: Check standard public storage archive URL (e.g. {appId}.zip)
                    if (!storageAccessible && _currentFile.AppId.HasValue)
                    {
                        string candidateZipUrl = $"{SupabaseConfig.SupabaseUrl}/storage/v1/object/public/{SupabaseConfig.StorageBucketName}/{_currentFile.AppId.Value}.zip";
                        Logger.Log($"[HZManifestDetailView] Trying candidate zip URL: {candidateZipUrl}");
                        if (await VerifyUrlAsync(candidateZipUrl))
                        {
                            storageAccessible = true;
                            _currentFile.FileUrl = candidateZipUrl;
                            _currentFile.FileName = $"{_currentFile.AppId.Value}.zip";
                        }
                    }
                }

                // Fallback 3: If still not accessible and appId exists, do check on folder "{appId}/"
                if (!storageAccessible && _currentFile.AppId.HasValue)
                {
                    string appIdFolderPath = $"{_currentFile.AppId.Value}/";
                    if (!string.Equals(appIdFolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Log($"[HZManifestDetailView] Trying AppId folder fallback: {appIdFolderPath}");
                        if (await VerifyFolderAvailabilityAsync(appIdFolderPath))
                        {
                            storageAccessible = true;
                            _currentFile.StorageType = "folder";
                            _currentFile.FolderPath = appIdFolderPath;
                            folderPath = appIdFolderPath;
                        }
                    }
                }

                if (!storageAccessible)
                {
                    Logger.Log($"[HZManifestDetailView] File storage is not accessible: {_currentFile.FileUrl}");

                    // Show error notification
                    ShowResultNotification(false, $"✗ File not available in storage.\n\nPlease contact administrator.");
                    await Task.Delay(1500);

                    // Hide loading state and re-enable button on error
                    ShowLoadingState(false);
                    if (FindName("AddToLibraryButton") is Button btn3)
                        btn3.IsEnabled = true;
                    Logger.Log($"[HZManifestDetailView] ✓ Overlay hidden on URL verification error");
                    return;
                }

                Logger.Log($"[HZManifestDetailView] ✓ Storage is accessible, proceeding with download");
                UpdateProgressStep(2);
                if (modal != null)
                {
                    modal.SetProgress(20, 100, true);
                }

                // Step 2: Download file or folder contents
                string downloadedFilePath;
                IEnumerable<string>? downloadedFiles = null;
                bool directLibrarySave = false;

                if (_currentFile.IsFolderStorage)
                {
                    string activeFolderPath = ResolveFolderPath();
                    if (string.IsNullOrWhiteSpace(activeFolderPath) && _currentFile.AppId.HasValue)
                        activeFolderPath = $"{_currentFile.AppId.Value}/";

                    Logger.Log($"[HZManifestDetailView] Step 2: Downloading folder contents from {activeFolderPath}");
                    ShowLoadingState(true, $"Downloading files for AppID {_currentFile.AppId}...", "Retrieving folder items from Supabase...");
                    var downloadResult = await DownloadFolderStorageAsync(activeFolderPath, _currentFile.AppId.Value);
                    downloadedFilePath = downloadResult.Path;
                    downloadedFiles = downloadResult.DownloadedFiles;
                    directLibrarySave = downloadResult.DirectToLibrary;
                }
                else
                {
                    Logger.Log($"[HZManifestDetailView] Step 2: Downloading from {_currentFile.FileUrl}");
                    ShowLoadingState(true, $"Downloading '{_currentFile.FileName}'...", "Retrieving archive package...");
                    downloadedFilePath = await DownloadFileAsync(_currentFile.FileUrl, _currentFile.FileName);
                }

                if (string.IsNullOrEmpty(downloadedFilePath) || !Directory.Exists(downloadedFilePath) && !File.Exists(downloadedFilePath))
                {
                    Logger.Log($"[HZManifestDetailView] Download failed for {_currentFile.Name}");
                    ShowResultNotification(false, "✗ Failed to download file.\n\nPlease try again.");
                    await Task.Delay(1500);
                    ShowLoadingState(false);
                    if (FindName("AddToLibraryButton") is Button btn) btn.IsEnabled = true;
                    return;
                }
                Logger.Log($"[HZManifestDetailView] ✓ Downloaded to: {downloadedFilePath}");
                UpdateProgressStep(3);
                if (modal != null)
                {
                    modal.SetProgress(50, 100, true);
                }

                // Step 3: Extract file or folder contents
                Logger.Log($"[HZManifestDetailView] Step 3: Extracting file");
                ShowLoadingState(true, "Extracting package contents...", "Unpacking Lua and manifest files...");
                string extractedFolderPath = await ExtractFileAsync(downloadedFilePath);

                if (string.IsNullOrEmpty(extractedFolderPath) || !Directory.Exists(extractedFolderPath))
                {
                    Logger.Log($"[HZManifestDetailView] Extraction failed for {_currentFile.Name}");
                    ShowResultNotification(false, "✗ Failed to extract file.\n\nFile may be corrupted.");
                    await Task.Delay(1500);
                    ShowLoadingState(false);
                    if (FindName("AddToLibraryButton") is Button btn) btn.IsEnabled = true;
                    return;
                }
                Logger.Log($"[HZManifestDetailView] ✓ Extracted to: {extractedFolderPath}");
                UpdateProgressStep(4);
                if (modal != null)
                {
                    modal.SetProgress(75, 100, false);
                }

                // Step 3.5: Parse DLC data from lua file and store to database
                Logger.Log($"[HZManifestDetailView] Step 3.5: Parsing DLC data from lua file");
                ShowLoadingState(true, "Parsing DLC data...", "Cataloging DLC expansions...");
                try
                {
                    await StoreDlcDataAsync(extractedFolderPath, _currentFile.AppId.Value, downloadedFiles);
                }
                catch (Exception ex)
                {
                    Logger.Log($"[HZManifestDetailView] DLC parsing/storage warning: {ex.Message}");
                }

                // Step 4: Move to st-plugin folder if needed
                bool moveSuccess = true;
                if (!directLibrarySave)
                {
                    Logger.Log($"[HZManifestDetailView] Step 4: Moving to Steam st-plugin folder");
                    ShowLoadingState(true, "Registering in Steam...", "Deploying files to stplug-in directory...");
                    moveSuccess = await MoveToLibraryAsync(extractedFolderPath, _currentFile.AppId.Value);
                }
                else
                {
                    Logger.Log($"[HZManifestDetailView] Direct library save completed, skipping MoveToLibraryAsync");
                }

                if (!moveSuccess)
                {
                    Logger.Log($"[HZManifestDetailView] Move failed for {_currentFile.Name}");
                    ShowResultNotification(false, "✗ Failed to move files to library.\n\nCheck Steam path settings.");
                    await Task.Delay(1500);
                    ShowLoadingState(false);
                    if (FindName("AddToLibraryButton") is Button btn) btn.IsEnabled = true;
                    return;
                }
                Logger.Log($"[HZManifestDetailView] ✓ Successfully moved to library");

                UpdateProgressStep(4, true);
                if (modal != null)
                {
                    modal.SetProgress(100, 100, false);
                    modal.UpdateStatus("Registration complete!", "Manifest and Lua registered in Steam.");
                }

                bool downloadCountUpdated = await SteamPluginManager.SupabaseConfig.IncrementDownloadCountAsync(
                    _currentFile.Id,
                    _currentFile.AppId,
                    _currentFile.FileName);
                Logger.Log($"[HZManifestDetailView] Download count update {(downloadCountUpdated ? "succeeded" : "failed")} for {_currentFile.Name}");

                if (downloadCountUpdated)
                {
                    var latestDownloadCount = await global::SteamPluginManager.SupabaseConfig.GetDownloadCountAsync(
                        _currentFile.Id,
                        _currentFile.AppId,
                        _currentFile.FileName);

                    if (latestDownloadCount.HasValue)
                    {
                        _currentFile.DownloadCount = latestDownloadCount.Value;
                        if (FindName("DownloadCountDetailText") is TextBlock downloadCountText)
                            downloadCountText.Text = $"Downloads: {latestDownloadCount.Value}";
                    }

                    await HZManifestView.RefreshActiveManifestViewAsync(forceRefresh: true);
                }

                // Clean up temp files
                try
                {
                    if (!_currentFile.IsFolderStorage && File.Exists(downloadedFilePath))
                    {
                        File.Delete(downloadedFilePath);
                        Logger.Log($"[HZManifestDetailView] Cleaned up downloaded file");
                    }
                    if (!_currentFile.IsFolderStorage && Directory.Exists(extractedFolderPath))
                    {
                        Directory.Delete(extractedFolderPath, true);
                        Logger.Log($"[HZManifestDetailView] Cleaned up extracted folder");
                    }
                }
                catch (Exception cleanupEx)
                {
                    Logger.Log($"[HZManifestDetailView] Warning: Cleanup failed: {cleanupEx.Message}");
                }

                await Task.Delay(800);

                // Hide overlay - use Dispatcher to ensure it renders
                Dispatcher.Invoke(() =>
                {
                    ShowResultNotification(true, $"✓ Successfully added '{_currentFile.Name}' to your library!");
                    Logger.Log($"[HZManifestDetailView] ✓ Showing success notification");
                });

                // Wait for user to see the result
                await Task.Delay(1500);

                if (FindName("AddToLibraryButton") is Button btnSuccess)
                    btnSuccess.IsEnabled = true;

                // Hide the overlay
                ShowLoadingState(false);
                Logger.Log($"[HZManifestDetailView] ✓ Successfully added to library: {_currentFile.Name}");
                Logger.Log($"[HZManifestDetailView] ✓ Successfully added to library: {_currentFile.Name}");

                // Refresh the game library view to show the newly added game
                Logger.Log($"[HZManifestDetailView] === STARTING GAME LIBRARY REFRESH ===");
                try
                {
                    Logger.Log($"[HZManifestDetailView] Getting MainWindow instance...");

                    // Method 1: Try to get from Application.Current.MainWindow
                    var mainWindow = Application.Current.MainWindow as MainWindow;
                    mainWindow ??= DataContext as MainWindow;
                    Logger.Log($"[HZManifestDetailView] MainWindow from Application.Current.MainWindow: {(mainWindow != null ? "FOUND" : "NULL")}");

                    if (mainWindow == null)
                    {
                        // Method 2: Try to get from window owner chain
                        var currentWindow = Window.GetWindow(this);
                        Logger.Log($"[HZManifestDetailView] Current window: {currentWindow?.GetType().Name}");

                        // Walk up the window ownership chain
                        while (currentWindow != null && !(currentWindow is MainWindow))
                        {
                            if (currentWindow is MainShell mainShell)
                            {
                                Logger.Log($"[HZManifestDetailView] Found MainShell, trying to get MainWindow from its DataContext...");
                                mainWindow = mainShell.DataContext as MainWindow;
                                break;
                            }
                            currentWindow = currentWindow.Owner;
                        }

                        if (currentWindow is MainWindow mw)
                        {
                            mainWindow = mw;
                        }
                    }

                    Logger.Log($"[HZManifestDetailView] MainWindow instance: {(mainWindow != null ? "FOUND" : "NULL")}");

                    if (mainWindow != null)
                    {
                        // Get the plugin path and verify the lua file exists before refreshing
                        string steamPath = SteamHelper.GetSteamPath();
                        string pluginPath = System.IO.Path.Combine(steamPath, "config", "stplug-in");
                        string targetLuaFile = System.IO.Path.Combine(pluginPath, $"{_currentFile.AppId.Value}.lua");

                        Logger.Log($"[HZManifestDetailView] Target Lua file: {targetLuaFile}");

                        // Wait and verify that the file actually exists on disk
                        int retryCount = 0;
                        int maxRetries = 10; // Maximum 5 seconds (10 * 500ms)
                        while (!File.Exists(targetLuaFile) && retryCount < maxRetries)
                        {
                            Logger.Log($"[HZManifestDetailView] Waiting for lua file to appear on disk... (attempt {retryCount + 1}/{maxRetries})");
                            await Task.Delay(500);
                            retryCount++;
                        }

                        if (!File.Exists(targetLuaFile))
                        {
                            Logger.Log($"[HZManifestDetailView] WARNING: Lua file still not found after waiting: {targetLuaFile}");
                        }
                        else
                        {
                            Logger.Log($"[HZManifestDetailView] ✓ Lua file confirmed on disk after {retryCount * 500}ms");
                        }

                        Logger.Log($"[HZManifestDetailView] === CALLING mainWindow.RefreshGameList() ===");
                        mainWindow.RefreshGameList();
                        Logger.Log($"[HZManifestDetailView] ✓ mainWindow.RefreshGameList() completed");

                        // Also refresh the GameLibraryView if the shell is active and currently showing it
                        WindowNavigator.RefreshGameLibraryView();
                        Logger.Log($"[HZManifestDetailView] WindowNavigator.RefreshGameLibraryView() called");

                        // Also refresh the GameLibraryView collection view explicitly if it's currently shown
                        // Try to find GameLibraryView in MainShell ContentArea
                        Logger.Log($"[HZManifestDetailView] Attempting to refresh GameLibraryView if visible...");
                        if (mainWindow.Owner is MainShell mainShell)
                        {
                            Logger.Log($"[HZManifestDetailView] MainShell found");
                            var contentArea = mainShell.FindName("ContentArea") as ContentControl;
                            if (contentArea != null)
                            {
                                Logger.Log($"[HZManifestDetailView] ContentArea found, Content type: {contentArea.Content?.GetType().Name}");
                                if (contentArea.Content is GameLibraryView gameLibraryView)
                                {
                                    Logger.Log($"[HZManifestDetailView] GameLibraryView is currently visible, refreshing it");
                                    gameLibraryView.RefreshCollectionView();
                                    Logger.Log($"[HZManifestDetailView] ✓ GameLibraryView UI refreshed");

                                    // Log the addition to activity log
                                    string appIdStr = _currentFile.AppId.HasValue ? $" (AppID: {_currentFile.AppId})" : "";
                                    gameLibraryView.UpdateActivityLog($"Added '{_currentFile.Name}' to library{appIdStr}");
                                    Logger.Log($"[HZManifestDetailView] ✓ Activity log updated");
                                }
                                else
                                {
                                    Logger.Log($"[HZManifestDetailView] GameLibraryView not currently visible, refresh will occur when user navigates to it");
                                }
                            }
                            else
                            {
                                Logger.Log($"[HZManifestDetailView] ContentArea not found in MainShell");
                            }
                        }
                        else
                        {
                            Logger.Log($"[HZManifestDetailView] MainShell not found as MainWindow.Owner");
                        }
                    }
                    else
                    {
                        Logger.Log($"[HZManifestDetailView] ERROR: MainWindow is NULL, cannot refresh game library");
                    }
                }
                catch (Exception refreshEx)
                {
                    Logger.Log($"[HZManifestDetailView] EXCEPTION in refresh block: {refreshEx.Message}");
                    Logger.Log($"[HZManifestDetailView] Stack trace: {refreshEx.StackTrace}");
                }

                // Update button state
                UpdateAddToLibraryButton();
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Add to library error: {ex.Message}");
                Logger.Log($"[HZManifestDetailView] Stack trace: {ex.StackTrace}");

                // Show error notification
                ShowResultNotification(false, $"✗ Error: {ex.Message}");
                await Task.Delay(1500); // Wait for user to see the error

                // Hide loading state and re-enable button on error
                ShowLoadingState(false);
                if (FindName("AddToLibraryButton") is Button btnError)
                    btnError.IsEnabled = true;
            }
        }

        private async Task<bool> VerifyUrlAsync(string fileUrl)
        {
            try
            {
                Logger.Log($"[HZManifestDetailView] Verifying URL: {fileUrl}");

                var httpClient = SharedHttpClient.Instance;
                if (!httpClient.DefaultRequestHeaders.Contains("User-Agent"))
                {
                    httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
                }
                {
                    // Try HEAD first, then fallback to GET if HEAD doesn't work
                    var headRequest = new HttpRequestMessage(HttpMethod.Head, fileUrl);
                    var headResponse = await httpClient.SendAsync(headRequest);

                    Logger.Log($"[HZManifestDetailView] HEAD request status: HTTP {(int)headResponse.StatusCode}");

                    if (headResponse.IsSuccessStatusCode)
                    {
                        return true;
                    }

                    // If HEAD fails with 405 (Method Not Allowed) or 404, try GET
                    if (headResponse.StatusCode == System.Net.HttpStatusCode.MethodNotAllowed ||
                        headResponse.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        Logger.Log($"[HZManifestDetailView] HEAD failed, trying GET request...");

                        var getRequest = new HttpRequestMessage(HttpMethod.Get, fileUrl);
                        var getResponse = await httpClient.SendAsync(getRequest);

                        Logger.Log($"[HZManifestDetailView] GET request status: HTTP {(int)getResponse.StatusCode}");

                        if (getResponse.IsSuccessStatusCode)
                        {
                            // Read a small portion to verify file exists
                            var content = await getResponse.Content.ReadAsByteArrayAsync();
                            Logger.Log($"[HZManifestDetailView] File verified: {content?.Length} bytes");
                            return content != null && content.Length > 0;
                        }
                    }

                    return false;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] URL verification error: {ex.Message}");
                return false;
            }
        }

        private async Task<string> DownloadFileAsync(string fileUrl, string fileName)
        {
            try
            {
                // Create temp folder in AppData
                string tempFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SteamPluginManager", "Downloads");

                Directory.CreateDirectory(tempFolder);
                string filePath = Path.Combine(tempFolder, fileName);

                Logger.Log($"[HZManifestDetailView] Downloading: {fileUrl}");
                Logger.Log($"[HZManifestDetailView] Target: {filePath}");

                var httpClient = SharedHttpClient.Instance;
                if (!httpClient.DefaultRequestHeaders.Contains("User-Agent"))
                {
                    httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
                }
                {
                    // Downloading file

                    var response = await httpClient.GetAsync(fileUrl);

                    // Log detailed error info for debugging
                    if (!response.IsSuccessStatusCode)
                    {
                        Logger.Log($"[HZManifestDetailView] Download failed: HTTP {(int)response.StatusCode}");
                        Logger.Log($"[HZManifestDetailView] Content Type: {response.Content.Headers.ContentType}");

                        // Try to read response content for error details
                        try
                        {
                            string errorContent = await response.Content.ReadAsStringAsync();
                            if (!string.IsNullOrEmpty(errorContent) && errorContent.Length < 500)
                            {
                                Logger.Log($"[HZManifestDetailView] Response: {errorContent}");
                            }
                        }
                        catch { }

                        // If 404, file doesn't exist in bucket
                        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                        {
                            throw new Exception($"File not found in Supabase storage bucket. URL: {fileUrl}");
                        }

                        // If 403, might need authentication or different access
                        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        {
                            throw new Exception($"Access denied to file. The bucket might require authentication.");
                        }

                        throw new Exception($"Download failed with HTTP {(int)response.StatusCode}");
                    }

                    using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await response.Content.CopyToAsync(fileStream);
                    }
                }

                // Verify file was created and has content
                if (!File.Exists(filePath))
                {
                    throw new Exception("File was not created after download");
                }

                var fileInfo = new FileInfo(filePath);
                if (fileInfo.Length == 0)
                {
                    throw new Exception("Downloaded file is empty");
                }

                Logger.Log($"[HZManifestDetailView] ✓ Download complete: {filePath} ({fileInfo.Length} bytes)");
                return filePath;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Download error: {ex.Message}");
                throw;
            }
        }

        private async Task<string> ExtractFileAsync(string filePath)
        {
            try
            {
                if (_currentFile?.IsFolderStorage == true && Directory.Exists(filePath))
                {
                    Logger.Log($"[HZManifestDetailView] Folder storage detected, skipping extraction: {filePath}");
                    return filePath;
                }

                Logger.Log($"[HZManifestDetailView] Extracting: {filePath}");

                // Create extraction folder
                string extractFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SteamPluginManager", "Extracts",
                    Path.GetFileNameWithoutExtension(filePath));

                if (Directory.Exists(extractFolder))
                {
                    Directory.Delete(extractFolder, true);
                }
                Directory.CreateDirectory(extractFolder);

                // Extract zip file
                await Task.Run(() =>
                {
                    try
                    {
                        using (var archive = System.IO.Compression.ZipFile.OpenRead(filePath))
                        {
                            foreach (var entry in archive.Entries)
                            {
                                string entryPath = Path.Combine(extractFolder, entry.FullName);
                                string entryDir = Path.GetDirectoryName(entryPath);

                                // Create directory if it doesn't exist
                                if (!string.IsNullOrEmpty(entryDir) && !Directory.Exists(entryDir))
                                {
                                    Directory.CreateDirectory(entryDir);
                                }

                                // Extract file if it's not a directory
                                if (!entry.FullName.EndsWith("/") && !entry.FullName.EndsWith("\\"))
                                {
                                    entry.ExtractToFile(entryPath, overwrite: true);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[HZManifestDetailView] ZipFile extraction error: {ex.Message}");
                        throw;
                    }
                });

                Logger.Log($"[HZManifestDetailView] ✓ Extraction complete: {extractFolder}");
                return extractFolder;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Extract error: {ex.Message}");
                throw;
            }
        }

        private async Task<bool> MoveToLibraryAsync(string extractedFolderPath, int appId)
        {
            try
            {
                // Get Steam path
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrEmpty(steamPath))
                {
                    Logger.Log("[HZManifestDetailView] Steam path not found");
                    throw new Exception("Steam installation path not found");
                }

                // Build path to st-plugin, lua, and depot cache folders
                string pluginPath = Path.Combine(steamPath, "config", "stplug-in");
                string luaPath = Path.Combine(steamPath, "config", "lua");
                string depotCachePath = Path.Combine(steamPath, "depotcache");
                string depotCachePathOld = Path.Combine(steamPath, "config", "depotcache");

                // Create folders if they don't exist
                if (!Directory.Exists(pluginPath))
                {
                    Logger.Log($"[HZManifestDetailView] Plugin folder not found, creating: {pluginPath}");
                    Directory.CreateDirectory(pluginPath);
                }

                if (!Directory.Exists(luaPath))
                {
                    Logger.Log($"[HZManifestDetailView] Lua folder not found, creating: {luaPath}");
                    Directory.CreateDirectory(luaPath);
                }

                if (!Directory.Exists(depotCachePath))
                {
                    Logger.Log($"[HZManifestDetailView] Depot cache folder not found, creating: {depotCachePath}");
                    Directory.CreateDirectory(depotCachePath);
                }

                if (!Directory.Exists(depotCachePathOld))
                {
                    Logger.Log($"[HZManifestDetailView] Old depot cache folder not found, creating: {depotCachePathOld}");
                    Directory.CreateDirectory(depotCachePathOld);
                }

                Logger.Log($"[HZManifestDetailView] Target plugin path: {pluginPath}");
                Logger.Log($"[HZManifestDetailView] Target depot cache paths: {depotCachePath} and {depotCachePathOld}");

                // Resolve latest lock status before deploying so recent admin toggles apply immediately.
                bool isVersionLocked = await SupabaseConfig.GetVersionLockedAsync(appId)
                    ?? (_currentFile?.IsVersionLocked == true);

                // Copy files to library
                await Task.Run(() =>
                {
                    try
                    {
                        bool luaFileCopied = false;
                        bool manifestFileCopied = false;

                        var manifestFiles = Directory.GetFiles(extractedFolderPath, "*.manifest", SearchOption.AllDirectories);
                        bool hasManifestFiles = manifestFiles.Length > 0;
                        bool stripSetManifestId = !hasManifestFiles && !isVersionLocked;

                        // Find and copy lua files to st-plugin folder
                        var luaFiles = Directory.GetFiles(extractedFolderPath, "*.lua", SearchOption.AllDirectories);
                        if (luaFiles.Length > 0)
                        {
                            // Use the first lua file found
                            string sourceLuaFile = luaFiles[0];
                            string targetLuaFile = Path.Combine(pluginPath, $"{appId}.lua");
                            string targetLuaFileOld = Path.Combine(luaPath, $"{appId}.lua");

                            Logger.Log($"[HZManifestDetailView] Copying lua file: {sourceLuaFile} -> {targetLuaFile} and {targetLuaFileOld}");

                            byte[] luaBytes;
                            if (stripSetManifestId)
                            {
                                string luaText = File.ReadAllText(sourceLuaFile, System.Text.Encoding.UTF8);
                                string cleanedLua = LuaManifestParser.StripSetManifestIdLines(luaText);
                                luaBytes = new System.Text.UTF8Encoding(false).GetBytes(cleanedLua);
                                Logger.Log($"[HZManifestDetailView] Stripped setManifestid() lines for AppID {appId} (no manifest & not version-locked).");
                            }
                            else
                            {
                                luaBytes = File.ReadAllBytes(sourceLuaFile);
                                Logger.Log($"[HZManifestDetailView] Preserved setManifestid() lines for AppID {appId} (hasManifest={hasManifestFiles}, versionLocked={isVersionLocked}).");
                            }

                            // Write file with explicit flush to ensure it's written to disk
                            using (var targetStream = File.Create(targetLuaFile))
                            {
                                targetStream.Write(luaBytes, 0, luaBytes.Length);
                                targetStream.Flush();
                                targetStream.Flush(flushToDisk: true);
                            }
                            using (var targetStream = File.Create(targetLuaFileOld))
                            {
                                targetStream.Write(luaBytes, 0, luaBytes.Length);
                                targetStream.Flush();
                                targetStream.Flush(flushToDisk: true);
                            }

                            // Verify files were written
                            if (!File.Exists(targetLuaFile))
                            {
                                throw new Exception($"File copy verification failed: {targetLuaFile} does not exist after copy");
                            }
                            if (!File.Exists(targetLuaFileOld))
                            {
                                throw new Exception($"File copy verification failed: {targetLuaFileOld} does not exist after copy");
                            }

                            Logger.Log($"[HZManifestDetailView] ✓ Lua file copied and verified successfully");
                            luaFileCopied = true;
                        }
                        else
                        {
                            Logger.Log($"[HZManifestDetailView] No lua files found in extracted folder");
                        }

                        // Find and copy manifest files to both depotcache paths
                        if (manifestFiles.Length > 0)
                        {
                            // Copy all manifest files found to both paths
                            foreach (var sourceManifestFile in manifestFiles)
                            {
                                string manifestFileName = Path.GetFileName(sourceManifestFile);
                                string targetManifestFile = Path.Combine(depotCachePath, manifestFileName);
                                string targetManifestFileOld = Path.Combine(depotCachePathOld, manifestFileName);

                                Logger.Log($"[HZManifestDetailView] Copying manifest file: {sourceManifestFile} -> {targetManifestFile} and {targetManifestFileOld}");

                                // Copy file to new path with explicit flush
                                using (var sourceStream = File.OpenRead(sourceManifestFile))
                                using (var targetStream = File.Create(targetManifestFile))
                                {
                                    sourceStream.CopyTo(targetStream);
                                    targetStream.Flush();
                                    targetStream.Flush(flushToDisk: true);
                                }

                                // Copy file to old path with explicit flush
                                using (var sourceStream = File.OpenRead(sourceManifestFile))
                                using (var targetStream = File.Create(targetManifestFileOld))
                                {
                                    sourceStream.CopyTo(targetStream);
                                    targetStream.Flush();
                                    targetStream.Flush(flushToDisk: true);
                                }

                                // Verify both files were written
                                if (!File.Exists(targetManifestFile))
                                {
                                    throw new Exception($"File copy verification failed: {targetManifestFile} does not exist after copy");
                                }
                                if (!File.Exists(targetManifestFileOld))
                                {
                                    throw new Exception($"File copy verification failed: {targetManifestFileOld} does not exist after copy");
                                }

                                Logger.Log($"[HZManifestDetailView] ✓ Manifest file copied and verified in both paths: {manifestFileName}");
                                manifestFileCopied = true;
                            }
                        }
                        else
                        {
                            Logger.Log($"[HZManifestDetailView] No manifest files found in extracted folder");
                        }

                        // At least one file type must be copied
                        if (!luaFileCopied && !manifestFileCopied)
                        {
                            Logger.Log($"[HZManifestDetailView] No lua or manifest files found in extracted folder");
                            throw new Exception("No .lua or .manifest files found in extracted archive");
                        }

                        if (luaFileCopied && manifestFileCopied)
                        {
                            Logger.Log($"[HZManifestDetailView] ✓ Both lua and manifest files copied successfully");
                        }
                        else if (luaFileCopied)
                        {
                            Logger.Log($"[HZManifestDetailView] ✓ Lua file copied (no manifest files found)");
                        }
                        else if (manifestFileCopied)
                        {
                            Logger.Log($"[HZManifestDetailView] ✓ Manifest file(s) copied (no lua file found)");
                        }

                        // Force file system to flush buffer and ensure files are written to disk
                        Logger.Log($"[HZManifestDetailView] Flushing file system buffers...");
                        System.GC.Collect();
                        System.GC.WaitForPendingFinalizers();
                        System.Threading.Thread.Sleep(500); // Wait 500ms for file system to stabilize
                        Logger.Log($"[HZManifestDetailView] ✓ File system flush complete");
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[HZManifestDetailView] Move operation error: {ex.Message}");
                        throw;
                    }
                });

                // Additional delay to ensure file system is completely ready
                await Task.Delay(500);
                Logger.Log($"[HZManifestDetailView] Waiting for file system sync complete");

                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Move to library error: {ex.Message}");
                throw;
            }
        }

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                WindowNavigator.NavigateBackFromHZManifestDetail();
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Navigation error: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void DeleteFiles_Click(object sender, RoutedEventArgs e)
            => await DeleteFilesAsync();

        public async Task DeleteFilesAsync()
        {
            try
            {
                if (_currentFile == null || _currentFile.AppId == null)
                {
                    ModernMessageBox.Show("No file selected", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                int appId = _currentFile.AppId.Value;
                string gameName = string.IsNullOrWhiteSpace(_currentFile.Name) ? "This game" : _currentFile.Name;

                // Confirm removal from library
                var result = ModernMessageBox.Show(
                    $"Remove {gameName} from your Steam library?\n\n" +
                    "You can add it back to your library anytime.",
                    "Remove from Library",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result != MessageBoxResult.Yes)
                    return;

                // Show loading state
                WindowNavigator.GetProgressModal()?.Configure(
                    "Removing from Library",
                    "Locate Game Data",
                    "Remove Library Entry",
                    "Clean Cache Files",
                    "Finish",
                    "\uE74D",
                    gameTitle: _currentFile?.Name,
                    appId: _currentFile?.AppId?.ToString());
                ShowLoadingState(true, "Removing from library...");
                if (FindName("DeleteFilesButton") is Button deleteBtn)
                    deleteBtn.IsEnabled = false;

                await Task.Run(() =>
                {
                    try
                    {
                        string steamPath = SteamHelper.GetSteamPath();
                        if (string.IsNullOrEmpty(steamPath))
                            throw new Exception("Steam path not found");

                        string pluginPath = Path.Combine(steamPath, "config", "stplug-in");
                        string luaPath = Path.Combine(steamPath, "config", "lua");
                        string depotCachePath = Path.Combine(steamPath, "depotcache");
                        string depotCachePathOld = Path.Combine(steamPath, "config", "depotcache");

                        int filesDeleted = 0;

                        // First, read lua file to find related manifest files
                        var relatedManifestFiles = new List<string>();
                        string luaFilePath = Path.Combine(pluginPath, $"{appId}.lua");
                        string alternateLuaFilePath = Path.Combine(luaPath, $"{appId}.lua");

                        if (!File.Exists(luaFilePath) && File.Exists(alternateLuaFilePath))
                        {
                            luaFilePath = alternateLuaFilePath;
                        }

                        if (File.Exists(luaFilePath))
                        {
                            try
                            {
                                string luaContent = File.ReadAllText(luaFilePath);
                                Logger.Log($"[HZManifestDetailView] Reading lua file: {luaFilePath}");

                                // Extract manifest files from lua file using regex: setManifestid(depotId,"manifestId",...)
                                // Format: depotId_manifestId.manifest
                                var regex = new System.Text.RegularExpressions.Regex(@"setManifestid\((\d+),\s*""(\d+)""");
                                var matches = regex.Matches(luaContent);

                                foreach (System.Text.RegularExpressions.Match match in matches)
                                {
                                    if (match.Groups.Count > 2)
                                    {
                                        string depotId = match.Groups[1].Value;
                                        string manifestId = match.Groups[2].Value;
                                        string manifestFileName = $"{depotId}_{manifestId}.manifest";
                                        relatedManifestFiles.Add(manifestFileName);
                                        Logger.Log($"[HZManifestDetailView] Found manifest file: {manifestFileName}");
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Logger.Log($"[HZManifestDetailView] Error reading lua file content: {ex.Message}");
                            }
                        }

                        // Delete lua files from both plugin and lua folders
                        string pluginLuaFile = Path.Combine(pluginPath, $"{appId}.lua");
                        string luaFolderLuaFile = Path.Combine(luaPath, $"{appId}.lua");

                        if (File.Exists(pluginLuaFile))
                        {
                            File.Delete(pluginLuaFile);
                            Logger.Log($"[HZManifestDetailView] Deleted lua file: {pluginLuaFile}");
                            filesDeleted++;
                        }
                        if (File.Exists(luaFolderLuaFile) && !string.Equals(pluginLuaFile, luaFolderLuaFile, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(luaFolderLuaFile);
                            Logger.Log($"[HZManifestDetailView] Deleted lua file: {luaFolderLuaFile}");
                            filesDeleted++;
                        }

                        // Delete only manifest files related to this lua file
                        foreach (var manifestFileName in relatedManifestFiles)
                        {
                            // Delete from new path
                            if (Directory.Exists(depotCachePath))
                            {
                                string manifestPath = Path.Combine(depotCachePath, manifestFileName);
                                if (File.Exists(manifestPath))
                                {
                                    try
                                    {
                                        File.Delete(manifestPath);
                                        Logger.Log($"[HZManifestDetailView] Deleted manifest file: {manifestPath}");
                                        filesDeleted++;
                                    }
                                    catch (Exception ex)
                                    {
                                        Logger.Log($"[HZManifestDetailView] Failed to delete {manifestPath}: {ex.Message}");
                                    }
                                }
                            }

                            // Delete from old path
                            if (Directory.Exists(depotCachePathOld))
                            {
                                string manifestPath = Path.Combine(depotCachePathOld, manifestFileName);
                                if (File.Exists(manifestPath))
                                {
                                    try
                                    {
                                        File.Delete(manifestPath);
                                        Logger.Log($"[HZManifestDetailView] Deleted old manifest file: {manifestPath}");
                                        filesDeleted++;
                                    }
                                    catch (Exception ex)
                                    {
                                        Logger.Log($"[HZManifestDetailView] Failed to delete old {manifestPath}: {ex.Message}");
                                    }
                                }
                            }
                        }

                        Dispatcher.Invoke(() =>
                        {
                            ShowLoadingState(false);
                            if (FindName("DeleteFilesButton") is Button btn)
                                btn.IsEnabled = true;

                            // Refresh button to show "Add to Library" again
                            UpdateAddToLibraryButton();

                            ModernMessageBox.Show(
                                $"{gameName} has been removed from your Steam library.\n\n" +
                                "You can add it back to your library anytime.",
                                "Removed from Library",
                                MessageBoxButton.OK,
                                MessageBoxImage.Information);
                        });
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[HZManifestDetailView] Error removing from library: {ex.Message}");
                        Dispatcher.Invoke(() =>
                        {
                            ShowLoadingState(false);
                            if (FindName("DeleteFilesButton") is Button btn)
                                btn.IsEnabled = true;

                            ModernMessageBox.Show(
                                $"Failed to remove game from library:\n{ex.Message}",
                                "Remove Error",
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);
                        });
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] DeleteFiles_Click error: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ShowButtonLoadingState(bool isLoading)
        {
            try
            {
                var buttonText = FindName("AddToLibraryButtonText") as TextBlock;
                var loadingGrid = FindName("LoadingGrid") as Grid;

                if (isLoading)
                {
                    if (buttonText != null)
                        buttonText.Visibility = Visibility.Collapsed;

                    if (loadingGrid != null)
                        loadingGrid.Visibility = Visibility.Visible;

                    // Start the spinning animation
                    var storyboard = FindResource("SpinAnimation") as Storyboard;
                    if (storyboard != null)
                        storyboard.Begin();
                }
                else
                {
                    if (buttonText != null)
                        buttonText.Visibility = Visibility.Visible;

                    if (loadingGrid != null)
                        loadingGrid.Visibility = Visibility.Collapsed;

                    // Stop the animation
                    var storyboard = FindResource("SpinAnimation") as Storyboard;
                    if (storyboard != null)
                        storyboard.Stop();
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[HZManifestDetailView] Error in ShowLoadingState: {ex.Message}");
            }
        }
    }

}
#pragma warning restore CS0103 // The name does not exist
