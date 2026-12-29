using SteamPluginManager.Services.Parsing;
using Xunit;

namespace SteamPluginManager.Tests
{
    public class LuaManifestParserTests
    {
        [Fact]
        public void ExtractDlcEntries_WithHeaders_ExcludesBaseAppIdAndTrimsNames()
        {
            const string lua = """
                addappid(1091500)
                addappid(1091501, 1, "deadbeef")
                setManifestid(1091501, "1234567890", 0)
                -- DLCS WITHOUT DEDICATED DEPOTS
                addappid(1495710) -- "Cyberpunk 2077: Phantom Liberty"
                addappid(1495720) -- (Bonus Soundtrack)
                -- DLCS WITH DEDICATED DEPOTS
                addappid(1091500) -- base game accidentally listed
                addappid(2138330, 1, "cafebabe") -- Expansion Depot
                """;

            var result = LuaManifestParser.ExtractDlcEntries(lua, excludeBaseAppId: 1091500);

            Assert.Equal(3, result.Count);
            Assert.Contains(result, d => d.AppId == 1495710 && d.Name == "Cyberpunk 2077: Phantom Liberty");
            Assert.Contains(result, d => d.AppId == 1495720 && d.Name == "Bonus Soundtrack");
            Assert.Contains(result, d => d.AppId == 2138330 && d.Name == "Expansion Depot");
            Assert.DoesNotContain(result, d => d.AppId == 1091500);
            Assert.DoesNotContain(result, d => d.AppId == 1091501);
        }

        [Fact]
        public void ExtractDlcEntries_Headerless_FiltersBaseAppIdAndBaseManifestDepots()
        {
            const string lua = """
                addappid(2050650)
                addappid(2050651, 1, "key111")
                addappid(2050652, 1, "key222")
                setManifestid(2050651, "99887766", 0)
                setManifestid(2050652, "55443322", 0)
                addappid(2109300) -- Separate Ways
                addappid(2109301) -- Extra DLC Map Pack
                addappid(2109301)
                """;

            var result = LuaManifestParser.ExtractDlcEntries(lua, excludeBaseAppId: 2050650);

            Assert.Equal(2, result.Count);
            Assert.DoesNotContain(result, d => d.AppId == 2050650);
            Assert.DoesNotContain(result, d => d.AppId == 2050651);
            Assert.DoesNotContain(result, d => d.AppId == 2050652);
            Assert.Contains(result, d => d.AppId == 2109300 && d.Name == "Separate Ways");
            Assert.Contains(result, d => d.AppId == 2109301 && d.Name == "Extra DLC Map Pack");
        }

        [Fact]
        public void ExtractDlcEntries_EmptyOrCommentsOnly_ReturnsEmpty()
        {
            Assert.Empty(LuaManifestParser.ExtractDlcEntries(""));
            Assert.Empty(LuaManifestParser.ExtractDlcEntries("-- generated lua\n-- base metadata only\nsetManifestid(12345, \"abcdef\", 0)"));
        }

        [Fact]
        public void ExtractDlcEntries_FiltersBaseGameEmptyDepotVcRedistAndLanguagePacks()
        {
            const string lua = """
                addappid(1245620) -- ELDEN RING
                addappid(1245621, 1, "aaa") -- ELDEN RING Base Game
                addappid(1245622, 1, "bbb") -- Empty Depot
                addappid(1245623, 1, "ccc") -- Unused Depot
                addappid(228988, 1, "ddd") -- VC 2019 Redist
                addappid(228990, 1, "eee") -- DirectX Redist
                addappid(1245624, 1, "fff") -- Steamworks Common Redistributables
                addappid(1245625, 1, "ggg") -- Japanese Language Pack
                addappid(1245626, 1, "hhh") -- English
                addappid(1245627, 1, "iii") -- Audio - French
                addappid(1245628, 1, "jjj") -- DLC 1245628
                addappid(2778580) -- ELDEN RING Shadow of the Erdtree
                addappid(2778590) -- Shadow of the Erdtree Digital Artbook & Original Soundtrack
                addappid(2778591) -- Japanese Samurai Armor Pack
                """;

            var result = LuaManifestParser.ExtractDlcEntries(lua, excludeBaseAppId: 1245620, baseGameName: "ELDEN RING");

            Assert.Equal(4, result.Count);
            Assert.Contains(result, d => d.AppId == 2778580 && d.Name == "ELDEN RING Shadow of the Erdtree");
            Assert.Contains(result, d => d.AppId == 2778590 && d.Name == "Shadow of the Erdtree Digital Artbook & Original Soundtrack");
            Assert.Contains(result, d => d.AppId == 2778591 && d.Name == "Japanese Samurai Armor Pack");
            Assert.Contains(result, d => d.AppId == 1245628 && string.IsNullOrEmpty(d.Name));
            Assert.DoesNotContain(result, d => d.AppId == 1245620);
            Assert.DoesNotContain(result, d => d.AppId == 1245621);
            Assert.DoesNotContain(result, d => d.AppId == 1245622);
            Assert.DoesNotContain(result, d => d.AppId == 1245623);
            Assert.DoesNotContain(result, d => d.AppId == 228988);
            Assert.DoesNotContain(result, d => d.AppId == 228990);
            Assert.DoesNotContain(result, d => d.AppId == 1245624);
            Assert.DoesNotContain(result, d => d.AppId == 1245625);
            Assert.DoesNotContain(result, d => d.AppId == 1245626);
            Assert.DoesNotContain(result, d => d.AppId == 1245627);
        }

        [Fact]
        public void IsPlaceholderDlcName_DetectsUnnamedPlaceholders()
        {
            Assert.True(LuaManifestParser.IsPlaceholderDlcName(12345, ""));
            Assert.True(LuaManifestParser.IsPlaceholderDlcName(12345, "   "));
            Assert.True(LuaManifestParser.IsPlaceholderDlcName(12345, "DLC 12345"));
            Assert.True(LuaManifestParser.IsPlaceholderDlcName(12345, "Depot 12345"));
            Assert.True(LuaManifestParser.IsPlaceholderDlcName(12345, "AppID 12345"));
            Assert.True(LuaManifestParser.IsPlaceholderDlcName(12345, "12345"));
            Assert.False(LuaManifestParser.IsPlaceholderDlcName(12345, "Phantom Liberty"));
        }

        [Fact]
        public void IsNonDlcEntry_FiltersActivationEmptyDepotsAndSteamLanguageTokens_AllowsNonActivationKeys()
        {
            Assert.True(LuaManifestParser.IsNonDlcEntry(208492, "Assassin’s Creed® III – The Hidden Secrets Pack Activation Key"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(3159340, "Assassins Creed Shadows - Ubisoft Activation"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(3362520, "Assassins Creed Shadows - Standard Edition - JP (Ubisoft Activation)"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(3362560, "Assassins Creed Shadows - Claws of Awaji - DLC - (Ubisoft Activation)"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(3362610, "Assassins Creed Shadows - Standard Edition - WW Prepurchase - Ubisoft Activation"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(208494, "Koreana (windows)"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(227128, "Brazilian (windows)"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(3159332, "Depot 3159332 (empty depot)"));
            Assert.True(LuaManifestParser.IsNonDlcEntry(3159339, "Assassins Creed Shadows - Claws of Awaji - Depot 3159339"));

            // Non-activation keys and real DLCs must stay visible
            Assert.False(LuaManifestParser.IsNonDlcEntry(208483, "Assassin's Creed III - Standard Edition Pre-Order Key"));
            Assert.False(LuaManifestParser.IsNonDlcEntry(208484, "Assassin's Creed III - Standard Edition Key"));
            Assert.False(LuaManifestParser.IsNonDlcEntry(208485, "Assassin's Creed III - Deluxe Edition Key"));
            Assert.False(LuaManifestParser.IsNonDlcEntry(208487, "Assassin's Creed III - Season Pass Key"));
            Assert.False(LuaManifestParser.IsNonDlcEntry(208488, "Assassin's Creed III - Benedict Arnold DLC Key"));
            Assert.False(LuaManifestParser.IsNonDlcEntry(3362550, "Assassin's Creed Shadows - Claws of Awaji"));
            Assert.False(LuaManifestParser.IsNonDlcEntry(3362570, "Assassins Creed Shadows - Premium Starter Pack"));
        }

        [Fact]
        public void ExtractManifestRefs_HandlesFormatsDeduplicatesAndSkipsComments()
        {
            const string lua = """
                addappid(1091500)
                setManifestid(1091501,"1111111111")
                setManifestid(1091502, "2222222222", 0)
                setManifestid(1091503, '3333333333', 0)
                setManifestid(1091501, "1111111111", 0)
                -- setManifestid(1091504, "4444444444", 0)
                """;

            var refs = LuaManifestParser.ExtractManifestRefs(lua);

            Assert.Equal(3, refs.Count);
            Assert.Equal(new LuaManifestParser.ManifestRef("1091501", "1111111111"), refs[0]);
            Assert.Equal(new LuaManifestParser.ManifestRef("1091502", "2222222222"), refs[1]);
            Assert.Equal(new LuaManifestParser.ManifestRef("1091503", "3333333333"), refs[2]);
        }

        [Fact]
        public void StripSetManifestIdLines_RemovesOnlySetManifestIdStatements()
        {
            const string lua = "addappid(553850)\r\nsetManifestid(228984,\"111\")\r\n  SetManifestId(553851, '222', 0)\r\n-- setManifestid(999,\"keep-comment\")\r\naddappid(553851,0,\"key\")\r\n-- footer";

            string stripped = LuaManifestParser.StripSetManifestIdLines(lua);

            Assert.Equal("addappid(553850)\r\n-- setManifestid(999,\"keep-comment\")\r\naddappid(553851,0,\"key\")\r\n-- footer", stripped);
            Assert.Equal(string.Empty, LuaManifestParser.StripSetManifestIdLines(string.Empty));
        }
    }
}
