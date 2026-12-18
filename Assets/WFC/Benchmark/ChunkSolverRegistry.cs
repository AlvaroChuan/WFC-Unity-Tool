using System;
using System.Collections.Generic;
using System.Linq;
using WFC.Solvers.Burst;
using WFC.Solvers.Chunks;
using WFC.Solvers.Cpu;
using WFC.Solvers.Gpu;

namespace WFC.Benchmark
{
    /// <summary>
    /// Chunk-world methods by name (design 002): batched solvers and one-chunk-at-a-time baselines. Families follow
    /// ADR-012. <c>async</c> = the live-streaming form (never blocks the main thread where the method allows it).
    /// </summary>
    public static class ChunkSolverRegistry
    {
        public sealed class Entry
        {
            public string Name;
            public string Family;
            public bool UsesGpu;
            /// <summary>False for baselines that block the main thread for the whole batch.</summary>
            public bool NonBlocking;
            public Func<GpuShaders, bool, IChunkBatchSolver> Create; // (shaders, async)
        }

        public static readonly IReadOnlyList<Entry> All = new[]
        {
            new Entry { Name = "Seq:CPU-Bitmask-AC3", Family = "CPU AC-3", Create = (s, a) => new SequentialChunkSolver(new CpuBitmaskAc3Solver()) },
            new Entry { Name = "CPU-Chunks-Bitmask-AC3-Burst", Family = "CPU AC-3", NonBlocking = true, Create = (s, a) => new BurstChunkBatchSolver(a) },
            new Entry { Name = "Seq:GPU-Wavefront-AC3-Shared", Family = "GPU wavefront", UsesGpu = true,
                Create = (s, a) => new SequentialChunkSolver(new GpuWavefrontSharedSolver(s.wavefrontShared)) },
            Batched(256), Batched(128), Batched(512), Batched(1024),
        };

        private static Entry Batched(int threads)
        {
            var e = new Entry { Family = "GPU batched chunks", UsesGpu = true, NonBlocking = true,
                Create = (s, a) => new GpuChunkBatchSolver(s.wavefrontSharedBatched, threads, a) };
            e.Name = new GpuChunkBatchSolver(null, threads).Name;
            return e;
        }

        public static Entry Find(string name) => All.FirstOrDefault(e => e.Name == name);
    }
}
