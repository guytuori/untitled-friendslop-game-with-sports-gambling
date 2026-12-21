using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    public partial class ChallengeCourse
    {
        /// <summary>
        /// The reward written large on a challenge's start flag (2026-12-07), so players can see from a distance where a
        /// challenge is and why to do it:
        ///     (star) +150         (points: 150 for a 16, 400 for a 32 - <see cref="Points"/>)
        ///     (stopwatch) +10     (the time bonus: 10 s for a 16, 20 s for a 32 - <see cref="TimeBonusSeconds"/>)
        /// In Competitive games (2026-12-20) the second line is the first-completion points instead:
        ///     (gold "1st" medal) +10  (for the first to complete it: 10 for a 16, 20 for a 32 - <see cref="FirstBonusPoints"/>)
        /// The second line goes once anyone has earned it (<see cref="MarkTimeBonusClaimed"/>),
        /// leaving just the stars. The label is part of the start flag, so it goes with it: a player who has completed
        /// the challenge (or is in it) doesn't see it.
        ///
        /// Practice: no stopwatch line (no round clock), and no label at all where challenges score nothing
        /// (Practice Challenges; Practice Map with Populate Challenges still shows the stars).
        ///
        /// Built at runtime under the flag, in the opening under its banner: centred across it, in the flag's middle
        /// plane, facing out of the challenge (towards players walking up to it). The star is the pickup picture
        /// (<see cref="StarLabel.StarTexture"/>), the stopwatch Resources/Icons/Stopwatch.png; the numbers are the game
        /// font (TextMeshPro), white with a black outline, drawn fully opaque (the flag itself stays see-through).
        /// </summary>
        private sealed class RewardLabel
        {
            public const string StopwatchTexturePath = "Icons/Stopwatch";
            public const string FirstPlaceTexturePath = "Icons/FirstPlace";

            /// <summary>Height of one line (icon and number), metres, by challenge size.</summary>
            private const float LineHeight16 = 4.5f; // 3.5 -> 4.5 (2026-12-07, the user's mockup: the label fills most of the opening)
            private const float LineHeight32 = 4.8f; // limited by the opening's height (14 m), not the width
            /// <summary>Space between the two lines, as a fraction of a line.</summary>
            private const float LineGap = 0.25f;
            /// <summary>How high the label's middle sits, as a fraction of the opening under the banner.</summary>
            private const float CentreHeight = 0.58f;
            /// <summary>The banner across the top of the flag is one cell deep.</summary>
            private const float BannerHeight = 2f;

            private static readonly Color TextColor = Color.white;
            private static readonly Color32 OutlineColor = new Color32(0, 0, 0, 255);

            /// <summary>Outline thickness (TextMeshPro's 0-1 scale) - readable against a white wall behind the flag.</summary>
            private const float OutlineWidth = 0.3f;

            private static Texture2D s_Stopwatch;
            private static bool s_TriedStopwatch;
            private static Texture2D s_FirstPlace;
            private static bool s_TriedFirstPlace;
            private static readonly Dictionary<Texture2D, Sprite> s_Sprites = new Dictionary<Texture2D, Sprite>();

            private readonly ChallengeCourse m_Course;
            private readonly Transform m_Root;
            private readonly float m_LineHeight;
            private Line m_StarLine;
            private Line m_TimeLine;

            /// <summary>One line of the label, laid out from its left edge, and how wide it is.</summary>
            private sealed class Line
            {
                public GameObject Object;
                public float Width;
            }

            private RewardLabel(ChallengeCourse course, Transform root, float lineHeight)
            {
                m_Course = course;
                m_Root = root;
                m_LineHeight = lineHeight;
            }

            /// <summary>Makes the label on <paramref name="course"/>'s start flag (null if there's nothing to show).</summary>
            public static RewardLabel Build(ChallengeCourse course)
            {
                if (course == null || course.m_StartGate == null || course.m_StartGate.Flag == null) return null;
                bool firstBonus = FirstBonusesApply;
                if (!PointsApply && !TimeBonusesApply && !firstBonus) return null; // Practice Challenges: nothing to earn

                Bounds flag = course.m_StartFlagBounds;
                float openingTop = flag.max.y - BannerHeight;
                Vector3 centre = new Vector3(flag.center.x, flag.min.y + (openingTop - flag.min.y) * CentreHeight, flag.center.z);
                Vector3 inward = -course.m_StartFlagOutward; // the label's front faces -Z: towards players outside

                var root = new GameObject("Reward Label");
                root.transform.SetParent(course.transform, false);
                root.transform.localPosition = centre;
                root.transform.localRotation = Quaternion.LookRotation(inward, Vector3.up);
                root.transform.SetParent(course.m_StartGate.Flag, true); // shown and hidden with the flag

                var label = new RewardLabel(course, root.transform, course.Size >= 32 ? LineHeight32 : LineHeight16);
                if (PointsApply) label.m_StarLine = label.MakeLine("Stars", StarLabel.StarTexture, "+" + course.Points);
                if (firstBonus) label.m_TimeLine = label.MakeLine("First Bonus", FirstPlaceTexture, "+" + course.FirstBonusPoints);
                else if (TimeBonusesApply) label.m_TimeLine = label.MakeLine("Time Bonus", StopwatchTexture, "+" + course.TimeBonusSeconds);
                label.Refresh();
                return label;
            }

            /// <summary>Shows the time line only while the bonus is still to be had, and centres what's showing.</summary>
            public void Refresh()
            {
                if (m_Root == null) return;
                if (m_TimeLine != null) m_TimeLine.Object.SetActive(!m_Course.TimeBonusClaimed);

                // The lines that show, one above the other, left-aligned (icons in a column), the block centred.
                var lines = new List<Line>();
                if (m_StarLine != null && m_StarLine.Object.activeSelf) lines.Add(m_StarLine);
                if (m_TimeLine != null && m_TimeLine.Object.activeSelf) lines.Add(m_TimeLine);
                float widest = 0f;
                foreach (Line line in lines) widest = Mathf.Max(widest, line.Width);
                float step = m_LineHeight * (1f + LineGap);
                float top = (lines.Count - 1) * step * 0.5f;
                for (int i = 0; i < lines.Count; i++) lines[i].Object.transform.localPosition = new Vector3(-widest * 0.5f, top - i * step, 0f);
            }

            /// <summary>One line: the icon, then the number (positioned by <see cref="Refresh"/>).</summary>
            private Line MakeLine(string name, Texture2D icon, string text)
            {
                var line = new GameObject(name);
                line.transform.SetParent(m_Root, false);

                float h = m_LineHeight;
                float iconSize = icon != null ? h * 0.95f : 0f;
                float gap = icon != null ? h * 0.2f : 0f;

                var textObject = new GameObject("Number");
                textObject.transform.SetParent(line.transform, false);
                var tmp = textObject.AddComponent<TextMeshPro>();
                GameFont.Apply(tmp);
                tmp.textWrappingMode = TextWrappingModes.NoWrap;
                tmp.alignment = TextAlignmentOptions.MidlineLeft;
                tmp.color = TextColor;
                tmp.text = text;
                // Size it so one line of text is the line's height (measured: TextMeshPro's units depend on the font).
                tmp.fontSize = 10f;
                Vector2 measured = tmp.GetPreferredValues(text);
                if (measured.y > 0.001f) tmp.fontSize = 10f * h / measured.y;
                Vector2 size = tmp.GetPreferredValues(text);
                tmp.rectTransform.pivot = new Vector2(0f, 0.5f);
                tmp.rectTransform.sizeDelta = new Vector2(size.x + h * 0.2f, h);
                // A black outline (2026-12-07: white numbers vanished against a white wall behind the flag). The game font's
                // TextMeshPro asset is made at runtime with the MOBILE SDF shader, which only draws an outline with its
                // OUTLINE_ON keyword - setting the width alone did nothing. That keyword's shader variant can be left out
                // of a build when no saved material uses it, so this text's own material moves to TextMeshPro's full
                // Distance Field shader (always draws the outline; TMP's default font material keeps it in builds) when
                // it's there, and gets the keyword as well.
                tmp.outlineWidth = OutlineWidth;
                tmp.outlineColor = OutlineColor;
                Material material = tmp.fontMaterial; // this text's own copy
                if (material != null)
                {
                    Shader full = Shader.Find("TextMeshPro/Distance Field");
                    if (full != null && material.shader != full) material.shader = full;
                    material.EnableKeyword("OUTLINE_ON");
                    material.SetFloat(ShaderUtilities.ID_OutlineWidth, OutlineWidth);
                    material.SetColor(ShaderUtilities.ID_OutlineColor, OutlineColor);
                    ShaderUtilities.UpdateShaderRatios(material);
                    tmp.fontMaterial = material;
                }
                NoShadows(textObject.GetComponent<Renderer>());

                textObject.transform.localPosition = new Vector3(iconSize + gap, 0f, 0f);

                if (icon != null)
                {
                    var iconObject = new GameObject("Icon");
                    iconObject.transform.SetParent(line.transform, false);
                    var sprite = iconObject.AddComponent<SpriteRenderer>();
                    sprite.sprite = SpriteOf(icon);
                    Vector3 spriteSize = sprite.sprite.bounds.size;
                    iconObject.transform.localScale = Vector3.one * (iconSize / Mathf.Max(0.001f, Mathf.Max(spriteSize.x, spriteSize.y)));
                    iconObject.transform.localPosition = new Vector3(iconSize * 0.5f, 0f, 0f);
                    NoShadows(sprite);
                }
                return new Line { Object = line, Width = iconSize + gap + size.x };
            }

            private static void NoShadows(Renderer renderer)
            {
                if (renderer == null) return;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            private static Sprite SpriteOf(Texture2D texture)
            {
                if (s_Sprites.TryGetValue(texture, out Sprite sprite) && sprite != null) return sprite;
                sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = texture.name;
                s_Sprites[texture] = sprite;
                return sprite;
            }

            /// <summary>Resources/Icons/FirstPlace.png - the gold "1st" medal (null, with one warning, if it's missing - the line then has no icon).</summary>
            private static Texture2D FirstPlaceTexture
            {
                get
                {
                    if (s_FirstPlace == null && !s_TriedFirstPlace)
                    {
                        s_TriedFirstPlace = true;
                        s_FirstPlace = Resources.Load<Texture2D>(FirstPlaceTexturePath);
                        if (s_FirstPlace == null) Debug.LogWarning($"[ChallengeCourse] Couldn't find Resources/{FirstPlaceTexturePath}.png - the first-completion line has no medal.");
                    }
                    return s_FirstPlace;
                }
            }

            /// <summary>Resources/Icons/Stopwatch.png (null, with one warning, if it's missing - the line then has no icon).</summary>
            private static Texture2D StopwatchTexture
            {
                get
                {
                    if (s_Stopwatch == null && !s_TriedStopwatch)
                    {
                        s_TriedStopwatch = true;
                        s_Stopwatch = Resources.Load<Texture2D>(StopwatchTexturePath);
                        if (s_Stopwatch == null) Debug.LogWarning($"[ChallengeCourse] Couldn't find Resources/{StopwatchTexturePath}.png - the time bonus line has no stopwatch.");
                    }
                    return s_Stopwatch;
                }
            }
        }
    }
}
