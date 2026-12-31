using System;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The two single-player practice modes, both started by <see cref="FusionSessionService.StartPracticeAsync"/>
    /// (a private one-player session), so <see cref="IsActive"/> is simply "this session is a practice session".
    /// Both have no time limit, unlimited lives, no wagers, no death penalty, and a score that starts at 0 and
    /// only counts pickups. Everything that behaves differently checks this: MatchLayout, RoundTimer,
    /// PlayerScore, ChallengeManager, WagerManager, CoreHUD and InGameMenu.
    ///
    /// PRACTICE MAP (<see cref="IsChallenge"/> false): the player alone on a chosen map, to learn it. The
    /// challenge holes get the plain Challenge16 / Challenge32 pieces, the end point does nothing, and the way
    /// out is Esc > Quit to Main Menu (without the usual 2-second safety delay). With "Populate Challenges"
    /// ticked on the map select screen (<see cref="PopulatedChallenges"/>, added 2026-11-03) the holes get real
    /// challenges instead, picked as in a match, and completing one scores its points as normal.
    ///
    /// PRACTICE CHALLENGES (<see cref="IsChallenge"/> true): one chosen challenge (<see cref="ChallengeId"/>),
    /// in the Practice16 or Practice32 map (<see cref="MapForSize"/>). Reaching the end point asks "Retry
    /// Challenge?" (Retry / Return to Menu / Change Challenge - see InGameMenu), and the Esc menu becomes
    /// Retry / Change Challenge / Settings / Return to Menu. Both Retry and Change Challenge happen in place,
    /// without reloading (<see cref="PracticeRetry"/>).
    ///
    /// THE STOPWATCH (changed 2026-10-28): in Practice Challenges it shows 0:00.00 until the player passes
    /// through the challenge's start flag (LocalChallengeTracker), runs to the hundredth, and stops at Challenge
    /// Complete (the end flag). Leaving the challenge without completing it (dying, out the side or back out
    /// the start) puts it back to 0:00.00 until they go through the start again. A completed run is checked
    /// against the player's best time for that challenge (<see cref="BestTime"/>): a new record plays the
    /// "new_record" voice clip, otherwise "complete". Practice Map's stopwatch still just counts whole seconds
    /// from arrival.
    ///
    /// BEST TIMES (changed 2026-12-31) live only in the replay ghost files: a challenge's best time is the time written in
    /// its .replayghost file (<see cref="ReplayGhosts.SavedHundredths"/>). So a record counts once its ghost is saved, and
    /// "Do Not Save" gives the record up too (<see cref="DiscardRecord"/>). They used to be in PlayerPrefs as well
    /// ("PracticeBest.(challenge id)"); those old values are no longer read.
    ///
    /// ITEMS DON'T SET RECORDS (2026-11-11): the practice item menu works in Practice Challenges too, which is fine
    /// for practising with an item - but a run where an item was used (from the start flag on), or that started
    /// with a timed item still running (Rocket Shoes used just before the flag), is timed and shown as usual and
    /// never saved as a best time (<see cref="RunUsedItem"/>). The HUD's stopwatch says ITEM USED meanwhile.
    /// </summary>
    public static class PracticeMode
    {
        /// <summary>True while in a practice session (Practice Map or Practice Challenges).</summary>
        public static bool IsActive => FusionSessionService.HasInstance && FusionSessionService.Instance.IsPracticeSession;

        /// <summary>The ChallengeCatalog id being practised, or null in Practice Map.</summary>
        public static string ChallengeId => IsActive ? FusionSessionService.Instance.PracticeChallengeId : null;

        /// <summary>True in Practice Challenges.</summary>
        public static bool IsChallenge => !string.IsNullOrEmpty(ChallengeId);

        /// <summary>True in Practice Map with "Populate Challenges" ticked: real challenges in the holes, scoring as normal.</summary>
        public static bool PopulatedChallenges => IsActive && !IsChallenge && FusionSessionService.Instance.PracticePopulateChallenges;

        /// <summary>The map a challenge of this size is practised in (Assets/Core/Prefabs/Maps).</summary>
        public static string MapForSize(int size) => size == 32 ? "Practice32" : "Practice16";

        // ---- The run's stopwatch (the HUD's PRACTICE box) ----------------------------------------------

        private static float s_RunStart = -1f;   // -1 = not running (waiting for the start flag)
        private static float s_RunEnd = -1f;     // -1 = not stopped
        private static bool s_ReachedEnd;
        private static bool s_RunUsedItem;

        /// <summary>Raised once when the player reaches the end point in Practice Challenges.</summary>
        public static event Action ChallengeFinished;

        /// <summary>Raised when a Practice Challenges run is completed: the time, and whether it's a new record.</summary>
        public static event Action<float, bool> RunTimed;

        /// <summary>
        /// The player has arrived (the HUD) or a Retry put them back: Practice Challenges waits at 0:00.00 for the
        /// start flag; Practice Map starts counting now.
        /// </summary>
        public static void StartRun()
        {
            s_RunStart = IsChallenge ? -1f : Time.time;
            s_RunEnd = -1f;
            s_ReachedEnd = false;
            s_RunUsedItem = false;
            LastRunWasRecord = false;
        }

        /// <summary>
        /// The current (or last completed) Practice Challenges run used an item - it can't be a record. Also true
        /// when a timed item was still running as the run started.
        /// </summary>
        public static bool RunUsedItem => IsChallenge && s_RunStart >= 0f && s_RunUsedItem;

        /// <summary>LocalItemSlot: this player used an item. Spoils the run's record if one is being timed.</summary>
        public static void ReportItemUsed()
        {
            if (IsChallenge && RunRunning) s_RunUsedItem = true;
        }

        /// <summary>True once the end point has been reached (the "Retry Challenge?" question is up).</summary>
        public static bool RunFinished => s_ReachedEnd;

        /// <summary>True while the stopwatch is counting.</summary>
        public static bool RunRunning => s_RunStart >= 0f && s_RunEnd < 0f;

        /// <summary>The stopwatch: 0 before the start flag, frozen once Challenge Complete stops it.</summary>
        public static float RunSeconds => s_RunStart < 0f ? 0f : Mathf.Max(0f, (s_RunEnd >= 0f ? s_RunEnd : Time.time) - s_RunStart);

        /// <summary>The last completed run set a new record (and its ghost wasn't turned down since - <see cref="DiscardRecord"/>).</summary>
        public static bool LastRunWasRecord { get; private set; }

        /// <summary>ReplayGhosts: the record run's ghost wasn't saved, so the record isn't kept either.</summary>
        public static void DiscardRecord() => LastRunWasRecord = false;

        /// <summary>The stopwatch in whole hundredths of a second, as it's shown.</summary>
        public static int RunHundredths => ToHundredths(RunSeconds);

        /// <summary>True once a run has been completed (the stopwatch stopped at Challenge Complete).</summary>
        public static bool RunCompleted => s_RunEnd >= 0f;

        /// <summary>The end point was reached (RoundTimer, on this machine): ask what's next.</summary>
        public static void ReportChallengeFinished()
        {
            if (!IsChallenge || s_ReachedEnd) return;
            s_ReachedEnd = true;
            if (RunRunning) s_RunEnd = Time.time; // reached the end point without a Challenge Complete: stop anyway
            ChallengeFinished?.Invoke();
        }

        /// <summary>LocalChallengeTracker: the player passed through the challenge's start flag.</summary>
        public static void OnRunStarted()
        {
            if (!IsChallenge || s_ReachedEnd) return;
            s_RunStart = Time.time;
            s_RunEnd = -1f;
            LastRunWasRecord = false;
            // Rocket Shoes (or any timed item) used just before the start flag still count against the run.
            s_RunUsedItem = LocalItemSlot.Local != null && LocalItemSlot.Local.State == LocalItemSlot.SlotState.Active;
        }

        /// <summary>LocalChallengeTracker: the run ended - completed (stop the clock, check the record) or not (back to 0).</summary>
        public static void OnRunEnded(bool completed)
        {
            if (!IsChallenge || !RunRunning) return;
            if (!completed)
            {
                s_RunStart = -1f; // left, died: wait for the start flag again
                return;
            }

            s_RunEnd = Time.time;
            float time = RunSeconds;
            LastRunWasRecord = !s_RunUsedItem && RunHundredths < BestHundredths(ChallengeId); // saved with its ghost (ReplayGhosts)

            AudioClip clip = VoiceCatalog.Get(LastRunWasRecord ? "new_record" : "complete");
            if (clip != null) AudioVolumeService.PlayOneShot(clip, AudioCategory.Voice, Vector3.zero);
            Debug.Log($"[Practice] {ChallengeId} completed in {FormatRunTime(time)}" +
                      (LastRunWasRecord ? " - new record!" : $" (best {FormatRunTime(BestTime(ChallengeId))})") +
                      (s_RunUsedItem ? " - an item was used, so it can't be a record." : "."));
            RunTimed?.Invoke(time, LastRunWasRecord);
        }

        /// <summary>"1:05.37" - minutes, seconds and hundredths.</summary>
        public static string FormatRunTime(float seconds) => FormatHundredths(ToHundredths(seconds));

        private static int ToHundredths(float seconds) => Mathf.FloorToInt(Mathf.Max(0f, seconds) * 100f + 0.0001f);

        /// <summary>"1:05.37" from whole hundredths of a second.</summary>
        public static string FormatHundredths(int hundredths)
        {
            int whole = hundredths / 100;
            return $"{whole / 60}:{whole % 60:00}.{hundredths % 100:00}";
        }

        // ---- Best times (the time in each challenge's replay ghost file) -------------------------------

        /// <summary>The best time shown before a challenge has a record: 9:59.99.</summary>
        public const int NoRecordHundredths = 59999;

        /// <summary>The player's best time for a challenge, in seconds (9:59.99 if they haven't set one).</summary>
        public static float BestTime(string challengeId) => BestHundredths(challengeId) / 100f;

        /// <summary>The best time as text, e.g. "0:42.37" (or "9:59.99").</summary>
        public static string BestTimeText(string challengeId) => FormatHundredths(BestHundredths(challengeId));

        private static int BestHundredths(string challengeId) =>
            string.IsNullOrEmpty(challengeId) ? NoRecordHundredths : ReplayGhosts.SavedHundredths(challengeId);

        /// <summary>True once the player has a best time on every challenge in the Practice Challenges list - what unlocks the staff ghosts.</summary>
        public static bool HasEveryRecord
        {
            get
            {
                ChallengeCatalog catalog = ChallengeCatalog.Load();
                if (catalog == null) return false;
                bool any = false;
                foreach (ChallengeCatalog.Entry entry in catalog.Challenges)
                {
                    if (entry == null || entry.prefab == null) continue;
                    if (BestHundredths(entry.id) >= NoRecordHundredths) return false;
                    any = true;
                }
                return any;
            }
        }
    }
}
