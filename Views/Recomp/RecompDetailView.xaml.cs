using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompDetailView : Grid
    {
        private RecompView? _owner;
        private RecompApp? _app;

        public RecompDetailView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal async Task LoadAsync(RecompApp app, CancellationToken ct)
        {
            _app = app;

            DetailOriginText.Text = app.OriginDisplayName.ToUpperInvariant();
            DetailTitleText.Text = app.Name;
            DetailGameText.Text = $"Based on {app.Game}";
            DetailMetaVersion.Text = string.IsNullOrWhiteSpace(app.Version) ? "-" : app.Version;
            DetailMetaDownloads.Text = app.FormattedDownloads;
            DetailMetaSize.Text = string.IsNullOrWhiteSpace(app.Size) ? "-" : app.Size;
            DetailMetaAuthor.Text = string.IsNullOrWhiteSpace(app.DevDisplayName) ? app.Author : app.DevDisplayName;
            DetailAuthorVerifiedIcon.Visibility = app.IsDeveloperVerified ? Visibility.Visible : Visibility.Collapsed;
            DetailMetaReleased.Text = string.IsNullOrWhiteSpace(app.Released) ? "-" : app.Released;
            DetailBlurbText.Text = app.AboutParagraphs.Count > 0
                ? string.Join("\n\n", app.AboutParagraphs)
                : app.Blurb;

            var detailPills = new List<string>();
            if (app.IsEasySetup) detailPills.Add("Easy Setup");
            if (app.IsGreatOnHandhelds) detailPills.Add("Great on Handhelds");
            foreach (var tg in app.Tags)
            {
                if (!detailPills.Contains(tg, StringComparer.OrdinalIgnoreCase))
                    detailPills.Add(tg);
            }
            DetailTagsItemsControl.ItemsSource = detailPills;
            DetailTagsSection.Visibility = detailPills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var allApps = _owner?.AllApps ?? Array.Empty<RecompApp>();
            var otherVersions = !string.IsNullOrWhiteSpace(app.TitleSlug)
                ? allApps.Where(x => string.Equals(x.TitleSlug, app.TitleSlug, StringComparison.OrdinalIgnoreCase) &&
                                     !string.Equals(x.Id, app.Id, StringComparison.OrdinalIgnoreCase) &&
                                     x.SupportsWindows &&
                                     !x.IsComingSoon).ToList()
                : new List<RecompApp>();
            DetailVariantsItemsControl.ItemsSource = otherVersions;
            DetailVariantsSection.Visibility = otherVersions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            DetailHeroImage.Source = !string.IsNullOrWhiteSpace(app.HeroUrl)
                ? new BitmapImage(new Uri(app.HeroUrl, UriKind.Absolute))
                : (!string.IsNullOrWhiteSpace(app.CoverUrl) ? new BitmapImage(new Uri(app.CoverUrl, UriKind.Absolute)) : null);
            DetailCoverImage.Source = !string.IsNullOrWhiteSpace(app.CoverUrl)
                ? new BitmapImage(new Uri(app.CoverUrl, UriKind.Absolute))
                : null;

            var installed = RecompService.LoadInstalledRecomps().FirstOrDefault(i => string.Equals(i.Id, app.Id, StringComparison.OrdinalIgnoreCase));
            DetailInstallButton.Content = installed != null ? "Play" : (app.IsComingSoon ? "Coming Soon" : "Install / Download");
            DetailInstallButton.IsEnabled = installed != null || !app.IsComingSoon;
            DetailInstallButton.ToolTip = installed != null && !string.IsNullOrWhiteSpace(installed.ExecutablePath)
                ? $"Launch {System.IO.Path.GetFileName(installed.ExecutablePath)}"
                : null;
            DetailSetExeButton.Visibility = installed != null ? Visibility.Visible : Visibility.Collapsed;
            DetailUninstallButton.Visibility = installed != null ? Visibility.Visible : Visibility.Collapsed;
            RecompView.UpdateLibraryToggleButton(DetailSaveLibraryBtn, app, compact: false);

            DetailAssetsItemsControl.ItemsSource = null;
            DetailAssetsStatusText.Text = string.IsNullOrWhiteSpace(app.Repo)
                ? "No GitHub repository linked."
                : "Checking latest GitHub release...";
            DetailAssetsStatusText.Visibility = Visibility.Visible;

            if (!string.IsNullOrWhiteSpace(app.Repo))
            {
                try
                {
                    var assets = await RecompService.GetLatestWindowsAssetsAsync(app.Repo, ct);
                    if (ct.IsCancellationRequested || !ReferenceEquals(_app, app))
                        return;

                    bool isAppInstalled = installed != null;
                    foreach (var asset in assets)
                        asset.IsInstalled = isAppInstalled;

                    DetailAssetsItemsControl.ItemsSource = assets;
                    DetailAssetsStatusText.Text = assets.Count == 0
                        ? "No downloadable Windows release assets found on GitHub."
                        : string.Empty;
                    DetailAssetsStatusText.Visibility = assets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                catch (Exception ex)
                {
                    DetailAssetsStatusText.Text = $"Could not load GitHub release assets: {ex.Message}";
                }
            }
        }

        internal void SyncDownloadState(RecompDownloadItem? selectedActive)
        {
            if (selectedActive != null)
            {
                DetailDownloadProgressPanel.Visibility = Visibility.Visible;
                DetailDownloadProgressBar.Value = selectedActive.ProgressPercent;
                DetailDownloadBytesText.Text = selectedActive.SizeProgressText;
                DetailDownloadSpeedText.Text = selectedActive.SpeedText;
                DetailInstallButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                DetailDownloadProgressPanel.Visibility = Visibility.Collapsed;
                DetailInstallButton.Visibility = Visibility.Visible;
            }
        }

        internal void OnInstallCompleted(RecompApp app)
        {
            if (_app == null || !string.Equals(_app.Id, app.Id, StringComparison.OrdinalIgnoreCase))
                return;

            DetailInstallButton.Content = "Play";
            DetailInstallButton.IsEnabled = true;
            DetailSetExeButton.Visibility = Visibility.Visible;
            DetailUninstallButton.Visibility = Visibility.Visible;
            RecompView.UpdateLibraryToggleButton(DetailSaveLibraryBtn, app, compact: false);
            if (DetailAssetsItemsControl.ItemsSource is IEnumerable<RecompReleaseAsset> currentAssets)
            {
                foreach (var currentAsset in currentAssets)
                    currentAsset.IsInstalled = true;
                DetailAssetsItemsControl.Items.Refresh();
            }
        }

        internal void OnUninstalled(RecompApp app)
        {
            if (_app == null || !string.Equals(_app.Id, app.Id, StringComparison.OrdinalIgnoreCase))
                return;

            DetailInstallButton.Content = _app.IsComingSoon ? "Coming Soon" : "Install / Download";
            DetailInstallButton.IsEnabled = !_app.IsComingSoon;
            DetailInstallButton.ToolTip = null;
            DetailSetExeButton.Visibility = Visibility.Collapsed;
            DetailUninstallButton.Visibility = Visibility.Collapsed;
            RecompView.UpdateLibraryToggleButton(DetailSaveLibraryBtn, _app, compact: false);
            if (DetailAssetsItemsControl.ItemsSource is IEnumerable<RecompReleaseAsset> currentAssets)
            {
                foreach (var asset in currentAssets)
                    asset.IsInstalled = false;
                DetailAssetsItemsControl.Items.Refresh();
            }
        }

        internal void UpdateExecutableTooltip(string appId, string exePath)
        {
            if (_app != null && string.Equals(_app.Id, appId, StringComparison.OrdinalIgnoreCase))
                DetailInstallButton.ToolTip = $"Launch {System.IO.Path.GetFileName(exePath)}";
        }

        private void BackFromDetail_Click(object sender, RoutedEventArgs e) => _owner?.BackFromDetail();

        private async void DetailVariant_Click(object sender, RoutedEventArgs e)
        {
            if (_owner != null && sender is Button { Tag: RecompApp variant })
                await _owner.OpenDetailAsync(variant);
        }

        private async void DetailInstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || _app == null)
                return;

            var installed = RecompService.LoadInstalledRecomps().FirstOrDefault(i => string.Equals(i.Id, _app.Id, StringComparison.OrdinalIgnoreCase));
            if (installed != null)
            {
                _owner.LaunchRecompAndRefresh(installed);
                return;
            }

            if (DetailAssetsItemsControl.ItemsSource is IEnumerable<RecompReleaseAsset> assets && assets.Any())
                await _owner.PromptFolderAndInstallAsync(_app, assets.First());
            else
                Process.Start(new ProcessStartInfo(_app.RepoUrl) { UseShellExecute = true });
        }

        private async void DetailAssetInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_owner != null && _app != null && sender is Button { Tag: RecompReleaseAsset asset })
                await _owner.PromptFolderAndInstallAsync(_app, asset);
        }

        private void CancelSelectedDownload_Click(object sender, RoutedEventArgs e) => _owner?.CancelSelectedDownload();

        private void DetailSetExeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || _app == null)
                return;

            var installed = RecompService.LoadInstalledRecomps()
                .FirstOrDefault(i => string.Equals(i.Id, _app.Id, StringComparison.OrdinalIgnoreCase));
            if (installed != null)
                _owner.PromptSelectExecutable(installed);
        }

        private void DetailUninstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || _app == null)
                return;

            var installed = RecompService.LoadInstalledRecomps()
                .FirstOrDefault(i => string.Equals(i.Id, _app.Id, StringComparison.OrdinalIgnoreCase));
            if (installed != null)
                _owner.TryUninstallRecomp(_app, installed);
        }

        private void DetailSaveLibraryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || _app == null)
                return;

            _owner.ToggleSavedInLibrary(_app);
            RecompView.UpdateLibraryToggleButton(DetailSaveLibraryBtn, _app, compact: false);
        }

        private void DetailRepoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_app != null)
                Process.Start(new ProcessStartInfo(_app.RepoUrl) { UseShellExecute = true });
        }
    }
}
