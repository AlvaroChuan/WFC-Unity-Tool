using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace WFC.Benchmark.Editor
{
    /// <summary>
    /// Builds the standalone benchmark player of ADR-002 in one step: BenchmarkRunner.unity only, Windows x64, IL2CPP,
    /// Release (non-development), output Builds/BenchmarkRunner/WfcBenchmark.exe. The project's scripting backend and IL2CPP
    /// configuration are restored afterwards, so the Editor and SampleScene builds are unaffected.
    /// The suite run by the player is the one assigned in the runner scene; a suite selected in the Project window replaces it.
    /// </summary>
    public static class BenchmarkPlayerBuild
    {
        public const string ScenePath = "Assets/WFC/Benchmark/BenchmarkRunner.unity";
        public const string OutputDir = "Builds/BenchmarkRunner";
        public const string ExeName = "WfcBenchmark.exe";

        [MenuItem("Window/WFC/Build Benchmark Player (IL2CPP Release)")]
        private static void BuildFromMenu()
        {
            var selected = Selection.activeObject as BenchmarkSuite;
            BenchmarkSuite suite = selected != null ? selected : AssignedSuite();
            if (suite == null)
            {
                EditorUtility.DisplayDialog("WFC benchmark build", "Select a BenchmarkSuite asset in the Project window first.", "OK");
                return;
            }
            var errors = BenchmarkRun.Check(suite);
            if (errors.Count > 0)
            {
                EditorUtility.DisplayDialog("WFC benchmark build", $"Suite '{suite.name}' is not valid:\n" + string.Join("\n", errors), "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("WFC benchmark build",
                    $"Build the IL2CPP Release benchmark player for suite '{suite.name}' ({suite.TotalRuns():N0} runs)?\n\n" +
                    $"Output: {OutputDir}/{ExeName}\nIL2CPP builds take a few minutes.", "Build", "Cancel"))
                return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            BuildReport report = Build(suite);
            if (report.summary.result == BuildResult.Succeeded)
                EditorUtility.RevealInFinder(Path.Combine(OutputDir, ExeName));
        }

        /// <summary>Batch mode: Unity -batchmode -quit -executeMethod WFC.Benchmark.Editor.BenchmarkPlayerBuild.BuildFromCommandLine [-suite Name]</summary>
        public static void BuildFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-suite");
            BenchmarkSuite suite = i >= 0 && i + 1 < args.Length ? FindSuite(args[i + 1]) : AssignedSuite();
            if (suite == null) throw new InvalidOperationException("No suite (pass -suite <asset name> or assign one in the runner scene).");
            BuildReport report = Build(suite);
            if (report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
        }

        public static BenchmarkSuite FindSuite(string name) =>
            AssetDatabase.FindAssets("t:" + nameof(BenchmarkSuite))
                .Select(g => AssetDatabase.LoadAssetAtPath<BenchmarkSuite>(AssetDatabase.GUIDToAssetPath(g)))
                .FirstOrDefault(s => s != null && s.name == name);

        /// <summary>Suite currently assigned to the runner scene (read without opening the scene).</summary>
        public static BenchmarkSuite AssignedSuite()
        {
            string text = File.ReadAllText(ScenePath);
            const string key = "  suite: {fileID: 11400000, guid: ";
            int at = text.IndexOf(key, StringComparison.Ordinal);
            if (at < 0) return null;
            string guid = text.Substring(at + key.Length, 32);
            return AssetDatabase.LoadAssetAtPath<BenchmarkSuite>(AssetDatabase.GUIDToAssetPath(guid));
        }

        public static BuildReport Build(BenchmarkSuite suite)
        {
            string suiteName = suite.name; // the build reloads assets: do not touch the suite object afterwards
            SetSceneSuite(suite);

            var target = NamedBuildTarget.Standalone;
            ScriptingImplementation oldBackend = PlayerSettings.GetScriptingBackend(target);
            Il2CppCompilerConfiguration oldConfig = PlayerSettings.GetIl2CppCompilerConfiguration(target);
            try
            {
                PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
                PlayerSettings.SetIl2CppCompilerConfiguration(target, Il2CppCompilerConfiguration.Release);
                var options = new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    locationPathName = Path.Combine(OutputDir, ExeName),
                    options = BuildOptions.None, // Release: no development build, no profiler, no script debugging
                };
                BuildReport report = BuildPipeline.BuildPlayer(options);
                Debug.Log($"[Benchmark] Player build {report.summary.result}: {options.locationPathName} " +
                          $"(suite {suiteName}, {report.summary.totalTime.TotalSeconds:F0} s, {report.summary.totalErrors} errors)");
                return report;
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(target, oldBackend);
                PlayerSettings.SetIl2CppCompilerConfiguration(target, oldConfig);
                AssetDatabase.SaveAssets();
                // BuildInfoHook's post-process step only runs after a successful build.
                if (File.Exists(BuildInfoHook.FilePath)) AssetDatabase.DeleteAsset(BuildInfoHook.FilePath);
            }
        }

        /// <summary>Assigns the suite to the runner scene (and saves it) if it differs; restores the scene that was open.</summary>
        private static void SetSceneSuite(BenchmarkSuite suite)
        {
            if (AssignedSuite() == suite) return;
            var previous = EditorSceneManager.GetSceneManagerSetup();
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var runner = UnityEngine.Object.FindAnyObjectByType<BenchmarkRunnerBehaviour>();
            if (runner == null) throw new InvalidOperationException("BenchmarkRunnerBehaviour not found in " + ScenePath);
            runner.suite = suite;
            EditorUtility.SetDirty(runner);
            EditorSceneManager.SaveScene(scene);
            if (previous.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(previous);
        }
    }
}
