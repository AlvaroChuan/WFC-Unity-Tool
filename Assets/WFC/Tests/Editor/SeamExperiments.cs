using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Chunks;
using WFC.Solvers.Cpu;

namespace WFC.Core.Tests
{
    /// <summary>
    /// Design 003 R2 (investigation, Explicit). Cheap experiments with the existing border constraints and CPU-Bitmask-AC3:
    ///   1. FourColourWaves: chunks in 4 parity waves (ADR-013 with 4 colours instead of 2).
    ///   2. BlockRefill: clear a full-height block of a valid world and re-solve it with everything else fixed
    ///      (a completion is known to exist: the old content). Failure rate and attempts vs block size.
    ///   3. LayeredBlocks: BorisTheBrave's 4-layer modifying in blocks over a flat background; a failed block keeps the
    ///      previous content. Failure rate per layer and background cells left at the end (= visible filler).
    /// Output: BenchmarkResults/seams/r2_*.csv; summary in the log.
    /// </summary>
    public class SeamExperiments
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string Dir
        {
            get
            {
                string d = Path.Combine(Directory.GetCurrentDirectory(), "BenchmarkResults", "seams");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        // ------------------------------------------------------------------ shared primitive

        /// <summary>A world of W x H x D tile ids (-1 = unassigned), same index convention as WfcProblem.</summary>
        sealed class World
        {
            public readonly TileTables T;
            public readonly int W, H, D;
            public readonly int[] Tiles;
            /// <summary>Columns (x + z * W) written by at least one successful region solve.</summary>
            public readonly bool[] Rewritten;
            public World(TileTables t, int w, int h, int d)
            {
                T = t; W = w; H = h; D = d;
                Tiles = Enumerable.Repeat(-1, w * h * d).ToArray();
                Rewritten = new bool[w * d];
            }
            public int Index(int x, int y, int z) => x + z * W + y * W * D;
            public bool Valid() => WfcValidator.Validate(new WfcProblem(T, W, H, D), Tiles).IsValid;
        }

        /// <summary>
        /// Re-solve the full-height region [x0, x0+bx) x [z0, z0+bz) (clipped to the world) with every assigned cell
        /// outside it fixed. On success writes the region back; on failure leaves the world unchanged.
        /// </summary>
        static WfcResult SolveRegion(World w, int x0, int z0, int bx, int bz, uint seed, SolveBudget budget)
        {
            int ax = Math.Max(0, x0), az = Math.Max(0, z0);
            int ex = Math.Min(w.W, x0 + bx), ez = Math.Min(w.D, z0 + bz);
            bx = ex - ax; bz = ez - az;
            var masks = new ulong[bx * w.H * bz];
            TileTables t = w.T;
            for (int y = 0; y < w.H; y++)
                for (int z = 0; z < bz; z++)
                    for (int x = 0; x < bx; x++)
                    {
                        ulong m = ulong.MaxValue;
                        for (int d = 0; d < 4; d++)
                        {
                            var (dx, _, dz) = ((Direction)d).Offset();
                            int nx = ax + x + dx, nz = az + z + dz;
                            bool inside = nx >= ax && nx < ex && nz >= az && nz < ez;
                            if (inside || nx < 0 || nz < 0 || nx >= w.W || nz >= w.D) continue;
                            int u = w.Tiles[w.Index(nx, y, nz)];
                            if (u >= 0) m &= t.AllowedMask(((Direction)d).Opposite(), u);
                        }
                        masks[x + z * bx + y * bx * bz] = m;
                    }
            var p = new WfcProblem(t, bx, w.H, bz, masks);
            if (p.HasEmptyInitialDomain) return p.UnsatisfiableResult();
            WfcResult r = new CpuBitmaskAc3Solver().Solve(p, seed, budget);
            if (r.Status == SolveStatus.Success)
                for (int y = 0; y < w.H; y++)
                    for (int z = 0; z < bz; z++)
                        for (int x = 0; x < bx; x++)
                        {
                            w.Tiles[w.Index(ax + x, y, az + z)] = r.TileIds[x + z * bx + y * bx * bz];
                            w.Rewritten[ax + x + (az + z) * w.W] = true;
                        }
            return r;
        }

        static uint Seed(uint run, int a, int b, int c) =>
            WfcRandom.Mix(WfcRandom.Mix(WfcRandom.Mix(WfcRandom.Hash(run), (uint)a), (uint)(b + 100000)), (uint)(c + 100000));

        static int TileByName(TileTables t, string name) => Array.FindIndex(t.Tiles, v => v.Name == name);

        // ------------------------------------------------------------------ 1. four-colour waves

        [Test, Explicit, Category("Research")]
        public void FourColourWaves()
        {
            const int CX = 6, CZ = 6;
            var budget = new SolveBudget { MaxSeconds = 30, MaxAttempts = 20 };
            var csv = new StringBuilder("tileset,seed,wave,chunks,success,unsatisfiable,budget_exhausted\n");
            var log = new StringBuilder("[Seams R2.1 four-colour waves, 6x6 chunks of 16x8x16, 20 attempts]\n");
            foreach (string ts in TestProblems.TilesetNames())
            {
                TileTables t = TestProblems.Tables(ts);
                var totals = new int[4, 2];
                for (uint seed = 1; seed <= 3; seed++)
                {
                    var spec = new ChunkWorldSpec(t, 16, 8, 16, seed);
                    var done = new Dictionary<ChunkCoord, int[]>();
                    for (int wave = 0; wave < 4; wave++)
                    {
                        int px = wave & 1, pz = wave >> 1; // 0:(even,even) 1:(odd,even) 2:(even,odd) 3:(odd,odd)
                        int n = 0, ok = 0, unsat = 0, budgetHit = 0;
                        var results = new Dictionary<ChunkCoord, int[]>();
                        for (int cz = 0; cz < CZ; cz++)
                            for (int cx = 0; cx < CX; cx++)
                            {
                                if ((cx & 1) != px || (cz & 1) != pz) continue;
                                var c = new ChunkCoord(cx, cz);
                                WfcProblem p = spec.BuildProblem(c, k => done.TryGetValue(k, out int[] m) ? m : null);
                                WfcResult r = p.HasEmptyInitialDomain ? p.UnsatisfiableResult() : new CpuBitmaskAc3Solver().Solve(p, spec.ChunkSeed(c), budget);
                                n++;
                                if (r.Status == SolveStatus.Success) { ok++; results[c] = r.TileIds; }
                                else if (r.Status == SolveStatus.Unsatisfiable) unsat++;
                                else budgetHit++;
                            }
                        foreach (var kv in results) done[kv.Key] = kv.Value;
                        totals[wave, 0] += n; totals[wave, 1] += ok;
                        csv.AppendLine(string.Join(",", ts, seed, wave + 1, n, ok, unsat, budgetHit));
                    }
                }
                log.AppendLine($"{ts}: " + string.Join("  ", Enumerable.Range(0, 4).Select(wv => $"wave {wv + 1} {totals[wv, 1]}/{totals[wv, 0]}")));
            }
            File.WriteAllText(Path.Combine(Dir, "r2_four_colour.csv"), csv.ToString());
            Debug.Log(log.ToString());
        }

        // ------------------------------------------------------------------ 2. block refill with a known completion

        [Test, Explicit, Category("Research")]
        public void BlockRefill()
        {
            const int W = 48, H = 8, D = 48, Trials = 30;
            int[] sizes = { 4, 8, 12, 16, 24 };
            var budget = new SolveBudget { MaxSeconds = 30, MaxAttempts = 100 };
            var csv = new StringBuilder("tileset,block,trials,first_attempt_ok,ok_within_10,ok_within_100,median_attempts,max_attempts,unsatisfiable,changed_cells_pct\n");
            var log = new StringBuilder("[Seams R2.2 block refill in a valid 48x8x48 world, 30 trials, 100 attempts]\n");
            foreach (string ts in TestProblems.TilesetNames())
            {
                TileTables t = TestProblems.Tables(ts);
                WfcResult baseMap = new CpuBitmaskAc3Solver().Solve(new WfcProblem(t, W, H, D), 1, new SolveBudget { MaxSeconds = 60, MaxAttempts = 200 });
                Assert.AreEqual(SolveStatus.Success, baseMap.Status, ts);
                var line = new StringBuilder($"{ts}:");
                foreach (int b in sizes)
                {
                    var attempts = new List<int>();
                    int first = 0, in10 = 0, in100 = 0, unsat = 0;
                    long changed = 0, cells = 0;
                    for (int i = 0; i < Trials; i++)
                    {
                        var w = new World(t, W, H, D);
                        Array.Copy(baseMap.TileIds, w.Tiles, w.Tiles.Length);
                        uint s = Seed(7, b, i, 0);
                        int x0 = 1 + (int)(s % (uint)(W - b - 1)), z0 = 1 + (int)((s >> 16) % (uint)(D - b - 1));
                        WfcResult r = SolveRegion(w, x0, z0, b, b, Seed(11, b, i, 1), budget);
                        if (r.Status == SolveStatus.Unsatisfiable) { unsat++; continue; }
                        if (r.Status != SolveStatus.Success) continue;
                        Assert.IsTrue(w.Valid(), $"{ts} block {b}: refilled world invalid");
                        for (int y = 1; y < H - 1; y++)
                            for (int z = z0; z < z0 + b; z++)
                                for (int x = x0; x < x0 + b; x++)
                                { cells++; if (w.Tiles[w.Index(x, y, z)] != baseMap.TileIds[w.Index(x, y, z)]) changed++; }
                        int a = r.Stats.Attempts;
                        attempts.Add(a);
                        if (a == 1) first++;
                        if (a <= 10) in10++;
                        in100++;
                    }
                    attempts.Sort();
                    int med = attempts.Count > 0 ? attempts[attempts.Count / 2] : -1, max = attempts.Count > 0 ? attempts[attempts.Count - 1] : -1;
                    csv.AppendLine(string.Join(",", ts, b, Trials, first, in10, in100, med, max, unsat, (100.0 * changed / Math.Max(1, cells)).ToString("F1", Inv)));
                    line.Append($"  b={b}: 1st {first}/{Trials}, <=100 {in100}/{Trials} (max {max})");
                }
                log.AppendLine(line.ToString());
            }
            File.WriteAllText(Path.Combine(Dir, "r2_block_refill.csv"), csv.ToString());
            Debug.Log(log.ToString());
        }

        /// <summary>
        /// A column of tiles, one per layer, each compatible with itself in X and Z, stacking validly (floor/ceiling
        /// forced): repeated everywhere it is a valid flat world. Prefers positive weight, then the lowest index. Null if none.
        /// </summary>
        static int[] FlatColumn(TileTables t, int h)
        {
            ulong self = 0;
            for (int i = 0; i < t.TileCount; i++)
                if ((t.AllowedMask(Direction.Right, i) & (1UL << i)) != 0 && (t.AllowedMask(Direction.Up, i) & (1UL << i)) != 0) self |= 1UL << i;
            var dom = new ulong[h];
            for (int y = 0; y < h; y++)
            {
                ulong m = self;
                if (y == 0 && t.FloorTile >= 0) m &= 1UL << t.FloorTile;
                if (y == h - 1 && t.CeilingTile >= 0) m &= 1UL << t.CeilingTile;
                if (y > 0)
                {
                    ulong reach = 0;
                    for (ulong p = dom[y - 1]; p != 0; p &= p - 1) reach |= t.AllowedMask(Direction.Above, Bits.TrailingZeroCount(p));
                    m &= reach;
                }
                if (m == 0) return null;
                dom[y] = m;
            }
            var col = new int[h];
            ulong allowed = dom[h - 1];
            for (int y = h - 1; y >= 0; y--)
            {
                ulong m = dom[y] & allowed;
                int pick = -1;
                for (ulong p = m; p != 0; p &= p - 1) { int i = Bits.TrailingZeroCount(p); if (t.Weights[i] > 0) { pick = i; break; } }
                if (pick < 0) pick = Bits.TrailingZeroCount(m);
                col[y] = pick;
                allowed = t.AllowedMask(Direction.Below, pick);
            }
            return col;
        }

        // ------------------------------------------------------------------ 3. BorisTheBrave layered blocks

        [Test, Explicit, Category("Research")]
        public void LayeredBlocks()
        {
            const int W = 96, H = 8, D = 96, Gap = 1;
            int[] blockSizes = { 8, 16, 24 };
            int[] attemptBudgets = { 1, 10 };
            // Layer offsets (fractions of the stride): L1 (0,0), L2 (+x/2), L3 (+z/2), L4 (+x/2) -> (0, 1/2).
            (int ox, int oz)[] offsets = { (0, 0), (1, 0), (1, 1), (0, 1) };
            var csv = new StringBuilder("tileset,seed,block,max_attempts,layer,blocks,ok,unsatisfiable,flat_columns_pct,never_rewritten_columns_pct,world_valid,ms\n");
            var log = new StringBuilder($"[Seams R2.3 layered blocks (4 layers), world {W}x{H}x{D}, gap {Gap}]\n");

            foreach (string ts in TestProblems.TilesetNames())
            {
                TileTables t = TestProblems.Tables(ts);
                int[] flatCol = FlatColumn(t, H);
                if (flatCol == null) { log.AppendLine($"{ts}: no flat background exists, skipped"); continue; }
                var bg = new World(t, W, H, D);
                for (int y = 0; y < H; y++)
                    for (int z = 0; z < D; z++)
                        for (int x = 0; x < W; x++)
                            bg.Tiles[bg.Index(x, y, z)] = flatCol[y];
                Assert.IsTrue(bg.Valid(), ts + ": flat background invalid");
                log.AppendLine($"{ts}: background column " + string.Join(" / ", flatCol.Select(i => t.Tiles[i].Name)));

                foreach (int B in blockSizes)
                    foreach (int maxAttempts in attemptBudgets)
                    {
                        var budget = new SolveBudget { MaxSeconds = 30, MaxAttempts = maxAttempts };
                        var perLayer = new int[4, 3];
                        double bgLeftSum = 0, neverSum = 0;
                        bool allValid = true;
                        for (uint seed = 1; seed <= 3; seed++)
                        {
                            var w = new World(t, W, H, D);
                            Array.Copy(bg.Tiles, w.Tiles, w.Tiles.Length);
                            var watch = System.Diagnostics.Stopwatch.StartNew();
                            for (int L = 0; L < 4; L++)
                            {
                                int ox = offsets[L].ox * B / 2, oz = offsets[L].oz * B / 2;
                                int n = 0, ok = 0, unsat = 0;
                                for (int bz = -1; bz * B + oz < D; bz++)
                                    for (int bx = -1; bx * B + ox < W; bx++)
                                    {
                                        int x0 = bx * B + ox, z0 = bz * B + oz;
                                        if (x0 + B - Gap <= 0 || z0 + B - Gap <= 0) continue;
                                        WfcResult r = SolveRegion(w, x0, z0, B - Gap, B - Gap, Seed(seed, L, bx, bz), budget);
                                        n++;
                                        if (r.Status == SolveStatus.Success) ok++;
                                        else if (r.Status == SolveStatus.Unsatisfiable) unsat++;
                                    }
                                perLayer[L, 0] += n; perLayer[L, 1] += ok; perLayer[L, 2] += unsat;
                                csv.Append(string.Join(",", ts, seed, B, maxAttempts, L + 1, n, ok, unsat, ""));
                                if (L < 3) csv.AppendLine(",,,");
                            }
                            watch.Stop();
                            // Background cells left: above the floor, a cell still EMPTY in an all-EMPTY column of
                            // the flat background is indistinguishable; count columns never rewritten instead.
                            int left = 0, cols = W * D;
                            for (int z = 0; z < D; z++)
                                for (int x = 0; x < W; x++)
                                {
                                    bool flat = true;
                                    for (int y = 0; y < H && flat; y++) flat = w.Tiles[w.Index(x, y, z)] == flatCol[y];
                                    if (flat) left++;
                                }
                            bool valid = w.Valid();
                            allValid &= valid;
                            double pct = 100.0 * left / cols;
                            bgLeftSum += pct;
                            double never = 100.0 * w.Rewritten.Count(b => !b) / cols;
                            neverSum += never;
                            csv.AppendLine($"{pct.ToString("F2", Inv)},{never.ToString("F2", Inv)},{valid},{watch.ElapsedMilliseconds}");
                        }
                        log.AppendLine($"{ts} B={B} attempts={maxAttempts}: " +
                                       string.Join("  ", Enumerable.Range(0, 4).Select(L => $"L{L + 1} {perLayer[L, 1]}/{perLayer[L, 0]}" + (perLayer[L, 2] > 0 ? $" ({perLayer[L, 2]} unsat)" : ""))) +
                                       $"  flat columns {bgLeftSum / 3:F2} %, never rewritten {neverSum / 3:F2} %  valid {allValid}");
                        Assert.IsTrue(allValid, $"{ts} B={B}: world invalid (the method must keep it valid)");
                    }
            }
            File.WriteAllText(Path.Combine(Dir, "r2_layered_blocks.csv"), csv.ToString());
            Debug.Log(log.ToString());
        }
    }
}
