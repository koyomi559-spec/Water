using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Water.Ocean;
using Object = UnityEngine.Object;

namespace Water.Editor
{
    public static class OceanB005StageSetup
    {
        private const string MenuPath = "Tools/Water/Legacy/Setup Buoy & Atmosphere VFX (B005)";
        private const string ScenePath = "Assets/Scenes/FFTOcean.unity";
        private const string MeshFolder = "Assets/Models/OceanBuoy";
        private const string MaterialFolder = "Assets/Materials/Coastal";
        private const string PrefabPath = "Assets/Prefabs/OceanBuoy_Proxy.prefab";
        private const int WaterLayer = 4;
        internal const string SprayShaderName = "Water/Ocean Spray & Mist";
        private static readonly Vector3 BuoyRestPosition = new Vector3(11f, 0f, 11f);

        [MenuItem(MenuPath)]
        private static void Setup()
        {
            if (!CanSetup())
                return;

            if (!EditorUtility.DisplayDialog(
                    "Overwrite Buoy Prefab & VFX (Legacy B005)?",
                    "This legacy B005 setup tool overwrites OceanBuoy_Proxy.prefab, buoy materials, and OceanAtmosphereVFX in FFTOcean.unity.\n\nProceed?",
                    "Overwrite",
                    "Cancel"))
                return;

            Scene scene = SceneManager.GetActiveScene();
            if (scene.path != ScenePath)
            {
                Debug.LogError($"B005 setup requires {ScenePath} as the active scene.");
                return;
            }

            GameObject[] previousRoots = scene.GetRootGameObjects();
            FFTOceanSurface surface = FindInScene<FFTOceanSurface>(previousRoots);
            OceanAtmosphereController atmosphere = FindInScene<OceanAtmosphereController>(previousRoots);
            if (surface == null || atmosphere == null)
            {
                Debug.LogError("B005 setup requires an ocean surface and atmosphere controller in the active scene.");
                return;
            }

            Shader coastal = Shader.Find(OceanCoastalStageSetup.ShaderName);
            Shader sprayShader = Shader.Find(SprayShaderName);
            if (coastal == null || sprayShader == null || ShaderUtil.ShaderHasError(coastal)
                || ShaderUtil.ShaderHasError(sprayShader))
            {
                Debug.LogError("B005 setup requires the Coastal Surface and Ocean Spray & Mist shaders to compile.");
                return;
            }

            EnsureFolder(MeshFolder);
            EnsureFolder(MaterialFolder);
            EnsureFolder("Assets/Prefabs");
            LoadAssetSlot<GameObject>(PrefabPath);

            Mesh hull = SaveMesh(BuildBuoyHull());
            Mesh tower = SaveMesh(BuildBuoyTower());
            Mesh lens = SaveMesh(BuildBuoyBeaconLens());
            Material hullMaterial = SaveMaterial("Coastal_BuoyHull", coastal, material =>
            {
                SetCoastalSurface(material, new Color(0.68f, 0.24f, 0.11f), new Color(0.76f, 0.42f, 0.20f),
                    0f, 0.28f, 0.85f, 0.48f);
                material.SetFloat("_WetDarkening", 0.42f);
                material.SetFloat("_WetSmoothness", 0.88f);
                material.SetFloat("_WetStreakStrength", 0.24f);
            });
            Material ironMaterial = SaveMaterial("Coastal_BuoyIron", coastal, material =>
                SetCoastalSurface(material, new Color(0.20f, 0.22f, 0.24f), new Color(0.34f, 0.35f, 0.34f),
                    0.45f, 0.38f, 0.65f, 0.35f));
            Material beaconMaterial = SaveMaterial("Coastal_BuoyBeacon", coastal, material =>
            {
                var amber = new Color(0.85f, 0.50f, 0.16f);
                SetCoastalSurface(material, amber, amber, 0f, 0.82f, 0f, 0f);
                material.SetColor("_EmissionColor", new Color(2.8f, 1.56f, 0.39f));
            });
            Material spray = SaveMaterial("Ocean_SeaSpray", sprayShader, material =>
                SetParticleMaterial(material, new Color(0.94f, 0.96f, 0.98f), 1.2f, 0.68f,
                    1.25f, 4.5f, 0.65f, 4.0f, 0.95f, 0.75f));
            Material mist = SaveMaterial("Ocean_SeaMist", sprayShader, material =>
                SetParticleMaterial(material, new Color(0.90f, 0.93f, 0.96f), 3.5f, 0.55f,
                    1.05f, 3.5f, 0.75f, 2.4f, 0.85f, 0.85f));

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Setup Buoy & Atmosphere VFX (B005)");
            try
            {
                Transform buoy = CreateNode("OceanBuoy", null, Vector3.zero);
                Transform visual = CreateNode("VisualRoot", buoy, Vector3.zero);
                CreateVisual("BuoyHull", visual, hull, hullMaterial);
                CreateVisual("BuoyTower", visual, tower, ironMaterial);
                MeshRenderer beaconRenderer = CreateVisual("BuoyBeaconLens", visual, lens, beaconMaterial);

                Transform anchors = CreateNode("Anchors", buoy, Vector3.zero);
                CreateNode("WaterlineAnchor", anchors, Vector3.zero);
                Transform lightAnchor = CreateNode("BeaconLightAnchor", anchors, new Vector3(0f, 3.15f, 0f));
                Light beaconLight = Undo.AddComponent<Light>(lightAnchor.gameObject);
                beaconLight.type = LightType.Point;
                beaconLight.range = 9f;
                beaconLight.shadows = LightShadows.None;
                CreateNode("SprayEmitterAnchor", anchors, new Vector3(0f, 0.45f, 0f));

                Transform colliders = CreateNode("Colliders", buoy, Vector3.zero);
                Transform hullCollider = CreateNode("HullCollider", colliders, Vector3.zero);
                CapsuleCollider capsule = Undo.AddComponent<CapsuleCollider>(hullCollider.gameObject);
                capsule.center = new Vector3(0f, -0.35f, 0f);
                capsule.radius = 1.35f;
                capsule.height = 2.8f;

                var buoyancy = Undo.AddComponent<OceanBuoyancy>(buoy.gameObject);
                buoyancy.SetRestPose(BuoyRestPosition, 0f);
                using (var serializedBuoyancy = new SerializedObject(buoyancy))
                {
                    serializedBuoyancy.FindProperty("waterLevelOffset").floatValue = -0.88f;
                    serializedBuoyancy.FindProperty("heaveStrength").floatValue = 0.45f;
                    var queryShaderProp = serializedBuoyancy.FindProperty("buoyancyQueryShader");
                    if (queryShaderProp != null)
                        queryShaderProp.objectReferenceValue = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/OceanBuoyancyQuery.compute");
                    serializedBuoyancy.ApplyModifiedProperties();
                }
                var beacon = Undo.AddComponent<OceanBuoyBeaconController>(buoy.gameObject);
                Bind(beacon, ("beaconRenderer", beaconRenderer), ("beaconLight", beaconLight));
                beacon.ApplyProfile(BuiltInOceanProfile.GoldenCinematic);
                if (PrefabUtility.SaveAsPrefabAssetAndConnect(buoy.gameObject, PrefabPath,
                        InteractionMode.AutomatedAction) == null)
                    throw new InvalidOperationException($"Could not save {PrefabPath}.");

                // Scene dependencies belong to the instance overrides.
                Undo.RecordObject(buoy, "Place ocean buoy");
                buoy.SetPositionAndRotation(BuoyRestPosition, Quaternion.identity);
                PrefabUtility.RecordPrefabInstancePropertyModifications(buoy);
                Bind(buoyancy, ("oceanSurface", surface));

                Transform vfxRoot = CreateNode("OceanAtmosphereVFX", null, Vector3.zero, WaterLayer);
                var vfx = Undo.AddComponent<OceanAtmosphereVfxController>(vfxRoot.gameObject);
                ParticleSystem reef = CreateEmitter("ReefBreakSpray", vfxRoot, new Vector3(47.2f, 0.22f, -14.2f),
                    new Vector3(9.5f, 5.5f, 0.35f), spray, new Vector2(1.1f, 2.1f), new Vector2(1.6f, 3.2f),
                    new Vector2(0.35f, 0.85f), 0.08f, 96, stretched: true, velocityScale: 0.16f, lengthScale: 2.2f);
                ParticleSystem crest = CreateEmitter("CrestSpindrift", vfxRoot, new Vector3(18f, 0.45f, 18f),
                    new Vector3(32f, 26f, 0.45f), spray, new Vector2(1.4f, 2.6f), new Vector2(2.2f, 4.4f),
                    new Vector2(0.2f, 0.55f), 0.04f, 112, stretched: true, velocityScale: 0.20f, lengthScale: 2.4f);
                ParticleSystem saltMist = CreateEmitter("LowSeaMist", vfxRoot, new Vector3(20f, 2.4f, 42f),
                    new Vector3(58f, 44f, 1.6f), mist, new Vector2(5.5f, 9.0f), new Vector2(18f, 30f),
                    new Vector2(0f, 0.15f), 0f, 64, stretched: false);
                Bind(vfx, ("reefBreakSpray", reef), ("crestSpindrift", crest), ("lowSeaMist", saltMist));
                vfx.SimulateDeterministic(0.0);

                foreach (GameObject oldRoot in previousRoots)
                {
                    if (oldRoot.name is "OceanBuoy" or "OceanAtmosphereVFX" or "Navigation Marker"
                        or "Marker Mast" or "Marker Beacon")
                        Undo.DestroyObjectImmediate(oldRoot);
                }

                Bind(atmosphere, ("atmosphereVfx", vfx), ("buoyBeacon", beacon));
                Undo.RecordObject(surface, "Apply Golden Cinematic ocean weights");
                atmosphere.ApplyProfile(BuiltInOceanProfile.GoldenCinematic, applyOceanMaterial: false);
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(undoGroup);
                EditorSceneManager.MarkSceneDirty(scene);

                Debug.Log("Legacy B005 buoy and atmosphere VFX configured. Review changes and save manually.", buoy);
            }
            catch
            {
                Undo.RevertAllDownToGroup(undoGroup);
                throw;
            }
        }

        [MenuItem(MenuPath, true)]
        private static bool CanSetup() =>
            !EditorApplication.isPlayingOrWillChangePlaymode && PrefabStageUtility.GetCurrentPrefabStage() == null;

        private static T FindInScene<T>(GameObject[] roots) where T : Component
        {
            foreach (GameObject root in roots)
            {
                T component = root.GetComponentInChildren<T>();
                if (component != null)
                    return component;
            }

            return null;
        }

        private static void Bind(Object target, params (string name, Object value)[] references)
        {
            using var serialized = new SerializedObject(target);
            foreach (var reference in references)
                serialized.FindProperty(reference.name).objectReferenceValue = reference.value;
            serialized.ApplyModifiedProperties();
        }

        private static Transform CreateNode(string name, Transform parent, Vector3 position, int layer = 0)
        {
            var node = new GameObject(name) { layer = layer };
            node.transform.SetParent(parent, false);
            node.transform.localPosition = position;
            Undo.RegisterCreatedObjectUndo(node, $"Create {name}");
            return node.transform;
        }

        private static MeshRenderer CreateVisual(string name, Transform parent, Mesh mesh, Material material)
        {
            GameObject node = CreateNode(name, parent, Vector3.zero).gameObject;
            Undo.AddComponent<MeshFilter>(node).sharedMesh = mesh;
            var renderer = Undo.AddComponent<MeshRenderer>(node);
            renderer.sharedMaterial = material;
            return renderer;
        }

        private static ParticleSystem CreateEmitter(string name, Transform parent, Vector3 position, Vector3 shapeSize,
            Material material, Vector2 lifetime, Vector2 size, Vector2 speed, float gravity, int maxParticles,
            bool stretched = false, float velocityScale = 0.18f, float lengthScale = 1.7f)
        {
            GameObject node = CreateNode(name, parent, position, WaterLayer).gameObject;
            var system = Undo.AddComponent<ParticleSystem>(node);
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.playOnAwake = true;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime.x, lifetime.y);
            main.startSize = new ParticleSystem.MinMaxCurve(size.x, size.y);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed.x, speed.y);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 2f * Mathf.PI);
            main.gravityModifier = gravity;
            main.maxParticles = maxParticles;

            var shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.rotation = new Vector3(-90f, 0f, 0f);
            shape.scale = shapeSize;

            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.18f),
                    new GradientAlphaKey(0.75f, 0.60f), new GradientAlphaKey(0f, 1f)
                });
            var color = system.colorOverLifetime;
            color.enabled = true;
            color.color = fade;

            var renderer = node.GetComponent<ParticleSystemRenderer>();
            if (stretched)
            {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = velocityScale;
                renderer.lengthScale = lengthScale;
            }
            else
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return system;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
                return;

            int separator = folder.LastIndexOf('/');
            string parent = folder.Substring(0, separator);
            EnsureFolder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, folder.Substring(separator + 1))))
                throw new InvalidOperationException($"Could not create {folder}.");
        }

        private static T LoadAssetSlot<T>(string assetPath) where T : Object
        {
            Object asset = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (asset != null && !(asset is T))
                throw new InvalidOperationException($"{assetPath} already contains a {asset.GetType().Name}.");
            return asset as T;
        }

        private static Mesh SaveMesh(Mesh generated)
        {
            try
            {
                string assetPath = $"{MeshFolder}/{generated.name}.asset";
                Mesh mesh = LoadAssetSlot<Mesh>(assetPath);
                if (mesh == null)
                {
                    AssetDatabase.CreateAsset(generated, assetPath);
                    return generated;
                }

                EditorUtility.CopySerialized(generated, mesh);
                EditorUtility.SetDirty(mesh);
                AssetDatabase.SaveAssetIfDirty(mesh);
                return mesh;
            }
            finally
            {
                if (!EditorUtility.IsPersistent(generated))
                    Object.DestroyImmediate(generated);
            }
        }

        private static Material SaveMaterial(string name, Shader shader, Action<Material> configure)
        {
            string assetPath = $"{MaterialFolder}/{name}.mat";
            Material material = LoadAssetSlot<Material>(assetPath);
            bool isNew = material == null;
            if (isNew)
                material = new Material(shader) { name = name };

            material.shader = shader;
            configure(material);
            if (isNew)
                AssetDatabase.CreateAsset(material, assetPath);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        private static void SetCoastalSurface(Material material, Color baseColor, Color topColor, float metallic,
            float smoothness, float wetnessHeight, float splashHeight)
        {
            material.SetColor("_BaseColor", baseColor);
            material.SetColor("_SlopeTopColor", topColor);
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_WetnessHeight", wetnessHeight);
            material.SetFloat("_SplashHeight", splashHeight);
        }

        private static void SetParticleMaterial(Material material, Color tint, float softFade, float diffuse,
            float forwardScatter, float forwardPower, float ambient, float noiseScale, float noiseContrast, float edge)
        {
            material.SetColor("_BaseColor", tint);
            material.SetFloat("_SoftFadeDistance", softFade);
            material.SetFloat("_DirectDiffuse", diffuse);
            material.SetFloat("_ForwardScatterStrength", forwardScatter);
            material.SetFloat("_ForwardScatterPower", forwardPower);
            material.SetFloat("_AmbientStrength", ambient);
            material.SetFloat("_NoiseScale", noiseScale);
            material.SetFloat("_NoiseContrast", noiseContrast);
            material.SetFloat("_EdgeSoftness", edge);
        }

        internal static Mesh BuildBuoyHull()
        {
            var geometry = new BuoyGeometry();
            geometry.AddSolid(Vector2.zero, 32, (1.16f, -1.75f), (1.24f, -1.35f), (1.44f, -0.55f),
                (1.55f, -0.22f), (1.55f, 0.14f), (1.43f, 0.60f), (1.22f, 0.94f),
                (1.18f, 1.05f));
            return geometry.Create("Buoy_Hull");
        }

        internal static Mesh BuildBuoyTower()
        {
            var geometry = new BuoyGeometry();
            geometry.AddRing(1.02f, 1.15f, 0.53f, 0.89f);
            for (int i = 0; i < 4; i++)
            {
                var center = new Vector2(i < 2 ? -0.43f : 0.43f, i % 2 == 0 ? -0.43f : 0.43f);
                geometry.AddSolid(center, 12, (0.11f, 1.05f), (0.085f, 2.71f));
            }

            geometry.AddRing(1.79f, 1.86f, 0.56f, 0.69f);
            geometry.AddRing(2.65f, 2.85f, 0.30f, 0.76f);
            return geometry.Create("Buoy_Tower");
        }

        internal static Mesh BuildBuoyBeaconLens()
        {
            var geometry = new BuoyGeometry();
            var profile = new List<(float radius, float height)> { (0.28f, 2.85f) };
            for (int i = 0; i < 5; i++)
            {
                float bottom = 2.87f + 0.105f * i;
                profile.Add((0.31f, bottom));
                profile.Add((0.36f, bottom + 0.025f));
                profile.Add((0.32f, bottom + 0.074f));
            }

            profile.Add((0.26f, 3.45f));
            geometry.AddSolid(Vector2.zero, 32, profile.ToArray());
            return geometry.Create("Buoy_BeaconLens");
        }

        private sealed class BuoyGeometry
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<Vector3> normals = new List<Vector3>();
            private readonly List<Vector2> uvs = new List<Vector2>();
            private readonly List<int> triangles = new List<int>();

            public void AddSolid(Vector2 center, int segments, params (float radius, float height)[] profile)
            {
                for (int i = 1; i < profile.Length; i++)
                    AddShell(center, segments, profile[i - 1], profile[i]);
                AddCap(center, segments, profile[0], facesUp: false);
                AddCap(center, segments, profile[profile.Length - 1], facesUp: true);
            }

            public void AddRing(float bottom, float top, float inner, float outer)
            {
                const int segments = 32;
                AddShell(Vector2.zero, segments, (inner, bottom), (outer, bottom));
                AddShell(Vector2.zero, segments, (outer, bottom), (outer, top));
                AddShell(Vector2.zero, segments, (outer, top), (inner, top));
                AddShell(Vector2.zero, segments, (inner, top), (inner, bottom));
            }

            private void AddShell(Vector2 center, int segments, (float radius, float height) first,
                (float radius, float height) second)
            {
                int start = vertices.Count;
                Vector2 slope = new Vector2(second.height - first.height, first.radius - second.radius).normalized;
                for (int i = 0; i <= segments; i++)
                {
                    float u = (float)i / segments;
                    Vector2 circle = Circle(i % segments, segments);
                    Vector3 normal = new Vector3(circle.x * slope.x, slope.y, circle.y * slope.x);
                    AddVertex(center, circle, first, normal, new Vector2(u, 0f));
                    AddVertex(center, circle, second, normal, new Vector2(u, 1f));
                }

                for (int i = 0; i < segments; i++)
                {
                    int firstIndex = start + 2 * i;
                    AddTriangle(firstIndex, firstIndex + 1, firstIndex + 3);
                    AddTriangle(firstIndex, firstIndex + 3, firstIndex + 2);
                }
            }

            private void AddCap(Vector2 center, int segments, (float radius, float height) edge, bool facesUp)
            {
                int start = vertices.Count;
                Vector3 normal = facesUp ? Vector3.up : Vector3.down;
                Vector2 uvCenter = Vector2.one * 0.5f;
                AddVertex(center, Vector2.zero, edge, normal, uvCenter);
                for (int i = 0; i < segments; i++)
                {
                    Vector2 circle = Circle(i, segments);
                    AddVertex(center, circle, edge, normal, uvCenter + 0.5f * circle);
                    int current = start + 1 + i;
                    int next = start + 1 + (i + 1) % segments;
                    AddTriangle(start, facesUp ? next : current, facesUp ? current : next);
                }
            }

            private static Vector2 Circle(int index, int segments)
            {
                float angle = index * (2f * Mathf.PI / segments);
                return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }

            private void AddVertex(Vector2 center, Vector2 circle, (float radius, float height) section,
                Vector3 normal, Vector2 uv)
            {
                vertices.Add(new Vector3(center.x + circle.x * section.radius, section.height,
                    center.y + circle.y * section.radius));
                normals.Add(normal);
                uvs.Add(uv);
            }

            private void AddTriangle(int a, int b, int c)
            {
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }

            public Mesh Create(string name)
            {
                var mesh = new Mesh { name = name };
                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateTangents();
                return mesh;
            }
        }
    }
}
