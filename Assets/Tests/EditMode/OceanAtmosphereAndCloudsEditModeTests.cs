using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Water.Ocean;

public sealed class OceanAtmosphereAndCloudsEditModeTests
{
    private const string AtmosphereWeight = "_OceanGlobalAtmosphereWeight";
    private const string HorizonColor = "_OceanGlobalHorizonColor";
    private const string ZenithColor = "_OceanGlobalZenithColor";
    private const string FogColor = "_OceanGlobalFogColor";
    private const string FogDistance = "_OceanGlobalFogDistance";
    private const string AmbientScale = "_OceanGlobalAmbientScale";
    private const string CloudParams0 = "_OceanCloudParams0";
    private const string CloudParams1 = "_OceanCloudParams1";
    private const string WindOffset = "_OceanCloudWindOffset";
    private const string CloudLightColor = "_OceanCloudLightColor";
    private const string CloudShadowColor = "_OceanCloudShadowColor";
    private static readonly string[] FloatGlobals = { AtmosphereWeight, FogDistance, AmbientScale };
    private static readonly string[] VectorGlobals = { CloudParams0, CloudParams1, WindOffset };
    private static readonly string[] ColorGlobals = { HorizonColor, ZenithColor, FogColor, CloudLightColor, CloudShadowColor };

    private readonly float[] previousFloats = new float[FloatGlobals.Length];
    private readonly Vector4[] previousVectors = new Vector4[VectorGlobals.Length];
    private readonly Color[] previousColors = new Color[ColorGlobals.Length];
    private readonly List<GameObject> createdObjects = new List<GameObject>();
    private AmbientMode previousAmbientMode;
    private Color previousAmbientSkyColor;
    private Color previousAmbientEquatorColor;
    private Color previousAmbientGroundColor;
    private float previousAmbientIntensity;

    [SetUp]
    public void SetUp()
    {
        for (int i = 0; i < FloatGlobals.Length; i++)
            previousFloats[i] = Shader.GetGlobalFloat(FloatGlobals[i]);
        for (int i = 0; i < VectorGlobals.Length; i++)
            previousVectors[i] = Shader.GetGlobalVector(VectorGlobals[i]);
        for (int i = 0; i < ColorGlobals.Length; i++)
            previousColors[i] = Shader.GetGlobalColor(ColorGlobals[i]);

        previousAmbientMode = RenderSettings.ambientMode;
        previousAmbientSkyColor = RenderSettings.ambientSkyColor;
        previousAmbientEquatorColor = RenderSettings.ambientEquatorColor;
        previousAmbientGroundColor = RenderSettings.ambientGroundColor;
        previousAmbientIntensity = RenderSettings.ambientIntensity;
    }

    [TearDown]
    public void TearDown()
    {
        for (int i = createdObjects.Count - 1; i >= 0; i--)
        {
            if (createdObjects[i] != null)
                Object.DestroyImmediate(createdObjects[i]);
        }
        createdObjects.Clear();

        RenderSettings.ambientMode = previousAmbientMode;
        RenderSettings.ambientSkyColor = previousAmbientSkyColor;
        RenderSettings.ambientEquatorColor = previousAmbientEquatorColor;
        RenderSettings.ambientGroundColor = previousAmbientGroundColor;
        RenderSettings.ambientIntensity = previousAmbientIntensity;

        for (int i = 0; i < FloatGlobals.Length; i++)
            Shader.SetGlobalFloat(FloatGlobals[i], previousFloats[i]);
        for (int i = 0; i < VectorGlobals.Length; i++)
            Shader.SetGlobalVector(VectorGlobals[i], previousVectors[i]);
        for (int i = 0; i < ColorGlobals.Length; i++)
            Shader.SetGlobalColor(ColorGlobals[i], previousColors[i]);
    }

    [Test]
    public void BuiltInProfiles_FollowSunAndCloudMatrix()
    {
        var golden = OceanAtmosphereController.CreateBuiltInProfile(BuiltInOceanProfile.GoldenCinematic);
        var crystal = OceanAtmosphereController.CreateBuiltInProfile(BuiltInOceanProfile.CrystalShallows);
        var storm = OceanAtmosphereController.CreateBuiltInProfile(BuiltInOceanProfile.NordicStorm);
        Assert.That(golden.sunPitchDegrees, Is.InRange(6f, 9f));
        Assert.That(crystal.sunPitchDegrees, Is.InRange(28f, 36f));
        Assert.That(storm.sunPitchDegrees, Is.InRange(8f, 16f));
        Assert.That(storm.cloudCoverage, Is.GreaterThan(golden.cloudCoverage));
        Assert.That(golden.cloudCoverage, Is.GreaterThan(crystal.cloudCoverage));
        Assert.That(storm.cloudShadowStrength, Is.GreaterThan(golden.cloudShadowStrength));
        Assert.That(golden.cloudShadowStrength, Is.GreaterThan(crystal.cloudShadowStrength));
        foreach (var settings in new[] { golden, crystal, storm })
        {
            Assert.That(settings.cloudCoverage, Is.InRange(0f, 1f));
            Assert.That(settings.cloudShadowStrength, Is.InRange(0f, 1f));
            Assert.That(settings.cloudDensity, Is.InRange(0f, 3f));
        }
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic)]
    [TestCase(BuiltInOceanProfile.CrystalShallows)]
    [TestCase(BuiltInOceanProfile.NordicStorm)]
    public void ApplyProfile_PushesAllGlobalsAndSceneLighting(BuiltInOceanProfile profile)
    {
        var controller = CreateController(out Light sun);
        var settings = OceanAtmosphereController.CreateBuiltInProfile(profile);
        controller.ApplyProfile(profile);

        Assert.That(Shader.GetGlobalFloat(AtmosphereWeight), Is.EqualTo(1f));
        AssertColorClose(Shader.GetGlobalColor(HorizonColor), OceanAtmosphereController.SrgbToShaderLinear(settings.horizonColor));
        AssertColorClose(Shader.GetGlobalColor(ZenithColor), OceanAtmosphereController.SrgbToShaderLinear(settings.zenithColor));
        AssertColorClose(Shader.GetGlobalColor(FogColor), OceanAtmosphereController.SrgbToShaderLinear(settings.fogColor));
        Assert.That(Shader.GetGlobalFloat(FogDistance), Is.EqualTo(settings.fogDistance));
        Assert.That(Shader.GetGlobalFloat(AmbientScale), Is.EqualTo(settings.ambientScale));
        Assert.That(Shader.GetGlobalVector(CloudParams0), Is.EqualTo(new Vector4(settings.cloudWeight,
            settings.cloudCoverage, settings.cloudDensity, settings.cloudAltitude)));
        Assert.That(Shader.GetGlobalVector(CloudParams1), Is.EqualTo(new Vector4(settings.cloudScale,
            settings.cloudSoftness, settings.cloudShadowStrength, settings.cloudSilverLining)));
        Assert.That(Shader.GetGlobalVector(WindOffset), Is.EqualTo(new Vector4(0f, 0f,
            settings.cloudDetailWarp, settings.cloudHorizonFade)));
        Color lightColor = OceanAtmosphereController.SrgbToShaderLinear(settings.cloudLightColor);
        lightColor.a = settings.cloudMultiScatter;
        Color shadowColor = OceanAtmosphereController.SrgbToShaderLinear(settings.cloudShadowColor);
        shadowColor.a = settings.cloudPhaseG;
        AssertColorClose(Shader.GetGlobalColor(CloudLightColor), lightColor);
        AssertColorClose(Shader.GetGlobalColor(CloudShadowColor), shadowColor);

        Quaternion expectedRotation = Quaternion.Euler(settings.sunPitchDegrees, settings.sunYawDegrees, 0f);
        Assert.That(Quaternion.Angle(sun.transform.rotation, expectedRotation), Is.LessThan(0.05f));
        AssertColorClose(sun.color, OceanAtmosphereController.LinearToUnityColor(settings.sunColor));
        Assert.That(sun.intensity, Is.EqualTo(settings.sunIntensity));
        Assert.That(RenderSettings.ambientMode, Is.EqualTo(AmbientMode.Trilight));
        AssertColorClose(RenderSettings.ambientSkyColor, OceanAtmosphereController.LinearToUnityColor(settings.ambientSkyColor));
        AssertColorClose(RenderSettings.ambientEquatorColor, OceanAtmosphereController.LinearToUnityColor(settings.ambientEquatorColor));
        AssertColorClose(RenderSettings.ambientGroundColor, OceanAtmosphereController.LinearToUnityColor(settings.ambientGroundColor));
        Assert.That(RenderSettings.ambientIntensity, Is.EqualTo(settings.ambientScale));
    }

    private static void AssertColorClose(Color actual, Color expected, float tolerance = 1e-4f)
    {
        Assert.That(actual.r, Is.EqualTo(expected.r).Within(tolerance));
        Assert.That(actual.g, Is.EqualTo(expected.g).Within(tolerance));
        Assert.That(actual.b, Is.EqualTo(expected.b).Within(tolerance));
        Assert.That(actual.a, Is.EqualTo(expected.a).Within(tolerance));
    }

    [Test]
    public void ResetProfilesToBuiltInDefaults_RestoresProfilesAndOnlyPushesActiveGlobals()
    {
        var controller = CreateController(out Light sun);
        const BuiltInOceanProfile activeProfile = BuiltInOceanProfile.CrystalShallows;
        controller.ApplyProfile(activeProfile, applySceneLighting: false);
        sun.intensity = 1.5f;
        Color ambientSky = RenderSettings.ambientSkyColor;
        const float overriddenScale = 0.002f;
        var serialized = new SerializedObject(controller);
        foreach (string fieldName in new[] { "goldenCinematic", "crystalShallows", "nordicStorm" })
            serialized.FindProperty(fieldName).FindPropertyRelative("cloudScale").floatValue = overriddenScale;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        controller.ApplyCurrentGlobalsOnly();
        Assert.That(Shader.GetGlobalVector(CloudParams1).x, Is.EqualTo(overriddenScale));

        controller.ResetProfilesToBuiltInDefaults();

        foreach (var profile in new[]
                 {
                     BuiltInOceanProfile.GoldenCinematic, BuiltInOceanProfile.CrystalShallows, BuiltInOceanProfile.NordicStorm
                 })
            Assert.That(controller.GetProfileSettings(profile),
                Is.EqualTo(OceanAtmosphereController.CreateBuiltInProfile(profile)), profile.ToString());

        var crystal = OceanAtmosphereController.CreateBuiltInProfile(activeProfile);
        Assert.That(Shader.GetGlobalVector(CloudParams1), Is.EqualTo(new Vector4(crystal.cloudScale,
            crystal.cloudSoftness, crystal.cloudShadowStrength, crystal.cloudSilverLining)));
        Assert.That(sun.intensity, Is.EqualTo(1.5f));
        Assert.That(RenderSettings.ambientSkyColor, Is.EqualTo(ambientSky));
    }

    [Test]
    public void SetCloudTime_RepeatedSeekAndProfileSwitchUseSameTime()
    {
        const double seconds = 4.125d;
        var controller = CreateController(out _);
        controller.SetCloudTime(seconds);
        var firstOffset = Shader.GetGlobalVector(WindOffset);
        controller.SetCloudTime(12d);
        Assert.That(Shader.GetGlobalVector(WindOffset), Is.Not.EqualTo(firstOffset));
        controller.SetCloudTime(seconds);
        Assert.That(Shader.GetGlobalVector(WindOffset), Is.EqualTo(firstOffset));

        const BuiltInOceanProfile profile = BuiltInOceanProfile.NordicStorm;
        controller.ApplyProfile(profile, applySceneLighting: false);
        var settings = controller.GetProfileSettings(profile);
        Assert.That(Shader.GetGlobalVector(WindOffset), Is.EqualTo(new Vector4(
            (float)(settings.cloudWindSpeed.x * seconds), (float)(settings.cloudWindSpeed.y * seconds),
            settings.cloudDetailWarp, settings.cloudHorizonFade)));
    }

    [Test]
    public void ClearGlobalOverrides_AndDisableRestoreLegacyFallback()
    {
        var controller = CreateController(out _);
        Assert.That(Shader.GetGlobalFloat(AtmosphereWeight), Is.EqualTo(1f));
        Assert.That(Shader.GetGlobalVector(CloudParams0).x, Is.Positive);

        OceanAtmosphereController.ClearGlobalOverrides();
        Assert.That(Shader.GetGlobalFloat(AtmosphereWeight), Is.Zero);
        Assert.That(Shader.GetGlobalVector(CloudParams0), Is.EqualTo(Vector4.zero));

        controller.ApplyCurrentGlobalsOnly();
        controller.enabled = false;
        Assert.That(Shader.GetGlobalFloat(AtmosphereWeight), Is.Zero);
        Assert.That(Shader.GetGlobalVector(CloudParams0), Is.EqualTo(Vector4.zero));
    }

    [Test]
    public void EditMode_AppliesLightingAndMaterialOnlyOnExplicitRequest()
    {
        var controller = CreateController(out Light sun);
        sun.intensity = 1.5f;
        var surfaceObject = TrackObject(new GameObject("Test Ocean"));
        surfaceObject.SetActive(false);
        var surface = surfaceObject.AddComponent<FFTOceanSurface>();
        var preset = ScriptableObject.CreateInstance<OceanSpectrumPreset>();
        var material = new Material(Shader.Find("Water/FFT Ocean"));
        try
        {
            OceanSpectrumPreset.ApplyBuiltInProfile(preset, BuiltInOceanProfile.NordicStorm);
            var renderer = surfaceObject.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            var serialized = new SerializedObject(controller);
            serialized.FindProperty("oceanSurface").objectReferenceValue = surface;
            serialized.FindProperty("nordicStormPreset").objectReferenceValue = preset;
            serialized.FindProperty("activeProfile").intValue = (int)BuiltInOceanProfile.NordicStorm;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            controller.enabled = false;
            controller.enabled = true;

            Assert.That(sun.intensity, Is.EqualTo(1.5f));
            Assert.That(surface.BandWeights, Is.EqualTo(Vector4.one));
            Assert.That(material.GetFloat("_RainRippleStrength"), Is.Zero);
            Assert.That(controller.GetSpectrumPreset(BuiltInOceanProfile.NordicStorm), Is.SameAs(preset));

            controller.ApplyProfile(BuiltInOceanProfile.NordicStorm, applyOceanMaterial: false);
            Assert.That(sun.intensity, Is.EqualTo(0.95f));
            Assert.That(surface.BandWeights, Is.EqualTo(preset.bandWeights));
            Assert.That(material.GetFloat("_RainRippleStrength"), Is.Zero);

            controller.ApplyProfile(BuiltInOceanProfile.NordicStorm);
            Assert.That(renderer.sharedMaterial, Is.SameAs(material));
            Assert.That(material.GetFloat("_RainRippleStrength"), Is.EqualTo(preset.rainRippleStrength));
        }
        finally
        {
            Object.DestroyImmediate(material);
            Object.DestroyImmediate(preset);
        }
    }

    [Test]
    public void NightProfile_KeepsGlobalsFiniteAndShadersLoadWithinVariantBudget()
    {
        var controller = CreateController(out Light sun);
        var serialized = new SerializedObject(controller);
        var storm = serialized.FindProperty("nordicStorm");
        storm.FindPropertyRelative("sunIntensity").floatValue = 0f;
        storm.FindPropertyRelative("ambientScale").floatValue = 0f;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        controller.ApplyProfile(BuiltInOceanProfile.NordicStorm);

        Assert.That(sun.intensity, Is.Zero);
        Assert.That(Shader.GetGlobalFloat(AmbientScale), Is.Zero);
        foreach (string property in FloatGlobals)
            AssertFiniteNonNegative(Shader.GetGlobalFloat(property), property);
        foreach (string property in VectorGlobals)
            AssertFiniteNonNegative(Shader.GetGlobalVector(property), property);
        foreach (string property in ColorGlobals)
            AssertFiniteNonNegative(Shader.GetGlobalColor(property), property);

        AssertShaderVariantBudget("Water/FFT Ocean", 2048);
        AssertShaderVariantBudget("Water/FFT Ocean Sky", 4);
    }

    private GameObject TrackObject(GameObject instance)
    {
        createdObjects.Add(instance);
        return instance;
    }

    private OceanAtmosphereController CreateController(out Light sun)
    {
        var controller = TrackObject(new GameObject("Test Atmosphere")).AddComponent<OceanAtmosphereController>();
        sun = TrackObject(new GameObject("Test Sun")).AddComponent<Light>();
        sun.type = LightType.Directional;
        var serialized = new SerializedObject(controller);
        serialized.FindProperty("sunLight").objectReferenceValue = sun;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return controller;
    }

    private static void AssertFiniteNonNegative(float value, string property)
    {
        Assert.That(float.IsNaN(value) || float.IsInfinity(value), Is.False, property);
        Assert.That(value, Is.GreaterThanOrEqualTo(0f), property);
    }

    private static void AssertFiniteNonNegative(Vector4 value, string property)
    {
        for (int i = 0; i < 4; i++)
            AssertFiniteNonNegative(value[i], property);
    }

    private static void AssertShaderVariantBudget(string name, int budget)
    {
        Shader shader = Shader.Find(name);
        Assert.That(shader, Is.Not.Null, name);
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, name);

        int passVariants = 1;
        foreach (string line in File.ReadLines(AssetDatabase.GetAssetPath(shader)))
        {
            string[] tokens = line.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 1 && tokens[0] == "ENDHLSL")
            {
                Assert.That(passVariants, Is.LessThanOrEqualTo(budget), name);
                passVariants = 1;
            }
            if (tokens.Length < 3 || tokens[0] != "#pragma")
                continue;
            if (tokens[1].StartsWith("shader_feature", System.StringComparison.Ordinal))
                passVariants *= Mathf.Max(2, tokens.Length - 2);
            else if (tokens[1].StartsWith("multi_compile", System.StringComparison.Ordinal))
                passVariants *= tokens.Length - 2;
        }
    }
}
