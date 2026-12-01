using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Water.Ocean;

public sealed class OceanSpectrumPresetEditModeTests
{
    private OceanSpectrumPreset from;
    private OceanSpectrumPreset to;

    [SetUp]
    public void SetUp()
    {
        from = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        from.bandWeights = new Vector4(-2f, 1f, 4f, -3f);
        from.foamOpacity = 0.5f;
        from.normalStrength = 0.75f;
        from.rainRippleStrength = 0f;
        from.fogDistance = 100f;

        to = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        to.bandWeights = new Vector4(4f, -3f, 2f, -1f);
        to.foamOpacity = 1.5f;
        to.normalStrength = 1.75f;
        to.rainRippleStrength = 1f;
        to.fogDistance = 300f;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(to);
        Object.DestroyImmediate(from);
    }

    [TestCase(-1f, 0f, 1f, 4f, 0.5f, 0.75f, 0f, 100f)]
    [TestCase(0f, 0f, 1f, 4f, 0.5f, 0.75f, 0f, 100f)]
    [TestCase(0.5f, 1f, 0f, 3f, 1f, 1.25f, 0.5f, 200f)]
    [TestCase(1f, 4f, 0f, 2f, 1.5f, 1.75f, 1f, 300f)]
    [TestCase(2f, 4f, 0f, 2f, 1.5f, 1.75f, 1f, 300f)]
    public void EvaluateBlend_ClampsTimeAndInterpolatedWeights(float t, float x, float y, float z,
        float foam, float normal, float rain, float fog)
    {
        var state = OceanSpectrumPreset.EvaluateBlend(from, to, t);

        Assert.That(state.BandWeights, Is.EqualTo(new Vector4(x, y, z, 0f)));
        Assert.That(state.FoamOpacity, Is.EqualTo(foam));
        Assert.That(state.NormalStrength, Is.EqualTo(normal));
        Assert.That(state.RainRippleStrength, Is.EqualTo(rain));
        Assert.That(state.FogDistance, Is.EqualTo(fog));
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
