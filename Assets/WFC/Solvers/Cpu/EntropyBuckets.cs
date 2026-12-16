namespace WFC.Solvers.Cpu
{
    /// <summary>
    /// Min-entropy selection structure of the CPU solvers (design 001 step 6, replaces the O(N) scan per selection).
    /// All cells live in one permutation array grouped into contiguous buckets: bucket 0 = collapsed cells, bucket e + 1
    /// = uncollapsed cells with entropy e. Moving a cell to the neighbouring bucket is one swap, so an entropy change costs
    /// O(|delta|), finding the minimum costs O(MaxEntropy), and picking the k-th cell of the minimum bucket is O(1).
    /// The order inside a bucket depends only on the sequence of updates, so selection is deterministic.
    /// </summary>
    public sealed class EntropyBuckets
    {
        private int[] cells;   // permutation of cell ids, grouped by bucket
        private int[] pos;     // pos[c] = index of c in cells
        private int[] bucket;  // bucket of each cell
        private int[] start;   // start[b] = first index of bucket b; start[buckets] = N
        private int maxEntropy;

        /// <summary>Every cell uncollapsed with entropy <paramref name="initialEntropy"/>.</summary>
        public void Reset(int n, int initialEntropy)
        {
            if (cells == null || cells.Length != n)
            {
                cells = new int[n];
                pos = new int[n];
                bucket = new int[n];
            }
            if (start == null || start.Length != initialEntropy + 3) start = new int[initialEntropy + 3];
            maxEntropy = initialEntropy;
            int b = initialEntropy + 1;
            for (int c = 0; c < n; c++) { cells[c] = c; pos[c] = c; bucket[c] = b; }
            for (int i = 0; i <= b; i++) start[i] = 0;
            start[b + 1] = n;
        }

        /// <summary>Set the entropy of an uncollapsed cell (0 ≤ e ≤ initial entropy).</summary>
        public void Set(int c, int e) => MoveTo(c, e + 1);

        /// <summary>Remove the cell from selection.</summary>
        public void Collapse(int c) => MoveTo(c, 0);

        /// <summary>
        /// Minimum entropy among uncollapsed cells and the number of cells holding it; false if all are collapsed.
        /// Pick one with <see cref="At"/>(0 ≤ k &lt; ties).
        /// </summary>
        public bool Min(out int entropy, out int ties)
        {
            for (int b = 1; b <= maxEntropy + 1; b++)
            {
                int count = start[b + 1] - start[b];
                if (count > 0) { entropy = b - 1; ties = count; return true; }
            }
            entropy = -1; ties = 0;
            return false;
        }

        /// <summary>The k-th cell of the bucket of entropy e.</summary>
        public int At(int entropy, int k) => cells[start[entropy + 1] + k];

        private void MoveTo(int c, int target)
        {
            int b = bucket[c];
            while (b > target)
            {
                // Swap c with the first cell of its bucket, then shrink the bucket from the front.
                int first = start[b];
                Swap(pos[c], first);
                start[b] = first + 1;
                b--;
            }
            while (b < target)
            {
                // Swap c with the last cell of its bucket, then grow the next bucket backwards.
                int last = start[b + 1] - 1;
                Swap(pos[c], last);
                start[b + 1] = last;
                b++;
            }
            bucket[c] = b;
        }

        private void Swap(int i, int j)
        {
            if (i == j) return;
            int a = cells[i], b = cells[j];
            cells[i] = b; pos[b] = i;
            cells[j] = a; pos[a] = j;
        }
    }
}
