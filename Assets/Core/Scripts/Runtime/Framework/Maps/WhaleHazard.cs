using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The whale of Challenge 32.21 (2026-12-10): a hazard that swims after players and kills on touch.
    ///
    /// WHO IT CHASES: players inside <see cref="chaseAreaMin"/>..<see cref="chaseAreaMax"/> (in the space of the whale's
    /// parent - the challenge), alive. The area starts past the first set of collapse blocks, so the start pad and the
    /// first blocks don't wake it. With several players in there it goes after the one who got in first; when that one
    /// dies or leaves (they drop out of the list), the next earliest. A player who's just come back to life isn't chased
    /// for <see cref="respawnGraceSeconds"/>, and goes to the back of the line. Nobody in there: it swims back to where it
    /// sits in the prefab (its home: position and rotation) and waits.
    ///
    /// MOVING: only across x and z - its height never changes. It swims forward and turns at most
    /// <see cref="turnDegreesPerSecond"/>, so it can overshoot and has to come round again: jump over it or step aside.
    /// It goes straight through the boardwalk (collapse blocks, dash panels) as if smashing through it. Within
    /// <see cref="attackRange"/> of its target it flops - rocks about its own X axis, +/- <see cref="flopDegrees"/> -
    /// which lifts its head and tail. The swim animation (<see cref="swimClip"/>, set by Friendslop > Challenges >
    /// Place Pieces At Entities) plays the whole time.
    ///
    /// DEADLY: touching it kills, attacking or not. It's solid (a kinematic capsule fitted to its body), so a player who
    /// lands on it stands on it - and dies. Each machine checks only its own player against its own whale, like the spikes.
    ///
    /// NOT NETWORKED: every machine runs its own whale from the players it sees (others a fraction later), the same as
    /// the spike fields - the whale a player sees is the one that can kill them.
    /// </summary>
    [DisallowMultipleComponent]
    public class WhaleHazard : MonoBehaviour
    {
        [Header("Chasing")]
        [Tooltip("Players inside this box (the whale's parent's space - the challenge) get chased. The default starts past the first set of collapse blocks (z 54) and stops before the finish plank (z 2).")]
        [SerializeField] private Vector3 chaseAreaMin = new Vector3(-64f, -4f, 2f);
        [SerializeField] private Vector3 chaseAreaMax = new Vector3(0f, 30f, 54f);
        [Tooltip("Swimming speed after a player (m/s). A player runs at 9, a dash panel gives 13.5.")]
        [SerializeField] private float chaseSpeed = 8f;
        [Tooltip("How fast it can turn (degrees per second). Lower = wider turns, easier to dodge.")]
        [SerializeField] private float turnDegreesPerSecond = 110f;
        [Tooltip("Speeding up / slowing down (m/s per second).")]
        [SerializeField] private float acceleration = 12f;
        [Tooltip("A player who's just come back to life isn't chased for this long.")]
        [SerializeField] private float respawnGraceSeconds = 1.5f;

        [Header("Attack")]
        [Tooltip("It flops when its target is this close (metres, across the water from the whale's middle).")]
        [SerializeField] private float attackRange = 6f;
        [Tooltip("How far it rocks about its X axis while flopping (degrees each way).")]
        [SerializeField] private float flopDegrees = 30f;
        [Tooltip("Flops per second (one flop = up, down and back).")]
        [SerializeField] private float flopsPerSecond = 1.4f;

        [Header("Going home")]
        [SerializeField] private float returnSpeed = 5f;

        [Header("Looks")]
        [Tooltip("The model's swim animation (Whale.fbx's Armature|Swim) - set by Friendslop > Challenges > Place Pieces At Entities.")]
        [SerializeField] private AnimationClip swimClip;

        [Tooltip("How much further than touching still counts as touching (metres) - the player's controller keeps a little gap when standing on it.")]
        [SerializeField] private float killMargin = 0.15f;

        private const float PlayerRadius = 0.28f;
        private const float PlayerHeight = 1.8f;

        private Vector3 m_HomePosition;
        private float m_HomeYaw;
        private float m_Yaw;
        private float m_Pitch;
        private float m_Speed;
        private float m_FlopPhase;
        private bool m_Attacking;

        // The body as a capsule along the model's Z, in this object's own space.
        private Vector3 m_CapsuleCentre;
        private float m_CapsuleHalfLength; // centre to the middle of each end cap
        private float m_CapsuleRadius;
        private bool m_HasBody;

        private PlayableGraph m_Graph;
        private AnimationClipPlayable m_SwimPlayable;

        private readonly Dictionary<CorePlayerManager, float> m_EnteredAt = new Dictionary<CorePlayerManager, float>();
        private readonly Dictionary<CorePlayerManager, float> m_AliveSince = new Dictionary<CorePlayerManager, float>();
        private readonly List<CorePlayerManager> m_Gone = new List<CorePlayerManager>();

        /// <summary>Who it's after right now (null = nobody, going home).</summary>
        public CorePlayerManager Target { get; private set; }

        private void Awake()
        {
            m_HomePosition = transform.localPosition;
            m_HomeYaw = transform.localEulerAngles.y;
            m_Yaw = m_HomeYaw;

            FitBody();
            StartSwimAnimation();
        }

        private void OnDestroy()
        {
            if (m_Graph.IsValid()) m_Graph.Destroy();
        }

        // =====================================================================================
        // Setup
        // =====================================================================================

        /// <summary>
        /// A capsule along the model's Z (the whale's length) from its meshes: as long as the body, as thick as it is
        /// tall, so landing on its back is right; a solid kinematic collider of that shape (it goes through everything
        /// else - it's moved by hand, not by physics).
        /// </summary>
        private void FitBody()
        {
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = r is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                          : r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                if (mesh == null) continue;
                Bounds b = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                    Vector3 p = transform.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!any) { min = max = p; any = true; }
                    else { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                }
            }
            if (!any)
            {
                Debug.LogWarning($"[Whale] '{name}' has no mesh - it can't touch anyone.", this);
                return;
            }

            Vector3 size = max - min;
            m_CapsuleCentre = (min + max) * 0.5f;
            m_CapsuleRadius = size.y * 0.5f;
            m_CapsuleHalfLength = Mathf.Max(0f, size.z * 0.5f - m_CapsuleRadius);
            m_HasBody = true;

            foreach (Collider c in GetComponentsInChildren<Collider>(true)) Destroy(c);
            var capsule = gameObject.AddComponent<CapsuleCollider>();
            capsule.direction = 2; // Z
            capsule.center = m_CapsuleCentre;
            capsule.radius = m_CapsuleRadius;
            capsule.height = size.z;

            if (!TryGetComponent(out Rigidbody body)) body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
        }

        private void StartSwimAnimation()
        {
            if (swimClip == null) return;
            Animator animator = GetComponentInChildren<Animator>();
            if (animator == null) animator = gameObject.AddComponent<Animator>();
            animator.applyRootMotion = false;

            m_Graph = PlayableGraph.Create($"{name} swim");
            m_Graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            var output = AnimationPlayableOutput.Create(m_Graph, "Swim", animator);
            m_SwimPlayable = AnimationClipPlayable.Create(m_Graph, swimClip);
            output.SetSourcePlayable(m_SwimPlayable);
            m_Graph.Play();
        }

        // =====================================================================================
        // Every frame
        // =====================================================================================

        private void Update()
        {
            float dt = Time.deltaTime;
            Target = PickTarget();

            Vector3 position = transform.localPosition;
            float wantedSpeed;
            Vector3 goal;
            if (Target != null)
            {
                goal = ParentSpace(Target.transform.position);
                wantedSpeed = chaseSpeed;
            }
            else
            {
                goal = m_HomePosition;
                float distanceHome = Flat(goal - position).magnitude;
                wantedSpeed = Mathf.Min(returnSpeed, distanceHome * 1.5f); // eases into its spot
            }

            Vector3 toGoal = Flat(goal - position);
            bool home = Target == null && toGoal.magnitude < 0.05f;
            if (home)
            {
                position.x = m_HomePosition.x;
                position.z = m_HomePosition.z;
                m_Speed = 0f;
                m_Yaw = Mathf.MoveTowardsAngle(m_Yaw, m_HomeYaw, turnDegreesPerSecond * dt);
            }
            else
            {
                if (toGoal.sqrMagnitude > 0.0001f)
                {
                    float goalYaw = Mathf.Atan2(toGoal.x, toGoal.z) * Mathf.Rad2Deg; // the model faces its +Z
                    m_Yaw = Mathf.MoveTowardsAngle(m_Yaw, goalYaw, turnDegreesPerSecond * dt);
                }
                m_Speed = Mathf.MoveTowards(m_Speed, wantedSpeed, acceleration * dt);
                Vector3 forward = Quaternion.Euler(0f, m_Yaw, 0f) * Vector3.forward;
                position += forward * (m_Speed * dt);
                position.x = Mathf.Clamp(position.x, chaseAreaMin.x, chaseAreaMax.x);
                position.z = Mathf.Clamp(position.z, Mathf.Min(chaseAreaMin.z, m_HomePosition.z), Mathf.Max(chaseAreaMax.z, m_HomePosition.z));
            }
            position.y = m_HomePosition.y; // its height never changes

            // Flop when close to whoever it's after.
            m_Attacking = Target != null && Flat(goal - position).magnitude < attackRange;
            if (m_Attacking)
            {
                m_FlopPhase += flopsPerSecond * dt * Mathf.PI * 2f;
                m_Pitch = Mathf.Sin(m_FlopPhase) * flopDegrees;
            }
            else
            {
                m_FlopPhase = 0f;
                m_Pitch = Mathf.MoveTowards(m_Pitch, 0f, flopDegrees * 4f * dt);
            }

            transform.localPosition = position;
            transform.localRotation = Quaternion.Euler(m_Pitch, m_Yaw, 0f); // pitch about its own X

            LoopSwimAnimation();
            KillLocalPlayerIfTouching();
        }

        private void LoopSwimAnimation()
        {
            if (!m_SwimPlayable.IsValid() || swimClip == null || swimClip.length <= 0f) return;
            m_SwimPlayable.SetSpeed(Target != null ? 1.5f : m_Speed > 0.1f ? 1f : 0.6f);
            double time = m_SwimPlayable.GetTime();
            if (time > swimClip.length) m_SwimPlayable.SetTime(time % swimClip.length);
        }

        /// <summary>The earliest player still in the chase area (alive, past their respawn grace); null if none.</summary>
        private CorePlayerManager PickTarget()
        {
            float now = Time.time;
            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (player == null) continue;
                bool alive = player.IsSpawned && (player.PlayerState == null || player.PlayerState.LifeState != PlayerLifeState.Eliminated);
                if (!alive)
                {
                    m_AliveSince.Remove(player);
                    m_EnteredAt.Remove(player);
                    continue;
                }
                if (!m_AliveSince.ContainsKey(player)) m_AliveSince[player] = now;

                bool inArea = InChaseArea(ParentSpace(player.transform.position)) && now - m_AliveSince[player] >= respawnGraceSeconds;
                if (inArea)
                {
                    if (!m_EnteredAt.ContainsKey(player)) m_EnteredAt[player] = now;
                }
                else
                {
                    m_EnteredAt.Remove(player);
                }
            }

            // Forget players who've left the game.
            m_Gone.Clear();
            foreach (CorePlayerManager player in m_EnteredAt.Keys) if (player == null || !player.isActiveAndEnabled) m_Gone.Add(player);
            foreach (CorePlayerManager player in m_Gone) m_EnteredAt.Remove(player);
            m_Gone.Clear();
            foreach (CorePlayerManager player in m_AliveSince.Keys) if (player == null) m_Gone.Add(player);
            foreach (CorePlayerManager player in m_Gone) m_AliveSince.Remove(player);

            CorePlayerManager best = null;
            float bestTime = float.MaxValue;
            foreach (KeyValuePair<CorePlayerManager, float> entry in m_EnteredAt)
            {
                if (entry.Key == null) continue;
                if (entry.Value < bestTime || (entry.Value == bestTime && best != null && entry.Key.OwnerClientId < best.OwnerClientId))
                {
                    best = entry.Key;
                    bestTime = entry.Value;
                }
            }
            return best;
        }

        private bool InChaseArea(Vector3 p) =>
            p.x >= chaseAreaMin.x && p.x <= chaseAreaMax.x &&
            p.y >= chaseAreaMin.y && p.y <= chaseAreaMax.y &&
            p.z >= chaseAreaMin.z && p.z <= chaseAreaMax.z;

        private Vector3 ParentSpace(Vector3 world) => transform.parent != null ? transform.parent.InverseTransformPoint(world) : world;

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // =====================================================================================
        // Touching it
        // =====================================================================================

        /// <summary>This machine's player touching the whale (its capsule, plus <see cref="killMargin"/>) dies.</summary>
        private void KillLocalPlayerIfTouching()
        {
            if (!m_HasBody) return;
            CorePlayerManager player = NetworkPlayers.Local;
            LocalRespawnTracker tracker = LocalRespawnTracker.Local;
            if (player == null || tracker == null || !player.IsSpawned) return;
            if (player.PlayerState != null && player.PlayerState.LifeState == PlayerLifeState.Eliminated) return;

            // The player's capsule (from their CharacterController when there is one).
            Transform body = player.CoreMovement != null ? player.CoreMovement.transform : player.transform;
            Vector3 up = body.up;
            float playerRadius = PlayerRadius;
            Vector3 playerCentre = body.position + up * (PlayerHeight * 0.5f);
            float playerHalf = PlayerHeight * 0.5f - PlayerRadius;
            if (body.TryGetComponent(out CharacterController controller))
            {
                float scale = Mathf.Abs(body.lossyScale.y);
                playerRadius = controller.radius * scale;
                playerCentre = body.TransformPoint(controller.center);
                playerHalf = Mathf.Max(0f, controller.height * 0.5f * scale - playerRadius);
            }
            Vector3 p0 = playerCentre - up * playerHalf, p1 = playerCentre + up * playerHalf;

            // The whale's capsule, as it is now (turned and flopping).
            Vector3 axis = transform.TransformVector(Vector3.forward * m_CapsuleHalfLength);
            Vector3 centre = transform.TransformPoint(m_CapsuleCentre);
            Vector3 w0 = centre - axis, w1 = centre + axis;
            Vector3 lossy = transform.lossyScale;
            float whaleRadius = m_CapsuleRadius * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));

            float reach = playerRadius + whaleRadius + killMargin;
            if (SegmentDistanceSquared(p0, p1, w0, w1) < reach * reach) tracker.KillNow();
        }

        /// <summary>Squared distance between segments p0-p1 and q0-q1 (Ericson, Real-Time Collision Detection 5.1.9).</summary>
        private static float SegmentDistanceSquared(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1)
        {
            Vector3 d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float s, t;
            const float Epsilon = 1e-6f;
            if (a <= Epsilon && e <= Epsilon) return r.sqrMagnitude;
            if (a <= Epsilon)
            {
                s = 0f;
                t = Mathf.Clamp01(f / e);
            }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= Epsilon)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-c / a);
                }
                else
                {
                    float b = Vector3.Dot(d1, d2);
                    float denom = a * e - b * b;
                    s = denom > Epsilon ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            return ((p0 + d1 * s) - (q0 + d2 * t)).sqrMagnitude;
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            // The chase area, in the parent's space.
            Gizmos.matrix = transform.parent != null ? transform.parent.localToWorldMatrix : Matrix4x4.identity;
            Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.5f);
            Gizmos.DrawWireCube((chaseAreaMin + chaseAreaMax) * 0.5f, chaseAreaMax - chaseAreaMin);
        }
#endif
    }
}
