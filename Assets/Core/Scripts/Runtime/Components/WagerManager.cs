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
    /// WHERE WAGERS COME FROM (reworked 2026-12-14, per-player serving): every <see cref="wagerTickSeconds"/> seconds
    /// EVERY player still in the round is served a wager of their own - a random line from the master list in
    /// WagerCatalog (built from wagers.txt) about a random OTHER player still in the round (yourself when you're alone).
    /// Only that player (the wager's BettorId) sees it and can bet on it. Rules, all per player: no wager of a type (its
    /// "X Type:" section) they were served in the last <see cref="playerTypeCooldownSeconds"/> seconds (35 s with a 15 s
    /// tick = the next two are other types), never the same line about the same player twice at once, and map-only
    /// wagers only on their map. A line that's in the file twice is twice as likely - deliberate, for tuning. The number
    /// is rolled from the wager's own span ([1-7] in the text file). (Until 2026-12-14 one shared wager every 5 s was
    /// offered to everyone but its subject, so split bets on one wager were common and new players were swamped.)
    ///
    /// PERFECT INFORMATION (2026-12-14): each wager carries the subject's rate - the same number its odds come from -
    /// fixed when it's offered: "Current Rate: 1.35 / 45s" (window), "On pace for 6 by round end" (round), "Current Rate:
    /// 2.5 per challenge" (next challenge: in-challenge totals / challenge attempts), "Longest fall so far: 12 yards"
    /// (single falls), or "Current Rate: —" until there are <see cref="RateInfoMinSeconds"/> seconds of data (or a first
    /// challenge attempt). WagerView.RateText; WagerHUD shows it under the current wager.
    ///
    /// ITEM FOR THE SUBJECT (2026-12-14): when a wager settles and someone who bought it won, the player it was about gets
    /// an item as if from an item box (ItemCatalog.RollReward: never the points items or Hyper Mode) - if their item slot
    /// is empty; otherwise it just fails (use your items, don't hoard). Not with items off. It doesn't count for "collect
    /// N items" wagers (only item boxes do). <see cref="LocalRewardItem"/>.
    ///
    /// BETTING FIRST, THEN IT RUNS (2026-12-08): a new wager is only offered for <see cref="bettingWindowSeconds"/> seconds,
    /// and nothing counts yet. Betting closes once its player has answered (YES, NO or DISMISS - the HUD tells the master
    /// about dismissals) or the time is up; not bought -> it just goes away, otherwise it starts then:
    ///   - "in the next [20-40] seconds" (Window): the window starts, counting from what the player has done by then.
    ///   - "during his next challenge" (Challenge): waits for the player to start a challenge, counts from that start, and
    ///     settles when that challenge ends. If they don't start one before the round ends, everyone gets their stars back.
    ///   - "before the end of the round" (Round): counts the whole round, as before.
    /// So a wager can no longer come true (or become impossible) before anyone could buy it.
    ///
    /// PRICES (2026-11-17, like a prediction market): a share costs its price and a winning share pays 100. The
    /// YES price is set once, when the wager is offered, from how likely the player is to make it (PredictionOdds:
    /// their rate so far this match against the time the wager runs, kept to 20-80 with a random swing); NO is
    /// 100 - YES. One purchase per player per wager: YES or NO, as many shares as the HUD's Purchase Multiplier (x1 / x2 / x3).
    ///
    /// SETTLING: a running wager settles YES the moment the player gets there (except "end with a score", which only
    /// settles at the end), window ones settle NO when the window runs out, challenge ones when that challenge ends, and
    /// everything left settles when the round ends (before RoundTimer adds up the team score).
    ///
    /// Who can bet: the player it was served to, while still in the round.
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

        /// <summary>Open wagers at once (networked capacity). 64 since 2026-12-14: everyone gets their own every 15 s.</summary>
        public const int MaxWagers = 64;

        /// <summary>Seconds of data before a wager shows the subject's rate (before that: "Current Rate: —").</summary>
        public const float RateInfoMinSeconds = 20f;

        /// <summary>What a wager's rate line says (<see cref="WagerState.RateKind"/>).</summary>
        public enum RateKind
        {
            NotEnoughData = 0,
            PerWindow = 1,
            RoundPace = 2,
            PerChallenge = 3,
            LongestFall = 4
        }

        /// <summary>One open wager, as everyone sees it.</summary>
        public struct WagerState : INetworkStruct
        {
            public int Id;
            public int TemplateIndex;
            public int SubjectId;
            /// <summary>The player it was served to - the only one who sees it and can bet on it (2026-12-14).</summary>
            public int BettorId;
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
            /// <summary>Betting has closed and it's counting (2026-12-08). Before that nothing counts.</summary>
            public NetworkBool Running;
            /// <summary>Challenge wagers: the subject has started the challenge it's about (it waits for their next one).</summary>
            public NetworkBool ChallengeStarted;
            /// <summary>Which rate line it shows (<see cref="RateKind"/>), fixed when it's offered.</summary>
            public int RateKind;
            /// <summary>The rate line's number x 100, in the units the text shows (seconds, yards/meters, points, counts).</summary>
            public int RateX100;
        }

        /// <summary>What WagerHUD needs to show one wager.</summary>
        public struct WagerView
        {
            public int Id;
            public ulong SubjectId;
            /// <summary>The player it was served to (2026-12-14).</summary>
            public ulong BettorId;
            public string Text;
            /// <summary>"Current Rate: 1.35 / 45s" and the like - the subject's rate when it was offered (2026-12-14).</summary>
            public string RateText;
            public int YesCost;
            public int NoCost;
            public bool BettingOpen;
            /// <summary>Seconds left to bet on it (0 once closed).</summary>
            public float BettingSecondsLeft;
            /// <summary>How long betting is open for in all (<see cref="BettingSeconds"/>) - for the HUD's pie timer.</summary>
            public float BettingSecondsTotal;
            /// <summary>The text with its key words highlighted (WagerCatalog.Format) - the ticker's current wager.</summary>
            public string HighlightedText;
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
            /// <summary>Betting has closed and it's counting (a window doesn't count down before then).</summary>
            public bool Running;
        }

        /// <summary>What a winning share pays (and so the most a share can cost).</summary>
        public const int SharePayout = 100;

        /// <summary>Most shares one purchase can be (the HUD's x3; x5 dropped 2026-11-22 - opening a game on quick x5s farmed too many points).</summary>
        public const int MaxSharesPerPurchase = 3;

        // 2026-12-14: new field names again (per-player serving), so the old values saved in Core.unity don't apply.
        [Header("Pacing")]
        [Tooltip("Every this many seconds, every player still in the round is served a wager of their own (2026-12-14).")]
        [SerializeField] private float wagerTickSeconds = 15f;
        [Tooltip("Seconds into a round before the first wagers.")]
        [SerializeField] private float firstTickSeconds = 15f;
        [Tooltip("A player isn't served a wager of a type (its 'X Type:' section in wagers.txt) they were served in the last this many seconds. 35 s with a 15 s tick = the next two are other types.")]
        [SerializeField] private float playerTypeCooldownSeconds = 35f;

        [Header("Betting")]
        [Tooltip("How long a new wager can be bet on before it starts (sooner once its player has answered). The HUD's pie is green, then yellow for the last 10 s and red for the last 4 s.")]
        [SerializeField] private float bettingWindowSeconds = 20f;
        [Tooltip("Window wagers ('in the next N seconds') must end at least this many seconds before the round does.")]
        [SerializeField] private float windowEndMargin = 5f;

        /// <summary>How long a new wager can be bet on (seconds).</summary>
        public float BettingSeconds => bettingWindowSeconds;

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

        /// <summary>
        /// Raised on the subject's client, just before <see cref="WagerSettled"/>, when a wager about them paid out and
        /// they were rolled an item (wager id, item, whether it went in their slot - false when the slot wasn't empty).
        /// </summary>
        public event Action<int, ItemId, bool> LocalRewardItem;

        // Master-only bookkeeping.
        private readonly Dictionary<int, Dictionary<ulong, (bool Yes, int Shares, int Cost)>> m_Bets = new Dictionary<int, Dictionary<ulong, (bool, int, int)>>();
        /// <summary>Who has answered each wager still being offered (bought or dismissed) - betting closes once everyone has.</summary>
        private readonly Dictionary<int, HashSet<ulong>> m_Answered = new Dictionary<int, HashSet<ulong>>();
        /// <summary>When each player was last served a wager of each type (master; player -> type -> time).</summary>
        private readonly Dictionary<ulong, Dictionary<string, float>> m_TypeLastServed = new Dictionary<ulong, Dictionary<string, float>>();
        /// <summary>When each player is next served a wager (master). Everyone starts on the same tick.</summary>
        private readonly Dictionary<ulong, float> m_NextServeTime = new Dictionary<ulong, float>();
        private readonly System.Random m_RewardRng = new System.Random();
        private float m_FirstServeTime;
        private float m_NextUpdateTime;
        private float m_LastUpdateTime;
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
            WagerStats.Reported += HandleStatsReported;

            if (Catalog == null)
            {
                Debug.LogWarning("[Wagers] There's no WagerCatalog yet - run Friendslop > Wagers > Update Wager Master List From Text File.", this);
            }
            DetectChanges();
        }

        public override void OnNetworkDespawn()
        {
            WagerStats.Reported -= HandleStatsReported;
        }

        public override void FixedUpdateNetwork()
        {
            if (!IsOwner) return;
            if (PracticeMode.IsActive) return; // no wagers in practice
            if (MatchRules.IsCompetitive) return; // nor in Competitive games (2026-12-20)
            float now = Runner.SimulationTime;

            if (!m_SpawnClockStarted)
            {
                m_SpawnClockStarted = true;
                m_FirstServeTime = now + firstTickSeconds;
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

            if (now >= m_FirstServeTime) ServeEveryone(now);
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

                string name = NetworkPlayers.GetDisplayName((ulong)s.SubjectId);
                bool open = IsBettingOpen(s);
                list.Add(new WagerView
                {
                    Id = s.Id,
                    SubjectId = (ulong)s.SubjectId,
                    BettorId = (ulong)s.BettorId,
                    RateText = RateText(s, template),
                    Text = WagerCatalog.Format(template, name, s.Target, s.WindowSeconds),
                    HighlightedText = WagerCatalog.Format(template, name, s.Target, s.WindowSeconds, highlight: true),
                    YesCost = s.YesCost,
                    NoCost = s.NoCost,
                    BettingOpen = open,
                    BettingSecondsLeft = open ? (s.BetWindow.RemainingTime(Runner) ?? 0f) : 0f,
                    BettingSecondsTotal = bettingWindowSeconds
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
            bool counting = IsCounting(s, template);
            progress.Running = s.Running;
            progress.Done = counting || template.scope == WagerScope.Round ? Mathf.Max(0, Progress(s, template)) * scale : 0f;
            progress.Target = TargetUnits(s, template) * scale;
            progress.IsSeconds = template.IsSeconds;
            if (template.scope == WagerScope.Window) progress.SecondsLeft = !s.Running ? s.WindowSeconds : s.WindowEnd.IsRunning ? (s.WindowEnd.RemainingTime(Runner) ?? 0f) : 0f;
            else if (template.scope == WagerScope.Round) progress.SecondsLeft = RoundTimer.Instance != null ? RoundTimer.Instance.TimeRemaining : float.PositiveInfinity;
            else progress.SecondsLeft = float.PositiveInfinity;
            return true;
        }

        /// <summary>Whether wagers about <paramref name="subjectId"/> can be served to this player (never yourself, unless you're alone).</summary>
        public bool CanBetOnSubject(ulong bettorId, ulong subjectId)
        {
            return bettorId != subjectId || CountActivePlayers() <= 1;
        }

        /// <summary>
        /// The rate line under a wager (2026-12-14), in this client's language: "Current Rate: 1.35 / 45s", "On pace for
        /// 6 by round end", "Current Rate: 2.5 per challenge", "Longest fall so far: 12 yards", or "Current Rate: —".
        /// </summary>
        private static string RateText(WagerState s, WagerCatalog.Template template)
        {
            float value = s.RateX100 / 100f;
            switch ((RateKind)s.RateKind)
            {
                case RateKind.PerWindow: return Loc.F("Current Rate: {0} / {1}s", RateAmount(template, value, false), s.WindowSeconds);
                case RateKind.RoundPace: return Loc.F("On pace for {0} by round end", RateAmount(template, value, true));
                case RateKind.PerChallenge: return Loc.F("Current Rate: {0} per challenge", RateAmount(template, value, false));
                case RateKind.LongestFall: return Loc.F("Longest fall so far: {0}", RateAmount(template, value, true));
                default: return Loc.T("Current Rate: —");
            }
        }

        /// <summary>A rate line's number: "4.2s" for time, "38 yards" / "38 meters" for distance, else "1.35" (whole numbers when <paramref name="whole"/>).</summary>
        public static string RateAmount(WagerCatalog.Template template, float value, bool whole)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            value = Mathf.Max(0f, value);
            if (template != null && template.IsSeconds) return value.ToString("0.0", c) + "s";
            bool distance = template != null && WagerCatalog.IsDistanceStat(template.stat);
            string number = whole || distance || value >= 100f ? Mathf.RoundToInt(value).ToString(c)
                          : value >= 10f ? value.ToString("0.#", c)
                          : value.ToString("0.##", c);
            if (distance) return Loc.Units(number == "1" ? "1 unit" : number + " units");
            return number;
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
                    key = key * 31 + (IsBettingOpen(s) ? 0 : 1);
                    key = key * 31 + (s.Running ? 1 : 0);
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
            if (!IsBettingOpen(s)) { BetRejectedRpc((int)bettor, wagerId, "Predictions on that have closed."); return; }
            if (!ChallengeManager.IsRoundOpenFor(bettor)) { BetRejectedRpc((int)bettor, wagerId, "You've finished this round - no more predictions."); return; }
            if ((ulong)s.BettorId != bettor) return; // served to someone else (2026-12-14)

            if (!m_Bets.TryGetValue(wagerId, out var bets))
            {
                bets = new Dictionary<ulong, (bool, int, int)>();
                m_Bets[wagerId] = bets;
            }
            if (bets.ContainsKey(bettor)) return; // one purchase per wager (the HUD takes it off the ticker)
            MarkAnswered(wagerId, bettor);

            int cost = (yes ? s.YesCost : s.NoCost) * shares;
            if (!NetworkPlayers.TryGetComponent(bettor, out PlayerScore score)) return;
            if (score.Score < cost) { BetRejectedRpc((int)bettor, wagerId, $"Not enough points ({cost} needed)."); return; }

            score.AddScore(-cost);
            PredictionOdds.BetFlow((int)bettor, -cost);
            bets[bettor] = (yes, shares, cost);
            BetAcceptedRpc((int)bettor, wagerId, yes, shares, cost);
        }

        /// <summary>
        /// Called by WagerHUD when this player dismisses a wager (2026-12-08): it's their answer, so the master can close
        /// betting early once everyone has answered.
        /// </summary>
        public void Dismiss(int wagerId)
        {
            if (!IsSpawned) return;
            DismissRpc(wagerId);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void DismissRpc(int wagerId, RpcInfo info = default)
        {
            ulong player = NetworkPlayers.ToClientId(info.Source);
            if (player == 0) player = NetworkPlayers.ToClientId(Runner.LocalPlayer);
            if (FindSlot(wagerId) >= 0) MarkAnswered(wagerId, player);
        }

        private void MarkAnswered(int wagerId, ulong player)
        {
            if (!m_Answered.TryGetValue(wagerId, out HashSet<ulong> answered))
            {
                answered = new HashSet<ulong>();
                m_Answered[wagerId] = answered;
            }
            answered.Add(player);
        }

        /// <summary>Still being offered: not started, and its betting time isn't up.</summary>
        private bool IsBettingOpen(WagerState s) => !s.Running && !s.BetWindow.ExpiredOrNotRunning(Runner);

        /// <summary>Counting towards its target: started, and (challenge ones) its challenge has begun.</summary>
        private static bool IsCounting(WagerState s, WagerCatalog.Template template) =>
            s.Running && (template.scope != WagerScope.Challenge || s.ChallengeStarted);

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void BetAcceptedRpc(int playerId, int wagerId, NetworkBool yes, int shares, int cost)
        {
            if ((ulong)playerId == NetworkPlayers.LocalClientId) LocalBetAccepted?.Invoke(wagerId, yes, shares, cost);
            BetAccepted?.Invoke(playerId, wagerId, yes, shares, cost);
            int round = RoundTimer.Instance != null ? RoundTimer.Instance.RoundNumber : MatchProgress.RoundNumber;
            PredictionStats.BetPlaced(playerId, wagerId, yes, round, shares, cost); // Game Results' prediction columns
        }

        /// <summary>An open wager's text as this player sees it, and who it's about (false once it has settled).</summary>
        public bool TryGetWagerInfo(int wagerId, out string text, out ulong subjectId)
        {
            subjectId = 0;
            if (!TryGetWagerText(wagerId, out text)) return false;
            subjectId = (ulong)NetWagers[FindSlot(wagerId)].SubjectId;
            return true;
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

        /// <param name="subjectId">Who it was about.</param>
        /// <param name="rewardItem">The item the subject was rolled (a bettor won), or 0 (ItemId.None).</param>
        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void WagerSettledRpc(int wagerId, NetworkBool yesWon, NetworkBool refunded, int subjectId, int rewardItem)
        {
            if (rewardItem != (int)ItemId.None && (ulong)subjectId == NetworkPlayers.LocalClientId)
            {
                GiveRewardItem(wagerId, (ItemId)rewardItem);
            }
            PredictionStats.Settled(wagerId, yesWon, refunded);
            WagerSettled?.Invoke(wagerId, yesWon, refunded);
        }

        /// <summary>
        /// The subject's client: a wager about them paid out - the item goes in their slot as if from an item box, if the
        /// slot is empty; otherwise it just fails (2026-12-14). Not through ItemManager.ItemBoxOpened, so it doesn't count
        /// for "collect N items" wagers.
        /// </summary>
        private void GiveRewardItem(int wagerId, ItemId item)
        {
            LocalItemSlot slot = LocalItemSlot.Local;
            bool granted = false;
            if (slot != null && slot.CanTakeBox && ItemManager.ItemsEnabled && !PracticeMode.IsActive)
            {
                slot.BeginRoll();
                slot.ReceiveFromBox(item);
                granted = true;
            }
            LocalRewardItem?.Invoke(wagerId, item, granted);
        }

        #endregion

        #region Challenges (called by ChallengeManager on the master client)

        /// <summary>
        /// A player started a challenge: their started "next challenge" wagers that are waiting for it start counting from
        /// now (2026-12-08). Wagers still being bet on wait for the challenge after this one.
        /// </summary>
        public void OnChallengeStarted(ulong playerId)
        {
            if (!IsOwner) return;
            PredictionOdds.ChallengeStarted((int)playerId, Runner.SimulationTime);
            if (Catalog == null) return;
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active || !s.Running || s.ChallengeStarted || (ulong)s.SubjectId != playerId) continue;
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (template == null || template.scope != WagerScope.Challenge) continue;
                s.ChallengeStarted = true;
                s.Baseline = IsFollowedFall(template) ? 0 : WagerStats.Get((int)playerId, template.stat);
                NetWagers.Set(i, s);
            }
            DetectChanges();
        }

        /// <summary>Settles every challenge wager counting this player's challenge (it just ended - finished, died or backed out).</summary>
        public void OnChallengeEnded(ulong playerId)
        {
            if (!IsOwner) return;
            PredictionOdds.ChallengeEnded((int)playerId, Runner.SimulationTime);
            if (Catalog == null) return;
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active || !s.ChallengeStarted || (ulong)s.SubjectId != playerId) continue;
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (template == null || template.scope != WagerScope.Challenge) continue;
                Settle(i, Progress(s, template) >= TargetUnits(s, template), refund: false);
            }
        }

        #endregion

        #region Master: triggers, spawning, updating, settling

        /// <summary>
        /// Per-player serving (2026-12-14): every player still in the round whose turn it is gets a wager of their own -
        /// every <see cref="wagerTickSeconds"/> seconds, everyone on the same tick (a late joiner from the next update). If
        /// nothing could be served to someone, they're tried again half a second later.
        /// </summary>
        private void ServeEveryone(float now)
        {
            if (Catalog == null || Catalog.Templates.Count == 0) return;

            var players = new List<ulong>();
            foreach (PlayerRef p in Runner.ActivePlayers)
            {
                ulong id = NetworkPlayers.ToClientId(p);
                if (IsEligibleSubject(id)) players.Add(id);
            }
            if (players.Count == 0) return;

            // In a random order, so if the wagers ever run out of room it isn't always the same player who misses out.
            var due = new List<ulong>();
            foreach (ulong id in players)
            {
                if (!m_NextServeTime.TryGetValue(id, out float next))
                {
                    next = m_FirstServeTime;
                    m_NextServeTime[id] = next;
                }
                if (now >= next) due.Add(id);
            }
            for (int i = due.Count - 1; i > 0; i--)
            {
                int j = Random.Range(0, i + 1);
                (due[i], due[j]) = (due[j], due[i]);
            }

            foreach (ulong bettor in due)
            {
                m_NextServeTime[bettor] = TryServe(bettor, players, now) ? now + Mathf.Max(1f, wagerTickSeconds) : now + 0.5f;
            }
        }

        /// <summary>
        /// Serves one player a wager: a random line from the master list - duplicates count, so a line in the file twice
        /// comes up twice as often - that can be offered here (its map, pickups / items / dinosaurs) and of a type they
        /// haven't been served in the last <see cref="playerTypeCooldownSeconds"/> seconds, about a random other player
        /// still in the round (themselves when alone).
        /// </summary>
        private bool TryServe(ulong bettor, List<ulong> players, float now)
        {
            if (CountActive() >= MaxWagers) return false;

            var others = new List<ulong>();
            foreach (ulong id in players)
            {
                if (CanBetOnSubject(bettor, id)) others.Add(id);
            }
            if (others.Count == 0) return false;

            if (!m_TypeLastServed.TryGetValue(bettor, out Dictionary<string, float> lastServed))
            {
                lastServed = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                m_TypeLastServed[bettor] = lastServed;
            }

            var candidates = new List<int>();
            for (int i = 0; i < Catalog.Templates.Count; i++)
            {
                WagerCatalog.Template template = Catalog.Templates[i];
                if (!IsOfferable(template)) continue;
                if (lastServed.TryGetValue(template.category ?? "", out float last) && now - last < playerTypeCooldownSeconds) continue;
                candidates.Add(i);
            }

            // A random line; if it can't be made about anyone (its number can't be rolled, a window won't fit before the
            // end of the round...), another one.
            while (candidates.Count > 0)
            {
                int pick = Random.Range(0, candidates.Count);
                int templateIndex = candidates[pick];
                candidates.RemoveAt(pick);

                var subjects = new List<ulong>(others);
                while (subjects.Count > 0)
                {
                    int who = Random.Range(0, subjects.Count);
                    ulong subject = subjects[who];
                    subjects.RemoveAt(who);
                    if (!TryCreate(templateIndex, subject, bettor)) continue;
                    lastServed[Catalog.Get(templateIndex).category ?? ""] = now;
                    return true;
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

        private bool TryCreate(int templateIndex, ulong subject, ulong bettor)
        {
            WagerCatalog.Template template = Catalog.Get(templateIndex);
            if (template == null) return false;

            // Not the same wager about the same player twice at once for one player (a line in the file twice counts as
            // the same wager). Per player since 2026-12-14 - someone else holding it doesn't matter.
            for (int i = 0; i < MaxWagers; i++)
            {
                WagerState s = NetWagers[i];
                if (!s.Active || (ulong)s.SubjectId != subject || (ulong)s.BettorId != bettor) continue;
                WagerCatalog.Template other = Catalog.Get(s.TemplateIndex);
                if (s.TemplateIndex == templateIndex || (other != null && other.text == template.text)) return false;
            }

            int slot = -1;
            for (int i = 0; i < MaxWagers; i++)
            {
                if (!NetWagers[i].Active) { slot = i; break; }
            }
            if (slot < 0) return false;

            // Window wagers: roll the window, never running past the end of the round (it starts once betting closes).
            int windowSeconds = 0;
            if (template.scope == WagerScope.Window)
            {
                int windowLow = Mathf.Max(1, template.minWindowSeconds);
                int windowHigh = Mathf.Max(windowLow, template.maxWindowSeconds);
                RoundTimer round = RoundTimer.Instance;
                if (round != null && round.IsPlaying && round.TimeRemaining > 0f)
                {
                    windowHigh = Mathf.Min(windowHigh, Mathf.FloorToInt(round.TimeRemaining - windowEndMargin - bettingWindowSeconds));
                }
                if (windowLow > windowHigh) return false;
                windowSeconds = Random.Range(windowLow, windowHigh + 1);
            }

            // Challenge and window wagers count from when they start (Baseline is set again then - see Activate); round
            // ones (and "achieve a score of", always the score itself) from the start of the round.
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
                BettorId = (int)bettor,
                Target = target,
                Baseline = baseline,
                WindowSeconds = windowSeconds,
                WindowEnd = windowSeconds > 0 ? TickTimer.CreateFromSeconds(Runner, windowSeconds) : TickTimer.None,
                Active = true
            };
            Price(ref state, template, (int)subject);
            state.WindowEnd = TickTimer.None; // started when betting closes (Activate)
            state.BetWindow = TickTimer.CreateFromSeconds(Runner, Mathf.Max(1f, bettingWindowSeconds));
            NetWagers.Set(slot, state);
            DetectChanges();
            return true;
        }

        /// <summary>
        /// Closes betting on wagers once their player has answered or the time's up (starting them, or dropping ones
        /// that weren't bought), settles running ones that came true (and window wagers whose window ran out), and refunds
        /// wagers about players who left.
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
                if (!s.Running)
                {
                    if (!s.BetWindow.ExpiredOrNotRunning(Runner) && !BettorAnswered(s)) continue; // still being offered
                    if (!hasBets)
                    {
                        Settle(i, false, refund: false); // nobody bought - just goes away
                        continue;
                    }
                    Activate(i, template);
                    s = NetWagers[i];
                }

                if (!IsCounting(s, template)) continue; // a challenge wager waiting for the challenge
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
            }
        }

        /// <summary>Betting has closed on a wager someone bought: it starts counting (2026-12-08).</summary>
        private void Activate(int slot, WagerCatalog.Template template)
        {
            WagerState s = NetWagers[slot];
            s.Running = true;
            s.BetWindow = TickTimer.None;
            m_Answered.Remove(s.Id);

            bool fromNow = template.scope == WagerScope.Window && (template.scoreGained || !WagerCatalog.IsScoreStat(template.stat));
            if (template.scope == WagerScope.Window)
            {
                if (IsFollowedFall(template)) s.Baseline = 0;
                else if (fromNow) s.Baseline = WagerStats.Get(s.SubjectId, template.stat);
                s.WindowEnd = TickTimer.CreateFromSeconds(Runner, Mathf.Max(1, s.WindowSeconds));
            }
            else if (template.scope == WagerScope.Challenge)
            {
                s.ChallengeStarted = false; // counts from the start of their next challenge (OnChallengeStarted)
            }
            NetWagers.Set(slot, s);
            DetectChanges();
        }

        /// <summary>The player it was served to has bought or dismissed it (or has left, or finished the round).</summary>
        private bool BettorAnswered(WagerState s)
        {
            ulong bettor = (ulong)s.BettorId;
            if (!NetworkPlayers.TryGetComponent(bettor, out PlayerScore _) || !ChallengeManager.IsRoundOpenFor(bettor)) return true;
            return m_Answered.TryGetValue(s.Id, out HashSet<ulong> answered) && answered.Contains(bettor);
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
                // Still being bet on, or a "next challenge" one whose challenge never started: stars back (2026-12-08).
                if (!IsCounting(s, template)) { Settle(i, false, refund: true); continue; }
                Settle(i, Progress(s, template) >= TargetUnits(s, template), refund: false);
            }
        }

        private void Settle(int slot, bool yesWon, bool refund)
        {
            WagerState s = NetWagers[slot];
            if (!s.Active) return;

            bool anyWinner = false;
            if (m_Bets.TryGetValue(s.Id, out var bets))
            {
                foreach (var bet in bets)
                {
                    if (!refund && bet.Value.Yes == yesWon) anyWinner = true;
                    if (!NetworkPlayers.TryGetComponent(bet.Key, out PlayerScore score)) continue;
                    int back = refund ? bet.Value.Cost : bet.Value.Yes == yesWon ? SharePayout * bet.Value.Shares : 0;
                    if (back <= 0) continue;
                    score.AddScore(back);
                    PredictionOdds.BetFlow((int)bet.Key, back);
                }
                m_Bets.Remove(s.Id);
            }
            m_Answered.Remove(s.Id);

            // A bettor won: the player it was about gets an item (2026-12-14) - the subject's own client puts it in their
            // slot if there's room. Never with items off.
            ItemId reward = ItemId.None;
            if (anyWinner && ItemManager.ItemsEnabled && NetworkPlayers.TryGetComponent((ulong)s.SubjectId, out PlayerScore _))
            {
                reward = ItemCatalog.RollReward(m_RewardRng);
            }

            s.Active = false;
            NetWagers.Set(slot, s);
            WagerSettledRpc(s.Id, yesWon, refund, s.SubjectId, (int)reward);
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
                WagerCatalog.Template template = Catalog.Get(s.TemplateIndex);
                if (!IsFollowedFall(template) || !IsCounting(s, template)) continue;
                s.Baseline = recent;
                NetWagers.Set(i, s);
            }
        }

        private static int TargetUnits(WagerState s, WagerCatalog.Template template) =>
            template.IsSeconds ? s.Target * 10 : s.Target;

        /// <summary>
        /// Sets the wager's fixed prices from the odds of the subject making it (PredictionOdds): YES = that chance
        /// (20-80, with the random swing), NO = 100 - YES. Returns how long the wager is expected to run (seconds).
        /// </summary>
        private float Price(ref WagerState s, WagerCatalog.Template template, int subject)
        {
            float now = Runner.SimulationTime;
            bool challenge = template.scope == WagerScope.Challenge;
            float runsFor;
            if (template.scope == WagerScope.Window) runsFor = s.WindowSeconds;
            else if (challenge) runsFor = PredictionOdds.ExpectedNextChallengeSeconds(subject);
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
            SetRateInfo(ref s, template, subject, rate, dataSeconds, runsFor);
            return runsFor;
        }

        /// <summary>
        /// The wager's rate line (2026-12-14), from the same numbers as its price: per window ("1.35 / 45s"), on pace by
        /// round end (done so far + rate x time left), per challenge attempt (in-challenge totals / attempts - every
        /// attempt counts, finished, died or backed out, as they all settle the wager), or the longest single fall so far.
        /// Not enough data yet (under <see cref="RateInfoMinSeconds"/> seconds, or no challenge attempts): "—".
        /// </summary>
        private void SetRateInfo(ref WagerState s, WagerCatalog.Template template, int subject, float rate, float dataSeconds, float runsFor)
        {
            float scale = template.IsSeconds ? 0.1f : 1f;
            RateKind kind;
            float value = 0f;
            if (template.stat == WagerStat.LongestFall)
            {
                float matchSeconds = PredictionOdds.MatchSeconds(subject);
                kind = matchSeconds >= RateInfoMinSeconds ? RateKind.LongestFall : RateKind.NotEnoughData;
                value = PredictionOdds.LongestFall(subject);
            }
            else if (template.scope == WagerScope.Challenge)
            {
                value = PredictionOdds.PerChallenge(subject, template.stat, out int attempts) * scale;
                kind = attempts > 0 ? RateKind.PerChallenge : RateKind.NotEnoughData;
            }
            else if (template.scope == WagerScope.Window)
            {
                kind = dataSeconds >= RateInfoMinSeconds ? RateKind.PerWindow : RateKind.NotEnoughData;
                value = rate * s.WindowSeconds * scale;
            }
            else
            {
                kind = dataSeconds >= RateInfoMinSeconds ? RateKind.RoundPace : RateKind.NotEnoughData;
                value = (Mathf.Max(0, Progress(s, template)) + rate * runsFor) * scale;
            }
            s.RateKind = (int)kind;
            s.RateX100 = kind == RateKind.NotEnoughData ? 0 : Mathf.RoundToInt(Mathf.Clamp(value, 0f, 2000000f) * 100f);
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
