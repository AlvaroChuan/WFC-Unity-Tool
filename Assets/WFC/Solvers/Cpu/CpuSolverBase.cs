using System;
using System.Diagnostics;
using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Shared driver for the sequential CPU variants (design 001, step 2).
    /// Owns what must be identical across variants: attempt loop with full-map restart (ADR-003), budget checks,
    /// timing, cell selection (min remaining options, uniform tie-break, ADR-004) and tile choice (ADR-006).
    /// Subclasses implement the representation and propagation that make each variant distinct.
    ///
    /// Randomness: shared counter-based RNG (<see cref="WfcRandom"/>, step 4). Selection number k of the run (counted
    /// across attempts) draws its tie-break from key (seed, TieBreak, k) and its tile from (seed, TileChoice, k, cell).
    ///
    /// Selection (step 6): <see cref="EntropyBuckets"/> instead of a scan of all cells. Subclasses must change entropy
    /// only through <see cref="SetEntropy"/> and collapse only through <see cref="MarkCollapsed"/>.
    /// </summary>
    public abstract class CpuSolverBase : IWfcSolver
    {
        public abstract string Name { get; }

        protected WfcProblem P;
        protected TileTables T;
        protected int N;          // cells
        protected int TileCount;
        protected RunStats Stats;
        private uint seed;
        private uint selection;   // selections made in this run, across attempts
        private uint tileKey;     // key of the current selection's tile draw

        protected bool[] Collapsed;  // read-only for subclasses: use MarkCollapsed
        protected int[] Entropy;     // remaining option count per cell; read-only for subclasses: use SetEntropy
        protected int[] Chosen;      // tile per collapsed cell, -1 otherwise

        private readonly EntropyBuckets buckets = new EntropyBuckets();
        private SolveBudget budget;
        private Stopwatch clock;
        private const int BudgetCheckInterval = 64;

        /// <summary>True for variants that honour border constraints (design 002, ADR-013).</summary>
        protected virtual bool SupportsConstraints => false;

        public virtual bool CanSolve(WfcProblem problem, out string reason)
        {
            if (problem.HasFloor && problem.HasCeiling && problem.SizeY < 2)
            {
                reason = "Floor and ceiling need SizeY >= 2.";
                return false;
            }
            if (!SupportsConstraints && problem.HasConstraints)
            {
                reason = "Border constraints are not supported by this variant.";
                return false;
            }
            reason = null;
            return true;
        }

        public WfcResult Solve(WfcProblem problem, uint seed, SolveBudget solveBudget)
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
            N = problem.CellCount;
            TileCount = T.TileCount;
            budget = solveBudget ?? SolveBudget.Default;
            this.seed = seed;
            selection = 0;
            clock = Stopwatch.StartNew();

            Collapsed = new bool[N];
            Entropy = new int[N];
            Chosen = new int[N];
            Allocate();
            Stats.SetupMs = clock.Elapsed.TotalMilliseconds;

            var solveClock = Stopwatch.StartNew();
            result.Status = SolveStatus.BudgetExhausted;
            while (true)
            {
                if (budget.Cancellation.IsCancellationRequested) { result.Status = SolveStatus.Cancelled; break; }
                if (Stats.Attempts >= budget.MaxAttempts || clock.Elapsed.TotalSeconds > budget.MaxSeconds) break;

                Stats.Attempts++;
                Array.Clear(Collapsed, 0, N);
                for (int c = 0; c < N; c++) { Chosen[c] = -1; Entropy[c] = TileCount; }
                buckets.Reset(N, TileCount);

                AttemptOutcome outcome = RunAttempt();
                if (outcome == AttemptOutcome.Success) { result.Status = SolveStatus.Success; break; }
                if (outcome == AttemptOutcome.Aborted)
                {
                    result.Status = budget.Cancellation.IsCancellationRequested ? SolveStatus.Cancelled : SolveStatus.BudgetExhausted;
                    break;
                }
                Stats.Contradictions++;
            }
            Stats.SolveMs = solveClock.Elapsed.TotalMilliseconds;

            var readClock = Stopwatch.StartNew();
            result.TileIds = (int[])Chosen.Clone();
            Stats.ReadbackMs = readClock.Elapsed.TotalMilliseconds;
            return result;
        }

        protected enum AttemptOutcome { Success, Contradiction, Aborted }

        /// <summary>Allocate per-run arrays (sized by N and TileCount).</summary>
        protected abstract void Allocate();

        /// <summary>One attempt from the initial state: init, boundary, collapse/propagate until done or contradiction.</summary>
        protected abstract AttemptOutcome RunAttempt();

        /// <summary>True when the run must stop (time or cancellation); call periodically inside long attempts.</summary>
        protected bool BudgetExceeded()
        {
            if ((Stats.Collapses % BudgetCheckInterval) != 0) return false;
            return budget.Cancellation.IsCancellationRequested || clock.Elapsed.TotalSeconds > budget.MaxSeconds;
        }

        /// <summary>Update the remaining-option count of cell c (keeps the selection structure in step).</summary>
        protected void SetEntropy(int c, int e)
        {
            if (Entropy[c] == e) return; // the sweep variants re-set every cell every sweep
            Entropy[c] = e;
            if (!Collapsed[c]) buckets.Set(c, e);
        }

        /// <summary>Fix cell c to tile: it leaves the selection structure. Entropy is set to 1.</summary>
        protected void MarkCollapsed(int c, int tile)
        {
            Entropy[c] = 1;
            Collapsed[c] = true;
            Chosen[c] = tile;
            buckets.Collapse(c);
        }

        /// <summary>
        /// ADR-004: among uncollapsed cells, the minimum remaining-option count; ties broken uniformly at random.
        /// Returns -1 if every cell is collapsed. <paramref name="minEntropy"/> = 0 signals a contradiction.
        /// </summary>
        protected int SelectCell(out int minEntropy)
        {
            if (!buckets.Min(out minEntropy, out int ties)) return -1;
            uint k = selection++;
            tileKey = WfcRandom.Mix(WfcRandom.Key(seed, WfcRandom.TileChoice), k);
            return buckets.At(minEntropy, WfcRandom.Range(WfcRandom.Mix(WfcRandom.Key(seed, WfcRandom.TieBreak), k), ties));
        }

        /// <summary>Random value for the tile choice of <paramref name="cell"/>, the cell just returned by SelectCell.</summary>
        protected uint TileDraw(int cell) => WfcRandom.Mix(tileKey, (uint)cell);

        /// <summary>CPU solvers hold only managed arrays.</summary>
        public virtual void Dispose() { }
    }
}
