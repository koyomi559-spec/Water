using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanShallowRefractionEditModeTests
{
    private readonly List<Object> createdObjects = new List<Object>();

    [TearDown]
    public void DestroyTemporaryObjects()
    {
        foreach (Object item in createdObjects)
            Object.DestroyImmediate(item);

        createdObjects.Clear();
    }

    [TestCase("_UseRefraction", 0f)]
    [TestCase("_RefractionStrength", 0.035f)]
    [TestCase("_RefractionCapillaryScale", 0.15f)]
    [TestCase("_RefractionDepthScale", 4.5f)]
    [TestCase("_ShallowScatterDepth", 4f)]
    [TestCase("_RefractionSunAbsorption", 0.85f)]
    public void Shader_UsesRefractionFloatDefaults(string property, float expected)
    {
        Material ocean = CreateOceanMaterial();
        Assert.That(ocean.HasProperty(property), Is.True, property);
        Assert.That(ocean.GetFloat(property), Is.EqualTo(expected).Within(1e-6f), property);
    }

    [TestCase("_RefractionAbsorption", 0.42f, 0.16f, 0.08f)]
    [TestCase("_ShallowScatterColor", 0.09f, 0.58f, 0.56f)]
    public void Shader_UsesRefractionColorDefaults(string property, float red, float green, float blue)
    {
        Material ocean = CreateOceanMaterial();
        Assert.That(ocean.HasProperty(property), Is.True, property);
        AssertColor(ocean.GetColor(property), new Color(red, green, blue, 1f));
    }

    [Test]
    public void Shader_StaysWithinPragmaVariantAndSamplerBudgets()
    {
        string shader = ReadShaderSource("FFTOcean.shader");
        string atmosphere = ReadShaderSource("FFTOceanAtmosphere.hlsl");
        MatchCollection pragmas = Regex.Matches(shader, @"(?m)^[ \t]*#pragma[ \t]+(\w+)([^\r\n]*)");
        Assert.That(pragmas.Count, Is.EqualTo(11));
        Assert.That(atmosphere, Does.Not.Match(@"(?m)^[ \t]*#pragma\b"));

        int variants = 1;
        foreach (Match pragma in pragmas)
        {
            string directive = pragma.Groups[1].Value;
            bool isFeature = directive.StartsWith("shader_feature");
            if (isFeature || directive.StartsWith("multi_compile"))
            {
                int keywords = Regex.Split(pragma.Groups[2].Value.Trim(), @"\s+").Length;
                variants *= isFeature && keywords == 1 ? 2 : keywords;
            }
        }

        Assert.That(variants, Is.EqualTo(2048));
        var samplers = Regex.Matches(shader, @"\bSAMPLER\((\w+)\)")
            .Cast<Match>().Select(match => match.Groups[1].Value);
        Assert.That(samplers, Is.EquivalentTo(new[]
        {
            "sampler_OceanDisplacement0", "sampler_OceanSlope0", "sampler_OceanCapillaryArray", "sampler_FoamDetailTex"
        }));
        Assert.That(atmosphere, Does.Not.Match(@"\bSAMPLER\s*\("));
    }

    [Test]
    public void Shader_ProjectsSnellRefractionAndGuardsDepthBeforeSamplingColor()
    {
        string shader = ReadShaderSource("FFTOcean.shader");
        Assert.That(shader, Does.Match(@"UNITY_BRANCH\s+if \(rawValidDepth\)\s*\{"));
        Assert.That(shader, Does.Contain("refract(incoming, refractNormal, 1.0 / 1.333)"));
        Assert.That(shader, Does.Contain("UNITY_MATRIX_V[0].xyz"));
        Assert.That(shader, Does.Contain("UNITY_MATRIX_V[1].xyz"));
        Assert.That(shader, Does.Contain("_ScreenParams.x / max(1.0, _ScreenParams.y)"));
        Assert.That(shader, Does.Contain("floorPosWS.y > waterPosY + 0.06"));
        Assert.That(shader, Does.Contain("refractOffset * 0.5"));
        Assert.That(shader, Does.Contain("SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture"));
        Assert.That(shader, Does.Contain("smoothstep(0.55, 0.0, skyNear) * lerp(1.0, 0.35, skyFar)"));
        Assert.That(Regex.Matches(shader, @"\bSAMPLE_TEXTURE2D_X_LOD\(_CameraOpaqueTexture\b").Count, Is.EqualTo(2));
        Assert.That(shader, Does.Not.Contain("SampleSceneColor("));
    }

    [Test]
    public void Shader_UsesTwoOpticalPathsAndUnappliesCoastalAirFog()
    {
        string shader = ReadShaderSource("FFTOcean.shader");
        string atmosphere = ReadShaderSource("FFTOceanAtmosphere.hlsl");
        string coastal = ReadShaderSource("OceanCoastalSurface.shader");

        Assert.That(shader, Does.Contain("distance(input.positionWS, floorPosWS)"));
        Assert.That(shader, Does.Contain("(_RefractionAbsorption.rgb * 4.0) / max(0.2, _RefractionDepthScale)"));
        Assert.That(shader, Does.Not.Match(@"_RefractionAbsorption\.rgb\s*\*\s*4\.0\s*\+\s*0\.5"));
        Assert.That(shader, Does.Contain("verticalDepth / cosSunRefracted"));
        Assert.That(shader, Does.Contain("refractedColor * sunTransmittance"));
        Assert.That(shader, Does.Contain("UnapplyAtmosphereFogWithSun((half3)refractedColor, floorDistanceWS"));
        Assert.That(atmosphere, Does.Contain("rcp(max(0.15, 1.0 - fog))"));
        Assert.That(coastal, Does.Contain("EvaluateAtmosphereFogWithSun(color.rgb, distanceWS, -inputData.viewDirectionWS,"));
        Assert.That(coastal, Does.Not.Match(@"\b(?:positionWS|worldPos)\.y\s*[<>]=?\s*0(?:\.0+)?(?:[fh])?\b"));
    }

    [TestCase("Caustics", 12, 1)]
    [TestCase("DualPassTrans", 22, 2)]
    [TestCase("RefractGuardMask", 23, 3)]
    public void ShaderGUI_RoundTripsRefractionDebugViews(string label, int selection, int subMode)
    {
        Material ocean = CreateOceanMaterial();
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(selection));
        var mode = FFTOceanShaderGUI.GetDebugModeValues(selection);
        Assert.That(mode, Is.EqualTo((6, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(mode.BaseMode, mode.SubMode), Is.EqualTo(selection));

        ocean.SetFloat("_DebugMode", mode.BaseMode);
        ocean.SetFloat("_DebugSubMode", mode.SubMode);
        FFTOceanShaderGUI.SyncKeywords(ocean);
        Assert.That(ocean.GetFloat("_DebugSubMode"), Is.EqualTo(subMode));
        Assert.That(ocean.IsKeywordEnabled("_DEBUG_MODE_REFRACTIONDEPTH"), Is.True);
    }

    [TestCase(BuiltInOceanProfile.CrystalShallows, 5.2f, 0.62f, 0.16f, 0.055f, 0.08f, 0.62f, 0.60f, 0.85f)]
    [TestCase(BuiltInOceanProfile.GoldenCinematic, 3.6f, 0.54f, 0.24f, 0.14f, 0.06f, 0.36f, 0.40f, 0.88f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 2.0f, 0.68f, 0.46f, 0.38f, 0.07f, 0.20f, 0.22f, 0.95f)]
    public void Preset_UsesJerlovWaterQuality(BuiltInOceanProfile profile, float depth,
        float absorptionR, float absorptionG, float absorptionB, float scatterR, float scatterG, float scatterB, float sun)
    {
        OceanSpectrumPreset preset = CreatePreset();
        OceanSpectrumPreset.ApplyBuiltInProfile(preset, profile);

        Assert.That(preset.refractionDepthScale, Is.EqualTo(depth));
        AssertColor(preset.refractionAbsorption, new Color(absorptionR, absorptionG, absorptionB, 1f));
        AssertColor(preset.shallowScatterColor, new Color(scatterR, scatterG, scatterB, 1f));
        Assert.That(preset.refractionSunAbsorption, Is.EqualTo(sun));
    }

    [Test]
    public void Blend_UsesDefaultWaterQualityForMissingPresetsAndLegacyConstructors()
    {
        OceanSpectrumPreset preset = CreatePreset();
        var defaults = new[]
        {
            OceanSpectrumPreset.EvaluateBlend(null, null, 0.5f),
            OceanSpectrumPreset.EvaluateBlend(preset, null, 1f),
            new OceanSpectrumPreset.RuntimeBlendState(Vector4.one, 1f, 1f, 0f, 100f),
            new OceanSpectrumPreset.RuntimeBlendState(Vector4.one, 1f, 1f, 0f, 100f, 0.2f, 0.3f)
        };

        foreach (var state in defaults)
        {
            Assert.That(state.RefractionDepthScale, Is.EqualTo(4.5f));
            AssertColor(state.RefractionAbsorption, new Color(0.42f, 0.16f, 0.08f, 1f));
            AssertColor(state.ShallowScatterColor, new Color(0.09f, 0.58f, 0.56f, 1f));
            Assert.That(state.RefractionSunAbsorption, Is.EqualTo(0.85f));
        }
    }

    [TestCase(-1f, 0.2f, 0f, 0f)]
    [TestCase(0.5f, 2f, 0.5f, 0.5f)]
    [TestCase(2f, 5f, 1f, 1f)]
    public void Blend_InterpolatesWaterQualityAndClampsBoundaries(float t, float depth, float sun, float colorBlend)
    {
        OceanSpectrumPreset from = CreatePreset();
        OceanSpectrumPreset to = CreatePreset();
        from.refractionDepthScale = -1f;
        from.refractionSunAbsorption = -1f;
        to.refractionDepthScale = 5f;
        to.refractionSunAbsorption = 2f;
        to.refractionAbsorption = Color.white;
        to.shallowScatterColor = Color.black;

        var state = OceanSpectrumPreset.EvaluateBlend(from, to, t);

        Assert.That(state.RefractionDepthScale, Is.EqualTo(depth).Within(1e-6f));
        Assert.That(state.RefractionSunAbsorption, Is.EqualTo(sun).Within(1e-6f));
        AssertColor(state.RefractionAbsorption, Color.Lerp(from.refractionAbsorption, Color.white, colorBlend));
        AssertColor(state.ShallowScatterColor, Color.Lerp(from.shallowScatterColor, Color.black, colorBlend));

        var onlyTo = OceanSpectrumPreset.EvaluateBlend(null, to, 0f);
        Assert.That(onlyTo.RefractionDepthScale, Is.EqualTo(5f));
        Assert.That(onlyTo.RefractionSunAbsorption, Is.EqualTo(1f));
        var onlyFrom = OceanSpectrumPreset.EvaluateBlend(from, null, 1f);
        Assert.That(onlyFrom.RefractionDepthScale, Is.EqualTo(0.2f));
        Assert.That(onlyFrom.RefractionSunAbsorption, Is.Zero);
    }

    [Test]
    public void ApplyRuntimeBlend_WritesAllFourOpticalProperties()
    {
        Material ocean = CreateOceanMaterial();
        OceanSpectrumPreset from = CreatePreset();
        OceanSpectrumPreset to = CreatePreset();
        OceanSpectrumPreset.ApplyBuiltInProfile(from, BuiltInOceanProfile.CrystalShallows);
        OceanSpectrumPreset.ApplyBuiltInProfile(to, BuiltInOceanProfile.NordicStorm);
        var target = new GameObject("E07 Runtime Water Quality");
        createdObjects.Add(target);
        target.SetActive(false);
        var surface = target.AddComponent<FFTOceanSurface>();

        OceanSpectrumPreset.ApplyRuntimeBlend(surface, from, to, 0.5f, ocean);

        Assert.That(ocean.GetFloat("_RefractionDepthScale"), Is.EqualTo(3.6f).Within(1e-6f));
        AssertColor(ocean.GetColor("_RefractionAbsorption"), new Color(0.65f, 0.31f, 0.2175f, 1f));
        AssertColor(ocean.GetColor("_ShallowScatterColor"), new Color(0.075f, 0.41f, 0.41f, 1f));
        Assert.That(ocean.GetFloat("_RefractionSunAbsorption"), Is.EqualTo(0.90f).Within(1e-6f));
    }

    private Material CreateOceanMaterial()
    {
        Shader shader = Shader.Find("Water/FFT Ocean");
        Assert.That(shader, Is.Not.Null);
        var material = new Material(shader);
        createdObjects.Add(material);
        return material;
    }

    private OceanSpectrumPreset CreatePreset()
    {
        var preset = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        createdObjects.Add(preset);
        return preset;
    }

    private static string ReadShaderSource(string fileName)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Application.dataPath, "Shader", fileName));
        Assert.That(bytes.Take(3), Is.Not.EqualTo(new byte[] { 0xef, 0xbb, 0xbf }), fileName);
        string source = new UTF8Encoding(false, true).GetString(bytes);
        return Regex.Replace(source, @"/\*[\s\S]*?\*/|//[^\r\n]*", string.Empty);
    }

    private static void AssertColor(Color actual, Color expected)
    {
        for (int channel = 0; channel < 4; channel++)
            Assert.That(actual[channel], Is.EqualTo(expected[channel]).Within(1e-6f), $"Color channel {channel}");
    }
}
