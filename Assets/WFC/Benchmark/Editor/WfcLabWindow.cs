using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC3DMapGenerator;

namespace WFC.Benchmark.Editor
{
    /// <summary>
    /// WFC Lab (Window > WFC > Lab): run one or more variants on the same problem and seeds inside the Editor, see their
    /// maps side by side in the Scene view with a stats table, and run a benchmark suite and read its summary.
    /// Development numbers only (Mono, Editor overhead); official numbers come from the IL2CPP runner build (ADR-002).
    /// Generated maps are never saved with the scene.
    /// </summary>
    public sealed class WfcLabWindow : EditorWindow
    {
        public const string RootName = "WFC Lab";
        private const uint WarmupSeed = 0x80000000u; // same range as BenchmarkSuite.WarmupSeeds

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

        // Problem
        [SerializeField] private Tileset tileset;
        [SerializeField] private string floorTile = "SOLID";
        [SerializeField] private string ceilingTile = "EMPTY";
        [SerializeField] private Vector3Int size = new Vector3Int(16, 8, 16);
        // Runs
        [SerializeField] private int seed = 1;
        [SerializeField] private bool randomSeed;
        [SerializeField] private int runsPerVariant = 1;
        [SerializeField] private bool warmup = true;
        [SerializeField] private float maxSeconds = 30f;
        [SerializeField] private int maxAttempts = 1000;
        [SerializeField] private List<string> selected = new List<string> { "CPU-Bitmask-AC3" };
        // Display
        [SerializeField] private bool showMaps = true;
        [SerializeField] private bool showBoundary;
        [SerializeField] private int maxShownCells = 65536;
        [SerializeField] private float gapTiles = 4;
        // Results
        [SerializeField] private List<Row> rows = new List<Row>();
        [SerializeField] private string resultsHeader = "";
        // Suite
        [SerializeField] private BenchmarkSuite suite;
        [SerializeField] private Vector2Int worldChunks = new Vector2Int(4, 4);
        [SerializeField] private int chunkMethod = 1;
        [SerializeField] private WFC.Solvers.Chunks.SeamStrategy seamStrategy = WFC.Solvers.Chunks.SeamStrategy.MultiPassBlocks;
        [SerializeField] private string worldReport = "";
        [SerializeField] private string summaryFolder = "";

        private GpuShaders shaders;
        private Vector2 scroll, resultsScroll, summaryScroll;
        private List<string[]> summary;
        private string summaryLoadedFrom, lastSeenRun;

        // Running job (not serialized: a domain reload cancels it).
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

        [MenuItem("Window/WFC/Lab")]
        public static void Open() => GetWindow<WfcLabWindow>("WFC Lab");

        private const float VariantColumnWidth = 230f;

        private void OnEnable()
        {
            if (tileset == null) tileset = Resources.Load<Tileset>("Tilesets/Mercum");
            shaders = BenchmarkSuiteEditor.DefaultShaders();
            minSize = new Vector2(340, 300);
            SceneView.duringSceneGui += DrawSceneLabels;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawSceneLabels;
            StopJob();
        }

        // ------------------------------------------------------------------ GUI

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            DrawProblem();
            EditorGUILayout.Space();
            DrawVariants();
            EditorGUILayout.Space();
            DrawRunControls();
            EditorGUILayout.Space();
            DrawResults();
            EditorGUILayout.Space(12);
            DrawChunkWorld();
            EditorGUILayout.Space(12);
            DrawSuite();
            EditorGUILayout.EndScrollView();
        }

        private void DrawProblem()
        {
            EditorGUILayout.LabelField("Problem", EditorStyles.boldLabel);
            tileset = (Tileset)EditorGUILayout.ObjectField("Tileset", tileset, typeof(Tileset), false);
            floorTile = EditorGUILayout.TextField("Floor tile", floorTile);
            ceilingTile = EditorGUILayout.TextField("Ceiling tile", ceilingTile);
            size = EditorGUILayout.Vector3IntField("Size (X, Y, Z)", size);
            size = Vector3Int.Max(size, Vector3Int.one);
            int cells = size.x * size.y * size.z;
            EditorGUILayout.LabelField(" ", $"{cells:N0} cells");

            randomSeed = EditorGUILayout.Toggle(new GUIContent("Random seed", "Pick a new seed on every Generate (shown below)."), randomSeed);
            using (new EditorGUI.DisabledScope(randomSeed))
                seed = EditorGUILayout.IntField("Seed", seed);
            runsPerVariant = Mathf.Max(1, EditorGUILayout.IntField(new GUIContent("Runs per variant",
                "Seeds seed .. seed + runs - 1, the same for every variant. The map shown is the first seed's."), runsPerVariant));
            warmup = EditorGUILayout.Toggle(new GUIContent("Warm-up run",
                "One untimed run per variant first (JIT, shader compilation, buffer allocation), like the benchmark."), warmup);
            maxSeconds = EditorGUILayout.FloatField("Budget: seconds", maxSeconds);
            maxAttempts = EditorGUILayout.IntField("Budget: attempts", maxAttempts);
        }

        private void DrawVariants()
        {
            EditorGUILayout.LabelField("Variants", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("All")) selected = SolverRegistry.All.Select(e => e.Name).ToList();
                if (GUILayout.Button("CPU")) selected = SolverRegistry.All.Where(e => !e.UsesGpu).Select(e => e.Name).ToList();
                if (GUILayout.Button("GPU")) selected = SolverRegistry.All.Where(e => e.UsesGpu).Select(e => e.Name).ToList();
                if (GUILayout.Button("None")) selected.Clear();
            }
            // Families (ADR-012) as blocks, in registry order, flowing down as many columns as fit the window.
            var families = SolverRegistry.All.GroupBy(e => e.Family).ToList();
            int lines = families.Sum(f => f.Count() + 1);
            int columns = Mathf.Clamp((int)((position.width - 20) / VariantColumnWidth), 1, families.Count);
            int perColumn = (lines + columns - 1) / columns;
            int next = 0;
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int col = 0; col < columns && next < families.Count; col++)
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(VariantColumnWidth)))
                    {
                        int used = 0;
                        while (next < families.Count && (used == 0 || used + families[next].Count() + 1 <= perColumn || col == columns - 1))
                        {
                            var family = families[next++];
                            used += family.Count() + 1;
                            var names = family.Select(e => e.Name).ToList();
                            bool allOn = names.All(selected.Contains);
                            // Header toggles the whole family.
                            if (GUILayout.Button(family.Key, EditorStyles.miniBoldLabel, GUILayout.Width(VariantColumnWidth - 4)))
                            {
                                selected.RemoveAll(names.Contains);
                                if (!allOn) selected.AddRange(names);
                            }
                            foreach (string n in names)
                            {
                                bool on = selected.Contains(n);
                                bool now = EditorGUILayout.ToggleLeft(n, on, GUILayout.Width(VariantColumnWidth - 4));
                                if (now && !on) selected.Add(n);
                                if (!now && on) selected.Remove(n);
                            }
                        }
                    }
                }
                GUILayout.FlexibleSpace();
            }
            int cells = size.x * size.y * size.z;
            if (cells > 20000 && (selected.Contains("CPU-List") || selected.Contains("CPU-Bitmask")))
                EditorGUILayout.HelpBox("CPU-List / CPU-Bitmask are O(N²): at this size they may take until the budget.", MessageType.Info);
        }

        private void DrawRunControls()
        {
            EditorGUILayout.LabelField("Display", EditorStyles.boldLabel);
            showMaps = EditorGUILayout.Toggle("Show maps in scene", showMaps);
            using (new EditorGUI.DisabledScope(!showMaps))
            {
                showBoundary = EditorGUILayout.Toggle("Show floor/ceiling tiles", showBoundary);
                maxShownCells = EditorGUILayout.IntField(new GUIContent("Max cells shown",
                    "Larger maps are solved and measured but not instantiated (one GameObject per cell)."), maxShownCells);
                gapTiles = EditorGUILayout.FloatField("Gap between maps (tiles)", gapTiles);
            }

            EditorGUILayout.Space();
            if (job != null)
            {
                Rect r = EditorGUILayout.GetControlRect(false, 20);
                EditorGUI.ProgressBar(r, job.Total == 0 ? 0 : (float)job.Done / job.Total,
                    $"{job.Done}/{job.Total}  {job.Variants[Math.Min(job.VariantIndex, job.Variants.Count - 1)]}");
                if (GUILayout.Button("Cancel")) StopJob();
                return;
            }

            bool ready = tileset != null && selected.Count > 0 && !EditorApplication.isPlaying && !BenchmarkSuiteEditor.IsRunning;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!ready))
                    if (GUILayout.Button(selected.Count == 1 ? "Generate" : $"Generate and compare {selected.Count} variants", GUILayout.Height(28)))
                        StartJob();
                if (GUILayout.Button("Clear maps", GUILayout.Height(28), GUILayout.MaxWidth(90))) ClearMaps();
            }
            if (EditorApplication.isPlaying) EditorGUILayout.HelpBox("Leave Play Mode to use the Lab.", MessageType.Info);
        }

        private void DrawResults()
        {
            if (rows.Count == 0) return;
            EditorGUILayout.LabelField("Results", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(resultsHeader, EditorStyles.wordWrappedMiniLabel);
            int noteLines = rows.Count(r => !string.IsNullOrEmpty(r.mapNote) || (r.successes < r.runs && !string.IsNullOrEmpty(r.validation)));
            resultsScroll = BeginTable(resultsScroll, rows.Count, noteLines);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                Header("Variant", 150); Header("Status", 110); Header("OK", 40); Header("Median ms", 75); Header("Min–max ms", 100);
                Header("Setup / solve / readback (1st)", 190); Header("Attempts", 60); Header("Retries", 55); Header("Contrad.", 60);
                Header("Dispatches", 70); Header("Syncs", 45); Header("", 50);
            }
            foreach (Row r in rows)
            {
                bool bad = r.successes < r.runs;
                var style = bad ? WarnLabel : EditorStyles.label;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(r.variant, style, GUILayout.Width(150));
                    GUILayout.Label(new GUIContent(r.status, r.message + (string.IsNullOrEmpty(r.validation) ? "" : "\n" + r.validation)), style, GUILayout.Width(110));
                    GUILayout.Label($"{r.successes}/{r.runs}", style, GUILayout.Width(40));
                    GUILayout.Label(r.successes > 0 ? r.medianMs.ToString("F1") : "–", GUILayout.Width(75));
                    GUILayout.Label(r.successes > 1 ? $"{r.minMs:F1}–{r.maxMs:F1}" : "", GUILayout.Width(100));
                    GUILayout.Label($"{r.setupMs:F1} / {r.solveMs:F1} / {r.readbackMs:F1}", GUILayout.Width(190));
                    GUILayout.Label(r.attempts.ToString(), GUILayout.Width(60));
                    GUILayout.Label(r.retries.ToString(), GUILayout.Width(55));
                    GUILayout.Label(r.contradictions.ToString(), GUILayout.Width(60));
                    GUILayout.Label(r.dispatches.ToString(), GUILayout.Width(70));
                    GUILayout.Label(r.syncs.ToString(), GUILayout.Width(45));
                    GameObject map = FindMap(r.variant);
                    using (new EditorGUI.DisabledScope(map == null))
                        if (GUILayout.Button(new GUIContent("Frame", r.mapNote), GUILayout.Width(50))) Frame(map);
                }
                if (!string.IsNullOrEmpty(r.mapNote) || (bad && !string.IsNullOrEmpty(r.validation)))
                    GUILayout.Label("   " + r.mapNote + (bad ? "  " + FirstLine(r.validation) : ""), EditorStyles.miniLabel);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField("1st = first measured seed. Hover a status for its message. Editor/Mono numbers: development only.",
                EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>Design 002: a chunked world with the Lab's tileset and seed; chunk size = the Lab's size.</summary>
        private void DrawChunkWorld()
        {
            EditorGUILayout.LabelField("Chunk world (design 002)", EditorStyles.boldLabel);
            worldChunks = Vector2Int.Max(EditorGUILayout.Vector2IntField("World (chunks X, Z)", worldChunks), Vector2Int.one);
            string[] names = ChunkSolverRegistry.All.Select(e => e.Name).ToArray();
            chunkMethod = EditorGUILayout.Popup("Method", Mathf.Clamp(chunkMethod, 0, names.Length - 1), names);
            seamStrategy = (WFC.Solvers.Chunks.SeamStrategy)EditorGUILayout.EnumPopup(new GUIContent("Seams", "Design 003: ADR-013 neighbour edges or multiPass blocks (needs even chunk X/Z)."), seamStrategy);
            using (new EditorGUI.DisabledScope(job != null || tileset == null))
                if (GUILayout.Button("Generate world")) GenerateWorld(ChunkSolverRegistry.All[chunkMethod]);
            if (!string.IsNullOrEmpty(worldReport)) EditorGUILayout.HelpBox(worldReport, MessageType.None);
        }

        private void GenerateWorld(ChunkSolverRegistry.Entry entry)
        {
            TileTables tables = TileTables.Build(tileset, BenchmarkRun.FindTile(tileset, floorTile), BenchmarkRun.FindTile(tileset, ceilingTile));
            var spec = new WFC.Solvers.Chunks.ChunkWorldSpec(tables, size.x, size.y, size.z, unchecked((uint)seed));
            WFC.Solvers.Chunks.WorldResult w;
            bool multiPass = seamStrategy == WFC.Solvers.Chunks.SeamStrategy.MultiPassBlocks;
            if (multiPass && !WFC.Solvers.Chunks.MultiPassBlockWorld.CanUse(spec, out string notMultiPass)) { worldReport = "Unsupported: " + notMultiPass; return; }
            using (var solver = entry.Create(shaders, false))
            {
                WfcProblem sample = multiPass ? new WFC.Solvers.Chunks.MultiPassBlockWorld(spec).SampleProblem() : spec.BuildProblem(new WFC.Solvers.Chunks.ChunkCoord(0, 0), _ => null);
                if (!solver.CanSolve(sample, out string why)) { worldReport = "Unsupported: " + why; return; }
                var budget = new SolveBudget { MaxSeconds = maxSeconds, MaxAttempts = maxAttempts };
                w = multiPass
                    ? WFC.Solvers.Chunks.ChunkWorldGenerator.GenerateGridMultiPass(spec, solver, worldChunks.x, worldChunks.y, budget)
                    : WFC.Solvers.Chunks.ChunkWorldGenerator.GenerateGrid(spec, solver, worldChunks.x, worldChunks.y, budget);
            }
            int count = worldChunks.x * worldChunks.y;
            worldReport = $"{entry.Name}: {count} chunks in {w.Batches} batches, {w.TotalMs:F1} ms ({count / w.TotalMs * 1000:F0} chunks/s), " +
                          $"failed {w.FailedChunks} (unsatisfiable {w.UnsatisfiableChunks}), seams " +
                          $"{(w.Validation.AdjacencyViolations == 0 && w.Validation.BoundaryViolations == 0 ? "valid" : "INVALID")}" +
                          (multiPass
                              ? $"; multi-pass: blocks {string.Join("/", w.MultiPass.Blocks)}, failed {w.MultiPass.TotalFailed}, background columns {w.BackgroundColumns}"
                              : w.BatchLog.Count > 0 ? $"; wave 1: {w.BatchLog[0].Chunks} chunks in {w.BatchLog[0].Ms:F1} ms" : "");
            if (!showMaps) return;
            var (problem, tiles) = spec.Assemble(worldChunks.x, worldChunks.y, w.TilesOf);
            if (problem.CellCount > maxShownCells) { worldReport += $"\nnot shown: {problem.CellCount:N0} cells > Max cells shown"; return; }
            ClearMaps();
            GameObject root = FindRoot(true);
            var holder = new GameObject("World " + entry.Name);
            holder.transform.SetParent(root.transform, false);
            var skip = new HashSet<int>();
            if (!showBoundary)
            {
                if (tables.FloorTile >= 0) skip.Add(tables.FloorTile);
                if (tables.CeilingTile >= 0) skip.Add(tables.CeilingTile);
            }
            MapPresenter.Present(problem, tiles, tileset.tileSize, holder.transform, skip);
            foreach (Transform t in holder.GetComponentsInChildren<Transform>(true))
                t.gameObject.hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
            Frame(holder);
        }

        private void DrawSuite()
        {
            EditorGUILayout.LabelField("Benchmark suite", EditorStyles.boldLabel);
            suite = (BenchmarkSuite)EditorGUILayout.ObjectField("Suite", suite, typeof(BenchmarkSuite), false);
            if (suite != null)
            {
                List<string> errors = BenchmarkRun.Check(suite);
                EditorGUILayout.LabelField(" ", $"{suite.TotalRuns():N0} runs (warm-ups included)");
                foreach (string e in errors) EditorGUILayout.HelpBox(e, MessageType.Error);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(errors.Count > 0 || job != null || BenchmarkSuiteEditor.IsRunning || EditorApplication.isPlaying))
                        if (GUILayout.Button("Run suite in Editor")) BenchmarkSuiteEditor.StartEditorRun(suite);
                    if (GUILayout.Button("Select asset", GUILayout.Width(90))) Selection.activeObject = suite;
                }
            }
            if (BenchmarkSuiteEditor.IsRunning) EditorGUILayout.HelpBox("Suite running (progress bar; Cancel stops it).", MessageType.Info);

            // Show the summary of the last run (or any chosen results folder).
            if (BenchmarkSuiteEditor.LastOutputDirectory != lastSeenRun)
            {
                lastSeenRun = BenchmarkSuiteEditor.LastOutputDirectory;
                if (!string.IsNullOrEmpty(lastSeenRun)) { summaryFolder = lastSeenRun; summaryLoadedFrom = null; }
            }
            EditorGUILayout.LabelField("Results folder", string.IsNullOrEmpty(summaryFolder) ? "–" : Path.GetFileName(summaryFolder));
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Choose…", GUILayout.Width(70)))
                {
                    string start = Directory.Exists(BenchmarkRun.ResolveOutputRoot("BenchmarkResults")) ? BenchmarkRun.ResolveOutputRoot("BenchmarkResults") : "";
                    string f = EditorUtility.OpenFolderPanel("Benchmark results folder", start, "");
                    if (!string.IsNullOrEmpty(f)) { summaryFolder = f; summaryLoadedFrom = null; }
                }
                using (new EditorGUI.DisabledScope(!Directory.Exists(summaryFolder ?? "")))
                    if (GUILayout.Button("Open", GUILayout.Width(50))) EditorUtility.RevealInFinder(Path.Combine(summaryFolder, "runs.csv"));
            }
            if (summaryLoadedFrom != summaryFolder) LoadSummary();
            if (summary == null || summary.Count < 2) return;

            string[] head = summary[0];
            summaryScroll = BeginTable(summaryScroll, summary.Count - 1, 0);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                foreach (string h in head) Header(h, ColumnWidth(h));
            for (int i = 1; i < summary.Count; i++)
                using (new EditorGUILayout.HorizontalScope())
                    for (int c = 0; c < head.Length && c < summary[i].Length; c++)
                        GUILayout.Label(summary[i][c], GUILayout.Width(ColumnWidth(head[c])));
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField("summary.csv: medians over successful measured runs. Statistics: Tools/benchmark/aggregate.py.",
                EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>
        /// Horizontal-only scroll area sized to its rows, so a wide table scrolls sideways instead of widening the window's
        /// layout (which squeezes or clips every other control). Close with EndScrollView.
        /// </summary>
        private static Vector2 BeginTable(Vector2 pos, int rows, int noteLines)
        {
            float line = EditorGUIUtility.singleLineHeight + 3;
            float height = 22 + rows * line + noteLines * 14 + 16; // toolbar header + rows + notes + scrollbar
            return EditorGUILayout.BeginScrollView(pos, false, false, GUI.skin.horizontalScrollbar, GUIStyle.none, GUIStyle.none,
                GUILayout.Height(height));
        }

        private static string FirstLine(string s) => s == null ? "" : s.Split('\n')[0];

        private static float ColumnWidth(string h) => h == "variant" ? 150 : h == "tileset" ? 70 : h.Length <= 2 ? 32 : 90;

        private void LoadSummary()
        {
            summaryLoadedFrom = summaryFolder;
            summary = null;
            string path = string.IsNullOrEmpty(summaryFolder) ? null : Path.Combine(summaryFolder, "summary.csv");
            if (path == null || !File.Exists(path)) return;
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

        private static GUIStyle warnLabel;
        private static GUIStyle WarnLabel => warnLabel ??= new GUIStyle(EditorStyles.label) { normal = { textColor = new Color(1f, 0.55f, 0.2f) } };

        private static void Header(string text, float width) => GUILayout.Label(text, EditorStyles.miniBoldLabel, GUILayout.Width(width));

        // ------------------------------------------------------------------ Running

        private void StartJob()
        {
            if (randomSeed) seed = UnityEngine.Random.Range(1, int.MaxValue - runsPerVariant);
            TileTables tables;
            try
            {
                tables = TileTables.Build(tileset, BenchmarkRun.FindTile(tileset, floorTile), BenchmarkRun.FindTile(tileset, ceilingTile));
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                return;
            }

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
            ClearMaps();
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
            try
            {
                StepOnce();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                StopJob();
            }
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

        // ------------------------------------------------------------------ Scene

        private static GameObject FindRoot(bool create)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (GameObject go in scene.GetRootGameObjects())
                if (go.name == RootName) return go;
            if (!create) return null;
            var root = new GameObject(RootName) { hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild };
            return root;
        }

        private static GameObject FindMap(string variant)
        {
            Transform t = FindRoot(false)?.transform.Find(variant);
            return t == null ? null : t.gameObject;
        }

        private void PresentMap(Row row, int index)
        {
            float tile = tileset.tileSize;
            Vector3 origin = new Vector3(index * (size.x + gapTiles) * tile, 0, 0);
            row.labelPosition = origin + new Vector3(size.x * tile * 0.5f, (size.y + 1.5f) * tile, -tile);

            int cells = size.x * size.y * size.z;
            if (job.ShownMap == null) { row.mapNote = "no map returned"; return; }
            if (cells > maxShownCells) { row.mapNote = $"not shown: {cells:N0} cells > {maxShownCells:N0} (Max cells shown)"; return; }

            GameObject root = FindRoot(true);
            var holder = new GameObject(row.variant);
            holder.transform.SetParent(root.transform, false);
            holder.transform.localPosition = origin;
            var skip = new HashSet<int>();
            if (!showBoundary)
            {
                if (job.Tables.FloorTile >= 0) skip.Add(job.Tables.FloorTile);
                if (job.Tables.CeilingTile >= 0) skip.Add(job.Tables.CeilingTile);
            }
            MapPresenter.Present(job.Problem, job.ShownMap, tile, holder.transform, skip);
            int unassigned = job.ShownMap.Count(t => t < 0);
            if (unassigned > 0) row.mapNote = $"{unassigned:N0} undecided cells left empty";
            foreach (Transform t in holder.GetComponentsInChildren<Transform>(true))
                t.gameObject.hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
        }

        private void ClearMaps()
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
            if (rows.Count == 0 || FindRoot(false) == null) return;
            var style = new GUIStyle(EditorStyles.whiteBoldLabel) { fontSize = 13, alignment = TextAnchor.MiddleCenter };
            foreach (Row r in rows)
            {
                if (FindMap(r.variant) == null) continue;
                style.normal.textColor = r.successes == r.runs ? Color.white : new Color(1f, 0.55f, 0.2f);
                string ms = r.successes > 0 ? $"{r.medianMs:F1} ms" : r.status;
                Handles.Label(r.labelPosition, $"{r.variant}\n{ms}", style);
            }
        }
    }
}
