using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Water.Editor;

public sealed class OceanSpecularBrdfEditModeTests
{
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";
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
    public void BrdfLibraryIsBomFreeAndUsesNoShaderResources()
    {
        string path = Path.Combine(Application.dataPath, "Shader", "FFTOceanBrdf.hlsl");
        Assert.That(File.Exists(path), Is.True, path);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3).SequenceEqual(Encoding.UTF8.GetPreamble()), Is.False, path);
        string source = new UTF8Encoding(false, true).GetString(bytes);
        Assert.That(source, Does.Contain("#ifndef WATER_FFT_OCEAN_BRDF_INCLUDED"));
        Assert.That(source, Does.Not.Match(@"(?im)^\s*#\s*(?:pragma|include)\b"
            + @"|\b(?:rw)?texture\w*|\bsampler\w*|\bsample_texture\w*|\btex(?:[123]d|cube)\w*\s*\("
            + @"|[.]\s*(?:Sample|Gather|Load)\w*\s*\("));
        Assert.That(source, Does.Not.Match(@"\b(?:WaterFresnel|ddx|ddy)\s*\("));
        Assert.That(source, Does.Contain("OceanSpecularResult EvaluateOceanDirectSpecular("));
    }

    [TestCase("_SpecularAAVariance", 0.35f)]
    [TestCase("_SpecularAAThreshold", 0.18f)]
    [TestCase("_SpecularAnisotropy", 0.22f)]
    [TestCase("_SunDiskAngularRadius", 0.012f)]
    [TestCase("_SpecularMultiScatter", 0.35f)]
    [TestCase("_SpecularMaxPeak", 10f)]
    public void OceanShaderExposesSpecularPropertyDefault(string property, float expected)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyType(index), Is.EqualTo(UnityEngine.Rendering.ShaderPropertyType.Range), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(expected), property);
    }

    [Test]
    public void OceanShaderEvaluatesBrdfFromFinalNormalWithinExistingVariantBudget()
    {
        string source = Water.Tests.EditMode.OceanShaderTestUtility.ReadShaderSource(ShaderPath);
        Water.Tests.EditMode.OceanShaderTestUtility.AssertUpperBoundBudget(
            ShaderPath, maxVariants: 2048, maxSamplers: 4, maxPragmas: 12);
        Assert.That(source, Does.Contain("#include \"FFTOceanBrdf.hlsl\""));
        Assert.That(source, Does.Not.Match(@"\b(?:Beckmann|SmithLambda|kMaxSunSpecular)\b"));

        string fragment = FindFunction(source, "Frag");
        Assert.That(fragment, Does.Match(@"surface\.slope\s*=\s*macroSlope\s*\+\s*capillary\.slope\s*\+\s*rain\.slope;"
            + @"[\s\S]*?float3 normal\s*=\s*normalize\(float3\(-surface\.slope\.x,\s*1\.0,\s*-surface\.slope\.y\)\);"
            + @"\s*float3 normalDx\s*=\s*ddx\(normal\);\s*float3 normalDy\s*=\s*ddy\(normal\);"));
        Assert.That(fragment, Does.Match(@"EvaluateLitWater\(input,\s*screenUV,\s*normal,\s*normalDx,\s*normalDy,"));
        string litWater = FindFunction(source, "EvaluateLitWater");
        Assert.That(litWater, Does.Match(@"aaKernel\s*=\s*EvaluateOceanProjectedAA\(normal,\s*normalDx,\s*normalDy,"));
        Assert.That(litWater, Does.Match(@"specResult\s*=\s*EvaluateOceanDirectSpecular\([^;]*\baaKernel\b"));
        Assert.That(litWater, Does.Match(@"directSpecular\s*=\s*sun\.color\s*\*\s*specResult\.total\s*\*\s*directVisibility"));
    }

    [Test]
    public void ReflectionAndPlanarRoughnessComeOnlyFromScalarLean()
    {
        string source = Water.Tests.EditMode.OceanShaderTestUtility.ReadShaderSource(ShaderPath);
        string litWater = FindFunction(source, "EvaluateLitWater");
        string reflection = FindFunction(source, "EvaluateOceanReflection");
        string planar = FindFunction(source, "SamplePlanarReflection");
        string fragment = FindFunction(source, "Frag");

        Assert.That(FindFunction(source, "EvaluateRoughnessSquared"), Does.Not.Match(@"\b(?:ddx|ddy|fwidth|EvaluateOceanProjectedAA)\s*\("));
        Assert.That(litWater, Does.Match(@"envRoughnessSq\s*=\s*EvaluateRoughnessSquared\(foam,\s*slopeVariance\);"
            + @"\s*float envRoughness\s*=\s*sqrt\(envRoughnessSq\);"
            + @"\s*float envRoughnessRoot\s*=\s*sqrt\(envRoughness\);"));
        Assert.That(litWater, Does.Match(@"fresnel\s*=\s*WaterFresnel\(nv,\s*fresnelExponent,\s*grazingScale\);"));
        Assert.That(Regex.Matches(source, @"\bWaterFresnel\s*\(").Count, Is.EqualTo(2), "Definition and environment call");
        Assert.That(litWater, Does.Match(@"EvaluateOceanReflection\([^;]*,\s*envRoughness,\s*envRoughnessRoot,\s*atmosphere,\s*sun\)"));
        Assert.That(reflection, Does.Contain("SamplePlanarReflection(planarNormal, view, screenUV, envRoughness)"));
        Assert.That(planar, Does.Match(@"roughFade\s*=\s*[^;]*\benvRoughness\);"));
        Assert.That(fragment, Does.Match(@"envRoughness\s*=\s*sqrt\(EvaluateRoughnessSquared\(finalFoam,\s*surface\.slopeVariance\)\);"
            + @"\s*half4 planar\s*=\s*SamplePlanarReflection\(planarNormal,\s*view,\s*screenUV,\s*envRoughness\);"));
        foreach (string function in new[] { reflection, planar })
            Assert.That(function, Does.Not.Match(@"\b(?:ddx|ddy|fwidth|normalDx|normalDy|aaKernel|OceanProjectedAAKernel|EvaluateOceanProjectedAA)\b"));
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
    public void OceanDebugViewKeepsItsIndexAndRoundTrips(string label, int selection, int baseMode, int subMode)
    {
        Assert.That(FFTOceanShaderGUI.FindDebugView(label), Is.EqualTo(selection));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((baseMode, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(baseMode, subMode), Is.EqualTo(selection));
    }

    [Test]
    public void GeneratorAppliesAnisotropyOnlyToFilteredSlopeMaps()
    {
        if (!SystemInfo.supportsComputeShaders)
            Assert.Ignore("Compute shaders are required.");
        RequireRandomWrite(RenderTextureFormat.ARGBFloat);
        RequireRandomWrite(RenderTextureFormat.RFloat);
        ComputeShader compute = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/InitialSpectrum.compute");
        Assert.That(compute, Is.Not.Null);

        Scene scene = EditorSceneManager.NewPreviewScene();
        GameObject ocean = null;
        try
        {
            ocean = new GameObject("E02 Slope Map Test");
            SceneManager.MoveGameObjectToScene(ocean, scene);
            var band = ocean.AddComponent<InitialSpectrumGenerator>();
            band.PauseAutomaticSimulation = true;
            band.spectrumShader = compute;
            band.resolution = 32;

            band.filterOceanMaps = true;
            band.Generate();
            Assert.That(band.HasSpectrum, Is.True);
            RenderTexture filteredSlope = band.SlopeAndJacobian;
            AssertSampling(filteredSlope, FilterMode.Trilinear, 8, true);
            AssertSampling(band.DisplacementAndFoam, FilterMode.Trilinear, 1, true);

            band.filterOceanMaps = false;
            band.Generate();
            Assert.That(band.HasSpectrum, Is.True);
            Assert.That(band.SlopeAndJacobian, Is.Not.SameAs(filteredSlope));
            AssertSampling(band.SlopeAndJacobian, FilterMode.Bilinear, 1, false);
            AssertSampling(band.DisplacementAndFoam, FilterMode.Bilinear, 1, false);
        }
        finally
        {
            Object.DestroyImmediate(ocean);
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static string FindFunction(string source, string name)
    {
        // Top-level ShaderLab HLSL functions share the same indentation for their closing brace.
        Match match = Regex.Match(source, @"(?ms)^ {12}\w+\s+" + name + @"\s*\([^;]*?\{.*?^ {12}\}");
        Assert.That(match.Success, Is.True, name);
        return match.Value;
    }

    private static void RequireRandomWrite(RenderTextureFormat format)
    {
        if (!SystemInfo.SupportsRenderTextureFormat(format) || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(format))
            Assert.Ignore($"Random write to {format} is required.");
    }

    private static void AssertSampling(RenderTexture texture, FilterMode filter, int anisotropy, bool mipMaps)
    {
        Assert.That(texture, Is.Not.Null);
        Assert.That(texture.IsCreated(), Is.True, texture.name);
        Assert.That(texture.filterMode, Is.EqualTo(filter), texture.name);
        Assert.That(texture.anisoLevel, Is.EqualTo(anisotropy), texture.name);
        Assert.That(texture.useMipMap, Is.EqualTo(mipMaps), texture.name);
    }
}
