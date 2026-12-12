using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public sealed class OceanVolumetricCloudsRendererFeature : ScriptableRendererFeature
    {
        internal const string NoiseBakeComputePath = "Assets/Shader/OceanCloudNoiseBake.compute";
        internal const string VolumetricCloudsComputePath = "Assets/Shader/OceanVolumetricClouds.compute";
        internal const string CompositeShaderName = "Hidden/Water/Ocean Cloud Composite";

        private const int ShadowSize = 512;
        private const int EnvSize = 128;
        private const int EnvMipCount = 5;
        private const float ShadowHalfExtent = 2600f;
        private const float ShadowDepth = 15000f;
        private const float EnvUpdateInterval = 0.2f;
        private const GraphicsFormat NoiseFormat = GraphicsFormat.R8G8B8A8_UNorm;
        private const GraphicsFormat ColorFormat = GraphicsFormat.R16G16B16A16_SFloat;
        private const GraphicsFormat PairFormat = GraphicsFormat.R16G16_SFloat;

        public enum CloudDebugMode
        {
            None,
            CloudShadowMap,
            TransmittanceAndDensity,
            RaymarchSteps,
            EnvMap
        }

        [SerializeField] private ComputeShader noiseBakeCompute;
        [SerializeField] private ComputeShader volumetricCloudsCompute;
        [SerializeField] private Shader compositeShader;
        [SerializeField] private Texture2D weatherMapOverride;
        [SerializeField] private Texture2D cirrusMapOverride;
        [SerializeField] private CloudDebugMode debugMode;
        [SerializeField] private RenderPassEvent shadowAndEnvPassEvent =
            (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingOpaques - 3);
        [SerializeField] private RenderPassEvent compositePassEvent =
            (RenderPassEvent)((int)RenderPassEvent.AfterRenderingSkybox + 2);

        private static readonly int WeightId = Shader.PropertyToID("_OceanVolumetricCloudWeight");
        private static readonly int DebugId = Shader.PropertyToID("_OceanCloudDebugMode");
        private static readonly int CameraReadyId = Shader.PropertyToID("_OceanVolCloudCameraReady");
        private static readonly int CloudParams0Id = Shader.PropertyToID("_OceanCloudParams0");
        private static readonly int CloudParams1Id = Shader.PropertyToID("_OceanCloudParams1");
        private static readonly int LayerId = Shader.PropertyToID("_OceanVolCloudLayerParams");
        private static readonly int CirrusId = Shader.PropertyToID("_OceanVolCloudCirrusParams");
        private static readonly int LightId = Shader.PropertyToID("_OceanVolCloudLightParams");
        private static readonly int WindId = Shader.PropertyToID("_OceanVolCloudWindOffset");
        private static readonly int ShadowMapId = Shader.PropertyToID("_OceanCloudShadowMap");
        private static readonly int ShadowMatrixId = Shader.PropertyToID("_OceanCloudShadowMatrix");
        private static readonly int ShadowParamsId = Shader.PropertyToID("_OceanCloudShadowParams");
        private static readonly int EnvMapId = Shader.PropertyToID("_OceanSkyEnvMap");
        private static readonly int EnvParamsId = Shader.PropertyToID("_OceanSkyEnvParams");
        private static readonly int WeatherDebugId = Shader.PropertyToID("_OceanCloudDebugWeatherMap");
        private static readonly int CirrusDebugId = Shader.PropertyToID("_OceanCloudDebugCirrusMap");
        private static readonly int ColorBufferId = Shader.PropertyToID("_OceanCloudColor");
        private static readonly int DepthBufferId = Shader.PropertyToID("_OceanCloudDepthSteps");

        private RenderTexture shapeNoise3D, detailNoise3D, weatherMap2D;
        private RenderTexture cloudShadowTemp, cloudShadowMap, cloudSkyEnvMap;
        private RTHandle raymarchBuffer, depthStepsBuffer;
        private readonly RTHandle[] historyColor = new RTHandle[2];
        private readonly RTHandle[] historyDepth = new RTHandle[2];
        private Material compositeMaterial;
        private ShadowAndEnvPass shadowPass;
        private CompositePass compositePass;
        private ComputeShader noiseKernelSource, cloudKernelSource;
        private int bakeShapeKernel, bakeDetailKernel, bakeWeatherKernel;
        private int shadowKernel, blurKernel, raymarchKernel, reprojectKernel, envKernel;
        private bool noiseBaked;
        private bool envDirty = true;
        private bool envValid;
        private float nextEnvUpdate;
        private CloudInputs envInputs;
        private OceanAtmosphereRendererFeature envAtmosphere;
        private int envAtmosphereBakeCount;
        private Vector3 envCameraPosition;

        private Camera preparedCamera, historyCamera;
        private Vector3 preparedSun;
        private bool historyValid;
        private int historyIndex, frameIndex;
        private Matrix4x4 previousViewProj, previousProjection;
        private Vector3 previousCameraPosition;
        private Quaternion previousCameraRotation;
        private CloudInputs previousInputs;
        private float previousFrameTime;
        private Camera deterministicCamera;
        private readonly Dictionary<int, CameraTemporalState> secondaryHistory =
            new Dictionary<int, CameraTemporalState>();
        private readonly List<int> staleSecondaryKeys = new List<int>();

        internal static OceanVolumetricCloudsRendererFeature ActiveInstance { get; private set; }
        internal RenderTexture ShapeNoise3D => shapeNoise3D;
        internal RenderTexture DetailNoise3D => detailNoise3D;
        internal int NoiseBakeCount { get; private set; }
        internal int ShadowDispatchCount { get; private set; }
        internal int RaymarchDispatchCount { get; private set; }
        internal int EnvCompositeCount { get; private set; }

        public override void Create()
        {
#if UNITY_EDITOR
            if (noiseBakeCompute == null)
                noiseBakeCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(NoiseBakeComputePath);
            if (volumetricCloudsCompute == null)
                volumetricCloudsCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(VolumetricCloudsComputePath);
#endif
            if (compositeShader == null)
                compositeShader = Shader.Find(CompositeShaderName);
            shadowPass ??= new ShadowAndEnvPass(this);
            compositePass ??= new CompositePass(this);
            shadowPass.renderPassEvent = shadowAndEnvPassEvent;
            compositePass.renderPassEvent = compositePassEvent;
            MarkEnvDirty();
            ResetHistory();
            if (isActive && noiseBakeCompute != null && volumetricCloudsCompute != null && compositeShader != null)
                ActiveInstance = this;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (shadowPass == null || OceanPlanarReflection.IsRenderingPlanarReflection)
                return;

            ref CameraData data = ref renderingData.cameraData;
            if (data.renderType == CameraRenderType.Overlay || !CanRenderCamera(data.camera))
                return;

            // Both passes are enqueued so the early pass can clear stale globals when the effect is disabled.
            renderer.EnqueuePass(shadowPass);
            if (CloudsEnabled())
                renderer.EnqueuePass(compositePass);
        }

        private static bool CanRenderCamera(Camera camera) =>
            camera != null && !camera.orthographic
            && camera.cameraType != CameraType.Preview && camera.cameraType != CameraType.Reflection;

        private static bool CloudsEnabled() =>
            Shader.GetGlobalFloat(WeightId) > 0.0001f && Shader.GetGlobalVector(CloudParams0Id).x > 0.0001f;

        internal static bool SupportsCloudTextures() =>
            SystemInfo.supportsComputeShaders && SystemInfo.supports3DTextures
            && SystemInfo.supports3DRenderTextures
            && SystemInfo.IsFormatSupported(NoiseFormat, FormatUsage.LoadStore)
            && SystemInfo.IsFormatSupported(NoiseFormat, FormatUsage.Linear)
            && SystemInfo.IsFormatSupported(PairFormat, FormatUsage.LoadStore)
            && SystemInfo.IsFormatSupported(PairFormat, FormatUsage.Linear)
            && SystemInfo.IsFormatSupported(ColorFormat, FormatUsage.LoadStore)
            && SystemInfo.IsFormatSupported(ColorFormat, FormatUsage.Linear);

        internal void MarkEnvDirty() => envDirty = true;

        internal void ResetHistory()
        {
            historyValid = false;
            historyCamera = null;
            deterministicCamera = null;
            frameIndex = 0;
            foreach (var state in secondaryHistory.Values)
                state.Reset();
        }

        internal bool RefreshCloudsImmediate(Camera camera, Vector3 sunDirection)
        {
            if (!isActive || !CanRenderCamera(camera) || OceanPlanarReflection.IsRenderingPlanarReflection)
                return false;

            CommandBuffer cmd = CommandBufferPool.Get("Ocean Clouds (Immediate)");
            try
            {
                ResetHistory();
                MarkEnvDirty();
                bool ready = PrepareClouds(cmd, camera, NormalizeSun(sunDirection), enableSkyComposite: false);
                Graphics.ExecuteCommandBuffer(cmd);
                if (ready)
                    deterministicCamera = camera;
                return ready;
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        private static Vector3 NormalizeSun(Vector3 sun)
        {
            if (sun.sqrMagnitude > 1e-8f)
                return sun.normalized;
            return RenderSettings.sun != null ? -RenderSettings.sun.transform.forward : Vector3.up;
        }

        private static Vector3 GetSunDirection(ref RenderingData renderingData)
        {
            Vector4 physicalSun = Shader.GetGlobalVector(OceanAtmosphereController.PhysicalSunDirectionId);
            if (physicalSun.w > 0.5f)
                return NormalizeSun(physicalSun);
            int index = renderingData.lightData.mainLightIndex;
            return NormalizeSun(index >= 0 ? -renderingData.lightData.visibleLights[index].localToWorldMatrix.GetColumn(2)
                : Vector4.zero);
        }

        private bool EnsureResources(CommandBuffer cmd)
        {
            if (noiseBakeCompute == null || volumetricCloudsCompute == null || compositeShader == null
                || !compositeShader.isSupported || !SupportsCloudTextures())
                return false;

            if (noiseKernelSource != noiseBakeCompute)
            {
                bakeShapeKernel = noiseBakeCompute.FindKernel("CS_BakeShape3D");
                bakeDetailKernel = noiseBakeCompute.FindKernel("CS_BakeDetail3D");
                bakeWeatherKernel = noiseBakeCompute.FindKernel("CS_BakeWeather2D");
                noiseKernelSource = noiseBakeCompute;
                noiseBaked = false;
            }
            if (cloudKernelSource != volumetricCloudsCompute)
            {
                shadowKernel = volumetricCloudsCompute.FindKernel("CS_CloudShadow");
                blurKernel = volumetricCloudsCompute.FindKernel("CS_BlurCloudShadow");
                raymarchKernel = volumetricCloudsCompute.FindKernel("CS_RaymarchClouds");
                reprojectKernel = volumetricCloudsCompute.FindKernel("CS_ReprojectClouds");
                envKernel = volumetricCloudsCompute.FindKernel("CS_CompositeEnvMap");
                cloudKernelSource = volumetricCloudsCompute;
                MarkEnvDirty();
                ResetHistory();
            }
            if (compositeMaterial == null || compositeMaterial.shader != compositeShader)
            {
                CoreUtils.Destroy(compositeMaterial);
                compositeMaterial = CoreUtils.CreateEngineMaterial(compositeShader);
            }
            if (!IsCreated(shapeNoise3D) || !IsCreated(detailNoise3D) || !IsCreated(weatherMap2D))
            {
                noiseBaked = false;
                MarkEnvDirty();
                ResetHistory();
            }

            if (!EnsureTexture(ref shapeNoise3D, "Ocean Cloud Shape", 128, NoiseFormat, FilterMode.Trilinear, TextureWrapMode.Repeat, depth: 128)
                || !EnsureTexture(ref detailNoise3D, "Ocean Cloud Detail", 32, NoiseFormat, FilterMode.Trilinear, TextureWrapMode.Repeat, depth: 32)
                || !EnsureTexture(ref weatherMap2D, "Ocean Cloud Weather", 256, NoiseFormat, FilterMode.Bilinear, TextureWrapMode.Repeat)
                || !EnsureTexture(ref cloudShadowTemp, "Ocean Cloud Shadow Temp", ShadowSize, PairFormat, FilterMode.Bilinear, TextureWrapMode.Clamp)
                || !EnsureTexture(ref cloudShadowMap, "Ocean Cloud Shadow", ShadowSize, PairFormat, FilterMode.Bilinear, TextureWrapMode.Clamp))
                return false;

            if (!noiseBaked)
            {
                cmd.SetComputeTextureParam(noiseBakeCompute, bakeShapeKernel, "_ShapeNoiseOut", shapeNoise3D);
                cmd.DispatchCompute(noiseBakeCompute, bakeShapeKernel, 32, 32, 32);
                cmd.SetComputeTextureParam(noiseBakeCompute, bakeDetailKernel, "_DetailNoiseOut", detailNoise3D);
                cmd.DispatchCompute(noiseBakeCompute, bakeDetailKernel, 8, 8, 8);
                cmd.SetComputeTextureParam(noiseBakeCompute, bakeWeatherKernel, "_WeatherMapOut", weatherMap2D);
                cmd.DispatchCompute(noiseBakeCompute, bakeWeatherKernel, 32, 32, 1);
                noiseBaked = true;
                ++NoiseBakeCount;
            }
            return true;
        }

        private static bool IsCreated(RenderTexture texture) => texture != null && texture.IsCreated();

        private static bool EnsureTexture(ref RenderTexture texture, string name, int size, GraphicsFormat format,
            FilterMode filter, TextureWrapMode wrap, int depth = 1, int mips = 1)
        {
            if (IsCreated(texture))
                return true;
            ReleaseTexture(ref texture);
            var descriptor = new RenderTextureDescriptor(size, size, format, 0)
            {
                dimension = depth > 1 ? TextureDimension.Tex3D : TextureDimension.Tex2D,
                volumeDepth = depth,
                enableRandomWrite = true,
                useMipMap = mips > 1,
                autoGenerateMips = false,
                mipCount = mips
            };
            texture = new RenderTexture(descriptor)
            {
                name = name,
                filterMode = filter,
                wrapMode = wrap,
                hideFlags = HideFlags.HideAndDontSave
            };
            return texture.Create();
        }

        private OceanAtmosphereRendererFeature GetAtmosphere()
        {
            var atmosphere = OceanAtmosphereRendererFeature.ActiveInstance;
            return atmosphere != null && atmosphere.isActive && atmosphere.HasBakedLuts
                && Shader.GetGlobalFloat(OceanAtmosphereController.PhysicalWeightId) > 0.0001f
                && IsCreated(atmosphere.BaseSkyEnvMap) && IsCreated(atmosphere.TransmittanceLut)
                && IsCreated(atmosphere.SkyViewLut) ? atmosphere : null;
        }

        private CloudInputs GetInputs(Vector3 sun) =>
            new CloudInputs(sun, weatherMapOverride != null ? weatherMapOverride : (Texture)weatherMap2D, cirrusMapOverride);

        private void BindCloudInputs(CommandBuffer cmd, int kernel, in CloudInputs inputs,
            OceanAtmosphereRendererFeature atmosphere, bool bindLighting)
        {
            var compute = volumetricCloudsCompute;
            cmd.SetComputeFloatParam(compute, WeightId, inputs.Weight);
            cmd.SetComputeVectorParam(compute, CloudParams0Id, inputs.Coverage);
            cmd.SetComputeVectorParam(compute, LayerId, inputs.Layer);
            cmd.SetComputeVectorParam(compute, WindId, inputs.Wind);
            cmd.SetComputeVectorParam(compute, "_CloudSunDirection", inputs.Sun);
            cmd.SetComputeTextureParam(compute, kernel, "_ShapeNoise", shapeNoise3D);
            cmd.SetComputeTextureParam(compute, kernel, "_WeatherMap", inputs.Weather);
            if (!bindLighting)
                return;

            cmd.SetComputeVectorParam(compute, CirrusId, inputs.Cirrus);
            cmd.SetComputeVectorParam(compute, LightId, inputs.Light);
            cmd.SetComputeVectorParam(compute, OceanAtmosphereController.NightColorId, inputs.Night);
            cmd.SetComputeVectorParam(compute, "_CloudZenithFallback", inputs.Zenith);
            cmd.SetComputeVectorParam(compute, "_CloudHorizonFallback", inputs.Horizon);
            cmd.SetComputeFloatParam(compute, "_CloudHasAtmosphere", atmosphere != null ? 1f : 0f);
            cmd.SetComputeFloatParam(compute, "_CloudUseCirrusOverride", inputs.CirrusOverride != null ? 1f : 0f);
            cmd.SetComputeTextureParam(compute, kernel, "_DetailNoise", detailNoise3D);
            cmd.SetComputeTextureParam(compute, kernel, "_CirrusMap", inputs.CirrusOverride ?? inputs.Weather);
            cmd.SetComputeTextureParam(compute, kernel, "_OceanTransmittanceLut",
                atmosphere != null ? (Texture)atmosphere.TransmittanceLut : Texture2D.whiteTexture);
            cmd.SetComputeTextureParam(compute, kernel, "_OceanSkyViewLut",
                atmosphere != null ? (Texture)atmosphere.SkyViewLut : Texture2D.blackTexture);
        }

        private bool PrepareClouds(CommandBuffer cmd, Camera camera, Vector3 sun, bool enableSkyComposite)
        {
            preparedCamera = null;
            if (!CloudsEnabled() || !EnsureResources(cmd))
            {
                ResetHistory();
                MarkEnvDirty();
                ClearFrameGlobals(cmd);
                return false;
            }

            var inputs = GetInputs(sun);
            DispatchShadow(cmd, camera.transform.position, inputs);
            DispatchAndBindEnv(cmd, camera.transform.position, inputs);
            preparedCamera = camera;
            preparedSun = sun;
            ActiveInstance = this;
            cmd.SetGlobalFloat(CameraReadyId, enableSkyComposite ? 1f : 0f);
            cmd.SetGlobalFloat(DebugId, (float)debugMode);
            return true;
        }

        internal static Matrix4x4 BuildCloudShadowMatrix(Vector3 cameraPosition, Vector3 sunDirection,
            out Vector3 center, out Vector3 right, out Vector3 up)
        {
            Vector3 forward = -sunDirection;
            Vector3 refUp = Mathf.Abs(sunDirection.y) > 0.98f ? Vector3.forward : Vector3.up;
            right = Vector3.Cross(refUp, forward).normalized;
            up = Vector3.Cross(forward, right);
            float texelSize = 2f * ShadowHalfExtent / ShadowSize;
            float x = Mathf.Round(Vector3.Dot(cameraPosition, right) / texelSize) * texelSize;
            float y = Mathf.Round(Vector3.Dot(cameraPosition, up) / texelSize) * texelSize;
            center = x * right + y * up + Vector3.Dot(cameraPosition, forward) * forward;

            var matrix = Matrix4x4.identity;
            matrix.SetRow(0, new Vector4(right.x, right.y, right.z, -x) / ShadowHalfExtent);
            matrix.SetRow(1, new Vector4(up.x, up.y, up.z, -y) / ShadowHalfExtent);
            matrix.SetRow(2, new Vector4(forward.x, forward.y, forward.z,
                ShadowDepth - Vector3.Dot(center, forward)) / (2f * ShadowDepth));
            return matrix;
        }

        private void DispatchShadow(CommandBuffer cmd, Vector3 cameraPosition, in CloudInputs inputs)
        {
            Matrix4x4 matrix = BuildCloudShadowMatrix(cameraPosition, inputs.Sun,
                out Vector3 center, out Vector3 right, out Vector3 up);
            var compute = volumetricCloudsCompute;
            BindCloudInputs(cmd, shadowKernel, inputs, null, bindLighting: false);
            cmd.SetComputeVectorParam(compute, "_CloudShadowCenter", center);
            cmd.SetComputeVectorParam(compute, "_CloudShadowRight", right);
            cmd.SetComputeVectorParam(compute, "_CloudShadowUp", up);
            cmd.SetComputeFloatParam(compute, "_CloudShadowHalfExtent", ShadowHalfExtent);
            cmd.SetComputeFloatParam(compute, "_CloudShadowDepth", ShadowDepth);
            cmd.SetComputeFloatParam(compute, "_CloudShadowFlipY", SystemInfo.graphicsUVStartsAtTop ? 1f : 0f);
            cmd.SetComputeTextureParam(compute, shadowKernel, "_CloudShadowTempOut", cloudShadowTemp);
            cmd.DispatchCompute(compute, shadowKernel, ShadowSize / 8, ShadowSize / 8, 1);
            cmd.SetComputeTextureParam(compute, blurKernel, "_CloudShadowTemp", cloudShadowTemp);
            cmd.SetComputeTextureParam(compute, blurKernel, "_CloudShadowOut", cloudShadowMap);
            cmd.DispatchCompute(compute, blurKernel, ShadowSize / 8, ShadowSize / 8, 1);
            ++ShadowDispatchCount;

            var settings = new Vector4(Mathf.Clamp01(Shader.GetGlobalVector(CloudParams1Id).z), 1f, ShadowHalfExtent,
                Mathf.Max(200f, inputs.Layer.x));
            // E10 event 248 reads the CPU globals while recording its froxel dispatch.
            Shader.SetGlobalTexture(ShadowMapId, cloudShadowMap);
            Shader.SetGlobalMatrix(ShadowMatrixId, matrix);
            Shader.SetGlobalVector(ShadowParamsId, settings);
            cmd.SetGlobalTexture(ShadowMapId, cloudShadowMap);
            cmd.SetGlobalMatrix(ShadowMatrixId, matrix);
            cmd.SetGlobalVector(ShadowParamsId, settings);
        }

        private void DispatchAndBindEnv(CommandBuffer cmd, Vector3 cameraPosition, in CloudInputs inputs)
        {
            var atmosphere = GetAtmosphere();
            if (atmosphere == null)
            {
                MarkEnvDirty();
                RestoreBaseEnv(cmd);
                return;
            }
            if (!IsCreated(cloudSkyEnvMap))
            {
                envValid = false;
                if (!EnsureTexture(ref cloudSkyEnvMap, "Ocean Cloud Sky Env", EnvSize, ColorFormat,
                    FilterMode.Trilinear, TextureWrapMode.Clamp, mips: EnvMipCount))
                {
                    RestoreBaseEnv(cmd);
                    return;
                }
            }

            float now = Time.realtimeSinceStartup;
            if (envDirty || !envValid || envAtmosphere != atmosphere || envAtmosphereBakeCount != atmosphere.LutBakeCount
                || !envInputs.SameAppearance(inputs) || (envCameraPosition - cameraPosition).sqrMagnitude > 250f * 250f
                || (now >= nextEnvUpdate && (envCameraPosition != cameraPosition || envInputs.Wind != inputs.Wind)))
            {
                var compute = volumetricCloudsCompute;
                BindCloudInputs(cmd, envKernel, inputs, atmosphere, bindLighting: true);
                cmd.SetComputeVectorParam(compute, "_CloudCameraPosition", cameraPosition);
                cmd.SetComputeFloatParam(compute, "_CloudEnvViewHeightKm", Mathf.Max(0.001f, cameraPosition.y * 0.001f));
                cmd.SetComputeTextureParam(compute, envKernel, "_BaseSkyEnvMap", atmosphere.BaseSkyEnvMap);
                cmd.SetComputeTextureParam(compute, envKernel, "_SkyEnvOctaOut", cloudSkyEnvMap, 0);
                cmd.DispatchCompute(compute, envKernel, EnvSize / 8, EnvSize / 8, 1);
                cmd.GenerateMips(cloudSkyEnvMap);
                envInputs = inputs;
                envCameraPosition = cameraPosition;
                envAtmosphere = atmosphere;
                envAtmosphereBakeCount = atmosphere.LutBakeCount;
                envValid = true;
                envDirty = false;
                nextEnvUpdate = now + EnvUpdateInterval;
                ++EnvCompositeCount;
            }
            PublishEnv(cmd, cloudSkyEnvMap, new Vector4(1f, 1f, EnvMipCount - 1, atmosphere.BakedViewHeightKm));
        }

        private static void PublishEnv(CommandBuffer cmd, Texture texture, Vector4 parameters)
        {
            Shader.SetGlobalTexture(EnvMapId, texture);
            Shader.SetGlobalVector(EnvParamsId, parameters);
            if (cmd == null)
                return;
            cmd.SetGlobalTexture(EnvMapId, texture != null ? new RenderTargetIdentifier(texture)
                : new RenderTargetIdentifier(Texture2D.blackTexture));
            cmd.SetGlobalVector(EnvParamsId, parameters);
        }

        private void RestoreBaseEnv(CommandBuffer cmd)
        {
            if (cloudSkyEnvMap == null || Shader.GetGlobalTexture(EnvMapId) != cloudSkyEnvMap)
                return;
            var atmosphere = GetAtmosphere();
            if (atmosphere != null)
                PublishEnv(cmd, atmosphere.BaseSkyEnvMap, new Vector4(1f, 0f, EnvMipCount - 1, atmosphere.BakedViewHeightKm));
            else
                PublishEnv(cmd, null, Vector4.zero);
        }

        private void ClearFrameGlobals(CommandBuffer cmd)
        {
            Shader.SetGlobalFloat(CameraReadyId, 0f);
            Shader.SetGlobalFloat(DebugId, 0f);
            Shader.SetGlobalVector(ShadowParamsId, Vector4.zero);
            Shader.SetGlobalMatrix(ShadowMatrixId, Matrix4x4.zero);
            Shader.SetGlobalTexture(ShadowMapId, null);
            RestoreBaseEnv(cmd);
            if (cmd == null)
                return;
            cmd.SetGlobalFloat(CameraReadyId, 0f);
            cmd.SetGlobalFloat(DebugId, 0f);
            cmd.SetGlobalVector(ShadowParamsId, Vector4.zero);
            cmd.SetGlobalMatrix(ShadowMatrixId, Matrix4x4.zero);
            cmd.SetGlobalTexture(ShadowMapId, Texture2D.whiteTexture);
        }

        private static bool AllocateCloudBuffers(int width, int height, ref RTHandle raymarch, ref RTHandle depthSteps,
            RTHandle[] histColor, RTHandle[] histDepth)
        {
            var descriptor = new RenderTextureDescriptor(width, height, ColorFormat, 0)
            {
                enableRandomWrite = true,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            bool changed = RenderingUtils.ReAllocateIfNeeded(ref raymarch, descriptor,
                FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_OceanCloudRaymarch");
            for (int i = 0; i < histColor.Length; ++i)
                changed |= RenderingUtils.ReAllocateIfNeeded(ref histColor[i], descriptor,
                    FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_OceanCloudHistoryColor" + i);
            descriptor.graphicsFormat = PairFormat;
            changed |= RenderingUtils.ReAllocateIfNeeded(ref depthSteps, descriptor,
                FilterMode.Point, TextureWrapMode.Clamp, name: "_OceanCloudRayDepthSteps");
            for (int i = 0; i < histDepth.Length; ++i)
                changed |= RenderingUtils.ReAllocateIfNeeded(ref histDepth[i], descriptor,
                    FilterMode.Point, TextureWrapMode.Clamp, name: "_OceanCloudHistoryDepth" + i);
            return changed;
        }

        private void PruneSecondaryCameras()
        {
            if (secondaryHistory.Count == 0)
                return;
            staleSecondaryKeys.Clear();
            foreach (var pair in secondaryHistory)
            {
                if (pair.Value.Camera == null)
                    staleSecondaryKeys.Add(pair.Key);
            }
            for (int i = 0; i < staleSecondaryKeys.Count; ++i)
            {
                int key = staleSecondaryKeys[i];
                secondaryHistory[key].Dispose();
                secondaryHistory.Remove(key);
            }
        }

        private bool DispatchCloudFrame(CommandBuffer cmd, Camera camera, int fullWidth, int fullHeight,
            Matrix4x4 projection, Matrix4x4 viewProj)
        {
            if (preparedCamera != camera)
                return false;

            PruneSecondaryCameras();
            int width = Mathf.Max(1, (fullWidth + 1) / 2);
            int height = Mathf.Max(1, (fullHeight + 1) / 2);
            bool usePrimary = camera.cameraType == CameraType.Game
                && (historyCamera == null || historyCamera == camera);

            if (usePrimary)
            {
                bool resized = AllocateCloudBuffers(width, height, ref raymarchBuffer, ref depthStepsBuffer,
                    historyColor, historyDepth);
                DispatchCloudFrameCore(cmd, camera, width, height, projection, viewProj, resized,
                    raymarchBuffer, depthStepsBuffer, historyColor, historyDepth,
                    ref historyCamera, ref historyValid, ref historyIndex, ref frameIndex,
                    ref previousViewProj, ref previousProjection, ref previousCameraPosition,
                    ref previousCameraRotation, ref previousInputs, ref previousFrameTime);
                return true;
            }

            int id = camera.GetInstanceID();
            if (!secondaryHistory.TryGetValue(id, out CameraTemporalState state))
            {
                state = new CameraTemporalState(camera);
                secondaryHistory.Add(id, state);
            }
            bool secResized = AllocateCloudBuffers(width, height, ref state.RaymarchBuffer, ref state.DepthStepsBuffer,
                state.HistoryColor, state.HistoryDepth);
            DispatchCloudFrameCore(cmd, camera, width, height, projection, viewProj, secResized,
                state.RaymarchBuffer, state.DepthStepsBuffer, state.HistoryColor, state.HistoryDepth,
                ref state.HistoryCamera, ref state.HistoryValid, ref state.HistoryIndex, ref state.FrameIndex,
                ref state.PreviousViewProj, ref state.PreviousProjection, ref state.PreviousCameraPosition,
                ref state.PreviousCameraRotation, ref state.PreviousInputs, ref state.PreviousFrameTime);
            return true;
        }

        private void DispatchCloudFrameCore(CommandBuffer cmd, Camera camera, int width, int height,
            Matrix4x4 projection, Matrix4x4 viewProj, bool resized,
            RTHandle raymarchTarget, RTHandle depthStepsTarget, RTHandle[] histColor, RTHandle[] histDepth,
            ref Camera stateCamera, ref bool stateValid, ref int stateHistoryIndex, ref int stateFrameIndex,
            ref Matrix4x4 statePrevViewProj, ref Matrix4x4 statePrevProjection, ref Vector3 statePrevPosition,
            ref Quaternion statePrevRotation, ref CloudInputs statePrevInputs, ref float statePrevFrameTime)
        {
            bool probeFrame = deterministicCamera == camera;
            if (probeFrame)
                deterministicCamera = null;
            var inputs = GetInputs(preparedSun);
            var atmosphere = GetAtmosphere();
            var transform = camera.transform;
            Vector3 position = transform.position;
            float angle = Quaternion.Angle(transform.rotation, statePrevRotation);
            float now = Time.realtimeSinceStartup;
            float elapsed = Mathf.Max(now - statePrevFrameTime, 1f / 120f);
            bool valid = stateValid && !resized && stateCamera == camera && width >= 4 && height >= 4
                && statePrevProjection == projection && angle < 18f && elapsed < 0.5f
                && (position - statePrevPosition).sqrMagnitude < 250f * 250f
                && statePrevInputs.SameAppearance(inputs);
            bool deterministic = probeFrame || !valid;
            float historyWeight = 0.95f * Mathf.Exp(-angle / elapsed / 135f);
            int write = 1 - stateHistoryIndex;
            float flipY = SystemInfo.graphicsUVStartsAtTop ? 1f : 0f;
            var bufferSize = new Vector4(width, height, 1f / width, 1f / height);
            Vector4 windDelta = (inputs.Wind - statePrevInputs.Wind) * 0.001f;
            var compute = volumetricCloudsCompute;
            BindCloudInputs(cmd, raymarchKernel, inputs, atmosphere, bindLighting: true);
            cmd.SetComputeVectorParam(compute, "_CloudCameraPosition", position);
            cmd.SetComputeVectorParam(compute, "_CloudPrevCameraPosition", statePrevPosition);
            cmd.SetComputeVectorParam(compute, "_CloudBufferSize", bufferSize);
            cmd.SetComputeMatrixParam(compute, "_CloudInvViewProj", viewProj.inverse);
            cmd.SetComputeMatrixParam(compute, "_CloudPrevViewProj", statePrevViewProj);
            cmd.SetComputeFloatParam(compute, "_CloudViewFlipY", flipY);
            cmd.SetComputeFloatParam(compute, "_CloudPrevViewFlipY", flipY);
            cmd.SetComputeFloatParam(compute, "_CloudDeterministic", deterministic ? 1f : 0f);
            cmd.SetComputeFloatParam(compute, "_CloudHistoryValid", valid ? 1f : 0f);
            cmd.SetComputeFloatParam(compute, "_CloudHistoryWeight", historyWeight);
            cmd.SetComputeVectorParam(compute, "_CloudHistoryWindDeltaKm", windDelta);
            cmd.SetComputeIntParam(compute, "_CloudFrameIndex", stateFrameIndex);
            cmd.SetComputeTextureParam(compute, raymarchKernel, "_CloudRaymarchOut", raymarchTarget.nameID);
            cmd.SetComputeTextureParam(compute, raymarchKernel, "_CloudDepthStepsOut", depthStepsTarget.nameID);
            int raymarchWidth = (deterministic || !valid) ? width : (width + 3) / 4;
            int raymarchHeight = (deterministic || !valid) ? height : (height + 3) / 4;
            cmd.DispatchCompute(compute, raymarchKernel, (raymarchWidth + 7) / 8, (raymarchHeight + 7) / 8, 1);
            ++RaymarchDispatchCount;

            cmd.SetComputeTextureParam(compute, reprojectKernel, "_CloudRaymarch", raymarchTarget.nameID);
            cmd.SetComputeTextureParam(compute, reprojectKernel, "_CloudDepthSteps", depthStepsTarget.nameID);
            cmd.SetComputeTextureParam(compute, reprojectKernel, "_CloudHistory", histColor[stateHistoryIndex].nameID);
            cmd.SetComputeTextureParam(compute, reprojectKernel, "_CloudHistoryDepth", histDepth[stateHistoryIndex].nameID);
            cmd.SetComputeTextureParam(compute, reprojectKernel, "_CloudHistoryOut", histColor[write].nameID);
            cmd.SetComputeTextureParam(compute, reprojectKernel, "_CloudHistoryDepthOut", histDepth[write].nameID);
            cmd.DispatchCompute(compute, reprojectKernel, (width + 7) / 8, (height + 7) / 8, 1);

            cmd.SetGlobalTexture(ColorBufferId, histColor[write].nameID);
            cmd.SetGlobalTexture(DepthBufferId, histDepth[write].nameID);
            cmd.SetGlobalTexture(WeatherDebugId, inputs.Weather);
            cmd.SetGlobalTexture(CirrusDebugId, inputs.CirrusOverride ?? inputs.Weather);
            cmd.SetGlobalFloat("_OceanCloudDebugCirrusOverride", inputs.CirrusOverride != null ? 1f : 0f);
            cmd.SetGlobalVector("_OceanCloudBufferSize", bufferSize);
            cmd.SetGlobalMatrix("_OceanCloudInvViewProj", viewProj.inverse);
            cmd.SetGlobalVector("_OceanCloudCameraPosition", position);

            statePrevViewProj = viewProj;
            statePrevProjection = projection;
            statePrevPosition = position;
            statePrevRotation = transform.rotation;
            statePrevFrameTime = now;
            statePrevInputs = inputs;
            stateCamera = camera;
            stateHistoryIndex = write;
            stateValid = true;
            stateFrameIndex = (stateFrameIndex + 1) & 1023;
        }

        protected override void Dispose(bool disposing)
        {
            if (ActiveInstance == this)
            {
                ClearFrameGlobals(null);
                Shader.SetGlobalFloat(WeightId, 0f);
                Shader.SetGlobalTexture(ColorBufferId, null);
                Shader.SetGlobalTexture(DepthBufferId, null);
                Shader.SetGlobalTexture(WeatherDebugId, null);
                Shader.SetGlobalTexture(CirrusDebugId, null);
                Shader.SetGlobalFloat("_OceanCloudDebugCirrusOverride", 0f);
                Shader.SetGlobalVector("_OceanCloudBufferSize", Vector4.zero);
                Shader.SetGlobalMatrix("_OceanCloudInvViewProj", Matrix4x4.zero);
                Shader.SetGlobalVector("_OceanCloudCameraPosition", Vector4.zero);
                ActiveInstance = null;
            }
            ReleaseTexture(ref shapeNoise3D);
            ReleaseTexture(ref detailNoise3D);
            ReleaseTexture(ref weatherMap2D);
            ReleaseTexture(ref cloudShadowTemp);
            ReleaseTexture(ref cloudShadowMap);
            ReleaseTexture(ref cloudSkyEnvMap);
            ReleaseHandle(ref raymarchBuffer);
            ReleaseHandle(ref depthStepsBuffer);
            for (int i = 0; i < historyColor.Length; ++i)
            {
                ReleaseHandle(ref historyColor[i]);
                ReleaseHandle(ref historyDepth[i]);
            }
            foreach (var state in secondaryHistory.Values)
                state.Dispose();
            secondaryHistory.Clear();
            CoreUtils.Destroy(compositeMaterial);
            compositeMaterial = null;
            preparedCamera = null;
            envValid = false;
            noiseBaked = false;
            ResetHistory();
            base.Dispose(disposing);
        }

        private static void ReleaseTexture(ref RenderTexture texture)
        {
            if (texture != null)
            {
                texture.Release();
                CoreUtils.Destroy(texture);
                texture = null;
            }
        }

        private static void ReleaseHandle(ref RTHandle handle)
        {
            handle?.Release();
            handle = null;
        }

        private readonly struct CloudInputs
        {
            public readonly Vector3 Sun;
            public readonly float Weight;
            public readonly Vector4 Coverage, Layer, Cirrus, Light, Wind, Night, Zenith, Horizon;
            public readonly Texture Weather, CirrusOverride;

            public CloudInputs(Vector3 sun, Texture weather, Texture cirrusOverride)
            {
                Sun = sun;
                Weather = weather;
                CirrusOverride = cirrusOverride;
                Weight = Mathf.Clamp01(Shader.GetGlobalFloat(WeightId));
                Coverage = Shader.GetGlobalVector(CloudParams0Id);
                Layer = Shader.GetGlobalVector(LayerId);
                Cirrus = Shader.GetGlobalVector(CirrusId);
                Light = Shader.GetGlobalVector(LightId);
                Wind = Shader.GetGlobalVector(WindId);
                Night = Shader.GetGlobalVector(OceanAtmosphereController.NightColorId);
                Zenith = Shader.GetGlobalVector("_OceanGlobalZenithColor");
                Horizon = Shader.GetGlobalVector("_OceanGlobalHorizonColor");
            }

            public bool SameAppearance(in CloudInputs other) =>
                Vector3.Dot(Sun, other.Sun) > 0.99985f && Mathf.Approximately(Weight, other.Weight)
                && Coverage == other.Coverage && Layer == other.Layer && Cirrus == other.Cirrus && Light == other.Light
                && Night == other.Night && Zenith == other.Zenith && Horizon == other.Horizon
                && Weather == other.Weather && CirrusOverride == other.CirrusOverride;
        }

        private sealed class ShadowAndEnvPass : ScriptableRenderPass
        {
            private readonly OceanVolumetricCloudsRendererFeature owner;

            public ShadowAndEnvPass(OceanVolumetricCloudsRendererFeature owner) => this.owner = owner;

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                CommandBuffer cmd = CommandBufferPool.Get("Ocean Cloud Shadow & Sky Environment");
                try
                {
                    owner.PrepareClouds(cmd, renderingData.cameraData.camera, GetSunDirection(ref renderingData),
                        enableSkyComposite: true);
                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                }
            }
        }

        private sealed class CompositePass : ScriptableRenderPass
        {
            private readonly OceanVolumetricCloudsRendererFeature owner;

            public CompositePass(OceanVolumetricCloudsRendererFeature owner)
            {
                this.owner = owner;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                CommandBuffer cmd = CommandBufferPool.Get("Ocean Volumetric Cloud Composite");
                try
                {
                    ref CameraData data = ref renderingData.cameraData;
                    var descriptor = data.cameraTargetDescriptor;
                    Matrix4x4 projection = data.GetGPUProjectionMatrixNoJitter();
                    Matrix4x4 viewProj = projection * data.GetViewMatrix();
                    if (owner.DispatchCloudFrame(cmd, data.camera, descriptor.width, descriptor.height,
                        projection, viewProj))
                    {
                        CoreUtils.DrawFullScreen(cmd, owner.compositeMaterial);
                        cmd.SetGlobalFloat(CameraReadyId, 0f);
                    }
                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                }
            }
        }

        private sealed class CameraTemporalState : IDisposable
        {
            public readonly Camera Camera;
            public RTHandle RaymarchBuffer, DepthStepsBuffer;
            public readonly RTHandle[] HistoryColor = new RTHandle[2];
            public readonly RTHandle[] HistoryDepth = new RTHandle[2];
            public Camera HistoryCamera;
            public bool HistoryValid;
            public int HistoryIndex, FrameIndex;
            public Matrix4x4 PreviousViewProj, PreviousProjection;
            public Vector3 PreviousCameraPosition;
            public Quaternion PreviousCameraRotation;
            public CloudInputs PreviousInputs;
            public float PreviousFrameTime;

            public CameraTemporalState(Camera camera) => Camera = camera;

            public void Reset()
            {
                HistoryValid = false;
                HistoryCamera = null;
                FrameIndex = 0;
            }

            public void Dispose()
            {
                ReleaseHandle(ref RaymarchBuffer);
                ReleaseHandle(ref DepthStepsBuffer);
                for (int i = 0; i < HistoryColor.Length; ++i)
                {
                    ReleaseHandle(ref HistoryColor[i]);
                    ReleaseHandle(ref HistoryDepth[i]);
                }
                Reset();
            }
        }
    }
}
