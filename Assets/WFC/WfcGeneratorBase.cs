using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using WFC.Core;
using Tile3D = WFC3DMapGenerator.Tile3D;
using Tileset = WFC3DMapGenerator.Tileset;

/// <summary>
/// Scene front-end shared by all WFC variants: builds the tile tables, runs the variant's solver,
/// validates the result and instantiates it. The solver call is the only timed part; validation and
/// instantiation happen afterwards (design 001). Each legacy component subclasses this and only picks a solver.
/// Field names match the legacy components so existing scene data keeps working.
/// </summary>
public abstract class WfcGeneratorBase : MonoBehaviour
{
    [Header("Grid Dimensions")]
    [SerializeField] protected int dimensionsX = 10;
    [SerializeField] protected int dimensionsZ = 10;
    [SerializeField] protected int dimensionsY = 5;

    [Header("Core Tiles")]
    [FormerlySerializedAs("solidTile")]
    [SerializeField] protected Tile3D floorTile;
    [SerializeField] protected Tile3D emptyTile;

    [Header("Assets")]
    [SerializeField] protected Tileset tileset;

    [Header("Run")]
    [Tooltip("Use a new random seed on every generation. Disable to reproduce a run with 'seed'.")]
    [SerializeField] protected bool randomSeed = true;
    [SerializeField] protected uint seed = 1;
    [SerializeField] protected float maxSeconds = 120f;
    [SerializeField] protected int maxAttempts = 1000;
    [Tooltip("Do not instantiate the floor (SOLID) and ceiling (EMPTY) tiles.")]
    [SerializeField] protected bool skipBoundaryTiles = true;
    [SerializeField] protected bool generateOnPlay = false;

    public WfcResult LastResult { get; private set; }
    public ValidationReport LastValidation { get; private set; }
    public uint LastSeed { get; private set; }

    protected abstract IWfcSolver CreateSolver();

    protected virtual void Start()
    {
        if (Application.isPlaying && generateOnPlay) StartGeneration();
    }

    public void StartGeneration()
    {
        if (tileset == null || tileset.tiles == null || tileset.tiles.Count == 0)
        {
            Debug.LogError($"{name}: assign a Tileset.", this);
            return;
        }

        TileTables tables = TileTables.Build(tileset, floorTile, emptyTile);
        var problem = new WfcProblem(tables, dimensionsX, dimensionsY, dimensionsZ);
        LastSeed = randomSeed ? (uint)Random.Range(1, int.MaxValue) : seed;
        if (randomSeed) seed = LastSeed;
        var budget = new SolveBudget { MaxSeconds = maxSeconds, MaxAttempts = maxAttempts };

        using (IWfcSolver solver = CreateSolver())
        {
            LastResult = solver.Solve(problem, LastSeed, budget);
            LastValidation = LastResult.TileIds != null ? WfcValidator.Validate(problem, LastResult.TileIds) : null;

            RunStats s = LastResult.Stats;
            string msg = $"[{solver.Name}] {problem} seed={LastSeed}: {LastResult.Status} in {s.TotalMs:F1} ms " +
                         $"(setup {s.SetupMs:F1}, solve {s.SolveMs:F1}, readback {s.ReadbackMs:F1}); attempts={s.Attempts}, " +
                         $"retries={s.LocalRetries}, collapses={s.Collapses}, propagation={s.PropagationSteps}" +
                         (LastResult.Message != null ? $" — {LastResult.Message}" : "") +
                         (LastValidation != null ? $"\nValidation: {LastValidation}" : "");
            if (LastResult.Success && LastValidation != null && LastValidation.IsValid) Debug.Log(msg, this);
            else Debug.LogWarning(msg, this);
        }

        ClearHierarchy();
        if (LastResult.TileIds != null)
        {
            var skip = new HashSet<int>();
            if (skipBoundaryTiles)
            {
                if (tables.FloorTile >= 0) skip.Add(tables.FloorTile);
                if (tables.CeilingTile >= 0) skip.Add(tables.CeilingTile);
            }
            MapPresenter.Present(problem, LastResult.TileIds, tileset.tileSize, transform, skip);
        }
    }

    public void Regenerate() => StartGeneration();

    /// <summary>Solvers run synchronously; kept for the legacy editor buttons.</summary>
    public virtual void StopGeneration() { }

    public void ClearGeneration() => ClearHierarchy();

    public void ClearHierarchy()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            GameObject child = transform.GetChild(i).gameObject;
            if (Application.isPlaying) Destroy(child);
            else DestroyImmediate(child);
        }
    }
}
