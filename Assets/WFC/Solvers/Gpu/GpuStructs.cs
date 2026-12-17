using UnityEngine;
using WFC.Core;
using Cell3DStructBitmask = WFC.Solvers.Gpu.GpuStructs.Cell3DStructBitmask;
using Tile3DStructBitmask = WFC.Solvers.Gpu.GpuStructs.Tile3DStructBitmask;

namespace WFC.Solvers.Gpu
{
/// <summary>Blittable structs mirrored in the compute shaders (layout must match HLSL exactly).</summary>
public class GpuStructs
{
    public const int MAX_NEIGHBOURS = 50;
    public unsafe struct Tile3DStruct
    {
        /*
        |-------------------------------------------------------------------------------|
        | In order to be able to send data to the buffer, all the data within the struct|
        | must be blitable, that means that the size in memory for c# is exactly the    |
        | the same as in HLSL, for uint arrays we only need to ensure that they have    |
        | the a fixed size.                                                             |
        |-------------------------------------------------------------------------------|
        */
        public int probability;
        public Vector3 rotation;

        // Neighbours (these are the indexes of the tiles in the tileObjects array)
        public fixed int upNeighbours[MAX_NEIGHBOURS];
        public fixed int rightNeighbours[MAX_NEIGHBOURS];
        public fixed int downNeighbours[MAX_NEIGHBOURS];
        public fixed int leftNeighbours[MAX_NEIGHBOURS];
        public fixed int aboveNeighbors[MAX_NEIGHBOURS];
        public fixed int belowNeighbours[MAX_NEIGHBOURS];
    }
    public unsafe struct Cell3DStruct
    {
        public int colapsed;
        // Number of tiles that can be placed in the cell
        // (array lenghts are fixed we can't use .lenght)
        public int entropy;
        /* Possible tiles
        |-------------------------------------------------------------------------------|
        | The possible tiles are stored in a uint array, each uint containing the index |
        | of a tile in the tileObjects array.                                           |
        |-------------------------------------------------------------------------------|
        */
        public fixed int tileOptions[MAX_NEIGHBOURS];
    };

    public struct Uint2
    {
        public uint x;
        public uint y;
        public Uint2(uint x, uint y) { this.x = x; this.y = y; }
    }

    public struct Tile3DStructBitmask
    {
        public int probability;
        public Vector3 rotation;
        public Uint2 validUp;
        public Uint2 validDown;
        public Uint2 validLeft;
        public Uint2 validRight;
        public Uint2 validAbove;
        public Uint2 validBelow;
    }

    public struct Cell3DStructBitmask
    {
        public uint collapsed;
        public uint entropy;
        public Uint2 possibleMask;
        public int selectedTile;
    }
}

    /// <summary>Bitmask struct construction shared by the bitmask GPU variants (used by the patch and wavefront drivers).</summary>
    internal static class GpuBitmaskStructs
    {
        public static Tile3DStructBitmask[] Tiles(TileTables t)
        {
            var tiles = new Tile3DStructBitmask[t.TileCount];
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new Tile3DStructBitmask
                {
                    probability = t.Weights[i],
                    rotation = t.Tiles[i].Rotation,
                    validUp = Split(t.AllowedMask(Direction.Up, i)),
                    validDown = Split(t.AllowedMask(Direction.Down, i)),
                    validRight = Split(t.AllowedMask(Direction.Right, i)),
                    validLeft = Split(t.AllowedMask(Direction.Left, i)),
                    validAbove = Split(t.AllowedMask(Direction.Above, i)),
                    validBelow = Split(t.AllowedMask(Direction.Below, i)),
                };
            }
            return tiles;
        }

        public static Cell3DStructBitmask[] Cells(WfcProblem p)
        {
            var full = Split(p.Tables.InitialDomainMask);
            var cells = new Cell3DStructBitmask[p.CellCount];
            for (int c = 0; c < cells.Length; c++)
            {
                int f = p.ForcedTile(c);
                cells[c] = f >= 0
                    ? new Cell3DStructBitmask { collapsed = 1, entropy = 1, possibleMask = Split(1UL << f), selectedTile = f }
                    : new Cell3DStructBitmask { collapsed = 0, entropy = (uint)p.Tables.TileCount, possibleMask = full, selectedTile = -1 };
            }
            return cells;
        }

        private static GpuStructs.Uint2 Split(ulong mask) => new GpuStructs.Uint2((uint)mask, (uint)(mask >> 32));
    }
}
