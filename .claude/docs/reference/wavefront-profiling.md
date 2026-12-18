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
Tags (ADR-012): before = `v-GPU-Wavefront-AC3-persistent` (ab17b58), after = `v-GPU-Wavefront-AC3-lut` (5cdcda1).
`Support` = one groupshared lookup per 4-tile group (`gsNibble`, 12 KB) instead of one per set bit. Same counts
(collapses, revisions, levels) for all 45 runs, so the propagation is identical. Medians, old -> new:

| Size | GPU ms | work ms | CPU ms (same run, noise reference) |
|---|---|---|---|
| 16x8x16 | 18.5 -> 14.4 | 15.5 -> 11.3 | 5.9 -> 4.8 |
| 32x8x32 | 63.2 -> 46.8 | 45.9 -> 31.9 | 28.2 -> 20.2 |
| 64x8x64 | 502 -> 427 | 210 -> 130 | 118 -> 96 |

The CPU moved by 20–30 % between runs with no code change (laptop power and thermal state), so only same-session comparisons are meaningful.
The argmin now dominates at 64 (271 of 427 ms).

## Step 2 (rejected): groupshared entropy for the argmin (2026-12-18, same laptop)
Tried: 1 byte per cell in groupshared memory (up to 16k cells), skip the hash for cells that cannot beat the best, then
also skip `InterlockedMin` for threads that cannot win. Counts identical, but no gain: 32x8x32 46.8 -> 47.4 -> 47.8 ms
(argmin 9.5 -> 8.5 -> 10.1); 64x8x64 (device-memory fallback path) 427 -> 488 ms, worse in both runs (extra branch and
register pressure; FXC warning X4714). Reverted. So the argmin at <= 32x8x32 is not limited by device-memory reads or
atomic contention, but by its per-step fixed cost (3 barriers + a short serial loop): about 1.5 µs per step. At 64x8x64 it
is device-memory bound (about 11 µs per step), which a groupshared copy cannot hold.
Conclusion: at 32x8x32 even a free argmin would only give 47 -> ~37 ms against CPU ~20 ms. The `work` part (revisions)
must use more threads; that needs wave intrinsics (D3D12 + DXC) or a different decomposition.

## Step 3 (rejected): split each level across the group (2026-12-18, same laptop)
Tried: per level, one thread per (queued cell, direction, 4-tile group) doing one lookup + groupshared InterlockedOr,
then one thread per cell intersects the 6 results (~490 busy threads instead of ~9). Same collapses and revisions on all
45 runs, but no gain: 32x8x32 46.8 -> 45.6 ms (work 31.9 -> 30.5), 64x8x64 427 -> 434 ms. Reverted.
Reading: the cost of a level (about 3.9 µs at 32x8x32) does not depend on how many threads share the arithmetic. Hypothesis
(not yet measured in isolation): it is a chain of dependent device-memory accesses per level, each a few hundred ns:
Queue -> Chosen -> neighbour Masks -> Masks write -> Stamp InterlockedMax (global atomic) -> Queue write ->
AllMemoryBarrier, plus the serial collapse on thread 0 (tile choice + 6 enqueues with global atomics).
If so, the lever is keeping all per-cell state in groupshared memory (masks 8 B/cell, chosen/queued as bitsets), which
only fits small chunks (about 16x8x16 with 64 tiles next to the 12 KB lookup table). That is the chunk kernel design.

## Step 4: all per-cell state in groupshared memory (2026-12-18, same laptop)
`WavefrontAc3Shared.compute` / `GpuWavefrontSharedSolver` (≤ 2048 cells, ≤ 64 tiles): masks in groupshared, collapsed
and dirty bitsets replace Chosen/Stamp/Queue; device memory only at dispatch start/end. Identical maps (15/15 profiled,
plus test `SharedStateKernelMatchesDeviceKernel`). 16x8x16 medians: CPU 5.4 ms, GPU 11.2 ms, GPU shared 9.5 ms;
per level 5.4 -> 4.6 µs. The hypothesis is rejected: device-memory latency is only ~15 % of the cost.
Remaining model (by elimination): a collapse goes through ~10 synchronised phases (argmin 3, clear, serial collapse on
thread 0, ~1.3 levels × 3, end check). Each phase costs its slowest thread's critical path, ~0.3–0.5 µs on one SM.
1,536 collapses × ~10 phases × ~0.4 µs ≈ the measured time. None of steps 2–4 reduced the number of phases.
Conclusion: with one collapse per step, a single small map on one thread group has a floor that a native CPU likely beats.
The ways out are throughput (many chunks, one per group) or fewer steps (parallel collapses; changes maps, needs an ADR).

## Implications / options (not yet decided)
- A single solve on one SM is latency-bound. The GPU's case is **throughput**: one chunk per thread group across all SMs
  (58 on the 4080 Laptop, 68 on the 3080). The fair rival there is a multi-core Burst/Jobs CPU, not one core.
- Cheaper revisions: nibble support tables (`[dir][nibble position][16 values]` uint2 = 12 KB groupshared), so `Support` costs
  16 lookups instead of up to 64; or parallelise one revision over lanes (cell × dir × tile, groupshared InterlockedOr).
  The same table trick applies to the CPU bitmask solvers (fairness).
- Cheaper argmin: keep per-cell entropy in groupshared (1 byte/cell, fits up to about 16k cells, i.e. 32x8x32 and 16x8x16
  chunks) so the scan reads no global memory. Making it incremental would need a step-independent tie-break, which changes maps (ADR).
