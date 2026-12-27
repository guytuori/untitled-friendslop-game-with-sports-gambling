using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Game Browser (Join Game > Browse Games): a scrollable table of hosted public games matching
    /// <see cref="GameSearch.CurrentFilter"/> - every game when opened from Join Game, or what Find Games on the
    /// Filter Results screen asked for. Games open the longest come first, at most
    /// <see cref="GameSearch.MaxBrowserResults"/> of them (2026-12-08). One row per game - name, map, players, and
    /// every rule - with Filter Results (top-right; opens the FindGames filter screen on a copy of this filter),
    /// Back (bottom-left) and Refresh (bottom-right). Back on the filter screen comes back to this list exactly as it
    /// was, without searching again (<see cref="GameSearch.RestoreBrowserResults"/>). Selecting a row joins that
    /// game (by its room code) and opens the pre-match lobby (GameLobbyController).
    ///
    /// Where the games come from is an <see cref="IGameSessionSource"/>: <see cref="FusionGameSessionSource"/>
    /// (real public games through Photon Fusion 2's session lobby, updating live as games open, fill and
    /// start), or <see cref="SampleGameSessionSource"/> (fake games) when <see cref="useSampleSessions"/>
    /// is on. The Fusion lobby connection is closed when this screen closes.
    ///
    /// Navigation is explicit, like the other GameFlow screens: Up/Down move through the rows (the table
    /// scrolls to keep the focused row visible), Up from the first row reaches Filter Results (Down from it
    /// returns), Down from the last row reaches Refresh, Left/Right move between Back and Refresh, and Up from
    /// either returns to the last focused row (Filter Results when there are none). B/Esc goes back. The
    /// mouse wheel scrolls the table and clicking a row selects it.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class GameBrowserController : MonoBehaviour
    {
        [Tooltip("Scene Back returns to.")]
        [SerializeField] private string backSceneName = "JoinGame";

        [Tooltip("Scene Filter Results opens (HostGameController in FindGamesFilter mode).")]
        [SerializeField] private string filterSceneName = "FindGames";

        [Tooltip("Show fake games instead of real ones from Fusion - for testing the table layout.")]
        [SerializeField] private bool useSampleSessions = false;

        [Tooltip("Scene to load once a game has been joined.")]
        [SerializeField] private string gameLobbySceneName = "GameLobby";

        [SerializeField] private AudioClip selectSound;
        [SerializeField] private AudioClip cancelSound;

        private struct Column
        {
            public string Header;
            public float Weight;
            public Func<GameSessionListing, string> Value;
        }

        private static readonly Column[] Columns =
        {
            new Column { Header = "GAME", Weight = 2.0f, Value = s => s.SessionName },
            new Column { Header = "GAME TYPE", Weight = 1.3f, Value = s => GameRulesFormat.GameType(s.Rules.GameType) }, // 2026-12-20
            new Column { Header = "MAP", Weight = 1.5f, Value = s => GameRulesFormat.MapChoice(s.Rules.MapChoice) }, // who picks the maps, 2026-12-27
            new Column { Header = "PLAYERS", Weight = 0.9f, Value = s => $"{s.PlayerCount}/{s.Rules.MaxPlayers}" },
            new Column { Header = "ROUND", Weight = 0.8f, Value = s => GameRulesFormat.Time(s.Rules.RoundTimeSeconds) },
            new Column { Header = "BONUS", Weight = 0.8f, Value = s => GameRulesFormat.Time(s.Rules.BonusTimeSeconds) },
            new Column { Header = "ROUNDS", Weight = 0.9f, Value = s => GameRulesFormat.MaxRounds(s.Rules.MaxRounds) }, // max rounds, 2026-11-13
            new Column { Header = "LIVES", Weight = 1.0f, Value = s => GameRulesFormat.Lives(s.Rules.Lives) },
            // Competitive games have no Starting Points (everyone starts each round at 0): "-".
            new Column { Header = "START PTS", Weight = 1.0f, Value = s => s.Rules.IsCompetitive ? "-" : s.Rules.StartingPoints.ToString(CultureInfo.InvariantCulture) },
            new Column { Header = "PENALTY", Weight = 0.9f, Value = s => GameRulesFormat.DeathPenalty(s.Rules.DeathPenalty) },
            // PAYOUT removed 2026-11-17: a winning prediction share always pays 100.
            new Column { Header = "ITEMS", Weight = 0.7f, Value = s => GameRulesFormat.OnOff(s.Rules.ItemsEnabled) },
            new Column { Header = "PICKUP " + StarLabel.Token, Weight = 0.8f, Value = s => GameRulesFormat.OnOff(s.Rules.PickupsEnabled) }, // renamed 2026-12-08
            // Message Builder Chat Only games (2026-11-10): "Builder" - only the message builder; "Typed" - anything goes.
            new Column { Header = "CHAT", Weight = 0.8f, Value = s => Loc.T(s.Rules.MessageBuilderOnly ? "Builder" : "Typed") },
        };

        private static readonly Color RowText = new Color(0.85f, 0.85f, 0.85f);
        private static readonly Color HeaderText = new Color(1f, 0.85f, 0.2f);

        private IGameSessionSource m_Source;
        private ScrollView m_Scroll;
        private Label m_StatusLabel;
        private Button m_BackButton;
        private Button m_RefreshButton;
        private Button m_FilterButton;
        private readonly List<Button> m_Rows = new List<Button>();
        private int m_LastFocusedRow;
        private bool m_Joining;

        private void Awake()
        {
            GamepadUIBindingFix.Apply();

            m_Source = useSampleSessions ? new SampleGameSessionSource() : (IGameSessionSource)new FusionGameSessionSource();

            VisualElement root = GetComponent<UIDocument>().rootVisualElement;
            root.style.flexGrow = 1;
            root.style.backgroundColor = Color.black;

            var panel = new VisualElement();
            panel.style.position = Position.Absolute;
            panel.style.top = 30;
            panel.style.left = 40;
            panel.style.right = 40;
            panel.style.bottom = 110;
            panel.style.flexDirection = FlexDirection.Column;
            root.Add(panel);

            var title = new Label("PUBLIC GAMES");
            title.style.color = Color.white;
            title.style.fontSize = 26;
            panel.Add(title);

            m_StatusLabel = new Label("");
            m_StatusLabel.style.color = new Color(0.8f, 0.8f, 0.8f);
            m_StatusLabel.style.fontSize = 16;
            m_StatusLabel.style.marginBottom = 12;
            panel.Add(m_StatusLabel);

            var header = MakeRowContainer();
            header.style.borderBottomWidth = 2;
            header.style.borderBottomColor = HeaderText;
            foreach (Column column in Columns)
            {
                VisualElement label = MakeHeaderCell(column.Header, column.Weight);
                label.style.color = HeaderText;
                header.Add(label);
            }
            panel.Add(header);

            m_Scroll = new ScrollView(ScrollViewMode.Vertical);
            m_Scroll.style.flexGrow = 1;
            m_Scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            panel.Add(m_Scroll);

            m_BackButton = MenuUI.MakeButton("Back", OnBack, cancelSound);
            m_BackButton.style.position = Position.Absolute;
            m_BackButton.style.left = 40;
            m_BackButton.style.bottom = 40;
            root.Add(m_BackButton);

            m_RefreshButton = MenuUI.MakeButton("Refresh", Refresh, selectSound);
            m_RefreshButton.style.position = Position.Absolute;
            m_RefreshButton.style.right = 40;
            m_RefreshButton.style.bottom = 40;
            root.Add(m_RefreshButton);

            m_FilterButton = MenuUI.MakeButton("Filter Results", OnFilterResults, selectSound);
            m_FilterButton.style.position = Position.Absolute;
            m_FilterButton.style.right = 40;
            m_FilterButton.style.top = 24;
            root.Add(m_FilterButton);

            m_BackButton.RegisterCallback<NavigationMoveEvent>(evt => OnBottomButtonMove(evt, m_BackButton));
            m_RefreshButton.RegisterCallback<NavigationMoveEvent>(evt => OnBottomButtonMove(evt, m_RefreshButton));
            m_FilterButton.RegisterCallback<NavigationMoveEvent>(OnFilterButtonMove);

            MenuUI.RegisterCancelAsBack(root, cancelSound, OnBack);

            if (GameSearch.RestoreBrowserResults && GameSearch.BrowserResults != null)
            {
                // Back from Filter Results: the list exactly as it was, no new search.
                GameSearch.RestoreBrowserResults = false;
                ShowCachedResults();
            }
            else
            {
                GameSearch.RestoreBrowserResults = false;
                Refresh();
            }
        }

        private void ShowCachedResults()
        {
            BuildRows(GameSearch.BrowserResults);
            m_StatusLabel.text = GameSearch.BrowserStatus;
            if (m_Rows.Count > 0)
            {
                m_LastFocusedRow = Mathf.Clamp(GameSearch.BrowserFocusedRow, 0, m_Rows.Count - 1);
                MenuUIFocusRow(m_LastFocusedRow);
                // The row may be below the fold - scroll to it once the table has been laid out.
                Button row = m_Rows[m_LastFocusedRow];
                row.RegisterCallback<GeometryChangedEvent>(ScrollToRowOnce);
            }
            else
            {
                MenuUI.FocusFirst(m_FilterButton);
            }
        }

        private void ScrollToRowOnce(GeometryChangedEvent evt)
        {
            var row = (Button)evt.target;
            row.UnregisterCallback<GeometryChangedEvent>(ScrollToRowOnce);
            m_Scroll.ScrollTo(row);
        }

        /// <summary>A header cell; "PICKUP ★" gets the star drawn as the icon (the font has no ★).</summary>
        private static VisualElement MakeHeaderCell(string text, float weight)
        {
            if (!text.Contains(StarLabel.Token)) return MakeCell(text, weight);

            var cell = new VisualElement();
            cell.style.flexDirection = FlexDirection.Row;
            cell.style.alignItems = Align.Center;
            cell.style.flexGrow = weight;
            cell.style.flexShrink = 1;
            cell.style.flexBasis = 0;
            cell.style.overflow = Overflow.Hidden;
            cell.style.marginRight = 4;
            cell.style.fontSize = 15;
            // The full row height, like a plain cell (2026-12-20: "PICKUP" sat a few pixels lower than the other
            // headers - the words were a theme-styled Label centred by its own height, not text centred in the row).
            cell.style.height = Length.Percent(100);
            cell.style.marginTop = 0;
            cell.style.marginBottom = 0;
            cell.style.paddingTop = 0;
            cell.style.paddingBottom = 0;

            var words = new Label(text.Substring(0, text.IndexOf(StarLabel.Token, StringComparison.Ordinal)).Trim());
            words.style.marginLeft = 0;
            words.style.marginRight = 0;
            words.style.paddingLeft = 0;
            words.style.paddingRight = 0;
            words.style.whiteSpace = WhiteSpace.NoWrap;
            words.style.fontSize = 15; // set on the label itself, like MakeCell - the theme's label size beats the cell's inherited one (2026-12-13)
            // Laid out exactly like MakeCell's label, so the words line up with the other headers.
            words.style.unityTextAlign = TextAnchor.MiddleLeft;
            words.style.height = Length.Percent(100);
            words.style.marginTop = 0;
            words.style.marginBottom = 0;
            words.style.paddingTop = 0;
            words.style.paddingBottom = 0;
            words.style.flexShrink = 0;
            cell.Add(words);

            var star = new StarLabel(StarLabel.Token);
            star.style.marginLeft = 3;
            star.style.flexShrink = 0;
            star.style.fontSize = 15;
            cell.Add(star);
            return cell;
        }

        private static VisualElement MakeRowContainer()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.height = 34;
            row.style.paddingLeft = 8;
            row.style.paddingRight = 8;
            return row;
        }

        /// <summary>Columns share the row width by weight (flex-basis 0), so the table fits any screen width.</summary>
        private static Label MakeCell(string text, float weight)
        {
            var label = new Label(text);
            label.style.flexGrow = weight;
            label.style.flexShrink = 1;
            label.style.flexBasis = 0;
            label.style.fontSize = 15;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            label.style.overflow = Overflow.Hidden;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.style.marginLeft = 0;
            label.style.marginRight = 4;
            label.style.paddingLeft = 0;
            // The full row height, text centred in it (2026-12-13): inside a row Button the label came out shorter than
            // its text and the overflow clip cut the tops off the letters.
            label.style.height = Length.Percent(100);
            label.style.marginTop = 0;
            label.style.marginBottom = 0;
            label.style.paddingTop = 0;
            label.style.paddingBottom = 0;
            return label;
        }

        private void OnDestroy()
        {
            m_Source?.Stop();
        }

        private void Refresh()
        {
            if (m_Joining) return;
            m_StatusLabel.text = useSampleSessions ? "Searching..." : "Connecting...";
            m_Source.RequestSessions(OnSessionsReceived, message => m_StatusLabel.text = message);
        }

        /// <summary>Called on every list update (repeatedly for the live Fusion list). Rebuilds the table, keeping focus on the same row position when a row had it.</summary>
        private void OnSessionsReceived(IReadOnlyList<GameSessionListing> sessions)
        {
            if (m_Joining) return;

            int focusedRow = m_Rows.FindIndex(r => r.focusController?.focusedElement == r);
            bool filterFocused = m_FilterButton.focusController?.focusedElement == m_FilterButton;

            GameSearchFilter filter = GameSearch.CurrentFilter ?? new GameSearchFilter();
            var matches = new List<GameSessionListing>();
            foreach (GameSessionListing session in sessions)
            {
                if (session.Rules != null && filter.Matches(session.Rules)) matches.Add(session);
            }
            // Open longest first (the live Fusion list already is; this keeps any other source consistent).
            // List.Sort isn't stable, so sort on the original position too.
            var order = new Dictionary<GameSessionListing, int>();
            for (int i = 0; i < matches.Count; i++) order[matches[i]] = i;
            matches.Sort((a, b) =>
            {
                int byAge = a.CreatedUnixSeconds.CompareTo(b.CreatedUnixSeconds);
                return byAge != 0 ? byAge : order[a].CompareTo(order[b]);
            });

            int total = matches.Count;
            if (matches.Count > GameSearch.MaxBrowserResults) matches.RemoveRange(GameSearch.MaxBrowserResults, matches.Count - GameSearch.MaxBrowserResults);

            BuildRows(matches);

            m_StatusLabel.text = total == 0 ? "No games match these filters."
                : total == 1 ? "1 game found."
                : total > matches.Count ? Loc.F("{0} games found - showing the {1} open longest.", total, matches.Count)
                : Loc.F("{0} games found.", total);

            GameSearch.BrowserResults = matches;
            GameSearch.BrowserStatus = m_StatusLabel.text;

            if (filterFocused)
            {
                // leave focus on Filter Results
            }
            else if (m_Rows.Count > 0 && (focusedRow >= 0 || !IsAnythingFocused()))
            {
                m_LastFocusedRow = Mathf.Clamp(focusedRow, 0, m_Rows.Count - 1);
                MenuUIFocusRow(m_LastFocusedRow);
            }
            else if (m_Rows.Count == 0 && (focusedRow >= 0 || !IsAnythingFocused()))
            {
                m_LastFocusedRow = 0;
                MenuUI.FocusFirst(m_RefreshButton);
            }
        }

        private bool IsAnythingFocused() => m_RefreshButton.focusController?.focusedElement != null;

        private void BuildRows(List<GameSessionListing> sessions)
        {
            m_Scroll.Clear();
            m_Rows.Clear();

            for (int i = 0; i < sessions.Count; i++)
            {
                int index = i;
                GameSessionListing session = sessions[i];

                var row = new Button(() => OnRowSelected(session));
                row.text = "";
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.justifyContent = Justify.FlexStart;
                row.style.height = 34;
                row.style.marginLeft = 0;
                row.style.marginRight = 0;
                row.style.marginTop = 1;
                row.style.marginBottom = 1;
                row.style.paddingLeft = 8;
                row.style.paddingRight = 8;
                row.style.paddingTop = 0;
                row.style.paddingBottom = 0;

                var cells = new List<Label>(Columns.Length);
                foreach (Column column in Columns)
                {
                    Label cell = MakeCell(column.Value(session), column.Weight);
                    row.Add(cell);
                    cells.Add(cell);
                }

                SetRowFocusedVisual(row, cells, false);
                row.RegisterCallback<FocusInEvent>(_ =>
                {
                    m_LastFocusedRow = index;
                    SetRowFocusedVisual(row, cells, true);
                    // Skip before the first layout pass (the initial focus on row 0, already in view) -
                    // ScrollTo needs real layout positions.
                    if (!float.IsNaN(row.layout.height)) m_Scroll.ScrollTo(row);
                });
                row.RegisterCallback<FocusOutEvent>(_ => SetRowFocusedVisual(row, cells, false));
                row.RegisterCallback<NavigationMoveEvent>(evt => OnRowMove(evt, index));

                m_Scroll.Add(row);
                m_Rows.Add(row);
            }
        }

        private static void SetRowFocusedVisual(Button row, List<Label> cells, bool focused)
        {
            row.style.backgroundColor = focused ? MenuUI.FocusedBackground : MenuUI.UnfocusedBackground;
            Color text = focused ? MenuUI.FocusedText : RowText;
            foreach (Label cell in cells)
            {
                cell.style.color = text;
            }
        }

        private void MenuUIFocusRow(int index)
        {
            if (index < 0 || index >= m_Rows.Count) return;
            m_Rows[index].Focus();
        }

        private void OnRowMove(NavigationMoveEvent evt, int index)
        {
            evt.PreventDefault();
            evt.StopPropagation();

            switch (evt.direction)
            {
                case NavigationMoveEvent.Direction.Up:
                    if (index > 0) MenuUIFocusRow(index - 1);
                    else m_FilterButton.Focus();
                    break;
                case NavigationMoveEvent.Direction.Down:
                    if (index + 1 < m_Rows.Count) MenuUIFocusRow(index + 1);
                    else m_RefreshButton.Focus();
                    break;
            }
        }

        private void OnBottomButtonMove(NavigationMoveEvent evt, Button from)
        {
            evt.PreventDefault();
            evt.StopPropagation();

            switch (evt.direction)
            {
                case NavigationMoveEvent.Direction.Left:
                    if (from == m_RefreshButton) m_BackButton.Focus();
                    break;
                case NavigationMoveEvent.Direction.Right:
                    if (from == m_BackButton) m_RefreshButton.Focus();
                    break;
                case NavigationMoveEvent.Direction.Up:
                    if (m_Rows.Count > 0) MenuUIFocusRow(Mathf.Clamp(m_LastFocusedRow, 0, m_Rows.Count - 1));
                    else m_FilterButton.Focus();
                    break;
            }
        }

        private void OnFilterButtonMove(NavigationMoveEvent evt)
        {
            evt.PreventDefault();
            evt.StopPropagation();

            if (evt.direction != NavigationMoveEvent.Direction.Down) return;
            if (m_Rows.Count > 0) MenuUIFocusRow(0);
            else m_RefreshButton.Focus();
        }

        /// <summary>Opens the filter screen on a copy of this list's filter; its Back comes back to this list as it is now.</summary>
        private void OnFilterResults()
        {
            if (m_Joining) return;
            GameSearch.CustomFilter = (GameSearch.CurrentFilter ?? new GameSearchFilter()).Clone();
            GameSearch.BrowserFocusedRow = m_Rows.FindIndex(r => r.focusController?.focusedElement == r);
            if (GameSearch.BrowserFocusedRow < 0 && m_Rows.Count > 0) GameSearch.BrowserFocusedRow = m_LastFocusedRow;
            MenuTransition.LoadScene(filterSceneName);
        }

        private async void OnRowSelected(GameSessionListing session)
        {
            if (m_Joining) return;
            MenuUI.PlaySound(selectSound);

            if (useSampleSessions)
            {
                m_StatusLabel.text = Loc.F("\"{0}\" is a sample game - it can't be joined.", session.SessionName);
                return;
            }

            m_Joining = true;
            m_StatusLabel.text = Loc.F("Joining {0}...", session.SessionName);
            string error = await FusionSessionService.Instance.JoinGameAsync(session.SessionName);
            if (this == null) return; // screen closed while joining

            if (error == null)
            {
                MenuTransition.LoadScene(gameLobbySceneName);
                return;
            }

            m_Joining = false;
            m_StatusLabel.text = error;
            Refresh(); // the lobby connection was dropped for the join attempt - reconnect and relist
        }

        private void OnBack()
        {
            if (m_Joining) return;
            MenuTransition.LoadScene(backSceneName);
        }
    }
}
