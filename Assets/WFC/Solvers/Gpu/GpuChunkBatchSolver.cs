using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using WFC.Core;
using WFC.Solvers.Chunks;

namespace WFC.Solvers.Gpu
{
    /// <summary>
    /// GPU-Chunks-Wavefront-AC3-Shared (design 002, family "GPU batched chunks"): WavefrontAc3SharedBatched.compute, one
    /// thread group per chunk, all chunks of a batch in one dispatch. Each chunk gets the same map as
    /// GPU-Wavefront-AC3-Shared with its seed. A dispatch yields after CollapseLimit collapses per chunk; finished chunks
    /// exit at once.
    /// Sync mode (ahead of time): Poll dispatches and reads the per-chunk state with GetData until all are done, adapting
    /// CollapseLimit to TargetDispatchMs. Async mode (live): Poll never blocks; it dispatches, requests an
    /// AsyncGPUReadback of the state, and returns false until the readback says all chunks are done; then it reads the
    /// tiles with another AsyncGPUReadback.
    /// </summary>
    public sealed class GpuChunkBatchSolver : IChunkBatchSolver
    {
        public const int MaxCells = 2048;
        private const int StateStride = 8;
        private const int StRunning = 0, StSuccess = 1, StGaveUp = 3, StUnsatisfiable = 4;

        private readonly ComputeShader shader;
        public int ThreadsPerChunk { get; }
        public bool Async { get; set; }
        /// <summary>Sync mode: target duration of one dispatch (kept below the driver watchdog).</summary>
        public double TargetDispatchMs { get; set; } = 30;
        /// <summary>Collapses per chunk in one dispatch (adapted in sync mode; fixed in async mode).</summary>
        public int CollapseLimit { get; set; } = 256;

        public GpuChunkBatchSolver(ComputeShader shader, int threadsPerChunk = 256, bool async = false)
        {
            this.shader = shader;
            ThreadsPerChunk = threadsPerChunk;
            Async = async;
        }

        public string Name => ThreadsPerChunk == 256 ? "GPU-Chunks-Wavefront-AC3-Shared" : $"GPU-Chunks-Wavefront-AC3-Shared-T{ThreadsPerChunk}";
        public bool IsRunning { get; private set; }
        public WfcResult[] Results { get; private set; }
        public BatchStats Stats { get; private set; }

        private ComputeBuffer allowed, weights, seedsBuf, initMasks, initChosen, masks, chosen, state;
        private int kernel = -1, chunks, cells, capacityChunks, tablesTiles = -1;
        private TileTables tables;
        private uint[] stateData;
        private SolveBudget budget;
        private Stopwatch wall;
        private bool readingTiles;
        private AsyncGPUReadbackRequest pending;
        private bool hasPending;

        public bool CanSolve(WfcProblem p, out string reason)
        {
            if (shader == null) { reason = "No compute shader assigned."; return false; }
            if (!SystemInfo.supportsComputeShaders) { reason = "Compute shaders not supported on this device."; return false; }
            if (!p.Tables.SupportsMask64) { reason = $"{p.Tables.TileCount} tiles > 64"; return false; }
            if (p.CellCount > MaxCells) { reason = $"{p.CellCount} cells > {MaxCells} (groupshared state)"; return false; }
            if (p.HasFloor && p.HasCeiling && p.SizeY < 2) { reason = "Floor and ceiling need SizeY >= 2."; return false; }
            string k = "Kernel_Solve" + ThreadsPerChunk;
            if (!shader.HasKernel(k) || !shader.IsSupported(shader.FindKernel(k))) { reason = k + " is not supported on this device."; return false; }
            reason = null;
            return true;
        }

        public void Begin(IReadOnlyList<WfcProblem> problems, IReadOnlyList<uint> seeds, SolveBudget solveBudget)
        {
            var clock = Stopwatch.StartNew();
            wall = Stopwatch.StartNew();
            Stats = new BatchStats();
            budget = solveBudget ?? SolveBudget.Default;
            chunks = problems.Count;
            Results = new WfcResult[chunks];
            readingTiles = false;
            hasPending = false;
            IsRunning = true;
            if (chunks == 0) { Stats.MainThreadMs = clock.Elapsed.TotalMilliseconds; return; }

            WfcProblem first = problems[0];
            if (!CanSolve(first, out string why)) throw new InvalidOperationException(why);
            foreach (WfcProblem p in problems)
                if (p.Tables != first.Tables || p.SizeX != first.SizeX || p.SizeY != first.SizeY || p.SizeZ != first.SizeZ)
                    throw new ArgumentException("All chunks of a batch need the same tables and size.");
            tables = first.Tables;
            cells = first.CellCount;
            EnsureBuffers(first);

            // Managed arrays match the buffers' capacity: whole-array SetData / GetData only.
            var m = new uint[masks.count * 2];
            var ch = new int[masks.count];
            stateData = new uint[state.count];
            var sd = new uint[seedsBuf.count];
            for (int i = 0; i < chunks; i++)
            {
                WfcProblem p = problems[i];
                sd[i] = seeds[i];
                bool unsat = p.HasEmptyInitialDomain;
                for (int c = 0, o = i * cells; c < cells; c++, o++)
                {
                    int f = p.ForcedTile(c);
                    ulong mk = p.InitialMask(c);
                    m[o * 2] = (uint)mk;
                    m[o * 2 + 1] = (uint)(mk >> 32);
                    ch[o] = f >= 0 ? f : p.IsConstrained(c) ? -2 : -1;
                }
                stateData[i * StateStride + 0] = unsat ? (uint)StUnsatisfiable : StRunning;
                stateData[i * StateStride + 7] = 1; // fresh start
            }
            for (int i = chunks; i < seedsBuf.count; i++) stateData[i * StateStride] = StSuccess; // unused slots exit at once
            seedsBuf.SetData(sd);
            initMasks.SetData(m);
            initChosen.SetData(ch);
            state.SetData(stateData);

            shader.SetInt("totalTiles", tables.TileCount);
            shader.SetInt("totalCells", cells);
            shader.SetInt("gridDimensionsX", first.SizeX);
            shader.SetInt("gridDimensionsY", first.SizeY);
            shader.SetInt("gridDimensionsZ", first.SizeZ);
            shader.SetInt("maxAttempts", budget.MaxAttempts);
            Stats.MainThreadMs = clock.Elapsed.TotalMilliseconds;
        }

        private void EnsureBuffers(WfcProblem p)
        {
            kernel = shader.FindKernel("Kernel_Solve" + ThreadsPerChunk);
            if (tablesTiles != p.Tables.TileCount || allowed == null || weightsTables != p.Tables)
            {
                allowed?.Release(); weights?.Release();
                int tc = p.Tables.TileCount;
                var table = new uint[tc * 6 * 2];
                for (int t = 0; t < tc; t++)
                    for (int d = 0; d < 6; d++)
                    {
                        ulong mk = p.Tables.AllowedMask((Direction)d, t);
                        table[(t * 6 + d) * 2] = (uint)mk;
                        table[(t * 6 + d) * 2 + 1] = (uint)(mk >> 32);
                    }
                allowed = new ComputeBuffer(tc * 6, sizeof(uint) * 2);
                weights = new ComputeBuffer(tc, sizeof(int));
                allowed.SetData(table);
                weights.SetData(p.Tables.Weights);
                tablesTiles = tc;
                weightsTables = p.Tables;
            }
            if (masks == null || capacityChunks < chunks || masks.count != capacityChunks * cells)
            {
                ReleaseCells();
                capacityChunks = Math.Max(chunks, 1);
                int n = capacityChunks * cells;
                seedsBuf = new ComputeBuffer(capacityChunks, sizeof(uint));
                initMasks = new ComputeBuffer(n, sizeof(uint) * 2);
                initChosen = new ComputeBuffer(n, sizeof(int));
                masks = new ComputeBuffer(n, sizeof(uint) * 2);
                chosen = new ComputeBuffer(n, sizeof(int));
                state = new ComputeBuffer(capacityChunks * StateStride, sizeof(uint));
            }
            shader.SetBuffer(kernel, "AllowedTable", allowed);
            shader.SetBuffer(kernel, "TileWeights", weights);
            shader.SetBuffer(kernel, "ChunkSeeds", seedsBuf);
            shader.SetBuffer(kernel, "InitMasks", initMasks);
            shader.SetBuffer(kernel, "InitChosen", initChosen);
            shader.SetBuffer(kernel, "Masks", masks);
            shader.SetBuffer(kernel, "Chosen", chosen);
            shader.SetBuffer(kernel, "State", state);
            Stats.GpuBufferBytes = (long)allowed.count * 8 + weights.count * 4 + seedsBuf.count * 4 + initMasks.count * 8L
                                   + initChosen.count * 4L + masks.count * 8L + chosen.count * 4L + state.count * 4L;
        }

        private TileTables weightsTables;

        private void Dispatch()
        {
            shader.SetInt("collapseLimit", CollapseLimit);
            shader.Dispatch(kernel, chunks, 1, 1);
            Stats.GpuDispatches++;
        }

        public bool Poll()
        {
            if (!IsRunning) return true;
            var clock = Stopwatch.StartNew();
            Stats.Polls++;
            bool done = Async ? PollAsync() : PollSync();
            Stats.MainThreadMs += clock.Elapsed.TotalMilliseconds;
            if (done) { IsRunning = false; Stats.WallMs = wall.Elapsed.TotalMilliseconds; }
            return done;
        }

        private bool PollSync()
        {
            if (chunks == 0) return true;
            while (true)
            {
                var t = Stopwatch.StartNew();
                Dispatch();
                state.GetData(stateData);
                Stats.HostSyncs++;
                double ms = t.Elapsed.TotalMilliseconds;
                bool timeUp = wall.Elapsed.TotalSeconds > budget.MaxSeconds || budget.Cancellation.IsCancellationRequested;
                if (AllFinished() || timeUp)
                {
                    var ids = new int[chosen.count];
                    chosen.GetData(ids);
                    Stats.HostSyncs++;
                    Finish(ids);
                    return true;
                }
                double scale = TargetDispatchMs / Math.Max(ms, 0.1);
                CollapseLimit = (int)Math.Max(16, Math.Min(1 << 20, CollapseLimit * Math.Min(scale, 4.0)));
            }
        }

        private bool PollAsync()
        {
            if (chunks == 0) return true;
            if (hasPending)
            {
                if (!pending.done) return false;
                hasPending = false;
                if (pending.hasError) throw new InvalidOperationException("AsyncGPUReadback failed.");
                if (readingTiles)
                {
                    NativeArray<int> ids = pending.GetData<int>();
                    var arr = new int[chunks * cells];
                    NativeArray<int>.Copy(ids, arr, arr.Length);
                    Finish(arr);
                    return true;
                }
                NativeArray<uint> st = pending.GetData<uint>();
                NativeArray<uint>.Copy(st, stateData, chunks * StateStride);
                bool timeUp = wall.Elapsed.TotalSeconds > budget.MaxSeconds || budget.Cancellation.IsCancellationRequested;
                if (AllFinished() || timeUp)
                {
                    readingTiles = true;
                    pending = AsyncGPUReadback.Request(chosen, chunks * cells * sizeof(int), 0);
                    hasPending = true;
                    return false;
                }
            }
            Dispatch();
            pending = AsyncGPUReadback.Request(state, chunks * StateStride * sizeof(uint), 0);
            hasPending = true;
            return false;
        }

        private bool AllFinished()
        {
            for (int i = 0; i < chunks; i++) if (stateData[i * StateStride] == StRunning) return false;
            return true;
        }

        private void Finish(int[] ids)
        {
            for (int i = 0; i < chunks; i++)
            {
                int s = (int)stateData[i * StateStride];
                var r = new WfcResult { TileIds = new int[cells] };
                Array.Copy(ids, i * cells, r.TileIds, 0, cells);
                r.Stats.Attempts = (int)stateData[i * StateStride + 4];
                r.Stats.Contradictions = Math.Max(0, r.Stats.Attempts - (s == StSuccess ? 1 : 0));
                r.Stats.Collapses = stateData[i * StateStride + 2];
                r.Stats.PropagationSteps = stateData[i * StateStride + 3];
                r.Stats.SolveMs = wall.Elapsed.TotalMilliseconds;
                switch (s)
                {
                    case StSuccess: r.Status = SolveStatus.Success; break;
                    case StUnsatisfiable:
                        r.Status = SolveStatus.Unsatisfiable;
                        r.Message = "A border constraint leaves a cell with no tile.";
                        for (int c = 0; c < cells; c++) r.TileIds[c] = -1;
                        break;
                    case StGaveUp: r.Status = SolveStatus.BudgetExhausted; r.Message = "attempt limit"; break;
                    default:
                        r.Status = budget.Cancellation.IsCancellationRequested ? SolveStatus.Cancelled : SolveStatus.BudgetExhausted;
                        r.Message = "time limit";
                        break;
                }
                Results[i] = r;
            }
        }

        private void ReleaseCells()
        {
            seedsBuf?.Release(); initMasks?.Release(); initChosen?.Release(); masks?.Release(); chosen?.Release(); state?.Release();
            seedsBuf = initMasks = masks = chosen = state = initChosen = null;
        }

        public void Dispose()
        {
            if (hasPending) pending.WaitForCompletion();
            ReleaseCells();
            allowed?.Release(); weights?.Release();
            allowed = weights = null;
        }
    }
}
