# ADR-011: Run GPU-Wavefront-AC3 as one persistent thread group

- **Status:** Accepted; the removal of the multi-dispatch version is superseded by ADR-012 (restored as GPU-Wavefront-AC3-MultiDispatch)
- **Date:** 2026-12-17
- **Related:** ../design/001-benchmark-methodology.md, ADR-001 (data-only solvers), ADR-004 (shared RNG / selection)

## Context
The wavefront variant drove every collapse from the host: about 10 dispatches and 3 blocking readbacks per collapse
(16x8x16: ~15,000 dispatches, ~4,900 syncs, ~310 ms). Measured on RTX 3080 / D3D11 / Editor: a dispatch + GetData
round trip costs ~97 us and a dispatch alone ~5.7 us, so almost all of the time was host/GPU latency, not GPU work.
The legacy shader (9accea6) has the same structure and the same cost (288-327 ms pure solve), so the step-5 fixes did
not slow it down; the old "faster than AC4" impression came from the CPU variants timing GameObject creation.

## Decision
Replace the multi-dispatch wavefront with a persistent kernel (`Kernel_Solve`, 1024 threads, one group): argmin
(group reduction), collapse (thread 0) and level-synchronous AC-3 propagation (stamped ping-pong queues) all run inside
one dispatch, synchronised with group barriers. The host re-dispatches only when the kernel yields after
`collapseLimit` collapses (adapted to ~30 ms per dispatch, to stay far below the driver watchdog and to allow budget
checks) or after a contradiction (new attempt, full restart as before). Decisions are unchanged (selection key, tie-break,
tile choice, RNG keys), so the variant keeps its name `GPU-Wavefront-AC3` and produces the same maps.

FXC requires barriers in uniform control flow: loop-control values read from groupshared memory are read, then a
barrier, then branched on.

## Alternatives considered
- Fewer syncs in the multi-dispatch design (merge readbacks, run K collapses blind) — still ~10 dispatches per collapse
  at ~5.7 us each: floor of ~100 ms at 16x8x16.
- DXC (`#pragma use_dxc`) to relax the uniformity check — not used for D3D11 in the Editor.

## Consequences
- Measured (Editor, 5 tilesets x 3 seeds, identical maps 30/30): 16x8x16 ~16 ms vs ~310 ms (19x);
  32x8x32 ~68 ms vs ~1,230 ms (18x); 1-3 syncs per solve.
- One group uses one GPU core cluster: the single solve is latency-bound and still slower than CPU-Bitmask-AC3. The
  same kernel is the building block for batched chunks (one group per chunk) in the open-world plan.
- A single dispatch cannot be cancelled mid-way; budget checks happen between yields.
- Grids above 64 tiles remain unsupported (uint2 masks).
