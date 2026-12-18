using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Cpu;
using WFC.Solvers.Gpu;
using Debug = UnityEngine.Debug;

namespace WFC.Core.Tests
{
    /// <summary>
    /// Investigation, not a regression test (Explicit: runs only when selected by name).
    /// Why does one GPU-Wavefront-AC3 solve lose to CPU-Bitmask-AC3? Splits the GPU solve time into
    ///   dispatch  = empty dispatch + readback (host overhead),
    ///   select    = Kernel_TestSelect for the same number of steps on an all-free grid (upper bound of the argmin),
    ///   barriers  = Kernel_TestBarriers for the same number of levels (sync cost with no work),
    ///   work      = the rest (cell revisions, queue traffic, memory latency).
    /// Writes BenchmarkResults/profiling/wavefront_{gpu}_{time}.csv and logs a per-size summary.
    /// </summary>
    public class WavefrontProfiling
    {
        const string ShaderPath = "Assets/WFC/Solvers/Gpu/Shaders/WavefrontAc3.compute";
        const string SharedShaderPath = "Assets/WFC/Solvers/Gpu/Shaders/WavefrontAc3Shared.compute";
        static readonly string[] Tilesets = { "Colis", "Mercum", "Phobos", "Platum", "Regio" };
        static readonly (int x, int y, int z)[] Sizes = { (16, 8, 16), (32, 8, 32), (64, 8, 64) };
        const uint Seeds = 3;
        const int Repeats = 3; // microbenchmark repeats; the median is kept
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 120, MaxAttempts = 50 };

        [Test, Explicit, Category("Profiling")]
        public void ProfileWavefrontAgainstCpuAc3()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("No compute shader support.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(shader, ShaderPath);
            var sharedShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(SharedShaderPath);
            Assert.IsNotNull(sharedShader, SharedShaderPath);

            var csv = new StringBuilder();
            csv.AppendLine("gpu,cpu,tileset,x,y,z,cells,tiles,seed,status,attempts," +
                           "cpu_ms,cpu_collapses,cpu_revisions," +
                           "gpu_ms,gpu_collapses,gpu_revisions,levels,peak_queue,dispatches," +
                           "dispatch_ms,select_ms,barrier_ms,work_ms," +
                           "cpu_us_per_collapse,gpu_us_per_collapse,levels_per_collapse,revisions_per_level,thread_use_pct," +
                           "shared_ms,shared_levels,shared_same_map");
            var summary = new StringBuilder();
            string gpu = SystemInfo.graphicsDeviceName, cpu = SystemInfo.processorType;

            // Warm-up: compile/upload paths once.
            using (var warm = new GpuWavefrontSolver(shader)) warm.Solve(TestProblems.Problem("Mercum", 8, 4, 8), 1, Budget);
            using (var warm = new GpuWavefrontSharedSolver(sharedShader)) warm.Solve(TestProblems.Problem("Mercum", 8, 4, 8), 1, Budget);
            new CpuBitmaskAc3Solver().Solve(TestProblems.Problem("Mercum", 8, 4, 8), 1, Budget);
            double dispatchMs = Median(Repeats, () => TimeBarriers(shader, 0));

            foreach (var size in Sizes)
            {
                var rows = new List<double[]>(); // cpu_ms, gpu_ms, select, barrier, work, dispatch
                var sharedRows = new List<double>();
                foreach (string ts in Tilesets)
                {
                    WfcProblem p = TestProblems.Problem(ts, size.x, size.y, size.z);
                    if (!p.Tables.SupportsMask64) continue;
                    for (uint seed = 1; seed <= Seeds; seed++)
                    {
                        WfcResult c = new CpuBitmaskAc3Solver().Solve(p, seed, Budget);
                        WfcResult g;
                        long levels, peak;
                        using (var solver = new GpuWavefrontSolver(shader))
                        {
                            g = solver.Solve(p, seed, Budget);
                            levels = solver.LastPropagationLevels;
                            peak = solver.LastPeakQueue;
                        }
                        RunStats cs = c.Stats, gs = g.Stats;
                        string sharedMs = "", sharedLevels = "", sharedSame = "";
                        using (var sh = new GpuWavefrontSharedSolver(sharedShader))
                            if (sh.CanSolve(p, out _))
                            {
                                WfcResult r = sh.Solve(p, seed, Budget);
                                sharedMs = F(r.Stats.SolveMs);
                                sharedLevels = sh.LastPropagationLevels.ToString(CultureInfo.InvariantCulture);
                                sharedSame = (r.Status == g.Status && r.TileIds.SequenceEqual(g.TileIds)).ToString();
                                if (r.Status == SolveStatus.Success) sharedRows.Add(r.Stats.SolveMs);
                            }
                        long steps = gs.Collapses + gs.Attempts; // +1 final (empty) selection per attempt
                        double selectMs = Median(Repeats, () => TimeSelect(shader, p.CellCount, steps)) - dispatchMs;
                        double barrierMs = Median(Repeats, () => TimeBarriers(shader, levels)) - dispatchMs;
                        double hostMs = dispatchMs * gs.GpuDispatches;
                        double workMs = gs.SolveMs - hostMs - selectMs - barrierMs;
                        double threadUse = levels > 0 ? 100.0 * gs.PropagationSteps / (levels * 1024.0) : 0;

                        csv.AppendLine(string.Join(",", new object[]
                        {
                            Q(gpu), Q(cpu), ts, size.x, size.y, size.z, p.CellCount, p.Tables.TileCount, seed, g.Status, gs.Attempts,
                            F(cs.SolveMs), cs.Collapses, cs.PropagationSteps,
                            F(gs.SolveMs), gs.Collapses, gs.PropagationSteps, levels, peak, gs.GpuDispatches,
                            F(hostMs), F(selectMs), F(barrierMs), F(workMs),
                            F(1000 * cs.SolveMs / Math.Max(1, cs.Collapses)), F(1000 * gs.SolveMs / Math.Max(1, gs.Collapses)),
                            F((double)levels / Math.Max(1, gs.Collapses)), F((double)gs.PropagationSteps / Math.Max(1, levels)), F(threadUse),
                            sharedMs, sharedLevels, sharedSame,
                        }.Select(o => Convert.ToString(o, CultureInfo.InvariantCulture))));
                        if (g.Status == SolveStatus.Success && c.Status == SolveStatus.Success)
                            rows.Add(new[] { cs.SolveMs, gs.SolveMs, selectMs, barrierMs, workMs, hostMs, threadUse,
                                             (double)levels / Math.Max(1, gs.Collapses) });
                    }
                }
                if (rows.Count == 0) continue;
                double M(int i) => Med(rows.Select(r => r[i]));
                summary.AppendLine($"{size.x}x{size.y}x{size.z} (n={rows.Count}): CPU {M(0):F1} ms | GPU {M(1):F1} ms = " +
                                   $"select {M(2):F1} + barriers {M(3):F1} + work {M(4):F1} + host {M(5):F1} | " +
                                   $"levels/collapse {M(7):F1}, thread use {M(6):F2}%" +
                                   (sharedRows.Count > 0 ? $" | GPU shared state {Med(sharedRows):F1} ms" : ""));
            }

            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "BenchmarkResults", "profiling");
            Directory.CreateDirectory(dir);
            string safeGpu = new string(gpu.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
            string file = Path.Combine(dir, $"wavefront_{safeGpu}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllText(file, csv.ToString());
            Debug.Log($"[WavefrontProfiling] {gpu} / {cpu}\n{summary}CSV: {file}");
        }

        static double TimeSelect(ComputeShader s, int cells, long steps)
        {
            int k = s.FindKernel("Kernel_TestSelect");
            var masks = new uint[cells * 2];
            for (int i = 0; i < masks.Length; i++) masks[i] = 0xFFFFFFFFu;
            var maskBuf = new ComputeBuffer(cells, sizeof(uint) * 2);
            var chosenBuf = new ComputeBuffer(cells, sizeof(int));
            var outBuf = new ComputeBuffer((int)Math.Max(1, steps), sizeof(uint) * 2);
            try
            {
                maskBuf.SetData(masks);
                chosenBuf.SetData(Enumerable.Repeat(-1, cells).ToArray());
                s.SetBuffer(k, "Masks", maskBuf);
                s.SetBuffer(k, "Chosen", chosenBuf);
                s.SetBuffer(k, "TestOut", outBuf);
                s.SetInt("totalCells", cells);
                s.SetInt("testSteps", (int)steps);
                return TimeDispatch(s, k, outBuf);
            }
            finally { maskBuf.Release(); chosenBuf.Release(); outBuf.Release(); }
        }

        static double TimeBarriers(ComputeShader s, long iterations)
        {
            int k = s.FindKernel("Kernel_TestBarriers");
            var outBuf = new ComputeBuffer(1, sizeof(uint) * 2);
            try
            {
                s.SetBuffer(k, "TestOut", outBuf);
                s.SetInt("testSteps", (int)iterations);
                return TimeDispatch(s, k, outBuf);
            }
            finally { outBuf.Release(); }
        }

        /// <summary>Dispatch + blocking 8-byte readback, as GpuSolverBase.Sync does.</summary>
        static double TimeDispatch(ComputeShader s, int kernel, ComputeBuffer outBuf)
        {
            var one = new uint[2];
            var clock = Stopwatch.StartNew();
            s.Dispatch(kernel, 1, 1, 1);
            outBuf.GetData(one, 0, 0, 2);
            return clock.Elapsed.TotalMilliseconds;
        }

        static double Median(int n, Func<double> f) => Med(Enumerable.Range(0, n).Select(_ => f()));
        static double Med(IEnumerable<double> xs)
        {
            var a = xs.OrderBy(v => v).ToArray();
            return a.Length % 2 == 1 ? a[a.Length / 2] : 0.5 * (a[a.Length / 2 - 1] + a[a.Length / 2]);
        }
        static string F(double v) => v.ToString("F3", CultureInfo.InvariantCulture);
        static string Q(string v) => "\"" + v.Replace("\"", "'") + "\"";
    }
}
