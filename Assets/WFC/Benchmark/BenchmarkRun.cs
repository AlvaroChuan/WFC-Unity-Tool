using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;
using WFC.Core;
using WFC3DMapGenerator;

namespace WFC.Benchmark
{
    /// <summary>
    /// Executes a <see cref="BenchmarkSuite"/> (design 001 step 7). Order: tileset → grid size → variant → warm-up seeds →
    /// measured seeds; one solver instance per configuration. Timing comes from the solvers' RunStats; validation, GC
    /// and file writing happen outside the timed region. <see cref="Steps"/> performs one solver call per MoveNext, so an
    /// Editor progress bar or a player coroutine can drive it; <see cref="RunToEnd"/> drives it synchronously.
    /// </summary>
    public sealed class BenchmarkRun
    {
        /// <summary>Status of a run not executed because of the early-stop rule (ADR-009).</summary>
        public const string SkippedStatus = "Skipped";

        public BenchmarkSuite Suite { get; }
        public string ExperimentId { get; }
        public string OutputDirectory { get; }
        public int TotalRuns { get; }
        public int CompletedRuns { get; private set; }
        public string Current { get; private set; } = "";
        public bool Finished { get; private set; }
        public bool Cancelled => cancellation.IsCancellationRequested;

        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();

        /// <param name="outputRoot">Folder that receives the experiment folder; null = the suite's output folder.</param>
        public BenchmarkRun(BenchmarkSuite suite, string outputRoot = null)
        {
            Suite = suite ? suite : throw new ArgumentNullException(nameof(suite));
            ExperimentId = $"{suite.name}_{DateTime.Now:yyyyMMdd_HHmmss}";
            OutputDirectory = Path.Combine(outputRoot ?? ResolveOutputRoot(suite.outputFolder), ExperimentId);
            TotalRuns = suite.TotalRuns();
        }

        public void Cancel() => cancellation.Cancel();

        /// <summary>Relative folders: project root in the Editor, the executable's folder in a player.</summary>
        public static string ResolveOutputRoot(string folder)
        {
            if (string.IsNullOrEmpty(folder)) folder = "BenchmarkResults";
            if (Path.IsPathRooted(folder)) return folder;
            string baseDir = Application.isEditor
                ? Directory.GetCurrentDirectory()
                : Path.GetDirectoryName(Application.dataPath) ?? Application.persistentDataPath;
            return Path.GetFullPath(Path.Combine(baseDir, folder));
        }

        /// <summary>Checks the suite before anything runs; returns the problems found (empty = OK).</summary>
        public static List<string> Check(BenchmarkSuite suite)
        {
            var errors = new List<string>();
            if (!suite.EnabledTilesets().Any()) errors.Add("No enabled tileset.");
            if (suite.gridSizes.Count == 0) errors.Add("No grid size.");
            if (suite.gridSizes.Any(g => g.x < 1 || g.y < 1 || g.z < 1)) errors.Add("Grid sizes must be >= 1 in every dimension.");
            if (!suite.EnabledVariants().Any()) errors.Add("No enabled variant.");
            foreach (string v in suite.EnabledVariants())
                if (SolverRegistry.Find(v) == null) errors.Add($"Unknown variant '{v}'.");
            if (suite.Seeds().Length == 0) errors.Add("No seeds.");
            if (suite.stopAfterBudgetHits < 0) errors.Add("stopAfterBudgetHits must be >= 0 (0 = off).");
            foreach (var t in suite.EnabledTilesets())
            {
                if (FindTile(t.tileset, t.floorTile) == null && !string.IsNullOrEmpty(t.floorTile))
                    errors.Add($"{t.tileset.name}: floor tile '{t.floorTile}' not found.");
                if (FindTile(t.tileset, t.ceilingTile) == null && !string.IsNullOrEmpty(t.ceilingTile))
                    errors.Add($"{t.tileset.name}: ceiling tile '{t.ceilingTile}' not found.");
            }
            return errors;
        }

        /// <summary>Tile of the tileset whose prefab is named <paramref name="name"/>; null if empty or absent.</summary>
        public static Tile3D FindTile(Tileset ts, string name) =>
            string.IsNullOrEmpty(name) ? null : ts.tiles.FirstOrDefault(t => t != null && t.gameObject.name == name);

        /// <summary>Run everything synchronously (tests, batch mode).</summary>
        public void RunToEnd()
        {
            var e = Steps();
            while (e.MoveNext()) { }
        }

        public IEnumerator<string> Steps()
        {
            List<string> errors = Check(Suite);
            if (errors.Count > 0) throw new InvalidOperationException("Benchmark suite is not valid:\n" + string.Join("\n", errors));

            uint[] seeds = Suite.Seeds(), warmups = Suite.WarmupSeeds();
            EnvironmentInfo env = EnvironmentInfo.Capture(Suite, ExperimentId);
            int runId = 0;

            using (var writer = new ResultWriter(OutputDirectory, Suite.writeTileCounts))
            {
                writer.WriteEnvironment(env); // written first, so a crashed run still has its context

                foreach (var ts in Suite.EnabledTilesets())
                {
                    var prepClock = Stopwatch.StartNew();
                    TileTables tables = TileTables.Build(ts.tileset, FindTile(ts.tileset, ts.floorTile), FindTile(ts.tileset, ts.ceilingTile));
                    double prepMs = prepClock.Elapsed.TotalMilliseconds;
                    writer.WriteTileset(ts.tileset.name, tables, prepMs);

                    foreach (Vector3Int size in Suite.gridSizes)
                    {
                        var problem = new WfcProblem(tables, size.x, size.y, size.z);
                        foreach (string variant in Suite.EnabledVariants())
                        {
                            SolverRegistry.Entry entry = SolverRegistry.Find(variant);
                            IWfcSolver solver = entry.Create(Suite.shaders);
                            try
                            {
                                var template = new RunRecord
                                {
                                    Tileset = ts.tileset.name, TileCount = tables.TileCount, Size = size,
                                    Variant = variant, UsesGpu = entry.UsesGpu, PrepMs = prepMs,
                                };

                                if (!solver.CanSolve(problem, out string reason))
                                {
                                    var r = Clone(template, runId++, false, -1, null);
                                    r.Status = nameof(SolveStatus.Unsupported);
                                    r.Message = reason;
                                    writer.WriteRun(r, null, tables.TileCount);
                                    CompletedRuns += warmups.Length + seeds.Length;
                                    Current = $"{variant} {ts.tileset.name} {problem}: unsupported ({reason})";
                                    yield return Current;
                                    continue;
                                }

                                // ADR-009: k consecutive budget hits (warm-ups included) skip the configuration's remaining runs.
                                int budgetHits = 0;
                                string skipReason = null;
                                for (int pass = 0; pass < 2; pass++)
                                {
                                    bool warm = pass == 0;
                                    uint[] list = warm ? warmups : seeds;
                                    for (int i = 0; i < list.Length; i++)
                                    {
                                        if (Cancelled) break;
                                        RunRecord r = Clone(template, runId++, warm, i, list[i]);
                                        if (skipReason != null)
                                        {
                                            r.Status = SkippedStatus;
                                            r.Message = skipReason;
                                            writer.WriteRun(r, null, tables.TileCount);
                                            CompletedRuns++;
                                            continue; // no solver call, so no step
                                        }
                                        Current = $"{variant} {ts.tileset.name} {problem} {(warm ? "warm-up" : "seed")} {list[i]}";
                                        int[] tileIds = Measure(ref solver, entry, problem, list[i], r);
                                        writer.WriteRun(r, tileIds, tables.TileCount);
                                        CompletedRuns++;
                                        budgetHits = r.Status == nameof(SolveStatus.BudgetExhausted) ? budgetHits + 1 : 0;
                                        if (Suite.stopAfterBudgetHits > 0 && budgetHits >= Suite.stopAfterBudgetHits)
                                            skipReason = $"early stop: {budgetHits} consecutive budget hits";
                                        yield return Current;
                                    }
                                }
                            }
                            finally
                            {
                                solver.Dispose();
                            }
                            if (Cancelled) break;
                        }
                        if (Cancelled) break;
                    }
                    if (Cancelled) break;
                }

                env.finishedUtc = DateTime.UtcNow.ToString("o");
                env.completed = !Cancelled;
                writer.WriteEnvironment(env);
                writer.WriteSummary();
            }
            Finished = true;
        }

        private int[] Measure(ref IWfcSolver solver, SolverRegistry.Entry entry, WfcProblem problem, uint seed, RunRecord r)
        {
            // Outside the timed region: settle the managed heap so one run's garbage is not collected inside the next.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long before = GC.GetTotalMemory(false);

            var budget = new SolveBudget { MaxSeconds = Suite.maxSeconds, MaxAttempts = Suite.maxAttempts, Cancellation = cancellation.Token };
            WfcResult result;
            try
            {
                result = solver.Solve(problem, seed, budget);
            }
            catch (Exception ex)
            {
                // A throwing solver may be left in any state: replace it for the next run.
                solver.Dispose();
                solver = entry.Create(Suite.shaders);
                r.Status = "Error";
                r.Message = ex.GetType().Name + ": " + ex.Message;
                r.Stats = new RunStats();
                return null;
            }

            r.ManagedDeltaBytes = GC.GetTotalMemory(false) - before;
            r.Status = result.Status.ToString();
            r.Message = result.Message;
            r.Stats = result.Stats;
            if (result.TileIds != null)
            {
                r.Validation = WfcValidator.Validate(problem, result.TileIds);
                r.Valid = r.Validation.IsValid;
            }
            return result.TileIds;
        }

        private static RunRecord Clone(RunRecord t, int runId, bool warmup, int index, uint? seed) => new RunRecord
        {
            RunId = runId, Tileset = t.Tileset, TileCount = t.TileCount, Size = t.Size, Variant = t.Variant,
            UsesGpu = t.UsesGpu, PrepMs = t.PrepMs, Warmup = warmup, RunIndex = index, Seed = seed,
        };
    }
}
