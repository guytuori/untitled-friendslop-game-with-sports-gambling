using UnityEngine;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The 15 seconds a player gets wherever everyone has to wait for them (2026-12-27, the user: "either you're at your
    /// computer or you're not"): picking a map (MapSelectController), the Predictions Market / Round Results
    /// (RoundResultsController), and "Press Any Key to Start" once the flyover has arrived (MatchIntro).
    ///
    /// Every machine times its own player and answers for them when the time is up (Random, No Purchase, ready). In case a
    /// machine doesn't manage even that (frozen, a debugger, a dying connection), the master client goes on without it a
    /// little later - <see cref="GraceSeconds"/>, or <see cref="LoadingGraceSeconds"/> where players may still be loading a map.
    ///
    /// This class is the clock and its "Time left: 12" line (red for the last 5 seconds). Unscaled time.
    /// </summary>
    public class IdleCountdown
    {
        /// <summary>How long a player has.</summary>
        public const float Seconds = 15f;

        /// <summary>How much longer the master client waits for a machine that hasn't answered.</summary>
        public const float GraceSeconds = 10f;

        /// <summary>The same on the ready screen, where a slower machine may still be loading the map.</summary>
        public const float LoadingGraceSeconds = 30f;

        private const int UrgentSeconds = 5;
        private static readonly Color NormalColor = new Color(0.85f, 0.85f, 0.85f);
        private static readonly Color UrgentColor = new Color(1f, 0.45f, 0.35f);

        private float m_Deadline = -1f;
        private int m_Shown = -1;

        /// <summary>The "Time left: 12" line. Empty (but keeping its place) while the clock isn't running or has run out.</summary>
        public Label Label { get; }

        public IdleCountdown(int fontSize)
        {
            Label = new Label("") { pickingMode = PickingMode.Ignore };
            Label.style.fontSize = fontSize;
            Label.style.color = NormalColor;
            Label.style.unityTextAlign = TextAnchor.MiddleCenter;
            Label.style.minHeight = Mathf.Ceil(fontSize * 1.35f);
        }

        /// <summary>The clock has been started.</summary>
        public bool Started => m_Deadline >= 0f;

        /// <summary>The clock was started and has run out.</summary>
        public bool Expired => Started && Time.unscaledTime >= m_Deadline;

        /// <summary>The clock ran out at least <paramref name="seconds"/> ago (the master client's safety net).</summary>
        public bool ExpiredFor(float seconds) => Started && Time.unscaledTime >= m_Deadline + seconds;

        /// <summary>Starts the clock, if it isn't already going.</summary>
        public void Start()
        {
            if (!Started) Restart();
        }

        /// <summary>Starts the clock from the full time.</summary>
        public void Restart() => m_Deadline = Time.unscaledTime + Seconds;

        /// <summary>Call every frame: keeps the line up to date. <paramref name="visible"/> false clears it.</summary>
        public void Refresh(bool visible = true)
        {
            int left = visible && Started && !Expired ? Mathf.CeilToInt(m_Deadline - Time.unscaledTime) : 0;
            if (left == m_Shown) return;
            m_Shown = left;
            Label.text = left > 0 ? Loc.F("Time left: {0}", left) : "";
            Label.style.color = left <= UrgentSeconds ? UrgentColor : NormalColor;
        }
    }
}
