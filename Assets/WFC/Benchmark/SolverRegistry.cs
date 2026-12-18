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
        public ComputeShader patchList;              // PatchList.compute
        public ComputeShader patchBitmask;           // PatchBitmask.compute
        public ComputeShader patchAc3Bitmask;        // PatchAc3Bitmask.compute
        public ComputeShader wavefrontMultiDispatch; // WavefrontAc3MultiDispatch.compute
        public ComputeShader wavefront;              // WavefrontAc3.compute
        public ComputeShader wavefrontShared;        // WavefrontAc3Shared.compute
        public ComputeShader wavefrontSharedBatched; // WavefrontAc3SharedBatched.compute (chunk worlds, design 002)

        public bool AllAssigned => patchList != null && patchBitmask != null && patchAc3Bitmask != null &&
                                   wavefrontMultiDispatch != null && wavefront != null && wavefrontShared != null &&
                                   wavefrontSharedBatched != null;
    }

    /// <summary>
    /// Every variant by name (design 001: the suite references names only; a new variant = one class + one entry here).
    /// Names equal <see cref="IWfcSolver.Name"/>. Entries are grouped by family, in family order (ADR-012): a change of
    /// execution model or algorithm is a new entry; a micro-optimisation updates its entry in place and gets a git tag.
    /// </summary>
    public static class SolverRegistry
    {
        /// <summary>Families in display order (ADR-012). The last two are planned and have no entries yet.</summary>
        public static readonly IReadOnlyList<string> Families = new[]
        {
            "CPU sweep", "CPU AC-3", "CPU AC-4", "GPU patch", "GPU wavefront", "GPU batched chunks", "Parallel collapse",
        };

        public sealed class Entry
        {
            public string Name;
            public bool UsesGpu;
            public Func<GpuShaders, IWfcSolver> Create;

            // ADR-012 axes.
            public string Family;
            public string Propagation;    // sweep / AC-3 / AC-4 / patch-local
            public string Domain;         // list / bitmask
            public string Execution;      // execution model
            public string Collapse = "sequential"; // sequential / parallel
            public string SameMapsAs;     // reference variant with identical maps, or null

            public string Platform => UsesGpu ? "GPU" : "CPU";
        }

        public static readonly IReadOnlyList<Entry> All = new[]
        {
            Cpu("CPU-List", () => new CpuListSolver(), "CPU sweep", "sweep", "list", "full-grid re-sweep", "CPU-Bitmask"),
            Cpu("CPU-Bitmask", () => new CpuBitmaskSolver(), "CPU sweep", "sweep", "bitmask", "full-grid re-sweep", "CPU-List"),
            Cpu("CPU-List-AC3", () => new CpuListAc3Solver(), "CPU AC-3", "AC-3", "list", "cell queue", "CPU-Bitmask-AC3"),
            Cpu("CPU-Bitmask-AC3", () => new CpuBitmaskAc3Solver(), "CPU AC-3", "AC-3", "bitmask", "cell queue", "CPU-List-AC3"),
            Cpu("CPU-List-AC4", () => new CpuListAc4Solver(), "CPU AC-4", "AC-4", "list", "support counters", "CPU-Bitmask-AC4"),
            Cpu("CPU-Bitmask-AC4", () => new CpuBitmaskAc4Solver(), "CPU AC-4", "AC-4", "bitmask", "support counters", "CPU-List-AC4"),
            Gpu("GPU-Patch-List", s => new GpuPatchListSolver(s.patchList), "GPU patch", "patch-local", "list", "4x1x4 patches, layer retry", null),
            Gpu("GPU-Patch-Bitmask", s => new GpuPatchBitmaskSolver(s.patchBitmask), "GPU patch", "patch-local", "bitmask", "4x1x4 patches, layer retry", null),
            Gpu("GPU-Patch-AC3-Bitmask", s => new GpuPatchAc3BitmaskSolver(s.patchAc3Bitmask), "GPU patch", "patch-local AC-3", "bitmask", "4x1x4 patches, layer retry", null),
            Gpu("GPU-Wavefront-AC3-MultiDispatch", s => new GpuWavefrontMultiDispatchSolver(s.wavefrontMultiDispatch), "GPU wavefront", "AC-3", "bitmask",
                "dispatch per phase, host syncs", "GPU-Wavefront-AC3"),
            Gpu("GPU-Wavefront-AC3", s => new GpuWavefrontSolver(s.wavefront), "GPU wavefront", "AC-3", "bitmask",
                "persistent thread group (ADR-011)", "GPU-Wavefront-AC3-MultiDispatch"),
            Gpu("GPU-Wavefront-AC3-Shared", s => new GpuWavefrontSharedSolver(s.wavefrontShared), "GPU wavefront", "AC-3", "bitmask",
                "persistent, groupshared state (<= 2048 cells)", "GPU-Wavefront-AC3"),
        };

        public static Entry Find(string name) => All.FirstOrDefault(e => e.Name == name);

        /// <summary>Family of a variant name, or "" for an unknown name.</summary>
        public static string FamilyOf(string name) => Find(name)?.Family ?? "";

        /// <summary>Registry position (family order, then entry order); unknown names sort last.</summary>
        public static int IndexOf(string name)
        {
            for (int i = 0; i < All.Count; i++) if (All[i].Name == name) return i;
            return int.MaxValue;
        }

        private static Entry Cpu(string name, Func<IWfcSolver> make, string family, string propagation, string domain, string execution, string sameMapsAs) =>
            new Entry { Name = name, UsesGpu = false, Create = _ => make(), Family = family, Propagation = propagation, Domain = domain, Execution = execution, SameMapsAs = sameMapsAs };

        private static Entry Gpu(string name, Func<GpuShaders, IWfcSolver> make, string family, string propagation, string domain, string execution, string sameMapsAs) =>
            new Entry { Name = name, UsesGpu = true, Create = make, Family = family, Propagation = propagation, Domain = domain, Execution = execution, SameMapsAs = sameMapsAs };
    }
}
