using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// What everyone needs to know about one mine cart (MatchLayout.NetMineCarts, written by the master client). Where the cart
    /// is isn't in it: every machine works that out from when the ride started and what was held at each junction.
    /// </summary>
    public struct MineCartNetState : INetworkStruct
    {
        public NetworkBool Valid;
        /// <summary>Goes up by one with every ride.</summary>
        public int Ride;
        public NetworkBool Moving;
        /// <summary>The end the ride started from (moving) or the cart is standing at (MineCartTracks.Ends).</summary>
        public int End;
        /// <summary>The rider's player id; 0 = nobody (they jumped out).</summary>
        public int Rider;
        /// <summary>When it sets off (SharedClock, milliseconds).</summary>
        public int StartMs;
        /// <summary>MineCartTracks.Choice per junction, 2 bits each, 16 to an int.</summary>
        public int ChoicesA, ChoicesB;
    }

    /// <summary>
    /// A mine cart (2026-12-28). Any object in a map named mine_cart... that stands at an end of the rails becomes one
    /// (<see cref="MineCarts"/>) - nothing to set up. Interact gets in and it sets off at twice run speed, along the rails to
    /// the next end, where it throws its rider out (<see cref="MineCartRider"/>). A map's cart stays there; the next rider takes it back.
    ///
    /// IN A CHALLENGE (2026-12-29) a cart goes back to where it started once nobody has been riding it for
    /// <see cref="ResetSeconds"/>, or as soon as there's nobody left in the challenge (they died, finished or left).
    ///
    /// JUNCTIONS: holding left or right as the cart's nose reaches the tile turns it that way, if there are rails that way.
    /// Holding nothing, or with nobody in it: straight on, else right, else left. Left and right are the cart's, not the camera's.
    ///
    /// COLLISION: a floor and four walls, so you can walk into it, stand in it or jump into it. While it's moving, a player it
    /// runs into is pushed along (each machine moves its own player).
    ///
    /// NETWORKING: the master client says who gets in and when it sets off. From then on every machine drives its own copy from
    /// the shared clock, so carts are in the same place everywhere without sending positions. The rider's machine decides each
    /// junction and tells everyone. What the rider is holding is sent a little before the junction, so the others usually
    /// take the right way at once; if not, their copy slides over to it.
    /// </summary>
    public sealed class MineCart : MonoBehaviour
    {
        /// <summary>Twice run speed (CoreMovement.moveSpeed is 9 m/s). The same on every machine, so not read from a player.</summary>
        public const float Speed = 18f;

        /// <summary>Seconds to get up to speed.</summary>
        private const float SpeedUpSeconds = 0.4f;

        /// <summary>From getting in to setting off: time for the news to reach everyone.</summary>
        private const float SetOffDelay = 0.35f;

        /// <summary>How close (meters) the player must be to get in.</summary>
        public const float InteractRange = 1.75f;

        /// <summary>The wheels' distance from the cart's middle: it's posed on these two points of the rails, so it swings round turns and tips over ramps.</summary>
        private const float HalfWheelBase = 0.45f;

        /// <summary>The rider's choice is sent ahead from this far before a junction (meters).</summary>
        private const float HintDistance = 5f;

        private const float WallThickness = 0.1f;

        /// <summary>How long a player who has just got out isn't pushed or blocked by the cart.</summary>
        private const float LetThroughSeconds = 0.5f;

        public const int MaxJunctions = 32;

        /// <summary>A challenge's cart goes back to its start this long (seconds) after its last rider got out...</summary>
        private const float ResetSeconds = 3f;

        /// <summary>... or this long after, if there's nobody left in the challenge.</summary>
        private const float EmptyResetSeconds = 0.5f;

        private int m_Index;
        private Transform m_Map; // what the rails are in: the map, or a challenge
        private ChallengeCourse m_Course; // the challenge it's in, or null
        private bool m_ResetsHome;
        private int m_Home;
        private float m_UnusedSince = -1f;
        private MineCartTracks m_Tracks;

        // The ride (or, between rides, standing at m_End).
        private int m_Ride;
        private int m_End;
        private bool m_Moving;
        private int m_Rider;
        private double m_StartTime;
        private MineCartTracks.Route m_Route;
        private readonly MineCartTracks.Choice[] m_Decided = new MineCartTracks.Choice[MaxJunctions];
        private readonly MineCartTracks.Choice[] m_Hinted = new MineCartTracks.Choice[MaxJunctions];
        private int m_SentHintJunction = -1;
        private MineCartTracks.Choice m_SentHint;
        private float m_ArrivedAt = -1f;

        // The model on the rails: where it sits in the cart's own frame (forward = the way it's going).
        private Quaternion m_ModelRotation;
        private Vector3 m_ModelOffset;
        private Vector3 m_Size;      // along the rails, up, across (meters)
        private float m_Nose;        // middle to front
        private MovingPlatform m_Platform;
        private readonly List<Collider> m_Colliders = new List<Collider>();
        private readonly List<Wheel> m_Wheels = new List<Wheel>();

        // Sliding over to the right place after a late correction.
        private Vector3 m_Slide;
        private bool m_Snap = true;

        private CharacterController m_LetThrough;
        private float m_LetThroughUntil;

        private struct Wheel
        {
            public Transform Part;
            public Vector3 Position, Centre, Axis; // in its parent's space
            public Quaternion Rotation;
            public float Radius;
        }

        /// <summary>The middle of the cart on top of the rails, and which way it faces (up = away from the rails).</summary>
        public Vector3 Position { get; private set; }
        public Quaternion Rotation { get; private set; } = Quaternion.identity;

        public Vector3 Forward => Rotation * Vector3.forward;

        /// <summary>Standing at an end with nobody in it, ready to go.</summary>
        public bool IsWaiting => !m_Moving && m_Route == null;

        public bool IsMoving => m_Moving;

        /// <summary>The rider's player id, or 0.</summary>
        public ulong Rider => m_Moving && m_Rider > 0 ? (ulong)m_Rider : 0;

        /// <summary>Top of the floor inside, and of the front wall, above the rails (meters).</summary>
        public float FloorHeight => m_Size.y * 0.335f;
        public float RimHeight => m_Size.y;

        public float HalfLength => m_Size.x * 0.5f;

        public Bounds WorldBounds => new Bounds(Position + Vector3.up * (m_Size.y * 0.5f), new Vector3(m_Size.x, m_Size.y, m_Size.x));

        // =====================================================================================
        // Setting up
        // =====================================================================================

        /// <summary>
        /// Makes this object a mine cart standing at end <paramref name="end"/>. <paramref name="resetsHome"/>: it's part of a
        /// challenge (<paramref name="course"/>) and goes back there after use. False if it has nothing to show.
        /// </summary>
        internal bool Setup(int index, Transform map, MineCartTracks tracks, int end, bool resetsHome = false, ChallengeCourse course = null)
        {
            m_ResetsHome = resetsHome;
            m_Course = course;
            m_Home = end;
            m_Index = index;
            m_Map = map;
            m_Tracks = tracks;
            m_End = end;

            EndPose(end, out Vector3 position, out Quaternion rotation);

            // How big it is, along the rails and across.
            Bounds size = default;
            bool any = false;
            Matrix4x4 toCart = Matrix4x4.TRS(position, rotation, Vector3.one).inverse;
            foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Matrix4x4 m = toCart * filter.transform.localToWorldMatrix;
                Bounds b = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = m.MultiplyPoint3x4(corner);
                    if (!any) { size = new Bounds(p, Vector3.zero); any = true; }
                    else size.Encapsulate(p);
                }
            }
            if (!any) return false;

            m_Size = new Vector3(size.size.z, size.max.y, size.size.x);
            m_Nose = m_Size.x * 0.5f;

            // Turned the way it was placed, and its height left alone, but centred on the end tile.
            m_ModelRotation = Quaternion.Inverse(rotation) * transform.rotation;
            m_ModelOffset = Quaternion.Inverse(rotation) * (transform.position - position) - new Vector3(size.center.x, 0f, size.center.z);

            m_Platform = MovingPlatform.AddDriven(transform); // carries whoever stands in it
            Place(position, rotation, true);
            AddColliders(position, rotation);
            FindWheels(rotation);
            return true;
        }

        private void AddColliders(Vector3 position, Quaternion rotation)
        {
            foreach (Collider own in GetComponentsInChildren<Collider>(true)) Destroy(own); // these replace any put on by hand

            var go = new GameObject("Cart Colliders") { layer = gameObject.layer };
            Transform t = go.transform;
            t.rotation = rotation;
            t.SetParent(transform, true); // lined up with the cart, not with however the model is turned
            Vector3 scale = transform.lossyScale;
            t.localScale = new Vector3(1f / Mathf.Max(1e-4f, Mathf.Abs(scale.x)), 1f / Mathf.Max(1e-4f, Mathf.Abs(scale.y)), 1f / Mathf.Max(1e-4f, Mathf.Abs(scale.z)));
            t.SetPositionAndRotation(position, rotation);

            float length = m_Size.x, height = m_Size.y, width = m_Size.z, floor = FloorHeight, wall = height - floor * 0.75f;
            Box(go, new Vector3(0f, floor * 0.6f, 0f), new Vector3(width * 0.95f, floor * 0.8f, length * 0.85f));
            foreach (int side in new[] { -1, 1 })
            {
                Box(go, new Vector3(0f, height - wall * 0.5f, side * (length - WallThickness) * 0.5f), new Vector3(width, wall, WallThickness));
                Box(go, new Vector3(side * (width - WallThickness) * 0.5f, height - wall * 0.5f, 0f), new Vector3(WallThickness, wall, length));
            }
        }

        private void Box(GameObject on, Vector3 centre, Vector3 size)
        {
            var box = on.AddComponent<BoxCollider>();
            box.center = centre;
            box.size = size;
            m_Colliders.Add(box);
        }

        /// <summary>The model's separate wheel parts (named wheel_...) turn as it rolls.</summary>
        private void FindWheels(Quaternion rotation)
        {
            foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>(true))
            {
                Transform part = filter.transform;
                if (part == transform || filter.sharedMesh == null || !part.name.StartsWith("wheel_", System.StringComparison.OrdinalIgnoreCase)) continue;
                Transform parent = part.parent;
                Bounds b = filter.sharedMesh.bounds;
                float height = part.TransformVector(new Vector3(0f, b.size.y, 0f)).magnitude, depth = part.TransformVector(new Vector3(0f, 0f, b.size.z)).magnitude,
                    across = part.TransformVector(new Vector3(b.size.x, 0f, 0f)).magnitude;
                m_Wheels.Add(new Wheel
                {
                    Part = part, Position = part.localPosition, Rotation = part.localRotation,
                    Centre = parent.InverseTransformPoint(part.TransformPoint(b.center)),
                    Axis = parent.InverseTransformDirection(rotation * Vector3.right),
                    Radius = Mathf.Max(0.05f, Mathf.Max(height, Mathf.Max(depth, across)) * 0.5f)
                });
            }
        }

        // =====================================================================================
        // Rides
        // =====================================================================================

        /// <summary>Once a frame, before the players move: catches up with what the master sent, moves the cart, and its rider with it.</summary>
        internal void Step(double now, float deltaTime)
        {
            FollowMaster();
            if (m_ResetsHome && MineCarts.IsMaster) CheckReset();

            if (!m_Moving && m_Route == null)
            {
                EndPose(m_End, out Vector3 at, out Quaternion facing);
                Place(at, facing, true);
                LettingThrough();
                return;
            }

            float seconds = Mathf.Max(0f, (float)(now - m_StartTime));
            float distance = seconds < SpeedUpSeconds ? Speed * seconds * seconds / (2f * SpeedUpSeconds) : Speed * (seconds - SpeedUpSeconds * 0.5f);

            MineCartRider local = MineCartRider.Local;
            bool localRiding = local != null && local.Cart == this;
            if (localRiding && m_Moving) SendHint(distance);

            // Junctions are decided as the nose reaches them.
            while (!m_Route.Finished && m_Route.Length <= distance + m_Nose)
            {
                m_Route.Extend(m_Route.NextIsJunction ? Decide(m_Route.Junctions, localRiding) : MineCartTracks.Choice.None);
            }

            bool arrived = m_Route.Finished && distance >= m_Route.Length;
            if (arrived) distance = m_Route.Length;

            Vector3 front = m_Map.TransformPoint(m_Route.PointAt(distance + HalfWheelBase));
            Vector3 back = m_Map.TransformPoint(m_Route.PointAt(distance - HalfWheelBase));
            Vector3 position = (front + back) * 0.5f + m_Slide;
            m_Slide = Vector3.MoveTowards(Vector3.Lerp(m_Slide, Vector3.zero, deltaTime * 12f), Vector3.zero, deltaTime * 0.5f);
            Roll(distance);
            Place(position, Quaternion.LookRotation(front - back, Vector3.up), m_Snap);
            m_Snap = false;

            if (localRiding) local.Seat();
            else PushLocalPlayer(deltaTime, arrived);

            if (!arrived) return;

            int end = m_Route.End;
            Vector3 way = Flat(Forward);
            if (m_ArrivedAt < 0f)
            {
                m_ArrivedAt = Time.time;
                if (localRiding) local.ThrowOut(way);
            }
            if (end < 0) return; // the rails just stop, with no end tile: nowhere to stand (Link counts those as ends, so not expected)

            // The master closes the ride, once it has heard what was held at every junction (or hasn't, for a second).
            if (MineCarts.IsMaster && m_Moving && (AllDecided() || Time.time - m_ArrivedAt > 1f))
            {
                m_End = end;
                m_Moving = false;
                m_Rider = 0;
                Publish();
            }
            if (!m_Moving) FinishRide();
        }

        /// <summary>Adopts the master's newest state: a ride that started, choices we missed, a rider who left, or where it stopped.</summary>
        private void FollowMaster()
        {
            MatchLayout layout = MatchLayout.Current;
            if (layout == null || !layout.TryGetMineCart(m_Index, out MineCartNetState state)) return;
            if (state.Ride < m_Ride) return; // not caught up with us yet

            if (state.Ride > m_Ride)
            {
                m_Ride = state.Ride;
                if (state.Moving) BeginRide(state);
                else
                {
                    // Sent back to its start, or we joined late or missed the whole ride.
                    StandAt(ValidEnd(state.End));
                }
                return;
            }

            if (MineCarts.IsMaster) return; // it's our own
            if (!m_Moving) return;
            for (int i = 0; i < MaxJunctions; i++)
            {
                MineCartTracks.Choice choice = Unpack(state, i);
                if (choice != MineCartTracks.Choice.Unknown) SetDecided(i, choice);
            }
            if (state.Moving)
            {
                if (state.Rider == 0) m_Rider = 0;
                return;
            }

            // Over. Ours normally gets there within a moment; it's put right if it was heading somewhere else.
            m_End = ValidEnd(state.End);
            if (m_Route != null && m_Route.Finished && m_Route.End == m_End && m_ArrivedAt < 0f) return;
            m_Moving = false;
            m_Rider = 0;
            FinishRide();
        }

        private void BeginRide(MineCartNetState state)
        {
            m_End = ValidEnd(state.End);
            m_Moving = true;
            m_Rider = state.Rider;
            m_StartTime = state.StartMs / 1000.0;
            m_Route = new MineCartTracks.Route(m_Tracks, m_End);
            m_ArrivedAt = -1f;
            m_SentHintJunction = -1;
            m_SentHint = MineCartTracks.Choice.Unknown;
            m_Slide = Vector3.zero;
            m_Snap = true;
            for (int i = 0; i < MaxJunctions; i++)
            {
                m_Decided[i] = Unpack(state, i);
                m_Hinted[i] = MineCartTracks.Choice.Unknown;
            }

            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return;
            if (m_Rider != 0 && (ulong)m_Rider == local.OwnerClientId)
            {
                MineCartRider rider = MineCartRider.For(local);
                if (rider == null || !rider.GetIn(this)) SendLeave(); // fell over, or somewhere else by now
            }
            else if (m_Rider != 0 && IsInside(local.transform.position))
            {
                // Somebody else is taking it: there's only room for one.
                CoreMovement motor = local.CoreMovement;
                if (motor != null && !motor.MovementAbilityActive())
                {
                    LetThrough(local);
                    motor.SetVerticalVelocity(9f);
                    motor.ApplyExternalForce(Rotation * Vector3.right * 8f, ForceMode.Impulse);
                }
            }
        }

        // =====================================================================================
        // Back to the start (challenges)
        // =====================================================================================

        /// <summary>Master: nobody's using it any more, and it isn't where it started.</summary>
        private void CheckReset()
        {
            bool atHome = !m_Moving && m_End == m_Home;
            bool ridden = m_Moving && RiderIsHere && m_ArrivedAt < 0f;
            if (atHome || ridden)
            {
                m_UnusedSince = -1f;
                return;
            }
            if (m_UnusedSince < 0f) m_UnusedSince = Time.time;
            float unused = Time.time - m_UnusedSince;
            if (unused >= ResetSeconds || (unused >= EmptyResetSeconds && !AnyoneInChallenge())) ResetHome();
        }

        private bool AnyoneInChallenge()
        {
            if (m_Course == null) return true; // can't tell: the longer wait decides
            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (player == null || (player.PlayerState != null && player.PlayerState.LifeState == PlayerLifeState.Eliminated)) continue;
                if (m_Course.Contains(player.transform.position, 0.2f)) return true;
            }
            return false;
        }

        /// <summary>Master: back to where it started, for everyone (a new ride number that isn't moving).</summary>
        internal void ResetHome()
        {
            if (!MineCarts.IsMaster || (!m_Moving && m_End == m_Home)) return;
            m_Ride++;
            for (int i = 0; i < MaxJunctions; i++) m_Decided[i] = MineCartTracks.Choice.Unknown;
            StandAt(m_Home);
            m_UnusedSince = -1f;
            Publish();
        }

        /// <summary>Puts it at an end, there and then, whatever it was doing.</summary>
        private void StandAt(int end)
        {
            m_End = end;
            m_Moving = false;
            m_Rider = 0;
            FinishRide();
            m_Snap = true;

            // Our player was still in it (their clock a little behind): out, where they are. And if it now stands on top of them,
            // they can walk out of it.
            CorePlayerManager local = NetworkPlayers.Local;
            MineCartRider rider = MineCartRider.Local;
            if (rider != null && rider.Cart == this) rider.Cancel();
            if (local == null) return;
            EndPose(end, out Vector3 position, out _);
            Vector3 apart = local.transform.position - position;
            if (new Vector2(apart.x, apart.z).magnitude < HalfLength + 0.5f && Mathf.Abs(apart.y) < 2.5f) LetThrough(local);
        }

        private void FinishRide()
        {
            m_Route = null;
            m_ArrivedAt = -1f;
            m_Slide = Vector3.zero;
        }

        /// <summary>What happens at junction <paramref name="junction"/>, now that the nose is there.</summary>
        private MineCartTracks.Choice Decide(int junction, bool localRiding)
        {
            if (junction >= MaxJunctions) return MineCartTracks.Choice.None;
            if (m_Decided[junction] != MineCartTracks.Choice.Unknown) return m_Decided[junction];
            if (localRiding && m_Moving)
            {
                MineCartTracks.Choice held = MineCartRider.Local.HeldTurn;
                m_Decided[junction] = held;
                MatchLayout layout = MatchLayout.Current;
                if (layout != null) layout.RPC_MineCartChoice(m_Index, m_Ride, junction, (byte)held, 1);
                return held;
            }
            if (!RiderIsHere) return MineCartTracks.Choice.None;
            return m_Hinted[junction] != MineCartTracks.Choice.Unknown ? m_Hinted[junction] : MineCartTracks.Choice.None;
        }

        private bool RiderIsHere => m_Rider > 0 && NetworkPlayers.TryGet((ulong)m_Rider, out _);

        private bool AllDecided()
        {
            if (!RiderIsHere) return true;
            for (int i = 0; i < Mathf.Min(m_Route.Junctions, MaxJunctions); i++)
            {
                if (m_Decided[i] == MineCartTracks.Choice.Unknown) return false;
            }
            return true;
        }

        private void SendHint(float distance)
        {
            int junction = m_Route.Junctions;
            if (junction >= MaxJunctions || !m_Route.JunctionAhead(distance + m_Nose, HintDistance)) return;
            MineCartTracks.Choice held = MineCartRider.Local.HeldTurn;
            if (junction == m_SentHintJunction && held == m_SentHint) return;
            if (junction != m_SentHintJunction && held == MineCartTracks.Choice.None) return; // what they'd assume anyway
            m_SentHintJunction = junction;
            m_SentHint = held;
            MatchLayout layout = MatchLayout.Current;
            if (layout != null) layout.RPC_MineCartChoice(m_Index, m_Ride, junction, (byte)held, 0);
        }

        /// <summary>A junction is settled. If this copy already went the other way, it goes back and slides over.</summary>
        private void SetDecided(int junction, MineCartTracks.Choice choice)
        {
            if (junction < 0 || junction >= MaxJunctions || m_Decided[junction] != MineCartTracks.Choice.Unknown) return;
            m_Decided[junction] = choice;
            if (m_Route == null || !m_Route.TryGetHeld(junction, out MineCartTracks.Choice held) || held == choice) return;

            double now = SharedClock.Now;
            float distance = Mathf.Max(0f, Speed * ((float)(now - m_StartTime) - SpeedUpSeconds * 0.5f));
            Vector3 before = m_Map.TransformPoint(m_Route.PointAt(Mathf.Min(distance, m_Route.Length)));
            m_Route.Rewind(junction);
            while (!m_Route.Finished && m_Route.Length <= distance + m_Nose)
            {
                m_Route.Extend(m_Route.NextIsJunction ? Decide(m_Route.Junctions, false) : MineCartTracks.Choice.None);
            }
            m_Slide += before - m_Map.TransformPoint(m_Route.PointAt(Mathf.Min(distance, m_Route.Length)));
            m_ArrivedAt = -1f;
        }

        // =====================================================================================
        // Messages (through MatchLayout)
        // =====================================================================================

        /// <summary>Master: <paramref name="player"/> wants to get in. First come, first served.</summary>
        internal void HandleBoard(int player)
        {
            if (!MineCarts.IsMaster || !IsWaiting || player <= 0) return;
            m_Ride++;
            var state = new MineCartNetState
            {
                Valid = true, Ride = m_Ride, Moving = true, End = m_End, Rider = player,
                StartMs = (int)((SharedClock.Now + SetOffDelay) * 1000.0)
            };
            MatchLayout.Current.SetMineCart(m_Index, state);
            BeginRide(state);
        }

        internal void HandleChoice(int ride, int junction, MineCartTracks.Choice choice, bool decided)
        {
            if (ride != m_Ride || !m_Moving || junction < 0 || junction >= MaxJunctions) return;
            if (decided) SetDecided(junction, choice);
            else m_Hinted[junction] = choice;
            if (decided && MineCarts.IsMaster) Publish();
        }

        /// <summary>The rider got out after <paramref name="junctions"/> junctions: the cart goes on by itself, the default way.</summary>
        internal void HandleLeave(int ride, int junctions)
        {
            if (ride != m_Ride || !m_Moving) return;
            m_Rider = 0;
            for (int i = Mathf.Max(0, junctions); i < MaxJunctions; i++) SetDecided(i, MineCartTracks.Choice.None);
            if (MineCarts.IsMaster) Publish();
        }

        internal void SendLeave()
        {
            int junctions = m_Route != null ? m_Route.Junctions : 0;
            MatchLayout layout = MatchLayout.Current;
            if (layout != null && m_Moving) layout.RPC_LeaveMineCart(m_Index, m_Ride, junctions);
            m_Rider = 0;
        }

        /// <summary>Master: writes what everyone needs to know.</summary>
        internal void Publish()
        {
            MatchLayout layout = MatchLayout.Current;
            if (layout == null || !MineCarts.IsMaster) return;
            var state = new MineCartNetState
            {
                Valid = true, Ride = m_Ride, Moving = m_Moving, End = m_End, Rider = m_Rider, StartMs = (int)(m_StartTime * 1000.0)
            };
            for (int i = 0; i < MaxJunctions; i++)
            {
                int bits = (int)m_Decided[i] << (i % 16 * 2);
                if (i < 16) state.ChoicesA |= bits;
                else state.ChoicesB |= bits;
            }
            layout.SetMineCart(m_Index, state);
        }

        private static MineCartTracks.Choice Unpack(MineCartNetState state, int junction) =>
            (MineCartTracks.Choice)((junction < 16 ? state.ChoicesA : state.ChoicesB) >> (junction % 16 * 2) & 3);

        private int ValidEnd(int end) => Mathf.Clamp(end, 0, m_Tracks.Ends.Count - 1);

        // =====================================================================================
        // Moving it
        // =====================================================================================

        private void EndPose(int end, out Vector3 position, out Quaternion rotation)
        {
            MineCartTracks.Cell cell = m_Tracks.Cells[m_Tracks.Ends[end]];
            position = m_Map.TransformPoint(cell.Centre);
            rotation = Quaternion.LookRotation(m_Map.TransformDirection(MineCartTracks.Direction(m_Tracks.HeadingOut(end))), Vector3.up);
        }

        private void Place(Vector3 position, Quaternion rotation, bool snap)
        {
            Position = position;
            Rotation = rotation;
            m_Platform.BeginDrivenMove();
            transform.SetPositionAndRotation(position + rotation * m_ModelOffset, rotation * m_ModelRotation);
            m_Platform.EndDrivenMove(Time.deltaTime, snap);
        }

        private void Roll(float distance)
        {
            foreach (Wheel wheel in m_Wheels)
            {
                if (wheel.Part == null) continue;
                Quaternion turn = Quaternion.AngleAxis(distance / wheel.Radius * Mathf.Rad2Deg % 360f, wheel.Axis);
                wheel.Part.localRotation = turn * wheel.Rotation;
                wheel.Part.localPosition = wheel.Centre + turn * (wheel.Position - wheel.Centre);
            }
        }

        /// <summary>Where the rider's feet go: on the floor, a little towards the front so their hands reach the rim.</summary>
        public Vector3 SeatPoint => Position + Rotation * new Vector3(0f, FloorHeight + 0.02f, HalfLength * SeatForward);

        private const float SeatForward = 0.38f;

        /// <summary>Where a hand holds the front rim (<paramref name="side"/>: -1 left, 1 right).</summary>
        public Vector3 HandPoint(int side) => Position + Rotation * new Vector3(side * Mathf.Min(0.26f, m_Size.z * 0.3f), RimHeight + 0.03f, HalfLength - WallThickness * 0.5f);

        // =====================================================================================
        // This machine's player, when they're not riding it
        // =====================================================================================

        /// <summary>Are feet at this point standing in the cart?</summary>
        public bool IsInside(Vector3 feet)
        {
            Vector3 p = Quaternion.Inverse(Rotation) * (feet - Position);
            return Mathf.Abs(p.z) < HalfLength && Mathf.Abs(p.x) < m_Size.z * 0.5f && p.y > FloorHeight - 0.25f && p.y < RimHeight + 0.5f;
        }

        /// <summary>The player has just got out: they pass through the cart for a moment instead of catching on its walls.</summary>
        internal void LetThrough(CorePlayerManager player)
        {
            StopLettingThrough();
            m_LetThrough = player != null ? player.GetComponentInChildren<CharacterController>() : null;
            m_LetThroughUntil = Time.time + LetThroughSeconds;
            IgnorePlayer(m_LetThrough, true);
        }

        /// <summary>Is a player still being let through? Stops once their time is up and they're clear of the cart.</summary>
        private bool LettingThrough()
        {
            if (m_LetThrough == null) return false;
            Vector3 p = Quaternion.Inverse(Rotation) * (m_LetThrough.transform.position - Position);
            bool clear = Mathf.Abs(p.z) > HalfLength + m_LetThrough.radius || Mathf.Abs(p.x) > m_Size.z * 0.5f + m_LetThrough.radius || p.y > RimHeight || p.y < -m_LetThrough.height;
            if (Time.time < m_LetThroughUntil || (!clear && Time.time < m_LetThroughUntil + 1.5f)) return true;
            StopLettingThrough();
            return false;
        }

        private void StopLettingThrough()
        {
            if (m_LetThrough != null) IgnorePlayer(m_LetThrough, false);
            m_LetThrough = null;
        }

        private void IgnorePlayer(CharacterController body, bool ignore)
        {
            if (body == null) return;
            foreach (Collider part in m_Colliders)
            {
                if (part != null) Physics.IgnoreCollision(body, part, ignore);
            }
        }

        private void PushLocalPlayer(float deltaTime, bool arrived)
        {
            CorePlayerManager local = NetworkPlayers.Local;
            CoreMovement motor = local != null ? local.CoreMovement : null;
            if (motor == null || !motor.TryGetComponent(out CharacterController body) || !body.enabled) return;

            // In the cart's own frame: z along the rails (it moves towards +z), x across.
            Vector3 feet = body.transform.position;
            Vector3 p = Quaternion.Inverse(Rotation) * (feet - Position);
            float reachAlong = HalfLength + body.radius + body.skinWidth, reachAcross = m_Size.z * 0.5f + body.radius + body.skinWidth;
            bool touching = Mathf.Abs(p.z) < reachAlong && Mathf.Abs(p.x) < reachAcross && p.y < RimHeight - 0.1f && p.y > -body.height;

            if (LettingThrough()) return;
            if (!touching || arrived || !m_Moving || IsInside(feet) || motor.MovementAbilityActive()) return;
            if (local.PlayerState != null && local.PlayerState.LifeState == PlayerLifeState.Eliminated) return;

            // Hit by the front: along with it. Brushed by the side: out of the way.
            Vector3 along = Flat(Forward), across = Flat(Rotation * Vector3.right) * (p.x < 0f ? -1f : 1f);
            float ahead = reachAlong - p.z, aside = reachAcross - Mathf.Abs(p.x);
            bool byTheFront = ahead <= Mathf.Max(0.6f, Speed * deltaTime * 2f);

            IgnorePlayer(body, true); // its own walls are in the way of the push
            Vector3 before = body.transform.position;
            Vector3 push = byTheFront ? along * ahead : across * aside;
            body.Move(push);
            bool stuck = (body.transform.position - before).magnitude < push.magnitude * 0.5f;
            if (stuck && byTheFront) body.Move(across * aside); // a wall ahead: squeezed out to the side
            IgnorePlayer(body, false);

            // Nowhere to go at all (pinned in a narrow tunnel): the cart passes through them rather than jamming.
            p = Quaternion.Inverse(Rotation) * (body.transform.position - Position);
            if (stuck && Mathf.Abs(p.z) < reachAlong - 0.1f && Mathf.Abs(p.x) < reachAcross - 0.1f) LetThrough(local);
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        private void OnDisable() => StopLettingThrough();
    }
}
