using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Chunks;
using WFC3DMapGenerator;

namespace WFC.Benchmark.Editor
{
    /// <summary>
    /// WFC Lab (Window > WFC > Lab). One shared problem (tileset, size, seed, budget) and three tabs:
    ///   Single map  — run variants on one map, maps side by side in the Scene view, stats table.
    ///   Chunk world — generate chunked worlds (chunk = the problem size) with chosen methods and seam strategies
    ///                 (ADR-013 neighbour edges, ADR-015 multi-pass blocks), worlds side by side, stats table.
    ///   Benchmark   — run a single-map or chunk suite in the Editor and read a results folder's summary.
    /// Development numbers only (Mono, Editor overhead); official numbers come from the IL2CPP runner build (ADR-002).
    /// Generated objects are never saved with the scene.
    /// </summary>
    public sealed class WfcLabWindow : EditorWindow
    {
        public const string RootName = "WFC Lab";
        private const uint WarmupSeed = 0x80000000u; // same range as BenchmarkSuite.WarmupSeeds
        private static readonly string[] TabNames = { "Single map", "Chunk world", "Benchmark" };

        [Serializable]
        private sealed class Row
        {
            public string variant;
            public string status = "";
            public string message = "";
            public string validation = "";
            public int runs, successes;
            public double medianMs, minMs, maxMs, setupMs, solveMs, readbackMs;
            public int attempts, retries, contradictions, dispatches, syncs;
            public long collapses, propagation;
            public string mapNote = "";
            public Vector3 labelPosition;
        }

        [Serializable]
        private sealed class WorldRow
        {
            public string method, strategy;
            public string status = "", message = "";
            public int chunks, failed, unsatisfiable, batches, dispatches;
            public bool seamsValid;
            public double totalMs, mainMs;
            public bool multiPass;
            public string blocks = "";
            public int failedBlocks, backgroundColumns;
            public double redo;
            public string mapNote = "";
            public Vector3 labelPosition;
            public string Key => $"{method} [{strategy}]";
            public bool Ok => status == "Done" && failed == 0 && seamsValid;
        }

        // Shared problem
        [SerializeField] private Tileset tileset;
        [SerializeField] private string floorTile = "SOLID";
        [SerializeField] private string ceilingTile = "EMPTY";
        [SerializeField] private Vector3Int size = new Vector3Int(16, 8, 16);
        [SerializeField] private int seed = 1;
        [SerializeField] private bool randomSeed;
        [SerializeField] private float maxSeconds = 30f;
        [SerializeField] private int maxAttempts = 1000;
        [SerializeField] private int tab;
        // Single map
        [SerializeField] private int runsPerVariant = 1;
        [SerializeField] private bool warmup = true;
        [SerializeField] private List<string> selected = new List<string> { "CPU-Bitmask-AC3" };
        [SerializeField] private List<Row> rows = new List<Row>();
        [SerializeField] private string resultsHeader = "";
        // Chunk world
        [SerializeField] private Vector2Int worldChunks = new Vector2Int(4, 4);
        [SerializeField] private List<string> selectedChunk = new List<string> { "CPU-Chunks-Bitmask-AC3-Burst", "GPU-Chunks-Wavefront-AC3-Shared" };
        [SerializeField] private bool seamsEdges;
        [SerializeField] private bool seamsMultiPass = true;
        [SerializeField] private List<WorldRow> worldRows = new List<WorldRow>();
        [SerializeField] private string worldHeader = "";
        // Display
        [SerializeField] private bool displayFoldout = true;
        [SerializeField] private bool showMaps = true;
        [SerializeField] private bool showBoundary;
        [SerializeField] private int maxShownCells = 65536;
        [SerializeField] private float gapTiles = 4;
        // Benchmark
        [SerializeField] private BenchmarkSuite suite;
        [SerializeField] private ChunkSuite chunkSuite;
        [SerializeField] private string summaryFolder = "";

        // Caches: [NonSerialized] because Unity keeps serializable private fields across domain reloads, which would
        // keep summaryLoadedFrom while dropping summary (not serializable) and show "no summary" after every recompile.
        [NonSerialized] private GpuShaders shaders;
        private Vector2 scroll, resultsScroll, worldScroll, summaryScroll;
        [NonSerialized] private List<string[]> summary;
        [NonSerialized] private string summaryFile, summaryLoadedFrom, lastSeenRun, lastSeenChunkRun;

        // Running jobs (not serialized: a domain reload cancels them).
        private sealed class Job
        {
            public TileTables Tables;
            public WfcProblem Problem;
            public List<string> Variants;
            public uint[] Seeds;
            public int VariantIndex, SeedIndex = -1; // -1 = warm-up pending (or skipped)
            public IWfcSolver Solver;
            public SolverRegistry.Entry Entry;
            public List<WfcResult> Results = new List<WfcResult>();
            public List<ValidationReport> Reports = new List<ValidationReport>();
            public int[] ShownMap;
            public int Done, Total;
            public System.Threading.CancellationTokenSource Cancel = new System.Threading.CancellationTokenSource();
        }
        private Job job;

        private sealed class WorldJob
        {
            public TileTables Tables;
            public ChunkWorldSpec Spec;
            public List<(ChunkSolverRegistry.Entry entry, SeamStrategy strategy)> Items;
            public int Index;
            public System.Threading.CancellationTokenSource Cancel = new System.Threading.CancellationTokenSource();
        }
        private WorldJob worldJob;

        [MenuItem("Window/WFC/Lab")]
        public static void Open() => GetWindow<WfcLabWindow>("WFC Lab");

        private const float VariantColumnWidth = 200f; // minimum; grows to the longest name

        private void OnEnable()
        {
            if (tileset == null) tileset = Resources.Load<Tileset>("Tilesets/Mercum");
            if (chunkSuite == null) chunkSuite = AssetDatabase.LoadAssetAtPath<ChunkSuite>(ChunkSuiteEditor.DefaultSuitePath);
            if (suite == null) suite = AssetDatabase.LoadAssetAtPath<BenchmarkSuite>("Assets/WFC/Benchmark/Suites/QuickSuite.asset");
            shaders = BenchmarkSuiteEditor.DefaultShaders();
            minSize = new Vector2(380, 320);
            SceneView.duringSceneGui += DrawSceneLabels;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawSceneLabels;
            StopJob();
            StopWorldJob();
        }

        private bool Busy => job != null || worldJob != null || BenchmarkSuiteEditor.IsRunning || ChunkSuiteEditor.IsRunning || EditorApplication.isPlaying;

        // ------------------------------------------------------------------ GUI

        private void OnGUI()
        {
            EditorGUIUtility.wideMode = position.width > 400; // vector fields on one line
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            DrawProblem();
            EditorGUILayout.Space(4);
            tab = GUILayout.Toolbar(tab, TabNames, GUILayout.Height(24));
            EditorGUILayout.Space(4);
            if (EditorApplication.isPlaying) EditorGUILayout.HelpBox("Leave Play Mode to use the Lab.", MessageType.Info);
            switch (tab)
            {
                case 0: DrawSingleMapTab(); break;
                case 1: DrawChunkWorldTab(); break;
                default: DrawBenchmarkTab(); break;
            }
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Editor/Mono numbers: development only. Official numbers: IL2CPP player (ADR-002).", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        // ---- shared problem

        private void DrawProblem()
        {
            using (Section("Problem"))
            {
                tileset = (Tileset)EditorGUILayout.ObjectField("Tileset", tileset, typeof(Tileset), false);
                TwoFields("Floor / ceiling tile", ref floorTile, ref ceilingTile);
                size = Vector3Int.Max(EditorGUILayout.Vector3IntField(new GUIContent("Size (X, Y, Z)", "Map size; in the Chunk world tab, the chunk size."), size), Vector3Int.one);
                EditorGUILayout.LabelField(" ", $"{size.x * size.y * size.z:N0} cells", EditorStyles.miniLabel);

                Rect r = EditorGUILayout.GetControlRect();
                r = EditorGUI.PrefixLabel(r, new GUIContent("Seed", "First seed. Random picks a new one on every Generate."));
                float toggleW = 80;
                using (new EditorGUI.DisabledScope(randomSeed))
                    seed = EditorGUI.IntField(new Rect(r.x, r.y, r.width - toggleW - 4, r.height), seed);
                randomSeed = EditorGUI.ToggleLeft(new Rect(r.xMax - toggleW, r.y, toggleW, r.height), "Random", randomSeed);

                r = EditorGUILayout.GetControlRect();
                r = EditorGUI.PrefixLabel(r, new GUIContent("Budget", "Per solve: seconds and attempts (per chunk or block in the Chunk world tab)."));
                float half = (r.width - 4) / 2;
                float old = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 28;
                maxSeconds = Mathf.Max(0.1f, EditorGUI.FloatField(new Rect(r.x, r.y, half, r.height), new GUIContent("s", "Seconds"), maxSeconds));
                maxAttempts = Mathf.Max(1, EditorGUI.IntField(new Rect(r.x + half + 4, r.y, half, r.height), new GUIContent("att.", "Attempts"), maxAttempts));
                EditorGUIUtility.labelWidth = old;
            }
        }

        private static void TwoFields(string label, ref string a, ref string b)
        {
            Rect r = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent(label));
            float half = (r.width - 4) / 2;
            a = EditorGUI.TextField(new Rect(r.x, r.y, half, r.height), a);
            b = EditorGUI.TextField(new Rect(r.x + half + 4, r.y, half, r.height), b);
        }

        // ---- single map tab

        private void DrawSingleMapTab()
        {
            using (Section("Variants"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("All", EditorStyles.miniButtonLeft)) selected = SolverRegistry.All.Select(e => e.Name).ToList();
                    if (GUILayout.Button("CPU", EditorStyles.miniButtonMid)) selected = SolverRegistry.All.Where(e => !e.UsesGpu).Select(e => e.Name).ToList();
                    if (GUILayout.Button("GPU", EditorStyles.miniButtonMid)) selected = SolverRegistry.All.Where(e => e.UsesGpu).Select(e => e.Name).ToList();
                    if (GUILayout.Button("None", EditorStyles.miniButtonRight)) selected.Clear();
                }
                DrawFamilyGrid(SolverRegistry.All.Select(e => (e.Name, e.Family)).ToList(), selected);
                int cells = size.x * size.y * size.z;
                if (cells > 20000 && (selected.Contains("CPU-List") || selected.Contains("CPU-Bitmask")))
                    EditorGUILayout.HelpBox("CPU-List / CPU-Bitmask are O(N²): at this size they may run until the budget.", MessageType.Info);
            }

            using (Section("Runs"))
            {
                runsPerVariant = Mathf.Max(1, EditorGUILayout.IntField(new GUIContent("Seeds per variant",
                    "Seeds seed .. seed + n - 1, the same for every variant. The map shown is the first seed's."), runsPerVariant));
                warmup = EditorGUILayout.Toggle(new GUIContent("Warm-up run",
                    "One untimed run per variant first (JIT, shader compilation, buffer allocation), like the benchmark."), warmup);
            }

            DrawDisplay();
            if (job != null)
                DrawProgress((float)job.Done / Mathf.Max(1, job.Total), $"{job.Done}/{job.Total}  {job.Variants[Math.Min(job.VariantIndex, job.Variants.Count - 1)]}", StopJob);
            else
            {
                bool ready = tileset != null && selected.Count > 0 && !Busy;
                string label = selected.Count == 1 ? "Generate" : $"Generate and compare {selected.Count} variants";
                if (RunButtons(label, ready)) StartJob();
            }
            DrawResults();
        }

        private void DrawResults()
        {
            if (rows.Count == 0) return;
            using (Section("Results — " + resultsHeader))
            {
                var cols = new[] { ("Variant", 170f), ("Status", 110f), ("OK", 40f), ("Median ms", 75f), ("Min–max ms", 100f),
                    ("Setup / solve / readback (1st)", 190f), ("Attempts", 60f), ("Retries", 55f), ("Contrad.", 60f), ("Dispatches", 70f), ("Syncs", 45f), ("", 52f) };
                int noteLines = rows.Count(r => !string.IsNullOrEmpty(r.mapNote) || (r.successes < r.runs && !string.IsNullOrEmpty(r.validation)));
                resultsScroll = BeginTable(resultsScroll, rows.Count, noteLines, cols);
                foreach (Row r in rows)
                {
                    bool bad = r.successes < r.runs;
                    var style = bad ? WarnLabel : EditorStyles.label;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Cell(r.variant, cols[0].Item2, style);
                        GUILayout.Label(new GUIContent(r.status, r.message + (string.IsNullOrEmpty(r.validation) ? "" : "\n" + r.validation)), style, GUILayout.Width(cols[1].Item2));
                        Cell($"{r.successes}/{r.runs}", cols[2].Item2, style);
                        Cell(r.successes > 0 ? r.medianMs.ToString("F1") : "–", cols[3].Item2);
                        Cell(r.successes > 1 ? $"{r.minMs:F1}–{r.maxMs:F1}" : "", cols[4].Item2);
                        Cell($"{r.setupMs:F1} / {r.solveMs:F1} / {r.readbackMs:F1}", cols[5].Item2);
                        Cell(r.attempts.ToString(), cols[6].Item2);
                        Cell(r.retries.ToString(), cols[7].Item2);
                        Cell(r.contradictions.ToString(), cols[8].Item2);
                        Cell(r.dispatches.ToString(), cols[9].Item2);
                        Cell(r.syncs.ToString(), cols[10].Item2);
                        FrameButton(MapsGroup, r.variant, r.mapNote, cols[11].Item2);
                    }
                    if (!string.IsNullOrEmpty(r.mapNote) || (bad && !string.IsNullOrEmpty(r.validation)))
                        GUILayout.Label("   " + r.mapNote + (bad ? "  " + FirstLine(r.validation) : ""), EditorStyles.miniLabel);
                }
                EditorGUILayout.EndScrollView();
                EditorGUILayout.LabelField("1st = first measured seed. Hover a status for its message.", EditorStyles.miniLabel);
            }
        }

        // ---- chunk world tab

        private void DrawChunkWorldTab()
        {
            using (Section("World"))
            {
                Rect r = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("World size (chunks)"));
                float half = (r.width - 4) / 2;
                float old = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 14;
                worldChunks.x = Mathf.Max(1, EditorGUI.IntField(new Rect(r.x, r.y, half, r.height), "X", worldChunks.x));
                worldChunks.y = Mathf.Max(1, EditorGUI.IntField(new Rect(r.x + half + 4, r.y, half, r.height), "Z", worldChunks.y));
                EditorGUIUtility.labelWidth = old;
                int chunks = worldChunks.x * worldChunks.y;
                EditorGUILayout.LabelField(" ", $"{chunks} chunks of {size.x}x{size.y}x{size.z} (the problem size) = " +
                                                $"{(long)chunks * size.x * size.y * size.z:N0} cells", EditorStyles.miniLabel);
            }

            using (Section("Seam strategies"))
            {
                seamsMultiPass = EditorGUILayout.ToggleLeft(new GUIContent("Multi-pass blocks (ADR-015)",
                    "4 passes of full-height blocks over a flat background; never leaves a chunk unfinished."), seamsMultiPass);
                seamsEdges = EditorGUILayout.ToggleLeft(new GUIContent("Neighbour edges (ADR-013, comparison only)",
                    "Checkerboard waves; most second-wave chunks fail at their corners."), seamsEdges);
                if (seamsMultiPass && tileset != null && (size.x < 4 || size.z < 4 || (size.x & 1) != 0 || (size.z & 1) != 0))
                    EditorGUILayout.HelpBox("Multi-pass blocks need even chunk X and Z of at least 4: change the problem size.", MessageType.Warning);
            }

            using (Section("Methods"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Batched", EditorStyles.miniButtonLeft)) selectedChunk = ChunkSolverRegistry.All.Where(e => e.NonBlocking).Select(e => e.Name).ToList();
                    if (GUILayout.Button("All", EditorStyles.miniButtonMid)) selectedChunk = ChunkSolverRegistry.All.Select(e => e.Name).ToList();
                    if (GUILayout.Button("None", EditorStyles.miniButtonRight)) selectedChunk.Clear();
                }
                DrawFamilyGrid(ChunkSolverRegistry.All.Select(e => (e.Name, e.Family)).ToList(), selectedChunk);
                if (worldChunks.x * worldChunks.y > 16 && selectedChunk.Any(n => n.StartsWith("Seq:")))
                    EditorGUILayout.HelpBox("Seq: methods solve one chunk at a time and block the Editor: slow above 16 chunks.", MessageType.Info);
            }

            DrawDisplay();
            int worlds = selectedChunk.Count * ((seamsEdges ? 1 : 0) + (seamsMultiPass ? 1 : 0));
            if (worldJob != null)
            {
                var (entry, strategy) = worldJob.Items[Math.Min(worldJob.Index, worldJob.Items.Count - 1)];
                DrawProgress((float)worldJob.Index / worldJob.Items.Count, $"{worldJob.Index}/{worldJob.Items.Count}  {entry.Name} [{StrategyShort(strategy)}]", StopWorldJob);
            }
            else if (RunButtons(worlds == 1 ? "Generate world" : $"Generate and compare {worlds} worlds", tileset != null && worlds > 0 && !Busy))
                StartWorldJob();
            DrawWorldResults();
        }

        private void DrawWorldResults()
        {
            if (worldRows.Count == 0) return;
            using (Section("Results — " + worldHeader))
            {
                var cols = new[] { ("Method", 225f), ("Seams", 70f), ("Status", 70f), ("Chunks OK", 70f), ("Seams valid", 75f),
                    ("Total ms", 62f), ("Chunks/s", 62f), ("Failed blocks", 82f), ("Bg. columns", 75f), ("Redo", 40f),
                    ("Blocks per pass", 115f), ("Main ms", 55f), ("Batches", 52f), ("", 52f) };
                int noteLines = worldRows.Count(r => !string.IsNullOrEmpty(r.mapNote));
                worldScroll = BeginTable(worldScroll, worldRows.Count, noteLines, cols);
                foreach (WorldRow r in worldRows)
                {
                    var style = r.Ok ? EditorStyles.label : WarnLabel;
                    bool done = r.status == "Done", mp = done && r.multiPass;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Cell(r.method, cols[0].Item2, style);
                        Cell(r.strategy, cols[1].Item2, style);
                        GUILayout.Label(new GUIContent(r.status, r.message), style, GUILayout.Width(cols[2].Item2));
                        GUILayout.Label(new GUIContent(done ? $"{r.chunks - r.failed}/{r.chunks}" : "", done ? $"{r.failed} failed, {r.unsatisfiable} of them unsatisfiable before solving" : ""),
                            style, GUILayout.Width(cols[3].Item2));
                        Cell(done ? (r.seamsValid ? "yes" : "NO") : "", cols[4].Item2, style);
                        Cell(done ? r.totalMs.ToString("F0") : "", cols[5].Item2);
                        Cell(done ? (r.chunks / Math.Max(r.totalMs, 1e-6) * 1000).ToString("F0") : "", cols[6].Item2);
                        Cell(mp ? r.failedBlocks.ToString() : "–", cols[7].Item2);
                        Cell(mp ? r.backgroundColumns.ToString() : "–", cols[8].Item2);
                        Cell(mp ? r.redo.ToString("F1") : "–", cols[9].Item2);
                        Cell(mp ? r.blocks : "–", cols[10].Item2);
                        Cell(done ? r.mainMs.ToString("F0") : "", cols[11].Item2);
                        Cell(done ? r.batches.ToString() : "", cols[12].Item2);
                        FrameButton(WorldsGroup, r.Key, r.mapNote, cols[13].Item2);
                    }
                    if (!string.IsNullOrEmpty(r.mapNote)) GUILayout.Label("   " + r.mapNote, EditorStyles.miniLabel);
                }
                EditorGUILayout.EndScrollView();
                EditorGUILayout.LabelField("Redo = cells solved per delivered cell (multi-pass blocks outside the grid included). " +
                                           "Bg. columns = columns still showing the flat background. Hover Chunks OK / Status for details.", EditorStyles.wordWrappedMiniLabel);
            }
        }

        private static string StrategyShort(SeamStrategy s) => s == SeamStrategy.MultiPassBlocks ? "Multi-pass" : "Edges";

        // ---- benchmark tab

        private void DrawBenchmarkTab()
        {
            using (Section("Single-map suite"))
            {
                suite = (BenchmarkSuite)EditorGUILayout.ObjectField("Suite", suite, typeof(BenchmarkSuite), false);
                if (suite != null)
                {
                    List<string> errors = BenchmarkRun.Check(suite);
                    EditorGUILayout.LabelField(" ", $"{suite.TotalRuns():N0} runs (warm-ups included)", EditorStyles.miniLabel);
                    foreach (string e in errors) EditorGUILayout.HelpBox(e, MessageType.Error);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(errors.Count > 0 || Busy))
                            if (GUILayout.Button("Run in Editor")) BenchmarkSuiteEditor.StartEditorRun(suite);
                        if (GUILayout.Button("Select asset", GUILayout.Width(90))) Selection.activeObject = suite;
                    }
                }
                if (BenchmarkSuiteEditor.IsRunning) EditorGUILayout.HelpBox("Suite running (progress bar; Cancel stops it).", MessageType.Info);
            }

            using (Section("Chunk suite"))
            {
                chunkSuite = (ChunkSuite)EditorGUILayout.ObjectField("Suite", chunkSuite, typeof(ChunkSuite), false);
                if (chunkSuite != null)
                {
                    int worlds = chunkSuite.EnabledTilesets().Count() * chunkSuite.worldSizes.Count * chunkSuite.EnabledMethods().Count()
                                 * chunkSuite.seamStrategies.Count * (chunkSuite.Seeds().Length + chunkSuite.WarmupSeeds().Length);
                    EditorGUILayout.LabelField(" ", $"{worlds:N0} worlds ahead of time (warm-ups included); strategies: " +
                                                    string.Join(", ", chunkSuite.seamStrategies.Select(StrategyShort)), EditorStyles.miniLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(Busy))
                        {
                            if (GUILayout.Button("Run ahead of time")) ChunkSuiteEditor.StartAheadOfTime(chunkSuite);
                            if (GUILayout.Button(new GUIContent("Run live streaming", "Opens the streaming scene and enters Play Mode."))) ChunkSuiteEditor.StartStreaming(chunkSuite);
                        }
                        if (GUILayout.Button("Select asset", GUILayout.Width(90))) Selection.activeObject = chunkSuite;
                    }
                }
                if (ChunkSuiteEditor.IsRunning) EditorGUILayout.HelpBox("Chunk suite running (progress bar; Cancel stops it).", MessageType.Info);
            }

            DrawSummaryViewer();
        }

        private static readonly string[] SummaryFiles = { "summary.csv", "chunk_summary.csv", "streaming_summary.csv" };

        private void DrawSummaryViewer()
        {
            // Follow the latest run of either suite.
            if (BenchmarkSuiteEditor.LastOutputDirectory != lastSeenRun)
            {
                lastSeenRun = BenchmarkSuiteEditor.LastOutputDirectory;
                if (!string.IsNullOrEmpty(lastSeenRun)) { summaryFolder = lastSeenRun; summaryLoadedFrom = null; }
            }
            if (ChunkSuiteEditor.LastOutputDirectory != lastSeenChunkRun)
            {
                lastSeenChunkRun = ChunkSuiteEditor.LastOutputDirectory;
                if (!string.IsNullOrEmpty(lastSeenChunkRun)) { summaryFolder = lastSeenChunkRun; summaryLoadedFrom = null; }
            }

            using (Section("Results viewer"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Folder", string.IsNullOrEmpty(summaryFolder) ? "–" : Path.GetFileName(summaryFolder));
                    if (GUILayout.Button(new GUIContent("Latest", "Newest results folder with a summary"), EditorStyles.miniButtonLeft, GUILayout.Width(52)))
                    {
                        string latest = LatestResultsFolder();
                        if (latest != null) { summaryFolder = latest; summaryLoadedFrom = null; }
                    }
                    if (GUILayout.Button("Choose…", EditorStyles.miniButtonMid, GUILayout.Width(64)))
                    {
                        string root = BenchmarkRun.ResolveOutputRoot("BenchmarkResults");
                        string f = EditorUtility.OpenFolderPanel("Benchmark results folder", Directory.Exists(root) ? root : "", "");
                        if (!string.IsNullOrEmpty(f)) { summaryFolder = f; summaryLoadedFrom = null; }
                    }
                    using (new EditorGUI.DisabledScope(!Directory.Exists(summaryFolder ?? "")))
                    {
                        if (GUILayout.Button("Reload", EditorStyles.miniButtonMid, GUILayout.Width(52))) summaryLoadedFrom = null;
                        if (GUILayout.Button("Open", EditorStyles.miniButtonRight, GUILayout.Width(44))) EditorUtility.RevealInFinder(summaryFolder);
                    }
                }
                if (summaryLoadedFrom != summaryFolder) LoadSummary();
                if (string.IsNullOrEmpty(summaryFolder)) { EditorGUILayout.LabelField("Run a suite, or pick Latest / Choose… for a results folder.", EditorStyles.miniLabel); return; }
                if (summary == null || summary.Count < 2)
                {
                    EditorGUILayout.HelpBox("No summary in this folder (" + string.Join(", ", SummaryFiles) + "). Chunk ahead-of-time runs: " +
                                            "python Tools/benchmark/chunk_summary.py <folder> writes chunk_summary.csv.", MessageType.None);
                    return;
                }

                string[] head = summary[0];
                var cols = head.Select(h => (h, ColumnWidth(h))).ToArray();
                EditorGUILayout.LabelField(summaryFile, EditorStyles.miniBoldLabel);
                summaryScroll = BeginTable(summaryScroll, summary.Count - 1, 0, cols);
                for (int i = 1; i < summary.Count; i++)
                    using (new EditorGUILayout.HorizontalScope())
                        for (int c = 0; c < head.Length && c < summary[i].Length; c++)
                            Cell(summary[i][c], cols[c].Item2);
                EditorGUILayout.EndScrollView();
                EditorGUILayout.LabelField("Medians over successful measured runs. Statistics: Tools/benchmark/aggregate.py, chunk_summary.py.",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        private static string LatestResultsFolder()
        {
            string root = BenchmarkRun.ResolveOutputRoot("BenchmarkResults");
            if (!Directory.Exists(root)) return null;
            return Directory.GetDirectories(root)
                .Where(d => SummaryFiles.Any(f => File.Exists(Path.Combine(d, f))))
                .OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
        }

        private static float ColumnWidth(string h) =>
            h == "variant" || h == "method" ? 230 : h == "tileset" ? 70 : h == "family" ? 140 : h == "strategy" ? 110 : h.Length <= 2 ? 32 : Mathf.Max(60, h.Length * 6.5f);

        private void LoadSummary()
        {
            summaryLoadedFrom = summaryFolder;
            summary = null;
            summaryFile = null;
            if (string.IsNullOrEmpty(summaryFolder)) return;
            string path = SummaryFiles.Select(f => Path.Combine(summaryFolder, f)).FirstOrDefault(File.Exists);
            if (path == null) return;
            summaryFile = Path.GetFileName(path);
            summary = File.ReadAllLines(path).Where(l => l.Length > 0).Select(SplitCsv).ToList();
            foreach (string[] row in summary.Skip(1))
                for (int c = 0; c < row.Length; c++)
                    if (double.TryParse(row[c], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
                        && row[c].Contains('.'))
                        row[c] = v.ToString(v < 10 ? "0.###" : "0.#", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string[] SplitCsv(string line)
        {
            var cols = new List<string>();
            var cur = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else if (ch == '"') quoted = false;
                    else cur.Append(ch);
                }
                else if (ch == '"') quoted = true;
                else if (ch == ',') { cols.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(ch);
            }
            cols.Add(cur.ToString());
            return cols.ToArray();
        }

        // ---- shared GUI pieces

        private void DrawDisplay()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                displayFoldout = EditorGUILayout.Foldout(displayFoldout, "Display in Scene view", true, BoldFoldout);
                if (!displayFoldout) return;
                showMaps = EditorGUILayout.Toggle("Show in scene", showMaps);
                using (new EditorGUI.DisabledScope(!showMaps))
                {
                    showBoundary = EditorGUILayout.Toggle("Floor/ceiling tiles", showBoundary);
                    maxShownCells = Mathf.Max(1, EditorGUILayout.IntField(new GUIContent("Max cells shown",
                        "Larger results are solved and measured but not instantiated (one GameObject per cell)."), maxShownCells));
                    gapTiles = Mathf.Max(0, EditorGUILayout.FloatField("Gap between results (tiles)", gapTiles));
                }
            }
        }

        /// <summary>Main action + Clear; returns true when the main action was clicked.</summary>
        private bool RunButtons(string label, bool enabled)
        {
            EditorGUILayout.Space(2);
            bool clicked;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!enabled))
                    clicked = GUILayout.Button(label, GUILayout.Height(28));
                if (GUILayout.Button(new GUIContent("Clear scene", "Remove every Lab object from the scene."), GUILayout.Height(28), GUILayout.Width(90))) ClearScene();
            }
            EditorGUILayout.Space(2);
            return clicked;
        }

        private static void DrawProgress(float fraction, string text, Action cancel)
        {
            EditorGUILayout.Space(2);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(false, 28), fraction, text);
                if (GUILayout.Button("Cancel", GUILayout.Height(28), GUILayout.Width(90))) cancel();
            }
            EditorGUILayout.Space(2);
        }

        /// <summary>Boxed section with a bold title; dispose to close.</summary>
        private static IDisposable Section(string title)
        {
            var scope = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            return scope;
        }

        /// <summary>
        /// Selectable names grouped in family blocks (ADR-012), in registry order, flowing down as many columns as fit.
        /// Clicking a family header toggles the whole family.
        /// </summary>
        private void DrawFamilyGrid(List<(string name, string family)> entries, List<string> chosen)
        {
            var families = entries.GroupBy(e => e.family).ToList();
            float colWidth = Mathf.Max(VariantColumnWidth, entries.Max(e => EditorStyles.label.CalcSize(new GUIContent(e.name)).x) + 28);
            int lines = families.Sum(f => f.Count() + 1);
            int columns = Mathf.Clamp((int)((position.width - 30) / colWidth), 1, families.Count);
            int perColumn = (lines + columns - 1) / columns;
            int next = 0;
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int col = 0; col < columns && next < families.Count; col++)
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(colWidth)))
                    {
                        int used = 0;
                        while (next < families.Count && (used == 0 || used + families[next].Count() + 1 <= perColumn || col == columns - 1))
                        {
                            var family = families[next++];
                            used += family.Count() + 1;
                            var names = family.Select(e => e.name).ToList();
                            bool allOn = names.All(chosen.Contains);
                            if (GUILayout.Button(new GUIContent(family.Key, "Toggle the whole family"), EditorStyles.miniBoldLabel, GUILayout.Width(colWidth - 4)))
                            {
                                chosen.RemoveAll(names.Contains);
                                if (!allOn) chosen.AddRange(names);
                            }
                            foreach (string n in names)
                            {
                                bool on = chosen.Contains(n);
                                bool now = EditorGUILayout.ToggleLeft(n, on, GUILayout.Width(colWidth - 4));
                                if (now && !on) chosen.Add(n);
                                if (!now && on) chosen.Remove(n);
                            }
                        }
                    }
                }
                GUILayout.FlexibleSpace();
            }
        }

        /// <summary>
        /// Scroll area sized to its rows plus a header (at most maxRows tall), so a wide table scrolls sideways instead of
        /// widening the window's layout, and a long one scrolls inside itself. Close with EndScrollView.
        /// </summary>
        private static Vector2 BeginTable(Vector2 pos, int rows, int noteLines, (string, float)[] columns, int maxRows = 15)
        {
            float line = EditorGUIUtility.singleLineHeight + 3;
            bool tall = rows + noteLines > maxRows; // long tables get their own vertical scrollbar
            float height = 22 + (tall ? maxRows * line : rows * line + noteLines * 14) + 16; // header + rows + notes + scrollbar
            pos = EditorGUILayout.BeginScrollView(pos, false, false, GUI.skin.horizontalScrollbar, tall ? GUI.skin.verticalScrollbar : GUIStyle.none,
                GUIStyle.none, GUILayout.Height(height));
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                foreach (var (text, width) in columns) GUILayout.Label(text, EditorStyles.miniBoldLabel, GUILayout.Width(width));
            return pos;
        }

        private static void Cell(string text, float width, GUIStyle style = null) =>
            GUILayout.Label(text, style ?? EditorStyles.label, GUILayout.Width(width));

        private static void FrameButton(string group, string name, string note, float width)
        {
            GameObject map = FindChild(group, name);
            using (new EditorGUI.DisabledScope(map == null))
                if (GUILayout.Button(new GUIContent("Frame", string.IsNullOrEmpty(note) ? "Select and frame in the Scene view" : note), EditorStyles.miniButton, GUILayout.Width(width)))
                    Frame(map);
        }

        private static string FirstLine(string s) => s == null ? "" : s.Split('\n')[0];

        private static GUIStyle boldFoldout;
        private static GUIStyle BoldFoldout => boldFoldout ??= new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold };
        private static GUIStyle warnLabel;
        private static GUIStyle WarnLabel => warnLabel ??= new GUIStyle(EditorStyles.label) { normal = { textColor = new Color(1f, 0.55f, 0.2f) } };

        private void NewSeed(int count)
        {
            if (randomSeed) seed = UnityEngine.Random.Range(1, int.MaxValue - count);
        }

        private TileTables BuildTables()
        {
            try { return TileTables.Build(tileset, BenchmarkRun.FindTile(tileset, floorTile), BenchmarkRun.FindTile(tileset, ceilingTile)); }
            catch (Exception ex) { Debug.LogException(ex); return null; }
        }

        private HashSet<int> HiddenTiles(TileTables t)
        {
            var skip = new HashSet<int>();
            if (!showBoundary)
            {
                if (t.FloorTile >= 0) skip.Add(t.FloorTile);
                if (t.CeilingTile >= 0) skip.Add(t.CeilingTile);
            }
            return skip;
        }

        // ------------------------------------------------------------------ Single map job

        private void StartJob()
        {
            NewSeed(runsPerVariant);
            TileTables tables = BuildTables();
            if (tables == null) return;
            // Registry order, so the table and the scene always list variants the same way.
            var variants = SolverRegistry.All.Select(e => e.Name).Where(selected.Contains).ToList();
            job = new Job
            {
                Tables = tables,
                Problem = new WfcProblem(tables, size.x, size.y, size.z),
                Variants = variants,
                Seeds = Enumerable.Range(0, runsPerVariant).Select(i => (uint)(seed + i)).ToArray(),
            };
            job.Total = variants.Count * (runsPerVariant + (warmup ? 1 : 0));
            rows.Clear();
            ClearScene();
            resultsHeader = $"{tileset.name} {size.x}x{size.y}x{size.z}, seed{(runsPerVariant > 1 ? "s" : "")} {seed}" +
                            (runsPerVariant > 1 ? $"..{seed + runsPerVariant - 1}" : "");
            EditorApplication.update += Step;
        }

        private void StopJob()
        {
            if (job == null) return;
            job.Cancel.Cancel();
            job.Solver?.Dispose();
            job = null;
            EditorApplication.update -= Step;
            Repaint();
        }

        /// <summary>One solver call per Editor update, so the window repaints and Cancel works between calls.</summary>
        private void Step()
        {
            if (job == null) { EditorApplication.update -= Step; return; }
            try { StepOnce(); }
            catch (Exception ex) { Debug.LogException(ex); StopJob(); }
            Repaint();
        }

        private void StepOnce()
        {
            if (job.VariantIndex >= job.Variants.Count)
            {
                job = null;
                EditorApplication.update -= Step;
                SceneView.RepaintAll();
                return;
            }

            string variant = job.Variants[job.VariantIndex];
            if (job.Solver == null)
            {
                job.Entry = SolverRegistry.Find(variant);
                job.Solver = job.Entry.Create(shaders);
                job.Results.Clear();
                job.Reports.Clear();
                job.ShownMap = null;
                job.SeedIndex = warmup ? -1 : 0;
                if (!job.Solver.CanSolve(job.Problem, out string reason))
                {
                    rows.Add(new Row { variant = variant, status = "Unsupported", message = reason, mapNote = reason });
                    job.Done += job.Seeds.Length + (warmup ? 1 : 0);
                    NextVariant();
                    return;
                }
            }

            var budget = new SolveBudget { MaxSeconds = maxSeconds, MaxAttempts = maxAttempts, Cancellation = job.Cancel.Token };
            if (job.SeedIndex < 0)
            {
                job.Solver.Solve(job.Problem, WarmupSeed, budget); // untimed, result discarded
                job.SeedIndex = 0;
                job.Done++;
                return;
            }

            GC.Collect();
            WfcResult result = job.Solver.Solve(job.Problem, job.Seeds[job.SeedIndex], budget);
            ValidationReport report = result.TileIds != null ? WfcValidator.Validate(job.Problem, result.TileIds) : null;
            job.Results.Add(result);
            job.Reports.Add(report);
            if (job.SeedIndex == 0) job.ShownMap = result.TileIds;
            job.SeedIndex++;
            job.Done++;

            if (job.SeedIndex >= job.Seeds.Length)
            {
                Row row = Summarise(variant);
                rows.Add(row);
                if (showMaps) PresentMap(row, rows.Count - 1);
                NextVariant();
            }
        }

        private void NextVariant()
        {
            job.Solver?.Dispose();
            job.Solver = null;
            job.VariantIndex++;
        }

        private Row Summarise(string variant)
        {
            var row = new Row { variant = variant, runs = job.Results.Count };
            var okMs = new List<double>();
            for (int i = 0; i < job.Results.Count; i++)
            {
                bool valid = job.Reports[i] != null && job.Reports[i].IsValid;
                if (job.Results[i].Success && valid) { row.successes++; okMs.Add(job.Results[i].Stats.TotalMs); }
            }
            okMs.Sort();
            if (okMs.Count > 0)
            {
                row.medianMs = ResultWriter.Quantile(okMs.ToArray(), 0.5);
                row.minMs = okMs[0];
                row.maxMs = okMs[okMs.Count - 1];
            }

            WfcResult first = job.Results[0];
            RunStats s = first.Stats;
            row.status = first.Status.ToString() + (job.Results.Count > 1 && row.successes < row.runs ? " (some)" : "");
            row.message = first.Message ?? "";
            row.validation = job.Reports[0] == null ? "no map" : job.Reports[0].ToString();
            row.setupMs = s.SetupMs; row.solveMs = s.SolveMs; row.readbackMs = s.ReadbackMs;
            row.attempts = s.Attempts; row.retries = s.LocalRetries; row.contradictions = s.Contradictions;
            row.dispatches = s.GpuDispatches; row.syncs = s.HostSyncs;
            row.collapses = s.Collapses; row.propagation = s.PropagationSteps;

            string line = $"[Lab] {variant} {job.Problem} seed {job.Seeds[0]}: {first.Status}, {s.TotalMs:F1} ms, attempts {s.Attempts}, " +
                          $"retries {s.LocalRetries}, {row.validation}" + (job.Results.Count > 1 ? $"; {row.successes}/{row.runs} ok, median {row.medianMs:F1} ms" : "");
            if (row.successes == row.runs) Debug.Log(line); else Debug.LogWarning(line);
            return row;
        }

        private void PresentMap(Row row, int index)
        {
            float tile = tileset.tileSize;
            Vector3 origin = new Vector3(index * (size.x + gapTiles) * tile, 0, 0);
            row.labelPosition = origin + new Vector3(size.x * tile * 0.5f, (size.y + 1.5f) * tile, -tile);

            int cells = size.x * size.y * size.z;
            if (job.ShownMap == null) { row.mapNote = "no map returned"; return; }
            if (cells > maxShownCells) { row.mapNote = $"not shown: {cells:N0} cells > {maxShownCells:N0} (Max cells shown)"; return; }

            GameObject holder = NewHolder(MapsGroup, row.variant, origin);
            MapPresenter.Present(job.Problem, job.ShownMap, tile, holder.transform, HiddenTiles(job.Tables));
            int unassigned = job.ShownMap.Count(t => t < 0);
            if (unassigned > 0) row.mapNote = $"{unassigned:N0} undecided cells left empty";
            MarkDontSave(holder);
        }

        // ------------------------------------------------------------------ Chunk world job

        private void StartWorldJob()
        {
            NewSeed(1);
            TileTables tables = BuildTables();
            if (tables == null) return;
            var strategies = new List<SeamStrategy>();
            if (seamsMultiPass) strategies.Add(SeamStrategy.MultiPassBlocks);
            if (seamsEdges) strategies.Add(SeamStrategy.NeighbourEdges);
            // Registry order, each method once per strategy.
            var items = ChunkSolverRegistry.All.Where(e => selectedChunk.Contains(e.Name))
                .SelectMany(e => strategies.Select(s => (e, s))).ToList();
            worldJob = new WorldJob
            {
                Tables = tables,
                Spec = new ChunkWorldSpec(tables, size.x, size.y, size.z, unchecked((uint)seed)),
                Items = items,
            };
            worldRows.Clear();
            ClearScene();
            worldHeader = $"{tileset.name}, {worldChunks.x}x{worldChunks.y} chunks of {size.x}x{size.y}x{size.z}, seed {seed}";
            EditorApplication.update += StepWorld;
        }

        private void StopWorldJob()
        {
            if (worldJob == null) return;
            worldJob.Cancel.Cancel();
            worldJob = null;
            EditorApplication.update -= StepWorld;
            Repaint();
        }

        /// <summary>One world per Editor update (a world is generated synchronously).</summary>
        private void StepWorld()
        {
            if (worldJob == null) { EditorApplication.update -= StepWorld; return; }
            if (worldJob.Index >= worldJob.Items.Count)
            {
                worldJob = null;
                EditorApplication.update -= StepWorld;
                SceneView.RepaintAll();
                Repaint();
                return;
            }
            var (entry, strategy) = worldJob.Items[worldJob.Index];
            try
            {
                WorldRow row = GenerateWorld(entry, strategy, worldRows.Count);
                worldRows.Add(row);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                worldRows.Add(new WorldRow { method = entry.Name, strategy = StrategyShort(strategy), status = "Error", message = ex.Message, mapNote = ex.Message });
            }
            if (worldJob != null) worldJob.Index++;
            Repaint();
        }

        private WorldRow GenerateWorld(ChunkSolverRegistry.Entry entry, SeamStrategy strategy, int index)
        {
            ChunkWorldSpec spec = worldJob.Spec;
            bool multiPass = strategy == SeamStrategy.MultiPassBlocks;
            var row = new WorldRow { method = entry.Name, strategy = StrategyShort(strategy), multiPass = multiPass };
            float tile = tileset.tileSize;
            Vector3 origin = new Vector3(index * (worldChunks.x * size.x + gapTiles) * tile, 0, 0);
            row.labelPosition = origin + new Vector3(worldChunks.x * size.x * tile * 0.5f, (size.y + 1.5f) * tile, -tile);

            if (multiPass && !MultiPassBlockWorld.CanUse(spec, out string notMultiPass))
            {
                row.status = "Unsupported"; row.message = row.mapNote = notMultiPass;
                return row;
            }
            WorldResult w;
            using (IChunkBatchSolver solver = entry.Create(shaders, false))
            {
                WfcProblem sample = multiPass ? new MultiPassBlockWorld(spec).SampleProblem() : spec.BuildProblem(new ChunkCoord(0, 0), _ => null);
                if (!solver.CanSolve(sample, out string why))
                {
                    row.status = "Unsupported"; row.message = row.mapNote = why;
                    return row;
                }
                var budget = new SolveBudget { MaxSeconds = maxSeconds, MaxAttempts = maxAttempts, Cancellation = worldJob.Cancel.Token };
                w = multiPass
                    ? ChunkWorldGenerator.GenerateGridMultiPass(spec, solver, worldChunks.x, worldChunks.y, budget)
                    : ChunkWorldGenerator.GenerateGrid(spec, solver, worldChunks.x, worldChunks.y, budget);
            }

            row.status = "Done";
            row.chunks = worldChunks.x * worldChunks.y;
            row.failed = w.FailedChunks;
            row.unsatisfiable = w.UnsatisfiableChunks;
            row.seamsValid = w.Validation.AdjacencyViolations == 0 && w.Validation.BoundaryViolations == 0;
            row.totalMs = w.TotalMs;
            row.mainMs = w.MainThreadMs;
            row.batches = w.Batches;
            row.dispatches = w.GpuDispatches;
            if (multiPass)
            {
                MultiPassStats s = w.MultiPass;
                row.blocks = string.Join(" / ", s.Blocks);
                row.failedBlocks = s.TotalFailed;
                row.backgroundColumns = w.BackgroundColumns;
                row.redo = s.CellsSolved / (double)Math.Max(1, (long)(row.chunks - row.failed) * spec.CellsPerChunk);
            }
            row.message = w.Validation.ToString();
            string line = $"[Lab] world {row.Key} {worldHeader}: {row.chunks - row.failed}/{row.chunks} chunks, seams {(row.seamsValid ? "valid" : "INVALID")}, " +
                          $"{row.totalMs:F0} ms" + (multiPass ? $", blocks {row.blocks}, failed blocks {row.failedBlocks}, background columns {row.backgroundColumns}" : "");
            if (row.Ok) Debug.Log(line); else Debug.LogWarning(line);

            if (!showMaps) return row;
            var (problem, tiles) = spec.Assemble(worldChunks.x, worldChunks.y, w.TilesOf);
            if (problem.CellCount > maxShownCells) { row.mapNote = $"not shown: {problem.CellCount:N0} cells > {maxShownCells:N0} (Max cells shown)"; return row; }
            GameObject holder = NewHolder(WorldsGroup, row.Key, origin);
            MapPresenter.Present(problem, tiles, tile, holder.transform, HiddenTiles(worldJob.Tables));
            if (row.failed > 0) row.mapNote = $"{row.failed} failed chunks left empty";
            MarkDontSave(holder);
            return row;
        }

        // ------------------------------------------------------------------ Scene

        private const string MapsGroup = "Maps", WorldsGroup = "Worlds";

        private static GameObject FindRoot(bool create)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (GameObject go in scene.GetRootGameObjects())
                if (go.name == RootName) return go;
            if (!create) return null;
            return new GameObject(RootName) { hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild };
        }

        private static GameObject FindChild(string group, string name)
        {
            Transform t = FindRoot(false)?.transform.Find(group)?.Find(name);
            return t == null ? null : t.gameObject;
        }

        private static GameObject NewHolder(string group, string name, Vector3 origin)
        {
            Transform root = FindRoot(true).transform;
            Transform g = root.Find(group);
            if (g == null)
            {
                g = new GameObject(group).transform;
                g.SetParent(root, false);
            }
            var holder = new GameObject(name);
            holder.transform.SetParent(g, false);
            holder.transform.localPosition = origin;
            return holder;
        }

        private static void MarkDontSave(GameObject holder)
        {
            foreach (Transform t in holder.transform.root.GetComponentsInChildren<Transform>(true))
                t.gameObject.hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
        }

        private void ClearScene()
        {
            GameObject root = FindRoot(false);
            if (root != null) DestroyImmediate(root);
            SceneView.RepaintAll();
        }

        private static void Frame(GameObject map)
        {
            Selection.activeGameObject = map;
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null) view.FrameSelected();
        }

        private void DrawSceneLabels(SceneView view)
        {
            if (FindRoot(false) == null) return;
            var style = new GUIStyle(EditorStyles.whiteBoldLabel) { fontSize = 13, alignment = TextAnchor.MiddleCenter };
            foreach (Row r in rows)
            {
                if (FindChild(MapsGroup, r.variant) == null) continue;
                style.normal.textColor = r.successes == r.runs ? Color.white : new Color(1f, 0.55f, 0.2f);
                Handles.Label(r.labelPosition, $"{r.variant}\n{(r.successes > 0 ? $"{r.medianMs:F1} ms" : r.status)}", style);
            }
            foreach (WorldRow r in worldRows)
            {
                if (FindChild(WorldsGroup, r.Key) == null) continue;
                style.normal.textColor = r.Ok ? Color.white : new Color(1f, 0.55f, 0.2f);
                Handles.Label(r.labelPosition, $"{r.method}\n{r.strategy} · {r.totalMs:F0} ms · {r.chunks - r.failed}/{r.chunks} chunks", style);
            }
        }
    }
}
