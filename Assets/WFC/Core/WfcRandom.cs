namespace WFC.Core
{
    /// <summary>
    /// Shared counter-based RNG (design 001 step 4, ADR-004). Stateless: every random number is a hash of its key, so
    /// results do not depend on call order or GPU thread scheduling. Solvers/Gpu/Shaders/WfcRandom.hlsl is a line-by-line
    /// mirror; RandomTests cross-checks both.
    ///
    /// Keys are built by chaining: <c>Mix(Mix(Key(seed, purpose), step), cell)</c>.
    /// Hash: PCG-RXS-M-XS 32-bit (Jarzynski &amp; Olano 2020, "Hash Functions for GPU Rendering").
    /// </summary>
    public static class WfcRandom
    {
        /// <summary>Purpose ids keep the streams for different decisions independent.</summary>
        public const uint TieBreak = 1;
        public const uint TileChoice = 2;
        /// <summary>Chunk seeds of a chunked world (design 002): Mix(Mix(Key(seed, Chunk), cx), cz). Host-side only.</summary>
        public const uint Chunk = 3;
        /// <summary>Block seeds of multi-pass blocks (design 003 R3): Mix(Mix(Mix(Key(seed, Block), pass), bx), bz). Host-side only.</summary>
        public const uint Block = 4;

        public static uint Hash(uint v)
        {
            unchecked
            {
                uint state = v * 747796405u + 2891336453u;
                uint word = ((state >> (int)((state >> 28) + 4u)) ^ state) * 277803737u;
                return (word >> 22) ^ word;
            }
        }

        /// <summary>Extend a key with one more counter.</summary>
        public static uint Mix(uint key, uint x) => Hash(unchecked(x + key));

        /// <summary>Root key of a stream.</summary>
        public static uint Key(uint seed, uint purpose) => Mix(Hash(seed), purpose);

        /// <summary>Uniform integer in [0, n) from a 32-bit random value: floor(r * n / 2^32) (multiply-high).</summary>
        public static uint Range(uint r, uint n) => (uint)(((ulong)r * n) >> 32);

        public static int Range(uint r, int n) => (int)Range(r, (uint)n);
    }
}
