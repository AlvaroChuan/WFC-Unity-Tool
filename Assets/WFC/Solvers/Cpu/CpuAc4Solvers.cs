using System.Collections.Generic;
using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Shared AC-4 logic of legacy WaveFunction3DAC4 / WaveFunction3DAC4Bitmask.
    /// enabler[(c * n + t) * 6 + d] = number of tiles still possible in the neighbour of c in direction d that allow t.
    /// Banning a tile pushes it on a stack; popping it decrements the supports it gave to the neighbours,
    /// banning tiles whose support reaches 0. PropagationSteps = removals processed.
    ///
    /// Step 5 fixes (design 001), both deviations from legacy:
    ///  - Each attempt starts by banning, in every cell with a neighbour in direction d, the tiles that allow no
    ///    neighbour in d (support 0 from the start, which legacy never banned), then propagates.
    ///  - Collapsing to a tile that is no longer possible, or emptying any domain (collapsed cells included), is a
    ///    contradiction; propagation stops at the first one.
    /// </summary>
    public abstract class CpuAc4SolverBase : CpuSolverBase
    {
        protected int[] enabler;
        private int[] initialEnabler;  // [t * 6 + d]
        private bool contradiction;
        private readonly Stack<(int cell, int tile)> removals = new Stack<(int, int)>();

        protected override void Allocate()
        {
            enabler = new int[N * TileCount * Directions.Count];
            initialEnabler = new int[TileCount * Directions.Count];
            for (int t = 0; t < TileCount; t++)
                for (int d = 0; d < Directions.Count; d++)
                    initialEnabler[t * Directions.Count + d] = T.Allowed((Direction)d, t).Length;
            AllocateDomains();
        }

        protected abstract void AllocateDomains();
        protected abstract void ResetDomains();
        protected abstract bool IsPossible(int c, int t);
        protected abstract void Remove(int c, int t);
        protected abstract int Choose(int c);
        /// <summary>For each neighbour tile in Allowed(d, t) still possible in nb: decrement its support from opp.</summary>
        protected abstract void Unsupport(int nb, Direction d, Direction opp, int t);

        protected override AttemptOutcome RunAttempt()
        {
            removals.Clear();
            contradiction = false;
            ResetDomains();
            for (int c = 0; c < N; c++)
                System.Array.Copy(initialEnabler, 0, enabler, c * TileCount * Directions.Count, initialEnabler.Length);

            // Tiles with no support at all on a face can't be used in a cell that has a neighbour on that face.
            for (int c = 0; c < N; c++)
                for (int d = 0; d < Directions.Count; d++)
                {
                    if (P.Neighbour(c, (Direction)d) < 0) continue;
                    for (int t = 0; t < TileCount; t++)
                        if (initialEnabler[t * Directions.Count + d] == 0) Ban(c, t);
                }
            if (!Propagate()) return AttemptOutcome.Contradiction;

            for (int c = 0; c < N; c++)
            {
                int f = P.ForcedTile(c);
                if (f >= 0 && !CollapseTo(c, f)) return AttemptOutcome.Contradiction;
            }

            while (true)
            {
                if (BudgetExceeded()) return AttemptOutcome.Aborted;
                int cell = SelectCell(out int min);
                if (cell < 0) return AttemptOutcome.Success;
                if (min == 0) return AttemptOutcome.Contradiction;

                Stats.Collapses++;
                if (!CollapseTo(cell, Choose(cell))) return AttemptOutcome.Contradiction;
            }
        }

        protected void Ban(int c, int t)
        {
            if (!IsPossible(c, t)) return;
            Remove(c, t);
            int e = Entropy[c] - 1;
            SetEntropy(c, e);
            if (e == 0) contradiction = true;
            removals.Push((c, t));
        }

        protected void DecrementSupport(int nb, int comp, Direction opp)
        {
            int i = (nb * TileCount + comp) * Directions.Count + (int)opp;
            if (--enabler[i] == 0) Ban(nb, comp);
        }

        /// <summary>Process pending removals; false on a contradiction (an emptied domain).</summary>
        private bool Propagate()
        {
            while (removals.Count > 0)
            {
                if (contradiction) return false;
                var (c, t) = removals.Pop();
                Stats.PropagationSteps++;
                for (int d = 0; d < Directions.Count; d++)
                {
                    int nb = P.Neighbour(c, (Direction)d);
                    if (nb < 0) continue;
                    Unsupport(nb, (Direction)d, ((Direction)d).Opposite(), t);
                }
            }
            return !contradiction;
        }

        /// <summary>Fix cell c to tile and propagate; false if the tile is no longer possible or propagation fails.</summary>
        private bool CollapseTo(int c, int tile)
        {
            if (!IsPossible(c, tile)) return false;
            for (int t = 0; t < TileCount; t++)
                if (t != tile && IsPossible(c, t)) Ban(c, t);
            MarkCollapsed(c, tile);
            return Propagate();
        }
    }

    /// <summary>Port of legacy WaveFunction3DAC4 (bool[cell, tile] domains, neighbour lists).</summary>
    public sealed class CpuListAc4Solver : CpuAc4SolverBase
    {
        public override string Name => "CPU-List-AC4";

        private bool[] possible; // [c * n + t]
        private readonly List<int> domainBuffer = new List<int>();

        protected override void AllocateDomains() => possible = new bool[N * TileCount];
        protected override void ResetDomains() { for (int i = 0; i < possible.Length; i++) possible[i] = true; }
        protected override bool IsPossible(int c, int t) => possible[c * TileCount + t];
        protected override void Remove(int c, int t) => possible[c * TileCount + t] = false;

        protected override int Choose(int c)
        {
            domainBuffer.Clear();
            for (int t = 0; t < TileCount; t++) if (IsPossible(c, t)) domainBuffer.Add(t);
            return T.ChooseWeighted(domainBuffer, TileDraw(c));
        }

        protected override void Unsupport(int nb, Direction d, Direction opp, int t)
        {
            foreach (int comp in T.Allowed(d, t))
                if (IsPossible(nb, comp)) DecrementSupport(nb, comp, opp);
        }
    }

    /// <summary>Port of legacy WaveFunction3DAC4Bitmask (ulong domains, loop over set bits by index).</summary>
    public sealed class CpuBitmaskAc4Solver : CpuAc4SolverBase
    {
        public override string Name => "CPU-Bitmask-AC4";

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

        protected override bool IsPossible(int c, int t) => (mask[c] & (1UL << t)) != 0;
        protected override void Remove(int c, int t) => mask[c] &= ~(1UL << t);
        protected override int Choose(int c) => T.ChooseWeighted(mask[c], TileDraw(c));

        protected override void Unsupport(int nb, Direction d, Direction opp, int t)
        {
            // Set bits only, ascending (step 6). DecrementSupport can ban only 'comp' itself, so the snapshot stays exact.
            ulong active = table[(int)d][t] & mask[nb];
            for (ulong m = active; m != 0; m &= m - 1) DecrementSupport(nb, Bits.TrailingZeroCount(m), opp);
        }
    }
}
