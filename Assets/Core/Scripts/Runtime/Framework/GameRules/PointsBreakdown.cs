using System.Collections.Generic;

namespace Blocks.Gameplay.Core
{
    /// <summary>Where a player's points came from (or went), for the Game Results screen's ★ columns.</summary>
    public enum PointsSource
    {
        Challenges = 0,
        Pickups = 1,
        BonusTime = 2,
        PredictionsWon = 3,
        /// <summary>Shares bought, minus anything refunded (a prediction whose subject left the game).</summary>
        PredictionsSpent = 4,
        /// <summary>A pump set off by anyone on the team (RisingWaterManager, 2026-12-25).</summary>
        Pumps = 5,
    }

    /// <summary>
    /// Every player's points by where they came from, per round (2026-12-11, the Game Results screen's ★ FROM ... columns).
    /// Kept on every client from what the master already tells everyone - challenge completions (ChallengeManager),
    /// pickups (PickupManager), pumps (RisingWaterManager), the end point's bonus time (RoundTimer) and predictions bought and settled (WagerManager,
    /// through PredictionStats) - so nothing extra goes over the network. Points items are counted by the player who used
    /// them and travel with their other stats instead (WagerStat.ItemPoints).
    ///
    /// Counted against the round it happened in. Cleared with MatchStats (session start / end, Start Match).
    /// </summary>
    public static class PointsBreakdown
    {
        public const int SourceCount = (int)PointsSource.Pumps + 1;

        private static readonly Dictionary<(int Round, int Player), int[]> s_Points = new Dictionary<(int, int), int[]>();

        public static void Clear() => s_Points.Clear();

        /// <summary>The round being played now (RoundTimer's, or MatchProgress's between rounds).</summary>
        public static int CurrentRound => RoundTimer.Instance != null ? RoundTimer.Instance.RoundNumber : MatchProgress.RoundNumber;

        /// <summary>Adds <paramref name="points"/> from <paramref name="source"/> to the player's tally for <paramref name="round"/> (the current round if -1).</summary>
        public static void Add(int playerId, PointsSource source, int points, int round = -1)
        {
            if (points == 0 || playerId == 0) return;
            if (round < 0) round = CurrentRound;
            var key = (round, playerId);
            if (!s_Points.TryGetValue(key, out int[] values))
            {
                values = new int[SourceCount];
                s_Points[key] = values;
            }
            values[(int)source] += points;
        }

        public static int Get(int round, int playerId, PointsSource source) =>
            s_Points.TryGetValue((round, playerId), out int[] values) ? values[(int)source] : 0;
    }
}
