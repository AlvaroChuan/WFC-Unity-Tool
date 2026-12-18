using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using WFC.Core;

namespace WFC.Solvers.Gpu
{
    /// <summary>
    /// Shared plumbing for GPU variants: buffer bookkeeping (released on Dispose), counted dispatches and
    /// blocking readbacks (RunStats.GpuDispatches / HostSyncs), budget and timing.
    /// All GPU work is synchronous from the caller's view: no frame-paced callbacks inside a timed region (design 001).
    /// </summary>
    public abstract class GpuSolverBase : IWfcSolver
    {
        public abstract string Name { get; }

        protected readonly ComputeShader Shader;
        protected WfcProblem P;
        protected TileTables T;
        protected RunStats Stats;
        /// <summary>Run seed; kernels derive every random number from it with WfcRandom.hlsl (step 4).</summary>
        protected uint Seed;
        protected SolveBudget Budget;
        private Stopwatch clock;
        private readonly List<ComputeBuffer> buffers = new List<ComputeBuffer>();

        protected GpuSolverBase(ComputeShader shader)
        {
            Shader = shader;
        }

        /// <summary>True for variants that honour border constraints (design 002, ADR-013).</summary>
        protected virtual bool SupportsConstraints => false;

        public virtual bool CanSolve(WfcProblem problem, out string reason)
        {
            if (Shader == null) { reason = "No compute shader assigned."; return false; }
            if (!SupportsConstraints && problem.HasConstraints) { reason = "Border constraints are not supported by this variant."; return false; }
            if (!SystemInfo.supportsComputeShaders) { reason = "Compute shaders not supported on this device."; return false; }
            if (problem.HasFloor && problem.HasCeiling && problem.SizeY < 2) { reason = "Floor and ceiling need SizeY >= 2."; return false; }
            reason = null;
            return true;
        }

        public WfcResult Solve(WfcProblem problem, uint seed, SolveBudget budget)
        {
            var result = new WfcResult();
            Stats = result.Stats;
            if (!CanSolve(problem, out string reason))
            {
                result.Status = SolveStatus.Unsupported;
                result.Message = reason;
                return result;
            }
            if (problem.HasEmptyInitialDomain) return problem.UnsatisfiableResult();

            P = problem;
            T = problem.Tables;
            Budget = budget ?? SolveBudget.Default;
            Seed = seed;
            clock = Stopwatch.StartNew();
            try
            {
                Setup();
                Stats.SetupMs = clock.Elapsed.TotalMilliseconds;

                var solveClock = Stopwatch.StartNew();
                result.Status = Run();
                Stats.SolveMs = solveClock.Elapsed.TotalMilliseconds;

                var readClock = Stopwatch.StartNew();
                result.TileIds = ReadResult();
                Stats.ReadbackMs = readClock.Elapsed.TotalMilliseconds;
            }
            finally
            {
                ReleaseBuffers();
            }
            return result;
        }

        /// <summary>Create buffers, upload tile tables and the initial grid.</summary>
        protected abstract void Setup();
        /// <summary>Run until success, budget end or cancellation.</summary>
        protected abstract SolveStatus Run();
        /// <summary>Blocking device → host copy of the final grid as tile ids (-1 = undecided).</summary>
        protected abstract int[] ReadResult();

        protected ComputeBuffer CreateBuffer(int count, int stride, ComputeBufferType type = ComputeBufferType.Default)
        {
            var b = new ComputeBuffer(Math.Max(1, count), stride, type);
            buffers.Add(b);
            Stats.GpuBufferBytes += (long)b.count * stride;
            return b;
        }

        protected void Dispatch(int kernel, int x, int y, int z)
        {
            Shader.Dispatch(kernel, Math.Max(1, x), Math.Max(1, y), Math.Max(1, z));
            Stats.GpuDispatches++;
        }

        protected void DispatchIndirect(int kernel, ComputeBuffer args)
        {
            Shader.DispatchIndirect(kernel, args);
            Stats.GpuDispatches++;
        }

        /// <summary>Blocking readback inside the solve loop (counted as a host sync).</summary>
        protected void Sync<TData>(ComputeBuffer b, TData[] data) where TData : struct
        {
            b.GetData(data);
            Stats.HostSyncs++;
        }

        protected bool OutOfBudget(out SolveStatus status)
        {
            if (Budget.Cancellation.IsCancellationRequested) { status = SolveStatus.Cancelled; return true; }
            if (clock.Elapsed.TotalSeconds > Budget.MaxSeconds) { status = SolveStatus.BudgetExhausted; return true; }
            if (Stats.Attempts + Stats.LocalRetries > Budget.MaxAttempts) { status = SolveStatus.BudgetExhausted; return true; }
            status = SolveStatus.Success;
            return false;
        }

        private void ReleaseBuffers()
        {
            foreach (ComputeBuffer b in buffers) b.Release();
            buffers.Clear();
        }

        public virtual void Dispose() => ReleaseBuffers();
    }
}
