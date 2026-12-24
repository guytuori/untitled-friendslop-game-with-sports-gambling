using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Spellevator's two background effects (2026-12-22), on the map's root:
    ///
    ///   - THE COLUMN: the space elevator's column is a stack of identical pieces (the_spellevator_column1..14, 32 m
    ///     each, from y -32 up to 384). The elevator stays put and the pieces slide down past it at
    ///     <see cref="columnSpeed"/>. A piece whose top has dropped below the cloud line (<see cref="cloudLineY"/>) - so
    ///     it's out of sight under the clouds - goes straight back up onto the top of the stack, making an endless
    ///     column. With 14 pieces of 32 m a piece reappears at about y 416 (the top of the stack moves between 416
    ///     and 448); every piece fewer lowers that by 32 m.
    ///   - THE CLOUDS: the cloud layers (the_spellevator_cloud1, 2, ...) each drift up and down by
    ///     <see cref="cloudDrift"/> (one block) at a slightly different speed, so where they overlap they bubble.
    ///
    /// Positions are in the pieces' parent's space (the map's own space, as the Inspector shows them). Everything is
    /// worked out from the shared network clock (SharedClock), not stepped frame by frame, so every player sees the
    /// column and clouds in the same place and nothing drifts over a long round. Nothing is networked.
    ///
    /// Which objects move: <see cref="columnPieces"/> and <see cref="clouds"/>, or - when a list is left empty - this
    /// object's children whose names contain "column" / "cloud". Moving pieces that have colliders get a kinematic
    /// Rigidbody (if they don't have one), the cheap way to move a collider every frame.
    /// </summary>
    public class SpellevatorMotion : MonoBehaviour
    {
        [Header("Column")]
        [Tooltip("How fast the column slides down, in metres per second (how fast the elevator seems to climb).")]
        [Min(0f)]
        [SerializeField] private float columnSpeed = 12f; // 6 -> 12 (2026-12-22: the user wanted it twice as fast)

        [Tooltip("The cloud line (y, in the map's space). A column piece whose top drops below it goes back up onto the top of the stack.")]
        [SerializeField] private float cloudLineY = 0f;

        [Tooltip("The column's pieces, stacked evenly. Empty = this object's children with \"column\" in their name.")]
        [SerializeField] private Transform[] columnPieces = new Transform[0];

        [Header("Clouds")]
        [Tooltip("How far each cloud layer drifts above and below where it was placed, in metres (2 = one block).")]
        [Min(0f)]
        [SerializeField] private float cloudDrift = 2f;

        [Tooltip("Seconds for the first cloud layer to drift up, down and back.")]
        [Min(0.5f)]
        [SerializeField] private float cloudPeriod = 7f;

        [Tooltip("Each further cloud layer takes this many times as long as the one before (1.3 = 7 s, 9.1 s, 11.8 s...), so they drift in and out of step.")]
        [Min(0.1f)]
        [SerializeField] private float cloudPeriodStep = 1.3f;

        [Tooltip("The cloud layers. Empty = this object's children with \"cloud\" in their name.")]
        [SerializeField] private Transform[] clouds = new Transform[0];

        private readonly List<Transform> m_Pieces = new List<Transform>();
        private readonly List<float> m_PieceStartY = new List<float>();
        private float m_PieceHeight;     // the spacing of the stack
        private float m_StackLength;     // pieces x spacing: how far a piece jumps back up

        private readonly List<Transform> m_Clouds = new List<Transform>();
        private readonly List<float> m_CloudStartY = new List<float>();

        private void Awake()
        {
            CollectPieces();
            CollectClouds();
        }

        private void CollectPieces()
        {
            var pieces = new List<Transform>();
            if (columnPieces != null)
            {
                foreach (Transform t in columnPieces)
                {
                    if (t != null && !pieces.Contains(t)) pieces.Add(t);
                }
            }
            if (pieces.Count == 0) pieces.AddRange(ChildrenNamed("column"));
            pieces.Sort((a, b) => a.localPosition.y.CompareTo(b.localPosition.y));

            // The spacing of the stack: the most common gap between neighbouring pieces (32 m). Two pieces at the same
            // height (a stray duplicate) don't count.
            var gaps = new List<float>();
            for (int i = 1; i < pieces.Count; i++)
            {
                float gap = pieces[i].localPosition.y - pieces[i - 1].localPosition.y;
                if (gap > 0.01f) gaps.Add(gap);
            }
            if (pieces.Count < 2 || gaps.Count == 0)
            {
                if (pieces.Count > 0) Debug.LogWarning($"[Spellevator] Only {pieces.Count} column piece(s) under \"{name}\" - the column needs at least two stacked pieces to loop, so it stays still.");
                return;
            }
            gaps.Sort();
            m_PieceHeight = gaps[gaps.Count / 2];
            for (int i = 0; i < gaps.Count; i++)
            {
                if (Mathf.Abs(gaps[i] - m_PieceHeight) > 0.05f)
                {
                    Debug.LogWarning($"[Spellevator] The column pieces under \"{name}\" aren't evenly stacked (gaps of {gaps[0]:0.##} to {gaps[gaps.Count - 1]:0.##} m; using {m_PieceHeight:0.##}) - the looping column will have gaps or overlaps.");
                    break;
                }
            }
            m_StackLength = m_PieceHeight * pieces.Count;

            foreach (Transform piece in pieces)
            {
                m_Pieces.Add(piece);
                m_PieceStartY.Add(piece.localPosition.y);
                MakeMovable(piece);
            }
        }

        private void CollectClouds()
        {
            var found = new List<Transform>();
            if (clouds != null)
            {
                foreach (Transform t in clouds)
                {
                    if (t != null && !found.Contains(t)) found.Add(t);
                }
            }
            if (found.Count == 0) found.AddRange(ChildrenNamed("cloud"));
            foreach (Transform cloud in found)
            {
                m_Clouds.Add(cloud);
                m_CloudStartY.Add(cloud.localPosition.y);
                MakeMovable(cloud);
            }
        }

        private IEnumerable<Transform> ChildrenNamed(string part)
        {
            foreach (Transform child in transform)
            {
                if (child.name.IndexOf(part, System.StringComparison.OrdinalIgnoreCase) >= 0) yield return child;
            }
        }

        /// <summary>Colliders that move every frame belong on a kinematic Rigidbody (moving a static collider is costly).</summary>
        private static void MakeMovable(Transform t)
        {
            if (t.GetComponentInChildren<Collider>(true) == null || t.GetComponent<Rigidbody>() != null) return;
            Rigidbody body = t.gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;
        }

        private void LateUpdate()
        {
            double clock = SharedClock.Now;

            if (m_StackLength > 0f)
            {
                // Each piece's height comes straight from the clock: start height, minus how far the column has slid,
                // wrapped into [lowest, lowest + stack) - the lowest a piece may be is with its top on the cloud line.
                float lowest = cloudLineY - m_PieceHeight;
                double slid = clock * columnSpeed;
                for (int i = 0; i < m_Pieces.Count; i++)
                {
                    Transform piece = m_Pieces[i];
                    if (piece == null) continue;
                    double offset = (m_PieceStartY[i] - lowest - slid) % m_StackLength;
                    if (offset < 0) offset += m_StackLength;
                    Vector3 p = piece.localPosition;
                    p.y = lowest + (float)offset;
                    piece.localPosition = p;
                }
            }

            float period = cloudPeriod;
            for (int i = 0; i < m_Clouds.Count; i++)
            {
                Transform cloud = m_Clouds[i];
                if (cloud != null)
                {
                    // Each layer also starts at a different point of its drift (0.37 of a turn apart), so two layers
                    // with nearly the same period don't move together at first.
                    double turns = clock / period + i * 0.37;
                    float y = m_CloudStartY[i] + cloudDrift * Mathf.Sin((float)((turns - System.Math.Floor(turns)) * 2.0 * System.Math.PI));
                    Vector3 p = cloud.localPosition;
                    p.y = y;
                    cloud.localPosition = p;
                }
                period *= cloudPeriodStep;
            }
        }
    }
}
