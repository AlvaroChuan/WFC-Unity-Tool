using System.Runtime.InteropServices;
using UnityEngine;
using WFC.Core;
using Cell3DStructBitmask = WFC.Solvers.Gpu.WFCStructs.Cell3DStructBitmask;

namespace WFC.Solvers.Gpu
{
    /// <summary>
    /// GPU-Wavefront-AC3: port of legacy WaveFunction3DGPUWaveFrontAC3 + WFC_shaderWaveFrontAC3.compute, unchanged algorithm.
    /// Per iteration: global argmin of entropy (InterlockedMin over packed entropy|noise|index), collapse that one cell,
    /// then propagate with ping-pong queues (DispatchIndirect) until the queue is empty. Contradiction → full restart.
    /// Host syncs per collapse: 1 (argmin) + 1 per two propagation levels + 1 (contradiction flag).
    ///
    /// Changed from legacy: shared RNG (step 4); tie-break noise and tile choice are keyed by (seed, step, cell), with
    /// step = selection number in the run (across attempts), set before each argmin.
    /// Kept from legacy (step 5): no initial propagation from floor/ceiling; IsEnqueued race; 18-bit cell index
    /// (≤ 262,144 cells, enforced by CanSolve); propagation capped at 200 double passes.
    /// Collapses = cells collapsed by the kernel; PropagationSteps not counted (GPU-side).
    /// </summary>
    public sealed class GpuWavefrontSolver : GpuSolverBase
    {
        public override string Name => "GPU-Wavefront-AC3";
        public const int MaxCells = 1 << 18;
        private const int SafetyPasses = 200;

        private ComputeBuffer tileBuffer, outputBuffer, queueA, queueB, countA, countB, dispatchArgs, globalMin, isEnqueued, incompat;
        private Cell3DStructBitmask[] initialCells;
        private int kInit, kResetMin, kMinEntropy, kResetQueueA, kCollapse, kPrepareA, kPropagateA, kPrepareB, kPropagateB;
        private int groups;

        public GpuWavefrontSolver(ComputeShader shader) : base(shader) { }

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (!problem.Tables.SupportsMask64) { reason = $"{problem.Tables.TileCount} tiles > 64"; return false; }
            if (problem.CellCount > MaxCells) { reason = $"{problem.CellCount} cells > {MaxCells} (18-bit packed index)"; return false; }
            return base.CanSolve(problem, out reason);
        }

        protected override void Setup()
        {
            int n = P.CellCount;
            var tiles = GpuBitmaskStructs.Tiles(T);
            initialCells = GpuBitmaskStructs.Cells(P);

            tileBuffer = CreateBuffer(tiles.Length, Marshal.SizeOf(typeof(WFCStructs.Tile3DStructBitmask)));
            outputBuffer = CreateBuffer(n, Marshal.SizeOf(typeof(Cell3DStructBitmask)));
            queueA = CreateBuffer(n, sizeof(uint));
            queueB = CreateBuffer(n, sizeof(uint));
            countA = CreateBuffer(1, sizeof(uint));
            countB = CreateBuffer(1, sizeof(uint));
            dispatchArgs = CreateBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            globalMin = CreateBuffer(1, sizeof(uint));
            isEnqueued = CreateBuffer(n, sizeof(uint));
            incompat = CreateBuffer(1, sizeof(uint));

            tileBuffer.SetData(tiles);
            outputBuffer.SetData(initialCells);
            var zero = new uint[] { 0 };
            countA.SetData(zero);
            countB.SetData(zero);
            incompat.SetData(zero);
            isEnqueued.SetData(new uint[n]);

            kInit = Shader.FindKernel("Kernel_InitializeGrid");
            kResetMin = Shader.FindKernel("Kernel_ResetGlobalMin");
            kMinEntropy = Shader.FindKernel("Kernel_MinEntropy");
            kResetQueueA = Shader.FindKernel("Kernel_ResetQueueA");
            kCollapse = Shader.FindKernel("Kernel_Collapse");
            kPrepareA = Shader.FindKernel("Kernel_PrepareA");
            kPropagateA = Shader.FindKernel("Kernel_PropagateA");
            kPrepareB = Shader.FindKernel("Kernel_PrepareB");
            kPropagateB = Shader.FindKernel("Kernel_PropagateB");

            foreach (int k in new[] { kInit, kMinEntropy, kCollapse, kPropagateA, kPropagateB })
            {
                Shader.SetBuffer(k, "tileObjects", tileBuffer);
                Shader.SetBuffer(k, "output", outputBuffer);
                Shader.SetBuffer(k, "IsEnqueued", isEnqueued);
            }
            Shader.SetBuffer(kResetMin, "GlobalMin", globalMin);
            Shader.SetBuffer(kMinEntropy, "GlobalMin", globalMin);
            Shader.SetBuffer(kCollapse, "GlobalMin", globalMin);
            Shader.SetBuffer(kCollapse, "Incompatibilities", incompat);
            Shader.SetBuffer(kCollapse, "QueueA", queueA);
            Shader.SetBuffer(kCollapse, "QueueCountA", countA);
            Shader.SetBuffer(kResetQueueA, "QueueCountA", countA);
            foreach (int k in new[] { kPrepareA, kPrepareB })
            {
                Shader.SetBuffer(k, "QueueCountA", countA);
                Shader.SetBuffer(k, "QueueCountB", countB);
                Shader.SetBuffer(k, "DispatchArgs", dispatchArgs);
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
            Dispatch(kInit, groups, 1, 1);
        }

        protected override SolveStatus Run()
        {
            Stats.Attempts = 1;
            var min = new uint[1];
            var count = new uint[1];
            var flag = new uint[1];
            uint selection = 0;

            while (true)
            {
                if (OutOfBudget(out SolveStatus stop)) return stop;

                Shader.SetInt("selectionStep", (int)selection++);
                Dispatch(kResetMin, 1, 1, 1);
                Dispatch(kMinEntropy, groups, 1, 1);
                Sync(globalMin, min);
                if (min[0] == 0xFFFFFFFF) return SolveStatus.Success;

                Dispatch(kResetQueueA, 1, 1, 1);
                Dispatch(kCollapse, 1, 1, 1);
                Stats.Collapses++;

                for (int pass = 0; ; pass++)
                {
                    Dispatch(kPrepareA, 1, 1, 1);
                    DispatchIndirect(kPropagateA, dispatchArgs);
                    Dispatch(kPrepareB, 1, 1, 1);
                    DispatchIndirect(kPropagateB, dispatchArgs);
                    Sync(countA, count);
                    if (count[0] == 0) break;
                    if (pass >= SafetyPasses)
                    {
                        Debug.LogError($"{Name}: propagation exceeded {SafetyPasses} double passes (legacy cap).");
                        break;
                    }
                }

                Sync(incompat, flag);
                if (flag[0] > 0)
                {
                    Stats.Contradictions++;
                    Stats.Attempts++;
                    incompat.SetData(new uint[] { 0 });
                    isEnqueued.SetData(new uint[P.CellCount]);
                    outputBuffer.SetData(initialCells);
                    Dispatch(kInit, groups, 1, 1);
                }
            }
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
