using WFC.Core;
using WFC.Solvers.Cpu;

/// <summary>
/// Scene front-end for the CPU-List (list domains, full sweep per collapse) variant. The algorithm lives in <see cref="CpuListSolver"/> (pure data, ADR-001);
/// the pre-refactor implementation is in git tag baseline-naive.
/// </summary>
public class WaveFunction3D : WfcGeneratorBase
{
    protected override IWfcSolver CreateSolver() => new CpuListSolver();
}
