using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanSeaMistEditModeTests
{
    // The test assembly does not reference the URP runtime assembly.
    private static readonly Type FeatureType = typeof(OceanAtmosphereVfxController).Assembly
        .GetType("Water.Ocean.OceanSeaMistRendererFeature", throwOnError: true);
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropertyInfo ActiveFeature =
        FeatureType.GetProperty("ActiveInstance", BindingFlags.Static | BindingFlags.NonPublic);
    private const string ComputePath = "Assets/Shader/OceanSeaMistFroxel.compute";
    private const string Weight = "_OceanVolumetricMistWeight";
    private const string DebugMode = "_MistDebugMode";
    private const string MistParams = "_OceanSeaMistParams";
    private const string ViewProj = "_OceanSeaMistViewProj";
    private const string MistTexture = "_OceanSeaMistFroxelTex";
    private const string Profile = "_OceanSeaMistProfileParams";

    private static readonly string[] FloatGlobals =
    {
        Weight, DebugMode, "_OceanSimulationTime", "_OceanPhysAtmosphereWeight", "_OceanVolumetricCloudWeight"
    };

    private static readonly string[] VectorGlobals =
    {
        MistParams, "_OceanSeaMistCamPos", Profile, "_OceanSeaMistLightingParams", "_OceanSeaMistTint",
        "_OceanMainWaveParams", "_OceanCoastalFieldParams", "_OceanCloudShadowParams", "_OceanWetnessGlobalParams",
        "_OceanWindDirection"
    };

    private static readonly string[] TextureGlobals = { MistTexture, "_OceanMainDisplacementTex" };
    private readonly List<Object> created = new List<Object>();
    private float[] savedFloats;
    private Vector4[] savedVectors;
    private Texture[] savedTextures;
    private Matrix4x4 savedMatrix;
    private object savedFeature;

    [SetUp]
    public void SaveGlobals()
    {
        savedFloats = FloatGlobals.Select(Shader.GetGlobalFloat).ToArray();
        savedVectors = VectorGlobals.Select(Shader.GetGlobalVector).ToArray();
        savedTextures = TextureGlobals.Select(Shader.GetGlobalTexture).ToArray();
        savedMatrix = Shader.GetGlobalMatrix(ViewProj);
        savedFeature = ActiveFeature.GetValue(null);
        ActiveFeature.SetValue(null, null);
    }

    [TearDown]
    public void RestoreGlobals()
    {
        for (int i = created.Count - 1; i >= 0; --i)
        {
            if (created[i] is IDisposable disposable)
                disposable.Dispose();
            Object.DestroyImmediate(created[i]);
        }
        created.Clear();
        for (int i = 0; i < FloatGlobals.Length; ++i)
            Shader.SetGlobalFloat(FloatGlobals[i], savedFloats[i]);
        for (int i = 0; i < VectorGlobals.Length; ++i)
            Shader.SetGlobalVector(VectorGlobals[i], savedVectors[i]);
        for (int i = 0; i < TextureGlobals.Length; ++i)
            Shader.SetGlobalTexture(TextureGlobals[i], savedTextures[i]);
        Shader.SetGlobalMatrix(ViewProj, savedMatrix);
        ActiveFeature.SetValue(null, savedFeature);
    }

    [Test]
    public void ComputeImportsThreeIndependentKernels()
    {
        string source = ReadUtf8Source(ComputePath);
        Assert.That(source, Does.Not.Contain("#include"));
        string[] names = Regex.Matches(source, @"(?m)^\s*#pragma\s+kernel\s+(\w+)").Cast<Match>()
            .Select(m => m.Groups[1].Value).ToArray();
        Assert.That(names, Is.EqualTo(new[] { "CS_InjectAndScatter", "CS_AccumulateSlices" }));
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(compute, Is.Not.Null);
        for (int i = 0; i < names.Length; ++i)
        {
            compute.GetKernelThreadGroupSizes(compute.FindKernel(names[i]), out uint x, out uint y, out uint z);
            Assert.That((x, y, z), Is.EqualTo((8u, 8u, i == 1 ? 1u : 4u)), names[i]);
        }
    }

    [Test]
    public void EventAndExponentialSliceMappingMatchTheFrozenContract()
    {
        var feature = Track(ScriptableObject.CreateInstance(FeatureType));
        Assert.That(Convert.ToInt32(Field(FeatureType, "passEvent").GetValue(feature)), Is.EqualTo(249));
        var depth = (Func<float, float>)FeatureType.GetMethod("ComputeSliceDepth").CreateDelegate(typeof(Func<float, float>));
        var w = (Func<float, float>)FeatureType.GetMethod("ComputeSliceW").CreateDelegate(typeof(Func<float, float>));
        Assert.That(depth(-1f), Is.EqualTo(0.5f));
        Assert.That(depth(0.5f), Is.EqualTo(10f).Within(1e-5f));
        Assert.That(depth(2f), Is.EqualTo(200f));
        Assert.That(w(0f), Is.Zero);
        Assert.That(w(300f), Is.EqualTo(1f));
        for (int i = 0; i <= 64; ++i)
            Assert.That(w(depth(i / 64f)), Is.EqualTo(i / 64f).Within(1e-6f));
    }

    [Test]
    public void MistProfileGradientAndFallbackPreserveDeterministicParticles()
    {
        var root = Track(new GameObject("E14 VFX"));
        root.SetActive(false);
        var controller = root.AddComponent<OceanAtmosphereVfxController>();
        var mist = root.AddComponent<ParticleSystem>();
        var renderer = root.GetComponent<ParticleSystemRenderer>();
        var main = mist.main;
        main.playOnAwake = false;
        Field(typeof(OceanAtmosphereVfxController), "lowSeaMist").SetValue(controller, mist);
        root.SetActive(true);

        float previousDensity = 0f;
        float previousHalo = 0f;
        foreach (BuiltInOceanProfile profile in new[]
                 { BuiltInOceanProfile.CrystalShallows, BuiltInOceanProfile.GoldenCinematic, BuiltInOceanProfile.NordicStorm })
        {
            controller.ApplyProfile(profile);
            SeaMistProfileSettings settings = OceanAtmosphereVfxController.GetSeaMistSettingsForProfile(profile);
            Assert.That(settings.density, Is.GreaterThan(previousDensity));
            Assert.That(settings.pointLightHalo, Is.GreaterThan(previousHalo));
            Assert.That(Shader.GetGlobalVector(Profile).x, Is.EqualTo(settings.density));
            Assert.That(mist.emission.enabled, Is.True);
            Assert.That(mist.emission.rateOverTime.constant,
                Is.EqualTo(OceanAtmosphereVfxController.GetSettingsForProfile(profile).mistRate));
            previousDensity = settings.density;
            previousHalo = settings.pointLightHalo;
        }

        Assert.That(Shader.GetGlobalFloat(Weight), Is.EqualTo(1f));
        Assert.That(renderer.enabled, Is.False);
        controller.SimulateDeterministic(4.0);
        var particles = new ParticleSystem.Particle[mist.particleCount];
        Assert.That(mist.GetParticles(particles), Is.GreaterThan(0));
        Assert.That(mist.randomSeed, Is.EqualTo(503u));

        var serialized = new SerializedObject(controller);
        serialized.FindProperty("volumetricMistWeight").floatValue = 0f;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(renderer.enabled, Is.True);
        controller.SimulateDeterministic(4.0);
        var replay = new ParticleSystem.Particle[mist.particleCount];
        mist.GetParticles(replay);
        Assert.That(replay.Select(p => (p.randomSeed, p.position)), Is.EqualTo(particles.Select(p => (p.randomSeed, p.position))));

        serialized.FindProperty("volumetricMistWeight").floatValue = 0.5f;
        serialized.FindProperty("useVolumetricMist").boolValue = false;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(renderer.enabled, Is.True);

        serialized.FindProperty("useVolumetricMist").boolValue = true;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        Assert.That(Shader.GetGlobalFloat(Weight), Is.EqualTo(0.5f));
        Assert.That(renderer.enabled, Is.False);

        controller.enabled = false;
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(Shader.GetGlobalVector(Profile), Is.EqualTo(Vector4.zero));
        Assert.That(renderer.enabled, Is.True);
        Assert.That(mist.emission.enabled, Is.True);
    }

    [Test]
    public void DeterministicGpuFroxelsReplayAndRejectSubmergedDensity()
    {
        const GraphicsFormat format = GraphicsFormat.R16G16B16A16_SFloat;
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures || !SystemInfo.supportsAsyncGPUReadback
            || !SystemInfo.IsFormatSupported(format, FormatUsage.LoadStore)
            || !SystemInfo.IsFormatSupported(format, FormatUsage.Linear)
            || !SystemInfo.IsFormatSupported(format, FormatUsage.Render))
            Assert.Ignore("Half-float 3D UAVs and GPU readback are required.");

        Track(new GameObject("E14 settings")).AddComponent<OceanAtmosphereVfxController>();
        foreach (string name in new[] { "_OceanMainWaveParams", "_OceanCoastalFieldParams",
                     "_OceanCloudShadowParams", "_OceanWetnessGlobalParams", "_OceanWindDirection" })
            Shader.SetGlobalVector(name, Vector4.zero);
        Shader.SetGlobalFloat("_OceanSimulationTime", 0f);
        Shader.SetGlobalFloat("_OceanPhysAtmosphereWeight", 0f);
        Shader.SetGlobalFloat("_OceanVolumetricCloudWeight", 0f);

        var feature = Track(ScriptableObject.CreateInstance(FeatureType));
        Assert.That(FeatureType.GetMethod("EnsureResources", InstanceFields).Invoke(feature, null), Is.True);
        var camera = Track(new GameObject("E14 camera")).AddComponent<Camera>();
        camera.enabled = false;
        camera.transform.position = Vector3.up * 0.4f;

        Assert.That(Field(FeatureType, "injected"), Is.Null);
        object integrated = Field(FeatureType, "integrated").GetValue(feature);
        RenderTexture target = Target(integrated);
        Assert.That(target.dimension, Is.EqualTo(TextureDimension.Tex3D));
        Assert.That((target.width, target.height, target.volumeDepth), Is.EqualTo((128, 72, 64)));
        Assert.That(target.graphicsFormat, Is.EqualTo(format));
        Assert.That(target.enableRandomWrite, Is.True);

        var pointLight = new VisibleLight
        {
            lightType = LightType.Point,
            localToWorldMatrix = Matrix4x4.Translate(new Vector3(0f, 0.4f, 6f)),
            finalColor = new Color(7f, 2f, 0.3f),
            range = 9f
        };
        using var lights = new NativeArray<VisibleLight>(new[] { pointLight }, Allocator.Temp);

        Dispatch(feature, camera, lights, 4);
        Color halo = ReadCenter(target, 40);
        Assert.That(halo.r, Is.GreaterThan(halo.g));
        Assert.That(halo.g, Is.GreaterThan(0f));
        Assert.That(halo.a, Is.GreaterThan(0f).And.LessThan(1f));

        Dispatch(feature, camera, default, 0);
        Color night = ReadCenter(target, 40);
        Assert.That(night.r, Is.Zero);
        Assert.That(night.g, Is.Zero);
        Assert.That(night.b, Is.Zero);
        Assert.That(night.a, Is.EqualTo(halo.a));
        Dispatch(feature, camera, lights, 4);
        Assert.That(ReadCenter(target, 40), Is.EqualTo(halo));

        var wave = Track(new Texture2D(8, 8, TextureFormat.RGBAHalf, true, true));
        wave.SetPixels(Enumerable.Repeat(new Color(0f, 2f, 0f, 0f), 64).ToArray());
        wave.Apply();
        Shader.SetGlobalTexture("_OceanMainDisplacementTex", wave);
        Shader.SetGlobalVector("_OceanMainWaveParams", new Vector4(0.1f, 0f, 1f, 1f));
        Dispatch(feature, camera, lights, 4);
        Assert.That(ReadCenter(target, 40), Is.EqualTo(new Color(0f, 0f, 0f, 1f)));

        var secondaryCameraGo = Track(new GameObject("E14 secondary camera"));
        var secondaryCamera = secondaryCameraGo.AddComponent<Camera>();
        secondaryCamera.enabled = false;
        secondaryCamera.transform.position = new Vector3(120f, 35f, -80f);
        Dispatch(feature, secondaryCamera, default, 0);

        var states = (System.Collections.IDictionary)Field(FeatureType, "cameraStates").GetValue(feature);
        Assert.That(states.Count, Is.EqualTo(2));
        object primaryState = states[camera];
        var primaryHistory = (Array)primaryState.GetType().GetField("history").GetValue(primaryState);
        foreach (object handle in primaryHistory)
        {
            RenderTexture texture = Target(handle);
            Assert.That(texture.dimension, Is.EqualTo(TextureDimension.Tex3D));
            Assert.That((texture.width, texture.height, texture.volumeDepth), Is.EqualTo((128, 72, 64)));
            Assert.That(texture.graphicsFormat, Is.EqualTo(format));
            Assert.That(texture.enableRandomWrite, Is.True);
        }
        Assert.That(primaryState.GetType().GetField("historyValid").GetValue(primaryState), Is.True);

        Object.DestroyImmediate(secondaryCameraGo);
        Dispatch(feature, camera, lights, 4);
        Assert.That(states.Count, Is.EqualTo(1));

        ((IDisposable)feature).Dispose();
        Assert.That(Field(FeatureType, "integrated").GetValue(feature), Is.Null);
        Assert.That(Field(FeatureType, "fallbackNoise").GetValue(feature), Is.Null);
        Assert.That(states.Count, Is.Zero);
        Assert.That(ActiveFeature.GetValue(null), Is.Null);
        Assert.That(Shader.GetGlobalVector(MistParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalFloat(DebugMode), Is.Zero);
        Assert.That(Shader.GetGlobalTexture(MistTexture), Is.Null);
    }

    [TestCase("FFTOceanAtmosphere.hlsl", 0, 0)]
    [TestCase("FFTOceanSky.shader", 3, 1)]
    public void SourceKeepsOneVariantAndNoIndependentSamplers(string file, int pragmaCount, int passCount)
    {
        string source = ReadUtf8Source("Assets/Shader/" + file);
        Assert.That(Regex.Matches(source, @"(?m)^\s*#pragma\s+").Count, Is.EqualTo(pragmaCount));
        Assert.That(source, Does.Not.Match(@"(?m)^\s*#pragma\s+(shader_feature|multi_compile)"));
        Assert.That(source, Does.Not.Match(@"\bSAMPLER\s*\("));
        Assert.That(Regex.Matches(source, @"\bPass\s*\{").Count, Is.EqualTo(passCount));
    }

    [Test]
    public void SharedFogUsesTheSameTermsForApplicationAndRefractionInversion()
    {
        string source = ReadUtf8Source("Assets/Shader/FFTOceanAtmosphere.hlsl");
        Assert.That(source, Does.Contain("TEXTURE3D(_OceanSeaMistFroxelTex)"));
        Assert.That(source, Does.Contain("mistTrans * froxelTrans * saltTrans"));
        Assert.That(source, Does.Contain("mistInscatter + mistTrans * (froxelInscatter + froxelTrans * saltInscatter)"));
        Assert.That(Regex.Matches(source, @"ResolveOceanFogWithSunTerms\(positionWS").Count, Is.EqualTo(2));
        Assert.That(source, Does.Contain("return InvertOceanAerialFog(foggedColor, totalTrans, totalInscatter);"));

        Type debugEnum = FeatureType.Assembly.GetType("Water.Ocean.SeaMistDebugMode", throwOnError: true);
        Assert.That(Enum.GetNames(debugEnum),
            Is.EqualTo(new[] { "None", "DensitySlice", "InscatterOnly", "Transmittance", "PointLightHalo" }));
        Assert.That(ReadUtf8Source("Assets/Shader/FFTOceanSky.shader"), Does.Contain("EvaluateOceanSeaMistHorizon"));
    }

    [TestCase("FFTOcean")]
    [TestCase("FFTOceanSky")]
    [TestCase("OceanCoastalSurface")]
    [TestCase("OceanSprayAndMist")]
    [TestCase("OceanCloudComposite")]
    public void AtmosphereConsumersImportWithoutShaderErrors(string asset)
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shader/" + asset + ".shader");
        Assert.That(shader, Is.Not.Null);
        var material = Track(new Material(shader));
        Assert.That(material.passCount, Is.GreaterThan(0));
        for (int pass = 0; pass < material.passCount; ++pass)
            ShaderUtil.CompilePass(material, pass, true);
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(m => m.message)));
    }

    private static void Dispatch(ScriptableObject feature, Camera camera, NativeArray<VisibleLight> lights, int mode)
    {
        Field(FeatureType, "debugMode").SetValue(feature, Enum.ToObject(Field(FeatureType, "debugMode").FieldType, mode));
        FeatureType.GetMethod("RequestDeterministicNextFrame").Invoke(feature, new object[] { camera });
        using var commands = new CommandBuffer();
        FeatureType.GetMethod("Dispatch", InstanceFields)
            .Invoke(feature, new object[] { commands, camera, 1f, lights, -1 });
        Graphics.ExecuteCommandBuffer(commands);
    }

    private static Color ReadCenter(RenderTexture target, int z)
    {
        var request = AsyncGPUReadback.Request(target, 0, 64, 1, 36, 1, z, 1, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        return request.GetData<Color>()[0];
    }

    private static RenderTexture Target(object handle) =>
        (RenderTexture)handle.GetType().GetProperty("rt").GetValue(handle);

    private static FieldInfo Field(Type type, string name) => type.GetField(name, InstanceFields);

    private static string ReadUtf8Source(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), Is.False, path);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private T Track<T>(T item) where T : Object
    {
        created.Add(item);
        return item;
    }
}

