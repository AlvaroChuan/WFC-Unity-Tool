using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using WFC3DMapGenerator;

namespace WFC.Benchmark
{
    /// <summary>
    /// One experiment definition (design 001 "Benchmark configuration"): everything that defines a benchmark lives here,
    /// not in code. Every enabled (tileset × grid size × variant) configuration runs the warm-up seeds, then every seed.
    /// </summary>
    [CreateAssetMenu(menuName = "WFC/Benchmark Suite", fileName = "BenchmarkSuite")]
    public sealed class BenchmarkSuite : ScriptableObject
    {
        [Serializable]
        public sealed class TilesetEntry
        {
            public Tileset tileset;
            [Tooltip("Name of the tile forced on layer y = 0 (empty = no floor).")]
            public string floorTile = "SOLID";
            [Tooltip("Name of the tile forced on layer y = Y-1 (empty = no ceiling).")]
            public string ceilingTile = "EMPTY";
            public bool enabled = true;
        }

        [Serializable]
        public sealed class VariantEntry
        {
            public string name;
            public bool enabled = true;
        }

        [Header("Problems")]
        public List<TilesetEntry> tilesets = new List<TilesetEntry>();
        public List<Vector3Int> gridSizes = new List<Vector3Int> { new Vector3Int(16, 8, 16) };

        [Header("Variants (names from SolverRegistry)")]
        public List<VariantEntry> variants = new List<VariantEntry>();
        public GpuShaders shaders = new GpuShaders();

        [Header("Seeds")]
        [Tooltip("Used when the explicit list is empty: seeds firstSeed .. firstSeed + seedCount - 1.")]
        public int seedCount = 30;
        public int firstSeed = 1;
        [Tooltip("If not empty, exactly these seeds (same for every variant).")]
        public List<int> explicitSeeds = new List<int>();
        [Tooltip("Runs per configuration before the measured ones; written with warmup = 1 (design 001: 3).")]
        public int warmupRuns = 3;

        [Header("Budget per run")]
        public float maxSeconds = 120f;
        public int maxAttempts = 1000;

        [Header("Early stop (ADR-009)")]
        [Tooltip("After this many consecutive BudgetExhausted runs of one configuration (warm-ups included), its remaining " +
                 "runs are not executed and are written with status Skipped. 0 = off.")]
        public int stopAfterBudgetHits = 3;

        [Header("Output")]
        [Tooltip("Relative paths: project root in the Editor, the executable's folder in a player.")]
        public string outputFolder = "BenchmarkResults";
        [Tooltip("Per-run tile frequencies (tile_counts.csv) for the output-distribution metric.")]
        public bool writeTileCounts = true;

        [Header("Environment (free text, written with the results)")]
        public string machineLabel = "";
        public string powerPlan = "";
        [TextArea] public string notes = "";

        /// <summary>Seeds of the measured runs.</summary>
        public uint[] Seeds() =>
            explicitSeeds.Count > 0
                ? explicitSeeds.Select(s => unchecked((uint)s)).ToArray()
                : Enumerable.Range(0, Mathf.Max(0, seedCount)).Select(i => unchecked((uint)(firstSeed + i))).ToArray();

        /// <summary>Seeds of the warm-up runs: a fixed range disjoint from usual seed lists.</summary>
        public uint[] WarmupSeeds() =>
            Enumerable.Range(0, Mathf.Max(0, warmupRuns)).Select(i => 0x80000000u + (uint)i).ToArray();

        public IEnumerable<TilesetEntry> EnabledTilesets() => tilesets.Where(t => t.enabled && t.tileset != null);
        public IEnumerable<string> EnabledVariants() => variants.Where(v => v.enabled).Select(v => v.name);

        /// <summary>Total solver calls of the suite (warm-ups included), for progress and estimates.</summary>
        public int TotalRuns() =>
            EnabledTilesets().Count() * gridSizes.Count * EnabledVariants().Count() * (Seeds().Length + Mathf.Max(0, warmupRuns));

        /// <summary>Add registry variants missing from the list (enabled), drop names the registry no longer has.</summary>
        public void SyncVariants()
        {
            variants.RemoveAll(v => SolverRegistry.Find(v.name) == null);
            foreach (var e in SolverRegistry.All)
                if (variants.All(v => v.name != e.Name)) variants.Add(new VariantEntry { name = e.Name, enabled = true });
            variants.Sort((a, b) => IndexOf(a.name).CompareTo(IndexOf(b.name)));
        }

        private static int IndexOf(string name)
        {
            for (int i = 0; i < SolverRegistry.All.Count; i++) if (SolverRegistry.All[i].Name == name) return i;
            return int.MaxValue;
        }

        private void OnValidate() => SyncVariants();
    }
}
