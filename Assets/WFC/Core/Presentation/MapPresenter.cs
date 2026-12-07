using System.Collections.Generic;
using UnityEngine;

namespace WFC.Core
{
    /// <summary>
    /// Turns a solved tile array into scene objects. Never part of a timed region (design 001).
    /// Rotated variants instantiate their original prefab and apply the variant rotation.
    /// </summary>
    public static class MapPresenter
    {
        public const string RootName = "WFC Map";

        /// <param name="skipTiles">Tile indices not instantiated (default: none). Front-ends usually skip floor/ceiling.</param>
        public static GameObject Present(WfcProblem p, int[] tiles, float tileSize, Transform parent, ICollection<int> skipTiles = null)
        {
            var root = new GameObject(RootName);
            root.transform.SetParent(parent, false);

            for (int c = 0; c < tiles.Length; c++)
            {
                int id = tiles[c];
                if (id < 0 || id >= p.Tables.TileCount) continue;
                if (skipTiles != null && skipTiles.Contains(id)) continue;

                TileVariant v = p.Tables.Tiles[id];
                p.Coord(c, out int x, out int y, out int z);
                Vector3 local = new Vector3(x * tileSize, y * tileSize, z * tileSize);

                var tile = Object.Instantiate(v.Source, root.transform);
                Transform tr = tile.transform;
                tr.localPosition = local;
                tr.localRotation = Quaternion.identity;
                if (v.Rotation != Vector3.zero) tr.Rotate(v.Rotation, Space.Self);
                tr.localPosition += v.PositionOffset;
                tile.name = v.Name;
                tile.gameObject.SetActive(true);
            }
            return root;
        }

        /// <summary>Destroys every child of parent created by <see cref="Present"/>.</summary>
        public static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                GameObject child = parent.GetChild(i).gameObject;
                if (child.name != RootName) continue;
                if (Application.isPlaying) Object.Destroy(child);
                else Object.DestroyImmediate(child);
            }
        }
    }
}
