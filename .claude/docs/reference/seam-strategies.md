# Seam strategies: research notes (design 003)

Design: ../design/003-seam-strategies-research.md. Sections: R0 literature, synthesis, R1 tileset analysis, R2 experiments, R3 multi-pass blocks in the chunk pipeline.
Terminology: BorisTheBrave's "layers" (R0, R2) are called **passes** from R3 on: each one sweeps the map in full-height
blocks; none is a height level.

## R0 — Literature (2026-12-18)
Gathered by Gemini (agy), then the load-bearing claims checked at the source (marked ✔ = read in the source; ✘ = could
not be confirmed, not to be cited as fact).

**Merrell, model synthesis / modifying in blocks** (thesis 2009, https://paulmerrell.org/wp-content/uploads/2021/06/thesis.pdf).
- ✔ Algorithm 3.4: start from an *initial trivial solution*, then repeatedly re-solve one block with every label outside
  it fixed; "If a failure occurs, the model M reverts back to its previous state" (M0 snapshot, Sec. 3.3.6, p. 48-49).
  The world is always valid because the old block content is itself a completion of the fixed border.
- ✔ Thm 3.3.4: deciding whether an incomplete model is consistent (can be completed) is NP-complete.
- ✔ Sec. 3.3.7, Thm 3.3.6: a model is *infallible* (synthesis can never fail) if a variant restricted to small regions
  never fails; for 2x2 regions this reduces to Eq. 3.11: for all a, b, c with T(a,b) and T(a,c) there is a d with
  T(c,d) and T(b,d). That is exactly R1's "2x2 with consistent diagonal" check (`DiagonalCompletionGaps`); our five
  tilesets fail it (336-400 gap triples). It is sufficient, not necessary.
- Scan order dependent (blocks in a fixed sweep): not order-independent as published.

**BorisTheBrave, Infinite modifying in blocks** (https://www.boristhebrave.com/2021/11/08/infinite-modifying-in-blocks/; byline "Boris").
- ✔ 4 layers of blocks with gaps; each layer offset 50 % (x, then y, then x) and each block overlaps two blocks of the
  previous layer; "Each layer 4 block needs a total of 12 blocks from earlier layers"; "essentially doing 4x as much
  work"; deterministic because a block depends only on its fixed ancestor tree (order-independent).
- ✔ Failure: tiles carry forward from the previous layer; an optional known-good background under layer 1 makes the
  fallback complete. No failure rates reported; no block sizes given. Features larger than a block are impossible.

**marian42, Infinite WFC, 2023** (https://marian42.de/article/infinite-wfc/).
- ✔ Offline: one 8x8x8 starting map that tiles periodically (wrap-around propagation) plus a pool of 8x8x8 patches
  generated with that map's boundary as constraint. Runtime chunks are offset by 4 cells in X and Z; each picks its four
  overlapping patches "random but deterministic"; the shared seam region is re-solved, the rest stays fixed.
- ✔ "If this replacement map fails to generate, we just keep the blocks from the starting patches." Every chunk is
  independent (parallel, order-independent); the fallback is real pre-generated WFC content, not filler.
- Requirement: the tileset must admit a periodic (tiling) starting map.

**Nie et al., Nested WFC** (2023, https://arxiv.org/abs/2308.07307).
- ✔ Sub-complete tileset (Sec. IV-A.2): for every (north, south) edge pair, every (west, east) pair, every (north, west)
  pair and every (south, east) pair, some tile has it. Complete = all four edges permuted (|T| ≥ |E_NS|²·|E_WE|²).
- ✔ The guarantee assumes diagonal generation from a fixed top-left origin, so a cell has at most its upper and left
  edges constrained. "Determinacy" there means a finished sub-grid is never backtracked, not path independence.
  It does not cover 3-4 fixed sides (our ADR-013 second wave) nor socket exclusions. Edge-colour (Wang) model only.

**Wang / corner tiles** (Cohen et al. 2003; Lagae & Dutré 2006, https://graphics.cs.kuleuven.be/publications/LD06AWTCECC/LD06AWTCECC_paper.pdf).
- Corner-coloured complete sets tile with no contradictions, O(1) per tile, fully parallel (hash per lattice vertex),
  but need every corner combination (C⁴ tiles in 2D). Not checked in detail (✘ for exact counts); the principle matches R1:
  completeness is what removes the corner problem, and our tilesets are far from it.

**Theory** (✘ secondary, standard results): arc consistency guarantees backtrack-free search only on tree-structured
constraint graphs (Freuder 1982); grids are not trees, so AC-3 + greedy collapse can always fail on some tilesets.
General tiling questions (domino problem) are undecidable (Berger 1966), so any tileset diagnosis can only test
sufficient local conditions (Eq. 3.11, sub-completeness, R1's corner/edge checks).

**Not usable as found**: marian42 2019 (backtracking in an unbounded dictionary; the author calls it unsuitable for games:
not deterministic); Stålberg (Bad North restarts an island; Townscaper edits locally); hierarchical WFC variants do not
address seams. "Extreme WFC", "Hierarchical semi-WFC", "Chunked Hierarchical WFC" (IVCNZ 2024): no primary source read (✘).

## Synthesis (R0 + R1)
- Only two published schemes are both order-independent and never leave an invalid world: BorisTheBrave's layered
  blocks and marian42's patches. Both get there the same way as Merrell: a region is re-solved only inside a border that
  is known to have a completion (the previous content), and a failure keeps that previous content.
- Under the user's "no filler" rule the question becomes *what the previous content is*: Merrell/Boris use a trivial or
  background labelling (filler if a block fails); marian42 uses pre-generated real patches (repetition, not filler).
- A third option not in the literature: since the old content proves the block has a completion, a solver with bounded
  backtracking on a small block can be made to never fail (exhaustive within the block). Cost unknown: R2 should measure
  how often greedy AC-3 fails on such a block and how much backtracking it then needs.
- Tileset property alone (corner-complete, Eq. 3.11, sub-complete) does not hold for any shipped tileset (R1), so A
  stays a diagnosis/report feature, not the scheme.

## R1 — Tileset analysis (2026-12-18, laptop; machine-independent counts)
Code: `Core/SeamAnalysis.cs` (pure data, the prototype of the developer-facing diagnosis); Explicit test
`SeamTilesetDiagnosis.DiagnoseTilesets` → `BenchmarkResults/seams/r1_summary.csv`, `r1_missing_{tileset}.csv`.
Observed columns: 24 independent 16x8x16 CPU-Bitmask-AC3 chunks per tileset; every corner kind × every ordered pair of
distinct chunks (2,208 corners per tileset), exactly as an ADR-013 second-wave chunk sees them.

| Tileset | Tiles | Corner gap pairs | Observed corners with an empty layer | Predicted 2nd-wave chunk failure | Missing tiles (all / 90 % of observed) | 2x2 gaps (consistent diagonal) | Edge 1x2 gaps |
|---|---|---|---|---|---|---|---|
| Colis | 32 | 62.8 % | 88.6 % | 99.98 % | 37 / 22 | 336 / 6,224 | 0 |
| Mercum | 33 | 61.6 % | 86.6 % | 99.97 % | 37 / 19 | 368 / 7,788 | 0 |
| Phobos | 33 | 61.3 % | 85.8 % | 99.96 % | 39 / 18 | 400 / 7,788 | 0 |
| Platum | 32 | 62.8 % | 87.3 % | 99.97 % | 37 / 20 | 336 / 6,224 | 0 |
| Regio | 32 | 62.8 % | 88.7 % | 99.98 % | 37 / 20 | 336 / 6,224 | 0 |

Findings:
1. **Corners explain all ADR-013 failures.** Predicted second-wave failure (four independent corners) ≈ 99.97 %, as
   measured in design 002 (~100 %). The vertical chain adds nothing: every infeasible corner column already has an
   empty layer (infeasible rate = empty-layer rate on all tilesets).
2. **Single seams are safe.** No tileset has a 1x2 edge gap: two adjacent fixed cells from one solve always leave a
   compatible pair for the two cells facing them. A free region that touches **one** finished solve per face cell, and
   never two independent ones at a cell, has no local obstruction at its border (enclosed interiors: R2).
3. **Not corner-complete, not sub-complete.** 62 % of tile pairs leave a corner empty; even with a consistent diagonal
   (2x2 where three cells come from one solve), 4-6 % of triples have no fourth tile. So "the tileset passes the check
   as it is" does not hold for any of the five.
4. **Closing the gaps by adding tiles is expensive for these tilesets.** The diagnosis groups gaps by the sockets the new
   tile needs on two faces (rotations folded): 37-39 missing tiles per tileset, 18-22 to cover 90 % of observed
   failures. The top ones are mixed-height corners (Mercum: Empty|Solid 545 observed, Solid|Empty 526, Grass|Empty 441,
   Empty|Grass 426, Solid|Grass 370...). These are terrain tilesets whose height changes need a wall band one cell wide,
   so a cell cannot join two independently chosen heights. The tiles would be geometrically odd (a cliff corner with no
   wall). Only 76-92 gap pairs per tileset are caused by tile-type exclusions alone.
5. Implication for the scheme: any cell with fixed neighbours from two independent solves is a failure source with
   these tilesets. The safe invariant is Merrell's: every region's fixed border must be known to have a completion
   (e.g. it came from a solve that also covered the region, as a discarded halo or a previous valid labelling).
   Candidates C (seams first with halo) and B (modifying in blocks) keep that invariant; plain A (tileset property) is
   only a developer-facing diagnosis here, not a fix for the shipped tilesets.

## R2 — Experiments (2026-12-18, laptop, Editor/Mono, CPU-Bitmask-AC3)
Code: Explicit tests in `Tests/Editor/SeamExperiments.cs` → `BenchmarkResults/seams/r2_*.csv`. One primitive: re-solve a
full-height X/Z region with every assigned cell outside it fixed (border constraints, ADR-013 masks); on failure the
world is left unchanged.

**1. Four-colour waves** (6x6 chunks of 16x8x16, seeds 1-3, 20 attempts; chunks per wave 27):

| Tileset | Wave 1 | Wave 2 | Wave 3 | Wave 4 (all four faces fixed) |
|---|---|---|---|---|
| Colis | 27 | 27 | 27 | 18 (8 unsat) |
| Mercum | 27 | 27 | 27 | 17 (8 unsat) |
| Phobos | 27 | 25 | 24 | 14 (9 unsat) |
| Platum | 27 | 27 | 27 | 17 (5 unsat) |
| Regio | 27 | 27 | 27 | 17 (8 unsat) |

Waves 2-3 see fixed faces on one axis only (no corners) and work (Phobos' few failures are budget, not seams).
Wave 4 fails ~1/3, far below R1's ~100 % for independent corners: its corner's two neighbours both touched the same
wave-1 chunk, so this is the "consistent diagonal" 2x2 case (4-6 % gaps per triple, Merrell Eq. 3.11), not the
independent one (62 %). Better than two waves, still not "never fails".

**2. Refill a block with a known completion** (valid 48x8x48 world, block b x 8 x b at random positions, 30 trials per
size and tileset, b = 4, 8, 12, 16, 24): **750/750 succeed on the first attempt**, all worlds valid. Not trivial:
29-42 % of the inner cells change for b ≥ 12 (the rest is mostly air that stays air). A border taken from one valid
world practically never traps the greedy solver.

**3. BorisTheBrave 4-layer blocks** (96x8x96 world, gap 1, offsets L1 (0,0), L2 (B/2,0), L3 (B/2,B/2), L4 (0,B/2);
initial background = a flat column found automatically (one self-compatible tile per layer, valid stack); block seed
from (seed, layer, block); seeds 1-3):
- With 10 attempts per block: **every block of every layer succeeds** on all tilesets and B = 8 / 16 / 24
  (≈ 1,900 / 500 / 240 blocks per tileset); worlds always valid; **0 % of columns keep the background** (every column is
  rewritten at least once; the 0.1-0.7 % flat columns are solver-made flat ground).
- With 1 attempt: only Phobos fails a few blocks (B = 16: 3/507; B = 24: 5/243); the previous layer's content stays,
  the world stays valid.
- Cost: ≈ 400-800 ms per 96x96 world, single thread (≈ 36 chunks of 16x16): ~3-4x one plain solve per chunk,
  matching the article's "4x". Blocks within a layer are independent → batchable on GPU/Burst like chunks.

**Conclusions for the decision**
- The layered scheme meets all four requirements in these tests: order-independent (a block depends only on its
  ancestors and its seed), the world is valid at every step, no filler was left, and no failure with 10 attempts.
  "Never fails" is empirical, not proven: a failing block keeps the previous layer's (real) content; only a layer-1
  failure could leave background, and that never happened.
- Price: ~4x the work of one pass, and the generation horizon must cover the dependency footprint (about 1.5 blocks
  beyond the view radius) so no visible content changes.
- Checkerboard variants (2 or 4 colours) cannot meet "never fails" with these tilesets.
- Next (R3, after the user's go-ahead): layered blocks as a border strategy in ChunkWorldGenerator on top of the
  batched GPU/Burst solvers (per-cell constraint masks already supported), benchmarked against the current numbers;
  then the ADR superseding ADR-013.

## R3 — Multi-pass blocks in the chunk pipeline (2026-12-18, laptop, Editor/Mono)
Code: `Solvers/Chunks/MultiPassBlocks.cs` (`MultiPassBlockWorld`, `SeamStrategy`), `ChunkWorldGenerator.GenerateGridMultiPass`,
background `SeamAnalysis.FlatColumn`. Tests: `Tests/Editor/MultiPassBlockTests.cs`; benchmark = Explicit `R3Benchmark`
→ `BenchmarkResults/R3Layered_aot_20261218_211755`, run before the rename (chunk suite with a `strategy` axis; `chunk_summary.py --by-method`).

How it works: blocks = one chunk minus a 1-cell gap (16x8x16 chunks → 15x8x15 blocks), 4 passes (each full height) offset by half a chunk;
a block is solved with the state after the previous pass fixed around it, seed from (run seed, pass, block). Results are
memoised and never change. Each chunk has a dependency footprint (its last-pass blocks, then for each earlier pass the blocks
under the region grown by the rings above); requests queue the footprint, and the earliest pass with queued blocks runs
first, so a block's dependencies are always finished. Same blocks per pass go to any `IChunkBatchSolver` in one batch.
Verified: same chunk tiles whatever the request order and batch size (test), Burst == Seq CPU-Bitmask-AC3 and GPU batched
== Seq GPU-Wavefront-AC3-Shared worlds (tests).

**Setup:** 5 tilesets, chunks 16x8x16, worlds 4x4 / 8x8 / 16x16 chunks, seeds 1-3 + 1 warm-up, 10 attempts per chunk or
block, both strategies; Seq:CPU-Bitmask-AC3 only at 4x4.

**Reliability:** 105 measured multi-pass worlds, 77,040 blocks (warm-ups included): **0 failed blocks, 0 failed chunks,
0 background columns, all seams valid**. NeighbourEdges in the same run: 117 / 476 / 1,915 failed chunks per method at
4x4 / 8x8 / 16x16 (every second-wave chunk, as before).

**Work:** blocks per world 148 / 404 / 1,300 → cells solved per delivered cell (redo factor) 8.1 / 5.5 / 4.5. The excess
over the unbounded-world value (4 passes × 225/256 = 3.5) is the footprint margin around a finite grid (~1.5 chunks per side).

**Throughput** (median over tilesets of per-tileset medians, chunks/s):

| Method | Strategy | Whole world 4x4 | 8x8 | 16x16 | Wave 1 (multi-pass: pass-1 blocks/s) 16x16 |
|---|---|---|---|---|---|
| CPU-Chunks-Bitmask-AC3-Burst | MultiPassBlocks | 232 | 344 | 411 | 2,769 |
| CPU-Chunks-Bitmask-AC3-Burst | NeighbourEdges | (1,414) | (3,222) | (2,687) | 2,328 |
| GPU-Chunks-…-Shared (T256) | MultiPassBlocks | 218 | 627 | 748 | 5,923 |
| GPU-Chunks-…-Shared (T256) | NeighbourEdges | (445) | (3,531) | (5,676) | 5,893 |
| Seq:CPU-Bitmask-AC3 | MultiPassBlocks | 30 | – | – | 315 |

NeighbourEdges whole-world numbers are in brackets: half its chunks fail at once, so they are not comparable.
- Blocks/s ≈ free chunks/s of the same solver (blocks are slightly smaller): the solvers are unchanged, only the work grows.
- GPU batched ≈ 1.8x Burst on multi-pass worlds at 8x8-16x16 (more blocks per batch than chunks per wave).
- Unbounded-world estimate (solver only, 3.5 blocks per chunk): GPU ≈ 1,700, Burst ≈ 790 chunks/s.
- Host side (problem building, harvest, chunk assembly; Editor/Mono): 75 ms (GPU) / 124 ms (Burst) per 16x16 world,
  ~20 % of the total, after resolving each ring column once (was ~180 ms). It grows faster than the chunk count:
  probably GC from per-block arrays. Profile in the player before optimising further.

**Not done yet:** live streaming with multi-pass blocks (the session still uses ADR-013); generation horizon = view radius
+ footprint (~1.5 chunks); player-build numbers.
