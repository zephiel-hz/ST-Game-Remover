using System;
using System.Collections.Generic;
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
    public partial class RecompSavesView : Grid
    {
        private RecompView? _owner;

        public RecompSavesView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void Refresh()
        {
            var allApps = _owner?.AllApps ?? Array.Empty<RecompApp>();
            var backups = RecompService.LoadSaveBackups();
            var installed = RecompService.LoadInstalledRecomps();
            var byId = backups
                .GroupBy(b => b.GameId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).ToList(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<RecompSaveGameRow>();
            var handledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var inst in installed.OrderByDescending(i => i.LastPlayed ?? i.InstalledAt))
            {
                handledIds.Add(inst.Id);
                string safeInstId = RecompService.GetSafePathSegment(inst.Id, inst.Name);
                handledIds.Add(safeInstId);
                var list = new List<RecompSaveBackupItem>();
                if (byId.TryGetValue(inst.Id, out var directList))
                    list.AddRange(directList);
                if (!string.Equals(safeInstId, inst.Id, StringComparison.OrdinalIgnoreCase) && byId.TryGetValue(safeInstId, out var safeList))
                    list.AddRange(safeList);
                list = list.OrderByDescending(x => x.CreatedAt).ToList();

                var appMatch = allApps.FirstOrDefault(a => string.Equals(a.Id, inst.Id, StringComparison.OrdinalIgnoreCase));
                string gameName = !string.IsNullOrWhiteSpace(inst.Name) ? inst.Name : (appMatch?.Name ?? inst.Id);
                string coverUrl = !string.IsNullOrWhiteSpace(inst.CoverUrl) ? inst.CoverUrl : (appMatch?.CoverUrl ?? string.Empty);

                foreach (var b in list)
                    b.GameName = gameName;

                string statusText;
                if (list.Count > 0)
                {
                    long gameBytes = list.Sum(x => x.SizeBytes);
                    string gameSize = gameBytes >= 1024 * 1024 ? $"{gameBytes / (1024.0 * 1024.0):F1} MB" : $"{Math.Max(1, gameBytes / 1024)} KB";
                    statusText = $"{list.Count} {(list.Count == 1 ? "copy" : "copies")} kept · Latest {list[0].CreatedAt:MMM d, h:mm tt} · {gameSize}";
                }
                else
                {
                    statusText = inst.LastPlayed.HasValue ? "Played, no backups yet" : "Not played yet";
                }

                rows.Add(new RecompSaveGameRow
                {
                    GameId = inst.Id,
                    GameName = gameName,
                    CoverUrl = coverUrl,
                    StatusText = statusText,
                    HasBackups = list.Count > 0,
                    CanBackupNow = Directory.Exists(inst.InstallPath),
                    InstalledEntry = inst,
                    Backups = list
                });
            }

            foreach (var kv in byId.Where(kv => !handledIds.Contains(kv.Key)))
            {
                var list = kv.Value;
                var appMatch = allApps.FirstOrDefault(a => string.Equals(a.Id, kv.Key, StringComparison.OrdinalIgnoreCase));
                string gameName = appMatch?.Name ?? kv.Key;
                long gameBytes = list.Sum(x => x.SizeBytes);
                string gameSize = gameBytes >= 1024 * 1024 ? $"{gameBytes / (1024.0 * 1024.0):F1} MB" : $"{Math.Max(1, gameBytes / 1024)} KB";

                rows.Add(new RecompSaveGameRow
                {
                    GameId = kv.Key,
                    GameName = gameName,
                    CoverUrl = appMatch?.CoverUrl ?? string.Empty,
                    StatusText = $"{list.Count} {(list.Count == 1 ? "copy" : "copies")} kept · Latest {list[0].CreatedAt:MMM d, h:mm tt} · {gameSize}",
                    HasBackups = list.Count > 0,
                    CanBackupNow = false,
                    Backups = list
                });
            }

            int gamesWithSaves = rows.Count(r => r.HasBackups);
            int totalCopies = backups.Count;
            long totalBytes = backups.Sum(b => b.SizeBytes);

            SavesPcSubtitleText.Text = $"{gamesWithSaves} {(gamesWithSaves == 1 ? "game" : "games")} with saves";
            SavesTotalSizeText.Text = totalBytes == 0
                ? "0 KB"
                : totalBytes >= 1024 * 1024 ? $"{totalBytes / (1024.0 * 1024.0):F1} MB" : $"{Math.Max(1, totalBytes / 1024)} KB";
            SavesCopiesFooterText.Text = $"{totalCopies} {(totalCopies == 1 ? "copy" : "copies")} kept · The newest ten of each game";
            SavesBackupPathText.Text = RecompService.SavesBackupFolder;

            const int slotCount = 34;
            int filledSlots = totalCopies == 0 ? 0 : Math.Clamp(totalCopies, 1, slotCount);
            var activeBrush = TryFindResource("AccentBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(59, 130, 246));
            var emptyBrush = new SolidColorBrush(Color.FromArgb(24, 248, 250, 252));
            emptyBrush.Freeze();
            var slots = new List<Brush>(slotCount);
            for (int i = 0; i < slotCount; i++)
                slots.Add(i < filledSlots ? activeBrush : emptyBrush);
            SavesSlotBlocksControl.ItemsSource = slots;

            if (gamesWithSaves == 0)
            {
                SavesGamesHeaderText.Text = "No Saves Yet";
                SavesGamesHintText.Text = "Play them once and their saves show up here.";
            }
            else
            {
                SavesGamesHeaderText.Text = "Game Saves";
                SavesGamesHintText.Text = $"{gamesWithSaves} {(gamesWithSaves == 1 ? "game" : "games")} backed up";
            }
            SavesGamesHintText.Visibility = Visibility.Visible;

            SavesGamesItemsControl.ItemsSource = rows;
            SavesEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OpenSavesFolder_Click(object sender, RoutedEventArgs e)
            => RecompView.OpenSavesFolder();

        private void ChangeSavesFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select Save Backups Folder",
                InitialDirectory = Directory.Exists(RecompService.SavesBackupFolder)
                    ? RecompService.SavesBackupFolder
                    : RecompService.GetDefaultInstallBaseDir()
            };

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                var settings = RecompService.LoadSettings();
                settings.SaveBackupDir = dlg.FolderName.Trim();
                RecompService.SaveSettings(settings);
                Refresh();
                _owner?.RefreshSettingsView();
            }
        }

        private void BackupGameNow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: RecompSaveGameRow { InstalledEntry: not null } row })
                return;

            try
            {
                string zip = RecompService.CreateSaveBackup(row.InstalledEntry);
                Refresh();
                ModernMessageBox.Show($"Save backup created:\n{zip}", "Save Backup", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(ex.Message, "Save Backup", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ToggleSaveVersions_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: RecompSaveGameRow row })
                row.IsExpanded = !row.IsExpanded;
        }

        private void RestoreSaveBackup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: RecompSaveBackupItem backup })
                return;

            var installed = RecompService.LoadInstalledRecomps()
                .FirstOrDefault(i => string.Equals(i.Id, backup.GameId, StringComparison.OrdinalIgnoreCase));
            if (installed == null)
            {
                ModernMessageBox.Show("Install this game first before restoring a save backup.", "Restore Save", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!ModernMessageBox.ShowConfirm(
                $"Restore save backup '{backup.FileName}' for {installed.Name}?\nThis overwrites current save files in the game's folder.",
                "Restore Save",
                isDestructive: true))
            {
                return;
            }

            try
            {
                RecompService.RestoreSaveBackup(backup, installed);
                ModernMessageBox.Show($"Save restored from {backup.FileName}.", "Restore Save", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show($"Restore failed: {ex.Message}", "Restore Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenSaveBackupFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: RecompSaveBackupItem item } && File.Exists(item.BackupFilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.BackupFilePath}\"") { UseShellExecute = true });
        }
    }
}
