using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using WFC.Benchmark;
using WFC.Benchmark.Editor;
using WFC3DMapGenerator;

namespace WFC.Core.Tests
{
    /// <summary>Step 7: the harness writes complete, parseable raw data for a small end-to-end suite.</summary>
    public class BenchmarkTests
    {
        string root;
        BenchmarkSuite suite;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "wfc_bench_test_" + Guid.NewGuid().ToString("N"));
            suite = ScriptableObject.CreateInstance<BenchmarkSuite>();
            suite.name = "TestSuite";
            suite.tilesets.Add(new BenchmarkSuite.TilesetEntry { tileset = Resources.Load<Tileset>("Tilesets/Mercum") });
            suite.gridSizes = new List<Vector3Int> { new Vector3Int(6, 4, 6) };
            suite.variants = new List<BenchmarkSuite.VariantEntry>
            {
                new BenchmarkSuite.VariantEntry { name = "CPU-Bitmask-AC3" },
                new BenchmarkSuite.VariantEntry { name = "GPU-Wavefront-AC3" },
                new BenchmarkSuite.VariantEntry { name = "GPU-Patch-List" }, // no shader assigned below -> Unsupported
            };
            BenchmarkSuiteEditor.AssignDefaultShaders(suite);
            suite.shaders.patchList = null;
            suite.seedCount = 3;
            suite.warmupRuns = 1;
            suite.maxSeconds = 30;
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(suite);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        static List<Dictionary<string, string>> ReadCsv(string path)
        {
            string[] lines = File.ReadAllLines(path);
            string[] header = Split(lines[0]);
            return lines.Skip(1).Select(l =>
            {
                string[] cols = Split(l);
                Assert.AreEqual(header.Length, cols.Length, $"column count in {Path.GetFileName(path)}: {l}");
                return header.Zip(cols, (h, c) => (h, c)).ToDictionary(x => x.h, x => x.c);
            }).ToList();
        }

        static string[] Split(string line)
        {
            var cols = new List<string>();
            var cur = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else if (ch == '"') quoted = false;
                    else cur.Append(ch);
                }
                else if (ch == '"') quoted = true;
                else if (ch == ',') { cols.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(ch);
            }
            cols.Add(cur.ToString());
            return cols.ToArray();
        }

        [Test]
        public void SmallSuiteWritesCompleteRawData()
        {
            var run = new BenchmarkRun(suite, root);
            run.RunToEnd();
            Assert.IsTrue(run.Finished);
            Assert.AreEqual(run.TotalRuns, run.CompletedRuns);

            var runs = ReadCsv(Path.Combine(run.OutputDirectory, "runs.csv"));
            CollectionAssert.AreEqual(ResultWriter.RunColumns, Split(File.ReadLines(Path.Combine(run.OutputDirectory, "runs.csv")).First()));
            // 2 supported variants x (1 warm-up + 3 seeds) + 1 Unsupported row.
            Assert.AreEqual(9, runs.Count);
            CollectionAssert.AreEqual(Enumerable.Range(0, 9).Select(i => i.ToString()), runs.Select(r => r["run_id"]));

            var unsupported = runs.Single(r => r["variant"] == "GPU-Patch-List");
            Assert.AreEqual("Unsupported", unsupported["status"]);
            Assert.AreEqual("", unsupported["seed"]);

            var measured = runs.Where(r => r["warmup"] == "0" && r["status"] != "Unsupported").ToList();
            Assert.AreEqual(6, measured.Count);
            foreach (var r in measured)
            {
                Assert.AreEqual("Success", r["status"], r["variant"] + " " + r["message"]);
                Assert.AreEqual("1", r["valid"]);
                Assert.AreEqual("144", r["cells"]);
                Assert.Greater(double.Parse(r["total_ms"], System.Globalization.CultureInfo.InvariantCulture), 0);
            }
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "1", "2", "3" }, measured.Select(r => r["seed"]));
            Assert.AreEqual(2, runs.Count(r => r["warmup"] == "1" && r["seed"] == "2147483648"));

            // Tile counts: one histogram per run with a map; each sums to the cell count.
            var counts = ReadCsv(Path.Combine(run.OutputDirectory, "tile_counts.csv"));
            foreach (var g in counts.GroupBy(c => c["run_id"]))
                Assert.AreEqual(144, g.Sum(c => int.Parse(c["count"])), "run " + g.Key);
            Assert.AreEqual(8, counts.Select(c => c["run_id"]).Distinct().Count());

            var tiles = ReadCsv(Path.Combine(run.OutputDirectory, "tiles.csv"));
            Assert.AreEqual(33, tiles.Count);
            Assert.AreEqual(1, tiles.Count(t => t["is_floor"] == "1"));

            var summary = ReadCsv(Path.Combine(run.OutputDirectory, "summary.csv"));
            Assert.AreEqual(2, summary.Count);
            Assert.IsTrue(summary.All(s => s["success_rate"] == "1"));

            var env = JsonUtility.FromJson<EnvironmentInfo>(File.ReadAllText(Path.Combine(run.OutputDirectory, "environment.json")));
            Assert.IsTrue(env.completed);
            Assert.AreEqual(3, env.seeds.Length);
            Assert.AreEqual(SystemInfo.graphicsDeviceName, env.gpu);
            Assert.AreEqual(40, env.commit.Length, "commit hash from git: " + env.commit);
        }

        [Test]
        public void CancelKeepsPartialResults()
        {
            var run = new BenchmarkRun(suite, root);
            var steps = run.Steps();
            Assert.IsTrue(steps.MoveNext());
            Assert.IsTrue(steps.MoveNext());
            run.Cancel();
            while (steps.MoveNext()) { }
            var runs = ReadCsv(Path.Combine(run.OutputDirectory, "runs.csv"));
            Assert.AreEqual(2, runs.Count);
            Assert.IsFalse(JsonUtility.FromJson<EnvironmentInfo>(File.ReadAllText(Path.Combine(run.OutputDirectory, "environment.json"))).completed);
        }

        [Test]
        public void EarlyStopSkipsRemainingRunsAfterConsecutiveBudgetHits()
        {
            // ADR-009: a budget no solve can meet -> warm-up + 2 seeds hit it, the third seed is written as Skipped.
            suite.variants = new List<BenchmarkSuite.VariantEntry> { new BenchmarkSuite.VariantEntry { name = "CPU-List" } };
            suite.gridSizes = new List<Vector3Int> { new Vector3Int(16, 4, 16) };
            suite.maxSeconds = 1e-6f;
            suite.stopAfterBudgetHits = 3;
            var run = new BenchmarkRun(suite, root);
            int steps = 0;
            var e = run.Steps();
            while (e.MoveNext()) steps++;
            Assert.AreEqual(3, steps, "one step per solver call; skipped runs are not steps");
            Assert.AreEqual(run.TotalRuns, run.CompletedRuns);

            var runs = ReadCsv(Path.Combine(run.OutputDirectory, "runs.csv"));
            CollectionAssert.AreEqual(new[] { "BudgetExhausted", "BudgetExhausted", "BudgetExhausted", BenchmarkRun.SkippedStatus },
                runs.Select(r => r["status"]));
            Assert.AreEqual("3", runs[3]["seed"]);
            Assert.AreEqual("0", runs[3]["attempts"]);
            var summary = ReadCsv(Path.Combine(run.OutputDirectory, "summary.csv")).Single();
            Assert.AreEqual("1", summary["skipped"]);
            Assert.AreEqual("0", summary["success_rate"]);
            Assert.AreEqual(3, JsonUtility.FromJson<EnvironmentInfo>(File.ReadAllText(Path.Combine(run.OutputDirectory, "environment.json"))).stopAfterBudgetHits);

            // 0 = off: every run executes.
            suite.stopAfterBudgetHits = 0;
            var all = new BenchmarkRun(suite, Path.Combine(root, "off"));
            all.RunToEnd();
            Assert.IsTrue(ReadCsv(Path.Combine(all.OutputDirectory, "runs.csv")).All(r => r["status"] == "BudgetExhausted"));
        }

        [Test]
        public void CheckReportsConfigurationErrors()
        {
            suite.tilesets[0].floorTile = "NOPE";
            suite.variants.Add(new BenchmarkSuite.VariantEntry { name = "CPU-Imaginary" });
            List<string> errors = BenchmarkRun.Check(suite);
            Assert.IsTrue(errors.Any(e => e.Contains("NOPE")), string.Join("; ", errors));
            Assert.IsTrue(errors.Any(e => e.Contains("CPU-Imaginary")), string.Join("; ", errors));
            Assert.Throws<InvalidOperationException>(() => new BenchmarkRun(suite, root).RunToEnd());
        }

        [Test]
        public void SyncVariantsListsEveryRegisteredSolverInOrder()
        {
            suite.variants.Clear();
            suite.variants.Add(new BenchmarkSuite.VariantEntry { name = "Gone" });
            suite.SyncVariants();
            CollectionAssert.AreEqual(SolverRegistry.All.Select(e => e.Name), suite.variants.Select(v => v.name));
        }

        /// <summary>ADR-012: every entry has a known family and its axes; families are contiguous and in family order.</summary>
        [Test]
        public void RegistryEntriesAreGroupedByFamily()
        {
            var order = SolverRegistry.All.Select(e => SolverRegistry.Families.ToList().IndexOf(e.Family)).ToList();
            Assert.IsTrue(order.All(i => i >= 0), "unknown family");
            CollectionAssert.IsOrdered(order);
            foreach (var e in SolverRegistry.All)
            {
                Assert.IsFalse(string.IsNullOrEmpty(e.Propagation) || string.IsNullOrEmpty(e.Domain) || string.IsNullOrEmpty(e.Execution), e.Name);
                if (e.SameMapsAs != null) Assert.IsNotNull(SolverRegistry.Find(e.SameMapsAs), e.Name);
                using (IWfcSolver s = e.Create(BenchmarkSuiteEditor.DefaultShaders())) Assert.AreEqual(e.Name, s.Name);
            }
            Assert.AreEqual("GPU wavefront", SolverRegistry.FamilyOf("GPU-Wavefront-AC3-Shared"));
            Assert.AreEqual("", SolverRegistry.FamilyOf("Gone"));
        }

        [Test]
        public void QuantileAndCsvQuoting()
        {
            double[] v = { 1, 2, 3, 4 };
            Assert.AreEqual(2.5, ResultWriter.Quantile(v, 0.5), 1e-12);
            Assert.AreEqual(1.75, ResultWriter.Quantile(v, 0.25), 1e-12);
            Assert.AreEqual("plain", ResultWriter.Csv("plain"));
            Assert.AreEqual("\"a,\"\"b\"\"\"", ResultWriter.Csv("a,\"b\""));
        }
    }
}
