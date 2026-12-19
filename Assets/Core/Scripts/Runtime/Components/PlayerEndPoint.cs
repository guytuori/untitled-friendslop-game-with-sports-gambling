using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The end of a map. A player who touches it is asked "End Round Early?" (2026-12-17, InGameMenu - with the bonus they'd
    /// get); Yes finishes them for the round (see RoundTimer - bonus points for the time left on the bonus timer, then they
    /// fade out and can't wager any more), No lets them carry on, and they're only asked again once they've stepped away
    /// and come back. (It used to finish them on touch.) In practice it still reports straight away (PracticeMode).
    ///
    /// Set-up needs nothing by hand: any object named "player_end_point..." or "end_flag..." gets this component at runtime - see
    /// <see cref="SetUpAll"/>, called by MatchLayout when it builds the map and by RoundTimer for maps placed directly in a
    /// scene. It can also be added through Friendslop > Set Object Property > Player End Point, or by hand.
    ///
    /// Two kinds:
    ///   - THE END FLAG (2026-12-17, Assets/Maps/end_flag.glb - children "pole" and "flag"; placed in the map prefabs by
    ///     Friendslop > Maps > Replace End Points With Flags, standing on the floor, turned to face the spawn point). The pole
    ///     is solid (a box collider), and touching the pole - anywhere from the floor to its top, with some reach round it -
    ///     or the pennant counts. Its "tile" (for <see cref="TileBounds"/> / <see cref="Center"/>) is the old 1.6 m disc's
    ///     box round the pole's foot, so the Teleporter and spawn facing work as before.
    ///   - The old tile (player_end_point.glb, a floating disc): an invisible trigger box over its footprint, reaching
    ///     <see cref="triggerHeight"/> above it, and a solid collider if it has none.
    /// Only the LOCAL player's own touch is reported (every machine simulates every player's collider - same rule as
    /// ChallengeZoneTrigger).
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerEndPoint : MonoBehaviour
    {
        /// <summary>Objects whose name starts with this (ignoring case) become end points automatically.</summary>
        public const string NamePrefix = "player_end_point";

        /// <summary>
        /// The end flag dropped into a map as it comes (end_flag.glb, keeping its own name - Airship, 2026-12-18) counts too.
        /// </summary>
        public const string FlagNamePrefix = "end_flag";

        /// <summary>Whether an object with this name becomes an end point (<see cref="NamePrefix"/> or <see cref="FlagNamePrefix"/>).</summary>
        public static bool IsEndPointName(string objectName) =>
            !string.IsNullOrEmpty(objectName) &&
            (objectName.StartsWith(NamePrefix, System.StringComparison.OrdinalIgnoreCase) ||
             objectName.StartsWith(FlagNamePrefix, System.StringComparison.OrdinalIgnoreCase));

        /// <summary>The end flag's pole and pennant (child names in end_flag.glb).</summary>
        public const string PoleName = "pole";
        public const string PennantName = "flag";

        /// <summary>End flag: how far round the pole a touch counts (metres, each side, beyond the pole itself).</summary>
        public const float PoleReach = 0.45f;

        /// <summary>End flag: how far round the pennant a touch counts (metres).</summary>
        public const float PennantReach = 0.2f;

        /// <summary>Seconds out of the end point's trigger that count as having stepped away (so the question comes again).</summary>
        public const float SteppedAwaySeconds = 0.3f;

        private const float PracticeRetrySeconds = 0.5f;

        [Tooltip("Old tile: how far above the tile the trigger reaches, in meters.")]
        [SerializeField] private float triggerHeight = 3f;

        [Tooltip("Old tile: how far below the tile's top the trigger starts, in meters.")]
        [SerializeField] private float triggerDepth = 0.5f;

        private bool m_Built;
        private Vector3 m_Center;
        private Bounds m_TileBounds;

        // This machine's player touching it (PlayerEndPointTrigger).
        private float m_LastTouchTime = float.NegativeInfinity;
        private float m_LastReportTime = float.NegativeInfinity;
        private bool m_Asked;

        /// <summary>Every end point in the loaded scenes.</summary>
        public static System.Collections.Generic.IReadOnlyList<PlayerEndPoint> All => s_All;

        /// <summary>The tile's box (world space) - for the end flag, the old disc's box round the pole's foot.</summary>
        public Bounds TileBounds => m_Built ? m_TileBounds : new Bounds(transform.position, new Vector3(2f, 0.2f, 2f));

        private static readonly System.Collections.Generic.List<PlayerEndPoint> s_All = new System.Collections.Generic.List<PlayerEndPoint>();

        /// <summary>The middle of the end point's tile (world space) - for the end flag, 1 m up the pole.</summary>
        public Vector3 Center => m_Built ? m_Center : transform.position;

        /// <summary>
        /// The end point nearest to <paramref name="from"/> (its tile's middle) - what players are turned to face
        /// when they spawn at a spawn point. False if the scene has none.
        /// </summary>
        public static bool TryGetNearest(Vector3 from, out Vector3 point)
        {
            point = default;
            float best = float.MaxValue;
            foreach (PlayerEndPoint endPoint in s_All)
            {
                if (endPoint == null) continue;
                Vector3 c = endPoint.Center;
                float d = (c - from).sqrMagnitude;
                if (d < best) { best = d; point = c; }
            }
            return best < float.MaxValue;
        }

        /// <summary>Adds a PlayerEndPoint to every "player_end_point..." object under <paramref name="root"/> that doesn't have one.</summary>
        public static int SetUpAll(Transform root)
        {
            if (root == null) return 0;

            int added = 0;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (!IsEndPointName(t.name)) continue;
                if (t.GetComponentInParent<PlayerEndPoint>(true) != null) continue; // already part of one
                t.gameObject.AddComponent<PlayerEndPoint>();
                added++;
            }
            return added;
        }

        /// <summary><see cref="SetUpAll"/> for every root object of every loaded scene.</summary>
        public static void SetUpAllInLoadedScenes()
        {
            for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects()) SetUpAll(root.transform);
            }
        }

        private void Awake()
        {
            s_All.Add(this);
            Build();
        }

        private void OnDestroy()
        {
            s_All.Remove(this);
        }

        private void Build()
        {
            if (m_Built) return;
            m_Built = true;

            Transform pole = FindChild(PoleName);
            if (pole != null)
            {
                BuildFlag(pole, FindChild(PennantName));
                return;
            }

            // Solid enough to stand on, if the tile came in without any collision.
            if (GetComponent<Collider>() == null && TryGetComponent(out MeshFilter meshFilter) && meshFilter.sharedMesh != null)
            {
                gameObject.AddComponent<MeshCollider>().sharedMesh = meshFilter.sharedMesh;
            }

            Bounds bounds;
            if (!TryGetRendererBounds(out bounds))
            {
                bounds = new Bounds(transform.position, new Vector3(2f, 0.2f, 2f));
            }

            float bottom = bounds.max.y - triggerDepth;
            float top = bounds.max.y + triggerHeight;
            var center = new Vector3(bounds.center.x, (bottom + top) * 0.5f, bounds.center.z);
            var size = new Vector3(Mathf.Max(bounds.size.x, 0.5f), top - bottom, Mathf.Max(bounds.size.z, 0.5f));

            var triggerObject = new GameObject("PlayerEndPointTrigger");
            triggerObject.transform.SetParent(transform, false);
            triggerObject.transform.SetPositionAndRotation(center, Quaternion.identity);
            triggerObject.layer = gameObject.layer;

            Vector3 lossy = triggerObject.transform.lossyScale;
            var box = triggerObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(size.x / Mathf.Max(0.0001f, Mathf.Abs(lossy.x)),
                                   size.y / Mathf.Max(0.0001f, Mathf.Abs(lossy.y)),
                                   size.z / Mathf.Max(0.0001f, Mathf.Abs(lossy.z)));

            triggerObject.AddComponent<PlayerEndPointTrigger>();
            m_Center = bounds.center;
            m_TileBounds = bounds;
        }

        /// <summary>
        /// The end flag: a solid pole, a trigger round the pole (floor to top, <see cref="PoleReach"/> round it) and one
        /// round the pennant. Both triggers turn with the flag (they're built in its pieces' own space).
        /// </summary>
        private void BuildFlag(Transform pole, Transform pennant)
        {
            Bounds poleLocal = LocalMeshBounds(pole, new Bounds(new Vector3(0f, 2.5f, 0f), new Vector3(0.22f, 5f, 0.22f)));

            // Solid pole, from the floor up (the stake's point below the floor isn't part of it).
            float floorLocal = Mathf.Max(poleLocal.min.y, 0f);
            var solid = pole.gameObject.AddComponent<BoxCollider>();
            solid.center = new Vector3(poleLocal.center.x, (floorLocal + poleLocal.max.y) * 0.5f, poleLocal.center.z);
            solid.size = new Vector3(poleLocal.size.x, poleLocal.max.y - floorLocal, poleLocal.size.z);

            // Reach round the pole, from half a metre below the floor (a player standing right at it) to the top.
            Vector3 poleScale = pole.lossyScale;
            float reachX = PoleReach / Mathf.Max(0.0001f, Mathf.Abs(poleScale.x));
            float reachZ = PoleReach / Mathf.Max(0.0001f, Mathf.Abs(poleScale.z));
            float below = 0.5f / Mathf.Max(0.0001f, Mathf.Abs(poleScale.y));
            AddTrigger(pole, new Vector3(poleLocal.center.x, (floorLocal - below + poleLocal.max.y) * 0.5f, poleLocal.center.z),
                       new Vector3(poleLocal.size.x + 2f * reachX, poleLocal.max.y - floorLocal + below, poleLocal.size.z + 2f * reachZ));

            if (pennant != null && TryLocalMeshBounds(pennant, out Bounds pennantLocal))
            {
                Vector3 s = pennant.lossyScale;
                Vector3 pad = new Vector3(2f * PennantReach / Mathf.Max(0.0001f, Mathf.Abs(s.x)),
                                          2f * PennantReach / Mathf.Max(0.0001f, Mathf.Abs(s.y)),
                                          2f * PennantReach / Mathf.Max(0.0001f, Mathf.Abs(s.z)));
                AddTrigger(pennant, pennantLocal.center, pennantLocal.size + pad);
            }

            // The "tile": the old 1.6 m disc's box, 1 m up the pole (where the disc floated) - for the Teleporter, the spawn
            // facing and the intro flyover, which all worked off that.
            Vector3 foot = transform.position;
            m_Center = foot + Vector3.up;
            m_TileBounds = new Bounds(m_Center, new Vector3(1.6f, 0.32f, 1.6f));
        }

        private void AddTrigger(Transform parent, Vector3 localCenter, Vector3 localSize)
        {
            var triggerObject = new GameObject("PlayerEndPointTrigger");
            triggerObject.transform.SetParent(parent, false);
            triggerObject.layer = gameObject.layer;
            var box = triggerObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = localCenter;
            box.size = localSize;
            triggerObject.AddComponent<PlayerEndPointTrigger>();
        }

        private Transform FindChild(string childName)
        {
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (t != transform && string.Equals(t.name, childName, System.StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        private static Bounds LocalMeshBounds(Transform t, Bounds fallback) => TryLocalMeshBounds(t, out Bounds b) ? b : fallback;

        private static bool TryLocalMeshBounds(Transform t, out Bounds bounds)
        {
            bounds = default;
            if (t == null || !t.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) return false;
            bounds = filter.sharedMesh.bounds;
            return true;
        }

        private bool TryGetRendererBounds(out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            return any;
        }

        /// <summary>
        /// Called by its triggers on the touching player's own machine, every physics step they're in one. In a round: ask
        /// "End Round Early?" once (InGameMenu), and again only after they've been out of it for
        /// <see cref="SteppedAwaySeconds"/>. In practice: report straight away (every half second while in it, as before).
        /// </summary>
        internal void LocalPlayerTouching()
        {
            float now = Time.time;
            if (now - m_LastTouchTime > SteppedAwaySeconds) m_Asked = false; // stepped away and came back
            m_LastTouchTime = now;

            RoundTimer round = RoundTimer.Instance;
            if (round == null)
            {
                if (now - m_LastReportTime >= PracticeRetrySeconds)
                {
                    m_LastReportTime = now;
                    Debug.LogWarning("[PlayerEndPoint] Reached the end point, but there's no RoundTimer in this scene.", this);
                }
                return;
            }
            if (!round.IsPlaying || round.LocalPlayerFinished) return;

            if (PracticeMode.IsActive)
            {
                if (now - m_LastReportTime < PracticeRetrySeconds) return;
                m_LastReportTime = now;
                round.ReportLocalPlayerFinished(); // Practice Map: nothing; Practice Challenges: "Retry Challenge?"
                return;
            }

            if (m_Asked) return;
            // Not while the Esc menu, a settings screen or the chat is up - it's asked as soon as that closes, if they're
            // still touching it.
            if (InGameMenu.TryAskEndRoundEarly()) m_Asked = true;
        }
    }
}
