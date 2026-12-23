using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamPluginManager.Views
{
    public sealed record InlineProgressSnapshot(
        bool IsVisible,
        string Title,
        string Status,
        string Detail,
        double Percent,
        bool IsIndeterminate,
        bool ShowProgressBar,
        bool IsResult,
        bool IsSuccess,
        bool IsError,
        bool CanPauseResume,
        bool IsPaused,
        Action? OnPauseResume,
        bool CanCancel,
        Action? OnCancel,
        Action? OnDismiss);

    public partial class OperationProgressModalView : UserControl
    {
        private Action? _onPauseResume;
        private Action? _onCancel;
        private Action? _onClose;
        private bool _isPaused;
        private string _inlineTitle = "Processing...";
        private string _inlineStatus = "Processing...";
        private string _inlineDetail = string.Empty;
        private double _inlinePercent;
        private bool _inlineIndeterminate = true;
        private bool _inlineShowBar = true;
        private bool _inlineIsResult;
        private bool _inlineIsSuccess;
        private bool _inlineIsError;
        private bool _inlineShowControls;

        public bool IsOpen { get; private set; }
        public bool IsStandaloneHost { get; set; }
        public bool SuppressPopupPresentation { get; set; }
        public event Action<InlineProgressSnapshot>? InlineProgressChanged;
        public bool IsShowingResult => SuppressPopupPresentation
            ? _inlineIsResult
            : ResultNotification?.Visibility == Visibility.Visible;

        private void EmitInlineSnapshot(bool isVisible)
        {
            InlineProgressChanged?.Invoke(new InlineProgressSnapshot(
                isVisible,
                _inlineTitle,
                _inlineStatus,
                _inlineDetail,
                _inlinePercent,
                _inlineIndeterminate,
                _inlineShowBar,
                _inlineIsResult,
                _inlineIsSuccess,
                _inlineIsError,
                _inlineShowControls && _onPauseResume != null && !_inlineIsResult,
                _isPaused,
                _onPauseResume,
                _inlineShowControls && _onCancel != null && !_inlineIsResult,
                _onCancel,
                _onClose));
        }

        private bool IsHostedExternally() =>
            IsStandaloneHost ||
            (VisualTreeHelper.GetParent(this) != null && Window.GetWindow(this) is not MainShell);

        private int _currentStepNumber;
        private bool _currentStepCompleted;
        private bool _currentStepFailed;

        public OperationProgressModalView()
        {
            InitializeComponent();
        }

        public void Configure(
            string title,
            string step1,
            string step2,
            string step3,
            string step4,
            string headerGlyph = "\uE896",
            string? gameTitle = null,
            string? appId = null)
        {
            Dispatcher.Invoke(() =>
            {
                _inlineTitle = string.IsNullOrWhiteSpace(title) ? "Processing..." : title;
                ProgressTitle.Text = title;
                HeaderIcon.Text = headerGlyph;
                Step1Text.Text = step1;
                Step2Text.Text = step2;
                Step3Text.Text = step3;
                Step4Text.Text = step4;

                // Game Context Pill
                if (!string.IsNullOrWhiteSpace(gameTitle) || !string.IsNullOrWhiteSpace(appId))
                {
                    GameInfoPill.Visibility = Visibility.Visible;
                    GameTitleText.Text = string.IsNullOrWhiteSpace(gameTitle) ? "Steam Game" : gameTitle;
                    bool hasAppId = !string.IsNullOrWhiteSpace(appId);
                    GameAppIdSep.Visibility = hasAppId ? Visibility.Visible : Visibility.Collapsed;
                    GameAppIdText.Text = hasAppId ? appId! : string.Empty;
                    GameAppIdText.Visibility = hasAppId ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    GameInfoPill.Visibility = Visibility.Collapsed;
                }

                // Reset state
                ResetModalState();
            });
        }

        public void SetGameContext(string? gameTitle, string? appId)
        {
            Dispatcher.Invoke(() =>
            {
                if (!string.IsNullOrWhiteSpace(gameTitle) || !string.IsNullOrWhiteSpace(appId))
                {
                    GameInfoPill.Visibility = Visibility.Visible;
                    GameTitleText.Text = string.IsNullOrWhiteSpace(gameTitle) ? "Steam Game" : gameTitle;
                    bool hasAppId = !string.IsNullOrWhiteSpace(appId);
                    GameAppIdSep.Visibility = hasAppId ? Visibility.Visible : Visibility.Collapsed;
                    GameAppIdText.Text = hasAppId ? appId! : string.Empty;
                    GameAppIdText.Visibility = hasAppId ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    GameInfoPill.Visibility = Visibility.Collapsed;
                }
            });
        }

        public void ResetModalState()
        {
            Dispatcher.Invoke(() =>
            {
                _inlineDetail = string.Empty;
                _inlinePercent = 0;
                _inlineIndeterminate = true;
                _inlineShowBar = true;
                _inlineIsResult = false;
                _inlineIsSuccess = false;
                _inlineIsError = false;
                _inlineShowControls = false;
                ResultNotification.Visibility = Visibility.Collapsed;
                ProgressDetail.Visibility = Visibility.Collapsed;
                ProgressDetail.Text = string.Empty;
                ProgressStatus.Foreground = FindResource("ForegroundBrush") as Brush ?? Brushes.White;
                ProgressCard.Visibility = Visibility.Visible;
                ProgressBar.Visibility = Visibility.Visible;
                ProgressBar.IsIndeterminate = true;
                ProgressBar.Value = 0;
                ProgressPercentageText.Text = "0%";
                ProgressPercentageText.Visibility = Visibility.Visible;
                StepsBorder.Visibility = Visibility.Visible;
                StepsPanel.Visibility = Visibility.Visible;
                DismissButton.Visibility = Visibility.Collapsed;
                ControlButtonsPanel.Visibility = Visibility.Collapsed;
                ControlButtonsPanel.Margin = new Thickness(0, 12, 0, 0);
                CloseModalButton.Visibility = Visibility.Collapsed;
                CloseModalButton.Background = FindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;

                ResetStepNodes();
            });
        }

        private void ResetStepNodes()
        {
            _currentStepNumber = 0;
            _currentStepCompleted = false;
            _currentStepFailed = false;

            var accentBrush = FindResource("AccentBrush") as Brush ?? Brushes.DeepSkyBlue;
            var mutedBrush = FindResource("MutedForegroundBrush") as Brush ?? Brushes.Gray;

            Border[] boxes = { Step1Circle, Step2Circle, Step3Circle, Step4Circle };
            TextBlock[] icons = { Step1Icon, Step2Icon, Step3Icon, Step4Icon };
            System.Windows.Shapes.Ellipse[] dots = { Step1Dot, Step2Dot, Step3Dot, Step4Dot };
            TextBlock[] labels = { Step1Text, Step2Text, Step3Text, Step4Text };
            TextBlock[] badges = { Step1Badge, Step2Badge, Step3Badge, Step4Badge };

            HeaderStepBadge.Text = "STEP 1 / 4";
            HeaderStepBadge.Foreground = accentBrush;

            for (int i = 0; i < 4; i++)
            {
                boxes[i].Background = Brushes.Transparent;
                icons[i].Visibility = Visibility.Collapsed;
                dots[i].Visibility = Visibility.Visible;
                dots[i].Fill = mutedBrush;
                dots[i].Opacity = 0.45;
                labels[i].Foreground = mutedBrush;
                labels[i].FontWeight = FontWeights.Normal;
                badges[i].Text = "—";
                badges[i].Foreground = mutedBrush;
            }

            ProgressFooterBorder.Visibility = Visibility.Visible;
            ProgressBar.Foreground = accentBrush;
        }

        public void ShowModal(string status = "Processing...", string detail = "")
        {
            Dispatcher.Invoke(() =>
            {
                IsOpen = true;
                _inlineStatus = status;
                _inlineDetail = detail ?? string.Empty;
                _inlineIsResult = false;
                _inlineIsSuccess = false;
                _inlineIsError = false;
                ProgressStatus.Text = status;

                if (!string.IsNullOrWhiteSpace(detail))
                {
                    ProgressDetail.Text = detail;
                    ProgressDetail.Visibility = Visibility.Visible;
                }
                else
                {
                    ProgressDetail.Visibility = Visibility.Collapsed;
                }

                EmitInlineSnapshot(true);

                if (SuppressPopupPresentation)
                {
                    this.Visibility = Visibility.Collapsed;
                    return;
                }

                if (IsHostedExternally())
                {
                    this.Visibility = Visibility.Visible;
                    return;
                }

                var mainShell = WindowNavigator.GetMainShell();
                if (mainShell != null)
                {
                    mainShell.ShowGlobalModal(this);
                }
                else
                {
                    this.Visibility = Visibility.Visible;
                }
            });
        }

        public void UpdateStatus(string status, string detail = "", bool isError = false)
        {
            Dispatcher.Invoke(() =>
            {
                _inlineStatus = status;
                _inlineDetail = detail ?? string.Empty;
                _inlineIsError = isError;
                ProgressStatus.Text = status;
                ProgressStatus.Foreground = isError
                    ? FindResource("DangerButtonBrush") as Brush ?? Brushes.Crimson
                    : FindResource("ForegroundBrush") as Brush ?? Brushes.White;
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    ProgressDetail.Text = detail;
                    ProgressDetail.Visibility = Visibility.Visible;
                }
                else
                {
                    ProgressDetail.Visibility = Visibility.Collapsed;
                }

                EmitInlineSnapshot(IsOpen);
            });
        }

        public void UpdateProgressStep(int stepNumber, bool completed = false, bool failed = false)
        {
            Dispatcher.Invoke(() =>
            {
                _currentStepNumber = stepNumber;
                _currentStepCompleted = completed;
                _currentStepFailed = failed;

                var successBrush = FindResource("SuccessButtonBrush") as Brush ?? Brushes.MediumSeaGreen;
                var accentBrush = FindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
                var dangerBrush = FindResource("DangerButtonBrush") as Brush ?? Brushes.Crimson;
                var mutedBrush = FindResource("MutedForegroundBrush") as Brush ?? Brushes.Gray;
                var foregroundBrush = FindResource("ForegroundBrush") as Brush ?? Brushes.White;

                Border[] boxes = { Step1Circle, Step2Circle, Step3Circle, Step4Circle };
                TextBlock[] icons = { Step1Icon, Step2Icon, Step3Icon, Step4Icon };
                System.Windows.Shapes.Ellipse[] dots = { Step1Dot, Step2Dot, Step3Dot, Step4Dot };
                TextBlock[] labels = { Step1Text, Step2Text, Step3Text, Step4Text };
                TextBlock[] badges = { Step1Badge, Step2Badge, Step3Badge, Step4Badge };

                var activeBg = new SolidColorBrush(Color.FromArgb(0x22, 0x38, 0xBD, 0xF8));
                var doneBg = new SolidColorBrush(Color.FromArgb(0x1C, 0x10, 0xB9, 0x81));
                var errBg = new SolidColorBrush(Color.FromArgb(0x22, 0xEF, 0x44, 0x44));

                int clampedStep = Math.Clamp(stepNumber, 1, 4);
                if (failed)
                {
                    HeaderStepBadge.Text = "FAILED";
                    HeaderStepBadge.Foreground = dangerBrush;
                }
                else if (completed && stepNumber >= 4)
                {
                    HeaderStepBadge.Text = "DONE";
                    HeaderStepBadge.Foreground = successBrush;
                }
                else
                {
                    HeaderStepBadge.Text = $"STEP {clampedStep} / 4";
                    HeaderStepBadge.Foreground = accentBrush;
                }

                for (int i = 0; i < 4; i++)
                {
                    int step = i + 1;
                    if (step < stepNumber || (step == stepNumber && completed))
                    {
                        boxes[i].Background = doneBg;
                        dots[i].Visibility = Visibility.Collapsed;
                        icons[i].Visibility = Visibility.Visible;
                        icons[i].Text = "\uE73E";
                        icons[i].Foreground = successBrush;
                        labels[i].Foreground = mutedBrush;
                        labels[i].FontWeight = FontWeights.Normal;
                        badges[i].Text = "OK";
                        badges[i].Foreground = successBrush;
                    }
                    else if (step == stepNumber && failed)
                    {
                        boxes[i].Background = errBg;
                        dots[i].Visibility = Visibility.Collapsed;
                        icons[i].Visibility = Visibility.Visible;
                        icons[i].Text = "\uE711";
                        icons[i].Foreground = dangerBrush;
                        labels[i].Foreground = dangerBrush;
                        labels[i].FontWeight = FontWeights.SemiBold;
                        badges[i].Text = "ERR";
                        badges[i].Foreground = dangerBrush;
                    }
                    else if (step == stepNumber)
                    {
                        boxes[i].Background = activeBg;
                        icons[i].Visibility = Visibility.Collapsed;
                        dots[i].Visibility = Visibility.Visible;
                        dots[i].Fill = accentBrush;
                        dots[i].Opacity = 1.0;
                        labels[i].Foreground = foregroundBrush;
                        labels[i].FontWeight = FontWeights.SemiBold;
                        badges[i].Text = _inlineIndeterminate ? "RUN" : $"{Math.Round(_inlinePercent)}%";
                        badges[i].Foreground = accentBrush;
                    }
                    else
                    {
                        boxes[i].Background = Brushes.Transparent;
                        icons[i].Visibility = Visibility.Collapsed;
                        dots[i].Visibility = Visibility.Visible;
                        dots[i].Fill = mutedBrush;
                        dots[i].Opacity = 0.4;
                        labels[i].Foreground = mutedBrush;
                        labels[i].FontWeight = FontWeights.Normal;
                        badges[i].Text = "—";
                        badges[i].Foreground = mutedBrush;
                    }
                }

                EmitInlineSnapshot(IsOpen);
            });
        }

        public void SetProgress(double value, double maximum = 100, bool isIndeterminate = false)
        {
            Dispatcher.Invoke(() =>
            {
                ProgressBar.IsIndeterminate = isIndeterminate;
                ProgressBar.Maximum = maximum;
                ProgressBar.Value = Math.Max(0, Math.Min(value, maximum));
                ProgressBar.Visibility = Visibility.Visible;

                _inlineIndeterminate = isIndeterminate;
                _inlineShowBar = true;
                if (isIndeterminate)
                {
                    ProgressPercentageText.Text = "...";
                }
                else
                {
                    double pct = maximum > 0 ? (value / maximum) * 100 : 0;
                    _inlinePercent = Math.Clamp(pct, 0, 100);
                    ProgressPercentageText.Text = $"{Math.Round(pct)}%";
                }

                if (_currentStepNumber >= 1 && _currentStepNumber <= 4 && !_currentStepCompleted && !_currentStepFailed)
                {
                    TextBlock[] badges = { Step1Badge, Step2Badge, Step3Badge, Step4Badge };
                    badges[_currentStepNumber - 1].Text = isIndeterminate ? "RUN" : $"{Math.Round(_inlinePercent)}%";
                }

                EmitInlineSnapshot(IsOpen);
            });
        }

        public void SetProgressIndicatorVisibility(bool isVisible)
        {
            Dispatcher.Invoke(() =>
            {
                _inlineShowBar = isVisible;
                var visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
                ProgressBar.Visibility = visibility;
                ProgressPercentageText.Visibility = visibility;
                EmitInlineSnapshot(IsOpen);
            });
        }

        public void ShowResultNotification(bool isSuccess, string message, int autoCloseMs = 0, Action? onClose = null)
        {
            Dispatcher.Invoke(async () =>
            {
                _onClose = onClose;
                _inlineIsResult = true;
                _inlineIsSuccess = isSuccess;
                _inlineIsError = !isSuccess;
                _inlineStatus = message ?? string.Empty;
                _inlineDetail = string.Empty;
                _inlineShowBar = false;
                _inlineShowControls = false;

                if (!SuppressPopupPresentation)
                {
                    ProgressCard.Visibility = Visibility.Collapsed;
                    StepsBorder.Visibility = Visibility.Collapsed;
                    DismissButton.Visibility = Visibility.Visible;

                    ResultNotification.Visibility = Visibility.Visible;
                    var successBrush = FindResource("SuccessButtonBrush") as Brush ?? Brushes.MediumSeaGreen;
                    var dangerBrush = FindResource("DangerButtonBrush") as Brush ?? Brushes.Crimson;

                    HeaderStepBadge.Text = isSuccess ? "DONE" : "FAILED";
                    HeaderStepBadge.Foreground = isSuccess ? successBrush : dangerBrush;
                    ResultIconBg.Background = new SolidColorBrush(isSuccess
                        ? Color.FromArgb(0x1C, 0x10, 0xB9, 0x81)
                        : Color.FromArgb(0x22, 0xEF, 0x44, 0x44));
                    ResultIcon.Text = isSuccess ? "\uE73E" : "\uE711";
                    ResultIcon.Foreground = isSuccess ? successBrush : dangerBrush;

                    ResultTitle.Text = isSuccess ? "Operation Completed Successfully" : "Operation Failed";
                    ResultMessage.Text = message;

                    // Adjust buttons
                    PauseResumeButton.Visibility = Visibility.Collapsed;
                    CancelDownloadButton.Visibility = Visibility.Collapsed;
                    CloseModalButton.Visibility = Visibility.Visible;
                    CloseModalButton.Background = isSuccess ? successBrush : dangerBrush;
                    ControlButtonsPanel.Visibility = Visibility.Visible;
                    ControlButtonsPanel.Margin = new Thickness(0);
                }

                EmitInlineSnapshot(true);

                if (autoCloseMs > 0)
                {
                    await Task.Delay(autoCloseMs);
                    if (IsOpen)
                    {
                        HideModal();
                        _onClose?.Invoke();
                    }
                }
            });
        }

        public void SetControlButtons(bool show, Action? onPauseResume = null, Action? onCancel = null, bool isPaused = false)
        {
            Dispatcher.Invoke(() =>
            {
                _onPauseResume = onPauseResume;
                _onCancel = onCancel;
                _isPaused = isPaused;
                _inlineShowControls = show;

                ControlButtonsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                ControlButtonsPanel.Margin = new Thickness(0, 12, 0, 0);
                PauseResumeButton.Visibility = onPauseResume != null ? Visibility.Visible : Visibility.Collapsed;
                CancelDownloadButton.Visibility = onCancel != null ? Visibility.Visible : Visibility.Collapsed;
                CloseModalButton.Visibility = Visibility.Collapsed;

                UpdatePauseResumeButtonState();
                EmitInlineSnapshot(IsOpen);
            });
        }

        public void UpdatePauseState(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                _isPaused = isPaused;
                UpdatePauseResumeButtonState();
                EmitInlineSnapshot(IsOpen);
            });
        }

        private void UpdatePauseResumeButtonState()
        {
            if (_isPaused)
            {
                PauseResumeIcon.Text = "\uE768"; // Play / Resume glyph
                PauseResumeText.Text = "Resume";
            }
            else
            {
                PauseResumeIcon.Text = "\uE769"; // Pause glyph
                PauseResumeText.Text = "Pause";
            }
        }

        public void HideModal()
        {
            Dispatcher.Invoke(() =>
            {
                IsOpen = false;
                _inlineIsResult = false;
                EmitInlineSnapshot(false);

                if (SuppressPopupPresentation || IsHostedExternally())
                {
                    this.Visibility = Visibility.Collapsed;
                    return;
                }

                var mainShell = WindowNavigator.GetMainShell();
                if (mainShell != null)
                {
                    mainShell.HideGlobalModal();
                }
                else
                {
                    this.Visibility = Visibility.Collapsed;
                }
            });
        }

        private void PauseResume_Click(object sender, RoutedEventArgs e)
        {
            _onPauseResume?.Invoke();
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            _onCancel?.Invoke();
        }

        private void CloseModal_Click(object sender, RoutedEventArgs e)
        {
            HideModal();
            _onClose?.Invoke();
        }

        private void DismissButton_Click(object sender, RoutedEventArgs e)
        {
            HideModal();
            _onClose?.Invoke();
        }
    }
}
