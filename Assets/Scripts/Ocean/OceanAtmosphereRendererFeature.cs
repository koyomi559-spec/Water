using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public sealed class OceanAtmosphereRendererFeature : ScriptableRendererFeature
    {
        internal const string ComputeAssetPath = "Assets/Shader/OceanAtmosphereLUT.compute";
        private const int SkyEnvMipCount = 5;
        private const GraphicsFormat LutFormat = GraphicsFormat.R16G16B16A16_SFloat;

        [SerializeField] private ComputeShader atmosphereCompute;
        [SerializeField] private RenderPassEvent lutPassEvent = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingOpaques - 4);
        [SerializeField] private RenderPassEvent aerialPassEvent = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingOpaques - 2);

        private static readonly int SkyEnvParamsId = Shader.PropertyToID("_OceanSkyEnvParams");
        private static readonly int AerialParamsId = Shader.PropertyToID("_OceanAerialParams");
        private static readonly int TransmittanceId = Shader.PropertyToID("_OceanTransmittanceLut");
        private static readonly int MultiScatterId = Shader.PropertyToID("_OceanMultiScatterLut");
        private static readonly int SkyViewId = Shader.PropertyToID("_OceanSkyViewLut");
        private static readonly int SkyEnvId = Shader.PropertyToID("_OceanSkyEnvMap");
        private static readonly int AerialId = Shader.PropertyToID("_OceanAerialPerspectiveLut");
        private static readonly int AerialViewProjId = Shader.PropertyToID("_OceanAerialViewProj");
        private static readonly int AerialCamPosId = Shader.PropertyToID("_OceanAerialCamPos");
        private static readonly int CloudMapId = Shader.PropertyToID("_OceanCloudShadowMap");
        private static readonly int CloudMatrixId = Shader.PropertyToID("_OceanCloudShadowMatrix");
        private static readonly int CloudParamsId = Shader.PropertyToID("_OceanCloudShadowParams");

        private RenderTexture transmittance;
        private RenderTexture multiScatter;
        private RenderTexture skyView;
        private RenderTexture skyEnvMap;
        private RenderTexture aerialPerspective;
        private ComputeShader kernelSource;
        private int transmittanceKernel, multiScatterKernel, skyViewKernel, skyEnvKernel, aerialKernel;
        private AtmospherePass lutPass, aerialPass;
        private AtmosphereMediumKey bakedMediumKey;
        private AtmosphereLutKey bakedKey;
        private bool hasBakedMedium;
        private bool hasBakedLuts;
        private bool dirty = true;

        internal static OceanAtmosphereRendererFeature ActiveInstance { get; private set; }
        internal RenderTexture BaseSkyEnvMap => skyEnvMap;
        internal RenderTexture TransmittanceLut => transmittance;
        internal RenderTexture MultiScatterLut => multiScatter;
        internal RenderTexture SkyViewLut => skyView;
        internal bool HasBakedLuts => hasBakedLuts;
        internal float BakedViewHeightKm => bakedKey.HeightKm;
        internal int MediumLutBakeCount { get; private set; }
        internal int LutBakeCount { get; private set; }
        internal int AerialDispatchCount { get; private set; }

        public override void Create()
        {
#if UNITY_EDITOR
            if (atmosphereCompute == null)
                atmosphereCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputeAssetPath);
#endif
            lutPass ??= new AtmospherePass(this, aerial: false);
            aerialPass ??= new AtmospherePass(this, aerial: true);
            lutPass.renderPassEvent = lutPassEvent;
            aerialPass.renderPassEvent = aerialPassEvent;
            if (isActive && atmosphereCompute != null)
                ActiveInstance = this;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (lutPass == null || OceanPlanarReflection.IsRenderingPlanarReflection)
                return;

            renderer.EnqueuePass(lutPass);
            if (!SkipAerial(renderingData.cameraData.cameraType) && PhysicalAtmosphereEnabled())
                renderer.EnqueuePass(aerialPass);
        }

        internal void MarkDirty() => dirty = true;

        internal bool RefreshLutsImmediate(Vector3 sunDirection, float cameraHeightMeters = 12f)
        {
            if (!isActive || !EnsureTextures())
                return false;

            CommandBuffer cmd = CommandBufferPool.Get("Ocean Atmosphere LUTs (Immediate)");
            try
            {
                BakeAndBindLuts(cmd, GetKey(sunDirection, cameraHeightMeters));
                cmd.SetGlobalVector(AerialParamsId, Vector4.zero);
                Graphics.ExecuteCommandBuffer(cmd);
                ActiveInstance = this;
                return true;
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        private static bool SkipAerial(CameraType type) => type == CameraType.Preview || type == CameraType.Reflection;

        private static bool PhysicalAtmosphereEnabled() =>
            Shader.GetGlobalFloat(OceanAtmosphereController.PhysicalWeightId) > 0.0001f;

        private static AtmosphereLutKey GetKey(Vector3 sunDirection, float cameraHeightMeters)
        {
            float rawHeightKm = Mathf.Clamp(cameraHeightMeters * 0.001f + 0.01f, 0.002f, 99.99f);
            float heightKm = Mathf.Clamp(Mathf.Round(rawHeightKm * 200f) * 0.005f, 0.002f, 99.99f);
            return new AtmosphereLutKey(
                sunDirection.sqrMagnitude > 1e-8f ? sunDirection.normalized : Vector3.up, heightKm,
                Shader.GetGlobalVector(OceanAtmosphereController.RayleighMieId),
                Shader.GetGlobalVector(OceanAtmosphereController.PhysicalFogId),
                Shader.GetGlobalVector(OceanAtmosphereController.SkyTintId),
                Shader.GetGlobalVector(OceanAtmosphereController.NightColorId));
        }

        private static Vector3 GetSunDirection(ref RenderingData renderingData)
        {
            Vector4 published = Shader.GetGlobalVector(OceanAtmosphereController.PhysicalSunDirectionId);
            if (published.w > 0.5f)
                return published;

            int sunIndex = renderingData.lightData.mainLightIndex;
            return sunIndex >= 0 ? -renderingData.lightData.visibleLights[sunIndex].localToWorldMatrix.GetColumn(2) : Vector3.up;
        }

        private bool EnsureTextures()
        {
            if (atmosphereCompute == null || !SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures
                || !SystemInfo.IsFormatSupported(LutFormat, FormatUsage.LoadStore)
                || !SystemInfo.IsFormatSupported(LutFormat, FormatUsage.Render)
                || !SystemInfo.IsFormatSupported(LutFormat, FormatUsage.Linear))
                return false;

            if (kernelSource != atmosphereCompute)
            {
                transmittanceKernel = atmosphereCompute.FindKernel("CS_Transmittance");
                multiScatterKernel = atmosphereCompute.FindKernel("CS_MultiScatter");
                skyViewKernel = atmosphereCompute.FindKernel("CS_SkyView");
                skyEnvKernel = atmosphereCompute.FindKernel("CS_SkyEnvOcta");
                aerialKernel = atmosphereCompute.FindKernel("CS_AerialPerspective");
                kernelSource = atmosphereCompute;
                MarkDirty();
            }

            return EnsureTexture(ref transmittance, "Ocean Transmittance", 256, 64)
                && EnsureTexture(ref multiScatter, "Ocean Multi Scatter", 32, 32)
                && EnsureTexture(ref skyView, "Ocean Sky View", 192, 108)
                && EnsureTexture(ref skyEnvMap, "Ocean Sky Env Octa", 128, 128, mipCount: SkyEnvMipCount)
                && EnsureTexture(ref aerialPerspective, "Ocean Aerial Perspective", 32, 32, depth: 32);
        }

        private bool EnsureTexture(ref RenderTexture target, string label, int width, int height, int depth = 1, int mipCount = 1)
        {
            if (target != null && target.IsCreated())
                return true;

            ReleaseTexture(ref target);
            var descriptor = new RenderTextureDescriptor(width, height, LutFormat, 0)
            {
                dimension = depth > 1 ? TextureDimension.Tex3D : TextureDimension.Tex2D,
                volumeDepth = depth,
                msaaSamples = 1,
                enableRandomWrite = true,
                useMipMap = mipCount > 1,
                autoGenerateMips = false,
                mipCount = mipCount
            };
            target = new RenderTexture(descriptor)
            {
                name = label,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = mipCount > 1 ? FilterMode.Trilinear : FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            hasBakedMedium = false;
            hasBakedLuts = false;
            return target.Create();
        }

        private void SetAtmosphereParams(CommandBuffer cmd, AtmosphereLutKey key)
        {
            cmd.SetComputeVectorParam(atmosphereCompute, OceanAtmosphereController.RayleighMieId, key.RayleighMie);
            cmd.SetComputeVectorParam(atmosphereCompute, OceanAtmosphereController.PhysicalFogId, key.Fog);
            cmd.SetComputeVectorParam(atmosphereCompute, OceanAtmosphereController.SkyTintId, key.Tint);
            cmd.SetComputeVectorParam(atmosphereCompute, OceanAtmosphereController.NightColorId, key.Night);
            cmd.SetComputeVectorParam(atmosphereCompute, OceanAtmosphereController.PhysicalSunDirectionId, key.Sun);
            cmd.SetComputeFloatParam(atmosphereCompute, "_OceanAtmoViewHeightKm", key.HeightKm);
        }

        private void BakeAndBindLuts(CommandBuffer cmd, AtmosphereLutKey key)
        {
            var mediumKey = new AtmosphereMediumKey(key.RayleighMie);
            bool needMedium = dirty || !hasBakedMedium || !bakedMediumKey.Equals(mediumKey);
            bool needSky = dirty || !hasBakedLuts || needMedium || !bakedKey.Equals(key);
            if (needSky)
            {
                SetAtmosphereParams(cmd, key);
                if (needMedium)
                {
                    cmd.SetComputeTextureParam(atmosphereCompute, transmittanceKernel, "_TransmittanceLutOut", transmittance);
                    cmd.DispatchCompute(atmosphereCompute, transmittanceKernel, 32, 8, 1);

                    cmd.SetComputeTextureParam(atmosphereCompute, multiScatterKernel, "_TransmittanceLut", transmittance);
                    cmd.SetComputeTextureParam(atmosphereCompute, multiScatterKernel, "_MultiScatterLutOut", multiScatter);
                    cmd.DispatchCompute(atmosphereCompute, multiScatterKernel, 4, 4, 1);

                    bakedMediumKey = mediumKey;
                    hasBakedMedium = true;
                    ++MediumLutBakeCount;
                }

                cmd.SetComputeTextureParam(atmosphereCompute, skyViewKernel, "_TransmittanceLut", transmittance);
                cmd.SetComputeTextureParam(atmosphereCompute, skyViewKernel, "_MultiScatterLut", multiScatter);
                cmd.SetComputeTextureParam(atmosphereCompute, skyViewKernel, "_SkyViewLutOut", skyView);
                cmd.DispatchCompute(atmosphereCompute, skyViewKernel, 24, 14, 1);

                cmd.SetComputeTextureParam(atmosphereCompute, skyEnvKernel, "_SkyViewLut", skyView);
                cmd.SetComputeTextureParam(atmosphereCompute, skyEnvKernel, "_SkyEnvOctaOut", skyEnvMap);
                cmd.DispatchCompute(atmosphereCompute, skyEnvKernel, 16, 16, 1);
                cmd.GenerateMips(skyEnvMap);

                bakedKey = key;
                hasBakedLuts = true;
                dirty = false;
                ++LutBakeCount;
            }

            cmd.SetGlobalTexture(TransmittanceId, transmittance);
            cmd.SetGlobalTexture(MultiScatterId, multiScatter);
            cmd.SetGlobalTexture(SkyViewId, skyView);
            cmd.SetGlobalTexture(SkyEnvId, skyEnvMap);
            cmd.SetGlobalVector(SkyEnvParamsId, new Vector4(1f, 0f, SkyEnvMipCount - 1, bakedKey.HeightKm));
        }

        private void DispatchAerial(CommandBuffer cmd, Camera camera, Matrix4x4 viewProj, Vector3 sun, float jitterFrame)
        {
            float maxDist = Mathf.Clamp(camera.farClipPlane, 1000f, 32000f);
            var settings = new Vector4(1f, maxDist, 1f / maxDist, jitterFrame);
            Vector3 pos = camera.transform.position;
            var cameraPosition = new Vector4(pos.x, pos.y, pos.z, bakedKey.HeightKm);
            SetAtmosphereParams(cmd, GetKey(sun, pos.y));
            cmd.SetComputeMatrixParam(atmosphereCompute, "_OceanAerialInvViewProj", viewProj.inverse);
            cmd.SetComputeVectorParam(atmosphereCompute, AerialCamPosId, cameraPosition);
            cmd.SetComputeVectorParam(atmosphereCompute, AerialParamsId, settings);
            cmd.SetComputeVectorParam(atmosphereCompute, "_OceanAerialCameraForward", camera.transform.forward);
            cmd.SetComputeFloatParam(atmosphereCompute, "_OceanAerialOrthographic", camera.orthographic ? 1f : 0f);
            cmd.SetComputeFloatParam(atmosphereCompute, "_OceanAerialFarClip", SystemInfo.usesReversedZBuffer ? 0f : 1f);

            Texture cloudMap = Shader.GetGlobalTexture(CloudMapId);
            cmd.SetComputeTextureParam(atmosphereCompute, aerialKernel, CloudMapId,
                cloudMap != null ? cloudMap : Texture2D.whiteTexture);
            cmd.SetComputeVectorParam(atmosphereCompute, CloudParamsId,
                cloudMap != null ? Shader.GetGlobalVector(CloudParamsId) : Vector4.zero);
            cmd.SetComputeMatrixParam(atmosphereCompute, CloudMatrixId, Shader.GetGlobalMatrix(CloudMatrixId));
            cmd.SetComputeFloatParam(atmosphereCompute, "_OceanAerialCloudFlipY", SystemInfo.graphicsUVStartsAtTop ? 1f : 0f);
            cmd.SetComputeTextureParam(atmosphereCompute, aerialKernel, "_TransmittanceLut", transmittance);
            cmd.SetComputeTextureParam(atmosphereCompute, aerialKernel, "_MultiScatterLut", multiScatter);
            cmd.SetComputeTextureParam(atmosphereCompute, aerialKernel, "_AerialPerspectiveLutOut", aerialPerspective);
            cmd.DispatchCompute(atmosphereCompute, aerialKernel, 4, 4, 1);

            cmd.SetGlobalMatrix(AerialViewProjId, viewProj);
            cmd.SetGlobalVector(AerialCamPosId, cameraPosition);
            cmd.SetGlobalTexture(AerialId, aerialPerspective);
            cmd.SetGlobalVector(AerialParamsId, new Vector4(settings.x, settings.y, settings.z, 0f));
            ++AerialDispatchCount;
        }

        protected override void Dispose(bool disposing)
        {
            bool ownsGlobals = ActiveInstance == this;
            if (ownsGlobals)
            {
                ActiveInstance = null;
                Shader.SetGlobalVector(SkyEnvParamsId, Vector4.zero);
                Shader.SetGlobalVector(AerialParamsId, Vector4.zero);
                Shader.SetGlobalTexture(TransmittanceId, null);
                Shader.SetGlobalTexture(MultiScatterId, null);
                Shader.SetGlobalTexture(SkyViewId, null);
                Shader.SetGlobalTexture(SkyEnvId, null);
                Shader.SetGlobalTexture(AerialId, null);
            }

            ReleaseTexture(ref transmittance);
            ReleaseTexture(ref multiScatter);
            ReleaseTexture(ref skyView);
            ReleaseTexture(ref skyEnvMap);
            ReleaseTexture(ref aerialPerspective);
            hasBakedMedium = false;
            hasBakedLuts = false;
        }

        private static void ReleaseTexture(ref RenderTexture target)
        {
            if (target == null)
                return;
            target.Release();
            CoreUtils.Destroy(target);
            target = null;
        }

        private readonly struct AtmosphereMediumKey : IEquatable<AtmosphereMediumKey>
        {
            public readonly float RayleighScale, MieScale, OzoneScale;

            public AtmosphereMediumKey(Vector4 rayleighMie)
            {
                RayleighScale = rayleighMie.x;
                MieScale = rayleighMie.y;
                OzoneScale = rayleighMie.w;
            }

            public bool Equals(AtmosphereMediumKey other) =>
                RayleighScale == other.RayleighScale && MieScale == other.MieScale && OzoneScale == other.OzoneScale;
        }

        private readonly struct AtmosphereLutKey : IEquatable<AtmosphereLutKey>
        {
            public readonly Vector3 Sun;
            public readonly float HeightKm;
            public readonly Vector4 RayleighMie, Fog, Tint, Night;

            public AtmosphereLutKey(Vector3 sun, float heightKm, Vector4 rayleighMie, Vector4 fog, Vector4 tint, Vector4 night)
            {
                Sun = sun;
                HeightKm = heightKm;
                RayleighMie = rayleighMie;
                Fog = fog;
                Tint = tint;
                Night = night;
            }

            public bool Equals(AtmosphereLutKey other) => Sun.Equals(other.Sun) && HeightKm == other.HeightKm
                && RayleighMie.Equals(other.RayleighMie) && Fog.Equals(other.Fog) && Tint.Equals(other.Tint) && Night.Equals(other.Night);
        }

        private sealed class AtmospherePass : ScriptableRenderPass
        {
            private readonly OceanAtmosphereRendererFeature owner;
            private readonly bool aerial;

            public AtmospherePass(OceanAtmosphereRendererFeature owner, bool aerial)
            {
                this.owner = owner;
                this.aerial = aerial;
                profilingSampler = new ProfilingSampler(aerial ? "Ocean Aerial Perspective" : "Ocean Atmosphere LUTs");
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                ref CameraData data = ref renderingData.cameraData;
                Camera camera = data.camera;
                CommandBuffer cmd = CommandBufferPool.Get();
                try
                {
                    using (new ProfilingScope(cmd, profilingSampler))
                    {
                        if (!aerial)
                        {
                            cmd.SetGlobalVector(AerialParamsId, Vector4.zero);
                            if (!SkipAerial(data.cameraType) && PhysicalAtmosphereEnabled() && owner.EnsureTextures())
                            {
                                owner.BakeAndBindLuts(cmd, GetKey(GetSunDirection(ref renderingData), camera.transform.position.y));
                                ActiveInstance = owner;
                            }
                            else
                            {
                                cmd.SetGlobalVector(SkyEnvParamsId, Vector4.zero);
                            }
                        }
                        else if (owner.hasBakedLuts)
                        {
                            // URP applies TAA jitter after constructing this projection.
                            Matrix4x4 viewProj = data.GetGPUProjectionMatrixNoJitter() * data.GetViewMatrix();
                            bool taa = Application.IsPlaying(camera) && data.antialiasing == AntialiasingMode.TemporalAntiAliasing
                                && data.cameraTargetDescriptor.msaaSamples == 1 && data.postProcessEnabled
                                && data.renderType == CameraRenderType.Base && !camera.allowDynamicResolution
                                && camera.TryGetComponent(out UniversalAdditionalCameraData cameraData)
                                && (cameraData.cameraStack == null || cameraData.cameraStack.Count == 0);
                            float jitterFrame = taa ? 1f + (Time.frameCount & 63) : 0f;
                            owner.DispatchAerial(cmd, camera, viewProj, GetSunDirection(ref renderingData), jitterFrame);
                        }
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
