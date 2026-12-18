# Docs index

## Design
- [001 Benchmark methodology](design/001-benchmark-methodology.md) — Draft — protocol, metrics and plan to make CPU/GPU WFC variants comparable
- [002 Batched chunks](design/002-batched-chunks.md) — Implemented; seams by ADR-015 (ahead of time), live streaming port pending — open-world chunks with matching seams: GPU batched vs Burst/Jobs CPU, ahead of time and live
- [003 Seam strategies research](design/003-seam-strategies-research.md) — R0-R4 done (live streaming port pending) — requirements, candidate approaches, research plan (R0-R4) for always-matching chunk seams; multi-pass blocks chosen

## ADR
- [ADR-001 Data-only solvers](adr/ADR-001-data-only-solvers.md) — Accepted — refactor CPU variants in place; original kept as tag `baseline-naive`
- [ADR-002 Standalone build benchmarks](adr/ADR-002-standalone-build-benchmarks.md) — Accepted — official numbers from IL2CPP Release build
- [ADR-003 Native recovery, reported](adr/ADR-003-native-recovery-reported.md) — Accepted — each variant keeps its restart/retry strategy; recovery metrics reported separately
- [ADR-004 Unified selection heuristic](adr/ADR-004-unified-selection-heuristic.md) — Accepted — min option count, uniform tie-break, weighted tile, shared counter-based RNG
- [ADR-005 Zero probability = unplaceable](adr/ADR-005-zero-probability-unplaceable.md) — Superseded by ADR-006 — weight-0 tiles removed from the initial domain
- [ADR-006 Zero weight = last resort](adr/ADR-006-zero-weight-last-resort.md) — Accepted — weight-0 tiles stay in domains; chosen only when no positive-weight option remains
- [ADR-007 Fair list domains](adr/ADR-007-fair-list-domains.md) — Accepted — flat int[N×T] list domains + stamped support marks instead of List<int> + List.Contains
- [ADR-008 CPU-List sweep filters the current domain](adr/ADR-008-list-sweep-filters-current-domain.md) — Accepted — like CPU-Bitmask; identical results, only cost changes
- [ADR-009 Early stop after consecutive budget hits](adr/ADR-009-early-stop-on-budget-hits.md) — Accepted — k consecutive BudgetExhausted runs skip the rest of a configuration (written as Skipped)
- [ADR-010 Remove scene front-ends](adr/ADR-010-remove-scene-front-ends.md) — Accepted — the 10 legacy MonoBehaviours are deleted; the WFC Lab is the in-Editor runner
- [ADR-011 Persistent wavefront kernel](adr/ADR-011-persistent-wavefront-kernel.md) — Accepted — GPU-Wavefront-AC3 runs its whole loop in one thread group: 1-3 syncs per solve, ~18x faster, same maps (multi-dispatch removal superseded by ADR-012)
- [ADR-012 Keep major versions as variants](adr/ADR-012-keep-major-versions-as-variants.md) — Accepted — model/algorithm changes become registered variants, grouped by family; micro-steps get git tags
- [ADR-013 Chunk borders from neighbour edges](adr/ADR-013-chunk-borders-neighbour-edges.md) — Superseded by ADR-015 — face cells narrowed by finished neighbours; neighbours never run together; failures reported, not repaired
- [ADR-014 Burst/Jobs CPU rival](adr/ADR-014-burst-jobs-cpu-rival.md) — Accepted — add Burst + Collections; CPU-Bitmask-AC3 as a parallel Burst job, identical maps
- [ADR-015 Multi-pass blocks seams](adr/ADR-015-multi-pass-blocks-seams.md) — Accepted — 4-pass modifying in blocks over a flat background; memoised, order-independent; supersedes ADR-013

## Reference
- [Wavefront profiling](reference/wavefront-profiling.md) — 2026-12-18 — why one GPU wavefront solve loses to CPU AC3: ~9 cells/level, serial Support loops, O(N²) argmin
- [Batched chunks findings](reference/batched-chunks.md) — 2026-12-18 — seam failures (~all second-wave chunks unsatisfiable), ahead-of-time throughput (GPU vs Burst), live streaming main-thread cost
- [Seam strategies](reference/seam-strategies.md) — 2026-12-18 — design 003 research notes: R0 literature (verified: Merrell, BorisTheBrave, marian42, Nested WFC) + R1 tileset analysis (corners cause all failures; edges safe; not corner- or sub-complete) + R2 experiments (4-layer blocks: no failures, no filler, ~4x cost) + R3 multi-pass blocks on the batched solvers (0/77,040 failed blocks; GPU ≈ 750, Burst ≈ 410 chunks/s at 16x16)
- [Benchmark runbook](reference/benchmark-runbook.md) — configure suites, run in Editor / IL2CPP player, output files, offline aggregation
