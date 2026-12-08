using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Water.Ocean
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class OceanCoastalFieldBaker : MonoBehaviour
    {
        private const int Resolution = 512;
        private const int ThreadGroupSize = 8;
        private const GraphicsFormat HeightFormat = GraphicsFormat.R32_SFloat;
        private const GraphicsFormat SeedFormat = GraphicsFormat.R32G32B32A32_SFloat;
        private const GraphicsFormat FieldFormat = GraphicsFormat.R16G16B16A16_SFloat;

        private static readonly int FieldId = Shader.PropertyToID("_OceanCoastalFieldTex");
        private static readonly int BoundsId = Shader.PropertyToID("_OceanCoastalFieldBounds");
        private static readonly int FieldParamsId = Shader.PropertyToID("_OceanCoastalFieldParams");
        private static readonly int WaveParamsId = Shader.PropertyToID("_OceanCoastalWaveParams");
        private static readonly int ViewProjectionId = Shader.PropertyToID("_OceanCoastalBakeViewProjection");
        private static readonly int TerrainHeightId = Shader.PropertyToID("_TerrainHeight");
        private static readonly int SeedsInId = Shader.PropertyToID("_SeedsIn");
        private static readonly int SeedsOutId = Shader.PropertyToID("_SeedsOut");
        private static readonly int ResolutionId = Shader.PropertyToID("_Resolution");
        private static readonly int JumpStepId = Shader.PropertyToID("_JumpStep");
        private static readonly int WaterLevelId = Shader.PropertyToID("_WaterLevel");
        private static readonly int MetersPerTexelId = Shader.PropertyToID("_MetersPerTexel");

        [SerializeField] private Shader heightBakeShader;
        [SerializeField] private ComputeShader coastalFieldCompute;
        [SerializeField] private Transform targetRoot;
        [SerializeField] private Vector2 domainCenterXZ = new Vector2(32f, 42f);
        [SerializeField, Range(1f, 4096f)] private float domainSizeMeters = 256f;
        [SerializeField] private float waterLevel = 0f;
        [SerializeField, Min(0.01f)] private float maxDepth = 18f;
        [SerializeField, Min(0f)] private float breakerStrength = 1f;
        [SerializeField, Min(0f)] private float swashStrength = 1f;
        [SerializeField, Min(0.1f)] private float breakerWavelength = 14f;
        [SerializeField, Min(0f)] private float breakerSpeed = 3.8f;
        [SerializeField, Min(0f)] private float breakerHeight = 0.55f;
        [SerializeField, Min(0.01f)] private float shoreDampDepth = 6f;
        [SerializeField] private bool enableCoastalField = true;

        private RenderTexture fieldTexture;
        private bool bakeRequested;

        private void OnEnable() => BakeNow();
        private void OnDisable() => ClearGlobals();
        private void OnDestroy() => ClearGlobals();
        private void OnValidate() => bakeRequested = true;

        private void Update()
        {
            if (bakeRequested)
                BakeNow();
        }

        [ContextMenu("Bake Coastal Field")]
        private void BakeFromInspector() => BakeNow();

        public bool BakeNow()
        {
            bakeRequested = false;
            if (!CanBake())
            {
                ClearGlobals();
                return false;
            }

            float size = Mathf.Clamp(domainSizeMeters, 1f, 4096f);
            float depth = Mathf.Max(0.01f, maxDepth);
            Vector2 minXZ = domainCenterXZ - Vector2.one * (size * 0.5f);
            List<MeshRenderer> renderers = CollectRenderers(minXZ, size);

            RenderTexture next = new RenderTexture(CreateDescriptor(FieldFormat, true))
            {
                name = "_OceanCoastalFieldTex",
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            try
            {
                if (!next.Create())
                {
                    ClearGlobals();
                    return false;
                }

                ExecuteBake(renderers, size, depth, next);
                ClearGlobals();
                fieldTexture = next;
                next = null;

                Shader.SetGlobalTexture(FieldId, fieldTexture);
                Shader.SetGlobalVector(BoundsId, new Vector4(minXZ.x, minXZ.y, 1f / size, 1f / size));
                Shader.SetGlobalVector(WaveParamsId, new Vector4(breakerWavelength, breakerSpeed,
                    breakerHeight, shoreDampDepth));
                Shader.SetGlobalVector(FieldParamsId, new Vector4(1f, depth, breakerStrength, swashStrength));
                return true;
            }
            finally
            {
                ReleaseFieldTexture(next);
            }
        }

        public void ClearGlobals()
        {
            if (fieldTexture != null && Shader.GetGlobalTexture(FieldId) == fieldTexture)
            {
                Shader.SetGlobalVector(FieldParamsId, Vector4.zero);
                Shader.SetGlobalTexture(FieldId, Texture2D.blackTexture);
                Shader.SetGlobalVector(BoundsId, Vector4.zero);
                Shader.SetGlobalVector(WaveParamsId, Vector4.zero);
            }

            ReleaseFieldTexture(fieldTexture);
            fieldTexture = null;
        }

        private bool CanBake()
        {
            return enableCoastalField && isActiveAndEnabled && gameObject.scene.IsValid()
                && (!Application.isPlaying || Application.IsPlaying(gameObject))
                && heightBakeShader != null && heightBakeShader.isSupported && coastalFieldCompute != null
                && SystemInfo.supportsComputeShaders
                && SystemInfo.IsFormatSupported(HeightFormat, FormatUsage.Render)
                && SystemInfo.IsFormatSupported(HeightFormat, FormatUsage.Sample)
                && SystemInfo.IsFormatSupported(SeedFormat, FormatUsage.LoadStore)
                && SystemInfo.IsFormatSupported(FieldFormat, FormatUsage.LoadStore)
                && SystemInfo.IsFormatSupported(FieldFormat, FormatUsage.Linear);
        }

        private List<MeshRenderer> CollectRenderers(Vector2 minXZ, float size)
        {
            var candidates = new List<MeshRenderer>();
            if (targetRoot != null)
                targetRoot.GetComponentsInChildren(false, candidates);
            else
            {
                foreach (GameObject sceneRoot in gameObject.scene.GetRootGameObjects())
                    candidates.AddRange(sceneRoot.GetComponentsInChildren<MeshRenderer>());
            }

            var renderers = new List<MeshRenderer>();
            int waterLayer = LayerMask.NameToLayer("Water");
            Vector2 maxXZ = minXZ + Vector2.one * size;
            foreach (MeshRenderer renderer in candidates)
            {
                if (!renderer.enabled || renderer.forceRenderingOff || (targetRoot == null && !renderer.gameObject.isStatic)
                    || renderer.gameObject.layer == waterLayer
                    || renderer.GetComponentInParent<FFTOceanSurface>() != null
                    || renderer.GetComponentInParent<OceanBuoyancy>() != null
                    || !renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                    continue;

                Bounds bounds = renderer.bounds;
                if (bounds.max.x >= minXZ.x && bounds.min.x <= maxXZ.x
                    && bounds.max.z >= minXZ.y && bounds.min.z <= maxXZ.y)
                    renderers.Add(renderer);
            }
            return renderers;
        }

        private void ExecuteBake(List<MeshRenderer> renderers, float size, float depth, RenderTexture output)
        {
            RenderTexture height = null;
            RenderTexture seedsA = null;
            RenderTexture seedsB = null;
            Material material = null;
            RenderTexture previousTarget = RenderTexture.active;
            try
            {
                height = RenderTexture.GetTemporary(CreateDescriptor(HeightFormat, false, 24));
                seedsA = RenderTexture.GetTemporary(CreateDescriptor(SeedFormat, true));
                seedsB = RenderTexture.GetTemporary(CreateDescriptor(SeedFormat, true));
                height.Create();
                seedsA.Create();
                seedsB.Create();
                material = new Material(heightBakeShader) { hideFlags = HideFlags.HideAndDontSave };

                using var commands = new CommandBuffer { name = "Bake Ocean Coastal Field" };
                RasterizeHeight(commands, renderers, size, depth, height, material);
                DispatchJfa(commands, height, seedsA, seedsB, output, size);
                Graphics.ExecuteCommandBuffer(commands);
            }
            finally
            {
                RenderTexture.active = previousTarget;
                if (height != null)
                    RenderTexture.ReleaseTemporary(height);
                if (seedsA != null)
                    RenderTexture.ReleaseTemporary(seedsA);
                if (seedsB != null)
                    RenderTexture.ReleaseTemporary(seedsB);
                DestroyTransient(material);
            }
        }

        private void RasterizeHeight(CommandBuffer commands, List<MeshRenderer> renderers,
            float size, float depth, RenderTexture height, Material material)
        {
            float deepHeight = waterLevel - depth;
            float lowest = deepHeight;
            float highest = waterLevel;
            foreach (MeshRenderer renderer in renderers)
            {
                lowest = Mathf.Min(lowest, renderer.bounds.min.y);
                highest = Mathf.Max(highest, renderer.bounds.max.y);
            }

            float halfSize = size * 0.5f;
            Vector3 eye = new Vector3(domainCenterXZ.x, highest + 1f, domainCenterXZ.y);
            Matrix4x4 pose = Matrix4x4.TRS(eye, Quaternion.LookRotation(Vector3.down, Vector3.forward), Vector3.one);
            Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * pose.inverse;
            Matrix4x4 projection = Matrix4x4.Ortho(-halfSize, halfSize, -halfSize, halfSize, 0.1f, eye.y - lowest + 1f);
            Matrix4x4 gpuProjection = GL.GetGPUProjectionMatrix(projection, true);

            commands.SetRenderTarget(height);
            commands.ClearRenderTarget(true, true, new Color(deepHeight, 0f, 0f, 0f));
            commands.SetViewProjectionMatrices(view, projection);
            // An explicit GPU matrix keeps the standalone draw independent of SRP camera globals.
            material.SetMatrix(ViewProjectionId, gpuProjection * view);
            foreach (MeshRenderer renderer in renderers)
            {
                int submeshCount = renderer.GetComponent<MeshFilter>().sharedMesh.subMeshCount;
                for (int submesh = 0; submesh < submeshCount; submesh++)
                    commands.DrawRenderer(renderer, material, submesh, 0);
            }

            // Unbind the height attachment before the first compute kernel reads it.
            commands.SetRenderTarget(BuiltinRenderTextureType.None);
        }

        private void DispatchJfa(CommandBuffer commands, RenderTexture height, RenderTexture seedsA,
            RenderTexture seedsB, RenderTexture output, float size)
        {
            ComputeShader compute = coastalFieldCompute;
            int init = compute.FindKernel("CS_InitJFA");
            int step = compute.FindKernel("CS_StepJFA");
            int finalize = compute.FindKernel("CS_FinalizeCoastalField");
            const int groups = Resolution / ThreadGroupSize;

            commands.SetComputeIntParam(compute, ResolutionId, Resolution);
            commands.SetComputeFloatParam(compute, WaterLevelId, waterLevel);
            commands.SetComputeFloatParam(compute, MetersPerTexelId, size / Resolution);

            commands.SetComputeTextureParam(compute, init, TerrainHeightId, height);
            commands.SetComputeTextureParam(compute, init, SeedsOutId, seedsA);
            commands.DispatchCompute(compute, init, groups, groups, 1);

            for (int jump = Resolution / 2; jump > 0; jump /= 2)
            {
                commands.SetComputeIntParam(compute, JumpStepId, jump);
                commands.SetComputeTextureParam(compute, step, SeedsInId, seedsA);
                commands.SetComputeTextureParam(compute, step, SeedsOutId, seedsB);
                commands.DispatchCompute(compute, step, groups, groups, 1);
                (seedsA, seedsB) = (seedsB, seedsA);
            }

            commands.SetComputeTextureParam(compute, finalize, TerrainHeightId, height);
            commands.SetComputeTextureParam(compute, finalize, SeedsInId, seedsA);
            commands.SetComputeTextureParam(compute, finalize, FieldId, output);
            commands.DispatchCompute(compute, finalize, groups, groups, 1);
        }

        private static RenderTextureDescriptor CreateDescriptor(GraphicsFormat format, bool randomWrite, int depthBits = 0)
        {
            return new RenderTextureDescriptor(Resolution, Resolution, format, depthBits)
            {
                enableRandomWrite = randomWrite,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
        }

        private static void ReleaseFieldTexture(RenderTexture texture)
        {
            if (texture == null)
                return;

            texture.Release();
            DestroyTransient(texture);
        }

        private static void DestroyTransient(Object resource)
        {
            if (resource == null)
                return;

            if (Application.isPlaying)
                Destroy(resource);
            else
                DestroyImmediate(resource);
        }
    }
}
