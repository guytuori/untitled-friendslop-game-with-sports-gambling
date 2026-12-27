using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Enter can't both open the chat and press a menu button (added 2026-12-07, after the demo).
    ///
    /// The arrow keys and Enter work the menus, and Enter is also Open Chat by default - so on a screen with the chat
    /// (the lobby, between rounds, the item shop, the results) one Enter pressed the focused button AND opened the
    /// chat. The user's rule: while Open Chat is bound to Enter, Enter doesn't select in the menus - Space does. Bind
    /// Open Chat to something else (T, say) and Enter selects again.
    ///
    /// How: every UI panel gets a TrickleDown Submit handler (hooked as <see cref="UIFocusKeeper"/> finds the
    /// panels) that drops a Submit made by Enter while <see cref="ChatOverlay.EnterOpensChat"/> - a Submit from a
    /// pad's A or from Space in the same frame still goes through. And on those screens Space presses the focused
    /// button (the Esc menu and the results screen already did that themselves). Where the chat can't open - menu
    /// scenes, the Esc menu, a settings screen over the game, the practice item list - Enter selects as always.
    /// </summary>
    public static class ChatEnterGuard
    {
        /// <summary>Put on a focusable element that isn't a Button (Map Select's grid) so Space selects on it too.</summary>
        public const string SpaceSubmitsClass = "space-submits";

        private static readonly HashSet<VisualElement> s_Hooked = new HashSet<VisualElement>();

        /// <summary>Hooks any panel not hooked yet. Called by UIFocusKeeper a few times a second.</summary>
        public static void HookPanels()
        {
            s_Hooked.RemoveWhere(root => root == null || root.panel == null);
            foreach (PanelEventHandler handler in Object.FindObjectsByType<PanelEventHandler>(FindObjectsSortMode.None))
            {
                VisualElement root = handler.panel?.visualTree;
                if (root == null || !s_Hooked.Add(root)) continue;
                root.RegisterCallback<NavigationSubmitEvent>(OnSubmit, TrickleDown.TrickleDown);
            }
        }

        /// <summary>Space presses the focused button where Enter has been handed to the chat. Called every frame.</summary>
        public static void Tick(EventSystem eventSystem)
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null || !keyboard.spaceKey.wasPressedThisFrame || !Application.isFocused) return;
            if (!ChatOverlay.EnterOpensChat(numpad: false) && !ChatOverlay.EnterOpensChat(numpad: true)) return;
            if (ChatOverlay.IsOpen || GameResults.IsActive) return; // typing a space / the results screen does its own
            if (UnityEngine.Cursor.lockState == CursorLockMode.Locked) return; // playing: Space is Jump

            GameObject selected = eventSystem != null ? eventSystem.currentSelectedGameObject : null;
            PanelEventHandler panel = selected != null ? selected.GetComponent<PanelEventHandler>() : null;
            if (!(panel?.panel?.focusController?.focusedElement is VisualElement focused) || !focused.enabledInHierarchy) return;
            if (!(focused is Button) && !focused.ClassListContains(SpaceSubmitsClass)) return;

            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = focused;
                focused.SendEvent(evt);
            }
        }

        private static void OnSubmit(NavigationSubmitEvent evt)
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;
            bool enter = keyboard.enterKey.wasPressedThisFrame && ChatOverlay.EnterOpensChat(numpad: false);
            bool numpadEnter = keyboard.numpadEnterKey.wasPressedThisFrame && ChatOverlay.EnterOpensChat(numpad: true);
            if (!enter && !numpadEnter) return;
            if (keyboard.spaceKey.wasPressedThisFrame || GamepadConfirmHeld()) return; // a real select at the same time

            evt.StopImmediatePropagation();
            (evt.currentTarget as VisualElement)?.focusController?.IgnoreEvent(evt);
        }

        private static bool GamepadConfirmHeld()
        {
            foreach (Gamepad pad in Gamepad.all)
            {
                if (GamepadUIBindingFix.ConfirmButton(pad)?.wasPressedThisFrame == true) return true;
            }
            return false;
        }
    }
}
