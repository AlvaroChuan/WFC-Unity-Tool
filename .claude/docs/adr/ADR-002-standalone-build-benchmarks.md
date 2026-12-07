# ADR-002: Official benchmarks run in a standalone Release build

- **Status:** Accepted
- **Date:** 2026-12-07
- **Related:** ../design/001-benchmark-methodology.md

## Context
Editor timings include Editor overhead, domain reload effects, Mono JIT, and update pacing that depends on Editor
repaint. They are noisy and hard to defend in a publication.

## Decision
Official numbers come from a standalone Release build (IL2CPP, fixed graphics API, V-Sync off), driven by a benchmark
runner scene. The Editor is used for development, debugging and quick checks only. The environment is recorded with every experiment.

## Alternatives considered
- Editor only — simpler, but the timings can't be defended.
- Both reported — extra cost with little thesis value; can still be done ad hoc.

## Consequences
- The harness must work without Editor APIs (no `UnityEditor` in runtime code paths, results written to a file).
- IL2CPP vs Mono changes CPU results; IL2CPP is the reference and has to be stated.
