using System;
using System.Collections.Generic;
using System.Diagnostics;
using WFC.Core;

namespace WFC.Solvers.Chunks
{
    /// <summary>How chunk seams are made to match (design 003).</summary>
    public enum SeamStrategy
    {
        /// <summary>ADR-013: face cells narrowed by finished neighbours, checkerboard waves; failures reported.</summary>
        NeighbourEdges,
        /// <summary>Design 003 R3: BorisTheBrave's modifying in blocks: 4 passes (his "layers") over a flat background.</summary>
        MultiPassBlocks,
    }

    /// <summary>Per-pass counters and host cost of a <see cref="MultiPassBlockWorld"/>.</summary>
    public sealed class MultiPassStats
    {
        public readonly int[] Blocks = new int[MultiPassBlockWorld.Passes];
        public readonly int[] Failed = new int[MultiPassBlockWorld.Passes];        // every unsuccessful block (Unsatisfiable included)
        public readonly int[] Unsatisfiable = new int[MultiPassBlockWorld.Passes];
        public long CellsSolved;     // block cells handed to the solver (once per block, not per attempt)
        public long Attempts, Collapses;
        public double MainThreadMs;  // time inside Update: problem building, solver Begin/Poll, harvest
        public int GpuDispatches, HostSyncs;
        public readonly List<BatchRecord> BatchLog = new List<BatchRecord>();
        public int TotalBlocks { get { int n = 0; foreach (int b in Blocks) n += b; return n; } }
        public int TotalFailed { get { int n = 0; foreach (int b in Failed) n += b; return n; } }
    }

    /// <summary>
    /// Design 003 R3: an unbounded chunked world built by BorisTheBrave's "infinite modifying in blocks" (his "layers"
    /// are our passes: each pass covers the full height, not one height level). The world starts as a valid flat
    /// labelling (<see cref="SeamAnalysis.FlatColumn"/>, repeated everywhere). Four passes of blocks follow, offset by
    /// half a chunk (P1 (0,0), P2 (+x), P3 (+x,+z), P4 (+z)); a block is one chunk minus a 1-cell gap,
    /// so blocks of one pass never touch and are solved together in batches by any <see cref="IChunkBatchSolver"/>.
    /// A block is re-solved with the state after the previous pass fixed around it (border constraints), from its own
    /// seed. On success it replaces the region; on failure the previous content stays, so the world is valid at every step.
    ///
    /// Order independence: a block's result depends only on its seed and on the blocks of earlier passes around it,
    /// which are always computed first and never change (memoised). Requesting chunks in any order gives the same tiles.
    /// </summary>
    public sealed class MultiPassBlockWorld
    {
        public const int Passes = 4, Gap = 1;
        /// <summary>Pass offsets in half chunks.</summary>
        private static readonly int[] OffX = { 0, 1, 1, 0 }, OffZ = { 0, 0, 1, 1 };

        public readonly ChunkWorldSpec Spec;
        public readonly int[] Background;
        public readonly MultiPassStats Stats = new MultiPassStats();
        public readonly int BlockX, BlockZ;

        private readonly Dictionary<long, int[]>[] done = new Dictionary<long, int[]>[Passes]; // null value = failed block
        private readonly List<long>[] pending = new List<long>[Passes];
        private readonly HashSet<long>[] queued = new HashSet<long>[Passes];
        private List<long> runningKeys;
        private int runningPass = -1;
        private Stopwatch batchClock;

        public MultiPassBlockWorld(ChunkWorldSpec spec)
        {
            if (!CanUse(spec, out string why)) throw new ArgumentException(why);
            Spec = spec;
            Background = SeamAnalysis.FlatColumn(spec.Tables, spec.SizeY);
            BlockX = spec.SizeX - Gap;
            BlockZ = spec.SizeZ - Gap;
            for (int l = 0; l < Passes; l++)
            {
                done[l] = new Dictionary<long, int[]>();
                pending[l] = new List<long>();
                queued[l] = new HashSet<long>();
            }
        }

        /// <summary>Multi-pass blocks need even chunk sides (half-chunk offsets) and a flat background column.</summary>
        public static bool CanUse(ChunkWorldSpec spec, out string reason)
        {
            reason = null;
            if (spec.SizeX < 4 || spec.SizeZ < 4 || (spec.SizeX & 1) != 0 || (spec.SizeZ & 1) != 0)
                reason = "Multi-pass blocks need even chunk sides of at least 4.";
            else if (SeamAnalysis.FlatColumn(spec.Tables, spec.SizeY) == null)
                reason = "The tileset has no flat column (one tile per height level, compatible with itself in X and Z): add one to use multi-pass blocks.";
            return reason == null;
        }

        public int CellsPerBlock => BlockX * Spec.SizeY * BlockZ;

        /// <summary>Seed of one block: depends only on the run seed, pass and block coordinates.</summary>
        public uint BlockSeed(int pass, int bx, int bz) =>
            WfcRandom.Mix(WfcRandom.Mix(WfcRandom.Mix(WfcRandom.Key(Spec.Seed, WfcRandom.Block), (uint)pass), unchecked((uint)bx)), unchecked((uint)bz));

        /// <summary>A sample block problem (all borders free), for <see cref="IChunkBatchSolver.CanSolve"/>.</summary>
        public WfcProblem SampleProblem() => new WfcProblem(Spec.Tables, BlockX, Spec.SizeY, BlockZ);

        // ------------------------------------------------------------------ geometry

        private static long Key(int bx, int bz) => ((long)bx << 32) | (uint)bz;
        private static int KeyX(long k) => (int)(k >> 32);
        private static int KeyZ(long k) => (int)(uint)k;
        private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        private int OriginX(int pass, int bx) => bx * Spec.SizeX + OffX[pass] * (Spec.SizeX / 2);
        private int OriginZ(int pass, int bz) => bz * Spec.SizeZ + OffZ[pass] * (Spec.SizeZ / 2);

        /// <summary>Block of pass covering column (x, z); false in the pass's gap.</summary>
        private bool Covering(int pass, int x, int z, out long key, out int lx, out int lz)
        {
            int ox = OffX[pass] * (Spec.SizeX / 2), oz = OffZ[pass] * (Spec.SizeZ / 2);
            int bx = FloorDiv(x - ox, Spec.SizeX), bz = FloorDiv(z - oz, Spec.SizeZ);
            lx = x - ox - bx * Spec.SizeX;
            lz = z - oz - bz * Spec.SizeZ;
            key = Key(bx, bz);
            return lx < BlockX && lz < BlockZ;
        }

        /// <summary>
        /// Where column (x, z) reads its tiles after passes 0..pass: the tile array of the highest successful block that
        /// covers it (tile at height y = src[baseIndex + y * BlockX * BlockZ]), or null for the background. Every block that
        /// covers the column in those passes must be computed (a missing one is a scheduling bug and throws).
        /// </summary>
        private int[] ColumnSource(int pass, int x, int z, out int baseIndex)
        {
            for (int l = pass; l >= 0; l--)
            {
                if (!Covering(l, x, z, out long key, out int lx, out int lz)) continue;
                if (!done[l].TryGetValue(key, out int[] t)) throw new InvalidOperationException($"Pass {l} block ({KeyX(key)},{KeyZ(key)}) is needed but not computed.");
                if (t != null) { baseIndex = lx + lz * BlockX; return t; }
            }
            baseIndex = 0;
            return null;
        }

        /// <summary>Tile at world cell (x, y, z) after passes 0..pass (pass -1 = background).</summary>
        public int Tile(int pass, int x, int y, int z)
        {
            int[] src = ColumnSource(pass, x, z, out int b);
            return src != null ? src[b + y * BlockX * BlockZ] : Background[y];
        }

        /// <summary>
        /// Blocks a chunk depends on, per pass: last-pass blocks overlapping the chunk, then for each earlier pass the blocks
        /// overlapping the region so far grown by the 1-cell rings of the blocks above (their border constraints).
        /// </summary>
        private void Footprint(ChunkCoord c, Action<int, long> visit)
        {
            int x0 = c.X * Spec.SizeX, x1 = x0 + Spec.SizeX, z0 = c.Z * Spec.SizeZ, z1 = z0 + Spec.SizeZ; // [x0, x1) x [z0, z1)
            for (int l = Passes - 1; l >= 0; l--)
            {
                int ox = OffX[l] * (Spec.SizeX / 2), oz = OffZ[l] * (Spec.SizeZ / 2);
                int bx0 = FloorDiv(x0 - ox, Spec.SizeX), bx1 = FloorDiv(x1 - 1 - ox, Spec.SizeX);
                int bz0 = FloorDiv(z0 - oz, Spec.SizeZ), bz1 = FloorDiv(z1 - 1 - oz, Spec.SizeZ);
                for (int bz = bz0; bz <= bz1; bz++)
                    for (int bx = bx0; bx <= bx1; bx++) visit(l, Key(bx, bz));
                x0 = Math.Min(x0, OriginX(l, bx0) - 1);
                z0 = Math.Min(z0, OriginZ(l, bz0) - 1);
                x1 = Math.Max(x1, OriginX(l, bx1) + BlockX + 1);
                z1 = Math.Max(z1, OriginZ(l, bz1) + BlockZ + 1);
            }
        }

        // ------------------------------------------------------------------ requests and batches

        /// <summary>Queue every block the given chunks need (in request order: give chunks nearest first when live).</summary>
        public void Request(IEnumerable<ChunkCoord> chunks)
        {
            foreach (ChunkCoord c in chunks)
                Footprint(c, (l, k) =>
                {
                    if (done[l].ContainsKey(k) || !queued[l].Add(k)) return;
                    pending[l].Add(k);
                });
        }

        /// <summary>True once every block the chunk depends on is computed.</summary>
        public bool IsReady(ChunkCoord c)
        {
            bool ready = true;
            Footprint(c, (l, k) => ready &= done[l].ContainsKey(k));
            return ready;
        }

        public bool IsRunning => runningKeys != null;
        public bool HasWork
        {
            get
            {
                if (runningKeys != null) return true;
                foreach (var p in pending) if (p.Count > 0) return true;
                return false;
            }
        }

        /// <summary>Blocks queued but not started, per pass.</summary>
        public int PendingBlocks(int pass) => pending[pass].Count;

        /// <summary>
        /// Advance: start the next batch if idle (lowest pass with queued blocks first, so a block's dependencies are always
        /// finished before it starts), then poll the running batch once. Returns true when a batch finished in this call.
        /// Synchronous use: <c>while (HasWork) Update(...)</c>. Live use: one call per frame.
        /// </summary>
        public bool Update(IChunkBatchSolver solver, SolveBudget budget, int maxBatch = int.MaxValue)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                if (runningKeys == null && !StartBatch(solver, budget, maxBatch)) return false;
                if (!solver.Poll()) return false;
                Harvest(solver);
                return true;
            }
            finally { Stats.MainThreadMs += clock.Elapsed.TotalMilliseconds; }
        }

        private bool StartBatch(IChunkBatchSolver solver, SolveBudget budget, int maxBatch)
        {
            int pass = -1;
            for (int l = 0; l < Passes && pass < 0; l++) if (pending[l].Count > 0) pass = l;
            if (pass < 0) return false;
            int n = Math.Min(maxBatch, pending[pass].Count);
            runningKeys = pending[pass].GetRange(0, n);
            pending[pass].RemoveRange(0, n);
            runningPass = pass;
            var problems = new List<WfcProblem>(n);
            var seeds = new List<uint>(n);
            foreach (long k in runningKeys)
            {
                problems.Add(BuildProblem(pass, KeyX(k), KeyZ(k)));
                seeds.Add(BlockSeed(pass, KeyX(k), KeyZ(k)));
            }
            batchClock = Stopwatch.StartNew();
            solver.Begin(problems, seeds, budget);
            return true;
        }

        /// <summary>Block problem: perimeter cells narrowed by the state after the previous pass just outside the block.</summary>
        private WfcProblem BuildProblem(int pass, int bx, int bz)
        {
            TileTables t = Spec.Tables;
            int x0 = OriginX(pass, bx), z0 = OriginZ(pass, bz), h = Spec.SizeY;
            int sliceCells = BlockX * BlockZ;
            var masks = new ulong[CellsPerBlock];
            for (int i = 0; i < masks.Length; i++) masks[i] = ulong.MaxValue;
            // Perimeter columns only; each outside neighbour column is resolved once for the whole height.
            for (int z = 0; z < BlockZ; z++)
                for (int x = 0; x < BlockX; x++)
                {
                    if (x != 0 && z != 0 && x != BlockX - 1 && z != BlockZ - 1) continue;
                    for (int d = 0; d < 4; d++)
                    {
                        var dir = (Direction)d;
                        var (dx, _, dz) = dir.Offset();
                        int nx = x + dx, nz = z + dz;
                        if (nx >= 0 && nx < BlockX && nz >= 0 && nz < BlockZ) continue;
                        int[] src = ColumnSource(pass - 1, x0 + nx, z0 + nz, out int b);
                        Direction back = dir.Opposite();
                        int cell = x + z * BlockX;
                        for (int y = 0; y < h; y++, cell += sliceCells)
                            masks[cell] &= t.AllowedMask(back, src != null ? src[b + y * sliceCells] : Background[y]);
                    }
                }
            return new WfcProblem(t, BlockX, h, BlockZ, masks);
        }

        private void Harvest(IChunkBatchSolver solver)
        {
            int pass = runningPass;
            var rec = new BatchRecord
            {
                Pass = pass + 1, Chunks = runningKeys.Count, Ms = batchClock.Elapsed.TotalMilliseconds,
                MainThreadMs = solver.Stats.MainThreadMs, GpuDispatches = solver.Stats.GpuDispatches, HostSyncs = solver.Stats.HostSyncs,
            };
            for (int i = 0; i < runningKeys.Count; i++)
            {
                WfcResult r = solver.Results[i];
                bool ok = r.Status == SolveStatus.Success;
                done[pass][runningKeys[i]] = ok ? r.TileIds : null;
                queued[pass].Remove(runningKeys[i]);
                Stats.Blocks[pass]++;
                Stats.CellsSolved += CellsPerBlock;
                Stats.Attempts += r.Stats.Attempts;
                Stats.Collapses += r.Stats.Collapses;
                if (ok) rec.Succeeded++;
                else
                {
                    rec.Failed++;
                    Stats.Failed[pass]++;
                    if (r.Status == SolveStatus.Unsatisfiable) { rec.Unsatisfiable++; Stats.Unsatisfiable[pass]++; }
                }
            }
            Stats.GpuDispatches += solver.Stats.GpuDispatches;
            Stats.HostSyncs += solver.Stats.HostSyncs;
            Stats.BatchLog.Add(rec);
            runningKeys = null;
            runningPass = -1;
        }

        // ------------------------------------------------------------------ output

        /// <summary>
        /// Final tiles of a ready chunk (state after pass 4). <paramref name="backgroundColumns"/> counts columns that no
        /// successful block ever covered (still the flat background).
        /// </summary>
        public int[] ChunkTiles(ChunkCoord c, out int backgroundColumns)
        {
            int sx = Spec.SizeX, sz = Spec.SizeZ, h = Spec.SizeY;
            var tiles = new int[Spec.CellsPerChunk];
            backgroundColumns = 0;
            for (int z = 0; z < sz; z++)
                for (int x = 0; x < sx; x++)
                {
                    int wx = c.X * sx + x, wz = c.Z * sz + z;
                    int[] src = ColumnSource(Passes - 1, wx, wz, out int baseIndex);
                    if (src == null) backgroundColumns++;
                    for (int y = 0; y < h; y++)
                        tiles[Spec.Index(x, y, z)] = src != null ? src[baseIndex + y * BlockX * BlockZ] : Background[y];
                }
            return tiles;
        }
    }
}
