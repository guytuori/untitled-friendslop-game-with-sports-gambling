using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Spikes that drift around inside a wall like a DVD screen saver (2026-12-11, Challenge 16.35). Put on the
    /// challenge's root; each spike is a spikes.glb placed by hand (pointing out of the wall) and listed in
    /// <see cref="spikes"/> - or, with the list empty, every direct child whose name starts with "spikes".
    ///
    /// DRIFTING: each spike slides across the plane at right angles to its points, inside <see cref="areaMin"/> -
    /// <see cref="areaMax"/> (this object's space: the hollow inside the wall), at <see cref="driftSpeed"/>. At an edge it
    /// bounces off, and its angle is nudged by up to <see cref="bounceJitter"/> degrees (never closer than
    /// <see cref="minAngleFromEdge"/> to running along an edge) so the path never settles into a loop. The path is worked
    /// out from the shared network clock (SharedClock) and a seed, so every machine sees the spikes in the same places.
    ///
    /// ATTACKING: like the other spikes (SpikeField), a player in front of one - their body overlapping its face, anywhere
    /// along the <see cref="travel"/> it would fly - sets it off: after <see cref="attackDelay"/> it flies out of the wall
    /// (straight through it, no collision) at <see cref="attackSpeed"/>, then goes back at <see cref="retractSpeed"/>. It
    /// keeps drifting meanwhile (so the path stays in sync), which slants the way back a little.
    ///
    /// Touching a spike kills, every side, whenever (the same kill as the other spikes; each machine checks its own player).
    /// </summary>
    public class BouncingSpikes : MonoBehaviour
    {
        private const float PlayerRadius = 0.28f;
        private const float PlayerHeight = 1.8f;

        [Tooltip("The spikes (spikes.glb placed in the challenge, points out of the wall). Empty = every direct child named spikes...")]
        [SerializeField] private List<Transform> spikes = new List<Transform>();

        [Header("Drifting")]
        [Tooltip("One corner of the space the spikes drift in (this object's space) - the hollow inside the wall.")]
        [SerializeField] private Vector3 areaMin = new Vector3(-30f, 0f, 2f);
        [Tooltip("The opposite corner.")]
        [SerializeField] private Vector3 areaMax = new Vector3(-26f, 14f, 30f);
        [Tooltip("Metres per second.")]
        [SerializeField] private float driftSpeed = 3f;
        [Tooltip("Each bounce turns the path by a random amount up to this many degrees either way.")]
        [Range(0f, 45f)]
        [SerializeField] private float bounceJitter = 12f;
        [Tooltip("The path never gets closer than this (degrees) to running straight along an edge.")]
        [Range(5f, 44f)]
        [SerializeField] private float minAngleFromEdge = 20f;
        [Tooltip("Change for a different path (every machine uses the same one).")]
        [SerializeField] private int seed = 1635;

        [Header("Attacking")]
        [SerializeField] private float attackDelay = SpikeTiming.DownDelay;
        [SerializeField] private float attackSpeed = SpikeTiming.DownAttackSpeed;
        [SerializeField] private float retractSpeed = SpikeTiming.RetractSpeed;
        [SerializeField] private float travel = SpikeTiming.Travel;

        private enum State { Ready, Waiting, Out, Back }

        private class Spike
        {
            public Transform Root;
            public Vector3 HomePosition;   // the root's local position as placed
            public Bounds Body;            // the model's box as placed (this object's space)
            public int Axis;               // which axis (0 x, 1 y, 2 z) the points face along
            public float Sign;             // +1 / -1 along it
            public int U, V;               // the two drift axes
            public float MinU, MaxU, MinV, MaxV; // how far the root can drift (offsets from home)

            // The path: the current segment, starting at SegStart from (SegU, SegV) going (DirU, DirV).
            public uint Rng;
            public double SegStart, SegEnd;
            public float SegU, SegV, DirU, DirV, Angle;
            public int SignU, SignV;
            public uint StartRng;
            public float StartAngle;
            public int StartSignU, StartSignV;

            public Vector2 Drift, PreviousDrift;
            public bool Placed;
            public State State;
            public float GoAt;
            public float Offset, PreviousOffset;
        }

        private readonly List<Spike> m_Spikes = new List<Spike>();

        private void Start()
        {
            if (spikes.Count == 0)
            {
                foreach (Transform child in transform)
                {
                    if (child.name.StartsWith("spikes", System.StringComparison.OrdinalIgnoreCase)
                        && !child.name.StartsWith(SpikeField.UpMarker, System.StringComparison.OrdinalIgnoreCase)
                        && !child.name.StartsWith(SpikeField.DownMarker, System.StringComparison.OrdinalIgnoreCase))
                    {
                        spikes.Add(child);
                    }
                }
            }

            for (int i = 0; i < spikes.Count; i++)
            {
                if (spikes[i] == null) continue;
                Spike spike = Setup(spikes[i], i);
                if (spike != null) m_Spikes.Add(spike);
            }
        }

        private Spike Setup(Transform root, int index)
        {
            if (root.parent != transform)
            {
                Debug.LogWarning($"[BouncingSpikes] '{root.name}' isn't a direct child of '{name}' - skipped.", this);
                return null;
            }
            foreach (Collider c in root.GetComponentsInChildren<Collider>(true)) Destroy(c); // flies through the wall

            var spike = new Spike { Root = root, HomePosition = root.localPosition };

            // The model's box in this object's space.
            bool any = false;
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds b = filter.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = new Vector3((c & 1) == 0 ? b.min.x : b.max.x, (c & 2) == 0 ? b.min.y : b.max.y, (c & 4) == 0 ? b.min.z : b.max.z);
                    Vector3 p = transform.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    if (!any) { spike.Body = new Bounds(p, Vector3.zero); any = true; }
                    else spike.Body.Encapsulate(p);
                }
            }
            if (!any)
            {
                Debug.LogWarning($"[BouncingSpikes] '{root.name}' has no mesh - skipped.", this);
                return null;
            }

            // The points face along the model's +Y (spikes.glb), whichever of this object's axes that is.
            Vector3 up = transform.InverseTransformDirection(root.up);
            Vector3 abs = new Vector3(Mathf.Abs(up.x), Mathf.Abs(up.y), Mathf.Abs(up.z));
            spike.Axis = abs.x >= abs.y && abs.x >= abs.z ? 0 : abs.y >= abs.z ? 1 : 2;
            spike.Sign = up[spike.Axis] >= 0f ? 1f : -1f;
            spike.U = spike.Axis == 0 ? 1 : 0;
            spike.V = spike.Axis == 2 ? 1 : 2;

            Vector3 lo = Vector3.Min(areaMin, areaMax), hi = Vector3.Max(areaMin, areaMax);
            spike.MinU = lo[spike.U] - spike.Body.min[spike.U];
            spike.MaxU = hi[spike.U] - spike.Body.max[spike.U];
            spike.MinV = lo[spike.V] - spike.Body.min[spike.V];
            spike.MaxV = hi[spike.V] - spike.Body.max[spike.V];
            if (spike.MaxU < spike.MinU) spike.MinU = spike.MaxU = 0f; // bigger than the area that way: no drift
            if (spike.MaxV < spike.MinV) spike.MinV = spike.MaxV = 0f;

            // The same start everywhere: from the seed and where it was placed.
            uint rng = Hash((uint)seed, (uint)index, (uint)Mathf.RoundToInt(spike.HomePosition.x * 10f),
                            (uint)Mathf.RoundToInt(spike.HomePosition.y * 10f), (uint)Mathf.RoundToInt(spike.HomePosition.z * 10f));
            spike.StartSignU = (Next(ref rng) & 1) == 0 ? 1 : -1;
            spike.StartSignV = (Next(ref rng) & 1) == 0 ? 1 : -1;
            spike.StartAngle = Mathf.Lerp(30f, 60f, Next01(ref rng));
            spike.StartRng = rng;
            RestartPath(spike);
            return spike;
        }

        // =====================================================================================
        // The path
        // =====================================================================================

        private void RestartPath(Spike spike)
        {
            spike.Rng = spike.StartRng;
            spike.SignU = spike.StartSignU;
            spike.SignV = spike.StartSignV;
            spike.Angle = spike.StartAngle;
            spike.SegStart = 0.0;
            spike.SegU = Mathf.Clamp(0f, spike.MinU, spike.MaxU);
            spike.SegV = Mathf.Clamp(0f, spike.MinV, spike.MaxV);
            PlanSegment(spike);
        }

        /// <summary>From the segment's start, which way and until when (the next edge).</summary>
        private void PlanSegment(Spike spike)
        {
            float rad = spike.Angle * Mathf.Deg2Rad;
            spike.DirU = spike.SignU * Mathf.Cos(rad) * driftSpeed;
            spike.DirV = spike.SignV * Mathf.Sin(rad) * driftSpeed;
            float tu = TimeToEdge(spike.SegU, spike.DirU, spike.MinU, spike.MaxU);
            float tv = TimeToEdge(spike.SegV, spike.DirV, spike.MinV, spike.MaxV);
            float t = Mathf.Max(0.05f, Mathf.Min(tu, tv)); // never a zero-length segment
            spike.SegEnd = spike.SegStart + t;
        }

        private static float TimeToEdge(float p, float v, float min, float max)
        {
            if (max - min < 0.001f || Mathf.Abs(v) < 0.0001f) return float.MaxValue;
            float target = v > 0f ? max : min;
            return Mathf.Max(0f, (target - p) / v);
        }

        /// <summary>Where the spike has drifted to (offsets from home along U and V) at <paramref name="time"/>.</summary>
        private Vector2 DriftAt(Spike spike, double time)
        {
            if (driftSpeed <= 0f) return new Vector2(spike.SegU, spike.SegV);
            if (time < spike.SegStart) RestartPath(spike); // the clock went back (a new session) - start over

            int guard = 0;
            while (time >= spike.SegEnd && guard++ < 100000)
            {
                // Bounce: move to the edge, flip whichever way hit it, nudge the angle.
                float t = (float)(spike.SegEnd - spike.SegStart);
                float u = Mathf.Clamp(spike.SegU + spike.DirU * t, spike.MinU, spike.MaxU);
                float v = Mathf.Clamp(spike.SegV + spike.DirV * t, spike.MinV, spike.MaxV);
                const float eps = 0.01f;
                if ((spike.DirU > 0f && u >= spike.MaxU - eps) || (spike.DirU < 0f && u <= spike.MinU + eps)) spike.SignU = -spike.SignU;
                if ((spike.DirV > 0f && v >= spike.MaxV - eps) || (spike.DirV < 0f && v <= spike.MinV + eps)) spike.SignV = -spike.SignV;
                float jitter = (Next01(ref spike.Rng) * 2f - 1f) * bounceJitter;
                spike.Angle = Mathf.Clamp(spike.Angle + jitter, minAngleFromEdge, 90f - minAngleFromEdge);

                spike.SegStart = spike.SegEnd;
                spike.SegU = u;
                spike.SegV = v;
                PlanSegment(spike);
            }

            float dt = (float)(time - spike.SegStart);
            return new Vector2(Mathf.Clamp(spike.SegU + spike.DirU * dt, spike.MinU, spike.MaxU),
                               Mathf.Clamp(spike.SegV + spike.DirV * dt, spike.MinV, spike.MaxV));
        }

        // =====================================================================================
        // Every frame
        // =====================================================================================

        private void Update()
        {
            if (m_Spikes.Count == 0) return;
            double clock = SharedClock.Now;
            float now = Time.time;

            foreach (Spike spike in m_Spikes)
            {
                spike.PreviousDrift = spike.Drift;
                spike.PreviousOffset = spike.Offset;
                spike.Drift = DriftAt(spike, clock);
                // The first frame, or the clock jumped (joining a session): no sweep from where it was.
                if (!spike.Placed || (spike.Drift - spike.PreviousDrift).sqrMagnitude > 4f) spike.PreviousDrift = spike.Drift;
                spike.Placed = true;

                switch (spike.State)
                {
                    case State.Ready:
                        if (SomeoneInFront(spike))
                        {
                            spike.State = State.Waiting;
                            spike.GoAt = now + attackDelay;
                        }
                        break;
                    case State.Waiting:
                        if (now >= spike.GoAt)
                        {
                            spike.State = State.Out;
                            spike.Offset = Mathf.Min(travel, attackSpeed * (now - spike.GoAt));
                        }
                        break;
                    case State.Out:
                        spike.Offset = Mathf.Min(travel, spike.Offset + attackSpeed * Time.deltaTime);
                        if (spike.Offset >= travel) spike.State = State.Back;
                        break;
                    case State.Back:
                        spike.Offset = Mathf.Max(0f, spike.Offset - retractSpeed * Time.deltaTime);
                        if (spike.Offset <= 0f) spike.State = State.Ready;
                        break;
                }

                Vector3 position = spike.HomePosition;
                position[spike.U] += spike.Drift.x;
                position[spike.V] += spike.Drift.y;
                position[spike.Axis] += spike.Sign * spike.Offset;
                spike.Root.localPosition = position;
            }

            KillLocalPlayerIfTouching();
        }

        /// <summary>The spike's box (this object's space) for a drift and an attack offset.</summary>
        private static Bounds BodyAt(Spike spike, Vector2 drift, float offset)
        {
            Vector3 shift = Vector3.zero;
            shift[spike.U] = drift.x;
            shift[spike.V] = drift.y;
            shift[spike.Axis] = spike.Sign * offset;
            return new Bounds(spike.Body.center + shift, spike.Body.size);
        }

        /// <summary>Any player whose body overlaps the spike's face, anywhere along the way it would fly.</summary>
        private bool SomeoneInFront(Spike spike)
        {
            Bounds zone = BodyAt(spike, spike.Drift, 0f);
            Vector3 reach = Vector3.zero;
            reach[spike.Axis] = spike.Sign * travel;
            zone.Encapsulate(new Bounds(zone.center + reach, zone.size));

            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (player == null) continue;
                if (player.PlayerState != null && player.PlayerState.LifeState == PlayerLifeState.Eliminated) continue;
                Vector3 feet = transform.InverseTransformPoint(player.transform.position);
                var body = new Bounds();
                body.SetMinMax(new Vector3(feet.x - PlayerRadius, feet.y, feet.z - PlayerRadius),
                               new Vector3(feet.x + PlayerRadius, feet.y + PlayerHeight, feet.z + PlayerRadius));
                if (zone.Intersects(body)) return true;
            }
            return false;
        }

        /// <summary>This machine's player touching a spike (anywhere it went this frame) dies.</summary>
        private void KillLocalPlayerIfTouching()
        {
            CorePlayerManager player = NetworkPlayers.Local;
            LocalRespawnTracker tracker = LocalRespawnTracker.Local;
            if (player == null || tracker == null) return;
            if (player.PlayerState != null && player.PlayerState.LifeState == PlayerLifeState.Eliminated) return;

            Vector3 feet = transform.InverseTransformPoint(player.transform.position);
            float bodyLow = feet.y + PlayerRadius, bodyHigh = feet.y + PlayerHeight - PlayerRadius; // the capsule's middle line

            foreach (Spike spike in m_Spikes)
            {
                Bounds swept = BodyAt(spike, spike.PreviousDrift, spike.PreviousOffset);
                swept.Encapsulate(BodyAt(spike, spike.Drift, spike.Offset));

                float dx = Mathf.Max(0f, Mathf.Max(swept.min.x - feet.x, feet.x - swept.max.x));
                float dz = Mathf.Max(0f, Mathf.Max(swept.min.z - feet.z, feet.z - swept.max.z));
                float dy = Mathf.Max(0f, Mathf.Max(swept.min.y - bodyHigh, bodyLow - swept.max.y));
                if (dx * dx + dy * dy + dz * dz < PlayerRadius * PlayerRadius)
                {
                    tracker.KillNow();
                    return;
                }
            }
        }

        // =====================================================================================
        // Random numbers that come out the same on every machine
        // =====================================================================================

        private static uint Hash(params uint[] values)
        {
            uint h = 2166136261u;
            foreach (uint v in values)
            {
                h ^= v;
                h *= 16777619u;
                h ^= h >> 15;
            }
            return h == 0 ? 0x9E3779B9u : h;
        }

        private static uint Next(ref uint state)
        {
            // xorshift32
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        private static float Next01(ref uint state) => (Next(ref state) & 0xFFFFFF) / (float)0x1000000;

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.6f);
            Vector3 lo = Vector3.Min(areaMin, areaMax), hi = Vector3.Max(areaMin, areaMax);
            Gizmos.DrawWireCube((lo + hi) * 0.5f, hi - lo);
        }
#endif
    }
}
