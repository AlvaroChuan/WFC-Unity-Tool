using WFC.Core;

namespace WFC.Solvers.Cpu
{
    /// <summary>Bitmask helpers shared by the bitmask CPU variants.</summary>
    internal static class BitmaskTables
    {
        public static ulong[][] Build(TileTables t)
        {
            var table = new ulong[Directions.Count][];
            for (int d = 0; d < Directions.Count; d++)
            {
                table[d] = new ulong[t.TileCount];
                for (int i = 0; i < t.TileCount; i++) table[d][i] = t.AllowedMask((Direction)d, i);
            }
            return table;
        }

        /// <summary>
        /// Union of dirTable[i] over the tiles i in neighbourMask. Shifts the mask and stops at its highest set bit
        /// (step 6; legacy tested all tileCount bits). Faster than set-bit iteration on the mostly dense masks seen here.
        /// </summary>
        public static ulong Support(ulong[] dirTable, ulong neighbourMask)
        {
            ulong allowed = 0;
            for (int i = 0; neighbourMask != 0; i++, neighbourMask >>= 1)
                if ((neighbourMask & 1UL) != 0) allowed |= dirTable[i];
            return allowed;
        }
    }

    /// <summary>
    /// Flat list domains (ADR-007): cell c holds Len[c] tile ids in ascending order at Items[c * T ..].
    /// Same contents as the legacy List&lt;int&gt; per cell, without per-cell objects or allocation in the loop.
    /// </summary>
    internal sealed class ListDomains
    {
        public readonly int[] Items;
        public readonly int[] Len;
        private readonly int tiles;

        public ListDomains(int cells, int tileCount)
        {
            tiles = tileCount;
            Items = new int[cells * tileCount];
            Len = new int[cells];
        }

        public int Offset(int c) => c * tiles;

        public void ResetAll()
        {
            for (int c = 0, o = 0; c < Len.Length; c++, o += tiles)
            {
                for (int t = 0; t < tiles; t++) Items[o + t] = t;
                Len[c] = tiles;
            }
        }

        public void Fix(int c, int tile) { Items[c * tiles] = tile; Len[c] = 1; }

        /// <summary>Domain of cell c = the tiles of mask, ascending (border constraints, ADR-013).</summary>
        public void SetFromMask(int c, ulong mask)
        {
            int o = c * tiles, n = 0;
            for (int t = 0; t < tiles && t < 64; t++)
                if ((mask & (1UL << t)) != 0) Items[o + n++] = t;
            Len[c] = n;
        }

        public void Set(int c, int[] src, int count)
        {
            System.Array.Copy(src, 0, Items, c * tiles, count);
            Len[c] = count;
        }

        public void CopyTo(int c, int[] dst) => System.Array.Copy(Items, c * tiles, dst, 0, Len[c]);
    }

    /// <summary>
    /// Support set of one neighbour as a stamped mark array (ADR-007): marking costs the sum of the Allowed list lengths,
    /// membership is O(1). Replaces the legacy concatenated list + List.Contains.
    /// </summary>
    internal sealed class SupportMarks
    {
        private readonly int[] mark;
        private int stamp;

        public SupportMarks(int tileCount) { mark = new int[tileCount]; }

        /// <summary>Mark the tiles allowed in direction <paramref name="back"/> of any tile still possible in cell n.</summary>
        public void MarkSupport(TileTables t, ListDomains dom, int n, Direction back)
        {
            if (stamp == int.MaxValue) { System.Array.Clear(mark, 0, mark.Length); stamp = 0; }
            stamp++;
            int o = dom.Offset(n), len = dom.Len[n];
            for (int i = 0; i < len; i++)
                foreach (int u in t.Allowed(back, dom.Items[o + i])) mark[u] = stamp;
        }

        /// <summary>Keep the marked options (order preserved); returns the new count.</summary>
        public int Filter(int[] options, int count)
        {
            int kept = 0;
            for (int i = 0; i < count; i++)
                if (mark[options[i]] == stamp) options[kept++] = options[i];
            return kept;
        }
    }
}
