# 002 — Batched chunks (GPU throughput, open world)

- **Status:** Implemented (steps 1-7, 2026-12-18); seams decided by ADR-015 (multi-pass blocks, design 003): ahead of time done, live streaming still on ADR-013
- **Date:** 2026-12-18
- **ADRs:** ADR-012 (variants by family), ADR-013 (neighbour-edge borders, scheduling; superseded by ADR-015), ADR-015 (multi-pass block seams), ADR-014 (Burst/Jobs CPU rival)

## Goal
The single-solve GPU track ended at ~10 synchronised phases per sequential collapse (reference/wavefront-profiling.md):
one solve can't fill the GPU. This design measures the other use of the GPU: many chunks at once. An open world is cut
into 16x8x16 chunks whose seams must match. We compare GPU batched chunks with a Burst/Jobs CPU rival and with
one-chunk-at-a-time baselines, both ahead of time (throughput) and live (main-thread cost, frame time).

## Scope
- In: border constraints on a problem; a chunk world layout and scheduler; a GPU batched solver (one thread group per
  chunk); a Burst/Jobs batched CPU-Bitmask-AC3; a sequential adapter for any constraint-capable `IWfcSolver`; an
  ahead-of-time world benchmark and a live streaming benchmark; Lab world view.
- Out: seam repair after a failure (measured, not fixed: see ADR-013); chunk sizes other than the default in the
  official grid (the code takes any size); vertical chunking (chunks span the full height, floor and ceiling as now);
  tile data other than ids on the CPU (colliders, navmesh: the readback gives tile ids, the rest is the game's job).

## Design

### Border constraints (Core)
`WfcProblem` gains optional per-cell initial domain masks (`ulong`, ≤ 64 tiles). `InitialMask(c)` = constraint ∩ full
domain, and for a forced (floor/ceiling) cell, its tile if allowed (else 0 = unsatisfiable). `IsConstrained(c)` marks
cells whose initial domain is narrower than the full one: solvers seed propagation from them as from forced cells.
The validator also checks that each tile is inside its cell's constraint (counted as boundary violations).

Constraint-capable variants: CPU-List/-Bitmask (sweep), CPU-List/-Bitmask-AC3, GPU-Wavefront-AC3 and -Shared.
Others (AC-4, patch, MultiDispatch) refuse constrained problems in `CanSolve` (Unsupported, with the reason).

### Chunk world (Benchmark-independent, in WFC.Solvers/Chunks)
- Chunk coordinates (cx, cz) ∈ ℤ²; every chunk has the same size and spans the full height.
- Chunk seed = `Mix(Mix(Key(seed, Chunk), cx), cz)` (new RNG purpose), so a world does not depend on batching or order.
- Border constraint of a chunk: for each face cell whose neighbour chunk is finished, the cell's mask is narrowed to
  `AllowedMask(Opposite(d), u)` (u = the neighbour's tile across the face; Allowed is symmetric).
- Scheduler (ADR-013): a chunk may start only when no face neighbour is running. A batch is chosen greedily in priority
  order, skipping chunks adjacent to a running or already-picked chunk. Ahead of time this yields the two
  checkerboard waves; live, the priority is distance to the viewer.
- A chunk that exhausts its budget is a **seam failure**: its cells stay unassigned and it constrains nobody.
- World validation: assemble all chunks into one big problem and run `WfcValidator` on it (seams included).

### Solvers
- `IChunkBatchSolver`: `Begin(problems, seeds, budget)` (same tables and size for all), `Poll()` → done?, `Results`.
  Synchronous use = Begin + Poll until done. Live use = Begin, then Poll once per frame.
- `SequentialChunkSolver(IWfcSolver)`: solves the batch one chunk at a time inside Begin (baseline; stalls live).
- `GPU-Chunks-Wavefront-AC3-Shared` (family "GPU batched chunks"): `WavefrontAc3SharedBatched.compute`, the shared-state
  kernel with one thread group per chunk (`SV_GroupID` = chunk). Per-chunk seed, state and attempt counter; a
  contradiction restarts the chunk inside the kernel (the selection counter continues, as in the single solver, so maps
  are identical to GPU-Wavefront-AC3-Shared per chunk). Yields after `collapseLimit` collapses; finished chunks exit at
  once. Thread count per group is a kernel variant (256 by default; 128/512/1024 measured) since a chunk has 2048 cells.
  Live: `AsyncGPUReadback` of the state, re-dispatch while chunks are unfinished, never `GetData` on the main thread.
- `CPU-Chunks-Bitmask-AC3-Burst` (family "CPU AC-3", ADR-012/014): CPU-Bitmask-AC3 as a Burst `IJobParallelFor`, one chunk
  per index, NativeArray scratch per chunk. Same decisions as CPU-Bitmask-AC3 (EntropyBuckets, FIFO queue, RNG keys),
  hence identical maps per chunk (test). Live: schedule, poll `JobHandle.IsCompleted`, complete when done.

### Benchmarks
- **Ahead of time** (`ChunkWorldBenchmark`): tilesets × world sizes (4x4, 8x8, 16x16 chunks) × methods × seeds. Methods:
  the two batched solvers and sequential CPU-Bitmask-AC3 / GPU-Wavefront-AC3-Shared. Per run: world ms, chunks/s,
  batches, seam failures, world validity, dispatches. Files: `worlds.csv` (one row per world), `environment.json`.
- **Live streaming** (play mode scene `ChunkStreaming.unity`): a viewer moves along a straight line at v chunks/s;
  chunks within radius R must exist. Each frame: schedule a batch (≤ maxBatch), start it, poll running work. Per frame:
  frame ms, main-thread ms in our code, chunks finished, backlog. Summary: p50/p99/max frame ms, mean/max main-thread
  ms, chunks/s, final backlog. Files: `frames.csv`, `streaming_summary.csv`.
- Same rules as design 001: development numbers from the Editor, official ones from the player; note the machine.

## Implementation plan
1. Docs: this design, ADR-013, ADR-014.
2. Core constraints + chunk world + world validation + constraint support in CPU sweep/AC-3 and GPU wavefront drivers.
3. Sequential chunk solver + world generator; tests (seams valid, determinism, batching-independence).
4. GPU batched kernel + driver; test: identical to GPU-Wavefront-AC3-Shared per chunk.
5. Burst/Jobs solver; test: identical to CPU-Bitmask-AC3 per chunk.
6. Benchmarks (ahead of time + live streaming) and Lab world view.
7. Runs and findings in reference/batched-chunks.md.

## Open questions
- Resolved (2026-12-18): **Seam failures (reference/batched-chunks.md): ~100 % of second-wave chunks are unsatisfiable**
  because of corner cells between two perpendicular finished neighbours. Decided by ADR-015 (multi-pass blocks, design
  003 R3: 0 failures in 77,040 blocks); ADR-013 kept only as the NeighbourEdges comparison strategy. Original candidates: Candidates: (a) modify-in-blocks: a chunk also re-solves the touching border band
  of its finished neighbours (neighbours change after finishing); (b) overlap: chunks own a shared margin that the later
  chunk may rewrite; (c) seams first at a coarser level, then interiors; (d) independent chunks + seam re-solve
  (alternative rejected in ADR-013, worth re-opening).
- Best threads per chunk group (measured in step 7).
