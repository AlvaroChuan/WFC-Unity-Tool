using System;
using System.Linq;
using UnityEngine;

namespace WFC.Benchmark
{
    /// <summary>
    /// Machine, build and experiment description written next to every result set (design 001 "Environment", ADR-002).
    /// Serialised with JsonUtility as environment.json.
    /// </summary>
    [Serializable]
    public sealed class EnvironmentInfo
    {
        /// <summary>Resources text written by the build hook: line 1 = commit hash, line 2 = "dirty" or "clean".</summary>
        public const string BuildInfoResource = "WfcBuildInfo";

        // Experiment
        public string experimentId;
        public string suiteName;
        public string startedUtc;
        public string finishedUtc;
        public bool completed;
        public string[] tilesets;
        public string[] gridSizes;
        public string[] variants;
        public uint[] seeds;
        public uint[] warmupSeeds;
        public float maxSeconds;
        public int maxAttempts;
        public int stopAfterBudgetHits;

        // Free text (from the suite)
        public string machineLabel;
        public string powerPlan;
        public string notes;

        // Machine
        public string cpu;
        public int cpuLogicalCores;
        public int systemMemoryMB;
        public string gpu;
        public string gpuVendor;
        public string graphicsApi;
        public string graphicsDeviceVersion; // includes API version and, on Windows, the driver version
        public int gpuMemoryMB;
        public string os;

        // Build
        public string unityVersion;
        public string scriptingBackend;
        public bool isEditor;
        public bool isDevelopmentBuild;
        public int vSyncCount;
        public string commit;
        public bool commitDirty;

        public static EnvironmentInfo Capture(BenchmarkSuite suite, string experimentId)
        {
            var e = new EnvironmentInfo
            {
                experimentId = experimentId,
                suiteName = suite.name,
                startedUtc = DateTime.UtcNow.ToString("o"),
                tilesets = suite.EnabledTilesets().Select(t => $"{t.tileset.name} (floor={t.floorTile}, ceiling={t.ceilingTile})").ToArray(),
                gridSizes = suite.gridSizes.Select(g => $"{g.x}x{g.y}x{g.z}").ToArray(),
                variants = suite.EnabledVariants().ToArray(),
                seeds = suite.Seeds(),
                warmupSeeds = suite.WarmupSeeds(),
                maxSeconds = suite.maxSeconds,
                maxAttempts = suite.maxAttempts,
                stopAfterBudgetHits = suite.stopAfterBudgetHits,
                machineLabel = suite.machineLabel,
                powerPlan = suite.powerPlan,
                notes = suite.notes,
                cpu = SystemInfo.processorType,
                cpuLogicalCores = SystemInfo.processorCount,
                systemMemoryMB = SystemInfo.systemMemorySize,
                gpu = SystemInfo.graphicsDeviceName,
                gpuVendor = SystemInfo.graphicsDeviceVendor,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                graphicsDeviceVersion = SystemInfo.graphicsDeviceVersion,
                gpuMemoryMB = SystemInfo.graphicsMemorySize,
                os = SystemInfo.operatingSystem,
                unityVersion = Application.unityVersion,
                scriptingBackend = ScriptingBackend(),
                isEditor = Application.isEditor,
                isDevelopmentBuild = Debug.isDebugBuild,
                vSyncCount = QualitySettings.vSyncCount,
            };
            ReadCommit(out e.commit, out e.commitDirty);
            return e;
        }

        private static string ScriptingBackend()
        {
#if ENABLE_IL2CPP
            return "IL2CPP";
#elif ENABLE_MONO
            return "Mono";
#else
            return "unknown";
#endif
        }

        private static void ReadCommit(out string commit, out bool dirty)
        {
#if UNITY_EDITOR
            commit = Git("rev-parse HEAD");
            dirty = !string.IsNullOrEmpty(Git("status --porcelain --untracked-files=no"));
            if (string.IsNullOrEmpty(commit)) commit = "unknown";
#else
            var asset = Resources.Load<TextAsset>(BuildInfoResource);
            string[] lines = asset == null ? new string[0] : asset.text.Split('\n');
            commit = lines.Length > 0 && lines[0].Trim().Length > 0 ? lines[0].Trim() : "unknown";
            dirty = lines.Length > 1 && lines[1].Trim() == "dirty";
#endif
        }

#if UNITY_EDITOR
        /// <summary>Runs git in the project folder; empty string on any failure. Editor only.</summary>
        public static string Git(string args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("git", args)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = System.IO.Directory.GetCurrentDirectory(),
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    return p.ExitCode == 0 ? output.Trim() : "";
                }
            }
            catch (Exception)
            {
                return "";
            }
        }
#endif
    }
}
