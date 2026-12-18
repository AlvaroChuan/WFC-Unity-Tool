# ADR-015: Chunk seams by multi-pass blocks (modifying in blocks) over a flat background

- **Status:** Accepted (user, 2026-12-18)
- **Date:** 2026-12-18
- **Related:** ../design/003-seam-strategies-research.md, ../reference/seam-strategies.md (R0-R3), ../design/002-batched-chunks.md;
  supersedes ADR-013

## Context
ADR-013 (face cells narrowed by finished neighbours, checkerboard waves) makes nearly every second-wave chunk
unsatisfiable: a corner cell between two independently solved neighbours often has no tile (R1: 62 % of corner pairs
have no completion on the shipped tilesets). The user's requirements (design 003): order-independent, visible content never
changes, any tileset (or an automatic diagnosis), never fails. R2 measured BorisTheBrave's modifying in blocks (4 passes; he calls them layers) with
no failures; the user approved it for R3. R3 built it on the batched solvers: 0 failures in 77,040 blocks, all seams valid.

## Decision
1. Chunked worlds use `SeamStrategy.MultiPassBlocks` by default. The world starts as a flat valid labelling (one
   self-compatible tile per height, found by `SeamAnalysis.FlatColumn`); a tileset without one is refused with a message.
2. Four passes of blocks, each one chunk minus a 1-cell gap and the full world height, offset by half a chunk
   (P1 (0,0), P2 (+x), P3 (+x,+z), P4 (+z)). A pass is a sweep over the map, not a height level.
   A block is solved with the state after the previous pass fixed around it (border masks), from a seed of
   (run seed, pass, block). Success replaces the region; failure keeps the previous content (the world stays valid).
3. Block results are memoised and never recomputed. A chunk is delivered once its dependency footprint is computed;
   the earliest pass with queued blocks runs first. Blocks of one pass are batched on any `IChunkBatchSolver`
   (solvers unchanged).
4. ADR-013 stays available as `SeamStrategy.NeighbourEdges` for comparison only.

## Alternatives considered
- ADR-013 checkerboard (2 waves) — fails ~all second-wave chunks (design 002 findings).
- Four-colour waves — still ~1/3 of wave-4 chunks fail (R2).
- Tileset property only (corner-complete tilesets) — shipped tilesets fail it by 37-39 missing tiles each (R1); kept as
  a diagnosis, not as the scheme.
- Seams-first / seam library — enclosed interiors can still fail; no guarantee (design 003 table).
- Sliding window / cross-chunk backtracking — order-dependent (requirement 1).

## Consequences
- ~3.5x the solver work of one pass in an unbounded world (4 passes × 225/256 cells); more near a finite grid's edge
  (redo 4.5 at 16x16 chunks). R3: GPU batched ≈ 750 / Burst ≈ 410 whole-world chunks/s at 16x16 (Editor, laptop).
- Live streaming must generate the footprint (~1.5 chunks beyond the view radius) before a chunk is shown; the
  session still uses ADR-013 and must be ported.
- "Never fails" is empirical, not proven: a failed pass-1 block would leave flat background visible; this never happened.
  Background columns are counted in every run (`background_columns`).
- Memory grows with the explored area (all blocks of 4 passes are kept); eviction is future work.
