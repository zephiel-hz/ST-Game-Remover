using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompHomeView : ScrollViewer
    {
        private const int ShelfPageSize = 6;

        private sealed class ShelfBucket
        {
            public List<RecompApp> Apps { get; set; } = new();
            public int Page { get; set; }
            public ItemsControl Control { get; }
            public TextBlock PageText { get; }

            public ShelfBucket(ItemsControl control, TextBlock pageText)
            {
                Control = control;
                PageText = pageText;
            }
        }

        private static readonly HashSet<string> RomConsoleOrigins = new(StringComparer.OrdinalIgnoreCase)
        {
            "n64", "gc", "wii", "wiiu", "ps1", "ps2", "psp", "ds", "snes", "gba", "gb", "gbc", "nes", "genesis", "xbox", "x360"
        };

        private RecompView? _owner;
        private List<RecompApp> _featuredHeroes = new();
        private readonly Dictionary<string, ShelfBucket> _shelves = new(StringComparer.OrdinalIgnoreCase);
        private int _heroIndex;
        private readonly DispatcherTimer _heroAutoTimer = new() { Interval = TimeSpan.FromSeconds(5.5) };

        public RecompHomeView()
        {
            InitializeComponent();
            _shelves["jump"] = new ShelfBucket(JumpBackInItemsControl, JumpBackInPageText);
            _shelves["just_added"] = new ShelfBucket(JustAddedItemsControl, JustAddedPageText);
            _shelves["recently_updated"] = new ShelfBucket(RecentlyUpdatedItemsControl, RecentlyUpdatedPageText);
            _shelves["ready"] = new ShelfBucket(ReadyToPlayItemsControl, ReadyToPlayPageText);
            _shelves["trending"] = new ShelfBucket(TrendingItemsControl, TrendingPageText);
            _shelves["drop_copy"] = new ShelfBucket(DropInCopyItemsControl, DropInCopyPageText);

            _heroAutoTimer.Tick += HeroAutoTimer_Tick;
            Unloaded += (_, _) => _heroAutoTimer.Stop();
        }

        internal void Bind(RecompView owner) => _owner = owner;

        internal void ApplyHeroVisibility(bool showHero)
        {
            if (HomeHeroBanner != null)
                HomeHeroBanner.Visibility = showHero ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void SyncHeroTimer(bool isHomeVisible)
        {
            bool shouldRun = isHomeVisible &&
                             _featuredHeroes.Count > 1 &&
                             HomeHeroBanner.Visibility == Visibility.Visible;
            if (shouldRun)
            {
                if (!_heroAutoTimer.IsEnabled)
                    _heroAutoTimer.Start();
            }
            else
            {
                _heroAutoTimer.Stop();
            }
        }

        internal void BuildShelves()
        {
            if (_owner == null)
                return;

            var settings = RecompService.LoadSettings();
            ApplyHeroVisibility(settings.ShowFeaturedHero);

            var released = _owner.AllApps
                .Where(a => !a.IsComingSoon &&
                            !string.IsNullOrWhiteSpace(a.CoverUrl) &&
                            a.SupportsWindows &&
                            (!settings.HideAiAssisted || !a.IsAiAssisted))
                .ToList();

            _featuredHeroes = released
                .Where(a => a.WindowsBannerOrder >= 0)
                .OrderBy(a => a.WindowsBannerOrder)
                .ToList();
            if (_featuredHeroes.Count == 0)
            {
                _featuredHeroes = released
                    .Where(a => !string.IsNullOrWhiteSpace(a.HeroUrl))
                    .OrderByDescending(a => a.Downloads)
                    .Take(6)
                    .ToList();
            }
            if (_featuredHeroes.Count == 0)
                _featuredHeroes = released.Take(6).ToList();

            var installedIds = RecompService.LoadInstalledRecomps()
                .Select(x => x.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var installedApps = released.Where(a => installedIds.Contains(a.Id)).ToList();
            JumpBackInSection.Visibility = installedApps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _shelves["jump"].Apps = installedApps;

            _shelves["just_added"].Apps = RecompView.OneEachByTitle(released
                .OrderByDescending(a => a.AddedAt ?? a.ReleasedAt ?? DateTime.MinValue)
                .ThenByDescending(a => a.Downloads))
                .Take(24)
                .ToList();

            _shelves["recently_updated"].Apps = RecompView.OneEachByTitle(released
                .Where(a => a.WasUpdated)
                .OrderByDescending(a => a.ReleasedAt ?? DateTime.MinValue)
                .ThenByDescending(a => a.Downloads))
                .Take(24)
                .Select(a => a.WithSubtitle($"Updated {RecompView.FormatRelativeAge(a.ReleasedAt)}"))
                .ToList();

            _shelves["ready"].Apps = RecompView.OneEachByTitle(released
                .Where(a => a.IsEasySetup)
                .OrderByDescending(a => a.AddedAt ?? a.ReleasedAt ?? DateTime.MinValue)
                .ThenByDescending(a => a.Downloads))
                .Take(24)
                .ToList();

            var byId = released.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
            var trendingApps = new List<RecompApp>();
            foreach (var tr in _owner.TrendingEntries)
            {
                if (byId.TryGetValue(tr.Id, out var matched))
                    trendingApps.Add(matched.WithTrending(tr));
                if (trendingApps.Count >= 24)
                    break;
            }
            if (trendingApps.Count == 0)
            {
                trendingApps = released
                    .OrderByDescending(a => a.Players)
                    .ThenByDescending(a => a.Downloads)
                    .Take(24)
                    .Select((a, idx) => a.WithTrending(new RecompTrendingEntry { Id = a.Id, Rank = idx + 1, Move = "same" }))
                    .ToList();
            }
            _shelves["trending"].Apps = trendingApps;

            _shelves["drop_copy"].Apps = RecompView.OneEachByTitle(released
                .Where(a => !a.IsEasySetup && RomConsoleOrigins.Contains(a.Origin))
                .OrderByDescending(a => a.Downloads)
                .ThenByDescending(a => a.Stars))
                .Take(24)
                .ToList();

            if (_shelves["drop_copy"].Apps.Count == 0)
            {
                _shelves["drop_copy"].Apps = RecompView.OneEachByTitle(released
                    .Where(a => RomConsoleOrigins.Contains(a.Origin))
                    .OrderByDescending(a => a.Downloads))
                    .Take(24)
                    .ToList();
            }

            _heroIndex = 0;
            RenderHero();
            foreach (var key in _shelves.Keys)
            {
                _shelves[key].Page = 0;
                RenderShelf(key);
            }
        }

        private void HeroAutoTimer_Tick(object? sender, EventArgs e)
        {
            if (_featuredHeroes.Count <= 1 ||
                Visibility != Visibility.Visible ||
                HomeHeroBanner.Visibility != Visibility.Visible ||
                HomeHeroBanner.IsMouseOver)
            {
                return;
            }

            _heroIndex = (_heroIndex + 1) % _featuredHeroes.Count;
            RenderHero(direction: 1);
        }

        private void RenderHero(int direction = 0)
        {
            if (_featuredHeroes.Count == 0)
                return;

            var hero = _featuredHeroes[_heroIndex % _featuredHeroes.Count];
            HeroTagText.Text = $"TRENDING · {hero.OriginDisplayName.ToUpperInvariant()}";
            HeroTitleText.Text = hero.Name;
            HeroBasedOnText.Text = $"Based on {hero.Game} · {hero.OriginDisplayName}";
            HeroBlurbText.Text = hero.Blurb;

            bool isInstalled = RecompService.LoadInstalledRecomps().Any(i => string.Equals(i.Id, hero.Id, StringComparison.OrdinalIgnoreCase));
            HeroPrimaryActionBtn.Content = isInstalled ? "Play" : "Install";
            RecompView.UpdateLibraryToggleButton(HeroSaveLibraryBtn, hero, compact: true);

            HeroBackgroundImage.Source = !string.IsNullOrWhiteSpace(hero.HeroUrl)
                ? new BitmapImage(new Uri(hero.HeroUrl, UriKind.Absolute))
                : (!string.IsNullOrWhiteSpace(hero.CoverUrl) ? new BitmapImage(new Uri(hero.CoverUrl, UriKind.Absolute)) : null);
            HeroPortraitImage.Source = !string.IsNullOrWhiteSpace(hero.CoverUrl)
                ? new BitmapImage(new Uri(hero.CoverUrl, UriKind.Absolute))
                : null;

            if (!string.IsNullOrWhiteSpace(hero.LogoUrl))
            {
                HeroLogoImage.Source = new BitmapImage(new Uri(hero.LogoUrl, UriKind.Absolute));
                HeroLogoImage.Visibility = Visibility.Visible;
                HeroTitleText.Visibility = Visibility.Collapsed;
            }
            else
            {
                HeroLogoImage.Source = null;
                HeroLogoImage.Visibility = Visibility.Collapsed;
                HeroTitleText.Visibility = Visibility.Visible;
            }

            HeroDotsPanel.Children.Clear();
            for (int i = 0; i < _featuredHeroes.Count; i++)
            {
                int slideIdx = i;
                var dot = new Border
                {
                    Width = i == _heroIndex ? 44 : 26,
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(0, 0, 6, 0),
                    Cursor = Cursors.Hand,
                    Background = i == _heroIndex
                        ? Brushes.White
                        : new SolidColorBrush(Color.FromArgb(66, 244, 248, 252))
                };
                dot.MouseLeftButtonUp += (_, _) =>
                {
                    if (slideIdx == _heroIndex) return;
                    int dir = slideIdx > _heroIndex ? 1 : -1;
                    _heroIndex = slideIdx;
                    RenderHero(dir);
                    _heroAutoTimer.Stop();
                    _heroAutoTimer.Start();
                };
                HeroDotsPanel.Children.Add(dot);
            }

            if (direction != 0)
            {
                RecompView.AnimateHorizontalSlide(HeroSlideContent, direction, 48, 280);
                HeroBackgroundImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(320))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }

        private void RenderShelf(string key, int direction = 0)
        {
            if (!_shelves.TryGetValue(key, out var shelf))
                return;

            int totalPages = Math.Max(1, (int)Math.Ceiling(shelf.Apps.Count / (double)ShelfPageSize));
            shelf.Page = Math.Clamp(shelf.Page, 0, totalPages - 1);

            var items = shelf.Apps.Skip(shelf.Page * ShelfPageSize).Take(ShelfPageSize).ToList();
            shelf.Control.ItemsSource = items;
            shelf.PageText.Text = $"{shelf.Page + 1} of {totalPages}";

            if (direction != 0)
                RecompView.AnimateHorizontalSlide(shelf.Control, direction, 84, 260);
        }

        private void HeroPrev_Click(object sender, RoutedEventArgs e)
        {
            if (_featuredHeroes.Count == 0) return;
            _heroIndex = (_heroIndex - 1 + _featuredHeroes.Count) % _featuredHeroes.Count;
            RenderHero(direction: -1);
            _heroAutoTimer.Stop();
            _heroAutoTimer.Start();
        }

        private void HeroNext_Click(object sender, RoutedEventArgs e)
        {
            if (_featuredHeroes.Count == 0) return;
            _heroIndex = (_heroIndex + 1) % _featuredHeroes.Count;
            RenderHero(direction: 1);
            _heroAutoTimer.Stop();
            _heroAutoTimer.Start();
        }

        private async void HeroDetailsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_owner != null && _featuredHeroes.Count > 0)
                await _owner.OpenDetailAsync(_featuredHeroes[_heroIndex % _featuredHeroes.Count]);
        }

        private void HeroPortrait_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => HeroDetailsBtn_Click(sender, e);

        private async void HeroPrimaryActionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || _featuredHeroes.Count == 0)
                return;

            var hero = _featuredHeroes[_heroIndex % _featuredHeroes.Count];
            var installed = RecompService.LoadInstalledRecomps().FirstOrDefault(i => string.Equals(i.Id, hero.Id, StringComparison.OrdinalIgnoreCase));
            if (installed != null)
            {
                _owner.LaunchRecompAndRefresh(installed);
                return;
            }

            await _owner.OpenDetailAsync(hero);
        }

        private void HeroSaveLibraryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null || _featuredHeroes.Count == 0)
                return;

            var hero = _featuredHeroes[_heroIndex % _featuredHeroes.Count];
            _owner.ToggleSavedInLibrary(hero);
            RecompView.UpdateLibraryToggleButton(HeroSaveLibraryBtn, hero, compact: true);
        }

        private void ShelfPrev_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string key } && _shelves.TryGetValue(key, out var shelf) && shelf.Page > 0)
            {
                shelf.Page--;
                RenderShelf(key, direction: -1);
            }
        }

        private void ShelfNext_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string key } && _shelves.TryGetValue(key, out var shelf))
            {
                int totalPages = Math.Max(1, (int)Math.Ceiling(shelf.Apps.Count / (double)ShelfPageSize));
                if (shelf.Page < totalPages - 1)
                {
                    shelf.Page++;
                    RenderShelf(key, direction: 1);
                }
            }
        }

        private void SeeAllShelf_Click(object sender, RoutedEventArgs e)
        {
            if (_owner == null)
                return;

            string targetSection = "discover";
            if (sender is Button { Tag: string key })
            {
                if (key == "library")
                    targetSection = "library";
                else
                    _owner.ApplyCatalogPreset(key);
            }
            _owner.NavigateSection(targetSection);
        }

        private void AddRomFolder_Click(object sender, RoutedEventArgs e) => _owner?.AddRomFolder();
    }
}
