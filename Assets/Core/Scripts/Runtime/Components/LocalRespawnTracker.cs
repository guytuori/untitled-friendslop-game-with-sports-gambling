using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The death plane and "where do I come back" for this client's own player.
    ///
    /// WATER: getting your feet into a Water object (<see cref="WaterVolume"/>) kills you the same way, and you
    /// come back on the safe ground nearest to where you went in.
    ///
    /// DEATH (2026-12-28): touching a Death object (<see cref="DeathVolume"/>) with any part of your body does the
    /// same, with the same respawn rules. (Not solid since 2026-12-29, so there's no standing on it.)
    ///
    /// DEATH PLANE: falling more than <see cref="DeathPlaneMargin"/> meters below the lowest part of the map
    /// (the map and its challenges, measured once the map is built) kills the player - their health is
    /// emptied, so it's a normal death (death penalty, death counted for wagers, the usual respawn countdown).
    ///
    /// RESPAWN POINT (GameManager asks <see cref="TryGetRespawnPoint"/> when respawning):
    ///   - died in a challenge: in front of it, centred, facing in - the same spot the Teleporter uses
    ///     (Teleporter.TryGetChallengeSpot, changed 2026-11-03), with the camera turned to face the challenge too.
    ///     Dying abandons the run, so they run through the flag again to retry. If that spot has no floor or
    ///     isn't safe (rising water), it's the last safe spot they stood on before running through the start flag;
    ///   - otherwise: the safe ground closest to where they died, preferring spots that aren't inside a
    ///     challenge (so nobody comes back halfway through one they never started).
    /// "Safe ground" = spots this player has actually stood on recently (sampled while grounded and able to
    /// move), so it never picks somewhere unreachable or mid-air. Falls back to a spawn point if there's
    /// nothing yet.
    ///
    /// RESPAWN LOOPS (2026-11-15): a spot can be "stood on" but no good to come back to - e.g. the top of a wall
    /// or roof edge reached with the Jetpack, right over a pool, that you slide off straight into the water.
    ///   - Dying within <see cref="QuickDeathSeconds"/> of coming back at a safe spot forgets that spot and every
    ///     spot within <see cref="BadSpotRadius"/> of it, so the next respawn picks somewhere else.
    ///   - After <see cref="QuickDeathsBeforeRescue"/> such deaths in a row, the next respawn is in front of the
    ///     nearest challenge instead (the Teleporter's checked spot), or a spawn point if there's no challenge.
    ///
    /// Added at runtime to the local player's avatar by NetworkPlayers.Register (no prefab setup).
    /// </summary>
    public class LocalRespawnTracker : MonoBehaviour
    {
        public const float DeathPlaneMargin = 5f;
        private const float SampleInterval = 0.2f;
        private const float MinSampleSpacing = 0.75f;
        private const int HistorySize = 400;
        private const float RespawnLift = 0.1f;

        /// <summary>Dying this soon after coming back at a safe spot counts as a quick death (that spot was no good).</summary>
        public const float QuickDeathSeconds = 6f;
        /// <summary>Quick deaths in a row before the next respawn goes to the nearest challenge.</summary>
        public const int QuickDeathsBeforeRescue = 2;
        /// <summary>A bad respawn spot takes every safe spot this close to it (meters) with it.</summary>
        public const float BadSpotRadius = 4f;

        /// <summary>The local player's tracker, if spawned.</summary>
        public static LocalRespawnTracker Local { get; private set; }

        private struct SafeSpot
        {
            public Vector3 Position;
            public float Yaw;
        }

        private CorePlayerManager m_Player;
        private CoreMovement m_Movement;
        private CharacterController m_Body;
        private Vector3? m_LastFeet; // last frame's
        private readonly List<SafeSpot> m_History = new List<SafeSpot>(HistorySize);
        private int m_HistoryNext;
        private float m_NextSampleTime;
        private SafeSpot? m_LastSafe;

        private SafeSpot? m_ChallengeEntry; // where the current (or just-died-in) challenge run was entered from
        private ChallengeCourse m_ChallengeCourse; // ...and that challenge
        private bool m_InChallenge;
        private bool m_RespawnAtEntry;      // died in a challenge: come back at its entrance

        private Vector3 m_DeathPosition;
        private bool m_HasDeathPosition;
        private bool m_Dying;

        private bool m_Eliminated;
        private float m_RespawnedTime = float.NegativeInfinity;
        private Vector3? m_RespawnedAtSpot; // the safe spot the last respawn used (null: anywhere else)
        private Vector3? m_PendingSpot;     // the one TryGetRespawnPoint just picked, until they're back
        private int m_QuickDeaths;

        private float m_KillY = float.NaN;
        private float m_NextMeasureTime;

        /// <summary>The height below which the player dies (NaN until the map is measured).</summary>
        public float KillY => m_KillY;

        public static void Attach(CorePlayerManager player)
        {
            if (player == null || !player.IsOwner) return;
            if (player.GetComponent<LocalRespawnTracker>() != null) return;
            var tracker = player.gameObject.AddComponent<LocalRespawnTracker>();
            tracker.m_Player = player;
        }

        private void Start()
        {
            if (m_Player == null) m_Player = GetComponent<CorePlayerManager>();
            m_Movement = m_Player != null ? m_Player.CoreMovement : GetComponent<CoreMovement>();
            m_Body = GetComponent<CharacterController>();
            Local = this;

            LocalChallengeTracker.RunStarted += HandleRunStarted;
            LocalChallengeTracker.RunEnded += HandleRunEnded;
            if (m_Player != null && m_Player.PlayerState != null) m_Player.PlayerState.OnLifeStateChanged += HandleLifeStateChanged;
        }

        private void OnDestroy()
        {
            if (Local == this) Local = null;
            LocalChallengeTracker.RunStarted -= HandleRunStarted;
            LocalChallengeTracker.RunEnded -= HandleRunEnded;
            if (m_Player != null && m_Player.PlayerState != null) m_Player.PlayerState.OnLifeStateChanged -= HandleLifeStateChanged;
        }

        private void Update()
        {
            if (m_Player == null || !m_Player.IsSpawned) return;

            bool alive = m_Player.PlayerState == null || m_Player.PlayerState.LifeState != PlayerLifeState.Eliminated;

            // Death objects (Set Object Property > Death): any touch. First, so it's never remembered as safe ground.
            Vector3 feet = m_Body != null ? DeathVolume.FeetOf(m_Body) : transform.position;
            bool touchingDeath = alive && DeathVolume.IsTouching(m_Body, m_LastFeet ?? feet);
            m_LastFeet = feet;
            if (touchingDeath && !m_Dying) Kill();

            // Remember where the player has safely stood.
            // (Not on a moving platform: it won't be there later.)
            if (alive && !touchingDeath && Time.time >= m_NextSampleTime && m_Movement != null && m_Movement.IsGrounded && m_Movement.IsMovementEnabled
                && m_Movement.GroundPlatform == null && !CollapseBlock.LocalPlayerOnOne) // not on things that won't be there later
            {
                m_NextSampleTime = Time.time + SampleInterval;
                RecordSafeSpot(transform.position, transform.eulerAngles.y);
            }

            // Death plane.
            if (float.IsNaN(m_KillY) && Time.time >= m_NextMeasureTime)
            {
                m_NextMeasureTime = Time.time + 0.5f;
                m_KillY = MeasureKillY();
            }
            if (alive && !m_Dying && !float.IsNaN(m_KillY) && transform.position.y < m_KillY)
            {
                Kill();
            }

            // Water objects (Set Object Property > Water): feet a little way into the water.
            if (alive && !m_Dying && WaterVolume.All.Count > 0
                && WaterVolume.IsInWater(transform.position + Vector3.up * WaterVolume.DeathDepth))
            {
                Kill();
            }

            // Rising water (RisingWaterManager) - a death plane that moves.
            if (alive && !m_Dying && RisingWaterManager.TryGetWaterTop(out float waterTop)
                && transform.position.y < waterTop - RisingWaterManager.DeathDepth)
            {
                Kill();
            }
        }

        private void RecordSafeSpot(Vector3 position, float yaw)
        {
            if (m_LastSafe.HasValue && (m_LastSafe.Value.Position - position).sqrMagnitude < MinSampleSpacing * MinSampleSpacing) return;

            var spot = new SafeSpot { Position = position, Yaw = yaw };
            m_LastSafe = spot;
            if (m_History.Count < HistorySize) m_History.Add(spot);
            else
            {
                m_History[m_HistoryNext] = spot;
                m_HistoryNext = (m_HistoryNext + 1) % HistorySize;
            }
        }

        private void Kill()
        {
            m_Dying = true;
            CoreStatsHandler stats = m_Player.CoreStats;
            if (stats == null) return;

            float health = stats.GetCurrentValue(StatKeys.Health);
            stats.ModifyStat(StatKeys.Health, -Mathf.Max(1f, health + 1f), m_Player.OwnerClientId, ModificationSource.Environmental);
        }

        /// <summary>
        /// Kills the local player now, the same way as falling off the map - a hazard touched them (Roller).
        /// Ignored if they're already dead or dying.
        /// </summary>
        public void KillNow()
        {
            if (m_Player == null || m_Dying) return;
            if (m_Player.PlayerState != null && m_Player.PlayerState.LifeState == PlayerLifeState.Eliminated) return;
            Kill();
        }

        /// <summary>
        /// Practice Challenges' quick Retry: forget every safe spot and challenge entrance, so a death after the
        /// retry respawns near where the new run has been, not where the old one ended.
        /// </summary>
        public void ResetHistory()
        {
            m_History.Clear();
            m_HistoryNext = 0;
            m_LastSafe = null;
            m_ChallengeEntry = null;
            m_ChallengeCourse = null;
            m_InChallenge = false;
            m_RespawnAtEntry = false;
            m_HasDeathPosition = false;
            m_RespawnedAtSpot = m_PendingSpot = null;
            m_QuickDeaths = 0;
            m_NextSampleTime = 0f;
            m_KillY = float.NaN; // re-measured (the map may have changed - Change Challenge)
            m_NextMeasureTime = 0f;
        }

        private void HandleLifeStateChanged(PlayerLifeState state)
        {
            if (state == PlayerLifeState.Eliminated)
            {
                m_DeathPosition = transform.position;
                m_HasDeathPosition = true;
                m_Eliminated = true;

                // Died right after coming back at a safe spot: that spot (and its neighbours) is no good.
                if (m_RespawnedAtSpot.HasValue && Time.time - m_RespawnedTime < QuickDeathSeconds)
                {
                    m_QuickDeaths++;
                    int forgotten = ForgetSpotsNear(m_RespawnedAtSpot.Value, BadSpotRadius);
                    Debug.Log($"[Respawn] Died {Time.time - m_RespawnedTime:0.0}s after respawning - forgot {forgotten} safe spot(s) there ({m_QuickDeaths} quick death(s) in a row).", this);
                }
                else
                {
                    m_QuickDeaths = 0;
                }
                m_RespawnedAtSpot = null;
            }
            else
            {
                if (m_Eliminated)
                {
                    m_Eliminated = false;
                    m_RespawnedTime = Time.time;
                    m_RespawnedAtSpot = m_PendingSpot;
                }
                m_PendingSpot = null;
                m_Dying = false;
                if (m_RespawnAtEntry)
                {
                    // Back (at the entrance, by TryGetRespawnPoint) - that run is over.
                    m_RespawnAtEntry = false;
                    if (!m_InChallenge)
                    {
                        m_ChallengeEntry = null;
                        m_ChallengeCourse = null;
                    }
                }
            }
        }

        private void HandleRunStarted(ChallengeCourse course)
        {
            // The newest safe spot still in front of the start flag (the latest samples may already be past it).
            SafeSpot? entry = LatestSafeSpot(course.IsBeforeStart);
            m_ChallengeEntry = entry ?? m_LastSafe ?? new SafeSpot { Position = transform.position, Yaw = transform.eulerAngles.y };
            m_ChallengeCourse = course;
            m_InChallenge = true;
            m_RespawnAtEntry = false;
        }

        private void HandleRunEnded(ChallengeCourse course, LocalChallengeTracker.EndReason reason)
        {
            m_InChallenge = false;
            if (reason == LocalChallengeTracker.EndReason.Died) m_RespawnAtEntry = true;
            else
            {
                m_RespawnAtEntry = false;
                m_ChallengeEntry = null;
                m_ChallengeCourse = null;
            }
        }

        /// <summary>Forgets every safe spot within <paramref name="radius"/> of <paramref name="center"/>. Returns how many.</summary>
        private int ForgetSpotsNear(Vector3 center, float radius)
        {
            // Put the ring buffer in oldest-first order first, so it stays a plain (oldest-first) list afterwards.
            if (m_History.Count >= HistorySize && m_HistoryNext != 0)
            {
                var ordered = new List<SafeSpot>(m_History.Count);
                for (int i = 0; i < m_History.Count; i++) ordered.Add(m_History[(m_HistoryNext + i) % HistorySize]);
                m_History.Clear();
                m_History.AddRange(ordered);
            }
            m_HistoryNext = 0;

            float r2 = radius * radius;
            int removed = m_History.RemoveAll(s => (s.Position - center).sqrMagnitude <= r2);
            if (m_LastSafe.HasValue && (m_LastSafe.Value.Position - center).sqrMagnitude <= r2) m_LastSafe = null;
            return removed;
        }

        /// <summary>
        /// After too many quick deaths: in front of the challenge nearest to where they died (only spots the
        /// Teleporter finds floor at and calls safe). False if there's no challenge.
        /// </summary>
        private bool TryGetRescueSpot(Vector3 near, out Vector3 feet, out Vector3 facing)
        {
            feet = facing = default;
            float best = float.MaxValue;
            bool found = false;
            foreach (ChallengeCourse course in ChallengeCourse.All)
            {
                if (course == null || !course.isActiveAndEnabled) continue;
                if (!Teleporter.TryGetChallengeSpot(course, true, out Vector3 spot, out Vector3 dir)) continue;
                if (WaterVolume.All.Count > 0 && WaterVolume.IsInWater(spot + Vector3.up * WaterVolume.DeathDepth)) continue;
                if (DeathVolume.WouldTouch(spot)) continue;
                if (RisingWaterManager.IsUnderwaterSoon(spot)) continue;
                Vector3 d = spot - near;
                float score = d.x * d.x + d.z * d.z + 0.1f * d.y * d.y;
                if (score >= best) continue;
                best = score;
                feet = spot;
                facing = dir;
                found = true;
            }
            return found;
        }

        /// <summary>The most recently recorded safe spot that <paramref name="accept"/> likes, or null.</summary>
        private SafeSpot? LatestSafeSpot(System.Func<Vector3, bool> accept)
        {
            int count = m_History.Count;
            for (int i = 0; i < count; i++)
            {
                // Newest first: the ring buffer's newest entry is just before m_HistoryNext once it's full.
                int index = count < HistorySize ? count - 1 - i : (m_HistoryNext - 1 - i + HistorySize) % HistorySize;
                SafeSpot spot = m_History[index];
                if (accept(spot.Position)) return spot;
            }
            return null;
        }

        private static bool IsInsideAnyChallenge(Vector3 position)
        {
            foreach (ChallengeCourse course in ChallengeCourse.All)
            {
                if (course != null && course.Contains(position, 0f)) return true;
            }
            return false;
        }

        /// <summary>
        /// Where to bring the player back: by their challenge's entrance while in a challenge, otherwise the
        /// safe ground nearest (sideways first) to where they died. False if there's nowhere known yet.
        /// </summary>
        public bool TryGetRespawnPoint(out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            SafeSpot? chosen = null;
            m_PendingSpot = null;
            if (m_QuickDeaths >= QuickDeathsBeforeRescue && !m_InChallenge && !m_RespawnAtEntry)
            {
                // Respawn loop: in front of the nearest challenge - or, with none, false (a spawn point).
                m_QuickDeaths = 0;
                Vector3 near = m_HasDeathPosition ? m_DeathPosition : transform.position;
                if (!TryGetRescueSpot(near, out Vector3 rescue, out Vector3 rescueFacing))
                {
                    Debug.Log("[Respawn] Too many quick deaths and no challenge to go to - using a spawn point.", this);
                    return false;
                }
                Debug.Log("[Respawn] Too many quick deaths - respawning in front of the nearest challenge.", this);
                position = rescue + Vector3.up * RespawnLift;
                rotation = Quaternion.LookRotation(rescueFacing, Vector3.up);
                if (m_Player != null && m_Player.CoreCamera != null) m_Player.CoreCamera.ResetLook(rotation.eulerAngles.y);
                return true;
            }

            if ((m_InChallenge || m_RespawnAtEntry) && m_ChallengeEntry.HasValue)
            {
                // In front of the challenge, centred and facing in, where the Teleporter puts players - well away
                // from the holes beside its start. The camera is turned to face it too.
                if (m_ChallengeCourse != null && m_ChallengeCourse.isActiveAndEnabled
                    && Teleporter.TryGetChallengeSpot(m_ChallengeCourse, true, out Vector3 feet, out Vector3 facing))
                {
                    position = feet + Vector3.up * RespawnLift;
                    rotation = Quaternion.LookRotation(facing, Vector3.up);
                    if (m_Player != null && m_Player.CoreCamera != null) m_Player.CoreCamera.ResetLook(rotation.eulerAngles.y);
                    return true;
                }
                chosen = m_ChallengeEntry;
            }
            else if (m_History.Count > 0)
            {
                Vector3 target = m_HasDeathPosition ? m_DeathPosition : transform.position;
                // First pass: only spots outside every challenge; if there are none, any spot.
                for (int pass = 0; pass < 2 && !chosen.HasValue; pass++)
                {
                    float best = float.MaxValue;
                    foreach (SafeSpot spot in m_History)
                    {
                        if (WaterVolume.All.Count > 0 && WaterVolume.IsInWater(spot.Position + Vector3.up * WaterVolume.DeathDepth)) continue;
                        if (DeathVolume.WouldTouch(spot.Position)) continue;
                        if (pass == 0 && IsInsideAnyChallenge(spot.Position)) continue;
                        Vector3 d = spot.Position - target;
                        // Sideways distance matters most (a fall is straight down); height breaks ties.
                        float score = d.x * d.x + d.z * d.z + 0.1f * d.y * d.y;
                        if (score < best)
                        {
                            best = score;
                            chosen = spot;
                        }
                    }
                }
            }

            // Rising water: never bring them back somewhere the water is (or is about to be) - put them on the
            // pump that set the current level instead.
            if ((!chosen.HasValue || RisingWaterManager.IsUnderwaterSoon(chosen.Value.Position))
                && RisingWaterManager.TryGetPumpRespawn(out position, out rotation))
            {
                return true;
            }

            if (!chosen.HasValue) return false;
            if (!m_InChallenge && !m_RespawnAtEntry) m_PendingSpot = chosen.Value.Position; // judged by how long they last there
            position = chosen.Value.Position + Vector3.up * RespawnLift;
            rotation = Quaternion.Euler(0f, chosen.Value.Yaw, 0f);
            return true;
        }

        /// <summary>Lowest point of the map (and its challenges) minus the margin; NaN until the map exists.</summary>
        private float MeasureKillY()
        {
            MatchLayout layout = MatchLayout.Current;
            Bounds? bounds = null;

            if (layout != null)
            {
                if (!layout.IsBuilt) return float.NaN;
                bounds = RendererBounds(layout.transform.GetComponentsInChildren<Renderer>(true));
            }
            else
            {
                // A map placed straight into the scene: everything that isn't a player.
                var renderers = new List<Renderer>();
                foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                {
                    if (r.GetComponentInParent<CorePlayerManager>() == null) renderers.Add(r);
                }
                bounds = RendererBounds(renderers);
            }

            if (!bounds.HasValue) return float.NaN;
            float killY = bounds.Value.min.y - DeathPlaneMargin;
            Debug.Log($"[Respawn] Death plane at y = {killY:0.0} (map bottom {bounds.Value.min.y:0.0}).", this);
            return killY;
        }

        private static Bounds? RendererBounds(IEnumerable<Renderer> renderers)
        {
            Bounds? bounds = null;
            foreach (Renderer r in renderers)
            {
                if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (bounds.HasValue)
                {
                    Bounds b = bounds.Value;
                    b.Encapsulate(r.bounds);
                    bounds = b;
                }
                else bounds = r.bounds;
            }
            return bounds;
        }
    }
}
