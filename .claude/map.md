# Map

## Assets/WFC/Core (asmdef WFC.Core — shared, pure data; design 001)
- Core/Direction.cs — Direction enum (Up=Z+,Down=Z-,Right=X+,Left=X-,Above=Y+,Below=Y-; values are table indices), Opposite/Offset
- Core/TileTables.cs — TileTables.Build(tileset, floor, ceiling): rotated variants (legacy order), Allowed/AllowedMask, Weights, ChooseWeighted(domain, uint r) mask/list/flat-array (ADR-006); FromAdjacency(...) synthetic tables for tests
- Core/Bits.cs — PopCount / TrailingZeroCount (branch-free, 64-bit)
- Core/WfcRandom.cs — shared counter-based RNG (PCG hash): Hash, Key(seed, purpose), Mix(key, x), Range(r, n); mirrored by GPU/Shaders/WfcRandom.hlsl
- Core/Solving/SolverTypes.cs — WfcProblem (dims, index convention, Neighbour, ForcedTile), SolveBudget, RunStats, WfcResult, SolveStatus, IWfcSolver
- Core/Validation/WfcValidator.cs — validity gate: unassigned / adjacency / boundary violations → ValidationReport
- Core/Presentation/MapPresenter.cs — tile ids → scene objects (outside timed region); Clear

## Assets/WFC/Solvers (asmdef WFC.Solvers — the 10 variants as pure-data IWfcSolver)
- Solvers/Cpu/CpuSolverBase.cs — attempt loop (full restart), budget, timing, WfcRandom draws (TileDraw), selection via EntropyBuckets (ADR-004); SetEntropy/MarkCollapsed
- Solvers/Cpu/EntropyBuckets.cs — bucketed permutation array: O(T) min, O(|Δ|) update, uniform k-th pick (step 6)
- Solvers/Cpu/CpuSweepSolvers.cs — CPU-List, CPU-Bitmask (one full sweep per collapse, both filter the current domain, ADR-008); BitmaskTables, ListDomains + SupportMarks (ADR-007)
- Solvers/Cpu/CpuAc3Solvers.cs — CPU-List-AC3, CPU-Bitmask-AC3 (queue propagation)
- Solvers/Cpu/CpuAc4Solvers.cs — CPU-List-AC4, CPU-Bitmask-AC4 (support counts)
- Solvers/Gpu/GpuSolverBase.cs — buffer bookkeeping, counted Dispatch/Sync, budget/timing
- Solvers/Gpu/GpuPatchSolvers.cs — GPU-Patch-List, GPU-Patch-Bitmask, GPU-Patch-AC3-Bitmask (layered 4x1x4 patches, layer retry); GpuBitmaskStructs
- Solvers/Gpu/GpuWavefrontSolver.cs — GPU-Wavefront-AC3 (initial propagation, two-pass argmin, generation-stamp queue propagation)
- Solvers/Gpu/WFCStructs.cs — blittable structs mirrored in HLSL

## Assets/WFC (Assembly-CSharp front-ends)
- WfcGeneratorBase.cs — MonoBehaviour base: build tables, Solve, validate, log, present; seed/budget fields
- GpuGeneratorBase.cs — adds ComputeShader field
- CPU/*.cs, GPU/*.cs — legacy component names kept for scene compatibility; each only picks its solver
- GPU/Shaders/*.compute — WFC_shader (patch list), WFC_shaderBitmask, WFC_shaderAC3Bitmask, WFC_shaderWaveFrontAC3
- GPU/Shaders/WfcRandom.hlsl — HLSL mirror of WfcRandom (WfcHash/WfcKey/WfcMix/WfcRange), included by every kernel
- GPU/Shaders/WfcChoose.hlsl — ADR-006 tile choice (WfcChooseWeightedMask/List), mirror of TileTables.ChooseWeighted; kernels define WFC_WEIGHT(t) before including
- Editor/WfcGeneratorBaseEditor.cs — inspector buttons + last-run summary for every front-end

## Assets/WFC/Benchmark (asmdef WFC.Benchmark, runtime — design 001 step 7; runbook in docs/reference)
- Benchmark/BenchmarkSuite.cs — ScriptableObject experiment definition (tilesets, sizes, variants, shaders, seeds, warm-ups, budget, early stop (ADR-009), output, notes)
- Benchmark/SolverRegistry.cs — variant name → factory (GpuShaders for GPU variants)
- Benchmark/BenchmarkRun.cs — engine: Check(suite), Steps() one solve per MoveNext, RunToEnd(), Cancel(); early stop writes Skipped rows (ADR-009)
- Benchmark/ResultWriter.cs — runs.csv / tile_counts.csv / tiles.csv / environment.json / summary.csv; RunRecord
- Benchmark/EnvironmentInfo.cs — machine/build/commit capture (git in Editor, Resources/WfcBuildInfo in players)
- Benchmark/BenchmarkRunnerBehaviour.cs — runner scene component (auto-run, progress GUI, Esc cancel, quit)
- Benchmark/BenchmarkRunner.unity — scene to build as the standalone benchmark player
- Benchmark/Suites/QuickSuite.asset, DesignProposalSuite.asset — shipped suites
- Benchmark/Editor/BenchmarkSuiteEditor.cs — inspector: run count, checks, sync variants, default shaders, Editor run
- Benchmark/Editor/BuildInfoHook.cs — bakes git commit into player builds (temp Resources file, git-ignored)
- Benchmark/Editor/WfcLabWindow.cs — Window > WFC > Lab: run chosen variants on one problem/seeds, maps side by side in the Scene view (not saved), stats table; run a suite and view its summary.csv
- Benchmark/Editor/BenchmarkPlayerBuild.cs — Window > WFC > Build Benchmark Player: runner scene only, Win64 IL2CPP Release -> Builds/BenchmarkRunner/WfcBenchmark.exe; restores backend; BuildFromCommandLine for -executeMethod

## Tools
- Tools/benchmark/aggregate.py — offline statistics from raw results (median/IQR/bootstrap CI, rates, skipped counts, tile JSD)

## Assets/WFC/Tests/Editor (asmdef WFC.Core.Tests, EditMode)
- TileTablesTests.cs — parity vs verbatim legacy preprocessing, symmetry, masks, no asset mutation, choice rule
- SolverTests.cs — CPU solvers valid/deterministic on all tilesets, restart path, list/mask choice agreement, list==bitmask twin maps (AC3, AC4); SelectionStructureTests; ValidatorTests; TestProblems helper
- GpuSolverTests.cs — GPU solvers complete, deterministic, valid on all tilesets (asserts); patch layer-range test; WavefrontTests (initial propagation, long chains, uniform argmin, >2^18 cells)
- RandomTests.cs + RandomCheck.compute — RNG reference values, uniformity, bit-exact C# == HLSL cross-check
- BenchmarkTests.cs — harness end-to-end on a small suite (files, columns, warm-ups, Unsupported, early stop, cancel, checks)
- CorrectnessTests.cs — step 5 regression tests on synthetic tables (SyntheticProblems helper): AC4 zero-support bans, forced-tile contradiction; GpuChoiceTests (WfcChoose.hlsl == ChooseWeighted)
- ChooseCheck.compute — test-only kernel evaluating WfcChoose.hlsl on host-chosen domains/draws

## Packages/com.hollowblink.procedural-wfc-3d-map-generator (published tool package; only change: #if UNITY_EDITOR guard in WaveFunction3DGPUChunks.cs, user-approved 2026-12-16, needed for player builds)
- Runtime/Tile3D.cs, Tileset.cs — tile/socket data model; Runtime/Essential Prefabs/SOLID, EMPTY (weight 0)
- Runtime/WaveFunction3DGPU*.cs + *.compute — shipped generator (separate from Assets/WFC)

## Other
- Assets/Resources/Tiles/*, Tilesets/* — tile prefabs and 5 tilesets (Colis, Mercum, Phobos, Platum, Regio)
- Assets/Scenes/SampleScene.unity — test scene (22 MB; contains old generated maps)
