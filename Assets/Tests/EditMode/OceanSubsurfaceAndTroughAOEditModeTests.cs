using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Water.Editor;
using Water.Ocean;

public sealed class OceanSubsurfaceAndTroughAOEditModeTests
{
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";

    [TestCase("_CrestScatterPower", 3.8f)]
    [TestCase("_CrestAbsorptionShift", 1.15f)]
    [TestCase("_WaveSelfShadowStrength", 0.65f)]
    [TestCase("_WaveSelfShadowSoftness", 0.18f)]
    [TestCase("_ScatterShadowFloor", 0.23f)]
    [TestCase("_TroughAOStrength", 0.38f)]
    [TestCase("_TroughAODepth", 2.6f)]
    public void ShaderPreservesScatterAndOcclusionDefaults(string property, float expected)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyType(index), Is.EqualTo(ShaderPropertyType.Range), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(expected), property);
    }

    [Test]
    public void VertexPacksWaveMetricsWithinTheExistingShaderBudget()
    {
        string source = ReadShader();
        Assert.That(Regex.Matches(source, @"(?m)^\s*#\s*pragma\b").Count, Is.EqualTo(11));
        Assert.That(source, Does.Match(@"\bfloat _OceanWaveHeightScale\s*;[^{}]*CBUFFER_START\(UnityPerMaterial\)"));
        Assert.That(source, Does.Match(@"\bfloat4 waveMetrics\s*:\s*TEXCOORD2\s*;"));
        Assert.That(source, Does.Not.Match(@"\b(?:ambientSH\s*:\s*TEXCOORD4|kMaxCrestHeight)\b"));
        string vertex = FindFunction(source, "Vert");
        Assert.That(vertex, Does.Match(@"waveMetrics\s*=\s*float4\(waveHeight,\s*crestProminence,\s*waveSunShadow,\s*troughConcavity\)"));
        Assert.That(vertex, Does.Contain("max((h1 - hSelf) / 6.0, (h2 - hSelf) / 20.0)"));
    }

    [Test]
    public void ScatterAndTroughOcclusionReadTheMacroNormal()
    {
        string source = ReadShader();
        string fragment = FindFunction(source, "Frag");
        string litWater = FindFunction(source, "EvaluateLitWater");
        Assert.That(fragment, Does.Match(@"float2 macroSlope = surface\.slope;\s*"
            + @"float3 macroNormal = normalize\(float3\(-macroSlope\.x,\s*1\.0,\s*-macroSlope\.y\)\);"));
        Assert.That(fragment, Does.Contain("EvaluateLitWater(input, screenUV, normal, normalDx, normalDy, planarNormal, macroNormal,"));
        Assert.That(litWater, Does.Contain("SampleSH(half3(macroNormal))"));
        Assert.That(litWater, Does.Contain("EvaluateScatter(input, macroNormal,"));
        Assert.That(litWater, Does.Contain("EvaluateTroughAO(input.waveMetrics.x, input.waveMetrics.w, macroNormal, foam)"));
        Assert.That(fragment, Does.Contain("EvaluateTroughAO(input.waveMetrics.x, input.waveMetrics.w, macroNormal, finalFoam)"));
        foreach (string name in new[] { "EvaluateScatter", "EvaluateTroughAO" })
        {
            string function = FindFunction(source, name);
            Assert.That(function, Does.Contain("macroNormal"), name);
            Assert.That(function, Does.Not.Match(@"\bnormal\b"), name);
        }
    }

    [Test]
    public void CrestTransmissionUsesDirectVisibilityAndSurvivesShallowRefraction()
    {
        string source = ReadShader();
        string scatter = FindFunction(source, "EvaluateScatter");
        string litWater = FindFunction(source, "EvaluateLitWater");
        Match crest = Regex.Match(scatter, @"\bcrestSSS\s*=\s*([^;]+);");
        Assert.That(crest.Success, Is.True);
        Assert.That(crest.Groups[1].Value, Does.Contain("incidentTransmission * sunUp * lerp(0.28, 1.0, directSunVis)"));
        Assert.That(crest.Groups[1].Value, Does.Not.Contain("_ScatterShadowFloor"));
        Assert.That(litWater, Does.Contain("directSunVis = directVisibility * waveSunShadow"));
        Assert.That(litWater, Does.Contain("deepBody = deepBodyDirect + ambientBody * troughSkyAO"));
        Assert.That(litWater, Does.Contain("underwater = litRefracted * transmittance + deepBody * (1.0 - transmittance) + crestSSS;"));
        Assert.That(litWater, Does.Contain("underwater = deepBody + crestSSS;"));
    }

    [Test]
    public void ReflectionOcclusionFadesAtHighElevationAndProtectsPlanar()
    {
        string reflection = FindFunction(ReadShader(), "EvaluateOceanReflection");
        Assert.That(reflection, Does.Contain("grazingWeight = (1.0 - saturate(reflected.y)) * (1.0 - saturate(reflected.y))"));
        Assert.That(reflection, Does.Contain("skyOcclusion = lerp(1.0, troughSkyAO, grazingWeight)"));
        Assert.That(reflection, Does.Contain("reflection = lerp(deepBounceColor, reflection, (half)skyOcclusion)"));
        Assert.That(reflection, Does.Contain("planarProtection = lerp(1.0h, (half)troughSkyAO, (half)(grazingWeight * 0.25))"));
        Assert.That(reflection, Does.Contain("reflection = lerp(reflection, planar.rgb * planarProtection, planar.a)"));
    }

    [TestCase("CapillaryNormal", 8, 1, 1)]
    [TestCase("TroughAO", 9, 4, 1)]
    [TestCase("CloudShadow", 10, 5, 1)]
    [TestCase("PlanarReflection", 11, 7, 1)]
    [TestCase("Caustics", 12, 6, 1)]
    [TestCase("CoastalField", 13, 7, 5)]
    [TestCase("CapillaryEnvelope", 14, 1, 2)]
    [TestCase("RainRipples", 15, 1, 3)]
    [TestCase("LeanVsProjectedAA", 16, 2, 1)]
    [TestCase("SpecLobeSplit", 17, 5, 2)]
    [TestCase("CrestThinness", 18, 4, 2)]
    [TestCase("WaveSelfShadow", 19, 4, 3)]
    public void DebugViewKeepsItsIndexAndRoundTrips(string label, int selection, int baseMode, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(selection));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((baseMode, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, subMode), Is.EqualTo(selection));
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic, 0.42f)]
    [TestCase(BuiltInOceanProfile.CrystalShallows, 0.22f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 0.58f)]
    public void BuiltInProfilePreservesTroughOcclusionStrength(BuiltInOceanProfile profile, float expected)
    {
        var preset = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        try
        {
            OceanSpectrumPreset.ApplyBuiltInProfile(preset, profile);
            Assert.That(preset.troughAOStrength, Is.EqualTo(expected));
        }
        finally
        {
            Object.DestroyImmediate(preset);
        }
    }

    private static string ReadShader()
    {
        return File.ReadAllText(Path.Combine(Application.dataPath, "Shader", "FFTOcean.shader"));
    }

    private static string FindFunction(string source, string name)
    {
        // Top-level HLSL functions in the pass close at the same indentation.
        Match match = Regex.Match(source, @"(?ms)^ {12}\w+\s+" + name + @"\s*\([^;]*?\{.*?^ {12}\}");
        Assert.That(match.Success, Is.True, name);
        return match.Value;
    }
}
