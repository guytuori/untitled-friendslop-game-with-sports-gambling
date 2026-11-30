using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The game's lighting look, enforced at runtime on every scene load (initial load and any additive/scene-switch
    /// load after it, so procedurally-loaded maps are covered too) without editing any scene file. (The main gameplay
    /// scene - "Core.unity" - is too large to open/edit outside the Unity Editor, so this can't be done by changing its
    /// RenderSettings/Light values directly.)
    ///
    /// Always:
    /// - Ambient lighting is flat, full-intensity white, so surfaces never rely on baked/GI ambient to look lit. This is
    ///   also what keeps shaded places from going pitch black when shadows are on (the template's sewers did: its
    ///   ambient was low, so anything the sun couldn't reach got nothing).
    /// - Reflection probe intensity is zeroed, so reflective materials don't pick up dark/baked reflections.
    ///
    /// SHADOWS (Settings > Graphics > SHADOWS, 2026-11-29; GraphicsSettingsData.Shadows):
    /// - Off (the default - the flat, fully-lit look the game has had since this was added): no Light casts shadows.
    /// - On: every Light casts HARD shadows at <see cref="ShadowStrength"/> - only that much of the sun is blocked, so a
    ///   shaded spot is darker but still clearly visible (it keeps the ambient light, plus the rest of the sun).
    ///   Players and objects cast them. The look is deliberately blocky, set on the pipeline asset (PC_RPAsset): main
    ///   light shadows supported, 1024 shadow map, 1 cascade, 60 m shadow distance, soft shadows off.
    /// Switching it in the settings screen applies at once (GraphicsSettingsService.OnSettingsChanged).
    ///
    /// The jump shadow (JumpShadow, the blob under a player in the air) is separate and always on, shadows or not -
    /// it's the gameplay cue for where you'll land.
    ///
    /// SSAO stays disabled in PC_Renderer.asset.
    /// </summary>
    public static class FullBrightMode
    {
        /// <summary>Flip to false (or delete this file) to stop overriding lighting and go back to however the scene was authored.</summary>
        private const bool Enabled = true;

        /// <summary>Shadows on: how much of the sun a shadow blocks (0 = none, 1 = all - then shade gets the ambient only).</summary>
        public const float ShadowStrength = 0.6f;

        private static bool s_ListenerRegistered;

        /// <summary>True when the player has shadows turned on (Settings > Graphics).</summary>
        public static bool ShadowsOn => GraphicsSettingsService.Current != null && GraphicsSettingsService.Current.Shadows;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void OnFirstSceneLoaded()
        {
            if (!Enabled) return;

            Apply();

            if (!s_ListenerRegistered)
            {
                SceneManager.sceneLoaded += (scene, mode) => Apply();
                GraphicsSettingsService.OnSettingsChanged += Apply; // SHADOWS changed in the settings screen
                s_ListenerRegistered = true;
            }
        }

        private static void Apply()
        {
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.white;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.reflectionIntensity = 0f;

            bool shadows = ShadowsOn;
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                light.shadows = shadows ? LightShadows.Hard : LightShadows.None;
                if (shadows) light.shadowStrength = ShadowStrength;
            }
        }
    }
}
