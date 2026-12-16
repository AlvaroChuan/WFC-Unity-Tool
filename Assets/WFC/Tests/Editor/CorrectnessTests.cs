using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WFC.Core;
using WFC.Solvers.Cpu;

namespace WFC.Core.Tests
{
    /// <summary>Hand-made tile tables that trigger the legacy bugs fixed in step 5 (design 001).</summary>
    public static class SyntheticProblems
    {
        /// <summary>
        /// T0 = A: fits next to A everywhere. T1 = X: nothing may sit to its Right (so it is only valid on the +X border),
        /// A may sit on its other faces. X is heavily weighted so a solver that keeps it in interior cells picks it.
        /// </summary>
        public static TileTables NoRightNeighbourForX() =>
            TileTables.FromAdjacency(2, (a, d, b) =>
            {
                if (a == 1 && b == 1) return false;                       // X never touches X
                if (a == 1 && d == Direction.Right) return false;         // nothing right of X
                if (b == 1 && d == Direction.Left) return false;          // mirror: X never to the left of a tile
                return true;
            }, new[] { 1, 1000 });
    }

    public class Ac4CorrectnessTests
    {
        static readonly SolveBudget Budget = new SolveBudget { MaxSeconds = 10, MaxAttempts = 50 };

        static IWfcSolver[] Ac4Solvers() => new IWfcSolver[] { new CpuListAc4Solver(), new CpuBitmaskAc4Solver() };

        /// <summary>A tile with no allowed neighbour on a face must be banned in every cell that has a neighbour there.</summary>
        [Test]
        public void TileWithoutNeighbourOnAFaceIsBannedInInteriorCells()
        {
            var p = new WfcProblem(SyntheticProblems.NoRightNeighbourForX(), 3, 1, 1);
            foreach (IWfcSolver s in Ac4Solvers())
                using (s)
                    for (uint seed = 1; seed <= 20; seed++)
                    {
                        WfcResult r = s.Solve(p, seed, Budget);
                        Assert.AreEqual(SolveStatus.Success, r.Status, $"{s.Name} seed {seed}");
                        ValidationReport v = WfcValidator.Validate(p, r.TileIds);
                        Assert.IsTrue(v.IsValid, $"{s.Name} seed {seed}: {v}");
                    }
        }

        /// <summary>
        /// Floor F and ceiling C may not touch, so a 1-high-gap grid (SizeY = 2) has no solution. A forced cell whose
        /// tile was already banned must be a contradiction, not a "successful" invalid map.
        /// </summary>
        [Test]
        public void ForcedTileThatIsAlreadyBannedIsAContradiction()
        {
            // T0 = F (floor), T1 = C (ceiling), T2 = A. F-C never adjacent vertically; everything else allowed.
            TileTables t = TileTables.FromAdjacency(3, (a, d, b) =>
                !((a == 0 && b == 1 && d == Direction.Above) || (a == 1 && b == 0 && d == Direction.Below)),
                new[] { 1, 1, 1 }, floorTile: 0, ceilingTile: 1);
            var p = new WfcProblem(t, 2, 2, 2);
            foreach (IWfcSolver s in Ac4Solvers())
                using (s)
                {
                    WfcResult r = s.Solve(p, 1, new SolveBudget { MaxSeconds = 10, MaxAttempts = 3 });
                    Assert.AreNotEqual(SolveStatus.Success, r.Status, $"{s.Name}: {WfcValidator.Validate(p, r.TileIds)}");
                    Assert.AreEqual(3, r.Stats.Contradictions, s.Name);
                }
        }
    }
}
