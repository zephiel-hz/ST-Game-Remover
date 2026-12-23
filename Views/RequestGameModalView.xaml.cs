using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SteamPluginManager.Helpers;
using SteamPluginManager.Services;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.ResourcePipeline;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Views
{
    public partial class RequestGameModalView : UserControl
    {
        private readonly HttpClient _httpClient;
        private Func<int, bool>? _isGameAvailableInApp;
        private Action? _onGameAddedOrRequested;

        private static readonly SolidColorBrush StageCompletedBgBrush = new((Color)ColorConverter.ConvertFromString("#2410B981"));
        private static readonly SolidColorBrush StageCompletedBorderBrush = new((Color)ColorConverter.ConvertFromString("#6610B981"));
        private static readonly SolidColorBrush StageCompletedBrush = new((Color)ColorConverter.ConvertFromString("#10B981"));
        private static readonly SolidColorBrush StageActiveRowBrush = new((Color)ColorConverter.ConvertFromString("#123B82F6"));
        private static readonly SolidColorBrush StageActiveTextBrush = new((Color)ColorConverter.ConvertFromString("#93C5FD"));
        private static readonly SolidColorBrush StageActiveBorderBrush = new((Color)ColorConverter.ConvertFromString("#4D3B82F6"));
        private static readonly SolidColorBrush StageFailedBgBrush = new((Color)ColorConverter.ConvertFromString("#24EF4444"));
        private static readonly SolidColorBrush StageFailedBorderBrush = new((Color)ColorConverter.ConvertFromString("#66EF4444"));
        private static readonly SolidColorBrush StageFailedBrush = new((Color)ColorConverter.ConvertFromString("#EF4444"));
        private static readonly SolidColorBrush StageFailedTextBrush = new((Color)ColorConverter.ConvertFromString("#FCA5A5"));
        private static readonly SolidColorBrush StageInactiveBgBrush = new((Color)ColorConverter.ConvertFromString("#1A202C"));
        private static readonly SolidColorBrush StageInactiveBorderBrush = new((Color)ColorConverter.ConvertFromString("#2D3748"));
        private static readonly SolidColorBrush StageMutedTextBrush = new((Color)ColorConverter.ConvertFromString("#94A3B8"));
        private static readonly SolidColorBrush StageWhiteBrush = new(Colors.White);
        private static readonly string[] DefaultStageDetails =
        {
            "Check display name",
            "Verify AppID on Steam Store",
            "Search upstream game source",
            "Upload to catalog or alert admin",
            "Check companion Online-Fix"
        };
        private int _activeSpinnerStage = -1;
        private TextBlock? GuideToggleChevronElement => ToggleRequestGuideButton?.Template?.FindName("GuideToggleChevron", ToggleRequestGuideButton) as TextBlock;

        internal sealed record RequestErrorGuideItem(string Code, string Title, string Description);

        private static readonly RequestErrorGuideItem[] RequestErrorCatalog =
        {
            new("REQ-001", "Empty Input", "No Steam AppID or URL was entered. Enter a numeric AppID or a valid Steam Store / SteamDB link."),
            new("REQ-002", "Invalid AppID or URL Format", "The input could not be parsed as a valid AppID or Steam Store / SteamDB URL (e.g. 730310)."),
            new("REQ-003", "Already Available In-App", "This game is already in the app catalog. Search for it directly instead of submitting a request."),
            new("REQ-004", "Display Name Missing", "Your profile display name is not set. Set a display name on the Dashboard before requesting."),
            new("REQ-005", "AppID Not Found on Steam", "The AppID could not be verified on Steam Store or SteamDB. Double-check the AppID and try again."),
            new("REQ-006", "Source Credential Rejected", "The upstream Hubcap API key or lua.tools cookie expired or was rejected; admin notification is triggered automatically."),
            new("REQ-007", "Source Download / Format Error", "The upstream game asset service returned an unexpected HTTP error or malformed response."),
            new("REQ-008", "Discord Notification Failed", "The Discord webhook is missing or failed to deliver the fallback request to admin."),
            new("REQ-009", "Unexpected Request Error", "An unexpected network or runtime exception occurred while processing the request.")
        };

        internal static IReadOnlyList<RequestErrorGuideItem> GetErrorGuideItems() => RequestErrorCatalog;

        public bool IsOpen { get; private set; }
        public bool IsStandaloneHost { get; set; }
        public event Action? ModalClosed;

        public RequestGameModalView()
        {
            InitializeComponent();
            _httpClient = SharedHttpClient.Instance;
            if (ErrorGuideItems != null)
                ErrorGuideItems.ItemsSource = RequestErrorCatalog;
        }

        public void ShowModal(Func<int, bool>? isGameAvailableInApp = null, Action? onGameAddedOrRequested = null)
        {
            _isGameAvailableInApp = isGameAvailableInApp;
            _onGameAddedOrRequested = onGameAddedOrRequested;

            Dispatcher.Invoke(() =>
            {
                IsOpen = true;
                HideRequestProgress();
                ResetRequestStages();

                if (RequestFlowGuideContent != null)
                {
                    RequestFlowGuideContent.Visibility = Visibility.Collapsed;
                    SetGuideChevron(isOpen: false);
                }

                ClearRequestValidation();

                if (SubmitRequestButton != null)
                {
                    SubmitRequestButton.IsEnabled = true;
                    SubmitRequestButton.Content = "Submit";
                }

                if (CancelRequestButton != null)
                {
                    CancelRequestButton.IsEnabled = true;
                    CancelRequestButton.Content = "Cancel";
                }

                if (CloseModalButton != null)
                    CloseModalButton.IsEnabled = true;

                if (ProgressAppIdText != null)
                    ProgressAppIdText.Text = string.Empty;

                if (RequestUrlTextBox != null)
                {
                    RequestUrlTextBox.Text = string.Empty;
                }

                if (IsStandaloneHost)
                {
                    this.Visibility = Visibility.Visible;
                }
                else
                {
                    var mainShell = WindowNavigator.GetMainShell();
                    if (mainShell != null)
                    {
                        mainShell.ShowGlobalModal(this);
                    }
                    else
                    {
                        this.Visibility = Visibility.Visible;
                    }
                }

                RequestUrlTextBox?.Focus();
            });
        }

        public void HideModal()
        {
            Dispatcher.Invoke(() =>
            {
                IsOpen = false;
                HideRequestProgress();

                if (IsStandaloneHost)
                {
                    this.Visibility = Visibility.Collapsed;
                    ModalClosed?.Invoke();
                }
                else
                {
                    var mainShell = WindowNavigator.GetMainShell();
                    if (mainShell != null)
                    {
                        mainShell.HideGlobalModal();
                    }
                    else
                    {
                        this.Visibility = Visibility.Collapsed;
                    }
                }
            });
        }

        private void SetGuideChevron(bool isOpen)
        {
            var chevron = GuideToggleChevronElement;
            if (chevron != null)
                chevron.Text = isOpen ? "\uE70D" : "\uE76C";
        }

        private void ToggleRequestGuideButton_Click(object sender, RoutedEventArgs e)
        {
            if (RequestFlowGuideContent == null) return;

            bool isCurrentlyVisible = RequestFlowGuideContent.Visibility == Visibility.Visible;
            RequestFlowGuideContent.Visibility = isCurrentlyVisible ? Visibility.Collapsed : Visibility.Visible;
            SetGuideChevron(isOpen: !isCurrentlyVisible);
        }

        private void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText() && RequestUrlTextBox != null)
                {
                    RequestUrlTextBox.Text = Clipboard.GetText().Trim();
                    RequestUrlTextBox.CaretIndex = RequestUrlTextBox.Text.Length;
                    RequestUrlTextBox.Focus();
                }
            }
            catch { }
        }

        private void RequestUrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ClearRequestValidation();
        }

        private void Modal_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && (CancelRequestButton?.IsEnabled ?? true))
            {
                HideModal();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && RequestInputSection?.Visibility == Visibility.Visible && (SubmitRequestButton?.IsEnabled ?? false))
            {
                SubmitRequestButton_Click(SubmitRequestButton, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void CancelRequestButton_Click(object sender, RoutedEventArgs e)
        {
            HideModal();
        }

        private async void SubmitRequestButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (SubmitRequestButton?.Content?.ToString() == "Done" || SubmitRequestButton?.Content?.ToString() == "Close")
                {
                    HideModal();
                    return;
                }

                SubmitRequestButton.IsEnabled = false;
                CancelRequestButton.IsEnabled = false;
                if (CloseModalButton != null) CloseModalButton.IsEnabled = false;
                ClearRequestValidation();

                var input = RequestUrlTextBox?.Text?.Trim() ?? string.Empty;

                if (string.IsNullOrWhiteSpace(input))
                {
                    ShowRequestError("REQ-001", "Please enter a Steam AppID or URL.");
                    return;
                }

                int appId = 0;
                string steamUrl = string.Empty;

                // Check if the input is a pure numeric AppID (e.g. 730310)
                if (int.TryParse(input, out int parsedAppId) && parsedAppId > 0)
                {
                    appId = parsedAppId;
                    steamUrl = $"https://store.steampowered.com/app/{appId}/";
                }
                else
                {
                    // Extract AppID from Steam Store or SteamDB URL
                    var appIdMatch = Regex.Match(input, @"(?:store\.steampowered\.com/app|steamdb\.info/app)/(\d+)", RegexOptions.IgnoreCase);
                    if (appIdMatch.Success && int.TryParse(appIdMatch.Groups[1].Value, out int extractedAppId) && extractedAppId > 0)
                    {
                        appId = extractedAppId;
                        steamUrl = input;
                    }
                    else
                    {
                        ShowRequestError("REQ-002", "Invalid input. Please enter a numeric Steam AppID (e.g. 730310) or a valid Steam Store / SteamDB URL.");
                        return;
                    }
                }

                // Check if game already exists in-app
                if (_isGameAvailableInApp != null && _isGameAvailableInApp(appId))
                {
                    ShowRequestError("REQ-003", "Game already available in-app.");
                    return;
                }

                if (ProgressAppIdText != null)
                    ProgressAppIdText.Text = $"#{appId}";

                SetRequestStage(1, "Validating profile...");
                var displayName = await DashboardView.GetCurrentDisplayNameAsync();
                Logger.Log($"[RequestGameModalView] Display name check: '{displayName}'");
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    HideRequestProgress();
                    ShowRequestError("REQ-004", "Display name must be set before requesting a game. Please set your display name in the Dashboard.");
                    return;
                }

                // Collapse guide card during progress to keep view focused on the live stages
                if (RequestFlowGuideContent != null)
                {
                    RequestFlowGuideContent.Visibility = Visibility.Collapsed;
                    SetGuideChevron(isOpen: false);
                }

                // Stage 2: Verify AppID is valid and exists on Steam Store or SteamDB
                SetRequestStage(2, $"Verifying AppID {appId} on Steam...");
                var (isValidApp, verifiedGameName) = await ValidateSteamAppIdAsync(appId);
                if (!isValidApp)
                {
                    HideRequestProgress();
                    ShowRequestError("REQ-005", $"AppID {appId} was not found on Steam Store or SteamDB. Please verify the AppID and try again.");
                    return;
                }

                RequestSourceDownloadResult sourceResult;
                try
                {
                    sourceResult = await RequestSourceService.DownloadAsync(
                        appId,
                        verifiedGameName,
                        status => Dispatcher.Invoke(() => SetRequestStage(3, status)));
                }
                catch (RequestSourceCredentialException ex)
                {
                    Logger.Log($"[RequestGameModalView] {ex.SourceName} credential rejected for AppID {appId}.");
                    SetRequestStage(4, $"Notifying admin about invalid {ex.SourceName} credentials...");
                    bool alertSent = await SendCredentialFailureDiscordAsync(
                        appId,
                        verifiedGameName,
                        steamUrl,
                        displayName,
                        ex.SourceName);
                    HideRequestProgress();
                    ShowRequestError("REQ-006", alertSent
                        ? $"{ex.Message} The admin has been notified."
                        : $"{ex.Message} The admin notification could not be sent.");
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is InvalidDataException)
                {
                    Logger.Log($"[RequestGameModalView] Source download error for AppID {appId}: {ex.Message}");
                    HideRequestProgress();
                    ShowRequestError("REQ-007", ex.Message);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(sourceResult.CredentialWarning))
                {
                    Logger.Log($"[RequestGameModalView] lua.tools cookie alert: {sourceResult.CredentialWarning}");
                    await SendCredentialFailureDiscordAsync(
                        appId,
                        verifiedGameName,
                        steamUrl,
                        displayName,
                        "lua.tools cookie");
                }

                List<DownloadedGameFile>? downloadedFiles = sourceResult.NotFound
                    ? null
                    : sourceResult.Files;
                string? requestSourceResult = sourceResult.NotFound
                    ? $"Game not found in {sourceResult.Source}."
                    : null;

                // Stage 4: Deploy / Discord
                if (downloadedFiles != null && downloadedFiles.Count > 0)
                {
                    SetRequestStage(4, "Uploading to Cloud...");
                    var (uploadSuccess, uploadMsg, gameName) = await ManifestCatalogService.UploadFolderToSupabaseAsync(
                        appId,
                        downloadedFiles,
                        status => Dispatcher.Invoke(() => SetRequestStage(4, status)),
                        fallbackGameName: verifiedGameName,
                        isDenuvoOverride: sourceResult.IsDenuvo);

                    if (uploadSuccess)
                    {
                        _onGameAddedOrRequested?.Invoke();

                        // Stage 5: Online-Fix Automated Processing
                        SetRequestStage(5, "Checking Online-Fix resources...");

                        bool onlineFixFound = false;
                        string onlineFixDetail = string.Empty;

                        if (ServiceConfiguration.Current.ResourceSource.AutoProcessOnManifestSuccess)
                        {
                            try
                            {
                                var coordinator = new ResourceWorkflowCoordinator();
                                var progressReporter = new Progress<ResourceWorkflowProgress>(p =>
                                {
                                    Dispatcher.Invoke(() =>
                                    {
                                        SetRequestStage(5, p.Message);
                                        if (RequestProgressBar != null)
                                        {
                                            if (p.Percentage > 0 && p.Percentage <= 100)
                                            {
                                                RequestProgressBar.IsIndeterminate = false;
                                                RequestProgressBar.Value = p.Percentage;
                                            }
                                            else
                                            {
                                                RequestProgressBar.IsIndeterminate = true;
                                            }
                                        }
                                    });
                                });

                                var result = await coordinator.ExecuteWorkflowAsync(appId, gameName, progressReporter);
                                if (result.Success)
                                {
                                    onlineFixFound = true;
                                    onlineFixDetail = "Online-Fix archive successfully repacked and uploaded to its Cloudflare R2 account.";
                                    Logger.Log($"[RequestGameModalView] Companion resource successfully processed and uploaded to B2: {result.RemoteStorageKey}");
                                }
                                else if (result.FinalStage == WorkflowStage.NotFound)
                                {
                                    onlineFixDetail = "No Online-Fix file available for this game on source.";
                                    Logger.Log($"[RequestGameModalView] Companion Online-Fix not found for '{gameName}'.");
                                }
                                else
                                {
                                    onlineFixDetail = $"Online-Fix processing: {result.ErrorMessage}";
                                    Logger.Log($"[RequestGameModalView] Companion Online-Fix status: {result.FinalStage} - {result.ErrorMessage}");
                                }
                            }
                            catch (Exception ex)
                            {
                                onlineFixDetail = $"Online-Fix note: {ex.Message}";
                                Logger.Log($"[RequestGameModalView] Companion resource pipeline exception: {ex.Message}");
                            }
                        }

                        // Mark all stages 1-5 as completed (Stage 5 reflects whether online-fix was found)
                        string finalMessage = onlineFixFound
                            ? "All completed! Manifest and Online-Fix are ready."
                            : (!string.IsNullOrEmpty(onlineFixDetail)
                                ? $"Completed! {onlineFixDetail}"
                                : "Completed! Manifest is ready in catalog.");

                        SetRequestStage(6, finalMessage, onlineFixFound);

                        if (RequestProgressBar != null)
                        {
                            RequestProgressBar.IsIndeterminate = false;
                            RequestProgressBar.Value = 100;
                        }

                        // Auto-refresh views and caches immediately
                        HZManifestView.InvalidateCache();
                        OnlineFixView.InvalidateCache();
                        GameBypassView.InvalidateCache();
                        DashboardView.InvalidateCache();
                        WindowNavigator.RefreshOnlineFixView();
                        _ = DashboardView.RefreshNewestManifestsAsync();

                        // Jeda singkat agar pengguna dapat melihat semua indikator hijau (completed)
                        await Task.Delay(1400);

                        // Auto-close modal permintaan game
                        HideModal();
                        return;
                    }
                    else
                    {
                        requestSourceResult = $"Files found in {sourceResult.Source}, but cloud upload failed: {uploadMsg}";
                        Logger.Log($"[RequestGameModalView] Upload to Supabase failed: {uploadMsg}. Proceeding with Discord request.");
                    }
                }
                else if (sourceResult.NotFound)
                {
                    Logger.Log($"[RequestGameModalView] Game {appId} not found in {sourceResult.Source}. Proceeding with Discord request.");
                }

                // One request webhook carries both the source result and the admin request.
                SetRequestStage(4, "Sending request to Discord Admin...");
                var (success, _) = await SendDiscordRequestAsync(
                    steamUrl,
                    appId,
                    requestSourceResult ?? $"Files found in {sourceResult.Source}, but could not be added automatically.");
                HideRequestProgress();
                if (success)
                {
                    ModernMessageBox.Show("Your request has been sent to the Discord Admin.", "Request Submitted", MessageBoxButton.OK, MessageBoxImage.Information);
                    HideModal();
                }
                else
                {
                    ShowRequestError("REQ-008", "Failed to send request. Please try again later.");
                }
            }
            catch (Exception ex)
            {
                HideRequestProgress();
                ShowRequestError("REQ-009", $"Request failed: {ex.Message}");
            }
            finally
            {
                SubmitRequestButton.IsEnabled = true;
                CancelRequestButton.IsEnabled = true;
                if (CloseModalButton != null) CloseModalButton.IsEnabled = true;
                SubmitRequestButton.Content = "Submit";
            }
        }

        #region Progress & Live Stage Stepper

        private void ResetRequestStages()
        {
            try
            {
                StopAllSpinners();

                var rows = new[] { Stage1Row, Stage2Row, Stage3Row, Stage4Row, Stage5Row };
                var dots = new[] { Stage1Dot, Stage2Dot, Stage3Dot, Stage4Dot, Stage5Dot };
                var icons = new[] { Stage1Icon, Stage2Icon, Stage3Icon, Stage4Icon, Stage5Icon };
                var spinners = new[] { Stage1Spinner, Stage2Spinner, Stage3Spinner, Stage4Spinner, Stage5Spinner };
                var labels = new[] { Stage1Label, Stage2Label, Stage3Label, Stage4Label, Stage5Label };
                var details = new[] { Stage1Detail, Stage2Detail, Stage3Detail, Stage4Detail, Stage5Detail };
                var statuses = new[] { Stage1Status, Stage2Status, Stage3Status, Stage4Status, Stage5Status };

                var muted = TryFindBrush("MutedForegroundBrush") ?? StageMutedTextBrush;
                var border = TryFindBrush("BorderBrush") ?? StageInactiveBorderBrush;
                var btnBg = TryFindBrush("ButtonBackgroundBrush") ?? StageInactiveBgBrush;

                for (int i = 0; i < 5; i++)
                {
                    if (rows[i] != null) rows[i].Background = Brushes.Transparent;
                    if (dots[i] != null)
                    {
                        dots[i].Visibility = Visibility.Visible;
                        dots[i].Background = btnBg;
                        dots[i].BorderBrush = border;
                    }
                    if (spinners[i] != null) spinners[i].Visibility = Visibility.Collapsed;
                    if (icons[i] != null)
                    {
                        icons[i].FontFamily = new FontFamily("Segoe UI");
                        icons[i].Text = (i + 1).ToString();
                        icons[i].Foreground = muted;
                    }
                    if (labels[i] != null) labels[i].Foreground = muted;
                    if (details[i] != null)
                    {
                        details[i].Text = DefaultStageDetails[i];
                        details[i].Foreground = muted;
                    }
                    if (statuses[i] != null)
                    {
                        statuses[i].Text = "—";
                        statuses[i].Foreground = muted;
                    }
                }

                if (RequestProgressBar != null)
                {
                    RequestProgressBar.IsIndeterminate = true;
                    RequestProgressBar.Value = 0;
                }

                UpdateStepBadge("STEP 1 / 5", StageActiveRowBrush, StageActiveBorderBrush, StageActiveTextBrush);
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] ResetRequestStages error: {ex.Message}");
            }
        }

        private void SetRequestStage(int activeStage, string detailMessage, bool stage5Success = true)
        {
            try
            {
                var rows = new[] { Stage1Row, Stage2Row, Stage3Row, Stage4Row, Stage5Row };
                var dots = new[] { Stage1Dot, Stage2Dot, Stage3Dot, Stage4Dot, Stage5Dot };
                var icons = new[] { Stage1Icon, Stage2Icon, Stage3Icon, Stage4Icon, Stage5Icon };
                var spinners = new[] { Stage1Spinner, Stage2Spinner, Stage3Spinner, Stage4Spinner, Stage5Spinner };
                var rotates = new[] { Stage1Rotate, Stage2Rotate, Stage3Rotate, Stage4Rotate, Stage5Rotate };
                var labels = new[] { Stage1Label, Stage2Label, Stage3Label, Stage4Label, Stage5Label };
                var details = new[] { Stage1Detail, Stage2Detail, Stage3Detail, Stage4Detail, Stage5Detail };
                var statuses = new[] { Stage1Status, Stage2Status, Stage3Status, Stage4Status, Stage5Status };

                var muted = TryFindBrush("MutedForegroundBrush") ?? StageMutedTextBrush;
                var border = TryFindBrush("BorderBrush") ?? StageInactiveBorderBrush;
                var btnBg = TryFindBrush("ButtonBackgroundBrush") ?? StageInactiveBgBrush;
                var foreground = TryFindBrush("ForegroundBrush") ?? StageWhiteBrush;
                var mdl2 = new FontFamily("Segoe MDL2 Assets");
                var uiFont = new FontFamily("Segoe UI");

                int newSpinnerStage = -1;

                for (int i = 0; i < 5; i++)
                {
                    int stageNum = i + 1;
                    if (stageNum < activeStage)
                    {
                        if (stageNum == 5 && !stage5Success)
                        {
                            if (rows[i] != null) rows[i].Background = Brushes.Transparent;
                            if (spinners[i] != null) spinners[i].Visibility = Visibility.Collapsed;
                            if (dots[i] != null)
                            {
                                dots[i].Visibility = Visibility.Visible;
                                dots[i].Background = StageFailedBgBrush;
                                dots[i].BorderBrush = StageFailedBorderBrush;
                            }
                            if (icons[i] != null)
                            {
                                icons[i].FontFamily = mdl2;
                                icons[i].Text = "\uE711";
                                icons[i].Foreground = StageFailedTextBrush;
                            }
                            if (labels[i] != null) labels[i].Foreground = StageFailedTextBrush;
                            if (details[i] != null && !string.IsNullOrWhiteSpace(detailMessage))
                                details[i].Text = detailMessage;
                            if (statuses[i] != null)
                            {
                                statuses[i].Text = "MISS";
                                statuses[i].Foreground = StageFailedTextBrush;
                            }
                        }
                        else
                        {
                            if (rows[i] != null) rows[i].Background = Brushes.Transparent;
                            if (spinners[i] != null) spinners[i].Visibility = Visibility.Collapsed;
                            if (dots[i] != null)
                            {
                                dots[i].Visibility = Visibility.Visible;
                                dots[i].Background = StageCompletedBgBrush;
                                dots[i].BorderBrush = StageCompletedBorderBrush;
                            }
                            if (icons[i] != null)
                            {
                                icons[i].FontFamily = mdl2;
                                icons[i].Text = "\uE73E";
                                icons[i].Foreground = StageCompletedBrush;
                            }
                            if (labels[i] != null) labels[i].Foreground = foreground;
                            if (statuses[i] != null)
                            {
                                statuses[i].Text = "OK";
                                statuses[i].Foreground = StageCompletedBrush;
                            }
                        }
                    }
                    else if (stageNum == activeStage)
                    {
                        newSpinnerStage = i;
                        if (rows[i] != null) rows[i].Background = StageActiveRowBrush;
                        if (dots[i] != null) dots[i].Visibility = Visibility.Collapsed;
                        if (spinners[i] != null) spinners[i].Visibility = Visibility.Visible;
                        if (labels[i] != null) labels[i].Foreground = foreground;
                        if (details[i] != null && !string.IsNullOrWhiteSpace(detailMessage))
                        {
                            details[i].Text = detailMessage;
                            details[i].Foreground = StageActiveTextBrush;
                        }
                        if (statuses[i] != null)
                        {
                            statuses[i].Text = "RUN";
                            statuses[i].Foreground = StageActiveTextBrush;
                        }
                    }
                    else
                    {
                        if (rows[i] != null) rows[i].Background = Brushes.Transparent;
                        if (spinners[i] != null) spinners[i].Visibility = Visibility.Collapsed;
                        if (dots[i] != null)
                        {
                            dots[i].Visibility = Visibility.Visible;
                            dots[i].Background = btnBg;
                            dots[i].BorderBrush = border;
                        }
                        if (icons[i] != null)
                        {
                            icons[i].FontFamily = uiFont;
                            icons[i].Text = stageNum.ToString();
                            icons[i].Foreground = muted;
                        }
                        if (labels[i] != null) labels[i].Foreground = muted;
                        if (details[i] != null)
                        {
                            details[i].Text = DefaultStageDetails[i];
                            details[i].Foreground = muted;
                        }
                        if (statuses[i] != null)
                        {
                            statuses[i].Text = "—";
                            statuses[i].Foreground = muted;
                        }
                    }
                }

                if (activeStage > 5)
                {
                    if (stage5Success)
                        UpdateStepBadge("DONE", StageCompletedBgBrush, StageCompletedBorderBrush, StageCompletedBrush);
                    else
                        UpdateStepBadge("PARTIAL", StageFailedBgBrush, StageFailedBorderBrush, StageFailedTextBrush);
                }
                else
                {
                    UpdateStepBadge($"STEP {Math.Clamp(activeStage, 1, 5)} / 5", StageActiveRowBrush, StageActiveBorderBrush, StageActiveTextBrush);
                }

                if (newSpinnerStage != _activeSpinnerStage)
                {
                    StopAllSpinners();
                    _activeSpinnerStage = newSpinnerStage;
                    if (newSpinnerStage >= 0 && rotates[newSpinnerStage] != null)
                    {
                        var animation = new DoubleAnimation
                        {
                            From = 0,
                            To = 360,
                            Duration = new Duration(TimeSpan.FromSeconds(1.0)),
                            RepeatBehavior = RepeatBehavior.Forever
                        };
                        rotates[newSpinnerStage].BeginAnimation(RotateTransform.AngleProperty, animation);
                    }
                }

                ShowRequestProgress();
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] SetRequestStage error: {ex.Message}");
            }
        }

        private Brush? TryFindBrush(string key) => TryFindResource(key) as Brush;

        private void UpdateStepBadge(string text, Brush bg, Brush border, Brush fg)
        {
            if (ProgressStepBadge != null)
            {
                ProgressStepBadge.Text = text;
                ProgressStepBadge.Foreground = fg;
            }
            if (ProgressStepBadgeBorder != null)
            {
                ProgressStepBadgeBorder.Background = bg;
                ProgressStepBadgeBorder.BorderBrush = border;
            }
        }

        private void ClearRequestValidation()
        {
            if (RequestValidationBanner != null)
                RequestValidationBanner.Visibility = Visibility.Collapsed;
            if (RequestValidationText != null)
                RequestValidationText.Text = string.Empty;
            if (InputFrame != null)
                InputFrame.Tag = null;
        }

        private void ShowRequestError(string errorCode, string message)
        {
            HideRequestProgress();
            if (RequestValidationCode != null)
                RequestValidationCode.Text = errorCode;
            if (RequestValidationText != null)
                RequestValidationText.Text = message;
            if (RequestValidationBanner != null)
                RequestValidationBanner.Visibility = Visibility.Visible;
            if (InputFrame != null)
                InputFrame.Tag = "Error";
        }

        private void ShowRequestProgress()
        {
            ClearRequestValidation();
            if (RequestInputSection != null)
                RequestInputSection.Visibility = Visibility.Collapsed;
            if (RequestProgressContainer != null)
                RequestProgressContainer.Visibility = Visibility.Visible;
            if (FooterHintText != null)
                FooterHintText.Text = "Please wait while we process this AppID.";
        }

        private void HideRequestProgress()
        {
            StopAllSpinners();
            if (RequestProgressContainer != null)
                RequestProgressContainer.Visibility = Visibility.Collapsed;
            if (RequestInputSection != null)
                RequestInputSection.Visibility = Visibility.Visible;
            if (FooterHintText != null)
                FooterHintText.Text = "Auto-checked first; queued if unavailable.";
        }

        private void StopAllSpinners()
        {
            _activeSpinnerStage = -1;
            var rotates = new[] { Stage1Rotate, Stage2Rotate, Stage3Rotate, Stage4Rotate, Stage5Rotate };
            foreach (var rotate in rotates)
            {
                try { rotate?.BeginAnimation(RotateTransform.AngleProperty, null); } catch { }
            }
        }

        #endregion

        #region Steam Verification & Discord Relay

        private Task<(bool isValid, string gameName)> ValidateSteamAppIdAsync(int appId)
            => ValidateSteamAppIdStaticAsync(appId);

        internal static async Task<(bool isValid, string gameName)> ValidateSteamAppIdStaticAsync(int appId)
        {
            if (appId <= 0)
                return (false, string.Empty);

            var http = SharedHttpClient.Instance;

            // 1. Primary check: Official Steam Store AppDetails API
            try
            {
                string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&cc=US&l=english";
                using var response = await http.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(content);
                    if (doc.RootElement.TryGetProperty(appId.ToString(), out var appElement) &&
                        appElement.TryGetProperty("success", out var successEl) &&
                        successEl.GetBoolean())
                    {
                        string name = string.Empty;
                        if (appElement.TryGetProperty("data", out var dataEl) &&
                            dataEl.TryGetProperty("name", out var nameEl))
                        {
                            name = nameEl.GetString()?.Trim() ?? string.Empty;
                        }
                        return (true, !string.IsNullOrWhiteSpace(name) ? name : $"AppID {appId}");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] Steam Store API check error for {appId}: {ex.Message}");
            }

            // 2. Secondary check: SteamApiHelper
            try
            {
                var helperName = await SteamApiHelper.GetGameNameAsync(appId);
                if (!string.IsNullOrWhiteSpace(helperName) &&
                    !helperName.Equals($"App {appId}", StringComparison.OrdinalIgnoreCase) &&
                    !helperName.Equals($"AppID {appId}", StringComparison.OrdinalIgnoreCase))
                {
                    return (true, helperName);
                }
            }
            catch { }

            // 3. Tertiary check: Steam Store Web Page / App Title scraping
            try
            {
                var storeUrl = $"https://store.steampowered.com/app/{appId}";
                using var response = await http.GetAsync(storeUrl);
                if (response.IsSuccessStatusCode)
                {
                    var html = await response.Content.ReadAsStringAsync();

                    var titleMatch = Regex.Match(html, "<meta[^>]*property=['\"]og:title['\"][^>]*content=['\"]([^'\"]+)['\"]", RegexOptions.IgnoreCase);
                    if (titleMatch.Success)
                    {
                        var title = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim());
                        if (!title.Equals("Steam Store", StringComparison.OrdinalIgnoreCase) &&
                            !title.Equals("Welcome to Steam", StringComparison.OrdinalIgnoreCase))
                        {
                            var cleaned = CleanSteamPageTitle(title);
                            if (!string.IsNullOrWhiteSpace(cleaned))
                                return (true, cleaned);
                        }
                    }

                    titleMatch = Regex.Match(html, "<div[^>]*class=['\"]apphub_AppName['\"][^>]*>([^<]+)</div>", RegexOptions.IgnoreCase);
                    if (titleMatch.Success)
                    {
                        var title = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim());
                        if (!string.IsNullOrWhiteSpace(title))
                            return (true, title);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] Steam Store Web check error for {appId}: {ex.Message}");
            }

            // 4. Fallback: Steam CDN Header image check
            try
            {
                using var headReq = new HttpRequestMessage(HttpMethod.Head, $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg");
                using var imgRes = await http.SendAsync(headReq);
                if (imgRes.IsSuccessStatusCode)
                {
                    return (true, $"AppID {appId}");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] Steam CDN check error for {appId}: {ex.Message}");
            }

            return (false, string.Empty);
        }

        private static async Task<string> GetSteamGameNameAsync(string steamUrl, int appId)
        {
            if (TryParseSteamAppNameFromUrl(steamUrl, out var parsedName) && !string.IsNullOrWhiteSpace(parsedName))
            {
                return parsedName;
            }

            try
            {
                var apiName = await SteamApiHelper.GetGameNameAsync(appId);
                if (!string.IsNullOrWhiteSpace(apiName) && !apiName.Equals($"App {appId}", StringComparison.OrdinalIgnoreCase))
                {
                    return apiName;
                }
            }
            catch { }

            try
            {
                var storeUrl = $"https://store.steampowered.com/app/{appId}";
                using var response = await SharedHttpClient.Instance.GetAsync(storeUrl);
                if (!response.IsSuccessStatusCode)
                    return $"AppID {appId}";

                var html = await response.Content.ReadAsStringAsync();

                var titleMatch = Regex.Match(html, "<meta[^>]*property=['\"]og:title['\"][^>]*content=['\"]([^'\"]+)['\"]", RegexOptions.IgnoreCase);
                if (titleMatch.Success)
                {
                    var title = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim());
                    if (!title.Equals("Steam Store", StringComparison.OrdinalIgnoreCase) &&
                        !title.Equals("Welcome to Steam", StringComparison.OrdinalIgnoreCase))
                    {
                        var cleaned = CleanSteamPageTitle(title);
                        if (!string.IsNullOrWhiteSpace(cleaned))
                            return cleaned;
                    }
                }

                titleMatch = Regex.Match(html, "<div[^>]*class=['\"]apphub_AppName['\"][^>]*>([^<]+)</div>", RegexOptions.IgnoreCase);
                if (titleMatch.Success)
                {
                    var title = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim());
                    if (!string.IsNullOrWhiteSpace(title))
                        return title;
                }

                titleMatch = Regex.Match(html, @"<title>([^<]+?)</title>", RegexOptions.IgnoreCase);
                if (titleMatch.Success)
                {
                    var cleaned = CleanSteamPageTitle(System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim()));
                    if (!string.IsNullOrWhiteSpace(cleaned) &&
                        !cleaned.Equals("Steam Store", StringComparison.OrdinalIgnoreCase) &&
                        !cleaned.Equals("Welcome to Steam", StringComparison.OrdinalIgnoreCase))
                        return cleaned;
                }
            }
            catch { }

            return $"AppID {appId}";
        }

        private static string CleanSteamPageTitle(string pageTitle)
        {
            if (string.IsNullOrWhiteSpace(pageTitle))
                return pageTitle;

            var title = pageTitle.Trim();

            if (title.EndsWith(" on Steam", StringComparison.OrdinalIgnoreCase))
                title = title[..^" on Steam".Length].Trim();

            title = Regex.Replace(title, @"^Save\s+\d+%?\s+on\s+", string.Empty, RegexOptions.IgnoreCase).Trim();
            title = Regex.Replace(title, @"^(.+?)\s+on\s+Steam$", "$1", RegexOptions.IgnoreCase).Trim();

            return title;
        }

        private static bool TryParseSteamAppNameFromUrl(string steamUrl, out string appName)
        {
            appName = string.Empty;
            if (!Uri.TryCreate(steamUrl, UriKind.Absolute, out var uri))
                return false;

            if (!uri.Host.Contains("store.steampowered.com", StringComparison.OrdinalIgnoreCase))
                return false;

            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length < 3 || !string.Equals(segments[0], "app", StringComparison.OrdinalIgnoreCase))
                return false;

            var rawName = segments[2];
            if (string.IsNullOrWhiteSpace(rawName))
                return false;

            appName = Uri.UnescapeDataString(rawName).Replace('_', ' ').Trim();
            return !string.IsNullOrWhiteSpace(appName);
        }

        private Task<(bool success, string? messageId)> SendDiscordRequestAsync(
            string steamUrl,
            int appId,
            string sourceResult)
            => SendDiscordRequestStaticAsync(steamUrl, appId, sourceResult);

        internal static async Task<(bool success, string? messageId)> SendDiscordRequestStaticAsync(
            string steamUrl,
            int appId,
            string sourceResult)
        {
            try
            {
                var displayName = await DashboardView.GetCurrentDisplayNameAsync();
                var gameName = await GetSteamGameNameAsync(steamUrl, appId);
                var imageUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg";
                var payload = new
                {
                    content = "<@&958992653591117854>",
                    embeds = new[]
                    {
                        new
                        {
                            title = "🎮 Request Game",
                            description = $"**{gameName}**",
                            color = 0x1ABC9C,
                            image = new { url = imageUrl },
                            fields = new[]
                            {
                                new { name = "Requester", value = displayName, inline = true },
                                new { name = "AppID", value = appId.ToString(), inline = true },
                                new { name = "Source result", value = sourceResult, inline = false },
                                new { name = "Steam URL", value = steamUrl, inline = false },
                                new { name = "Time", value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), inline = true }
                            },
                            footer = new { text = "HZ Lua Manager" }
                        }
                    }
                };

                var responseBody = await EdgeFunctionClient.PostJsonAsync(
                    "discord-relay",
                    new
                    {
                        channel = "game_request",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        payload
                    });

                string? messageId = null;
                if (!string.IsNullOrWhiteSpace(responseBody))
                {
                    try
                    {
                        using var responseJson = JsonDocument.Parse(responseBody);
                        if (responseJson.RootElement.TryGetProperty("id", out var idProperty))
                        {
                            messageId = idProperty.GetString() ?? string.Empty;
                            Logger.Log($"[RequestGameModalView] ✓ Discord message sent successfully. MessageID: {messageId}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[RequestGameModalView] Warning: Could not parse MessageID from response: {ex.Message}");
                    }
                }

                return (true, messageId);
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] SendDiscordRequestAsync failed: {ex.Message}");
                return (false, null);
            }
        }

        private Task<bool> SendCredentialFailureDiscordAsync(
            int appId,
            string gameName,
            string steamUrl,
            string requester,
            string sourceName)
            => SendCredentialFailureDiscordStaticAsync(appId, gameName, steamUrl, requester, sourceName);

        internal static async Task<bool> SendCredentialFailureDiscordStaticAsync(
            int appId,
            string gameName,
            string steamUrl,
            string requester,
            string sourceName)
        {
            var payload = new
            {
                content = "<@&958992653591117854>",
                embeds = new[]
                {
                    new
                    {
                        title = "Request source credential rejected",
                        description = $"A game request was stopped because the {sourceName} credential is invalid or expired.",
                        color = 0xE67E22,
                        fields = new[]
                        {
                            new { name = "Source", value = sourceName, inline = true },
                            new { name = "Game", value = gameName, inline = true },
                            new { name = "AppID", value = appId.ToString(), inline = true },
                            new { name = "Requester", value = requester, inline = true },
                            new { name = "Steam URL", value = steamUrl, inline = false }
                        },
                        footer = new { text = "HZ Lua Manager" }
                    }
                }
            };

            try
            {
                await EdgeFunctionClient.PostJsonAsync(
                    "discord-relay",
                    new
                    {
                        channel = "game_request",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        payload
                    });

                Logger.Log($"[RequestGameModalView] Admin notified about rejected {sourceName} credentials.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"[RequestGameModalView] Failed to send credential failure webhook: {ex.Message}");
                return false;
            }
        }

        #endregion
    }
}
