using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Grab-gated wall climbing. Replaces the old WallSlideAbility (cling-and-slide-down, wall jump on
    /// any airborne jump press) entirely: that mechanic has been scrapped per design direction, not
    /// extended - WallSlideAbility.cs has since been deleted from the project along with it.
    ///
    /// New behavior: if the player is holding Grab while airborne and pressing into a climbable wall,
    /// they stick to it and can climb - forward/back moves up/down the wall's surface, left/right
    /// shimmies sideways along it, both at half normal walk speed - draining stamina continuously.
    /// Pressing Jump while attached kicks the player off, exactly like the old wall jump. Releasing
    /// Grab just drops the player into freefall, the same as PoleGrabAbility.
    ///
    /// Surface eligibility is opt-in via the <see cref="ClimbableWall"/> marker component (see
    /// IsSurfaceClimbable) - a wall-angled surface only counts if it (or a parent) carries that
    /// component; everything else, no matter its angle, is rejected. MapColliderSetup adds it
    /// automatically to any per-submesh collider built from "brickwall"-textured map geometry (see
    /// MapColliderSetup.ClimbableKeyword); it can also be added by hand to any other collider.
    ///
    /// Implements both interfaces the Core framework uses to discover behaviour, same as
    /// BalanceBeamAbility / GrindRailAbility / PoleGrabAbility:
    /// - IMovementAbility: added to CoreMovement's per-frame ability list, so it can drive the climb
    ///   movement directly and zero out WalkAbility's contribution while attached.
    /// - IPlayerAddon: added to CorePlayerManager's addon list, for the jump-off input listener and
    ///   life-state cleanup.
    ///
    /// The jump-off is wired directly to the raw "jump pressed" GameEvent (see onJumpPressed below)
    /// rather than going through CorePlayerManager.HandleJump, because that handler only calls
    /// CoreMovement.PerformJump() while grounded - climbing leaves the player ungrounded the whole time,
    /// same reason GrindRailAbility/PoleGrabAbility react to the raw event instead.
    ///
    /// 2026-11-23 (the user: wall jumps felt goofy, and you didn't have to hold Parkour to stay on):
    ///   - Hold to stay on: like the grind rails, the player stays on the wall only while Parkour (Grab) is held -
    ///     letting go lets go of the wall. (It was press-once: the first release was ignored, the second let go.)
    ///   - The wall jump always launches straight away from the wall (its normal, flattened) at
    ///     <see cref="wallJumpOutSpeed"/>, and up as high as <see cref="wallJumpHeight"/>. It was aimed by the camera:
    ///     looking away from the wall threw the player along the camera's forward at the old push (50 in the
    ///     prefab) - up or down with the camera's tilt too - as a decaying force that locked out the stick for most
    ///     of a second; looking at the wall gave a straight-up hop with no push at all.
    ///   - The push-off goes to WalkAbility (WalkAbility.PushOff) instead of an external force, so the stick steers
    ///     right away - except back toward the wall for the first <see cref="wallJumpPushOffSeconds"/>.
    ///   - Grabbing a wall clears WalkAbility's old air velocity (from before the grab); it used to come back after a
    ///     jump or a let-go and carry the player back into the wall.
    ///
    /// 2026-12-09 (Claude, for the user): left/right on the wall follow the CAMERA, like in the air (see
    /// <see cref="cameraRelativeShimmy"/>). With the camera round the far side of a see-through wall, left/right used
    /// to be the character's own and so came out reversed on screen - then flipped back the moment you jumped off.
    /// 2026-12-25 (Claude, for the user - Challenge 16.38 Hang On: gripping the wall from the ground didn't hold against the
    /// fans): being on the ground no longer lets go of the wall by itself. It used to, so a grip taken by running up to a
    /// wall started one frame and ended the next, over and over - it looked like hanging on, but every other frame the
    /// player was just standing there, with the wind (and walking) back on. See <see cref="SteppingOffAtFloor"/>.
    /// 2026-12-01: ledge climb (see TryMantle) - climbing up past the top of a wall pops the player up onto it again;
    /// and the prefab's climb / shimmy speed multipliers went from 1 to 0.67 (Big Arms still doubles them).
    ///
    /// Setup: add this component to a player prefab (CorePlayer or PlatformerPlayer both work) next to
    /// the existing movement abilities, then drag the same GameEvent asset used by CoreInputHandler's
    /// "On Jump Pressed" field into this component's "On Jump Pressed" field. Friendslop > Add Wall
    /// Climb To ... Player does this automatically (see WallClimbSetup.cs).
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class WallClimbAbility : CoreNetworkBehaviour, IMovementAbility, IPlayerAddon
    {
        #region IMovementAbility

        /// <summary>
        /// Priority 8 - needs to run before WalkAbility (0) so it can zero WalkAbility's input while
        /// climbing (see ProcessClimbMovement), same slot PoleGrabAbility uses. Unlike the old
        /// WallSlideAbility, processing order actually matters here since this ability now supplies
        /// its own horizontal movement instead of only touching vertical velocity.
        /// </summary>
        public int Priority => 8;

        /// <summary>Continuous stamina drain is handled directly in Process() below, not via this.</summary>
        public float StaminaCost => 0f;

        #endregion
        private CorePlayerManager corePlayerManager;
        private Camera playerCamera;
        [Header("Wall Detection")]
        [Tooltip("Layers that count as a climbable wall. Defaults to Everything; the surface-angle check below already filters out floors, ceilings and shallow ramps, so most projects can leave this alone.")]
        [SerializeField] private LayerMask wallLayers = ~0;
        [Tooltip("How far out from the character's capsule to check for a wall.")]
        [SerializeField] private float wallCheckDistance = 0.6f;
        [Tooltip("Radius of the check - a small sphere cast rather than a thin raycast, so an imperfectly aimed approach still catches the wall.")]
        [SerializeField] private float wallCheckRadius = 0.15f;
        [Tooltip("How far a surface's normal can lean away from perfectly horizontal (90 degrees from world up) and still count as a wall rather than a floor/ceiling/ramp.")]
        [SerializeField, Range(1f, 45f)] private float maxWallSurfaceAngle = 20f;
        [Tooltip("How directly the player has to be pressing toward the wall to grab it, on the initial attach only. 1 = dead-on, 0 = any glancing contact counts.")]
        [SerializeField, Range(0f, 1f)] private float minPressInto = 0.4f;

        [Header("Climbing")]
        [Tooltip("Vertical climb speed, as a fraction of CoreMovement.moveSpeed.")]
        [SerializeField] private float climbSpeedMultiplier = 0.5f;
        [Tooltip("Sideways shimmy speed along the wall's surface, as a fraction of CoreMovement.moveSpeed.")]
        [SerializeField] private float shimmySpeedMultiplier = 0.5f;
        [Tooltip("On: left/right on the wall are the camera's left/right (screen left moves you screen left, even with the camera on the far side of a see-through wall), like in the air. Off: the character's own left/right (the old behaviour).")]
        [SerializeField] private bool cameraRelativeShimmy = true;
        [SerializeField] private float slideSpeedMultiplier = 1f;
        [Tooltip("Stamina drained per second while stuck to a wall.")]
        [SerializeField] private float staminaCostPerSecond = 10f;
        [Tooltip("Small constant push into the wall (on top of climb/shimmy movement) so the CharacterController doesn't drift off the surface across uneven geometry.")]
        [SerializeField] private float stickForce = 2f;

        [Header("Wall Jump")]
        [Tooltip("Jump height off the wall, using the same v = sqrt(-2 * g * h) formula as a normal jump.")]
        [SerializeField] private float wallJumpHeight = 2.2f;
        [Tooltip("Speed straight away from the wall (meters per second) on a wall jump. From there it's a normal jump: the stick steers.")]
        [SerializeField] private float wallJumpOutSpeed = 8f;
        [Tooltip("For this long after a wall jump the speed away from the wall is kept and the stick can't steer back toward the wall (sideways is fine), so a stick still held at the wall doesn't pull the player straight back onto it.")]
        [SerializeField] private float wallJumpPushOffSeconds = 0.3f;
        [Tooltip("How long after a wall jump before the character can grab a wall again. Stops it immediately re-sticking to the wall it just launched off of.")]
        [SerializeField] private float regrabCooldown = 0.25f;

        [Header("Input Event")]
        [Tooltip("Same GameEvent CoreInputHandler raises on jump press (drag the same asset assigned there). Wired directly here - see the class summary for why.")]
        [SerializeField] private GameEvent onJumpPressed;
        [SerializeField] private GameEvent onGrabPressed;
        [SerializeField] private GameEvent onGrabReleased;
        
        /// <summary>True while actively stuck to and climbing a wall.</summary>
        public bool IsClimbing { get; private set; }

        /// <summary>The outward-facing normal of the wall currently being climbed, valid while <see cref="IsClimbing"/> is true.</summary>
        public Vector3 WallNormal { get; private set; }

        private CoreMovement m_Motor;
        private CharacterController m_Controller;
        private CoreStatsHandler m_CoreStats;
        [SerializeField] private CoreAnimator animationControls;
        private bool m_IsActive = true;
        private bool m_ListenersRegistered;
        private float m_RegrabTimer;
        private bool m_JumpOffPending; // Jump pressed while gripping from the ground: jump off in Process

        #region IMovementAbility

        public void Initialize(CoreMovement movementController)
        {
            m_Motor = movementController;
            m_Controller = m_Motor.GetComponent<CharacterController>();
        }

        public MovementModifier Process()
        {
            var modifier = new MovementModifier();

            if (!m_IsActive || m_Motor == null || m_Controller == null)
            {
                return modifier;
            }

            //the timer should tick even if the ability is blocked
            if (m_RegrabTimer > 0f)
            {
                m_RegrabTimer -= Time.deltaTime;
            }
    
           // 

            if (!IsClimbing)
            {
                if (m_Motor.MovementAbilityActive()) { return modifier; }

                if (m_Motor.IsGrabHeld && m_RegrabTimer <= 0f && TryFindClimbableWall(out Vector3 wallNormal))
                {
                    EnterClimb(wallNormal);
                }

                return modifier;
            }


            // Jump pressed while gripping from the ground (see HandleJumpPressed).
            if (m_JumpOffPending)
            {
                PerformWallJump();
                return modifier;
            }

            // Back on the floor: only stepping away lets go, not just touching it (2026-12-25).
            if (SteppingOffAtFloor())
            {
                ExitClimb();
                return modifier;
            }

            // Hold Parkour to stay on (2026-11-23), like the grind rails.
            if (!m_Motor.IsGrabHeld)
            {
                ExitClimb();
                return modifier;
            }

            float cost = staminaCostPerSecond * Time.deltaTime; //|| !m_Motor.IsGrabHeld
            if (m_CoreStats == null || !m_CoreStats.TryConsumeStat(StatKeys.Stamina, cost, OwnerClientId) )
            {
                ExitClimb();
                return modifier;
            }


            ProcessClimbMovement(ref modifier);
            return modifier;
        }

        /// <summary>
        /// The wall jump is a reactive response to the raw jump-pressed event (see
        /// <see cref="HandleJumpPressed"/>), not a discrete ability meant to be triggered externally.
        /// </summary>
        public bool TryActivate() => false;

        #endregion

        #region IPlayerAddon

        public void Initialize(CorePlayerManager playerManager)
        {
            m_CoreStats = playerManager.CoreStats;
        }

        public void OnPlayerSpawn()
        {
            TryRegisterListener();
            if (IsOwner)
            {
                
            }
        }

        public void OnPlayerDespawn()
        {
            UnregisterListener();
        }

        public void OnLifeStateChanged(PlayerLifeState previousState, PlayerLifeState newState)
        {
            m_IsActive = newState == PlayerLifeState.InitialSpawn || newState == PlayerLifeState.Respawned;

            // 2026-12-01 (critical bug - Through the Middle: killed by a roller while on the wall, the player respawned
            // stuck): this used to set only its own IsClimbing = false, so CoreMovement.IsClimbing (and the facing
            // override) stayed on - WalkAbility stayed off for good, and since this ability thought it wasn't climbing,
            // letting go of Parkour did nothing. ExitClimb clears all of it.
            Cancel();
        }

        /// <summary>
        /// Lets go of the wall at once, with everything that goes with it (CoreMovement's climb state, the facing
        /// override, the animation) and no regrab wait - on death / respawn, and from CoreMovement.ResetMovementForces
        /// (respawn, teleport, Retry, Change Challenge).
        /// </summary>
        public void Cancel()
        {
            ExitClimb();
            m_RegrabTimer = 0f;
            // Belt and braces: never leave the motor thinking we're on a wall.
            if (m_Motor != null && m_Motor.IsClimbing)
            {
                m_Motor.SetClimbState(false);
                m_Motor.RotationOverride = null;
            }
        }

        private void OnDisable()
        {
            Cancel();
        }

        #endregion

        #region Climbing

        /// <summary>
        /// On the ground, with the stick pulled down the wall AND away from it: the player has climbed down to the floor
        /// (or gripped from it) and wants to walk off, so let go even with Parkour still held (2026-12-25). Both are needed:
        /// with the camera on the far side of the wall, "down" on the stick points at the wall and "up" away from it, and
        /// neither running up to it nor climbing from the floor should let go. Otherwise it's letting go of Parkour (or
        /// jumping) that gets off, the same as higher up.
        /// </summary>
        private bool SteppingOffAtFloor()
        {
            return m_Motor.IsGrounded
                   && m_Motor.MoveInput.y < -StepOffInput
                   && Vector3.Dot(GetWorldInputDirection(), WallNormal) > 0f;
        }

        private const float StepOffInput = 0.3f; // how far down the stick has to be pulled

        [Header("Wall Detection")]
        [SerializeField] private float topCheckOffsetY = 1.0f; // Height offset to check above character's origin/hands
        [SerializeField] private LayerMask wallLayer;

        /// <summary>
        /// True when there's no more wall where the player is heading (the stick's direction, about a meter out).
        /// 2026-12-01: the ray only looks as far as the wall itself (<see cref="WallFaceDistance"/> + a margin). It used to
        /// look 5 m, so a taller wall or building a few meters BEHIND the one being climbed (the brick wall behind the
        /// climbing block) counted as more wall - the player then climbed on up into thin air past the top, and whether
        /// the ledge climb happened depended on where along the wall they were.
        /// </summary>
        private bool HasReachedWallEnd(Vector2 rawInput)
        {
            Vector3 origin = transform.position + (transform.up * (rawInput.y)) + (transform.right * (rawInput.x));
            float reach = WallFaceDistance() + WallEndMargin;
            return !Physics.Raycast(origin, -WallNormal, reach, ~0, QueryTriggerInteraction.Ignore);
        }

        private const float WallEndMargin = 0.5f;

        /// <summary>
        /// How far the wall's face is from the player's position (along -WallNormal), measured low down where the wall
        /// certainly is. A player can grab a wall from up to about 0.9 m away and climbing doesn't pull them in, so this
        /// varies from grab to grab.
        /// </summary>
        private float WallFaceDistance()
        {
            float fallback = (m_Controller != null ? m_Controller.radius : 0.3f) + wallCheckDistance;
            Vector3 low = transform.position + Vector3.up * 0.3f;
            if (Physics.Raycast(low, -WallNormal, out RaycastHit hit, fallback + 1f, ~0, QueryTriggerInteraction.Ignore)
                && hit.collider.GetComponentInParent<CorePlayerManager>() == null)
            {
                return hit.distance;
            }
            return fallback;
        }
        [Header("Ledge Climb")]
        [Tooltip("Climbing up past the top of a wall pops the player up onto it when there's floor up there no higher than this above their feet.")]
        [SerializeField] private float mantleMaxHeight = 2.5f;
        [Tooltip("How far above the top the pop lifts the feet, so they clear the edge.")]
        [SerializeField] private float mantleClearance = 0.35f;
        [Tooltip("Speed over the edge onto the top (meters per second), kept for Mantle Forward Seconds.")]
        [SerializeField] private float mantleForwardSpeed = 3.5f;
        [SerializeField] private float mantleForwardSeconds = 0.35f;
        private const float MantleInput = 0.3f; // how far up the stick has to be pushed

        /// <summary>
        /// LEDGE CLIMB (2026-12-01 - the user: climbing a wall like a ladder, e.g. Challenge 32.06, used to pop you up onto
        /// the top; since the 11-23 rework it stopped you at the edge). At the top of the wall with the stick pushed up:
        /// if there's walkable floor just over the edge (a ray down onto the top, a little way into the wall) within
        /// <see cref="mantleMaxHeight"/> of the feet, with room to stand there, the player lets go and is popped up
        /// (just enough to clear the edge, plus <see cref="mantleClearance"/>) and over it (WalkAbility.PushOff) -
        /// with a short regrab lockout so they don't catch the wall again on the way up. False if there's nowhere to go.
        /// </summary>
        private bool TryMantle()
        {
            if (m_Controller == null) return false;
            Vector3 into = -WallNormal;
            into.y = 0f;
            if (into.sqrMagnitude < 0.0001f) return false;
            into.Normalize();

            Vector3 feet = transform.position;
            float radius = m_Controller.radius;
            // Measured from the wall's face, not the player: they may be hanging anywhere up to ~0.9 m off it (2026-12-01).
            float face = WallFaceDistance();
            Vector3 probe = feet + Vector3.up * (mantleMaxHeight + 0.1f) + into * (face + 0.45f);
            if (!Physics.Raycast(probe, Vector3.down, out RaycastHit hit, mantleMaxHeight + 0.6f, ~0, QueryTriggerInteraction.Ignore)) return false;
            if (hit.collider.GetComponentInParent<CorePlayerManager>() != null) return false;
            if (!m_Motor.IsWalkable(hit.normal)) return false;

            float rise = hit.point.y - feet.y;
            if (rise <= 0.05f || rise > mantleMaxHeight) return false;

            // Room to stand up there.
            Vector3 bottom = hit.point + Vector3.up * (radius + 0.05f);
            Vector3 top = hit.point + Vector3.up * Mathf.Max(radius + 0.06f, m_Controller.height - radius);
            int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius * 0.9f, s_Overlaps, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (s_Overlaps[i] != null && s_Overlaps[i].GetComponentInParent<CorePlayerManager>() == null) return false;
            }

            ExitClimb();
            float gravity = Mathf.Abs(m_Motor.gravity * m_Motor.GravityMultiplier);
            m_Motor.ApplyExternalForce(Vector3.zero, ForceMode.Impulse);
            m_Motor.SetVerticalVelocity(Mathf.Sqrt(2f * gravity * (rise + mantleClearance)));
            // Far enough over the edge to stand: the gap to the wall, plus the body, plus a little.
            float overSeconds = Mathf.Clamp((face + radius + 0.35f) / Mathf.Max(0.5f, mantleForwardSpeed), mantleForwardSeconds, 0.9f);
            Walk()?.PushOff(into * mantleForwardSpeed, overSeconds);
            m_RegrabTimer = Mathf.Max(m_RegrabTimer, 0.6f);
            return true;
        }

        /// <summary>+1 or -1: what the stick's left/right is multiplied by on the wall (see ShimmySign).</summary>
        private float m_ShimmySign;

        /// <summary>
        /// How far round the camera has to swing past side-on to the wall before left/right swap (as the dot of the
        /// camera's right with the wall's right). In between, the last direction is kept, so a camera looking along
        /// the wall doesn't flip the controls back and forth.
        /// </summary>
        private const float ShimmyFlipDeadZone = 0.25f;

        /// <summary>
        /// Camera-relative shimmy (2026-12-09): +1 when the camera's right points the same way along the wall as the
        /// character's right (the usual camera behind the player), -1 when it's on the far side of the wall looking
        /// back at the player's front. Always +1 with <see cref="cameraRelativeShimmy"/> off.
        /// </summary>
        private float ShimmySign()
        {
            if (!cameraRelativeShimmy || m_Motor == null) return 1f;

            Vector3 cameraRight = Quaternion.Euler(0f, m_Motor.TargetRotationY, 0f) * Vector3.right; // same yaw WalkAbility steers by
            Vector3 wallRight = transform.right;
            wallRight.y = 0f;
            float dot = wallRight.sqrMagnitude > 0.0001f ? Vector3.Dot(cameraRight, wallRight.normalized) : 1f;

            if (m_ShimmySign == 0f) m_ShimmySign = dot < 0f ? -1f : 1f; // just grabbed: no dead zone
            else if (dot > ShimmyFlipDeadZone) m_ShimmySign = 1f;
            else if (dot < -ShimmyFlipDeadZone) m_ShimmySign = -1f;
            return m_ShimmySign;
        }

        private static readonly Collider[] s_Overlaps = new Collider[16];

        private void ProcessClimbMovement(ref MovementModifier modifier)
        {
            Vector2 rawInput = m_Motor.MoveInput;
            rawInput.x *= ShimmySign(); // camera-relative left/right (2026-12-09)
            if (m_Motor.IsGrounded && rawInput.y < 0f) rawInput.y = 0f; // already at the floor: no further down (2026-12-25)
            // From here on this ability owns the horizontal movement while attached - zero out
            // WalkAbility's contribution before it runs (see the Priority discussion above).
            //m_Motor.SetMoveInput(Vector2.zero);

            // if (rawInput == Vector2.zero) { return; }
            modifier.OverrideGravity = true;
            if (HasReachedWallEnd(rawInput))
            {
                // Climbing up past the top: pop up onto it, ladder style (2026-12-01).
                if (rawInput.y > MantleInput && TryMantle()) return;

                modifier.ArealVelocity = Vector3.zero;
                m_Motor.SetMoveInput(Vector2.zero);
                m_Motor.SetVerticalVelocity(0);
                return;
            }


            Vector3 up = Vector3.up;
            Vector3 alongWall = Vector3.Cross(WallNormal, up).normalized;

            // Big Arms: x2 (CoreMovement.ClimbSpeedMultiplier - Claude, 2026-11-04)
            float vertSpeed = m_Motor.moveSpeed * climbSpeedMultiplier * m_Motor.ClimbSpeedMultiplier;
            float horizSpeed = m_Motor.moveSpeed * shimmySpeedMultiplier * m_Motor.ClimbSpeedMultiplier;
            Vector3 velocity = up * (rawInput.y * vertSpeed) + (transform.right * (rawInput.x * horizSpeed));

            velocity = (Vector3.Cross(-WallNormal, alongWall) * (rawInput.y * vertSpeed)) + (alongWall * (rawInput.x * horizSpeed));

            float magnitude = velocity.magnitude;
            //get a vector that is only along the wall and not going away or into it
            //NOTE: this means climbing walls have to be a flat surface, if we want them to curve at all
            //multiple walls would need to be used, or this logic changed
            velocity = velocity.normalized - WallNormal.normalized;

            velocity = velocity * magnitude;
            velocity = (Vector3.up * vertSpeed * rawInput.y) + (transform.right * horizSpeed * rawInput.x);
            m_Motor.SetVerticalVelocity(velocity.y);
            //because of the way claude handles movement vectors we need to seperate the Y component
            velocity.y = 0;
            modifier.ArealVelocity = velocity;
            
        }


        private void EnterClimb(Vector3 wallNormal)
        {
            if (IsClimbing) { return; }

            WallNormal = wallNormal;
            IsClimbing = true;
            m_JumpOffPending = false;
            m_ShimmySign = 0f; // worked out fresh from the camera on the first climbing frame

            // Forget the air velocity from before the grab: WalkAbility keeps it while it's switched off for the
            // climb, and it used to come back after a jump or a let-go and carry the player back into the wall.
            Walk()?.ResetMomentum();

            if (m_Motor != null)
            {
                m_Motor.SetVerticalVelocity(0f);
                m_Motor.ApplyExternalForce(Vector3.zero,ForceMode.Impulse);
                //NOTE: I think the user should maintain their orientation when wall grabbing
                //starting the wall movement is when the override should kick it, otherwise it should
                //just feel like a quick spiderman stick
                m_Motor.RotationOverride = () => Quaternion.LookRotation(-WallNormal, Vector3.up);
                //m_Motor.RotationOverride = () => Quaternion.LookRotation(transform.forward, Vector3.up);

                m_Motor.SetClimbState(true);
            }
            

            if (Animator())
            {
                Animator().Animator.ResetTrigger(Animator().m_AnimIDTrigger_exitAbility);
                Animator().PlayAnimation(Animator().ANIMATION_wall_hang);
            }
        }

        private void ExitClimb()
        {
            if (!IsClimbing) return;

            IsClimbing = false;
            m_JumpOffPending = false;
            if (m_Motor != null)
            {
                m_Motor.SetClimbState(false);
                m_Motor.RotationOverride = null;
            }
            

            //Set the trigger on the primary animator to exit the ability state
            //unless another movement ability is already firing
            if (Animator() && m_Motor.MovementAbilityActive() == false) 
            {
                
                Animator().SetAnimationTrigger(Animator().m_AnimIDTrigger_exitAbility);
            }
        }

        #endregion

        #region Jump Off

        private void TryRegisterListener()
        {
            if (m_ListenersRegistered || onJumpPressed == null) return;

            onJumpPressed.RegisterListener(HandleJumpPressed);

            m_ListenersRegistered = true;
            //if the events were not set on the prefab skip
            if (onGrabPressed == null || onGrabReleased == null) { return; }
            onGrabPressed.RegisterListener(HandleGrabPressed);
            onGrabReleased.RegisterListener(HandleGrabReleased);
        }

        private void UnregisterListener()
        {
            if (!m_ListenersRegistered || onJumpPressed == null) return;

            onJumpPressed.UnregisterListener(HandleJumpPressed);
            m_ListenersRegistered = false;

            //if the events were not set on the prefab skip
            if (onGrabPressed == null || onGrabReleased == null) { return; }
            onGrabPressed.UnregisterListener(HandleGrabPressed);
            onGrabReleased.UnregisterListener(HandleGrabReleased);
        }

        /// <summary>
        /// The wall jump (2026-11-23): straight away from the wall, whichever way the camera looks - up at
        /// <see cref="wallJumpHeight"/>'s speed and out at <see cref="wallJumpOutSpeed"/> (both x1.5 with Big Arms), then
        /// a normal jump the stick steers (WalkAbility.PushOff).
        /// </summary>
        private void PerformWallJump()
        {
            PlayerActions.Report(m_Motor.gameObject, PlayerAction.WallJump); // counted for wagers (LocalActionTracker)

            Vector3 outward = WallNormal;
            outward.y = 0f;
            if (outward.sqrMagnitude < 0.0001f) outward = -transform.forward;
            outward.Normalize();

            float power = m_Motor.WallJumpMultiplier; // Big Arms: x1.5
            float upSpeed = Mathf.Sqrt(wallJumpHeight * -2f * m_Motor.gravity) * power;

            ExitClimb();
            m_Motor.ApplyExternalForce(Vector3.zero, ForceMode.Impulse); // clears any leftover push
            m_Motor.SetVerticalVelocity(m_Motor.BeginVariableJump(upSpeed)); // higher the longer Jump is held (2026-12-11)
            Walk()?.PushOff(outward * (wallJumpOutSpeed * power), wallJumpPushOffSeconds);
            m_RegrabTimer = regrabCooldown;
        }

        private WalkAbility m_Walk;

        private WalkAbility Walk()
        {
            if (m_Walk == null && m_Motor != null) m_Walk = m_Motor.GetComponent<WalkAbility>();
            return m_Walk;
        }


        #endregion

        #region input
        private void HandleJumpPressed()
        {
            if (!m_IsActive || !IsOwner || m_Motor == null) return;
            if (IsClimbing)
            {
                // Gripping from the ground, the wall jump waits for Process, this frame (2026-12-25): letting go right here
                // would let CorePlayerManager, which hears the same press, see a player standing on the ground and add a
                // normal jump on top.
                if (m_Motor.IsGrounded) m_JumpOffPending = true;
                else PerformWallJump();
                return;
            } 

            
        }
        private void HandleGrabPressed()
        {
            if (!m_IsActive || !IsOwner || m_Motor == null) return;
            if (!IsClimbing) return;

           // if (m_Motor.MovementAbilityActive()) return;

            if (m_RegrabTimer <= 0f && TryFindClimbableWall(out Vector3 wallNormal))
            {
               // EnterClimb(wallNormal);
            }
 
        }
        private void HandleGrabReleased()
        {
            if (!m_IsActive || !IsOwner || m_Motor == null) return;
            if (!IsClimbing) return;
            // Letting go of Parkour lets go of the wall (2026-11-23 - it used to take a second press and release).
            ExitClimb();
        }
        #endregion


        #region Detection

        /// <summary>
        /// Casts toward the wall the player is currently pressing into (in world space) and returns
        /// true if a wall-angled, climbable surface is within range. While already climbing, input
        /// pointed away from any wall (e.g. shimmying with no forward stick held) falls back to
        /// checking straight into the last known wall normal, so a brief lack of input doesn't
        /// immediately drop the player.
        /// </summary>
        private bool TryFindClimbableWall(out Vector3 wallNormal)
        {
            wallNormal = Vector3.zero;

            Vector3 inputDir = GetWorldInputDirection();
            if (inputDir.sqrMagnitude < 0.01f)
            {
                //if (!IsClimbing) return false;
                inputDir = transform.forward;
               // inputDir = -WallNormal;orld 
            }

            Vector3 capsuleCenter = m_Controller.transform.position;// TransformPoint(m_Controller.center);
            // Cast from the capsule's own center, not a point offset out near its surface. This
            // check needs to succeed precisely when the player is pressed flush against a wall - but
            // the character controller's skin width (this project's is 0.02) leaves less real-world
            // clearance than a fixed surface offset assumes, so an origin placed just past the
            // capsule's radius can end up already embedded in the wall's own collider when snugly
            // pressed against it. Physics.SphereCast silently reports no hit for a collider the sphere
            // already overlaps at the start, so an embedded origin made this fail in exactly the
            // moment it needed to succeed. Starting at the center avoids that: it's always outside any
            // external wall, and while it does start inside the player's own CharacterController
            // (itself a Collider), that same "already overlapping" rule means the cast silently skips
            // it too rather than reporting a self-hit, so the sweep still correctly finds the wall the
            // first time the sphere actually reaches it.
            Vector3 castOrigin = capsuleCenter;
            float castDistance = m_Controller.radius + wallCheckDistance;

            if (Physics.SphereCast(castOrigin, wallCheckRadius, inputDir, out RaycastHit hit, castDistance, wallLayers, QueryTriggerInteraction.Ignore))
            {
                float angleFromHorizontalPlane = Vector3.Angle(hit.normal, Vector3.up);

                if (Mathf.Abs(angleFromHorizontalPlane - 90f) > maxWallSurfaceAngle)
                {
                    return false; // too shallow - this is a floor, ceiling or ramp, not a wall
                }
                if (!IsSurfaceClimbable(hit))
                {
                    return false;
                }
                if (!IsClimbing)
                {
                    float pressAmount = Vector3.Dot(inputDir, -hit.normal);
                    //if (pressAmount < minPressInto)
                    //{
                    //    return false; // brushing past the wall, not pressing into it - only checked on initial attach
                    //}
                }

                

                wallNormal = hit.normal;
                return true;

            }

            return false;
            
        }

        /// <summary>
        /// Surface eligibility: only a collider that carries (on itself or a parent) a
        /// <see cref="ClimbableWall"/> marker component counts as climbable. Everything else - including
        /// a Pole's own collider, which never carries this marker - is rejected, keeping wall-climbing
        /// and PoleGrabAbility from fighting over the same object.
        /// </summary>
        private bool IsSurfaceClimbable(RaycastHit hit)
        {
            return hit.collider.GetComponentInParent<ClimbableWall>() != null;
        }

        /// <summary>
        /// Mirrors the direction calculation in WalkAbility so the wall check looks the same way the
        /// player is actually trying to move.
        /// </summary>
        private Vector3 GetWorldInputDirection()
        {
            Vector2 input = m_Motor.MoveInput;
            if (input == Vector2.zero) return Vector3.zero;

            Vector3 inputDirection = new Vector3(input.x, 0f, input.y).normalized;
            switch (m_Motor.directionMode)
            {
                case CoreMovement.MovementDirectionMode.CharacterRelative:
                    return m_Motor.transform.rotation * inputDirection;
                case CoreMovement.MovementDirectionMode.CameraRelative:
                    return Quaternion.Euler(0f, m_Motor.TargetRotationY, 0f) * inputDirection;
                case CoreMovement.MovementDirectionMode.World:
                default:
                    return inputDirection;
            }
        }

        #endregion

        public CoreAnimator Animator()
        {
            if (animationControls == null)
            {
                animationControls = GetComponentInChildren<CoreAnimator>();
            }

            return animationControls;
        }
        public CorePlayerManager CorePlayer()
        {
            if (corePlayerManager == null) { corePlayerManager = GetComponent<CorePlayerManager>(); }
            return corePlayerManager;
        }
        public Camera PlayerCamera()
        {
            //because the the player was not set up to know its camera, use camera.main until
            //the player controller is fixed
            if (playerCamera == null) { playerCamera = Camera.main; }
            return playerCamera;
        }
        
        #region Debug

        private void OnDrawGizmosSelected()
        {
            if (m_Controller == null) return;

            Gizmos.color = IsClimbing ? Color.cyan : new Color(1f, 1f, 1f, 0.3f);
            Vector3 capsuleCenter = m_Controller.transform.TransformPoint(m_Controller.center);
            Gizmos.DrawWireSphere(capsuleCenter, m_Controller.radius + wallCheckDistance);

            if (IsClimbing)
            {
                Gizmos.color = Color.magenta;
                Gizmos.DrawRay(capsuleCenter, WallNormal * 1.5f);
            }
        }

        #endregion
    }
}
