using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public sealed class OceanSSRRendererFeature : ScriptableRendererFeature
    {
        private const GraphicsFormat DepthFormat = GraphicsFormat.R32_SFloat;
        private const GraphicsFormat ColorFormat = GraphicsFormat.R16G16B16A16_SFloat;
        private static readonly int ParamsId = Shader.PropertyToID("_OceanSSRParams");
        private static readonly int HiZSizeId = Shader.PropertyToID("_OceanSSRHiZSize");
        private static readonly int FullSizeId = Shader.PropertyToID("_OceanSSRFullSize");
        private static readonly int HiZTextureId = Shader.PropertyToID("_OceanHiZDepthTex");
        private static readonly int ColorTextureId = Shader.PropertyToID("_OceanSSRColorTex");
        private static readonly int ProbeWeightId = Shader.PropertyToID("_OceanLocalProbeWeight");

        [SerializeField] private ComputeShader pyramidCompute;
        [SerializeField] private RenderPassEvent passEvent =
            (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 1);
        [SerializeField, Range(1, 5)] private int colorMipCount = 5;
        [SerializeField, Range(1, 8)] private int maxHiZMipCount = 8;

        private PyramidPass pass;

        internal int ActiveCameraCacheCount => pass != null ? pass.ActiveCameraCount : 0;

        public static Vector2Int ComputeHalfResolution(int fullWidth, int fullHeight) =>
            ComputeMipSize(fullWidth, fullHeight, 1);

        public static int ComputeHiZMipCount(int halfWidth, int halfHeight, int maxMipCount = 8)
        {
            int largestDimension = Mathf.Max(halfWidth, halfHeight);
            int mipLimit = Mathf.Max(1, maxMipCount);
            int count = 1;
            while (largestDimension > 1 && count < mipLimit)
            {
                largestDimension >>= 1;
                ++count;
            }
            return count;
        }

        public static Vector2Int ComputeMipSize(int baseWidth, int baseHeight, int mipLevel)
        {
            int shift = Mathf.Clamp(mipLevel, 0, 30);
            return new Vector2Int(Mathf.Max(1, baseWidth >> shift), Mathf.Max(1, baseHeight >> shift));
        }

        public override void Create()
        {
#if UNITY_EDITOR
            if (pyramidCompute == null)
                pyramidCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Assets/Shader/OceanSSRPyramid.compute");
#endif
            pass ??= new PyramidPass(this);
            pass.renderPassEvent = passEvent;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            ref CameraData data = ref renderingData.cameraData;
            Camera camera = data.camera;
            if (OceanPlanarReflection.IsRenderingPlanarReflection || data.renderType == CameraRenderType.Overlay
                || camera == null || camera.orthographic || data.cameraType == CameraType.Preview
                || data.cameraType == CameraType.Reflection || data.xrRendering
                || data.cameraTargetDescriptor.dimension != TextureDimension.Tex2D
                || data.cameraTargetDescriptor.useDynamicScale
                || pass == null || pyramidCompute == null || !SystemInfo.supportsComputeShaders
                || (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0
                || !SystemInfo.IsFormatSupported(DepthFormat, FormatUsage.LoadStore)
                || !SystemInfo.IsFormatSupported(ColorFormat, FormatUsage.LoadStore))
            {
                Shader.SetGlobalVector(ParamsId, Vector4.zero);
                Shader.SetGlobalFloat(ProbeWeightId, 0f);
                return;
            }

            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing)
        {
            pass?.Release();
            pass = null;
            Shader.SetGlobalVector(ParamsId, Vector4.zero);
            Shader.SetGlobalVector(HiZSizeId, Vector4.zero);
            Shader.SetGlobalVector(FullSizeId, Vector4.zero);
            Shader.SetGlobalFloat(ProbeWeightId, 0f);
            Shader.SetGlobalTexture(HiZTextureId, null);
            Shader.SetGlobalTexture(ColorTextureId, null);
        }

        private sealed class CameraPyramids
        {
            public RTHandle HiZDepth;
            public RTHandle HiZScratch;
            public RTHandle ColorPyramid;
            public RTHandle ColorScratch;

            public void Allocate(Vector2Int halfSize, int depthMips, int colorMips)
            {
                Vector2Int scratchSize = ComputeHalfResolution(halfSize.x, halfSize.y);
                AllocateTexture(ref HiZDepth, halfSize, depthMips, DepthFormat, FilterMode.Point, "Ocean SSR Hi-Z");
                AllocateTexture(ref HiZScratch, scratchSize, 1, DepthFormat, FilterMode.Point, "Ocean SSR Hi-Z Scratch");
                AllocateTexture(ref ColorPyramid, halfSize, colorMips, ColorFormat, FilterMode.Trilinear, "Ocean SSR Color");
                AllocateTexture(ref ColorScratch, scratchSize, 1, ColorFormat, FilterMode.Point, "Ocean SSR Color Scratch");
            }

            public void Release()
            {
                HiZDepth?.Release();
                HiZScratch?.Release();
                ColorPyramid?.Release();
                ColorScratch?.Release();
            }

            private static void AllocateTexture(ref RTHandle texture, Vector2Int size, int mips,
                GraphicsFormat format, FilterMode filter, string name)
            {
                var descriptor = new RenderTextureDescriptor(size.x, size.y, format, 0)
                {
                    enableRandomWrite = true,
                    useMipMap = mips > 1,
                    autoGenerateMips = false,
                    mipCount = mips
                };
                RenderingUtils.ReAllocateIfNeeded(ref texture, descriptor, filter, TextureWrapMode.Clamp, name: name);
            }
        }

        private sealed class PyramidPass : ScriptableRenderPass
        {
            private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            private static readonly FieldInfo UniversalDepthTextureField = typeof(UniversalRenderer)
                .GetField("m_DepthTexture", PrivateInstance);
            private static readonly FieldInfo UniversalOpaqueColorField = typeof(UniversalRenderer)
                .GetField("m_OpaqueColor", PrivateInstance);
            private static readonly int CameraDepthId = Shader.PropertyToID("_CameraDepthTexture");
            private static readonly int CameraOpaqueId = Shader.PropertyToID("_CameraOpaqueTexture");
            private static readonly int HiZSrcId = Shader.PropertyToID("_HiZSrc");
            private static readonly int HiZDstId = Shader.PropertyToID("_HiZDst");
            private static readonly int ColorSrcId = Shader.PropertyToID("_ColorSrc");
            private static readonly int ColorDstId = Shader.PropertyToID("_ColorDst");
            private static readonly int DepthSizesId = Shader.PropertyToID("_SSRDepthSizes");
            private static readonly int ColorSizesId = Shader.PropertyToID("_SSRColorSizes");
            private static readonly int ColorTexelSizeId = Shader.PropertyToID("_SSRColorTexelSize");
            private static readonly int SrcMipId = Shader.PropertyToID("_SSRSrcMip");
            private static readonly int ReversedZId = Shader.PropertyToID("_SSRReversedZ");
            private static readonly ProfilingSampler Profile = new ProfilingSampler("Ocean SSR Pyramids");

            private readonly OceanSSRRendererFeature feature;
            private readonly Dictionary<Camera, CameraPyramids> cameras = new Dictionary<Camera, CameraPyramids>();
            private readonly List<Camera> expiredCameras = new List<Camera>();

            internal int ActiveCameraCount => cameras.Count;
            private readonly int[] sizes = new int[4];
            private ComputeShader kernelSource;
            private int buildDepthKernel, downsampleDepthKernel, buildColorKernel, downsampleColorKernel;
            private ReflectionProbe[] localProbes;
            private float nextProbeRefresh;

            public PyramidPass(OceanSSRRendererFeature feature)
            {
                this.feature = feature;
                ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                ComputeShader compute = feature.pyramidCompute;
                if (kernelSource != compute)
                {
                    buildDepthKernel = compute.FindKernel("CS_BuildHiZFromDepth");
                    downsampleDepthKernel = compute.FindKernel("CS_DownsampleHiZ");
                    buildColorKernel = compute.FindKernel("CS_BuildColorMip0");
                    downsampleColorKernel = compute.FindKernel("CS_DownsampleColor");
                    kernelSource = compute;
                }

                CameraData data = renderingData.cameraData;
                var universalRenderer = data.renderer as UniversalRenderer;
                var depthHandle = universalRenderer != null
                    ? UniversalDepthTextureField?.GetValue(universalRenderer) as RTHandle
                    : null;
                var opaqueHandle = universalRenderer != null
                    ? UniversalOpaqueColorField?.GetValue(universalRenderer) as RTHandle
                    : null;

                CommandBuffer cmd = CommandBufferPool.Get();
                try
                {
                    using (new ProfilingScope(cmd, Profile))
                    {
                        if (depthHandle == null || depthHandle.rt == null || opaqueHandle == null || opaqueHandle.rt == null)
                        {
                            cmd.SetGlobalVector(ParamsId, Vector4.zero);
                            cmd.SetGlobalFloat(ProbeWeightId, 0f);
                        }
                        else
                        {
                            var fullSize = new Vector2Int(depthHandle.rt.width, depthHandle.rt.height);
                            var opaqueSize = new Vector2Int(opaqueHandle.rt.width, opaqueHandle.rt.height);
                            Vector2Int halfSize = ComputeHalfResolution(fullSize.x, fullSize.y);
                            int depthMips = ComputeHiZMipCount(halfSize.x, halfSize.y, Mathf.Clamp(feature.maxHiZMipCount, 1, 8));
                            int colorMips = ComputeHiZMipCount(halfSize.x, halfSize.y, Mathf.Clamp(feature.colorMipCount, 1, 5));
                            CameraPyramids targets = GetTargets(data.camera);
                            targets.Allocate(halfSize, depthMips, colorMips);

                            BuildDepth(cmd, targets, depthHandle, fullSize, halfSize, depthMips);
                            BuildColor(cmd, targets, opaqueHandle, opaqueSize, halfSize, colorMips);
                            cmd.SetGlobalTexture(HiZTextureId, targets.HiZDepth.nameID);
                            cmd.SetGlobalTexture(ColorTextureId, targets.ColorPyramid.nameID);
                            cmd.SetGlobalVector(ParamsId, new Vector4(1f, depthMips - 1, colorMips - 1, halfSize.y));
                            cmd.SetGlobalVector(HiZSizeId, SizeAndReciprocal(halfSize));
                            cmd.SetGlobalVector(FullSizeId, SizeAndReciprocal(fullSize));
                            cmd.SetGlobalFloat(ProbeWeightId, HasLocalProbe(data.camera) ? 1f : 0f);
                        }
                    }
                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                }
            }

            public override void OnCameraCleanup(CommandBuffer cmd)
            {
                cmd.SetGlobalVector(ParamsId, Vector4.zero);
                cmd.SetGlobalFloat(ProbeWeightId, 0f);
            }

            private void PruneExpiredCameras()
            {
                expiredCameras.Clear();
                foreach (KeyValuePair<Camera, CameraPyramids> entry in cameras)
                {
                    if (entry.Key == null)
                        expiredCameras.Add(entry.Key);
                }
                for (int i = 0; i < expiredCameras.Count; ++i)
                {
                    Camera expired = expiredCameras[i];
                    cameras[expired].Release();
                    cameras.Remove(expired);
                }
                expiredCameras.Clear();
            }

            private CameraPyramids GetTargets(Camera camera)
            {
                if (cameras.Count > 1)
                    PruneExpiredCameras();
                if (cameras.TryGetValue(camera, out CameraPyramids targets))
                    return targets;

                targets = new CameraPyramids();
                cameras.Add(camera, targets);
                return targets;
            }

            private bool HasLocalProbe(Camera camera)
            {
                float now = Time.realtimeSinceStartup;
                if (localProbes == null || now >= nextProbeRefresh)
                {
                    localProbes = Object.FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None);
                    nextProbeRefresh = now + 0.5f;
                }

                var scene = camera.scene;
                if (!scene.IsValid())
                    scene = camera.gameObject.scene;
                foreach (ReflectionProbe probe in localProbes)
                    if (probe != null && probe.isActiveAndEnabled && probe.gameObject.scene == scene)
                        return true;
                return false;
            }

            private void BuildDepth(CommandBuffer cmd, CameraPyramids targets, RTHandle depthHandle,
                Vector2Int fullSize, Vector2Int halfSize, int mipCount)
            {
                cmd.SetComputeFloatParam(kernelSource, ReversedZId, SystemInfo.usesReversedZBuffer ? 1f : 0f);
                SetSizes(cmd, DepthSizesId, fullSize, halfSize);
                cmd.SetComputeTextureParam(kernelSource, buildDepthKernel, CameraDepthId, depthHandle.nameID);
                cmd.SetComputeTextureParam(kernelSource, buildDepthKernel, HiZDstId, targets.HiZDepth.nameID, 0);
                Dispatch(cmd, buildDepthKernel, halfSize);

                if (mipCount == 1)
                    return;
                cmd.SetComputeTextureParam(kernelSource, downsampleDepthKernel, HiZSrcId, targets.HiZDepth.nameID);
                cmd.SetComputeTextureParam(kernelSource, downsampleDepthKernel, HiZDstId, targets.HiZScratch.nameID);
                Vector2Int previous = halfSize;
                for (int mip = 1; mip < mipCount; ++mip)
                {
                    Vector2Int size = ComputeHalfResolution(previous.x, previous.y);
                    SetSizes(cmd, DepthSizesId, previous, size);
                    cmd.SetComputeIntParam(kernelSource, SrcMipId, mip - 1);
                    Dispatch(cmd, downsampleDepthKernel, size);
                    CopyMip(cmd, targets.HiZScratch, targets.HiZDepth, mip, size);
                    previous = size;
                }
            }

            private void BuildColor(CommandBuffer cmd, CameraPyramids targets, RTHandle opaqueHandle,
                Vector2Int opaqueSize, Vector2Int halfSize, int mipCount)
            {
                SetColorSizes(cmd, opaqueSize, halfSize);
                cmd.SetComputeTextureParam(kernelSource, buildColorKernel, CameraOpaqueId, opaqueHandle.nameID);
                cmd.SetComputeTextureParam(kernelSource, buildColorKernel, ColorDstId, targets.ColorPyramid.nameID, 0);
                Dispatch(cmd, buildColorKernel, halfSize);

                if (mipCount == 1)
                    return;
                cmd.SetComputeTextureParam(kernelSource, downsampleColorKernel, ColorSrcId, targets.ColorPyramid.nameID);
                cmd.SetComputeTextureParam(kernelSource, downsampleColorKernel, ColorDstId, targets.ColorScratch.nameID);
                Vector2Int previous = halfSize;
                for (int mip = 1; mip < mipCount; ++mip)
                {
                    Vector2Int size = ComputeHalfResolution(previous.x, previous.y);
                    SetColorSizes(cmd, previous, size);
                    cmd.SetComputeIntParam(kernelSource, SrcMipId, mip - 1);
                    Dispatch(cmd, downsampleColorKernel, size);
                    CopyMip(cmd, targets.ColorScratch, targets.ColorPyramid, mip, size);
                    previous = size;
                }
            }

            private void SetSizes(CommandBuffer cmd, int property, Vector2Int source, Vector2Int destination)
            {
                sizes[0] = source.x;
                sizes[1] = source.y;
                sizes[2] = destination.x;
                sizes[3] = destination.y;
                cmd.SetComputeIntParams(kernelSource, property, sizes);
            }

            private void SetColorSizes(CommandBuffer cmd, Vector2Int source, Vector2Int destination)
            {
                SetSizes(cmd, ColorSizesId, source, destination);
                cmd.SetComputeVectorParam(kernelSource, ColorTexelSizeId,
                    new Vector4(1f / source.x, 1f / source.y, 1f / destination.x, 1f / destination.y));
            }

            private void Dispatch(CommandBuffer cmd, int kernel, Vector2Int size) =>
                cmd.DispatchCompute(kernelSource, kernel, (size.x + 7) / 8, (size.y + 7) / 8, 1);

            private static void CopyMip(CommandBuffer cmd, RTHandle scratch, RTHandle pyramid, int mip, Vector2Int size) =>
                cmd.CopyTexture(scratch.nameID, 0, 0, 0, 0, size.x, size.y, pyramid.nameID, 0, mip, 0, 0);

            private static Vector4 SizeAndReciprocal(Vector2Int size) =>
                new Vector4(size.x, size.y, 1f / size.x, 1f / size.y);

            public void Release()
            {
                foreach (CameraPyramids targets in cameras.Values)
                    targets.Release();
                cameras.Clear();
            }
        }
    }
}
