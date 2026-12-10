using System;
using UnityEngine;

namespace Water.Ocean
{
    [Serializable]
    public struct SeaMistProfileSettings
    {
        [Min(0f)] public float density;
        [Min(0.01f)] public float heightFalloff;
        [Min(0f)] public float extinction;
        [Min(0f)] public float shoreBoost;
        [Min(0f)] public float foamBoost;
        [Range(0f, 0.9f)] public float anisotropy;
        [Min(0f)] public float pointLightHalo;
        public Color mistTint;
    }

    [ExecuteAlways]
    public sealed class OceanAtmosphereVfxController : MonoBehaviour
    {
        internal static readonly int VolumetricMistWeightId = Shader.PropertyToID("_OceanVolumetricMistWeight");
        private static readonly int MistProfileId = Shader.PropertyToID("_OceanSeaMistProfileParams");
        private static readonly int MistLightingId = Shader.PropertyToID("_OceanSeaMistLightingParams");
        private static readonly int MistTintId = Shader.PropertyToID("_OceanSeaMistTint");

        [SerializeField] private ParticleSystem reefBreakSpray;
        [SerializeField] private ParticleSystem crestSpindrift;
        [SerializeField] private ParticleSystem lowSeaMist;
        [SerializeField] private BuiltInOceanProfile activeProfile = BuiltInOceanProfile.GoldenCinematic;
        [SerializeField] private uint reefSeed = 501u;
        [SerializeField] private uint crestSeed = 502u;
        [SerializeField] private uint mistSeed = 503u;
        [SerializeField] private bool useVolumetricMist = true;
        [SerializeField, Range(0f, 1f)] private float volumetricMistWeight = 1f;

        [SerializeField] private SeaMistProfileSettings crystalShallowsMist =
            GetSeaMistSettingsForProfile(BuiltInOceanProfile.CrystalShallows);

        [SerializeField] private SeaMistProfileSettings goldenCinematicMist =
            GetSeaMistSettingsForProfile(BuiltInOceanProfile.GoldenCinematic);

        [SerializeField]
        private SeaMistProfileSettings nordicStormMist = GetSeaMistSettingsForProfile(BuiltInOceanProfile.NordicStorm);

        public static SeaMistProfileSettings GetSeaMistSettingsForProfile(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.CrystalShallows => new SeaMistProfileSettings
            {
                density = 0.007f, heightFalloff = 1.15f, extinction = 0.85f, shoreBoost = 0.55f,
                foamBoost = 0.25f, anisotropy = 0.52f, pointLightHalo = 1.2f, mistTint = new Color(0.90f, 0.96f, 1.0f)
            },
            BuiltInOceanProfile.NordicStorm => new SeaMistProfileSettings
            {
                density = 0.036f, heightFalloff = 0.30f, extinction = 1.10f, shoreBoost = 1.65f,
                foamBoost = 0.90f, anisotropy = 0.58f, pointLightHalo = 6.5f, mistTint = new Color(0.78f, 0.86f, 0.94f)
            },
            _ => new SeaMistProfileSettings
            {
                density = 0.018f, heightFalloff = 0.55f, extinction = 1.0f, shoreBoost = 1.15f,
                foamBoost = 0.55f, anisotropy = 0.72f, pointLightHalo = 3.2f, mistTint = new Color(1.0f, 0.88f, 0.72f)
            }
        };

        public static (float reefRate, float crestRate, float mistRate, Vector3 windVelocity, float sprayAlpha,
            float mistAlpha) GetSettingsForProfile(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.CrystalShallows => (2.0f, 0.7f, 0.55f, new Vector3(-1.4f, 0.10f, 0.6f), 0.08f, 0.020f),
            BuiltInOceanProfile.NordicStorm => (22f, 18f, 5.5f, new Vector3(-7.4f, 0.26f, 3.2f), 0.34f, 0.115f),
            _ => (7.5f, 4.0f, 2.2f, new Vector3(-3.4f, 0.16f, 1.5f), 0.15f, 0.042f)
        };

        private void OnEnable() => ApplyProfile(activeProfile);

        private void OnValidate()
        {
            if (isActiveAndEnabled)
                PublishSeaMist();
        }

        private void OnDisable()
        {
            SetSeaMistWeight(0f);
            Shader.SetGlobalVector(MistProfileId, Vector4.zero);
            Shader.SetGlobalVector(MistLightingId, Vector4.zero);
            Shader.SetGlobalVector(MistTintId, Vector4.zero);
            OceanSeaMistRendererFeature.ActiveInstance?.ResetHistory();
        }

        public void ApplyProfile(BuiltInOceanProfile profile)
        {
            activeProfile = profile;
            var settings = GetSettingsForProfile(profile);
            Configure(reefBreakSpray, settings.reefRate, settings.windVelocity, settings.sprayAlpha);
            Configure(crestSpindrift, settings.crestRate, settings.windVelocity, settings.sprayAlpha);
            Configure(lowSeaMist, settings.mistRate, settings.windVelocity, settings.mistAlpha);
            if (isActiveAndEnabled)
                PublishSeaMist();
        }

        private void PublishSeaMist()
        {
            SeaMistProfileSettings settings = activeProfile switch
            {
                BuiltInOceanProfile.CrystalShallows => crystalShallowsMist,
                BuiltInOceanProfile.NordicStorm => nordicStormMist,
                _ => goldenCinematicMist
            };
            Shader.SetGlobalVector(MistProfileId, new Vector4(Mathf.Max(0f, settings.density),
                Mathf.Max(0.01f, settings.heightFalloff), Mathf.Max(0f, settings.extinction),
                Mathf.Max(0f, settings.shoreBoost)));
            Shader.SetGlobalVector(MistLightingId, new Vector4(Mathf.Max(0f, settings.foamBoost),
                Mathf.Clamp(settings.anisotropy, 0f, 0.9f), Mathf.Max(0f, settings.pointLightHalo), 0f));
            Shader.SetGlobalVector(MistTintId, (Vector4)settings.mistTint);
            SetSeaMistWeight(useVolumetricMist ? Mathf.Clamp01(volumetricMistWeight) : 0f);
            OceanSeaMistRendererFeature.ActiveInstance?.ResetHistory();
        }

        private void SetSeaMistWeight(float weight)
        {
            Shader.SetGlobalFloat(VolumetricMistWeightId, weight);
            bool volumetricMistActive = weight > 0f;
            if (lowSeaMist != null && lowSeaMist.TryGetComponent(out ParticleSystemRenderer mistRenderer))
                mistRenderer.enabled = !volumetricMistActive;
        }

        public void SimulateDeterministic(double timeSeconds)
        {
            float seconds = (float)Math.Max(0.0, timeSeconds);
            Simulate(reefBreakSpray, reefSeed, seconds);
            Simulate(crestSpindrift, crestSeed, seconds);
            Simulate(lowSeaMist, mistSeed, seconds);
        }

        private static void Configure(ParticleSystem system, float rate, Vector3 wind, float alpha)
        {
            if (system == null)
                return;

            var emission = system.emission;
            emission.enabled = true;
            emission.rateOverTime = rate;

            var velocity = system.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = wind.x;
            velocity.y = wind.y;
            velocity.z = wind.z;

            var main = system.main;
            var startColor = main.startColor;
            Color color = startColor.color;
            color.a = alpha;
            main.startColor = color;
        }

        private static void Simulate(ParticleSystem system, uint seed, float seconds)
        {
            if (system == null)
                return;

            // Unity accepts a seed change only while the particle system is stopped.
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            system.useAutoRandomSeed = false;
            system.randomSeed = seed;
            system.Simulate(seconds, false, true, true);
        }
    }
}
