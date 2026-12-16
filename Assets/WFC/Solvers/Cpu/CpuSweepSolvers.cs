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

    /// <summary>Bitmask helpers shared by the bitmask CPU variants.</summary>
    internal static class BitmaskTables
    {
        public static ulong[][] Build(TileTables t)
        {
            var table = new ulong[Directions.Count][];
            for (int d = 0; d < Directions.Count; d++)
            {
                table[d] = new ulong[t.TileCount];
                for (int i = 0; i < t.TileCount; i++) table[d][i] = t.AllowedMask((Direction)d, i);
            }
            return table;
        }

        /// <summary>
        /// Union of dirTable[i] over the tiles i in neighbourMask. Shifts the mask and stops at its highest set bit
        /// (step 6; legacy tested all tileCount bits). Faster than set-bit iteration on the mostly dense masks seen here.
        /// </summary>
        public static ulong Support(ulong[] dirTable, ulong neighbourMask)
        {
            ulong allowed = 0;
            for (int i = 0; neighbourMask != 0; i++, neighbourMask >>= 1)
                if ((neighbourMask & 1UL) != 0) allowed |= dirTable[i];
            return allowed;
        }
    }

    /// <summary>
    /// Flat list domains (ADR-007): cell c holds Len[c] tile ids in ascending order at Items[c * T ..].
    /// Same contents as the legacy List&lt;int&gt; per cell, without per-cell objects or allocation in the loop.
    /// </summary>
    internal sealed class ListDomains
    {
        public readonly int[] Items;
        public readonly int[] Len;
        private readonly int tiles;

        public ListDomains(int cells, int tileCount)
        {
            tiles = tileCount;
            Items = new int[cells * tileCount];
            Len = new int[cells];
        }

        public int Offset(int c) => c * tiles;

        public void ResetAll()
        {
            for (int c = 0, o = 0; c < Len.Length; c++, o += tiles)
            {
                for (int t = 0; t < tiles; t++) Items[o + t] = t;
                Len[c] = tiles;
            }
        }

        public void Fix(int c, int tile) { Items[c * tiles] = tile; Len[c] = 1; }

        public void Set(int c, int[] src, int count)
        {
            System.Array.Copy(src, 0, Items, c * tiles, count);
            Len[c] = count;
        }

        public void CopyTo(int c, int[] dst) => System.Array.Copy(Items, c * tiles, dst, 0, Len[c]);
    }

    /// <summary>
    /// Support set of one neighbour as a stamped mark array (ADR-007): marking costs the sum of the Allowed list lengths,
    /// membership is O(1). Replaces the legacy concatenated list + List.Contains.
    /// </summary>
    internal sealed class SupportMarks
    {
        private readonly int[] mark;
        private int stamp;

        public SupportMarks(int tileCount) { mark = new int[tileCount]; }

        /// <summary>Mark the tiles allowed in direction <paramref name="back"/> of any tile still possible in cell n.</summary>
        public void MarkSupport(TileTables t, ListDomains dom, int n, Direction back)
        {
            if (stamp == int.MaxValue) { System.Array.Clear(mark, 0, mark.Length); stamp = 0; }
            stamp++;
            int o = dom.Offset(n), len = dom.Len[n];
            for (int i = 0; i < len; i++)
                foreach (int u in t.Allowed(back, dom.Items[o + i])) mark[u] = stamp;
        }

        /// <summary>Keep the marked options (order preserved); returns the new count.</summary>
        public int Filter(int[] options, int count)
        {
            int kept = 0;
            for (int i = 0; i < count; i++)
                if (mark[options[i]] == stamp) options[kept++] = options[i];
            return kept;
        }
    }
}
