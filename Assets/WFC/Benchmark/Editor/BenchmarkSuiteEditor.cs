using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace WFC.Benchmark.Editor
{
    /// <summary>
    /// Inspector of <see cref="BenchmarkSuite"/>: run count, checks, default shaders, and an Editor run for development
    /// (official numbers come from the standalone runner build, ADR-002).
    /// </summary>
    [CustomEditor(typeof(BenchmarkSuite))]
    public sealed class BenchmarkSuiteEditor : UnityEditor.Editor
    {
        public const string ShaderDir = "Assets/WFC/Solvers/Gpu/Shaders/";

        private static BenchmarkRun editorRun;
        private static IEnumerator<string> editorSteps;

        public override void OnInspectorGUI()
        {
            var suite = (BenchmarkSuite)target;
            DrawDefaultInspector();
            EditorGUILayout.Space();

            EditorGUILayout.LabelField("Runs (warm-ups included)", suite.TotalRuns().ToString());
            List<string> errors = BenchmarkRun.Check(suite);
            foreach (string e in errors) EditorGUILayout.HelpBox(e, MessageType.Error);
            if (suite.shaders == null || !suite.shaders.AllAssigned)
                EditorGUILayout.HelpBox("Some GPU shaders are not assigned: those variants will be reported as Unsupported.", MessageType.Warning);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Sync variants")) { Undo.RecordObject(suite, "Sync variants"); suite.SyncVariants(); EditorUtility.SetDirty(suite); }
                if (GUILayout.Button("Assign default shaders")) { Undo.RecordObject(suite, "Assign shaders"); AssignDefaultShaders(suite); EditorUtility.SetDirty(suite); }
            }

            using (new EditorGUI.DisabledScope(errors.Count > 0 || editorRun != null || EditorApplication.isPlaying))
                if (GUILayout.Button("Run in Editor (development numbers)")) StartEditorRun(suite);
        }

        public static void AssignDefaultShaders(BenchmarkSuite suite) => suite.shaders = DefaultShaders();

        public static GpuShaders DefaultShaders() => new GpuShaders
        {
            patchList = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "PatchList.compute"),
            patchBitmask = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "PatchBitmask.compute"),
            patchAc3Bitmask = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "PatchAc3Bitmask.compute"),
            wavefrontMultiDispatch = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "WavefrontAc3MultiDispatch.compute"),
            wavefront = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "WavefrontAc3.compute"),
            wavefrontShared = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "WavefrontAc3Shared.compute"),
            wavefrontSharedBatched = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + "WavefrontAc3SharedBatched.compute"),
        };

        /// <summary>Output folder of the last finished or cancelled Editor run (null before the first one).</summary>
        public static string LastOutputDirectory { get; private set; }
        public static bool IsRunning => editorRun != null;

        /// <summary>Steps the run from EditorApplication.update, one solver call per update, with a cancelable progress bar.</summary>
        public static void StartEditorRun(BenchmarkSuite suite)
        {
            editorRun = new BenchmarkRun(suite);
            editorSteps = editorRun.Steps();
            Debug.Log($"[Benchmark] Editor run {editorRun.ExperimentId}: {editorRun.TotalRuns} runs -> {editorRun.OutputDirectory}");
            EditorApplication.update += StepEditorRun;
        }

        private static void StepEditorRun()
        {
            bool more;
            try { more = editorSteps.MoveNext(); }
            catch (System.Exception ex) { Debug.LogException(ex); more = false; }

            if (more && EditorUtility.DisplayCancelableProgressBar("WFC benchmark",
                    $"{editorRun.CompletedRuns}/{editorRun.TotalRuns}  {editorRun.Current}",
                    editorRun.TotalRuns == 0 ? 1f : (float)editorRun.CompletedRuns / editorRun.TotalRuns))
                editorRun.Cancel();

            if (more) return;
            EditorApplication.update -= StepEditorRun;
            EditorUtility.ClearProgressBar();
            Debug.Log($"[Benchmark] {(editorRun.Cancelled ? "Cancelled" : "Done")}: {editorRun.OutputDirectory}");
            LastOutputDirectory = editorRun.OutputDirectory;
            editorRun = null;
            editorSteps = null;
        }
    }
}
