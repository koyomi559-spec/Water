using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Water.Editor
{
    public sealed class FFTOceanShaderGUI : ShaderGUI
    {
        private const string ReceiveShadowsProperty = "_ReceiveShadows";
        private const string DebugModeProperty = "_DebugMode";
        private const string DebugSubModeProperty = "_DebugSubMode";
        private const int WorldNormalMode = 1;
        private const string UseFoamDetailProperty = "_UseFoamDetail";
        private const string FoamDetailTextureProperty = "_FoamDetailTex";
        private const string UseRefractionProperty = "_UseRefraction";
        private const string UsePlanarReflectionProperty = "_UsePlanarReflection";
        private const string PlanarReflectionTextureProperty = "_PlanarReflectionTex";
        private const string UseCloudShadowProperty = "_UseCloudShadow";
        private const string ReceiveShadowsOffKeyword = "_RECEIVE_SHADOWS_OFF";
        private const string FoamDetailKeyword = "_OCEAN_FOAM_DETAIL";
        private const string RefractionKeyword = "_OCEAN_REFRACTION";
        private const string PlanarReflectionKeyword = "_OCEAN_PLANAR_REFLECTION";
        private const string CloudShadowKeyword = "_OCEAN_CLOUD_SHADOW";

        private static readonly (string Title, string[] Properties)[] Groups =
        {
            ("Colors & Atmosphere", new[] { "_ScatterColor", "_CrestColor", "_FoamColor", "_HorizonColor", "_ZenithColor" }),
            ("Lighting & Scatter", new[] { "_CrestScatter", "_CrestScatterPower", "_CrestAbsorptionShift",
                "_ViewScatter", "_LightScatter", "_AmbientScatter",
                "_ScatterShadowFloor", "_ReflectionStrength", "_SkyProbeBlend", "_SunSpecular",
                "_SunAtmosphereGlow", "_SparkleStrength", "_SparkleRoughness", "_SunDiskAngularRadius",
                "_SpecularMultiScatter", "_SpecularMaxPeak", "_TroughAOStrength", "_TroughAODepth",
                "_WaveSelfShadowStrength", "_WaveSelfShadowSoftness", ReceiveShadowsProperty }),
            ("Roughness & Normals", new[] { "_Roughness", "_FoamRoughness", "_VarianceRoughnessStrength",
                "_SpecularAAVariance", "_SpecularAAThreshold", "_SpecularAnisotropy",
                "_NormalStrength", "_NormalVariation", "_CapillaryNormalStrength", "_CapillaryTiling",
                "_CapillarySpeed", "_CapillaryDistance", "_CapillaryCatsPawStrength", "_CapillaryCatsPawScale",
                "_CapillaryTroughDamp", "_CapillaryFoamDamp" }),
            ("Foam & Contact", new[] { "_FoamOpacity", "_ContactFoam", "_ContactWidth", "_FoamShadowFloor",
                "_FoamAmbientTint", "_FoamSunDesaturation", UseFoamDetailProperty,
                FoamDetailTextureProperty, "_FoamDetailTiling", "_FoamDetailStrength", "_FoamEdgeSoftness",
                "_FoamFlowSpeed", "_SubsurfaceFoamColor", "_FoamWindDirection", "_FoamCapThreshold",
                "_FoamChurnStrength", "_FoamLaceStrength", "_FoamSlopeWarp",
                "_FoamReliefStrength", "_FoamBacklightWarmth", "_FoamWetSpecular" }),
            ("Shallow Refraction & Caustics", new[] { UseRefractionProperty, "_RefractionStrength", "_RefractionDepthScale",
                "_RefractionCapillaryScale", "_RefractionAbsorption", "_ShallowScatterColor", "_ShallowScatterDepth",
                "_RefractionSunAbsorption", "_CausticsStrength", "_CausticsScale", "_CausticsSpeed",
                "_CausticsChromaticSplit", "_CausticsDepthFade", "_CausticsDistance" }),
            ("Distance & Horizon Fog", new[] { "_DetailDistance", "_FoamDistance", "_FogDistance" }),
            ("Future Hooks (Planar / Cloud / Rain)", new[] { UsePlanarReflectionProperty, PlanarReflectionTextureProperty,
                "_PlanarReflectionBlend", "_PlanarReflectionDistortion", "_PlanarReflectionRoughnessFade",
                "_PlanarReflectionEdgeFade", "_PlanarCapillaryScale", UseCloudShadowProperty, "_RainRippleStrength",
                "_RainRippleScale", "_RainRippleSpeed", "_RainRippleDistance", "_RainSplashStrength", "_RainPlanarScale" }),
            ("Screen-Space Reflections (SSR)", new[] { "_SSRStrength", "_SSRMaxDistance", "_SSRThickness",
                "_SSRMaxSteps", "_SSRMacroNormalScale", "_SSRFresnelBoost", "_SSRCapillaryScale",
                "_SSRRainScale", "_SSREdgeFade", "_SSRConeStretch", "_SSRBackfaceBounce" }),
            ("Dynamic Interaction (SWE)", new[] { "_DynamicWaveHeightStrength", "_DynamicWaveSlopeStrength",
                "_DynamicWaveFoamStrength" }),
            ("Debug & Diagnostics", new[] { DebugModeProperty })
        };
        private static readonly HashSet<string> GroupedProperties = new HashSet<string>(
            Groups.SelectMany(group => group.Properties));
        private static readonly bool[] GroupExpanded = { true, true, true, true, true, true, false, true, true, true };
        private static bool additionalExpanded = true;
        private static bool advancedExpanded;

        private static readonly (string Label, string Keyword)[] DebugModes =
        {
            ("None", null),
            ("WorldNormal", "_DEBUG_MODE_WORLDNORMAL"),
            ("SlopeVariance", "_DEBUG_MODE_SLOPEVARIANCE"),
            ("FoamMask", "_DEBUG_MODE_FOAMMASK"),
            ("ScatterSplit", "_DEBUG_MODE_SCATTERSPLIT"),
            ("Specular", "_DEBUG_MODE_SPECULAR"),
            ("RefractionDepth", "_DEBUG_MODE_REFRACTIONDEPTH"),
            ("BandLOD", "_DEBUG_MODE_BANDLOD")
        };
        private static readonly string[] DebugModeLabels = DebugModes.Select(mode => mode.Label).ToArray();

        private static readonly (string Label, int BaseMode, int SubMode)[] DebugSubModes =
        {
            ("CapillaryNormal", WorldNormalMode, 1),
            ("TroughAO", 4, 1),
            ("CloudShadow", 5, 1),
            ("PlanarReflection", 7, 1),
            ("Caustics", 6, 1),
            ("CoastalField", 7, 5),
            ("CapillaryEnvelope", WorldNormalMode, 2),
            ("RainRipples", WorldNormalMode, 3),
            ("LeanVsProjectedAA", 2, 1),
            ("SpecLobeSplit", 5, 2),
            ("CrestThinness", 4, 2),
            ("WaveSelfShadow", 4, 3),
            ("FoamThreeLayers", 3, 1),
            ("FoamMicroNormal", 3, 2),
            ("DualPassTrans", 6, 2),
            ("RefractGuardMask", 6, 3),
            ("CausticsRawSplat", 6, 4),
            ("AerialFogTrans", 7, 4),
            ("SSRHitAndMip", 7, 2),
            ("ReflectionSources", 7, 3),
            ("DynamicWaveSWE", 7, 6)
        };

        private static readonly string[] DebugViewLabels = DebugModeLabels
            .Concat(DebugSubModes.Select(view => view.Label))
            .ToArray();

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            var targets = materialEditor.targets;
            if (targets.OfType<Material>().Any(material =>
                    material.HasProperty(DebugModeProperty) && GetDebugMode(material.GetFloat(DebugModeProperty)) != 0))
            {
                EditorGUILayout.HelpBox("A Debug View is active. Select None to restore normal ocean shading.",
                    MessageType.Warning);
            }

            EditorGUI.BeginChangeCheck();
            for (int i = 0; i < Groups.Length; i++)
            {
                var group = Groups[i];
                GroupExpanded[i] = DrawFoldoutHeader(group.Title, GroupExpanded[i]);
                if (!GroupExpanded[i])
                {
                    continue;
                }

                using (new EditorGUI.IndentLevelScope())
                {
                    foreach (string propertyName in group.Properties)
                    {
                        MaterialProperty property = FindProperty(propertyName, properties, propertyIsMandatory: false);
                        if (property != null)
                        {
                            if (propertyName == DebugModeProperty)
                            {
                                DrawDebugView(materialEditor, property,
                                    FindProperty(DebugSubModeProperty, properties, propertyIsMandatory: false));
                            }
                            else
                            {
                                DrawProperty(materialEditor, property);
                            }
                        }
                    }
                }
            }

            var additionalProperties = properties.Where(property => !GroupedProperties.Contains(property.name)
                && (property.flags & MaterialProperty.PropFlags.HideInInspector) == 0);
            if (additionalProperties.Any())
            {
                additionalExpanded = DrawFoldoutHeader("Additional Properties", additionalExpanded);
                if (additionalExpanded)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        foreach (MaterialProperty property in additionalProperties)
                        {
                            DrawProperty(materialEditor, property);
                        }
                    }
                }
            }

            advancedExpanded = DrawFoldoutHeader("Advanced", advancedExpanded);
            if (advancedExpanded)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    materialEditor.RenderQueueField();
                }
            }

            if (EditorGUI.EndChangeCheck())
            {
                foreach (Object target in targets)
                {
                    if (target is Material material)
                    {
                        SyncKeywords(material);
                    }
                }
            }
        }

        public override void ValidateMaterial(Material material)
        {
            SyncKeywords(material);
        }

        public static void SyncKeywords(Material material)
        {
            if (material == null || material.shader == null)
            {
                return;
            }

            LocalKeywordSpace keywordSpace = material.shader.keywordSpace;
            bool shadowsOff = material.HasProperty(ReceiveShadowsProperty)
                && material.GetFloat(ReceiveShadowsProperty) < 0.5f;
            SetKeyword(material, keywordSpace, ReceiveShadowsOffKeyword, shadowsOff);

            bool useFoamDetail = material.HasProperty(UseFoamDetailProperty)
                && material.GetFloat(UseFoamDetailProperty) >= 0.5f;
            SetKeyword(material, keywordSpace, FoamDetailKeyword, useFoamDetail);

            bool useRefraction = material.HasProperty(UseRefractionProperty)
                && material.GetFloat(UseRefractionProperty) >= 0.5f;
            SetKeyword(material, keywordSpace, RefractionKeyword, useRefraction);

            bool usePlanarReflection = material.HasProperty(UsePlanarReflectionProperty)
                && material.GetFloat(UsePlanarReflectionProperty) >= 0.5f;
            SetKeyword(material, keywordSpace, PlanarReflectionKeyword, usePlanarReflection);

            bool useCloudShadow = material.HasProperty(UseCloudShadowProperty)
                && material.GetFloat(UseCloudShadowProperty) >= 0.5f;
            SetKeyword(material, keywordSpace, CloudShadowKeyword, useCloudShadow);

            int debugMode = material.HasProperty(DebugModeProperty) ? GetDebugMode(material.GetFloat(DebugModeProperty)) : 0;
            for (int i = 1; i < DebugModes.Length; i++)
            {
                SetKeyword(material, keywordSpace, DebugModes[i].Keyword, i == debugMode);
            }

            if (debugMode == 0 && material.HasProperty(DebugModeProperty) && material.HasProperty(DebugSubModeProperty)
                && material.GetFloat(DebugSubModeProperty) != 0f)
            {
                material.SetFloat(DebugSubModeProperty, 0f);
            }
        }

        private static bool DrawFoldoutHeader(string title, bool expanded)
        {
            bool changed = GUI.changed;
            expanded = EditorGUILayout.BeginFoldoutHeaderGroup(expanded, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            GUI.changed = changed;
            return expanded;
        }

        private static void DrawDebugView(MaterialEditor editor, MaterialProperty modeProperty,
            MaterialProperty subModeProperty)
        {
            int mode = GetDebugMode(modeProperty.floatValue);
            bool supportsSubMode = subModeProperty != null;
            int selection = supportsSubMode ? GetDebugViewSelection(mode, subModeProperty.floatValue) : mode;
            bool subModeIsMixed = supportsSubMode && subModeProperty.hasMixedValue
                && System.Array.Exists(DebugSubModes, view => view.BaseMode == mode);

            Rect position = EditorGUILayout.GetControlRect();
            MaterialEditor.BeginProperty(position, modeProperty);
            bool wasMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = modeProperty.hasMixedValue || subModeIsMixed;
            EditorGUI.BeginChangeCheck();
            selection = EditorGUI.Popup(position, modeProperty.displayName, selection,
                supportsSubMode ? DebugViewLabels : DebugModeLabels);
            if (EditorGUI.EndChangeCheck())
            {
                editor.RegisterPropertyChangeUndo(modeProperty.displayName);
                var (baseMode, subMode) = GetDebugModeValues(selection);
                modeProperty.floatValue = baseMode;
                if (supportsSubMode)
                {
                    subModeProperty.floatValue = subMode;
                }
            }

            EditorGUI.showMixedValue = wasMixed;
            MaterialEditor.EndProperty();
        }

        private static void DrawProperty(MaterialEditor editor, MaterialProperty property)
        {
            if (property.name == FoamDetailTextureProperty || property.name == PlanarReflectionTextureProperty)
            {
                editor.TexturePropertySingleLine(new GUIContent(property.displayName), property);
                return;
            }

            if (property.name != ReceiveShadowsProperty
                && property.name != UseFoamDetailProperty && property.name != UseRefractionProperty
                && property.name != UsePlanarReflectionProperty && property.name != UseCloudShadowProperty)
            {
                editor.ShaderProperty(property, new GUIContent(property.displayName));
                return;
            }

            // Draw these values directly so SyncKeywords owns their local keyword state.
            Rect position = EditorGUILayout.GetControlRect();
            MaterialEditor.BeginProperty(position, property);
            bool wasMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = property.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            bool enabled = EditorGUI.Toggle(position, property.displayName, property.floatValue >= 0.5f);
            if (EditorGUI.EndChangeCheck())
            {
                property.floatValue = enabled ? 1f : 0f;
            }

            EditorGUI.showMixedValue = wasMixed;
            MaterialEditor.EndProperty();
        }

        internal static (int BaseMode, int SubMode) GetDebugModeValues(int selection)
        {
            if (selection < DebugModes.Length)
                return (selection, 0);

            var view = DebugSubModes[selection - DebugModes.Length];
            return (view.BaseMode, view.SubMode);
        }

        internal static int GetDebugViewSelection(int baseMode, float subModeValue)
        {
            int subMode = Mathf.RoundToInt(subModeValue);
            int index = System.Array.FindIndex(DebugSubModes,
                view => view.BaseMode == baseMode && view.SubMode == subMode);
            return index >= 0 ? DebugModes.Length + index : baseMode;
        }

        internal static int FindDebugView(string label)
        {
            return System.Array.IndexOf(DebugViewLabels, label);
        }

        private static int GetDebugMode(float value)
        {
            int mode = Mathf.RoundToInt(value);
            return mode >= 0 && mode < DebugModes.Length ? mode : 0;
        }

        private static void SetKeyword(Material material, LocalKeywordSpace keywordSpace, string name, bool enabled)
        {
            LocalKeyword keyword = keywordSpace.FindKeyword(name);
            if (keyword.isValid)
            {
                material.SetKeyword(in keyword, enabled);
            }
        }
    }
}
