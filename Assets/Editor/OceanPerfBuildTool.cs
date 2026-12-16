using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Water.Editor
{
    public static class OceanPerfBuildTool
    {
        private const string DefaultOutputExePath = "Builds/FFTOceanPerf/Current/Water.exe";

        /// <summary>
        /// Strict 0-parameter CLI entrypoint for Unity "-batchmode -executeMethod Water.Editor.OceanPerfBuildTool.BuildStandaloneDevPlayerCli".
        /// Optional override: "-build-output <exePath>".
        /// </summary>
        public static void BuildStandaloneDevPlayerCli()
        {
            string outputPath = DefaultOutputExePath;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "-build-output", StringComparison.OrdinalIgnoreCase))
                {
                    outputPath = args[i + 1].Trim('"');
                    break;
                }
            }

            string summary = BuildStandaloneDevPlayer(outputPath);
            Debug.Log($"[OceanPerfBuildTool] {summary}");
        }

        [MenuItem("Tools/Water/Build Standalone Dev Perf Player")]
        private static void BuildStandaloneDevPlayerMenu()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogError("[OceanPerfBuildTool] Exit PlayMode before building the standalone perf player.");
                return;
            }

            if (HasDirtyOpenScenes())
            {
                bool proceed = EditorUtility.DisplayDialog(
                    "Unsaved Scene Changes",
                    "There are unsaved changes in open scenes. BuildPlayer uses the last saved scene on disk.\n\nBuild anyway?",
                    "Build",
                    "Cancel");
                if (!proceed)
                    return;
            }

            // Defer via delayCall so Editor menu/UI dispatch never blocks synchronously.
            EditorApplication.delayCall += () =>
            {
                try
                {
                    string summary = BuildStandaloneDevPlayer(DefaultOutputExePath);
                    Debug.Log($"[OceanPerfBuildTool] {summary}");
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            };
        }

        public static string BuildStandaloneDevPlayer(string outputExePath = DefaultOutputExePath)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Cannot build standalone perf player while PlayMode is active.");

            if (Application.isBatchMode && HasDirtyOpenScenes())
                throw new InvalidOperationException("Refusing batch build with unsaved dirty scenes.");

            string fullPath = Path.GetFullPath(outputExePath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            bool previousFrameTiming = PlayerSettings.enableFrameTimingStats;
            PlayerSettings.enableFrameTimingStats = true;
            try
            {
                var options = new BuildPlayerOptions
                {
                    scenes = new[] { "Assets/Scenes/FFTOcean.unity" },
                    locationPathName = fullPath,
                    target = BuildTarget.StandaloneWindows64,
                    options = BuildOptions.Development
                };
                BuildReport report = BuildPipeline.BuildPlayer(options);
                if (report.summary.result != BuildResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Standalone Dev Build failed: result={report.summary.result}, errors={report.summary.totalErrors}");
                }
                return $"OK: built {fullPath} ({report.summary.totalSize / (1024f * 1024f):F1} MB, {report.summary.totalTime.TotalSeconds:F1}s)";
            }
            finally
            {
                PlayerSettings.enableFrameTimingStats = previousFrameTiming;
            }
        }

        private static bool HasDirtyOpenScenes()
        {
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isDirty)
                    return true;
            }
            return false;
        }
    }
}
