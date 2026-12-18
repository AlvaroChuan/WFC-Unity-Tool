# 003 — Seam strategies for chunked worlds (research)

- **Status:** R0-R4 done (ADR-015 accepted 2026-12-18); live streaming port pending
- **Date:** 2026-12-18
- **ADRs:** ADR-015 (Accepted, supersedes ADR-013)

## Goal
Find a way to generate an unbounded world in chunks whose seams always match, without losing the batched speed-up
(the legacy patch solver re-solves every cell 4 times). Design 002 showed that the ADR-013 checkerboard makes ~all
second-wave chunks unsatisfiable (reference/batched-chunks.md).

## Requirements (user, 2026-12-18)
1. **Order-independent**: the same seed gives the same world whatever path the player walks (open-world games).
2. **Generated content may change** only where the player cannot see it, and only if the cost is small
   (e.g. a margin re-solved before a chunk enters the view radius).
3. **Any tileset** should work. Acceptable alternative: the method checks a tileset automatically and tells the
   developer which tiles to add; then the tileset property is a stated constraint intrinsic to the algorithm
   (a research contribution in itself).
4. **Never fails**, if at all possible (otherwise: failures are local and the world always stays valid).

## Root cause
The "corner problem" (Wang tiles literature): a free cell between two fixed cells that came from separate solves.
In a 2x2 square with three fixed, mutually consistent cells, nothing guarantees a tile for the fourth.
Whether it occurs depends on (a) the tileset (2x2 completion property, per column in 3D) and (b) the order and shape
of the regions solved.

## Candidate approaches
| | Approach | Redo | Order-indep. | Guarantee | Fits requirements |
|---|---|---|---|---|---|
| A | Tileset property (2x2 / corner completion, "sub-complete" tilesets of Nested WFC) + automatic diagnosis that lists the tiles to add | 0 | yes | yes, if the property holds | yes: req. 3 alternative, req. 4 |
| B | Modifying in blocks (Merrell), deterministic layered offsets (BorisTheBrave), small margin, 4 colour waves; initial valid labelling (flat ground) + accept-only-on-success | ~margin (≈1.5x at m=2) | yes | world always valid; content may fall back to filler | yes if margin stays outside the view |
| C | Seams first: corner regions → edge strips → interiors, each solved with a discarded halo | 0 | yes | no (enclosed interior can fail) | needs R2 numbers |
| D | Precomputed seam library (corner-coloured Wang tiles), runtime interiors only | ~0 | yes | as C | repetition at corners |
| E | Optimistic checkerboard + local repair | ∝ failures | partly | no | ruled out (req. 1) unless repair is deterministic |
| F | Sliding window (one growing region) | 0 | no | no | ruled out (req. 1) |
| G | Cross-chunk backtracking | variable | no | no | ruled out (req. 1, GPU) |
| H | Allow and hide violations | 0 | yes | invalid | ruled out (validity contract) |

Likely shape of the answer: A (diagnosis + guarantee for tilesets that pass) combined with B or C as the scheme;
tilesets that fail the diagnosis get the list of tiles to add (no filler fallback, user decision).

## Research plan
- **R0 Literature** (cited, verified): Merrell model synthesis / modifying in blocks; BorisTheBrave infinite modifying
  in blocks; Nested WFC (sub-complete tilesets); Lagae & Dutré 2006 corner tiles; Stålberg, marian42 write-ups;
  conditions under which arc consistency implies solvability. Output: reference/seam-strategies.md.
- **R1 Tileset analysis** (offline): per tileset, rate of non-completable 2x2 corners (per column, chunk height 8),
  and which added tile(s) would close each gap. Prototype of the developer-facing diagnosis.
- **R2 Experiments** with the existing border constraints: (1) 4-colour waves, no margin; (2) refill a cleared
  interior with the ring fixed; (3) re-solve an edge strip with both ends fixed vs length; (4) margin re-solve m=1..4.
- **R3** Implement the best two as border strategies in ChunkWorldGenerator (solvers unchanged); benchmark chunks/s,
  failure rate, redo factor, GPU vs Burst. Stop before R3 to show the user R0-R2.
  Done (2026-12-18) with multi-pass blocks only (BorisTheBrave's "layers") (user decision after R2): 0 failures in 77,040 blocks, ~3.5-4.5x work,
  GPU ≈ 1.8x Burst (reference/seam-strategies.md, R3).
- **R4** ADR superseding ADR-013 (ADR-015, accepted 2026-12-18); design 002 updated. Open: port live streaming.

## Open questions
- Decided (user, 2026-12-18): plain filler content is not acceptable. B's flat-ground fallback is cut; B stays a
  candidate only if its margin re-solve itself never fails (e.g. for tilesets that pass the R1 diagnosis).
- Visibility budget: generation horizon = view radius + margin chunks; cost of keeping that ring ahead.
- Can the diagnosis also prove that interiors (not only corners) never fail for a passing tileset?
