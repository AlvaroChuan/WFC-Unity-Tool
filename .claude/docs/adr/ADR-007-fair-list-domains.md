# ADR-007: Fair list domains — flat arrays and marked support sets

- **Status:** Accepted
- **Date:** 2026-12-16
- **Related:** ../design/001-benchmark-methodology.md (step 6), ADR-001

## Context
The list variants (CPU-List, CPU-List-AC3) kept one `List<int>` per cell, allocated new lists on every revision, and
computed a neighbour's support by concatenating the `Allowed` lists of all its tiles (with duplicates) and testing
membership with `List.Contains`. Per revision that is O(T × Σ|Allowed|) time plus garbage, which mostly measures
container misuse, not "list domains". ADR-001 requires non-algorithmic implementation choices to be efficient and
uniform, but list vs bitmask representation must remain a real difference, since it is an object of study.

## Decision
- A list domain is a run of ascending tile ids in one flat `int[N × T]` array with a length per cell (`ListDomains`).
- A neighbour's support set is built by stamping a reusable `int[T]` mark array while walking the `Allowed` lists of the
  neighbour's tiles (`SupportMarks`); filtering keeps the options whose mark equals the current stamp. Cost per neighbour:
  Σ|Allowed| element writes + |domain| O(1) checks, no allocation.
- Propagation semantics are unchanged: same domains after every revision, same order of entropy updates, so a list
  variant and its bitmask twin (same propagation) still return the same map for a seed (tested for AC-3 and AC-4).
- The bitmask variants keep word-parallel unions/intersections; set-bit iteration and branch-free popcount are shared
  helpers (`Bits`).

## Alternatives considered
- Keep the legacy containers — the list variants would look 10–20× slower for reasons unrelated to the representation.
- Boolean/bitset membership arrays per cell — that is the bitmask representation in disguise; no list variant left.
- Sorted-merge intersection of lists — also fair, but more code for no asymptotic gain at T ≤ ~100.

## Consequences
- List variants become defensible baselines; the remaining list-vs-bitmask gap is support building (element-wise over
  `Allowed` lists vs one OR per tile) and filtering (per element vs one AND).
- The original containers can still be measured from tag `baseline-naive` if the thesis wants the naive numbers.
- The sweep twins still differ in how they recompute a domain (CPU-List from the full tile set every sweep, CPU-Bitmask
  from the current mask). Domains only shrink, so the results are identical (tested); only the cost differs. Not
  addressed here (open question in design 001).
