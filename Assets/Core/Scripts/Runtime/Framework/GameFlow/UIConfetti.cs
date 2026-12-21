using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Little coloured rectangles thrown up from a point that tumble and fall (UI, panel pixels) - the Final Results
    /// confetti (2026-12-11), shared with the Competitive Round Results screen since 2026-12-20. Set <see cref="Layer"/> (a
    /// full-screen element that ignores the pointer) and call <see cref="Update"/> every frame.
    /// </summary>
    public sealed class UIConfetti
    {
        private static readonly Color[] Colors =
        {
            new Color(1f, 0.82f, 0.3f), new Color(0.35f, 0.8f, 1f), new Color(1f, 0.4f, 0.55f),
            new Color(0.5f, 1f, 0.45f), new Color(0.8f, 0.5f, 1f), Color.white,
        };

        private struct Piece
        {
            public VisualElement Element;
            public Vector2 Position, Velocity;
            public float Angle, Spin, Life, Flutter;
        }

        public VisualElement Layer;
        private readonly List<Piece> m_Pieces = new List<Piece>();
        private readonly System.Random m_Random = new System.Random();

        /// <summary><paramref name="aimDegrees"/>: -90 = straight up (panel y goes down); the spread is ±40°.</summary>
        public void Burst(Vector2 from, int count, float speed, float aimDegrees = -90f)
        {
            if (Layer == null || float.IsNaN(from.x) || float.IsNaN(from.y)) return;
            for (int i = 0; i < count; i++)
            {
                float angle = (aimDegrees + Range(-40f, 40f)) * Mathf.Deg2Rad;
                float v = speed * Range(0.45f, 1f);
                var element = new VisualElement { pickingMode = PickingMode.Ignore };
                element.style.position = Position.Absolute;
                element.style.width = Range(6f, 10f);
                element.style.height = Range(10f, 16f);
                element.style.backgroundColor = Colors[m_Random.Next(Colors.Length)];
                Layer.Add(element);
                m_Pieces.Add(new Piece
                {
                    Element = element,
                    Position = from,
                    Velocity = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * v,
                    Angle = Range(0f, 360f),
                    Spin = Range(-540f, 540f),
                    Life = Range(2.2f, 3.4f),
                    Flutter = Range(0f, 6.28f),
                });
            }
        }

        /// <summary>Confetti raining down from just above the top of <paramref name="area"/> (a celebration across the whole screen, 2026-12-20).</summary>
        public void Shower(Rect area, int count)
        {
            if (Layer == null || float.IsNaN(area.width) || area.width <= 0f) return;
            for (int i = 0; i < count; i++)
            {
                var element = new VisualElement { pickingMode = PickingMode.Ignore };
                element.style.position = Position.Absolute;
                element.style.width = Range(6f, 10f);
                element.style.height = Range(10f, 16f);
                element.style.backgroundColor = Colors[m_Random.Next(Colors.Length)];
                Layer.Add(element);
                m_Pieces.Add(new Piece
                {
                    Element = element,
                    Position = new Vector2(Range(area.xMin, area.xMax), area.yMin - Range(10f, 160f)),
                    Velocity = new Vector2(Range(-60f, 60f), Range(-40f, 120f)),
                    Angle = Range(0f, 360f),
                    Spin = Range(-540f, 540f),
                    Life = Range(3.2f, 4.6f),
                    Flutter = Range(0f, 6.28f),
                });
            }
        }

        public void Update(float dt)
        {
            for (int i = m_Pieces.Count - 1; i >= 0; i--)
            {
                Piece p = m_Pieces[i];
                p.Life -= dt;
                if (p.Life <= 0f)
                {
                    p.Element.RemoveFromHierarchy();
                    m_Pieces.RemoveAt(i);
                    continue;
                }
                p.Velocity.y += 900f * dt;                       // gravity
                p.Velocity *= Mathf.Pow(0.35f, dt);              // air
                p.Flutter += dt * 7f;
                p.Position += (p.Velocity + new Vector2(Mathf.Sin(p.Flutter) * 40f, 0f)) * dt;
                p.Angle += p.Spin * dt;
                p.Element.style.left = p.Position.x;
                p.Element.style.top = p.Position.y;
                p.Element.style.rotate = new Rotate(p.Angle);
                p.Element.style.opacity = Mathf.Clamp01(p.Life / 0.6f);
                m_Pieces[i] = p;
            }
        }

        private float Range(float min, float max) => min + (float)m_Random.NextDouble() * (max - min);
    }
}
