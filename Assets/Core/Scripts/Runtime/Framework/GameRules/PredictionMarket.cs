using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The game-wide Predictions Market (2026-12-11, replacing the between-rounds item shop): after every round the team
    /// clears (unless it was the last), the same three team wagers are offered to everyone on the Round Results screen,
    /// picked at random from end_of_game_wagers.txt (WagerCatalog.MarketTemplates). Each player may buy YES or NO on one
    /// of them - or nothing. They're about the whole team over the whole game ("Will the team jump 600 times by the end of
    /// the game?") and settle at the end of the game, on the Final Results screen.
    ///
    /// NUMBERS: a wager's [min-max] is per player per round; the rolled number is multiplied by the number of players and
    /// the game's rounds (<see cref="TotalRounds"/>: Max Rounds, or 12 for Unlimited). A map's own wager (!DINOSAUR ZOO!)
    /// uses how many rounds that map can be expected to be played instead - the times so far plus an even share of the rounds
    /// left, since the players pick the maps (MatchLayout.ExpectedPlays, 2026-12-27) - and is only offered once the map has
    /// been played.
    ///
    /// PRICES: out of <see cref="SharePayout"/> (500), not affected by the purchase multiplier: YES = the chance the team
    /// gets there at its rate so far, 50-450 with a +/-25 swing (the in-round 20-80 / +/-5, five times over); NO = 500 - YES.
    /// The price comes off the points the player starts the next round with (MatchProgress / PlayerScore), after the
    /// carry-over is added. A right prediction pays 500, added to the team's game total on the Final Results screen.
    ///
    /// Counts are the team's totals over every round so far (MatchStats - everyone records the same), so every machine
    /// works out the same outcome without anything more being sent. The offers come from the master client
    /// (<see cref="MarketSync"/>); purchases are told to everyone. Cleared with MatchStats.
    /// </summary>
    public static class PredictionMarket
    {
        public const int SharePayout = 500;
        public const int MinPrice = 50;
        public const int MaxPrice = 450;
        public const int PriceSwing = 25;
        public const int OffersPerRound = 3;

        /// <summary>Unlimited rounds count as this many for prorating and the final target.</summary>
        public const int UnlimitedRounds = 12;

        /// <summary>One of a round's three wagers.</summary>
        public struct Offer
        {
            public int TemplateIndex; // into WagerCatalog.MarketTemplates; -1 = none
            public int Target;        // the prorated number (seconds for time wagers)
            public int YesCost;
            public int NoCost => SharePayout - YesCost;
            public bool Valid => TemplateIndex >= 0;
        }

        /// <summary>One player's purchase.</summary>
        public struct Purchase
        {
            public int PlayerId;
            public int Round;      // offered after this round
            public int OfferIndex; // 0-2
            public bool Yes;
            public int Cost;
            public int Order;      // when it was bought (in the order this machine heard)
        }

        private static readonly Dictionary<int, Offer[]> s_Offers = new Dictionary<int, Offer[]>();
        private static readonly List<Purchase> s_Purchases = new List<Purchase>();
        private static int s_Order;

        /// <summary>Raised when offers or purchases change.</summary>
        public static event Action Changed;

        public static IReadOnlyList<Purchase> Purchases => s_Purchases;

        public static void Clear()
        {
            s_Offers.Clear();
            s_Purchases.Clear();
            s_Order = 0;
            Changed?.Invoke();
        }

        public static bool TryGetOffers(int round, out Offer[] offers) => s_Offers.TryGetValue(round, out offers);

        internal static void SetOffers(int round, Offer[] offers)
        {
            if (offers == null || s_Offers.ContainsKey(round)) return; // the first copy wins (repeats are the same)
            s_Offers[round] = offers;
            Changed?.Invoke();
        }

        public static WagerCatalog.Template TemplateOf(Offer offer)
        {
            WagerCatalog catalog = WagerCatalog.Load();
            return catalog != null ? catalog.GetMarket(offer.TemplateIndex) : null;
        }

        /// <summary>The wager as shown, in this player's language.</summary>
        public static string TextOf(Offer offer, bool highlight = false) =>
            WagerCatalog.Format(TemplateOf(offer), null, offer.Target, 0, highlight);

        /// <summary>Records a purchase (one per player per round; a repeat is ignored).</summary>
        internal static void RecordPurchase(int playerId, int round, int offerIndex, bool yes)
        {
            if (!s_Offers.TryGetValue(round, out Offer[] offers) || offerIndex < 0 || offerIndex >= offers.Length || !offers[offerIndex].Valid) return;
            if (s_Purchases.Exists(p => p.PlayerId == playerId && p.Round == round)) return;
            Offer offer = offers[offerIndex];
            s_Purchases.Add(new Purchase
            {
                PlayerId = playerId, Round = round, OfferIndex = offerIndex, Yes = yes,
                Cost = yes ? offer.YesCost : offer.NoCost, Order = s_Order++,
            });
            Changed?.Invoke();
        }

        /// <summary>This player's purchase after <paramref name="round"/>, if any.</summary>
        public static bool TryGetPurchase(int playerId, int round, out Purchase purchase)
        {
            int index = s_Purchases.FindIndex(p => p.PlayerId == playerId && p.Round == round);
            purchase = index >= 0 ? s_Purchases[index] : default;
            return index >= 0;
        }

        /// <summary>Every purchase by this player, in the order they were bought.</summary>
        public static List<Purchase> PurchasesOf(int playerId)
        {
            List<Purchase> list = s_Purchases.FindAll(p => p.PlayerId == playerId);
            list.Sort((a, b) => a.Round != b.Round ? a.Round.CompareTo(b.Round) : a.Order.CompareTo(b.Order));
            return list;
        }

        public static bool TryGetOffer(int round, int offerIndex, out Offer offer)
        {
            offer = default;
            if (!s_Offers.TryGetValue(round, out Offer[] offers) || offerIndex < 0 || offerIndex >= offers.Length) return false;
            offer = offers[offerIndex];
            return offer.Valid;
        }

        // =====================================================================================
        // Counting and settling
        // =====================================================================================

        /// <summary>The game's rounds for prorating and the final target: Max Rounds, or 12 when Unlimited.</summary>
        public static int TotalRounds(HostGameRulesData rules) => rules != null && rules.HasRoundLimit ? Mathf.Max(1, rules.MaxRounds) : UnlimitedRounds;

        /// <summary>The team's total for a stat over every round recorded so far (tenths of a second for time stats).</summary>
        public static int TeamCount(WagerStat stat)
        {
            int total = 0;
            int index = (int)stat;
            foreach (MatchStats.Round round in MatchStats.Rounds)
            {
                foreach (MatchStats.PlayerLine line in round.Players)
                {
                    if (index < line.Values.Length) total += line.Values[index];
                }
            }
            return total;
        }

        /// <summary>The target in the stat's own units (time stats are kept in tenths of a second).</summary>
        public static int TargetUnits(WagerCatalog.Template template, int target) =>
            template != null && template.IsSeconds ? target * 10 : target;

        /// <summary>Has the team got there (so far, or - at the end of the game - in the end)?</summary>
        public static bool Reached(Offer offer)
        {
            WagerCatalog.Template template = TemplateOf(offer);
            return template != null && TeamCount(template.stat) >= TargetUnits(template, offer.Target);
        }

        /// <summary>"512", or "12.3s" for time wagers - the team's count so far.</summary>
        public static string CountText(Offer offer)
        {
            WagerCatalog.Template template = TemplateOf(offer);
            if (template == null) return "";
            int count = TeamCount(template.stat);
            if (!template.IsSeconds) return count.ToString();
            return $"{count / 10}.{count % 10}s";
        }

        /// <summary>The team's progress as "512 / 600" (time wagers in seconds).</summary>
        public static string ProgressText(Offer offer)
        {
            WagerCatalog.Template template = TemplateOf(offer);
            if (template == null) return "";
            int count = TeamCount(template.stat);
            return template.IsSeconds ? $"{count / 10}.{count % 10}s / {offer.Target}s" : $"{count} / {offer.Target}";
        }

        /// <summary>
        /// The market cards' perfect-information line (2026-12-14): "So far: 180 / 600 · On pace for 540" - the team's
        /// count, the target, and where the team's rate per round so far (per play of the map, for a map's own wager)
        /// puts it by the end of the game.
        /// </summary>
        public static string PaceText(Offer offer)
        {
            WagerCatalog.Template template = TemplateOf(offer);
            if (template == null) return "";
            int count = TeamCount(template.stat);
            bool mapOnly = !string.IsNullOrEmpty(template.mapId);
            int total = TotalRounds(MatchRules.Get(null)); // the host's rules (it was this machine's own Host Game screen's until 2026-12-27)
            int played = mapOnly ? TimesPlayed(template.mapId) : MatchStats.Rounds.Count;
            float plays = Mathf.Max(mapOnly ? MatchLayout.ExpectedPlays(template.mapId, total) : total, Mathf.Max(1, played));
            float pace = played > 0 ? (float)count / played * plays : count;
            string paceText = template.IsSeconds
                ? (pace / 10f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "s"
                : Mathf.RoundToInt(pace).ToString();
            return Loc.F("So far: {0} · On pace for {1}", ProgressText(offer), paceText);
        }

        /// <summary>A wager someone bought, for the Final Results screen.</summary>
        public struct Settled
        {
            public int Round;
            public int OfferIndex;
            public Offer Offer;
            public bool Reached;
            public int Payout;  // every right prediction's payout added up
            public int Spent;
            public int Buyers;
        }

        /// <summary>Every wager at least one player bought, in the order they were first bought, with how it went.</summary>
        public static List<Settled> SettleAll()
        {
            var result = new List<Settled>();
            var ordered = new List<Purchase>(s_Purchases);
            ordered.Sort((a, b) => a.Round != b.Round ? a.Round.CompareTo(b.Round) : a.Order.CompareTo(b.Order));
            foreach (Purchase purchase in ordered)
            {
                int index = result.FindIndex(s => s.Round == purchase.Round && s.OfferIndex == purchase.OfferIndex);
                if (index < 0)
                {
                    if (!TryGetOffer(purchase.Round, purchase.OfferIndex, out Offer offer)) continue;
                    result.Add(new Settled { Round = purchase.Round, OfferIndex = purchase.OfferIndex, Offer = offer, Reached = Reached(offer) });
                    index = result.Count - 1;
                }
                Settled settled = result[index];
                settled.Buyers++;
                settled.Spent += purchase.Cost;
                if (purchase.Yes == settled.Reached) settled.Payout += SharePayout;
                result[index] = settled;
            }
            return result;
        }

        /// <summary>Everything the market paid out, for the team's game total.</summary>
        public static int TotalPayout()
        {
            int total = 0;
            foreach (Settled settled in SettleAll()) total += settled.Payout;
            return total;
        }

        // =====================================================================================
        // Offering (master client)
        // =====================================================================================

        /// <summary>
        /// The master client's three wagers after <paramref name="round"/> (just recorded in MatchStats). Distinct wordings;
        /// map wagers only for maps already played; pickup wagers only if a round had pickups; item wagers only with items on.
        /// </summary>
        public static Offer[] Generate(int round, HostGameRulesData rules, int players)
        {
            var offers = new Offer[OffersPerRound];
            for (int i = 0; i < offers.Length; i++) offers[i] = new Offer { TemplateIndex = -1 };

            WagerCatalog catalog = WagerCatalog.Load();
            if (catalog == null || catalog.MarketTemplates.Count == 0) return offers;

            players = Mathf.Max(1, players);
            int total = TotalRounds(rules);
            bool anyPickups = false;
            foreach (MatchStats.Round r in MatchStats.Rounds) anyPickups |= r.HasPickups;

            var candidates = new List<int>();
            for (int i = 0; i < catalog.MarketTemplates.Count; i++)
            {
                WagerCatalog.Template t = catalog.MarketTemplates[i];
                if (t == null || !t.supported || string.IsNullOrEmpty(t.numberPlaceholder)) continue;
                if (!string.IsNullOrEmpty(t.mapId) && TimesPlayed(t.mapId) == 0) continue;
                if (t.stat == WagerStat.Pickups && !anyPickups) continue;
                if (t.stat == WagerStat.Items && (rules == null || !rules.ItemsEnabled)) continue;
                candidates.Add(i);
            }

            var usedTexts = new HashSet<string>();
            int filled = 0;
            while (filled < offers.Length && candidates.Count > 0)
            {
                int pick = candidates[UnityEngine.Random.Range(0, candidates.Count)];
                WagerCatalog.Template t = catalog.MarketTemplates[pick];
                candidates.RemoveAll(c => catalog.MarketTemplates[c].text == t.text); // a line in twice is just likelier
                if (!usedTexts.Add(t.text)) continue;

                bool mapOnly = !string.IsNullOrEmpty(t.mapId);
                float plays = mapOnly ? MatchLayout.ExpectedPlays(t.mapId, total) : total;
                plays = Mathf.Max(plays, mapOnly ? TimesPlayed(t.mapId) : 1);
                int perPlayerPerRound = UnityEngine.Random.Range(Mathf.Min(t.minNumber, t.maxNumber), Mathf.Max(t.minNumber, t.maxNumber) + 1);
                int target = Mathf.Max(1, Mathf.RoundToInt(perPlayerPerRound * players * plays));

                var offer = new Offer { TemplateIndex = pick, Target = target };
                offer.YesCost = Price(t, target, mapOnly ? TimesPlayed(t.mapId) : MatchStats.Rounds.Count, plays);
                offers[filled++] = offer;
            }

            Debug.Log($"[Market] After round {round}: " + string.Join(" | ", Array.ConvertAll(offers, o => o.Valid ? $"{TextOf(o)} YES {o.YesCost} / NO {o.NoCost}" : "-")));
            return offers;
        }

        /// <summary>YES's price: the chance the team gets there at its rate so far, 50-450 with a +/-25 swing, to the nearest 5.</summary>
        private static int Price(WagerCatalog.Template t, int target, int playedSoFar, float plays)
        {
            float current = TeamCount(t.stat);
            float needed = TargetUnits(t, target) - current;
            float remaining = Mathf.Max(0f, plays - playedSoFar);
            float rate = playedSoFar > 0 ? current / playedSoFar : 0f;
            float expected = rate * remaining;

            float percent;
            if (needed <= 0f) percent = 100f;
            else if (expected <= 0f) percent = 0f;
            else percent = 100f * expected / (needed + expected);

            float price = Mathf.Clamp(percent * SharePayout / 100f, MinPrice, MaxPrice);
            price += UnityEngine.Random.Range(-PriceSwing, PriceSwing + 1);
            price = Mathf.Round(price / 5f) * 5f;
            return Mathf.RoundToInt(Mathf.Clamp(price, MinPrice, MaxPrice));
        }

        /// <summary>How many recorded rounds were on this map.</summary>
        public static int TimesPlayed(string mapId)
        {
            int count = 0;
            foreach (MatchStats.Round round in MatchStats.Rounds)
            {
                if (string.Equals(round.MapId, mapId, StringComparison.OrdinalIgnoreCase)) count++;
            }
            return count;
        }

        /// <summary>Master client, right after a round is recorded that the game goes on from: rolls and sends the offers.</summary>
        public static void OfferAfterRound(int round, HostGameRulesData rules, int players)
        {
            NetworkRunner runner = NetworkPlayers.Runner;
            if (runner == null || !runner.IsRunning || !runner.IsSharedModeMasterClient) return;
            if (!s_Offers.ContainsKey(round)) SetOffers(round, Generate(round, rules, players));
            MarketSync.SendOffers(runner, round);
        }
    }

    /// <summary>
    /// The Predictions Market's static RPCs (static RPCs need a SimulationBehaviour to live on, but no instance or
    /// NetworkObject - same trick as ChatSync). Never added to anything.
    /// </summary>
    public class MarketSync : SimulationBehaviour
    {
        /// <summary>The master's offers for a round, to everyone.</summary>
        internal static void SendOffers(NetworkRunner runner, int round)
        {
            if (runner == null || !runner.IsRunning || !PredictionMarket.TryGetOffers(round, out PredictionMarket.Offer[] o)) return;
            PredictionMarket.Offer Get(int i) => i < o.Length ? o[i] : new PredictionMarket.Offer { TemplateIndex = -1 };
            OffersRpc(runner, round, Get(0).TemplateIndex, Get(0).Target, Get(0).YesCost,
                Get(1).TemplateIndex, Get(1).Target, Get(1).YesCost, Get(2).TemplateIndex, Get(2).Target, Get(2).YesCost);
        }

        /// <summary>Asks the master to send a round's offers again (someone missed them).</summary>
        public static void RequestOffers(NetworkRunner runner, int round)
        {
            if (runner == null || !runner.IsRunning) return;
            if (runner.IsSharedModeMasterClient)
            {
                SendOffers(runner, round);
                return;
            }
            RequestOffersRpc(runner, round);
        }

        /// <summary>This player buys YES / NO on one of a round's offers - everyone records it.</summary>
        public static void Buy(NetworkRunner runner, int round, int offerIndex, bool yes)
        {
            if (runner == null || !runner.IsRunning || !runner.LocalPlayer.IsRealPlayer) return;
            PredictionMarket.RecordPurchase(runner.LocalPlayer.PlayerId, round, offerIndex, yes);
            BuyRpc(runner, round, offerIndex, yes);
        }

        [Rpc]
        public static void OffersRpc(NetworkRunner runner, int round, int t0, int n0, int y0, int t1, int n1, int y1, int t2, int n2, int y2)
        {
            PredictionMarket.SetOffers(round, new[]
            {
                new PredictionMarket.Offer { TemplateIndex = t0, Target = n0, YesCost = y0 },
                new PredictionMarket.Offer { TemplateIndex = t1, Target = n1, YesCost = y1 },
                new PredictionMarket.Offer { TemplateIndex = t2, Target = n2, YesCost = y2 },
            });
        }

        [Rpc]
        public static void RequestOffersRpc(NetworkRunner runner, int round)
        {
            if (runner.IsSharedModeMasterClient) SendOffers(runner, round);
        }

        [Rpc]
        public static void BuyRpc(NetworkRunner runner, int round, int offerIndex, NetworkBool yes, RpcInfo info = default)
        {
            PlayerRef source = info.Source.IsRealPlayer ? info.Source : runner.LocalPlayer;
            if (!source.IsRealPlayer) return;
            PredictionMarket.RecordPurchase(source.PlayerId, round, offerIndex, yes);
        }
    }
}
