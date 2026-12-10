using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Friendslop > Challenges > Place Pieces At Entities (2026-12-10, for Challenge 32.21's boardwalk): goes through every
    /// challenge prefab and, where a Total Editor glb in it has these entities, puts the real pieces there:
    ///   - <c>collapseblock</c> - a collapse_block.glb on that block;
    ///   - <c>dashpanelup</c> / <c>dashpaneldown</c> / <c>dashpanelleft</c> / <c>dashpanelright</c> - dash panels whose
    ///     arrows point that way as seen from above in Total Editor (up = toward z 0, the finish; left = toward x 0).
    ///     Entities with the same direction are paired into dash_panel_2x2s (2 x 2 squares); any left over get a
    ///     dash_panel_1x1 each.
    /// Each piece's top sits half a block above the bottom of the entity's block - where a half-block plank (Total
    /// Editor's bridge shape, upside down) lying on the block below has its top, like the boardwalk's end planks. All
    /// are set to Regular (solid); CollapseBlock and DashPanel pick them up by name when the match is built.
    ///
    /// The pieces go in an "[Entity Pieces]" object under the challenge, which is replaced each time this runs - so
    /// after moving entities in Total Editor and re-exporting, just run it again. Prefabs with none of these entities
    /// aren't touched.
    ///
    /// WHALES: an object whose name starts with "Whale" with no <see cref="WhaleHazard"/> gets one, with the swim
    /// animation from its model (the clip with "swim" in its name, else the first). A whale that already has one keeps
    /// its settings (its swim clip is filled in if empty).
    ///
    /// Close the challenge prefabs first (this edits the prefab files).
    /// </summary>
    public static class EntityPiecesBuilder
    {
        private const string PrefabFolder = "Assets/Core/Prefabs/Challenges";
        private const string GlbFolder = "Assets/Maps";
        private const string HolderName = "[Entity Pieces]";
        private const string CollapseMarker = "collapseblock";
        private const string DashMarker = "dashpanel";
        private const float BlockSize = 2f;
        private const float TopAboveBlockBottom = 0.5f;

        private enum Dir { Up, Down, Left, Right }

        [MenuItem("Friendslop/Challenges/Place Pieces At Entities (Collapse Blocks, Dash Panels, Whales)")]
        public static void PlaceAll()
        {
            const string title = "Place Pieces At Entities";
            var report = new StringBuilder();
            int changed = 0;

            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabFolder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    string result = Process(root);
                    if (result == null) continue;
                    PrefabUtility.SaveAsPrefabAsset(root, path, out bool saved);
                    report.AppendLine(saved ? $"{root.name}: {result}" : $"{root.name}: couldn't save {path}");
                    if (saved) changed++;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    report.AppendLine($"{System.IO.Path.GetFileNameWithoutExtension(path)}: failed - {e.Message}");
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }

            AssetDatabase.SaveAssets();
            if (changed == 0) report.AppendLine("No challenge has collapseblock / dashpanel entities or a whale.");
            Debug.Log($"[Friendslop] {title}:\n{report}");
            EditorUtility.DisplayDialog(title, report.ToString(), "OK");
        }

        /// <summary>Sets one challenge up. Null when it has nothing to do with this (so it isn't saved).</summary>
        private static string Process(GameObject root)
        {
            Transform rootT = root.transform;
            Transform oldHolder = rootT.Find(HolderName);

            var collapse = new List<Vector3>();
            var dash = new Dictionary<Dir, List<Vector3>>();
            var whales = new List<GameObject>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (oldHolder != null && t.IsChildOf(oldHolder)) continue;
                string name = t.name.ToLowerInvariant();
                Vector3 local = rootT.InverseTransformPoint(t.position);
                if (name.StartsWith(CollapseMarker))
                {
                    collapse.Add(local);
                }
                else if (name.StartsWith(DashMarker) && TryParseDir(name.Substring(DashMarker.Length), out Dir dir))
                {
                    if (!dash.TryGetValue(dir, out List<Vector3> list)) dash[dir] = list = new List<Vector3>();
                    list.Add(local);
                }
                else if (name.StartsWith("whale") && (t.GetComponent<Animator>() != null || t.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                         && (t.parent == null || !t.parent.name.ToLowerInvariant().StartsWith("whale")))
                {
                    whales.Add(t.gameObject);
                }
            }

            if (collapse.Count == 0 && dash.Count == 0 && whales.Count == 0 && oldHolder == null) return null;

            var notes = new List<string>();
            if (oldHolder != null) UnityEngine.Object.DestroyImmediate(oldHolder.gameObject);

            int problems = 0;
            if (collapse.Count > 0 || dash.Count > 0)
            {
                var holder = new GameObject(HolderName).transform;
                holder.SetParent(rootT, false);

                // Ordered so the hierarchy (and so each collapse block's network id) is the same every run.
                int number = 0;
                foreach (Vector3 spot in collapse.OrderBy(p => p.z).ThenBy(p => p.x))
                {
                    GameObject block = Place("collapse_block", holder);
                    block.name = $"collapse_block ({++number})";
                    PlaceTop(block, rootT, new Vector3(spot.x, TopOf(spot), spot.z));
                    if (!MapObjectPropertySetup.ApplyProperty(block, MapObjectPropertyType.Regular)) problems++;
                }
                if (collapse.Count > 0) notes.Add($"{collapse.Count} collapse blocks");

                int big = 0, small = 0, panelNumber = 0;
                foreach (Dir dir in new[] { Dir.Up, Dir.Down, Dir.Left, Dir.Right })
                {
                    if (!dash.TryGetValue(dir, out List<Vector3> spots)) continue;
                    foreach ((Vector3 centre, bool twoByTwo) in GroupPanels(spots))
                    {
                        string glb = twoByTwo ? "dash_panel_2x2" : "dash_panel_1x1";
                        GameObject panel = Place(glb, holder);
                        panel.name = $"{glb} ({++panelNumber})";
                        panel.transform.localRotation = Quaternion.Euler(0f, YawFor(dir), 0f);
                        PlaceTop(panel, rootT, new Vector3(centre.x, TopOf(centre), centre.z));
                        if (!MapObjectPropertySetup.ApplyProperty(panel, MapObjectPropertyType.Regular)) problems++;
                        if (twoByTwo) big++; else small++;
                    }
                }
                if (big + small > 0) notes.Add($"{big} dash_panel_2x2" + (small > 0 ? $" + {small} dash_panel_1x1" : ""));
            }

            foreach (GameObject whale in whales) notes.Add(SetUpWhale(whale));

            if (problems > 0) notes.Add($"{problems} piece(s) couldn't be set to Regular - see the Console");
            return notes.Count > 0 ? string.Join(", ", notes) : "old pieces removed (no entities left)";
        }

        private static float TopOf(Vector3 entity) =>
            Mathf.Floor(entity.y / BlockSize) * BlockSize + TopAboveBlockBottom; // the entity sits in the middle of its block

        private static bool TryParseDir(string rest, out Dir dir)
        {
            rest = new string(rest.TakeWhile(char.IsLetter).ToArray());
            switch (rest)
            {
                case "up": dir = Dir.Up; return true;
                case "down": dir = Dir.Down; return true;
                case "left": dir = Dir.Left; return true;
                case "right": dir = Dir.Right; return true;
                default: dir = Dir.Up; return false;
            }
        }

        /// <summary>
        /// Turns a dash panel (arrows along the model's -z) to point that way. Unity space is Total Editor's with x
        /// mirrored by the glb import: Total Editor's up (toward z 0) is -z here, and its left (toward x 0) is +x.
        /// </summary>
        private static float YawFor(Dir dir)
        {
            Vector3 aim = dir switch
            {
                Dir.Up => new Vector3(0f, 0f, -1f),
                Dir.Down => new Vector3(0f, 0f, 1f),
                Dir.Left => new Vector3(1f, 0f, 0f),
                _ => new Vector3(-1f, 0f, 0f),
            };
            return Mathf.Atan2(-aim.x, -aim.z) * Mathf.Rad2Deg; // local -z onto aim
        }

        /// <summary>Blocks with the same arrow, in 2 x 2 squares where they make one (centre, true), else one each (centre, false).</summary>
        private static IEnumerable<(Vector3, bool)> GroupPanels(List<Vector3> spots)
        {
            var cells = new Dictionary<Vector2Int, Vector3>();
            foreach (Vector3 p in spots) cells[new Vector2Int(Mathf.FloorToInt(p.x / BlockSize), Mathf.FloorToInt(p.z / BlockSize))] = p;
            var used = new HashSet<Vector2Int>();
            foreach (Vector2Int c in cells.Keys.OrderBy(k => k.y).ThenBy(k => k.x).ToList())
            {
                if (used.Contains(c)) continue;
                var square = new[] { c, c + new Vector2Int(1, 0), c + new Vector2Int(0, 1), c + new Vector2Int(1, 1) };
                if (square.All(s => cells.ContainsKey(s) && !used.Contains(s)))
                {
                    foreach (Vector2Int s in square) used.Add(s);
                    Vector3 centre = Vector3.zero;
                    foreach (Vector2Int s in square) centre += cells[s];
                    yield return (centre / 4f, true);
                }
                else
                {
                    used.Add(c);
                    yield return (cells[c], false);
                }
            }
        }

        private static GameObject Place(string glb, Transform parent)
        {
            string path = $"{GlbFolder}/{glb}.glb";
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null) throw new System.IO.FileNotFoundException($"Missing {path}");
            var obj = (GameObject)PrefabUtility.InstantiatePrefab(asset, parent);
            obj.transform.localPosition = Vector3.zero;
            obj.transform.localRotation = Quaternion.identity;
            obj.transform.localScale = Vector3.one;
            return obj;
        }

        /// <summary>Moves <paramref name="obj"/> so its meshes are centred on target's x / z with their top at target's y (the challenge root's space).</summary>
        private static void PlaceTop(GameObject obj, Transform root, Vector3 target)
        {
            if (!TryMeshBounds(obj, root, out Bounds bounds)) return;
            Vector3 shiftInRoot = new Vector3(target.x - bounds.center.x, target.y - bounds.max.y, target.z - bounds.center.z);
            Vector3 shiftWorld = root.TransformVector(shiftInRoot);
            obj.transform.position += shiftWorld;
        }

        /// <summary>The meshes' box in <paramref name="space"/> (read from the meshes, so it works in a prefab's preview scene).</summary>
        private static bool TryMeshBounds(GameObject obj, Transform space, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (MeshFilter filter in obj.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds b = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                    Vector3 p = space.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            return any;
        }

        private static string SetUpWhale(GameObject whale)
        {
            var hazard = whale.GetComponent<WhaleHazard>();
            bool added = hazard == null;
            if (added) hazard = whale.AddComponent<WhaleHazard>();

            var serialized = new SerializedObject(hazard);
            SerializedProperty clipProperty = serialized.FindProperty("swimClip");
            string clipNote = "";
            if (clipProperty.objectReferenceValue == null)
            {
                AnimationClip clip = FindSwimClip(whale);
                clipProperty.objectReferenceValue = clip;
                clipNote = clip != null ? $", swim clip '{clip.name}'" : ", NO swim clip found (set Swim Clip by hand)";
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return $"{whale.name}: {(added ? "WhaleHazard added" : "WhaleHazard kept")}{clipNote}";
        }

        private static AnimationClip FindSwimClip(GameObject whale)
        {
            GameObject source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(whale);
            string path = source != null ? AssetDatabase.GetAssetPath(source) : null;
            if (string.IsNullOrEmpty(path)) return null;
            AnimationClip[] clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__")).ToArray();
            return clips.FirstOrDefault(c => c.name.IndexOf("swim", StringComparison.OrdinalIgnoreCase) >= 0) ?? clips.FirstOrDefault();
        }
    }
}
