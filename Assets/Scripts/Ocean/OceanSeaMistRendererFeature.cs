using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public enum SeaMistDebugMode { None = 0, DensitySlice = 1, InscatterOnly = 2, Transmittance = 3, PointLightHalo = 4 }

    public sealed class OceanSeaMistRendererFeature : ScriptableRendererFeature
    {
        public const int FroxelWidth = 128;
        public const int FroxelHeight = 72;
        public const int FroxelDepth = 64;
        public const float NearDepthMeters = 0.5f;
        public const float FarDepthMeters = 200f;
        private const int MaxLights = 8;
        private const GraphicsFormat FroxelFormat = GraphicsFormat.R16G16B16A16_SFloat;
        private const RenderPassEvent SeaMistEvent = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingOpaques - 1);

        private static readonly int ParamsId = Shader.PropertyToID("_OceanSeaMistParams");
        private static readonly int ViewProjId = Shader.PropertyToID("_OceanSeaMistViewProj");
        private static readonly int CameraId = Shader.PropertyToID("_OceanSeaMistCamPos");
        private static readonly int TextureId = Shader.PropertyToID("_OceanSeaMistFroxelTex");
        private static readonly int DebugId = Shader.PropertyToID("_MistDebugMode");
        private static readonly int MainWaveId = Shader.PropertyToID("_OceanMainWaveParams");
        private static readonly int CoastParamsId = Shader.PropertyToID("_OceanCoastalFieldParams");
        private static readonly int ShadowParamsId = Shader.PropertyToID("_OceanCloudShadowParams");
        private static readonly int ShadowMatrixId = Shader.PropertyToID("_OceanCloudShadowMatrix");

        [SerializeField] private ComputeShader seaMistCompute;
        [SerializeField] private RenderPassEvent passEvent = SeaMistEvent;
        [SerializeField] private SeaMistDebugMode debugMode = SeaMistDebugMode.None;

        internal static OceanSeaMistRendererFeature ActiveInstance { get; private set; }

        private sealed class CameraTemporalState
        {
            public readonly RTHandle[] history = new RTHandle[2];
            public int historyIndex;
            public int jitterFrame;
            public Matrix4x4 previousViewProj;
            public Vector3 previousPosition;
            public Vector3 previousForward;
            public SeaMistDebugMode previousDebug;
            public bool historyValid;

            public void Reset()
            {
                historyValid = false;
                jitterFrame = 0;
            }

            public void Release()
            {
                ReleaseTarget(ref history[0]);
                ReleaseTarget(ref history[1]);
                Reset();
            }
        }

        private readonly Dictionary<Camera, CameraTemporalState> cameraStates = new Dictionary<Camera, CameraTemporalState>();
        private readonly List<Camera> expiredCameras = new List<Camera>();

        internal int ActiveCameraCacheCount => cameraStates.Count;
        private readonly Vector4[] lightPositions = new Vector4[MaxLights];
        private readonly Vector4[] lightColors = new Vector4[MaxLights];
        private readonly Vector4[] lightDirections = new Vector4[MaxLights];
        private readonly Vector3[] ambientDirections = { Vector3.up };
        private readonly Color[] ambientSamples = new Color[1];
        private RTHandle integrated;
        private Texture3D fallbackNoise;
        private SeaMistPass pass;
        private int injectKernel, accumulateKernel;
        private Camera deterministicCamera;
        private bool deterministicPending;

        public static float ComputeSliceDepth(float normalizedW) =>
            NearDepthMeters * Mathf.Pow(FarDepthMeters / NearDepthMeters, Mathf.Clamp01(normalizedW));

        public static float ComputeSliceW(float linearDepthMeters) =>
            Mathf.Log(Mathf.Clamp(linearDepthMeters, NearDepthMeters, FarDepthMeters) / NearDepthMeters)
                / Mathf.Log(FarDepthMeters / NearDepthMeters);

        public override void Create()
        {
            pass = null;
            ResetHistory();
            deterministicPending = false;
            deterministicCamera = null;
            passEvent = SeaMistEvent;
#if UNITY_EDITOR
            if (seaMistCompute == null)
                seaMistCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/OceanSeaMistFroxel.compute");
#endif
            if (seaMistCompute == null)
                return;

            injectKernel = seaMistCompute.FindKernel("CS_InjectAndScatter");
            accumulateKernel = seaMistCompute.FindKernel("CS_AccumulateSlices");
            pass = new SeaMistPass(this) { renderPassEvent = passEvent };
            if (isActive)
                ActiveInstance = this;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraData data = renderingData.cameraData;
            Camera camera = data.camera;
            if (pass == null || camera == null || camera.orthographic || data.renderType == CameraRenderType.Overlay
                || data.cameraType == CameraType.Preview || data.cameraType == CameraType.Reflection
                || OceanPlanarReflection.IsRenderingPlanarReflection)
                return;

            if (Shader.GetGlobalFloat(OceanAtmosphereVfxController.VolumetricMistWeightId) <= 0f)
            {
                ResetHistory();
                return;
            }

            ActiveInstance = this;
            renderer.EnqueuePass(pass);
        }

        public void ResetHistory()
        {
            foreach (KeyValuePair<Camera, CameraTemporalState> entry in cameraStates)
                entry.Value.Reset();
        }

        public void RequestDeterministicNextFrame(Camera camera = null)
        {
            deterministicPending = true;
            deterministicCamera = camera;
        }

        private static RenderTextureDescriptor CreateFroxelDescriptor() =>
            new RenderTextureDescriptor(FroxelWidth, FroxelHeight, FroxelFormat, 0)
            {
                dimension = TextureDimension.Tex3D,
                volumeDepth = FroxelDepth,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false
            };

        private bool EnsureResources()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures
                || !SystemInfo.IsFormatSupported(FroxelFormat, FormatUsage.LoadStore)
                || !SystemInfo.IsFormatSupported(FroxelFormat, FormatUsage.Linear)
                || !SystemInfo.IsFormatSupported(FroxelFormat, FormatUsage.Render))
                return false;

            RenderTextureDescriptor descriptor = CreateFroxelDescriptor();
            if (EnsureTarget(ref integrated, descriptor, "Ocean Sea Mist Integrated"))
                ResetHistory();
            if (fallbackNoise == null)
            {
                fallbackNoise = new Texture3D(1, 1, 1, TextureFormat.RGBA32, false)
                    { name = "Ocean Sea Mist Noise Fallback", hideFlags = HideFlags.HideAndDontSave };
                fallbackNoise.SetPixels(new[] { Color.gray });
                fallbackNoise.Apply(false, true);
            }
            return IsTargetReady(integrated);
        }

        private CameraTemporalState EnsureCameraState(Camera camera)
        {
            if (cameraStates.Count > 1)
                PruneExpiredCameras();
            if (!cameraStates.TryGetValue(camera, out CameraTemporalState state))
            {
                state = new CameraTemporalState();
                cameraStates.Add(camera, state);
            }

            RenderTextureDescriptor descriptor = CreateFroxelDescriptor();
            bool changed = EnsureTarget(ref state.history[0], descriptor, "Ocean Sea Mist History 0");
            changed |= EnsureTarget(ref state.history[1], descriptor, "Ocean Sea Mist History 1");
            if (changed)
                state.Reset();
            return IsTargetReady(state.history[0]) && IsTargetReady(state.history[1]) ? state : null;
        }

        private void PruneExpiredCameras()
        {
            expiredCameras.Clear();
            foreach (KeyValuePair<Camera, CameraTemporalState> entry in cameraStates)
            {
                if (entry.Key == null)
                    expiredCameras.Add(entry.Key);
            }
            for (int i = 0; i < expiredCameras.Count; ++i)
            {
                Camera expired = expiredCameras[i];
                cameraStates[expired].Release();
                cameraStates.Remove(expired);
            }
            expiredCameras.Clear();
        }

        private static bool IsTargetReady(RTHandle target) =>
            target != null && target.rt != null && target.rt.IsCreated();

        private static bool EnsureTarget(ref RTHandle target, RenderTextureDescriptor descriptor, string name)
        {
            if (target != null && (target.rt == null || !target.rt.IsCreated()))
                ReleaseTarget(ref target);
            return RenderingUtils.ReAllocateIfNeeded(ref target, descriptor, FilterMode.Bilinear,
                TextureWrapMode.Clamp, name: name);
        }

        private void BindInjectionInputs(CommandBuffer cmd, NativeArray<VisibleLight> visibleLights, int mainLightIndex)
        {
            var compute = seaMistCompute;
            Texture wave = BindTexture2D(cmd, "_OceanMainDisplacementTex", Shader.GetGlobalTexture("_OceanMainDisplacementTex"),
                Texture2D.blackTexture);
            Texture coast = BindTexture2D(cmd, "_OceanCoastalFieldTex", Shader.GetGlobalTexture("_OceanCoastalFieldTex"),
                Texture2D.blackTexture);
            Texture shadow = BindTexture2D(cmd, "_OceanCloudShadowMap", Shader.GetGlobalTexture("_OceanCloudShadowMap"),
                Texture2D.whiteTexture);
            cmd.SetComputeVectorParam(compute, MainWaveId, wave != null ? Shader.GetGlobalVector(MainWaveId) : Vector4.zero);
            cmd.SetComputeVectorParam(compute, CoastParamsId, coast != null ? Shader.GetGlobalVector(CoastParamsId) : Vector4.zero);
            cmd.SetComputeVectorParam(compute, ShadowParamsId, shadow != null ? Shader.GetGlobalVector(ShadowParamsId) : Vector4.zero);
            cmd.SetComputeMatrixParam(compute, ShadowMatrixId, Shader.GetGlobalMatrix(ShadowMatrixId));
            cmd.SetComputeFloatParam(compute, "_OceanAerialCloudFlipY", SystemInfo.graphicsUVStartsAtTop ? 1f : 0f);
            cmd.SetComputeFloatParam(compute, "_OceanSimulationTime", Shader.GetGlobalFloat("_OceanSimulationTime"));
            foreach (int property in InjectionVectorGlobals)
                cmd.SetComputeVectorParam(compute, property, Shader.GetGlobalVector(property));

            var clouds = OceanVolumetricCloudsRendererFeature.ActiveInstance;
            RenderTexture shape = clouds != null ? clouds.ShapeNoise3D : null;
            RenderTexture detail = clouds != null ? clouds.DetailNoise3D : null;
            bool noiseReady = clouds != null && clouds.isActive && Shader.GetGlobalFloat("_OceanVolumetricCloudWeight") > 0f
                && shape != null && shape.IsCreated()
                && detail != null && detail.IsCreated();
            cmd.SetComputeFloatParam(compute, "_OceanSeaMistNoiseReady", noiseReady ? 1f : 0f);
            cmd.SetComputeTextureParam(compute, injectKernel, "_OceanSeaMistShapeNoise", noiseReady ? (Texture)shape : fallbackNoise);
            cmd.SetComputeTextureParam(compute, injectKernel, "_OceanSeaMistDetailNoise", noiseReady ? (Texture)detail : fallbackNoise);

            var atmosphere = OceanAtmosphereRendererFeature.ActiveInstance;
            Texture transmittance = atmosphere != null && atmosphere.isActive && atmosphere.HasBakedLuts
                && Shader.GetGlobalFloat(OceanAtmosphereController.PhysicalWeightId) > 0f ? atmosphere.TransmittanceLut : null;
            BindTexture2D(cmd, "_OceanTransmittanceLut", transmittance, Texture2D.whiteTexture);
            BindLights(cmd, visibleLights, mainLightIndex);
        }

        private static readonly int[] InjectionVectorGlobals =
        {
            Shader.PropertyToID("_OceanWetnessGlobalParams"), Shader.PropertyToID("_OceanCoastalFieldBounds"),
            Shader.PropertyToID("_OceanCoastalWaveParams"), Shader.PropertyToID("_OceanWindDirection"),
            Shader.PropertyToID("_OceanSeaMistProfileParams"), Shader.PropertyToID("_OceanSeaMistLightingParams"),
            Shader.PropertyToID("_OceanSeaMistTint")
        };

        private Texture BindTexture2D(CommandBuffer cmd, string name, Texture texture, Texture fallback)
        {
            if (texture != null && (texture.dimension != TextureDimension.Tex2D
                || (texture is RenderTexture target && !target.IsCreated())))
                texture = null;
            cmd.SetComputeTextureParam(seaMistCompute, injectKernel, name, texture != null ? texture : fallback);
            return texture;
        }

        private void BindLights(CommandBuffer cmd, NativeArray<VisibleLight> visibleLights, int mainLightIndex)
        {
            Vector3 sun = Vector3.down;
            Color sunColor = Color.black;
            if (mainLightIndex >= 0 && mainLightIndex < visibleLights.Length)
            {
                VisibleLight main = visibleLights[mainLightIndex];
                sun = -(Vector3)main.localToWorldMatrix.GetColumn(2);
                sunColor = main.finalColor;
            }
            Vector4 physicalSun = Shader.GetGlobalVector(OceanAtmosphereController.PhysicalSunDirectionId);
            if (physicalSun.w > 0.5f && Shader.GetGlobalFloat(OceanAtmosphereController.PhysicalWeightId) > 0f)
                sun = physicalSun;
            sun.Normalize();
            RenderSettings.ambientProbe.Evaluate(ambientDirections, ambientSamples);
            Color ambient = ambientSamples[0] * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.12f, sun.y));
            var compute = seaMistCompute;
            cmd.SetComputeVectorParam(compute, "_OceanSeaMistSunDir", sun);
            cmd.SetComputeVectorParam(compute, "_OceanSeaMistSunColor", sunColor);
            cmd.SetComputeVectorParam(compute, "_OceanSeaMistAmbient",
                new Vector4(Mathf.Max(0f, ambient.r), Mathf.Max(0f, ambient.g), Mathf.Max(0f, ambient.b), 0f));

            int count = 0;
            for (int i = 0; i < visibleLights.Length && count < MaxLights; ++i)
            {
                VisibleLight light = visibleLights[i];
                bool spot = light.lightType == LightType.Spot;
                if (i == mainLightIndex || (!spot && light.lightType != LightType.Point) || light.range <= 0f)
                    continue;

                Vector4 position = light.localToWorldMatrix.GetColumn(3);
                position.w = 1f / Mathf.Max(0.0001f, light.range * light.range);
                Vector4 color = light.finalColor;
                color.w = 0f;
                Vector4 direction = new Vector4(0f, 0f, 0f, 1f);
                if (spot)
                {
                    float outer = Mathf.Cos(0.5f * light.spotAngle * Mathf.Deg2Rad);
                    float innerAngle = light.light != null ? light.light.innerSpotAngle : light.spotAngle * 0.8f;
                    float inner = Mathf.Cos(0.5f * innerAngle * Mathf.Deg2Rad);
                    color.w = 1f / Mathf.Max(0.001f, inner - outer);
                    direction = -light.localToWorldMatrix.GetColumn(2);
                    direction.w = -outer * color.w;
                }
                lightPositions[count] = position;
                lightColors[count] = color;
                lightDirections[count] = direction;
                ++count;
            }
            cmd.SetComputeIntParam(compute, "_OceanSeaMistLightCount", count);
            cmd.SetComputeVectorArrayParam(compute, "_OceanSeaMistLightPosRange", lightPositions);
            cmd.SetComputeVectorArrayParam(compute, "_OceanSeaMistLightColorType", lightColors);
            cmd.SetComputeVectorArrayParam(compute, "_OceanSeaMistLightDirSpot", lightDirections);
        }

        private void Dispatch(CommandBuffer cmd, Camera camera, float weight, NativeArray<VisibleLight> lights, int mainLightIndex)
        {
            CameraTemporalState state = EnsureCameraState(camera);
            if (state == null)
                return;

            Matrix4x4 viewProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, false) * camera.worldToCameraMatrix;
            Vector3 position = camera.transform.position;
            Vector3 forward = camera.transform.forward;
            bool deterministic = deterministicPending && (deterministicCamera == null || deterministicCamera == camera);
            bool reuseHistory = state.historyValid && state.previousDebug == debugMode
                && (state.previousPosition - position).sqrMagnitude < 400f && Vector3.Dot(state.previousForward, forward) > 0.82f;
            var settings = new Vector4(1f, NearDepthMeters, FarDepthMeters, weight);
            var temporal = new Vector4(reuseHistory ? 1f : 0f, state.jitterFrame, deterministic ? 1f : 0f,
                SystemInfo.usesReversedZBuffer ? 0f : 1f);

            var compute = seaMistCompute;
            cmd.SetComputeVectorParam(compute, ParamsId, settings);
            cmd.SetComputeVectorParam(compute, CameraId, position);
            cmd.SetComputeMatrixParam(compute, "_OceanSeaMistInvViewProj", viewProj.inverse);
            cmd.SetComputeVectorParam(compute, "_OceanSeaMistTemporalParams", temporal);
            cmd.SetComputeFloatParam(compute, DebugId, (float)debugMode);
            BindInjectionInputs(cmd, lights, mainLightIndex);

            int next = 1 - state.historyIndex;
            cmd.SetComputeMatrixParam(compute, "_OceanSeaMistPrevViewProj", state.previousViewProj);
            cmd.SetComputeVectorParam(compute, "_OceanSeaMistPrevCamPos", state.previousPosition);
            cmd.SetComputeTextureParam(compute, injectKernel, "_OceanSeaMistHistory", state.history[state.historyIndex].rt);
            cmd.SetComputeTextureParam(compute, injectKernel, "_OceanSeaMistHistoryOut", state.history[next].rt);
            cmd.DispatchCompute(compute, injectKernel, FroxelWidth / 8, FroxelHeight / 8, FroxelDepth / 4);

            cmd.SetComputeTextureParam(compute, accumulateKernel, "_OceanSeaMistReprojected", state.history[next].rt);
            cmd.SetComputeTextureParam(compute, accumulateKernel, "_OceanSeaMistIntegratedOut", integrated.rt);
            cmd.DispatchCompute(compute, accumulateKernel, FroxelWidth / 8, FroxelHeight / 8, 1);

            cmd.SetGlobalTexture(TextureId, integrated.rt);
            cmd.SetGlobalVector(ParamsId, settings);
            cmd.SetGlobalVector(CameraId, position);
            cmd.SetGlobalMatrix(ViewProjId, viewProj);
            cmd.SetGlobalFloat(DebugId, (float)debugMode);

            state.historyIndex = next;
            state.historyValid = true;
            state.previousViewProj = viewProj;
            state.previousPosition = position;
            state.previousForward = forward;
            state.previousDebug = debugMode;
            state.jitterFrame = (state.jitterFrame + 1) % 64;
            if (deterministic)
            {
                deterministicPending = false;
                deterministicCamera = null;
            }
        }

        private static void ReleaseTarget(ref RTHandle target)
        {
            target?.Release();
            target = null;
        }

        protected override void Dispose(bool disposing)
        {
            foreach (KeyValuePair<Camera, CameraTemporalState> entry in cameraStates)
                entry.Value.Release();
            cameraStates.Clear();
            expiredCameras.Clear();
            ReleaseTarget(ref integrated);
            CoreUtils.Destroy(fallbackNoise);
            fallbackNoise = null;
            deterministicCamera = null;
            deterministicPending = false;
            pass = null;
            if (ActiveInstance == this)
            {
                ActiveInstance = null;
                Shader.SetGlobalVector(ParamsId, Vector4.zero);
                Shader.SetGlobalFloat(DebugId, 0f);
                Shader.SetGlobalTexture(TextureId, null);
                Shader.SetGlobalVector(CameraId, Vector4.zero);
                Shader.SetGlobalMatrix(ViewProjId, Matrix4x4.zero);
            }
        }

        private sealed class SeaMistPass : ScriptableRenderPass
        {
            private readonly OceanSeaMistRendererFeature owner;
            private readonly ProfilingSampler profiler = new ProfilingSampler("Ocean Sea Mist Froxel");

            public SeaMistPass(OceanSeaMistRendererFeature owner) => this.owner = owner;

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                float weight = Mathf.Clamp01(Shader.GetGlobalFloat(OceanAtmosphereVfxController.VolumetricMistWeightId));
                if (weight <= 0f || !owner.EnsureResources())
                {
                    owner.ResetHistory();
                    return;
                }

                CommandBuffer cmd = CommandBufferPool.Get();
                try
                {
                    using (new ProfilingScope(cmd, profiler))
                    {
                        LightData lights = renderingData.lightData;
                        owner.Dispatch(cmd, renderingData.cameraData.camera, weight, lights.visibleLights, lights.mainLightIndex);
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
                cmd.SetGlobalFloat(DebugId, 0f);
            }
        }
    }
}
