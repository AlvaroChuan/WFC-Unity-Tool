# Status

_Last updated: 2026-12-07_

## Current goal
Phase A of [design 001](docs/design/001-benchmark-methodology.md): make all CPU and GPU WFC variants comparable under one benchmark protocol (PhD evaluation). Phase B (GPU optimisation) comes after.

## Done
- Step 0: design 001, ADR-001…004, ADR-006 (supersedes ADR-005); tag `baseline-naive` → 9accea6 (local).
- Step 1 (commit 34b6be2): shared `TileTables`; parity with legacy preprocessing on all 5 tilesets.
- Step 2 (+ step 3 validator pulled forward): `IWfcSolver` interface, `WfcValidator`, `MapPresenter`; all 10 variants ported to
  pure-data solvers in `Assets/WFC/Solvers` with legacy semantics; legacy components are thin front-ends (`WfcGeneratorBase`).
  110/110 EditMode tests: every variant valid + deterministic on all 5 tilesets.
  Changes vs legacy (documented in class comments): seeded per-run RNG; O(N) min-entropy scan instead of copy+sort;
  GPU layer loop synchronous (no AsyncGPUReadback frame wait); wavefront seeds `seed` before first argmin; offset via SetInts;
  GPU-Patch-List refuses > 50 tiles; rotated tiles now instantiate the full original prefab.

## In progress
- Step 2 committed WITHOUT an in-Editor check: user still has to open SampleScene and run one CPU and one GPU component
  (risk points: AC3-Bitmask class rename, GPU `solidTile` → `floorTile` via FormerlySerializedAs). After that, delete Cell3D.cs/.prefab/CellMat.mat.

## Next
1. Step 4: shared counter-based RNG (PCG hash) in C# + HLSL with cross-check test; replace System.Random and shader LCGs.
2. Step 5: correctness fixes (list below), each verified by tests.
3. Step 6: fair CPU baselines; Step 7: benchmark harness (`BenchmarkSuite`).

## Blockers / notes
- Run tests: Unity 6000.0.60f1 batch mode `-runTests -testPlatform EditMode -assemblyNames WFC.Core.Tests` (Editor closed);
  revert ProjectSettings/ProjectVersion.txt afterwards (batch mode rewrites the revision hash). Full suite ≈ 40 s + startup.
- Known legacy bugs (step 5). Latent with current tilesets = no invalid maps, but they distort costs:
  - wavefront: no initial propagation from floor/ceiling → extra full restarts (14–18 attempts / 10 seeds at 12x5x12);
  - wavefront: IsEnqueued duplicate race; 18-bit index (CanSolve caps at 262,144 cells); 200-pass propagation cap;
  - patch drivers regenerate the ceiling layer (masked: tilesets only allow EMPTY above the top terrain layer);
  - GPU-Patch-List: unused option slots are 0 not -1; RestartCells writes options 0..49 regardless of tile count;
  - AC4: CollapseTo doesn't check the target is possible; tiles without neighbours in a direction not banned at init;
  - GPU tie-break noise `(i*1973+seed*9277)%64` not uniform; GPU weights `max(1,p)` vs ADR-006.
- Cell3D.cs / Cell3D.prefab / CellMat.mat are unused now; delete after user confirms the scene works.
