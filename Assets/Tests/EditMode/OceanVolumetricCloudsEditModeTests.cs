using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanVolumetricCloudsEditModeTests
{
    // The EditMode assembly references Water.Runtime, but has no direct URP or SRP Core reference.
    private static readonly Assembly Runtime = typeof(OceanAtmosphereController).Assembly;
    private static readonly Type Feature = Runtime.GetType("Water.Ocean.OceanVolumetricCloudsRendererFeature", true);
    private static readonly Type AtmosphereFeature = Runtime.GetType("Water.Ocean.OceanAtmosphereRendererFeature", true);
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const string Weight = "_OceanVolumetricCloudWeight";
    private const string DebugMode = "_OceanCloudDebugMode";
    private const string ShadowParams = "_OceanCloudShadowParams";
    private const string EnvMap = "_OceanSkyEnvMap";
    private const string EnvParams = "_OceanSkyEnvParams";
    private const string Wind = "_OceanWindDirection";
    private const string CloudWind = "_OceanVolCloudWindOffset";

    private static readonly string[] FloatGlobals =
    {
        Weight, DebugMode, "_OceanVolCloudCameraReady", "_OceanCloudDebugCirrusOverride",
        "_OceanPhysAtmosphereWeight", "_OceanSkyDebugMode", "_OceanGlobalAtmosphereWeight",
        "_OceanGlobalFogDistance", "_OceanGlobalAmbientScale"
    };
    private static readonly string[] VectorGlobals =
    {
        ShadowParams, EnvParams, Wind, CloudWind, "_OceanCloudWindOffset", "_OceanCloudBufferSize",
        "_OceanCloudCameraPosition", "_OceanVolCloudLayerParams", "_OceanVolCloudCirrusParams",
        "_OceanVolCloudLightParams", "_OceanAtmoRayleighMie", "_OceanAtmoFogParams",
        "_OceanAtmoSkyTint", "_OceanAtmoNightColor", "_OceanAtmoSunDirection", "_OceanAerialParams",
        "_OceanGlobalHorizonColor", "_OceanGlobalZenithColor", "_OceanGlobalFogColor", "_OceanCloudParams0",
        "_OceanCloudParams1", "_OceanCloudLightColor", "_OceanCloudShadowColor", "_OceanWetnessGlobalParams"
    };
    private static readonly string[] TextureGlobals =
    {
        EnvMap, "_OceanCloudShadowMap", "_OceanCloudColor", "_OceanCloudDepthSteps", "_OceanCloudDebugWeatherMap",
        "_OceanCloudDebugCirrusMap", "_OceanTransmittanceLut", "_OceanMultiScatterLut", "_OceanSkyViewLut",
        "_OceanAerialPerspectiveLut", "_CameraDepthTexture"
    };
    private static readonly string[] MatrixGlobals = { "_OceanCloudShadowMatrix", "_OceanCloudInvViewProj" };
    private readonly List<Object> created = new List<Object>();
    private float[] floats;
    private Vector4[] vectors;
    private Texture[] textures;
    private Matrix4x4[] matrices;
    private object savedClouds, savedAtmosphere;
    private OceanAtmosphereController savedController;

    [SetUp]
    public void SaveGlobals()
    {
        floats = FloatGlobals.Select(Shader.GetGlobalFloat).ToArray();
        vectors = VectorGlobals.Select(Shader.GetGlobalVector).ToArray();
        textures = TextureGlobals.Select(Shader.GetGlobalTexture).ToArray();
        matrices = MatrixGlobals.Select(Shader.GetGlobalMatrix).ToArray();
        savedClouds = Feature.GetProperty("ActiveInstance", Static).GetValue(null);
        savedAtmosphere = AtmosphereFeature.GetProperty("ActiveInstance", Static).GetValue(null);
        savedController = OceanAtmosphereController.ActiveController;
    }

    [TearDown]
    public void RestoreGlobals()
    {
        for (int i = created.Count - 1; i >= 0; --i)
        {
            Object instance = created[i];
            if (instance is IDisposable disposable)
                disposable.Dispose();
            if (instance != null)
                Object.DestroyImmediate(instance);
        }
        created.Clear();

        Feature.GetProperty("ActiveInstance", Static).SetValue(null, savedClouds);
        AtmosphereFeature.GetProperty("ActiveInstance", Static).SetValue(null, savedAtmosphere);
        typeof(OceanAtmosphereController).GetProperty(nameof(OceanAtmosphereController.ActiveController))
            .SetValue(null, savedController);
        for (int i = 0; i < FloatGlobals.Length; ++i)
            Shader.SetGlobalFloat(FloatGlobals[i], floats[i]);
        for (int i = 0; i < VectorGlobals.Length; ++i)
            Shader.SetGlobalVector(VectorGlobals[i], vectors[i]);
        for (int i = 0; i < TextureGlobals.Length; ++i)
            Shader.SetGlobalTexture(TextureGlobals[i], textures[i]);
        for (int i = 0; i < MatrixGlobals.Length; ++i)
            Shader.SetGlobalMatrix(MatrixGlobals[i], matrices[i]);
    }

    [TestCase("OceanCloudNoiseBake.compute", "CS_BakeShape3D CS_BakeDetail3D CS_BakeWeather2D")]
    [TestCase("OceanVolumetricClouds.compute",
        "CS_CloudShadow CS_BlurCloudShadow CS_RaymarchClouds CS_ReprojectClouds CS_CompositeEnvMap")]
    public void KernelsAreIndependentAndUseUtf8WithoutBom(string fileName, string expected)
    {
        string source = ReadShader(fileName);
        Assert.That(source, Does.Not.Match(@"(?m)^\s*#\s*include\b"));
        Assert.That(Regex.Matches(source, @"(?m)^\s*#pragma\s+kernel\s+(\w+)").Cast<Match>()
            .Select(match => match.Groups[1].Value), Is.EqualTo(expected.Split(' ')));
    }

    [TestCase("FFTOcean.shader", 11, 2048, 4, 1)]
    [TestCase("FFTOceanSky.shader", 3, 1, 0, 1)]
    [TestCase("FFTOceanAtmosphere.hlsl", 0, 1, 0, 0)]
    [TestCase("OceanCloudComposite.shader", 3, 1, 0, 1)]
    [TestCase("OceanCoastalSurface.shader", 17, 16, 1, 5)]
    [TestCase("OceanSprayAndMist.shader", 3, 1, 0, 1)]
    public void ShaderKeepsVariantPassAndSamplerContracts(string fileName, int pragmas, int variants,
        int samplers, int passes)
    {
        string source = ReadShader(fileName);
        Assert.That(Regex.Matches(source, @"(?m)^\s*#pragma\b").Count, Is.EqualTo(pragmas));
        Assert.That(Regex.Matches(source, @"\bSAMPLER\s*\(").Count, Is.EqualTo(samplers));
        Assert.That(Regex.Matches(source, @"(?m)^\s*Pass\s*(?:\r?\n\s*)?\{").Count, Is.EqualTo(passes));
        int maxVariants = Regex.Matches(source, @"\bHLSLPROGRAM\b([\s\S]*?)\bENDHLSL\b").Cast<Match>()
            .Select(block => VariantCount(block.Groups[1].Value)).DefaultIfEmpty(1).Max();
        Assert.That(maxVariants, Is.EqualTo(variants));
        if (fileName == "OceanCloudComposite.shader")
        {
            Assert.That(source, Does.Contain("#pragma target 3.5").And.Contain("Blend One SrcAlpha"));
            Assert.That(source, Does.Not.Match(@"#pragma\s+(?:shader_feature|multi_compile)"));
        }
    }

    [TestCase("OceanCloudComposite")]
    [TestCase("OceanCoastalSurface")]
    [TestCase("OceanSprayAndMist")]
    [TestCase("FFTOcean")]
    [TestCase("FFTOceanSky")]
    public void CloudConsumersImportWithoutShaderErrors(string fileName)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shader/" + fileName + ".shader");
        Assert.That(shader, Is.Not.Null);
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
    }

    [Test]
    public void FeatureUsesFrozenUrpOffsets()
    {
        var feature = Track(ScriptableObject.CreateInstance(Feature));
        Assert.That(Convert.ToInt32(Field(feature, "shadowAndEnvPassEvent")), Is.EqualTo(247));
        Assert.That(Convert.ToInt32(Field(feature, "compositePassEvent")), Is.EqualTo(402));
    }

    [Test]
    public void ShadowProjectionIsTexelAlignedAndInvertibleAtZenith()
    {
        var cameraPosition = new Vector3(34.6f, 12f, 42.3f);
        object[] args = { cameraPosition, Vector3.up, null, null, null };
        var matrix = (Matrix4x4)Feature.GetMethod("BuildCloudShadowMatrix", Static).Invoke(null, args);
        var center = (Vector3)args[2];
        var right = (Vector3)args[3];
        var up = (Vector3)args[4];
        const float halfExtent = 2600f;
        const float texel = 2f * halfExtent / 512f;
        Assert.That(Mathf.Abs(Vector3.Dot(center - cameraPosition, right)), Is.LessThanOrEqualTo(texel * 0.5f));
        Assert.That(Mathf.Abs(Vector3.Dot(center - cameraPosition, up)), Is.LessThanOrEqualTo(texel * 0.5f));
        Vector3 projected = matrix.MultiplyPoint3x4(center + right * (0.8f * halfExtent) + up * (-0.3f * halfExtent));
        Assert.That(projected.x, Is.EqualTo(0.8f).Within(1e-5f));
        Assert.That(projected.y, Is.EqualTo(-0.3f).Within(1e-5f));
        Assert.That(projected.z, Is.EqualTo(0.5f).Within(1e-5f));
    }

    [Test]
    public void GpuCloudsBakeOnceReprojectDeterministicallyAndReleaseTargets()
    {
        if (!SystemInfo.supportsAsyncGPUReadback || !(bool)Feature.GetMethod("SupportsCloudTextures", Static).Invoke(null, null))
            Assert.Ignore("This test requires cloud UAV formats and GPU readback.");

        var controller = CreateController();
        var camera = Track(new GameObject("E11 camera")).AddComponent<Camera>();
        camera.enabled = false;
        camera.transform.position = new Vector3(0f, 12f, 0f);
        camera.transform.rotation = Quaternion.Euler(-30f, 15f, 0f);
        camera.aspect = 127f / 71f;
        Vector3 sun = (new Vector3(0.2f, 0.8f, -0.5f)).normalized;
        Shader.SetGlobalVector("_OceanAtmoSunDirection", new Vector4(sun.x, sun.y, sun.z, 1f));

        var atmosphere = Track(ScriptableObject.CreateInstance(AtmosphereFeature));
        Assert.That(Call(atmosphere, "RefreshLutsImmediate", sun, 12f), Is.True);
        var baseEnv = (RenderTexture)AtmosphereFeature.GetProperty("BaseSkyEnvMap", Instance).GetValue(atmosphere);
        var cloud = Track(ScriptableObject.CreateInstance(Feature));

        Assert.That(Call(cloud, "RefreshCloudsImmediate", camera, sun), Is.True);
        Assert.That(Call(cloud, "RefreshCloudsImmediate", camera, sun), Is.True);
        Assert.That(Counter(cloud, "NoiseBakeCount"), Is.EqualTo(1));
        Assert.That(Counter(cloud, "ShadowDispatchCount"), Is.EqualTo(2));
        Assert.That(Counter(cloud, "EnvCompositeCount"), Is.EqualTo(2));

        var shape = Target(cloud, "shapeNoise3D", 128, 128, GraphicsFormat.R8G8B8A8_UNorm, depth: 128);
        var detail = Target(cloud, "detailNoise3D", 32, 32, GraphicsFormat.R8G8B8A8_UNorm, depth: 32);
        var weather = Target(cloud, "weatherMap2D", 256, 256, GraphicsFormat.R8G8B8A8_UNorm);
        var shadowTemp = Target(cloud, "cloudShadowTemp", 512, 512, GraphicsFormat.R16G16_SFloat);
        var shadow = Target(cloud, "cloudShadowMap", 512, 512, GraphicsFormat.R16G16_SFloat);
        var env = Target(cloud, "cloudSkyEnvMap", 128, 128, GraphicsFormat.R16G16B16A16_SFloat, mips: 5);
        Assert.That(shape.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
        Assert.That(detail.filterMode, Is.EqualTo(FilterMode.Trilinear));
        Assert.That(Shader.GetGlobalTexture("_OceanCloudShadowMap"), Is.SameAs(shadow));
        Assert.That(Shader.GetGlobalVector(ShadowParams).y, Is.EqualTo(1f));
        Assert.That(Shader.GetGlobalTexture(EnvMap), Is.SameAs(env));
        Assert.That(Shader.GetGlobalVector(EnvParams).y, Is.EqualTo(1f));
        Assert.That(Shader.GetGlobalVector(EnvParams).z, Is.EqualTo(4f));
        Assert.That(env, Is.Not.SameAs(baseEnv));

        AssertNoiseVaries(shape);
        AssertNoiseVaries(detail);
        AssertNoiseVaries(weather);
        Assert.That(ReadPairs(shadowTemp, maxR: 1f).Min(), Is.LessThan(0.99f));
        Assert.That(ReadPairs(shadow, maxR: 1f).Min(), Is.LessThan(0.99f));
        ReadColors(env, 0, 1f);
        ReadColors(env, 4, 1f);

        DispatchFrame(cloud, camera);
        var color = HandleTarget(Field(cloud, "raymarchBuffer"));
        var depth = HandleTarget(Field(cloud, "depthStepsBuffer"));
        Assert.That(color.width, Is.EqualTo(64));
        Assert.That(color.height, Is.EqualTo(36));
        Assert.That(color.graphicsFormat, Is.EqualTo(GraphicsFormat.R16G16B16A16_SFloat));
        Assert.That(depth.graphicsFormat, Is.EqualTo(GraphicsFormat.R16G16_SFloat));
        var first = ReadColors(color, 0, 1f);
        var colorHistory = (Array)Field(cloud, "historyColor");
        var depthHistory = (Array)Field(cloud, "historyDepth");
        Assert.That(ReadColors(HandleTarget(colorHistory.GetValue(1)), 0, 1f), Is.EqualTo(first));
        Assert.That(ReadPairs(HandleTarget(depthHistory.GetValue(1)), maxG: 1f), Is.EqualTo(ReadPairs(depth, maxG: 1f)));
        Assert.That(first.Min(pixel => pixel.a), Is.LessThan(0.99f));
        AssertCompositeProtectsForeground((Material)Field(cloud, "compositeMaterial"));

        OceanLookdevProbe.ResetTemporalHistory(camera);
        Assert.That(Field(cloud, "historyValid"), Is.False);
        DispatchFrame(cloud, camera);
        Assert.That(ReadColors(HandleTarget(colorHistory.GetValue(0)), 0, 1f), Is.EqualTo(first));
        Assert.That(Counter(cloud, "RaymarchDispatchCount"), Is.EqualTo(2));

        Feature.GetField("previousFrameTime", Instance).SetValue(cloud, Time.realtimeSinceStartup);
        DispatchFrame(cloud, camera);
        float[] sparse = ReadPairs(depth, maxG: 1f, minG: -1f);
        int traced = Enumerable.Range(0, sparse.Length / 2).Count(i => sparse[2 * i + 1] >= 0f);
        Assert.That(traced, Is.EqualTo(color.width * color.height / 16));
        ReadColors(HandleTarget(colorHistory.GetValue(1)), 0, 1f);
        ReadPairs(HandleTarget(depthHistory.GetValue(1)), maxG: 1f);

        controller.UseVolumetricClouds = false;
        Assert.That(Call(cloud, "RefreshCloudsImmediate", camera, sun), Is.False);
        Assert.That(Shader.GetGlobalVector(ShadowParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalTexture(EnvMap), Is.SameAs(baseEnv));
        Assert.That(Shader.GetGlobalVector(EnvParams).y, Is.Zero);

        Shader.SetGlobalFloat(DebugMode, 4f);
        Shader.SetGlobalFloat(Weight, 1f);
        ((IDisposable)cloud).Dispose();
        foreach (string name in new[] { "shapeNoise3D", "detailNoise3D", "weatherMap2D", "cloudShadowTemp",
            "cloudShadowMap", "cloudSkyEnvMap", "raymarchBuffer", "depthStepsBuffer", "compositeMaterial" })
            Assert.That(Field(cloud, name), Is.Null, name);
        Assert.That(colorHistory.Cast<object>(), Is.All.Null);
        Assert.That(depthHistory.Cast<object>(), Is.All.Null);
        Assert.That(Feature.GetProperty("ActiveInstance", Static).GetValue(null), Is.Null);
        Assert.That(Shader.GetGlobalTexture("_OceanCloudShadowMap"), Is.Null);
        Assert.That(Shader.GetGlobalVector(ShadowParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalFloat(DebugMode), Is.Zero);
        Assert.That(Shader.GetGlobalFloat(Weight), Is.EqualTo(1f));
    }

    [Test]
    public void StaticCameraTemporalReprojectionStaysStableAcross16SparseFrames()
    {
        if (!SystemInfo.supportsAsyncGPUReadback || !(bool)Feature.GetMethod("SupportsCloudTextures", Static).Invoke(null, null))
            Assert.Ignore("This test requires cloud UAV formats and GPU readback.");

        CreateController();
        var camera = Track(new GameObject("E11 static camera")).AddComponent<Camera>();
        camera.enabled = false;
        camera.transform.position = new Vector3(0f, 12f, 0f);
        camera.transform.rotation = Quaternion.Euler(-20f, 15f, 0f);
        camera.aspect = 127f / 71f;
        Vector3 sun = new Vector3(0.2f, 0.8f, -0.5f).normalized;
        Shader.SetGlobalVector("_OceanAtmoSunDirection", new Vector4(sun.x, sun.y, sun.z, 1f));

        var atmosphere = Track(ScriptableObject.CreateInstance(AtmosphereFeature));
        Assert.That(Call(atmosphere, "RefreshLutsImmediate", sun, 12f), Is.True);
        var cloud = Track(ScriptableObject.CreateInstance(Feature));
        Assert.That(Call(cloud, "RefreshCloudsImmediate", camera, sun), Is.True);

        DispatchFrame(cloud, camera);
        var colorHistory = (Array)Field(cloud, "historyColor");
        Color[] frame14 = null;
        Color[] frame15 = null;
        Color[] frame16 = null;
        for (int frame = 1; frame <= 16; ++frame)
        {
            Feature.GetField("previousFrameTime", Instance).SetValue(cloud, Time.realtimeSinceStartup);
            DispatchFrame(cloud, camera);
            Assert.That(Field(cloud, "historyValid"), Is.True);
            int readIndex = (int)Field(cloud, "historyIndex");
            var colors = ReadColors(HandleTarget(colorHistory.GetValue(readIndex)), 0, 1f);
            if (frame == 14)
                frame14 = colors;
            else if (frame == 15)
                frame15 = colors;
            else if (frame == 16)
                frame16 = colors;
        }

        float maxAlphaDelta14To15 = 0f;
        float maxRgbDelta14To15 = 0f;
        float maxAlphaDelta15To16 = 0f;
        for (int i = 0; i < frame15.Length; ++i)
        {
            maxAlphaDelta14To15 = Mathf.Max(maxAlphaDelta14To15, Mathf.Abs(frame15[i].a - frame14[i].a));
            maxRgbDelta14To15 = Mathf.Max(maxRgbDelta14To15,
                Mathf.Max(Mathf.Abs(frame15[i].r - frame14[i].r),
                    Mathf.Max(Mathf.Abs(frame15[i].g - frame14[i].g), Mathf.Abs(frame15[i].b - frame14[i].b))));
            maxAlphaDelta15To16 = Mathf.Max(maxAlphaDelta15To16, Mathf.Abs(frame16[i].a - frame15[i].a));
        }

        Assert.That(maxAlphaDelta14To15, Is.LessThan(0.02f));
        Assert.That(maxRgbDelta14To15, Is.LessThan(0.05f));
        Assert.That(maxAlphaDelta15To16, Is.LessThan(0.15f));
    }

    [Test]
    public void SecondaryCameraDoesNotClobberPrimaryGameCameraHistory()
    {
        if (!SystemInfo.supportsAsyncGPUReadback || !(bool)Feature.GetMethod("SupportsCloudTextures", Static).Invoke(null, null))
            Assert.Ignore("This test requires cloud UAV formats and GPU readback.");

        CreateController();
        var gameCam = Track(new GameObject("E11 game camera")).AddComponent<Camera>();
        gameCam.enabled = false;
        gameCam.cameraType = CameraType.Game;
        gameCam.transform.position = new Vector3(0f, 12f, 0f);
        gameCam.transform.rotation = Quaternion.Euler(-20f, 15f, 0f);
        gameCam.aspect = 127f / 71f;

        var sceneCam = Track(new GameObject("E11 scene camera")).AddComponent<Camera>();
        sceneCam.enabled = false;
        sceneCam.cameraType = CameraType.SceneView;
        sceneCam.transform.position = new Vector3(50f, 40f, -20f);
        sceneCam.transform.rotation = Quaternion.Euler(10f, -35f, 0f);
        sceneCam.aspect = 256f / 144f;

        Vector3 sun = new Vector3(0.2f, 0.8f, -0.5f).normalized;
        Shader.SetGlobalVector("_OceanAtmoSunDirection", new Vector4(sun.x, sun.y, sun.z, 1f));

        var atmosphere = Track(ScriptableObject.CreateInstance(AtmosphereFeature));
        Assert.That(Call(atmosphere, "RefreshLutsImmediate", sun, 12f), Is.True);
        var cloud = Track(ScriptableObject.CreateInstance(Feature));
        Assert.That(Call(cloud, "RefreshCloudsImmediate", gameCam, sun), Is.True);

        DispatchFrame(cloud, gameCam, 127, 71);
        Assert.That(Field(cloud, "historyValid"), Is.True);
        var colorHistory = (Array)Field(cloud, "historyColor");
        Assert.That(HandleTarget(colorHistory.GetValue(0)).width, Is.EqualTo(64));
        Assert.That(HandleTarget(colorHistory.GetValue(0)).height, Is.EqualTo(36));

        PrepareCamera(cloud, sceneCam, sun);
        DispatchFrame(cloud, sceneCam, 256, 144);

        Assert.That(Field(cloud, "historyValid"), Is.True);
        Assert.That(Field(cloud, "historyCamera"), Is.SameAs(gameCam));
        Assert.That(HandleTarget(colorHistory.GetValue(0)).width, Is.EqualTo(64));
        Assert.That(HandleTarget(colorHistory.GetValue(0)).height, Is.EqualTo(36));

        Feature.GetField("previousFrameTime", Instance).SetValue(cloud, Time.realtimeSinceStartup);
        PrepareCamera(cloud, gameCam, sun);
        DispatchFrame(cloud, gameCam, 127, 71);
        var depth = HandleTarget(Field(cloud, "depthStepsBuffer"));
        float[] sparse = ReadPairs(depth, maxG: 1f, minG: -1f);
        int traced = Enumerable.Range(0, sparse.Length / 2).Count(i => sparse[2 * i + 1] >= 0f);
        Assert.That(traced, Is.EqualTo(64 * 36 / 16));
    }

    [TestCase(BuiltInOceanProfile.GoldenCinematic, 1300f, 2400f, 0.58f, 0.42f, 0.38f, 0.65f, 0.00018f, 0.55f, 12f)]
    [TestCase(BuiltInOceanProfile.CrystalShallows, 1600f, 1800f, 0.42f, 0.36f, 0.46f, 0.58f, 0.00020f, 0.40f, 10f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 950f, 3200f, 0.85f, 0.48f, 0.24f, 0.55f, 0.00015f, 0.65f, 15f)]
    public void BuiltInCloudProfilesKeepAuthoredDefaults(BuiltInOceanProfile profile, float bottom, float thickness,
        float type, float erosion, float coverage, float density, float scale, float powder, float shear)
    {
        var settings = OceanAtmosphereController.CreateBuiltInProfile(profile);
        Assert.That(settings.volumetricCloudWeight, Is.EqualTo(1f));
        Assert.That(settings.cloudLayerBottomAltitude, Is.EqualTo(bottom));
        Assert.That(settings.cloudLayerThickness, Is.EqualTo(thickness));
        Assert.That(settings.cloudType, Is.EqualTo(type));
        Assert.That(settings.cloudDetailErosion, Is.EqualTo(erosion));
        Assert.That(settings.cirrusCoverage, Is.EqualTo(coverage));
        Assert.That(settings.cirrusDensity, Is.EqualTo(density));
        Assert.That(settings.cirrusAltitude, Is.EqualTo(9000f));
        Assert.That(settings.cirrusScale, Is.EqualTo(scale));
        Assert.That(settings.cloudPowderStrength, Is.EqualTo(powder));
        Assert.That(settings.cloudWindShear, Is.EqualTo(shear));
        Assert.That(settings.useGlobalOceanWind, Is.True);
    }

    [Test]
    public void LegacyProfileMigratesCloudFieldsAndRetainsExistingWindClock()
    {
        var controller = CreateController();
        var settings = controller.GetProfileSettings(BuiltInOceanProfile.GoldenCinematic);
        settings.cloudLayerThickness = 0f;
        settings.volumetricCloudWeight = 0f;
        settings.cloudWindSpeed = new Vector2(7.125f, -2.75f);
        settings.cloudCoverage = 0.37f;
        settings.sunYawDegrees = 410f;
        typeof(OceanAtmosphereController).GetField("goldenCinematic", Instance).SetValue(controller, settings);
        var migrated = controller.GetProfileSettings(BuiltInOceanProfile.GoldenCinematic);
        Assert.That(migrated.cloudLayerThickness, Is.EqualTo(2400f));
        Assert.That(migrated.volumetricCloudWeight, Is.EqualTo(1f));
        Assert.That(migrated.cloudWindSpeed, Is.EqualTo(settings.cloudWindSpeed));
        Assert.That(migrated.cloudCoverage, Is.EqualTo(0.37f));
        Assert.That(migrated.sunYawDegrees, Is.EqualTo(410f));

        Shader.SetGlobalVector(Wind, new Vector4(0f, 1f, 20f, 0f));
        const double time = 39.125d;
        controller.SetCloudTime(time);
        var offset = Shader.GetGlobalVector("_OceanCloudWindOffset");
        Assert.That(offset, Is.EqualTo(new Vector4((float)(settings.cloudWindSpeed.x * time),
            (float)(settings.cloudWindSpeed.y * time), settings.cloudDetailWarp, settings.cloudHorizonFade)));
        Vector4 linked = Shader.GetGlobalVector(CloudWind);
        Assert.That(linked.x, Is.Zero);
        Assert.That(linked.y, Is.EqualTo((float)(20f * time)));
        Assert.That(linked.z, Is.LessThan(0f));
        Assert.That(linked.w, Is.GreaterThan(linked.y));
        controller.SetCloudTime(time);
        Assert.That(Shader.GetGlobalVector(CloudWind), Is.EqualTo(linked));

        controller.UseVolumetricClouds = false;
        controller.ApplyCurrentGlobalsOnly();
        Assert.That(controller.UseVolumetricClouds, Is.False);
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        controller.UseVolumetricClouds = true;
        Assert.That(Shader.GetGlobalFloat(Weight), Is.EqualTo(1f));

        Shader.SetGlobalFloat(DebugMode, 3f);
        Shader.SetGlobalVector(ShadowParams, Vector4.one);
        OceanAtmosphereController.ClearGlobalOverrides();
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(Shader.GetGlobalFloat(DebugMode), Is.Zero);
        Assert.That(Shader.GetGlobalVector(ShadowParams), Is.EqualTo(Vector4.zero));
    }

    private OceanAtmosphereController CreateController()
    {
        var gameObject = Track(new GameObject("E11 atmosphere"));
        gameObject.SetActive(false);
        var controller = gameObject.AddComponent<OceanAtmosphereController>();
        controller.ApplyCurrentGlobalsOnly();
        return controller;
    }

    private static string ReadShader(string name)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Application.dataPath, "Shader", name));
        Assert.That(bytes.Take(3), Is.Not.EqualTo(new byte[] { 0xef, 0xbb, 0xbf }));
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static int VariantCount(string source)
    {
        int variants = 1;
        foreach (Match match in Regex.Matches(source, @"(?m)^\s*#pragma\s+((?:multi_compile|shader_feature)\w*)[ \t]*([^\r\n]*)"))
        {
            int options = match.Groups[2].Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
            variants *= match.Groups[1].Value.StartsWith("shader_feature", StringComparison.Ordinal)
                ? Mathf.Max(2, options) : Mathf.Max(1, options);
        }
        return variants;
    }

    private T Track<T>(T instance) where T : Object
    {
        created.Add(instance);
        return instance;
    }

    private static object Call(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, Instance).Invoke(target, args);

    private static object Field(object target, string name) => target.GetType().GetField(name, Instance).GetValue(target);

    private static int Counter(object target, string name) =>
        (int)target.GetType().GetProperty(name, Instance).GetValue(target);

    private static RenderTexture HandleTarget(object handle) =>
        (RenderTexture)handle.GetType().GetProperty("rt").GetValue(handle);

    private static RenderTexture Target(object feature, string name, int width, int height,
        GraphicsFormat format, int depth = 1, int mips = 1)
    {
        var target = (RenderTexture)Field(feature, name);
        Assert.That(target, Is.Not.Null, name);
        Assert.That(target.IsCreated(), Is.True, name);
        Assert.That(target.width, Is.EqualTo(width), name);
        Assert.That(target.height, Is.EqualTo(height), name);
        Assert.That(target.volumeDepth, Is.EqualTo(depth), name);
        Assert.That(target.dimension, Is.EqualTo(depth > 1 ? TextureDimension.Tex3D : TextureDimension.Tex2D), name);
        Assert.That(target.graphicsFormat, Is.EqualTo(format), name);
        Assert.That(target.mipmapCount, Is.EqualTo(mips), name);
        Assert.That(target.enableRandomWrite, Is.True, name);
        return target;
    }

    private static void PrepareCamera(object feature, Camera camera, Vector3 sun)
    {
        using var cmd = new CommandBuffer();
        Assert.That(Call(feature, "PrepareClouds", cmd, camera, sun, true), Is.True);
        Graphics.ExecuteCommandBuffer(cmd);
    }

    private static void DispatchFrame(object feature, Camera camera, int width = 127, int height = 71)
    {
        using var cmd = new CommandBuffer();
        Matrix4x4 projection = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
        Assert.That(Call(feature, "DispatchCloudFrame", cmd, camera, width, height, projection,
            projection * camera.worldToCameraMatrix), Is.True);
        Graphics.ExecuteCommandBuffer(cmd);
    }

    private void AssertCompositeProtectsForeground(Material material)
    {
        const int width = 127;
        const int height = 71;
        var depth = Track(new Texture2D(width, height, TextureFormat.RFloat, false, true));
        depth.filterMode = FilterMode.Point;
        depth.wrapMode = TextureWrapMode.Clamp;
        float farDepth = SystemInfo.usesReversedZBuffer ? 0f : 1f;
        var depthPixels = new float[width * height];
        for (int i = 0; i < depthPixels.Length; ++i)
            depthPixels[i] = i % width < width / 2 ? farDepth : 0.5f;
        depth.SetPixelData(depthPixels, 0);
        depth.Apply();

        var target = Track(new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear));
        Assert.That(target.Create(), Is.True);
        var background = new Color(0.125f, 0.25f, 2f, 0.5f);
        using var cmd = new CommandBuffer();
        cmd.SetGlobalFloat(DebugMode, 0f);
        cmd.SetGlobalTexture("_CameraDepthTexture", depth);
        cmd.SetRenderTarget(target);
        cmd.ClearRenderTarget(false, true, background);
        cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
        Graphics.ExecuteCommandBuffer(cmd);
        var pixels = ReadColors(target, 0, maxAlpha: 0.5f);
        Assert.That(pixels.Where((pixel, i) => i % width >= width / 2).All(pixel => pixel.Equals(background)), Is.True);
        Assert.That(pixels.Where((pixel, i) => i % width < width / 2).Any(pixel => pixel.b < 1.9f), Is.True);
    }

    private static void AssertNoiseVaries(RenderTexture texture)
    {
        var request = AsyncGPUReadback.Request(texture, 0, 0, texture.width, 0, texture.height, 0, 1, TextureFormat.RGBA32);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, texture.name);
        var data = request.GetData<Color32>();
        byte first = data[0].r;
        Assert.That(data.ToArray().Any(pixel => pixel.r != first), Is.True, texture.name);
    }

    private static float[] ReadPairs(RenderTexture texture, float maxR = float.MaxValue, float maxG = float.MaxValue,
        float minG = 0f)
    {
        var request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32_SFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, texture.name);
        var data = request.GetData<Vector2>();
        var channels = new float[data.Length * 2];
        for (int i = 0; i < data.Length; ++i)
        {
            channels[2 * i] = data[i].x;
            channels[2 * i + 1] = data[i].y;
            if (!Valid(data[i].x, maxR) || !(data[i].y >= minG && data[i].y <= maxG))
                Assert.Fail($"{texture.name} texel {i}: {data[i]}");
        }
        return channels;
    }

    private static Color[] ReadColors(RenderTexture texture, int mip, float maxAlpha)
    {
        var request = AsyncGPUReadback.Request(texture, mip, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, texture.name);
        var data = request.GetData<Color>().ToArray();
        for (int i = 0; i < data.Length; ++i)
        {
            Color value = data[i];
            if (!Valid(value.r, float.MaxValue) || !Valid(value.g, float.MaxValue)
                || !Valid(value.b, float.MaxValue) || !Valid(value.a, maxAlpha))
                Assert.Fail($"{texture.name} texel {i} (mip {mip}): {value}");
        }
        return data;
    }

    private static bool Valid(float value, float max) => value >= 0f && value <= max;
}
