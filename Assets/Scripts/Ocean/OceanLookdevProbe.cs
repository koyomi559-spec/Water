#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using UnityEngine;

namespace Water.Ocean
{
    public sealed class OceanLookdevProbe : MonoBehaviour
    {
        [SerializeField] private FFTOceanSurface surface;
        [SerializeField, Min(0)] private int defaultWarmupSteps = 60;

        /// <summary>推进海面的所有活动波段。至少一个波段成功且全部活动波段就绪时返回 true。</summary>
        public static bool SeekOceanTo(FFTOceanSurface surface, double targetTimeSeconds, int foamWarmupSteps = 60,
            float fixedStepSeconds = 1f / 60f, Camera cameraOverride = null)
        {
            if (surface == null || !surface.isActiveAndEnabled)
                return false;

            var generators = new List<InitialSpectrumGenerator>();
            var seen = new HashSet<InitialSpectrumGenerator>();
            if (surface.Bands != null)
            {
                foreach (var band in surface.Bands)
                {
                    if (band != null && band.isActiveAndEnabled && seen.Add(band))
                        generators.Add(band);
                }
            }

            foreach (var band in surface.GetComponents<InitialSpectrumGenerator>())
            {
                if (band != null && band.isActiveAndEnabled && seen.Add(band))
                    generators.Add(band);
            }

            bool ready = generators.Count > 0;
            foreach (var band in generators)
            {
                band.SimulateDeterministic(targetTimeSeconds, foamWarmupSteps, fixedStepSeconds);
                ready &= band.HasSpectrum;
            }

            surface.RefreshSurfaceNow(cameraOverride);

            var scene = surface.gameObject.scene;
            if (targetTimeSeconds >= 0d && targetTimeSeconds <= float.MaxValue)
            {
                Shader.SetGlobalFloat(FFTOceanSurface.SimulationTimeId, (float)targetTimeSeconds);
                if (scene.IsValid() && scene.isLoaded)
                {
                    foreach (GameObject root in scene.GetRootGameObjects())
                    {
                        foreach (var atmosphere in root.GetComponentsInChildren<OceanAtmosphereController>())
                        {
                            if (atmosphere.isActiveAndEnabled)
                                atmosphere.SetCloudTime(targetTimeSeconds);
                        }
                    }
                }
            }

            foreach (var buoyancy in Object.FindObjectsOfType<OceanBuoyancy>())
            {
                if (buoyancy.gameObject.scene == scene && buoyancy.isActiveAndEnabled)
                    buoyancy.EvaluateAtTime(targetTimeSeconds, snapImmediately: true);
            }
            foreach (var beacon in Object.FindObjectsOfType<OceanBuoyBeaconController>())
            {
                if (beacon.gameObject.scene == scene && beacon.isActiveAndEnabled)
                    beacon.EvaluatePulseAtTime(targetTimeSeconds);
            }
            foreach (var vfx in Object.FindObjectsOfType<OceanAtmosphereVfxController>())
            {
                if (vfx.gameObject.scene == scene && vfx.isActiveAndEnabled)
                    vfx.SimulateDeterministic(targetTimeSeconds);
            }

            return ready;
        }

        public void SeekTo(float seconds)
        {
            FFTOceanSurface targetSurface = surface != null ? surface : GetComponent<FFTOceanSurface>();
            SeekOceanTo(targetSurface, seconds, defaultWarmupSteps);
        }
    }
}
#endif
