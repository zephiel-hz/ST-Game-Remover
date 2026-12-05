using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompCatalogView : Grid
    {
        private const int CatalogPageSize = 30;

        private RecompView? _owner;
        private List<RecompApp> _filteredCatalog = new();
        private int _catalogPage;
        private bool _isSyncingCatalogFilters;
        private CancellationTokenSource? _searchDebounceCts;

        public RecompCatalogView()
        {
            InitializeComponent();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void PopulateFilters()
        {
            if (_owner == null)
                return;

            var allApps = _owner.AllApps;
            _isSyncingCatalogFilters = true;
            try
            {
                var origins = allApps
                    .Where(a => !string.IsNullOrWhiteSpace(a.OriginDisplayName))
                    .Select(a => a.OriginDisplayName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                OriginFilterComboBox.Items.Clear();
                StickyOriginComboBox.Items.Clear();
                OriginFilterComboBox.Items.Add("Any");
                StickyOriginComboBox.Items.Add("Any");
                foreach (var o in origins)
                {
                    OriginFilterComboBox.Items.Add(o);
                    StickyOriginComboBox.Items.Add(o);
                }
                OriginFilterComboBox.SelectedIndex = 0;
                StickyOriginComboBox.SelectedIndex = 0;

                var genres = allApps
                    .Where(a => !string.IsNullOrWhiteSpace(a.Genre))
                    .Select(a => char.ToUpperInvariant(a.Genre[0]) + a.Genre[1..])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                GenreFilterComboBox.Items.Clear();
                StickyGenreComboBox.Items.Clear();
                GenreFilterComboBox.Items.Add("Any");
                StickyGenreComboBox.Items.Add("Any");
                foreach (var g in genres)
                {
                    GenreFilterComboBox.Items.Add(g);
                    StickyGenreComboBox.Items.Add(g);
                }
                GenreFilterComboBox.SelectedIndex = 0;
                StickyGenreComboBox.SelectedIndex = 0;

                var tags = allApps
                    .SelectMany(a => a.Tags)
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                FilterTagComboBox.Items.Clear();
                FilterTagComboBox.Items.Add("Any");
                foreach (var tg in tags)
                    FilterTagComboBox.Items.Add(tg);
                FilterTagComboBox.SelectedIndex = 0;
            }
            finally
            {
                _isSyncingCatalogFilters = false;
            }
        }

        internal void ApplySeeAllPreset(string key)
        {
            _isSyncingCatalogFilters = true;
            try
            {
                int sortIdx = key switch
                {
                    "just_added" => 1,
                    "recently_updated" => 2,
                    "ready" => 1,
                    "trending" => 0,
                    "drop_copy" => 0,
                    _ => 0
                };
                bool easySetup = key is "ready" or "drop_copy";

                if (CatalogSortComboBox != null) CatalogSortComboBox.SelectedIndex = sortIdx;
                if (StickySortComboBox != null) StickySortComboBox.SelectedIndex = sortIdx;
                if (EasySetupFilterToggle != null) EasySetupFilterToggle.IsChecked = easySetup;
                if (StickyEasyToggle != null) StickyEasyToggle.IsChecked = easySetup;
            }
            finally
            {
                _isSyncingCatalogFilters = false;
            }
        }

        internal void ResetForSectionOpen()
        {
            CatalogHeaderTitle.Text = "Catalog";
            _catalogPage = 0;
            CatalogStickyBar.Visibility = Visibility.Collapsed;
            CatalogScrollViewer?.ScrollToTop();
            ApplyFilters();
        }

        internal void ApplyFilters()
        {
            if (_owner == null || !_owner.CatalogLoaded)
                return;

            IEnumerable<RecompApp> query = _owner.AllApps;

            query = (FilterRunsOnComboBox?.SelectedIndex ?? 0) switch
            {
                2 => query.Where(a => a.SupportsLinux),
                3 => query.Where(a => a.SupportsMacOs),
                1 => query.Where(a => a.SupportsWindows),
                _ => query.Where(a => a.SupportsWindows)
            };

            int showIdx = FilterShowComboBox?.SelectedIndex ?? 0;
            if (showIdx == 1 || showIdx == 2)
            {
                var installedIds = RecompService.LoadInstalledRecomps()
                    .Select(x => x.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                query = showIdx == 1
                    ? query.Where(a => installedIds.Contains(a.Id))
                    : query.Where(a => !installedIds.Contains(a.Id));
            }
            else if (showIdx == 3)
            {
                query = query.Where(a => a.IsGreatOnHandhelds);
            }

            string search = CatalogSearchBox?.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(search))
            {
                query = query.Where(a =>
                    a.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    a.Game.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    a.Author.Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            if (OriginFilterComboBox?.SelectedIndex > 0 && OriginFilterComboBox.SelectedItem is string origin)
                query = query.Where(a => string.Equals(a.OriginDisplayName, origin, StringComparison.OrdinalIgnoreCase));

            if (GenreFilterComboBox?.SelectedIndex > 0 && GenreFilterComboBox.SelectedItem is string genre)
                query = query.Where(a => string.Equals(a.Genre, genre, StringComparison.OrdinalIgnoreCase));

            if (FilterTagComboBox?.SelectedIndex > 0 && FilterTagComboBox.SelectedItem is string tag)
                query = query.Where(a => a.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)));

            if (EasySetupFilterToggle?.IsChecked == true || StickyEasyToggle?.IsChecked == true)
                query = query.Where(a => a.IsEasySetup);

            if (HandheldFilterToggle?.IsChecked == true)
                query = query.Where(a => a.IsGreatOnHandhelds);

            if (StickyMultiplayerToggle?.IsChecked == true)
                query = query.Where(a => a.IsMultiplayer);

            if (StickyPlaysGreatToggle?.IsChecked == true)
                query = query.Where(a => a.IsPlaysGreat);

            if (StickyHideEndedToggle?.IsChecked == true)
                query = query.Where(a => !a.IsEnded);

            if (StickyHideAiToggle?.IsChecked == true || RecompService.LoadSettings().HideAiAssisted)
                query = query.Where(a => !a.IsAiAssisted);

            UpdateStickyFilterBadge();

            query = (CatalogSortComboBox?.SelectedIndex ?? 0) switch
            {
                1 => query.OrderByDescending(a => a.AddedAt ?? a.ReleasedAt ?? DateTime.MinValue).ThenByDescending(a => a.Downloads),
                2 => query.OrderByDescending(a => a.WasUpdated).ThenByDescending(a => a.ReleasedAt ?? DateTime.MinValue).ThenByDescending(a => a.Downloads),
                3 => query.OrderByDescending(a => a.Stars).ThenByDescending(a => a.Downloads),
                4 => query.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
                _ => query.OrderByDescending(a => !a.IsComingSoon).ThenByDescending(a => a.Downloads)
            };

            _filteredCatalog = string.IsNullOrWhiteSpace(search)
                ? RecompView.OneEachByTitle(query)
                : query.ToList();
            RenderCatalogPage();
        }

        private void RenderCatalogPage()
        {
            int totalPages = Math.Max(1, (int)Math.Ceiling(_filteredCatalog.Count / (double)CatalogPageSize));
            _catalogPage = Math.Clamp(_catalogPage, 0, totalPages - 1);

            CatalogItemsControl.ItemsSource = _filteredCatalog
                .Skip(_catalogPage * CatalogPageSize)
                .Take(CatalogPageSize)
                .ToList();

            CatalogEmptyText.Visibility = _filteredCatalog.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            CatalogCountText.Text = $"{_filteredCatalog.Count:N0} items";
            CatalogPageLabel.Text = $"Page {_catalogPage + 1} of {totalPages}";
        }

        private void CatalogScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            bool showSticky = e.VerticalOffset >= 150;
            CatalogStickyBar.Visibility = showSticky ? Visibility.Visible : Visibility.Collapsed;
            if (!showSticky && StickyFilterButton != null)
            {
                StickyFilterButton.IsChecked = false;
                StickyFilterDrawer.Visibility = Visibility.Collapsed;
            }
        }

        private async void CatalogSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isSyncingCatalogFilters) return;
            _isSyncingCatalogFilters = true;
            try
            {
                if (CatalogStickySearchBox != null && CatalogStickySearchBox.Text != CatalogSearchBox.Text)
                    CatalogStickySearchBox.Text = CatalogSearchBox.Text;
            }
            finally { _isSyncingCatalogFilters = false; }

            await DebounceCatalogSearchAsync();
        }

        private async void CatalogStickySearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isSyncingCatalogFilters) return;
            _isSyncingCatalogFilters = true;
            try
            {
                if (CatalogSearchBox != null && CatalogSearchBox.Text != CatalogStickySearchBox.Text)
                    CatalogSearchBox.Text = CatalogStickySearchBox.Text;
            }
            finally { _isSyncingCatalogFilters = false; }

            await DebounceCatalogSearchAsync();
        }

        private async Task DebounceCatalogSearchAsync()
        {
            _searchDebounceCts?.Cancel();
            _searchDebounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _searchDebounceCts = cts;
            try
            {
                await Task.Delay(250, cts.Token);
                if (!cts.IsCancellationRequested)
                {
                    _catalogPage = 0;
                    ApplyFilters();
                }
            }
            catch (OperationCanceledException) { }
        }

        private void SyncComboAndApply(ComboBox source, ComboBox target)
        {
            if (!IsLoaded || _isSyncingCatalogFilters) return;
            _isSyncingCatalogFilters = true;
            try
            {
                if (target != null && target.SelectedIndex != source.SelectedIndex)
                    target.SelectedIndex = source.SelectedIndex;
            }
            finally { _isSyncingCatalogFilters = false; }

            _catalogPage = 0;
            ApplyFilters();
        }

        private void CatalogSort_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncComboAndApply(CatalogSortComboBox, StickySortComboBox);
        private void StickySort_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncComboAndApply(StickySortComboBox, CatalogSortComboBox);
        private void CatalogOrigin_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncComboAndApply(OriginFilterComboBox, StickyOriginComboBox);
        private void StickyOrigin_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncComboAndApply(StickyOriginComboBox, OriginFilterComboBox);
        private void CatalogGenre_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncComboAndApply(GenreFilterComboBox, StickyGenreComboBox);
        private void StickyGenre_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncComboAndApply(StickyGenreComboBox, GenreFilterComboBox);

        private void PopoverFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _isSyncingCatalogFilters) return;
            _catalogPage = 0;
            ApplyFilters();
        }

        private void ExtraFilterToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _isSyncingCatalogFilters) return;
            _isSyncingCatalogFilters = true;
            try
            {
                if (StickyEasyToggle != null) StickyEasyToggle.IsChecked = EasySetupFilterToggle?.IsChecked;
            }
            finally { _isSyncingCatalogFilters = false; }

            _catalogPage = 0;
            ApplyFilters();
        }

        private void StickyExtraToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _isSyncingCatalogFilters) return;
            _isSyncingCatalogFilters = true;
            try
            {
                if (EasySetupFilterToggle != null) EasySetupFilterToggle.IsChecked = StickyEasyToggle?.IsChecked;
            }
            finally { _isSyncingCatalogFilters = false; }

            _catalogPage = 0;
            ApplyFilters();
        }

        private void StickyFilterButton_Toggled(object sender, RoutedEventArgs e)
        {
            if (StickyFilterDrawer != null)
                StickyFilterDrawer.Visibility = StickyFilterButton?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateStickyFilterBadge()
        {
            if (StickyFilterCountBadge == null || StickyFilterCountText == null)
                return;

            int activeExtras =
                ((FilterShowComboBox?.SelectedIndex ?? 0) > 0 ? 1 : 0) +
                ((FilterRunsOnComboBox?.SelectedIndex ?? 0) > 0 ? 1 : 0) +
                ((FilterTagComboBox?.SelectedIndex ?? 0) > 0 ? 1 : 0) +
                (StickyEasyToggle?.IsChecked == true ? 1 : 0) +
                (HandheldFilterToggle?.IsChecked == true ? 1 : 0) +
                (StickyMultiplayerToggle?.IsChecked == true ? 1 : 0) +
                (StickyPlaysGreatToggle?.IsChecked == true ? 1 : 0) +
                (StickyHideEndedToggle?.IsChecked == true ? 1 : 0) +
                (StickyHideAiToggle?.IsChecked == true ? 1 : 0);

            StickyFilterCountBadge.Visibility = activeExtras > 0 ? Visibility.Visible : Visibility.Collapsed;
            StickyFilterCountText.Text = activeExtras.ToString();
        }

        private async void RefreshCatalog_Click(object sender, RoutedEventArgs e)
        {
            if (_owner != null)
                await _owner.LoadCatalogAsync(forceRefresh: true);
        }

        private void CatalogPrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (_catalogPage > 0)
            {
                _catalogPage--;
                RenderCatalogPage();
                CatalogScrollViewer.ScrollToTop();
            }
        }

        private void CatalogNextPage_Click(object sender, RoutedEventArgs e)
        {
            int totalPages = Math.Max(1, (int)Math.Ceiling(_filteredCatalog.Count / (double)CatalogPageSize));
            if (_catalogPage < totalPages - 1)
            {
                _catalogPage++;
                RenderCatalogPage();
                CatalogScrollViewer.ScrollToTop();
            }
        }
    }
}
