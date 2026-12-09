using System;
using UnityEngine;

namespace Water.Ocean
{
    public enum BuiltInOceanProfile
    {
        GoldenCinematic,
        CrystalShallows,
        NordicStorm
    }

    [CreateAssetMenu(fileName = "OceanSpectrumPreset", menuName = "Water/Ocean Spectrum Preset")]
    public sealed class OceanSpectrumPreset : ScriptableObject
    {
        [Serializable]
        public struct BandSettings
        {
            [Min(1f)] public float lengthScale;
            public Vector2 waveSharpness;
            [Range(0f, 1f)] public float foamBias;
            [Range(0.01f, 4f)] public float foamPower;
            [Range(0f, 1f)] public float foamAdd;
            [Range(0f, 1f)] public float foamDecayRate;

            private static BandSettings CreateDefault(float lengthScale, float sharpness, float foamBias, float foamAdd)
            {
                return new BandSettings
                {
                    lengthScale = lengthScale,
                    waveSharpness = new Vector2(sharpness, sharpness),
                    foamBias = foamBias,
                    foamPower = 2f,
                    foamAdd = foamAdd,
                    foamDecayRate = 0.05f
                };
            }

            internal static BandSettings[] CreateDefaults() => new[]
            {
                CreateDefault(256f, 1.12f, 0.54f, 0.19f),
                CreateDefault(91f, 1.05f, 0.56f, 0.14f),
                CreateDefault(23f, 0.8f, 0.58f, 0.065f),
                CreateDefault(5.3f, 0.63f, 0.58f, 0.038f)
            };
        }

        public Vector4 bandWeights = Vector4.one;
        public bool useWindSpectrum = true;
        public InitialSpectrumGenerator.WindSpectrum primaryWind = new InitialSpectrumGenerator.WindSpectrum
        {
            scale = 1f,
            windSpeed = 15f,
            fetch = 92000f,
            directionDegrees = -108f,
            spreadBlend = 1f,
            swell = 0.52f,
            gamma = 3.3f,
            shortWavesFade = 0.2f
        };
        public InitialSpectrumGenerator.WindSpectrum secondaryWind = new InitialSpectrumGenerator.WindSpectrum
        {
            scale = 0.28f,
            windSpeed = 11f,
            fetch = 150000f,
            directionDegrees = -24f,
            spreadBlend = 1f,
            swell = 0.44f,
            gamma = 2.3f,
            shortWavesFade = 0.25f
        };
        [Range(0f, 0.4f)] public float bandBlend = 0.16f;
        [SerializeField] private BandSettings[] bands = BandSettings.CreateDefaults();

        private const int BandCount = 4;
        private const float DefaultFoamOpacity = 0.78f;
        private const float DefaultNormalStrength = 1.35f;
        private const float DefaultRainRippleStrength = 0f;
        private const float DefaultFogDistance = 360f;
        private const float DefaultCapillaryNormalStrength = 0.22f;
        private const float DefaultTroughAOStrength = 0.38f;
        private const float DefaultRefractionDepthScale = 4.5f;
        private const float DefaultRefractionSunAbsorption = 0.85f;
        private const float DefaultCausticsStrength = 1.15f;
        private const float DefaultCausticsDepthFade = 4.8f;
        private static readonly Color DefaultRefractionAbsorption = new Color(0.42f, 0.16f, 0.08f, 1f);
        private static readonly Color DefaultShallowScatterColor = new Color(0.09f, 0.58f, 0.56f, 1f);

        [Range(0f, 2f)] public float foamOpacity = DefaultFoamOpacity;
        [Range(0f, 3f)] public float normalStrength = DefaultNormalStrength;
        [Range(0f, 1f)] public float rainRippleStrength = DefaultRainRippleStrength;
        [Min(1f)] public float fogDistance = DefaultFogDistance;
        [Range(0f, 1f)] public float capillaryNormalStrength = DefaultCapillaryNormalStrength;
        [Range(0f, 0.85f)] public float troughAOStrength = DefaultTroughAOStrength;
        [Range(0.2f, 20f)] public float refractionDepthScale = DefaultRefractionDepthScale;
        public Color refractionAbsorption = DefaultRefractionAbsorption;
        public Color shallowScatterColor = DefaultShallowScatterColor;
        [Range(0f, 1f)] public float refractionSunAbsorption = DefaultRefractionSunAbsorption;
        [Range(0f, 3f)] public float causticsStrength = DefaultCausticsStrength;
        [Range(0.5f, 16f)] public float causticsDepthFade = DefaultCausticsDepthFade;

        private static readonly int FoamOpacityId = Shader.PropertyToID("_FoamOpacity");
        private static readonly int NormalStrengthId = Shader.PropertyToID("_NormalStrength");
        private static readonly int RainRippleStrengthId = Shader.PropertyToID("_RainRippleStrength");
        private static readonly int FogDistanceId = Shader.PropertyToID("_FogDistance");
        private static readonly int CapillaryNormalStrengthId = Shader.PropertyToID("_CapillaryNormalStrength");
        private static readonly int TroughAOStrengthId = Shader.PropertyToID("_TroughAOStrength");
        private static readonly int RefractionDepthScaleId = Shader.PropertyToID("_RefractionDepthScale");
        private static readonly int RefractionAbsorptionId = Shader.PropertyToID("_RefractionAbsorption");
        private static readonly int ShallowScatterColorId = Shader.PropertyToID("_ShallowScatterColor");
        private static readonly int RefractionSunAbsorptionId = Shader.PropertyToID("_RefractionSunAbsorption");
        private static readonly int CausticsStrengthId = Shader.PropertyToID("_CausticsStrength");
        private static readonly int CausticsDepthFadeId = Shader.PropertyToID("_CausticsDepthFade");

        public readonly struct RuntimeBlendState
        {
            public Vector4 BandWeights { get; }
            public float FoamOpacity { get; }
            public float NormalStrength { get; }
            public float RainRippleStrength { get; }
            public float FogDistance { get; }
            public float CapillaryNormalStrength { get; }
            public float TroughAOStrength { get; }
            public float RefractionDepthScale { get; }
            public Color RefractionAbsorption { get; }
            public Color ShallowScatterColor { get; }
            public float RefractionSunAbsorption { get; }
            public float CausticsStrength { get; }
            public float CausticsDepthFade { get; }

            internal RuntimeBlendState(Vector4 weights, float foam, float normal, float rain, float fog)
                : this(weights, foam, normal, rain, fog, DefaultCapillaryNormalStrength, DefaultTroughAOStrength)
            {
            }

            internal RuntimeBlendState(Vector4 weights, float foam, float normal, float rain, float fog,
                float capillary, float troughAO)
                : this(weights, foam, normal, rain, fog, capillary, troughAO, DefaultRefractionDepthScale,
                    DefaultRefractionAbsorption, DefaultShallowScatterColor, DefaultRefractionSunAbsorption)
            {
            }

            internal RuntimeBlendState(Vector4 weights, float foam, float normal, float rain, float fog,
                float capillary, float troughAO, float depthScale, Color absorption, Color scatterColor, float sunAbsorption)
                : this(weights, foam, normal, rain, fog, capillary, troughAO, depthScale, absorption, scatterColor,
                    sunAbsorption, DefaultCausticsStrength, DefaultCausticsDepthFade)
            {
            }

            internal RuntimeBlendState(Vector4 weights, float foam, float normal, float rain, float fog,
                float capillary, float troughAO, float depthScale, Color absorption, Color scatterColor,
                float sunAbsorption, float causticsStrength, float causticsDepthFade)
            {
                BandWeights = Vector4.Max(weights, Vector4.zero);
                FoamOpacity = foam;
                NormalStrength = normal;
                RainRippleStrength = rain;
                FogDistance = fog;
                CapillaryNormalStrength = capillary;
                TroughAOStrength = troughAO;
                RefractionDepthScale = Mathf.Max(0.2f, depthScale);
                RefractionAbsorption = absorption;
                ShallowScatterColor = scatterColor;
                RefractionSunAbsorption = Mathf.Clamp01(sunAbsorption);
                CausticsStrength = Mathf.Max(0f, causticsStrength);
                CausticsDepthFade = Mathf.Max(0.5f, causticsDepthFade);
            }
        }

        private void OnValidate() => EnsureBandSettings();

        private void EnsureBandSettings()
        {
            if (bands != null && bands.Length == BandCount)
                return;

            BandSettings[] defaults = BandSettings.CreateDefaults();
            if (bands != null)
                Array.Copy(bands, defaults, Mathf.Min(bands.Length, defaults.Length));
            bands = defaults;
        }

        public static void ApplyBuiltInProfile(OceanSpectrumPreset preset, BuiltInOceanProfile profile)
        {
            if (preset == null)
                return;

            switch (profile)
            {
                case BuiltInOceanProfile.GoldenCinematic:
                    preset.primaryWind.windSpeed = 13.5f;
                    preset.primaryWind.fetch = 160000f;
                    preset.primaryWind.swell = 0.72f;
                    preset.bandWeights = new Vector4(1.10f, 0.92f, 0.72f, 0.58f);
                    preset.foamOpacity = 0.48f;
                    preset.ApplyBandFoam(new Vector4(0.56f, 0.58f, 0.60f, 0.60f),
                        new Vector4(0.14f, 0.10f, 0.05f, 0.03f), 0.06f);
                    preset.normalStrength = 1.28f;
                    preset.capillaryNormalStrength = 0.24f;
                    preset.troughAOStrength = 0.42f;
                    preset.rainRippleStrength = 0f;
                    preset.fogDistance = 420f;
                    preset.refractionDepthScale = 3.6f;
                    preset.refractionAbsorption = new Color(0.54f, 0.24f, 0.14f, 1f);
                    preset.shallowScatterColor = new Color(0.06f, 0.36f, 0.40f, 1f);
                    preset.refractionSunAbsorption = 0.88f;
                    preset.causticsStrength = 0.90f;
                    preset.causticsDepthFade = 3.8f;
                    break;
                case BuiltInOceanProfile.CrystalShallows:
                    preset.primaryWind.windSpeed = 7.5f;
                    preset.primaryWind.fetch = 45000f;
                    preset.primaryWind.swell = 0.55f;
                    preset.bandWeights = new Vector4(0.65f, 0.70f, 0.68f, 0.62f);
                    preset.foamOpacity = 0.28f;
                    preset.ApplyBandFoam(new Vector4(0.48f, 0.50f, 0.52f, 0.54f),
                        new Vector4(0.08f, 0.06f, 0.03f, 0.02f), 0.075f);
                    preset.normalStrength = 1.05f;
                    preset.capillaryNormalStrength = 0.28f;
                    preset.troughAOStrength = 0.22f;
                    preset.rainRippleStrength = 0f;
                    preset.fogDistance = 520f;
                    preset.refractionDepthScale = 5.2f;
                    preset.refractionAbsorption = new Color(0.62f, 0.16f, 0.055f, 1f);
                    preset.shallowScatterColor = new Color(0.08f, 0.62f, 0.60f, 1f);
                    preset.refractionSunAbsorption = 0.85f;
                    preset.causticsStrength = 1.35f;
                    preset.causticsDepthFade = 5.2f;
                    break;
                case BuiltInOceanProfile.NordicStorm:
                    preset.primaryWind.windSpeed = 18.0f;
                    preset.primaryWind.fetch = 140000f;
                    preset.primaryWind.swell = 0.36f;
                    preset.bandWeights = new Vector4(1.06f, 0.98f, 0.90f, 0.84f);
                    preset.foamOpacity = 0.44f;
                    preset.ApplyBandFoam(new Vector4(0.42f, 0.46f, 0.52f, 0.54f),
                        new Vector4(0.08f, 0.065f, 0.04f, 0.025f), 0.09f);
                    preset.normalStrength = 1.42f;
                    preset.capillaryNormalStrength = 0.20f;
                    preset.troughAOStrength = 0.58f;
                    preset.rainRippleStrength = 0.55f;
                    preset.fogDistance = 240f;
                    preset.refractionDepthScale = 2.0f;
                    preset.refractionAbsorption = new Color(0.68f, 0.46f, 0.38f, 1f);
                    preset.shallowScatterColor = new Color(0.07f, 0.20f, 0.22f, 1f);
                    preset.refractionSunAbsorption = 0.95f;
                    preset.causticsStrength = 0.22f;
                    preset.causticsDepthFade = 2.0f;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown ocean profile.");
            }
        }

        private void ApplyBandFoam(Vector4 bias, Vector4 addition, float decayRate)
        {
            EnsureBandSettings();
            for (int i = 0; i < bands.Length; i++)
            {
                bands[i].foamBias = bias[i];
                bands[i].foamAdd = addition[i];
                bands[i].foamDecayRate = decayRate;
            }
        }

        /// <summary>Uses the available endpoint when one preset is missing, or the preset defaults when both are missing.</summary>
        public static RuntimeBlendState EvaluateBlend(OceanSpectrumPreset from, OceanSpectrumPreset to, float t)
        {
            if (from == null && to == null)
                return new RuntimeBlendState(Vector4.one, DefaultFoamOpacity, DefaultNormalStrength,
                    DefaultRainRippleStrength, DefaultFogDistance);
            if (from == null)
                return to.GetRuntimeState();
            if (to == null)
                return from.GetRuntimeState();

            t = Mathf.Clamp01(t);
            return new RuntimeBlendState(
                Vector4.LerpUnclamped(from.bandWeights, to.bandWeights, t),
                Mathf.LerpUnclamped(from.foamOpacity, to.foamOpacity, t),
                Mathf.LerpUnclamped(from.normalStrength, to.normalStrength, t),
                Mathf.LerpUnclamped(from.rainRippleStrength, to.rainRippleStrength, t),
                Mathf.LerpUnclamped(from.fogDistance, to.fogDistance, t),
                Mathf.LerpUnclamped(from.capillaryNormalStrength, to.capillaryNormalStrength, t),
                Mathf.LerpUnclamped(from.troughAOStrength, to.troughAOStrength, t),
                Mathf.LerpUnclamped(from.refractionDepthScale, to.refractionDepthScale, t),
                Color.LerpUnclamped(from.refractionAbsorption, to.refractionAbsorption, t),
                Color.LerpUnclamped(from.shallowScatterColor, to.shallowScatterColor, t),
                Mathf.LerpUnclamped(from.refractionSunAbsorption, to.refractionSunAbsorption, t),
                Mathf.LerpUnclamped(from.causticsStrength, to.causticsStrength, t),
                Mathf.LerpUnclamped(from.causticsDepthFade, to.causticsDepthFade, t));
        }

        /// <summary>Updates live weights and optional material values without regenerating any spectrum.</summary>
        public static void ApplyRuntimeBlend(FFTOceanSurface surface, OceanSpectrumPreset from, OceanSpectrumPreset to,
            float t, Material oceanMaterial = null)
        {
            if (surface == null)
                return;

            ApplyRuntimeState(surface, EvaluateBlend(from, to, t), oceanMaterial);
        }

        /// <summary>Applies this preset. Opt into rebuilding the band spectra during initialization or in Edit Mode.</summary>
        public void ApplyToSurface(FFTOceanSurface surface, Material oceanMaterial = null, bool applyBandGenerators = false)
        {
            if (surface == null)
                return;

            if (applyBandGenerators)
                ApplyBandGenerators(surface);

            ApplyRuntimeState(surface, GetRuntimeState(), oceanMaterial);
        }

        private RuntimeBlendState GetRuntimeState() =>
            new RuntimeBlendState(bandWeights, foamOpacity, normalStrength, rainRippleStrength, fogDistance,
                capillaryNormalStrength, troughAOStrength, refractionDepthScale, refractionAbsorption,
                shallowScatterColor, refractionSunAbsorption, causticsStrength, causticsDepthFade);

        private static void ApplyRuntimeState(FFTOceanSurface surface, RuntimeBlendState state, Material oceanMaterial)
        {
            surface.BandWeights = state.BandWeights;
            if (oceanMaterial != null)
            {
                oceanMaterial.SetFloat(FoamOpacityId, state.FoamOpacity);
                oceanMaterial.SetFloat(NormalStrengthId, state.NormalStrength);
                oceanMaterial.SetFloat(RainRippleStrengthId, state.RainRippleStrength);
                oceanMaterial.SetFloat(FogDistanceId, state.FogDistance);
                if (oceanMaterial.HasProperty(CapillaryNormalStrengthId))
                    oceanMaterial.SetFloat(CapillaryNormalStrengthId, state.CapillaryNormalStrength);
                if (oceanMaterial.HasProperty(TroughAOStrengthId))
                    oceanMaterial.SetFloat(TroughAOStrengthId, state.TroughAOStrength);
                if (oceanMaterial.HasProperty(RefractionDepthScaleId))
                    oceanMaterial.SetFloat(RefractionDepthScaleId, state.RefractionDepthScale);
                if (oceanMaterial.HasProperty(RefractionAbsorptionId))
                    oceanMaterial.SetColor(RefractionAbsorptionId, state.RefractionAbsorption);
                if (oceanMaterial.HasProperty(ShallowScatterColorId))
                    oceanMaterial.SetColor(ShallowScatterColorId, state.ShallowScatterColor);
                if (oceanMaterial.HasProperty(RefractionSunAbsorptionId))
                    oceanMaterial.SetFloat(RefractionSunAbsorptionId, state.RefractionSunAbsorption);
                if (oceanMaterial.HasProperty(CausticsStrengthId))
                    oceanMaterial.SetFloat(CausticsStrengthId, state.CausticsStrength);
                if (oceanMaterial.HasProperty(CausticsDepthFadeId))
                    oceanMaterial.SetFloat(CausticsDepthFadeId, state.CausticsDepthFade);
            }
            surface.RefreshSurfaceNow();
        }

        private void ApplyBandGenerators(FFTOceanSurface surface)
        {
            var generators = surface.Bands;
            if (generators == null || bands == null)
                return;

            int count = Mathf.Min(BandCount, Mathf.Min(bands.Length, generators.Count));
            for (int i = 0; i < count; i++)
            {
                InitialSpectrumGenerator generator = generators[i];
                if (generator == null)
                    continue;

                BandSettings settings = bands[i];
                generator.lengthScale = settings.lengthScale;
                generator.waveSharpness = settings.waveSharpness;
                generator.foamBias = settings.foamBias;
                generator.foamPower = settings.foamPower;
                generator.foamAdd = settings.foamAdd;
                generator.foamDecayRate = settings.foamDecayRate;
                generator.useWindSpectrum = useWindSpectrum;
                generator.primaryWind = primaryWind;
                generator.secondaryWind = secondaryWind;
                generator.bandBlend = bandBlend;

                // Inactive bands rebuild on enable. Unconfigured bands retain the settings for later setup.
                if (generator.isActiveAndEnabled && generator.spectrumShader != null)
                    generator.Generate();
            }
        }
    }
}
