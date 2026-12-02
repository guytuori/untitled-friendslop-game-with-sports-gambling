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
        [SerializeField] private float maxWalkableSlope = 55.74f;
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

        /// <summary>Last frame's velocity across the ground (the Jetpack reads it).</summary>
        public Vector3 HorizontalVelocity => new Vector3(m_ArealVelocity.x, 0.0f, m_ArealVelocity.z);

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

        /// <summary>Riding a zoo dinosaur (DinosaurRider, 2026-11-08). Counts as a movement ability, like a rail or pole.</summary>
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
            if (m_CharacterController != null) m_CharacterController.slopeLimit = Mathf.Min(m_CharacterController.slopeLimit, maxWalkableSlope);

            // Discover and initialize all movement abilities
            m_Abilities = new List<IMovementAbility>(GetComponents<IMovementAbility>());

            foreach (var ability in m_Abilities)
            {
                ability.Initialize(this);
            }

            // Sort abilities by priority to ensure correct processing order
            m_Abilities.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        }

        private void Update()
        {
            if (!IsOwner) return;
            // Update landing timer when grounded
            if (IsGrounded)
            {
                m_TimeSinceLanded += Time.deltaTime;
            }

            if (!isMovementEnabled && MovementAbilityActive() == false)
            {
                // If movement is disabled, we still want to apply gravity and ground checks to prevent floating.
                GroundedCheck();
                CarryWithPlatform();
                if (m_VerticalVelocity < m_TerminalVelocity)
                {
                    m_VerticalVelocity += gravity * GravityMultiplier * Time.deltaTime;
                }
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

            GroundedCheck();
            CarryWithPlatform();
            TakeBufferedJump();
            ProcessAbilities();
        }

        /// <summary>
        /// Standing on a moving platform: move with it. The platforms have already moved this frame
        /// (MovingPlatformRunner runs first), so this is exactly how far the floor under the feet went.
        /// </summary>
        private void CarryWithPlatform()
        {
            if (!IsGrounded || GroundPlatform == null || MovementAbilityActive()) return;
            if (m_CharacterController == null || !m_CharacterController.enabled) return;

            Vector3 delta = GroundPlatform.FrameDelta;
            if (delta.sqrMagnitude < 1e-10f || float.IsNaN(delta.x) || float.IsNaN(delta.y) || float.IsNaN(delta.z)) return;
            m_CharacterController.Move(delta);
        }

        private void LateUpdate()
        {
            if (!IsOwner) return;

            // Reset jump request at the end of the frame
            JumpRequested = false;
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
        /// Flags that a jump should be performed on the next ability process.
        /// </summary>
        public void PerformJump()
        {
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

            // A glide stops dead too, and a dinosaur ride ends (2026-11-08).
            if (TryGetComponent(out GlideAbility glide)) glide.Cancel();
            if (TryGetComponent(out DinosaurRider rider)) rider.Cancel();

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

            m_ArealVelocity = finalModifier.ArealVelocity;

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
                // Accelerate due to gravity, respecting terminal velocity
                if (m_VerticalVelocity < m_TerminalVelocity)
                {
                    m_VerticalVelocity += gravity * GravityMultiplier * Time.deltaTime;
                }
            }

            ApplyRotation(finalModifier.ArealVelocity);


            // Combine horizontal and vertical movement and apply it
            Vector3 movement = finalModifier.ArealVelocity;
            movement.y += m_VerticalVelocity;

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
                    m_CharacterController.Move(finalMovementVector);
                }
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
            // exactly as before.
            SurfaceGrip = 1f;
            if (IsGrounded)
            {
                PhysicsMaterial groundMaterial = s_GroundedHits[0].sharedMaterial;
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

        /// <summary>
        /// Landing jump buffer (2026-11-08, reworked the same day): a Jump pressed up to this long (seconds) before
        /// touching down is remembered (<see cref="BufferJump"/>) and the jump happens the moment you land - like
        /// Kirby and the Forgotten Land, where playtesters kept pressing Jump a moment before landing. (The first
        /// version jumped straight away from the air: free height that grew with fall speed, and a window too
        /// tight for real timing.) The press isn't an air jump, glide or jetpack burn either.
        /// </summary>
        public const float LandingJumpWindow = 0.12f;

        /// <summary>How much longer than predicted a buffered jump waits for the landing (the prediction ignores slopes, platforms...).</summary>
        private const float BufferedJumpGrace = 0.08f;

        private float m_BufferedJumpUntil = -1f;

        /// <summary>A Jump press is waiting for the landing (<see cref="BufferJump"/>).</summary>
        public bool HasBufferedJump => m_BufferedJumpUntil >= 0f && Time.time <= m_BufferedJumpUntil;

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
            JumpRequested = true;
        }

        /// <summary>
        /// Coyote time (2026-11-08): a Jump pressed this soon (seconds) after running off an edge still counts as a
        /// jump off the ground. The mirror of <see cref="LandingJumpWindow"/>; same length (about 3 frames at 60 fps).
        /// </summary>
        public const float CoyoteTime = 0.05f;

        /// <summary>
        /// Jump presses count as a jump off the ground: on it, coming down onto it within
        /// <see cref="LandingJumpWindow"/> (<see cref="IsAboutToLand"/> - buffered until the landing), or just off
        /// an edge (<see cref="InCoyoteTime"/>). CorePlayerManager and DoubleJumpAddon ask this, so those presses
        /// are a full jump, not an air jump.
        /// </summary>
        public bool CanJumpFromGround => IsGrounded || IsAboutToLand() || InCoyoteTime();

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
        public float MaxWalkableSlope => maxWalkableSlope;

        /// <summary>A surface with this normal is flat enough to stand on (no steeper than <see cref="MaxWalkableSlope"/>).</summary>
        public bool IsWalkable(Vector3 normal) => Vector3.Angle(normal, Vector3.up) <= maxWalkableSlope + 0.5f;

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
