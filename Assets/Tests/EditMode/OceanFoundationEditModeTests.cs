using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanFoundationEditModeTests
{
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
