using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Builds the wager master list (Resources/WagerCatalog.asset) from the plain-text wager file
    /// (<see cref="TextFilePath"/>), so new wagers are added by editing that file:
    ///
    ///   On jump:                                                      &lt;- a section header (ends with ':') = the trigger
    ///   Will [PLAYER] jump [1-100] times before the end of the game?  &lt;- a wager, with its own number span
    ///   Will [PLAYER] jump [1-50] times in the next [40-90] seconds?  &lt;- a window wager (its own window span)
    ///   !CHALLENGE! Will [PLAYER] jump [1-15] times before ...        &lt;- challenge-only (the marker isn't shown in game)
    ///   !DINOSAUR ZOO! Will [PLAYER] ride on a dinosaur [1-3] ...      &lt;- map-only (any other !NAME!: that map, e.g. DinosaurZoo)
    ///
    /// Every wager has its own [min-max] span (since 2026-10-30), so each one can be tuned on its own. A
    /// second span right after "in the next" makes it a window wager: the window's length in seconds is rolled
    /// from it, and the wager only runs that long (WagerScope.Window). In the master list the spans become
    /// placeholders - [NUMBER], or [SECONDS_NUMBER] / [SCORE_NUMBER] for time and score wagers, and
    /// [WINDOW_SECONDS] - and that English text is what LocStrings translates, so a new wording needs a new
    /// LocStrings row (the English shows until it has one).
    ///
    /// Headers: "No particular trigger", "On all movement" (any of the others, 2026-11-22), or ones mentioning grind
    /// (rail), wall, vertical pole, horizontal pole, pole, jump, walk or run. [PLAYER] becomes the player's display name.
    ///
    /// Distances (2026-11-22) are written as "units" (meters; shown as yards in English, Loc.Units): "travel [N] total
    /// units" (any movement), "run / walk [N] units", "fall [N] units total" (height fallen), "fall [N] units in a
    /// single fall" (longest single fall). Ninja Pirate Tower: "touch water", "activate a pump", "get shot by a
    /// cannon", "shoot a cannon", "open or close a door".
    ///
    /// Which hidden stat a wager is about is worked out from its wording (see InferStat - e.g. "jump ...
    /// from a vertical pole" = vertical pole jumps, "swing ... rotations on a horizontal pole" = turns round
    /// bars, "end with a score" = final score). To force one, put it in braces anywhere in the line, e.g.
    /// {RailSeconds} - see WagerStat for names. The summary after an update lists what each line was read
    /// as, so check it after adding wagers. Pickup wagers are offered on maps that have pickups (see
    /// PickupManager), item wagers when items are on and the map has item boxes.
    ///
    /// The old format (a named [NUMBER] placeholder, with its span under RANDOM SPANS at the bottom) still
    /// works for any line without a span of its own.
    ///
    /// Run from Friendslop > Wagers > Update Wager Master List From Text File; it also runs by itself
    /// whenever the text file is saved, and when the editor loads if there's no list yet or it was made by an
    /// older version of this importer (WagerCatalog.CurrentVersion).
    /// </summary>
    [InitializeOnLoad]
    public static class WagerCatalogImporter
    {
        public const string TextFilePath = "Assets/Core/Scenes/Core/wagers.txt";
        private const string CatalogPath = "Assets/Core/Resources/" + WagerCatalog.ResourcePath + ".asset";
        private const string ChallengeMarker = "!CHALLENGE!";

        /// <summary>A map-only wager: !DINOSAUR ZOO! -> offered only on DinosaurZoo (2026-11-08). Any marker but !CHALLENGE!.</summary>
        private static readonly Regex MapMarker = new Regex(@"^!\s*([A-Za-z0-9 ]+?)\s*!");
        private const string SpansHeader = "RANDOM SPANS";
        private const string WindowPlaceholder = "WINDOW_SECONDS";

        private static readonly Regex Placeholder = new Regex(@"\[([A-Za-z_]+)\]");
        private static readonly Regex InlineSpan = new Regex(@"\[\s*(\d+)\s*-\s*(\d+)\s*\]");
        private static readonly Regex WindowLead = new Regex(@"in\s+the\s+next\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex StatTag = new Regex(@"\{\s*([A-Za-z]+)\s*\}");
        private static readonly Regex Range = new Regex(@"^\s*(-?\d+)\s*-\s*(-?\d+)\s*$");

        static WagerCatalogImporter()
        {
            EditorApplication.delayCall += () =>
            {
                if (!File.Exists(TextFilePath)) return;
                var catalog = AssetDatabase.LoadAssetAtPath<WagerCatalog>(CatalogPath);
                if (catalog == null || catalog.Version < WagerCatalog.CurrentVersion) Import(showDialog: false);
            };
        }

        [MenuItem("Friendslop/Wagers/Update Wager Master List From Text File")]
        public static void ImportFromMenu()
        {
            Import(showDialog: true);
        }

        [MenuItem("Friendslop/Wagers/Select Wager Master List")]
        public static void SelectCatalog()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<WagerCatalog>(CatalogPath);
            if (catalog == null)
            {
                EditorUtility.DisplayDialog("Wagers", "There's no wager master list yet - run Update Wager Master List From Text File first.", "OK");
                return;
            }
            Selection.activeObject = catalog;
            EditorGUIUtility.PingObject(catalog);
        }

        /// <summary>Reads the text file and rewrites the catalog. Returns a summary (also logged).</summary>
        public static string Import(bool showDialog)
        {
            if (!File.Exists(TextFilePath))
            {
                string message = $"Couldn't find the wager text file at {TextFilePath}.";
                Debug.LogError("[Wagers] " + message);
                if (showDialog) EditorUtility.DisplayDialog("Wagers", message, "OK");
                return message;
            }

            var problems = new StringBuilder();
            List<WagerCatalog.Template> templates = Parse(File.ReadAllLines(TextFilePath), problems);

            EnsureFolder(Path.GetDirectoryName(CatalogPath).Replace('\\', '/'));
            var catalog = AssetDatabase.LoadAssetAtPath<WagerCatalog>(CatalogPath);
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<WagerCatalog>();
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }
            catalog.SetTemplates(templates);
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();

            var summary = new StringBuilder();
            summary.AppendLine($"Wager master list updated: {templates.Count} wager(s), {templates.Count(t => t.supported)} offered in game.");
            foreach (WagerCatalog.Template t in templates)
            {
                string span = string.IsNullOrEmpty(t.numberPlaceholder) ? "" : $" {t.minNumber}-{t.maxNumber}{(t.IsSeconds ? " s" : "")},";
                string window = t.scope == WagerScope.Window ? $" window {t.minWindowSeconds}-{t.maxWindowSeconds} s," : "";
                string missing = Loc.HasEntry(t.text) ? "" : "(no translations yet) ";
                string map = string.IsNullOrEmpty(t.mapId) ? "" : $", {t.mapId} only";
                summary.AppendLine($"- [{t.trigger}, {t.scope}{map}] {t.stat},{span}{window} {(t.supported ? "" : "(can't be offered) ")}{missing}{t.text}");
            }
            if (problems.Length > 0) summary.AppendLine().AppendLine("Problems:").Append(problems);

            string result = summary.ToString().TrimEnd();
            if (problems.Length > 0) Debug.LogWarning("[Wagers] " + result, catalog);
            else Debug.Log("[Wagers] " + result, catalog);

            if (showDialog)
            {
                // The dialog gets long - show the headline and problems, the full list is in the Console.
                string dialog = $"{templates.Count} wager(s) imported, {templates.Count(t => t.supported)} offered in game.\n\nThe full list (with what each line was read as) is in the Console.";
                if (problems.Length > 0) dialog += "\n\nProblems:\n" + problems;
                EditorUtility.DisplayDialog("Wagers", dialog, "OK");
            }
            return result;
        }

        internal static List<WagerCatalog.Template> Parse(string[] lines, StringBuilder problems)
        {
            var templates = new List<WagerCatalog.Template>();
            var oldStyle = new List<WagerCatalog.Template>(); // named placeholders, spans from RANDOM SPANS
            var spans = new Dictionary<string, (int Min, int Max)>(StringComparer.OrdinalIgnoreCase);

            WagerTrigger trigger = WagerTrigger.None;
            bool inSpans = false;
            string pendingSpanName = null;

            for (int n = 0; n < lines.Length; n++)
            {
                string line = lines[n].Trim();
                if (line.Length == 0) continue;

                if (string.Equals(line, SpansHeader, StringComparison.OrdinalIgnoreCase))
                {
                    inSpans = true;
                    continue;
                }

                if (inSpans)
                {
                    Match range = Range.Match(line);
                    if (range.Success && pendingSpanName != null)
                    {
                        int a = int.Parse(range.Groups[1].Value), b = int.Parse(range.Groups[2].Value);
                        spans[pendingSpanName] = (Mathf.Min(a, b), Mathf.Max(a, b));
                        pendingSpanName = null;
                    }
                    else if (!range.Success)
                    {
                        pendingSpanName = line.Trim('[', ']', ':', ' ');
                    }
                    else
                    {
                        problems.AppendLine($"Line {n + 1}: a range with no name above it ('{line}').");
                    }
                    continue;
                }

                if (line.EndsWith(":"))
                {
                    if (!TryParseTrigger(line, out trigger))
                    {
                        problems.AppendLine($"Line {n + 1}: didn't recognize the section '{line}' - its wagers are treated as 'no particular trigger'.");
                        trigger = WagerTrigger.None;
                    }
                    continue;
                }

                var template = new WagerCatalog.Template { trigger = trigger, scope = WagerScope.Round };
                string text = line;
                // Markers in front, in any order: !CHALLENGE! (challenge-only) and/or a map's name (map-only).
                for (Match marker = MapMarker.Match(text); marker.Success; marker = MapMarker.Match(text))
                {
                    if (text.StartsWith(ChallengeMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        template.scope = WagerScope.Challenge;
                    }
                    else
                    {
                        template.mapId = MapIdFromMarker(marker.Groups[1].Value);
                    }
                    text = text.Substring(marker.Length).Trim();
                }

                WagerStat? stat = null;
                Match tag = StatTag.Match(text);
                if (tag.Success)
                {
                    if (Enum.TryParse(tag.Groups[1].Value, true, out WagerStat tagged)) stat = tagged;
                    else problems.AppendLine($"Line {n + 1}: unknown stat {{{tag.Groups[1].Value}}} - working it out from the wording instead.");
                    text = StatTag.Replace(text, "").Replace("  ", " ").Trim();
                }

                stat ??= InferStat(text);
                if (stat == null)
                {
                    problems.AppendLine($"Line {n + 1}: couldn't tell what this wager is about - skipped. Add a stat tag like {{Jumps}}: {line}");
                    continue;
                }

                template.stat = stat.Value;
                template.supported = true;
                // "score [100-1000] points" = points gained from when it's offered; "achieve a score of [N]" = the score itself.
                template.scoreGained = template.stat == WagerStat.ScoreReached &&
                                       Regex.IsMatch(text.ToLowerInvariant(), @"\bscores?\s+\[\s*\d+\s*-\s*\d+\s*\]\s*points?\b");
                text = ReadInlineSpans(text, template, n + 1, problems, out bool hasSpans);
                template.text = text;

                if (!hasSpans)
                {
                    // Old format: a named placeholder, its span listed under RANDOM SPANS.
                    foreach (Match m in Placeholder.Matches(text))
                    {
                        string name = m.Groups[1].Value;
                        if (string.Equals(name, "PLAYER", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, WindowPlaceholder, StringComparison.OrdinalIgnoreCase)) continue;
                        template.numberPlaceholder = name;
                        break;
                    }
                    oldStyle.Add(template);
                }

                templates.Add(template);
            }

            // Old-format lines: fill in their spans now that they've all been read (they're at the bottom of the file).
            foreach (WagerCatalog.Template template in oldStyle)
            {
                if (string.IsNullOrEmpty(template.numberPlaceholder))
                {
                    problems.AppendLine($"No [1-100]-style span in: {template.text}");
                    template.supported = false;
                    continue;
                }
                if (spans.TryGetValue(template.numberPlaceholder, out var span))
                {
                    template.minNumber = span.Min;
                    template.maxNumber = span.Max;
                }
                else
                {
                    problems.AppendLine($"No span for [{template.numberPlaceholder}] - using 1-100: {template.text}");
                    template.minNumber = 1;
                    template.maxNumber = 100;
                }
            }

            return templates;
        }

        /// <summary>
        /// Takes the line's own [min-max] spans: the one right after "in the next" is the window (seconds), the
        /// other is the number. Returns the text with them swapped for placeholders.
        /// </summary>
        private static string ReadInlineSpans(string text, WagerCatalog.Template template, int lineNumber, StringBuilder problems, out bool hasSpans)
        {
            MatchCollection matches = InlineSpan.Matches(text);
            hasSpans = matches.Count > 0;
            if (!hasSpans) return text;

            var result = new StringBuilder();
            int last = 0;
            foreach (Match m in matches)
            {
                result.Append(text, last, m.Index - last);
                last = m.Index + m.Length;

                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                int min = Mathf.Min(a, b), max = Mathf.Max(a, b);
                bool isWindow = WindowLead.IsMatch(text.Substring(0, m.Index));

                if (isWindow && string.IsNullOrEmpty(template.windowPlaceholder))
                {
                    if (template.scope == WagerScope.Challenge)
                    {
                        problems.AppendLine($"Line {lineNumber}: a challenge wager can't also be 'in the next ... seconds' - it runs as a window wager.");
                    }
                    template.scope = WagerScope.Window;
                    template.windowPlaceholder = WindowPlaceholder;
                    template.minWindowSeconds = Mathf.Max(1, min);
                    template.maxWindowSeconds = Mathf.Max(1, max);
                    result.Append('[').Append(WindowPlaceholder).Append(']');
                }
                else if (!isWindow && string.IsNullOrEmpty(template.numberPlaceholder))
                {
                    template.numberPlaceholder = NumberPlaceholderFor(template.stat);
                    template.minNumber = min;
                    template.maxNumber = max;
                    result.Append('[').Append(template.numberPlaceholder).Append(']');
                }
                else
                {
                    problems.AppendLine($"Line {lineNumber}: more spans than it can use - '{m.Value}' is left as it is.");
                    result.Append(m.Value);
                }
            }
            result.Append(text, last, text.Length - last);

            if (string.IsNullOrEmpty(template.numberPlaceholder))
            {
                problems.AppendLine($"Line {lineNumber}: only a window span - there's no number to roll, so it's never offered.");
                template.supported = false;
            }
            return result.ToString();
        }

        /// <summary>"DINOSAUR ZOO" -> "DinosaurZoo" (map ids are compared ignoring case).</summary>
        private static string MapIdFromMarker(string name)
        {
            var id = new StringBuilder();
            foreach (string word in name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                id.Append(char.ToUpperInvariant(word[0]));
                if (word.Length > 1) id.Append(word.Substring(1).ToLowerInvariant());
            }
            return id.ToString();
        }

        /// <summary>Same names as the old RANDOM SPANS placeholders, so existing LocStrings rows still match.</summary>
        private static string NumberPlaceholderFor(WagerStat stat)
        {
            if (WagerCatalog.IsSecondsStat(stat)) return "SECONDS_NUMBER";
            if (WagerCatalog.IsScoreStat(stat)) return "SCORE_NUMBER";
            return "NUMBER";
        }

        private static bool TryParseTrigger(string header, out WagerTrigger trigger)
        {
            string h = header.ToLowerInvariant();
            if (h.Contains("no particular")) trigger = WagerTrigger.None;
            else if (h.Contains("all movement") || h.Contains("any movement")) trigger = WagerTrigger.AnyMovement; // 2026-11-22
            else if (h.Contains("grind")) trigger = WagerTrigger.GrindRail;
            else if (h.Contains("wall")) trigger = WagerTrigger.WallRun;
            else if (h.Contains("vertical pole")) trigger = WagerTrigger.VerticalPole;
            else if (h.Contains("horizontal pole")) trigger = WagerTrigger.HorizontalPole;
            else if (h.Contains("pole")) trigger = WagerTrigger.PoleClimb;
            else if (h.Contains("jump")) trigger = WagerTrigger.Jump;
            else if (h.Contains("walk")) trigger = WagerTrigger.Walk;
            else if (h.Contains("run")) trigger = WagerTrigger.Run;
            else
            {
                trigger = WagerTrigger.None;
                return false;
            }
            return true;
        }

        /// <summary>What the wager is about, from its wording. Order matters: the more specific phrases come first.</summary>
        internal static WagerStat? InferStat(string text)
        {
            string t = text.ToLowerInvariant();
            bool jump = t.Contains("jump");
            bool vertical = t.Contains("vertical pole");
            bool horizontal = t.Contains("horizontal pole");
            bool pole = t.Contains("pole");
            bool rotations = Regex.IsMatch(t, @"\brotations?\b|\bspins?\b|\bturns?\b");

            // 2026-11-22: distances ("units" - meters, shown as yards in English), falls and Ninja Pirate Tower things.
            bool units = Regex.IsMatch(t, @"\bunits?\b");
            if (Regex.IsMatch(t, @"\bfalls?\b|\bfalling\b"))
            {
                return t.Contains("single fall") || t.Contains("one fall") ? WagerStat.LongestFall : WagerStat.FallDistance;
            }
            if (Regex.IsMatch(t, @"\btravel(s|led|ling)?\b")) return WagerStat.TravelDistance;
            if (units && Regex.IsMatch(t, @"\bwalk(s|ing)?\b")) return WagerStat.WalkDistance;
            if (units && Regex.IsMatch(t, @"\brun(s|ning)?\b")) return WagerStat.RunDistance;
            if (t.Contains("water")) return WagerStat.WaterTouches;
            if (t.Contains("pump")) return WagerStat.PumpActivations;
            if (t.Contains("cannon"))
            {
                return Regex.IsMatch(t, @"\b(shot|hit|struck)\s+by\b") ? WagerStat.CannonHits : WagerStat.CannonShots;
            }
            if (Regex.IsMatch(t, @"\bdoors?\b")) return WagerStat.DoorToggles;

            // Riding the zoo dinosaurs: "ride on a dinosaur for [1-10] seconds" is time, "... [1-3] times" is rides.
            if (t.Contains("dinosaur")) return Regex.IsMatch(t, @"dinosaurs?\s+for\b") ? WagerStat.DinosaurRideSeconds : WagerStat.DinosaurRides;
            if (jump && t.Contains("grind")) return WagerStat.RailJumps;
            if (jump && pole) return vertical ? WagerStat.VerticalPoleJumps : horizontal ? WagerStat.HorizontalPoleJumps : WagerStat.PoleJumps;
            if (rotations && pole) return vertical ? WagerStat.VerticalPoleRotations : horizontal ? WagerStat.HorizontalPoleRotations : WagerStat.PoleRotations;
            if (t.Contains("wall jump") || (jump && t.Contains("wall"))) return WagerStat.WallJumps; // "jump from walls" too (2026-11-17)
            if (t.Contains("grind")) return WagerStat.RailSeconds;
            if (t.Contains("wall")) return WagerStat.WallSeconds;
            if (pole) return vertical ? WagerStat.VerticalPoleSeconds : horizontal ? WagerStat.HorizontalPoleSeconds : WagerStat.PoleSeconds;
            if (t.Contains("slippery") || t.Contains(" ice")) return WagerStat.IceSeconds;
            if (Regex.IsMatch(t, @"\bwalk(s|ing)?\b")) return WagerStat.WalkSeconds;
            if (t.Contains(" run") || t.Contains("running")) return WagerStat.RunSeconds;
            if (Regex.IsMatch(t, @"\bdie\b|\bdies\b|\bdeath")) return WagerStat.Deaths;
            if (t.Contains("end with a score") || t.Contains("finish with a score")) return WagerStat.FinalScore;
            if (t.Contains("score")) return WagerStat.ScoreReached;
            if (t.Contains("pickup")) return WagerStat.Pickups;
            if (Regex.IsMatch(t, @"\bitems?\b")) return WagerStat.Items;
            if (jump) return WagerStat.Jumps;
            return null;
        }

        internal static bool IsTextFile(string path) =>
            string.Equals(path, TextFilePath, StringComparison.OrdinalIgnoreCase);

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }

    /// <summary>Re-imports the wager master list whenever the wager text file is saved.</summary>
    internal class WagerTextFileWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Any(WagerCatalogImporter.IsTextFile) || moved.Any(WagerCatalogImporter.IsTextFile))
            {
                EditorApplication.delayCall += () => WagerCatalogImporter.Import(showDialog: false);
            }
        }
    }
}
