using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The opening odds of a new prediction (2026-11-17): how likely the subject is to make it, from how often /
    /// how long they've done that thing so far this match, against the time the prediction runs.
    ///
    ///   rate     = what they've done so far / the seconds they've played (the whole match: earlier rounds + this one)
    ///   expected = rate x the prediction's time (its window; the round's time left; or, for "before the end of his
    ///              current challenge", this player's average challenge length minus the time already in this one)
    ///   needed   = how much more it takes (the number for "in the next N seconds" / challenge ones, which count from
    ///              when they're offered; the number minus what's already done for "before the end of the round")
    ///   YES %    = expected / (needed + expected), kept to 20-80, then a random swing of +-5 (wider early on: +-(35 - t)
    ///              while t, the seconds of data, is under 30), then kept to 20-80 again. NO % = 100 - YES %.
    ///
    /// Challenge predictions use time and actions in challenges only (all challenges this match). Score predictions use
    /// the points the player has earned - not their starting points, and not what they spent on or won from
    /// predictions. The price is fixed when the prediction is offered (WagerManager).
    ///
    /// Kept by the master client (WagerManager calls in here); cleared with MatchStats. A master change mid-match
    /// starts the history again, like the open bets it loses.
    /// </summary>
    public static class PredictionOdds
    {
        public const float MinPercent = 20f;
        public const float MaxPercent = 80f;
        public const float BaseSwing = 5f;
        public const float EarlySeconds = 30f;
        public const float DefaultChallengeSeconds = 20f;
        public const float MinChallengeSeconds = 5f;

        private class PlayerData
        {
            // Earlier rounds of this match.
            public float PastSeconds;
            public readonly int[] PastStats = new int[WagerStats.StatCount];
            public int PastEarned;

            // This round.
            public float RoundSeconds;
            public bool HasRoundStart;
            public int RoundStartScore;
            public int RoundBetFlow; // points in from predictions (payouts, refunds) minus points out (shares bought)

            // Challenges this match.
            public float ChallengeSeconds;
            public int ChallengesDone;
            public readonly int[] ChallengeStats = new int[WagerStats.StatCount];
            public bool InChallenge;
            public float ChallengeStart;
            public readonly int[] ChallengeSnapshot = new int[WagerStats.StatCount];
        }

        private static readonly Dictionary<int, PlayerData> s_Players = new Dictionary<int, PlayerData>();
        private static bool s_RoundOpen;

        private static PlayerData Of(int playerId)
        {
            if (!s_Players.TryGetValue(playerId, out PlayerData data))
            {
                data = new PlayerData();
                s_Players[playerId] = data;
            }
            return data;
        }

        /// <summary>A new match (MatchStats.Clear).</summary>
        public static void Clear()
        {
            s_Players.Clear();
            s_RoundOpen = false;
        }

        /// <summary>A round's gameplay scene is up (WagerManager spawned): this round's numbers start from zero.</summary>
        public static void BeginRound()
        {
            foreach (PlayerData data in s_Players.Values)
            {
                data.RoundSeconds = 0f;
                data.HasRoundStart = false;
                data.RoundBetFlow = 0;
                data.InChallenge = false;
            }
            s_RoundOpen = true;
        }

        /// <summary>The round is over (WagerManager settles everything): its numbers join the match's.</summary>
        public static void EndRound(float now)
        {
            if (!s_RoundOpen) return;
            s_RoundOpen = false;
            foreach (KeyValuePair<int, PlayerData> pair in s_Players)
            {
                PlayerData data = pair.Value;
                if (data.InChallenge) ChallengeEnded(pair.Key, now);
                data.PastSeconds += data.RoundSeconds;
                for (int i = 0; i < WagerStats.StatCount; i++)
                {
                    if (WagerCatalog.IsScoreStat((WagerStat)i)) continue;
                    int value = WagerStats.Get(pair.Key, (WagerStat)i);
                    // A best-so-far (longest fall) is kept as the match's best, not added up.
                    data.PastStats[i] = WagerCatalog.IsMaxStat((WagerStat)i) ? Mathf.Max(data.PastStats[i], value) : data.PastStats[i] + value;
                }
                data.PastEarned += Earned(pair.Key, data);
                data.RoundSeconds = 0f;
                data.HasRoundStart = false;
                data.RoundBetFlow = 0;
            }
        }

        /// <summary>Every update while the round plays: counts each player's playing time (not after they've finished).</summary>
        public static void Tick(float deltaSeconds)
        {
            if (!s_RoundOpen) return;
            foreach (ulong id in NetworkPlayers.Ids)
            {
                PlayerData data = Of((int)id);
                if (!data.HasRoundStart && NetworkPlayers.TryGetComponent(id, out PlayerScore score) && score.IsSpawned)
                {
                    data.HasRoundStart = true;
                    data.RoundStartScore = score.Score;
                }
                if (ChallengeManager.IsRoundOpenFor(id)) data.RoundSeconds += deltaSeconds;
            }
        }

        /// <summary>Points moved by predictions (negative: shares bought; positive: payouts and refunds).</summary>
        public static void BetFlow(int playerId, int delta) => Of(playerId).RoundBetFlow += delta;

        public static void ChallengeStarted(int playerId, float now)
        {
            PlayerData data = Of(playerId);
            data.InChallenge = true;
            data.ChallengeStart = now;
            for (int i = 0; i < WagerStats.StatCount; i++) data.ChallengeSnapshot[i] = WagerStats.Get(playerId, (WagerStat)i);
        }

        public static void ChallengeEnded(int playerId, float now)
        {
            PlayerData data = Of(playerId);
            if (!data.InChallenge) return;
            data.InChallenge = false;
            data.ChallengeSeconds += Mathf.Max(0f, now - data.ChallengeStart);
            data.ChallengesDone++;
            for (int i = 0; i < WagerStats.StatCount; i++)
            {
                if (WagerCatalog.IsScoreStat((WagerStat)i) || WagerCatalog.IsMaxStat((WagerStat)i)) continue;
                data.ChallengeStats[i] += Mathf.Max(0, WagerStats.Get(playerId, (WagerStat)i) - data.ChallengeSnapshot[i]);
            }
        }

        /// <summary>How long a "before the end of his current challenge" prediction about this player should last.</summary>
        /// <summary>How long this player's next challenge is likely to take: their average so far (2026-12-08, "during his next challenge").</summary>
        public static float ExpectedNextChallengeSeconds(int playerId)
        {
            PlayerData data = Of(playerId);
            float average = data.ChallengesDone > 0 ? data.ChallengeSeconds / data.ChallengesDone : DefaultChallengeSeconds;
            return Mathf.Max(MinChallengeSeconds, average);
        }

        public static float ExpectedChallengeSeconds(int playerId, float now)
        {
            PlayerData data = Of(playerId);
            float average = data.ChallengesDone > 0 ? data.ChallengeSeconds / data.ChallengesDone : DefaultChallengeSeconds;
            float already = data.InChallenge ? Mathf.Max(0f, now - data.ChallengeStart) : 0f;
            return Mathf.Max(MinChallengeSeconds, average - already);
        }

        /// <summary>
        /// Units per second of <paramref name="stat"/> (tenths of a second per second for time stats, points per second
        /// for score), and the seconds of data behind it.
        /// </summary>
        public static float Rate(int playerId, WagerStat stat, bool challenge, float now, out float dataSeconds)
        {
            PlayerData data = Of(playerId);
            float units;
            if (challenge)
            {
                dataSeconds = data.ChallengeSeconds + (data.InChallenge ? Mathf.Max(0f, now - data.ChallengeStart) : 0f);
                units = data.ChallengeStats[(int)stat];
                if (data.InChallenge && !WagerCatalog.IsScoreStat(stat))
                {
                    units += Mathf.Max(0, WagerStats.Get(playerId, stat) - data.ChallengeSnapshot[(int)stat]);
                }
            }
            else
            {
                dataSeconds = data.PastSeconds + data.RoundSeconds;
                units = WagerCatalog.IsScoreStat(stat)
                    ? data.PastEarned + Earned(playerId, data)
                    : data.PastStats[(int)stat] + WagerStats.Get(playerId, stat);
            }
            return dataSeconds > 0.5f ? Mathf.Max(0f, units) / dataSeconds : 0f;
        }

        /// <summary>Seconds this player has played this match (earlier rounds + this one) - the data behind their rates.</summary>
        public static float MatchSeconds(int playerId)
        {
            PlayerData data = Of(playerId);
            return data.PastSeconds + data.RoundSeconds;
        }

        /// <summary>This player's longest single fall this match (units).</summary>
        public static float LongestFall(int playerId)
        {
            PlayerData data = Of(playerId);
            return Mathf.Max(data.PastStats[(int)WagerStat.LongestFall], WagerStats.Get(playerId, WagerStat.LongestFall));
        }

        /// <summary>
        /// "During his next challenge" rate lines (2026-12-14): what this player does per challenge attempt - their
        /// in-challenge totals this match / attempts (every challenge that ended counts: finished, died or backed out).
        /// In the stat's own units (tenths of a second for time). 0 attempts (and score / best-so-far stats, which aren't
        /// kept per challenge) -> 0 with <paramref name="attempts"/> 0, i.e. no rate to show yet.
        /// </summary>
        public static float PerChallenge(int playerId, WagerStat stat, out int attempts)
        {
            PlayerData data = Of(playerId);
            attempts = data.ChallengesDone;
            if (WagerCatalog.IsScoreStat(stat) || WagerCatalog.IsMaxStat(stat)) attempts = 0;
            if (attempts <= 0) return 0f;
            return Mathf.Max(0, data.ChallengeStats[(int)stat]) / (float)attempts;
        }

        /// <summary>Meters of falling that make one "fall" for <see cref="SingleFallOdds"/> - about one jump on flat ground.</summary>
        public const float MetersPerFall = 5f;

        /// <summary>
        /// "Fall [N] units in a single fall" (2026-11-22): the expected number of falls that big in <paramref name="seconds"/>,
        /// for <see cref="YesPercent"/> with needed = 1. Falls = the player's height fallen per second this match / 5 m
        /// (about one jump each) x the seconds; the chance one is N or more = half of (their longest fall this match / N),
        /// squared, at most a half.
        /// </summary>
        public static void SingleFallOdds(int playerId, int target, float seconds, float now, out float expected, out float dataSeconds)
        {
            PlayerData data = Of(playerId);
            dataSeconds = data.PastSeconds + data.RoundSeconds;
            if (dataSeconds <= 0.5f || target <= 0)
            {
                expected = 0f;
                return;
            }
            float fallen = data.PastStats[(int)WagerStat.FallDistance] + WagerStats.Get(playerId, WagerStat.FallDistance);
            float longest = Mathf.Max(data.PastStats[(int)WagerStat.LongestFall], WagerStats.Get(playerId, WagerStat.LongestFall));
            float falls = fallen / MetersPerFall / dataSeconds * seconds;
            float reach = Mathf.Clamp01(longest / target);
            expected = falls * 0.5f * reach * reach;
        }

        /// <summary>The YES price (20-80) from what's expected and what's needed, with the random swing for this much data.</summary>
        public static int YesPercent(float expected, float needed, float dataSeconds)
        {
            float percent;
            if (needed <= 0f) percent = 100f;
            else if (expected <= 0f) percent = 0f;
            else percent = 100f * expected / (needed + expected);
            percent = Mathf.Clamp(percent, MinPercent, MaxPercent);

            float swing = dataSeconds < EarlySeconds ? EarlySeconds - dataSeconds + BaseSwing : BaseSwing;
            percent += Random.Range(-swing, swing);
            return Mathf.RoundToInt(Mathf.Clamp(percent, MinPercent, MaxPercent));
        }

        /// <summary>Points earned this round: the score now, minus the round's starting score and what predictions moved.</summary>
        private static int Earned(int playerId, PlayerData data)
        {
            if (!data.HasRoundStart || !NetworkPlayers.TryGetComponent((ulong)playerId, out PlayerScore score)) return 0;
            return score.Score - data.RoundStartScore - data.RoundBetFlow;
        }
    }
}
