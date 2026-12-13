#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Debug = UnityEngine.Debug;

namespace Water.Ocean
{
    /// <summary>
    /// CLI-gated standalone Tier 2 GPU performance harness.
    /// Completely dormant unless launched with "-perf-output <csvPath>".
    /// Never alters visual formulas; only toggles isolated subsystems for ablation or A/B benchmarks.
    /// </summary>
    public sealed class OceanPerfBenchmarkDriver : MonoBehaviour
    {
        public static bool CandidateActive { get; private set; } = true;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private string outputPath;
        private string mode = "sweep";       // "sweep" | "ablation"
        private string target = "none";      // "aa" | "ssao" | "clouds" | "ssr" | "seamist" | "fft" | "ocean_draw" | "shadows" | "dynwave"
        private string cameraId = "CAM-04-CoastalHero";
        private string presetName = "GoldenCinematic";
        private int blocks = 3;
        private int framesPerState = 260;
        private int initialWarmup = 120;
        private int switchWarmup = 45;
        private bool reverseOrder;

        private readonly FrameTiming[] timingBuffer = new FrameTiming[1];
        private Stopwatch frameWatch;
        private StreamWriter writer;

        private ProfilerRecorder drawCallsRec;
        private ProfilerRecorder setPassRec;
        private ProfilerRecorder trianglesRec;
        private ProfilerRecorder verticesRec;
        private ProfilerRecorder batchesRec;
        private ProfilerRecorder dxgiWaitRec;
        private ProfilerRecorder presentWaitRec;

        private struct PhaseStep
        {
            public int BlockIndex;
            public string Variant; // "base" or "opt"
            public bool ApplyAblation;
        }

        private readonly List<PhaseStep> schedule = new List<PhaseStep>();
        private int scheduleIndex;
        private int phaseFrame;
        private bool inWarmup = true;
        private bool configured;

        // Cached scene targets for clean, reversible toggles
        private ScriptableRendererFeature targetFeature;
        private bool originalFeatureActive;
        private InitialSpectrumGenerator[] spectrumGenerators;
        private MeshRenderer oceanRenderer;
        private OceanDynamicWaveSimulator dynamicWaveSim;
        private Light sunLight;
        private LightShadows originalShadows;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void BootstrapFromCommandLine()
        {
            if (Application.isEditor)
                return;

            string[] args = Environment.GetCommandLineArgs();
            string outPath = GetArg(args, "-perf-output", null);
            if (string.IsNullOrWhiteSpace(outPath))
                return;

            var go = new GameObject("OceanPerfBenchmarkDriver");
            DontDestroyOnLoad(go);
            var driver = go.AddComponent<OceanPerfBenchmarkDriver>();
            driver.outputPath = outPath.Trim('"');
            driver.mode = GetArg(args, "-perf-mode", "sweep").ToLowerInvariant();
            driver.target = GetArg(args, "-perf-target", "none").ToLowerInvariant();
            driver.cameraId = GetArg(args, "-perf-camera", "CAM-04-CoastalHero");
            driver.presetName = GetArg(args, "-perf-preset", "GoldenCinematic");
            driver.blocks = ParseInt(GetArg(args, "-perf-blocks", "3"), 3);
            driver.framesPerState = ParseInt(GetArg(args, "-perf-frames", "260"), 260);
            driver.initialWarmup = ParseInt(GetArg(args, "-perf-warmup", "120"), 120);
            driver.switchWarmup = ParseInt(GetArg(args, "-perf-switch-warmup", "45"), 45);
            driver.reverseOrder = HasFlag(args, "-perf-reverse");
        }

        private void Start()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;

            ConfigureSceneAndCamera();
            ResolveTargets();
            BuildSchedule();
            OpenRecorders();
            OpenOutputFiles();

            frameWatch = Stopwatch.StartNew();
            inWarmup = true;
            phaseFrame = 0;
            scheduleIndex = 0;
            if (schedule.Count > 0)
                ApplyState(schedule[0].ApplyAblation);
            configured = true;
        }

        private void ConfigureSceneAndCamera()
        {
            var atmo = FindObjectOfType<OceanAtmosphereController>();
            BuiltInOceanProfile profile = BuiltInOceanProfile.GoldenCinematic;
            if (string.Equals(presetName, "CrystalShallows", StringComparison.OrdinalIgnoreCase))
                profile = BuiltInOceanProfile.CrystalShallows;
            else if (string.Equals(presetName, "NordicStorm", StringComparison.OrdinalIgnoreCase))
                profile = BuiltInOceanProfile.NordicStorm;
            if (atmo != null)
                atmo.ApplyProfile(profile);

            var cam = Camera.main;
            if (cam != null)
            {
                switch (cameraId)
                {
                    case "CAM-01-CloseBuoy":
                        cam.transform.position = new Vector3(4.2f, 2.7f, 1.1f);
                        cam.transform.eulerAngles = new Vector3(8.5f, 14.5f, 0f);
                        cam.fieldOfView = 49f;
                        break;
                    case "CAM-02-MidSunPath":
                        cam.transform.position = new Vector3(18.5f, 6.2f, -13.5f);
                        cam.transform.eulerAngles = new Vector3(9.5f, 351.0f, 0f);
                        cam.fieldOfView = 46f;
                        break;
                    case "CAM-03-HorizonLOD":
                        cam.transform.position = new Vector3(-15.0f, 13.0f, -34.0f);
                        cam.transform.eulerAngles = new Vector3(6.2f, 356.5f, 0f);
                        cam.fieldOfView = 52f;
                        break;
                    case "CAM-05-CrystalCove":
                        cam.transform.position = new Vector3(54.8f, 2.9f, -20.4f);
                        cam.transform.eulerAngles = new Vector3(10.0f, 322.5f, 0f);
                        cam.fieldOfView = 48f;
                        break;
                    case "CAM-06-ShallowBeach":
                        cam.transform.position = new Vector3(56.3f, 1.75f, -21.5f);
                        cam.transform.eulerAngles = new Vector3(7.0f, 321.0f, 0f);
                        cam.fieldOfView = 49f;
                        break;
                    default: // CAM-04-CoastalHero
                        cam.transform.position = new Vector3(53.2f, 5.2f, -23.8f);
                        cam.transform.eulerAngles = new Vector3(14.2f, 336.0f, 0f);
                        cam.fieldOfView = 54f;
                        break;
                }
            }
        }

        private void ResolveTargets()
        {
            var surface = FindObjectOfType<FFTOceanSurface>();
            if (surface != null)
            {
                spectrumGenerators = surface.GetComponents<InitialSpectrumGenerator>();
                oceanRenderer = surface.GetComponent<MeshRenderer>();
            }
            dynamicWaveSim = FindObjectOfType<OceanDynamicWaveSimulator>();
            sunLight = RenderSettings.sun;
            if (sunLight == null)
            {
                foreach (var l in FindObjectsOfType<Light>())
                {
                    if (l.type == LightType.Directional && l.isActiveAndEnabled)
                    {
                        sunLight = l;
                        break;
                    }
                }
            }
            if (sunLight != null)
                originalShadows = sunLight.shadows;

            string featureName = target switch
            {
                "ssao" => "SSAO",
                "ssao_half" => "SSAO",
                "clouds" => "OceanVolumetricClouds",
                "ssr" => "OceanSSR",
                "seamist" => "OceanSeaMist",
                "atmo" => "OceanAtmosphere",
                "motion" => "OceanMotionVectors",
                _ => null
            };
            if (!string.IsNullOrEmpty(featureName))
            {
                targetFeature = FindRendererFeature(featureName);
                if (targetFeature != null)
                    originalFeatureActive = targetFeature.isActive;
                else
                    Debug.LogWarning($"[OceanPerfBenchmark] RendererFeature '{featureName}' not found.");
            }
        }

        private static ScriptableRendererFeature FindRendererFeature(string name)
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null)
                return null;
            var field = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
                return null;
            var list = field.GetValue(urp) as ScriptableRendererData[];
            if (list == null)
                return null;
            foreach (var data in list)
            {
                if (data == null || data.rendererFeatures == null)
                    continue;
                foreach (var feature in data.rendererFeatures)
                {
                    if (feature != null && string.Equals(feature.name, name, StringComparison.OrdinalIgnoreCase))
                        return feature;
                }
            }
            return null;
        }

        private void BuildSchedule()
        {
            schedule.Clear();
            if (mode == "ablation")
            {
                for (int b = 1; b <= blocks; b++)
                {
                    if (!reverseOrder)
                    {
                        schedule.Add(new PhaseStep { BlockIndex = b, Variant = "base", ApplyAblation = false });
                        schedule.Add(new PhaseStep { BlockIndex = b, Variant = "opt", ApplyAblation = true });
                    }
                    else
                    {
                        schedule.Add(new PhaseStep { BlockIndex = b, Variant = "opt", ApplyAblation = true });
                        schedule.Add(new PhaseStep { BlockIndex = b, Variant = "base", ApplyAblation = false });
                    }
                }
            }
            else
            {
                for (int b = 1; b <= blocks; b++)
                    schedule.Add(new PhaseStep { BlockIndex = b, Variant = "base", ApplyAblation = false });
            }
        }

        private void ApplyState(bool ablated)
        {
            switch (target)
            {
                case "aa":
                case "none":
                    CandidateActive = true;
                    break;
                case "candidate":
                    CandidateActive = ablated;
                    break;
                case "ssao_half":
                    if (targetFeature != null)
                    {
                        var settingsField = targetFeature.GetType().GetField("m_Settings",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (settingsField != null)
                        {
                            object settingsObj = settingsField.GetValue(targetFeature);
                            if (settingsObj != null)
                            {
                                var dsField = settingsObj.GetType().GetField("Downsample",
                                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                var srcField = settingsObj.GetType().GetField("Source",
                                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                if (dsField != null)
                                    dsField.SetValue(settingsObj, ablated);
                                if (srcField != null)
                                    srcField.SetValue(settingsObj, Enum.ToObject(srcField.FieldType, ablated ? 0 : 1));
                                targetFeature.Create();
                            }
                        }
                    }
                    break;
                case "ssao":
                case "clouds":
                case "ssr":
                case "seamist":
                case "atmo":
                case "motion":
                    if (targetFeature != null)
                        targetFeature.SetActive(ablated ? false : originalFeatureActive);
                    break;
                case "fft":
                    if (spectrumGenerators != null)
                    {
                        foreach (var g in spectrumGenerators)
                        {
                            if (g != null)
                                g.PauseAutomaticSimulation = ablated;
                        }
                    }
                    break;
                case "ocean_draw":
                    if (oceanRenderer != null)
                        oceanRenderer.enabled = !ablated;
                    break;
                case "shadows":
                    if (sunLight != null)
                        sunLight.shadows = ablated ? LightShadows.None : originalShadows;
                    break;
                case "dynwave":
                    if (dynamicWaveSim != null)
                        dynamicWaveSim.enabled = !ablated;
                    break;
            }
        }

        private void OpenRecorders()
        {
            drawCallsRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            setPassRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            trianglesRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            verticesRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
            batchesRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            dxgiWaitRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "DXGI.WaitOnSwapChain");
            presentWaitRec = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Gfx.WaitForPresentOnGfxThread");
        }

        private void OpenOutputFiles()
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var cfg = new StringBuilder();
            cfg.AppendLine($"unity={Application.unityVersion}");
            cfg.AppendLine($"gpu={SystemInfo.graphicsDeviceName}");
            cfg.AppendLine($"api={SystemInfo.graphicsDeviceType}");
            cfg.AppendLine($"vram_mb={SystemInfo.graphicsMemorySize}");
            cfg.AppendLine($"resolution={Screen.width}x{Screen.height}");
            cfg.AppendLine($"fullscreen={Screen.fullScreenMode}");
            cfg.AppendLine($"vsync={QualitySettings.vSyncCount}");
            cfg.AppendLine($"target_fps={Application.targetFrameRate}");
            cfg.AppendLine($"mode={mode}");
            cfg.AppendLine($"target={target}");
            cfg.AppendLine($"camera={cameraId}");
            cfg.AppendLine($"preset={presetName}");
            cfg.AppendLine($"blocks={blocks}");
            cfg.AppendLine($"frames_per_state={framesPerState}");
            cfg.AppendLine($"reverse={reverseOrder}");
            cfg.AppendLine($"feature_found={(targetFeature != null ? targetFeature.name : "none")}");
            File.WriteAllText(outputPath + ".config.txt", cfg.ToString(), new UTF8Encoding(false));

            writer = new StreamWriter(outputPath, false, new UTF8Encoding(false));
            writer.WriteLine(
                "block,variant,frame_idx,status,gpu_frame_ms,frame_ms,cpu_frame_ms,cpu_main_ms,cpu_render_ms,present_wait_ms,dxgi_ms,draw_calls,setpass_calls,batches,triangles,vertices");
        }

        private void LateUpdate()
        {
            if (!configured || scheduleIndex >= schedule.Count)
                return;

            double frameMs = frameWatch.Elapsed.TotalMilliseconds;
            frameWatch.Restart();

            FrameTimingManager.CaptureFrameTimings();
            uint got = FrameTimingManager.GetLatestTimings(1, timingBuffer);

            PhaseStep step = schedule[scheduleIndex];
            int neededWarmup = (scheduleIndex == 0) ? initialWarmup : switchWarmup;

            if (inWarmup)
            {
                phaseFrame++;
                if (phaseFrame >= neededWarmup)
                {
                    inWarmup = false;
                    phaseFrame = 0;
                }
                return;
            }

            double gpuMs = got > 0 ? timingBuffer[0].gpuFrameTime : 0.0;
            double cpuMs = got > 0 ? timingBuffer[0].cpuFrameTime : 0.0;
            double cpuMainMs = got > 0 ? timingBuffer[0].cpuMainThreadFrameTime : 0.0;
            double cpuRenderMs = got > 0 ? timingBuffer[0].cpuRenderThreadFrameTime : 0.0;
            double presentWaitMs = got > 0 ? timingBuffer[0].cpuMainThreadPresentWaitTime : 0.0;
            double dxgiMs = dxgiWaitRec.Valid && dxgiWaitRec.LastValue > 0
                ? dxgiWaitRec.LastValue * 1e-6
                : (presentWaitRec.Valid && presentWaitRec.LastValue > 0
                    ? presentWaitRec.LastValue * 1e-6
                    : presentWaitMs);
            int status = (got > 0 && gpuMs > 0.01 && gpuMs < 250.0) ? 1 : 0;

            long drawCalls = drawCallsRec.Valid ? drawCallsRec.LastValue : -1;
            long setPass = setPassRec.Valid ? setPassRec.LastValue : -1;
            long batches = batchesRec.Valid ? batchesRec.LastValue : -1;
            long triangles = trianglesRec.Valid ? trianglesRec.LastValue : -1;
            long vertices = verticesRec.Valid ? verticesRec.LastValue : -1;

            writer.WriteLine(string.Format(Inv,
                "{0},{1},{2},{3},{4:F6},{5:F6},{6:F6},{7:F6},{8:F6},{9:F6},{10:F6},{11},{12},{13},{14},{15}",
                step.BlockIndex, step.Variant, phaseFrame, status,
                gpuMs, frameMs, cpuMs, cpuMainMs, cpuRenderMs, presentWaitMs, dxgiMs,
                drawCalls, setPass, batches, triangles, vertices));

            phaseFrame++;
            if (phaseFrame >= framesPerState)
            {
                scheduleIndex++;
                if (scheduleIndex >= schedule.Count)
                {
                    FinishAndQuit();
                }
                else
                {
                    ApplyState(schedule[scheduleIndex].ApplyAblation);
                    inWarmup = true;
                    phaseFrame = 0;
                }
            }
        }

        private void FinishAndQuit()
        {
            ApplyState(false);
            CandidateActive = true;
            writer?.Flush();
            writer?.Dispose();
            writer = null;
            CloseRecorders();
            Debug.Log($"[OceanPerfBenchmark] PERF_CAPTURE_DONE output={outputPath}");
            Application.Quit(0);
        }

        private void OnDestroy()
        {
            writer?.Flush();
            writer?.Dispose();
            writer = null;
            CloseRecorders();
        }

        private void CloseRecorders()
        {
            if (drawCallsRec.Valid) drawCallsRec.Dispose();
            if (setPassRec.Valid) setPassRec.Dispose();
            if (trianglesRec.Valid) trianglesRec.Dispose();
            if (verticesRec.Valid) verticesRec.Dispose();
            if (batchesRec.Valid) batchesRec.Dispose();
            if (dxgiWaitRec.Valid) dxgiWaitRec.Dispose();
            if (presentWaitRec.Valid) presentWaitRec.Dispose();
        }

        private static string GetArg(string[] args, string key, string fallback)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            }
            return fallback;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static int ParseInt(string text, int fallback) =>
            int.TryParse(text, NumberStyles.Integer, Inv, out int v) && v > 0 ? v : fallback;
    }
}
#endif
