using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Water.Ocean;
using Object = UnityEngine.Object;

public sealed class OceanTemporalAntialiasingEditModeTests
{
    // The test assembly has no direct reference to the URP runtime assembly.
    private static readonly Type FeatureType = typeof(FFTOceanSurface).Assembly
        .GetType("Water.Ocean.OceanMotionVectorsRendererFeature", throwOnError: true);
    private static readonly Type CameraDataType = FeatureType.BaseType.Assembly
        .GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData", throwOnError: true);
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly List<Object> createdObjects = new List<Object>();

    [TearDown]
    public void DestroyTemporaryObjects()
    {
        for (int i = createdObjects.Count - 1; i >= 0; i--)
        {
            if (createdObjects[i] != null)
                Object.DestroyImmediate(createdObjects[i]);
        }
        createdObjects.Clear();
    }

    [Test]
    public void CoastalShader_ProvidesMotionVectorsWithinVariantBudget()
    {
        Material coastal = CreateCheckedMaterial("Water/Coastal Surface");
        Assert.That(coastal.passCount, Is.EqualTo(5));
        Assert.That(coastal.FindPass("MotionVectors"), Is.EqualTo(4));

        string source = ReadShaderSource("OceanCoastalSurface.shader");
        AssertVariantBudget(source, 16);
        Assert.That(source, Does.Contain("\"LightMode\" = \"MotionVectors\""));
    }

    [Test]
    public void OceanMotionShader_UsesOnePassOneVariantAndSharedDisplacementSampler()
    {
        Material ocean = CreateCheckedMaterial("Hidden/Water/Ocean Motion Vectors");
        Assert.That(ocean.passCount, Is.EqualTo(1));
        Assert.That(ocean.FindPass("OceanMotionVectors"), Is.Zero);

        string source = ReadShaderSource("OceanMotionVectors.shader");
        AssertVariantBudget(source, 1);
        Assert.That(Regex.Matches(source, @"\bSAMPLER\s*\(").Count, Is.LessThanOrEqualTo(1));
        Assert.That(source, Does.Contain("_NonJitteredViewProjMatrix"));
        Assert.That(source, Does.Contain("_PrevViewProjMatrix"));
        Assert.That(source, Does.Contain("ZTest LEqual"));
        Assert.That(source, Does.Contain("ZWrite Off"));
    }

    [Test]
    public void MotionVectorFeature_CreatesReusesAndDisposesHiddenMaterial()
    {
        ScriptableObject feature = Track(ScriptableObject.CreateInstance(FeatureType));
        var disposable = (IDisposable)feature;
        try
        {
            Assert.That(FeatureType.GetField("MotionVectorColorField", BindingFlags.Static | BindingFlags.NonPublic)
                .GetValue(null), Is.Not.Null);
            Assert.That(FeatureType.GetField("passEvent", PrivateInstance).GetValue(feature).ToString(),
                Is.EqualTo("AfterRenderingTransparents"));

            MethodInfo create = FeatureType.GetMethod("Create");
            FieldInfo materialField = FeatureType.GetField("motionVectorMaterial", PrivateInstance);
            create.Invoke(feature, null);

            var material = Track((Material)materialField.GetValue(feature));
            Assert.That(material, Is.Not.Null);
            Assert.That(material.hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
            Assert.That(material.shader.name, Is.EqualTo("Hidden/Water/Ocean Motion Vectors"));

            create.Invoke(feature, null);
            Assert.That(materialField.GetValue(feature), Is.SameAs(material));
            disposable.Dispose();
            Assert.That(materialField.GetValue(feature), Is.Null);
            Assert.That(material == null, Is.True);
        }
        finally
        {
            disposable.Dispose();
        }
    }

    [Test]
    public void ActiveSurfaces_RegistersOnceAndRemovesOnDisable()
    {
        GameObject owner = Track(new GameObject("S01 EditMode FFT Ocean"));
        owner.SetActive(false);
        var surface = owner.AddComponent<FFTOceanSurface>();
        Assert.That(FFTOceanSurface.ActiveSurfaces.Contains(surface), Is.False);

        owner.SetActive(true);
        Assert.That(FFTOceanSurface.ActiveSurfaces.Count(active => active == surface), Is.EqualTo(1));
        Assert.That(surface.CachedMeshRenderer, Is.SameAs(owner.GetComponent<MeshRenderer>()));

        surface.enabled = false;
        Assert.That(FFTOceanSurface.ActiveSurfaces.Contains(surface), Is.False);
        surface.enabled = true;
        Assert.That(FFTOceanSurface.ActiveSurfaces.Count(active => active == surface), Is.EqualTo(1));

        owner.SetActive(false);
        Assert.That(FFTOceanSurface.ActiveSurfaces.Contains(surface), Is.False);
    }

    [Test]
    public void TemporalProbe_SkipsNullAndCamerasBeforeTaaIsConfigured()
    {
        Assert.That(OceanLookdevProbe.ResetTemporalHistory(null), Is.False);
        Assert.That(OceanLookdevProbe.ConvergeTemporalAA(null), Is.Zero);

        Camera camera = CreateDisabledCamera();
        Assert.That(OceanLookdevProbe.ResetTemporalHistory(camera), Is.False);
        Assert.That(OceanLookdevProbe.ConvergeTemporalAA(camera), Is.Zero);

        Component cameraData = camera.gameObject.AddComponent(CameraDataType);
        PropertyInfo resetHistory = CameraDataType.GetProperty("resetHistory");
        bool originalReset = (bool)resetHistory.GetValue(cameraData);
        Assert.That(OceanLookdevProbe.ConvergeTemporalAA(camera), Is.Zero);
        Assert.That(resetHistory.GetValue(cameraData), Is.EqualTo(originalReset));
    }

    [Test]
    public void ResetTemporalHistory_RequestsResetForTaaCamera()
    {
        Camera camera = CreateDisabledCamera();
        Component cameraData = camera.gameObject.AddComponent(CameraDataType);
        PropertyInfo antialiasing = CameraDataType.GetProperty("antialiasing");
        antialiasing.SetValue(cameraData, Enum.Parse(antialiasing.PropertyType, "TemporalAntiAliasing"));
        PropertyInfo resetHistory = CameraDataType.GetProperty("resetHistory");
        Assert.That(resetHistory.GetValue(cameraData), Is.False);

        Assert.That(OceanLookdevProbe.ResetTemporalHistory(camera), Is.True);
        Assert.That(resetHistory.GetValue(cameraData), Is.True);
    }

    private Camera CreateDisabledCamera()
    {
        GameObject owner = Track(new GameObject("S01 EditMode Camera"));
        owner.SetActive(false);
        Camera camera = owner.AddComponent<Camera>();
        camera.enabled = false;
        owner.SetActive(true);
        return camera;
    }

    private Material CreateCheckedMaterial(string shaderName)
    {
        Shader shader = Shader.Find(shaderName);
        Assert.That(shader, Is.Not.Null, shaderName);
        Assert.That(shader.isSupported, Is.True, shaderName);
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
        return Track(new Material(shader));
    }

    private static string ReadShaderSource(string fileName)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Application.dataPath, "Shader", fileName));
        Assert.That(bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), Is.False, fileName);
        string source = new UTF8Encoding(false, true).GetString(bytes);
        return Regex.Replace(source, @"/\*[\s\S]*?\*/|//[^\r\n]*", string.Empty);
    }

    private static void AssertVariantBudget(string source, int budget)
    {
        MatchCollection programs = Regex.Matches(source, @"\bHLSLPROGRAM\b[\s\S]*?\bENDHLSL\b");
        Assert.That(programs.Count, Is.GreaterThan(0));
        foreach (Match program in programs)
        {
            int variants = 1;
            foreach (Match group in Regex.Matches(program.Value,
                @"^[ \t]*#pragma[ \t]+((?:shader_feature|multi_compile)\w*)(?:[ \t]+([^\r\n]+))?",
                RegexOptions.Multiline))
            {
                string kind = group.Groups[1].Value;
                string keywords = group.Groups[2].Value.Trim();
                int count = keywords.Length == 0 ? 1 : Regex.Split(keywords, @"\s+").Length;
                if (kind == "multi_compile_instancing" || (count == 1 && kind.StartsWith("shader_feature", StringComparison.Ordinal)))
                    count = 2;
                variants = checked(variants * count);
            }

            Assert.That(variants, Is.LessThanOrEqualTo(budget), program.Value);
        }
    }

    private T Track<T>(T item) where T : Object
    {
        createdObjects.Add(item);
        return item;
    }
}
