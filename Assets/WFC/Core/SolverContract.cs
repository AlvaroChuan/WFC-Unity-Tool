using System;
using System.Threading;

namespace WFC.Core
{
    /// <summary>Limits for one run (design 001: wall-clock cap and max attempts).</summary>
    public sealed class SolveBudget
    {
        public double MaxSeconds = 120;
        public int MaxAttempts = 1000;
        public CancellationToken Cancellation = CancellationToken.None;

        public static SolveBudget Default => new SolveBudget();
    }

    public enum SolveStatus
    {
        Success,
        BudgetExhausted,   // time or attempt limit reached without a valid map
        Cancelled,
        Unsupported,       // the solver cannot handle this problem (e.g. > 64 tiles for a bitmask variant)
        Unsatisfiable,     // border constraints leave a cell with no tile (detected before solving, ADR-013)
    }

    /// <summary>
    /// Per-run measurements (design 001 "Metrics"). Times in milliseconds, wall clock.
    /// Counter units are documented per variant; they are comparable within a family, not across families.
    /// </summary>
    public sealed class RunStats
    {
        public int Attempts;            // full (re)starts, including the first one
        public int LocalRetries;        // block/layer-level retries that did not restart the whole map
        public int Contradictions;      // contradictions detected (each leads to a restart or a local retry)
        public long Collapses;          // cells collapsed by the solver (boundary cells excluded)
        public long PropagationSteps;   // sweep/AC-3: cell re-evaluations; AC-4: support removals processed
        public double SetupMs;          // allocation, uploads, initial state (first attempt)
        public double SolveMs;          // all attempts until success or budget end
        public double ReadbackMs;       // copying the final result into the tile array (GPU: device -> host)
        public int GpuDispatches;
        public int HostSyncs;           // blocking GPU -> CPU readbacks inside the solve
        public long GpuBufferBytes;

        public double TotalMs => SetupMs + SolveMs + ReadbackMs;
    }

    public sealed class WfcResult
    {
        public SolveStatus Status;
        /// <summary>Tile index per cell (problem index convention); -1 for undecided cells. Null if Unsupported.</summary>
        public int[] TileIds;
        public RunStats Stats = new RunStats();
        public string Message;

        public bool Success => Status == SolveStatus.Success;
    }

    /// <summary>
    /// A WFC variant as a pure-data solver (ADR-001). Implementations must not create GameObjects,
    /// must be deterministic for a given (problem, seed), and must report RunStats.
    /// </summary>
    public interface IWfcSolver : IDisposable
    {
        /// <summary>Stable variant name used in benchmark tables, e.g. "CPU-AC3-Bitmask".</summary>
        string Name { get; }

        bool CanSolve(WfcProblem problem, out string reason);

        WfcResult Solve(WfcProblem problem, uint seed, SolveBudget budget);
    }
}
