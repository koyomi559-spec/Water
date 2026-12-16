using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Water.Editor;

public sealed class OceanTwoLayerFoamEditModeTests
{
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";
    private const string ComputePath = "Assets/Shader/InitialSpectrum.compute";
    private const string FoamTexturePath = "Assets/Textures/Ocean/OceanFoamMultiChannel_Mask.png";

    [TestCase("_FoamChurnStrength", 0.62f)]
    [TestCase("_FoamLaceStrength", 0.85f)]
    [TestCase("_FoamSlopeWarp", 0.14f)]
    [TestCase("_FoamReliefStrength", 0.85f)]
    [TestCase("_FoamBacklightWarmth", 0.55f)]
    [TestCase("_FoamWetSpecular", 0.28f)]
    [TestCase("_FoamRoughness", 0.34f)]
    [TestCase("_FoamOpacity", 0.72f)]
    [TestCase("_ContactFoam", 0.8f)]
    [TestCase("_ContactWidth", 1.2f)]
    [TestCase("_FoamShadowFloor", 0.27f)]
    [TestCase("_FoamAmbientTint", 0.45f)]
    [TestCase("_FoamSunDesaturation", 0.35f)]
    [TestCase("_FoamDetailTiling", 0.14f)]
    [TestCase("_FoamDetailStrength", 0.72f)]
    [TestCase("_FoamEdgeSoftness", 0.18f)]
    [TestCase("_FoamFlowSpeed", 0.03f)]
    [TestCase("_FoamCapThreshold", 0.48f)]
    public void FoamRangeDefaults(string property, float expected)
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyType(index), Is.EqualTo(ShaderPropertyType.Range), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(expected), property);
    }

    [Test]
    public void OtherFoamDefaultsRemainCompatible()
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        Assert.That(shader.GetPropertyDefaultFloatValue(shader.FindPropertyIndex("_UseFoamDetail")), Is.Zero);
        Assert.That(shader.GetPropertyTextureDefaultName(shader.FindPropertyIndex("_FoamDetailTex")), Is.EqualTo("white"));
        Assert.That(shader.GetPropertyDefaultFloatValue(shader.FindPropertyIndex("_FoamDistance")), Is.EqualTo(250f));
        Assert.That(shader.GetPropertyDefaultVectorValue(shader.FindPropertyIndex("_FoamColor")),
            Is.EqualTo(new Vector4(0.91f, 0.97f, 1f, 1f)));
        Assert.That(shader.GetPropertyDefaultVectorValue(shader.FindPropertyIndex("_SubsurfaceFoamColor")),
            Is.EqualTo(new Vector4(0.24f, 0.54f, 0.56f, 1f)));
        Assert.That(shader.GetPropertyDefaultVectorValue(shader.FindPropertyIndex("_FoamWindDirection")),
            Is.EqualTo(new Vector4(-0.31f, -0.95f, 2.4f, 0.55f)));
    }

    [TestCase(ShaderPath)]
    [TestCase(ComputePath)]
    public void ShaderSourceHasNoUtf8Bom(string path)
    {
        byte[] source = File.ReadAllBytes(path);
        Assert.That(source.Length, Is.GreaterThan(3));
        Assert.That(source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF, Is.False, path);
    }

    [Test]
    public void FoamKeepsTheVariantAndSamplingBudget()
    {
        string shader = File.ReadAllText(ShaderPath);
        Assert.That(Regex.Matches(shader, @"(?m)^\s*#pragma\b").Count, Is.EqualTo(11));
        Assert.That(shader, Does.Not.Match(@"(?i)\bSAMPLER\w*\s*\([^)]*OceanDynamicWaveTex"));
        Assert.That(shader, Does.Match(@"\bSAMPLE_TEXTURE2D(?:_LOD)?\(_OceanDynamicWaveTex,\s*sampler_LinearClamp,"));
        Assert.That(Regex.Matches(shader, @"\bSAMPLE_TEXTURE2D(?:_\w+)?\(_FoamDetailTex,").Count, Is.EqualTo(2));
        string sample = Regex.Match(shader, @"float4 SampleFoamDetailPattern\([^)]*\)\s*\{([^}]*)\}").Groups[1].Value;
        Assert.That(sample, Does.Contain("OceanSimulationTime()"));
        Assert.That(sample, Does.Not.Contain("_Time.y"));
    }

    [Test]
    public void FoamUsesVerticalDepthAndUniformReliefBeforeRainAndDebug()
    {
        string shader = File.ReadAllText(ShaderPath);
        Assert.That(shader, Does.Contain("input.positionWS.y - rawFloorPosWS.y"));
        Assert.That(shader, Does.Contain("EvaluateRawContactFoam(sceneDepth, depthGap, contactDepth,"));
        Assert.That(shader, Does.Not.Contain("lerp(0.72, 1.0, crestWeight)"));
        Assert.That(shader, Does.Contain("footprintArea"));
        Assert.That(shader, Does.Not.Contain("smoothstep(0.0, 1e-4, abs(det))"));
        Assert.That(shader, Does.Match(@"EvaluateFoamLayers\(rawWaveFoam, rawContactFoam,[^{}]+"
            + @"ddx\(input\.positionWS\)[^{}]+ddy\(input\.positionWS\)[^{}]+"
            + @"ddx\(foamLayers\.heightField\)[^{}]+ddy\(foamLayers\.heightField\)[^{}]+"
            + @"float3 foamNormal = SafeNormalize\([^{}]+\bif\s*\(_RainRippleStrength"));
        Assert.That(shader, Does.Match(@"float3 foamAmbient = [^;]+troughSkyAO[^;]*;"));
        Assert.That(shader, Does.Contain("float directSunVis = directVisibility * waveSunShadow;"));
        Assert.That(shader, Does.Contain("float foamSunVisibility = sunUp * directSunVis;"));
        Assert.That(shader, Does.Contain("(1.0 - fresnel) * aeratedUnderwater"));
    }

    [TestCase("CapillaryNormal", 8, 1, 1)]
    [TestCase("TroughAO", 9, 4, 1)]
    [TestCase("CloudShadow", 10, 5, 1)]
    [TestCase("PlanarReflection", 11, 7, 1)]
    [TestCase("Caustics", 12, 6, 1)]
    [TestCase("CoastalField", 13, 7, 5)]
    [TestCase("CapillaryEnvelope", 14, 1, 2)]
    [TestCase("RainRipples", 15, 1, 3)]
    [TestCase("LeanVsProjectedAA", 16, 2, 1)]
    [TestCase("SpecLobeSplit", 17, 5, 2)]
    [TestCase("CrestThinness", 18, 4, 2)]
    [TestCase("WaveSelfShadow", 19, 4, 3)]
    [TestCase("FoamThreeLayers", 20, 3, 1)]
    [TestCase("FoamMicroNormal", 21, 3, 2)]
    public void DebugViewsKeepTheirIndicesAndRoundTrip(string label, int index, int baseMode, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(index));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(index), Is.EqualTo((baseMode, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, subMode), Is.EqualTo(index));
    }

    [Test]
    public void MultiChannelFoamTextureIsAvailable()
    {
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(FoamTexturePath);
        Assert.That(texture, Is.Not.Null);
        Assert.That(texture.width, Is.EqualTo(2048));
        Assert.That(texture.height, Is.EqualTo(2048));
        Assert.That(texture.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
        Assert.That(texture.mipmapCount, Is.GreaterThan(1));
        var importer = (TextureImporter)AssetImporter.GetAtPath(FoamTexturePath);
        Assert.That(importer.sRGBTexture, Is.False);
    }

    [Test]
    public void FoamHistoryClampsSwapsAndReleasesBothBuffers()
    {
        RequireFoamGpu();
        var ocean = new GameObject("Foam history");
        try
        {
            var band = CreateBand(ocean);
            band.foamAdvectionFactor = 1f;
            band.Generate();
            Assert.That(band.foamAdvectionFactor, Is.EqualTo(0.35f));
            var first = band.FoamMask;

            band.SimulateDeterministic(1d, foamWarmupSteps: 1);
            var second = band.FoamMask;
            Assert.That(second, Is.Not.SameAs(first));
            foreach (var history in new[] { first, second })
            {
                Assert.That(history.IsCreated(), Is.True);
                Assert.That(history.format, Is.EqualTo(RenderTextureFormat.RFloat));
                Assert.That(history.filterMode, Is.EqualTo(FilterMode.Bilinear));
                Assert.That(history.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
            }

            band.SimulateDeterministic(1d, foamWarmupSteps: 1);
            Assert.That(band.FoamMask, Is.SameAs(first));
            band.foamAdvectionFactor = -1f;
            band.Generate();
            Assert.That(band.foamAdvectionFactor, Is.Zero);
            band.enabled = false;
            Assert.That(first == null && second == null && band.FoamMask == null, Is.True);
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [Test]
    public void FoamAdvectionRejectsNonFiniteInput()
    {
        RequireFoamGpu();
        var ocean = new GameObject("Invalid foam advection");
        try
        {
            var band = CreateBand(ocean);
            band.foamAdvectionFactor = float.NaN;
            LogAssert.Expect(LogType.Error, "Spectrum parameters must be finite numbers.");
            band.Generate();
            Assert.That(band.HasSpectrum, Is.False);
            Assert.That(band.FoamMask, Is.Null);
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [Test]
    public void FoamAdvectsDuringDeterministicWarmup()
    {
        RequireFoamGpu();
        var ocean = new GameObject("Foam warmup");
        try
        {
            var band = CreateBand(ocean);
            band.foamAdvectionFactor = 0f;
            band.SimulateDeterministic(2d, foamWarmupSteps: 60);
            float[] stationary = ReadFoam(band.FoamMask);

            band.foamAdvectionFactor = 0.35f;
            band.SimulateDeterministic(2d, foamWarmupSteps: 60);
            float[] advected = ReadFoam(band.FoamMask);
            float maxDifference = 0f;
            for (int i = 0; i < advected.Length; i++)
            {
                Assert.That(float.IsFinite(stationary[i]) && float.IsFinite(advected[i]), Is.True);
                maxDifference = Mathf.Max(maxDifference, Mathf.Abs(advected[i] - stationary[i]));
            }
            TestContext.WriteLine($"Maximum warmup foam difference: {maxDifference:G9}");
            Assert.That(maxDifference, Is.GreaterThan(1e-4f));

            band.SimulateDeterministic(3d, foamWarmupSteps: 5);
            band.SimulateDeterministic(2d, foamWarmupSteps: 60);
            CollectionAssert.AreEqual(advected, ReadFoam(band.FoamMask));
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [TestCase(0f, 0, 31, 1, 31)]
    [TestCase(90f, 31, 0, 31, 1)]
    public void FoamHistoryBacktracesAlongWindAcrossThePeriodicSeam(
        float windDegrees, int firstX, int firstY, int secondX, int secondY)
    {
        RequireFoamGpu();
        if (!SystemInfo.SupportsTextureFormat(TextureFormat.RFloat)
            || (SystemInfo.copyTextureSupport & CopyTextureSupport.TextureToRT) == 0)
            Assert.Ignore("Copying an RFloat texture to the history RenderTexture is required.");

        const int size = 32;
        var ocean = new GameObject("Foam seam");
        Texture2D impulse = null;
        try
        {
            var band = CreateBand(ocean);
            band.lengthScale = 1f;
            band.directionDegrees = windDegrees;
            band.foamAdd = 0f;
            band.foamDecayRate = 0f;
            band.Generate();
            Assert.That(band.resolution, Is.EqualTo(size));

            impulse = new Texture2D(size, size, TextureFormat.RFloat, mipChain: false, linear: true);
            var source = new float[size * size];
            source[source.Length - 1] = 1f;
            impulse.SetPixelData(source, 0);
            impulse.Apply(updateMipmaps: false);
            Graphics.CopyTexture(impulse, band.FoamMask);

            var assemble = typeof(InitialSpectrumGenerator).GetMethod("AssembleOceanMaps",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(assemble, Is.Not.Null);
            band.foamAdvectionFactor = 0f;
            assemble.Invoke(band, new object[] { 1f, false });
            CollectionAssert.AreEqual(source, ReadFoam(band.FoamMask));

            band.foamAdvectionFactor = 0.35f;
            assemble.Invoke(band, new object[] { 1f, false });
            var expected = new float[size * size];
            // 6 m/s * 0.35 * (1/60 s) * 32 texels/m = 1.12 texels.
            expected[firstY * size + firstX] = 0.88f;
            expected[secondY * size + secondX] = 0.12f;
            Assert.That(ReadFoam(band.FoamMask), Is.EqualTo(expected).Within(0.003f));
        }
        finally
        {
            Object.DestroyImmediate(impulse);
            Object.DestroyImmediate(ocean);
        }
    }

    private static void RequireFoamGpu()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback
            || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBFloat)
            || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RFloat))
            Assert.Ignore("Compute, GPU readback and ARGBFloat/RFloat random writes are required.");
    }

    private static InitialSpectrumGenerator CreateBand(GameObject ocean)
    {
        var band = ocean.AddComponent<InitialSpectrumGenerator>();
        band.spectrumShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(band.spectrumShader, Is.Not.Null);
        band.PauseAutomaticSimulation = true;
        band.resolution = 32;
        band.lengthScale = 32f;
        band.directionDegrees = 0f;
        band.seed = 2026;
        band.scale = 12f;
        band.foamBias = 1f;
        band.foamAdd = 0.12f;
        band.foamDecayRate = 0.12f;
        return band;
    }

    private static float[] ReadFoam(RenderTexture texture)
    {
        Assert.That(texture, Is.Not.Null);
        var request = AsyncGPUReadback.Request(texture, 0);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        return request.GetData<float>().ToArray();
    }

    [Test]
    public void CoastalFoamBreaksUpTheShorelineWithoutNewSamplers()
    {
        const string path = "Assets/Shader/FFTOceanCoastalField.hlsl";
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Length, Is.GreaterThan(3));
        Assert.That(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, Is.False, path);

        string shader = File.ReadAllText(path);
        Assert.That(shader, Does.Not.Match(@"\b(?:SAMPLER\w*|SamplerState|SamplerComparisonState)\s*(?:\(|\w)"));
        Assert.That(Regex.Matches(shader, @"\bSAMPLE_TEXTURE2D(?:_\w+)?\(").Count, Is.EqualTo(1));
        Assert.That(shader, Does.Contain("sampler_LinearClamp"));
        Assert.That(shader, Does.Match(@"float shoreWarp = [^;]*CoastalValueNoise\([^;]+;\s*"
            + @"float phaseDistance = [^;]*field\.sdf\s*\+\s*shoreWarp"));
        Assert.That(shader, Does.Match(@"float2 breakupPos = [^;]*field\.inwardNormalXZ[^;]*simTime[^;]*;\s*"
            + @"float breakupNoise = CoastalValueNoise\(breakupPos\)[^;]+\+\s*CoastalValueNoise\(worldXZ[^;]+;\s*"
            + @"float foamBreakup = smoothstep\([^;]*breakupNoise\);\s*"
            + @"wave\.breakerFoam = [^;]*foamBreakup"));
    }

    [Test]
    public void FineFoamUsesIsotropicUvsAndPreservesChannelPeaks()
    {
        string shader = File.ReadAllText(ShaderPath);
        Match sample = Regex.Match(shader, @"float4 SampleFoamDetailPattern\([^)]*\)\s*\{([^}]*)\}");
        Assert.That(sample.Success, Is.True);
        string body = sample.Groups[1].Value;
        Assert.That(body, Does.Match(@"float2 isoUV = restXZ\s*\*\s*_FoamDetailTiling\s*\+\s*macroSlope[^;]+;"));
        Assert.That(body, Does.Match(@"float2 uvB = mul\(rotation,\s*isoUV[^;]+;"));
        Assert.That(body, Does.Not.Match(@"float2 uvB = [^;]*streakUV"));
        Assert.That(body, Does.Not.Match(@"lerp\(\s*sampleA\s*,\s*sampleB\s*,"));
        Assert.That(body, Does.Contain("return float4(thickCore, laceWeb, microBubble, heightTex);"));
    }
}

