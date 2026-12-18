using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Burst;
using WFC.Solvers.Chunks;
using WFC.Solvers.Cpu;
using WFC.Solvers.Gpu;

namespace WFC.Core.Tests
{
    /// <summary>Design 003 R3: multi-pass blocks as a seam strategy (valid worlds, order independence, solver twins).</summary>
    public class MultiPassBlockTests
    {
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 10 };
        static ComputeShader Shader(string file) => AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/WFC/Solvers/Gpu/Shaders/" + file);

        static void AssertSameTiles(WorldResult a, WorldResult b)
        {
            CollectionAssert.AreEquivalent(a.Tiles.Keys, b.Tiles.Keys);
            foreach (var kv in a.Tiles) CollectionAssert.AreEqual(kv.Value, b.Tiles[kv.Key], $"chunk {kv.Key}");
        }

        [Test]
        public void EveryTilesetHasAFlatBackground([ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            TileTables t = TestProblems.Tables(tileset);
            int[] col = SeamAnalysis.FlatColumn(t, 8);
            Assert.IsNotNull(col);
            var p = new WfcProblem(t, 6, 8, 6);
            var tiles = new int[p.CellCount];
            for (int i = 0; i < tiles.Length; i++) tiles[i] = col[i / 36];
            Assert.IsTrue(WfcValidator.Validate(p, tiles).IsValid, "flat background must be a valid world");
        }

        [Test]
        public void RefusesOddChunkSides()
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables("Mercum"), 7, 5, 8, 1);
            Assert.IsFalse(MultiPassBlockWorld.CanUse(spec, out string why));
            StringAssert.Contains("even", why);
        }

        /// <summary>A whole world: complete (no failed chunk), valid seams, every pass solved.</summary>
        [Test]
        public void WorldIsCompleteAndValid([ValueSource(typeof(TestProblems), nameof(TestProblems.TilesetNames))] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 11);
            using (var solver = new SequentialChunkSolver(new CpuBitmaskAc3Solver()))
            {
                WorldResult w = ChunkWorldGenerator.GenerateGridMultiPass(spec, solver, 4, 4, Budget);
                MultiPassStats s = w.MultiPass;
                Debug.Log($"[multipass] {tileset} 4x4 chunks of 8x5x8: blocks {string.Join("/", s.Blocks)} failed {s.TotalFailed} " +
                          $"background columns {w.BackgroundColumns} batches {w.Batches} ms {w.TotalMs:F0}");
                Assert.AreEqual(0, w.FailedChunks);
                Assert.IsTrue(w.Validation.IsValid, w.Validation.ToString());
                Assert.AreEqual(4, w.Batches, "one batch per pass");
                for (int pass = 0; pass < MultiPassBlockWorld.Passes; pass++) Assert.Greater(s.Blocks[pass], 0);
                Assert.AreEqual(16 * spec.CellsPerChunk, w.Tiles.Values.Sum(t => t.Length));
            }
        }

        /// <summary>Order independence (requirement 1): chunks requested one by one in another order, with tiny batches, match.</summary>
        [Test]
        public void ChunksDoNotDependOnRequestOrder([Values("Mercum", "Phobos")] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 3);
            var chunks = new List<ChunkCoord>();
            for (int z = -1; z <= 2; z++)
                for (int x = -1; x <= 2; x++) chunks.Add(new ChunkCoord(x, z));
            using (var solver = new SequentialChunkSolver(new CpuBitmaskAc3Solver()))
            {
                var a = new MultiPassBlockWorld(spec);
                a.Request(chunks);
                while (a.HasWork) a.Update(solver, Budget);

                var b = new MultiPassBlockWorld(spec);
                foreach (ChunkCoord c in Enumerable.Reverse(chunks))
                {
                    b.Request(new[] { c });
                    while (b.HasWork) b.Update(solver, Budget, maxBatch: 3);
                    Assert.IsTrue(b.IsReady(c));
                }
                foreach (ChunkCoord c in chunks)
                    CollectionAssert.AreEqual(a.ChunkTiles(c, out _), b.ChunkTiles(c, out _), $"chunk {c}");
            }
        }

        /// <summary>Asking for a chunk before its dependencies exist is a bug, not a silent background read.</summary>
        [Test]
        public void ChunkTilesThrowsWhenNotReady()
        {
            var lw = new MultiPassBlockWorld(new ChunkWorldSpec(TestProblems.Tables("Mercum"), 8, 5, 8, 1));
            Assert.IsFalse(lw.IsReady(new ChunkCoord(0, 0)));
            Assert.Throws<System.InvalidOperationException>(() => lw.ChunkTiles(new ChunkCoord(0, 0), out _));
        }

        /// <summary>The Burst batch solver gives the same multi-pass world as sequential CPU-Bitmask-AC3 (identical maps per block).</summary>
        [Test]
        public void BurstMatchesSequentialCpu([Values("Mercum", "Platum")] string tileset)
        {
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 7);
            WorldResult a, b;
            using (var s = new SequentialChunkSolver(new CpuBitmaskAc3Solver())) a = ChunkWorldGenerator.GenerateGridMultiPass(spec, s, 3, 3, Budget);
            using (var s = new BurstChunkBatchSolver()) b = ChunkWorldGenerator.GenerateGridMultiPass(spec, s, 3, 3, Budget);
            Assert.IsTrue(b.Validation.IsValid, b.Validation.ToString());
            AssertSameTiles(a, b);
        }

        /// <summary>
        /// Design 003 R3 benchmark (Explicit, minutes): ahead-of-time worlds with both seam strategies on the batched
        /// solvers. Output: BenchmarkResults/R3MultiPass_aot_*; summarise with Tools/benchmark/chunk_summary.py --by-method.
        /// </summary>
        [Test, Explicit, Category("Research")]
        public void R3Benchmark()
        {
            var suite = ScriptableObject.CreateInstance<WFC.Benchmark.ChunkSuite>();
            suite.name = "R3MultiPass";
            foreach (string ts in TestProblems.TilesetNames())
                suite.tilesets.Add(new WFC.Benchmark.BenchmarkSuite.TilesetEntry { tileset = Resources.Load<WFC3DMapGenerator.Tileset>("Tilesets/" + ts), enabled = true,
                    floorTile = "SOLID", ceilingTile = "EMPTY" });
            suite.chunkSize = new Vector3Int(16, 8, 16);
            suite.worldSizes = new List<Vector2Int> { new Vector2Int(4, 4), new Vector2Int(8, 8), new Vector2Int(16, 16) };
            suite.shaders = WFC.Benchmark.Editor.BenchmarkSuiteEditor.DefaultShaders();
            suite.SyncMethods();
            var keep = new HashSet<string> { "Seq:CPU-Bitmask-AC3", "CPU-Chunks-Bitmask-AC3-Burst", "GPU-Chunks-Wavefront-AC3-Shared" };
            foreach (var m in suite.methods) m.enabled = keep.Contains(m.name);
            suite.maxChunksForSequential = 16;
            suite.seedCount = 3;
            suite.warmupRuns = 1;
            suite.maxAttempts = 10;
            suite.notes = "design 003 R3: NeighbourEdges vs MultiPassBlocks";
            try
            {
                var run = new WFC.Benchmark.ChunkAheadOfTimeRun(suite);
                run.RunToEnd();
                Debug.Log("[R3] " + run.OutputDirectory);
            }
            finally { Object.DestroyImmediate(suite); }
        }

        /// <summary>The GPU batched solver gives the same multi-pass world as one GPU-Wavefront-AC3-Shared solve per block.</summary>
        [Test]
        public void GpuBatchedMatchesSequentialShared([Values("Mercum", "Platum")] string tileset)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shaders");
            var spec = new ChunkWorldSpec(TestProblems.Tables(tileset), 8, 5, 8, 7);
            WorldResult a, b;
            using (var s = new SequentialChunkSolver(new GpuWavefrontSharedSolver(Shader("WavefrontAc3Shared.compute"))))
                a = ChunkWorldGenerator.GenerateGridMultiPass(spec, s, 3, 3, Budget);
            using (var s = new GpuChunkBatchSolver(Shader("WavefrontAc3SharedBatched.compute")))
                b = ChunkWorldGenerator.GenerateGridMultiPass(spec, s, 3, 3, Budget);
            Assert.IsTrue(b.Validation.IsValid, b.Validation.ToString());
            AssertSameTiles(a, b);
        }
    }
}
