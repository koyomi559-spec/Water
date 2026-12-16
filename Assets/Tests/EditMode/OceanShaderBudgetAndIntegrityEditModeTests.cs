using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Water.Tests.EditMode
{
    /// <summary>
    /// Single authoritative BOM, variant, sampler, and compilation budget gate across Assets/Shader/ (C-55).
    /// Replaces 16 duplicated per-feature regex copies with upper-bound architectural invariants.
    /// </summary>
    public sealed class OceanShaderBudgetAndIntegrityEditModeTests
    {
        private static readonly string[] ShaderExtensions = { ".shader", ".hlsl", ".compute" };

        [Test]
        public void AllShaderAndComputeSourcesHaveZeroUtf8Bom()
        {
            string shaderDir = OceanShaderTestUtility.ShaderDirectory;
            Assert.That(Directory.Exists(shaderDir), Is.True, shaderDir);

            string[] files = Directory.GetFiles(shaderDir, "*.*", SearchOption.AllDirectories)
                .Where(path => ShaderExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                .ToArray();

            Assert.That(files.Length, Is.GreaterThan(10), "Expected shader sources under Assets/Shader/.");
            foreach (string file in files)
                OceanShaderTestUtility.AssertNoUtf8Bom(file);
        }

        [TestCase("FFTOcean.shader", 2048, 4, 12, 1)]
        [TestCase("OceanCoastalSurface.shader", 16, 1, 18, 5)]
        [TestCase("FFTOceanSky.shader", 1, 0, 4, 1)]
        [TestCase("OceanCloudComposite.shader", 1, 0, 4, 1)]
        [TestCase("OceanMotionVectors.shader", 1, 1, 4, 1)]
        [TestCase("OceanSprayAndMist.shader", 1, 0, 4, 1)]
        [TestCase("FFTOceanAtmosphere.hlsl", 1, 0, 0, 0)]
        [TestCase("FFTOceanBrdf.hlsl", 1, 0, 0, 0)]
        [TestCase("FFTOceanRain.hlsl", 1, 0, 0, 0)]
        [TestCase("FFTOceanSSR.hlsl", 1, 0, 0, 0)]
        [TestCase("FFTOceanWetness.hlsl", 1, 0, 0, 0)]
        public void ShaderSourceStaysWithinUpperBoundVariantSamplerAndPassBudgets(
            string fileName,
            int maxVariants,
            int maxSamplers,
            int maxPragmas,
            int minPasses)
        {
            OceanShaderTestUtility.AssertUpperBoundBudget(
                fileName,
                maxVariants: maxVariants,
                maxSamplers: maxSamplers,
                maxPragmas: maxPragmas,
                expectedMinPasses: minPasses);
        }

        [TestCase("Assets/Shader/FFTOcean.shader")]
        [TestCase("Assets/Shader/OceanCoastalSurface.shader")]
        [TestCase("Assets/Shader/FFTOceanSky.shader")]
        [TestCase("Assets/Shader/OceanCloudComposite.shader")]
        [TestCase("Assets/Shader/OceanMotionVectors.shader")]
        [TestCase("Assets/Shader/OceanSprayAndMist.shader")]
        public void ActiveOceanShadersImportAndCompileWithoutErrors(string assetPath)
        {
            OceanShaderTestUtility.AssertShaderCompilesCleanly(assetPath);
        }
    }
}
