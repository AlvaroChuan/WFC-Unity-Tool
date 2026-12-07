using WFC.Core;
using WFC.Solvers.Cpu;

/// <summary>
/// Scene front-end for the CPU-Bitmask-AC3 variant. The algorithm lives in <see cref="CpuBitmaskAc3Solver"/> (pure data, ADR-001);
/// the pre-refactor implementation is in git tag baseline-naive.
/// </summary>
public class WaveFunction3DAC3Bitmask : WfcGeneratorBase
{
    protected override IWfcSolver CreateSolver() => new CpuBitmaskAc3Solver();
}
