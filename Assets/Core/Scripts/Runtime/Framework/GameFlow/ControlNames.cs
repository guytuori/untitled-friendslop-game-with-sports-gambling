namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// How a bound control is shown to the player (Change Keybindings rows, the bet ticker's key hints).
    /// Takes the bare Input System control name - what comes after "&lt;Keyboard&gt;/" or "&lt;Gamepad&gt;/"
    /// in a binding path ("w", "leftShift", "buttonWest", "rightStickPress", "dpad/up").
    ///
    /// Gamepad face buttons are labelled as printed on the pad in use (2026-11-22; before, always Nintendo-style):
    /// a Switch-style pad (or no pad) South = B, East = A, North = X, West = Y; PlayStation Cross / Circle /
    /// Triangle / Square; anything else Xbox-style South = A, East = B, North = Y, West = X. Shoulders and
    /// triggers are L1/R1/L2/R2, stick clicks L3/R3.
    /// </summary>
    public static class ControlNames
    {
        public static string Keyboard(string controlName)
        {
            if (string.IsNullOrEmpty(controlName)) return controlName;

            return controlName switch
            {
                "leftShift" => "L Shift",
                "rightShift" => "R Shift",
                "leftCtrl" => "L Ctrl",
                "rightCtrl" => "R Ctrl",
                "leftAlt" => "L Alt",
                "rightAlt" => "R Alt",
                "escape" => "Esc",
                "space" => "Space",
                "enter" => "Enter",
                "tab" => "Tab",
                "backspace" => "Backspace",
                "upArrow" => "Up",
                "downArrow" => "Down",
                "leftArrow" => "Left",
                "rightArrow" => "Right",
                "equals" => "=",
                "minus" => "-",
                _ when controlName.Length == 1 => controlName.ToUpperInvariant(),
                _ => char.ToUpperInvariant(controlName[0]) + controlName.Substring(1)
            };
        }

        public static string Gamepad(string controlName)
        {
            if (string.IsNullOrEmpty(controlName)) return controlName;

            UnityEngine.InputSystem.Gamepad pad = UnityEngine.InputSystem.Gamepad.current;
            string face = FaceButton(controlName, pad);
            if (face != null) return face;

            return controlName switch
            {
                "leftStick" => Loc.T("Left Stick"),
                "rightStick" => Loc.T("Right Stick"),
                "leftShoulder" => "L1",
                "rightShoulder" => "R1",
                "leftTrigger" => "L2",
                "rightTrigger" => "R2",
                "leftStickPress" => "L3",
                "rightStickPress" => "R3",
                // Upper case so they can't be mistaken for the menus' "Start" button text by the translator.
                "start" => "START",
                "select" => "SELECT",
                "dpad/up" => Loc.T("D-Pad Up"),
                "dpad/down" => Loc.T("D-Pad Down"),
                "dpad/left" => Loc.T("D-Pad Left"),
                "dpad/right" => Loc.T("D-Pad Right"),
                _ => controlName
            };
        }

        /// <summary>A face button's label on <paramref name="pad"/> (null if it isn't a face button).</summary>
        private static string FaceButton(string controlName, UnityEngine.InputSystem.Gamepad pad)
        {
            if (pad == null || GamepadUIBindingFix.IsNintendoLayout(pad))
            {
                return controlName switch { "buttonSouth" => "B", "buttonEast" => "A", "buttonNorth" => "X", "buttonWest" => "Y", _ => null };
            }
            if (GamepadUIBindingFix.IsPlayStationLayout(pad))
            {
                return controlName switch { "buttonSouth" => "Cross", "buttonEast" => "Circle", "buttonNorth" => "Triangle", "buttonWest" => "Square", _ => null };
            }
            return controlName switch { "buttonSouth" => "A", "buttonEast" => "B", "buttonNorth" => "Y", "buttonWest" => "X", _ => null };
        }
    }
}
