using UnityEngine;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Join Game menu, reached from the main menu (reworked 2026-12-08, replacing Public / Private and the
    /// JoinPublic presets screen):
    ///   - Quick Join: straight into the public game that has been open the longest and isn't full (no filter
    ///     beyond Settings > Gameplay > Message Builder Chat Only - see FusionSessionService.QuickMatchAsync),
    ///     then the pre-match lobby. If there isn't one it says so here rather than hosting.
    ///   - Enter Room Code: join a game by its code (JoinPrivateController).
    ///   - Browse Games: the Game Browser (GameBrowserController) listing every public game, open longest first,
    ///     with Filter Results to narrow it down.
    ///   - Back (B/Esc too).
    /// Same look as the Settings menu. A single vertical column, so UI Toolkit's own Up/Down navigation is
    /// enough here, same as MainMenu and Settings. Input is ignored while Quick Join is connecting.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class JoinGameController : MonoBehaviour
    {
        [Tooltip("Same logo as the other GameFlow screens.")]
        [SerializeField] private Texture2D titleImage;

        [SerializeField] private string privateSceneName = "JoinPrivate";
        [SerializeField] private string gameBrowserSceneName = "GameBrowser";

        [Tooltip("Scene to load once Quick Join has joined a game.")]
        [SerializeField] private string gameLobbySceneName = "GameLobby";

        [Tooltip("Scene to load when Back (or B/Esc) is pressed.")]
        [SerializeField] private string backSceneName = "MainMenu";

        [SerializeField] private AudioClip selectSound;
        [SerializeField] private AudioClip cancelSound;

        private Label m_StatusLabel;
        private bool m_Busy;

        private void Awake()
        {
            GamepadUIBindingFix.Apply();

            VisualElement root = GetComponent<UIDocument>().rootVisualElement;
            MenuUI.SetupRoot(root);
            MenuUI.AddFullLogo(root, titleImage);

            VisualElement column = MenuUI.AddBottomRightColumn(root);
            Button quickJoinButton = MenuUI.MakeButton("Quick Join", OnQuickJoin, selectSound);
            column.Add(quickJoinButton);
            column.Add(MenuUI.MakeButton("Enter Room Code", OnEnterRoomCode, selectSound));
            column.Add(MenuUI.MakeButton("Browse Games", OnBrowseGames, selectSound));
            column.Add(MenuUI.MakeButton("Back", OnBack, cancelSound));

            m_StatusLabel = new Label("");
            m_StatusLabel.style.position = Position.Absolute;
            m_StatusLabel.style.right = 260;
            m_StatusLabel.style.bottom = 52;
            m_StatusLabel.style.color = new Color(0.9f, 0.9f, 0.9f);
            m_StatusLabel.style.fontSize = 16;
            root.Add(m_StatusLabel);

            MenuUI.RegisterCancelAsBack(root, cancelSound, OnBack);
            MenuUI.FocusFirst(quickJoinButton);
        }

        private async void OnQuickJoin()
        {
            if (m_Busy) return;
            m_Busy = true;
            m_StatusLabel.text = "Finding a game...";

            string error = await FusionSessionService.Instance.QuickMatchAsync(new GameSearchFilter());
            if (this == null) return; // screen closed meanwhile

            if (error == null)
            {
                MenuTransition.LoadScene(gameLobbySceneName);
                return;
            }

            m_Busy = false;
            m_StatusLabel.text = error;
        }

        private void OnEnterRoomCode()
        {
            if (m_Busy) return;
            MenuTransition.LoadScene(privateSceneName);
        }

        /// <summary>Every public game: the browser starts unfiltered each time it's opened from here.</summary>
        private void OnBrowseGames()
        {
            if (m_Busy) return;
            GameSearch.CurrentFilter = new GameSearchFilter();
            GameSearch.RestoreBrowserResults = false;
            GameSearch.BrowserResults = null;
            GameSearch.BrowserFocusedRow = -1;
            MenuTransition.LoadScene(gameBrowserSceneName);
        }

        private void OnBack()
        {
            if (m_Busy) return;
            MenuTransition.LoadScene(backSceneName);
        }
    }
}
