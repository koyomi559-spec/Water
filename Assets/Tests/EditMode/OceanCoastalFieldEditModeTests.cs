using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Water.Editor;
using Water.Ocean;

public sealed class OceanCoastalFieldEditModeTests
{
    private const string Field = "_OceanCoastalFieldTex";
    private const string FieldBounds = "_OceanCoastalFieldBounds";
    private const string FieldParams = "_OceanCoastalFieldParams";
    private const string WaveParams = "_OceanCoastalWaveParams";
    private const string Zone = "_OceanShoreDampZone";
    private const string ZoneParams = "_OceanShoreDampParams";

    private static readonly Vector2 Center = new Vector2(32f, 42f);
    private readonly List<Mesh> meshes = new List<Mesh>();
    private Scene scene;

    [Test]
    public void BakeNowProducesSignedDepthAndInwardShoreNormalAndReleasesField()
    {
        if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            Assert.Ignore("This test requires compute shaders and GPU readback.");

        Material meshMaterial = null;
        Texture previousField = Shader.GetGlobalTexture(Field);
        Vector4 previousBounds = Shader.GetGlobalVector(FieldBounds);
        Vector4 previousParams = Shader.GetGlobalVector(FieldParams);
        Vector4 previousWave = Shader.GetGlobalVector(WaveParams);
        Vector4 previousZone = Shader.GetGlobalVector(Zone);
        Vector4 previousZoneParams = Shader.GetGlobalVector(ZoneParams);
        try
        {
            scene = EditorSceneManager.NewPreviewScene();
            GameObject root = CreateObject("CoastalBakeTest");
            Shader heightShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shader/OceanCoastalHeightBake.shader");
            ComputeShader compute = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/OceanCoastalFieldJFA.compute");
            Assert.That(heightShader, Is.Not.Null);
            Assert.That(compute, Is.Not.Null);
            meshMaterial = new Material(heightShader);
            // Draw the reef first so depth testing must keep it above the later seabed.
            CreateQuad(root.transform, "Reef", -6f, 6f, 4f, 10f, 1f, 1f, meshMaterial);
            CreateQuad(root.transform, "Seabed", -12f, 12f, -12f, 12f, -4f, -1f, meshMaterial);

            var baker = root.AddComponent<OceanCoastalFieldBaker>();
            using var settings = new SerializedObject(baker);
            settings.FindProperty("targetRoot").objectReferenceValue = root.transform;
            settings.FindProperty("heightBakeShader").objectReferenceValue = heightShader;
            settings.FindProperty("coastalFieldCompute").objectReferenceValue = compute;
            settings.ApplyModifiedPropertiesWithoutUndo();

            Vector4 zone = new Vector4(46f, -15f, 16f, 34f);
            Vector4 zoneParams = new Vector4(0.22f, 0.35f, 1f, 0f);
            Shader.SetGlobalVector(Zone, zone);
            Shader.SetGlobalVector(ZoneParams, zoneParams);

            Assert.That(baker.BakeNow(), Is.True);
            var field = Shader.GetGlobalTexture(Field) as RenderTexture;
            Assert.That(field, Is.Not.Null);
            Assert.That(field.IsCreated(), Is.True);
            Assert.That(field.width, Is.EqualTo(512));
            Assert.That(field.height, Is.EqualTo(512));
            Assert.That(field.graphicsFormat, Is.EqualTo(GraphicsFormat.R16G16B16A16_SFloat));
            Assert.That(Shader.GetGlobalVector(FieldParams), Is.EqualTo(new Vector4(1f, 18f, 1f, 1f)));
            Assert.That(Shader.GetGlobalVector(WaveParams), Is.EqualTo(new Vector4(14f, 3.8f, 0.55f, 6f)));
            Vector4 bounds = Shader.GetGlobalVector(FieldBounds);
            Assert.That(bounds, Is.EqualTo(new Vector4(-96f, -86f, 1f / 256f, 1f / 256f)));

            AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(field, 0, TextureFormat.RGBAFloat);
            readback.WaitForCompletion();
            Assert.That(readback.hasError, Is.False);
            var texels = readback.GetData<Color>();
            Color sea = texels[TexelIndex(Center + new Vector2(0f, 2f), bounds, field.width)];
            Color land = texels[TexelIndex(Center + new Vector2(0f, 6f), bounds, field.width)];
            Color deep = texels[TexelIndex(Center + new Vector2(-60f, 0f), bounds, field.width)];

            Assert.That(sea.r, Is.InRange(1.5f, 3f));
            Assert.That(sea.g, Is.Positive);
            Assert.That(land.r, Is.EqualTo(-1f).Within(0.01f));
            Assert.That(land.g, Is.Negative);
            Assert.That(deep.r, Is.EqualTo(18f).Within(0.01f));
            var inward = new Vector2(sea.b, sea.a);
            Assert.That(inward.magnitude, Is.EqualTo(1f).Within(0.01f));
            Assert.That(Vector2.Dot(inward, Vector2.up), Is.GreaterThan(0.95f));

            settings.Update();
            settings.FindProperty("enableCoastalField").boolValue = false;
            settings.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(baker.BakeNow(), Is.False);
            AssertCleared(field);
            Assert.That(Shader.GetGlobalVector(Zone), Is.EqualTo(zone));
            Assert.That(Shader.GetGlobalVector(ZoneParams), Is.EqualTo(zoneParams));

            settings.Update();
            settings.FindProperty("enableCoastalField").boolValue = true;
            settings.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(baker.BakeNow(), Is.True);
            var rebaked = (RenderTexture)Shader.GetGlobalTexture(Field);
            baker.enabled = false;
            AssertCleared(rebaked);
        }
        finally
        {
            if (scene.IsValid())
                EditorSceneManager.ClosePreviewScene(scene);
            foreach (Mesh mesh in meshes)
                Object.DestroyImmediate(mesh);
            meshes.Clear();
            if (meshMaterial != null)
                Object.DestroyImmediate(meshMaterial);

            Shader.SetGlobalTexture(Field, previousField == null ? Texture2D.blackTexture : previousField);
            Shader.SetGlobalVector(FieldBounds, previousBounds);
            Shader.SetGlobalVector(FieldParams, previousParams);
            Shader.SetGlobalVector(WaveParams, previousWave);
            Shader.SetGlobalVector(Zone, previousZone);
            Shader.SetGlobalVector(ZoneParams, previousZoneParams);
        }
    }

    [Test]
    public void CoastalDebugRoundTripsWithoutNewVariantsOrSampler()
    {
        int selection = FFTOceanShaderGUI.FindDebugView("CoastalField");
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((7, 5)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(7, 5f), Is.EqualTo(selection));

        string ocean = ReadShader("FFTOcean.shader");
        var keywordGroups = Regex.Matches(ocean,
            @"(?m)^\s*#pragma\s+(?:multi_compile|shader_feature)\w*[^\S\r\n]+([^\r\n]+)");
        int variants = 1;
        foreach (Match group in keywordGroups)
        {
            int options = Regex.Matches(group.Groups[1].Value, @"\S+").Count;
            variants *= Mathf.Max(2, options);
        }

        Assert.That(variants, Is.EqualTo(2048));
        Assert.That(Regex.Matches(ocean, @"if\s*\(_OceanCoastalFieldParams\.x\s*>\s*0\.5\)").Count, Is.EqualTo(2));
        Assert.That(Regex.Matches(ocean, @"EvaluateShoreDampFactor\(").Count, Is.EqualTo(3));
        string shared = ReadShader("FFTOceanCoastalField.hlsl");
        StringAssert.Contains("sampler_LinearClamp", shared);
        Assert.That(Regex.IsMatch(shared, @"\b(?:SAMPLER\w*\s*\(|SamplerState\b)"), Is.False);
    }

    [Test]
    public void DirectionSpectrumFallbackUsesWindRelativeAngle()
    {
        string compute = ReadShader("InitialSpectrum.compute");
        StringAssert.Contains("float cosine = cos(theta - direction);", compute);
        StringAssert.DoesNotContain("float cosine = cos(theta);", compute);
    }

    private static void AssertCleared(RenderTexture released)
    {
        Assert.That(released == null || !released.IsCreated(), Is.True);
        Assert.That(Shader.GetGlobalTexture(Field), Is.SameAs(Texture2D.blackTexture));
        Assert.That(Shader.GetGlobalVector(FieldBounds), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalVector(FieldParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalVector(WaveParams), Is.EqualTo(Vector4.zero));
    }

    private static int TexelIndex(Vector2 worldXZ, Vector4 bounds, int width)
    {
        int x = Mathf.FloorToInt((worldXZ.x - bounds.x) * bounds.z * width);
        int z = Mathf.FloorToInt((worldXZ.y - bounds.y) * bounds.w * width);
        return x + z * width;
    }

    private static string ReadShader(string name) =>
        File.ReadAllText(Path.Combine(Application.dataPath, "Shader", name));

    private GameObject CreateObject(string name)
    {
        var result = new GameObject(name);
        SceneManager.MoveGameObjectToScene(result, scene);
        return result;
    }

    private void CreateQuad(Transform root, string name, float minX, float maxX, float minZ, float maxZ,
        float low, float high, Material material)
    {
        GameObject quad = CreateObject(name);
        quad.transform.SetParent(root, false);
        quad.transform.localPosition = new Vector3(Center.x, 0f, Center.y);
        var mesh = new Mesh
        {
            name = name,
            vertices = new[]
            {
                new Vector3(minX, low, minZ), new Vector3(maxX, low, minZ),
                new Vector3(minX, high, maxZ), new Vector3(maxX, high, maxZ)
            },
            triangles = new[] { 0, 2, 1, 1, 2, 3 }
        };
        meshes.Add(mesh);
        mesh.RecalculateBounds();
        quad.AddComponent<MeshFilter>().sharedMesh = mesh;
        quad.AddComponent<MeshRenderer>().sharedMaterial = material;
    }
}
