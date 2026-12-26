using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The wind you can see (2026-12-25 - the user: it wasn't clear where a fan's wind box was): thin see-through white
    /// lines that fly out of every <see cref="Fan"/> and fade out where its wind ends. One line in three curls round in
    /// a loop on the way, like the wind sprite from the user's older game.
    ///
    /// The lines fill exactly the box that blows you: they start at the fan's face, stay inside its width and height, and
    /// are gone at the end of its length. They're placed from the fan's live position, so they move with a sliding bank
    /// (MovingFans). A stronger fan's lines fly faster. Untick Show Wind Lines on a Fan to hide its lines.
    ///
    /// No assets and no set-up: the first fan makes one of these, and it draws every fan's lines as one mesh of
    /// camera-facing strips, rebuilt each frame (like PoleJumpTrajectory), with Sprites/Default through its vertex
    /// colours. A white line has a faint dark edge so it still reads over snow and white walls. Fans out of view or too
    /// far off are skipped. Looks only: each machine draws its own, nothing is sent.
    /// </summary>
    public class FanWindLines : MonoBehaviour
    {
        // ---- The look: change these to taste. ----

        /// <summary>One line for every this many meters of wind, per fan (smaller = more lines).</summary>
        private const float MetersPerLine = 3.2f;
        private const int MinLines = 4;
        private const int MaxLines = 12;
        /// <summary>One line in this many curls.</summary>
        private const int CurlEvery = 3;
        /// <summary>Length of a straight line, and of one that curls (meters).</summary>
        private const float LineLength = 2.6f;
        private const float CurlLineLength = 4.6f;
        /// <summary>Size of the curl (meters, radius), and how far it moves along while going round.</summary>
        private const float CurlRadius = 0.44f;
        private const float CurlDrift = 0.35f;
        /// <summary>How fast the lines fly, as a part of the wind's real speed (at the real 45 m/s they're a blur).</summary>
        private const float SpeedScale = 0.45f;
        private const float MinSpeed = 4f;
        private const float MaxSpeed = 20f;
        /// <summary>Widths of the white line and of its dark edge (meters), and the least they get far away (per meter off).</summary>
        private const float CoreWidth = 0.05f;
        private const float EdgeWidth = 0.1f;
        private const float WidthPerMeterAway = 0.0022f;
        /// <summary>How solid the white line and its edge are (0-1).</summary>
        private const float CoreAlpha = 0.75f;
        private const float EdgeAlpha = 0.16f;
        /// <summary>The lines fade out over this much of the far end of the wind (meters).</summary>
        private const float EndFade = 1.5f;
        /// <summary>Lines closer to the camera than this fade away, so none slaps across the whole screen (meters).</summary>
        private const float NearFade = 2.5f;
        /// <summary>Fans farther than this from the camera draw no lines (meters).</summary>
        private const float MaxDistance = 120f;

        private const float RunSpeed = 9f; // CoreMovement.moveSpeed on the player: a fan's force is counted in these

        /// <summary>A fan's wind box in the world: from the middle of the face, along <see cref="Along"/>.</summary>
        public struct WindBox
        {
            public Vector3 Face;   // the middle of the face the wind comes out of
            public Vector3 Along;  // the way it blows
            public Vector3 Side;   // across the face
            public Vector3 Up;     // up the face
            public float Width, Height, Length; // meters
            public float Force;
            public int Seed;       // so neighbouring fans don't draw the same lines
        }

        private static FanWindLines s_Instance;
        private static bool s_Warned;

        private MeshRenderer m_Renderer;
        private Mesh m_Mesh;
        private Material m_Material;
        private readonly Plane[] m_View = new Plane[6];
        private readonly List<WindBox> m_Boxes = new List<WindBox>();
        private readonly List<Vector3> m_Vertices = new List<Vector3>();
        private readonly List<Color> m_Colors = new List<Color>();
        private readonly List<int> m_Triangles = new List<int>();

        /// <summary>Called by each fan as it starts: makes the one object that draws all the lines.</summary>
        internal static void Ensure()
        {
            if (s_Instance != null) return;
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                if (!s_Warned) Debug.LogWarning("[FanWindLines] No Sprites/Default shader - fans blow without wind lines.");
                s_Warned = true;
                return;
            }

            var go = new GameObject("FanWindLines");
            s_Instance = go.AddComponent<FanWindLines>();
            s_Instance.SetUp(shader);
        }

        private void SetUp(Shader shader)
        {
            m_Material = new Material(shader) { name = "FanWindLines", renderQueue = (int)RenderQueue.Transparent + 5 };
            m_Mesh = new Mesh { name = "FanWindLines", indexFormat = IndexFormat.UInt32 };
            m_Mesh.MarkDynamic();
            gameObject.AddComponent<MeshFilter>().sharedMesh = m_Mesh;
            m_Renderer = gameObject.AddComponent<MeshRenderer>();
            m_Renderer.sharedMaterial = m_Material;
            m_Renderer.shadowCastingMode = ShadowCastingMode.Off;
            m_Renderer.receiveShadows = false;
            m_Renderer.lightProbeUsage = LightProbeUsage.Off;
            m_Renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            m_Renderer.enabled = false;
        }

        private void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
            if (m_Mesh != null) Destroy(m_Mesh);
            if (m_Material != null) Destroy(m_Material);
        }

        // Late, so sliding fans have already moved this frame.
        private void LateUpdate()
        {
            if (m_Renderer == null) return;
            m_Boxes.Clear();
            Camera camera = Camera.main;
            if (camera != null && Fan.All.Count > 0)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, m_View);
                Vector3 eye = camera.transform.position;
                for (int i = 0; i < Fan.All.Count; i++)
                {
                    Fan fan = Fan.All[i];
                    if (fan == null || !fan.TryGetWindBox(out WindBox box)) continue;
                    Bounds bounds = BoundsOf(box);
                    if (bounds.SqrDistance(eye) > MaxDistance * MaxDistance) continue;
                    if (!GeometryUtility.TestPlanesAABB(m_View, bounds)) continue;
                    m_Boxes.Add(box);
                }
            }

            if (m_Boxes.Count == 0)
            {
                if (m_Renderer.enabled) m_Renderer.enabled = false;
                return;
            }

            Build(m_Boxes, Time.timeAsDouble, camera.transform.position, m_Vertices, m_Colors, m_Triangles);
            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetColors(m_Colors);
            m_Mesh.SetTriangles(m_Triangles, 0);
            m_Mesh.RecalculateBounds();
            if (!m_Renderer.enabled) m_Renderer.enabled = true;
        }

        private static Bounds BoundsOf(in WindBox box)
        {
            Vector3 side = box.Side * (box.Width * 0.5f), up = box.Up * (box.Height * 0.5f), half = box.Along * (box.Length * 0.5f);
            var extents = new Vector3(
                Mathf.Abs(side.x) + Mathf.Abs(up.x) + Mathf.Abs(half.x),
                Mathf.Abs(side.y) + Mathf.Abs(up.y) + Mathf.Abs(half.y),
                Mathf.Abs(side.z) + Mathf.Abs(up.z) + Mathf.Abs(half.z));
            return new Bounds(box.Face + half, extents * 2f);
        }

        /// <summary>All the lines of all the boxes at <paramref name="time"/>, as strips facing <paramref name="eye"/>.</summary>
        public static void Build(List<WindBox> boxes, double time, Vector3 eye, List<Vector3> vertices, List<Color> colors, List<int> triangles)
        {
            vertices.Clear();
            colors.Clear();
            triangles.Clear();
            for (int pass = 0; pass < 2; pass++) // the dark edges first, the white drawn over them
            {
                for (int b = 0; b < boxes.Count; b++)
                {
                    WindBox box = boxes[b];
                    int lines = Mathf.Clamp(Mathf.RoundToInt(box.Length / MetersPerLine), MinLines, MaxLines);
                    for (int i = 0; i < lines; i++) AddLine(box, i, lines, time, eye, pass == 1, vertices, colors, triangles);
                }
            }
        }

        private static void AddLine(in WindBox box, int index, int lines, double time, Vector3 eye, bool core,
            List<Vector3> vertices, List<Color> colors, List<int> triangles)
        {
            // Each line flies the length of the box over and over, in a new place each time (worked out from which trip it's
            // on, so nothing has to be remembered). The lines set off evenly spaced.
            float speed = Mathf.Clamp(box.Force * RunSpeed * SpeedScale, MinSpeed, MaxSpeed);
            speed *= Mathf.Lerp(0.88f, 1.12f, Random01(box.Seed, index, 0));
            float radius = Mathf.Min(CurlRadius, box.Height * 0.22f);
            float round = 2f * Mathf.PI * radius;
            float trip = box.Length + round + CurlLineLength;
            double trips = time * speed / trip + (index + Random01(box.Seed, index, 1)) / lines;
            int number = (int)(System.Math.Floor(trips) % 100000.0);
            float head = (float)(trips - System.Math.Floor(trips)) * trip;

            bool curls = (index + number + box.Seed) % CurlEvery == 0 && box.Length > 4f;
            float length = curls ? CurlLineLength : LineLength;
            float end = box.Length + (curls ? round - CurlDrift : 0f); // the whole path, going round included
            if (head - length >= end) return;

            float margin = 0.12f; // inside the box, never quite on its sides
            float x = Mathf.Lerp(margin, box.Width - margin, Random01(box.Seed, index, number * 3 + 2)) - box.Width * 0.5f;
            float y = Mathf.Lerp(margin, box.Height - margin, Random01(box.Seed, index, number * 3 + 3)) - box.Height * 0.5f;
            float curlAt = Mathf.Lerp(1f, box.Length - 3f, Random01(box.Seed, index, number * 3 + 4));
            float curlUp = y <= 0f ? 1f : -1f; // round towards the middle, so it stays in the box

            float width = core ? CoreWidth : EdgeWidth;
            Color colour = core ? new Color(1f, 1f, 1f, CoreAlpha) : new Color(0.05f, 0.12f, 0.25f, EdgeAlpha);
            int pieces = curls ? 30 : 5;
            int first = vertices.Count;
            for (int p = 0; p <= pieces; p++)
            {
                float part = p / (float)pieces; // 0 = tail, 1 = head
                float d = Mathf.Clamp(head - length * (1f - part), 0f, end);
                PathAt(d, curls, curlAt, radius, round, out float along, out float rise, out float dAlong, out float dRise);

                Vector3 point = box.Face + box.Side * x + box.Up * (y + rise * curlUp) + box.Along * along;
                Vector3 heading = box.Along * dAlong + box.Up * (dRise * curlUp);
                Vector3 toEye = eye - point;
                float away = toEye.magnitude;
                Vector3 across = Vector3.Cross(heading, toEye);
                float thick = Mathf.Max(width, width / CoreWidth * WidthPerMeterAway * away) * 0.5f;
                across = across.sqrMagnitude > 1e-8f ? across.normalized * thick : Vector3.zero;

                Color c = colour;
                c.a *= Mathf.Clamp01(part / 0.6f) * Mathf.Clamp01((1f - part) / 0.05f + 0.35f); // a long tail, a quick tip
                c.a *= Mathf.Clamp01((box.Length - along) / Mathf.Min(EndFade, box.Length * 0.5f));
                c.a *= Mathf.Clamp01((away - 0.5f) / NearFade);
                vertices.Add(point - across);
                vertices.Add(point + across);
                colors.Add(c);
                colors.Add(c);
            }
            for (int p = 0; p < pieces; p++)
            {
                int v = first + p * 2;
                triangles.Add(v); triangles.Add(v + 1); triangles.Add(v + 2);
                triangles.Add(v + 1); triangles.Add(v + 3); triangles.Add(v + 2);
            }
        }

        /// <summary>
        /// Where the path is <paramref name="d"/> meters from its start: straight on, with one turn round a circle at
        /// <paramref name="curlAt"/> if it curls. Also which way it's heading there.
        /// </summary>
        private static void PathAt(float d, bool curls, float curlAt, float radius, float round, out float along, out float rise, out float dAlong, out float dRise)
        {
            dAlong = 1f;
            dRise = 0f;
            rise = 0f;
            if (!curls || d <= curlAt)
            {
                along = d;
                return;
            }
            if (d >= curlAt + round)
            {
                along = d - round + CurlDrift;
                return;
            }
            float turn = (d - curlAt) / round;
            float angle = turn * 2f * Mathf.PI;
            along = curlAt + radius * Mathf.Sin(angle) + CurlDrift * turn;
            rise = radius * (1f - Mathf.Cos(angle));
            dAlong = Mathf.Cos(angle) + CurlDrift / round;
            dRise = Mathf.Sin(angle);
        }

        /// <summary>0-1, scattered, always the same for the same numbers.</summary>
        private static float Random01(int a, int b, int c)
        {
            unchecked
            {
                uint h = (uint)a * 374761393u + (uint)b * 668265263u + (uint)c * 2246822519u + 3266489917u;
                h = (h ^ (h >> 15)) * 2246822519u;
                h = (h ^ (h >> 13)) * 3266489917u;
                return ((h ^ (h >> 16)) & 0xFFFFFFu) / 16777216f;
            }
        }
    }
}
