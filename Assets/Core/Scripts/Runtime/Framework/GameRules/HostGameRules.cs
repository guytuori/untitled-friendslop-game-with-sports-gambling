using System;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The rule set chosen on the Host Game screen (see HostGameController). Stored as concrete values
    /// rather than slider/dropdown indices, the same convention as GraphicsSettingsData, so whatever
    /// eventually starts the hosted session (the Fusion 2 host flow, not wired up yet) can read these
    /// directly without knowing anything about the screen's option lists.
    ///
    /// Sentinel values: <see cref="Lives"/> == -1 means Unlimited, and <see cref="DeathPenalty"/> == -1
    /// means All (the player loses every point they have).
    ///
    /// Field defaults match the Normal preset (see <see cref="HostGamePresets"/>), so a fresh Host Game
    /// screen starts on Normal. Presets don't touch <see cref="IsPublic"/> - visibility isn't part of any
    /// preset.
    /// </summary>
    [Serializable]
    public class HostGameRulesData
    {
        public bool IsPublic = true;
        public string MapName = "Random";
        public int MaxPlayers = 8;
        public int RoundTimeSeconds = 180;
        public int BonusTimeSeconds = 180;
        public int Lives = -1;
        public int StartingPoints = 500;
        public int DeathPenalty = 50;
        public float WagerPayout = 3f;
        public bool ItemsEnabled = true;
        public bool PickupsEnabled = true;

        /// <summary>
        /// Average Target Score (Host Game screen, host only - not a search filter): the per-player score the
        /// team must average by the end of round 1. The round's team target is this times the number of
        /// players, growing by a fixed step each round already cleared (see <see cref="TargetScoreGrowth"/>).
        /// </summary>
        public int AverageTargetScore = 2000;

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
        /// The map prefab this game actually plays (its file name in Assets/Core/Prefabs/Maps, e.g. "LastStop"),
        /// worked out from the selected map when the game is hosted - see HostGameController.MapEntry.mapPrefab.
        /// Not part of any preset or search filter; those go by <see cref="MapName"/>, the name shown in menus.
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
        /// and goes to the Game Results screen. Missing a target still ends it sooner. -1 = No Limit. Host Game
        /// slider (3-9, then No Limit) and a search filter. The field default matches the Normal preset (5).
        /// </summary>
        public int MaxRounds = 5;

        /// <summary>True when <see cref="MaxRounds"/> limits the game (anything above 0).</summary>
        public bool HasRoundLimit => MaxRounds > 0;

        public HostGameRulesData Clone() => (HostGameRulesData)MemberwiseClone();

        /// <summary>Copies every field from <paramref name="other"/>, including IsPublic.</summary>
        public void CopyFrom(HostGameRulesData other)
        {
            IsPublic = other.IsPublic;
            ApplyPreset(other);
        }

        /// <summary>Copies every preset-controlled field from <paramref name="preset"/>, leaving IsPublic as-is.</summary>
        public void ApplyPreset(HostGameRulesData preset)
        {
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
    /// The Host Game screen's Normal / Hard / Very Hard presets. Map names must match HostGameController's map display names.
    /// 2026-11-22 (after a full Normal game was almost too easy): Starting Points 500 / 400 / 300, Target Score Growth
    /// x1.2 for all three, Hard 9 rounds. Players 8 / 8 / 4 and Random map for Normal and Hard were already so.
    /// </summary>
    public static class HostGamePresets
    {
        public static HostGameRulesData Normal => new HostGameRulesData
        {
            MapName = "Random", MaxPlayers = 8, RoundTimeSeconds = 180, BonusTimeSeconds = 180, Lives = -1,
            StartingPoints = 500, DeathPenalty = 50, WagerPayout = 3f, ItemsEnabled = true, PickupsEnabled = true,
            AverageTargetScore = 2000, TargetScoreGrowth = 1.2f, MaxRounds = 5
        };

        public static HostGameRulesData Hard => new HostGameRulesData
        {
            MapName = "Random", MaxPlayers = 8, RoundTimeSeconds = 150, BonusTimeSeconds = 150, Lives = 10,
            StartingPoints = 400, DeathPenalty = 100, WagerPayout = 3f, ItemsEnabled = true, PickupsEnabled = true,
            AverageTargetScore = 3000, TargetScoreGrowth = 1.2f, MaxRounds = 9
        };

        public static HostGameRulesData VeryHard => new HostGameRulesData
        {
            MapName = "Last Stop", MaxPlayers = 4, RoundTimeSeconds = 90, BonusTimeSeconds = 90, Lives = 1,
            StartingPoints = 300, DeathPenalty = -1, WagerPayout = 2.5f, ItemsEnabled = false, PickupsEnabled = false,
            AverageTargetScore = 4000, TargetScoreGrowth = 1.2f, MaxRounds = -1
        };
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
