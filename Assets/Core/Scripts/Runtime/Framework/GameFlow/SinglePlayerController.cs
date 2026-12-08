using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Single Player menu, reached from the main menu: Change Profile (see ChangeProfileController),
    /// How To Play, Practice Map, Practice Challenges, and Back. Same look as the Join Game menu - full
    /// logo with the buttons in the bottom-right corner. B/Esc also goes back to the main menu. A single
    /// vertical column, so UI Toolkit's own Up/Down navigation is enough here.
    ///
    /// PRACTICE MAP opens a popup over this screen with the same 2x5 map grid as Host Game / Find Games
    /// (<see cref="maps"/> - thumbnails, names and flavor text): pick a map and Start (A/Enter, the Start
    /// button, or double-click a map) to play it alone with no time limit (see <see cref="PracticeMode"/>).
    /// B/Esc or Back closes the popup. Random picks one of the other maps.
    ///
    /// PRACTICE CHALLENGES opens the <see cref="ChallengePicker"/> list over this screen: pick a challenge and
    /// Start to play just that challenge, in the Practice16 / Practice32 map (see <see cref="PracticeMode"/>).
    ///
    /// SOUND TEST (under Practice Challenges) opens the <see cref="SoundTest"/> popup: listen to any of the game's
    /// songs. UI sounds and other music are muted while it's open (see that class).
    ///
    /// CREDITS (under Sound Test, 2026-10-30) loads the Credits scene (<see cref="CreditsController"/>); coming back
    /// from it focuses the Credits button.
    ///
    /// HOW TO PLAY (2026-11-03) loads the How To Play slideshow (<see cref="HowToPlayController"/>); coming back from it
    /// focuses the How To Play button.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class SinglePlayerController : MonoBehaviour
    {
        [Tooltip("Same logo as the other GameFlow screens.")]
        [SerializeField] private Texture2D titleImage;

        [Tooltip("Scene to load when Change Profile is clicked.")]
        [SerializeField] private string changeProfileSceneName = "ChangeProfile";

        [Tooltip("The Credits scene (the Credits button, under Sound Test).")]
        [SerializeField] private string creditsSceneName = "Credits";

        [Tooltip("The How To Play slideshow (the How To Play button).")]
        [SerializeField] private string howToPlaySceneName = "HowToPlay";

        [Tooltip("Scene to load when Back (or B/Esc) is pressed.")]
        [SerializeField] private string backSceneName = "MainMenu";

        [Tooltip("Practice Map's map grid, in grid order (5 per row) - same entries as the Host Game screen's map list. " +
                 "Map Prefab is what gets played (file name in Assets/Core/Prefabs/Maps); leave it empty on Random.")]
        [SerializeField] private HostGameController.MapEntry[] maps;

        [SerializeField] private AudioClip selectSound;
        [SerializeField] private AudioClip cancelSound;

        private const int MapColumns = 5;
        private const float ThumbnailWidth = 128f;
        private const float ThumbnailHeight = 72f;
        private static readonly Color SelectedBorder = new Color(1f, 0.85f, 0.2f);
        private static readonly Color SelectedBorderUnfocused = new Color(0.75f, 0.75f, 0.75f);
        private static readonly Color ErrorColor = new Color(1f, 0.55f, 0.45f);

        /// <summary>The map last picked for practice, so the popup reopens on it.</summary>
        private static int s_LastPracticeMap;
        private static bool s_PopulateChallenges; // Practice Map's "Populate Challenges" box: off until ticked, then remembered

        /// <summary>A challenge to start as soon as this screen opens (Retry / Change Challenge in a practice run).</summary>
        private static string s_QueuedChallengeId;

        /// <summary>
        /// Practice Challenges' Retry / Change Challenge: the next time the Single Player screen opens, it starts
        /// a practice run of <paramref name="challengeId"/> straight away (the list shows "Starting practice...").
        /// </summary>
        public static void QueuePracticeChallenge(string challengeId) => s_QueuedChallengeId = challengeId;

        private VisualElement m_Column;
        private Button m_PracticeButton;
        private Button m_ChallengesButton;
        private ChallengePicker m_ChallengePicker;
        private Button m_SoundTestButton;
        private SoundTest m_SoundTest;

        private VisualElement m_Popup;
        private VisualElement m_Grid;
        private readonly List<Image> m_Cells = new List<Image>();
        private Label m_MapNameLabel;
        private Label m_FlavorLabel;
        private Label m_StatusLabel;
        private Button m_StartButton;
        private Button m_PopupBackButton;
        private Toggle m_PopulateToggle;
        private int m_Selected;
        private bool m_Starting;

        /// <summary>
        /// The map under the cursor has been chosen (2026-12-07, like the Find Games filter's map grid): clicked, or A / Enter
        /// on the grid. Until then every thumbnail is at full brightness and only the border shows the cursor; once chosen
        /// the others gray out and the announcer says its name. Moving the cursor un-chooses it again.
        /// </summary>
        private bool m_Chosen;

        private int MapCount => maps != null ? maps.Length : 0;
        private bool PopupOpen => m_Popup != null && m_Popup.style.display == DisplayStyle.Flex;

        private void Awake()
        {
            GamepadUIBindingFix.Apply();

            VisualElement root = GetComponent<UIDocument>().rootVisualElement;
            MenuUI.SetupRoot(root);
            MenuUI.AddFullLogo(root, titleImage);

            m_Column = MenuUI.AddBottomRightColumn(root);
            Button changeProfileButton = MenuUI.MakeButton("Change Profile", () => MenuTransition.LoadScene(changeProfileSceneName), selectSound);
            m_Column.Add(changeProfileButton);
            Button howToPlayButton = MenuUI.MakeButton("How To Play", () => MenuTransition.LoadScene(howToPlaySceneName), selectSound);
            m_Column.Add(howToPlayButton);
            m_PracticeButton = MenuUI.MakeButton("Practice Map", OpenPracticePopup, selectSound);
            m_Column.Add(m_PracticeButton);
            m_ChallengesButton = MenuUI.MakeButton("Practice Challenges", OpenChallengePicker, selectSound);
            m_Column.Add(m_ChallengesButton);
            m_SoundTestButton = MenuUI.MakeButton("Sound Test", OpenSoundTest, selectSound);
            m_Column.Add(m_SoundTestButton);
            Button creditsButton = MenuUI.MakeButton("Credits", () => MenuTransition.LoadScene(creditsSceneName), selectSound);
            m_Column.Add(creditsButton);
            m_Column.Add(MenuUI.MakeButton("Back", OnBack, cancelSound));

            BuildPracticePopup(root);
            m_ChallengePicker = new ChallengePicker(root, selectSound, cancelSound, StartChallengePractice, CloseChallengePicker);
            m_SoundTest = new SoundTest(root, CloseSoundTest);

            MenuUI.RegisterCancelAsBack(root, cancelSound, OnBack);
            // Back from the credits / How To Play: focus that button, otherwise the first one.
            MenuUI.FocusFirst(CreditsController.ReturningToMenu ? creditsButton
                : HowToPlayController.ReturningToMenu ? howToPlayButton
                : changeProfileButton);
            CreditsController.ReturningToMenu = false;
            HowToPlayController.ReturningToMenu = false;

            StartQueuedChallenge();
        }

        /// <summary>Back from a practice run's Retry / Change Challenge: start the queued challenge now.</summary>
        private void StartQueuedChallenge()
        {
            string id = s_QueuedChallengeId;
            s_QueuedChallengeId = null;
            if (string.IsNullOrEmpty(id)) return;

            ChallengeCatalog catalog = ChallengeCatalog.Load();
            ChallengeCatalog.Entry entry = catalog != null ? catalog.Get(catalog.IndexOf(id)) : null;
            if (entry == null) return;

            OpenChallengePicker();
            m_ChallengePicker.Open(id);
            StartChallengePractice(entry);
        }

        /// <summary>B/Esc or Back: closes the practice popup or challenge list if one is open, otherwise back to the main menu.</summary>
        private void OnBack()
        {
            if (m_SoundTest != null && m_SoundTest.IsOpen)
            {
                CloseSoundTest();
                return;
            }
            if (m_ChallengePicker != null && m_ChallengePicker.IsOpen)
            {
                CloseChallengePicker();
                return;
            }
            if (PopupOpen)
            {
                ClosePracticePopup();
                return;
            }
            MenuTransition.LoadScene(backSceneName);
        }

        // =====================================================================================
        // Sound Test
        // =====================================================================================

        private void OpenSoundTest()
        {
            m_Column.SetEnabled(false); // the menu behind the popup can't be reached
            m_SoundTest.Open();
        }

        private void CloseSoundTest()
        {
            m_SoundTest.Close();
            m_Column.SetEnabled(true);
            MenuUI.FocusFirst(m_SoundTestButton);
        }

        private void OnDestroy()
        {
            // Never leave UI sounds muted behind us (e.g. the scene changing while the popup is up).
            if (m_SoundTest != null && m_SoundTest.IsOpen) m_SoundTest.Close();
            AudioVolumeService.UISoundsMuted = false;
        }

        // =====================================================================================
        // Practice Challenges list
        // =====================================================================================

        private bool m_StartingChallenge;

        private void OpenChallengePicker()
        {
            m_StartingChallenge = false;
            m_Column.SetEnabled(false); // the menu behind the list can't be reached
            m_ChallengePicker.Open();
        }

        private void CloseChallengePicker()
        {
            if (m_StartingChallenge) return; // can't back out while the session is starting
            m_ChallengePicker.Close();
            m_Column.SetEnabled(true);
            MenuUI.FocusFirst(m_ChallengesButton);
        }

        private async void StartChallengePractice(ChallengeCatalog.Entry entry)
        {
            if (m_StartingChallenge || entry == null) return;
            m_StartingChallenge = true;
            m_ChallengePicker.SetBusy(true, "Starting practice...");

            ChallengeCatalog catalog = ChallengeCatalog.Load();
            string name = catalog != null ? catalog.DisplayName(entry) : entry.id;
            string error = await FusionSessionService.Instance.StartPracticeAsync(PracticeMode.MapForSize(entry.size), name, entry.id);
            if (this == null) return; // the gameplay scene has already replaced this one

            if (error != null)
            {
                m_StartingChallenge = false;
                m_ChallengePicker.ShowError(error);
            }
            // On success Fusion loads the gameplay scene.
        }

        // =====================================================================================
        // Practice Map popup
        // =====================================================================================

        private void BuildPracticePopup(VisualElement root)
        {
            m_Popup = new VisualElement();
            m_Popup.style.position = Position.Absolute;
            m_Popup.style.left = 0;
            m_Popup.style.right = 0;
            m_Popup.style.top = 0;
            m_Popup.style.bottom = 0;
            m_Popup.style.backgroundColor = new Color(0f, 0f, 0f, 0.8f);
            m_Popup.style.justifyContent = Justify.Center;
            m_Popup.style.alignItems = Align.Center;
            m_Popup.style.display = DisplayStyle.None;
            root.Add(m_Popup);

            var panel = new VisualElement();
            panel.style.backgroundColor = new Color(0.09f, 0.09f, 0.09f);
            SetBorder(panel, 2f, new Color(0.35f, 0.35f, 0.35f));
            panel.style.borderTopLeftRadius = 8;
            panel.style.borderTopRightRadius = 8;
            panel.style.borderBottomLeftRadius = 8;
            panel.style.borderBottomRightRadius = 8;
            panel.style.paddingLeft = 24;
            panel.style.paddingRight = 24;
            panel.style.paddingTop = 18;
            panel.style.paddingBottom = 18;
            panel.style.alignItems = Align.Center;
            m_Popup.Add(panel);

            var title = new Label("PRACTICE MAP");
            title.style.fontSize = 26;
            title.style.color = Color.white;
            title.style.marginBottom = 4;
            panel.Add(title);

            var subtitle = new Label("Run the map on your own - no time limit, no predictions. Pickups still score.");
            subtitle.style.fontSize = 14;
            subtitle.style.color = new Color(0.7f, 0.7f, 0.7f);
            subtitle.style.marginBottom = 12;
            panel.Add(subtitle);

            // The grid: explicit rows of MapColumns cells (same reason as Host Game - wrapping depends on exact widths).
            m_Grid = new VisualElement { focusable = true };
            m_Grid.style.flexDirection = FlexDirection.Column;
            m_Grid.style.paddingLeft = 4;
            m_Grid.style.paddingRight = 4;
            m_Grid.style.paddingTop = 4;
            m_Grid.style.paddingBottom = 4;
            panel.Add(m_Grid);

            VisualElement gridRow = null;
            for (int i = 0; i < MapCount; i++)
            {
                if (i % MapColumns == 0)
                {
                    gridRow = new VisualElement();
                    gridRow.style.flexDirection = FlexDirection.Row;
                    m_Grid.Add(gridRow);
                }

                int index = i;
                var cell = new Image { image = maps[i].thumbnail, scaleMode = ScaleMode.ScaleToFit };
                cell.style.width = ThumbnailWidth;
                cell.style.height = ThumbnailHeight;
                cell.style.flexShrink = 0;
                cell.style.marginLeft = 4;
                cell.style.marginRight = 4;
                cell.style.marginTop = 4;
                cell.style.marginBottom = 4;
                SetBorder(cell, 3f, Color.clear);
                cell.RegisterCallback<ClickEvent>(evt =>
                {
                    if (m_Starting) return;
                    if (index != m_Selected || !m_Chosen)
                    {
                        Select(index);
                        Choose(); // clicking a map chooses it: the announcer says its name
                    }
                    if (evt.clickCount >= 2) StartPractice(); // the second click of a double-click: no second sound
                });
                gridRow.Add(cell);
                m_Cells.Add(cell);
            }

            m_MapNameLabel = new Label("");
            m_MapNameLabel.style.fontSize = 22;
            m_MapNameLabel.style.color = Color.white;
            m_MapNameLabel.style.marginTop = 10;
            m_MapNameLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            MenuUI.FixTextBox(m_MapNameLabel, MapColumns * (ThumbnailWidth + 14f), 1); // fixed size (2026-11-15)
            panel.Add(m_MapNameLabel);

            m_FlavorLabel = new Label("");
            m_FlavorLabel.style.fontSize = 15;
            m_FlavorLabel.style.color = new Color(0.8f, 0.8f, 0.8f);
            m_FlavorLabel.style.whiteSpace = WhiteSpace.Normal;
            m_FlavorLabel.style.maxWidth = MapColumns * (ThumbnailWidth + 14f);
            m_FlavorLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            // Fixed height, so a map with longer or shorter flavor text doesn't move the rows below.
            m_FlavorLabel.style.height = HostGameController.FlavorTextHeight;
            m_FlavorLabel.style.flexShrink = 0;
            panel.Add(m_FlavorLabel);

            BuildPopulateRow(panel);

            m_StatusLabel = new Label("");
            m_StatusLabel.style.fontSize = 15;
            m_StatusLabel.style.color = ErrorColor;
            m_StatusLabel.style.minHeight = 22;
            m_StatusLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            panel.Add(m_StatusLabel);

            var buttons = new VisualElement();
            buttons.style.flexDirection = FlexDirection.Row;
            buttons.style.marginTop = 4;
            panel.Add(buttons);

            // Start plays select.mp3 (2026-12-07): the map's name was already said when it was clicked, and saying it again
            // on Start doubled it. (A / Enter or a double-click on the grid still says it once, as it starts.)
            m_StartButton = MenuUI.MakeButton("Start", () =>
            {
                if (!m_Starting) MenuUI.PlaySound(selectSound);
                StartPractice();
            }, null, 180f);
            m_StartButton.style.marginRight = 12;
            buttons.Add(m_StartButton);
            m_PopupBackButton = MenuUI.MakeButton("Back", ClosePracticePopup, cancelSound, 180f);
            buttons.Add(m_PopupBackButton);

            // Grid: arrows / stick move the selection; A/Enter chooses the map, again starts it; down from the bottom row goes to the
            // Populate Challenges box, and down from that to Start.
            m_Grid.RegisterCallback<NavigationMoveEvent>(OnGridMove, TrickleDown.TrickleDown);
            // A / Enter on the grid: the first press chooses the map (its name), a second one starts it (select.mp3).
            m_Grid.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                evt.StopPropagation();
                if (m_Starting) return;
                if (!m_Chosen)
                {
                    Choose();
                    return;
                }
                MenuUI.PlaySound(selectSound);
                StartPractice();
            }, TrickleDown.TrickleDown);
            m_Grid.RegisterCallback<FocusInEvent>(_ => RefreshCells());
            m_Grid.RegisterCallback<FocusOutEvent>(_ => RefreshCells());

            // Up from either button goes back to the Populate Challenges box.
            foreach (Button b in new[] { m_StartButton, m_PopupBackButton })
            {
                b.RegisterCallback<NavigationMoveEvent>(evt =>
                {
                    if (evt.direction != NavigationMoveEvent.Direction.Up) return;
                    evt.StopPropagation();
                    evt.PreventDefault();
                    m_PopulateToggle.Focus();
                }, TrickleDown.TrickleDown);
            }
        }

        /// <summary>
        /// "Populate Challenges" (added 2026-11-03): off by default; ticked, the practice map's holes get real
        /// challenges, picked as in a match, and they score as normal (see PracticeMode.PopulatedChallenges).
        /// </summary>
        private void BuildPopulateRow(VisualElement panel)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.justifyContent = Justify.Center;
            row.style.marginTop = 4;
            panel.Add(row);

            var label = new Label("Populate Challenges");
            label.style.fontSize = 17;
            label.style.color = Color.white;
            label.style.marginRight = 10;
            label.RegisterCallback<ClickEvent>(_ =>
            {
                if (m_Starting) return;
                m_PopulateToggle.value = !m_PopulateToggle.value;
                MenuUI.PlaySound(selectSound);
            });
            row.Add(label);

            m_PopulateToggle = new Toggle();
            m_PopulateToggle.SetValueWithoutNotify(s_PopulateChallenges);
            m_PopulateToggle.style.marginTop = 4;
            m_PopulateToggle.style.marginBottom = 4;
            m_PopulateToggle.style.paddingLeft = 6;
            m_PopulateToggle.style.paddingRight = 6;
            m_PopulateToggle.RegisterValueChangedCallback(evt => s_PopulateChallenges = evt.newValue);

            SetToggleFocused(false);
            m_PopulateToggle.RegisterCallback<FocusInEvent>(_ => SetToggleFocused(true));
            m_PopulateToggle.RegisterCallback<FocusOutEvent>(_ => SetToggleFocused(false));

            // A / Enter toggles it (the Toggle's own Submit action prevented, so it can't double-toggle).
            m_PopulateToggle.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                evt.PreventDefault();
                evt.StopPropagation();
                if (m_Starting) return;
                m_PopulateToggle.value = !m_PopulateToggle.value;
                MenuUI.PlaySound(selectSound);
            }, TrickleDown.TrickleDown);

            // Up goes back to the grid, down to Start.
            m_PopulateToggle.RegisterCallback<NavigationMoveEvent>(evt =>
            {
                if (evt.direction == NavigationMoveEvent.Direction.Up)
                {
                    evt.StopPropagation();
                    evt.PreventDefault();
                    m_Grid.Focus();
                }
                else if (evt.direction == NavigationMoveEvent.Direction.Down)
                {
                    evt.StopPropagation();
                    evt.PreventDefault();
                    MenuUI.FocusFirst(m_StartButton);
                }
            }, TrickleDown.TrickleDown);

            row.Add(m_PopulateToggle);
        }

        private void SetToggleFocused(bool focused)
        {
            m_PopulateToggle.style.backgroundColor = focused ? new Color(0.92f, 0.92f, 0.92f) : new Color(0.12f, 0.12f, 0.12f);
        }

        private void OpenPracticePopup()
        {
            if (MapCount == 0)
            {
                Debug.LogWarning("[SinglePlayer] Practice Map has no maps - fill in the Maps list on SinglePlayerController (SinglePlayer scene).", this);
                return;
            }

            m_Starting = false;
            m_StatusLabel.text = "";
            SetPopupInteractable(true);
            m_Column.SetEnabled(false); // the menu behind the popup can't be reached
            m_Popup.style.display = DisplayStyle.Flex;
            m_Chosen = false; // the cursor starts on the last map played, nothing chosen yet
            Select(Mathf.Clamp(s_LastPracticeMap, 0, MapCount - 1));
            m_Grid.Focus();
        }

        private void ClosePracticePopup()
        {
            if (m_Starting) return; // can't back out while the session is starting
            m_Popup.style.display = DisplayStyle.None;
            m_Column.SetEnabled(true);
            MenuUI.FocusFirst(m_PracticeButton);
        }

        private void OnGridMove(NavigationMoveEvent evt)
        {
            evt.StopPropagation();
            evt.PreventDefault();
            if (m_Starting || MapCount == 0) return;

            int row = m_Selected / MapColumns;
            int col = m_Selected % MapColumns;
            int lastRow = (MapCount - 1) / MapColumns;

            switch (evt.direction)
            {
                case NavigationMoveEvent.Direction.Left: col = Mathf.Max(0, col - 1); break;
                case NavigationMoveEvent.Direction.Right: col = Mathf.Min(MapColumns - 1, col + 1); break;
                case NavigationMoveEvent.Direction.Up: row = Mathf.Max(0, row - 1); break;
                case NavigationMoveEvent.Direction.Down:
                    if (row >= lastRow)
                    {
                        m_PopulateToggle.Focus();
                        return;
                    }
                    row++;
                    break;
                default: return;
            }

            int next = Mathf.Min(row * MapColumns + col, MapCount - 1);
            if (next != m_Selected)
            {
                m_Chosen = false; // moving on un-chooses
                Select(next);
                MenuUI.PlaySound(selectSound);
            }
        }

        /// <summary>
        /// A map was chosen on Practice Map (2026-12-02, like the Host Game / Find Games map grids): clicking its thumbnail,
        /// or A / Enter on the grid. (Not Start any more - 2026-12-07 - that's select.mp3.) The announcer says its name (its &lt;name&gt;_filter.mp3 -
        /// HostGameController.TryPlayMapVoice), or select.mp3 if it has no clip. Moving through the grid stays select.mp3.
        /// Also grays out the other maps (<see cref="m_Chosen"/>).
        /// </summary>
        private void Choose()
        {
            m_Chosen = true;
            RefreshCells();
            PlayMapChosenSound();
        }

        private void PlayMapChosenSound()
        {
            string name = MapCount > 0 && m_Selected >= 0 && m_Selected < MapCount ? maps[m_Selected].displayName : null;
            if (!HostGameController.TryPlayMapVoice(name)) MenuUI.PlaySound(selectSound);
        }

        private void Select(int index)
        {
            m_Selected = Mathf.Clamp(index, 0, Mathf.Max(0, MapCount - 1));
            s_LastPracticeMap = m_Selected;
            RefreshCells();

            HostGameController.MapEntry entry = MapCount > 0 ? maps[m_Selected] : null;
            m_MapNameLabel.text = entry != null ? entry.displayName : "";
            m_FlavorLabel.text = entry != null ? entry.flavorText : "";
            m_StatusLabel.text = "";
        }

        private void RefreshCells()
        {
            bool gridFocused = m_Grid != null && m_Grid.focusController != null && m_Grid.focusController.focusedElement == m_Grid;
            for (int i = 0; i < m_Cells.Count; i++)
            {
                bool selected = i == m_Selected;
                m_Cells[i].style.opacity = selected || !m_Chosen ? 1f : 0.35f; // grayed only once a map is chosen
                SetBorderColor(m_Cells[i], selected ? (gridFocused ? SelectedBorder : SelectedBorderUnfocused) : Color.clear);
            }
        }

        private async void StartPractice()
        {
            if (m_Starting || MapCount == 0) return;

            HostGameController.MapEntry entry = maps[m_Selected];
            string mapPrefab = ResolveMapPrefab(m_Selected);
            if (string.IsNullOrEmpty(mapPrefab))
            {
                m_StatusLabel.style.color = ErrorColor;
                m_StatusLabel.text = "That map isn't set up yet.";
                return;
            }

            m_Starting = true;
            SetPopupInteractable(false);
            m_StatusLabel.style.color = new Color(0.8f, 0.8f, 0.8f);
            m_StatusLabel.text = "Starting practice...";

            string error = await FusionSessionService.Instance.StartPracticeAsync(mapPrefab, entry.displayName, null, s_PopulateChallenges);
            if (this == null) return; // the gameplay scene has already replaced this one

            if (error != null)
            {
                m_Starting = false;
                SetPopupInteractable(true);
                m_StatusLabel.style.color = ErrorColor;
                m_StatusLabel.text = error;
                m_Grid.Focus();
            }
            // On success Fusion loads the gameplay scene.
        }

        /// <summary>The entry's own map prefab, or - for Random (no prefab) - a random pick among the others.</summary>
        private string ResolveMapPrefab(int index)
        {
            if (index >= 0 && index < MapCount && !string.IsNullOrWhiteSpace(maps[index].mapPrefab))
            {
                return maps[index].mapPrefab.Trim();
            }

            var choices = new List<string>();
            foreach (HostGameController.MapEntry e in maps)
            {
                if (e != null && !string.IsNullOrWhiteSpace(e.mapPrefab)) choices.Add(e.mapPrefab.Trim());
            }
            return choices.Count > 0 ? choices[Random.Range(0, choices.Count)] : "";
        }

        private void SetPopupInteractable(bool interactable)
        {
            m_Grid.SetEnabled(interactable);
            m_PopulateToggle.SetEnabled(interactable);
            m_StartButton.SetEnabled(interactable);
            m_PopupBackButton.SetEnabled(interactable);
        }

        private static void SetBorder(VisualElement element, float width, Color color)
        {
            element.style.borderTopWidth = width;
            element.style.borderBottomWidth = width;
            element.style.borderLeftWidth = width;
            element.style.borderRightWidth = width;
            SetBorderColor(element, color);
        }

        private static void SetBorderColor(VisualElement element, Color color)
        {
            element.style.borderTopColor = color;
            element.style.borderBottomColor = color;
            element.style.borderLeftColor = color;
            element.style.borderRightColor = color;
        }
    }
}
