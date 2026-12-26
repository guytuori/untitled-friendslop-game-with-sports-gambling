using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Fans (added 2026-12-19): Assets/Maps/fan.glb, a one-block box with a spinning blade on its faces (fan_1 / fan_2,
    /// animated like water - AnimatedTiles - with see-through gaps between the blades). A fan blows a wind box one block
    /// wide and one block tall, <see cref="lengthBlocks"/> blocks long, straight out of its front (the model's +Z, so
    /// rotate the fan to aim it; tick <see cref="blowBackwards"/> to blow out of the back face instead).
    ///
    /// THE WIND (the user's rules): a fan of <see cref="force"/> F blows at F x run speed (CoreMovement.moveSpeed):
    ///   - F = 1: running straight into it, you stand still;
    ///   - F = 0.9: running into it, you creep forward at 0.1 x run speed;
    ///   - F = 2: standing still, you're blown back at 2 x run speed; running into it, at 1 x.
    /// It's a velocity added to the player's own (CoreMovement), so running across it at an angle works out by
    /// vector maths: only the part of your run against the wind is cancelled, and you drift sideways with it.
    /// On a grind rail (GrindRail2Ability) the part of the wind along the rail adds to, or takes away from, the
    /// grind speed: grind into a strong fan and you sit at the edge of the wind, still building up speed, until
    /// you're fast enough to push through. The last <see cref="softEdgeMeters"/> at the far end of the box fade in,
    /// so sitting at the edge is a smooth stop rather than a jitter. Wind doesn't move a player who's climbing,
    /// on a pole or riding a dinosaur.
    ///
    /// Any object whose name starts with <c>fan</c> becomes a fan with the default settings when
    /// <see cref="MatchLayout"/> builds the match (like DashPanel); put a Fan component on one yourself to give it
    /// its own length and force (Challenge_16_36's fans have one: 8 blocks, force 3). A fan with no collider gets a
    /// solid box the size of its body; set it to Regular with Set Object Property instead if you prefer.
    /// Only the local player is blown (each machine moves its own player).
    /// White lines show where the wind is (<see cref="FanWindLines"/>, 2026-12-25); untick showWindLines to hide a fan's.
    /// </summary>
    public class Fan : MonoBehaviour
    {
        public const string NamePrefix = "fan";

        /// <summary>One Total Editor block, in meters.</summary>
        public const float BlockSize = 2f;

        [Tooltip("How far the wind reaches from the fan's face, in blocks (2 m each). The box is one block wide and one block tall, the size of the fan.")]
        [Min(0f)]
        [SerializeField] private float lengthBlocks = 8f;

        [Tooltip("How hard it blows, in run speeds: 1 = exactly the player's run speed (running into it, you can't advance), 0.9 = you creep forward at 0.1 x run speed, 2 = blown back at 2 x run speed standing still, 1 x running into it.")]
        [Min(0f)]
        [SerializeField] private float force = 3f;

        [Tooltip("Blow out of the back face (the model's -Z) instead of the front (+Z). The blades are drawn on both.")]
        [SerializeField] private bool blowBackwards;

        [Tooltip("The wind fades in over this many meters at the FAR end of the box (0 = a hard edge), so a player held at the edge by the wind comes to a smooth stop instead of jittering in and out.")]
        [Min(0f)]
        [SerializeField] private float softEdgeMeters = 1f;

        [Tooltip("Draw the white lines that show where this fan's wind is.")]
        [SerializeField] private bool showWindLines = true;

        private static readonly List<Fan> s_All = new List<Fan>();

        /// <summary>Every fan in play.</summary>
        public static IReadOnlyList<Fan> All => s_All;

        // The fan's body, in its own space (from its meshes).
        private Vector3 m_Min, m_Max;
        private bool m_Ready;

        public float LengthBlocks { get => lengthBlocks; set => lengthBlocks = Mathf.Max(0f, value); }
        public float Force { get => force; set => force = Mathf.Max(0f, value); }

        #region Setting up

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            MatchLayout.Built -= OnMatchBuilt;
            MatchLayout.Built += OnMatchBuilt;
        }

        private static void OnMatchBuilt(MatchLayout layout)
        {
            if (layout == null) return;
            int added = SetUpUnder(layout.transform);
            if (added > 0 || s_All.Count > 0) Debug.Log($"[Fan] {added} fan(s) given the default settings ({s_All.Count} in play).", layout);
        }

        /// <summary>Turns every fan object under <paramref name="root"/> without a Fan into one (default settings). Returns how many were new.</summary>
        public static int SetUpUnder(Transform root)
        {
            if (root == null) return 0;
            int added = 0;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (!IsFanName(t.name) || HasFanParent(t) || t.GetComponent<Fan>() != null) continue;
                if (t.GetComponentInChildren<Fan>(true) != null) continue; // a Fan put on its model by hand
                t.gameObject.AddComponent<Fan>();
                added++;
            }
            return added;
        }

        /// <summary>"fan", "fan (3)", "fan_big"... - not "fancy_wall".</summary>
        public static bool IsFanName(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (name.Length == NamePrefix.Length) return true;
            char next = name[NamePrefix.Length];
            return next == ' ' || next == '_' || next == '(' || next == '.' || char.IsDigit(next);
        }

        private static bool HasFanParent(Transform t)
        {
            for (Transform p = t.parent; p != null; p = p.parent)
            {
                if (IsFanName(p.name) || p.GetComponent<Fan>() != null) return true;
            }
            return false;
        }

        private void OnEnable()
        {
            if (!s_All.Contains(this)) s_All.Add(this);
        }

        private void OnDisable() => s_All.Remove(this);

        private void Start()
        {
            Measure();
            EnsureSolid();
            FanWindLines.Ensure(); // the lines that show the wind
        }

        /// <summary>The fan's body box, in its own space, from its meshes.</summary>
        private void Measure()
        {
            m_Min = Vector3.one * float.MaxValue;
            m_Max = Vector3.one * float.MinValue;
            bool any = false;
            foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds b = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                    Vector3 local = transform.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    m_Min = Vector3.Min(m_Min, local);
                    m_Max = Vector3.Max(m_Max, local);
                    any = true;
                }
            }
            if (!any)
            {
                // No model: a one-block fan centred on this object.
                Vector3 half = Vector3.one * (BlockSize * 0.5f);
                Vector3 scale = AbsScale();
                half = new Vector3(half.x / scale.x, half.y / scale.y, half.z / scale.z);
                m_Min = -half;
                m_Max = half;
            }
            m_Ready = true;
        }

        /// <summary>A solid box the size of the body, unless something under the fan is already solid (e.g. set to Regular).</summary>
        private void EnsureSolid()
        {
            foreach (Collider c in GetComponentsInChildren<Collider>(true))
            {
                if (!c.isTrigger) return;
            }
            var box = gameObject.AddComponent<BoxCollider>();
            box.center = (m_Min + m_Max) * 0.5f;
            box.size = m_Max - m_Min;
        }

        private Vector3 AbsScale()
        {
            Vector3 s = transform.lossyScale;
            return new Vector3(Mathf.Max(0.0001f, Mathf.Abs(s.x)), Mathf.Max(0.0001f, Mathf.Abs(s.y)), Mathf.Max(0.0001f, Mathf.Abs(s.z)));
        }

        #endregion

        #region Wind

        /// <summary>The way the wind blows (world space, unit length).</summary>
        public Vector3 Direction
        {
            get
            {
                Vector3 d = transform.TransformDirection(blowBackwards ? Vector3.back : Vector3.forward);
                return d.sqrMagnitude > 0.0001f ? d.normalized : Vector3.forward;
            }
        }

        /// <summary>
        /// The wind at <paramref name="worldPoint"/> from every fan, as a velocity (m/s): each fan blowing on the point adds
        /// its force x <paramref name="runSpeed"/> along its direction.
        /// </summary>
        public static Vector3 WindAt(Vector3 worldPoint, float runSpeed)
        {
            Vector3 wind = Vector3.zero;
            for (int i = 0; i < s_All.Count; i++)
            {
                Fan fan = s_All[i];
                if (fan == null || !fan.m_Ready) continue;
                float strength = fan.StrengthAt(worldPoint);
                if (strength > 0f) wind += fan.Direction * (strength * runSpeed);
            }
            return wind;
        }

        /// <summary>This fan's force at <paramref name="worldPoint"/>: <see cref="force"/> inside its box (fading at the far end), 0 outside.</summary>
        public float StrengthAt(Vector3 worldPoint)
        {
            if (!m_Ready || force <= 0f || lengthBlocks <= 0f) return 0f;

            Vector3 p = transform.InverseTransformPoint(worldPoint);
            // Across the face: the fan's own width and height. Half-open, so a point on the line between two fans
            // stacked side by side is only blown by one of them.
            if (p.x < m_Min.x || p.x >= m_Max.x || p.y < m_Min.y || p.y >= m_Max.y) return 0f;

            // Out from the face, in meters.
            float depth = (blowBackwards ? m_Min.z - p.z : p.z - m_Max.z) * AbsScale().z;
            float length = lengthBlocks * BlockSize;
            if (depth < 0f || depth > length) return 0f;

            float fade = softEdgeMeters > 0.0001f ? Mathf.Clamp01((length - depth) / softEdgeMeters) : 1f;
            return force * fade;
        }

        /// <summary>
        /// The box this fan's wind fills right now, for drawing (the same one as <see cref="StrengthAt"/>). False if it has no
        /// wind to show.
        /// </summary>
        internal bool TryGetWindBox(out FanWindLines.WindBox box)
        {
            box = default;
            if (!m_Ready || !showWindLines || force <= 0f || lengthBlocks <= 0f) return false;

            Vector3 middle = (m_Min + m_Max) * 0.5f;
            Vector3 side = transform.TransformVector(Vector3.right * (m_Max.x - m_Min.x));
            Vector3 up = transform.TransformVector(Vector3.up * (m_Max.y - m_Min.y));
            box.Face = transform.TransformPoint(new Vector3(middle.x, middle.y, blowBackwards ? m_Min.z : m_Max.z));
            box.Along = Direction;
            box.Side = side.normalized;
            box.Up = up.normalized;
            box.Width = side.magnitude;
            box.Height = up.magnitude;
            box.Length = lengthBlocks * BlockSize;
            box.Force = force;
            box.Seed = transform.GetSiblingIndex();
            return true;
        }

        #endregion

        private void OnDrawGizmosSelected()
        {
            Vector3 min = m_Min, max = m_Max;
            if (!m_Ready)
            {
                // In the editor (not playing): measure without keeping it.
                Measure();
                min = m_Min;
                max = m_Max;
                m_Ready = false;
            }
            float lengthLocal = lengthBlocks * BlockSize / AbsScale().z;
            float zFrom = blowBackwards ? min.z - lengthLocal : max.z;
            float zTo = blowBackwards ? min.z : max.z + lengthLocal;

            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.9f);
            Vector3 centre = new Vector3((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f, (zFrom + zTo) * 0.5f);
            Gizmos.DrawWireCube(centre, new Vector3(max.x - min.x, max.y - min.y, zTo - zFrom));
            Vector3 face = new Vector3(centre.x, centre.y, blowBackwards ? min.z : max.z);
            Gizmos.DrawLine(face, face + (blowBackwards ? Vector3.back : Vector3.forward) * lengthLocal);
        }
    }
}
