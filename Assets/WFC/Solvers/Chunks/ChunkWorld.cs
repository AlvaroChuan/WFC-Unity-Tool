using System;
using System.Collections.Generic;
using WFC.Core;

namespace WFC.Solvers.Chunks
{
    /// <summary>Chunk position in the X/Z chunk grid (chunks span the full height).</summary>
    public readonly struct ChunkCoord : IEquatable<ChunkCoord>
    {
        public readonly int X, Z;
        public ChunkCoord(int x, int z) { X = x; Z = z; }
        public bool Equals(ChunkCoord o) => X == o.X && Z == o.Z;
        public override bool Equals(object obj) => obj is ChunkCoord o && Equals(o);
        public override int GetHashCode() => unchecked(X * 73856093 ^ Z * 19349663);
        public override string ToString() => $"({X},{Z})";

        /// <summary>The four face neighbours: Up (Z+), Down (Z-), Right (X+), Left (X-), as <see cref="Direction"/> 0..3.</summary>
        public ChunkCoord Neighbour(Direction d)
        {
            switch (d)
            {
                case Direction.Up: return new ChunkCoord(X, Z + 1);
                case Direction.Down: return new ChunkCoord(X, Z - 1);
                case Direction.Right: return new ChunkCoord(X + 1, Z);
                case Direction.Left: return new ChunkCoord(X - 1, Z);
                default: throw new ArgumentException("Chunks have horizontal neighbours only.");
            }
        }
    }

    /// <summary>
    /// Layout of a chunked world (design 002, ADR-013): tables, chunk size, run seed. Builds each chunk's problem with
    /// border constraints from its finished neighbours, and its seed from the run seed and its coordinates.
    /// </summary>
    public sealed class ChunkWorldSpec
    {
        public readonly TileTables Tables;
        public readonly int SizeX, SizeY, SizeZ;
        public readonly uint Seed;

        public ChunkWorldSpec(TileTables tables, int sizeX, int sizeY, int sizeZ, uint seed)
        {
            Tables = tables ?? throw new ArgumentNullException(nameof(tables));
            if (!tables.SupportsMask64) throw new ArgumentException("Chunk worlds need at most 64 tiles (constraint masks).");
            SizeX = sizeX; SizeY = sizeY; SizeZ = sizeZ; Seed = seed;
        }

        public int CellsPerChunk => SizeX * SizeY * SizeZ;

        /// <summary>Seed of one chunk: independent of batching and generation order (ADR-013).</summary>
        public uint ChunkSeed(ChunkCoord c) =>
            WfcRandom.Mix(WfcRandom.Mix(WfcRandom.Key(Seed, WfcRandom.Chunk), unchecked((uint)c.X)), unchecked((uint)c.Z));

        /// <summary>
        /// Problem of chunk c. <paramref name="finished"/> returns a finished neighbour's tile ids (or null). Each face cell
        /// next to a finished neighbour is narrowed to AllowedMask(Opposite(d), u), u = the tile across the face.
        /// Unassigned neighbour cells (a failed chunk) constrain nothing.
        /// </summary>
        public WfcProblem BuildProblem(ChunkCoord c, Func<ChunkCoord, int[]> finished)
        {
            ulong[] masks = null;
            for (int d = 0; d < 4; d++)
            {
                var dir = (Direction)d;
                int[] other = finished(c.Neighbour(dir));
                if (other == null) continue;
                if (masks == null)
                {
                    masks = new ulong[CellsPerChunk];
                    for (int i = 0; i < masks.Length; i++) masks[i] = ulong.MaxValue;
                }
                Direction back = dir.Opposite();
                int faceLen = dir == Direction.Up || dir == Direction.Down ? SizeX : SizeZ;
                for (int y = 0; y < SizeY; y++)
                    for (int i = 0; i < faceLen; i++)
                    {
                        Face(dir, i, out int x, out int z, out int ox, out int oz);
                        int u = other[Index(ox, y, oz)];
                        if (u < 0 || u >= Tables.TileCount) continue;
                        masks[Index(x, y, z)] &= Tables.AllowedMask(back, u);
                    }
            }
            return new WfcProblem(Tables, SizeX, SizeY, SizeZ, masks);
        }

        public int Index(int x, int y, int z) => x + z * SizeX + y * SizeX * SizeZ;

        /// <summary>i-th cell of face dir in this chunk (x, z) and the touching cell in the neighbour chunk (ox, oz).</summary>
        private void Face(Direction dir, int i, out int x, out int z, out int ox, out int oz)
        {
            switch (dir)
            {
                case Direction.Up: x = ox = i; z = SizeZ - 1; oz = 0; break;
                case Direction.Down: x = ox = i; z = 0; oz = SizeZ - 1; break;
                case Direction.Right: z = oz = i; x = SizeX - 1; ox = 0; break;
                default: z = oz = i; x = 0; ox = SizeX - 1; break;
            }
        }

        /// <summary>
        /// Chunks [0, cx) x [0, cz) as one big problem and tile array (unfinished chunks: -1), for validation of the
        /// whole world, seams included, with <see cref="WfcValidator"/>.
        /// </summary>
        public (WfcProblem problem, int[] tiles) Assemble(int cx, int cz, Func<ChunkCoord, int[]> tilesOf)
        {
            var world = new WfcProblem(Tables, SizeX * cx, SizeY, SizeZ * cz);
            var tiles = new int[world.CellCount];
            for (int i = 0; i < tiles.Length; i++) tiles[i] = -1;
            for (int a = 0; a < cx; a++)
                for (int b = 0; b < cz; b++)
                {
                    int[] t = tilesOf(new ChunkCoord(a, b));
                    if (t == null) continue;
                    for (int y = 0; y < SizeY; y++)
                        for (int z = 0; z < SizeZ; z++)
                            for (int x = 0; x < SizeX; x++)
                                tiles[world.Index(a * SizeX + x, y, b * SizeZ + z)] = t[Index(x, y, z)];
                }
            return (world, tiles);
        }
    }

    /// <summary>
    /// ADR-013 scheduling: a chunk may start only when none of its face neighbours is running or picked in the same
    /// batch. Greedy in the given priority order (row order ahead of time = two checkerboard waves; distance live).
    /// </summary>
    public static class ChunkScheduler
    {
        public static List<ChunkCoord> PickBatch(IEnumerable<ChunkCoord> pendingByPriority, ICollection<ChunkCoord> running, int maxBatch)
        {
            var picked = new List<ChunkCoord>();
            var blocked = new HashSet<ChunkCoord>();
            foreach (ChunkCoord r in running)
                for (int d = 0; d < 4; d++) blocked.Add(r.Neighbour((Direction)d));
            foreach (ChunkCoord c in pendingByPriority)
            {
                if (picked.Count >= maxBatch) break;
                if (blocked.Contains(c) || running.Contains(c)) continue;
                picked.Add(c);
                for (int d = 0; d < 4; d++) blocked.Add(c.Neighbour((Direction)d));
            }
            return picked;
        }
    }
}
