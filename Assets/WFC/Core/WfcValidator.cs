using System.Collections.Generic;

namespace WFC.Core
{
    public sealed class ValidationReport
    {
        public int UnassignedCells;      // tile id outside [0, TileCount)
        public int AdjacencyViolations;  // face-adjacent pairs not allowed by the tables (each pair counted once)
        public int BoundaryViolations;   // floor/ceiling cells not holding the forced tile, or cells outside their constraint (ADR-013)
        public readonly List<string> Samples = new List<string>();

        public bool IsValid => UnassignedCells == 0 && AdjacencyViolations == 0 && BoundaryViolations == 0;

        public override string ToString() => IsValid
            ? "valid"
            : $"INVALID: unassigned={UnassignedCells}, adjacency={AdjacencyViolations}, boundary={BoundaryViolations}"
              + (Samples.Count > 0 ? "\n  " + string.Join("\n  ", Samples) : "");
    }

    /// <summary>
    /// Validity gate of design 001: a map is valid iff every cell has a tile, every face-adjacent pair is allowed
    /// by the adjacency tables, and the boundary conditions hold. Independent of any solver.
    /// </summary>
    public static class WfcValidator
    {
        public const int MaxSamples = 20;

        public static ValidationReport Validate(WfcProblem p, int[] tiles)
        {
            var r = new ValidationReport();
            TileTables t = p.Tables;
            if (tiles == null || tiles.Length != p.CellCount)
            {
                r.UnassignedCells = p.CellCount;
                r.Samples.Add($"tile array length {(tiles == null ? "null" : tiles.Length.ToString())}, expected {p.CellCount}");
                return r;
            }

            for (int c = 0; c < tiles.Length; c++)
            {
                int a = tiles[c];
                p.Coord(c, out int x, out int y, out int z);
                if (a < 0 || a >= t.TileCount)
                {
                    r.UnassignedCells++;
                    Sample(r, $"cell ({x},{y},{z}) unassigned ({a})");
                    continue;
                }

                int forced = p.ForcedTile(c);
                if (forced >= 0 && a != forced)
                {
                    r.BoundaryViolations++;
                    Sample(r, $"cell ({x},{y},{z}) holds {t.Tiles[a].Name}, boundary requires {t.Tiles[forced].Name}");
                }
                else if (a < 64 && (p.Constraint(c) & (1UL << a)) == 0)
                {
                    r.BoundaryViolations++;
                    Sample(r, $"cell ({x},{y},{z}) holds {t.Tiles[a].Name}, outside its border constraint");
                }

                // Each adjacent pair once: check the positive directions only.
                Check(p, tiles, r, c, a, Direction.Up, x, y, z);
                Check(p, tiles, r, c, a, Direction.Right, x, y, z);
                Check(p, tiles, r, c, a, Direction.Above, x, y, z);
            }
            return r;
        }

        static void Check(WfcProblem p, int[] tiles, ValidationReport r, int c, int a, Direction d, int x, int y, int z)
        {
            int n = p.Neighbour(c, d);
            if (n < 0) return;
            int b = tiles[n];
            if (b < 0 || b >= p.Tables.TileCount) return; // counted as unassigned on its own cell
            if (!p.Tables.IsAllowed(a, d, b))
            {
                r.AdjacencyViolations++;
                Sample(r, $"cell ({x},{y},{z}) {p.Tables.Tiles[a].Name} -> {d} -> {p.Tables.Tiles[b].Name} not allowed");
            }
        }

        static void Sample(ValidationReport r, string s)
        {
            if (r.Samples.Count < MaxSamples) r.Samples.Add(s);
        }
    }
}
