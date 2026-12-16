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

public sealed class OceanUnderwaterCausticsEditModeTests
{
    private const string ComputePath = "Assets/Shader/OceanCaustics.compute";
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";
    private const string GlobalTexture = "_OceanCausticsTex";
    private const string GlobalParams = "_OceanCausticsParams";
    private const int Size = 256;
    private const BindingFlags InstanceField = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly List<Object> createdObjects = new List<Object>();
    private Water.Tests.EditMode.OceanShaderGlobalsScope globalsScope;

    [SetUp]
    public void CaptureGlobals()
    {
        globalsScope = new Water.Tests.EditMode.OceanShaderGlobalsScope();
    }

    [TearDown]
    public void DestroyTemporaryObjects()
    {
        try
        {
            for (int i = createdObjects.Count - 1; i >= 0; i--)
            {
                if (createdObjects[i] != null)
                    Object.DestroyImmediate(createdObjects[i]);
            }
            createdObjects.Clear();
        }
        finally
        {
            globalsScope?.Dispose();
            globalsScope = null;
        }
    }

    [Test]
    public void Compute_UsesThreeKernelsAndUtf8WithoutBom()
    {
        string source = ReadUtf8WithoutBom(ComputePath);
        var kernels = Regex.Matches(source, @"(?m)^#pragma kernel (\w+)").Cast<Match>()
            .Select(match => match.Groups[1].Value);
        Assert.That(kernels, Is.EqualTo(new[] { "CS_ClearCaustics", "CS_SplatCaustics", "CS_ResolveCaustics" }));
    }

    [Test]
    public void Surface_ProducesPeriodicCausticsOnGpuAndReleasesResources()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback
            || !SystemInfo.IsFormatSupported(GraphicsFormat.R16_SFloat, FormatUsage.LoadStore))
            Assert.Ignore("Compute, GPU readback and R16_SFloat random writes are required.");

        ComputeShader compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(compute, Is.Not.Null);

        InitialSpectrumGenerator fallback = CreateBand(5.3f, 0.55f);
        InitialSpectrumGenerator band3 = CreateBand(4f, 0f);
        FFTOceanSurface surface = CreateSurface();
        SetField(surface, "bands", new[] { null, null, fallback, band3 });

        surface.RefreshSurfaceNow();
        AssertFallback(surface);
        surface.CausticsCompute = compute;
        surface.RefreshSurfaceNow();

        RenderTexture texture = surface.CausticsTexture;
        Assert.That(surface.HasPhysicalCaustics, Is.True);
        Assert.That((texture.width, texture.height), Is.EqualTo((Size, Size)));
        Assert.That(texture.graphicsFormat, Is.EqualTo(GraphicsFormat.R16_SFloat));
        Assert.That(texture.mipmapCount, Is.EqualTo(9));
        Assert.That(texture.enableRandomWrite && texture.useMipMap && !texture.autoGenerateMips, Is.True);
        Assert.That((texture.filterMode, texture.wrapMode, texture.anisoLevel),
            Is.EqualTo((FilterMode.Trilinear, TextureWrapMode.Repeat, 8)));
        Assert.That(Shader.GetGlobalTexture(GlobalTexture), Is.SameAs(texture));
        Assert.That(Shader.GetGlobalVector(GlobalParams), Is.EqualTo(new Vector4(1f, 1f / 4f, 2.2f, Size)));
        float[] flat = ReadFlux(texture, 0);
        Assert.That(flat.Min(), Is.EqualTo(1f));
        Assert.That(flat.Max(), Is.EqualTo(1f));

        band3.enabled = false;
        surface.RefreshSurfaceNow();

        Assert.That(surface.CausticsTexture, Is.SameAs(texture));
        Assert.That(Shader.GetGlobalVector(GlobalParams), Is.EqualTo(new Vector4(1f, 1f / 5.3f, 2.2f, Size)));
        float[] sine = ReadFlux(texture, 0);
        float mean = sine.Average();
        float peak = sine.Max();
        float trough = sine.Min();
        TestContext.WriteLine($"Periodic sine flux: mean={mean:F6}, peak={peak:F6}, trough={trough:F6}");
        Assert.That(mean, Is.EqualTo(1f).Within(1e-3f));
        Assert.That(peak, Is.GreaterThan(1.2f));
        Assert.That(trough, Is.LessThan(0.85f));
        Assert.That(ReadFlux(texture, 8).Single(), Is.EqualTo(1f).Within(1e-3f));

        const int shift = 37;
        UploadSlope(fallback.SlopeAndJacobian, 0.55f, shift);
        surface.RefreshSurfaceNow();
        CollectionAssert.AreEqual(sine, ReadFlux(texture, 0), "An unchanged simulation key must reuse the caustics.");

        SetField(fallback, "simulationTime", 1d);
        surface.RefreshSurfaceNow();
        float[] shifted = ReadFlux(texture, 0);
        float maxShiftError = 0f;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float expected = sine[y * Size + ((x - shift + Size) % Size)];
                maxShiftError = Mathf.Max(maxShiftError, Mathf.Abs(shifted[y * Size + x] - expected));
            }
        }
        TestContext.WriteLine($"Maximum periodic shift error: {maxShiftError:F6}");
        Assert.That(maxShiftError, Is.LessThanOrEqualTo(0.004f));

        var accum = (ComputeBuffer)Field(surface, "causticsAccumBuffer").GetValue(surface);
        Assert.That(accum.IsValid(), Is.True);
        var fixedFlux = new uint[Size * Size];
        accum.GetData(fixedFlux);
        Assert.That(fixedFlux.Sum(sample => (long)sample), Is.EqualTo(Size * Size * 1024L));

        surface.enabled = false;
        Assert.That(texture == null, Is.True);
        Assert.That(accum.IsValid(), Is.False);
        Assert.That(Field(surface, "causticsAccumBuffer").GetValue(surface), Is.Null);
        AssertFallback(surface);
    }

    [Test]
    public void Shader_ReusesTheSamplerAndVariantBudgetsAndRedistributesRefractedFlux()
    {
        string source = Water.Tests.EditMode.OceanShaderTestUtility.ReadShaderSource(ShaderPath);
        Water.Tests.EditMode.OceanShaderTestUtility.AssertUpperBoundBudget(
            ShaderPath, maxVariants: 2048, maxSamplers: 4, maxPragmas: 12);

        var samplers = Regex.Matches(source, @"\bSAMPLER\s*\((\w+)\)").Cast<Match>()
            .Select(match => match.Groups[1].Value);
        Assert.That(samplers, Is.EquivalentTo(new[]
        {
            "sampler_OceanDisplacement0", "sampler_OceanSlope0", "sampler_OceanCapillaryArray", "sampler_FoamDetailTex"
        }));
        Assert.That(source, Does.Not.Contain("EvaluateCausticsRidge"));
        Assert.That(source, Does.Not.Contain("_Time.y"));
        Assert.That(source, Does.Contain("refract(-sunDir"));
        Assert.That(source, Does.Contain("MainLightRealtimeShadow(TransformWorldToShadowCoord(floorPosWS))"));
        Assert.That(Regex.Matches(source, @"SAMPLE_TEXTURE2D_GRAD\(_OceanCausticsTex, sampler_OceanSlope0").Count,
            Is.EqualTo(4));
        string caustics = Regex.Match(source, @"(?s)half3 EvaluateUnderwaterCaustics\b.*?(?=\s*#endif)").Value;
        Assert.That(caustics, Does.Contain("OceanSimulationTime()"));
        Assert.That(caustics, Does.Contain("directSunCoherence"));
        Assert.That(caustics, Does.Not.Contain("sun.color"));
        Assert.That(source, Does.Contain("(causticsRGB - 1.0)"));
        Assert.That(source, Does.Not.Contain("(causticsRGB - 0.85)"));
        Assert.That(source, Does.Contain("float3 litRefracted = sunLitRefracted * lerp(1.0, fluxGain, causticsWeight);"));
    }

    [TestCase("Caustics", 12, 1)]
    [TestCase("DualPassTrans", 22, 2)]
    [TestCase("RefractGuardMask", 23, 3)]
    [TestCase("CausticsRawSplat", 24, 4)]
    public void DebugView_RoundTripsRefractionSubModes(string label, int index, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(index));
        var mode = FFTOceanShaderGUI.GetDebugModeValues(index);
        Assert.That(mode, Is.EqualTo((6, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(mode.BaseMode, mode.SubMode), Is.EqualTo(index));

        Material material = CreateMaterial();
        material.SetFloat("_DebugMode", mode.BaseMode);
        material.SetFloat("_DebugSubMode", mode.SubMode);
        FFTOceanShaderGUI.SyncKeywords(material);
        Assert.That(material.GetFloat("_DebugSubMode"), Is.EqualTo(subMode));
        Assert.That(material.IsKeywordEnabled("_DEBUG_MODE_REFRACTIONDEPTH"), Is.True);
    }

    [TestCase(BuiltInOceanProfile.CrystalShallows, 1.35f, 5.2f)]
    [TestCase(BuiltInOceanProfile.GoldenCinematic, 0.90f, 3.8f)]
    [TestCase(BuiltInOceanProfile.NordicStorm, 0.0f, 2.0f)]
    public void Preset_UsesProfileCaustics(BuiltInOceanProfile profile, float strength, float depthFade)
    {
        var preset = Track(ScriptableObject.CreateInstance<OceanSpectrumPreset>());
        OceanSpectrumPreset.ApplyBuiltInProfile(preset, profile);
        Assert.That((preset.causticsStrength, preset.causticsDepthFade), Is.EqualTo((strength, depthFade)));
    }

    [Test]
    public void Blend_PreservesOldConstructorsAndUsesShaderDefaults()
    {
        var material = CreateMaterial();
        var states = new[]
        {
            new OceanSpectrumPreset.RuntimeBlendState(Vector4.one, 1f, 1f, 0f, 100f),
            new OceanSpectrumPreset.RuntimeBlendState(Vector4.one, 1f, 1f, 0f, 100f, 0.2f, 0.3f),
            new OceanSpectrumPreset.RuntimeBlendState(Vector4.one, 1f, 1f, 0f, 100f, 0.2f, 0.3f,
                4f, Color.white, Color.cyan, 0.8f),
            OceanSpectrumPreset.EvaluateBlend(null, null, 0.5f)
        };
        foreach (var state in states)
        {
            Assert.That(state.CausticsStrength, Is.EqualTo(material.GetFloat("_CausticsStrength")));
            Assert.That(state.CausticsDepthFade, Is.EqualTo(material.GetFloat("_CausticsDepthFade")));
        }
    }

    [Test]
    public void Blend_ClampsAndAppliesCausticsToMaterial()
    {
        var from = Track(ScriptableObject.CreateInstance<OceanSpectrumPreset>());
        var to = Track(ScriptableObject.CreateInstance<OceanSpectrumPreset>());
        from.causticsStrength = -1f;
        from.causticsDepthFade = 0f;
        to.causticsStrength = 2f;
        to.causticsDepthFade = 4f;

        var clamped = OceanSpectrumPreset.EvaluateBlend(from, to, -1f);
        Assert.That((clamped.CausticsStrength, clamped.CausticsDepthFade), Is.EqualTo((0f, 0.5f)));
        var halfway = OceanSpectrumPreset.EvaluateBlend(from, to, 0.5f);
        Assert.That((halfway.CausticsStrength, halfway.CausticsDepthFade), Is.EqualTo((0.5f, 2f)));

        Material material = CreateMaterial();
        OceanSpectrumPreset.ApplyRuntimeBlend(CreateSurface(), from, to, 0.5f, material);
        Assert.That(material.GetFloat("_CausticsStrength"), Is.EqualTo(halfway.CausticsStrength));
        Assert.That(material.GetFloat("_CausticsDepthFade"), Is.EqualTo(halfway.CausticsDepthFade));
    }

    private FFTOceanSurface CreateSurface()
    {
        var surface = Track(new GameObject("Caustics Test Surface")).AddComponent<FFTOceanSurface>();
        SetField(surface, "rings", 32);
        SetField(surface, "sectors", 32);
        return surface;
    }

    private InitialSpectrumGenerator CreateBand(float patchLength, float amplitude)
    {
        var band = Track(new GameObject("Caustics Test Band")).AddComponent<InitialSpectrumGenerator>();
        band.PauseAutomaticSimulation = true;
        var displacement = new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGBFloat);
        var slope = new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGBFloat);
        SetField(band, "displacementAndFoam", displacement);
        SetField(band, "slopeAndJacobian", slope);
        SetField(band, "generatedLengthScale", patchLength);
        Assert.That(displacement.Create() && slope.Create(), Is.True);
        UploadSlope(slope, amplitude);
        return band;
    }

    private static void UploadSlope(RenderTexture slope, float amplitude, int shift = 0)
    {
        var data = new Texture2D(Size, Size, TextureFormat.RGBAFloat, false, true);
        RenderTexture previous = RenderTexture.active;
        try
        {
            var values = new Color[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                float sz = amplitude * Mathf.Sin((y + 23) * (2f * Mathf.PI / Size));
                for (int x = 0; x < Size; x++)
                {
                    int phase = (x + 17 - shift + Size) % Size;
                    float sx = amplitude * Mathf.Sin(phase * (2f * Mathf.PI / Size));
                    values[y * Size + x] = new Color(sx, sz, 0f, 0f);
                }
            }
            data.SetPixels(values);
            data.Apply();
            Graphics.Blit(data, slope);
        }
        finally
        {
            RenderTexture.active = previous;
            Object.DestroyImmediate(data);
        }
    }

    private static float[] ReadFlux(RenderTexture texture, int mip)
    {
        var request = AsyncGPUReadback.Request(texture, mip, GraphicsFormat.R32_SFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        return request.GetData<float>().ToArray();
    }

    private static void AssertFallback(FFTOceanSurface surface)
    {
        Assert.That(surface.HasPhysicalCaustics, Is.False);
        Assert.That(surface.CausticsTexture, Is.Null);
        Assert.That(Shader.GetGlobalTexture(GlobalTexture), Is.SameAs(Texture2D.whiteTexture));
        Assert.That(Shader.GetGlobalVector(GlobalParams), Is.EqualTo(Vector4.zero));
    }

    private Material CreateMaterial()
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        return Track(new Material(shader));
    }

    private T Track<T>(T item) where T : Object
    {
        createdObjects.Add(item);
        return item;
    }

    private static FieldInfo Field(object instance, string name) => instance.GetType().GetField(name, InstanceField);
    private static void SetField(object instance, string name, object value) => Field(instance, name).SetValue(instance, value);

    private static string ReadUtf8WithoutBom(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3), Is.Not.EqualTo(Encoding.UTF8.GetPreamble()), path);
        return new UTF8Encoding(false, true).GetString(bytes);
    }
}
