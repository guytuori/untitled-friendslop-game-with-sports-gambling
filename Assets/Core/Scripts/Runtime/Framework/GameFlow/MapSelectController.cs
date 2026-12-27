using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Map Select screen (2026-12-27), loaded for everyone before every round - from Start Match and from Round Results -
    /// instead of one map, or Random, for the whole game. Who picks is the host's MAP SELECTION rule (<see cref="MapChoice"/>):
    ///   - Host's Choice: the host, every round;
    ///   - Round-Robin: one player a round, at random, everyone once before anyone goes again;
    ///   - Everyone Votes (default): everyone.
    ///
    /// PICKING: the usual map grid (<see cref="maps"/>). Moving plays the select sound; A / Enter (Space where Enter opens the
    /// chat) or a click picks, for good. The cursor starts on this player's last pick. Random is a pick like any other; maps
    /// that aren't built yet (no Map Prefab) are grayed out as Coming soon. Everyone has <see cref="IdleCountdown.Seconds"/> -
    /// then their pick is Random. Players who aren't picking see "[name] is choosing the map..."; in a vote, "2/4 players
    /// have selected." shows once someone has.
    ///
    /// THE RESULT: one picker - "[name] has selected [map]." over the map's picture. A vote - every pick as a tile with its
    /// player's name, a selector running through them for <see cref="DrawSeconds"/> and slowing to a stop on one (skipped when
    /// everyone picked the same map). The picture pulses and the announcer says the map's name. If the winner is Random, the
    /// picture turns into the map it came out as. After <see cref="HoldSeconds"/> - long enough for every map's voice line -
    /// the host loads the round.
    ///
    /// Networking: no networked objects here - picks, turns and the result go through <see cref="MapSelectSync"/> to everyone
    /// and live in <see cref="MapSelect"/>. The host (master client) decides; if the host leaves, the next one carries on from
    /// what everyone already knows. Music: whatever was playing carries on (MusicPlayer).
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class MapSelectController : MonoBehaviour
    {
        [Tooltip("The map grid, in grid order (5 per row) - the same entries as Practice Map's (SinglePlayer scene). An empty Map Prefab " +
                 "means Coming soon, except on Random.")]
        [SerializeField] private HostGameController.MapEntry[] maps;

        [Tooltip("Scene to go to if the connection is lost.")]
        [SerializeField] private string exitSceneName = "MainMenu";

        [Tooltip("Moving through the grid, and each step of the draw.")]
        [SerializeField] private AudioClip selectSound;

        [Tooltip("Trying to pick a map that isn't built yet.")]
        [SerializeField] private AudioClip cancelSound;

        private const string RandomName = "Random";

        /// <summary>How long the selector runs through a vote's picks.</summary>
        public const float DrawSeconds = 4f;

        /// <summary>How long the picked map stays up before the round loads. The longest map voice line is under 2 s.</summary>
        public const float HoldSeconds = 2.5f;

        /// <summary>A pick of Random shows its own picture this long before it turns into the map it came out as.</summary>
        private const float RandomFlipSeconds = 0.6f;

        private const float ResendSeconds = 1.5f;     // every message is repeated, in case someone wasn't listening yet
        private const float InputDelaySeconds = 0.4f; // a button still held from the last screen doesn't pick
        private const float LoadRetrySeconds = 3f;   // only if the load couldn't even be started

        private const int MapColumns = 5;
        private const float ThumbnailWidth = 176f;
        private const float ThumbnailHeight = 99f;
        private const float GridWidth = MapColumns * (ThumbnailWidth + 14f);

        private static readonly Color CursorBorder = new Color(1f, 0.85f, 0.2f);
        private static readonly Color CursorBorderUnfocused = new Color(0.75f, 0.75f, 0.75f);
        private static readonly Color Gold = new Color(1f, 0.84f, 0.35f);
        private static readonly Color Grey = new Color(0.8f, 0.8f, 0.8f);

        /// <summary>This player's last pick (by name), so the cursor starts there. Remembered while the game runs.</summary>
        private static string s_LastPick;

        private int m_RoundNumber;
        private MapChoice m_Choice;
        private float m_ShownAt;
        private bool m_Exiting;

        // Picking
        private VisualElement m_PickPage, m_Grid;
        private readonly List<VisualElement> m_Cells = new List<VisualElement>();
        private Label m_MapName, m_Flavor;
        private int m_Cursor;
        private int m_LocalPick = -1;
        private float m_SaidPickAt = -10f; // when the announcer said this player's own pick (a vote)
        private int m_ClockFor = -1; // whose turn the clock was started for (Host's Choice, Round-Robin)

        // Waiting / both
        private Label m_Title, m_WaitText, m_Status;
        private IdleCountdown m_Clock;

        // The result
        private MapSelect.Outcome m_Outcome;
        private VisualElement m_ResultPage;
        private readonly List<VisualElement> m_Tiles = new List<VisualElement>();
        private Image m_WinnerPicture;
        private VisualElement m_WinnerTile;
        private Label m_ResultText;
        private float m_ResultAt, m_LandAt, m_NameAt, m_LoadAt;
        private float[] m_Steps;
        private int m_StepsDone;
        private bool m_Landed, m_Named;

        private float m_NextResend, m_NextLoad;
        private bool m_Loading;

        private static NetworkRunner Runner => FusionSessionService.HasInstance ? FusionSessionService.Instance.GameRunner : null;
        private int MapCount => maps != null ? maps.Length : 0;
        private bool Voting => m_Choice == MapChoice.EveryoneVotes;

        // =====================================================================================
        // Lifecycle
        // =====================================================================================

        private void Awake()
        {
            GamepadUIBindingFix.Apply();
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;

            m_ShownAt = Time.unscaledTime;
            m_RoundNumber = Mathf.Max(1, MatchProgress.RoundNumber);
            m_Choice = MatchRules.Get(null).MapChoice;
            MapSelect.BeginRound(m_RoundNumber);

            BuildUI(GetComponent<UIDocument>().rootVisualElement);
            RefreshPage();
        }

        private void OnEnable()
        {
            if (FusionSessionService.HasInstance) FusionSessionService.Instance.GameEnded += HandleGameEnded;
        }

        private void OnDisable()
        {
            if (FusionSessionService.HasInstance) FusionSessionService.Instance.GameEnded -= HandleGameEnded;
        }

        private void HandleGameEnded(string message)
        {
            if (m_Exiting) return;
            m_Exiting = true;
            Debug.Log($"[MapSelect] {message} Returning to {exitSceneName}.");
            SceneManager.LoadScene(exitSceneName);
        }

        private void Update()
        {
            if (m_Exiting) return;
            NetworkRunner runner = Runner;
            bool online = runner != null && runner.IsRunning && runner.LocalPlayer.IsRealPlayer;

            if (online && MapSelect.Result == null)
            {
                UpdateClock(runner);
                if (runner.IsSharedModeMasterClient) UpdateHost(runner);
            }
            if (MapSelect.Result != null && m_Outcome == null) ShowResult(MapSelect.Result);

            if (m_Outcome != null) UpdateResult();
            else RefreshPage();

            if (online) UpdateMessages(runner);
        }

        // =====================================================================================
        // Whose turn, and the clock
        // =====================================================================================

        /// <summary>This player picks a map this round (whether or not they already have).</summary>
        private bool IsLocalTurn(NetworkRunner runner) =>
            runner == null || !runner.IsRunning ? true : Voting || MapSelect.Picker == runner.LocalPlayer.PlayerId;

        private void UpdateClock(NetworkRunner runner)
        {
            // It starts once there's something to do: at once in a vote, else when the picker is known (again for a new
            // picker, if the first one left).
            int turn = Voting ? 0 : MapSelect.Picker;
            if ((Voting || turn != 0) && m_ClockFor != turn)
            {
                m_ClockFor = turn;
                m_Clock.Restart();
            }

            if (m_Clock.Expired && m_LocalPick < 0 && IsLocalTurn(runner))
            {
                int random = RandomIndex();
                Debug.Log("[MapSelect] Time's up - picking Random.");
                if (random >= 0) SubmitPick(random);
            }
        }

        private void SubmitPick(int map)
        {
            NetworkRunner runner = Runner;
            if (m_LocalPick >= 0 || runner == null || !runner.IsRunning || !runner.LocalPlayer.IsRealPlayer) return;
            m_LocalPick = map;
            MapSelect.ApplyPick(m_RoundNumber, runner.LocalPlayer.PlayerId, map);
            MapSelectSync.PickRpc(runner, m_RoundNumber, map);
            RefreshCells();
        }

        // =====================================================================================
        // The host decides
        // =====================================================================================

        private void UpdateHost(NetworkRunner runner)
        {
            List<int> players = Players(runner);
            if (players.Count == 0) return;

            if (!Voting && !players.Contains(MapSelect.Picker))
            {
                // Nobody's turn yet, or whoever's turn it was has left.
                int picker = m_Choice == MapChoice.HostsChoice
                    ? runner.LocalPlayer.PlayerId
                    : MapSelect.NextInTurn(players, n => Random.Range(0, n));
                MapSelect.ApplyPicker(m_RoundNumber, picker);
                MapSelectSync.PickerRpc(runner, m_RoundNumber, picker);
                Debug.Log($"[MapSelect] Round {m_RoundNumber}: player {picker} picks the map ({m_Choice}).");
                return;
            }

            // Everyone who picks: have they? A machine that hasn't answered well after the clock ran out gets Random.
            var tickets = new List<MapSelect.Ticket>();
            bool giveUp = m_Clock.ExpiredFor(IdleCountdown.GraceSeconds);
            foreach (int id in Voting ? players : new List<int> { MapSelect.Picker })
            {
                if (!MapSelect.TryGetPick(id, out int map))
                {
                    if (!giveUp) return;
                    map = RandomIndex();
                }
                if (map < 0 || map >= MapCount) map = RandomIndex();
                if (map >= 0) tickets.Add(new MapSelect.Ticket { PlayerId = id, Map = map });
            }
            if (tickets.Count == 0) return;

            int winner = Random.Range(0, tickets.Count);
            int chosen = tickets[winner].Map;
            if (!IsPlayable(chosen)) chosen = RollRandom();
            if (chosen < 0)
            {
                Debug.LogError("[MapSelect] No map in the list has a Map Prefab - fill in Maps on MapSelectController (MapSelect scene).", this);
                return;
            }

            var outcome = new MapSelect.Outcome
            {
                Round = m_RoundNumber,
                Tickets = tickets.ToArray(),
                Winner = winner,
                Start = Random.Range(0, tickets.Count),
                Map = chosen,
                MapId = maps[chosen].mapPrefab.Trim()
            };
            Debug.Log($"[MapSelect] Round {m_RoundNumber}: '{outcome.MapId}', player {tickets[winner].PlayerId}'s pick of {tickets.Count}.");
            MapSelect.ApplyResult(outcome);
            MapSelectSync.SendResult(runner, outcome);
        }

        private static List<int> Players(NetworkRunner runner)
        {
            var ids = new List<int>();
            foreach (PlayerRef player in runner.ActivePlayers) if (player.IsRealPlayer) ids.Add(player.PlayerId);
            ids.Sort();
            return ids;
        }

        private int RollRandom()
        {
            var playable = new List<int>();
            for (int i = 0; i < MapCount; i++) if (IsPlayable(i)) playable.Add(i);
            if (playable.Count == 0) return -1;
            string last = MapSelect.LastPlayedMap;
            return MapSelect.PickRandom(playable,
                i => PredictionMarket.TimesPlayed(maps[i].mapPrefab.Trim()),
                i => string.Equals(maps[i].mapPrefab.Trim(), last, System.StringComparison.OrdinalIgnoreCase),
                n => Random.Range(0, n));
        }

        private void UpdateMessages(NetworkRunner runner)
        {
            // The host moves everyone on once the map has been up for its time.
            if (m_Outcome != null && !m_Loading && runner.IsSharedModeMasterClient && Time.unscaledTime >= m_LoadAt && Time.unscaledTime >= m_NextLoad)
            {
                m_NextLoad = Time.unscaledTime + LoadRetrySeconds;
                m_Loading = FusionSessionService.Instance.LoadSceneForEveryone(FusionSessionService.GameplaySceneName);
                return;
            }

            if (Time.unscaledTime < m_NextResend) return;
            m_NextResend = Time.unscaledTime + ResendSeconds;
            if (runner.IsSharedModeMasterClient)
            {
                if (MapSelect.Result != null) MapSelectSync.SendResult(runner, MapSelect.Result);
                else if (!Voting && MapSelect.Picker != 0) MapSelectSync.PickerRpc(runner, m_RoundNumber, MapSelect.Picker);
            }
            if (MapSelect.Result == null && m_LocalPick >= 0) MapSelectSync.PickRpc(runner, m_RoundNumber, m_LocalPick);
        }

        // =====================================================================================
        // Maps
        // =====================================================================================

        private bool IsRandom(int index) => index >= 0 && index < MapCount && maps[index].displayName == RandomName;
        private bool IsPlayable(int index) => index >= 0 && index < MapCount && !IsRandom(index) && !string.IsNullOrWhiteSpace(maps[index].mapPrefab);
        private bool CanPick(int index) => IsRandom(index) || IsPlayable(index);

        private int RandomIndex()
        {
            for (int i = 0; i < MapCount; i++) if (IsRandom(i)) return i;
            return -1;
        }

        private static string PlayerName(int playerId) => NetworkPlayers.GetPlayerLabel((ulong)playerId);

        // =====================================================================================
        // Building the screen
        // =====================================================================================

        private void BuildUI(VisualElement root)
        {
            MenuUI.SetupRoot(root);

            var column = new VisualElement();
            column.style.alignItems = Align.Center;
            root.Add(column);

            HostGameRulesData rules = MatchRules.Get(null);
            Label round = MakeLabel(rules.HasRoundLimit ? Loc.F("ROUND {0} OF {1}", m_RoundNumber, rules.MaxRounds) : Loc.F("ROUND {0}", m_RoundNumber), 20, Grey);
            column.Add(round);
            m_Title = MakeLabel("", 32, Color.white);
            m_Title.style.marginBottom = 10;
            column.Add(m_Title);

            // For whoever isn't picking.
            m_WaitText = MakeLabel("", 26, Color.white);
            m_WaitText.style.marginTop = 30;
            m_WaitText.style.marginBottom = 20;
            m_WaitText.style.whiteSpace = WhiteSpace.Normal;
            m_WaitText.style.maxWidth = GridWidth;
            column.Add(m_WaitText);

            BuildGrid(column);

            m_ResultPage = new VisualElement();
            m_ResultPage.style.alignItems = Align.Center;
            m_ResultPage.style.display = DisplayStyle.None;
            column.Add(m_ResultPage);

            m_Status = MakeLabel("", 20, Gold);
            MenuUI.FixTextBox(m_Status, GridWidth, 1);
            m_Status.style.marginTop = 6;
            column.Add(m_Status);

            m_Clock = new IdleCountdown(18);
            m_Clock.Label.style.marginTop = 4;
            column.Add(m_Clock.Label);
        }

        private void BuildGrid(VisualElement parent)
        {
            m_PickPage = new VisualElement();
            m_PickPage.style.alignItems = Align.Center;
            parent.Add(m_PickPage);

            m_Grid = new VisualElement { focusable = true };
            m_Grid.AddToClassList(ChatEnterGuard.SpaceSubmitsClass); // Enter may belong to the chat on this screen
            m_Grid.style.flexDirection = FlexDirection.Column;
            m_PickPage.Add(m_Grid);

            VisualElement row = null;
            for (int i = 0; i < MapCount; i++)
            {
                if (i % MapColumns == 0)
                {
                    row = new VisualElement();
                    row.style.flexDirection = FlexDirection.Row;
                    m_Grid.Add(row);
                }

                int index = i;
                VisualElement cell = MakePicture(maps[i], ThumbnailWidth, ThumbnailHeight, out _);
                cell.style.marginLeft = cell.style.marginRight = 4;
                cell.style.marginTop = cell.style.marginBottom = 4;
                if (!CanPick(i)) cell.Add(MakeComingSoon());
                cell.RegisterCallback<ClickEvent>(_ =>
                {
                    if (m_LocalPick >= 0) return;
                    MoveCursor(index, sound: false);
                    m_Grid.Focus();
                    Choose();
                });
                row.Add(cell);
                m_Cells.Add(cell);
            }

            m_MapName = MakeLabel("", 24, Color.white);
            m_MapName.style.marginTop = 8;
            MenuUI.FixTextBox(m_MapName, GridWidth, 1);
            m_PickPage.Add(m_MapName);

            m_Flavor = MakeLabel("", 15, Grey);
            m_Flavor.style.width = GridWidth;
            m_Flavor.style.height = HostGameController.FlavorTextHeight; // fixed, so a longer text doesn't move the rest
            m_Flavor.style.flexShrink = 0;
            m_Flavor.style.whiteSpace = WhiteSpace.Normal;
            m_PickPage.Add(m_Flavor);

            m_Grid.RegisterCallback<NavigationMoveEvent>(OnGridMove, TrickleDown.TrickleDown);
            m_Grid.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                evt.StopPropagation();
                Choose();
            }, TrickleDown.TrickleDown);
            m_Grid.RegisterCallback<FocusInEvent>(_ => RefreshCells());
            m_Grid.RegisterCallback<FocusOutEvent>(_ => RefreshCells());

            int start = 0;
            for (int i = 0; i < MapCount; i++) if (maps[i].displayName == s_LastPick && CanPick(i)) start = i;
            m_Cursor = -1;
            MoveCursor(start, sound: false);
        }

        private static Label MakeComingSoon()
        {
            Label soon = MakeLabel(Loc.T("Coming soon"), 15, Color.white);
            soon.pickingMode = PickingMode.Ignore;
            soon.style.position = Position.Absolute;
            soon.style.left = soon.style.right = 0;
            soon.style.bottom = 0;
            soon.style.backgroundColor = new Color(0f, 0f, 0f, 0.75f);
            return soon;
        }

        /// <summary>A map's picture in a frame (the border is the cursor / the draw's selector).</summary>
        private static VisualElement MakePicture(HostGameController.MapEntry map, float width, float height, out Image picture)
        {
            var frame = new VisualElement();
            frame.style.width = width;
            frame.style.height = height;
            frame.style.flexShrink = 0;
            SetBorder(frame, Color.clear);
            picture = new Image { image = map.thumbnail, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            picture.style.width = Length.Percent(100);
            picture.style.height = Length.Percent(100);
            frame.Add(picture);
            return frame;
        }

        private static void SetBorder(VisualElement element, Color color)
        {
            element.style.borderTopWidth = element.style.borderBottomWidth = 4;
            element.style.borderLeftWidth = element.style.borderRightWidth = 4;
            element.style.borderTopColor = element.style.borderBottomColor = color;
            element.style.borderLeftColor = element.style.borderRightColor = color;
        }

        private static Label MakeLabel(string text, int size, Color color)
        {
            var label = new Label(text);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            return label;
        }

        // =====================================================================================
        // Picking
        // =====================================================================================

        private void OnGridMove(NavigationMoveEvent evt)
        {
            evt.StopPropagation();
            evt.PreventDefault();
            if (m_LocalPick >= 0 || MapCount == 0) return;

            int row = m_Cursor / MapColumns;
            int col = m_Cursor % MapColumns;
            switch (evt.direction)
            {
                case NavigationMoveEvent.Direction.Left: col = Mathf.Max(0, col - 1); break;
                case NavigationMoveEvent.Direction.Right: col = Mathf.Min(MapColumns - 1, col + 1); break;
                case NavigationMoveEvent.Direction.Up: row = Mathf.Max(0, row - 1); break;
                case NavigationMoveEvent.Direction.Down: row = Mathf.Min((MapCount - 1) / MapColumns, row + 1); break;
                default: return;
            }
            MoveCursor(Mathf.Min(row * MapColumns + col, MapCount - 1), sound: true);
        }

        private void MoveCursor(int index, bool sound)
        {
            if (index == m_Cursor || index < 0 || index >= MapCount) return;
            m_Cursor = index;
            m_MapName.text = maps[index].displayName;
            m_Flavor.text = maps[index].flavorText;
            if (sound) MenuUI.PlaySound(selectSound);
            RefreshCells();
        }

        /// <summary>Picks the map under the cursor - for good.</summary>
        private void Choose()
        {
            if (m_LocalPick >= 0 || MapSelect.Result != null || Time.unscaledTime - m_ShownAt < InputDelaySeconds) return;
            NetworkRunner runner = Runner;
            if (runner == null || !runner.IsRunning || !IsLocalTurn(runner)) return;
            if (!CanPick(m_Cursor))
            {
                MenuUI.PlaySound(cancelSound);
                return;
            }

            s_LastPick = maps[m_Cursor].displayName;
            // In a vote the announcer says this player's pick now and the winner later. A single picker's map is said to
            // everyone at once, with the result.
            if (Voting)
            {
                if (!HostGameController.TryPlayMapVoice(s_LastPick)) MenuUI.PlaySound(selectSound);
                m_SaidPickAt = Time.unscaledTime;
            }
            SubmitPick(m_Cursor);
        }

        private void RefreshCells()
        {
            if (m_Grid == null) return;
            bool focused = m_Grid.focusController != null && m_Grid.focusController.focusedElement == m_Grid;
            int shown = m_LocalPick >= 0 ? m_LocalPick : m_Cursor;
            for (int i = 0; i < m_Cells.Count; i++)
            {
                bool current = i == shown;
                m_Cells[i].style.opacity = m_LocalPick >= 0 ? (current ? 1f : 0.3f) : CanPick(i) ? 1f : 0.35f;
                SetBorder(m_Cells[i], !current ? Color.clear : focused || m_LocalPick >= 0 ? CursorBorder : CursorBorderUnfocused);
            }
        }

        /// <summary>Before the result: the grid for whoever picks, "... is choosing the map" for the rest.</summary>
        private void RefreshPage()
        {
            NetworkRunner runner = Runner;
            bool showGrid = IsLocalTurn(runner);
            if (SetShown(m_PickPage, showGrid) && showGrid)
            {
                m_Grid.Focus();
                RefreshCells();
            }
            SetShown(m_WaitText, !showGrid);

            m_Title.text = Loc.T("MAP SELECTION");
            if (!showGrid)
            {
                m_WaitText.text = MapSelect.Picker != 0 ? Loc.F("{0} is choosing the map...", PlayerName(MapSelect.Picker)) : "";
            }

            string status = "";
            if (Voting && runner != null && runner.IsRunning)
            {
                int players = 0, picked = 0;
                foreach (PlayerRef player in runner.ActivePlayers)
                {
                    players++;
                    if (MapSelect.TryGetPick(player.PlayerId, out _)) picked++;
                }
                if (picked > 0) status = Loc.F("{0}/{1} players have selected.", picked, players);
            }
            if (m_Status.text != status) m_Status.text = status;
            m_Clock.Refresh();
        }

        /// <summary>True if that changed anything.</summary>
        private static bool SetShown(VisualElement element, bool shown)
        {
            DisplayStyle style = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (element.style.display.keyword != StyleKeyword.Null && element.style.display.value == style) return false;
            element.style.display = style;
            return true;
        }

        // =====================================================================================
        // The result
        // =====================================================================================

        private void ShowResult(MapSelect.Outcome outcome)
        {
            m_Outcome = outcome;
            m_ResultAt = Time.unscaledTime;
            SetShown(m_PickPage, false);
            SetShown(m_WaitText, false);
            SetShown(m_ResultPage, true);
            m_Clock.Refresh(visible: false);
            m_Status.text = "";

            MapSelect.Ticket winner = outcome.Tickets[outcome.Winner];
            bool draw = false;
            foreach (MapSelect.Ticket ticket in outcome.Tickets) draw |= ticket.Map != winner.Map;

            if (draw)
            {
                BuildTiles(outcome);
                m_Steps = MapSelect.DrawSteps(outcome.Tickets.Length, outcome.Start, outcome.Winner, DrawSeconds);
                MarkTile(outcome.Start);
            }
            else
            {
                BuildSingle(winner.Map);
                m_Steps = System.Array.Empty<float>();
            }

            m_ResultText = MakeLabel("", 28, Color.white);
            m_ResultText.style.marginTop = 14;
            m_ResultText.style.minHeight = 40;
            m_ResultPage.Add(m_ResultText);

            m_LandAt = m_ResultAt + (draw ? DrawSeconds : 0f);
            m_NameAt = m_LandAt + (IsRandom(winner.Map) ? RandomFlipSeconds : 0f);
            // No draw right after this player's own pick: let the announcer finish saying "Random" first.
            if (IsRandom(winner.Map)) m_NameAt = Mathf.Max(m_NameAt, m_SaidPickAt + 1f);
            m_LoadAt = m_NameAt + HoldSeconds;
        }

        private void BuildSingle(int map)
        {
            m_WinnerTile = MakePicture(maps[Mathf.Clamp(map, 0, MapCount - 1)], 480f, 270f, out m_WinnerPicture);
            m_ResultPage.Add(m_WinnerTile);
        }

        /// <summary>Every pick as a tile with its player's name: one row up to 5, two up to 10, three after that.</summary>
        private void BuildTiles(MapSelect.Outcome outcome)
        {
            int count = outcome.Tickets.Length;
            int rows = count <= 5 ? 1 : count <= 10 ? 2 : 3;
            int perRow = Mathf.CeilToInt(count / (float)rows);
            float width = Mathf.Min(rows == 1 ? 230f : rows == 2 ? 200f : 176f, GridWidth / perRow - 12f);
            float height = width * 9f / 16f;

            VisualElement row = null;
            for (int i = 0; i < count; i++)
            {
                if (i % perRow == 0)
                {
                    row = new VisualElement();
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.justifyContent = Justify.Center;
                    m_ResultPage.Add(row);
                }

                MapSelect.Ticket ticket = outcome.Tickets[i];
                var holder = new VisualElement();
                holder.style.alignItems = Align.Center;
                holder.style.marginLeft = holder.style.marginRight = 6;
                holder.style.marginTop = holder.style.marginBottom = 5;
                VisualElement tile = MakePicture(maps[Mathf.Clamp(ticket.Map, 0, MapCount - 1)], width, height, out Image picture);
                holder.Add(tile);
                Label name = MakeLabel(PlayerName(ticket.PlayerId), 16, Color.white);
                MenuUI.FixTextBox(name, width, 1);
                holder.Add(name);
                row.Add(holder);

                m_Tiles.Add(holder);
                if (i == outcome.Winner)
                {
                    m_WinnerTile = tile;
                    m_WinnerPicture = picture;
                }
            }
        }

        /// <summary>The draw's selector is on tile <paramref name="index"/>.</summary>
        private void MarkTile(int index)
        {
            for (int i = 0; i < m_Tiles.Count; i++)
            {
                bool current = i == index;
                m_Tiles[i].style.opacity = current ? 1f : m_Landed ? 0.3f : 0.6f;
                SetBorder(m_Tiles[i][0], current ? CursorBorder : Color.clear);
            }
        }

        private void UpdateResult()
        {
            float now = Time.unscaledTime;

            // The selector (one sound a frame at most, if a frame was slow).
            int done = m_StepsDone;
            while (done < m_Steps.Length && now - m_ResultAt >= m_Steps[done]) done++;
            if (done != m_StepsDone)
            {
                m_StepsDone = done;
                MarkTile((m_Outcome.Start + done) % m_Outcome.Tickets.Length);
                MenuUI.PlaySound(selectSound);
            }

            if (!m_Landed && now >= m_LandAt)
            {
                m_Landed = true;
                if (m_Tiles.Count > 0) MarkTile(m_Outcome.Winner);
                else SetBorder(m_WinnerTile, CursorBorder);
            }

            if (m_Landed && !m_Named && now >= m_NameAt)
            {
                m_Named = true;
                NameTheMap();
            }

            if (m_Landed)
            {
                float beat = 0.5f - 0.5f * Mathf.Cos((now - m_LandAt) * Mathf.PI * 2f / 0.8f);
                m_WinnerTile.style.scale = new Scale(Vector3.one * (1f + 0.07f * beat));
            }
        }

        private void NameTheMap()
        {
            int map = Mathf.Clamp(m_Outcome.Map, 0, MapCount - 1);
            MapSelect.Ticket winner = m_Outcome.Tickets[m_Outcome.Winner];
            string mapName = maps[map].displayName;
            m_WinnerPicture.image = maps[map].thumbnail; // Random turns into the map it came out as

            if (m_Tiles.Count > 0) m_ResultText.text = mapName;
            else if (m_Outcome.Tickets.Length > 1) m_ResultText.text = IsRandom(winner.Map) ? mapName : Loc.F("Everyone has selected {0}.", mapName);
            else if (IsRandom(winner.Map)) m_ResultText.text = Loc.F("{0} has selected Random: {1}.", PlayerName(winner.PlayerId), mapName);
            else m_ResultText.text = Loc.F("{0} has selected {1}.", PlayerName(winner.PlayerId), mapName);

            // Not twice in a row: with no draw, the last player to pick has only just heard their map's name.
            bool justSaid = m_LocalPick == map && Time.unscaledTime - m_SaidPickAt < 2.2f;
            if (!justSaid && !HostGameController.TryPlayMapVoice(mapName)) MenuUI.PlaySound(selectSound);
        }
    }
}
