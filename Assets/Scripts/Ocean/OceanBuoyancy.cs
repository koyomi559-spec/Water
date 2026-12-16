using System;
using System.Collections.Generic;
using UnityEngine;

namespace Water.Ocean
{
    public enum BuoyancySimulationMode
    {
        AnchoredBuoy = 0,
        RigidbodyProbes = 1
    }

    [ExecuteAlways]
    public sealed class OceanBuoyancy : MonoBehaviour
    {
        private const double FullTurn = 2.0 * Math.PI;
        private static readonly int ShoreZoneId = Shader.PropertyToID("_OceanShoreDampZone");
        private static readonly int ShoreParamsId = Shader.PropertyToID("_OceanShoreDampParams");

        [SerializeField] private FFTOceanSurface oceanSurface;
        [SerializeField] private Vector3 restPosition = new Vector3(11f, 0f, 11f);
        [SerializeField] private float restYawDegrees = 0f;
        [SerializeField] private bool captureRestPoseOnAwake = false;
        [SerializeField] private float waterLevelOffset = -0.05f;
        [SerializeField, Min(0.2f)] private float hullRadius = 1.55f;
        [SerializeField, Range(0f, 2f)] private float heaveStrength = 1f;
        [SerializeField, Range(0f, 2f)] private float tiltStrength = 1f;
        [SerializeField, Range(0f, 45f)] private float maxTiltDegrees = 18f;
        [SerializeField, Range(0f, 15f)] private float yawDriftDegrees = 4f;
        [SerializeField, Min(0f)] private float responseSmoothing = 6f;

        [SerializeField] private bool useGpuBuoyancy = true;
        [SerializeField] private BuoyancySimulationMode simulationMode = BuoyancySimulationMode.AnchoredBuoy;
        [SerializeField] private ComputeShader buoyancyQueryShader;
        [SerializeField] private float gpuWaterLevelOffset = -0.20f;
        [SerializeField, Min(0f)] private float gpuHeaveStrength = 0.95f;
        [SerializeField, Min(0f)] private float springFrequency = 1.8f;
        [SerializeField, Min(0f)] private float dampingRatio = 0.72f;
        [SerializeField, Min(0f)] private float horizontalDriftScale = 0.35f;
        [SerializeField, Min(0f)] private float maxHorizontalDrift = 1.2f;
        [SerializeField] private Vector3[] localProbeOffsets;
        [SerializeField, Min(0f)] private float buoyancyForceScale = 2f;
        [SerializeField, Min(0f)] private float linearWaterDrag = 1.4f;
        [SerializeField, Min(0f)] private float quadraticWaterDrag = 0.35f;
        [SerializeField, Min(0f)] private float angularWaterDrag = 1.2f;
        [SerializeField] private bool debugDrawProbes;

        private static readonly List<OceanBuoyancy> ActiveBuoys = new List<OceanBuoyancy>();
        private static int lastScheduledFrame = -1;
        private static int nextBuoy;

        private static readonly Vector3[] DefaultProbeOffsets =
        {
            Vector3.zero, Vector3.left, Vector3.right, Vector3.back, Vector3.forward
        };

        private readonly OceanBuoyancyQueryManager.QueryHistory history = new OceanBuoyancyQueryManager.QueryHistory();
        private Rigidbody body;
        private FFTOceanSurface lastSurface;
        private ComputeShader lastShader;
        private Vector3[] lastOffsets;
        private float lastRadius;
        private bool gpuQueryReady;
        private double lastQueryTime;
        private BuoyancySimulationMode lastMode;
        private Vector3 positionVelocity, tiltVelocity;
        private DebugProbe[] debugProbes;
        private int debugProbeCount;

        private int ProbeCount => localProbeOffsets == null || localProbeOffsets.Length == 0
            ? DefaultProbeOffsets.Length
            : Math.Min(localProbeOffsets.Length, OceanBuoyancyQueryManager.MaxProbes);

        private float ProbeRadius => Mathf.Max(0.2f, hullRadius);
        private float SeaLevel => oceanSurface != null ? oceanSurface.transform.position.y : restPosition.y;

        public float CurrentWaterHeight { get; private set; }
        public Vector3 CurrentWaterNormal { get; private set; } = Vector3.up;
        public float CurrentFoam { get; private set; }
        public float CurrentSubmersionDepth { get; private set; }
        public Vector3 CurrentWorldVelocity { get; private set; }
        public bool IsUsingGpuBuoyancy { get; private set; }

        private void Awake()
        {
            if (captureRestPoseOnAwake)
                SetRestPose(transform.position, transform.eulerAngles.y);
        }

        private void OnEnable()
        {
            ActiveBuoys.Add(this);
            TryGetComponent(out body);
        }

        private void OnDisable()
        {
            ActiveBuoys.Remove(this);
            InvalidateQueries();
            IsUsingGpuBuoyancy = false;
            CurrentWorldVelocity = Vector3.zero;
            TryReleaseSharedQueryManager();
        }

        internal static void TryReleaseSharedQueryManager()
        {
            if (ActiveBuoys.Count == 0 && OceanWakeCruiseController.ActiveCruisers.Count == 0)
            {
                OceanBuoyancyQueryManager.ReleaseShared();
                lastScheduledFrame = -1;
                nextBuoy = 0;
            }
        }

        private void LateUpdate()
        {
            if (!Application.IsPlaying(this))
                return;

            ScheduleSharedFrame();
            if (simulationMode != BuoyancySimulationMode.AnchoredBuoy)
                return;

            if (TryGetGpuTime(out double time) && history.Count == ProbeCount)
            {
                Span<BuoyancyProbeOutput> samples = stackalloc BuoyancyProbeOutput[history.Count];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = history.Sample(i, time);
                ApplyGpuPose(samples, time, snapImmediately: false);
            }
            else
            {
                positionVelocity = tiltVelocity = Vector3.zero;
                EvaluateAtTime(CpuSimulationTime(), snapImmediately: false);
            }
        }

        internal static void ScheduleSharedFrame()
        {
            int frame = Time.frameCount;
            if (lastScheduledFrame == frame)
                return;
            lastScheduledFrame = frame;

            var manager = OceanBuoyancyQueryManager.Shared;
            if (!manager.BeginAsyncBatch(frame))
                return;

            Span<BuoyancyProbeInput> inputs = stackalloc BuoyancyProbeInput[OceanBuoyancyQueryManager.MaxProbes];
            int used = 0;
            if (ActiveBuoys.Count > 0)
            {
                int start = nextBuoy % ActiveBuoys.Count;
                int visited = 0;
                for (; visited < ActiveBuoys.Count && used < OceanBuoyancyQueryManager.MaxProbes; visited++)
                {
                    var buoy = ActiveBuoys[(start + visited) % ActiveBuoys.Count];
                    if (!Application.IsPlaying(buoy) || !buoy.TryGetGpuTime(out double time))
                        continue;

                    int count = buoy.ProbeCount;
                    // Keep each hull's probe layout intact when sharing the frame budget.
                    if (count > OceanBuoyancyQueryManager.MaxProbes - used)
                        break;
                    buoy.FillInputs(inputs.Slice(0, count));
                    used += manager.AppendAsyncQuery(buoy.oceanSurface, time, inputs.Slice(0, count),
                        buoy.history, buoy.buoyancyQueryShader);
                }

                nextBuoy = (start + visited) % ActiveBuoys.Count;
            }

            // 巡航船共用每帧单次异步 GPU FFT 浮力批处理（无额外读回，C-41）。
            var cruisers = OceanWakeCruiseController.ActiveCruisers;
            for (int i = 0; i < cruisers.Count && used < OceanBuoyancyQueryManager.MaxProbes; i++)
            {
                var cruiser = cruisers[i];
                if (cruiser != null && Application.IsPlaying(cruiser))
                    cruiser.TryAppendGpuQuery(manager, inputs, ref used);
            }

            manager.SubmitAsyncBatch();
        }

        private bool TryGetGpuTime(out double time)
        {
            time = 0d;
            if (lastSurface != oceanSurface || lastShader != buoyancyQueryShader || lastMode != simulationMode
                || lastOffsets != localProbeOffsets || !lastRadius.Equals(ProbeRadius))
            {
                InvalidateQueries();
                lastSurface = oceanSurface;
                lastShader = buoyancyQueryShader;
                lastMode = simulationMode;
                lastOffsets = localProbeOffsets;
                lastRadius = ProbeRadius;
            }

            bool ready = useGpuBuoyancy && oceanSurface != null
                && OceanBuoyancyQueryManager.Shared.CanQueryAsync(oceanSurface, buoyancyQueryShader, out time);
            if (gpuQueryReady && (!ready || time < lastQueryTime))
                InvalidateQueries();

            gpuQueryReady = ready;
            lastQueryTime = time;
            return ready;
        }

        private void InvalidateQueries()
        {
            history.Clear();
            gpuQueryReady = false;
            positionVelocity = tiltVelocity = Vector3.zero;
            debugProbeCount = 0;
        }

        private double CpuSimulationTime()
        {
            var bands = oceanSurface != null ? oceanSurface.Bands : null;
            InitialSpectrumGenerator band0 = bands != null && bands.Count > 0 ? bands[0] : null;
            return band0 != null && band0.isActiveAndEnabled && band0.HasSpectrum
                ? band0.SimulationTime
                : Time.timeAsDouble;
        }

        public void SetRestPose(Vector3 worldPosition, float yawDegrees)
        {
            restPosition = worldPosition;
            restYawDegrees = yawDegrees;
            InvalidateQueries();
        }

        public void EvaluateAtTimeWithGpuSync(double timeSeconds, bool snapImmediately = true)
        {
            InvalidateQueries();
            if (useGpuBuoyancy && oceanSurface != null)
            {
                Span<BuoyancyProbeInput> inputs = stackalloc BuoyancyProbeInput[ProbeCount];
                Span<BuoyancyProbeOutput> outputs = stackalloc BuoyancyProbeOutput[inputs.Length];
                FillInputs(inputs);
                int count = OceanBuoyancyQueryManager.Shared.EvaluateSyncForProbe(oceanSurface, timeSeconds,
                    inputs, outputs, buoyancyQueryShader);
                if (count > 0)
                {
                    if (simulationMode == BuoyancySimulationMode.AnchoredBuoy)
                        ApplyGpuPose(outputs.Slice(0, count), timeSeconds, snapImmediately);
                    else
                        EvaluateRigidbody(timeSeconds, outputs.Slice(0, count), applyForces: false);
                    return;
                }
            }

            EvaluateAtTime(timeSeconds, snapImmediately);
        }

        public void EvaluateAtTime(double timeSeconds, bool snapImmediately = true)
        {
            Span<Wave> waves = stackalloc Wave[8];
            int count = BuildWaves(oceanSurface, timeSeconds, waves);
            ReadOnlySpan<Wave> components = waves.Slice(0, count);
            var shore = new ShoreDamping(Shader.GetGlobalVector(ShoreZoneId), Shader.GetGlobalVector(ShoreParamsId));
            Vector2 center = new Vector2(restPosition.x, restPosition.z);
            float radius = Mathf.Max(0.2f, hullRadius);
            Vector2 xOffset = new Vector2(radius, 0f);
            Vector2 zOffset = new Vector2(0f, radius);
            Vector3 previousPosition = transform.position;
            float middle = Sample(components, center, shore, out Vector2 gradient);
            float left = Sample(components, center - xOffset, shore, out _);
            float right = Sample(components, center + xOffset, shore, out _);
            float back = Sample(components, center - zOffset, shore, out _);
            float forward = Sample(components, center + zOffset, shore, out _);

            float heave = (2f * middle + left + right + back + forward) / 6f;
            Vector3 targetPosition = restPosition + Vector3.up * (waterLevelOffset + heave * heaveStrength);
            Vector3 hullNormal = new Vector3((left - right) * tiltStrength, 2f * radius,
                (back - forward) * tiltStrength).normalized;
            Vector3 up = Vector3.RotateTowards(Vector3.up, hullNormal, maxTiltDegrees * Mathf.Deg2Rad, 0f);
            float yaw = restYawDegrees + yawDriftDegrees * (float)Math.Sin(TimePhase(timeSeconds, 0.7));
            Quaternion targetRotation = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, yaw, 0f);

            if (!snapImmediately && responseSmoothing > 0f)
            {
                float blend = 1f - Mathf.Exp(-responseSmoothing * Time.deltaTime);
                targetPosition.y = Mathf.Lerp(previousPosition.y, targetPosition.y, blend);
                targetRotation = Quaternion.Slerp(transform.rotation, targetRotation, blend);
            }

            transform.SetPositionAndRotation(targetPosition, targetRotation);
            Vector3 velocity = !snapImmediately && Time.deltaTime > 0f
                ? (targetPosition - previousPosition) / Time.deltaTime
                : Vector3.zero;
            PublishWater(SeaLevel + middle, new Vector3(-gradient.x, 1f, -gradient.y).normalized, 0f,
                Mathf.Max(0f, SeaLevel + middle - targetPosition.y), velocity, usingGpu: false);
            debugProbeCount = 0;
        }

        private Vector3 ProbePosition(int index)
        {
            bool centered = localProbeOffsets == null || localProbeOffsets.Length == 0;
            Vector3 local = centered ? DefaultProbeOffsets[index] * ProbeRadius : localProbeOffsets[index];
            if (simulationMode == BuoyancySimulationMode.RigidbodyProbes)
                return transform.TransformPoint(local);
            return restPosition + Quaternion.Euler(0f, restYawDegrees, 0f) * local;
        }

        private void FillInputs(Span<BuoyancyProbeInput> inputs)
        {
            float radius = ProbeRadius;
            for (int i = 0; i < inputs.Length; i++)
            {
                Vector3 point = ProbePosition(i);
                inputs[i].worldXZRadiusMip = new Vector4(point.x, point.z, radius, 0f);
            }
        }

        private void ApplyGpuPose(ReadOnlySpan<BuoyancyProbeOutput> samples, double time, bool snapImmediately)
        {
            Vector3 previous = transform.position;
            Vector4 sum = Vector4.zero;
            Vector3 normal = Vector3.zero;
            bool hasCenter = localProbeOffsets == null || localProbeOffsets.Length == 0;
            for (int i = 0; i < samples.Length; i++)
            {
                float weight = hasCenter && i == 0 ? 2f : 1f;
                sum += samples[i].heightDispFoam * weight;
                normal += (Vector3)samples[i].normalAndFpiShift * weight;
                RecordDebugProbe(i, ProbePosition(i), samples[i], Vector3.zero);
            }

            sum /= samples.Length + (hasCenter ? 1 : 0);
            normal = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
            float seaLevel = SeaLevel;
            Vector3 drift = Vector3.ClampMagnitude(new Vector3(sum.y, 0f, sum.z) * horizontalDriftScale,
                Mathf.Max(0f, maxHorizontalDrift));
            Vector3 target = new Vector3(restPosition.x, seaLevel + gpuWaterLevelOffset
                                                                  + (sum.x - seaLevel) * gpuHeaveStrength,
                restPosition.z) + drift;
            Vector3 tilted = new Vector3(normal.x * tiltStrength, normal.y, normal.z * tiltStrength).normalized;
            float maxRadians = maxTiltDegrees * Mathf.Deg2Rad;
            Vector3 targetUp = Vector3.RotateTowards(Vector3.up, tilted, maxRadians, 0f);
            float dt = Time.deltaTime;
            Vector3 position = target;
            Vector3 up = targetUp;
            if (!snapImmediately && dt > 0f && springFrequency > 0f)
            {
                position = StepSpring(previous, target, ref positionVelocity, dt);
                up = StepSpring(transform.up, targetUp, ref tiltVelocity, dt).normalized;

                Vector3 currentDrift = new Vector3(position.x - restPosition.x, 0f, position.z - restPosition.z);
                Vector3 limited = Vector3.ClampMagnitude(currentDrift, Mathf.Max(0f, maxHorizontalDrift));
                if (currentDrift.sqrMagnitude > limited.sqrMagnitude)
                {
                    Vector3 radial = currentDrift.normalized;
                    positionVelocity -= radial * Mathf.Max(0f, Vector3.Dot(positionVelocity, radial));
                }

                position.x = restPosition.x + limited.x;
                position.z = restPosition.z + limited.z;
                up = Vector3.RotateTowards(Vector3.up, up, maxRadians, 0f);
            }
            else
            {
                positionVelocity = tiltVelocity = Vector3.zero;
            }

            float yaw = restYawDegrees + yawDriftDegrees * (float)Math.Sin(TimePhase(time, 0.7));
            transform.SetPositionAndRotation(position,
                Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, yaw, 0f));
            Vector3 velocity = !snapImmediately && dt > 0f ? (position - previous) / dt : Vector3.zero;
            PublishWater(sum.x, normal, sum.w, Mathf.Max(0f, sum.x - position.y), velocity, usingGpu: true);
        }

        private Vector3 StepSpring(Vector3 value, Vector3 target, ref Vector3 velocity, float dt)
        {
            // Implicit integration remains stable when a frame is longer than the spring period.
            float omega = 2f * Mathf.PI * springFrequency;
            float stiffness = dt * omega * omega;
            velocity = (velocity + (target - value) * stiffness) /
                       (1f + dt * (2f * Mathf.Max(0f, dampingRatio) * omega + stiffness));
            return value + velocity * dt;
        }

        private void FixedUpdate()
        {
            if (!Application.IsPlaying(this) || simulationMode != BuoyancySimulationMode.RigidbodyProbes)
                return;
            if (body == null)
                TryGetComponent(out body);
            if (body == null)
                return;

            bool gpu = TryGetGpuTime(out double time) && history.Count == ProbeCount;
            Span<BuoyancyProbeOutput> samples = stackalloc BuoyancyProbeOutput[gpu ? history.Count : 0];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = history.Sample(i, time);
            EvaluateRigidbody(gpu ? time : CpuSimulationTime(), samples, applyForces: true);
        }

        internal void StepRigidbodyWithCpuWavesForTest(double time)
        {
            if (body == null)
                TryGetComponent(out body);
            if (body == null)
                return;
            EvaluateRigidbody(time, ReadOnlySpan<BuoyancyProbeOutput>.Empty, applyForces: true);
        }

        private void EvaluateRigidbody(double time, ReadOnlySpan<BuoyancyProbeOutput> samples, bool applyForces)
        {
            int count = ProbeCount;
            float seaLevel = SeaLevel;
            float draft = ProbeRadius;
            float averageHeight = 0f, averageFoam = 0f, meanDepth = 0f, immersion = 0f;
            Vector3 averageNormal = Vector3.zero;
            float massPerProbe = applyForces ? body.mass / count : 0f;
            float fullBuoyancy = massPerProbe * Physics.gravity.magnitude * buoyancyForceScale;
            for (int i = 0; i < count; i++)
            {
                Vector3 point = ProbePosition(i);
                BuoyancyProbeOutput sample;
                if (samples.IsEmpty)
                {
                    SampleWaveSurface(oceanSurface, new Vector2(point.x, point.z), time, out float height,
                        out Vector3 normal);
                    sample.heightDispFoam = new Vector4(seaLevel + height, 0f, 0f, 0f);
                    sample.normalAndFpiShift = new Vector4(normal.x, normal.y, normal.z, 0f);
                }
                else
                {
                    sample = samples[i];
                }

                float depth = Mathf.Max(0f, sample.heightDispFoam.x - point.y);
                averageHeight += sample.heightDispFoam.x;
                averageFoam += sample.heightDispFoam.w;
                averageNormal += (Vector3)sample.normalAndFpiShift;
                meanDepth += depth;
                immersion += Mathf.Clamp01(depth / draft);
                Vector3 force = Vector3.zero;
                if (applyForces && depth > 0f)
                {
                    Vector3 relativeVelocity = body.GetPointVelocity(point);
                    if (!samples.IsEmpty)
                        relativeVelocity.y -= history.WaterVerticalVelocity(i);
                    float maxDrag = massPerProbe / Mathf.Max(Time.fixedDeltaTime, 1e-4f);
                    force = CalculateProbeForce(depth, draft, relativeVelocity, fullBuoyancy,
                        massPerProbe * linearWaterDrag, massPerProbe * quadraticWaterDrag, maxDrag);
                    body.AddForceAtPosition(force, point);
                }

                RecordDebugProbe(i, point, sample, force);
            }

            if (applyForces && immersion > 0f)
            {
                // 无条件稳定指数角速度衰减（ForceMode.VelocityChange，与转动惯量张量解耦，防小刚体显式阻尼爆 NaN，C-12）。
                float angularRate = Mathf.Max(0f, angularWaterDrag) * (immersion / count);
                float angularDelta = Mathf.Exp(-angularRate * Time.fixedDeltaTime) - 1f;
                body.AddTorque(body.angularVelocity * angularDelta, ForceMode.VelocityChange);
            }
            Vector3 surfaceNormal = averageNormal.sqrMagnitude > 1e-6f ? averageNormal.normalized : Vector3.up;
            PublishWater(averageHeight / count, surfaceNormal, averageFoam / count, meanDepth / count,
                body != null ? body.velocity : Vector3.zero, usingGpu: !samples.IsEmpty);
        }

        public static Vector3 CalculateProbeForce(float submersionDepth, float draft, Vector3 relativeVelocity,
            float fullBuoyancy, float linearDrag, float quadraticDrag) =>
            CalculateProbeForce(submersionDepth, draft, relativeVelocity, fullBuoyancy,
                linearDrag, quadraticDrag, float.PositiveInfinity);

        public static Vector3 CalculateProbeForce(float submersionDepth, float draft, Vector3 relativeVelocity,
            float fullBuoyancy, float linearDrag, float quadraticDrag, float maxDragRate)
        {
            if (submersionDepth <= 0f || !float.IsFinite(submersionDepth) || !float.IsFinite(draft))
                return Vector3.zero;

            float fraction = Mathf.Clamp01(submersionDepth / Mathf.Max(0.01f, draft));
            float speed = relativeVelocity.magnitude;
            float drag = Mathf.Max(0f, linearDrag) + Mathf.Max(0f, quadraticDrag) * speed;
            if (float.IsFinite(maxDragRate) && maxDragRate >= 0f)
                drag = Mathf.Min(drag, maxDragRate);
            Vector3 force = fraction * (Vector3.up * Mathf.Max(0f, fullBuoyancy) - relativeVelocity * drag);
            return float.IsFinite(force.x) && float.IsFinite(force.y) && float.IsFinite(force.z)
                ? force
                : Vector3.zero;
        }

        private void PublishWater(float height, Vector3 normal, float foam, float depth, Vector3 velocity,
            bool usingGpu)
        {
            CurrentWaterHeight = height;
            CurrentWaterNormal = normal;
            CurrentFoam = foam;
            CurrentSubmersionDepth = depth;
            CurrentWorldVelocity = velocity;
            IsUsingGpuBuoyancy = usingGpu;
        }

        private struct DebugProbe
        {
            public Vector3 Position;
            public BuoyancyProbeOutput Sample;
            public Vector3 Force;
        }

        private void RecordDebugProbe(int index, Vector3 point, BuoyancyProbeOutput sample, Vector3 force)
        {
            if (!debugDrawProbes)
                return;
            if (index == 0)
                debugProbeCount = 0;
            debugProbes ??= new DebugProbe[OceanBuoyancyQueryManager.MaxProbes];
            debugProbes[index] = new DebugProbe { Position = point, Sample = sample, Force = force };
            debugProbeCount = index + 1;
        }

        private void OnDrawGizmos()
        {
            if (!debugDrawProbes)
                return;

            Color previousColor = Gizmos.color;
            for (int i = 0; i < ProbeCount; i++)
            {
                Vector3 point = i < debugProbeCount ? debugProbes[i].Position : ProbePosition(i);
                Gizmos.color = Color.cyan;
                Gizmos.DrawWireSphere(point, 0.12f);
                if (i >= debugProbeCount)
                    continue;

                DebugProbe probe = debugProbes[i];
                Vector4 surface = probe.Sample.heightDispFoam;
                Vector4 normal = probe.Sample.normalAndFpiShift;
                Vector3 waterPoint = new Vector3(point.x, surface.x, point.z);
                Gizmos.DrawSphere(waterPoint, 0.07f);
                Gizmos.DrawLine(waterPoint, waterPoint + (Vector3)normal * 0.6f);
                Vector3 shift = new Vector3(surface.y, 0f, surface.z).normalized * normal.w;
                Gizmos.color = Color.yellow;
                DrawProbeArrow(waterPoint, -shift);
                Gizmos.color = Color.green;
                DrawProbeArrow(point, Vector3.ClampMagnitude(probe.Force * 0.02f, 2f));
            }

            Gizmos.color = previousColor;
        }

        private static void DrawProbeArrow(Vector3 origin, Vector3 offset)
        {
            float length = offset.magnitude;
            if (length <= 0.001f)
                return;

            Vector3 direction = offset / length;
            Vector3 tip = origin + offset;
            Vector3 reference = Mathf.Abs(direction.y) > 0.9f ? Vector3.forward : Vector3.up;
            Vector3 side = Vector3.Cross(direction, reference).normalized;
            float head = Mathf.Min(0.18f, length * 0.3f);
            Vector3 tail = tip - direction * head;
            Gizmos.DrawLine(origin, tip);
            Gizmos.DrawLine(tip, tail + side * head * 0.5f);
            Gizmos.DrawLine(tip, tail - side * head * 0.5f);
        }

        public static void SampleWaveSurface(FFTOceanSurface surface, Vector2 worldXZ, double timeSeconds,
            out float height, out Vector3 normal)
        {
            Span<Wave> waves = stackalloc Wave[8];
            int count = BuildWaves(surface, timeSeconds, waves);
            height = Sample(waves.Slice(0, count), worldXZ, new ShoreDamping(Shader.GetGlobalVector(ShoreZoneId), Shader.GetGlobalVector(ShoreParamsId)), out Vector2 gradient);
            normal = new Vector3(-gradient.x, 1f, -gradient.y).normalized;
        }

        private static int BuildWaves(FFTOceanSurface surface, double time, Span<Wave> waves)
        {
            if (surface == null)
            {
                // Gentle long-period swell for an unbound buoy or a standalone prefab preview.
                for (int i = 0; i < 6; i++)
                    waves[i] = CreateWave(-85f + 17f * i, 0.29f + 0.105f * i, 0.17f / (1f + 0.45f * i),
                        9.81f, 30f, time, FullTurn * Hash01(i + 1619));
                return 6;
            }

            var bands = surface.Bands;
            if (bands == null)
                return 0;

            int count = 0;
            for (int i = 0; i < Mathf.Min(2, bands.Count); i++)
            {
                InitialSpectrumGenerator band = bands[i];
                float weight = surface.BandWeights[i];
                if (band == null || !band.isActiveAndEnabled || !float.IsFinite(weight) || weight <= 0f
                    || !float.IsFinite(band.gravity) || !float.IsFinite(band.depth))
                    continue;

                count += BuildWindPair(band, band.primaryWind, i, weight, time, false, waves.Slice(count));
                count += BuildWindPair(band, band.secondaryWind, i, weight, time, true, waves.Slice(count));
            }
            return count;
        }

        private static int BuildWindPair(InitialSpectrumGenerator band, InitialSpectrumGenerator.WindSpectrum wind,
            int bandIndex, float weight, double time, bool secondary, Span<Wave> waves)
        {
            float gravity = Mathf.Clamp(band.gravity, 0.001f, 100f);
            float depth = Mathf.Clamp(band.depth, 0.01f, 100000f);
            bool manual = !secondary && !band.useWindSpectrum;
            float scale = manual ? band.scale : wind.scale;
            float direction = manual ? band.directionDegrees : wind.directionDegrees;
            float swell = manual ? band.swell : wind.swell;
            float speed = float.IsFinite(wind.windSpeed) && wind.windSpeed >= 1f ? wind.windSpeed : 10f;
            float fetch = float.IsFinite(wind.fetch) && wind.fetch >= 1f ? wind.fetch : 50000f;
            float peak = manual ? band.peakOmega : wind.Shape(gravity).z;
            if (!float.IsFinite(scale) || scale <= 0f || !float.IsFinite(direction) || !float.IsFinite(swell)
                || !float.IsFinite(peak))
                return 0;

            // Fit the dominant wavelengths to the live band's window, then apply finite-depth dispersion.
            float low = float.IsFinite(band.lowCutoff) ? Mathf.Clamp(band.lowCutoff, 0.05f, 4f) : 0.05f;
            float high = float.IsFinite(band.highCutoff) ? Mathf.Clamp(band.highCutoff, low, 4f) : 4f;
            float amplitude = Mathf.Clamp(0.025f * speed * Mathf.Sqrt(fetch / (fetch + 35000f)), 0.04f, 0.70f)
                * Mathf.Sqrt(Mathf.Min(scale, 4f)) * Mathf.Min(weight, 4f) * (bandIndex == 0 ? 1f : 0.28f);
            float spread = Mathf.Lerp(28f, 7f, swell);
            float peakWaveNumber = Mathf.Clamp(peak * peak / gravity, 0.05f, 4f);
            float shortest = Mathf.Clamp(peakWaveNumber * 1.35f, low, high);
            float longest = Mathf.Clamp(peakWaveNumber * 0.85f, low, high);
            int seed = unchecked(band.seed + 37 * bandIndex + (secondary ? 119 : 0));
            waves[0] = CreateWave(direction - spread, longest, amplitude * 0.64f, gravity, depth,
                time, FullTurn * Hash01(seed));
            waves[1] = CreateWave(direction + spread, Mathf.Clamp(Mathf.Max(shortest, longest * 1.17f), low, high),
                amplitude * 0.36f, gravity, depth, time, FullTurn * Hash01(unchecked(seed + 1)));
            return 2;
        }

        private static Wave CreateWave(float direction, float waveNumber, float amplitude, float gravity,
            float depth, double time, double phase)
        {
            float angle = (direction % 360f) * Mathf.Deg2Rad;
            double omega = Math.Sqrt(gravity * waveNumber * Math.Tanh(waveNumber * depth));
            return new Wave
            {
                WaveVector = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * waveNumber,
                Amplitude = amplitude,
                Phase = phase - TimePhase(time, omega)
            };
        }

        private static double TimePhase(double time, double omega) =>
            double.IsNaN(time) || double.IsInfinity(time) ? 0.0 : (time % (FullTurn / omega)) * omega;

        private static double Hash01(int seed)
        {
            uint hash = unchecked((uint)seed * 747796405u + 2891336453u);
            hash = unchecked(((hash >> (int)((hash >> 28) + 4u)) ^ hash) * 277803737u);
            return ((hash >> 22) ^ hash) / 4294967296.0;
        }

        private static float Sample(ReadOnlySpan<Wave> waves, Vector2 worldXZ, ShoreDamping shore, out Vector2 gradient)
        {
            gradient = Vector2.zero;
            if (!float.IsFinite(worldXZ.x) || !float.IsFinite(worldXZ.y))
                return 0f;

            float height = 0f;
            foreach (Wave wave in waves)
            {
                double phase = (double)wave.WaveVector.x * worldXZ.x + (double)wave.WaveVector.y * worldXZ.y
                    + wave.Phase;
                height += wave.Amplitude * (float)Math.Cos(phase);
                gradient -= wave.WaveVector * (wave.Amplitude * (float)Math.Sin(phase));
            }

            float scale = shore.Evaluate(worldXZ, out Vector2 scaleGradient);
            gradient = gradient * scale + scaleGradient * height;
            return height * scale;
        }

        private struct Wave
        {
            public Vector2 WaveVector;
            public float Amplitude;
            public double Phase;
        }

        private readonly struct ShoreDamping
        {
            private readonly Vector4 zone;
            private readonly Vector4 parameters;

            public ShoreDamping(Vector4 zone, Vector4 parameters)
            {
                this.zone = zone;
                this.parameters = parameters;
            }

            public float Evaluate(Vector2 worldXZ, out Vector2 gradient)
            {
                gradient = Vector2.zero;
                if (parameters.z <= 0.5f || !float.IsFinite(parameters.x) || !float.IsFinite(parameters.z)
                    || !float.IsFinite(zone.x) || !float.IsFinite(zone.y)
                    || !float.IsFinite(zone.z) || !float.IsFinite(zone.w))
                    return 1f;

                Vector2 center = new Vector2(zone.x, zone.y);
                float inner = Mathf.Max(1f, zone.z);
                float outer = Mathf.Max(inner + 1f, zone.w);
                float factor = OceanShorelineZone.EvaluateZoneFactor(worldXZ, center, inner, outer);
                float minScale = Mathf.Clamp01(parameters.x);
                if (factor > 0f && factor < 1f)
                {
                    Vector2 radial = worldXZ - center;
                    float distance = radial.magnitude;
                    float t = Mathf.InverseLerp(inner, outer, distance);
                    gradient = radial / distance * ((1f - minScale) * 6f * t * (1f - t) / (outer - inner));
                }

                return Mathf.Lerp(minScale, 1f, factor);
            }
        }
    }
}
