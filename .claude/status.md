# Status

_Last updated: 2026-12-07_

## Current goal
Phase A of [design 001](docs/design/001-benchmark-methodology.md): make all CPU and GPU WFC variants comparable under one benchmark protocol (PhD evaluation). Phase B (GPU optimisation) comes after.

## Done
- Step 0: design 001, ADR-001…004, ADR-006 (supersedes ADR-005); tag `baseline-naive` → 9accea6 (local, not pushed).
- Design 001 updated: user-editable `BenchmarkSuite` (tilesets, variants, environments, budget); harness outputs raw tables only, statistics done by the user offline.
- Step 1: `Assets/WFC/Core/TileTables` + EditMode tests, 29/29 passing. Parity with legacy preprocessing confirmed on all 5 tilesets
  (Colis 32, Mercum 33, Phobos 33, Platum 32, Regio 32 variants — all ≤ 64). The 10 legacy copies were functionally identical.
  Variants do NOT use TileTables yet (that happens in step 2).

## In progress
- Nothing; waiting for user go-ahead on step 2.

## Next
1. Step 2: `IWfcSolver` + `MapPresenter`; port each variant onto TileTables behind the interface, behaviour unchanged.
2. Step 3: `WfcValidator` + tests.
3. Steps 4–7 per design 001.

## Blockers / notes
- Run tests: Unity 6000.0.60f1 batch mode `-runTests -testPlatform EditMode -assemblyNames WFC.Core.Tests` (Editor must be closed); batch mode rewrites the revision hash in ProjectSettings/ProjectVersion.txt — revert it.
- Legacy preprocessing mutates prefab assets (neighbour lists) and leaks HideInHierarchy GameObjects every run → causes the huge prefab/SampleScene diffs; removed once variants use TileTables.
- Known bugs to fix in step 5: GPU `max(1,p)` vs CPU weight-0 handling (ADR-006); CPU ChooseTile uses clock-seeded `new System.Random()` per call;
  wavefront has no initial propagation from floor/ceiling; wavefront IsEnqueued duplicate race; patch drivers regenerate the ceiling layer;
  wavefront 18-bit index limit (262,144 cells); list GPU has no >50 tile guard and fills phantom tile options; CPU ceiling uses floorTile.rotation.
- Patch drivers wait a frame per layer (AsyncGPUReadback callback) — must be removed from timed region.
