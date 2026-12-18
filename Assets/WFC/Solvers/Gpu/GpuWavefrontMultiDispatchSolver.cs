using System.Runtime.InteropServices;
using UnityEngine;
using WFC.Core;
using Cell3DStructBitmask = WFC.Solvers.Gpu.GpuStructs.Cell3DStructBitmask;

namespace WFC.Solvers.Gpu
{
    /// <summary>
    /// GPU-Wavefront-AC3-MultiDispatch (WavefrontAc3MultiDispatch.compute): the original multi-dispatch execution model,
    /// restored from commit 73d969a (ADR-012) so the step to the persistent kernel (ADR-011) stays measurable.
    /// Same decisions, hence same maps, as GPU-Wavefront-AC3. Port of legacy WaveFunction3DGPUWaveFrontAC3.
    /// Each attempt starts with propagation from the forced cells. Per iteration: global argmin (two passes: min of
    /// entropy|24-bit noise, then min index among equal keys), collapse that one cell, then propagate with ping-pong
    /// queues (DispatchIndirect) until the queue is empty. Contradiction → full restart.
    /// Host syncs per collapse: 1 (argmin) + 1 per two propagation levels + 1 (contradiction flag).
    ///
    /// Changed from legacy: shared RNG (step 4); tie-break noise and tile choice are keyed by (seed, step, cell), with
    /// step = selection number in the run (across attempts), set before each argmin. Step 5 fixes: initial propagation
    /// from floor/ceiling; uniform tie-break and no 18-bit cell cap; queue membership by generation stamps (no
    /// IsEnqueued set/clear race); no 200-pass propagation cap (it left maps invalid); propagation stops early after a
    /// contradiction. Collapses = cells collapsed by the kernel; PropagationSteps not counted (GPU-side).
    /// </summary>
    public sealed class GpuWavefrontMultiDispatchSolver : GpuSolverBase
    {
        public override string Name => "GPU-Wavefront-AC3-MultiDispatch";
        private ComputeBuffer tileBuffer, outputBuffer, queueA, queueB, countA, countB, dispatchArgs, globalMin, stamps, generation, incompat;
        private Cell3DStructBitmask[] initialCells;
        private int kInit, kResetMin, kMinEntropy, kMinIndex, kSeed, kResetQueueA, kCollapse, kPrepareA, kPropagateA, kPrepareB, kPropagateB;
        private int groups;

        public GpuWavefrontMultiDispatchSolver(ComputeShader shader) : base(shader) { }

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (!problem.Tables.SupportsMask64) { reason = $"{problem.Tables.TileCount} tiles > 64"; return false; }
            return base.CanSolve(problem, out reason);
        }

        protected override void Setup()
        {
            int n = P.CellCount;
            var tiles = GpuBitmaskStructs.Tiles(T);
            initialCells = GpuBitmaskStructs.Cells(P);

            tileBuffer = CreateBuffer(tiles.Length, Marshal.SizeOf(typeof(GpuStructs.Tile3DStructBitmask)));
            outputBuffer = CreateBuffer(n, Marshal.SizeOf(typeof(Cell3DStructBitmask)));
            queueA = CreateBuffer(n, sizeof(uint));
            queueB = CreateBuffer(n, sizeof(uint));
            countA = CreateBuffer(1, sizeof(uint));
            countB = CreateBuffer(1, sizeof(uint));
            dispatchArgs = CreateBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            globalMin = CreateBuffer(2, sizeof(uint));
            stamps = CreateBuffer(n, sizeof(uint));
            generation = CreateBuffer(1, sizeof(uint));
            incompat = CreateBuffer(1, sizeof(uint));

            tileBuffer.SetData(tiles);
            outputBuffer.SetData(initialCells);
            var zero = new uint[] { 0 };
            countA.SetData(zero);
            countB.SetData(zero);
            incompat.SetData(zero);
            generation.SetData(zero); // monotonic over the run; stamps are reset to 0 by Kernel_InitializeGrid

            kInit = Shader.FindKernel("Kernel_InitializeGrid");
            kResetMin = Shader.FindKernel("Kernel_ResetGlobalMin");
            kMinEntropy = Shader.FindKernel("Kernel_MinEntropy");
            kMinIndex = Shader.FindKernel("Kernel_MinIndex");
            kSeed = Shader.FindKernel("Kernel_SeedQueue");
            kResetQueueA = Shader.FindKernel("Kernel_ResetQueueA");
            kCollapse = Shader.FindKernel("Kernel_Collapse");
            kPrepareA = Shader.FindKernel("Kernel_PrepareA");
            kPropagateA = Shader.FindKernel("Kernel_PropagateA");
            kPrepareB = Shader.FindKernel("Kernel_PrepareB");
            kPropagateB = Shader.FindKernel("Kernel_PropagateB");

            foreach (int k in new[] { kInit, kMinEntropy, kMinIndex, kSeed, kCollapse, kPropagateA, kPropagateB })
            {
                Shader.SetBuffer(k, "tileObjects", tileBuffer);
                Shader.SetBuffer(k, "output", outputBuffer);
                Shader.SetBuffer(k, "EnqueuedStamp", stamps);
            }
            foreach (int k in new[] { kSeed, kCollapse, kPrepareA, kPrepareB, kPropagateA, kPropagateB })
                Shader.SetBuffer(k, "Generation", generation);
            foreach (int k in new[] { kResetMin, kMinEntropy, kMinIndex, kCollapse })
                Shader.SetBuffer(k, "GlobalMin", globalMin);
            Shader.SetBuffer(kCollapse, "Incompatibilities", incompat);
            foreach (int k in new[] { kSeed, kCollapse })
            {
                Shader.SetBuffer(k, "QueueA", queueA);
                Shader.SetBuffer(k, "QueueCountA", countA);
            }
            Shader.SetBuffer(kResetQueueA, "QueueCountA", countA);
            foreach (int k in new[] { kPrepareA, kPrepareB })
            {
                Shader.SetBuffer(k, "QueueCountA", countA);
                Shader.SetBuffer(k, "QueueCountB", countB);
                Shader.SetBuffer(k, "DispatchArgs", dispatchArgs);
                Shader.SetBuffer(k, "Incompatibilities", incompat);
            }
            foreach (int k in new[] { kPropagateA, kPropagateB })
            {
                Shader.SetBuffer(k, "QueueA", queueA);
                Shader.SetBuffer(k, "QueueCountA", countA);
                Shader.SetBuffer(k, "QueueB", queueB);
                Shader.SetBuffer(k, "QueueCountB", countB);
                Shader.SetBuffer(k, "Incompatibilities", incompat);
            }

            Shader.SetInt("totalTiles", T.TileCount);
            Shader.SetInt("totalCells", n);
            Shader.SetInt("gridDimensionsX", P.SizeX);
            Shader.SetInt("gridDimensionsY", P.SizeY);
            Shader.SetInt("gridDimensionsZ", P.SizeZ);
            Shader.SetInt("seed", unchecked((int)Seed));

            groups = Mathf.CeilToInt(n / 64f);
        }

        protected override SolveStatus Run()
        {
            var min = new uint[2];
            uint selection = 0;
            bool firstAttempt = true;

            while (true) // attempts
            {
                if (OutOfBudget(out SolveStatus stop)) return stop;
                Stats.Attempts++;
                if (!firstAttempt)
                {
                    incompat.SetData(new uint[] { 0 });
                    outputBuffer.SetData(initialCells);
                }
                firstAttempt = false;

                // Initial state + propagation from the forced (floor/ceiling) cells.
                Dispatch(kInit, groups, 1, 1);
                Dispatch(kResetQueueA, 1, 1, 1);
                Dispatch(kSeed, groups, 1, 1);
                bool ok = Propagate();

                while (ok)
                {
                    if (OutOfBudget(out stop)) return stop;

                    Shader.SetInt("selectionStep", (int)selection++);
                    Dispatch(kResetMin, 1, 1, 1);
                    Dispatch(kMinEntropy, groups, 1, 1);
                    Dispatch(kMinIndex, groups, 1, 1);
                    Sync(globalMin, min);
                    if (min[0] == 0xFFFFFFFF) return SolveStatus.Success;

                    Dispatch(kResetQueueA, 1, 1, 1);
                    Dispatch(kCollapse, 1, 1, 1);
                    Stats.Collapses++;
                    ok = Propagate();
                }
                Stats.Contradictions++;
            }
        }

        /// <summary>Process queue A (and the queues it spawns) until empty; false on a contradiction.</summary>
        private bool Propagate()
        {
            var count = new uint[1];
            var flag = new uint[1];
            // Masks only shrink, so the queue empties within N * TileCount levels; more means a kernel bug.
            long maxPasses = (long)P.CellCount * T.TileCount / 2 + 1;
            for (long pass = 0; ; pass++)
            {
                Dispatch(kPrepareA, 1, 1, 1);
                DispatchIndirect(kPropagateA, dispatchArgs);
                Dispatch(kPrepareB, 1, 1, 1);
                DispatchIndirect(kPropagateB, dispatchArgs);
                Sync(countA, count);
                if (count[0] == 0) break; // also forced to 0 by the Prepare kernels after a contradiction
                if (pass >= maxPasses) throw new System.InvalidOperationException($"{Name}: propagation did not converge.");
            }
            Sync(incompat, flag);
            return flag[0] == 0;
        }

        protected override int[] ReadResult()
        {
            var cells = new Cell3DStructBitmask[P.CellCount];
            outputBuffer.GetData(cells);
            var ids = new int[cells.Length];
            for (int c = 0; c < ids.Length; c++) ids[c] = cells[c].collapsed == 1 ? cells[c].selectedTile : -1;
            return ids;
        }
    }
}
