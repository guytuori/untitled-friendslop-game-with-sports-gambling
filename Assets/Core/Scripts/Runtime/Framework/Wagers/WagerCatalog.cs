using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// What used to make a wager pop up about a player (the old section headers in wagers.txt). Since 2026-12-08 wagers
    /// are served at random instead (WagerManager), so templates are all None; LocalActionTracker still reports these.
    /// </summary>
    public enum WagerTrigger
    {
        /// <summary>"No particular trigger" - offered every so often about a random player.</summary>
        None = 0,
        Jump = 1,
        /// <summary>Started running on the ground (no wagers use it since the walk button ones replaced them).</summary>
        Run = 2,
        GrindRail = 3,
        WallRun = 4,
        /// <summary>Got on any pole (sections that just say "pole").</summary>
        PoleClimb = 5,
        /// <summary>Not a section in the text file: fired when a player claims a challenge, so any challenge-only wager can follow.</summary>
        ChallengeStart = 6,
        /// <summary>Got on an upright (climbing) pole.</summary>
        VerticalPole = 7,
        /// <summary>Got on a horizontal pole (a bar).</summary>
        HorizontalPole = 8,
        /// <summary>"On all movement" (2026-11-22): offered when the player does any of the movement triggers above.</summary>
        AnyMovement = 9,
        /// <summary>Started walking on the ground (the walk button held / on while moving).</summary>
        Walk = 9
    }

    /// <summary>The hidden per-player number a wager is about. Seconds stats are tracked in tenths of a second.</summary>
    public enum WagerStat
    {
        Jumps = 0,
        RunSeconds = 1,
        RailSeconds = 2,
        RailJumps = 3,
        WallJumps = 4,
        WallSeconds = 5,
        PoleSeconds = 6,
        PoleJumps = 7,
        Deaths = 8,
        IceSeconds = 9,
        /// <summary>Score reached at any point (resolves YES the moment it's reached).</summary>
        ScoreReached = 10,
        /// <summary>Score at the end of the round (only resolves then).</summary>
        FinalScore = 11,
        /// <summary>Pickups collected this round (PickupManager). Only offered on maps that have pickups left.</summary>
        Pickups = 12,
        /// <summary>Items received from item boxes this round. Only offered when items are on and the map has boxes.</summary>
        Items = 13,
        /// <summary>Seconds walking on the ground (the walk button) - added 2026-10-30 with the per-wager spans.</summary>
        WalkSeconds = 14,
        VerticalPoleSeconds = 15,
        VerticalPoleJumps = 16,
        /// <summary>Complete turns round an upright pole (Pole Swing 2).</summary>
        VerticalPoleRotations = 17,
        HorizontalPoleSeconds = 18,
        HorizontalPoleJumps = 19,
        /// <summary>Complete turns round a bar (Pole Swing 2).</summary>
        HorizontalPoleRotations = 20,
        /// <summary>Complete turns round any pole.</summary>
        PoleRotations = 21,
        /// <summary>Times climbing onto a zoo dinosaur (DinosaurRider) - 2026-11-08.</summary>
        DinosaurRides = 22,
        /// <summary>Seconds riding zoo dinosaurs.</summary>
        DinosaurRideSeconds = 23,

        // ----- 2026-11-22: distances (whole units = meters; shown as yards in English), falls, Ninja Pirate Tower -----

        /// <summary>Distance moved, any way at all (running, falling, rails, riding...) - teleports and respawns don't count.</summary>
        TravelDistance = 24,
        /// <summary>Distance covered running on the ground.</summary>
        RunDistance = 25,
        /// <summary>Distance covered walking on the ground (the walk button).</summary>
        WalkDistance = 26,
        /// <summary>Total height fallen: every bit of downward movement while in the air (jumps included).</summary>
        FallDistance = 27,
        /// <summary>The longest single fall this round: from the top of a jump / ledge to where the player lands (or is now).</summary>
        LongestFall = 28,
        /// <summary>Internal, not for wagers: the longest single fall seen since the player's previous stats report (see WagerManager's single-fall windows).</summary>
        RecentFall = 29,
        /// <summary>Times touching the water (the rising water or any water volume).</summary>
        WaterTouches = 30,
        /// <summary>Pumps set off (Ninja Pirate Tower's rising water).</summary>
        PumpActivations = 31,
        /// <summary>Times hit by a cannonball (Ninja Pirate Tower).</summary>
        CannonHits = 32,
        /// <summary>Cannons fired with Interact (Ninja Pirate Tower).</summary>
        CannonShots = 33,
        /// <summary>Doors opened or closed with Interact.</summary>
        DoorToggles = 34,

        /// <summary>
        /// Internal, not for wagers (2026-12-11): points this player got from points items (Small / Medium / Big Points) - the
        /// Game Results screen's "★ FROM ITEMS". Counted by the player who used them, so it travels with their other stats.
        /// </summary>
        ItemPoints = 35
    }

    /// <summary>How long a wager runs.</summary>
    public enum WagerScope
    {
        /// <summary>To the end of the round ("before the end of the round").</summary>
        Round = 0,
        /// <summary>
        /// The subject's NEXT challenge ("during his next challenge", 2026-12-08; it was their current one, !CHALLENGE!): once
        /// betting closes it waits for them to start a challenge, counts from that start and settles when that challenge
        /// ends. Refunded if they don't start one before the round ends.
        /// </summary>
        Challenge = 1,
        /// <summary>
        /// For a rolled number of seconds ("in the next [20-40] seconds"), starting when betting on it closes (2026-12-08 -
        /// it used to start when offered). Counts from what the player had done then (score ones are the score itself,
        /// not points gained).
        /// </summary>
        Window = 2
    }

    /// <summary>
    /// The master list of wagers, built from wagers.txt by Friendslop > Wagers > Update Wager Master List
    /// From Text File (WagerCatalogImporter - it also re-runs whenever the text file is saved), and stored
    /// at Resources/WagerCatalog. Don't edit the asset by hand - edit the text file.
    ///
    /// Template indices are what's networked (WagerManager), so every player must be on the same build.
    /// </summary>
    public class WagerCatalog : ScriptableObject
    {
        public const string ResourcePath = "WagerCatalog";

        /// <summary>
        /// Bumped when the importer changes how it reads the text file, so the editor re-imports an older list by
        /// itself. 2 (2026-10-30): per-wager spans in brackets ([1-100]) and "in the next [40-90] seconds".
        /// 3 (2026-11-08): map-only wagers (!DINOSAUR ZOO!) and the dinosaur-riding stats.
        /// 4 (2026-11-17): "score [N] points" (points gained, <see cref="Template.scoreGained"/>) and "jump from walls".
        /// 5 (2026-11-22): distance, fall and Ninja Pirate Tower stats, and the "On all movement" section.
        /// 6 (2026-12-08): "X Type:" sections (<see cref="Template.category"/>), {highlighted words}, "during his next
        /// challenge", and "(s)" plurals.
        /// 7 (2026-12-11): the game-wide Predictions Market's wagers (<see cref="MarketTemplates"/>, from end_of_game_wagers.txt).
        /// </summary>
        public const int CurrentVersion = 7;

        [SerializeField] private int version;

        public int Version => version;

        [Serializable]
        public class Template
        {
            [Tooltip("The wager as shown, with [PLAYER] and the placeholders still in it (no !CHALLENGE! marker). The text file's [1-100] spans become [NUMBER] / [SECONDS_NUMBER] / [SCORE_NUMBER], and the time window's becomes [WINDOW_SECONDS] - the English text is the localization key (LocStrings).")]
            public string text;

            [Tooltip("The placeholder that gets the random number, e.g. NUMBER (empty if there isn't one).")]
            public string numberPlaceholder;

            [Tooltip("Random span for that number (inclusive) - this wager's own [min-max] in the text file.")]
            public int minNumber = 1;
            public int maxNumber = 100;

            [Tooltip("Window wagers: the placeholder that gets the window's length (WINDOW_SECONDS), else empty.")]
            public string windowPlaceholder;

            [Tooltip("Window wagers: random span for the window's length in seconds (inclusive) - the [min-max] after 'in the next'.")]
            public int minWindowSeconds;
            public int maxWindowSeconds;

            public WagerTrigger trigger;

            [Tooltip("The wager's type - its section in the text file without 'Type' (\"Jump Type:\" -> Jump). WagerManager offers at most one wager of a type every 20 s.")]
            public string category;

            public WagerScope scope;
            public WagerStat stat;

            [Tooltip("Score wagers worded 'score [N] points' (2026-11-17): the points gained from when it's offered, not the score itself ('achieve a score of [N]').")]
            public bool scoreGained;

            [Tooltip("Map-only wagers (a !MAP NAME! marker in the text file, e.g. !DINOSAUR ZOO!): the map id (MapCatalog, e.g. DinosaurZoo) it's offered on. Empty = every map.")]
            public string mapId;

            [Tooltip("False when the line couldn't be read properly (no number to roll) - never offered. Pickup wagers are offered whenever the map has pickups left, item wagers whenever items are on and the map has item boxes.")]
            public bool supported = true;

            /// <summary>Seconds-based stats are stored in tenths of a second.</summary>
            public bool IsSeconds => WagerCatalog.IsSecondsStat(stat);
        }

        [SerializeField] private List<Template> templates = new List<Template>();

        [Tooltip("The between-rounds Predictions Market's wagers (2026-12-11), from end_of_game_wagers.txt - about the whole team, settled at the end of the game. Their numbers are per player per round (prorated when offered - PredictionMarket).")]
        [SerializeField] private List<Template> marketTemplates = new List<Template>();

        private static WagerCatalog s_Loaded;

        public IReadOnlyList<Template> Templates => templates;

        /// <summary>The Predictions Market's wagers (team-wide, whole game).</summary>
        public IReadOnlyList<Template> MarketTemplates => marketTemplates;

        public Template GetMarket(int index) => index >= 0 && index < marketTemplates.Count ? marketTemplates[index] : null;

        public static WagerCatalog Load()
        {
            if (s_Loaded == null) s_Loaded = Resources.Load<WagerCatalog>(ResourcePath);
            return s_Loaded;
        }

        public Template Get(int index) => index >= 0 && index < templates.Count ? templates[index] : null;

        public static bool IsSecondsStat(WagerStat stat) =>
            stat == WagerStat.RunSeconds || stat == WagerStat.RailSeconds || stat == WagerStat.WallSeconds ||
            stat == WagerStat.PoleSeconds || stat == WagerStat.IceSeconds || stat == WagerStat.WalkSeconds ||
            stat == WagerStat.VerticalPoleSeconds || stat == WagerStat.HorizontalPoleSeconds ||
            stat == WagerStat.DinosaurRideSeconds;

        public static bool IsScoreStat(WagerStat stat) => stat == WagerStat.ScoreReached || stat == WagerStat.FinalScore;

        /// <summary>Distance stats (2026-11-22), in whole units - meters, shown as yards in English (Loc.Units).</summary>
        public static bool IsDistanceStat(WagerStat stat) =>
            stat == WagerStat.TravelDistance || stat == WagerStat.RunDistance || stat == WagerStat.WalkDistance ||
            stat == WagerStat.FallDistance || stat == WagerStat.LongestFall || stat == WagerStat.RecentFall;

        /// <summary>Stats that are a best-so-far rather than a running total (they don't add up across rounds or challenges).</summary>
        public static bool IsMaxStat(WagerStat stat) => stat == WagerStat.LongestFall || stat == WagerStat.RecentFall;

        /// <summary>How {highlighted} words look on the ticker's current wager: a yellow highlighter mark over them.</summary>
        public const string HighlightOpen = "<mark=#FFD400A6>";
        public const string HighlightClose = "</mark>";

        // [PLACEHOLDER], "(s)", "(one|many)", and the highlight braces - read left to right in one pass.
        private static readonly Regex FormatToken = new Regex(@"\[([A-Z_]+)\]|\((s)\)|\(([^()|]*)\|([^()|]*)\)|[{}]");

        /// <summary>
        /// The wager's text with the player's name, the rolled number and (window wagers) the rolled window filled in, and
        /// any "unit" / "units" shown as yards in English or meters in the other languages (see Loc.Units).
        ///
        /// 2026-12-08: words in {braces} are the wager's key words - shown with a yellow highlighter when
        /// <paramref name="highlight"/> (the ticker's current wager), and the braces are never shown. "(s)" after a number
        /// is "s" unless that number is 1 ("1 time", "3 times"); "(one|many)" picks a word the same way (for translations,
        /// e.g. "(vez|veces)"). The number is the nearest number before it in the text.
        /// </summary>
        public static string Format(Template template, string playerName, int number, int windowSeconds = 0, bool highlight = false)
        {
            if (template == null) return "";
            string text = Loc.Units(Loc.T(template.text)); // "units" -> yards (English) / meters (the rest), 2026-11-22
            string name = playerName ?? Loc.T("Someone");
            int last = number;
            return FormatToken.Replace(text, m =>
            {
                string value = m.Value;
                if (value == "{") return highlight ? HighlightOpen : "";
                if (value == "}") return highlight ? HighlightClose : "";
                if (m.Groups[1].Success)
                {
                    string placeholder = m.Groups[1].Value;
                    if (placeholder == "PLAYER") return highlight ? "<noparse>" + name + "</noparse>" : name;
                    if (placeholder == template.numberPlaceholder) { last = number; return number.ToString(); }
                    if (placeholder == template.windowPlaceholder) { last = windowSeconds; return windowSeconds.ToString(); }
                    return value;
                }
                if (m.Groups[2].Success) return last == 1 ? "" : "s";
                return last == 1 ? m.Groups[3].Value : m.Groups[4].Value;
            });
        }

#if UNITY_EDITOR
        /// <summary>Editor only - used by WagerCatalogImporter.</summary>
        public void SetTemplates(List<Template> list, List<Template> marketList = null)
        {
            templates = list;
            marketTemplates = marketList ?? new List<Template>();
            version = CurrentVersion;
        }
#endif
    }

    /// <summary>
    /// Player actions the movement code reports as they happen (jumps of each kind). LocalActionTracker
    /// listens for its own player's and counts them for the wager system.
    /// </summary>
    public enum PlayerAction
    {
        Jump,
        RailJump,
        WallJump,
        PoleJump
    }

    public static class PlayerActions
    {
        /// <summary>Raised with the acting player's GameObject (the avatar root) and what they did.</summary>
        public static event Action<GameObject, PlayerAction> Performed;

        public static void Report(GameObject player, PlayerAction action)
        {
            if (player != null) Performed?.Invoke(player, action);
        }
    }
}
