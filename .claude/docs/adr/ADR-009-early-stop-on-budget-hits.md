# ADR-009: Early stop after consecutive budget hits

- **Status:** Accepted
- **Date:** 2026-12-16
- **Related:** ../design/001-benchmark-methodology.md (step 7), ADR-003, reference/benchmark-runbook.md

## Context
The O(N²) sweep variants (CPU-List, CPU-Bitmask) cannot finish within the 120 s budget at 64×8×64 and above. With
30 seeds + 3 warm-ups, DesignProposalSuite would spend ≈ 20 h only on timeouts that carry no information beyond
"exceeds the budget". The suite format has no per-variant size list, and hand-picked size cut-offs per variant are
arbitrary and must be redone for every new variant or machine.

## Decision
`BenchmarkSuite.stopAfterBudgetHits = k` (default 3; 0 = off). Per configuration (tileset × size × variant), runs are
executed in order (warm-ups, then measured seeds). After k **consecutive** runs with status `BudgetExhausted` (time or
attempt limit; warm-ups count), the configuration's remaining runs are not executed and are written to runs.csv with
status `Skipped`, their seed, zero stats and the message `early stop: k consecutive budget hits`. Any other status
(Success, Error, Cancelled) resets the count. The value is recorded in environment.json.

Statistics: a Skipped run counts as **unsuccessful** in success rates (it is the predicted outcome: no map within the
budget); it is reported in a separate `skipped` column (summary.csv, aggregate.py) and excluded from medians of
attempts / retries / contradictions. Timing statistics already use successful runs only.

## Alternatives considered
- Separate suites with hand-picked sizes per variant — arbitrary cut-off, does not scale to new variants.
- Keep the full grid (≈ 24 h) — cost without information.
- Carry the stop over to larger sizes of the same variant — saves more, but "larger" is not a total order across
  X/Z and Y changes; k×budget per configuration (≈ 6 min) is cheap enough.

## Consequences
- Success rates of cut-off configurations are estimates from the first k runs plus the skip rule; the thesis text must
  say so (skipped counts are in the data).
- A variant that times out on k seeds by bad luck and would succeed on others is truncated; k = 3 keeps that unlikely
  for configurations with a non-trivial success rate, and k can be raised per suite.
- Every row is still written, so run ids, run counts and progress are unchanged.
