using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// A sliding shoji door (2026-11-18, set up by <see cref="MapProps"/> on anything named <c>shoji_door</c> /
    /// <c>shoji_door (N)</c>). Interact within <see cref="InteractRange"/> slides it open (about its own width, along
    /// itself) or, if it's open, closed again, over <see cref="SlideSeconds"/>. Every door starts closed, where it was
    /// placed.
    ///
    /// WHICH WAY: to the right as seen from in front of it (the side away from the wall it's on) - the user left room
    /// on that side. When the map is built, the door checks with raycasts along the wall, just in front of itself, and
    /// if something is in the way on the right but the left is clearer, it slides left instead. The choice is logged
    /// ("[MapProps] shoji_door (8): slides right ...").
    ///
    /// Networked: whoever opens or closes it does it at once and tells everyone (MapPropSync.DoorRpc, open or closed -
    /// not "toggle" - so two presses at once can't leave machines disagreeing). It keeps its collider, moved with a
    /// kinematic Rigidbody.
    /// </summary>
    public class ShojiDoor : MonoBehaviour
    {
        public const string NamePrefix = "shoji_door";

        /// <summary>How close (meters, from the middle of the player's body to the door) Interact works.</summary>
        public const float InteractRange = 2.5f;

        /// <summary>Seconds to slide all the way open or closed.</summary>
        public const float SlideSeconds = 0.6f;

        /// <summary>How far it slides, as a share of its width.</summary>
        public const float SlideFraction = 0.95f;

        private static readonly List<ShojiDoor> s_All = new List<ShojiDoor>();
        private static readonly Dictionary<int, ShojiDoor> s_ByKey = new Dictionary<int, ShojiDoor>();

        public static IReadOnlyList<ShojiDoor> All => s_All;

        public static bool IsDoorName(string name) =>
            name == NamePrefix || name.StartsWith(NamePrefix + " (", System.StringComparison.Ordinal);

        private int m_Key;
        private Vector3 m_ClosedLocal;
        private Vector3 m_OpenLocal;
        private bool m_Open;
        private float m_Progress; // 0 closed .. 1 open
        private Renderer[] m_Renderers;
        private Rigidbody m_Body;

        public bool IsOpen => m_Open;

        /// <summary>Where it is now (renderers' bounds).</summary>
        public Bounds Bounds
        {
            get
            {
                Bounds b = new Bounds(transform.position, Vector3.zero);
                bool first = true;
                foreach (Renderer r in m_Renderers)
                {
                    if (r == null) continue;
                    if (first) { b = r.bounds; first = false; }
                    else b.Encapsulate(r.bounds);
                }
                return b;
            }
        }

        internal void Setup(int key)
        {
            m_Key = key;
            m_Renderers = GetComponentsInChildren<Renderer>(true);
            m_ClosedLocal = transform.localPosition;

            Vector3 slide = ChooseSlide();
            m_OpenLocal = m_ClosedLocal + (transform.parent != null ? transform.parent.InverseTransformVector(slide) : slide);

            // It moves, and it has a (mesh) collider: a kinematic body moves it cleanly.
            if (GetComponentInChildren<Collider>() != null && GetComponent<Rigidbody>() == null)
            {
                m_Body = gameObject.AddComponent<Rigidbody>();
                m_Body.isKinematic = true;
                m_Body.useGravity = false;
                m_Body.interpolation = RigidbodyInterpolation.None;
            }

            s_All.RemoveAll(d => d == null);
            s_All.Add(this);
            if (s_ByKey.TryGetValue(key, out ShojiDoor other) && other != null && other != this)
            {
                Debug.LogWarning($"[MapProps] Two doors share the key of '{name}' - opening one may open the other for other players.", this);
            }
            s_ByKey[key] = this;
        }

        private void OnDestroy()
        {
            s_All.Remove(this);
            if (s_ByKey.TryGetValue(m_Key, out ShojiDoor registered) && registered == this) s_ByKey.Remove(m_Key);
        }

        /// <summary>This machine's player pressed Interact at it.</summary>
        public void Toggle()
        {
            SetOpen(!m_Open);
            MapPropSync.SendDoor(m_Key, m_Open);
        }

        internal static void Receive(int key, bool open)
        {
            if (s_ByKey.TryGetValue(key, out ShojiDoor door) && door != null) door.SetOpen(open);
        }

        private void SetOpen(bool open) => m_Open = open;

        private void Update()
        {
            float target = m_Open ? 1f : 0f;
            if (Mathf.Approximately(m_Progress, target)) return;
            m_Progress = Mathf.MoveTowards(m_Progress, target, Time.deltaTime / SlideSeconds);
            transform.localPosition = Vector3.Lerp(m_ClosedLocal, m_OpenLocal, Mathf.SmoothStep(0f, 1f, m_Progress));
        }

        /// <summary>
        /// The slide (world vector): its width along itself, to the right as seen from in front - or the left if that's
        /// clearly freer. The door's mesh is a flat panel: width along its local X, height Y, thickness Z.
        /// </summary>
        private Vector3 ChooseSlide()
        {
            MeshFilter filter = GetComponentInChildren<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return Vector3.zero;

            Transform mesh = filter.transform;
            Bounds local = filter.sharedMesh.bounds;
            Vector3 scale = mesh.lossyScale;
            float width = local.size.x * Mathf.Abs(scale.x);
            float height = local.size.y * Mathf.Abs(scale.y);
            float thickness = local.size.z * Mathf.Abs(scale.z);
            Vector3 centre = mesh.TransformPoint(local.center);
            Vector3 across = mesh.right;
            Vector3 normal = mesh.forward;

            // The front is the side away from the wall it's on (the nearer hit behind it).
            float plusZ = Clearance(centre, normal, 1.5f);
            float minusZ = Clearance(centre, -normal, 1.5f);
            Vector3 front = plusZ >= minusZ ? normal : -normal;

            // Seen from the front, looking at it: right = up x (the way the viewer faces).
            Vector3 right = Vector3.Cross(Vector3.up, -front).normalized;
            if (Vector3.Dot(right, across) < 0f) across = -across;

            float clearRight = SideClearance(centre, front, right, width, height, thickness);
            float clearLeft = SideClearance(centre, front, -right, width, height, thickness);
            bool goRight = clearRight >= width * 0.9f || clearRight >= clearLeft;
            float distance = width * SlideFraction;

            Debug.Log($"[MapProps] {name}: slides {(goRight ? "right" : "left")} {distance:0.0} m (room right {clearRight:0.0} m, left {clearLeft:0.0} m).", this);
            return (goRight ? right : -right) * distance;
        }

        /// <summary>How far the door's leading edge can go that way before something solid, checked at three heights just in front of it.</summary>
        private float SideClearance(Vector3 centre, Vector3 front, Vector3 direction, float width, float height, float thickness)
        {
            float bottom = centre.y - height * 0.5f;
            float least = float.PositiveInfinity;
            foreach (float h in new[] { 0.15f, 0.5f, 0.85f })
            {
                Vector3 origin = new Vector3(centre.x, bottom + height * h, centre.z) + front * (thickness * 0.5f + 0.05f);
                float hit = Clearance(origin, direction, width * 1.5f);
                least = Mathf.Min(least, hit - width * 0.5f);
            }
            return Mathf.Max(0f, least);
        }

        /// <summary>Distance to the first solid thing that way (not a door, a player or a trigger), or <paramref name="max"/>.</summary>
        private static float Clearance(Vector3 origin, Vector3 direction, float max)
        {
            float best = max;
            foreach (RaycastHit hit in Physics.RaycastAll(origin, direction, max, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance >= best || IsPartOfDoor(hit.collider.transform)) continue;
                if (hit.collider.GetComponentInParent<CorePlayerManager>() != null) continue;
                best = hit.distance;
            }
            return best;
        }

        private static bool IsPartOfDoor(Transform t)
        {
            for (Transform p = t; p != null; p = p.parent)
            {
                if (IsDoorName(p.name)) return true;
            }
            return false;
        }
    }
}
