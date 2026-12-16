# Status

_Last updated: 2026-12-16_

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
  - `ChooseWeighted(domain, uint r)` uses `Range` (multiply-high); GPU mirror in WfcChoose.hlsl.
  115/115 EditMode tests pass, incl. bit-exact C# == HLSL cross-check on RTX 4080 / D3D11.
- In-Editor check passed (user, 2026-12-16): SampleScene CPU + GPU components work after the refactor.
  Legacy Cell3D.cs / Cell3D.prefab / CellMat.mat deleted (commit 734a5d8).
- Project upgraded to Unity 6.7 LTS (6000.7.0f1, f1bc7de); HotReload added (32d49ed).
  115/115 EditMode tests re-run on 6.7: all pass (47.8 s).

## In progress
- Step 5, fixing in order (one commit each, tests in CorrectnessTests.cs):
  1. AC4 initial zero-support bans + CollapseTo/emptied-domain contradiction — DONE (ff780c1).
  2. GPU-Patch-List option slots (-1 past TileCount on host + RestartCells, `totalTiles` uniform) — DONE. Latent on
     D3D11 (OOB reads return 0; fake options only raise entropy): GPU results identical before/after.
     GpuSolverTests.ProducesValidMaps now asserts all 200 runs valid (was log-only). (5cc0acc)
  3. GPU tile choice = ADR-006 via shared WfcChoose.hlsl (was max(1,p) and tile order 0,32,1,33,...) — DONE.
     Bit-exact vs C# (GpuChoiceTests). Effect: patch variants retry more on Phobos (e.g. 117 -> 292 local retries,
     12x5x12 x10 seeds) since weight-0 tiles are last resort now; Patch-List and Patch-Bitmask now identical. (40acaa6)
  4. Patch drivers generate only free layers (no ceiling regeneration; layer 0 generated when there is no floor) —
     DONE. Real-tileset results unchanged (ceiling was regenerated as EMPTY anyway); one layer of dispatches less.

## Next
1. Step 5: correctness fixes (list below), each verified by tests.
2. Step 6: fair CPU baselines; Step 7: benchmark harness (`BenchmarkSuite`).

## Blockers / notes
- Run tests with the Editor open, via the Pipeline CLI (`unity` on PATH, Editor server on port 7800):
  `unity command --project-path . test run --mode editor --filter-type assembly --filter WFC.Core.Tests --async-tests true`,
  then poll `unity command --project-path . test status --id <id> --detail failures`. Full suite ≈ 48 s.
  Recompile after C# edits: `unity command --project-path . script recompile` + poll `script recompile_status`.
- Known legacy bugs (step 5). Latent with current tilesets = no invalid maps, but they distort costs:
  - wavefront: no initial propagation from floor/ceiling → extra full restarts;
  - wavefront: argmin packs entropy|6-bit noise|18-bit index → tie-break not uniform (low index wins on equal noise),
    caps at 262,144 cells. Fix idea: two-pass argmin (key = entropy|24-bit noise, then min index among equal keys);
  - wavefront: IsEnqueued duplicate race; 200-pass propagation cap;
