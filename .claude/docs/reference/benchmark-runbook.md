# Benchmark runbook

How to configure, run and aggregate a WFC benchmark (design 001 step 7, ADR-002).

## 1. Configure a suite
- Suites are `BenchmarkSuite` assets (Create > WFC > Benchmark Suite). Shipped: `Assets/WFC/Benchmark/Suites/QuickSuite`
  (smoke test, ~240 runs) and `DesignProposalSuite` (design 001 grid, 30 seeds; reviewed 2026-12-16, early stop
  ADR-009 bounds the O(N²) sweep variants).
- Fields: tilesets (+ floor/ceiling tile names, default SOLID/EMPTY), grid sizes, variants (names from
  `SolverRegistry`; "Sync variants" adds new ones), GPU shaders ("Assign default shaders"), seeds (count + first, or an
  explicit list), warm-up runs, budget per run, output folder, free-text environment fields.
- The inspector shows the run count and configuration errors.

## 2. Run
- **See it (Editor): Window > WFC > Lab.** Choose tileset, size, seed, runs per variant and variants; "Generate" solves
  each variant on the same seeds (optional untimed warm-up), validates, and lays the maps out side by side in the Scene
  view with name + median ms labels (maps are never saved with the scene; "Max cells shown" caps instantiation). The
  table shows status, successes, median/min/max ms and the first seed's stats; "Frame" focuses a map. The suite section
  runs a suite in the Editor and shows its summary.csv (or any results folder).
- **Build the player:** select a suite asset, then Window > WFC > Build Benchmark Player (IL2CPP Release). It assigns the
  suite to the runner scene, builds `Builds/BenchmarkRunner/WfcBenchmark.exe` (Win64, IL2CPP, Release, runner scene
  only) and restores the project's scripting backend. Batch: `-executeMethod
  WFC.Benchmark.Editor.BenchmarkPlayerBuild.BuildFromCommandLine -suite <name>`.
- **Development numbers (Editor):** suite inspector > "Run in Editor". Cancelable progress bar; output under
  `<project>/BenchmarkResults/<suite>_<timestamp>/`. Not for the thesis (Mono, Editor overhead).
- **Official numbers (ADR-002):** build `Assets/WFC/Benchmark/BenchmarkRunner.unity` as the only scene, Windows
  standalone, **IL2CPP**, non-development (Release), graphics API fixed (D3D11 or D3D12). Set the runner's suite in the
  scene first. Run the exe with nothing else using the GPU; it runs the suite, writes results next to the exe
  (`<exe folder>/BenchmarkResults/...`) and quits. Esc cancels (partial results are kept, `completed: false`).
  The build hook bakes the git commit (and dirty flag) into the player.

## 2b. Chunk worlds (design 002)
- Suite: `Assets/WFC/Benchmark/Suites/ChunkSuite.asset` (Window > WFC > Create Default Chunk Suite recreates it).
- Ahead of time: suite inspector > "Run ahead of time in Editor" → `BenchmarkResults/<suite>_aot_<time>/` with
  `worlds.csv` (one row per world), `batches.csv` (batch 1 = free chunks), `environment.json`. Summarise with
  `python Tools/benchmark/chunk_summary.py <folder> --by-method`.
- Live streaming: suite inspector > "Run live streaming" (opens `ChunkStreaming.unity`, enters Play Mode) →
  `<suite>_stream_<time>/frames.csv`, `streaming_summary.csv`. Settings: viewer speed, view radius, max batch, seconds.
- Seam strategies (design 003): `seamStrategies` in the suite (NeighbourEdges = ADR-013, MultiPassBlocks = ADR-015 (runs before the rename call it LayeredBlocks)); every
  world runs once per strategy; `worlds.csv` has `strategy`, `blocks`, `blocks_failed`, `background_columns`, `redo_factor`;
  `batches.csv` has `pass`. Compare strategies on whole-world chunks/s. R3 benchmark: Explicit test `MultiPassBlockTests.R3Benchmark`.
- The Lab's "Chunk world" section generates and shows one world (chunk size = the Lab's size; "Seams" picks the strategy).
- No player runner for chunk suites yet: official chunk numbers still need one (status.md).

## 3. Output (one folder per experiment)
| File | Content |
|---|---|
| `runs.csv` | one row per solver call: config, seed, warm-up flag, status, validity counts, attempts/retries/contradictions, work counters, setup/solve/readback/total ms, GPU dispatches/syncs/buffer bytes, managed heap delta |
| `tile_counts.csv` | tile histogram per run (output-distribution metric) |
| `tiles.csv` | tile index, name, weight, floor/ceiling flags, preprocessing ms per tileset |
| `environment.json` | machine, GPU/driver/API, OS, Unity, scripting backend, V-Sync, commit, suite snapshot (seeds, sizes, budget), free-text fields |
| `summary.csv` | convenience only: success / first-attempt rates, median and quartiles of total_ms |

`runs.csv`, `summary.csv` and `aggregate.py` output carry a `family` column (ADR-012) next to `variant`; the Lab groups the
variant toggles by family (click a family header to toggle all of it).

Rules: warm-up rows have `warmup = 1` and must be dropped; `success = 1` means solver Success **and** validator OK;
`Unsupported` rows have no seed. `Skipped` rows (ADR-009 early stop: `stopAfterBudgetHits` consecutive
`BudgetExhausted` runs, default 3, 0 = off) were not executed and count as unsuccessful. `prep_ms` is shared
preprocessing and is not part of `total_ms`.

## 4. Aggregate (offline)
`python Tools/benchmark/aggregate.py BenchmarkResults/<experiment> [...] -o aggregate.csv`
→ per configuration: run and skipped counts, success and first-attempt rates, median / IQR / 95 % bootstrap CI of total_ms, median
attempts / retries / contradictions, Jensen–Shannon divergence of tile frequencies vs weights. Standard library only.
