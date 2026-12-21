using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Who's winning a Competitive game (2026-12-20), worked out from <see cref="MatchStats"/> (every client records every
    /// round as it ends, so everyone agrees without sending anything). Every round starts everyone at 0, so a player's
    /// score at the end of a round is what they earned in it; the game is won by the most points over all the rounds.
    ///
    /// Ties in a round (the user, 2026-12-20): whoever got to the score first is ahead - if player 2 gets 2000 and later
    /// player 1 gets 2000, player 2 stays first until player 1 gets past it (PlayerScore.ScoreReachedAt, round seconds). Only
    /// if that's exactly the same too does the lower player number (the "N" in "Player N") go first, so a winner is always
    /// named (and the announcer has one number to say).
    ///
    /// The game (the user, 2026-12-20), most points over all the rounds; level on points:
    ///   1. the smaller sum of round placements (1st = 1, 2nd = 2...; a round a player wasn't in counts as one place below
    ///      that round's last);
    ///   2. then the best single placement - only those sharing the best one stay in it;
    ///   3. then whoever got that best placement first (the earliest round);
    ///   4. then the lower player number.
    /// </summary>
    public static class CompetitiveStandings
    {
        /// <summary>One player's game so far.</summary>
        public sealed class Standing
        {
            public int PlayerId;
            public string Name;
            public int PlayerNumber;
            public int Total;

            /// <summary>Points in each round, by round number (a round they weren't in isn't here).</summary>
            public readonly Dictionary<int, int> ByRound = new Dictionary<int, int>();

            /// <summary>1 = first. Every tie is broken (see the class summary), so no two players share a place.</summary>
            public int Place;

            /// <summary>Round placements added up (the first tie-break).</summary>
            public int PlacementSum;

            /// <summary>The best placement in any round (1 = a round won), and the first round it came in (later tie-breaks).</summary>
            public int BestPlacement = int.MaxValue;
            public int BestPlacementRound = int.MaxValue;

            /// <summary>Placement in each round, by round number.</summary>
            public readonly Dictionary<int, int> PlacementByRound = new Dictionary<int, int>();
        }

        /// <summary>
        /// Round order: below 0 when A is ahead of B - the higher score, then whoever got to it first, then the lower player
        /// number. The one rule for every round ranking (the HUD, the round's banner, Round Results, Final Results).
        /// </summary>
        public static int CompareRound(int scoreA, float reachedA, int numberA, int scoreB, float reachedB, int numberB)
        {
            if (scoreA != scoreB) return scoreB.CompareTo(scoreA);
            if (!Mathf.Approximately(reachedA, reachedB)) return reachedA.CompareTo(reachedB);
            return numberA.CompareTo(numberB);
        }

        public static int CompareRound(MatchStats.PlayerLine a, MatchStats.PlayerLine b) =>
            CompareRound(a.Score, a.ScoreReachedAt, a.PlayerNumber, b.Score, b.ScoreReachedAt, b.PlayerNumber);

        public static int CompareRound(RoundResultEntry a, RoundResultEntry b) =>
            CompareRound(a.Score, a.ScoreReachedAt, a.PlayerNumber, b.Score, b.ScoreReachedAt, b.PlayerNumber);

        /// <summary>The winner of <paramref name="round"/> (null if nobody played it).</summary>
        public static MatchStats.PlayerLine RoundWinner(MatchStats.Round round)
        {
            if (round == null) return null;
            MatchStats.PlayerLine best = null;
            foreach (MatchStats.PlayerLine line in round.Players)
            {
                if (best == null || CompareRound(line, best) < 0) best = line;
            }
            return best;
        }

        /// <summary>The round numbered <paramref name="roundNumber"/>, or null.</summary>
        public static MatchStats.Round Round(int roundNumber)
        {
            foreach (MatchStats.Round round in MatchStats.Rounds) if (round.RoundNumber == roundNumber) return round;
            return null;
        }

        /// <summary>
        /// Everyone's total over the rounds recorded so far (up to and including <paramref name="upToRound"/>, 0 = all), best
        /// first. Names and numbers are each player's latest.
        /// </summary>
        public static List<Standing> Totals(int upToRound = 0)
        {
            var byId = new Dictionary<int, Standing>();
            var list = new List<Standing>();
            var counted = new List<MatchStats.Round>();
            foreach (MatchStats.Round round in MatchStats.Rounds)
            {
                if (upToRound > 0 && round.RoundNumber > upToRound) continue;
                counted.Add(round);

                // This round's placements, by the round rule (score, then who got there first, then number).
                var order = new List<MatchStats.PlayerLine>(round.Players);
                order.Sort(CompareRound);
                for (int i = 0; i < order.Count; i++)
                {
                    MatchStats.PlayerLine line = order[i];
                    if (!byId.TryGetValue(line.PlayerId, out Standing s))
                    {
                        s = new Standing { PlayerId = line.PlayerId };
                        byId[line.PlayerId] = s;
                        list.Add(s);
                    }
                    s.PlacementByRound[round.RoundNumber] = i + 1;
                }

                foreach (MatchStats.PlayerLine line in round.Players)
                {
                    if (!byId.TryGetValue(line.PlayerId, out Standing standing))
                    {
                        standing = new Standing { PlayerId = line.PlayerId };
                        byId[line.PlayerId] = standing;
                        list.Add(standing);
                    }
                    standing.Name = line.Name;
                    standing.PlayerNumber = line.PlayerNumber;
                    standing.Total += line.Score;
                    standing.ByRound[round.RoundNumber] = line.Score;
                }
            }

            // Placement sums (a round someone missed counts as one place below its last) and best placements.
            foreach (Standing s in list)
            {
                foreach (MatchStats.Round round in counted) // in round order
                {
                    int place = s.PlacementByRound.TryGetValue(round.RoundNumber, out int p) ? p : round.Players.Count + 1;
                    s.PlacementSum += place;
                    if (place < s.BestPlacement)
                    {
                        s.BestPlacement = place;
                        s.BestPlacementRound = round.RoundNumber;
                    }
                }
            }

            list.Sort(CompareGame);
            for (int i = 0; i < list.Count; i++) list[i].Place = i + 1;
            return list;
        }

        /// <summary>Game order: below 0 when A is ahead of B (see the class summary).</summary>
        public static int CompareGame(Standing a, Standing b)
        {
            if (a.Total != b.Total) return b.Total.CompareTo(a.Total);
            if (a.PlacementSum != b.PlacementSum) return a.PlacementSum.CompareTo(b.PlacementSum);
            if (a.BestPlacement != b.BestPlacement) return a.BestPlacement.CompareTo(b.BestPlacement);
            if (a.BestPlacementRound != b.BestPlacementRound) return a.BestPlacementRound.CompareTo(b.BestPlacementRound);
            return a.PlayerNumber.CompareTo(b.PlayerNumber);
        }

        /// <summary>The announcer's clip naming player <paramref name="playerNumber"/>: player01 ... player16.</summary>
        public static string PlayerVoiceId(int playerNumber) => "player" + Mathf.Clamp(playerNumber, 1, 16).ToString("00");
    }
}
