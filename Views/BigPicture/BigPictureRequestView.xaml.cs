using System;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Diagnostics;
using SteamPluginManager.Services.ResourcePipeline;
using SteamPluginManager;

namespace SteamPluginManager.Views.BigPicture
{
    public partial class BigPictureRequestView : UserControl
    {
        private readonly Func<int, bool>? _isGameAvailableInApp;
        private readonly Action? _onGameAddedOrRequested;
        private readonly Action? _onClosed;

        private static readonly SolidColorBrush StageCompletedBrush = new((Color)ColorConverter.ConvertFromString("#10B981"));
        private static readonly SolidColorBrush StageActiveBrush = new((Color)ColorConverter.ConvertFromString("#3B82F6"));
        private static readonly SolidColorBrush StageInactiveBgBrush = new((Color)ColorConverter.ConvertFromString("#161922"));
        private static readonly SolidColorBrush StageInactiveBorderBrush = new((Color)ColorConverter.ConvertFromString("#2D3748"));
        private static readonly SolidColorBrush StageMutedTextBrush = new((Color)ColorConverter.ConvertFromString("#94A3B8"));
        private static readonly SolidColorBrush StageFailedBrush = new((Color)ColorConverter.ConvertFromString("#EF4444"));

        private bool _isSubmitting;
        private bool _isDone;

        public BigPictureRequestView(
            Func<int, bool>? isGameAvailableInApp = null,
            Action? onGameAddedOrRequested = null,
            Action? onClosed = null)
        {
            InitializeComponent();
            _isGameAvailableInApp = isGameAvailableInApp;
            _onGameAddedOrRequested = onGameAddedOrRequested;
            _onClosed = onClosed;

            ErrorGuideItems.ItemsSource = RequestGameModalView.GetErrorGuideItems();
        }

        private void RequestUrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RequestUrlPlaceholder.Visibility = string.IsNullOrEmpty(RequestUrlTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (!_isSubmitting && !_isDone)
                RequestStatusBanner.Visibility = Visibility.Collapsed;
        }

        private async void SubmitRequestButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isDone)
            {
                _onClosed?.Invoke();
                return;
            }

            if (_isSubmitting)
                return;

            string input = RequestUrlTextBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(input))
            {
                ShowInlineBanner("REQ-001", "Please enter a Steam AppID or URL.", isSuccess: false);
                return;
            }

            int appId;
            string steamUrl;
            if (int.TryParse(input, out int parsed) && parsed > 0)
            {
                appId = parsed;
                steamUrl = $"https://store.steampowered.com/app/{appId}/";
            }
            else
            {
                var match = Regex.Match(input, @"(?:store\.steampowered\.com/app|steamdb\.info/app)/(\d+)", RegexOptions.IgnoreCase);
                if (match.Success && int.TryParse(match.Groups[1].Value, out int extracted) && extracted > 0)
                {
                    appId = extracted;
                    steamUrl = input;
                }
                else
                {
                    ShowInlineBanner("REQ-002", "Invalid input. Enter a numeric AppID (e.g. 730310) or valid Steam Store / SteamDB URL.", isSuccess: false);
                    return;
                }
            }

            if (_isGameAvailableInApp != null && _isGameAvailableInApp(appId))
            {
                ShowInlineBanner("REQ-003", "This game is already available in the catalog.", isSuccess: false);
                return;
            }

            _isSubmitting = true;
            SubmitRequestButton.IsEnabled = false;
            CancelRequestButton.IsEnabled = false;
            RequestStatusBanner.Visibility = Visibility.Collapsed;
            RequestProgressBar.IsIndeterminate = true;
            RequestProgressBar.Value = 0;

            try
            {
                SetRequestStage(1, "Validating profile...");
                string displayName = await DashboardView.GetCurrentDisplayNameAsync();
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    RequestProgressPanel.Visibility = Visibility.Collapsed;
                    ShowInlineBanner("REQ-004", "Display name must be set in Profile before requesting a game.", isSuccess: false);
                    return;
                }

                SetRequestStage(2, $"Verifying AppID {appId} on Steam...");
                var (isValidApp, verifiedGameName) = await RequestGameModalView.ValidateSteamAppIdStaticAsync(appId);
                if (!isValidApp)
                {
                    RequestProgressPanel.Visibility = Visibility.Collapsed;
                    ShowInlineBanner("REQ-005", $"AppID {appId} was not found on Steam Store or SteamDB.", isSuccess: false);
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
                    SetRequestStage(4, $"Notifying admin about {ex.SourceName} credentials...");
                    bool alertSent = await RequestGameModalView.SendCredentialFailureDiscordStaticAsync(
                        appId, verifiedGameName, steamUrl, displayName, ex.SourceName);
                    RequestProgressPanel.Visibility = Visibility.Collapsed;
                    ShowInlineBanner("REQ-006", alertSent ? $"{ex.Message} Admin notified." : ex.Message, isSuccess: false);
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is InvalidDataException)
                {
                    RequestProgressPanel.Visibility = Visibility.Collapsed;
                    ShowInlineBanner("REQ-007", ex.Message, isSuccess: false);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(sourceResult.CredentialWarning))
                {
                    await RequestGameModalView.SendCredentialFailureDiscordStaticAsync(
                        appId, verifiedGameName, steamUrl, displayName, "lua.tools cookie");
                }

                string? requestSourceResult = sourceResult.NotFound ? $"Game not found in {sourceResult.Source}." : null;

                if (!sourceResult.NotFound && sourceResult.Files is { Count: > 0 } downloadedFiles)
                {
                    SetRequestStage(4, "Uploading manifest files to Cloud...");
                    var (uploadSuccess, uploadMsg, gameName) = await ManifestCatalogService.UploadFolderToSupabaseAsync(
                        appId,
                        downloadedFiles,
                        status => Dispatcher.Invoke(() => SetRequestStage(4, status)),
                        fallbackGameName: verifiedGameName,
                        isDenuvoOverride: sourceResult.IsDenuvo);

                    if (uploadSuccess)
                    {
                        _onGameAddedOrRequested?.Invoke();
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
                                        if (p.Percentage > 0 && p.Percentage <= 100)
                                        {
                                            RequestProgressBar.IsIndeterminate = false;
                                            RequestProgressBar.Value = p.Percentage;
                                        }
                                        else
                                        {
                                            RequestProgressBar.IsIndeterminate = true;
                                        }
                                    });
                                });
                                var result = await coordinator.ExecuteWorkflowAsync(appId, gameName, progressReporter);
                                onlineFixFound = result.Success;
                                onlineFixDetail = result.Success
                                    ? "Manifest and Online-Fix are ready in catalog."
                                    : (result.FinalStage == WorkflowStage.NotFound
                                        ? "Manifest is ready in catalog (no Online-Fix found)."
                                        : $"Manifest ready ({result.ErrorMessage}).");
                            }
                            catch (Exception ex)
                            {
                                onlineFixDetail = $"Manifest ready (Online-Fix skipped: {ex.Message}).";
                            }
                        }

                        string finalMsg = string.IsNullOrWhiteSpace(onlineFixDetail)
                            ? "Completed! Manifest is ready in catalog."
                            : finalMsgFallback(onlineFixDetail);

                        SetRequestStage(6, finalMsg, onlineFixFound);
                        RequestProgressBar.IsIndeterminate = false;
                        RequestProgressBar.Value = 100;

                        HZManifestView.InvalidateCache();
                        OnlineFixView.InvalidateCache();
                        GameBypassView.InvalidateCache();
                        DashboardView.InvalidateCache();
                        WindowNavigator.RefreshOnlineFixView();
                        _ = DashboardView.RefreshNewestManifestsAsync();

                        _isDone = true;
                        SubmitRequestButton.Content = "Done";
                        ShowInlineBanner("DONE", finalMsg, isSuccess: true);
                        WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"{gameName} added to catalog");
                        return;
                    }

                    requestSourceResult = $"Files found in {sourceResult.Source}, but upload failed: {uploadMsg}";
                }

                SetRequestStage(4, "Sending fallback request to Discord Admin...");
                var (sent, _) = await RequestGameModalView.SendDiscordRequestStaticAsync(
                    steamUrl,
                    appId,
                    requestSourceResult ?? $"Files found in {sourceResult.Source}, but could not be added automatically.");

                if (sent)
                {
                    SetRequestStage(6, "Request sent to Discord Admin for manual review.", stage5Success: false);
                    RequestProgressBar.IsIndeterminate = false;
                    RequestProgressBar.Value = 100;
                    _isDone = true;
                    SubmitRequestButton.Content = "Done";
                    ShowInlineBanner("SENT", "Your request has been sent to the Discord Admin.", isSuccess: true);
                    WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Request sent to Discord Admin");
                }
                else
                {
                    RequestProgressPanel.Visibility = Visibility.Collapsed;
                    ShowInlineBanner("REQ-008", "Failed to send request. Please try again later.", isSuccess: false);
                }
            }
            catch (Exception ex)
            {
                RequestProgressPanel.Visibility = Visibility.Collapsed;
                ShowInlineBanner("REQ-009", $"Request failed: {ex.Message}", isSuccess: false);
            }
            finally
            {
                _isSubmitting = false;
                SubmitRequestButton.IsEnabled = true;
                CancelRequestButton.IsEnabled = true;
            }
        }

        private static string finalMsgFallback(string msg) => msg;

        private void CancelRequestButton_Click(object sender, RoutedEventArgs e)
            => _onClosed?.Invoke();

        private void ShowInlineBanner(string code, string message, bool isSuccess)
        {
            RequestErrorCodeText.Text = code;
            RequestStatusBannerText.Text = message;
            if (isSuccess)
            {
                RequestStatusBanner.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x10, 0xB9, 0x81));
                RequestStatusBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x10, 0xB9, 0x81));
                RequestErrorCodePill.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x10, 0xB9, 0x81));
                RequestErrorCodeText.Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7));
                RequestStatusBannerText.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0xFA, 0xE5));
            }
            else
            {
                RequestStatusBanner.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xEF, 0x44, 0x44));
                RequestStatusBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44));
                RequestErrorCodePill.Background = new SolidColorBrush(Color.FromArgb(0x38, 0xEF, 0x44, 0x44));
                RequestErrorCodeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
                RequestStatusBannerText.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
            }
            RequestStatusBanner.Visibility = Visibility.Visible;
        }

        private void SetRequestStage(int activeStage, string message, bool stage5Success = true)
        {
            RequestProgressPanel.Visibility = Visibility.Visible;
            RequestProgressText.Text = message;

            var circles = new[] { Stage1Circle, Stage2Circle, Stage3Circle, Stage4Circle, Stage5Circle };
            var icons = new[] { Stage1Icon, Stage2Icon, Stage3Icon, Stage4Icon, Stage5Icon };
            var labels = new[] { Stage1Label, Stage2Label, Stage3Label, Stage4Label, Stage5Label };
            var conns = new[] { StageConn1, StageConn2, StageConn3, StageConn4 };

            for (int i = 0; i < 5; i++)
            {
                int stageNum = i + 1;
                if (activeStage >= 6 && stageNum == 5 && !stage5Success)
                {
                    circles[i].Background = StageFailedBrush;
                    circles[i].BorderBrush = StageFailedBrush;
                    icons[i].Text = "\u2717";
                    icons[i].Foreground = Brushes.White;
                    labels[i].Foreground = StageFailedBrush;
                }
                else if (stageNum < activeStage)
                {
                    circles[i].Background = StageCompletedBrush;
                    circles[i].BorderBrush = StageCompletedBrush;
                    icons[i].Text = "\u2713";
                    icons[i].Foreground = Brushes.White;
                    labels[i].Foreground = StageCompletedBrush;
                }
                else if (stageNum == activeStage)
                {
                    circles[i].Background = StageActiveBrush;
                    circles[i].BorderBrush = StageActiveBrush;
                    icons[i].Text = stageNum.ToString();
                    icons[i].Foreground = Brushes.White;
                    labels[i].Foreground = Brushes.White;
                }
                else
                {
                    circles[i].Background = StageInactiveBgBrush;
                    circles[i].BorderBrush = StageInactiveBorderBrush;
                    icons[i].Text = stageNum.ToString();
                    icons[i].Foreground = StageMutedTextBrush;
                    labels[i].Foreground = StageMutedTextBrush;
                }

                if (i < 4)
                    conns[i].Background = (i + 1) < activeStage ? StageCompletedBrush : StageInactiveBorderBrush;
            }
        }
    }
}
