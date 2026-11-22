using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The wager ticker: offers wagers about players while the round plays on (nothing pauses), takes
    /// everyone's YES/NO bets, and pays them out.
    ///
    /// WHERE WAGERS COME FROM: the master list in WagerCatalog (built from wagers.txt). A wager is offered
    /// about a player when they do one of its trigger actions (jump, start walking, get on a rail / wall /
    /// vertical pole / horizontal pole - reported by their LocalActionTracker), or, for the "no particular
    /// trigger" ones, every so often about a random player. Challenge-only wagers (!CHALLENGE! in the text
    /// file) are only offered about a player who's in a challenge, and run until that challenge ends. New
    /// wagers come at most every <see cref="minSpawnInterval"/>-<see cref="maxSpawnInterval"/> seconds,
    /// whatever happens, so 16 people jumping at once doesn't bury everyone in wagers (2.5 s since 2026-11-17, 3.5 s since 2026-11-22).
    /// The number is rolled from the wager's own span ([1-100] in the text file), never at or below what the
    /// player has already done.
    ///
    /// WINDOW WAGERS ("in the next [40-90] seconds", added 2026-10-30): the window's length is rolled from its
    /// own span too (never longer than the round has left), progress counts from what the player had done
    /// when it was offered (except score ones - "achieve a score of N" is the score itself), and it settles
    /// NO when the window runs out.
    ///
    /// PRICES (2026-11-17, like a prediction market): a share costs its price and a winning share pays 100. The
    /// YES price is set once, when the wager is offered, from how likely the player is to make it (PredictionOdds:
    /// their rate so far this match against the time the wager runs, kept to 20-80 with a random swing); NO is
    /// 100 - YES. Prices never change after that, and betting is only open for the first third of the wager's time
    /// (at most <see cref="maxBettingSeconds"/>), so nobody can buy once the outcome is obvious. One purchase per
    /// player per wager: YES or NO, as many shares as the HUD's Purchase Multiplier (x1 / x2 / x3; x5 dropped 2026-11-22).
    ///
    /// SETTLING: a wager settles YES the moment the player gets there (except "end with a score", which only
    /// settles at the end), challenge wagers settle when that challenge ends, and everything left settles
    /// when the round ends (before RoundTimer adds up the team score). Wagers nobody bet on just disappear
    /// once betting on them closes.
    ///
    /// Who can bet: anyone still in the round, except on wagers about themselves - unless they're the only
    /// player in the session (so solo testing works).
    ///
    /// Networking (Photon Fusion, Shared mode): a master-client scene singleton like RoundTimer. The open
    /// wagers are networked (everyone sees the same ticker and prices); bets go to the master client by RPC.
    /// The bets themselves only live on the master client, so a master change mid-round loses open bets.
    /// Added to the Core scene by Friendslop > Refresh Everything From Assets. WagerHUD draws it.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class WagerManager : CoreNetworkBehaviour, ISceneSingleton
    {
        #region Fields & Properties

        public const int MaxWagers = 24;

        /// <summary>One open wager, as everyone sees it.</summary>
        public struct WagerState : INetworkStruct
        {
            public int Id;
            public int TemplateIndex;
            public int SubjectId;
            /// <summary>The rolled number, in the units the text shows (seconds, jumps, points).</summary>
            public int Target;
            /// <summary>Challenge and window wagers: the stat's value when the wager was made (progress counts from there).</summary>
            public int Baseline;
            /// <summary>Window wagers: the rolled window length (seconds, as the text shows it).</summary>
            public int WindowSeconds;
            /// <summary>Window wagers: runs out when the window does (not running for other wagers).</summary>
            public TickTimer WindowEnd;
            public int YesCost;
            public int NoCost;
            public TickTimer BetWindow;
            public NetworkBool Active;
        }

        /// <summary>What WagerHUD needs to show one wager.</summary>
        public struct WagerView
        {
            public int Id;
            public ulong SubjectId;
            public string Text;
            public int YesCost;
            public int NoCost;
            public bool BettingOpen;
            /// <summary>Seconds left to bet on it (0 once closed).</summary>
            public float BettingSecondsLeft;
        }

        /// <summary>How an open wager is going, for the phone (every client can work it out).</summary>
        public struct WagerProgress
        {
            /// <summary>What the player has done towards it so far (seconds for time stats, points for score).</summary>
            public float Done;
            /// <summary>What it takes (same units).</summary>
            public float Target;
            public bool IsSeconds;
            /// <summary>Seconds until it runs out; infinity for challenge ones (they end with the challenge).</summary>
            public float SecondsLeft;
        }

        /// <summary>What a winning share pays (and so the most a share can cost).</summary>
        public const int SharePayout = 100;

        /// <summary>Most shares one purchase can be (the HUD's x3; x5 dropped 2026-11-22 - opening a game on quick x5s farmed too many points).</summary>
        public const int MaxSharesPerPurchase = 3;

        [Header("Pacing")]
        [Tooltip("Shortest gap between two new wagers (seconds).")]
        [SerializeField] private float minSpawnInterval = 3.5f;
        [Tooltip("Longest gap between two new wagers when something is happening (seconds).")]
        [SerializeField] private float maxSpawnInterval = 3.5f;
        [Tooltip("Seconds into a round before the first wager.")]
        [SerializeField] private float firstWagerDelay = 5f;
        [Tooltip("At least this many seconds between 'no particular trigger' wagers.")]
        [SerializeField] private float idleWagerInterval = 7f;
        [Tooltip("A trigger action only counts for this many seconds while waiting for the cooldown.")]
        [SerializeField] private float triggerMemorySeconds = 3f;

        [Header("Betting")]
        [Tooltip("Betting on a wager is open for this share of its time (window / challenge length / 30 s for round ones)...")]
        [SerializeField] private float bettingFraction = 1f / 3f;
        [Tooltip("...but never longer than this many seconds, nor shorter than the minimum.")]
        [SerializeField] private float maxBettingSeconds = 10f;
        [SerializeField] private float minBettingSeconds = 3f;
        [Tooltip("Window wagers ('in the next N seconds') must end at least this many seconds before the round does.")]
        [SerializeField] private float windowEndMargin = 5f;

        public static WagerManager Instance { get; private set; }

        [Networked, Capacity(MaxWagers)] private NetworkArray<WagerState> NetWagers => default;
        [Networked] private int NetNextId { get; set; }
        [Networked] private NetworkBool NetRoundSettled { get; set; }

        /// <summary>Raised on every client when the open wagers or their prices change.</summary>
        public event Action WagersChanged;

        /// <summary>Raised on this client when the master accepted one of this player's bets (wager id, yes?, shares, cost).</summary>
        public event Action<int, bool, int, int> LocalBetAccepted;

        /// <summary>
        /// Raised on every client when the master accepted anyone's bet (player id, wager id, yes?, cost) - so each
        /// phone can show other players' predictions too (2026-11-10, WagerHUD).
        /// </summary>
        public event Action<int, int, bool, int, int> BetAccepted; // player id, wager id, yes?, shares, cost

        /// <summary>Raised on this client when the master turned down one of this player's bets (wager id, reason).</summary>
        public event Action<int, string> LocalBetRejected;

        /// <summary>Raised on every client when a wager settles (wager id, YES won?, refunded?).</summary>
        public event Action<int, bool, bool> WagerSettled;

        // Master-only bookkeeping.
        private readonly Dictionary<int, Dictionary<ulong, (bool Yes, int Shares, int Cost)>> m_Bets = new Dictionary<int, Dictionary<ulong, (bool, int, int)>>();
        private readonly List<(ulong Player, WagerTrigger Trigger, float Time)> m_PendingTriggers = new List<(ulong, WagerTrigger, float)>();
        private float m_NextSpawnTime;
        private float m_NextUpdateTime;
        private float m_LastUpdateTime;
        private float m_LastIdleWagerTime = float.NegativeInfinity;
        private bool m_SpawnClockStarted;

        private int m_LastChangeKey;
        private WagerCatalog m_Catalog;

        private WagerCatalog Catalog => m_Catalog != null ? m_Catalog : (m_Catalog = WagerCatalog.Load());


        #endregion

        #region Lifecycle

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
            WagerStats.Clear(); // tallies are per round
            PredictionOdds.BeginRound();
            WagerStats.TriggersReported += HandleTriggersReported;
            WagerStats.Reported += HandleStatsReported;

            if (Catalog == null)
            {
                Debug.LogWarning("[Wagers] There's no WagerCatalog yet - run Friendslop > Wagers > Update Wager Master List From Text File.", this);
            }
            DetectChanges();
        }

        public override void OnNetworkDespawn()
        {
            WagerStats.TriggersReported -= HandleTriggersReported;
            WagerStats.Reported -= HandleStatsReported;
        }

        public override void FixedUpdateNetwork()
        {
            if (!IsOwner) return;
            if (PracticeMode.IsActive) return; // no wagers in practice
            float now = Runner.SimulationTime;

            if (!m_SpawnClockStarted)
            {
                m_SpawnClockStarted = true;
                m_NextSpawnTime = now + firstWagerDelay;
            }

            RoundTimer round = RoundTimer.Instance;
            if (round != null && round.IsSpawned && !round.IsPlaying)
            {
                // Round over: settle everything before the team score is added up.
                if (!NetRoundSettled)
                {
                    NetRoundSettled = true;
                    SettleAll();
                    PredictionOdds.EndRound(now);
                }
                return;
            }

            if (now >= m_NextUpdateTime)
            {
                float step = m_LastUpdateTime > 0f ? Mathf.Min(1f, now - m_LastUpdateTime) : 0f;
                m_LastUpdateTime = now;
                m_NextUpdateTime = now + 0.25f;
                if (round == null || round.IsPlaying) PredictionOdds.Tick(step);
                UpdateOpenWagers();
            }

            if (now >= m_NextSpawnTime)
            {
                m_PendingTriggers.RemoveAll(t => now - t.Time > triggerMemorySeconds);
                m_NextSpawnTime = TrySpawn(now) ? now + Random.Range(minSpawnInterval, maxSpawnInterval) : now + 0.5f;
            }
        }

        public override void Render()
        {
            DetectChanges();
        }

        #endregion

        #region Reading (every client)

        /// <summary>Every open wager, oldest first.</summary>
        public List<WagerView> GetOpenWagers()
        {
            var list = new List<WagerView>();
            if (!IsSpawned || Catalog == null) return list;

            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active) continue;
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (template == null) continue;

                list.Add(new WagerView
                {
                    Id = s.Id,
                    SubjectId = (ulong)s.SubjectId,
                    Text = WagerCatalog.Format(template, NetworkPlayers.GetDisplayName((ulong)s.SubjectId), s.Target, s.WindowSeconds),
                    YesCost = s.YesCost,
                    NoCost = s.NoCost,
                    BettingOpen = !s.BetWindow.ExpiredOrNotRunning(Runner),
                    BettingSecondsLeft = s.BetWindow.IsRunning ? (s.BetWindow.RemainingTime(Runner) ?? 0f) : 0f
                });
            }
            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }

        /// <summary>How an open wager is going (progress, target, time left) - false once it has settled.</summary>
        public bool TryGetProgress(int wagerId, out WagerProgress progress)
        {
            progress = default;
            if (!IsSpawned || Catalog == null) return false;
            int slot = FindSlot(wagerId);
            if (slot < 0) return false;
            WagerState s = NetWagers[slot];
            WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
            if (template == null) return false;

            float scale = template.IsSeconds ? 0.1f : 1f;
            progress.Done = Mathf.Max(0, Progress(s, template)) * scale;
            progress.Target = TargetUnits(s, template) * scale;
            progress.IsSeconds = template.IsSeconds;
            if (template.scope == WagerScope.Window) progress.SecondsLeft = s.WindowEnd.IsRunning ? (s.WindowEnd.RemainingTime(Runner) ?? 0f) : 0f;
            else if (template.scope == WagerScope.Round) progress.SecondsLeft = RoundTimer.Instance != null ? RoundTimer.Instance.TimeRemaining : float.PositiveInfinity;
            else progress.SecondsLeft = float.PositiveInfinity;
            return true;
        }

        /// <summary>Whether this player may bet on wagers about <paramref name="subjectId"/> (never yourself, unless you're alone).</summary>
        public bool CanBetOnSubject(ulong bettorId, ulong subjectId)
        {
            return bettorId != subjectId || CountActivePlayers() <= 1;
        }

        private void DetectChanges()
        {
            if (!IsSpawned) return;
            int key = 17;
            unchecked
            {
                for (int i = 0; i < MaxWagers; i++)
                {
                    WagerState s = NetWagers[i];
                    if (!s.Active) continue;
                    key = key * 31 + s.Id;
                    key = key * 31 + s.YesCost;
                    key = key * 31 + s.NoCost;
                    key = key * 31 + (s.BetWindow.ExpiredOrNotRunning(Runner) ? 1 : 0);
                    key = key * 31 + (s.BetWindow.IsRunning ? Mathf.CeilToInt(s.BetWindow.RemainingTime(Runner) ?? 0f) : 0);
                }
            }
            if (key == m_LastChangeKey) return;
            m_LastChangeKey = key;
            WagersChanged?.Invoke();
        }

        #endregion

        #region Betting

        /// <summary>Called by WagerHUD when this player buys YES or NO shares on a wager (1-5 at a time).</summary>
        public void PlaceBet(int wagerId, bool yes, int shares = 1)
        {
            if (!IsSpawned) return;
            PlaceBetRpc(wagerId, yes, Mathf.Clamp(shares, 1, MaxSharesPerPurchase));
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void PlaceBetRpc(int wagerId, NetworkBool yes, int shares, RpcInfo info = default)
        {
            shares = Mathf.Clamp(shares, 1, MaxSharesPerPurchase);
            ulong bettor = NetworkPlayers.ToClientId(info.Source);
            if (bettor == 0) bettor = NetworkPlayers.ToClientId(Runner.LocalPlayer);

            int slot = FindSlot(wagerId);
            if (slot < 0) { BetRejectedRpc((int)bettor, wagerId, "That prediction has already settled."); return; }

            WagerState s = NetWagers[slot];
            if (s.BetWindow.ExpiredOrNotRunning(Runner)) { BetRejectedRpc((int)bettor, wagerId, "Predictions on that have closed."); return; }
            if (!ChallengeManager.IsRoundOpenFor(bettor)) { BetRejectedRpc((int)bettor, wagerId, "You've finished this round - no more predictions."); return; }
            if (!CanBetOnSubject(bettor, (ulong)s.SubjectId)) return;

            if (!m_Bets.TryGetValue(wagerId, out var bets))
            {
                bets = new Dictionary<ulong, (bool, int, int)>();
                m_Bets[wagerId] = bets;
            }
            if (bets.ContainsKey(bettor)) return; // one purchase per wager (the HUD takes it off the ticker)

            int cost = (yes ? s.YesCost : s.NoCost) * shares;
            if (!NetworkPlayers.TryGetComponent(bettor, out PlayerScore score)) return;
            if (score.Score < cost) { BetRejectedRpc((int)bettor, wagerId, $"Not enough points ({cost} needed)."); return; }

            score.AddScore(-cost);
            PredictionOdds.BetFlow((int)bettor, -cost);
            bets[bettor] = (yes, shares, cost);
            BetAcceptedRpc((int)bettor, wagerId, yes, shares, cost);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void BetAcceptedRpc(int playerId, int wagerId, NetworkBool yes, int shares, int cost)
        {
            if ((ulong)playerId == NetworkPlayers.LocalClientId) LocalBetAccepted?.Invoke(wagerId, yes, shares, cost);
            BetAccepted?.Invoke(playerId, wagerId, yes, shares, cost);
            int round = RoundTimer.Instance != null ? RoundTimer.Instance.RoundNumber : MatchProgress.RoundNumber;
            PredictionStats.BetPlaced(playerId, wagerId, yes, round); // Game Results' prediction columns
        }

        /// <summary>An open wager's text as this player sees it (false once it has settled).</summary>
        public bool TryGetWagerText(int wagerId, out string text)
        {
            text = null;
            if (!IsSpawned || Catalog == null) return false;
            int slot = FindSlot(wagerId);
            if (slot < 0) return false;
            WagerState s = NetWagers[slot];
            WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
            if (template == null) return false;
            text = WagerCatalog.Format(template, NetworkPlayers.GetDisplayName((ulong)s.SubjectId), s.Target, s.WindowSeconds);
            return true;
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void BetRejectedRpc(int playerId, int wagerId, string reason)
        {
            if ((ulong)playerId == NetworkPlayers.LocalClientId) LocalBetRejected?.Invoke(wagerId, reason);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void WagerSettledRpc(int wagerId, NetworkBool yesWon, NetworkBool refunded)
        {
            PredictionStats.Settled(wagerId, yesWon, refunded);
            WagerSettled?.Invoke(wagerId, yesWon, refunded);
        }

        #endregion

        #region Challenges (called by ChallengeManager on the master client)

        public void OnChallengeStarted(ulong playerId)
        {
            if (!IsOwner) return;
            PredictionOdds.ChallengeStarted((int)playerId, Runner.SimulationTime);
            m_PendingTriggers.Add((playerId, WagerTrigger.ChallengeStart, Runner.SimulationTime));
        }

        /// <summary>Settles every challenge wager about this player (their challenge just ended).</summary>
        public void OnChallengeEnded(ulong playerId)
        {
            if (!IsOwner) return;
            PredictionOdds.ChallengeEnded((int)playerId, Runner.SimulationTime);
            if (Catalog == null) return;
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active || (ulong)s.SubjectId != playerId) continue;
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (template == null || template.scope != WagerScope.Challenge) continue;
                Settle(i, Progress(s, template) >= TargetUnits(s, template), refund: false);
            }
        }

        private static bool IsInChallenge(ulong playerId) =>
            ChallengeManager.Instance != null && ChallengeManager.Instance.IsPlayerInChallenge(playerId);

        #endregion

        #region Master: triggers, spawning, updating, settling

        private void HandleTriggersReported(int playerId, int mask)
        {
            if (!IsSpawned || !IsOwner) return;
            float now = Runner.SimulationTime;
            foreach (WagerTrigger trigger in (WagerTrigger[])Enum.GetValues(typeof(WagerTrigger)))
            {
                if (trigger == WagerTrigger.None) continue;
                if ((mask & WagerStats.TriggerBit(trigger)) != 0) m_PendingTriggers.Add(((ulong)playerId, trigger, now));
            }
        }

        private bool TrySpawn(float now)
        {
            if (Catalog == null || Catalog.Templates.Count == 0) return false;
            if (CountActive() >= MaxWagers - 1) return false;

            // Something just happened? Offer a wager about it (most recent first).
            for (int t = m_PendingTriggers.Count - 1; t >= 0; t--)
            {
                (ulong player, WagerTrigger trigger, _) = m_PendingTriggers[t];
                m_PendingTriggers.RemoveAt(t);
                if (!IsEligibleSubject(player)) continue;

                bool inChallenge = IsInChallenge(player);
                var candidates = new List<int>();
                for (int i = 0; i < Catalog.Templates.Count; i++)
                {
                    WagerCatalog.Template template = Catalog.Templates[i];
                    if (!IsOfferable(template)) continue;
                    if (template.scope == WagerScope.Challenge && !inChallenge) continue;
                    bool matches = trigger == WagerTrigger.ChallengeStart
                        ? template.scope == WagerScope.Challenge
                        : template.trigger == trigger || template.trigger == WagerTrigger.AnyMovement; // "On all movement": any of them
                    if (matches) candidates.Add(i);
                }

                if (TryCreateFromCandidates(candidates, player)) return true;
            }

            // Nothing happening: now and then, a "no particular trigger" wager about someone.
            if (now - m_LastIdleWagerTime >= idleWagerInterval)
            {
                var players = new List<ulong>();
                foreach (PlayerRef p in Runner.ActivePlayers)
                {
                    ulong id = NetworkPlayers.ToClientId(p);
                    if (IsEligibleSubject(id)) players.Add(id);
                }
                if (players.Count > 0)
                {
                    ulong subject = players[Random.Range(0, players.Count)];
                    var candidates = new List<int>();
                    for (int i = 0; i < Catalog.Templates.Count; i++)
                    {
                        WagerCatalog.Template template = Catalog.Templates[i];
                        if (IsOfferable(template) && template.trigger == WagerTrigger.None && template.scope != WagerScope.Challenge) candidates.Add(i);
                    }
                    if (TryCreateFromCandidates(candidates, subject))
                    {
                        m_LastIdleWagerTime = now;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Whether the game can track this wager here: pickup wagers only on maps with pickups left, item wagers
        /// only with items on and item boxes on the map, map-only wagers only on their map, dinosaur ones only
        /// where there are dinosaurs.
        /// </summary>
        private static bool IsOfferable(WagerCatalog.Template template)
        {
            if (!template.supported) return false;
            if (!string.IsNullOrEmpty(template.mapId) &&
                !string.Equals(template.mapId, MusicTracks.MapIdOf(MatchLayout.Current), System.StringComparison.OrdinalIgnoreCase)) return false;
            if (template.stat == WagerStat.DinosaurRides || template.stat == WagerStat.DinosaurRideSeconds)
            {
                return Dinosaurs.All.Count > 0;
            }
            if (template.stat == WagerStat.Pickups)
            {
                return PickupManager.Instance != null && PickupManager.Instance.RemainingCount > 0;
            }
            if (template.stat == WagerStat.Items)
            {
                return ItemManager.ItemsEnabled && ItemManager.Instance != null && ItemManager.Instance.BoxCount > 0;
            }
            return true;
        }

        /// <summary>A player wagers can be about: spawned, still in the round.</summary>
        private bool IsEligibleSubject(ulong playerId)
        {
            if (playerId == 0 || !NetworkPlayers.TryGetComponent(playerId, out PlayerScore _)) return false;
            return ChallengeManager.IsRoundOpenFor(playerId);
        }

        private bool TryCreateFromCandidates(List<int> candidates, ulong subject)
        {
            // Random order, first one that works.
            for (int n = candidates.Count; n > 0; n--)
            {
                int pick = Random.Range(0, n);
                int templateIndex = candidates[pick];
                candidates[pick] = candidates[n - 1];
                if (TryCreate(templateIndex, subject)) return true;
            }
            return false;
        }

        private bool TryCreate(int templateIndex, ulong subject)
        {
            WagerCatalog.Template template = Catalog.Get(templateIndex);
            if (template == null) return false;

            // Not the same wager about the same player twice at once.
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (s.Active && s.TemplateIndex == templateIndex && (ulong)s.SubjectId == subject) return false;
            }

            int slot = -1;
            for (int i = 0; i < MaxWagers; i++)
            {
                if (!NetWagers[i].Active) { slot = i; break; }
            }
            if (slot < 0) return false;

            // Window wagers: roll the window, never running past the end of the round.
            int windowSeconds = 0;
            if (template.scope == WagerScope.Window)
            {
                int windowLow = Mathf.Max(1, template.minWindowSeconds);
                int windowHigh = Mathf.Max(windowLow, template.maxWindowSeconds);
                RoundTimer round = RoundTimer.Instance;
                if (round != null && round.IsPlaying && round.TimeRemaining > 0f)
                {
                    windowHigh = Mathf.Min(windowHigh, Mathf.FloorToInt(round.TimeRemaining - windowEndMargin));
                }
                if (windowLow > windowHigh) return false;
                windowSeconds = Random.Range(windowLow, windowHigh + 1);
            }

            // Challenge and window wagers count from now; round ones (and "achieve a score of", always the score
            // itself) from the start of the round.
            int raw = WagerStats.Get((int)subject, template.stat);
            bool fromNow = template.scope == WagerScope.Challenge || template.scoreGained ||
                           (template.scope == WagerScope.Window && !WagerCatalog.IsScoreStat(template.stat));
            int baseline = fromNow ? raw : 0;
            int alreadyDone = fromNow ? 0 : (template.IsSeconds ? raw / 10 : raw);
            if (IsFollowedFall(template))
            {
                baseline = 0; // the longest single fall since it was offered - HandleStatsReported keeps it up to date
                alreadyDone = 0;
            }

            // Roll a number the player hasn't reached yet.
            int low = Mathf.Max(template.minNumber, alreadyDone + 1);
            int high = Mathf.Max(template.minNumber, template.maxNumber);
            if (template.stat == WagerStat.Pickups && PickupManager.Instance != null)
            {
                // Never more than there are left to collect.
                high = Mathf.Min(high, alreadyDone + PickupManager.Instance.RemainingCount);
            }
            if (low > high) return false;
            int target = Random.Range(low, high + 1);

            var state = new WagerState
            {
                Id = ++NetNextId,
                TemplateIndex = templateIndex,
                SubjectId = (int)subject,
                Target = target,
                Baseline = baseline,
                WindowSeconds = windowSeconds,
                WindowEnd = windowSeconds > 0 ? TickTimer.CreateFromSeconds(Runner, windowSeconds) : TickTimer.None,
                Active = true
            };
            float runsFor = Price(ref state, template, (int)subject);
            float betting = Mathf.Clamp(runsFor * bettingFraction, minBettingSeconds, maxBettingSeconds);
            state.BetWindow = TickTimer.CreateFromSeconds(Runner, betting);
            NetWagers.Set(slot, state);
            DetectChanges();
            return true;
        }

        /// <summary>
        /// Re-prices open wagers, settles any that came true (and window wagers whose window ran out), and drops
        /// ones nobody bet on once betting closes.
        /// </summary>
        private void UpdateOpenWagers()
        {
            if (Catalog == null) return;
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active) continue;
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (template == null) { Settle(i, false, refund: true); continue; }

                if (!NetworkPlayers.TryGetComponent((ulong)s.SubjectId, out PlayerScore _))
                {
                    Settle(i, false, refund: true); // the player left
                    continue;
                }

                bool hasBets = m_Bets.TryGetValue(s.Id, out var bets) && bets.Count > 0;
                if (template.stat != WagerStat.FinalScore && Progress(s, template) >= TargetUnits(s, template))
                {
                    Settle(i, true, refund: false);
                    continue;
                }
                if (template.scope == WagerScope.Window && s.WindowEnd.Expired(Runner))
                {
                    Settle(i, false, refund: false); // the window ran out first
                    continue;
                }
                if (!hasBets && s.BetWindow.ExpiredOrNotRunning(Runner))
                {
                    Settle(i, false, refund: false); // nobody bet - just goes away
                    continue;
                }
            }
        }

        private void SettleAll()
        {
            if (Catalog == null) return;
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active) continue;
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (template == null) { Settle(i, false, refund: true); continue; }
                Settle(i, Progress(s, template) >= TargetUnits(s, template), refund: false);
            }
        }

        private void Settle(int slot, bool yesWon, bool refund)
        {
            WagerState s = NetWagers[slot];
            if (!s.Active) return;

            if (m_Bets.TryGetValue(s.Id, out var bets))
            {
                foreach (var bet in bets)
                {
                    if (!NetworkPlayers.TryGetComponent(bet.Key, out PlayerScore score)) continue;
                    int back = refund ? bet.Value.Cost : bet.Value.Yes == yesWon ? SharePayout * bet.Value.Shares : 0;
                    if (back <= 0) continue;
                    score.AddScore(back);
                    PredictionOdds.BetFlow((int)bet.Key, back);
                }
                m_Bets.Remove(s.Id);
            }

            s.Active = false;
            NetWagers.Set(slot, s);
            WagerSettledRpc(s.Id, yesWon, refund);
            DetectChanges();
        }

        /// <summary>How far the player is, in the stat's own units (tenths of a second for time). Round wagers have no baseline.</summary>
        private static int Progress(WagerState s, WagerCatalog.Template template)
        {
            if (IsFollowedFall(template)) return s.Baseline; // the longest single fall since it was offered
            return WagerStats.Get(s.SubjectId, template.stat) - s.Baseline;
        }

        /// <summary>
        /// "In a single fall" wagers for a window or a challenge (2026-11-22): a best-so-far, not a total, so it can't count
        /// from a baseline. Instead the wager's Baseline holds the longest single fall since it was offered, raised by
        /// <see cref="HandleStatsReported"/> from each report's RecentFall (networked, so every phone shows it).
        /// </summary>
        private static bool IsFollowedFall(WagerCatalog.Template template) =>
            template != null && template.stat == WagerStat.LongestFall && template.scope != WagerScope.Round;

        /// <summary>Master: a player's new stats report - raises their open single-fall wagers' best fall.</summary>
        private void HandleStatsReported(int playerId)
        {
            if (!IsSpawned || !IsOwner || Catalog == null) return;
            int recent = WagerStats.Get(playerId, WagerStat.RecentFall);
            if (recent <= 0) return;
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active || s.SubjectId != playerId || recent <= s.Baseline) continue;
                if (!IsFollowedFall(Catalog.Get(s.TemplateIndex))) continue;
                s.Baseline = recent;
                NetWagers.Set(i, s);
            }
        }

        private static int TargetUnits(WagerState s, WagerCatalog.Template template) =>
            template.IsSeconds ? s.Target * 10 : s.Target;

        /// <summary>
        /// Sets the wager's fixed prices from the odds of the subject making it (PredictionOdds): YES = that chance
        /// (20-80, with the random swing), NO = 100 - YES. Returns how long the wager is expected to run (seconds),
        /// which sets how long betting stays open.
        /// </summary>
        private float Price(ref WagerState s, WagerCatalog.Template template, int subject)
        {
            float now = Runner.SimulationTime;
            bool challenge = template.scope == WagerScope.Challenge;
            float runsFor;
            if (template.scope == WagerScope.Window) runsFor = s.WindowSeconds;
            else if (challenge) runsFor = PredictionOdds.ExpectedChallengeSeconds(subject, now);
            else runsFor = RoundTimer.Instance != null && RoundTimer.Instance.TimeRemaining > 0f ? RoundTimer.Instance.TimeRemaining : 60f;

            float rate = PredictionOdds.Rate(subject, template.stat, challenge, now, out float dataSeconds);
            float expected = rate * runsFor;
            float needed = TargetUnits(s, template) - Progress(s, template);
            if (template.stat == WagerStat.LongestFall)
            {
                // A single fall of N: how many falls they're likely to have in that time (jumps and drops - their
                // rate of falling a few meters or more), times the chance one is that big (their longest so far / N).
                PredictionOdds.SingleFallOdds(subject, s.Target, runsFor, now, out expected, out dataSeconds);
                needed = Progress(s, template) >= TargetUnits(s, template) ? 0f : 1f;
            }

            int yes = PredictionOdds.YesPercent(expected, needed, dataSeconds);
            s.YesCost = yes;
            s.NoCost = SharePayout - yes;
            return template.scope == WagerScope.Round ? 30f : runsFor;
        }

        private int FindSlot(int wagerId)
        {
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (s.Active && s.Id == wagerId) return i;
            }
            return -1;
        }

        private int CountActive()
        {
            int count = 0;
            for (int i = 0; i < MaxWagers; i++) if (NetWagers[i].Active) count++;
            return count;
        }

        private int CountActivePlayers()
        {
            if (Runner == null) return NetworkPlayers.Count;
            int count = 0;
            foreach (PlayerRef _ in Runner.ActivePlayers) count++;
            return count;
        }

        #endregion
    }
}
