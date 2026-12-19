using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// This player's view of the wager ticker (WagerManager), drawn on their HUD (CoreHUD adds this at
    /// runtime - no scene setup):
    ///
    /// TICKER (top middle, under the timers): the wager being offered right now, with YES / NO prices and
    /// DISMISS, and the next three waiting below it, dimmer. Answered with the Wager Yes / Wager No / Dismiss
    /// Wager keys from Change Keybindings (1 / 2 / 3, or RB / RT / LT by default), or by clicking while the
    /// cursor is free. Only the wagers served to this player are listed (2026-12-14: everyone gets their own,
    /// WagerManager), while still open for betting, not dismissed, and not after they've finished the round. Each row has
    /// a little pie timer for how long betting stays open (2026-12-08, was "10s, 9s..."): green, yellow for the last 10 s,
    /// red for the last 4 s and pulsing (2026-12-14, with 20 s betting). Dismissing tells the master
    /// (WagerManager.Dismiss), since betting closes - and the wager starts - once its player has answered. The current
    /// wager's {key words} are highlighted yellow, and DISMISS is yellow so it stands out (2026-12-08: a playtester didn't
    /// spot the gray one). Under the current wager, small: the subject's rate when it was offered ("Current Rate: 1.35 /
    /// 45s", WagerView.RateText, 2026-12-14).
    ///
    /// SHARES (2026-11-17): YES / NO buys shares at the shown price (a winning share pays 100) - as many as the
    /// Purchase Multiplier (3 / A by default; cycles x1 -> x2 -> x3; x5 dropped 2026-11-22). One press per wager: YES, NO or DISMISS,
    /// and it's off the ticker, on to the next one.
    ///
    /// PHONE (bottom right): this player's bets that haven't settled yet - the wager, the side and shares, how far
    /// the player has got ("3/5") and the time left ("5s"; N/A for challenge ones, which end with the challenge).
    /// Sorted by time left; ones with under <see cref="PinSeconds"/> left are pinned at the top, and the rest scroll
    /// up slowly in a loop if they don't fit. A settled bet disappears and a notification says whether it won.
    ///
    /// OTHER PLAYERS' PREDICTIONS (2026-11-10): View Previous / Next Player's Predictions (5 / T, D-Pad Left /
    /// Right by default) flip the phone between pages, round and round: this player's own, then ON ME (2026-12-14:
    /// every open prediction anyone holds on this player, with who holds it and the side they bought), then each other
    /// player in scoreboard order - showing only their predictions on this player (2026-12-14), so nobody has to keep
    /// asking "what do you need me to do?". The phone's top line is the page's name, and two key badges with arrows on
    /// its top corners show the keys. It starts on this player's own each round. Everyone's accepted bets reach every
    /// client (WagerManager.BetAccepted).
    ///
    /// POP-UPS (2026-12-14): a prediction of this player's wins -> a "+100★" box pops out of its phone row and flies to
    /// their score on the scoreboard; a prediction on this player wins and they get an item (WagerManager.LocalRewardItem)
    /// -> a "+🎁" box flies from the phone to their item slot. Each player only sees their own.
    /// </summary>
    public class WagerHUD : MonoBehaviour
    {
        private const int TickerRows = 4; // the current wager + the next three
        private const float TickerWidth = 920f;
        private const float PhoneWidth = 220f;
        private const float PhoneAspect = 1751f / 792f; // phone.png
        private const float ScrollLoopSeconds = 10f;
        private const float MinScrollSpeed = 12f;
        private const float ScrollGap = 24f;
        private const string PhoneTexturePath = "Wagers/Phone";
        private const float PinSeconds = 15f;

        /// <summary>The Purchase Multiplier steps (How To Play: x1, x2, x3). x5 dropped 2026-11-22: opening a game on quick x5s farmed too many points.</summary>
        private static readonly int[] Multipliers = { 1, 2, 3 };

        private static readonly Color YesColor = new Color(0.1f, 0.55f, 0.15f);
        private static readonly Color NoColor = new Color(0.85f, 0.1f, 0.1f);
        private static readonly Color DismissColor = new Color(1f, 0.8f, 0.1f); // yellow since 2026-12-08 (was gray)

        private class TickerRow
        {
            public VisualElement Root;
            public Label Text;
            public Button Yes;
            public Button No;
            public Button Dismiss;
            public WagerPieTimer Pie;
            /// <summary>Time.unscaledTime betting closes, and how long it was open for - the pie runs off these every frame.</summary>
            public float BettingEnd;
            public float BettingTotal;
            public Label Multiplier;
            /// <summary>The current row's rate line (2026-12-14).</summary>
            public Label Rate;
            public int WagerId = -1;
        }

        private class PhoneEntry
        {
            public int WagerId;
            /// <summary>Who holds it, and who it's about (2026-12-14: other players' pages and ON ME filter on these).</summary>
            public int BettorId;
            public ulong SubjectId;
            public string Text;
            public bool Yes;
            public int Shares;
            public int Cost;
        }

        private Action<string> m_Notify;
        private WagerManager m_Manager;
        private VisualElement m_Ticker;
        private readonly List<TickerRow> m_Rows = new List<TickerRow>();
        private readonly HashSet<int> m_Dismissed = new HashSet<int>();
        private readonly Dictionary<int, bool> m_MySide = new Dictionary<int, bool>();   // answered YES / NO (off the ticker)
        private readonly Dictionary<int, string> m_AnsweredText = new Dictionary<int, string>();
        private readonly Dictionary<int, ulong> m_AnsweredSubject = new Dictionary<int, ulong>();
        private int m_MultiplierIndex;

        // The purchase multiplier indicator (2026-11-24): [key] x1 x2 x3 with a box round the current one, just left of LIVES.
        private const float MultBadgeSize = 34f;
        private const float MultFontSize = 26f;
        private const float MultPopSeconds = 0.35f;
        private VisualElement m_HudRoot;
        private VisualElement m_MultIndicator;
        private Label m_MultKey;
        private readonly List<Label> m_MultSteps = new List<Label>();
        private int m_MultShown = -1;
        private float m_MultPopStart = -10f;
        private readonly List<PhoneEntry> m_PhoneEntries = new List<PhoneEntry>();
        private List<WagerManager.WagerView> m_Offers = new List<WagerManager.WagerView>();

        // Whose predictions the phone shows (player id) and everyone's open ones (player id -> entries).
        private readonly Dictionary<int, List<PhoneEntry>> m_PhoneByPlayer = new Dictionary<int, List<PhoneEntry>>();
        private int m_ViewedPlayer = -1;
        private Label m_PhoneHeader;
        private VisualElement m_PrevBadge, m_NextBadge;
        private Label m_PrevKey, m_NextKey;

        private VisualElement m_PhoneViewport;
        private VisualElement m_PhoneScroller;
        private VisualElement m_PhoneCopyA;
        private VisualElement m_PhoneCopyB;
        private VisualElement m_PinnedList;
        private string m_PhoneLayoutKey;
        private readonly List<(int WagerId, Label Progress, Label Time)> m_LiveLabels = new List<(int, Label, Label)>();
        private float m_ScrollOffset;
        private float m_NextRefreshTime;

        private InputBindingsData m_Bindings;

        public void Initialize(VisualElement root, Action<string> notify)
        {
            m_Notify = notify;
            m_Bindings = InputBindingsStore.Load();
            InputBindingsStore.Saved += ReloadBindings; // rebound mid-game (Esc > Settings > Change Keybindings)
            m_HudRoot = root;
            BuildTicker(root);
            BuildPhone(root);
            BuildMultiplierIndicator(root);
            RefreshPhone();
        }

        private void ReloadBindings() => m_Bindings = InputBindingsStore.Load();

        private void OnDestroy()
        {
            InputBindingsStore.Saved -= ReloadBindings;
            Unsubscribe();
            m_Ticker?.RemoveFromHierarchy();
            m_MultIndicator?.RemoveFromHierarchy();
            m_PhoneViewport?.parent?.RemoveFromHierarchy();
            foreach (Flyer flyer in m_Flyers) flyer.Box?.RemoveFromHierarchy();
            m_Flyers.Clear();
            foreach (var burst in m_Bursts) burst.Ring?.RemoveFromHierarchy();
            m_Bursts.Clear();
        }

        // =====================================================================================
        // Layout
        // =====================================================================================

        private void BuildTicker(VisualElement root)
        {
            m_Ticker = new VisualElement { name = "wager-ticker", pickingMode = PickingMode.Ignore };
            m_Ticker.style.position = Position.Absolute;
            m_Ticker.style.top = 104; // under the round/bonus timers
            m_Ticker.style.left = Length.Percent(50);
            m_Ticker.style.width = TickerWidth;
            m_Ticker.style.maxWidth = Length.Percent(94);
            m_Ticker.style.translate = new Translate(Length.Percent(-50), 0);
            m_Ticker.style.flexDirection = FlexDirection.Column;
            root.Add(m_Ticker);

            for (int i = 0; i < TickerRows; i++)
            {
                bool current = i == 0;
                var row = new TickerRow();
                row.Root = new VisualElement();
                row.Root.style.flexDirection = FlexDirection.Row;
                row.Root.style.alignItems = Align.Center;
                // The current one fits two lines of text (2026-11-22, was 46), and the rate line under them (2026-12-14:
                // 78 with 18 px of padding at the bottom for it, so the text keeps its old 54 px).
                row.Root.style.height = current ? 78 : 34;
                row.Root.style.paddingLeft = 12;
                row.Root.style.paddingRight = 8;
                if (current) row.Root.style.paddingBottom = RateLineHeight;
                row.Root.style.marginBottom = 3;
                row.Root.style.backgroundColor = new Color(1f, 1f, 1f, current ? 0.95f : 0.85f);
                row.Root.style.borderTopWidth = row.Root.style.borderBottomWidth = row.Root.style.borderLeftWidth = row.Root.style.borderRightWidth = current ? 3 : 1;
                Color border = current ? new Color(1f, 0.8f, 0.2f) : new Color(0.1f, 0.1f, 0.1f);
                row.Root.style.borderTopColor = row.Root.style.borderBottomColor = row.Root.style.borderLeftColor = row.Root.style.borderRightColor = border;
                row.Root.style.opacity = current ? 1f : 0.85f - 0.15f * i;

                // The betting countdown pie (2026-12-08), at the row's left - bottom-left on the current one (the mockup).
                row.Pie = new WagerPieTimer(current ? 22f : 14f);
                row.Pie.style.marginRight = 8;
                if (current)
                {
                    row.Pie.style.alignSelf = Align.FlexEnd;
                    row.Pie.style.marginBottom = 6;
                }
                row.Root.Add(row.Pie);

                row.Text = new Label("");
                row.Text.style.flexGrow = 1;
                row.Text.style.flexShrink = 1;
                row.Text.style.color = Color.black;
                row.Text.style.fontSize = current ? CurrentTextSizes[0] : 13;
                // The current wager wraps onto a second line, and gets smaller if even two lines aren't enough
                // (FitCurrentText); the ones queued under it stay one line, cut off with "...".
                row.Text.style.whiteSpace = current ? WhiteSpace.Normal : WhiteSpace.NoWrap;
                if (current)
                {
                    // 2026-12-01: the current row never actually wrapped - it showed one line ending in "...". A label in a
                    // flex row is measured at its full one-line width and then squeezed, and its height stays one line.
                    // A flex-basis of 0 (and no minimum width) makes the layout give it the leftover width first and
                    // measure its height at that width, so it wraps onto the second line (and FitCurrentText sees the
                    // real width).
                    row.Text.style.flexBasis = 0f;
                    row.Text.style.minWidth = 0f;
                    // 2026-12-02: that still showed one line with "..." (the user's screenshot). Now the label doesn't rely
                    // on its measured height at all: it fills the row's full height (room for 2-3 lines), the text sits
                    // in the middle of it, and it's clipped rather than ellipsised (UI Toolkit's "..." cut it to one
                    // line). FitCurrentText picks a size that fits that many lines.
                    row.Text.style.height = Length.Percent(100);
                    row.Text.style.alignSelf = Align.Stretch;
                    row.Text.style.unityTextAlign = TextAnchor.MiddleLeft;
                    row.Text.style.marginTop = row.Text.style.marginBottom = 0;
                    row.Text.style.paddingTop = row.Text.style.paddingBottom = 0;
                    Label text = row.Text;
                    text.RegisterCallback<GeometryChangedEvent>(_ => FitCurrentText(text));
                }
                row.Text.style.overflow = Overflow.Hidden;
                row.Text.style.textOverflow = current ? TextOverflow.Clip : TextOverflow.Ellipsis;
                row.Root.Add(row.Text);

                if (current)
                {
                    // The rate line (2026-12-14): small, in the bottom padding, lined up with the text.
                    row.Rate = new Label("") { pickingMode = PickingMode.Ignore, enableRichText = false };
                    row.Rate.style.position = Position.Absolute;
                    row.Rate.style.left = 12 + 22 + 8; // padding + pie + its margin
                    row.Rate.style.right = 8;
                    row.Rate.style.bottom = 2;
                    row.Rate.style.height = RateLineHeight - 2;
                    row.Rate.style.fontSize = 12;
                    row.Rate.style.color = new Color(0.22f, 0.24f, 0.3f);
                    row.Rate.style.unityTextAlign = TextAnchor.MiddleLeft;
                    row.Rate.style.marginTop = row.Rate.style.marginBottom = 0;
                    row.Rate.style.paddingTop = row.Rate.style.paddingBottom = 0;
                    row.Rate.style.whiteSpace = WhiteSpace.NoWrap;
                    row.Rate.style.overflow = Overflow.Hidden;
                    row.Rate.style.textOverflow = TextOverflow.Ellipsis;
                    row.Root.Add(row.Rate);
                }

                // The purchase multiplier (current row).

                if (current)
                {
                    row.Multiplier = new Label("");
                    row.Multiplier.style.color = Color.black;
                    row.Multiplier.style.fontSize = 14;
                    row.Multiplier.style.unityFontStyleAndWeight = FontStyle.Bold;
                    row.Multiplier.style.marginLeft = 8;
                    row.Root.Add(row.Multiplier);
                }

                int index = i;
                row.Yes = MakeTickerButton(YesColor, Color.white, current, () => Answer(index, AnswerKind.Yes));
                row.No = MakeTickerButton(NoColor, Color.white, current, () => Answer(index, AnswerKind.No));
                row.Dismiss = MakeTickerButton(DismissColor, Color.black, current, () => Answer(index, AnswerKind.Dismiss));
                row.Root.Add(row.Yes);
                row.Root.Add(row.No);
                row.Root.Add(row.Dismiss);

                row.Root.style.display = DisplayStyle.None;
                m_Ticker.Add(row.Root);
                m_Rows.Add(row);
            }
        }

        private static Button MakeTickerButton(Color color, Color textColor, bool current, Action onClick)
        {
            var button = new Button(onClick) { focusable = false };
            MenuUI.ApplyButtonFont(button);
            button.style.backgroundColor = color;
            button.style.color = textColor;
            button.style.fontSize = current ? 15 : 12;
            button.style.width = current ? 132 : 92;
            button.style.height = current ? 34 : 26;
            button.style.marginLeft = 6;
            button.style.borderTopWidth = button.style.borderBottomWidth = button.style.borderLeftWidth = button.style.borderRightWidth = 0;
            return button;
        }

        private void BuildPhone(VisualElement root)
        {
            float height = PhoneWidth * PhoneAspect;

            var phone = new VisualElement { name = "wager-phone", pickingMode = PickingMode.Ignore };
            phone.style.position = Position.Absolute;
            phone.style.right = 16;
            phone.style.bottom = 16;
            phone.style.width = PhoneWidth;
            phone.style.height = height;
            root.Add(phone);

            // Screen first (behind), then the phone frame on top - the frame's screen area is transparent.
            m_PhoneViewport = new VisualElement { pickingMode = PickingMode.Ignore };
            m_PhoneViewport.style.position = Position.Absolute;
            m_PhoneViewport.style.left = Length.Percent(4.3f);
            m_PhoneViewport.style.right = Length.Percent(4.3f);
            m_PhoneViewport.style.top = Length.Percent(1.8f);
            m_PhoneViewport.style.bottom = Length.Percent(1.8f);
            m_PhoneViewport.style.backgroundColor = new Color(0.06f, 0.07f, 0.11f, 0.92f);
            m_PhoneViewport.style.borderTopLeftRadius = m_PhoneViewport.style.borderTopRightRadius = 18;
            m_PhoneViewport.style.borderBottomLeftRadius = m_PhoneViewport.style.borderBottomRightRadius = 18;
            m_PhoneViewport.style.overflow = Overflow.Hidden;
            phone.Add(m_PhoneViewport);

            var header = new Label("");
            m_PhoneHeader = header;
            header.style.position = Position.Absolute;
            header.style.top = Length.Percent(4.5f); // below the camera hole
            header.style.left = 0;
            header.style.right = 0;
            header.style.unityTextAlign = TextAnchor.MiddleCenter;
            header.style.color = new Color(1f, 0.8f, 0.3f);
            header.style.fontSize = 11;
            m_PhoneViewport.Add(header);

            // Under the header: the pinned predictions (under PinSeconds left), then the scrolling list in its own
            // clipped area below them.
            var listArea = new VisualElement { pickingMode = PickingMode.Ignore };
            listArea.style.position = Position.Absolute;
            listArea.style.top = Length.Percent(8.5f);
            listArea.style.bottom = 10;
            listArea.style.left = 8;
            listArea.style.right = 8;
            listArea.style.overflow = Overflow.Hidden;
            listArea.style.flexDirection = FlexDirection.Column;
            m_PhoneViewport.Add(listArea);

            m_PinnedList = new VisualElement { pickingMode = PickingMode.Ignore };
            m_PinnedList.style.flexShrink = 0;
            listArea.Add(m_PinnedList);

            var scrollArea = new VisualElement { pickingMode = PickingMode.Ignore };
            scrollArea.style.flexGrow = 1;
            scrollArea.style.flexShrink = 1;
            scrollArea.style.overflow = Overflow.Hidden;
            listArea.Add(scrollArea);

            m_PhoneScroller = new VisualElement { pickingMode = PickingMode.Ignore };
            m_PhoneScroller.style.position = Position.Absolute;
            m_PhoneScroller.style.left = 0;
            m_PhoneScroller.style.right = 0;
            m_PhoneScroller.style.top = 0;
            scrollArea.Add(m_PhoneScroller);

            m_PhoneCopyA = new VisualElement { pickingMode = PickingMode.Ignore };
            m_PhoneCopyB = new VisualElement { pickingMode = PickingMode.Ignore };
            m_PhoneCopyB.style.marginTop = ScrollGap;
            m_PhoneScroller.Add(m_PhoneCopyA);
            m_PhoneScroller.Add(m_PhoneCopyB);

            // Phone frame on top.
            var texture = Resources.Load<Texture2D>(PhoneTexturePath);
            if (texture != null)
            {
                var frame = new Image { image = texture, scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore };
                frame.style.position = Position.Absolute;
                frame.style.left = frame.style.right = frame.style.top = frame.style.bottom = 0;
                phone.Add(frame);
            }
            else
            {
                Debug.LogWarning($"[WagerHUD] Couldn't load Resources/{PhoneTexturePath} - the phone has no frame.");
            }

            // The keys that flip to another player's predictions, on the phone's top corners.
            m_PrevBadge = MakeViewBadge(phone, left: true, out m_PrevKey);
            m_NextBadge = MakeViewBadge(phone, left: false, out m_NextKey);

            // The scrolling part is measured against what's left under the pinned ones, so scrolling needs it laid out.
            scrollArea.RegisterCallback<GeometryChangedEvent>(_ => m_ListAreaHeight = scrollArea.resolvedStyle.height);
        }

        private float m_ListAreaHeight;

        /// <summary>The current wager's rate line: the bottom padding it sits in.</summary>
        private const float RateLineHeight = 18f;

        // =====================================================================================
        // Wiring
        // =====================================================================================

        private void Subscribe()
        {
            WagerManager manager = WagerManager.Instance;
            if (manager == m_Manager) return;
            Unsubscribe();
            m_Manager = manager;
            if (m_Manager == null) return;

            m_Manager.WagersChanged += RefreshTicker;
            m_Manager.BetAccepted += HandleBetAccepted;
            m_Manager.LocalBetRejected += HandleBetRejected;
            m_Manager.WagerSettled += HandleWagerSettled;
            m_Manager.LocalRewardItem += HandleRewardItem;
        }

        private void Unsubscribe()
        {
            if (m_Manager == null) return;
            m_Manager.WagersChanged -= RefreshTicker;
            m_Manager.BetAccepted -= HandleBetAccepted;
            m_Manager.LocalBetRejected -= HandleBetRejected;
            m_Manager.WagerSettled -= HandleWagerSettled;
            m_Manager.LocalRewardItem -= HandleRewardItem;
            m_Manager = null;
        }

        private void Update()
        {
            Subscribe();

            if (Time.unscaledTime >= m_NextRefreshTime)
            {
                m_NextRefreshTime = Time.unscaledTime + 0.2f; // betting countdowns, the phone's progress and times
                RefreshTicker();
                UpdatePhone();
            }

            if (!InGameMenu.IsOpen && !ChatOverlay.CapturesInput)
            {
                if (BoundControls.WasPressed(m_Bindings.Keyboard.ViewPreviousPredictions, m_Bindings.Gamepad.ViewPreviousPredictions)) CycleViewedPlayer(-1);
                else if (BoundControls.WasPressed(m_Bindings.Keyboard.ViewNextPredictions, m_Bindings.Gamepad.ViewNextPredictions)) CycleViewedPlayer(1);
            }
            UpdatePhoneHeader();

            if (!InGameMenu.IsOpen && !ChatOverlay.CapturesInput && Pressed(m_Bindings.Keyboard.BetMultiplier, m_Bindings.Gamepad.BetMultiplier))
            {
                m_MultiplierIndex = (m_MultiplierIndex + 1) % Multipliers.Length;
                RefreshTicker();
            }
            UpdateMultiplierIndicator();

            if (!InGameMenu.IsOpen && !ChatOverlay.CapturesInput && m_Offers.Count > 0)
            {
                if (Pressed(m_Bindings.Keyboard.BetYes, m_Bindings.Gamepad.BetYes)) Answer(0, AnswerKind.Yes);
                else if (Pressed(m_Bindings.Keyboard.BetNo, m_Bindings.Gamepad.BetNo)) Answer(0, AnswerKind.No);
                else if (Pressed(m_Bindings.Keyboard.DismissBet, m_Bindings.Gamepad.DismissBet)) Answer(0, AnswerKind.Dismiss);
            }

            ScrollPhone(Time.unscaledDeltaTime);
            UpdatePies();
            UpdateFlyers();
        }

        /// <summary>Every frame, so the pies sweep smoothly and the red one pulses (the rows themselves refresh every 0.2 s).</summary>
        private void UpdatePies()
        {
            float now = Time.unscaledTime;
            foreach (TickerRow row in m_Rows)
            {
                if (row.WagerId < 0 || row.Pie == null) continue;
                row.Pie.Set(Mathf.Max(0f, row.BettingEnd - now), row.BettingTotal, now);
            }
        }

        // =====================================================================================
        // Ticker
        // =====================================================================================

        private enum AnswerKind { Yes, No, Dismiss }

        private void RefreshTicker()
        {
            m_Offers = new List<WagerManager.WagerView>();
            ulong me = NetworkPlayers.LocalClientId;

            if (m_Manager != null && m_Manager.IsSpawned && ChallengeManager.IsRoundOpenFor(me))
            {
                foreach (WagerManager.WagerView view in m_Manager.GetOpenWagers())
                {
                    if (!view.BettingOpen || m_Dismissed.Contains(view.Id) || m_MySide.ContainsKey(view.Id)) continue;
                    if (view.BettorId != me) continue; // served to someone else (2026-12-14)
                    m_Offers.Add(view);
                }
            }

            bool gamepadHints = UsingGamepad();
            for (int i = 0; i < m_Rows.Count; i++)
            {
                TickerRow row = m_Rows[i];
                if (i >= m_Offers.Count)
                {
                    row.Root.style.display = DisplayStyle.None;
                    row.WagerId = -1;
                    continue;
                }

                WagerManager.WagerView view = m_Offers[i];
                row.Root.style.display = DisplayStyle.Flex;
                row.WagerId = view.Id;
                // The current wager's key words highlighted (2026-12-08); the queued ones plain.
                row.Text.text = i == 0 ? view.HighlightedText : view.Text;
                if (i == 0) FitCurrentText(row.Text);
                if (row.Rate != null && row.Rate.text != (view.RateText ?? "")) row.Rate.text = view.RateText ?? "";

                string yesKey = i == 0 ? KeyHint(m_Bindings.Keyboard.BetYes, m_Bindings.Gamepad.BetYes, gamepadHints) : "";
                string noKey = i == 0 ? KeyHint(m_Bindings.Keyboard.BetNo, m_Bindings.Gamepad.BetNo, gamepadHints) : "";
                string dismissKey = i == 0 ? KeyHint(m_Bindings.Keyboard.DismissBet, m_Bindings.Gamepad.DismissBet, gamepadHints) : "";
                // The current row's buttons show the price of the whole purchase (x the multiplier).
                int shares = i == 0 ? CurrentMultiplier : 1;
                StarLabel.SetButtonText(row.Yes, Loc.F("YES {0}", StarLabel.Amount(view.YesCost * shares)) + yesKey);
                StarLabel.SetButtonText(row.No, Loc.F("NO {0}", StarLabel.Amount(view.NoCost * shares)) + noKey);
                row.Dismiss.text = Loc.T("DISMISS") + dismissKey;

                row.BettingEnd = Time.unscaledTime + view.BettingSecondsLeft;
                row.BettingTotal = view.BettingSecondsTotal > 0f ? view.BettingSecondsTotal : 20f;
                if (row.Multiplier != null)
                {
                    string multKey = KeyHint(m_Bindings.Keyboard.BetMultiplier, m_Bindings.Gamepad.BetMultiplier, gamepadHints);
                    row.Multiplier.text = "x" + CurrentMultiplier + multKey;
                }
            }
        }

        /// <summary>The current wager's text sizes, largest first (16 at most until 2026-12-02; smaller now, at the user's ask).</summary>
        private static readonly float[] CurrentTextSizes = { 14f, 13f, 12f, 11f, 10f };

        /// <summary>A line of text's height, as a multiple of the font size (the game font draws a little tall).</summary>
        private const float LineHeightEms = 1.3f;

        /// <summary>
        /// Picks the current wager's font size: the largest of <see cref="CurrentTextSizes"/> at which the text fits in as
        /// many lines as the row's height holds at that size (2 at 14 px, 3 at 10-11 px in the 54 px it has). Measured as one
        /// line at the size it's drawn at now (a line's width grows in step with the font size), allowing some slack for
        /// where the line breaks fall.
        /// </summary>
        private static void FitCurrentText(Label label)
        {
            if (label == null || string.IsNullOrEmpty(label.text)) return;
            float width = label.resolvedStyle.width;
            float drawnSize = label.resolvedStyle.fontSize;
            if (float.IsNaN(width) || width < 10f || float.IsNaN(drawnSize) || drawnSize <= 0f) return;

            float lineWidth = label.MeasureTextSize(label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x;
            if (float.IsNaN(lineWidth) || lineWidth <= 0f) return;

            float height = label.resolvedStyle.height;
            if (float.IsNaN(height) || height < 10f) height = 54f; // the current row's inside
            float size = CurrentTextSizes[CurrentTextSizes.Length - 1];
            foreach (float candidate in CurrentTextSizes)
            {
                int lines = Mathf.Max(1, Mathf.FloorToInt(height / (candidate * LineHeightEms)));
                float room = width * lines * 0.85f; // that many lines, less what word wrapping wastes
                if (lineWidth * candidate / drawnSize <= room) { size = candidate; break; }
            }
            if (!Mathf.Approximately(drawnSize, size)) label.style.fontSize = size;
        }

        private void Answer(int rowIndex, AnswerKind kind)
        {
            if (rowIndex < 0 || rowIndex >= m_Offers.Count || m_Manager == null) return;
            WagerManager.WagerView view = m_Offers[rowIndex];

            if (kind == AnswerKind.Dismiss)
            {
                m_Dismissed.Add(view.Id);
                m_Manager.Dismiss(view.Id); // an answer too: betting closes once everyone has answered (2026-12-08)
            }
            else
            {
                bool yes = kind == AnswerKind.Yes;
                m_MySide[view.Id] = yes; // off the ticker straight away (back on if the master turns it down)
                m_AnsweredText[view.Id] = view.Text;
                m_AnsweredSubject[view.Id] = view.SubjectId;
                m_Manager.PlaceBet(view.Id, yes, rowIndex == 0 ? CurrentMultiplier : 1);
            }
            RefreshTicker();
        }

        private int CurrentMultiplier => Multipliers[Mathf.Clamp(m_MultiplierIndex, 0, Multipliers.Length - 1)];

        private void HandleBetAccepted(int playerId, int wagerId, bool yes, int shares, int cost)
        {
            string text = null;
            ulong subject = 0;
            bool knownSubject = false;
            bool mine = (ulong)playerId == NetworkPlayers.LocalClientId;
            if (mine)
            {
                m_AnsweredText.TryGetValue(wagerId, out text);
                knownSubject = m_AnsweredSubject.TryGetValue(wagerId, out subject);
                m_MySide[wagerId] = yes;
            }
            if (m_Manager != null && m_Manager.TryGetWagerInfo(wagerId, out string liveText, out ulong liveSubject))
            {
                text ??= liveText;
                if (!knownSubject) subject = liveSubject;
            }

            // One entry per prediction.
            List<PhoneEntry> list = EntriesOf(playerId);
            PhoneEntry entry = list.Find(e => e.WagerId == wagerId);
            if (entry == null)
            {
                entry = new PhoneEntry { WagerId = wagerId, BettorId = playerId, SubjectId = subject, Text = text ?? Loc.T("Prediction"), Yes = yes };
                list.Add(entry);
                if (mine) m_PhoneEntries.Add(entry);
            }
            entry.Shares += shares;
            entry.Cost += cost;
            RefreshPhone(keepScroll: true); // only rebuilds if the page it shows changed
            if (mine) RefreshTicker();
        }

        private List<PhoneEntry> EntriesOf(int playerId)
        {
            if (!m_PhoneByPlayer.TryGetValue(playerId, out List<PhoneEntry> list))
            {
                list = new List<PhoneEntry>();
                m_PhoneByPlayer[playerId] = list;
            }
            return list;
        }

        /// <summary>The phone's ON ME page (2026-12-14): every open prediction anyone holds on this player.</summary>
        private const int OnMePage = -2;

        /// <summary>
        /// The phone's page: -1 = this player's own, <see cref="OnMePage"/>, or another player's id (their predictions on
        /// this player).
        /// </summary>
        private int ViewedPage => m_ViewedPlayer;

        /// <summary>The pages to flip through: own, ON ME (with anyone else here), then the others in scoreboard order.</summary>
        private static List<int> PhonePages()
        {
            var pages = new List<int> { -1 };
            List<ulong> order = PlayerOrder();
            ulong me = NetworkPlayers.LocalClientId;
            if (order.Count > 1) pages.Add(OnMePage);
            foreach (ulong id in order)
            {
                if (id != me) pages.Add((int)id);
            }
            return pages;
        }

        /// <summary>What the phone's page lists.</summary>
        private List<PhoneEntry> ViewedEntries()
        {
            ulong me = NetworkPlayers.LocalClientId;
            if (m_ViewedPlayer == OnMePage)
            {
                var onMe = new List<PhoneEntry>();
                foreach (KeyValuePair<int, List<PhoneEntry>> pair in m_PhoneByPlayer)
                {
                    if ((ulong)pair.Key == me) continue;
                    foreach (PhoneEntry entry in pair.Value)
                    {
                        if (entry.SubjectId == me) onMe.Add(entry);
                    }
                }
                return onMe;
            }
            if (m_ViewedPlayer >= 0) return EntriesOf(m_ViewedPlayer).FindAll(e => e.SubjectId == me);
            return EntriesOf((int)me);
        }

        /// <summary>The players to flip through: scoreboard order (join order without a HUD).</summary>
        private static List<ulong> PlayerOrder()
        {
            var order = new List<ulong>();
            if (CoreHUD.Local != null && CoreHUD.Local.ScoreboardOrder.Count > 0) order.AddRange(CoreHUD.Local.ScoreboardOrder);
            else order.AddRange(NetworkPlayers.Ids);
            return order;
        }

        private void CycleViewedPlayer(int step)
        {
            List<int> pages = PhonePages();
            if (pages.Count < 2) return;
            int index = pages.IndexOf(m_ViewedPlayer);
            if (index < 0) index = 0;
            index = ((index + step) % pages.Count + pages.Count) % pages.Count;
            m_ViewedPlayer = pages[index];
            RefreshPhone();
        }

        private void UpdatePhoneHeader()
        {
            if (m_PhoneHeader == null) return;

            // Someone left (or everyone else did, for ON ME): back to this player's own.
            List<ulong> order = PlayerOrder();
            if ((m_ViewedPlayer >= 0 && !order.Contains((ulong)m_ViewedPlayer)) || (m_ViewedPlayer == OnMePage && order.Count < 2))
            {
                m_ViewedPlayer = -1;
                RefreshPhone();
            }

            string name = m_ViewedPlayer == OnMePage ? Loc.T("ON ME")
                        : NetworkPlayers.GetDisplayName(m_ViewedPlayer >= 0 ? (ulong)m_ViewedPlayer : NetworkPlayers.LocalClientId);
            if (m_PhoneHeader.text != name) m_PhoneHeader.text = name;
            m_PhoneHeader.style.color = m_ViewedPlayer == OnMePage ? new Color(0.55f, 1f, 0.6f)
                                      : m_ViewedPlayer < 0 ? new Color(1f, 0.8f, 0.3f) : new Color(0.55f, 0.85f, 1f);

            bool show = order.Count > 1;
            DisplayStyle display = show ? DisplayStyle.Flex : DisplayStyle.None;
            m_PrevBadge.style.display = display;
            m_NextBadge.style.display = display;
            if (!show || m_Bindings == null) return;

            bool gamepad = UsingGamepad();
            SetBadgeKey(m_PrevKey, gamepad ? m_Bindings.Gamepad.ViewPreviousPredictions : m_Bindings.Keyboard.ViewPreviousPredictions, gamepad);
            SetBadgeKey(m_NextKey, gamepad ? m_Bindings.Gamepad.ViewNextPredictions : m_Bindings.Keyboard.ViewNextPredictions, gamepad);
        }

        private static void SetBadgeKey(Label label, string control, bool gamepad)
        {
            KeyBadge.SetShape(label.parent, 34, gamepad); // circle on a gamepad, a key's rounded square on keyboard
            // The arrow beside the badge gives the direction, so a d-pad button just says D-Pad.
            string text = gamepad
                ? (control != null && control.StartsWith("dpad/") ? Loc.T("D-Pad") : ControlNames.Gamepad(control))
                : ControlNames.Keyboard(control);
            text ??= "";
            if (label.text != text) label.text = text;
            label.style.fontSize = text.Length <= 2 ? 16 : text.Length <= 5 ? 11 : 9;
        }

        /// <summary>A white key badge (like the item slot's) hanging off a top corner of the phone, with an arrow.</summary>
        /// <summary>
        /// The purchase multiplier indicator: the Purchase Multiplier key's badge, then x1 x2 x3 with a box round the one
        /// in use (it pops when it changes). Sits just left of LIVES in the top-right corner (placed each frame from
        /// where LivesHUD's "lives" element is), or in the corner itself when LIVES isn't showing.
        /// </summary>
        private void BuildMultiplierIndicator(VisualElement root)
        {
            m_MultIndicator = new VisualElement { name = "purchase-multiplier", pickingMode = PickingMode.Ignore };
            m_MultIndicator.style.position = Position.Absolute;
            m_MultIndicator.style.right = 22;
            m_MultIndicator.style.top = 18;
            m_MultIndicator.style.flexDirection = FlexDirection.Row;
            m_MultIndicator.style.alignItems = Align.Center;
            root.Add(m_MultIndicator);

            VisualElement badge = KeyBadge.Make(MultBadgeSize, out m_MultKey);
            badge.style.marginRight = 6;
            m_MultIndicator.Add(badge);

            m_MultSteps.Clear();
            foreach (int multiplier in Multipliers)
            {
                var step = new Label("x" + multiplier) { pickingMode = PickingMode.Ignore };
                step.style.fontSize = MultFontSize;
                step.style.color = Color.white;
                step.style.unityFontStyleAndWeight = FontStyle.Bold;
                step.style.unityTextOutlineWidth = 2f;
                step.style.unityTextOutlineColor = Color.black;
                step.style.unityTextAlign = TextAnchor.MiddleCenter;
                step.style.marginLeft = step.style.marginRight = 2;
                step.style.paddingLeft = step.style.paddingRight = 6;
                step.style.paddingTop = step.style.paddingBottom = 0;
                step.style.transformOrigin = new TransformOrigin(Length.Percent(50), Length.Percent(50));
                ItemTile.SetRadius(step, 6f);
                ItemTile.SetBorder(step, 3f, Color.clear); // always 3 px, so the box doesn't shift the row
                m_MultSteps.Add(step);
                m_MultIndicator.Add(step);
            }

            GameFont.Apply(m_MultIndicator);
        }

        private void UpdateMultiplierIndicator()
        {
            if (m_MultIndicator == null) return;

            if (m_Bindings != null) KeyBadge.SetKey(m_MultKey, MultBadgeSize, m_Bindings.Keyboard.BetMultiplier, m_Bindings.Gamepad.BetMultiplier);

            int current = Mathf.Clamp(m_MultiplierIndex, 0, m_MultSteps.Count - 1);
            if (current != m_MultShown)
            {
                if (m_MultShown >= 0) m_MultPopStart = Time.unscaledTime;
                m_MultShown = current;
                for (int i = 0; i < m_MultSteps.Count; i++)
                {
                    bool selected = i == current;
                    Label step = m_MultSteps[i];
                    ItemTile.SetBorder(step, 3f, selected ? Color.white : Color.clear);
                    step.style.backgroundColor = selected ? new Color(0f, 0f, 0f, 0.35f) : Color.clear;
                    step.style.opacity = selected ? 1f : 0.6f;
                    step.style.scale = new Scale(Vector2.one);
                }
            }

            float pop = (Time.unscaledTime - m_MultPopStart) / MultPopSeconds;
            float scale = pop >= 0f && pop < 1f ? 1f + 0.35f * Mathf.Exp(-5f * pop) * Mathf.Cos(pop * Mathf.PI * 2f) : 1f;
            if (current < m_MultSteps.Count) m_MultSteps[current].style.scale = new Scale(new Vector2(scale, scale));

            // Just left of LIVES, centred on it.
            VisualElement lives = m_HudRoot?.Q("lives");
            Rect area = m_HudRoot != null ? m_HudRoot.layout : default;
            Rect own = m_MultIndicator.layout;
            if (lives != null && lives.resolvedStyle.display == DisplayStyle.Flex && lives.layout.width > 1f && area.width > 1f && !float.IsNaN(own.height))
            {
                m_MultIndicator.style.right = area.width - lives.layout.xMin + 10f;
                m_MultIndicator.style.top = lives.layout.center.y - own.height * 0.5f;
            }
            else
            {
                m_MultIndicator.style.right = 22;
                m_MultIndicator.style.top = 18;
            }
        }

        private static VisualElement MakeViewBadge(VisualElement phone, bool left, out Label key)
        {
            var holder = new VisualElement { pickingMode = PickingMode.Ignore };
            holder.style.position = Position.Absolute;
            holder.style.top = -12;
            if (left) holder.style.left = -12; else holder.style.right = -12;
            holder.style.flexDirection = left ? FlexDirection.Row : FlexDirection.RowReverse;
            holder.style.alignItems = Align.Center;

            var badge = new VisualElement { pickingMode = PickingMode.Ignore };
            badge.style.minWidth = 34;
            badge.style.height = 34;
            badge.style.paddingLeft = 4;
            badge.style.paddingRight = 4;
            badge.style.alignItems = Align.Center;
            badge.style.justifyContent = Justify.Center;
            badge.style.backgroundColor = Color.white;
            KeyBadge.SetShape(badge, 34, UsingGamepad(), force: true);
            ItemTile.SetBorder(badge, 2.5f, Color.black);
            key = new Label { pickingMode = PickingMode.Ignore };
            key.style.color = Color.black;
            key.style.unityFontStyleAndWeight = FontStyle.Bold;
            key.style.unityTextAlign = TextAnchor.MiddleCenter;
            badge.Add(key);
            holder.Add(badge);

            var arrow = new Label(left ? "<" : ">") { pickingMode = PickingMode.Ignore };
            arrow.style.fontSize = 22;
            arrow.style.color = Color.white;
            arrow.style.unityFontStyleAndWeight = FontStyle.Bold;
            arrow.style.unityTextOutlineWidth = 2f;
            arrow.style.unityTextOutlineColor = Color.black;
            arrow.style.marginLeft = 3;
            arrow.style.marginRight = 3;
            holder.Add(arrow);

            phone.Add(holder);
            return holder;
        }

        private void HandleBetRejected(int wagerId, string reason)
        {
            m_MySide.Remove(wagerId); // back on the ticker, if it's still open
            m_Notify?.Invoke(Loc.T(reason));
            RefreshTicker();
        }

        private void HandleWagerSettled(int wagerId, bool yesWon, bool refunded)
        {
            m_Dismissed.Remove(wagerId);
            m_MySide.Remove(wagerId);
            m_AnsweredText.Remove(wagerId);
            m_AnsweredSubject.Remove(wagerId);

            // Where its phone row is, before the phone drops it - a win's "+100★" flies from there.
            Rect from = PhoneRowRect(wagerId);

            foreach (List<PhoneEntry> list in m_PhoneByPlayer.Values) list.RemoveAll(e => e.WagerId == wagerId);
            RefreshPhone(keepScroll: true);

            PhoneEntry entry = m_PhoneEntries.Find(e => e.WagerId == wagerId);
            if (entry == null) return;
            m_PhoneEntries.Remove(entry);

            if (refunded)
            {
                m_Notify?.Invoke(Loc.F("Refunded {0}: {1}", StarLabel.Amount(entry.Cost), entry.Text));
            }
            else if (entry.Yes == yesWon)
            {
                int won = WagerManager.SharePayout * entry.Shares;
                m_Notify?.Invoke(Loc.F("WON +{0}: {1}", StarLabel.Amount(won), entry.Text));
                LaunchFlyer(MakeStarFlyerContent(won), from, CoreHUD.Local != null ? CoreHUD.Local.LocalScoreElement : null);
            }
            else
            {
                m_Notify?.Invoke(Loc.F("Lost {0}: {1}", StarLabel.Amount(entry.Cost), entry.Text));
            }
        }

        // =====================================================================================
        // Phone
        // =====================================================================================

        /// <summary>Rebuilds the phone's list now (a bet came in or settled, or it's showing someone else).</summary>
        private void RefreshPhone(bool keepScroll = false)
        {
            m_PhoneLayoutKey = null;
            if (!keepScroll) m_ScrollOffset = 0f;
            UpdatePhone();
        }

        /// <summary>
        /// Puts the viewed player's predictions in order (time left, soonest first; challenge ones last), pins the
        /// ones under <see cref="PinSeconds"/>, rebuilds the list only when that order changes, and refreshes every
        /// entry's progress and time.
        /// </summary>
        private void UpdatePhone()
        {
            if (m_PhoneCopyA == null) return;

            List<PhoneEntry> entries = ViewedEntries();
            var rows = new List<(PhoneEntry Entry, WagerManager.WagerProgress Progress, bool Known)>(entries.Count);
            foreach (PhoneEntry entry in entries)
            {
                WagerManager.WagerProgress progress = default;
                bool known = m_Manager != null && m_Manager.TryGetProgress(entry.WagerId, out progress);
                if (!known) progress.SecondsLeft = float.PositiveInfinity;
                rows.Add((entry, progress, known));
            }
            rows.Sort((a, b) =>
            {
                int byTime = a.Progress.SecondsLeft.CompareTo(b.Progress.SecondsLeft);
                return byTime != 0 ? byTime : a.Entry.WagerId.CompareTo(b.Entry.WagerId);
            });

            var key = new System.Text.StringBuilder();
            key.Append(ViewedPage).Append(':');
            foreach (var row in rows)
            {
                key.Append(row.Entry.WagerId).Append(row.Progress.SecondsLeft < PinSeconds ? 'p' : 's')
                   .Append(row.Entry.Shares).Append(',');
            }

            if (key.ToString() != m_PhoneLayoutKey)
            {
                m_PhoneLayoutKey = key.ToString();
                m_PinnedList.Clear();
                m_PhoneCopyA.Clear();
                m_PhoneCopyB.Clear();
                m_LiveLabels.Clear();

                if (rows.Count == 0)
                {
                    var empty = new Label(Loc.T("No active predictions"));
                    empty.style.color = new Color(0.6f, 0.6f, 0.65f);
                    empty.style.fontSize = 11;
                    empty.style.unityTextAlign = TextAnchor.MiddleCenter;
                    empty.style.marginTop = 8;
                    m_PhoneCopyA.Add(empty);
                }
                bool showBettor = ViewedPage == OnMePage;
                foreach (var row in rows)
                {
                    if (row.Progress.SecondsLeft < PinSeconds)
                    {
                        m_PinnedList.Add(MakePhoneItem(row.Entry, pinned: true, showBettor));
                    }
                    else
                    {
                        m_PhoneCopyA.Add(MakePhoneItem(row.Entry, pinned: false, showBettor));
                        m_PhoneCopyB.Add(MakePhoneItem(row.Entry, pinned: false, showBettor));
                    }
                }
            }

            // Live numbers.
            foreach (var row in rows)
            {
                string progress = row.Known ? ProgressText(row.Progress) : "";
                string time = row.Known ? TimeText(row.Progress.SecondsLeft) : "";
                foreach (var labels in m_LiveLabels)
                {
                    if (labels.WagerId != row.Entry.WagerId) continue;
                    if (labels.Progress.text != progress) labels.Progress.text = progress;
                    if (labels.Time.text != time) labels.Time.text = time;
                }
            }
        }

        /// <summary>
        /// One prediction on the phone:
        ///   (Chris)                                      <- ON ME only: who holds it (2026-12-14)
        ///   Will Player 1 jump 5 times in the next 15 seconds?
        ///   3/5          YES x2          5s
        /// </summary>
        private VisualElement MakePhoneItem(PhoneEntry entry, bool pinned, bool showBettor = false)
        {
            var item = new VisualElement();
            item.style.marginBottom = 8;
            item.style.paddingBottom = 6;
            item.style.borderBottomWidth = 1;
            item.style.borderBottomColor = new Color(1f, 1f, 1f, 0.12f);
            if (pinned)
            {
                item.style.backgroundColor = new Color(1f, 0.55f, 0.2f, 0.12f);
                item.style.paddingLeft = item.style.paddingRight = 3;
                item.style.paddingTop = 2;
            }

            if (showBettor)
            {
                var bettor = new Label(NetworkPlayers.GetDisplayName((ulong)entry.BettorId)) { enableRichText = false };
                bettor.style.color = new Color(0.55f, 0.85f, 1f);
                bettor.style.fontSize = 10;
                bettor.style.unityFontStyleAndWeight = FontStyle.Bold;
                bettor.style.marginBottom = 1;
                item.Add(bettor);
            }

            var text = new Label(entry.Text);
            text.style.color = Color.white;
            text.style.fontSize = 10;
            text.style.whiteSpace = WhiteSpace.Normal;
            item.Add(text);

            var line = new VisualElement();
            line.style.flexDirection = FlexDirection.Row;
            line.style.justifyContent = Justify.SpaceBetween;
            line.style.alignItems = Align.Center;
            line.style.marginTop = 3;
            item.Add(line);

            var progress = new Label("");
            progress.style.color = new Color(1f, 0.85f, 0.4f);
            progress.style.fontSize = 11;
            progress.style.minWidth = 46;
            line.Add(progress);

            var chip = new Label(Loc.T(entry.Yes ? "YES" : "NO") + (entry.Shares > 1 ? " x" + entry.Shares : ""));
            chip.style.paddingLeft = 6;
            chip.style.paddingRight = 6;
            chip.style.paddingTop = 1;
            chip.style.paddingBottom = 1;
            chip.style.fontSize = 10;
            chip.style.color = Color.white;
            chip.style.backgroundColor = entry.Yes ? YesColor : NoColor;
            line.Add(chip);

            var time = new Label("");
            time.style.color = pinned ? new Color(1f, 0.55f, 0.4f) : new Color(0.75f, 0.75f, 0.8f);
            time.style.fontSize = 11;
            time.style.minWidth = 46;
            time.style.unityTextAlign = TextAnchor.MiddleRight;
            line.Add(time);

            m_LiveLabels.Add((entry.WagerId, progress, time));
            return item;
        }

        // =====================================================================================
        // Pop-ups (2026-12-14): "+100★" to the score, "+🎁" to the item slot
        // =====================================================================================

        private const float FlyPopSeconds = 0.3f;
        private const float FlyHoldSeconds = 0.35f;
        private const float FlyTravelSeconds = 0.6f;
        private const float BurstSeconds = 0.45f;
        private const string GiftTexturePath = "Icons/Gift";
        private static readonly Color FlyGold = new Color(1f, 0.82f, 0.25f);
        private static Texture2D s_GiftTexture;

        private class Flyer
        {
            public VisualElement Box;
            public VisualElement Target;
            public Vector2 From;
            public float Start;
        }

        private readonly List<Flyer> m_Flyers = new List<Flyer>();
        private readonly List<(VisualElement Ring, Vector2 At, float Start)> m_Bursts = new List<(VisualElement, Vector2, float)>();

        /// <summary>A prediction on this player won and they were rolled an item: "+🎁" flies to the item slot if it went in.</summary>
        private void HandleRewardItem(int wagerId, ItemId item, bool granted)
        {
            if (!granted) return; // slot wasn't empty: it just fails (use your items, don't hoard)
            Rect from = PhoneRowRect(wagerId);
            LaunchFlyer(MakeGiftFlyerContent(), from, m_HudRoot?.Q("item-slot"));
        }

        /// <summary>
        /// The wager's row on the phone, if it's showing and in view (in world space), else the phone's screen - where a
        /// pop-up starts.
        /// </summary>
        private Rect PhoneRowRect(int wagerId)
        {
            Rect screen = m_PhoneViewport != null ? m_PhoneViewport.worldBound : default;
            foreach (var labels in m_LiveLabels)
            {
                if (labels.WagerId != wagerId) continue;
                VisualElement item = labels.Progress.parent?.parent;
                if (item == null || item.panel == null || item.resolvedStyle.display == DisplayStyle.None) continue;
                Rect rect = item.worldBound;
                if (float.IsNaN(rect.x) || rect.width < 1f) continue;
                if (screen.width > 1f && !screen.Contains(rect.center)) continue; // scrolled out of view
                return rect;
            }
            return screen;
        }

        private static VisualElement MakeStarFlyerContent(int amount)
        {
            var label = new StarLabel("+" + StarLabel.Amount(amount), Justify.Center);
            label.style.fontSize = 24;
            label.style.color = FlyGold;
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            label.style.unityTextOutlineWidth = 1.2f;
            label.style.unityTextOutlineColor = new Color(0.15f, 0.08f, 0f, 1f);
            label.style.flexWrap = Wrap.NoWrap;
            return label;
        }

        private static VisualElement MakeGiftFlyerContent()
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;

            var plus = new Label("+") { pickingMode = PickingMode.Ignore };
            plus.style.fontSize = 26;
            plus.style.color = FlyGold;
            plus.style.unityFontStyleAndWeight = FontStyle.Bold;
            plus.style.unityTextOutlineWidth = 1.2f;
            plus.style.unityTextOutlineColor = new Color(0.15f, 0.08f, 0f, 1f);
            plus.style.marginRight = 2;
            row.Add(plus);

            if (s_GiftTexture == null) s_GiftTexture = Resources.Load<Texture2D>(GiftTexturePath);
            if (s_GiftTexture != null)
            {
                var icon = new Image { image = s_GiftTexture, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                icon.style.width = 34;
                icon.style.height = 34;
                row.Add(icon);
            }
            else
            {
                var word = new Label(Loc.T("Item")) { pickingMode = PickingMode.Ignore };
                word.style.fontSize = 22;
                word.style.color = FlyGold;
                word.style.unityFontStyleAndWeight = FontStyle.Bold;
                row.Add(word);
            }
            return row;
        }

        /// <summary>
        /// A pop-up box: bursts out of <paramref name="fromWorld"/> (overshooting, then settling), hangs a moment, then
        /// arcs up and over to <paramref name="target"/>, shrinking, and a gold ring flashes there as it lands. Nothing
        /// happens if the target isn't on screen.
        /// </summary>
        private void LaunchFlyer(VisualElement content, Rect fromWorld, VisualElement target)
        {
            if (m_HudRoot == null || m_HudRoot.panel == null || content == null || target == null || target.panel == null) return;
            if (target.resolvedStyle.display == DisplayStyle.None || target.worldBound.width < 1f) return;
            if (float.IsNaN(fromWorld.x) || fromWorld.width < 1f) return;

            var box = new VisualElement { pickingMode = PickingMode.Ignore };
            box.style.position = Position.Absolute;
            box.style.flexDirection = FlexDirection.Row;
            box.style.alignItems = Align.Center;
            box.style.paddingLeft = box.style.paddingRight = 12;
            box.style.paddingTop = box.style.paddingBottom = 4;
            box.style.backgroundColor = new Color(0.08f, 0.09f, 0.14f, 0.92f);
            ItemTile.SetRadius(box, 10f);
            ItemTile.SetBorder(box, 2.5f, FlyGold);
            box.style.translate = new Translate(Length.Percent(-50), Length.Percent(-50));
            box.style.transformOrigin = new TransformOrigin(Length.Percent(50), Length.Percent(50));
            box.style.scale = new Scale(Vector2.zero);
            box.Add(content);

            Vector2 from = m_HudRoot.WorldToLocal(fromWorld.center);
            box.style.left = from.x;
            box.style.top = from.y;
            m_HudRoot.Add(box);
            GameFont.Apply(box);
            m_Flyers.Add(new Flyer { Box = box, Target = target, From = from, Start = Time.unscaledTime });
        }

        private void UpdateFlyers()
        {
            float now = Time.unscaledTime;
            for (int i = m_Flyers.Count - 1; i >= 0; i--)
            {
                Flyer flyer = m_Flyers[i];
                float t = now - flyer.Start;
                bool targetGone = flyer.Target == null || flyer.Target.panel == null;
                if (flyer.Box.panel == null || targetGone || t >= FlyPopSeconds + FlyHoldSeconds + FlyTravelSeconds)
                {
                    if (!targetGone && flyer.Box.panel != null) Burst(m_HudRoot.WorldToLocal(flyer.Target.worldBound.center));
                    flyer.Box.RemoveFromHierarchy();
                    m_Flyers.RemoveAt(i);
                    continue;
                }

                Vector2 to = m_HudRoot.WorldToLocal(flyer.Target.worldBound.center); // follows it if it moves
                Vector2 hold = flyer.From + new Vector2(0f, -18f);
                Vector2 position;
                float scale, opacity = 1f;
                if (t < FlyPopSeconds)
                {
                    float u = t / FlyPopSeconds;
                    scale = EaseOutBack(u) * 1.15f;
                    position = Vector2.Lerp(flyer.From, hold, u);
                }
                else if (t < FlyPopSeconds + FlyHoldSeconds)
                {
                    float u = (t - FlyPopSeconds) / FlyHoldSeconds;
                    scale = Mathf.Lerp(1.15f, 1f, u);
                    position = hold;
                }
                else
                {
                    float u = (t - FlyPopSeconds - FlyHoldSeconds) / FlyTravelSeconds;
                    float e = u * u; // speeds up into the target
                    // Up and over: a curve through a point above both ends.
                    Vector2 control = new Vector2(Mathf.Lerp(hold.x, to.x, 0.35f), Mathf.Min(hold.y, to.y) - 90f);
                    position = (1f - e) * (1f - e) * hold + 2f * (1f - e) * e * control + e * e * to;
                    scale = Mathf.Lerp(1f, 0.5f, e);
                    if (u > 0.8f) opacity = Mathf.Lerp(1f, 0.3f, (u - 0.8f) / 0.2f);
                }
                flyer.Box.style.left = position.x;
                flyer.Box.style.top = position.y;
                flyer.Box.style.scale = new Scale(new Vector2(scale, scale));
                flyer.Box.style.opacity = opacity;
            }

            for (int i = m_Bursts.Count - 1; i >= 0; i--)
            {
                var burst = m_Bursts[i];
                float u = (now - burst.Start) / BurstSeconds;
                if (u >= 1f || burst.Ring.panel == null)
                {
                    burst.Ring.RemoveFromHierarchy();
                    m_Bursts.RemoveAt(i);
                    continue;
                }
                float size = Mathf.Lerp(16f, 84f, 1f - (1f - u) * (1f - u));
                burst.Ring.style.width = size;
                burst.Ring.style.height = size;
                burst.Ring.style.left = burst.At.x - size * 0.5f;
                burst.Ring.style.top = burst.At.y - size * 0.5f;
                ItemTile.SetRadius(burst.Ring, size * 0.5f);
                burst.Ring.style.opacity = 1f - u;
            }
        }

        /// <summary>A gold ring that flashes out from where a pop-up landed.</summary>
        private void Burst(Vector2 at)
        {
            if (m_HudRoot == null) return;
            var ring = new VisualElement { pickingMode = PickingMode.Ignore };
            ring.style.position = Position.Absolute;
            ItemTile.SetBorder(ring, 3f, FlyGold);
            ring.style.backgroundColor = new Color(1f, 0.85f, 0.3f, 0.18f);
            m_HudRoot.Add(ring);
            m_Bursts.Add((ring, at, Time.unscaledTime));
        }

        private static float EaseOutBack(float u)
        {
            const float c1 = 1.70158f, c3 = c1 + 1f;
            float v = u - 1f;
            return 1f + c3 * v * v * v + c1 * v * v;
        }

        /// <summary>"3/5", or "3.2/5" for seconds.</summary>
        private static string ProgressText(WagerManager.WagerProgress p)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            string done = p.IsSeconds ? Mathf.Min(p.Done, p.Target).ToString("0.0", c) : Mathf.FloorToInt(Mathf.Min(p.Done, p.Target)).ToString(c);
            string target = p.IsSeconds ? p.Target.ToString("0.#", c) : Mathf.RoundToInt(p.Target).ToString(c);
            return done + "/" + target;
        }

        /// <summary>"5s", "1:20", or N/A for challenge ones (they run until the challenge ends).</summary>
        private static string TimeText(float seconds)
        {
            if (float.IsInfinity(seconds)) return Loc.T("N/A");
            int whole = Mathf.Max(0, Mathf.CeilToInt(seconds));
            return whole >= 60 ? $"{whole / 60}:{whole % 60:00}" : whole + "s";
        }

        /// <summary>When the bets don't fit, scrolls the list up in an endless loop (two copies, back to back).</summary>
        private void ScrollPhone(float deltaTime)
        {
            if (m_PhoneScroller == null) return;

            float contentHeight = m_PhoneCopyA.resolvedStyle.height;
            bool overflowing = !float.IsNaN(contentHeight) && m_ListAreaHeight > 0f && contentHeight > m_ListAreaHeight;

            m_PhoneCopyB.style.display = overflowing ? DisplayStyle.Flex : DisplayStyle.None;
            if (!overflowing)
            {
                m_ScrollOffset = 0f;
                m_PhoneScroller.style.top = 0;
                return;
            }

            float loop = contentHeight + ScrollGap;
            float speed = Mathf.Max(MinScrollSpeed, loop / ScrollLoopSeconds);
            m_ScrollOffset = (m_ScrollOffset + speed * deltaTime) % loop;
            m_PhoneScroller.style.top = -m_ScrollOffset;
        }

        // =====================================================================================
        // Keys
        // =====================================================================================

        /// <summary>The saved Wager key (keyboard) or button (gamepad) was pressed this frame.</summary>
        private static bool Pressed(string keyboardControl, string gamepadControl)
        {
            if (Keyboard.current != null && !string.IsNullOrEmpty(keyboardControl))
            {
                var key = Keyboard.current.TryGetChildControl<KeyControl>(keyboardControl);
                if (key != null && key.wasPressedThisFrame) return true;
            }

            Gamepad pad = Gamepad.current;
            if (pad != null && !string.IsNullOrEmpty(gamepadControl) && Application.isFocused)
            {
                ButtonControl button = FindButton(pad, gamepadControl);
                if (button != null && button.wasPressedThisFrame) return true;
            }
            return false;
        }

        private static ButtonControl FindButton(Gamepad pad, string name)
        {
            var direct = pad.TryGetChildControl<ButtonControl>(name);
            if (direct != null) return direct;
            foreach (InputControl control in pad.allControls)
            {
                if (control is ButtonControl button && control.name == name) return button;
            }
            return null;
        }

        private static bool UsingGamepad()
        {
            Gamepad pad = Gamepad.current;
            if (pad == null) return false;
            Keyboard keyboard = Keyboard.current;
            return keyboard == null || pad.lastUpdateTime > keyboard.lastUpdateTime;
        }

        private static string KeyHint(string keyboardControl, string gamepadControl, bool gamepad)
        {
            // Same labels as the Change Keybindings screen (L1/R1/L2/R2, Nintendo-style face buttons).
            string name = gamepad ? ControlNames.Gamepad(gamepadControl) : ControlNames.Keyboard(keyboardControl);
            return string.IsNullOrEmpty(name) ? "" : $"  [{name}]";
        }
    }

    /// <summary>
    /// The ticker's betting countdown (2026-12-08, the user's mockup): a little pie that starts as a full green circle
    /// and is eaten away clockwise from the top as betting time runs out - yellow from <see cref="YellowSeconds"/> left,
    /// red from <see cref="RedSeconds"/>, pulsing while red. 2026-12-14 (20 s betting): green 10 s, yellow 6 s, red 4 s.
    /// </summary>
    public class WagerPieTimer : VisualElement
    {
        public const float YellowSeconds = 10f;
        public const float RedSeconds = 4f;

        private static readonly Color Green = new Color(0.15f, 0.72f, 0.2f);
        private static readonly Color Yellow = new Color(1f, 0.8f, 0.1f);
        private static readonly Color Red = new Color(0.9f, 0.12f, 0.1f);

        private float m_Fraction = 1f;
        private Color m_Color = Green;

        public WagerPieTimer(float size)
        {
            pickingMode = PickingMode.Ignore;
            style.width = size;
            style.height = size;
            style.flexShrink = 0;
            style.transformOrigin = new TransformOrigin(Length.Percent(50), Length.Percent(50));
            generateVisualContent += Draw;
        }

        /// <param name="secondsLeft">Betting time left.</param>
        /// <param name="totalSeconds">How long betting was open for (a full circle).</param>
        /// <param name="time">The clock the pulse runs on.</param>
        public void Set(float secondsLeft, float totalSeconds, float time)
        {
            float fraction = totalSeconds > 0f ? Mathf.Clamp01(secondsLeft / totalSeconds) : 0f;
            Color color = secondsLeft <= RedSeconds ? Red : secondsLeft <= YellowSeconds ? Yellow : Green;
            if (Mathf.Abs(fraction - m_Fraction) > 0.002f || color != m_Color)
            {
                m_Fraction = fraction;
                m_Color = color;
                MarkDirtyRepaint();
            }

            float pulse = secondsLeft > 0f && secondsLeft <= RedSeconds ? 1f + 0.2f * Mathf.Abs(Mathf.Sin(time * Mathf.PI * 2.5f)) : 1f;
            style.scale = new Scale(new Vector2(pulse, pulse));
        }

        private void Draw(MeshGenerationContext context)
        {
            Rect rect = contentRect;
            float radius = Mathf.Min(rect.width, rect.height) * 0.5f - 1f;
            if (radius <= 0f) return;
            Vector2 center = rect.center;
            Painter2D painter = context.painter2D;

            // A faint disc behind, so the eaten-away part still reads as part of the timer.
            painter.fillColor = new Color(0f, 0f, 0f, 0.12f);
            painter.BeginPath();
            painter.Arc(center, radius, Angle.Degrees(0f), Angle.Degrees(360f));
            painter.Fill();

            if (m_Fraction > 0.001f)
            {
                painter.fillColor = m_Color;
                painter.BeginPath();
                if (m_Fraction >= 0.999f)
                {
                    painter.Arc(center, radius, Angle.Degrees(0f), Angle.Degrees(360f));
                }
                else
                {
                    // What's left: from where the used-up part ends (clockwise from 12 o'clock) round to 12 o'clock.
                    painter.MoveTo(center);
                    painter.Arc(center, radius, Angle.Degrees(-90f + 360f * (1f - m_Fraction)), Angle.Degrees(270f));
                    painter.ClosePath();
                }
                painter.Fill();
            }

            painter.strokeColor = new Color(0f, 0f, 0f, 0.55f);
            painter.lineWidth = 1.2f;
            painter.BeginPath();
            painter.Arc(center, radius, Angle.Degrees(0f), Angle.Degrees(360f));
            painter.Stroke();
        }
    }
}
