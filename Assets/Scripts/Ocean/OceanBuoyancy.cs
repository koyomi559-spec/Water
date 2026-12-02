using System;
using UnityEngine;

namespace Water.Ocean
{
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

        private void Awake()
        {
            if (captureRestPoseOnAwake)
                SetRestPose(transform.position, transform.eulerAngles.y);
        }

        private void Update()
        {
            if (!Application.IsPlaying(this))
                return;

            var bands = oceanSurface != null ? oceanSurface.Bands : null;
            InitialSpectrumGenerator band0 = bands != null && bands.Count > 0 ? bands[0] : null;
            double time = band0 != null && band0.isActiveAndEnabled && band0.HasSpectrum
                ? band0.SimulationTime
                : Time.timeAsDouble;
            EvaluateAtTime(time, snapImmediately: false);
        }

        public void SetRestPose(Vector3 worldPosition, float yawDegrees)
        {
            restPosition = worldPosition;
            restYawDegrees = yawDegrees;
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
            float middle = Sample(components, center, shore, out _);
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
                targetPosition = Vector3.Lerp(transform.position, targetPosition, blend);
                targetRotation = Quaternion.Slerp(transform.rotation, targetRotation, blend);
            }

            transform.SetPositionAndRotation(targetPosition, targetRotation);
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
