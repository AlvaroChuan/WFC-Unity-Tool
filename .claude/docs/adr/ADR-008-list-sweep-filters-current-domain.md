# ADR-008: CPU-List sweep filters the current domain

- **Status:** Accepted
- **Date:** 2026-12-16
- **Related:** ../design/001-benchmark-methodology.md (step 6), ADR-001, ADR-007

## Context
The sweep twins recomputed a domain from different starting points: CPU-List from the full tile set on every sweep,
CPU-Bitmask from the cell's current mask. Domains only shrink (neighbour supports only shrink), so both give the same
domain after every update and the same map for a seed (tested). The difference was therefore pure cost, and the only
one among the twin pairs that was not about list vs bitmask representation (the AC-3 and AC-4 list variants already
start from the current domain).

## Decision
CPU-List filters the cell's current domain, like CPU-Bitmask and the other list variants, and skips the write when
nothing was removed.

## Alternatives considered
- Keep the legacy full-set restart and report it as a known extra cost — leaves a non-representational difference in
  the only twin comparison where it exists.

## Consequences
- All three twin pairs (sweep, AC-3, AC-4) differ only in domain representation; results stay identical (tested).
- Measured effect is small: Mercum 16x6x16, Editor, median of 5 seeds, 536 -> 533 ms. The list sweep's cost is
  dominated by building neighbour support sets, which this does not change.
- The legacy behaviour remains measurable from tag `baseline-naive`.
