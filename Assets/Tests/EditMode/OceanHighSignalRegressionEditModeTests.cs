using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Water.Ocean;
using Object = UnityEngine.Object;

namespace Water.Tests.EditMode
{
    /// <summary>
    /// High-signal graphic, lifecycle, physics, and live-asset regression suite (BL-R09 / §5.4).
    /// Covers real URP multi-pass offscreen rendering, dual-camera VRAM pruning,
    /// small-inertia rigidbody buoyancy stability, and live FFTOcean.unity + URP asset integrity.
    /// </summary>
    public sealed class OceanHighSignalRegressionEditModeTests
    {
        private const string MainScenePath = "Assets/Scenes/FFTOcean.unity";
        private const string RendererAssetPath = "Assets/Settings/URP-HighFidelity-Renderer.asset";
        private const string OceanMaterialPath = "Assets/Materials/Ocean/Water_FFTOcean.mat";

        private OceanShaderGlobalsScope globalsScope;

        [SetUp]
        public void SetUp()
        {
            globalsScope = new OceanShaderGlobalsScope(includeRenderSettings: true);
        }

        [TearDown]
        public void TearDown()
        {
            globalsScope?.Dispose();
            globalsScope = null;
        }

        [Test]
        public void UrpMultiPassOffscreenRender_SkyCloudsSeaMistOceanCoastal_ProducesFiniteRadianceWithoutNaN()
        {
            Assert.That(GraphicsSettings.currentRenderPipeline, Is.InstanceOf<UniversalRenderPipelineAsset>(),
                "Active render pipeline must be URP.");

            Scene mainScene = AcquireMainScene(out bool openedTemporarily);
            var rtDesc = new RenderTextureDescriptor(256, 144, RenderTextureFormat.ARGBHalf, 24)
            {
                sRGB = false,
                msaaSamples = 1
            };
            var rt = new RenderTexture(rtDesc) { name = "BL-R09 Offscreen URP Probe" };
            var readback = new Texture2D(256, 144, TextureFormat.RGBAHalf, mipChain: false, linear: true);
            var camGo = new GameObject("BL-R09 Offscreen Probe Camera");
            RenderTexture previousActive = RenderTexture.active;
            try
            {
                SceneManager.MoveGameObjectToScene(camGo, mainScene);
                rt.Create();
                var cam = camGo.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.fieldOfView = 50f;
                cam.nearClipPlane = 0.25f;
                cam.farClipPlane = 1000f;
                cam.targetTexture = rt;
                cam.scene = mainScene;
                // Positioned above water looking horizontally across ocean, coast, and sky.
                cam.transform.SetPositionAndRotation(new Vector3(0f, 8f, -32f), Quaternion.Euler(4f, 18f, 0f));

                var camData = cam.GetUniversalAdditionalCameraData();
                camData.requiresDepthOption = CameraOverrideOption.On;
                camData.requiresColorOption = CameraOverrideOption.On;
                camData.renderPostProcessing = false;

                cam.Render();

                RenderTexture.active = rt;
                readback.ReadPixels(new Rect(0, 0, 256, 144), 0, 0, recalculateMipMaps: false);
                readback.Apply(updateMipmaps: false, makeNoLongerReadable: false);

                Color[] pixels = readback.GetPixels();
                int nanCount = 0;
                int infCount = 0;
                float skySum = 0f;
                int skyCount = 0;
                float oceanSum = 0f;
                int oceanCount = 0;
                float minLum = float.PositiveInfinity;
                float maxLum = float.NegativeInfinity;

                for (int y = 0; y < 144; ++y)
                {
                    for (int x = 0; x < 256; ++x)
                    {
                        Color p = pixels[y * 256 + x];
                        if (float.IsNaN(p.r) || float.IsNaN(p.g) || float.IsNaN(p.b))
                        {
                            nanCount++;
                            continue;
                        }
                        if (float.IsInfinity(p.r) || float.IsInfinity(p.g) || float.IsInfinity(p.b))
                        {
                            infCount++;
                            continue;
                        }
                        float lum = 0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b;
                        minLum = Mathf.Min(minLum, lum);
                        maxLum = Mathf.Max(maxLum, lum);
                        if (y >= 110)
                        {
                            skySum += lum;
                            skyCount++;
                        }
                        else if (y < 40)
                        {
                            oceanSum += lum;
                            oceanCount++;
                        }
                    }
                }

                Assert.That(nanCount, Is.Zero, "Multi-pass URP render emitted NaN pixels.");
                Assert.That(infCount, Is.Zero, "Multi-pass URP render emitted Infinity pixels.");
                Assert.That(skySum / Math.Max(1, skyCount), Is.GreaterThan(0.005f), "Sky band rendered black.");
                Assert.That(oceanSum / Math.Max(1, oceanCount), Is.GreaterThan(0.0005f), "Ocean band rendered black.");
                Assert.That(maxLum - minLum, Is.GreaterThan(0.01f), "Rendered frame appears flat/blank.");
                Assert.That(maxLum, Is.LessThan(5000f), "HDR radiance exploded beyond physical range.");
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                RenderTexture.active = previousActive;
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(readback);
                if (rt != null)
                {
                    rt.Release();
                    Object.DestroyImmediate(rt);
                }
                if (openedTemporarily && mainScene.IsValid())
                    EditorSceneManager.CloseScene(mainScene, removeScene: true);
            }
        }

        [Test]
        public void DualCameraUrpRender_PrunesDestroyedCameraVramForSsrAndSeaMist()
        {
            var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererAssetPath);
            Assert.That(rendererData, Is.Not.Null, RendererAssetPath);

            OceanSSRRendererFeature ssrFeature = rendererData.rendererFeatures
                .OfType<OceanSSRRendererFeature>()
                .FirstOrDefault(f => f != null && f.isActive);
            OceanSeaMistRendererFeature mistFeature = rendererData.rendererFeatures
                .OfType<OceanSeaMistRendererFeature>()
                .FirstOrDefault(f => f != null && f.isActive);

            Assert.That(ssrFeature, Is.Not.Null, "Active OceanSSRRendererFeature not found in URP renderer.");
            Assert.That(mistFeature, Is.Not.Null, "Active OceanSeaMistRendererFeature not found in URP renderer.");

            var rtA = new RenderTexture(128, 72, 24, RenderTextureFormat.ARGBHalf);
            var rtB = new RenderTexture(128, 72, 24, RenderTextureFormat.ARGBHalf);
            var goA = new GameObject("BL-R09 Main Probe Camera");
            var goB = new GameObject("BL-R09 Temp Cutscene Camera");
            try
            {
                rtA.Create();
                rtB.Create();
                Camera camA = ConfigureOffscreenUrpCamera(goA, rtA, new Vector3(0f, 6f, -20f));
                Camera camB = ConfigureOffscreenUrpCamera(goB, rtB, new Vector3(12f, 9f, -15f));

                // Baseline render with camA
                camA.Render();
                int ssrAfterA = ssrFeature.ActiveCameraCacheCount;
                int mistAfterA = mistFeature.ActiveCameraCacheCount;
                Assert.That(ssrAfterA, Is.GreaterThanOrEqualTo(1), "SSR did not allocate pyramid state for camA.");

                // Render temporary camB — must allocate isolated per-camera states
                camB.Render();
                Assert.That(ssrFeature.ActiveCameraCacheCount, Is.EqualTo(ssrAfterA + 1),
                    "SSR should track camB in its own pyramid cache entry.");
                Assert.That(mistFeature.ActiveCameraCacheCount, Is.GreaterThanOrEqualTo(mistAfterA),
                    "SeaMist should maintain independent per-camera history.");

                // Destroy camB and render camA again (cache hit on camA must still prune expired camB — C-09)
                Object.DestroyImmediate(goB);
                goB = null;

                camA.Render();
                Assert.That(ssrFeature.ActiveCameraCacheCount, Is.EqualTo(ssrAfterA),
                    "SSR leaked RTHandle pyramids after temporary camera was destroyed (C-09 regression).");
                Assert.That(mistFeature.ActiveCameraCacheCount, Is.LessThanOrEqualTo(mistAfterA),
                    "SeaMist leaked froxel history after temporary camera was destroyed (C-05 regression).");
            }
            finally
            {
                if (goB != null) Object.DestroyImmediate(goB);
                if (goA != null) Object.DestroyImmediate(goA);
                rtA.Release();
                rtB.Release();
                Object.DestroyImmediate(rtA);
                Object.DestroyImmediate(rtB);
                // Re-render any existing scene camera or clean up camA entry next frame naturally;
                // destroy camA first so it doesn't linger in feature dictionaries after this test.
            }
        }

        [Test]
        public void SmallInertiaRigidbodyBuoyancy_300FixedSteps_RemainsFiniteAndDampsAngularVelocity()
        {
            // Guards C-12: a 0.25m cube (I = m*s^2/6 = 0.0104) with default angularWaterDrag=1.2
            // previously exploded to NaN in <50 fixed steps under explicit mass*drag torque.
            // Uses an isolated preview scene PhysicsScene so ProjectSettings/DynamicsManager.asset is never dirtied.
            Scene previewScene = EditorSceneManager.NewPreviewScene();
            PhysicsScene physicsScene = previewScene.GetPhysicsScene();
            var go = new GameObject("BL-R09 Small Inertia Buoy");
            try
            {
                SceneManager.MoveGameObjectToScene(go, previewScene);
                go.transform.position = new Vector3(0f, -0.15f, 0f);
                go.transform.rotation = Quaternion.Euler(28f, 15f, -22f);

                var box = go.AddComponent<BoxCollider>();
                box.size = Vector3.one * 0.25f;

                var rb = go.AddComponent<Rigidbody>();
                rb.mass = 1.0f;
                rb.drag = 0f;
                rb.angularDrag = 0f;
                rb.useGravity = true;
                rb.ResetInertiaTensor();
                rb.angularVelocity = new Vector3(6f, -5f, 4f);
                rb.velocity = new Vector3(0f, -2f, 0f);

                var buoyancy = go.AddComponent<OceanBuoyancy>();
                using (var so = new SerializedObject(buoyancy))
                {
                    so.FindProperty("simulationMode").enumValueIndex = (int)BuoyancySimulationMode.RigidbodyProbes;
                    so.FindProperty("hullRadius").floatValue = 0.20f;
                    SerializedProperty offsets = so.FindProperty("localProbeOffsets");
                    Vector3[] cubeProbes =
                    {
                        Vector3.zero,
                        new Vector3(-0.10f, 0f, 0f),
                        new Vector3(0.10f, 0f, 0f),
                        new Vector3(0f, 0f, -0.10f),
                        new Vector3(0f, 0f, 0.10f)
                    };
                    offsets.arraySize = cubeProbes.Length;
                    for (int i = 0; i < cubeProbes.Length; ++i)
                        offsets.GetArrayElementAtIndex(i).vector3Value = cubeProbes[i];
                    so.FindProperty("angularWaterDrag").floatValue = 1.2f;
                    so.FindProperty("linearWaterDrag").floatValue = 2.0f;
                    so.FindProperty("quadraticWaterDrag").floatValue = 1.5f;
                    so.FindProperty("buoyancyForceScale").floatValue = 1.35f;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }

                const float dt = 0.02f;
                float initialAngularSpeed = rb.angularVelocity.magnitude;
                for (int step = 0; step < 300; ++step)
                {
                    buoyancy.StepRigidbodyWithCpuWavesForTest(step * dt);
                    physicsScene.Simulate(dt);

                    AssertFinite(rb.position, $"position at step {step}");
                    AssertFinite(rb.velocity, $"velocity at step {step}");
                    AssertFinite(rb.angularVelocity, $"angularVelocity at step {step}");
                    Assert.That(rb.angularVelocity.magnitude, Is.LessThan(50f),
                        $"Angular velocity blew up at step {step}: {rb.angularVelocity}");
                }

                Assert.That(rb.angularVelocity.magnitude, Is.LessThan(initialAngularSpeed),
                    "Small-inertia rigidbody angular velocity should be damped, not amplified.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                if (previewScene.IsValid())
                    EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }

        [Test]
        public void LiveSceneAndUrpAssets_HaveZeroMissingScriptsAndValidSerializedReferences()
        {
            Scene activeScene = AcquireMainScene(out bool openedTemporarily);
            try
            {
            // 1. Zero missing scripts in FFTOcean.unity
            var missingScriptOwners = new List<string>();
            foreach (GameObject root in activeScene.GetRootGameObjects())
            {
                foreach (Transform t in root.GetComponentsInChildren<Transform>(includeInactive: true))
                {
                    Component[] comps = t.GetComponents<Component>();
                    for (int i = 0; i < comps.Length; ++i)
                    {
                        if (comps[i] == null)
                            missingScriptOwners.Add(t.name);
                    }
                }
            }
            Assert.That(missingScriptOwners, Is.Empty,
                "Missing scripts found in FFTOcean.unity: " + string.Join(", ", missingScriptOwners));

            // 2. Core scene components & Standalone-safe ComputeShader serialized references (C-20, C-45)
            var surface = FindInScene<FFTOceanSurface>(activeScene);
            Assert.That(surface, Is.Not.Null, "FFTOceanSurface missing from FFTOcean.unity.");

            var atmosphere = FindInScene<OceanAtmosphereController>(activeScene);
            Assert.That(atmosphere, Is.Not.Null, "OceanAtmosphereController missing from FFTOcean.unity.");

            var coastalBaker = FindInScene<OceanCoastalFieldBaker>(activeScene);
            Assert.That(coastalBaker, Is.Not.Null, "OceanCoastalFieldBaker missing from FFTOcean.unity.");
            using (var so = new SerializedObject(coastalBaker))
            {
                Assert.That(so.FindProperty("targetRoot").objectReferenceValue, Is.Not.Null,
                    "OceanCoastalFieldBaker.targetRoot is null (Standalone C-20 risk).");
                Assert.That(so.FindProperty("coastalFieldCompute").objectReferenceValue, Is.Not.Null,
                    "OceanCoastalFieldBaker.coastalFieldCompute is null.");
                Assert.That(so.FindProperty("heightBakeShader").objectReferenceValue, Is.Not.Null,
                    "OceanCoastalFieldBaker.heightBakeShader is null.");
            }

            var dynamicWave = FindInScene<OceanDynamicWaveSimulator>(activeScene);
            Assert.That(dynamicWave, Is.Not.Null, "OceanDynamicWaveSimulator missing from FFTOcean.unity.");
            using (var so = new SerializedObject(dynamicWave))
            {
                Assert.That(so.FindProperty("dynamicWaveCompute").objectReferenceValue, Is.Not.Null,
                    "OceanDynamicWaveSimulator.dynamicWaveCompute is null (Standalone C-45 risk).");
            }

            List<OceanBuoyancy> buoys = FindAllInScene<OceanBuoyancy>(activeScene);
            Assert.That(buoys.Count, Is.GreaterThanOrEqualTo(1), "Expected at least one OceanBuoyancy in FFTOcean.unity.");
            foreach (OceanBuoyancy buoy in buoys)
            {
                using var so = new SerializedObject(buoy);
                Assert.That(so.FindProperty("buoyancyQueryShader").objectReferenceValue, Is.Not.Null,
                    $"OceanBuoyancy '{buoy.name}' missing buoyancyQueryShader (Standalone C-45 risk).");
            }

            // 3. URP Renderer asset: zero null/missing features, zero orphan sub-assets (C-66),
            // zero disabled OceanSpray strong references (C-67), and valid shader bindings on active features
            var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererAssetPath);
            Assert.That(rendererData, Is.Not.Null, RendererAssetPath);
            Assert.That(rendererData.rendererFeatures, Is.Not.Empty);
            Object[] allRendererSubAssets = AssetDatabase.LoadAllAssetsAtPath(RendererAssetPath);
            Assert.That(allRendererSubAssets.Length, Is.EqualTo(1 + rendererData.rendererFeatures.Count),
                $"URP-HighFidelity-Renderer.asset contains orphan sub-assets (C-66): total={allRendererSubAssets.Length}, features={rendererData.rendererFeatures.Count}.");
            foreach (ScriptableRendererFeature feature in rendererData.rendererFeatures)
            {
                Assert.That(feature, Is.Not.Null, "URP-HighFidelity-Renderer.asset contains a null/missing ScriptableRendererFeature.");
                Assert.That(feature is OceanSprayRendererFeature && !feature.isActive, Is.False,
                    "Disabled OceanSprayRendererFeature should not remain referenced in URP-HighFidelity-Renderer.asset (C-67).");
                if (!feature.isActive)
                    continue;

                using var so = new SerializedObject(feature);
                SerializedProperty iter = so.GetIterator();
                bool enterChildren = true;
                while (iter.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (iter.propertyType == SerializedPropertyType.ObjectReference &&
                        (iter.name.IndexOf("Compute", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         iter.name.IndexOf("Shader", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        Assert.That(iter.objectReferenceValue, Is.Not.Null,
                            $"Active URP feature '{feature.name}' has null shader/compute property '{iter.name}'.");
                    }
                }
            }

            // 4. Three built-in OceanSpectrumPreset assets exist and have valid finite params
            string[] presetPaths =
            {
                "Assets/Settings/OceanPresets/GoldenCinematic.asset",
                "Assets/Settings/OceanPresets/CrystalShallows.asset",
                "Assets/Settings/OceanPresets/NordicStorm.asset"
            };
            foreach (string path in presetPaths)
            {
                var preset = AssetDatabase.LoadAssetAtPath<OceanSpectrumPreset>(path);
                Assert.That(preset, Is.Not.Null, $"Missing OceanSpectrumPreset asset: {path}");
                Assert.That(preset.foamOpacity, Is.InRange(0f, 1.5f), path);
                Assert.That(preset.causticsStrength, Is.InRange(0f, 3f), path);
            }

            // 5. Main ocean material integrity
            var oceanMat = AssetDatabase.LoadAssetAtPath<Material>(OceanMaterialPath);
            Assert.That(oceanMat, Is.Not.Null, OceanMaterialPath);
            Assert.That(oceanMat.shader, Is.Not.Null);
            Assert.That(oceanMat.shader.name, Is.EqualTo("Water/FFT Ocean"));
            }
            finally
            {
                if (openedTemporarily && activeScene.IsValid())
                    EditorSceneManager.CloseScene(activeScene, removeScene: true);
            }
        }

        private static Scene AcquireMainScene(out bool openedTemporarily)
        {
            Scene existing = SceneManager.GetSceneByPath(MainScenePath);
            if (existing.IsValid() && existing.isLoaded)
            {
                openedTemporarily = false;
                return existing;
            }
            openedTemporarily = true;
            return EditorSceneManager.OpenScene(MainScenePath, OpenSceneMode.Additive);
        }

        private static T FindInScene<T>(Scene scene) where T : Component
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                T found = root.GetComponentInChildren<T>(includeInactive: true);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static List<T> FindAllInScene<T>(Scene scene) where T : Component
        {
            var results = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
                results.AddRange(root.GetComponentsInChildren<T>(includeInactive: true));
            return results;
        }

        private static Camera ConfigureOffscreenUrpCamera(GameObject go, RenderTexture rt, Vector3 position)
        {
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = 55f;
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 1000f;
            cam.targetTexture = rt;
            cam.transform.SetPositionAndRotation(position, Quaternion.Euler(10f, 0f, 0f));

            var data = cam.GetUniversalAdditionalCameraData();
            data.requiresDepthOption = CameraOverrideOption.On;
            data.requiresColorOption = CameraOverrideOption.On;
            data.renderPostProcessing = false;
            return cam;
        }

        private static void AssertFinite(Vector3 v, string label)
        {
            Assert.That(float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z), Is.True,
                $"Non-finite {label}: {v}");
        }
    }
}
