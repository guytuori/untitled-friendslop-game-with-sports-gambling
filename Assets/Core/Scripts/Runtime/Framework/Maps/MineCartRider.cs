using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Riding a mine cart (2026-12-28; the cart itself is <see cref="MineCart"/>). The body is held in the cart, knees bent and
    /// hands on the front (<see cref="MineCartPose"/>). Left / right steers at junctions, Jump jumps out - the cart goes on
    /// without you. At the end of the rails you're thrown out of the front at the cart's speed, 30 degrees up.
    ///
    /// Works like DinosaurRider: added to this machine's player the first time it's needed, and while riding,
    /// CoreMovement.IsRiding is set, so walking, jumping, the glider, the jetpack... all stand aside. Respawning, a teleport or
    /// a Retry ends the ride (CoreMovement.ResetMovementForces -> <see cref="Cancel"/>).
    /// </summary>
    public class MineCartRider : MonoBehaviour, IMovementAbility
    {
        /// <summary>How steeply the end of the line throws you (degrees).</summary>
        private const float ThrowAngle = 30f;

        /// <summary>Jumping out: up speed (m/s), and how much of the cart's speed you keep. The cart pulls away under you.</summary>
        private const float JumpOutUpSpeed = 12f;
        private const float JumpOutKeptSpeed = 0.5f;

        /// <summary>How far the stick / keys must be to one side to count as holding it.</summary>
        private const float TurnThreshold = 0.5f;

        /// <summary>Seconds for the camera to come round after the cart.</summary>
        private const float CameraTurnTime = 0.18f;

        // Before JumpAbility (10) and everything else, so the ride is sorted out first each frame.
        public int Priority => 11;
        public float StaminaCost => 0f;

        /// <summary>This machine's player's rider ability, once it's needed.</summary>
        public static MineCartRider Local { get; private set; }

        private CoreMovement m_Motor;
        private CorePlayerManager m_Player;
        private CoreInputHandler m_Input;
        private int m_SeenJumpPresses;
        private float m_CameraYaw, m_CameraVelocity;

        private System.Func<Quaternion> m_Facing;
        private System.Func<Vector3, Vector3> m_Hold;
        private System.Func<Vector3, Vector3> m_PreviousMoveOverride;

        /// <summary>The cart this player is in, or null.</summary>
        public MineCart Cart { get; private set; }

        /// <summary>Is this machine's player in a cart?</summary>
        public static bool IsLocalPlayerRiding => Local != null && Local.Cart != null;

        /// <summary>What's held for the next junction: the cart's left / right, whichever way the camera looks.</summary>
        public MineCartTracks.Choice HeldTurn
        {
            get
            {
                float x = m_Motor != null && !CoreInputHandler.GameplayInputBlocked ? m_Motor.MoveInput.x : 0f;
                return x > TurnThreshold ? MineCartTracks.Choice.Right : x < -TurnThreshold ? MineCartTracks.Choice.Left : MineCartTracks.Choice.None;
            }
        }

        /// <summary>The player's rider ability, added (and registered with its CoreMovement) the first time.</summary>
        public static MineCartRider For(CorePlayerManager player)
        {
            if (player == null || player.CoreMovement == null || !player.IsOwner) return null;
            CoreMovement motor = player.CoreMovement;
            var rider = motor.GetComponent<MineCartRider>();
            if (rider == null)
            {
                rider = motor.gameObject.AddComponent<MineCartRider>();
                motor.AddAbility(rider); // calls Initialize
            }
            rider.m_Player = player;
            Local = rider;
            return rider;
        }

        public void Initialize(CoreMovement motor) => m_Motor = motor;

        public bool TryActivate() => false;

        private void OnDisable() => Cancel();

        private void OnDestroy()
        {
            if (Local == this) Local = null;
        }

        // =====================================================================================
        // Getting in and out
        // =====================================================================================

        /// <summary>Can this player get in now? (Alive, spawned, not on a rail, wall or pole, round still open.)</summary>
        public bool CanGetIn()
        {
            if (Cart != null || m_Motor == null || m_Player == null || !m_Player.IsSpawned) return false;
            if (m_Player.PlayerState != null && m_Player.PlayerState.LifeState == PlayerLifeState.Eliminated) return false;
            if (m_Motor.MovementAbilityActive() || !m_Motor.IsMovementEnabled) return false;
            return ChallengeManager.IsRoundOpenFor(m_Player.OwnerClientId);
        }

        /// <summary>The master let us have <paramref name="cart"/>: into it. False if we can't any more.</summary>
        internal bool GetIn(MineCart cart)
        {
            if (cart == null || !CanGetIn() || (cart.Position - m_Motor.transform.position).sqrMagnitude > 64f) return false;

            Cart = cart;
            m_Input = m_Player.CoreInput != null ? m_Player.CoreInput : m_Player.GetComponentInChildren<CoreInputHandler>();
            m_SeenJumpPresses = m_Input != null ? m_Input.JumpPressCount : 0;

            // Nothing else moves the body or turns it while riding.
            m_PreviousMoveOverride = m_Motor.FinalMoveCalculationOverride;
            m_Hold = move => Cart != null ? Vector3.zero : move;
            m_Motor.FinalMoveCalculationOverride = m_Hold;
            m_Facing = () => Cart != null ? Facing() : m_Motor.transform.rotation;
            m_Motor.RotationOverride = m_Facing;
            m_Motor.SetRideState(true);
            StopMomentum();

            m_Motor.transform.rotation = Facing();
            m_Motor.SetPosition(cart.SeatPoint, teleport: true);

            m_CameraYaw = Facing().eulerAngles.y;
            m_CameraVelocity = 0f;
            if (m_Player.CoreCamera != null) m_Player.CoreCamera.ResetLook(m_CameraYaw);
            Debug.Log($"[Mine Carts] In '{cart.name}'.", this);
            return true;
        }

        private Quaternion Facing()
        {
            Vector3 forward = Cart.Forward;
            forward.y = 0f;
            return forward.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(forward, Vector3.up) : m_Motor.transform.rotation;
        }

        private void StopMomentum()
        {
            m_Motor.SetVerticalVelocity(0f);
            m_Motor.ApplyExternalForce(Vector3.zero, ForceMode.Impulse); // drops any push still going
            if (m_Motor.TryGetComponent(out WalkAbility walk)) walk.ResetMomentum();
        }

        /// <summary>Respawn, teleport, Retry (CoreMovement.ResetMovementForces): out at once.</summary>
        public void Cancel()
        {
            if (Cart != null) GetOut("respawned or teleported");
        }

        /// <summary>Lets go of everything. The cart is told, and carries on by itself.</summary>
        private void GetOut(string reason, bool endOfLine = false)
        {
            MineCart cart = Cart;
            Cart = null;
            if (cart != null && !endOfLine) cart.SendLeave();
            if (m_Motor == null) return;

            m_Motor.SetRideState(false);
            if (m_Motor.RotationOverride == m_Facing) m_Motor.RotationOverride = null;
            if (m_Motor.FinalMoveCalculationOverride == m_Hold) m_Motor.FinalMoveCalculationOverride = m_PreviousMoveOverride;
            m_Facing = null;
            m_Hold = null;
            m_PreviousMoveOverride = null;
            if (cart != null) Debug.Log($"[Mine Carts] Out of '{cart.name}' ({reason}).", this);
        }

        private void JumpOut()
        {
            MineCart cart = Cart;
            Vector3 forward = Facing() * Vector3.forward;
            GetOut("jumped out");
            cart.LetThrough(m_Player);
            // On the cart's floor, JumpAbility (next this frame) makes it an ordinary jump, higher the longer Jump is held; this
            // is for when it can't (tipped up on a ramp).
            Launch(forward * (MineCart.Speed * JumpOutKeptSpeed), JumpOutUpSpeed);
        }

        /// <summary>The cart has hit the end of the rails: out over the front, at its speed.</summary>
        internal void ThrowOut(Vector3 way)
        {
            MineCart cart = Cart;
            if (cart == null) return;
            GetOut("end of the line", endOfLine: true);
            way.y = 0f;
            way = way.sqrMagnitude > 1e-6f ? way.normalized : m_Motor.transform.forward;

            // From just in front of the cart, so they don't fly into the inside of it - or from on top of it, if there's
            // something in the way there.
            float radius = 0.3f, height = 1.9f;
            if (m_Motor.TryGetComponent(out CharacterController body)) { radius = body.radius; height = body.height; }
            Vector3 from = cart.Position + way * (cart.HalfLength + radius + 0.15f) + Vector3.up * 0.4f;
            int solid = Physics.DefaultRaycastLayers & ~LayerMask.GetMask("Player", "PlayerHitBox");
            if (Physics.CheckCapsule(from + Vector3.up * radius, from + Vector3.up * (height - radius), radius, solid, QueryTriggerInteraction.Ignore))
            {
                from = cart.Position + Vector3.up * (cart.RimHeight + 0.1f);
            }
            m_Motor.transform.rotation = Quaternion.LookRotation(way, Vector3.up);
            m_Motor.SetPosition(from, teleport: false);
            cart.LetThrough(m_Player); // after SetPosition, which switches the body's collider off and on
            float angle = ThrowAngle * Mathf.Deg2Rad;
            Launch(way * (MineCart.Speed * Mathf.Cos(angle)), MineCart.Speed * Mathf.Sin(angle));
        }

        /// <summary>Flying: the speed across the ground lasts until landing (like coming off a grind rail); the stick steers.</summary>
        private void Launch(Vector3 across, float up)
        {
            StopMomentum();
            m_Motor.SetVerticalVelocity(up);
            if (m_Motor.TryGetComponent(out WalkAbility walk)) walk.CarryMomentum(across);
        }

        // =====================================================================================
        // Each frame
        // =====================================================================================

        /// <summary>The cart has moved (before the player's own Update): the body goes with it, and the camera comes round.</summary>
        internal void Seat()
        {
            if (Cart == null || m_Motor == null) return;
            m_Motor.SetPosition(Cart.SeatPoint, teleport: false);

            float yaw = Facing().eulerAngles.y;
            float turned = Mathf.SmoothDampAngle(m_CameraYaw, yaw, ref m_CameraVelocity, CameraTurnTime);
            if (m_Player.CoreCamera != null) m_Player.CoreCamera.TurnLook(Mathf.DeltaAngle(m_CameraYaw, turned));
            m_CameraYaw = turned;
        }

        public MovementModifier Process()
        {
            var modifier = new MovementModifier();
            if (Cart == null || m_Motor == null) return modifier;

            int presses = m_Input != null ? m_Input.JumpPressCount : m_SeenJumpPresses;
            bool jumped = presses != m_SeenJumpPresses;
            m_SeenJumpPresses = presses;

            bool eliminated = m_Player != null && m_Player.PlayerState != null && m_Player.PlayerState.LifeState == PlayerLifeState.Eliminated;
            bool takenOver = m_Motor.RotationOverride != m_Facing || m_Motor.FinalMoveCalculationOverride != m_Hold; // a rail, pole or wall grabbed
            if (!Cart.isActiveAndEnabled) GetOut("the cart went away");
            else if (eliminated) GetOut("eliminated");
            else if (takenOver) GetOut("grabbed something else");
            else if (jumped) JumpOut();

            modifier.OverrideGravity = true; // this frame's jump keeps its full speed, like JumpAbility's
            if (Cart != null) m_Motor.SetVerticalVelocity(0f);
            return modifier;
        }
    }
}
