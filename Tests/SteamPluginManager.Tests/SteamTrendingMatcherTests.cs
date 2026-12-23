using SteamPluginManager.Services.API;

namespace SteamPluginManager.Tests;

public class SteamTrendingMatcherTests
{
    private sealed record TestGame(int? AppId, string Name, long Downloads);

    [Fact]
    public void ParseSteamFeaturedCategoriesJson_ExtractsTopSellersNewReleasesAndSpecials()
    {
        const string json = """
        {
          "top_sellers": {
            "items": [
              { "id": 1091500, "name": "Cyberpunk 2077" },
              { "id": 1091500, "name": "Cyberpunk 2077 Duplicate" },
              { "id": 2358720, "name": "Black Myth: Wukong" }
            ]
          },
          "new_releases": {
            "items": [
              { "id": 1903340, "name": "Clair Obscur" }
            ]
          },
          "specials": {
            "items": [
              { "id": 0, "name": "Invalid" },
              { "id": 1245620, "name": "Elden Ring" }
            ]
          }
        }
        """;

        var signals = SteamTrendingMatcher.ParseSteamFeaturedCategoriesJson(json);

        Assert.Equal(4, signals.Count);
        Assert.Contains(signals, s => s.AppId == 1091500 && s.SourceKind == SteamTrendingMatcher.SourceTopSeller && s.Rank == 1);
        Assert.Contains(signals, s => s.AppId == 2358720 && s.SourceKind == SteamTrendingMatcher.SourceTopSeller && s.Rank == 2);
        Assert.Contains(signals, s => s.AppId == 1903340 && s.SourceKind == SteamTrendingMatcher.SourceNewRelease && s.Rank == 1);
        Assert.Contains(signals, s => s.AppId == 1245620 && s.SourceKind == SteamTrendingMatcher.SourceSpecial && s.Rank == 1);
    }

    [Fact]
    public void ParseSteamChartsRanksJson_ReadsRankConcurrentAndPeak()
    {
        const string json = """
        {
          "response": {
            "ranks": [
              { "rank": 1, "appid": 730, "concurrent_in_game": 1048456, "peak_in_game": 1150279 },
              { "rank": 4, "appid": 2694490, "concurrent_in_game": 547440, "peak_in_game": 589935 }
            ]
          }
        }
        """;

        var signals = SteamTrendingMatcher.ParseSteamChartsRanksJson(json, SteamTrendingMatcher.SourceConcurrent);

        Assert.Equal(2, signals.Count);
        Assert.Equal(730, signals[0].AppId);
        Assert.Equal(1, signals[0].Rank);
        Assert.Equal(1048456, signals[0].ConcurrentPlayers);
        Assert.Equal(1150279, signals[0].PeakPlayers);
        Assert.Equal(2694490, signals[1].AppId);
        Assert.Equal(4, signals[1].Rank);
    }

    [Fact]
    public void ParseSteamSpyTop100Json_PreservesOrderAndCcu()
    {
        const string json = """
        {
          "1623730": { "appid": 1623730, "name": "Palworld", "ccu": 42510 },
          "bad_key": { "name": "Skip" },
          "2358720": { "appid": 2358720, "name": "Black Myth: Wukong", "ccu": 81200 }
        }
        """;

        var signals = SteamTrendingMatcher.ParseSteamSpyTop100Json(json);

        Assert.Equal(2, signals.Count);
        Assert.Equal(new SteamTrendingSignal(1623730, SteamTrendingMatcher.SourceSteamSpy2Weeks, 1, 42510), signals[0]);
        Assert.Equal(new SteamTrendingSignal(2358720, SteamTrendingMatcher.SourceSteamSpy2Weeks, 2, 81200), signals[1]);
    }

    [Fact]
    public void MergeAndRank_PrioritizesMultiSourceConsensusAndFormatsHonestBadges()
    {
        var signals = new[]
        {
            new SteamTrendingSignal(999, SteamTrendingMatcher.SourceSteamSpy2Weeks, 40, 0),
            new SteamTrendingSignal(1091500, SteamTrendingMatcher.SourceTopSeller, 2),
            new SteamTrendingSignal(1091500, SteamTrendingMatcher.SourceConcurrent, 15, ConcurrentPlayers: 42500, PeakPlayers: 55000),
            new SteamTrendingSignal(1903340, SteamTrendingMatcher.SourceNewRelease, 1)
        };

        var ranked = SteamTrendingMatcher.MergeAndRank(signals);

        Assert.Equal(3, ranked.Count);
        Assert.Equal(1091500, ranked[0].AppId);
        Assert.Equal(2, ranked[0].SourceCount);
        Assert.Equal("42.5K Playing", ranked[0].BadgeText);

        var newReleaseEntry = ranked.Single(r => r.AppId == 1903340);
        Assert.Equal("New on Steam", newReleaseEntry.BadgeText);

        var spyOnlyEntry = ranked.Single(r => r.AppId == 999);
        Assert.Equal("Trending on Steam", spyOnlyEntry.BadgeText);
    }

    [Fact]
    public void SelectTrendingMatches_IntersectsWithAvailableCatalogAndFallsBackCleanly()
    {
        var catalog = new[]
        {
            new TestGame(100, "Old Classic", 9000),
            new TestGame(200, "Available Indie Hit", 50),
            new TestGame(300, "Available AAA", 1200),
            new TestGame(null, "No AppId Entry", 4000)
        };

        var trending = new[]
        {
            new SteamTrendingEntry(730, 1800, SteamTrendingMatcher.SourceTopSeller, 1, 900000, 1000000, 2, "900K Playing"), // NOT in catalog
            new SteamTrendingEntry(200, 1200, SteamTrendingMatcher.SourceTopSeller, 2, 0, 0, 1, "Steam Top Seller"),
            new SteamTrendingEntry(300, 900, SteamTrendingMatcher.SourceConcurrent, 5, 18200, 20000, 1, "18.2K Playing")
        };

        var picked = SteamTrendingMatcher.SelectTrendingMatches(
            catalog,
            g => g.AppId,
            trending,
            maxCount: 3,
            fallbackOrder: items => items.OrderByDescending(g => g.Downloads));

        Assert.Equal(3, picked.Count);
        Assert.Equal(200, picked[0].Item.AppId);
        Assert.Equal("Steam Top Seller", picked[0].Trending?.BadgeText);
        Assert.Equal(300, picked[1].Item.AppId);
        Assert.Equal("18.2K Playing", picked[1].Trending?.BadgeText);
        // Remaining slot filled cleanly from fallback (AppId 100 with highest Downloads)
        Assert.Equal(100, picked[2].Item.AppId);
        Assert.Null(picked[2].Trending);
        Assert.DoesNotContain(picked, p => p.Item.AppId == 730);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{broken json")]
    [InlineData("[]")]
    public void Parsers_HandleMalformedOrEmptyJsonGracefully(string? badJson)
    {
        Assert.Empty(SteamTrendingMatcher.ParseSteamFeaturedCategoriesJson(badJson));
        Assert.Empty(SteamTrendingMatcher.ParseSteamChartsRanksJson(badJson, SteamTrendingMatcher.SourceConcurrent));
        Assert.Empty(SteamTrendingMatcher.ParseSteamSpyTop100Json(badJson));
    }
}
