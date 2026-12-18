using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Chunks;
using static WFC.Benchmark.ChunkAheadOfTimeRun;

namespace WFC.Benchmark
{
    /// <summary>
    /// One live-streaming session (design 002): a viewer moves along +X at a fixed speed; every chunk within the view
    /// radius must exist. Each frame: poll the running batch; when none runs, start the next one (nearest chunks first,
    /// ADR-013 scheduling). Main-thread time = time inside this frame's solver calls and problem building.
    /// </summary>
    public sealed class ChunkStreamingSession
    {
        public struct Frame
        {
            public int Index;
            public double T, FrameMs, MainMs;
            public int Finished, Backlog, InFlight;
        }

        private readonly ChunkWorldSpec spec;
        private readonly IChunkBatchSolver solver;
        private readonly ChunkSuite suite;
        private readonly Dictionary<ChunkCoord, int[]> done = new Dictionary<ChunkCoord, int[]>();
        private readonly HashSet<ChunkCoord> failed = new HashSet<ChunkCoord>();
        private List<ChunkCoord> running = new List<ChunkCoord>();
        public readonly List<Frame> Frames = new List<Frame>();
        private double time;
        public int Unsatisfiable { get; private set; }
        public int Failed => failed.Count;
        public int Completed => done.Count + failed.Count;

        public ChunkStreamingSession(ChunkWorldSpec spec, IChunkBatchSolver solver, ChunkSuite suite)
        {
            this.spec = spec;
            this.solver = solver;
            this.suite = suite;
        }

        public double ViewerX => time * suite.viewerSpeed;
        public IReadOnlyDictionary<ChunkCoord, int[]> Done => done;

        private IEnumerable<ChunkCoord> Required()
        {
            int r = suite.viewRadius;
            int cx = Mathf.FloorToInt((float)ViewerX);
            for (int x = cx - r; x <= cx + r + 1; x++)
                for (int z = -r; z <= r; z++)
                {
                    double dx = x + 0.5 - ViewerX, dz = z + 0.5;
                    if (dx * dx + dz * dz <= r * r) yield return new ChunkCoord(x, z);
                }
        }

        /// <summary>Store the finished batch's chunks; returns how many.</summary>
        private int Collect()
        {
            for (int i = 0; i < running.Count; i++)
            {
                WfcResult r = solver.Results[i];
                if (r.Success) done[running[i]] = r.TileIds;
                else { failed.Add(running[i]); if (r.Status == SolveStatus.Unsatisfiable) Unsatisfiable++; }
            }
            int n = running.Count;
            running = new List<ChunkCoord>();
            return n;
        }

        /// <summary>Advance one frame. <paramref name="frameMs"/> = the previous frame's duration; measured = false while warming up.</summary>
        public void Step(double frameMs, bool measured)
        {
            var clock = Stopwatch.StartNew();
            int finished = 0;
            var budget = new SolveBudget { MaxSeconds = suite.maxSeconds, MaxAttempts = suite.maxAttempts };
            if (solver.IsRunning && solver.Poll()) finished += Collect();
            var vx = ViewerX;
            var pending = Required().Where(c => !done.ContainsKey(c) && !failed.Contains(c))
                .OrderBy(c => (c.X + 0.5 - vx) * (c.X + 0.5 - vx) + (c.Z + 0.5) * (c.Z + 0.5)).ToList();
            if (!solver.IsRunning && pending.Count > 0)
            {
                running = ChunkScheduler.PickBatch(pending, new List<ChunkCoord>(), suite.maxBatch);
                var problems = running.Select(c => spec.BuildProblem(c, k => done.TryGetValue(k, out int[] t) ? t : null)).ToList();
                solver.Begin(problems, running.Select(spec.ChunkSeed).ToList(), budget);
                if (solver.Poll()) finished += Collect(); // sequential baselines finish here; async solvers dispatch / schedule
            }
            double mainMs = clock.Elapsed.TotalMilliseconds;
            int inFlight = solver.IsRunning ? running.Count : 0;
            int backlog = measured ? Required().Count(c => !done.ContainsKey(c) && !failed.Contains(c)) - inFlight : 0; // after the timed part
            if (measured)
                Frames.Add(new Frame
                {
                    Index = Frames.Count, T = time, FrameMs = frameMs, MainMs = mainMs, Finished = finished,
                    Backlog = backlog, InFlight = inFlight,
                });
            time += frameMs / 1000.0;
        }
    }

    /// <summary>
    /// Play-mode runner of the live-streaming benchmark (design 002): every (tileset × streaming method) session runs
    /// for suite.streamingSeconds after suite.streamingWarmupFrames. Writes frames.csv and streaming_summary.csv.
    /// V-Sync off, uncapped frame rate. Uses the async form of each method.
    /// </summary>
    public sealed class ChunkStreamingBehaviour : MonoBehaviour
    {
        public ChunkSuite suite;
        public bool runOnStart = true;
        public bool quitWhenDone = true;

        public string Status { get; private set; } = "";
        public string OutputDirectory { get; private set; }
        public bool Finished { get; private set; }

        private IEnumerator Start()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            if (!runOnStart || suite == null) yield break;
            yield return null;
            yield return Run();
        }

        public IEnumerator Run()
        {
            string id = $"{suite.name}_stream_{DateTime.Now:yyyyMMdd_HHmmss}";
            OutputDirectory = Path.Combine(BenchmarkRun.ResolveOutputRoot(suite.outputFolder), id);
            Directory.CreateDirectory(OutputDirectory);
            EnvironmentInfo env = ChunkEnvironment.Capture(suite, id);
            var frames = new StringBuilder("tileset,method,frame,t,frame_ms,main_ms,finished,backlog,in_flight\n");
            var summary = new StringBuilder("tileset,family,method,frames,p50_frame_ms,p99_frame_ms,max_frame_ms,mean_main_ms,p99_main_ms,max_main_ms," +
                                            "chunks,chunks_per_s,failed,unsatisfiable,mean_backlog,final_backlog\n");
            foreach (var ts in suite.EnabledTilesets())
            {
                TileTables tables = TileTables.Build(ts.tileset, BenchmarkRun.FindTile(ts.tileset, ts.floorTile), BenchmarkRun.FindTile(ts.tileset, ts.ceilingTile));
                foreach (string method in suite.EnabledStreamingMethods())
                {
                    ChunkSolverRegistry.Entry entry = ChunkSolverRegistry.Find(method);
                    var spec = new ChunkWorldSpec(tables, suite.chunkSize.x, suite.chunkSize.y, suite.chunkSize.z, (uint)suite.firstSeed);
                    using (IChunkBatchSolver solver = entry.Create(suite.shaders, true))
                    {
                        if (!solver.CanSolve(spec.BuildProblem(new ChunkCoord(0, 0), _ => null), out string why))
                        {
                            UnityEngine.Debug.LogWarning($"[Streaming] {method}: {why}");
                            continue;
                        }
                        var session = new ChunkStreamingSession(spec, solver, suite);
                        int frame = 0;
                        int completedAtStart = 0;
                        double measuredTime = 0;
                        while (measuredTime < suite.streamingSeconds)
                        {
                            bool measured = frame >= suite.streamingWarmupFrames;
                            if (frame == suite.streamingWarmupFrames) completedAtStart = session.Completed;
                            double dt = Time.unscaledDeltaTime * 1000.0;
                            session.Step(dt, measured);
                            if (measured) measuredTime += dt / 1000.0;
                            Status = $"{ts.tileset.name} {method}: {measuredTime:F1}/{suite.streamingSeconds} s, {session.Completed} chunks";
                            frame++;
                            yield return null;
                        }
                        while (solver.IsRunning) { solver.Poll(); yield return null; } // drain before Dispose

                        List<ChunkStreamingSession.Frame> f = session.Frames;
                        foreach (var x in f)
                            frames.AppendLine(string.Join(",", Csv(ts.tileset.name), Csv(method), I(x.Index), D(x.T), D(x.FrameMs), D(x.MainMs), I(x.Finished), I(x.Backlog), I(x.InFlight)));
                        double[] fm = f.Select(x => x.FrameMs).OrderBy(v => v).ToArray();
                        double[] mm = f.Select(x => x.MainMs).OrderBy(v => v).ToArray();
                        int chunks = session.Completed - completedAtStart;
                        summary.AppendLine(string.Join(",", Csv(ts.tileset.name), Csv(entry.Family), Csv(method), I(f.Count),
                            D(Q(fm, 0.5)), D(Q(fm, 0.99)), D(fm.LastOrDefault()), D(mm.DefaultIfEmpty().Average()), D(Q(mm, 0.99)), D(mm.LastOrDefault()),
                            I(chunks), D(chunks / Math.Max(measuredTime, 1e-6)), I(session.Failed), I(session.Unsatisfiable),
                            D(f.Select(x => (double)x.Backlog).DefaultIfEmpty().Average()), I(f.Count > 0 ? f[f.Count - 1].Backlog : 0)));
                        File.WriteAllText(Path.Combine(OutputDirectory, "frames.csv"), frames.ToString(), new UTF8Encoding(false));
                        File.WriteAllText(Path.Combine(OutputDirectory, "streaming_summary.csv"), summary.ToString(), new UTF8Encoding(false));
                    }
                }
            }
            env.finishedUtc = DateTime.UtcNow.ToString("o");
            env.completed = true;
            File.WriteAllText(Path.Combine(OutputDirectory, "environment.json"), JsonUtility.ToJson(env, true), new UTF8Encoding(false));
            Status = "Done: " + OutputDirectory;
            UnityEngine.Debug.Log("[Streaming] " + Status);
            Finished = true;
            if (quitWhenDone && !Application.isEditor) Application.Quit();
        }

        private static double Q(double[] sorted, double p)
        {
            if (sorted.Length == 0) return 0;
            double h = (sorted.Length - 1) * p;
            int lo = (int)Math.Floor(h);
            int hi = Math.Min(lo + 1, sorted.Length - 1);
            return sorted[lo] + (h - lo) * (sorted[hi] - sorted[lo]);
        }

        private void OnGUI()
        {
            GUI.Label(new Rect(10, 10, 900, 24), "WFC chunk streaming: " + Status);
        }
    }
}
