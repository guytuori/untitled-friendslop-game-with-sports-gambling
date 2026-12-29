using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Water (Set Object Property > Water): touching it kills you, like falling onto the death plane - a
    /// normal death, and you come back on the safe ground nearest to where you went in (LocalRespawnTracker).
    ///
    /// It has no collider, so nothing stands on it or bumps into it. Instead the object's own mesh is used as
    /// a volume: a point is in the water if, looking straight up from it, the first surface of the mesh it
    /// meets is a top (upward-facing) one - so blocks of water of any shape, stacked or not, all work, and
    /// you're safe underneath water (in a tunnel below a pond). You die once your feet are
    /// <see cref="DeathDepth"/> into the water, so skimming the surface is fine.
    ///
    /// Works in the object's own space, so water that moves (rises, say) still works. (The volume itself is <see cref="MeshVolume"/>.)
    /// </summary>
    [DisallowMultipleComponent]
    public class WaterVolume : MonoBehaviour
    {
        /// <summary>How far (meters) your feet can go into the water before it kills you.</summary>
        public const float DeathDepth = 0.15f;

        private static readonly List<WaterVolume> s_All = new List<WaterVolume>();

        /// <summary>Every enabled water object.</summary>
        public static IReadOnlyList<WaterVolume> All => s_All;

        private MeshVolume m_Volume;

        private void Awake()
        {
            // Water is never solid (Set Object Property doesn't give it a collider; this catches one added by hand).
            foreach (Collider collider in GetComponents<Collider>()) Destroy(collider);
            m_Volume = MeshVolume.From(this, "Water");
        }

        private void OnEnable()
        {
            if (!s_All.Contains(this)) s_All.Add(this);
        }

        private void OnDisable()
        {
            s_All.Remove(this);
        }

        /// <summary>True if the point is inside any water.</summary>
        public static bool IsInWater(Vector3 worldPoint)
        {
            for (int i = 0; i < s_All.Count; i++)
            {
                if (s_All[i] != null && s_All[i].Contains(worldPoint)) return true;
            }
            return false;
        }

        /// <summary>True if the point is inside this water.</summary>
        public bool Contains(Vector3 worldPoint) => m_Volume != null && m_Volume.Contains(transform.InverseTransformPoint(worldPoint));
    }
}
