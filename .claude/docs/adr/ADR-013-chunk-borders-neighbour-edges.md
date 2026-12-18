# ADR-013: Chunk borders from finished neighbour edges, scheduled so neighbours never run together

- **Status:** Accepted (user, 2026-12-18)
- **Date:** 2026-12-18
- **Related:** ../design/002-batched-chunks.md, ADR-003 (native recovery, reported), ADR-012

## Context
An open world is generated as independent chunks that must agree at their seams. Options discussed with the user:
(1) constrain a chunk by the finished edges of its neighbours; (2) solve chunks independently, then clear and re-solve
a strip along each seam; (3) ignore seams (throughput only, not usable in a game).

## Decision
1. A chunk's face cells start with their domains narrowed to the tiles compatible with the finished neighbour tile
   across the face. Nothing is forced; the solver's algorithm is unchanged.
2. A chunk may start only when none of its four face neighbours is running. Batches are picked greedily in priority
   order (row order ahead of time, distance to the viewer live). Ahead of time this gives two checkerboard waves.
3. A chunk that cannot satisfy its borders within its budget is a seam failure: reported (count, rate), left
   unassigned, and it constrains nobody. No repair in this design; if the rate is high, a repair strategy gets its own ADR.
4. Chunk seeds come from the run seed and the chunk coordinates, so results do not depend on batching.

## Alternatives considered
- Independent chunks + seam re-solve: more parallel first pass, but seams can still fail and the re-solve is a
  second algorithm to benchmark. Rejected by the user.
- No seam matching: not usable in a real world. Rejected.

## Consequences
- Problems carry per-cell initial masks; every chunk-capable solver must seed propagation from constrained cells.
- White (second-wave) chunks are constrained on up to four sides: higher contradiction rates than free chunks.
- Live streaming can never run two neighbours at once, which limits batch size near the viewer.
