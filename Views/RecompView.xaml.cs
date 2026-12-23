using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.UI.Controls;
using SteamPluginManager.Views.Recomp;

namespace SteamPluginManager.Views
{
    public sealed class PosterAspectHeightConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => value is double w && w > 1 ? Math.Round(w * 1.42) : 236.0;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => System.Windows.Data.Binding.DoNothing;
    }

    public partial class RecompView : UserControl
    {
        private List<RecompApp> _allApps = new();
        private List<RecompTrendingEntry> _trendingEntries = new();
        private readonly ObservableCollection<RecompDownloadItem> _downloads = new();
        private string _activeSection = "home";
        private RecompApp? _selectedApp;
        private string _lastDockCoverUrl = string.Empty;
        private CancellationTokenSource? _detailCts;
        private bool _catalogLoaded;

        internal IReadOnlyList<RecompApp> AllApps => _allApps;
        internal IReadOnlyList<RecompTrendingEntry> TrendingEntries => _trendingEntries;
        internal ObservableCollection<RecompDownloadItem> Downloads => _downloads;
        internal bool CatalogLoaded => _catalogLoaded;

        public RecompView()
        {
            RecompCardBehavior.EnsureSharedResourcesLoaded();
            InitializeComponent();
            HomeView.Bind(this);
            CatalogView.Bind(this);
            ComingSoonView.Bind(this);
            LibraryView.Bind(this);
            DownloadsView.Bind(this);
            SavesView.Bind(this);
            SettingsView.Bind(this);
            DetailView.Bind(this);

            foreach (var h in RecompService.LoadDownloadHistory())
            {
                _downloads.Add(new RecompDownloadItem
                {
                    AppId = h.AppId,
                    Name = h.Name,
                    Version = h.Version,
                    CoverUrl = h.CoverUrl,
                    HeroUrl = h.HeroUrl,
                    InstallPath = h.InstallPath,
                    Status = h.Status,
                    IsInstalledDone = h.IsInstalledDone,
                    CompletedAt = h.CompletedAt
                });
            }
            UpdateDownloadsChrome();
            Loaded += RecompView_Loaded;
        }

        private async void RecompView_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_catalogLoaded)
                await LoadCatalogAsync(forceRefresh: false);
            HomeView.SyncHeroTimer(HomeView.Visibility == Visibility.Visible);
        }

        public void SetSection(string section)
        {
            _activeSection = (section ?? "home").ToLowerInvariant();
            DetailView.Visibility = Visibility.Collapsed;

            HomeView.Visibility = _activeSection == "home" ? Visibility.Visible : Visibility.Collapsed;
            CatalogView.Visibility = _activeSection == "discover" ? Visibility.Visible : Visibility.Collapsed;
            ComingSoonView.Visibility = _activeSection == "soon" ? Visibility.Visible : Visibility.Collapsed;
            LibraryView.Visibility = _activeSection == "library" ? Visibility.Visible : Visibility.Collapsed;
            DownloadsView.Visibility = _activeSection == "downloads" ? Visibility.Visible : Visibility.Collapsed;
            ScreenshotsView.Visibility = _activeSection == "screenshots" ? Visibility.Visible : Visibility.Collapsed;
            SavesView.Visibility = _activeSection == "saves" ? Visibility.Visible : Visibility.Collapsed;
            SettingsView.Visibility = _activeSection == "settings" ? Visibility.Visible : Visibility.Collapsed;

            switch (_activeSection)
            {
                case "discover":
                    CatalogView.ResetForSectionOpen();
                    break;
                case "soon":
                    ComingSoonView.Refresh();
                    break;
                case "library":
                    LibraryView.Refresh();
                    break;
                case "downloads":
                    foreach (var item in _downloads.Where(d => !d.IsActive && !d.IsPaused))
                        item.IsCompletedUnseen = false;
                    UpdateDownloadsChrome();
                    break;
                case "screenshots":
                    ScreenshotsView.Refresh();
                    break;
                case "saves":
                    SavesView.Refresh();
                    break;
                case "settings":
                    SettingsView.Refresh();
                    break;
            }
            HomeView.SyncHeroTimer(HomeView.Visibility == Visibility.Visible);
        }

        internal void NavigateSection(string targetSection)
        {
            if (Window.GetWindow(this) is MainShell shell)
                shell.NavigateToRecompSection(targetSection);
            else
                SetSection(targetSection);
        }

        internal async Task LoadCatalogAsync(bool forceRefresh)
        {
            LoadingStatusText.Text = "Loading PC Recomp catalog...";
            LoadingOverlay.Visibility = Visibility.Visible;
            try
            {
                var catalogTask = RecompService.GetCatalogAsync(forceRefresh);
                var trendingTask = RecompService.GetTrendingAsync(forceRefresh);
                await Task.WhenAll(catalogTask, trendingTask);
                _allApps = await catalogTask;
                _trendingEntries = await trendingTask;
                _catalogLoaded = true;

                CatalogView.PopulateFilters();
                HomeView.BuildShelves();
                SetSection(_activeSection);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Failed to load RecompLauncher catalog: {ex.Message}", "Load Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        internal async Task OpenDetailAsync(RecompApp app)
        {
            _detailCts?.Cancel();
            _detailCts?.Dispose();
            var cts = new CancellationTokenSource();
            _detailCts = cts;
            _selectedApp = app;

            HomeView.Visibility = Visibility.Collapsed;
            CatalogView.Visibility = Visibility.Collapsed;
            ComingSoonView.Visibility = Visibility.Collapsed;
            LibraryView.Visibility = Visibility.Collapsed;
            DownloadsView.Visibility = Visibility.Collapsed;
            ScreenshotsView.Visibility = Visibility.Collapsed;
            SavesView.Visibility = Visibility.Collapsed;
            SettingsView.Visibility = Visibility.Collapsed;
            DetailView.Visibility = Visibility.Visible;
            HomeView.SyncHeroTimer(false);

            UpdateDownloadsChrome();
            await DetailView.LoadAsync(app, cts.Token);
        }

        internal void BackFromDetail()
        {
            _detailCts?.Cancel();
            SetSection(_activeSection);
        }

        internal void ApplyCatalogPreset(string key) => CatalogView.ApplySeeAllPreset(key);

        internal void RefreshSettingsView()
        {
            if (SettingsView.Visibility == Visibility.Visible)
                SettingsView.Refresh();
        }

        internal void OnSettingsChanged(RecompSettings settings)
        {
            HomeView.ApplyHeroVisibility(settings.ShowFeaturedHero);
            LibraryView.ApplySliderVisibility(settings.ShowLibrarySizeSlider);
            HomeView.BuildShelves();
            CatalogView.ApplyFilters();
            HomeView.SyncHeroTimer(HomeView.Visibility == Visibility.Visible);
        }

        internal void ToggleSavedInLibrary(RecompApp app)
        {
            RecompService.ToggleSavedInLibrary(app);
            LibraryView.Refresh();
        }

        internal void LaunchRecompAndRefresh(InstalledRecompEntry entry)
        {
            try
            {
                RecompService.LaunchRecomp(entry);
                LibraryView.Refresh();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(ex.Message, "Launch Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        internal void AddRomFolder()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select your ROM or disc image folder",
                Multiselect = false
            };

            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
                return;

            int count = RecompService.AddRomFolderAndCountImages(dialog.FolderName);
            SettingsView.Refresh();
            ModernMessageBox.Show(
                $"Folder added:\n{dialog.FolderName}\n\nDetected {count} ROM / disc image files across your saved folders.",
                "ROM Folder Added",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        internal void PromptSelectExecutable(InstalledRecompEntry installed)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Select Executable for {installed.Name}",
                Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
                InitialDirectory = Directory.Exists(installed.InstallPath)
                    ? installed.InstallPath
                    : RecompService.GetDefaultInstallBaseDir()
            };

            if (dlg.ShowDialog() == true && File.Exists(dlg.FileName))
            {
                RecompService.UpdateInstalledExecutable(installed.Id, dlg.FileName);
                DetailView.UpdateExecutableTooltip(installed.Id, dlg.FileName);
                LibraryView.Refresh();
                HomeView.BuildShelves();
            }
        }

        internal bool TryUninstallRecomp(RecompApp app, InstalledRecompEntry installed)
        {
            bool deleteFiles = false;
            bool isManagedInstall = !string.Equals(installed.Version, "Local", StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrWhiteSpace(installed.InstallPath) &&
                                    Directory.Exists(installed.InstallPath);

            if (isManagedInstall)
            {
                var choice = ModernMessageBox.Show(
                    $"Uninstall {app.Name}?\n\nYes: Delete installed files from:\n{installed.InstallPath}\n\nNo: Only unlink from HZ Recomp (keep files on disk).",
                    "Uninstall Recomp",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Cancel || choice == MessageBoxResult.None)
                    return false;

                deleteFiles = choice == MessageBoxResult.Yes;
            }
            else if (!ModernMessageBox.ShowConfirm(
                $"Uninstall {app.Name} from HZ Recomp Library?\n(Your local files will not be deleted.)",
                "Uninstall Recomp",
                isDestructive: true))
            {
                return false;
            }

            RecompService.UninstallRecomp(installed, deleteFiles);
            DetailView.OnUninstalled(app);
            LibraryView.Refresh();
            HomeView.BuildShelves();
            return true;
        }

        internal void HandleLibraryMenuAction(string action, RecompApp app)
        {
            switch (action)
            {
                case "play" when app.InstalledEntry != null:
                    LaunchRecompAndRefresh(app.InstalledEntry);
                    break;
                case "backup" when app.InstalledEntry != null:
                    try
                    {
                        string zip = RecompService.CreateSaveBackup(app.InstalledEntry);
                        ModernMessageBox.Show($"Save backup created:\n{zip}", "Save Backup", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    catch (Exception ex)
                    {
                        ModernMessageBox.Show($"Backup failed: {ex.Message}", "Backup Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    break;
                case "openfolder" when app.InstalledEntry != null && Directory.Exists(app.InstalledEntry.InstallPath):
                    Process.Start(new ProcessStartInfo("explorer.exe", app.InstalledEntry.InstallPath) { UseShellExecute = true });
                    break;
                case "setexe" when app.InstalledEntry != null:
                    PromptSelectExecutable(app.InstalledEntry);
                    break;
                case "uninstall" when app.InstalledEntry != null:
                    TryUninstallRecomp(app, app.InstalledEntry);
                    break;
                case "remove":
                    if (app.InstalledEntry != null && !TryUninstallRecomp(app, app.InstalledEntry))
                        return;
                    RecompService.RemoveSavedFromLibrary(app.Id);
                    LibraryView.Refresh();
                    HomeView.BuildShelves();
                    break;
            }
        }

        internal async Task PromptFolderAndInstallAsync(RecompApp app, RecompReleaseAsset asset)
        {
            if (_downloads.Any(d => (d.IsActive || d.IsPaused) && string.Equals(d.AppId, app.Id, StringComparison.OrdinalIgnoreCase)))
                return;

            var settings = RecompService.LoadSettings();
            string baseDir = RecompService.GetDefaultInstallBaseDir();
            if (settings.AskWhereToInstall)
            {
                var folderDlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = $"Choose Install Folder for {app.Name}",
                    InitialDirectory = baseDir
                };

                if (folderDlg.ShowDialog() != true || string.IsNullOrWhiteSpace(folderDlg.FolderName))
                    return;

                baseDir = folderDlg.FolderName;
            }

            string targetDir = Path.Combine(baseDir, RecompService.GetSafePathSegment(app.Id, app.Name));
            string tempFile = Path.Combine(Path.GetTempPath(), $"hz_recomp_{Guid.NewGuid():N}{Path.GetExtension(asset.Name)}");

            var dlItem = new RecompDownloadItem
            {
                AppId = app.Id,
                Name = app.Name,
                Version = string.IsNullOrWhiteSpace(asset.Version) ? app.Version : asset.Version,
                CoverUrl = app.CoverUrl,
                HeroUrl = app.HeroUrl,
                FileName = asset.Name,
                InstallPath = targetDir,
                TempFilePath = tempFile,
                Status = "0%",
                SizeProgressText = asset.SizeBytes > 0 ? $"0 B of {RecompService.FormatSize(asset.SizeBytes)}" : "Starting...",
                MetaLineText = asset.SizeBytes > 0 ? $"Install · 0 B of {RecompService.FormatSize(asset.SizeBytes)}" : "Install · Starting...",
                SpeedText = string.Empty,
                ProgressPercent = 0,
                SourceApp = app,
                SourceAsset = asset
            };
            _downloads.Insert(0, dlItem);
            await RunDownloadItemAsync(dlItem);
        }

        internal async Task RunDownloadItemAsync(RecompDownloadItem dlItem)
        {
            if (dlItem.SourceApp == null || dlItem.SourceAsset == null || dlItem.IsActive)
                return;

            var app = dlItem.SourceApp;
            var asset = dlItem.SourceAsset;
            var dlCts = new CancellationTokenSource();
            dlItem.PauseRequested = false;
            dlItem.IsPaused = false;
            dlItem.IsActive = true;
            dlItem.Cts = dlCts;
            UpdateDownloadsChrome();

            try
            {
                await RecompService.DownloadAndInstallAsync(
                    app,
                    asset,
                    dlItem.InstallPath,
                    update => Dispatcher.Invoke(() =>
                    {
                        dlItem.ProgressPercent = update.Percent;
                        if (update.Status.StartsWith("Extracting", StringComparison.OrdinalIgnoreCase))
                        {
                            dlItem.Status = "Extracting...";
                            dlItem.SizeProgressText = update.Status;
                            dlItem.SpeedText = string.Empty;
                            dlItem.MetaLineText = $"Extracting {asset.Name}...";
                        }
                        else
                        {
                            dlItem.Status = $"{update.Percent:F0}%";
                            dlItem.SizeProgressText = update.TotalBytes > 0
                                ? $"{RecompService.FormatSize(update.ReceivedBytes)} of {RecompService.FormatSize(update.TotalBytes)}"
                                : RecompService.FormatSize(update.ReceivedBytes);
                            dlItem.SpeedText = update.BytesPerSecond > 0
                                ? $"{RecompService.FormatSize((long)update.BytesPerSecond)}/s"
                                : string.Empty;
                            string eta = update.TotalBytes > update.ReceivedBytes
                                ? FormatEta(update.TotalBytes - update.ReceivedBytes, update.BytesPerSecond)
                                : string.Empty;
                            dlItem.MetaLineText = string.Join(" · ", new[]
                            {
                                "Install",
                                dlItem.SizeProgressText,
                                dlItem.SpeedText,
                                eta
                            }.Where(s => !string.IsNullOrEmpty(s)));
                        }
                        dlItem.NotifyChanged();
                        UpdateDownloadsChrome();
                    }),
                    dlCts.Token,
                    dlItem.TempFilePath,
                    () => dlItem.PauseRequested,
                    RecompService.LoadSettings().KeepDownloads);

                dlItem.IsActive = false;
                dlItem.IsPaused = false;
                dlItem.IsInstalledDone = true;
                dlItem.CompletedAt = DateTime.UtcNow;
                dlItem.ProgressPercent = 100;
                dlItem.Status = "Installed";
                dlItem.SizeProgressText = $"Installed to {dlItem.InstallPath}";
                dlItem.SpeedText = string.Empty;
                dlItem.IsCompletedUnseen = !string.Equals(_activeSection, "downloads", StringComparison.OrdinalIgnoreCase) || DetailView.Visibility == Visibility.Visible;

                RecompService.AddDownloadHistory(new RecompDownloadHistoryEntry
                {
                    AppId = dlItem.AppId,
                    Name = dlItem.Name,
                    Version = dlItem.Version,
                    CoverUrl = dlItem.CoverUrl,
                    HeroUrl = dlItem.HeroUrl,
                    InstallPath = dlItem.InstallPath,
                    Status = "Installed",
                    IsInstalledDone = true,
                    CompletedAt = dlItem.CompletedAt
                });

                DetailView.OnInstallCompleted(app);
                HomeView.BuildShelves();
                CatalogView.ApplyFilters();
                LibraryView.Refresh();
                SavesView.Refresh();
            }
            catch (OperationCanceledException)
            {
                dlItem.IsActive = false;
                if (dlItem.PauseRequested)
                {
                    dlItem.IsPaused = true;
                    dlItem.Status = "Paused";
                    dlItem.SpeedText = string.Empty;
                    dlItem.MetaLineText = $"Paused · {dlItem.SizeProgressText}";
                }
                else
                {
                    dlItem.IsPaused = false;
                    dlItem.Status = "Cancelled";
                    dlItem.SizeProgressText = "Download cancelled";
                    dlItem.SpeedText = string.Empty;
                    dlItem.IsCompletedUnseen = false;
                }
            }
            catch (Exception ex)
            {
                dlItem.IsActive = false;
                dlItem.IsPaused = false;
                dlItem.Status = $"Failed: {ex.Message}";
                dlItem.SpeedText = string.Empty;
                dlItem.SizeProgressText = dlItem.Status;
                dlItem.IsCompletedUnseen = !string.Equals(_activeSection, "downloads", StringComparison.OrdinalIgnoreCase) || DetailView.Visibility == Visibility.Visible;
                ModernMessageBox.Show($"Failed to install {app.Name}: {ex.Message}", "Install Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                dlCts.Dispose();
                dlItem.Cts = null;
                UpdateDownloadsChrome();
            }
        }

        internal void CancelSelectedDownload()
        {
            if (_selectedApp == null) return;
            var item = _downloads.FirstOrDefault(d => (d.IsActive || d.IsPaused) && string.Equals(d.AppId, _selectedApp.Id, StringComparison.OrdinalIgnoreCase));
            CancelDownloadEntry(item);
        }

        internal void CancelDownloadEntry(RecompDownloadItem? item)
        {
            if (item == null) return;
            item.PauseRequested = false;
            if (item.IsActive)
            {
                item.Cts?.Cancel();
            }
            else if (item.IsPaused)
            {
                item.IsPaused = false;
                item.Status = "Cancelled";
                item.SizeProgressText = "Download cancelled";
                try { if (!string.IsNullOrEmpty(item.TempFilePath) && File.Exists(item.TempFilePath)) File.Delete(item.TempFilePath); } catch { }
                UpdateDownloadsChrome();
            }
        }

        internal void ClearCompletedDownloads()
        {
            for (int i = _downloads.Count - 1; i >= 0; i--)
            {
                if (!_downloads[i].IsActive && !_downloads[i].IsPaused)
                    _downloads.RemoveAt(i);
            }
            RecompService.ClearDownloadHistory();
            UpdateDownloadsChrome();
            SettingsView.UpdateDownloadHistoryCount(0);
        }

        internal void UpdateDownloadsChrome()
        {
            var queueItems = _downloads.Where(d => d.IsActive || d.IsPaused).ToList();
            var completedItems = _downloads.Where(d => !d.IsActive && !d.IsPaused).ToList();
            var activeDownloads = queueItems.Where(d => d.IsActive).ToList();

            DownloadsView.UpdateList(queueItems, completedItems, activeDownloads.Count, _downloads.Count);

            int unseenDone = _downloads.Count(d => !d.IsActive && !d.IsPaused && d.IsCompletedUnseen);
            int badgeCount = queueItems.Count + unseenDone;

            if (Window.GetWindow(this) is MainShell shell)
                shell.UpdateRecompDownloadsBadge(badgeCount);

            var primary = activeDownloads.FirstOrDefault();
            if (primary != null)
            {
                DownloadDockPill.Visibility = Visibility.Visible;
                DockTitleText.Text = $"Installing {primary.Name}";
                DockMetaText.Text = string.IsNullOrEmpty(primary.SpeedText)
                    ? primary.SizeProgressText
                    : $"{primary.SizeProgressText} · {primary.SpeedText}";
                DockPercentText.Text = $"{primary.ProgressPercent:F0}%";
                DockProgressBar.Value = primary.ProgressPercent;
                if (!string.Equals(_lastDockCoverUrl, primary.CoverUrl, StringComparison.OrdinalIgnoreCase))
                {
                    _lastDockCoverUrl = primary.CoverUrl;
                    DockCoverImage.Source = !string.IsNullOrWhiteSpace(primary.CoverUrl)
                        ? new BitmapImage(new Uri(primary.CoverUrl, UriKind.Absolute))
                        : null;
                }
            }
            else
            {
                DownloadDockPill.Visibility = Visibility.Collapsed;
            }

            var selectedActive = _selectedApp != null
                ? activeDownloads.FirstOrDefault(d => string.Equals(d.AppId, _selectedApp.Id, StringComparison.OrdinalIgnoreCase))
                : null;
            DetailView.SyncDownloadState(selectedActive);
        }

        private void DownloadDockPill_Click(object sender, MouseButtonEventArgs e)
            => NavigateSection("downloads");

        internal void OpenAddRecompModal()
        {
            AddRecompNameBox.Text = string.Empty;
            AddRecompExeBox.Text = string.Empty;
            AddRecompRepoBox.Text = string.Empty;
            AddRecompModal.Visibility = Visibility.Visible;
        }

        private void CloseAddRecompModal_Click(object sender, RoutedEventArgs e)
            => AddRecompModal.Visibility = Visibility.Collapsed;

        private void BrowseRecompExe_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Recomp Executable",
                Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                AddRecompExeBox.Text = dlg.FileName;
                if (string.IsNullOrWhiteSpace(AddRecompNameBox.Text))
                    AddRecompNameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
            }
        }

        private void ConfirmAddRecomp_Click(object sender, RoutedEventArgs e)
        {
            string exePath = AddRecompExeBox.Text.Trim();
            string repoInput = AddRecompRepoBox.Text.Trim();
            string name = AddRecompNameBox.Text.Trim();

            if (!string.IsNullOrEmpty(exePath))
            {
                if (!File.Exists(exePath))
                {
                    ModernMessageBox.Show("Executable file does not exist.", "Add a Recomp", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string effectiveName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exePath) : name;
                var catalogMatch = _allApps.FirstOrDefault(a =>
                    string.Equals(a.Name, effectiveName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.Game, effectiveName, StringComparison.OrdinalIgnoreCase));

                RecompService.AddLocalInstalledRecomp(
                    effectiveName,
                    exePath,
                    catalogMatch?.CoverUrl ?? string.Empty,
                    catalogMatch?.OriginDisplayName ?? "PC",
                    catalogMatch?.Id,
                    catalogMatch?.Game,
                    catalogMatch?.Repo);
            }
            else if (!string.IsNullOrEmpty(repoInput))
            {
                string cleaned = repoInput.Trim();
                if (Uri.TryCreate(cleaned.StartsWith("github.com", StringComparison.OrdinalIgnoreCase) ? "https://" + cleaned : cleaned, UriKind.Absolute, out var ghUri) &&
                    ghUri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = ghUri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                        cleaned = $"{parts[0]}/{parts[1]}";
                }
                string repoSlug = cleaned.Trim('/');
                if (repoSlug.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                    repoSlug = repoSlug[..^4];

                var catalogMatch = _allApps.FirstOrDefault(a =>
                    string.Equals(a.Repo, repoSlug, StringComparison.OrdinalIgnoreCase));

                if (catalogMatch != null)
                {
                    RecompService.AddSavedLibraryEntry(new SavedLibraryEntry
                    {
                        Id = catalogMatch.Id,
                        Name = catalogMatch.Name,
                        Game = catalogMatch.Game,
                        OriginDisplayName = catalogMatch.OriginDisplayName,
                        CoverUrl = catalogMatch.CoverUrl,
                        Repo = catalogMatch.Repo,
                        AddedAt = DateTime.UtcNow
                    });
                }
                else
                {
                    string fallbackName = string.IsNullOrWhiteSpace(name)
                        ? (repoSlug.Contains('/') ? repoSlug.Split('/').Last() : repoSlug)
                        : name;

                    RecompService.AddSavedLibraryEntry(new SavedLibraryEntry
                    {
                        Id = $"repo:{repoSlug.ToLowerInvariant()}",
                        Name = fallbackName,
                        Game = fallbackName,
                        OriginDisplayName = "GitHub",
                        Repo = repoSlug,
                        AddedAt = DateTime.UtcNow
                    });
                }
            }
            else
            {
                ModernMessageBox.Show("Select a local .exe file or enter a GitHub repo.", "Add a Recomp", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AddRecompModal.Visibility = Visibility.Collapsed;
            LibraryView.Refresh();
            HomeView.BuildShelves();
            CatalogView.ApplyFilters();
            SavesView.Refresh();
        }

        internal static void OpenScreenshotsFolder()
        {
            Directory.CreateDirectory(RecompService.ScreenshotsFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", RecompService.ScreenshotsFolder) { UseShellExecute = true });
        }

        internal static void OpenSavesFolder()
        {
            Directory.CreateDirectory(RecompService.SavesBackupFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", RecompService.SavesBackupFolder) { UseShellExecute = true });
        }

        internal static List<RecompApp> OneEachByTitle(IEnumerable<RecompApp> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outList = new List<RecompApp>();
            foreach (var app in list)
            {
                string key = !string.IsNullOrWhiteSpace(app.TitleSlug) ? $"t:{app.TitleSlug}" : app.Id;
                if (seen.Add(key))
                    outList.Add(app);
            }
            return outList;
        }

        internal static string FormatRelativeAge(DateTime? dt)
        {
            if (dt == null) return "recently";
            var span = DateTime.UtcNow - dt.Value.ToUniversalTime();
            if (span.TotalDays < 1) return "today";
            if (span.TotalDays < 2) return "yesterday";
            if (span.TotalDays < 30) return $"{(int)span.TotalDays}d ago";
            if (span.TotalDays < 365) return $"{Math.Max(1, (int)(span.TotalDays / 30))}mo ago";
            return $"{Math.Max(1, (int)(span.TotalDays / 365))}y ago";
        }

        internal static void UpdateLibraryToggleButton(Button button, RecompApp app, bool compact)
        {
            if (button == null)
                return;

            bool inLibrary = RecompService.IsInSavedLibrary(app.Id);
            button.Content = inLibrary
                ? "In Library"
                : (compact ? "+ Library" : "+ Add to Library");
        }

        internal static void AnimateHorizontalSlide(UIElement element, int direction, double distance = 76, int durationMs = 260)
        {
            if (element == null || direction == 0)
                return;

            if (element.RenderTransform is not TranslateTransform translate)
            {
                translate = new TranslateTransform();
                element.RenderTransform = translate;
            }

            double startX = direction > 0 ? distance : -distance;
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            element.BeginAnimation(OpacityProperty, null);

            translate.X = startX;
            element.Opacity = 0.25;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(durationMs);

            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0, dur) { EasingFunction = ease });
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(Math.Max(160, durationMs - 40))) { EasingFunction = ease });
        }

        private static string FormatEta(long remainingBytes, double bytesPerSec)
        {
            if (remainingBytes <= 0 || bytesPerSec <= 1024)
                return string.Empty;

            long sec = Math.Max(1, (long)Math.Round(remainingBytes / bytesPerSec));
            if (sec < 60) return $"{sec} sec left";
            long min = sec / 60;
            long remSec = sec % 60;
            return remSec > 0 ? $"{min} min {remSec} sec left" : $"{min} min left";
        }
    }
}
