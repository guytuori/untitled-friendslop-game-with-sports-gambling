using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>What kind of sliding door a <see cref="ShojiDoor"/> is (from its name).</summary>
    public enum DoorKind
    {
        /// <summary><c>shoji_door</c> (Ninja Pirate Tower): slides sideways along itself, to the right as seen from the front unless the left is clearer.</summary>
        Shoji,

        /// <summary><c>lab_door</c> (Dinosaur Zoo): slides sideways along itself by its whole width, whichever side has more room.</summary>
        Lab,

        /// <summary><c>sewer_door</c> (Dinosaur Zoo): sinks straight down into the ground, a little past its whole height (so no ledge is left), rises to close.</summary>
        Sewer,

        /// <summary><c>double_door_left</c> / <c>double_door_right</c> (Dinosaur Zoo): a pair - interacting with either moves both, each sliding away from the other into its wall, and back together to meet in the middle.</summary>
        Double
    }

    /// <summary>
    /// A sliding door - every door kind in the maps (2026-11-18 for Ninja Pirate Tower's shoji doors; 2026-11-20 the
    /// Dinosaur Zoo's lab, sewer and double doors). The class keeps its first name because renaming a script file
    /// is a job for Unity, not for a text edit; see <see cref="DoorKind"/> for what each kind does.
    ///
    /// Set up by <see cref="MapProps"/> on anything named <c>shoji_door</c>, <c>lab_door</c>, <c>sewer_door</c>,
    /// <c>double_door_left</c> or <c>double_door_right</c> (each optionally followed by " (N)"). Interact within
    /// <see cref="InteractRange"/> opens it or, if it's open, closes it - measured to the door where it is now or to
    /// where it stands closed (the doorway), whichever is nearer, so a door slid into a wall or sunk into the floor can
    /// always be closed from the doorway. Every door starts closed, where it was placed.
    /// Which way each one goes is logged when the map is built ("[MapProps] lab_door (3): slides ...").
    ///
    /// DOUBLE DOORS: each <c>double_door_left</c> is paired with the nearest <c>double_door_right</c> (they should
    /// meet edge to edge). Each slides along itself, away from the other one's middle, by its own width. One that
    /// can't find a partner (none within one and a half door widths) behaves like a lab door and logs a warning.
    ///
    /// NOT CRUSHING PLAYERS: the doors are solid (their own MeshCollider, moved with a kinematic Rigidbody) and sit in
    /// tunnels, and a CharacterController isn't pushed by a moving collider - it gets shoved out of it the next time
    /// it moves, possibly through a wall or the floor. So a door never moves into a player: each frame, before it
    /// moves, it checks its box at the new spot against every live player's capsule, and if that step would bring
    /// it closer than <see cref="PlayerGap"/> to anyone, it holds still this frame and tries again next frame. That
    /// covers closing on someone in the doorway, opening into someone standing where the door goes, and a sewer door
    /// rising under someone standing on it. Moving away from a player, or sliding past someone leaning on its face,
    /// is never held up. Every machine checks every player, so the copies of a door stay roughly in step; what
    /// matters most is that each machine never moves a door into its own player.
    ///
    /// Networked: whoever opens or closes it does it at once and tells everyone (MapPropSync.DoorRpc, open or closed -
    /// not "toggle" - so two presses at once can't leave machines disagreeing). A double door's pair goes with it on
    /// every machine.
    /// </summary>
    public class ShojiDoor : MonoBehaviour
    {
        public const string NamePrefix = "shoji_door";
        public const string LabPrefix = "lab_door";
        public const string SewerPrefix = "sewer_door";
        public const string DoubleLeftPrefix = "double_door_left";
        public const string DoubleRightPrefix = "double_door_right";

        /// <summary>How close (meters, from the middle of the player's body to the door) Interact works.</summary>
        public const float InteractRange = 2.5f;

        /// <summary>A door stops this far (meters) short of a player's capsule rather than moving into it.</summary>
        public const float PlayerGap = 0.02f;

        private const float ShojiSlideSeconds = 0.6f;
        private const float HeavySlideSeconds = 1.0f;   // lab, sewer and double doors (4 m of door)
        private const float ShojiSlideFraction = 0.95f; // a shoji door keeps a sliver showing
        private const float SideSlideExtra = 0.01f;     // lab and double doors go this much past their width, so their edge sits inside the wall rather than flush with it (flush flickered)
        private const float SewerSinkBelowFloor = 0.5f; // an open sewer door's top ends this far below where its bottom was (2026-11-20: 2 cm left a ledge you'd catch running out)

        private static readonly List<ShojiDoor> s_All = new List<ShojiDoor>();
        private static readonly Dictionary<int, ShojiDoor> s_ByKey = new Dictionary<int, ShojiDoor>();

        public static IReadOnlyList<ShojiDoor> All => s_All;

        public static bool IsDoorName(string name) => TryGetKind(name, out _, out _);

        /// <summary>The door kind for an object's name; <paramref name="side"/> is -1 for a double door's left half, +1 for its right, else 0.</summary>
        public static bool TryGetKind(string name, out DoorKind kind, out int side)
        {
            side = 0;
            kind = DoorKind.Shoji;
            if (string.IsNullOrEmpty(name)) return false;
            if (Matches(name, NamePrefix)) { kind = DoorKind.Shoji; return true; }
            if (Matches(name, LabPrefix)) { kind = DoorKind.Lab; return true; }
            if (Matches(name, SewerPrefix)) { kind = DoorKind.Sewer; return true; }
            if (Matches(name, DoubleLeftPrefix)) { kind = DoorKind.Double; side = -1; return true; }
            if (Matches(name, DoubleRightPrefix)) { kind = DoorKind.Double; side = 1; return true; }
            return false;
        }

        private static bool Matches(string name, string prefix) =>
            name == prefix || name.StartsWith(prefix + " (", System.StringComparison.Ordinal);

        private int m_Key;
        private DoorKind m_Kind;
        private int m_Side;
        private ShojiDoor m_Partner;
        private Vector3 m_ClosedLocal;
        private Vector3 m_OpenLocal;
        private bool m_Open;
        private float m_Progress; // 0 closed .. 1 open
        private float m_SlideSeconds = ShojiSlideSeconds;
        private Renderer[] m_Renderers;
        private Rigidbody m_Body;
        private Bounds m_ClosedBounds;

        // The door's solid box (its mesh's bounds), for the player check. The door only ever moves, never turns,
        // so the box is kept as an offset from the door's position plus fixed axes.
        private bool m_HasBox;
        private Vector3 m_BoxOffset;
        private Vector3 m_AxisX, m_AxisY, m_AxisZ;
        private Vector3 m_HalfExtents;

        public bool IsOpen => m_Open;
        public DoorKind Kind => m_Kind;

        /// <summary>This machine's player's distance (meters) for Interact: to the door now or to its closed spot, whichever is nearer.</summary>
        public float LocalPlayerDistance => Mathf.Min(MapProps.LocalPlayerDistance(Bounds), MapProps.LocalPlayerDistance(m_ClosedBounds));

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

        internal void Setup(int key, DoorKind kind, int side)
        {
            m_Key = key;
            m_Kind = kind;
            m_Side = side;
            m_SlideSeconds = kind == DoorKind.Shoji ? ShojiSlideSeconds : HeavySlideSeconds;
            m_Renderers = GetComponentsInChildren<Renderer>(true);
            m_ClosedLocal = transform.localPosition;
            m_ClosedBounds = Bounds;
            m_HasBox = TryMeasureBox();

            // A double door's slide waits for its partner (LinkDoubleDoors); the rest know theirs now.
            if (kind != DoorKind.Double) SetSlide(ChooseSlide());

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

        private void SetSlide(Vector3 worldSlide)
        {
            m_OpenLocal = m_ClosedLocal + (transform.parent != null ? transform.parent.InverseTransformVector(worldSlide) : worldSlide);
        }

        /// <summary>
        /// Pairs each left half of a double door with the nearest right half among <paramref name="doors"/> (closest
        /// pairs first) and gives both their slides. Call once all of a map's doors are set up.
        /// </summary>
        internal static void LinkDoubleDoors(List<ShojiDoor> doors)
        {
            var lefts = new List<ShojiDoor>();
            var rights = new List<ShojiDoor>();
            foreach (ShojiDoor d in doors)
            {
                if (d == null || d.m_Kind != DoorKind.Double) continue;
                if (d.m_Side < 0) lefts.Add(d); else rights.Add(d);
            }

            var pairs = new List<(float distance, ShojiDoor left, ShojiDoor right)>();
            foreach (ShojiDoor l in lefts)
            {
                foreach (ShojiDoor r in rights)
                {
                    float reach = 1.5f * Mathf.Max(l.Width, r.Width);
                    float distance = Vector3.Distance(l.BoxCentre, r.BoxCentre);
                    if (distance <= reach) pairs.Add((distance, l, r));
                }
            }
            pairs.Sort((a, b) => a.distance.CompareTo(b.distance));
            foreach (var (_, l, r) in pairs)
            {
                if (l.m_Partner != null || r.m_Partner != null) continue;
                l.m_Partner = r;
                r.m_Partner = l;
            }

            foreach (ShojiDoor d in lefts) d.FinishDouble();
            foreach (ShojiDoor d in rights) d.FinishDouble();
        }

        private void FinishDouble()
        {
            if (m_Partner == null)
            {
                Debug.LogWarning($"[MapProps] {name}: no {(m_Side < 0 ? DoubleRightPrefix : DoubleLeftPrefix)} next to it - it opens on its own, like a lab door.", this);
                SetSlide(ChooseSlide());
                return;
            }

            if (!TryGetPanel(out Vector3 centre, out Vector3 across, out _, out _, out float width, out _))
            {
                SetSlide(Vector3.zero);
                return;
            }

            // Along itself, away from the other half's middle.
            Vector3 away = centre - m_Partner.BoxCentre;
            if (Vector3.Dot(away, across) < 0f) across = -across;
            Debug.Log($"[MapProps] {name}: paired with {m_Partner.name}, slides {width + SideSlideExtra:0.00} m away from it.", this);
            SetSlide(across * (width + SideSlideExtra));
        }

        private void OnDestroy()
        {
            s_All.Remove(this);
            if (s_ByKey.TryGetValue(m_Key, out ShojiDoor registered) && registered == this) s_ByKey.Remove(m_Key);
        }

        /// <summary>This machine's player opened or closed a door (for the door predictions - LocalActionTracker).</summary>
        public static event System.Action LocalPlayerToggled;

        /// <summary>This machine's player pressed Interact at it.</summary>
        public void Toggle()
        {
            LocalPlayerToggled?.Invoke();
            SetOpen(!m_Open);
            MapPropSync.SendDoor(m_Key, m_Open);
        }

        internal static void Receive(int key, bool open)
        {
            if (s_ByKey.TryGetValue(key, out ShojiDoor door) && door != null) door.SetOpen(open);
        }

        private void SetOpen(bool open)
        {
            m_Open = open;
            if (m_Partner != null) m_Partner.m_Open = open;
        }

        private void Update()
        {
            float target = m_Open ? 1f : 0f;
            if (Mathf.Approximately(m_Progress, target)) return;

            float next = Mathf.MoveTowards(m_Progress, target, Time.deltaTime / m_SlideSeconds);
            Vector3 nextLocal = Vector3.Lerp(m_ClosedLocal, m_OpenLocal, Mathf.SmoothStep(0f, 1f, next));
            Vector3 nextWorld = transform.parent != null ? transform.parent.TransformPoint(nextLocal) : nextLocal;

            if (WouldPushAPlayer(nextWorld - transform.position)) return; // hold still; try again next frame

            m_Progress = next;
            transform.localPosition = nextLocal;
        }

        // =====================================================================================
        // Not crushing players
        // =====================================================================================

        /// <summary>True if moving the door by <paramref name="step"/> would bring it within <see cref="PlayerGap"/> of a live player (and closer than it is now).</summary>
        private bool WouldPushAPlayer(Vector3 step)
        {
            if (!m_HasBox) return false;
            Vector3 centreNow = transform.position + m_BoxOffset;
            Vector3 centreNext = centreNow + step;

            CorePlayerManager local = NetworkPlayers.Local;
            bool checkedLocal = false;
            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (player == null) continue;
                if (player == local) checkedLocal = true;
                if (Blocks(player, centreNow, centreNext)) return true;
            }
            return local != null && !checkedLocal && Blocks(local, centreNow, centreNext);
        }

        private bool Blocks(CorePlayerManager player, Vector3 centreNow, Vector3 centreNext)
        {
            if (!TryGetCapsule(player, out Vector3 a, out Vector3 b, out float radius)) return false;
            float after = SegmentBoxDistance(a, b, centreNext) - radius;
            if (after >= PlayerGap) return false;
            float before = SegmentBoxDistance(a, b, centreNow) - radius;
            return after < before - 0.0001f;
        }

        /// <summary>A live player's capsule (its CharacterController's, in the world): the two centres of its end spheres, and its radius.</summary>
        private static bool TryGetCapsule(CorePlayerManager player, out Vector3 a, out Vector3 b, out float radius)
        {
            Transform t = player.transform;
            var cc = player.GetComponent<CharacterController>();
            if (cc != null && !cc.enabled)
            {
                // Eliminated (or mid-teleport): not solid, nothing to push.
                a = b = Vector3.zero;
                radius = 0f;
                return false;
            }

            Vector3 centre;
            float height;
            if (cc != null)
            {
                Vector3 scale = t.lossyScale;
                radius = cc.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
                height = Mathf.Max(cc.height * Mathf.Abs(scale.y), radius * 2f);
                centre = t.TransformPoint(cc.center);
            }
            else
            {
                radius = 0.28f; // the player's usual capsule
                height = 1.8f;
                centre = t.position + Vector3.up * (height * 0.5f);
            }

            Vector3 half = t.up * (height * 0.5f - radius);
            a = centre + half;
            b = centre - half;
            return true;
        }

        /// <summary>Signed distance from the segment a-b to the door's box with its centre at <paramref name="boxCentre"/> (negative inside).</summary>
        private float SegmentBoxDistance(Vector3 a, Vector3 b, Vector3 boxCentre)
        {
            Vector3 la = ToBox(a, boxCentre);
            Vector3 lb = ToBox(b, boxCentre);

            // Distance to a box is convex along a straight line, so a ternary search finds the closest point.
            float lo = 0f, hi = 1f;
            for (int i = 0; i < 24; i++)
            {
                float m1 = lo + (hi - lo) / 3f;
                float m2 = hi - (hi - lo) / 3f;
                if (PointBoxDistance(Vector3.Lerp(la, lb, m1)) <= PointBoxDistance(Vector3.Lerp(la, lb, m2))) hi = m2;
                else lo = m1;
            }
            return PointBoxDistance(Vector3.Lerp(la, lb, (lo + hi) * 0.5f));
        }

        private Vector3 ToBox(Vector3 p, Vector3 boxCentre)
        {
            Vector3 d = p - boxCentre;
            return new Vector3(Vector3.Dot(d, m_AxisX), Vector3.Dot(d, m_AxisY), Vector3.Dot(d, m_AxisZ));
        }

        private float PointBoxDistance(Vector3 p)
        {
            Vector3 q = new Vector3(Mathf.Abs(p.x) - m_HalfExtents.x, Mathf.Abs(p.y) - m_HalfExtents.y, Mathf.Abs(p.z) - m_HalfExtents.z);
            Vector3 outside = Vector3.Max(q, Vector3.zero);
            float inside = Mathf.Min(Mathf.Max(q.x, Mathf.Max(q.y, q.z)), 0f);
            return outside.magnitude + inside;
        }

        // =====================================================================================
        // Measuring the door and choosing its slide
        // =====================================================================================

        /// <summary>The door's solid box from its mesh (the first MeshFilter in it - the mesh its collider is made from).</summary>
        private bool TryMeasureBox()
        {
            MeshFilter filter = GetComponentInChildren<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return false;

            Transform mesh = filter.transform;
            Bounds local = filter.sharedMesh.bounds;
            Vector3 scale = mesh.lossyScale;
            m_AxisX = mesh.right;
            m_AxisY = mesh.up;
            m_AxisZ = mesh.forward;
            m_HalfExtents = new Vector3(local.extents.x * Mathf.Abs(scale.x), local.extents.y * Mathf.Abs(scale.y), local.extents.z * Mathf.Abs(scale.z));
            m_BoxOffset = mesh.TransformPoint(local.center) - transform.position;
            return true;
        }

        private Vector3 BoxCentre => transform.position + m_BoxOffset;

        private float Width => TryGetPanel(out _, out _, out _, out _, out float width, out _) ? width : 0f;

        /// <summary>
        /// The door as a flat panel standing up: its middle, the horizontal direction along it (<paramref name="across"/>),
        /// its face direction (<paramref name="normal"/>, the box's thinnest side), the vertical direction along it
        /// (<paramref name="along"/>, the box axis nearest to straight up), and its width, height and thickness. Works
        /// whichever way the mesh was turned to stand it up (the zoo's doors are flat slabs turned 90 degrees).
        /// </summary>
        private bool TryGetPanel(out Vector3 centre, out Vector3 across, out Vector3 normal, out Vector3 along, out float width, out float height)
        {
            centre = BoxCentre;
            across = normal = along = Vector3.zero;
            width = height = 0f;
            if (!m_HasBox) return false;

            Vector3[] axes = { m_AxisX, m_AxisY, m_AxisZ };
            float[] half = { m_HalfExtents.x, m_HalfExtents.y, m_HalfExtents.z };

            int thin = 0;
            for (int i = 1; i < 3; i++) if (half[i] < half[thin]) thin = i;
            int up = -1;
            for (int i = 0; i < 3; i++)
            {
                if (i == thin) continue;
                if (up < 0 || Mathf.Abs(axes[i].y) > Mathf.Abs(axes[up].y)) up = i;
            }
            int side = 3 - thin - up;

            normal = axes[thin];
            along = axes[up].y >= 0f ? axes[up] : -axes[up];
            across = axes[side];
            width = half[side] * 2f;
            height = half[up] * 2f;
            return true;
        }

        /// <summary>The slide (a world vector) for a shoji, lab or sewer door (and a double door with no partner).</summary>
        private Vector3 ChooseSlide()
        {
            switch (m_Kind)
            {
                case DoorKind.Shoji: return ChooseShojiSlide();
                case DoorKind.Sewer: return ChooseSewerSlide();
                default: return ChooseSidewaysSlide();
            }
        }

        private Vector3 ChooseSewerSlide()
        {
            if (!TryGetPanel(out _, out _, out _, out Vector3 along, out _, out float height)) return Vector3.zero;
            float distance = height + SewerSinkBelowFloor;
            Debug.Log($"[MapProps] {name}: sinks {distance:0.0} m into the ground.", this);
            return -along * distance;
        }

        /// <summary>A lab door: its whole width along itself, towards whichever side has more room (the user leaves room).</summary>
        private Vector3 ChooseSidewaysSlide()
        {
            if (!TryGetPanel(out Vector3 centre, out Vector3 across, out _, out Vector3 along, out float width, out float height)) return Vector3.zero;

            float clearPlus = EdgeClearance(centre, across, along, width, height);
            float clearMinus = EdgeClearance(centre, -across, along, width, height);
            bool plus = clearPlus >= clearMinus;
            Debug.Log($"[MapProps] {name}: slides {width + SideSlideExtra:0.00} m sideways (room one way {clearPlus:0.0} m, the other {clearMinus:0.0} m).", this);
            return (plus ? across : -across) * (width + SideSlideExtra);
        }

        /// <summary>How far past its edge the door could slide that way, checked in its own plane at three heights.</summary>
        private float EdgeClearance(Vector3 centre, Vector3 direction, Vector3 along, float width, float height)
        {
            float least = float.PositiveInfinity;
            foreach (float h in new[] { -0.35f, 0f, 0.35f })
            {
                Vector3 origin = centre + along * (height * h);
                float hit = Clearance(origin, direction, width * 1.5f);
                least = Mathf.Min(least, hit - width * 0.5f);
            }
            return Mathf.Max(0f, least);
        }

        /// <summary>
        /// A shoji door (unchanged from 2026-11-18): its width along itself, to the right as seen from in front - or the
        /// left if that's clearly freer. The door's mesh is a flat panel: width along its local X, height Y, thickness Z.
        /// </summary>
        private Vector3 ChooseShojiSlide()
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
            float distance = width * ShojiSlideFraction;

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
