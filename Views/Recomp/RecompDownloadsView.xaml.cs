using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SteamPluginManager.Models;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompDownloadsView : Grid
    {
        private RecompView? _owner;

        public RecompDownloadsView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void UpdateList(
            List<RecompDownloadItem> queueItems,
            List<RecompDownloadItem> completedItems,
            int activeCount,
            int totalCount)
        {
            DownloadingSection.Visibility = queueItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DownloadingCountText.Text = queueItems.Count.ToString();
            PauseAllDownloadsBtn.Content = activeCount > 0 ? "Pause All" : "Resume All";
            if (DownloadsItemsControl.ItemsSource is not List<RecompDownloadItem> currentQueue || !currentQueue.SequenceEqual(queueItems))
                DownloadsItemsControl.ItemsSource = queueItems;

            CompletedDownloadsSection.Visibility = completedItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CompletedCountText.Text = completedItems.Count.ToString();
            string prevDateLabel = string.Empty;
            var today = DateTime.Now.Date;
            foreach (var item in completedItems)
            {
                var localDate = item.CompletedAt.ToLocalTime().Date;
                string label = localDate == today
                    ? "TODAY"
                    : (localDate == today.AddDays(-1) ? "YESTERDAY" : localDate.ToString("MMM dd, yyyy").ToUpperInvariant());
                item.HistoryDateLabel = label;
                item.ShowDateHeader = !string.Equals(label, prevDateLabel, StringComparison.Ordinal);
                prevDateLabel = label;
                item.NotifyChanged();
            }
            if (CompletedDownloadsItemsControl.ItemsSource is not List<RecompDownloadItem> currentDone || !currentDone.SequenceEqual(completedItems))
                CompletedDownloadsItemsControl.ItemsSource = completedItems;

            foreach (var d in queueItems)
                d.NotifyChanged();

            DownloadsEmptyText.Visibility = totalCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void TogglePauseDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || sender is not Button { Tag: RecompDownloadItem item })
                return;

            if (item.IsActive)
            {
                item.PauseRequested = true;
                item.Cts?.Cancel();
            }
            else if (item.IsPaused)
            {
                await _owner.RunDownloadItemAsync(item);
            }
        }

        private void PauseAllDownloads_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null)
                return;

            var active = _owner.Downloads.Where(d => d.IsActive).ToList();
            if (active.Count > 0)
            {
                foreach (var d in active)
                {
                    d.PauseRequested = true;
                    d.Cts?.Cancel();
                }
            }
            else
            {
                var paused = _owner.Downloads.Where(d => d.IsPaused).ToList();
                foreach (var d in paused)
                    _ = _owner.RunDownloadItemAsync(d);
            }
        }

        private void CancelDownloadItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: RecompDownloadItem item })
                _owner?.CancelDownloadEntry(item);
        }

        private void ClearCompletedDownloads_Click(object sender, RoutedEventArgs e)
            => _owner?.ClearCompletedDownloads();

        private async void OpenHistoryItemDetail_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || sender is not Button { Tag: RecompDownloadItem item })
                return;

            var matched = _owner.AllApps.FirstOrDefault(a => string.Equals(a.Id, item.AppId, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                await _owner.OpenDetailAsync(matched);
            else if (Directory.Exists(item.InstallPath))
                Process.Start(new ProcessStartInfo("explorer.exe", item.InstallPath) { UseShellExecute = true });
        }
    }
}
