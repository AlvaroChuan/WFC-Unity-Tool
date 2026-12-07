using System;
using System.Threading;

namespace WFC.Core
{
    /// <summary>
    /// One WFC problem: tile tables + grid size + boundary conditions.
    /// Boundary conditions (design 001): if the tables define a floor tile, layer y = 0 is forced to it;
    /// if they define a ceiling tile, layer y = SizeY - 1 is forced to it.
    /// Cell index convention (all solvers, CPU and GPU): index = x + z * SizeX + y * SizeX * SizeZ.
    /// </summary>
    public sealed class WfcProblem
    {
        public readonly TileTables Tables;
        public readonly int SizeX, SizeY, SizeZ;

        public WfcProblem(TileTables tables, int sizeX, int sizeY, int sizeZ)
        {
            Tables = tables ?? throw new ArgumentNullException(nameof(tables));
            if (sizeX < 1 || sizeY < 1 || sizeZ < 1) throw new ArgumentException("Grid dimensions must be >= 1.");
            SizeX = sizeX; SizeY = sizeY; SizeZ = sizeZ;
        }

        public int CellCount => SizeX * SizeY * SizeZ;
        public int LayerSize => SizeX * SizeZ;
        public bool HasFloor => Tables.FloorTile >= 0;
        public bool HasCeiling => Tables.CeilingTile >= 0;

        public int Index(int x, int y, int z) => x + z * SizeX + y * SizeX * SizeZ;

        public void Coord(int index, out int x, out int y, out int z)
        {
            x = index % SizeX;
            z = (index / SizeX) % SizeZ;
            y = index / (SizeX * SizeZ);
        }

        /// <summary>Index of the neighbour of cell c in direction d, or -1 outside the grid.</summary>
        public int Neighbour(int c, Direction d)
        {
            Coord(c, out int x, out int y, out int z);
            switch (d)
            {
                case Direction.Up: return z < SizeZ - 1 ? c + SizeX : -1;
                case Direction.Down: return z > 0 ? c - SizeX : -1;
                case Direction.Right: return x < SizeX - 1 ? c + 1 : -1;
                case Direction.Left: return x > 0 ? c - 1 : -1;
                case Direction.Above: return y < SizeY - 1 ? c + LayerSize : -1;
                default: return y > 0 ? c - LayerSize : -1;
            }
        }

        /// <summary>Tile forced on cell c by the boundary conditions, or -1.</summary>
        public int ForcedTile(int c)
        {
            int y = c / LayerSize;
            // Floor first, then ceiling: with SizeY == 1 the ceiling wins, as in the legacy code.
            if (HasCeiling && y == SizeY - 1) return Tables.CeilingTile;
            if (HasFloor && y == 0) return Tables.FloorTile;
            return -1;
        }

        public override string ToString() => $"{SizeX}x{SizeY}x{SizeZ} ({Tables.TileCount} tiles)";
    }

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
