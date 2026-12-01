using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Water.Editor;

public sealed class OceanShaderGuiAndKeywordEditModeTests
{
    private const string ReceiveShadowsOffKeyword = "_RECEIVE_SHADOWS_OFF";
    private const string FoamDetailKeyword = "_OCEAN_FOAM_DETAIL";
    private const string RefractionKeyword = "_OCEAN_REFRACTION";
    private const string PlanarReflectionKeyword = "_OCEAN_PLANAR_REFLECTION";
    private const string CloudShadowKeyword = "_OCEAN_CLOUD_SHADOW";
    private static readonly string[] DebugKeywords =
    {
        "_DEBUG_MODE_WORLDNORMAL",
        "_DEBUG_MODE_SLOPEVARIANCE",
        "_DEBUG_MODE_FOAMMASK",
        "_DEBUG_MODE_SCATTERSPLIT",
        "_DEBUG_MODE_SPECULAR",
        "_DEBUG_MODE_REFRACTIONDEPTH",
        "_DEBUG_MODE_BANDLOD"
    };

    [Test]
    public void FFTOceanShader_ExistsAndPreservesCoreProperties()
    {
        string[] propertyNames =
        {
            "_ScatterColor", "_CrestColor", "_FoamColor", "_HorizonColor", "_ZenithColor",
            "_CrestScatter", "_ViewScatter", "_LightScatter", "_AmbientScatter", "_ReflectionStrength", "_SunSpecular",
            "_Roughness", "_FoamRoughness", "_VarianceRoughnessStrength", "_NormalStrength", "_NormalVariation",
            "_FoamOpacity", "_ContactFoam", "_ContactWidth", "_DetailDistance", "_FoamDistance", "_FogDistance",
            "_ReceiveShadows", "_DebugMode", "_UseFoamDetail", "_FoamDetailTex", "_FoamDetailTiling",
            "_FoamDetailStrength", "_FoamEdgeSoftness", "_FoamFlowSpeed",
            "_UseRefraction", "_RefractionStrength", "_RefractionDepthScale", "_RefractionAbsorption"
        };

        var material = new Material(FindOceanShader());
        try
        {
            foreach (string propertyName in propertyNames)
            {
                Assert.That(material.HasProperty(propertyName), Is.True, propertyName);
            }

            Assert.That(material.GetFloat("_ReceiveShadows"), Is.EqualTo(1f));
            Assert.That(material.GetFloat("_VarianceRoughnessStrength"), Is.EqualTo(1f));
            Assert.That(material.GetFloat("_DebugMode"), Is.Zero);
            Assert.That(material.GetFloat("_UseFoamDetail"), Is.Zero);
            Assert.That(material.GetFloat("_UseRefraction"), Is.Zero);
            Assert.That(material.GetFloat("_RefractionStrength"), Is.EqualTo(0.035f).Within(1e-6f));
            Assert.That(material.GetFloat("_RefractionDepthScale"), Is.EqualTo(4.5f));

            Color absorption = material.GetColor("_RefractionAbsorption");
            Assert.That(absorption.r, Is.EqualTo(0.42f).Within(1e-6f));
            Assert.That(absorption.g, Is.EqualTo(0.16f).Within(1e-6f));
            Assert.That(absorption.b, Is.EqualTo(0.08f).Within(1e-6f));
            Assert.That(absorption.a, Is.EqualTo(1f));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase("_ScatterShadowFloor", 0.23f)]
    [TestCase("_SkyProbeBlend", 0.32f)]
    [TestCase("_FoamShadowFloor", 0.27f)]
    [TestCase("_FoamAmbientTint", 0.45f)]
    [TestCase("_FoamSunDesaturation", 0.35f)]
    [TestCase("_UsePlanarReflection", 0f)]
    [TestCase("_PlanarReflectionBlend", 1f)]
    [TestCase("_PlanarReflectionDistortion", 0.04f)]
    [TestCase("_UseCloudShadow", 0f)]
    [TestCase("_RainRippleStrength", 0f)]
    public void FFTOceanShader_FutureHookScalarPropertiesHaveExpectedDefaults(string propertyName, float value)
    {
        var material = new Material(FindOceanShader());
        try
        {
            Assert.That(material.HasProperty(propertyName), Is.True);
            Assert.That(material.GetFloat(propertyName), Is.EqualTo(value).Within(1e-6f));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase("_CapillaryNormalStrength", 0.22f)]
    [TestCase("_CapillaryTiling", 3.2f)]
    [TestCase("_CapillarySpeed", 0.45f)]
    [TestCase("_CapillaryDistance", 55f)]
    [TestCase("_TroughAOStrength", 0.38f)]
    [TestCase("_TroughAODepth", 2.6f)]
    [TestCase("_DebugSubMode", 0f)]
    public void FFTOceanShader_B001ScalarPropertiesHaveExpectedDefaults(string propertyName, float value)
    {
        var material = new Material(FindOceanShader());
        try
        {
            Assert.That(material.HasProperty(propertyName), Is.True);
            Assert.That(material.GetFloat(propertyName), Is.EqualTo(value).Within(1e-6f));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [Test]
    public void FFTOceanShader_PlanarReflectionTextureDefaultsToBlack()
    {
        Shader shader = FindOceanShader();
        int index = shader.FindPropertyIndex("_PlanarReflectionTex");
        Assert.That(index, Is.GreaterThanOrEqualTo(0));
        Assert.That(shader.GetPropertyType(index), Is.EqualTo(ShaderPropertyType.Texture));
        Assert.That(shader.GetPropertyTextureDefaultName(index), Is.EqualTo("black"));
    }

    [Test]
    public void FFTOceanShader_KeywordSpace_ContainsReceiveShadowsAndAllDebugModes()
    {
        LocalKeywordSpace keywordSpace = FindOceanShader().keywordSpace;
        AssertLocalKeyword(keywordSpace, ReceiveShadowsOffKeyword);
        Assert.That(keywordSpace.keywords.Where(keyword => keyword.name.StartsWith("_DEBUG_MODE_",
                System.StringComparison.Ordinal)).Select(keyword => keyword.name),
            Is.EquivalentTo(DebugKeywords));
        foreach (string name in DebugKeywords)
        {
            AssertLocalKeyword(keywordSpace, name);
        }
    }

    [TestCase(0f, 0f)]
    [TestCase(0f, 1f)]
    [TestCase(1f, 0f)]
    [TestCase(1f, 1f)]
    public void FFTOceanShaderGUI_ValidateMaterial_SyncsReceiveShadowsAndExclusiveDebugKeywords(float receiveShadows,
        float debugSubMode)
    {
        var shader = FindOceanShader();
        var material = new Material(shader);
        try
        {
            var gui = new FFTOceanShaderGUI();
            LocalKeywordSpace keywordSpace = shader.keywordSpace;
            LocalKeyword shadowsOff = AssertLocalKeyword(keywordSpace, ReceiveShadowsOffKeyword);
            var debugKeywords = new LocalKeyword[DebugKeywords.Length];
            bool expectShadowsOff = receiveShadows == 0f;
            material.SetKeyword(in shadowsOff, !expectShadowsOff);
            material.SetFloat("_ReceiveShadows", receiveShadows);
            for (int i = 0; i < debugKeywords.Length; i++)
            {
                debugKeywords[i] = AssertLocalKeyword(keywordSpace, DebugKeywords[i]);
                material.SetKeyword(in debugKeywords[i], true);
            }

            // Start with conflicting debug keywords and end at None to check both cleanup paths.
            for (int mode = debugKeywords.Length; mode >= 0; mode--)
            {
                material.SetFloat("_DebugMode", mode);
                material.SetFloat("_DebugSubMode", debugSubMode);
                gui.ValidateMaterial(material);

                Assert.That(material.GetFloat("_DebugMode"), Is.EqualTo((float)mode));
                Assert.That(material.GetFloat("_DebugSubMode"), Is.EqualTo(mode == 0 ? 0f : debugSubMode));
                Assert.That(material.IsKeywordEnabled(in shadowsOff), Is.EqualTo(expectShadowsOff));
                for (int i = 0; i < debugKeywords.Length; i++)
                {
                    Assert.That(material.IsKeywordEnabled(in debugKeywords[i]), Is.EqualTo(mode == i + 1),
                        $"Debug mode {mode}, keyword {DebugKeywords[i]}");
                }
            }
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FFTOceanShaderGUI_CloudShadowReusesOnlySpecularKeyword(bool validateMaterial)
    {
        Shader shader = FindOceanShader();
        var material = new Material(shader);
        try
        {
            LocalKeyword stale = shader.keywordSpace.FindKeyword("_DEBUG_MODE_SCATTERSPLIT");
            material.SetKeyword(in stale, true);
            material.SetFloat("_DebugMode", 5f);
            material.SetFloat("_DebugSubMode", 1f);

            if (validateMaterial)
                new FFTOceanShaderGUI().ValidateMaterial(material);
            else
                FFTOceanShaderGUI.SyncKeywords(material);

            Assert.That(material.GetFloat("_DebugMode"), Is.EqualTo(5f));
            Assert.That(material.GetFloat("_DebugSubMode"), Is.EqualTo(1f));
            Assert.That(material.enabledKeywords.Where(keyword => keyword.name.StartsWith("_DEBUG_MODE_",
                    System.StringComparison.Ordinal)).Select(keyword => keyword.name),
                Is.EquivalentTo(new[] { "_DEBUG_MODE_SPECULAR" }));
            Assert.That(shader.keywordSpace.keywords.Where(keyword => keyword.name.StartsWith("_DEBUG_MODE_",
                    System.StringComparison.Ordinal)).Select(keyword => keyword.name),
                Is.EquivalentTo(DebugKeywords));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase(0f, false)]
    [TestCase(0.49f, false)]
    [TestCase(0.5f, true)]
    [TestCase(1f, true)]
    public void FFTOceanShaderGUI_SyncKeywords_SyncsLocalFoamDetailKeyword(float value, bool enabled)
    {
        Shader shader = FindOceanShader();
        LocalKeyword keyword = AssertLocalKeyword(shader.keywordSpace, FoamDetailKeyword);
        var material = new Material(shader);
        try
        {
            material.SetKeyword(in keyword, !enabled);
            material.SetFloat("_UseFoamDetail", value);
            FFTOceanShaderGUI.SyncKeywords(material);
            Assert.That(material.IsKeywordEnabled(in keyword), Is.EqualTo(enabled));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase(0f, false)]
    [TestCase(0.49f, false)]
    [TestCase(0.5f, true)]
    [TestCase(1f, true)]
    public void FFTOceanShaderGUI_SyncKeywords_SyncsLocalRefractionKeyword(float value, bool enabled)
    {
        Shader shader = FindOceanShader();
        LocalKeyword keyword = AssertLocalKeyword(shader.keywordSpace, RefractionKeyword);
        var material = new Material(shader);
        try
        {
            material.SetKeyword(in keyword, !enabled);
            material.SetFloat("_UseRefraction", value);
            FFTOceanShaderGUI.SyncKeywords(material);

            Assert.That(material.IsKeywordEnabled(in keyword), Is.EqualTo(enabled));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    [TestCase(0f, 1f, false, true)]
    [TestCase(0.49f, 0.5f, false, true)]
    [TestCase(0.5f, 0.49f, true, false)]
    [TestCase(1f, 0f, true, false)]
    public void FFTOceanShaderGUI_SyncKeywords_SyncsPlanarReflectionAndCloudShadowIndependently(
        float planarValue, float cloudValue, bool planarEnabled, bool cloudEnabled)
    {
        Shader shader = FindOceanShader();
        LocalKeyword planar = AssertLocalKeyword(shader.keywordSpace, PlanarReflectionKeyword);
        LocalKeyword cloud = AssertLocalKeyword(shader.keywordSpace, CloudShadowKeyword);
        var material = new Material(shader);
        try
        {
            material.SetKeyword(in planar, !planarEnabled);
            material.SetKeyword(in cloud, !cloudEnabled);
            material.SetFloat("_UsePlanarReflection", planarValue);
            material.SetFloat("_UseCloudShadow", cloudValue);
            FFTOceanShaderGUI.SyncKeywords(material);

            Assert.That(material.IsKeywordEnabled(in planar), Is.EqualTo(planarEnabled));
            Assert.That(material.IsKeywordEnabled(in cloud), Is.EqualTo(cloudEnabled));
        }
        finally
        {
            Object.DestroyImmediate(material);
        }
    }

    private static Shader FindOceanShader()
    {
        Shader shader = Shader.Find("Water/FFT Ocean");
        Assert.That(shader, Is.Not.Null);
        return shader;
    }

    private static LocalKeyword AssertLocalKeyword(LocalKeywordSpace keywordSpace, string name)
    {
        LocalKeyword keyword = keywordSpace.FindKeyword(name);
        Assert.That(keyword.isValid, Is.True, name);
        Assert.That(keyword.isOverridable, Is.False, name);
        return keyword;
    }
}
