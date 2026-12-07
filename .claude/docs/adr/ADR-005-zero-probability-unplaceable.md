# ADR-005: Tile probability 0 means "never placeable"

- **Status:** Superseded by ADR-006
- **Date:** 2026-12-07
- **Related:** ../design/001-benchmark-methodology.md, ADR-004

## Context
Currently the GPU treats probability 0 as 1 (`max(1, p)`) and the CPU picks uniformly when all weights are 0. The
semantics differ between variants, and the user wants 0 to mean the tile is never placed by the solver.
(At decision time no tile in the repository has probability 0, so current outputs are unaffected.)

## Decision
A tile with probability 0 is removed from every cell's **initial domain** during preprocessing (`TileTables`), so
propagation never relies on it. Exception: tiles imposed by boundary conditions (solid floor, empty ceiling) are placed
by the boundary, not chosen, and are allowed regardless of weight. Tile choice uses the raw weights (no `max(1, p)`).
A cell whose domain contains only zero-weight tiles cannot occur by construction; if one is still reached it is a contradiction.

## Alternatives considered
- Exclude only at choice time — propagation would keep the tile as a possible option, giving weaker pruning and contradictions found late.

## Consequences
- The initial domain is no longer "all tiles"; every variant must start from `TileTables.initialDomain`.
- Removing tiles can make a tileset unsatisfiable; preprocessing should warn when a direction has no allowed neighbour left.
