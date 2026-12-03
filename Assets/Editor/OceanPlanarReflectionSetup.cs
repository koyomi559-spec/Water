using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Water.Ocean;

namespace Water.Editor
{
    public static class OceanPlanarReflectionSetup
    {
        private const string MenuPath = "Tools/Water/Setup Planar Reflection (B003)";
        private const string SourceRendererPath = "Assets/Settings/URP-HighFidelity-Renderer.asset";
        private const string ReflectionRendererPath = "Assets/Settings/URP-PlanarReflection-Renderer.asset";
        private const string PipelinePath = "Assets/Settings/URP-HighFidelity.asset";
        private const string OceanMaterialPath = "Assets/Materials/Ocean/Water_FFTOcean.mat";

        [MenuItem(MenuPath)]
        private static void Setup()
        {
            if (!CanSetup())
                return;

            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(scene.path))
            {
                Debug.LogError("Planar reflection setup requires a saved active scene.");
                return;
            }

            FFTOceanSurface surface = FindOceanSurface(scene);
            if (surface == null)
            {
                Debug.LogError("Planar reflection setup requires exactly one FFTOceanSurface in the active scene.");
                return;
            }

            var meshRenderer = surface.GetComponent<MeshRenderer>();
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
            var material = AssetDatabase.LoadAssetAtPath<Material>(OceanMaterialPath);
            int waterLayer = LayerMask.NameToLayer("Water");
            if (meshRenderer == null || pipeline == null || material == null
                || !material.HasProperty("_UsePlanarReflection") || waterLayer < 0)
            {
                Debug.LogError("Planar reflection setup requires the ocean MeshRenderer, High Fidelity URP asset, FFT ocean material, and Water layer.");
                return;
            }

            ScriptableRendererData reflectionRenderer = GetReflectionRenderer();
            if (reflectionRenderer == null)
            {
                Debug.LogError($"Could not load or create the planar reflection Renderer at {ReflectionRendererPath}.");
                return;
            }

            int rendererIndex = RegisterRenderer(pipeline, reflectionRenderer);
            ConfigureOcean(surface, meshRenderer, rendererIndex, waterLayer);
            Undo.RecordObject(material, "Enable Ocean Planar Reflection");
            material.SetFloat("_UsePlanarReflection", 1f);
            FFTOceanShaderGUI.SyncKeywords(material);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();

            if (!EditorSceneManager.SaveScene(scene))
            {
                Debug.LogError($"Could not save planar reflection setup to {scene.path}.");
                return;
            }

            Debug.Log($"Planar reflection configured in {scene.name} with URP Renderer index {rendererIndex}.", surface);
        }

        [MenuItem(MenuPath, true)]
        private static bool CanSetup()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode && PrefabStageUtility.GetCurrentPrefabStage() == null;
        }

        private static FFTOceanSurface FindOceanSurface(Scene scene)
        {
            FFTOceanSurface result = null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (FFTOceanSurface surface in root.GetComponentsInChildren<FFTOceanSurface>(true))
                {
                    if (result != null)
                        return null;

                    result = surface;
                }
            }

            return result;
        }

        private static ScriptableRendererData GetReflectionRenderer()
        {
            var renderer = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(ReflectionRendererPath);
            if (renderer == null)
            {
                if (!AssetDatabase.CopyAsset(SourceRendererPath, ReflectionRendererPath))
                    return null;

                renderer = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(ReflectionRendererPath);
                if (renderer == null)
                    return null;
            }

            using (var serialized = new SerializedObject(renderer))
            {
                serialized.FindProperty("m_RendererFeatures").ClearArray();
                serialized.FindProperty("m_RendererFeatureMap").ClearArray();
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(ReflectionRendererPath))
            {
                if (asset is ScriptableRendererFeature && AssetDatabase.IsSubAsset(asset))
                    Object.DestroyImmediate(asset, true);
            }

            renderer.SetDirty();
            EditorUtility.SetDirty(renderer);
            return renderer;
        }

        private static int RegisterRenderer(UniversalRenderPipelineAsset pipeline, ScriptableRendererData renderer)
        {
            using (var serialized = new SerializedObject(pipeline))
            {
                SerializedProperty rendererList = serialized.FindProperty("m_RendererDataList");
                for (int i = 0; i < rendererList.arraySize; i++)
                {
                    if (rendererList.GetArrayElementAtIndex(i).objectReferenceValue == renderer)
                        return i;
                }

                int rendererIndex = rendererList.arraySize;
                rendererList.InsertArrayElementAtIndex(rendererIndex);
                rendererList.GetArrayElementAtIndex(rendererIndex).objectReferenceValue = renderer;
                serialized.ApplyModifiedProperties();
                return rendererIndex;
            }
        }

        private static void ConfigureOcean(FFTOceanSurface surface, MeshRenderer meshRenderer, int rendererIndex, int waterLayer)
        {
            GameObject ocean = surface.gameObject;
            Undo.RecordObject(ocean, "Set Ocean Water Layer");
            ocean.layer = waterLayer;
            PrefabUtility.RecordPrefabInstancePropertyModifications(ocean);

            if (!ocean.TryGetComponent(out OceanPlanarReflection reflection))
                reflection = Undo.AddComponent<OceanPlanarReflection>(ocean);

            using (var serialized = new SerializedObject(reflection))
            {
                serialized.FindProperty("planeTransform").objectReferenceValue = surface.transform;
                serialized.FindProperty("rendererIndex").intValue = rendererIndex;
                serialized.FindProperty("resolutionScale").floatValue = 0.5f;
                serialized.FindProperty("maxResolution").intValue = 1280;
                serialized.FindProperty("clipPlaneOffset").floatValue = 0.07f;
                serialized.FindProperty("renderShadows").boolValue = false;
                serialized.FindProperty("allowHDR").boolValue = true;
                serialized.FindProperty("renderInSceneView").boolValue = true;
                serialized.FindProperty("reflectionMask").intValue = ~(1 << waterLayer);
                SerializedProperty excluded = serialized.FindProperty("excludedRenderers");
                excluded.arraySize = 1;
                excluded.GetArrayElementAtIndex(0).objectReferenceValue = meshRenderer;
                serialized.ApplyModifiedProperties();
            }

            EditorSceneManager.MarkSceneDirty(ocean.scene);
        }
    }
}
