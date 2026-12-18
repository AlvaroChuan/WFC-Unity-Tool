using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using WFC.Solvers.Chunks;

namespace WFC.Benchmark
{
    /// <summary>
    /// Chunk-world experiment (design 002). Ahead of time: every (tileset × world size × method × seed) world.
    /// Live streaming: every (tileset × streaming method) runs a viewer for a fixed time in play mode.
    /// </summary>
    [CreateAssetMenu(menuName = "WFC/Chunk Suite", fileName = "ChunkSuite")]
    public sealed class ChunkSuite : ScriptableObject
    {
        [Header("Problems")]
        public List<BenchmarkSuite.TilesetEntry> tilesets = new List<BenchmarkSuite.TilesetEntry>();
        public Vector3Int chunkSize = new Vector3Int(16, 8, 16);
        public GpuShaders shaders = new GpuShaders();

        [Header("Ahead of time")]
        [Tooltip("World sizes in chunks (X, Z).")]
        public List<Vector2Int> worldSizes = new List<Vector2Int> { new Vector2Int(4, 4), new Vector2Int(8, 8), new Vector2Int(16, 16) };
        [Tooltip("Names from ChunkSolverRegistry.")]
        public List<BenchmarkSuite.VariantEntry> methods = new List<BenchmarkSuite.VariantEntry>();
        [Tooltip("Seam strategies (design 003): ADR-013 neighbour edges and/or multi-pass blocks. Every world runs once per strategy.")]
        public List<SeamStrategy> seamStrategies = new List<SeamStrategy> { SeamStrategy.NeighbourEdges, SeamStrategy.MultiPassBlocks };
        public int seedCount = 5;
        public int firstSeed = 1;
        public int warmupRuns = 1;
        [Tooltip("Skip the sequential baselines above this many chunks (they take minutes).")]
        public int maxChunksForSequential = 64;

        [Header("Budget")]
        [Tooltip("Per batch (all chunks of one wave).")]
        public float maxSeconds = 120f;
        [Tooltip("Per chunk.")]
        public int maxAttempts = 50;

        [Header("Live streaming (play mode)")]
        public List<BenchmarkSuite.VariantEntry> streamingMethods = new List<BenchmarkSuite.VariantEntry>();
        [Tooltip("Viewer speed along +X, in chunks per second.")]
        public float viewerSpeed = 2f;
        [Tooltip("Chunks within this radius (in chunks) of the viewer must exist.")]
        public int viewRadius = 6;
        [Tooltip("Most chunks started per batch.")]
        public int maxBatch = 64;
        public float streamingSeconds = 20f;
        [Tooltip("Frames before measuring (device warm-up).")]
        public int streamingWarmupFrames = 30;

        [Header("Output")]
        public string outputFolder = "BenchmarkResults";
        public string machineLabel = "";
        [TextArea] public string notes = "";

        public IEnumerable<BenchmarkSuite.TilesetEntry> EnabledTilesets() => tilesets.Where(t => t.enabled && t.tileset != null);
        public IEnumerable<string> EnabledMethods() => methods.Where(m => m.enabled).Select(m => m.name);
        public IEnumerable<string> EnabledStreamingMethods() => streamingMethods.Where(m => m.enabled).Select(m => m.name);

        public uint[] Seeds() => Enumerable.Range(0, Mathf.Max(0, seedCount)).Select(i => unchecked((uint)(firstSeed + i))).ToArray();
        public uint[] WarmupSeeds() => Enumerable.Range(0, Mathf.Max(0, warmupRuns)).Select(i => 0x80000000u + (uint)i).ToArray();

        /// <summary>Add registry methods missing from both lists; drop unknown names.</summary>
        public void SyncMethods()
        {
            foreach (var list in new[] { methods, streamingMethods })
            {
                list.RemoveAll(v => ChunkSolverRegistry.Find(v.name) == null);
                foreach (var e in ChunkSolverRegistry.All)
                    if (list.All(v => v.name != e.Name))
                        list.Add(new BenchmarkSuite.VariantEntry { name = e.Name, enabled = list == methods || e.NonBlocking });
            }
        }

        private void OnValidate() => SyncMethods();
    }
}
