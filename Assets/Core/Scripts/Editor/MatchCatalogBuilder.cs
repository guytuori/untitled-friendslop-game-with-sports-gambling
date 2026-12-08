using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Keeps the two lists MatchLayout builds matches from in step with the project, so adding a map or a
    /// challenge is just making its prefab:
    ///   - <see cref="MapCatalog"/> (Resources/MapCatalog): every prefab in <see cref="MapsFolder"/>, by file
    ///     name (the id the Host Game screen's map entries use), with a count of its 16x16 and 32x32 holes.
    ///   - <see cref="ChallengeCatalog"/> (Resources/ChallengeCatalog): every prefab in
    ///     <see cref="ChallengesFolder"/> that has a challenge16/challenge32 corner marker (its start/finish
    ///     glbs carry one); the marker's name gives its size. Prefabs without one are skipped with a warning.
    ///     Prefabs WITHOUT an underscore in their name (Challenge16, Challenge32) are not challenges: they're
    ///     the plain pieces Practice Map fills the holes with, so they're kept out of the random rotation and
    ///     stored as the catalog's practice pieces instead.
    ///     Challenge16StartFlag / Challenge16EndFlag / Challenge32StartFlag / Challenge32EndFlag aren't
    ///     challenges either: they're the see-through checkered flags ChallengeCourse shows over each challenge's
    ///     start and finish rows, stored in the catalog with the material they're drawn with
    ///     (<see cref="FlagMaterialPath"/>, made once - 33% opaque - then left alone so it can be tuned).
    /// Each map's sky also goes in the MapCatalog: a Skybox material or image named after the map plus
    /// "_skybox", anywhere under Assets (dinosaur_zoo_skybox.png for DinosaurZoo - case, underscores and
    /// spaces don't matter). For an image, a Skybox/Panoramic material of the same name is made next to it
    /// the first time (180 degrees, mirrored on the back, so there's no seam and the image isn't stretched
    /// all the way round) and the image is set to import at full size without mipmaps. After that the
    /// material is left alone, so tweak it (Rotation, Exposure, Image Type) as you like. Maps with no sky
    /// keep the Core scene's default.
    /// Rebuilt automatically when anything in those folders (or a glb in Assets/Maps, since the markers live
    /// there) is imported, moved or deleted, and once when the editor loads if a list doesn't exist yet.
    ///
    /// Menus (Friendslop > Maps):
    ///   - Rebuild Map And Challenge Lists - forces a rebuild and shows a summary.
    ///   - Preview Random Challenges In Selected Map - select a map in an open scene; fills its holes with a
    ///     random layout exactly the way a match does, so you can check the fit. The preview is never saved.
    ///   - Clear Challenge Preview.
    /// </summary>
    [InitializeOnLoad]
    public static class MatchCatalogBuilder
    {
        public const string MapsFolder = "Assets/Core/Prefabs/Maps";
        public const string ChallengesFolder = "Assets/Core/Prefabs/Challenges";
        private const string GlbFolder = "Assets/Maps";
        private const string ResourcesFolder = "Assets/Core/Resources";
        private const string MapCatalogPath = ResourcesFolder + "/" + MapCatalog.ResourcePath + ".asset";
        private const string ChallengeCatalogPath = ResourcesFolder + "/" + ChallengeCatalog.ResourcePath + ".asset";
        private const string PreviewRootName = "Challenge Preview (not saved)";
        public const string FlagMaterialPath = ChallengesFolder + "/ChallengeFlag.mat";
        private static readonly System.Text.RegularExpressions.Regex FlagPrefabName =
            new System.Text.RegularExpressions.Regex(@"^Challenge(16|32)(Start|End)Flag$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static bool s_Building;
        private static bool s_Scheduled;

        static MatchCatalogBuilder()
        {
            EditorApplication.delayCall += () =>
            {
                var challenges = AssetDatabase.LoadAssetAtPath<ChallengeCatalog>(ChallengeCatalogPath);
                if (AssetDatabase.LoadAssetAtPath<MapCatalog>(MapCatalogPath) == null || challenges == null ||
                    challenges.Challenges.Any(c => c != null && c.thumbnail == null) || // e.g. thumbnails are new
                    challenges.FlagMaterial == null || // the start/end flags are new
                    StartFlagsOutOfDate(challenges)) // the banner start flags (2026-12-07) are new
                {
                    Rebuild();
                }
            };
        }

        [MenuItem("Friendslop/Maps/Rebuild Map And Challenge Lists")]
        public static void RebuildFromMenu()
        {
            EditorUtility.DisplayDialog("Maps & Challenges", Rebuild(), "OK");
        }

        internal static void ScheduleRebuild()
        {
            if (s_Building || s_Scheduled) return;
            s_Scheduled = true;
            EditorApplication.delayCall += () =>
            {
                s_Scheduled = false;
                Rebuild();
            };
        }

        internal static bool IsWatchedPath(string path) =>
            path.StartsWith(MapsFolder + "/", StringComparison.Ordinal) ||
            path.StartsWith(ChallengesFolder + "/", StringComparison.Ordinal) ||
            (path.StartsWith(GlbFolder + "/", StringComparison.Ordinal) && path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) ||
            (path.StartsWith("Assets/", StringComparison.Ordinal) && IsSkyboxFileName(path));

        private static readonly string[] SkyboxExtensions = { ".mat", ".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".hdr" };

        private static bool IsSkyboxFileName(string path) =>
            SkyboxKey(Path.GetFileNameWithoutExtension(path)).EndsWith("skybox", StringComparison.Ordinal) &&
            SkyboxExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>A name with case, underscores, spaces etc. ignored: "dinosaur_zoo_skybox" and "DinosaurZooSkybox" match.</summary>
        private static string SkyboxKey(string name) =>
            new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        /// <summary>Rebuilds both lists. Returns a summary (also logged).</summary>
        public static string Rebuild()
        {
            if (s_Building) return "Already rebuilding.";
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Not rebuilt in play mode.";

            s_Building = true;
            var log = new StringBuilder();
            try
            {
                EnsureFolder(ResourcesFolder);

                List<MapCatalog.Entry> maps = BuildMapEntries(log);
                var mapCatalog = LoadOrCreate<MapCatalog>(MapCatalogPath);
                mapCatalog.SetMaps(maps);
                EditorUtility.SetDirty(mapCatalog);

                List<ChallengeCatalog.Entry> challenges = BuildChallengeEntries(log, out GameObject practice16, out GameObject practice32);
                var challengeCatalog = LoadOrCreate<ChallengeCatalog>(ChallengeCatalogPath);
                challengeCatalog.SetChallenges(challenges);
                challengeCatalog.SetPracticePieces(practice16, practice32);
                log.AppendLine($"Practice Map pieces: 16x16 = {(practice16 != null ? practice16.name : "none")}, 32x32 = {(practice32 != null ? practice32.name : "none")}.");
                FindFlags(out GameObject start16, out GameObject end16, out GameObject start32, out GameObject end32);
                challengeCatalog.SetFlags(start16, end16, start32, end32, EnsureFlagMaterial(log));
                log.AppendLine($"Challenge flags: 16x16 = {(start16 != null ? start16.name : "no start")} / {(end16 != null ? end16.name : "no end")}, 32x32 = {(start32 != null ? start32.name : "no start")} / {(end32 != null ? end32.name : "no end")}.");
                EditorUtility.SetDirty(challengeCatalog);

                AssetDatabase.SaveAssets();

                string mapList = maps.Count > 0
                    ? string.Join(", ", maps.Select(m => $"{m.id} ({m.sockets16}x16 holes, {m.sockets32}x32 holes)"))
                    : "none";
                int c16 = challenges.Count(c => c.size == 16);
                int c32 = challenges.Count(c => c.size == 32);
                string summary = $"Maps: {mapList}.\nChallenges: {c16} that fit 16x16 holes, {c32} that fit 32x32 holes.\n{log}".TrimEnd();
                Debug.Log("[Maps] " + summary);
                return summary;
            }
            finally
            {
                s_Building = false;
            }
        }

        private static List<MapCatalog.Entry> BuildMapEntries(StringBuilder log)
        {
            var entries = new List<MapCatalog.Entry>();
            foreach (string path in FindPrefabs(MapsFolder))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;

                // Sanity check: every hole is marked by four corner entities, so each size's count should be a multiple of 4.
                // (Corner markers count too - each hole is three plain markers plus one challengeNNcorner.)
                int markers16 = 0, markers32 = 0, corners16 = 0, corners32 = 0;
                foreach (Transform t in prefab.GetComponentsInChildren<Transform>(true))
                {
                    if (t == prefab.transform || !ChallengeSockets.TryParseMarker(t.name, out int markerSize, out bool isCorner)) continue;
                    if (markerSize == 16) { markers16++; if (isCorner) corners16++; }
                    else { markers32++; if (isCorner) corners32++; }
                }
                foreach ((int size, int count, int corners) in new[] { (16, markers16, corners16), (32, markers32, corners32) })
                {
                    if (count % 4 != 0)
                    {
                        string message = $"Map {prefab.name} has {count} challenge{size} / challenge{size}corner entities, which isn't a multiple of 4 (each hole needs one in every corner). Check for a missing or extra marker.";
                        Debug.LogWarning("[Maps] " + message, prefab);
                        log.AppendLine(message);
                    }
                    if (count > 0 && corners * 4 != count)
                    {
                        string message = $"Map {prefab.name} has {corners} challenge{size}corner entities for {count} challenge{size} markers - each hole should have exactly one corner marker ({count / 4} expected).";
                        Debug.LogWarning("[Maps] " + message, prefab);
                        log.AppendLine(message);
                    }
                }

                List<ChallengeSockets.Socket> sockets = ChallengeSockets.FindSockets(prefab.transform);
                entries.Add(new MapCatalog.Entry
                {
                    id = prefab.name,
                    prefab = prefab,
                    sockets16 = sockets.Count(s => s.Size == 16),
                    sockets32 = sockets.Count(s => s.Size == 32),
                    skybox = FindSkybox(prefab.name, log)
                });
            }
            return entries;
        }

        private static List<ChallengeCatalog.Entry> BuildChallengeEntries(StringBuilder log, out GameObject practice16, out GameObject practice32)
        {
            practice16 = null;
            practice32 = null;
            var entries = new List<ChallengeCatalog.Entry>();
            foreach (string path in FindPrefabs(ChallengesFolder))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                if (FlagPrefabName.IsMatch(prefab.name)) continue; // a start/end flag (see FindFlags), not a challenge

                if (ChallengeSockets.FindMarker(prefab.transform, out int size) == null)
                {
                    string message = $"Skipped challenge {prefab.name}: no challenge16/challenge32 corner marker (its start/finish glbs should have one).";
                    Debug.LogWarning("[Maps] " + message, prefab);
                    log.AppendLine(message);
                    continue;
                }

                if (!prefab.name.Contains("_"))
                {
                    // Challenge16 / Challenge32: Practice Map's hole fillers, never part of the random rotation.
                    if (size == 16 && practice16 == null) practice16 = prefab;
                    else if (size == 32 && practice32 == null) practice32 = prefab;
                    continue;
                }

                entries.Add(new ChallengeCatalog.Entry
                {
                    id = prefab.name,
                    size = size,
                    prefab = prefab,
                    thumbnail = ChallengeThumbnails.Ensure(prefab.name, prefab), // for the Practice Challenges list
                });
            }
            return entries;
        }

        /// <summary>
        /// The start flags since 2026-12-07: challenge_16_start_flag.glb / challenge_32_start_flag.glb (a checkered banner on
        /// two poles, with room under it for ChallengeCourse's reward label), used straight from Assets/Maps. Without them,
        /// the Challenge16StartFlag / Challenge32StartFlag prefabs (the full checkered wall) are used as before.
        /// </summary>
        private const string StartFlag16Path = GlbFolder + "/challenge_16_start_flag.glb";
        private const string StartFlag32Path = GlbFolder + "/challenge_32_start_flag.glb";

        /// <summary>The catalog's start flags aren't the banner glbs although those exist.</summary>
        private static bool StartFlagsOutOfDate(ChallengeCatalog catalog)
        {
            foreach (int size in new[] { 16, 32 })
            {
                var banner = AssetDatabase.LoadAssetAtPath<GameObject>(size == 16 ? StartFlag16Path : StartFlag32Path);
                if (banner == null) continue;
                catalog.GetFlags(size, out GameObject start, out _);
                if (start != banner) return true;
            }
            return false;
        }

        /// <summary>The start flags (the banner glbs, else Challenge16StartFlag / Challenge32StartFlag) and the Challenge16EndFlag / Challenge32EndFlag prefabs (null if missing).</summary>
        private static void FindFlags(out GameObject start16, out GameObject end16, out GameObject start32, out GameObject end32)
        {
            start16 = AssetDatabase.LoadAssetAtPath<GameObject>(StartFlag16Path);
            start32 = AssetDatabase.LoadAssetAtPath<GameObject>(StartFlag32Path);
            end16 = end32 = null;
            foreach (string path in FindPrefabs(ChallengesFolder))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                System.Text.RegularExpressions.Match match = FlagPrefabName.Match(prefab.name);
                if (!match.Success) continue;
                bool big = match.Groups[1].Value == "32";
                bool start = string.Equals(match.Groups[2].Value, "Start", StringComparison.OrdinalIgnoreCase);
                if (big) { if (start) start32 ??= prefab; else end32 ??= prefab; }
                else { if (start) start16 ??= prefab; else end16 ??= prefab; }
            }
        }

        /// <summary>
        /// The flags' see-through material: URP Unlit, transparent, white at 33% opacity, back faces hidden.
        /// Made the first time only - after that it's left alone, so its Base Color
        /// alpha (the flags' opacity) can be tuned in the inspector. ChallengeCourse copies it per flag texture.
        /// </summary>
        private static Material EnsureFlagMaterial(StringBuilder log)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(FlagMaterialPath);
            if (existing != null) return existing;

            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
            {
                string message = "Couldn't make the challenge flag material: the Universal Render Pipeline/Unlit shader wasn't found. The flags will be drawn with their own (solid) materials.";
                Debug.LogWarning("[Maps] " + message);
                log.AppendLine(message);
                return null;
            }

            var material = new Material(shader) { name = Path.GetFileNameWithoutExtension(FlagMaterialPath) };
            material.SetFloat("_Surface", 1f); // Transparent
            material.SetFloat("_Blend", 0f);   // Alpha
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
            material.SetFloat("_AlphaClip", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHATEST_ON");
            material.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0.33f));
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            AssetDatabase.CreateAsset(material, FlagMaterialPath);

            string done = $"Made the challenge flag material {FlagMaterialPath} (33% opaque - change its Base Color alpha to tune).";
            Debug.Log("[Maps] " + done, material);
            log.AppendLine(done);
            return material;
        }

        /// <summary>Prefab paths directly in or under <paramref name="folder"/>, sorted by file name (a fixed order every client shares).</summary>
        private static IEnumerable<string> FindPrefabs(string folder)
        {
            if (!AssetDatabase.IsValidFolder(folder)) return Enumerable.Empty<string>();
            return AssetDatabase.FindAssets("t:Prefab", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct()
                .OrderBy(Path.GetFileNameWithoutExtension, StringComparer.Ordinal);
        }

        /// <summary>
        /// The map's sky: a material named &lt;map&gt;_skybox, or one made from an image of that name. Null if
        /// there's neither (the map keeps the Core scene's default sky).
        /// </summary>
        private static Material FindSkybox(string mapId, StringBuilder log)
        {
            string key = SkyboxKey(mapId) + "skybox";

            foreach (string path in FindSkyboxAssets("t:Material"))
            {
                if (SkyboxKey(Path.GetFileNameWithoutExtension(path)) != key) continue;
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material != null) return material;
            }

            foreach (string path in FindSkyboxAssets("t:Texture2D"))
            {
                if (SkyboxKey(Path.GetFileNameWithoutExtension(path)) != key) continue;
                Material made = CreateSkyboxMaterial(path, log);
                if (made != null) return made;
            }

            return null;
        }

        private static IEnumerable<string> FindSkyboxAssets(string typeFilter) =>
            AssetDatabase.FindAssets("skybox " + typeFilter, new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.StartsWith("Assets/", StringComparison.Ordinal))
                .Distinct()
                .OrderBy(p => p, StringComparer.Ordinal);

        /// <summary>Makes a Skybox/Panoramic material next to the image (same name, .mat) and sets the image up for it.</summary>
        private static Material CreateSkyboxMaterial(string texturePath, StringBuilder log)
        {
            Shader shader = Shader.Find("Skybox/Panoramic");
            if (shader == null)
            {
                string message = $"Couldn't make a sky from {texturePath}: the Skybox/Panoramic shader wasn't found.";
                Debug.LogWarning("[Maps] " + message);
                log.AppendLine(message);
                return null;
            }

            // Full size (no shrinking to a power of two or 2048), no mipmaps (they leave a thin line in the sky),
            // and clamped at the sides (the image is mirrored there, not wrapped).
            if (AssetImporter.GetAtPath(texturePath) is TextureImporter importer)
            {
                bool changed = false;
                if (importer.mipmapEnabled) { importer.mipmapEnabled = false; changed = true; }
                if (importer.npotScale != TextureImporterNPOTScale.None) { importer.npotScale = TextureImporterNPOTScale.None; changed = true; }
                if (importer.maxTextureSize < 4096) { importer.maxTextureSize = 4096; changed = true; }
                if (importer.wrapMode != TextureWrapMode.Clamp) { importer.wrapMode = TextureWrapMode.Clamp; changed = true; }
                if (changed) importer.SaveAndReimport();
            }

            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            if (texture == null) return null;

            string materialPath = Path.ChangeExtension(texturePath, ".mat").Replace('\\', '/');
            var material = new Material(shader) { name = Path.GetFileNameWithoutExtension(materialPath) };
            material.SetTexture("_MainTex", texture);
            material.SetFloat("_Mapping", 1f); // Latitude Longitude Layout
            material.DisableKeyword("_MAPPING_6_FRAMES_LAYOUT");
            material.SetFloat("_ImageType", 1f); // 180 degrees...
            material.SetFloat("_MirrorOnBack", 1f); // ...mirrored behind, so there's no seam
            material.EnableKeyword("_MIRRORONBACK_ON");
            material.SetFloat("_Exposure", 1f);
            AssetDatabase.CreateAsset(material, materialPath);

            string done = $"Made sky material {materialPath} from {Path.GetFileName(texturePath)}.";
            Debug.Log("[Maps] " + done, material);
            log.AppendLine(done);
            return material;
        }

        private static T LoadOrCreate<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null) return asset;
            asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            return asset;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        // =====================================================================================
        // Preview
        // =====================================================================================

        [MenuItem("Friendslop/Maps/Preview Random Challenges In Selected Map")]
        private static void PreviewRandomChallenges()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected == null || EditorUtility.IsPersistent(selected))
            {
                EditorUtility.DisplayDialog("Challenge Preview", "Select a map in an open scene (e.g. LastStop in Scenes/Maps/LastStop) first.", "OK");
                return;
            }

            Transform mapRoot = selected.transform.root;
            List<ChallengeSockets.Socket> sockets = ChallengeSockets.FindSockets(mapRoot);
            if (sockets.Count == 0)
            {
                EditorUtility.DisplayDialog("Challenge Preview", $"'{mapRoot.name}' has no challenge16/challenge32 entities.", "OK");
                return;
            }

            Rebuild();
            ChallengeCatalog catalog = AssetDatabase.LoadAssetAtPath<ChallengeCatalog>(ChallengeCatalogPath);

            ClearPreview();
            var previewRoot = new GameObject(PreviewRootName) { hideFlags = HideFlags.DontSave };
            SceneManagerMove(previewRoot, mapRoot.gameObject);

            int[] picks = MatchLayout.PickChallenges(sockets, catalog, new System.Random());
            int placed = 0;
            for (int i = 0; i < sockets.Count; i++)
            {
                ChallengeCatalog.Entry entry = catalog != null ? catalog.Get(picks[i]) : null;
                if (entry == null) continue;

                GameObject instance = ChallengeSockets.Place(entry.prefab, sockets[i], previewRoot.transform, $"{i:D3}_{entry.id}");
                if (instance == null) continue;
                foreach (Transform t in instance.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.DontSave;
                placed++;
            }

            Selection.activeGameObject = previewRoot;
            Debug.Log($"[Maps] Previewing {placed} challenge(s) in {sockets.Count} hole(s) of '{mapRoot.name}'. Not saved with the scene - use Friendslop > Maps > Clear Challenge Preview to remove it.");
        }

        [MenuItem("Friendslop/Maps/Clear Challenge Preview")]
        private static void ClearPreview()
        {
            for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    if (root.name == PreviewRootName) Object.DestroyImmediate(root);
                }
            }
        }

        private static void SceneManagerMove(GameObject go, GameObject sameSceneAs)
        {
            if (go.scene != sameSceneAs.scene) EditorSceneManager.MoveGameObjectToScene(go, sameSceneAs.scene);
        }
    }

    /// <summary>Triggers a rebuild when a map/challenge prefab or a map glb is imported, moved or deleted.</summary>
    internal class MatchCatalogWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Concat(deleted).Concat(moved).Concat(movedFrom).Any(MatchCatalogBuilder.IsWatchedPath))
            {
                MatchCatalogBuilder.ScheduleRebuild();
            }
        }
    }
}
