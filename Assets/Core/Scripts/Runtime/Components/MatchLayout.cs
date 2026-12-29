using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Builds the match's map: loads the chosen map prefab, then fills each of its holes (challenge16 /
    /// challenge32 entities - see <see cref="ChallengeSockets"/>) with a randomly chosen challenge of the
    /// right size, so the fixed parts of a map are always the same but the challenges change every match.
    ///
    /// Networking (Photon Fusion, Shared mode): a scene singleton owned by the session's master client, like
    /// RoundTimer. Nothing it creates is networked - the map and challenges have no networked components -
    /// so instead of spawning them through Fusion, the master client decides the layout once and writes it
    /// to networked state (the map's id, and one challenge index per hole), and every client, late joiners
    /// included, builds the identical layout locally from that. Everything is parented under this object
    /// with deterministic names, so ChallengeManager's hierarchy-based zone indices match on every client.
    ///
    /// Which map: the one picked on the Map Select screen before the round (<see cref="MapSelect.ChosenMapId"/>, 2026-12-27),
    /// the one picked on Practice Map's popup, or <see cref="devMapPrefab"/> when the scene is played directly. Map ids are the prefab file names in
    /// Assets/Core/Prefabs/Maps (see <see cref="MapCatalog"/>); challenges come from
    /// Assets/Core/Prefabs/Challenges (see <see cref="ChallengeCatalog"/>).
    ///
    /// GameManager waits for <see cref="IsBuilt"/> before spawning the local player, so nobody spawns before
    /// the map (and its spawn points) exist. Added to the Core scene by Friendslop > Refresh Everything From Assets.
    /// </summary>
    /// <summary>One zoo dinosaur as the master client last sent it (see DinosaurWander's networking notes).</summary>
    public struct DinosaurNetState : INetworkStruct
    {
        public Vector3 Position;
        public float Yaw;
        /// <summary>Walking speed (m/s) while walking, else 0.</summary>
        public float Speed;
        /// <summary>A DinosaurWander.NetMode.</summary>
        public byte Mode;
        /// <summary>The current habit's random choice (graze tugs, lunge repeats).</summary>
        public byte ActParam;
        /// <summary>Goes up by one with every habit, so the others start each one once.</summary>
        public int ActSequence;
        public NetworkBool Valid;
    }

    [RequireComponent(typeof(NetworkObject))]
    public class MatchLayout : CoreNetworkBehaviour, ISceneSingleton
    {
        #region Fields & Properties

        /// <summary>Most holes a map can have (networked array capacity).</summary>
        public const int MaxSockets = 128;

        /// <summary>A hole's pick meaning "the plain Practice Map piece" (ChallengeCatalog.GetPracticePiece) instead of a challenge.</summary>
        public const int PracticePiecePick = -2;

        [Tooltip("Map prefab (file name in Assets/Core/Prefabs/Maps) used when this scene is played directly instead of through Host Game.")]
        [SerializeField] private string devMapPrefab = "DinosaurZoo";

        /// <summary>The MatchLayout in the current gameplay scene, if any.</summary>
        public static MatchLayout Current { get; private set; }

        /// <summary>Raised on every client once the map and its challenges have been built.</summary>
        public static event Action<MatchLayout> Built;

        [Networked] private NetworkBool NetLayoutReady { get; set; }
        [Networked] private NetworkString<_64> NetMapPrefab { get; set; }
        [Networked] private int NetSocketCount { get; set; }
        [Networked, Capacity(MaxSockets)] private NetworkArray<int> NetPicks => default;

        /// <summary>Most zoo dinosaurs a map can have in step for everyone (Dinosaurs); any more are left out of the sync.</summary>
        public const int MaxDinosaurs = 16;

        /// <summary>How often (seconds) the master sends the dinosaurs.</summary>
        private const float DinosaurSendInterval = 0.1f;

        [Networked, Capacity(MaxDinosaurs)] private NetworkArray<DinosaurNetState> NetDinosaurs => default;
        private float m_NextDinosaurSend;

        [Networked, Capacity(MineCarts.Max)] private NetworkArray<MineCartNetState> NetMineCarts => default;

        private GameObject m_MapInstance;
        private string m_MapInstanceId;
        private Material m_DefaultSkybox;
        private bool m_DefaultSkyboxSaved;
        private bool m_Built;

        /// <summary>True once this client has built the map and challenges (or there was nothing to build).</summary>
        public bool IsBuilt => m_Built;

        /// <summary>The map instance, once built (null if the map couldn't be found).</summary>
        public GameObject MapInstance => m_MapInstance;

        #endregion

        #region Unity & Network Lifecycle

        private void Awake()
        {
            Current = this;
        }

        private void OnDestroy()
        {
            if (Current == this) Current = null;
        }

        public override void OnNetworkSpawn()
        {
            TryBuild();
        }

        public override void FixedUpdateNetwork()
        {
            // Also covers a master client that left before choosing: the next one picks it up here.
            if (IsOwner && !NetLayoutReady)
            {
                ChooseLayout();
            }

            if (IsOwner && m_Built) SendDinosaurs();
        }

        public override void Render()
        {
            TryBuild();
        }

        #endregion

        #region Dinosaurs

        /// <summary>
        /// Someone pressed Interact next to scenery dinosaur <paramref name="dinosaur"/> (its index in
        /// <see cref="Dinosaurs.All"/>, the same on every machine): play its sound everywhere. Lives here
        /// because the dinosaurs themselves aren't networked and this is the map's networked object.
        /// </summary>
        [Rpc(RpcSources.All, RpcTargets.All)]
        public void RPC_PlayDinosaurSound(int dinosaur)
        {
            Dinosaurs.PlaySound(dinosaur);
        }

        /// <summary>True on the machine that runs the dinosaurs: this object's state authority (the master client), or not networked yet.</summary>
        public bool HasDinosaurAuthority => !IsSpawned || IsOwner;

        /// <summary>What the master last sent about dinosaur <paramref name="index"/>.</summary>
        public bool TryGetDinosaurState(int index, out DinosaurNetState state)
        {
            state = default;
            if (!IsSpawned || index < 0 || index >= MaxDinosaurs) return false;
            state = NetDinosaurs[index];
            return state.Valid;
        }

        /// <summary>Master client: where every dinosaur is and what it's doing, 10 times a second.</summary>
        private void SendDinosaurs()
        {
            IReadOnlyList<DinosaurWander> all = Dinosaurs.All;
            if (all.Count == 0 || Time.unscaledTime < m_NextDinosaurSend) return;
            m_NextDinosaurSend = Time.unscaledTime + DinosaurSendInterval;
            for (int i = 0; i < all.Count && i < MaxDinosaurs; i++)
            {
                if (all[i] != null) NetDinosaurs.Set(i, all[i].CaptureState());
            }
        }

        #endregion

        #region Mine carts

        /// <summary>What the master last said about mine cart <paramref name="index"/> (MineCarts.All).</summary>
        public bool TryGetMineCart(int index, out MineCartNetState state)
        {
            state = default;
            if (!IsSpawned || index < 0 || index >= MineCarts.Max) return false;
            state = NetMineCarts[index];
            return state.Valid;
        }

        /// <summary>Master client only.</summary>
        internal void SetMineCart(int index, MineCartNetState state)
        {
            if (IsSpawned && IsOwner && index >= 0 && index < MineCarts.Max) NetMineCarts.Set(index, state);
        }

        /// <summary><paramref name="player"/> pressed Interact by mine cart <paramref name="cart"/>.</summary>
        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        public void RPC_BoardMineCart(int cart, int player)
        {
            MineCart c = MineCarts.Get(cart);
            if (c != null) c.HandleBoard(player);
        }

        /// <summary>
        /// The rider of <paramref name="cart"/> holds <paramref name="choice"/> (MineCartTracks.Choice) for junction
        /// <paramref name="junction"/> of ride <paramref name="ride"/>: decided (1), or still on the way there (0).
        /// </summary>
        [Rpc(RpcSources.All, RpcTargets.All)]
        public void RPC_MineCartChoice(int cart, int ride, int junction, byte choice, byte decided)
        {
            MineCart c = MineCarts.Get(cart);
            if (c != null) c.HandleChoice(ride, junction, (MineCartTracks.Choice)choice, decided != 0);
        }

        /// <summary>The rider got out after deciding <paramref name="junctions"/> junctions; the cart goes on by itself.</summary>
        [Rpc(RpcSources.All, RpcTargets.All)]
        public void RPC_LeaveMineCart(int cart, int ride, int junctions)
        {
            MineCart c = MineCarts.Get(cart);
            if (c != null) c.HandleLeave(ride, junctions);
        }

        #endregion

        #region Choosing (master client)

        private void ChooseLayout()
        {
            string mapId = ResolveMapId();
            GameObject map = EnsureMapInstance(mapId);

            List<ChallengeSockets.Socket> sockets = map != null ? ChallengeSockets.FindSockets(map.transform) : new List<ChallengeSockets.Socket>();
            if (sockets.Count > MaxSockets)
            {
                Debug.LogError($"[MatchLayout] Map '{mapId}' has {sockets.Count} holes - only the first {MaxSockets} get challenges.", this);
            }

            int[] picks;
            if (PracticeMode.IsChallenge)
            {
                picks = PickPracticeChallenge(sockets, ChallengeCatalog.Load(), PracticeMode.ChallengeId);
            }
            else if (PracticeMode.IsActive && !PracticeMode.PopulatedChallenges)
            {
                // Practice Map is about the map itself: every hole gets the plain piece, no challenges
                // (unless "Populate Challenges" was ticked - then they're picked as in a match, below).
                picks = new int[sockets.Count];
                for (int i = 0; i < picks.Length; i++) picks[i] = PracticePiecePick;
            }
            else
            {
                picks = PickChallenges(sockets, ChallengeCatalog.Load(), new System.Random());
            }
            int count = Mathf.Min(picks.Length, MaxSockets);
            for (int i = 0; i < count; i++) NetPicks.Set(i, picks[i]);

            NetSocketCount = count;
            NetMapPrefab = map != null ? mapId : "";
            NetLayoutReady = true;

            Debug.Log($"[MatchLayout] Chose map '{mapId}' with {count} challenge hole(s).", this);
        }

        private string ResolveMapId()
        {
            if (PracticeMode.IsChallenge)
            {
                // Practice Challenges: the practice map for the chosen challenge's size.
                ChallengeCatalog catalog = ChallengeCatalog.Load();
                ChallengeCatalog.Entry entry = catalog != null ? catalog.Get(catalog.IndexOf(PracticeMode.ChallengeId)) : null;
                return PracticeMode.MapForSize(entry != null ? entry.size : 16);
            }

            if (FusionSessionService.HasInstance && FusionSessionService.Instance.InGame && !FusionSessionService.Instance.IsDevSession)
            {
                // Practice Map: the map picked on its popup.
                string practiceMap = FusionSessionService.Instance.IsPracticeSession ? FusionSessionService.Instance.SessionRules.MapPrefab : null;
                if (!string.IsNullOrWhiteSpace(practiceMap)) return practiceMap.Trim();

                // A match: the one picked on the Map Select screen before this round (2026-12-27).
                string chosen = MapSelect.ChosenMapId(Mathf.Max(1, MatchProgress.RoundNumber));
                if (!string.IsNullOrWhiteSpace(chosen)) return chosen.Trim();

                // There was no Map Select screen (its scene isn't in the build), or its result never got here.
                string random = PickRandomMap();
                Debug.LogWarning($"[MatchLayout] No map was picked for round {MatchProgress.RoundNumber} - playing '{random}'.", this);
                if (!string.IsNullOrEmpty(random)) return random;
            }
            return devMapPrefab;
        }

        /// <summary>One of the maps played the fewest times this game (MapSelect.PickRandom), or null if there are no maps.</summary>
        private static string PickRandomMap()
        {
            string last = MapSelect.LastPlayedMap;
            return MapSelect.PickRandom(MatchMaps(), PredictionMarket.TimesPlayed,
                id => string.Equals(id, last, StringComparison.OrdinalIgnoreCase), n => UnityEngine.Random.Range(0, n));
        }

        /// <summary>
        /// How many of the game's <paramref name="totalRounds"/> rounds <paramref name="mapId"/> can be expected to be on (the
        /// Predictions Market's map wagers): the times it's been played, plus an even share of the rounds still to come.
        /// Players pick the maps (2026-12-27), so the rest is up to them - getting everyone to vote for the map you bet on
        /// is part of the game.
        /// </summary>
        public static float ExpectedPlays(string mapId, int totalRounds)
        {
            int played = PredictionMarket.TimesPlayed(mapId);
            int left = Mathf.Max(0, totalRounds - MatchStats.Rounds.Count);
            return played + left / (float)Mathf.Max(1, MatchMaps().Count);
        }

        /// <summary>Every map a match can be played on: the MapCatalog's maps except the Practice ones.</summary>
        private static List<string> MatchMaps()
        {
            var choices = new List<string>();
            MapCatalog catalog = MapCatalog.Load();
            if (catalog == null) return choices;
            foreach (MapCatalog.Entry entry in catalog.Maps)
            {
                if (entry == null || entry.prefab == null || string.IsNullOrWhiteSpace(entry.id)) continue;
                if (entry.id.StartsWith("Practice", StringComparison.OrdinalIgnoreCase)) continue;
                if (choices.Exists(id => string.Equals(id, entry.id, StringComparison.OrdinalIgnoreCase))) continue;
                choices.Add(entry.id);
            }
            return choices;
        }

        /// <summary>
        /// Practice Challenges: the chosen challenge goes in the first hole of its size; any other holes stay empty.
        /// </summary>
        private int[] PickPracticeChallenge(List<ChallengeSockets.Socket> sockets, ChallengeCatalog catalog, string challengeId)
        {
            var picks = new int[sockets.Count];
            for (int i = 0; i < picks.Length; i++) picks[i] = -1;

            int index = catalog != null ? catalog.IndexOf(challengeId) : -1;
            ChallengeCatalog.Entry entry = catalog != null ? catalog.Get(index) : null;
            if (entry == null)
            {
                Debug.LogError($"[MatchLayout] Practice challenge '{challengeId}' isn't in the ChallengeCatalog.", this);
                return picks;
            }

            int hole = sockets.FindIndex(s => s.Size == entry.size);
            if (hole < 0)
            {
                Debug.LogError($"[MatchLayout] The practice map has no {entry.size}x{entry.size} hole for '{entry.id}'.", this);
                return picks;
            }

            picks[hole] = index;
            return picks;
        }

        /// <summary>
        /// One challenge catalog index per socket (-1 = leave the hole empty): each socket gets a random
        /// challenge of its size, without repeats until every challenge of that size has been used once.
        /// Shared with the editor's preview menu.
        /// </summary>
        public static int[] PickChallenges(IReadOnlyList<ChallengeSockets.Socket> sockets, ChallengeCatalog catalog, System.Random random)
        {
            var picks = new int[sockets.Count];
            var bags = new Dictionary<int, List<int>>();

            for (int i = 0; i < sockets.Count; i++)
            {
                int size = sockets[i].Size;
                if (catalog == null)
                {
                    picks[i] = -1;
                    continue;
                }

                if (!bags.TryGetValue(size, out List<int> bag) || bag.Count == 0)
                {
                    bag = catalog.IndicesForSize(size);
                    bags[size] = bag;
                }

                if (bag.Count == 0)
                {
                    picks[i] = -1; // no challenges of this size yet
                    continue;
                }

                int slot = random.Next(bag.Count);
                picks[i] = bag[slot];
                bag.RemoveAt(slot);
            }
            return picks;
        }

        #endregion

        #region Building (every client)

        private void TryBuild()
        {
            if (m_Built || !IsSpawned || !NetLayoutReady) return;
            Build();
        }

        /// <summary>
        /// Practice Challenges' Change Challenge (master client - the only player): swaps in the newly chosen
        /// challenge (<see cref="PracticeMode.ChallengeId"/>) without reloading the scene - and the practice map
        /// too, if the new challenge is the other size. The old challenge (and map) are destroyed immediately,
        /// so their spawn/end points and challenge zones are gone before anything looks for the new ones.
        /// Raises <see cref="Built"/> again. False if this isn't a practice challenge session.
        /// </summary>
        public bool RebuildForPractice()
        {
            if (!PracticeMode.IsChallenge || !IsSpawned || !IsOwner) return false;

            string mapId = ResolveMapId();

            Transform oldChallenges = transform.Find("Challenges");
            if (oldChallenges != null) DestroyImmediate(oldChallenges.gameObject);
            if (m_MapInstance != null && !string.Equals(m_MapInstanceId, mapId, StringComparison.OrdinalIgnoreCase))
            {
                DestroyImmediate(m_MapInstance);
                m_MapInstance = null;
                m_MapInstanceId = null;
            }

            GameObject map = EnsureMapInstance(mapId);
            if (map == null) return false;

            List<ChallengeSockets.Socket> sockets = ChallengeSockets.FindSockets(map.transform);
            int[] picks = PickPracticeChallenge(sockets, ChallengeCatalog.Load(), PracticeMode.ChallengeId);
            int count = Mathf.Min(picks.Length, MaxSockets);
            for (int i = 0; i < count; i++) NetPicks.Set(i, picks[i]);
            NetSocketCount = count;
            NetMapPrefab = mapId;
            for (int i = 0; i < MineCarts.Max; i++) NetMineCarts.Set(i, default); // other carts now

            m_Built = false;
            Build();
            return true;
        }

        private void Build()
        {
            m_Built = true;

            string mapId = NetMapPrefab.ToString();
            GameObject map = string.IsNullOrEmpty(mapId) ? null : EnsureMapInstance(mapId);
            if (map == null)
            {
                Debug.LogWarning($"[MatchLayout] No map to build (map id '{mapId}').", this);
                Built?.Invoke(this);
                return;
            }

            PlayerEndPoint.SetUpAll(map.transform);

            List<ChallengeSockets.Socket> sockets = ChallengeSockets.FindSockets(map.transform);
            int count = NetSocketCount;
            if (sockets.Count != count)
            {
                Debug.LogWarning($"[MatchLayout] Map '{mapId}' has {sockets.Count} holes here but the host chose for {count} - is everyone on the same build?", this);
            }

            ChallengeCatalog catalog = ChallengeCatalog.Load();
            var challengesRoot = new GameObject("Challenges").transform;
            challengesRoot.SetParent(transform, false);

            int placed = 0;
            for (int i = 0; i < Mathf.Min(count, sockets.Count); i++)
            {
                GameObject prefab;
                string id;
                if (NetPicks[i] == PracticePiecePick)
                {
                    prefab = catalog != null ? catalog.GetPracticePiece(sockets[i].Size) : null;
                    id = prefab != null ? prefab.name : "";
                    if (prefab == null)
                    {
                        Debug.LogWarning($"[MatchLayout] No practice piece for {sockets[i].Size}x{sockets[i].Size} holes - add Challenge{sockets[i].Size}.prefab to Assets/Core/Prefabs/Challenges and rebuild the lists.", this);
                        continue;
                    }
                }
                else
                {
                    ChallengeCatalog.Entry entry = catalog != null ? catalog.Get(NetPicks[i]) : null;
                    if (entry == null || entry.prefab == null) continue;
                    prefab = entry.prefab;
                    id = entry.id;
                }

                string instanceName = $"{i:D3}_{id}";
                GameObject placedInstance = ChallengeSockets.Place(prefab, sockets[i], challengesRoot, instanceName);
                if (placedInstance == null) continue;
                placed++;

                // The plain practice pieces come straight from a glb, without the collision a real
                // challenge's set-up gives it - make sure they can be stood on.
                if (NetPicks[i] == PracticePiecePick) AddMissingColliders(placedInstance);
                // A real challenge becomes a course: start and end flags, run per player (ChallengeCourse).
                else ChallengeCourse.SetUp(placedInstance, sockets[i].Size, catalog);
            }

            // Courses are indexed by hierarchy - make ChallengeManager re-scan now that the challenges exist.
            if (ChallengeManager.Instance != null) ChallengeManager.Instance.RefreshZones();

            Debug.Log($"[MatchLayout] Built map '{mapId}' with {placed} challenge(s) in {sockets.Count} hole(s).", this);
            Built?.Invoke(this);
        }

        private static void AddMissingColliders(GameObject root)
        {
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || filter.GetComponent<Collider>() != null) continue;
                filter.gameObject.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
            }
        }

        /// <summary>Instantiates the map prefab (once) under this object, at the position saved in the prefab.</summary>
        private GameObject EnsureMapInstance(string mapId)
        {
            if (m_MapInstance != null && string.Equals(m_MapInstanceId, mapId, StringComparison.OrdinalIgnoreCase)) return m_MapInstance;

            if (m_MapInstance != null) Destroy(m_MapInstance);
            m_MapInstance = null;
            m_MapInstanceId = null;

            MapCatalog catalog = MapCatalog.Load();
            MapCatalog.Entry entry = catalog != null ? catalog.Find(mapId) : null;
            if (entry == null || entry.prefab == null)
            {
                Debug.LogError(catalog == null
                    ? "[MatchLayout] There's no MapCatalog yet - run Friendslop > Maps > Rebuild Map And Challenge Lists."
                    : $"[MatchLayout] No map '{mapId}' in the MapCatalog (prefab file names in Assets/Core/Prefabs/Maps).", this);
                return null;
            }

            Transform source = entry.prefab.transform;
            m_MapInstance = Instantiate(entry.prefab, source.position, source.rotation, transform);
            m_MapInstance.name = "Map_" + entry.id;
            m_MapInstanceId = mapId;
            ApplySkybox(entry);
            return m_MapInstance;
        }

        /// <summary>
        /// Switches the sky to the map's own (MapCatalog entry, from its <c>map_name_skybox</c> image), or back to
        /// the scene's default sky if the map hasn't got one.
        /// </summary>
        private void ApplySkybox(MapCatalog.Entry entry)
        {
            if (!m_DefaultSkyboxSaved)
            {
                m_DefaultSkybox = RenderSettings.skybox;
                m_DefaultSkyboxSaved = true;
            }

            Material sky = entry != null && entry.skybox != null ? entry.skybox : m_DefaultSkybox;
            if (RenderSettings.skybox == sky) return;

            RenderSettings.skybox = sky;
            DynamicGI.UpdateEnvironment();
        }

        #endregion
    }
}
