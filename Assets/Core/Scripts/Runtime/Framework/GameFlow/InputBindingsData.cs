using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Keyboard+mouse commands that ChangeKeybindingsController stores here in settings.json rather than as
    /// Input System binding overrides, because they don't have an action in GameplayInputSystem_Actions
    /// (yet): Interact, Use Item, the three Bet buttons, Dismiss Current Bet and Open Item Menu. The
    /// commands that DO have a real action (Move, Jump, Parkour = Grab, Toggle Walk = Sprint, Open Escape
    /// Menu = Menu) are real binding overrides instead (see <see cref="InputBindingOverridesStore"/> below).
    /// See ChangeKeybindingsController for how each field maps to a row.
    ///
    /// Controls overhaul (2026-10-12): the old WagerYes/WagerNo/DismissWager fields were renamed to
    /// BetYes/BetNo/DismissBet when the new defaults came in, so older saves fall back to the new defaults
    /// instead of keeping bindings that now clash with Interact / Use Item.
    ///
    /// Every field stores the bare Input System control name for a <see cref="UnityEngine.InputSystem.Keyboard"/>
    /// control (e.g. "1", "w", "escape" - i.e. what <c>KeyControl.name</c> returns), the same format
    /// InputAction binding paths use after the "&lt;Keyboard&gt;/" device prefix - kept consistent with the
    /// real bindings below so both go through the same display formatting.
    /// </summary>
    [Serializable]
    public class KeyboardBindings
    {
        public string Interact = "e";
        public string UseItem = "r";

        // Bets are a pop-up ticker answered without pausing: yes, no, or dismiss it. Bet Multiplier (Purchase
        // Multiplier) cycles the shares bought per press x1 -> x2 -> x3 -> x1 (it doesn't reset after a bet).
        // 2026-12-09: Dismiss moved to 3 and Purchase Multiplier to 4 (see InputBindingsData.MigrateControls).
        public string BetYes = "1";
        public string BetNo = "2";
        public string DismissBet = "3";
        public string BetMultiplier = "4";

        // Practice modes only: the list of every item, to put one straight into the item slot (PracticeItemMenu).
        // Was Open Wagers Menu until 2026-10-25 (renamed, so an old save of that key falls back to this default).
        public string OpenItemMenu = "5";

        // The mouse wheel always zooms too (CoreCameraController); these are for holding a key instead.
        public string CameraZoomIn = "equals";
        public string CameraZoomOut = "minus";

        // Chat (2026-11-10, ChatOverlay): opens the chat box - and sends what's typed.
        public string OpenChat = "enter";

        // Cycle whose predictions the phone shows (2026-11-10, WagerHUD). 5 is also the practice item menu - no
        // predictions in practice, and no item menu in a real game.
        public string ViewPreviousPredictions = "5";
        public string ViewNextPredictions = "t";
    }

    /// <summary>
    /// Gamepad commands that aren't Input System actions yet - see <see cref="KeyboardBindings"/> above.
    /// Face buttons use this project's Nintendo-style names: buttonWest = Y, buttonNorth = X, buttonEast = A,
    /// buttonSouth = B. Every field stores the bare Input System control name for a
    /// <see cref="UnityEngine.InputSystem.Gamepad"/> control ("leftTrigger", "rightShoulder", etc. - i.e.
    /// what the control's own <c>.name</c> returns), matching the format used after the "&lt;Gamepad&gt;/"
    /// device prefix in a real binding path.
    /// </summary>
    [Serializable]
    public class GamepadBindings
    {
        // Default controls of 2026-12-09 (Switch names; see InputBindingsData.MigrateControls for the old ones).
        // B jump and L1 parkour are the real Jump / Grab actions in GameplayInputSystem_Actions.
        public string Interact = "buttonWest";      // left face button (Y on a Switch)
        public string UseItem = "buttonNorth";      // top face button (X)

        public string BetYes = "leftTrigger";       // L2
        public string BetNo = "rightTrigger";       // R2
        public string BetMultiplier = "buttonEast"; // right face button (A)
        public string DismissBet = "rightShoulder"; // R1

        public string OpenItemMenu = "select";      // Select (- on a Switch) - practice item menu

        // Held to zoom the camera in / out (CoreCameraController). The right stick already aims.
        public string CameraZoomIn = "dpad/up";
        public string CameraZoomOut = "dpad/down";

        // Chat (2026-11-10): opens the message builder. Shares Select with the practice-only item menu.
        public string OpenChat = "select";

        // Cycle whose predictions the phone shows (2026-11-10).
        public string ViewPreviousPredictions = "dpad/left";
        public string ViewNextPredictions = "dpad/right";

        /// <summary>Change Keybindings' ENABLE RUMBLE checkbox (gamepad layout only). On by default. Read at runtime through <see cref="GamepadRumble"/>.</summary>
        public bool RumbleEnabled = true;
    }

    /// <summary>
    /// The Audio Settings screen's four sliders (Master, Music, Sound Effects, Voice), each an int 0-10
    /// representing 0%-100% in 10% steps - i.e. the 11 notches from the spec, with the slider's raw
    /// integer value directly being "tens of a percent" (7 == 70%). Master defaults to 3 (30%) and the
    /// other three to 10 (100%), so a fresh install starts at a comfortable overall level.
    ///
    /// <see cref="UISoundEffectsEnabled"/> is the Audio screen's Enable UI Sound Effects checkbox: when
    /// off, every menu/UI click sound (AudioCategory.UISoundEffects) is fully muted regardless of the
    /// sliders. On by default.
    ///
    /// Music/SoundEffects/Voice apply only to sounds explicitly tagged with the matching AudioCategory
    /// when they're played (see AudioVolumeService) - NOT by detecting which folder a clip's source asset
    /// lives in. Unity doesn't retain an AudioClip's original import folder at runtime in a built player,
    /// so there's no API to check "did this come from Assets/Music" the way the spec's wording literally
    /// describes; explicit per-clip tagging at the call site is the closest achievable equivalent, and is
    /// what AudioSettingsController/AudioVolumeService actually implement.
    /// </summary>
    [Serializable]
    public class AudioSettingsData
    {
        public int MasterVolume = 3;
        public int MusicVolume = 10;
        public int SoundEffectsVolume = 10;
        public int VoiceVolume = 10;
        public bool UISoundEffectsEnabled = true;
    }

    /// <summary>
    /// The Graphics Settings screen's four dropdowns (Resolution, Frame Rate, VSync, Windowed Mode).
    /// Stored as concrete values (a width/height pair, a raw fps number, and two bools) rather than raw
    /// dropdown indices, so the saved JSON stays self-describing and stable even if
    /// GraphicsSettingsController's own choice ordering ever changes - see that class for how each
    /// dropdown's index maps to and from these fields. Defaults (1920x1080, 60fps, VSync off, Full Screen)
    /// match the spec's stated defaults exactly.
    ///
    /// FieldOfView (added 2026-10-16) is the in-game camera's vertical field of view in degrees, 60-120 (the
    /// Field of View slider). 80 is the [BB] FreeLook camera's own lens setting. Applied every frame by
    /// CoreCameraController; read it through <see cref="ClampedFieldOfView"/> so an edited or old
    /// settings.json can't push it out of range.
    /// </summary>
    [Serializable]
    public class GraphicsSettingsData
    {
        public const int MinFieldOfView = 60;
        public const int MaxFieldOfView = 120;
        public const int DefaultFieldOfView = 80;

        public int ResolutionWidth = 1920;
        public int ResolutionHeight = 1080;
        public int FrameRate = 60;
        public bool VSyncEnabled = false;
        public bool Fullscreen = true;
        public int FieldOfView = DefaultFieldOfView;

        /// <summary>
        /// MONITOR (2026-11-22): which monitor the game goes on, as its position in the display list (-1 = wherever the
        /// system puts it - nothing chosen) plus its name, so the right one is found again if the order changes.
        /// See GraphicsSettingsService.
        /// </summary>
        public int MonitorIndex = -1;
        public string MonitorName = "";

        /// <summary>
        /// SHADOWS (2026-11-29): off (default) = the flat full-bright look; on = soft-strength, blocky hard shadows that
        /// players and objects cast. Applied by FullBrightMode. The jump shadow blob shows either way.
        /// </summary>
        public bool Shadows = false;

        /// <summary>SHOW FPS (2026-12-11): a small frames-per-second number in the top-right corner, always (FpsCounter). Off by default.</summary>
        public bool ShowFps = false;

        /// <summary>
        /// LEGACY (2026-11-13): Default Zoom moved to Settings > Gameplay (<see cref="GameplaySettingsData.DefaultZoom"/>).
        /// Still read once so an older settings.json's choice carries over, and kept as it was when Graphics is saved.
        /// </summary>
        public int DefaultZoom = GameplaySettingsData.StandardDefaultZoom;

        public int ClampedFieldOfView => FieldOfView <= 0 ? DefaultFieldOfView : Mathf.Clamp(FieldOfView, MinFieldOfView, MaxFieldOfView);
    }

    /// <summary>
    /// The Gameplay Settings screen (Settings > Gameplay, added 2026-10-12). Read at runtime through
    /// <see cref="GameplaySettings"/>.
    ///   - Language: an <see cref="Loc"/> language code ("en", "es", "it", "fr", "de", "pt"). English default.
    ///   - ShowDisplayNames: moved here from Change Profile - off shows other players as "Player 1", ... On screen it's
    ///     Hide Display Names since 2026-12-11 (ticked = this off), so the default (names shown) is unticked.
    ///   - MatureLanguageFilter: bad words in player names show as *** (NameFilter.Mask). On by default.
    ///   - ArachnophobiaMode / ArachnophiliaMode: never both on. Since 2026-12-01 there are no spiders unless a player opts
    ///     in: ArachnophiliaMode shows every player as Arachne on this player's screen only (CharacterCatalog.
    ///     ResolveForViewer); ArachnophobiaMode changes nothing - the game is spider-free either way.
    /// </summary>
    [Serializable]
    public class GameplaySettingsData
    {
        public string Language = Loc.DefaultLanguageCode;
        public bool ShowDisplayNames = true;
        public bool MatureLanguageFilter = true;
        public bool ArachnophobiaMode = false;
        public bool ArachnophiliaMode = false;

        /// <summary>
        /// Glider (2026-11-08): on (the default) = forward tilts you down and back tilts you up, like a plane; off
        /// swaps them. An older save without the field gets the default.
        /// </summary>
        public bool InvertGliderControls = true;

        /// <summary>0 Off, 1 Protanopia, 2 Deuteranopia, 3 Tritanopia (see ColorblindFilter).</summary>
        public int ColorblindMode = 0;

        /// <summary>
        /// Message Builder Chat Only (2026-11-10): off by default. On = this player only finds and joins games whose
        /// host has it on too (so nobody types in their chat), and a game they host is one of those.
        /// </summary>
        public bool MessageBuilderChatOnly = false;

        /// <summary>
        /// Default Zoom (added 2026-10-27 on the Graphics screen, moved here 2026-11-13): where the camera zoom
        /// starts each time the game is launched, as a percentage of CoreCameraController's zoom range - 0 =
        /// closest (3 m), 100 = furthest. 80 is the camera's own default (the camera mode's Camera Distance, 12 m in
        /// [BB] FreeLook). -1 = never saved here: GameplaySettings takes the old Graphics value on load.
        /// </summary>
        public int DefaultZoom = -1;

        public const int MinDefaultZoom = 0;
        public const int MaxDefaultZoom = 100;
        public const int StandardDefaultZoom = 80;

        public int ClampedDefaultZoom => DefaultZoom < 0 ? StandardDefaultZoom : Mathf.Clamp(DefaultZoom, MinDefaultZoom, MaxDefaultZoom);

        /// <summary>
        /// Camera Sensitivity (2026-11-13): a slider position, <see cref="MinCameraSensitivity"/>-<see cref="MaxCameraSensitivity"/>,
        /// with the middle (<see cref="StandardCameraSensitivity"/>) the camera's own speed. Each step is x2^(1/5),
        /// so the ends are x0.25 and x4 (<see cref="CameraSensitivityMultiplier"/>). Mouse and right stick alike.
        /// </summary>
        public int CameraSensitivity = StandardCameraSensitivity;

        public const int MinCameraSensitivity = 0;
        public const int MaxCameraSensitivity = 20;
        public const int StandardCameraSensitivity = 10;

        public int ClampedCameraSensitivity => Mathf.Clamp(CameraSensitivity, MinCameraSensitivity, MaxCameraSensitivity);

        /// <summary>The look speed multiplier for a slider position: x0.25 .. x1 (middle) .. x4.</summary>
        public static float SensitivityMultiplier(int position) =>
            Mathf.Pow(2f, (Mathf.Clamp(position, MinCameraSensitivity, MaxCameraSensitivity) - StandardCameraSensitivity) / 5f);

        public float CameraSensitivityMultiplier => SensitivityMultiplier(CameraSensitivity);

        public GameplaySettingsData Clone() => (GameplaySettingsData)MemberwiseClone();
    }

    [Serializable]
    public class InputBindingsData
    {
        public KeyboardBindings Keyboard = new KeyboardBindings();
        public GamepadBindings Gamepad = new GamepadBindings();
        public AudioSettingsData Audio = new AudioSettingsData();
        public GraphicsSettingsData Graphics = new GraphicsSettingsData();
        public GameplaySettingsData Gameplay = new GameplaySettingsData();

        /// <summary>
        /// Which set of default controls this save was made with. 0 = before 2026-12-09 (a save without the field
        /// reads as 0); <see cref="CurrentControlsVersion"/> after <see cref="MigrateControls"/> has run.
        /// </summary>
        public int ControlsVersion = 0;

        public const int CurrentControlsVersion = 1;

        /// <summary>
        /// New default controls (2026-12-09). A binding still on the OLD default moves to the new default; one the
        /// player changed themselves is kept. Old -> new:
        ///   keyboard: Purchase Multiplier 3 -> 4, Dismiss 4 -> 3 (Toggle Walk G -> Left Shift is the real
        ///             Sprint action, so it follows the input asset unless the player rebound it);
        ///   gamepad:  Interact R1 -> Y, Use Item L2 -> X, Buy Yes Y -> L2, Buy No X -> R2, Dismiss R2 -> R1
        ///             (B jump, A multiplier and L1 parkour were already right).
        /// </summary>
        public void MigrateControls()
        {
            if (ControlsVersion >= CurrentControlsVersion) return;

            if (Keyboard != null)
            {
                if (Keyboard.BetMultiplier == "3") Keyboard.BetMultiplier = "4";
                if (Keyboard.DismissBet == "4") Keyboard.DismissBet = "3";
            }

            if (Gamepad != null)
            {
                if (Gamepad.Interact == "rightShoulder") Gamepad.Interact = "buttonWest";
                if (Gamepad.UseItem == "leftTrigger") Gamepad.UseItem = "buttonNorth";
                if (Gamepad.BetYes == "buttonWest") Gamepad.BetYes = "leftTrigger";
                if (Gamepad.BetNo == "buttonNorth") Gamepad.BetNo = "rightTrigger";
                if (Gamepad.DismissBet == "rightTrigger") Gamepad.DismissBet = "rightShoulder";
            }

            ControlsVersion = CurrentControlsVersion;
        }
    }

    /// <summary>
    /// Loads/saves <see cref="InputBindingsData"/> as JSON at Application.persistentDataPath - the
    /// standard per-player, per-machine location for save/config data that lives outside the Assets folder
    /// (and so outside source control), which is what lets it persist between sessions the way a save file
    /// does. Named settings.json (not keybindings.json - its name for a while, back when this store only
    /// covered the Wager-command bindings below) since every GameFlow settings screen now shares this one
    /// file: the cosmetic Keyboard/Gamepad Wager bindings, the Audio screen's four volume sliders
    /// (<see cref="AudioSettingsData"/>), and the Graphics screen's four dropdowns
    /// (<see cref="GraphicsSettingsData"/>).
    ///
    /// If the file doesn't exist yet (first launch, or it was deleted) or fails to parse for any reason,
    /// Load() falls back to InputBindingsData's own field initializers - see KeyboardBindings and
    /// GamepadBindings above for what those default bindings actually are, and AudioSettingsData/
    /// GraphicsSettingsData for those screens' own defaults.
    ///
    /// The real movement/action commands (as opposed to the cosmetic Wager bindings) are handled by
    /// <see cref="InputBindingOverridesStore"/> below instead, via Unity's own Input System binding-override
    /// mechanism rather than this hand-rolled JSON schema.
    /// </summary>
    public static class InputBindingsStore
    {
        private const string FileName = "settings.json";

        /// <summary>
        /// Raised after settings.json or the input binding overrides are saved - e.g. from Change Keybindings
        /// opened mid-game (Esc > Settings), so anything holding bindings (the player's input, the bet keys,
        /// Interact) picks the new ones up straight away.
        /// </summary>
        public static event Action Saved;

        internal static void RaiseSaved()
        {
            GamepadRumble.Refresh();
            Saved?.Invoke();
        }

        private static string FilePath => Path.Combine(Application.persistentDataPath, FileName);

        public static InputBindingsData Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    InputBindingsData data = JsonUtility.FromJson<InputBindingsData>(json);
                    if (data != null)
                    {
                        // Saved with the old default controls: move the untouched ones to the new defaults. Not
                        // written back here - the next Save (any settings screen) stores the migrated copy.
                        data.MigrateControls();
                        return data;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[InputBindingsStore] Couldn't read {FilePath}, falling back to defaults: {e.Message}");
            }

            var fresh = new InputBindingsData();
            fresh.ControlsVersion = InputBindingsData.CurrentControlsVersion;
            return fresh;
        }

        public static void Save(InputBindingsData data)
        {
            try
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(data, true));
            }
            catch (Exception e)
            {
                Debug.LogError($"[InputBindingsStore] Couldn't write {FilePath}: {e.Message}");
            }
            RaiseSaved();
        }
    }

    /// <summary>
    /// Runtime access to the ENABLE RUMBLE setting for whatever gameplay code adds controller rumble
    /// later - nothing in the project rumbles yet. Route rumble through <see cref="SetMotorSpeeds"/> so
    /// the checkbox is respected automatically. The value is read from settings.json on first use and
    /// re-read after Change Keybindings saves (<see cref="Refresh"/>).
    /// </summary>
    public static class GamepadRumble
    {
        private static bool? s_Enabled;

        public static bool Enabled => s_Enabled ??= InputBindingsStore.Load().Gamepad.RumbleEnabled;

        /// <summary>Re-reads the saved setting, and stops any rumble already running if it's now off.</summary>
        public static void Refresh()
        {
            s_Enabled = null;
            if (!Enabled) Stop();
        }

        /// <summary>Same as Gamepad.current.SetMotorSpeeds, but a no-op while rumble is disabled.</summary>
        public static void SetMotorSpeeds(float lowFrequency, float highFrequency)
        {
            if (!Enabled) return;
            Gamepad.current?.SetMotorSpeeds(lowFrequency, highFrequency);
        }

        public static void Stop()
        {
            Gamepad.current?.ResetHaptics();
        }
    }

    /// <summary>
    /// Persists real Input System binding overrides - the actual rebinds ChangeKeybindingsController
    /// applies to GameplayInputSystem_Actions via InputAction.ApplyBindingOverride for the real
    /// movement/action commands (Forwards/Back/Left/Right/Jump/Run/Grab/OpenMenu on keyboard; Move/Jump/
    /// Run/Grab/OpenMenu on gamepad) - as opposed to the cosmetic Wager-only bindings in
    /// <see cref="InputBindingsStore"/> above.
    ///
    /// Wraps Unity's own InputActionAsset.SaveBindingOverridesAsJson()/LoadBindingOverridesFromJson(),
    /// which already know how to serialize exactly the set of overrides currently applied to an asset (as
    /// opposed to every binding on it) - there's no need for a custom schema here the way
    /// InputBindingsData needed one, since JsonUtility can't serialize Dictionaries and the override data
    /// isn't a simple fixed set of named fields to begin with. Persisted to a separate file from
    /// settings.json so a corrupt/missing one doesn't affect the other.
    /// </summary>
    public static class InputBindingOverridesStore
    {
        private const string FileName = "input-binding-overrides.json";

        private static string FilePath => Path.Combine(Application.persistentDataPath, FileName);

        /// <summary>
        /// Applies whatever overrides were previously saved for <paramref name="asset"/>, if any. Safe to
        /// call even if the file doesn't exist yet (first launch) - the asset is simply left with its
        /// default bindings, same as InputBindingsStore.Load() falling back to defaults.
        /// </summary>
        public static void ApplySavedOverrides(InputActionAsset asset)
        {
            if (asset == null) return;

            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    asset.LoadBindingOverridesFromJson(json);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[InputBindingOverridesStore] Couldn't apply saved overrides from {FilePath}, falling back to defaults: {e.Message}");
            }
        }

        public static void Save(InputActionAsset asset)
        {
            if (asset == null) return;

            try
            {
                string json = asset.SaveBindingOverridesAsJson();
                File.WriteAllText(FilePath, json);
            }
            catch (Exception e)
            {
                Debug.LogError($"[InputBindingOverridesStore] Couldn't write {FilePath}: {e.Message}");
            }
            InputBindingsStore.RaiseSaved();
        }
    }
}
