using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SteamPluginManager.Services.API;
using SteamPluginManager.UI.Controls;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompComingSoonView : Grid
    {
        private RecompView? _owner;

        public RecompComingSoonView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void Refresh()
        {
            if (_owner == null)
                return;

            var settings = RecompService.LoadSettings();
            var list = RecompView.OneEachByTitle(_owner.AllApps
                .Where(a => a.IsComingSoon && (!settings.HideAiAssisted || !a.IsAiAssisted))
                .OrderByDescending(a => a.AddedAt ?? a.ReleasedAt ?? DateTime.MinValue)
                .ThenByDescending(a => a.Downloads))
                .ToList();

            ComingSoonCountText.Text = $"{list.Count} {(list.Count == 1 ? "Recomp" : "Recomps")} on the Way";
            ComingSoonItemsControl.ItemsSource = list;
            ComingSoonEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RequestRecompBtn_Click(object sender, RoutedEventArgs e)
        {
            RequestRecompUrlBox.Text = string.Empty;
            RequestRecompNoteBox.Text = string.Empty;
            RequestRecompErrorText.Text = string.Empty;
            RequestRecompErrorText.Visibility = Visibility.Collapsed;
            SendRecompRequestBtn.IsEnabled = true;
            SendRecompRequestBtn.Content = "Send Request";
            RequestRecompModal.Visibility = Visibility.Visible;
            RequestRecompUrlBox.Focus();
        }

        private void CloseRequestRecompModal_Click(object sender, RoutedEventArgs e)
            => RequestRecompModal.Visibility = Visibility.Collapsed;

        private void RequestRecompBackdrop_Click(object sender, MouseButtonEventArgs e)
            => RequestRecompModal.Visibility = Visibility.Collapsed;

        private void ModalCard_ConsumeClick(object sender, MouseButtonEventArgs e)
            => e.Handled = true;

        private void RequestRecompUrlBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                SendRecompRequestBtn_Click(sender, e);
            else if (e.Key == Key.Escape)
                RequestRecompModal.Visibility = Visibility.Collapsed;
        }

        private async void SendRecompRequestBtn_Click(object sender, RoutedEventArgs e)
        {
            string rawUrl = RequestRecompUrlBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                RequestRecompUrlBox.Focus();
                return;
            }

            string normalized = rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? rawUrl
                : "https://" + rawUrl;

            string trimmedNorm = normalized.TrimEnd('/');
            var existing = _owner?.AllApps.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.Repo) &&
                string.Equals(a.RepoUrl.TrimEnd('/'), trimmedNorm, StringComparison.OrdinalIgnoreCase));

            if (existing != null && _owner != null)
            {
                RequestRecompModal.Visibility = Visibility.Collapsed;
                await _owner.OpenDetailAsync(existing);
                ModernMessageBox.ShowInformation($"{existing.Name} is already listed in the launcher.", "Already Listed");
                return;
            }

            RequestRecompErrorText.Visibility = Visibility.Collapsed;
            SendRecompRequestBtn.IsEnabled = false;
            SendRecompRequestBtn.Content = "Sending...";

            try
            {
                var (ok, message) = await RecompService.SendRecompRequestAsync(rawUrl, RequestRecompNoteBox.Text);
                if (ok)
                {
                    RequestRecompModal.Visibility = Visibility.Collapsed;
                    ModernMessageBox.ShowInformation(message, "Request Sent");
                }
                else
                {
                    RequestRecompErrorText.Text = message;
                    RequestRecompErrorText.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                RequestRecompErrorText.Text = ex.Message;
                RequestRecompErrorText.Visibility = Visibility.Visible;
            }
            finally
            {
                SendRecompRequestBtn.IsEnabled = true;
                SendRecompRequestBtn.Content = "Send Request";
            }
        }
    }
}
