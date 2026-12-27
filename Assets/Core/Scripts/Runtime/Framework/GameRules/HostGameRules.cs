using System;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The kind of game (2026-12-20). Cooperative: the team chases a target score each round, with in-round predictions
    /// and the between-rounds Predictions Market. Competitive: every player for themselves - no predictions, no team score,
    /// everyone starts each round at 0, challenges pay a bonus to the first to complete them instead of time, and the
    /// player with the most points over all the rounds wins. Stored by number in the session (never renumber).
    /// </summary>
    public enum GameType
    {
        Cooperative = 0,
        Competitive = 1
    }

    /// <summary>
    /// Who picks each round's map on the Map Select screen (2026-12-27, replacing one map - or Random - for the whole game;
    /// see MapSelectController). Stored by number in the session (never renumber).
    /// </summary>
    public enum MapChoice
    {
        /// <summary>The host picks every round.</summary>
        HostsChoice = 0,
        /// <summary>One player a round, at random; nobody picks again until everyone has.</summary>
        RoundRobin = 1,
        /// <summary>Everyone picks; one of the picks is drawn at random (two picks for a map = twice the chance).</summary>
        EveryoneVotes = 2
    }

    /// <summary>
    /// The rule set chosen on the Host Game screen (see HostGameController). Stored as concrete values
    /// rather than slider/dropdown indices, the same convention as GraphicsSettingsData, so whatever
    /// eventually starts the hosted session (the Fusion 2 host flow, not wired up yet) can read these
    /// directly without knowing anything about the screen's option lists.
    ///
    /// Sentinel values: <see cref="Lives"/> == -1 means Unlimited, and <see cref="DeathPenalty"/> == -1
    /// means All (the player loses every point they have).
    ///
    /// Field defaults are the Host Game screen's defaults (2026-12-08, when the presets were removed): 2:00 round and
    /// bonus time, 3 rounds, unlimited lives, 500 starting points, no death penalty, 1500 average target score growing
    /// x1.2, everyone votes on each round's map.
    /// </summary>
    [Serializable]
    public class HostGameRulesData
    {
        public bool IsPublic = true;

        /// <summary>Cooperative or Competitive (2026-12-20) - Host Game's GAME TYPE row, the first Filter Results row.</summary>
        public GameType GameType = GameType.Cooperative;

        /// <summary>Who picks each round's map (2026-12-27) - the MAP SELECTION row on Host Game and Filter Results.</summary>
        public MapChoice MapChoice = MapChoice.EveryoneVotes;

        /// <summary>Practice only (the map's name in menus). In a real game the map is picked before every round - see <see cref="MapChoice"/>.</summary>
        public string MapName = "";
        public int MaxPlayers = 8;
        public int RoundTimeSeconds = 120;
        public int BonusTimeSeconds = 120;
        public int Lives = -1;
        public int StartingPoints = 500;
        public int DeathPenalty = 0;
        public float WagerPayout = 3f;
        public bool ItemsEnabled = true;
        public bool PickupsEnabled = true;

        /// <summary>
        /// Average Target Score (Host Game screen, host only - not a search filter): the per-player score the
        /// team must average by the end of round 1. The round's team target is this times the number of
        /// players, growing by a fixed step each round already cleared (see <see cref="TargetScoreGrowth"/>).
        /// </summary>
        public int AverageTargetScore = 1500;

        /// <summary>
        /// Target Score Growth (Host Game screen, host only): every round the team clears adds (this - 1) x round 1's target
        /// - x1.2 on 4000 goes 4000, 4800, 5600, 6400... (additive since 2026-11-22; it used to multiply every round).
        /// 1.0 = never gets harder.
        /// </summary>
        public float TargetScoreGrowth = 1.2f;

        /// <summary>Points a player earns for each whole second left on the bonus timer when they reach the end point. Not on any screen yet.</summary>
        public int BonusPointsPerSecond = 10;

        /// <summary>Percent of a player's final score they keep (on top of Starting Points) going into the next round. Not on any screen yet.</summary>
        public int CarryOverPercent = 5;

        /// <summary>
        /// Practice only: the map prefab to play (its file name in Assets/Core/Prefabs/Maps, e.g. "LastStop"). In a real
        /// game each round's map comes from the Map Select screen (MapSelect.ChosenMapId, 2026-12-27).
        /// </summary>
        public string MapPrefab = "";

        /// <summary>
        /// Message Builder Chat Only (2026-11-10): nobody types in this game's chat - everything goes through the
        /// message builder (ChatOverlay). Not on the Host Game screen: it's the host's own Settings > Gameplay
        /// choice, copied in when the game is hosted (FusionSessionService.HostGameAsync). Not part of any preset.
        /// </summary>
        public bool MessageBuilderOnly;

        /// <summary>
        /// Max Rounds (2026-11-13): the game ends after this many rounds even if the team keeps hitting the target,
        /// and goes to the Game Results screen. Missing a target still ends it sooner. -1 = Unlimited. Host Game
        /// slider (1-9, then Unlimited - since 2026-12-08) and a search filter. Default 3.
        /// </summary>
        public int MaxRounds = 3;

        /// <summary>True when <see cref="MaxRounds"/> limits the game (anything above 0).</summary>
        public bool HasRoundLimit => MaxRounds > 0;

        /// <summary>A Competitive game (2026-12-20).</summary>
        public bool IsCompetitive => GameType == GameType.Competitive;

        // ----- defaults by game type (2026-12-20) -----
        // The rows a game type has in common (Visibility, Map Selection, Max Players, Lives, Items, Pickup) keep their values when
        // the type changes; these are the ones whose defaults differ.

        public const int CooperativeRoundTimeSeconds = 120;
        public const int CooperativeBonusTimeSeconds = 120;
        public const int CooperativeDeathPenalty = 0;
        public const int CompetitiveRoundTimeSeconds = 180;
        public const int CompetitiveBonusTimeSeconds = 180;
        public const int CompetitiveDeathPenalty = 25;
        public const int DefaultMaxRounds = 3;

        /// <summary>
        /// Switches to <paramref name="type"/> and puts its own defaults on the rows that differ between the types:
        /// Round Time and Bonus Time (2:00 / 3:00), Death Penalty (0 / 25), and Max Rounds (back to 3 if it was Unlimited,
        /// which Competitive doesn't have). Competitive also has no Starting Points (everyone starts every round at 0).
        /// Nothing changes if it's already that type.
        /// </summary>
        public void SwitchGameType(GameType type)
        {
            if (GameType == type) return;
            GameType = type;
            bool competitive = type == GameType.Competitive;
            RoundTimeSeconds = competitive ? CompetitiveRoundTimeSeconds : CooperativeRoundTimeSeconds;
            BonusTimeSeconds = competitive ? CompetitiveBonusTimeSeconds : CooperativeBonusTimeSeconds;
            DeathPenalty = competitive ? CompetitiveDeathPenalty : CooperativeDeathPenalty;
            if (!HasRoundLimit) MaxRounds = DefaultMaxRounds;
            if (competitive) StartingPoints = 0;
            else if (StartingPoints == 0) StartingPoints = new HostGameRulesData().StartingPoints;
        }

        public HostGameRulesData Clone() => (HostGameRulesData)MemberwiseClone();

        /// <summary>Copies every rule from <paramref name="preset"/> (not MapPrefab or MessageBuilderOnly).</summary>
        public void CopyFrom(HostGameRulesData preset)
        {
            IsPublic = preset.IsPublic;
            GameType = preset.GameType;
            MapChoice = preset.MapChoice;
            MapName = preset.MapName;
            MaxPlayers = preset.MaxPlayers;
            RoundTimeSeconds = preset.RoundTimeSeconds;
            BonusTimeSeconds = preset.BonusTimeSeconds;
            Lives = preset.Lives;
            StartingPoints = preset.StartingPoints;
            DeathPenalty = preset.DeathPenalty;
            WagerPayout = preset.WagerPayout;
            ItemsEnabled = preset.ItemsEnabled;
            PickupsEnabled = preset.PickupsEnabled;
            AverageTargetScore = preset.AverageTargetScore;
            TargetScoreGrowth = preset.TargetScoreGrowth;
            BonusPointsPerSecond = preset.BonusPointsPerSecond;
            CarryOverPercent = preset.CarryOverPercent;
            MaxRounds = preset.MaxRounds;
        }
    }

    /// <summary>
    /// Holds the most recently configured Host Game rules for the lifetime of the running game (not
    /// saved to disk), so backing out of the Host Game screen and returning keeps what was picked.
    /// </summary>
    public static class HostGameRules
    {
        public static HostGameRulesData Current { get; set; } = new HostGameRulesData();
    }
}
