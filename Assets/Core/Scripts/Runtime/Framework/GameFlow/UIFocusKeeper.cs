using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Keeps menus usable with a gamepad (and arrow keys) across scene loads and mouse clicks (added 2026-11-15).
    ///
    /// How UI Toolkit gets gamepad input here: every scene has an EventSystem + InputSystemUIInputModule, and the
    /// module only sends Move / Submit / Cancel to the EventSystem's <i>selected GameObject</i>. For a UI Toolkit
    /// panel that is a hidden "PanelEventHandler" object the EventSystem creates for each panel. Focusing a
    /// button selects that object - but only if it already exists. Two ways that went wrong:
    ///
    /// 1. <b>Scene loads.</b> The EventSystem creates the panel objects in its own Start. The menu screens focus
    ///    their first button earlier (Awake / OnEnable / their own Start, in no fixed order with the EventSystem's
    ///    Start). The button looks focused, but nothing is selected, so the pad does nothing until a click.
    ///    In the Editor the order sometimes worked out; in a build it usually didn't.
    ///    Fix: when nothing is selected but a panel has a focused element, select that panel's object.
    ///
    /// 2. <b>Mouse clicks.</b> Clicking anywhere that isn't a button (the module's "deselect on background click",
    ///    on by default) cleared the selection, which also blurs the focused button. Only a click on a button
    ///    brought the pad back - "I had to click very close to the buttons".
    ///    Fix: <see cref="InputSystemUIInputModule.deselectOnBackgroundClick"/> is turned off on every scene's
    ///    module (a runtime override; the scenes' EventSystems are unchanged). And if focus still goes missing
    ///    (e.g. a click on a non-button part of a panel), the next pad press or arrow key puts it back on the
    ///    element that last had it, if that is still on screen. That press only brings the focus back; it doesn't
    ///    also move or press anything. Never while the cursor is locked (playing), so gameplay presses can't
    ///    wake a hidden menu.
    ///
    /// Created once at boot, DontDestroyOnLoad. Uses no scene setup.
    /// </summary>
    public class UIFocusKeeper : MonoBehaviour
    {
        /// <summary>Seconds between searches for a focused panel the EventSystem isn't pointing at.</summary>
        private const float ScanInterval = 0.1f;

        /// <summary>Seconds between checks that UI Toolkit still has an EventSystem (<see cref="UIToolkitEventSystemFix"/>).</summary>
        private const float EventSystemCheckInterval = 0.25f;

        private static UIFocusKeeper s_Instance;

        private EventSystem m_EventSystem;
        private float m_NextScan;
        private float m_NextEventSystemCheck;
        private VisualElement m_LastFocused;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (s_Instance != null) return;
            var go = new GameObject("UI Focus Keeper");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<UIFocusKeeper>();
        }

        // LateUpdate, after the EventSystem's Update: a press that only restores the focus isn't also used as a move.
        private void LateUpdate()
        {
            // A different style of pad picked up (Switch <-> Xbox): the menus' A / B follow it (GamepadUIBindingFix).
            GamepadUIBindingFix.ReapplyIfPadChanged();

            // UI Toolkit lost track of the EventSystem (one was switched off): put it back, or every press arrives twice.
            if (Time.unscaledTime >= m_NextEventSystemCheck)
            {
                m_NextEventSystemCheck = Time.unscaledTime + EventSystemCheckInterval;
                UIToolkitEventSystemFix.Reclaim(force: false);
                ChatEnterGuard.HookPanels(); // Enter opens the chat OR selects, not both
            }

            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null) return;
            ChatEnterGuard.Tick(eventSystem); // Space selects where Enter belongs to the chat

            if (eventSystem != m_EventSystem)
            {
                // A new scene's (or the settings overlay's) EventSystem.
                m_EventSystem = eventSystem;
                m_NextScan = 0f;
                KeepSelectionOnBackgroundClick();
            }

            GameObject selected = eventSystem.currentSelectedGameObject;
            PanelEventHandler selectedPanel = selected != null ? selected.GetComponent<PanelEventHandler>() : null;
            if (selected != null && selectedPanel == null) return; // a uGUI object; not ours to manage

            VisualElement focused = FocusedElement(selectedPanel);
            if (focused != null)
            {
                m_LastFocused = focused; // the normal case: the selected panel has a focused element
                return;
            }

            // 1. A panel has a focused element but isn't selected (it was focused before its panel object existed).
            if (Time.unscaledTime >= m_NextScan)
            {
                m_NextScan = Time.unscaledTime + ScanInterval;
                foreach (PanelEventHandler panel in FindObjectsByType<PanelEventHandler>(FindObjectsSortMode.None))
                {
                    if (panel == selectedPanel || !panel.isActiveAndEnabled) continue;
                    VisualElement panelFocus = FocusedElement(panel);
                    if (panelFocus == null) continue;

                    eventSystem.SetSelectedGameObject(panel.gameObject);
                    m_LastFocused = panelFocus;
                    return;
                }
            }

            // 2. Focus is gone: a menu press puts it back where it was.
            if (m_LastFocused != null && UnityEngine.Cursor.lockState != CursorLockMode.Locked
                && MenuInputPressed() && CanRefocus(m_LastFocused))
            {
                m_LastFocused.Focus(); // also selects its panel object (PanelEventHandler follows focus)
            }
        }

        private static VisualElement FocusedElement(PanelEventHandler panel)
        {
            if (panel == null || panel.panel == null) return null;
            return panel.panel.focusController?.focusedElement as VisualElement;
        }

        /// <summary>Still in a panel, enabled, and neither it nor any parent hidden.</summary>
        private static bool CanRefocus(VisualElement element)
        {
            if (element.panel == null || !element.focusable || !element.enabledInHierarchy) return false;
            for (VisualElement e = element; e != null; e = e.hierarchy.parent)
            {
                if (e.resolvedStyle.display == DisplayStyle.None || e.resolvedStyle.visibility == Visibility.Hidden) return false;
            }
            return true;
        }

        /// <summary>A d-pad / left stick direction or face / Start button on the pad, or an arrow key, this frame.</summary>
        private static bool MenuInputPressed()
        {
            if (!Application.isFocused) return false;

            Gamepad pad = Gamepad.current;
            if (pad != null)
            {
                if (pad.dpad.up.wasPressedThisFrame || pad.dpad.down.wasPressedThisFrame
                    || pad.dpad.left.wasPressedThisFrame || pad.dpad.right.wasPressedThisFrame
                    || pad.leftStick.up.wasPressedThisFrame || pad.leftStick.down.wasPressedThisFrame
                    || pad.leftStick.left.wasPressedThisFrame || pad.leftStick.right.wasPressedThisFrame
                    || pad.buttonSouth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame
                    || pad.buttonNorth.wasPressedThisFrame || pad.buttonWest.wasPressedThisFrame
                    || pad.startButton.wasPressedThisFrame)
                    return true;
            }

            Keyboard keyboard = Keyboard.current;
            return keyboard != null
                   && (keyboard.upArrowKey.wasPressedThisFrame || keyboard.downArrowKey.wasPressedThisFrame
                       || keyboard.leftArrowKey.wasPressedThisFrame || keyboard.rightArrowKey.wasPressedThisFrame);
        }

        private static void KeepSelectionOnBackgroundClick()
        {
            foreach (InputSystemUIInputModule module in FindObjectsByType<InputSystemUIInputModule>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                module.deselectOnBackgroundClick = false;
            }
        }
    }
}
