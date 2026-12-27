using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// What every machine knows about picking the next round's map (2026-12-27): whose turn it is, who has picked what, and
    /// the result. Plain statics like <see cref="MatchProgress"/> - the Map Select scene (<see cref="MapSelectController"/>)
    /// has no networked objects, and the result has to outlive it (MatchLayout reads it in the gameplay scene).
    ///
    /// Everything is told to everyone (<see cref="MapSelectSync"/>), so whoever becomes the host if the host leaves can carry
    /// on. Every message carries its round: a later round's message clears the old round's picks, an older one is ignored, so
    /// it doesn't matter who reaches the screen first.
    ///
    /// Maps are indexes into the Map Select scene's grid (the same on every machine); the result also carries the map's id.
    /// </summary>
    public static class MapSelect
    {
        /// <summary>One player's pick, as a tile in the draw.</summary>
        public struct Ticket
        {
            public int PlayerId;
            public int Map;
        }

        /// <summary>The map the round will be played on, and how it was picked.</summary>
        public class Outcome
        {
            public int Round;
            /// <summary>The draw's tiles: every player's pick (Everyone Votes), or just the picker's.</summary>
            public Ticket[] Tickets;
            /// <summary>Which ticket won.</summary>
            public int Winner;
            /// <summary>Where the selector starts.</summary>
            public int Start;
            /// <summary>The map to play in the grid (the winning ticket's, or - if that was Random - what Random came out as).</summary>
            public int Map;
            /// <summary>Its id (MapCatalog).</summary>
            public string MapId;
        }

        private static int s_Round;
        private static int s_Picker;
        private static Outcome s_Outcome;
        private static readonly Dictionary<int, int> s_Picks = new Dictionary<int, int>();

        // Round-Robin: who has picked since everyone last had a turn, in order. Kept for the whole game, on every machine.
        private static readonly List<int> s_TurnsTaken = new List<int>();

        /// <summary>The round these picks are for.</summary>
        public static int Round => s_Round;

        /// <summary>Whose turn it is (Host's Choice, Round-Robin); 0 until the host has said.</summary>
        public static int Picker => s_Picker;

        /// <summary>The result, or null while players are still picking.</summary>
        public static Outcome Result => s_Outcome;

        public static int PickCount => s_Picks.Count;

        public static bool TryGetPick(int playerId, out int map) => s_Picks.TryGetValue(playerId, out map);

        /// <summary>A new game (MatchProgress.Reset).</summary>
        public static void Reset()
        {
            s_Round = 0;
            s_TurnsTaken.Clear();
            ClearRound();
        }

        private static void ClearRound()
        {
            s_Picker = 0;
            s_Outcome = null;
            s_Picks.Clear();
        }

        /// <summary>Gets ready for <paramref name="round"/>'s picks. False if that round is already over (an old message).</summary>
        public static bool BeginRound(int round)
        {
            if (round < s_Round) return false;
            if (round > s_Round)
            {
                s_Round = round;
                ClearRound();
            }
            return true;
        }

        /// <summary>The map picked for <paramref name="round"/> (its MapCatalog id), or null if there was no Map Select screen.</summary>
        public static string ChosenMapId(int round) => s_Outcome != null && s_Outcome.Round == round ? s_Outcome.MapId : null;

        // ----- what the messages do -----

        internal static void ApplyPick(int round, int playerId, int map)
        {
            if (!BeginRound(round) || s_Outcome != null || s_Picks.ContainsKey(playerId)) return; // the first pick stands
            s_Picks[playerId] = map;
        }

        internal static void ApplyPicker(int round, int playerId)
        {
            if (!BeginRound(round) || s_Outcome != null || s_Picker == playerId) return;
            s_Picker = playerId;
            // They could only be chosen again once everyone had been: that starts a new pass.
            if (s_TurnsTaken.Contains(playerId)) s_TurnsTaken.Clear();
            s_TurnsTaken.Add(playerId);
        }

        internal static void ApplyResult(Outcome outcome)
        {
            if (outcome == null || !BeginRound(outcome.Round) || s_Outcome != null) return;
            s_Outcome = outcome;
        }

        // ----- the host's decisions -----

        /// <summary>
        /// Round-Robin: a random player out of those who haven't picked since everyone last had a turn. Once everyone has,
        /// everyone is in again - except whoever picked last, so nobody gets two rounds in a row.
        /// </summary>
        public static int NextInTurn(IReadOnlyList<int> players, Func<int, int> roll)
        {
            if (players == null || players.Count == 0) return 0;
            var waiting = new List<int>();
            foreach (int id in players) if (!s_TurnsTaken.Contains(id)) waiting.Add(id);
            if (waiting.Count == 0)
            {
                int last = s_TurnsTaken.Count > 0 ? s_TurnsTaken[s_TurnsTaken.Count - 1] : 0;
                foreach (int id in players) if (id != last || players.Count == 1) waiting.Add(id);
            }
            return waiting[roll(waiting.Count)];
        }

        /// <summary>
        /// Random: one of the maps played the fewest times this game (<paramref name="timesPlayed"/>) - so, as before, no map
        /// comes round again until all of them have been played - and not <paramref name="lastPlayed"/> if there's a choice.
        /// </summary>
        public static T PickRandom<T>(IReadOnlyList<T> maps, Func<T, int> timesPlayed, Func<T, bool> lastPlayed, Func<int, int> roll)
        {
            if (maps == null || maps.Count == 0) return default;
            int fewest = int.MaxValue;
            foreach (T map in maps) fewest = Math.Min(fewest, timesPlayed(map));
            var choices = new List<T>();
            foreach (T map in maps) if (timesPlayed(map) == fewest) choices.Add(map);
            if (choices.Count > 1) choices.RemoveAll(m => lastPlayed(m));
            return choices[roll(choices.Count)];
        }

        /// <summary>The map id of the round played last, or null.</summary>
        public static string LastPlayedMap => MatchStats.Rounds.Count > 0 ? MatchStats.Rounds[MatchStats.Rounds.Count - 1].MapId : null;

        // ----- the draw's selector -----

        /// <summary>
        /// When the selector steps, for a draw between <paramref name="tiles"/> tiles that starts on <paramref name="start"/> and
        /// stops on <paramref name="winner"/> after exactly <paramref name="seconds"/>: entry i is when it
        /// moves for the (i + 1)th time. Quick at first, slowing all the way to the last step.
        /// </summary>
        public static float[] DrawSteps(int tiles, int start, int winner, float seconds)
        {
            if (tiles <= 1) return Array.Empty<float>();
            int steps = Math.Max(18, tiles);
            while ((start + steps) % tiles != winner) steps++;

            var times = new float[steps];
            float total = 0f;
            for (int i = 0; i < steps; i++)
            {
                float k = i / (float)(steps - 1);
                total += 0.06f + 0.42f * k * k * k;
                times[i] = total;
            }
            for (int i = 0; i < steps; i++) times[i] *= seconds / total;
            times[steps - 1] = seconds;
            return times;
        }

        // ----- tickets in a message -----

        internal static string PackTickets(Ticket[] tickets)
        {
            var text = new StringBuilder();
            foreach (Ticket t in tickets)
            {
                if (text.Length > 0) text.Append(',');
                text.Append(t.PlayerId.ToString(CultureInfo.InvariantCulture)).Append(':').Append(t.Map.ToString(CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        internal static Ticket[] UnpackTickets(string packed)
        {
            var tickets = new List<Ticket>();
            foreach (string part in (packed ?? "").Split(','))
            {
                string[] pair = part.Split(':');
                if (pair.Length == 2
                    && int.TryParse(pair[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int player)
                    && int.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int map))
                {
                    tickets.Add(new Ticket { PlayerId = player, Map = map });
                }
            }
            return tickets.ToArray();
        }
    }

    /// <summary>
    /// The Map Select screen's static RPCs (static RPCs need a SimulationBehaviour to live on, but no instance or
    /// NetworkObject - same trick as MatchFlowSync). Never added to anything. All of them are safe to repeat - the screen
    /// does, every second or two, in case someone wasn't listening yet.
    /// </summary>
    public class MapSelectSync : SimulationBehaviour
    {
        /// <summary>"This is my map" - to everyone.</summary>
        [Rpc]
        public static void PickRpc(NetworkRunner runner, int round, int map, RpcInfo info = default)
        {
            PlayerRef source = info.Source.IsRealPlayer ? info.Source : runner.LocalPlayer;
            if (source.IsRealPlayer) MapSelect.ApplyPick(round, source.PlayerId, map);
        }

        /// <summary>The host: whose turn it is.</summary>
        [Rpc]
        public static void PickerRpc(NetworkRunner runner, int round, int playerId)
        {
            MapSelect.ApplyPicker(round, playerId);
        }

        /// <summary>The host: the map, and the draw that picked it.</summary>
        [Rpc]
        public static void ResultRpc(NetworkRunner runner, int round, int winner, int start, int map, string mapId, string tickets)
        {
            MapSelect.Ticket[] unpacked = MapSelect.UnpackTickets(tickets);
            if (unpacked.Length == 0 || string.IsNullOrEmpty(mapId)) return;
            MapSelect.ApplyResult(new MapSelect.Outcome
            {
                Round = round,
                Tickets = unpacked,
                Winner = Mathf.Clamp(winner, 0, unpacked.Length - 1),
                Start = Mathf.Clamp(start, 0, unpacked.Length - 1),
                Map = map,
                MapId = mapId
            });
        }

        internal static void SendResult(NetworkRunner runner, MapSelect.Outcome o) =>
            ResultRpc(runner, o.Round, o.Winner, o.Start, o.Map, o.MapId, MapSelect.PackTickets(o.Tickets));
    }
}
