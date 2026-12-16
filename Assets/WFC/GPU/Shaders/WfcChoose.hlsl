// Tile-choice rule shared by every GPU kernel (ADR-006). Exact mirror of TileTables.ChooseWeighted (C#); keep identical.
// If any tile in the domain has weight > 0, pick among those proportionally to weight (ascending tile order);
// otherwise pick uniformly among the domain's tiles. Returns -1 for an empty domain.
//
// Before including, define WFC_WEIGHT(t) as the (non-negative) int weight of tile t, e.g.
//   #define WFC_WEIGHT(t) tileObjects[t].probability
// The list overload needs MAX_NEIGHBOURS (fixed option arrays, ascending, padded with -1).
#ifndef WFC_CHOOSE_INCLUDED
#define WFC_CHOOSE_INCLUDED

#include "WfcRandom.hlsl"

bool WfcHasTile(uint2 mask, uint t) { return ((t < 32u ? mask.x >> t : mask.y >> (t - 32u)) & 1u) != 0; }

// Bitmask domain: bit t of (mask.x | mask.y << 32) set = tile t possible. Only tiles < tileCount are read.
int WfcChooseWeightedMask(uint2 mask, uint tileCount, uint r)
{
    uint total = 0, count = 0, t;
    for (t = 0; t < tileCount; t++)
        if (WfcHasTile(mask, t)) { total += (uint)WFC_WEIGHT(t); count++; }
    if (count == 0) return -1;

    if (total > 0)
    {
        uint target = WfcRange(r, total);
        for (t = 0; t < tileCount; t++)
        {
            if (!WfcHasTile(mask, t)) continue;
            uint w = (uint)WFC_WEIGHT(t);
            if (target < w) return (int)t;
            target -= w;
        }
    }

    uint k = WfcRange(r, count);
    for (t = 0; t < tileCount; t++)
    {
        if (!WfcHasTile(mask, t)) continue;
        if (k == 0) return (int)t;
        k--;
    }
    return -1; // unreachable
}

#ifdef MAX_NEIGHBOURS
// List domain: options[0..n) ascending, terminated by -1 (or full).
int WfcChooseWeightedList(int options[MAX_NEIGHBOURS], uint r)
{
    uint total = 0, count = 0, i;
    for (i = 0; i < MAX_NEIGHBOURS && options[i] != -1; i++) total += (uint)WFC_WEIGHT(options[i]);
    count = i;
    if (count == 0) return -1;

    if (total > 0)
    {
        uint target = WfcRange(r, total);
        for (i = 0; i < count; i++)
        {
            uint w = (uint)WFC_WEIGHT(options[i]);
            if (target < w) return options[i];
            target -= w;
        }
    }

    return options[WfcRange(r, count)];
}
#endif

#endif
