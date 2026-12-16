using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Water.Ocean;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Water.Tests.EditMode")]

namespace Water.Editor
{
    public static class OceanCoastalStageSetup
    {
        private const string MenuPath = "Tools/Water/Legacy/Setup Coastal Stage (B004)";
        private const string RootName = "CoastalStage";
        private const string MeshFolder = "Assets/Models/CoastalStage";
        private const string MaterialFolder = "Assets/Materials/Coastal";
        internal const string ShaderName = "Water/Coastal Surface";
        internal static readonly Vector3 SandSlopePosition = new Vector3(48f, 0f, -16f);
        internal static readonly Vector3 SandSlopeScale = new Vector3(1.35f, 1f, 1.25f);

        [MenuItem(MenuPath)]
        private static void Setup()
        {
            if (!CanSetup())
                return;

            if (!EditorUtility.DisplayDialog(
                    "Overwrite Coastal Stage (Legacy B004)?",
                    "This legacy B004 setup tool overwrites CoastalStage meshes, materials, and scene objects with proxy geometry.\n\nProceed?",
                    "Overwrite",
                    "Cancel"))
                return;

            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(scene.path))
            {
                Debug.LogError("Coastal Stage setup requires a saved active scene.");
                return;
            }

            Shader shader = Shader.Find(ShaderName);
            if (shader == null || ShaderUtil.ShaderHasError(shader))
            {
                Debug.LogError($"Coastal Stage setup needs a compiled {ShaderName} shader.");
                return;
            }

            EnsureAssetFolder(MeshFolder);
            EnsureAssetFolder(MaterialFolder);
            Mesh sandMesh = SaveMesh("Coastal_SandSlope", BuildSandSlope());
            Mesh large = SaveMesh("Coastal_ReefRock_Large", BuildReefRock(new Vector3(2.35f, 1.5f, 1.75f), 14));
            Mesh medium = SaveMesh("Coastal_ReefRock_Medium", BuildReefRock(new Vector3(1.35f, 0.86f, 1.1f), 31));
            Mesh spire = SaveMesh("Coastal_ReefRock_Spire", BuildReefRock(new Vector3(1.05f, 1.82f, 0.92f), 57));
            Mesh tower = SaveMesh("Coastal_LighthouseBody", BuildLighthouseBody());
            Mesh lantern = SaveMesh("Coastal_LighthouseLantern", BuildLighthouseLantern());

            Material sand = SaveMaterial(shader, "Coastal_Sand", new Color(0.71f, 0.57f, 0.38f),
                new Color(0.86f, 0.73f, 0.52f), 0.10f, 0.38f, 0.18f, 0.46f, Color.black,
                detailStrength: 0.14f, detailNormalStrength: 0.03f);
            Material rock = SaveMaterial(shader, "Coastal_ReefRock", new Color(0.44f, 0.42f, 0.39f),
                new Color(0.58f, 0.54f, 0.46f), 0.18f, 0.95f, 0.55f, 0.90f, Color.black,
                wetDarkening: 0.38f, wetStreakStrength: 0.28f);
            Material stone = SaveMaterial(shader, "Coastal_LighthouseStone", new Color(0.61f, 0.56f, 0.49f),
                new Color(0.83f, 0.75f, 0.63f), 0.25f, 0.35f, 0.12f, 0.70f, Color.black);
            Material lamp = SaveMaterial(shader, "Coastal_LighthouseLantern", new Color(0.70f, 0.38f, 0.13f),
                new Color(0.81f, 0.55f, 0.21f), 0.68f, 0f, 0f, 0.68f, new Color(3.6f, 1.55f, 0.32f));

            GameObject[] oldRoots = scene.GetRootGameObjects();
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Setup Coastal Stage (B004)");
            try
            {
                Transform root = CreateNode(RootName, null, Vector3.zero);
                CreateProxy("SandSlope", root, SandSlopePosition, sandMesh, sand, scale: SandSlopeScale,
                    castShadows: false);
                Transform reef = CreateNode("ReefCluster", root, SandSlopePosition);
                CreateReef(reef, rock, large, medium, spire);

                Transform headland = CreateNode("LighthouseHeadland", root, new Vector3(18f, 0f, 102f));
                CreateProxy("SeaStack", headland, new Vector3(0f, -1.15f, 0f), large, rock, 24f,
                    new Vector3(4.1f, 5.2f, 3.7f));
                Vector3 towerBase = new Vector3(0f, 5.15f, 0f);
                CreateProxy("LighthouseBody", headland, towerBase, tower, stone);
                CreateProxy("LighthouseLantern", headland, towerBase, lantern, lamp);

                Transform anchor = CreateNode("CAM-04-CoastalHero_Anchor", root, new Vector3(53.2f, 5.2f, -23.8f));
                anchor.localRotation = Quaternion.Euler(14.2f, 336.0f, 0f);

                foreach (GameObject oldRoot in oldRoots)
                {
                    if (oldRoot.name == RootName)
                        Undo.DestroyObjectImmediate(oldRoot);
                }

                // Publish after replacing the previous root so its teardown cannot clear the new zone.
                OceanShorelineZone zone = Undo.AddComponent<OceanShorelineZone>(root.gameObject);
                using (var serializedZone = new SerializedObject(zone))
                {
                    serializedZone.FindProperty("minWaveScale").floatValue = 0.10f;
                    serializedZone.ApplyModifiedProperties();
                }
                zone.ApplyGlobals();

                EditorSceneManager.MarkSceneDirty(scene);
                Undo.CollapseUndoOperations(undoGroup);
                Debug.Log($"Legacy Coastal Stage configured in {scene.name}. Review changes and save manually.", root);
            }
            catch
            {
                Undo.RevertAllDownToGroup(undoGroup);
                throw;
            }
        }

        [MenuItem(MenuPath, true)]
        private static bool CanSetup()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode && PrefabStageUtility.GetCurrentPrefabStage() == null;
        }

        private static void CreateReef(Transform root, Material rock, Mesh large, Mesh medium, Mesh spire)
        {
            CreateProxy("Reef01", root, new Vector3(2.5f, 0.34f, 0.5f), large, rock, 23f,
                new Vector3(1.45f, 1.55f, 1.35f));
            CreateProxy("Reef02", root, new Vector3(0.5f, 0.24f, 3.6f), medium, rock, -41f,
                new Vector3(1.35f, 1.72f, 1.35f));
            CreateProxy("Reef03", root, new Vector3(-0.2f, 0.06f, -1.5f), medium, rock, 78f,
                new Vector3(1.15f, 1.45f, 1.15f));
            CreateProxy("Reef04", root, new Vector3(5.6f, 0.62f, -2.5f), spire, rock, 14f,
                new Vector3(1.45f, 1.35f, 1.45f));
            CreateProxy("Reef05", root, new Vector3(4.1f, 0.08f, 4.6f), large, rock, -24f,
                new Vector3(0.63f, 0.94f, 0.68f));
            CreateProxy("Reef06", root, new Vector3(-4.8f, -1.68f, 0.1f), large, rock, 58f,
                new Vector3(0.8f, 0.46f, 0.84f));
            CreateProxy("Reef07", root, new Vector3(-8.4f, -1.62f, 5f), medium, rock, 112f,
                new Vector3(1.05f, 0.75f, 1.23f));
            CreateProxy("Reef08", root, new Vector3(-3.6f, -1.64f, 7.3f), spire, rock, -63f,
                new Vector3(0.96f, 0.39f, 0.93f));
        }

        private static Transform CreateNode(string nodeName, Transform parent, Vector3 position)
        {
            var node = new GameObject(nodeName) { layer = 0 };
            Undo.RegisterCreatedObjectUndo(node, "Create Coastal Stage node");
            if (parent != null)
                Undo.SetTransformParent(node.transform, parent, "Parent Coastal Stage node");

            node.transform.localPosition = position;
            return node.transform;
        }

        private static void CreateProxy(string nodeName, Transform parent, Vector3 position, Mesh mesh, Material material,
            float yaw = 0f, Vector3? scale = null, bool castShadows = true)
        {
            Transform node = CreateNode(nodeName, parent, position);
            node.localRotation = Quaternion.Euler(0f, yaw, 0f);
            node.localScale = scale ?? Vector3.one;
            Undo.AddComponent<MeshFilter>(node.gameObject).sharedMesh = mesh;
            MeshRenderer renderer = Undo.AddComponent<MeshRenderer>(node.gameObject);
            renderer.sharedMaterial = material;
            if (!castShadows)
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        private static void EnsureAssetFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
                return;

            int separator = folder.LastIndexOf('/');
            string parent = folder.Substring(0, separator);
            EnsureAssetFolder(parent);
            string guid = AssetDatabase.CreateFolder(parent, folder.Substring(separator + 1));
            if (AssetDatabase.GUIDToAssetPath(guid) != folder)
                throw new InvalidOperationException($"Could not create asset folder {folder}.");
        }

        private static Mesh SaveMesh(string name, Mesh generated)
        {
            string path = $"{MeshFolder}/{name}.asset";
            generated.name = name;
            try
            {
                var asset = LoadAssetSlot<Mesh>(path);
                if (asset == null)
                {
                    AssetDatabase.CreateAsset(generated, path);
                    asset = generated;
                }
                else
                {
                    EditorUtility.CopySerialized(generated, asset);
                    EditorUtility.SetDirty(asset);
                }

                AssetDatabase.SaveAssetIfDirty(asset);
                return asset;
            }
            finally
            {
                if (!EditorUtility.IsPersistent(generated))
                    UnityEngine.Object.DestroyImmediate(generated);
            }
        }

        private static Material SaveMaterial(Shader shader, string name, Color baseColor, Color topColor,
            float smoothness, float wetnessHeight, float splashHeight, float wetSmoothness, Color emission,
            float? wetDarkening = null, float? wetStreakStrength = null,
            float? detailStrength = null, float? detailNormalStrength = null)
        {
            string path = $"{MaterialFolder}/{name}.mat";
            var material = LoadAssetSlot<Material>(path);
            bool isNew = material == null;
            if (isNew)
                material = new Material(shader) { name = name };

            try
            {
                material.shader = shader;
                material.SetColor("_BaseColor", baseColor);
                material.SetColor("_SlopeTopColor", topColor);
                material.SetFloat("_Smoothness", smoothness);
                material.SetFloat("_WetnessHeight", wetnessHeight);
                material.SetFloat("_SplashHeight", splashHeight);
                material.SetFloat("_WetSmoothness", wetSmoothness);
                material.SetColor("_EmissionColor", emission);
                if (wetDarkening.HasValue)
                    material.SetFloat("_WetDarkening", wetDarkening.Value);
                if (wetStreakStrength.HasValue)
                    material.SetFloat("_WetStreakStrength", wetStreakStrength.Value);
                if (detailStrength.HasValue)
                    material.SetFloat("_DetailStrength", detailStrength.Value);
                if (detailNormalStrength.HasValue)
                    material.SetFloat("_DetailNormalStrength", detailNormalStrength.Value);
                if (isNew)
                    AssetDatabase.CreateAsset(material, path);

                EditorUtility.SetDirty(material);
                AssetDatabase.SaveAssetIfDirty(material);
                return material;
            }
            finally
            {
                if (isNew && !EditorUtility.IsPersistent(material))
                    UnityEngine.Object.DestroyImmediate(material);
            }
        }

        private static T LoadAssetSlot<T>(string path) where T : UnityEngine.Object
        {
            var existing = AssetDatabase.LoadMainAssetAtPath(path);
            if (existing != null && !(existing is T))
                throw new InvalidOperationException($"Asset at {path} is not a {typeof(T).Name}.");

            return (T)existing;
        }

        internal static Mesh BuildSandSlope()
        {
            const int columns = 64;
            const int rows = 56;
            int stride = columns + 1;
            var vertices = new Vector3[stride * (rows + 1)];
            var uvs = new Vector2[vertices.Length];
            var indices = new List<int>(columns * rows * 6);

            for (int row = 0; row <= rows; row++)
            {
                float v = (float)row / rows;
                float z = Mathf.Lerp(-12f, 12f, v);
                for (int column = 0; column <= columns; column++)
                {
                    int index = row * stride + column;
                    float u = (float)column / columns;
                    float x = Mathf.Lerp(-15f, 15f, u);
                    float dx = (x - 9.5f) / 21.5f;
                    float dz = (z + 3.5f) / 13.5f;
                    float r = Mathf.Sqrt(dx * dx + dz * dz);
                    float angle = Mathf.Atan2(dz, dx);
                    float rOrganic = r - 0.055f * Mathf.Sin(angle * 2f + 0.6f) - 0.03f * Mathf.Cos(angle * 3f - 0.5f);
                    float tShallow = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.88f, rOrganic));
                    float beachHeight = Mathf.Lerp(1.15f, -4.6f, Mathf.Pow(tShallow, 0.85f));
                    float deepDrop = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.72f, 1.06f, rOrganic));
                    float edgeDistX = (15f - Mathf.Abs(x)) / 3.8f;
                    float edgeDistZ = (12f - Mathf.Abs(z)) / 3.2f;
                    float edgeMask = Mathf.SmoothStep(0f, 1f, Mathf.Min(edgeDistX, edgeDistZ));
                    float height = Mathf.Lerp(-14f, Mathf.Lerp(beachHeight, -14f, deepDrop), edgeMask);
                    vertices[index] = new Vector3(x, height, z);
                    uvs[index] = new Vector2(u, v);
                    if (column < columns && row < rows)
                        AddQuad(indices, index, index + stride, index + stride + 1, index + 1);
                }
            }

            return CreateMesh("Coastal_SandSlope", vertices, uvs, indices);
        }

        internal static Mesh BuildReefRock(Vector3 radii, int seed)
        {
            const int slices = 32;
            const int stacks = 18;
            int southPole = 1 + (stacks - 1) * slices;
            var vertices = new Vector3[southPole + 1];
            var uvs = new Vector2[vertices.Length];
            var indices = new List<int>(6 * slices * (stacks - 1));

            vertices[0] = ShapeRock(Vector3.up, radii, seed);
            vertices[southPole] = ShapeRock(Vector3.down, radii, seed);
            uvs[0] = new Vector2(0.5f, 1f);
            uvs[southPole] = new Vector2(0.5f, 0f);
            for (int stack = 1; stack < stacks; stack++)
            {
                float polar = Mathf.PI * stack / stacks;
                float y = Mathf.Cos(polar);
                float radius = Mathf.Sin(polar);
                int ring = 1 + (stack - 1) * slices;
                for (int slice = 0; slice < slices; slice++)
                {
                    float u = (float)slice / slices;
                    float angle = 2f * Mathf.PI * u;
                    var direction = new Vector3(radius * Mathf.Cos(angle), y, radius * Mathf.Sin(angle));
                    int current = ring + slice;
                    int next = ring + (slice + 1) % slices;
                    vertices[current] = ShapeRock(direction, radii, seed);
                    uvs[current] = new Vector2(u, 1f - (float)stack / stacks);
                    if (stack == 1)
                        AddTriangle(indices, 0, next, current);
                    if (stack == stacks - 1)
                        AddTriangle(indices, current, next, southPole);
                    else
                        AddQuad(indices, current, next, next + slices, current + slices);
                }
            }

            Mesh mesh = CreateMesh("Coastal_ReefRock", vertices, uvs, indices, recalculateTangents: false);
            Vector3[] normals = mesh.normals;
            var tangents = new Vector4[vertices.Length];
            for (int i = 0; i < tangents.Length; i++)
            {
                // Longitude tangent with a stable basis at the poles.
                Vector3 tangent = Vector3.Cross(vertices[i], Vector3.up);
                if (tangent.sqrMagnitude < 1e-6f)
                    tangent = Vector3.forward;

                tangent = (tangent - normals[i] * Vector3.Dot(normals[i], tangent)).normalized;
                tangents[i] = new Vector4(tangent.x, tangent.y, tangent.z, 1f);
            }

            mesh.tangents = tangents;
            return mesh;
        }

        private static Vector3 ShapeRock(Vector3 direction, Vector3 radii, int seed)
        {
            Vector3 p = direction * 2.2f;
            float fbm = 0.57f * RockNoise(p, seed)
                + 0.29f * RockNoise(p * 2.03f, seed + 17)
                + 0.14f * RockNoise(p * 4.13f, seed + 43);
            float strata = Mathf.Sin((direction.y + direction.x * 0.16f) * 17f + fbm * 3.8f);
            float extrusion = 0.81f + 0.38f * fbm + 0.065f * strata;
            Vector3 shaped = direction * extrusion;
            shaped.x += 0.12f * direction.y;
            shaped.y = Mathf.Lerp(shaped.y, Mathf.Clamp(shaped.y, -0.92f, 0.79f), 0.58f);
            return Vector3.Scale(shaped, radii);
        }

        private static float RockNoise(Vector3 p, int seed)
        {
            int x = Mathf.FloorToInt(p.x);
            int y = Mathf.FloorToInt(p.y);
            int z = Mathf.FloorToInt(p.z);
            float u = Mathf.SmoothStep(0f, 1f, p.x - x);
            float v = Mathf.SmoothStep(0f, 1f, p.y - y);
            float w = Mathf.SmoothStep(0f, 1f, p.z - z);

            float Row(int dy, int dz) => Mathf.Lerp(RockHash(x, y + dy, z + dz, seed),
                RockHash(x + 1, y + dy, z + dz, seed), u);

            return Mathf.Lerp(Mathf.Lerp(Row(0, 0), Row(1, 0), v), Mathf.Lerp(Row(0, 1), Row(1, 1), v), w);
        }

        private static float RockHash(int x, int y, int z, int seed)
        {
            unchecked
            {
                uint hash = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791 ^ seed * 1640531527);
                hash = (hash ^ (hash >> 16)) * 0x7feb352du;
                hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
                return ((hash ^ (hash >> 16)) & 0x00ffffffu) / 16777215f;
            }
        }

        internal static Mesh BuildLighthouseBody()
        {
            var geometry = new LighthouseGeometry();
            geometry.AddFrustum(Vector2.zero, -0.3f, 0.38f, 1.46f, 1.37f, 32);
            geometry.AddFrustum(Vector2.zero, 0.36f, 7.22f, 1.24f, 0.79f, 32);
            geometry.AddFrustum(Vector2.zero, 7.20f, 7.47f, 0.81f, 1.24f, 32);
            geometry.AddFrustum(Vector2.zero, 7.45f, 7.64f, 1.24f, 1.24f, 32);
            geometry.AddFrustum(Vector2.zero, 8.94f, 9.18f, 1.00f, 0.93f, 24);
            geometry.AddFrustum(Vector2.zero, 9.16f, 9.95f, 0.94f, 0.10f, 24);

            const int posts = 12;
            for (int i = 0; i < posts; i++)
            {
                float angle = (2f * Mathf.PI / posts) * i;
                Vector2 center = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 1.12f;
                geometry.AddFrustum(center, 7.6f, 8.25f, 0.039f, 0.039f, 6);
            }

            geometry.AddRailing(8.20f, 1.12f, 0.031f, 32);
            return geometry.Create("Coastal_LighthouseBody");
        }

        internal static Mesh BuildLighthouseLantern()
        {
            var geometry = new LighthouseGeometry();
            geometry.AddFrustum(Vector2.zero, 7.61f, 8.96f, 0.68f, 0.62f, 16);
            return geometry.Create("Coastal_LighthouseLantern");
        }

        private sealed class LighthouseGeometry
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<Vector2> uvs = new List<Vector2>();
            private readonly List<int> indices = new List<int>();

            public void AddFrustum(Vector2 center, float bottom, float top, float baseRadius, float topRadius, int segments)
            {
                int start = vertices.Count;
                AddSideRing(center, top, topRadius, segments, 1f);
                AddSideRing(center, bottom, baseRadius, segments, 0f);
                JoinSideRings(start, start + segments, segments);

                // Cap vertices are separate so the stone ledges keep their hard edges.
                AddCap(center, top, topRadius, segments, true);
                AddCap(center, bottom, baseRadius, segments, false);
            }

            public void AddRailing(float height, float radius, float thickness, int segments)
            {
                int start = vertices.Count;
                AddSideRing(Vector2.zero, height + thickness, radius + thickness, segments, 1f);
                AddSideRing(Vector2.zero, height - thickness, radius + thickness, segments, 0f);
                AddSideRing(Vector2.zero, height - thickness, radius - thickness, segments, 1f);
                AddSideRing(Vector2.zero, height + thickness, radius - thickness, segments, 0f);
                for (int ring = 0; ring < 4; ring++)
                    JoinSideRings(start + ring * segments, start + ((ring + 1) % 4) * segments, segments);
            }

            private void JoinSideRings(int first, int second, int segments)
            {
                for (int i = 0; i < segments; i++)
                {
                    int next = (i + 1) % segments;
                    AddQuad(indices, first + i, first + next, second + next, second + i);
                }
            }

            private void AddSideRing(Vector2 center, float y, float radius, int segments, float v)
            {
                for (int i = 0; i < segments; i++)
                {
                    float u = (float)i / segments;
                    Vector2 circle = CirclePoint(u);
                    vertices.Add(new Vector3(center.x + circle.x * radius, y, center.y + circle.y * radius));
                    uvs.Add(new Vector2(u, v));
                }
            }

            private void AddCap(Vector2 center, float y, float radius, int segments, bool facesUp)
            {
                int start = vertices.Count;
                vertices.Add(new Vector3(center.x, y, center.y));
                uvs.Add(Vector2.one * 0.5f);
                for (int i = 0; i < segments; i++)
                {
                    Vector2 circle = CirclePoint((float)i / segments);
                    vertices.Add(new Vector3(center.x + circle.x * radius, y, center.y + circle.y * radius));
                    uvs.Add(circle * 0.5f + Vector2.one * 0.5f);
                    int current = start + 1 + i;
                    int next = start + 1 + (i + 1) % segments;
                    AddTriangle(indices, start, facesUp ? next : current, facesUp ? current : next);
                }
            }

            private static Vector2 CirclePoint(float fraction)
            {
                float angle = fraction * 2f * Mathf.PI;
                return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }

            public Mesh Create(string name)
            {
                return CreateMesh(name, vertices.ToArray(), uvs.ToArray(), indices);
            }
        }

        private static void AddQuad(List<int> indices, int a, int b, int c, int d)
        {
            AddTriangle(indices, a, b, c);
            AddTriangle(indices, a, c, d);
        }

        private static void AddTriangle(List<int> indices, int a, int b, int c)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        private static Mesh CreateMesh(string name, Vector3[] vertices, Vector2[] uvs, List<int> indices,
            bool recalculateTangents = true)
        {
            var mesh = new Mesh { name = name, vertices = vertices, uv = uvs };
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals();
            if (recalculateTangents)
                mesh.RecalculateTangents();

            return mesh;
        }
    }
}
