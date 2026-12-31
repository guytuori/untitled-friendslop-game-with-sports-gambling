using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Keeps the list of staff ghosts (Resources/StaffGhostCatalog, 2026-12-31) in step with the .replayghost files in
    /// Assets, so adding a staff ghost is just copying the file in. The files can be in any folder.
    /// Runs by itself when a .replayghost file is imported, moved or deleted, and before a build.
    ///
    /// Menus (Friendslop > Challenges):
    ///   - Rebuild Staff Ghost List - forces it, and shows which challenges have no staff ghost yet.
    ///   - Unlock Staff Ghosts (Testing) - "Show Staff Ghost" is there without a best time on every challenge. Only in
    ///     this editor on this computer; a build never has it.
    /// </summary>
    [InitializeOnLoad]
    public static class StaffGhostListBuilder
    {
        private const string CatalogPath = "Assets/Core/Resources/" + StaffGhostCatalog.ResourcePath + ".asset";
        private const string UnlockMenu = "Friendslop/Challenges/Unlock Staff Ghosts (Testing)";

        private static bool s_Scheduled;
        private static bool s_WaitingForEditMode;

        static StaffGhostListBuilder()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.EnteredEditMode || !s_WaitingForEditMode) return;
                s_WaitingForEditMode = false;
                Schedule();
            };
            EditorApplication.delayCall += () =>
            {
                if (AssetDatabase.LoadAssetAtPath<StaffGhostCatalog>(CatalogPath) == null) Schedule();
            };
        }

        [MenuItem("Friendslop/Challenges/Rebuild Staff Ghost List")]
        private static void RebuildFromMenu()
        {
            EditorUtility.DisplayDialog("Staff Ghosts", EditorApplication.isPlayingOrWillChangePlaymode ? "Stop Play mode first." : Rebuild(), "OK");
        }

        [MenuItem(UnlockMenu)]
        private static void ToggleUnlock()
        {
            EditorPrefs.SetBool(ReplayGhosts.UnlockForTestingKey, !EditorPrefs.GetBool(ReplayGhosts.UnlockForTestingKey, false));
        }

        [MenuItem(UnlockMenu, true)]
        private static bool ToggleUnlockValidate()
        {
            Menu.SetChecked(UnlockMenu, EditorPrefs.GetBool(ReplayGhosts.UnlockForTestingKey, false));
            return true;
        }

        internal static bool IsGhostFile(string path) =>
            path.StartsWith("Assets/", StringComparison.Ordinal) && path.EndsWith(ReplayGhosts.Extension, StringComparison.OrdinalIgnoreCase);

        /// <summary>Rebuilds once the current import is finished (after Play mode, if it's on).</summary>
        internal static void Schedule()
        {
            if (s_Scheduled) return;
            s_Scheduled = true;
            EditorApplication.delayCall += () =>
            {
                s_Scheduled = false;
                if (EditorApplication.isPlayingOrWillChangePlaymode) s_WaitingForEditMode = true;
                else Rebuild();
            };
        }

        /// <summary>Rebuilds the list. Returns a summary (also logged if anything changed).</summary>
        internal static string Rebuild()
        {
            var problems = new StringBuilder();
            var best = new SortedDictionary<string, (TextAsset file, float time, string path)>(StringComparer.OrdinalIgnoreCase);
            ChallengeCatalog challenges = ChallengeCatalog.Load();

            foreach (string path in AssetDatabase.GetAllAssetPaths().Where(IsGhostFile).OrderBy(p => p, StringComparer.Ordinal))
            {
                var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                if (asset == null)
                {
                    // Imported before ReplayGhostImporter existed.
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                }
                if (asset == null)
                {
                    Warn(problems, $"{path} wasn't imported as text. Right-click it > Reimport.");
                    continue;
                }

                ReplayGhostFile ghost = ReplayGhostFile.Parse(asset.text, out string problem);
                if (ghost == null)
                {
                    Warn(problems, $"{path} isn't a usable ghost ({problem}).");
                    continue;
                }
                if (string.IsNullOrEmpty(ghost.ChallengeId))
                {
                    Warn(problems, $"{path} doesn't say which challenge it's for.");
                    continue;
                }
                if (challenges != null && challenges.IndexOf(ghost.ChallengeId) < 0)
                {
                    Warn(problems, $"{path} is for {ghost.ChallengeId}, which isn't a challenge.");
                    continue;
                }
                if (best.TryGetValue(ghost.ChallengeId, out var other))
                {
                    bool faster = ghost.TimeSeconds < other.time;
                    Warn(problems, $"{ghost.ChallengeId} has two staff ghosts; the faster one is used ({(faster ? path : other.path)}, not {(faster ? other.path : path)}).");
                    if (!faster) continue;
                }
                best[ghost.ChallengeId] = (asset, ghost.TimeSeconds, path);
            }

            List<StaffGhostCatalog.Entry> entries = best.Select(b => new StaffGhostCatalog.Entry { challengeId = b.Key, file = b.Value.file }).ToList();
            var catalog = AssetDatabase.LoadAssetAtPath<StaffGhostCatalog>(CatalogPath);
            bool changed = catalog == null || catalog.Ghosts.Count != entries.Count ||
                           entries.Where((e, i) => catalog.Ghosts[i].challengeId != e.challengeId || catalog.Ghosts[i].file != e.file).Any();
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<StaffGhostCatalog>();
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }
            catalog.SetGhosts(entries); // also when nothing changed: a replaced file has a new time
            if (changed)
            {
                EditorUtility.SetDirty(catalog);
                AssetDatabase.SaveAssetIfDirty(catalog);
            }

            string summary = $"{entries.Count} staff ghosts.";
            if (challenges != null)
            {
                List<string> missing = challenges.Challenges.Where(c => c != null && c.prefab != null && !best.ContainsKey(c.id))
                    .Select(c => $"{c.size}.{challenges.NumberOf(c):00}").ToList();
                summary += missing.Count == 0 ? " Every challenge has one." : $"\n\nNone yet for {missing.Count}: {string.Join(", ", missing)}";
            }
            if (changed) Debug.Log("[Staff Ghosts] " + summary, catalog);
            return problems.Length > 0 ? summary + "\n\n" + problems.ToString().TrimEnd() : summary;
        }

        private static void Warn(StringBuilder problems, string message)
        {
            Debug.LogWarning("[Staff Ghosts] " + message);
            problems.AppendLine(message);
        }
    }

    /// <summary>Notices .replayghost files coming and going.</summary>
    internal class StaffGhostWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Concat(deleted).Concat(moved).Concat(movedFrom).Any(StaffGhostListBuilder.IsGhostFile)) StaffGhostListBuilder.Schedule();
        }
    }

    /// <summary>A build always gets the current list.</summary>
    internal class StaffGhostBuildStep : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report) => StaffGhostListBuilder.Rebuild();
    }
}
