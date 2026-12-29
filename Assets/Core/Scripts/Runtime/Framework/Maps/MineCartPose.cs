using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// How a player looks in a mine cart (2026-12-28): leaning with the cart, knees bent, both hands holding its front. There's no
    /// animation for it, so it's posed in code on top of whatever the Animator played this frame (like JumpCrouchPose): the
    /// bones are rewritten every frame, so nothing builds up or needs undoing.
    ///
    /// On other players' machines it also puts the rider in the cart: their position arrives a moment late, which at the cart's
    /// speed would leave them running along two or three meters behind it. When they get out they slide back to where
    /// their own machine says they are.
    ///
    /// Made for a player the first time they ride; MineCartDriver calls <see cref="Hold"/> every frame they're in a cart.
    /// </summary>
    [DefaultExecutionOrder(60)] // after the bones' own poses (JumpCrouchPose), before the back gear (200)
    [AddComponentMenu("")]
    public class MineCartPose : MonoBehaviour
    {
        private const float KneeAngle = 40f;
        private const float SpineLean = 22f;
        private const float InSeconds = 0.15f;
        private const float OutSeconds = 0.12f;

        /// <summary>Seconds for another player to slide from the cart to their own position after getting out.</summary>
        private const float SlideBackSeconds = 0.25f;

        private CorePlayerManager m_Player;
        private Animator m_Animator;
        private MineCart m_Cart;
        private int m_HeldFrame = -10;
        private float m_Weight;
        private Vector3 m_LastShown;
        private Vector3 m_SlideBack;
        private float m_SlideBackLeft;

        /// <summary><paramref name="player"/> is in <paramref name="cart"/> this frame.</summary>
        public static void Hold(CorePlayerManager player, MineCart cart)
        {
            if (player == null) return;
            if (!player.TryGetComponent(out MineCartPose pose))
            {
                pose = player.gameObject.AddComponent<MineCartPose>();
                pose.m_Player = player;
            }
            pose.m_Cart = cart;
            pose.m_HeldFrame = Time.frameCount;
        }

        private void LateUpdate()
        {
            bool riding = m_Cart != null && Time.frameCount - m_HeldFrame <= 1;
            if (m_Player != null && !m_Player.IsOwner) PlaceOther(riding);

            m_Weight = Mathf.MoveTowards(m_Weight, riding ? 1f : 0f, Time.deltaTime / (riding ? InSeconds : OutSeconds));
            if (m_Weight <= 0.001f || m_Cart == null) return;

            if (m_Animator == null)
            {
                var animator = GetComponentInChildren<CoreAnimator>(true);
                m_Animator = animator != null ? animator.Animator : null;
            }
            if (m_Animator == null || !m_Animator.isHuman || m_Animator.avatar == null || !m_Animator.isActiveAndEnabled) return;
            Pose(Mathf.SmoothStep(0f, 1f, m_Weight), riding);
        }

        private void PlaceOther(bool riding)
        {
            if (riding)
            {
                Vector3 forward = m_Cart.Forward;
                forward.y = 0f;
                if (forward.sqrMagnitude > 1e-6f) transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
                transform.position = m_LastShown = m_Cart.SeatPoint;
                m_SlideBackLeft = SlideBackSeconds;
                m_SlideBack = Vector3.zero;
                return;
            }
            if (m_SlideBackLeft <= 0f) return;

            Vector3 real = transform.position; // written by their NetworkTransform this frame
            if (m_SlideBackLeft >= SlideBackSeconds)
            {
                m_SlideBack = m_LastShown - real;
                if (m_SlideBack.sqrMagnitude > 100f) m_SlideBack = Vector3.zero; // respawned somewhere else: straight there
            }
            m_SlideBackLeft -= Time.deltaTime;
            transform.position = real + m_SlideBack * Mathf.Clamp01(m_SlideBackLeft / SlideBackSeconds);
        }

        private void Pose(float w, bool riding)
        {
            Transform hips = m_Animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips == null) return;

            // Tipped with the cart, about the feet.
            Vector3 feet = transform.position;
            Quaternion level = Quaternion.LookRotation(transform.forward, Vector3.up);
            Quaternion tip = riding ? Quaternion.Slerp(Quaternion.identity, m_Cart.Rotation * Quaternion.Inverse(level), w) : Quaternion.identity;
            hips.SetPositionAndRotation(feet + tip * (hips.position - feet), tip * hips.rotation);
            Vector3 right = tip * transform.right, up = tip * Vector3.up;

            float knee = KneeAngle * w;
            float bent = Mathf.Max(
                Bend(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, knee, right),
                Bend(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, knee, right));
            hips.position -= up * bent; // lower by what the bend takes off the legs, so the feet stay on the floor

            Transform spine = m_Animator.GetBoneTransform(HumanBodyBones.Spine);
            if (spine != null) spine.rotation = Quaternion.AngleAxis(SpineLean * w, right) * spine.rotation;
            Transform neck = m_Animator.GetBoneTransform(HumanBodyBones.Neck);
            if (neck == null) neck = m_Animator.GetBoneTransform(HumanBodyBones.Head);
            if (neck != null) neck.rotation = Quaternion.AngleAxis(-SpineLean * 0.8f * w, right) * neck.rotation; // eyes ahead

            if (!riding) return;
            Reach(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, m_Cart.HandPoint(-1), -right - up, w);
            Reach(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, m_Cart.HandPoint(1), right - up, w);
        }

        /// <summary>Thigh forward, shin back, foot level. Returns how much shorter the leg got.</summary>
        private float Bend(HumanBodyBones upperBone, HumanBodyBones lowerBone, HumanBodyBones footBone, float angle, Vector3 right)
        {
            Transform upper = m_Animator.GetBoneTransform(upperBone), lower = m_Animator.GetBoneTransform(lowerBone), foot = m_Animator.GetBoneTransform(footBone);
            if (upper == null || lower == null || foot == null) return 0f;
            float length = Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, foot.position);
            upper.rotation = Quaternion.AngleAxis(-angle, right) * upper.rotation;
            lower.rotation = Quaternion.AngleAxis(2f * angle, right) * lower.rotation;
            foot.rotation = Quaternion.AngleAxis(-angle, right) * foot.rotation;
            return length * (1f - Mathf.Cos(angle * Mathf.Deg2Rad));
        }

        /// <summary>Bends an arm so its hand is at <paramref name="target"/> (or stretched towards it), elbow pointing <paramref name="elbowWay"/>.</summary>
        private void Reach(HumanBodyBones upperBone, HumanBodyBones lowerBone, HumanBodyBones handBone, Vector3 target, Vector3 elbowWay, float w)
        {
            Transform upper = m_Animator.GetBoneTransform(upperBone), lower = m_Animator.GetBoneTransform(lowerBone), hand = m_Animator.GetBoneTransform(handBone);
            if (upper == null || lower == null || hand == null) return;

            target = Vector3.Lerp(hand.position, target, w);
            Vector3 shoulder = upper.position;
            Vector3 elbow = ElbowFor(shoulder, target, Vector3.Distance(shoulder, lower.position), Vector3.Distance(lower.position, hand.position), elbowWay);
            upper.rotation = Quaternion.FromToRotation(lower.position - shoulder, elbow - shoulder) * upper.rotation;
            lower.rotation = Quaternion.FromToRotation(hand.position - lower.position, target - lower.position) * lower.rotation;
        }

        /// <summary>Where the elbow goes for the hand to reach <paramref name="target"/>.</summary>
        public static Vector3 ElbowFor(Vector3 shoulder, Vector3 target, float upperLength, float lowerLength, Vector3 elbowWay)
        {
            Vector3 to = target - shoulder;
            float distance = Mathf.Clamp(to.magnitude, Mathf.Abs(upperLength - lowerLength) + 0.001f, upperLength + lowerLength - 0.001f);
            Vector3 along = to.sqrMagnitude > 1e-8f ? to.normalized : Vector3.forward;
            Vector3 aside = elbowWay - along * Vector3.Dot(elbowWay, along);
            aside = aside.sqrMagnitude > 1e-8f ? aside.normalized : Vector3.down;
            float along01 = (upperLength * upperLength + distance * distance - lowerLength * lowerLength) / (2f * distance);
            return shoulder + along * along01 + aside * Mathf.Sqrt(Mathf.Max(0f, upperLength * upperLength - along01 * along01));
        }
    }
}
