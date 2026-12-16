#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    public sealed class OceanLookdevProbe : MonoBehaviour
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo TaaPersistentDataField = typeof(UniversalAdditionalCameraData)
            .GetField("m_TaaPersistentData", PrivateInstance);
        private static readonly FieldInfo LastAccumulationFrame = TaaPersistentDataField?.FieldType
            .GetField("m_LastAccumUpdateFrameIndex", PrivateInstance);
        private static readonly FieldInfo LastAccumulationFrame2 = TaaPersistentDataField?.FieldType
            .GetField("m_LastAccumUpdateFrameIndex2", PrivateInstance);
        private static readonly FieldInfo JitterFrameOffset = typeof(TemporalAA.Settings)
            .GetField("jitterFrameCountOffset", PrivateInstance);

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
                            if (!atmosphere.isActiveAndEnabled)
                                continue;
                            atmosphere.SetCloudTime(targetTimeSeconds);
                            atmosphere.ApplyCurrentGlobalsOnly();
                        }
                    }
                    var controller = OceanAtmosphereController.ActiveController;
                    if (controller != null && controller.gameObject.scene == scene)
                    {
                        Camera camera = cameraOverride != null ? cameraOverride : Camera.main;
                        Vector3 sunDirection = Shader.GetGlobalVector(OceanAtmosphereController.PhysicalSunDirectionId);
                        var atmosphereFeature = OceanAtmosphereRendererFeature.ActiveInstance;
                        if (atmosphereFeature != null && controller.UsePhysicalAtmosphere)
                        {
                            atmosphereFeature.MarkDirty();
                            atmosphereFeature.RefreshLutsImmediate(sunDirection, camera != null ? camera.transform.position.y : 12f);
                        }

                        var cloudsFeature = OceanVolumetricCloudsRendererFeature.ActiveInstance;
                        if (cloudsFeature != null && controller.UseVolumetricClouds)
                        {
                            cloudsFeature.MarkEnvDirty();
                            cloudsFeature.ResetHistory();
                            cloudsFeature.RefreshCloudsImmediate(camera, sunDirection);
                        }
                    }
                }
            }

            foreach (var buoyancy in Object.FindObjectsOfType<OceanBuoyancy>())
            {
                if (buoyancy.gameObject.scene == scene && buoyancy.isActiveAndEnabled)
                    buoyancy.EvaluateAtTimeWithGpuSync(targetTimeSeconds, snapImmediately: true);
            }
            foreach (var cruiser in Object.FindObjectsOfType<OceanWakeCruiseController>())
            {
                if (cruiser.gameObject.scene == scene && cruiser.isActiveAndEnabled)
                    cruiser.EvaluateDeterministicPose(targetTimeSeconds, useGpuSync: true);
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

            var mistFeature = OceanSeaMistRendererFeature.ActiveInstance;
            mistFeature?.ResetHistory();
            Camera targetCamera = cameraOverride != null ? cameraOverride : Camera.main;
            mistFeature?.RequestDeterministicNextFrame(targetCamera);

            var dynamicWaves = OceanDynamicWaveSimulator.ActiveSimulator;
            if (dynamicWaves != null && dynamicWaves.isActiveAndEnabled && dynamicWaves.gameObject.scene == scene)
                dynamicWaves.WarmupDeterministicForProbe(targetCamera, foamWarmupSteps, fixedStepSeconds);

            var sprayFeature = OceanSprayRendererFeature.ActiveInstance;
            if (sprayFeature != null && Shader.GetGlobalFloat(OceanAtmosphereVfxController.GpuSprayWeightId) > 0f)
                sprayFeature.WarmupDeterministic(targetCamera, targetTimeSeconds, foamWarmupSteps, fixedStepSeconds);
            return ready;
        }

        /// <summary>Requests a reset of the camera history on the next URP render.</summary>
        public static bool ResetTemporalHistory(Camera camera)
        {
            OceanVolumetricCloudsRendererFeature.ActiveInstance?.ResetHistory();
            var mistFeature = OceanSeaMistRendererFeature.ActiveInstance;
            mistFeature?.ResetHistory();
            mistFeature?.RequestDeterministicNextFrame(camera);
            if (camera == null || !camera.TryGetComponent(out UniversalAdditionalCameraData cameraData))
                return false;

            cameraData.resetHistory = true;
            return true;
        }

        /// <summary>Renders multiple TAA samples within one editor frame and returns the render count.</summary>
        public static int ConvergeTemporalAA(Camera camera, int frames = 8, bool resetHistoryFirst = true)
        {
            if (camera == null || !camera.TryGetComponent(out UniversalAdditionalCameraData cameraData)
                || cameraData.antialiasing != AntialiasingMode.TemporalAntiAliasing)
                return 0;

            frames = Mathf.Clamp(frames, 1, 32);
            object persistentData = TaaPersistentDataField?.GetValue(cameraData);
            if (persistentData == null || LastAccumulationFrame == null || LastAccumulationFrame2 == null
                || JitterFrameOffset == null)
                return 0;

            if (resetHistoryFirst)
                cameraData.resetHistory = true;

            for (int i = 0; i < frames; i++)
            {
                // Even the reset render may occur after another render in the same editor frame.
                if (resetHistoryFirst || i > 0)
                {
                    int previousFrame = Time.frameCount - 1;
                    LastAccumulationFrame.SetValue(persistentData, previousFrame);
                    LastAccumulationFrame2.SetValue(persistentData, previousFrame);
                }

                if (i > 0)
                {
                    // URP 14 exposes the settings by ref, but the jitter offset is internal.
                    object settings = cameraData.taaSettings;
                    int jitterOffset = (int)JitterFrameOffset.GetValue(settings);
                    JitterFrameOffset.SetValue(settings, jitterOffset + 1);
                    cameraData.taaSettings = (TemporalAA.Settings)settings;
                }

                camera.Render();
            }

            return frames;
        }

        public void SeekTo(float seconds)
        {
            FFTOceanSurface targetSurface = surface != null ? surface : GetComponent<FFTOceanSurface>();
            SeekOceanTo(targetSurface, seconds, defaultWarmupSteps);
        }
    }
}
#endif
