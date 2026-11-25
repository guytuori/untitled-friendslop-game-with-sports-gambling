using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Interactive decorations (2026-11-18, Ninja Pirate Tower; more doors 2026-11-20, Dinosaur Zoo): any object in a map
    /// prefab named <c>shoji_door</c>, <c>lab_door</c>, <c>sewer_door</c>, <c>double_door_left</c> or <c>double_door_right</c>
    /// (optionally followed by " (N)") becomes a <see cref="ShojiDoor"/> (Interact slides it open / closed - see
    /// <see cref="DoorKind"/>; double doors are paired up once the map's doors are all found), and
    /// any named <c>cannon</c> / <c>cannon (N)</c> a <see cref="PirateCannon"/> (fires a cannonball every 15-20 s, and can be
    /// fired with Interact from 3 s after it last went off). Set up when <see cref="MatchLayout"/> builds the map, like the
    /// dinosaurs and dash panels - nothing to set up in the prefab beyond the names.
    ///
    /// Each gets an InteractMarker (the spinning arrow; cannons only while they're ready), which like every marker only
    /// shows within <see cref="InteractMarker.VisibleRange"/> of this machine's player.
    /// </summary>
    public static class MapProps
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            MatchLayout.Built -= OnMatchBuilt;
            MatchLayout.Built += OnMatchBuilt;
        }

        private static void OnMatchBuilt(MatchLayout layout)
        {
            GameObject map = layout != null ? layout.MapInstance : null;
            if (map == null) return;

            Physics.SyncTransforms(); // the doors look around with raycasts; the map was only just placed

            int doors = 0, cannons = 0;
            var newDoors = new System.Collections.Generic.List<ShojiDoor>();
            foreach (Transform t in map.GetComponentsInChildren<Transform>(true))
            {
                if (ShojiDoor.TryGetKind(t.name, out DoorKind kind, out int side) && !HasMatchingAncestor(t, map.transform) && t.GetComponent<ShojiDoor>() == null)
                {
                    var door = t.gameObject.AddComponent<ShojiDoor>();
                    door.Setup(NetKey.For(t), kind, side);
                    newDoors.Add(door);
                    ShojiDoor d = door;
                    if (InteractMarker.TryGetRendererBounds(t, out Bounds bounds)) InteractMarker.Add(t, bounds, () => d != null,
                        () => d != null && d.LocalPlayerDistance <= ShojiDoor.InteractRange);
                    doors++;
                }
                else if (PirateCannon.IsCannonName(t.name) && !HasMatchingAncestor(t, map.transform) && t.GetComponent<PirateCannon>() == null)
                {
                    var cannon = t.gameObject.AddComponent<PirateCannon>();
                    cannon.Setup(NetKey.For(t));
                    PirateCannon c = cannon;
                    if (InteractMarker.TryGetRendererBounds(t, out Bounds bounds)) InteractMarker.Add(t, bounds, () => c != null && c.IsReady,
                        () => c != null && c.IsReady && LocalPlayerDistance(c.Bounds) <= PirateCannon.InteractRange);
                    cannons++;
                }
            }

            ShojiDoor.LinkDoubleDoors(newDoors);

            if (doors + cannons == 0) return;
            if (map.GetComponent<MapPropInteract>() == null) map.AddComponent<MapPropInteract>();
            Debug.Log($"[MapProps] {doors} door(s) and {cannons} cannon(s) in '{map.name}'.");
        }

        /// <summary>Only the outermost object with the name counts (not its mesh child of the same name).</summary>
        private static bool HasMatchingAncestor(Transform t, Transform mapRoot)
        {
            for (Transform p = t.parent; p != null && p != mapRoot; p = p.parent)
            {
                if (ShojiDoor.IsDoorName(p.name) || PirateCannon.IsCannonName(p.name)) return true;
            }
            return false;
        }

        /// <summary>Distance (meters) from the middle of this machine's player's body to <paramref name="bounds"/>; infinity with no player.</summary>
        public static float LocalPlayerDistance(Bounds bounds)
        {
            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return float.PositiveInfinity;
            return Mathf.Sqrt(bounds.SqrDistance(local.transform.position + Vector3.up * 0.9f));
        }

        public static bool LocalPlayerWithin(Bounds bounds, float range) => LocalPlayerDistance(bounds) <= range;

        /// <summary>True on the session's master client (or with no session - testing a scene on its own).</summary>
        public static bool IsMaster
        {
            get
            {
                NetworkRunner runner = NetworkPlayers.Runner;
                return runner == null || !runner.IsRunning || runner.IsSharedModeMasterClient;
            }
        }

        /// <summary>The round is being played (not the flyover, results, or game over). Always true without round rules (practice).</summary>
        public static bool RoundIsPlaying
        {
            get
            {
                if (MatchIntro.IsActive) return false;
                RoundTimer round = RoundTimer.Instance;
                return round == null || !round.IsSpawned || round.IsPlaying;
            }
        }
    }

    /// <summary>A key for a map object that's the same on every machine (MatchLayout builds identical hierarchies).</summary>
    internal static class NetKey
    {
        public static int For(Transform t)
        {
            var path = new System.Text.StringBuilder();
            for (Transform p = t; p != null; p = p.parent)
            {
                // A scene root's sibling index can differ between machines; everything below it is built the same.
                path.Insert(0, p.parent == null ? "/" + p.name : "/" + p.name + "#" + p.GetSiblingIndex());
            }
            unchecked
            {
                uint hash = 2166136261; // FNV-1a: the same on every machine
                foreach (char c in path.ToString())
                {
                    hash ^= c;
                    hash *= 16777619;
                }
                return (int)hash;
            }
        }
    }

    /// <summary>
    /// The Interact button for doors and cannons: acts on the nearest one in reach of this machine's player. One per map,
    /// living (and dying) with it.
    /// </summary>
    public class MapPropInteract : MonoBehaviour
    {
        private InputBindingsData m_Bindings;

        private void Awake()
        {
            m_Bindings = InputBindingsStore.Load();
            InputBindingsStore.Saved += ReloadBindings;
        }

        private void OnDestroy()
        {
            InputBindingsStore.Saved -= ReloadBindings;
        }

        private void ReloadBindings() => m_Bindings = InputBindingsStore.Load();

        private void Update()
        {
            if (InGameMenu.IsOpen || CoreInputHandler.GameplayInputBlocked || m_Bindings == null) return;
            if (!BoundControls.WasPressed(m_Bindings.Keyboard.Interact, m_Bindings.Gamepad.Interact)) return;

            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return;
            if (local.PlayerState != null && local.PlayerState.LifeState == PlayerLifeState.Eliminated) return;

            ShojiDoor bestDoor = null;
            PirateCannon bestCannon = null;
            float best = float.PositiveInfinity;
            foreach (ShojiDoor door in ShojiDoor.All)
            {
                if (door == null) continue;
                float d = door.LocalPlayerDistance;
                if (d <= ShojiDoor.InteractRange && d < best) { best = d; bestDoor = door; bestCannon = null; }
            }
            foreach (PirateCannon cannon in PirateCannon.All)
            {
                if (cannon == null || !cannon.IsReady) continue;
                float d = MapProps.LocalPlayerDistance(cannon.Bounds);
                if (d <= PirateCannon.InteractRange && d < best) { best = d; bestCannon = cannon; bestDoor = null; }
            }

            if (bestDoor != null) bestDoor.Toggle();
            else if (bestCannon != null) bestCannon.FireByPlayer();
        }
    }

    /// <summary>
    /// The doors' and cannons' static RPCs (static RPCs need a SimulationBehaviour to live on, but no instance or
    /// NetworkObject - same trick as CollapseSync). Never added to anything. The sender has already done it locally.
    /// </summary>
    public class MapPropSync : SimulationBehaviour
    {
        internal static void SendDoor(int key, bool open)
        {
            NetworkRunner runner = NetworkPlayers.Runner;
            if (runner == null || !runner.IsRunning || !runner.LocalPlayer.IsRealPlayer) return;
            DoorRpc(runner, key, open ? 1 : 0);
        }

        [Rpc]
        public static void DoorRpc(NetworkRunner runner, int key, int open, RpcInfo info = default)
        {
            if (!info.Source.IsRealPlayer || info.Source == runner.LocalPlayer) return;
            ShojiDoor.Receive(key, open != 0);
        }

        internal static void SendCannon(int key, float time)
        {
            NetworkRunner runner = NetworkPlayers.Runner;
            if (runner == null || !runner.IsRunning || !runner.LocalPlayer.IsRealPlayer) return;
            CannonRpc(runner, key, time);
        }

        [Rpc]
        public static void CannonRpc(NetworkRunner runner, int key, float time, RpcInfo info = default)
        {
            if (!info.Source.IsRealPlayer || info.Source == runner.LocalPlayer) return;
            PirateCannon.Receive(key, time);
        }
    }
}
