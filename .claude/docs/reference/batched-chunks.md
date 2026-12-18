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
