using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Challenge_16_31 "Through the Middle" (the user's challenge, 2026-11-23): two climbing walls, each with a
    /// vertical_roller_head on both faces. This puts an upright 1x7 roller (RollerBuilder.UprightPrefabPath) in each
    /// head's black slot, shooting out along the wall face to the start and vanishing there (a one-way MovingPlatform:
    /// it snaps back into the slot and waits).
    ///
    ///   - The two rollers on one wall fire together; the two walls take turns, half a cycle apart, the left wall
    ///     (seen from the start) first. So the safe side keeps switching, and the player has to keep jumping across
    ///     the middle from wall to wall.
    ///   - Friendslop > Challenges > Add Rollers to Challenge_16_31 (Through the Middle). Run it again after changing the
    ///     numbers below: it deletes the rollers it made before (children named "Roller 16_31 ...") and places them
    ///     again. Nothing else in the prefab is touched - the heads, walls and everything the user placed stay as they
    ///     are, and the lanes are worked out from wherever the heads are.
    ///   - The prefab mustn't be open in Prefab Mode while this runs (it edits the asset on disk).
    /// </summary>
    public static class ThroughTheMiddleRollers
    {
        public const string PrefabPath = "Assets/Core/Prefabs/Challenges/Challenge_16_31.prefab";

        private const string HeadPrefix = "vertical_roller_head";
        private const string RollerPrefix = "Roller 16_31";

        /// <summary>Roller speed, meters per second.</summary>
        private const float Speed = 10f;

        /// <summary>How far each roller travels from its slot (its centre at z 3) - to z 29, its front at the start row's edge (z 30).</summary>
        private const float Travel = 26f;

        /// <summary>Time hidden in the slot between rollers. Cycle = Travel / Speed + Pause = 2.6 + 1.4 = 4 s; each wall fires every 4 s, alternating every 2 s.</summary>
        private const float Pause = 1.4f;

        /// <summary>The middle of a head's black slot, in the head's own space (glTF x0-2, y0-14, z2-4; Unity's x is mirrored).</summary>
        private static readonly Vector3 SlotCentre = new Vector3(-1f, 7f, 3f);

        /// <summary>Which side of its slot a head's wall is on, in the head's own space.</summary>
        private static readonly Vector3 SlotWallSide = Vector3.right;

        [MenuItem("Friendslop/Challenges/Add Rollers to Challenge_16_31 (Through the Middle)")]
        private static void AddRollers()
        {
            const string title = "Through the Middle";

            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.assetPath == PrefabPath)
            {
                EditorUtility.DisplayDialog(title, "Close Challenge_16_31 in Prefab Mode first (save it if you changed anything), then run this again.", "OK");
                return;
            }
            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) == null)
            {
                EditorUtility.DisplayDialog(title, $"Couldn't find {PrefabPath}.", "OK");
                return;
            }

            GameObject rollerPrefab = RollerBuilder.GetOrBuildUprightPrefab();
            if (rollerPrefab == null) return;

            GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                Transform rootTransform = root.transform;

                // The rollers made last time.
                for (int i = rootTransform.childCount - 1; i >= 0; i--)
                {
                    Transform child = rootTransform.GetChild(i);
                    if (child.name.StartsWith(RollerPrefix)) Object.DestroyImmediate(child.gameObject);
                }

                var heads = new List<Transform>();
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (t.name.StartsWith(HeadPrefix)) heads.Add(t);
                }
                if (heads.Count == 0)
                {
                    EditorUtility.DisplayDialog(title, $"No {HeadPrefix} objects in Challenge_16_31.", "OK");
                    return;
                }

                // Each head's lane, in the challenge's space.
                var starts = new Vector3[heads.Count];
                var directions = new Vector3[heads.Count];
                var wallSides = new Vector3[heads.Count];
                float middleX = 0f;
                for (int i = 0; i < heads.Count; i++)
                {
                    Transform head = heads[i];
                    starts[i] = rootTransform.InverseTransformPoint(head.TransformPoint(SlotCentre));
                    Vector3 direction = rootTransform.InverseTransformDirection(head.TransformDirection(Vector3.forward));
                    direction.y = 0f;
                    directions[i] = direction.normalized;
                    wallSides[i] = rootTransform.InverseTransformDirection(head.TransformDirection(SlotWallSide)).normalized;
                    middleX += starts[i].x;
                }
                middleX /= heads.Count;

                // Seen from the start (looking down -Z), +X is on the left. The left wall fires first.
                var lines = new List<string>();
                int leftCount = 0, rightCount = 0;
                for (int i = 0; i < heads.Count; i++)
                {
                    bool left = starts[i].x > middleX;
                    float phase = left ? 0f : 0.5f;
                    string name = $"{RollerPrefix} {(left ? "Left" : "Right")} {(left ? ++leftCount : ++rightCount)}";
                    Vector3 end = starts[i] + directions[i] * Travel;

                    MovingPlatform mover = RollerBuilder.Place(rollerPrefab, rootTransform, name, starts[i], null, end,
                        Speed, Pause, phase, ease: false, oneWay: true, alignToPath: false);
                    if (mover == null) continue;

                    var serialized = new SerializedObject(mover.GetComponent<Roller>());
                    serialized.FindProperty("wallSide").vector3Value = wallSides[i];
                    serialized.ApplyModifiedPropertiesWithoutUndo();

                    lines.Add($"{name}: {starts[i]} -> {end}, phase {phase:0.##}");
                }

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath, out bool saved);
                string summary = $"{lines.Count} rollers ({Speed} m/s, {Travel} m, {Pause} s pause - every {Travel / Speed + Pause:0.##} s per wall, the walls half a cycle apart):\n" + string.Join("\n", lines);
                if (saved) Debug.Log($"[Friendslop] Challenge_16_31: {summary}");
                else Debug.LogError("[Friendslop] Challenge_16_31: couldn't save the prefab.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
