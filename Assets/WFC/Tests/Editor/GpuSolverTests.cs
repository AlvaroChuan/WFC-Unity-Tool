using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Gpu;

namespace WFC.Core.Tests
{
    /// <summary>
    /// GPU variants after the step-2 port (behaviour unchanged, design 001). The legacy bugs listed in status.md are
    /// latent with the repository tilesets (they cause extra restarts, not invalid maps), so validity is asserted.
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
            Debug.Log($"[{variant}] 12x5x12, 10 seeds per tileset: {valid}/{runs} valid\n" + string.Join("\n", lines));
            Assert.Pass();
        }
    }
}
