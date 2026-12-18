using System;

namespace WFC.Core
{
    /// <summary>
    /// One WFC problem: tile tables + grid size + boundary conditions.
    /// Boundary conditions (design 001): if the tables define a floor tile, layer y = 0 is forced to it;
    /// if they define a ceiling tile, layer y = SizeY - 1 is forced to it.
    /// Cell index convention (all solvers, CPU and GPU): index = x + z * SizeX + y * SizeX * SizeZ.
    /// Optional border constraints (design 002, ADR-013): a per-cell initial domain mask (64 tiles at most). Solvers that
    /// support them start each cell from <see cref="InitialMask"/> and seed propagation from <see cref="IsConstrained"/>
    /// cells as from forced ones; the others refuse constrained problems in CanSolve.
    /// </summary>
    public sealed class WfcProblem
    {
        public readonly TileTables Tables;
        public readonly int SizeX, SizeY, SizeZ;

        private readonly ulong[] constraint; // null = unconstrained

        public WfcProblem(TileTables tables, int sizeX, int sizeY, int sizeZ, ulong[] constraintMasks = null)
        {
            Tables = tables ?? throw new ArgumentNullException(nameof(tables));
            if (sizeX < 1 || sizeY < 1 || sizeZ < 1) throw new ArgumentException("Grid dimensions must be >= 1.");
            SizeX = sizeX; SizeY = sizeY; SizeZ = sizeZ;
            if (constraintMasks != null)
            {
                if (!tables.SupportsMask64) throw new ArgumentException("Constraints need at most 64 tiles.");
                if (constraintMasks.Length != CellCount) throw new ArgumentException("One constraint mask per cell.");
                constraint = (ulong[])constraintMasks.Clone();
            }
        }

        /// <summary>True when some cell has a constraint narrower than the full domain.</summary>
        public bool HasConstraints
        {
            get
            {
                if (constraint == null) return false;
                for (int c = 0; c < constraint.Length; c++) if (IsConstrained(c)) return true;
                return false;
            }
        }

        /// <summary>The constraint of cell c (all ones when unconstrained).</summary>
        public ulong Constraint(int c) => constraint == null ? ulong.MaxValue : constraint[c];

        /// <summary>
        /// Initial domain of cell c: constraint ∩ full domain; for a forced cell its tile if the constraint allows it.
        /// 0 = unsatisfiable. Needs <see cref="TileTables.SupportsMask64"/>.
        /// </summary>
        public ulong InitialMask(int c)
        {
            int f = ForcedTile(c);
            ulong m = f >= 0 ? 1UL << f : Tables.InitialDomainMask;
            return m & Constraint(c);
        }

        /// <summary>Some cell's initial domain is empty: no solution exists (ADR-013: neighbour edges incompatible).</summary>
        public bool HasEmptyInitialDomain
        {
            get
            {
                if (constraint == null) return false;
                for (int c = 0; c < constraint.Length; c++) if (InitialMask(c) == 0) return true;
                return false;
            }
        }

        /// <summary>Result of a problem with an empty initial domain: every cell unassigned.</summary>
        public WfcResult UnsatisfiableResult()
        {
            var r = new WfcResult { Status = SolveStatus.Unsatisfiable, TileIds = new int[CellCount], Message = "A border constraint leaves a cell with no tile." };
            for (int c = 0; c < CellCount; c++) r.TileIds[c] = -1;
            return r;
        }

        /// <summary>Free cell whose constraint removes tiles from the full domain (propagation must start from it).</summary>
        public bool IsConstrained(int c) =>
            constraint != null && ForcedTile(c) < 0 && (Tables.InitialDomainMask & ~constraint[c]) != 0;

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
}
