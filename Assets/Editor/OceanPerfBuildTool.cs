using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Water.Editor
{
    public static class OceanPerfBuildTool
    {
        public static string BuildStandaloneDevPlayer(string outputExePath = "Builds/FFTOceanPerf/Current/Water.exe")
        {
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
    }
}
