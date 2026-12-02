using System;
using UnityEngine;

namespace Water.Ocean
{
    [ExecuteAlways]
    public sealed class OceanAtmosphereVfxController : MonoBehaviour
    {
        [SerializeField] private ParticleSystem reefBreakSpray;
        [SerializeField] private ParticleSystem crestSpindrift;
        [SerializeField] private ParticleSystem lowSeaMist;
        [SerializeField] private BuiltInOceanProfile activeProfile = BuiltInOceanProfile.GoldenCinematic;
        [SerializeField] private uint reefSeed = 501u;
        [SerializeField] private uint crestSeed = 502u;
        [SerializeField] private uint mistSeed = 503u;

        public static (float reefRate, float crestRate, float mistRate, Vector3 windVelocity, float sprayAlpha,
            float mistAlpha) GetSettingsForProfile(BuiltInOceanProfile profile) => profile switch
        {
            BuiltInOceanProfile.CrystalShallows => (2.0f, 0.7f, 0.55f, new Vector3(-1.4f, 0.10f, 0.6f), 0.08f, 0.020f),
            BuiltInOceanProfile.NordicStorm => (22f, 18f, 5.5f, new Vector3(-7.4f, 0.26f, 3.2f), 0.34f, 0.115f),
            _ => (7.5f, 4.0f, 2.2f, new Vector3(-3.4f, 0.16f, 1.5f), 0.15f, 0.042f)
        };

        private void OnEnable() => ApplyProfile(activeProfile);

        public void ApplyProfile(BuiltInOceanProfile profile)
        {
            activeProfile = profile;
            var settings = GetSettingsForProfile(profile);
            Configure(reefBreakSpray, settings.reefRate, settings.windVelocity, settings.sprayAlpha);
            Configure(crestSpindrift, settings.crestRate, settings.windVelocity, settings.sprayAlpha);
            Configure(lowSeaMist, settings.mistRate, settings.windVelocity, settings.mistAlpha);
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
