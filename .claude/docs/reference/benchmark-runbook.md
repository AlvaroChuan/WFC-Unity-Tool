# Benchmark runbook

How to configure, run and aggregate a WFC benchmark (design 001 step 7, ADR-002).

## 1. Configure a suite
- Suites are `BenchmarkSuite` assets (Create > WFC > Benchmark Suite). Shipped: `Assets/WFC/Benchmark/Suites/QuickSuite`
  (smoke test, ~240 runs) and `DesignProposalSuite` (design 001 grid, 30 seeds; review before use: the sweep variants
  are O(N²) and will mostly hit the budget at large sizes).
- Fields: tilesets (+ floor/ceiling tile names, default SOLID/EMPTY), grid sizes, variants (names from
  `SolverRegistry`; "Sync variants" adds new ones), GPU shaders ("Assign default shaders"), seeds (count + first, or an
  explicit list), warm-up runs, budget per run, output folder, free-text environment fields.
- The inspector shows the run count and configuration errors.

## 2. Run
- **Development numbers (Editor):** suite inspector > "Run in Editor". Cancelable progress bar; output under
  `<project>/BenchmarkResults/<suite>_<timestamp>/`. Not for the thesis (Mono, Editor overhead).
- **Official numbers (ADR-002):** build `Assets/WFC/Benchmark/BenchmarkRunner.unity` as the only scene, Windows
  standalone, **IL2CPP**, non-development (Release), graphics API fixed (D3D11 or D3D12). Set the runner's suite in the
  scene first. Run the exe with nothing else using the GPU; it runs the suite, writes results next to the exe
  (`<exe folder>/BenchmarkResults/...`) and quits. Esc cancels (partial results are kept, `completed: false`).
  The build hook bakes the git commit (and dirty flag) into the player.

## 3. Output (one folder per experiment)
| File | Content |
|---|---|
| `runs.csv` | one row per solver call: config, seed, warm-up flag, status, validity counts, attempts/retries/contradictions, work counters, setup/solve/readback/total ms, GPU dispatches/syncs/buffer bytes, managed heap delta |
| `tile_counts.csv` | tile histogram per run (output-distribution metric) |
| `tiles.csv` | tile index, name, weight, floor/ceiling flags, preprocessing ms per tileset |
| `environment.json` | machine, GPU/driver/API, OS, Unity, scripting backend, V-Sync, commit, suite snapshot (seeds, sizes, budget), free-text fields |
| `summary.csv` | convenience only: success / first-attempt rates, median and quartiles of total_ms |

Rules: warm-up rows have `warmup = 1` and must be dropped; `success = 1` means solver Success **and** validator OK;
`Unsupported` rows have no seed. `prep_ms` is shared preprocessing and is not part of `total_ms`.

## 4. Aggregate (offline)
`python Tools/benchmark/aggregate.py BenchmarkResults/<experiment> [...] -o aggregate.csv`
→ per configuration: success and first-attempt rates, median / IQR / 95 % bootstrap CI of total_ms, median
attempts / retries / contradictions, Jensen–Shannon divergence of tile frequencies vs weights. Standard library only.
