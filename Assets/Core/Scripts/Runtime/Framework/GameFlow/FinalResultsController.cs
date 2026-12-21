using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Final Results scene (2026-12-11), loaded for everyone by the master's RoundTimer when the game is over (a target
    /// missed, or the last of the Max Rounds played). Everything here is local - every client recorded every round as it
    /// ended (MatchStats) and every Predictions Market purchase (PredictionMarket).
    ///
    /// THE SCENE: the results_screen platform against the practice-challenge sky; everyone's character stands on it at
    /// random spots, all facing the same way, clapping (a procedural pose over their idle - <see cref="ClapPose"/>), while
    /// the camera slowly goes round the platform.
    ///
    /// THE PAGES (one button at the bottom moves on once a page is done; until then it's greyed out):
    ///   1. ROUND RESULTS - Round / Target / Team Score. Each round's name slides in from the left over 2 s, a second later
    ///      its target pops in, a second later the team's score (confetti when the target was reached), a second later the
    ///      next round. After a missed round every later round up to the game's length (Max Rounds, or 12 when unlimited)
    ///      is "Round N: N/A" with the target it would have had and a score of 0. -> PREDICTIONS MARKET RESULTS
    ///   2. PREDICTIONS MARKET RESULTS - Option / Count / Outcome / Payout for every prediction someone bought, the same
    ///      way. -> FINAL RESULTS
    ///   3. FINAL RESULTS - the Final Target (every round's target added up, times the Target Score Growth) and the team's
    ///      total under it from 0: each round's score flies in, disappears into it and adds on, then the market's payout.
    ///      Reached: a big burst of confetti and applause. Not skippable. -> SEE FULL RESULTS (the Game Results tables,
    ///      <see cref="GameResults.OpenEmbedded"/>, which has Leave Game).
    /// On pages 1 and 2 a click, A (the pad's own confirm) or Enter / Space finishes the animation playing and starts the
    /// next one. When the rows reach the bottom, the ones on screen slide off to the left to make room.
    ///
    /// COMPETITIVE (2026-12-20) - two pages instead:
    ///   1. ROUND WINNERS - Round / Winner / Score, the same slide-and-pop as the rounds page, confetti on every winner.
    ///   2. FINAL STANDINGS - Place / Player / each round's points / Total, every player's line revealed from last place up
    ///      (the rounds pop in one by one, then the total counts up), then "THE WINNER IS..." as the announcer says
    ///      game_winner_is and the winner's number (player01 - player16), the winner's name slams in, and the screen fills
    ///      with confetti (and applause). The winner stands in the middle of the platform. -> SEE FULL RESULTS.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class FinalResultsController : MonoBehaviour
    {
        [Header("Scene")]
        [Tooltip("results_screen.glb - the platform everyone stands on.")]
        [SerializeField] private GameObject platformPrefab;

        [Tooltip("The sky (the practice challenges' - Core's skybox).")]
        [SerializeField] private Material skybox;

        [Tooltip("The player Animator Controller - the characters stand in its idle.")]
        [SerializeField] private RuntimeAnimatorController playerAnimator;

        [Tooltip("The middle of the platform's top, in world space.")]
        [SerializeField] private Vector3 platformCenter = new Vector3(-8f, 10f, 8f);

        [Tooltip("Characters stand within this distance of the middle.")]
        [SerializeField] private float standRadius = 4.5f;

        [Tooltip("The way everyone faces (degrees about Y; 0 = +Z).")]
        [SerializeField] private float facingYaw = 180f;

        [SerializeField] private float cameraDistance = 11f;
        [SerializeField] private float cameraHeight = 3.5f;
        [Tooltip("Degrees per second the camera goes round the platform.")]
        [SerializeField] private float cameraDegreesPerSecond = 6f;

        [Header("Sound")]
        [SerializeField] private AudioClip selectSound;
        [Tooltip("Played with the big confetti when the Final Target is reached (a placeholder for now).")]
        [SerializeField] private AudioClip applause;

        [Header("Flow")]
        [SerializeField] private string exitSceneName = "MainMenu";
        [Tooltip("Seconds before presses count, so a button still held from the round doesn't skip anything.")]
        [SerializeField] private float inputDelaySeconds = 1f;

        // Timings from the design (seconds).
        private const float SlideSeconds = 2f;
        private const float Gap = 1f;
        private const float PopSeconds = 0.35f;
        private const float ClearSeconds = 0.45f;
        private const float FlySeconds = 1.1f;
        private const float AddSeconds = 0.7f;

        private static readonly Color Gold = new Color(1f, 0.82f, 0.3f);
        private static readonly Color PassedColor = new Color(0.45f, 0.95f, 0.45f);
        private static readonly Color MissedColor = new Color(1f, 0.4f, 0.35f);
        private static readonly Color DimColor = new Color(0.6f, 0.6f, 0.62f);
        private static readonly Color YesColor = new Color(0.1f, 0.55f, 0.15f);
        private static readonly Color NoColor = new Color(0.85f, 0.1f, 0.1f);

        // ------------------------------------------------------------------------------ data

        private struct RoundLine
        {
            public int Number;
            public string MapId;
            public bool Played;
            public bool Passed;
            public int Target;
            public int Score;
        }

        private readonly List<RoundLine> m_Rounds = new List<RoundLine>();

        // Competitive (2026-12-20).
        private bool m_Competitive;
        private List<CompetitiveStandings.Standing> m_Standings = new List<CompetitiveStandings.Standing>();
        private readonly List<int> m_PlayedRounds = new List<int>();
        private float m_NextShower = -1f;
        private int m_ShowersLeft;
        private VisualElement m_WinnerBand;
        private List<PredictionMarket.Settled> m_Market;
        private int m_FinalTarget;
        private int m_MarketPayout;
        private int m_MaxRounds;

        // ------------------------------------------------------------------------------ 3D

        private Camera m_Camera;
        private float m_CameraAngle;

        // ------------------------------------------------------------------------------ UI

        private VisualElement m_Root, m_Panel, m_Header, m_Rows, m_Page3, m_ConfettiLayer;
        private Label m_Title, m_SkipHint;
        private Button m_NextButton;
        private Action m_NextAction;
        private float m_ButtonReadyAt = -1f;
        private readonly UIConfetti m_Confetti = new UIConfetti();

        // ------------------------------------------------------------------------------ steps

        private sealed class Step
        {
            public float Delay;
            public float Duration;
            public Action Begin;
            public Action<float> Tick;
            public Action End;
        }

        private readonly List<Step> m_Steps = new List<Step>();
        private int m_StepIndex;
        private float m_StepTime;
        private bool m_StepBegun;
        private bool m_Skippable;
        private int m_PendingPage; // the page to start once the layout is ready (0 = none)

        private float m_ShownTime;
        private bool m_Exiting;
        private bool m_FullResultsOpen;

        // =====================================================================================
        // Unity
        // =====================================================================================

        private void Awake()
        {
            GamepadUIBindingFix.Apply();
            m_ShownTime = Time.unscaledTime;
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;

            m_Competitive = MatchRules.IsCompetitive;
            GatherResults();
            BuildWorld();

            // The menus' panel settings may clear the screen before drawing the UI - here the 3D scene has to show through.
            UIDocument document = GetComponent<UIDocument>();
            if (document.panelSettings != null && document.panelSettings.clearColor)
            {
                PanelSettings copy = Instantiate(document.panelSettings);
                copy.clearColor = false;
                document.panelSettings = copy;
            }
            BuildUI(document.rootVisualElement);
            m_PendingPage = 1;
        }

        private void OnEnable()
        {
            if (FusionSessionService.HasInstance) FusionSessionService.Instance.GameEnded += HandleGameEnded;
        }

        private void OnDisable()
        {
            if (FusionSessionService.HasInstance) FusionSessionService.Instance.GameEnded -= HandleGameEnded;
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            m_Confetti.Update(dt);
            if (m_ShowersLeft > 0 && Time.unscaledTime >= m_NextShower && m_Root != null)
            {
                m_ShowersLeft--;
                m_NextShower = Time.unscaledTime + 0.7f;
                m_Confetti.Shower(m_Root.worldBound, 70);
            }

            if (m_FullResultsOpen) return;
            if (!m_FullResultsOpen && UnityEngine.Cursor.lockState != CursorLockMode.None)
            {
                UnityEngine.Cursor.lockState = CursorLockMode.None;
                UnityEngine.Cursor.visible = true;
            }

            // A page starts once the panel has a size (the row space decides how many rows fit).
            if (m_PendingPage != 0)
            {
                float h = m_Rows.layout.height;
                if (float.IsNaN(h) || h <= 1f) return;
                int page = m_PendingPage;
                m_PendingPage = 0;
                StartPage(page);
            }

            if (m_Skippable && Time.unscaledTime - m_ShownTime >= inputDelaySeconds && SkipPressed())
            {
                SkipStep();
            }
            RunSteps(dt);

            if (m_ButtonReadyAt >= 0f && Time.unscaledTime >= m_ButtonReadyAt)
            {
                m_ButtonReadyAt = -1f;
                m_NextButton.SetEnabled(true);
                MenuUI.FocusFirst(m_NextButton);
            }
        }

        private void LateUpdate()
        {
            if (m_Camera == null) return;
            m_CameraAngle += cameraDegreesPerSecond * Time.unscaledDeltaTime;
            float a = m_CameraAngle * Mathf.Deg2Rad;
            Vector3 offset = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * cameraDistance + Vector3.up * cameraHeight;
            m_Camera.transform.position = platformCenter + offset;
            m_Camera.transform.LookAt(platformCenter + Vector3.up * 1.1f);
        }

        // =====================================================================================
        // The numbers
        // =====================================================================================

        private void GatherResults()
        {
            HostGameRulesData rules = MatchRules.Get(null);
            m_MaxRounds = rules != null && rules.HasRoundLimit ? rules.MaxRounds : 0;

            var played = new Dictionary<int, MatchStats.Round>();
            int lastPlayed = 0, players = 1;
            foreach (MatchStats.Round round in MatchStats.Rounds)
            {
                played[round.RoundNumber] = round;
                if (round.RoundNumber >= lastPlayed)
                {
                    lastPlayed = round.RoundNumber;
                    players = Mathf.Max(1, round.Players.Count);
                }
            }

            int total = Mathf.Max(PredictionMarket.TotalRounds(rules), lastPlayed);
            long targetSum = 0;
            for (int n = 1; n <= total; n++)
            {
                var line = new RoundLine { Number = n };
                if (played.TryGetValue(n, out MatchStats.Round round))
                {
                    line.Played = true;
                    line.Passed = round.Passed;
                    line.MapId = round.MapId;
                    line.Target = round.TeamTarget;
                    line.Score = round.TeamTotal;
                }
                else
                {
                    line.Target = rules != null ? MatchProgress.PerPlayerTarget(rules, n) * players : 0;
                }
                targetSum += line.Target;
                m_Rounds.Add(line);
            }

            if (m_Competitive)
            {
                m_Standings = CompetitiveStandings.Totals();
                foreach (MatchStats.Round round in MatchStats.Rounds) m_PlayedRounds.Add(round.RoundNumber);
                string winner = m_Standings.Count > 0 ? $"{m_Standings[0].Name} ({m_Standings[0].Total})" : "nobody";
                Debug.Log($"[FinalResults] Competitive: {m_PlayedRounds.Count} round(s), {m_Standings.Count} player(s), winner {winner}.");
            }

            float growth = rules != null ? rules.TargetScoreGrowth : 1f;
            m_FinalTarget = (int)Math.Round(targetSum * (double)growth, MidpointRounding.AwayFromZero);
            m_Market = PredictionMarket.SettleAll();
            m_MarketPayout = PredictionMarket.TotalPayout();
            Debug.Log($"[FinalResults] {m_Rounds.Count} round(s), final target {m_FinalTarget} ({targetSum} x {growth}), " +
                      $"{m_Market.Count} market prediction(s) paying {m_MarketPayout}.");
        }

        private int TeamTotal()
        {
            int sum = m_MarketPayout;
            foreach (RoundLine line in m_Rounds) if (line.Played) sum += line.Score;
            return sum;
        }

        // =====================================================================================
        // The 3D scene
        // =====================================================================================

        private void BuildWorld()
        {
            if (skybox != null)
            {
                RenderSettings.skybox = skybox;
                DynamicGI.UpdateEnvironment();
            }

            var cameraObject = new GameObject("Final Results Camera") { tag = "MainCamera" };
            m_Camera = cameraObject.AddComponent<Camera>();
            m_Camera.clearFlags = CameraClearFlags.Skybox;
            m_Camera.fieldOfView = 50f;
            m_Camera.nearClipPlane = 0.1f;
            m_Camera.farClipPlane = 2000f;
            m_CameraAngle = facingYaw; // start in front of everyone
            LateUpdate();

            var sunObject = new GameObject("Sun");
            sunObject.transform.rotation = new Quaternion(0.6869529f, -0.48342943f, -0.03174258f, 0.5416495f); // Core's light
            Light sun = sunObject.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = Color.white;
            sun.intensity = 1f;
            sun.shadows = LightShadows.Soft;

            if (platformPrefab != null) Instantiate(platformPrefab);
            else Debug.LogWarning("[FinalResults] No platform prefab set.", this);

            SpawnCharacters();
        }

        private void SpawnCharacters()
        {
            CharacterCatalog catalog = CharacterCatalog.Load();
            if (catalog == null) return;
            GameplaySettingsData settings = GameplaySettings.Current;

            var ids = new List<int>();
            IReadOnlyList<MatchStats.Round> rounds = MatchStats.Rounds;
            if (rounds.Count > 0)
            {
                foreach (MatchStats.PlayerLine line in rounds[rounds.Count - 1].Players) ids.Add(line.PlayerId);
            }
            if (ids.Count == 0 && FusionSessionService.HasInstance)
            {
                Fusion.NetworkRunner runner = FusionSessionService.Instance.GameRunner;
                if (runner != null && runner.IsRunning) foreach (Fusion.PlayerRef p in runner.ActivePlayers) ids.Add(p.PlayerId);
            }

            CharacterCatalog.Entry fallback = null;
            foreach (CharacterCatalog.Entry e in catalog.GetSelectable(true)) { if (e.IsUsable) { fallback = e; break; } }

            var spots = new List<Vector3>();
            var random = new System.Random();
            Quaternion facing = Quaternion.Euler(0f, facingYaw, 0f);
            // Competitive (2026-12-20): the winner takes the middle of the platform, everyone else around them.
            int winnerId = m_Competitive && m_Standings.Count > 0 ? m_Standings[0].PlayerId : -1;
            if (winnerId >= 0 && ids.Remove(winnerId)) ids.Insert(0, winnerId);
            foreach (int id in ids)
            {
                string picked = SessionProfiles.TryGet(id, out SessionProfile profile) ? profile.CharacterId : string.Empty;
                CharacterCatalog.Entry entry = catalog.ResolveForViewer(picked, settings.ArachnophobiaMode, settings.ArachnophiliaMode) ?? fallback;
                if (entry == null || entry.model == null) continue;

                Vector3 spot = id == winnerId ? platformCenter : PickSpot(spots, random);
                spots.Add(spot);
                GameObject character = Instantiate(entry.model, spot, facing * entry.model.transform.rotation);
                character.name = "Clapping " + entry.id;

                Animator animator = character.GetComponentInChildren<Animator>();
                if (animator == null) continue;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                if (playerAnimator != null) animator.runtimeAnimatorController = playerAnimator;
                if (animator.runtimeAnimatorController != null)
                {
                    SetIfPresent(animator, "Grounded", true);
                    SetIfPresent(animator, "Speed", 0f);
                    SetIfPresent(animator, "MotionSpeed", 1f);
                }
                ClapPose clap = animator.gameObject.AddComponent<ClapPose>();
                clap.Setup(animator, facing, (float)random.NextDouble() * 6.28f, 2.2f + (float)random.NextDouble() * 0.8f,
                           0.3f + (float)random.NextDouble() * 1.2f);
            }
        }

        private Vector3 PickSpot(List<Vector3> taken, System.Random random)
        {
            Vector3 best = platformCenter;
            float bestGap = -1f;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                double angle = random.NextDouble() * Math.PI * 2.0;
                float r = standRadius * Mathf.Sqrt((float)random.NextDouble());
                Vector3 spot = platformCenter + new Vector3((float)Math.Cos(angle) * r, 0f, (float)Math.Sin(angle) * r);
                float gap = float.MaxValue;
                foreach (Vector3 t in taken) gap = Mathf.Min(gap, Vector3.Distance(t, spot));
                if (gap >= 1.4f) return spot;
                if (gap > bestGap) { bestGap = gap; best = spot; }
            }
            return best;
        }

        private static void SetIfPresent(Animator animator, string name, float value)
        {
            foreach (AnimatorControllerParameter p in animator.parameters)
            {
                if (p.name == name && p.type == AnimatorControllerParameterType.Float) { animator.SetFloat(name, value); return; }
            }
        }

        private static void SetIfPresent(Animator animator, string name, bool value)
        {
            foreach (AnimatorControllerParameter p in animator.parameters)
            {
                if (p.name == name && p.type == AnimatorControllerParameterType.Bool) { animator.SetBool(name, value); return; }
            }
        }

        // =====================================================================================
        // The panel
        // =====================================================================================

        private void BuildUI(VisualElement root)
        {
            m_Root = root;
            root.style.flexGrow = 1;
            root.RegisterCallback<NavigationCancelEvent>(evt => evt.StopPropagation());
            root.RegisterCallback<PointerDownEvent>(_ => m_PointerSkip = true, TrickleDown.TrickleDown);

            m_Panel = new VisualElement();
            m_Panel.style.position = Position.Absolute;
            m_Panel.style.left = Length.Percent(14);
            m_Panel.style.right = Length.Percent(14);
            m_Panel.style.top = Length.Percent(5);
            m_Panel.style.bottom = Length.Percent(5);
            m_Panel.style.backgroundColor = new Color(0f, 0f, 0f, 0.62f);
            m_Panel.style.borderTopLeftRadius = m_Panel.style.borderTopRightRadius = 10;
            m_Panel.style.borderBottomLeftRadius = m_Panel.style.borderBottomRightRadius = 10;
            m_Panel.style.paddingTop = 18;
            m_Panel.style.paddingBottom = 16;
            m_Panel.style.paddingLeft = 28;
            m_Panel.style.paddingRight = 28;
            m_Panel.style.overflow = Overflow.Hidden;
            root.Add(m_Panel);

            m_Title = new Label();
            m_Title.style.fontSize = 36;
            m_Title.style.color = Gold;
            m_Title.style.unityTextAlign = TextAnchor.MiddleCenter;
            m_Title.style.marginBottom = 10;
            m_Panel.Add(m_Title);

            m_Header = new VisualElement();
            m_Header.style.flexDirection = FlexDirection.Row;
            m_Header.style.borderBottomWidth = 2;
            m_Header.style.borderBottomColor = new Color(1f, 1f, 1f, 0.5f);
            m_Header.style.paddingBottom = 4;
            m_Panel.Add(m_Header);

            m_Rows = new VisualElement();
            m_Rows.style.flexGrow = 1;
            m_Rows.style.overflow = Overflow.Hidden;
            m_Panel.Add(m_Rows);

            m_Page3 = new VisualElement { pickingMode = PickingMode.Ignore };
            m_Page3.style.position = Position.Absolute;
            m_Page3.style.left = m_Page3.style.right = 0;
            m_Page3.style.top = 70;
            m_Page3.style.bottom = 90;
            m_Page3.style.display = DisplayStyle.None;
            m_Panel.Add(m_Page3);

            var bottom = new VisualElement();
            bottom.style.alignItems = Align.Center;
            bottom.style.marginTop = 8;
            m_Panel.Add(bottom);

            m_SkipHint = new Label(Loc.T("Click or press A to skip ahead"));
            m_SkipHint.style.fontSize = 13;
            m_SkipHint.style.color = DimColor;
            m_SkipHint.style.marginBottom = 4;
            bottom.Add(m_SkipHint);

            m_NextButton = MenuUI.MakeButton("", () => { if (m_ButtonReadyAt < 0f) m_NextAction?.Invoke(); }, selectSound, 380f);
            m_NextButton.SetEnabled(false);
            bottom.Add(m_NextButton);

            m_ConfettiLayer = new VisualElement { pickingMode = PickingMode.Ignore };
            m_ConfettiLayer.style.position = Position.Absolute;
            m_ConfettiLayer.style.left = m_ConfettiLayer.style.right = m_ConfettiLayer.style.top = m_ConfettiLayer.style.bottom = 0;
            root.Add(m_ConfettiLayer);
            m_Confetti.Layer = m_ConfettiLayer;
        }

        private void SetHeader(params (string text, float percent)[] columns)
        {
            m_Header.Clear();
            for (int i = 0; i < columns.Length; i++)
            {
                var label = new Label(Loc.T(columns[i].text));
                label.style.width = Length.Percent(columns[i].percent);
                label.style.fontSize = 20;
                label.style.color = Color.white;
                label.style.unityTextAlign = i == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
                m_Header.Add(label);
            }
        }

        private void SetButton(string text, Action action)
        {
            m_NextButton.text = Loc.T(text);
            m_NextButton.SetEnabled(false);
            m_NextAction = action;
        }

        private void PageDone()
        {
            m_Skippable = false;
            m_SkipHint.style.visibility = Visibility.Hidden;
            m_ButtonReadyAt = Time.unscaledTime + 0.35f; // so the press that finished it doesn't also press the button
        }

        // =====================================================================================
        // Steps
        // =====================================================================================

        private void Add(float delay, float duration, Action begin = null, Action<float> tick = null, Action end = null)
        {
            m_Steps.Add(new Step { Delay = delay, Duration = duration, Begin = begin, Tick = tick, End = end });
        }

        private void RunSteps(float dt)
        {
            while (m_StepIndex < m_Steps.Count)
            {
                Step step = m_Steps[m_StepIndex];
                m_StepTime += dt;
                dt = 0f;
                if (!m_StepBegun)
                {
                    if (m_StepTime < step.Delay) return;
                    m_StepBegun = true;
                    step.Begin?.Invoke();
                }
                float k = step.Duration <= 0f ? 1f : Mathf.Clamp01((m_StepTime - step.Delay) / step.Duration);
                step.Tick?.Invoke(k);
                if (k < 1f) return;
                step.End?.Invoke();
                NextStep(0f);
            }
        }

        private void NextStep(float startTime)
        {
            m_StepIndex++;
            m_StepTime = startTime;
            m_StepBegun = false;
            if (m_StepIndex == m_Steps.Count) PageDone();
        }

        /// <summary>Finishes the animation playing (or waiting) and starts the next one right away.</summary>
        private void SkipStep()
        {
            if (m_StepIndex >= m_Steps.Count) return;
            Step step = m_Steps[m_StepIndex];
            if (!m_StepBegun) step.Begin?.Invoke();
            step.Tick?.Invoke(1f);
            step.End?.Invoke();
            NextStep(0f);
            if (m_StepIndex < m_Steps.Count) m_StepTime = m_Steps[m_StepIndex].Delay; // no wait before the next
        }

        private bool m_PointerSkip;

        private bool SkipPressed()
        {
            bool pointer = m_PointerSkip;
            m_PointerSkip = false;
            if (ChatOverlay.IsOpen) return false;
            if (pointer) return true;
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame ||
                                     keyboard.spaceKey.wasPressedThisFrame)) return true;
            return GamepadUIBindingFix.ConfirmPressed();
        }

        private void StartPage(int page)
        {
            m_Steps.Clear();
            m_StepIndex = 0;
            m_StepTime = 0f;
            m_StepBegun = false;
            m_Rows.Clear();
            m_OnScreen.Clear();
            m_PointerSkip = false;

            switch (page)
            {
                case 1: if (m_Competitive) BuildRoundWinnersPage(); else BuildRoundsPage(); break;
                case 2: if (m_Competitive) BuildStandingsPage(); else BuildMarketPage(); break;
                default: BuildFinalPage(); break;
            }
            if (m_Steps.Count == 0) PageDone();
        }

        // =====================================================================================
        // Page 1 - round results
        // =====================================================================================

        private const float RoundRowHeight = 52f;
        private static readonly float[] RoundColumns = { 46f, 27f, 27f };

        private void BuildRoundsPage()
        {
            m_Title.text = Loc.T("ROUND RESULTS");
            SetHeader(("Round", RoundColumns[0]), ("Target", RoundColumns[1]), ("Team Score", RoundColumns[2]));
            SetButton("Predictions Market Results", () => m_PendingPage = 2);
            StartSkippable();

            int capacity = Capacity(RoundRowHeight);
            int filled = 0;
            for (int i = 0; i < m_Rounds.Count; i++)
            {
                RoundLine line = m_Rounds[i];
                VisualElement row = null;
                Label name = null;
                StarLabel score = null;
                float delay = i == 0 ? 0.4f : Gap;

                if (filled >= capacity) { AddClear(delay); delay = 0.1f; filled = 0; }
                filled++;

                string roundText = line.Played
                    ? Loc.F("Round {0}", line.Number) + ": " + MapName(line.MapId)
                    : Loc.F("Round {0}", line.Number) + ": " + Loc.T("N/A");

                Add(delay, SlideSeconds,
                    begin: () =>
                    {
                        row = MakeRow(RoundRowHeight);
                        name = MakeCell(roundText, RoundColumns[0], 22, line.Played ? Color.white : DimColor, TextAnchor.MiddleLeft);
                        StarLabel target = MakeStarCell(StarLabel.Amount(line.Target), RoundColumns[1], 22, Color.white);
                        score = MakeStarCell(StarLabel.Amount(line.Played ? line.Score : 0), RoundColumns[2], 24,
                                             !line.Played ? DimColor : line.Passed ? PassedColor : MissedColor);
                        row.Add(name);
                        row.Add(target);
                        row.Add(score);
                        Hide(target);
                        Hide(score);
                        AddRow(row);
                    },
                    tick: k => name.style.translate = new Translate(Length.Percent(-160f * (1f - EaseOut(k))), 0f));

                Add(Gap, PopSeconds, tick: k => Pop(row[1], k));

                Add(Gap, PopSeconds,
                    begin: () => { if (line.Played && line.Passed) m_Confetti.Burst(Center(score), 40, 380f); },
                    tick: k => Pop(score, k));
            }
        }

        // =====================================================================================
        // Competitive page 1 - round winners (2026-12-20)
        // =====================================================================================

        private static readonly float[] WinnerColumns = { 40f, 36f, 24f };

        private void BuildRoundWinnersPage()
        {
            m_Title.text = Loc.T("ROUND WINNERS");
            SetHeader(("Round", WinnerColumns[0]), ("Winner", WinnerColumns[1]), ("Score", WinnerColumns[2]));
            SetButton("Final Standings", () => m_PendingPage = 2);
            StartSkippable();

            int capacity = Capacity(RoundRowHeight);
            int filled = 0;
            int i = 0;
            foreach (MatchStats.Round round in MatchStats.Rounds)
            {
                MatchStats.PlayerLine winner = CompetitiveStandings.RoundWinner(round);
                VisualElement row = null;
                Label name = null;
                Label who = null;
                StarLabel score = null;
                float delay = i == 0 ? 0.4f : Gap;
                i++;
                if (filled >= capacity) { AddClear(delay); delay = 0.1f; filled = 0; }
                filled++;

                string roundText = Loc.F("Round {0}", round.RoundNumber) + ": " + MapName(round.MapId);
                Add(delay, SlideSeconds,
                    begin: () =>
                    {
                        row = MakeRow(RoundRowHeight);
                        name = MakeCell(roundText, WinnerColumns[0], 22, Color.white, TextAnchor.MiddleLeft);
                        who = MakeCell(winner != null ? winner.Name : "-", WinnerColumns[1], 24, Gold, TextAnchor.MiddleCenter);
                        who.style.whiteSpace = WhiteSpace.NoWrap;
                        who.style.overflow = Overflow.Hidden;
                        who.style.textOverflow = TextOverflow.Ellipsis;
                        score = MakeStarCell(StarLabel.Amount(winner != null ? winner.Score : 0), WinnerColumns[2], 24, PassedColor);
                        row.Add(name);
                        row.Add(who);
                        row.Add(score);
                        Hide(who);
                        Hide(score);
                        AddRow(row);
                    },
                    tick: k => name.style.translate = new Translate(Length.Percent(-160f * (1f - EaseOut(k))), 0f));

                Add(Gap, PopSeconds,
                    begin: () => { if (winner != null) m_Confetti.Burst(Center(who), 40, 380f); },
                    tick: k => Pop(who, k));
                Add(Gap * 0.6f, PopSeconds, tick: k => Pop(score, k));
            }

            if (i == 0)
            {
                Label none = MakeCell(Loc.T("No results"), 100f, 22, DimColor, TextAnchor.MiddleCenter);
                none.style.marginTop = 30;
                Add(0.3f, PopSeconds, begin: () => m_Rows.Add(none), tick: k => Pop(none, k));
            }
        }

        // =====================================================================================
        // Competitive page 2 - final standings and the winner (2026-12-20)
        // =====================================================================================

        private void BuildStandingsPage()
        {
            m_Title.text = Loc.T("FINAL STANDINGS");
            int rounds = m_PlayedRounds.Count;
            float roundShare = rounds > 0 ? 44f / rounds : 0f;
            var columns = new List<(string, float)> { ("Place", 9f), ("Player", rounds > 0 ? 29f : 73f) };
            for (int r = 0; r < rounds; r++) columns.Add((Loc.F("R{0}", m_PlayedRounds[r]), roundShare));
            columns.Add(("Total", 18f));
            SetHeader(columns.ToArray());
            SetButton("See Full Results", OpenFullResults);
            StartSkippable();

            int count = m_Standings.Count;
            if (count == 0)
            {
                Label none = MakeCell(Loc.T("No results"), 100f, 22, DimColor, TextAnchor.MiddleCenter);
                none.style.marginTop = 30;
                Add(0.3f, PopSeconds, begin: () => m_Rows.Add(none), tick: k => Pop(none, k));
                return;
            }

            // Every line fits on one page: rows shrink (down to 26 px) for a full game.
            float space = m_Rows.layout.height;
            float rowHeight = Mathf.Clamp(float.IsNaN(space) ? 46f : space / count, 26f, 52f);
            int nameSize = Mathf.RoundToInt(Mathf.Lerp(15f, 24f, (rowHeight - 26f) / 26f));
            int numberSize = Mathf.Max(13, nameSize - 2);
            int roundSize = rounds > 6 ? Mathf.Max(12, numberSize - 4) : numberSize;

            var rows = new VisualElement[count];
            var roundCells = new List<StarLabel>[count];
            var totals = new StarLabel[count];
            for (int p = 0; p < count; p++)
            {
                CompetitiveStandings.Standing s = m_Standings[p];
                bool first = s.Place == 1;
                VisualElement row = MakeRow(rowHeight);
                if (s.PlayerId == (int)NetworkPlayers.LocalClientId || IsLocalPlayer(s.PlayerId)) row.style.backgroundColor = new Color(0.35f, 0.6f, 1f, 0.2f);
                row.Add(MakeCell(Ordinal(s.Place), 9f, nameSize, first ? Gold : Color.white, TextAnchor.MiddleCenter));
                Label who = MakeCell(s.Name, rounds > 0 ? 29f : 73f, nameSize, first ? Gold : Color.white, TextAnchor.MiddleLeft);
                who.style.whiteSpace = WhiteSpace.NoWrap;
                who.style.overflow = Overflow.Hidden;
                who.style.textOverflow = TextOverflow.Ellipsis;
                row.Add(who);
                roundCells[p] = new List<StarLabel>();
                foreach (int number in m_PlayedRounds)
                {
                    int points = s.ByRound.TryGetValue(number, out int v) ? v : 0;
                    StarLabel cell = MakeStarCell(s.ByRound.ContainsKey(number) ? StarLabel.Amount(points) : "-", roundShare, roundSize, Color.white);
                    cell.style.flexWrap = Wrap.NoWrap;
                    Hide(cell);
                    row.Add(cell);
                    roundCells[p].Add(cell);
                }
                totals[p] = MakeStarCell(StarLabel.Amount(0), 18f, numberSize + 2, first ? Gold : PassedColor);
                totals[p].style.flexWrap = Wrap.NoWrap;
                Hide(totals[p]);
                row.Add(totals[p]);
                Hide(row);
                rows[p] = row;
                m_Rows.Add(row);
            }

            // Last place first, up to the winner.
            float delay = 0.4f;
            for (int p = count - 1; p >= 0; p--)
            {
                int index = p;
                CompetitiveStandings.Standing s = m_Standings[index];
                VisualElement row = rows[index];
                Add(delay, 0.6f, tick: k =>
                {
                    row.style.opacity = Mathf.Clamp01(k * 2f);
                    row.style.translate = new Translate(Length.Percent(-110f * (1f - EaseOut(k))), 0f);
                });
                foreach (StarLabel cell in roundCells[index])
                {
                    StarLabel c = cell;
                    Add(0.12f, 0.25f, tick: k => Pop(c, k));
                }
                StarLabel total = totals[index];
                int target = s.Total;
                Add(0.15f, 0.7f,
                    begin: () => total.style.opacity = 1f,
                    tick: k =>
                    {
                        total.text = StarLabel.Amount(Mathf.RoundToInt(Mathf.Lerp(0f, target, EaseOut(k))));
                        total.style.scale = new Scale(Vector3.one * (1f + 0.35f * Mathf.Sin(k * Mathf.PI)));
                    },
                    end: () => m_Confetti.Burst(Center(total), index == 0 ? 30 : 14, 300f));
                delay = index > 3 ? 0.35f : 0.8f; // the top places take their time
            }

            AddWinnerReveal(rows[0], m_Standings[0]);
        }

        /// <summary>"THE WINNER IS..." with the announcer, then the winner's name slams in over a sea of confetti.</summary>
        private void AddWinnerReveal(VisualElement winnerRow, CompetitiveStandings.Standing winner)
        {
            var band = new VisualElement { pickingMode = PickingMode.Ignore };
            band.style.position = Position.Absolute;
            band.style.left = 0;
            band.style.right = 0;
            band.style.bottom = Length.Percent(16);
            band.style.height = 190;
            band.style.alignItems = Align.Center;
            band.style.justifyContent = Justify.Center;
            band.style.backgroundColor = new Color(0f, 0f, 0f, 0.72f);
            band.style.borderTopWidth = band.style.borderBottomWidth = 3;
            band.style.borderTopColor = band.style.borderBottomColor = Gold;
            band.style.opacity = 0f;
            m_WinnerBand = band;

            Label caption = PlainLabel(Loc.T("THE WINNER IS..."), 30, Color.white);
            band.Add(caption);
            Label name = PlainLabel(winner.Name, 72, Gold);
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.textShadow = new TextShadow { offset = new Vector2(4f, 4f), blurRadius = 6f, color = new Color(0f, 0f, 0f, 0.85f) };
            name.style.opacity = 0f;
            band.Add(name);
            StarLabel score = PlainStar(StarLabel.Amount(winner.Total), 32, Color.white);
            score.style.opacity = 0f;
            band.Add(score);

            float sayName = Mathf.Max(1.1f, AnnouncerLines.LengthOf("game_winner_is"));
            Add(1.0f, 0.5f,
                begin: () =>
                {
                    m_Root.Insert(m_Root.IndexOf(m_ConfettiLayer), band);
                    AnnouncerLines.Play(this, 0.15f, new[] { "game_winner_is", CompetitiveStandings.PlayerVoiceId(winner.PlayerNumber) });
                },
                tick: k =>
                {
                    band.style.opacity = k;
                    band.style.scale = new Scale(new Vector3(1f, Mathf.Lerp(0.2f, 1f, EaseOut(k)), 1f));
                });
            Add(sayName - 0.35f, 0.55f,
                begin: () =>
                {
                    Rect r = m_Root.worldBound;
                    m_Confetti.Burst(new Vector2(r.xMin + 40f, r.yMax), 220, 1000f, -60f);
                    m_Confetti.Burst(new Vector2(r.xMax - 40f, r.yMax), 220, 1000f, -120f);
                    m_Confetti.Burst(Center(band), 180, 700f);
                    m_ShowersLeft = 12;
                    m_NextShower = Time.unscaledTime + 0.3f;
                    MenuUI.PlaySound(applause);
                    if (winnerRow != null) winnerRow.style.backgroundColor = new Color(1f, 0.8f, 0.25f, 0.3f);
                },
                tick: k =>
                {
                    name.style.opacity = Mathf.Clamp01(k * 3f);
                    float s = k < 0.6f ? Mathf.Lerp(3.2f, 0.9f, EaseOut(k / 0.6f)) : Mathf.Lerp(0.9f, 1f, (k - 0.6f) / 0.4f);
                    name.style.scale = new Scale(Vector3.one * s);
                });
            Add(0.2f, 0.4f, tick: k => Pop(score, k));
        }

        private static bool IsLocalPlayer(int playerId)
        {
            if (!FusionSessionService.HasInstance) return false;
            Fusion.NetworkRunner runner = FusionSessionService.Instance.GameRunner;
            return runner != null && runner.IsRunning && runner.LocalPlayer.PlayerId == playerId;
        }

        /// <summary>"1st", "2nd", "3rd", "4th"... (translated by pattern; the numbers stay digits).</summary>
        private static string Ordinal(int place)
        {
            int tens = place % 100;
            string key = tens >= 11 && tens <= 13 ? "{0}th" : (place % 10) switch { 1 => "{0}st", 2 => "{0}nd", 3 => "{0}rd", _ => "{0}th" };
            return Loc.F(key, place);
        }

        // =====================================================================================
        // Page 2 - market results
        // =====================================================================================

        private const float MarketRowHeight = 66f;
        private static readonly float[] MarketColumns = { 52f, 14f, 14f, 20f };

        private void BuildMarketPage()
        {
            m_Title.text = Loc.T("PREDICTIONS MARKET RESULTS");
            SetHeader(("Option", MarketColumns[0]), ("Count", MarketColumns[1]), ("Outcome", MarketColumns[2]), ("Payout", MarketColumns[3]));
            SetButton("Final Results", () => m_PendingPage = 3);
            StartSkippable();

            if (m_Market.Count == 0)
            {
                Label none = MakeCell(Loc.T("No one bought a prediction this game."), 100f, 22, DimColor, TextAnchor.MiddleCenter);
                none.style.marginTop = 30;
                Add(0.3f, PopSeconds, begin: () => m_Rows.Add(none), tick: k => Pop(none, k));
                return;
            }

            int capacity = Capacity(MarketRowHeight);
            int filled = 0;
            for (int i = 0; i < m_Market.Count; i++)
            {
                PredictionMarket.Settled settled = m_Market[i];
                VisualElement row = null;
                Label option = null;
                float delay = i == 0 ? 0.4f : Gap;
                if (filled >= capacity) { AddClear(delay); delay = 0.1f; filled = 0; }
                filled++;

                Add(delay, SlideSeconds,
                    begin: () =>
                    {
                        row = MakeRow(MarketRowHeight);
                        option = MakeCell(PredictionMarket.TextOf(settled.Offer, highlight: true), MarketColumns[0], 17, Color.white, TextAnchor.MiddleLeft);
                        option.enableRichText = true;
                        option.style.whiteSpace = WhiteSpace.Normal;
                        option.style.paddingRight = 10;
                        row.Add(option);

                        row.Add(MakeCell(PredictionMarket.CountText(settled.Offer), MarketColumns[1], 22, Color.white, TextAnchor.MiddleCenter));

                        var outcomeCell = new VisualElement();
                        outcomeCell.style.width = Length.Percent(MarketColumns[2]);
                        outcomeCell.style.flexShrink = 0;
                        outcomeCell.style.alignItems = Align.Center;
                        var outcome = new Label(Loc.T(settled.Reached ? "YES" : "NO"));
                        outcome.style.fontSize = 22;
                        outcome.style.color = Color.white;
                        outcome.style.unityTextAlign = TextAnchor.MiddleCenter;
                        outcome.style.minWidth = 70;
                        outcome.style.paddingLeft = outcome.style.paddingRight = 10;
                        outcome.style.backgroundColor = settled.Reached ? YesColor : NoColor;
                        outcome.style.borderTopLeftRadius = outcome.style.borderTopRightRadius = 6;
                        outcome.style.borderBottomLeftRadius = outcome.style.borderBottomRightRadius = 6;
                        outcomeCell.Add(outcome);
                        row.Add(outcomeCell);

                        row.Add(MakeStarCell((settled.Payout > 0 ? "+" : "") + StarLabel.Amount(settled.Payout), MarketColumns[3], 24,
                                             settled.Payout > 0 ? Gold : DimColor));
                        for (int c = 1; c < row.childCount; c++) Hide(row[c]);
                        AddRow(row);
                    },
                    tick: k => option.style.translate = new Translate(Length.Percent(-160f * (1f - EaseOut(k))), 0f));

                Add(Gap, PopSeconds, tick: k => Pop(row[1], k));
                Add(Gap, PopSeconds, tick: k => Pop(row[2], k));
                Add(Gap, PopSeconds,
                    begin: () => { if (settled.Payout > 0) m_Confetti.Burst(Center(row[3]), 40, 380f); },
                    tick: k => Pop(row[3], k));
            }
        }

        // =====================================================================================
        // Page 3 - final results
        // =====================================================================================

        private void BuildFinalPage()
        {
            m_Title.text = Loc.T("FINAL RESULTS");
            m_Header.style.visibility = Visibility.Hidden; // kept for the layout
            m_Rows.style.visibility = Visibility.Hidden;
            m_Page3.style.display = DisplayStyle.Flex;
            m_Page3.Clear();
            m_Skippable = false;
            m_SkipHint.style.visibility = Visibility.Hidden;
            SetButton("See Full Results", OpenFullResults);

            var column = new VisualElement { pickingMode = PickingMode.Ignore };
            column.style.alignItems = Align.Center;
            column.style.flexGrow = 1;
            column.style.justifyContent = Justify.Center;
            m_Page3.Add(column);

            column.Add(PlainLabel(Loc.T("Final Target"), 28, Color.white));
            StarLabel target = PlainStar(StarLabel.Amount(m_FinalTarget), 46, Gold);
            column.Add(target);

            var gap = new VisualElement();
            gap.style.height = 50;
            column.Add(gap);

            column.Add(PlainLabel(Loc.T("Team Total"), 24, Color.white));
            var totalHolder = new VisualElement { pickingMode = PickingMode.Ignore };
            totalHolder.style.height = 90;
            totalHolder.style.justifyContent = Justify.Center;
            column.Add(totalHolder);
            StarLabel total = PlainStar(StarLabel.Amount(0), 64, Color.white);
            totalHolder.Add(total);

            Label result = PlainLabel("", 44, Color.white);
            result.style.marginTop = 16;
            result.style.visibility = Visibility.Hidden;
            column.Add(result);

            // What flies in: every round played, then the market (if anyone bought anything).
            var parts = new List<(string text, int amount)>();
            foreach (RoundLine line in m_Rounds)
            {
                if (line.Played) parts.Add((Loc.F("Round {0}", line.Number) + ": " + StarLabel.Amount(line.Score), line.Score));
            }
            if (m_Market.Count > 0) parts.Add((Loc.T("Predictions Market") + ": +" + StarLabel.Amount(m_MarketPayout), m_MarketPayout));

            int running = 0;
            float delay = 0.8f;
            foreach ((string text, int amount) part in parts)
            {
                int from = running;
                int to = running + part.amount;
                running = to;
                StarLabel chip = null;
                Vector2 start = Vector2.zero, end = Vector2.zero;

                Add(delay, FlySeconds,
                    begin: () =>
                    {
                        chip = PlainStar(part.text, 30, Color.white);
                        chip.style.position = Position.Absolute;
                        chip.style.backgroundColor = new Color(0.15f, 0.2f, 0.35f, 0.95f);
                        chip.style.paddingLeft = chip.style.paddingRight = 16;
                        chip.style.paddingTop = chip.style.paddingBottom = 6;
                        chip.style.borderTopLeftRadius = chip.style.borderTopRightRadius = 8;
                        chip.style.borderBottomLeftRadius = chip.style.borderBottomRightRadius = 8;
                        m_ConfettiLayer.Add(chip);
                        Rect totalRect = total.worldBound;
                        end = totalRect.center;
                        start = new Vector2(-200f, end.y);
                    },
                    tick: k =>
                    {
                        float w = float.IsNaN(chip.layout.width) ? 0f : chip.layout.width;
                        float h = float.IsNaN(chip.layout.height) ? 0f : chip.layout.height;
                        Vector2 p = Vector2.LerpUnclamped(start - new Vector2(w, 0f), end, EaseInOut(Mathf.Clamp01(k / 0.8f)));
                        chip.style.left = p.x - w * 0.5f;
                        chip.style.top = p.y - h * 0.5f;
                        float shrink = k < 0.8f ? 1f : 1f - (k - 0.8f) / 0.2f;
                        chip.style.scale = new Scale(Vector3.one * Mathf.Max(0.05f, shrink));
                        chip.style.opacity = shrink;
                    },
                    end: () => chip.RemoveFromHierarchy());

                Add(0f, AddSeconds,
                    begin: () => m_Confetti.Burst(total.worldBound.center, 18, 260f),
                    tick: k =>
                    {
                        int value = Mathf.RoundToInt(Mathf.Lerp(from, to, EaseOut(k)));
                        total.text = StarLabel.Amount(value);
                        float punch = 1f + 0.3f * Mathf.Sin(k * Mathf.PI);
                        total.style.scale = new Scale(Vector3.one * punch);
                        total.style.color = Color.Lerp(Gold, Color.white, k);
                    });
                delay = 0.45f;
            }

            bool reached = running >= m_FinalTarget;
            Add(0.8f, 0.6f,
                begin: () =>
                {
                    result.text = Loc.T(reached ? "FINAL TARGET REACHED!" : "FINAL TARGET MISSED");
                    result.style.color = reached ? PassedColor : MissedColor;
                    result.style.visibility = Visibility.Visible;
                    if (reached)
                    {
                        Rect r = m_Root.worldBound;
                        m_Confetti.Burst(new Vector2(r.xMin + 40f, r.yMax), 160, 900f, -60f);
                        m_Confetti.Burst(new Vector2(r.xMax - 40f, r.yMax), 160, 900f, -120f);
                        m_Confetti.Burst(result.worldBound.center, 120, 600f);
                        MenuUI.PlaySound(applause);
                    }
                },
                tick: k => Pop(result, k));
        }

        private void OpenFullResults()
        {
            if (m_FullResultsOpen) return;
            m_FullResultsOpen = true;
            m_Panel.style.display = DisplayStyle.None;
            if (m_WinnerBand != null) m_WinnerBand.style.display = DisplayStyle.None;
            m_ShowersLeft = 0;
            GameResults.OpenEmbedded(gameObject, m_MaxRounds);
        }

        // =====================================================================================
        // Pieces
        // =====================================================================================

        private void StartSkippable()
        {
            m_Header.style.visibility = Visibility.Visible;
            m_Rows.style.visibility = Visibility.Visible;
            m_Page3.style.display = DisplayStyle.None;
            m_Skippable = true;
            m_SkipHint.style.visibility = Visibility.Visible;
        }

        private int Capacity(float rowHeight)
        {
            float h = m_Rows.layout.height;
            return Mathf.Max(1, float.IsNaN(h) ? 8 : Mathf.FloorToInt(h / rowHeight));
        }

        private readonly List<VisualElement> m_OnScreen = new List<VisualElement>();

        private void AddRow(VisualElement row)
        {
            m_Rows.Add(row);
            m_OnScreen.Add(row);
        }

        /// <summary>The rows on screen slide off to the left (as the menus do) to make room; new ones start at the top.</summary>
        private void AddClear(float delay)
        {
            var leaving = new List<VisualElement>();
            Add(delay, ClearSeconds,
                begin: () => { leaving.AddRange(m_OnScreen); m_OnScreen.Clear(); },
                tick: k =>
                {
                    foreach (VisualElement row in leaving)
                    {
                        row.style.translate = new Translate(Length.Percent(-110f * EaseIn(k)), 0f);
                        row.style.opacity = 1f - k;
                    }
                },
                end: () => { foreach (VisualElement row in leaving) row.RemoveFromHierarchy(); leaving.Clear(); });
        }

        private static VisualElement MakeRow(float height)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.height = height;
            row.style.flexShrink = 0;
            row.style.borderBottomWidth = 1;
            row.style.borderBottomColor = new Color(1f, 1f, 1f, 0.15f);
            return row;
        }

        private static Label MakeCell(string text, float percent, int size, Color color, TextAnchor align)
        {
            var label = new Label(text);
            label.style.width = Length.Percent(percent);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = align;
            label.style.flexShrink = 0;
            return label;
        }

        private static StarLabel MakeStarCell(string text, float percent, int size, Color color)
        {
            var label = new StarLabel(text, Justify.Center);
            label.style.width = Length.Percent(percent);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.flexShrink = 0;
            return label;
        }

        private static Label PlainLabel(string text, int size, Color color)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            return label;
        }

        private static StarLabel PlainStar(string text, int size, Color color)
        {
            var label = new StarLabel(text, Justify.Center);
            label.style.fontSize = size;
            label.style.color = color;
            return label;
        }

        private static void Hide(VisualElement element) => element.style.opacity = 0f;

        private static void Pop(VisualElement element, float k)
        {
            element.style.opacity = Mathf.Clamp01(k * 2f);
            element.style.scale = new Scale(Vector3.one * Mathf.Lerp(1.7f, 1f, EaseOut(k)));
        }

        private static Vector2 Center(VisualElement element) => element.worldBound.center;

        private static float EaseOut(float k) => 1f - (1f - k) * (1f - k) * (1f - k);
        private static float EaseIn(float k) => k * k * k;
        private static float EaseInOut(float k) => k < 0.5f ? 4f * k * k * k : 1f - Mathf.Pow(-2f * k + 2f, 3f) * 0.5f;

        private static string MapName(string mapId)
        {
            if (string.IsNullOrEmpty(mapId)) return "";
            var sb = new System.Text.StringBuilder(mapId.Length + 4);
            for (int i = 0; i < mapId.Length; i++)
            {
                char c = mapId[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(mapId[i - 1])) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        private void HandleGameEnded(string message)
        {
            if (m_Exiting || GameResults.IsActive) return; // Leave Game on the tables goes to the menu itself
            m_Exiting = true;
            Debug.Log($"[FinalResults] {message} Returning to {exitSceneName}.");
            SceneManager.LoadScene(exitSceneName);
        }
    }

    /// <summary>
    /// Clapping on the Final Results platform (2026-12-11): after the Animator has posed the character (idle), each arm is
    /// re-aimed - upper arms down and forwards with the elbows a little out, forearms to a point in front of the chest -
    /// and the hands open and close on it. Works on any Humanoid rig (it aims bones at points, whatever their axes).
    /// </summary>
    [AddComponentMenu("")]
    public class ClapPose : MonoBehaviour
    {
        private Animator m_Animator;
        private Quaternion m_Facing;
        private float m_Phase, m_Rate, m_StartAt;
        private Transform m_LeftUpper, m_LeftLower, m_LeftHand, m_RightUpper, m_RightLower, m_RightHand;
        private float m_Blend;

        public void Setup(Animator animator, Quaternion facing, float phase, float claps, float startDelay)
        {
            m_Animator = animator;
            m_Facing = facing;
            m_Phase = phase;
            m_Rate = claps;
            m_StartAt = Time.time + startDelay;
            if (animator == null || !animator.isHuman) { enabled = false; return; }
            m_LeftUpper = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            m_LeftLower = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            m_LeftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            m_RightUpper = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            m_RightLower = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            m_RightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            if (m_LeftUpper == null || m_LeftLower == null || m_LeftHand == null ||
                m_RightUpper == null || m_RightLower == null || m_RightHand == null) enabled = false;
        }

        private void LateUpdate()
        {
            if (m_Animator == null || Time.time < m_StartAt) return;
            m_Blend = Mathf.MoveTowards(m_Blend, 1f, Time.deltaTime * 2.5f);

            Vector3 forward = m_Facing * Vector3.forward;
            Vector3 up = Vector3.up;
            Vector3 right = m_Facing * Vector3.right;

            float upperLength = Vector3.Distance(m_LeftUpper.position, m_LeftLower.position);
            float lowerLength = Vector3.Distance(m_LeftLower.position, m_LeftHand.position);
            float reach = upperLength + lowerLength;
            Vector3 shoulders = (m_LeftUpper.position + m_RightUpper.position) * 0.5f;
            Vector3 meet = shoulders + forward * reach * 0.62f - up * reach * 0.12f;

            // Open and close: quick together, slower apart.
            float wave = Mathf.Repeat(Time.time * m_Rate + m_Phase, 1f);
            float open = wave < 0.35f ? 1f - wave / 0.35f : (wave - 0.35f) / 0.65f;
            float halfGap = Mathf.Lerp(0.05f, 0.42f, Mathf.SmoothStep(0f, 1f, open)) * reach * 0.5f;

            Arm(m_LeftUpper, m_LeftLower, m_LeftHand, -right, forward, up, upperLength, meet - right * halfGap);
            Arm(m_RightUpper, m_RightLower, m_RightHand, right, forward, up, upperLength, meet + right * halfGap);
        }

        private void Arm(Transform upper, Transform lower, Transform hand, Vector3 outward, Vector3 forward, Vector3 up,
                         float upperLength, Vector3 handTarget)
        {
            Vector3 elbowDirection = (forward * 0.45f - up * 0.85f + outward * 0.3f).normalized;
            Aim(upper, lower.position, upper.position + elbowDirection * upperLength);
            Aim(lower, hand.position, handTarget);
        }

        private void Aim(Transform bone, Vector3 childPosition, Vector3 target)
        {
            Vector3 current = childPosition - bone.position;
            Vector3 wanted = target - bone.position;
            if (current.sqrMagnitude < 1e-6f || wanted.sqrMagnitude < 1e-6f) return;
            Quaternion turn = Quaternion.FromToRotation(current, wanted);
            bone.rotation = Quaternion.Slerp(Quaternion.identity, turn, m_Blend) * bone.rotation;
        }
    }
}
