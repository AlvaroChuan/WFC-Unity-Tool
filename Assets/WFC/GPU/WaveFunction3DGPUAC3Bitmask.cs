using WFC.Core;
using WFC.Solvers.Gpu;

/// <summary>
/// Scene front-end for the GpuPatchAc3BitmaskSolver variant (pure-data solver, ADR-001). Assign the matching compute shader.
/// The pre-refactor implementation is in git tag baseline-naive.
/// </summary>
public class WaveFunction3DGPUAC3Bitmask : GpuGeneratorBase
{
    protected override IWfcSolver CreateSolver() => new GpuPatchAc3BitmaskSolver(shader);
}
