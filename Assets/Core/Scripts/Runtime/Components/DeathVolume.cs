using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Death (Set Object Property > Death): a death plane you can see. The moment any part of your body is in it, you die - a
    /// normal death, and you come back exactly as you would from water (LocalRespawnTracker).
    ///
    /// Not solid (2026-12-29; it was at first): with a collider, players could be seen starting to land on it, and could even
    /// bunny hop across, because a jump may start while the feet are still a little above the floor. Now there's nothing to
    /// land on or jump off.
    ///
    /// It works like <see cref="WaterVolume"/> (both use the object's own mesh as a volume, <see cref="MeshVolume"/>), but any
    /// touch kills, where water lets your feet go in a little. It's its own thing so the two can differ, and it doesn't count as
    /// touching water for predictions.
    /// </summary>
    [DisallowMultipleComponent]
    public class DeathVolume : MonoBehaviour
    {
        // The player's body, for "would standing here touch it" checks (CorePlayer's CharacterController, rounded).
        private const float BodyRadius = 0.3f;
        private const float BodyHeight = 1.9f;

        /// <summary>Points tested around the body at each height.</summary>
        private const int Around = 8;

        /// <summary>A fast fall is checked along the way at least this often (meters), so nobody drops through between two frames.</summary>
        private const float SweepStep = 0.5f;

        /// <summary>A move longer than this in one frame is a teleport (a respawn): only where it ended counts.</summary>
        private const float MaxSweep = 6f;

        private static readonly List<DeathVolume> s_All = new List<DeathVolume>();

        private MeshVolume m_Volume;

        /// <summary>Every enabled death object.</summary>
        public static IReadOnlyList<DeathVolume> All => s_All;

        private void Awake()
        {
            // Never solid. (Objects set to Death before 2026-12-29 still have a collider in their prefab.)
            foreach (Collider collider in GetComponents<Collider>())
            {
                collider.enabled = false; // at once: Destroy waits for the end of the frame
                Destroy(collider);
            }
            m_Volume = MeshVolume.From(this, "Death");
        }

        private void OnEnable()
        {
            if (!s_All.Contains(this)) s_All.Add(this);
        }

        private void OnDisable()
        {
            s_All.Remove(this);
        }

        /// <summary>The lowest point of this player's body.</summary>
        public static Vector3 FeetOf(CharacterController body) =>
            body.transform.TransformPoint(body.center) + Vector3.down * (Mathf.Max(body.height, body.radius * 2f) * 0.5f);

        /// <summary>
        /// True if this player's body is in any death object now, or their feet went through one since they were at
        /// <paramref name="previousFeet"/> (last frame's <see cref="FeetOf"/>).
        /// </summary>
        public static bool IsTouching(CharacterController body, Vector3 previousFeet)
        {
            if (s_All.Count == 0 || body == null) return false;
            Vector3 feet = FeetOf(body);
            if (Touches(feet, body.radius, Mathf.Max(body.height, body.radius * 2f))) return true;

            Vector3 moved = feet - previousFeet;
            float distance = moved.magnitude;
            if (distance <= SweepStep || distance > MaxSweep) return false;
            int steps = Mathf.CeilToInt(distance / SweepStep);
            for (int i = 1; i < steps; i++)
            {
                if (AnyContains(previousFeet + moved * ((float)i / steps))) return true;
            }
            return false;
        }

        /// <summary>True if a player standing with their feet here would be touching a death object.</summary>
        public static bool WouldTouch(Vector3 feet) => s_All.Count > 0 && Touches(feet, BodyRadius, BodyHeight);

        private static bool AnyContains(Vector3 point)
        {
            foreach (DeathVolume death in s_All)
            {
                if (death != null && death.Contains(point)) return true;
            }
            return false;
        }

        private static bool Touches(Vector3 feet, float radius, float height)
        {
            foreach (DeathVolume death in s_All)
            {
                if (death != null && death.TouchesBody(feet, radius, height)) return true;
            }
            return false;
        }

        /// <summary>Is this point in it?</summary>
        public bool Contains(Vector3 worldPoint) => m_Volume != null && m_Volume.Contains(transform.InverseTransformPoint(worldPoint));

        /// <summary>The body is an upright capsule: its lowest and highest points, and rings round it in between.</summary>
        private bool TouchesBody(Vector3 feet, float radius, float height)
        {
            if (m_Volume == null || !IsNear(feet + Vector3.up * (height * 0.5f), height)) return false;
            if (Contains(feet) || Contains(feet + Vector3.up * height)) return true;
            for (int ring = 0; ring < 3; ring++)
            {
                Vector3 middle = feet + Vector3.up * Mathf.Lerp(radius, height - radius, ring * 0.5f);
                for (int i = 0; i < Around; i++)
                {
                    float angle = i * (2f * Mathf.PI / Around);
                    if (Contains(middle + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius)) return true;
                }
            }
            return false;
        }

        /// <summary>Quick check that saves the rest most of the time: is the middle of the body anywhere near its box?</summary>
        private bool IsNear(Vector3 middle, float reach)
        {
            Vector3 scale = transform.lossyScale;
            float smallest = Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (smallest < 1e-4f) return false;
            float local = reach / smallest;
            return m_Volume.Bounds.SqrDistance(transform.InverseTransformPoint(middle)) <= local * local;
        }
    }
}
