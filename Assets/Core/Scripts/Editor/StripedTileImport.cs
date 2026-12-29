using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Keeps the tile textures' wrap modes in step with Total Editor's list of tiles whose opposite edges don't match
    /// (TotalEditor3/assets/striped_tiles.txt, 2026-12-28), so the list is the only thing to keep up to date by hand.
    /// Without the right wrap mode, such a tile shows a thin stray line along its far edge.
    ///
    ///   - A listed texture is clamped across the edges that don't match (left-right = U, top-bottom = V) and repeats
    ///     the other way. Textures that aren't on the list are never changed.
    ///   - Runs by itself whenever a tile texture or a map (.glb) is imported, and via
    ///     Friendslop > Maps > Update Tile Texture Edges - use that after editing the list.
    ///   - Also warns about maps exported before a texture was listed: their faces are still joined across the edge that's
    ///     now clamped, so the texture smears until the map is exported again.
    ///
    /// The list is looked for in the TotalEditor3 folder next to this project's folder; if it isn't there, the menu item
    /// asks for it and remembers. The wrap modes are saved in each texture's .meta, so someone without Total Editor gets
    /// them from git and this does nothing on their computer.
    /// </summary>
    public static class StripedTileImport
    {
        private const string MapsFolder = "Assets/Maps";
        private const string TilesFolder = MapsFolder + "/assets/textures/tiles";
        private const string ListPathKey = "Friendslop.StripedTilesList";
        private const string DialogTitle = "Tile Texture Edges";
        private const int GltfRepeat = 10497;

        private static readonly HashSet<string> s_ImportedMaps = new HashSet<string>();
        private static bool s_Scheduled;

        /// <summary>The edges of a tile that don't match.</summary>
        public struct Edges
        {
            public bool LeftRight, TopBottom;
        }

        [MenuItem("Friendslop/Maps/Update Tile Texture Edges")]
        private static void UpdateFromMenu()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog(DialogTitle, "Stop Play mode first.", "OK");
                return;
            }

            string listPath = FindList();
            if (listPath == null)
            {
                listPath = EditorUtility.OpenFilePanel("Where is Total Editor's striped_tiles.txt?", "", "txt");
                if (string.IsNullOrEmpty(listPath)) return;
                EditorPrefs.SetString(ListPathKey, listPath);
            }

            List<string> maps = AssetDatabase.IsValidFolder(MapsFolder)
                ? Directory.GetFiles(MapsFolder, "*.glb", SearchOption.AllDirectories).Select(p => p.Replace('\\', '/')).ToList()
                : new List<string>();
            EditorUtility.DisplayDialog(DialogTitle, Run(listPath, maps, true), "OK");
        }

        internal static bool IsTileTexture(string path) =>
            path.StartsWith(TilesFolder + "/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

        internal static bool IsMap(string path) =>
            path.StartsWith(MapsFolder + "/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase);

        /// <summary>Runs once the current import is finished.</summary>
        internal static void Schedule(IEnumerable<string> importedMaps)
        {
            s_ImportedMaps.UnionWith(importedMaps);
            if (s_Scheduled) return;
            s_Scheduled = true;
            EditorApplication.delayCall += () =>
            {
                s_Scheduled = false;
                List<string> maps = s_ImportedMaps.ToList();
                s_ImportedMaps.Clear();
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                string listPath = FindList();
                if (listPath != null) Run(listPath, maps, false);
            };
        }

        private static string FindList()
        {
            string beside = Path.GetFullPath(Path.Combine(Application.dataPath, "../../TotalEditor3/assets/striped_tiles.txt"));
            if (File.Exists(beside)) return beside;
            string saved = EditorPrefs.GetString(ListPathKey, "");
            return !string.IsNullOrEmpty(saved) && File.Exists(saved) ? saved : null;
        }

        /// <summary>
        /// Sets the wrap modes and checks the given maps. Returns a summary, which is also logged - when run by itself
        /// (not from the menu), only if there's something to say.
        /// </summary>
        private static string Run(string listPath, List<string> maps, bool fromMenu)
        {
            var problems = new List<string>();
            Dictionary<string, Edges> list;
            try
            {
                list = ParseList(File.ReadAllLines(listPath), problems);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                string failed = $"Couldn't read {listPath}: {e.Message}";
                Debug.LogWarning("[Tile Edges] " + failed);
                return failed;
            }

            var changed = new List<string>();
            var missing = new HashSet<string>(list.Keys, StringComparer.OrdinalIgnoreCase);
            if (AssetDatabase.IsValidFolder(TilesFolder))
            {
                AssetDatabase.StartAssetEditing(); // reimport them together at the end
                try
                {
                    foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { TilesFolder }))
                    {
                        string path = AssetDatabase.GUIDToAssetPath(guid);
                        string name = Path.GetFileName(path);
                        if (!list.TryGetValue(name, out Edges edges)) continue;
                        missing.Remove(name);
                        if (!(AssetImporter.GetAtPath(path) is TextureImporter importer)) continue;

                        TextureWrapMode u = edges.LeftRight ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                        TextureWrapMode v = edges.TopBottom ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                        if (importer.wrapModeU == u && importer.wrapModeV == v) continue;
                        importer.wrapModeU = u;
                        importer.wrapModeV = v;
                        importer.SaveAndReimport();
                        changed.Add(name);
                    }
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                }
            }

            List<string> outdated = maps.Select(m => DescribeOutdatedMap(m, list)).Where(d => d != null).ToList();

            var summary = new StringBuilder();
            summary.Append(changed.Count > 0
                ? $"Updated {changed.Count} texture(s): {string.Join(", ", changed)}."
                : $"All {list.Count - missing.Count} listed texture(s) in the project were already right.");
            if (fromMenu && missing.Count > 0) summary.Append($"\n\nListed, but not in {TilesFolder} yet: {string.Join(", ", missing)}.");
            if (outdated.Count > 0) summary.Append("\n\nExport these maps from Total Editor again - they were exported before these textures were on the list, so the textures will look wrong on them:\n" + string.Join("\n", outdated));
            if (problems.Count > 0) summary.Append("\n\nIn striped_tiles.txt:\n" + string.Join("\n", problems));

            string text = summary.ToString();
            if (outdated.Count > 0 || problems.Count > 0) Debug.LogWarning("[Tile Edges] " + text);
            else if (fromMenu || changed.Count > 0) Debug.Log("[Tile Edges] " + text);
            return text;
        }

        /// <summary>
        /// Reads the list the way Total Editor does (StripedEdgesFor in tile.cpp): a file name, then "left-right" and/or
        /// "top-bottom"; # starts a comment; case doesn't matter. Lines Total Editor would quietly skip are reported.
        /// </summary>
        public static Dictionary<string, Edges> ParseList(IEnumerable<string> lines, List<string> problems)
        {
            var list = new Dictionary<string, Edges>(StringComparer.OrdinalIgnoreCase);
            int number = 0;
            foreach (string line in lines)
            {
                number++;
                string[] words = line.Split('#')[0].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0) continue;

                list.TryGetValue(words[0], out Edges edges);
                foreach (string word in words.Skip(1))
                {
                    if (word.Equals("left-right", StringComparison.OrdinalIgnoreCase)) edges.LeftRight = true;
                    else if (word.Equals("top-bottom", StringComparison.OrdinalIgnoreCase)) edges.TopBottom = true;
                    else problems.Add($"Line {number}: \"{word}\" isn't left-right or top-bottom.");
                }

                if (!edges.LeftRight && !edges.TopBottom)
                {
                    problems.Add($"Line {number}: {words[0]} needs left-right and/or top-bottom after its name.");
                    continue;
                }
                list[words[0]] = edges;
            }
            return list;
        }

        #region Maps

        // The parts of a .glb's description that say how it wraps each texture.
        [Serializable] private class Gltf { public GltfImage[] images; public GltfTexture[] textures; public GltfSampler[] samplers; }
        [Serializable] private class GltfImage { public string uri; }
        [Serializable] private class GltfTexture { public int source; public int sampler; }
        [Serializable] private class GltfSampler { public int wrapS = GltfRepeat; public int wrapT = GltfRepeat; }

        /// <summary>"map: textures" if the map repeats a listed texture across an edge that doesn't match, otherwise null.</summary>
        private static string DescribeOutdatedMap(string path, Dictionary<string, Edges> list)
        {
            Gltf gltf = ReadGltf(path);
            if (gltf?.textures == null || gltf.images == null || gltf.samplers == null) return null;

            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GltfTexture texture in gltf.textures)
            {
                if (texture.source < 0 || texture.source >= gltf.images.Length || texture.sampler < 0 || texture.sampler >= gltf.samplers.Length) continue;
                string uri = gltf.images[texture.source].uri;
                if (string.IsNullOrEmpty(uri) || uri.StartsWith("data:", StringComparison.Ordinal)) continue;
                string name = Path.GetFileName(Uri.UnescapeDataString(uri));
                if (!list.TryGetValue(name, out Edges edges)) continue;

                GltfSampler sampler = gltf.samplers[texture.sampler];
                if ((edges.LeftRight && sampler.wrapS == GltfRepeat) || (edges.TopBottom && sampler.wrapT == GltfRepeat)) names.Add(name);
            }
            return names.Count > 0 ? $"{Path.GetFileName(path)}: {string.Join(", ", names)}" : null;
        }

        /// <summary>A .glb's description (its first chunk, the only part that's read), or null if it can't be read.</summary>
        private static Gltf ReadGltf(string path)
        {
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    if (reader.BaseStream.Length < 20 || reader.ReadUInt32() != 0x46546C67) return null; // "glTF"
                    reader.ReadUInt32(); // version
                    reader.ReadUInt32(); // file length
                    uint length = reader.ReadUInt32();
                    if (reader.ReadUInt32() != 0x4E4F534A || length > reader.BaseStream.Length) return null; // "JSON"
                    return JsonUtility.FromJson<Gltf>(Encoding.UTF8.GetString(reader.ReadBytes((int)length)));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return null;
            }
        }

        #endregion
    }

    /// <summary>Runs <see cref="StripedTileImport"/> when a tile texture or a map is imported or moved.</summary>
    internal class StripedTileWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            List<string> maps = imported.Where(StripedTileImport.IsMap).ToList();
            if (maps.Count > 0 || imported.Concat(moved).Any(StripedTileImport.IsTileTexture)) StripedTileImport.Schedule(maps);
        }
    }
}
