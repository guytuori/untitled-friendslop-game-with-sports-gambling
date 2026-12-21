using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// A platform that moves back and forth between two invisible nodes, forever (added 2026-10-28).
    ///
    /// Layout (Assets/Core/Prefabs/MovingPlatform.prefab, made by Friendslop > Challenges > Add Moving Platform):
    ///   Moving Platform      this component; stays put
    ///     Node A             an empty - where the platform's top centre is at one end
    ///     Node B             the other end
    ///     Platform           the part that moves (its origin is the top centre of its model); holds the model
    ///                        (moving_platform.glb by default, set to Regular so it has a normal collider)
    /// Drop the prefab into a challenge (or a map) and move Node A / Node B - the Scene view draws the path and
    /// a ghost of the platform at both ends. Any model works: put it under Platform with its top centre on
    /// Platform's origin. The nodes can be anywhere, so it can go sideways, up and down, or diagonally.
    ///
    /// Optional <see cref="waypoints"/> (added 2026-10-30, for the Rollers) bend the path: A -> waypoint 1 -> ...
    /// -> B and back, at the same speed all the way (e.g. along a floor and up a ramp at each end).
    /// <see cref="Roller"/> builds on this: same movement, plus it spins as it rolls and kills on touch.
    ///
    /// Movement: Node A -> pause -> Node B -> pause -> Node A ..., at <see cref="speed"/> m/s on average,
    /// easing in and out at the ends if <see cref="easeInOut"/> is on. <see cref="phase"/> (0-1) shifts it
    /// along its cycle, so several platforms with the same settings don't move in lockstep.
    ///
    /// One way (<see cref="oneWay"/>, added 2026-11-01 for the tunnel rollers): Node A -> Node B at a steady
    /// speed, then straight back to Node A in one jump and off again (the pause is spent waiting at Node A). Meant
    /// for things that come out of one opening and disappear into another - nothing is created or destroyed, the
    /// same object just starts over, so it costs nothing. Two on one path = the same settings, phases 0.5 apart.
    ///
    /// Everyone sees the same thing: the position is worked out from the network clock (<see cref="SharedClock"/>),
    /// not moved step by step, so nothing is networked and late joiners match too.
    ///
    /// Riding: CoreMovement carries a player standing on a platform along with it (<see cref="FrameDelta"/>).
    /// The platform moves first each frame (<see cref="MovingPlatformRunner"/>), before any player.
    /// Not carried: rotation (platforms don't turn), and a platform moving sideways into a player who isn't
    /// on it doesn't push them.
    ///
    /// Driven from outside (2026-12-21, <see cref="AddDriven"/>): something else moves the part each frame - the ski lift
    /// chairs (<see cref="SkiLift"/>), which also turn - and reports it with <see cref="BeginDrivenMove"/> /
    /// <see cref="EndDrivenMove"/>. Riders are carried by how the point under their feet moved (<see cref="DeltaAt"/>), so a
    /// turning chair takes them round with it.
    /// </summary>
    [DisallowMultipleComponent]
    public class MovingPlatform : MonoBehaviour
    {
        [Tooltip("The part that moves (the Platform child). Its origin is the top centre of its model.")]
        [SerializeField] private Transform platform;

        [Tooltip("One end of the path: where Platform's origin (the top centre) goes.")]
        [SerializeField] private Transform nodeA;

        [Tooltip("The other end of the path.")]
        [SerializeField] private Transform nodeB;

        [Tooltip("Optional points the path passes through between Node A and Node B, in order (leave empty for a straight line).")]
        [SerializeField] private Transform[] waypoints = new Transform[0];

        [Tooltip("Average speed between the nodes, in meters per second.")]
        [Min(0.1f)]
        [SerializeField] private float speed = 3f;

        [Tooltip("Seconds it waits at each end before heading back.")]
        [Min(0f)]
        [SerializeField] private float pauseSeconds = 1f;

        [Tooltip("Where in its cycle it starts (0-1): 0 = just arrived at Node A, 0.5 = just arrived at Node B (with equal pauses). Use different values so platforms don't all move together.")]
        [Range(0f, 1f)]
        [SerializeField] private float phase;

        [Tooltip("Slow down into each end and speed up out of it, instead of stopping dead.")]
        [SerializeField] private bool easeInOut = true;

        [Tooltip("One way: Node A -> Node B, then jump straight back to Node A and go again (e.g. rollers coming out of a tunnel and into another). The pause is spent at Node A.")]
        [SerializeField] private bool oneWay;

        private static readonly List<MovingPlatform> s_Active = new List<MovingPlatform>();
        private bool m_Snap = true;

        // Driven from outside (SkiLift): the part's pose before and after this frame's move.
        private bool m_Driven;
        private Matrix4x4 m_PoseBefore = Matrix4x4.identity;
        private Matrix4x4 m_FrameMotion = Matrix4x4.identity; // after * inverse(before); identity = no turn
        private bool m_FrameTurned;

        /// <summary>Every enabled platform.</summary>
        public static IReadOnlyList<MovingPlatform> Active => s_Active;

        /// <summary>How far Platform moved this frame (world space). A player standing on it moves the same.</summary>
        public Vector3 FrameDelta { get; private set; }

        /// <summary>Platform's velocity this frame (world space, m/s).</summary>
        public Vector3 Velocity { get; private set; }

        public Transform PlatformTransform => platform;
        public Transform NodeA => nodeA;
        public Transform NodeB => nodeB;
        public IReadOnlyList<Transform> Waypoints => waypoints;

        /// <summary>How far along the path (from Node A, meters) Platform was put this frame.</summary>
        public float DistanceAlongPath { get; private set; }

        /// <summary>Seconds for one full cycle: A -> B -> A, both pauses included (one way: A -> B plus one pause).</summary>
        public float CycleSeconds => oneWay ? TravelSeconds + pauseSeconds : 2f * (TravelSeconds + pauseSeconds);

        /// <summary>Goes A -> B, then starts over at A.</summary>
        public bool OneWay => oneWay;

        private float TravelSeconds => PathLength / Mathf.Max(0.1f, speed);

        private readonly List<Vector3> m_Path = new List<Vector3>();

        /// <summary>The path's points in world space: Node A, the waypoints, Node B (empty if a node is missing).</summary>
        private List<Vector3> Path()
        {
            m_Path.Clear();
            if (nodeA == null || nodeB == null) return m_Path;
            m_Path.Add(nodeA.position);
            if (waypoints != null)
            {
                foreach (Transform point in waypoints)
                {
                    if (point != null) m_Path.Add(point.position);
                }
            }
            m_Path.Add(nodeB.position);
            return m_Path;
        }

        /// <summary>The path's length in meters (A -> waypoints -> B).</summary>
        public float PathLength
        {
            get
            {
                List<Vector3> path = Path();
                float length = 0f;
                for (int i = 1; i < path.Count; i++) length += Vector3.Distance(path[i - 1], path[i]);
                return length;
            }
        }

        /// <summary>The point <paramref name="distance"/> meters along the path from Node A.</summary>
        public Vector3 PointAlongPath(float distance)
        {
            List<Vector3> path = Path();
            if (path.Count == 0) return platform != null ? platform.position : transform.position;
            for (int i = 1; i < path.Count; i++)
            {
                float segment = Vector3.Distance(path[i - 1], path[i]);
                if (distance <= segment || i == path.Count - 1)
                {
                    return segment > 0f ? Vector3.Lerp(path[i - 1], path[i], Mathf.Clamp01(distance / segment)) : path[i];
                }
                distance -= segment;
            }
            return path[path.Count - 1];
        }

        /// <summary>Sets everything up (the Moving Platform / Roller builders and challenge builders use this).</summary>
        public void Configure(Transform movingPart, Transform a, Transform b, float metersPerSecond, float pause, float cyclePhase, bool ease = true,
            Transform[] pathWaypoints = null, bool oneWayLoop = false)
        {
            oneWay = oneWayLoop;
            platform = movingPart;
            nodeA = a;
            nodeB = b;
            waypoints = pathWaypoints ?? new Transform[0];
            speed = Mathf.Max(0.1f, metersPerSecond);
            pauseSeconds = Mathf.Max(0f, pause);
            phase = Mathf.Repeat(cyclePhase, 1f);
            easeInOut = ease;
        }

        /// <summary>
        /// Makes <paramref name="movingPart"/> a platform that something else moves (a ski lift chair): riders are carried with
        /// it, nothing here moves it. Gives it a kinematic Rigidbody like any platform. Call <see cref="BeginDrivenMove"/> and
        /// <see cref="EndDrivenMove"/> around each frame's move, before the players move (DefaultExecutionOrder below -200).
        /// </summary>
        public static MovingPlatform AddDriven(Transform movingPart)
        {
            MovingPlatform mover = movingPart.GetComponent<MovingPlatform>();
            if (mover == null) mover = movingPart.gameObject.AddComponent<MovingPlatform>();
            mover.m_Driven = true;
            mover.platform = movingPart;
            if (!movingPart.TryGetComponent(out Rigidbody body)) body = movingPart.gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;
            mover.m_Snap = true;
            return mover;
        }

        /// <summary>Driven platforms: call just before moving the part this frame.</summary>
        public void BeginDrivenMove()
        {
            if (platform != null) m_PoseBefore = platform.localToWorldMatrix;
        }

        /// <summary>Driven platforms: call just after moving it. <paramref name="snap"/>: it jumped into place (nothing to carry).</summary>
        public void EndDrivenMove(float deltaTime, bool snap = false)
        {
            if (platform == null) return;
            if (snap || m_Snap)
            {
                m_Snap = false;
                FrameDelta = Vector3.zero;
                Velocity = Vector3.zero;
                m_FrameMotion = Matrix4x4.identity;
                m_FrameTurned = false;
                return;
            }
            FrameDelta = platform.position - (Vector3)m_PoseBefore.GetColumn(3);
            Velocity = deltaTime > 0f ? FrameDelta / deltaTime : Vector3.zero;
            m_FrameMotion = platform.localToWorldMatrix * m_PoseBefore.inverse;
            m_FrameTurned = true;
        }

        /// <summary>
        /// How far the platform moved the point <paramref name="worldPoint"/> this frame - <see cref="FrameDelta"/> for platforms
        /// that only slide; for a driven one that turned, the movement of that very point (a rider's feet).
        /// </summary>
        public Vector3 DeltaAt(Vector3 worldPoint)
        {
            if (!m_FrameTurned) return FrameDelta;
            Vector3 moved = m_FrameMotion.MultiplyPoint3x4(worldPoint) - worldPoint;
            return float.IsNaN(moved.x) || float.IsNaN(moved.y) || float.IsNaN(moved.z) ? FrameDelta : moved;
        }

        private void Awake()
        {
            // A moving collider wants a kinematic Rigidbody (otherwise PhysX treats it as static scenery being
            // teleported every frame).
            if (platform != null)
            {
                if (!platform.TryGetComponent(out Rigidbody body)) body = platform.gameObject.AddComponent<Rigidbody>();
                body.isKinematic = true;
                body.useGravity = false;
                body.interpolation = RigidbodyInterpolation.None;
            }
        }

        private void OnEnable()
        {
            s_Active.Add(this);
            m_Snap = true;
            MovingPlatformRunner.Ensure();
        }

        private void OnDisable()
        {
            s_Active.Remove(this);
            FrameDelta = Vector3.zero;
            Velocity = Vector3.zero;
        }

        /// <summary>0 at Node A .. 1 at Node B, at time <paramref name="time"/> (seconds on the shared clock).</summary>
        public float ProgressAt(double time)
        {
            float travel = TravelSeconds;
            float cycle = oneWay ? travel + pauseSeconds : 2f * (travel + pauseSeconds);
            if (cycle <= 0f) return 0f;

            double cycles = time / cycle + phase;
            float u = (float)((cycles - Math.Floor(cycles)) * cycle); // seconds into this cycle

            float s;
            if (oneWay)
            {
                s = u < pauseSeconds ? 0f : Mathf.Clamp01((u - pauseSeconds) / Mathf.Max(0.0001f, travel)); // waiting at A, then A -> B
                return easeInOut ? s * s * (3f - 2f * s) : s;
            }
            if (u < pauseSeconds) s = 0f;                                             // waiting at A
            else if (u < pauseSeconds + travel) s = (u - pauseSeconds) / travel;      // A -> B
            else if (u < 2f * pauseSeconds + travel) s = 1f;                         // waiting at B
            else s = 1f - (u - 2f * pauseSeconds - travel) / Mathf.Max(0.0001f, travel); // B -> A

            s = Mathf.Clamp01(s);
            return easeInOut ? s * s * (3f - 2f * s) : s;
        }

        /// <summary>Moves Platform to where it is at <paramref name="time"/>.</summary>
        internal void Step(double time, float deltaTime)
        {
            if (m_Driven) return; // moved (and its motion reported) by whatever drives it
            if (platform == null || nodeA == null || nodeB == null)
            {
                FrameDelta = Vector3.zero;
                Velocity = Vector3.zero;
                return;
            }

            Vector3 before = platform.position;
            float previousDistance = DistanceAlongPath;
            DistanceAlongPath = ProgressAt(time) * PathLength;
            platform.position = PointAlongPath(DistanceAlongPath);

            // One way: back at the start is a jump, not movement (nothing to carry, no speed).
            if (oneWay && DistanceAlongPath < previousDistance - 0.001f) m_Snap = true;

            if (m_Snap)
            {
                m_Snap = false; // the first placement is a jump into position, not movement to carry riders with
                FrameDelta = Vector3.zero;
                Velocity = Vector3.zero;
                return;
            }
            FrameDelta = platform.position - before;
            Velocity = deltaTime > 0f ? FrameDelta / deltaTime : Vector3.zero;
        }

        internal static void StepAll(double time, float deltaTime)
        {
            if (s_Active.Count == 0) return;
            for (int i = 0; i < s_Active.Count; i++) s_Active[i].Step(time, deltaTime);
            Physics.SyncTransforms(); // so this frame's ground checks see the platforms where they now are
        }

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            if (nodeA == null || nodeB == null) return;

            Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.9f);
            List<Vector3> path = Path();
            for (int i = 1; i < path.Count; i++) Gizmos.DrawLine(path[i - 1], path[i]);
            for (int i = 1; i < path.Count - 1; i++) Gizmos.DrawWireSphere(path[i], 0.2f);
            Gizmos.DrawSphere(nodeA.position, 0.25f);
            Gizmos.DrawSphere(nodeB.position, 0.25f);

            // A ghost of the platform at each end.
            if (platform == null) return;
            Renderer[] renderers = platform.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return;
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            Vector3 offset = bounds.center - platform.position;

            Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.35f);
            Gizmos.DrawWireCube(nodeA.position + offset, bounds.size);
            Gizmos.DrawWireCube(nodeB.position + offset, bounds.size);
        }

        private void OnDrawGizmosSelected()
        {
            if (nodeA == null || nodeB == null) return;
            UnityEditor.Handles.Label(nodeA.position + Vector3.up * 0.6f, "A");
            UnityEditor.Handles.Label(nodeB.position + Vector3.up * 0.6f, "B");
        }
#endif
    }

    /// <summary>
    /// Moves every <see cref="MovingPlatform"/> once a frame, before anything else runs (so players standing on
    /// them are carried by this frame's movement). Made on demand, hidden.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    [AddComponentMenu("")]
    public class MovingPlatformRunner : MonoBehaviour
    {
        private static MovingPlatformRunner s_Instance;

        internal static void Ensure()
        {
            if (s_Instance != null || !Application.isPlaying) return;
            var go = new GameObject("[Moving Platforms]") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<MovingPlatformRunner>();
        }

        private void Update()
        {
            if (MovingPlatform.Active.Count == 0) return;
            MovingPlatform.StepAll(SharedClock.Now, Time.deltaTime);
        }
    }

    /// <summary>
    /// A clock every machine agrees on (to within the network delay): Fusion's simulation time once a session
    /// is running, smoothed so it advances evenly every frame; this machine's own time before that.
    /// </summary>
    public static class SharedClock
    {
        private static double s_Offset;
        private static bool s_Synced;
        private static int s_Frame = -1;

        /// <summary>Seconds on the shared clock.</summary>
        public static double Now
        {
            get
            {
                Refresh();
                return Time.timeAsDouble + s_Offset;
            }
        }

        private static void Refresh()
        {
            if (s_Frame == Time.frameCount) return;
            s_Frame = Time.frameCount;

            NetworkRunner runner = NetworkPlayers.Runner;
            if (runner == null || !runner.IsRunning) return; // keep whatever offset we had

            double target = runner.SimulationTime - Time.timeAsDouble;
            if (!s_Synced || Math.Abs(target - s_Offset) > 0.5)
            {
                s_Offset = target; // first sync, or a big jump (new session): snap
                s_Synced = true;
            }
            else
            {
                // SimulationTime moves in ticks; ease towards it so platforms glide instead of stepping.
                s_Offset += (target - s_Offset) * Math.Min(1.0, Time.unscaledDeltaTime * 2.0);
            }
        }
    }
}
