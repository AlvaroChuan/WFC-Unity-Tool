using System.Collections.Generic;
using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Shared AC-3 queue logic of legacy WaveFunction3DAC3 / WaveFunction3DBitmaskAC3.
    /// Boundary cells seed the queue; after each collapse its neighbours are enqueued and the queue is processed
    /// until empty. A cell whose domain shrinks enqueues its neighbours. PropagationSteps = cell evaluations.
    /// Border constraints (ADR-013): constrained cells start from their initial mask and seed the queue like forced cells.
    /// </summary>
    public abstract class CpuAc3SolverBase : CpuSolverBase
    {
        private Queue<int> queue;
        private bool[] inQueue;

        protected override bool SupportsConstraints => true;

        protected override void Allocate()
        {
            queue = new Queue<int>();
            inQueue = new bool[N];
            AllocateDomains();
        }

        protected abstract void AllocateDomains();
        protected abstract void ResetDomains();
        protected abstract void Fix(int c, int tile);
        /// <summary>Narrow free cell c to mask (its initial constrained domain) and update its entropy.</summary>
        protected abstract void Restrict(int c, ulong mask);
        protected abstract int Choose(int c);
        /// <summary>Re-evaluate cell c against its neighbours; true if its domain shrank.</summary>
        protected abstract bool Revise(int c);

        protected override AttemptOutcome RunAttempt()
        {
            queue.Clear();
            System.Array.Clear(inQueue, 0, N);
            ResetDomains();

            for (int c = 0; c < N; c++)
            {
                int f = P.ForcedTile(c);
                if (f >= 0)
                {
                    Fix(c, f);
                    EnqueueNeighbours(c);
                }
                else if (P.IsConstrained(c))
                {
                    ulong m = P.InitialMask(c);
                    if (m == 0) return AttemptOutcome.Contradiction;
                    Restrict(c, m);
                    EnqueueNeighbours(c);
                }
            }
            if (!Propagate()) return AttemptOutcome.Contradiction;

            while (true)
            {
                if (BudgetExceeded()) return AttemptOutcome.Aborted;
                int cell = SelectCell(out int min);
                if (cell < 0) return AttemptOutcome.Success;
                if (min == 0) return AttemptOutcome.Contradiction;

                Fix(cell, Choose(cell));
                Stats.Collapses++;
                EnqueueNeighbours(cell);
                if (!Propagate()) return AttemptOutcome.Contradiction;
            }
        }

        private void Enqueue(int c)
        {
            if (inQueue[c]) return;
            queue.Enqueue(c);
            inQueue[c] = true;
        }

        // Legacy order: up, down, right, left, above, below (= Direction order).
        private void EnqueueNeighbours(int c)
        {
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n >= 0) Enqueue(n);
            }
        }

        private bool Propagate()
        {
            while (queue.Count > 0)
            {
                int c = queue.Dequeue();
                inQueue[c] = false;
                if (Collapsed[c]) continue;

                Stats.PropagationSteps++;
                bool changed = Revise(c);
                if (Entropy[c] == 0) return false;
                if (changed) EnqueueNeighbours(c);
            }
            return true;
        }
    }

    /// <summary>
    /// Port of legacy WaveFunction3DAC3 (list domains). Step 6 (ADR-007): flat list domains and marked support sets
    /// instead of List&lt;int&gt; per cell + concatenated support list + List.Contains; same semantics.
    /// </summary>
    public sealed class CpuListAc3Solver : CpuAc3SolverBase
    {
        public override string Name => "CPU-List-AC3";

        private ListDomains dom;
        private SupportMarks marks;
        private int[] options;

        protected override void AllocateDomains()
        {
            dom = new ListDomains(N, TileCount);
            marks = new SupportMarks(TileCount);
            options = new int[TileCount];
        }

        protected override void ResetDomains() => dom.ResetAll();

        protected override void Fix(int c, int tile)
        {
            dom.Fix(c, tile);
            MarkCollapsed(c, tile);
        }

        protected override void Restrict(int c, ulong mask)
        {
            dom.SetFromMask(c, mask);
            SetEntropy(c, dom.Len[c]);
        }

        protected override int Choose(int c) => T.ChooseWeighted(dom.Items, dom.Offset(c), dom.Len[c], TileDraw(c));

        protected override bool Revise(int c)
        {
            int oldCount = dom.Len[c];
            dom.CopyTo(c, options); // legacy: start from the current domain
            int count = oldCount;
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n < 0) continue;
                marks.MarkSupport(T, dom, n, ((Direction)d).Opposite());
                count = marks.Filter(options, count);
            }
            if (count == oldCount) return false;
            dom.Set(c, options, count);
            SetEntropy(c, count);
            return true;
        }
    }

    /// <summary>Port of legacy WaveFunction3DBitmaskAC3 (ulong domains).</summary>
    public sealed class CpuBitmaskAc3Solver : CpuAc3SolverBase
    {
        public override string Name => "CPU-Bitmask-AC3";

        private ulong[] mask;
        private ulong[][] table;

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (!problem.Tables.SupportsMask64) { reason = $"{problem.Tables.TileCount} tiles > 64"; return false; }
            return base.CanSolve(problem, out reason);
        }

        protected override void AllocateDomains()
        {
            mask = new ulong[N];
            table = BitmaskTables.Build(T);
        }

        protected override void ResetDomains()
        {
            ulong full = T.InitialDomainMask;
            for (int c = 0; c < N; c++) mask[c] = full;
        }

        protected override void Fix(int c, int tile)
        {
            mask[c] = 1UL << tile;
            MarkCollapsed(c, tile);
        }

        protected override void Restrict(int c, ulong m)
        {
            mask[c] = m;
            SetEntropy(c, Bits.PopCount(m));
        }

        protected override int Choose(int c) => T.ChooseWeighted(mask[c], TileDraw(c));

        protected override bool Revise(int c)
        {
            ulong old = mask[c];
            ulong current = old;
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n < 0) continue;
                current &= BitmaskTables.Support(table[(int)((Direction)d).Opposite()], mask[n]);
            }
            if (current == old) return false;
            mask[c] = current;
            SetEntropy(c, Bits.PopCount(current));
            return true;
        }
    }
}
