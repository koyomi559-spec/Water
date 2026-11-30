using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Water.Editor
{
    public static class OceanFoamTextureGenerator
    {
        private const string DefaultAssetPath = "Assets/Shader/Textures/OceanFoamDetail.png";

        public static Texture2D GenerateSeamlessFoamTexture(int size = 512, int seed = 2026)
        {
            size = Mathf.Clamp(size, 32, 1024);

            var random = new System.Random(seed);
            var warpNoiseX = new PeriodicFbm(6, 3, random);
            var warpNoiseY = new PeriodicFbm(6, 3, random);
            var clumpNoise = new PeriodicFbm(5, 4, random);
            var fineNoise = new PeriodicFbm(18, 3, random);
            var largePores = new PeriodicCells(9, random);
            var mediumPores = new PeriodicCells(19, random);
            var bubbles = new PeriodicCells(42, random);
            var microBubbles = new PeriodicCells(84, random);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;

                    // Multi-octave periodic domain warp breaks all Cartesian lattice alignment.
                    float warpU = (warpNoiseX.Sample(u, v) - 0.5f) * 0.14f;
                    float warpV = (warpNoiseY.Sample(u, v) - 0.5f) * 0.14f;
                    float wu = u + warpU;
                    float wv = v + warpV;

                    // Organic sea foam: frothy FBM patches punched by irregular rounded bubble cavities + wispy lace.
                    Vector2 largeD = largePores.GetDistances(wu, wv);
                    Vector2 medD = mediumPores.GetDistances(wu + 0.37f, wv + 0.61f);
                    float largeWall = SmoothRange(0.18f, 0.62f, largeD.x);
                    float medWall = SmoothRange(0.15f, 0.58f, medD.x);
                    float largeLace = 1f - SmoothRange(0.02f, 0.28f, largeD.y - largeD.x);
                    float medLace = 1f - SmoothRange(0.02f, 0.24f, medD.y - medD.x);

                    float clump = clumpNoise.Sample(wu, wv);
                    float detail = fineNoise.Sample(wu + warpU * 0.5f, wv + warpV * 0.5f);
                    float frothyPores = largeWall * 0.60f + medWall * 0.40f;
                    float wispyWeb = Mathf.Max(largeLace * 0.80f, medLace * 0.72f);
                    float combined = frothyPores * (0.45f + 0.55f * clump) + wispyWeb * (0.35f + 0.35f * detail);
                    float web = Mathf.Clamp01((combined - 0.18f) / 0.82f);

                    float bubble = 1f - SmoothRange(0.10f, 0.48f, bubbles.GetDistances(wu, wv).x);
                    float microBubble = 1f - SmoothRange(0.06f, 0.44f, microBubbles.GetDistances(u, v).x);
                    float grains = Mathf.Clamp01((bubble * 0.55f + microBubble * 0.45f + detail * 0.25f - 0.12f) / 0.84f);
                    float preview = Mathf.Clamp01(web * 0.72f + grains * 0.28f);
                    pixels[y * size + x] = new Color32(ToByte(web), ToByte(grains), ToByte(preview), 255);
                }
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true, linear: true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear
            };
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(updateMipmaps: true);
                return texture;
            }
            catch
            {
                Object.DestroyImmediate(texture);
                throw;
            }
        }

        public static string GenerateAndImportDefaultAsset(string assetPath = DefaultAssetPath, int size = 512,
            int seed = 2026)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                throw new ArgumentException("Provide a PNG path under Assets.", nameof(assetPath));
            }

            assetPath = assetPath.Replace('\\', '/');
            string assetsDirectory = Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(assetsDirectory, "..", assetPath));
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal)
                || !fullPath.StartsWith(assetsDirectory, StringComparison.Ordinal)
                || !string.Equals(Path.GetExtension(fullPath), ".png", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Provide a PNG path under Assets.", nameof(assetPath));
            }

            assetPath = "Assets/" + fullPath.Substring(assetsDirectory.Length).Replace('\\', '/');
            Texture2D texture = GenerateSeamlessFoamTexture(size, seed);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                File.WriteAllBytes(fullPath, texture.EncodeToPNG());
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                if (!(AssetImporter.GetAtPath(assetPath) is TextureImporter importer))
                {
                    throw new InvalidOperationException($"Could not import the foam texture at {assetPath}.");
                }

                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.mipmapEnabled = true;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 4;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.maxTextureSize = texture.width;
                importer.SaveAndReimport();
                return assetPath;
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        [MenuItem("Tools/Water/Generate Procedural Foam Detail Texture")]
        private static void GenerateFromMenu()
        {
            string path = GenerateAndImportDefaultAsset();
            Debug.Log($"Generated the seamless ocean foam detail texture at {path}.");
        }

        private static float SmoothRange(float low, float high, float value) =>
            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(low, high, value));

        private static byte ToByte(float value) => (byte)Mathf.RoundToInt(value * 255f);

        private sealed class PeriodicFbm
        {
            private readonly int octaves;
            private readonly float[][] grids;
            private readonly int[] freqs;

            public PeriodicFbm(int baseFreq, int octaves, System.Random random)
            {
                this.octaves = octaves;
                grids = new float[octaves][];
                freqs = new int[octaves];
                for (int o = 0; o < octaves; o++)
                {
                    int freq = baseFreq << o;
                    freqs[o] = freq;
                    var grid = new float[freq * freq];
                    for (int i = 0; i < grid.Length; i++)
                        grid[i] = (float)random.NextDouble();
                    grids[o] = grid;
                }
            }

            public float Sample(float u, float v)
            {
                float sum = 0f;
                float amp = 0.5f;
                float norm = 0f;
                for (int o = 0; o < octaves; o++)
                {
                    int freq = freqs[o];
                    float[] grid = grids[o];
                    float gx = Mathf.Repeat(u, 1f) * freq;
                    float gy = Mathf.Repeat(v, 1f) * freq;
                    int x0 = Mathf.FloorToInt(gx);
                    int y0 = Mathf.FloorToInt(gy);
                    int x1 = (x0 + 1) % freq;
                    int y1 = (y0 + 1) % freq;
                    float fx = gx - x0;
                    float fy = gy - y0;
                    fx = fx * fx * (3f - 2f * fx);
                    fy = fy * fy * (3f - 2f * fy);
                    float a = Mathf.Lerp(grid[y0 * freq + x0], grid[y0 * freq + x1], fx);
                    float b = Mathf.Lerp(grid[y1 * freq + x0], grid[y1 * freq + x1], fx);
                    sum += Mathf.Lerp(a, b, fy) * amp;
                    norm += amp;
                    amp *= 0.5f;
                }
                return norm > 0f ? sum / norm : 0f;
            }
        }

        private sealed class PeriodicCells
        {
            private readonly int count;
            private readonly Vector2[] points;

            public PeriodicCells(int count, System.Random random)
            {
                this.count = count;
                points = new Vector2[count * count];
                for (int i = 0; i < points.Length; i++)
                {
                    points[i] = new Vector2(
                        (float)random.NextDouble(),
                        (float)random.NextDouble());
                }
            }

            public Vector2 GetDistances(float u, float v)
            {
                float gridX = Mathf.Repeat(u, 1f) * count;
                float gridY = Mathf.Repeat(v, 1f) * count;
                int cellX = Mathf.FloorToInt(gridX);
                int cellY = Mathf.FloorToInt(gridY);
                float localX = gridX - cellX;
                float localY = gridY - cellY;
                float nearest = float.PositiveInfinity;
                float second = float.PositiveInfinity;

                // Wrap cell indices, but measure to their unwrapped images around the sample.
                // With bounded jitter the 5x5 neighborhood covers both nearest points.
                for (int dy = -2; dy <= 2; dy++)
                {
                    int row = ((cellY + dy + count) % count) * count;
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int column = (cellX + dx + count) % count;
                        Vector2 point = points[row + column];
                        float deltaX = dx + point.x - localX;
                        float deltaY = dy + point.y - localY;
                        float squaredDistance = deltaX * deltaX + deltaY * deltaY;
                        if (squaredDistance < nearest)
                        {
                            second = nearest;
                            nearest = squaredDistance;
                        }
                        else if (squaredDistance < second)
                        {
                            second = squaredDistance;
                        }
                    }
                }

                return new Vector2(Mathf.Sqrt(nearest), Mathf.Sqrt(second));
            }
        }
    }
}
