using System;
using System.Collections.Generic;
using UnityEngine;

namespace Water.Ocean
{
    public enum CruisePathMode
    {
        Ellipse = 0,
        Racetrack = 1
    }

    public enum WakeDiagnosticCameraMode
    {
        Default = 0,
        SternChase = 1,
        TopDown = 2,
        BowCloseUp = 3
    }

    /// <summary>
    /// PlayMode cruise controller for a reusable surface wake calibration probe.
    /// Reads only the primary wave spectrum height (never E16 dynamic waves) to avoid self-excitation.
    /// </summary>
    public sealed class OceanWakeCruiseController : MonoBehaviour
    {
        [SerializeField] private FFTOceanSurface oceanSurface;
        [SerializeField] private CruisePathMode pathMode = CruisePathMode.Racetrack;
        [SerializeField] private Vector3 orbitCenter = new Vector3(0f, 0f, 4f);
        [SerializeField, Min(2f)] private float straightLength = 26f;
        [SerializeField, Min(1f)] private float turnRadius = 7f;
        [SerializeField, Min(1f)] private float orbitRadiusX = 12f;
        [SerializeField, Min(1f)] private float orbitRadiusZ = 8f;
        [SerializeField, Min(0f)] private float cruiseSpeed = 6f;
        [SerializeField] private float draftOffset = -0.12f;
        [SerializeField] private bool followWaveHeight = true;
        [SerializeField, Range(0f, 30f)] private float maxTiltDegrees = 12f;
        [SerializeField] private bool clockwise;
        [SerializeField] private float initialAngleDegrees;
        [SerializeField] private ComputeShader buoyancyQueryShader;
        [SerializeField, Min(0.2f)] private float hullProbeRadius = 1.4f;

        internal static readonly List<OceanWakeCruiseController> ActiveCruisers = new List<OceanWakeCruiseController>();
        private const int CruiserProbeCount = 3;
        private readonly OceanBuoyancyQueryManager.QueryHistory queryHistory = new OceanBuoyancyQueryManager.QueryHistory();
        private Vector2 currentPlanarXZ;
        private Vector3 currentPlanarForward = Vector3.right;
        public bool IsUsingGpuBuoyancy { get; private set; }

        private WakeDiagnosticCameraMode cameraMode;
        private Camera diagnosticCamera;
        private Vector3 originalCameraPosition;
        private Quaternion originalCameraRotation;
        private OceanCameraController suspendedCameraController;
        private FFTOceanSurface calmSurface;
        private Vector4 originalBandWeights;

        private float angleRadians;
        private float trackDistance;

        private void OnEnable()
        {
            if (!ActiveCruisers.Contains(this))
                ActiveCruisers.Add(this);
            queryHistory.Clear();
            IsUsingGpuBuoyancy = false;
            angleRadians = initialAngleDegrees * Mathf.Deg2Rad;
            trackDistance = 0f;
            EvaluateTrackPose(0f, out currentPlanarXZ, out currentPlanarForward);
            if (Application.IsPlaying(this))
                ApplyPose(0f);
        }

        private void Update()
        {
            if (!Application.IsPlaying(this))
                return;

            float dt = Time.deltaTime;
            if (dt > 0f && cruiseSpeed > 0f)
            {
                if (pathMode == CruisePathMode.Racetrack)
                {
                    trackDistance += cruiseSpeed * dt;
                }
                else
                {
                    float rx = Mathf.Max(1f, orbitRadiusX);
                    float rz = Mathf.Max(1f, orbitRadiusZ);
                    float sinA = Mathf.Sin(angleRadians);
                    float cosA = Mathf.Cos(angleRadians);
                    float tangentLength = Mathf.Sqrt(rx * rx * sinA * sinA + rz * rz * cosA * cosA);
                    float direction = clockwise ? -1f : 1f;
                    angleRadians += direction * (cruiseSpeed / Mathf.Max(0.1f, tangentLength)) * dt;
                }
            }

            ApplyPose(trackDistance);
            if (Input.GetKeyDown(KeyCode.F5))
                SetDiagnosticCameraMode(WakeDiagnosticCameraMode.Default);
            else if (Input.GetKeyDown(KeyCode.F6))
                SetDiagnosticCameraMode(WakeDiagnosticCameraMode.SternChase);
            else if (Input.GetKeyDown(KeyCode.F7))
                SetDiagnosticCameraMode(WakeDiagnosticCameraMode.TopDown);
            else if (Input.GetKeyDown(KeyCode.F8))
                SetDiagnosticCameraMode(WakeDiagnosticCameraMode.BowCloseUp);
            else if (Input.GetKeyDown(KeyCode.V))
                SetDiagnosticCameraMode((WakeDiagnosticCameraMode)(((int)cameraMode + 1) % 4));

            if (Input.GetKeyDown(KeyCode.B))
                SetDiagnosticCalmWater(calmSurface == null);
        }

        private void LateUpdate()
        {
            if (!Application.IsPlaying(this))
                return;

            OceanBuoyancy.ScheduleSharedFrame();
            if (diagnosticCamera != null)
                ApplyDiagnosticPose(1f - Mathf.Exp(-7f * Time.deltaTime));
        }

        public void SetDiagnosticCameraMode(WakeDiagnosticCameraMode mode)
        {
            if (mode == WakeDiagnosticCameraMode.Default)
            {
                RestoreDiagnostics();
                return;
            }
            if (!Application.IsPlaying(this) || !isActiveAndEnabled)
                return;
            if (diagnosticCamera == null)
            {
                diagnosticCamera = Camera.main;
                if (diagnosticCamera == null)
                    return;
                originalCameraPosition = diagnosticCamera.transform.position;
                originalCameraRotation = diagnosticCamera.transform.rotation;
                if (diagnosticCamera.TryGetComponent(out OceanCameraController flight) && flight.enabled)
                {
                    suspendedCameraController = flight;
                    flight.enabled = false;
                }
            }
            cameraMode = mode;
            ApplyDiagnosticPose(1f);
        }

        public void SetDiagnosticCalmWater(bool calm)
        {
            if (!calm)
            {
                if (calmSurface != null)
                    calmSurface.BandWeights = originalBandWeights;
                calmSurface = null;
                return;
            }
            if (!Application.IsPlaying(this) || !isActiveAndEnabled || calmSurface != null || oceanSurface == null)
                return;
            calmSurface = oceanSurface;
            originalBandWeights = calmSurface.BandWeights;
            calmSurface.BandWeights = Vector4.one * 0.05f;
        }

        private void OnDisable()
        {
            ActiveCruisers.Remove(this);
            queryHistory.Clear();
            IsUsingGpuBuoyancy = false;
            OceanBuoyancy.TryReleaseSharedQueryManager();
            RestoreDiagnostics();
        }

        private void RestoreDiagnostics()
        {
            if (diagnosticCamera != null)
                diagnosticCamera.transform.SetPositionAndRotation(originalCameraPosition, originalCameraRotation);
            if (suspendedCameraController != null)
                suspendedCameraController.enabled = true;
            diagnosticCamera = null;
            suspendedCameraController = null;
            cameraMode = WakeDiagnosticCameraMode.Default;
            SetDiagnosticCalmWater(false);
        }

        private void ApplyDiagnosticPose(float blend)
        {
            Vector3 head = transform.position;
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            Vector3 position;
            Quaternion rotation;
            switch (cameraMode)
            {
                case WakeDiagnosticCameraMode.SternChase:
                    position = head - forward * 16f + Vector3.up * 7f;
                    rotation = Quaternion.LookRotation(head - forward * 2f - position, Vector3.up);
                    break;
                case WakeDiagnosticCameraMode.TopDown:
                    position = head - forward * 8f + Vector3.up * 24f;
                    rotation = Quaternion.LookRotation(Vector3.down, forward);
                    break;
                case WakeDiagnosticCameraMode.BowCloseUp:
                    position = head + forward * 3.8f + Vector3.Cross(Vector3.up, forward) * 2.5f + Vector3.up * 1.4f;
                    rotation = Quaternion.LookRotation(head + forward * 0.7f - position, Vector3.up);
                    break;
                default:
                    return;
            }
            Transform view = diagnosticCamera.transform;
            view.SetPositionAndRotation(Vector3.Lerp(view.position, position, blend),
                Quaternion.Slerp(view.rotation, rotation, blend));
        }

        internal void TryAppendGpuQuery(OceanBuoyancyQueryManager manager, Span<BuoyancyProbeInput> buffer, ref int used)
        {
            if (!followWaveHeight || oceanSurface == null
                || CruiserProbeCount > OceanBuoyancyQueryManager.MaxProbes - used)
                return;
            if (!manager.CanQueryAsync(oceanSurface, buoyancyQueryShader, out double gpuTime))
                return;

            FillHullProbeInputs(currentPlanarXZ, currentPlanarForward, buffer.Slice(0, CruiserProbeCount));
            used += manager.AppendAsyncQuery(oceanSurface, gpuTime, buffer.Slice(0, CruiserProbeCount),
                queryHistory, buoyancyQueryShader);
        }

        public Vector3 GetDeterministicVelocity()
        {
            if (cruiseSpeed <= 0f)
                return Vector3.zero;
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-6f)
                EvaluateTrackPose(trackDistance, out _, out forward);
            return forward.normalized * cruiseSpeed;
        }

        public bool EvaluateDeterministicPose(double simulationTime, bool useGpuSync = true)
        {
            EvaluateTrackPose(trackDistance, out Vector2 xz, out Vector3 forward);
            currentPlanarXZ = xz;
            currentPlanarForward = forward;

            float seaLevel = oceanSurface != null ? oceanSurface.transform.position.y : orbitCenter.y;
            float waveHeight = 0f;
            Vector3 waveNormal = Vector3.up;
            bool usedGpu = false;
            if (followWaveHeight)
            {
                if (useGpuSync && oceanSurface != null)
                {
                    Span<BuoyancyProbeInput> inputs = stackalloc BuoyancyProbeInput[CruiserProbeCount];
                    Span<BuoyancyProbeOutput> outputs = stackalloc BuoyancyProbeOutput[CruiserProbeCount];
                    FillHullProbeInputs(xz, forward, inputs);
                    int count = OceanBuoyancyQueryManager.Shared.EvaluateSyncForProbe(oceanSurface, simulationTime,
                        inputs, outputs, buoyancyQueryShader);
                    if (count == CruiserProbeCount)
                    {
                        AggregateProbeSurface(outputs, seaLevel, out waveHeight, out waveNormal);
                        usedGpu = true;
                    }
                }
                if (!usedGpu)
                    OceanBuoyancy.SampleWaveSurface(oceanSurface, xz, simulationTime, out waveHeight, out waveNormal);
            }

            IsUsingGpuBuoyancy = usedGpu;
            ApplySurfaceTransform(xz, forward, seaLevel + waveHeight + draftOffset, waveNormal);
            return usedGpu;
        }

        private void ApplyPose(float distance)
        {
            EvaluateTrackPose(distance, out Vector2 xz, out Vector3 forward);
            currentPlanarXZ = xz;
            currentPlanarForward = forward;

            float seaLevel = oceanSurface != null ? oceanSurface.transform.position.y : orbitCenter.y;
            float waveHeight = 0f;
            Vector3 waveNormal = Vector3.up;
            bool usedGpu = false;
            if (followWaveHeight)
            {
                // 优先使用真实 GPU FFT 3 探针（其不读 SWE，天然无自激），仅在首帧未就绪时回退 CPU 近似（C-41）。
                if (oceanSurface != null && queryHistory.Count == CruiserProbeCount
                    && OceanBuoyancyQueryManager.TryGetSimulationTime(oceanSurface, out double gpuTime))
                {
                    Span<BuoyancyProbeOutput> samples = stackalloc BuoyancyProbeOutput[CruiserProbeCount];
                    for (int i = 0; i < CruiserProbeCount; i++)
                        samples[i] = queryHistory.Sample(i, gpuTime);
                    AggregateProbeSurface(samples, seaLevel, out waveHeight, out waveNormal);
                    usedGpu = true;
                }
                else
                {
                    double simTime = ResolveSimulationTime();
                    OceanBuoyancy.SampleWaveSurface(oceanSurface, xz, simTime, out waveHeight, out waveNormal);
                }
            }

            IsUsingGpuBuoyancy = usedGpu;
            ApplySurfaceTransform(xz, forward, seaLevel + waveHeight + draftOffset, waveNormal);
        }

        private void EvaluateTrackPose(float distance, out Vector2 xz, out Vector3 forward)
        {
            if (pathMode == CruisePathMode.Racetrack)
                EvaluateRacetrack(distance, out xz, out forward);
            else
                EvaluateEllipse(angleRadians, out xz, out forward);
        }

        private void FillHullProbeInputs(Vector2 xz, Vector3 forward, Span<BuoyancyProbeInput> inputs)
        {
            float probeRadius = Mathf.Max(0.2f, hullProbeRadius);
            Vector2 fwd = new Vector2(forward.x, forward.z);
            if (fwd.sqrMagnitude < 1e-6f)
                fwd = Vector2.right;
            else
                fwd.Normalize();
            Vector2 right = new Vector2(fwd.y, -fwd.x);

            Vector2 bow = xz + fwd * (probeRadius * 0.9f);
            Vector2 portStern = xz - fwd * (probeRadius * 0.75f) - right * (probeRadius * 0.45f);
            Vector2 starboardStern = xz - fwd * (probeRadius * 0.75f) + right * (probeRadius * 0.45f);
            inputs[0] = new BuoyancyProbeInput { worldXZRadiusMip = new Vector4(bow.x, bow.y, probeRadius, 0f) };
            inputs[1] = new BuoyancyProbeInput { worldXZRadiusMip = new Vector4(portStern.x, portStern.y, probeRadius, 0f) };
            inputs[2] = new BuoyancyProbeInput { worldXZRadiusMip = new Vector4(starboardStern.x, starboardStern.y, probeRadius, 0f) };
        }

        private static void AggregateProbeSurface(ReadOnlySpan<BuoyancyProbeOutput> outputs, float seaLevel,
            out float waveHeight, out Vector3 waveNormal)
        {
            float sumY = 0f;
            Vector3 sumN = Vector3.zero;
            for (int i = 0; i < outputs.Length; i++)
            {
                sumY += outputs[i].heightDispFoam.x;
                sumN += (Vector3)outputs[i].normalAndFpiShift;
            }

            waveHeight = (sumY / outputs.Length) - seaLevel;
            waveNormal = sumN.sqrMagnitude > 1e-6f ? sumN.normalized : Vector3.up;
        }

        private void ApplySurfaceTransform(Vector2 xz, Vector3 forward, float worldY, Vector3 waveNormal)
        {
            Vector3 up = Vector3.RotateTowards(Vector3.up, waveNormal, maxTiltDegrees * Mathf.Deg2Rad, 0f);
            Vector3 projectedForward = Vector3.ProjectOnPlane(forward, up);
            if (projectedForward.sqrMagnitude < 1e-6f)
                projectedForward = forward;
            Quaternion rotation = Quaternion.LookRotation(projectedForward.normalized, up);
            transform.SetPositionAndRotation(new Vector3(xz.x, worldY, xz.y), rotation);
        }

        private void EvaluateRacetrack(float distance, out Vector2 xz, out Vector3 forward)
        {
            float straight = Mathf.Max(2f, straightLength);
            float halfStraight = straight * 0.5f;
            float radius = Mathf.Max(1f, turnRadius);
            float arcLength = Mathf.PI * radius;
            float perimeter = 2f * (straight + arcLength);
            float s = ((distance % perimeter) + perimeter) % perimeter;
            if (clockwise)
                s = perimeter - s;

            if (s < straight)
            {
                xz = new Vector2(orbitCenter.x - halfStraight + s, orbitCenter.z - radius);
                forward = Vector3.right;
            }
            else if (s < straight + arcLength)
            {
                float theta = -Mathf.PI * 0.5f + (s - straight) / radius;
                xz = new Vector2(orbitCenter.x + halfStraight + Mathf.Cos(theta) * radius,
                    orbitCenter.z + Mathf.Sin(theta) * radius);
                forward = new Vector3(-Mathf.Sin(theta), 0f, Mathf.Cos(theta));
            }
            else if (s < 2f * straight + arcLength)
            {
                float u = s - (straight + arcLength);
                xz = new Vector2(orbitCenter.x + halfStraight - u, orbitCenter.z + radius);
                forward = Vector3.left;
            }
            else
            {
                float theta = Mathf.PI * 0.5f + (s - (2f * straight + arcLength)) / radius;
                xz = new Vector2(orbitCenter.x - halfStraight + Mathf.Cos(theta) * radius,
                    orbitCenter.z + Mathf.Sin(theta) * radius);
                forward = new Vector3(-Mathf.Sin(theta), 0f, Mathf.Cos(theta));
            }

            if (clockwise)
                forward = -forward;
        }

        private void EvaluateEllipse(float angle, out Vector2 xz, out Vector3 forward)
        {
            float rx = Mathf.Max(1f, orbitRadiusX);
            float rz = Mathf.Max(1f, orbitRadiusZ);
            float sinA = Mathf.Sin(angle);
            float cosA = Mathf.Cos(angle);
            float direction = clockwise ? -1f : 1f;
            xz = new Vector2(orbitCenter.x + rx * cosA, orbitCenter.z + rz * sinA);
            forward = new Vector3(-rx * sinA * direction, 0f, rz * cosA * direction);
            if (forward.sqrMagnitude < 1e-6f)
                forward = Vector3.forward;
            else
                forward.Normalize();
        }

        private double ResolveSimulationTime()
        {
            if (oceanSurface != null && oceanSurface.Bands != null && oceanSurface.Bands.Count > 0)
            {
                InitialSpectrumGenerator band0 = oceanSurface.Bands[0];
                if (band0 != null && band0.isActiveAndEnabled && band0.HasSpectrum)
                    return band0.SimulationTime;
            }

            return Time.timeAsDouble;
        }
    }
}
