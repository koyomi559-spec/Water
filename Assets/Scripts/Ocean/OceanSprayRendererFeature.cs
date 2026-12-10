using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public enum SprayDebugMode { None = 0, EmitHeat = 1, TypeAndLife = 2, BacklitScatter = 3, Overdraw = 4 }

    public sealed class OceanSprayRendererFeature : ScriptableRendererFeature
    {
        public const int MaxParticles = 8192;
        public const int EmitGridSize = 64;
        public const float WindowExtentMeters = 100f;
        public const int DefaultWarmupSteps = 60;
        private const RenderPassEvent SprayPassEvent = RenderPassEvent.AfterRenderingTransparents;
        private const int ParticleStride = 5 * 4 * sizeof(float);
        private const float CellSize = WindowExtentMeters / EmitGridSize;
        private const float ForwardOffset = 30f;
        private const float CullRadius = 115f;
        private const uint DefaultSeed = 0xb46a23d9u;

        private static readonly int ParticlesId = Shader.PropertyToID("_SprayParticles");
        private static readonly int DeadPoolId = Shader.PropertyToID("_SprayDeadPool");
        private static readonly int AliveListId = Shader.PropertyToID("_SprayAliveList");
        private static readonly int CountersId = Shader.PropertyToID("_SprayCounters");
        private static readonly int ArgsId = Shader.PropertyToID("_SprayIndirectArgs");
        private static readonly int DebugId = Shader.PropertyToID("_SprayDebugMode");
        private static readonly int CoastTexId = Shader.PropertyToID("_OceanCoastalFieldTex");
        private static readonly int CoastParamsId = Shader.PropertyToID("_OceanCoastalFieldParams");
        private static readonly int WakeTexId = Shader.PropertyToID("_OceanDynamicWaveTex");
        private static readonly int WakeParamsId = Shader.PropertyToID("_OceanDynamicWaveParams");
        private static readonly int[] DisplacementIds =
        {
            Shader.PropertyToID("_OceanSprayDisp0"), Shader.PropertyToID("_OceanSprayDisp1"),
            Shader.PropertyToID("_OceanSprayDisp2")
        };
        private static readonly int[] SimulationGlobals =
        {
            Shader.PropertyToID("_OceanCoastalFieldBounds"), Shader.PropertyToID("_OceanCoastalWaveParams"),
            Shader.PropertyToID("_OceanDynamicWaveBounds"), Shader.PropertyToID("_OceanWindDirection"),
            OceanAtmosphereVfxController.SprayEmissionId, OceanAtmosphereVfxController.SprayAppearanceId,
            OceanAtmosphereVfxController.SprayLayerScalesId
        };

        [SerializeField] private ComputeShader sprayCompute;
        [SerializeField] private Shader sprayShader;
        [SerializeField] private Texture2D sprayFlipbook;
        [SerializeField] private RenderPassEvent passEvent = SprayPassEvent;
        [SerializeField] private SprayDebugMode debugMode = SprayDebugMode.None;

        internal static OceanSprayRendererFeature ActiveInstance { get; private set; }

        private ComputeBuffer particles, deadPool, aliveList, counters, indirectArgs;
        private Material material;
        private MaterialPropertyBlock drawProperties;
        private SprayPass pass;
        private int initKernel, prepareKernel, updateKernel, emitKernel;
        private int lastFrame;
        private uint simStep, seed;
        private float frozenOceanTime;
        private bool initialized, frozenAfterWarmup;

        public override void Create()
        {
            passEvent = SprayPassEvent;
            ReleaseResources();
            ResetPool();
            pass = null;
            if (ActiveInstance == this)
            {
                ActiveInstance = null;
                Shader.SetGlobalFloat(DebugId, 0f);
            }
#if UNITY_EDITOR
            if (sprayCompute == null)
                sprayCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/OceanSprayGPU.compute");
            if (sprayShader == null)
                sprayShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shader/OceanSprayGPU.shader");
            if (sprayFlipbook == null)
                sprayFlipbook = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/Ocean/OceanSprayFlipbook.png");
#endif
            if (sprayShader == null)
                sprayShader = Shader.Find("Water/Ocean Spray GPU");
            if (sprayCompute == null || sprayShader == null || !sprayShader.isSupported || !SystemInfo.supportsComputeShaders
                || !SystemInfo.supportsIndirectArgumentsBuffer)
                return;

            initKernel = sprayCompute.FindKernel("CS_InitPool");
            prepareKernel = sprayCompute.FindKernel("CS_PrepareStep");
            updateKernel = sprayCompute.FindKernel("CS_UpdateSpray");
            emitKernel = sprayCompute.FindKernel("CS_EmitSpray");
            pass = new SprayPass(this) { renderPassEvent = passEvent };
            if (isActive)
                ActiveInstance = this;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraData data = renderingData.cameraData;
            if (pass == null || data.renderType == CameraRenderType.Overlay
                || !CanRender(data.camera, data.cameraType))
                return;

            if (Shader.GetGlobalFloat(OceanAtmosphereVfxController.GpuSprayWeightId) <= 0f)
            {
                ResetPool();
                return;
            }

            ActiveInstance = this;
            renderer.EnqueuePass(pass);
        }

        private static bool CanRender(Camera camera, CameraType cameraType) =>
            camera != null && !camera.orthographic && cameraType != CameraType.Preview
            && cameraType != CameraType.Reflection && !OceanPlanarReflection.IsRenderingPlanarReflection;

        public void ResetPool()
        {
            initialized = false;
            frozenAfterWarmup = false;
            lastFrame = int.MinValue;
            simStep = 0;
            seed = DefaultSeed;
        }

        public bool WarmupDeterministic(Camera camera, double targetTimeSeconds, int steps = DefaultWarmupSteps,
            float fixedStepSeconds = 1f / 60f)
        {
            if (pass == null || !isActive || camera == null || !CanRender(camera, camera.cameraType)
                || Shader.GetGlobalFloat(OceanAtmosphereVfxController.GpuSprayWeightId) <= 0f
                || !double.IsFinite(targetTimeSeconds) || targetTimeSeconds < 0.0
                || !float.IsFinite(fixedStepSeconds) || fixedStepSeconds <= 0f
                || (camera.TryGetComponent(out UniversalAdditionalCameraData cameraData)
                    && cameraData.renderType == CameraRenderType.Overlay))
                return false;

            EnsureResources();
            ResetPool();
            long timeBits = BitConverter.DoubleToInt64Bits(targetTimeSeconds);
            seed = DefaultSeed ^ unchecked((uint)timeBits ^ (uint)(timeBits >> 32));
            using var cmd = new CommandBuffer { name = "Ocean Spray Deterministic Warmup" };
            InitializePool(cmd);
            if (steps > 0)
            {
                BindSimulation(cmd, camera, fixedStepSeconds);
                for (int i = 0; i < steps; ++i)
                    Step(cmd, deterministic: true);
            }
            Graphics.ExecuteCommandBuffer(cmd);
            lastFrame = Time.frameCount;
            frozenOceanTime = Shader.GetGlobalFloat(FFTOceanSurface.SimulationTimeId);
            frozenAfterWarmup = true;
            return true;
        }

        private void EnsureResources()
        {
            particles ??= new ComputeBuffer(MaxParticles, ParticleStride);
            deadPool ??= new ComputeBuffer(MaxParticles, sizeof(uint));
            aliveList ??= new ComputeBuffer(MaxParticles, sizeof(uint));
            counters ??= new ComputeBuffer(3, sizeof(int));
            indirectArgs ??= new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            if (material == null)
                material = CoreUtils.CreateEngineMaterial(sprayShader);
        }

        private void InitializePool(CommandBuffer cmd)
        {
            cmd.SetComputeBufferParam(sprayCompute, initKernel, ParticlesId, particles);
            cmd.SetComputeBufferParam(sprayCompute, initKernel, DeadPoolId, deadPool);
            cmd.SetComputeBufferParam(sprayCompute, initKernel, CountersId, counters);
            cmd.SetComputeBufferParam(sprayCompute, initKernel, ArgsId, indirectArgs);
            cmd.DispatchCompute(sprayCompute, initKernel, MaxParticles / 64, 1, 1);
            initialized = true;
        }

        private void SimulateFrame(CommandBuffer cmd, Camera camera)
        {
            if (lastFrame == Time.frameCount || (frozenAfterWarmup
                && frozenOceanTime.Equals(Shader.GetGlobalFloat(FFTOceanSurface.SimulationTimeId))))
                return;

            float dt = Application.isPlaying ? Mathf.Min(Time.deltaTime, 1f / 15f) : 1f / 60f;
            if (dt <= 0f && initialized)
                return;

            frozenAfterWarmup = false;
            lastFrame = Time.frameCount;
            if (!initialized)
                InitializePool(cmd);
            if (dt > 0f)
            {
                BindSimulation(cmd, camera, dt);
                Step(cmd, deterministic: false);
            }
        }

        private void Step(CommandBuffer cmd, bool deterministic)
        {
            cmd.SetComputeIntParam(sprayCompute, "_SprayStep", unchecked((int)simStep++));
            cmd.SetComputeIntParam(sprayCompute, "_SpraySeed", unchecked((int)seed));
            cmd.SetComputeIntParam(sprayCompute, "_SprayDeterministic", deterministic ? 1 : 0);
            cmd.DispatchCompute(sprayCompute, prepareKernel, 1, 1, 1);
            cmd.DispatchCompute(sprayCompute, updateKernel, MaxParticles / 64, 1, 1);
            cmd.DispatchCompute(sprayCompute, emitKernel, EmitGridSize / 8, EmitGridSize / 8, 1);
        }

        private void BindSimulation(CommandBuffer cmd, Camera camera, float dt)
        {
            FFTOceanSurface surface = FindSurface(camera);
            var bands = surface != null ? surface.Bands : null;
            Vector4 weights = surface != null ? surface.BandWeights : Vector4.zero;
            Vector4 tiling = Vector4.zero;
            Vector4 texelOffset = Vector4.zero;
            for (int i = 0; i < DisplacementIds.Length; i++)
            {
                var band = bands != null && i < bands.Count ? bands[i] : null;
                RenderTexture displacement = band != null ? band.DisplacementAndFoam : null;
                Texture texture = Texture2D.blackTexture;
                if (band != null && band.isActiveAndEnabled && band.GeneratedLengthScale > 0f
                    && displacement != null && displacement.IsCreated())
                {
                    texture = displacement;
                    tiling[i] = 1f / band.GeneratedLengthScale;
                    texelOffset[i] = 0.5f / displacement.width;
                }
                else
                {
                    weights[i] = 0f;
                }
                BindWaveTexture(cmd, DisplacementIds[i], texture);
            }
            cmd.SetComputeVectorParam(sprayCompute, "_SprayBandTiling", tiling);
            cmd.SetComputeVectorParam(sprayCompute, "_SprayBandTexelOffset", texelOffset);
            cmd.SetComputeVectorParam(sprayCompute, "_SprayBandWeights", weights);
            foreach (int property in SimulationGlobals)
                cmd.SetComputeVectorParam(sprayCompute, property, Shader.GetGlobalVector(property));
            cmd.SetComputeFloatParam(sprayCompute, OceanAtmosphereVfxController.GpuSprayWeightId,
                Shader.GetGlobalFloat(OceanAtmosphereVfxController.GpuSprayWeightId));

            Texture coast = GetTexture2D(CoastTexId);
            BindWaveTexture(cmd, CoastTexId, coast != null ? coast : Texture2D.blackTexture);
            cmd.SetComputeVectorParam(sprayCompute, CoastParamsId,
                coast != null ? Shader.GetGlobalVector(CoastParamsId) : Vector4.zero);
            Texture wake = GetTexture2D(WakeTexId);
            cmd.SetComputeTextureParam(sprayCompute, emitKernel, WakeTexId, wake != null ? wake : Texture2D.blackTexture);
            cmd.SetComputeVectorParam(sprayCompute, WakeParamsId,
                wake != null ? Shader.GetGlobalVector(WakeParamsId) : Vector4.zero);

            Transform view = camera.transform;
            Vector3 position = view.position;
            Vector3 forward = view.forward;
            Vector2 forwardXZ = new Vector2(forward.x, forward.z).normalized;
            Vector2 center = new Vector2(position.x, position.z) + forwardXZ * ForwardOffset;
            cmd.SetComputeVectorParam(sprayCompute, "_SprayCamera",
                new Vector4(position.x, position.z, CullRadius, surface != null ? surface.transform.position.y : 0f));
            cmd.SetComputeVectorParam(sprayCompute, "_SprayWindow", new Vector4(
                Mathf.Floor(center.x / CellSize) - EmitGridSize / 2,
                Mathf.Floor(center.y / CellSize) - EmitGridSize / 2, CellSize, dt));

            cmd.SetComputeBufferParam(sprayCompute, prepareKernel, CountersId, counters);
            cmd.SetComputeBufferParam(sprayCompute, prepareKernel, ArgsId, indirectArgs);
            BindPool(cmd, updateKernel);
            BindPool(cmd, emitKernel);
        }

        private static FFTOceanSurface FindSurface(Camera camera)
        {
            FFTOceanSurface fallback = null;
            var surfaces = FFTOceanSurface.ActiveSurfaces;
            for (int i = 0; i < surfaces.Count; i++)
            {
                FFTOceanSurface surface = surfaces[i];
                if (surface == null || !surface.isActiveAndEnabled)
                    continue;
                if (surface.gameObject.scene == camera.gameObject.scene)
                    return surface;
                if (fallback == null)
                    fallback = surface;
            }
            return fallback;
        }

        private static Texture GetTexture2D(int id)
        {
            Texture texture = Shader.GetGlobalTexture(id);
            return texture != null && texture.dimension == TextureDimension.Tex2D
                && (!(texture is RenderTexture target) || target.IsCreated()) ? texture : null;
        }

        private void BindWaveTexture(CommandBuffer cmd, int id, Texture texture)
        {
            cmd.SetComputeTextureParam(sprayCompute, updateKernel, id, texture);
            cmd.SetComputeTextureParam(sprayCompute, emitKernel, id, texture);
        }

        private void BindPool(CommandBuffer cmd, int kernel)
        {
            cmd.SetComputeBufferParam(sprayCompute, kernel, ParticlesId, particles);
            cmd.SetComputeBufferParam(sprayCompute, kernel, DeadPoolId, deadPool);
            cmd.SetComputeBufferParam(sprayCompute, kernel, AliveListId, aliveList);
            cmd.SetComputeBufferParam(sprayCompute, kernel, CountersId, counters);
            cmd.SetComputeBufferParam(sprayCompute, kernel, ArgsId, indirectArgs);
        }

        private void Draw(CommandBuffer cmd)
        {
            drawProperties ??= new MaterialPropertyBlock();
            drawProperties.SetBuffer(ParticlesId, particles);
            drawProperties.SetBuffer(AliveListId, aliveList);
            drawProperties.SetTexture("_SprayFlipbook", sprayFlipbook != null ? sprayFlipbook : Texture2D.blackTexture);
            drawProperties.SetFloat("_SprayFlipbookReady", sprayFlipbook != null ? 1f : 0f);
            cmd.SetGlobalFloat(DebugId, (float)debugMode);
            cmd.DrawProceduralIndirect(Matrix4x4.identity, material, 0, MeshTopology.Triangles, indirectArgs, 0, drawProperties);
        }

        private void ReleaseResources()
        {
            ReleaseBuffer(ref particles);
            ReleaseBuffer(ref deadPool);
            ReleaseBuffer(ref aliveList);
            ReleaseBuffer(ref counters);
            ReleaseBuffer(ref indirectArgs);
            drawProperties?.Clear();
            CoreUtils.Destroy(material);
            material = null;
        }

        private static void ReleaseBuffer(ref ComputeBuffer buffer)
        {
            buffer?.Release();
            buffer = null;
        }

        protected override void Dispose(bool disposing)
        {
            ReleaseResources();
            ResetPool();
            pass = null;
            if (ActiveInstance == this)
            {
                ActiveInstance = null;
                Shader.SetGlobalFloat(DebugId, 0f);
                Shader.SetGlobalFloat(OceanAtmosphereVfxController.GpuSprayWeightId, 0f);
            }
        }

        private sealed class SprayPass : ScriptableRenderPass
        {
            private readonly OceanSprayRendererFeature owner;
            private readonly ProfilingSampler profiler = new ProfilingSampler("Ocean Spray GPU");

            public SprayPass(OceanSprayRendererFeature owner)
            {
                this.owner = owner;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (Shader.GetGlobalFloat(OceanAtmosphereVfxController.GpuSprayWeightId) <= 0f)
                {
                    owner.ResetPool();
                    return;
                }

                owner.EnsureResources();
                CommandBuffer cmd = CommandBufferPool.Get();
                try
                {
                    using (new ProfilingScope(cmd, profiler))
                    {
                        owner.SimulateFrame(cmd, renderingData.cameraData.camera);
                        if (owner.initialized)
                            owner.Draw(cmd);
                    }
                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                }
            }

            public override void OnCameraCleanup(CommandBuffer cmd) => cmd.SetGlobalFloat(DebugId, 0f);
        }
    }
}
