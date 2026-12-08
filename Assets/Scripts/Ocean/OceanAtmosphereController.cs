using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Water.Ocean
{
    [Serializable]
    public struct AtmosphereProfileSettings
    {
        public float sunPitchDegrees;
        public float sunYawDegrees;
        public Color sunColor;
        [Min(0f)] public float sunIntensity;

        public Color horizonColor;
        public Color zenithColor;
        public Color fogColor;
        [Min(1f)] public float fogDistance;
        [Min(0f)] public float ambientScale;
        public Color ambientSkyColor;
        public Color ambientEquatorColor;
        public Color ambientGroundColor;

        [Range(0f, 1f)] public float cloudWeight;
        [Range(0f, 1f)] public float cloudCoverage;
        [Range(0f, 3f)] public float cloudDensity;
        [Min(150f)] public float cloudAltitude;
        [Min(0.000001f)] public float cloudScale;
        [Range(0.04f, 0.65f)] public float cloudSoftness;
        [Range(0f, 1f)] public float cloudShadowStrength;
        [Range(0f, 3f)] public float cloudSilverLining;
        [Range(0f, 1f)] public float cloudDetailWarp;
        [Range(0f, 1f)] public float cloudHorizonFade;
        public Color cloudLightColor;
        [Range(0f, 1f)] public float cloudMultiScatter;
        public Color cloudShadowColor;
        [Range(0.35f, 0.85f)] public float cloudPhaseG;
        public Vector2 cloudWindSpeed;
    }

    [ExecuteAlways]
    public sealed class OceanAtmosphereController : MonoBehaviour
    {
        [SerializeField] private BuiltInOceanProfile activeProfile = BuiltInOceanProfile.GoldenCinematic;
        [SerializeField] private Light sunLight;
        [SerializeField] private FFTOceanSurface oceanSurface;
        [SerializeField] private OceanSpectrumPreset goldenCinematicPreset;
        [SerializeField] private OceanSpectrumPreset crystalShallowsPreset;
        [SerializeField] private OceanSpectrumPreset nordicStormPreset;
        [SerializeField] private bool enablePlayModeHotkeys = true;
        [SerializeField] private bool applyOnPlayStart = true;
        [SerializeField] private bool clearGlobalsOnDisable = true;
        [SerializeField] private bool animateClouds = true;
        [SerializeField] private AtmosphereProfileSettings goldenCinematic =
            CreateBuiltInProfile(BuiltInOceanProfile.GoldenCinematic);
        [SerializeField] private AtmosphereProfileSettings crystalShallows =
            CreateBuiltInProfile(BuiltInOceanProfile.CrystalShallows);
        [SerializeField] private AtmosphereProfileSettings nordicStorm =
            CreateBuiltInProfile(BuiltInOceanProfile.NordicStorm);

        [SerializeField] private OceanAtmosphereVfxController atmosphereVfx;
        [SerializeField] private OceanBuoyBeaconController buoyBeacon;

        public BuiltInOceanProfile ActiveProfile => activeProfile;
        public event Action<BuiltInOceanProfile> ProfileApplied;

        private static readonly int AtmosphereWeightId = Shader.PropertyToID("_OceanGlobalAtmosphereWeight");
        private static readonly int HorizonColorId = Shader.PropertyToID("_OceanGlobalHorizonColor");
        private static readonly int ZenithColorId = Shader.PropertyToID("_OceanGlobalZenithColor");
        private static readonly int FogColorId = Shader.PropertyToID("_OceanGlobalFogColor");
        private static readonly int FogDistanceId = Shader.PropertyToID("_OceanGlobalFogDistance");
        private static readonly int AmbientScaleId = Shader.PropertyToID("_OceanGlobalAmbientScale");
        private static readonly int CloudParams0Id = Shader.PropertyToID("_OceanCloudParams0");
        private static readonly int CloudParams1Id = Shader.PropertyToID("_OceanCloudParams1");
        private static readonly int CloudWindOffsetId = Shader.PropertyToID("_OceanCloudWindOffset");
        private static readonly int CloudLightColorId = Shader.PropertyToID("_OceanCloudLightColor");
        private static readonly int CloudShadowColorId = Shader.PropertyToID("_OceanCloudShadowColor");
        private static readonly int WetnessGlobalParamsId = Shader.PropertyToID("_OceanWetnessGlobalParams");

        private double cloudTime;
        private MeshRenderer runtimeMaterialRenderer;
        private Material originalMaterial;
        private Material runtimeMaterial;

        public static AtmosphereProfileSettings CreateBuiltInProfile(BuiltInOceanProfile profile)
        {
            switch (profile)
            {
                case BuiltInOceanProfile.GoldenCinematic:
                    return new AtmosphereProfileSettings
                    {
                        sunPitchDegrees = 7.5f, sunYawDegrees = 164f,
                        sunColor = new Color(1f, 0.78f, 0.52f), sunIntensity = 2.25f,
                        horizonColor = new Color(0.88f, 0.62f, 0.42f),
                        zenithColor = new Color(0.055f, 0.145f, 0.34f),
                        fogColor = new Color(0.88f, 0.62f, 0.42f), fogDistance = 420f, ambientScale = 0.62f,
                        ambientSkyColor = new Color(0.36f, 0.49f, 0.74f),
                        ambientEquatorColor = new Color(0.44f, 0.34f, 0.30f),
                        ambientGroundColor = new Color(0.16f, 0.18f, 0.26f),
                        cloudWeight = 1f, cloudCoverage = 0.44f, cloudDensity = 1.65f, cloudAltitude = 1100f,
                        cloudScale = 0.00085f, cloudSoftness = 0.17f,
                        cloudShadowStrength = 0.62f, cloudSilverLining = 2.25f,
                        cloudDetailWarp = 0.62f, cloudHorizonFade = 0.74f,
                        cloudLightColor = new Color(1f, 0.95f, 0.88f), cloudMultiScatter = 0.24f,
                        cloudShadowColor = new Color(0.32f, 0.43f, 0.80f), cloudPhaseG = 0.71f,
                        cloudWindSpeed = new Vector2(12f, 5f)
                    };
                case BuiltInOceanProfile.CrystalShallows:
                    return new AtmosphereProfileSettings
                    {
                        sunPitchDegrees = 32f, sunYawDegrees = 152f,
                        sunColor = new Color(1f, 0.96f, 0.90f), sunIntensity = 2.15f,
                        horizonColor = new Color(0.62f, 0.82f, 0.94f),
                        zenithColor = new Color(0.07f, 0.32f, 0.72f),
                        fogColor = new Color(0.62f, 0.82f, 0.94f), fogDistance = 520f, ambientScale = 0.74f,
                        ambientSkyColor = new Color(0.49f, 0.67f, 0.85f),
                        ambientEquatorColor = new Color(0.48f, 0.60f, 0.62f),
                        ambientGroundColor = new Color(0.23f, 0.25f, 0.24f),
                        cloudWeight = 1f, cloudCoverage = 0.32f, cloudDensity = 0.95f, cloudAltitude = 1400f,
                        cloudScale = 0.00090f, cloudSoftness = 0.22f,
                        cloudShadowStrength = 0.38f, cloudSilverLining = 0.82f,
                        cloudDetailWarp = 0.32f, cloudHorizonFade = 0.82f,
                        cloudLightColor = new Color(1f, 0.99f, 0.96f), cloudMultiScatter = 0.40f,
                        cloudShadowColor = new Color(0.72f, 0.81f, 0.95f), cloudPhaseG = 0.62f,
                        cloudWindSpeed = new Vector2(7f, 2f)
                    };
                case BuiltInOceanProfile.NordicStorm:
                    return new AtmosphereProfileSettings
                    {
                        sunPitchDegrees = 12f, sunYawDegrees = 162f,
                        sunColor = new Color(0.76f, 0.84f, 0.92f), sunIntensity = 0.95f,
                        horizonColor = new Color(0.28f, 0.34f, 0.39f),
                        zenithColor = new Color(0.09f, 0.13f, 0.18f),
                        fogColor = new Color(0.28f, 0.34f, 0.39f), fogDistance = 240f, ambientScale = 0.52f,
                        ambientSkyColor = new Color(0.25f, 0.31f, 0.37f),
                        ambientEquatorColor = new Color(0.20f, 0.25f, 0.28f),
                        ambientGroundColor = new Color(0.10f, 0.13f, 0.16f),
                        cloudWeight = 1f, cloudCoverage = 0.72f, cloudDensity = 2.15f, cloudAltitude = 800f,
                        cloudScale = 0.00072f, cloudSoftness = 0.14f,
                        cloudShadowStrength = 0.80f, cloudSilverLining = 0.76f,
                        cloudDetailWarp = 0.72f, cloudHorizonFade = 0.65f,
                        cloudLightColor = new Color(0.88f, 0.95f, 1f), cloudMultiScatter = 0.18f,
                        cloudShadowColor = new Color(0.49f, 0.57f, 0.67f), cloudPhaseG = 0.68f,
                        cloudWindSpeed = new Vector2(23f, 9f)
                    };
                default:
                    throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.");
            }
        }

        public AtmosphereProfileSettings GetProfileSettings(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.GoldenCinematic => goldenCinematic,
            BuiltInOceanProfile.CrystalShallows => crystalShallows,
            BuiltInOceanProfile.NordicStorm => nordicStorm,
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.")
        };

        public OceanSpectrumPreset GetSpectrumPreset(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.GoldenCinematic => goldenCinematicPreset,
            BuiltInOceanProfile.CrystalShallows => crystalShallowsPreset,
            BuiltInOceanProfile.NordicStorm => nordicStormPreset,
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.")
        };

        public void ApplyProfile(BuiltInOceanProfile profile, bool applyBandGenerators = false,
            bool applySceneLighting = true, bool applyOceanMaterial = true)
        {
            bool playing = Application.IsPlaying(this);
            if (Application.isPlaying && !playing)
                return;

            AtmosphereProfileSettings settings = GetProfileSettings(profile);
            activeProfile = profile;
            ApplyCurrentGlobalsOnly();

            if (applySceneLighting)
            {
                if (sunLight != null && (!playing || Application.IsPlaying(sunLight)))
                {
                    sunLight.transform.rotation = Quaternion.Euler(settings.sunPitchDegrees, settings.sunYawDegrees, 0f);
                    sunLight.color = settings.sunColor;
                    sunLight.intensity = Mathf.Max(0f, settings.sunIntensity);
                }

                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = settings.ambientSkyColor;
                RenderSettings.ambientEquatorColor = settings.ambientEquatorColor;
                RenderSettings.ambientGroundColor = settings.ambientGroundColor;
                RenderSettings.ambientIntensity = Mathf.Max(0f, settings.ambientScale);
                RenderSettings.reflectionIntensity = Mathf.Clamp01(settings.ambientScale);
            }

            OceanSpectrumPreset preset = GetSpectrumPreset(profile);
            if (preset != null && oceanSurface != null && (!playing || Application.IsPlaying(oceanSurface)))
            {
                Material oceanMaterial = null;
                if (applyOceanMaterial && oceanSurface.TryGetComponent(out MeshRenderer renderer))
                    oceanMaterial = GetOceanMaterial(renderer, playing);

                preset.ApplyToSurface(oceanSurface, oceanMaterial, applyBandGenerators);
            }

            if (atmosphereVfx != null)
                atmosphereVfx.ApplyProfile(profile);
            if (buoyBeacon != null)
                buoyBeacon.ApplyProfile(profile);
            ProfileApplied?.Invoke(profile);
        }

        public void ResetProfilesToBuiltInDefaults()
        {
            goldenCinematic = CreateBuiltInProfile(BuiltInOceanProfile.GoldenCinematic);
            crystalShallows = CreateBuiltInProfile(BuiltInOceanProfile.CrystalShallows);
            nordicStorm = CreateBuiltInProfile(BuiltInOceanProfile.NordicStorm);
            ApplyCurrentGlobalsOnly();
        }

        public void ApplyCurrentGlobalsOnly()
        {
            AtmosphereProfileSettings settings = GetProfileSettings(activeProfile);
            Shader.SetGlobalFloat(AtmosphereWeightId, 1f);
            Shader.SetGlobalColor(HorizonColorId, settings.horizonColor);
            Shader.SetGlobalColor(ZenithColorId, settings.zenithColor);
            Shader.SetGlobalColor(FogColorId, settings.fogColor);
            Shader.SetGlobalFloat(FogDistanceId, Mathf.Max(1f, settings.fogDistance));
            Shader.SetGlobalFloat(AmbientScaleId, Mathf.Max(0f, settings.ambientScale));
            Shader.SetGlobalVector(CloudParams0Id, new Vector4(settings.cloudWeight, settings.cloudCoverage,
                settings.cloudDensity, settings.cloudAltitude));
            Shader.SetGlobalVector(CloudParams1Id, new Vector4(settings.cloudScale, settings.cloudSoftness,
                settings.cloudShadowStrength, settings.cloudSilverLining));
            Shader.SetGlobalColor(CloudLightColorId, WithAlpha(settings.cloudLightColor, settings.cloudMultiScatter));
            Shader.SetGlobalColor(CloudShadowColorId, WithAlpha(settings.cloudShadowColor, settings.cloudPhaseG));
            Shader.SetGlobalVector(WetnessGlobalParamsId, activeProfile switch
            {
                BuiltInOceanProfile.GoldenCinematic => new Vector4(0f, 0.28f, 1f, 0f),
                BuiltInOceanProfile.CrystalShallows => new Vector4(0f, 0.14f, 0.85f, 0f),
                BuiltInOceanProfile.NordicStorm => new Vector4(0f, 0.55f, 1.35f, 0.85f),
                _ => Vector4.zero
            });
            ApplyWindOffset(settings);
        }

        public void SetCloudTime(double timeSeconds)
        {
            cloudTime = double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds) ? 0d : timeSeconds;
            ApplyWindOffset(GetProfileSettings(activeProfile));
        }

        public static void ClearGlobalOverrides()
        {
            Shader.SetGlobalFloat(AtmosphereWeightId, 0f);
            Shader.SetGlobalVector(CloudParams0Id, Vector4.zero);
            Shader.SetGlobalVector(WetnessGlobalParamsId, Vector4.zero);
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }

        private void ApplyWindOffset(AtmosphereProfileSettings settings)
        {
            Shader.SetGlobalVector(CloudWindOffsetId, new Vector4(
                (float)(settings.cloudWindSpeed.x * cloudTime), (float)(settings.cloudWindSpeed.y * cloudTime),
                settings.cloudDetailWarp, settings.cloudHorizonFade));
        }

        private Material GetOceanMaterial(MeshRenderer renderer, bool playing)
        {
            if (!playing)
                return renderer.sharedMaterial;

            if (runtimeMaterialRenderer == renderer && runtimeMaterial != null
                && renderer.sharedMaterial == runtimeMaterial)
                return runtimeMaterial;

            ReleaseRuntimeMaterial();
            Material sharedBefore = renderer.sharedMaterial;
            if (sharedBefore == null)
                return null;

            Material instance = renderer.material;
            if (instance != sharedBefore)
            {
                runtimeMaterialRenderer = renderer;
                originalMaterial = sharedBefore;
                runtimeMaterial = instance;
            }
            return instance;
        }

        private void ReleaseRuntimeMaterial()
        {
            if (runtimeMaterial != null)
            {
                // Restore the source only if this instance is still bound to the renderer.
                if (runtimeMaterialRenderer != null && runtimeMaterialRenderer.sharedMaterial == runtimeMaterial)
                    runtimeMaterialRenderer.sharedMaterial = originalMaterial;
                Destroy(runtimeMaterial);
            }
            runtimeMaterialRenderer = null;
            originalMaterial = null;
            runtimeMaterial = null;
        }

        private void OnEnable()
        {
            if (!Application.isPlaying || Application.IsPlaying(this))
                ApplyCurrentGlobalsOnly();
        }

        private void OnValidate()
        {
            if (!Application.isPlaying)
                ApplyCurrentGlobalsOnly();
        }

        private void Start()
        {
            if (applyOnPlayStart && Application.IsPlaying(this))
                ApplyProfile(activeProfile);
        }

        private void Update()
        {
            if (!Application.IsPlaying(this))
                return;

#if ENABLE_LEGACY_INPUT_MANAGER
            if (enablePlayModeHotkeys)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1))
                    ApplyProfile(BuiltInOceanProfile.GoldenCinematic);
                else if (Input.GetKeyDown(KeyCode.Alpha2))
                    ApplyProfile(BuiltInOceanProfile.CrystalShallows);
                else if (Input.GetKeyDown(KeyCode.Alpha3))
                    ApplyProfile(BuiltInOceanProfile.NordicStorm);
            }
#endif

            if (animateClouds && Time.deltaTime != 0f)
                SetCloudTime(cloudTime + Time.deltaTime);
        }

        private void OnDisable()
        {
            if (clearGlobalsOnDisable && (!Application.isPlaying || Application.IsPlaying(this)))
                ClearGlobalOverrides();
        }

        private void OnDestroy() => ReleaseRuntimeMaterial();
    }
}
