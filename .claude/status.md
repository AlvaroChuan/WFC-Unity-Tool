# Status

_Last updated: 2026-12-18_

## Current goal
Design 002 (batched chunks, open world) with design 003 seams: multi-pass blocks (ADR-015, accepted 2026-12-18; supersedes
ADR-013). R3/R4 done ahead of time; live streaming still on ADR-013. Phase A of design 001 continues in parallel.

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

- Design 002 steps 1-6 (2026-12-18; commits 3178bd2, 06dbbe0, 6926fb9, 1928dbe, 6d726b4): design 002, ADR-013, ADR-014;
  border constraints in Core (+ Unsatisfiable status), constraint support in CPU sweep/AC-3 and GPU wavefront(-Shared);
  Solvers/Chunks (spec, scheduler, sequential adapter, world generator); GPU-Chunks-Wavefront-AC3-Shared (batched kernel,
  identical maps to -Shared per chunk); CPU-Chunks-Bitmask-AC3-Burst (identical maps to CPU-Bitmask-AC3); chunk
  benchmarks (ahead of time + live streaming), Lab "Chunk world". Burst + Collections added. 241/241 tests pass.

- Design 002 step 7 (2026-12-18, Editor, laptop; reference/batched-chunks.md): ahead of time (`ChunkSuite_aot_20261218_150106`):
  wave-1 chunks/s at 128 chunks: Burst 2,631, GPU batched 2,949 (512: 3,011); sustained GPU ≈ 2x Burst (clock ramp-up
  dominates cold batches). Live streaming A (2 chunks/s) and B (16 chunks/s): batched methods ≤ 0.2 ms main thread per
  frame vs 12-21 ms sequential; Burst lowest latency; GPU backlog ~21 chunks from readback latency. 243/243 tests pass.

- Design 003 R1 (2026-12-18; reference/seam-strategies.md): Core/SeamAnalysis.cs + Explicit SeamTilesetDiagnosis.
  Corners explain all ADR-013 failures (predicted 99.97 %); edges (1x2) never fail; tilesets are neither
  corner-complete (62 % of pairs) nor sub-complete (4-6 % of 2x2 triples); 37-39 missing tiles each (mixed-height
  corners). So the scheme must keep Merrell's invariant (fixed borders known to have a completion). 246/246 tests pass.

- Design 003 R0 (2026-12-18): literature in reference/seam-strategies.md, key claims checked at the source (Merrell
  thesis Alg. 3.4 revert + Eq. 3.11 = R1's 2x2 check; BorisTheBrave 4 layers / 12 ancestors / 4x; marian42 2023 patches
  with real-content fallback; Nested WFC needs a fixed origin and ≤ 2 fixed sides). Synthesis: every scheme that never
  fails re-solves only inside a border known to have a completion and keeps old content on failure.

- Design 003 R2 (2026-12-18; reference/seam-strategies.md, Tests/Editor/SeamExperiments.cs): four-colour waves fail
  ~1/3 of wave-4 chunks; refilling a block inside a valid world 750/750 first attempt; BorisTheBrave 4-layer blocks
  over an auto-found flat background: every block succeeds with 10 attempts, 0 % background left, ~4x one pass.

- Design 003 R3 (2026-12-18; reference/seam-strategies.md R3, ADR-015 Accepted): Solvers/Chunks/MultiPassBlocks.cs
  (MultiPassBlockWorld: 4 passes of full-height chunk-minus-gap blocks over SeamAnalysis.FlatColumn, memoised, dependency footprint,
  earliest pass first, any IChunkBatchSolver), GenerateGridMultiPass, `strategy` axis in ChunkSuite / worlds.csv /
  chunk_summary.py, Lab "Seams" choice. Renamed from "layered blocks" (2026-12-18, user: layers read as height levels). R3Benchmark (`R3Layered_aot_20261218_211755`): 0 failed of 77,040 blocks,
  all seams valid, 0 background; redo 4.5 at 16x16; GPU ≈ 750 / Burst ≈ 410 whole-world chunks/s at 16x16.
  264/264 tests pass.

- WFC Lab reorganised (2026-12-18): shared Problem section + tabs Single map / Chunk world / Benchmark. Chunk world
  compares methods x seam strategies like single maps (progress + cancel, worlds side by side, results table);
  Benchmark runs either suite type and views summary / chunk_summary / streaming_summary.csv (Latest button, capped
  tables). Fixed: summary lost after every domain reload ([NonSerialized] caches). Verified by capturing the window
  (internal GrabPixels via `script eval --internals`) on all tabs with real runs. 264/264 tests pass. Not committed.

## In progress
- Nothing.

## Next
0. Port ChunkStreamingSession to
   MultiPassBlockWorld (Request nearest-first, one Update per frame, generation horizon = view radius + ~1.5 chunks) and
   measure main-thread cost. Host overhead ~20 % in Editor (grows faster than chunk count, likely GC): profile in the player.
1. GPU streaming latency (reference doc, improvement targets): double-buffered batches, one readback, Burst packing.
2. Official chunk numbers from the player build (ChunkStreaming scene / an aot runner in the player: not built yet).
3. Option 2 (parallel collapses) as its own family (ADR-012), after the seam decision.
4. Investigate GPU-Patch scaling (all 3 patch variants fail at 32x8x32; layer retry). Decide native vs bug (ADR-003).
5. Real DesignProposalSuite run from the player; Phase A wrap-up (fix grid in design 001), then Phase B.

## Blockers / notes
- agy delegation: plugin tier `pro` maps to a model not on the plan (exit 14); use `--model "Gemini Neon (High)"` until fixed.
- User does not want devlogs for this project: don't ask.
- Two machines, switched often: work desktop (RTX 3080) and laptop (RTX 4080 Laptop, i7-13700HX). Numbers from different
  machines are not comparable; final experiments will all run on one PC. Always note the machine next to a number.
- Run tests with the Editor open, via the Pipeline CLI (`unity` on PATH, Editor server on port 7800):
  `unity command --project-path . test run --mode editor --filter-type assembly --filter WFC.Core.Tests --async-tests true`,
  then poll `unity command --project-path . test status --id <id> --detail failures`. Full suite ≈ 48 s.
  Recompile after C# edits: `unity command --project-path . script recompile` + poll `script recompile_status`.
- Known remaining edge case (not fixed): CPU AC3/sweep solvers with SizeY == 2 and incompatible floor/ceiling report
  Success (forced cells are never revised against each other). Patch GPU driver checks this host-side.
