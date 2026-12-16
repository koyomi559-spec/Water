using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Water.Tests.EditMode
{
    public sealed class OceanCoastalWetnessEditModeTests
    {
        private const string CoastalShader = "OceanCoastalSurface.shader";
        private const string WetnessInclude = "FFTOceanWetness.hlsl";
        private Material material;

        [SetUp]
        public void SetUp()
        {
            var shader = Shader.Find("Water/Coastal Surface");
            Assert.That(shader, Is.Not.Null);
            material = new Material(shader);
        }

        [TearDown]
        public void TearDown()
        {
            if (material != null)
                Object.DestroyImmediate(material);
        }

        [TestCase("_BumpScale", 1f)]
        [TestCase("_MaskMapBlend", 0f)]
        [TestCase("_TriplanarBlend", 0f)]
        [TestCase("_TriplanarScale", 0.35f)]
        [TestCase("_WetnessEnabled", 1f)]
        [TestCase("_Porosity", 0.65f)]
        [TestCase("_WaterFilmStrength", 1f)]
        [TestCase("_WaterFilmEnvStrength", 1f)]
        [TestCase("_PuddleStrength", 0.65f)]
        [TestCase("_RainRippleStrength", 0.75f)]
        [TestCase("_RainRippleScale", 3.2f)]
        [TestCase("_RainRippleSpeed", 1f)]
        [TestCase("_RainRippleDistance", 42f)]
        [TestCase("_SwashDryTime", 0.72f)]
        [TestCase("_IntertidalHeight", 0.85f)]
        [TestCase("_IntertidalMossStrength", 0f)]
        [TestCase("_SaltEdgeStrength", 0f)]
        [TestCase("_CoastalDebugMode", 0f)]
        public void WetnessMaterialUsesExpectedScalarDefault(string property, float expected)
        {
            Assert.That(material.HasProperty(property), Is.True, property);
            Assert.That(material.GetFloat(property), Is.EqualTo(expected).Within(1e-5f), property);
        }

        [TestCase("_BumpMap", "bump")]
        [TestCase("_MaskMap", "white")]
        public void OptionalTexturesUseNeutralDefaults(string property, string expected)
        {
            Assert.That(material.HasProperty(property), Is.True, property);
            Assert.That(ReadShader(CoastalShader),
                Does.Match($@"{property}\s*\([^\r\n]*,\s*2D\)\s*=\s*""{expected}"""));
        }

        [TestCase("_IntertidalMossColor", 0.14f, 0.21f, 0.11f)]
        [TestCase("_SaltEdgeColor", 0.78f, 0.77f, 0.72f)]
        public void IntertidalLayersUseExpectedColor(string property, float red, float green, float blue)
        {
            Assert.That(material.HasProperty(property), Is.True, property);
            var color = material.GetColor(property);
            Assert.That(color.r, Is.EqualTo(red).Within(1e-5f));
            Assert.That(color.g, Is.EqualTo(green).Within(1e-5f));
            Assert.That(color.b, Is.EqualTo(blue).Within(1e-5f));
            Assert.That(color.a, Is.EqualTo(1f).Within(1e-5f));
        }

        [TestCase(CoastalShader)]
        [TestCase(WetnessInclude)]
        public void SourceIsUtf8WithoutBom(string fileName)
        {
            var bytes = File.ReadAllBytes(ShaderPath(fileName));
            Assert.That(bytes.Take(3), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));
            Assert.DoesNotThrow(() => new UTF8Encoding(false, true).GetCharCount(bytes));
        }

        [Test]
        public void CoastalShaderCompilesAndStaysWithinPassSamplerAndVariantBudget()
        {
            string source = ReadShader(CoastalShader);
            Assert.That(Regex.Matches(source, @"(?m)^\s*#pragma\b").Count, Is.LessThanOrEqualTo(18));
            Assert.That(source, Does.Contain("_SCREEN_SPACE_OCCLUSION"));
            Assert.That(Regex.Matches(source, @"\bSAMPLER\s*\(").Count, Is.EqualTo(1));
            Assert.That(source, Does.Contain("SAMPLER(sampler_BaseMap);"));
            Assert.That(ReadShader(WetnessInclude), Does.Not.Match(@"\bSAMPLER\s*\("));
            Assert.That(Regex.Matches(source, @"(?m)^\s*Pass\s*\{").Count, Is.EqualTo(5));
            int maxVariants = Regex.Matches(source, @"\bHLSLPROGRAM\b([\s\S]*?)\bENDHLSL\b")
                .Cast<Match>().Select(block => CountVariants(block.Groups[1].Value)).Max();
            Assert.That(maxVariants, Is.LessThanOrEqualTo(16));

            Assert.That(material.passCount, Is.EqualTo(5));
            Assert.That(material.shader.isSupported, Is.True);
            foreach (string pass in new[] { "UniversalForward", "ShadowCaster", "DepthOnly", "DepthNormals", "MotionVectors" })
            {
                int passIndex = material.FindPass(pass);
                Assert.That(passIndex, Is.GreaterThanOrEqualTo(0), pass);
                ShaderUtil.CompilePass(material, passIndex, true);
            }
            Assert.That(ShaderUtil.ShaderHasError(material.shader), Is.False,
                string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(material.shader).Select(message => message.message)));
        }

        [Test]
        public void WetnessIncludeKeepsLegacyEntryPointsAndReusesOceanInputs()
        {
            string source = ReadShader(WetnessInclude);
            Assert.That(source, Does.Match(@"CreateDefaultOceanWetnessParams\([^)]*streakStrength\s*=\s*0\.12h\s*\)"));
            Assert.That(source, Does.Match(@"EvaluateOceanWetnessMask\(float3 positionWS,\s*OceanWetnessParams wetness,\s*float4 globalParams\)"));
            Assert.That(source, Does.Match(@"ApplyOceanWetness\([^)]*float4 globalParams\)\s*\{\s*return ApplyOceanWetness"));
            Assert.That(source, Does.Contain("FFTOceanCoastalField.hlsl").And.Contain("EvaluateCoastalSwash("));
            Assert.That(source, Does.Contain("_OceanMainDisplacementTex").And.Contain("_OceanSimulationTime : _Time.y"));
            Assert.That(source, Does.Contain("FFTOceanRain.hlsl").And.Contain("EvaluateOceanRainRipples("));
            Assert.That(source, Does.Contain("cross(float3(0.0, 1.0, 0.0), unitNormal)"));
            Assert.That(source, Does.Match(@"SampleOceanWetnessNoise\(streakUV \+ offset\)\s*-\s*SampleOceanWetnessNoise\(streakUV - offset\)"));

            var beforeFirstBranch = Regex.Match(source,
                @"(?s)\bApplyOceanWetness\([^)]*float distanceWS\)\s*\{(.*?)\bUNITY_BRANCH\b");
            Assert.That(beforeFirstBranch.Success, Is.True);
            Assert.That(beforeFirstBranch.Groups[1].Value, Does.Contain("ddx(positionWS.xz)").And.Contain("ddy(positionWS.xz)"));
            Assert.That(source, Does.Match(
                @"UNITY_BRANCH\s+if \(rippleWeight \* rainIntensity > 0\.001\)\s*\{\s*OceanRainRipples rain = EvaluateOceanRainRipples"));
        }

        [Test]
        public void CoastalShaderUsesOnePbrEvaluationWithWaterCoatAndKeepsPlanarFogGuard()
        {
            string source = ReadShader(CoastalShader);
            Assert.That(Regex.Matches(source, @"=\s*EvaluateCoastalPBR\(").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(source, @"\bGlobalIllumination\(").Count, Is.EqualTo(1));
            Assert.That(source, Does.Contain("kCoastalWaterF0 = 0.02").And.Contain("DV_SmithJointGGX("));
            Assert.That(source, Does.Contain("SampleOceanSkyEnvMap(skyR, filmRough)").And.Contain("SampleAtmosphereSkyWithSun(skyR,"));
            Assert.That(source, Does.Contain("mainLight.shadowAttenuation *= cloudVis;").And.Contain("color.rgb += _EmissionColor.rgb;"));
            Assert.That(source, Does.Match(@"ApplyOceanWetness\([^)]*_OceanWetnessGlobalParams,\s*distanceWS\)"));
            Assert.That(source, Does.Contain("_CoastalDebugMode").And.Contain("wetSurface.poreWetness")
                .And.Contain("wetSurface.swashHysteresis").And.Contain("wetSurface.filmNormalWS * 0.5 + 0.5"));
            Assert.That(source, Does.Match(
                @"if\s*\(_OceanPlanarReflectionParams\.w < 0\.5\)\s*\{\s*color\.rgb = EvaluateAtmosphereFogWithSun"));
            Assert.That(source, Does.Not.Match(@"\b(?:positionWS|worldPos)\.y\s*[<>]=?\s*0(?:\.0+)?(?:[fh])?\b"));
        }

        private static string ShaderPath(string fileName) => Path.Combine(Application.dataPath, "Shader", fileName);

        private static string ReadShader(string fileName) => File.ReadAllText(ShaderPath(fileName));

        private static int CountVariants(string program)
        {
            int variants = 1;
            foreach (Match pragma in Regex.Matches(program,
                         @"(?m)^[ \t]*#pragma[ \t]+((?:multi_compile|shader_feature)\w*)[ \t]*([^\r\n]*)"))
            {
                int options = pragma.Groups[2].Value
                    .Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
                bool feature = pragma.Groups[1].Value.StartsWith("shader_feature", StringComparison.Ordinal);
                variants *= Math.Max(feature ? 2 : 1, options);
            }

            return variants;
        }
    }
}
