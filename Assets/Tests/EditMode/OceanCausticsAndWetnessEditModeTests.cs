using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanCausticsAndWetnessEditModeTests
{
    private static readonly int ShoreDampZoneId = Shader.PropertyToID("_OceanShoreDampZone");
    private static readonly int ShoreDampParamsId = Shader.PropertyToID("_OceanShoreDampParams");

    private readonly List<Object> createdObjects = new List<Object>();
    private Vector4 previousDampZone;
    private Vector4 previousDampParams;

    [SetUp]
    public void SaveShaderGlobals()
    {
        previousDampZone = Shader.GetGlobalVector(ShoreDampZoneId);
        previousDampParams = Shader.GetGlobalVector(ShoreDampParamsId);
    }

    [TearDown]
    public void DestroyTemporaryObjects()
    {
        foreach (Object item in createdObjects)
            Object.DestroyImmediate(item);

        createdObjects.Clear();
        Shader.SetGlobalVector(ShoreDampZoneId, previousDampZone);
        Shader.SetGlobalVector(ShoreDampParamsId, previousDampParams);
    }

    [TestCase("_CausticsStrength", 1.15f)]
    [TestCase("_CausticsScale", 0.65f)]
    [TestCase("_CausticsSpeed", 0.42f)]
    [TestCase("_CausticsChromaticSplit", 0.032f)]
    [TestCase("_CausticsDepthFade", 4.8f)]
    [TestCase("_CausticsDistance", 65f)]
    public void OceanShader_UsesCausticsDefaults(string property, float expected)
    {
        Material ocean = CreateMaterial("Water/FFT Ocean");
        AssertFloatProperty(ocean, property, expected);
    }

    [Test]
    public void CausticsDebug_ReusesRefractionDepthAndNoneClearsSubMode()
    {
        Material ocean = CreateMaterial("Water/FFT Ocean");
        int selection = FFTOceanShaderGUI.FindDebugView("Caustics");
        Assert.That(selection, Is.GreaterThanOrEqualTo(0));
        var mode = FFTOceanShaderGUI.GetDebugModeValues(selection);
        Assert.That(mode, Is.EqualTo((6, 1)));

        var stale = ocean.shader.keywordSpace.FindKeyword("_DEBUG_MODE_SCATTERSPLIT");
        Assert.That(stale.isValid, Is.True);
        ocean.SetKeyword(in stale, true);
        ocean.SetFloat("_DebugMode", mode.BaseMode);
        ocean.SetFloat("_DebugSubMode", mode.SubMode);
        FFTOceanShaderGUI.SyncKeywords(ocean);
        Assert.That(ocean.GetFloat("_DebugSubMode"), Is.EqualTo(1f));
        Assert.That(EnabledDebugKeywords(ocean), Is.EqualTo(new[] { "_DEBUG_MODE_REFRACTIONDEPTH" }));

        int none = FFTOceanShaderGUI.FindDebugView("None");
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(none), Is.EqualTo((0, 0)));
        ocean.SetFloat("_DebugMode", FFTOceanShaderGUI.GetDebugModeValues(none).BaseMode);
        FFTOceanShaderGUI.SyncKeywords(ocean);
        Assert.That(ocean.GetFloat("_DebugSubMode"), Is.Zero);
        Assert.That(EnabledDebugKeywords(ocean), Is.Empty);
    }

    [TestCase("FFTOcean.shader", 2048)]
    [TestCase("OceanCoastalSurface.shader", 16)]
    public void Shader_StaysWithinVariantBudget(string fileName, int budget)
    {
        string source = File.ReadAllText(Path.Combine(Application.dataPath, "Shader", fileName));
        source = Regex.Replace(source, @"/\*[\s\S]*?\*/|//[^\r\n]*", string.Empty);
        MatchCollection programs = Regex.Matches(source, @"\bHLSLPROGRAM\b[\s\S]*?\bENDHLSL\b");
        Assert.That(programs.Count, Is.GreaterThan(0));

        foreach (Match program in programs)
        {
            int variants = 1;
            foreach (Match group in Regex.Matches(program.Value,
                @"^[ \t]*#pragma[ \t]+((?:shader_feature|multi_compile)\w*)[ \t]+([^\r\n]+)", RegexOptions.Multiline))
            {
                int keywords = Regex.Split(group.Groups[2].Value.Trim(), @"\s+").Length;
                if (keywords == 1 && group.Groups[1].Value.StartsWith("shader_feature", StringComparison.Ordinal))
                    keywords = 2;

                variants = checked(variants * keywords);
            }

            Assert.That(variants, Is.LessThanOrEqualTo(budget), fileName);
        }
    }

    [Test]
    public void CoastalShader_ProvidesAllPassesAndCompiles()
    {
        Material coastal = CreateMaterial(OceanCoastalStageSetup.ShaderName);
        Assert.That(coastal.shader.isSupported, Is.True);
        Assert.That(ShaderUtil.ShaderHasError(coastal.shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(coastal.shader).Select(message => message.message)));
        Assert.That(coastal.passCount, Is.EqualTo(5));
        foreach (string pass in new[] { "UniversalForward", "ShadowCaster", "DepthOnly", "DepthNormals", "MotionVectors" })
            Assert.That(coastal.FindPass(pass), Is.GreaterThanOrEqualTo(0), pass);
    }

    [Test]
    public void CoastalShader_UsesDryWetAndCloudDefaults()
    {
        Material coastal = CreateMaterial(OceanCoastalStageSetup.ShaderName);
        Assert.That(coastal.HasProperty("_BaseMap"), Is.True);
        AssertColorProperty(coastal, "_BaseColor", new Color(0.21f, 0.23f, 0.24f, 1f));
        AssertColorProperty(coastal, "_SlopeTopColor", new Color(0.38f, 0.36f, 0.31f, 1f));
        AssertFloatProperty(coastal, "_SlopeBlend", 0.7f);
        AssertFloatProperty(coastal, "_Smoothness", 0.28f);
        AssertFloatProperty(coastal, "_Metallic", 0f);
        AssertFloatProperty(coastal, "_WetnessHeight", 0.65f);
        AssertFloatProperty(coastal, "_SplashHeight", 0.45f);
        AssertFloatProperty(coastal, "_WetDarkening", 0.56f);
        AssertFloatProperty(coastal, "_WetSmoothness", 0.82f);
        AssertFloatProperty(coastal, "_WetStreakStrength", 0.12f);
        AssertFloatProperty(coastal, "_CloudShadowStrength", 1f);
        Assert.That(coastal.GetColor("_EmissionColor"), Is.EqualTo(Color.black));
    }

    [Test]
    public void SandSlope_HasShallowsAndDeepEdges()
    {
        Mesh sand = AssertDeterministicMesh(OceanCoastalStageSetup.BuildSandSlope);
        Assert.That(sand.bounds.min.y, Is.EqualTo(-14f).Within(1e-5f));
        Assert.That(sand.bounds.max.y, Is.Positive);
        Assert.That(sand.vertices.Any(vertex => Mathf.Abs(vertex.y + 2.8f) < 0.05f), Is.True);
        Assert.That(sand.normals.All(normal => normal.y > 0f), Is.True);
    }

    [TestCase(0f, 16f, 34f, 0f)]
    [TestCase(16f, 16f, 34f, 0f)]
    [TestCase(20.5f, 16f, 34f, 0.15625f)]
    [TestCase(25f, 16f, 34f, 0.5f)]
    [TestCase(34f, 16f, 34f, 1f)]
    [TestCase(50f, 16f, 34f, 1f)]
    [TestCase(16.5f, 16f, 10f, 0.5f)]
    public void ShorelineZone_SmoothsBetweenInnerAndOuterRadii(float distance, float inner, float outer, float expected)
    {
        var center = new Vector2(46f, -15f);
        Vector2 point = center + Vector2.up * distance;

        Assert.That(OceanShorelineZone.EvaluateZoneFactor(point, center, inner, outer),
            Is.EqualTo(expected).Within(1e-6f));
    }

    [Test]
    public void ShorelineZone_PublishesDefaultsAndTransformAndClearsOnDisable()
    {
        GameObject owner = Track(new GameObject("B004 EditMode Shoreline"));
        OceanShorelineZone zone = owner.AddComponent<OceanShorelineZone>();
        Assert.That(Shader.GetGlobalVector(ShoreDampZoneId), Is.EqualTo(new Vector4(46f, -15f, 16f, 34f)));
        Assert.That(Shader.GetGlobalVector(ShoreDampParamsId), Is.EqualTo(new Vector4(0.22f, 0.35f, 1f, 0f)));

        owner.transform.position = new Vector3(8f, 3f, -9f);
        using var serialized = new SerializedObject(zone);
        serialized.FindProperty("useTransformXZ").boolValue = true;
        serialized.FindProperty("outerRadius").floatValue = 12f;
        serialized.ApplyModifiedPropertiesWithoutUndo();

        zone.ApplyGlobals();
        Assert.That(Shader.GetGlobalVector(ShoreDampZoneId), Is.EqualTo(new Vector4(8f, -9f, 16f, 17f)));

        zone.enabled = false;
        Assert.That(Shader.GetGlobalVector(ShoreDampParamsId), Is.EqualTo(Vector4.zero));
        zone.enabled = true;
        Assert.That(Shader.GetGlobalVector(ShoreDampParamsId).z, Is.EqualTo(1f));

        OceanShorelineZone.ClearGlobals();
        Assert.That(Shader.GetGlobalVector(ShoreDampParamsId), Is.EqualTo(Vector4.zero));
        zone.ApplyGlobals();
        Object.DestroyImmediate(zone);
        Assert.That(Shader.GetGlobalVector(ShoreDampParamsId), Is.EqualTo(Vector4.zero));
    }

    [Test]
    public void SandSlope_WorldBoundsClearCam01RightFrustumPlane()
    {
        Mesh sand = Track(OceanCoastalStageSetup.BuildSandSlope());
        Vector3 scale = OceanCoastalStageSetup.SandSlopeScale;
        Vector3 position = OceanCoastalStageSetup.SandSlopePosition;
        var worldBounds = new Bounds(position + Vector3.Scale(sand.bounds.center, scale),
            Vector3.Scale(sand.bounds.size, scale));

        var cameraPosition = new Vector3(5f, 3f, 4.5f);
        Quaternion cameraRotation = Quaternion.Euler(17.564f, 42.709f, 0f);
        const float aspect = 2331f / 1311f;
        float horizontalHalfFovTangent = Mathf.Tan(30f * Mathf.Deg2Rad) * aspect;
        Vector3 outward = cameraRotation * new Vector3(1f, 0f, -horizontalHalfFovTangent).normalized;

        // The right frustum plane includes pitch. Use the deepest north-west AABB corner as the worst case.
        Assert.That(outward.x, Is.Positive);
        Assert.That(outward.y, Is.Positive);
        Assert.That(outward.z, Is.Negative);
        var nearestCorner = new Vector3(worldBounds.min.x, worldBounds.min.y, worldBounds.max.z);
        float clearance = Vector3.Dot(outward, nearestCorner - cameraPosition);
        Assert.That(clearance, Is.GreaterThan(2f));
    }

    [TestCase(2.35f, 1.5f, 1.75f, 14)]
    [TestCase(1.35f, 0.86f, 1.1f, 31)]
    [TestCase(1.05f, 1.82f, 0.92f, 57)]
    public void ReefRock_HasDeterministicGeometry(float x, float y, float z, int seed)
    {
        AssertDeterministicMesh(() => OceanCoastalStageSetup.BuildReefRock(new Vector3(x, y, z), seed));
    }

    [Test]
    public void Lighthouse_HasDeterministicBodyAndLantern()
    {
        Mesh body = AssertDeterministicMesh(OceanCoastalStageSetup.BuildLighthouseBody);
        Mesh lantern = AssertDeterministicMesh(OceanCoastalStageSetup.BuildLighthouseLantern);
        Assert.That(lantern.bounds.min.y, Is.GreaterThan(body.bounds.min.y));
        Assert.That(lantern.bounds.max.y, Is.LessThan(body.bounds.max.y));
    }

    private Mesh AssertDeterministicMesh(Func<Mesh> build)
    {
        Mesh first = Track(build());
        Mesh second = Track(build());
        Vector3[] vertices = first.vertices;
        int[] indices = first.triangles;
        Bounds bounds = first.bounds;

        Assert.That(vertices.Length, Is.GreaterThan(3));
        Assert.That(first.normals.Length, Is.EqualTo(vertices.Length));
        Assert.That(first.tangents.Length, Is.EqualTo(vertices.Length));
        Assert.That(vertices.All(IsFinite), Is.True);
        Assert.That(first.normals.All(normal => IsFinite(normal) && Mathf.Abs(normal.sqrMagnitude - 1f) < 1e-3f),
            Is.True);
        Assert.That(first.tangents.All(tangent => IsFinite(tangent.x) && IsFinite(tangent.y)
            && IsFinite(tangent.z) && IsFinite(tangent.w)), Is.True);
        Assert.That(IsFinite(bounds.center) && IsFinite(bounds.size), Is.True);
        Assert.That(bounds.size.x, Is.Positive);
        Assert.That(bounds.size.y, Is.Positive);
        Assert.That(bounds.size.z, Is.Positive);
        Assert.That(indices.Length, Is.Positive);
        Assert.That(indices.Length % 3, Is.Zero);
        Assert.That(indices.All(index => index >= 0 && index < vertices.Length), Is.True);
        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector3 ab = vertices[indices[i + 1]] - vertices[indices[i]];
            Vector3 ac = vertices[indices[i + 2]] - vertices[indices[i]];
            if (Vector3.Cross(ab, ac).sqrMagnitude <= 1e-12f)
                Assert.Fail($"{first.name} contains a degenerate triangle at index {i}.");
        }

        Assert.That(second.vertices, Is.EqualTo(vertices));
        Assert.That(second.triangles, Is.EqualTo(indices));
        Assert.That(second.normals, Is.EqualTo(first.normals));
        Assert.That(second.tangents, Is.EqualTo(first.tangents));
        Assert.That(second.bounds, Is.EqualTo(bounds));
        return first;
    }

    private Material CreateMaterial(string shaderName)
    {
        Shader shader = Shader.Find(shaderName);
        Assert.That(shader, Is.Not.Null, shaderName);
        return Track(new Material(shader));
    }

    private T Track<T>(T item) where T : Object
    {
        createdObjects.Add(item);
        return item;
    }

    private static void AssertFloatProperty(Material material, string property, float expected)
    {
        Assert.That(material.HasProperty(property), Is.True, property);
        Assert.That(material.GetFloat(property), Is.EqualTo(expected).Within(1e-6f), property);
    }

    private static void AssertColorProperty(Material material, string property, Color expected)
    {
        Assert.That(material.HasProperty(property), Is.True, property);
        Color actual = material.GetColor(property);
        Assert.That(actual.r, Is.EqualTo(expected.r).Within(1e-4f), $"{property}.r");
        Assert.That(actual.g, Is.EqualTo(expected.g).Within(1e-4f), $"{property}.g");
        Assert.That(actual.b, Is.EqualTo(expected.b).Within(1e-4f), $"{property}.b");
        Assert.That(actual.a, Is.EqualTo(expected.a).Within(1e-4f), $"{property}.a");
    }

    private static string[] EnabledDebugKeywords(Material material) => material.enabledKeywords
        .Select(keyword => keyword.name)
        .Where(name => name.StartsWith("_DEBUG_MODE_", StringComparison.Ordinal))
        .ToArray();

    private static bool IsFinite(Vector3 value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
