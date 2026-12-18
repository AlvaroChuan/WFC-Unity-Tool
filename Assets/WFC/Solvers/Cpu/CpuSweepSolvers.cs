using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Port of legacy WaveFunction3D (list domains, one full-grid sweep per collapse).
    /// Each sweep visits every uncollapsed cell in index order and intersects its current domain with the support of each
    /// neighbour's current domain. One sweep per collapse; no fixpoint. PropagationSteps = cell evaluations.
    /// Step 6 (ADR-007): flat list domains and marked support sets, no allocation in the loop.
    /// ADR-008: filters the current domain, as CPU-Bitmask does (legacy restarted from the full tile set every sweep;
    /// domains only shrink, so the result is identical and only the cost changes).
    /// </summary>
    public sealed class CpuListSolver : CpuSolverBase
    {
        public override string Name => "CPU-List";
        protected override bool SupportsConstraints => true;

        private ListDomains dom;
        private SupportMarks marks;
        private int[] options; // scratch domain of the cell being evaluated

        protected override void Allocate()
        {
            dom = new ListDomains(N, TileCount);
            marks = new SupportMarks(TileCount);
            options = new int[TileCount];
        }

        protected override AttemptOutcome RunAttempt()
        {
            dom.ResetAll();
            for (int c = 0; c < N; c++)
            {
                int f = P.ForcedTile(c);
                if (f >= 0) Fix(c, f);
                else if (P.IsConstrained(c)) { dom.SetFromMask(c, P.InitialMask(c)); SetEntropy(c, dom.Len[c]); }
            }

            while (true)
            {
                if (BudgetExceeded()) return AttemptOutcome.Aborted;
                for (int c = 0; c < N; c++) CheckNeighbours(c);

                int cell = SelectCell(out int min);
                if (cell < 0) return AttemptOutcome.Success;
                if (min == 0) return AttemptOutcome.Contradiction;

                Fix(cell, T.ChooseWeighted(dom.Items, dom.Offset(cell), dom.Len[cell], TileDraw(cell)));
                Stats.Collapses++;
            }
        }

        private void Fix(int c, int tile)
        {
            dom.Fix(c, tile);
            MarkCollapsed(c, tile);
        }

        private void CheckNeighbours(int c)
        {
            if (Collapsed[c]) return;
            Stats.PropagationSteps++;

            int count = dom.Len[c]; // ADR-008: start from the current domain
            dom.CopyTo(c, options);
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n < 0) continue;
                marks.MarkSupport(T, dom, n, ((Direction)d).Opposite());
                count = marks.Filter(options, count);
            }
            if (count == dom.Len[c]) return;
            dom.Set(c, options, count);
            SetEntropy(c, count);
        }
    }

    /// <summary>
    /// Port of legacy WaveFunction3DBitmask (ulong domains, one full-grid sweep per collapse).
    /// Same scheme as <see cref="CpuListSolver"/>, but the domain is intersected with the current mask.
    /// PropagationSteps = cell evaluations.
    /// </summary>
    public sealed class CpuBitmaskSolver : CpuSolverBase
    {
        public override string Name => "CPU-Bitmask";
        protected override bool SupportsConstraints => true;

        private ulong[] mask;
        private ulong[][] table; // table[d][t] = tiles allowed in direction d of tile t

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (!problem.Tables.SupportsMask64) { reason = $"{problem.Tables.TileCount} tiles > 64"; return false; }
            return base.CanSolve(problem, out reason);
        }

        protected override void Allocate()
        {
            mask = new ulong[N];
            table = BitmaskTables.Build(T);
        }

        protected override AttemptOutcome RunAttempt()
        {
            ulong full = T.InitialDomainMask;
            for (int c = 0; c < N; c++) mask[c] = full;
            for (int c = 0; c < N; c++)
            {
                int f = P.ForcedTile(c);
                if (f >= 0) Fix(c, f);
                else if (P.IsConstrained(c)) { mask[c] = P.InitialMask(c); SetEntropy(c, Bits.PopCount(mask[c])); }
            }

            while (true)
            {
                if (BudgetExceeded()) return AttemptOutcome.Aborted;
                for (int c = 0; c < N; c++) CheckNeighbours(c);

                int cell = SelectCell(out int min);
                if (cell < 0) return AttemptOutcome.Success;
                if (min == 0) return AttemptOutcome.Contradiction;

                Fix(cell, T.ChooseWeighted(mask[cell], TileDraw(cell)));
                Stats.Collapses++;
            }
        }

        private void Fix(int c, int tile)
        {
            mask[c] = 1UL << tile;
            MarkCollapsed(c, tile);
        }

        private void CheckNeighbours(int c)
        {
            if (Collapsed[c]) return;
            Stats.PropagationSteps++;

            ulong current = mask[c];
            for (int d = 0; d < Directions.Count; d++)
            {
                int n = P.Neighbour(c, (Direction)d);
                if (n < 0) continue;
                current &= BitmaskTables.Support(table[(int)((Direction)d).Opposite()], mask[n]);
            }
            mask[c] = current;
            SetEntropy(c, Bits.PopCount(current));
        }
    }
}
