using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Water.Tests.EditMode
{
    internal static class OceanShaderTestUtility
    {
        private static readonly Regex BlockOrLineCommentRegex =
            new Regex(@"/\*[\s\S]*?\*/|//[^\r\n]*", RegexOptions.Compiled);
        private static readonly Regex HlslProgramRegex =
            new Regex(@"\bHLSLPROGRAM\b([\s\S]*?)\bENDHLSL\b", RegexOptions.Compiled);
        private static readonly Regex KeywordPragmaRegex =
            new Regex(@"^[ \t]*#pragma[ \t]+((?:shader_feature|multi_compile)\w*)[ \t]+([^\r\n]+)",
                RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex AnyPragmaRegex =
            new Regex(@"(?m)^[ \t]*#pragma\b", RegexOptions.Compiled);
        private static readonly Regex SamplerRegex =
            new Regex(@"\bSAMPLER\s*\(", RegexOptions.Compiled);
        private static readonly Regex PassRegex =
            new Regex(@"(?m)^\s*Pass\s*(?:\r?\n\s*)?\{", RegexOptions.Compiled);

        public static string ShaderDirectory => Path.Combine(Application.dataPath, "Shader");

        public static string ResolveShaderPath(string fileNameOrAssetPath)
        {
            if (string.IsNullOrEmpty(fileNameOrAssetPath))
                throw new ArgumentException("Shader path cannot be empty.", nameof(fileNameOrAssetPath));

            if (Path.IsPathRooted(fileNameOrAssetPath))
                return fileNameOrAssetPath;

            string normalized = fileNameOrAssetPath.Replace('\\', '/');
            if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(Application.dataPath, normalized.Substring("Assets/".Length));

            return Path.Combine(ShaderDirectory, normalized);
        }

        public static void AssertNoUtf8Bom(string fullPath)
        {
            Assert.That(File.Exists(fullPath), Is.True, $"Missing shader file: {fullPath}");
            byte[] bytes = File.ReadAllBytes(fullPath);
            Assert.That(bytes.Length, Is.GreaterThan(3), fullPath);
            bool hasBom = bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Assert.That(hasBom, Is.False, $"UTF-8 BOM detected in shader source (causes FXC X3000): {fullPath}");
        }

        public static string ReadShaderSource(string fileNameOrAssetPath)
        {
            string fullPath = ResolveShaderPath(fileNameOrAssetPath);
            AssertNoUtf8Bom(fullPath);
            byte[] bytes = File.ReadAllBytes(fullPath);
            return new UTF8Encoding(false, true).GetString(bytes);
        }

        public static int CountPassVariants(string hlslBlock)
        {
            string stripped = BlockOrLineCommentRegex.Replace(hlslBlock, string.Empty);
            int variants = 1;
            foreach (Match pragma in KeywordPragmaRegex.Matches(stripped))
            {
                string directive = pragma.Groups[1].Value;
                string[] keywords = Regex.Split(pragma.Groups[2].Value.Trim(), @"\s+");
                int count = keywords.Length;
                if (directive.StartsWith("shader_feature", StringComparison.Ordinal) && count == 1)
                    count = 2;
                variants = checked(variants * Math.Max(1, count));
            }
            return variants;
        }

        public static int CountMaxPassVariants(string shaderSource)
        {
            string stripped = BlockOrLineCommentRegex.Replace(shaderSource, string.Empty);
            MatchCollection programs = HlslProgramRegex.Matches(stripped);
            if (programs.Count == 0)
                return CountPassVariants(stripped);

            int maxVariants = 1;
            foreach (Match program in programs)
                maxVariants = Math.Max(maxVariants, CountPassVariants(program.Groups[1].Value));
            return maxVariants;
        }

        public static int CountPragmas(string shaderSource) => AnyPragmaRegex.Matches(shaderSource).Count;

        public static int CountSamplers(string shaderSource) => SamplerRegex.Matches(shaderSource).Count;

        public static int CountPasses(string shaderSource) => PassRegex.Matches(shaderSource).Count;

        public static void AssertUpperBoundBudget(
            string fileNameOrAssetPath,
            int maxVariants,
            int maxSamplers = int.MaxValue,
            int maxPragmas = int.MaxValue,
            int expectedMinPasses = 0)
        {
            string source = ReadShaderSource(fileNameOrAssetPath);
            int variants = CountMaxPassVariants(source);
            Assert.That(variants, Is.LessThanOrEqualTo(maxVariants),
                $"{fileNameOrAssetPath}: variant count {variants} exceeded budget {maxVariants}.");

            if (maxSamplers < int.MaxValue)
            {
                int samplers = CountSamplers(source);
                Assert.That(samplers, Is.LessThanOrEqualTo(maxSamplers),
                    $"{fileNameOrAssetPath}: sampler count {samplers} exceeded budget {maxSamplers}.");
            }

            if (maxPragmas < int.MaxValue)
            {
                int pragmas = CountPragmas(source);
                Assert.That(pragmas, Is.LessThanOrEqualTo(maxPragmas),
                    $"{fileNameOrAssetPath}: pragma count {pragmas} exceeded budget {maxPragmas}.");
            }

            if (expectedMinPasses > 0)
            {
                int passes = CountPasses(source);
                Assert.That(passes, Is.GreaterThanOrEqualTo(expectedMinPasses),
                    $"{fileNameOrAssetPath}: expected at least {expectedMinPasses} Pass block(s), found {passes}.");
            }
        }

        public static void AssertShaderCompilesCleanly(string assetPath)
        {
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(assetPath);
            Assert.That(shader, Is.Not.Null, $"Could not load shader at {assetPath}");
            Assert.That(shader.isSupported, Is.True, $"Shader is not supported: {assetPath}");
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
                string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(m => m.message)));
        }
    }

    internal sealed class OceanShaderGlobalsScope : IDisposable
    {
        private static readonly string[] FloatGlobals =
        {
            "_OceanSimulationTime",
            "_OceanWaveHeightScale",
            "_OceanGlobalAtmosphereWeight",
            "_OceanGlobalFogDistance",
            "_OceanGlobalAmbientScale",
            "_OceanPhysicalAtmosphereWeight",
            "_OceanVolumetricCloudWeight",
            "_OceanVolumetricMistWeight",
            "_OceanLocalProbeWeight",
            "_OceanGpuSprayWeight",
            "_OceanTimeScale",
            "_OceanRainStrength"
        };

        private static readonly string[] VectorGlobals =
        {
            "_OceanWindDirection",
            "_OceanMainWaveParams",
            "_OceanWetnessGlobalParams",
            "_OceanCloudWindOffset",
            "_OceanCloudParams0",
            "_OceanCloudParams1",
            "_OceanCloudShadowParams",
            "_OceanCloudLightingParams",
            "_OceanSkyEnvParams",
            "_OceanAtmosphereSunDir",
            "_OceanAtmosphereCameraParams",
            "_OceanCoastalFieldBounds",
            "_OceanCoastalFieldParams",
            "_OceanCoastalWaveParams",
            "_OceanDynamicWaveParams",
            "_OceanDynamicWaveBounds",
            "_OceanCausticsParams",
            "_OceanPlanarReflectionParams",
            "_OceanSSRParams",
            "_OceanSSRHiZSize",
            "_OceanSSRFullSize",
            "_OceanSeaMistParams",
            "_OceanSeaMistCamPos",
            "_OceanSeaMistProfileParams",
            "_OceanSeaMistLightingParams",
            "_OceanSeaMistTint",
            "_GridCenter"
        };

        private static readonly string[] ColorGlobals =
        {
            "_OceanGlobalHorizonColor",
            "_OceanGlobalZenithColor",
            "_OceanGlobalFogColor",
            "_OceanCloudLightColor",
            "_OceanCloudShadowColor",
            "_OceanSunTransmittance"
        };

        private static readonly string[] MatrixGlobals =
        {
            "_OceanCloudShadowMatrix",
            "_OceanSeaMistViewProj"
        };

        private static readonly string[] TextureGlobals =
        {
            "_OceanMainDisplacementTex",
            "_OceanCoastalFieldTex",
            "_OceanDynamicWaveTex",
            "_OceanCausticsTex",
            "_OceanPlanarReflectionTex",
            "_OceanHiZDepthTex",
            "_OceanSSRColorTex",
            "_OceanSeaMistFroxelTex",
            "_OceanCloudShadowMap",
            "_OceanCloudEnvMap",
            "_OceanAtmosphereTransmittanceLut",
            "_OceanAtmosphereSkyViewLut",
            "_OceanAtmosphereAerialLut"
        };

        private readonly float[] savedFloats;
        private readonly Vector4[] savedVectors;
        private readonly Color[] savedColors;
        private readonly Matrix4x4[] savedMatrices;
        private readonly Texture[] savedTextures;
        private readonly bool restoreRenderSettings;
        private readonly AmbientMode savedAmbientMode;
        private readonly Color savedAmbientSky;
        private readonly Color savedAmbientEquator;
        private readonly Color savedAmbientGround;
        private readonly float savedAmbientIntensity;
        private bool disposed;

        public OceanShaderGlobalsScope(bool includeRenderSettings = false)
        {
            savedFloats = FloatGlobals.Select(Shader.GetGlobalFloat).ToArray();
            savedVectors = VectorGlobals.Select(Shader.GetGlobalVector).ToArray();
            savedColors = ColorGlobals.Select(Shader.GetGlobalColor).ToArray();
            savedMatrices = MatrixGlobals.Select(Shader.GetGlobalMatrix).ToArray();
            savedTextures = TextureGlobals.Select(Shader.GetGlobalTexture).ToArray();
            restoreRenderSettings = includeRenderSettings;
            if (includeRenderSettings)
            {
                savedAmbientMode = RenderSettings.ambientMode;
                savedAmbientSky = RenderSettings.ambientSkyColor;
                savedAmbientEquator = RenderSettings.ambientEquatorColor;
                savedAmbientGround = RenderSettings.ambientGroundColor;
                savedAmbientIntensity = RenderSettings.ambientIntensity;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            for (int i = 0; i < FloatGlobals.Length; ++i)
                Shader.SetGlobalFloat(FloatGlobals[i], savedFloats[i]);
            for (int i = 0; i < VectorGlobals.Length; ++i)
                Shader.SetGlobalVector(VectorGlobals[i], savedVectors[i]);
            for (int i = 0; i < ColorGlobals.Length; ++i)
                Shader.SetGlobalColor(ColorGlobals[i], savedColors[i]);
            for (int i = 0; i < MatrixGlobals.Length; ++i)
                Shader.SetGlobalMatrix(MatrixGlobals[i], savedMatrices[i]);
            for (int i = 0; i < TextureGlobals.Length; ++i)
                Shader.SetGlobalTexture(TextureGlobals[i], savedTextures[i]);

            if (restoreRenderSettings)
            {
                RenderSettings.ambientMode = savedAmbientMode;
                RenderSettings.ambientSkyColor = savedAmbientSky;
                RenderSettings.ambientEquatorColor = savedAmbientEquator;
                RenderSettings.ambientGroundColor = savedAmbientGround;
                RenderSettings.ambientIntensity = savedAmbientIntensity;
            }
        }
    }
}
