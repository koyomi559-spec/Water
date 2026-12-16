using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public sealed class OceanMotionVectorsRendererFeature : ScriptableRendererFeature
    {
        internal const string ShaderName = "Hidden/Water/Ocean Motion Vectors";
        internal static readonly FieldInfo MotionVectorColorField = typeof(UniversalRenderer).GetField(
            "m_MotionVectorColor", BindingFlags.Instance | BindingFlags.NonPublic);

        [SerializeField] private Shader motionVectorShader;
        [SerializeField] private RenderPassEvent passEvent = RenderPassEvent.AfterRenderingTransparents;

        private Material motionVectorMaterial;
        private OceanMotionVectorPass pass;

        public override void Create()
        {
            Shader shader = motionVectorShader != null ? motionVectorShader : Shader.Find(ShaderName);
            if (motionVectorMaterial == null || motionVectorMaterial.shader != shader)
            {
                CoreUtils.Destroy(motionVectorMaterial);
                motionVectorMaterial = shader != null ? new Material(shader) { hideFlags = HideFlags.HideAndDontSave } : null;
                pass = null;
            }

            if (motionVectorMaterial != null)
            {
                pass ??= new OceanMotionVectorPass(motionVectorMaterial);
                pass.renderPassEvent = passEvent;
            }
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (pass == null || motionVectorMaterial == null || OceanPlanarReflection.IsRenderingPlanarReflection)
                return;

            CameraType cameraType = renderingData.cameraData.cameraType;
            if (cameraType == CameraType.Preview || cameraType == CameraType.Reflection
                || FFTOceanSurface.ActiveSurfaces.Count == 0)
                return;

            pass.renderPassEvent = passEvent;
            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(motionVectorMaterial);
            motionVectorMaterial = null;
            pass = null;
        }

        private sealed class OceanMotionVectorPass : ScriptableRenderPass
        {
            private static readonly int DynamicWaveHeightStrengthId = Shader.PropertyToID("_DynamicWaveHeightStrength");
            private readonly Material material;

            public OceanMotionVectorPass(Material material)
            {
                this.material = material;
                profilingSampler = new ProfilingSampler("Ocean Motion Vectors");
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                ref CameraData cameraData = ref renderingData.cameraData;
                if (!(cameraData.renderer is UniversalRenderer universalRenderer))
                    return;

                RTHandle motionVectorColor = MotionVectorColorField?.GetValue(universalRenderer) as RTHandle;
                RTHandle depthTarget = universalRenderer.cameraDepthTargetHandle;
                RTHandle colorTarget = universalRenderer.cameraColorTargetHandle;
                RenderTextureDescriptor descriptor = cameraData.cameraTargetDescriptor;
                if (motionVectorColor?.rt == null || depthTarget == null || colorTarget == null
                    || descriptor.msaaSamples != 1 || motionVectorColor.rt.width != descriptor.width
                    || motionVectorColor.rt.height != descriptor.height)
                    return;

                CommandBuffer cmd = CommandBufferPool.Get("Ocean Motion Vectors");
                try
                {
                    using (new ProfilingScope(cmd, profilingSampler))
                    {
                        // The camera depth attachment is loaded again when restoring the camera targets.
                        cmd.SetRenderTarget(motionVectorColor, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                            depthTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);

                        var surfaces = FFTOceanSurface.ActiveSurfaces;
                        int cullingMask = cameraData.camera.cullingMask;
                        for (int i = 0; i < surfaces.Count; i++)
                        {
                            FFTOceanSurface surface = surfaces[i];
                            if (surface == null || !surface.isActiveAndEnabled || !surface.HasOceanMesh)
                                continue;

                            MeshRenderer renderer = surface.CachedMeshRenderer;
                            if (renderer != null && renderer.enabled && (cullingMask & (1 << renderer.gameObject.layer)) != 0)
                            {
                                // 同步主水体材质的 _DynamicWaveHeightStrength，确保 ZTest LEqual 与前向 Pass 顶点高度一致（C-08）。
                                Material surfaceMat = renderer.sharedMaterial;
                                float dynHeightStrength = surfaceMat != null && surfaceMat.HasProperty(DynamicWaveHeightStrengthId)
                                    ? surfaceMat.GetFloat(DynamicWaveHeightStrengthId)
                                    : 1f;
                                cmd.SetGlobalFloat(DynamicWaveHeightStrengthId, dynHeightStrength);
                                cmd.DrawRenderer(renderer, material, 0, 0);
                            }
                        }

                        cmd.SetRenderTarget(colorTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                            depthTarget, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    }

                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                }
            }
        }
    }
}
