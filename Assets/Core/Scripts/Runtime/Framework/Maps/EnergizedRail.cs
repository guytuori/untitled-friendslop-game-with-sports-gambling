using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Energized rails (added 2026-12-19): grind rails (energized_rail.png) that fill stamina instead of burning it.
    /// Set Object Property > Energized Rail builds the rail exactly like Grind Rail and adds this marker to the object;
    /// GrindRail2Ability looks for it above the GrindRail it snaps to. Everything else is a normal rail - the same
    /// snap, the same speed-up the longer you grind, the same jumps off. Since you never run out of stamina on one,
    /// the speed keeps building up to the hard cap on player speed (CoreMovement: 5 x run speed).
    /// Energized rails can be grabbed with an empty stamina bar.
    /// </summary>
    public class EnergizedRail : MonoBehaviour
    {
        [Tooltip("How fast grinding fills the stamina bar: seconds from empty to full.")]
        [Min(0.05f)]
        [SerializeField] private float secondsToFill = 1f;

        /// <summary>Seconds from an empty stamina bar to a full one while grinding this rail.</summary>
        public float SecondsToFill => Mathf.Max(0.05f, secondsToFill);

        /// <summary>The energized rail <paramref name="rail"/> belongs to, if it's one (null for a normal rail).</summary>
        public static EnergizedRail Of(Component rail) => rail != null ? rail.GetComponentInParent<EnergizedRail>() : null;
    }
}
