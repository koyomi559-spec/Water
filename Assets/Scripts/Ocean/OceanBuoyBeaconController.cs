using System;
using UnityEngine;

namespace Water.Ocean
{
    [ExecuteAlways]
    public sealed class OceanBuoyBeaconController : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        [SerializeField] private Renderer beaconRenderer;
        [SerializeField] private Light beaconLight;
        [SerializeField] private Color emissionColor = new Color(1.0f, 0.56f, 0.14f, 1f);
        [SerializeField] private float goldenEmissionIntensity = 2.8f;
        [SerializeField] private float crystalEmissionIntensity = 0.75f;
        [SerializeField] private float stormEmissionIntensity = 5.4f;
        [SerializeField] private float goldenLightIntensity = 2.2f;
        [SerializeField] private float crystalLightIntensity = 0.4f;
        [SerializeField] private float stormLightIntensity = 4.6f;
        [SerializeField] private float pulseFrequencyHz = 0.45f;
        [SerializeField, Range(0f, 0.5f)] private float pulseAmplitude = 0.16f;

        private MaterialPropertyBlock properties;
        private BuiltInOceanProfile activeProfile = BuiltInOceanProfile.GoldenCinematic;
        private double lastPulseTime;

        private void Update()
        {
            if (Application.IsPlaying(this))
                EvaluatePulseAtTime(Time.timeAsDouble);
        }

        public void ApplyProfile(BuiltInOceanProfile profile)
        {
            activeProfile = profile;
            EvaluatePulseAtTime(lastPulseTime);
        }

        public void EvaluatePulseAtTime(double timeSeconds)
        {
            lastPulseTime = double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds) ? 0.0 : timeSeconds;
            double cycles = pulseFrequencyHz > 0f ? (lastPulseTime % (1.0 / pulseFrequencyHz)) * pulseFrequencyHz : 0.0;
            float pulse = 1f + pulseAmplitude * (float)Math.Sin(2.0 * Math.PI * cycles);
            if (beaconRenderer != null)
            {
                properties ??= new MaterialPropertyBlock();
                beaconRenderer.GetPropertyBlock(properties);
                Color linearBase = OceanAtmosphereController.SrgbToShaderLinear(emissionColor);
                float scale = GetEmissionIntensityForProfile(activeProfile) * pulse;
                Vector4 emission = new Vector4(linearBase.r * scale, linearBase.g * scale, linearBase.b * scale, emissionColor.a);
                properties.SetVector(EmissionColorId, emission);
                beaconRenderer.SetPropertyBlock(properties);
            }

            if (beaconLight != null)
            {
                beaconLight.color = emissionColor;
                float intensity = activeProfile switch
                {
                    BuiltInOceanProfile.CrystalShallows => crystalLightIntensity,
                    BuiltInOceanProfile.NordicStorm => stormLightIntensity,
                    _ => goldenLightIntensity
                };
                beaconLight.intensity = intensity * pulse;
            }
        }

        public float GetEmissionIntensityForProfile(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.CrystalShallows => crystalEmissionIntensity,
            BuiltInOceanProfile.NordicStorm => stormEmissionIntensity,
            _ => goldenEmissionIntensity
        };
    }
}
