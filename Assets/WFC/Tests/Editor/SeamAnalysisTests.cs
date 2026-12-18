using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Cpu;

namespace WFC.Core.Tests
{
    /// <summary>Regression tests for <see cref="SeamAnalysis"/> on hand-made tables.</summary>
    public class SeamAnalysisTests
    {
        [Test]
        public void CornerGapFoundAndColumnInfeasible()
        {
            // Tiles 0 and 1 never sit next to each other horizontally; same tile always may. A corner between a 0 and a 1 is empty.
            TileTables t = TileTables.FromAdjacency(2, (a, d, b) => !d.IsHorizontal() || a == b, new[] { 1, 1 });
            List<SeamAnalysis.CornerGap> gaps = SeamAnalysis.CornerPairs(t);
            Assert.AreEqual(8, gaps.Count); // 4 corner kinds x (0,1) and (1,0)
            SeamAnalysis.ColumnCheck c = SeamAnalysis.CornerColumn(t, Direction.Left, new[] { 0, 0, 1 }, Direction.Down, new[] { 0, 1, 1 });
            Assert.AreEqual(1, c.EmptyLayer);
            Assert.IsFalse(c.Feasible);
            Assert.IsTrue(SeamAnalysis.CornerColumn(t, Direction.Left, new[] { 0, 1 }, Direction.Down, new[] { 0, 1 }).Feasible);
        }

        [Test]
        public void VerticalChainCanFailWithoutEmptyLayer()
        {
            // Vertically only equal tiles stack; layer 0 forces tile 0 at the corner, layer 1 only allows tile 1.
            TileTables t = TileTables.FromAdjacency(2, (a, d, b) => d.IsHorizontal() ? a == b : a == b, new[] { 1, 1 });
            SeamAnalysis.ColumnCheck c = SeamAnalysis.CornerColumn(t, Direction.Left, new[] { 0, 1 }, Direction.Down, new[] { 0, 1 });
            Assert.AreEqual(-1, c.EmptyLayer);
            Assert.IsFalse(c.Feasible);
        }

        [Test]
        public void RealTilesetSuggestionsCoverEveryGap()
        {
            TileTables t = TestProblems.Tables("Mercum");
            List<SeamAnalysis.CornerGap> gaps = SeamAnalysis.CornerPairs(t);
            List<SeamAnalysis.MissingTile> s = SeamAnalysis.Suggest(t, gaps);
            Assert.AreEqual(gaps.Count, s.Sum(m => m.Gaps));
        }
    }

    /// <summary>
    /// Design 003 R1 (investigation, Explicit). Per tileset: corner gaps of the tile tables, how often real chunk faces
    /// hit them (columns from independent 16x8x16 CPU-Bitmask-AC3 solves, as the ADR-013 second wave sees them), the 1x2
    /// edge property, and the suggested missing tiles ranked by observed failures.
    /// Writes BenchmarkResults/seams/r1_summary.csv and r1_missing_{tileset}.csv.
    /// </summary>
    public class SeamTilesetDiagnosis
    {
        const int X = 16, Y = 8, Z = 16;
        const int Chunks = 24;
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 60, MaxAttempts = 200 };

        [Test, Explicit, Category("Research")]
        public void DiagnoseTilesets()
        {
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "BenchmarkResults", "seams");
            Directory.CreateDirectory(dir);
            var inv = CultureInfo.InvariantCulture;
            var summary = new StringBuilder();
            summary.AppendLine("tileset,tiles,pairs,corner_gap_pairs,corner_gap_rate,exclusion_only_pairs,missing_tiles," +
                               "observed_corners,observed_empty_layer_rate,observed_infeasible_rate,predicted_chunk_fail_4_corners," +
                               "tiles_for_90pct_observed,diag_triples,diag_gaps,edge_gap_pairs,observed_edge_pairs,observed_edge_gap_rate");
            var log = new StringBuilder("[Seams R1]\n");

            foreach (string ts in TestProblems.TilesetNames())
            {
                WfcProblem p = TestProblems.Problem(ts, X, Y, Z);
                TileTables t = p.Tables;
                if (!t.SupportsMask64) continue;

                // Independent chunks.
                var maps = new List<int[]>();
                for (uint seed = 1; maps.Count < Chunks && seed < 200; seed++)
                {
                    WfcResult r = new CpuBitmaskAc3Solver().Solve(p, seed, Budget);
                    if (r.Status == SolveStatus.Success) maps.Add(r.TileIds);
                }

                // Corner columns: corner of chunk C between its X-side neighbour (map i) and Z-side neighbour (map j), i != j.
                var observed = new Dictionary<(Direction, Direction, int, int), int>();
                int corners = 0, emptyLayer = 0, infeasible = 0;
                var perKindFail = new Dictionary<string, (int fail, int all)>();
                foreach (var (dx, dz) in SeamAnalysis.CornerKinds)
                {
                    int cx = dx == Direction.Left ? 0 : X - 1, cz = dz == Direction.Down ? 0 : Z - 1;
                    int ax = dx == Direction.Left ? X - 1 : 0;     // neighbour cell across the X face
                    int bz = dz == Direction.Down ? Z - 1 : 0;     // neighbour cell across the Z face
                    int fail = 0, all = 0;
                    for (int i = 0; i < maps.Count; i++)
                        for (int j = 0; j < maps.Count; j++)
                        {
                            if (i == j) continue;
                            var colA = new int[Y];
                            var colB = new int[Y];
                            for (int y = 0; y < Y; y++)
                            {
                                colA[y] = maps[i][ax + cz * X + y * X * Z];
                                colB[y] = maps[j][cx + bz * X + y * X * Z];
                                if (SeamAnalysis.CornerCandidates(t, dx, colA[y], dz, colB[y]) == 0)
                                {
                                    var key = (dx, dz, colA[y], colB[y]);
                                    observed.TryGetValue(key, out int k);
                                    observed[key] = k + 1;
                                }
                            }
                            SeamAnalysis.ColumnCheck c = SeamAnalysis.CornerColumn(t, dx, colA, dz, colB);
                            corners++; all++;
                            if (c.EmptyLayer >= 0) emptyLayer++;
                            if (!c.Feasible) { infeasible++; fail++; }
                        }
                    perKindFail[SeamAnalysis.CornerName(dx, dz)] = (fail, all);
                }
                double survive = 1;
                foreach (var kv in perKindFail) survive *= 1 - (double)kv.Value.fail / kv.Value.all;

                // Gaps and suggestions, weighted by observed empty corner layers.
                List<SeamAnalysis.CornerGap> gaps = SeamAnalysis.CornerPairs(t);
                List<SeamAnalysis.MissingTile> missing = SeamAnalysis.Suggest(t, gaps,
                    g => observed.TryGetValue((g.Dx, g.Dz, g.A, g.B), out int k) ? k : 0);
                double totalObs = missing.Sum(m => m.Weight), acc = 0;
                int for90 = 0;
                foreach (SeamAnalysis.MissingTile m in missing)
                {
                    if (totalObs <= 0 || acc >= 0.9 * totalObs) break;
                    acc += m.Weight; for90++;
                }

                // Edge pairs (1x2), and how often real seams contain them.
                List<SeamAnalysis.EdgeGap> edges = SeamAnalysis.EdgePairs(t);
                var edgeSet = new HashSet<(Direction, Direction, int, int)>(edges.Select(e => (e.Face, e.Along, e.A, e.B)));
                int edgeObs = 0, edgeHit = 0;
                foreach (int[] m in maps)
                    for (int y = 1; y < Y - 1; y++)
                    {
                        // Face toward the free chunk: neighbour's east column (x = X-1) faces a chunk whose cells see it on their Left.
                        for (int z = 0; z + 1 < Z; z++)
                        {
                            edgeObs += 2;
                            if (edgeSet.Contains((Direction.Left, Direction.Up, m[X - 1 + z * X + y * X * Z], m[X - 1 + (z + 1) * X + y * X * Z]))) edgeHit++;
                            if (edgeSet.Contains((Direction.Right, Direction.Up, m[0 + z * X + y * X * Z], m[0 + (z + 1) * X + y * X * Z]))) edgeHit++;
                        }
                        for (int x = 0; x + 1 < X; x++)
                        {
                            edgeObs += 2;
                            if (edgeSet.Contains((Direction.Down, Direction.Right, m[x + (Z - 1) * X + y * X * Z], m[x + 1 + (Z - 1) * X + y * X * Z]))) edgeHit++;
                            if (edgeSet.Contains((Direction.Up, Direction.Right, m[x + y * X * Z], m[x + 1 + y * X * Z]))) edgeHit++;
                        }
                    }

                int diagGaps = SeamAnalysis.DiagonalCompletionGaps(t, out int triples);
                int n = t.TileCount;
                int pairs = 4 * n * n;
                summary.AppendLine(string.Join(",", ts, n, pairs, gaps.Count, ((double)gaps.Count / pairs).ToString("F4", inv),
                    gaps.Count(g => g.ExclusionOnly), missing.Count, corners,
                    ((double)emptyLayer / corners).ToString("F4", inv), ((double)infeasible / corners).ToString("F4", inv),
                    (1 - survive).ToString("F4", inv), for90, triples, diagGaps, edges.Count, edgeObs, ((double)edgeHit / edgeObs).ToString("F5", inv)));

                var mcsv = new StringBuilder("rank,left_face_needs,down_face_needs,exclusion_only,gap_pairs,observed_empty_layers,examples\n");
                int rank = 0;
                foreach (SeamAnalysis.MissingTile m in missing)
                    mcsv.AppendLine(string.Join(",", ++rank, Q(m.LeftNeed), Q(m.DownNeed), m.ExclusionOnly, m.Gaps,
                        m.Weight.ToString("F0", inv), Q(string.Join("; ", m.Examples))));
                File.WriteAllText(Path.Combine(dir, $"r1_missing_{ts}.csv"), mcsv.ToString());

                log.AppendLine($"{ts}: {n} tiles, {maps.Count} chunks. Corner gaps {gaps.Count}/{pairs} pairs ({100.0 * gaps.Count / pairs:F1} %, " +
                               $"{gaps.Count(g => g.ExclusionOnly)} only by exclusions) -> {missing.Count} missing tiles, {for90} cover 90 % of observed. " +
                               $"Observed corners: empty layer {100.0 * emptyLayer / corners:F1} %, infeasible column {100.0 * infeasible / corners:F1} %, " +
                               $"predicted 2nd-wave chunk failure {100 * (1 - survive):F1} %. 2x2 with consistent diagonal: {diagGaps}/{triples} gaps. Edge 1x2 gaps {edges.Count} pairs, " +
                               $"observed on seams {100.0 * edgeHit / edgeObs:F3} %.");
                foreach (SeamAnalysis.MissingTile m in missing.Take(5))
                    log.AppendLine($"    {m.Weight,6:F0} obs  {m}{(m.ExclusionOnly ? "  [exclusion only]" : "")}  e.g. {m.Examples[0]}");
            }

            File.WriteAllText(Path.Combine(dir, "r1_summary.csv"), summary.ToString());
            Debug.Log(log.ToString());
        }

        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
