using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Friendslop > Maps > Replace End Points With Flags (2026-12-17): swaps the placeholder end point (player_end_point.glb,
    /// a floating disc) in each map prefab for the end flag (Assets/Maps/end_flag.glb - a black pole with a red "END"
    /// pennant, made by Claude):
    ///   - standing on the floor under the old disc's middle (found by casting down onto the map's meshes; the disc's cell
    ///     floor if nothing is hit), straight up;
    ///   - turned about Y only (X and Z rotation 0) so the pennant's front - the side with "END" reading left to right, the
    ///     pennant pointing to the right - faces the nearest spawn point (player_spawn_point...);
    ///   - named "player_end_point", so it still becomes the map's PlayerEndPoint at runtime (which sees its "pole" child
    ///     and builds the flag's colliders and triggers).
    /// Safe to run again: a map that already has the flag is left alone. Close the map prefabs first (one open in Prefab
    /// Mode is skipped). The Console lists each flag's position and Y rotation.
    /// </summary>
    public static class EndFlagSetup
    {
        public const string FlagPath = "Assets/Maps/end_flag.glb";

        /// <summary>The maps with an end point: the three maps, and the two Practice Challenge maps.</summary>
        public static readonly string[] MapPrefabPaths =
        {
            "Assets/Core/Prefabs/Maps/DinosaurZoo.prefab",
            "Assets/Core/Prefabs/Maps/NinjaPirateTower.prefab",
            "Assets/Core/Prefabs/Maps/LastStop.prefab",
            "Assets/Core/Prefabs/Maps/Practice16.prefab",
            "Assets/Core/Prefabs/Maps/Practice32.prefab",
        };

        private const string SpawnPrefix = "player_spawn_point";

        /// <summary>How far below the old disc to look for the floor (metres) - it floated about 0.85 m above it.</summary>
        private const float FloorSearchDepth = 3f;

        [MenuItem("Friendslop/Maps/Replace End Points With Flags")]
        public static void ReplaceAll()
        {
            var flag = AssetDatabase.LoadAssetAtPath<GameObject>(FlagPath);
            if (flag == null)
            {
                EditorUtility.DisplayDialog("Replace End Points With Flags", $"Couldn't load {FlagPath}.", "OK");
                return;
            }

            var report = new StringBuilder();
            int total = 0;
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            foreach (string path in MapPrefabPaths)
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
                {
                    report.AppendLine($"{path}: not found - skipped.");
                    continue;
                }
                if (stage != null && stage.assetPath == path)
                {
                    report.AppendLine($"{path}: open in Prefab Mode - close it and run this again.");
                    continue;
                }

                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    int replaced = ReplaceIn(root, flag, report, System.IO.Path.GetFileNameWithoutExtension(path));
                    if (replaced > 0) PrefabUtility.SaveAsPrefabAsset(root, path);
                    total += replaced;
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }

            Debug.Log("[EndFlagSetup] Replace End Points With Flags:\n" + report);
            EditorUtility.DisplayDialog("Replace End Points With Flags",
                total > 0 ? $"Put {total} end flag(s) in. Details are in the Console." : "Nothing to replace. Details are in the Console.", "OK");
        }

        private static int ReplaceIn(GameObject root, GameObject flagAsset, StringBuilder report, string mapName)
        {
            var ends = new List<Transform>();
            var spawns = new List<Transform>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith(PlayerEndPoint.NamePrefix, System.StringComparison.OrdinalIgnoreCase))
                {
                    if (HasNamedAncestor(t, PlayerEndPoint.NamePrefix)) continue; // part of one
                    if (HasChild(t, PlayerEndPoint.PoleName))
                    {
                        report.AppendLine($"{mapName}: already has the end flag ({t.name}) - left alone.");
                        continue;
                    }
                    ends.Add(t);
                }
                else if (t.name.StartsWith(SpawnPrefix, System.StringComparison.OrdinalIgnoreCase))
                {
                    spawns.Add(t);
                }
            }
            if (ends.Count == 0) return 0;

            MeshFilter[] meshes = root.GetComponentsInChildren<MeshFilter>(true);
            int replaced = 0;
            foreach (Transform end in ends)
            {
                Vector3 foot = FloorUnder(end, meshes, ends, spawns);

                float yaw = 0f;
                string facing = "no spawn point found - Y rotation 0";
                Transform nearest = null;
                float best = float.MaxValue;
                foreach (Transform spawn in spawns)
                {
                    float d = (TileMiddle(spawn) - foot).sqrMagnitude;
                    if (d < best) { best = d; nearest = spawn; }
                }
                if (nearest != null)
                {
                    Vector3 to = TileMiddle(nearest) - foot;
                    to.y = 0f;
                    if (to.sqrMagnitude > 0.01f)
                    {
                        // The pennant's front (the readable side) is the flag's +Z: turn that towards the spawn point.
                        yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
                        yaw = Mathf.Round(yaw * 10f) / 10f;
                        if (yaw < 0f) yaw += 360f;
                        facing = $"facing {nearest.name} at {Round(TileMiddle(nearest))}";
                    }
                }

                Transform parent = end.parent;
                var flag = (GameObject)PrefabUtility.InstantiatePrefab(flagAsset, parent);
                flag.name = PlayerEndPoint.NamePrefix;
                flag.transform.SetSiblingIndex(end.GetSiblingIndex());
                flag.transform.SetPositionAndRotation(foot, Quaternion.Euler(0f, yaw, 0f));
                Vector3 parentScale = parent != null ? parent.lossyScale : Vector3.one;
                flag.transform.localScale = new Vector3(1f / NonZero(parentScale.x), 1f / NonZero(parentScale.y), 1f / NonZero(parentScale.z));
                foreach (Transform t in flag.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = end.gameObject.layer;
                GameObjectUtility.SetStaticEditorFlags(flag, GameObjectUtility.GetStaticEditorFlags(end.gameObject));

                report.AppendLine($"{mapName}: {end.name} -> end flag at {Round(foot)}, Y rotation {yaw:0.#} ({facing}).");
                Object.DestroyImmediate(end.gameObject);
                replaced++;
            }
            return replaced;
        }

        /// <summary>The middle of a Total Editor tile (its mesh's middle), in world space.</summary>
        private static Vector3 TileMiddle(Transform tile)
        {
            var filter = tile.GetComponentInChildren<MeshFilter>(true);
            if (filter == null || filter.sharedMesh == null) return tile.position;
            return filter.transform.TransformPoint(filter.sharedMesh.bounds.center);
        }

        /// <summary>
        /// The floor under the old end point's middle: the highest map surface within <see cref="FloorSearchDepth"/> below
        /// the disc (the disc and the spawn tiles themselves don't count). Nothing found: the bottom of the disc's cell
        /// (1 m below its middle - the disc floated in the middle of its 2 m cell).
        /// </summary>
        private static Vector3 FloorUnder(Transform end, MeshFilter[] meshes, List<Transform> ends, List<Transform> spawns)
        {
            Vector3 middle = TileMiddle(end);
            Vector3 origin = middle + Vector3.up * 0.05f;
            float bestY = float.NegativeInfinity;
            foreach (MeshFilter filter in meshes)
            {
                if (filter == null || filter.sharedMesh == null) continue;
                if (IsUnder(filter.transform, ends) || IsUnder(filter.transform, spawns)) continue;
                var renderer = filter.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled) continue;
                Bounds wb = renderer.bounds;
                if (origin.x < wb.min.x || origin.x > wb.max.x || origin.z < wb.min.z || origin.z > wb.max.z) continue;
                if (wb.min.y > origin.y || wb.max.y < origin.y - FloorSearchDepth) continue;
                if (RaycastDown(filter, origin, FloorSearchDepth, out float y) && y > bestY) bestY = y;
            }
            return float.IsNegativeInfinity(bestY) ? new Vector3(middle.x, middle.y - 1f, middle.z) : new Vector3(middle.x, bestY, middle.z);
        }

        private static bool IsUnder(Transform t, List<Transform> roots)
        {
            foreach (Transform r in roots) if (t == r || t.IsChildOf(r)) return true;
            return false;
        }

        /// <summary>Straight down from <paramref name="origin"/> onto <paramref name="filter"/>'s triangles: the highest hit's world height.</summary>
        private static bool RaycastDown(MeshFilter filter, Vector3 origin, float maxDistance, out float hitY)
        {
            hitY = float.NegativeInfinity;
            Mesh mesh = filter.sharedMesh;
            if (!mesh.isReadable) return false;
            Transform tr = filter.transform;
            Vector3 o = tr.InverseTransformPoint(origin);
            Vector3 d = tr.InverseTransformVector(Vector3.down);
            Vector3[] v = mesh.vertices;
            bool any = false;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                int[] tris = mesh.GetTriangles(sub);
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    if (!Intersect(o, d, v[tris[i]], v[tris[i + 1]], v[tris[i + 2]], out float t) || t < 0f) continue;
                    Vector3 world = tr.TransformPoint(o + d * t);
                    if (origin.y - world.y > maxDistance) continue;
                    if (world.y > hitY) { hitY = world.y; any = true; }
                }
            }
            return any;
        }

        /// <summary>Möller-Trumbore, both sides.</summary>
        private static bool Intersect(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0f;
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-9f) return false;
            float inv = 1f / det;
            Vector3 s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, e1);
            float w = Vector3.Dot(d, q) * inv;
            if (w < 0f || u + w > 1f) return false;
            t = Vector3.Dot(e2, q) * inv;
            return true;
        }

        private static bool HasChild(Transform t, string childName)
        {
            foreach (Transform c in t.GetComponentsInChildren<Transform>(true))
            {
                if (c != t && string.Equals(c.name, childName, System.StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool HasNamedAncestor(Transform t, string prefix)
        {
            for (Transform p = t.parent; p != null; p = p.parent)
            {
                if (p.name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static float NonZero(float v) => Mathf.Abs(v) < 0.0001f ? 1f : v;

        private static string Round(Vector3 v) => $"({v.x:0.##}, {v.y:0.##}, {v.z:0.##})";
    }
}
