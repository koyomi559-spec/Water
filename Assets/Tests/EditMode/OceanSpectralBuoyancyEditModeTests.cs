using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanSpectralBuoyancyEditModeTests
{
    private const string ShaderPath = "Assets/Shader/OceanBuoyancyQuery.compute";
    private const int Resolution = 64;
    private const float SeaLevel = 2f;
    private const string CoastTexture = "_OceanCoastalFieldTex";
    private static readonly string[] VectorGlobals =
    {
        "_OceanCoastalFieldBounds", "_OceanCoastalFieldParams", "_OceanCoastalWaveParams",
        "_OceanShoreDampZone", "_OceanShoreDampParams", "_OceanMainWaveParams", "_OceanCausticsParams",
        "_OceanWindDirection"
    };
    private static readonly string[] FloatGlobals = { "_OceanSimulationTime", "_OceanWaveHeightScale" };
    private static readonly string[] TextureGlobals = { CoastTexture, "_OceanMainDisplacementTex", "_OceanCausticsTex" };
    private readonly Vector4[] savedVectors = new Vector4[VectorGlobals.Length];
    private readonly float[] savedFloats = new float[FloatGlobals.Length];
    private readonly Texture[] savedTextures = new Texture[TextureGlobals.Length];
    private readonly List<Texture2D> textures = new List<Texture2D>();
    private Scene preview;
    private RenderTexture oldActive;

    [SetUp]
    public void SetUp()
    {
        oldActive = RenderTexture.active;
        for (int i = 0; i < VectorGlobals.Length; i++)
            savedVectors[i] = Shader.GetGlobalVector(VectorGlobals[i]);
        for (int i = 0; i < FloatGlobals.Length; i++)
            savedFloats[i] = Shader.GetGlobalFloat(FloatGlobals[i]);
        for (int i = 0; i < TextureGlobals.Length; i++)
            savedTextures[i] = Shader.GetGlobalTexture(TextureGlobals[i]);

        Shader.SetGlobalVector("_OceanCoastalFieldParams", Vector4.zero);
        Shader.SetGlobalVector("_OceanShoreDampParams", Vector4.zero);
        preview = EditorSceneManager.NewPreviewScene();
    }

    [TearDown]
    public void TearDown()
    {
        OceanBuoyancyQueryManager.ReleaseAll();
        if (preview.IsValid())
            EditorSceneManager.ClosePreviewScene(preview);
        for (int i = 0; i < TextureGlobals.Length; i++)
            Shader.SetGlobalTexture(TextureGlobals[i], savedTextures[i]);
        for (int i = 0; i < VectorGlobals.Length; i++)
            Shader.SetGlobalVector(VectorGlobals[i], savedVectors[i]);
        for (int i = 0; i < FloatGlobals.Length; i++)
            Shader.SetGlobalFloat(FloatGlobals[i], savedFloats[i]);
        RenderTexture.active = oldActive;
        foreach (Texture2D texture in textures)
            Object.DestroyImmediate(texture);
        textures.Clear();
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void KernelImportsWithoutMessagesAndKeepsTheSourceSelfContained()
    {
        byte[] source = File.ReadAllBytes(ShaderPath);
        bool hasBom = source.Length >= 3 && source[0] == 0xef && source[1] == 0xbb && source[2] == 0xbf;
        Assert.That(hasBom, Is.False);
        string text = new System.Text.UTF8Encoding(false, true).GetString(source);
        StringAssert.DoesNotContain("#include", text);
        StringAssert.DoesNotContain("_OceanDynamicWaveTex", text);

        ComputeShader shader = LoadShader();
        Assert.That(ShaderUtil.GetComputeShaderMessages(shader), Is.Empty);
        int kernel = shader.FindKernel("CS_QueryBuoyancyProbes");
        shader.GetKernelThreadGroupSizes(kernel, out uint x, out uint y, out uint z);
        Assert.That((x, y, z), Is.EqualTo((64u, 1u, 1u)));
    }

    [Test]
    public void FourUnderRelaxedFpiStepsRecoverHeightNormalAndTrueResidual()
    {
        RequireD3D11();
        FFTOceanSurface surface = CreateSurface(AffineDisplacement);
        using var manager = new OceanBuoyancyQueryManager(LoadShader());
        Vector2 query = new Vector2(3f, -2f);
        var sample = Query(manager, surface, query, 1d);

        Vector2 exactRest = new Vector2((query.x - 0.6f) / 1.4f, (query.y + 0.4f) / 1.3f);
        float reference = SeaLevel + AffineDisplacement(exactRest.x, exactRest.y).g;
        float direct = SeaLevel + AffineDisplacement(query.x, query.y).g;
        Assert.That(Mathf.Abs(sample.heightDispFoam.x - reference), Is.LessThan(Mathf.Abs(direct - reference) * 0.02f));
        Assert.That(sample.heightDispFoam.x, Is.EqualTo(reference).Within(0.005f));
        // C-13: W channel now reports true FPI residual length(restXZ + dispXZ - queryXZ), near 0 on converged affine field.
        Assert.That(sample.normalAndFpiShift.w, Is.LessThan(0.01f));
        Vector3 normal = new Vector3(-0.5f / 1.4f, 1f, 0.23f / 1.3f).normalized;
        Assert.That(Vector3.Distance((Vector3)sample.normalAndFpiShift, normal), Is.LessThan(0.002f));
    }

    [Test]
    public void UnderRelaxedFpiStaysBoundedOnSteepBreakingWave()
    {
        RequireD3D11();
        // Steep folding wave where dDx/dx = -1.25 (J = -0.25 < 0) would diverge under undamped Picard iteration.
        FFTOceanSurface surface = CreateSurface((x, z) => new Color(
            Mathf.Clamp(-1.25f * x, -6f, 6f),
            Mathf.Sin(x * 0.4f) * 2.0f,
            Mathf.Clamp(-1.15f * z, -6f, 6f),
            0.5f));
        using var manager = new OceanBuoyancyQueryManager(LoadShader());
        var sample = Query(manager, surface, new Vector2(2f, -1.5f), 1d);

        Assert.That(float.IsFinite(sample.heightDispFoam.x), Is.True);
        Assert.That(float.IsFinite(sample.normalAndFpiShift.w), Is.True);
        Assert.That(sample.normalAndFpiShift.w, Is.GreaterThanOrEqualTo(0f));
        Assert.That(sample.normalAndFpiShift.w, Is.LessThanOrEqualTo(10f));
    }

    [Test]
    public void ProbeRadiusSelectsMipsAndBandsAndLegacyShoreWeightsAreApplied()
    {
        RequireD3D11();
        FFTOceanSurface surface = CreateSurface((_, _) => new Color(0f, 1f, 0f, 0.4f),
            coarseHeight: 3f);
        AddBand(surface, 1, (_, _) => new Color(0f, 2f, 0f, 0.2f));
        AddBand(surface, 2, (_, _) => new Color(0f, -1f, 0f, 0.1f));
        surface.BandWeights = new Vector4(1f, 0.5f, 0.25f, 10f);
        using var manager = new OceanBuoyancyQueryManager(LoadShader());
        Shader.SetGlobalVector("_OceanShoreDampZone", new Vector4(0f, 0f, 1f, 5f));
        Shader.SetGlobalVector("_OceanShoreDampParams", new Vector4(0.5f, 0.25f, 1f, 0f));

        var fine = Query(manager, surface, Vector2.zero, 0d);
        var coarse = Query(manager, surface, Vector2.zero, 0d, radius: 2f);
        Assert.That(fine.heightDispFoam.x, Is.EqualTo(SeaLevel + (1f + 1f - 0.25f) * 0.5f).Within(0.002f));
        Assert.That(fine.heightDispFoam.w, Is.EqualTo((0.4f + 0.1f + 0.025f) * 0.25f).Within(0.002f));
        Assert.That(coarse.heightDispFoam.x - fine.heightDispFoam.x, Is.EqualTo(1f).Within(0.002f));
    }

    [Test]
    public void CoastalSwashMatchesAnalyticWaterlineAndBreakerAddsFoam()
    {
        RequireD3D11();
        FFTOceanSurface surface = CreateSurface((_, _) => new Color(0f, 0.5f, 0f, 0f));
        using var manager = new OceanBuoyancyQueryManager(LoadShader());
        Vector2 query = Vector2.zero;
        const float height = 1f;
        const float wavelength = 10f;
        const float speed = 2f;
        const float time = 0.75f;
        Shader.SetGlobalVector("_OceanCoastalFieldBounds", new Vector4(-16f, -16f, 1f / 32f, 1f / 32f));
        Shader.SetGlobalVector("_OceanCoastalWaveParams", new Vector4(wavelength, speed, height, 8f));

        var open = Query(manager, surface, query, time);
        SetCoastalField(depth: 0f, sdf: 0f, breaker: 1f, swash: 1f);
        var shore = Query(manager, surface, query, time);
        float expectedSwash = height * 0.22f * (0.68f * Pulse(-time * speed * 2f * Mathf.PI / wavelength)
            + 0.32f * Pulse(1.9f + 16f * 0.07f - time * speed * 2f * Mathf.PI / (wavelength * 0.71f)));
        Assert.That(open.heightDispFoam.x, Is.EqualTo(SeaLevel + 0.5f).Within(0.002f));
        Assert.That(shore.heightDispFoam.x, Is.EqualTo(SeaLevel + 0.5f * 0.12f + expectedSwash).Within(0.002f));
        Assert.That(shore.heightDispFoam.w, Is.GreaterThan(0f));

        SetCoastalField(depth: 1.2f, sdf: 5f, breaker: 1f, swash: 0f);
        float crestFoam = 0f;
        for (int i = 0; i < 8; i++)
            crestFoam = Mathf.Max(crestFoam, Query(manager, surface, query, i * 0.625d).heightDispFoam.w);
        Assert.That(crestFoam, Is.GreaterThan(0.01f));
    }

    [Test]
    public void BatchClipsAt256ProbesAndSyncReplayIsDeterministic()
    {
        RequireD3D11();
        Assert.That(Marshal.SizeOf<BuoyancyProbeInput>(), Is.EqualTo(16));
        Assert.That(Marshal.SizeOf<BuoyancyProbeOutput>(), Is.EqualTo(32));
        Assert.That(OceanBuoyancyQueryManager.MaxProbes * Marshal.SizeOf<BuoyancyProbeOutput>(), Is.EqualTo(8192));
        Assert.That(OceanBuoyancyQueryManager.RingSlotCount, Is.EqualTo(3));

        FFTOceanSurface surface = CreateSurface(AffineDisplacement);
        using var manager = new OceanBuoyancyQueryManager(LoadShader());
        var inputs = new BuoyancyProbeInput[300];
        for (int i = 0; i < inputs.Length; i++)
            inputs[i] = Input(new Vector2(i / 16f, -2f));
        var first = new BuoyancyProbeOutput[inputs.Length];
        var second = new BuoyancyProbeOutput[inputs.Length];
        Assert.That(manager.EvaluateSyncForProbe(surface, 12d, inputs, first), Is.EqualTo(256));
        Assert.That(manager.EvaluateSyncForProbe(surface, 12d, inputs, second), Is.EqualTo(256));
        Assert.That(second, Is.EqualTo(first));
        Assert.That(first[255].heightDispFoam.x, Is.GreaterThan(first[0].heightDispFoam.x));
        Assert.That(first[256], Is.EqualTo(default(BuoyancyProbeOutput)));
        Assert.That(manager.ScheduleAsyncQuery(surface, 12d, inputs), Is.Zero, "Gameplay submission is PlayMode only.");
    }

    [UnityTest]
    public IEnumerator RingReadbacksRouteProbeRangesAndExtrapolateWithATimeCap()
    {
        RequireD3D11();
        if (!SystemInfo.supportsAsyncGPUReadback)
            Assert.Ignore("Async GPU readback unavailable.");

        FFTOceanSurface surface = CreateSurface(AffineDisplacement);
        using var manager = new OceanBuoyancyQueryManager(LoadShader());
        var leading = new OceanBuoyancyQueryManager.QueryHistory();
        var history = new OceanBuoyancyQueryManager.QueryHistory();
        var firstInputs = new[] { Input(new Vector2(2f, 0f)) };
        var secondInputs = new[] { Input(new Vector2(6f, 0f)) };
        float firstExpected = Query(manager, surface, new Vector2(2f, 0f), 1d).heightDispFoam.x;
        float secondExpected = Query(manager, surface, new Vector2(6f, 0f), 1.1d).heightDispFoam.x;

        Assert.That(manager.BeginAsyncBatch(1), Is.True);
        Assert.That(manager.AppendAsyncQuery(surface, 1d, secondInputs, leading), Is.EqualTo(1));
        Assert.That(manager.AppendAsyncQuery(surface, 1d, firstInputs, history), Is.EqualTo(1));
        manager.SubmitAsyncBatch();
        Assert.That(manager.BeginAsyncBatch(1), Is.False);
        for (int i = 0; i < 120 && history.Count == 0; i++)
            yield return null;

        Assert.That(history.Count, Is.EqualTo(1));
        Assert.That(leading.Count, Is.EqualTo(1));
        Assert.That(history.Sample(0, 1d).heightDispFoam.x, Is.EqualTo(firstExpected).Within(0.002f));
        Assert.That(leading.Sample(0, 1d).heightDispFoam.x, Is.EqualTo(secondExpected).Within(0.002f));

        // C-40: Moving horizontally across a static slope must subtract convective dot(deltaXZ, slope), yielding ~0 vertical water speed.
        Assert.That(manager.BeginAsyncBatch(2), Is.True);
        Assert.That(manager.AppendAsyncQuery(surface, 1.1d, secondInputs, history), Is.EqualTo(1));
        manager.SubmitAsyncBatch();
        for (int i = 0; i < 120 && Mathf.Abs(history.Sample(0, 1.1d).heightDispFoam.x - secondExpected) > 0.01f; i++)
            yield return null;

        Assert.That(history.Sample(0, 1.1d).heightDispFoam.x, Is.EqualTo(secondExpected).Within(0.005f));
        Assert.That(Mathf.Abs(history.WaterVerticalVelocity(0)), Is.LessThan(0.05f),
            "Moving probe across static slope must not fabricate Eulerian vertical water velocity.");

        // Stationary probe with genuine Eulerian surface rise (band weight increase) extrapolates with 0.05s cap.
        surface.BandWeights = new Vector4(1.5f, 1f, 1f, 1f);
        float risenExpected = Query(manager, surface, new Vector2(6f, 0f), 1.2d).heightDispFoam.x;
        Assert.That(manager.BeginAsyncBatch(3), Is.True);
        Assert.That(manager.AppendAsyncQuery(surface, 1.2d, secondInputs, history), Is.EqualTo(1));
        manager.SubmitAsyncBatch();
        for (int i = 0; i < 120 && Mathf.Abs(history.WaterVerticalVelocity(0)) < 0.5f; i++)
            yield return null;

        float expectedCapped = risenExpected + (risenExpected - secondExpected) * 0.5f;
        Assert.That(history.Sample(0, 2d).heightDispFoam.x, Is.EqualTo(expectedCapped).Within(0.01f));

        for (int i = 0; i < OceanBuoyancyQueryManager.RingSlotCount; i++)
        {
            Assert.That(manager.BeginAsyncBatch(4 + i), Is.True);
            Assert.That(manager.AppendAsyncQuery(surface, 1.3d + i * 0.1d, firstInputs, history), Is.EqualTo(1));
            manager.SubmitAsyncBatch();
        }
        Assert.That(manager.BeginAsyncBatch(7), Is.False);
        manager.Dispose();
        Assert.That(manager.BeginAsyncBatch(8), Is.False);
    }

    [Test]
    public void ExistingFieldsAndCpuFallbackPreserveLegacyRestPose()
    {
        var buoy = NewNode("Buoy").AddComponent<OceanBuoyancy>();
        Vector3 rest = new Vector3(11f, 0.15f, 11f);
        buoy.SetRestPose(rest, 33f);
        using var serialized = new SerializedObject(buoy);
        var fields = new (string Name, Type Type)[]
        {
            ("oceanSurface", typeof(FFTOceanSurface)), ("restPosition", typeof(Vector3)),
            ("restYawDegrees", typeof(float)), ("captureRestPoseOnAwake", typeof(bool)),
            ("waterLevelOffset", typeof(float)), ("hullRadius", typeof(float)), ("heaveStrength", typeof(float)),
            ("tiltStrength", typeof(float)), ("maxTiltDegrees", typeof(float)), ("yawDriftDegrees", typeof(float)),
            ("responseSmoothing", typeof(float))
        };
        foreach (var field in fields)
        {
            Assert.That(serialized.FindProperty(field.Name), Is.Not.Null, field.Name);
            Assert.That(typeof(OceanBuoyancy).GetField(field.Name, BindingFlags.Instance | BindingFlags.NonPublic)?.FieldType,
                Is.EqualTo(field.Type), field.Name);
        }

        buoy.EvaluateAtTime(4d);
        Vector3 expected = buoy.transform.position;
        buoy.EvaluateAtTimeWithGpuSync(1d);
        buoy.EvaluateAtTimeWithGpuSync(4d, snapImmediately: false);
        AssertRestXZ(buoy, rest);
        buoy.EvaluateAtTimeWithGpuSync(4d);
        Assert.That(buoy.transform.position, Is.EqualTo(expected));
        Assert.That(buoy.IsUsingGpuBuoyancy, Is.False);

        FFTOceanSurface unready = NewNode("UnreadyOcean").AddComponent<FFTOceanSurface>();
        serialized.FindProperty("oceanSurface").objectReferenceValue = unready;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        buoy.EvaluateAtTime(4d);
        expected = buoy.transform.position;
        buoy.EvaluateAtTimeWithGpuSync(4d);
        Assert.That(buoy.IsUsingGpuBuoyancy, Is.False);
        Assert.That(buoy.transform.position, Is.EqualTo(expected));
        AssertRestXZ(buoy, rest);
    }

    [Test]
    public void AnchoredSyncReportsWaterStateAndClampsHorizontalDrift()
    {
        RequireD3D11();
        FFTOceanSurface surface = CreateSurface((_, _) => new Color(2f, 1.5f, -4f, 0.32f));
        var buoy = NewNode("AnchoredBuoy").AddComponent<OceanBuoyancy>();
        Vector3 rest = new Vector3(0f, SeaLevel, 0f);
        buoy.SetRestPose(rest, 0f);
        using var serialized = new SerializedObject(buoy);
        serialized.FindProperty("oceanSurface").objectReferenceValue = surface;
        serialized.FindProperty("maxHorizontalDrift").floatValue = 0.25f;
        serialized.ApplyModifiedPropertiesWithoutUndo();

        buoy.EvaluateAtTimeWithGpuSync(3d);
        Assert.That(buoy.IsUsingGpuBuoyancy, Is.True);
        Assert.That(buoy.CurrentWaterHeight, Is.EqualTo(3.5f).Within(0.002f));
        Assert.That(buoy.CurrentFoam, Is.EqualTo(0.32f).Within(0.002f));
        Assert.That(buoy.CurrentWaterNormal, Is.EqualTo(Vector3.up));
        Assert.That(buoy.CurrentSubmersionDepth, Is.EqualTo(3.5f - buoy.transform.position.y).Within(0.002f));
        Assert.That(buoy.CurrentWorldVelocity, Is.EqualTo(Vector3.zero));
        Assert.That(Vector2.Distance(Vector2.zero, new Vector2(buoy.transform.position.x, buoy.transform.position.z)),
            Is.EqualTo(0.25f).Within(0.002f));

        serialized.Update();
        serialized.FindProperty("useGpuBuoyancy").boolValue = false;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        buoy.EvaluateAtTimeWithGpuSync(3d, snapImmediately: false);
        Assert.That(buoy.IsUsingGpuBuoyancy, Is.False);
        AssertRestXZ(buoy, rest);
        Assert.That(buoy.CurrentFoam, Is.Zero);
    }

    [Test]
    public void ProbeForceCombinesArchimedesAndLinearQuadraticDrag()
    {
        Vector3 dry = OceanBuoyancy.CalculateProbeForce(-0.1f, 1f, Vector3.one, 50f, 2f, 3f);
        Vector3 shallow = OceanBuoyancy.CalculateProbeForce(0.25f, 1f, Vector3.zero, 50f, 2f, 3f);
        Vector3 deep = OceanBuoyancy.CalculateProbeForce(0.8f, 1f, Vector3.zero, 50f, 2f, 3f);
        Vector3 slow = OceanBuoyancy.CalculateProbeForce(1f, 1f, Vector3.right, 50f, 2f, 3f);
        Vector3 fast = OceanBuoyancy.CalculateProbeForce(2f, 1f, 2f * Vector3.right, 50f, 2f, 3f);
        Assert.That(dry, Is.EqualTo(Vector3.zero));
        Assert.That(shallow, Is.EqualTo(Vector3.up * 12.5f));
        Assert.That(deep, Is.EqualTo(Vector3.up * 40f));
        Assert.That(slow, Is.EqualTo(new Vector3(-5f, 50f, 0f)));
        Assert.That(fast, Is.EqualTo(new Vector3(-16f, 50f, 0f)));
        Assert.That(OceanBuoyancy.CalculateProbeForce(1f, 1f, Vector3.one * float.MaxValue, 50f, 2f, 3f),
            Is.EqualTo(Vector3.zero));

        // C-12: maxDragRate prevents explicit Euler translational velocity reversal on fast bodies.
        Vector3 clamped = OceanBuoyancy.CalculateProbeForce(1f, 1f, Vector3.right * 100f, 0f, 2f, 3f, maxDragRate: 50f);
        Assert.That(clamped.x, Is.EqualTo(-5000f).Within(1e-3f));

        string buoyancySource = File.ReadAllText("Assets/Scripts/Ocean/OceanBuoyancy.cs");
        StringAssert.Contains("ForceMode.VelocityChange", buoyancySource);
        StringAssert.DoesNotContain("body.mass * angularWaterDrag", buoyancySource);
    }

    [Test]
    public void WakeCruiseController_UsesRealGpuFftProbesInDeterministicEvaluation()
    {
        RequireD3D11();
        FFTOceanSurface surface = CreateSurface((_, _) => new Color(0f, 1.75f, 0f, 0f));
        var boat = NewNode("BL-R07 GPU Cruiser").AddComponent<OceanWakeCruiseController>();
        using (var serialized = new SerializedObject(boat))
        {
            serialized.FindProperty("oceanSurface").objectReferenceValue = surface;
            serialized.FindProperty("draftOffset").floatValue = -0.15f;
            serialized.FindProperty("followWaveHeight").boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        Assert.That(boat.EvaluateDeterministicPose(1d, useGpuSync: true), Is.True);
        Assert.That(boat.IsUsingGpuBuoyancy, Is.True);
        Assert.That(boat.transform.position.y, Is.EqualTo(SeaLevel + 1.75f - 0.15f).Within(0.005f));
    }

    private static ComputeShader LoadShader()
    {
        var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        return shader;
    }

    private static void RequireD3D11()
    {
        if (!SystemInfo.supportsComputeShaders || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            Assert.Ignore("The GPU contract is tested on D3D11.");
    }

    private static void AssertRestXZ(OceanBuoyancy buoy, Vector3 rest)
    {
        Assert.That(buoy.transform.position.x, Is.EqualTo(rest.x));
        Assert.That(buoy.transform.position.z, Is.EqualTo(rest.z));
    }

    private GameObject NewNode(string name)
    {
        var go = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave);
        SceneManager.MoveGameObjectToScene(go, preview);
        return go;
    }

    private FFTOceanSurface CreateSurface(Func<float, float, Color> displacement, float? coarseHeight = null)
    {
        var surface = NewNode("SyntheticOcean").AddComponent<FFTOceanSurface>();
        surface.transform.position = Vector3.up * SeaLevel;
        AddBand(surface, 0, displacement, coarseHeight);
        return surface;
    }

    private void AddBand(FFTOceanSurface surface, int index, Func<float, float, Color> displacement,
        float? coarseHeight = null)
    {
        var band = NewNode("SyntheticBand").AddComponent<InitialSpectrumGenerator>();
        var renderTexture = new RenderTexture(Resolution, Resolution, 0, RenderTextureFormat.ARGBFloat,
            RenderTextureReadWrite.Linear) { useMipMap = true, autoGenerateMips = false, hideFlags = HideFlags.HideAndDontSave };
        Assert.That(renderTexture.Create(), Is.True);
        SetPrivateField(band, "displacementAndFoam", renderTexture);
        SetPrivateField(band, "hasSpectrum", true);
        SetPrivateField(band, "generatedLengthScale", (float)Resolution);
        var bands = (InitialSpectrumGenerator[])surface.Bands;
        bands[index] = band;

        // Coordinate zero maps to the first texel center, as it does for the real IFFT textures.
        var upload = NewTexture(Resolution, mipChain: true);
        for (int mip = 0; mip < upload.mipmapCount; mip++)
        {
            int size = Resolution >> mip;
            var colors = new Color[size * size];
            for (int i = 0; i < colors.Length; i++)
            {
                int x = (i % size) << mip, z = (i / size) << mip;
                Color value = displacement(x < 32 ? x : x - Resolution, z < 32 ? z : z - Resolution);
                if (mip > 0 && coarseHeight.HasValue)
                    value.g = coarseHeight.Value;
                colors[i] = value;
            }
            upload.SetPixels(colors, mip);
        }
        upload.Apply(updateMipmaps: false);
        for (int mip = 0; mip < upload.mipmapCount; mip++)
            Graphics.CopyTexture(upload, 0, mip, renderTexture, 0, mip);
    }

    private Texture2D NewTexture(int size, bool mipChain)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBAFloat, mipChain, linear: true)
            { hideFlags = HideFlags.HideAndDontSave };
        textures.Add(texture);
        return texture;
    }

    private void SetCoastalField(float depth, float sdf, float breaker, float swash)
    {
        Texture2D coast = NewTexture(1, mipChain: false);
        coast.SetPixel(0, 0, new Color(depth, sdf, 1f, 0f));
        coast.Apply();
        Shader.SetGlobalTexture(CoastTexture, coast);
        Shader.SetGlobalVector("_OceanCoastalFieldParams", new Vector4(1f, 16f, breaker, swash));
    }

    private static void SetPrivateField(object target, string field, object value)
    {
        FieldInfo member = target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(member, Is.Not.Null, field);
        member.SetValue(target, value);
    }

    private static BuoyancyProbeInput Input(Vector2 point, float radius = 0.2f) =>
        new BuoyancyProbeInput { worldXZRadiusMip = new Vector4(point.x, point.y, radius, 0f) };

    private static BuoyancyProbeOutput Query(OceanBuoyancyQueryManager manager, FFTOceanSurface surface,
        Vector2 point, double time, float radius = 0.2f)
    {
        var result = new BuoyancyProbeOutput[1];
        Assert.That(manager.EvaluateSyncForProbe(surface, time, new[] { Input(point, radius) }, result), Is.EqualTo(1));
        return result[0];
    }

    private static Color AffineDisplacement(float x, float z) =>
        new Color(0.4f * x + 0.6f, 0.5f * x - 0.23f * z, 0.3f * z - 0.4f, 0.25f);

    private static float Pulse(float phase) => Mathf.SmoothStep(0f, 1f, Mathf.Sin(phase) * 0.5f + 0.5f);
}
