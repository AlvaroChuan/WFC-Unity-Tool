using System;
using System.Runtime.InteropServices;
using UnityEngine;
using WFC.Core;
using Cell3DStruct = WFC.Solvers.Gpu.WFCStructs.Cell3DStruct;
using Tile3DStruct = WFC.Solvers.Gpu.WFCStructs.Tile3DStruct;
using Cell3DStructBitmask = WFC.Solvers.Gpu.WFCStructs.Cell3DStructBitmask;
using Tile3DStructBitmask = WFC.Solvers.Gpu.WFCStructs.Tile3DStructBitmask;

namespace WFC.Solvers.Gpu
{
    /// <summary>
    /// Driver of the patch-based GPU variants (legacy WaveFunction3DGPU / GPUBitmask / GPUAC3Bitmask), port with
    /// unchanged algorithm: free layers are generated bottom-up; each layer runs 4 dispatches with offsets
    /// (0,0), (2,0), (0,2), (2,2); every thread solves a 4x1x4 patch sequentially (kernel CSMain, numthreads(2,1,2),
    /// ceil(X/10) x 1 x ceil(Z/10) groups). If any patch reports a contradiction the layer is retried from the last
    /// good host copy (RunStats.LocalRetries, ADR-003).
    ///
    /// Changed from legacy: the AsyncGPUReadback continuation that waited a frame between layers is replaced by a
    /// synchronous loop (timing rule of design 001); offset is set with SetInts. Randomness (step 4): the kernel keys its
    /// draws by (seed, dispatchIndex, patch iteration, cell); dispatchIndex counts every dispatch of the run.
    /// Step 5 fix: only free layers are generated, i.e. y = 1 (0 without a floor) up to SizeY - 2 (SizeY - 1 without a
    /// ceiling). Legacy always ran y = 1 .. SizeY - 1, regenerating the forced ceiling and leaving y = 0 empty without a floor.
    /// Collapses / PropagationSteps are not counted (GPU-side work).
    /// </summary>
    public abstract class GpuPatchSolverBase<TCell, TTile> : GpuSolverBase
        where TCell : struct where TTile : struct
    {
        private ComputeBuffer tileBuffer, cellBuffer, stateBuffer;
        private TCell[] hostCells;   // last good state
        private int kernel;

        protected GpuPatchSolverBase(ComputeShader shader) : base(shader) { }

        protected abstract TTile[] BuildTiles();
        protected abstract TCell[] BuildInitialCells();
        protected abstract int TileOf(TCell cell);
        protected virtual void SetExtraParams() { }

        protected override void Setup()
        {
            TTile[] tiles = BuildTiles();
            hostCells = BuildInitialCells();

            tileBuffer = CreateBuffer(tiles.Length, Marshal.SizeOf(typeof(TTile)));
            cellBuffer = CreateBuffer(hostCells.Length, Marshal.SizeOf(typeof(TCell)));
            stateBuffer = CreateBuffer(1, sizeof(int));
            tileBuffer.SetData(tiles);

            kernel = Shader.FindKernel("CSMain");
            Shader.SetBuffer(kernel, "tileObjects", tileBuffer);
            Shader.SetBuffer(kernel, "output", cellBuffer);
            Shader.SetBuffer(kernel, "state", stateBuffer);
            Shader.SetInt("gridDimensionsX", P.SizeX);
            Shader.SetInt("gridDimensionsY", P.SizeY);
            Shader.SetInt("gridDimensionsZ", P.SizeZ);
            Shader.SetInt("seed", unchecked((int)Seed));
            SetExtraParams();
        }

        protected override SolveStatus Run()
        {
            Stats.Attempts = 1;
            var state = new int[1];
            int groupsX = Mathf.CeilToInt(P.SizeX / 10f);
            int groupsZ = Mathf.CeilToInt(P.SizeZ / 10f);
            int firstLayer = P.HasFloor ? 1 : 0;
            int lastLayer = P.HasCeiling ? P.SizeY - 2 : P.SizeY - 1;
            if (lastLayer < firstLayer)
            {
                // Only forced layers (SizeY == 1, or floor + ceiling with SizeY == 2): nothing to generate.
                bool touching = P.HasFloor && P.HasCeiling;
                return !touching || T.IsAllowed(T.FloorTile, Direction.Above, T.CeilingTile) ? SolveStatus.Success : SolveStatus.BudgetExhausted;
            }
            int layer = firstLayer;
            int dispatchIndex = 0;

            while (true)
            {
                if (OutOfBudget(out SolveStatus stop)) return stop;

                cellBuffer.SetData(hostCells);
                stateBuffer.SetData(new int[] { 0 });
                for (int o = 0; o < 4; o++)
                {
                    Shader.SetInt("dispatchIndex", dispatchIndex++);
                    Shader.SetInts("offset", (o & 1) * 2, layer, (o >> 1) * 2);
                    Dispatch(kernel, groupsX, 1, groupsZ);
                }
                Sync(stateBuffer, state);

                if (state[0] != 0)
                {
                    Stats.Contradictions++;
                    Stats.LocalRetries++;
                    continue; // retry this layer from the last good state
                }

                Sync(cellBuffer, hostCells);
                if (layer < lastLayer) { layer++; continue; }
                return SolveStatus.Success;
            }
        }

        protected override int[] ReadResult()
        {
            var ids = new int[hostCells.Length];
            for (int c = 0; c < ids.Length; c++) ids[c] = TileOf(hostCells[c]);
            return ids;
        }
    }

    /// <summary>GPU-Patch-List: legacy WaveFunction3DGPU + WFC_shader.compute (fixed int[50] option lists).</summary>
    public sealed class GpuPatchListSolver : GpuPatchSolverBase<Cell3DStruct, Tile3DStruct>
    {
        public override string Name => "GPU-Patch-List";
        private const int Max = WFCStructs.MAX_NEIGHBOURS;

        public GpuPatchListSolver(ComputeShader shader) : base(shader) { }

        protected override void SetExtraParams() => Shader.SetInt("totalTiles", T.TileCount);

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (problem.Tables.TileCount > Max) { reason = $"{problem.Tables.TileCount} tiles > {Max} (fixed-size option arrays)"; return false; }
            return base.CanSolve(problem, out reason);
        }

        protected override unsafe Tile3DStruct[] BuildTiles()
        {
            var tiles = new Tile3DStruct[T.TileCount];
            for (int i = 0; i < tiles.Length; i++)
            {
                var s = new Tile3DStruct { probability = T.Weights[i], rotation = T.Tiles[i].Rotation };
                for (int j = 0; j < Max; j++)
                {
                    s.upNeighbours[j] = -1; s.rightNeighbours[j] = -1; s.downNeighbours[j] = -1;
                    s.leftNeighbours[j] = -1; s.aboveNeighbors[j] = -1; s.belowNeighbours[j] = -1;
                }
                Copy(T.Allowed(Direction.Up, i), s.upNeighbours);
                Copy(T.Allowed(Direction.Right, i), s.rightNeighbours);
                Copy(T.Allowed(Direction.Down, i), s.downNeighbours);
                Copy(T.Allowed(Direction.Left, i), s.leftNeighbours);
                Copy(T.Allowed(Direction.Above, i), s.aboveNeighbors);
                Copy(T.Allowed(Direction.Below, i), s.belowNeighbours);
                tiles[i] = s;
            }
            return tiles;
        }

        private static unsafe void Copy(int[] src, int* dst)
        {
            for (int j = 0; j < src.Length; j++) dst[j] = src[j];
        }

        protected override unsafe Cell3DStruct[] BuildInitialCells()
        {
            var cells = new Cell3DStruct[P.CellCount];
            for (int c = 0; c < cells.Length; c++)
            {
                var s = new Cell3DStruct { colapsed = 0, entropy = T.TileCount };
                // Options 0..n-1, unused slots -1 (step 5 fix: legacy left them at 0, i.e. repeated tile 0).
                for (int j = 0; j < Max; j++) s.tileOptions[j] = j < T.TileCount ? j : -1;
                int f = P.ForcedTile(c);
                if (f >= 0)
                {
                    s.colapsed = 1;
                    s.entropy = 1;
                    for (int j = 1; j < Max; j++) s.tileOptions[j] = -1;
                    s.tileOptions[0] = f;
                }
                cells[c] = s;
            }
            return cells;
        }

        protected override unsafe int TileOf(Cell3DStruct cell) => cell.colapsed == 1 ? cell.tileOptions[0] : -1;
    }

    /// <summary>Shared bitmask struct building for GPU-Patch-Bitmask and GPU-Patch-AC3-Bitmask.</summary>
    public abstract class GpuPatchBitmaskSolverBase : GpuPatchSolverBase<Cell3DStructBitmask, Tile3DStructBitmask>
    {
        protected GpuPatchBitmaskSolverBase(ComputeShader shader) : base(shader) { }

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (!problem.Tables.SupportsMask64) { reason = $"{problem.Tables.TileCount} tiles > 64"; return false; }
            return base.CanSolve(problem, out reason);
        }

        protected override Tile3DStructBitmask[] BuildTiles() => GpuBitmaskStructs.Tiles(T);
        protected override Cell3DStructBitmask[] BuildInitialCells() => GpuBitmaskStructs.Cells(P);
        protected override int TileOf(Cell3DStructBitmask cell) => cell.collapsed == 1 ? cell.selectedTile : -1;
        protected override void SetExtraParams() => Shader.SetInt("totalTiles", T.TileCount);
    }

    /// <summary>GPU-Patch-Bitmask: legacy WaveFunction3DGPUBitmask + WFC_shaderBitmask.compute.</summary>
    public sealed class GpuPatchBitmaskSolver : GpuPatchBitmaskSolverBase
    {
        public override string Name => "GPU-Patch-Bitmask";
        public GpuPatchBitmaskSolver(ComputeShader shader) : base(shader) { }
    }

    /// <summary>GPU-Patch-AC3-Bitmask: legacy WaveFunction3DGPUAC3Bitmask + WFC_shaderAC3Bitmask.compute.</summary>
    public sealed class GpuPatchAc3BitmaskSolver : GpuPatchBitmaskSolverBase
    {
        public override string Name => "GPU-Patch-AC3-Bitmask";
        public GpuPatchAc3BitmaskSolver(ComputeShader shader) : base(shader) { }
    }

    /// <summary>Bitmask struct construction shared by the bitmask GPU variants (same content as the legacy drivers).</summary>
    internal static class GpuBitmaskStructs
    {
        public static Tile3DStructBitmask[] Tiles(TileTables t)
        {
            var tiles = new Tile3DStructBitmask[t.TileCount];
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new Tile3DStructBitmask
                {
                    probability = t.Weights[i],
                    rotation = t.Tiles[i].Rotation,
                    validUp = Split(t.AllowedMask(Direction.Up, i)),
                    validDown = Split(t.AllowedMask(Direction.Down, i)),
                    validRight = Split(t.AllowedMask(Direction.Right, i)),
                    validLeft = Split(t.AllowedMask(Direction.Left, i)),
                    validAbove = Split(t.AllowedMask(Direction.Above, i)),
                    validBelow = Split(t.AllowedMask(Direction.Below, i)),
                };
            }
            return tiles;
        }

        public static Cell3DStructBitmask[] Cells(WfcProblem p)
        {
            var full = Split(p.Tables.InitialDomainMask);
            var cells = new Cell3DStructBitmask[p.CellCount];
            for (int c = 0; c < cells.Length; c++)
            {
                int f = p.ForcedTile(c);
                cells[c] = f >= 0
                    ? new Cell3DStructBitmask { collapsed = 1, entropy = 1, possibleMask = Split(1UL << f), selectedTile = f }
                    : new Cell3DStructBitmask { collapsed = 0, entropy = (uint)p.Tables.TileCount, possibleMask = full, selectedTile = -1 };
            }
            return cells;
        }

        private static WFCStructs.Uint2 Split(ulong mask) => new WFCStructs.Uint2((uint)mask, (uint)(mask >> 32));
    }
}
