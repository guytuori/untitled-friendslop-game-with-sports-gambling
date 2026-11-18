using System.Collections.Generic;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Every player's correct / incorrect predictions, per round, for the Game Results screen (2026-11-15:
    /// TOTAL / CORRECT / INCORRECT PREDICTIONS columns).
    ///
    /// Kept on every client from what WagerManager already sends everyone - BetAccepted (who predicted what, on
    /// which wager) and WagerSettled (how it went) - so nothing extra goes over the network. A prediction counts
    /// once its wager settles: correct if the bettor's YES / NO matched, incorrect if not. Refunded ones (the
    /// subject left the game) don't count. Total = correct + incorrect.
    ///
    /// Counted against the round the prediction was made in. Cleared with MatchStats (session start / end, Start
    /// Match). A player who joins mid-match only has counts from when they joined.
    /// </summary>
    public static class PredictionStats
    {
        private struct Bet
        {
            public int PlayerId;
            public bool Yes;
            public int Round;
        }

        // Unsettled bets by wager id.
        private static readonly Dictionary<int, List<Bet>> s_Open = new Dictionary<int, List<Bet>>();

        // [correct, incorrect] by (round, player).
        private static readonly Dictionary<(int Round, int Player), int[]> s_Counts = new Dictionary<(int, int), int[]>();

        public static void Clear()
        {
            s_Open.Clear();
            s_Counts.Clear();
        }

        /// <summary>WagerManager.BetAcceptedRpc, on every client.</summary>
        public static void BetPlaced(int playerId, int wagerId, bool yes, int round)
        {
            if (!s_Open.TryGetValue(wagerId, out List<Bet> bets))
            {
                bets = new List<Bet>();
                s_Open[wagerId] = bets;
            }
            else if (bets.Count > 0 && bets[0].Round != round)
            {
                bets.Clear(); // a wager id left over from an earlier round (ids can start again each round)
            }
            if (bets.Exists(b => b.PlayerId == playerId)) return; // more shares on the same prediction (2026-11-17) count once
            bets.Add(new Bet { PlayerId = playerId, Yes = yes, Round = round });
        }

        /// <summary>WagerManager.WagerSettledRpc, on every client.</summary>
        public static void Settled(int wagerId, bool yesWon, bool refunded)
        {
            if (!s_Open.TryGetValue(wagerId, out List<Bet> bets)) return;
            s_Open.Remove(wagerId);
            if (refunded) return;

            foreach (Bet bet in bets)
            {
                var key = (bet.Round, bet.PlayerId);
                if (!s_Counts.TryGetValue(key, out int[] counts))
                {
                    counts = new int[2];
                    s_Counts[key] = counts;
                }
                if (bet.Yes == yesWon) counts[0]++;
                else counts[1]++;
            }
        }

        public static int Correct(int round, int playerId) => s_Counts.TryGetValue((round, playerId), out int[] c) ? c[0] : 0;

        public static int Incorrect(int round, int playerId) => s_Counts.TryGetValue((round, playerId), out int[] c) ? c[1] : 0;
    }
}
