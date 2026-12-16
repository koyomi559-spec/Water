using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Water.Ocean;
using Object = UnityEngine.Object;

[Category("LegacyDisabled")]
public sealed class OceanSprayGpuEditModeTests
{
    private const string ComputePath = "Assets/Shader/OceanSprayGPU.compute";
    private const string ShaderPath = "Assets/Shader/OceanSprayGPU.shader";
    private const string FlipbookPath = "Assets/Textures/Ocean/OceanSprayFlipbook.png";
    private const string Weight = "_OceanGpuSprayWeight";
    private const string DebugMode = "_SprayDebugMode";
    private const string SimulationTime = "_OceanSimulationTime";
    private const string LayerScales = "_OceanSprayLayerScales";
    private const string Emission = "_OceanSprayEmission";
    private const string CoastTexture = "_OceanCoastalFieldTex";
    private const string CoastBounds = "_OceanCoastalFieldBounds";
    private const string CoastParams = "_OceanCoastalFieldParams";
    private const string Wind = "_OceanWindDirection";
    private const int Capacity = 8192;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Assembly Runtime = typeof(OceanAtmosphereVfxController).Assembly;
    // Water.Tests.EditMode has no URP runtime reference.
    private static readonly Type Feature = Runtime.GetType("Water.Ocean.OceanSprayRendererFeature", true);
    private static readonly PropertyInfo ActiveFeature = ActiveInstance(Feature);
    private static readonly PropertyInfo ActiveMist = ActiveInstance(Runtime.GetType("Water.Ocean.OceanSeaMistRendererFeature", true));
    private static readonly string[] FloatGlobals = { Weight, DebugMode, SimulationTime, "_OceanVolumetricMistWeight" };
    private static readonly string[] VectorGlobals =
    {
        LayerScales, Emission, "_OceanSprayAppearance", "_OceanSprayTint", Wind, CoastBounds, CoastParams,
        "_OceanCoastalWaveParams", "_OceanDynamicWaveParams", "_OceanSeaMistProfileParams",
        "_OceanSeaMistLightingParams", "_OceanSeaMistTint"
    };
    private static readonly string[] BufferFields = { "particles", "deadPool", "aliveList", "counters", "indirectArgs" };

    private readonly List<Object> created = new List<Object>();
    private float[] savedFloats;
    private Vector4[] savedVectors;
    private Texture savedCoast;
    private object savedFeature, savedMist;
    private Scene testScene;

    [SetUp]
    public void SaveGlobals()
    {
        savedFloats = FloatGlobals.Select(Shader.GetGlobalFloat).ToArray();
        savedVectors = VectorGlobals.Select(Shader.GetGlobalVector).ToArray();
        savedCoast = Shader.GetGlobalTexture(CoastTexture);
        savedFeature = ActiveFeature.GetValue(null);
        savedMist = ActiveMist.GetValue(null);
        ActiveFeature.SetValue(null, null);
        ActiveMist.SetValue(null, null);
    }

    [TearDown]
    public void RestoreGlobals()
    {
        try
        {
            for (int i = created.Count - 1; i >= 0; --i)
            {
                if (created[i] is IDisposable disposable)
                    disposable.Dispose();
                if (created[i] != null)
                    Object.DestroyImmediate(created[i]);
            }
            created.Clear();
            if (testScene.IsValid())
            {
                EditorSceneManager.ClosePreviewScene(testScene);
                testScene = default;
            }
        }
        finally
        {
            for (int i = 0; i < savedFloats.Length; ++i)
                Shader.SetGlobalFloat(FloatGlobals[i], savedFloats[i]);
            for (int i = 0; i < savedVectors.Length; ++i)
                Shader.SetGlobalVector(VectorGlobals[i], savedVectors[i]);
            Shader.SetGlobalTexture(CoastTexture, savedCoast);
            ActiveFeature.SetValue(null, savedFeature);
            ActiveMist.SetValue(null, savedMist);
        }
    }

    [Test]
    public void ComputeImportsFourIndependentKernels()
    {
        string source = ReadUtf8(ComputePath);
        Assert.That(source, Does.Not.Match(@"(?m)^\s*#\s*include\b"));
        string[] expected = { "CS_InitPool", "CS_PrepareStep", "CS_UpdateSpray", "CS_EmitSpray" };
        var names = Regex.Matches(source, @"(?m)^\s*#pragma\s+kernel\s+(\w+)")
            .Cast<Match>().Select(match => match.Groups[1].Value);
        Assert.That(names, Is.EqualTo(expected));
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(compute, Is.Not.Null);
        uint[] groupX = { 64, 1, 64, 8 };
        for (int i = 0; i < expected.Length; ++i)
        {
            compute.GetKernelThreadGroupSizes(compute.FindKernel(expected[i]), out uint x, out uint y, out uint z);
            Assert.That((x, y, z), Is.EqualTo((groupX[i], i == 3 ? 8u : 1u, 1u)));
        }
        Assert.That(ShaderUtil.GetComputeShaderMessages(compute).Select(message => message.message), Is.Empty);
    }

    [Test]
    public void DrawShaderKeepsSinglePassAndScalarDebugViews()
    {
        string source = ReadUtf8(ShaderPath);
        CheckVariantBudget(source);
        Assert.That(source, Does.Not.Match(@"\bSAMPLER\s*\("));
        Assert.That(source, Does.Contain("Blend One OneMinusSrcAlpha"));
        Assert.That(source, Does.Contain("7.0 - row + localUV.y").And.Contain("/ 8.0").And.Contain("age * 63.0"));
        Assert.That(source, Does.Contain("_SprayFlipbookReady").And.Contain("half4(0.16, 0.05, 0.02, 0.0)"));
        foreach (string threshold in new[] { "0.5", "1.5", "2.5", "3.5" })
            Assert.That(source, Does.Contain("_SprayDebugMode >= " + threshold));
        Type debugEnum = Runtime.GetType("Water.Ocean.SprayDebugMode", true);
        Assert.That(Enum.GetNames(debugEnum), Is.EqualTo(new[] { "None", "EmitHeat", "TypeAndLife", "BacklitScatter", "Overdraw" }));
        Assert.That(Enum.GetValues(debugEnum).Cast<object>().Select(Convert.ToInt32), Is.EqualTo(Enumerable.Range(0, 5)));
        AssertDrawPass(ShaderPath, "Water/Ocean Spray GPU");
    }

    [Test]
    public void FlipbookAndLegacySprayShaderKeepTheirBudgets()
    {
        var flipbook = AssetDatabase.LoadAssetAtPath<Texture2D>(FlipbookPath);
        Assert.That(flipbook, Is.Not.Null);
        Assert.That((flipbook.width, flipbook.height), Is.EqualTo((2048, 2048)));
        Assert.That(((TextureImporter)AssetImporter.GetAtPath(FlipbookPath)).sRGBTexture, Is.False);
        const string legacyPath = "Assets/Shader/OceanSprayAndMist.shader";
        CheckVariantBudget(ReadUtf8(legacyPath));
        AssertDrawPass(legacyPath, "Water/Ocean Spray & Mist");
    }

    [Test]
    public void ProfileStrengthIncreasesAndWeightOnlyMutesLegacyRenderers()
    {
        GpuSprayProfileSettings previous = default;
        foreach (var profile in new[] { BuiltInOceanProfile.CrystalShallows, BuiltInOceanProfile.GoldenCinematic,
                     BuiltInOceanProfile.NordicStorm })
        {
            var settings = OceanAtmosphereVfxController.GetGpuSpraySettingsForProfile(profile);
            foreach (FieldInfo field in typeof(GpuSprayProfileSettings).GetFields().Where(field => field.FieldType == typeof(float)))
                Assert.That((float)field.GetValue(settings), Is.GreaterThan((float)field.GetValue(previous)), field.Name);
            for (int channel = 0; channel < 3; ++channel)
                Assert.That(settings.sprayTint[channel], Is.GreaterThan(previous.sprayTint[channel]));
            previous = settings;
        }

        var controller = Track(new GameObject("E13 VFX")).AddComponent<OceanAtmosphereVfxController>();
        var reef = Track(new GameObject("E13 reef")).AddComponent<ParticleSystem>();
        var crest = Track(new GameObject("E13 crest")).AddComponent<ParticleSystem>();
        var mist = Track(new GameObject("E13 mist")).AddComponent<ParticleSystem>();
        SetField(controller, "reefBreakSpray", reef);
        SetField(controller, "crestSpindrift", crest);
        SetField(controller, "lowSeaMist", mist);
        SetField(controller, "useVolumetricMist", false);
        var profileSettings = OceanAtmosphereVfxController.GetSettingsForProfile(BuiltInOceanProfile.NordicStorm);
        controller.ApplyProfile(BuiltInOceanProfile.NordicStorm);
        Assert.That(Shader.GetGlobalFloat(Weight), Is.EqualTo(1f));
        Assert.That(Shader.GetGlobalVector(LayerScales), Is.EqualTo(new Vector4(1f, 1f, 0f, 0f)));
        Assert.That(reef.GetComponent<ParticleSystemRenderer>().enabled, Is.False);
        Assert.That(crest.GetComponent<ParticleSystemRenderer>().enabled, Is.False);
        Assert.That(mist.GetComponent<ParticleSystemRenderer>().enabled, Is.True);
        Assert.That(reef.emission.enabled && crest.emission.enabled, Is.True);
        Assert.That(reef.emission.rateOverTime.constant, Is.EqualTo(profileSettings.reefRate));
        Assert.That(crest.emission.rateOverTime.constant, Is.EqualTo(profileSettings.crestRate));
        controller.SimulateDeterministic(1.25);
        int reefCount = reef.particleCount;
        int crestCount = crest.particleCount;
        Assert.That(reefCount, Is.GreaterThan(0));
        Assert.That(crestCount, Is.GreaterThan(0));
        Assert.That(mist.randomSeed, Is.EqualTo(503u));

        SetField(controller, "gpuSprayWeight", 0f);
        Invoke(controller, "OnValidate");
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(reef.GetComponent<ParticleSystemRenderer>().enabled, Is.True);
        Assert.That(crest.GetComponent<ParticleSystemRenderer>().enabled, Is.True);
        controller.SimulateDeterministic(1.25);
        Assert.That(reef.particleCount, Is.EqualTo(reefCount));
        Assert.That(crest.particleCount, Is.EqualTo(crestCount));

        SetField(controller, "gpuSprayWeight", 1f);
        SetField(controller, "useGpuSpray", false);
        Invoke(controller, "OnValidate");
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        SetField(controller, "useGpuSpray", true);
        Invoke(controller, "OnValidate");
        controller.enabled = false;
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(reef.GetComponent<ParticleSystemRenderer>().enabled, Is.True);
        Assert.That(crest.GetComponent<ParticleSystemRenderer>().enabled, Is.True);
    }

    [Test]
    public void DisablingSprayMutesBothGpuAndLegacySprayWithoutAffectingMist()
    {
        var controller = Track(new GameObject("E13 Disabled Spray")).AddComponent<OceanAtmosphereVfxController>();
        var reef = Track(new GameObject("E13 disabled reef")).AddComponent<ParticleSystem>();
        var crest = Track(new GameObject("E13 disabled crest")).AddComponent<ParticleSystem>();
        var mist = Track(new GameObject("E13 intact mist")).AddComponent<ParticleSystem>();
        SetField(controller, "reefBreakSpray", reef);
        SetField(controller, "crestSpindrift", crest);
        SetField(controller, "lowSeaMist", mist);
        SetField(controller, "useVolumetricMist", true);
        SetField(controller, "volumetricMistWeight", 1f);
        SetField(controller, "enableSpray", false);

        controller.ApplyProfile(BuiltInOceanProfile.NordicStorm);
        controller.SimulateDeterministic(1.25);
        Invoke(controller, "LateUpdate");

        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
        Assert.That(Shader.GetGlobalVector(LayerScales), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalVector(Emission), Is.EqualTo(Vector4.zero));
        Assert.That(reef.emission.enabled, Is.False);
        Assert.That(crest.emission.enabled, Is.False);
        Assert.That(reef.particleCount, Is.Zero);
        Assert.That(crest.particleCount, Is.Zero);
        Assert.That(reef.GetComponent<ParticleSystemRenderer>().enabled, Is.False);
        Assert.That(crest.GetComponent<ParticleSystemRenderer>().enabled, Is.False);
        Assert.That(Shader.GetGlobalFloat("_OceanVolumetricMistWeight"), Is.EqualTo(1f));
        Assert.That(mist.emission.enabled, Is.True);
    }

    [Test]
    public void InitializesFullPoolAndDisposeReleasesAllResources()
    {
        var (feature, camera) = CreateSimulation();
        Assert.That(Convert.ToInt32(Field(feature, "passEvent").GetValue(feature)), Is.EqualTo(500));
        Assert.That(Feature.GetField("MaxParticles").GetRawConstantValue(), Is.EqualTo(Capacity));
        Warmup(feature, camera, 0);
        Assert.That(ReadArgs(feature), Is.EqualTo(new uint[] { 6, 0, 0, 0 }));
        Assert.That(Read<int>(feature, "counters", 2), Is.EqualTo(new[] { Capacity, 0 }));
        Assert.That(Read<int>(feature, "deadPool", Capacity), Is.EqualTo(Enumerable.Range(0, Capacity)));
        Assert.That(Read<Particle>(feature, "particles", Capacity).All(particle => particle.meta.w == 0f), Is.True);

        var buffers = BufferFields.Select(field => (ComputeBuffer)Field(feature, field).GetValue(feature)).ToArray();
        Shader.SetGlobalFloat(DebugMode, 4f);
        ((IDisposable)feature).Dispose();
        Assert.That(buffers.All(buffer => !buffer.IsValid()), Is.True);
        foreach (string field in BufferFields.Concat(new[] { "material", "pass" }))
            Assert.That(Field(feature, field).GetValue(feature), Is.Null, field);
        Assert.That(ActiveFeature.GetValue(null), Is.Null);
        Assert.That(Shader.GetGlobalFloat(DebugMode), Is.Zero);
        Assert.That(Shader.GetGlobalFloat(Weight), Is.Zero);
    }

    [TestCase(1f, 0f, 0f)]
    [TestCase(0f, 1f, 1f)]
    public void CoastEmitsOffshoreAndOnlyTheEnabledLayer(float layer1, float layer2, float layer)
    {
        var (feature, camera) = CreateSimulation();
        Shader.SetGlobalVector(LayerScales, new Vector4(layer1, layer2, 0f, 0f));
        Warmup(feature, camera, 1);
        Particle[] alive = ReadAlive(feature);
        Assert.That(alive, Is.Not.Empty);
        var mean = Vector3.zero;
        foreach (Particle particle in alive)
        {
            Assert.That(particle.sizeRotType.w, Is.EqualTo(layer));
            Assert.That(particle.velAndLife.x * -0.6f + particle.velAndLife.z * -0.8f, Is.GreaterThan(0f));
            Assert.That(particle.velAndLife.y, Is.GreaterThan(0f));
            mean += (Vector3)particle.posAndAge;
        }
        Assert.That(mean.z / alive.Length, Is.InRange(26f, 34f), "Forward-offset emission window");
        Shader.SetGlobalVector(LayerScales, Vector4.zero);
        DispatchStep(feature, camera);
        Assert.That(ReadAlive(feature), Is.Empty);
    }

    [Test]
    public void RaisedFftSurfaceReturnsSubmergedParticlesToTheDeadPool()
    {
        var (feature, camera) = CreateSimulation();
        var surface = CreateNode("E13 wave surface").AddComponent<FFTOceanSurface>();
        surface.transform.position = Vector3.up * 1.5f;
        surface.BandWeights = new Vector4(1f, 0.5f, 0.25f, 0f);
        var bands = new InitialSpectrumGenerator[3];
        for (int i = 0; i < bands.Length; ++i)
        {
            var target = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Assert.That(target.Create(), Is.True);
            var band = CreateNode("E13 band " + i).AddComponent<InitialSpectrumGenerator>();
            SetField(band, "displacementAndFoam", target);
            SetField(band, "generatedLengthScale", 64f);
            Clear(target, Color.clear);
            bands[i] = band;
        }
        SetField(surface, "bands", bands);
        Warmup(feature, camera, 1);
        Particle[] initial = ReadAlive(feature);
        Assert.That(initial, Is.Not.Empty);
        Assert.That(initial.All(particle => particle.surfaceInfo.x == 1.5f), Is.True);

        foreach (InitialSpectrumGenerator band in bands)
            Clear(band.DisplacementAndFoam, new Color(0f, 4f, 0f, 0f));
        Shader.SetGlobalVector(Emission, Vector4.zero);
        DispatchStep(feature, camera);
        Assert.That(ReadAlive(feature), Is.Empty);
        Assert.That(Read<int>(feature, "deadPool", Capacity), Is.EquivalentTo(Enumerable.Range(0, Capacity)));
    }

    [Test]
    public void WarmupReplaysParticleStateAndFreezesRepeatedCameraRenders()
    {
        var (feature, camera) = CreateSimulation();
        Shader.SetGlobalFloat(SimulationTime, 10f);
        Warmup(feature, camera, 60);
        Particle[] first = Ordered(ReadAlive(feature));
        Assert.That(first, Is.Not.Empty);
        Warmup(feature, camera, 60);
        Assert.That(Ordered(ReadAlive(feature)), Is.EqualTo(first));

        SetField(feature, "lastFrame", int.MinValue);
        SimulateFrame(feature, camera);
        Assert.That(Field(feature, "simStep").GetValue(feature), Is.EqualTo(60u));
        Assert.That(Ordered(ReadAlive(feature)), Is.EqualTo(first));
        Shader.SetGlobalFloat(SimulationTime, 10.02f);
        SimulateFrame(feature, camera);
        Assert.That(Field(feature, "simStep").GetValue(feature), Is.EqualTo(61u));
        Particle[] next = Ordered(ReadAlive(feature));
        SimulateFrame(feature, CreateNode("E13 second camera").AddComponent<Camera>());
        Assert.That(Field(feature, "simStep").GetValue(feature), Is.EqualTo(61u));
        Assert.That(Ordered(ReadAlive(feature)), Is.EqualTo(next));
    }

    [Test]
    public void FullPoolRollsBackFailedClaimsAndReplaysUnderSaturation()
    {
        var (feature, camera) = CreateSimulation();
        Shader.SetGlobalVector(Emission, new Vector4(0f, 100000f, 0.1f, 0.5f));
        Warmup(feature, camera, 4);
        Particle[] first = Ordered(ReadAlive(feature));
        Assert.That(first.Length, Is.EqualTo(Capacity));
        Warmup(feature, camera, 4);
        Assert.That(Ordered(ReadAlive(feature)), Is.EqualTo(first));
        // Run the uncapped real-time path when all slots are already occupied.
        DispatchStep(feature, camera);
        Assert.That(ReadAlive(feature).Length, Is.EqualTo(Capacity));
        Assert.That(Read<int>(feature, "counters", 2), Is.EqualTo(new[] { 0, Capacity }));
    }

    private (ScriptableObject feature, Camera camera) CreateSimulation()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer
            || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat))
            Assert.Ignore("Compute shaders, indirect arguments and float textures are required for GPU spray readback.");

        testScene = EditorSceneManager.NewPreviewScene();
        var feature = Track(ScriptableObject.CreateInstance(Feature));
        Assert.That(ActiveFeature.GetValue(null), Is.SameAs(feature));
        var camera = CreateNode("E13 camera").AddComponent<Camera>();
        camera.enabled = false;
        camera.transform.position = Vector3.up * 5f;
        var coast = Track(new Texture2D(2, 2, TextureFormat.RGBAFloat, false, true));
        coast.SetPixels(Enumerable.Repeat(new Color(0.35f, 0.4f, 0.6f, 0.8f), 4).ToArray());
        coast.Apply();
        Shader.SetGlobalTexture(CoastTexture, coast);
        Shader.SetGlobalVector(CoastBounds, new Vector4(-160f, -160f, 1f / 320f, 1f / 320f));
        Shader.SetGlobalVector(CoastParams, new Vector4(1f, 20f, 1f, 0f));
        Shader.SetGlobalVector("_OceanCoastalWaveParams", Vector4.zero);
        Shader.SetGlobalVector("_OceanDynamicWaveParams", Vector4.zero);
        Shader.SetGlobalVector(Wind, new Vector4(0.6f, 0.8f, 1f, 0f));
        Shader.SetGlobalVector(Emission, new Vector4(0f, 5f, 0.1f, 0.5f));
        Shader.SetGlobalVector("_OceanSprayAppearance", new Vector4(1f, 9f, 1f, 1f));
        Shader.SetGlobalVector(LayerScales, new Vector4(1f, 1f, 0f, 0f));
        Shader.SetGlobalFloat(Weight, 1f);
        return (feature, camera);
    }

    private void AssertDrawPass(string path, string name)
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
        Assert.That(shader, Is.Not.Null);
        Assert.That(shader.name, Is.EqualTo(name));
        var material = Track(new Material(shader));
        Assert.That(material.passCount, Is.EqualTo(1));
        Assert.That(material.FindPass("UniversalForward"), Is.Zero);
        ShaderUtil.CompilePass(material, 0, true);
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
    }

    private static void CheckVariantBudget(string source)
    {
        Assert.That(source, Does.Not.Match(@"(?m)^\s*#pragma\s+(shader_feature|multi_compile)"));
        Assert.That(Regex.Matches(source, @"\bPass\s*\{").Count, Is.EqualTo(1));
    }

    private static string ReadUtf8(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3), Is.Not.EqualTo(new byte[] { 0xef, 0xbb, 0xbf }), path);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static void Warmup(ScriptableObject feature, Camera camera, int steps)
    {
        Assert.That(Invoke(feature, "WarmupDeterministic", camera, 10d, steps, 1f / 60f), Is.EqualTo(true));
    }

    private static void DispatchStep(ScriptableObject feature, Camera camera)
    {
        using var cmd = new CommandBuffer();
        Invoke(feature, "BindSimulation", cmd, camera, 1f / 60f);
        Invoke(feature, "Step", cmd, false);
        Graphics.ExecuteCommandBuffer(cmd);
    }

    private static void SimulateFrame(ScriptableObject feature, Camera camera)
    {
        using var cmd = new CommandBuffer();
        Invoke(feature, "SimulateFrame", cmd, camera);
        Graphics.ExecuteCommandBuffer(cmd);
    }

    private static uint[] ReadArgs(ScriptableObject feature) => Read<uint>(feature, "indirectArgs", 4);

    private static Particle[] ReadAlive(ScriptableObject feature)
    {
        uint[] args = ReadArgs(feature);
        Assert.That((args[0], args[2], args[3]), Is.EqualTo((6u, 0u, 0u)));
        Assert.That(args[1], Is.LessThanOrEqualTo((uint)Capacity));
        int[] counts = Read<int>(feature, "counters", 2);
        Assert.That(counts[1], Is.EqualTo((int)args[1]));
        Assert.That(counts[0] + counts[1], Is.EqualTo(Capacity));
        int[] indices = Read<int>(feature, "aliveList", counts[1]);
        Assert.That(indices.Distinct().Count(), Is.EqualTo(indices.Length));
        Particle[] pool = Read<Particle>(feature, "particles", Capacity);
        Assert.That(pool.Count(particle => particle.meta.w == 1f), Is.EqualTo(counts[1]));
        return indices.Select(index => pool[index]).ToArray();
    }

    private static Particle[] Ordered(Particle[] particles) => particles.OrderBy(p => p.meta.x)
        .ThenBy(p => p.posAndAge.w).ThenBy(p => p.posAndAge.x).ThenBy(p => p.posAndAge.z).ToArray();

    private static T[] Read<T>(ScriptableObject feature, string field, int count) where T : struct
    {
        var values = new T[count];
        if (count > 0)
            ((ComputeBuffer)Field(feature, field).GetValue(feature)).GetData(values, 0, 0, count);
        return values;
    }

    private static void Clear(RenderTexture target, Color color)
    {
        var previous = RenderTexture.active;
        RenderTexture.active = target;
        try
        {
            GL.Clear(false, true, color);
        }
        finally
        {
            RenderTexture.active = previous;
        }
    }

    private GameObject CreateNode(string name)
    {
        var node = Track(new GameObject(name));
        SceneManager.MoveGameObjectToScene(node, testScene);
        return node;
    }

    private static PropertyInfo ActiveInstance(Type type) =>
        type.GetProperty("ActiveInstance", BindingFlags.Static | BindingFlags.NonPublic);

    private static FieldInfo Field(object instance, string name) => instance.GetType().GetField(name, PrivateInstance);

    private static void SetField(object instance, string name, object value) => Field(instance, name).SetValue(instance, value);

    private static object Invoke(object instance, string name, params object[] args) => instance.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(instance, args);

    private T Track<T>(T item) where T : Object
    {
        created.Add(item);
        return item;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Particle
    {
        public Vector4 posAndAge;
        public Vector4 velAndLife;
        public Vector4 sizeRotType;
        public Vector4 meta;
        public Vector4 surfaceInfo;
    }
}
