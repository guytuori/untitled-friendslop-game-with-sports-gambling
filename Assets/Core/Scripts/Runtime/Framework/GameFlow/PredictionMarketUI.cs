using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Round Results screen's Predictions Market (2026-12-11, replacing the item shop): the round's three team wagers
    /// (<see cref="PredictionMarket"/>), each with BUY YES / BUY NO at its price, and NO PURCHASE. A price above what the
    /// player will start the next round with can't be bought. Choosing reports through <see cref="Chosen"/> (offer index and
    /// side, or -1 for No Purchase) and locks the panel. Until the master's offers arrive it says so and keeps asking for
    /// them; if none come, only No Purchase is left.
    ///
    /// Keyboard / gamepad: up and down go through the wagers (and No Purchase, at the bottom), left and right between YES
    /// and NO; A / Enter buys.
    /// </summary>
    public class MarketPanel
    {
        private static readonly Color YesColor = new Color(0.1f, 0.55f, 0.15f);
        private static readonly Color NoColor = new Color(0.85f, 0.1f, 0.1f);
        private static readonly Color CardColor = new Color(1f, 1f, 1f, 0.06f);

        private readonly int m_Round;
        private readonly int m_Budget;
        private readonly AudioClip m_ClickSound;
        private readonly float m_AcceptAfter;

        private readonly VisualElement m_Cards;
        private readonly Label m_Status;
        private readonly Button m_NoPurchase;
        private readonly List<Button[]> m_Rows = new List<Button[]>(); // [yes, no] per wager, then [no purchase]
        private bool m_Built;
        private bool m_Locked;

        public VisualElement Root { get; }

        /// <summary>The player chose: (offer index, yes) or (-1, false) for No Purchase.</summary>
        public event Action<int, bool> Chosen;

        public MarketPanel(int round, int budget, AudioClip clickSound, float acceptAfter)
        {
            m_Round = round;
            m_Budget = Mathf.Max(0, budget);
            m_ClickSound = clickSound;
            m_AcceptAfter = acceptAfter;

            // Compact (2026-12-11, after the first look): the screen's logo is gone and the three cards are small enough to
            // always fit above the bottom and clear of the phone. 2026-12-14: each card shows how the team is doing again
            // ("So far: 180 / 600 · On pace for 540", PredictionMarket.PaceText).
            Root = new VisualElement();
            Root.style.alignItems = Align.Center;
            Root.style.paddingLeft = 8;
            Root.style.paddingRight = 8;

            var title = new Label(Loc.T("PREDICTIONS MARKET"));
            title.style.fontSize = 24;
            title.style.color = new Color(1f, 0.84f, 0.35f);
            title.style.unityTextAlign = TextAnchor.MiddleCenter;
            Root.Add(title);

            var help = new Label(Loc.T("Buy YES or NO on one of these team predictions - or nothing. They settle at the end of the game, and a right one pays 500."));
            help.style.fontSize = 12;
            help.style.color = new Color(0.8f, 0.8f, 0.85f);
            help.style.whiteSpace = WhiteSpace.Normal;
            help.style.unityTextAlign = TextAnchor.MiddleCenter;
            help.style.marginTop = 2;
            Root.Add(help);

            var budgetLine = new StarLabel(Loc.F("You start the next round with {0}; your purchase comes off that.", StarLabel.Amount(m_Budget)), Justify.Center);
            budgetLine.style.fontSize = 13;
            budgetLine.style.color = new Color(0.67f, 0.86f, 1f);
            budgetLine.style.marginTop = 4;
            Root.Add(budgetLine);

            m_Cards = new VisualElement();
            m_Cards.style.marginTop = 6;
            m_Cards.style.width = Length.Percent(100);
            m_Cards.style.maxWidth = 560;
            Root.Add(m_Cards);

            m_Status = new Label(Loc.T("Waiting for the predictions..."));
            m_Status.style.fontSize = 13;
            m_Status.style.color = new Color(0.8f, 0.8f, 0.8f);
            m_Status.style.unityTextAlign = TextAnchor.MiddleCenter;
            m_Status.style.marginTop = 8;
            m_Cards.Add(m_Status);

            m_NoPurchase = MenuUI.MakeButton(Loc.T("No Purchase"), () => Choose(-1, false), clickSound, 200f);
            Compact(m_NoPurchase);
            m_NoPurchase.style.marginTop = 2;
            Root.Add(m_NoPurchase);
            m_Rows.Add(new[] { m_NoPurchase });
            WireNavigation(m_NoPurchase);
        }

        /// <summary>Call every frame: shows the offers once they've arrived.</summary>
        public void Refresh()
        {
            if (m_Built || m_Locked) return;
            if (!PredictionMarket.TryGetOffers(m_Round, out PredictionMarket.Offer[] offers)) return;
            m_Built = true;
            m_Cards.Clear();
            m_Rows.Clear();

            bool any = false;
            for (int i = 0; i < offers.Length; i++)
            {
                PredictionMarket.Offer offer = offers[i];
                if (!offer.Valid || PredictionMarket.TemplateOf(offer) == null) continue;
                any = true;
                int index = i;

                var card = new VisualElement();
                card.style.backgroundColor = CardColor;
                card.style.marginBottom = 6;
                card.style.paddingTop = 5;
                card.style.paddingBottom = 2;
                card.style.paddingLeft = 8;
                card.style.paddingRight = 8;
                card.style.borderTopLeftRadius = card.style.borderTopRightRadius = 6;
                card.style.borderBottomLeftRadius = card.style.borderBottomRightRadius = 6;
                m_Cards.Add(card);

                var text = new Label(PredictionMarket.TextOf(offer, highlight: true)) { enableRichText = true };
                text.style.fontSize = 13;
                text.style.color = Color.white;
                text.style.whiteSpace = WhiteSpace.Normal;
                text.style.unityTextAlign = TextAnchor.MiddleCenter;
                card.Add(text);

                var pace = new Label(PredictionMarket.PaceText(offer)) { enableRichText = false };
                pace.style.fontSize = 11;
                pace.style.color = new Color(1f, 0.85f, 0.4f);
                pace.style.unityTextAlign = TextAnchor.MiddleCenter;
                pace.style.marginTop = 1;
                pace.style.marginBottom = 1;
                card.Add(pace);

                var buttons = new VisualElement();
                buttons.style.flexDirection = FlexDirection.Row;
                buttons.style.justifyContent = Justify.Center;
                card.Add(buttons);

                Button yes = MakeBuyButton(true, offer.YesCost, () => Choose(index, true));
                Button no = MakeBuyButton(false, offer.NoCost, () => Choose(index, false));
                yes.style.marginRight = Length.Percent(2);
                buttons.Add(yes);
                buttons.Add(no);
                m_Rows.Add(new[] { yes, no });
                WireNavigation(yes);
                WireNavigation(no);
            }

            if (!any)
            {
                var none = new Label(Loc.T("No predictions this round."));
                none.style.fontSize = 15;
                none.style.color = new Color(0.8f, 0.8f, 0.8f);
                none.style.unityTextAlign = TextAnchor.MiddleCenter;
                m_Cards.Add(none);
            }
            m_Rows.Add(new[] { m_NoPurchase });
            FocusFirst();
        }

        /// <summary>The master's offers never came: only No Purchase is left.</summary>
        public void GiveUpWaiting()
        {
            if (m_Built) return;
            m_Status.text = Loc.T("No predictions this round.");
        }

        public bool HasOffers => m_Built;

        /// <summary>The player's time is up (IdleCountdown, 2026-12-27): No Purchase, unless they've already chosen.</summary>
        public void TimeUp() => Lock(-1, false);

        /// <summary>Puts something (the ready prompt and count) under the No Purchase button.</summary>
        public void AddFooter(VisualElement element) => Root.Add(element);

        private static void Compact(Button button)
        {
            button.style.height = 28;
            button.style.fontSize = 14;
            button.style.marginTop = 3;
            button.style.marginBottom = 3;
        }

        public void FocusFirst()
        {
            foreach (Button[] row in m_Rows)
            {
                foreach (Button b in row)
                {
                    if (b.enabledInHierarchy) { MenuUI.FocusFirst(b); return; }
                }
            }
        }

        private Button MakeBuyButton(bool yes, int cost, Action onClick)
        {
            Button button = MenuUI.MakeButton("", onClick, m_ClickSound, 200f);
            Compact(button);
            button.style.width = Length.Percent(48);
            StarLabel.SetButtonText(button, Loc.F(yes ? "BUY YES {0}" : "BUY NO {0}", StarLabel.Amount(cost)));
            button.style.borderLeftWidth = 6;
            button.style.borderLeftColor = yes ? YesColor : NoColor;
            if (cost > m_Budget)
            {
                button.SetEnabled(false);
                button.focusable = false;
                button.tooltip = Loc.T("Not enough points");
            }
            return button;
        }

        private void Choose(int offer, bool yes)
        {
            if (Time.unscaledTime < m_AcceptAfter) return;
            Lock(offer, yes);
        }

        private void Lock(int offer, bool yes)
        {
            if (m_Locked) return;
            m_Locked = true;
            foreach (Button[] row in m_Rows) foreach (Button b in row) b.SetEnabled(false);
            Chosen?.Invoke(offer, yes);
        }

        // =====================================================================================
        // Keyboard / gamepad
        // =====================================================================================

        private void WireNavigation(Button button)
        {
            button.RegisterCallback<NavigationMoveEvent>(evt =>
            {
                if (!FindCell(button, out int row, out int column)) return;
                Button target = null;
                switch (evt.direction)
                {
                    case NavigationMoveEvent.Direction.Left: target = Usable(row, column - 1); break;
                    case NavigationMoveEvent.Direction.Right: target = Usable(row, column + 1); break;
                    case NavigationMoveEvent.Direction.Up: target = NextRow(row, -1, column); break;
                    case NavigationMoveEvent.Direction.Down: target = NextRow(row, 1, column); break;
                }
                evt.PreventDefault();
                evt.StopPropagation();
                if (target != null) target.Focus();
            }, TrickleDown.TrickleDown);
        }

        private bool FindCell(Button button, out int row, out int column)
        {
            for (row = 0; row < m_Rows.Count; row++)
            {
                column = Array.IndexOf(m_Rows[row], button);
                if (column >= 0) return true;
            }
            row = column = -1;
            return false;
        }

        private Button Usable(int row, int column)
        {
            if (row < 0 || row >= m_Rows.Count || column < 0 || column >= m_Rows[row].Length) return null;
            Button b = m_Rows[row][column];
            return b.enabledInHierarchy && b.focusable ? b : null;
        }

        /// <summary>The next row up or down (wrapping) with something usable - the same column if it can, else the other.</summary>
        private Button NextRow(int row, int step, int column)
        {
            for (int k = 1; k <= m_Rows.Count; k++)
            {
                int r = ((row + step * k) % m_Rows.Count + m_Rows.Count) % m_Rows.Count;
                Button b = Usable(r, Mathf.Min(column, m_Rows[r].Length - 1));
                if (b == null) for (int c = 0; c < m_Rows[r].Length && b == null; c++) b = Usable(r, c);
                if (b != null) return b;
            }
            return null;
        }
    }

    /// <summary>
    /// The phone of the Round Results screen (2026-12-11): this player's Predictions Market purchases so far, in the order
    /// they were bought - the wager, YES / NO, and the team's count against the target ("512 / 600"); a wager the team has
    /// already reached says so (it's still listed - it pays out on the Final Results screen). The same phone picture as the
    /// in-round predictions (WagerHUD), without timers; a list too long for it scrolls round in a loop.
    /// </summary>
    public class MarketPhone
    {
        private const float PhoneWidth = 220f;

        /// <summary>The phone's width (panel pixels), so the market can keep clear of it.</summary>
        public const float Width = PhoneWidth;
        private const float PhoneAspect = 1751f / 792f; // phone.png
        private const string PhoneTexturePath = "Wagers/Phone";
        private const float ScrollSpeed = 14f;
        private const float ScrollGap = 24f;

        private static readonly Color YesColor = new Color(0.1f, 0.55f, 0.15f);
        private static readonly Color NoColor = new Color(0.85f, 0.1f, 0.1f);

        private readonly VisualElement m_ScrollArea;
        private readonly VisualElement m_Scroller;
        private readonly VisualElement m_CopyA, m_CopyB;
        private readonly int m_PlayerId;
        private float m_Offset;
        private int m_Shown = -1;

        public VisualElement Root { get; }

        public MarketPhone(int playerId)
        {
            m_PlayerId = playerId;
            float height = PhoneWidth * PhoneAspect;

            Root = new VisualElement { pickingMode = PickingMode.Ignore };
            Root.style.position = Position.Absolute;
            Root.style.right = 16;
            Root.style.bottom = 16;
            Root.style.width = PhoneWidth;
            Root.style.height = height;

            var viewport = new VisualElement { pickingMode = PickingMode.Ignore };
            viewport.style.position = Position.Absolute;
            viewport.style.left = Length.Percent(4.3f);
            viewport.style.right = Length.Percent(4.3f);
            viewport.style.top = Length.Percent(1.8f);
            viewport.style.bottom = Length.Percent(1.8f);
            viewport.style.backgroundColor = new Color(0.06f, 0.07f, 0.11f, 0.92f);
            viewport.style.borderTopLeftRadius = viewport.style.borderTopRightRadius = 18;
            viewport.style.borderBottomLeftRadius = viewport.style.borderBottomRightRadius = 18;
            viewport.style.overflow = Overflow.Hidden;
            Root.Add(viewport);

            var header = new Label(Loc.T("GAME PREDICTIONS")) { pickingMode = PickingMode.Ignore };
            header.style.position = Position.Absolute;
            header.style.top = Length.Percent(4.5f);
            header.style.left = 0;
            header.style.right = 0;
            header.style.unityTextAlign = TextAnchor.MiddleCenter;
            header.style.color = new Color(1f, 0.8f, 0.3f);
            header.style.fontSize = 11;
            viewport.Add(header);

            m_ScrollArea = new VisualElement { pickingMode = PickingMode.Ignore };
            m_ScrollArea.style.position = Position.Absolute;
            m_ScrollArea.style.top = Length.Percent(8.5f);
            m_ScrollArea.style.bottom = 10;
            m_ScrollArea.style.left = 8;
            m_ScrollArea.style.right = 8;
            m_ScrollArea.style.overflow = Overflow.Hidden;
            viewport.Add(m_ScrollArea);

            m_Scroller = new VisualElement { pickingMode = PickingMode.Ignore };
            m_Scroller.style.position = Position.Absolute;
            m_Scroller.style.left = 0;
            m_Scroller.style.right = 0;
            m_Scroller.style.top = 0;
            m_ScrollArea.Add(m_Scroller);
            m_CopyA = new VisualElement { pickingMode = PickingMode.Ignore };
            m_CopyB = new VisualElement { pickingMode = PickingMode.Ignore };
            m_CopyB.style.marginTop = ScrollGap;
            m_Scroller.Add(m_CopyA);
            m_Scroller.Add(m_CopyB);

            var texture = Resources.Load<Texture2D>(PhoneTexturePath);
            if (texture != null)
            {
                var frame = new Image { image = texture, scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore };
                frame.style.position = Position.Absolute;
                frame.style.left = frame.style.right = frame.style.top = frame.style.bottom = 0;
                Root.Add(frame);
            }
        }

        /// <summary>Call every frame: rebuilds when the purchases change, and scrolls a long list round.</summary>
        public void Update(float deltaTime)
        {
            List<PredictionMarket.Purchase> purchases = PredictionMarket.PurchasesOf(m_PlayerId);
            if (purchases.Count != m_Shown)
            {
                m_Shown = purchases.Count;
                m_Offset = 0f;
                m_CopyA.Clear();
                m_CopyB.Clear();
                if (purchases.Count == 0)
                {
                    var empty = new Label(Loc.T("No game predictions yet"));
                    empty.style.color = new Color(0.6f, 0.6f, 0.65f);
                    empty.style.fontSize = 11;
                    empty.style.whiteSpace = WhiteSpace.Normal;
                    empty.style.unityTextAlign = TextAnchor.MiddleCenter;
                    empty.style.marginTop = 8;
                    m_CopyA.Add(empty);
                }
                foreach (PredictionMarket.Purchase purchase in purchases)
                {
                    if (!PredictionMarket.TryGetOffer(purchase.Round, purchase.OfferIndex, out PredictionMarket.Offer offer)) continue;
                    m_CopyA.Add(MakeItem(purchase, offer));
                    m_CopyB.Add(MakeItem(purchase, offer));
                }
            }

            // Scroll round only when the list doesn't fit.
            float listHeight = m_CopyA.layout.height;
            float viewHeight = m_ScrollArea.layout.height;
            bool scroll = m_Shown > 0 && !float.IsNaN(listHeight) && !float.IsNaN(viewHeight) && listHeight > viewHeight;
            m_CopyB.style.display = scroll ? DisplayStyle.Flex : DisplayStyle.None;
            if (!scroll)
            {
                m_Offset = 0f;
            }
            else
            {
                float loop = listHeight + ScrollGap;
                m_Offset = (m_Offset + ScrollSpeed * deltaTime) % loop;
            }
            m_Scroller.style.translate = new Translate(0f, -m_Offset);
        }

        private static VisualElement MakeItem(PredictionMarket.Purchase purchase, PredictionMarket.Offer offer)
        {
            var item = new VisualElement { pickingMode = PickingMode.Ignore };
            item.style.marginBottom = 8;
            item.style.paddingBottom = 6;
            item.style.borderBottomWidth = 1;
            item.style.borderBottomColor = new Color(1f, 1f, 1f, 0.12f);

            var text = new Label(PredictionMarket.TextOf(offer)) { pickingMode = PickingMode.Ignore };
            text.style.color = Color.white;
            text.style.fontSize = 10;
            text.style.whiteSpace = WhiteSpace.Normal;
            item.Add(text);

            var line = new VisualElement { pickingMode = PickingMode.Ignore };
            line.style.flexDirection = FlexDirection.Row;
            line.style.justifyContent = Justify.SpaceBetween;
            line.style.alignItems = Align.Center;
            line.style.marginTop = 3;
            item.Add(line);

            var progress = new Label(PredictionMarket.ProgressText(offer)) { pickingMode = PickingMode.Ignore };
            progress.style.color = new Color(1f, 0.85f, 0.4f);
            progress.style.fontSize = 11;
            line.Add(progress);

            var chip = new StarLabel(Loc.T(purchase.Yes ? "YES" : "NO") + " " + StarLabel.Amount(purchase.Cost), Justify.Center);
            chip.style.paddingLeft = 6;
            chip.style.paddingRight = 6;
            chip.style.fontSize = 10;
            chip.style.color = Color.white;
            chip.style.backgroundColor = purchase.Yes ? YesColor : NoColor;
            line.Add(chip);

            if (PredictionMarket.Reached(offer))
            {
                var reached = new Label(Loc.T(purchase.Yes ? "Reached - winning!" : "Reached - losing")) { pickingMode = PickingMode.Ignore };
                reached.style.color = purchase.Yes ? new Color(0.55f, 1f, 0.55f) : new Color(1f, 0.55f, 0.5f);
                reached.style.fontSize = 10;
                reached.style.marginTop = 2;
                item.Add(reached);
            }
            return item;
        }
    }
}
