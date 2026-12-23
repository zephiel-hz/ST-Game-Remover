using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace SteamPluginManager
{
    public partial class UpdateProgressDialog : Window
    {
        private double _currentRatio;
        private bool _isIndeterminate = true;

        public UpdateProgressDialog()
        {
            InitializeComponent();
            Loaded += (_, _) => StartIndeterminateAnimation();
            Closed += (_, _) => StopIndeterminateAnimation();
        }

        public static async Task<(bool success, string message)> RunUpdateWithDialogAsync(Window? owner, string downloadUrl)
        {
            var dialog = new UpdateProgressDialog();
            if (owner != null && owner.IsLoaded && owner.IsVisible)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.Show();
            try
            {
                void OnProgressChanged(long downloaded, long total)
                {
                    dialog.Dispatcher.BeginInvoke(() => dialog.SetDownloadProgress(downloaded, total));
                }

                void OnStatusChanged(string status)
                {
                    dialog.Dispatcher.BeginInvoke(() => dialog.SetPhaseStatus(status));
                }

                return await UpdateChecker.DownloadAndInstallUpdateAsync(downloadUrl, OnProgressChanged, OnStatusChanged);
            }
            finally
            {
                try { dialog.Close(); } catch { }
            }
        }

        public void SetDownloadProgress(long downloaded, long total)
        {
            StatusText.Text = "Downloading update package...";
            HintText.Text = "Preparing automatic restart";

            if (total > 0)
            {
                _currentRatio = Math.Clamp((double)downloaded / total, 0.0, 1.0);
                int pct = (int)Math.Round(_currentRatio * 100.0);
                PercentText.Text = $"{pct}%";
                BytesText.Text = $"{FormatByteSize(downloaded)} / {FormatByteSize(total)}";
                SetIndeterminate(false);
                UpdateDeterminateWidth();
            }
            else
            {
                PercentText.Text = "...";
                BytesText.Text = $"{FormatByteSize(downloaded)} downloaded";
                SetIndeterminate(true);
            }
        }

        public void SetPhaseStatus(string status)
        {
            StatusText.Text = string.IsNullOrWhiteSpace(status) ? "Applying update..." : status;
            if (status.Contains("Extract", StringComparison.OrdinalIgnoreCase))
            {
                PercentText.Text = "100%";
                BytesText.Text = "Package verified";
                HintText.Text = "Unpacking application files...";
            }
            else if (status.Contains("Restart", StringComparison.OrdinalIgnoreCase))
            {
                PercentText.Text = "100%";
                BytesText.Text = "Update staged";
                HintText.Text = "Launching updated client...";
            }
            else
            {
                HintText.Text = "Please wait...";
            }

            SetIndeterminate(true);
        }

        public static string FormatByteSize(long bytes)
        {
            if (bytes < 0) return "0 B";
            if (bytes < 1024) return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return $"{kb:F1} KB";
            double mb = kb / 1024.0;
            if (mb < 1024.0) return $"{mb:F1} MB";
            return $"{mb / 1024.0:F2} GB";
        }

        private void SetIndeterminate(bool indeterminate)
        {
            if (_isIndeterminate == indeterminate)
            {
                return;
            }

            _isIndeterminate = indeterminate;
            if (indeterminate)
            {
                ProgressFill.Visibility = Visibility.Collapsed;
                IndeterminateFill.Visibility = Visibility.Visible;
                StartIndeterminateAnimation();
            }
            else
            {
                StopIndeterminateAnimation();
                IndeterminateFill.Visibility = Visibility.Collapsed;
                ProgressFill.Visibility = Visibility.Visible;
            }
        }

        private void ProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_isIndeterminate)
            {
                UpdateDeterminateWidth();
            }
            else
            {
                StartIndeterminateAnimation();
            }
        }

        private void UpdateDeterminateWidth()
        {
            double trackWidth = ProgressTrack.ActualWidth;
            if (trackWidth <= 0)
            {
                return;
            }

            ProgressFill.Width = Math.Max(0, trackWidth * _currentRatio);
        }

        private void StartIndeterminateAnimation()
        {
            if (!_isIndeterminate || IndeterminateFill == null)
            {
                return;
            }

            double trackWidth = ProgressTrack.ActualWidth > 0 ? ProgressTrack.ActualWidth : 412;
            var anim = new DoubleAnimation
            {
                From = -IndeterminateFill.Width,
                To = trackWidth,
                Duration = TimeSpan.FromMilliseconds(1150),
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            IndeterminateTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
        }

        private void StopIndeterminateAnimation()
        {
            IndeterminateTransform?.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        }

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }
    }
}
