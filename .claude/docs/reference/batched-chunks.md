# Batched chunks: findings

Design: ../design/002-batched-chunks.md. Machine: laptop (RTX 4080 Laptop, i7-13700HX) unless noted.

## Seam failures with checkerboard waves (2026-12-18) — blocks ADR-013 as designed
Setup: 4x4 chunks of 16x8x16, SOLID floor / EMPTY ceiling, seeds 1-3, Seq:CPU-Bitmask-AC3, 100 attempts per chunk.

| Tileset | Failed chunks | of which Unsatisfiable | Wave-1 failures |
|---|---|---|---|
| Colis (32 tiles) | 24/48 | 24 | 0 |
| Mercum (33) | 22/48 | 22 | 0 |
| Phobos (33) | 24/48 | 24 | 0 |
| Platum (32) | 23/48 | 23 | 0 |
| Regio (32) | 24/48 | 24 | 0 |

Every second-wave chunk (or nearly) fails **before solving**: some corner cell has an empty initial domain. A corner
cell of a chunk touches two finished neighbours on perpendicular faces; those neighbours were generated independently
(they are diagonal to each other), so the two tiles across the faces often admit no common tile. Example (Mercum,
seed 7, 6x5x6): the 8 empty cells were all at chunk corners (x, z ∈ {0, 5}), none on plain edges.
No ordering under ADR-013 avoids it: any chunk with finished neighbours on two perpendicular sides has such corners
(scanline order has the same left + down case). The fix needs a design decision (see design 002, open questions).

## Ahead of time (2026-12-18, Editor, laptop) — `ChunkSuite_aot_20261218_150106`
Suite `Suites/ChunkSuite.asset`: 5 tilesets, chunks 16x8x16, worlds 4x4 / 8x8 / 16x16 chunks, 5 seeds + 1 warm-up,
50 attempts per chunk. Sequential baselines only up to 64 chunks. Summary: `Tools/benchmark/chunk_summary.py`.
Every successful chunk had valid seams (475 measured worlds). Second-wave chunks: ~100 % Unsatisfiable (section above),
so only wave 1 (free chunks: 8 / 32 / 128) is a clean throughput number.

Wave-1 chunks/s, median over tilesets (each tileset: median of 5 seeds):

| Method | 8 chunks (4x4) | 32 (8x8) | 128 (16x16) |
|---|---|---|---|
| Seq:CPU-Bitmask-AC3 (1 core, Mono) | 194 | 194 | – |
| Seq:GPU-Wavefront-AC3-Shared | 107 | 110 | – |
| CPU-Chunks-Bitmask-AC3-Burst (24 logical cores) | 777 | 1,986 | 2,631 |
| GPU-Chunks-…-Shared, 128 threads/chunk | 200 | 1,016 | 2,768 |
| GPU-Chunks-…-Shared, 256 (default) | 563 | 2,052 | 2,949 |
| GPU-Chunks-…-Shared, 512 | 301 | 1,060 | 3,011 |
| GPU-Chunks-…-Shared, 1024 | 212 | 1,037 | 1,987 |

Notes:
- Burst ≈ 13x one Mono core. The GPU batch beats Burst only at the largest batch here, by ~10 %.
- **GPU clock ramp-up dominates small and cold batches.** Same 128-chunk batch solved three times in a row
  (Mercum, sync): GPU poll 200 → 90 → 22 ms (first = kernel warm-up; then the laptop GPU ramps its clocks), Burst
  43 / 41 / 46 ms. In the suite the GPU idles between worlds (the CPU validates each world), so it rarely reaches full
  clocks. Sustained, the GPU batch is ~2x Burst (≈ 5,700 vs ≈ 2,900 chunks/s); earlier quick test with 256-1024 free
  chunks back to back: GPU (512) ≈ 7,000 vs Burst ≈ 2,500 chunks/s.
- Host-side `Begin` (masks, seeds, upload) is 3 ms (GPU) / 4-8 ms (Burst) per 128 chunks.
- 256 threads per chunk is the most robust default; 1024 is always worst (one group per SM, more barrier cost).

## Live streaming (2026-12-18, Editor Play Mode, laptop)
Viewer along +X, view radius 6 chunks, ≤ 64 chunks per batch, one batch in flight, async forms (AsyncGPUReadback /
JobHandle polling). Frame times include the Editor's own overhead (p50 ≈ 6 ms with nothing running).

**A — demand-bound, 2 chunks/s, 15 s** (`ChunkSuite_stream_20261218_151309`): every method keeps up (24-28 chunks/s).

| Method | mean main ms/frame | p99 main ms | max main ms | p99 frame ms |
|---|---|---|---|---|
| Seq:CPU-Bitmask-AC3 | 0.55-0.83 | 11-15 | 23-49 | 18-22 |
| Seq:GPU-Wavefront-AC3-Shared | 1.1-1.3 | 18-21 | 29-33 | 24-28 |
| CPU-Chunks-Bitmask-AC3-Burst | 0.03-0.04 | 0.24-0.31 | 0.3-5 | 7.8-8.9 |
| GPU-Chunks-…-Shared (any thread count) | 0.08-0.10 | 0.6-0.76 | 4-15 | 9-13 |

**B — 16 chunks/s (~192 chunks/s demand), 10 s** (`ChunkSuite_stream_20261218_152240`): still demand-bound for all.

| Method | mean main ms | p99 main ms | p99 frame ms | mean backlog (chunks) |
|---|---|---|---|---|
| Seq:CPU-Bitmask-AC3 | 12-21 | 28-45 | 37-52 | 0.8-2 |
| CPU-Chunks-Bitmask-AC3-Burst | 0.13-0.19 | 0.4-0.6 | 9-13 | 0.2-0.7 |
| GPU-Chunks-…-Shared (256 / 512) | 0.18-0.20 | ~4.5 | 15-19 | ~21 |

Findings:
- Both batched methods take the work off the main thread (≤ 0.2 ms/frame on average vs 12-21 ms sequential at B).
- Burst has the lowest latency and the smoothest frames here. The GPU's backlog (~21 chunks) is latency, not
  throughput: a batch needs a dispatch plus two async readbacks (state, then tiles), several frames, and only one batch
  is in flight; so its batches grow, and packing/unpacking them costs ~4.5 ms at p99 on the main thread.
- GPU p99 frame times are higher than Burst's (13-19 vs 8-13 ms): the solve competes with the Editor's rendering on
  the same GPU.
- Improvement targets for the GPU path (not done): double-buffered batches (dispatch the next batch before the last
  readback), read tiles only of finished chunks / in one readback with the state, pack masks with Burst.
- Seam failures differ by method in streaming (GPU ~780 Unsatisfiable vs Burst ~430 at B) because the batch order
  depends on latency; all of them come from the ADR-013 corner problem.
- Faster viewers (> 16 chunks/s) are needed to saturate; ahead-of-time numbers above give the throughput ceiling.
- Bug found and fixed during the first run: the session dropped batches that finished inside the Poll right after
  Begin (sequential baselines); test ChunkStreamingTests covers it. That run (`…_150402`) is invalid for the Seq rows.
