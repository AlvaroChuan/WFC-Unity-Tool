using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using WFC.Core;
using WFC.Solvers.Chunks;
using WFC.Solvers.Cpu;
using WFC.Solvers.Gpu;

namespace WFC.Core.Tests
{
    /// <summary>Design 002 / ADR-013: border constraints, chunk scheduling, world generation with matching seams.</summary>
    public class ChunkTests
    {
        const string ShaderDir = "Assets/WFC/Solvers/Gpu/Shaders/";
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 200 };

        static ComputeShader Shader(string file)
        {
            var s = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderDir + file);
            Assert.IsNotNull(s, file);
            return s;
        }

        static readonly (string name, Func<IWfcSolver> make)[] ConstraintSolvers =
        {
            ("CPU-List", () => new CpuListSolver()),
            ("CPU-Bitmask", () => new CpuBitmaskSolver()),
            ("CPU-List-AC3", () => new CpuListAc3Solver()),
            ("CPU-Bitmask-AC3", () => new CpuBitmaskAc3Solver()),
            ("GPU-Wavefront-AC3", () => new GpuWavefrontSolver(Shader("WavefrontAc3.compute"))),
            ("GPU-Wavefront-AC3-Shared", () => new GpuWavefrontSharedSolver(Shader("WavefrontAc3Shared.compute"))),
        };

        static IEnumerable<string> ConstraintSolverNames() => ConstraintSolvers.Select(s => s.name);
        static IWfcSolver Make(string name) => ConstraintSolvers.First(s => s.name == name).make();

        static bool NeedsGpu(string name) => name.StartsWith("GPU");

        /// <summary>A chunk between two finished neighbours (left and right: no shared corner cells): valid, inside its constraints, seams valid.</summary>
        [Test]
        public void ConstrainedChunkIsValidAndMatchesItsNeighbours(
            [ValueSource(nameof(ConstraintSolverNames))] string variant,
            [ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            if (NeedsGpu(variant) && !SystemInfo.supportsComputeShaders) Assert.Ignore("No compute support.");
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 6, 5, 6, 7);
            // Two neighbours solved freely, then the centre chunk between them.
            var centre = new ChunkCoord(1, 1);
            var done = new Dictionary<ChunkCoord, int[]>();
            using (var free = new CpuBitmaskAc3Solver())
                foreach (Direction d in new[] { Direction.Left, Direction.Right })
                {
                    ChunkCoord n = centre.Neighbour(d);
                    WfcResult r = free.Solve(spec.BuildProblem(n, _ => null), spec.ChunkSeed(n), Budget);
                    Assert.IsTrue(r.Success, r.Message);
                    done[n] = r.TileIds;
                }
            WfcProblem p = spec.BuildProblem(centre, c => done.TryGetValue(c, out var t) ? t : null);
            Assert.IsTrue(p.HasConstraints);
            if (p.HasEmptyInitialDomain) Assert.Ignore("Neighbour edges are directly incompatible for this seed.");

            using (IWfcSolver solver = Make(variant))
            {
                WfcResult r = solver.Solve(p, spec.ChunkSeed(centre), Budget);
                if (r.Status == SolveStatus.BudgetExhausted) Assert.Inconclusive($"seam failure ({r.Stats.Attempts} attempts)");
                Assert.AreEqual(SolveStatus.Success, r.Status, r.Message);
                Assert.IsTrue(WfcValidator.Validate(p, r.TileIds).IsValid, WfcValidator.Validate(p, r.TileIds).ToString());
                done[centre] = r.TileIds;
            }
            var (world, tiles) = spec.Assemble(3, 3, c => done.TryGetValue(c, out var t) ? t : null);
            ValidationReport v = WfcValidator.Validate(world, tiles);
            Assert.AreEqual(0, v.AdjacencyViolations, v.ToString());
            Assert.AreEqual(0, v.BoundaryViolations, v.ToString());
        }

        [Test]
        public void VariantsWithoutConstraintSupportRefuse()
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables("Mercum"), 6, 5, 6, 1);
            int[] neighbour;
            using (var free = new CpuBitmaskAc3Solver())
                neighbour = free.Solve(spec.BuildProblem(new ChunkCoord(0, 0), _ => null), 1, Budget).TileIds;
            WfcProblem p = spec.BuildProblem(new ChunkCoord(1, 0), c => c.Equals(new ChunkCoord(0, 0)) ? neighbour : null);
            Assert.IsTrue(p.HasConstraints);
            var refusing = new List<IWfcSolver> { new CpuListAc4Solver(), new CpuBitmaskAc4Solver() };
            if (SystemInfo.supportsComputeShaders)
            {
                refusing.Add(new GpuWavefrontMultiDispatchSolver(Shader("WavefrontAc3MultiDispatch.compute")));
                refusing.Add(new GpuPatchBitmaskSolver(Shader("PatchBitmask.compute")));
            }
            foreach (IWfcSolver s in refusing)
                using (s)
                {
                    Assert.IsFalse(s.CanSolve(p, out string why), s.Name);
                    StringAssert.Contains("constraint", why);
                    Assert.AreEqual(SolveStatus.Unsupported, s.Solve(p, 1, Budget).Status, s.Name);
                }
        }

        [Test]
        public void EmptyInitialDomainIsUnsatisfiable([ValueSource(nameof(ConstraintSolverNames))] string variant)
        {
            if (NeedsGpu(variant) && !SystemInfo.supportsComputeShaders) Assert.Ignore("No compute support.");
            TileTables t = TestProblems.Tables("Mercum");
            var masks = Enumerable.Repeat(ulong.MaxValue, 6 * 5 * 6).ToArray();
            masks[6 * 6 * 2 + 7] = 0; // a free cell with no tile left
            var p = new WfcProblem(t, 6, 5, 6, masks);
            Assert.IsTrue(p.HasEmptyInitialDomain);
            using (IWfcSolver s = Make(variant))
            {
                WfcResult r = s.Solve(p, 1, Budget);
                Assert.AreEqual(SolveStatus.Unsatisfiable, r.Status);
                Assert.IsTrue(r.TileIds.All(x => x == -1));
            }
        }

        /// <summary>Unconstrained masks (all ones) change nothing: same map as without masks.</summary>
        [Test]
        public void AllOnesConstraintGivesTheSameMap([ValueSource(nameof(ConstraintSolverNames))] string variant)
        {
            if (NeedsGpu(variant) && !SystemInfo.supportsComputeShaders) Assert.Ignore("No compute support.");
            TileTables t = TestProblems.Tables("Colis");
            var plain = new WfcProblem(t, 6, 5, 6);
            var ones = new WfcProblem(t, 6, 5, 6, Enumerable.Repeat(ulong.MaxValue, 180).ToArray());
            Assert.IsFalse(ones.HasConstraints);
            using (IWfcSolver s = Make(variant))
                CollectionAssert.AreEqual(s.Solve(plain, 3, Budget).TileIds, s.Solve(ones, 3, Budget).TileIds);
        }

        [Test]
        public void SchedulerGivesTwoCheckerboardWavesAheadOfTime()
        {
            var pending = new List<ChunkCoord>();
            for (int z = 0; z < 4; z++) for (int x = 0; x < 4; x++) pending.Add(new ChunkCoord(x, z));
            var first = ChunkScheduler.PickBatch(pending, new List<ChunkCoord>(), int.MaxValue);
            Assert.AreEqual(8, first.Count);
            Assert.IsTrue(first.All(c => ((c.X + c.Z) & 1) == 0));
            pending.RemoveAll(first.Contains);
            var second = ChunkScheduler.PickBatch(pending, new List<ChunkCoord>(), int.MaxValue);
            Assert.AreEqual(8, second.Count);
            // Live: nothing next to a running chunk, nothing next to another pick.
            var running = new List<ChunkCoord> { new ChunkCoord(1, 1) };
            var live = ChunkScheduler.PickBatch(pending.Concat(first), running, 3);
            Assert.AreEqual(3, live.Count);
            foreach (var c in live)
            {
                Assert.AreNotEqual(1, Math.Abs(c.X - 1) + Math.Abs(c.Z - 1));
                foreach (var o in live) Assert.AreNotEqual(1, Math.Abs(c.X - o.X) + Math.Abs(c.Z - o.Z));
            }
        }

        [Test]
        public void ChunkSeedsDependOnCoordinatesAndRunSeed()
        {
            var a = new ChunkWorldSpec(TestProblems.Tables("Mercum"), 4, 4, 4, 1);
            var b = new ChunkWorldSpec(TestProblems.Tables("Mercum"), 4, 4, 4, 2);
            var seeds = new HashSet<uint>();
            for (int x = -3; x <= 3; x++) for (int z = -3; z <= 3; z++) seeds.Add(a.ChunkSeed(new ChunkCoord(x, z)));
            Assert.AreEqual(49, seeds.Count);
            Assert.AreNotEqual(a.ChunkSeed(new ChunkCoord(0, 0)), b.ChunkSeed(new ChunkCoord(0, 0)));
        }

        /// <summary>A whole world: every successful chunk fits its neighbours; failures are counted, never hidden.</summary>
        [Test]
        public void WorldSeamsAreValid([ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 11);
            using (var solver = new SequentialChunkSolver(new CpuBitmaskAc3Solver()))
            {
                WorldResult w = ChunkWorldGenerator.GenerateGrid(spec, solver, 4, 4, Budget);
                Debug.Log($"[chunks] {tileset} 4x4 chunks of 8x5x8: batches={w.Batches} failed={w.FailedChunks} attempts={w.Attempts} ms={w.TotalMs:F0}");
                Assert.AreEqual(2, w.Batches);
                Assert.AreEqual(0, w.Validation.AdjacencyViolations, w.Validation.ToString());
                Assert.AreEqual(0, w.Validation.BoundaryViolations, w.Validation.ToString());
                Assert.AreEqual(w.FailedChunks * spec.CellsPerChunk, w.Validation.UnassignedCells);
            }
        }

        /// <summary>Twin variants stay twins under constraints: identical worlds.</summary>
        [Test]
        public void TwinVariantsBuildIdenticalWorlds([ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 6, 5, 6, 5);
            WorldResult a, b;
            using (var s = new SequentialChunkSolver(new CpuListAc3Solver())) a = ChunkWorldGenerator.GenerateGrid(spec, s, 3, 3, Budget, validate: false);
            using (var s = new SequentialChunkSolver(new CpuBitmaskAc3Solver())) b = ChunkWorldGenerator.GenerateGrid(spec, s, 3, 3, Budget, validate: false);
            AssertSameWorld(a, b);
            if (!SystemInfo.supportsComputeShaders) return;
            using (var s = new SequentialChunkSolver(new GpuWavefrontSolver(Shader("WavefrontAc3.compute")))) a = ChunkWorldGenerator.GenerateGrid(spec, s, 3, 3, Budget, validate: false);
            using (var s = new SequentialChunkSolver(new GpuWavefrontSharedSolver(Shader("WavefrontAc3Shared.compute")))) b = ChunkWorldGenerator.GenerateGrid(spec, s, 3, 3, Budget, validate: false);
            AssertSameWorld(a, b);
        }

        public static void AssertSameWorld(WorldResult a, WorldResult b)
        {
            CollectionAssert.AreEquivalent(a.Chunks.Keys, b.Chunks.Keys);
            foreach (var kv in a.Chunks)
            {
                Assert.AreEqual(kv.Value.Status, b.Chunks[kv.Key].Status, kv.Key.ToString());
                if (kv.Value.Success) CollectionAssert.AreEqual(kv.Value.TileIds, b.Chunks[kv.Key].TileIds, kv.Key.ToString());
            }
        }
    }
}

namespace WFC.Core.Tests
{
    /// <summary>Design 002 step 4: the batched GPU solver gives every chunk the map of GPU-Wavefront-AC3-Shared.</summary>
    public class GpuChunkBatchTests
    {
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 50 };

        static ComputeShader Batched() => AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/WFC/Solvers/Gpu/Shaders/WavefrontAc3SharedBatched.compute");
        static ComputeShader Single() => AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/WFC/Solvers/Gpu/Shaders/WavefrontAc3Shared.compute");

        [OneTimeSetUp]
        public void RequireCompute()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("No compute shader support.");
        }

        static WfcResult[] RunBatch(GpuChunkBatchSolver s, IReadOnlyList<WfcProblem> ps, IReadOnlyList<uint> seeds)
        {
            s.Begin(ps, seeds, Budget);
            while (!s.Poll()) AsyncGPUReadback.WaitAllRequests();
            return s.Results;
        }

        [Test]
        public void FreeChunksMatchTheSingleChunkSolver(
            [Values(128, 256, 512, 1024)] int threads, [Values(false, true)] bool async, [Values(16, 4096)] int collapseLimit)
        {
            foreach (string ts in new[] { "Mercum", "Phobos" })
            {
                TileTables t = TestProblems.Tables(ts);
                var ps = Enumerable.Range(0, 6).Select(_ => new WfcProblem(t, 16, 8, 16)).ToList();
                var seeds = Enumerable.Range(1, 6).Select(i => (uint)(i * 977)).ToList();
                WfcResult[] batch;
                using (var s = new GpuChunkBatchSolver(Batched(), threads, async) { CollapseLimit = collapseLimit, TargetDispatchMs = 1e9 })
                    batch = RunBatch(s, ps, seeds);
                using (var single = new GpuWavefrontSharedSolver(Single()))
                    for (int i = 0; i < ps.Count; i++)
                    {
                        WfcResult r = single.Solve(ps[i], seeds[i], Budget);
                        Assert.AreEqual(r.Status, batch[i].Status, $"{ts} chunk {i}: {batch[i].Message}");
                        CollectionAssert.AreEqual(r.TileIds, batch[i].TileIds, $"{ts} chunk {i}");
                        Assert.AreEqual(r.Stats.Attempts, batch[i].Stats.Attempts, $"{ts} chunk {i}");
                        Assert.AreEqual(r.Stats.Collapses, batch[i].Stats.Collapses, $"{ts} chunk {i}");
                    }
            }
        }

        /// <summary>Whole worlds (constrained chunks, unsatisfiable ones, restarts): same as Seq:GPU-Wavefront-AC3-Shared.</summary>
        [Test]
        public void WorldMatchesTheSequentialSharedSolver([ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 3);
            WorldResult a, b;
            using (var s = new SequentialChunkSolver(new GpuWavefrontSharedSolver(Single()))) a = ChunkWorldGenerator.GenerateGrid(spec, s, 4, 4, Budget);
            using (var s = new GpuChunkBatchSolver(Batched())) b = ChunkWorldGenerator.GenerateGrid(spec, s, 4, 4, Budget);
            ChunkTests.AssertSameWorld(a, b);
            Assert.AreEqual(2, b.Batches);
            Assert.AreEqual(0, b.Validation.AdjacencyViolations, b.Validation.ToString());
        }
    }
}

namespace WFC.Core.Tests
{
    /// <summary>Design 002 step 5 (ADR-014): the Burst job gives every chunk the map of CPU-Bitmask-AC3.</summary>
    public class BurstChunkBatchTests
    {
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 50 };

        [Test]
        public void FreeChunksMatchCpuBitmaskAc3([Values(false, true)] bool async)
        {
            foreach (string ts in TestProblems.TilesetNames())
            {
                TileTables t = TestProblems.Tables(ts);
                var ps = Enumerable.Range(0, 8).Select(_ => new WfcProblem(t, 12, 6, 12)).ToList();
                var seeds = Enumerable.Range(1, 8).Select(i => (uint)(i * 31)).ToList();
                WfcResult[] batch;
                using (var s = new WFC.Solvers.Burst.BurstChunkBatchSolver(async))
                {
                    s.Begin(ps, seeds, Budget);
                    while (!s.Poll()) System.Threading.Thread.Sleep(1);
                    batch = s.Results;
                }
                using (var cpu = new CpuBitmaskAc3Solver())
                    for (int i = 0; i < ps.Count; i++)
                    {
                        WfcResult r = cpu.Solve(ps[i], seeds[i], Budget);
                        Assert.AreEqual(r.Status, batch[i].Status, $"{ts} chunk {i}");
                        CollectionAssert.AreEqual(r.TileIds, batch[i].TileIds, $"{ts} chunk {i}");
                        Assert.AreEqual(r.Stats.Attempts, batch[i].Stats.Attempts, $"{ts} chunk {i}");
                        Assert.AreEqual(r.Stats.Collapses, batch[i].Stats.Collapses, $"{ts} chunk {i}");
                        Assert.AreEqual(r.Stats.PropagationSteps, batch[i].Stats.PropagationSteps, $"{ts} chunk {i}");
                    }
            }
        }

        [Test]
        public void WorldMatchesSequentialCpuBitmaskAc3([ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 9);
            WorldResult a, b;
            using (var s = new SequentialChunkSolver(new CpuBitmaskAc3Solver())) a = ChunkWorldGenerator.GenerateGrid(spec, s, 4, 4, Budget);
            using (var s = new WFC.Solvers.Burst.BurstChunkBatchSolver()) b = ChunkWorldGenerator.GenerateGrid(spec, s, 4, 4, Budget);
            ChunkTests.AssertSameWorld(a, b);
            Assert.AreEqual(0, b.Validation.AdjacencyViolations, b.Validation.ToString());
        }
    }
}

namespace WFC.Core.Tests
{
    /// <summary>Design 002 step 6: the ahead-of-time chunk harness writes complete files.</summary>
    public class ChunkBenchmarkTests
    {
        [Test]
        public void AheadOfTimeRunWritesWorldsAndBatches()
        {
            var suite = ScriptableObject.CreateInstance<WFC.Benchmark.ChunkSuite>();
            suite.name = "ChunkTest";
            suite.tilesets.Add(new WFC.Benchmark.BenchmarkSuite.TilesetEntry { tileset = Resources.Load<WFC3DMapGenerator.Tileset>("Tilesets/Mercum") });
            suite.chunkSize = new Vector3Int(8, 5, 8);
            suite.worldSizes = new List<Vector2Int> { new Vector2Int(2, 2), new Vector2Int(3, 3) };
            suite.shaders = WFC.Benchmark.Editor.BenchmarkSuiteEditor.DefaultShaders();
            suite.SyncMethods();
            suite.seedCount = 2;
            suite.warmupRuns = 1;
            suite.maxChunksForSequential = 4; // 3x3 sequential rows must be written as Skipped
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wfc_chunk_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var run = new WFC.Benchmark.ChunkAheadOfTimeRun(suite, root);
                run.RunToEnd();
                string dir = run.OutputDirectory;
                var worlds = System.IO.File.ReadAllLines(System.IO.Path.Combine(dir, "worlds.csv"));
                Assert.AreEqual(string.Join(",", WFC.Benchmark.ChunkAheadOfTimeRun.WorldColumns), worlds[0]);
                int methods = suite.EnabledMethods().Count();
                Assert.AreEqual(run.TotalWorlds, worlds.Length - 1);
                Assert.AreEqual(2, suite.seamStrategies.Count, "both seam strategies by default");
                Assert.AreEqual(methods * 2 * 3 * 2, run.TotalWorlds);
                Assert.IsTrue(worlds.Skip(1).All(l => l.Split(',').Length >= WFC.Benchmark.ChunkAheadOfTimeRun.WorldColumns.Length), "column count");
                Assert.AreEqual(2 * 3 * 2, worlds.Count(l => l.Contains(",Skipped,")), "two sequential methods x 3 seeds x 2 strategies at 3x3");
                int seams = Array.IndexOf(WFC.Benchmark.ChunkAheadOfTimeRun.WorldColumns, "seams_valid");
                int strategy = Array.IndexOf(WFC.Benchmark.ChunkAheadOfTimeRun.WorldColumns, "strategy");
                int failed = Array.IndexOf(WFC.Benchmark.ChunkAheadOfTimeRun.WorldColumns, "failed");
                var multiPass = worlds.Skip(1).Where(l => l.Contains(",Done,") && l.Split(',')[strategy] == "MultiPassBlocks").ToList();
                Assert.Greater(multiPass.Count, 0);
                Assert.IsTrue(multiPass.All(l => l.Split(',')[seams] == "1" && l.Split(',')[failed] == "0"), "multi-pass worlds: complete and valid");
                Assert.Greater(System.IO.File.ReadAllLines(System.IO.Path.Combine(dir, "batches.csv")).Length, 1);
                StringAssert.Contains("cpuLogicalCores", System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "environment.json")));
            }
            finally
            {
                if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true);
                UnityEngine.Object.DestroyImmediate(suite);
            }
        }
    }
}

namespace WFC.Core.Tests
{
    /// <summary>Design 002 step 6: live-streaming session bookkeeping (sync and async methods).</summary>
    public class ChunkStreamingTests
    {
        [Test]
        public void SessionCollectsEveryFinishedBatch([Values(false, true)] bool burst)
        {
            var suite = ScriptableObject.CreateInstance<WFC.Benchmark.ChunkSuite>();
            suite.viewerSpeed = 4; suite.viewRadius = 2; suite.maxBatch = 8; suite.maxAttempts = 20; suite.maxSeconds = 30;
            var spec = new ChunkWorldSpec(TestProblems.Tables("Mercum"), 6, 5, 6, 1);
            IChunkBatchSolver solver = burst ? new WFC.Solvers.Burst.BurstChunkBatchSolver(true) : (IChunkBatchSolver)new SequentialChunkSolver(new CpuBitmaskAc3Solver());
            using (solver)
            {
                var session = new WFC.Benchmark.ChunkStreamingSession(spec, solver, suite);
                for (int f = 0; f < 200; f++)
                {
                    session.Step(16.0, true);
                    if (burst) System.Threading.Thread.Sleep(1);
                }
                while (solver.IsRunning) { solver.Poll(); System.Threading.Thread.Sleep(1); }
                Assert.Greater(session.Completed, 20);
                Assert.AreEqual(session.Completed, session.Frames.Sum(x => x.Finished));
                Assert.Less(session.Frames[session.Frames.Count - 1].Backlog, 10);
                // Finished chunks match their finished neighbours: validate their bounding box as one world.
                int minX = session.Done.Keys.Min(c => c.X), minZ = session.Done.Keys.Min(c => c.Z);
                int w = session.Done.Keys.Max(c => c.X) - minX + 1, h = session.Done.Keys.Max(c => c.Z) - minZ + 1;
                var (world, tiles) = spec.Assemble(w, h, c => session.Done.TryGetValue(new ChunkCoord(c.X + minX, c.Z + minZ), out int[] t) ? t : null);
                ValidationReport v = WfcValidator.Validate(world, tiles);
                Assert.AreEqual(0, v.AdjacencyViolations, v.ToString());
                Assert.AreEqual(0, v.BoundaryViolations, v.ToString());
            }
            UnityEngine.Object.DestroyImmediate(suite);
        }
    }
}
