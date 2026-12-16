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
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanPhysicalAtmosphereEditModeTests
{
    // Water.Tests.EditMode does not reference the URP runtime assembly.
    private static readonly Type FeatureType = typeof(OceanAtmosphereController).Assembly
        .GetType("Water.Ocean.OceanAtmosphereRendererFeature", throwOnError: true);
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ComputePath = "Assets/Shader/OceanAtmosphereLUT.compute";
    private const string Weight = "_OceanPhysAtmosphereWeight";
    private const string DebugMode = "_OceanSkyDebugMode";
    private const string EnvParams = "_OceanSkyEnvParams";
    private const string AerialParams = "_OceanAerialParams";
    private const string AerialViewProj = "_OceanAerialViewProj";

    private static readonly string[] FloatGlobals =
    {
        Weight, DebugMode, "_OceanGlobalAtmosphereWeight", "_OceanGlobalFogDistance", "_OceanGlobalAmbientScale"
    };
    private static readonly string[] VectorGlobals =
    {
        EnvParams, AerialParams, "_OceanAerialCamPos", "_OceanAtmoRayleighMie", "_OceanAtmoFogParams",
        "_OceanAtmoSkyTint", "_OceanAtmoNightColor", "_OceanAtmoSunDirection",
        "_OceanGlobalHorizonColor", "_OceanGlobalZenithColor", "_OceanGlobalFogColor",
        "_OceanCloudParams0", "_OceanCloudParams1", "_OceanCloudWindOffset", "_OceanCloudLightColor",
        "_OceanCloudShadowColor", "_OceanWetnessGlobalParams"
    };
    private static readonly string[] TextureGlobals =
    {
        "_OceanTransmittanceLut", "_OceanMultiScatterLut", "_OceanSkyViewLut", "_OceanSkyEnvMap", "_OceanAerialPerspectiveLut"
    };

    private readonly List<Object> createdObjects = new List<Object>();
    private float[] savedFloats;
    private Vector4[] savedVectors;
    private Texture[] savedTextures;
    private Matrix4x4 savedViewProj;
    private object savedFeature;
    private OceanAtmosphereController savedController;
    private AmbientMode savedAmbientMode;
    private Color savedAmbientSky, savedAmbientEquator, savedAmbientGround;
    private float savedAmbientIntensity, savedReflectionIntensity;

    [SetUp]
    public void SaveGlobals()
    {
        savedFloats = FloatGlobals.Select(Shader.GetGlobalFloat).ToArray();
        savedVectors = VectorGlobals.Select(Shader.GetGlobalVector).ToArray();
        savedTextures = TextureGlobals.Select(Shader.GetGlobalTexture).ToArray();
        savedViewProj = Shader.GetGlobalMatrix(AerialViewProj);
        savedFeature = FeatureType.GetProperty("ActiveInstance", BindingFlags.Static | BindingFlags.NonPublic)
            .GetValue(null);
        savedController = OceanAtmosphereController.ActiveController;
        savedAmbientMode = RenderSettings.ambientMode;
        savedAmbientSky = RenderSettings.ambientSkyColor;
        savedAmbientEquator = RenderSettings.ambientEquatorColor;
        savedAmbientGround = RenderSettings.ambientGroundColor;
        savedAmbientIntensity = RenderSettings.ambientIntensity;
        savedReflectionIntensity = RenderSettings.reflectionIntensity;
    }

    [TearDown]
    public void RestoreGlobals()
    {
        for (int i = createdObjects.Count - 1; i >= 0; --i)
        {
            Object instance = createdObjects[i];
            if (instance is IDisposable disposable)
                disposable.Dispose();
            Object.DestroyImmediate(instance);
        }
        createdObjects.Clear();

        FeatureType.GetProperty("ActiveInstance", BindingFlags.Static | BindingFlags.NonPublic)
            .SetValue(null, savedFeature);
        typeof(OceanAtmosphereController).GetProperty(nameof(OceanAtmosphereController.ActiveController))
            .SetValue(null, savedController);
        for (int i = 0; i < FloatGlobals.Length; ++i)
            Shader.SetGlobalFloat(FloatGlobals[i], savedFloats[i]);
        for (int i = 0; i < VectorGlobals.Length; ++i)
            Shader.SetGlobalVector(VectorGlobals[i], savedVectors[i]);
        for (int i = 0; i < TextureGlobals.Length; ++i)
            Shader.SetGlobalTexture(TextureGlobals[i], savedTextures[i]);
        Shader.SetGlobalMatrix(AerialViewProj, savedViewProj);
        RenderSettings.ambientMode = savedAmbientMode;
        RenderSettings.ambientSkyColor = savedAmbientSky;
        RenderSettings.ambientEquatorColor = savedAmbientEquator;
        RenderSettings.ambientGroundColor = savedAmbientGround;
        RenderSettings.ambientIntensity = savedAmbientIntensity;
        RenderSettings.reflectionIntensity = savedReflectionIntensity;
    }

    [Test]
    public void ComputeDeclaresFiveIndependentShaderModelFiveKernels()
    {
        string text = ReadUtf8Source(ComputePath);
        var kernels = Regex.Matches(text, @"(?m)^\s*#pragma\s+kernel\s+(\w+)").Cast<Match>()
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.That(kernels, Is.EqualTo(new[]
        {
            "CS_Transmittance", "CS_MultiScatter", "CS_SkyView", "CS_SkyEnvOcta", "CS_AerialPerspective"
        }));
        Assert.That(text, Does.Not.Contain("#include"));
        Assert.That(Regex.Matches(text, @"\[numthreads\(8,\s*8,\s*1\)\]").Count, Is.EqualTo(kernels.Length));
    }

    [TestCase("FFTOcean.shader", 11, 2048, 4)]
    [TestCase("FFTOceanSky.shader", 3, 1, 0)]
    [TestCase("FFTOceanAtmosphere.hlsl", 0, 1, 0)]
    public void SourceKeepsAuthoredVariantAndSamplerBudgets(string fileName, int pragmaCount, int variants, int samplers)
    {
        string source = ReadUtf8Source("Assets/Shader/" + fileName);
        var pragmas = Regex.Matches(source, @"(?m)^\s*#pragma\s+(\w+)([^\r\n]*)");
        Assert.That(pragmas.Count, Is.EqualTo(pragmaCount));
        int variantCount = pragmas.Cast<Match>().Aggregate(1, (product, match) =>
        {
            string directive = match.Groups[1].Value;
            int options = match.Groups[2].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
            if (directive.StartsWith("shader_feature", StringComparison.Ordinal))
                return product * Mathf.Max(2, options);
            return directive.StartsWith("multi_compile", StringComparison.Ordinal) ? product * options : product;
        });
        Assert.That(variantCount, Is.EqualTo(variants));
        Assert.That(Regex.Matches(source, @"\bSAMPLER\s*\(").Count, Is.EqualTo(samplers));
        if (fileName == "FFTOceanSky.shader")
            Assert.That(source, Does.Contain("#pragma target 3.5"));
    }

    [TestCase("FFTOcean")]
    [TestCase("FFTOceanSky")]
    [TestCase("OceanCoastalSurface")]
    [TestCase("OceanSprayAndMist")]
    public void AtmosphereConsumersImportWithoutShaderErrors(string assetName)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shader/" + assetName + ".shader");
        Assert.That(shader, Is.Not.Null);
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
    }

    [Test]
    public void PassesUseFrozenUrpOffsets()
    {
        var feature = Track(ScriptableObject.CreateInstance(FeatureType));
        Assert.That(Convert.ToInt32(FeatureType.GetField("lutPassEvent", NonPublicInstance).GetValue(feature)), Is.EqualTo(246));
        Assert.That(Convert.ToInt32(FeatureType.GetField("aerialPassEvent", NonPublicInstance).GetValue(feature)), Is.EqualTo(248));
    }

    [Test]
    public void GpuLutsBakeOnDirtyKeyAndReleaseAllTargets()
    {
        const GraphicsFormat format = GraphicsFormat.R16G16B16A16_SFloat;
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures || !SystemInfo.supportsAsyncGPUReadback
            || !SystemInfo.IsFormatSupported(format, FormatUsage.LoadStore)
            || !SystemInfo.IsFormatSupported(format, FormatUsage.Linear)
            || !SystemInfo.IsFormatSupported(format, FormatUsage.Render))
            Assert.Ignore("This test requires half-float UAVs and GPU readback.");

        var controller = Track(new GameObject("E10 atmosphere")).AddComponent<OceanAtmosphereController>();
        var camera = Track(new GameObject("E10 camera")).AddComponent<Camera>();
        camera.enabled = false;
        camera.transform.position = new Vector3(0f, 12f, 0f);
        camera.farClipPlane = 5000f;
        var feature = Track(ScriptableObject.CreateInstance(FeatureType));
        Vector3 sun = Shader.GetGlobalVector("_OceanAtmoSunDirection");
        MethodInfo refresh = FeatureType.GetMethod("RefreshLutsImmediate", NonPublicInstance);
        Assert.That(refresh.Invoke(feature, new object[] { sun, 12f }), Is.True);
        int initialBakeCount = Counter(feature, "LutBakeCount");
        int initialMediumBakeCount = Counter(feature, "MediumLutBakeCount");
        Assert.That(initialBakeCount, Is.EqualTo(1));
        Assert.That(initialMediumBakeCount, Is.EqualTo(1));
        Assert.That(refresh.Invoke(feature, new object[] { sun, 12f }), Is.True);
        Assert.That(Counter(feature, "LutBakeCount"), Is.EqualTo(initialBakeCount));
        // Small vertical jitter (<2.5m) must not trigger any LUT rebake.
        Assert.That(refresh.Invoke(feature, new object[] { sun, 12.1f }), Is.True);
        Assert.That(Counter(feature, "LutBakeCount"), Is.EqualTo(initialBakeCount));
        Assert.That(Counter(feature, "MediumLutBakeCount"), Is.EqualTo(initialMediumBakeCount));
        FeatureType.GetMethod("MarkDirty", NonPublicInstance).Invoke(feature, null);
        Assert.That(refresh.Invoke(feature, new object[] { sun, 12f }), Is.True);
        Assert.That(Counter(feature, "LutBakeCount"), Is.EqualTo(initialBakeCount + 1));
        Assert.That(Counter(feature, "MediumLutBakeCount"), Is.EqualTo(initialMediumBakeCount + 1));

        controller.SetSunAngles(32f, 152f);
        sun = Shader.GetGlobalVector("_OceanAtmoSunDirection");
        Assert.That(refresh.Invoke(feature, new object[] { sun, 12f }), Is.True);
        Assert.That(Counter(feature, "LutBakeCount"), Is.EqualTo(initialBakeCount + 2));
        // Sun-angle change must not rebake height/sun-independent Transmittance + MultiScatter LUTs.
        Assert.That(Counter(feature, "MediumLutBakeCount"), Is.EqualTo(initialMediumBakeCount + 1));
        Assert.That(Shader.GetGlobalVector(EnvParams).x, Is.EqualTo(1f));

        using (var cmd = new CommandBuffer())
        {
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix;
            FeatureType.GetMethod("DispatchAerial", NonPublicInstance)
                .Invoke(feature, new object[] { cmd, camera, vp, sun, 0f });
            Graphics.ExecuteCommandBuffer(cmd);
        }
        Assert.That(Counter(feature, "AerialDispatchCount"), Is.EqualTo(1));
        Assert.That(Shader.GetGlobalVector(AerialParams), Is.EqualTo(new Vector4(1f, 5000f, 1f / 5000f, 0f)));

        string[] fields = { "transmittance", "multiScatter", "skyView", "skyEnvMap", "aerialPerspective" };
        int[] widths = { 256, 32, 192, 128, 32 };
        int[] heights = { 64, 32, 108, 128, 32 };
        for (int i = 0; i < fields.Length; ++i)
        {
            RenderTexture target = (RenderTexture)FeatureType.GetField(fields[i], NonPublicInstance).GetValue(feature);
            bool volume = fields[i] == "aerialPerspective";
            bool mipmapped = fields[i] == "skyEnvMap";
            Assert.That(target.IsCreated(), Is.True, fields[i]);
            Assert.That(target.width, Is.EqualTo(widths[i]), fields[i]);
            Assert.That(target.height, Is.EqualTo(heights[i]), fields[i]);
            Assert.That(target.graphicsFormat, Is.EqualTo(format));
            Assert.That(target.dimension, Is.EqualTo(volume ? TextureDimension.Tex3D : TextureDimension.Tex2D));
            Assert.That(target.volumeDepth, Is.EqualTo(volume ? 32 : 1));
            Assert.That(target.mipmapCount, Is.EqualTo(mipmapped ? 5 : 1));
            Assert.That(target.autoGenerateMips, Is.False);
            VerifyReadback(target, 0, unitRange: i == 0);
            if (mipmapped)
            {
                Assert.That(target.filterMode, Is.EqualTo(FilterMode.Trilinear));
                VerifyReadback(target, 4, unitRange: false);
            }
        }

        var skyView = (RenderTexture)FeatureType.GetField("skyView", NonPublicInstance).GetValue(feature);
        foreach (BuiltInOceanProfile profile in Enum.GetValues(typeof(BuiltInOceanProfile)))
        {
            controller.ApplyProfile(profile, applySceneLighting: false);
            sun = Shader.GetGlobalVector("_OceanAtmoSunDirection");
            Assert.That(refresh.Invoke(feature, new object[] { sun, 12f }), Is.True);
            var horizon = AsyncGPUReadback.Request(skyView, 0, 0, 192, 53, 2, 0, 1, TextureFormat.RGBAFloat);
            horizon.WaitForCompletion();
            Assert.That(horizon.hasError, Is.False);
            foreach (Color pixel in horizon.GetData<Color>())
                Assert.That(pixel.maxColorComponent, Is.LessThan(1f), profile.ToString());

            AtmosphereProfileSettings settings = controller.GetProfileSettings(profile);
            Color direct = OceanAtmosphereController.EvaluatePhysicalSunTransmittance(settings.sunPitchDegrees,
                settings.rayleighScale, settings.mieScatteringScale, settings.ozoneScale, 0.022f);
            Assert.That(direct.maxColorComponent * settings.sunDiskIntensity, Is.GreaterThan(2f), profile.ToString());
        }

        ((IDisposable)feature).Dispose();
        foreach (string field in fields)
            Assert.That(FeatureType.GetField(field, NonPublicInstance).GetValue(feature), Is.Null, field);
        Assert.That(Shader.GetGlobalVector(EnvParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalVector(AerialParams), Is.EqualTo(Vector4.zero));
    }

    [Test]
    public void CpuTransmittanceRedShiftsAtLowSunAndFadesBelowHorizon()
    {
        Color low = OceanAtmosphereController.EvaluatePhysicalSunTransmittance(7.5f, 1f, 1f, 1f);
        Color high = OceanAtmosphereController.EvaluatePhysicalSunTransmittance(32f, 1f, 1f, 1f);
        Assert.That(low.r / low.b, Is.GreaterThan(high.r / high.b));
        Color horizon = OceanAtmosphereController.EvaluatePhysicalSunTransmittance(0f, 1f, 1f, 1f);
        Color dusk = OceanAtmosphereController.EvaluatePhysicalSunTransmittance(-3f, 1f, 1f, 1f);
        Color night = OceanAtmosphereController.EvaluatePhysicalSunTransmittance(-6f, 1f, 1f, 1f);
        Assert.That(dusk.r, Is.EqualTo(horizon.r * 0.5f).Within(1e-6f));
        Assert.That(night.r, Is.Zero);
    }

    [Test]
    public void ControllerPublishesFiniteNightGlobalsAndClearsPhysicalWeight()
    {
        var controller = Track(new GameObject("E10 controller")).AddComponent<OceanAtmosphereController>();
        int initialVersion = controller.DirtyVersion;
        controller.SetSunAngles(-25f, 160f);
        Assert.That(controller.DirtyVersion, Is.GreaterThan(initialVersion));
        foreach (string name in new[] { "_OceanAtmoRayleighMie", "_OceanAtmoFogParams", "_OceanAtmoSkyTint", "_OceanAtmoNightColor" })
        {
            Vector4 values = Shader.GetGlobalVector(name);
            for (int i = 0; i < 4; ++i)
                Assert.That(FiniteNonNegative(values[i]), Is.True, name);
        }
        Assert.That(controller.GetProfileSettings(controller.ActiveProfile).sunIntensity, Is.EqualTo(2.45f));
        Shader.SetGlobalFloat(DebugMode, 3f);
        OceanAtmosphereController.ClearGlobalOverrides();
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(Shader.GetGlobalFloat(DebugMode), Is.Zero);
    }

    [Test]
    public void LegacyProfileGetsPhysicalDefaultsAndKeepsAuthoredSettings()
    {
        var controller = Track(new GameObject("E10 legacy profile")).AddComponent<OceanAtmosphereController>();
        var serialized = new SerializedObject(controller);
        SerializedProperty profile = serialized.FindProperty("goldenCinematic");
        profile.FindPropertyRelative("atmosphereExposure").floatValue = 0f;
        profile.FindPropertyRelative("fogDistance").floatValue = 777f;
        profile.FindPropertyRelative("cloudCoverage").floatValue = 0.27f;
        serialized.ApplyModifiedPropertiesWithoutUndo();

        var settings = controller.GetProfileSettings(BuiltInOceanProfile.GoldenCinematic);
        Assert.That(settings.atmosphereExposure,
            Is.EqualTo(OceanAtmosphereController.CreateBuiltInProfile(BuiltInOceanProfile.GoldenCinematic).atmosphereExposure));
        Assert.That(settings.physicalAtmosphereWeight, Is.EqualTo(1f));
        Assert.That(settings.fogDistance, Is.EqualTo(777f));
        Assert.That(settings.cloudCoverage, Is.EqualTo(0.27f));
    }

    [TestCase("Caustics", 12, 6, 1)]
    [TestCase("DualPassTrans", 22, 6, 2)]
    [TestCase("RefractGuardMask", 23, 6, 3)]
    [TestCase("CausticsRawSplat", 24, 6, 4)]
    [TestCase("AerialFogTrans", 25, 7, 4)]
    public void ShaderGuiKeepsDebugIndices(string label, int index, int mode, int subMode)
    {
        var labels = (string[])typeof(FFTOceanShaderGUI).GetField("DebugViewLabels", BindingFlags.Static | BindingFlags.NonPublic)
            .GetValue(null);
        Assert.That(labels[index], Is.EqualTo(label));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(index), Is.EqualTo((mode, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(mode, subMode), Is.EqualTo(index));
    }

    private static void VerifyReadback(RenderTexture target, int mipLevel, bool unitRange)
    {
        var request = AsyncGPUReadback.Request(target, mipLevel, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, target.name);
        float peak = 0f;
        for (int layer = 0; layer < request.layerCount; ++layer)
        {
            foreach (Color pixel in request.GetData<Color>(layer))
            {
                if (!FiniteNonNegative(pixel.r) || !FiniteNonNegative(pixel.g)
                    || !FiniteNonNegative(pixel.b) || !FiniteNonNegative(pixel.a))
                    Assert.Fail($"{target.name} mip {mipLevel} contains invalid data: {pixel}");
                peak = Mathf.Max(peak, Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b)));
                if (unitRange && pixel.a > 1f)
                    Assert.Fail($"{target.name} mip {mipLevel} has alpha outside [0, 1]: {pixel.a}");
            }
        }
        Assert.That(peak, Is.GreaterThan(0f), target.name);
        if (unitRange)
            Assert.That(peak, Is.LessThanOrEqualTo(1f), target.name);
    }

    private static bool FiniteNonNegative(float value) => value >= 0f && !float.IsInfinity(value);

    private static int Counter(ScriptableObject feature, string name) =>
        (int)FeatureType.GetProperty(name, NonPublicInstance).GetValue(feature);

    private static string ReadUtf8Source(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), Is.False, path);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private T Track<T>(T instance) where T : Object
    {
        createdObjects.Add(instance);
        return instance;
    }
}
