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
    /// Kept from legacy (to be fixed in step 5, design 001):
    ///  - CollapseTo does not check that the target tile is still possible (a forced boundary cell can take a banned tile).
    ///  - Tiles with no allowed neighbour in a direction are not banned initially.
    /// </summary>
    public abstract class CpuAc4SolverBase : CpuSolverBase
    {
        protected int[] enabler;
        private int[] initialEnabler;  // [t * 6 + d]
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
            ResetDomains();
            for (int c = 0; c < N; c++)
            {
                Entropy[c] = TileCount;
                System.Array.Copy(initialEnabler, 0, enabler, c * TileCount * Directions.Count, initialEnabler.Length);
            }

            for (int c = 0; c < N; c++)
            {
                int f = P.ForcedTile(c);
                if (f >= 0) CollapseTo(c, f);
            }

            while (true)
            {
                if (BudgetExceeded()) return AttemptOutcome.Aborted;
                int cell = SelectCell(out int min);
                if (cell < 0) return AttemptOutcome.Success;
                if (min == 0) return AttemptOutcome.Contradiction;

                CollapseTo(cell, Choose(cell));
                Stats.Collapses++;
            }
        }

        protected void Ban(int c, int t)
        {
            if (!IsPossible(c, t)) return;
            Remove(c, t);
            Entropy[c]--;
            removals.Push((c, t));
        }

        protected void DecrementSupport(int nb, int comp, Direction opp)
        {
            int i = (nb * TileCount + comp) * Directions.Count + (int)opp;
            if (--enabler[i] == 0) Ban(nb, comp);
        }

        private void Propagate()
        {
            while (removals.Count > 0)
            {
                var (c, t) = removals.Pop();
                Stats.PropagationSteps++;
                for (int d = 0; d < Directions.Count; d++)
                {
                    int nb = P.Neighbour(c, (Direction)d);
                    if (nb < 0) continue;
                    Unsupport(nb, (Direction)d, ((Direction)d).Opposite(), t);
                }
            }
        }

        private void CollapseTo(int c, int tile)
        {
            for (int t = 0; t < TileCount; t++)
                if (t != tile && IsPossible(c, t)) Ban(c, t);
            Collapsed[c] = true;
            Chosen[c] = tile;
            Propagate();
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
            return T.ChooseWeighted(domainBuffer, NextUniform());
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
        protected override int Choose(int c) => T.ChooseWeighted(mask[c], NextUniform());

        protected override void Unsupport(int nb, Direction d, Direction opp, int t)
        {
            ulong active = table[(int)d][t] & mask[nb];
            for (int comp = 0; comp < TileCount; comp++)
                if ((active & (1UL << comp)) != 0) DecrementSupport(nb, comp, opp);
        }
    }
}
