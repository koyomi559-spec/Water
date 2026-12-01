using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanPlanarReflectionEditModeTests
{
    private const string GlobalTexture = "_OceanPlanarReflectionTex";
    private const string GlobalParams = "_OceanPlanarReflectionParams";
    private readonly List<Object> createdObjects = new List<Object>();
    private Texture originalTexture;
    private Vector4 originalParams;

    [SetUp]
    public void SaveGlobals()
    {
        originalTexture = Shader.GetGlobalTexture(GlobalTexture);
        originalParams = Shader.GetGlobalVector(GlobalParams);
    }

    [TearDown]
    public void RestoreGlobalsAndDestroyObjects()
    {
        for (int i = createdObjects.Count - 1; i >= 0; i--)
            Object.DestroyImmediate(createdObjects[i]);

        createdObjects.Clear();
        Shader.SetGlobalTexture(GlobalTexture, originalTexture);
        Shader.SetGlobalVector(GlobalParams, originalParams);
    }

    [TestCase(0f)]
    [TestCase(3.25f)]
    [TestCase(-1.75f)]
    public void ReflectionMatrix_MirrorsPointsAndDirectionsAcrossWaterHeight(float height)
    {
        Vector3 planePoint = new Vector3(4f, height, -2f);
        Matrix4x4 matrix = OceanPlanarReflection.CalculateReflectionMatrix(planePoint, Vector3.up);
        Vector3 point = new Vector3(2f, height + 5f, 4f);

        Assert.That(matrix.MultiplyPoint(planePoint), Is.EqualTo(planePoint));
        Assert.That(matrix.MultiplyPoint(point), Is.EqualTo(new Vector3(2f, height - 5f, 4f)));
        Assert.That(matrix.MultiplyVector(Vector3.up), Is.EqualTo(Vector3.down));
        Assert.That(matrix.MultiplyVector(Vector3.forward), Is.EqualTo(Vector3.forward));
        Assert.That(matrix.determinant, Is.EqualTo(-1f).Within(1e-6f));
    }

    [TestCase(0f, 1f)]
    [TestCase(0.07f, 1f)]
    [TestCase(0.07f, -1f)]
    public void CameraSpacePlane_UsesOffsetAndFacesRequestedSide(float offset, float sideSign)
    {
        Matrix4x4 view = Matrix4x4.TRS(new Vector3(3f, -2f, 8f), Quaternion.Euler(36f, 18f, 0f),
            Vector3.one).inverse;
        Vector3 planePoint = new Vector3(4f, 2.5f, -2f);
        Vector4 plane = OceanPlanarReflection.CalculateCameraSpacePlane(view, planePoint, Vector3.up, sideSign, offset);
        var normal = new Vector3(plane.x, plane.y, plane.z);

        Assert.That(Vector3.Distance(normal, view.MultiplyVector(Vector3.up) * sideSign), Is.LessThan(1e-6f));
        Assert.That(Vector3.Dot(normal, view.MultiplyPoint(planePoint)) + plane.w,
            Is.EqualTo(-offset * sideSign).Within(1e-5f));
    }

    [TestCase(1920, 1080, 0.5f, 1280, 960, 540)]
    [TestCase(3840, 2160, 0.5f, 1280, 1280, 720)]
    [TestCase(2160, 3840, 0.5f, 1280, 720, 1280)]
    [TestCase(8, 4, 0.25f, 1280, 16, 16)]
    public void TargetResolution_ScalesWithinBounds(int width, int height, float scale, int max, int expectedWidth,
        int expectedHeight)
    {
        Assert.That(OceanPlanarReflection.ComputeTargetResolution(width, height, scale, max),
            Is.EqualTo(new Vector2Int(expectedWidth, expectedHeight)));
    }

    [Test]
    public void OnDisable_ClearsGlobalTextureAndParams()
    {
        var ocean = Track(new GameObject("B003 EditMode Ocean"));
        var reflection = ocean.AddComponent<OceanPlanarReflection>();
        Shader.SetGlobalTexture(GlobalTexture, Track(new Texture2D(1, 1)));
        Shader.SetGlobalVector(GlobalParams, Vector4.one);

        reflection.enabled = false;

        Assert.That(Shader.GetGlobalTexture(GlobalTexture), Is.Null);
        Assert.That(Shader.GetGlobalVector(GlobalParams), Is.EqualTo(Vector4.zero));
    }

    [TestCase("_PlanarReflectionRoughnessFade", 0.52f)]
    [TestCase("_PlanarReflectionEdgeFade", 0.08f)]
    public void OceanShader_UsesExpectedPlanarDefaults(string property, float expected)
    {
        Material ocean = CreateOceanMaterial();
        Assert.That(ocean.HasProperty(property), Is.True);
        Assert.That(ocean.GetFloat(property), Is.EqualTo(expected).Within(1e-6f));
    }

    [TestCase("FFTOcean.shader", 2048)]
    [TestCase("FFTOceanSky.shader", 1)]
    public void Shader_StaysWithinTheoreticalVariantBudget(string fileName, int budget)
    {
        string shader = File.ReadAllText(Path.Combine(Application.dataPath, "Shader", fileName));
        string source = Regex.Replace(shader, @"/\*[\s\S]*?\*/|//[^\r\n]*", string.Empty);
        const string keywordGroup =
            @"^[ \t]*#pragma[ \t]+((?:shader_feature|multi_compile)\w*)[ \t]+([^\r\n]+)";
        const string program = @"\bHLSLPROGRAM\b[\s\S]*?\bENDHLSL\b";
        MatchCollection programs = Regex.Matches(source, program);
        Assert.That(programs.Count, Is.GreaterThan(0));
        foreach (Match pass in programs)
        {
            int variants = 1;
            foreach (Match group in Regex.Matches(pass.Value, keywordGroup, RegexOptions.Multiline))
            {
                int keywords = Regex.Split(group.Groups[2].Value.Trim(), @"\s+").Length;
                bool optionalKeyword = keywords == 1 && group.Groups[1].Value.StartsWith("shader_feature",
                    StringComparison.Ordinal);
                variants = checked(variants * (optionalKeyword ? 2 : keywords));
            }

            Assert.That(variants, Is.LessThanOrEqualTo(budget), fileName);
        }
    }

    [Test]
    public void PlanarReflectionDebug_SelectsOnlyBandLodAndNoneClearsSubMode()
    {
        Material ocean = CreateOceanMaterial();
        var stale = ocean.shader.keywordSpace.FindKeyword("_DEBUG_MODE_SCATTERSPLIT");
        Assert.That(stale.isValid, Is.True);
        ocean.SetKeyword(in stale, true);
        ocean.SetFloat("_DebugMode", 7f);
        ocean.SetFloat("_DebugSubMode", 1f);

        FFTOceanShaderGUI.SyncKeywords(ocean);

        Assert.That(ocean.GetFloat("_DebugMode"), Is.EqualTo(7f));
        Assert.That(ocean.GetFloat("_DebugSubMode"), Is.EqualTo(1f));
        Assert.That(EnabledDebugKeywords(ocean), Is.EqualTo(new[] { "_DEBUG_MODE_BANDLOD" }));

        ocean.SetFloat("_DebugMode", 0f);
        FFTOceanShaderGUI.SyncKeywords(ocean);

        Assert.That(EnabledDebugKeywords(ocean), Is.Empty);
        Assert.That(ocean.GetFloat("_DebugSubMode"), Is.Zero);
    }

    private static IEnumerable<string> EnabledDebugKeywords(Material ocean)
    {
        return ocean.enabledKeywords.Select(keyword => keyword.name)
            .Where(name => name.StartsWith("_DEBUG_MODE_", StringComparison.Ordinal));
    }

    private Material CreateOceanMaterial()
    {
        Shader shader = Shader.Find("Water/FFT Ocean");
        Assert.That(shader, Is.Not.Null);
        return Track(new Material(shader));
    }

    private T Track<T>(T created) where T : Object
    {
        createdObjects.Add(created);
        return created;
    }
}
