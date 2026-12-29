using System;
using UnityEngine;
using Fusion;
using System.Collections.Generic;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Handles player movement, including walking, sprinting, jumping, and gravity.
    /// This component is built upon a CharacterController and uses a system of <see cref="IMovementAbility"/>
    /// to modularly handle different movement actions like walking, jumping and dashing.
    /// It is responsible for processing inputs and applying movement and rotation.
    ///
    /// Networking (Photon Fusion, Shared mode): only the owning client (State Authority) runs the movement,
    /// in Update, exactly as before. The position/rotation reach everyone else through the Fusion
    /// NetworkTransform on the same object (with "Disable Shared Mode Interpolation" on, since this
    /// component moves the object in Update rather than FixedUpdateNetwork) - this component used to be a
    /// Netcode for GameObjects NetworkTransform itself.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class CoreMovement : CoreNetworkBehaviour
    {
        #region Enums

        /// <summary>
        /// Defines how the player's rotation is coupled with the camera's rotation.
        /// </summary>
        public enum CouplingMode
        {
            /// <summary>
            /// Player rotation is always coupled with the camera's horizontal rotation.
            /// </summary>
            Coupled,
            /// <summary>
            /// Player rotation is coupled with the camera only when there is movement input.
            /// </summary>
            CoupledWhenMoving,
            /// <summary>
            /// Player rotation is independent of the camera; the player faces the direction of movement.
            /// </summary>
            Decoupled
        }

        /// <summary>
        /// Defines the directional space for movement input.
        /// </summary>
        public enum MovementDirectionMode
        {
            /// <summary>
            /// Movement is relative to the world axes (e.g., top-down).
            /// </summary>
            World,
            /// <summary>
            /// Movement is relative to the character's forward direction.
            /// </summary>
            CharacterRelative,
            /// <summary>
            /// Movement is relative to the camera's forward direction.
            /// </summary>
            CameraRelative
        }

        #endregion

        #region Fields & Properties

        [Header("Movement Settings")]
        [Tooltip("Determines the directional context for movement input.")]
        public MovementDirectionMode directionMode = MovementDirectionMode.CameraRelative;
        [Tooltip("Base movement speed.")]
        public float moveSpeed = 4.0f;
        [Tooltip("Movement speed when sprinting.")]
        public float sprintSpeed = 6.0f;
        [Tooltip("How quickly the character rotates to the target direction. Lower values are faster.")]
        public float rotationSmoothTime = 0.1f;
        [Tooltip("The rate of acceleration and deceleration.")]
        public float speedChangeRate = 10.0f;
        [Tooltip("How quickly external forces decay. Higher values mean faster decay.")]
        public float forceDecayRate = 5f;

        [Header("Speed Cap")]
        [Tooltip("Hard cap on the player's speed, in run speeds (moveSpeed): nothing moves the player faster than this across the ground, or up or down. A catch-all for energized rails (which never run out of stamina, so keep speeding up) and any physics bug or exploit. Rocket Shoes don't raise it.")]
        [Min(1f)]
        [SerializeField] private float maxSpeedRunMultiples = 5f;

        [Header("Gravity and Jump Settings")]
        [Tooltip("The force of gravity applied to the character.")]
        public float gravity = -15.0f;
        [Tooltip("The height the character can jump.")]
        public float jumpHeight = 1.2f;

        /// <summary>
        /// Multiplies walk and sprint speed (WalkAbility) - 1 = normal. Rocket Shoes set it for their duration
        /// (ItemEffects). Rails, climbing and poles, which also scale off moveSpeed, aren't affected.
        /// </summary>
        public float RunSpeedMultiplier { get; set; } = 1f;

        /// <summary>
        /// Multiplies the height of the jump off the ground (JumpAbility) - 1 = normal. Spring Shoes set it for
        /// their duration (ItemEffects). Rail, pole and double jumps aren't affected.
        /// </summary>
        public float JumpHeightMultiplier { get; set; } = 1f;

        /// <summary>
        /// Multiplies gravity as it pulls the player down - 1 = normal. Gravity Boots set it to 3 (ItemEffects).
        /// Jump take-off speeds are still worked out from the plain <see cref="gravity"/>, so with it raised
        /// every jump is lower and shorter, and falls are faster.
        /// </summary>
        public float GravityMultiplier { get; set; } = 1f;

        [Header("Variable Jump Height")]
        [Tooltip("Jumps go higher the longer Jump is held (like Sonic): the ground, double, rail and wall jumps. Pole jumps are fixed.")]
        public bool variableJumpHeight = true;

        [Tooltip("How high a quick tap goes, as a fraction of the full (held) jump.")]
        [Range(0.05f, 1f)]
        public float tapJumpHeightFraction = 0.3f;

        [Tooltip("How long holding Jump keeps lifting, as a fraction of the old fixed jump's rise time. Holding for all of it gives the full height.")]
        [Range(0.1f, 1f)]
        public float jumpHoldWindowFraction = 0.5f;

        [Header("Jump Timing")]
        [Tooltip("Landing jump buffer (seconds): Jump pressed in the air is saved and done on landing if the player will touch walkable ground within this long (worked out from fall speed and gravity).")]
        [Range(0f, 0.5f)]
        [SerializeField] private float landingJumpWindow = 0.12f;

        [Tooltip("Extra seconds a saved landing jump waits for the landing, in case the prediction was a little off (slopes, moving platforms).")]
        [Range(0f, 0.5f)]
        [SerializeField] private float bufferedJumpGrace = 0.08f;

        [Tooltip("Coyote time (seconds): Jump pressed this soon after walking off an edge still counts as a jump off the ground.")]
        [Range(0f, 0.5f)]
        [SerializeField] private float coyoteTime = 0.05f;

        [Header("Ice Jump")]
        [Tooltip("Jumping off ice waits this long (seconds), with the player crouched, before they leave the ground - so hopping isn't a way round slippery floors. 0.25 = 15 frames at 60 fps (2026-12-21: 0.1 was too short to feel). 0 = off. Slippery Boots make every floor ice; Magnet Boots make none of them.")]
        [Range(0f, 1f)]
        [SerializeField] private float iceJumpDelay = 0.25f;

        [Tooltip("Floors with less grip than this count as ice for the Ice Jump Delay (1 = normal ground; PM_Ice is 0.01). It's the grip after items, so Slippery / Magnet Boots count.")]
        [Range(0f, 1f)]
        [SerializeField] private float iceJumpMaxGrip = 0.5f;

        /// <summary>
        /// Item limits on <see cref="GroundGrip"/>: it's the surface's own grip (<see cref="SurfaceGrip"/>)
        /// clamped between these. Slippery Boots lower the ceiling to ice's grip (every floor is ice); Magnet
        /// Boots raise the floor to 1 (no floor is slippery). 0 and 1 = no change.
        /// </summary>
        public float GroundGripFloor { get; set; } = 0f;
        public float GroundGripCeiling { get; set; } = 1f;

        /// <summary>Multiplies the launch off a pole or bar when jumping off it - 1 = normal. Big Arms: 2.</summary>
        public float PoleLaunchMultiplier { get; set; } = 1f;

        /// <summary>Multiplies wall-climbing speed (up and sideways) - 1 = normal. Big Arms: 2.</summary>
        public float ClimbSpeedMultiplier { get; set; } = 1f;

        /// <summary>Multiplies the power of jumps off a climbing wall - 1 = normal. Big Arms: 1.5.</summary>
        public float WallJumpMultiplier { get; set; } = 1f;

        [Header("Ground Check")]
        [Tooltip("Vertical offset for the ground check sphere.")]
        [SerializeField] private float groundedOffset = -0.14f;
        [Tooltip("Radius of the ground check sphere.")]
        [SerializeField] private float groundedRadius = 0.28f;
        [Tooltip("Layers considered as ground.")]
        public LayerMask groundLayers;

        [Header("Slope Handling")]
        [Tooltip("Steepest surface (degrees from level) that counts as ground you can stand and walk on. Steeper is a wall: you slide off it and can't walk up it (2026-11-18 - the CharacterController's own Slope Limit was 89, so near-vertical things like a leaning tree trunk could be walked up).")]
        // 50 -> 55.74 (2026-12-02): Total Editor's corner ramp pieces slope at 54.74 degrees (their face points up the
        // cube's diagonal: arccos(1/sqrt(3))), steeper than the 45-degree straight ramps - the cobblestone ramp in
        // Dinosaur Zoo is made of them and couldn't be walked up. The user: "1 more than whatever this angle is".
        // 2026-12-07: renamed from maxWalkableSlope. Neither 55.74 nor a later 60 ever reached the game: CorePlayer.prefab
        // never saved the field, and the Editor keeps a loaded prefab's values across script reloads, so the player kept
        // the 50 it had when the field was added (the Inspector showed 50) - and so did builds. A new name starts fresh
        // from the value here. Back to the user's 55.74 ("1 more than whatever this angle is").
        [SerializeField] private float walkableSlopeLimit = 55.74f;
        [Tooltip("Extra downward force applied when on slopes to prevent bouncing.")]
        [SerializeField] private float slopeForce = 5f;
        [Tooltip("Multiplier for raycast length when detecting slopes.")]
        [SerializeField] private float slopeForceRayLength = 1.5f;

        [Header("Movement Control")]
        [Tooltip("Enables or disables the application of movement from abilities and gravity. When disabled, the character will not move.")]
        [SerializeField] private bool isMovementEnabled = true;
        [Tooltip("Optional transform to apply rotation to. If null, rotation is applied to this transform. Useful for root motion animations.")]
        [SerializeField] private Transform rotationTransform;

        // The Fusion NetworkTransform that syncs this character's position/rotation (see the class summary).
        private NetworkTransform m_NetworkTransform;

        /// <summary>
        /// Allows external scripts to override the character's rotation logic.
        /// If set, this function will be used to determine the target rotation.
        /// </summary>
        public Func<Quaternion> RotationOverride { get; set; }

        /// <summary>
        /// Allows an external script to completely override the final movement vector calculation.
        /// The input is the movement vector (including delta time) calculated by CoreMovement's abilities and gravity.
        /// The output should be the final vector to pass to CharacterController.Move().
        /// If set, this function is responsible for ALL final motion calculations, including platform inertia.
        /// </summary>
        public Func<Vector3, Vector3> FinalMoveCalculationOverride { get; set; }

        /// <summary>
        /// Gets a value indicating whether the character is currently on the ground.
        /// </summary>
        public bool IsGrounded { get; private set; }

        /// <summary>
        /// Grip multiplier for whatever the character is currently standing on, taken from that
        /// ground collider's PhysicMaterial.dynamicFriction. 1 = normal grip (default when ungrounded
        /// or the ground collider has no PhysicMaterial assigned); lower values mean a more slippery
        /// surface (e.g. ice). Movement abilities can multiply their ground acceleration/deceleration
        /// by this to get a sliding feel on low-grip surfaces.
        /// </summary>
        public float GroundGrip { get; private set; } = 1f;

        /// <summary>
        /// The grip of the surface itself (its PhysicMaterial), before any item changes it (see
        /// <see cref="GroundGripFloor"/>) - 1 when ungrounded or the surface has no PhysicMaterial. "Is this
        /// really ice?" (the ice wagers) reads this.
        /// </summary>
        public float SurfaceGrip { get; private set; } = 1f;

        /// <summary>
        /// The <see cref="MovingPlatform"/> the character is standing on, or null. While grounded on one, the
        /// character is moved along with it every frame (<see cref="CarryWithPlatform"/>).
        /// </summary>
        public MovingPlatform GroundPlatform { get; private set; }

        /// <summary>
        /// When set to a non-trivial horizontal direction, ApplyRotation will turn the character to
        /// face this direction instead of deriving facing from the actual horizontal velocity. This
        /// lets facing/animation respond instantly to input even while translation is still easing
        /// toward a new direction (e.g. sliding on ice) - the classic cartoon "legs spinning, body
        /// still sliding the old way" look. Set back to null to fall back to velocity-based facing.
        /// Only consulted in the default (Decoupled) rotation mode; ignored while RotationOverride or
        /// camera-coupled rotation is active.
        /// </summary>
        public Vector3? FacingDirectionOverride { get; set; }

        /// <summary>
        /// Gets a value indicating whether the character is currently on a slope.
        /// </summary>
        public bool IsOnSlope { get; private set; }

        /// <summary>
        /// Gets the time when the character was last on the ground. Useful for implementing jump grace periods (coyote time).
        /// </summary>
        public float TimeLastGrounded => m_TimeLastGrounded;

        /// <summary>
        /// Gets the time elapsed since the character last landed on the ground.
        /// </summary>
        public float TimeSinceLanded => m_TimeSinceLanded;

        /// <summary>
        /// Gets the character's current vertical velocity.
        /// </summary>
        public float VerticalVelocity => m_VerticalVelocity;

        /// <summary>
        /// Gets the character's current horizontal speed.
        /// </summary>
        public float CurrentSpeed => new Vector3(m_ArealVelocity.x, 0.0f, m_ArealVelocity.z).magnitude;

        /// <summary>Last frame's velocity across the ground (the Jetpack reads it). The player's own - a fan's wind isn't in it (see <see cref="Wind"/>).</summary>
        public Vector3 HorizontalVelocity => new Vector3(m_ArealVelocity.x, 0.0f, m_ArealVelocity.z);

        /// <summary>
        /// The hard cap on the player's speed (m/s): <see cref="maxSpeedRunMultiples"/> (5) x run speed, 45 m/s at 9 m/s.
        /// CoreMovement holds every move to it across the ground and up/down separately; GrindRail2Ability holds rail speed to it.
        /// </summary>
        public float MaxSpeed => Mathf.Max(0.1f, moveSpeed * maxSpeedRunMultiples);

        /// <summary>The fans' wind blowing on the player this frame (m/s, added to their own velocity) - see <see cref="Fan"/>.</summary>
        public Vector3 Wind { get; private set; }

        /// <summary>Where the wind is measured: the middle of the body.</summary>
        public Vector3 WindSamplePoint => m_CharacterController != null
            ? transform.TransformPoint(m_CharacterController.center)
            : transform.position + Vector3.up;

        /// <summary>The fans' wind at the body right now (m/s; Fan.WindAt with this player's run speed). Rails use it too.</summary>
        public Vector3 SampleWind() => Fan.WindAt(WindSamplePoint, moveSpeed);

        /// <summary>
        /// Gets the magnitude of the movement input (0 for no input, 1 for full input).
        /// </summary>
        public float InputMagnitude => MoveInput.magnitude;

        /// <summary>
        /// Gets the raw movement input vector.
        /// </summary>
        public Vector2 MoveInput { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the character is currently sprinting.
        /// </summary>
        public bool IsSprinting { get; private set; }
        public bool IsGrinding { get; private set; }

        /// <summary>
        /// Gliding (the Glider item, GlideAbility - 2026-11-08): WalkAbility stands aside, as it does for a
        /// rail, wall or pole. Not counted by <see cref="MovementAbilityActive"/>, so the glide can still hand
        /// over to a rail, wall or pole grabbed mid-air.
        /// </summary>
        public bool IsGliding { get; private set; }

        /// <summary>Riding a zoo dinosaur (DinosaurRider, 2026-11-08) or a mine cart (MineCartRider, 2026-12-28). Counts as a movement ability, like a rail or pole.</summary>
        public bool IsRiding { get; private set; }
        public bool IsClimbing { get; private set; }
        public bool IsPoleGrabbing { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the Grab button is currently held. On its own this does
        /// nothing - see <see cref="PoleGrabAbility"/> and <see cref="WallClimbAbility"/>, which read
        /// this to decide whether to snap onto a nearby pole/wall (and drain stamina while attached).
        /// </summary>
        public bool IsGrabHeld { get; private set; }

        /// <summary>
        /// Gets the target rotation on the Y-axis, usually driven by the camera.
        /// </summary>
        public float TargetRotationY { get; private set; }

        /// <summary>
        /// Gets a value indicating whether a jump has been requested this frame.
        /// </summary>
        public bool JumpRequested { get; private set; }

        /// <summary>
        /// The ice jump's wind-up has just finished (this frame only, with <see cref="JumpRequested"/>): JumpAbility jumps
        /// even if the player slid off an edge during it, so the press is never lost.
        /// </summary>
        public bool IceJumpDue { get; private set; }

        /// <summary>Jump was pressed on ice and the player is crouched, waiting to take off (<see cref="iceJumpDelay"/>).</summary>
        public bool IsIceJumpWindingUp => m_IceJumpAt >= 0f;

        /// <summary>
        /// Show the crouch before an ice jump (JumpCrouchPose): this player's own wind-up, or - for someone else's player -
        /// what their owner last sent.
        /// </summary>
        public bool ShowJumpCrouch => IsOwner ? IsIceJumpWindingUp : IsSpawned && NetJumpCrouch;

        /// <summary>The owner is winding up an ice jump - so everyone sees the crouch.</summary>
        [Networked] private NetworkBool NetJumpCrouch { get; set; }

        /// <summary>When the ice jump's wind-up ends (Time.time), or -1 when there isn't one.</summary>
        private float m_IceJumpAt = -1f;
        private JumpAbility m_JumpAbility;

        /// <summary>
        /// Gets or sets a value indicating whether movement is enabled. If false, the CharacterController.Move method will not be called.
        /// </summary>
        public bool IsMovementEnabled { get => isMovementEnabled; set => isMovementEnabled = value; }

        /// <summary>
        /// True if a variable-intensity action was released this frame.
        /// Reset automatically at the end of each frame in LateUpdate.
        /// </summary>
        public bool VariableActionReleasedThisFrame { get; private set; }

        /// <summary>
        /// Gets or sets the player's rotation coupling mode.
        /// </summary>
        public CouplingMode PlayerRotationMode { get; set; } = CouplingMode.Decoupled;

        /// <summary>
        /// Gets the last non-zero horizontal movement direction.
        /// </summary>
        public Vector3 LastMoveDirection { get; private set; }

        /// <summary>
        /// Gets the rotation transform.
        /// </summary>
        public Transform RotationTransform => rotationTransform;

        private CharacterController m_CharacterController;
        private List<IMovementAbility> m_Abilities = new List<IMovementAbility>();
        private float m_VerticalVelocity;
        private float m_RotationVelocity;
        private Vector3 m_ArealVelocity;
        private readonly float m_TerminalVelocity = 53.0f;
        private Vector3 m_ExternalForce;
        private float m_TimeLastGrounded;
        private float m_TimeSinceLanded;
        private float m_InitialGravity;

        #endregion

        #region Events

        /// <summary>
        /// Event invoked when the character lands on the ground.
        /// The Vector3 payload contains the vertical velocity at the moment of landing.
        /// </summary>
        public event Action<Vector3> OnLanded;

        /// <summary>
        /// Event invoked when the character's grounded state changes.
        /// The bool payload is true if grounded, false otherwise.
        /// </summary>
        public event Action<bool> OnGroundedStateChanged;

        #endregion

        #region Unity Methods

        private void Awake()
        {
            m_CharacterController = GetComponent<CharacterController>();
            m_NetworkTransform = GetComponent<NetworkTransform>();
            m_InitialGravity = gravity;

            // The prefab's Slope Limit is 89 (anything short of a sheer wall could be walked up). No steeper than ground is.
            SyncSlopeLimit();

            // Discover and initialize all movement abilities
            m_Abilities = new List<IMovementAbility>(GetComponents<IMovementAbility>());

            foreach (var ability in m_Abilities)
            {
                ability.Initialize(this);
            }

            // Sort abilities by priority to ensure correct processing order
            m_Abilities.Sort((a, b) => b.Priority.CompareTo(a.Priority));

            // The crouch before an ice jump (2026-12-17), on whichever model's Animator the player has.
            m_JumpAbility = GetComponent<JumpAbility>();
            JumpCrouchPose.Attach(this, GetComponentInChildren<Animator>(true));
        }

        /// <summary>The CharacterController's Slope Limit follows <see cref="walkableSlopeLimit"/> (also when it's changed in the Inspector in play mode).</summary>
        private void SyncSlopeLimit()
        {
            if (m_CharacterController != null && !Mathf.Approximately(m_CharacterController.slopeLimit, walkableSlopeLimit))
                m_CharacterController.slopeLimit = walkableSlopeLimit;
        }

        private void Update()
        {
            SyncSlopeLimit();
            if (!IsOwner) return;
            // Update landing timer when grounded
            if (IsGrounded)
            {
                m_TimeSinceLanded += Time.deltaTime;
            }

            SyncJumpCrouch();

            if (!isMovementEnabled && MovementAbilityActive() == false)
            {
                m_IceJumpAt = -1f; // frozen (countdown, menus): no jump left waiting to go off afterwards

                // If movement is disabled, we still want to apply gravity and ground checks to prevent floating.
                CarryWithPlatform(); // before the ground check - see the other branch
                GroundedCheck();
                if (m_VerticalVelocity < m_TerminalVelocity)
                {
                    m_VerticalVelocity += gravity * GravityMultiplier * Time.deltaTime;
                }
                m_VerticalVelocity = Mathf.Clamp(m_VerticalVelocity, -MaxSpeed, MaxSpeed); // the hard speed cap
                Wind = Vector3.zero;
                if (m_CharacterController.enabled)
                {
                    Vector3 verticalMove = new Vector3(0, m_VerticalVelocity, 0) * Time.deltaTime;
                    if (!float.IsNaN(verticalMove.x) && !float.IsNaN(verticalMove.y) && !float.IsNaN(verticalMove.z))
                    {
                        m_CharacterController.Move(verticalMove);
                    }
                }
                return;
            }

            // Carried first, by what we were standing on last frame (2026-12-21): the platform has already moved this frame, so
            // checking the ground first lost a fast-sinking one (a ski lift chair going down the mountain drops further than the
            // ground check reaches in a frame) and the rider fell off; and a rising one pushed up into the feet before they
            // were carried, a jitter.
            CarryWithPlatform();
            GroundedCheck();
            TakeBufferedJump();
            TakeIceJump();
            ProcessAbilities();
        }

        /// <summary>
        /// Standing on a moving platform: move with it. The platforms have already moved this frame
        /// (MovingPlatformRunner runs first), so this is exactly how far the floor under the feet went - at the feet, so a
        /// platform that turns (a ski lift chair going round, 2026-12-21) carries the rider round with it.
        /// </summary>
        private void CarryWithPlatform()
        {
            if (!IsGrounded || GroundPlatform == null || MovementAbilityActive()) return;
            if (m_CharacterController == null || !m_CharacterController.enabled) return;

            Vector3 delta = GroundPlatform.DeltaAt(transform.position);
            if (delta.sqrMagnitude < 1e-10f || float.IsNaN(delta.x) || float.IsNaN(delta.y) || float.IsNaN(delta.z)) return;
            m_CharacterController.Move(delta);
        }

        private void LateUpdate()
        {
            if (!IsOwner) return;

            // Reset jump request at the end of the frame
            JumpRequested = false;
            IceJumpDue = false;
            VariableActionReleasedThisFrame = false;
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Sets the movement input for the character.
        /// </summary>
        /// <param name="direction">The 2D movement input vector.</param>
        public void SetMoveInput(Vector2 direction) => MoveInput = direction;

        /// <summary>
        /// Sets the sprinting state of the character.
        /// </summary>
        /// <param name="isSprinting">True to enable sprinting, false otherwise.</param>
        public void SetSprintState(bool isSprinting) => IsSprinting = isSprinting;
        public void SetGrindState(bool isGrinding) => IsGrinding = isGrinding;
        public void SetGlideState(bool isGliding) => IsGliding = isGliding;
        public void SetRideState(bool isRiding) => IsRiding = isRiding;
        public void SetClimbState(bool isClimbing) => IsClimbing = isClimbing;
        public void SetPoleGrabState(bool isPoleGrabbing) => IsPoleGrabbing = isPoleGrabbing;
        /// <summary>
        /// Sets whether the Grab button is currently held.
        /// </summary>
        /// <param name="isHeld">True while Grab is held, false otherwise.</param>
        public void SetGrabState(bool isHeld) => IsGrabHeld = isHeld;

        /// <summary>
        /// Sets the target rotation for the character, typically from the camera's horizontal angle.
        /// </summary>
        /// <param name="yAngle">The target Y-axis rotation angle.</param>
        public void SetTargetRotation(float yAngle) => TargetRotationY = yAngle;

        /// <summary>
        /// Flags that a jump should be performed on the next ability process - or, on ice, starts the wind-up and the
        /// jump comes <see cref="iceJumpDelay"/> later (2026-12-17).
        /// </summary>
        public void PerformJump()
        {
            if (TryStartIceJump()) return;
            JumpRequested = true;
        }

        /// <summary>
        /// Directly sets the character's vertical velocity.
        /// </summary>
        /// <param name="newVerticalVelocity">The new vertical velocity value.</param>
        public void SetVerticalVelocity(float newVerticalVelocity)
        {
            m_VerticalVelocity = newVerticalVelocity;
        }

        /// <summary>
        /// Applies an external, instantaneous force to the character. The force will decay over time based on forceDecayRate.
        /// This should only be called on the owner's instance.
        /// </summary>
        /// <param name="force">The force vector to apply.</param>
        /// <param name="forceMode">The type of force. Only Impulse is currently supported for additive force.</param>
        public void ApplyExternalForce(Vector3 force, ForceMode forceMode)
        {
            if (!IsOwner) return;
            if (force == Vector3.zero)
            {
                m_ExternalForce = Vector3.zero;
                return;
            }

            if (forceMode == ForceMode.Impulse)
            {
                m_ExternalForce += force;
            }
            else // Other modes like ForceMode.Force can be handled here if needed.
            {
                m_ExternalForce += force * Time.deltaTime;
            }
        }

        /// <summary>
        /// Sets the character's position, disabling and re-enabling the CharacterController to avoid issues.
        /// </summary>
        /// <param name="position">The target position.</param>
        /// <param name="teleport">If true, tells the Fusion NetworkTransform this is a teleport, so other clients snap instead of interpolating.</param>
        public void SetPosition(Vector3 position, bool teleport = true)
        {
            if (m_CharacterController != null && m_CharacterController.enabled)
            {
                m_CharacterController.enabled = false;
                transform.position = position;
                m_CharacterController.enabled = true;
            }
            else
            {
                transform.position = position;
            }

            if (IsOwner && teleport && m_NetworkTransform != null)
            {
                m_NetworkTransform.Teleport(position, transform.rotation);
            }
        }

        /// <summary>
        /// Adds a new movement ability to the character at runtime.
        /// The ability is initialized and the processing order is updated based on priority.
        /// </summary>
        /// <param name="newAbility">The instance of the ability script (which must be an IMovementAbility and MonoBehaviour) to add.</param>
        public void AddAbility(IMovementAbility newAbility)
        {
            if (newAbility == null || m_Abilities.Contains(newAbility))
            {
                return;
            }

            m_Abilities.Add(newAbility);
            newAbility.Initialize(this);
            // Re-sort the list to maintain priority order
            m_Abilities.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        }

        /// <summary>
        /// Checks if the character currently has a specific movement ability.
        /// </summary>
        /// <typeparam name="T">The type of the ability to check for.</typeparam>
        /// <returns>True if an ability of the specified type is active, false otherwise.</returns>
        public bool HasAbility<T>() where T : class, IMovementAbility
        {
            for (int i = 0; i < m_Abilities.Count; i++)
            {
                if (m_Abilities[i] is T)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Removes a movement ability from the character at runtime and destroys its component.
        /// </summary>
        /// <typeparam name="T">The type of the ability to remove.</typeparam>
        /// <returns>True if the ability was found and removed, false otherwise.</returns>
        public bool RemoveAbility<T>() where T : class, IMovementAbility
        {
            IMovementAbility abilityToRemove = null;
            for (int i = 0; i < m_Abilities.Count; i++)
            {
                if (m_Abilities[i] is T)
                {
                    abilityToRemove = m_Abilities[i];
                    break;
                }
            }

            if (abilityToRemove != null)
            {
                m_Abilities.Remove(abilityToRemove);
                // The ability is a MonoBehaviour component attached to this GameObject.
                // Destroy the component to trigger its OnDestroy for cleanup.
                if (abilityToRemove is MonoBehaviour component)
                {
                    Destroy(component);
                }
                return true;
            }

            return false;
        }

        /// <summary>
        /// Attempts to activate a specific movement ability by type.
        /// </summary>
        /// <typeparam name="T">The type of the movement ability to activate.</typeparam>
        /// <returns>True if the ability was found and successfully activated, false otherwise.</returns>
        public bool TryActivateAbility<T>() where T : class, IMovementAbility
        {
            foreach (var ability in m_Abilities)
            {
                if (ability is T typedAbility)
                {
                    return typedAbility.TryActivate();
                }
            }
            return false;
        }

        /// <summary>
        /// Gets the stamina cost of a specific movement ability.
        /// </summary>
        /// <typeparam name="T">The type of the movement ability.</typeparam>
        /// <returns>The stamina cost of the ability, or 0 if not found.</returns>
        public float GetAbilityStaminaCost<T>() where T : class, IMovementAbility
        {
            foreach (var ability in m_Abilities)
            {
                if (ability is T typedAbility)
                {
                    return typedAbility.StaminaCost;
                }
            }
            return 0f;
        }

        /// <summary>
        /// Sets the character's parent to a new NetworkObject, handling network synchronization.
        /// Pass null to remove the current parent.
        /// </summary>
        /// <param name="newParent">The NetworkObject to parent to, or null to clear the parent.</param>
        public void SetParent(NetworkObject newParent)
        {
            // Only the owner can change parenting. (The Fusion NetworkTransform syncs the parent when its
            // "Sync Parent" option is on and the new parent is itself a networked object.)
            if (!IsOwner)
            {
                return;
            }

            if (newParent != null)
            {
                Debug.Log("Setting parent to: " + newParent.name, this);
                transform.SetParent(newParent.transform, true);
                isMovementEnabled = false;
            }
            else
            {
                transform.SetParent(null, true);
            }
        }

        /// <summary>
        /// Sets the movement direction mode. Should only be called by the owner.
        /// </summary>
        public void SetDirectionMode(MovementDirectionMode mode)
        {
            if (!IsOwner) return;
            directionMode = mode;
        }

        /// <summary>
        /// Called when a variable-intensity action (like jump, charge attack, etc.) is released.
        /// Used by abilities that modify their effect based on hold duration.
        /// </summary>
        public void OnVariableActionReleased()
        {
            VariableActionReleasedThisFrame = true;
        }

        /// <summary>
        /// Sets the transform to apply rotation to. Useful for root motion animations where rotation should be applied to the animator's transform.
        /// </summary>
        /// <param name="targetTransform">The transform to apply rotation to. Pass null to use this transform.</param>
        public void SetRotationTransform(Transform targetTransform)
        {
            rotationTransform = targetTransform;
        }

        /// <summary>
        /// Resets all movement forces (vertical velocity, external forces, areal velocity) and restores gravity to its initial value.
        /// Useful when respawning a player to ensure clean state.
        /// </summary>
        public void ResetMovementForces()
        {
            m_VerticalVelocity = 0f;
            m_ExternalForce = Vector3.zero;
            m_ArealVelocity = Vector3.zero;
            gravity = m_InitialGravity;

            // WalkAbility keeps its own running / air velocity (and a grind rail's carried speed) - a respawn,
            // teleport or Retry stops that too (2026-11-05: respawning mid-fall kept the old momentum).
            if (m_Walk == null) m_Walk = GetComponent<WalkAbility>();
            if (m_Walk != null) m_Walk.ResetMomentum();

            m_BufferedJumpUntil = -1f;
            m_JumpLifting = false;
            m_IceJumpAt = -1f;

            // A glide stops dead too, and a dinosaur ride ends (2026-11-08).
            if (TryGetComponent(out GlideAbility glide)) glide.Cancel();
            if (TryGetComponent(out DinosaurRider rider)) rider.Cancel();
            if (TryGetComponent(out MineCartRider cartRider)) cartRider.Cancel(); // 2026-12-28

            // And whatever the player was holding on to lets go (2026-12-01 - a death on a climbing wall left the player
            // stuck in the climb after respawning): walls, rails, poles, bars, beams. Each lets go properly (its own state,
            // animation, facing); then, whatever happened, nothing still claims the player.
            ReleaseHolds();
        }

        /// <summary>
        /// Every grab / ride ability lets go at once (respawn, teleport, Retry, Change Challenge - via
        /// <see cref="ResetMovementForces"/>), and the movement states they set are cleared, so the player can always move
        /// again afterwards. A new ability that holds the player (sets one of these states) should get a Cancel here.
        /// </summary>
        public void ReleaseHolds()
        {
            if (TryGetComponent(out WallClimbAbility climb)) climb.Cancel();
            if (TryGetComponent(out GrindRail2Ability rail2)) rail2.Cancel();
            if (TryGetComponent(out GrindRailAbility rail)) rail.Cancel();
            if (TryGetComponent(out PoleSwing2Ability bar)) bar.Cancel();
            if (TryGetComponent(out PoleGrabAbility pole)) pole.Cancel();
            if (TryGetComponent(out BalanceBeamAbility beam)) beam.Cancel();

            IsGrinding = false;
            IsClimbing = false;
            IsPoleGrabbing = false;
            IsRiding = false;
            RotationOverride = null;
        }

        private WalkAbility m_Walk;

        #endregion

        #region Private Methods

        /// <summary>
        /// Processes all movement abilities and applies their resulting modifiers to the CharacterController.
        /// </summary>
        private void ProcessAbilities()
        {
            var finalModifier = new MovementModifier();

            // Accumulate movement modifications from all abilities
            foreach (var ability in m_Abilities)
            {
                var modifier = ability.Process();
                finalModifier.ArealVelocity += modifier.ArealVelocity;
                finalModifier.OverrideGravity |= modifier.OverrideGravity;
            }

            if (m_ExternalForce.magnitude > forceDecayRate * Time.deltaTime)
            {
                finalModifier.ArealVelocity += m_ExternalForce;
                m_ExternalForce = Vector3.Lerp(m_ExternalForce, Vector3.zero, forceDecayRate * Time.deltaTime);
            }
            else
            {
                m_ExternalForce = Vector3.zero;
            }

            // The hard speed cap (2026-12-19): never faster than MaxSpeed (5 x run speed) across the ground.
            finalModifier.ArealVelocity = CapHorizontal(finalModifier.ArealVelocity);
            m_ArealVelocity = finalModifier.ArealVelocity;

            // Fans (Fan, 2026-12-19): their wind is added on top of the player's own velocity - not while climbing,
            // on a pole or rail (GrindRail2Ability adds the wind along the rail itself), or riding a dinosaur.
            Wind = MovementAbilityActive() || FinalMoveCalculationOverride != null ? Vector3.zero : SampleWind();

            // Store the last known movement direction
            var horizontalVelocity = new Vector3(-m_ArealVelocity.x, 0, -m_ArealVelocity.z);
            if (horizontalVelocity.sqrMagnitude > 0.01f)
            {
                LastMoveDirection = horizontalVelocity.normalized;
            }

            // Apply gravity if not overridden by an ability
            if (IsGrounded && !finalModifier.OverrideGravity)
            {
                // Apply a small downward force to keep the character grounded
                if (m_VerticalVelocity < 0.0f)
                {
                    m_VerticalVelocity = -2f;
                }
            }

            if (!finalModifier.OverrideGravity)
            {
                // Accelerate due to gravity, respecting terminal velocity. Holding Jump after a jump takes some of it
                // away for a moment (variable jump height - BeginVariableJump).
                if (m_VerticalVelocity < m_TerminalVelocity)
                {
                    m_VerticalVelocity += (gravity * GravityMultiplier + JumpLift()) * Time.deltaTime;
                }
            }
            m_VerticalVelocity = Mathf.Clamp(m_VerticalVelocity, -MaxSpeed, MaxSpeed); // the hard speed cap, up and down

            ApplyRotation(finalModifier.ArealVelocity);


            // Combine horizontal and vertical movement (plus any wind) and apply it - still within the speed cap.
            Vector3 movement = CapHorizontal(finalModifier.ArealVelocity + Wind);
            movement.y = Mathf.Clamp(movement.y + m_VerticalVelocity, -MaxSpeed, MaxSpeed);

            // Apply extra downward force on slopes when moving
            IsOnSlope = OnSlope();
            if (IsOnSlope && (MoveInput.x != 0 || MoveInput.y != 0))
            {
                movement += Vector3.down * slopeForce;
            }

            Vector3 finalMovementVector = movement * Time.deltaTime;

            // If an override is set, use it to determine the final movement.
            // Otherwise, use the vector calculated by this component.
            if (FinalMoveCalculationOverride != null)
            {
                finalMovementVector = FinalMoveCalculationOverride(finalMovementVector);
            }

            if (m_CharacterController != null && m_CharacterController.enabled)
            {
                // Prevent NaN values from breaking transform
                if (!float.IsNaN(finalMovementVector.x) && !float.IsNaN(finalMovementVector.y) && !float.IsNaN(finalMovementVector.z))
                {
                    CollisionFlags flags = m_CharacterController.Move(finalMovementVector);
                    if (FinalMoveCalculationOverride == null) StepUpLip(finalMovementVector, flags);
                }
            }
        }

        /// <summary>The across-the-ground part of <paramref name="velocity"/> held to <see cref="MaxSpeed"/> (up/down untouched).</summary>
        private Vector3 CapHorizontal(Vector3 velocity)
        {
            float max = MaxSpeed;
            Vector3 flat = new Vector3(velocity.x, 0f, velocity.z);
            if (flat.sqrMagnitude <= max * max) return velocity;
            flat = flat.normalized * max;
            return new Vector3(flat.x, velocity.y, flat.z);
        }

        private float m_LastSlopeLog = -10f;

        /// <summary>
        /// Diagnostic (2026-12-07): pushing into a slope that should be walkable, but not getting anywhere - logs what the
        /// CharacterController was set to, at most once a second, so a ramp that still won't climb says why.
        /// </summary>
        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (MoveInput == Vector2.zero || Time.time - m_LastSlopeLog < 1f || MovementAbilityActive()) return;
            float angle = Vector3.Angle(hit.normal, Vector3.up);
            if (angle < 30f || angle > walkableSlopeLimit + 0.5f) return; // flat-ish ground, or a wall
            Vector3 v = m_CharacterController.velocity;
            if (new Vector2(v.x, v.z).magnitude > 0.5f || v.y > 0.3f) return; // getting somewhere
            m_LastSlopeLog = Time.time;
            Debug.Log($"[Movement] Pushing into a {angle:0.0} degree slope ('{hit.collider.name}') without moving: slope limit {m_CharacterController.slopeLimit:0.##} " +
                      $"(walkable up to {walkableSlopeLimit:0.##}), step offset {m_CharacterController.stepOffset:0.##}, grounded {IsGrounded}, vertical speed {m_VerticalVelocity:0.0}.");
        }

        /// <summary>The highest lip <see cref="StepUpLip"/> lifts the player over (about the capsule's radius).</summary>
        private const float MaxLipStep = 0.3f;

        /// <summary>
        /// How sloped (degrees) the top of a lip may be for <see cref="StepUpLip"/>: floor, not ramp. 2026-12-07 (same
        /// day): it first accepted any walkable surface, so at the foot of Dinosaur Zoo's cobblestone ramp (54.74 degrees -
        /// climbing it, most of each step goes up rather than forward, which looked "blocked") it found the ramp itself and
        /// kept lifting the player off it and pushing them into it in mid-air - stuck at the bottom, and sliding off it
        /// after jumping on. A ramp is the CharacterController's job; this only lifts onto a floor.
        /// </summary>
        private const float MaxLipTopAngle = 20f;
        private float m_LastLipLog = -10f;

        /// <summary>
        /// Ramp tops (2026-12-07, after the demo): players ran up the ramp into the Dinosaur Zoo visitor's center and
        /// one between floors in Ninja Pirate Tower, and stopped dead at the top. Where a ramp meets the floor there's
        /// often a small lip (the floor a few centimetres to a few inches higher than the ramp's last piece). Until
        /// 2026-11-18 the CharacterController's Slope Limit was 89, so it simply slid up over a lip like that - its
        /// rounded bottom touching the lip's edge reads as a slope. Since Slope Limit follows walkableSlopeLimit (55.74),
        /// a lip higher than about 0.13 m reads as a wall, and on a slope the controller's own Step Offset (0.25)
        /// doesn't reliably step it either.
        ///
        /// So: on the ground, pushing forward and blocked at the sides (most of this frame's move didn't happen),
        /// with walkable ground just ahead no more than <see cref="MaxLipStep"/> above the feet and room for the body
        /// up there - lift the player onto it and carry on. That's no more than the old Slope Limit allowed, and a
        /// real wall (nothing walkable within reach ahead) still stops you.
        /// </summary>
        private void StepUpLip(Vector3 wanted, CollisionFlags flags)
        {
            if ((flags & CollisionFlags.Sides) == 0) return;
            if (MovementAbilityActive() || m_VerticalVelocity > 0.1f) return; // on a rail / wall / pole, or jumping
            if (!IsGrounded && !InCoyoteTime()) return;

            Vector3 horizontal = new Vector3(wanted.x, 0f, wanted.z);
            float want = horizontal.magnitude;
            if (want < 0.0005f) return;
            Vector3 direction = horizontal / want;
            Vector3 moved = m_CharacterController.velocity * Time.deltaTime;
            if (Vector3.Dot(new Vector3(moved.x, 0f, moved.z), direction) > want * 0.5f) return; // not really blocked

            float radius = m_CharacterController.radius;
            float height = Mathf.Max(m_CharacterController.height, radius * 2f);
            Vector3 center = transform.TransformPoint(m_CharacterController.center);
            Vector3 feet = center + Vector3.down * (height * 0.5f);

            // Walkable ground just ahead, a little above the feet?
            Vector3 probe = feet + direction * (radius + 0.12f) + Vector3.up * (MaxLipStep + 0.05f);
            if (!Physics.Raycast(probe, Vector3.down, out RaycastHit hit, MaxLipStep + 0.15f, groundLayers, QueryTriggerInteraction.Ignore)) return;
            float rise = hit.point.y - feet.y;
            if (rise < 0.02f || rise > MaxLipStep) return;
            if (Vector3.Angle(hit.normal, Vector3.up) > MaxLipTopAngle) return; // a ramp, not the floor at its top

            // Room for the body up there?
            Vector3 lift = Vector3.up * (rise + m_CharacterController.skinWidth + 0.01f);
            Vector3 bottom = center + Vector3.down * (height * 0.5f - radius) + lift + direction * 0.05f;
            Vector3 top = center + Vector3.up * (height * 0.5f - radius) + lift + direction * 0.05f;
            if (Physics.CheckCapsule(bottom, top, radius, groundLayers, QueryTriggerInteraction.Ignore)) return;

            m_CharacterController.Move(lift);
            m_CharacterController.Move(direction * want);

            if (Time.time - m_LastLipLog > 2f)
            {
                m_LastLipLog = Time.time;
                Debug.Log($"[Movement] Stepped up a {rise:0.00} m lip at {hit.point} ('{hit.collider.name}') - the ramp-top fix.");
            }
        }

        /// <summary>
        /// Calculates and applies the character's rotation for the current frame.
        /// </summary>
        /// <param name="horizontalVelocity">The final horizontal velocity from abilities.</param>
        private void ApplyRotation(Vector3 horizontalVelocity)
        {
            Transform targetTransform = rotationTransform != null ?
                rotationTransform : transform;

            if (RotationOverride != null)
            {
                targetTransform.rotation = RotationOverride();
                return;
            }

            bool isCoupled = PlayerRotationMode == CouplingMode.Coupled ||
                (PlayerRotationMode == CouplingMode.CoupledWhenMoving && MoveInput != Vector2.zero);

            if (isCoupled)
            {
                // Rotate towards the camera's target direction
                float rotation = Mathf.SmoothDampAngle(targetTransform.eulerAngles.y, TargetRotationY, ref m_RotationVelocity, rotationSmoothTime);
                targetTransform.rotation = Quaternion.Euler(0.0f, rotation, 0.0f);
            }
            else if (FacingDirectionOverride.HasValue && FacingDirectionOverride.Value.sqrMagnitude > 0.01f)
            {
                // An ability wants facing driven by something other than the actual velocity (e.g. so
                // the character turns to face new input immediately while still sliding the old way
                // on a low-grip surface). Rotate towards that direction instead of horizontalVelocity.
                Vector3 facing = FacingDirectionOverride.Value;
                float targetAngle = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
                float rotation = Mathf.SmoothDampAngle(targetTransform.eulerAngles.y, targetAngle, ref m_RotationVelocity, rotationSmoothTime);
                targetTransform.rotation = Quaternion.Euler(0.0f, rotation, 0.0f);
            }
            else if (horizontalVelocity.magnitude > 0.1f)
            {
                // Rotate towards the direction of movement
                float targetAngle = Mathf.Atan2(horizontalVelocity.x, horizontalVelocity.z) * Mathf.Rad2Deg;
                float rotation = Mathf.SmoothDampAngle(targetTransform.eulerAngles.y, targetAngle, ref m_RotationVelocity, rotationSmoothTime);
                targetTransform.rotation = Quaternion.Euler(0.0f, rotation, 0.0f);
            }
        }

        // Reused each frame by GroundedCheck to avoid allocating a new array every call.
        private static readonly Collider[] s_GroundedHits = new Collider[8];

        /// <summary>
        /// Checks if the character is on the ground and invokes related events.
        /// </summary>
        private void GroundedCheck()
        {
            Vector3 spherePosition = new Vector3(transform.position.x, transform.position.y + groundedOffset, transform.position.z);
            bool wasGrounded = IsGrounded;

            int hitCount = Physics.OverlapSphereNonAlloc(spherePosition, groundedRadius, s_GroundedHits, groundLayers, QueryTriggerInteraction.Ignore);
            // Touching something at the feet only counts if it's flat enough to stand on (2026-11-18): otherwise a wall or
            // a steep trunk touching the feet counted as ground, and walking into it kept stepping you up it.
            IsGrounded = hitCount > 0 && HasWalkableGroundBelow(spherePosition);

            // On a moving platform? (Any of the ground colliders under the feet belonging to one counts.)
            GroundPlatform = null;
            if (MovingPlatform.Active.Count > 0)
            {
                for (int i = 0; i < hitCount && GroundPlatform == null; i++)
                {
                    if (s_GroundedHits[i] != null) GroundPlatform = s_GroundedHits[i].GetComponentInParent<MovingPlatform>();
                }
            }

            // Read grip from whatever we're standing on. Defaults to 1 (normal) if ungrounded or the
            // ground collider has no PhysicMaterial - so surfaces that were never set up keep behaving
            // exactly as before. Which collider that is: see GroundUnderFeet (2026-12-21 - it used to be
            // whichever the overlap happened to list first, which could be the player's own CharacterController).
            SurfaceGrip = 1f;
            if (IsGrounded)
            {
                Collider ground = GroundUnderFeet(hitCount, spherePosition);
                PhysicsMaterial groundMaterial = ground != null ? ground.sharedMaterial : null;
                if (groundMaterial != null)
                {
                    SurfaceGrip = Mathf.Clamp01(groundMaterial.dynamicFriction);
                }
            }
            // Items (Slippery / Magnet Boots) can make every floor ice, or none of them slippery.
            GroundGrip = IsGrounded ? Mathf.Clamp(SurfaceGrip, GroundGripFloor, Mathf.Max(GroundGripFloor, GroundGripCeiling)) : 1f;

            if (IsGrounded)
            {
                m_TimeLastGrounded = Time.time;
            }

            if (IsGrounded != wasGrounded)
            {
                OnGroundedStateChanged?.Invoke(IsGrounded);

                // If we just landed after falling
                if (IsGrounded && m_VerticalVelocity < -2.0f)
                {
                    // Reset the landing timer
                    m_TimeSinceLanded = 0f;
                    OnLanded?.Invoke(new Vector3(0, m_VerticalVelocity, 0));
                }
            }
        }

        private static readonly RaycastHit[] s_GroundRayHits = new RaycastHit[8];

        /// <summary>
        /// The collider the player is standing on, for its grip (2026-12-21). The ground sphere's overlap list isn't
        /// it: the list comes in no particular order and includes the player's own CharacterController (the Player
        /// layer is in groundLayers and the sphere reaches up into the capsule), which has no PhysicMaterial - so on ice,
        /// whenever that or a neighbouring tile's collider (ice and the rest of a map are separate MeshColliders) came
        /// first, the player had full grip for a frame, snapping to the stick: worst on ramps and landings.
        /// Now: the nearest walkable surface straight down the middle of the feet; failing that (standing over an
        /// edge), the nearest one the ground sphere swept down meets; failing that, the first overlap that isn't the
        /// player. The player's own colliders never count.
        /// </summary>
        private Collider GroundUnderFeet(int overlapCount, Vector3 sphere)
        {
            Vector3 start = sphere + Vector3.up * (groundedRadius + 0.6f);
            float distance = 0.6f + groundedRadius * 2f;

            Collider ground = NearestWalkable(Physics.RaycastNonAlloc(start, Vector3.down, s_GroundRayHits,
                distance + groundedRadius, groundLayers, QueryTriggerInteraction.Ignore));
            if (ground != null) return ground;

            ground = NearestWalkable(Physics.SphereCastNonAlloc(start, groundedRadius * 0.9f, Vector3.down, s_GroundRayHits,
                distance, groundLayers, QueryTriggerInteraction.Ignore));
            if (ground != null) return ground;

            for (int i = 0; i < overlapCount; i++)
            {
                Collider c = s_GroundedHits[i];
                if (c != null && !IsOwnCollider(c)) return c;
            }
            return null;
        }

        /// <summary>The nearest of the first <paramref name="count"/> hits in s_GroundRayHits that's walkable and not the player.</summary>
        private Collider NearestWalkable(int count)
        {
            Collider best = null;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = s_GroundRayHits[i];
                if (hit.collider == null || IsOwnCollider(hit.collider) || !IsWalkable(hit.normal)) continue;
                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    best = hit.collider;
                }
            }
            return best;
        }

        private bool IsOwnCollider(Collider c) => c.transform == transform || c.transform.IsChildOf(transform);

        /// <summary>
        /// Landing jump buffer (2026-11-08, reworked the same day): a Jump pressed up to this long (seconds) before
        /// touching down is remembered (<see cref="BufferJump"/>) and the jump happens the moment you land - like
        /// Kirby and the Forgotten Land, where playtesters kept pressing Jump a moment before landing. (The first
        /// version jumped straight away from the air: free height that grew with fall speed, and a window too
        /// tight for real timing.) The press isn't an air jump, glide or jetpack burn either.
        /// </summary>
        public float LandingJumpWindow => landingJumpWindow; // Inspector: Jump Timing (2026-12-11; was a constant 0.12)

        /// <summary>How much longer than predicted a buffered jump waits for the landing (the prediction ignores slopes, platforms...).</summary>
        private float BufferedJumpGrace => bufferedJumpGrace; // Inspector: Jump Timing (was a constant 0.08)

        private float m_BufferedJumpUntil = -1f;

        // =====================================================================================
        // Variable jump height (2026-12-11, like Sonic Generations)
        // =====================================================================================

        private bool m_JumpLifting;
        private float m_JumpLiftUntil;
        private float m_JumpLiftStarted;
        private float m_JumpLiftAccel;     // upward, m/s^2, taken off gravity while it lasts
        private float m_JumpLiftLastSpeed;
        private CoreInputHandler m_JumpInput;

        /// <summary>
        /// Variable jump height: call with a jump's full take-off speed (the speed that reaches its full height with
        /// plain gravity) and set the vertical velocity to what this returns. The jump leaves the ground slower - fast
        /// enough for <see cref="tapJumpHeightFraction"/> of the height - and while Jump stays held, for up to
        /// <see cref="jumpHoldWindowFraction"/> of the old rise time, some of gravity is taken away (an upward lift).
        /// Held for the whole window, it reaches exactly the full height; let go sooner and the lift stops, so every
        /// height in between is possible. Off (or no gravity) = the full speed, unchanged.
        /// </summary>
        public float BeginVariableJump(float fullSpeed)
        {
            m_JumpLifting = false;
            float g = -gravity;
            if (!variableJumpHeight || fullSpeed <= 0.01f || g <= 0.01f) return fullSpeed;

            float height = fullSpeed * fullSpeed / (2f * g);
            float v0 = fullSpeed * Mathf.Sqrt(Mathf.Clamp(tapJumpHeightFraction, 0.05f, 1f));
            float window = Mathf.Clamp(jumpHoldWindowFraction, 0.1f, 1f) * fullSpeed / g;

            // Held for the whole window with gravity g' = g - lift, then plain gravity to the top:
            //   height = v0 T - x T / 2 + (v0 - x)^2 / (2 g),  where x = g' T is the speed lost during the window.
            // A quadratic in x; the smaller root is the one where the player is still going up at the end.
            float a = 1f / (2f * g);
            float b = -(v0 / g + window * 0.5f);
            float c = v0 * v0 / (2f * g) + v0 * window - height;
            float disc = b * b - 4f * a * c;
            if (disc < 0f) return fullSpeed;
            float x = (-b - Mathf.Sqrt(disc)) / (2f * a);
            if (x >= v0) return fullSpeed;

            float heldGravity = x / window;                 // the gravity while held (may be negative = rising faster)
            m_JumpLiftAccel = g - heldGravity;              // what's taken off plain gravity
            m_JumpLiftStarted = Time.time;
            m_JumpLiftUntil = Time.time + window;
            m_JumpLiftLastSpeed = v0;
            m_JumpLifting = true;
            return v0;
        }

        /// <summary>
        /// The upward lift this frame (m/s^2, added to gravity), or 0. Ends for good when Jump is let go, the window is
        /// over, the player stops rising or lands, a rail / wall / pole / glide takes over, or something else pushes them
        /// up (a launcher - another jump starts its own lift).
        /// </summary>
        private float JumpLift()
        {
            if (!m_JumpLifting) return 0f;
            bool boosted = m_VerticalVelocity > m_JumpLiftLastSpeed + 0.5f;
            bool landed = IsGrounded && Time.time - m_JumpLiftStarted > 0.1f;
            if (Time.time > m_JumpLiftUntil || m_VerticalVelocity <= 0f || boosted || landed || MovementAbilityActive() || !JumpHeldForLift())
            {
                m_JumpLifting = false;
                return 0f;
            }
            float lift = m_JumpLiftAccel;
            m_JumpLiftLastSpeed = m_VerticalVelocity + (gravity * GravityMultiplier + lift) * Time.deltaTime;
            return lift;
        }

        private bool JumpHeldForLift()
        {
            if (m_JumpInput == null)
            {
                var player = GetComponent<CorePlayerManager>();
                m_JumpInput = player != null ? player.CoreInput : null;
                if (m_JumpInput == null) m_JumpInput = GetComponentInChildren<CoreInputHandler>();
                if (m_JumpInput == null) return false;
            }
            return m_JumpInput.JumpHeld;
        }

        /// <summary>A Jump press is waiting for the landing (<see cref="BufferJump"/>), or for an ice jump's wind-up.</summary>
        public bool HasBufferedJump => (m_BufferedJumpUntil >= 0f && Time.time <= m_BufferedJumpUntil) || IsIceJumpWindingUp;

        /// <summary>Remember a Jump press made just before landing; the jump happens on touchdown (CorePlayerManager).</summary>
        public void BufferJump()
        {
            m_BufferedJumpUntil = Time.time + LandingJumpWindow + BufferedJumpGrace;
        }

        /// <summary>Landed with a jump waiting: jump now (JumpAbility does it, this frame).</summary>
        private void TakeBufferedJump()
        {
            if (m_BufferedJumpUntil < 0f) return;
            if (Time.time > m_BufferedJumpUntil || MovementAbilityActive())
            {
                m_BufferedJumpUntil = -1f;
                return;
            }
            if (!IsGrounded) return;
            m_BufferedJumpUntil = -1f;
            PerformJump(); // straight away - or, landing on ice, after the wind-up like any other jump off ice
        }

        // =====================================================================================
        // Ice jump wind-up (2026-12-17)
        // =====================================================================================
        //
        // Jump pressed on ice (ground grip under iceJumpMaxGrip - Slippery Boots count, Magnet Boots rule it out) doesn't
        // take off straight away: the player crouches (JumpCrouchPose) and keeps sliding for iceJumpDelay (0.1 s, 6 frames
        // at 60 fps), then jumps. Without it the best way across ice was to bunny hop and never touch the slippery part.
        // Landing jumps (the buffer) onto ice wait too; jumps from coyote time don't (they're off the ground already).
        // If the player slides off an edge during the wind-up the jump still happens (IceJumpDue), so the press is never
        // lost; grabbing a rail, wall or pole, a respawn or the movement being frozen cancels it. A second press during it
        // does nothing.

        /// <summary>On ice: start the wind-up (true - the jump comes later). Already winding up: true (same jump).</summary>
        private bool TryStartIceJump()
        {
            if (m_IceJumpAt >= 0f) return true;
            if (iceJumpDelay <= 0f || !IsGrounded || GroundGrip >= iceJumpMaxGrip || MovementAbilityActive()) return false;
            if (m_JumpAbility != null && !m_JumpAbility.Ready) return false; // no jump would come of it: no crouch either

            m_IceJumpAt = Time.time + iceJumpDelay;
            SyncJumpCrouch();
            return true;
        }

        /// <summary>The wind-up is over: jump now (JumpAbility, this frame).</summary>
        private void TakeIceJump()
        {
            if (m_IceJumpAt < 0f) return;
            if (MovementAbilityActive())
            {
                m_IceJumpAt = -1f;
                return;
            }
            if (Time.time < m_IceJumpAt) return;

            m_IceJumpAt = -1f;
            IceJumpDue = true;
            JumpRequested = true;
        }

        /// <summary>Owner: tell everyone whether this player is crouched for an ice jump.</summary>
        private void SyncJumpCrouch()
        {
            if (!IsOwner || !IsSpawned) return;
            bool crouching = IsIceJumpWindingUp;
            if (NetJumpCrouch != crouching) NetJumpCrouch = crouching;
        }

        /// <summary>
        /// Coyote time (2026-11-08): a Jump pressed this soon (seconds) after running off an edge still counts as a
        /// jump off the ground. The mirror of <see cref="LandingJumpWindow"/>; same length (about 3 frames at 60 fps).
        /// </summary>
        public float CoyoteTime => coyoteTime; // Inspector: Jump Timing (2026-12-11; was a constant 0.05)

        /// <summary>
        /// Jump presses count as a jump off the ground: on it, coming down onto it within
        /// <see cref="LandingJumpWindow"/> (<see cref="IsAboutToLand"/> - buffered until the landing), or just off
        /// an edge (<see cref="InCoyoteTime"/>), or an ice jump still winding up. CorePlayerManager and DoubleJumpAddon
        /// ask this, so those presses are a full jump, not an air jump.
        /// </summary>
        public bool CanJumpFromGround => IsGrounded || IsAboutToLand() || InCoyoteTime() || IsIceJumpWindingUp;

        /// <summary>
        /// Left the ground less than <see cref="CoyoteTime"/> ago without jumping (not going up), and not on a rail,
        /// wall or pole. A jump uses it up: JumpAbility's own 0.5 s cooldown stops a second one.
        /// </summary>
        public bool InCoyoteTime()
        {
            if (IsGrounded || MovementAbilityActive() || m_VerticalVelocity > 0.1f) return false;
            return Time.time - m_TimeLastGrounded <= CoyoteTime;
        }

        /// <summary>
        /// In the air, and the ground check (the same sphere as <see cref="IsGrounded"/>, swept straight down) would
        /// touch ground within <see cref="LandingJumpWindow"/> - how far it drops in that time, from the current
        /// vertical speed and gravity. Also true when it already touches: a Jump press arrives before this frame's
        /// ground check, so <see cref="IsGrounded"/> can still be last frame's "in the air" when the body has in
        /// fact just come down.
        /// </summary>
        public bool IsAboutToLand()
        {
            if (IsGrounded || MovementAbilityActive()) return false;
            float t = LandingJumpWindow;
            float g = -gravity * GravityMultiplier;
            float drop = -m_VerticalVelocity * t + 0.5f * g * t * t;
            if (drop <= 0f) return false; // still going up too fast to land that soon
            Vector3 sphere = new Vector3(transform.position.x, transform.position.y + groundedOffset, transform.position.z);
            if (Physics.CheckSphere(sphere, groundedRadius, groundLayers, QueryTriggerInteraction.Ignore)) return HasWalkableGroundBelow(sphere);
            return Physics.SphereCast(sphere, groundedRadius, Vector3.down, out RaycastHit hit, drop, groundLayers, QueryTriggerInteraction.Ignore)
                   && IsWalkable(hit.normal);
        }

        /// <summary>The steepest surface (degrees) that counts as ground.</summary>
        public float MaxWalkableSlope => walkableSlopeLimit;

        /// <summary>A surface with this normal is flat enough to stand on (no steeper than <see cref="MaxWalkableSlope"/>).</summary>
        public bool IsWalkable(Vector3 normal) => Vector3.Angle(normal, Vector3.up) <= walkableSlopeLimit + 0.5f;

        /// <summary>
        /// Whether what's under the feet (the ground check sphere at <paramref name="sphere"/>) is standable: a sphere
        /// cast down from inside the body, or failing that a ray straight down its middle (a sphere touching a block's
        /// edge reports a leaning normal), meets a surface no steeper than <see cref="MaxWalkableSlope"/>.
        /// </summary>
        private bool HasWalkableGroundBelow(Vector3 sphere)
        {
            Vector3 start = sphere + Vector3.up * (groundedRadius + 0.6f);
            float distance = 0.6f + groundedRadius * 2f;
            if (Physics.SphereCast(start, groundedRadius * 0.9f, Vector3.down, out RaycastHit hit, distance, groundLayers, QueryTriggerInteraction.Ignore)
                && IsWalkable(hit.normal)) return true;
            return Physics.Raycast(start, Vector3.down, out hit, distance + groundedRadius, groundLayers, QueryTriggerInteraction.Ignore)
                   && IsWalkable(hit.normal);
        }

        public bool MovementAbilityActive()
        {
            if (IsGrinding) { return true; }
            if (IsClimbing) { return true; }
            if (IsPoleGrabbing) { return true; }
            if (IsRiding) { return true; }
            return false;
        }
        [SerializeField] private float forceMagnitudeToLockWalk = 1.0f;
        public bool WalkLockedByExternalForce()
        {
            if (m_ExternalForce.magnitude >= forceMagnitudeToLockWalk) { return true; }
            return false;
        }
        /// <summary>
        /// Checks if the character is currently on a slope by raycasting downward.
        /// </summary>
        /// <returns>True if on a slope, false otherwise.</returns>
        private bool OnSlope()
        {
            if (JumpRequested || m_VerticalVelocity > 0)
                return false;

            RaycastHit hit;
            Vector3 rayStart = transform.position;
            float rayLength = m_CharacterController.height / 2 * slopeForceRayLength;

            if (Physics.Raycast(rayStart, Vector3.down, out hit, rayLength, groundLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.normal != Vector3.up)
                    return true;
            }
            return false;
        }

        #endregion
    }
}
