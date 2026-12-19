using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Which way players face when they spawn on this map (2026-12-18) - a setting of the map itself, on its prefab's root.
    /// Players (and their cameras) spawn turned this way, respawn this way at a spawn point, Retry turns them this way,
    /// and the placeholder intro flyover's spin starts this way.
    ///
    /// Until 2026-12-18 everyone simply faced the nearest end point. That's still what happens on a map without this
    /// component, and the existing maps were given the angles that rule produced: Last Stop, Ninja Pirate Tower and the two
    /// practice challenge maps 180, Dinosaur Zoo 271.5. Airship: 180 - straight out of the back of the airship, towards
    /// the mountain (the end flag is the other way, at the foot).
    ///
    /// <see cref="yaw"/> is degrees about Y in the map's own space (Unity axes): 0 = +Z, 90 = +X, 180 = -Z, 270 = -X.
    /// Select the map root to see the direction drawn from each spawn point in the Scene view.
    /// </summary>
    [DisallowMultipleComponent]
    public class MapSpawnFacing : MonoBehaviour
    {
        [Tooltip("Which way players face when they spawn here: degrees about Y in the map's own space. 0 = +Z, 90 = +X, 180 = -Z, 270 = -X. (Without this component players face the nearest end point.)")]
        [SerializeField] private float yaw;

        private static readonly List<MapSpawnFacing> s_All = new List<MapSpawnFacing>();

        /// <summary>The spawn facing, in degrees about Y in the map's own space.</summary>
        public float Yaw => yaw;

        /// <summary>The spawn facing in world space (level - only the map's own turn about Y is taken into account).</summary>
        public Quaternion Rotation => Quaternion.Euler(0f, transform.eulerAngles.y + yaw, 0f);

        private void OnEnable() { if (!s_All.Contains(this)) s_All.Add(this); }
        private void OnDisable() { s_All.Remove(this); }

        /// <summary>
        /// The facing set by the map that's loaded (the nearest one to <paramref name="near"/> if, oddly, there are several).
        /// False if no map sets one - then players face the nearest end point (GameManager).
        /// </summary>
        public static bool TryGet(Vector3 near, out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            MapSpawnFacing best = null;
            float bestDistance = float.MaxValue;
            foreach (MapSpawnFacing facing in s_All)
            {
                if (facing == null || !facing.isActiveAndEnabled) continue;
                float d = (facing.transform.position - near).sqrMagnitude;
                if (d < bestDistance) { bestDistance = d; best = facing; }
            }
            if (best == null) return false;
            rotation = best.Rotation;
            return true;
        }

        private void OnDrawGizmosSelected()
        {
            Vector3 forward = Rotation * Vector3.forward;
            Gizmos.color = new Color(1f, 0.6f, 0.1f);
            bool any = false;
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (!t.name.StartsWith("player_spawn_point", System.StringComparison.OrdinalIgnoreCase)) continue;
                DrawArrow(t.position + Vector3.up * 2f, forward);
                any = true;
            }
            if (!any) DrawArrow(transform.position + Vector3.up * 2f, forward);
        }

        private static void DrawArrow(Vector3 from, Vector3 direction)
        {
            Vector3 to = from + direction * 12f;
            Gizmos.DrawLine(from, to);
            Vector3 side = Vector3.Cross(Vector3.up, direction) * 2f;
            Gizmos.DrawLine(to, to - direction * 3f + side);
            Gizmos.DrawLine(to, to - direction * 3f - side);
        }
    }
}
