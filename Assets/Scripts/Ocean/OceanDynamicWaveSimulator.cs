using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Water.Ocean
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class OceanDynamicWaveSimulator : MonoBehaviour
    {
        public const int Resolution = 512;
        public const int MaxInteractors = 64;
        public const float MaxSafeCfl = 0.55f;
        internal const int MaxKelvinTrails = 8;
        internal const int MaxTrailNodes = 48;
        private const float NodeSpacing = 0.75f;
        private const float MaxWakeAge = 8f;

        private struct OceanWakeTrailHeader
        {
            public Vector4 boundsMinMax;
            public Vector4 headInfo;
        }

        private struct OceanWakeTrailNode
        {
            public Vector4 posAndArc;
            public Vector4 dirSpeedRad;
            public Vector4 strengthFoam;
            public Vector2 Position => new Vector2(posAndArc.x, posAndArc.y);
            public Vector2 Direction => new Vector2(dirSpeedRad.x, dirSpeedRad.y);
        }

        private const int ThreadGroups = Resolution / 8;
        private const int InteractorStride = 48;
        private const GraphicsFormat OutputFormat = GraphicsFormat.R16G16B16A16_SFloat;

        public static readonly int DynamicWaveTexId = Shader.PropertyToID("_OceanDynamicWaveTex");
        public static readonly int DynamicWaveBoundsId = Shader.PropertyToID("_OceanDynamicWaveBounds");
        public static readonly int DynamicWaveParamsId = Shader.PropertyToID("_OceanDynamicWaveParams");

        private static readonly int CoastalFieldTexId = Shader.PropertyToID("_OceanCoastalFieldTex");
        private static readonly int CoastalFieldBoundsId = Shader.PropertyToID("_OceanCoastalFieldBounds");
        private static readonly int CoastalFieldParamsId = Shader.PropertyToID("_OceanCoastalFieldParams");
        private static readonly int StateInId = Shader.PropertyToID("_WaveStateIn");
        private static readonly int StateOutId = Shader.PropertyToID("_WaveStateOut");
        private static readonly int FoamInId = Shader.PropertyToID("_WakeFoamIn");
        private static readonly int FoamOutId = Shader.PropertyToID("_WakeFoamOut");
        private static readonly int OutputId = Shader.PropertyToID("_OceanDynamicWaveOut");

        private static readonly List<OceanDynamicWaveSimulator> Simulators = new List<OceanDynamicWaveSimulator>();
        public static OceanDynamicWaveSimulator ActiveSimulator { get; private set; }

        [SerializeField] private ComputeShader dynamicWaveCompute;
        [SerializeField] private bool enableDynamicWaves = true;
        [SerializeField] private Transform followTarget;
        [SerializeField, Range(0f, 30f)] private float cameraForwardOffset = 18f;
        [SerializeField] private FFTOceanSurface oceanSurface;
        [SerializeField, Min(1f)] private float domainSizeMeters = 64f;
        [SerializeField, Min(0f)] private float waveSpeed = 2.4f;
        [SerializeField, Min(0f)] private float waveDamping = 0.24f;
        [SerializeField, Min(1e-5f)] private float fixedStepSeconds = 1f / 60f;
        [SerializeField, Min(1)] private int maxSubStepsPerFrame = 2;
        [SerializeField, Range(0.08f, 0.12f)] private float spongeWidth = 0.10f;
        [SerializeField, Min(0f)] private float spongeStrength = 18f;
        [SerializeField, Min(0f)] private float heightScale = 1f;
        [SerializeField, Min(0f)] private float slopeScale = 1.65f;
        [SerializeField, Min(0f)] private float foamScale = 1f;
        [SerializeField, Min(0f)] private float foamDecayRate = 0.38f;
        [SerializeField, Min(0f)] private float obstacleDepthThreshold = 0.05f;
        [SerializeField, Min(0f)] private float maxWaveAmplitude = 0.45f;

        private readonly OceanWaveInteractorData[] interactorData = new OceanWaveInteractorData[MaxInteractors];
        private readonly int[] windowShift = new int[2];
        private RenderTexture stateA, stateB, foamA, foamB, outputTexture;
        private ComputeBuffer interactorBuffer, trailHeaderBuffer, trailNodeBuffer;
        private readonly OceanWakeTrailHeader[] trailHeaders = new OceanWakeTrailHeader[MaxKelvinTrails];
        // Each slot starts with a live head, followed by world-space anchors, newest first.
        private readonly OceanWakeTrailNode[] trailNodes = new OceanWakeTrailNode[MaxKelvinTrails * MaxTrailNodes];
        private readonly int[] trailCounts = new int[MaxKelvinTrails];
        private readonly float[] distanceSinceAnchor = new float[MaxKelvinTrails];
        private readonly bool[] matched = new bool[MaxKelvinTrails];
        private ComputeShader compute;
#if UNITY_EDITOR
        private ComputeShader editorCompute;
#endif
        private int clearKernel, stepKernel, resolveKernel;
        private Vector2Int originCell;
        private float domainSize;
        private float cellSize;
        private bool hasOrigin;
        private int lastPlayFrame = -1;
        private double lastEditorRenderTime;
        private double accumulator;
        private bool probeFrozen;

        private void OnEnable()
        {
            if (ActiveSimulator != null)
                ActiveSimulator.ClearPublishedTexture();
            Simulators.Add(this);
            ActiveSimulator = this;
            lastPlayFrame = -1;
            lastEditorRenderTime = Time.realtimeSinceStartupAsDouble;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        private void OnValidate()
        {
            probeFrozen = false;
        }

        private void OnDisable() => Shutdown();

        private void OnDestroy() => Shutdown();

        private void Shutdown()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            Simulators.Remove(this);
            if (ActiveSimulator == this)
                ActiveSimulator = Simulators.Count > 0 ? Simulators[Simulators.Count - 1] : null;
            ReleaseResources();
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (ActiveSimulator != this || camera.cameraType == CameraType.Preview
                || camera.cameraType == CameraType.Reflection || OceanPlanarReflection.IsRenderingPlanarReflection)
                return;

            if (!enableDynamicWaves)
            {
                ReleaseResources();
                return;
            }

            bool playing = Application.IsPlaying(gameObject);
            if (!playing && probeFrozen && outputTexture != null && outputTexture.IsCreated())
            {
                Publish();
                return;
            }

            double elapsed;
            if (playing)
            {
                if (lastPlayFrame == Time.frameCount)
                    return;
                lastPlayFrame = Time.frameCount;
                elapsed = Time.deltaTime;
                probeFrozen = false;
            }
            else
            {
                double now = Time.realtimeSinceStartupAsDouble;
                elapsed = now - lastEditorRenderTime;
                lastEditorRenderTime = now;
            }

            Camera mainCamera = Camera.main;
            if (!EnsureResources() || !TryGetOrigin(FocusPosition(mainCamera != null ? mainCamera : camera), out Vector2Int focusOrigin))
                return;

            float dt = Mathf.Max(1e-5f, Nonnegative(fixedStepSeconds));
            int maxSteps = Mathf.Max(1, maxSubStepsPerFrame);
            accumulator = Math.Min(accumulator + Math.Max(0d, elapsed), dt * (double)maxSteps);
            int steps = Math.Min(maxSteps, (int)(accumulator / dt));
            accumulator -= steps * (double)dt;

            if (steps > 0)
                Advance(steps, dt, focusOrigin, CollectInteractors());
            else
                PrepareWindow(focusOrigin, moving: false);
            Publish();
        }

        public void ClearSimulation()
        {
            if (!CanSimulate())
                return;

            ClearTextures();
            accumulator = 0d;
            probeFrozen = false;
            lastEditorRenderTime = Time.realtimeSinceStartupAsDouble;
            if (!hasOrigin && TryGetOrigin(FocusPosition(Camera.main), out Vector2Int initialOrigin))
                PrepareWindow(initialOrigin, moving: false);
            Publish();
        }

        public bool StepDeterministic(int steps, float dt, Vector3 focusWorldPos,
            ReadOnlySpan<OceanWaveInteractorData> interactorsOverride = default)
        {
            if (steps < 0 || !(dt > 0f && dt <= float.MaxValue)
                || !CanSimulate() || !TryGetOrigin(focusWorldPos, out Vector2Int focusOrigin))
                return false;

            int count = Math.Min(interactorsOverride.Length, MaxInteractors);
            interactorsOverride.Slice(0, count).CopyTo(interactorData.AsSpan());
            Advance(steps, dt, focusOrigin, count);
            Publish();
            return true;
        }

        public bool WarmupDeterministicForProbe(Camera camera, int warmupSteps, float fixedDt)
        {
            Camera focusCamera = camera != null
                ? camera
                : (Camera.main != null && Camera.main.gameObject.scene == gameObject.scene ? Camera.main : null);
            if (!(fixedDt > 0f && fixedDt <= float.MaxValue) || !CanSimulate()
                || !TryGetOrigin(FocusPosition(focusCamera), out Vector2Int focusOrigin))
                return false;

            ClearTextures();
            accumulator = 0d;
            originCell = focusOrigin;
            hasOrigin = true;
            int count = CollectInteractorsForDeterministicProbe();
            int steps = Mathf.Clamp(warmupSteps, 0, 60);
            if (count > 0 && steps > 0)
                AdvanceSweptWarmup(steps, fixedDt, focusOrigin, count);
            probeFrozen = true;
            Publish();
            return true;
        }

        private int CollectInteractorsForDeterministicProbe()
        {
            float seaLevel = oceanSurface != null ? oceanSurface.transform.position.y : transform.position.y;
            var sources = OceanWaveInteractor.ActiveInteractors;
            int count = 0;
            for (int i = 0; i < sources.Count && count < MaxInteractors; i++)
            {
                OceanWaveInteractor source = sources[i];
                if (source == null || source.gameObject.scene != gameObject.scene)
                    continue;
                if (source.TryBuildInteractorData(seaLevel, out interactorData[count]))
                {
                    count++;
                    continue;
                }

                // EditMode 确定性抓拍时，巡航船无 PlayMode 位移差分，按其预设巡航速度合成确定性交互源（C-42）。
                if (source.TryGetComponent(out OceanWakeCruiseController cruiser) && cruiser.isActiveAndEnabled)
                {
                    Vector3 cruiseVelocity = cruiser.GetDeterministicVelocity();
                    if (cruiseVelocity.sqrMagnitude > 0.25f
                        && source.TryBuildInteractorDataWithVelocity(seaLevel, cruiseVelocity, out interactorData[count]))
                        count++;
                }
            }
            return count;
        }

        private void AdvanceSweptWarmup(int steps, float dt, Vector2Int focusOrigin, int count)
        {
            bool anyMoving = false;
            Span<Vector2> finalXZ = stackalloc Vector2[count];
            Span<Vector2> velXZ = stackalloc Vector2[count];
            for (int k = 0; k < count; k++)
            {
                finalXZ[k] = new Vector2(interactorData[k].positionRadius.x, interactorData[k].positionRadius.z);
                velXZ[k] = new Vector2(interactorData[k].velocityStrength.x, interactorData[k].velocityStrength.z);
                if (velXZ[k].sqrMagnitude > 0.25f)
                    anyMoving = true;
            }

            if (!anyMoving)
            {
                Advance(steps, dt, focusOrigin, count);
                return;
            }

            PrepareWindow(focusOrigin, moving: true);
            Vector2 minXZ = WindowMinXZ;
            compute.SetVector("_WindowMinXZ", new Vector4(minXZ.x, minXZ.y, 0f, 0f));
            compute.SetInt("_Resolution", Resolution);
            compute.SetFloat("_CellSize", cellSize);
            compute.SetFloat("_ObstacleDepthThreshold", Nonnegative(obstacleDepthThreshold));
            Texture coast = Shader.GetGlobalTexture(CoastalFieldTexId);
            compute.SetVector(CoastalFieldBoundsId, Shader.GetGlobalVector(CoastalFieldBoundsId));
            compute.SetVector(CoastalFieldParamsId, coast != null ? Shader.GetGlobalVector(CoastalFieldParamsId) : Vector4.zero);
            Texture coastTexture = coast != null ? coast : Texture2D.blackTexture;

            compute.SetFloat("_SpongeWidth", Mathf.Clamp(Nonnegative(spongeWidth), 0.08f, 0.12f));
            compute.SetFloat("_SpongeStrength", Nonnegative(spongeStrength));
            compute.SetFloat("_MaxWaveAmplitude", Mathf.Min(Nonnegative(maxWaveAmplitude), 65504f));
            compute.SetBuffer(stepKernel, "_WaveInteractors", interactorBuffer);
            compute.SetTexture(stepKernel, CoastalFieldTexId, coastTexture);
            compute.SetInt("_InteractorCount", count);
            compute.SetFloat("_FixedDt", dt);
            compute.SetFloat("_WaveSpeed", Mathf.Min(Nonnegative(waveSpeed), MaxSafeCfl * Mathf.Max(cellSize, 1e-3f) / dt));
            compute.SetFloat("_WaveDamping", Nonnegative(waveDamping));
            compute.SetFloat("_FoamDecayRate", Nonnegative(foamDecayRate));

            // 沿 -velocity 回溯预铺至少 4 秒 Kelvin 轨迹，确保确定性 Lookdev 抓拍产出完整 19.47° V 字尾迹（C-42 / V-07）。
            float sweDuration = steps * dt;
            const float minWakeDuration = 4.0f;
            if (sweDuration < minWakeDuration)
            {
                const float preStepDt = 0.1f;
                int preSteps = Mathf.CeilToInt((minWakeDuration - sweDuration) / preStepDt);
                float actualPreDt = (minWakeDuration - sweDuration) / preSteps;
                for (int p = 0; p < preSteps; p++)
                {
                    float remaining = (minWakeDuration - p * actualPreDt);
                    for (int k = 0; k < count; k++)
                    {
                        Vector2 swept = finalXZ[k] - velXZ[k] * remaining;
                        interactorData[k].positionRadius.x = swept.x;
                        interactorData[k].positionRadius.z = swept.y;
                    }
                    StepTrails(actualPreDt, count);
                }
            }

            // 最后 steps 步同步推进 SWE 近场涟漪与轨迹，末步精确回到船体当前世界位置 finalXZ。
            for (int i = 0; i < steps; i++)
            {
                float remaining = (steps - 1 - i) * dt;
                for (int k = 0; k < count; k++)
                {
                    Vector2 swept = finalXZ[k] - velXZ[k] * remaining;
                    interactorData[k].positionRadius.x = swept.x;
                    interactorData[k].positionRadius.z = swept.y;
                }
                interactorBuffer.SetData(interactorData, 0, 0, count);
                StepTrails(dt, count);
                compute.SetInts("_WindowShiftTexels", windowShift);
                BindInput(stepKernel);
                compute.SetTexture(stepKernel, StateOutId, stateB);
                compute.SetTexture(stepKernel, FoamOutId, foamB);
                compute.Dispatch(stepKernel, ThreadGroups, ThreadGroups, 1);
                (stateA, stateB) = (stateB, stateA);
                (foamA, foamB) = (foamB, foamA);
                windowShift[0] = windowShift[1] = 0;
            }

            UploadTrails();
            BindInput(resolveKernel);
            compute.SetTexture(resolveKernel, CoastalFieldTexId, coastTexture);
            compute.SetTexture(resolveKernel, OutputId, outputTexture);
            compute.Dispatch(resolveKernel, ThreadGroups, ThreadGroups, 1);
        }

        private bool CanSimulate()
        {
            if (!isActiveAndEnabled || ActiveSimulator != this)
                return false;
            if (enableDynamicWaves)
                return EnsureResources();
            ReleaseResources();
            return false;
        }

        private Vector3 FocusPosition(Camera camera)
        {
            if (followTarget != null)
                return followTarget.position;
            if (camera == null)
                return transform.position;
            Vector3 position = camera.transform.position;
            if (cameraForwardOffset > 0f)
            {
                Vector3 forward = camera.transform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude > 1e-6f)
                    position += forward.normalized * cameraForwardOffset;
            }
            return position;
        }

        private bool TryGetOrigin(Vector3 focus, out Vector2Int origin)
        {
            double gridX = Math.Floor(focus.x / cellSize);
            double gridZ = Math.Floor(focus.z / cellSize);
            origin = default;
            if (!(gridX >= int.MinValue + Resolution && gridX <= int.MaxValue - Resolution
                && gridZ >= int.MinValue + Resolution && gridZ <= int.MaxValue - Resolution))
                return false;

            origin = new Vector2Int((int)gridX - Resolution / 2, (int)gridZ - Resolution / 2);
            return true;
        }

        private Vector2 WindowMinXZ => new Vector2(originCell.x * cellSize, originCell.y * cellSize);

        private void PrepareWindow(Vector2Int focusOrigin, bool moving)
        {
            windowShift[0] = windowShift[1] = 0;
            long shiftX = (long)focusOrigin.x - originCell.x;
            long shiftZ = (long)focusOrigin.y - originCell.y;
            bool noOverlap = Math.Abs(shiftX) >= Resolution || Math.Abs(shiftZ) >= Resolution;
            if (hasOrigin && noOverlap)
                ClearTextures();
            if (hasOrigin && !noOverlap && !moving)
                return; // Keep publishing the old origin until a fixed step can move its history.
            if (hasOrigin && !noOverlap)
            {
                windowShift[0] = (int)shiftX;
                windowShift[1] = (int)shiftZ;
            }
            originCell = focusOrigin;
            hasOrigin = true;
        }

        private int CollectInteractors()
        {
            float seaLevel = oceanSurface != null ? oceanSurface.transform.position.y : transform.position.y;
            var sources = OceanWaveInteractor.ActiveInteractors;
            int count = 0;
            for (int i = 0; i < sources.Count && count < MaxInteractors; i++)
            {
                OceanWaveInteractor source = sources[i];
                if (source != null && source.gameObject.scene == gameObject.scene
                    && source.TryBuildInteractorData(seaLevel, out interactorData[count]))
                    count++;
            }
            return count;
        }

        private void Advance(int steps, float dt, Vector2Int focusOrigin, int count)
        {
            PrepareWindow(focusOrigin, moving: steps > 0);
            Vector2 minXZ = WindowMinXZ;
            compute.SetVector("_WindowMinXZ", new Vector4(minXZ.x, minXZ.y, 0f, 0f));
            compute.SetInt("_Resolution", Resolution);
            compute.SetFloat("_CellSize", cellSize);
            compute.SetFloat("_ObstacleDepthThreshold", Nonnegative(obstacleDepthThreshold));
            Texture coast = Shader.GetGlobalTexture(CoastalFieldTexId);
            compute.SetVector(CoastalFieldBoundsId, Shader.GetGlobalVector(CoastalFieldBoundsId));
            compute.SetVector(CoastalFieldParamsId, coast != null ? Shader.GetGlobalVector(CoastalFieldParamsId) : Vector4.zero);
            Texture coastTexture = coast != null ? coast : Texture2D.blackTexture;

            compute.SetFloat("_SpongeWidth", Mathf.Clamp(Nonnegative(spongeWidth), 0.08f, 0.12f));
            compute.SetFloat("_SpongeStrength", Nonnegative(spongeStrength));
            compute.SetFloat("_MaxWaveAmplitude", Mathf.Min(Nonnegative(maxWaveAmplitude), 65504f));
            if (steps > 0)
            {
                if (count > 0)
                    interactorBuffer.SetData(interactorData, 0, 0, count);
                compute.SetBuffer(stepKernel, "_WaveInteractors", interactorBuffer);
                compute.SetTexture(stepKernel, CoastalFieldTexId, coastTexture);
                compute.SetInt("_InteractorCount", count);
                compute.SetFloat("_FixedDt", dt);
                // CPU caps effective speed as well; the compute kernel is the final CFL guard.
                compute.SetFloat("_WaveSpeed", Mathf.Min(Nonnegative(waveSpeed), MaxSafeCfl * Mathf.Max(cellSize, 1e-3f) / dt));
                compute.SetFloat("_WaveDamping", Nonnegative(waveDamping));
                compute.SetFloat("_FoamDecayRate", Nonnegative(foamDecayRate));
                // 将 StepTrails 移出 SWE 子步循环，防止 <30 FPS 多子步下在静态坐标反复老化轨迹（C-42）。
                StepTrails(dt * steps, count);
                for (int i = 0; i < steps; i++)
                {
                    compute.SetInts("_WindowShiftTexels", windowShift);
                    BindInput(stepKernel);
                    compute.SetTexture(stepKernel, StateOutId, stateB);
                    compute.SetTexture(stepKernel, FoamOutId, foamB);
                    compute.Dispatch(stepKernel, ThreadGroups, ThreadGroups, 1);
                    (stateA, stateB) = (stateB, stateA);
                    (foamA, foamB) = (foamB, foamA);
                    windowShift[0] = windowShift[1] = 0;
                }
            }

            UploadTrails();
            BindInput(resolveKernel);
            compute.SetTexture(resolveKernel, CoastalFieldTexId, coastTexture);
            compute.SetTexture(resolveKernel, OutputId, outputTexture);
            compute.Dispatch(resolveKernel, ThreadGroups, ThreadGroups, 1);
        }

        private void StepTrails(float dt, int sourceCount)
        {
            Array.Clear(matched, 0, matched.Length);
            for (int slot = 0; slot < MaxKelvinTrails; slot++)
            {
                int offset = slot * MaxTrailNodes;
                for (int n = 0; n < trailCounts[slot]; n++)
                    trailNodes[offset + n].posAndArc.w += dt;
                while (trailCounts[slot] > 0 && trailNodes[offset + trailCounts[slot] - 1].posAndArc.w > MaxWakeAge)
                    trailCounts[slot]--;
            }

            for (int i = 0; i < sourceCount; i++)
            {
                OceanWaveInteractorData source = interactorData[i];
                Vector2 velocity = new Vector2(source.velocityStrength.x, source.velocityStrength.z);
                float speed = velocity.magnitude;
                if (!(speed > 0.5f && source.velocityStrength.w > 0f && source.foamSubmersion.y > 0f))
                    continue;

                Vector2 pos = new Vector2(source.positionRadius.x, source.positionRadius.z);
                float radius = Mathf.Max(0.25f, source.positionRadius.w);
                float range = Mathf.Max(1.5f, radius * 1.5f + speed * dt * 2.5f);
                int slot = FindTrail(pos, range, dt);
                if (slot < 0)
                    continue;
                matched[slot] = true;
                var node = new OceanWakeTrailNode
                {
                    posAndArc = new Vector4(pos.x, pos.y, 0f, 0f),
                    dirSpeedRad = new Vector4(velocity.x / speed, velocity.y / speed, speed, radius),
                    strengthFoam = new Vector4(source.velocityStrength.w, source.foamSubmersion.x, source.foamSubmersion.y, 1f)
                };
                UpdateTrailHead(slot, node);
            }
        }

        private int FindTrail(Vector2 pos, float range, float dt)
        {
            int free = -1, closest = -1;
            float bestDistanceSq = range * range;
            for (int slot = 0; slot < MaxKelvinTrails; slot++)
            {
                if (matched[slot])
                    continue;
                if (trailCounts[slot] == 0)
                {
                    if (free < 0)
                        free = slot;
                    continue;
                }

                OceanWakeTrailNode head = trailNodes[slot * MaxTrailNodes];
                Vector2 predicted = head.Position + head.Direction * (head.dirSpeedRad.z * dt);
                float distanceSq = (predicted - pos).sqrMagnitude;
                if (distanceSq < bestDistanceSq)
                {
                    closest = slot;
                    bestDistanceSq = distanceSq;
                }
            }
            return closest >= 0 ? closest : free;
        }

        private void UpdateTrailHead(int slot, OceanWakeTrailNode head)
        {
            int offset = slot * MaxTrailNodes;
            if (trailCounts[slot] == 0)
            {
                trailNodes[offset] = trailNodes[offset + 1] = head;
                trailCounts[slot] = 2;
                distanceSinceAnchor[slot] = 0f;
                return;
            }
            if (trailCounts[slot] == 1)
            {
                // The last anchor expired while stopped. Restart spacing at the surviving head.
                trailNodes[offset + 1] = trailNodes[offset];
                trailCounts[slot] = 2;
                distanceSinceAnchor[slot] = 0f;
            }

            OceanWakeTrailNode previous = trailNodes[offset];
            float distance = Vector2.Distance(previous.Position, head.Position);
            float total = distanceSinceAnchor[slot] + distance;
            int crossings = Mathf.FloorToInt(total / NodeSpacing);
            // A long step may cross several anchor positions. Only the newest nodes fit in the buffer.
            int inserted = Mathf.Min(crossings, MaxTrailNodes - 1);
            if (inserted > 0)
            {
                int kept = Mathf.Min(trailCounts[slot] - 1, MaxTrailNodes - 1 - inserted);
                Array.Copy(trailNodes, offset + 1, trailNodes, offset + 1 + inserted, kept);
                trailCounts[slot] = 1 + inserted + kept;
                distanceSinceAnchor[slot] = total % NodeSpacing;
                for (int j = 0; j < inserted; j++)
                {
                    float t = 1f - (distanceSinceAnchor[slot] + j * NodeSpacing) / distance;
                    trailNodes[offset + 1 + j] = new OceanWakeTrailNode
                    {
                        posAndArc = Vector4.Lerp(previous.posAndArc, head.posAndArc, t),
                        dirSpeedRad = Vector4.Lerp(previous.dirSpeedRad, head.dirSpeedRad, t),
                        strengthFoam = Vector4.Lerp(previous.strengthFoam, head.strengthFoam, t)
                    };
                }
            }
            else
                distanceSinceAnchor[slot] = total;
            trailNodes[offset] = head;
        }

        private void UploadTrails()
        {
            int headerCount = 0, uploadEnd = 0;
            for (int slot = 0; slot < MaxKelvinTrails; slot++)
            {
                int count = trailCounts[slot];
                if (count == 0)
                    continue;
                int offset = slot * MaxTrailNodes;
                OceanWakeTrailNode head = trailNodes[offset];
                Vector2 min = head.Position, max = min;
                float arc = 0f;
                for (int n = 1; n < count; n++)
                {
                    Vector2 pos = trailNodes[offset + n].Position;
                    arc += Vector2.Distance(trailNodes[offset + n - 1].Position, pos);
                    trailNodes[offset + n].posAndArc.z = arc;
                    min = Vector2.Min(min, pos);
                    max = Vector2.Max(max, pos);
                }
                trailHeaders[headerCount++] = new OceanWakeTrailHeader
                {
                    boundsMinMax = new Vector4(min.x - 16f, min.y - 16f, max.x + 16f, max.y + 16f),
                    headInfo = new Vector4(offset, count, head.dirSpeedRad.z, head.dirSpeedRad.w)
                };
                uploadEnd = offset + count;
            }
            if (headerCount > 0)
            {
                trailHeaderBuffer.SetData(trailHeaders, 0, 0, headerCount);
                trailNodeBuffer.SetData(trailNodes, 0, 0, uploadEnd);
            }
            compute.SetInt("_KelvinTrailCount", headerCount);
            compute.SetBuffer(resolveKernel, "_KelvinTrailHeaders", trailHeaderBuffer);
            compute.SetBuffer(resolveKernel, "_KelvinTrailNodes", trailNodeBuffer);
        }

        private void BindInput(int kernel)
        {
            compute.SetTexture(kernel, StateInId, stateA);
            compute.SetTexture(kernel, FoamInId, foamA);
        }

        private bool EnsureResources()
        {
            ComputeShader shader = dynamicWaveCompute;
#if UNITY_EDITOR
            if (shader == null)
            {
                if (editorCompute == null)
                    editorCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/OceanDynamicWave.compute");
                shader = editorCompute;
            }
#endif
            float size = Mathf.Max(1f, Nonnegative(domainSizeMeters));
            if (shader != null && compute == shader && outputTexture != null && outputTexture.IsCreated()
                && stateA.IsCreated() && stateB.IsCreated() && foamA.IsCreated() && foamB.IsCreated()
                && interactorBuffer != null && trailHeaderBuffer != null && trailNodeBuffer != null)
            {
                if (domainSize != size)
                {
                    domainSize = size;
                    cellSize = size / Resolution;
                    ClearTextures();
                    hasOrigin = false;
                    accumulator = 0d;
                }
                return true;
            }

            ReleaseResources();
            if (shader == null || !SystemInfo.supportsComputeShaders || !SupportsTexture(OutputFormat)
                || !SystemInfo.IsFormatSupported(OutputFormat, FormatUsage.Linear)
                || !shader.HasKernel("CS_ClearDynamicWave") || !shader.HasKernel("CS_StepDynamicWave")
                || !shader.HasKernel("CS_ResolveDynamicWave"))
                return false;

            compute = shader;
            clearKernel = compute.FindKernel("CS_ClearDynamicWave");
            stepKernel = compute.FindKernel("CS_StepDynamicWave");
            resolveKernel = compute.FindKernel("CS_ResolveDynamicWave");
            var stateFormat = SupportsTexture(GraphicsFormat.R16G16_SFloat) ? GraphicsFormat.R16G16_SFloat : OutputFormat;
            var foamFormat = SupportsTexture(GraphicsFormat.R16_SFloat) ? GraphicsFormat.R16_SFloat : OutputFormat;
            stateA = CreateTexture("Ocean SWE State A", stateFormat, FilterMode.Point);
            stateB = CreateTexture("Ocean SWE State B", stateFormat, FilterMode.Point);
            foamA = CreateTexture("Ocean SWE Foam A", foamFormat, FilterMode.Point);
            foamB = CreateTexture("Ocean SWE Foam B", foamFormat, FilterMode.Point);
            outputTexture = CreateTexture("Ocean Dynamic Wave", OutputFormat, FilterMode.Bilinear);
            if (!stateA.IsCreated() || !stateB.IsCreated() || !foamA.IsCreated()
                || !foamB.IsCreated() || !outputTexture.IsCreated())
            {
                ReleaseResources();
                return false;
            }

            interactorBuffer = new ComputeBuffer(MaxInteractors, InteractorStride);
            trailHeaderBuffer = new ComputeBuffer(MaxKelvinTrails, 32);
            trailNodeBuffer = new ComputeBuffer(MaxKelvinTrails * MaxTrailNodes, 48);
            domainSize = size;
            cellSize = size / Resolution;
            ClearTextures();
            return true;
        }

        private void ClearTextures()
        {
            Array.Clear(trailCounts, 0, trailCounts.Length);
            compute.SetInt("_Resolution", Resolution);
            compute.SetTexture(clearKernel, OutputId, outputTexture);
            compute.SetTexture(clearKernel, StateOutId, stateA);
            compute.SetTexture(clearKernel, FoamOutId, foamA);
            compute.Dispatch(clearKernel, ThreadGroups, ThreadGroups, 1);
            compute.SetTexture(clearKernel, StateOutId, stateB);
            compute.SetTexture(clearKernel, FoamOutId, foamB);
            compute.Dispatch(clearKernel, ThreadGroups, ThreadGroups, 1);
        }

        private void Publish()
        {
            if (!hasOrigin)
                return;
            Vector2 minXZ = WindowMinXZ;
            float invSize = 1f / domainSize;
            Shader.SetGlobalTexture(DynamicWaveTexId, outputTexture);
            Shader.SetGlobalVector(DynamicWaveBoundsId, new Vector4(minXZ.x, minXZ.y, invSize, invSize));
            Shader.SetGlobalVector(DynamicWaveParamsId, new Vector4(1f, Nonnegative(heightScale),
                Nonnegative(slopeScale), Nonnegative(foamScale)));
        }

        private void ClearPublishedTexture()
        {
            if (outputTexture == null || Shader.GetGlobalTexture(DynamicWaveTexId) != outputTexture)
                return;
            Shader.SetGlobalTexture(DynamicWaveTexId, null);
            Shader.SetGlobalVector(DynamicWaveBoundsId, Vector4.zero);
            Shader.SetGlobalVector(DynamicWaveParamsId, Vector4.zero);
        }

        private void ReleaseResources()
        {
            ClearPublishedTexture();
            ReleaseTexture(ref stateA);
            ReleaseTexture(ref stateB);
            ReleaseTexture(ref foamA);
            ReleaseTexture(ref foamB);
            ReleaseTexture(ref outputTexture);
            interactorBuffer?.Release();
            interactorBuffer = null;
            trailHeaderBuffer?.Release();
            trailNodeBuffer?.Release();
            trailHeaderBuffer = trailNodeBuffer = null;
            Array.Clear(trailCounts, 0, trailCounts.Length);
            compute = null;
            hasOrigin = false;
            accumulator = 0d;
            probeFrozen = false;
        }

        private static bool SupportsTexture(GraphicsFormat format)
        {
            return SystemInfo.IsFormatSupported(format, FormatUsage.LoadStore)
                && SystemInfo.IsFormatSupported(format, FormatUsage.Sample);
        }

        private static RenderTexture CreateTexture(string textureName, GraphicsFormat format, FilterMode filter)
        {
            var descriptor = new RenderTextureDescriptor(Resolution, Resolution, format, 0)
            {
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false
            };
            var texture = new RenderTexture(descriptor)
            {
                name = textureName,
                filterMode = filter,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.Create();
            return texture;
        }

        private void ReleaseTexture(ref RenderTexture texture)
        {
            if (texture == null)
                return;
            texture.Release();
            if (Application.IsPlaying(gameObject))
                Destroy(texture);
            else
                DestroyImmediate(texture);
            texture = null;
        }

        private static float Nonnegative(float value) => value >= 0f && value <= float.MaxValue ? value : 0f;
    }
}
