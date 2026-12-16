using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Gpu;

namespace WFC.Core.Tests
{
    /// <summary>
    /// GPU variants (design 001). Every run on every repository tileset must succeed with a valid map.
    /// </summary>
    public class GpuSolverTests
    {
        const string ShaderDir = "Assets/WFC/GPU/Shaders/";

        static readonly (string name, string shader, Func<ComputeShader, IWfcSolver> make)[] Variants =
        {
            ("GPU-Patch-List", "WFC_shader.compute", s => new GpuPatchListSolver(s)),
            ("GPU-Patch-Bitmask", "WFC_shaderBitmask.compute", s => new GpuPatchBitmaskSolver(s)),
            ("GPU-Patch-AC3-Bitmask", "WFC_shaderAC3Bitmask.compute", s => new GpuPatchAc3BitmaskSolver(s)),
            ("GPU-Wavefront-AC3", "WFC_shaderWaveFrontAC3.compute", s => new GpuWavefrontSolver(s)),
        };

        static IEnumerable<string> VariantNames() => Variants.Select(v => v.name);

        static IWfcSolver Make(string name)
        {
            var v = Variants.First(x => x.name == name);
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + v.shader);
            Assert.IsNotNull(shader, "shader not found: " + v.shader);
            return v.make(shader);
        }

        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 500 };

        [OneTimeSetUp]
        public void RequireCompute()
        {
            Debug.Log($"[GPU tests] device={SystemInfo.graphicsDeviceName} api={SystemInfo.graphicsDeviceType} compute={SystemInfo.supportsComputeShaders}");
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("No compute shader support (batch mode with -nographics?).");
        }

        [TestCaseSource(nameof(VariantNames))]
        public void CompletesAndReturnsAFullGrid(string variant)
        {
            WfcProblem p = TestProblems.Problem("Mercum", 12, 5, 12);
            using (IWfcSolver solver = Make(variant))
            {
                WfcResult r = solver.Solve(p, 1, Budget);
                Assert.AreEqual(SolveStatus.Success, r.Status, r.Message);
                Assert.AreEqual(p.CellCount, r.TileIds.Length);
                Assert.Greater(r.Stats.GpuDispatches, 0);
            }
        }

        [TestCaseSource(nameof(VariantNames))]
        public void IsDeterministicForASeed(string variant)
        {
            WfcProblem p = TestProblems.Problem("Mercum", 12, 5, 12);
            using (IWfcSolver a = Make(variant))
            using (IWfcSolver b = Make(variant))
                CollectionAssert.AreEqual(a.Solve(p, 99, Budget).TileIds, b.Solve(p, 99, Budget).TileIds);
        }

        static readonly string[] PatchVariants = { "GPU-Patch-List", "GPU-Patch-Bitmask", "GPU-Patch-AC3-Bitmask" };

        /// <summary>
        /// Step 5: the forced ceiling layer must not be regenerated. T0 = F (floor), T1 = A (weight 1000), T2 = C (ceiling,
        /// weight 1); A or C may sit above A, so a regenerated top layer would be mostly A (boundary violations).
        /// Also covers the no-floor case: layer 0 must be generated, not left empty.
        /// </summary>
        [TestCaseSource(nameof(PatchVariants))]
        public void PatchDriversKeepForcedLayersAndFillTheRest(string variant)
        {
            const int F = 0, A = 1, C = 2;
            Func<int, Direction, int, bool> adj = (a, d, b) =>
            {
                if (d.IsHorizontal()) return true;
                int lo = d == Direction.Above ? a : b, hi = d == Direction.Above ? b : a; // hi sits on top of lo
                return (lo == F && hi == A) || (lo == A && (hi == A || hi == C)) || (lo == C && hi == C);
            };
            var withCeiling = new WfcProblem(TileTables.FromAdjacency(3, adj, new[] { 1, 1000, 1 }, F, C), 6, 4, 6);
            var noFloor = new WfcProblem(TileTables.FromAdjacency(3, adj, new[] { 1, 1000, 1 }, -1, C), 6, 4, 6);
            using (IWfcSolver solver = Make(variant))
                foreach (WfcProblem p in new[] { withCeiling, noFloor })
                    for (uint seed = 1; seed <= 3; seed++)
                    {
                        WfcResult r = solver.Solve(p, seed, Budget);
                        Assert.AreEqual(SolveStatus.Success, r.Status, $"floor={p.HasFloor} seed {seed}: {r.Message}");
                        ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                        Assert.IsTrue(v.IsValid, $"floor={p.HasFloor} seed {seed}: {v}");
                    }
        }

        /// <summary>Every run on every tileset must be valid; the log keeps restart/retry counts as baseline evidence.</summary>
        [TestCaseSource(nameof(VariantNames))]
        public void ProducesValidMaps(string variant)
        {
            var lines = new List<string>();
            int runs = 0, valid = 0;
            using (IWfcSolver solver = Make(variant))
            {
                foreach (string ts in TestProblems.TilesetNames())
                {
                    WfcProblem p = TestProblems.Problem(ts, 12, 5, 12);
                    int tsValid = 0, adj = 0, bnd = 0, una = 0, retries = 0, attempts = 0;
                    for (uint seed = 1; seed <= 10; seed++)
                    {
                        WfcResult r = solver.Solve(p, seed, Budget);
                        runs++;
                        retries += r.Stats.LocalRetries;
                        attempts += r.Stats.Attempts;
                        if (r.TileIds == null) continue;
                        ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                        if (r.Success && v.IsValid) { valid++; tsValid++; }
                        adj += v.AdjacencyViolations; bnd += v.BoundaryViolations; una += v.UnassignedCells;
                    }
                    lines.Add($"  {ts,-7} valid {tsValid}/10  adjacency={adj} boundary={bnd} unassigned={una} attempts={attempts} localRetries={retries}");
                }
            }
            string report = $"[{variant}] 12x5x12, 10 seeds per tileset: {valid}/{runs} valid\n" + string.Join("\n", lines);
            Debug.Log(report);
            Assert.AreEqual(runs, valid, report);
        }
    }

    /// <summary>Step 5 fixes of GPU-Wavefront-AC3 (design 001).</summary>
    public class WavefrontTests
    {
        const string ShaderPath = "Assets/WFC/GPU/Shaders/WFC_shaderWaveFrontAC3.compute";
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 50 };

        static ComputeShader Shader()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("No compute shader support.");
            var s = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(s, ShaderPath);
            return s;
        }

        static void AssertValidRuns(WfcProblem p, uint seeds)
        {
            using (var solver = new GpuWavefrontSolver(Shader()))
                for (uint seed = 1; seed <= seeds; seed++)
                {
                    WfcResult r = solver.Solve(p, seed, Budget);
                    Assert.AreEqual(SolveStatus.Success, r.Status, $"seed {seed}: {r.Message}");
                    ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                    Assert.IsTrue(v.IsValid, $"seed {seed}: {v}");
                }
        }

        /// <summary>
        /// T0 = F (floor), T1 = A, T2 = B (weight 1000). Only A may sit on F; B fits on A or B; anything side by side.
        /// Without propagation from the floor, a y = 1 cell can collapse to B next to the (never re-checked) floor.
        /// </summary>
        [Test]
        public void PropagatesFromForcedLayersBeforeTheFirstChoice()
        {
            const int F = 0, A = 1, B = 2;
            TileTables t = TileTables.FromAdjacency(3, (a, d, b) =>
            {
                if (d.IsHorizontal()) return a != F && b != F || a == F && b == F;
                int lo = d == Direction.Above ? a : b, hi = d == Direction.Above ? b : a;
                return lo == F ? hi == A : hi != F;
            }, new[] { 1, 1, 1000 }, floorTile: F);
            AssertValidRuns(new WfcProblem(t, 4, 3, 4), 5);
        }

        /// <summary>A and B must alternate along X: one collapse fixes the whole 1000-cell line (> 400 propagation passes).</summary>
        [Test]
        public void PropagatesLongChainsToTheEnd()
        {
            TileTables t = TileTables.FromAdjacency(2, (a, d, b) => d.IsHorizontal() ? a != b : true, new[] { 1, 1 });
            AssertValidRuns(new WfcProblem(t, 1000, 1, 1), 2);
        }

        /// <summary>Runs the argmin kernels on a host-made grid; returns (selected cell, its entropy) per selection step.</summary>
        static (uint cell, uint entropy)[] Select(uint[] entropies, uint seed, int steps)
        {
            ComputeShader s = Shader();
            int n = entropies.Length;
            var cells = new WFCStructs.Cell3DStructBitmask[n];
            for (int i = 0; i < n; i++) cells[i] = new WFCStructs.Cell3DStructBitmask { entropy = entropies[i], selectedTile = -1 };
            var outBuf = new ComputeBuffer(n, Marshal.SizeOf(typeof(WFCStructs.Cell3DStructBitmask)));
            var minBuf = new ComputeBuffer(2, sizeof(uint));
            var result = new (uint, uint)[steps];
            try
            {
                outBuf.SetData(cells);
                int kReset = s.FindKernel("Kernel_ResetGlobalMin"), kMin = s.FindKernel("Kernel_MinEntropy"), kIdx = s.FindKernel("Kernel_MinIndex");
                s.SetBuffer(kReset, "GlobalMin", minBuf);
                foreach (int k in new[] { kMin, kIdx }) { s.SetBuffer(k, "GlobalMin", minBuf); s.SetBuffer(k, "output", outBuf); }
                s.SetInt("totalCells", n);
                s.SetInt("seed", unchecked((int)seed));
                var min = new uint[2];
                for (int step = 0; step < steps; step++)
                {
                    s.SetInt("selectionStep", step);
                    s.Dispatch(kReset, 1, 1, 1);
                    s.Dispatch(kMin, (n + 63) / 64, 1, 1);
                    s.Dispatch(kIdx, (n + 63) / 64, 1, 1);
                    minBuf.GetData(min);
                    result[step] = (min[1], min[0] >> 24);
                }
            }
            finally { outBuf.Release(); minBuf.Release(); }
            return result;
        }

        /// <summary>Ties must be broken uniformly: no bias towards low cell indices (legacy: 6-bit noise, lowest index wins).</summary>
        [Test]
        public void TieBreakIsUniform()
        {
            const int n = 4096, steps = 2000;
            var picks = Select(Enumerable.Repeat(5u, n).ToArray(), 42, steps);
            var buckets = new int[8];
            foreach (var (cell, e) in picks) { Assert.AreEqual(5u, e); buckets[cell * 8 / n]++; }
            // Chi-square, 7 degrees of freedom: 24.3 is the 0.1 % critical value.
            double expected = steps / 8.0, chi2 = buckets.Sum(b => (b - expected) * (b - expected) / expected);
            Assert.Less(chi2, 24.3, "buckets: " + string.Join(", ", buckets));
        }

        /// <summary>The selected index is not packed into 18 bits any more: grids above 262,144 cells work.</summary>
        [Test]
        public void SelectsCellsAbove2Pow18()
        {
            const int n = 300000;
            uint[] e = Enumerable.Repeat(5u, n).ToArray();
            e[n - 1] = 2;
            var pick = Select(e, 7, 1)[0];
            Assert.AreEqual((uint)(n - 1), pick.cell);
            Assert.AreEqual(2u, pick.entropy);
            using (var solver = new GpuWavefrontSolver(Shader()))
                Assert.IsTrue(solver.CanSolve(TestProblems.Problem("Mercum", 80, 50, 80), out string why), why);
        }
    }
}

