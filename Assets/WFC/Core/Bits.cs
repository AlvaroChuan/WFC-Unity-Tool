namespace WFC.Core
{
    /// <summary>Branch-free 64-bit helpers shared by every bitmask code path (step 6: no per-bit loops over all 64 bits).</summary>
    public static class Bits
    {
        private static readonly int[] DeBruijn64 =
        {
            0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
            62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
            63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
            46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6,
        };

        /// <summary>Number of set bits.</summary>
        public static int PopCount(ulong v)
        {
            v -= (v >> 1) & 0x5555555555555555UL;
            v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
            v = (v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((v * 0x0101010101010101UL) >> 56);
        }

        /// <summary>Index of the lowest set bit; v must be non-zero.</summary>
        public static int TrailingZeroCount(ulong v) =>
            DeBruijn64[((v & (ulong)-(long)v) * 0x03F79D71B4CB0A89UL) >> 58];
    }
}
