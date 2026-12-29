using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Death (Set Object Property > Death): a solid object that kills you the moment any part of your body
    /// touches it - a normal death, and you come back exactly as you would from water (LocalRespawnTracker).
    ///
    /// The difference from <see cref="WaterVolume"/> is that it's solid: it has an ordinary collider, so you
    /// land on it instead of falling through. It's its own thing so the two can be told apart later; it
    /// doesn't count as touching water for predictions.
    /// </summary>
    [DisallowMultipleComponent]
    public class DeathVolume : MonoBehaviour
    {
        // The player's body, for "would standing here touch it" checks (CorePlayer's CharacterController, rounded).
        private const float BodyRadius = 0.3f;
        private const float BodyHeight = 1.9f;

        /// <summary>How close (meters) counts as touching. A CharacterController never quite reaches what it stands on (its skin, 0.02).</summary>
        private const float TouchMargin = 0.05f;

        private static readonly List<DeathVolume> s_All = new List<DeathVolume>();
        private static Collider[] s_Hits = new Collider[32];

        private Collider[] m_Colliders;

        /// <summary>Every enabled death object.</summary>
        public static IReadOnlyList<DeathVolume> All => s_All;

        private void Awake()
        {
            m_Colliders = GetComponents<Collider>();
            if (m_Colliders.Length == 0)
            {
                Debug.LogWarning($"[Death] '{name}' has no collider, so it can't be touched - run Friendslop > Set Object Property > Death on it again.", this);
            }
        }

        private void OnEnable()
        {
            if (!s_All.Contains(this)) s_All.Add(this);
        }

        private void OnDisable()
        {
            s_All.Remove(this);
        }

        /// <summary>True if this player's body is touching any death object right now.</summary>
        public static bool IsTouching(CharacterController body)
        {
            if (s_All.Count == 0 || body == null) return false;
            float height = Mathf.Max(body.height, body.radius * 2f);
            Vector3 feet = body.transform.TransformPoint(body.center) + Vector3.down * (height * 0.5f);
            return Touches(feet, body.radius, height, Mathf.Max(TouchMargin, body.skinWidth + 0.03f));
        }

        /// <summary>True if a player standing with their feet here would be touching a death object.</summary>
        public static bool WouldTouch(Vector3 feet)
        {
            return s_All.Count > 0 && Touches(feet, BodyRadius, BodyHeight, TouchMargin);
        }

        private static bool Touches(Vector3 feet, float radius, float height, float margin)
        {
            float reach = radius + margin;
            var box = new Bounds(feet + Vector3.up * (height * 0.5f), new Vector3(reach * 2f, height + margin * 2f, reach * 2f));
            if (!IsNearAny(box)) return false; // the usual case - nothing to ask the physics engine

            Vector3 bottom = feet + Vector3.up * radius;
            Vector3 top = feet + Vector3.up * (height - radius);
            int count;
            while ((count = Physics.OverlapCapsuleNonAlloc(bottom, top, reach, s_Hits, Physics.AllLayers, QueryTriggerInteraction.Ignore)) == s_Hits.Length)
            {
                s_Hits = new Collider[s_Hits.Length * 2]; // full: there may be more, look again with room for them
            }

            bool touching = false;
            for (int i = 0; i < count; i++)
            {
                if (!touching && s_Hits[i].TryGetComponent(out DeathVolume death) && death.isActiveAndEnabled) touching = true;
                s_Hits[i] = null;
            }
            return touching;
        }

        private static bool IsNearAny(Bounds box)
        {
            foreach (DeathVolume death in s_All)
            {
                if (death == null || death.m_Colliders == null) continue;
                foreach (Collider collider in death.m_Colliders)
                {
                    if (collider != null && collider.enabled && collider.bounds.Intersects(box)) return true;
                }
            }
            return false;
        }
    }
}
