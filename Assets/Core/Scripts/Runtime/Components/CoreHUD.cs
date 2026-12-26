using UnityEngine;
using System.Collections;
using UnityEngine.UIElements;
using System.Collections.Generic;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Manages the player's heads-up display (HUD) using Unity's UI Toolkit.
    /// This component handles health/stamina bars, notifications, respawn overlays, and player status updates.
    /// Only active for the local player (owner).
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class CoreHUD : CoreNetworkBehaviour
    {
        #region Fields & Properties

        [Header("Component Dependencies")]
        [SerializeField] private CoreStatsHandler coreStats;

        [Header("Listening to Events")]
        [SerializeField] private StatChangeEvent onStatChanged;
        [SerializeField] private NotificationEvent onNotification;
        [SerializeField] private RespawnStatusEvent onRespawnStatusChanged;

        // UI Element References
        private Label m_MessageLabel;
        private Label m_CountdownLabel;
        private UIDocument m_UIDocument;
        private ProgressBar m_PlayerHealthBar;
        private ProgressBar m_PlayerStaminaBar;
        private VisualElement m_MessageOverlay;
        private VisualElement m_PlayerHealthBarFill;
        private VisualElement m_PlayerStaminaBarFill;
        private VisualElement m_NotificationContainer;
        private VisualElement m_ScoreboardContainer;
        private Label m_RoundTimerLabel;
        private Label m_RoundTimerCaption;
        private Label m_BonusTimerLabel;
        private VisualElement m_BonusTimerContainer;
        private VisualElement m_RoundBanner;
        private Label m_RoundBannerTitle;
        private StarLabel m_RoundBannerSubtitle;
        private Coroutine m_BannerHideCoroutine;
        private StarLabel m_TotalScoreLabel;
        private StarLabel m_TargetScoreLabel;
        private InGameMenu m_InGameMenu;

        // Small stamina bar floating above the player's head (the bottom-left bars are hidden - see BuildStaminaBar).
        private VisualElement m_StaminaFloat;
        private VisualElement m_StaminaFloatFill;
        private float m_StaminaFullSince = -1f;
        private const float k_StaminaFloatWidth = 64f;
        private const float k_StaminaFloatHeight = 6f;
        private const float k_StaminaHideDelay = 0.6f;
        private WagerHUD m_WagerHUD;
        private ItemHUD m_ItemHUD;
        private PracticeItemMenu m_PracticeItemMenu;
        private LivesHUD m_LivesHUD;
        private InteractPromptHUD m_InteractPromptHUD;
        private VisualElement m_ChallengeOverlay;
        private Label m_ChallengeTitleLabel;
        private Label m_ChallengeSubtitleLabel;
        private ProgressBar m_ChallengeTimerBar;
        private VisualElement m_ChallengeBetButtons;
        private Button m_ChallengeBetSuccessButton;
        private Button m_ChallengeBetFailureButton;
        private Button m_ChallengeBetDeclineButton;
        private Label m_ChallengeBetStatusLabel;
        private VisualElement m_ChallengeBetAnnouncements;
        private bool m_HasPlacedBetThisWindow;

        // Notification System
        private readonly List<NotificationData> m_ActiveNotifications = new List<NotificationData>();

        // Scoreboard System
        private readonly Dictionary<ulong, ScoreboardRow> m_ScoreboardRows = new Dictionary<ulong, ScoreboardRow>();

        // Scoreboard (2026-11-10): the players in the order shown, the chat builder's cursor, and the text size step.
        private readonly List<ulong> m_ScoreboardOrder = new List<ulong>();
        private ulong m_ScoreboardCursor;
        private int m_ScoreboardSizeStep;
        private float m_NextScoreSync;

        /// <summary>A score cell is at least this many times its font size wide: room for 5 digits and the star (2026-11-15).</summary>
        private const float k_ScoreCellEms = 4.6f;
        private static readonly float[] k_ScoreboardFontSizes = { 16f, 14f, 12f, 10f };
        private static readonly float[] k_ScoreboardRowPadding = { 4f, 3f, 2f, 1f };

        /// <summary>The local player's HUD, while it's up (the chat's message builder points at its scoreboard).</summary>
        public static CoreHUD Local { get; private set; }

        /// <summary>The players on the scoreboard, top to bottom.</summary>
        public IReadOnlyList<ulong> ScoreboardOrder => m_ScoreboardOrder;

        /// <summary>
        /// This player's score on the scoreboard (null if it isn't showing) - where WagerHUD's "+100★" winnings fly to
        /// (2026-12-14).
        /// </summary>
        public VisualElement LocalScoreElement =>
            m_ScoreboardRows.TryGetValue(NetworkPlayers.LocalClientId, out ScoreboardRow row) && row.ScoreLabel != null && row.ScoreLabel.panel != null
                ? row.ScoreLabel : null;

        // Scene singletons this HUD subscribed to (kept so the exact same instances are unsubscribed)
        private RoundTimer m_SubscribedRoundTimer;
        private ChallengeManager m_SubscribedChallengeManager;

        // Lifecycle Management
        private Coroutine m_EliminatedCoroutine;
        private Coroutine m_ScoreboardRefreshCoroutine;

        // Constants
        private const int k_MaxNotifications = 3;
        private const float k_NotificationDuration = 3f;
        private static readonly Color k_StaminaBarColor = new Color(0.83f, 0.29f, 0.29f, 0.75f);
        private static readonly Color k_HealthBarColor = new Color(0.29f, 0.83f, 0.43f, 0.75f);

        #endregion

        #region Nested Classes

        /// <summary>
        /// Represents a single notification with its UI element and lifecycle management.
        /// </summary>
        private class NotificationData
        {
            public VisualElement Element;
            public Label Label;
            public Coroutine LifetimeCoroutine;
            public string Message;
        }

        /// <summary>
        /// One displayed row of the scoreboard: its UI element, the score label within it, and the specific
        /// player's PlayerScore it's bound to (so its ScoreChanged subscription can be cleanly removed later).
        /// </summary>
        private class ScoreboardRow
        {
            public VisualElement Element;
            public StarLabel ScoreLabel;
            public PlayerScore PlayerScoreComponent;
            public System.Action AnyScoreChanged;
            public int Shown;

            public void HandleScoreChanged(int previousValue, int newValue)
            {
                Shown = newValue;
                if (ScoreLabel != null)
                {
                    ScoreLabel.text = StarLabel.Amount(newValue);
                }
                AnyScoreChanged?.Invoke();
            }
        }

        #endregion

        #region Unity & Network Lifecycle

        /// <summary>
        /// Handles network spawn initialization for the local player's HUD.
        /// </summary>
        public override void OnNetworkSpawn()
        {
            if (!IsOwner)
            {
                DisableForNonOwner();
                return;
            }

            if (!ValidateComponents()) return;

            CreateHUD();
            Initialize();
            RegisterEventListeners();
            StartCoroutine(InitialHUDUpdate());

            NetworkPlayers.RosterChanged += HandleScoreboardRosterChanged;
            SessionProfiles.Changed += HandleScoreboardRosterChanged; // names can arrive after the avatars
            RequestScoreboardRefresh();

            m_SubscribedRoundTimer = RoundTimer.Instance;
            if (m_SubscribedRoundTimer != null)
            {
                m_SubscribedRoundTimer.TimeRemainingChanged += HandleRoundTimerChanged;
                m_SubscribedRoundTimer.BonusTimeRemainingChanged += HandleBonusTimerChanged;
                m_SubscribedRoundTimer.PhaseChanged += HandleRoundPhaseChanged;
                m_SubscribedRoundTimer.FinishedPlayersChanged += HandleFinishedPlayersChanged;
                m_SubscribedRoundTimer.RoundInfoChanged += HandleRoundInfoChanged;
                m_SubscribedRoundTimer.PlayerFinished += HandlePlayerFinished;
                m_SubscribedRoundTimer.PlayerOut += HandlePlayerOut;
                UpdateTimerLabel(m_SubscribedRoundTimer.TimeRemaining);
                UpdateBonusTimerLabel(m_SubscribedRoundTimer.BonusTimeRemaining);
                HandleRoundInfoChanged();
                if (m_SubscribedRoundTimer.IsSpawned && m_SubscribedRoundTimer.Phase != RoundTimer.RoundPhase.Playing)
                {
                    HandleRoundPhaseChanged(m_SubscribedRoundTimer.Phase);
                }
            }

            Local = this;
            // Re-checked twice a second: new players, a resized window, and one size step at a time.
            if (m_ScoreboardContainer != null) m_ScoreboardContainer.schedule.Execute(FitScoreboard).Every(500);

            // Escape menu (Settings / Quit to Main Menu / Quit Game / Return to Game), drawn on this HUD's panel.
            if (m_UIDocument != null)
            {
                m_InGameMenu = gameObject.AddComponent<InGameMenu>();
                m_InGameMenu.Initialize(m_UIDocument.rootVisualElement);

                // Wager ticker (top) and this player's phone of active bets (bottom right) - not in practice, nor in
                // Competitive games, which have no predictions (2026-12-20).
                if (!PracticeMode.IsActive && !MatchRules.IsCompetitive)
                {
                    m_WagerHUD = gameObject.AddComponent<WagerHUD>();
                    m_WagerHUD.Initialize(m_UIDocument.rootVisualElement, AddNotification);
                }

                // This player's item slot (bottom right, beside the phone) - when items are on, and always in
                // practice, where the practice item menu (Open Item Menu key) hands out any item for testing.
                if (ItemManager.ItemsEnabled || PracticeMode.IsActive)
                {
                    m_ItemHUD = gameObject.AddComponent<ItemHUD>();
                    m_ItemHUD.Initialize(m_UIDocument.rootVisualElement, besidePhone: m_WagerHUD != null);
                }
                if (PracticeMode.IsActive)
                {
                    m_PracticeItemMenu = gameObject.AddComponent<PracticeItemMenu>();
                    m_PracticeItemMenu.Initialize(m_UIDocument.rootVisualElement);
                }

                // LIVES: n (or infinity) in the top-right corner (2026-11-10), with the 1-Up's shield glow.
                m_LivesHUD = gameObject.AddComponent<LivesHUD>();
                m_LivesHUD.Initialize(m_UIDocument.rootVisualElement);

                // The Interact key's badge beside the nearest interact arrow the player is close enough to use (2026-11-24).
                m_InteractPromptHUD = gameObject.AddComponent<InteractPromptHUD>();
                m_InteractPromptHUD.Initialize(m_UIDocument.rootVisualElement);
            }

            if (PracticeMode.IsActive)
            {
                SetUpPracticeTimer();
            }

            m_SubscribedChallengeManager = ChallengeManager.Instance;
            if (m_SubscribedChallengeManager != null)
            {
                m_SubscribedChallengeManager.BettingWindowActiveChanged += HandleBettingWindowActiveChanged;
                m_SubscribedChallengeManager.BettingTimeRemainingChanged += HandleBettingTimeRemainingChanged;
                m_SubscribedChallengeManager.ActiveBettorsChanged += HandleActiveBettorsChanged;
                RefreshChallengeOverlay();
            }

            ChallengeManager.ChallengeCompleted -= HandleChallengeCompleted;
            ChallengeManager.ChallengeCompleted += HandleChallengeCompleted;
            ChallengeManager.TimeBonusAwarded -= HandleTimeBonusAwarded;
            ChallengeManager.TimeBonusAwarded += HandleTimeBonusAwarded;
            LocalActionTracker.DinosaurRideRewarded -= HandleDinosaurRideRewarded;
            LocalActionTracker.DinosaurRideRewarded += HandleDinosaurRideRewarded;
            RisingWaterManager.PumpPointsAwarded -= HandlePumpPointsAwarded;
            RisingWaterManager.PumpPointsAwarded += HandlePumpPointsAwarded;
        }

        /// <summary>
        /// Called during OnNetworkSpawn to allow derived classes to perform additional initialization.
        /// </summary>
        protected virtual void Initialize()
        {
            // Override in derived classes for additional initialization
        }

        /// <summary>
        /// Handles cleanup when the network object is despawned.
        /// </summary>
        public override void OnNetworkDespawn()
        {
            if (Local == this) Local = null;
            if (IsOwner)
            {
                UnregisterEventListeners();
                ClearAllNotifications();

                NetworkPlayers.RosterChanged -= HandleScoreboardRosterChanged;
                SessionProfiles.Changed -= HandleScoreboardRosterChanged;

                if (m_SubscribedRoundTimer != null)
                {
                    m_SubscribedRoundTimer.TimeRemainingChanged -= HandleRoundTimerChanged;
                    m_SubscribedRoundTimer.BonusTimeRemainingChanged -= HandleBonusTimerChanged;
                    m_SubscribedRoundTimer.PhaseChanged -= HandleRoundPhaseChanged;
                    m_SubscribedRoundTimer.FinishedPlayersChanged -= HandleFinishedPlayersChanged;
                    m_SubscribedRoundTimer.RoundInfoChanged -= HandleRoundInfoChanged;
                    m_SubscribedRoundTimer.PlayerFinished -= HandlePlayerFinished;
                    m_SubscribedRoundTimer.PlayerOut -= HandlePlayerOut;
                    m_SubscribedRoundTimer = null;
                }

                if (m_InGameMenu != null)
                {
                    Destroy(m_InGameMenu);
                    m_InGameMenu = null;
                }

                if (m_WagerHUD != null)
                {
                    Destroy(m_WagerHUD);
                    m_WagerHUD = null;
                }

                if (m_ItemHUD != null)
                {
                    Destroy(m_ItemHUD);
                    m_ItemHUD = null;
                }

                if (m_PracticeItemMenu != null)
                {
                    Destroy(m_PracticeItemMenu);
                    m_PracticeItemMenu = null;
                }

                if (m_LivesHUD != null)
                {
                    Destroy(m_LivesHUD);
                    m_LivesHUD = null;
                }

                if (m_InteractPromptHUD != null)
                {
                    Destroy(m_InteractPromptHUD);
                    m_InteractPromptHUD = null;
                }

                if (m_SubscribedChallengeManager != null)
                {
                    m_SubscribedChallengeManager.BettingWindowActiveChanged -= HandleBettingWindowActiveChanged;
                    m_SubscribedChallengeManager.BettingTimeRemainingChanged -= HandleBettingTimeRemainingChanged;
                    m_SubscribedChallengeManager.ActiveBettorsChanged -= HandleActiveBettorsChanged;
                    m_SubscribedChallengeManager = null;
                }
                ChallengeManager.ChallengeCompleted -= HandleChallengeCompleted;
                ChallengeManager.TimeBonusAwarded -= HandleTimeBonusAwarded;
                LocalActionTracker.DinosaurRideRewarded -= HandleDinosaurRideRewarded;
                RisingWaterManager.PumpPointsAwarded -= HandlePumpPointsAwarded;

                ClearScoreboardRows();
            }
        }

        #endregion

        #region Event Management

        /// <summary>
        /// Registers all event listeners for HUD updates.
        /// </summary>
        private void RegisterEventListeners()
        {
            if (onStatChanged != null) onStatChanged.RegisterListener(HandleStatChanged);
            if (onRespawnStatusChanged != null) onRespawnStatusChanged.RegisterListener(HandleRespawnStatusChanged);
            if (onNotification != null) onNotification.RegisterListener(HandleNotification);

            RegisterAdditionalListeners();
        }

        /// <summary>
        /// Registers additional event listeners.
        /// </summary>
        protected virtual void RegisterAdditionalListeners()
        {
        }

        /// <summary>
        /// Unregisters all event listeners to prevent memory leaks.
        /// </summary>
        private void UnregisterEventListeners()
        {
            if (onStatChanged != null) onStatChanged.UnregisterListener(HandleStatChanged);
            if (onRespawnStatusChanged != null) onRespawnStatusChanged.UnregisterListener(HandleRespawnStatusChanged);
            if (onNotification != null) onNotification.UnregisterListener(HandleNotification);

            UnregisterAdditionalListeners();
        }

        /// <summary>
        /// Unregisters additional event listeners.
        /// </summary>
        protected virtual void UnregisterAdditionalListeners()
        {
        }

        #endregion

        #region Event Handlers

        /// <summary>
        /// Handles respawn status changes, updating the overlay message and countdown.
        /// </summary>
        /// <param name="payload">The respawn status payload.</param>
        private void HandleRespawnStatusChanged(RespawnStatusPayload payload)
        {
            if (payload.playerId != OwnerClientId) return;

            var divider = m_MessageOverlay?.Q<VisualElement>("message-divider");

            // Hide overlay if both message and subtext are empty
            if (string.IsNullOrEmpty(payload.message) && string.IsNullOrEmpty(payload.subtext))
            {
                if (m_MessageOverlay != null)
                {
                    m_MessageOverlay.style.display = DisplayStyle.None;
                }
                return;
            }

            // Show overlay with message
            if (m_MessageOverlay != null)
            {
                m_MessageOverlay.style.display = DisplayStyle.Flex;

                if (m_MessageLabel != null)
                {
                    m_MessageLabel.text = payload.message;
                }

                // Control countdown/divider visibility
                if (m_CountdownLabel != null)
                {
                    m_CountdownLabel.text = payload.subtext;
                    m_CountdownLabel.style.display = payload.showSubtext ? DisplayStyle.Flex : DisplayStyle.None;
                }

                if (divider != null)
                {
                    divider.style.display = payload.showSubtext ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }
        }

        /// <summary>
        /// Handles stat change events, updating progress bars and handling elimination notifications.
        /// </summary>
        /// <param name="payload">The stat change payload.</param>
        private void HandleStatChanged(StatChangePayload payload)
        {
            // Handle elimination notifications
            ProcessEliminationNotification(payload);

            // Process networked stat changes (available to all clients)
            HandleStatChangedNetworked(payload);

            // Process local player stat changes
            if (payload.targetPlayerId == OwnerClientId)
            {
                UpdateLocalPlayerStats(payload);
                HandleStatChangedLocal(payload);
            }
        }

        /// <summary>
        /// Handles local player stat changes.
        /// </summary>
        /// <param name="payload">The stat change payload.</param>
        protected virtual void HandleStatChangedLocal(StatChangePayload payload)
        {
            // Override in derived classes to handle additional local stat changes
        }

        /// <summary>
        /// Handles networked stat changes visible to all clients.
        /// </summary>
        /// <param name="payload">The stat change payload.</param>
        protected virtual void HandleStatChangedNetworked(StatChangePayload payload)
        {
            // Override in derived classes to handle additional networked stat changes
        }

        /// <summary>
        /// Handles notification events by displaying them in the HUD.
        /// </summary>
        /// <param name="payload">The notification payload containing the client ID and message.</param>
        private void HandleNotification(NotificationPayload payload)
        {
            AddNotification(payload.message);
        }

        #endregion

        #region UI Creation & Setup

        /// <summary>
        /// Creates and initializes the HUD using the UIDocument component.
        /// </summary>
        private void CreateHUD()
        {
            m_UIDocument = GetComponent<UIDocument>();
            if (m_UIDocument == null)
            {
                Debug.LogError("CoreHUD requires a UIDocument component.", this);
                return;
            }

            var root = m_UIDocument.rootVisualElement;
            CacheUIElements(root);
            ConfigureUIElements();
            BuildStaminaBar(root);
            ConfigureChallengeBetButtons();
            QueryHUDElements(root);
            SetHUDDefaults();
        }

        /// <summary>
        /// Caches references to common UI elements from the root visual element.
        /// </summary>
        /// <param name="root">The root visual element of the UIDocument.</param>
        private void CacheUIElements(VisualElement root)
        {
            m_MessageLabel = root.Q<Label>("message-label");
            m_CountdownLabel = root.Q<Label>("countdown-label");
            m_MessageOverlay = root.Q<VisualElement>("message-overlay");
            m_PlayerHealthBar = root.Q<ProgressBar>("player-health-bar");
            m_PlayerStaminaBar = root.Q<ProgressBar>("player-stamina-bar");
            m_NotificationContainer = root.Q<VisualElement>("notification-container");
            m_ScoreboardContainer = root.Q<VisualElement>("scoreboard-container");
            m_RoundTimerLabel = root.Q<Label>("round-timer-label");
            m_RoundTimerCaption = root.Q<Label>("round-timer-caption");
            m_BonusTimerLabel = root.Q<Label>("bonus-timer-label");
            m_BonusTimerContainer = root.Q<VisualElement>("bonus-timer-container");
            m_RoundBanner = root.Q<VisualElement>("round-banner");
            m_RoundBannerTitle = root.Q<Label>("round-banner-title");
            m_RoundBannerSubtitle = ReplaceWithStarLabel(root.Q<Label>("round-banner-subtitle")); // "+150★ bonus points"
            m_ChallengeOverlay = root.Q<VisualElement>("challenge-overlay");
            m_ChallengeTitleLabel = root.Q<Label>("challenge-title-label");
            m_ChallengeSubtitleLabel = root.Q<Label>("challenge-subtitle-label");
            m_ChallengeTimerBar = root.Q<ProgressBar>("challenge-timer-bar");
            m_ChallengeBetButtons = root.Q<VisualElement>("challenge-bet-buttons");
            m_ChallengeBetSuccessButton = root.Q<Button>("challenge-bet-success-button");
            m_ChallengeBetFailureButton = root.Q<Button>("challenge-bet-failure-button");
            m_ChallengeBetDeclineButton = root.Q<Button>("challenge-bet-decline-button");
            MenuUI.ApplyButtonFont(m_ChallengeBetSuccessButton);
            MenuUI.ApplyButtonFont(m_ChallengeBetFailureButton);
            MenuUI.ApplyButtonFont(m_ChallengeBetDeclineButton);
            m_ChallengeBetStatusLabel = root.Q<Label>("challenge-bet-status-label");
            m_ChallengeBetAnnouncements = root.Q<VisualElement>("challenge-bet-announcements");
        }

        /// <summary>
        /// Configures the appearance and initial state of UI elements.
        /// </summary>
        private void ConfigureUIElements()
        {
            // Configure message overlay
            if (m_MessageOverlay != null)
            {
                m_MessageOverlay.style.display = DisplayStyle.None;
            }

            // The round banner and challenge overlay start hidden too. Their UXML says display: none, but that has to
            // be set here in code as well: MatchIntro hides the HUD during the flyover and afterwards puts back each
            // element's code-set display value - which for these was "not set", so they reappeared (a stray
            // "ROUND OVER" in the middle of the screen for the whole round).
            if (m_RoundBanner != null) m_RoundBanner.style.display = DisplayStyle.None;
            if (m_ChallengeOverlay != null) m_ChallengeOverlay.style.display = DisplayStyle.None;

            // Configure progress bar colors
            if (m_PlayerHealthBar != null)
            {
                m_PlayerHealthBarFill = m_PlayerHealthBar.Q<VisualElement>(null, "unity-progress-bar__progress");
                if (m_PlayerHealthBarFill != null)
                {
                    m_PlayerHealthBarFill.style.backgroundColor = k_HealthBarColor;
                }
            }

            if (m_PlayerStaminaBar != null)
            {
                m_PlayerStaminaBarFill = m_PlayerStaminaBar.Q<VisualElement>(null, "unity-progress-bar__progress");
                if (m_PlayerStaminaBarFill != null)
                {
                    m_PlayerStaminaBarFill.style.backgroundColor = k_StaminaBarColor;
                }
            }
        }

        /// <summary>
        /// Queries for additional HUD elements.
        /// </summary>
        /// <param name="root">The root visual element of the UIDocument.</param>
        protected virtual void QueryHUDElements(VisualElement root)
        {
            // Override in derived classes to query additional HUD elements
        }

        /// <summary>
        /// Sets default HUD states.
        /// </summary>
        protected virtual void SetHUDDefaults()
        {
            // Override in derived classes to set default HUD states
        }

        #endregion

        #region Floating Stamina Bar

        /// <summary>
        /// Hides the old bottom-left health/stamina bars (health isn't a gameplay concept right now - it's still
        /// tracked in the back end, and the bars still get updated, for hazards later) and adds a small
        /// stamina bar that floats just above the player's head, shown only while stamina isn't full.
        /// </summary>
        private void BuildStaminaBar(VisualElement root)
        {
            var oldBars = root.Q<VisualElement>("health-info-container");
            if (oldBars != null) oldBars.style.display = DisplayStyle.None;

            m_StaminaFloat = new VisualElement { name = "stamina-float", pickingMode = PickingMode.Ignore };
            m_StaminaFloat.style.position = Position.Absolute;
            m_StaminaFloat.style.width = k_StaminaFloatWidth;
            m_StaminaFloat.style.height = k_StaminaFloatHeight;
            m_StaminaFloat.style.backgroundColor = new Color(0.06f, 0.06f, 0.06f, 0.7f);
            m_StaminaFloat.style.borderTopLeftRadius = m_StaminaFloat.style.borderTopRightRadius = 3;
            m_StaminaFloat.style.borderBottomLeftRadius = m_StaminaFloat.style.borderBottomRightRadius = 3;
            m_StaminaFloat.style.overflow = Overflow.Hidden;
            m_StaminaFloat.style.display = DisplayStyle.None;

            m_StaminaFloatFill = new VisualElement { pickingMode = PickingMode.Ignore };
            m_StaminaFloatFill.style.height = Length.Percent(100);
            m_StaminaFloatFill.style.width = Length.Percent(100);
            m_StaminaFloatFill.style.backgroundColor = new Color(k_StaminaBarColor.r, k_StaminaBarColor.g, k_StaminaBarColor.b, 0.95f);
            m_StaminaFloat.Add(m_StaminaFloatFill);

            root.Add(m_StaminaFloat);
        }

        private void UpdateStaminaFloat(float current, float max)
        {
            if (m_StaminaFloat == null || max <= 0f) return;

            float fraction = Mathf.Clamp01(current / max);
            m_StaminaFloatFill.style.width = Length.Percent(fraction * 100f);

            if (fraction >= 0.999f)
            {
                if (m_StaminaFullSince < 0f) m_StaminaFullSince = Time.time; // hidden shortly after it refills
            }
            else
            {
                m_StaminaFullSince = -1f;
                m_StaminaFloat.style.display = DisplayStyle.Flex;
            }
        }

        /// <summary>Keeps the stamina bar just above the player's head on screen, and hides it once stamina has been full for a moment.</summary>
        private void LateUpdate()
        {
            if (!IsOwner) return;
            SyncScoreboardScores();
            if (m_StaminaFloat == null) return;

            if (m_StaminaFullSince >= 0f && Time.time - m_StaminaFullSince >= k_StaminaHideDelay)
            {
                m_StaminaFloat.style.display = DisplayStyle.None;
            }
            if (m_StaminaFloat.resolvedStyle.display == DisplayStyle.None && m_StaminaFloat.style.display == DisplayStyle.None) return;

            Camera camera = Camera.main;
            IPanel panel = m_StaminaFloat.panel;
            if (camera == null || panel == null) return;

            float headHeight = 2f;
            if (TryGetComponent(out CharacterController controller)) headHeight = controller.center.y + controller.height * 0.5f;
            Vector3 head = transform.position + Vector3.up * (headHeight + 0.35f);

            if (camera.WorldToViewportPoint(head).z <= 0f)
            {
                m_StaminaFloat.style.visibility = Visibility.Hidden;
                return;
            }

            Vector2 point = RuntimePanelUtils.CameraTransformWorldToPanel(panel, head, camera);
            m_StaminaFloat.style.visibility = Visibility.Visible;
            m_StaminaFloat.style.left = point.x - k_StaminaFloatWidth * 0.5f;
            m_StaminaFloat.style.top = point.y - k_StaminaFloatHeight;
        }

        #endregion

        #region Notification System

        /// <summary>
        /// Adds a notification to the HUD notification system.
        /// </summary>
        /// <param name="message">The message text to display.</param>
        private void AddNotification(string message)
        {
            if (m_NotificationContainer == null) return;

            // Remove the oldest notification if at capacity
            if (m_ActiveNotifications.Count >= k_MaxNotifications)
            {
                RemoveNotification(m_ActiveNotifications[0]);
            }

            // Create notification elements
            var notificationElement = new VisualElement();
            notificationElement.AddToClassList("notification-item");

            // Text with a star in it ("Challenge complete! +100★") is drawn with the star picture.
            Label label = null;
            if (message != null && message.Contains(StarLabel.Token))
            {
                notificationElement.Add(new StarLabel(message, Justify.Center));
            }
            else
            {
                label = new Label(message);
                notificationElement.Add(label);
            }

            // Create notification data
            var notificationData = new NotificationData
            {
                Element = notificationElement,
                Label = label,
                Message = message
            };

            // Add to UI and tracking
            m_NotificationContainer.Add(notificationElement);
            m_ActiveNotifications.Add(notificationData);

            // Start lifetime management
            notificationData.LifetimeCoroutine = StartCoroutine(NotificationLifetimeCoroutine(notificationData));
        }

        /// <summary>
        /// Manages the lifetime of a notification, including fade-out animation.
        /// </summary>
        /// <param name="notification">The notification data to manage.</param>
        /// <returns>IEnumerator for coroutine execution.</returns>
        private IEnumerator NotificationLifetimeCoroutine(NotificationData notification)
        {
            yield return new WaitForSeconds(k_NotificationDuration);

            // Fade out animation
            if (notification.Element != null)
            {
                notification.Element.AddToClassList("notification-fade-out");
                // Wait for fade animation
                yield return new WaitForSeconds(0.3f);
            }

            RemoveNotification(notification);
        }

        /// <summary>
        /// Removes a notification from the HUD and cleans up its resources.
        /// </summary>
        /// <param name="notification">The notification to remove.</param>
        private void RemoveNotification(NotificationData notification)
        {
            if (notification == null) return;

            if (notification.LifetimeCoroutine != null)
            {
                StopCoroutine(notification.LifetimeCoroutine);
            }

            if (notification.Element != null && m_NotificationContainer != null)
            {
                m_NotificationContainer.Remove(notification.Element);
            }

            m_ActiveNotifications.Remove(notification);
        }

        /// <summary>
        /// Clears all active notifications from the HUD.
        /// </summary>
        private void ClearAllNotifications()
        {
            var notificationsToRemove = new List<NotificationData>(m_ActiveNotifications);
            foreach (var notification in notificationsToRemove)
            {
                RemoveNotification(notification);
            }
        }

        #endregion

        #region Private Helper Methods

        /// <summary>
        /// Validates that all required components are present.
        /// </summary>
        /// <returns>True if all components are valid, false otherwise.</returns>
        private bool ValidateComponents()
        {
            if (coreStats == null)
            {
                Debug.LogError("CoreHUD could not find CoreStatsHandler! The HUD will not function.", this);
                enabled = false;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Disables the HUD for non-owner clients.
        /// </summary>
        private void DisableForNonOwner()
        {
            if (TryGetComponent<UIDocument>(out var uiDoc))
            {
                uiDoc.enabled = false;
            }
            enabled = false;
        }

        /// <summary>
        /// Coroutine that performs initial HUD updates after spawn.
        /// </summary>
        /// <returns>IEnumerator for coroutine execution.</returns>
        private IEnumerator InitialHUDUpdate()
        {
            yield return null;

            if (coreStats != null)
            {
                foreach (var stat in coreStats.GetAllStats())
                {
                    HandleStatChanged(new StatChangePayload
                    {
                        statName = stat.name,
                        currentValue = stat.current,
                        maxValue = stat.max
                    });
                }
            }
        }

        /// <summary>
        /// Updates the local player's stat displays (health and stamina bars).
        /// </summary>
        /// <param name="payload">The stat change payload.</param>
        private void UpdateLocalPlayerStats(StatChangePayload payload)
        {
            if (payload.statID == StatKeys.Health)
            {
                if (m_PlayerHealthBar != null)
                {
                    m_PlayerHealthBar.highValue = payload.maxValue;
                    m_PlayerHealthBar.value = payload.currentValue;
                }
            }
            else if (payload.statID == StatKeys.Stamina)
            {
                if (m_PlayerStaminaBar != null)
                {
                    m_PlayerStaminaBar.highValue = payload.maxValue;
                    m_PlayerStaminaBar.value = payload.currentValue;
                }
                UpdateStaminaFloat(payload.currentValue, payload.maxValue);
            }
        }

        /// <summary>
        /// Processes elimination notifications when a player's health reaches zero.
        /// </summary>
        /// <param name="payload">The stat change payload to check for elimination.</param>
        private void ProcessEliminationNotification(StatChangePayload payload)
        {
            if (payload.statID == StatKeys.Health && payload.currentValue <= 0 && payload.sourceType == ModificationSource.Damage)
            {
                string sourcePlayerName = GetPlayerName(payload.sourcePlayerId);
                string targetPlayerName = GetPlayerName(payload.targetPlayerId);

                string eliminationMessage = (sourcePlayerName == targetPlayerName && payload.sourcePlayerId == payload.targetPlayerId)
                    ? Loc.F("{0} eliminated themselves", targetPlayerName)
                    : Loc.F("{0} eliminated {1}", sourcePlayerName, targetPlayerName);

                AddNotification(eliminationMessage);
            }
        }

        /// <summary>
        /// Gets a player name by ID, looking up from CorePlayerState.
        /// </summary>
        /// <param name="playerId">The player's id (see NetworkPlayers).</param>
        /// <returns>The player's display name or a fallback format.</returns>
        private string GetPlayerName(ulong playerId)
        {
            return NetworkPlayers.GetDisplayName(playerId);
        }

        #endregion

        #region Scoreboard & Round Timer

        /// <summary>
        /// Called whenever any player avatar spawns or despawns (NetworkPlayers.RosterChanged), to keep the
        /// scoreboard's rows in sync with who's actually in the game. Just rebuilds from scratch rather than
        /// tracking the specific player - simplest way to stay correct across joins/leaves, and cheap enough
        /// given expected player counts.
        /// </summary>
        private void HandleScoreboardRosterChanged()
        {
            RequestScoreboardRefresh();
        }

        /// <summary>
        /// Kicks off (or restarts) the retrying scoreboard refresh - see RefreshScoreboardUntilComplete for why
        /// a single RefreshScoreboard() call isn't reliable right after a connect event.
        /// </summary>
        private void RequestScoreboardRefresh()
        {
            if (m_ScoreboardRefreshCoroutine != null)
            {
                StopCoroutine(m_ScoreboardRefreshCoroutine);
            }
            m_ScoreboardRefreshCoroutine = StartCoroutine(RefreshScoreboardUntilComplete());
        }

        /// <summary>
        /// A newly-connected client's player object doesn't always exist yet the instant
        /// OnClientConnectedCallback fires - their scene sync / player-prefab spawn can still be in
        /// flight for a frame or more. RefreshScoreboard() silently skips any connected client it can't
        /// find a player object for, and since nothing else re-triggers a rebuild until the NEXT connect
        /// or disconnect, a client whose object wasn't ready yet could simply never get a row. Retry for
        /// a few seconds instead of assuming one attempt is enough.
        /// </summary>
        private IEnumerator RefreshScoreboardUntilComplete()
        {
            const int maxAttempts = 20;
            const float retryDelaySeconds = 0.25f;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                RefreshScoreboard();

                bool everyoneHasARow = true;
                foreach (ulong clientId in NetworkPlayers.Ids)
                {
                    if (!m_ScoreboardRows.ContainsKey(clientId))
                    {
                        everyoneHasARow = false;
                        break;
                    }
                }

                if (everyoneHasARow) yield break;
                yield return new WaitForSeconds(retryDelaySeconds);
            }
        }

        /// <summary>
        /// Rebuilds the scoreboard against the current connected-clients list: one row per connected player,
        /// showing their name (see <see cref="GetPlayerName"/>) and their live, server-authoritative score.
        /// </summary>
        private void RefreshScoreboard()
        {
            if (m_ScoreboardContainer == null) return;

            ClearScoreboardRows();

            // Semi-cooperative: the team's total (and the target it's chasing) sit above everyone's own score.
            // Practice has no target - just the player's own (pickup) score. Competitive (2026-12-20) has no team score:
            // just the players, best first (see SortCompetitiveScoreboard).
            bool competitive = MatchRules.IsCompetitive;
            if (!PracticeMode.IsActive && !competitive)
            {
                m_TotalScoreLabel = AddTeamRow("TOTAL", "scoreboard-total-score");
                m_TargetScoreLabel = AddTeamRow("TARGET", "scoreboard-target-score");
                var divider = new VisualElement();
                divider.AddToClassList("scoreboard-divider");
                m_ScoreboardContainer.Add(divider);
            }

            foreach (ulong clientId in NetworkPlayers.Ids)
            {
                if (!NetworkPlayers.TryGetComponent(clientId, out PlayerScore playerScore)) continue;

                var row = new VisualElement();
                row.AddToClassList("scoreboard-row");

                bool finished = RoundTimer.Instance != null && RoundTimer.Instance.IsPlayerFinished(clientId);
                bool outOfLives = finished && RoundTimer.Instance.IsPlayerOut(clientId);
                var nameLabel = new Label(NetworkPlayers.GetPlayerLabel(clientId) + (outOfLives ? " " + Loc.T("(out)") : finished ? " " + Loc.T("(finished)") : ""));
                nameLabel.AddToClassList("scoreboard-name");
                FixNameCell(nameLabel);
                if (finished) nameLabel.AddToClassList("scoreboard-name--finished");
                row.Add(nameLabel);

                var scoreLabel = new StarLabel(StarLabel.Amount(playerScore.Score), Justify.FlexEnd);
                scoreLabel.AddToClassList("scoreboard-score");
                FixScoreCell(scoreLabel);
                row.Add(scoreLabel);

                m_ScoreboardContainer.Add(row);
                m_ScoreboardOrder.Add(clientId);

                var scoreboardRow = new ScoreboardRow
                {
                    Element = row,
                    ScoreLabel = scoreLabel,
                    PlayerScoreComponent = playerScore,
                    AnyScoreChanged = UpdateTeamRows,
                    Shown = playerScore.Score
                };
                playerScore.ScoreChanged += scoreboardRow.HandleScoreChanged;
                m_ScoreboardRows[clientId] = scoreboardRow;
            }

            m_CompetitiveOrderKey = 0;
            UpdateTeamRows();
            ApplyScoreboardSize();
            SetScoreboardCursor(m_ScoreboardCursor);
        }

        private int m_CompetitiveOrderKey;

        /// <summary>
        /// Competitive (2026-12-20): the scoreboard is a race - rows in order of score, best at the top (ties by player number),
        /// re-ordered whenever a score changes the order.
        /// </summary>
        private void SortCompetitiveScoreboard()
        {
            if (m_ScoreboardContainer == null || m_ScoreboardRows.Count < 2) return;
            var ids = new List<ulong>(m_ScoreboardRows.Keys);
            ids.Sort((a, b) =>
            {
                PlayerScore pa = m_ScoreboardRows[a].PlayerScoreComponent, pb = m_ScoreboardRows[b].PlayerScoreComponent;
                // Level on points: whoever got there first stays ahead (2026-12-20).
                return CompetitiveStandings.CompareRound(
                    pa != null ? pa.Score : 0, pa != null ? pa.ScoreReachedAt : 0f, NetworkPlayers.GetPlayerNumber(a),
                    pb != null ? pb.Score : 0, pb != null ? pb.ScoreReachedAt : 0f, NetworkPlayers.GetPlayerNumber(b));
            });

            int key = 17;
            unchecked { foreach (ulong id in ids) key = key * 31 + (int)id; }
            if (key == m_CompetitiveOrderKey) return;
            m_CompetitiveOrderKey = key;

            foreach (ulong id in ids)
            {
                VisualElement element = m_ScoreboardRows[id].Element;
                if (element != null && element.parent == m_ScoreboardContainer) element.BringToFront();
            }
            m_ScoreboardOrder.Clear();
            m_ScoreboardOrder.AddRange(ids);
        }

        /// <summary>
        /// The chat's message builder (2026-11-10): outlines this player's row as the one being picked, or none (0).
        /// </summary>
        public void SetScoreboardCursor(ulong clientId)
        {
            m_ScoreboardCursor = clientId;
            foreach (KeyValuePair<ulong, ScoreboardRow> pair in m_ScoreboardRows)
            {
                VisualElement row = pair.Value.Element;
                if (row == null) continue;
                bool on = pair.Key == clientId && clientId != 0;
                float width = on ? 2f : 0f;
                row.style.borderTopWidth = row.style.borderBottomWidth = row.style.borderLeftWidth = row.style.borderRightWidth = width;
                row.style.borderTopColor = row.style.borderBottomColor = row.style.borderLeftColor = row.style.borderRightColor = Color.white;
                row.style.borderTopLeftRadius = row.style.borderTopRightRadius = row.style.borderBottomLeftRadius = row.style.borderBottomRightRadius = 4f;
                row.style.backgroundColor = on ? new Color(1f, 1f, 1f, 0.15f) : new Color(0f, 0f, 0f, 0f);
            }
        }

        /// <summary>
        /// The scoreboard sits in the top-left and may use the top 80% of the screen (the chat has the bottom
        /// 20%, 2026-11-10). If its rows don't fit - 16 players on a small screen - the text steps down a size
        /// (16, 14, 12, then 10 px) until they do; and back up when there's room again.
        /// </summary>
        private void FitScoreboard()
        {
            if (m_ScoreboardContainer == null || m_ScoreboardContainer.parent == null) return;
            UpdateScoreboardWidth();
            float parentHeight = m_ScoreboardContainer.parent.layout.height;
            if (float.IsNaN(parentHeight) || parentHeight <= 0f) return;

            float available = parentHeight * 0.8f - m_ScoreboardContainer.layout.y - 24f; // padding and a little gap
            float content = 0f;
            foreach (VisualElement child in m_ScoreboardContainer.Children())
            {
                if (float.IsNaN(child.layout.height)) return;
                content += child.layout.height + child.resolvedStyle.marginTop + child.resolvedStyle.marginBottom;
            }
            if (content <= 0f) return;

            int step = m_ScoreboardSizeStep;
            if (content > available && step < k_ScoreboardFontSizes.Length - 1)
            {
                step++;
            }
            else if (step > 0)
            {
                // Would the next size up still fit? (Rows scale with the text.)
                float scale = (k_ScoreboardFontSizes[step - 1] + 2f * k_ScoreboardRowPadding[step - 1]) /
                              (k_ScoreboardFontSizes[step] + 2f * k_ScoreboardRowPadding[step]);
                if (content * scale <= available * 0.95f) step--;
            }
            if (step == m_ScoreboardSizeStep) return;
            m_ScoreboardSizeStep = step;
            ApplyScoreboardSize();
        }

        private float m_ScoreboardWidth = -1f;

        /// <summary>
        /// The scoreboard's width (2026-12-01): always room for the longest name row - "Player 16: " plus
        /// <see cref="NameFilter.MaxLength"/> (16) capital Ws, measured in the scoreboard's own font at its current size -
        /// next to a 5-digit score, so a full-length name never ends in "...". (A "(finished)" / "(out)" after a long name
        /// may still be cut; the row also turns grey.) At most 45% of the screen's width. Was a fixed 280 px (CoreHUD.uss),
        /// which cut "Player 1: Parkour Player".
        /// </summary>
        private void UpdateScoreboardWidth()
        {
            if (m_ScoreboardContainer == null) return;
            Label sample = m_ScoreboardContainer.Q<Label>(className: "scoreboard-name");
            if (sample == null || sample.panel == null) return;

            float size = k_ScoreboardFontSizes[m_ScoreboardSizeStep];
            string longest = Loc.F("Player {0}", 16) + ": " + new string('W', NameFilter.MaxLength);
            Vector2 measured = sample.MeasureTextSize(longest, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            if (float.IsNaN(measured.x) || measured.x <= 0f) return;
            float drawnSize = sample.resolvedStyle.fontSize;
            if (!float.IsNaN(drawnSize) && drawnSize > 0f) measured.x *= size / drawnSize; // measured at the size it's drawn at now

            // Name + its right margin (6) + the score cell + row padding (6 + 6) + highlight border (2 + 2) +
            // the container's padding (10 + 10) + a little slack for the label's own padding.
            float width = Mathf.Ceil(measured.x + 6f + Mathf.Round(size * k_ScoreCellEms) + 12f + 4f + 20f + 12f);
            float screen = m_ScoreboardContainer.parent != null ? m_ScoreboardContainer.parent.layout.width : float.NaN;
            if (!float.IsNaN(screen) && screen > 0f) width = Mathf.Min(width, screen * 0.45f);
            if (Mathf.Abs(width - m_ScoreboardWidth) < 1f) return;
            m_ScoreboardWidth = width;
            m_ScoreboardContainer.style.width = width;
        }

        private void ApplyScoreboardSize()
        {
            if (m_ScoreboardContainer == null) return;
            float size = k_ScoreboardFontSizes[m_ScoreboardSizeStep];
            float padding = k_ScoreboardRowPadding[m_ScoreboardSizeStep];
            foreach (VisualElement row in m_ScoreboardContainer.Children())
            {
                if (!row.ClassListContains("scoreboard-row")) continue;
                row.style.paddingTop = padding;
                row.style.paddingBottom = padding;
                foreach (VisualElement cell in row.Children())
                {
                    cell.style.fontSize = size;
                    if (cell.ClassListContains("scoreboard-score")) cell.style.minWidth = Mathf.Round(size * k_ScoreCellEms);
                }
            }
            UpdateScoreboardWidth();
        }

        /// <summary>One of the TOTAL / TARGET rows at the top of the scoreboard. Returns its value label.</summary>
        private StarLabel AddTeamRow(string title, string scoreClass)
        {
            var row = new VisualElement();
            row.AddToClassList("scoreboard-row");
            row.AddToClassList("scoreboard-team-row");

            var nameLabel = new Label(title);
            nameLabel.AddToClassList("scoreboard-name");
            FixNameCell(nameLabel);
            row.Add(nameLabel);

            var valueLabel = new StarLabel(StarLabel.Amount(0), Justify.FlexEnd);
            valueLabel.AddToClassList("scoreboard-score");
            valueLabel.AddToClassList(scoreClass);
            FixScoreCell(valueLabel);
            row.Add(valueLabel);

            m_ScoreboardContainer.Add(row);
            return valueLabel;
        }

        /// <summary>
        /// Score cells (2026-11-15): one line, never squeezed, at least wide enough for a 5-digit score and its star
        /// (the width follows the font size, ApplyScoreboardSize). Before, a long name pushed the star onto a second line.
        /// </summary>
        private void FixScoreCell(StarLabel label)
        {
            label.style.flexWrap = Wrap.NoWrap;
            label.style.flexShrink = 0;
            label.style.minWidth = Mathf.Round(k_ScoreboardFontSizes[m_ScoreboardSizeStep] * k_ScoreCellEms);
        }

        /// <summary>Name cells take what's left of the row and end in "..." if that's not enough.</summary>
        private static void FixNameCell(Label label)
        {
            label.style.flexShrink = 1;
            label.style.flexGrow = 1;
            label.style.minWidth = 0;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.style.marginRight = 6;
        }

        /// <summary>
        /// Every 0.25 s, puts each row's live score back on the scoreboard if it differs from what's shown
        /// (2026-11-15). A score set while its row was being made - the owner's starting points at spawn, or a
        /// remote player's first replicated value - raised no ScoreChanged, so the row kept showing 0 through
        /// the flyover and into the round, while TOTAL (added up live) was right.
        /// </summary>
        private void SyncScoreboardScores()
        {
            if (m_ScoreboardRows.Count == 0 || Time.unscaledTime < m_NextScoreSync) return;
            m_NextScoreSync = Time.unscaledTime + 0.25f;

            foreach (ScoreboardRow row in m_ScoreboardRows.Values)
            {
                if (row.PlayerScoreComponent == null || row.ScoreLabel == null) continue;
                int score = row.PlayerScoreComponent.Score;
                if (score == row.Shown) continue;
                row.Shown = score;
                row.ScoreLabel.text = StarLabel.Amount(score);
            }
            UpdateTeamRows(); // TARGET can also arrive late
        }

        /// <summary>Re-adds everyone's score into TOTAL and refreshes TARGET (green once the team has reached it).</summary>
        private void UpdateTeamRows()
        {
            if (!PracticeMode.IsActive && MatchRules.IsCompetitive) { SortCompetitiveScoreboard(); return; } // no team rows (2026-12-20)

            int total = RoundTimer.ComputeTeamTotal();
            int target = RoundTimer.Instance != null ? RoundTimer.Instance.TeamTarget : 0;

            if (m_TotalScoreLabel != null) m_TotalScoreLabel.text = StarLabel.Amount(total);
            if (m_TargetScoreLabel != null)
            {
                m_TargetScoreLabel.text = target > 0 ? StarLabel.Amount(target) : "-";
                bool met = target > 0 && total >= target;
                m_TargetScoreLabel.EnableInClassList("scoreboard-target-met", met);
                m_TotalScoreLabel?.EnableInClassList("scoreboard-target-met", met);
            }
        }

        /// <summary>
        /// Unsubscribes and removes every currently-displayed scoreboard row.
        /// </summary>
        private void ClearScoreboardRows()
        {
            foreach (var row in m_ScoreboardRows.Values)
            {
                if (row.PlayerScoreComponent != null)
                {
                    row.PlayerScoreComponent.ScoreChanged -= row.HandleScoreChanged;
                }
                m_ScoreboardContainer?.Remove(row.Element);
            }
            m_ScoreboardRows.Clear();
            m_ScoreboardOrder.Clear();
            m_ScoreboardContainer?.Clear();
            m_TotalScoreLabel = null;
            m_TargetScoreLabel = null;
        }

        /// <summary>
        /// Updates the round timer label whenever the server-authoritative countdown changes.
        /// </summary>
        private void HandleRoundTimerChanged(float previousValue, float newValue)
        {
            UpdateTimerLabel(newValue);
        }

        /// <summary>
        /// Formats and applies the given number of seconds remaining to the round timer label, as M:SS.
        /// </summary>
        private void UpdateTimerLabel(float secondsRemaining)
        {
            if (m_RoundTimerLabel == null || PracticeMode.IsActive) return;
            m_RoundTimerLabel.text = FormatTime(secondsRemaining);
        }

        private void HandleBonusTimerChanged(float previousValue, float newValue)
        {
            UpdateBonusTimerLabel(newValue);
        }

        /// <summary>The bonus timer, dimmed once it has run out (finishing then earns no bonus).</summary>
        private void UpdateBonusTimerLabel(float secondsRemaining)
        {
            if (PracticeMode.IsActive) return;
            if (m_BonusTimerLabel != null) m_BonusTimerLabel.text = FormatTime(secondsRemaining);
            m_BonusTimerContainer?.EnableInClassList("hud-timer--expired", Mathf.CeilToInt(secondsRemaining) <= 0);
        }

        private static string FormatTime(float secondsRemaining)
        {
            int totalSeconds = Mathf.Max(0, Mathf.CeilToInt(secondsRemaining));
            return $"{totalSeconds / 60}:{totalSeconds % 60:00}";
        }

        /// <summary>
        /// Practice has no time limit: the bonus box goes away and the round box becomes a "PRACTICE"
        /// stopwatch counting up from when the player arrived, handy for timing routes.
        /// </summary>
        private void SetUpPracticeTimer()
        {
            if (m_BonusTimerContainer != null) m_BonusTimerContainer.style.display = DisplayStyle.None;
            if (m_RoundTimerCaption != null) m_RoundTimerCaption.text = "PRACTICE";
            PracticeMode.StartRun();
            if (m_RoundTimerLabel == null) return;

            // Practice Challenges times runs to the hundredth, from the start flag to Challenge Complete (see
            // PracticeMode); Practice Map counts whole seconds from arrival.
            bool hundredths = PracticeMode.IsChallenge;
            m_RoundTimerLabel.text = hundredths ? "0:00.00" : "0:00";
            bool shownItemUsed = false;
            m_RoundTimerLabel.schedule.Execute(() =>
            {
                float elapsed = PracticeMode.RunSeconds;
                int seconds = Mathf.FloorToInt(elapsed);
                m_RoundTimerLabel.text = hundredths ? PracticeMode.FormatRunTime(elapsed) : $"{seconds / 60}:{seconds % 60:00}";

                // Practice Challenges: a run that used an item can't be a record - say so on the stopwatch (2026-11-11).
                bool itemUsed = hundredths && PracticeMode.RunUsedItem;
                if (itemUsed == shownItemUsed) return;
                shownItemUsed = itemUsed;
                if (m_RoundTimerCaption != null) m_RoundTimerCaption.text = Loc.T(itemUsed ? "ITEM USED" : "PRACTICE");
                m_RoundTimerLabel.style.color = itemUsed ? new StyleColor(new Color(1f, 0.6f, 0.2f)) : new StyleColor(StyleKeyword.Null);
            }).Every(hundredths ? 30 : 250);
        }

        private void HandleRoundInfoChanged()
        {
            if (PracticeMode.IsActive) { UpdateTeamRows(); return; }
            if (m_RoundTimerCaption != null && m_SubscribedRoundTimer != null)
            {
                m_RoundTimerCaption.text = Loc.F("ROUND {0}", m_SubscribedRoundTimer.RoundNumber);
                // Max Rounds (2026-11-13): "ROUND 3/5".
                if (m_SubscribedRoundTimer.MaxRounds > 0) m_RoundTimerCaption.text += "/" + m_SubscribedRoundTimer.MaxRounds;
            }
            UpdateTeamRows();
        }

        private void HandleFinishedPlayersChanged()
        {
            RequestScoreboardRefresh(); // "(finished)" markers
            UpdateChallengeBetControlsVisibility(); // a finished player can't wager any more
        }

        /// <summary>Someone reached the end point: a banner for this player, a notification for anyone else.</summary>
        private void HandlePlayerFinished(ulong playerId, int bonusPoints)
        {
            if (playerId == OwnerClientId)
            {
                ShowBanner("FINISHED!", bonusPoints > 0 ? Loc.F("+{0} bonus points", StarLabel.Amount(bonusPoints)) : "No time left on the bonus timer", null, 3f);
            }
            else
            {
                AddNotification(bonusPoints > 0
                    ? Loc.F("{0} reached the end! +{1}", GetPlayerName(playerId), StarLabel.Amount(bonusPoints))
                    : Loc.F("{0} reached the end!", GetPlayerName(playerId)));
            }
        }

        /// <summary>Someone ran out of lives: a banner for this player, a notification for anyone else.</summary>
        private void HandlePlayerOut(ulong playerId)
        {
            if (playerId == OwnerClientId)
            {
                ShowBanner(Loc.T("OUT OF LIVES"), Loc.T("You're out for the rest of the round."), false, 4f);
            }
            else
            {
                AddNotification(Loc.F("{0} is out of lives!", GetPlayerName(playerId)));
            }
            RequestScoreboardRefresh();
        }

        /// <summary>Someone completed a challenge (ChallengeManager): a notification, worded for this player or another.</summary>
        private void HandleChallengeCompleted(ulong playerId, int courseIndex, int points, int timePoints, int firstPoints)
        {
            if (this == null)
            {
                // Destroyed without despawning (a scene unload) - a static event would otherwise keep calling.
                ChallengeManager.ChallengeCompleted -= HandleChallengeCompleted;
                return;
            }

            if (playerId == OwnerClientId)
            {
                // "+205★ (120 + 85 time bonus)" when the bonus timer added some (2026-12-13); Competitive's first-completion
                // points too: "+160★ (120 + 30 time bonus + 10 for being first)" (2026-12-20).
                int basePoints = points - timePoints - firstPoints;
                AddNotification(points <= 0 ? Loc.T("Challenge complete!")
                    : firstPoints > 0 && timePoints > 0 ? Loc.F("Challenge complete! +{0} ({1} + {2} time bonus + {3} for being first)", StarLabel.Amount(points), basePoints, timePoints, firstPoints)
                    : firstPoints > 0 ? Loc.F("Challenge complete! +{0} ({1} + {2} for being first)", StarLabel.Amount(points), basePoints, firstPoints)
                    : timePoints > 0 ? Loc.F("Challenge complete! +{0} ({1} + {2} time bonus)", StarLabel.Amount(points), basePoints, timePoints)
                    : Loc.F("Challenge complete! +{0}", StarLabel.Amount(points)));
                AudioVolumeService.PlayOneShot(GameSounds.ChallengeSuccess, AudioCategory.SoundEffects, Vector3.zero);

                // Practice Challenges: the run's time (PracticeMode stopped the stopwatch and checked the record).
                if (PracticeMode.IsChallenge && PracticeMode.RunCompleted)
                {
                    string time = PracticeMode.FormatRunTime(PracticeMode.RunSeconds);
                    AddNotification(PracticeMode.LastRunWasRecord ? Loc.F("New record! {0}", time)
                        : PracticeMode.RunUsedItem ? Loc.F("Time: {0} - item used, not a record", time)
                        : Loc.F("Time: {0}", time));
                }
            }
            else
            {
                AddNotification(firstPoints > 0
                    ? Loc.F("{0} was the first to complete a challenge! +{1}", GetPlayerName(playerId), StarLabel.Amount(points))
                    : points > 0
                    ? Loc.F("{0} completed a challenge! +{1}", GetPlayerName(playerId), StarLabel.Amount(points))
                    : Loc.F("{0} completed a challenge!", GetPlayerName(playerId)));
            }
        }

        /// <summary>A completion earned the team a challenge's time bonus (ChallengeManager, 2026-12-07): seconds back on the clock.</summary>
        private void HandleTimeBonusAwarded(ulong playerId, int courseIndex, int seconds)
        {
            if (this == null)
            {
                ChallengeManager.TimeBonusAwarded -= HandleTimeBonusAwarded;
                return;
            }
            AddNotification(playerId == OwnerClientId
                ? Loc.F("Time bonus! +{0}s", seconds)
                : Loc.F("{0} earned a time bonus! +{1}s", GetPlayerName(playerId), seconds));
            PlayTimeBonusPop(seconds);
        }

        /// <summary>This player climbed onto a dinosaur (2026-12-25): "+1" and the star.</summary>
        private void HandleDinosaurRideRewarded(int points)
        {
            if (this == null)
            {
                LocalActionTracker.DinosaurRideRewarded -= HandleDinosaurRideRewarded;
                return;
            }
            AddNotification("+" + StarLabel.Amount(points));
        }

        /// <summary>Someone set off a pump (2026-12-25): who flooded which floor, and what everyone got for it.</summary>
        private void HandlePumpPointsAwarded(int floor, ulong playerId, int points)
        {
            if (this == null)
            {
                RisingWaterManager.PumpPointsAwarded -= HandlePumpPointsAwarded;
                return;
            }
            AddNotification(playerId == OwnerClientId
                ? Loc.F("You flooded floor {0}! Everyone gets +{1}", floor, StarLabel.Amount(points))
                : Loc.F("{0} flooded floor {1}! Everyone gets +{2}", GetPlayerName(playerId), floor, StarLabel.Amount(points)));
        }

        // =====================================================================================
        // Time bonus pop on the round clock (2026-12-13)
        // =====================================================================================

        private const float TimePopSeconds = 2f;
        private static readonly Color TimePopGold = new Color(1f, 0.86f, 0.3f);
        private static readonly Color TimePopGreen = new Color(0.5f, 1f, 0.55f);
        private static Texture2D s_StopwatchTexture;

        /// <summary>
        /// Seconds just went on the round clock: a stopwatch and "+10s" burst out under the clock (big, then settling,
        /// with a ring of sparks), hang there a moment and drift up into it as they fade; the clock itself flashes green
        /// and gives a little bounce.
        /// </summary>
        private void PlayTimeBonusPop(int seconds)
        {
            if (m_RoundTimerLabel == null || m_UIDocument == null || PracticeMode.IsActive || seconds <= 0) return;
            VisualElement root = m_UIDocument.rootVisualElement;
            Rect clock = (m_RoundTimerLabel.parent ?? m_RoundTimerLabel).worldBound; // the clock's box (round-timer-container)
            if (root == null || float.IsNaN(clock.x) || clock.width <= 0f) return;

            var pop = new VisualElement { pickingMode = PickingMode.Ignore };
            pop.style.position = Position.Absolute;
            pop.style.flexDirection = FlexDirection.Row;
            pop.style.alignItems = Align.Center;
            pop.style.left = clock.center.x;
            pop.style.top = clock.yMax + 6f;
            pop.style.translate = new Translate(Length.Percent(-50), 0);
            pop.style.opacity = 0f;

            if (s_StopwatchTexture == null) s_StopwatchTexture = Resources.Load<Texture2D>("Icons/Stopwatch");
            if (s_StopwatchTexture != null)
            {
                var icon = new Image { image = s_StopwatchTexture, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                icon.style.width = 34;
                icon.style.height = 34;
                icon.style.marginRight = 6;
                pop.Add(icon);
            }
            var text = new Label("+" + seconds + "s") { pickingMode = PickingMode.Ignore };
            text.style.fontSize = 32;
            text.style.color = TimePopGold;
            text.style.unityFontStyleAndWeight = FontStyle.Bold;
            text.style.unityTextOutlineWidth = 1.2f;
            text.style.unityTextOutlineColor = new Color(0.15f, 0.08f, 0f, 1f);
            text.style.textShadow = new TextShadow { offset = new Vector2(0f, 2f), blurRadius = 4f, color = new Color(0f, 0f, 0f, 0.6f) };
            pop.Add(text);
            root.Add(pop);

            // A ring of little gold sparks from the middle of the pop.
            var sparks = new List<(VisualElement Element, Vector2 Direction)>();
            const int SparkCount = 10;
            for (int i = 0; i < SparkCount; i++)
            {
                float angle = (i + 0.5f) / SparkCount * Mathf.PI * 2f;
                var spark = new VisualElement { pickingMode = PickingMode.Ignore };
                spark.style.position = Position.Absolute;
                spark.style.width = 6;
                spark.style.height = 6;
                spark.style.borderTopLeftRadius = spark.style.borderTopRightRadius = 3;
                spark.style.borderBottomLeftRadius = spark.style.borderBottomRightRadius = 3;
                spark.style.backgroundColor = i % 2 == 0 ? TimePopGold : Color.white;
                spark.style.left = clock.center.x - 3f;
                spark.style.top = clock.yMax + 23f;
                root.Add(spark);
                sparks.Add((spark, new Vector2(Mathf.Cos(angle), Mathf.Sin(angle) * 0.6f)));
            }

            float start = Time.unscaledTime;
            IVisualElementScheduledItem tick = null;
            tick = pop.schedule.Execute(() =>
            {
                float t = Time.unscaledTime - start;
                if (this == null || m_RoundTimerLabel == null || t >= TimePopSeconds)
                {
                    pop.RemoveFromHierarchy();
                    foreach ((VisualElement spark, Vector2 _) in sparks) spark.RemoveFromHierarchy();
                    if (m_RoundTimerLabel != null)
                    {
                        m_RoundTimerLabel.style.color = new StyleColor(StyleKeyword.Null);
                        m_RoundTimerLabel.style.scale = new StyleScale(StyleKeyword.Null);
                    }
                    tick?.Pause();
                    return;
                }

                // The pop: burst in (overshoot), settle, hang, then drift up into the clock and fade.
                float scale, rise = 0f, alpha = 1f;
                if (t < 0.18f) { float k = t / 0.18f; scale = Mathf.Lerp(0.3f, 1.35f, 1f - (1f - k) * (1f - k)); alpha = k; }
                else if (t < 0.35f) scale = Mathf.Lerp(1.35f, 1f, (t - 0.18f) / 0.17f);
                else if (t < 1.3f) scale = 1f + 0.04f * Mathf.Sin((t - 0.35f) * 9f);
                else
                {
                    float k = (t - 1.3f) / (TimePopSeconds - 1.3f);
                    scale = Mathf.Lerp(1f, 0.6f, k);
                    rise = Mathf.Lerp(0f, 26f, k * k);
                    alpha = 1f - k;
                }
                pop.style.scale = new Scale(Vector3.one * scale);
                pop.style.opacity = alpha;
                pop.style.translate = new Translate(Length.Percent(-50), -rise);

                // Sparks: fly out and fade in the first half second.
                float sk = Mathf.Clamp01(t / 0.55f);
                foreach ((VisualElement spark, Vector2 direction) in sparks)
                {
                    float distance = 70f * (1f - (1f - sk) * (1f - sk));
                    spark.style.translate = new Translate(direction.x * distance, direction.y * distance);
                    spark.style.opacity = 1f - sk;
                }

                // The clock: flashes green and bounces, easing back by the time the pop leaves.
                float flash = t < 0.15f ? t / 0.15f : Mathf.Clamp01(1f - (t - 0.15f) / 1.2f);
                m_RoundTimerLabel.style.color = Color.Lerp(Color.white, TimePopGreen, flash);
                float bounce = t < 0.6f ? 1f + 0.22f * Mathf.Sin(t / 0.6f * Mathf.PI) * (1f - t / 0.6f * 0.5f) : 1f;
                m_RoundTimerLabel.style.scale = new Scale(Vector3.one * bounce);
            }).Every(16);
        }

        private void HandleRoundPhaseChanged(RoundTimer.RoundPhase phase)
        {
            UpdateChallengeBetControlsVisibility();
            if (m_SubscribedRoundTimer == null) return;

            switch (phase)
            {
                case RoundTimer.RoundPhase.Intro:
                case RoundTimer.RoundPhase.Countdown:
                case RoundTimer.RoundPhase.Playing:
                    // Nothing round-over-ish belongs on screen before or during play (a timed banner like
                    // "FINISHED!" hides itself).
                    if (m_BannerHideCoroutine == null && m_RoundBanner != null) m_RoundBanner.style.display = DisplayStyle.None;
                    break;

                case RoundTimer.RoundPhase.Tallying:
                    ShowBanner("ROUND OVER", "Adding up the scores...", null, 0f);
                    break;

                case RoundTimer.RoundPhase.Ended:
                    if (m_SubscribedRoundTimer.IsCompetitive)
                    {
                        // Competitive (2026-12-20): no target - who won the round.
                        ShowCompetitiveRoundWinner();
                        break;
                    }
                    bool reached = m_SubscribedRoundTimer.TargetReached;
                    string score = Loc.F("Team scored {0} of {1}", StarLabel.Amount(m_SubscribedRoundTimer.FinalTeamTotal), StarLabel.Amount(m_SubscribedRoundTimer.TeamTarget));
                    ShowBanner(reached ? "TARGET REACHED!" : "TARGET MISSED", score, reached, 0f);
                    UpdateTeamRows();
                    break;
            }
        }

        /// <summary>Competitive round over: "ROUND WINNER" with the best score this round (a tie goes to whoever got there first) - green when it's this player.</summary>
        private void ShowCompetitiveRoundWinner()
        {
            ulong best = 0;
            int bestScore = int.MinValue, bestNumber = int.MaxValue;
            float bestReached = float.MaxValue;
            foreach (ulong id in NetworkPlayers.Ids)
            {
                if (!NetworkPlayers.TryGetComponent(id, out PlayerScore score)) continue;
                int number = NetworkPlayers.GetPlayerNumber(id);
                if (best == 0 || CompetitiveStandings.CompareRound(score.Score, score.ScoreReachedAt, number, bestScore, bestReached, bestNumber) < 0)
                {
                    best = id;
                    bestScore = score.Score;
                    bestReached = score.ScoreReachedAt;
                    bestNumber = number;
                }
            }
            if (best == 0)
            {
                ShowBanner(Loc.T("ROUND OVER"), "", null, 0f);
                return;
            }
            bool mine = best == OwnerClientId;
            ShowBanner(mine ? Loc.T("YOU WON THE ROUND!") : Loc.T("ROUND WINNER"),
                       GetPlayerName(best) + " - " + StarLabel.Amount(bestScore), mine ? true : (bool?)null, 0f);
        }

        /// <summary>Shows the upper-middle banner; hides it again after <paramref name="hideAfterSeconds"/> (0 = keep it).</summary>
        /// <summary>Swaps a UXML label for a StarLabel in the same place, with the same name and classes (so its USS still applies).</summary>
        private static StarLabel ReplaceWithStarLabel(Label label)
        {
            if (label == null || label.parent == null) return null;
            var star = new StarLabel(label.text, Justify.Center) { name = label.name };
            foreach (string c in label.GetClasses()) star.AddToClassList(c);
            star.pickingMode = PickingMode.Ignore;
            VisualElement parent = label.parent;
            parent.Insert(parent.IndexOf(label), star);
            label.RemoveFromHierarchy();
            return star;
        }

        private void ShowBanner(string title, string subtitle, bool? good, float hideAfterSeconds)
        {
            if (m_RoundBanner == null) return;

            if (m_BannerHideCoroutine != null)
            {
                StopCoroutine(m_BannerHideCoroutine);
                m_BannerHideCoroutine = null;
            }

            if (m_RoundBannerTitle != null) m_RoundBannerTitle.text = title;
            if (m_RoundBannerSubtitle != null) m_RoundBannerSubtitle.text = subtitle ?? "";
            m_RoundBanner.EnableInClassList("round-banner--good", good == true);
            m_RoundBanner.EnableInClassList("round-banner--bad", good == false);
            m_RoundBanner.style.display = DisplayStyle.Flex;

            if (hideAfterSeconds > 0f)
            {
                m_BannerHideCoroutine = StartCoroutine(HideBannerAfter(hideAfterSeconds));
            }
        }

        private IEnumerator HideBannerAfter(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            m_BannerHideCoroutine = null;
            if (m_SubscribedRoundTimer != null && m_SubscribedRoundTimer.Phase != RoundTimer.RoundPhase.Playing) yield break;
            if (m_RoundBanner != null) m_RoundBanner.style.display = DisplayStyle.None;
        }

        #endregion

        #region Challenge Betting Overlay

        /// <summary>
        /// Wires the three betting buttons once, at HUD creation - unlike the scoreboard's rows, these are
        /// static UI elements that just get shown/hidden, never rebuilt.
        /// </summary>
        private void ConfigureChallengeBetButtons()
        {
            if (m_ChallengeBetSuccessButton != null) m_ChallengeBetSuccessButton.clicked += () => PlaceBet(ChallengeBetChoice.Success);
            if (m_ChallengeBetFailureButton != null) m_ChallengeBetFailureButton.clicked += () => PlaceBet(ChallengeBetChoice.Failure);
            if (m_ChallengeBetDeclineButton != null) m_ChallengeBetDeclineButton.clicked += () => PlaceBet(ChallengeBetChoice.Decline);
        }

        /// <summary>
        /// Sends this player's bet to the server and updates this client's own view immediately - the
        /// server is the actual source of truth (see ChallengeManager.PlaceBetRpc), this is just so the
        /// buttons don't linger after being clicked while waiting for the round trip.
        /// </summary>
        private void PlaceBet(ChallengeBetChoice choice)
        {
            if (ChallengeManager.Instance == null) return;

            m_HasPlacedBetThisWindow = true;
            ChallengeManager.Instance.PlaceBet(choice);

            UpdateChallengeBetControlsVisibility();
            if (m_ChallengeBetStatusLabel != null)
            {
                m_ChallengeBetStatusLabel.style.display = DisplayStyle.Flex;
                m_ChallengeBetStatusLabel.text = choice == ChallengeBetChoice.Decline
                    ? "You declined to bet."
                    : Loc.F("You bet: {0}", Loc.T(DescribeBetChoice(choice)));
            }
        }

        /// <summary>
        /// Shows or hides the whole betting overlay when a betting window opens or closes, and refreshes
        /// its contents (challenge name, challenger, timer, bet controls, announcements) while it's open.
        /// </summary>
        private void HandleBettingWindowActiveChanged(bool previousValue, bool isActive)
        {
            if (isActive)
            {
                // A new window - this player hasn't bet in it yet (see RefreshChallengeOverlay).
                m_HasPlacedBetThisWindow = false;
            }

            if (isActive && m_ChallengeBetStatusLabel != null)
            {
                m_ChallengeBetStatusLabel.style.display = DisplayStyle.None;
            }

            // GameManager locks and hides the cursor for normal gameplay (mouse-look movement). That's
            // exactly what made the betting buttons uninteractable: a locked cursor doesn't move around
            // the screen, so a click always lands wherever the (invisible) cursor already was - never on
            // a button. Give the cursor back while the overlay is up, and re-lock it once betting closes
            // so movement/look return to normal. Fully qualified because UnityEngine.UIElements (used
            // throughout this file) also declares its own Cursor type for USS cursor styling.
            if (!InGameMenu.IsOpen) // the Escape menu owns the cursor while it's open
            {
                UnityEngine.Cursor.lockState = isActive ? CursorLockMode.None : CursorLockMode.Locked;
                UnityEngine.Cursor.visible = isActive;
            }

            RefreshChallengeOverlay();
        }

        /// <summary>
        /// Updates the countdown bar as the server ticks it down.
        /// </summary>
        private void HandleBettingTimeRemainingChanged(float previousValue, float newValue)
        {
            if (m_ChallengeTimerBar != null)
            {
                m_ChallengeTimerBar.value = newValue;
            }
        }

        /// <summary>
        /// Rebuilds the "so-and-so has bet" announcements whenever the server's bettor list changes.
        /// </summary>
        private void HandleActiveBettorsChanged()
        {
            RefreshBettorAnnouncements();
        }

        /// <summary>
        /// Refreshes every part of the betting overlay against ChallengeManager's current state. Safe to
        /// call at any time - a fresh window resets <see cref="m_HasPlacedBetThisWindow"/> via
        /// HandleBettingWindowActiveChanged before this runs, so re-entering an already-open window (e.g.
        /// on late join) won't wrongly show buttons to someone who already bet.
        /// </summary>
        private void RefreshChallengeOverlay()
        {
            if (m_ChallengeOverlay == null || ChallengeManager.Instance == null) return;

            bool isActive = ChallengeManager.Instance.IsBettingWindowActive;
            m_ChallengeOverlay.style.display = isActive ? DisplayStyle.Flex : DisplayStyle.None;
            if (!isActive) return;

            string challengeName = ChallengeManager.Instance.ActiveChallengeName;
            ulong challengerId = ChallengeManager.Instance.ActiveChallengerClientId;

            if (m_ChallengeTitleLabel != null) m_ChallengeTitleLabel.text = challengeName;
            if (m_ChallengeSubtitleLabel != null) m_ChallengeSubtitleLabel.text = Loc.F("{0} is attempting this challenge", GetPlayerName(challengerId));
            if (m_ChallengeTimerBar != null)
            {
                m_ChallengeTimerBar.highValue = ChallengeManager.Instance.BettingWindowSeconds;
                m_ChallengeTimerBar.value = ChallengeManager.Instance.BettingTimeRemaining;
            }

            UpdateChallengeBetControlsVisibility();
            RefreshBettorAnnouncements();
        }

        /// <summary>
        /// The challenging player never sees the betting buttons (only the countdown), and once anyone has
        /// placed their bet for this window, the buttons hide for them too.
        /// </summary>
        private void UpdateChallengeBetControlsVisibility()
        {
            if (m_ChallengeBetButtons == null || ChallengeManager.Instance == null) return;

            bool isLocalPlayerTheChallenger = OwnerClientId == ChallengeManager.Instance.ActiveChallengerClientId;
            bool canWager = ChallengeManager.IsRoundOpenFor(OwnerClientId); // not once you've reached the end point
            bool showButtons = !isLocalPlayerTheChallenger && !m_HasPlacedBetThisWindow && canWager;
            m_ChallengeBetButtons.style.display = showButtons ? DisplayStyle.Flex : DisplayStyle.None;

            if (!canWager && !isLocalPlayerTheChallenger && !m_HasPlacedBetThisWindow && m_ChallengeBetStatusLabel != null
                && ChallengeManager.Instance.IsBettingWindowActive)
            {
                m_ChallengeBetStatusLabel.style.display = DisplayStyle.Flex;
                m_ChallengeBetStatusLabel.text = "You've finished this round - no more predictions.";
            }
        }

        /// <summary>
        /// Rebuilds the "[Player Name] has bet on the outcome of [Challenge Name]" rows. Doesn't reveal
        /// which of the three options anyone picked - just that they wagered.
        /// </summary>
        private void RefreshBettorAnnouncements()
        {
            if (m_ChallengeBetAnnouncements == null || ChallengeManager.Instance == null) return;

            m_ChallengeBetAnnouncements.Clear();
            string challengeName = ChallengeManager.Instance.ActiveChallengeName;

            foreach (ulong bettorId in ChallengeManager.Instance.ActiveBettorClientIds)
            {
                var label = new Label(Loc.F("{0} has bet on the outcome of {1}", GetPlayerName(bettorId), challengeName));
                label.AddToClassList("challenge-bet-announcement");
                m_ChallengeBetAnnouncements.Add(label);
            }
        }

        private static string DescribeBetChoice(ChallengeBetChoice choice)
        {
            return choice switch
            {
                ChallengeBetChoice.Success => "He succeeds in under both Pars",
                ChallengeBetChoice.Failure => "He fails to achieve both pars",
                _ => "Declined"
            };
        }

        #endregion
    }
}
