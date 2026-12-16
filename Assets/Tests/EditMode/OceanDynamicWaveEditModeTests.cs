using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanDynamicWaveEditModeTests
{
    private const string ComputePath = "Assets/Shader/OceanDynamicWave.compute";
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";
    private const string MotionShaderPath = "Assets/Shader/OceanMotionVectors.shader";
    private const string CoastTexture = "_OceanCoastalFieldTex";
    private const string CoastBounds = "_OceanCoastalFieldBounds";
    private const string CoastParams = "_OceanCoastalFieldParams";
    private const int Resolution = OceanDynamicWaveSimulator.Resolution;
    private const int Center = Resolution / 2;
    private const float Dt = 1f / 60f;
    private const float CellSize = 64f / Resolution;
    private static readonly int[] TextureIds =
    {
        OceanDynamicWaveSimulator.DynamicWaveTexId, Shader.PropertyToID(CoastTexture)
    };
    private static readonly int[] VectorIds =
    {
        OceanDynamicWaveSimulator.DynamicWaveBoundsId, OceanDynamicWaveSimulator.DynamicWaveParamsId,
        Shader.PropertyToID(CoastBounds), Shader.PropertyToID(CoastParams),
        Shader.PropertyToID("_OceanCoastalWaveParams")
    };

    private readonly Texture[] savedTextures = new Texture[TextureIds.Length];
    private readonly Vector4[] savedVectors = new Vector4[VectorIds.Length];
    private Scene previewScene;
    private Texture2D coastalField;

    [SetUp]
    public void SetUp()
    {
        for (int i = 0; i < TextureIds.Length; i++)
            savedTextures[i] = Shader.GetGlobalTexture(TextureIds[i]);
        for (int i = 0; i < VectorIds.Length; i++)
            savedVectors[i] = Shader.GetGlobalVector(VectorIds[i]);
        Shader.SetGlobalVector(CoastParams, Vector4.zero);
        previewScene = EditorSceneManager.NewPreviewScene();
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (previewScene.IsValid())
                EditorSceneManager.ClosePreviewScene(previewScene);
        }
        finally
        {
            for (int i = 0; i < TextureIds.Length; i++)
                Shader.SetGlobalTexture(TextureIds[i], savedTextures[i]);
            for (int i = 0; i < VectorIds.Length; i++)
                Shader.SetGlobalVector(VectorIds[i], savedVectors[i]);
            if (coastalField != null)
                Object.DestroyImmediate(coastalField);
            coastalField = null;
        }
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void ComputeIsSelfContainedAndImportsThreeEightByEightKernels()
    {
        string source = ReadUtf8WithoutBom(ComputePath);
        Assert.That(source, Does.Not.Match(@"(?m)^\s*#include\b"));
        Assert.That(Regex.Matches(source, @"(?m)^\s*#pragma\s+kernel\b").Count, Is.EqualTo(3));
        Assert.That(Marshal.SizeOf<OceanWaveInteractorData>(), Is.EqualTo(48));

        ComputeShader compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(compute, Is.Not.Null);
        Assert.That(ShaderUtil.GetComputeShaderMessages(compute), Is.Empty);
        foreach (string name in new[] { "CS_ClearDynamicWave", "CS_StepDynamicWave", "CS_ResolveDynamicWave" })
        {
            Assert.That(compute.HasKernel(name), Is.True, name);
            compute.GetKernelThreadGroupSizes(compute.FindKernel(name), out uint x, out uint y, out uint z);
            Assert.That((x, y, z), Is.EqualTo((8u, 8u, 1u)), name);
        }
    }

    [Test]
    public void ForwardAndMotionShadersKeepKeywordAndSamplerBudgets()
    {
        const string sharedSample = @"\bSAMPLE_TEXTURE2D(?:_LOD)?\(_OceanDynamicWaveTex,\s*sampler_LinearClamp,";
        const string sampler = @"\bSAMPLER\s*\(";
        const string pass = @"(?m)^\s*Pass\s*\{";
        string shader = ReadUtf8WithoutBom(ShaderPath);
        string motion = ReadUtf8WithoutBom(MotionShaderPath);
        Assert.That(Regex.Matches(shader, @"(?m)^\s*#pragma\b").Count, Is.EqualTo(11));
        Assert.That(Regex.Matches(shader, pass).Count, Is.EqualTo(1));
        Assert.That(Regex.Matches(shader, sampler).Count, Is.LessThanOrEqualTo(10));
        Assert.That(shader, Does.Not.Match(@"(?i)\bSAMPLER\w*\s*\([^)]*OceanDynamicWaveTex"));
        Assert.That(shader, Does.Match(sharedSample));
        Assert.That(Regex.Matches(motion, pass).Count, Is.EqualTo(1));
        Assert.That(Regex.Matches(motion, sampler).Count, Is.LessThanOrEqualTo(1));
        Assert.That(motion, Does.Not.Match(@"(?m)^\s*#pragma\s+(?:multi_compile|shader_feature)"));
        Assert.That(motion, Does.Match(sharedSample));
        // C-08: OceanMotionVectors.shader must apply _DynamicWaveHeightStrength to match FFTOcean.shader ZTest LEqual.
        Assert.That(motion, Does.Contain("_DynamicWaveHeightStrength"));
        Assert.That(File.ReadAllText("Assets/Scripts/Ocean/OceanMotionVectorsRendererFeature.cs"),
            Does.Contain("_DynamicWaveHeightStrength"));

        Assert.That(File.ReadAllText("Assets/Shader/OceanBuoyancyQuery.compute"), Does.Not.Contain("_OceanDynamicWaveTex"));
        Assert.That(File.ReadAllText("Assets/Scripts/Ocean/OceanBuoyancy.cs"), Does.Not.Contain("_OceanDynamicWaveTex"));
    }

    [TestCase("_DynamicWaveHeightStrength")]
    [TestCase("_DynamicWaveSlopeStrength")]
    [TestCase("_DynamicWaveFoamStrength")]
    public void MaterialWeightsDefaultToOne(string property)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyType(index), Is.EqualTo(ShaderPropertyType.Range), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(1f), property);
    }

    [TestCase("CapillaryNormal", 8, 1, 1)]
    [TestCase("CoastalField", 13, 7, 5)]
    [TestCase("ReflectionSources", 27, 7, 3)]
    [TestCase("DynamicWaveSWE", 28, 7, 6)]
    public void DebugViewsRoundTripWithoutMovingExistingEntries(string label, int index, int baseMode, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(index));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(index), Is.EqualTo((baseMode, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, subMode), Is.EqualTo(index));
    }

    [Test]
    public void ImpulsePropagatesAndResolvesHeightBothSlopesAndWakeFoam()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        var source = Source(Vector3.zero, new Vector3(3f, -2f, 2f), radius: 0.4f, strength: 18f);
        Step(simulator, 1, Vector3.zero, source);
        Color[] initial = ReadField();
        Step(simulator, 19, Vector3.zero);
        Color[] field = ReadField();

        AssertValidField(field, 1.2f);
        Vector4 peak = AbsolutePeak(field);
        Assert.That(peak.x, Is.GreaterThan(0.001f), "R: height");
        Assert.That(peak.y, Is.GreaterThan(0.001f), "G: X slope");
        Assert.That(peak.z, Is.GreaterThan(0.001f), "B: Z slope");
        Assert.That(peak.w, Is.GreaterThan(0.001f), "A: wake foam");
        Assert.That(OuterHeightPeak(field, 7), Is.GreaterThan(OuterHeightPeak(initial, 7) + 0.0005f));

        const int x = Center + 2;
        const int z = Center + 1;
        Color sample = field[Index(x, z)];
        Assert.That(sample.g, Is.EqualTo(CentralSlope(field[Index(x - 1, z)].r, field[Index(x + 1, z)].r)).Within(0.002f));
        Assert.That(sample.b, Is.EqualTo(CentralSlope(field[Index(x, z - 1)].r, field[Index(x, z + 1)].r)).Within(0.002f));
    }

    [Test]
    public void ExtremeRequestedCflStaysFiniteAndWithinTheFp16HeightLimit()
    {
        const float limit = 0.12f;
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        SetFloat(simulator, "waveSpeed", 50f);
        SetFloat(simulator, "domainSizeMeters", 16f);
        SetFloat(simulator, "maxWaveAmplitude", limit);
        var source = Source(Vector3.zero, new Vector3(9f, -7f, 6f), radius: 0.35f, strength: 40f);

        Step(simulator, 120, Vector3.zero, source);
        Color[] field = ReadField();
        AssertValidField(field, limit);
        Assert.That(AbsolutePeak(field).x, Is.GreaterThan(limit * 0.9f));
    }

    [Test]
    public void SlidingWindowKeepsOverlappingTexelsAtTheSameWorldCoordinates()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        var source = Source(Vector3.zero, new Vector3(3f, -2f, 2f));
        var initialFocus = new Vector3(0.06f, 0f, -0.01f);
        var shiftedFocus = new Vector3(1.41f, 0f, -0.41f);
        Step(simulator, 12, initialFocus, source);
        var initialBounds = Shader.GetGlobalVector(OceanDynamicWaveSimulator.DynamicWaveBoundsId);
        Assert.That(initialBounds, Is.EqualTo(new Vector4(-32f, -32.125f, 1f / 64f, 1f / 64f)));
        Step(simulator, 1, initialFocus);
        Color[] reference = ReadField();
        Assert.That(AbsolutePeak(reference).x, Is.GreaterThan(0.001f));

        simulator.ClearSimulation();
        Step(simulator, 12, initialFocus, source);
        Step(simulator, 1, shiftedFocus);
        var movedBounds = Shader.GetGlobalVector(OceanDynamicWaveSimulator.DynamicWaveBoundsId);
        Assert.That(movedBounds, Is.EqualTo(new Vector4(-30.625f, -32.5f, 1f / 64f, 1f / 64f)));
        Color[] shifted = ReadField();
        AssertValidField(shifted, 1.2f);
        for (int z = Center - 24; z <= Center + 24; z++)
        for (int x = Center - 24; x <= Center + 24; x++)
            Assert.That(shifted[Index(x - 11, z + 3)], Is.EqualTo(reference[Index(x, z)]), $"World texel ({x}, {z})");

        Step(simulator, 1, new Vector3(128f, 0f, 0f));
        AssertAllZero(ReadField());
    }

    [Test]
    public void SpongeAttenuatesAnEdgeImpulseAndKeepsTheOuterRingAtZero()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        var source = Source(new Vector3(-31.1f, 0f, 0f), new Vector3(4f, -2f, 0f), strength: 8f);
        Step(simulator, 20, Vector3.zero, source);
        Step(simulator, 20, Vector3.zero);
        Color[] damped = ReadField();
        AssertValidField(damped, 1.2f);
        for (int i = 0; i < Resolution; i++)
        {
            Assert.That(damped[Index(i, 0)], Is.EqualTo(Color.clear));
            Assert.That(damped[Index(i, Resolution - 1)], Is.EqualTo(Color.clear));
            Assert.That(damped[Index(0, i)], Is.EqualTo(Color.clear));
            Assert.That(damped[Index(Resolution - 1, i)], Is.EqualTo(Color.clear));
        }

        simulator.ClearSimulation();
        SetFloat(simulator, "spongeStrength", 0f);
        Step(simulator, 20, Vector3.zero, source);
        Step(simulator, 20, Vector3.zero);
        Vector4 undampedPeak = AbsolutePeak(ReadField());
        Vector4 dampedPeak = AbsolutePeak(damped);
        Assert.That(dampedPeak.x, Is.GreaterThan(0.0001f));
        Assert.That(dampedPeak.x, Is.LessThan(undampedPeak.x * 0.75f));
        Assert.That(dampedPeak.w, Is.LessThan(undampedPeak.w * 0.75f));
    }

    [Test]
    public void CoastalObstacleIsZeroAndUsesTheWaterHeightForItsNeighborStencil()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        BindHalfWindowCoast();
        var source = Source(new Vector3(-0.35f, 0f, CellSize / 2f), new Vector3(2f, -4f, 0f), strength: 8f);
        Step(simulator, 20, Vector3.zero, source);
        Color[] field = ReadField();
        AssertValidField(field, 1.2f);
        for (int z = 0; z < Resolution; z++)
        for (int x = Center; x < Resolution; x++)
        {
            if (!field[Index(x, z)].Equals(Color.clear))
                Assert.Fail($"Obstacle texel ({x}, {z}) is {field[Index(x, z)]}.");
        }

        Color water = field[Index(Center - 1, Center)];
        Assert.That(Mathf.Abs(water.r), Is.GreaterThan(0.001f));
        Color waterNeighbor = field[Index(Center - 2, Center)];
        Assert.That(water.g, Is.EqualTo(CentralSlope(waterNeighbor.r, water.r)).Within(0.002f));
    }

    [Test]
    public void ReplayIsExactClearEmptiesAllChannelsAndDisableUnpublishesTheField()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        var source = Source(Vector3.zero, new Vector3(3f, -2f, 2f));
        Step(simulator, 20, Vector3.zero, source);
        Color[] first = ReadField();
        Assert.That(AbsolutePeak(first).x, Is.GreaterThan(0.001f));

        simulator.ClearSimulation();
        AssertAllZero(ReadField());
        Step(simulator, 20, Vector3.zero, source);
        Color[] replay = ReadField();
        for (int i = 0; i < first.Length; i++)
        {
            if (!first[i].Equals(replay[i]))
                Assert.Fail($"Replay changed texel {i} from {first[i]} to {replay[i]}.");
        }

        simulator.enabled = false;
        Assert.That(Shader.GetGlobalVector(OceanDynamicWaveSimulator.DynamicWaveParamsId), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalVector(OceanDynamicWaveSimulator.DynamicWaveBoundsId), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalTexture(OceanDynamicWaveSimulator.DynamicWaveTexId), Is.Null);
    }

    [Test]
    public void ProbeWithoutMovingInteractorsPublishesAZeroField()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        Step(simulator, 20, Vector3.zero, Source(Vector3.zero, new Vector3(3f, -2f, 2f)));
        Assert.That(AbsolutePeak(ReadField()).x, Is.GreaterThan(0.001f));
        Assert.That(simulator.WarmupDeterministicForProbe(null, 60, Dt), Is.True);
        AssertAllZero(ReadField());
    }

    [Test]
    public void WarmupDeterministicForProbe_SweepsMovingInteractorIntoSymmetricKelvinVWake()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        GameObject boat = CreateObject("BL-R07 Swept Probe Boat");
        boat.transform.position = new Vector3(8f, -0.1f, 0f);
        var interactor = boat.AddComponent<OceanWaveInteractor>();
        using (var serialized = new SerializedObject(interactor))
        {
            serialized.FindProperty("useBuoyancyCoupling").boolValue = false;
            serialized.FindProperty("useOverrideVelocity").boolValue = true;
            serialized.FindProperty("overrideVelocity").vector3Value = new Vector3(6f, 0f, 0f);
            serialized.FindProperty("radius").floatValue = 1.6f;
            serialized.FindProperty("impulseStrength").floatValue = 1.2f;
            serialized.FindProperty("foamStrength").floatValue = 1.0f;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        // Focus simulator at world origin; moving boat at (8, 0) swept along -X must lay down 19.47 deg Kelvin V-arms.
        Assert.That(simulator.WarmupDeterministicForProbe(null, 30, Dt), Is.True);
        Color[] field = ReadField();
        AssertValidField(field, 1.2f);
        float upperPeak = 0f, lowerPeak = 0f, wakeFoam = 0f;
        for (float s = 4f; s <= 18f; s += 1f)
        {
            float armZ = s * 0.35355339f;
            upperPeak = Mathf.Max(upperPeak, Mathf.Abs(SampleWorld(field, 8f - s, armZ).r));
            lowerPeak = Mathf.Max(lowerPeak, Mathf.Abs(SampleWorld(field, 8f - s, -armZ).r));
            wakeFoam = Mathf.Max(wakeFoam, SampleWorld(field, 8f - s, 0f).a);
        }
        Assert.That(upperPeak, Is.GreaterThan(0.02f), "Swept deterministic warmup must generate +Z Kelvin V-arm");
        Assert.That(lowerPeak, Is.GreaterThan(0.02f), "Swept deterministic warmup must generate -Z Kelvin V-arm");
        Assert.That(wakeFoam, Is.GreaterThan(0.05f), "Swept deterministic warmup must generate center wake foam plume");
    }

    [Test]
    public void InteractorReadsBuoyancyWithoutWritingBackAndCanOverrideItsVelocity()
    {
        GameObject go = CreateObject("SWE Buoy");
        go.transform.position = new Vector3(3f, 2.5f, 4f);
        var buoyancy = go.AddComponent<OceanBuoyancy>();
        var interactor = go.AddComponent<OceanWaveInteractor>();
        var velocity = new Vector3(3f, -1f, 4f);
        MethodInfo publish = typeof(OceanBuoyancy).GetMethod("PublishWater", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.That(publish, Is.Not.Null);
        publish.Invoke(buoyancy, new object[] { 2f, Vector3.up, 0.25f, 0f, velocity, false });

        Assert.That(interactor.TryBuildInteractorData(-10f, out OceanWaveInteractorData data), Is.True);
        Assert.That(data.positionRadius, Is.EqualTo(new Vector4(3f, 2.5f, 4f, 1.6f)));
        Assert.That(data.velocityStrength, Is.EqualTo(new Vector4(3f, -1f, 4f, 1f)));
        Assert.That(data.foamSubmersion.y, Is.EqualTo(1f - 0.5f / 1.6f));

        using (var serialized = new SerializedObject(interactor))
        {
            serialized.FindProperty("useOverrideVelocity").boolValue = true;
            serialized.FindProperty("overrideVelocity").vector3Value = new Vector3(0f, -40f, 0f);
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
        Assert.That(interactor.TryBuildInteractorData(-10f, out OceanWaveInteractorData overridden), Is.True);
        Assert.That(overridden.velocityStrength, Is.EqualTo(new Vector4(0f, -20f, 0f, 1f)));
        Assert.That(overridden.foamSubmersion, Is.EqualTo(data.foamSubmersion));
        Assert.That(buoyancy.CurrentWorldVelocity, Is.EqualTo(velocity));
        Assert.That(buoyancy.CurrentWaterHeight, Is.EqualTo(2f));
        Assert.That(buoyancy.CurrentSubmersionDepth, Is.Zero);
        Assert.That(buoyancy.CurrentFoam, Is.EqualTo(0.25f));
    }

    [Test]
    public void MovingHullGeneratesDivergingVWakeArmsAndCrestFoam()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        for (int step = 0; step < 60; step++)
        {
            float t = step * Dt;
            var hull = Source(new Vector3(-6f + t * 6f, 0f, 0f), new Vector3(6f, 0f, 0f), radius: 1.8f, strength: 1.35f);
            Step(simulator, 1, Vector3.zero, hull);
        }

        Color[] field = ReadField();
        AssertValidField(field, 1.2f);
        float upperArmHeight = 0f, lowerArmHeight = 0f;
        float upperArmFoam = 0f, lowerArmFoam = 0f;
        int minOffset = Mathf.RoundToInt(2.0f / CellSize);
        int maxOffset = Mathf.RoundToInt(7.0f / CellSize);
        for (int x = Center - 48; x <= Center + 16; x++)
        for (int dz = minOffset; dz <= maxOffset; dz++)
        {
            Color upper = field[Index(x, Center + dz)];
            Color lower = field[Index(x, Center - dz)];
            upperArmHeight = Mathf.Max(upperArmHeight, Mathf.Abs(upper.r));
            lowerArmHeight = Mathf.Max(lowerArmHeight, Mathf.Abs(lower.r));
            upperArmFoam = Mathf.Max(upperArmFoam, upper.a);
            lowerArmFoam = Mathf.Max(lowerArmFoam, lower.a);
        }

        Assert.That(upperArmHeight, Is.GreaterThan(0.02f), "Diverging +Z Kelvin wake arm height");
        Assert.That(upperArmHeight, Is.LessThan(0.45f), "Crest height stays below wall-regression cap");
        Assert.That(lowerArmHeight, Is.GreaterThan(0.02f), "Diverging -Z Kelvin wake arm height");
        Assert.That(upperArmHeight, Is.EqualTo(lowerArmHeight).Within(0.15f), "Symmetric V-wake arms");
        Assert.That(upperArmFoam, Is.GreaterThan(0.01f), "SWE crest-driven V-arm foam (+Z)");
        Assert.That(lowerArmFoam, Is.GreaterThan(0.01f), "SWE crest-driven V-arm foam (-Z)");
    }

    [Test]
    public void KelvinWakeProducesOscillatingDivergingFeatherCrestsWithoutGiantTroughPit()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        Step(simulator, 0, Vector3.zero);
        AssertAllZero(ReadField());
        const float dt = 0.1f, speed = 6f, headX = 12f;
        for (int i = 0; i <= 40; i++)
        {
            var hull = Source(Vector3.right * (headX - (40 - i) * dt * speed), Vector3.right * speed);
            Assert.That(simulator.StepDeterministic(1, dt, Vector3.zero, new[] { hull }), Is.True);
        }

        Color[] field = ReadField();
        AssertValidField(field, 0.45f);
        for (int side = -1; side <= 1; side += 2)
        {
            int crests = 0, strongCrests = 0, crossings = 0, interiorSamples = 0;
            float lobePeak = 0f, sum = 0f;
            bool positive = false;
            for (int dx = 12; dx < 24f / CellSize; dx++)
            {
                float s = dx * CellSize;
                float width = s * 0.35355339f;
                float x = headX - s, z = side * width;
                Color sample = SampleWorld(field, x, z);
                float h = sample.r;
                if (dx % 8 == 0)
                {
                    float slopeX = CentralSlope(SampleWorld(field, x - CellSize, z).r, SampleWorld(field, x + CellSize, z).r);
                    float slopeZ = CentralSlope(SampleWorld(field, x, z - CellSize).r, SampleWorld(field, x, z + CellSize).r);
                    Assert.That(sample.g, Is.EqualTo(slopeX).Within(0.002f));
                    Assert.That(sample.b, Is.EqualTo(slopeZ).Within(0.002f));
                }
                if (h > 0f)
                    lobePeak = Mathf.Max(lobePeak, h);
                if (positive && h <= 0f)
                {
                    if (lobePeak > 0.015f)
                        crests++;
                    if (lobePeak > 0.06f)
                        strongCrests++;
                    lobePeak = 0f;
                }
                if ((h > 0f) != positive)
                    crossings++;
                positive = h > 0f;
                for (int dz = 0; dz * CellSize < width; dz++)
                {
                    sum += SampleWorld(field, headX - s, side * dz * CellSize).r;
                    interiorSamples++;
                }
            }
            Assert.That(crests, Is.InRange(5, 7), "Distinct positive feather crests over 24 m");
            Assert.That(strongCrests, Is.GreaterThanOrEqualTo(3), "Crests higher than 6 cm");
            Assert.That(crossings, Is.GreaterThanOrEqualTo(9), "Repeated positive and negative lobes");
            Assert.That(sum / interiorSamples, Is.GreaterThan(-0.05f), "Mean height inside the wedge");
        }
        Step(simulator, 0, Vector3.right * 128f);
        Step(simulator, 0, Vector3.zero);
        AssertAllZero(ReadField());
    }

    [Test]
    public void KelvinWakeCurvedPathAndStopDecay()
    {
        OceanDynamicWaveSimulator simulator = CreateGpuSimulator();
        const float radius = 8f, speed = 6f;
        const int arcSteps = 24;
        float dt = (0.5f * Mathf.PI * radius) / (arcSteps * speed);
        for (int i = 0; i <= arcSteps; i++)
        {
            float angle = 0.5f * Mathf.PI * i / arcSteps;
            Vector3 pos = new Vector3(radius * Mathf.Sin(angle), 0f, radius * (1f - Mathf.Cos(angle)));
            Vector3 velocity = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * speed;
            Assert.That(simulator.StepDeterministic(1, dt, Vector3.zero, new[] { Source(pos, velocity) }), Is.True);
        }
        for (int i = 1; i <= 12; i++)
        {
            var hull = Source(new Vector3(radius, 0f, radius + i * dt * speed), Vector3.forward * speed);
            Assert.That(simulator.StepDeterministic(1, dt, Vector3.zero, new[] { hull }), Is.True);
        }

        Color[] moving = ReadField();
        Assert.That(simulator.StepDeterministic(30, 0.1f, Vector3.zero), Is.True);
        Color[] stopped = ReadField();
        for (int i = 1; i <= arcSteps; i++)
        {
            float angle = 0.5f * Mathf.PI * i / arcSteps;
            float x = radius * Mathf.Sin(angle), z = radius * (1f - Mathf.Cos(angle));
            float foam = SampleWorld(moving, x, z).a;
            Assert.That(foam, Is.GreaterThan(0.09f), $"Continuous plume on arc at {i}");
            Assert.That(SampleWorld(stopped, x, z).a, Is.LessThan(0.75f * foam), $"Stop decay at {i}");
        }
        float earlyZ = radius * (1f - Mathf.Cos(Mathf.PI / 12f));
        Assert.That(SampleWorld(moving, radius, earlyZ).a,
            Is.LessThan(0.7f * SampleWorld(moving, radius * Mathf.Sin(Mathf.PI / 12f), earlyZ).a),
            "Old plume follows the bend instead of extending the final heading backwards");
    }

    private static Color SampleWorld(Color[] field, float x, float z)
    {
        return field[Index(Center + Mathf.FloorToInt(x / CellSize), Center + Mathf.FloorToInt(z / CellSize))];
    }

    private GameObject CreateObject(string name)
    {
        var go = new GameObject(name);
        SceneManager.MoveGameObjectToScene(go, previewScene);
        return go;
    }

    private OceanDynamicWaveSimulator CreateGpuSimulator()
    {
        const GraphicsFormat outputFormat = GraphicsFormat.R16G16B16A16_SFloat;
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsComputeShaders
            || !SystemInfo.supportsAsyncGPUReadback || !SystemInfo.IsFormatSupported(outputFormat, FormatUsage.LoadStore)
            || !SystemInfo.IsFormatSupported(outputFormat, FormatUsage.Sample)
            || !SystemInfo.IsFormatSupported(outputFormat, FormatUsage.Linear))
            Assert.Ignore("Requires D3D11 compute, RGBA16F UAVs and GPU readback.");

        return CreateObject("SWE Simulation").AddComponent<OceanDynamicWaveSimulator>();
    }

    private void BindHalfWindowCoast()
    {
        coastalField = new Texture2D(Resolution, 1, TextureFormat.RGBAHalf, false, true)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[Resolution];
        for (int x = 0; x < Resolution; x++)
            pixels[x] = x < Center ? new Color(1f, 1f, 0f, 0f) : new Color(-1f, -1f, 0f, 0f);
        coastalField.SetPixels(pixels);
        coastalField.Apply();
        Shader.SetGlobalTexture(CoastTexture, coastalField);
        Shader.SetGlobalVector(CoastBounds, new Vector4(-32f, -32f, 1f / 64f, 1f / 64f));
        Shader.SetGlobalVector(CoastParams, new Vector4(1f, 1f, 0f, 0f));
    }

    private static void SetFloat(Object target, string name, float value)
    {
        using var serialized = new SerializedObject(target);
        serialized.FindProperty(name).floatValue = value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static OceanWaveInteractorData Source(Vector3 position, Vector3 velocity, float radius = 1.6f, float strength = 1f)
    {
        return new OceanWaveInteractorData
        {
            positionRadius = new Vector4(position.x, position.y, position.z, radius),
            velocityStrength = new Vector4(velocity.x, velocity.y, velocity.z, strength),
            foamSubmersion = new Vector4(0.9f, 1f, 0.75f, 0f)
        };
    }

    private static void Step(OceanDynamicWaveSimulator simulator, int count, Vector3 focus, params OceanWaveInteractorData[] sources)
    {
        Assert.That(simulator.StepDeterministic(count, Dt, focus, sources), Is.True);
    }

    private static Color[] ReadField()
    {
        var texture = Shader.GetGlobalTexture(OceanDynamicWaveSimulator.DynamicWaveTexId) as RenderTexture;
        Assert.That(texture, Is.Not.Null);
        Assert.That(texture.graphicsFormat, Is.EqualTo(GraphicsFormat.R16G16B16A16_SFloat));
        Assert.That((texture.width, texture.height), Is.EqualTo((Resolution, Resolution)));
        var request = AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        return request.GetData<Color>().ToArray();
    }

    private static void AssertValidField(Color[] field, float maxHeight)
    {
        Assert.That(field.Length, Is.EqualTo(Resolution * Resolution));
        for (int i = 0; i < field.Length; i++)
        {
            Color sample = field[i];
            // Positive range predicates reject NaN as well as infinities.
            if (!(Mathf.Abs(sample.r) <= maxHeight && Mathf.Abs(sample.g) <= 2.5f
                && Mathf.Abs(sample.b) <= 2.5f && sample.a >= 0f && sample.a <= 1f))
                Assert.Fail($"Invalid SWE channels at texel {i}: {sample} (height limit {maxHeight}).");
        }
    }

    private static void AssertAllZero(Color[] field)
    {
        for (int i = 0; i < field.Length; i++)
        {
            if (!field[i].Equals(Color.clear))
                Assert.Fail($"Expected zero at texel {i}, got {field[i]}.");
        }
    }

    private static Vector4 AbsolutePeak(Color[] field)
    {
        Vector4 peak = Vector4.zero;
        foreach (Color sample in field)
        {
            peak = Vector4.Max(peak, new Vector4(Mathf.Abs(sample.r), Mathf.Abs(sample.g),
                Mathf.Abs(sample.b), Mathf.Abs(sample.a)));
        }
        return peak;
    }

    private static float OuterHeightPeak(Color[] field, int distance)
    {
        float peak = 0f;
        for (int z = 0; z < Resolution; z++)
        for (int x = 0; x < Resolution; x++)
        {
            if (Mathf.Max(Mathf.Abs(x - Center), Mathf.Abs(z - Center)) >= distance)
                peak = Mathf.Max(peak, Mathf.Abs(field[Index(x, z)].r));
        }
        return peak;
    }

    private static int Index(int x, int z) => z * Resolution + x;

    private static float CentralSlope(float left, float right)
    {
        return Mathf.Clamp((right - left) / (2f * CellSize), -2.5f, 2.5f);
    }

    private static string ReadUtf8WithoutBom(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Length, Is.GreaterThan(3), path);
        Assert.That(bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf, Is.False, path);
        return new UTF8Encoding(false, true).GetString(bytes);
    }
}

// A separate fixture keeps the GPU preview-scene tests synchronous. The camera test exercises
// real PlayMode guards and Unity's OnDisable callback in an editor-hosted test.
public sealed class OceanWakeCruiseDiagnosticEditModeTests
{
    [UnitySetUp]
    public IEnumerator EnterPlay()
    {
        yield return new EnterPlayMode();
    }

    [UnityTearDown]
    public IEnumerator ExitPlay()
    {
        yield return new ExitPlayMode();
    }

    [Test]
    public void CruiseDiagnosticCameraRestoresOriginalPoseAndBandWeights()
    {
        Camera camera = Camera.main;
        GameObject cameraObject = null;
        if (camera == null)
        {
            cameraObject = new GameObject("Diagnostic Main Camera") { tag = "MainCamera" };
            camera = cameraObject.AddComponent<Camera>();
        }
        var ocean = new GameObject("Diagnostic Water");
        ocean.SetActive(false);
        var surface = ocean.AddComponent<FFTOceanSurface>();
        var probe = new GameObject("Diagnostic Probe");
        var controller = probe.AddComponent<OceanWakeCruiseController>();
        try
        {
            using (var serialized = new SerializedObject(controller))
            {
                serialized.FindProperty("oceanSurface").objectReferenceValue = surface;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            Vector3 originalPosition = camera.transform.position;
            Quaternion originalRotation = camera.transform.rotation;
            Vector4 weights = new Vector4(0.35f, 0.8f, 0.65f, 0.2f);
            surface.BandWeights = weights;

            controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.SternChase);
            Vector3 stern = camera.transform.position;
            Assert.That(stern, Is.Not.EqualTo(originalPosition));
            controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.TopDown);
            Assert.That(Vector3.Dot(camera.transform.forward, Vector3.down), Is.GreaterThan(0.99f));
            Assert.That(camera.transform.position.y - probe.transform.position.y, Is.EqualTo(24f).Within(0.01f));
            controller.SetDiagnosticCalmWater(true);
            controller.SetDiagnosticCalmWater(true);
            Assert.That(surface.BandWeights, Is.EqualTo(Vector4.one * 0.05f));
            controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.Default);
            Assert.That(camera.transform.position, Is.EqualTo(originalPosition));
            Assert.That(Quaternion.Angle(camera.transform.rotation, originalRotation), Is.LessThan(0.05f));
            Assert.That(surface.BandWeights, Is.EqualTo(weights));

            controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.BowCloseUp);
            Assert.That(Vector3.Distance(camera.transform.position, probe.transform.position), Is.LessThan(6f));
            controller.SetDiagnosticCalmWater(true);
            controller.SetDiagnosticCalmWater(false);
            Assert.That(surface.BandWeights, Is.EqualTo(weights));
            controller.SetDiagnosticCalmWater(true);
            controller.enabled = false;
            Assert.That(camera.transform.position, Is.EqualTo(originalPosition));
            Assert.That(Quaternion.Angle(camera.transform.rotation, originalRotation), Is.LessThan(0.05f));
            Assert.That(surface.BandWeights, Is.EqualTo(weights));
        }
        finally
        {
            controller.enabled = false;
            Object.Destroy(probe);
            Object.Destroy(ocean);
            if (cameraObject != null)
                Object.Destroy(cameraObject);
        }
    }
}
