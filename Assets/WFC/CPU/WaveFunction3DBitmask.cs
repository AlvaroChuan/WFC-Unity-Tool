using WFC.Core;
using WFC.Solvers.Cpu;

/// <summary>
/// Scene front-end for the CPU-Bitmask (bitmask domains, full sweep per collapse) variant. The algorithm lives in <see cref="CpuBitmaskSolver"/> (pure data, ADR-001);
/// the pre-refactor implementation is in git tag baseline-naive.
/// </summary>
public class WaveFunction3DBitmask : WfcGeneratorBase
{
    protected override IWfcSolver CreateSolver() => new CpuBitmaskSolver();
}
