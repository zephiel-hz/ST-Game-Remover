#pragma warning disable CS0103 // The name does not exist
using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Steam;
using SteamPluginManager.UI.Dialogs;

namespace SteamPluginManager.Views
{
    public partial class GameBypassDetailView : UserControl
    {
        private readonly string _thumbnailCacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager", "ThumbnailCache");

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                WindowNavigator.NavigateBackFromGameBypassDetail();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Navigation error: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private BypassFile? _currentFile;
        private CancellationTokenSource? _downloadCancellationTokenSource;
        private bool _isPaused;

        public GameBypassDetailView()
        {
            try
            {
                Directory.CreateDirectory(_thumbnailCacheFolder);
                InitializeComponent();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] InitializeComponent error: {ex.Message}");
            }
            Loaded += GameBypassDetailView_Loaded;
            SizeChanged += GameBypassDetailView_SizeChanged;
        }

        private void GameBypassDetailView_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                RegisterTextElements();
                DisplayFileDetails();
                UpdateLayoutMode(ActualWidth < 680);
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error: {ex.Message}");
            }
        }

        private void GameBypassDetailView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool isCompact = e.NewSize.Width < 680;
            UpdateLayoutMode(isCompact);
        }

        private void UpdateLayoutMode(bool isCompact)
        {
            try
            {
                if (FindName("HeroContentGrid") is Grid heroGrid)
                {
                    heroGrid.Margin = isCompact ? new Thickness(24, 90, 24, 22) : new Thickness(44, 108, 44, 28);
                }
                if (FindName("DetailContentPanel") is Grid contentGrid)
                {
                    contentGrid.Margin = isCompact ? new Thickness(24, 18, 24, 28) : new Thickness(44, 24, 44, 44);
                }
                if (FindName("ThumbnailBorder") is Grid thumbBorder)
                {
                    thumbBorder.MinHeight = isCompact ? 340 : 430;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] UpdateLayoutMode error: {ex.Message}");
            }
        }

        public void SetFile(BypassFile file)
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
                    addToLibraryButton.Content = "APPLY BYPASS";
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] RegisterTextElements error: {ex.Message}");
            }
        }

        private string GetCurrentFileSizeDetail()
        {
            if (_currentFile == null || string.IsNullOrWhiteSpace(_currentFile.FileSize))
                return string.Empty;

            return $"File size: {_currentFile.FileSize}";
        }

        private void ShowLoadingState(bool show, string status = "Processing...", string detail = "")
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    if (show)
                    {
                        modal.Configure(
                            "Applying Bypass...",
                            "Verify Game",
                            "Download Bypass",
                            "Extract Files",
                            "Apply to Game",
                            "\uE7FC",
                            gameTitle: _currentFile?.Name,
                            appId: _currentFile?.AppId?.ToString());
                        modal.ShowModal(status, detail);
                    }
                    else
                    {
                        modal.HideModal();
                    }
                    return;
                }

                if (FindName("ProgressOverlay") is Grid overlay)
                {
                    overlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    Logger.Log($"[GameBypassDetailView] Overlay visibility set to: {overlay.Visibility}");
                }

                if (FindName("ProgressTitle") is TextBlock progressTitle)
                {
                    progressTitle.Text = "Applying Bypass...";
                }

                if (show)
                {
                    if (FindName("ProgressStatus") is TextBlock statusText)
                        statusText.Text = status;
                    if (FindName("ProgressDetail") is TextBlock detailText)
                    {
                        detailText.Text = detail;
                        detailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
                    }
                    if (FindName("ProgressBar") is ProgressBar progressBar)
                    {
                        progressBar.Visibility = Visibility.Visible;
                        progressBar.Minimum = 0;
                        progressBar.Maximum = 100;
                        progressBar.Value = 0;
                        progressBar.IsIndeterminate = true;
                    }

                    // Reset result notification and steps panel
                    if (FindName("ResultNotification") is Border resultBorder)
                        resultBorder.Visibility = Visibility.Collapsed;

                    if (FindName("StepsPanel") is StackPanel stepsPanel)
                        stepsPanel.Visibility = Visibility.Visible;

                    // Reset all step icons to initial state
                    UpdateProgressStep(1);
                }
                else
                {
                    if (FindName("ProgressDetail") is TextBlock detailText)
                        detailText.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error in ShowLoadingState: {ex.Message}");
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

                    if (isSuccess)
                    {
                        resultBorder.BorderBrush = FindResource("SuccessButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Green;
                        if (FindName("ResultIcon") is TextBlock resultIcon)
                            resultIcon.Text = "\uE73E";
                    }
                    else
                    {
                        resultBorder.BorderBrush = FindResource("DangerButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Red;
                        if (FindName("ResultIcon") is TextBlock resultIcon)
                            resultIcon.Text = "\uE711";
                    }

                    if (FindName("ResultMessage") is TextBlock resultMsg)
                    {
                        resultMsg.Text = message;
                    }

                    if (FindName("ProgressBar") is ProgressBar progressBar)
                        progressBar.Visibility = Visibility.Collapsed;
                    if (FindName("StepsPanel") is StackPanel stepsPanel)
                        stepsPanel.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error showing result notification: {ex.Message}");
            }
        }

        private void UpdateCustomLaunchLoadingStatus(string status, string detail)
        {
            var modal = WindowNavigator.GetProgressModal();
            if (modal != null)
            {
                modal.SetProgressIndicatorVisibility(false);
                modal.UpdateStatus(status, detail);
                return;
            }

            Dispatcher.Invoke(() =>
            {
                if (FindName("ProgressStatus") is TextBlock statusText)
                    statusText.Text = status;
                if (FindName("ProgressDetail") is TextBlock detailText)
                {
                    detailText.Text = detail;
                    detailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
                }
                if (FindName("ProgressBar") is ProgressBar progressBar)
                    progressBar.Visibility = Visibility.Collapsed;
                if (FindName("ProgressPercentageText") is TextBlock percentageText)
                    percentageText.Visibility = Visibility.Collapsed;
            });
        }

        private void BeginCustomLaunchWorkflow(int appId, string executable, string arguments)
        {
            string launchDetails = $"Executable: {executable}\nArguments: {(string.IsNullOrWhiteSpace(arguments) ? "(None)" : arguments)}";
            var modal = WindowNavigator.GetProgressModal();
            if (modal != null)
            {
                modal.Configure(
                    "Applying Custom Launch",
                    "Close Steam",
                    "Save Options",
                    "Restart Steam",
                    "Complete",
                    "\uE7BE",
                    _currentFile?.Name,
                    appId.ToString());
                modal.SetProgressIndicatorVisibility(false);
                modal.UpdateStatus("Preparing custom launch...", launchDetails);
                return;
            }

            Dispatcher.Invoke(() =>
            {
                if (FindName("ProgressTitle") is TextBlock title)
                    title.Text = "Applying Custom Launch...";
                if (FindName("Step1Text") is TextBlock step1)
                    step1.Text = "Close Steam";
                if (FindName("Step2Text") is TextBlock step2)
                    step2.Text = "Save Options";
                if (FindName("Step3Text") is TextBlock step3)
                    step3.Text = "Restart Steam";
                if (FindName("Step4Text") is TextBlock step4)
                    step4.Text = "Complete";
                UpdateProgressStep(1);
                if (FindName("ProgressBar") is ProgressBar progressBar)
                    progressBar.Visibility = Visibility.Collapsed;
                if (FindName("ProgressPercentageText") is TextBlock percentageText)
                    percentageText.Visibility = Visibility.Collapsed;
                if (FindName("ProgressStatus") is TextBlock statusText)
                    statusText.Text = "Preparing custom launch...";
                if (FindName("ProgressDetail") is TextBlock detailText)
                {
                    detailText.Text = launchDetails;
                    detailText.Visibility = Visibility.Visible;
                }
            });
        }

        private void UpdateCustomLaunchLoadingStatus(SteamLaunchProgress progress, string executable, string arguments)
        {
            string launchDetails = $"Executable: {executable}\nArguments: {(string.IsNullOrWhiteSpace(arguments) ? "(None)" : arguments)}";
            string detail = string.IsNullOrWhiteSpace(progress.Detail)
                ? launchDetails
                : $"{progress.Detail}\n\n{launchDetails}";

            var modal = WindowNavigator.GetProgressModal();
            if (modal != null)
            {
                modal.UpdateProgressStep(progress.StepNumber, progress.Completed, progress.Failed);
                modal.SetProgressIndicatorVisibility(false);
                modal.UpdateStatus(progress.Status, detail, progress.Failed);
                return;
            }

            Dispatcher.Invoke(() =>
            {
                UpdateProgressStep(progress.StepNumber, progress.Completed, progress.Failed);
                if (FindName("ProgressStatus") is TextBlock statusText)
                {
                    statusText.Text = progress.Status;
                    statusText.Foreground = progress.Failed
                        ? FindResource("DangerButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Crimson
                        : FindResource("ForegroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;
                }
                if (FindName("ProgressDetail") is TextBlock detailText)
                {
                    detailText.Text = detail;
                    detailText.Visibility = Visibility.Visible;
                }
            });
        }

        private void UpdateProgressStep(int stepNumber, bool completed = false, bool failed = false)
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.UpdateProgressStep(stepNumber, completed, failed);
                    return;
                }

                string[] stepIcons = new[] { "Step1Icon", "Step2Icon", "Step3Icon", "Step4Icon" };
                var dangerBrush = FindResource("DangerButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Crimson;

                for (int i = 1; i <= 4; i++)
                {
                    if (FindName(stepIcons[i - 1]) is TextBlock stepIcon)
                    {
                        if (i < stepNumber)
                        {
                            stepIcon.Text = "\uE73E";
                            stepIcon.Foreground = FindResource("SuccessButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Green;
                        }
                        else if (i == stepNumber && failed)
                        {
                            stepIcon.Text = "\uE711";
                            stepIcon.Foreground = dangerBrush;
                        }
                        else if (i == stepNumber && stepNumber <= 4)
                        {
                            stepIcon.Text = "\uE7BA";
                            stepIcon.Foreground = FindResource("PrimaryButtonBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray;
                        }
                        else
                        {
                            stepIcon.Text = "\uE7BA";
                            stepIcon.Foreground = FindResource("MutedForegroundBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LightGray;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error updating progress step: {ex.Message}");
            }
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

                _ = LoadBannerAsync();
                _ = LoadTutorialDetailsAsync();

                string displayName = string.IsNullOrWhiteSpace(_currentFile.Name) ? "Unknown Game" : _currentFile.Name.Trim();
                string category = string.IsNullOrWhiteSpace(_currentFile.Category) ? "BYPASS" : _currentFile.Category.Trim().ToUpperInvariant();

                if (FindName("GameNameDetail") is TextBlock gameNameDetail)
                    gameNameDetail.Text = displayName.ToUpperInvariant();

                if (FindName("HeroCategoryBadge") is TextBlock heroBadge)
                    heroBadge.Text = $"{displayName.ToUpperInvariant()} · BYPASS";

                if (FindName("CategoryPillText") is TextBlock catPill)
                    catPill.Text = category;

                if (FindName("CategoryDetail") is TextBlock categoryDetail)
                    categoryDetail.Text = category;

                if (FindName("AppIdVerticalBadge") is TextBlock appIdBadge)
                {
                    if (_currentFile.AppId.HasValue && _currentFile.AppId.Value > 0)
                    {
                        appIdBadge.Text = $"APP {_currentFile.AppId.Value}";
                        appIdBadge.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        appIdBadge.Visibility = Visibility.Collapsed;
                    }
                }

                if (FindName("GenreDetail") is TextBlock genreDetail)
                {
                    bool hasGenre = !string.IsNullOrWhiteSpace(_currentFile.Genre);
                    genreDetail.Text = hasGenre ? _currentFile.Genre : "—";
                    if (FindName("GenreRowPanel") is FrameworkElement genreRow)
                        genreRow.Visibility = hasGenre ? Visibility.Visible : Visibility.Collapsed;
                }

                if (FindName("FileSizePillText") is TextBlock sizePill &&
                    FindName("FileSizePillBorder") is FrameworkElement sizeBorder)
                {
                    if (!string.IsNullOrWhiteSpace(_currentFile.FileSize))
                    {
                        sizePill.Text = _currentFile.FileSize.ToUpperInvariant();
                        sizeBorder.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        sizeBorder.Visibility = Visibility.Collapsed;
                    }
                }

                if (FindName("DescriptionDetail") is TextBlock descriptionDetail)
                {
                    descriptionDetail.Text = !string.IsNullOrWhiteSpace(_currentFile.Description)
                        ? _currentFile.Description
                        : "Select APPLY BYPASS to download and deploy the bypass files into your game directory.";
                }

                UpdateAddToLibraryButton();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error displaying details: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task LoadTutorialDetailsAsync()
        {
            try
            {
                if (_currentFile?.AppId is not int appId || appId <= 0)
                    return;

                var tutorial = await CustomLaunchTutorialService.GetTutorialForAppAsync(appId, "GAMEBYPASS");
                await Dispatcher.InvokeAsync(() =>
                {
                    if (FindName("LaunchModePillBorder") is FrameworkElement modePill &&
                        FindName("LaunchModePillText") is TextBlock modeText)
                    {
                        if (tutorial != null && !string.IsNullOrWhiteSpace(tutorial.RecommendedExecutable))
                        {
                            modeText.Text = "CUSTOM EXE LAUNCH";
                            modePill.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            modeText.Text = "STEAM LAUNCH";
                            modePill.Visibility = Visibility.Visible;
                        }
                    }

                    if (tutorial == null) return;

                    if (FindName("ExecutableRowPanel") is FrameworkElement exeRow &&
                        FindName("ExecutableDetail") is TextBlock exeDetail)
                    {
                        if (!string.IsNullOrWhiteSpace(tutorial.RecommendedExecutable))
                        {
                            exeDetail.Text = string.IsNullOrWhiteSpace(tutorial.RecommendedArguments)
                                ? tutorial.RecommendedExecutable
                                : $"{tutorial.RecommendedExecutable} {tutorial.RecommendedArguments}";
                            exeRow.Visibility = Visibility.Visible;
                        }
                    }

                    string? devNote = !string.IsNullOrWhiteSpace(tutorial.Notes) ? tutorial.Notes : null;
                    if (string.IsNullOrWhiteSpace(_currentFile?.Description) &&
                        !string.IsNullOrWhiteSpace(devNote) &&
                        FindName("DescriptionDetail") is TextBlock descText)
                    {
                        descText.Text = devNote;
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] LoadTutorialDetailsAsync notice: {ex.Message}");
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
                    ApplyHeroImageFromFile(cachedLogo, "GameLogo", showElement: true);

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
                    ApplyHeroImageFromFile(logoPath, "GameLogo", showElement: true);
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] LoadBannerAsync error: {ex.Message}");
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

                if (FindName("AddToLibraryButton") is Button addBtn)
                {
                    addBtn.Content = "APPLY BYPASS";
                    addBtn.IsEnabled = true;
                }

                int appId = _currentFile.AppId.Value;
                bool canRestore = OnlineFixTrackerService.GetBypassRecord(appId) != null
                    && OnlineFixTrackerService.GetBackedUpBypassRelativePaths(appId).Count > 0;
                if (FindName("RestoreGameButton") is Button restoreBtn)
                {
                    restoreBtn.Visibility = canRestore ? Visibility.Visible : Visibility.Collapsed;
                    restoreBtn.IsEnabled = canRestore;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error updating button state: {ex.Message}");
            }
        }

        private void ShowControlButtons(bool show)
        {
            try
            {
                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.SetControlButtons(
                        show,
                        onPauseResume: () => PauseResume_Click(null!, null!),
                        onCancel: () => CancelDownload_Click(null!, null!),
                        isPaused: _isPaused);
                }

                if (FindName("ControlButtonsPanel") is StackPanel controlPanel)
                {
                    controlPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                }

                if (show)
                {
                    if (FindName("PauseResumeButton") is Button pauseBtn)
                    {
                        pauseBtn.Content = "Pause";
                        pauseBtn.Tag = FindResource("Icon.Pause");
                        pauseBtn.IsEnabled = true;
                    }

                    if (FindName("CancelDownloadButton") is Button cancelBtn)
                    {
                        cancelBtn.IsEnabled = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error in ShowControlButtons: {ex.Message}");
            }
        }

        private async Task PauseCheckAsync()
        {
            while (_isPaused)
            {
                await Task.Delay(100);
            }
        }

        private void PauseResume_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _isPaused = !_isPaused;

                var modal = WindowNavigator.GetProgressModal();
                if (modal != null)
                {
                    modal.UpdatePauseState(_isPaused);
                }

                if (_isPaused)
                {
                    Logger.Log("[GameBypassDetailView] Download paused");

                    // Update UI to show Resume button
                    if (FindName("PauseResumeButton") is Button pauseBtn)
                    {
                        pauseBtn.Content = "Resume";
                        pauseBtn.Tag = FindResource("Icon.Play");
                    }

                    if (FindName("ProgressStatus") is TextBlock statusText)
                        statusText.Text = "Download paused...";

                    modal?.UpdateStatus("Download paused...");
                }
                else
                {
                    Logger.Log("[GameBypassDetailView] Download resumed");

                    // Update UI to show Pause button
                    if (FindName("PauseResumeButton") is Button resumeBtn)
                    {
                        resumeBtn.Content = "Pause";
                        resumeBtn.Tag = FindResource("Icon.Pause");
                    }

                    if (FindName("ProgressStatus") is TextBlock statusText)
                        statusText.Text = "Downloading bypass file...";

                    modal?.UpdateStatus("Downloading bypass file...");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error in PauseResume_Click: {ex.Message}");
            }
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_downloadCancellationTokenSource == null)
                    return;

                Logger.Log("[GameBypassDetailView] Cancelling download...");

                // Resume if paused so cancellation can take effect immediately
                _isPaused = false;

                _downloadCancellationTokenSource.Cancel();

                if (FindName("ProgressStatus") is TextBlock statusText)
                    statusText.Text = "Cancelling download...";

                if (FindName("CancelDownloadButton") is Button cancelBtn)
                    cancelBtn.IsEnabled = false;

                if (FindName("PauseResumeButton") is Button pauseBtn)
                    pauseBtn.IsEnabled = false;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error in CancelDownload_Click: {ex.Message}");
            }
        }

        private async void AddToLibrary_Click(object sender, RoutedEventArgs e)
            => await ApplyBypassAsync();

        public async Task ApplyBypassAsync()
        {
            string? tempZip = null;
            string? extractDir = null;
            try
            {
                if (_currentFile == null)
                {
                    ModernMessageBox.Show("No file selected", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (_currentFile.AppId.HasValue && SteamHelper.IsGameValidating(_currentFile.AppId.Value))
                {
                    ModernMessageBox.Show(
                        $"Steam is currently verifying and validating files for '{_currentFile.Name}'.\n\n" +
                        "Please wait until Steam finishes validating game files before applying the bypass.",
                        "Steam Validation In Progress",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                if (FindName("AddToLibraryButton") is Button addBtn)
                    addBtn.IsEnabled = false;

                // Initialize cancellation token source for this download
                _downloadCancellationTokenSource = new CancellationTokenSource();
                _isPaused = false;

                ShowLoadingState(true, "Verifying game installation...", "Checking Steam library...");
                UpdateProgressStep(1);

                // Cek apakah game sudah terinstal via SteamHelper (direct ACF + common + manifest check)
                string? gameFolder = null;
                if (_currentFile.AppId.HasValue && _currentFile.AppId.Value > 0)
                {
                    gameFolder = SteamHelper.GetGameInstallationPath(_currentFile.AppId.Value, _currentFile.Name);
                }

                // Fallback: If not found automatically, prompt user to select folder manually
                if (string.IsNullOrEmpty(gameFolder) || !Directory.Exists(gameFolder))
                {
                    var browsePrompt = ModernMessageBox.Show(
                        $"The game installation folder for '{_currentFile.Name}' was not detected automatically in your Steam libraries.\n\n" +
                        "Would you like to manually locate and select your game directory?",
                        "Game Folder Not Found",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (browsePrompt == MessageBoxResult.Yes)
                    {
                        var folderDialog = new Microsoft.Win32.OpenFolderDialog
                        {
                            Title = $"Select Game Installation Directory for '{_currentFile.Name}'"
                        };
                        if (folderDialog.ShowDialog() == true && Directory.Exists(folderDialog.FolderName))
                        {
                            gameFolder = folderDialog.FolderName;
                        }
                    }
                }

                bool isInstalled = !string.IsNullOrEmpty(gameFolder) && Directory.Exists(gameFolder);
                if (!isInstalled)
                {
                    ShowResultNotification(false, "✗ Game not installed in Steam library!");
                    ShowControlButtons(false);
                    await Task.Delay(2000);
                    ShowLoadingState(false);
                    if (FindName("AddToLibraryButton") is Button btnError)
                        btnError.IsEnabled = true;
                    return;
                }

                ShowLoadingState(true, "Downloading bypass file...", GetCurrentFileSizeDetail());
                ShowControlButtons(true);
                UpdateProgressStep(2);

                // 1. Download the archive from its catalog provider.
                string r2Key = _currentFile.FileName;
                Logger.Log($"[GameBypassDetailView] Downloading from {_currentFile.StorageProvider}. FileName: '{_currentFile.FileName}'");
                tempZip = Path.Combine(Path.GetTempPath(), $"bypass_{Guid.NewGuid()}.zip");
                try
                {
                    var progress = new Progress<int>(p =>
                    {
                        Dispatcher.Invoke(() =>
                        {
                            string sizeDetail = !string.IsNullOrWhiteSpace(_currentFile?.FileSize)
                                ? $"Size: {_currentFile.FileSize}"
                                : "Cloudflare R2";
                            string statusStr = $"Downloading bypass ({p}%)...";
                            string detailStr = $"{sizeDetail} • Streaming archive package";

                            var modal = WindowNavigator.GetProgressModal();
                            if (modal != null)
                            {
                                modal.SetProgress(p, 100, false);
                                modal.UpdateStatus(statusStr, detailStr);
                            }

                            if (FindName("ProgressBar") is ProgressBar pb)
                            {
                                pb.IsIndeterminate = false;
                                pb.Value = p;
                            }
                            if (FindName("ProgressStatus") is TextBlock statusText)
                                statusText.Text = statusStr;
                            if (FindName("ProgressDetail") is TextBlock detailText)
                                detailText.Text = detailStr;
                        });
                    });

                    if (string.Equals(_currentFile.StorageProvider, "github", StringComparison.OrdinalIgnoreCase))
                    {
                        await GitHubReleaseStorageService.DownloadAssetToPathAsync(
                            _currentFile.FileUrl,
                            tempZip,
                            progress,
                            _downloadCancellationTokenSource.Token,
                            PauseCheckAsync);
                    }
                    else
                    {
                        await SteamPluginManager.R2Config.DownloadFileToPathAsync(r2Key, tempZip, progress, _downloadCancellationTokenSource.Token, PauseCheckAsync);
                    }
                    var zipInfo = new FileInfo(tempZip);
                    Logger.Log($"[GameBypassDetailView] Download success. Size: {zipInfo.Length} bytes");
                }
                catch (OperationCanceledException ex)
                {
                    Logger.Log($"[GameBypassDetailView] Download cancelled by user. Exception: {ex.Message}");
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    ShowResultNotification(false, "✗ Download cancelled!");
                    ShowLoadingState(false);
                    ShowControlButtons(false);
                    if (FindName("AddToLibraryButton") is Button btnCancel)
                        btnCancel.IsEnabled = true;
                    return;
                }
                catch (Exception exDownload)
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    Logger.Log($"[GameBypassDetailView] DownloadFileToPathAsync failed for key '{r2Key}'. Exception: {exDownload.Message}\nStackTrace: {exDownload.StackTrace}");
                    throw;
                }

                ShowControlButtons(false);
                ShowLoadingState(true, "Extracting bypass file...", "Unpacking archive contents...");
                UpdateProgressStep(3);

                var progressModal = WindowNavigator.GetProgressModal();
                if (progressModal != null)
                {
                    progressModal.SetProgress(0, 100, true);
                }

                // 2. Ekstrak file ZIP
                extractDir = Path.Combine(Path.GetTempPath(), $"bypass_extract_{Guid.NewGuid()}");
                Directory.CreateDirectory(extractDir);
                await Task.Run(() => ZipFile.ExtractToDirectory(tempZip, extractDir));

                // Temporary ZIP is no longer needed once extracted
                try { File.Delete(tempZip); } catch { }

                ShowLoadingState(true, "Checking target folder...", "Verifying directory structure...");
                UpdateProgressStep(4);

                // 3. Cari folder target yang paling sesuai berdasarkan isi ekstrak
                if (string.IsNullOrEmpty(gameFolder) || !Directory.Exists(gameFolder))
                {
                    ShowResultNotification(false, "✗ Game folder not found!");
                    ShowLoadingState(false);
                    ShowControlButtons(false);
                    if (FindName("AddToLibraryButton") is Button btnError)
                        btnError.IsEnabled = true;
                    return;
                }

                string? targetFolder = FindBestTargetFolder(gameFolder, extractDir);
                if (string.IsNullOrEmpty(targetFolder))
                {
                    ShowResultNotification(false, "✗ Cannot determine target folder!");
                    ShowLoadingState(false);
                    ShowControlButtons(false);
                    if (FindName("AddToLibraryButton") is Button btnExeError)
                        btnExeError.IsEnabled = true;
                    return;
                }

                ShowLoadingState(true, "Applying bypass files to game folder...", "Deploying files...");

                // 4. Copy file hasil ekstrak ke target folder (backup file asli yang akan ditimpa)
                var allFiles = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories);
                var backedUpRelPaths = new List<string>();
                int backupAppId = _currentFile.AppId ?? 0;
                int totalFiles = allFiles.Length;
                int currentFileIndex = 0;

                foreach (var file in allFiles)
                {
                    currentFileIndex++;
                    string relPath = Path.GetRelativePath(extractDir, file);
                    string targetPath = Path.Combine(targetFolder, relPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

                    bool fileExists = File.Exists(targetPath);
                    if (fileExists && backupAppId > 0 &&
                        OnlineFixTrackerService.TryBackupOriginalBypassFile(backupAppId, targetFolder, relPath))
                    {
                        backedUpRelPaths.Add(relPath);
                    }
                    File.Copy(file, targetPath, true);

                    int pct = totalFiles > 0 ? (int)((currentFileIndex / (double)totalFiles) * 100) : 100;
                    if (progressModal != null)
                    {
                        progressModal.SetProgress(pct, 100, false);
                        progressModal.UpdateStatus($"Copying files ({currentFileIndex}/{totalFiles})", relPath);
                    }

                    if (fileExists)
                    {
                        Logger.Log($"[GameBypassDetailView] Replaced existing file: {relPath}");
                    }
                    else
                    {
                        Logger.Log($"[GameBypassDetailView] Added new file: {relPath}");
                    }
                }

                if (_currentFile.AppId is int bypassAppId && bypassAppId > 0)
                {
                    var bypassRelPaths = allFiles.Select(f => Path.GetRelativePath(extractDir, f)).ToList();
                    OnlineFixTrackerService.SaveBypassRecord(bypassAppId, _currentFile.Name ?? "Steam Game", targetFolder, bypassRelPaths, backedUpRelPaths);
                }

                string? customLaunchIssue = null;
                string? launchExecutable = null;
                string? launchArguments = null;
                try
                {
                    if (_currentFile.AppId is int appId)
                    {
                        UpdateCustomLaunchLoadingStatus(
                            "Checking for admin custom launch...",
                            "Looking for admin-recommended Steam launch options.");

                        await CustomLaunchTutorialService.ApplyAdminConfiguredTutorialToLocalGameAsync(
                            appId,
                            "GAMEBYPASS",
                            gameFolder!,
                            onTutorialFound: tutorial =>
                            {
                                launchExecutable = tutorial.RecommendedExecutable;
                                launchArguments = tutorial.RecommendedArguments;
                                BeginCustomLaunchWorkflow(appId, launchExecutable, launchArguments);
                            },
                            onProgress: progress =>
                            {
                                if (progress.Failed)
                                    customLaunchIssue = progress.Detail;
                                UpdateCustomLaunchLoadingStatus(progress, launchExecutable ?? string.Empty, launchArguments ?? string.Empty);
                            });
                    }
                }
                catch (Exception ex)
                {
                    customLaunchIssue = ex.Message;
                    if (launchExecutable != null)
                    {
                        UpdateCustomLaunchLoadingStatus(
                            new SteamLaunchProgress(2, false, "Could not apply custom launch", ex.Message, Failed: true),
                            launchExecutable,
                            launchArguments ?? string.Empty);
                    }
                    Logger.Log($"[GameBypassDetailView] Bypass applied, but recommended Steam launch options could not be applied: {ex.Message}");
                }

                if (customLaunchIssue == null)
                    UpdateProgressStep(4, true);
                string successMessage = $"Successfully applied bypass to '{_currentFile.Name}'!";
                if (!string.IsNullOrWhiteSpace(customLaunchIssue))
                    successMessage += $"\n\nCustom launch issue: {customLaunchIssue}";
                ShowResultNotification(true, successMessage);
                await Task.Delay(1500);

                if (FindName("AddToLibraryButton") is Button btnSuccess)
                    btnSuccess.IsEnabled = true;

                ShowLoadingState(false);
                ShowControlButtons(false);
                Logger.Log($"[GameBypassDetailView] ✓ Successfully applied bypass: {_currentFile.Name}");

                UpdateAddToLibraryButton();
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Apply bypass error: {ex.Message}");

                ShowResultNotification(false, $"✗ Error: {ex.Message}");
                await Task.Delay(1500);

                ShowLoadingState(false);
                ShowControlButtons(false);
                if (FindName("AddToLibraryButton") is Button btnError)
                    btnError.IsEnabled = true;
            }
            finally
            {
                _downloadCancellationTokenSource?.Dispose();
                _downloadCancellationTokenSource = null;
                _isPaused = false;
                try { if (!string.IsNullOrEmpty(tempZip) && File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                try { if (!string.IsNullOrEmpty(extractDir) && Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
            }

        }

        private async void RestoreGame_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFile?.AppId is not int appId || appId <= 0)
            {
                ModernMessageBox.Show("Invalid game AppID for restore.", "Restore Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string? gameFolder = SteamHelper.GetGameInstallationPath(appId, _currentFile.Name);
            var bypassRecord = OnlineFixTrackerService.GetBypassRecord(appId, gameFolder);
            if ((string.IsNullOrEmpty(gameFolder) || !Directory.Exists(gameFolder))
                && bypassRecord != null
                && Directory.Exists(bypassRecord.TargetFolder))
            {
                gameFolder = bypassRecord.TargetFolder;
            }

            if (string.IsNullOrEmpty(gameFolder) || !Directory.Exists(gameFolder))
            {
                ModernMessageBox.Show("The game installation folder could not be found.", "Game Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var backedUpPaths = OnlineFixTrackerService.GetBackedUpBypassRelativePaths(appId);
            if (bypassRecord == null && backedUpPaths.Count == 0)
            {
                ModernMessageBox.Show(
                    "No local bypass manifest or original file backup was found for this game. Nothing was changed.",
                    "No Local Backup",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (GameProcessService.IsGameRunning(appId, null, gameFolder))
            {
                ModernMessageBox.Show("Please close the game before restoring original files.", "Game Running", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = ModernMessageBox.Show(
                $"Restore original files for '{_currentFile.Name}'?\n\n" +
                $"• Files tracked for removal: {bypassRecord?.InstalledRelativePaths.Count ?? 0}\n" +
                $"• Local original backups available: {backedUpPaths.Count}\n\n" +
                "No Steam file verification will be triggered.",
                "Restore Original Game Files",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;

            var applyBtn = FindName("AddToLibraryButton") as Button;
            var restoreBtn = FindName("RestoreGameButton") as Button;
            if (applyBtn != null) applyBtn.IsEnabled = false;
            if (restoreBtn != null) restoreBtn.IsEnabled = false;

            try
            {
                ShowLoadingState(true, "Restoring original game files...", "Removing bypass files and restoring local backups...");

                string targetFolder = bypassRecord != null && !string.IsNullOrEmpty(bypassRecord.TargetFolder) && Directory.Exists(bypassRecord.TargetFolder)
                    ? bypassRecord.TargetFolder
                    : gameFolder;

                int deletedCount = 0;
                if (bypassRecord != null)
                {
                    foreach (var relPath in bypassRecord.InstalledRelativePaths)
                    {
                        try
                        {
                            string fullPath = Path.Combine(targetFolder, relPath);
                            if (!File.Exists(fullPath))
                                continue;

                            var attr = File.GetAttributes(fullPath);
                            if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                                File.SetAttributes(fullPath, attr & ~FileAttributes.ReadOnly);
                            File.Delete(fullPath);
                            deletedCount++;
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[GameBypassDetailView] Failed to delete bypass file '{relPath}': {ex.Message}");
                        }
                    }
                }

                OnlineFixTrackerService.CleanEmptySubdirectories(gameFolder);

                var (restoredCount, failedRestoreCount, _) =
                    OnlineFixTrackerService.RestoreOriginalBypassBackups(appId, targetFolder);

                if (SteamLaunchOptionsService.Shared.IsModified(appId))
                {
                    var restoreResult = await Task.Run(() => SteamLaunchOptionsService.Shared.Restore(appId));
                    if (!restoreResult.Success)
                    {
                        ModernMessageBox.Show(
                            $"Bypass files were restored, but Steam launch options could not be restored: {restoreResult.Error}",
                            "Launch Options Restore Failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }

                OnlineFixTrackerService.DeleteBypassRecord(appId, gameFolder, deleteBackups: failedRestoreCount == 0);

                if (failedRestoreCount > 0)
                {
                    ShowResultNotification(false, $"Removed {deletedCount} bypass file(s), restored {restoredCount}, but {failedRestoreCount} backup file(s) failed to restore. Backups were kept for retry.");
                    await Task.Delay(2500);
                }
                else
                {
                    string message = restoredCount > 0
                        ? $"✓ Restored {restoredCount} original file(s) and removed {deletedCount} bypass file(s) without Steam verification!"
                        : $"✓ Removed {deletedCount} bypass file(s)! (No local backups were recorded.)";
                    ShowResultNotification(true, message);
                    await Task.Delay(2000);
                }

                ShowLoadingState(false);
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error in RestoreGame_Click: {ex.Message}");
                ShowResultNotification(false, $"✗ Failed to restore original files: {ex.Message}");
                await Task.Delay(2000);
                ShowLoadingState(false);
            }
            finally
            {
                if (applyBtn != null) applyBtn.IsEnabled = true;
                UpdateAddToLibraryButton();
            }
        }

        /// <summary>
        /// Cari folder yang berisi game executable (.exe)
        /// Prioritas: 1. exe di root, 2. exe non-dlc, 3. root folder (fallback)
        /// </summary>
        private string? FindGameExecutableFolder(string gameFolderPath)
        {
            try
            {
                if (string.IsNullOrEmpty(gameFolderPath) || !Directory.Exists(gameFolderPath))
                    return null;

                // Step 1: Cari .exe files di root folder terlebih dahulu (bukan di subfolder)
                var rootExeFiles = Directory.GetFiles(gameFolderPath, "*.exe", SearchOption.TopDirectoryOnly);

                if (rootExeFiles.Length > 0)
                {
                    // Prioritas exe terbesar (main executable biasanya lebih besar)
                    string largestExe = rootExeFiles
                        .OrderByDescending(f => new FileInfo(f).Length)
                        .First();

                    string exeFolder = Path.GetDirectoryName(largestExe);
                    Logger.Log($"[GameBypassDetailView] Found main game executable at root: {largestExe}");
                    return exeFolder;
                }

                // Step 2: Fallback - cari semua exe tapi hindari yang di folder dlc
                var allExeFiles = Directory.GetFiles(gameFolderPath, "*.exe", SearchOption.AllDirectories)
                    .Where(f => !f.Contains(Path.Combine(gameFolderPath, "dlc"), StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                if (allExeFiles.Length > 0)
                {
                    // Prioritas exe terbesar
                    string largestExe = allExeFiles
                        .OrderByDescending(f => new FileInfo(f).Length)
                        .First();

                    string exeFolder = Path.GetDirectoryName(largestExe);
                    Logger.Log($"[GameBypassDetailView] Found game executable (non-dlc) at: {largestExe}");
                    return exeFolder;
                }

                // Step 3: Jika tidak ada exe, gunakan root game folder sebagai fallback
                Logger.Log($"[GameBypassDetailView] No .exe found, using root game folder as fallback: {gameFolderPath}");
                return gameFolderPath;
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error finding game executable: {ex.Message}");
                // Fallback ke root folder jika ada error
                return gameFolderPath;
            }
        }

        private string? FindBestTargetFolder(string gameFolderPath, string extractDir)
        {
            if (TryUseRootReplaceFolder(gameFolderPath, extractDir))
            {
                Logger.Log($"[GameBypassDetailView] Applying extracted files to root game folder: {gameFolderPath}");
                return gameFolderPath;
            }

            return FindGameExecutableFolder(gameFolderPath);
        }

        private bool TryUseRootReplaceFolder(string gameFolderPath, string extractDir)
        {
            try
            {
                if (string.IsNullOrEmpty(gameFolderPath) || !Directory.Exists(gameFolderPath) ||
                    string.IsNullOrEmpty(extractDir) || !Directory.Exists(extractDir))
                {
                    return false;
                }

                foreach (var extractedFile in Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories))
                {
                    string relPath = Path.GetRelativePath(extractDir, extractedFile);
                    string rootMatchPath = Path.Combine(gameFolderPath, relPath);

                    if (File.Exists(rootMatchPath) || Directory.Exists(rootMatchPath))
                        return true;

                    var parts = relPath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                    {
                        string topLevelPath = Path.Combine(gameFolderPath, parts[0]);
                        if (File.Exists(topLevelPath) || Directory.Exists(topLevelPath))
                            return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameBypassDetailView] Error checking root match target folder: {ex.Message}");
            }

            return false;
        }
    }
}
#pragma warning restore CS0103 // The name does not exist
