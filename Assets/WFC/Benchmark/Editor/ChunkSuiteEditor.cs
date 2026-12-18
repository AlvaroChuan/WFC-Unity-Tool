using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using WFC3DMapGenerator;

namespace WFC.Benchmark.Editor
{
    /// <summary>Inspector of a chunk suite (design 002): sync methods, default shaders, run ahead of time, run streaming.</summary>
    [CustomEditor(typeof(ChunkSuite))]
    public sealed class ChunkSuiteEditor : UnityEditor.Editor
    {
        public const string StreamingScenePath = "Assets/WFC/Benchmark/ChunkStreaming.unity";
        public const string DefaultSuitePath = "Assets/WFC/Benchmark/Suites/ChunkSuite.asset";

        private static ChunkAheadOfTimeRun run;
        private static System.Collections.Generic.IEnumerator<string> steps;
        private static int done;
        public static string LastOutputDirectory { get; private set; }
        public static bool IsRunning => run != null;

        public override void OnInspectorGUI()
        {
            var suite = (ChunkSuite)target;
            DrawDefaultInspector();
            EditorGUILayout.Space();
            if (suite.shaders == null || suite.shaders.wavefrontShared == null || suite.shaders.wavefrontSharedBatched == null)
                EditorGUILayout.HelpBox("GPU shaders not assigned: GPU methods will be Unsupported.", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Sync methods")) { Undo.RecordObject(suite, "Sync"); suite.SyncMethods(); EditorUtility.SetDirty(suite); }
                if (GUILayout.Button("Assign default shaders")) { Undo.RecordObject(suite, "Shaders"); suite.shaders = BenchmarkSuiteEditor.DefaultShaders(); EditorUtility.SetDirty(suite); }
            }
            using (new EditorGUI.DisabledScope(run != null || EditorApplication.isPlaying))
            {
                if (GUILayout.Button("Run ahead of time in Editor (development numbers)")) StartAheadOfTime(suite);
                if (GUILayout.Button("Run live streaming (enters Play Mode)")) StartStreaming(suite);
            }
        }

        public static void StartAheadOfTime(ChunkSuite suite)
        {
            run = new ChunkAheadOfTimeRun(suite);
            steps = run.Steps();
            done = 0;
            EditorApplication.update += Step;
        }

        private static void Step()
        {
            bool more = steps.MoveNext();
            if (more) done++;
            if (more && EditorUtility.DisplayCancelableProgressBar("Chunk suite", steps.Current, (float)done / Mathf.Max(1, run.TotalWorlds)))
                run.Cancel();
            if (more) return;
            EditorApplication.update -= Step;
            EditorUtility.ClearProgressBar();
            LastOutputDirectory = run.OutputDirectory;
            Debug.Log($"[Chunk suite] {(run.Cancelled ? "cancelled" : "done")}: {run.OutputDirectory}");
            run = null;
        }

        public static void StartStreaming(ChunkSuite suite)
        {
            EnsureStreamingScene(suite);
            EditorSceneManager.OpenScene(StreamingScenePath);
            EditorApplication.isPlaying = true;
        }

        /// <summary>Creates (or updates) the streaming scene: camera + one ChunkStreamingBehaviour using the suite.</summary>
        public static void EnsureStreamingScene(ChunkSuite suite)
        {
            var scene = File.Exists(StreamingScenePath)
                ? EditorSceneManager.OpenScene(StreamingScenePath)
                : EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var runner = Object.FindAnyObjectByType<ChunkStreamingBehaviour>();
            if (runner == null) runner = new GameObject("ChunkStreaming").AddComponent<ChunkStreamingBehaviour>();
            runner.suite = suite;
            EditorUtility.SetDirty(runner);
            EditorSceneManager.SaveScene(scene, StreamingScenePath);
        }

        /// <summary>Creates the default chunk suite (all tilesets, all methods, default shaders) if missing.</summary>
        [MenuItem("Window/WFC/Create Default Chunk Suite")]
        public static ChunkSuite CreateDefaultSuite()
        {
            var suite = AssetDatabase.LoadAssetAtPath<ChunkSuite>(DefaultSuitePath);
            if (suite != null) return suite;
            suite = ScriptableObject.CreateInstance<ChunkSuite>();
            foreach (var ts in Resources.LoadAll<Tileset>("Tilesets").OrderBy(t => t.name))
                suite.tilesets.Add(new BenchmarkSuite.TilesetEntry { tileset = ts });
            suite.shaders = BenchmarkSuiteEditor.DefaultShaders();
            suite.SyncMethods();
            suite.notes = "Design 002 chunk worlds. Ahead of time: batch 1 (wave 1) = free chunks = clean throughput.";
            AssetDatabase.CreateAsset(suite, DefaultSuitePath);
            AssetDatabase.SaveAssets();
            return suite;
        }
    }
}
