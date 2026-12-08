using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// "Press any button" for the Splash and Title screens, and the game window's focus at start-up (2026-12-07).
    ///
    /// At the demo, Start on the pad sometimes did nothing on the Title screen and the mouse / keyboard had to be
    /// used. Two ways that could happen, both handled here:
    ///
    /// 1. <b>The window didn't have the focus.</b> Unity's Input System switches gamepads off while the game window
    ///    isn't the focused one (its default Background Behavior), so no pad press arrives at all - but a mouse click
    ///    focuses the window, and after that the keyboard works. Windows can leave a freshly started game behind
    ///    another window (something else grabbed the focus during loading). <see cref="RequestWindowFocus"/> asks
    ///    Windows to bring this game's window to the front - once on the Splash screen and once on the Title screen,
    ///    only if it isn't focused. (Windows may refuse if the player is busy in another program; then the taskbar
    ///    button flashes and a click on the window is needed.)
    /// 2. <b>Only one pad was checked.</b> The screens read <c>Gamepad.current</c> - the pad used last. With two pads
    ///    (or Steam's virtual pad next to the real one) a press on the other one could be missed, and a pad that
    ///    Unity sees as a plain joystick was never read. <see cref="AnyPressedThisFrame"/> reads every pad and joystick.
    /// </summary>
    public static class StartupInput
    {
        /// <summary>A key, a mouse button, or a button on any pad or joystick went down this frame.</summary>
        public static bool AnyPressedThisFrame()
        {
            if (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame) return true;

            Mouse mouse = Mouse.current;
            if (mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame)) return true;

            foreach (Gamepad pad in Gamepad.all)
            {
                if (pad.buttonSouth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame ||
                    pad.buttonNorth.wasPressedThisFrame || pad.buttonWest.wasPressedThisFrame ||
                    pad.startButton.wasPressedThisFrame || pad.selectButton.wasPressedThisFrame)
                    return true;
            }

            foreach (Joystick joystick in Joystick.all)
            {
                foreach (InputControl control in joystick.allControls)
                {
                    if (control is ButtonControl button && !button.synthetic && button.wasPressedThisFrame) return true;
                }
            }
            return false;
        }

        /// <summary>If the game window isn't focused, asks Windows to bring it to the front (Windows builds only).</summary>
        public static void RequestWindowFocus(string screen)
        {
            if (Application.isFocused) return;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            IntPtr window = FindOwnWindow();
            if (window == IntPtr.Zero)
            {
                Debug.Log($"[Startup] {screen}: the game window isn't focused (gamepads are ignored until it is) - couldn't find it to bring it forward.");
                return;
            }
            if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
            bool ok = SetForegroundWindow(window);
            Debug.Log($"[Startup] {screen}: the game window wasn't focused (gamepads are ignored until it is) - asked Windows to bring it forward: {(ok ? "done" : "refused, a click on the window is needed")}.");
#else
            Debug.Log($"[Startup] {screen}: the game window isn't focused - gamepads are ignored until it is.");
#endif
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private const int SW_RESTORE = 9;
        private delegate bool EnumWindowsProc(IntPtr window, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int max);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        private static uint s_ProcessId;
        private static IntPtr s_Found;

        /// <summary>This process's visible Unity window (not another copy of the game, as in multi-instance testing).</summary>
        private static IntPtr FindOwnWindow()
        {
            s_ProcessId = GetCurrentProcessId();
            s_Found = IntPtr.Zero;
            EnumWindows(CheckWindow, IntPtr.Zero);
            return s_Found;
        }

        [AOT.MonoPInvokeCallback(typeof(EnumWindowsProc))]
        private static bool CheckWindow(IntPtr window, IntPtr lParam)
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (processId != s_ProcessId || !IsWindowVisible(window)) return true; // keep looking
            var name = new System.Text.StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "UnityWndClass") return true;
            s_Found = window;
            return false; // found it
        }
#endif
    }
}
