using System.Collections.Generic;
using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Port of legacy WaveFunction3D (list domains, one full-grid sweep per collapse).
    /// Each sweep visits every uncollapsed cell in index order and recomputes its domain from the full tile set,
    /// intersected with the support of each neighbour's current domain. One sweep per collapse; no fixpoint.
    /// PropagationSteps = cell evaluations.
    /// </summary>
    public sealed class CpuListSolver : CpuSolverBase
    {
        public override string Name => "CPU-List";

        private List<int>[] dom;
        private int[] allTiles;

        protected override void Allocate()
        {
            dom = new List<int>[N];
            for (int c = 0; c < N; c++) dom[c] = new List<int>(TileCount);
            allTiles = new int[TileCount];
            for (int t = 0; t < TileCount; t++) allTiles[t] = t;
        }

        protected override AttemptOutcome RunAttempt()
        {
            for (int c = 0; c < N; c++)
            {
                dom[c].Clear();
                dom[c].AddRange(allTiles);
                Entropy[c] = TileCount;
            }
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

                Fix(cell, T.ChooseWeighted(dom[cell], TileDraw(cell)));
                Stats.Collapses++;
            }
        }

        private void Fix(int c, int tile)
        {
            dom[c] = new List<int> { tile };
            Entropy[c] = 1;
            Collapsed[c] = true;
            Chosen[c] = tile;
        }

        private void CheckNeighbours(int c)
        {
            if (Collapsed[c]) return;
            Stats.PropagationSteps++;

            var options = new List<int>(allTiles); // legacy: restart from the full set every sweep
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
            dom[c] = options;
            Entropy[c] = options.Count;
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
            for (int c = 0; c < N; c++) { mask[c] = full; Entropy[c] = TileCount; }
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
            Entropy[c] = 1;
            Collapsed[c] = true;
            Chosen[c] = tile;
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
                current &= BitmaskTables.Support(table[(int)((Direction)d).Opposite()], mask[n], TileCount);
            }
            mask[c] = current;
            Entropy[c] = BitmaskTables.PopCount(current);
        }
    }

    /// <summary>Bitmask helpers shared by the bitmask CPU variants (same loops as the legacy code).</summary>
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

        /// <summary>Union of dirTable[i] over the tiles i in neighbourMask (legacy loop over all tile indices).</summary>
        public static ulong Support(ulong[] dirTable, ulong neighbourMask, int tileCount)
        {
            ulong allowed = 0;
            for (int i = 0; i < tileCount; i++)
                if ((neighbourMask & (1UL << i)) != 0) allowed |= dirTable[i];
            return allowed;
        }

        public static int PopCount(ulong v)
        {
            int count = 0;
            while (v != 0) { count++; v &= v - 1; }
            return count;
        }
    }
}
