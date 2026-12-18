# Status

_Last updated: 2026-12-18_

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
- Early stop (ADR-009): `stopAfterBudgetHits` (default 3, 0 = off); k consecutive BudgetExhausted runs
  skip the rest of a configuration, written as `Skipped` (unsuccessful, own column in summary.csv / aggregate.py).
  Set to 3 in both suites. Cuts DesignProposalSuite from ≈ 24 h to ≈ 4–5 h (estimate). 138/138 tests pass.
- WFC Lab window + one-click player build (runbook section 2). Lab verified from CLI: Mercum 16x8x16,
  3 seeds, CPU-Bitmask-AC3 / CPU-List-AC4 / GPU-Wavefront-AC3 all valid, maps side by side, DontSave flags.
  `/BenchmarkResults/` added to .gitignore. DesignProposalSuite kept as is (256x8x256 and 30 seeds confirmed by user).
  Lab layout fixed for resizing (tables scroll horizontally on their own; variant columns adapt to width).
- Player build works: package guard `#if UNITY_EDITOR` (WaveFunction3DGPUChunks.cs:443, user-approved); IL2CPP Release
  build 7 min; QuickSuite ran fully in the exe (240 runs, D3D11, RTX 3080, early stop active, files OK) ->
  Builds/BenchmarkRunner/BenchmarkResults/QuickSuite_20261216_151143.
- Project upgraded to Unity 6.7 LTS (6000.7.0f1, f1bc7de); HotReload added (32d49ed).
  115/115 EditMode tests re-run on 6.7: all pass (47.8 s).

- Cleanup (2026-12-17; ADR-010): deleted the 10 legacy scene components + WfcGeneratorBase/GpuGeneratorBase
  and inspector; SampleScene (22 MB) replaced by empty Assets/Scenes/Lab.unity; 51 unreferenced art/template assets
  deleted (iterative GUID sweep; tile art kept); shaders moved to Solvers/Gpu/Shaders and renamed (PatchList,
  PatchBitmask, PatchAc3Bitmask, WavefrontAc3; .meta moved, GUIDs kept); Core flattened; WfcProblem.cs,
  SolverContract.cs, CpuDomains.cs, GpuStructs.cs split out; __pycache__ untracked. Tag baseline-naive recreated
  (was missing locally and on origin). 138/138 tests pass.

- Persistent wavefront (2026-12-17, ADR-011): GPU-Wavefront-AC3 now runs its whole loop in one 1024-thread group
  (1-3 dispatches/syncs per solve). Old vs new, Editor RTX 3080, 5 tilesets x 3 seeds, identical maps 30/30:
  16x8x16 ~310 -> ~16 ms (19x); 32x8x32 ~1,230 -> ~68 ms (18x). Legacy (9accea6) wavefront measured at the same
  ~310 ms as the replaced version: the "Wavefront got slower" observation came from legacy CPU timings including
  GameObject creation. Multi-dispatch version removed (last in 73d969a).

- Wavefront profiling (2026-12-18, [reference](docs/reference/wavefront-profiling.md)): counters + timing kernels +
  Explicit test `WavefrontProfiling`. On the 4080 Laptop, CPU-Bitmask-AC3 beats the GPU at 16/32/64 (6 vs 17, 28 vs 63, 118 vs 503 ms).
  Cause: ~1.3 levels × ~9 cells per collapse (<1 % thread use); serial Support loops dominate; argmin grows with the square of the size (54 % at 64).
  Barriers are only 3-7 %. 139/139 tests pass. Committed 5cdcda1.
- GPU step 1, 4-bit Support lookup table (gsNibble in WavefrontAc3.compute): identical counts, GPU 32x8x32 63 -> 47 ms,
  64x8x64 502 -> 427 ms (laptop). 139/139 pass. Committed 5cdcda1.
- Rejected (reverted, documented): groupshared entropy for the argmin; each level split across the group.
- GPU-Wavefront-AC3-Shared (WavefrontAc3Shared.compute): all cell state in groupshared, ≤ 2048 cells, identical maps,
  16x8x16 11.2 -> 9.5 ms (CPU 5.4, laptop). 145/145 tests pass.
- ADR-012 Accepted (2026-12-18) and done: registry entries carry family + axes (platform, propagation, domain, execution,
  collapse, same-maps-as); runs.csv / summary.csv / aggregate.py have a `family` column; Lab toggles grouped by family.
  Restored GPU-Wavefront-AC3-MultiDispatch (73d969a; WavefrontAc3MultiDispatch.compute) and registered
  GPU-Wavefront-AC3-Shared; both in QuickSuite/DesignProposalSuite with shader slots. Local tags
  v-GPU-Wavefront-AC3-persistent (ab17b58), v-GPU-Wavefront-AC3-lut (5cdcda1), not pushed. 157/157 tests pass
  (incl. MultiDispatch == persistent maps on all tilesets).

## In progress
- Nothing.

## Next
000. Next: option 1 (batched chunks, family "GPU batched chunks"), then option 2 (parallel collapses), each kept as its
   own variant/family (ADR-012). New tags `v-<variant>-<step>` for micro-steps. Push the two tags when the user agrees.
   Note: DesignProposalSuite now includes MultiDispatch (slow at 256x8x256, early stop applies) and Shared (Unsupported > 2048 cells).
00. GPU single-solve track concluded (reference doc, steps 1-4). Only step 1 (lookup table) and step 4 (shared-state kernel,
   ~15 %) helped; the floor is ~10 synchronised phases per sequential collapse. Decision pending with the user:
   (a) throughput, batched chunks built on GpuWavefrontSharedSolver (recommended next), or (b) parallel collapses
   (algorithm change, ADR, maps differ). CPU Burst/SIMD ideas wait (user).
0. Open-world direction (user goal: fastest WFC, GPU, no main-thread stalls): next is a design doc for batched chunks
   (one persistent thread group per chunk, AsyncGPUReadback, chunk-border strategy, new metrics: main-thread ms/frame,
   p99 frame time, chunks/s) plus a Burst/Jobs CPU baseline to beat. Questions pending to the user: chunk size and tile
   count, CPU-side tile data needed (colliders/navmesh)?, target hardware, live vs ahead-of-time generation.
1. Investigate GPU-Patch scaling: all 3 patch variants fail at 32x8x32 (layer 1 exhausts 1000 local retries; Editor too).
   GPU-Patch-Bitmask Mercum seed 1: 16->6 retries, 20->19, 24->8, 28->265, 32->1000 (fail). Whole-layer retry => success
   probability falls ~exponentially with layer area. Decide: native behaviour (ADR-003, report as is) or bug /
   ADR-006 side effect (compare with tag baseline-naive). Blocks a meaningful DesignProposalSuite run for patch variants.
2. Real DesignProposalSuite run from the player; Phase A wrap-up (fix grid in design 001), then Phase B.

## Blockers / notes
- User does not want devlogs for this project: don't ask.
- Two machines, switched often: work desktop (RTX 3080) and laptop (RTX 4080 Laptop, i7-13700HX). Numbers from different
  machines are not comparable; final experiments will all run on one PC. Always note the machine next to a number.
- Run tests with the Editor open, via the Pipeline CLI (`unity` on PATH, Editor server on port 7800):
  `unity command --project-path . test run --mode editor --filter-type assembly --filter WFC.Core.Tests --async-tests true`,
  then poll `unity command --project-path . test status --id <id> --detail failures`. Full suite ≈ 48 s.
  Recompile after C# edits: `unity command --project-path . script recompile` + poll `script recompile_status`.
- Known remaining edge case (not fixed): CPU AC3/sweep solvers with SizeY == 2 and incompatible floor/ceiling report
  Success (forced cells are never revised against each other). Patch GPU driver checks this host-side.
