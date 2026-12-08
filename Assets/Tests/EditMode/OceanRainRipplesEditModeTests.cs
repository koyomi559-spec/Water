using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Water.Editor;
using Water.Ocean;

public sealed class OceanRainRipplesEditModeTests
{
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";
    private static string ShaderSourcePath => Path.Combine(Application.dataPath, "Shader", "FFTOcean.shader");

    [Test]
    public void RainLibraryIsBomFreeAndUsesNoTexturesOrKeywords()
    {
        string path = Path.Combine(Application.dataPath, "Shader", "FFTOceanRain.hlsl");
        Assert.That(File.Exists(path), Is.True, path);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3).SequenceEqual(Encoding.UTF8.GetPreamble()), Is.False, path);
        string source = new UTF8Encoding(false, true).GetString(bytes);
        Assert.That(source, Does.Contain("#ifndef WATER_FFT_OCEAN_RAIN_INCLUDED"));
        Assert.That(source, Does.Contain("OceanRainRipples EvaluateOceanRainRipples("));
        Assert.That(source, Does.Not.Match(@"(?im)^\s*#\s*(?:pragma|include)\b"
            + @"|\b(?:texture\w*|sampler\w*|sample_texture\w*|tex[123]d\w*|texcube\w*)\s*[<(]"
            + @"|\b(?:Texture\w*|SamplerState|SamplerComparisonState)\s+\w+|[.]\s*Sample\w*\s*\("));
    }

    [TestCase("_RainRippleStrength", 0f)]
    [TestCase("_RainRippleScale", 1f)]
    [TestCase("_RainRippleSpeed", 1f)]
    [TestCase("_RainRippleDistance", 32f)]
    [TestCase("_RainSplashStrength", 0.35f)]
    [TestCase("_RainPlanarScale", 1f)]
    public void OceanShaderExposesRainPropertyDefault(string property, float expected)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(expected).Within(1e-6f), property);
    }

    [Test]
    public void RainKeepsTheExistingOceanPragmas()
    {
        var pragmas = File.ReadLines(ShaderSourcePath).Select(line => line.Trim())
            .Where(line => Regex.IsMatch(line, @"^#\s*pragma\b"));
        CollectionAssert.AreEqual(new[]
        {
            "#pragma target 3.5",
            "#pragma vertex Vert",
            "#pragma fragment Frag",
            "#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN",
            "#pragma multi_compile_fragment _ _SHADOWS_SOFT",
            "#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF",
            "#pragma shader_feature_local_fragment _ _DEBUG_MODE_WORLDNORMAL _DEBUG_MODE_SLOPEVARIANCE _DEBUG_MODE_FOAMMASK"
                + " _DEBUG_MODE_SCATTERSPLIT _DEBUG_MODE_SPECULAR _DEBUG_MODE_REFRACTIONDEPTH _DEBUG_MODE_BANDLOD",
            "#pragma shader_feature_local_fragment _OCEAN_FOAM_DETAIL",
            "#pragma shader_feature_local_fragment _OCEAN_REFRACTION",
            "#pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION",
            "#pragma shader_feature_local_fragment _OCEAN_CLOUD_SHADOW"
        }, pragmas);
    }

    [TestCase("WorldNormal", 1, 1, 0)]
    [TestCase("CapillaryNormal", 8, 1, 1)]
    [TestCase("TroughAO", 9, 4, 1)]
    [TestCase("CloudShadow", 10, 5, 1)]
    [TestCase("PlanarReflection", 11, 7, 1)]
    [TestCase("Caustics", 12, 6, 1)]
    [TestCase("CoastalField", 13, 7, 5)]
    [TestCase("CapillaryEnvelope", 14, 1, 2)]
    [TestCase("RainRipples", 15, 1, 3)]
    public void OceanDebugViewKeepsItsIndexAndRoundTrips(string label, int selection, int baseMode, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(selection));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((baseMode, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, subMode), Is.EqualTo(selection));
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic, 0f)]
    [TestCase(BuiltInOceanProfile.CrystalShallows, 0f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 0.55f)]
    public void BuiltInProfileKeepsRainStrength(BuiltInOceanProfile profile, float expected)
    {
        var preset = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        try
        {
            preset.rainRippleStrength = 1f;
            OceanSpectrumPreset.ApplyBuiltInProfile(preset, profile);
            Assert.That(preset.rainRippleStrength, Is.EqualTo(expected));
        }
        finally
        {
            Object.DestroyImmediate(preset);
        }
    }

    [Test]
    public void OceanShaderKeepsRainOutOfSurfaceSamplingRefractionAndCaustics()
    {
        string shader = File.ReadAllText(ShaderSourcePath);
        Assert.That(shader, Does.Contain("#include \"FFTOceanRain.hlsl\""));
        Assert.That(shader, Does.Not.Contain("EvaluateRainRippleSlope"));
        Match surfaceSample = Regex.Match(shader,
            @"\bOceanSample\s+SampleOceanSurface\s*\([^)]*\)\s*\{[\s\S]*?\breturn\s+surface\s*;");
        Assert.That(surfaceSample.Success, Is.True, "SampleOceanSurface body");
        Assert.That(surfaceSample.Value, Does.Not.Contain("Rain").IgnoreCase);
        Assert.That(shader, Does.Match(
            @"\brefractSlope\s*=\s*macroSlope\s*\+\s*capillary\.slope\s*\*\s*_RefractionCapillaryScale\s*;"));

        MatchCollection causticsCalls = Regex.Matches(shader,
            @"\bEvaluateUnderwaterCaustics\s*\(\s*floorPosWS\b[^)]*\)");
        Assert.That(causticsCalls.Count, Is.EqualTo(2), "Production and debug caustics calls");
        foreach (Match call in causticsCalls)
        {
            Assert.That(call.Value, Does.Match(@",\s*validMask\s*,\s*input\.positionWS\s*,\s*macroSlope\s*,"));
            Assert.That(call.Value, Does.Not.Contain("rain").IgnoreCase);
        }
    }
}
