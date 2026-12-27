using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Round Results screen of a Competitive game (2026-12-20), built by <see cref="RoundResultsController"/> instead of
    /// the team score and the Predictions Market. Everything comes from what every client recorded as the round ended
    /// (MatchProgress / MatchStats), so it's the same for everyone.
    ///
    ///   - "ROUND N RESULTS" pops in, then "ROUND WINNER IS..." while the announcer says round_winner_is, then the winner's
    ///     name slams in (with their score this round) as the announcer says their number (player01 - player16), over a
    ///     slowly turning burst of light. The winner's own screen gets a big burst of confetti and keeps raining it.
    ///   - Then everyone's line slides in from the left, best this round first: Player / This Round / Game Total (the game
    ///     total counts up), the local player's line highlighted, the round winner's in gold.
    ///   - "Next round is the final round!" when it is.
    /// The controller still owns the ready-up ("Press any key to go to the next round", "k / n ready") at the bottom.
    /// </summary>
    public sealed class CompetitiveRoundResults
    {
        private static readonly Color Gold = new Color(1f, 0.82f, 0.3f);
        private static readonly Color Green = new Color(0.55f, 0.95f, 0.45f);
        private static readonly Color Dim = new Color(0.75f, 0.75f, 0.78f);
        private static readonly Color LocalRow = new Color(0.35f, 0.6f, 1f, 0.22f);
        private static readonly Color WinnerRow = new Color(1f, 0.8f, 0.25f, 0.16f);

        private const float VoiceDelay = 0.35f;
        private const float RowHeight = 34f;

        private sealed class Anim
        {
            public float Start, Duration;
            public Action Begin;
            public Action<float> Tick;
            public bool Begun, Done;
        }

        private readonly MonoBehaviour m_Host;
        private readonly List<Anim> m_Anims = new List<Anim>();
        private readonly UIConfetti m_Confetti = new UIConfetti();
        private VisualElement m_Root, m_Layer;
        private RayBurst m_Rays;
        private float m_Time;
        private bool m_LocalWon;
        private float m_NextShower = -1f;
        private int m_ShowersLeft;

        public CompetitiveRoundResults(MonoBehaviour host) => m_Host = host;

        /// <summary>Everything has come in - nothing new left to see.</summary>
        public bool Finished => m_Anims.TrueForAll(a => a.Done);

        /// <summary>Builds the screen under <paramref name="root"/> and starts its animations.</summary>
        public void Build(VisualElement root, int roundNumber, int localPlayerId, bool nextIsFinal)
        {
            m_Root = root;

            // Who won (the best score this round; a tie goes to whoever got there first - the same rule as everywhere else).
            var lines = new List<RoundResultEntry>(MatchProgress.LastResults);
            lines.Sort(CompetitiveStandings.CompareRound);
            RoundResultEntry winner = lines.Count > 0 ? lines[0] : default;
            bool hasWinner = lines.Count > 0;
            m_LocalWon = hasWinner && winner.PlayerId == localPlayerId;

            var totals = new Dictionary<int, int>();
            foreach (CompetitiveStandings.Standing s in CompetitiveStandings.Totals(roundNumber)) totals[s.PlayerId] = s.Total;

            var column = new VisualElement { pickingMode = PickingMode.Ignore };
            column.style.position = Position.Absolute;
            column.style.left = 0;
            column.style.right = 0;
            column.style.top = Length.Percent(4);
            column.style.bottom = 120;
            column.style.alignItems = Align.Center;
            root.Add(column);

            Label title = MakeLabel(Loc.F("ROUND {0} RESULTS", Mathf.Max(1, roundNumber)), 40, Gold);
            column.Add(title);
            Hide(title);

            // The winner: a turning burst of light behind the name.
            var stage = new VisualElement { pickingMode = PickingMode.Ignore };
            stage.style.height = 170;
            stage.style.width = Length.Percent(100);
            stage.style.alignItems = Align.Center;
            stage.style.justifyContent = Justify.Center;
            stage.style.marginTop = 6;
            column.Add(stage);

            m_Rays = new RayBurst { pickingMode = PickingMode.Ignore };
            m_Rays.style.position = Position.Absolute;
            m_Rays.style.width = 560;
            m_Rays.style.height = 560;
            m_Rays.style.left = Length.Percent(50);
            m_Rays.style.top = Length.Percent(50);
            m_Rays.style.translate = new Translate(-280, -280);
            m_Rays.style.opacity = 0f;
            stage.Add(m_Rays);

            Label caption = MakeLabel(Loc.T("ROUND WINNER IS..."), 24, Color.white);
            stage.Add(caption);
            Hide(caption);

            Label name = MakeLabel(hasWinner ? winner.Name : "-", 58, m_LocalWon ? Green : Gold);
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.textShadow = new TextShadow { offset = new Vector2(3f, 3f), blurRadius = 4f, color = new Color(0f, 0f, 0f, 0.8f) };
            stage.Add(name);
            Hide(name);

            StarLabel winnerScore = MakeStar(hasWinner ? StarLabel.Amount(winner.Score) : "", 26, Color.white);
            stage.Add(winnerScore);
            Hide(winnerScore);

            // The table.
            var table = new VisualElement { pickingMode = PickingMode.Ignore };
            table.style.width = 640;
            table.style.maxWidth = Length.Percent(92);
            table.style.marginTop = 14;
            table.style.flexShrink = 1;
            table.style.overflow = Overflow.Hidden;
            column.Add(table);

            VisualElement header = MakeRow(false, false);
            header.style.borderBottomWidth = 2;
            header.style.borderBottomColor = new Color(1f, 1f, 1f, 0.5f);
            header.Add(Cell(Loc.T("Player"), 50f, 18, Color.white, TextAnchor.MiddleLeft));
            header.Add(Cell(Loc.T("This Round"), 25f, 18, Color.white, TextAnchor.MiddleCenter));
            header.Add(Cell(Loc.T("Game Total"), 25f, 18, Color.white, TextAnchor.MiddleCenter));
            table.Add(header);
            Hide(header);

            Label finalRound = null;
            if (nextIsFinal)
            {
                finalRound = MakeLabel(Loc.T("Next round is the final round!"), 22, Gold);
                finalRound.style.marginTop = 12;
                column.Add(finalRound);
                Hide(finalRound);
            }

            m_Layer = new VisualElement { pickingMode = PickingMode.Ignore };
            m_Layer.style.position = Position.Absolute;
            m_Layer.style.left = m_Layer.style.right = m_Layer.style.top = m_Layer.style.bottom = 0;
            root.Add(m_Layer);
            m_Confetti.Layer = m_Layer;

            // ----- the timeline -----
            float t = 0.15f;
            Add(t, 0.45f, tick: k => Pop(title, k));

            float sayWinner = VoiceDelay + Mathf.Max(0.9f, AnnouncerLines.LengthOf("round_winner_is"));
            Add(VoiceDelay, 0.4f, tick: k => Pop(caption, k, 1.4f));
            if (hasWinner)
            {
                AnnouncerLines.Play(m_Host, VoiceDelay, new[] { "round_winner_is", CompetitiveStandings.PlayerVoiceId(winner.PlayerNumber) });
            }

            Add(sayWinner, 0.5f,
                begin: () =>
                {
                    caption.style.opacity = 0.75f;
                    if (m_LocalWon)
                    {
                        Rect r = m_Root.worldBound;
                        m_Confetti.Burst(name.worldBound.center, 140, 760f);
                        m_Confetti.Burst(new Vector2(r.xMin + 30f, r.yMax), 110, 950f, -60f);
                        m_Confetti.Burst(new Vector2(r.xMax - 30f, r.yMax), 110, 950f, -120f);
                        m_NextShower = m_Time + 0.6f;
                        m_ShowersLeft = 5;
                    }
                },
                tick: k =>
                {
                    Pop(name, k, 2.6f);
                    m_Rays.style.opacity = 0.85f * k;
                });
            Add(sayWinner + 0.35f, 0.35f, tick: k => Pop(winnerScore, k));

            float rows = sayWinner + 1.0f;
            Add(rows, 0.3f, tick: k => header.style.opacity = k);
            for (int i = 0; i < lines.Count; i++)
            {
                RoundResultEntry entry = lines[i];
                int total = totals.TryGetValue(entry.PlayerId, out int sum) ? sum : entry.Score;
                bool isWinner = i == 0;
                VisualElement row = MakeRow(entry.PlayerId == localPlayerId, isWinner);
                Label who = Cell((isWinner ? "1. " : (i + 1) + ". ") + entry.Name, 50f, 20, isWinner ? Gold : Color.white, TextAnchor.MiddleLeft);
                StarLabel round = StarCell(StarLabel.Amount(entry.Score), 25f, 20, isWinner ? Gold : Color.white);
                StarLabel game = StarCell(StarLabel.Amount(0), 25f, 20, Green);
                row.Add(who);
                row.Add(round);
                row.Add(game);
                table.Add(row);
                Hide(row);

                float at = rows + 0.25f + i * 0.14f;
                Add(at, 0.4f, tick: k =>
                {
                    row.style.opacity = Mathf.Clamp01(k * 1.6f);
                    row.style.translate = new Translate(Length.Percent(-60f * (1f - EaseOut(k))), 0f);
                });
                Add(at + 0.3f, 0.7f, tick: k =>
                {
                    game.text = StarLabel.Amount(Mathf.RoundToInt(Mathf.Lerp(0f, total, EaseOut(k))));
                    game.style.scale = new Scale(Vector3.one * (1f + 0.18f * Mathf.Sin(k * Mathf.PI)));
                });
            }

            if (finalRound != null)
            {
                Add(rows + 0.6f + lines.Count * 0.14f, 0.45f, tick: k => Pop(finalRound, k));
            }
        }

        /// <summary>Every frame (unscaled time).</summary>
        public void Update(float dt)
        {
            m_Time += dt;
            m_Confetti.Update(dt);
            if (m_Rays != null) m_Rays.style.rotate = new Rotate(m_Time * 14f);

            if (m_ShowersLeft > 0 && m_Time >= m_NextShower && m_Root != null)
            {
                m_ShowersLeft--;
                m_NextShower = m_Time + 0.9f;
                m_Confetti.Shower(m_Root.worldBound, 45);
            }

            foreach (Anim anim in m_Anims)
            {
                if (anim.Done || m_Time < anim.Start) continue;
                if (!anim.Begun)
                {
                    anim.Begun = true;
                    anim.Begin?.Invoke();
                }
                float k = anim.Duration <= 0f ? 1f : Mathf.Clamp01((m_Time - anim.Start) / anim.Duration);
                anim.Tick?.Invoke(k);
                if (k >= 1f) anim.Done = true;
            }
        }

        private void Add(float start, float duration, Action begin = null, Action<float> tick = null) =>
            m_Anims.Add(new Anim { Start = start, Duration = duration, Begin = begin, Tick = tick });

        // ----- pieces -----

        private static Label MakeLabel(string text, int size, Color color)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            return label;
        }

        private static StarLabel MakeStar(string text, int size, Color color)
        {
            var label = new StarLabel(text, Justify.Center) { pickingMode = PickingMode.Ignore };
            label.style.fontSize = size;
            label.style.color = color;
            return label;
        }

        private static VisualElement MakeRow(bool local, bool winner)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.height = RowHeight;
            row.style.flexShrink = 0;
            row.style.paddingLeft = row.style.paddingRight = 10;
            row.style.borderBottomWidth = 1;
            row.style.borderBottomColor = new Color(1f, 1f, 1f, 0.12f);
            if (local) row.style.backgroundColor = LocalRow;
            else if (winner) row.style.backgroundColor = WinnerRow;
            return row;
        }

        private static Label Cell(string text, float percent, int size, Color color, TextAnchor align)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.width = Length.Percent(percent);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.unityTextAlign = align;
            label.style.flexShrink = 0;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            return label;
        }

        private static StarLabel StarCell(string text, float percent, int size, Color color)
        {
            var label = new StarLabel(text, Justify.Center) { pickingMode = PickingMode.Ignore };
            label.style.width = Length.Percent(percent);
            label.style.fontSize = size;
            label.style.color = color;
            label.style.flexShrink = 0;
            label.style.flexWrap = Wrap.NoWrap;
            return label;
        }

        private static void Hide(VisualElement element) => element.style.opacity = 0f;

        /// <summary>Fades in while shrinking from <paramref name="from"/> times its size to its own, with a little overshoot.</summary>
        private static void Pop(VisualElement element, float k, float from = 1.7f)
        {
            element.style.opacity = Mathf.Clamp01(k * 2.5f);
            float s = k < 0.7f ? Mathf.Lerp(from, 0.92f, EaseOut(k / 0.7f)) : Mathf.Lerp(0.92f, 1f, (k - 0.7f) / 0.3f);
            element.style.scale = new Scale(Vector3.one * s);
        }

        private static float EaseOut(float k) => 1f - (1f - k) * (1f - k) * (1f - k);

        /// <summary>A sunburst of soft gold rays (drawn with Painter2D), turned by its rotate style.</summary>
        private sealed class RayBurst : VisualElement
        {
            private const int Rays = 14;

            public RayBurst()
            {
                generateVisualContent += Draw;
            }

            private void Draw(MeshGenerationContext context)
            {
                Rect r = contentRect;
                if (r.width <= 0f || r.height <= 0f) return;
                Vector2 c = r.center;
                float radius = Mathf.Min(r.width, r.height) * 0.5f;
                Painter2D p = context.painter2D;
                for (int i = 0; i < Rays; i++)
                {
                    float a = i * Mathf.PI * 2f / Rays;
                    float half = Mathf.PI / Rays * 0.45f;
                    p.fillColor = i % 2 == 0 ? new Color(1f, 0.82f, 0.3f, 0.22f) : new Color(1f, 0.95f, 0.7f, 0.12f);
                    p.BeginPath();
                    p.MoveTo(c);
                    p.LineTo(c + new Vector2(Mathf.Cos(a - half), Mathf.Sin(a - half)) * radius);
                    p.LineTo(c + new Vector2(Mathf.Cos(a + half), Mathf.Sin(a + half)) * radius);
                    p.ClosePath();
                    p.Fill();
                }
            }
        }
    }
}
