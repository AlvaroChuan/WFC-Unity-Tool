# 001 — Benchmark methodology: comparable CPU and GPU WFC variants

- **Status:** Draft
- **Date:** 2026-12-07
- **ADRs:** ADR-001, ADR-002, ADR-003, ADR-004, ADR-005 (superseded), ADR-006, ADR-007, ADR-008

## Goal
Make every WFC variant (6 CPU, 4 GPU) measurable under one protocol, so that differences in results can be attributed to the
algorithm (propagation scheme, domain representation, parallel decomposition) and not to incidental implementation or
measurement choices. This is the basis for the PhD evaluation; Phase B (GPU optimisation) starts only once this is in place.

## Scope
- In: shared tileset preprocessing, a common solver interface, a validator, a shared RNG, correctness fixes, fair CPU
  baselines, a benchmark harness that writes raw per-run data.
- Out: new GPU algorithms (Phase B), changes to the published package under `Packages/com.hollowblink…`, rendering/visual quality.

## Definitions
- **Variant**: one solver implementation (e.g. `CPU-AC3-Bitmask`, `GPU-Wavefront-AC3`).
- **Configuration**: (tileset, grid dimensions X×Y×Z, variant).
- **Run**: one call of `Solve(config, seed)` until a valid map, a failure, or the budget is reached.
- **Attempt**: one pass of the solver from an initial state; a run contains ≥1 attempts (restarts) or local retries.
- **Valid map**: every cell has exactly one tile, every face-adjacent pair is allowed by the adjacency tables, and the
  boundary conditions hold (floor layer = solid tile, ceiling layer = empty tile).

## What is held constant vs. what varies
| Held constant across all variants | Varies (the object of study) |
|---|---|
| Tileset preprocessing (rotations, adjacency tables) — one shared implementation | Domain representation (list vs bitmask) |
| Cell-selection heuristic: min remaining-option count, uniform random tie-break (ADR-004) | Propagation (single sweep, AC-3, AC-4, wavefront) |
| Tile choice: weighted by tile probability; weight 0 = last resort, chosen only if no positive-weight option remains (ADR-006) | Parallel decomposition (sequential, patch/block, wavefront) |
| RNG: one counter-based generator, identical on CPU and GPU | Contradiction recovery strategy (ADR-003) |
| Boundary conditions (solid floor, empty ceiling) | |
| Validator and timing boundaries | |

Where a variant structurally cannot follow a constant (e.g. patch variants select the minimum **within their patch**,
not globally), the deviation is documented per variant in the results, not hidden.

## Solver interface
All variants are pure-data solvers, independent of GameObjects (ADR-001):

```
WfcProblem   { TileTables tables; int3 dims; boundary conditions }
WfcResult    { int[] tileIds; bool success; RunStats stats }
RunStats     { attempts, localRetries, contradictions, collapses, propagationSteps,
               tSetup, tSolve, tReadback, gpuDispatches, hostSyncs, peakManagedBytes, gpuBufferBytes }
IWfcSolver   { string Name; WfcResult Solve(WfcProblem p, uint seed, Budget b); void Dispose(); }
```

Scene instantiation (`MapPresenter`) consumes `tileIds` and is never inside a timed region.

## Metrics
**Validity gate.** A run counts as successful only if the validator reports 0 violations. Any variant that produces an
invalid map with `success = true` is a bug and invalidates the configuration's timing data.

**Primary**
1. **Time to valid map** `T = tSetup + tSolve + tReadback` (wall clock, includes all restarts/retries). Report
   median, IQR and a 95 % bootstrap CI of the median; distributions are long-tailed because of restarts, so no means.
2. **Success rate** within the budget (wall-clock cap and max attempts, fixed per experiment).

**Secondary**
3. **First-attempt success rate**: share of runs whose first attempt succeeds with no restart or retry. Separates the
   quality of propagation from the recovery strategy (ADR-003).
4. **Attempts / local retries / contradictions** per run.
5. **Scaling**: T vs. number of cells; fitted empirical exponent per variant, and the CPU/GPU crossover point.
6. **Work counters**: collapses, propagation steps (cell re-evaluations), GPU dispatches, host↔GPU syncs. These explain
   timing differences without relying on wall clock alone.
7. **Output distribution**: observed tile frequencies vs. normalised tile weights (Jensen–Shannon divergence), and
   between variants. Constraints prevent an exact match; the point is to detect variants that bias the output.
8. **Memory**: peak managed allocation (CPU) and total GPU buffer bytes.

**Statistics are out of scope for the harness.** It produces raw per-run tables (one row per run, plus per-experiment
environment and configuration metadata); the user runs the statistical tests offline. The harness may emit a
convenience summary (median/IQR per configuration) but never replaces the raw data.

## Benchmark configuration (user-editable)
Everything that defines an experiment lives in editable assets, not in code:
- `BenchmarkSuite` (ScriptableObject): list of tilesets, list of variants (each enable/disable), grid sizes, seed
  count / seed list, warm-up runs, budget (wall-clock cap, max attempts), output folder.
- Variants are registered by name through a solver registry, so adding a new variant = one class + one entry; the suite only references names.
- Environment description: auto-captured (CPU, GPU, driver, OS, Unity version, graphics API, scripting backend,
  commit hash) plus free-text user fields (machine label, power plan, notes), all written next to the results.
Values in "Experimental grid" below are defaults for the first suite, to be reviewed before the real runs.

## Timing protocol
- Phases timed separately: `tPrep` (tileset preprocessing, shared, reported once and excluded from T), `tSetup`
  (allocation, upload, initial propagation), `tSolve`, `tReadback` (final result to host), `tPresent` (excluded).
- GPU timings are wall clock with completion forced by the final blocking readback; no frame-paced callbacks
  (`AsyncGPUReadback` continuation) inside a timed region. Per-kernel analysis uses an external profiler
  (PIX / Nsight / RenderDoc) and is reported separately, never mixed into T.
- Warm-up: the first 3 runs of each configuration are discarded (JIT, shader compilation, driver warm-up).
- Each configuration: ≥ 30 seeds; the seed list is fixed and stored with the results. The same seeds are used for every variant.
- Raw per-run rows go to CSV; aggregation happens offline (script kept in the repository), never in Unity.

## Environment (ADR-002)
- Official numbers: standalone **Release** build, IL2CPP scripting backend, fixed graphics API (D3D11 or D3D12,
  recorded), V-Sync off, no other GPU workload. Development and debugging happen in the Editor.
- Recorded per experiment: CPU model, GPU model, driver version, OS build, Unity version (currently 6000.7.0f1),
  graphics API, scripting backend, power plan, git commit hash.

## Experimental grid (initial proposal, to be fixed before Phase A ends)
- Tilesets: at least 2 with different constraint tightness (e.g. Colis, Mercum); report tile count after rotations.
- Grid sweep: X = Z ∈ {16, 32, 64, 128, 256}, Y = 8; plus a height sweep Y ∈ {4, 8, 16, 32} at X = Z = 64.
- Budget: 120 s wall clock or 1000 attempts per run, whichever comes first.

## Threats to validity (to be addressed in the thesis)
- Implementation quality bias: mitigated by shared preprocessing and heuristic, and by fair CPU baselines (ADR-001).
- The patch variants solve a slightly different problem (local selection, layered order); results are reported with that caveat.
- Platform dependence: a single machine first; a second GPU vendor if possible.
- Tileset dependence: at least two tilesets, and the result tables are per tileset.

## Implementation plan
0. This document + ADR-001…004; tag `baseline-naive` on commit 9accea6.
1. Shared tileset preprocessing (`TileTables`: rotations, adjacency lists, 6×(≤64) bitmask table) — new `Assets/WFC/Core/`. — Done
2. `IWfcSolver` + `MapPresenter`; port each variant behind the interface (behaviour unchanged at this step). — Done
3. `WfcValidator` (adjacency + boundary checks) + EditMode tests. — Done (pulled into step 2 to verify the ports)
4. Shared counter-based RNG (PCG hash keyed by seed, step, cell), C# and HLSL, with a cross-check test. — Done
5. Correctness fixes, one variant at a time, each verified by the validator. — Done
6. Fair CPU baselines: O(1)/O(log N) min-entropy selection, flat arrays, no GameObjects in the loop. — Done
   (`EntropyBuckets`: O(T) min, O(|Δentropy|) update; flat list domains and marked support sets, ADR-007; CPU-List
   sweep filters the current domain, ADR-008).
7. Benchmark harness: `BenchmarkSuite` asset + solver registry + runner scene + raw CSV writer + environment capture. — Done
   (`Assets/WFC/Benchmark`, offline `Tools/benchmark/aggregate.py`; see reference/benchmark-runbook.md). Memory metric:
   managed heap delta around each solve (after a forced GC), not a true peak.

## Open questions
- Should Burst/Jobs CPU baselines be added later as a "best-effort CPU" reference? (Out of scope for Phase A.)
- Entropy: keep the option count, or also evaluate Shannon entropy with weights as a separate experiment?
