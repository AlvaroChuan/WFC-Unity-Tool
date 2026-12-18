# Map

All project code is under Assets/WFC, in four assemblies: WFC.Core ← WFC.Solvers ← WFC.Benchmark (+ .Editor), and WFC.Core.Tests.
The pre-refactor code is git tag `baseline-naive` (9accea6). In-Editor runs go through the WFC Lab (ADR-010).

## Assets/WFC/Core (asmdef WFC.Core — shared, pure data; design 001)
- Core/Direction.cs — Direction enum (Up=Z+,Down=Z-,Right=X+,Left=X-,Above=Y+,Below=Y-; values are table indices), Opposite/Offset
- Core/TileTables.cs — TileVariant (incl. rotated Sockets/Excluded); TileTables.Build(tileset, floor, ceiling): rotated variants (legacy order), Allowed/AllowedMask, Weights, ChooseWeighted(domain, uint r) mask/list/flat-array (ADR-006); FromAdjacency(...) synthetic tables for tests
- Core/WfcProblem.cs — WfcProblem: dims, cell index convention, Neighbour, ForcedTile (floor/ceiling), optional border constraint masks (InitialMask, IsConstrained, HasEmptyInitialDomain; ADR-013)
- Core/SolverContract.cs — IWfcSolver, SolveBudget, SolveStatus, RunStats (timings + counters), WfcResult
- Core/WfcRandom.cs — shared counter-based RNG (PCG hash): Hash, Key(seed, purpose), Mix(key, x), Range(r, n); mirrored by Solvers/Gpu/Shaders/WfcRandom.hlsl
- Core/Bits.cs — PopCount / TrailingZeroCount (branch-free, 64-bit)
- Core/WfcValidator.cs — validity gate: unassigned / adjacency / boundary violations → ValidationReport
- Core/SeamAnalysis.cs — design 003 R1 tileset seam diagnosis: CornerPairs/CornerCandidates, Suggest (missing tiles by socket pair, rotations folded), CornerColumn (vertical chain), DiagonalCompletionGaps (2x2), EdgePairs (1x2), FlatColumn (multi-pass blocks background)
- Core/MapPresenter.cs — tile ids → scene objects (outside timed region); Clear

## Assets/WFC/Solvers (asmdef WFC.Solvers — the 12 variants as pure-data IWfcSolver)
- Solvers/Cpu/CpuSolverBase.cs — attempt loop (full restart), budget, timing, selection via EntropyBuckets (ADR-004), TileDraw; SetEntropy/MarkCollapsed
- Solvers/Cpu/EntropyBuckets.cs — bucketed permutation array: O(T) min, O(|Δ|) update, uniform k-th pick
- Solvers/Cpu/CpuDomains.cs — BitmaskTables (direction tables, Support), ListDomains (flat int[N×T]), SupportMarks (stamped marks) (ADR-007)
- Solvers/Cpu/CpuSweepSolvers.cs — CPU-List, CPU-Bitmask (one full sweep per collapse, filter the current domain, ADR-008)
- Solvers/Cpu/CpuAc3Solvers.cs — CPU-List-AC3, CPU-Bitmask-AC3 (queue propagation)
- Solvers/Cpu/CpuAc4Solvers.cs — CPU-List-AC4, CPU-Bitmask-AC4 (support counts)
- Solvers/Chunks/ChunkWorld.cs — design 002: ChunkCoord, ChunkWorldSpec (chunk seeds, BuildProblem with border constraints, Assemble for world validation), ChunkScheduler.PickBatch (ADR-013)
- Solvers/Chunks/ChunkBatch.cs — IChunkBatchSolver (Begin/Poll), BatchStats, SequentialChunkSolver (any IWfcSolver), WorldResult, ChunkWorldGenerator.GenerateGrid (ADR-013) / GenerateGridMultiPass (ADR-015)
- Solvers/Chunks/MultiPassBlocks.cs — design 003 R3: SeamStrategy enum, MultiPassBlockWorld (4 passes of full-height blocks over a flat background; memoised, order-independent; Request/Update/IsReady/ChunkTiles on any IChunkBatchSolver), MultiPassStats
- Solvers/Gpu/GpuChunkBatchSolver.cs — GPU-Chunks-Wavefront-AC3-Shared (design 002): IChunkBatchSolver, one thread group per chunk; sync (GetData) or async (AsyncGPUReadback) Poll; ThreadsPerChunk 128/256/512/1024
- Solvers/Gpu/GpuSolverBase.cs — buffer bookkeeping, counted Dispatch/Sync, budget/timing
- Solvers/Gpu/GpuStructs.cs — blittable structs mirrored in HLSL; GpuBitmaskStructs (tile/cell struct building for bitmask kernels)
- Solvers/Gpu/GpuPatchSolvers.cs — GPU-Patch-List, GPU-Patch-Bitmask, GPU-Patch-AC3-Bitmask (layered 4x1x4 patches, layer retry)
- Solvers/Gpu/GpuWavefrontSolver.cs — GPU-Wavefront-AC3 host driver: one persistent dispatch per solve, re-dispatch on yield/contradiction (ADR-011); GpuWavefrontSharedSolver (GPU-Wavefront-AC3-Shared, groupshared-state kernel)
- Solvers/Gpu/GpuWavefrontMultiDispatchSolver.cs — GPU-Wavefront-AC3-MultiDispatch: original multi-dispatch driver restored from 73d969a (ADR-012), same maps as GPU-Wavefront-AC3
- Solvers/Gpu/Shaders/PatchList.compute, PatchBitmask.compute, PatchAc3Bitmask.compute — patch kernels (CSMain)
- Solvers/Gpu/Shaders/WavefrontAc3.compute — Kernel_Solve (whole loop in one 1024-thread group: argmin, collapse, AC-3 levels) + Kernel_TestSelect / Kernel_TestBarriers (test and profiling hooks); State[5..6] = levels, peak queue
- Solvers/Gpu/Shaders/WavefrontAc3MultiDispatch.compute — multi-dispatch kernels (InitializeGrid, MinEntropy/MinIndex, Collapse, Prepare/Propagate A/B) for GPU-Wavefront-AC3-MultiDispatch
- Solvers/Gpu/Shaders/WavefrontAc3Shared.compute — GPU-Wavefront-AC3-Shared: same kernel with all cell state in groupshared (≤ 2048 cells; masks + collapsed/dirty bitsets)
- Solvers/Gpu/Shaders/WavefrontAc3SharedBatched.compute — batched shared-state kernel: Kernel_Solve128/256/512/1024, per-chunk seed/state, in-kernel restarts; same maps as -Shared per chunk
- Solvers/Gpu/Shaders/WfcRandom.hlsl — HLSL mirror of WfcRandom, included by every kernel
- Solvers/Gpu/Shaders/WfcChoose.hlsl — ADR-006 tile choice, mirror of TileTables.ChooseWeighted; kernels define WFC_WEIGHT(t) before including

## Assets/WFC/Solvers/Burst (asmdef WFC.Solvers.Burst — Burst + Collections, ADR-014)
- Solvers/Burst/BurstChunkBatchSolver.cs — CPU-Chunks-Bitmask-AC3-Burst: IChunkBatchSolver; ChunkAc3Job (IJobParallelFor, one chunk per index) mirrors CPU-Bitmask-AC3 exactly (identical maps)

## Assets/WFC/Benchmark (asmdef WFC.Benchmark, runtime — design 001 step 7; runbook in docs/reference)
- Benchmark/BenchmarkSuite.cs — ScriptableObject experiment definition (tilesets, sizes, variants, shaders, seeds, warm-ups, budget, early stop (ADR-009), output, notes)
- Benchmark/SolverRegistry.cs — variant name → factory, family + axes per entry (ADR-012), Families, FamilyOf, IndexOf; GpuShaders (shader slots per GPU variant)
- Benchmark/BenchmarkRun.cs — engine: Check(suite), Steps() one solve per MoveNext, RunToEnd(), Cancel(); early stop writes Skipped rows (ADR-009)
- Benchmark/ResultWriter.cs — runs.csv / tile_counts.csv / tiles.csv / environment.json / summary.csv; RunRecord
- Benchmark/EnvironmentInfo.cs — machine/build/commit capture (git in Editor, Resources/WfcBuildInfo in players)
- Benchmark/BenchmarkRunnerBehaviour.cs — runner scene component (auto-run, progress GUI, Esc cancel, quit)
- Benchmark/BenchmarkRunner.unity — scene to build as the standalone benchmark player
- Benchmark/ChunkSolverRegistry.cs — chunk-world methods (design 002): Seq baselines, Burst, GPU batched (T128/256/512/1024); family, NonBlocking
- Benchmark/ChunkSuite.cs — ScriptableObject chunk experiment: tilesets, chunk size, world sizes, methods, seam strategies, seeds, budget, streaming settings
- Benchmark/ChunkBenchmark.cs — ChunkAheadOfTimeRun (worlds.csv, batches.csv, environment.json; Steps/RunToEnd; one world per method x strategy); ChunkEnvironment
- Benchmark/ChunkStreaming.cs — ChunkStreamingSession (viewer, nearest-first batches, per-frame main-thread ms) + ChunkStreamingBehaviour (play mode; frames.csv, streaming_summary.csv)
- Benchmark/ChunkStreaming.unity — streaming scene (camera + ChunkStreamingBehaviour using Suites/ChunkSuite.asset)
- Benchmark/Suites/QuickSuite.asset, DesignProposalSuite.asset, ChunkSuite.asset — shipped suites
- Benchmark/Editor/BenchmarkSuiteEditor.cs — inspector: run count, checks, sync variants, default shaders, Editor run
- Benchmark/Editor/BuildInfoHook.cs — bakes git commit into player builds (temp Resources file, git-ignored)
- Benchmark/Editor/ChunkSuiteEditor.cs — chunk suite inspector (IsRunning, LastOutputDirectory for the Lab): sync methods, default shaders, run ahead of time (Editor), run streaming (Play Mode); Window > WFC > Create Default Chunk Suite
- Benchmark/Editor/WfcLabWindow.cs — Window > WFC > Lab: shared Problem (tileset, size, seed, budget) + tabs: Single map (variants by family, seeds, maps side by side, stats table), Chunk world (methods x seam strategies, worlds side by side, outcome/speed/multi-pass table), Benchmark (run single-map or chunk suite, results viewer for summary/chunk_summary/streaming_summary.csv); scene objects under "WFC Lab/Maps|Worlds", never saved
- Benchmark/Editor/BenchmarkPlayerBuild.cs — Window > WFC > Build Benchmark Player: runner scene only, Win64 IL2CPP Release -> Builds/BenchmarkRunner/WfcBenchmark.exe; restores backend; BuildFromCommandLine for -executeMethod

## Assets/WFC/Tests/Editor (asmdef WFC.Core.Tests, EditMode)
- TileTablesTests.cs — parity vs verbatim legacy preprocessing, symmetry, masks, no asset mutation, choice rule
- SolverTests.cs — CPU solvers valid/deterministic on all tilesets, restart path, list/mask choice agreement, list==bitmask twin maps; SelectionStructureTests; ValidatorTests; TestProblems helper
- WavefrontProfiling.cs — Explicit profiling test: GPU wavefront vs CPU-Bitmask-AC3 time split, plus the shared-state kernel where it fits -> BenchmarkResults/profiling/*.csv
- GpuSolverTests.cs — GPU solvers complete, deterministic, valid on all tilesets; patch layer-range test; WavefrontTests (incl. Shared and MultiDispatch == persistent maps)
- RandomTests.cs — RNG reference values, uniformity, bit-exact C# == HLSL cross-check (Shaders/RandomCheck.compute)
- CorrectnessTests.cs — step 5 regression tests on synthetic tables; GpuChoiceTests (Shaders/ChooseCheck.compute == ChooseWeighted)
- ChunkTests.cs — ChunkStreamingTests (session bookkeeping, seams); ChunkBenchmarkTests (aot harness files); BurstChunkBatchTests (== CPU-Bitmask-AC3 per chunk, worlds); GpuChunkBatchTests (batched == single Shared per chunk, all thread counts, sync/async, worlds); border constraints per variant, refusals, Unsatisfiable, scheduler waves, chunk seeds, world seams, twin worlds
- SeamAnalysisTests.cs — SeamAnalysis regression tests; Explicit SeamTilesetDiagnosis (design 003 R1) -> BenchmarkResults/seams/r1_*.csv
- MultiPassBlockTests.cs — design 003 R3: flat background, complete valid multi-pass worlds, request-order independence, Burst/GPU == sequential twins; Explicit R3Benchmark -> BenchmarkResults/R3MultiPass_aot_* (R3Layered_* before the rename)
- SeamExperiments.cs — Explicit design 003 R2 experiments (four-colour waves, block refill, BorisTheBrave layered blocks over a flat background) -> BenchmarkResults/seams/r2_*.csv
- BenchmarkTests.cs — harness end-to-end on a small suite (files, columns, warm-ups, Unsupported, early stop, cancel, checks); registry family grouping
- Shaders/RandomCheck.compute, Shaders/ChooseCheck.compute — test-only kernels

## Tools
- Tools/benchmark/aggregate.py — offline statistics from raw results (median/IQR/bootstrap CI, rates, skipped counts, tile JSD)
- Tools/benchmark/chunk_summary.py — chunk-suite worlds.csv → chunk_summary.csv (medians per tileset/world/method/strategy, whole-world and wave-1 chunks/s, multi-pass columns); --by-method tables

## Packages/com.hollowblink.procedural-wfc-3d-map-generator (published tool package; only change: #if UNITY_EDITOR guard in WaveFunction3DGPUChunks.cs, user-approved 2026-12-16, needed for player builds)
- Runtime/Tile3D.cs, Tileset.cs — tile/socket data model; Runtime/Essential Prefabs/SOLID, EMPTY (weight 0)
- Runtime/WaveFunction3DGPU*.cs + *.compute — shipped generator (separate from Assets/WFC)

## Other
- Assets/Resources/Tilesets/* — the 5 tilesets (Colis, Mercum, Phobos, Platum, Regio); loaded by name in tests and the Lab
- Assets/Resources/Tiles/* — tile prefabs; Assets/Resources/Art/* and Assets/Prefabs/Materials/* — only the art they reference
- Assets/Scenes/Lab.unity — empty scene (camera + light) for viewing Lab maps; only scene in build settings
- Assets/Settings/* — URP pipeline assets and volume profiles
- Releases/WFC Unity Tool 1.0.unitypackage — exported release of the tool package
