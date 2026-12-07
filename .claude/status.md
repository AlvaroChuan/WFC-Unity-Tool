# Status

_Last updated: 2026-12-07_

## Current goal
Phase A of [design 001](docs/design/001-benchmark-methodology.md): make all CPU and GPU WFC variants comparable under one benchmark protocol (PhD evaluation). Phase B (GPU optimisation) comes after.

## Done
- Step 0: design 001, ADR-001…004, ADR-006 (supersedes ADR-005); tag `baseline-naive` → 9accea6 (local).
- Step 1 (commit 34b6be2): shared `TileTables`; parity with legacy preprocessing on all 5 tilesets.
- Step 2 + validator (commit b66f255): `IWfcSolver`, `WfcValidator`, `MapPresenter`; 10 variants as pure-data solvers in
  `Assets/WFC/Solvers`; legacy components are thin front-ends (`WfcGeneratorBase`).
- Step 4 (commit cc7d859): shared counter-based RNG `WfcRandom` (C#) / `WfcRandom.hlsl` (PCG hash, ADR-004).
  System.Random and all shader LCGs / `%64` noise removed. Keys:
  - CPU: tie-break `Range(Mix(Key(seed,TieBreak), k), ties)`, tile `Mix(Mix(Key(seed,TileChoice), k), cell)`; k = selection number in the run.
  - GPU patch: `dispatchIndex` (every dispatch of the run) + patch iteration + cell; tie-break = min 32-bit noise in the patch.
  - GPU wavefront: `selectionStep` (host counter) + cell; noise still 6 bits (see notes).
  - `ChooseWeighted(domain, uint r)` uses `Range` (multiply-high), so the GPU can reproduce it exactly once weights follow ADR-006.
  115/115 EditMode tests pass, incl. bit-exact C# == HLSL cross-check on RTX 4080 / D3D11.

## In progress
- In-Editor check still pending (user): open SampleScene, run one CPU and one GPU component (risk points: AC3-Bitmask
  class rename, GPU `solidTile` → `floorTile` via FormerlySerializedAs). Then delete Cell3D.cs/.prefab/CellMat.mat.

## Next
1. Step 5: correctness fixes (list below), each verified by tests.
2. Step 6: fair CPU baselines; Step 7: benchmark harness (`BenchmarkSuite`).

## Blockers / notes
- Run tests: Unity 6000.0.60f1 batch mode `-runTests -testPlatform EditMode -assemblyNames WFC.Core.Tests` (Editor closed);
  revert ProjectSettings/ProjectVersion.txt afterwards (batch mode rewrites the revision hash). Full suite ≈ 46 s + startup.
- Known legacy bugs (step 5). Latent with current tilesets = no invalid maps, but they distort costs:
  - wavefront: no initial propagation from floor/ceiling → extra full restarts;
  - wavefront: argmin packs entropy|6-bit noise|18-bit index → tie-break not uniform (low index wins on equal noise),
    caps at 262,144 cells. Fix idea: two-pass argmin (key = entropy|24-bit noise, then min index among equal keys);
  - wavefront: IsEnqueued duplicate race; 200-pass propagation cap;
  - patch drivers regenerate the ceiling layer (masked: tilesets only allow EMPTY above the top terrain layer);
  - GPU-Patch-List: unused option slots are 0 not -1; RestartCells writes options 0..49 regardless of tile count;
  - AC4: CollapseTo doesn't check the target is possible; tiles without neighbours in a direction not banned at init;
  - GPU weights `max(1,p)` vs ADR-006 (CPU `ChooseWeighted` is the reference; GPU must match it exactly).
- Cell3D.cs / Cell3D.prefab / CellMat.mat are unused now; delete after user confirms the scene works.
