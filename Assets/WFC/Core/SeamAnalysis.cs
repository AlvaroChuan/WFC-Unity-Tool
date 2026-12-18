using System;
using System.Collections.Generic;
using System.Linq;
using WFC3DMapGenerator;

namespace WFC.Core
{
    /// <summary>
    /// Tileset diagnosis for chunk seams (design 003, R1 prototype). Pure data, needs <see cref="TileTables.SupportsMask64"/>.
    ///
    /// Corner problem: a chunk's corner cell touches two finished neighbours across perpendicular faces. Those neighbours
    /// come from separate solves, so their tiles a (across the X face) and b (across the Z face) are independent and
    /// Allowed(a) ∩ Allowed(b) may be empty. <see cref="CornerPairs"/> lists every such pair, and
    /// <see cref="Suggest"/> groups them into missing tiles, described by the sockets they need on two faces.
    ///
    /// Edge problem (1x2 extension): two adjacent fixed cells a, b of one finished neighbour, and the two free cells
    /// facing them. <see cref="EdgePairs"/> lists compatible (a, b) with no compatible free pair.
    /// </summary>
    public static class SeamAnalysis
    {
        /// <summary>The four corner kinds: directions from the corner cell to its X-side and Z-side neighbours.</summary>
        public static readonly (Direction dx, Direction dz)[] CornerKinds =
        {
            (Direction.Left, Direction.Down), (Direction.Right, Direction.Down),
            (Direction.Right, Direction.Up), (Direction.Left, Direction.Up),
        };

        public static string CornerName(Direction dx, Direction dz) =>
            (dz == Direction.Down ? "S" : "N") + (dx == Direction.Left ? "W" : "E");

        /// <summary>Tiles allowed in a corner cell whose X-side neighbour (direction dx) holds a and Z-side neighbour (dz) holds b.</summary>
        public static ulong CornerCandidates(TileTables t, Direction dx, int a, Direction dz, int b) =>
            t.AllowedMask(dx.Opposite(), a) & t.AllowedMask(dz.Opposite(), b);

        // ------------------------------------------------------------------ corner pairs (one layer)

        public struct CornerGap
        {
            public Direction Dx, Dz;
            public int A, B;
            /// <summary>Some existing tile matches both sockets but a tile-type exclusion forbids it.</summary>
            public bool ExclusionOnly;
        }

        /// <summary>Every (a, b) pair, for every corner kind, whose corner cell has no tile. Skips tiles in <paramref name="ignore"/>.</summary>
        public static List<CornerGap> CornerPairs(TileTables t, Func<int, bool> ignore = null)
        {
            var gaps = new List<CornerGap>();
            int n = t.TileCount;
            foreach (var (dx, dz) in CornerKinds)
                for (int a = 0; a < n; a++)
                {
                    if (ignore != null && ignore(a)) continue;
                    for (int b = 0; b < n; b++)
                    {
                        if (ignore != null && ignore(b)) continue;
                        if (CornerCandidates(t, dx, a, dz, b) != 0) continue;
                        gaps.Add(new CornerGap { Dx = dx, Dz = dz, A = a, B = b, ExclusionOnly = SocketsWouldFit(t, dx, a, dz, b) });
                    }
                }
            return gaps;
        }

        static bool SocketsWouldFit(TileTables t, Direction dx, int a, Direction dz, int b)
        {
            if (t.Tiles[a].Sockets == null) return false;
            for (int c = 0; c < t.TileCount; c++)
                if (HorizontalMatch(t.Tiles[a].Sockets[(int)dx.Opposite()], t.Tiles[c].Sockets[(int)dx]) &&
                    HorizontalMatch(t.Tiles[b].Sockets[(int)dz.Opposite()], t.Tiles[c].Sockets[(int)dz]))
                    return true;
            return false;
        }

        /// <summary>Socket rule of TileTables.Compatible for horizontal faces, without tile-type exclusions.</summary>
        public static bool HorizontalMatch(Tile3D.Socket sa, Tile3D.Socket sb) =>
            sa.socket_name == sb.socket_name && (sa.isSymmetric || sb.isSymmetric || sa.isFlipped != sb.isFlipped);

        // ------------------------------------------------------------------ suggestions

        /// <summary>A tile the tileset lacks: the sockets it needs on its Left and Down faces (canonical corner, SW).</summary>
        public sealed class MissingTile
        {
            public string LeftNeed, DownNeed;
            /// <summary>Gaps (all corner kinds, rotations folded) this tile would close; weight = caller's count (e.g. observed failures).</summary>
            public int Gaps;
            public double Weight;
            public bool ExclusionOnly;
            public readonly List<string> Examples = new List<string>();
            public override string ToString() => $"Left: {LeftNeed} | Down: {DownNeed}";
        }

        /// <summary>
        /// Groups gaps by the sockets the corner tile would need, rotated to the SW corner (the tile's Left and Down faces),
        /// so one new tile with all rotations enabled closes every gap of its group. Sorted by weight, then gap count.
        /// </summary>
        public static List<MissingTile> Suggest(TileTables t, IEnumerable<CornerGap> gaps, Func<CornerGap, double> weight = null)
        {
            var groups = new Dictionary<string, MissingTile>();
            foreach (CornerGap g in gaps)
            {
                if (t.Tiles[g.A].Sockets == null) throw new InvalidOperationException("Suggestions need tables built from a tileset (sockets).");
                // Requirement on the corner tile's face dx comes from a's opposite face; same for dz.
                string needX = Need(t.Tiles[g.A].Sockets[(int)g.Dx.Opposite()]);
                string needZ = Need(t.Tiles[g.B].Sockets[(int)g.Dz.Opposite()]);
                // Rotate (dx, dz) onto (Left, Down); flip flags are unchanged by rotation (TileTables.Rotated).
                Direction fx = g.Dx, fz = g.Dz;
                while (!((fx == Direction.Left && fz == Direction.Down) || (fx == Direction.Down && fz == Direction.Left)))
                { fx = Rotate90(fx); fz = Rotate90(fz); }
                string left = fx == Direction.Left ? needX : needZ;
                string down = fx == Direction.Left ? needZ : needX;
                string key = left + "\u0001" + down + "\u0001" + g.ExclusionOnly;
                if (!groups.TryGetValue(key, out MissingTile m))
                    groups[key] = m = new MissingTile { LeftNeed = left, DownNeed = down, ExclusionOnly = g.ExclusionOnly };
                m.Gaps++;
                m.Weight += weight?.Invoke(g) ?? 1;
                if (m.Examples.Count < 3)
                    m.Examples.Add($"{CornerName(g.Dx, g.Dz)}: {t.Tiles[g.A].Name} x {t.Tiles[g.B].Name}");
            }
            return groups.Values.OrderByDescending(m => m.Weight).ThenByDescending(m => m.Gaps).ToList();
        }

        /// <summary>Socket a new face must carry to match <paramref name="s"/> (TileTables.Compatible rule).</summary>
        static string Need(Tile3D.Socket s) =>
            s.isSymmetric ? s.socket_name : s.socket_name + (s.isFlipped ? " (not flipped, or symmetric)" : " (flipped, or symmetric)");

        /// <summary>Same face mapping as TileTables.Rotated(90): Up→Right, Right→Down, Down→Left, Left→Up.</summary>
        public static Direction Rotate90(Direction d)
        {
            switch (d)
            {
                case Direction.Up: return Direction.Right;
                case Direction.Right: return Direction.Down;
                case Direction.Down: return Direction.Left;
                case Direction.Left: return Direction.Up;
                default: return d;
            }
        }

        // ------------------------------------------------------------------ corner column (all layers)

        public struct ColumnCheck
        {
            /// <summary>Lowest layer whose corner cell has no tile before any solving (-1: none). ADR-013 reports these as Unsatisfiable.</summary>
            public int EmptyLayer;
            /// <summary>A corner column exists (layer candidates + vertical adjacency + floor/ceiling). Exact for one column.</summary>
            public bool Feasible;
        }

        /// <summary>
        /// Can the corner column be filled, given the X-side neighbour column <paramref name="colA"/> and the Z-side one
        /// <paramref name="colB"/> (tile per layer, bottom first)? The column is a chain, so forward filtering decides it.
        /// Ignores the corner's other two neighbours (inside the chunk, still free).
        /// </summary>
        public static ColumnCheck CornerColumn(TileTables t, Direction dx, int[] colA, Direction dz, int[] colB)
        {
            int h = colA.Length;
            var r = new ColumnCheck { EmptyLayer = -1, Feasible = true };
            ulong prev = 0;
            for (int y = 0; y < h; y++)
            {
                ulong cand = CornerCandidates(t, dx, colA[y], dz, colB[y]);
                if (y == 0 && t.FloorTile >= 0) cand &= 1UL << t.FloorTile;
                if (y == h - 1 && t.CeilingTile >= 0) cand &= 1UL << t.CeilingTile;
                if (cand == 0 && r.EmptyLayer < 0) r.EmptyLayer = y;
                if (y > 0)
                {
                    ulong reach = 0;
                    for (ulong m = prev; m != 0; m &= m - 1) reach |= t.AllowedMask(Direction.Above, Bits.TrailingZeroCount(m));
                    cand &= reach;
                }
                if (cand == 0) r.Feasible = false;
                prev = cand;
            }
            return r;
        }

        // ------------------------------------------------------------------ 2x2 completion (consistent diagonal)

        /// <summary>
        /// 2x2 completion ("sub-complete" style): the corner's two neighbours and the diagonal cell A come from one
        /// consistent solve (A next to both). Counts consistent triples (A, Bx, Bz), for every corner kind, whose corner
        /// cell has no tile. Zero means a cell with two fixed neighbours from one solve is never empty.
        /// </summary>
        public static int DiagonalCompletionGaps(TileTables t, out int triples)
        {
            int gaps = 0;
            triples = 0;
            foreach (var (dx, dz) in CornerKinds)
                for (int a = 0; a < t.TileCount; a++)
                    for (ulong bxm = t.AllowedMask(dz.Opposite(), a); bxm != 0; bxm &= bxm - 1)
                    {
                        int bx = Bits.TrailingZeroCount(bxm);
                        for (ulong bzm = t.AllowedMask(dx.Opposite(), a); bzm != 0; bzm &= bzm - 1)
                        {
                            triples++;
                            if (CornerCandidates(t, dx, bx, dz, Bits.TrailingZeroCount(bzm)) == 0) gaps++;
                        }
                    }
            return gaps;
        }

        // ------------------------------------------------------------------ edge pairs (1x2 extension)

        public struct EdgeGap
        {
            /// <summary>Direction from the free cells to the fixed neighbour cells.</summary>
            public Direction Face;
            /// <summary>Direction from a to b (along the seam).</summary>
            public Direction Along;
            public int A, B;
        }

        /// <summary>
        /// Compatible fixed pairs a→b along a seam whose two facing free cells admit no compatible pair p→q
        /// (p next to a, q next to b, q in direction Along of p). Every face, one direction along it.
        /// </summary>
        public static List<EdgeGap> EdgePairs(TileTables t, Func<int, bool> ignore = null)
        {
            var gaps = new List<EdgeGap>();
            int n = t.TileCount;
            var faces = new[] { (Direction.Left, Direction.Up), (Direction.Right, Direction.Up), (Direction.Down, Direction.Right), (Direction.Up, Direction.Right) };
            foreach (var (face, along) in faces)
                for (int a = 0; a < n; a++)
                {
                    if (ignore != null && ignore(a)) continue;
                    ulong pa = t.AllowedMask(face.Opposite(), a);
                    for (ulong bm = t.AllowedMask(along, a); bm != 0; bm &= bm - 1)
                    {
                        int b = Bits.TrailingZeroCount(bm);
                        if (ignore != null && ignore(b)) continue;
                        ulong qb = t.AllowedMask(face.Opposite(), b);
                        bool ok = false;
                        for (ulong pm = pa; pm != 0 && !ok; pm &= pm - 1)
                            ok = (t.AllowedMask(along, Bits.TrailingZeroCount(pm)) & qb) != 0;
                        if (!ok) gaps.Add(new EdgeGap { Face = face, Along = along, A = a, B = b });
                    }
                }
            return gaps;
        }

        // ------------------------------------------------------------------ flat background (design 003 R2/R3)

        /// <summary>
        /// A column of tiles, one per layer, each compatible with itself in X and Z, stacking validly (floor/ceiling
        /// forced): repeated everywhere it is a valid flat world, the initial labelling of multi-pass blocks (design 003).
        /// Prefers positive weight, then the lowest index. Null if the tileset has none (multi-pass blocks then refuse it).
        /// </summary>
        public static int[] FlatColumn(TileTables t, int h)
        {
            if (!t.SupportsMask64) return null;
            ulong self = 0;
            for (int i = 0; i < t.TileCount; i++)
                if ((t.AllowedMask(Direction.Right, i) & (1UL << i)) != 0 && (t.AllowedMask(Direction.Up, i) & (1UL << i)) != 0) self |= 1UL << i;
            var dom = new ulong[h];
            for (int y = 0; y < h; y++)
            {
                ulong m = self;
                if (y == 0 && t.FloorTile >= 0) m &= 1UL << t.FloorTile;
                if (y == h - 1 && t.CeilingTile >= 0) m &= 1UL << t.CeilingTile;
                if (y > 0)
                {
                    ulong reach = 0;
                    for (ulong p = dom[y - 1]; p != 0; p &= p - 1) reach |= t.AllowedMask(Direction.Above, Bits.TrailingZeroCount(p));
                    m &= reach;
                }
                if (m == 0) return null;
                dom[y] = m;
            }
            var col = new int[h];
            ulong allowed = dom[h - 1];
            for (int y = h - 1; y >= 0; y--)
            {
                ulong m = dom[y] & allowed;
                int pick = -1;
                for (ulong p = m; p != 0; p &= p - 1) { int i = Bits.TrailingZeroCount(p); if (t.Weights[i] > 0) { pick = i; break; } }
                if (pick < 0) pick = Bits.TrailingZeroCount(m);
                col[y] = pick;
                allowed = t.AllowedMask(Direction.Below, pick);
            }
            return col;
        }
    }
}
