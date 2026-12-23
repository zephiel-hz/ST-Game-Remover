using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SteamPluginManager.Views
{
    public partial class SplashWindow : Window
    {
        private readonly DispatcherTimer _progressTimer;
        private readonly Stopwatch _progressStopwatch = new();
        private const double ProgressRampDurationMs = 1100;

        public SplashWindow()
        {
            InitializeComponent();
            SplashVersionText.Text = $"{AppInfo.FormattedVersion} • Ready to Launch";
            var icon = new BitmapImage();
            icon.BeginInit();
            icon.UriSource = new Uri(App.GetThemeIconPath(), UriKind.Absolute);
            icon.CacheOption = BitmapCacheOption.OnLoad;
            icon.EndInit();
            icon.Freeze();
            LogoImage.Source = icon;
            Icon = BitmapFrame.Create(icon);
            _progressTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, ProgressTimer_Tick, Dispatcher);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Services.Diagnostics.RenderStabilityHelper.ApplyDesktopWindowRenderMode(this);
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (Resources["IntroStoryboard"] is Storyboard storyboard)
            {
                storyboard.Begin(this, true);
            }

            StartProgressAnimation();
        }

        private void StartProgressAnimation()
        {
            SplashProgress.Value = 0;
            _progressStopwatch.Restart();
            _progressTimer.Start();
        }

        private void ProgressTimer_Tick(object? sender, EventArgs e)
        {
            double elapsedMs = _progressStopwatch.Elapsed.TotalMilliseconds;
            double targetValue = Math.Min(99, 99 * elapsedMs / ProgressRampDurationMs);
            SplashProgress.Value = targetValue;

            if (targetValue >= 99)
            {
                _progressTimer.Stop();
                _progressStopwatch.Stop();
            }
        }

        public async Task FadeOutAsync()
        {
            _progressTimer.Stop();
            _progressStopwatch.Stop();
            SplashProgress.Value = 100;

            var tcs = new TaskCompletionSource<bool>();
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            fadeOut.Completed += (s, e) => tcs.TrySetResult(true);

            await Dispatcher.InvokeAsync(() =>
            {
                BeginAnimation(OpacityProperty, fadeOut);
            });

            await Task.WhenAny(tcs.Task, Task.Delay(300));
            Close();
        }
    }
}
