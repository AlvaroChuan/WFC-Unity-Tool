# ADR-003: Each variant keeps its native contradiction recovery; recovery is measured separately

- **Status:** Accepted
- **Date:** 2026-12-07
- **Related:** ../design/001-benchmark-methodology.md

## Context
Variants recover from contradictions differently: full-map restart (CPU, GPU wavefront), per-layer retry (GPU patch).
Recovery strategy is part of an algorithm's design, especially for block-based methods.

## Decision
Keep each variant's native recovery strategy. Primary time metric is time-to-valid-map including all recovery. Also
report first-attempt success rate, attempts, local retries and contradictions, so the contribution of propagation
quality and of recovery can be separated.

## Alternatives considered
- Unify to full restart — purer comparison, but removes a real advantage of block-based methods and doesn't reflect how they are used.

## Consequences
- `RunStats` must count attempts and local retries consistently across variants.
- Improving recovery (e.g. per-patch retry on GPU) is a legitimate, separately reported change.
