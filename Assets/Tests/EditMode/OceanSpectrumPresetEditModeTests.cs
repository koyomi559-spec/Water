using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Water.Ocean;

public sealed class OceanSpectrumPresetEditModeTests
{
    private OceanSpectrumPreset from;
    private OceanSpectrumPreset to;
    private Water.Tests.EditMode.OceanShaderGlobalsScope globalsScope;

    [SetUp]
    public void SetUp()
    {
        globalsScope = new Water.Tests.EditMode.OceanShaderGlobalsScope();
        from = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        from.bandWeights = new Vector4(-2f, 1f, 4f, -3f);
        from.foamOpacity = 0.5f;
        from.normalStrength = 0.75f;
        from.rainRippleStrength = 0f;
        from.fogDistance = 100f;
        from.capillaryNormalStrength = 0.125f;
        from.troughAOStrength = 0.25f;

        to = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        to.bandWeights = new Vector4(4f, -3f, 2f, -1f);
        to.foamOpacity = 1.5f;
        to.normalStrength = 1.75f;
        to.rainRippleStrength = 1f;
        to.fogDistance = 300f;
        to.capillaryNormalStrength = 0.625f;
        to.troughAOStrength = 0.75f;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(to);
        Object.DestroyImmediate(from);
        globalsScope?.Dispose();
        globalsScope = null;
    }

    [TestCase(-1f, 0f, 1f, 4f, 0.5f, 0.75f, 0f, 100f, 0.125f, 0.25f)]
    [TestCase(0f, 0f, 1f, 4f, 0.5f, 0.75f, 0f, 100f, 0.125f, 0.25f)]
    [TestCase(0.5f, 1f, 0f, 3f, 1f, 1.25f, 0.5f, 200f, 0.375f, 0.5f)]
    [TestCase(1f, 4f, 0f, 2f, 1.5f, 1.75f, 1f, 300f, 0.625f, 0.75f)]
    [TestCase(2f, 4f, 0f, 2f, 1.5f, 1.75f, 1f, 300f, 0.625f, 0.75f)]
    public void EvaluateBlend_ClampsTimeAndInterpolatedWeights(float t, float x, float y, float z,
        float foam, float normal, float rain, float fog, float capillary, float troughAO)
    {
        var state = OceanSpectrumPreset.EvaluateBlend(from, to, t);

        Assert.That(state.BandWeights, Is.EqualTo(new Vector4(x, y, z, 0f)));
        Assert.That(state.FoamOpacity, Is.EqualTo(foam));
        Assert.That(state.NormalStrength, Is.EqualTo(normal));
        Assert.That(state.RainRippleStrength, Is.EqualTo(rain));
        Assert.That(state.FogDistance, Is.EqualTo(fog));
        Assert.That(state.CapillaryNormalStrength, Is.EqualTo(capillary));
        Assert.That(state.TroughAOStrength, Is.EqualTo(troughAO));
    }

    [Test]
    public void EvaluateBlend_MissingEndpointsUseAvailablePresetOrDefaults()
    {
        Assert.That(OceanSpectrumPreset.EvaluateBlend(from, null, 1f),
            Is.EqualTo(OceanSpectrumPreset.EvaluateBlend(from, from, 0f)));
        Assert.That(OceanSpectrumPreset.EvaluateBlend(null, to, 0f),
            Is.EqualTo(OceanSpectrumPreset.EvaluateBlend(to, to, 0f)));

        var defaults = OceanSpectrumPreset.EvaluateBlend(null, null, 0.5f);
        Assert.That(defaults.BandWeights, Is.EqualTo(Vector4.one));
        Assert.That(defaults.FoamOpacity, Is.EqualTo(0.78f));
        Assert.That(defaults.NormalStrength, Is.EqualTo(1.35f));
        Assert.That(defaults.RainRippleStrength, Is.Zero);
        Assert.That(defaults.FogDistance, Is.EqualTo(360f));
        Assert.That(defaults.CapillaryNormalStrength, Is.EqualTo(0.22f));
        Assert.That(defaults.TroughAOStrength, Is.EqualTo(0.38f));
    }

    [Test]
    public void ApplyRuntimeBlend_UpdatesSurfaceAndMaterialWithoutRegeneratingSpectrum()
    {
        if (!SystemInfo.supportsComputeShaders ||
            !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBFloat) ||
            !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RFloat))
            Assert.Ignore("The FFT requires compute shaders and ARGBFloat/RFloat random writes.");

        ComputeShader spectrum = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        Assert.That(spectrum, Is.Not.Null);
        Shader shader = Shader.Find("Water/FFT Ocean");
        Assert.That(shader, Is.Not.Null);

        var ocean = new GameObject("F006 EditMode Ocean");
        Material material = null;
        try
        {
            material = new Material(shader);
            var surface = ocean.AddComponent<FFTOceanSurface>();
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            using var serialized = new SerializedObject(surface);
            serialized.FindProperty("rings").intValue = 32;
            serialized.FindProperty("sectors").intValue = 32;
            serialized.FindProperty("bands").GetArrayElementAtIndex(0).objectReferenceValue = band;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            band.PauseAutomaticSimulation = true;
            band.spectrumShader = spectrum;
            band.resolution = 16;
            const double targetTime = 0.375d;
            band.SimulateDeterministic(targetTime, foamWarmupSteps: 0);
            Assert.That(band.HasSpectrum, Is.True);
            Assert.That(band.SimulationTime, Is.EqualTo(targetTime));
            RenderTexture packedSpectrum = band.PackedSpectrum;
            Assert.That(packedSpectrum.IsCreated(), Is.True);

            float lengthScale = band.lengthScale;
            float windSpeed = band.primaryWind.windSpeed;
            OceanSpectrumPreset.ApplyRuntimeBlend(surface, from, to, 0.5f, material);

            Assert.That(surface.BandWeights, Is.EqualTo(new Vector4(1f, 0f, 3f, 0f)));
            Assert.That(material.GetFloat("_FoamOpacity"), Is.EqualTo(1f));
            Assert.That(material.GetFloat("_NormalStrength"), Is.EqualTo(1.25f));
            Assert.That(material.GetFloat("_RainRippleStrength"), Is.EqualTo(0.5f));
            Assert.That(material.GetFloat("_FogDistance"), Is.EqualTo(200f));
            Assert.That(material.GetFloat("_CapillaryNormalStrength"), Is.EqualTo(0.375f));
            Assert.That(material.GetFloat("_TroughAOStrength"), Is.EqualTo(0.5f));
            var properties = new MaterialPropertyBlock();
            ocean.GetComponent<MeshRenderer>().GetPropertyBlock(properties);
            Assert.That(properties.GetVector("_BandWeight"), Is.EqualTo(new Vector4(1f, 0f, 0f, 0f)));

            Assert.That(band.HasSpectrum, Is.True);
            Assert.That(band.SimulationTime, Is.EqualTo(targetTime));
            Assert.That(band.PackedSpectrum, Is.SameAs(packedSpectrum));
            Assert.That(packedSpectrum.IsCreated(), Is.True);
            Assert.That(band.lengthScale, Is.EqualTo(lengthScale));
            Assert.That(band.primaryWind.windSpeed, Is.EqualTo(windSpeed));
        }
        finally
        {
            Object.DestroyImmediate(material);
            Object.DestroyImmediate(ocean);
        }
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic, 13.5f, 160000f, 0.72f,
        1.10f, 0.92f, 0.72f, 0.58f, 0.64f, 1.28f, 0.24f, 0.42f, 0f, 420f)]
    [TestCase(BuiltInOceanProfile.CrystalShallows, 7.5f, 45000f, 0.55f,
        0.65f, 0.70f, 0.68f, 0.62f, 0.28f, 1.05f, 0.28f, 0.22f, 0f, 520f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 18f, 140000f, 0.36f,
        1.06f, 0.98f, 0.90f, 0.84f, 0.92f, 1.42f, 0.20f, 0.58f, 0.55f, 240f)]
    public void ApplyBuiltInProfile_SetsSpecifiedSeaState(BuiltInOceanProfile profile, float windSpeed, float fetch,
        float swell, float band0, float band1, float band2, float band3, float foam, float normal, float capillary,
        float troughAO, float rain, float fog)
    {
        OceanSpectrumPreset.ApplyBuiltInProfile(to, profile);

        Assert.That(to.primaryWind.windSpeed, Is.EqualTo(windSpeed));
        Assert.That(to.primaryWind.fetch, Is.EqualTo(fetch));
        Assert.That(to.primaryWind.swell, Is.EqualTo(swell));
        Assert.That(to.bandWeights, Is.EqualTo(new Vector4(band0, band1, band2, band3)));
        Assert.That(to.foamOpacity, Is.EqualTo(foam));
        Assert.That(to.normalStrength, Is.EqualTo(normal));
        Assert.That(to.capillaryNormalStrength, Is.EqualTo(capillary));
        Assert.That(to.troughAOStrength, Is.EqualTo(troughAO));
        Assert.That(to.rainRippleStrength, Is.EqualTo(rain));
        Assert.That(to.fogDistance, Is.EqualTo(fog));
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic, new float[] { 0.70f, 0.72f, 0.70f, 0.68f },
        new float[] { 0.24f, 0.18f, 0.09f, 0.05f }, 0.06f)]
    [TestCase(BuiltInOceanProfile.CrystalShallows, new float[] { 0.58f, 0.60f, 0.62f, 0.62f },
        new float[] { 0.10f, 0.08f, 0.04f, 0.02f }, 0.075f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, new float[] { 0.78f, 0.80f, 0.78f, 0.74f },
        new float[] { 0.34f, 0.26f, 0.14f, 0.08f }, 0.055f)]
    public void ApplyBuiltInProfile_SetsBandFoamWithoutReplacingWaveSettings(BuiltInOceanProfile profile,
        float[] bias, float[] addition, float decayRate)
    {
        using var serialized = new SerializedObject(to);
        SerializedProperty bands = serialized.FindProperty("bands");
        SerializedProperty firstBand = bands.GetArrayElementAtIndex(0);
        firstBand.FindPropertyRelative("lengthScale").floatValue = 200f;
        firstBand.FindPropertyRelative("foamPower").floatValue = 1.7f;
        serialized.ApplyModifiedPropertiesWithoutUndo();

        OceanSpectrumPreset.ApplyBuiltInProfile(to, profile);
        serialized.Update();

        Assert.That(bands.arraySize, Is.EqualTo(4));
        Assert.That(firstBand.FindPropertyRelative("lengthScale").floatValue, Is.EqualTo(200f));
        Assert.That(firstBand.FindPropertyRelative("foamPower").floatValue, Is.EqualTo(1.7f));
        for (int i = 0; i < bands.arraySize; i++)
        {
            SerializedProperty band = bands.GetArrayElementAtIndex(i);
            Assert.That(band.FindPropertyRelative("foamBias").floatValue, Is.EqualTo(bias[i]), $"Band {i} bias");
            Assert.That(band.FindPropertyRelative("foamAdd").floatValue, Is.EqualTo(addition[i]), $"Band {i} addition");
            Assert.That(band.FindPropertyRelative("foamDecayRate").floatValue, Is.EqualTo(decayRate), $"Band {i} decay");
        }
    }

    [Test]
    public void ApplyToSurface_OnlyUpdatesBandGeneratorsWhenExplicitlyRequested()
    {
        var ocean = new GameObject("F006 Preset Settings");
        try
        {
            ocean.SetActive(false);
            var surface = ocean.AddComponent<FFTOceanSurface>();
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            using var serialized = new SerializedObject(surface);
            serialized.FindProperty("bands").GetArrayElementAtIndex(0).objectReferenceValue = band;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            band.lengthScale = 100f;
            from.primaryWind.windSpeed = 21f;

            from.ApplyToSurface(surface);
            Assert.That(surface.BandWeights, Is.EqualTo(new Vector4(0f, 1f, 4f, 0f)));
            Assert.That(band.lengthScale, Is.EqualTo(100f));
            Assert.That(band.HasSpectrum, Is.False);

            from.ApplyToSurface(surface, applyBandGenerators: true);
            Assert.That(band.lengthScale, Is.EqualTo(256f));
            Assert.That(band.primaryWind.windSpeed, Is.EqualTo(21f));
            Assert.That(band.HasSpectrum, Is.False);
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [Test]
    public void FFTOceanSurface_OnEnableWithoutPresetPreservesSerializedBandWeights()
    {
        var ocean = new GameObject("F006 Legacy Weights");
        try
        {
            ocean.SetActive(false);
            var surface = ocean.AddComponent<FFTOceanSurface>();
            var weights = new Vector4(0.25f, 0f, 0.75f, 1.5f);
            using var serialized = new SerializedObject(surface);
            serialized.FindProperty("bandWeights").vector4Value = weights;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            ocean.SetActive(true);

            Assert.That(surface.SpectrumPreset, Is.Null);
            Assert.That(surface.BandWeights, Is.EqualTo(weights));
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }
}
