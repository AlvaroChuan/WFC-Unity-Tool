# ADR-012: Keep every major version as a registered variant, grouped by family

- **Status:** Accepted (2026-12-18: rule, taxonomy and multi-dispatch restore confirmed by the user)
- **Date:** 2026-12-18
- **Related:** ../design/001-benchmark-methodology.md, ADR-010 (Lab is the runner), ADR-011 (persistent wavefront; its "multi-dispatch removed" part is superseded here), ../reference/wavefront-profiling.md

## Context
The user wants to compare and test every major version of the algorithm in the future (thesis: show how each approach
and each step changes performance). Until now some versions were replaced in place:
- GPU-Wavefront-AC3 multi-dispatch (last in 73d969a) was deleted by ADR-011;
- the 4-bit Support lookup table (5cdcda1) changed GPU-Wavefront-AC3 in place;
- GPU-Wavefront-AC3-Shared (a27fa9b) exists but is not in SolverRegistry, so the Lab and suites cannot run it.
The registry is a flat list of 10 names, with no grouping.

## Decision
1. **Rule:** a change in *execution model or algorithm* is a new variant that stays registered (e.g. multi-dispatch →
   persistent → shared-state → batched chunks → parallel collapses). A *micro-optimisation within the same model*
   (e.g. the lookup table) updates the variant in place, gets a git tag (`v-<variant>-<step>`) and a line in the
   reference doc, so it can still be rebuilt and measured.
2. **Taxonomy:** each registry entry carries a family and its axes, and the Lab and summary.csv group by family:

| Family | Approach | Variants (now → planned) |
|---|---|---|
| CPU sweep | full-grid re-sweep until stable | CPU-List, CPU-Bitmask |
| CPU AC-3 | queue of cells to revise | CPU-List-AC3, CPU-Bitmask-AC3 (→ Burst, Burst+SIMD later) |
| CPU AC-4 | support counters | CPU-List-AC4, CPU-Bitmask-AC4 |
| GPU patch | layered 4x1x4 patches, local retries | GPU-Patch-List, GPU-Patch-Bitmask, GPU-Patch-AC3-Bitmask |
| GPU wavefront | sequential collapses, parallel level-synchronous AC-3 | -MultiDispatch (restore from 73d969a), GPU-Wavefront-AC3 (persistent), -Shared |
| GPU batched chunks | many chunks, one thread group each | planned (option 1) |
| Parallel collapse | several non-interacting cells per step (maps differ) | planned (option 2), GPU and CPU |

   Axes per entry: platform (CPU/GPU), propagation (sweep / AC-3 / AC-4), domain (list / bitmask), execution model,
   collapse policy (sequential / parallel), "same maps as" (reference variant, if any).
3. Restore the multi-dispatch wavefront as `GPU-Wavefront-AC3-MultiDispatch` (shader + driver from 73d969a, its own
   shader slot), and register `GPU-Wavefront-AC3-Shared`.
4. Tags so far: `v-GPU-Wavefront-AC3-persistent` (ab17b58, before the lookup table), `v-GPU-Wavefront-AC3-lut` (5cdcda1).

## Alternatives considered
- Keep only the latest version of each family; old ones via git tags. Rejected: the user wants all of them runnable side by side in the Lab.
- Register every micro-step as a variant. Rejected: too many near-duplicates to maintain and test; tags are enough for those.

## Consequences
- More variants to keep compiling and tested: every registered variant must pass the validity tests (GpuSolverTests / SolverTests).
- Suites and the Lab need family grouping; summary.csv and aggregate.py get a family column.
- Benchmark time grows with the variant count; early stop (ADR-009) and per-family suite selection limit it.
