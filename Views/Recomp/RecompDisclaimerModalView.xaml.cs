using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompDisclaimerModalView : UserControl
    {
        public const int CountdownTotalSeconds = 10;

        private readonly Action _onAccepted;
        private readonly Action _onDeclined;
        private readonly DispatcherTimer _countdownTimer;
        private int _remainingSeconds = CountdownTotalSeconds;

        public int RemainingSeconds => _remainingSeconds;
        public bool IsAcceptUnlocked => _remainingSeconds <= 0;

        public RecompDisclaimerModalView(Action onAccepted, Action onDeclined)
        {
            _onAccepted = onAccepted ?? throw new ArgumentNullException(nameof(onAccepted));
            _onDeclined = onDeclined ?? throw new ArgumentNullException(nameof(onDeclined));

            RecompCardBehavior.EnsureSharedResourcesLoaded();
            InitializeComponent();

            _countdownTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _countdownTimer.Tick += CountdownTimer_Tick;

            UpdateCountdownUi();
            Loaded += (_, _) =>
            {
                if (_remainingSeconds > 0 && !_countdownTimer.IsEnabled)
                    _countdownTimer.Start();
            };
            Unloaded += (_, _) => _countdownTimer.Stop();
        }

        internal void AdvanceOneSecond()
        {
            if (_remainingSeconds <= 0)
            {
                _countdownTimer.Stop();
                return;
            }

            _remainingSeconds--;
            UpdateCountdownUi();

            if (_remainingSeconds <= 0)
                _countdownTimer.Stop();
        }

        private void CountdownTimer_Tick(object? sender, EventArgs e) => AdvanceOneSecond();

        private void UpdateCountdownUi()
        {
            CountdownProgressBar.Value = CountdownTotalSeconds - _remainingSeconds;

            if (_remainingSeconds > 0)
            {
                AcceptButton.IsEnabled = false;
                AcceptButton.Content = $"I Understand ({_remainingSeconds}s)";
                CountdownHintText.Text = $"Please review the notice above. Confirmation unlocks in {_remainingSeconds}s.";
            }
            else
            {
                AcceptButton.IsEnabled = true;
                AcceptButton.Content = "I Understand";
                CountdownHintText.Text = "You can now confirm and continue to HZ Recomp.";
            }
        }

        private void AcceptButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsAcceptUnlocked)
                return;

            _countdownTimer.Stop();
            _onAccepted();
        }

        private void DeclineButton_Click(object sender, RoutedEventArgs e)
        {
            _countdownTimer.Stop();
            _onDeclined();
        }
    }
}
