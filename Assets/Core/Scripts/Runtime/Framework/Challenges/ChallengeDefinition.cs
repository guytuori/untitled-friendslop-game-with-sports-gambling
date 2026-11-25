using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The tunable parameters for one challenge: its display name and how many points completing it is worth.
    /// Every <see cref="ChallengeZone"/> points at one of these, so a challenge is parameterized just by
    /// tweaking its asset - no code changes.
    ///
    /// Since 2026-10-17 the reward is flat: run through the start flag, reach the end flag, get the points - once
    /// per player per round (see <see cref="ChallengeManager"/>). The old death and time pars (and their bonuses)
    /// are gone; going fast just leaves more time for other challenges. Since 2026-10-30 the points are set by
    /// size for every challenge (ChallengeCourse.PointsFor16 / PointsFor32: 150 / 400), so
    /// <see cref="basePoints"/> is no longer used - and since 2026-11-23 it's hidden in the Inspector, so a definition
    /// just shows its name. Older assets still carry a value in it (100 or 150, whatever made them); it does nothing.
    /// </summary>
    [CreateAssetMenu(fileName = "NewChallengeDefinition", menuName = "Game Rules/Challenge Definition")]
    public class ChallengeDefinition : ScriptableObject
    {
        [Header("Identity")]
        [Tooltip("The challenge's name (for logs and anything that wants to show it).")]
        public string challengeName = "New Challenge";

        /// <summary>Not used any more: every 16x16 challenge is worth 150 and every 32x32 400 (ChallengeCourse.PointsFor16 / PointsFor32). Hidden; kept so older assets still load cleanly.</summary>
        [HideInInspector]
        public int basePoints = 100;
    }
}
