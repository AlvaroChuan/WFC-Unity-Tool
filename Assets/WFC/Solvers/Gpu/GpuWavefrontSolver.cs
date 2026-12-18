using System;
using System.Diagnostics;
using UnityEngine;
using WFC.Core;

namespace WFC.Solvers.Gpu
{
    /// <summary>
    /// GPU-Wavefront-AC3 (WavefrontAc3.compute, persistent form; ADR-011): the whole solve loop runs inside one thread
    /// group, synchronised with group barriers, so a solve costs one dispatch and one host sync in the common case.
    /// The kernel yields after collapseLimit collapses (the limit adapts so a dispatch stays near TargetDispatchMs,
    /// well below the driver watchdog) and after a contradiction (the host starts a new attempt: full restart).
    /// Same decisions as the removed multi-dispatch version (commit 73d969a; selection key, tie-break, tile choice, RNG keys), hence same maps.
    /// </summary>
    public sealed class GpuWavefrontSolver : GpuSolverBase
    {
        public override string Name => "GPU-Wavefront-AC3";

        private const double TargetDispatchMs = 30;
        private const int StatusYielded = 0, StatusSuccess = 1, StatusContradiction = 2;

        private ComputeBuffer allowed, weights, initMasks, initChosen, masks, chosen, stamp, queue, state;
        private int kSolve;
        private int collapseLimit = 1024;

        public GpuWavefrontSolver(ComputeShader shader) : base(shader) { }

        /// <summary>Profiling counters of the last solve: propagation levels (3 group barriers each) and the largest level.</summary>
        public long LastPropagationLevels { get; private set; }
        public long LastPeakQueue { get; private set; }

        public override bool CanSolve(WfcProblem problem, out string reason)
        {
            if (!problem.Tables.SupportsMask64) { reason = $"{problem.Tables.TileCount} tiles > 64"; return false; }
            if (!base.CanSolve(problem, out reason)) return false;
            // A kernel that failed to compile dispatches as a no-op: refuse instead of spinning until the budget ends.
            if (!Shader.HasKernel("Kernel_Solve") || !Shader.IsSupported(Shader.FindKernel("Kernel_Solve")))
            {
                reason = "Kernel_Solve is not supported on this device (shader compile error?).";
                return false;
            }
            return true;
        }

        protected override void Setup()
        {
            int n = P.CellCount, tc = T.TileCount;
            var table = new uint[tc * 6 * 2];
            for (int t = 0; t < tc; t++)
                for (int d = 0; d < 6; d++)
                {
                    ulong m = T.AllowedMask((Direction)d, t);
                    table[(t * 6 + d) * 2] = (uint)m;
                    table[(t * 6 + d) * 2 + 1] = (uint)(m >> 32);
                }
            var cellMasks = new uint[n * 2];
            var cellChosen = new int[n];
            ulong full = T.InitialDomainMask;
            for (int c = 0; c < n; c++)
            {
                int f = P.ForcedTile(c);
                ulong m = f >= 0 ? 1UL << f : full;
                cellMasks[c * 2] = (uint)m;
                cellMasks[c * 2 + 1] = (uint)(m >> 32);
                cellChosen[c] = f;
            }

            allowed = CreateBuffer(tc * 6, sizeof(uint) * 2);
            weights = CreateBuffer(tc, sizeof(int));
            initMasks = CreateBuffer(n, sizeof(uint) * 2);
            initChosen = CreateBuffer(n, sizeof(int));
            masks = CreateBuffer(n, sizeof(uint) * 2);
            chosen = CreateBuffer(n, sizeof(int));
            stamp = CreateBuffer(n, sizeof(uint));
            queue = CreateBuffer(n * 2, sizeof(uint));
            state = CreateBuffer(8, sizeof(uint));

            allowed.SetData(table);
            weights.SetData(T.Weights);
            initMasks.SetData(cellMasks);
            initChosen.SetData(cellChosen);
            state.SetData(new uint[8]);

            kSolve = Shader.FindKernel("Kernel_Solve");
            Shader.SetBuffer(kSolve, "AllowedTable", allowed);
            Shader.SetBuffer(kSolve, "TileWeights", weights);
            Shader.SetBuffer(kSolve, "InitMasks", initMasks);
            Shader.SetBuffer(kSolve, "InitChosen", initChosen);
            Shader.SetBuffer(kSolve, "Masks", masks);
            Shader.SetBuffer(kSolve, "Chosen", chosen);
            Shader.SetBuffer(kSolve, "Stamp", stamp);
            Shader.SetBuffer(kSolve, "Queue", queue);
            Shader.SetBuffer(kSolve, "State", state);

            Shader.SetInt("totalTiles", tc);
            Shader.SetInt("totalCells", n);
            Shader.SetInt("gridDimensionsX", P.SizeX);
            Shader.SetInt("gridDimensionsY", P.SizeY);
            Shader.SetInt("gridDimensionsZ", P.SizeZ);
            Shader.SetInt("seed", unchecked((int)Seed));
        }

        protected override SolveStatus Run()
        {
            var st = new uint[8];
            uint lastSelection = 0;
            while (true) // attempts
            {
                if (OutOfBudget(out SolveStatus stop)) return stop;
                Stats.Attempts++;
                bool start = true;
                while (true) // dispatches of this attempt
                {
                    Shader.SetInt("startAttempt", start ? 1 : 0);
                    Shader.SetInt("collapseLimit", collapseLimit);
                    start = false;

                    var clock = Stopwatch.StartNew();
                    Dispatch(kSolve, 1, 1, 1);
                    Sync(state, st);
                    double ms = clock.Elapsed.TotalMilliseconds;

                    Stats.Collapses = st[2];
                    Stats.PropagationSteps = st[3];
                    LastPropagationLevels = st[5];
                    LastPeakQueue = st[6];
                    if (st[0] == StatusSuccess) return SolveStatus.Success;
                    if (st[0] == StatusContradiction) { Stats.Contradictions++; break; }

                    // Yielded: the kernel must have made at least one selection, or it did not run.
                    if (st[1] == lastSelection) throw new InvalidOperationException($"{Name}: dispatch made no progress.");
                    lastSelection = st[1];
                    // Keep the next dispatch near the target duration.
                    double scale = TargetDispatchMs / Math.Max(ms, 0.1);
                    collapseLimit = (int)Math.Max(16, Math.Min(1 << 20, collapseLimit * Math.Min(scale, 4.0)));
                    if (OutOfBudget(out stop)) return stop;
                }
            }
        }

        protected override int[] ReadResult()
        {
            var ids = new int[P.CellCount];
            chosen.GetData(ids);
            return ids;
        }
    }
}
