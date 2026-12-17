using System;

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
}
