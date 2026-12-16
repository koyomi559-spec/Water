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

    [Serializable]
    public struct GpuSprayProfileSettings
    {
        [Min(0f)] public float crestEmitRate;
        [Min(0f)] public float shoreEmitRate;
        [Range(0f, 0.99f)] public float crestThreshold;
        [Range(0f, 1f)] public float dropletRatio;
        [Min(0.01f)] public float plumeSize;
        [Min(0.01f)] public float dropletSpeed;
        [Min(0f)] public float backlitScatter;
        [Range(0f, 1f)] public float sprayAlpha;
        public Color sprayTint;
    }

    [ExecuteAlways]
    public sealed class OceanAtmosphereVfxController : MonoBehaviour
    {
        internal static readonly int VolumetricMistWeightId = Shader.PropertyToID("_OceanVolumetricMistWeight");
        private static readonly int MistProfileId = Shader.PropertyToID("_OceanSeaMistProfileParams");
        private static readonly int MistLightingId = Shader.PropertyToID("_OceanSeaMistLightingParams");
        private static readonly int MistTintId = Shader.PropertyToID("_OceanSeaMistTint");
        internal static readonly int GpuSprayWeightId = Shader.PropertyToID("_OceanGpuSprayWeight");
        internal static readonly int SprayLayerScalesId = Shader.PropertyToID("_OceanSprayLayerScales");
        internal static readonly int SprayEmissionId = Shader.PropertyToID("_OceanSprayEmission");
        internal static readonly int SprayAppearanceId = Shader.PropertyToID("_OceanSprayAppearance");
        private static readonly int SprayTintId = Shader.PropertyToID("_OceanSprayTint");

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

        [SerializeField] private bool enableSpray = true;
        [SerializeField] private bool useGpuSpray = true;
        [SerializeField, Range(0f, 1f)] private float gpuSprayWeight = 1f;
        [SerializeField, Range(0f, 2f)] private float layer1DropletScale = 1f;
        [SerializeField, Range(0f, 2f)] private float layer2PlumeScale = 1f;
        [SerializeField] private GpuSprayProfileSettings crystalShallowsSpray =
            GetGpuSpraySettingsForProfile(BuiltInOceanProfile.CrystalShallows);
        [SerializeField] private GpuSprayProfileSettings goldenCinematicSpray =
            GetGpuSpraySettingsForProfile(BuiltInOceanProfile.GoldenCinematic);
        [SerializeField] private GpuSprayProfileSettings nordicStormSpray =
            GetGpuSpraySettingsForProfile(BuiltInOceanProfile.NordicStorm);

        private bool gpuSprayActive;

        public static GpuSprayProfileSettings GetGpuSpraySettingsForProfile(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.CrystalShallows => new GpuSprayProfileSettings
            {
                crestEmitRate = 0.08f, shoreEmitRate = 0.45f, crestThreshold = 0.22f, dropletRatio = 0.20f,
                plumeSize = 0.48f, dropletSpeed = 3.0f, backlitScatter = 0.22f, sprayAlpha = 0.10f,
                sprayTint = new Color(0.86f, 0.91f, 0.95f)
            },
            BuiltInOceanProfile.NordicStorm => new GpuSprayProfileSettings
            {
                crestEmitRate = 0.95f, shoreEmitRate = 2.60f, crestThreshold = 0.32f, dropletRatio = 0.34f,
                plumeSize = 0.92f, dropletSpeed = 6.2f, backlitScatter = 0.55f, sprayAlpha = 0.24f,
                sprayTint = new Color(0.96f, 0.98f, 1.00f)
            },
            _ => new GpuSprayProfileSettings
            {
                crestEmitRate = 0.32f, shoreEmitRate = 1.10f, crestThreshold = 0.28f, dropletRatio = 0.26f,
                plumeSize = 0.68f, dropletSpeed = 4.4f, backlitScatter = 0.38f, sprayAlpha = 0.16f,
                sprayTint = new Color(0.91f, 0.94f, 0.97f)
            }
        };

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
            {
                PublishSeaMist();
                PublishGpuSpray();
            }
        }

        private void LateUpdate()
        {
            if (!enableSpray)
            {
                gpuSprayActive = false;
                DisableLegacySpray(reefBreakSpray);
                DisableLegacySpray(crestSpindrift);
                return;
            }

            // Disposing the renderer feature can clear the shared weight while this component stays enabled.
            bool active = Shader.GetGlobalFloat(GpuSprayWeightId) > 0f;
            if (active != gpuSprayActive)
                SetLegacySprayVisibility(active);
        }

        private void OnDisable()
        {
            SetSeaMistWeight(0f);
            Shader.SetGlobalVector(MistProfileId, Vector4.zero);
            Shader.SetGlobalVector(MistLightingId, Vector4.zero);
            Shader.SetGlobalVector(MistTintId, Vector4.zero);
            OceanSeaMistRendererFeature.ActiveInstance?.ResetHistory();
            Shader.SetGlobalFloat(GpuSprayWeightId, 0f);
            Shader.SetGlobalVector(SprayLayerScalesId, Vector4.zero);
            Shader.SetGlobalVector(SprayEmissionId, Vector4.zero);
            Shader.SetGlobalVector(SprayAppearanceId, Vector4.zero);
            Shader.SetGlobalVector(SprayTintId, Vector4.zero);
            if (enableSpray)
            {
                SetLegacySprayVisibility(false);
            }
            else
            {
                gpuSprayActive = false;
                DisableLegacySpray(reefBreakSpray);
                DisableLegacySpray(crestSpindrift);
            }
            OceanSprayRendererFeature.ActiveInstance?.ResetPool();
        }

        public void ApplyProfile(BuiltInOceanProfile profile)
        {
            activeProfile = profile;
            var settings = GetSettingsForProfile(profile);
            if (enableSpray)
            {
                Configure(reefBreakSpray, settings.reefRate, settings.windVelocity, settings.sprayAlpha);
                Configure(crestSpindrift, settings.crestRate, settings.windVelocity, settings.sprayAlpha);
            }
            else
            {
                DisableLegacySpray(reefBreakSpray);
                DisableLegacySpray(crestSpindrift);
            }
            Configure(lowSeaMist, settings.mistRate, settings.windVelocity, settings.mistAlpha);
            if (isActiveAndEnabled)
            {
                PublishSeaMist();
                PublishGpuSpray();
            }
        }

        private void PublishGpuSpray()
        {
            if (!enableSpray)
            {
                Shader.SetGlobalFloat(GpuSprayWeightId, 0f);
                Shader.SetGlobalVector(SprayLayerScalesId, Vector4.zero);
                Shader.SetGlobalVector(SprayEmissionId, Vector4.zero);
                Shader.SetGlobalVector(SprayAppearanceId, Vector4.zero);
                Shader.SetGlobalVector(SprayTintId, Vector4.zero);
                OceanSprayRendererFeature.ActiveInstance?.ResetPool();
                gpuSprayActive = false;
                DisableLegacySpray(reefBreakSpray);
                DisableLegacySpray(crestSpindrift);
                return;
            }

            GpuSprayProfileSettings settings = activeProfile switch
            {
                BuiltInOceanProfile.CrystalShallows => crystalShallowsSpray,
                BuiltInOceanProfile.NordicStorm => nordicStormSpray,
                _ => goldenCinematicSpray
            };
            Shader.SetGlobalVector(SprayEmissionId, new Vector4(Mathf.Max(0f, settings.crestEmitRate),
                Mathf.Max(0f, settings.shoreEmitRate), Mathf.Clamp(settings.crestThreshold, 0f, 0.99f),
                Mathf.Clamp01(settings.dropletRatio)));
            Shader.SetGlobalVector(SprayAppearanceId, new Vector4(Mathf.Max(0.01f, settings.plumeSize),
                Mathf.Max(0.01f, settings.dropletSpeed), Mathf.Max(0f, settings.backlitScatter),
                Mathf.Clamp01(settings.sprayAlpha)));
            Shader.SetGlobalVector(SprayTintId, (Vector4)OceanAtmosphereController.SrgbToShaderLinear(settings.sprayTint));
            Shader.SetGlobalVector(SprayLayerScalesId, new Vector4(Mathf.Clamp(layer1DropletScale, 0f, 2f),
                Mathf.Clamp(layer2PlumeScale, 0f, 2f), 0f, 0f));

            float weight = useGpuSpray ? Mathf.Clamp01(gpuSprayWeight) : 0f;
            Shader.SetGlobalFloat(GpuSprayWeightId, weight);
            if (gpuSprayActive && weight <= 0f)
                OceanSprayRendererFeature.ActiveInstance?.ResetPool();
            SetLegacySprayVisibility(weight > 0f);
        }

        private void SetLegacySprayVisibility(bool active)
        {
            gpuSprayActive = active;
            SetLegacySprayVisibility(reefBreakSpray, gpuSprayActive);
            SetLegacySprayVisibility(crestSpindrift, gpuSprayActive);
        }

        private static void SetLegacySprayVisibility(ParticleSystem system, bool gpuSprayActive)
        {
            if (system != null && system.TryGetComponent(out ParticleSystemRenderer sprayRenderer))
                sprayRenderer.enabled = !gpuSprayActive;
        }

        private static void DisableLegacySpray(ParticleSystem system)
        {
            if (system == null)
                return;

            var emission = system.emission;
            emission.enabled = false;
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (system.TryGetComponent(out ParticleSystemRenderer sprayRenderer))
                sprayRenderer.enabled = false;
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
            Shader.SetGlobalVector(MistTintId, (Vector4)OceanAtmosphereController.SrgbToShaderLinear(settings.mistTint));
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
            if (enableSpray)
            {
                Simulate(reefBreakSpray, reefSeed, seconds);
                Simulate(crestSpindrift, crestSeed, seconds);
            }
            else
            {
                DisableLegacySpray(reefBreakSpray);
                DisableLegacySpray(crestSpindrift);
            }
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
