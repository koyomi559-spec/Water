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
    /// Class shell stays compiled in Release builds to avoid Missing Script warnings if serialized.
    /// </summary>
    public sealed class OceanPerfBenchmarkDriver : MonoBehaviour
    {
        public static bool CandidateActive { get; private set; } = true;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal const byte VariantBase = 0;
        internal const byte VariantOpt = 1;

        internal readonly struct SampleRow
        {
            public readonly int BlockIndex;
            public readonly byte VariantCode;
            public readonly int FrameIndex;
            public readonly byte Status;
            public readonly double GpuMs;
            public readonly double FrameMs;
            public readonly double CpuMs;
            public readonly double CpuMainMs;
            public readonly double CpuRenderMs;
            public readonly double CpuPresentWaitMs;
            public readonly double DxgiWaitMs;
            public readonly double GfxPresentWaitMs;
            public readonly long DrawCalls;
            public readonly long SetPassCalls;
            public readonly long Batches;
            public readonly long Triangles;
            public readonly long Vertices;

            public SampleRow(int blockIndex, byte variantCode, int frameIndex, byte status,
                double gpuMs, double frameMs, double cpuMs, double cpuMainMs, double cpuRenderMs,
                double cpuPresentWaitMs, double dxgiWaitMs, double gfxPresentWaitMs,
                long drawCalls, long setPassCalls, long batches, long triangles, long vertices)
            {
                BlockIndex = blockIndex;
                VariantCode = variantCode;
                FrameIndex = frameIndex;
                Status = status;
                GpuMs = gpuMs;
                FrameMs = frameMs;
                CpuMs = cpuMs;
                CpuMainMs = cpuMainMs;
                CpuRenderMs = cpuRenderMs;
                CpuPresentWaitMs = cpuPresentWaitMs;
                DxgiWaitMs = dxgiWaitMs;
                GfxPresentWaitMs = gfxPresentWaitMs;
                DrawCalls = drawCalls;
                SetPassCalls = setPassCalls;
                Batches = batches;
                Triangles = triangles;
                Vertices = vertices;
            }
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private string outputPath;
        private string mode = "sweep";       // "sweep" | "ablation"
        private string target = "none";      // "none" | "aa" (A/A null) | "taa" | "candidate" | "ssao" | "ssao_half" | "clouds" | "ssr" | "seamist" | "atmo" | "motion" | "fft" | "ocean_draw" | "shadows" | "dynwave"
        private string cameraId = "CAM-04-CoastalHero";
        private string presetName = "GoldenCinematic";
        private int blocks = 3;
        private int framesPerState = 260;
        private int initialWarmup = 120;
        private int switchWarmup = 45;
        private bool reverseOrder;

        private readonly FrameTiming[] timingBuffer = new FrameTiming[1];
        private Stopwatch frameWatch;
        private SampleRow[] samples;
        private int sampleCount;
        private bool resultsWritten;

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
            public byte VariantCode;
            public bool ApplyAblation;
        }

        private readonly List<PhaseStep> schedule = new List<PhaseStep>();
        private int scheduleIndex;
        private int phaseFrame;
        private bool inWarmup = true;
        private bool configured;
        private ulong lastTimingCompleteTimestamp;
        private int duplicateTimingFrames;
        private int initialScreenWidth;
        private int initialScreenHeight;
        private int resolutionDriftFrames;
        private bool frameTimingFeatureEnabled;

        // Cached scene targets for clean, reversible toggles
        private ScriptableRendererFeature targetFeature;
        private bool originalFeatureActive;
        private bool hasSavedSsaoSettings;
        private object originalSsaoDownsample;
        private object originalSsaoSource;
        private UniversalAdditionalCameraData mainCameraData;
        private AntialiasingMode originalAntialiasing;
        private OceanCameraController cameraController;
        private bool originalCameraControllerEnabled;
        private InitialSpectrumGenerator[] spectrumGenerators;
        private MeshRenderer oceanRenderer;
        private OceanDynamicWaveSimulator dynamicWaveSim;
        private Light sunLight;
        private LightShadows originalShadows;

        internal static double ReadRecorderMilliseconds(bool valid, long rawNanoseconds) =>
            valid ? rawNanoseconds * 1e-6 : -1.0;

        internal static void AppendSample(SampleRow[] buffer, ref int count, in SampleRow row)
        {
            if (buffer != null && count < buffer.Length)
                buffer[count++] = row;
        }

        internal static bool IsFreshFrameTiming(uint got, ulong cpuTimeFrameComplete, ref ulong lastTimestamp)
        {
            if (got == 0)
                return false;
            if (cpuTimeFrameComplete != 0 && cpuTimeFrameComplete == lastTimestamp)
                return false;
            lastTimestamp = cpuTimeFrameComplete;
            return true;
        }

        internal static bool IsSupportedTarget(string targetName) => targetName switch
        {
            "none" or "aa" or "taa" or "candidate" or "ssao" or "ssao_half"
                or "clouds" or "ssr" or "seamist" or "atmo" or "motion"
                or "fft" or "ocean_draw" or "shadows" or "dynwave" => true,
            _ => false
        };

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

            if (!IsSupportedTarget(target))
            {
                Debug.LogError($"[OceanPerfBenchmark] Unsupported -perf-target '{target}'. Aborting capture.");
                Application.Quit(2);
                return;
            }

            frameTimingFeatureEnabled = FrameTimingManager.IsFeatureEnabled();
            if (!frameTimingFeatureEnabled)
                Debug.LogError("[OceanPerfBenchmark] FrameTimingManager.IsFeatureEnabled() is false; enableFrameTimingStats must be enabled in PlayerSettings.");

            initialScreenWidth = Screen.width;
            initialScreenHeight = Screen.height;
            lastTimingCompleteTimestamp = 0;
            duplicateTimingFrames = 0;
            resolutionDriftFrames = 0;

            ConfigureSceneAndCamera();
            ResolveTargets();
            BuildSchedule();
            OpenRecorders();

            int totalSamples = schedule.Count * framesPerState;
            samples = new SampleRow[Math.Max(1, totalSamples)];
            sampleCount = 0;
            resultsWritten = false;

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
                atmo.ApplyProfile(profile, applyBandGenerators: true);

            cameraController = FindObjectOfType<OceanCameraController>();
            if (cameraController != null)
            {
                originalCameraControllerEnabled = cameraController.enabled;
                cameraController.enabled = false;
            }

            var cam = Camera.main;
            if (cam != null)
            {
                mainCameraData = cam.GetComponent<UniversalAdditionalCameraData>();
                if (mainCameraData != null)
                    originalAntialiasing = mainCameraData.antialiasing;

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
                {
                    originalFeatureActive = targetFeature.isActive;
                    if (target == "ssao_half")
                        CaptureOriginalSsaoSettings();
                }
                else
                {
                    Debug.LogWarning($"[OceanPerfBenchmark] RendererFeature '{featureName}' not found.");
                }
            }
        }

        private void CaptureOriginalSsaoSettings()
        {
            if (targetFeature == null)
                return;
            var settingsField = targetFeature.GetType().GetField("m_Settings",
                BindingFlags.Instance | BindingFlags.NonPublic);
            object settingsObj = settingsField?.GetValue(targetFeature);
            if (settingsObj == null)
                return;
            var dsField = settingsObj.GetType().GetField("Downsample",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var srcField = settingsObj.GetType().GetField("Source",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (dsField != null && srcField != null)
            {
                originalSsaoDownsample = dsField.GetValue(settingsObj);
                originalSsaoSource = srcField.GetValue(settingsObj);
                hasSavedSsaoSettings = true;
            }
        }

        private void RestoreOriginalSsaoSettings()
        {
            if (!hasSavedSsaoSettings || targetFeature == null)
                return;
            var settingsField = targetFeature.GetType().GetField("m_Settings",
                BindingFlags.Instance | BindingFlags.NonPublic);
            object settingsObj = settingsField?.GetValue(targetFeature);
            if (settingsObj == null)
                return;
            var dsField = settingsObj.GetType().GetField("Downsample",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var srcField = settingsObj.GetType().GetField("Source",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (dsField != null)
                dsField.SetValue(settingsObj, originalSsaoDownsample);
            if (srcField != null)
                srcField.SetValue(settingsObj, originalSsaoSource);
            targetFeature.Create();
            hasSavedSsaoSettings = false;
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
                        schedule.Add(new PhaseStep { BlockIndex = b, VariantCode = VariantBase, ApplyAblation = false });
                        schedule.Add(new PhaseStep { BlockIndex = b, VariantCode = VariantOpt, ApplyAblation = true });
                    }
                    else
                    {
                        schedule.Add(new PhaseStep { BlockIndex = b, VariantCode = VariantOpt, ApplyAblation = true });
                        schedule.Add(new PhaseStep { BlockIndex = b, VariantCode = VariantBase, ApplyAblation = false });
                    }
                }
            }
            else
            {
                for (int b = 1; b <= blocks; b++)
                    schedule.Add(new PhaseStep { BlockIndex = b, VariantCode = VariantBase, ApplyAblation = false });
            }
        }

        private void ApplyState(bool ablated)
        {
            switch (target)
            {
                case "aa":   // Intentional A/A null calibration (base == opt)
                case "none":
                    CandidateActive = true;
                    break;
                case "taa":
                    if (mainCameraData != null)
                        mainCameraData.antialiasing = ablated ? AntialiasingMode.None : originalAntialiasing;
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

        private void RestoreAllTargets()
        {
            if (target == "ssao_half")
                RestoreOriginalSsaoSettings();
            else
                ApplyState(false);

            if (cameraController != null)
                cameraController.enabled = originalCameraControllerEnabled;
            CandidateActive = true;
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

        private void WriteOutputFiles()
        {
            if (resultsWritten || string.IsNullOrWhiteSpace(outputPath))
                return;
            resultsWritten = true;

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var cfg = new StringBuilder();
            cfg.AppendLine($"unity={Application.unityVersion}");
            cfg.AppendLine($"gpu={SystemInfo.graphicsDeviceName}");
            cfg.AppendLine($"api={SystemInfo.graphicsDeviceType}");
            cfg.AppendLine($"vram_mb={SystemInfo.graphicsMemorySize}");
            cfg.AppendLine($"resolution={initialScreenWidth}x{initialScreenHeight}");
            cfg.AppendLine($"resolution_final={Screen.width}x{Screen.height}");
            cfg.AppendLine($"resolution_drift_frames={resolutionDriftFrames}");
            cfg.AppendLine($"fullscreen={Screen.fullScreenMode}");
            cfg.AppendLine($"vsync={QualitySettings.vSyncCount}");
            cfg.AppendLine($"target_fps={Application.targetFrameRate}");
            cfg.AppendLine($"frame_timing_enabled={frameTimingFeatureEnabled}");
            cfg.AppendLine($"duplicate_timing_frames={duplicateTimingFrames}");
            cfg.AppendLine($"dxgi_wait_valid={dxgiWaitRec.Valid}");
            cfg.AppendLine($"gfx_present_wait_valid={presentWaitRec.Valid}");
            cfg.AppendLine($"draw_calls_valid={drawCallsRec.Valid}");
            cfg.AppendLine($"mode={mode}");
            cfg.AppendLine($"target={target}");
            cfg.AppendLine($"camera={cameraId}");
            cfg.AppendLine($"preset={presetName}");
            cfg.AppendLine($"blocks={blocks}");
            cfg.AppendLine($"frames_per_state={framesPerState}");
            cfg.AppendLine($"samples_recorded={sampleCount}");
            cfg.AppendLine($"reverse={reverseOrder}");
            cfg.AppendLine($"feature_found={(targetFeature != null ? targetFeature.name : "none")}");
            File.WriteAllText(outputPath + ".config.txt", cfg.ToString(), new UTF8Encoding(false));

            using (var writer = new StreamWriter(outputPath, false, new UTF8Encoding(false), 65536))
            {
                writer.WriteLine(
                    "block,variant,frame_idx,status,gpu_frame_ms,frame_ms,cpu_frame_ms,cpu_main_ms,cpu_render_ms,cpu_present_wait_ms,dxgi_wait_ms,gfx_present_wait_ms,draw_calls,setpass_calls,batches,triangles,vertices");
                for (int i = 0; i < sampleCount; ++i)
                {
                    SampleRow r = samples[i];
                    string variant = r.VariantCode == VariantOpt ? "opt" : "base";
                    writer.WriteLine(string.Format(Inv,
                        "{0},{1},{2},{3},{4:F6},{5:F6},{6:F6},{7:F6},{8:F6},{9:F6},{10:F6},{11:F6},{12},{13},{14},{15},{16}",
                        r.BlockIndex, variant, r.FrameIndex, r.Status,
                        r.GpuMs, r.FrameMs, r.CpuMs, r.CpuMainMs, r.CpuRenderMs,
                        r.CpuPresentWaitMs, r.DxgiWaitMs, r.GfxPresentWaitMs,
                        r.DrawCalls, r.SetPassCalls, r.Batches, r.Triangles, r.Vertices));
                }
            }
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
                if (got > 0)
                    lastTimingCompleteTimestamp = timingBuffer[0].cpuTimeFrameComplete;
                phaseFrame++;
                if (phaseFrame >= neededWarmup)
                {
                    inWarmup = false;
                    phaseFrame = 0;
                }
                return;
            }

            if (Screen.width != initialScreenWidth || Screen.height != initialScreenHeight)
                resolutionDriftFrames++;

            ulong timingStamp = got > 0 ? timingBuffer[0].cpuTimeFrameComplete : 0UL;
            bool freshTiming = IsFreshFrameTiming(got, timingStamp, ref lastTimingCompleteTimestamp);
            if (got > 0 && !freshTiming)
                duplicateTimingFrames++;

            double gpuMs = freshTiming ? timingBuffer[0].gpuFrameTime : 0.0;
            double cpuMs = freshTiming ? timingBuffer[0].cpuFrameTime : 0.0;
            double cpuMainMs = freshTiming ? timingBuffer[0].cpuMainThreadFrameTime : 0.0;
            double cpuRenderMs = freshTiming ? timingBuffer[0].cpuRenderThreadFrameTime : 0.0;
            double cpuPresentWaitMs = freshTiming ? timingBuffer[0].cpuMainThreadPresentWaitTime : -1.0;
            double dxgiWaitMs = ReadRecorderMilliseconds(dxgiWaitRec.Valid, dxgiWaitRec.LastValue);
            double gfxPresentWaitMs = ReadRecorderMilliseconds(presentWaitRec.Valid, presentWaitRec.LastValue);
            byte status = (byte)((freshTiming && gpuMs > 0.01 && gpuMs < 250.0) ? 1 : 0);

            long drawCalls = drawCallsRec.Valid ? drawCallsRec.LastValue : -1;
            long setPass = setPassRec.Valid ? setPassRec.LastValue : -1;
            long batches = batchesRec.Valid ? batchesRec.LastValue : -1;
            long triangles = trianglesRec.Valid ? trianglesRec.LastValue : -1;
            long vertices = verticesRec.Valid ? verticesRec.LastValue : -1;

            AppendSample(samples, ref sampleCount, new SampleRow(
                step.BlockIndex, step.VariantCode, phaseFrame, status,
                gpuMs, frameMs, cpuMs, cpuMainMs, cpuRenderMs,
                cpuPresentWaitMs, dxgiWaitMs, gfxPresentWaitMs,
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
            RestoreAllTargets();
            WriteOutputFiles();
            CloseRecorders();
            Debug.Log($"[OceanPerfBenchmark] PERF_CAPTURE_DONE output={outputPath} samples={sampleCount} dup_timings={duplicateTimingFrames} res_drift={resolutionDriftFrames}");
            Application.Quit(0);
        }

        private void OnDestroy()
        {
            if (configured)
            {
                RestoreAllTargets();
                WriteOutputFiles();
            }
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
#endif
    }
}
