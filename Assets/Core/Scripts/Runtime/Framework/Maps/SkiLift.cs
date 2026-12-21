using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Airship map's ski lift (2026-12-21): chairs (Assets/Maps/ski_lift_chair.glb) going round the lift's cable - the
    /// closed-loop grind rail (airship_grind_rail's "Rail 1 (loop)") - up one side of the mountain and down the other.
    ///
    ///   - <see cref="firstChair"/> is the chair placed in the map (set to Regular, so it's solid and can be stood on). The
    ///     other <see cref="chairCount"/> - 1 are copies of it made when the game starts, spaced evenly round the loop.
    ///   - Each chair hangs from the cable by <see cref="attachPoint"/> (a point on the chair, in its own unscaled space: the
    ///     end of its top bar, resting on top of the cable), and turns as it goes round so the seat always hangs on the
    ///     outside of the loop (the two sides of the cable are only 4 m apart; chairs passing each other never meet).
    ///   - One trip round - up and back down - takes <see cref="loopSeconds"/> (90; 60 was too fast to ride).
    ///   - Over the stations (2026-12-21: the concrete pads at the bottom and the top, <see cref="slowZones"/>) chairs go at
    ///     <see cref="stationSpeed"/> (1/3) of their speed, easing in and out over <see cref="slowEaseMeters"/>, so they're
    ///     easier to get on and off. The trip still takes loopSeconds: they go a little faster in between. Chairs stay evenly
    ///     spaced in time, so they bunch up over the stations (about 14 m apart there instead of 39).
    ///   - Up the right, down the left (as seen facing up the mountain); <see cref="reverse"/> swaps that.
    ///   - Everyone sees the chairs in the same places: they're placed from the shared network clock (SharedClock), like the
    ///     moving platforms, so nothing is networked.
    ///   - Riding: every chair is a driven MovingPlatform, so a player standing on one is carried along - and round the
    ///     turns at the ends (MovingPlatform.DeltaAt).
    /// If <see cref="rail"/> isn't set, the closed-loop rail nearest the first chair is used (so it survives the rail being
    /// re-exported).
    /// </summary>
    [DefaultExecutionOrder(-210)] // before MovingPlatformRunner (-200) and every player: riders are carried by this frame's move
    public class SkiLift : MonoBehaviour
    {
        [Tooltip("The lift's cable: a closed-loop grind rail. Empty = the closed-loop rail nearest the first chair.")]
        [SerializeField] private GrindRail rail;

        [Tooltip("The chair placed in the map. The rest are copies of it.")]
        [SerializeField] private Transform firstChair;

        [Tooltip("How many chairs go round, the first one included - spaced evenly.")]
        [Min(1)]
        [SerializeField] private int chairCount = 24;

        [Tooltip("Seconds for a chair to go all the way round: up, and back down.")]
        [Min(1f)]
        [SerializeField] private float loopSeconds = 90f; // 60 -> 90 (2026-12-21: too fast to ride)

        [Tooltip("Off: up the right side, down the left (facing up the mountain). On: the other way round.")]
        [SerializeField] private bool reverse;

        [Tooltip("The point on the chair (its own space, before its scale) that rests on top of the cable: the end of its top bar.")]
        [SerializeField] private Vector3 attachPoint = new Vector3(-7.7f, 6.9f, 3f);

        [Tooltip("Chairs turn to follow the cable over this many metres, so they swing round the ends smoothly instead of snapping.")]
        [Min(0.1f)]
        [SerializeField] private float turnSmoothing = 3f;

        [Header("Stations")]
        [Tooltip("Where the chairs slow down, in this object's space (the map's - it sits at the map's origin): the boxes the cable passes through over the stations' concrete pads.")]
        [SerializeField] private Bounds[] slowZones =
        {
            new Bounds(new Vector3(-349f, 23f, 413f), new Vector3(14f, 18f, 14f)), // the bottom station's pad (x -356..-342, z 406..420, top y 16)
            new Bounds(new Vector3(-349f, 200f, 25f), new Vector3(14f, 12f, 14f)), // the top station's pad (z 18..32, top y 196)
        };

        [Tooltip("Speed over the stations, as a fraction of the speed elsewhere (1/3 = a third).")]
        [Range(0.05f, 1f)]
        [SerializeField] private float stationSpeed = 1f / 3f;

        [Tooltip("Metres over which chairs ease into and out of the station speed.")]
        [Min(0f)]
        [SerializeField] private float slowEaseMeters = 3f;

        private readonly List<Transform> m_Chairs = new List<Transform>();
        private readonly List<MovingPlatform> m_Movers = new List<MovingPlatform>();
        private bool m_Ready;
        private float m_Direction = 1f;      // +1: along the rail's own order, -1: against it
        private float m_OutwardSign = 1f;    // which side of the travel direction is the outside of the loop
        private Vector3 m_Scale = Vector3.one;

        // Time -> distance round the loop (in the direction the chairs go): m_TimeAt[k] = the fraction of a trip spent getting
        // k * m_Step metres from the start. Uneven because of the slow stations.
        private float[] m_TimeAt;
        private float m_Step = 0.5f;

        public float LoopSeconds { get => loopSeconds; set => loopSeconds = Mathf.Max(1f, value); }

        private void Start() => SetUp();

        private void OnDestroy()
        {
            // The copies are this lift's (the first chair belongs to the map).
            for (int i = 1; i < m_Chairs.Count; i++) if (m_Chairs[i] != null) Destroy(m_Chairs[i].gameObject);
        }

        private void SetUp()
        {
            if (m_Ready) return;
            if (firstChair == null)
            {
                Debug.LogWarning("[SkiLift] No first chair set.", this);
                return;
            }
            if (rail == null) rail = NearestLoop(firstChair.position);
            if (rail == null || !rail.IsLoop || rail.TotalLength <= 1f)
            {
                Debug.LogWarning("[SkiLift] No closed-loop rail (the lift's cable) found - the chairs stay where they are.", this);
                return;
            }

            WorkOutDirections();
            BuildTimetable();
            m_Scale = firstChair.lossyScale;

            m_Chairs.Add(firstChair);
            for (int i = 1; i < chairCount; i++)
            {
                Transform copy = Instantiate(firstChair.gameObject, firstChair.parent).transform;
                copy.name = $"{firstChair.name} ({i + 1})";
                m_Chairs.Add(copy);
            }
            foreach (Transform chair in m_Chairs) m_Movers.Add(MovingPlatform.AddDriven(chair));

            m_Ready = true;
            Place(0f, snap: true);
            Debug.Log($"[SkiLift] {m_Chairs.Count} chairs on '{rail.name}' ({rail.TotalLength:0} m round, {loopSeconds:0.#} s a trip, " +
                      $"{rail.TotalLength / loopSeconds:0.#} m/s).", this);
        }

        private void Update()
        {
            if (m_Ready) Place(Time.deltaTime, snap: false);
        }

        /// <summary>Every chair to where it is now on the shared clock.</summary>
        private void Place(float deltaTime, bool snap)
        {
            if (rail == null) return;
            float length = rail.TotalLength;
            double trips = SharedClock.Now / Mathf.Max(1f, loopSeconds);
            float along = (float)(trips - System.Math.Floor(trips)); // 0-1 round the loop

            for (int i = 0; i < m_Chairs.Count; i++)
            {
                Transform chair = m_Chairs[i];
                if (chair == null) continue;
                float u = Mathf.Repeat(along + i / (float)m_Chairs.Count, 1f);
                float arc = Mathf.Repeat(m_Direction * DistanceAt(u), length);

                rail.Evaluate(arc, out Vector3 top, out _, out _, out _);
                // Turned about the vertical only (it hangs straight down), so its +X - from the grip towards the seat - points out.
                Vector3 outward = Outward(arc);
                Quaternion rotation = Quaternion.Euler(0f, Mathf.Atan2(-outward.z, outward.x) * Mathf.Rad2Deg, 0f);

                m_Movers[i].BeginDrivenMove();
                chair.SetPositionAndRotation(top - rotation * Vector3.Scale(m_Scale, attachPoint), rotation);
                m_Movers[i].EndDrivenMove(deltaTime, snap);
            }
        }

        /// <summary>
        /// Works out how long each stretch of the cable takes, in the direction the chairs go: full speed, the station speed
        /// inside a slow zone, eased between them over slowEaseMeters.
        /// </summary>
        private void BuildTimetable()
        {
            float length = rail.TotalLength;
            int steps = Mathf.Max(8, Mathf.CeilToInt(length / 0.5f));
            m_Step = length / steps;

            var factor = new float[steps];
            int slowSteps = 0;
            for (int k = 0; k < steps; k++)
            {
                rail.Evaluate(Mathf.Repeat(m_Direction * (k + 0.5f) * m_Step, length), out Vector3 point, out _, out _, out _);
                factor[k] = InSlowZone(point) ? stationSpeed : 1f;
                if (factor[k] < 1f) slowSteps++;
            }

            // Ease: average the speed over slowEaseMeters either side (wrapping round the loop).
            int half = Mathf.RoundToInt(slowEaseMeters / m_Step);
            var eased = new float[steps];
            for (int k = 0; k < steps; k++)
            {
                float sum = 0f;
                for (int o = -half; o <= half; o++) sum += factor[((k + o) % steps + steps) % steps];
                eased[k] = sum / (2 * half + 1);
            }

            m_TimeAt = new float[steps + 1];
            for (int k = 0; k < steps; k++) m_TimeAt[k + 1] = m_TimeAt[k] + m_Step / Mathf.Max(0.01f, eased[k]);
            float total = m_TimeAt[steps];
            for (int k = 0; k <= steps; k++) m_TimeAt[k] /= total;

            float slowMetres = slowSteps * m_Step;
            float fullSpeed = total / Mathf.Max(1f, loopSeconds);
            Debug.Log($"[SkiLift] {slowMetres:0} m of cable over the stations at {stationSpeed:0.##}x: {fullSpeed:0.#} m/s between them, " +
                      $"{fullSpeed * stationSpeed:0.#} m/s over them.", this);
        }

        private bool InSlowZone(Vector3 point)
        {
            if (slowZones == null) return false;
            Vector3 local = transform.InverseTransformPoint(point); // the zones move with the map
            foreach (Bounds zone in slowZones) if (zone.size.sqrMagnitude > 0f && zone.Contains(local)) return true;
            return false;
        }

        /// <summary>How far round the loop (metres, in the direction the chairs go) a chair is <paramref name="tripFraction"/> of a trip in.</summary>
        private float DistanceAt(float tripFraction)
        {
            if (m_TimeAt == null || m_TimeAt.Length < 2) return tripFraction * rail.TotalLength;
            int lo = 0, hi = m_TimeAt.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (m_TimeAt[mid] <= tripFraction) lo = mid; else hi = mid;
            }
            float span = m_TimeAt[hi] - m_TimeAt[lo];
            float t = span > 0f ? (tripFraction - m_TimeAt[lo]) / span : 0f;
            return (lo + t) * m_Step;
        }

        /// <summary>The outside of the loop at <paramref name="arc"/> (level), from the cable's direction over turnSmoothing metres.</summary>
        private Vector3 Outward(float arc)
        {
            rail.Evaluate(arc - turnSmoothing, out Vector3 behind, out _, out _, out _);
            rail.Evaluate(arc + turnSmoothing, out Vector3 ahead, out _, out _, out _);
            Vector3 along = ahead - behind;
            along.y = 0f;
            if (along.sqrMagnitude < 0.0001f) return Vector3.right;
            return Vector3.Cross(Vector3.up, along.normalized) * m_OutwardSign;
        }

        /// <summary>
        /// Which way the chairs go round (up the right, facing up the mountain - unless reversed) and which side of the cable
        /// is the outside of the loop.
        /// </summary>
        private void WorkOutDirections()
        {
            float length = rail.TotalLength;
            const int samples = 200;
            var points = new Vector3[samples];
            Vector3 centre = Vector3.zero;
            for (int i = 0; i < samples; i++)
            {
                rail.Evaluate(length * i / samples, out points[i], out _, out _, out _);
                centre += points[i];
            }
            centre /= samples;

            // The outside: Cross(up, the rail's own direction) points away from the middle at most points - or the other side does.
            float outside = 0f, upRight = 0f;
            for (int i = 0; i < samples; i++)
            {
                Vector3 next = points[(i + 1) % samples];
                Vector3 along = next - points[i];
                Vector3 level = new Vector3(along.x, 0f, along.z);
                if (level.sqrMagnitude < 0.0001f) continue;
                Vector3 right = Vector3.Cross(Vector3.up, level.normalized);
                Vector3 fromMiddle = points[i] - centre;
                fromMiddle.y = 0f;
                float side = Vector3.Dot(right, fromMiddle);
                outside += Mathf.Sign(side);
                // Climbing in the rail's own order on the right-hand side (facing the way it goes) = up the right.
                if (along.y > 0.01f) upRight += Mathf.Sign(side);
            }
            m_OutwardSign = outside >= 0f ? 1f : -1f;
            m_Direction = upRight >= 0f ? 1f : -1f;
            if (reverse) m_Direction = -m_Direction;
        }

        private static GrindRail NearestLoop(Vector3 position)
        {
            GrindRail best = null;
            float bestDistance = float.MaxValue;
            foreach (GrindRail candidate in FindObjectsByType<GrindRail>(FindObjectsSortMode.None))
            {
                if (candidate == null || !candidate.IsLoop) continue;
                float arc = candidate.ProjectToArcLength(position, out _);
                candidate.Evaluate(arc, out Vector3 point, out _, out _, out _);
                float distance = Vector3.Distance(point, position);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
            return best;
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            GrindRail cable = rail;
            if (cable == null || !cable.IsLoop || firstChair == null) return;
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.9f);
            float length = cable.TotalLength;
            for (int i = 0; i < chairCount; i++)
            {
                cable.Evaluate(length * i / chairCount, out Vector3 point, out _, out _, out _);
                Gizmos.DrawWireSphere(point, 0.6f);
            }

            // The slow zones over the stations.
            if (slowZones == null) return;
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(1f, 0.6f, 0.2f, 0.9f);
            foreach (Bounds zone in slowZones) Gizmos.DrawWireCube(zone.center, zone.size);
            Gizmos.matrix = Matrix4x4.identity;
        }
#endif
    }
}
