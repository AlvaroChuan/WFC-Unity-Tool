# Wavefront profiling: why one GPU solve loses to CPU-Bitmask-AC3

_2026-12-18. Tool: `Assets/WFC/Tests/Editor/WavefrontProfiling.cs` (Explicit test; run by name with
`--include-explicit true`). Output: `BenchmarkResults/profiling/wavefront_{gpu}_{time}.csv`._

## Method
- Same problem/seed solved by CPU-Bitmask-AC3 and GPU-Wavefront-AC3 (5 tilesets × 3 seeds × 16/32/64 ×8× same).
- Kernel counters (State[5], State[6]): propagation levels (3 group barriers each) and peak level size.
- GPU solve ms is split by microbenchmarks with the same counts:
  - host = empty dispatch + 8-byte readback × dispatches;
  - select = `Kernel_TestSelect` for (collapses + attempts) steps on an all-free grid (upper bound);
  - barriers = `Kernel_TestBarriers` for the same number of levels (sync cost with no work);
  - work = the remainder (cell revisions, Support loops, queue atomics, memory latency, tid-0 collapse).
- Numbers are Editor/Mono, so they are indicative only. Compare across PCs only from the same machine (see status).

## Results: RTX 4080 Laptop / i7-13700HX (medians over 15 runs, all identical in counts to CPU)

| Size | CPU ms | GPU ms | select | barriers | work | host | levels/collapse | cells/level | thread use |
|---|---|---|---|---|---|---|---|---|---|
| 16x8x16 (1,536 collapses) | ~6 | ~17 | ~1.3 | ~0.9 | ~13 | 0.6 | 1.3 | ~8.5 | 0.8 % |
| 32x8x32 (6,144) | ~28 | ~63 | ~11.7 | ~4.4 | ~46 | 0.9 | 1.3 | ~9 | 0.9 % |
| 64x8x64 (24,576) | ~118 | ~503 | ~272 | ~13.4 | ~210 | 5.6 | 1.3 | ~9 | 0.9 % |

## Findings
1. **No parallelism to exploit inside a level.** A collapse triggers about 1.3 propagation levels of about 9 cells each,
   so about 9 of the 1024 threads work and the rest wait at barriers. The CPU and GPU revise the same number of cells (about 11 per collapse).
2. **Barriers are not the problem**: about 0.5 µs per level, 3–7 % of the solve.
3. **Serial work per thread dominates (`work`)**: about 6 µs per level for about 9 revisions done in parallel. One revision
   runs `Support()` for 6 neighbours, a loop over each neighbour's set bits (up to 64 serial groupshared
   lookups), plus dependent global loads and atomics. A single GPU thread is roughly 10–20× slower than a CPU core on
   this dependent code, and 9-wide parallelism does not make up for it.
4. **The argmin scales with the square of the size**: it rescans every cell for every collapse (the tie-break noise changes each step), with 2 global
   loads per cell. Share of the solve: 8 % at 16, 19 % at 32, 54 % at 64.
5. CPU per collapse stays at about 4–5 µs (Mono). GPU per collapse: 11 µs (16), 10 µs (32), 20 µs (64).

## Step 1: 4-bit Support lookup table (2026-12-18, same laptop)
`Support` = one groupshared lookup per 4-tile group (`gsNibble`, 12 KB) instead of one per set bit. Same counts
(collapses, revisions, levels) for all 45 runs, so the propagation is identical. Medians, old -> new:

| Size | GPU ms | work ms | CPU ms (same run, noise reference) |
|---|---|---|---|
| 16x8x16 | 18.5 -> 14.4 | 15.5 -> 11.3 | 5.9 -> 4.8 |
| 32x8x32 | 63.2 -> 46.8 | 45.9 -> 31.9 | 28.2 -> 20.2 |
| 64x8x64 | 502 -> 427 | 210 -> 130 | 118 -> 96 |

The CPU moved by 20–30 % between runs with no code change (laptop power and thermal state), so only same-session comparisons are meaningful.
The argmin now dominates at 64 (271 of 427 ms).

## Implications / options (not yet decided)
- A single solve on one SM is latency-bound. The GPU's case is **throughput**: one chunk per thread group across all SMs
  (58 on the 4080 Laptop, 68 on the 3080). The fair rival there is a multi-core Burst/Jobs CPU, not one core.
- Cheaper revisions: nibble support tables (`[dir][nibble position][16 values]` uint2 = 12 KB groupshared), so `Support` costs
  16 lookups instead of up to 64; or parallelise one revision over lanes (cell × dir × tile, groupshared InterlockedOr).
  The same table trick applies to the CPU bitmask solvers (fairness).
- Cheaper argmin: keep per-cell entropy in groupshared (1 byte/cell, fits up to about 16k cells, i.e. 32x8x32 and 16x8x16
  chunks) so the scan reads no global memory. Making it incremental would need a step-independent tie-break, which changes maps (ADR).
