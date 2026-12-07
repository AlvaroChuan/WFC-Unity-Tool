# ADR-004: Unified cell-selection and tile-choice heuristic

- **Status:** Accepted
- **Date:** 2026-12-07
- **Related:** ../design/001-benchmark-methodology.md

## Context
Variants currently differ in how they choose the next cell (global sort with random pick among minima on CPU; hash
noise tie-break on GPU; patch-local minimum) and in their random number generators.

## Decision
All variants use: next cell = minimum remaining-option count among uncollapsed cells; ties broken uniformly at random;
tile chosen by weight. Randomness comes from one shared counter-based RNG (same function in C# and HLSL), keyed by
(seed, step/attempt, cell), so results are reproducible regardless of thread scheduling. Variants whose decomposition
restricts the candidate set (patch-local minimum) document that as a structural deviation.

## Alternatives considered
- Leave as implemented — differences in output and timing would mix heuristic effects with propagation effects.

## Consequences
- The tie-break must be truly uniform (the current `(index*1973 + seed*9277) % 64` is not).
- How a weight of 0 is treated must be decided and applied identically everywhere (open question in design 001).
