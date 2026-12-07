using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using WFC.Core;
using WFC3DMapGenerator;
using Object = UnityEngine.Object;

namespace WFC.Core.Tests
{
    public class TileTablesTests
    {
        static IEnumerable<string> TilesetNames() =>
            Resources.LoadAll<Tileset>("Tilesets").Select(t => t.name).OrderBy(n => n);

        static Tileset Load(string name) => Resources.Load<Tileset>("Tilesets/" + name);

        // ------------------------------------------------------------------ parity with the legacy implementation

        [TestCaseSource(nameof(TilesetNames))]
        public void MatchesLegacyPreprocessing(string tilesetName)
        {
            Tileset tileset = Load(tilesetName);
            TileTables tables = TileTables.Build(tileset);

            var created = new List<GameObject>();
            try
            {
                // Run the legacy code on scene copies so the prefab assets are not touched.
                Tile3D[] legacy = tileset.tiles.Select(t =>
                {
                    Tile3D copy = Object.Instantiate(t);
                    copy.name = t.gameObject.name;
                    created.Add(copy.gameObject);
                    return copy;
                }).ToArray();

                LegacyPreprocessing.ClearNeighbours(legacy);
                LegacyPreprocessing.CreateRemainingCells(ref legacy, created);
                LegacyPreprocessing.DefineNeighbourTiles(legacy, legacy);

                Assert.AreEqual(legacy.Length, tables.TileCount, "tile count");
                for (int i = 0; i < legacy.Length; i++)
                {
                    TileVariant v = tables.Tiles[i];
                    Assert.AreEqual(legacy[i].gameObject.name, v.Name, $"name of tile {i}");
                    Assert.AreEqual(legacy[i].rotation, v.Rotation, $"rotation of {v.Name}");
                    Assert.AreEqual(legacy[i].positionOffset, v.PositionOffset, $"offset of {v.Name}");
                    Assert.AreEqual(legacy[i].probability, v.Weight, $"weight of {v.Name}");

                    AssertSame(legacy, legacy[i].upNeighbours, tables.Allowed(Direction.Up, i), v.Name, "Up");
                    AssertSame(legacy, legacy[i].downNeighbours, tables.Allowed(Direction.Down, i), v.Name, "Down");
                    AssertSame(legacy, legacy[i].rightNeighbours, tables.Allowed(Direction.Right, i), v.Name, "Right");
                    AssertSame(legacy, legacy[i].leftNeighbours, tables.Allowed(Direction.Left, i), v.Name, "Left");
                    AssertSame(legacy, legacy[i].aboveNeighbours, tables.Allowed(Direction.Above, i), v.Name, "Above");
                    AssertSame(legacy, legacy[i].belowNeighbours, tables.Allowed(Direction.Below, i), v.Name, "Below");
                }
                Debug.Log($"[TileTables] {tilesetName}: {tables.TileCount} variants, mask64={tables.SupportsMask64}, warnings={tables.Warnings.Count}"
                          + string.Concat(tables.Warnings.Select(w => "\n  - " + w)));
            }
            finally
            {
                foreach (GameObject go in created) if (go != null) Object.DestroyImmediate(go);
            }
        }

        static void AssertSame(Tile3D[] all, List<Tile3D> legacyList, int[] actual, string tile, string dir)
        {
            int[] expected = legacyList.Select(t => Array.IndexOf(all, t)).ToArray();
            CollectionAssert.AreEqual(expected, actual, $"{tile} {dir} neighbours");
        }

        // ------------------------------------------------------------------ properties

        [TestCaseSource(nameof(TilesetNames))]
        public void AdjacencyIsSymmetric(string tilesetName)
        {
            TileTables tables = TileTables.Build(Load(tilesetName));
            for (int d = 0; d < Directions.Count; d++)
            {
                var dir = (Direction)d;
                for (int a = 0; a < tables.TileCount; a++)
                    foreach (int b in tables.Allowed(dir, a))
                        Assert.IsTrue(tables.IsAllowed(b, dir.Opposite(), a),
                            $"{tables.Tiles[a].Name} allows {tables.Tiles[b].Name} on {dir}, but not the reverse");
            }
        }

        [TestCaseSource(nameof(TilesetNames))]
        public void MasksMatchLists(string tilesetName)
        {
            TileTables tables = TileTables.Build(Load(tilesetName));
            if (!tables.SupportsMask64) Assert.Ignore($"{tables.TileCount} variants > 64");
            for (int d = 0; d < Directions.Count; d++)
                for (int a = 0; a < tables.TileCount; a++)
                {
                    ulong expected = 0;
                    foreach (int b in tables.Allowed((Direction)d, a)) expected |= 1UL << b;
                    Assert.AreEqual(expected, tables.AllowedMask((Direction)d, a));
                }
        }

        [TestCaseSource(nameof(TilesetNames))]
        public void BuildDoesNotModifyAssets(string tilesetName)
        {
            Tileset tileset = Load(tilesetName);
            string Snapshot() => string.Join("|", tileset.tiles.Select(t =>
                $"{t.upNeighbours.Count},{t.downNeighbours.Count},{t.rightNeighbours.Count},{t.leftNeighbours.Count},{t.aboveNeighbours.Count},{t.belowNeighbours.Count},{t.upSocket.socket_name},{t.aboveSocket.rotationIndex}"));
            int objectsBefore = Object.FindObjectsByType<Tile3D>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
            string before = Snapshot();

            TileTables.Build(tileset);

            Assert.AreEqual(before, Snapshot(), "prefab data changed");
            Assert.AreEqual(objectsBefore,
                Object.FindObjectsByType<Tile3D>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length,
                "Build created scene objects");
        }

        // ------------------------------------------------------------------ tile choice (ADR-006)

        static int IndexOf(TileTables t, string name) => Array.FindIndex(t.Tiles, v => v.Name == name);

        /// <summary>u in [0, 1) as the 32-bit random value ChooseWeighted takes.</summary>
        static uint U(double u) => (uint)(u * 4294967296.0);

        [Test]
        public void ZeroWeightTileIsNeverChosenWhilePositiveWeightOptionsRemain()
        {
            TileTables tables = TileTables.Build(Load("Mercum"));
            int empty = IndexOf(tables, "EMPTY"), pine = IndexOf(tables, "Pine"), pines = IndexOf(tables, "Pines");
            Assume.That(empty >= 0 && pine >= 0 && pines >= 0, "Mercum tiles renamed?");
            Assume.That(tables.Weights[empty] == 0 && tables.Weights[pine] == 1 && tables.Weights[pines] == 10);

            ulong domain = (1UL << empty) | (1UL << pine) | (1UL << pines);
            const int steps = 11000;
            var counts = new Dictionary<int, int>();
            for (int i = 0; i < steps; i++)
            {
                int t = tables.ChooseWeighted(domain, U((i + 0.5) / steps));
                counts[t] = counts.TryGetValue(t, out int c) ? c + 1 : 1;
            }
            Assert.IsFalse(counts.ContainsKey(empty), "weight-0 tile chosen");
            Assert.AreEqual(1000, counts[pine]);
            Assert.AreEqual(10000, counts[pines]);
        }

        [Test]
        public void AllZeroWeightDomainIsChosenUniformly()
        {
            TileTables tables = TileTables.Build(Load("Mercum"));
            int empty = IndexOf(tables, "EMPTY"), solid = IndexOf(tables, "SOLID");
            Assume.That(tables.Weights[empty] == 0 && tables.Weights[solid] == 0);
            ulong domain = (1UL << empty) | (1UL << solid);
            int a = 0, steps = 1000;
            for (int i = 0; i < steps; i++) if (tables.ChooseWeighted(domain, U((i + 0.5) / steps)) == empty) a++;
            Assert.AreEqual(steps / 2, a);
            Assert.AreEqual(empty, tables.ChooseWeighted(1UL << empty, U(0.99)));
        }

        [Test]
        public void EmptyDomainIsAContradiction()
        {
            TileTables tables = TileTables.Build(Load("Mercum"));
            Assert.AreEqual(-1, tables.ChooseWeighted(0UL, U(0.3)));
        }

        [TestCaseSource(nameof(TilesetNames))]
        public void InitialDomainContainsEveryTile(string tilesetName)
        {
            TileTables tables = TileTables.Build(Load(tilesetName));
            Assert.AreEqual(tables.TileCount, CountBits(tables.InitialDomainMask));
        }

        static int CountBits(ulong v) { int n = 0; for (; v != 0; v &= v - 1) n++; return n; }

        [Test]
        public void DuplicateTileIsRejected()
        {
            Tileset tileset = Load(TilesetNames().First());
            var tiles = new List<Tile3D>(tileset.tiles) { tileset.tiles[0] };
            Assert.Throws<ArgumentException>(() => TileTables.Build(tiles));
        }
    }

    /// <summary>
    /// Verbatim copy of the tileset preprocessing of tag baseline-naive (identical in all 10 variants),
    /// except CreateNewTileVariation, which skips copying the mesh and renderer (irrelevant to adjacency).
    /// Used as the reference implementation for parity tests only.
    /// </summary>
    static class LegacyPreprocessing
    {
        public static void ClearNeighbours(Tile3D[] tileArray)
        {
            foreach (Tile3D tile in tileArray)
            {
                tile.upNeighbours.Clear();
                tile.rightNeighbours.Clear();
                tile.downNeighbours.Clear();
                tile.leftNeighbours.Clear();
                tile.aboveNeighbours.Clear();
                tile.belowNeighbours.Clear();
            }
        }

        static Tile3D CreateNewTileVariation(Tile3D tile, string nameVariation, List<GameObject> created)
        {
            string name = tile.gameObject.name + nameVariation;
            GameObject newTile = new GameObject(name);
            created.Add(newTile);
            newTile.SetActive(false);
            Tile3D tileRotated = newTile.AddComponent<Tile3D>();
            tileRotated.tileType = tile.tileType;
            tileRotated.probability = tile.probability;
            tileRotated.positionOffset = tile.positionOffset;
            return tileRotated;
        }

        public static void CreateRemainingCells(ref Tile3D[] tileArray, List<GameObject> created)
        {
            List<Tile3D> newTiles = new List<Tile3D>();
            foreach (Tile3D tile in tileArray)
            {
                if (tile.rotateRight)
                {
                    Tile3D tileRotated = CreateNewTileVariation(tile, "_RotateRight", created);
                    RotateBorders90(tile, tileRotated);
                    tileRotated.rotation = new Vector3(0f, 90f, 0f);
                    newTiles.Add(tileRotated);
                }
                if (tile.rotate180)
                {
                    Tile3D tileRotated = CreateNewTileVariation(tile, "_Rotate180", created);
                    RotateBorders180(tile, tileRotated);
                    tileRotated.rotation = new Vector3(0f, 180f, 0f);
                    newTiles.Add(tileRotated);
                }
                if (tile.rotateLeft)
                {
                    Tile3D tileRotated = CreateNewTileVariation(tile, "_RotateLeft", created);
                    RotateBorders270(tile, tileRotated);
                    tileRotated.rotation = new Vector3(0f, 270f, 0f);
                    newTiles.Add(tileRotated);
                }
            }
            if (newTiles.Count != 0) tileArray = tileArray.Concat(newTiles).ToArray();
        }

        static void RotateBorders90(Tile3D originalTile, Tile3D tileRotated)
        {
            tileRotated.rightSocket = originalTile.upSocket;
            tileRotated.leftSocket = originalTile.downSocket;
            tileRotated.upSocket = originalTile.leftSocket;
            tileRotated.downSocket = originalTile.rightSocket;
            tileRotated.aboveSocket = originalTile.aboveSocket;
            tileRotated.aboveSocket.rotationIndex = 90;
            tileRotated.belowSocket = originalTile.belowSocket;
            tileRotated.belowSocket.rotationIndex = 90;
            tileRotated.excludedNeighboursRight = originalTile.excludedNeighboursUp;
            tileRotated.excludedNeighboursLeft = originalTile.excludedNeighboursDown;
            tileRotated.excludedNeighboursUp = originalTile.excludedNeighboursLeft;
            tileRotated.excludedNeighboursDown = originalTile.excludedNeighboursRight;
        }

        static void RotateBorders180(Tile3D originalTile, Tile3D tileRotated)
        {
            tileRotated.rightSocket = originalTile.leftSocket;
            tileRotated.leftSocket = originalTile.rightSocket;
            tileRotated.upSocket = originalTile.downSocket;
            tileRotated.downSocket = originalTile.upSocket;
            tileRotated.aboveSocket = originalTile.aboveSocket;
            tileRotated.aboveSocket.rotationIndex = 180;
            tileRotated.belowSocket = originalTile.belowSocket;
            tileRotated.belowSocket.rotationIndex = 180;
            tileRotated.excludedNeighboursLeft = originalTile.excludedNeighboursRight;
            tileRotated.excludedNeighboursRight = originalTile.excludedNeighboursLeft;
            tileRotated.excludedNeighboursUp = originalTile.excludedNeighboursDown;
            tileRotated.excludedNeighboursDown = originalTile.excludedNeighboursUp;
        }

        static void RotateBorders270(Tile3D originalTile, Tile3D tileRotated)
        {
            tileRotated.rightSocket = originalTile.downSocket;
            tileRotated.leftSocket = originalTile.upSocket;
            tileRotated.upSocket = originalTile.rightSocket;
            tileRotated.downSocket = originalTile.leftSocket;
            tileRotated.aboveSocket = originalTile.aboveSocket;
            tileRotated.aboveSocket.rotationIndex = 270;
            tileRotated.belowSocket = originalTile.belowSocket;
            tileRotated.belowSocket.rotationIndex = 270;
            tileRotated.excludedNeighboursRight = originalTile.excludedNeighboursDown;
            tileRotated.excludedNeighboursLeft = originalTile.excludedNeighboursUp;
            tileRotated.excludedNeighboursUp = originalTile.excludedNeighboursRight;
            tileRotated.excludedNeighboursDown = originalTile.excludedNeighboursLeft;
        }

        public static void DefineNeighbourTiles(Tile3D[] tileArray, Tile3D[] otherTileArray)
        {
            foreach (Tile3D tile in tileArray)
            {
                foreach (Tile3D otherTile in otherTileArray)
                {
                    if (otherTile.downSocket.socket_name == tile.upSocket.socket_name && !tile.excludedNeighboursUp.Contains(otherTile.tileType) && !otherTile.excludedNeighboursDown.Contains(tile.tileType))
                    {
                        if (tile.upSocket.isSymmetric || otherTile.downSocket.isSymmetric || (otherTile.downSocket.isFlipped && !tile.upSocket.isFlipped) || (!otherTile.downSocket.isFlipped && tile.upSocket.isFlipped))
                            tile.upNeighbours.Add(otherTile);
                    }
                    if (otherTile.upSocket.socket_name == tile.downSocket.socket_name && !tile.excludedNeighboursDown.Contains(otherTile.tileType) && !otherTile.excludedNeighboursUp.Contains(tile.tileType))
                    {
                        if (otherTile.upSocket.isSymmetric || tile.downSocket.isSymmetric || (otherTile.upSocket.isFlipped && !tile.downSocket.isFlipped) || (!otherTile.upSocket.isFlipped && tile.downSocket.isFlipped))
                            tile.downNeighbours.Add(otherTile);
                    }
                    if (otherTile.leftSocket.socket_name == tile.rightSocket.socket_name && !tile.excludedNeighboursRight.Contains(otherTile.tileType) && !otherTile.excludedNeighboursLeft.Contains(tile.tileType))
                    {
                        if (otherTile.leftSocket.isSymmetric || tile.rightSocket.isSymmetric || (otherTile.leftSocket.isFlipped && !tile.rightSocket.isFlipped) || (!otherTile.leftSocket.isFlipped && tile.rightSocket.isFlipped))
                            tile.rightNeighbours.Add(otherTile);
                    }
                    if (otherTile.rightSocket.socket_name == tile.leftSocket.socket_name && !tile.excludedNeighboursLeft.Contains(otherTile.tileType) && !otherTile.excludedNeighboursRight.Contains(tile.tileType))
                    {
                        if (otherTile.rightSocket.isSymmetric || tile.leftSocket.isSymmetric || (otherTile.rightSocket.isFlipped && !tile.leftSocket.isFlipped) || (!otherTile.rightSocket.isFlipped && tile.leftSocket.isFlipped))
                            tile.leftNeighbours.Add(otherTile);
                    }
                    if (otherTile.belowSocket.socket_name == tile.aboveSocket.socket_name)
                    {
                        if ((otherTile.belowSocket.rotationallyInvariant || tile.aboveSocket.rotationallyInvariant) || (otherTile.belowSocket.rotationIndex == tile.aboveSocket.rotationIndex))
                            tile.aboveNeighbours.Add(otherTile);
                    }
                    if (otherTile.aboveSocket.socket_name == tile.belowSocket.socket_name)
                    {
                        if ((otherTile.aboveSocket.rotationallyInvariant || tile.belowSocket.rotationallyInvariant) || (otherTile.aboveSocket.rotationIndex == tile.belowSocket.rotationIndex))
                            tile.belowNeighbours.Add(otherTile);
                    }
                }
            }
        }
    }
}
