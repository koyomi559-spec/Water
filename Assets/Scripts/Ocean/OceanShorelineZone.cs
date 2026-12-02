using UnityEngine;

namespace Water.Ocean
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class OceanShorelineZone : MonoBehaviour
    {
        private static readonly int ShoreDampZoneId = Shader.PropertyToID("_OceanShoreDampZone");
        private static readonly int ShoreDampParamsId = Shader.PropertyToID("_OceanShoreDampParams");

        [SerializeField] private Vector2 zoneCenterXZ = new Vector2(46f, -15f);
        [SerializeField, Min(1f)] private float innerRadius = 16f;
        [SerializeField, Min(2f)] private float outerRadius = 34f;
        [SerializeField, Range(0.05f, 1f)] private float minWaveScale = 0.22f;
        [SerializeField, Range(0.05f, 1f)] private float foamDampScale = 0.35f;
        [SerializeField] private bool useTransformXZ = false;

        private static OceanShorelineZone activeZone;

        private void OnEnable() => ApplyGlobals();

        private void OnValidate() => ApplyGlobals();

        private void Update()
        {
            if (activeZone == null || activeZone == this)
                ApplyGlobals();
        }

        private void OnDisable() => ReleaseGlobals();

        private void OnDestroy() => ReleaseGlobals();

        public void ApplyGlobals()
        {
            if (!isActiveAndEnabled || !gameObject.scene.IsValid()
                || (Application.isPlaying && !Application.IsPlaying(this)))
                return;

            Vector2 center = zoneCenterXZ;
            if (useTransformXZ)
            {
                Vector3 position = transform.position;
                center = new Vector2(position.x, position.z);
            }

            float inner = Mathf.Max(1f, innerRadius);
            float outer = Mathf.Max(inner + 1f, outerRadius);
            Shader.SetGlobalVector(ShoreDampZoneId, new Vector4(center.x, center.y, inner, outer));
            Shader.SetGlobalVector(ShoreDampParamsId,
                new Vector4(Mathf.Clamp(minWaveScale, 0.05f, 1f), Mathf.Clamp(foamDampScale, 0.05f, 1f), 1f, 0f));
            activeZone = this;
        }

        public static void ClearGlobals()
        {
            activeZone = null;
            Shader.SetGlobalVector(ShoreDampParamsId, Vector4.zero);
        }

        public static float EvaluateZoneFactor(Vector2 worldXZ, Vector2 centerXZ, float innerRadius, float outerRadius)
        {
            float inner = Mathf.Max(1f, innerRadius);
            float outer = Mathf.Max(inner + 1f, outerRadius);
            float distance = Vector2.Distance(worldXZ, centerXZ);
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(inner, outer, distance));
        }

        private void ReleaseGlobals()
        {
            if (activeZone == this)
                ClearGlobals();
        }
    }
}
