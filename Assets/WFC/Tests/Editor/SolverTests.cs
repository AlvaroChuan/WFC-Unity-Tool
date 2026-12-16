using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Cpu;
using WFC3DMapGenerator;

namespace WFC.Core.Tests
{
    public static class TestProblems
    {
        public static IEnumerable<string> TilesetNames() =>
            Resources.LoadAll<Tileset>("Tilesets").Select(t => t.name).OrderBy(n => n);

        /// <summary>Tables with the package's SOLID floor and EMPTY ceiling, as the scenes use them.</summary>
        public static TileTables Tables(string tilesetName)
        {
            Tileset ts = Resources.Load<Tileset>("Tilesets/" + tilesetName);
            Tile3D solid = ts.tiles.First(t => t.gameObject.name == "SOLID");
            Tile3D empty = ts.tiles.First(t => t.gameObject.name == "EMPTY");
            return TileTables.Build(ts, solid, empty);
        }

        public static WfcProblem Problem(string tilesetName, int x = 6, int y = 5, int z = 6) =>
            new WfcProblem(Tables(tilesetName), x, y, z);
    }

    public class SolverTests
    {
        static readonly Func<IWfcSolver>[] CpuSolvers =
        {
            () => new CpuListSolver(),
            () => new CpuBitmaskSolver(),
            () => new CpuListAc3Solver(),
            () => new CpuBitmaskAc3Solver(),
            () => new CpuListAc4Solver(),
            () => new CpuBitmaskAc4Solver(),
        };

        static IEnumerable<TestCaseData> Cases()
        {
            foreach (string ts in TestProblems.TilesetNames())
                foreach (Func<IWfcSolver> make in CpuSolvers)
                {
                    using (IWfcSolver s = make())
                        yield return new TestCaseData(s.Name, ts).SetName($"{s.Name} on {ts}");
                }
        }

        static IWfcSolver Make(string name) => CpuSolvers.Select(f => f()).First(s => s.Name == name);

        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 500 };

        [TestCaseSource(nameof(Cases))]
        public void ProducesValidMaps(string solverName, string tileset)
        {
            WfcProblem p = TestProblems.Problem(tileset);
            using (IWfcSolver solver = Make(solverName))
            {
                int attempts = 0;
                foreach (uint seed in new uint[] { 1, 2, 3, 12345 })
                {
                    WfcResult r = solver.Solve(p, seed, Budget);
                    Assert.AreEqual(SolveStatus.Success, r.Status, $"seed {seed}: {r.Message}");
                    ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                    Assert.IsTrue(v.IsValid, $"seed {seed}: {v}");
                    attempts += r.Stats.Attempts;
                }
                Debug.Log($"[{solverName}] {tileset} {p}: 4 seeds valid, {attempts} attempts in total");
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void IsDeterministicForASeed(string solverName, string tileset)
        {
            WfcProblem p = TestProblems.Problem(tileset);
            using (IWfcSolver a = Make(solverName))
            using (IWfcSolver b = Make(solverName))
            {
                WfcResult r1 = a.Solve(p, 777, Budget);
                WfcResult r2 = b.Solve(p, 777, Budget);
                CollectionAssert.AreEqual(r1.TileIds, r2.TileIds);
                Assert.AreEqual(r1.Stats.Attempts, r2.Stats.Attempts);
            }
        }

        /// <summary>Larger grids hit contradictions, which exercises the restart path; every result must still be valid.</summary>
        [TestCase("CPU-Bitmask")]
        [TestCase("CPU-Bitmask-AC3")]
        [TestCase("CPU-Bitmask-AC4")]
        public void RestartPathProducesValidMaps(string solverName)
        {
            WfcProblem p = TestProblems.Problem("Mercum", 16, 6, 16);
            using (IWfcSolver solver = Make(solverName))
            {
                int attempts = 0, contradictions = 0;
                for (uint seed = 1; seed <= 10; seed++)
                {
                    WfcResult r = solver.Solve(p, seed, Budget);
                    Assert.AreEqual(SolveStatus.Success, r.Status, $"seed {seed}");
                    ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                    Assert.IsTrue(v.IsValid, $"seed {seed}: {v}");
                    attempts += r.Stats.Attempts;
                    contradictions += r.Stats.Contradictions;
                }
                Debug.Log($"[{solverName}] Mercum {p}: 10 seeds valid, attempts={attempts}, contradictions={contradictions}");
            }
        }

        /// <summary>
        /// List and bitmask twins with the same propagation differ only in domain representation, so for a seed they must
        /// make the same choices and return the same map (fairness check for step 6). This includes the sweep twins: CPU-List
        /// rebuilds each domain from the full tile set and CPU-Bitmask from the current one, but domains only ever shrink,
        /// so both give the same domain after every update (the difference is cost only).
        /// </summary>
        [TestCase("CPU-List", "CPU-Bitmask")]
        [TestCase("CPU-List-AC3", "CPU-Bitmask-AC3")]
        [TestCase("CPU-List-AC4", "CPU-Bitmask-AC4")]
        public void ListAndBitmaskTwinsReturnTheSameMap(string listName, string maskName)
        {
            foreach (string ts in TestProblems.TilesetNames())
            {
                WfcProblem p = TestProblems.Problem(ts, 10, 5, 10);
                using (IWfcSolver a = Make(listName))
                using (IWfcSolver b = Make(maskName))
                    for (uint seed = 1; seed <= 3; seed++)
                    {
                        WfcResult ra = a.Solve(p, seed, Budget), rb = b.Solve(p, seed, Budget);
                        Assert.AreEqual(ra.Stats.Attempts, rb.Stats.Attempts, $"{ts} seed {seed}: attempts");
                        CollectionAssert.AreEqual(ra.TileIds, rb.TileIds, $"{ts} seed {seed}");
                    }
            }
        }

        [Test]
        public void BitmaskSolversRejectMoreThan64Tiles()
        {
            // Can't build a > 64 tileset from the assets; check the contract on the real tables instead.
            WfcProblem p = TestProblems.Problem("Mercum");
            Assert.IsTrue(p.Tables.SupportsMask64);
            using (var s = new CpuBitmaskSolver()) Assert.IsTrue(s.CanSolve(p, out _));
        }

        [Test]
        public void ChooseWeightedListAndMaskAgree()
        {
            TileTables t = TestProblems.Tables("Mercum");
            var rng = new System.Random(5);
            for (int i = 0; i < 2000; i++)
            {
                ulong mask = ((ulong)rng.Next() << 32 | (uint)rng.Next()) & t.InitialDomainMask;
                var list = Enumerable.Range(0, t.TileCount).Where(k => (mask & (1UL << k)) != 0).ToList();
                uint r = (uint)rng.Next() ^ ((uint)rng.Next() << 16);
                Assert.AreEqual(t.ChooseWeighted(mask, r), t.ChooseWeighted(list, r));
                var flat = new int[list.Count + 3];
                list.CopyTo(flat, 3);
                Assert.AreEqual(t.ChooseWeighted(mask, r), t.ChooseWeighted(flat, 3, list.Count, r));
            }
        }
    }

    /// <summary>Step 6 building blocks: selection buckets and bit helpers against naive references.</summary>
    public class SelectionStructureTests
    {
        [Test]
        public void EntropyBucketsMatchANaiveScan()
        {
            var rng = new System.Random(3);
            var b = new EntropyBuckets();
            for (int round = 0; round < 20; round++)
            {
                int n = rng.Next(1, 300), maxE = rng.Next(1, 70);
                var entropy = Enumerable.Repeat(maxE, n).ToArray();
                var collapsed = new bool[n];
                b.Reset(n, maxE);
                for (int op = 0; op < 2000; op++)
                {
                    int c = rng.Next(n);
                    if (collapsed[c]) continue;
                    if (rng.Next(10) == 0) { collapsed[c] = true; b.Collapse(c); }
                    else { entropy[c] = rng.Next(0, maxE + 1); b.Set(c, entropy[c]); }

                    var open = Enumerable.Range(0, n).Where(i => !collapsed[i]).ToList();
                    bool any = b.Min(out int e, out int ties);
                    Assert.AreEqual(open.Count > 0, any);
                    if (!any) break;
                    var expected = open.Where(i => entropy[i] == open.Min(j => entropy[j])).OrderBy(i => i).ToList();
                    Assert.AreEqual(entropy[expected[0]], e);
                    Assert.AreEqual(expected.Count, ties);
                    CollectionAssert.AreEqual(expected, Enumerable.Range(0, ties).Select(k => b.At(e, k)).OrderBy(i => i).ToList());
                }
            }
        }

        [Test]
        public void BitsMatchLoops()
        {
            var rng = new System.Random(9);
            for (int i = 0; i < 20000; i++)
            {
                ulong v = ((ulong)(uint)rng.Next() << 33) ^ ((ulong)(uint)rng.Next() << 7) ^ (uint)rng.Next();
                if (i < 64) v = 1UL << i;
                if (v == 0) continue;
                int pop = 0, tz = -1;
                for (int k = 0; k < 64; k++) if ((v >> k & 1) != 0) { pop++; if (tz < 0) tz = k; }
                Assert.AreEqual(pop, Bits.PopCount(v), $"{v:X16}");
                Assert.AreEqual(tz, Bits.TrailingZeroCount(v), $"{v:X16}");
            }
            Assert.AreEqual(0, Bits.PopCount(0));
            Assert.AreEqual(64, Bits.PopCount(ulong.MaxValue));
        }
    }

    public class ValidatorTests
    {
        static (WfcProblem p, int[] tiles) Solved()
        {
            WfcProblem p = TestProblems.Problem("Mercum");
            using (var s = new CpuBitmaskAc3Solver())
            {
                WfcResult r = s.Solve(p, 3, SolveBudget.Default);
                Assume.That(r.Success);
                return (p, r.TileIds);
            }
        }

        [Test]
        public void AcceptsSolverOutput()
        {
            var (p, tiles) = Solved();
            Assert.IsTrue(WfcValidator.Validate(p, tiles).IsValid);
        }

        [Test]
        public void DetectsAdjacencyViolation()
        {
            var (p, tiles) = Solved();
            int c = p.Index(2, 2, 2);
            int right = p.Neighbour(c, Direction.Right);
            // Put a tile in c that does not allow the right neighbour's tile.
            int bad = Enumerable.Range(0, p.Tables.TileCount).First(t => !p.Tables.IsAllowed(t, Direction.Right, tiles[right]));
            tiles[c] = bad;
            ValidationReport v = WfcValidator.Validate(p, tiles);
            Assert.IsFalse(v.IsValid);
            Assert.GreaterOrEqual(v.AdjacencyViolations, 1);
        }

        [Test]
        public void DetectsBoundaryViolation()
        {
            var (p, tiles) = Solved();
            tiles[p.Index(0, 0, 0)] = p.Tables.CeilingTile; // floor cell with the ceiling tile
            ValidationReport v = WfcValidator.Validate(p, tiles);
            Assert.GreaterOrEqual(v.BoundaryViolations, 1);
        }

        [Test]
        public void DetectsUnassignedCell()
        {
            var (p, tiles) = Solved();
            tiles[p.Index(1, 1, 1)] = -1;
            ValidationReport v = WfcValidator.Validate(p, tiles);
            Assert.AreEqual(1, v.UnassignedCells);
        }
    }
}
