# ADR-006: Tile weight 0 means "last resort"

- **Status:** Accepted
- **Date:** 2026-12-07
- **Related:** ../design/001-benchmark-methodology.md, ADR-004; supersedes ADR-005

## Context
ADR-005 made weight-0 tiles unplaceable. Building the tables showed that the essential prefabs EMPTY and SOLID
(package `Runtime/Essential Prefabs`) have probability 0, and EMPTY is the only tile allowed above terrain tiles
(Base, Pine, Rocks…). Under ADR-005 every tileset becomes unsatisfiable for maps taller than ~3 layers.
Current behaviour also differs: CPU `ChooseTile` never picks weight-0 tiles while a positive-weight option exists
(uniform among them otherwise); GPU uses `max(1, p)`, treating EMPTY like a weight-1 tile. Outputs differ in distribution.

## Decision
Every variant uses the same tile-choice rule when collapsing a cell:
1. If the cell's domain contains at least one tile with weight > 0, choose among those tiles with probability proportional to weight.
2. Otherwise choose uniformly at random among the (weight-0) tiles in the domain.
Weight-0 tiles stay in every domain, so propagation is unaffected. Boundary tiles are imposed by the boundary, not chosen.

## Alternatives considered
- ADR-005 (never placeable) — makes the tilesets unsatisfiable.
- Never placeable + give EMPTY/SOLID positive weights — changes the assets and requires choosing arbitrary weights that drive the amount of air.
- Never placeable except EMPTY/SOLID — two rules, harder to justify.

## Consequences
- GPU `max(1, p)` must be replaced; GPU and CPU outputs will change in distribution after the fix (expected, documented).
- Weight-0 tiles appear only when forced by constraints, which is what EMPTY/SOLID need.
