using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Input;
using SteamPluginManager;

namespace SteamPluginManager.Views.BigPicture
{
    public enum BigPictureRecompSection
    {
        Downloads,
        Screenshots,
        Saves,
        Settings
    }

    public partial class BigPictureRecompUtilityView : UserControl
    {
        private sealed class BpDownloadHistoryRow
        {
            public string Name { get; init; } = string.Empty;
            public string Subline { get; init; } = string.Empty;
            public string Status { get; init; } = string.Empty;
            public string CoverUrl { get; init; } = string.Empty;
        }

        private BigPictureRecompSection _activeSection;
        private RecompSettings _settings = new();

        public BigPictureRecompUtilityView(BigPictureRecompSection initialSection = BigPictureRecompSection.Downloads)
        {
            InitializeComponent();
            _activeSection = initialSection;
            Loaded += (_, _) => SelectSection(_activeSection);
        }

        public void SelectSection(BigPictureRecompSection section)
        {
            _activeSection = section;

            TabDownloadsButton.Tag = section == BigPictureRecompSection.Downloads ? "Selected" : null;
            TabScreenshotsButton.Tag = section == BigPictureRecompSection.Screenshots ? "Selected" : null;
            TabSavesButton.Tag = section == BigPictureRecompSection.Saves ? "Selected" : null;
            TabSettingsButton.Tag = section == BigPictureRecompSection.Settings ? "Selected" : null;

            DownloadsSectionPanel.Visibility = section == BigPictureRecompSection.Downloads ? Visibility.Visible : Visibility.Collapsed;
            ScreenshotsSectionPanel.Visibility = section == BigPictureRecompSection.Screenshots ? Visibility.Visible : Visibility.Collapsed;
            SavesSectionPanel.Visibility = section == BigPictureRecompSection.Saves ? Visibility.Visible : Visibility.Collapsed;
            SettingsSectionPanel.Visibility = section == BigPictureRecompSection.Settings ? Visibility.Visible : Visibility.Collapsed;

            switch (section)
            {
                case BigPictureRecompSection.Downloads:
                    SectionTitleText.Text = "Downloads";
                    SectionSubtitleText.Text = "Completed HZ Recomp installations and archive history.";
                    RefreshDownloads();
                    break;
                case BigPictureRecompSection.Screenshots:
                    SectionTitleText.Text = "Screenshots";
                    SectionSubtitleText.Text = "Captured Recomp screenshots — select any image for fullscreen view.";
                    RefreshScreenshots();
                    break;
                case BigPictureRecompSection.Saves:
                    SectionTitleText.Text = "Save Backups";
                    SectionSubtitleText.Text = "Create and restore save backups for installed HZ Recomp titles.";
                    RefreshSaves();
                    break;
                case BigPictureRecompSection.Settings:
                    SectionTitleText.Text = "Recomp Settings";
                    SectionSubtitleText.Text = "Manage installation behavior and Recomp library folders.";
                    RefreshSettings();
                    break;
            }
        }

        public bool HandleConsoleShortcut(GamepadAction action)
        {
            if (action != GamepadAction.PrevTab && action != GamepadAction.NextTab)
                return false;

            int current = (int)_activeSection;
            int count = 4;
            int next = action == GamepadAction.NextTab
                ? (current + 1) % count
                : (current - 1 + count) % count;

            SelectSection((BigPictureRecompSection)next);
            return true;
        }

        private void SectionTab_Click(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, TabDownloadsButton)) SelectSection(BigPictureRecompSection.Downloads);
            else if (ReferenceEquals(sender, TabScreenshotsButton)) SelectSection(BigPictureRecompSection.Screenshots);
            else if (ReferenceEquals(sender, TabSavesButton)) SelectSection(BigPictureRecompSection.Saves);
            else if (ReferenceEquals(sender, TabSettingsButton)) SelectSection(BigPictureRecompSection.Settings);
        }

        private void RefreshDownloads()
        {
            var history = RecompService.LoadDownloadHistory()
                .OrderByDescending(h => h.CompletedAt)
                .Select(h => new BpDownloadHistoryRow
                {
                    Name = h.Name,
                    Subline = $"v{h.Version}  ·  {h.CompletedAt.ToLocalTime():dd MMM yyyy, HH:mm}",
                    Status = string.IsNullOrWhiteSpace(h.Status) ? (h.IsInstalledDone ? "Installed" : "Done") : h.Status,
                    CoverUrl = h.CoverUrl
                })
                .ToList();

            DownloadsHistoryItems.ItemsSource = history;
            DownloadsCountText.Text = history.Count == 1 ? "1 completed entry" : $"{history.Count} completed entries";
            DownloadsEmptyText.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            RecompService.ClearDownloadHistory();
            RefreshDownloads();
            WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Download history cleared");
        }

        private void RefreshScreenshots()
        {
            var shots = RecompService.LoadLocalScreenshots();
            ScreenshotsGridItems.ItemsSource = shots;
            ScreenshotsCountText.Text = shots.Count == 1 ? "1 screenshot" : $"{shots.Count} screenshots";
            ScreenshotsEmptyText.Visibility = shots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OpenShotsFolderButton_Click(object sender, RoutedEventArgs e)
            => RecompView.OpenScreenshotsFolder();

        private void ScreenshotCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is RecompScreenshotItem item)
                WindowNavigator.GetBigPicture()?.ShowBigPictureMediaLightbox(item.FileName, item.FilePath);
        }

        private void RefreshSaves()
        {
            SavesFolderLabel.Text = $"Backup folder: {RecompService.SavesBackupFolder}";
            var installed = RecompService.LoadInstalledRecomps();
            var backups = RecompService.LoadSaveBackups();

            InstalledGamesSavesPanel.Children.Clear();
            NoInstalledRecompsText.Visibility = installed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var entry in installed)
            {
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0D, 0x0F, 0x14)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(18, 14, 18, 14),
                    Margin = new Thickness(0, 0, 0, 10)
                };

                var grid = new Grid();
                var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 170, 0) };
                meta.Children.Add(new TextBlock { Text = entry.Name, FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
                meta.Children.Add(new TextBlock { Text = entry.InstallPath, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), TextTrimming = TextTrimming.CharacterEllipsis });
                grid.Children.Add(meta);

                var btn = new Button
                {
                    Content = "Backup Saves Now",
                    Style = (Style)FindResource("BpRecompPillButton"),
                    Height = 38,
                    Padding = new Thickness(16, 0, 16, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btn.Click += (_, _) =>
                {
                    try
                    {
                        RecompService.CreateSaveBackup(entry);
                        RefreshSaves();
                        WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Created save backup for {entry.Name}");
                    }
                    catch (Exception ex)
                    {
                        WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Backup failed: {ex.Message}");
                    }
                };
                grid.Children.Add(btn);
                row.Child = grid;
                InstalledGamesSavesPanel.Children.Add(row);
            }

            SaveBackupsListPanel.Children.Clear();
            NoSaveBackupsText.Visibility = backups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var installedById = installed.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

            foreach (var backup in backups)
            {
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0D, 0x0F, 0x14)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(18, 14, 18, 14),
                    Margin = new Thickness(0, 0, 0, 10)
                };

                var grid = new Grid();
                var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 140, 0) };
                meta.Children.Add(new TextBlock { Text = backup.GameName, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
                meta.Children.Add(new TextBlock { Text = backup.SummaryLabel, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)) });
                grid.Children.Add(meta);

                var restoreBtn = new Button
                {
                    Content = "Restore",
                    Style = (Style)FindResource("BpRecompPillButton"),
                    Height = 36,
                    Padding = new Thickness(16, 0, 16, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                restoreBtn.Click += (_, _) =>
                {
                    if (!installedById.TryGetValue(backup.GameId, out var target))
                    {
                        WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Target Recomp game is not installed");
                        return;
                    }

                    var res = ModernMessageBox.Show(
                        Window.GetWindow(this),
                        $"Restore save backup '{backup.FileName}' for {backup.GameName}?",
                        "Restore Save Backup",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (res == MessageBoxResult.Yes)
                    {
                        RecompService.RestoreSaveBackup(backup, target);
                        WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Restored save for {backup.GameName}");
                    }
                };
                grid.Children.Add(restoreBtn);
                row.Child = grid;
                SaveBackupsListPanel.Children.Add(row);
            }
        }

        private void OpenSavesFolderButton_Click(object sender, RoutedEventArgs e)
            => RecompView.OpenSavesFolder();

        private void RefreshSettings()
        {
            _settings = RecompService.LoadSettings();
            ApplyToggleLabel(ValHideAi, _settings.HideAiAssisted);
            ApplyToggleLabel(ValAskInstallDir, _settings.AskWhereToInstall);
            ApplyToggleLabel(ValKeepDownloads, _settings.KeepDownloads);
            ApplyToggleLabel(ValShowFeaturedHero, _settings.ShowFeaturedHero);

            LibraryFoldersPanel.Children.Clear();
            foreach (string folder in _settings.LibraryDirs)
            {
                bool isDefault = string.Equals(folder, _settings.DefaultLibraryDir, StringComparison.OrdinalIgnoreCase);
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0D, 0x0F, 0x14)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(18, 14, 18, 14),
                    Margin = new Thickness(0, 0, 0, 10)
                };

                var grid = new Grid();
                var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 260, 0) };
                meta.Children.Add(new TextBlock { Text = folder, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
                meta.Children.Add(new TextBlock
                {
                    Text = isDefault ? "Default installation folder" : "Secondary library folder",
                    FontSize = 12,
                    Foreground = isDefault ? new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)) : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))
                });
                grid.Children.Add(meta);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

                var openBtn = new Button
                {
                    Content = "Open",
                    Style = (Style)FindResource("BpRecompPillButton"),
                    Height = 36,
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(0, 0, 8, 0)
                };
                openBtn.Click += (_, _) =>
                {
                    Directory.CreateDirectory(folder);
                    Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
                };
                actions.Children.Add(openBtn);

                if (!isDefault)
                {
                    var defBtn = new Button
                    {
                        Content = "Set Default",
                        Style = (Style)FindResource("BpRecompPillButton"),
                        Height = 36,
                        Padding = new Thickness(14, 0, 14, 0),
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                    defBtn.Click += (_, _) =>
                    {
                        _settings.DefaultLibraryDir = folder;
                        RecompService.SaveSettings(_settings);
                        RefreshSettings();
                        WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Default Recomp folder updated");
                    };
                    actions.Children.Add(defBtn);

                    var remBtn = new Button
                    {
                        Content = "Remove",
                        Style = (Style)FindResource("BpRecompPillButton"),
                        Height = 36,
                        Padding = new Thickness(14, 0, 14, 0),
                        Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x11, 0x15)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44)),
                        Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5))
                    };
                    remBtn.Click += (_, _) =>
                    {
                        _settings.LibraryDirs.RemoveAll(d => string.Equals(d, folder, StringComparison.OrdinalIgnoreCase));
                        RecompService.SaveSettings(_settings);
                        RefreshSettings();
                    };
                    actions.Children.Add(remBtn);
                }

                grid.Children.Add(actions);
                row.Child = grid;
                LibraryFoldersPanel.Children.Add(row);
            }
        }

        private static void ApplyToggleLabel(TextBlock label, bool isOn)
        {
            label.Text = isOn ? "ON" : "OFF";
            label.Foreground = new SolidColorBrush(isOn ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0x94, 0xA3, 0xB8));
        }

        private void RecompToggleRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button row) return;
            _settings = RecompService.LoadSettings();

            if (row == RowHideAi) _settings.HideAiAssisted = !_settings.HideAiAssisted;
            else if (row == RowAskInstallDir) _settings.AskWhereToInstall = !_settings.AskWhereToInstall;
            else if (row == RowKeepDownloads) _settings.KeepDownloads = !_settings.KeepDownloads;
            else if (row == RowShowFeaturedHero) _settings.ShowFeaturedHero = !_settings.ShowFeaturedHero;

            RecompService.SaveSettings(_settings);
            RefreshSettings();
            WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Recomp settings saved");
        }

        private void AddFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Select Recomp Library Folder" };
            if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName))
                return;

            _settings = RecompService.LoadSettings();
            if (!_settings.LibraryDirs.Any(d => string.Equals(d, dlg.FolderName, StringComparison.OrdinalIgnoreCase)))
                _settings.LibraryDirs.Add(dlg.FolderName);
            RecompService.SaveSettings(_settings);
            RefreshSettings();
        }

        private void ResetSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            var res = ModernMessageBox.Show(
                Window.GetWindow(this),
                "Reset HZ Recomp settings to defaults? Installed games and backups will stay untouched.",
                "Reset Recomp Settings",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes)
            {
                RecompService.ResetSettings();
                RefreshSettings();
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Recomp settings reset to defaults");
            }
        }
    }
}
