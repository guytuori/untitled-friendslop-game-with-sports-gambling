using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The round white key / button badge with a black border the HUD uses to show which key or button does something
    /// (2026-11-24, shared by the purchase multiplier indicator and the interact prompt; the item slot's and the
    /// phone's badges are drawn the same way in ItemHUD / WagerHUD). The text is the bound control as the Change
    /// Keybindings screen names it (<see cref="ControlNames"/>), for the gamepad when it was used more recently than
    /// the keyboard.
    ///
    /// Shape (2026-12-09): a circle while the gamepad is in use (like a face button) and a rounded square on keyboard
    /// and mouse (like a key) - <see cref="SetShape"/>, which <see cref="SetKey"/> calls every update.
    /// </summary>
    public static class KeyBadge
    {
        /// <summary>A badge <paramref name="size"/> pixels tall (wider for long key names), with its label.</summary>
        public static VisualElement Make(float size, out Label key)
        {
            var badge = new VisualElement { pickingMode = PickingMode.Ignore };
            badge.style.minWidth = size;
            badge.style.height = size;
            badge.style.paddingLeft = 4;
            badge.style.paddingRight = 4;
            badge.style.alignItems = Align.Center;
            badge.style.justifyContent = Justify.Center;
            badge.style.backgroundColor = Color.white;
            SetShape(badge, size, UsingGamepad(), force: true);
            ItemTile.SetBorder(badge, 2.5f, Color.black);

            key = new Label { pickingMode = PickingMode.Ignore };
            key.style.color = Color.black;
            key.style.unityFontStyleAndWeight = FontStyle.Bold;
            key.style.unityTextAlign = TextAnchor.MiddleCenter;
            key.style.marginLeft = key.style.marginRight = 0;
            key.style.paddingLeft = key.style.paddingRight = 0;
            badge.Add(key);
            return badge;
        }

        /// <summary>Shows the key bound to an action (keyboard or gamepad, whichever is in use) on a badge from <see cref="Make"/>.</summary>
        public static void SetKey(Label key, float size, string keyboardControl, string gamepadControl)
        {
            if (key == null) return;
            bool gamepad = UsingGamepad();
            SetShape(key.parent, size, gamepad);
            string text = gamepad ? ControlNames.Gamepad(gamepadControl) : ControlNames.Keyboard(keyboardControl);
            text ??= "";
            if (key.text != text) key.text = text;
            key.style.fontSize = text.Length <= 2 ? size * 0.5f : text.Length <= 5 ? size * 0.33f : size * 0.27f;
        }

        private const string SquareClass = "key-badge--square";

        /// <summary>Corner radius of the keyboard badge as a fraction of its height - a key's rounded corners.</summary>
        public const float SquareRadius = 0.2f;

        /// <summary>
        /// Rounds a badge <paramref name="size"/> pixels tall into a circle (gamepad) or a rounded square (keyboard and
        /// mouse). Only touches the style when the shape changes (a class on the badge remembers which it is).
        /// </summary>
        public static void SetShape(VisualElement badge, float size, bool gamepad, bool force = false)
        {
            if (badge == null) return;
            bool square = !gamepad;
            if (!force && badge.ClassListContains(SquareClass) == square) return;
            badge.EnableInClassList(SquareClass, square);
            ItemTile.SetRadius(badge, square ? size * SquareRadius : size * 0.5f);
        }

        /// <summary>True when a gamepad was used more recently than the keyboard.</summary>
        public static bool UsingGamepad()
        {
            Gamepad pad = Gamepad.current;
            if (pad == null) return false;
            Keyboard keyboard = Keyboard.current;
            return keyboard == null || pad.lastUpdateTime > keyboard.lastUpdateTime;
        }
    }
}
