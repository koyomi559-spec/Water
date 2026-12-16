using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Water.Ocean
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OceanWaveInteractorData
    {
        public Vector4 positionRadius;
        public Vector4 velocityStrength;
        public Vector4 foamSubmersion;
    }

    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class OceanWaveInteractor : MonoBehaviour
    {
        private static readonly List<OceanWaveInteractor> Interactors = new List<OceanWaveInteractor>();
        public static IReadOnlyList<OceanWaveInteractor> ActiveInteractors => Interactors;

        [SerializeField, Min(0.25f)] private float radius = 1.6f;
        [SerializeField, Min(0f)] private float impulseStrength = 1f;
        [SerializeField, Min(0f)] private float foamStrength = 0.9f;
        [SerializeField, Min(0f)] private float verticalRippleScale = 0.75f;
        [SerializeField, Min(0f)] private float maxInteractionSpeed = 20f;
        [SerializeField] private bool useBuoyancyCoupling = true;
        [SerializeField] private bool useOverrideVelocity = false;
        [SerializeField] private Vector3 overrideVelocity = Vector3.zero;

        private OceanBuoyancy buoyancy;
        private Rigidbody body;
        private Vector3 previousPosition;
        private Vector3 transformVelocity;
        private double previousSampleTime;

        private void OnEnable()
        {
            Interactors.Add(this);
            TryGetComponent(out buoyancy);
            TryGetComponent(out body);
            previousPosition = transform.position;
            previousSampleTime = Time.realtimeSinceStartupAsDouble;
            transformVelocity = Vector3.zero;
        }

        private void OnDisable()
        {
            Interactors.Remove(this);
        }

        private void Update()
        {
            Vector3 position = transform.position;
            double now = Time.realtimeSinceStartupAsDouble;
            float dt = Application.IsPlaying(gameObject) ? Time.deltaTime : (float)(now - previousSampleTime);
            transformVelocity = dt > 1e-5f ? (position - previousPosition) / dt : Vector3.zero;
            previousPosition = position;
            previousSampleTime = now;
        }

        public bool TryBuildInteractorData(float seaLevelY, out OceanWaveInteractorData data)
        {
            data = default;
            if (!isActiveAndEnabled)
                return false;

            Vector3 position = transform.position;
            if (!IsFinite(position.x) || !IsFinite(position.y) || !IsFinite(position.z))
                return false;

            // Resolve newly attached components as well as those cached when this source was enabled.
            if (useBuoyancyCoupling && buoyancy == null)
                TryGetComponent(out buoyancy);
            float interactionRadius = IsFinite(radius) ? Mathf.Max(0.25f, radius) : 0.25f;
            float depth = seaLevelY - position.y;
            Vector3 velocity;
            if (useBuoyancyCoupling && buoyancy != null && buoyancy.isActiveAndEnabled)
            {
                velocity = buoyancy.CurrentWorldVelocity;
                if (IsFinite(buoyancy.CurrentWaterHeight) && IsFinite(buoyancy.CurrentSubmersionDepth))
                {
                    depth = buoyancy.CurrentWaterHeight - position.y;
                    if (buoyancy.CurrentSubmersionDepth > 0f)
                        depth = Mathf.Max(depth, buoyancy.CurrentSubmersionDepth);
                }
            }
            else
            {
                if (body == null)
                    TryGetComponent(out body);
                velocity = body != null ? body.velocity : transformVelocity;
            }
            if (useOverrideVelocity)
                velocity = overrideVelocity;

            return BuildInteractorData(position, seaLevelY, velocity, depth, interactionRadius, out data);
        }

        internal bool TryBuildInteractorDataWithVelocity(float seaLevelY, Vector3 velocityOverride,
            out OceanWaveInteractorData data)
        {
            data = default;
            if (!isActiveAndEnabled)
                return false;

            Vector3 position = transform.position;
            if (!IsFinite(position.x) || !IsFinite(position.y) || !IsFinite(position.z))
                return false;

            float interactionRadius = IsFinite(radius) ? Mathf.Max(0.25f, radius) : 0.25f;
            float depth = seaLevelY - position.y;
            return BuildInteractorData(position, seaLevelY, velocityOverride, depth, interactionRadius, out data);
        }

        private bool BuildInteractorData(Vector3 position, float seaLevelY, Vector3 velocity, float depth,
            float interactionRadius, out OceanWaveInteractorData data)
        {
            data = default;
            if (!IsFinite(depth) || !IsFinite(velocity.x) || !IsFinite(velocity.y) || !IsFinite(velocity.z)
                || !IsFinite(maxInteractionSpeed) || !IsFinite(impulseStrength)
                || !IsFinite(foamStrength) || !IsFinite(verticalRippleScale))
                return false;

            velocity = Vector3.ClampMagnitude(velocity, Mathf.Max(0f, maxInteractionSpeed));
            float immersion = Mathf.Clamp01(1f + depth / interactionRadius);
            float verticalScale = Mathf.Max(0f, verticalRippleScale);
            bool hasHorizontalMotion = velocity.x * velocity.x + velocity.z * velocity.z > 0.05f * 0.05f;
            bool hasVerticalMotion = Mathf.Abs(velocity.y) * verticalScale > 1e-5f;
            if (immersion <= 0f || impulseStrength <= 0f || (!hasHorizontalMotion && !hasVerticalMotion))
                return false;

            data.positionRadius = new Vector4(position.x, position.y, position.z, interactionRadius);
            data.velocityStrength = new Vector4(velocity.x, velocity.y, velocity.z, impulseStrength);
            data.foamSubmersion = new Vector4(Mathf.Max(0f, foamStrength), immersion, verticalScale, 0f);
            return true;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
