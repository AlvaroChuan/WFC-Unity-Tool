using WFC.Core;
using WFC.Solvers.Gpu;

/// <summary>
/// Scene front-end for the GpuWavefrontSolver variant (pure-data solver, ADR-001). Assign the matching compute shader.
/// The pre-refactor implementation is in git tag baseline-naive.
/// </summary>
public class WaveFunction3DGPUWaveFrontAC3 : GpuGeneratorBase
{
    protected override IWfcSolver CreateSolver() => new GpuWavefrontSolver(shader);
}
