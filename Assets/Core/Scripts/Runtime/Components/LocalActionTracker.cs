using System;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Counts what this client's own player does, for the wager system: jumps (all kinds, plus rail, wall
    /// and pole jumps separately), seconds running and walking on the ground, on grind rails, on walls, on
    /// poles and on slippery floors, complete turns round poles, items from item boxes, and deaths. Pole
    /// stats are kept for any pole and separately for upright (vertical) poles and bars (horizontal).
    /// Sends the running totals to everyone twice a second (sooner when a trigger action happens), along
    /// with which trigger actions happened (jumped, started walking / running, got on a rail / wall / pole) -
    /// those are what make WagerManager offer a wager about this player.
    ///
    /// Walking = on the ground, moving, with the walk button (CoreMovement.IsSprinting is the walk toggle
    /// since the walk/run speeds were swapped); running = the same without it.
    ///
    /// Poles: Pole Swing 2 (PoleSwing2Ability) when it's on the player, otherwise Dan's PoleGrabAbility
    /// (which kind of pole it's on is then taken from the nearest pole). Rotations only come from Pole Swing 2.
    ///
    /// DISTANCES AND FALLS (2026-11-22, whole units = meters): distance travelled any way at all, run and walked on the
    /// ground (sideways distance), total height fallen (all downward movement in the air, jumps included), and the
    /// longest single fall (from the highest point since leaving the ground to where the player is now / lands - a
    /// rail, wall, pole or dinosaur ends a fall like the ground does). A jump in position of more than
    /// <see cref="TeleportStep"/> in one frame (a teleport, a respawn) is never counted as distance and ends a fall.
    /// RecentFall is the longest fall since the previous report (WagerManager follows single falls with it).
    /// NINJA PIRATE TOWER (and any map that has them): touching water, setting off a pump, being hit by a
    /// cannonball, firing a cannon, and opening or closing a door.
    ///
    /// Added at runtime to the local player's avatar by NetworkPlayers.Register (no prefab setup), and
    /// starts from zero with each new avatar, i.e. each round. Stops counting once the round is over (from
    /// TIME! on) - a player left standing on ice or riding a dinosaur doesn't add to the totals the Game Results
    /// screen shows (2026-11-09); whatever was counted before still gets sent.
    /// </summary>
    public class LocalActionTracker : MonoBehaviour
    {
        /// <summary>Points for each climb onto a zoo dinosaur (2026-12-25) - always exactly this, no multipliers.</summary>
        public const int DinosaurRidePoints = 1;

        /// <summary>This machine's player just earned points for climbing onto a dinosaur (the points) - CoreHUD's "+1" toast.</summary>
        public static event Action<int> DinosaurRideRewarded;

        private const float SendInterval = 0.5f;
        private const float MinTriggerSendInterval = 0.2f;
        private const float MoveMinSpeed = 1f;
        private const float SlipperyGrip = 0.5f;

        /// <summary>More than this many meters in one frame (or 50 m/s) is a teleport or respawn, not movement.</summary>
        private const float TeleportStep = 3f;
        private const float TeleportSpeed = 50f;

        private static int s_Sequence; // never reset in a session, so a new avatar's reports always win

        private CorePlayerManager m_Player;
        private CoreMovement m_Movement;
        private GrindRailAbility m_Rail;
        private GrindRail2Ability m_Rail2;
        private WallClimbAbility m_Wall;
        private PoleGrabAbility m_Pole;
        private PoleSwing2Ability m_Swing2;

        private readonly int[] m_Values = new int[WagerStats.StatCount];
        private readonly float[] m_SecondsAccum = new float[WagerStats.StatCount];
        private int m_TriggerMask;
        private bool m_Dirty;
        private float m_LastSendTime = float.NegativeInfinity;

        private bool m_WasRunning, m_WasWalking, m_WasOnRail, m_WasOnWall, m_WasOnPole, m_WasRiding;
        private DinosaurRider m_Rider; // added at runtime the first time the player tries to ride (DinosaurInteract)
        private bool m_PoleHorizontal; // the pole the player is on, or was on last (pole jumps are reported just after letting go)
        private int m_LastRotations;

        // Distances and falls (2026-11-22).
        private bool m_HasLastPosition;
        private Vector3 m_LastPosition;
        private float m_Travel, m_RunDistance, m_WalkDistance, m_FallDistance;
        private bool m_InAir;
        private float m_FallTop;      // highest point since leaving the ground
        private float m_LongestFall;  // this round
        private float m_RecentFall;   // since the last report
        private float m_CurrentFall;  // the fall in progress (0 on the ground)
        private bool m_WasInWater;

        public static void Attach(CorePlayerManager player)
        {
            if (player == null || !player.IsOwner) return;
            if (player.GetComponent<LocalActionTracker>() != null) return;
            var tracker = player.gameObject.AddComponent<LocalActionTracker>();
            tracker.m_Player = player;
        }

        private void Start()
        {
            if (m_Player == null) m_Player = GetComponent<CorePlayerManager>();
            m_Movement = m_Player != null ? m_Player.CoreMovement : GetComponent<CoreMovement>();
            m_Rail = GetComponent<GrindRailAbility>();
            m_Rail2 = GetComponent<GrindRail2Ability>();
            m_Wall = GetComponent<WallClimbAbility>();
            m_Pole = GetComponent<PoleGrabAbility>();
            m_Swing2 = GetComponent<PoleSwing2Ability>();
            if (m_Swing2 != null) m_LastRotations = m_Swing2.CompletedRotations;

            PlayerActions.Performed += HandleAction;
            ItemManager.ItemBoxOpened += HandleItemBoxOpened;
            RisingWaterManager.PumpActivated += HandlePumpActivated;
            PirateCannon.LocalPlayerHit += HandleCannonHit;
            PirateCannon.LocalPlayerFired += HandleCannonFired;
            ShojiDoor.LocalPlayerToggled += HandleDoorToggled;
            if (m_Player != null && m_Player.PlayerState != null) m_Player.PlayerState.OnLifeStateChanged += HandleLifeStateChanged;

            m_Dirty = true;
        }

        private void OnDestroy()
        {
            PlayerActions.Performed -= HandleAction;
            ItemManager.ItemBoxOpened -= HandleItemBoxOpened;
            RisingWaterManager.PumpActivated -= HandlePumpActivated;
            PirateCannon.LocalPlayerHit -= HandleCannonHit;
            PirateCannon.LocalPlayerFired -= HandleCannonFired;
            ShojiDoor.LocalPlayerToggled -= HandleDoorToggled;
            if (m_Player != null && m_Player.PlayerState != null) m_Player.PlayerState.OnLifeStateChanged -= HandleLifeStateChanged;
        }

        private void HandleAction(GameObject actor, PlayerAction action)
        {
            if (actor != gameObject) return;

            m_Values[(int)WagerStat.Jumps]++; // every kind of jump counts as a jump
            switch (action)
            {
                case PlayerAction.RailJump: m_Values[(int)WagerStat.RailJumps]++; break;
                case PlayerAction.WallJump: m_Values[(int)WagerStat.WallJumps]++; break;
                case PlayerAction.PoleJump:
                    m_Values[(int)WagerStat.PoleJumps]++;
                    m_Values[(int)(m_PoleHorizontal ? WagerStat.HorizontalPoleJumps : WagerStat.VerticalPoleJumps)]++;
                    break;
            }

            m_TriggerMask |= WagerStats.TriggerBit(WagerTrigger.Jump);
            m_Dirty = true;
        }

        /// <summary>An item box opened by this player (the item counts when the master hands it out).</summary>
        private void HandleItemBoxOpened(ulong playerId, int boxIndex, ItemId item)
        {
            if (playerId == 0 || playerId != NetworkPlayers.LocalClientId) return;
            m_Values[(int)WagerStat.Items]++;
            m_Dirty = true;
        }

        private void HandleLifeStateChanged(PlayerLifeState state)
        {
            if (state != PlayerLifeState.Eliminated) return;
            m_Values[(int)WagerStat.Deaths]++;
            m_Dirty = true;
        }

        /// <summary>A pump set off - counted for this player when it's theirs (raised on every machine).</summary>
        private void HandlePumpActivated(int pumpIndex, ulong playerId)
        {
            if (playerId == 0 || playerId != NetworkPlayers.LocalClientId || RoundIsOver()) return;
            Count(WagerStat.PumpActivations);
        }

        private void HandleCannonHit() { if (!RoundIsOver()) Count(WagerStat.CannonHits); }
        private void HandleCannonFired() { if (!RoundIsOver()) Count(WagerStat.CannonShots); }
        private void HandleDoorToggled() { if (!RoundIsOver()) Count(WagerStat.DoorToggles); }

        /// <summary>This player used a points item worth <paramref name="points"/> (ItemEffects) - for the Game Results screen.</summary>
        public void CountItemPoints(int points)
        {
            if (points <= 0 || RoundIsOver()) return;
            m_Values[(int)WagerStat.ItemPoints] += points;
            m_Dirty = true;
        }

        /// <summary>
        /// One point per dinosaur ride (2026-12-25, after a playtester's 185 rides), with the pickup sound and a "+1" toast.
        /// Given exactly when a ride is counted, so a player's DINOSAUR RIDES on the Game Results screen is also the points
        /// they got from it. This is the player's own machine, which owns their score.
        /// </summary>
        private void RewardDinosaurRide()
        {
            if (!m_Player.TryGetComponent(out PlayerScore score)) return;
            score.AddScore(DinosaurRidePoints);
            if (GameSounds.Points != null) AudioVolumeService.PlayOneShot(GameSounds.Points, AudioCategory.SoundEffects, transform.position);
            DinosaurRideRewarded?.Invoke(DinosaurRidePoints);
        }

        private void Count(WagerStat stat)
        {
            m_Values[(int)stat]++;
            m_Dirty = true;
        }

        private void Update()
        {
            if (m_Player == null || !m_Player.IsSpawned) return;
            if (RoundIsOver())
            {
                SendIfDue();
                return;
            }
            float dt = Time.deltaTime;

            bool grounded = m_Movement != null && m_Movement.IsGrounded;
            bool moving = grounded && m_Movement.CurrentSpeed > MoveMinSpeed;
            // IsSprinting is the walk toggle now (the walk/run speeds were swapped).
            bool walking = moving && m_Movement.IsSprinting;
            bool running = moving && !m_Movement.IsSprinting;
            bool onRail = (m_Rail != null && m_Rail.IsOnRail) || (m_Rail2 != null && m_Rail2.IsOnRail);
            bool onWall = m_Wall != null && m_Wall.IsClimbing;
            bool onSwing2 = m_Swing2 != null && m_Swing2.IsSwinging;
            bool onPole = onSwing2 || (m_Pole != null && m_Pole.IsOnPole);
            bool onIce = grounded && m_Movement.SurfaceGrip < SlipperyGrip; // the floor itself, not Slippery / Magnet Boots

            // Which kind of pole, worked out on grabbing: Pole Swing 2 knows; for Dan's poles, the nearest one.
            if (onPole && !m_WasOnPole) m_PoleHorizontal = onSwing2 ? !m_Swing2.IsOnUprightPole : NearestPoleIsHorizontal();

            Track(WagerStat.RunSeconds, running, dt);
            Track(WagerStat.WalkSeconds, walking, dt);
            Track(WagerStat.RailSeconds, onRail, dt);
            Track(WagerStat.WallSeconds, onWall, dt);
            Track(WagerStat.PoleSeconds, onPole, dt);
            Track(WagerStat.VerticalPoleSeconds, onPole && !m_PoleHorizontal, dt);
            Track(WagerStat.HorizontalPoleSeconds, onPole && m_PoleHorizontal, dt);
            Track(WagerStat.IceSeconds, onIce, dt);

            bool alive = m_Player.PlayerState == null || m_Player.PlayerState.LifeState != PlayerLifeState.Eliminated;
            TrackDistances(dt, alive, grounded || onRail || onWall || onPole, running, walking);
            TrackWater(alive);

            // Riding a zoo dinosaur (2026-11-08): each climb onto one, and the time on its back.
            if (m_Rider == null && m_Movement != null) m_Rider = m_Movement.GetComponent<DinosaurRider>();
            bool riding = m_Rider != null && m_Rider.IsRiding;
            if (riding && !m_WasRiding)
            {
                m_Values[(int)WagerStat.DinosaurRides]++;
                m_Dirty = true;
                RewardDinosaurRide();
            }
            Track(WagerStat.DinosaurRideSeconds, riding, dt);
            m_WasRiding = riding;

            // Complete turns round a pole (Pole Swing 2 counts them).
            if (m_Swing2 != null && m_Swing2.CompletedRotations != m_LastRotations)
            {
                int turns = Mathf.Max(0, m_Swing2.CompletedRotations - m_LastRotations);
                m_LastRotations = m_Swing2.CompletedRotations;
                m_Values[(int)WagerStat.PoleRotations] += turns;
                m_Values[(int)(m_PoleHorizontal ? WagerStat.HorizontalPoleRotations : WagerStat.VerticalPoleRotations)] += turns;
                m_Dirty = true;
            }

            if (running && !m_WasRunning) m_TriggerMask |= WagerStats.TriggerBit(WagerTrigger.Run);
            if (walking && !m_WasWalking) m_TriggerMask |= WagerStats.TriggerBit(WagerTrigger.Walk);
            if (onRail && !m_WasOnRail) m_TriggerMask |= WagerStats.TriggerBit(WagerTrigger.GrindRail);
            if (onWall && !m_WasOnWall) m_TriggerMask |= WagerStats.TriggerBit(WagerTrigger.WallRun);
            if (onPole && !m_WasOnPole)
            {
                m_TriggerMask |= WagerStats.TriggerBit(WagerTrigger.PoleClimb);
                m_TriggerMask |= WagerStats.TriggerBit(m_PoleHorizontal ? WagerTrigger.HorizontalPole : WagerTrigger.VerticalPole);
            }
            m_WasRunning = running;
            m_WasWalking = walking;
            m_WasOnRail = onRail;
            m_WasOnWall = onWall;
            m_WasOnPole = onPole;

            SendIfDue();
        }

        private void SendIfDue()
        {
            float now = Time.unscaledTime;
            bool due = m_Dirty && now - m_LastSendTime >= SendInterval;
            bool triggerDue = m_TriggerMask != 0 && now - m_LastSendTime >= MinTriggerSendInterval;
            if (due || triggerDue) Send(now);
        }

        /// <summary>Distance travelled / run / walked, height fallen and single falls, from how the player moved this frame.</summary>
        private void TrackDistances(float dt, bool alive, bool supported, bool running, bool walking)
        {
            Vector3 position = transform.position;
            if (!m_HasLastPosition || !alive)
            {
                m_HasLastPosition = alive;
                m_LastPosition = position;
                EndFall();
                return;
            }

            Vector3 step = position - m_LastPosition;
            m_LastPosition = position;
            float length = step.magnitude;
            if (length > Mathf.Max(TeleportStep, TeleportSpeed * dt))
            {
                EndFall(); // a teleport or respawn: not movement, and whatever fall there was is over
                return;
            }

            float sideways = new Vector2(step.x, step.z).magnitude;
            AddDistance(WagerStat.TravelDistance, ref m_Travel, length);
            if (running) AddDistance(WagerStat.RunDistance, ref m_RunDistance, sideways);
            if (walking) AddDistance(WagerStat.WalkDistance, ref m_WalkDistance, sideways);

            // Falling: in the air - the ground, a rail, a wall, a pole or a dinosaur's back ends a fall.
            bool riding = m_Rider != null && m_Rider.IsRiding;
            if (supported || riding)
            {
                EndFall();
                return;
            }

            if (!m_InAir)
            {
                m_InAir = true;
                m_FallTop = position.y - step.y; // where it left the ground
            }
            m_FallTop = Mathf.Max(m_FallTop, position.y);
            if (step.y < 0f) AddDistance(WagerStat.FallDistance, ref m_FallDistance, -step.y);

            m_CurrentFall = Mathf.Max(0f, m_FallTop - position.y);
            if (m_CurrentFall > m_LongestFall)
            {
                m_LongestFall = m_CurrentFall;
                SetWhole(WagerStat.LongestFall, m_LongestFall);
            }
            if (m_CurrentFall > m_RecentFall)
            {
                m_RecentFall = m_CurrentFall;
                SetWhole(WagerStat.RecentFall, m_RecentFall);
            }
        }

        private void EndFall()
        {
            m_InAir = false;
            m_CurrentFall = 0f;
        }

        private void AddDistance(WagerStat stat, ref float total, float meters)
        {
            total += meters;
            SetWhole(stat, total);
        }

        /// <summary>Stores a distance stat in whole meters (marks the report due when it changes).</summary>
        private void SetWhole(WagerStat stat, float meters)
        {
            int whole = Mathf.FloorToInt(meters);
            if (whole == m_Values[(int)stat]) return;
            m_Values[(int)stat] = whole;
            m_Dirty = true;
        }

        /// <summary>Counts each time the player's feet go into water (the rising water's surface, or a water volume).</summary>
        private void TrackWater(bool alive)
        {
            Vector3 feet = transform.position;
            bool inWater = alive &&
                ((RisingWaterManager.TryGetWaterTop(out float top) && feet.y < top) ||
                 (WaterVolume.All.Count > 0 && WaterVolume.IsInWater(feet + Vector3.up * 0.02f)));
            if (inWater && !m_WasInWater) Count(WagerStat.WaterTouches);
            m_WasInWater = inWater;
        }

        /// <summary>From TIME! on (Tallying, Ended, GameOver) nothing more counts.</summary>
        private static bool RoundIsOver()
        {
            RoundTimer round = RoundTimer.Instance;
            if (round == null || !round.IsSpawned) return false;
            RoundTimer.RoundPhase phase = round.Phase;
            return phase == RoundTimer.RoundPhase.Tallying || phase == RoundTimer.RoundPhase.Ended || phase == RoundTimer.RoundPhase.GameOver;
        }

        /// <summary>Whether the pole nearest the player's hands is a bar (for Dan's PoleGrabAbility, which doesn't say).</summary>
        private bool NearestPoleIsHorizontal()
        {
            Vector3 hands = transform.position + Vector3.up * 1.6f;
            Pole nearest = null;
            float best = float.MaxValue;
            foreach (Pole pole in Pole.ActivePoles)
            {
                if (pole == null) continue;
                pole.ClosestAxisPoint(hands, out float distance, out bool withinHeight);
                if (!withinHeight) distance += 100f; // past an end: only if nothing else is near
                if (distance < best)
                {
                    best = distance;
                    nearest = pole;
                }
            }
            return nearest != null && nearest.IsHorizontal;
        }

        /// <summary>Adds time to a seconds stat (kept in tenths of a second).</summary>
        private void Track(WagerStat stat, bool active, float dt)
        {
            if (!active) return;
            int i = (int)stat;
            m_SecondsAccum[i] += dt;
            int tenths = Mathf.FloorToInt(m_SecondsAccum[i] * 10f);
            if (tenths != m_Values[i])
            {
                m_Values[i] = tenths;
                m_Dirty = true;
            }
        }

        private void Send(float now)
        {
            m_LastSendTime = now;
            m_Dirty = false;
            int mask = m_TriggerMask;
            m_TriggerMask = 0;
            WagerStatsSync.Send(NetworkPlayers.Runner, ++s_Sequence, m_Values, mask);

            // RecentFall starts again from the fall in progress (if any) for the next report.
            m_RecentFall = m_CurrentFall;
            m_Values[(int)WagerStat.RecentFall] = Mathf.FloorToInt(m_RecentFall);
        }
    }
}
