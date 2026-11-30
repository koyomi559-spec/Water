using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
#if UNITY_EDITOR
using UnityEditor;
#endif

public sealed class OceanFoundationPlayModeTests
{
    [UnityTest]
    public IEnumerator FFTOceanSurface_RuntimeAdvance_ProducesZeroErrorsAndValidBounds()
    {
        if (!SystemInfo.supportsComputeShaders ||
            !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat) ||
            !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBFloat) ||
            !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) ||
            !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RFloat))
            Assert.Ignore("Compute shaders and ARGBFloat/RFloat random write are required.");

        ComputeShader shader = null;
#if UNITY_EDITOR
        shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
#endif
        if (shader == null)
            Assert.Ignore("InitialSpectrum.compute is unavailable in this test environment.");

        const int resolution = 8;
        var ocean = new GameObject("F001 PlayMode Ocean");
        var band = ocean.AddComponent<InitialSpectrumGenerator>();
        var surface = ocean.AddComponent<FFTOceanSurface>();
        SpectrumScratchSet borrowed = null;
        SpectrumScratchSet observed = null;
        try
        {
            band.spectrumShader = shader;
            band.resolution = resolution;
#if UNITY_EDITOR
            using (var serialized = new SerializedObject(surface))
            {
                serialized.FindProperty("bands").GetArrayElementAtIndex(0).objectReferenceValue = band;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
#endif

            yield return null;
            yield return null;
            Assert.That(band.HasSpectrum, Is.True);
            Assert.That(band.SimulationTime, Is.GreaterThan(0d));

            band.PauseAutomaticSimulation = true;
            double pausedTime = band.SimulationTime;
            yield return null;
            Assert.That(band.SimulationTime, Is.EqualTo(pausedTime));

            band.PauseAutomaticSimulation = false;
            yield return null;
            Assert.That(band.SimulationTime, Is.GreaterThan(pausedTime));

            surface.RefreshSurfaceNow();
            var renderer = ocean.GetComponent<MeshRenderer>();
            Bounds bounds = renderer.bounds;
            for (int axis = 0; axis < 3; axis++)
            {
                Assert.That(float.IsFinite(bounds.center[axis]), Is.True);
                Assert.That(float.IsFinite(bounds.size[axis]), Is.True);
                Assert.That(bounds.size[axis], Is.GreaterThan(0f));
            }

            var properties = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(properties);
            Assert.That(properties.GetTexture("_OceanDisplacement0"), Is.SameAs(band.DisplacementAndFoam));

            observed = borrowed = SpectrumScratchSet.Acquire(resolution);
            Assert.That(borrowed.IsReady, Is.True);
            SpectrumScratchSet.Release(ref borrowed);
            Assert.That(observed.Retired, Is.False, "The generator should still own the scratch set.");
        }
        finally
        {
            SpectrumScratchSet.Release(ref borrowed);
            Object.Destroy(ocean);
        }

        yield return null;
        Assert.That(observed.Retired, Is.True);
        Assert.That(observed.IsReady, Is.False);
        LogAssert.NoUnexpectedReceived();
    }
}
