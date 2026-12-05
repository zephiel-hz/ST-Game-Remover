using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompLibraryView : Grid
    {
        private RecompView? _owner;

        public RecompLibraryView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void ApplySliderVisibility(bool showSlider)
        {
            if (LibrarySizeSliderPill != null)
                LibrarySizeSliderPill.Visibility = showSlider ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void Refresh()
        {
            if (_owner == null)
                return;

            ApplySliderVisibility(RecompService.LoadSettings().ShowLibrarySizeSlider);

            var installedList = RecompService.LoadInstalledRecomps();
            var savedList = RecompService.LoadSavedLibrary();
            var byId = _owner.AllApps
                .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var savedById = savedList
                .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var combined = new List<RecompApp>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var inst in installedList)
            {
                seenIds.Add(inst.Id);
                string sub = inst.LastPlayed.HasValue
                    ? $"Played {RecompView.FormatRelativeAge(inst.LastPlayed)}"
                    : "Not played yet";

                savedById.TryGetValue(inst.Id, out var savedMatch);
                RecompApp card = byId.TryGetValue(inst.Id, out var matched)
                    ? matched
                    : new RecompApp
                    {
                        Id = inst.Id,
                        Name = inst.Name,
                        Game = !string.IsNullOrWhiteSpace(savedMatch?.Game) ? savedMatch.Game : inst.Name,
                        OriginDisplayName = string.IsNullOrWhiteSpace(inst.OriginDisplayName) ? "PC" : inst.OriginDisplayName,
                        CoverUrl = !string.IsNullOrWhiteSpace(inst.CoverUrl) ? inst.CoverUrl : (savedMatch?.CoverUrl ?? string.Empty),
                        Repo = savedMatch?.Repo ?? string.Empty,
                        Version = inst.Version,
                        ReleasesCount = 1,
                        Systems = new List<string> { "windows" }
                    };

                combined.Add(card.WithLibraryState(true, inst, inst.InstalledAt, inst.LastPlayed, sub));
            }

            foreach (var saved in savedList)
            {
                if (seenIds.Contains(saved.Id))
                    continue;

                seenIds.Add(saved.Id);
                RecompApp card = byId.TryGetValue(saved.Id, out var matched)
                    ? matched
                    : new RecompApp
                    {
                        Id = saved.Id,
                        Name = saved.Name,
                        Game = string.IsNullOrWhiteSpace(saved.Game) ? saved.Name : saved.Game,
                        OriginDisplayName = string.IsNullOrWhiteSpace(saved.OriginDisplayName) ? "PC" : saved.OriginDisplayName,
                        CoverUrl = saved.CoverUrl,
                        Repo = saved.Repo,
                        ReleasesCount = string.IsNullOrWhiteSpace(saved.Repo) ? 0 : 1,
                        Systems = new List<string> { "windows" }
                    };

                combined.Add(card.WithLibraryState(false, null, saved.AddedAt, null, "Not installed"));
            }

            int totalCount = combined.Count;
            int installedCount = combined.Count(a => a.IsInstalledInLibrary);
            int notInstalledCount = totalCount - installedCount;

            LibAllCountText.Text = totalCount.ToString();
            LibInstalledCountText.Text = installedCount.ToString();
            LibNotInstalledCountText.Text = notInstalledCount.ToString();
            LibrarySubtitleText.Text = $"{totalCount} {(totalCount == 1 ? "game" : "games")}. Right-click one for quick actions.";

            if (LibFilterInstalledBtn?.IsChecked == true && installedCount == 0 && totalCount > 0 && LibFilterAllBtn != null)
                LibFilterAllBtn.IsChecked = true;

            IEnumerable<RecompApp> query = combined;
            if (LibFilterInstalledBtn?.IsChecked == true)
                query = query.Where(a => a.IsInstalledInLibrary);
            else if (LibFilterNotInstalledBtn?.IsChecked == true)
                query = query.Where(a => !a.IsInstalledInLibrary);

            string search = (LibrarySearchBox?.Text ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(a =>
                    a.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    a.Game.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    a.OriginDisplayName.Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            int sortIdx = LibrarySortComboBox?.SelectedIndex ?? 0;
            query = sortIdx switch
            {
                1 => query.OrderByDescending(a => a.LibraryAddedAt).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
                2 => query.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
                _ => query.OrderByDescending(a => a.LibraryLastPlayed ?? DateTime.MinValue)
                          .ThenByDescending(a => a.IsInstalledInLibrary)
                          .ThenByDescending(a => a.LibraryAddedAt)
                          .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            };

            var result = query.ToList();
            LibraryItemsControl.ItemsSource = result;
            LibraryEmptyText.Visibility = result.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            LibraryEmptyTitleText.Text = totalCount == 0 ? "Your library is empty" : "No matching games";
            LibraryEmptyDescText.Text = totalCount == 0
                ? "Add games from Home or Catalog, or click Add a Recomp to link a local .exe build or GitHub repo."
                : "Try clearing the search query or switching filter chips.";
        }

        private void LibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded) Refresh();
        }

        private void LibrarySort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) Refresh();
        }

        private void LibraryFilterChip_Changed(object sender, RoutedEventArgs e)
        {
            if (IsLoaded) Refresh();
        }

        private void LibraryTileSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LibraryPanel != null)
                LibraryPanel.Tag = e.NewValue + 16.0;
        }

        private void SeeAllDiscover_Click(object sender, RoutedEventArgs e) => _owner?.NavigateSection("discover");

        private void OpenAddRecompModal_Click(object sender, RoutedEventArgs e) => _owner?.OpenAddRecompModal();
    }
}
