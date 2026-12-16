using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class OceanLeanVarianceEditModeTests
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

    [Test]
    public void ComputeShader_SlopeSecondMoment_MatchesMip0AndProducesPositiveVarianceAtCoarseMip()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
        {
            Assert.Ignore("Compute shaders and asynchronous GPU readback are required.");
        }

        RequireRandomWrite(RenderTextureFormat.ARGBFloat);
        RequireRandomWrite(RenderTextureFormat.RFloat);
        var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        if (shader == null)
        {
            Assert.Ignore("InitialSpectrum.compute is unavailable.");
        }

        const int resolution = 32;
        const int coarseMip = 3;
        const int coarseSize = resolution >> coarseMip;
        const double targetTime = 2.5d;
        var ocean = new GameObject("F003 LEAN Variance Test");
        try
        {
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            band.PauseAutomaticSimulation = true;
            band.spectrumShader = shader;
            band.resolution = resolution;
            band.lengthScale = 32f;
            band.filterOceanMaps = true;
            band.waveSharpness = Vector2.one;
            band.seed = 2026;
            band.SimulateDeterministic(targetTime, 2);

            Assert.That(band.HasSpectrum, Is.True);
            Assert.That(band.SimulationTime, Is.EqualTo(targetTime));
            RenderTexture slopes = band.SlopeAndJacobian;
            Assert.That(slopes, Is.Not.Null);
            Assert.That(slopes.IsCreated(), Is.True);
            Assert.That(slopes.mipmapCount, Is.GreaterThan(coarseMip));

            Vector4[] mip0 = ReadMip(slopes, 0, resolution * resolution);
            for (int i = 0; i < mip0.Length; i++)
            {
                Vector4 texel = mip0[i];
                AssertFinite(texel, 0, i);
                Assert.That(texel.z, Is.InRange(0f, 16.05f), $"Mip 0 texel {i} moment range");
                float expectedMoment = Mathf.Min(SquaredSlope(texel), 16f);
                Assert.That(texel.z, Is.EqualTo(expectedMoment).Within(0.05f), $"Mip 0 texel {i} moment");
            }

            Vector4[] mip3 = ReadMip(slopes, coarseMip, coarseSize * coarseSize);
            float varianceSum = 0f;
            for (int i = 0; i < mip3.Length; i++)
            {
                Vector4 texel = mip3[i];
                AssertFinite(texel, coarseMip, i);
                varianceSum += Mathf.Max(0f, texel.z - SquaredSlope(texel));
            }

            Assert.That(varianceSum / mip3.Length, Is.GreaterThan(1e-4f), "Mip 3 mean unresolved variance");
        }
        finally
        {
            Object.DestroyImmediate(ocean);
        }
    }

    private static void RequireRandomWrite(RenderTextureFormat format)
    {
        if (!SystemInfo.SupportsRenderTextureFormat(format) || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(format))
        {
            Assert.Ignore($"Random write to {format} is required.");
        }
    }

    private static Vector4[] ReadMip(RenderTexture texture, int mip, int texelCount)
    {
        var request = AsyncGPUReadback.Request(texture, mip);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, $"Slope map readback failed for Mip {mip}.");

        if (texture.format == RenderTextureFormat.ARGBHalf)
        {
            var channels = request.GetData<ushort>();
            Assert.That(channels.Length, Is.EqualTo(texelCount * 4));
            var texels = new Vector4[texelCount];
            for (int i = 0; i < texels.Length; i++)
            {
                int channel = i * 4;
                texels[i] = new Vector4(
                    Mathf.HalfToFloat(channels[channel]),
                    Mathf.HalfToFloat(channels[channel + 1]),
                    Mathf.HalfToFloat(channels[channel + 2]),
                    Mathf.HalfToFloat(channels[channel + 3]));
            }

            return texels;
        }

        Assert.That(texture.format, Is.EqualTo(RenderTextureFormat.ARGBFloat));
        var fullPrecisionTexels = request.GetData<Vector4>();
        Assert.That(fullPrecisionTexels.Length, Is.EqualTo(texelCount));
        return fullPrecisionTexels.ToArray();
    }

    private static float SquaredSlope(Vector4 texel) => texel.x * texel.x + texel.y * texel.y;

    private static void AssertFinite(Vector4 texel, int mip, int texelIndex)
    {
        for (int channel = 0; channel < 4; channel++)
        {
            Assert.That(float.IsFinite(texel[channel]), Is.True, $"Mip {mip} texel {texelIndex} channel {channel}");
        }
    }
}
