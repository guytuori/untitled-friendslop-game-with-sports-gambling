using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Imports .replayghost files as text (2026-12-31), so the staff ghosts can go in a build - see StaffGhostCatalog.
    /// Unity doesn't know the extension otherwise and would leave them out.
    /// </summary>
    [ScriptedImporter(1, "replayghost")]
    public class ReplayGhostImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            var text = new TextAsset(File.ReadAllText(ctx.assetPath));
            ctx.AddObjectToAsset("text", text);
            ctx.SetMainObject(text);
        }
    }
}
