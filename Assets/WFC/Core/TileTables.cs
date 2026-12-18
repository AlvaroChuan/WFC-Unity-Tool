using System;
using System.Collections.Generic;
using UnityEngine;
using WFC3DMapGenerator;

namespace WFC.Core
{
    /// <summary>One placeable tile variant (an original tile or one of its generated rotations).</summary>
    public sealed class TileVariant
    {
        public int Index;
        public string Name;
        public string TileType;
        public Tile3D Source;          // prefab to instantiate (rotations share their original's prefab)
        public Vector3 Rotation;       // euler rotation applied on instantiation
        public Vector3 PositionOffset;
        public int Weight;             // raw probability; 0 = last resort (ADR-006)
        /// <summary>Sockets per <see cref="Direction"/> after rotation (null for synthetic tables). Used by SeamAnalysis.</summary>
        public Tile3D.Socket[] Sockets;
        /// <summary>Excluded neighbour tile types per horizontal direction after rotation (null for synthetic tables).</summary>
        public List<string>[] Excluded;
    }

    /// <summary>
    /// Read-only, pure-data adjacency tables for one tileset, shared by every WFC variant (design 001, step 1).
    /// Built without creating GameObjects or modifying assets. Tile indices follow the legacy order:
    /// the tileset's tiles first, then for each tile in order its _RotateRight, _Rotate180, _RotateLeft variants.
    /// </summary>
    public sealed class TileTables
    {
        public const int MaxMaskTiles = 64;

        public int TileCount { get; private set; }
        public TileVariant[] Tiles { get; private set; }

        /// <summary>Index of the tile forced on the floor layer (y = 0), or -1 if none.</summary>
        public int FloorTile { get; private set; } = -1;
        /// <summary>Index of the tile forced on the ceiling layer (y = Y-1), or -1 if none.</summary>
        public int CeilingTile { get; private set; } = -1;

        /// <summary>Raw tile weights. Weight 0 = last resort (ADR-006); see <see cref="ChooseWeighted"/>.</summary>
        public int[] Weights { get; private set; }

        /// <summary>Problems found while building (e.g. a tile with no allowed neighbour on a face).</summary>
        public IReadOnlyList<string> Warnings => warnings;

        // allowed[dir][tile] = sorted indices of tiles allowed in the neighbouring cell in direction dir.
        private int[][][] allowed;
        // masks[dir * TileCount + tile], only when TileCount <= 64.
        private ulong[] masks;
        private readonly List<string> warnings = new List<string>();

        public bool SupportsMask64 => TileCount <= MaxMaskTiles;

        /// <summary>Domain of an unconstrained cell: every tile (weight-0 tiles included, ADR-006).</summary>
        public ulong InitialDomainMask
        {
            get
            {
                RequireMask();
                return TileCount == 64 ? ulong.MaxValue : (1UL << TileCount) - 1;
            }
        }

        /// <summary>
        /// Tile-choice rule shared by every variant (ADR-006). <paramref name="r"/> is a uniform 32-bit random value
        /// (<see cref="WfcRandom"/>); targets are drawn with <see cref="WfcRandom.Range(uint, uint)"/>, which the HLSL mirrors exactly.
        /// If any tile in the domain has weight > 0, pick among those proportionally to weight; otherwise pick
        /// uniformly among the domain's (weight-0) tiles. Returns -1 for an empty domain (contradiction).
        /// GPU kernels must implement exactly the same rule.
        /// </summary>
        public int ChooseWeighted(ulong domain, uint r)
        {
            RequireMask();
            long total = 0;
            int count = 0;
            for (ulong m = domain; m != 0; m &= m - 1)
            {
                total += Weights[Bits.TrailingZeroCount(m)];
                count++;
            }
            if (count == 0) return -1;

            if (total > 0)
            {
                long target = WfcRandom.Range(r, (uint)total);
                for (ulong m = domain; m != 0; m &= m - 1)
                {
                    int t = Bits.TrailingZeroCount(m);
                    target -= Weights[t];
                    if (target < 0) return t;
                }
            }

            int k = WfcRandom.Range(r, count);
            for (ulong m = domain; m != 0; m &= m - 1, k--)
                if (k == 0) return Bits.TrailingZeroCount(m);
            return -1; // unreachable
        }

        /// <summary>
        /// Same rule as <see cref="ChooseWeighted(ulong, uint)"/> for list domains (no 64-tile limit).
        /// <paramref name="domain"/> must be in ascending tile order; then both overloads return the same tile for the same r.
        /// </summary>
        public int ChooseWeighted(IReadOnlyList<int> domain, uint r)
        {
            int count = domain.Count;
            if (count == 0) return -1;
            long total = 0;
            for (int i = 0; i < count; i++) total += Weights[domain[i]];

            if (total > 0)
            {
                long target = WfcRandom.Range(r, (uint)total);
                for (int i = 0; i < count; i++)
                {
                    target -= Weights[domain[i]];
                    if (target < 0) return domain[i];
                }
            }

            int k = WfcRandom.Range(r, count);
            return domain[k];
        }

        /// <summary>
        /// Same rule for a flat list domain: items[offset .. offset + count) in ascending tile order (step 6, ADR-007).
        /// </summary>
        public int ChooseWeighted(int[] items, int offset, int count, uint r)
        {
            if (count == 0) return -1;
            long total = 0;
            for (int i = 0; i < count; i++) total += Weights[items[offset + i]];

            if (total > 0)
            {
                long target = WfcRandom.Range(r, (uint)total);
                for (int i = 0; i < count; i++)
                {
                    target -= Weights[items[offset + i]];
                    if (target < 0) return items[offset + i];
                }
            }

            return items[offset + WfcRandom.Range(r, count)];
        }

        /// <summary>Tiles allowed in the neighbour cell in direction d when this cell holds tile t.</summary>
        public int[] Allowed(Direction d, int tile) => allowed[(int)d][tile];

        public bool IsAllowed(int tile, Direction d, int neighbourTile) =>
            Array.BinarySearch(allowed[(int)d][tile], neighbourTile) >= 0;

        /// <summary>Bitmask form of <see cref="Allowed"/>; requires TileCount &lt;= 64.</summary>
        public ulong AllowedMask(Direction d, int tile)
        {
            RequireMask();
            return masks[(int)d * TileCount + tile];
        }

        private void RequireMask()
        {
            if (!SupportsMask64)
                throw new InvalidOperationException($"Tileset has {TileCount} tile variants; bitmask variants support at most {MaxMaskTiles}.");
        }

        // ------------------------------------------------------------------ build

        private sealed class Proto
        {
            public TileVariant Variant;
            public Tile3D.Socket[] Sockets = new Tile3D.Socket[Directions.Count];
            public List<string>[] Excluded = new List<string>[4]; // horizontal directions only
        }

        public static TileTables Build(Tileset tileset, Tile3D floorTile = null, Tile3D ceilingTile = null)
        {
            if (tileset == null) throw new ArgumentNullException(nameof(tileset));
            return Build(tileset.tiles, floorTile, ceilingTile);
        }

        public static TileTables Build(IList<Tile3D> tiles, Tile3D floorTile = null, Tile3D ceilingTile = null)
        {
            if (tiles == null || tiles.Count == 0) throw new ArgumentException("Tileset has no tiles.", nameof(tiles));
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i] == null) throw new ArgumentException($"Tileset entry {i} is null.", nameof(tiles));
                for (int j = 0; j < i; j++)
                    if (tiles[j] == tiles[i])
                        throw new ArgumentException($"Tile '{tiles[i].name}' appears twice in the tileset (entries {j} and {i}).", nameof(tiles));
            }

            var protos = new List<Proto>();
            foreach (Tile3D t in tiles) protos.Add(FromTile(t));

            // Same order as legacy CreateRemainingCells: per original tile, right, 180, left.
            foreach (Tile3D t in tiles)
            {
                Proto original = protos[tiles.IndexOf(t)];
                if (t.rotateRight) protos.Add(Rotated(original, 90, "_RotateRight"));
                if (t.rotate180) protos.Add(Rotated(original, 180, "_Rotate180"));
                if (t.rotateLeft) protos.Add(Rotated(original, 270, "_RotateLeft"));
            }

            var tables = new TileTables();
            int n = protos.Count;
            tables.TileCount = n;
            tables.Tiles = new TileVariant[n];
            for (int i = 0; i < n; i++)
            {
                protos[i].Variant.Index = i;
                protos[i].Variant.Sockets = protos[i].Sockets;
                protos[i].Variant.Excluded = protos[i].Excluded;
                tables.Tiles[i] = protos[i].Variant;
            }

            tables.FloorTile = floorTile == null ? -1 : IndexOfOriginal(tiles, floorTile, "floor");
            tables.CeilingTile = ceilingTile == null ? -1 : IndexOfOriginal(tiles, ceilingTile, "ceiling");

            // Adjacency (same predicate as legacy DefineNeighbourTiles, expressed per direction).
            tables.FillAllowed((a, dir, b) => Compatible(protos[a], dir, protos[b]));
            tables.Finish();
            return tables;
        }

        /// <summary>
        /// Synthetic tables from an adjacency predicate (tests and hand-made problems; no assets involved).
        /// <paramref name="allowed"/>(a, d, b): can tile b sit in the neighbour cell in direction d of tile a.
        /// It must be symmetric: allowed(a, d, b) == allowed(b, d.Opposite(), a).
        /// </summary>
        public static TileTables FromAdjacency(int tileCount, Func<int, Direction, int, bool> allowed, int[] weights,
                                               int floorTile = -1, int ceilingTile = -1)
        {
            if (tileCount < 1) throw new ArgumentException("Need at least one tile.", nameof(tileCount));
            if (weights == null || weights.Length != tileCount) throw new ArgumentException("One weight per tile.", nameof(weights));
            var tables = new TileTables { TileCount = tileCount, Tiles = new TileVariant[tileCount] };
            for (int i = 0; i < tileCount; i++)
                tables.Tiles[i] = new TileVariant { Index = i, Name = "T" + i, TileType = "T" + i, Weight = weights[i] };
            tables.FloorTile = floorTile;
            tables.CeilingTile = ceilingTile;
            tables.FillAllowed(allowed);
            for (int d = 0; d < Directions.Count; d++)
                for (int a = 0; a < tileCount; a++)
                    foreach (int b in tables.allowed[d][a])
                        if (!tables.IsAllowed(b, ((Direction)d).Opposite(), a))
                            throw new ArgumentException($"Adjacency not symmetric: T{a} {(Direction)d} T{b}.");
            tables.Finish();
            return tables;
        }

        private void FillAllowed(Func<int, Direction, int, bool> compatible)
        {
            int n = TileCount;
            allowed = new int[Directions.Count][][];
            for (int d = 0; d < Directions.Count; d++)
            {
                allowed[d] = new int[n][];
                for (int a = 0; a < n; a++)
                {
                    var list = new List<int>();
                    for (int b = 0; b < n; b++)
                        if (compatible(a, (Direction)d, b)) list.Add(b);
                    allowed[d][a] = list.ToArray(); // ascending by construction
                }
            }
        }

        private void Finish()
        {
            int n = TileCount;
            if (n <= MaxMaskTiles)
            {
                masks = new ulong[Directions.Count * n];
                for (int d = 0; d < Directions.Count; d++)
                    for (int a = 0; a < n; a++)
                    {
                        ulong m = 0;
                        foreach (int b in allowed[d][a]) m |= 1UL << b;
                        masks[d * n + a] = m;
                    }
            }

            Weights = new int[n];
            for (int i = 0; i < n; i++)
            {
                if (Tiles[i].Weight < 0)
                    throw new ArgumentException($"Tile '{Tiles[i].Name}' has a negative probability.");
                Weights[i] = Tiles[i].Weight;
            }
            Validate();
        }

        private static int IndexOfOriginal(IList<Tile3D> tiles, Tile3D tile, string role)
        {
            int i = tiles.IndexOf(tile);
            if (i < 0) throw new ArgumentException($"The {role} tile '{tile.name}' is not part of the tileset.");
            return i;
        }

        private static Proto FromTile(Tile3D t)
        {
            var p = new Proto
            {
                Variant = new TileVariant
                {
                    Name = t.gameObject.name,
                    TileType = t.tileType,
                    Source = t,
                    Rotation = t.rotation,
                    PositionOffset = t.positionOffset,
                    Weight = t.probability,
                }
            };
            p.Sockets[(int)Direction.Up] = t.upSocket;
            p.Sockets[(int)Direction.Down] = t.downSocket;
            p.Sockets[(int)Direction.Right] = t.rightSocket;
            p.Sockets[(int)Direction.Left] = t.leftSocket;
            p.Sockets[(int)Direction.Above] = t.aboveSocket;
            p.Sockets[(int)Direction.Below] = t.belowSocket;
            p.Excluded[(int)Direction.Up] = t.excludedNeighboursUp ?? new List<string>();
            p.Excluded[(int)Direction.Down] = t.excludedNeighboursDown ?? new List<string>();
            p.Excluded[(int)Direction.Right] = t.excludedNeighboursRight ?? new List<string>();
            p.Excluded[(int)Direction.Left] = t.excludedNeighboursLeft ?? new List<string>();
            return p;
        }

        /// <summary>
        /// Rotation about Y, matching legacy RotateBorders90/180/270: a face that pointed in direction D now points in
        /// rotate(D). Above/below sockets keep their name and get rotationIndex = degrees. Weight, type and offset are
        /// copied; the euler rotation is set to (0, degrees, 0) as in legacy (the original's rotation is not composed).
        /// </summary>
        private static Proto Rotated(Proto o, int degrees, string suffix)
        {
            // newFace <- oldFace
            Direction From(Direction newFace)
            {
                switch (degrees)
                {
                    case 90:
                        return newFace == Direction.Right ? Direction.Up
                             : newFace == Direction.Left ? Direction.Down
                             : newFace == Direction.Up ? Direction.Left
                             : Direction.Right; // Down <- Right
                    case 180:
                        return newFace.Opposite();
                    default: // 270
                        return newFace == Direction.Right ? Direction.Down
                             : newFace == Direction.Left ? Direction.Up
                             : newFace == Direction.Up ? Direction.Right
                             : Direction.Left; // Down <- Left
                }
            }

            var p = new Proto
            {
                Variant = new TileVariant
                {
                    Name = o.Variant.Name + suffix,
                    TileType = o.Variant.TileType,
                    Source = o.Variant.Source,
                    Rotation = new Vector3(0f, degrees, 0f),
                    PositionOffset = o.Variant.PositionOffset,
                    Weight = o.Variant.Weight,
                }
            };
            for (int d = 0; d < 4; d++)
            {
                Direction src = From((Direction)d);
                p.Sockets[d] = o.Sockets[(int)src];
                p.Excluded[d] = o.Excluded[(int)src];
            }
            p.Sockets[(int)Direction.Above] = o.Sockets[(int)Direction.Above];
            p.Sockets[(int)Direction.Above].rotationIndex = degrees;
            p.Sockets[(int)Direction.Below] = o.Sockets[(int)Direction.Below];
            p.Sockets[(int)Direction.Below].rotationIndex = degrees;
            return p;
        }

        /// <summary>Can tile b sit in the neighbouring cell in direction d of tile a?</summary>
        private static bool Compatible(Proto a, Direction d, Proto b)
        {
            Direction od = d.Opposite();
            Tile3D.Socket sa = a.Sockets[(int)d];
            Tile3D.Socket sb = b.Sockets[(int)od];
            if (sa.socket_name != sb.socket_name) return false;

            if (d.IsHorizontal())
            {
                if (a.Excluded[(int)d].Contains(b.Variant.TileType)) return false;
                if (b.Excluded[(int)od].Contains(a.Variant.TileType)) return false;
                return sa.isSymmetric || sb.isSymmetric || sa.isFlipped != sb.isFlipped;
            }
            return sa.rotationallyInvariant || sb.rotationallyInvariant || sa.rotationIndex == sb.rotationIndex;
        }

        private void Validate()
        {
            // A tile with no allowed neighbour on a face can only be used on the grid border of that face.
            for (int a = 0; a < TileCount; a++)
                for (int d = 0; d < Directions.Count; d++)
                    if (allowed[d][a].Length == 0)
                        warnings.Add($"Tile '{Tiles[a].Name}' has no allowed neighbour on its {(Direction)d} face (usable only on that grid border).");
        }
    }
}
