using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using WFC.Core;
using WFC.Solvers.Chunks;

namespace WFC.Solvers.Burst
{
    /// <summary>
    /// CPU-Chunks-Bitmask-AC3-Burst (design 002, ADR-014; family "CPU AC-3"): CPU-Bitmask-AC3 as a Burst
    /// IJobParallelFor, one chunk per index. Mirrors CpuSolverBase + CpuAc3SolverBase + CpuBitmaskAc3Solver step by
    /// step (attempt loop, EntropyBuckets, FIFO queue, RNG keys, ADR-006 tile choice), so every chunk gets the same map
    /// as CPU-Bitmask-AC3 with its seed. Budget: MaxAttempts per chunk only (no clock inside Burst jobs).
    /// Sync mode: Poll completes the job. Async mode (live): Poll returns false until JobHandle.IsCompleted.
    /// </summary>
    public sealed class BurstChunkBatchSolver : IChunkBatchSolver
    {
        public string Name => "CPU-Chunks-Bitmask-AC3-Burst";
        public bool Async { get; set; }
        public bool IsRunning { get; private set; }
        public WfcResult[] Results { get; private set; }
        public BatchStats Stats { get; private set; }

        private JobHandle handle;
        private ChunkAc3Job job;
        private int chunks, cells;
        private Stopwatch wall;

        public BurstChunkBatchSolver(bool async = false) { Async = async; }

        public bool CanSolve(WfcProblem p, out string reason)
        {
            if (!p.Tables.SupportsMask64) { reason = $"{p.Tables.TileCount} tiles > 64"; return false; }
            if (p.HasFloor && p.HasCeiling && p.SizeY < 2) { reason = "Floor and ceiling need SizeY >= 2."; return false; }
            reason = null;
            return true;
        }

        public void Begin(IReadOnlyList<WfcProblem> problems, IReadOnlyList<uint> seeds, SolveBudget budget)
        {
            var clock = Stopwatch.StartNew();
            wall = Stopwatch.StartNew();
            if (IsRunning) throw new InvalidOperationException("Batch still running.");
            budget = budget ?? SolveBudget.Default;
            Stats = new BatchStats();
            chunks = problems.Count;
            Results = new WfcResult[chunks];
            IsRunning = true;
            if (chunks == 0) { Stats.MainThreadMs = clock.Elapsed.TotalMilliseconds; return; }

            WfcProblem first = problems[0];
            if (!CanSolve(first, out string why)) throw new InvalidOperationException(why);
            TileTables t = first.Tables;
            cells = first.CellCount;
            int tc = t.TileCount, n = cells;

            var a = Allocator.Persistent;
            job = new ChunkAc3Job
            {
                SizeX = first.SizeX, SizeY = first.SizeY, SizeZ = first.SizeZ, N = n, T = tc, MaxAttempts = budget.MaxAttempts,
                Full = t.InitialDomainMask,
                Table = new NativeArray<ulong>(6 * tc, a),
                Weights = new NativeArray<int>(tc, a),
                Seeds = new NativeArray<uint>(chunks, a),
                Skip = new NativeArray<byte>(chunks, a),
                InitMasks = new NativeArray<ulong>(chunks * n, a),
                InitChosen = new NativeArray<int>(chunks * n, a),
                Mask = new NativeArray<ulong>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                Collapsed = new NativeArray<byte>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                Entropy = new NativeArray<int>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                Chosen = new NativeArray<int>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                BCells = new NativeArray<int>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                BPos = new NativeArray<int>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                BBucket = new NativeArray<int>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                BStart = new NativeArray<int>(chunks * (tc + 3), a, NativeArrayOptions.UninitializedMemory),
                Queue = new NativeArray<int>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                InQueue = new NativeArray<byte>(chunks * n, a, NativeArrayOptions.UninitializedMemory),
                Out = new NativeArray<long>(chunks * 4, a),
            };
            for (int d = 0; d < 6; d++)
                for (int i = 0; i < tc; i++) job.Table[d * tc + i] = t.AllowedMask((Direction)d, i);
            for (int i = 0; i < tc; i++) job.Weights[i] = t.Weights[i];
            for (int k = 0; k < chunks; k++)
            {
                WfcProblem p = problems[k];
                if (p.Tables != t || p.SizeX != first.SizeX || p.SizeY != first.SizeY || p.SizeZ != first.SizeZ)
                    throw new ArgumentException("All chunks of a batch need the same tables and size.");
                job.Seeds[k] = seeds[k];
                job.Skip[k] = (byte)(p.HasEmptyInitialDomain ? 1 : 0);
                for (int c = 0, o = k * n; c < n; c++, o++)
                {
                    int f = p.ForcedTile(c);
                    job.InitMasks[o] = p.InitialMask(c);
                    job.InitChosen[o] = f >= 0 ? f : p.IsConstrained(c) ? -2 : -1;
                }
            }
            handle = job.Schedule(chunks, 1);
            JobHandle.ScheduleBatchedJobs();
            Stats.MainThreadMs = clock.Elapsed.TotalMilliseconds;
        }

        public bool Poll()
        {
            if (!IsRunning) return true;
            var clock = Stopwatch.StartNew();
            Stats.Polls++;
            if (chunks > 0)
            {
                if (Async && !handle.IsCompleted) { Stats.MainThreadMs += clock.Elapsed.TotalMilliseconds; return false; }
                handle.Complete();
                double ms = wall.Elapsed.TotalMilliseconds;
                for (int k = 0; k < chunks; k++)
                {
                    var r = new WfcResult { TileIds = new int[cells] };
                    NativeArray<int>.Copy(job.Chosen, k * cells, r.TileIds, 0, cells);
                    long status = job.Out[k * 4];
                    r.Stats.Attempts = (int)job.Out[k * 4 + 1];
                    r.Stats.Collapses = job.Out[k * 4 + 2];
                    r.Stats.PropagationSteps = job.Out[k * 4 + 3];
                    r.Stats.SolveMs = ms;
                    if (status == ChunkAc3Job.Success) r.Status = SolveStatus.Success;
                    else if (status == ChunkAc3Job.Unsatisfiable)
                    {
                        r.Status = SolveStatus.Unsatisfiable;
                        r.Message = "A border constraint leaves a cell with no tile.";
                        for (int c = 0; c < cells; c++) r.TileIds[c] = -1;
                    }
                    else { r.Status = SolveStatus.BudgetExhausted; r.Message = "attempt limit"; }
                    r.Stats.Contradictions = Math.Max(0, r.Stats.Attempts - (r.Success ? 1 : 0));
                    Results[k] = r;
                }
                job.Dispose();
            }
            IsRunning = false;
            Stats.MainThreadMs += clock.Elapsed.TotalMilliseconds;
            Stats.WallMs = wall.Elapsed.TotalMilliseconds;
            return true;
        }

        public void Dispose()
        {
            if (IsRunning && chunks > 0) { handle.Complete(); job.Dispose(); IsRunning = false; }
        }
    }

    [BurstCompile(CompileSynchronously = true)] // benchmarks must never measure the managed fallback
    internal struct ChunkAc3Job : IJobParallelFor
    {
        public const long Running = 0, Success = 1, GaveUp = 3, Unsatisfiable = 4;

        public int SizeX, SizeY, SizeZ, N, T, MaxAttempts;
        public ulong Full;
        [ReadOnly] public NativeArray<ulong> Table;     // [d * T + t] = tiles allowed in direction d of tile t
        [ReadOnly] public NativeArray<int> Weights;
        [ReadOnly] public NativeArray<uint> Seeds;
        [ReadOnly] public NativeArray<byte> Skip;
        [ReadOnly] public NativeArray<ulong> InitMasks;
        [ReadOnly] public NativeArray<int> InitChosen;  // forced tile, -1 free, -2 constrained

        // Per-chunk scratch, slice [chunk * N, (chunk + 1) * N) (BStart: chunk * (T + 3)).
        [NativeDisableParallelForRestriction] public NativeArray<ulong> Mask;
        [NativeDisableParallelForRestriction] public NativeArray<byte> Collapsed;
        [NativeDisableParallelForRestriction] public NativeArray<int> Entropy;
        [NativeDisableParallelForRestriction] public NativeArray<int> Chosen;
        [NativeDisableParallelForRestriction] public NativeArray<int> BCells;
        [NativeDisableParallelForRestriction] public NativeArray<int> BPos;
        [NativeDisableParallelForRestriction] public NativeArray<int> BBucket;
        [NativeDisableParallelForRestriction] public NativeArray<int> BStart;
        [NativeDisableParallelForRestriction] public NativeArray<int> Queue;
        [NativeDisableParallelForRestriction] public NativeArray<byte> InQueue;
        [NativeDisableParallelForRestriction] public NativeArray<long> Out; // [chunk * 4] status, attempts, collapses, propagation steps

        // Per-execution state (each Execute works on one chunk; the struct is copied per worker batch).
        private int o, so, qHead, qCount, maxEntropy;
        private uint seed, selection, tileKey;
        private long collapses, steps;

        public void Execute(int chunk)
        {
            o = chunk * N;
            so = chunk * (T + 3);
            seed = Seeds[chunk];
            selection = 0;
            collapses = 0;
            steps = 0;
            if (Skip[chunk] != 0)
            {
                for (int c = 0; c < N; c++) Chosen[o + c] = -1;
                Write(chunk, Unsatisfiable, 0);
                return;
            }

            int attempts = 0;
            long status = GaveUp;
            while (attempts < MaxAttempts)
            {
                attempts++;
                for (int c = 0; c < N; c++) { Collapsed[o + c] = 0; Chosen[o + c] = -1; Entropy[o + c] = T; }
                ResetBuckets();
                if (RunAttempt()) { status = Success; break; }
            }
            Write(chunk, status, attempts);
        }

        private void Write(int chunk, long status, int attempts)
        {
            Out[chunk * 4] = status;
            Out[chunk * 4 + 1] = attempts;
            Out[chunk * 4 + 2] = collapses;
            Out[chunk * 4 + 3] = steps;
        }

        // ---- CpuAc3SolverBase.RunAttempt + CpuBitmaskAc3Solver

        private bool RunAttempt()
        {
            qHead = 0; qCount = 0;
            for (int c = 0; c < N; c++) { InQueue[o + c] = 0; Mask[o + c] = Full; }
            for (int c = 0; c < N; c++)
            {
                int f = InitChosen[o + c];
                if (f >= 0)
                {
                    Mask[o + c] = 1UL << f;
                    MarkCollapsed(c, f);
                    EnqueueNeighbours(c);
                }
                else if (f == -2)
                {
                    ulong m = InitMasks[o + c];
                    if (m == 0) return false;
                    Mask[o + c] = m;
                    SetEntropy(c, PopCount(m));
                    EnqueueNeighbours(c);
                }
            }
            if (!Propagate()) return false;

            while (true)
            {
                int cell = SelectCell(out int min);
                if (cell < 0) return true;
                if (min == 0) return false;
                int tile = Choose(Mask[o + cell], WfcRandom.Mix(tileKey, (uint)cell));
                Mask[o + cell] = 1UL << tile;
                MarkCollapsed(cell, tile);
                collapses++;
                EnqueueNeighbours(cell);
                if (!Propagate()) return false;
            }
        }

        private int Neighbour(int c, int d)
        {
            int layer = SizeX * SizeZ;
            int x = c % SizeX, z = (c / SizeX) % SizeZ, y = c / layer;
            switch (d)
            {
                case 0: return z < SizeZ - 1 ? c + SizeX : -1;
                case 1: return z > 0 ? c - SizeX : -1;
                case 2: return x < SizeX - 1 ? c + 1 : -1;
                case 3: return x > 0 ? c - 1 : -1;
                case 4: return y < SizeY - 1 ? c + layer : -1;
                default: return y > 0 ? c - layer : -1;
            }
        }

        private void EnqueueNeighbours(int c)
        {
            for (int d = 0; d < 6; d++)
            {
                int n = Neighbour(c, d);
                if (n < 0 || InQueue[o + n] != 0) continue;
                Queue[o + (qHead + qCount) % N] = n; // a cell is queued at most once: capacity N
                qCount++;
                InQueue[o + n] = 1;
            }
        }

        private bool Propagate()
        {
            while (qCount > 0)
            {
                int c = Queue[o + qHead];
                qHead = (qHead + 1) % N;
                qCount--;
                InQueue[o + c] = 0;
                if (Collapsed[o + c] != 0) continue;

                steps++;
                ulong old = Mask[o + c], current = old;
                for (int d = 0; d < 6; d++)
                {
                    int n = Neighbour(c, d);
                    if (n < 0) continue;
                    current &= Support(d ^ 1, Mask[o + n]); // Opposite(d) = d ^ 1 in Direction order
                }
                bool changed = current != old;
                if (changed)
                {
                    Mask[o + c] = current;
                    SetEntropy(c, PopCount(current));
                }
                if (Entropy[o + c] == 0) return false;
                if (changed) EnqueueNeighbours(c);
            }
            return true;
        }

        private ulong Support(int dir, ulong neighbourMask)
        {
            ulong allowed = 0;
            int b = dir * T;
            for (int i = 0; neighbourMask != 0; i++, neighbourMask >>= 1)
                if ((neighbourMask & 1UL) != 0) allowed |= Table[b + i];
            return allowed;
        }

        // ---- CpuSolverBase selection

        private void SetEntropy(int c, int e)
        {
            if (Entropy[o + c] == e) return;
            Entropy[o + c] = e;
            if (Collapsed[o + c] == 0) MoveTo(c, e + 1);
        }

        private void MarkCollapsed(int c, int tile)
        {
            Entropy[o + c] = 1;
            Collapsed[o + c] = 1;
            Chosen[o + c] = tile;
            MoveTo(c, 0);
        }

        private int SelectCell(out int minEntropy)
        {
            if (!Min(out minEntropy, out int ties)) return -1;
            uint k = selection++;
            tileKey = WfcRandom.Mix(WfcRandom.Key(seed, WfcRandom.TileChoice), k);
            return BCells[o + BStart[so + minEntropy + 1] + WfcRandom.Range(WfcRandom.Mix(WfcRandom.Key(seed, WfcRandom.TieBreak), k), ties)];
        }

        // ---- EntropyBuckets

        private void ResetBuckets()
        {
            maxEntropy = T;
            int b = T + 1;
            for (int c = 0; c < N; c++) { BCells[o + c] = c; BPos[o + c] = c; BBucket[o + c] = b; }
            for (int i = 0; i <= b; i++) BStart[so + i] = 0;
            BStart[so + b + 1] = N;
        }

        private bool Min(out int entropy, out int ties)
        {
            for (int b = 1; b <= maxEntropy + 1; b++)
            {
                int count = BStart[so + b + 1] - BStart[so + b];
                if (count > 0) { entropy = b - 1; ties = count; return true; }
            }
            entropy = -1; ties = 0;
            return false;
        }

        private void MoveTo(int c, int target)
        {
            int b = BBucket[o + c];
            while (b > target)
            {
                int first = BStart[so + b];
                Swap(BPos[o + c], first);
                BStart[so + b] = first + 1;
                b--;
            }
            while (b < target)
            {
                int last = BStart[so + b + 1] - 1;
                Swap(BPos[o + c], last);
                BStart[so + b + 1] = last;
                b++;
            }
            BBucket[o + c] = b;
        }

        private void Swap(int i, int j)
        {
            if (i == j) return;
            int a = BCells[o + i], b = BCells[o + j];
            BCells[o + i] = b; BPos[o + b] = i;
            BCells[o + j] = a; BPos[o + a] = j;
        }

        // ---- ADR-006 tile choice (TileTables.ChooseWeighted(ulong, uint))

        private int Choose(ulong domain, uint r)
        {
            long total = 0;
            int count = 0;
            for (ulong m = domain; m != 0; m &= m - 1) { total += Weights[Tz(m)]; count++; }
            if (count == 0) return -1;
            if (total > 0)
            {
                long target = WfcRandom.Range(r, (uint)total);
                for (ulong m = domain; m != 0; m &= m - 1)
                {
                    int t = Tz(m);
                    target -= Weights[t];
                    if (target < 0) return t;
                }
            }
            int k = WfcRandom.Range(r, count);
            for (ulong m = domain; m != 0; m &= m - 1, k--)
                if (k == 0) return Tz(m);
            return -1;
        }

        private static int PopCount(ulong v)
        {
            v -= (v >> 1) & 0x5555555555555555UL;
            v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
            v = (v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((v * 0x0101010101010101UL) >> 56);
        }

        private static int Tz(ulong v) => PopCount((v & (~v + 1)) - 1);

        public void Dispose()
        {
            Table.Dispose(); Weights.Dispose(); Seeds.Dispose(); Skip.Dispose(); InitMasks.Dispose(); InitChosen.Dispose();
            Mask.Dispose(); Collapsed.Dispose(); Entropy.Dispose(); Chosen.Dispose(); BCells.Dispose(); BPos.Dispose();
            BBucket.Dispose(); BStart.Dispose(); Queue.Dispose(); InQueue.Dispose(); Out.Dispose();
        }
    }
}
