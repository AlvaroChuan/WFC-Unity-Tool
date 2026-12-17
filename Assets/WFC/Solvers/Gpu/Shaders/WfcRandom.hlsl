// Shared counter-based RNG (design 001 step 4, ADR-004). Mirror of Assets/WFC/Core/WfcRandom.cs; keep identical.
// Keys are chained: WfcMix(WfcMix(WfcKey(seed, purpose), step), cell).
#ifndef WFC_RANDOM_INCLUDED
#define WFC_RANDOM_INCLUDED

#define WFC_RNG_TIEBREAK 1u
#define WFC_RNG_TILECHOICE 2u

// PCG-RXS-M-XS 32-bit hash (Jarzynski & Olano 2020).
uint WfcHash(uint v)
{
    uint state = v * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

uint WfcMix(uint key, uint x) { return WfcHash(x + key); }

uint WfcKey(uint seed, uint purpose) { return WfcMix(WfcHash(seed), purpose); }

// High 32 bits of a 32x32-bit product (no 64-bit integers needed).
uint WfcMulHi(uint a, uint b)
{
    uint aL = a & 0xFFFFu, aH = a >> 16u;
    uint bL = b & 0xFFFFu, bH = b >> 16u;
    uint ll = aL * bL, lh = aL * bH, hl = aH * bL, hh = aH * bH;
    uint mid = (ll >> 16u) + (lh & 0xFFFFu) + (hl & 0xFFFFu);
    return hh + (lh >> 16u) + (hl >> 16u) + (mid >> 16u);
}

// Uniform integer in [0, n): floor(r * n / 2^32).
uint WfcRange(uint r, uint n) { return WfcMulHi(r, n); }

#endif
