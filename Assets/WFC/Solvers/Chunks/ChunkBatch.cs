using System;
using System.Collections.Generic;
using System.Diagnostics;
using WFC.Core;

namespace WFC.Solvers.Chunks
{
    /// <summary>Host-side cost of one batch (design 002): what the main thread spent and how often it touched the GPU.</summary>
    public sealed class BatchStats
    {
        public double MainThreadMs;  // time inside Begin + Poll calls
        public double WallMs;        // Begin to the Poll that finished the batch
        public int Polls;
        public int GpuDispatches;
        public int HostSyncs;        // blocking GPU -> CPU reads
        public long GpuBufferBytes;
    }

    /// <summary>
    /// Solves a batch of chunk problems (same tables and size). Begin starts the batch; Poll advances it and returns
    /// true once every chunk is finished. Synchronous use: Begin, then Poll until true. Live use: one Poll per frame.
    /// Budget: MaxAttempts per chunk, MaxSeconds for the whole batch.
    /// </summary>
    public interface IChunkBatchSolver : IDisposable
    {
        string Name { get; }
        bool CanSolve(WfcProblem sample, out string reason);
        void Begin(IReadOnlyList<WfcProblem> problems, IReadOnlyList<uint> seeds, SolveBudget budget);
        bool Poll();
        bool IsRunning { get; }
        /// <summary>One result per problem, valid after Poll returned true.</summary>
        WfcResult[] Results { get; }
        BatchStats Stats { get; }
    }

    /// <summary>Baseline: any constraint-capable <see cref="IWfcSolver"/>, one chunk after another inside Begin.</summary>
    public sealed class SequentialChunkSolver : IChunkBatchSolver
    {
        private readonly IWfcSolver solver;
        public SequentialChunkSolver(IWfcSolver solver) { this.solver = solver; }

        public string Name => "Seq:" + solver.Name;
        public bool IsRunning { get; private set; }
        public WfcResult[] Results { get; private set; }
        public BatchStats Stats { get; private set; }

        public bool CanSolve(WfcProblem sample, out string reason) => solver.CanSolve(sample, out reason);

        public void Begin(IReadOnlyList<WfcProblem> problems, IReadOnlyList<uint> seeds, SolveBudget budget)
        {
            var clock = Stopwatch.StartNew();
            budget = budget ?? SolveBudget.Default;
            Stats = new BatchStats();
            Results = new WfcResult[problems.Count];
            for (int i = 0; i < problems.Count; i++)
            {
                double left = Math.Max(0, budget.MaxSeconds - clock.Elapsed.TotalSeconds);
                var b = new SolveBudget { MaxSeconds = left, MaxAttempts = budget.MaxAttempts, Cancellation = budget.Cancellation };
                Results[i] = solver.Solve(problems[i], seeds[i], b);
                Stats.GpuDispatches += Results[i].Stats.GpuDispatches;
                Stats.HostSyncs += Results[i].Stats.HostSyncs;
                Stats.GpuBufferBytes = Math.Max(Stats.GpuBufferBytes, Results[i].Stats.GpuBufferBytes);
            }
            Stats.MainThreadMs = Stats.WallMs = clock.Elapsed.TotalMilliseconds;
            IsRunning = true;
        }

        public bool Poll()
        {
            Stats.Polls++;
            IsRunning = false;
            return true;
        }

        public void Dispose() => solver.Dispose();
    }

    /// <summary>One batch of an ahead-of-time world (design 002: wave 1 = free chunks, the clean throughput number).</summary>
    public struct BatchRecord
    {
        public int Pass;    // multi-pass blocks: 1..4 (Chunks = blocks); 0 for ADR-013 waves
        public int Chunks, Succeeded, Unsatisfiable, Failed;
        public double Ms, MainThreadMs;
        public int GpuDispatches, HostSyncs;
    }

    /// <summary>Outcome of generating a rectangular world ahead of time.</summary>
    public sealed class WorldResult
    {
        public readonly Dictionary<ChunkCoord, int[]> Tiles = new Dictionary<ChunkCoord, int[]>();       // successful chunks
        public readonly Dictionary<ChunkCoord, WfcResult> Chunks = new Dictionary<ChunkCoord, WfcResult>(); // every chunk
        public int Batches;
        public int FailedChunks;            // every unsuccessful chunk (Unsatisfiable included)
        public int UnsatisfiableChunks;
        public readonly List<BatchRecord> BatchLog = new List<BatchRecord>();
        public double TotalMs;
        public double MainThreadMs;
        public int GpuDispatches, HostSyncs;
        public long Attempts, Collapses;
        public ValidationReport Validation;   // whole world, seams included (null if not validated)
        public SeamStrategy Strategy = SeamStrategy.NeighbourEdges;
        public MultiPassStats MultiPass;        // multi-pass blocks only
        public int BackgroundColumns;         // multi-pass blocks: delivered columns still showing the flat background

        public int[] TilesOf(ChunkCoord c) => Tiles.TryGetValue(c, out int[] t) ? t : null;
    }

    /// <summary>Ahead-of-time world generation (design 002): batches picked by <see cref="ChunkScheduler"/> in row order.</summary>
    public static class ChunkWorldGenerator
    {
        public static WorldResult GenerateGrid(ChunkWorldSpec spec, IChunkBatchSolver solver, int cx, int cz, SolveBudget budget,
            int maxBatch = int.MaxValue, bool validate = true)
        {
            var world = new WorldResult();
            var pending = new List<ChunkCoord>();
            for (int z = 0; z < cz; z++)
                for (int x = 0; x < cx; x++) pending.Add(new ChunkCoord(x, z));
            var none = new List<ChunkCoord>();

            var clock = Stopwatch.StartNew();
            while (pending.Count > 0)
            {
                if (budget != null && budget.Cancellation.IsCancellationRequested) break;
                List<ChunkCoord> batch = ChunkScheduler.PickBatch(pending, none, maxBatch);
                var problems = new List<WfcProblem>(batch.Count);
                var seeds = new List<uint>(batch.Count);
                foreach (ChunkCoord c in batch)
                {
                    problems.Add(spec.BuildProblem(c, world.TilesOf));
                    seeds.Add(spec.ChunkSeed(c));
                }
                var batchClock = Stopwatch.StartNew();
                solver.Begin(problems, seeds, budget);
                while (!solver.Poll()) { }
                var rec = new BatchRecord
                {
                    Chunks = batch.Count, Ms = batchClock.Elapsed.TotalMilliseconds, MainThreadMs = solver.Stats.MainThreadMs,
                    GpuDispatches = solver.Stats.GpuDispatches, HostSyncs = solver.Stats.HostSyncs,
                };
                world.Batches++;
                world.MainThreadMs += solver.Stats.MainThreadMs;
                world.GpuDispatches += solver.Stats.GpuDispatches;
                world.HostSyncs += solver.Stats.HostSyncs;
                for (int i = 0; i < batch.Count; i++)
                {
                    WfcResult r = solver.Results[i];
                    world.Chunks[batch[i]] = r;
                    world.Attempts += r.Stats.Attempts;
                    world.Collapses += r.Stats.Collapses;
                    if (r.Success) { world.Tiles[batch[i]] = r.TileIds; rec.Succeeded++; }
                    else
                    {
                        world.FailedChunks++;
                        rec.Failed++;
                        if (r.Status == SolveStatus.Unsatisfiable) { world.UnsatisfiableChunks++; rec.Unsatisfiable++; }
                    }
                    pending.Remove(batch[i]);
                }
                world.BatchLog.Add(rec);
            }
            world.TotalMs = clock.Elapsed.TotalMilliseconds;

            if (validate)
            {
                var (p, tiles) = spec.Assemble(cx, cz, world.TilesOf);
                world.Validation = WfcValidator.Validate(p, tiles);
            }
            return world;
        }

        /// <summary>
        /// Ahead-of-time world with multi-pass blocks (design 003 R3): every block the chunks [0, cx) x [0, cz) depend on,
        /// pass by pass, in batches of at most maxBatch. Blocks outside the grid are solved too (dependency footprint),
        /// so the chunks are exactly those of the unbounded world with this seed. Chunks never fail (a failed block keeps
        /// the previous pass); WorldResult.MultiPass has the block counts, BackgroundColumns the filler left.
        /// </summary>
        public static WorldResult GenerateGridMultiPass(ChunkWorldSpec spec, IChunkBatchSolver solver, int cx, int cz, SolveBudget budget,
            int maxBatch = int.MaxValue, bool validate = true)
        {
            var lw = new MultiPassBlockWorld(spec);
            var world = new WorldResult { Strategy = SeamStrategy.MultiPassBlocks, MultiPass = lw.Stats };
            var chunks = new List<ChunkCoord>();
            for (int z = 0; z < cz; z++)
                for (int x = 0; x < cx; x++) chunks.Add(new ChunkCoord(x, z));

            var clock = Stopwatch.StartNew();
            lw.Request(chunks);
            while (lw.HasWork)
            {
                if (budget != null && budget.Cancellation.IsCancellationRequested && !lw.IsRunning) break;
                lw.Update(solver, budget, maxBatch);
            }
            foreach (ChunkCoord c in chunks)
            {
                if (!lw.IsReady(c)) { world.FailedChunks++; continue; }
                world.Tiles[c] = lw.ChunkTiles(c, out int bg);
                world.BackgroundColumns += bg;
            }
            world.TotalMs = clock.Elapsed.TotalMilliseconds;
            world.Batches = lw.Stats.BatchLog.Count;
            world.BatchLog.AddRange(lw.Stats.BatchLog);
            world.MainThreadMs = lw.Stats.MainThreadMs;
            world.GpuDispatches = lw.Stats.GpuDispatches;
            world.HostSyncs = lw.Stats.HostSyncs;
            world.Attempts = lw.Stats.Attempts;
            world.Collapses = lw.Stats.Collapses;

            if (validate)
            {
                var (p, tiles) = spec.Assemble(cx, cz, world.TilesOf);
                world.Validation = WfcValidator.Validate(p, tiles);
            }
            return world;
        }
    }
}
