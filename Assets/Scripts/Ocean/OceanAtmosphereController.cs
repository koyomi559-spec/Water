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

        [Range(0f, 1f)] public float physicalAtmosphereWeight;
        [Min(0f)] public float rayleighScale;
        [Min(0f)] public float mieScatteringScale;
        [Range(0.2f, 0.95f)] public float mieAnisotropy;
        [Min(0f)] public float ozoneScale;
        [Min(0.001f)] public float atmosphereExposure;
        [Min(0f)] public float seaSaltFogDensity;
        [Min(0.005f)] public float seaSaltFogHeightFalloff;
        [Min(0f)] public float sunDiskIntensity;
        public Color skyTint;
        public Color nightSkyColor;
        public Color sunArtisticTint;

        [Range(0f, 1f)] public float volumetricCloudWeight;
        [Min(200f)] public float cloudLayerBottomAltitude;
        [Min(200f)] public float cloudLayerThickness;
        [Range(0f, 1f)] public float cloudType;
        [Range(0f, 1f)] public float cloudDetailErosion;
        [Range(0f, 1f)] public float cirrusCoverage;
        [Range(0f, 2f)] public float cirrusDensity;
        [Min(3000f)] public float cirrusAltitude;
        [Min(0.00001f)] public float cirrusScale;
        [Range(0f, 1f)] public float cloudPowderStrength;
        public bool useGlobalOceanWind;
        [Min(0f)] public float cloudWindShear;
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
        public static OceanAtmosphereController ActiveController { get; private set; }
        public int DirtyVersion { get; private set; }

        public bool UsePhysicalAtmosphere
        {
            get => GetProfileSettings(activeProfile).physicalAtmosphereWeight > 0.0001f;
            set
            {
                ref AtmosphereProfileSettings profile = ref GetStoredProfile(activeProfile);
                var settings = GetProfileSettings(activeProfile);
                settings.physicalAtmosphereWeight = value ? 1f : 0f;
                profile = settings;
                ApplyCurrentGlobalsOnly();
            }
        }

        public bool UseVolumetricClouds
        {
            get => GetProfileSettings(activeProfile).volumetricCloudWeight > 0.0001f;
            set
            {
                ref AtmosphereProfileSettings profile = ref GetStoredProfile(activeProfile);
                var settings = GetProfileSettings(activeProfile);
                settings.volumetricCloudWeight = value ? 1f : 0f;
                profile = settings;
                ApplyVolumetricCloudGlobals(settings);
            }
        }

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
        private static readonly int OceanWindDirectionId = Shader.PropertyToID("_OceanWindDirection");
        private static readonly int VolumetricCloudWeightId = Shader.PropertyToID("_OceanVolumetricCloudWeight");
        private static readonly int CloudDebugModeId = Shader.PropertyToID("_OceanCloudDebugMode");
        private static readonly int CloudShadowParamsId = Shader.PropertyToID("_OceanCloudShadowParams");
        private static readonly int CloudCameraReadyId = Shader.PropertyToID("_OceanVolCloudCameraReady");
        private static readonly int VolCloudLayerParamsId = Shader.PropertyToID("_OceanVolCloudLayerParams");
        private static readonly int VolCloudCirrusParamsId = Shader.PropertyToID("_OceanVolCloudCirrusParams");
        private static readonly int VolCloudLightParamsId = Shader.PropertyToID("_OceanVolCloudLightParams");
        private static readonly int VolCloudWindOffsetId = Shader.PropertyToID("_OceanVolCloudWindOffset");
        private static readonly int WetnessGlobalParamsId = Shader.PropertyToID("_OceanWetnessGlobalParams");

        internal static readonly int PhysicalWeightId = Shader.PropertyToID("_OceanPhysAtmosphereWeight");
        internal static readonly int RayleighMieId = Shader.PropertyToID("_OceanAtmoRayleighMie");
        internal static readonly int PhysicalFogId = Shader.PropertyToID("_OceanAtmoFogParams");
        internal static readonly int SkyTintId = Shader.PropertyToID("_OceanAtmoSkyTint");
        internal static readonly int NightColorId = Shader.PropertyToID("_OceanAtmoNightColor");
        internal static readonly int PhysicalSunDirectionId = Shader.PropertyToID("_OceanAtmoSunDirection");
        private static readonly int SkyDebugModeId = Shader.PropertyToID("_OceanSkyDebugMode");

        private double cloudTime;
        private MeshRenderer runtimeMaterialRenderer;
        private Material originalMaterial;
        private Material runtimeMaterial;

        public static AtmosphereProfileSettings CreateBuiltInProfile(BuiltInOceanProfile profile)
        {
            AtmosphereProfileSettings settings;
            switch (profile)
            {
                case BuiltInOceanProfile.GoldenCinematic:
                    settings = new AtmosphereProfileSettings
                    {
                        sunPitchDegrees = 7.5f, sunYawDegrees = 164f,
                        sunColor = new Color(1f, 0.78f, 0.52f), sunIntensity = 2.45f,
                        horizonColor = new Color(0.88f, 0.62f, 0.42f),
                        zenithColor = new Color(0.055f, 0.145f, 0.34f),
                        fogColor = new Color(0.88f, 0.62f, 0.42f), fogDistance = 420f, ambientScale = 0.82f,
                        ambientSkyColor = new Color(0.36f, 0.49f, 0.74f),
                        ambientEquatorColor = new Color(0.44f, 0.34f, 0.30f),
                        ambientGroundColor = new Color(0.16f, 0.18f, 0.26f),
                        cloudWeight = 1f, cloudCoverage = 0.36f, cloudDensity = 1.18f, cloudAltitude = 1100f,
                        cloudScale = 0.00085f, cloudSoftness = 0.17f,
                        cloudShadowStrength = 0.44f, cloudSilverLining = 2.25f,
                        cloudDetailWarp = 0.62f, cloudHorizonFade = 0.74f,
                        cloudLightColor = new Color(1f, 0.95f, 0.88f), cloudMultiScatter = 0.24f,
                        cloudShadowColor = new Color(0.32f, 0.43f, 0.80f), cloudPhaseG = 0.71f,
                        cloudWindSpeed = new Vector2(12f, 5f),
                        volumetricCloudWeight = 1f,
                        cloudLayerBottomAltitude = 1300f,
                        cloudLayerThickness = 2400f,
                        cloudType = 0.58f,
                        cloudDetailErosion = 0.42f,
                        cirrusCoverage = 0.38f,
                        cirrusDensity = 0.65f,
                        cirrusAltitude = 9000f,
                        cirrusScale = 0.00018f,
                        cloudPowderStrength = 0.55f,
                        useGlobalOceanWind = true,
                        cloudWindShear = 12f,
                        physicalAtmosphereWeight = 1f,
                        rayleighScale = 1.12f, mieScatteringScale = 1.15f, mieAnisotropy = 0.86f, ozoneScale = 0.85f,
                        atmosphereExposure = 5.8f, seaSaltFogDensity = 0.0018f, seaSaltFogHeightFalloff = 0.036f,
                        sunDiskIntensity = 24f, skyTint = new Color(0.96f, 0.96f, 1.04f),
                        sunArtisticTint = new Color(1.06f, 1.02f, 0.98f), nightSkyColor = new Color(0.008f, 0.014f, 0.030f)
                    };
                    break;
                case BuiltInOceanProfile.CrystalShallows:
                    settings = new AtmosphereProfileSettings
                    {
                        sunPitchDegrees = 35f, sunYawDegrees = 152f,
                        sunColor = new Color(1f, 0.96f, 0.90f), sunIntensity = 2.25f,
                        horizonColor = new Color(0.62f, 0.82f, 0.94f),
                        zenithColor = new Color(0.07f, 0.32f, 0.72f),
                        fogColor = new Color(0.62f, 0.82f, 0.94f), fogDistance = 520f, ambientScale = 0.82f,
                        ambientSkyColor = new Color(0.49f, 0.67f, 0.85f),
                        ambientEquatorColor = new Color(0.48f, 0.60f, 0.62f),
                        ambientGroundColor = new Color(0.23f, 0.25f, 0.24f),
                        cloudWeight = 1f, cloudCoverage = 0.32f, cloudDensity = 0.95f, cloudAltitude = 1400f,
                        cloudScale = 0.00090f, cloudSoftness = 0.22f,
                        cloudShadowStrength = 0.38f, cloudSilverLining = 0.82f,
                        cloudDetailWarp = 0.32f, cloudHorizonFade = 0.82f,
                        cloudLightColor = new Color(1f, 0.99f, 0.96f), cloudMultiScatter = 0.40f,
                        cloudShadowColor = new Color(0.72f, 0.81f, 0.95f), cloudPhaseG = 0.62f,
                        cloudWindSpeed = new Vector2(7f, 2f),
                        volumetricCloudWeight = 1f,
                        cloudLayerBottomAltitude = 1600f,
                        cloudLayerThickness = 1800f,
                        cloudType = 0.42f,
                        cloudDetailErosion = 0.36f,
                        cirrusCoverage = 0.46f,
                        cirrusDensity = 0.58f,
                        cirrusAltitude = 9000f,
                        cirrusScale = 0.00020f,
                        cloudPowderStrength = 0.40f,
                        useGlobalOceanWind = true,
                        cloudWindShear = 10f,
                        physicalAtmosphereWeight = 1f,
                        rayleighScale = 0.85f, mieScatteringScale = 0.80f, mieAnisotropy = 0.72f, ozoneScale = 0.55f,
                        atmosphereExposure = 6.2f, seaSaltFogDensity = 0.0012f, seaSaltFogHeightFalloff = 0.042f,
                        sunDiskIntensity = 18f, skyTint = new Color(0.92f, 0.97f, 1.02f),
                        sunArtisticTint = new Color(1.00f, 1.00f, 1.00f), nightSkyColor = new Color(0.008f, 0.015f, 0.032f)
                    };
                    break;
                case BuiltInOceanProfile.NordicStorm:
                    settings = new AtmosphereProfileSettings
                    {
                        sunPitchDegrees = 14f, sunYawDegrees = 162f,
                        sunColor = new Color(0.76f, 0.84f, 0.92f), sunIntensity = 0.95f,
                        horizonColor = new Color(0.28f, 0.34f, 0.39f),
                        zenithColor = new Color(0.09f, 0.13f, 0.18f),
                        fogColor = new Color(0.28f, 0.34f, 0.39f), fogDistance = 240f, ambientScale = 0.74f,
                        ambientSkyColor = new Color(0.25f, 0.31f, 0.37f),
                        ambientEquatorColor = new Color(0.20f, 0.25f, 0.28f),
                        ambientGroundColor = new Color(0.10f, 0.13f, 0.16f),
                        cloudWeight = 1f, cloudCoverage = 0.78f, cloudDensity = 1.75f, cloudAltitude = 800f,
                        cloudScale = 0.00072f, cloudSoftness = 0.14f,
                        cloudShadowStrength = 0.80f, cloudSilverLining = 0.76f,
                        cloudDetailWarp = 0.72f, cloudHorizonFade = 0.65f,
                        cloudLightColor = new Color(0.88f, 0.95f, 1f), cloudMultiScatter = 0.18f,
                        cloudShadowColor = new Color(0.49f, 0.57f, 0.67f), cloudPhaseG = 0.68f,
                        cloudWindSpeed = new Vector2(23f, 9f),
                        volumetricCloudWeight = 1f,
                        cloudLayerBottomAltitude = 950f,
                        cloudLayerThickness = 3200f,
                        cloudType = 0.85f,
                        cloudDetailErosion = 0.48f,
                        cirrusCoverage = 0.24f,
                        cirrusDensity = 0.55f,
                        cirrusAltitude = 9000f,
                        cirrusScale = 0.00015f,
                        cloudPowderStrength = 0.65f,
                        useGlobalOceanWind = true,
                        cloudWindShear = 15f,
                        physicalAtmosphereWeight = 1f,
                        rayleighScale = 0.52f, mieScatteringScale = 2.65f, mieAnisotropy = 0.78f, ozoneScale = 0.35f,
                        atmosphereExposure = 2.95f, seaSaltFogDensity = 0.0044f, seaSaltFogHeightFalloff = 0.022f,
                        sunDiskIntensity = 10f, skyTint = new Color(0.76f, 0.82f, 0.90f),
                        sunArtisticTint = new Color(0.90f, 0.95f, 1.02f), nightSkyColor = new Color(0.006f, 0.009f, 0.016f)
                    };
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.");
            }
            DerivePhysicalLighting(ref settings);
            return settings;
        }

        public static Color EvaluatePhysicalSunTransmittance(float sunPitchDegrees, float rayleighScale,
            float mieScatteringScale, float ozoneScale, float viewHeightKm = 0.01f)
        {
            const double planetRadius = 6360.0;
            const double atmosphereRadius = 6460.0;
            const int steps = 64;
            float pitch = Mathf.Clamp(FiniteOr(sunPitchDegrees, 0f), -90f, 90f);
            float belowHorizonFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-6f, 0f, pitch));
            double r = planetRadius + Mathf.Clamp(FiniteOr(viewHeightKm, 0.01f), 0f, 100f);
            double projection = r * Math.Sin(Math.Max(0.0, pitch) * Math.PI / 180.0);
            double distance = Math.Sqrt(projection * projection
                + (atmosphereRadius - r) * (atmosphereRadius + r)) - projection;

            double rayleigh = 0.0, mie = 0.0, ozone = 0.0;
            double t0 = 0.0;
            for (int i = 1; i <= steps; i++)
            {
                double s = (double)i / steps;
                double t1 = distance * s * s;
                double midpoint = 0.5 * (t0 + t1);
                double h = Math.Max(0.0, Math.Sqrt(r * r + midpoint * (midpoint + 2.0 * projection)) - planetRadius);
                double dt = t1 - t0;
                rayleigh += Math.Exp(-h / 8.0) * dt;
                mie += Math.Exp(-h / 1.2) * dt;
                ozone += Math.Max(0.0, 1.0 - Math.Abs(h - 25.0) / 15.0) * dt;
                t0 = t1;
            }

            rayleigh *= NonNegative(rayleighScale);
            mie *= 0.004440 * NonNegative(mieScatteringScale);
            ozone *= NonNegative(ozoneScale);
            return new Color(
                belowHorizonFade * (float)Math.Exp(-0.005802 * rayleigh - mie - 0.000650 * ozone),
                belowHorizonFade * (float)Math.Exp(-0.013558 * rayleigh - mie - 0.001881 * ozone),
                belowHorizonFade * (float)Math.Exp(-0.033100 * rayleigh - mie - 0.000085 * ozone));
        }

        public static void DerivePhysicalLighting(ref AtmosphereProfileSettings settings)
        {
            Color sunlight = EvaluatePhysicalSunTransmittance(settings.sunPitchDegrees,
                settings.rayleighScale, settings.mieScatteringScale, settings.ozoneScale);
            settings.sunColor = NonNegativeRgb(sunlight * settings.sunArtisticTint);

            // Convert vertical and grazing optical depths to diffuse linear irradiance for Unity's Trilight ambient.
            Color zenith = EvaluatePhysicalSunTransmittance(90f, settings.rayleighScale, settings.mieScatteringScale, settings.ozoneScale);
            Color horizon = EvaluatePhysicalSunTransmittance(4f, settings.rayleighScale, settings.mieScatteringScale, settings.ozoneScale);
            float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-7f, 9f, settings.sunPitchDegrees));
            Color diffuseSun = Color.Lerp(new Color(0.35f, 0.42f, 0.52f), sunlight, 0.5f);
            float exposure = NonNegative(settings.atmosphereExposure);
            // Blend sky/equator fill with neutral Mie/cloud scatter so linear SH stays physically bounded
            // without tinting neutral limestone rocks cyan or crushing overcast hulls to black.
            Color skyFill = Color.Lerp(new Color(0.24f, 0.27f, 0.32f), Color.white - zenith, 0.60f);
            Color equatorFill = Color.Lerp(new Color(0.46f, 0.47f, 0.49f), Color.white - horizon, 0.38f);
            settings.ambientSkyColor = NonNegativeRgb(Color.Lerp(settings.nightSkyColor,
                skyFill * diffuseSun * settings.skyTint * (0.28f * exposure), day));
            settings.ambientEquatorColor = NonNegativeRgb(Color.Lerp(settings.nightSkyColor,
                equatorFill * diffuseSun * settings.skyTint * (0.16f * exposure), day));
            settings.ambientGroundColor = NonNegativeRgb(Color.Lerp(settings.nightSkyColor * 0.5f,
                settings.ambientEquatorColor * new Color(0.32f, 0.36f, 0.40f), day));
        }

        internal static Color LinearToUnityColor(Color linearColor)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                return linearColor;
            return new Color(
                Mathf.LinearToGammaSpace(NonNegative(linearColor.r)),
                Mathf.LinearToGammaSpace(NonNegative(linearColor.g)),
                Mathf.LinearToGammaSpace(NonNegative(linearColor.b)),
                linearColor.a);
        }

        internal static Color SrgbToShaderLinear(Color srgbColor)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                return srgbColor;
            Color linear = srgbColor.linear;
            linear.a = srgbColor.a;
            return linear;
        }

        public AtmosphereProfileSettings GetProfileSettings(BuiltInOceanProfile profile)
        {
            var settings = GetStoredProfile(profile);
            bool needsAtmosphereDefaults = !(settings.atmosphereExposure > 0f);
            if (!needsAtmosphereDefaults && settings.cloudLayerThickness > 0f)
                return settings;

            // Unity deserializes fields added to an existing scene as zero. Preserve its authored legacy values.
            AtmosphereProfileSettings defaults = CreateBuiltInProfile(profile);
            if (needsAtmosphereDefaults)
            {
                settings.physicalAtmosphereWeight = defaults.physicalAtmosphereWeight;
                settings.rayleighScale = defaults.rayleighScale;
                settings.mieScatteringScale = defaults.mieScatteringScale;
                settings.mieAnisotropy = defaults.mieAnisotropy;
                settings.ozoneScale = defaults.ozoneScale;
                settings.atmosphereExposure = defaults.atmosphereExposure;
                settings.seaSaltFogDensity = defaults.seaSaltFogDensity;
                settings.seaSaltFogHeightFalloff = defaults.seaSaltFogHeightFalloff;
                settings.sunDiskIntensity = defaults.sunDiskIntensity;
                settings.skyTint = defaults.skyTint;
                settings.nightSkyColor = defaults.nightSkyColor;
                settings.sunArtisticTint = defaults.sunArtisticTint;
            }

            if (settings.cloudLayerThickness <= 0f)
            {
                settings.volumetricCloudWeight = defaults.volumetricCloudWeight;
                settings.cloudLayerBottomAltitude = defaults.cloudLayerBottomAltitude;
                settings.cloudLayerThickness = defaults.cloudLayerThickness;
                settings.cloudType = defaults.cloudType;
                settings.cloudDetailErosion = defaults.cloudDetailErosion;
                settings.cirrusCoverage = defaults.cirrusCoverage;
                settings.cirrusDensity = defaults.cirrusDensity;
                settings.cirrusAltitude = defaults.cirrusAltitude;
                settings.cirrusScale = defaults.cirrusScale;
                settings.cloudPowderStrength = defaults.cloudPowderStrength;
                settings.useGlobalOceanWind = defaults.useGlobalOceanWind;
                settings.cloudWindShear = defaults.cloudWindShear;
            }

            return settings;
        }

        private ref AtmosphereProfileSettings GetStoredProfile(BuiltInOceanProfile profile)
        {
            switch (profile)
            {
                case BuiltInOceanProfile.GoldenCinematic: return ref goldenCinematic;
                case BuiltInOceanProfile.CrystalShallows: return ref crystalShallows;
                case BuiltInOceanProfile.NordicStorm: return ref nordicStorm;
                default: throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.");
            }
        }

        public OceanSpectrumPreset GetSpectrumPreset(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.GoldenCinematic => goldenCinematicPreset,
            BuiltInOceanProfile.CrystalShallows => crystalShallowsPreset,
            BuiltInOceanProfile.NordicStorm => nordicStormPreset,
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.")
        };

        public void SetSunAngles(float pitchDegrees, float yawDegrees, bool derivePhysicalLighting = true)
        {
            if (Application.isPlaying && !Application.IsPlaying(this))
                return;

            ref AtmosphereProfileSettings profile = ref GetStoredProfile(activeProfile);
            var settings = GetProfileSettings(activeProfile);
            settings.sunPitchDegrees = Mathf.Clamp(FiniteOr(pitchDegrees, settings.sunPitchDegrees), -90f, 90f);
            settings.sunYawDegrees = FiniteOr(yawDegrees, settings.sunYawDegrees);
            if (derivePhysicalLighting)
                DerivePhysicalLighting(ref settings);
            profile = settings;
            ApplySceneLighting(settings, Application.IsPlaying(this));
            ApplyCurrentGlobalsOnly();
        }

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
                ApplySceneLighting(settings, playing);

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

        private void ApplySceneLighting(AtmosphereProfileSettings settings, bool playing)
        {
            if (sunLight != null && (!playing || Application.IsPlaying(sunLight)))
            {
                sunLight.transform.rotation = Quaternion.Euler(settings.sunPitchDegrees, settings.sunYawDegrees, 0f);
                sunLight.color = LinearToUnityColor(settings.sunColor);
                sunLight.intensity = Mathf.Max(0f, settings.sunIntensity);
            }

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = LinearToUnityColor(settings.ambientSkyColor);
            RenderSettings.ambientEquatorColor = LinearToUnityColor(settings.ambientEquatorColor);
            RenderSettings.ambientGroundColor = LinearToUnityColor(settings.ambientGroundColor);
            RenderSettings.ambientIntensity = Mathf.Max(0f, settings.ambientScale);
            RenderSettings.reflectionIntensity = Mathf.Clamp01(settings.ambientScale);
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
            Shader.SetGlobalColor(HorizonColorId, SrgbToShaderLinear(settings.horizonColor));
            Shader.SetGlobalColor(ZenithColorId, SrgbToShaderLinear(settings.zenithColor));
            Shader.SetGlobalColor(FogColorId, SrgbToShaderLinear(settings.fogColor));
            Shader.SetGlobalFloat(FogDistanceId, Mathf.Max(1f, settings.fogDistance));
            Shader.SetGlobalFloat(AmbientScaleId, Mathf.Max(0f, settings.ambientScale));
            Shader.SetGlobalVector(CloudParams0Id, new Vector4(settings.cloudWeight, settings.cloudCoverage,
                settings.cloudDensity, settings.cloudAltitude));
            Shader.SetGlobalVector(CloudParams1Id, new Vector4(settings.cloudScale, settings.cloudSoftness,
                settings.cloudShadowStrength, settings.cloudSilverLining));
            Shader.SetGlobalColor(CloudLightColorId,
                WithAlpha(SrgbToShaderLinear(settings.cloudLightColor), settings.cloudMultiScatter));
            Shader.SetGlobalColor(CloudShadowColorId,
                WithAlpha(SrgbToShaderLinear(settings.cloudShadowColor), settings.cloudPhaseG));
            Shader.SetGlobalVector(WetnessGlobalParamsId, activeProfile switch
            {
                BuiltInOceanProfile.GoldenCinematic => new Vector4(0f, 0.28f, 1f, 0f),
                BuiltInOceanProfile.CrystalShallows => new Vector4(0f, 0.14f, 0.85f, 0f),
                BuiltInOceanProfile.NordicStorm => new Vector4(0f, 0.55f, 1.35f, 0.85f),
                _ => Vector4.zero
            });
            ApplyVolumetricCloudGlobals(settings);
            ApplyWindOffset(settings);
            ApplyPhysicalGlobals(settings);
        }

        private static void ApplyVolumetricCloudGlobals(AtmosphereProfileSettings settings)
        {
            Shader.SetGlobalVector(VolCloudLayerParamsId, new Vector4(settings.cloudLayerBottomAltitude,
                settings.cloudLayerThickness, settings.cloudType, settings.cloudDetailErosion));
            Shader.SetGlobalVector(VolCloudCirrusParamsId, new Vector4(settings.cirrusCoverage,
                settings.cirrusDensity, settings.cirrusAltitude, settings.cirrusScale));
            Shader.SetGlobalVector(VolCloudLightParamsId,
                new Vector4(settings.cloudPowderStrength, 0.55f, settings.cloudWindShear, 0f));
            float weight = settings.cloudWeight > 0.0001f ? Mathf.Clamp01(settings.volumetricCloudWeight) : 0f;
            Shader.SetGlobalFloat(VolumetricCloudWeightId, weight);
            if (weight <= 0.0001f)
                ClearVolumetricCloudFrame();
        }

        private static void ClearVolumetricCloudFrame()
        {
            Shader.SetGlobalFloat(CloudCameraReadyId, 0f);
            Shader.SetGlobalFloat(CloudDebugModeId, 0f);
            Shader.SetGlobalVector(CloudShadowParamsId, Vector4.zero);
        }

        private void ApplyPhysicalGlobals(AtmosphereProfileSettings settings)
        {
            float weight = Mathf.Clamp01(NonNegative(settings.physicalAtmosphereWeight));
            var scatter = new Vector4(NonNegative(settings.rayleighScale), NonNegative(settings.mieScatteringScale),
                Mathf.Clamp(FiniteOr(settings.mieAnisotropy, 0.8f), 0.2f, 0.95f), NonNegative(settings.ozoneScale));
            var fog = new Vector4(NonNegative(settings.seaSaltFogDensity),
                Mathf.Max(0.005f, NonNegative(settings.seaSaltFogHeightFalloff)), NonNegative(settings.atmosphereExposure),
                NonNegative(settings.sunDiskIntensity));
            Vector4 tint = NonNegativeRgb(settings.skyTint);
            Vector4 night = NonNegativeRgb(settings.nightSkyColor);
            Vector3 direction = -(Quaternion.Euler(FiniteOr(settings.sunPitchDegrees, 0f),
                FiniteOr(settings.sunYawDegrees, 0f), 0f) * Vector3.forward);
            var sun = new Vector4(direction.x, direction.y, direction.z, 1f);
            if (!Shader.GetGlobalFloat(PhysicalWeightId).Equals(weight)
                || !Shader.GetGlobalVector(RayleighMieId).Equals(scatter)
                || !Shader.GetGlobalVector(PhysicalFogId).Equals(fog)
                || !Shader.GetGlobalVector(SkyTintId).Equals(tint)
                || !Shader.GetGlobalVector(NightColorId).Equals(night)
                || !Shader.GetGlobalVector(PhysicalSunDirectionId).Equals(sun))
                ++DirtyVersion;

            if (isActiveAndEnabled)
                ActiveController = this;
            Shader.SetGlobalFloat(PhysicalWeightId, weight);
            Shader.SetGlobalVector(RayleighMieId, scatter);
            Shader.SetGlobalVector(PhysicalFogId, fog);
            Shader.SetGlobalVector(SkyTintId, tint);
            Shader.SetGlobalVector(NightColorId, night);
            Shader.SetGlobalVector(PhysicalSunDirectionId, sun);
        }

        public void SetCloudTime(double timeSeconds)
        {
            cloudTime = double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds) ? 0d : timeSeconds;
            ApplyWindOffset(GetProfileSettings(activeProfile));
        }

        public static void ClearGlobalOverrides()
        {
            Shader.SetGlobalFloat(AtmosphereWeightId, 0f);
            Shader.SetGlobalFloat(PhysicalWeightId, 0f);
            Shader.SetGlobalFloat(SkyDebugModeId, 0f);
            Shader.SetGlobalVector(PhysicalSunDirectionId, Vector4.zero);
            Shader.SetGlobalVector(CloudParams0Id, Vector4.zero);
            Shader.SetGlobalFloat(VolumetricCloudWeightId, 0f);
            ClearVolumetricCloudFrame();
            Shader.SetGlobalVector(WetnessGlobalParamsId, Vector4.zero);
        }

        private static float FiniteOr(float value, float fallback) =>
            float.IsNaN(value) || float.IsInfinity(value) ? fallback : value;

        private static float NonNegative(float value) => Mathf.Max(0f, FiniteOr(value, 0f));

        private static Color NonNegativeRgb(Color color) =>
            new Color(NonNegative(color.r), NonNegative(color.g), NonNegative(color.b));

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

            Vector2 baseVelocity = settings.cloudWindSpeed;
            Vector2 windDirection = baseVelocity.normalized;
            if (settings.useGlobalOceanWind)
            {
                Vector4 wind = Shader.GetGlobalVector(OceanWindDirectionId);
                Vector2 oceanDirection = new Vector2(wind.x, wind.y);
                if (oceanDirection.sqrMagnitude > 0.0001f)
                {
                    windDirection = oceanDirection.normalized;
                    baseVelocity = windDirection * NonNegative(wind.z);
                }
            }

            // Give the upper layer both a speed difference and a crosswind component.
            Vector2 shearDirection = new Vector2(windDirection.x - windDirection.y,
                windDirection.y + windDirection.x) * 0.70710678f;
            Vector2 cirrusVelocity = baseVelocity + shearDirection * NonNegative(settings.cloudWindShear);
            Shader.SetGlobalVector(VolCloudWindOffsetId, new Vector4(
                (float)(baseVelocity.x * cloudTime), (float)(baseVelocity.y * cloudTime),
                (float)(cirrusVelocity.x * cloudTime), (float)(cirrusVelocity.y * cloudTime)));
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
            if (ActiveController != this)
                return;

            ActiveController = null;
            if (clearGlobalsOnDisable && (!Application.isPlaying || Application.IsPlaying(this)))
                ClearGlobalOverrides();
        }

        private void OnDestroy() => ReleaseRuntimeMaterial();
    }
}
