# ADR-001: Refactor CPU variants in place into data-only solvers

- **Status:** Accepted
- **Date:** 2026-12-07
- **Related:** ../design/001-benchmark-methodology.md

## Context
The CPU variants spend most of their time on work that is not WFC: they copy and sort the whole grid on every collapse
(O(N² log N) overall), read state through MonoBehaviour fields, instantiate GameObjects inside the solve loop, and
rebuild the GameObject grid on every restart. A GPU-vs-CPU comparison against them would mostly measure that overhead.

## Decision
Refactor each CPU variant in place into a pure-data solver behind `IWfcSolver`, keeping what makes it distinct
(list vs bitmask domains; single sweep vs AC-3 vs AC-4 propagation). Implementation choices that are not part of the
algorithm (selection data structure, containers, GameObject handling) are made efficient and uniform.
The pre-refactor state is preserved as git tag `baseline-naive` (commit 9accea6).

## Alternatives considered
- Keep the originals next to new fair versions — doubles the maintenance and the risk of copies diverging; the tag gives reproducibility instead.
- Keep the originals only — invalid baseline for the thesis.

## Consequences
- CPU numbers become defensible baselines; the "naive Unity implementation" can still be measured from the tag if needed.
- Each variant has to be checked after the refactor to show it still behaves like the original algorithm (same propagation semantics).
