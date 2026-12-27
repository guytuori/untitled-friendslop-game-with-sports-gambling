using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// What a player browsing public games wants to see: a set of rule values plus an "All" flag per rule. A rule
    /// whose All flag is set isn't filtered on at all. A new filter has every rule on All (show everything) - what
    /// Join Game > Browse Games starts with; the Game Browser's Filter Results screen (HostGameController in
    /// FindGamesFilter mode) edits one. The Normal / Hard / Very Hard search presets were removed 2026-12-08.
    /// </summary>
    [Serializable]
    public class GameSearchFilter
    {
        /// <summary>The value each non-All rule must match. IsPublic is unused - only public games are listed.</summary>
        public HostGameRulesData Values = new HostGameRulesData();

        /// <summary>
        /// Only games of <see cref="HostGameRulesData.GameType"/> in <see cref="Values"/> (2026-12-20). Off on a new filter, so
        /// Browse Games and Quick Join see both kinds; the Filter Results screen always turns it on (its GAME TYPE row has no
        /// All box - the other rows depend on the type).
        /// </summary>
        public bool FilterGameType;

        public bool AllMapChoices = true;
        public bool AllMaxPlayers = true;
        public bool AllRoundTimes = true;
        public bool AllBonusTimes = true;
        public bool AllLives = true;

        public bool AllStartingPoints = true;
        public bool AllDeathPenalties = true;
        public bool AllWagerPayouts = true;
        public bool AllItems = true;
        public bool AllPickups = true;

        /// <summary>Max Rounds (2026-11-13) isn't filtered on while this is set.</summary>
        public bool AllMaxRounds = true;

        public bool Matches(HostGameRulesData game)
        {
            // Settings > Gameplay > Message Builder Chat Only (2026-11-10): only games whose host has it on too.
            // Not on any search screen - it applies to every search, Quick Join and Browse Games alike.
            if (GameplaySettings.Current.MessageBuilderChatOnly && !game.MessageBuilderOnly) return false;

            if (FilterGameType && game.GameType != Values.GameType) return false;
            if (!AllMapChoices && game.MapChoice != Values.MapChoice) return false;
            if (!AllMaxPlayers && game.MaxPlayers != Values.MaxPlayers) return false;
            if (!AllRoundTimes && game.RoundTimeSeconds != Values.RoundTimeSeconds) return false;
            if (!AllBonusTimes && game.BonusTimeSeconds != Values.BonusTimeSeconds) return false;

            if (!AllLives && game.Lives != Values.Lives) return false;

            // Competitive games have no Starting Points (everyone starts each round at 0) - not a filter there.
            if (!AllStartingPoints && !Values.IsCompetitive && game.StartingPoints != Values.StartingPoints) return false;
            if (!AllDeathPenalties && game.DeathPenalty != Values.DeathPenalty) return false;
            // Wager Payout isn't a rule any more (2026-11-17: a winning share always pays 100), so it's never filtered on.
            if (!AllItems && game.ItemsEnabled != Values.ItemsEnabled) return false;
            if (!AllPickups && game.PickupsEnabled != Values.PickupsEnabled) return false;

            if (!AllMaxRounds && game.MaxRounds != Values.MaxRounds) return false;
            return true;
        }

        public GameSearchFilter Clone()
        {
            var copy = (GameSearchFilter)MemberwiseClone();
            copy.Values = Values.Clone();
            return copy;
        }

        public void CopyFrom(GameSearchFilter other)
        {
            Values.CopyFrom(other.Values);
            FilterGameType = other.FilterGameType;
            AllMapChoices = other.AllMapChoices;
            AllMaxPlayers = other.AllMaxPlayers;
            AllRoundTimes = other.AllRoundTimes;
            AllBonusTimes = other.AllBonusTimes;
            AllLives = other.AllLives;
            AllStartingPoints = other.AllStartingPoints;
            AllDeathPenalties = other.AllDeathPenalties;
            AllWagerPayouts = other.AllWagerPayouts;
            AllItems = other.AllItems;
            AllPickups = other.AllPickups;
            AllMaxRounds = other.AllMaxRounds;
        }
    }

    /// <summary>Search state carried between the Join Game screens for as long as the game is running (not saved to disk).</summary>
    public static class GameSearch
    {
        /// <summary>The most games the Game Browser lists (2026-12-08).</summary>
        public const int MaxBrowserResults = 30;

        /// <summary>The filter the Game Browser applies. Join Game > Browse Games resets it to show everything; Find Games on the Filter Results screen sets it.</summary>
        public static GameSearchFilter CurrentFilter { get; set; } = new GameSearchFilter();

        /// <summary>What the Filter Results screen edits: a copy of <see cref="CurrentFilter"/>, made when it's opened, so Back there changes nothing.</summary>
        public static GameSearchFilter CustomFilter { get; set; } = new GameSearchFilter();

        /// <summary>
        /// Set by the Filter Results screen's Back: the Game Browser shows <see cref="BrowserResults"/> again exactly as
        /// they were (same rows, same status line, same row focused) instead of querying for games. Cleared once used.
        /// </summary>
        public static bool RestoreBrowserResults { get; set; }

        /// <summary>The rows the Game Browser last showed (see <see cref="RestoreBrowserResults"/>). Null before the first query.</summary>
        public static List<GameSessionListing> BrowserResults { get; set; }

        /// <summary>The Game Browser's status line for <see cref="BrowserResults"/>.</summary>
        public static string BrowserStatus { get; set; } = "";

        /// <summary>The Game Browser row that had focus when it was left (-1 = none).</summary>
        public static int BrowserFocusedRow { get; set; } = -1;
    }

    /// <summary>One hosted game as shown in the Game Browser. For real games SessionName is the room code.</summary>
    public class GameSessionListing
    {
        public string SessionName;
        public int PlayerCount;

        /// <summary>When the host created the game (Unix seconds, UTC) - lists are sorted oldest (open longest) first. 0 if unknown.</summary>
        public int CreatedUnixSeconds;
        public HostGameRulesData Rules;
    }

    /// <summary>
    /// Where the Game Browser gets its list of hosted games: <see cref="FusionGameSessionSource"/> (real
    /// public games through Photon Fusion 2) or <see cref="SampleGameSessionSource"/> (fake games for
    /// testing the table). onResult may be called more than once - every time the list changes - until
    /// <see cref="Stop"/>. onError reports a player-facing connection problem.
    /// </summary>
    public interface IGameSessionSource
    {
        void RequestSessions(Action<IReadOnlyList<GameSessionListing>> onResult, Action<string> onError);
        void Stop();
    }

    public class EmptyGameSessionSource : IGameSessionSource
    {
        public void RequestSessions(Action<IReadOnlyList<GameSessionListing>> onResult, Action<string> onError) =>
            onResult(Array.Empty<GameSessionListing>());

        public void Stop() { }
    }

    /// <summary>
    /// Real public games: joins Fusion's session lobby through FusionSessionService and passes on every
    /// session-list update (open, visible sessions only). Stop leaves the lobby.
    /// </summary>
    public class FusionGameSessionSource : IGameSessionSource
    {
        private Action<IReadOnlyList<GameSessionListing>> m_OnResult;
        private Action<string> m_OnError;
        private bool m_Subscribed;

        public void RequestSessions(Action<IReadOnlyList<GameSessionListing>> onResult, Action<string> onError)
        {
            m_OnResult = onResult;
            m_OnError = onError;

            FusionSessionService service = FusionSessionService.Instance;
            if (!m_Subscribed)
            {
                service.SessionListUpdated += OnListUpdated;
                service.LobbyError += OnLobbyError;
                m_Subscribed = true;
            }

            if (service.HasSessionList) OnListUpdated(service.Sessions);
            service.EnsureInLobby();
        }

        public void Stop()
        {
            if (!m_Subscribed) return;
            m_Subscribed = false;

            FusionSessionService service = FusionSessionService.Instance;
            service.SessionListUpdated -= OnListUpdated;
            service.LobbyError -= OnLobbyError;
            service.LeaveLobby();
        }

        private void OnListUpdated(IReadOnlyList<GameSessionListing> sessions) => m_OnResult?.Invoke(sessions);
        private void OnLobbyError(string message) => m_OnError?.Invoke(message);
    }

    /// <summary>
    /// Fake hosted games for building and testing the Game Browser before real hosting exists. Always the
    /// same list (fixed seed). Roughly 70% of the games keep the Host Game screen's default lives, points and
    /// items, so filtering on those finds some results.
    /// </summary>
    public class SampleGameSessionSource : IGameSessionSource
    {
        private const int SessionCount = 24;

        private static readonly int[] MaxPlayerChoices = { 4, 6, 8, 10, 12, 16 };
        private static readonly int[] RoundTimeChoices = { 60, 90, 120, 150, 180, 210, 240, 270, 300 };
        private static readonly int[] BonusTimeChoices = RoundTimeChoices; // same as Round Time (2026-11-15)
        private static readonly int[] MaxRoundsChoices = { 1, 2, 3, 4, 5, 6, 7, 8, 9, -1 };
        private static readonly int[] LivesChoices = { 1, 3, 5, 10, 20, -1 };
        private static readonly int[] StartingPointsChoices = { 0, 100, 500, 800, 1000 };
        private static readonly int[] DeathPenaltyChoices = { 0, 25, 50, 75, 100, -1 };
        private static readonly float[] WagerPayoutChoices = { 2.5f, 3f, 3.5f, 4f, 4.5f, 5f };

        private List<GameSessionListing> m_Sessions;

        public void RequestSessions(Action<IReadOnlyList<GameSessionListing>> onResult, Action<string> onError)
        {
            m_Sessions ??= Generate();
            onResult(m_Sessions);
        }

        public void Stop() { }

        private static List<GameSessionListing> Generate()
        {
            var random = new System.Random(1234);
            var sessions = new List<GameSessionListing>(SessionCount);

            for (int i = 0; i < SessionCount; i++)
            {
                var rules = new HostGameRulesData();
                rules.MapChoice = (MapChoice)random.Next(3);
                rules.MaxPlayers = MaxPlayerChoices[random.Next(MaxPlayerChoices.Length)];
                rules.RoundTimeSeconds = RoundTimeChoices[random.Next(RoundTimeChoices.Length)];
                rules.BonusTimeSeconds = BonusTimeChoices[random.Next(BonusTimeChoices.Length)];
                rules.MaxRounds = MaxRoundsChoices[random.Next(MaxRoundsChoices.Length)];
                rules.WagerPayout = WagerPayoutChoices[random.Next(WagerPayoutChoices.Length)];
                if (random.Next(3) == 0)
                {
                    rules.GameType = GameType.Competitive; // about a third (2026-12-20)
                    rules.StartingPoints = 0;
                    if (rules.MaxRounds < 0) rules.MaxRounds = HostGameRulesData.DefaultMaxRounds;
                }

                if (random.NextDouble() > 0.7)
                {
                    rules.Lives = LivesChoices[random.Next(LivesChoices.Length)];
                    if (!rules.IsCompetitive) rules.StartingPoints = StartingPointsChoices[random.Next(StartingPointsChoices.Length)];
                    rules.DeathPenalty = DeathPenaltyChoices[random.Next(DeathPenaltyChoices.Length)];
                    rules.ItemsEnabled = random.Next(2) == 0;
                    rules.PickupsEnabled = random.Next(2) == 0;
                }

                sessions.Add(new GameSessionListing
                {
                    SessionName = $"Sample Game {i + 1}",
                    PlayerCount = 1 + random.Next(rules.MaxPlayers - 1),
                    CreatedUnixSeconds = 1_800_000_000 + i * 60 + random.Next(60),
                    Rules = rules
                });
            }

            return sessions;
        }
    }

    /// <summary>Shared display formatting for rule values (Host Game screen, Custom search screen, Game Browser).</summary>
    public static class GameRulesFormat
    {
        public static string Time(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
        public static string Lives(int lives) => lives < 0 ? Loc.T("Unlimited") : lives.ToString(CultureInfo.InvariantCulture);
        public static string DeathPenalty(int penalty) => penalty < 0 ? Loc.T("All") : penalty.ToString(CultureInfo.InvariantCulture);
        public static string Payout(float payout) => payout.ToString("0.#", CultureInfo.InvariantCulture);
        public static string OnOff(bool on) => Loc.T(on ? "On" : "Off");
        public static string MaxRounds(int rounds) => rounds > 0 ? rounds.ToString(CultureInfo.InvariantCulture) : Loc.T("Unlimited");
        public static string MapChoice(MapChoice choice) => Loc.T(MapChoiceName(choice));

        /// <summary>The English name (a LocStrings key).</summary>
        public static string MapChoiceName(MapChoice choice) => choice switch
        {
            Blocks.Gameplay.Core.MapChoice.HostsChoice => "Host's Choice",
            Blocks.Gameplay.Core.MapChoice.RoundRobin => "Round-Robin",
            _ => "Everyone Votes"
        };

        public static string GameType(GameType type) => Loc.T(type == Blocks.Gameplay.Core.GameType.Competitive ? "Competitive" : "Cooperative");
    }
}
