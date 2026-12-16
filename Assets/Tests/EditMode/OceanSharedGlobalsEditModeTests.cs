using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Water.Editor;
using Water.Ocean;

public sealed class OceanSharedGlobalsEditModeTests
{
    private const string SimulationTime = "_OceanSimulationTime";
    private const string WindDirection = "_OceanWindDirection";
    private const string MainDisplacement = "_OceanMainDisplacementTex";
    private const string MainWaveParams = "_OceanMainWaveParams";
    private const string WaveHeightScale = "_OceanWaveHeightScale";
    private const string WetnessParams = "_OceanWetnessGlobalParams";
    private const string CloudWindOffset = "_OceanCloudWindOffset";

    private static readonly string[] FloatGlobals =
    {
        SimulationTime, WaveHeightScale, "_OceanGlobalAtmosphereWeight",
        "_OceanGlobalFogDistance", "_OceanGlobalAmbientScale"
    };
    private static readonly string[] VectorGlobals =
    {
        WindDirection, MainWaveParams, WetnessParams, CloudWindOffset, "_OceanCloudParams0", "_OceanCloudParams1"
    };
    private static readonly string[] ColorGlobals =
    {
        "_OceanGlobalHorizonColor", "_OceanGlobalZenithColor", "_OceanGlobalFogColor",
        "_OceanCloudLightColor", "_OceanCloudShadowColor"
    };

    private readonly float[] previousFloats = new float[FloatGlobals.Length];
    private readonly Vector4[] previousVectors = new Vector4[VectorGlobals.Length];
    private readonly Color[] previousColors = new Color[ColorGlobals.Length];
    private Texture previousDisplacement;
    private Scene testScene;

    [SetUp]
    public void SaveGlobals()
    {
        previousDisplacement = Shader.GetGlobalTexture(MainDisplacement);
        for (int i = 0; i < FloatGlobals.Length; i++)
            previousFloats[i] = Shader.GetGlobalFloat(FloatGlobals[i]);
        for (int i = 0; i < VectorGlobals.Length; i++)
            previousVectors[i] = Shader.GetGlobalVector(VectorGlobals[i]);
        for (int i = 0; i < ColorGlobals.Length; i++)
            previousColors[i] = Shader.GetGlobalColor(ColorGlobals[i]);
    }

    [TearDown]
    public void RestoreGlobals()
    {
        if (testScene.IsValid())
        {
            EditorSceneManager.ClosePreviewScene(testScene);
            testScene = default;
        }

        Shader.SetGlobalTexture(MainDisplacement, previousDisplacement);
        for (int i = 0; i < FloatGlobals.Length; i++)
            Shader.SetGlobalFloat(FloatGlobals[i], previousFloats[i]);
        for (int i = 0; i < VectorGlobals.Length; i++)
            Shader.SetGlobalVector(VectorGlobals[i], previousVectors[i]);
        for (int i = 0; i < ColorGlobals.Length; i++)
            Shader.SetGlobalColor(ColorGlobals[i], previousColors[i]);
    }

    [TestCase(true, 0f, 1f)]
    [TestCase(false, -0.5f, -0.8660254f)]
    public void SurfacePublishesBandZeroWindFromTheSelectedDirection(bool useWindSpectrum, float x, float z)
    {
        var surface = CreateObject("Surface").AddComponent<FFTOceanSurface>();
        var band = CreateObject("Band 0").AddComponent<InitialSpectrumGenerator>();
        band.useWindSpectrum = useWindSpectrum;
        band.primaryWind = new InitialSpectrumGenerator.WindSpectrum { directionDegrees = 90f, windSpeed = 14f };
        band.directionDegrees = -120f;
        SetBands(surface, band);

        surface.RefreshSurfaceNow();

        Vector4 wind = Shader.GetGlobalVector(WindDirection);
        Assert.That(wind.x, Is.EqualTo(x).Within(1e-6f));
        Assert.That(wind.y, Is.EqualTo(z).Within(1e-6f));
        Assert.That(new Vector2(wind.x, wind.y).magnitude, Is.EqualTo(1f).Within(1e-6f));
        Assert.That(wind.z, Is.EqualTo(14f));
        Assert.That(wind.w, Is.Zero);
    }

    [Test]
    public void SurfacePublishesMainBandAndFallsBackToTheFirstReadyClock()
    {
        ComputeShader shader = LoadSpectrumShader();
        var surface = CreateObject("Surface").AddComponent<FFTOceanSurface>();
        var main = AddBand(CreateObject("Band 0"), shader);
        var other = AddBand(CreateObject("Band 1"), shader);
        main.gravity = 10f;
        main.scale = 2f;
        main.alpha = 0.01f;
        main.peakOmega = 1f;
        other.useWindSpectrum = true;
        other.primaryWind = new InitialSpectrumGenerator.WindSpectrum { scale = 4f, windSpeed = 16f, fetch = 200000f };
        main.SimulateDeterministic(2.25d);
        other.SimulateDeterministic(3.75d);
        SetBands(surface, main, other);
        surface.BandWeights = new Vector4(0.5f, 0.75f, 0f, 0f);

        surface.RefreshSurfaceNow();

        Assert.That(Shader.GetGlobalFloat(SimulationTime), Is.EqualTo(2.25f));
        Assert.That(Shader.GetGlobalTexture(MainDisplacement), Is.SameAs(main.DisplacementAndFoam));
        Assert.That(Shader.GetGlobalVector(MainWaveParams), Is.EqualTo(new Vector4(
            1f / main.GeneratedLengthScale, 0.5f / main.DisplacementAndFoam.width, 0.5f, 1f)));
        float mainVariance = main.EstimatedVariance;
        float otherVariance = other.EstimatedVariance;
        Assert.That(mainVariance, Is.GreaterThan(0f));
        Assert.That(otherVariance, Is.GreaterThan(0f));
        float combinedHeight = 2f * Mathf.Sqrt(mainVariance * 0.25f + otherVariance * 0.5625f);
        float otherHeight = 2f * Mathf.Sqrt(otherVariance * 0.5625f);
        Assert.That(Shader.GetGlobalFloat(WaveHeightScale),
            Is.EqualTo(Mathf.Max(0.35f, combinedHeight)).Within(1e-5f));

        SetBands(surface, null, other);
        surface.RefreshSurfaceNow();

        Assert.That(Shader.GetGlobalFloat(SimulationTime), Is.EqualTo(3.75f));
        Assert.That(Shader.GetGlobalTexture(MainDisplacement), Is.SameAs(Texture2D.blackTexture));
        Assert.That(Shader.GetGlobalVector(MainWaveParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalFloat(WaveHeightScale), Is.EqualTo(Mathf.Max(0.35f, otherHeight)).Within(1e-5f));

        // Scaling spectrum variance by 4x must scale wave height by sqrt(4) = 2x, not 4x (C-58).
        other.primaryWind.scale = 16f;
        other.Generate();
        other.SimulateDeterministic(3.75d);
        surface.RefreshSurfaceNow();
        Assert.That(other.EstimatedVariance, Is.EqualTo(otherVariance * 4f).Within(otherVariance * 1e-4f));
        Assert.That(Shader.GetGlobalFloat(WaveHeightScale),
            Is.EqualTo(Mathf.Max(0.35f, otherHeight * 2f)).Within(1e-4f));

        other.enabled = false;
        surface.RefreshSurfaceNow();

        Assert.That(Shader.GetGlobalFloat(SimulationTime), Is.Zero);
        Assert.That(Shader.GetGlobalFloat(WaveHeightScale), Is.EqualTo(0.35f));
    }

    [Test]
    public void SeekPublishesTheRequestedTimeAndSynchronizesAtmosphere()
    {
        ComputeShader shader = LoadSpectrumShader();
        GameObject ocean = CreateObject("Surface");
        var surface = ocean.AddComponent<FFTOceanSurface>();
        var band = AddBand(ocean, shader);
        var atmosphere = CreateObject("Atmosphere").AddComponent<OceanAtmosphereController>();
        AtmosphereProfileSettings settings = atmosphere.GetProfileSettings(atmosphere.ActiveProfile);
        atmosphere.SetCloudTime(1d);
        const double targetTime = 7.123456789d;

        // The probe can advance a generator on the surface even if no band slot is bound.
        Assert.That(OceanLookdevProbe.SeekOceanTo(surface, targetTime, foamWarmupSteps: 0), Is.True);

        Assert.That(band.SimulationTime, Is.EqualTo(targetTime));
        Assert.That(Shader.GetGlobalFloat(SimulationTime), Is.EqualTo((float)targetTime));
        Assert.That(Shader.GetGlobalVector(CloudWindOffset), Is.EqualTo(new Vector4(
            (float)(settings.cloudWindSpeed.x * targetTime), (float)(settings.cloudWindSpeed.y * targetTime),
            settings.cloudDetailWarp, settings.cloudHorizonFade)));
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic, 0.28f, 1f, 0f)]
    [TestCase(BuiltInOceanProfile.CrystalShallows, 0.14f, 0.85f, 0f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 0.55f, 1.35f, 0.85f)]
    public void AtmospherePublishesAndClearsWetness(BuiltInOceanProfile profile, float swell, float splash, float rain)
    {
        var atmosphere = CreateObject("Atmosphere").AddComponent<OceanAtmosphereController>();
        atmosphere.ApplyProfile(profile, applySceneLighting: false);
        OceanAtmosphereController.ClearGlobalOverrides();
        Assert.That(Shader.GetGlobalVector(WetnessParams), Is.EqualTo(Vector4.zero));

        atmosphere.ApplyCurrentGlobalsOnly();

        Assert.That(Shader.GetGlobalVector(WetnessParams), Is.EqualTo(new Vector4(0f, swell, splash, rain)));
        OceanAtmosphereController.ClearGlobalOverrides();
        Assert.That(Shader.GetGlobalVector(WetnessParams), Is.EqualTo(Vector4.zero));
    }

    [TestCase("CapillaryNormal", 1)]
    [TestCase("TroughAO", 4)]
    [TestCase("CloudShadow", 5)]
    [TestCase("PlanarReflection", 7)]
    [TestCase("Caustics", 6)]
    public void DebugViewRoundTripsLegacySubModes(string label, int baseMode)
    {
        int selection = FFTOceanShaderGUI.FindDebugView(label);
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((baseMode, 1)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, 1f), Is.EqualTo(selection));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, 0f), Is.EqualTo(baseMode));
    }

    [Test]
    public void DebugViewUsesTheRegisteredSubModeForBothDirections()
    {
        FieldInfo field = typeof(FFTOceanShaderGUI).GetField("DebugSubModes", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        var registry = ((string Label, int BaseMode, int SubMode)[])field.GetValue(null);
        var original = registry[0];
        int selection = FFTOceanShaderGUI.FindDebugView(original.Label);
        try
        {
            registry[0] = (original.Label, original.BaseMode, 2);
            Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((original.BaseMode, 2)));
            Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(original.BaseMode, 1.75f), Is.EqualTo(selection));
            Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(original.BaseMode, 1f), Is.EqualTo(original.BaseMode));
            Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(4, 99f), Is.EqualTo(4));
        }
        finally
        {
            registry[0] = original;
        }
    }

    private GameObject CreateObject(string name)
    {
        if (!testScene.IsValid())
            testScene = EditorSceneManager.NewPreviewScene();

        var gameObject = new GameObject(name);
        SceneManager.MoveGameObjectToScene(gameObject, testScene);
        return gameObject;
    }

    private static void SetBands(FFTOceanSurface surface, params InitialSpectrumGenerator[] bands)
    {
        using var serialized = new SerializedObject(surface);
        serialized.FindProperty("rings").intValue = 32;
        serialized.FindProperty("sectors").intValue = 32;
        SerializedProperty slots = serialized.FindProperty("bands");
        slots.arraySize = bands.Length;
        for (int i = 0; i < bands.Length; i++)
            slots.GetArrayElementAtIndex(i).objectReferenceValue = bands[i];
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static InitialSpectrumGenerator AddBand(GameObject owner, ComputeShader shader)
    {
        var band = owner.AddComponent<InitialSpectrumGenerator>();
        band.spectrumShader = shader;
        band.resolution = 16;
        band.PauseAutomaticSimulation = true;
        return band;
    }

    private static ComputeShader LoadSpectrumShader()
    {
        if (!SystemInfo.supportsComputeShaders
            || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBFloat)
            || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RFloat))
            Assert.Ignore("Compute shaders and random writes to ARGBFloat and RFloat are required.");

        var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        Assert.That(shader, Is.Not.Null);
        return shader;
    }
}
