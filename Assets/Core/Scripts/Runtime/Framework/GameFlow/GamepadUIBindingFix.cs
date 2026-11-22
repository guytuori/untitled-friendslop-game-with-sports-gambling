using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.UI;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Which gamepad face button means "confirm" and which means "back" in the menus, by the LABEL on the button:
    /// A confirms and B goes back, whatever the pad.
    ///
    /// That puts them in different places on different pads. On a Nintendo-style pad (Switch Pro controller and
    /// look-alikes) A is the right face button (buttonEast) and B the bottom one (buttonSouth). On an Xbox pad (and
    /// PlayStation, and anything else) A / Cross is the bottom one and B / Circle the right one. Until 2026-11-22 the
    /// menus always used the Nintendo positions, so on an Xbox 360 pad pressing A on a pause-menu button opened it
    /// AND went straight back out of it (the user's report: Settings / Change Challenge jumped the cursor back to
    /// Retry).
    ///
    /// Two halves:
    ///   - Code that reads the pad itself for confirm / back (the Esc menu, the results screen, the Settings
    ///     screen's Back shortcut, the chat builder) uses <see cref="ConfirmPressed"/> / <see cref="BackPressed"/>,
    ///     which ask each pad for its own A / B.
    ///   - The UI module's Submit / Cancel actions (the shared stock UI actions asset,
    ///     guid ca9f5fa95ffab41fb9a615ab714db018, left untouched on disk) get a runtime binding override
    ///     (<see cref="Apply"/>) for whichever style of pad is in use - InputAction.ApplyBindingOverride, the same
    ///     official mechanism ChangeKeybindingsController uses. Only the Gamepad binding on Submit / Cancel is
    ///     touched; keyboard and mouse stay as they are. Each menu screen calls Apply() in Awake (each scene has its
    ///     own EventSystem), and <see cref="ReapplyIfPadChanged"/> (run by UIFocusKeeper every frame) switches it
    ///     over when a different style of pad is picked up mid-game - from its next press on (the very first press
    ///     on the new pad may still be read the old way).
    ///
    /// <see cref="IsNintendoLayout"/> decides which style a pad is (by its layout / name); the first time each pad
    /// is used for a menu press, a "[UI] Gamepad ..." line logs which way it was read.
    /// </summary>
    public static class GamepadUIBindingFix
    {
        /// <summary>The Nintendo-style confirm position (A, right face button). Prefer <see cref="ConfirmControlName"/>.</summary>
        public const string SubmitControl = "buttonEast";

        /// <summary>The Nintendo-style back position (B, bottom face button). Prefer <see cref="BackControlName"/>.</summary>
        public const string CancelControl = "buttonSouth";

        private static bool? s_AppliedNintendo;
        private static readonly HashSet<int> s_Logged = new HashSet<int>();

        /// <summary>
        /// True for a Nintendo-style pad - A on the right, B on the bottom: Unity's Switch Pro controller layout and
        /// anything calling itself Switch / Nintendo / Joy-Con. Everything else (Xbox, PlayStation, generic) is read
        /// the standard way, A / Cross on the bottom.
        /// </summary>
        public static bool IsNintendoLayout(Gamepad pad)
        {
            if (pad == null) return false;
            string text = (pad.layout + " " + pad.displayName + " " + pad.description.product + " " + pad.description.manufacturer).ToLowerInvariant();
            return text.Contains("switch") || text.Contains("nintendo") || text.Contains("joy-con") || text.Contains("joycon");
        }

        /// <summary>True for a PlayStation pad (its face buttons are shown as Cross / Circle / Triangle / Square).</summary>
        public static bool IsPlayStationLayout(Gamepad pad)
        {
            if (pad == null) return false;
            string text = (pad.layout + " " + pad.displayName + " " + pad.description.product).ToLowerInvariant();
            return text.Contains("dualshock") || text.Contains("dualsense") || text.Contains("playstation");
        }

        /// <summary>The pad's confirm button control name: "buttonEast" on a Nintendo-style pad, else "buttonSouth".</summary>
        public static string ConfirmControlName(Gamepad pad) => IsNintendoLayout(pad) ? "buttonEast" : "buttonSouth";

        /// <summary>The pad's back button control name: "buttonSouth" on a Nintendo-style pad, else "buttonEast".</summary>
        public static string BackControlName(Gamepad pad) => IsNintendoLayout(pad) ? "buttonSouth" : "buttonEast";

        public static ButtonControl ConfirmButton(Gamepad pad) => pad == null ? null : IsNintendoLayout(pad) ? pad.buttonEast : pad.buttonSouth;

        public static ButtonControl BackButton(Gamepad pad) => pad == null ? null : IsNintendoLayout(pad) ? pad.buttonSouth : pad.buttonEast;

        /// <summary>Any pad's own confirm button (A) went down this frame (only while the game window has focus).</summary>
        public static bool ConfirmPressed()
        {
            if (!Application.isFocused) return false;
            foreach (Gamepad pad in Gamepad.all)
            {
                ButtonControl button = ConfirmButton(pad);
                if (button != null && button.wasPressedThisFrame) { LogOnce(pad); return true; }
            }
            return false;
        }

        /// <summary>Any pad's own back button (B) went down this frame (only while the game window has focus).</summary>
        public static bool BackPressed()
        {
            if (!Application.isFocused) return false;
            foreach (Gamepad pad in Gamepad.all)
            {
                ButtonControl button = BackButton(pad);
                if (button != null && button.wasPressedThisFrame) { LogOnce(pad); return true; }
            }
            return false;
        }

        private static void LogOnce(Gamepad pad)
        {
            if (!s_Logged.Add(pad.deviceId)) return;
            bool nintendo = IsNintendoLayout(pad);
            Debug.Log($"[UI] Gamepad '{pad.displayName}' (layout {pad.layout}): {(nintendo ? "Nintendo-style - A (right button) confirms, B (bottom) goes back" : "standard - A / Cross (bottom button) confirms, B / Circle (right) goes back")}.");
        }

        /// <summary>The style of the pad in use now (Nintendo when there's no pad, as before).</summary>
        private static bool CurrentIsNintendo()
        {
            Gamepad pad = Gamepad.current;
            return pad == null || IsNintendoLayout(pad);
        }

        /// <summary>Points the UI module(s)' gamepad Submit / Cancel at the pad-in-use's A / B.</summary>
        public static void Apply()
        {
            bool nintendo = CurrentIsNintendo();
            string submit = nintendo ? "buttonEast" : "buttonSouth";
            string cancel = nintendo ? "buttonSouth" : "buttonEast";
            foreach (var module in Object.FindObjectsByType<InputSystemUIInputModule>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                OverrideGamepadBinding(module.submit?.action, $"<Gamepad>/{submit}");
                OverrideGamepadBinding(module.cancel?.action, $"<Gamepad>/{cancel}");
            }
            s_AppliedNintendo = nintendo;
        }

        /// <summary>Re-applies <see cref="Apply"/> when the pad in use is a different style from the one last applied.</summary>
        public static void ReapplyIfPadChanged()
        {
            if (!s_AppliedNintendo.HasValue || Gamepad.current == null) return;
            if (CurrentIsNintendo() != s_AppliedNintendo.Value) Apply();
        }

        /// <summary>
        /// Finds the one binding on <paramref name="action"/> whose original path targets the Gamepad
        /// device and overrides just that binding to <paramref name="newPath"/>, leaving every other
        /// binding (keyboard, mouse, touch, etc.) on the action untouched.
        /// </summary>
        private static void OverrideGamepadBinding(InputAction action, string newPath)
        {
            if (action == null) return;

            for (int i = 0; i < action.bindings.Count; i++)
            {
                string path = action.bindings[i].path;
                if (path != null && path.StartsWith("<Gamepad>"))
                {
                    action.ApplyBindingOverride(i, newPath);
                    return;
                }
            }
        }
    }
}
