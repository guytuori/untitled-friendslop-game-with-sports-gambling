using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Fusion;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The between-rounds screen, loaded for everyone (by the master client's RoundTimer) when the team hits
    /// a round's target. A placeholder for now: the round's scores (from MatchProgress, recorded by every
    /// client as the round ended), the team total against the target, the next round's target, and
    /// "Press any key to go to the next round".
    ///
    /// Pressing a key marks this player ready (MatchFlowSync.ReadyRpc, a static RPC - this scene has no
    /// networked objects). Once every player in the session is ready, the master client loads the Map Select
    /// scene, and the next round follows: freshly randomized challenges, a higher target (Target Score Growth), and
    /// everyone starting from Starting Points plus 5% of their final score (see PlayerScore).
    ///
    /// TIME LIMIT (2026-12-27): everyone has 15 seconds (<see cref="IdleCountdown"/>) from when there's something to answer -
    /// the market's cards are in, or Competitive's results have finished appearing. Then it's No Purchase / ready by itself.
    /// The next round starts on the Map Select screen (MapSelectController).
    ///
    /// PREDICTIONS MARKET (2026-12-11, replacing the item shop): the same three game-long team predictions for everyone
    /// (PredictionMarket, picked by the master), each with BUY YES / BUY NO at a price out of 500. A purchase comes off
    /// what this player starts the next round with (Starting Points + the carry-over share); it settles on the Final
    /// Results screen. Choosing YES, NO or NO PURCHASE is what marks the player ready (instead of any key). The phone in
    /// the corner lists this player's purchases so far and how the team is doing on them.
    ///
    /// COMPETITIVE (2026-12-20): no team score and no market - <see cref="CompetitiveRoundResults"/> names the round's winner
    /// (with the announcer and, on the winner's screen, confetti) and lists everyone's round and game totals. Any key gets
    /// the player ready, as before the market.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class RoundResultsController : MonoBehaviour
    {
        [Tooltip("Same logo as the other GameFlow screens.")]
        [SerializeField] private Texture2D titleImage;

        [Tooltip("Scene to go to if the connection is lost.")]
        [SerializeField] private string exitSceneName = "MainMenu";

        [Tooltip("Played when this player presses a key to get ready.")]
        [SerializeField] private AudioClip selectSound;

        [Tooltip("Seconds before key presses count, so a button still held from the round doesn't skip the screen.")]
        [SerializeField] private float inputDelaySeconds = 1f;

        [SerializeField] private float promptFlashInterval = 0.5f;

        private Label m_Prompt;
        private Label m_ReadyLabel;
        private bool m_Ready;
        private bool m_Loading;
        private bool m_Exiting;
        private float m_ShownTime;
        private bool m_MarketMode;
        private MarketPanel m_Market;
        private MarketPhone m_Phone;
        private int m_MarketRound;
        private float m_NextOfferRequest;
        private float m_GiveUpAt;
        private CompetitiveRoundResults m_Competitive;
        private IdleCountdown m_Clock;

        private const float OfferRequestInterval = 2f;
        private const float OfferWaitSeconds = 10f; // (20 until the time limit, 2026-12-27)

        private static NetworkRunner Runner => FusionSessionService.HasInstance ? FusionSessionService.Instance.GameRunner : null;

        private void Awake()
        {
            GamepadUIBindingFix.Apply();
            m_ShownTime = Time.unscaledTime;
            m_Clock = new IdleCountdown(14);

            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;

            BuildUI(GetComponent<UIDocument>().rootVisualElement);
        }

        private void OnEnable()
        {
            MatchProgress.ReadyChanged += RefreshReady;
            if (FusionSessionService.HasInstance) FusionSessionService.Instance.GameEnded += HandleGameEnded;
            StartCoroutine(FlashPrompt());
        }

        private void OnDisable()
        {
            MatchProgress.ReadyChanged -= RefreshReady;
            if (FusionSessionService.HasInstance) FusionSessionService.Instance.GameEnded -= HandleGameEnded;
        }

        private void BuildUI(VisualElement root)
        {
            MenuUI.SetupRoot(root);
            root.style.justifyContent = Justify.FlexStart;
            // No small logo (2026-12-11): the room goes to the Predictions Market.

            NetworkRunner marketRunner = Runner;
            bool competitive = MatchRules.IsCompetitive;
            m_MarketMode = !competitive && MatchProgress.HasResults && MatchProgress.LastPassed
                           && marketRunner != null && marketRunner.IsRunning;

            if (competitive)
            {
                int lastRound = MatchProgress.HasResults ? MatchProgress.LastRoundNumber : Mathf.Max(1, MatchProgress.RoundNumber - 1);
                HostGameRulesData competitiveRules = MatchRules.Get(null);
                bool nextIsFinal = competitiveRules.HasRoundLimit && MatchProgress.RoundNumber >= competitiveRules.MaxRounds;
                int localId = marketRunner != null && marketRunner.IsRunning ? marketRunner.LocalPlayer.PlayerId : 0;
                m_Competitive = new CompetitiveRoundResults(this);
                m_Competitive.Build(root, lastRound, localId, nextIsFinal);
                BuildPrompt(root, competitive: true);
                return;
            }

            var column = new VisualElement();
            column.style.position = Position.Absolute;
            column.style.top = Length.Percent(26);
            column.style.left = 0;
            column.style.right = m_MarketMode ? Length.Percent(62) : 0; // the market takes the middle, the phone the corner
            column.style.alignItems = Align.Center;
            root.Add(column);

            if (m_MarketMode) BuildMarket(root, marketRunner);

            int round = MatchProgress.HasResults ? MatchProgress.LastRoundNumber : MatchProgress.RoundNumber - 1;
            column.Add(MakeLabel(Loc.F("ROUND {0} COMPLETE!", Mathf.Max(1, round)), 40, new Color(0.55f, 0.9f, 0.43f), bold: true));
            column.Add(MakeStarLabel(Loc.F("Team scored {0} of {1}", StarLabel.Amount(MatchProgress.LastTeamTotal), StarLabel.Amount(MatchProgress.LastTeamTarget)), 20, Color.white));

            var table = new VisualElement();
            table.style.marginTop = 24;
            table.style.marginBottom = 24;
            table.style.width = m_MarketMode ? 420 : 460;
            table.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
            table.style.paddingTop = 10;
            table.style.paddingBottom = 10;
            table.style.paddingLeft = 16;
            table.style.paddingRight = 16;
            column.Add(table);

            foreach (RoundResultEntry entry in MatchProgress.LastResults)
            {
                table.Add(MakeRow(entry.Name, StarLabel.Amount(entry.Score), Color.white, new Color(0.57f, 0.84f, 0.38f)));
            }
            table.Add(MakeRow("TOTAL", StarLabel.Amount(MatchProgress.LastTeamTotal), Color.white, new Color(1f, 0.84f, 0.35f)));

            column.Add(MakeStarLabel(Loc.F("Next round's target: {0}", StarLabel.Amount(MatchProgress.NextTeamTarget)), 20, new Color(0.67f, 0.86f, 1f)));

            // Max Rounds (2026-11-13): say so when the next round is the game's last.
            HostGameRulesData rules = MatchRules.Get(null);
            if (rules.HasRoundLimit && MatchProgress.RoundNumber >= rules.MaxRounds)
            {
                Label finalRound = MakeLabel(Loc.T("Next round is the final round!"), 20, new Color(1f, 0.84f, 0.35f), bold: true);
                finalRound.style.marginTop = 8;
                column.Add(finalRound);
            }

            BuildPrompt(root, competitive: false);
        }

        /// <summary>The "Press any key" / market prompt and the "k / n ready" line.</summary>
        private void BuildPrompt(VisualElement root, bool competitive)
        {
            m_Prompt = MakeLabel(m_MarketMode ? Loc.T("Buy a prediction, or choose No Purchase, when you're ready for the next round") : "Press any key to go to the next round", 18, Color.white, bold: false);
            m_ReadyLabel = MakeLabel("", 16, new Color(0.8f, 0.8f, 0.8f), bold: false);
            if (m_MarketMode && m_Market != null)
            {
                // Small, under the market's buttons (2026-12-11) - full width at the bottom it ran under the cards.
                m_Prompt.style.fontSize = 13;
                m_Prompt.style.whiteSpace = WhiteSpace.Normal;
                m_Prompt.style.marginTop = 4;
                m_ReadyLabel.style.fontSize = 13;
                m_Market.AddFooter(m_Prompt);
                m_Market.AddFooter(m_ReadyLabel);
                m_Market.AddFooter(m_Clock.Label);
            }
            else
            {
                m_Prompt.style.position = Position.Absolute;
                m_Prompt.style.bottom = competitive ? 64 : 90;
                m_Prompt.style.left = 0;
                m_Prompt.style.right = 0;
                root.Add(m_Prompt);

                m_ReadyLabel.style.position = Position.Absolute;
                m_ReadyLabel.style.bottom = competitive ? 36 : 60;
                m_ReadyLabel.style.left = 0;
                m_ReadyLabel.style.right = 0;
                root.Add(m_ReadyLabel);

                m_Clock.Label.style.position = Position.Absolute;
                m_Clock.Label.style.bottom = competitive ? 10 : 34;
                m_Clock.Label.style.left = 0;
                m_Clock.Label.style.right = 0;
                root.Add(m_Clock.Label);
            }

            RefreshReady();
        }

        private void BuildMarket(VisualElement root, NetworkRunner runner)
        {
            m_MarketRound = MatchProgress.LastRoundNumber;
            int budget = MatchProgress.NextRoundBudget(MatchRules.Get(null));

            m_Market = new MarketPanel(m_MarketRound, budget, selectSound, m_ShownTime + inputDelaySeconds);
            m_Market.Chosen += HandleMarketChoice;

            VisualElement holder = m_Market.Root;
            holder.style.position = Position.Absolute;
            holder.style.top = Length.Percent(3);
            holder.style.left = Length.Percent(38);
            holder.style.right = MarketPhone.Width + 32f; // clear of the phone (bottom right)
            root.Add(holder);

            m_Phone = new MarketPhone(runner.LocalPlayer.PlayerId);
            root.Add(m_Phone.Root);

            m_NextOfferRequest = Time.unscaledTime + OfferRequestInterval;
            m_GiveUpAt = Time.unscaledTime + OfferWaitSeconds;
            m_Market.Refresh();
            holder.schedule.Execute(() => m_Market?.FocusFirst()).ExecuteLater(50);
        }

        private void HandleMarketChoice(int offerIndex, bool yes)
        {
            if (m_Ready) return;
            NetworkRunner runner = Runner;
            if (offerIndex >= 0 && runner != null && runner.IsRunning
                && PredictionMarket.TryGetOffer(m_MarketRound, offerIndex, out PredictionMarket.Offer offer))
            {
                int cost = yes ? offer.YesCost : offer.NoCost;
                MarketSync.Buy(runner, m_MarketRound, offerIndex, yes);
                MatchProgress.SetMarketSpend(cost);
                Debug.Log($"[Market] Bought {(yes ? "YES" : "NO")} on \"{PredictionMarket.TextOf(offer)}\" for {cost}.");
            }
            else
            {
                MatchProgress.SetMarketSpend(0);
                Debug.Log("[Market] No purchase this time.");
            }
            BecomeReady(playSound: false);
        }

        private void UpdateMarket(NetworkRunner runner)
        {
            if (!m_MarketMode) return;
            m_Phone?.Update(Time.unscaledDeltaTime);
            if (m_Market == null || m_Market.HasOffers || m_Ready) return;

            bool hadOffers = m_Market.HasOffers;
            m_Market.Refresh();
            if (m_Market.HasOffers) return;

            // The master sends the offers as the round ends; ask again if they haven't come (a late joiner, a lost message).
            if (Time.unscaledTime >= m_NextOfferRequest && runner != null && runner.IsRunning)
            {
                m_NextOfferRequest = Time.unscaledTime + OfferRequestInterval;
                MarketSync.RequestOffers(runner, m_MarketRound);
            }
            if (!hadOffers && Time.unscaledTime >= m_GiveUpAt) m_Market.GiveUpWaiting();
        }

        private static Label MakeLabel(string text, int size, Color color, bool bold)
        {
            var label = new Label(text);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            return label;
        }

        /// <summary>A centred line of text whose ★s are drawn as stars.</summary>
        private static StarLabel MakeStarLabel(string text, int size, Color color)
        {
            var label = new StarLabel(text, Justify.Center);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            return label;
        }

        private static VisualElement MakeRow(string name, string value, Color nameColor, Color valueColor)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.justifyContent = Justify.SpaceBetween;
            row.style.paddingTop = 3;
            row.style.paddingBottom = 3;

            var nameLabel = new Label(name);
            nameLabel.style.fontSize = 18;
            nameLabel.style.color = nameColor;
            row.Add(nameLabel);

            var valueLabel = new StarLabel(value, Justify.FlexEnd);
            valueLabel.style.fontSize = 18;
            valueLabel.style.color = valueColor;
            row.Add(valueLabel);
            return row;
        }

        private IEnumerator FlashPrompt()
        {
            var wait = new WaitForSeconds(promptFlashInterval);
            bool visible = true;
            while (true)
            {
                yield return wait;
                if (m_Ready || m_Prompt == null) continue;
                visible = !visible;
                m_Prompt.style.visibility = visible ? Visibility.Visible : Visibility.Hidden;
            }
        }

        private void Update()
        {
            NetworkRunner runner = Runner;

            m_Competitive?.Update(Time.unscaledDeltaTime);
            UpdateMarket(runner);

            // With the market open, choosing YES, NO or No Purchase is what gets the player ready.
            if (!m_Ready && !m_MarketMode && Time.unscaledTime - m_ShownTime >= inputDelaySeconds && AnyInputPressed())
            {
                BecomeReady(playSound: true);
            }

            UpdateClock();

            // The master client starts the next round once everyone in the session is ready - or a while after the time ran
            // out, in case someone's machine isn't answering at all.
            if (!m_Loading && runner != null && runner.IsRunning && runner.IsSharedModeMasterClient
                && (EveryoneReady(runner) || m_Clock.ExpiredFor(IdleCountdown.GraceSeconds)))
            {
                m_Loading = true;
                if (!FusionSessionService.Instance.LoadNextRoundForEveryone())
                {
                    m_Loading = false;
                }
            }
        }

        /// <summary>The time limit: started once this player has everything in front of them, and answered for them when it's up.</summary>
        private void UpdateClock()
        {
            bool somethingToAnswer = m_MarketMode
                ? m_Market == null || m_Market.HasOffers || Time.unscaledTime >= m_GiveUpAt
                : m_Competitive == null || m_Competitive.Finished;
            if (somethingToAnswer) m_Clock.Start();
            m_Clock.Refresh();

            if (!m_Clock.Expired || m_Ready) return;
            if (m_Market != null) m_Market.TimeUp(); // No Purchase
            if (!m_Ready) BecomeReady(playSound: false);
        }

        private void BecomeReady(bool playSound)
        {
            if (m_Ready) return;
            m_Ready = true;
            if (playSound) MenuUI.PlaySound(selectSound);
            NetworkRunner runner = Runner;
            if (runner != null && runner.IsRunning)
            {
                MatchProgress.MarkReady(runner.LocalPlayer.PlayerId);
                MatchFlowSync.ReadyRpc(runner);
            }
            m_Prompt.text = "Ready! Waiting for everyone else...";
            m_Prompt.style.visibility = Visibility.Visible;
            RefreshReady();
        }

        private static bool EveryoneReady(NetworkRunner runner)
        {
            int players = 0;
            foreach (PlayerRef player in runner.ActivePlayers)
            {
                if (!MatchProgress.IsReady(player.PlayerId)) return false;
                players++;
            }
            return players > 0;
        }

        private void RefreshReady()
        {
            if (m_ReadyLabel == null) return;
            NetworkRunner runner = Runner;
            if (runner == null || !runner.IsRunning)
            {
                m_ReadyLabel.text = "";
                return;
            }

            int players = 0, ready = 0;
            foreach (PlayerRef player in runner.ActivePlayers)
            {
                players++;
                if (MatchProgress.IsReady(player.PlayerId)) ready++;
            }
            m_ReadyLabel.text = Loc.F("{0} / {1} ready", ready, players);
        }

        private void HandleGameEnded(string message)
        {
            if (m_Exiting) return;
            m_Exiting = true;
            Debug.Log($"[RoundResults] {message} Returning to {exitSceneName}.");
            SceneManager.LoadScene(exitSceneName);
        }

        /// <summary>Any key, mouse button or gamepad button (same check as the title screen).</summary>
        public static bool AnyInputPressed()
        {
            if (ChatOverlay.BlocksAnyKey) return false; // opening, typing in or closing the chat isn't "any key"

            if (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame) return true;

            if (Mouse.current != null &&
                (Mouse.current.leftButton.wasPressedThisFrame || Mouse.current.rightButton.wasPressedThisFrame))
            {
                return true;
            }

            Gamepad pad = Gamepad.current;
            return pad != null &&
                   (pad.buttonSouth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame ||
                    pad.buttonNorth.wasPressedThisFrame || pad.buttonWest.wasPressedThisFrame ||
                    pad.startButton.wasPressedThisFrame || pad.selectButton.wasPressedThisFrame);
        }
    }
}
