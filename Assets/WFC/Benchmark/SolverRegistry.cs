using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using WFC.Core;
using WFC.Solvers.Cpu;
using WFC.Solvers.Gpu;

namespace WFC.Benchmark
{
    /// <summary>Compute shaders of the GPU variants (assigned on the suite so they are included in player builds).</summary>
    [Serializable]
    public sealed class GpuShaders
    {
        public ComputeShader patchList;        // WFC_shader.compute
        public ComputeShader patchBitmask;     // WFC_shaderBitmask.compute
        public ComputeShader patchAc3Bitmask;  // WFC_shaderAC3Bitmask.compute
        public ComputeShader wavefront;        // WFC_shaderWaveFrontAC3.compute
    }

    /// <summary>
    /// Every variant by name (design 001: the suite references names only; a new variant = one class + one entry here).
    /// Names equal <see cref="IWfcSolver.Name"/>.
    /// </summary>
    public static class SolverRegistry
    {
        public sealed class Entry
        {
            public string Name;
            public bool UsesGpu;
            public Func<GpuShaders, IWfcSolver> Create;
        }

        public static readonly IReadOnlyList<Entry> All = new[]
        {
            Cpu("CPU-List", () => new CpuListSolver()),
            Cpu("CPU-Bitmask", () => new CpuBitmaskSolver()),
            Cpu("CPU-List-AC3", () => new CpuListAc3Solver()),
            Cpu("CPU-Bitmask-AC3", () => new CpuBitmaskAc3Solver()),
            Cpu("CPU-List-AC4", () => new CpuListAc4Solver()),
            Cpu("CPU-Bitmask-AC4", () => new CpuBitmaskAc4Solver()),
            Gpu("GPU-Patch-List", s => new GpuPatchListSolver(s.patchList)),
            Gpu("GPU-Patch-Bitmask", s => new GpuPatchBitmaskSolver(s.patchBitmask)),
            Gpu("GPU-Patch-AC3-Bitmask", s => new GpuPatchAc3BitmaskSolver(s.patchAc3Bitmask)),
            Gpu("GPU-Wavefront-AC3", s => new GpuWavefrontSolver(s.wavefront)),
        };

        public static Entry Find(string name) => All.FirstOrDefault(e => e.Name == name);

        private static Entry Cpu(string name, Func<IWfcSolver> make) =>
            new Entry { Name = name, UsesGpu = false, Create = _ => make() };

        private static Entry Gpu(string name, Func<GpuShaders, IWfcSolver> make) =>
            new Entry { Name = name, UsesGpu = true, Create = make };
    }
}
