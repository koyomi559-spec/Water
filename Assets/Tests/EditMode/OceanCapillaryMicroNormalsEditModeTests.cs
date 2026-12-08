using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Water.Editor;
using Water.Ocean;

public sealed class OceanCapillaryMicroNormalsEditModeTests
{
    private const string ShaderPath = "Assets/Shader/FFTOcean.shader";
    private const string ComputePath = "Assets/Shader/OceanCapillaryBaker.compute";
    private const string ArrayName = "_OceanCapillaryArray";
    private const string ArrayParams = "_OceanCapillaryArrayParams";
    private const int Resolution = 128;
    private const int SliceCount = 32;

    [Test]
    public void BakeNowCreatesDeterministicAnimatedArrayWithIndependentLeanMips()
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            Assert.Ignore("This GPU test requires Direct3D11.");

        Assert.That(SystemInfo.supportsAsyncGPUReadback, Is.True);
        ComputeShader compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.That(compute, Is.Not.Null);
        Texture previousArray = Shader.GetGlobalTexture(ArrayName);
        Vector4 previousParams = Shader.GetGlobalVector(ArrayParams);
        Scene testScene = EditorSceneManager.NewPreviewScene();
        try
        {
            var root = new GameObject("CapillaryBakeTest");
            SceneManager.MoveGameObjectToScene(root, testScene);
            var baker = root.AddComponent<OceanCapillaryBaker>();
            using var settings = new SerializedObject(baker);
            settings.FindProperty("capillaryBakeCompute").objectReferenceValue = compute;
            settings.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(baker.BakeNow(), Is.True);
            Assert.That(baker.IsBaked, Is.True);
            RenderTexture first = baker.CapillaryArray;
            Assert.That(first.width, Is.EqualTo(Resolution));
            Assert.That(first.height, Is.EqualTo(Resolution));
            Assert.That(first.volumeDepth, Is.EqualTo(SliceCount));
            Assert.That(first.dimension, Is.EqualTo(TextureDimension.Tex2DArray));
            Assert.That(first.graphicsFormat, Is.EqualTo(GraphicsFormat.R16G16B16A16_SFloat));
            Assert.That(first.enableRandomWrite, Is.True);
            Assert.That(first.useMipMap, Is.True);
            Assert.That(first.autoGenerateMips, Is.False);
            Assert.That(first.mipmapCount, Is.EqualTo(8));
            Assert.That(first.filterMode, Is.EqualTo(FilterMode.Trilinear));
            Assert.That(first.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
            Assert.That(first.anisoLevel, Is.EqualTo(8));
            Assert.That(Shader.GetGlobalTexture(ArrayName), Is.SameAs(first));
            Assert.That(Shader.GetGlobalVector(ArrayParams), Is.EqualTo(new Vector4(1f, 1f / 1.05f, 1f / 1.8f, SliceCount)));

            ushort[] slice0 = ReadSlice(first, 0, 0);
            ushort[] slice16 = ReadSlice(first, 0, 16);
            bool slopeChanges = false;
            for (int i = 0; i < slice0.Length; i += 4)
                slopeChanges |= slice0[i] != slice16[i] || slice0[i + 1] != slice16[i + 1];
            Assert.That(slopeChanges, Is.True, "The half-period slice must contain different slopes.");

            AssertMoments(slice0, ReadSlice(first, 7, 0), 0);
            AssertMoments(slice16, ReadSlice(first, 7, 16), 16);

            Assert.That(baker.BakeNow(), Is.True);
            RenderTexture rebaked = baker.CapillaryArray;
            Assert.That(first == null || !first.IsCreated(), Is.True, "Rebake releases the previous array.");
            CollectionAssert.AreEqual(slice0, ReadSlice(rebaked, 0, 0));
            CollectionAssert.AreEqual(slice16, ReadSlice(rebaked, 0, 16));

            baker.ClearGlobals();
            AssertCleared(baker, rebaked);

            Assert.That(baker.BakeNow(), Is.True);
            RenderTexture beforeDisable = baker.CapillaryArray;
            baker.enabled = false;
            AssertCleared(baker, beforeDisable);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(testScene);
            Shader.SetGlobalTexture(ArrayName, previousArray);
            Shader.SetGlobalVector(ArrayParams, previousParams);
        }
    }

    [TestCase("_CapillaryNormalStrength", 0.22f)]
    [TestCase("_CapillaryTiling", 3.2f)]
    [TestCase("_CapillarySpeed", 0.45f)]
    [TestCase("_CapillaryDistance", 55f)]
    [TestCase("_CapillaryCatsPawStrength", 0.35f)]
    [TestCase("_CapillaryCatsPawScale", 24f)]
    [TestCase("_CapillaryTroughDamp", 0.55f)]
    [TestCase("_CapillaryFoamDamp", 0.85f)]
    [TestCase("_RefractionCapillaryScale", 0.15f)]
    [TestCase("_PlanarCapillaryScale", 0.4f)]
    public void OceanShaderKeepsCapillaryPropertyDefault(string property, float expected)
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        Assert.That(shader, Is.Not.Null);
        int index = shader.FindPropertyIndex(property);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), property);
        Assert.That(shader.GetPropertyDefaultFloatValue(index), Is.EqualTo(expected).Within(1e-6f), property);
    }

    [Test]
    public void OceanShaderKeepsTheExistingPragmaSet()
    {
        string path = Path.Combine(Application.dataPath, "Shader", "FFTOcean.shader");
        var pragmas = File.ReadLines(path).Select(line => line.Trim()).Where(line => line.StartsWith("#pragma "));
        CollectionAssert.AreEqual(new[]
        {
            "#pragma target 3.5",
            "#pragma vertex Vert",
            "#pragma fragment Frag",
            "#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN",
            "#pragma multi_compile_fragment _ _SHADOWS_SOFT",
            "#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF",
            "#pragma shader_feature_local_fragment _ _DEBUG_MODE_WORLDNORMAL _DEBUG_MODE_SLOPEVARIANCE _DEBUG_MODE_FOAMMASK"
                + " _DEBUG_MODE_SCATTERSPLIT _DEBUG_MODE_SPECULAR _DEBUG_MODE_REFRACTIONDEPTH _DEBUG_MODE_BANDLOD",
            "#pragma shader_feature_local_fragment _OCEAN_FOAM_DETAIL",
            "#pragma shader_feature_local_fragment _OCEAN_REFRACTION",
            "#pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION",
            "#pragma shader_feature_local_fragment _OCEAN_CLOUD_SHADOW"
        }, pragmas);
    }

    [TestCase("CapillaryNormal", 1)]
    [TestCase("CapillaryEnvelope", 2)]
    public void CapillaryDebugViewRoundTrips(string label, int subMode)
    {
        int selection = FFTOceanShaderGUI.FindDebugView(label);
        Assert.That(selection, Is.GreaterThanOrEqualTo(0));
        Assert.That(FFTOceanShaderGUI.GetDebugModeValues(selection), Is.EqualTo((1, subMode)));
        Assert.That(FFTOceanShaderGUI.GetDebugViewSelection(1, subMode), Is.EqualTo(selection));
    }

    private static ushort[] ReadSlice(RenderTexture texture, int mip, int slice)
    {
        int size = Resolution >> mip;
        var request = AsyncGPUReadback.Request(texture, mip, 0, size, 0, size, slice, 1);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False, $"GPU readback failed at mip {mip}, slice {slice}.");
        ushort[] channels = request.GetData<ushort>().ToArray();
        Assert.That(channels.Length, Is.EqualTo(size * size * 4));
        return channels;
    }

    private static void AssertMoments(ushort[] mip0, ushort[] mip7, int slice)
    {
        float momentSum = 0f;
        for (int i = 0; i < mip0.Length; i += 4)
        {
            float squaredSlope = SquaredSlope(mip0, i);
            float moment = Mathf.HalfToFloat(mip0[i + 2]);
            float crestMask = Mathf.HalfToFloat(mip0[i + 3]);
            if (!float.IsFinite(squaredSlope) || !float.IsFinite(moment) || !float.IsFinite(crestMask)
                || Mathf.Abs(moment - squaredSlope) > 1e-3f || crestMask < 0f || crestMask > 1f)
            {
                Assert.Fail($"Invalid slope second moment or crest mask in slice {slice} at texel {i / 4}.");
            }

            momentSum += moment;
        }

        float meanMoment = momentSum / (mip0.Length / 4);
        Assert.That(meanMoment, Is.GreaterThan(1e-4f), $"Slice {slice} has nonzero slopes.");
        float coarseMoment = Mathf.HalfToFloat(mip7[2]);
        Assert.That(coarseMoment, Is.EqualTo(meanMoment).Within(5e-4f), $"Slice {slice} keeps its mean moment.");
        Assert.That(coarseMoment - SquaredSlope(mip7, 0), Is.GreaterThan(1e-4f), $"Slice {slice} has positive LEAN variance.");
    }

    private static float SquaredSlope(ushort[] channels, int index)
    {
        float x = Mathf.HalfToFloat(channels[index]);
        float z = Mathf.HalfToFloat(channels[index + 1]);
        return x * x + z * z;
    }

    private static void AssertCleared(OceanCapillaryBaker baker, RenderTexture released)
    {
        Assert.That(baker.IsBaked, Is.False);
        Assert.That(baker.CapillaryArray, Is.Null);
        Assert.That(released == null || !released.IsCreated(), Is.True);
        Assert.That(Shader.GetGlobalVector(ArrayParams), Is.EqualTo(Vector4.zero));
        Assert.That(Shader.GetGlobalTexture(ArrayName), Is.Null);
    }
}
