using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Keeps UI Toolkit pointed at the live EventSystem, so every press reaches the menus ONCE (added 2026-12-07).
    ///
    /// The bug (the user's report after the demo): in a Practice Challenge, Esc > Settings > Graphics (say), back
    /// out, and every button on the Esc menu "only closes the menu". What really happened: each press reached the
    /// menu TWICE. Change Music opened the song list and the same press picked the song that's playing (which
    /// closes the menu); Change Challenge opened the list and started the same challenge (closes the menu); Retry
    /// and Return to Game close it anyway.
    ///
    /// Why: UI Toolkit remembers ONE "active" EventSystem (a single slot, inside Unity). An EventSystem fills it
    /// when it's enabled - even if another one already has it - and empties it when it's disabled. A settings
    /// screen opened over the game is its own scene with its own EventSystem: enabled as the scene loads (the slot
    /// is now the settings screen's), then switched off by <see cref="SettingsOverlay.PrepareIfOverlay"/> (the
    /// slot is now EMPTY). With the slot empty, UI Toolkit also reads the pad / keyboard itself, its built-in
    /// fallback for scenes with no EventSystem - on top of the gameplay scene's EventSystem, which still sends
    /// every Submit / Move / Cancel too. Two of each: one press = two moves (the reason for NavigationDedupe),
    /// two Cancels (InGameMenu's BackOncePerFrame) and two Submits (this bug).
    ///
    /// The fix: when the slot is empty but an EventSystem is running, switch that EventSystem off and on again,
    /// which puts it back in the slot (its own OnEnable does it - no Unity internals are changed). Checked by
    /// <see cref="UIFocusKeeper"/> a few times a second, and right away by <see cref="SettingsOverlay"/> when it
    /// switches a settings screen's EventSystem off and when the screen closes.
    ///
    /// Reading the slot needs reflection (it's internal to Unity). If that ever stops working (a Unity upgrade),
    /// <see cref="Reclaim"/> with force = true still re-enables at the known moments, and the periodic check does
    /// nothing.
    /// </summary>
    public static class UIToolkitEventSystemFix
    {
        private static PropertyInfo s_ActiveProperty;
        private static bool s_Looked;
        private static bool s_Logged;

        /// <summary>
        /// Puts <see cref="EventSystem.current"/> back in UI Toolkit's slot if the slot is empty. With
        /// <paramref name="force"/>, also does it when the slot can't be read.
        /// </summary>
        public static void Reclaim(bool force)
        {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null || !eventSystem.isActiveAndEnabled) return;

            if (TryGetActive(out Object active))
            {
                if (active != null) return; // filled (by this one, or another running EventSystem): nothing to do
            }
            else if (!force)
            {
                return; // can't tell - leave it to the forced calls
            }

            // Off and on again: its OnEnable registers it with UI Toolkit. (UI Toolkit's hidden panel objects are
            // remade; the focused button stays focused and UIFocusKeeper reselects its panel.)
            eventSystem.enabled = false;
            eventSystem.enabled = true;

            if (!s_Logged)
            {
                s_Logged = true;
                Debug.Log($"[UI] UI Toolkit had no EventSystem (every press would arrive twice) - gave it '{eventSystem.name}' in scene '{eventSystem.gameObject.scene.name}' again.");
            }
        }

        /// <summary>Reads UI Toolkit's active EventSystem. False if it can't be read.</summary>
        private static bool TryGetActive(out Object active)
        {
            active = null;
            if (!s_Looked)
            {
                s_Looked = true;
                try
                {
                    System.Type type = typeof(UnityEngine.UIElements.VisualElement).Assembly.GetType("UnityEngine.UIElements.UIElementsRuntimeUtility");
                    s_ActiveProperty = type?.GetProperty("activeEventSystem", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                }
                catch (System.Exception)
                {
                    s_ActiveProperty = null;
                }
                if (s_ActiveProperty == null) Debug.LogWarning("[UI] Can't read UI Toolkit's active EventSystem (Unity changed?) - doubled menu presses are only fixed around the in-game settings screens.");
            }
            if (s_ActiveProperty == null) return false;

            try
            {
                active = s_ActiveProperty.GetValue(null) as Object;
                return true;
            }
            catch (System.Exception)
            {
                s_ActiveProperty = null;
                return false;
            }
        }
    }
}
