using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanScreenSpaceReflectionEditModeTests
{
    // This test assembly has no direct reference to the URP renderer feature base type.
    private static readonly Type Feature = typeof(OceanPlanarReflection).Assembly
        .GetType("Water.Ocean.OceanSSRRendererFeature", throwOnError: true);
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ComputePath = "Assets/Shader/OceanSSRPyramid.compute";

    [Test]
    public void FeatureDefaultsToTheFrozenPassEventAndMipBudgets()
    {
        var feature = ScriptableObject.CreateInstance(Feature);
        try
        {
            Assert.That(Convert.ToInt32(Feature.GetField("passEvent", PrivateInstance).GetValue(feature)), Is.EqualTo(449));
            Assert.That(Feature.GetField("colorMipCount", PrivateInstance).GetValue(feature), Is.EqualTo(5));
            Assert.That(Feature.GetField("maxHiZMipCount", PrivateInstance).GetValue(feature), Is.EqualTo(8));
            Assert.That(Feature.GetField("pyramidCompute", PrivateInstance).GetValue(feature),
                Is.EqualTo(AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath)));
        }
        finally
        {
            Object.DestroyImmediate(feature);
        }
    }

    [TestCase(2331, 1311, 1165, 655)]
    [TestCase(1, 9, 1, 4)]
    [TestCase(1, 1, 1, 1)]
    public void HalfResolutionUsesFloorAndKeepsEachAxisNonzero(int w, int h, int expectedW, int expectedH)
    {
        Assert.That(InvokeMath("ComputeHalfResolution", w, h),
            Is.EqualTo(new Vector2Int(expectedW, expectedH)));
    }

    [TestCase(1165, 655, 1, 582, 327)]
    [TestCase(1165, 655, 4, 72, 40)]
    [TestCase(1165, 655, 7, 9, 5)]
    [TestCase(1, 9, 3, 1, 1)]
    public void MipSizeMatchesTheTextureChain(int w, int h, int mip, int expectedW, int expectedH)
    {
        Assert.That(InvokeMath("ComputeMipSize", w, h, mip), Is.EqualTo(new Vector2Int(expectedW, expectedH)));
    }

    [TestCase(1165, 655, 8, 8)]
    [TestCase(1165, 655, 5, 5)]
    [TestCase(1, 9, 8, 4)]
    [TestCase(1, 1, 8, 1)]
    public void MipCountRespectsBothTheBudgetAndTextureSize(int w, int h, int limit, int expected)
    {
        Assert.That(InvokeMath("ComputeHiZMipCount", w, h, limit), Is.EqualTo(expected));
    }

    [TestCase("CS_BuildHiZFromDepth")]
    [TestCase("CS_DownsampleHiZ")]
    [TestCase("CS_BuildColorMip0")]
    [TestCase("CS_DownsampleColor")]
    public void PyramidKernelUsesEightByEightGroups(string name)
    {
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(compute, Is.Not.Null);
        Assert.That(compute.HasKernel(name), Is.True);
        compute.GetKernelThreadGroupSizes(compute.FindKernel(name), out uint x, out uint y, out uint z);
        Assert.That((x, y, z), Is.EqualTo((8u, 8u, 1u)));
    }

    [TestCase(true, 7, 7)]
    [TestCase(false, 7, 7)]
    [TestCase(true, 1, 7)]
    [TestCase(false, 1, 7)]
    public void HiZReductionKeepsTheNearestDepthOnOddEdges(bool reversedZ, int width, int height)
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback
            || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RFloat))
            Assert.Ignore("This test requires RFloat compute and GPU readback.");

        var asset = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(asset, Is.Not.Null);
        var compute = Object.Instantiate(asset);
        var depth = new Texture2D(width, height, TextureFormat.RFloat, false, true);
        int halfWidth = Mathf.Max(1, width >> 1);
        int halfHeight = Mathf.Max(1, height >> 1);
        var firstMip = new RenderTexture(halfWidth, halfHeight, 0, RenderTextureFormat.RFloat)
            { enableRandomWrite = true };
        var secondMip = new RenderTexture(1, 1, 0, RenderTextureFormat.RFloat) { enableRandomWrite = true };
        try
        {
            float background = reversedZ ? 0.2f : 0.8f;
            float nearest = reversedZ ? 0.9f : 0.1f;
            float[] input = Enumerable.Repeat(background, width * height).ToArray();
            input[input.Length - 1] = nearest;
            depth.SetPixelData(input, 0);
            depth.Apply();
            Assert.That(firstMip.Create(), Is.True);
            Assert.That(secondMip.Create(), Is.True);

            compute.SetFloat("_SSRReversedZ", reversedZ ? 1f : 0f);
            int build = compute.FindKernel("CS_BuildHiZFromDepth");
            compute.SetInts("_SSRDepthSizes", width, height, halfWidth, halfHeight);
            compute.SetTexture(build, "_CameraDepthTexture", depth);
            compute.SetTexture(build, "_HiZDst", firstMip);
            compute.Dispatch(build, 1, 1, 1);

            var readback = AsyncGPUReadback.Request(firstMip, 0);
            readback.WaitForCompletion();
            Assert.That(readback.hasError, Is.False);
            var mip = readback.GetData<float>();
            for (int i = 0; i < mip.Length; ++i)
                Assert.That(mip[i], Is.EqualTo(i == mip.Length - 1 ? nearest : background).Within(1e-6f), $"Texel {i}");

            int downsample = compute.FindKernel("CS_DownsampleHiZ");
            compute.SetInt("_SSRSrcMip", 0);
            compute.SetInts("_SSRDepthSizes", halfWidth, halfHeight, 1, 1);
            compute.SetTexture(downsample, "_HiZSrc", firstMip);
            compute.SetTexture(downsample, "_HiZDst", secondMip);
            compute.Dispatch(downsample, 1, 1, 1);
            readback = AsyncGPUReadback.Request(secondMip, 0);
            readback.WaitForCompletion();
            Assert.That(readback.hasError, Is.False);
            Assert.That(readback.GetData<float>()[0], Is.EqualTo(nearest).Within(1e-6f));
        }
        finally
        {
            Object.DestroyImmediate(firstMip);
            Object.DestroyImmediate(secondMip);
            Object.DestroyImmediate(depth);
            Object.DestroyImmediate(compute);
        }
    }

    [TestCase("_SSRStrength", 1f)]
    [TestCase("_SSRMaxDistance", 180f)]
    [TestCase("_SSRThickness", 0.65f)]
    [TestCase("_SSRMaxSteps", 32f)]
    [TestCase("_SSRCapillaryScale", 0.4f)]
    [TestCase("_SSRRainScale", 1f)]
    [TestCase("_SSREdgeFade", 0.08f)]
    [TestCase("_SSRConeStretch", 1.25f)]
    [TestCase("_SSRBackfaceBounce", 0.85f)]
    [TestCase("_SkyProbeBlend", 0.32f)]
    public void OceanShaderDeclaresTheExpectedDefaults(string property, float expected)
    {
        Shader shader = Shader.Find("Water/FFT Ocean");
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(expected).Within(1e-6f));
    }

    [Test]
    public void OceanShaderKeepsTheVariantBudgetAndSharesPyramidSamplers()
    {
        string shader = ReadShader("FFTOcean.shader");
        int variants = 1;
        foreach (Match group in Regex.Matches(shader, @"(?m)^\s*#pragma\s+(shader_feature\w*|multi_compile\w*)[ \t]+([^\r\n]+)"))
        {
            int keywords = Regex.Split(group.Groups[2].Value.Trim(), @"\s+").Length;
            variants *= keywords == 1 && group.Groups[1].Value.StartsWith("shader_feature", StringComparison.Ordinal)
                ? 2 : keywords;
        }
        Assert.That(variants, Is.EqualTo(2048));
        string trace = ReadShader("FFTOceanSSR.hlsl");
        Assert.That(shader + trace, Does.Not.Match(@"\b(?:SAMPLER\s*\(\s*|SamplerState\s+)(?:sampler_)?_?Ocean(?:HiZDepth|SSRColor)Tex\b"));
        Assert.That(trace, Does.Match(@"SAMPLE_TEXTURE2D_LOD\(_OceanHiZDepthTex,\s*sampler_PointClamp,"));
        Assert.That(trace, Does.Match(@"SAMPLE_TEXTURE2D_LOD\(_OceanSSRColorTex,\s*sampler_TrilinearClamp,"));
        Assert.That(trace, Does.Not.Contain("uv.y = 1.0 - uv.y"));
        Assert.That(trace, Does.Contain("envRoughness * envRoughness"));
        Assert.That(trace, Does.Contain("0.5 * _OceanSSRParams.w"));
        // C-10 & C-36 regressions: no sky-hit cellUV fallback, capped stepDelta, waterline floor clamp, finite sharp clamp.
        Assert.That(trace, Does.Not.Contain("hitUV = cellUV;"));
        Assert.That(trace, Does.Contain("max(positionWS.y, _GridCenter.y) - 0.05"));
        Assert.That(trace, Does.Contain("isfinite(sharpRaw)"));
        string pyramid = ReadShader("OceanSSRPyramid.compute");
        Assert.That(pyramid, Does.Contain("FilterColorMip0(_CameraOpaqueTexture"));
        Assert.That(pyramid, Does.Contain("FilterColorDownsample(_ColorSrc"));
    }

    [TestCase(false, 0)]
    [TestCase(true, 0)]
    [TestCase(true, 7)]
    public void OceanPassCompilesWithSsrAndExistingFeatureCombinations(bool enableFeatures, int debugMode)
    {
        Shader shader = Shader.Find("Water/FFT Ocean");
        Assert.That(shader, Is.Not.Null);
        var material = new Material(shader);
        try
        {
            material.SetFloat("_UseRefraction", enableFeatures ? 1f : 0f);
            material.SetFloat("_UsePlanarReflection", enableFeatures ? 1f : 0f);
            material.SetFloat("_UseFoamDetail", enableFeatures ? 1f : 0f);
            material.SetFloat("_UseCloudShadow", enableFeatures ? 1f : 0f);
            material.SetFloat("_DebugMode", debugMode);
            FFTOceanShaderGUI.SyncKeywords(material);
            ShaderUtil.CompilePass(material, 0, true);
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
                string.Join("\n", ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase("PlanarReflection", 11, 1)]
    [TestCase("SSRHitAndMip", 26, 2)]
    [TestCase("ReflectionSources", 27, 3)]
    public void NewDebugViewsAppendAfterExistingViews(string label, int index, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(index));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(index), Is.EqualTo((7, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(7, subMode), Is.EqualTo(index));
    }

    [Test]
    public void DisposeClearsPublishedGlobals()
    {
        string[] vectorNames = { "_OceanSSRParams", "_OceanSSRHiZSize", "_OceanSSRFullSize" };
        string[] textureNames = { "_OceanHiZDepthTex", "_OceanSSRColorTex" };
        const string probeWeight = "_OceanLocalProbeWeight";
        Vector4[] originalVectors = vectorNames.Select(Shader.GetGlobalVector).ToArray();
        Texture[] originalTextures = textureNames.Select(Shader.GetGlobalTexture).ToArray();
        float originalWeight = Shader.GetGlobalFloat(probeWeight);
        var feature = ScriptableObject.CreateInstance(Feature);
        var texture = new Texture2D(1, 1);
        try
        {
            foreach (string name in vectorNames)
                Shader.SetGlobalVector(name, Vector4.one);
            foreach (string name in textureNames)
                Shader.SetGlobalTexture(name, texture);
            Shader.SetGlobalFloat(probeWeight, 1f);

            ((IDisposable)feature).Dispose();

            foreach (string name in vectorNames)
                Assert.That(Shader.GetGlobalVector(name), Is.EqualTo(Vector4.zero), name);
            foreach (string name in textureNames)
                Assert.That(Shader.GetGlobalTexture(name), Is.Null, name);
            Assert.That(Shader.GetGlobalFloat(probeWeight), Is.Zero);
        }
        finally
        {
            Object.DestroyImmediate(feature);
            Object.DestroyImmediate(texture);
            for (int i = 0; i < vectorNames.Length; ++i)
                Shader.SetGlobalVector(vectorNames[i], originalVectors[i]);
            for (int i = 0; i < textureNames.Length; ++i)
                Shader.SetGlobalTexture(textureNames[i], originalTextures[i]);
            Shader.SetGlobalFloat(probeWeight, originalWeight);
        }
    }

    [Test]
    public void PlanarUsesOptionalFarClipAndSuppressesDuplicateAtmosphere()
    {
        var field = typeof(OceanPlanarReflection).GetField("reflectionFarClip", PrivateInstance);
        Assert.That(field, Is.Not.Null);
        Assert.That(field.IsDefined(typeof(SerializeField), inherit: false), Is.True);
        string reflection = File.ReadAllText(Path.Combine(Application.dataPath, "Scripts", "Ocean", "OceanPlanarReflection.cs"));
        Assert.That(reflection, Does.Match(@"reflectionFarClip\s*=\s*0f;"));
        Assert.That(reflection, Does.Contain("Mathf.Min(sourceCamera.farClipPlane, reflectionFarClip)"));
        Assert.That(ReadShader("FFTOceanSky.shader"),
            Does.Contain("coronaMask *= (half)(1.0 - saturate(_OceanPlanarReflectionParams.w));"));
        Assert.That(ReadShader("OceanCoastalSurface.shader"),
            Does.Match(@"if\s*\(_OceanPlanarReflectionParams\.w < 0\.5\)\s*\{\s*color\.rgb = EvaluateAtmosphereFogWithSun"));
    }

    private static object InvokeMath(string name, params object[] args) =>
        Feature.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);

    private static string ReadShader(string file) => File.ReadAllText(Path.Combine(Application.dataPath, "Shader", file));
}
