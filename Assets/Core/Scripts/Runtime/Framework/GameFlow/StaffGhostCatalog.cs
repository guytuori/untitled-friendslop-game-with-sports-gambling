using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The staff ghosts (2026-12-31): the developers' own replay ghosts for Practice Challenges, built into the game.
    /// They're ordinary .replayghost files, saved by the game like anyone's. Put one anywhere in Assets (they're in
    /// Assets/Core/Scenes/PracticeStaffGhosts for now) and StaffGhostListBuilder adds it to this list - which is
    /// stored at Resources/StaffGhostCatalog; don't edit it by hand. A file belongs to the challenge named inside it.
    /// Not every challenge needs one. Loaded only when Practice Challenges asks for a staff ghost.
    /// </summary>
    public class StaffGhostCatalog : ScriptableObject
    {
        [Serializable]
        public class Entry
        {
            [Tooltip("The ChallengeCatalog id, from the file's challenge line.")]
            public string challengeId;

            [Tooltip("The .replayghost file.")]
            public TextAsset file;
        }

        public const string ResourcePath = "StaffGhostCatalog";

        [SerializeField] private List<Entry> ghosts = new List<Entry>();

        private static StaffGhostCatalog s_Loaded;
        private readonly Dictionary<string, int> m_Times = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<Entry> Ghosts => ghosts;

        /// <summary>The staff ghost for a challenge, or null if there isn't one.</summary>
        public static TextAsset FileFor(string challengeId)
        {
            if (string.IsNullOrEmpty(challengeId)) return null;
            if (s_Loaded == null) s_Loaded = Resources.Load<StaffGhostCatalog>(ResourcePath);
            if (s_Loaded == null) return null;
            foreach (Entry entry in s_Loaded.ghosts)
            {
                if (entry != null && string.Equals(entry.challengeId, challengeId, StringComparison.OrdinalIgnoreCase)) return entry.file;
            }
            return null;
        }

        /// <summary>The staff ghost's time in hundredths of a second (<see cref="PracticeMode.NoRecordHundredths"/> if there's no staff ghost).</summary>
        public static int HundredthsFor(string challengeId)
        {
            TextAsset file = FileFor(challengeId);
            if (file == null) return PracticeMode.NoRecordHundredths;
            if (s_Loaded.m_Times.TryGetValue(challengeId, out int time)) return time;
            using (var reader = new StringReader(file.text)) time = ReplayGhostFile.ReadHundredths(reader, challengeId);
            s_Loaded.m_Times[challengeId] = time;
            return time;
        }

#if UNITY_EDITOR
        /// <summary>Editor only - used by StaffGhostListBuilder.</summary>
        public void SetGhosts(List<Entry> entries)
        {
            ghosts = entries;
            m_Times.Clear();
        }
#endif
    }
}
