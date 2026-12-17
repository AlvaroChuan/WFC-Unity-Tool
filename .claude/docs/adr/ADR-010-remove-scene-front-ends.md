# ADR-010: Remove the per-variant scene front-ends; the WFC Lab is the in-Editor runner

- **Status:** Accepted
- **Date:** 2026-12-17
- **Related:** ../design/001-benchmark-methodology.md, ADR-001

## Context
After ADR-001 the ten legacy MonoBehaviours (WaveFunction3D, WaveFunction3DAC3, …, WaveFunction3DGPUWaveFrontAC3) were
kept as thin front-ends over `WfcGeneratorBase`, only so that existing scenes kept working. No scene uses them any more,
and the WFC Lab window (Window > WFC > Lab) does the same job and more: several variants on the same problem and seeds,
warm-up, side-by-side maps, stats table. Keeping both meant two code paths for running a solver in the Editor.

## Decision
Delete the ten front-end components, `WfcGeneratorBase`, `GpuGeneratorBase` and their inspector. Running solvers in the
Editor goes through the WFC Lab; benchmarks go through `BenchmarkRun`. The 22 MB SampleScene (old generated maps) is
replaced by an empty `Assets/Scenes/Lab.unity`. The pre-refactor code stays reachable through tag `baseline-naive`
(9accea6, recreated 2026-12-17 after it was found missing).

## Alternatives considered
- One generic `WfcGenerator` component with a variant dropdown: still a second runner to maintain, with nothing that needs it.
- Keep the ten components: dead code under legacy names, confusing when reading the project.

## Consequences
- One way to run a variant in the Editor (Lab) and one for measurements (harness); all solving code is in `WFC.Solvers`.
- Building a map inside a scene for a game would need a new component; `MapPresenter` already does the instantiation.
