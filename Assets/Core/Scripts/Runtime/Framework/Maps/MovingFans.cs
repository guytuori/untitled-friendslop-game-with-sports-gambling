using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// A bank of fans that slides back and forth (2026-12-25, Challenge 16.38 "Hang On": the wind sweeps along the challenge and
    /// blows off anyone who isn't hanging on to a climbing wall when it passes - wind doesn't move a climbing player, see
    /// <see cref="Fan"/>).
    ///
    /// Put it on the challenge's root. All the fans directly under it (named fan, fan (1), ... - or just the ones in
    /// <see cref="fans"/>) move together, keeping their places next to each other. They start where they're placed, slide along
    /// <see cref="direction"/> until the bank has covered <see cref="pathLength"/> meters from end to end (its own width
    /// included, so adding fans to the bank needs no other change), and slide back. The wind goes with them.
    ///
    /// Everyone sees the same: the position is worked out from the shared network clock (<see cref="SharedClock"/>), like the
    /// moving platforms and the bouncing spikes. Nothing is sent.
    /// </summary>
    [DefaultExecutionOrder(-195)] // with the moving platforms (-200): before the players move and feel the wind
    public class MovingFans : MonoBehaviour
    {
        [Tooltip("How fast the fans slide, in meters per second. (Players run at 9; the bouncing spikes in 16.35 drift at 12, and this started as 75% of that.)")]
        [Min(0f)]
        [SerializeField] private float speed = 9f;

        [Tooltip("Which way they set off from where they're placed, in this object's space.")]
        [SerializeField] private Vector3 direction = Vector3.forward;

        [Tooltip("How much ground the bank covers from end to end, in meters, counting its own width. 32 = the whole length of a 16x16 challenge.")]
        [Min(0f)]
        [SerializeField] private float pathLength = 32f;

        [Tooltip("Seconds to stop at each end before turning back.")]
        [Min(0f)]
        [SerializeField] private float pauseSeconds;

        [Tooltip("The fans to move. Empty = every object directly under this one whose name starts with \"fan\".")]
        [SerializeField] private List<Transform> fans = new List<Transform>();

        public float Speed { get => speed; set => speed = Mathf.Max(0f, value); }

        private readonly List<Transform> m_Fans = new List<Transform>();
        private readonly List<Vector3> m_Home = new List<Vector3>(); // where each was placed (local)
        private Vector3 m_Direction;
        private float m_Travel; // how far each fan goes from its place, in meters

        private void Start()
        {
            FindFans(m_Fans);
            m_Direction = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
            m_Travel = Mathf.Max(0f, pathLength - BankWidth(m_Fans, m_Direction, out _));

            foreach (Transform fan in m_Fans)
            {
                m_Home.Add(fan.localPosition);

                // It moves, so its collider wants a kinematic Rigidbody (like the moving platforms).
                if (!fan.TryGetComponent(out Rigidbody body)) body = fan.gameObject.AddComponent<Rigidbody>();
                body.isKinematic = true;
                body.useGravity = false;
            }

            if (m_Fans.Count == 0) Debug.LogWarning($"[MovingFans] '{name}' has no fans directly under it to move.", this);
            else Debug.Log($"[MovingFans] '{name}': {m_Fans.Count} fan(s) sliding {m_Travel:0.#} m each way at {speed:0.##} m/s.", this);
        }

        private void Update()
        {
            Vector3 offset = m_Direction * OffsetAt(SharedClock.Now, m_Travel, speed, pauseSeconds);
            for (int i = 0; i < m_Fans.Count; i++)
            {
                if (m_Fans[i] != null) m_Fans[i].localPosition = m_Home[i] + offset;
            }
        }

        /// <summary>How far from its place the bank is at <paramref name="time"/>: out at a steady speed, a pause, back, a pause.</summary>
        internal static float OffsetAt(double time, float travel, float speed, float pause)
        {
            if (travel <= 0f || speed <= 0f) return 0f;
            double leg = travel / speed;
            double half = leg + Math.Max(0f, pause);
            double t = time % (half * 2.0);
            if (t < 0.0) t += half * 2.0;
            bool back = t >= half;
            if (back) t -= half;
            float k = (float)Math.Min(1.0, t / leg);
            return travel * (back ? 1f - k : k);
        }

        private void FindFans(List<Transform> found)
        {
            found.Clear();
            foreach (Transform fan in fans)
            {
                if (fan != null && !found.Contains(fan)) found.Add(fan);
            }
            if (found.Count > 0) return;
            foreach (Transform child in transform)
            {
                if (Fan.IsFanName(child.name)) found.Add(child);
            }
        }

        /// <summary>The bank's size along <paramref name="along"/> (this object's space), from the fans' meshes; <paramref name="box"/> is all of it.</summary>
        private float BankWidth(List<Transform> bank, Vector3 along, out Bounds box)
        {
            box = default;
            bool any = false;
            float min = float.MaxValue, max = float.MinValue;
            foreach (Transform fan in bank)
            {
                foreach (MeshFilter filter in fan.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (filter.sharedMesh == null) continue;
                    Bounds b = filter.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                        Vector3 p = transform.InverseTransformPoint(filter.transform.TransformPoint(corner));
                        float d = Vector3.Dot(p, along);
                        min = Mathf.Min(min, d);
                        max = Mathf.Max(max, d);
                        if (!any) { box = new Bounds(p, Vector3.zero); any = true; }
                        else box.Encapsulate(p);
                    }
                }
            }
            return any ? max - min : 0f;
        }

        private void OnDrawGizmosSelected()
        {
            if (Application.isPlaying) return;
            var bank = new List<Transform>();
            FindFans(bank);
            if (bank.Count == 0) return;
            Vector3 along = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
            float travel = Mathf.Max(0f, pathLength - BankWidth(bank, along, out Bounds box));

            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.9f);
            Gizmos.DrawWireCube(box.center, box.size);
            Gizmos.DrawWireCube(box.center + along * travel, box.size);
            Gizmos.DrawLine(box.center, box.center + along * travel);
        }
    }
}
