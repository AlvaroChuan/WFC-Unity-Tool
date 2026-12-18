# ADR-014: Burst + Jobs batched CPU-Bitmask-AC3 as the rival of GPU batched chunks

- **Status:** Accepted (user, 2026-12-18)
- **Date:** 2026-12-18
- **Related:** ../design/002-batched-chunks.md, ADR-012 (Burst listed under the CPU AC-3 family)

## Context
A GPU batch of chunks is only meaningfully fast if it beats the CPU doing the same batch on all its cores with
compiled code. The current CPU variants are single-threaded Mono/IL2CPP C#.

## Decision
Add `com.unity.burst` and `com.unity.collections` (built-in packages of Unity 6.7, already present as indirect
dependencies) as direct dependencies, and implement `CPU-Chunks-Bitmask-AC3-Burst`: CPU-Bitmask-AC3 as a Burst
`IJobParallelFor`, one chunk per index, making exactly the same decisions as CPU-Bitmask-AC3 (identical maps per chunk).
It lives in a separate assembly (WFC.Solvers.Burst) so the existing solvers keep no package dependency.

## Alternatives considered
- Plain C# on worker threads: no new packages, but a weaker rival (no Burst codegen). Rejected by the user.
- Burst + explicit SIMD now: later step of the CPU AC-3 family (ADR-012), as its own variant.

## Consequences
- Two direct package dependencies; Burst compilation in player builds (IL2CPP) must be checked.
- One more implementation of AC-3 to keep in step with CPU-Bitmask-AC3 (guarded by the identical-maps test).
