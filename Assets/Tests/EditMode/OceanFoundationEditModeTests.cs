using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanFoundationEditModeTests
{
    private Water.Tests.EditMode.OceanShaderGlobalsScope globalsScope;

    [SetUp]
    public void CaptureGlobals() => globalsScope = new Water.Tests.EditMode.OceanShaderGlobalsScope();

    [TearDown]
    public void RestoreGlobals()
    {
        globalsScope?.Dispose();
        globalsScope = null;
    }

    [TestCase(-1e20f, 1e20f)]
    [TestCase(1e20f, -1e20f)]
    public void WindSpectrum_ShapeAndSpreading_AreFiniteAndClamped(float windSpeed, float fetch)
    {
        var wind = new InitialSpectrumGenerator.WindSpectrum
        {
            scale = 1e20f,
            windSpeed = windSpeed,
            fetch = fetch,
            directionDegrees = -180f,
            spreadBlend = -2f,
            swell = 2f,
            gamma = 100f,
            shortWavesFade = 1000f
        };

        Vector4 shape = wind.Shape(9.81f);
        AssertFinite(shape);
        Assert.That(shape.x, Is.InRange(0f, 10000f));
        Assert.That(shape.y, Is.InRange(0.0001f, 0.1f));
        Assert.That(shape.z, Is.InRange(0.1f, 5f));
        Assert.That(shape.w, Is.InRange(1f, 10f));

        Vector4 spreading = wind.Spreading;
        AssertFinite(spreading);
        Assert.That(spreading.x, Is.EqualTo(-Mathf.PI).Within(1e-6f));
        Assert.That(spreading.y, Is.Zero);
        Assert.That(spreading.z, Is.EqualTo(1f));
        Assert.That(spreading.w, Is.EqualTo(100f));
    }

    [Test]
    public void SpectrumScratchSet_AcquireAndRelease_RefCountsAndDisposesCleanly()
    {
        RequireRandomWrite(RenderTextureFormat.ARGBFloat);

        const int size = 32;
        var first = SpectrumScratchSet.Acquire(size);
        var second = SpectrumScratchSet.Acquire(size);
        SpectrumScratchSet replacement = null;
        try
        {
            Assert.That(second, Is.SameAs(first));
            Assert.That(first.EnsureCreated(), Is.True);
            var map = first[SpectrumScratchSet.ScratchMap.IfftIntermediate];
            Assert.That(map.IsCreated(), Is.True);

            SpectrumScratchSet.Release(ref first);
            Assert.That(first, Is.Null);
            Assert.That(second.Retired, Is.False);
            Assert.That(second.IsReady, Is.True);

            var retired = second;
            SpectrumScratchSet.Release(ref second);
            Assert.That(second, Is.Null);
            Assert.That(retired.Retired, Is.True);
            Assert.That(retired.IsReady, Is.False);
            Assert.That(map == null, Is.True, "The scratch texture should have been destroyed.");

            replacement = SpectrumScratchSet.Acquire(size);
            Assert.That(replacement, Is.Not.SameAs(retired));
            Assert.That(replacement.Retired, Is.False);
        }
        finally
        {
            SpectrumScratchSet.Release(ref first);
            SpectrumScratchSet.Release(ref second);
            SpectrumScratchSet.Release(ref replacement);
        }
    }

    [TestCase(192, 256, IndexFormat.UInt16)]
    [TestCase(256, 256, IndexFormat.UInt32)]
    public void FFTOceanSurface_RefreshSurfaceNow_BuildsExpectedRadialMesh(int rings, int sectors, IndexFormat format)
    {
        var ocean = new GameObject("F001 EditMode Ocean");
        try
        {
            var surface = ocean.AddComponent<FFTOceanSurface>();
            using var serialized = new SerializedObject(surface);
            serialized.FindProperty("rings").intValue = rings;
            serialized.FindProperty("sectors").intValue = sectors;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            surface.RefreshSurfaceNow();
            var filter = ocean.GetComponent<MeshFilter>();
            var mesh = filter.sharedMesh;
            Assert.That(mesh, Is.Not.Null);
            Assert.That(mesh.vertexCount, Is.EqualTo(1 + rings * sectors));
            Assert.That(mesh.indexFormat, Is.EqualTo(format));

            surface.enabled = false;
            Assert.That(filter.sharedMesh == null, Is.True);
            Assert.That(mesh == null, Is.True, "The generated mesh should have been destroyed.");
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [TestCase(0)]
    [TestCase(4)]
    public void InitialSpectrumGenerator_SimulateDeterministic_IsRepeatable(int warmupSteps)
    {
        if (!SystemInfo.supportsComputeShaders)
            Assert.Ignore("Compute shaders are required.");
        RequireRandomWrite(RenderTextureFormat.ARGBFloat);
        RequireRandomWrite(RenderTextureFormat.RFloat);
        var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        if (shader == null)
            Assert.Ignore("InitialSpectrum.compute is unavailable.");

        const double targetTime = 0.031234567890123d;
        var ocean = new GameObject("F001 Deterministic Ocean");
        try
        {
            var surface = ocean.AddComponent<FFTOceanSurface>();
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            band.spectrumShader = shader;
            band.resolution = 16;
            band.seed = 2026;
            band.foamBias = 1f;
            band.PauseAutomaticSimulation = true;

            Assert.That(OceanLookdevProbe.SeekOceanTo(surface, targetTime, warmupSteps), Is.True);
            var displacement = band.DisplacementAndFoam;
            var slope = band.SlopeAndJacobian;
            AssertSimulationReady(band, targetTime);

            bool canReadback = SystemInfo.supportsAsyncGPUReadback;
            byte[] expectedDisplacement = canReadback ? ReadMipZero(displacement) : null;
            byte[] expectedSlope = canReadback ? ReadMipZero(slope) : null;

            band.SimulateDeterministic(targetTime + 1d, foamWarmupSteps: 8);
            band.SimulateDeterministic(targetTime, warmupSteps);
            AssertSimulationReady(band, targetTime);
            Assert.That(band.DisplacementAndFoam, Is.SameAs(displacement));
            Assert.That(band.SlopeAndJacobian, Is.SameAs(slope));
            if (canReadback)
            {
                CollectionAssert.AreEqual(expectedDisplacement, ReadMipZero(displacement));
                CollectionAssert.AreEqual(expectedSlope, ReadMipZero(slope));
            }
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [TestCase(1f)]
    [TestCase(0f)]
    public void InitialSpectrumGenerator_WavesPropagateAlongPositiveWindDirection(float spreadBlend)
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            Assert.Ignore("Compute shaders and async GPU readback are required.");
        RequireRandomWrite(RenderTextureFormat.ARGBFloat);
        RequireRandomWrite(RenderTextureFormat.RFloat);
        var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        if (shader == null)
            Assert.Ignore("InitialSpectrum.compute is unavailable.");

        const int res = 64;
        var ocean = new GameObject("BL-R03 Propagation Test");
        try
        {
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            band.PauseAutomaticSimulation = true;
            band.spectrumShader = shader;
            band.resolution = res;
            band.lengthScale = 64f;
            band.seed = 2026;
            band.useWindSpectrum = false;
            band.scale = 1f;
            band.alpha = 0.0081f;
            band.peakOmega = 1.6f;
            band.gamma = 3.3f;
            band.directionDegrees = 0f; // +X wind direction
            band.spreadBlend = spreadBlend;
            band.swell = 1f;
            band.shortWavesFade = 0.2f;
            band.lowCutoff = 0.05f;
            band.highCutoff = 1.5f;

            band.SimulateDeterministic(1.0d, foamWarmupSteps: 0);
            float[] h0 = ReadHeightField(band.DisplacementAndFoam, res);
            band.SimulateDeterministic(1.4d, foamWarmupSteps: 0);
            float[] h1 = ReadHeightField(band.DisplacementAndFoam, res);

            int bestLag = 0;
            double bestCorr = double.NegativeInfinity;
            for (int lag = -6; lag <= 6; lag++)
            {
                double corr = CrossCorrelateX(h0, h1, res, lag);
                if (corr > bestCorr)
                {
                    bestCorr = corr;
                    bestLag = lag;
                }
            }

            double oppositeCorr = CrossCorrelateX(h0, h1, res, -bestLag);
            Assert.That(bestLag, Is.InRange(1, 5), $"Waves must propagate along +X (+wind) for spreadBlend={spreadBlend}.");
            Assert.That(bestCorr, Is.GreaterThan(oppositeCorr * 1.25d),
                $"Downwind correlation ({bestCorr:F4}) must strongly exceed upwind correlation ({oppositeCorr:F4}).");
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [Test]
    public void InitialSpectrumGenerator_ParsevalVarianceAndCosineSquaredNormalizationHold()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            Assert.Ignore("Compute shaders and async GPU readback are required.");
        RequireRandomWrite(RenderTextureFormat.ARGBFloat);
        RequireRandomWrite(RenderTextureFormat.RFloat);
        var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        if (shader == null)
            Assert.Ignore("InitialSpectrum.compute is unavailable.");

        const int res = 64;
        var ocean = new GameObject("BL-R03 Energy Normalization Test");
        try
        {
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            band.PauseAutomaticSimulation = true;
            band.spectrumShader = shader;
            band.resolution = res;
            band.lengthScale = 256f;
            band.seed = 13579;
            band.useWindSpectrum = true;
            band.primaryWind = new InitialSpectrumGenerator.WindSpectrum
            {
                scale = 1f,
                windSpeed = 13.5f,
                fetch = 160000f,
                directionDegrees = 0f,
                spreadBlend = 1f,
                swell = 0.5f,
                gamma = 3.3f,
                shortWavesFade = 0.2f
            };
            band.secondaryWind = default;
            band.lowCutoff = 0.0001f;
            band.highCutoff = 0.43f;
            band.bandBlend = 0.16f;

            band.SimulateDeterministic(2.0d, foamWarmupSteps: 0);
            float varBlend1 = ComputeVariance(ReadHeightField(band.DisplacementAndFoam, res));
            float theoryM0 = band.EstimatedVariance;
            Assert.That(theoryM0, Is.GreaterThan(0.1f));
            // Parseval theorem: Var(eta) ~= m0 (not 8*m0).
            Assert.That(varBlend1 / theoryM0, Is.InRange(0.45f, 1.85f),
                $"GPU variance {varBlend1:F4} must match Parseval m0={theoryM0:F4} (ratio={varBlend1 / theoryM0:F2}).");

            // C-19: spreadBlend=0 must conserve energy (~1x, not 19.7x).
            band.primaryWind.spreadBlend = 0f;
            band.Generate();
            band.SimulateDeterministic(2.0d, foamWarmupSteps: 0);
            float varBlend0 = ComputeVariance(ReadHeightField(band.DisplacementAndFoam, res));
            Assert.That(varBlend0 / varBlend1, Is.InRange(0.45f, 1.85f),
                $"spreadBlend=0 variance ({varBlend0:F4}) must stay normalized relative to spreadBlend=1 ({varBlend1:F4}).");

            // C-58: 4x scale multiplies variance by 4x and RMS height by 2x.
            band.primaryWind.spreadBlend = 1f;
            band.primaryWind.scale = 4f;
            band.Generate();
            band.SimulateDeterministic(2.0d, foamWarmupSteps: 0);
            float varScale4 = ComputeVariance(ReadHeightField(band.DisplacementAndFoam, res));
            Assert.That(Mathf.Sqrt(varScale4 / varBlend1), Is.EqualTo(2f).Within(0.02f));
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    [Test]
    public void FFTOceanSurface_PacksGridRadiusAndSnapsCenter_DecoupledFromCameraFarClip()
    {
        var ocean = new GameObject("BL-R03 Grid Center Test");
        var camObj = new GameObject("BL-R03 Test Camera");
        try
        {
            var cam = camObj.AddComponent<Camera>();
            cam.enabled = false;
            cam.transform.position = new Vector3(12.37f, 8f, -4.19f);
            cam.farClipPlane = 250f;

            var surface = ocean.AddComponent<FFTOceanSurface>();
            using (var serialized = new SerializedObject(surface))
            {
                serialized.FindProperty("rings").intValue = 64;
                serialized.FindProperty("sectors").intValue = 64;
                serialized.FindProperty("radius").floatValue = 900f;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            surface.RefreshSurfaceNow(cam);
            var renderer = ocean.GetComponent<MeshRenderer>();
            var props = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(props);
            Vector4 gridCenter = props.GetVector("_GridCenter");

            Assert.That(gridCenter.w, Is.EqualTo(900f).Within(1e-4f));
            Assert.That(Mathf.Abs(gridCenter.x - 12.37f), Is.LessThanOrEqualTo(0.5f));
            Assert.That(Mathf.Abs(gridCenter.z - (-4.19f)), Is.LessThanOrEqualTo(0.5f));

            // Micro camera movement within the snap cell must not shift the radial grid.
            cam.transform.position += new Vector3(0.01f, 0f, -0.01f);
            cam.farClipPlane = 5000f;
            surface.RefreshSurfaceNow(cam);
            renderer.GetPropertyBlock(props);
            Assert.That(props.GetVector("_GridCenter"), Is.EqualTo(gridCenter));

            string oceanShader = File.ReadAllText(Path.Combine(Application.dataPath, "Shader", "FFTOcean.shader"));
            string motionShader = File.ReadAllText(Path.Combine(Application.dataPath, "Shader", "OceanMotionVectors.shader"));
            Assert.That(oceanShader, Does.Not.Contain("kDisplacementFadeRange * _ProjectionParams.z"));
            Assert.That(motionShader, Does.Not.Contain("_ProjectionParams.z"));
        }
        finally
        {
            Object.DestroyImmediate(camObj);
            Object.DestroyImmediate(ocean);
        }
    }

    private static float[] ReadHeightField(RenderTexture texture, int resolution)
    {
        var request = AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, $"Readback failed for {texture.name}.");
        var pixels = request.GetData<Vector4>();
        Assert.That(pixels.Length, Is.EqualTo(resolution * resolution));
        var heights = new float[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
            heights[i] = pixels[i].y;
        return heights;
    }

    private static double CrossCorrelateX(float[] a, float[] b, int res, int lagX)
    {
        double sum = 0d;
        int shift = ((lagX % res) + res) % res;
        for (int z = 0; z < res; z++)
        {
            int row = z * res;
            for (int x = 0; x < res; x++)
            {
                int shiftedX = (x + shift) % res;
                sum += a[row + x] * b[row + shiftedX];
            }
        }
        return sum / (res * res);
    }

    private static float ComputeVariance(float[] values)
    {
        double mean = 0d;
        for (int i = 0; i < values.Length; i++)
            mean += values[i];
        mean /= values.Length;

        double sumSq = 0d;
        for (int i = 0; i < values.Length; i++)
        {
            double d = values[i] - mean;
            sumSq += d * d;
        }
        return (float)(sumSq / values.Length);
    }

    private static void AssertFinite(Vector4 vector)
    {
        for (int i = 0; i < 4; i++)
            Assert.That(float.IsFinite(vector[i]), Is.True);
    }

    private static void RequireRandomWrite(RenderTextureFormat format)
    {
        if (!SystemInfo.SupportsRenderTextureFormat(format) || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(format))
            Assert.Ignore($"Random write to {format} is required.");
    }

    private static void AssertSimulationReady(InitialSpectrumGenerator band, double targetTime)
    {
        Assert.That(band.HasSpectrum, Is.True);
        Assert.That(band.SimulationTime, Is.EqualTo(targetTime));
        Assert.That(SpectrumScratchSet.IsCreated(band.PackedSpectrum), Is.True);
        Assert.That(SpectrumScratchSet.IsCreated(band.DisplacementAndFoam), Is.True);
        Assert.That(SpectrumScratchSet.IsCreated(band.SlopeAndJacobian), Is.True);
        Assert.That(SpectrumScratchSet.IsCreated(band.FoamMask), Is.True);
    }

    private static byte[] ReadMipZero(RenderTexture texture)
    {
        var request = AsyncGPUReadback.Request(texture, 0);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, $"Readback failed for {texture.name}.");
        return request.GetData<byte>().ToArray();
    }
}
