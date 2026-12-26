using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Challenge 16.37, "The Monty Hall Problem" (2026-12-25). Three doors: behind two of them a goat, behind the third a clear
    /// way through to the finish. Which door is the good one is rolled every time.
    ///
    ///   - THE BUTTONS (Interact) are the first pick in the Monty Hall problem: press the one in front of a door and one of the
    ///     OTHER two doors opens - always one with a goat. Then stay with your door, or switch. One press per attempt, and only
    ///     while every door is still shut.
    ///   - THE DOORS (Interact, from in front) slide up. They work from the start - no need to press a button first.
    ///   - THE GOATS. Open a goat's door yourself and it comes straight out, too fast to react to (<see cref="ChargeSpeed"/>).
    ///     Being hit doesn't kill: it throws the player up and back out of the challenge (which ends their run like any other
    ///     way of leaving). A goat that a button revealed stands in its doorway instead, and charges whoever walks up to it -
    ///     otherwise its open door would be a free way through. After a charge a goat goes back to its place, and guards it.
    ///   - RESET. Once nobody is left inside, everything snaps back - doors shut, buttons up, goats in place - and the good door
    ///     is rolled again. A player the goat didn't manage to throw out is still inside, so nothing resets and they can go on
    ///     to another door; so can a friend who came in with them.
    ///
    /// NETWORK: the state (good door, open doors, button) is one networked number per challenge, kept by the master client
    /// (ChallengeManager.NetCourseStates), so everyone - late joiners too - sees the same. Players ask the master to open a door
    /// or press a button; the player's own machine opens their door at once rather than waiting for the answer. The goats
    /// themselves aren't networked: each machine runs them off the doors and where the players are, and only ever throws its
    /// own player - like the spikes.
    ///
    /// SET-UP: none beyond names. When MatchLayout builds the match, any challenge with <c>door1..3</c>, <c>door1_button..</c>
    /// and two <c>low_poly_goat...</c> objects directly under its root gets this. The start is on the side the doors are in front
    /// of, along the challenge's own Z. The goat's tackling pose is Resources/MontyHall/low_poly_goat_tackle.obj (the same goat,
    /// posed). If there's a Resources/MontyHall/Goat sound, it plays when a goat charges or is revealed.
    /// </summary>
    [DefaultExecutionOrder(-190)] // like the collapse blocks: moving colliders go before the players
    public class MontyHall : MonoBehaviour
    {
        // ---- Tuning ----

        /// <summary>How fast a goat charges, m/s (players run at 9).</summary>
        public const float ChargeSpeed = 45f;

        /// <summary>Seconds for a door a player opened to slide up, and for the slower one a button opens.</summary>
        public const float DoorSeconds = 0.2f;
        public const float RevealDoorSeconds = 0.9f;

        /// <summary>Seconds from a player opening a goat's door to the goat setting off (the door has to be clear of it).</summary>
        public const float ChargeDelay = 0.12f;

        /// <summary>... and from someone walking up to a goat that's guarding its open doorway.</summary>
        public const float GuardDelay = 0.05f;

        /// <summary>A hit throws the player up at this speed (m/s; gravity is 30) ...</summary>
        public const float KnockUpSpeed = 13f;

        /// <summary>... and back until they're this far (m) outside the challenge.</summary>
        public const float KnockPastEdge = 4f;

        /// <summary>A charging goat hits everything in its lane: this far (m) either side of its middle, and this high off the floor.</summary>
        public const float HitHalfWidth = 2.2f;
        public const float HitHeight = 4.2f;

        /// <summary>
        /// A charging goat veers (m/s, sideways) at whoever is in front of it, up to this far (m) off its line - so opening its door
        /// while running past to the side doesn't get you clear either. In the doorway there's only so much room to do it.
        /// </summary>
        public const float VeerSpeed = 25f;
        public const float MaxVeer = 3f;
        private const float MaxVeerInDoorway = 1.2f;

        /// <summary>How far in front of a door, and round a button, Interact reaches (m).</summary>
        public const float DoorReach = 2.5f;
        public const float ButtonReach = 2.2f;

        /// <summary>
        /// A door only opens for a player whose feet are within this (m) of the floor. Jumping (5 m) and opening the door from
        /// up there would let the goat run by underneath every time.
        /// </summary>
        public const float MaxFeetAboveFloor = 1f;

        /// <summary>A goat guarding an open doorway charges anyone within this (m) in front of the doorway.</summary>
        public const float GuardReach = 1.5f;

        /// <summary>Seconds the challenge has to be empty before it resets.</summary>
        public const float EmptySeconds = 0.25f;

        private const float RestSeconds = 0.25f;   // at the end of a charge
        private const float ReturnSeconds = 0.55f; // back to its doorway
        private const float ButtonTravel = 0.35f;  // how far a pressed button sinks
        private const float ButtonSeconds = 0.1f;
        private const float PredictSeconds = 1.5f; // how long this machine trusts its own door press without the master's answer
        private const float MarkerMargin = 12f;    // arrows show to players in the challenge or this close to it (m)

        private const string TacklePath = "MontyHall/low_poly_goat_tackle";
        private const string GoatSoundPath = "MontyHall/Goat";

        // ---- The networked number ----
        // bits 0-1: the good door (1-3; 0 = not rolled yet); 2-4: doors open; 5-6: the button pressed (1-3, 0 = none);
        // 7-8: the door that button opened (1-3, 0 = none); 9 and up: counts the resets.
        private static int Win(int s) => s & 3;
        private static int OpenMask(int s) => (s >> 2) & 7;
        private static int Picked(int s) => (s >> 5) & 3;
        private static int Revealed(int s) => (s >> 7) & 3;
        private static int Epoch(int s) => (s >> 9) & 0x3FFFFF;

        // Requests to the master: bits 0-2 = what (1-3 open that door, 4-6 press that button), 3 and up = the reset count it's for.
        private const int PressButton = 3;

        private enum GoatState { Hidden, Guarding, AboutToCharge, Charging, Resting, Returning }

        private class Door
        {
            public Transform T;
            public Vector3 Closed;   // local position when shut
            public Bounds Box;       // shut, in the challenge's space
            public float Height;
            public bool Open;
            public float Raised;     // 0 shut .. 1 open
            public float Seconds = DoorSeconds;
        }

        private class Button
        {
            public Transform T;
            public Vector3 Up;
            public Bounds Box;
            public float Pressed;    // 0 up .. 1 down
        }

        private class Goat
        {
            public Transform Idle, Tackle;
            public Renderer[] IdleRenderers, TackleRenderers;
            public Vector3 Home;     // as placed in the prefab (its lane's X is the door's)
            public float Nose, Tail; // how far the tackling goat reaches ahead of / behind its origin
            public int Door;         // 0-2
            public GoatState State;
            public float Since;      // Time.time the state began (AboutToCharge: when it sets off)
            public float Out;        // how far (m) it is from its place
            public float Side;       // and how far (m) off its line
            public float ReturnSide; // ... when it started back
            public bool HitLocalPlayer;
        }

        private static readonly List<MontyHall> s_All = new List<MontyHall>();

        private ChallengeCourse m_Course;
        private readonly Door[] m_Doors = new Door[3];
        private readonly Button[] m_Buttons = new Button[3];
        private readonly Goat[] m_Goats = new Goat[2];
        private float m_Forward = 1f;    // which way along local Z the goats run (towards the start)
        private float m_Floor;           // local Y
        private float m_StartEdge;       // local Z of the challenge's edge on the start side
        private float m_ChargeDistance;
        private bool m_Ready;

        private int m_State;
        private int m_Epoch = -1;
        private int m_PredictedOpen;
        private float m_PredictUntil;
        private float m_EmptyFor;
        private InputBindingsData m_Bindings;
        private AudioClip m_GoatSound;

        // =====================================================================================
        // Set-up
        // =====================================================================================

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            MatchLayout.Built -= OnMatchBuilt;
            MatchLayout.Built += OnMatchBuilt;
        }

        private static void OnMatchBuilt(MatchLayout layout)
        {
            if (layout == null) return;
            foreach (ChallengeCourse course in layout.GetComponentsInChildren<ChallengeCourse>(true))
            {
                if (course.GetComponent<MontyHall>() != null || Child(course.transform, "door1_button") == null) continue;
                var monty = course.gameObject.AddComponent<MontyHall>();
                if (!monty.SetUp(course)) Destroy(monty);
            }
        }

        private static Transform Child(Transform root, string childName)
        {
            foreach (Transform t in root)
            {
                if (string.Equals(t.name, childName, StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        private bool SetUp(ChallengeCourse course)
        {
            m_Course = course;

            for (int i = 0; i < 3; i++)
            {
                Transform door = Child(transform, "door" + (i + 1));
                Transform button = Child(transform, "door" + (i + 1) + "_button");
                if (door == null || button == null || !TryGetBox(door, out Bounds doorBox) || !TryGetBox(button, out Bounds buttonBox))
                {
                    Debug.LogWarning($"[MontyHall] '{name}' needs door{i + 1} and door{i + 1}_button (with meshes) directly under it.", this);
                    return false;
                }
                m_Doors[i] = new Door { T = door, Closed = door.localPosition, Box = doorBox, Height = doorBox.size.y };
                m_Buttons[i] = new Button { T = button, Up = button.localPosition, Box = buttonBox };
            }

            var goats = new List<Transform>();
            foreach (Transform t in transform)
            {
                if (t.name.StartsWith("low_poly_goat", StringComparison.OrdinalIgnoreCase)) goats.Add(t);
            }
            if (goats.Count < 2)
            {
                Debug.LogWarning($"[MontyHall] '{name}' needs two low_poly_goat objects directly under it.", this);
                return false;
            }

            m_Floor = m_Doors[0].Box.min.y;
            m_Forward = m_Doors[0].Box.center.z >= goats[0].localPosition.z ? 1f : -1f;
            m_StartEdge = DoorFront(0) + m_Forward * 9.5f;
            if (course.TryGetEntrance(out Vector3 entrance, out _)) m_StartEdge = transform.InverseTransformPoint(entrance).z - m_Forward; // (half a cell outside the edge)

            var tacklePrefab = Resources.Load<GameObject>(TacklePath);
            if (tacklePrefab == null) Debug.LogWarning($"[MontyHall] Couldn't find Resources/{TacklePath} - the goats charge standing up.", this);
            for (int i = 0; i < 2; i++)
            {
                m_Goats[i] = MakeGoat(goats[i], tacklePrefab);
                SetGoat(m_Goats[i], GoatState.Hidden);
            }
            m_ChargeDistance = Mathf.Max(4f, (m_StartEdge - m_Goats[0].Home.z) * m_Forward - m_Goats[0].Nose); // its horns reach the edge

            for (int i = 0; i < 3; i++)
            {
                MakeSolid(m_Doors[i].T, box: true);
                MakeSolid(m_Buttons[i].T, box: false);

                int index = i;
                if (InteractMarker.TryGetRendererBounds(m_Doors[i].T, out Bounds bounds))
                    InteractMarker.Add(m_Doors[i].T, bounds, () => this != null && MarkersShow() && CanOpen(index), () => this != null && CanOpen(index) && InDoorReach(index, out _));
                if (InteractMarker.TryGetRendererBounds(m_Buttons[i].T, out bounds))
                    InteractMarker.Add(m_Buttons[i].T, bounds, () => this != null && MarkersShow() && CanPress(), () => this != null && CanPress() && InButtonReach(index, out _));
            }

            m_GoatSound = Resources.Load<AudioClip>(GoatSoundPath); // optional
            m_Ready = true;
            Debug.Log($"[MontyHall] '{name}' is set up: goats run {m_ChargeDistance:0.0} m.", this);
            return true;
        }

        private Goat MakeGoat(Transform placed, GameObject tacklePrefab)
        {
            var goat = new Goat { Idle = placed, Home = placed.localPosition, IdleRenderers = placed.GetComponentsInChildren<Renderer>(true) };

            if (tacklePrefab != null)
            {
                Transform tackle = Instantiate(tacklePrefab, transform, false).transform;
                tackle.name = placed.name + " (tackling)";
                tackle.localPosition = placed.localPosition;
                tackle.localRotation = placed.localRotation;
                tackle.localScale = placed.localScale;
                goat.Tackle = tackle;
                goat.TackleRenderers = tackle.GetComponentsInChildren<Renderer>(true);

                // The placed goat's own materials (the pose has the same parts in the same order).
                for (int i = 0; i < goat.TackleRenderers.Length && i < goat.IdleRenderers.Length; i++)
                {
                    Material[] materials = goat.IdleRenderers[i].sharedMaterials;
                    if (materials.Length == goat.TackleRenderers[i].sharedMaterials.Length) goat.TackleRenderers[i].sharedMaterials = materials;
                }
            }
            else
            {
                goat.Tackle = placed;
                goat.TackleRenderers = goat.IdleRenderers;
            }

            goat.Nose = goat.Tail = 2.5f;
            if (TryGetBox(goat.Tackle, out Bounds box))
            {
                float ahead = (box.max.z - goat.Home.z) * m_Forward, behind = (box.min.z - goat.Home.z) * m_Forward;
                goat.Nose = Mathf.Max(ahead, behind);
                goat.Tail = -Mathf.Min(ahead, behind);
            }
            return goat;
        }

        /// <summary>Solid, and able to move (a kinematic Rigidbody, like the other moving map pieces).</summary>
        private static void MakeSolid(Transform t, bool box)
        {
            foreach (MeshFilter filter in t.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || filter.GetComponent<Collider>() != null) continue;
                if (box)
                {
                    var collider = filter.gameObject.AddComponent<BoxCollider>();
                    collider.center = filter.sharedMesh.bounds.center;
                    collider.size = filter.sharedMesh.bounds.size;
                }
                else
                {
                    filter.gameObject.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
                }
            }
            if (!t.TryGetComponent(out Rigidbody body)) body = t.gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
        }

        /// <summary>The object's box in the challenge's own space, from its meshes.</summary>
        private bool TryGetBox(Transform t, out Bounds box)
        {
            box = default;
            bool any = false;
            foreach (MeshFilter filter in t.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds b = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    Vector3 p = transform.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    if (!any) { box = new Bounds(p, Vector3.zero); any = true; }
                    else box.Encapsulate(p);
                }
            }
            return any;
        }

        private void OnEnable()
        {
            s_All.Add(this);
            m_Bindings = InputBindingsStore.Load();
            InputBindingsStore.Saved += ReloadBindings;
        }

        private void OnDisable()
        {
            s_All.Remove(this);
            InputBindingsStore.Saved -= ReloadBindings;
        }

        private void ReloadBindings() => m_Bindings = InputBindingsStore.Load();

        // =====================================================================================
        // Each frame
        // =====================================================================================

        private void Update()
        {
            ChallengeManager manager = ChallengeManager.Instance;
            if (!m_Ready || manager == null || !manager.IsSpawned) return;

            if (manager.IsOwner) RunMaster(manager);

            m_State = manager.GetCourseState(m_Course);
            if (Win(m_State) == 0) return; // the master hasn't rolled yet

            bool first = m_Epoch < 0;
            if (Epoch(m_State) != m_Epoch)
            {
                m_Epoch = Epoch(m_State);
                PutEverythingBack();
            }

            CheckInteract(manager);

            if (Time.time > m_PredictUntil) m_PredictedOpen = 0;
            int open = OpenMask(m_State) | m_PredictedOpen;
            for (int i = 0; i < 3; i++) UpdateDoor(i, (open & (1 << i)) != 0, first);
            for (int i = 0; i < 3; i++) UpdateButton(m_Buttons[i], Picked(m_State) == i + 1);
            foreach (Goat goat in m_Goats) UpdateGoat(goat);
        }

        /// <summary>A new attempt: doors shut, buttons up, the two goats behind the two wrong doors (out of sight until they open).</summary>
        private void PutEverythingBack()
        {
            m_PredictedOpen = 0;
            foreach (Door door in m_Doors)
            {
                door.Open = false;
                door.Raised = 0f;
                door.T.localPosition = door.Closed;
            }
            foreach (Button button in m_Buttons)
            {
                button.Pressed = 0f;
                button.T.localPosition = button.Up;
            }

            int next = 0;
            foreach (Goat goat in m_Goats)
            {
                if (next == Win(m_State) - 1) next++;
                goat.Door = next++;
                goat.Home.x = m_Doors[goat.Door].Box.center.x;
                goat.Out = goat.Side = 0f;
                SetGoat(goat, GoatState.Hidden);
                PlaceGoat(goat, 0f);
            }
        }

        private void UpdateDoor(int index, bool open, bool snap)
        {
            Door door = m_Doors[index];
            if (open != door.Open)
            {
                door.Open = open;
                bool revealed = Revealed(m_State) == index + 1;
                door.Seconds = revealed ? RevealDoorSeconds : DoorSeconds;
                if (snap) door.Raised = open ? 1f : 0f; // joined with it already open

                foreach (Goat goat in m_Goats)
                {
                    if (goat.Door != index) continue;
                    if (!open)
                    {
                        goat.Out = goat.Side = 0f;
                        SetGoat(goat, GoatState.Hidden);
                    }
                    else if (revealed || snap)
                    {
                        SetGoat(goat, GoatState.Guarding);
                        if (!snap) PlayGoatSound(goat);
                    }
                    else
                    {
                        SetGoat(goat, GoatState.AboutToCharge, ChargeDelay);
                    }
                }
            }

            float target = open ? 1f : 0f;
            if (door.Raised != target) door.Raised = Mathf.MoveTowards(door.Raised, target, Time.deltaTime / door.Seconds);
            Vector3 position = door.Closed + Vector3.up * (door.Height * door.Raised);
            if (door.T.localPosition != position) door.T.localPosition = position;
        }

        private static void UpdateButton(Button button, bool pressed)
        {
            float target = pressed ? 1f : 0f;
            if (button.Pressed == target) return;
            button.Pressed = Mathf.MoveTowards(button.Pressed, target, Time.deltaTime / ButtonSeconds);
            button.T.localPosition = button.Up + Vector3.down * (ButtonTravel * button.Pressed);
        }

        // =====================================================================================
        // The goats (each machine runs its own, off the doors and the players)
        // =====================================================================================

        private void UpdateGoat(Goat goat)
        {
            float now = Time.time;
            switch (goat.State)
            {
                case GoatState.Hidden:
                    return;

                case GoatState.Guarding:
                    // Its open doorway: anyone in it, or right in front, gets charged.
                    if (m_Doors[goat.Door].Raised >= 0.9f && AnyoneAtDoorway(goat)) SetGoat(goat, GoatState.AboutToCharge, GuardDelay);
                    PlaceGoat(goat, Mathf.Sin(now * 2.2f + goat.Door) * 1.5f); // breathing, more or less
                    return;

                case GoatState.AboutToCharge:
                    PlaceGoat(goat, 0f);
                    if (now < goat.Since) return;
                    goat.HitLocalPlayer = false;
                    goat.Out = goat.Side = 0f;
                    SetGoat(goat, GoatState.Charging);
                    PlayGoatSound(goat);
                    return;

                case GoatState.Charging:
                {
                    float before = goat.Out;
                    goat.Out = Mathf.Min(m_ChargeDistance, goat.Out + ChargeSpeed * Time.deltaTime);
                    Veer(goat);
                    PlaceGoat(goat, 0f);
                    CheckHit(goat, before);
                    if (goat.Out >= m_ChargeDistance) SetGoat(goat, GoatState.Resting);
                    return;
                }

                case GoatState.Resting:
                    PlaceGoat(goat, 0f);
                    goat.ReturnSide = goat.Side;
                    if (now - goat.Since >= RestSeconds) SetGoat(goat, GoatState.Returning);
                    return;

                case GoatState.Returning:
                {
                    float k = Mathf.Clamp01((now - goat.Since) / ReturnSeconds);
                    goat.Out = m_ChargeDistance * (1f - Mathf.SmoothStep(0f, 1f, k));
                    goat.Side = goat.ReturnSide * (1f - Mathf.Clamp01(k * 2f)); // lined up again before it reaches the doorway
                    PlaceGoat(goat, Mathf.Sin(k * Mathf.PI * 8f) * 7f); // backing up in little hops
                    if (k >= 1f) SetGoat(goat, GoatState.Guarding);
                    return;
                }
            }
        }

        private void SetGoat(Goat goat, GoatState state, float delay = 0f)
        {
            goat.State = state;
            goat.Since = Time.time + delay;
            bool charging = state == GoatState.Charging;
            bool same = goat.Tackle == goat.Idle;
            Show(goat.IdleRenderers, state != GoatState.Hidden && (!charging || same));
            if (!same) Show(goat.TackleRenderers, charging);
        }

        private static void Show(Renderer[] renderers, bool show)
        {
            foreach (Renderer r in renderers)
            {
                if (r != null && r.enabled != show) r.enabled = show;
            }
        }

        /// <summary>Puts both poses of the goat <c>Out</c> metres down its lane, the standing one tipped by <paramref name="pitch"/> degrees.</summary>
        private void PlaceGoat(Goat goat, float pitch)
        {
            Vector3 position = goat.Home + new Vector3(goat.Side, 0f, goat.Out * m_Forward);
            if (goat.Tackle != goat.Idle) goat.Tackle.localPosition = position;
            goat.Idle.localPosition = position;
            // The poses share one rotation (as placed); the tip is about the challenge's side-to-side axis.
            Quaternion placed = goat.Tackle != goat.Idle ? goat.Tackle.localRotation : goat.Idle.localRotation;
            if (goat.Tackle != goat.Idle) goat.Idle.localRotation = Quaternion.AngleAxis(pitch, Vector3.right) * placed;
        }

        private void PlayGoatSound(Goat goat)
        {
            if (m_GoatSound != null) AudioVolumeService.PlayOneShot(m_GoatSound, AudioCategory.SoundEffects, goat.Idle.position);
        }

        /// <summary>Metres from the goat's place towards the start.</summary>
        private float Along(Goat goat, Vector3 local) => (local.z - goat.Home.z) * m_Forward;

        private bool InLane(Goat goat, Vector3 local) =>
            Mathf.Abs(local.x - goat.Home.x - goat.Side) <= HitHalfWidth && local.y >= m_Floor - 1f && local.y <= m_Floor + HitHeight;

        /// <summary>Turns a charging goat towards the nearest player ahead of it.</summary>
        private void Veer(Goat goat)
        {
            float target = goat.Side, nearest = float.PositiveInfinity;
            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (!IsAlive(player)) continue;
                Vector3 local = transform.InverseTransformPoint(player.transform.position);
                float ahead = Along(goat, local) - goat.Out, side = local.x - goat.Home.x;
                if (ahead < 0f || ahead >= nearest || Mathf.Abs(side) > MaxVeer + HitHalfWidth || local.y < m_Floor - 1f || local.y > m_Floor + HitHeight) continue;
                nearest = ahead;
                target = side;
            }
            bool inDoorway = goat.Out + goat.Nose * 0.5f < (DoorFront(goat.Door) - goat.Home.z) * m_Forward;
            float limit = inDoorway ? MaxVeerInDoorway : MaxVeer;
            goat.Side = Mathf.MoveTowards(goat.Side, Mathf.Clamp(target, -limit, limit), VeerSpeed * Time.deltaTime);
        }

        private bool AnyoneAtDoorway(Goat goat)
        {
            float reach = (DoorFront(goat.Door) - goat.Home.z) * m_Forward + GuardReach;
            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (!IsAlive(player)) continue;
                Vector3 local = transform.InverseTransformPoint(player.transform.position);
                float along = Along(goat, local);
                if (InLane(goat, local) && along >= -1f && along <= reach) return true;
            }
            return false;
        }

        /// <summary>This machine's player, against everything the goat covered this frame.</summary>
        private void CheckHit(Goat goat, float outBefore)
        {
            if (goat.HitLocalPlayer) return;
            CorePlayerManager player = NetworkPlayers.Local;
            if (!IsAlive(player) || player.CoreMovement == null || !ChallengeManager.IsRoundOpenFor(player.OwnerClientId)) return;

            Vector3 local = transform.InverseTransformPoint(player.transform.position);
            float along = Along(goat, local);
            const float body = 0.3f;
            if (!InLane(goat, local) || along < outBefore - goat.Tail - body || along > goat.Out + goat.Nose + body) return;

            goat.HitLocalPlayer = true;
            Knock(player.CoreMovement, local);
        }

        /// <summary>
        /// Up, and back out past the start. The push fades like any external force (CoreMovement.forceDecayRate), so it's worked
        /// out from how far there is to go, allowing for the speed cap: from speed v, fading at rate r, a player covers v / r.
        /// </summary>
        private void Knock(CoreMovement movement, Vector3 local)
        {
            float distance = Mathf.Max(0f, (m_StartEdge - local.z) * m_Forward) + KnockPastEdge;
            float rate = Mathf.Max(0.1f, movement.forceDecayRate);
            float cap = movement.MaxSpeed;
            float uncapped = cap / rate;
            float speed = distance <= uncapped ? distance * rate : cap * Mathf.Exp(rate * (distance - uncapped) / cap);

            movement.ResetMovementForces(); // lets go of everything; no running or gliding on against it
            movement.SetVerticalVelocity(KnockUpSpeed);
            Vector3 back = transform.TransformDirection(new Vector3(0f, 0f, m_Forward));
            back.y = 0f;
            movement.ApplyExternalForce(back.normalized * speed, ForceMode.Impulse);
            Debug.Log($"[MontyHall] The goat got you: thrown {distance:0.0} m back.", this);
        }

        // =====================================================================================
        // Interact
        // =====================================================================================

        private float DoorFront(int index)
        {
            Bounds box = m_Doors[index].Box;
            return m_Forward > 0f ? box.max.z : box.min.z;
        }

        private bool CanOpen(int index) => Win(m_State) != 0 && ((OpenMask(m_State) | m_PredictedOpen) & (1 << index)) == 0;

        /// <summary>Once per attempt, while every door is shut. (Never "is there a goat door left to open" - that would give the answer away.)</summary>
        private bool CanPress() => Win(m_State) != 0 && Picked(m_State) == 0 && (OpenMask(m_State) | m_PredictedOpen) == 0;

        private bool MarkersShow()
        {
            CorePlayerManager local = NetworkPlayers.Local;
            return local != null && m_Course != null && m_Course.Contains(local.transform.position, MarkerMargin);
        }

        private bool TryGetLocalFeet(out Vector3 feet)
        {
            feet = default;
            CorePlayerManager local = NetworkPlayers.Local;
            if (!IsAlive(local) || !ChallengeManager.IsRoundOpenFor(local.OwnerClientId)) return false;
            feet = transform.InverseTransformPoint(local.transform.position);
            return feet.y >= m_Floor - 0.5f && feet.y <= m_Floor + MaxFeetAboveFloor;
        }

        /// <summary>Squarely in front of the door - so in the way of whatever comes out of it.</summary>
        private bool InDoorReach(int index, out float distance)
        {
            distance = float.PositiveInfinity;
            if (!TryGetLocalFeet(out Vector3 feet)) return false;
            Bounds box = m_Doors[index].Box;
            if (Mathf.Abs(feet.x - box.center.x) > box.extents.x - 0.4f) return false;
            distance = (feet.z - DoorFront(index)) * m_Forward;
            return distance >= -0.2f && distance <= DoorReach;
        }

        private bool InButtonReach(int index, out float distance)
        {
            distance = float.PositiveInfinity;
            if (!TryGetLocalFeet(out Vector3 feet)) return false;
            Vector3 centre = m_Buttons[index].Box.center;
            distance = new Vector2(feet.x - centre.x, feet.z - centre.z).magnitude;
            return distance <= ButtonReach;
        }

        private void CheckInteract(ChallengeManager manager)
        {
            if (InGameMenu.IsOpen || CoreInputHandler.GameplayInputBlocked || m_Bindings == null) return;
            if (!BoundControls.WasPressed(m_Bindings.Keyboard.Interact, m_Bindings.Gamepad.Interact)) return;

            // The one with the key prompt (InteractMarker.IsChosen, 2026-12-26).
            int what = 0;
            for (int i = 0; i < 3; i++)
            {
                if (CanOpen(i) && InDoorReach(i, out _) && InteractMarker.IsChosen(m_Doors[i].T)) what = i + 1;
                if (CanPress() && InButtonReach(i, out _) && InteractMarker.IsChosen(m_Buttons[i].T)) what = PressButton + i + 1;
            }
            if (what == 0) return;

            if (what <= 3)
            {
                m_PredictedOpen |= 1 << (what - 1); // our own door opens (and its goat comes out) without waiting for the master
                m_PredictUntil = Time.time + PredictSeconds;
            }
            manager.SendCourseAction(m_Course, what | (Epoch(m_State) << 3));
        }

        private static bool IsAlive(CorePlayerManager player) =>
            player != null && player.IsSpawned && (player.PlayerState == null || player.PlayerState.LifeState != PlayerLifeState.Eliminated);

        // =====================================================================================
        // The master client: keeps the state
        // =====================================================================================

        private void RunMaster(ChallengeManager manager)
        {
            int state = manager.GetCourseState(m_Course);
            if (Win(state) == 0)
            {
                Roll(manager);
                return;
            }

            // Touched, and nobody's left inside: start over.
            if ((OpenMask(state) == 0 && Picked(state) == 0) || AnyoneInside())
            {
                m_EmptyFor = 0f;
                return;
            }
            m_EmptyFor += Time.deltaTime;
            if (m_EmptyFor >= EmptySeconds) Roll(manager);
        }

        private bool AnyoneInside()
        {
            foreach (CorePlayerManager player in NetworkPlayers.All)
            {
                if (IsAlive(player) && m_Course.Contains(player.transform.position, 0.2f)) return true;
            }
            return false;
        }

        private void Roll(ChallengeManager manager)
        {
            m_EmptyFor = 0f;
            int epoch = (Epoch(manager.GetCourseState(m_Course)) + 1) & 0x3FFFFF;
            manager.SetCourseState(m_Course, UnityEngine.Random.Range(1, 4) | (epoch << 9));
        }

        /// <summary>Master client: a player asked to open a door or press a button (ChallengeManager.SendCourseAction).</summary>
        public void HandleAction(int action)
        {
            ChallengeManager manager = ChallengeManager.Instance;
            if (!m_Ready || manager == null || !manager.IsOwner) return;

            int state = manager.GetCourseState(m_Course);
            if (Win(state) == 0 || (action >> 3) != Epoch(state)) return; // from before the last reset

            int what = action & 7;
            if (what >= 1 && what <= 3)
            {
                manager.SetCourseState(m_Course, state | (1 << (2 + what - 1)));
            }
            else if (what > PressButton && what <= PressButton + 3)
            {
                if (Picked(state) != 0 || OpenMask(state) != 0) return;
                int pick = what - PressButton;
                int reveal = GoatDoorToReveal(pick, Win(state), UnityEngine.Random.Range(0, 2));
                manager.SetCourseState(m_Course, state | (1 << (2 + reveal - 1)) | (pick << 5) | (reveal << 7));
            }
        }

        /// <summary>Monty's move: a door that is neither the one picked nor the good one (either of two, by <paramref name="coin"/>, if the pick was right).</summary>
        internal static int GoatDoorToReveal(int pick, int win, int coin)
        {
            int found = 0;
            for (int door = 1; door <= 3; door++)
            {
                if (door == pick || door == win) continue;
                found = door;
                if (coin-- <= 0) break;
            }
            return found;
        }

        /// <summary>Practice Challenges' Retry: every one of these starts over (the practice player is the master).</summary>
        public static void ResetAll()
        {
            ChallengeManager manager = ChallengeManager.Instance;
            if (manager == null || !manager.IsSpawned || !manager.IsOwner) return;
            foreach (MontyHall monty in s_All)
            {
                if (monty.m_Ready) monty.Roll(manager);
            }
        }
    }
}
