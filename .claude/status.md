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
  - GPU wavefront: `selectionStep` (host counter) + cell; 24-bit tie-break noise (step 5).
  - `ChooseWeighted(domain, uint r)` uses `Range` (multiply-high); GPU mirror in WfcChoose.hlsl.
  115/115 EditMode tests pass, incl. bit-exact C# == HLSL cross-check on RTX 4080 / D3D11.
- In-Editor check passed (user, 2026-12-16): SampleScene CPU + GPU components work after the refactor.
  Legacy Cell3D.cs / Cell3D.prefab / CellMat.mat deleted (commit 734a5d8).
- Step 5 (correctness fixes, one commit each, regression tests in CorrectnessTests.cs / GpuSolverTests.cs):
  1. ff780c1 AC4: ban zero-support tiles at start; impossible collapse / emptied domain = contradiction.
  2. 5cc0acc GPU-Patch-List option slots -1 past TileCount (latent on D3D11). GPU ProducesValidMaps now asserts.
  3. 40acaa6 GPU tile choice = ADR-006 via shared WfcChoose.hlsl (was max(1,p), tile order 0,32,1,33..). Patch variants
     retry more on Phobos (117 -> 292 local retries, 12x5x12 x10 seeds): weight-0 tiles are last resort now.
  4. 63c99d4 Patch drivers generate only free layers (no ceiling regeneration; layer 0 when there is no floor).
  5. Wavefront: initial propagation from forced cells, two-pass argmin (uniform ties, no 262,144-cell cap),
     generation-stamp queues (no IsEnqueued race), no 200-pass cap (it produced invalid maps on long chains),
     early stop after contradiction. Real tilesets: attempts 11-17 -> 10 per 10 seeds (no restarts).
  127/127 tests pass.
- Step 6 (fair CPU baselines): EntropyBuckets selection (no O(N) scan), flat list domains + stamped support marks
  (ADR-007, Accepted), set-bit/shift loops and branch-free popcount for bitmasks. List and bitmask twins (sweep, AC3, AC4) still
  return identical maps (new test). Median solve ms, Mercum 32x8x32, Editor/Mono, 5 seeds, before -> after:
  List-AC3 962 -> 58, Bitmask-AC3 68 -> 18, List-AC4 96 -> 51, Bitmask-AC4 114 -> 42, Bitmask sweep 4270 -> 4014;
  16x6x16: CPU-List 10955 -> 536. ADR-008: CPU-List sweep filters the current domain (identical maps; 536 -> 533 ms).
  132/132 tests pass.
- Step 7 (benchmark harness): Assets/WFC/Benchmark (suite asset, registry, engine, writers, environment, runner
  scene, suite inspector with Editor run, build-info hook), Tools/benchmark/aggregate.py, runbook in
  docs/reference/benchmark-runbook.md. Verified: BenchmarkTests (5), runner scene in Play Mode (40 runs, cancel,
  files OK), aggregate.py on that output. 137/137 tests pass.
- Project upgraded to Unity 6.7 LTS (6000.7.0f1, f1bc7de); HotReload added (32d49ed).
  115/115 EditMode tests re-run on 6.7: all pass (47.8 s).

## In progress
- Nothing.

## Next
1. User: review DesignProposalSuite (grid, seeds, budget, which variants at which sizes) before real runs.
2. First IL2CPP Release player build of BenchmarkRunner.unity + QuickSuite run (not done yet; untested in a player).
3. Phase A wrap-up: fix the experimental grid in design 001, then Phase B (GPU optimisation).

## Blockers / notes
- Run tests with the Editor open, via the Pipeline CLI (`unity` on PATH, Editor server on port 7800):
  `unity command --project-path . test run --mode editor --filter-type assembly --filter WFC.Core.Tests --async-tests true`,
  then poll `unity command --project-path . test status --id <id> --detail failures`. Full suite ≈ 48 s.
  Recompile after C# edits: `unity command --project-path . script recompile` + poll `script recompile_status`.
- Known remaining edge case (not fixed): CPU AC3/sweep solvers with SizeY == 2 and incompatible floor/ceiling report
  Success (forced cells are never revised against each other). Patch GPU driver checks this host-side.
