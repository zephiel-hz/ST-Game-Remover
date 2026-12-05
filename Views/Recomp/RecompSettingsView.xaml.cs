using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.UI.Controls;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompSettingsView : Grid
    {
        private RecompView? _owner;
        private bool _isSyncingSettingsUi;

        public RecompSettingsView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void Refresh()
        {
            var settings = RecompService.LoadSettings();
            _isSyncingSettingsUi = true;
            try
            {
                if (SetHideAiSwitch != null) SetHideAiSwitch.IsChecked = settings.HideAiAssisted;
                if (SetAskWhereSwitch != null) SetAskWhereSwitch.IsChecked = settings.AskWhereToInstall;
                if (SetKeepDownloadsSwitch != null) SetKeepDownloadsSwitch.IsChecked = settings.KeepDownloads;
                if (SetShowHeroSwitch != null) SetShowHeroSwitch.IsChecked = settings.ShowFeaturedHero;
                if (SetShowSliderSwitch != null) SetShowSliderSwitch.IsChecked = settings.ShowLibrarySizeSlider;

                string sp = (settings.StartPage ?? "home").ToLowerInvariant();
                if (SetStartHomeBtn != null) SetStartHomeBtn.IsChecked = sp == "home";
                if (SetStartCatalogBtn != null) SetStartCatalogBtn.IsChecked = sp == "discover";
                if (SetStartLibraryBtn != null) SetStartLibraryBtn.IsChecked = sp == "library";

                var installed = RecompService.LoadInstalledRecomps();
                var folderItems = settings.LibraryDirs.Select(dir =>
                {
                    int gameCount = installed.Count(i =>
                        !string.IsNullOrWhiteSpace(i.InstallPath) &&
                        i.InstallPath.StartsWith(dir, StringComparison.OrdinalIgnoreCase));
                    string freeText = string.Empty;
                    try
                    {
                        string? root = Path.GetPathRoot(dir);
                        if (!string.IsNullOrWhiteSpace(root))
                        {
                            var di = new DriveInfo(root);
                            if (di.IsReady)
                                freeText = $"{di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0):F1} GB free · ";
                        }
                    }
                    catch { }

                    bool isDef = string.Equals(dir, settings.DefaultLibraryDir, StringComparison.OrdinalIgnoreCase);
                    return new RecompLibraryFolderItem
                    {
                        FolderPath = dir,
                        IsDefault = isDef,
                        DetailsText = $"{freeText}{gameCount} {(gameCount == 1 ? "recomp" : "recomps")}{(isDef ? " · default" : string.Empty)}"
                    };
                }).ToList();

                if (SetLibraryFoldersItemsControl != null)
                    SetLibraryFoldersItemsControl.ItemsSource = folderItems;

                var roms = RecompService.LoadRomFolders();
                if (SetRomFoldersItemsControl != null)
                    SetRomFoldersItemsControl.ItemsSource = roms;
                if (SetRomFoldersEmptyText != null)
                    SetRomFoldersEmptyText.Visibility = roms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                if (SetScreenshotsPathText != null)
                    SetScreenshotsPathText.Text = RecompService.ScreenshotsFolder;
                if (SetSavesPathText != null)
                    SetSavesPathText.Text = RecompService.SavesBackupFolder;
                if (SetDownloadHistoryCountText != null)
                {
                    int histCount = RecompService.LoadDownloadHistory().Count;
                    SetDownloadHistoryCountText.Text = $"{histCount} {(histCount == 1 ? "entry" : "entries")} saved";
                }

                string sysDir = Environment.SystemDirectory;
                bool hasVc = File.Exists(Path.Combine(sysDir, "vcruntime140_1.dll")) ||
                             File.Exists(Path.Combine(sysDir, "vcruntime140.dll"));
                bool hasVulkan = File.Exists(Path.Combine(sysDir, "vulkan-1.dll"));
                bool hasAvx2 = System.Runtime.Intrinsics.X86.Avx2.IsSupported;

                SetPcStatus(SetPcVcRedistText, hasVc, "Installed", "Missing");
                SetPcStatus(SetPcVulkanText, hasVulkan, "Available", "Not detected");
                SetPcStatus(SetPcAvx2Text, hasAvx2, "Supported", "Not supported");
                if (SetPcOsText != null)
                    SetPcOsText.Text = $"{Environment.OSVersion} · {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}";
            }
            finally
            {
                _isSyncingSettingsUi = false;
            }
        }

        internal void UpdateDownloadHistoryCount(int count)
        {
            if (SetDownloadHistoryCountText != null)
                SetDownloadHistoryCountText.Text = $"{count} {(count == 1 ? "entry" : "entries")} saved";
        }

        private static void SetPcStatus(TextBlock? target, bool ok, string okText, string badText)
        {
            if (target == null) return;
            target.Text = ok ? okText : badText;
            target.Foreground = ok
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3EE08F")!)
                : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF8D8D")!);
        }

        private void SettingsTab_Changed(object sender, RoutedEventArgs e)
        {
            if (SetPageGeneral == null) return;
            SetPageGeneral.Visibility = SetTabGeneralBtn?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SetPageLibrary.Visibility = SetTabLibraryBtn?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SetPageDownloads.Visibility = SetTabDownloadsBtn?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SetPageAppearance.Visibility = SetTabAppearanceBtn?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SetPagePc.Visibility = SetTabPcBtn?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SetPageAbout.Visibility = SetTabAboutBtn?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SettingsOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSettingsUi || !IsLoaded) return;
            var settings = RecompService.LoadSettings();
            settings.HideAiAssisted = SetHideAiSwitch?.IsChecked == true;
            settings.AskWhereToInstall = SetAskWhereSwitch?.IsChecked == true;
            settings.KeepDownloads = SetKeepDownloadsSwitch?.IsChecked == true;
            settings.ShowFeaturedHero = SetShowHeroSwitch?.IsChecked == true;
            settings.ShowLibrarySizeSlider = SetShowSliderSwitch?.IsChecked == true;
            RecompService.SaveSettings(settings);

            _owner?.OnSettingsChanged(settings);
        }

        private void SettingsStartPage_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSettingsUi || !IsLoaded) return;
            var settings = RecompService.LoadSettings();
            settings.StartPage = SetStartCatalogBtn?.IsChecked == true
                ? "discover"
                : (SetStartLibraryBtn?.IsChecked == true ? "library" : "home");
            RecompService.SaveSettings(settings);
        }

        private void AddLibraryFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Select Library Folder" };
            if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName))
                return;

            var settings = RecompService.LoadSettings();
            if (!settings.LibraryDirs.Any(d => string.Equals(d, dlg.FolderName, StringComparison.OrdinalIgnoreCase)))
                settings.LibraryDirs.Add(dlg.FolderName);
            RecompService.SaveSettings(settings);
            Refresh();
        }

        private void MakeDefaultLibraryFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string path })
            {
                var settings = RecompService.LoadSettings();
                settings.DefaultLibraryDir = path;
                RecompService.SaveSettings(settings);
                Refresh();
            }
        }

        private void RemoveLibraryFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string path })
            {
                var settings = RecompService.LoadSettings();
                if (!string.Equals(path, settings.DefaultLibraryDir, StringComparison.OrdinalIgnoreCase))
                {
                    settings.LibraryDirs.RemoveAll(d => string.Equals(d, path, StringComparison.OrdinalIgnoreCase));
                    RecompService.SaveSettings(settings);
                    Refresh();
                }
            }
        }

        private void OpenSpecificFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string path })
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
            }
        }

        private void OpenKeptDownloadsFolder_Click(object sender, RoutedEventArgs e)
        {
            string keptDir = Path.Combine(RecompService.GetDefaultInstallBaseDir(), ".downloads");
            Directory.CreateDirectory(keptDir);
            Process.Start(new ProcessStartInfo("explorer.exe", keptDir) { UseShellExecute = true });
        }

        private void ResetRecompSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!ModernMessageBox.ShowConfirm(
                "Reset HZ Recomp settings to defaults (C:\\HZ Recomp)? Installed games and save backups will stay untouched.",
                "Reset Settings"))
            {
                return;
            }

            RecompService.ResetSettings();
            Refresh();
            _owner?.OnSettingsChanged(RecompService.LoadSettings());
        }

        private void CheckAppUpdates_Click(object sender, RoutedEventArgs e)
            => WindowNavigator.CheckForUpdates();

        private async void RefreshCatalog_Click(object sender, RoutedEventArgs e)
        {
            if (_owner != null)
                await _owner.LoadCatalogAsync(forceRefresh: true);
        }

        private void OpenAddRecompModal_Click(object sender, RoutedEventArgs e)
            => _owner?.OpenAddRecompModal();

        private void AddRomFolder_Click(object sender, RoutedEventArgs e)
            => _owner?.AddRomFolder();

        private void OpenScreenshotsFolder_Click(object sender, RoutedEventArgs e)
            => RecompView.OpenScreenshotsFolder();

        private void OpenSavesFolder_Click(object sender, RoutedEventArgs e)
            => RecompView.OpenSavesFolder();

        private void ClearCompletedDownloads_Click(object sender, RoutedEventArgs e)
            => _owner?.ClearCompletedDownloads();
    }
}
