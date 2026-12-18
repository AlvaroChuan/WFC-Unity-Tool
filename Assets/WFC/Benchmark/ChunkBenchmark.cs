using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Chunks;

namespace WFC.Benchmark
{
    /// <summary>
    /// Ahead-of-time chunk-world benchmark (design 002): one world per step. Writes worlds.csv (one row per world),
    /// batches.csv (one row per batch; batch 1 = free chunks = the clean throughput number) and environment.json.
    /// </summary>
    public sealed class ChunkAheadOfTimeRun
    {
        public static readonly string[] WorldColumns =
        {
            "run_id", "tileset", "tiles", "chunk_x", "chunk_y", "chunk_z", "world_x", "world_z", "chunks", "family", "method", "strategy", "gpu",
            "warmup", "seed", "status", "batches", "succeeded", "failed", "unsatisfiable", "seams_valid", "total_ms", "main_thread_ms",
            "chunks_per_s", "wave1_chunks", "wave1_ms", "wave1_chunks_per_s", "gpu_dispatches", "host_syncs", "attempts", "collapses",
            "blocks", "blocks_failed", "blocks_unsatisfiable", "background_columns", "redo_factor", "message",
        };

        public readonly ChunkSuite Suite;
        public string ExperimentId { get; }
        public string OutputDirectory { get; }
        public bool Finished { get; private set; }
        public int TotalWorlds { get; }
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        public void Cancel() => cancellation.Cancel();
        public bool Cancelled => cancellation.IsCancellationRequested;

        public ChunkAheadOfTimeRun(ChunkSuite suite, string outputRoot = null)
        {
            Suite = suite;
            ExperimentId = $"{suite.name}_aot_{DateTime.Now:yyyyMMdd_HHmmss}";
            OutputDirectory = Path.Combine(outputRoot ?? BenchmarkRun.ResolveOutputRoot(suite.outputFolder), ExperimentId);
            TotalWorlds = suite.EnabledTilesets().Count() * suite.worldSizes.Count * suite.EnabledMethods().Count()
                          * suite.seamStrategies.Count * (suite.Seeds().Length + suite.WarmupSeeds().Length);
        }

        public void RunToEnd()
        {
            var e = Steps();
            while (e.MoveNext()) { }
        }

        public IEnumerator<string> Steps()
        {
            Directory.CreateDirectory(OutputDirectory);
            EnvironmentInfo env = ChunkEnvironment.Capture(Suite, ExperimentId);
            using (var worlds = Open("worlds.csv", string.Join(",", WorldColumns)))
            using (var batches = Open("batches.csv", "run_id,batch,pass,chunks,succeeded,failed,unsatisfiable,ms,main_thread_ms,gpu_dispatches,host_syncs"))
            {
                int runId = 0;
                foreach (var ts in Suite.EnabledTilesets())
                {
                    TileTables tables = TileTables.Build(ts.tileset, BenchmarkRun.FindTile(ts.tileset, ts.floorTile), BenchmarkRun.FindTile(ts.tileset, ts.ceilingTile));
                    foreach (string method in Suite.EnabledMethods())
                    {
                        ChunkSolverRegistry.Entry entry = ChunkSolverRegistry.Find(method);
                        using (IChunkBatchSolver solver = entry.Create(Suite.shaders, false))
                        {
                            foreach (Vector2Int ws in Suite.worldSizes)
                            foreach (SeamStrategy strategy in Suite.seamStrategies)
                            {
                                var sample = new ChunkWorldSpec(tables, Suite.chunkSize.x, Suite.chunkSize.y, Suite.chunkSize.z, 1);
                                bool multiPass = strategy == SeamStrategy.MultiPassBlocks;
                                bool sequential = !entry.NonBlocking;
                                int count = ws.x * ws.y;
                                string skip = null;
                                if (multiPass && !MultiPassBlockWorld.CanUse(sample, out string whyNot)) skip = "Unsupported: " + whyNot;
                                else if (!solver.CanSolve(multiPass ? new MultiPassBlockWorld(sample).SampleProblem() : sample.BuildProblem(new ChunkCoord(0, 0), _ => null), out string why))
                                    skip = "Unsupported: " + why;
                                else if (sequential && count > Suite.maxChunksForSequential) skip = $"Skipped: sequential baseline above {Suite.maxChunksForSequential} chunks";

                                var seeds = Suite.WarmupSeeds().Select(s => (s, true)).Concat(Suite.Seeds().Select(s => (s, false)));
                                foreach (var (seed, warm) in seeds)
                                {
                                    if (Cancelled) { Finish(env); yield break; }
                                    runId++;
                                    string label = $"{ts.tileset.name} {ws.x}x{ws.y} {method} {strategy} seed {seed}{(warm ? " (warm-up)" : "")}";
                                    if (skip != null)
                                    {
                                        worlds.WriteLine(Row(runId, ts.tileset.name, tables, ws, entry, strategy, warm, seed, skip.Split(':')[0], null, skip));
                                        worlds.Flush();
                                        yield return label + " — " + skip;
                                        continue;
                                    }
                                    var spec = new ChunkWorldSpec(tables, Suite.chunkSize.x, Suite.chunkSize.y, Suite.chunkSize.z, seed);
                                    var budget = new SolveBudget { MaxSeconds = Suite.maxSeconds, MaxAttempts = Suite.maxAttempts, Cancellation = cancellation.Token };
                                    WorldResult w = multiPass
                                        ? ChunkWorldGenerator.GenerateGridMultiPass(spec, solver, ws.x, ws.y, budget)
                                        : ChunkWorldGenerator.GenerateGrid(spec, solver, ws.x, ws.y, budget);
                                    worlds.WriteLine(Row(runId, ts.tileset.name, tables, ws, entry, strategy, warm, seed, "Done", w, ""));
                                    worlds.Flush();
                                    for (int b = 0; b < w.BatchLog.Count; b++)
                                    {
                                        BatchRecord r = w.BatchLog[b];
                                        batches.WriteLine(string.Join(",", I(runId), I(b + 1), I(r.Pass), I(r.Chunks), I(r.Succeeded), I(r.Failed), I(r.Unsatisfiable),
                                            D(r.Ms), D(r.MainThreadMs), I(r.GpuDispatches), I(r.HostSyncs)));
                                    }
                                    batches.Flush();
                                    yield return label;
                                }
                            }
                        }
                    }
                }
            }
            Finish(env);
        }

        private void Finish(EnvironmentInfo env)
        {
            env.finishedUtc = DateTime.UtcNow.ToString("o");
            env.completed = !Cancelled;
            File.WriteAllText(Path.Combine(OutputDirectory, "environment.json"), JsonUtility.ToJson(env, true), new UTF8Encoding(false));
            Finished = true;
        }

        private string Row(int runId, string tileset, TileTables t, Vector2Int ws, ChunkSolverRegistry.Entry e, SeamStrategy strategy, bool warm, uint seed,
            string status, WorldResult w, string message)
        {
            Vector3Int cs = Suite.chunkSize;
            int chunks = ws.x * ws.y;
            var head = new List<string>
            {
                I(runId), Csv(tileset), I(t.TileCount), I(cs.x), I(cs.y), I(cs.z), I(ws.x), I(ws.y), I(chunks), Csv(e.Family), Csv(e.Name), strategy.ToString(),
                e.UsesGpu ? "1" : "0", warm ? "1" : "0", seed.ToString(CultureInfo.InvariantCulture), status,
            };
            if (w == null) head.AddRange(Enumerable.Repeat("", WorldColumns.Length - head.Count - 1));
            else
            {
                BatchRecord w1 = w.BatchLog.Count > 0 ? w.BatchLog[0] : default;
                bool seams = w.Validation != null && w.Validation.AdjacencyViolations == 0 && w.Validation.BoundaryViolations == 0;
                head.AddRange(new[]
                {
                    I(w.Batches), I(chunks - w.FailedChunks), I(w.FailedChunks), I(w.UnsatisfiableChunks), seams ? "1" : "0",
                    D(w.TotalMs), D(w.MainThreadMs), D(chunks / Math.Max(w.TotalMs, 1e-6) * 1000),
                    I(w1.Chunks), D(w1.Ms), D(w1.Chunks / Math.Max(w1.Ms, 1e-6) * 1000),
                    I(w.GpuDispatches), I(w.HostSyncs), w.Attempts.ToString(CultureInfo.InvariantCulture), w.Collapses.ToString(CultureInfo.InvariantCulture),
                });
                MultiPassStats ls = w.MultiPass;
                long delivered = (long)(chunks - w.FailedChunks) * cs.x * cs.y * cs.z;
                head.AddRange(ls == null
                    ? new[] { "", "", "", "", "" }
                    : new[] { I(ls.TotalBlocks), I(ls.TotalFailed), I(ls.Unsatisfiable.Sum()), I(w.BackgroundColumns),
                              D(ls.CellsSolved / (double)Math.Max(1, delivered)) });
            }
            head.Add(Csv(message));
            return string.Join(",", head);
        }

        private StreamWriter Open(string file, string header)
        {
            var w = new StreamWriter(Path.Combine(OutputDirectory, file), false, new UTF8Encoding(false));
            w.WriteLine(header);
            w.Flush();
            return w;
        }

        internal static string I(int v) => v.ToString(CultureInfo.InvariantCulture);
        internal static string D(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        internal static string Csv(string s) => s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>environment.json of a chunk suite: machine + build (EnvironmentInfo) + the suite's settings.</summary>
    public static class ChunkEnvironment
    {
        public static EnvironmentInfo Capture(ChunkSuite s, string experimentId)
        {
            EnvironmentInfo e = EnvironmentInfo.CaptureMachine(experimentId, s.name);
            e.tilesets = s.EnabledTilesets().Select(t => $"{t.tileset.name} (floor={t.floorTile}, ceiling={t.ceilingTile})").ToArray();
            e.gridSizes = new[] { $"chunk {s.chunkSize.x}x{s.chunkSize.y}x{s.chunkSize.z}" }
                .Concat(s.worldSizes.Select(w => $"world {w.x}x{w.y} chunks")).ToArray();
            e.variants = s.EnabledMethods().ToArray();
            e.seeds = s.Seeds();
            e.warmupSeeds = s.WarmupSeeds();
            e.maxSeconds = s.maxSeconds;
            e.maxAttempts = s.maxAttempts;
            e.machineLabel = s.machineLabel;
            e.notes = $"{s.notes} | streaming: speed={s.viewerSpeed} chunks/s, radius={s.viewRadius}, maxBatch={s.maxBatch}, " +
                      $"seconds={s.streamingSeconds}, methods={string.Join(";", s.EnabledStreamingMethods())}";
            return e;
        }
    }
}
