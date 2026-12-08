using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The dashed line showing where a jump off a pole would send you right now (Pole Swing 2, 2026-12-07 - it replaced
    /// the red arrow over the head, which players found didn't say much about where they'd go). It comes out of the
    /// player along the launch and curves down with gravity for the next moment of the jump, and its dashes flow
    /// outwards from the player. It stops where the path would hit something.
    ///
    /// <see cref="PoleSwing2Ability"/> works out the path (a handful of points along the jump - see there) and hands it
    /// to <see cref="Show"/> each frame; this smooths a curve through them and draws the dashes. Local player only.
    /// No assets: one mesh of camera-facing quads, rebuilt each frame, drawn with Sprites/Default (always in a build)
    /// through its vertex colours - each dash a dark border with a bright core, so it reads over sky and white walls.
    /// It's a scene object of its own, not a child of the player (like the arrow was), so code that goes through a
    /// player's renderers never picks it up; the ability destroys it with the player.
    /// </summary>
    public class PoleJumpTrajectory : MonoBehaviour
    {
        /// <summary>Length of a dash, and of the gap after it (meters).</summary>
        private const float DashLength = 0.32f;
        private const float GapLength = 0.2f;
        /// <summary>How fast the dashes flow out along the line (m/s).</summary>
        private const float FlowSpeed = 2.2f;
        /// <summary>Widths of a dash's bright core and its dark border (meters).</summary>
        private const float CoreWidth = 0.07f;
        private const float BorderWidth = 0.13f;
        /// <summary>Smoothing: points added between each two path points.</summary>
        private const int Subdivisions = 8;
        /// <summary>How much the line fades by its far end (0 = not at all).</summary>
        private const float EndFade = 0.55f;

        private static readonly Color CoreColor = new Color(1f, 1f, 1f, 1f);
        private static readonly Color BorderColor = new Color(0.05f, 0.12f, 0.35f, 0.9f);

        private static Material s_Material;
        private static bool s_Warned;

        private MeshRenderer m_Renderer;
        private Mesh m_Mesh;
        private readonly List<Vector3> m_Curve = new List<Vector3>();
        private readonly List<float> m_Distance = new List<float>();
        private readonly List<Vector3> m_Vertices = new List<Vector3>();
        private readonly List<Color> m_Colors = new List<Color>();
        private readonly List<int> m_Triangles = new List<int>();

        /// <summary>A hidden line, or null if there's no shader to draw it with.</summary>
        public static PoleJumpTrajectory Create()
        {
            if (s_Material == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null)
                {
                    if (!s_Warned) Debug.LogWarning("[PoleJumpTrajectory] No Sprites/Default shader - no jump line on poles.");
                    s_Warned = true;
                    return null;
                }
                s_Material = new Material(shader) { name = "PoleJumpTrajectory" };
                s_Material.renderQueue = (int)RenderQueue.Transparent + 10;
            }

            var go = new GameObject("PoleJumpTrajectory");
            var mesh = new Mesh { name = "PoleJumpTrajectory" };
            mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = s_Material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false;

            var line = go.AddComponent<PoleJumpTrajectory>();
            line.m_Renderer = renderer;
            line.m_Mesh = mesh;
            return line;
        }

        private void OnDestroy()
        {
            if (m_Mesh != null) Destroy(m_Mesh);
        }

        /// <summary>Draws the dashed curve through <paramref name="points"/> (world space, the first at the player).</summary>
        public void Show(IReadOnlyList<Vector3> points, int count)
        {
            Camera camera = Camera.main;
            if (points == null || count < 2 || camera == null)
            {
                Hide();
                return;
            }

            BuildCurve(points, count);
            float total = m_Distance[m_Distance.Count - 1];
            if (total < 0.05f)
            {
                Hide();
                return;
            }

            m_Vertices.Clear();
            m_Colors.Clear();
            m_Triangles.Clear();

            // Dashes flowing outwards: each period (dash + gap) moves FlowSpeed m/s along the line.
            float period = DashLength + GapLength;
            float phase = Mathf.Repeat(Time.time * FlowSpeed, period);
            Vector3 eye = camera.transform.position;
            for (int pass = 0; pass < 2; pass++) // borders first, cores drawn over them
            {
                float width = pass == 0 ? BorderWidth : CoreWidth;
                Color colour = pass == 0 ? BorderColor : CoreColor;
                for (float start = phase - period; start < total; start += period)
                {
                    float a = Mathf.Max(0f, start);
                    float b = Mathf.Min(total, start + DashLength);
                    if (b - a < 0.02f) continue;
                    AddDash(a, b, width, colour, total, eye);
                }
            }

            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetColors(m_Colors);
            m_Mesh.SetTriangles(m_Triangles, 0);
            m_Mesh.RecalculateBounds();
            if (!m_Renderer.enabled) m_Renderer.enabled = true;
        }

        public void Hide()
        {
            if (m_Renderer != null && m_Renderer.enabled) m_Renderer.enabled = false;
        }

        /// <summary>A smooth curve (Catmull-Rom) through the points, with the distance along it at each point.</summary>
        private void BuildCurve(IReadOnlyList<Vector3> points, int count)
        {
            m_Curve.Clear();
            m_Distance.Clear();
            for (int i = 0; i < count - 1; i++)
            {
                Vector3 p0 = points[Mathf.Max(0, i - 1)];
                Vector3 p1 = points[i];
                Vector3 p2 = points[i + 1];
                Vector3 p3 = i + 2 < count ? points[i + 2] : p2 + (p2 - p1);
                for (int s = 0; s < Subdivisions; s++)
                {
                    float t = s / (float)Subdivisions;
                    m_Curve.Add(CatmullRom(p0, p1, p2, p3, t));
                }
            }
            m_Curve.Add(points[count - 1]);

            float distance = 0f;
            m_Distance.Add(0f);
            for (int i = 1; i < m_Curve.Count; i++)
            {
                distance += Vector3.Distance(m_Curve[i - 1], m_Curve[i]);
                m_Distance.Add(distance);
            }
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
        }

        /// <summary>The point <paramref name="d"/> meters along the curve.</summary>
        private Vector3 PointAt(float d)
        {
            for (int i = 1; i < m_Distance.Count; i++)
            {
                if (m_Distance[i] < d) continue;
                float span = m_Distance[i] - m_Distance[i - 1];
                float t = span > 0.0001f ? (d - m_Distance[i - 1]) / span : 0f;
                return Vector3.Lerp(m_Curve[i - 1], m_Curve[i], t);
            }
            return m_Curve[m_Curve.Count - 1];
        }

        /// <summary>One dash from <paramref name="a"/> to <paramref name="b"/> meters along: a strip of quads facing the camera.</summary>
        private void AddDash(float a, float b, float width, Color colour, float total, Vector3 eye)
        {
            const int Pieces = 3; // a dash bends a little with the curve
            int first = m_Vertices.Count;
            for (int i = 0; i <= Pieces; i++)
            {
                float d = Mathf.Lerp(a, b, i / (float)Pieces);
                Vector3 p = PointAt(d);
                Vector3 along = PointAt(Mathf.Min(total, d + 0.05f)) - PointAt(Mathf.Max(0f, d - 0.05f));
                Vector3 side = Vector3.Cross(along, eye - p);
                side = side.sqrMagnitude > 1e-8f ? side.normalized * (width * 0.5f) : Vector3.zero;
                Color c = colour;
                c.a *= 1f - EndFade * (d / total);
                m_Vertices.Add(p - side);
                m_Vertices.Add(p + side);
                m_Colors.Add(c);
                m_Colors.Add(c);
            }
            for (int i = 0; i < Pieces; i++)
            {
                int v = first + i * 2;
                m_Triangles.Add(v); m_Triangles.Add(v + 1); m_Triangles.Add(v + 2);
                m_Triangles.Add(v + 1); m_Triangles.Add(v + 3); m_Triangles.Add(v + 2);
            }
        }
    }
}
