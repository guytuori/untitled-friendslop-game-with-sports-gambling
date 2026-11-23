using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Applies the Graphics Settings screen's four dropdowns (Resolution, Frame Rate, VSync, Windowed
    /// Mode) to the actual running game - the Graphics equivalent of AudioVolumeService for the Audio
    /// screen's sliders, following the exact same "live now, only permanent on Save Changes" pattern:
    /// GraphicsSettingsController keeps its own in-memory working copy and calls ApplyLive after every
    /// dropdown change, and only writes it into settings.json (via InputBindingsData.Graphics) when
    /// Save Changes is clicked.
    ///
    /// Loaded at boot via RuntimeInitializeOnLoadMethod(BeforeSceneLoad), same as AudioVolumeService, so a
    /// saved resolution/frame-rate/VSync/windowed setting is already in effect before the very first
    /// scene's Awake runs, regardless of which scene the game actually boots into.
    /// </summary>
    public static class GraphicsSettingsService
    {
        /// <summary>Current live graphics settings - the single source of truth ApplyToScreen reads from. GraphicsSettingsController owns the only writer of this outside of boot.</summary>
        public static GraphicsSettingsData Current { get; private set; } = new GraphicsSettingsData();

        /// <summary>Raised whenever Current changes (a dropdown change, Restore Defaults, or the initial boot load).</summary>
        public static event Action OnSettingsChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitializeOnLoad()
        {
            Current = InputBindingsStore.Load().Graphics;
            ApplyToScreen(Current);
        }

        /// <summary>
        /// Replaces the live settings, applies them to the actual Screen/QualitySettings state, and
        /// notifies listeners. Doesn't persist anything to disk on its own - that's InputBindingsStore.Save's
        /// job, called separately (with the rest of InputBindingsData) when the player clicks Save Changes
        /// on the Graphics Settings screen.
        /// </summary>
        public static void ApplyLive(GraphicsSettingsData settings)
        {
            Current = settings ?? new GraphicsSettingsData();
            ApplyToScreen(Current);
            OnSettingsChanged?.Invoke();
        }

        /// <summary>
        /// Full Screen maps to FullScreenMode.FullScreenWindow (borderless fullscreen) rather than
        /// ExclusiveFullScreen - the more broadly compatible choice across displays/OSes, and the one that
        /// won't force an exclusive display-mode switch every time this screen's Restore Defaults or a
        /// dropdown change re-applies it live while the player is mid-adjustment.
        ///
        /// Frame rate is applied via Application.targetFrameRate rather than Screen.SetResolution's own
        /// preferred-refresh-rate parameter (deliberately not passed here) - Unity ignores
        /// targetFrameRate entirely whenever QualitySettings.vSyncCount is non-zero, which is exactly the
        /// "VSync overrides the frame rate cap" behavior the spec implies by treating them as two separate
        /// dropdowns rather than one combined setting.
        /// </summary>
        private static void ApplyToScreen(GraphicsSettingsData settings)
        {
            FullScreenMode mode = settings.Fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
            int width = settings.ResolutionWidth, height = settings.ResolutionHeight;
            if (!MoveToChosenMonitor(settings, width, height, mode)) Screen.SetResolution(width, height, mode);

            QualitySettings.vSyncCount = settings.VSyncEnabled ? 1 : 0;
            Application.targetFrameRate = settings.VSyncEnabled ? -1 : settings.FrameRate;

            // 2026-11-22: what actually got applied, for checking the frame rate cap in a build's Player.log.
            Debug.Log(settings.VSyncEnabled
                ? $"[Graphics] VSync on (vSyncCount {QualitySettings.vSyncCount}) - the frame rate follows the monitor's refresh rate; the Frame Rate setting ({settings.FrameRate}) isn't used."
                : $"[Graphics] Frame rate capped at {Application.targetFrameRate} (VSync off, vSyncCount {QualitySettings.vSyncCount}), {width} x {height} {mode}.");
        }

        // ----- Monitor (2026-11-22) -----

        /// <summary>The connected monitors, in the system's order (empty if that can't be read).</summary>
        public static List<DisplayInfo> Monitors()
        {
            var list = new List<DisplayInfo>();
            try { Screen.GetDisplayLayout(list); }
            catch (Exception e) { Debug.LogWarning($"[Graphics] Couldn't list the monitors: {e.Message}"); }
            return list;
        }

        /// <summary>Which of <paramref name="monitors"/> the game window is on now (0 if it can't tell).</summary>
        public static int CurrentMonitorIndex(List<DisplayInfo> monitors)
        {
            DisplayInfo current = Screen.mainWindowDisplayInfo;
            for (int i = 0; i < monitors.Count; i++)
            {
                if (SameMonitor(monitors[i], current)) return i;
            }
            return 0;
        }

        /// <summary>
        /// The saved monitor's place in <paramref name="monitors"/>: the same position with the same name, else the first
        /// one with that name (the order changed), else that position. -1 when none was chosen or it's gone.
        /// </summary>
        public static int ChosenMonitorIndex(GraphicsSettingsData settings, List<DisplayInfo> monitors)
        {
            if (settings == null || settings.MonitorIndex < 0 || monitors.Count == 0) return -1;
            int index = settings.MonitorIndex;
            string name = settings.MonitorName ?? "";
            if (index < monitors.Count && (name.Length == 0 || monitors[index].name == name)) return index;
            if (name.Length > 0)
            {
                for (int i = 0; i < monitors.Count; i++) if (monitors[i].name == name) return i;
            }
            return index < monitors.Count ? index : -1;
        }

        /// <summary>How a monitor shows in the Monitor dropdown: "1: DELL U2719D" (or "Monitor 1" with no name).</summary>
        public static string MonitorLabel(List<DisplayInfo> monitors, int index)
        {
            string name = index >= 0 && index < monitors.Count ? monitors[index].name : null;
            return string.IsNullOrWhiteSpace(name) ? Loc.F("Monitor {0}", index + 1) : $"{index + 1}: {name.Trim()}";
        }

        private static bool SameMonitor(DisplayInfo a, DisplayInfo b) =>
            a.name == b.name && a.width == b.width && a.height == b.height && a.workArea.Equals(b.workArea);

        /// <summary>
        /// Moves the game window to the chosen monitor if it isn't already there (builds only - the editor's Game view
        /// can't move) and sets the resolution once it has arrived. False if there was nothing to move (the caller sets
        /// the resolution as usual). Full screen sits at the monitor's corner; a window is centred on it.
        /// </summary>
        private static bool MoveToChosenMonitor(GraphicsSettingsData settings, int width, int height, FullScreenMode mode)
        {
            if (Application.isEditor) return false;
            try
            {
                List<DisplayInfo> monitors = Monitors();
                int target = ChosenMonitorIndex(settings, monitors);
                if (target < 0 || SameMonitor(monitors[target], Screen.mainWindowDisplayInfo)) return false;

                DisplayInfo monitor = monitors[target];
                Vector2Int position = mode == FullScreenMode.Windowed
                    ? new Vector2Int(Mathf.Max(0, (monitor.width - width) / 2), Mathf.Max(0, (monitor.height - height) / 2))
                    : Vector2Int.zero;
                AsyncOperation move = Screen.MoveMainWindowTo(monitor, position);
                Debug.Log($"[Graphics] Moving the game to monitor {target + 1} ({monitor.name}).");
                if (move == null) return false;
                move.completed += _ => Screen.SetResolution(width, height, mode);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Graphics] Couldn't move the game to the chosen monitor: {e.Message}");
                return false;
            }
        }
    }
}
