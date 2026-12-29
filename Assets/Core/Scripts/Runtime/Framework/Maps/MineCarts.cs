using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The mine carts (2026-12-28; in challenges since 2026-12-29). When <see cref="MatchLayout"/> has built the map and its
    /// challenges, any object in them named mine_cart... (mine_cart1, "mine_cart (2)") that stands at an end of the rails becomes
    /// a <see cref="MineCart"/>. The rails are read from the track tiles (<see cref="MineCartTracks"/>), the map's and each
    /// challenge's separately. There should be one cart per line of rails: carts know nothing of each other. A challenge's cart
    /// goes back to its start after use; a map's stays where it stops.
    /// </summary>
    public static class MineCarts
    {
        /// <summary>Most carts there can be, with the challenges' (MatchLayout's networked array).</summary>
        public const int Max = 64;

        /// <summary>How far from an end tile's middle a cart can be placed and still stand on it (meters).</summary>
        private const float SnapRange = 3f;

        private static readonly List<MineCart> s_All = new List<MineCart>();

        /// <summary>The carts, in the same order on every machine.</summary>
        public static IReadOnlyList<MineCart> All => s_All;

        public static MineCart Get(int index) => index >= 0 && index < s_All.Count ? s_All[index] : null;

        /// <summary>The master client: the one that says who gets in (whoever runs MatchLayout).</summary>
        public static bool IsMaster => MatchLayout.Current != null && MatchLayout.Current.IsSpawned && MatchLayout.Current.IsOwner;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            MatchLayout.Built -= OnMatchBuilt;
            MatchLayout.Built += OnMatchBuilt;
        }

        public static bool IsCartName(string name) => name.StartsWith("mine_cart", StringComparison.OrdinalIgnoreCase);

        private static void OnMatchBuilt(MatchLayout layout)
        {
            // Also after Practice Challenges' Change Challenge, which replaces the challenge (and sometimes the map).
            s_All.Clear();
            if (layout == null || layout.MapInstance == null) return;

            // The map first, then the challenges in their order: the same numbers on every machine.
            SetUp(layout.MapInstance.transform, false);
            Transform challenges = layout.transform.Find("Challenges");
            if (challenges != null)
            {
                foreach (Transform challenge in challenges) SetUp(challenge, true);
            }
            if (s_All.Count > 0 && layout.GetComponent<MineCartDriver>() == null) layout.gameObject.AddComponent<MineCartDriver>();
        }

        /// <summary>Finds the carts and rails in the map or in one challenge.</summary>
        private static void SetUp(Transform root, bool isChallenge)
        {
            var found = new List<Transform>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (IsCartName(t.name) && !found.Exists(f => t.IsChildOf(f))) found.Add(t);
            }
            if (found.Count == 0) return;

            MineCartTracks tracks = ReadTracks(root);
            if (tracks.Ends.Count == 0)
            {
                Debug.LogWarning($"[Mine Carts] '{root.name}' has {found.Count} mine cart(s) but no rails with an end (tracks_... tiles) - they'll just stand there.");
                return;
            }

            ChallengeCourse course = isChallenge ? root.GetComponent<ChallengeCourse>() : null;
            int before = s_All.Count;
            foreach (Transform t in found)
            {
                if (s_All.Count >= Max)
                {
                    Debug.LogWarning($"[Mine Carts] Only the first {Max} mine carts work.");
                    break;
                }
                if (t.TryGetComponent(out MineCart existing)) // the same map as before
                {
                    s_All.Add(existing);
                    continue;
                }
                int end = tracks.NearestEnd(root.InverseTransformPoint(t.position), SnapRange);
                if (end < 0)
                {
                    Debug.LogWarning($"[Mine Carts] '{t.name}' in '{root.name}' isn't standing at an end of the rails, so it's only scenery. Put it on a tracks_end tile.", t);
                    continue;
                }

                var cart = t.gameObject.AddComponent<MineCart>();
                if (!cart.Setup(s_All.Count, root, tracks, end, isChallenge, course))
                {
                    UnityEngine.Object.Destroy(cart);
                    continue;
                }
                s_All.Add(cart);
                MineCart c = cart;
                InteractMarker.Add(t, cart.WorldBounds, () => c != null && c.IsWaiting,
                    () => c != null && c.IsWaiting && MapProps.LocalPlayerDistance(c.WorldBounds) <= MineCart.InteractRange);
            }
            Debug.Log($"[Mine Carts] {s_All.Count - before} mine cart(s) on {tracks.Cells.Count} track tiles with {tracks.Ends.Count} ends in '{root.name}'.");
        }

        /// <summary>Practice Challenges' Retry: every cart back where it started (the practice player is the master).</summary>
        public static void ResetAll()
        {
            foreach (MineCart cart in s_All)
            {
                if (cart != null) cart.ResetHome();
            }
        }

        private static MineCartTracks ReadTracks(Transform map)
        {
            var tracks = new MineCartTracks();
            var corners = new List<Vector3>();
            var normals = new List<Vector3>();
            foreach (MeshRenderer renderer in map.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) continue;
                Mesh mesh = filter.sharedMesh;
                Material[] materials = renderer.sharedMaterials;
                Vector2[] uvs = null;
                for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
                {
                    string kind = TrackKind(materials[sub]);
                    if (kind == null || mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    if (!mesh.isReadable)
                    {
                        Debug.LogWarning($"[Mine Carts] '{renderer.name}' isn't readable (turn on Read/Write in its import settings), so its rails can't be found.", renderer);
                        break;
                    }
                    if (uvs == null)
                    {
                        uvs = mesh.uv;
                        mesh.GetVertices(corners);
                        mesh.GetNormals(normals);
                        if (uvs.Length != corners.Count) break;
                        Matrix4x4 toMap = map.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                        for (int i = 0; i < corners.Count; i++)
                        {
                            corners[i] = toMap.MultiplyPoint3x4(corners[i]);
                            if (i < normals.Count) normals[i] = toMap.MultiplyVector(normals[i]);
                        }
                    }
                    tracks.AddTriangles(kind, corners, normals, uvs, mesh.GetTriangles(sub));
                }
            }
            tracks.Link();
            return tracks;
        }

        private static string TrackKind(Material material)
        {
            if (material == null) return null;
            string kind = MineCartTracks.KindOf(material.name);
            if (kind != null) return kind;
            Texture texture = material.HasProperty("baseColorTexture") ? material.GetTexture("baseColorTexture") : material.mainTexture;
            return texture != null ? MineCartTracks.KindOf(texture.name) : null;
        }

        // =====================================================================================
        // Getting in
        // =====================================================================================

        /// <summary>This machine's player pressed Interact.</summary>
        internal static void HandleInteract()
        {
            CorePlayerManager local = NetworkPlayers.Local;
            MatchLayout layout = MatchLayout.Current;
            if (local == null || layout == null) return;
            MineCartRider rider = MineCartRider.For(local);
            if (rider == null || !rider.CanGetIn()) return;
            for (int i = 0; i < s_All.Count; i++)
            {
                if (s_All[i] == null || !s_All[i].IsWaiting || !InteractMarker.IsChosen(s_All[i].transform)) continue;
                layout.RPC_BoardMineCart(i, (int)local.OwnerClientId); // the master answers by starting the ride
                return;
            }
        }
    }

    /// <summary>
    /// Runs the map's mine carts and listens for Interact. Before MovingPlatformRunner (-200), which passes the new positions to
    /// physics, and before the players, so whoever is in a cart moves with it in the same frame.
    /// </summary>
    [DefaultExecutionOrder(-210)]
    [AddComponentMenu("")]
    public class MineCartDriver : MonoBehaviour
    {
        private int m_SeenInteracts;

        private void Start() => m_SeenInteracts = CoreInputHandler.InteractPressCount;

        private void Update()
        {
            int interacts = CoreInputHandler.InteractPressCount;
            if (interacts != m_SeenInteracts)
            {
                m_SeenInteracts = interacts;
                if (!InGameMenu.IsOpen && !CoreInputHandler.GameplayInputBlocked) MineCarts.HandleInteract();
            }

            double now = SharedClock.Now;
            foreach (MineCart cart in MineCarts.All)
            {
                if (cart != null) cart.Step(now, Time.deltaTime);
            }
        }

        private void LateUpdate()
        {
            // Everyone who's in a cart holds on to it (this machine's player and the others).
            foreach (MineCart cart in MineCarts.All)
            {
                if (cart != null && cart.Rider != 0 && NetworkPlayers.TryGet(cart.Rider, out CorePlayerManager rider)) MineCartPose.Hold(rider, cart);
            }
        }
    }
}
