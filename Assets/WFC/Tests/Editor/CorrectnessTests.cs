using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Cpu;

namespace WFC.Core.Tests
{
    /// <summary>Hand-made tile tables that trigger the legacy bugs fixed in step 5 (design 001).</summary>
    public static class SyntheticProblems
    {
        /// <summary>
        /// T0 = A: fits next to A everywhere. T1 = X: nothing may sit to its Right (so it is only valid on the +X border),
        /// A may sit on its other faces. X is heavily weighted so a solver that keeps it in interior cells picks it.
        /// </summary>
        public static TileTables NoRightNeighbourForX() =>
            TileTables.FromAdjacency(2, (a, d, b) =>
            {
                if (a == 1 && b == 1) return false;                       // X never touches X
                if (a == 1 && d == Direction.Right) return false;         // nothing right of X
                if (b == 1 && d == Direction.Left) return false;          // mirror: X never to the left of a tile
                return true;
            }, new[] { 1, 1000 });
    }

    public class Ac4CorrectnessTests
    {
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 10, MaxAttempts = 50 };

        static IWfcSolver[] Ac4Solvers() => new IWfcSolver[] { new CpuListAc4Solver(), new CpuBitmaskAc4Solver() };

        /// <summary>A tile with no allowed neighbour on a face must be banned in every cell that has a neighbour there.</summary>
        [Test]
        public void TileWithoutNeighbourOnAFaceIsBannedInInteriorCells()
        {
            var p = new WfcProblem(SyntheticProblems.NoRightNeighbourForX(), 3, 1, 1);
            foreach (IWfcSolver s in Ac4Solvers())
                using (s)
                    for (uint seed = 1; seed <= 20; seed++)
                    {
                        WfcResult r = s.Solve(p, seed, Budget);
                        Assert.AreEqual(SolveStatus.Success, r.Status, $"{s.Name} seed {seed}");
                        ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                        Assert.IsTrue(v.IsValid, $"{s.Name} seed {seed}: {v}");
                    }
        }

        /// <summary>
        /// Floor F and ceiling C may not touch, so a 1-high-gap grid (SizeY = 2) has no solution. A forced cell whose
        /// tile was already banned must be a contradiction, not a "successful" invalid map.
        /// </summary>
        [Test]
        public void ForcedTileThatIsAlreadyBannedIsAContradiction()
        {
            // T0 = F (floor), T1 = C (ceiling), T2 = A. F-C never adjacent vertically; everything else allowed.
            TileTables t = TileTables.FromAdjacency(3, (a, d, b) =>
                !((a == 0 && b == 1 && d == Direction.Above) || (a == 1 && b == 0 && d == Direction.Below)),
                new[] { 1, 1, 1 }, floorTile: 0, ceilingTile: 1);
            var p = new WfcProblem(t, 2, 2, 2);
            foreach (IWfcSolver s in Ac4Solvers())
                using (s)
                {
                    WfcResult r = s.Solve(p, 1, new SolveBudget { MaxSeconds = 10, MaxAttempts = 3 });
                    Assert.AreNotEqual(SolveStatus.Success, r.Status, $"{s.Name}: {WfcValidator.Validate(p, r.TileIds)}");
                    Assert.AreEqual(3, r.Stats.Contradictions, s.Name);
                }
        }
    }

    /// <summary>Step 5: every GPU kernel chooses tiles with WfcChoose.hlsl, which must equal TileTables.ChooseWeighted.</summary>
    public class GpuChoiceTests
    {
        const string CheckShader = "Assets/WFC/Tests/Editor/Shaders/ChooseCheck.compute";

        static TileTables Uniform(int n, int[] weights) => TileTables.FromAdjacency(n, (a, d, b) => true, weights);

        static IEnumerable<TestCaseData> Tables()
        {
            yield return new TestCaseData("Mercum").SetName("Choice matches CPU on Mercum");
            yield return new TestCaseData("mixed40").SetName("Choice matches CPU on 40 tiles with zero weights");
            yield return new TestCaseData("mixed64").SetName("Choice matches CPU on 64 tiles with zero weights (mask only)");
        }

        static TileTables Make(string name)
        {
            if (name == "Mercum") return TestProblems.Tables("Mercum");
            int n = name == "mixed40" ? 40 : 64;
            // Every third tile has weight 0, the rest 1..97; includes a large weight to stress the sums.
            int[] w = Enumerable.Range(0, n).Select(i => i % 3 == 0 ? 0 : i == 7 ? 100000 : 1 + (i * 37) % 97).ToArray();
            return Uniform(n, w);
        }

        [TestCaseSource(nameof(Tables))]
        public void HlslChoiceMatchesCSharp(string tables)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("No compute shader support.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(CheckShader);
            Assert.IsNotNull(shader, "shader not found: " + CheckShader);
            TileTables t = Make(tables);
            int n = t.TileCount;
            ulong full = t.InitialDomainMask;
            ulong zeroWeightTiles = 0;
            for (int i = 0; i < n; i++) if (t.Weights[i] == 0) zeroWeightTiles |= 1UL << i;

            var rng = new System.Random(11);
            ulong Rand64() => ((ulong)(uint)rng.Next() << 33) ^ ((ulong)(uint)rng.Next() << 11) ^ (uint)rng.Next();
            uint Rand32() => (uint)rng.Next() ^ ((uint)rng.Next() << 16);
            var masks = new List<ulong> { 0, full, zeroWeightTiles, 1UL, 1UL << (n - 1) };
            while (masks.Count < 1500) masks.Add(Rand64() & full);                          // dense
            while (masks.Count < 3000) masks.Add(Rand64() & Rand64() & Rand64() & full);    // sparse
            while (masks.Count < 4000) masks.Add(Rand64() & zeroWeightTiles);              // all weight 0
            uint[] edges = { 0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF };
            uint[] draws = masks.Select((m, i) => i < edges.Length * 5 ? edges[i % edges.Length] : Rand32()).ToArray();

            var gpuMasks = new uint[masks.Count * 2];
            for (int i = 0; i < masks.Count; i++) { gpuMasks[2 * i] = (uint)masks[i]; gpuMasks[2 * i + 1] = (uint)(masks[i] >> 32); }
            var results = new int[masks.Count * 2];
            var wb = new ComputeBuffer(n, sizeof(int));
            var mb = new ComputeBuffer(masks.Count, 2 * sizeof(uint));
            var db = new ComputeBuffer(masks.Count, sizeof(uint));
            var ob = new ComputeBuffer(results.Length, sizeof(int));
            try
            {
                wb.SetData(t.Weights); mb.SetData(gpuMasks); db.SetData(draws);
                int k = shader.FindKernel("CSMain");
                shader.SetBuffer(k, "Weights", wb);
                shader.SetBuffer(k, "Masks", mb);
                shader.SetBuffer(k, "Draws", db);
                shader.SetBuffer(k, "Results", ob);
                shader.SetInt("count", masks.Count);
                shader.SetInt("tileCount", n);
                shader.Dispatch(k, (masks.Count + 63) / 64, 1, 1);
                ob.GetData(results);
            }
            finally { wb.Release(); mb.Release(); db.Release(); ob.Release(); }

            for (int i = 0; i < masks.Count; i++)
            {
                int expected = t.ChooseWeighted(masks[i], draws[i]);
                Assert.AreEqual(expected, results[2 * i], $"mask overload, mask {masks[i]:X16}, r {draws[i]}");
                if (n <= WFC.Solvers.Gpu.GpuStructs.MAX_NEIGHBOURS)
                    Assert.AreEqual(expected, results[2 * i + 1], $"list overload, mask {masks[i]:X16}, r {draws[i]}");
            }
        }
    }
}
