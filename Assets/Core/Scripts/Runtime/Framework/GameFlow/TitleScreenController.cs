using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Second screen in the boot flow: the "Parkour Parlay Title Screen" logo image over the
    /// "Parkour Parlay Title Screen Background" image, with a "Press Any Key/Button" prompt at the
    /// bottom that flashes on and off, on top of both images. Advances on any key, mouse click, or
    /// gamepad button - the same AnyInputPressed() check as SplashScreenController, not just
    /// Enter/Start - since players reflexively hit whatever their own "confirm" button is out of
    /// muscle memory rather than specifically Start.
    ///
    /// Built in code against this GameObject's UIDocument the same way SplashScreenController is. The
    /// two images live alongside this scene at Assets/Core/Scenes/TitleScreen/ and are wired up on
    /// <see cref="backgroundImage"/> and <see cref="titleImage"/> in the Inspector - paint order there
    /// is background first, then title, then the prompt, so each layers on top of the last.
    ///
    /// A small copyright line sits in the bottom-left corner: "©2026-" followed by the current year,
    /// read from the system clock at runtime (so it reads "©2026-2026" until 2027, deliberately).
    ///
    /// TITLE VOICE (2026-11-30): the announcer's "Parkour Predictions!" (Assets/Core/Audio/Voice/
    /// parkour_predictions_title.mp3) plays as the title song starts (once MusicPlayer reports it's playing, at most
    /// <see cref="TitleVoiceWaitSeconds"/> later), at the Voice volume, from an AudioSource on this screen - so it
    /// fades with the screen when the player moves on and stops when the scene unloads, like the music does.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class TitleScreenController : MonoBehaviour
    {
        [Tooltip("Bottom layer - fills the screen behind everything else.")]
        [SerializeField] private Texture2D backgroundImage;

        [Tooltip("Sits on top of the background image, below the prompt text.")]
        [SerializeField] private Texture2D titleImage;

        [SerializeField] private string promptText = "Press Any Key/Button";
        [SerializeField] private string nextSceneName = "MainMenu";
        [SerializeField] private float promptFlashInterval = 0.5f;
        [SerializeField] private float fadeDuration = 0.4f;

        [Tooltip("First year of the copyright range; the end year is always the current year.")]
        [SerializeField] private int copyrightStartYear = 2026;

        private VisualElement m_Root;
        private VisualElement m_Title;
        private Label m_Prompt;
        private bool m_PromptVisible = true;
        private bool m_Advancing;

        private const string TitleVoiceId = "parkour_predictions_title";
        private const float TitleVoiceWaitSeconds = 3f;
        private AudioSource m_Voice;
        private float m_VoiceVolume;

        private void Awake()
        {
            m_Root = GetComponent<UIDocument>().rootVisualElement;
            BuildUI(m_Root);
        }

        private void OnEnable()
        {
            StartCoroutine(FlashPrompt());
            StartCoroutine(PlayTitleVoice());
        }

        /// <summary>The title voice line, started with the title song (see the class summary).</summary>
        private IEnumerator PlayTitleVoice()
        {
            AudioClip clip = VoiceCatalog.Get(TitleVoiceId);
            if (clip == null) yield break;
            if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();

            // Wait for the title song to actually start (it may still be loading), or give up waiting.
            float giveUp = Time.unscaledTime + TitleVoiceWaitSeconds;
            while (Time.unscaledTime < giveUp && !MusicPlayer.TryGetProgress(out _, out _)) yield return null;
            while (clip.loadState == AudioDataLoadState.Loading) yield return null;
            if (m_Advancing || clip.loadState != AudioDataLoadState.Loaded) yield break;

            m_Voice = gameObject.AddComponent<AudioSource>();
            m_Voice.playOnAwake = false;
            m_Voice.spatialBlend = 0f;
            m_Voice.clip = clip;
            m_VoiceVolume = AudioVolumeService.GetMultiplier(AudioCategory.Voice);
            m_Voice.volume = m_VoiceVolume;
            m_Voice.Play();
        }

        private void BuildUI(VisualElement root)
        {
            root.style.flexGrow = 1;
            // Fallback letterbox color only - shows if the background image's aspect ratio doesn't
            // exactly match the panel's, not a substitute for the background image itself.
            root.style.backgroundColor = Color.black;
            root.style.justifyContent = Justify.Center;
            root.style.alignItems = Align.Center;

            if (backgroundImage != null)
            {
                var background = new Image { image = backgroundImage, scaleMode = ScaleMode.ScaleAndCrop };
                background.style.position = Position.Absolute;
                background.style.left = 0;
                background.style.top = 0;
                background.style.right = 0;
                background.style.bottom = 0;
                root.Add(background);
            }

            if (titleImage != null)
            {
                var title = new Image { image = titleImage, scaleMode = ScaleMode.ScaleToFit };
                // The logo PNG is 1920x1080 - the same 16:9 aspect ratio as the panel itself - so
                // ScaleToFit only renders at the box's full width/height when both percentages match;
                // otherwise whichever dimension is tighter wins and the other shrinks to keep aspect.
                // Using the same percentage for both dimensions makes the rendered size equal to that
                // percentage exactly - 99% is what looked best on screen.
                title.style.maxWidth = Length.Percent(99);
                title.style.maxHeight = Length.Percent(99);
                title.style.width = Length.Percent(99);
                title.style.height = Length.Percent(99);
                root.Add(title);
                m_Title = title;
            }

            m_Prompt = new Label(promptText);
            m_Prompt.style.color = Color.white;
            m_Prompt.style.fontSize = 18;
            m_Prompt.style.position = Position.Absolute;
            m_Prompt.style.bottom = 60;
            root.Add(m_Prompt);

            var copyright = new Label($"\u00A9{copyrightStartYear}-{System.DateTime.Now.Year}");
            copyright.style.color = new Color(0.85f, 0.85f, 0.85f);
            copyright.style.fontSize = 12;
            copyright.style.position = Position.Absolute;
            copyright.style.left = 16;
            copyright.style.bottom = 12;
            root.Add(copyright);
        }

        /// <summary>Toggles the prompt label's visibility on a fixed interval - a flat "flash" rather than a fade.</summary>
        private IEnumerator FlashPrompt()
        {
            var wait = new WaitForSeconds(promptFlashInterval);
            while (true)
            {
                yield return wait;
                m_PromptVisible = !m_PromptVisible;
                m_Prompt.style.visibility = m_PromptVisible ? Visibility.Visible : Visibility.Hidden;
            }
        }

        private void Update()
        {
            if (m_Advancing) return;

            if (AnyInputPressed())
            {
                m_Advancing = true;
                StopAllCoroutines(); // stop the prompt flash too - it doesn't matter mid-fade
                StartCoroutine(FadeAndLoad());
            }
        }

        /// <summary>
        /// Same any-key/any-button check as SplashScreenController.AnyInputPressed() - polled directly
        /// against the new Input System's devices rather than the legacy Input.anyKeyDown, since this
        /// project's Active Input Handling is set to the new system only.
        /// </summary>
        private static bool AnyInputPressed()
        {
            if (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame) return true;

            if (Mouse.current != null &&
                (Mouse.current.leftButton.wasPressedThisFrame || Mouse.current.rightButton.wasPressedThisFrame))
            {
                return true;
            }

            Gamepad pad = Gamepad.current;
            if (pad != null &&
                (pad.buttonSouth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame ||
                 pad.buttonNorth.wasPressedThisFrame || pad.buttonWest.wasPressedThisFrame ||
                 pad.startButton.wasPressedThisFrame || pad.selectButton.wasPressedThisFrame))
            {
                return true;
            }

            return false;
        }

        private IEnumerator FadeAndLoad()
        {
            float t = 0f;
            while (t < fadeDuration)
            {
                t += Time.deltaTime;
                // Everything but the logo fades: Main Menu shows the same logo in the same place, so it just
                // stays up across the change (MenuTransition picks it up there without a fade).
                float opacity = 1f - Mathf.Clamp01(t / fadeDuration);
                if (m_Voice != null) m_Voice.volume = m_VoiceVolume * opacity; // the title voice fades out with the screen
                foreach (VisualElement child in m_Root.Children())
                {
                    if (child != m_Title) child.style.opacity = opacity;
                }
                yield return null;
            }

            if (m_Voice != null) m_Voice.Stop();
            SceneManager.LoadScene(nextSceneName);
        }
    }
}
