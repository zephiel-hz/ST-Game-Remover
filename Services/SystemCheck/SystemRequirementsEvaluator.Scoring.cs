using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SteamPluginManager.Services.SystemCheck
{
    public static partial class SystemRequirementsEvaluator
    {
        // ponytail: Heuristic cross-brand score tables covering 2010-2026 mainstream x86 CPUs/GPUs (~100 = GTX 1060 / i5-8400 baseline). Upgrade path: sync a lightweight PassMark JSON index if exact scores are needed for future/niche SKUs.

        private static readonly Dictionary<int, double> NvidiaExactScores = new()
        {
            { 460, 26 }, { 470, 32 }, { 480, 40 },
            { 550, 22 }, { 560, 32 }, { 570, 42 }, { 580, 48 },
            { 640, 18 }, { 650, 26 }, { 660, 45 }, { 670, 58 }, { 680, 64 }, { 690, 82 },
            { 710, 8 }, { 730, 14 }, { 740, 22 }, { 750, 38 }, { 760, 56 }, { 770, 66 }, { 780, 78 },
            { 940, 20 }, { 950, 48 }, { 960, 62 }, { 970, 92 }, { 980, 112 },
            { 1030, 28 }, { 1050, 54 }, { 1060, 100 }, { 1070, 142 }, { 1080, 175 },
            { 1630, 52 }, { 1650, 82 }, { 1660, 128 },
            { 2050, 105 }, { 2060, 155 }, { 2070, 185 }, { 2080, 215 },
            { 3050, 138 }, { 3060, 190 }, { 3070, 265 }, { 3080, 340 }, { 3090, 390 },
            { 4050, 165 }, { 4060, 225 }, { 4070, 330 }, { 4080, 430 }, { 4090, 540 },
            { 5050, 190 }, { 5060, 265 }, { 5070, 385 }, { 5080, 495 }, { 5090, 650 },
        };

        private static readonly Dictionary<int, double> AmdRxScores = new()
        {
            { 460, 44 }, { 470, 82 }, { 480, 96 },
            { 540, 26 }, { 550, 42 }, { 560, 48 }, { 570, 88 }, { 580, 102 }, { 590, 114 },
            { 5300, 92 }, { 5500, 105 }, { 5600, 145 }, { 5700, 178 },
            { 6400, 74 }, { 6500, 95 }, { 6600, 162 }, { 6700, 222 }, { 6800, 285 }, { 6900, 345 }, { 6950, 370 },
            { 7600, 200 }, { 7700, 275 }, { 7800, 325 }, { 7900, 430 },
            { 9060, 250 }, { 9070, 395 },
        };

        private static readonly Dictionary<int, double> IntelArcAScores = new()
        {
            { 310, 62 }, { 350, 68 }, { 370, 82 }, { 380, 92 },
            { 530, 130 }, { 570, 175 }, { 580, 195 },
            { 730, 145 }, { 750, 190 }, { 770, 212 },
        };

        public static double EstimateGpuScore(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return 0;

            string s = text.Trim().ToLowerInvariant();
            double mobileMult = (s.Contains("laptop") || s.Contains("mobile") || s.Contains("max-q")) ? 0.78 : 1.0;

            var nvMatch = Regex.Match(s, @"(?:rtx|gtx|gt)\s*(\d{3,4})\s*(ti|super|xt)?", RegexOptions.IgnoreCase);
            if (nvMatch.Success && int.TryParse(nvMatch.Groups[1].Value, out int nvModel))
            {
                double baseScore = LookupNvidiaScore(nvModel);
                if (baseScore > 0)
                {
                    string mod = nvMatch.Groups[2].Value.ToLowerInvariant();
                    if (mod == "ti") baseScore *= 1.16;
                    else if (mod == "super") baseScore *= 1.12;
                    return baseScore * mobileMult;
                }
            }

            var mxMatch = Regex.Match(s, @"\bmx\s*(\d{3})\b", RegexOptions.IgnoreCase);
            if (mxMatch.Success && int.TryParse(mxMatch.Groups[1].Value, out int mx))
                return mx switch { >= 550 => 52, >= 450 => 44, >= 350 => 34, >= 250 => 28, _ => 24 };

            if (s.Contains("titan rtx")) return 255 * mobileMult;
            if (s.Contains("titan xp") || s.Contains("titan x")) return 175 * mobileMult;

            var rxMatch = Regex.Match(s, @"\brx\s*(\d{3,4})\s*(xtx|xt|gre|xl|m)?", RegexOptions.IgnoreCase);
            if (rxMatch.Success && int.TryParse(rxMatch.Groups[1].Value, out int rxModel))
            {
                double baseScore = LookupAmdRxScore(rxModel);
                if (baseScore > 0)
                {
                    string mod = rxMatch.Groups[2].Value.ToLowerInvariant();
                    if (mod == "xtx") baseScore *= 1.18;
                    else if (mod == "xt") baseScore *= 1.13;
                    else if (mod == "gre") baseScore *= 1.09;
                    else if (mod == "m") baseScore *= 0.80;
                    return baseScore * mobileMult;
                }
            }

            var vegaMatch = Regex.Match(s, @"\bvega\s*(64|56|11|10|9|8|7|6|3)\b", RegexOptions.IgnoreCase);
            if (vegaMatch.Success && int.TryParse(vegaMatch.Groups[1].Value, out int vegaNum))
            {
                return vegaNum switch
                {
                    64 => 145,
                    56 => 128,
                    11 or 10 or 9 => 32,
                    8 or 7 or 6 => 27,
                    _ => 18
                } * mobileMult;
            }

            var rSeriesMatch = Regex.Match(s, @"\br([579])\s*(\d{3})\s*(x)?\b", RegexOptions.IgnoreCase);
            if (rSeriesMatch.Success && int.TryParse(rSeriesMatch.Groups[2].Value, out int rNum))
            {
                int tier = int.Parse(rSeriesMatch.Groups[1].Value);
                double score = tier switch
                {
                    9 => rNum >= 390 ? 96 : rNum >= 380 ? 78 : rNum >= 290 ? 86 : rNum >= 280 ? 68 : 54,
                    7 => rNum >= 370 ? 44 : rNum >= 260 ? 36 : 24,
                    _ => 14
                };
                if (!string.IsNullOrEmpty(rSeriesMatch.Groups[3].Value)) score *= 1.12;
                return score * mobileMult;
            }

            var hdMatch = Regex.Match(s, @"\bhd\s*(\d{4})\b", RegexOptions.IgnoreCase);
            if (hdMatch.Success && int.TryParse(hdMatch.Groups[1].Value, out int hdNum))
            {
                if (hdNum >= 7970) return 52;
                if (hdNum >= 7870) return 40;
                if (hdNum >= 7770) return 26;
                if (hdNum >= 6850) return 24;
                if (hdNum >= 4000) return 14;
                return 12;
            }

            var igpuM = Regex.Match(s, @"\bradeon\s*(?:graphics|([678]\d0)m)\b", RegexOptions.IgnoreCase);
            if (igpuM.Success)
            {
                if (int.TryParse(igpuM.Groups[1].Value, out int rm))
                    return rm >= 880 ? 88 : rm >= 780 ? 74 : rm >= 760 ? 58 : rm >= 680 ? 54 : 26;
                return 28;
            }

            var arcMatch = Regex.Match(s, @"\barc\s*(a|b)(\d{3})\b", RegexOptions.IgnoreCase);
            if (arcMatch.Success && int.TryParse(arcMatch.Groups[2].Value, out int arcModel))
            {
                string series = arcMatch.Groups[1].Value.ToLowerInvariant();
                if (series == "b")
                    return (arcModel >= 580 ? 225 : arcModel >= 570 ? 195 : 140) * mobileMult;
                if (IntelArcAScores.TryGetValue(arcModel, out double aScore))
                    return aScore * mobileMult;
            }
            if (s.Contains("arc graphics") || s.Contains("arc(tm) graphics"))
                return 68 * mobileMult;

            if (s.Contains("iris xe") || s.Contains("iris plus"))
                return 42 * mobileMult;

            var uhdMatch = Regex.Match(s, @"\buhd\s*(?:graphics\s*)?(\d{3})?\b", RegexOptions.IgnoreCase);
            if (uhdMatch.Success)
            {
                int.TryParse(uhdMatch.Groups[1].Value, out int u);
                return u >= 750 ? 26 : 18;
            }
            if (s.Contains("intel") && (s.Contains("hd graphics") || s.Contains("graphics")))
                return 14;

            return 0;
        }

        private static double LookupNvidiaScore(int model)
        {
            if (NvidiaExactScores.TryGetValue(model, out double exact))
                return exact;

            int hundreds = (model / 10) * 10;
            if (NvidiaExactScores.TryGetValue(hundreds, out double rounded))
                return rounded * 1.04;

            int gen = model / 100;
            int tier = model % 100;
            if (gen >= 20 && gen <= 50)
            {
                double genBase = gen switch { 20 => 105, 30 => 135, 40 => 165, 50 => 195, _ => 120 };
                double tierMult = tier switch { >= 90 => 3.1, >= 80 => 2.5, >= 70 => 1.9, >= 60 => 1.35, _ => 1.0 };
                return genBase * tierMult;
            }
            return 0;
        }

        private static double LookupAmdRxScore(int model)
        {
            if (AmdRxScores.TryGetValue(model, out double exact))
                return exact;
            int tens = (model / 10) * 10;
            if (AmdRxScores.TryGetValue(tens, out double roundedTens))
                return roundedTens * 1.05;
            int hundreds = (model / 100) * 100;
            if (AmdRxScores.TryGetValue(hundreds, out double roundedHundreds))
                return roundedHundreds * 1.06;
            return 0;
        }

        public static double EstimateCpuScore(string? text, int knownCores = 0, double knownClockGhz = 0)
        {
            if (string.IsNullOrWhiteSpace(text))
                return FallbackCoreClockScore(knownCores, knownClockGhz);

            string s = text.Trim().ToLowerInvariant();

            var ultraMatch = Regex.Match(s, @"ultra\s*([579])\s*(\d{3})([a-z]{0,2})?", RegexOptions.IgnoreCase);
            if (ultraMatch.Success && int.TryParse(ultraMatch.Groups[2].Value, out int ultraSku))
            {
                int tier = int.Parse(ultraMatch.Groups[1].Value);
                int gen = ultraSku >= 200 ? 15 : 14;
                return ScoreIntelCore(tier, gen, ultraSku, ultraMatch.Groups[3].Value);
            }

            var intelSkuMatch = Regex.Match(s, @"\bi([3579])[\s\-]*(\d{3,5})([a-z]{0,2})?\b", RegexOptions.IgnoreCase);
            if (intelSkuMatch.Success && int.TryParse(intelSkuMatch.Groups[2].Value, out int sku))
            {
                int tier = int.Parse(intelSkuMatch.Groups[1].Value);
                int gen = sku >= 1000 ? sku / 1000 : 1;
                return ScoreIntelCore(tier, gen, sku, intelSkuMatch.Groups[3].Value);
            }

            var ryzenAiMatch = Regex.Match(s, @"ryzen\s*ai\s*([579])\s*(?:hx|hs|pro)?\s*(\d{3})", RegexOptions.IgnoreCase);
            if (ryzenAiMatch.Success)
            {
                int tier = int.Parse(ryzenAiMatch.Groups[1].Value);
                return ScoreAmdRyzen(tier, 8, s.Contains("hx") ? "hx" : "hs");
            }

            var ryzenSkuMatch = Regex.Match(s, @"\bryzen\s*([3579])\s*(?:pro\s*)?(\d{4})([a-z0-9]{0,3})?\b", RegexOptions.IgnoreCase);
            if (ryzenSkuMatch.Success && int.TryParse(ryzenSkuMatch.Groups[2].Value, out int rSku))
            {
                int tier = int.Parse(ryzenSkuMatch.Groups[1].Value);
                int series = Math.Clamp(rSku / 1000, 1, 9);
                return ScoreAmdRyzen(tier, series, ryzenSkuMatch.Groups[3].Value);
            }

            var intelNoSku = Regex.Match(s, @"\b(?:core\s*)?i([3579])\b", RegexOptions.IgnoreCase);
            if (intelNoSku.Success)
            {
                int tier = int.Parse(intelNoSku.Groups[1].Value);
                return ScoreIntelCore(tier, 4, tier * 1000 + 4000, "");
            }

            var ryzenNoSku = Regex.Match(s, @"\bryzen\s*([3579])\b", RegexOptions.IgnoreCase);
            if (ryzenNoSku.Success)
            {
                int tier = int.Parse(ryzenNoSku.Groups[1].Value);
                return ScoreAmdRyzen(tier, 3, "");
            }

            var fxMatch = Regex.Match(s, @"\bfx[\s\-]*(\d{4})\b", RegexOptions.IgnoreCase);
            if (fxMatch.Success && int.TryParse(fxMatch.Groups[1].Value, out int fxNum))
                return fxNum >= 8300 ? 58 : fxNum >= 8000 ? 52 : fxNum >= 6000 ? 44 : 34;

            if (s.Contains("phenom ii") || s.Contains("phenom 2")) return s.Contains("x6") ? 46 : 36;
            if (s.Contains("core 2 quad")) return 32;
            if (s.Contains("core 2 duo") || s.Contains("core2duo")) return 18;
            if (Regex.IsMatch(s, @"\bn100\b")) return 55;
            if (s.Contains("xeon")) return s.Contains("e5") ? 88 : 65;
            if (s.Contains("pentium") || s.Contains("athlon") || s.Contains("celeron"))
                return s.Contains("gold") || s.Contains("3000g") ? 42 : 24;

            int parsedCores = knownCores;
            if (parsedCores <= 0)
            {
                if (s.Contains("octa") || s.Contains("8-core") || s.Contains("8 core")) parsedCores = 8;
                else if (s.Contains("hexa") || s.Contains("6-core") || s.Contains("6 core")) parsedCores = 6;
                else if (s.Contains("quad") || s.Contains("4-core") || s.Contains("4 core")) parsedCores = 4;
                else if (s.Contains("dual") || s.Contains("2-core") || s.Contains("2 core")) parsedCores = 2;
            }

            double parsedGhz = knownClockGhz;
            var ghzMatch = Regex.Match(s, @"(\d+(?:\.\d+)?)\s*ghz", RegexOptions.IgnoreCase);
            if (ghzMatch.Success && double.TryParse(ghzMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double ghz))
                parsedGhz = ghz;

            return FallbackCoreClockScore(parsedCores, parsedGhz);
        }

        private static double FallbackCoreClockScore(int cores, double ghz)
        {
            if (cores <= 0 && ghz <= 0) return 0;
            int c = cores > 0 ? cores : 4;
            double g = ghz > 0 ? ghz : 3.0;
            return Math.Max(18, c * g * 5.2);
        }

        private static double ScoreIntelCore(int tier, int gen, int sku, string suffix)
        {
            double genScore = gen switch
            {
                1 => 26,
                2 => 36,
                3 => 42,
                4 => 48,
                5 => 52,
                6 => 56,
                7 => 62,
                8 => 84,
                9 => 96,
                10 => 112,
                11 => 128,
                12 => 165,
                13 => 195,
                14 => 210,
                >= 15 => 225,
                _ => 50
            };

            double tierMult = tier switch
            {
                3 => 0.72,
                5 => 1.00,
                7 => 1.24,
                9 => 1.46,
                _ => 1.00
            };

            string suf = suffix.ToLowerInvariant();
            double sufMult = 1.0;
            if (suf.Contains("hx") || suf.Contains("ks")) sufMult = 1.12;
            else if (suf.Contains('k')) sufMult = 1.08;
            else if (suf.Contains('h') && !suf.Contains('u')) sufMult = 0.94;
            else if (suf.Contains('u') || suf.Contains('y') || suf.Contains('p')) sufMult = 0.78;
            else if (suf.Contains('t')) sufMult = 0.85;

            int subSku = sku % 1000;
            double subMult = subSku >= 600 ? 1.08 : (subSku <= 200 ? 0.94 : 1.0);

            return genScore * tierMult * sufMult * subMult;
        }

        private static double ScoreAmdRyzen(int tier, int series, string suffix)
        {
            double genScore = series switch
            {
                1 => 74,
                2 => 84,
                3 => 116,
                4 => 126,
                5 => 165,
                6 => 176,
                7 => 215,
                8 => 210,
                >= 9 => 245,
                _ => 100
            };

            double tierMult = tier switch
            {
                3 => 0.72,
                5 => 1.00,
                7 => 1.24,
                9 => 1.46,
                _ => 1.00
            };

            string suf = suffix.ToLowerInvariant();
            double sufMult = 1.0;
            if (suf.Contains("x3d")) sufMult = 1.26;
            else if (suf.Contains("hx")) sufMult = 1.12;
            else if (suf.Contains('x')) sufMult = 1.06;
            else if (suf.Contains("hs") || suf.Contains('h')) sufMult = 0.94;
            else if (suf.Contains('g')) sufMult = 0.90;
            else if (suf.Contains('u')) sufMult = 0.78;

            return genScore * tierMult * sufMult;
        }
    }
}
