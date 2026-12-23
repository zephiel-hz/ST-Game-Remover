using SteamPluginManager.Services.SystemCheck;
using Xunit;

namespace SteamPluginManager.Tests
{
    public class SystemRequirementsEvaluatorTests
    {
        private static UserSystemSpecs MakeSpecs(
            string cpu = "13th Gen Intel(R) Core(TM) i5-13400F",
            int cores = 10,
            int threads = 16,
            int clockMhz = 2500,
            double ramGb = 15.8,
            string gpu = "NVIDIA GeForce RTX 4060",
            double vramGb = 8.0,
            string os = "Microsoft Windows 11 Pro",
            int osMajor = 11,
            bool is64Bit = true,
            double freeGb = 250.0,
            string drive = "D:\\")
        {
            return new UserSystemSpecs(
                cpu, cores, threads, clockMhz, ramGb,
                gpu, vramGb, new[] { gpu },
                os, osMajor, is64Bit, freeGb, drive);
        }

        [Fact]
        public void ParseRequirements_ParsesSteamHtmlAndSingleLineText()
        {
            const string html = "<strong>Minimum:</strong><br><ul class=\"bb_ul\"><li>Requires a 64-bit processor and operating system<br></li><li><strong>OS:</strong> Windows 10 64-bit<br></li><li><strong>Processor:</strong> Intel Core i5-8400 / AMD Ryzen 5 2600<br></li><li><strong>Memory:</strong> 16 GB RAM<br></li><li><strong>Graphics:</strong> NVIDIA GeForce GTX 1060 6GB / AMD Radeon RX 580 8GB<br></li><li><strong>Storage:</strong> 70 GB available space<br></li><li><strong>Additional Notes:</strong> SSD recommended</li></ul>";

            var parsed = SystemRequirementsEvaluator.ParseRequirements(html);

            Assert.True(parsed.Requires64Bit);
            Assert.Equal("Windows 10 64-bit", parsed.Os);
            Assert.Equal("Intel Core i5-8400 / AMD Ryzen 5 2600", parsed.Cpu);
            Assert.Equal("16 GB RAM", parsed.Memory);
            Assert.Equal("NVIDIA GeForce GTX 1060 6GB / AMD Radeon RX 580 8GB", parsed.Graphics);
            Assert.Equal("70 GB available space", parsed.Storage);
            Assert.Equal("SSD recommended", parsed.AdditionalNotes);

            const string flattened = "OS: Windows 10 Processor: Core i7-4770 Memory: 8 GB RAM Graphics: GTX 970 4GB Storage: 50 GB available space";
            var parsedFlat = SystemRequirementsEvaluator.ParseRequirements(flattened);
            Assert.Equal("Windows 10", parsedFlat.Os);
            Assert.Equal("Core i7-4770", parsedFlat.Cpu);
            Assert.Equal("8 GB RAM", parsedFlat.Memory);
            Assert.Equal("GTX 970 4GB", parsedFlat.Graphics);
            Assert.Equal("50 GB available space", parsedFlat.Storage);
        }

        [Fact]
        public void CpuScoring_CrossBrandAndModernGenerationOutranksOlderTier()
        {
            var modernI5 = MakeSpecs(cpu: "Intel(R) Core(TM) i5-12400F");
            var oldI7Req = "OS: Windows 10\nProcessor: Intel Core i7-4790 or AMD Ryzen 5 1600\nMemory: 8 GB RAM";

            var eval = SystemRequirementsEvaluator.EvaluateTier(oldI7Req, modernI5, isRecommended: false);
            var cpuResult = Assert.Single(eval.Components, c => c.Component == "CPU");
            Assert.Equal(RequirementStatus.Pass, cpuResult.Status);

            var ryzenUser = MakeSpecs(cpu: "AMD Ryzen 5 5600X 6-Core Processor");
            var intelReq = "Processor: Intel Core i5-10400";
            var crossBrand = SystemRequirementsEvaluator.EvaluateTier(intelReq, ryzenUser, isRecommended: false);
            Assert.Equal(RequirementStatus.Pass, Assert.Single(crossBrand.Components).Status);

            var ultraUser = MakeSpecs(cpu: "Intel(R) Core(TM) Ultra 7 155H");
            Assert.True(SystemRequirementsEvaluator.EstimateCpuScore(ultraUser.CpuName) > SystemRequirementsEvaluator.EstimateCpuScore("Intel Core i7-8700"));
        }

        [Fact]
        public void GpuScoring_CrossBrandAlternativesAndVramChecks()
        {
            var rtxUser = MakeSpecs(gpu: "NVIDIA GeForce RTX 4060", vramGb: 8.0);
            var amdOrIntelReq = "Graphics: AMD Radeon RX 5700 / Intel Arc A750";
            var tier = SystemRequirementsEvaluator.EvaluateTier(amdOrIntelReq, rtxUser, isRecommended: false);
            Assert.Equal(RequirementStatus.Pass, Assert.Single(tier.Components).Status);

            // Fast chip with insufficient explicit VRAM should downgrade or fail
            var lowVramUser = MakeSpecs(gpu: "NVIDIA GeForce RTX 3060 Laptop GPU", vramGb: 4.0);
            var highVramReq = "Graphics: NVIDIA GeForce RTX 3060 12GB VRAM";
            var vramFailTier = SystemRequirementsEvaluator.EvaluateTier(highVramReq, lowVramUser, isRecommended: true);
            Assert.Equal(RequirementStatus.Fail, Assert.Single(vramFailTier.Components).Status);

            // Unknown GPU should produce Warning, not a false Fail
            var unknownGpuUser = MakeSpecs(gpu: "Custom Workstation Accelerator X1", vramGb: 8.0);
            var normalReq = "Graphics: NVIDIA GeForce GTX 1060";
            var unknownTier = SystemRequirementsEvaluator.EvaluateTier(normalReq, unknownGpuUser, isRecommended: false);
            Assert.Equal(RequirementStatus.Warning, Assert.Single(unknownTier.Components).Status);

            // Empty CPU with missing clock should produce Warning, not a false Fail
            var missingCpuUser = MakeSpecs(cpu: "", cores: 4, clockMhz: 0);
            var cpuReq = "Processor: Intel Core i5 9500";
            var missingCpuTier = SystemRequirementsEvaluator.EvaluateTier(cpuReq, missingCpuUser, isRecommended: false);
            Assert.Equal(RequirementStatus.Warning, Assert.Single(missingCpuTier.Components).Status);
        }

        [Fact]
        public void RamAndStorage_AreIsolatedAndRespectRounding()
        {
            var specs = MakeSpecs(ramGb: 15.8, freeGb: 120.0, gpu: "NVIDIA GeForce RTX 3060", vramGb: 12.0);
            // Notice Graphics mentions 12GB and Storage mentions 200 GB — RAM parser must only check Memory (16 GB)
            const string req = "Memory: 16 GB RAM\nGraphics: RTX 3060 12GB\nStorage: 200 GB available space";

            var eval = SystemRequirementsEvaluator.EvaluateTier(req, specs, isRecommended: false);
            var ram = Assert.Single(eval.Components, c => c.Component == "RAM");
            var storage = Assert.Single(eval.Components, c => c.Component == "Storage");

            Assert.Equal(RequirementStatus.Pass, ram.Status);
            Assert.Equal(RequirementStatus.Fail, storage.Status);
            Assert.Equal(RequirementStatus.Fail, eval.OverallStatus);
        }

        [Fact]
        public void OsComparison_ChecksVersionAnd64Bit()
        {
            var win10 = MakeSpecs(os: "Microsoft Windows 10 Home", osMajor: 10, is64Bit: true);
            var win11Req = SystemRequirementsEvaluator.EvaluateTier("OS: Windows 11 64-bit", win10, isRecommended: false);
            Assert.Equal(RequirementStatus.Fail, Assert.Single(win11Req.Components).Status);

            var win11 = MakeSpecs(os: "Microsoft Windows 11 Pro", osMajor: 11, is64Bit: true);
            var win10Req = SystemRequirementsEvaluator.EvaluateTier("OS: Windows 10 64-bit", win11, isRecommended: false);
            Assert.Equal(RequirementStatus.Pass, Assert.Single(win10Req.Components).Status);
        }

        [Fact]
        public void Evaluate_ProducesExpectedOverallVerdicts()
        {
            var highEnd = MakeSpecs(
                cpu: "AMD Ryzen 7 7800X3D",
                ramGb: 32.0,
                gpu: "NVIDIA GeForce RTX 4080",
                vramGb: 16.0,
                osMajor: 11,
                freeGb: 500.0);

            const string min = "OS: Windows 10 64-bit\nProcessor: Core i5-8400\nMemory: 8 GB RAM\nGraphics: GTX 1060 6GB\nStorage: 50 GB";
            const string rec = "OS: Windows 10 64-bit\nProcessor: Ryzen 5 5600X\nMemory: 16 GB RAM\nGraphics: RTX 3070 8GB\nStorage: 50 GB";

            var recReport = SystemRequirementsEvaluator.Evaluate(min, rec, highEnd);
            Assert.Equal(RequirementStatus.Pass, recReport.OverallStatus);
            Assert.Equal("RECOMMENDED", recReport.OverallBadgeText);

            var midSpec = MakeSpecs(
                cpu: "Intel Core i5-10400",
                ramGb: 16.0,
                gpu: "NVIDIA GeForce GTX 1660 Super",
                vramGb: 6.0,
                osMajor: 11,
                freeGb: 100.0);
            var minOnlyReport = SystemRequirementsEvaluator.Evaluate(min, rec, midSpec);
            Assert.Equal(RequirementStatus.Pass, minOnlyReport.OverallStatus);
            Assert.Equal("PLAYABLE (MIN)", minOnlyReport.OverallBadgeText);

            var lowSpec = MakeSpecs(
                cpu: "Intel Core i3-3220",
                ramGb: 4.0,
                gpu: "NVIDIA GeForce GT 730",
                vramGb: 2.0,
                osMajor: 10,
                freeGb: 20.0);
            var failReport = SystemRequirementsEvaluator.Evaluate(min, rec, lowSpec);
            Assert.Equal(RequirementStatus.Fail, failReport.OverallStatus);
            Assert.Equal("BELOW MIN", failReport.OverallBadgeText);
        }
    }
}
