using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The crouch before a jump off ice (2026-12-17, <see cref="CoreMovement"/>'s Ice Jump Delay): while the jump winds up,
    /// the player's knees bend, their hips drop and they lean forward a little, so the press visibly landed even though
    /// they haven't left the ground yet. When they take off it eases back out over the start of the jump, like a push-off.
    ///
    /// The models have no crouch clip, so it's posed in code on top of whatever the Animator played this frame (in
    /// LateUpdate, which runs after the Animator - its Update Mode is Normal, so the bones are rewritten every frame and
    /// nothing builds up). Humanoid rigs: each thigh swings forward by <see cref="KneeAngle"/>, each shin back by twice
    /// that and each foot forward again (so the feet stay flat), and the hips come down by exactly what that bend takes
    /// off the leg's height, so the feet stay on the floor. Anything else just squashes a little.
    ///
    /// Shown on every client: the owner from its own wind-up, everyone else from CoreMovement's networked flag.
    /// CoreMovement adds it to the player's Animator at Awake - no prefab setup.
    /// </summary>
    public class JumpCrouchPose : MonoBehaviour
    {
        /// <summary>How far the knees bend at the deepest point (degrees between thigh and the vertical).</summary>
        public const float KneeAngle = 42f;

        /// <summary>How far the upper body leans forward at the deepest point (degrees).</summary>
        public const float SpineLean = 14f;

        /// <summary>Seconds to sink all the way down (shorter than the 0.1 s wind-up, so it reads as a full crouch).</summary>
        public const float InSeconds = 0.06f;

        /// <summary>Seconds to straighten up again once the player has left the ground.</summary>
        public const float OutSeconds = 0.12f;

        /// <summary>Non-humanoid fallback: how much of the model's height a full crouch squashes away.</summary>
        public const float Squash = 0.15f;

        private CoreMovement m_Movement;
        private Animator m_Animator;
        private float m_Weight;
        private Vector3 m_BaseScale;
        private bool m_Squashed;

        /// <summary>Adds the pose to <paramref name="animator"/>'s object (once).</summary>
        public static void Attach(CoreMovement movement, Animator animator)
        {
            if (movement == null || animator == null) return;
            var pose = animator.GetComponent<JumpCrouchPose>();
            if (pose == null) pose = animator.gameObject.AddComponent<JumpCrouchPose>();
            pose.m_Movement = movement;
            pose.m_Animator = animator;
            pose.m_BaseScale = animator.transform.localScale;
        }

        private void LateUpdate()
        {
            if (m_Movement == null || m_Animator == null) return;

            bool crouching = m_Movement.ShowJumpCrouch;
            float rate = 1f / (crouching ? InSeconds : OutSeconds);
            m_Weight = Mathf.MoveTowards(m_Weight, crouching ? 1f : 0f, rate * Time.deltaTime);

            if (m_Weight <= 0.001f)
            {
                if (m_Squashed) Unsquash();
                return;
            }
            float w = Mathf.SmoothStep(0f, 1f, m_Weight);

            if (m_Animator.isHuman && m_Animator.avatar != null && m_Animator.isActiveAndEnabled) PoseHumanoid(w);
            else Squish(w);
        }

        private void PoseHumanoid(float w)
        {
            Transform hips = m_Animator.GetBoneTransform(HumanBodyBones.Hips);
            Transform upperL = m_Animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Transform lowerL = m_Animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            Transform footL = m_Animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform upperR = m_Animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            Transform lowerR = m_Animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            Transform footR = m_Animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (hips == null || upperL == null || lowerL == null || footL == null || upperR == null || lowerR == null || footR == null)
            {
                Squish(w);
                return;
            }

            Transform body = m_Movement.transform;
            Vector3 right = body.right;
            Vector3 up = body.up;
            float knee = KneeAngle * w;

            // Lower the hips by what the bend takes off the leg's height, so the feet stay where they were.
            float legLength = Vector3.Distance(upperL.position, lowerL.position) + Vector3.Distance(lowerL.position, footL.position);
            hips.position -= up * (legLength * (1f - Mathf.Cos(knee * Mathf.Deg2Rad)));

            Bend(upperL, lowerL, footL, knee, right);
            Bend(upperR, lowerR, footR, knee, right);

            Transform spine = m_Animator.GetBoneTransform(HumanBodyBones.Spine);
            if (spine != null) spine.rotation = Quaternion.AngleAxis(SpineLean * w, right) * spine.rotation;
        }

        /// <summary>Thigh forward, shin back (twice as far, so it ends up tilted back by the same angle), foot level again.</summary>
        private static void Bend(Transform upper, Transform lower, Transform foot, float angle, Vector3 right)
        {
            upper.rotation = Quaternion.AngleAxis(-angle, right) * upper.rotation;
            lower.rotation = Quaternion.AngleAxis(2f * angle, right) * lower.rotation;
            foot.rotation = Quaternion.AngleAxis(-angle, right) * foot.rotation;
        }

        private void Squish(float w)
        {
            Transform model = m_Animator.transform;
            model.localScale = new Vector3(m_BaseScale.x, m_BaseScale.y * (1f - Squash * w), m_BaseScale.z);
            m_Squashed = true;
        }

        private void Unsquash()
        {
            if (m_Animator != null) m_Animator.transform.localScale = m_BaseScale;
            m_Squashed = false;
        }

        private void OnDisable()
        {
            m_Weight = 0f;
            if (m_Squashed) Unsquash();
        }
    }
}
