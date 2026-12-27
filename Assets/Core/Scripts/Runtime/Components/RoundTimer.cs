using System;
using System.Collections.Generic;
using UnityEngine;
using Fusion;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The round: its two countdowns, who has reached the end point, the team's target score, and what
    /// happens when the round ends. One per gameplay scene (placed in the Core scene, see ISceneSingleton).
    ///
    /// Networking (Photon Fusion, Shared mode): a scene object owned by the session's master client ("Is
    /// Master Client Object" on its NetworkObject), which runs everything below; everyone else reads the
    /// networked state. If the master client leaves, the next one carries on from the same state.
    ///
    /// TIMERS: the ROUND timer (Round Time rule) and the BONUS timer (Bonus Time rule) start together and
    /// count down side by side. The round ends when the round timer hits 0, or as soon as every player has
    /// reached the end point.
    ///
    /// FINISHING: a player who touches a <see cref="PlayerEndPoint"/> is asked "End Round Early?" (2026-12-17, InGameMenu -
    /// showing <see cref="CurrentFinishBonus"/>); on Yes they're finished for the round: they earn
    /// Bonus Points Per Second (rule, 10 by default) for every whole second left on the bonus timer (what
    /// the HUD shows), fade out (<see cref="PlayerFinishFade"/>), can't move, and can't wager any more.
    ///
    /// TARGET: the team target is the round's per-player target times the number of players. The per-player
    /// target is Average Target Score x (1 + (Target Score Growth - 1) x (round - 1)) - growing by the same step every
    /// round since 2026-11-22 (see MatchProgress.PerPlayerTarget).
    ///
    /// INTRO: a round starts in the Intro phase (not in practice, or with Play Intro unticked): the course
    /// flyover with "Press Any Key to Start" (<see cref="MatchIntro"/>). Timers don't run, nobody can move, bet
    /// or claim challenges. Each player's press reaches the master client (<see cref="ReportLocalIntroReady"/>);
    /// once every player in the session has pressed, the master switches to Countdown for everyone.
    ///
    /// COUNTDOWN: between the intro (or the scene loading, with Play Intro unticked) and Playing - the
    /// announcer's "3, 2, 1, PARKOUR!" (<see cref="RoundAnnouncer"/>). Still no timers, moving, betting or Esc
    /// menu. It lasts <see cref="CountdownSeconds"/> - the moment "PARKOUR!" starts in the 321 clip - and then
    /// the master switches to Playing. Not in practice.
    ///
    /// ROUND END: Playing -> Tallying (a short pause so the last bonus points reach everyone's score) ->
    /// Ended (the result: everyone's scores added up against the target, shown for a few seconds; every
    /// client records the results in MatchProgress, and every player's stats in MatchStats, at this point) ->
    /// the master client loads the Round Results scene if the team hit the target. If not, the match is over:
    /// the master switches to GameOver and every client opens the Game Results screen over this scene
    /// (<see cref="GameResults"/>, 2026-11-09 - it used to load the Final Score scene). The same happens after
    /// the last round of a game with Max Rounds set (2026-11-13), target hit or not.
    ///
    /// COMPETITIVE (2026-12-20, <see cref="IsCompetitive"/>): there's no team target (it's 0) and no failing - every round
    /// "passes", so the game always goes on to the next round (Round Results names the round's winner) until Max Rounds,
    /// then the Final Results scene crowns whoever has the most points over all the rounds. No Predictions Market.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class RoundTimer : CoreNetworkBehaviour, ISceneSingleton
    {
        #region Fields & Properties

        public enum RoundPhase
        {
            Playing = 0,
            Tallying = 1,
            Ended = 2,
            Intro = 3,     // before Playing: the course flyover, waiting for everyone to press a key (see MatchIntro)
            Countdown = 4, // after the intro, before Playing: "3, 2, 1, PARKOUR!" (see RoundAnnouncer)
            GameOver = 5   // after Ended when the target was missed: the match is over (see GameResults)
        }

        private const int MaxPlayers = 32;

        /// <summary>Seconds of "3, 2, 1" before the round starts: where "PARKOUR!" begins in the 321 voice clip.</summary>
        public const float CountdownSeconds = 1.05f; // 1.192 until 2026-11-30 (the user re-timed 321.mp3: 0 / 0.35 / 0.7 / 1.05 s)
        private const string RoundOverInputLock = "RoundOver";

        [Header("Configuration")]
        [Tooltip("Rules used when the scene is played directly (no Host Game rules). Normal defaults if left unassigned.")]
        [SerializeField] private GameRulesConfig gameRulesConfig;

        [Tooltip("Seconds between the round ending and its result being worked out (lets the last bonus points arrive).")]
        [SerializeField] private float tallySeconds = 1.5f;

        [Tooltip("Seconds the result is shown before everyone moves on to Round Results / Final Score.")]
        [SerializeField] private float resultSeconds = 4f;

        [Tooltip("Show the course flyover and wait for everyone to press a key before each round (never in practice).")]
        [SerializeField] private bool playIntro = true;

        /// <summary>The single RoundTimer for the current scene, once it has awoken.</summary>
        public static RoundTimer Instance { get; private set; }

        [Networked] private float NetTimeRemaining { get; set; }
        [Networked] private float NetBonusRemaining { get; set; }
        [Networked] private int NetPhase { get; set; }
        [Networked] private NetworkBool NetInitialized { get; set; }
        [Networked] private NetworkBool NetPassed { get; set; }
        [Networked] private int NetRoundNumber { get; set; }
        [Networked] private int NetPerPlayerTarget { get; set; }
        [Networked] private int NetFinalTeamTotal { get; set; }
        [Networked] private int NetFinalTeamTarget { get; set; }
        [Networked] private TickTimer NetPhaseTimer { get; set; }
        [Networked, Capacity(MaxPlayers)] private NetworkArray<int> NetFinishedIds => default;
        [Networked] private int NetFinishedCount { get; set; }
        [Networked, Capacity(MaxPlayers)] private NetworkArray<int> NetOutIds => default; // out of lives (also in NetFinishedIds)
        [Networked] private int NetOutCount { get; set; }
        [Networked, Capacity(MaxPlayers)] private NetworkArray<int> NetIntroReadyIds => default;
        [Networked] private int NetIntroReadyCount { get; set; }
        [Networked] private float NetElapsed { get; set; } // seconds of Playing so far (2026-12-20)

        private HostGameRulesData m_Rules;
        private float m_LastTimeRemaining = -1f;
        private float m_LastBonusRemaining = -1f;
        private int m_LastPhase = -1;
        private int m_LastFinishedKey;
        private int m_LastRoundKey;
        private int m_LastIntroReadyCount = -1;
        private bool m_LoadRequested;
        private bool m_ResultsRecorded;
        private readonly HashSet<ulong> m_FadedPlayers = new HashSet<ulong>();

        /// <summary>Seconds left in the round (0 until spawned).</summary>
        public float TimeRemaining => IsSpawned ? NetTimeRemaining : 0f;

        /// <summary>
        /// Seconds the round has been played (only counts while Playing; 0 until spawned). Competitive ties (2026-12-20):
        /// PlayerScore stamps each new score with this, so of two players on the same score, the one who got there first
        /// is ahead.
        /// </summary>
        public float ElapsedSeconds => IsSpawned ? NetElapsed : 0f;

        /// <summary>Seconds left on the bonus timer (0 until spawned).</summary>
        public float BonusTimeRemaining => IsSpawned ? NetBonusRemaining : 0f;

        public RoundPhase Phase => IsSpawned ? (RoundPhase)NetPhase : RoundPhase.Playing;

        /// <summary>True while the round is being played (not over).</summary>
        public bool IsPlaying => IsSpawned && NetInitialized && NetPhase == (int)RoundPhase.Playing;

        /// <summary>The round being played, starting at 1.</summary>
        public int RoundNumber => IsSpawned ? Mathf.Max(1, NetRoundNumber) : MatchProgress.RoundNumber;

        /// <summary>This round's target per player.</summary>
        public int PerPlayerTarget => IsSpawned ? NetPerPlayerTarget : 0;

        /// <summary>The team's target: per-player target x players in the game (fixed once the round has ended).</summary>
        public int TeamTarget => IsSpawned && (NetPhase == (int)RoundPhase.Ended || NetPhase == (int)RoundPhase.GameOver) ? NetFinalTeamTarget : PerPlayerTarget * Mathf.Max(1, CountPlayers());

        /// <summary>Only meaningful once <see cref="Phase"/> is Ended: whether the team hit the target.</summary>
        public bool TargetReached => IsSpawned && NetPassed;

        /// <summary>Only meaningful once <see cref="Phase"/> is Ended: the team's final total.</summary>
        public int FinalTeamTotal => IsSpawned ? NetFinalTeamTotal : 0;

        /// <summary>During the intro: how many players have pressed a key.</summary>
        public int IntroReadyCount => IsSpawned ? Mathf.Clamp(NetIntroReadyCount, 0, MaxPlayers) : 0;

        /// <summary>Players in the session right now.</summary>
        public int ActivePlayerCount => CountPlayers();

        /// <summary>Raised on every client when another player presses a key during the intro.</summary>
        public event Action IntroReadyChanged;

        /// <summary>Points per whole second left on the bonus timer when reaching the end point.</summary>
        public int BonusPointsPerSecond => Rules.BonusPointsPerSecond;

        /// <summary>
        /// What reaching the end point would pay right now: whole seconds left on the bonus timer x <see cref="BonusPointsPerSecond"/>
        /// (exactly what <see cref="ReportFinishedRpc"/> awards) - the "End Round Early?" question shows it (2026-12-17).
        /// </summary>
        public int CurrentFinishBonus => Mathf.CeilToInt(BonusTimeRemaining) * BonusPointsPerSecond;

        private HostGameRulesData Rules => m_Rules ??= MatchRules.Get(gameRulesConfig);

        /// <summary>A Competitive game (2026-12-20): no team target, every round goes on to the next.</summary>
        public bool IsCompetitive => !PracticeMode.IsActive && Rules.IsCompetitive;

        /// <summary>The game's Max Rounds (2026-11-13): it ends after this round even when the target is hit. 0 or less = No Limit.</summary>
        public int MaxRounds => Rules.MaxRounds;

        /// <summary>This is the game's last round (Max Rounds reached), whatever the score.</summary>
        public bool IsFinalRound => Rules.HasRoundLimit && RoundNumber >= Rules.MaxRounds;

        /// <summary>Raised on every client whenever the round time changes (previous, new).</summary>
        public event Action<float, float> TimeRemainingChanged;

        /// <summary>Raised on every client whenever the bonus time changes (previous, new).</summary>
        public event Action<float, float> BonusTimeRemainingChanged;

        /// <summary>Raised on every client when the round's phase changes.</summary>
        public event Action<RoundPhase> PhaseChanged;

        /// <summary>Raised on every client when someone reaches the end point.</summary>
        public event Action FinishedPlayersChanged;

        /// <summary>Raised on every client when the round number or target changes (normally once, at the start).</summary>
        public event Action RoundInfoChanged;

        /// <summary>Raised on every client when a player reaches the end point (player id, bonus points earned).</summary>
        public event Action<ulong, int> PlayerFinished;

        /// <summary>Raised on every client when a player runs out of lives and sits out the rest of the round.</summary>
        public event Action<ulong> PlayerOut;

        #endregion

        #region Unity & Network Lifecycle

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public override void OnNetworkSpawn()
        {
            m_Rules = MatchRules.Get(gameRulesConfig);

            if (IsOwner && !NetInitialized)
            {
                int round = Mathf.Max(1, MatchProgress.RoundNumber);
                NetTimeRemaining = Mathf.Max(1, m_Rules.RoundTimeSeconds);
                NetBonusRemaining = Mathf.Max(0, m_Rules.BonusTimeSeconds);
                NetRoundNumber = round;
                NetPerPlayerTarget = m_Rules.IsCompetitive ? 0 : MatchProgress.PerPlayerTarget(m_Rules, round); // Competitive: no target
                RoundPhase start = PracticeMode.IsActive ? RoundPhase.Playing : playIntro ? RoundPhase.Intro : RoundPhase.Countdown;
                NetPhase = (int)start;
                if (start == RoundPhase.Countdown) NetPhaseTimer = TickTimer.CreateFromSeconds(Runner, CountdownSeconds);
                NetFinishedCount = 0;
                NetOutCount = 0;
                NetIntroReadyCount = 0;
                NetElapsed = 0f;
                NetInitialized = true;
            }

            if (NetPhase == (int)RoundPhase.Intro) MatchIntro.Begin(this);
            if (!PracticeMode.IsActive) RoundAnnouncer.Begin(this); // the countdown, time callouts and "TIME!"

            // End points in the scene itself (maps placed by hand); MatchLayout does the same for its map.
            PlayerEndPoint.SetUpAllInLoadedScenes();

            DetectChanges();
        }

        public override void FixedUpdateNetwork()
        {
            if (!IsOwner || !NetInitialized) return;
            if (PracticeMode.IsActive) return; // no time limit - the round never ends

            switch ((RoundPhase)NetPhase)
            {
                case RoundPhase.Intro:
                    if (EveryoneIntroReady())
                    {
                        NetPhase = (int)RoundPhase.Countdown;
                        NetPhaseTimer = TickTimer.CreateFromSeconds(Runner, CountdownSeconds);
                        Debug.Log($"[Round] Everyone's ready - round {NetRoundNumber} countdown.", this);
                    }
                    break;

                case RoundPhase.Countdown:
                    if (NetPhaseTimer.ExpiredOrNotRunning(Runner))
                    {
                        NetPhase = (int)RoundPhase.Playing;
                        Debug.Log($"[Round] Round {NetRoundNumber} starts.", this);
                    }
                    break;

                case RoundPhase.Playing:
                    NetElapsed += Runner.DeltaTime;
                    NetTimeRemaining = Mathf.Max(0f, NetTimeRemaining - Runner.DeltaTime);
                    NetBonusRemaining = Mathf.Max(0f, NetBonusRemaining - Runner.DeltaTime);
                    if (NetTimeRemaining <= 0f || EveryoneFinished())
                    {
                        NetPhase = (int)RoundPhase.Tallying;
                        NetPhaseTimer = TickTimer.CreateFromSeconds(Runner, tallySeconds);
                    }
                    break;

                case RoundPhase.Tallying:
                    if (NetPhaseTimer.ExpiredOrNotRunning(Runner))
                    {
                        int total = ComputeTeamTotal();
                        int target = NetPerPlayerTarget * Mathf.Max(1, CountPlayers());
                        NetFinalTeamTotal = total;
                        NetFinalTeamTarget = target;
                        NetPassed = IsCompetitive || total >= target; // Competitive: no failing - on to the next round
                        NetPhase = (int)RoundPhase.Ended;
                        NetPhaseTimer = TickTimer.CreateFromSeconds(Runner, resultSeconds);
                        Debug.Log(IsCompetitive
                            ? $"[Round] Round {NetRoundNumber} over (competitive)."
                            : $"[Round] Round {NetRoundNumber} over: team scored {total} of {target} - {(NetPassed ? "target reached" : "target missed")}.", this);
                    }
                    break;

                case RoundPhase.Ended:
                    if (!m_LoadRequested && NetPhaseTimer.ExpiredOrNotRunning(Runner))
                    {
                        // Target missed, or the last round of a game with Max Rounds (2026-11-13): the match is
                        // over - everyone gets the Game Results screen, here.
                        bool lastRound = Rules.HasRoundLimit && NetRoundNumber >= Rules.MaxRounds;
                        if (!NetPassed || lastRound)
                        {
                            NetPhase = (int)RoundPhase.GameOver;
                            Debug.Log($"[Round] Game over after round {NetRoundNumber}" +
                                      (NetPassed ? $" - that was the last of {Rules.MaxRounds}." : "."), this);

                            // Everyone to the Final Results scene (2026-12-11). If it can't be loaded, the old Game
                            // Results screen opens over this scene instead (OnPhaseChangedLocally).
                            m_LoadRequested = true;
                            string results = FusionSessionService.FinalResultsSceneName;
                            if (!FusionSessionService.HasInstance || !FusionSessionService.Instance.LoadSceneForEveryone(results))
                            {
                                Debug.LogError($"[Round] Couldn't load '{results}' - is it in the Build Settings? Showing the results here instead.", this);
                            }
                            break;
                        }

                        m_LoadRequested = true;
                        string next = FusionSessionService.RoundResultsSceneName;
                        if (!FusionSessionService.HasInstance || !FusionSessionService.Instance.LoadSceneForEveryone(next))
                        {
                            Debug.LogError($"[Round] Couldn't load '{next}' - is it in the Build Settings?", this);
                        }
                    }
                    break;
            }
        }

        public override void Render()
        {
            DetectChanges();
        }

        #endregion

        #region Finishing

        /// <summary>Whether this player has reached the end point this round.</summary>
        public bool IsPlayerFinished(ulong playerId)
        {
            if (!IsSpawned || playerId == 0) return false;
            int count = Mathf.Clamp(NetFinishedCount, 0, MaxPlayers);
            for (int i = 0; i < count; i++)
            {
                if ((ulong)NetFinishedIds[i] == playerId) return true;
            }
            return false;
        }

        /// <summary>Whether this client's own player has reached the end point.</summary>
        public bool LocalPlayerFinished => IsPlayerFinished(NetworkPlayers.LocalClientId);

        /// <summary>Called by PlayerEndPoint on the touching player's own machine.</summary>
        public void ReportLocalPlayerFinished()
        {
            if (PracticeMode.IsActive)
            {
                // Practice Map: the end point does nothing. Practice Challenges: stop the clock, ask "Retry?".
                PracticeMode.ReportChallengeFinished();
                return;
            }
            if (!IsPlaying || LocalPlayerFinished) return;
            ReportFinishedRpc();
        }

        /// <summary>
        /// Puts <paramref name="seconds"/> back on the round clock - a challenge's time bonus (ChallengeManager, 2026-12-07:
        /// the first time anyone completes a challenge, the team gets 10 s for a 16, 20 s for a 32). Only while the
        /// round is being played; the bonus timer isn't touched. Any machine can call it; the owner applies it.
        /// </summary>
        public void AddRoundTime(float seconds)
        {
            if (!IsSpawned || seconds <= 0f) return;
            if (IsOwner) ApplyAddedTime(seconds);
            else AddRoundTimeRpc(seconds);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void AddRoundTimeRpc(float seconds) => ApplyAddedTime(seconds);

        private void ApplyAddedTime(float seconds)
        {
            if (!NetInitialized || NetPhase != (int)RoundPhase.Playing) return;
            NetTimeRemaining += seconds;
            Debug.Log($"[Round] +{seconds:0} s on the clock (challenge time bonus) - {NetTimeRemaining:0} s left.", this);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void ReportFinishedRpc(RpcInfo info = default)
        {
            ulong playerId = NetworkPlayers.ToClientId(info.Source);
            if (playerId == 0) playerId = NetworkPlayers.ToClientId(Runner.LocalPlayer);
            if (playerId == 0 || NetPhase != (int)RoundPhase.Playing || IsPlayerFinished(playerId)) return;

            int count = Mathf.Clamp(NetFinishedCount, 0, MaxPlayers);
            if (count >= MaxPlayers) return;
            NetFinishedIds.Set(count, (int)playerId);
            NetFinishedCount = count + 1;

            // Whole seconds as shown on the HUD's bonus timer.
            int bonus = Mathf.CeilToInt(NetBonusRemaining) * Rules.BonusPointsPerSecond;
            if (bonus > 0 && NetworkPlayers.TryGetComponent(playerId, out PlayerScore score))
            {
                score.AddScore(bonus);
            }

            PlayerFinishedRpc((int)playerId, bonus);
            DetectChanges();
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void PlayerFinishedRpc(int playerId, int bonusPoints)
        {
            PointsBreakdown.Add(playerId, PointsSource.BonusTime, bonusPoints); // Game Results' "★ FROM BONUS TIME"
            PlayerFinished?.Invoke((ulong)playerId, bonusPoints);
        }

        /// <summary>Whether this player has run out of lives this round (they also count as finished).</summary>
        public bool IsPlayerOut(ulong playerId)
        {
            if (!IsSpawned || playerId == 0) return false;
            int count = Mathf.Clamp(NetOutCount, 0, MaxPlayers);
            for (int i = 0; i < count; i++)
            {
                if ((ulong)NetOutIds[i] == playerId) return true;
            }
            return false;
        }

        /// <summary>
        /// This machine's player lost their last life (GameManager): they sit out the rest of the round. They're
        /// added to the finished players - no bonus points - so they can't score, wager or take items any more, and
        /// the round ends once everyone has finished or is out. Their points still count for the team.
        /// </summary>
        public void ReportLocalPlayerOut()
        {
            if (PracticeMode.IsActive || !IsPlaying || LocalPlayerFinished) return;
            ReportOutRpc();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void ReportOutRpc(RpcInfo info = default)
        {
            ulong playerId = NetworkPlayers.ToClientId(info.Source);
            if (playerId == 0) playerId = NetworkPlayers.ToClientId(Runner.LocalPlayer);
            if (playerId == 0 || NetPhase != (int)RoundPhase.Playing || IsPlayerFinished(playerId)) return;

            int count = Mathf.Clamp(NetFinishedCount, 0, MaxPlayers);
            if (count >= MaxPlayers) return;
            NetFinishedIds.Set(count, (int)playerId);
            NetFinishedCount = count + 1;

            int outCount = Mathf.Clamp(NetOutCount, 0, MaxPlayers);
            if (outCount < MaxPlayers)
            {
                NetOutIds.Set(outCount, (int)playerId);
                NetOutCount = outCount + 1;
            }

            PlayerOutRpc((int)playerId);
            DetectChanges();
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void PlayerOutRpc(int playerId)
        {
            PlayerOut?.Invoke((ulong)playerId);
        }

        private bool EveryoneFinished()
        {
            int players = 0;
            foreach (PlayerRef player in Runner.ActivePlayers)
            {
                if (!IsPlayerFinished(NetworkPlayers.ToClientId(player))) return false;
                players++;
            }
            return players > 0;
        }

        #endregion

        #region Intro

        /// <summary>This machine's player pressed a key on the intro (MatchIntro).</summary>
        public void ReportLocalIntroReady()
        {
            if (!IsSpawned || NetPhase != (int)RoundPhase.Intro) return;
            IntroReadyRpc();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void IntroReadyRpc(RpcInfo info = default)
        {
            ulong playerId = NetworkPlayers.ToClientId(info.Source);
            if (playerId == 0) playerId = NetworkPlayers.ToClientId(Runner.LocalPlayer);
            if (playerId == 0 || NetPhase != (int)RoundPhase.Intro || IsIntroReady(playerId)) return;

            int count = Mathf.Clamp(NetIntroReadyCount, 0, MaxPlayers);
            if (count >= MaxPlayers) return;
            NetIntroReadyIds.Set(count, (int)playerId);
            NetIntroReadyCount = count + 1;
            DetectChanges();
        }

        /// <summary>
        /// The master client's safety net (MatchIntro, 2026-12-27): the time to press a key ran out a good while ago and
        /// someone's machine still hasn't said it's ready - the countdown starts without it. Does nothing on other machines.
        /// </summary>
        public void StopWaitingForIntro()
        {
            if (!IsSpawned || !IsOwner || !NetInitialized || NetPhase != (int)RoundPhase.Intro) return;
            NetPhase = (int)RoundPhase.Countdown;
            NetPhaseTimer = TickTimer.CreateFromSeconds(Runner, CountdownSeconds);
            Debug.Log($"[Round] Not everyone answered - round {NetRoundNumber} countdown anyway.", this);
        }

        private bool IsIntroReady(ulong playerId)
        {
            int count = Mathf.Clamp(NetIntroReadyCount, 0, MaxPlayers);
            for (int i = 0; i < count; i++)
            {
                if ((ulong)NetIntroReadyIds[i] == playerId) return true;
            }
            return false;
        }

        /// <summary>Every player in the session (not just everyone who ever pressed) has pressed a key.</summary>
        private bool EveryoneIntroReady()
        {
            int players = 0;
            foreach (PlayerRef player in Runner.ActivePlayers)
            {
                if (!IsIntroReady(NetworkPlayers.ToClientId(player))) return false;
                players++;
            }
            return players > 0;
        }

        #endregion

        #region Team Score

        /// <summary>Everyone's current score added up.</summary>
        public static int ComputeTeamTotal()
        {
            int total = 0;
            foreach (ulong id in NetworkPlayers.Ids)
            {
                if (NetworkPlayers.TryGetComponent(id, out PlayerScore score)) total += score.Score;
            }
            return total;
        }

        private int CountPlayers()
        {
            if (Runner == null) return NetworkPlayers.Count;
            int count = 0;
            foreach (PlayerRef _ in Runner.ActivePlayers) count++;
            return count;
        }

        #endregion

        #region Change Detection

        private void DetectChanges()
        {
            if (!IsSpawned || !NetInitialized) return;

            float time = NetTimeRemaining;
            if (!Mathf.Approximately(time, m_LastTimeRemaining))
            {
                float previous = m_LastTimeRemaining < 0f ? time : m_LastTimeRemaining;
                m_LastTimeRemaining = time;
                TimeRemainingChanged?.Invoke(previous, time);
            }

            float bonus = NetBonusRemaining;
            if (!Mathf.Approximately(bonus, m_LastBonusRemaining))
            {
                float previous = m_LastBonusRemaining < 0f ? bonus : m_LastBonusRemaining;
                m_LastBonusRemaining = bonus;
                BonusTimeRemainingChanged?.Invoke(previous, bonus);
            }

            int roundKey = NetRoundNumber * 1000003 + NetPerPlayerTarget;
            if (roundKey != m_LastRoundKey)
            {
                m_LastRoundKey = roundKey;
                RoundInfoChanged?.Invoke();
            }

            if (NetIntroReadyCount != m_LastIntroReadyCount)
            {
                m_LastIntroReadyCount = NetIntroReadyCount;
                IntroReadyChanged?.Invoke();
            }

            int finishedKey = BuildFinishedKey();
            if (finishedKey != m_LastFinishedKey)
            {
                m_LastFinishedKey = finishedKey;
                FadeFinishedPlayers();
                FinishedPlayersChanged?.Invoke();
            }
            else if (m_FadedPlayers.Count < Mathf.Clamp(NetFinishedCount, 0, MaxPlayers))
            {
                FadeFinishedPlayers(); // a finished player's avatar wasn't registered yet last time
            }

            int phase = NetPhase;
            if (phase != m_LastPhase)
            {
                m_LastPhase = phase;
                OnPhaseChangedLocally((RoundPhase)phase);
                PhaseChanged?.Invoke((RoundPhase)phase);
            }
        }

        private int BuildFinishedKey()
        {
            unchecked
            {
                int count = Mathf.Clamp(NetFinishedCount, 0, MaxPlayers);
                int key = count;
                for (int i = 0; i < count; i++) key = key * 31 + NetFinishedIds[i];
                return key;
            }
        }

        /// <summary>Fades out (on this client) every finished player not faded yet; freezes this client's own player if it's one of them.</summary>
        private void FadeFinishedPlayers()
        {
            int count = Mathf.Clamp(NetFinishedCount, 0, MaxPlayers);
            for (int i = 0; i < count; i++)
            {
                ulong id = (ulong)NetFinishedIds[i];
                if (m_FadedPlayers.Contains(id)) continue;
                if (!NetworkPlayers.TryGet(id, out CorePlayerManager player) || player == null) continue;

                m_FadedPlayers.Add(id);
                PlayerFinishFade.Begin(player);
            }
        }

        private void OnPhaseChangedLocally(RoundPhase phase)
        {
            // The intro and the countdown handle their own locks (MatchIntro, RoundAnnouncer).
            if (phase == RoundPhase.Playing || phase == RoundPhase.Intro || phase == RoundPhase.Countdown) return;

            // The round is over for everyone - nobody moves any more.
            CorePlayerManager local = NetworkPlayers.Local;
            if (local != null) local.SetInputLock(RoundOverInputLock, true);

            // (GameOver too, in case this machine never saw Ended - only the first call records anything.)
            if (phase == RoundPhase.Ended || phase == RoundPhase.GameOver) RecordResults();
            if (phase == RoundPhase.GameOver) StartCoroutine(ResultsHereIfStillHere());
        }

        /// <summary>
        /// Game over: the master loads the Final Results scene for everyone. Should that not happen (the scene isn't in the
        /// build), the Game Results table opens over this scene after a few seconds, as it did before 2026-12-11.
        /// </summary>
        private System.Collections.IEnumerator ResultsHereIfStillHere()
        {
            yield return new WaitForSecondsRealtime(4f);
            if (this != null && isActiveAndEnabled) GameResults.Begin(this);
        }

        /// <summary>Every client writes the same results into MatchProgress before the scene changes.</summary>
        private void RecordResults()
        {
            if (m_ResultsRecorded) return;
            m_ResultsRecorded = true;

            var results = new List<RoundResultEntry>();
            foreach (ulong id in NetworkPlayers.Ids)
            {
                if (!NetworkPlayers.TryGetComponent(id, out PlayerScore score)) continue;
                results.Add(new RoundResultEntry
                {
                    PlayerId = (int)id,
                    Name = NetworkPlayers.GetPlayerLabel(id),
                    Score = score.Score,
                    PlayerNumber = NetworkPlayers.GetPlayerNumber(id),
                    ScoreReachedAt = score.ScoreReachedAt
                });
            }

            int localScore = 0;
            if (NetworkPlayers.Local != null && NetworkPlayers.TryGetComponent(NetworkPlayers.Local.OwnerClientId, out PlayerScore localPlayerScore))
            {
                localScore = localPlayerScore.Score;
            }

            int round = Mathf.Max(1, NetRoundNumber);
            int players = Mathf.Max(1, CountPlayers());
            bool competitive = IsCompetitive;
            int nextTarget = competitive ? 0 : MatchProgress.PerPlayerTarget(Rules, round + 1) * players;

            MatchStats.Capture(round, NetPassed, NetFinalTeamTotal, NetFinalTeamTarget); // for the Game Results screen
            // Competitive: nothing carries over - everyone starts every round at 0.
            MatchProgress.RecordRoundEnd(round, NetPassed, NetFinalTeamTotal, NetFinalTeamTarget, nextTarget,
                results, localScore, competitive ? 0 : MatchProgress.CarryOverPercentFor(Rules)); // the growth's percent (2026-12-11)

            // The Predictions Market's three wagers for the Round Results screen (master client; the game goes on). Not in Competitive.
            bool lastRound = Rules.HasRoundLimit && round >= Rules.MaxRounds;
            if (NetPassed && !lastRound && !competitive) PredictionMarket.OfferAfterRound(round, Rules, players);
        }

        #endregion
    }
}
