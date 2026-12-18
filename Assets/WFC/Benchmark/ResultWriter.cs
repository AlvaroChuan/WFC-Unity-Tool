using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using WFC.Core;

namespace WFC.Benchmark
{
    /// <summary>One solver call as written to runs.csv (design 001: one row per run; aggregation happens offline).</summary>
    public sealed class RunRecord
    {
        public int RunId;
        public string Tileset;
        public int TileCount;
        public Vector3Int Size;
        public string Variant;
        public bool UsesGpu;
        public bool Warmup;
        public int RunIndex;     // 0-based within warm-ups or within measured runs of the configuration
        public uint? Seed;       // null for an Unsupported configuration row
        public string Status;
        public bool Valid;
        public ValidationReport Validation;
        public RunStats Stats;
        public double PrepMs;    // tileset preprocessing of this tileset (shared; excluded from total_ms)
        public long ManagedDeltaBytes;
        public string Message;

        public bool Success => Status == nameof(SolveStatus.Success) && Valid;
        public bool FirstAttemptSuccess => Success && Stats.Attempts == 1 && Stats.LocalRetries == 0;
    }

    /// <summary>
    /// Writes one experiment's files into its folder, row by row (flushed, so a cancelled run keeps what it measured):
    /// runs.csv, tile_counts.csv (optional), tiles.csv, environment.json, summary.csv (convenience only).
    /// Numbers use the invariant culture.
    /// </summary>
    public sealed class ResultWriter : IDisposable
    {
        public static readonly string[] RunColumns =
        {
            "run_id", "tileset", "tiles", "x", "y", "z", "cells", "family", "variant", "gpu", "warmup", "run", "seed",
            "status", "success", "valid", "unassigned", "adjacency_violations", "boundary_violations",
            "attempts", "local_retries", "contradictions", "first_attempt_success",
            "collapses", "propagation_steps", "prep_ms", "setup_ms", "solve_ms", "readback_ms", "total_ms",
            "gpu_dispatches", "host_syncs", "gpu_buffer_bytes", "managed_delta_bytes", "message",
        };

        public string Directory { get; }

        private readonly StreamWriter runs, tileCounts, tiles;
        private readonly List<RunRecord> measured = new List<RunRecord>();
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public ResultWriter(string directory, bool writeTileCounts)
        {
            Directory = directory;
            System.IO.Directory.CreateDirectory(directory);
            runs = Open("runs.csv", string.Join(",", RunColumns));
            tiles = Open("tiles.csv", "tileset,tile,name,weight,is_floor,is_ceiling,prep_ms");
            if (writeTileCounts) tileCounts = Open("tile_counts.csv", "run_id,tile,count");
        }

        private StreamWriter Open(string file, string header)
        {
            var w = new StreamWriter(Path.Combine(Directory, file), false, new UTF8Encoding(false));
            w.WriteLine(header);
            w.Flush();
            return w;
        }

        public void WriteTileset(string name, TileTables t, double prepMs)
        {
            for (int i = 0; i < t.TileCount; i++)
                tiles.WriteLine(string.Join(",", Csv(name), I(i), Csv(t.Tiles[i].Name), I(t.Weights[i]),
                    B(i == t.FloorTile), B(i == t.CeilingTile), D(prepMs)));
            tiles.Flush();
        }

        public void WriteRun(RunRecord r, int[] tileIds, int tileCount)
        {
            RunStats s = r.Stats ?? new RunStats();
            ValidationReport v = r.Validation;
            string[] cols =
            {
                I(r.RunId), Csv(r.Tileset), I(r.TileCount), I(r.Size.x), I(r.Size.y), I(r.Size.z),
                I(r.Size.x * r.Size.y * r.Size.z), Csv(SolverRegistry.FamilyOf(r.Variant)), Csv(r.Variant), B(r.UsesGpu), B(r.Warmup), I(r.RunIndex),
                r.Seed.HasValue ? r.Seed.Value.ToString(Inv) : "",
                r.Status, B(r.Success), B(r.Valid),
                v == null ? "" : I(v.UnassignedCells), v == null ? "" : I(v.AdjacencyViolations), v == null ? "" : I(v.BoundaryViolations),
                I(s.Attempts), I(s.LocalRetries), I(s.Contradictions), B(r.FirstAttemptSuccess),
                L(s.Collapses), L(s.PropagationSteps), D(r.PrepMs), D(s.SetupMs), D(s.SolveMs), D(s.ReadbackMs), D(s.TotalMs),
                I(s.GpuDispatches), I(s.HostSyncs), L(s.GpuBufferBytes), L(r.ManagedDeltaBytes), Csv(r.Message ?? ""),
            };
            runs.WriteLine(string.Join(",", cols));
            runs.Flush();

            if (tileCounts != null && tileIds != null)
            {
                var counts = new int[tileCount];
                foreach (int t in tileIds) if (t >= 0 && t < tileCount) counts[t]++;
                for (int t = 0; t < tileCount; t++)
                    if (counts[t] > 0) tileCounts.WriteLine($"{I(r.RunId)},{I(t)},{I(counts[t])}");
                tileCounts.Flush();
            }

            if (!r.Warmup && r.Seed.HasValue) measured.Add(r);
        }

        public void WriteEnvironment(EnvironmentInfo env) =>
            File.WriteAllText(Path.Combine(Directory, "environment.json"), JsonUtility.ToJson(env, true), new UTF8Encoding(false));

        /// <summary>
        /// Convenience only (design 001): per configuration, success rate, first-attempt rate and median / quartiles of
        /// total_ms over successful runs. Skipped runs (ADR-009) count as unsuccessful and are also counted apart.
        /// The raw runs.csv stays the source for every statistic. Rows follow the suite's variant order, which
        /// SyncVariants keeps in registry (family) order (ADR-012).
        /// </summary>
        public void WriteSummary()
        {
            var sb = new StringBuilder("tileset,x,y,z,family,variant,runs,skipped,success_rate,first_attempt_rate,median_total_ms,q1_total_ms,q3_total_ms\n");
            foreach (var g in measured.GroupBy(r => (r.Tileset, r.Size, r.Variant)))
            {
                var ok = g.Where(r => r.Success).Select(r => r.Stats.TotalMs).OrderBy(x => x).ToArray();
                int n = g.Count();
                sb.AppendLine(string.Join(",", Csv(g.Key.Tileset), I(g.Key.Size.x), I(g.Key.Size.y), I(g.Key.Size.z), Csv(SolverRegistry.FamilyOf(g.Key.Variant)), Csv(g.Key.Variant),
                    I(n), I(g.Count(r => r.Status == BenchmarkRun.SkippedStatus)), D((double)ok.Length / n), D((double)g.Count(r => r.FirstAttemptSuccess) / n),
                    ok.Length > 0 ? D(Quantile(ok, 0.5)) : "", ok.Length > 0 ? D(Quantile(ok, 0.25)) : "", ok.Length > 0 ? D(Quantile(ok, 0.75)) : ""));
            }
            File.WriteAllText(Path.Combine(Directory, "summary.csv"), sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>Linear interpolation between order statistics (type 7, the R / NumPy default).</summary>
        public static double Quantile(double[] sorted, double q)
        {
            double h = (sorted.Length - 1) * q;
            int lo = (int)Math.Floor(h);
            int hi = Math.Min(lo + 1, sorted.Length - 1);
            return sorted[lo] + (h - lo) * (sorted[hi] - sorted[lo]);
        }

        public void Dispose()
        {
            runs?.Dispose();
            tiles?.Dispose();
            tileCounts?.Dispose();
        }

        private static string I(int v) => v.ToString(Inv);
        private static string L(long v) => v.ToString(Inv);
        private static string D(double v) => v.ToString("0.####", Inv);
        private static string B(bool v) => v ? "1" : "0";

        /// <summary>RFC 4180 quoting when needed.</summary>
        public static string Csv(string s)
        {
            if (s == null) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
