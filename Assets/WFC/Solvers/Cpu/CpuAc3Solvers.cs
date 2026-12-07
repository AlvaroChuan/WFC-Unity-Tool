using System.Collections.Generic;
using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Shared AC-3 queue logic of legacy WaveFunction3DAC3 / WaveFunction3DBitmaskAC3.
    /// Boundary cells seed the queue; after each collapse its neighbours are enqueued and the queue is processed
    /// until empty. A cell whose domain shrinks enqueues its neighbours. PropagationSteps = cell evaluations.
    /// </summary>
    public abstract class CpuAc3SolverBase : CpuSolverBase
    {
        private Queue<int> queue;
        private bool[] inQueue;

        protected override void Allocate()
        {
            queue = new Queue<int>();
            inQueue = new bool[N];
            AllocateDomains();
        }

        protected abstract void AllocateDomains();
        protected abstract void ResetDomains();
        protected abstract void Fix(int c, int tile);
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
                if (f < 0) continue;
                Fix(c, f);
                EnqueueNeighbours(c);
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

    /// <summary>Port of legacy WaveFunction3DAC3 (list domains, List.Contains filtering).</summary>
    public sealed class CpuListAc3Solver : CpuAc3SolverBase
    {
        public override string Name => "CPU-List-AC3";

        private List<int>[] dom;
        private int[] allTiles;

        protected override void AllocateDomains()
        {
            dom = new List<int>[N];
            allTiles = new int[TileCount];
            for (int t = 0; t < TileCount; t++) allTiles[t] = t;
        }

        protected override void ResetDomains()
        {
            for (int c = 0; c < N; c++)
            {
                dom[c] = new List<int>(allTiles);
                Entropy[c] = TileCount;
            }
        }

        protected override void Fix(int c, int tile)
        {
            dom[c] = new List<int> { tile };
            Entropy[c] = 1;
            Collapsed[c] = true;
            Chosen[c] = tile;
        }

        protected override int Choose(int c) => T.ChooseWeighted(dom[c], NextUniform());

        protected override bool Revise(int c)
        {
            int oldCount = dom[c].Count;
            var options = new List<int>(dom[c]); // legacy: start from the current domain
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n < 0) continue;
                Direction back = ((Direction)d).Opposite();
                var valid = new List<int>();
                foreach (int t in dom[n]) valid.AddRange(T.Allowed(back, t));
                for (int i = options.Count - 1; i >= 0; i--)
                    if (!valid.Contains(options[i])) options.RemoveAt(i);
            }
            if (options.Count == oldCount) return false;
            dom[c] = options;
            Entropy[c] = options.Count;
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
            for (int c = 0; c < N; c++) { mask[c] = full; Entropy[c] = TileCount; }
        }

        protected override void Fix(int c, int tile)
        {
            mask[c] = 1UL << tile;
            Entropy[c] = 1;
            Collapsed[c] = true;
            Chosen[c] = tile;
        }

        protected override int Choose(int c) => T.ChooseWeighted(mask[c], NextUniform());

        protected override bool Revise(int c)
        {
            ulong old = mask[c];
            ulong current = old;
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n < 0) continue;
                current &= BitmaskTables.Support(table[(int)((Direction)d).Opposite()], mask[n], TileCount);
            }
            if (current == old) return false;
            mask[c] = current;
            Entropy[c] = BitmaskTables.PopCount(current);
            return true;
        }
    }
}
