using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// A cannon that fires (2026-11-18, set up by <see cref="MapProps"/> on anything named <c>cannon</c> / <c>cannon (N)</c>;
    /// not <c>cannonball_pile</c>).
    ///
    ///   - Every <see cref="MinInterval"/>-<see cref="MaxInterval"/> s (random each time) it fires a cannonball - only while
    ///     the round is being played (not in the flyover or after it ends). The session's master client keeps the time.
    ///   - From <see cref="ReadyAfter"/> s after it last went off, a player can fire it with Interact (within
    ///     <see cref="InteractRange"/>); that also restarts its 15-20 s wait - so it can be fired to clear the way for
    ///     friends heading into a challenge it's aimed at, or at them.
    ///   - The ball flies straight out of the barrel at <see cref="BallSpeed"/> m/s, level (the barrels tilt up a little;
    ///     the height never changes), until it reaches the first solid thing in its way (worked out when it's fired) or
    ///     <see cref="MaxRange"/>. It's an all-black dodecahedron, made in code (<see cref="Cannonball"/>).
    ///   - It kills a player it touches, like a challenge roller (LocalRespawnTracker.KillNow; each machine checks its own).
    ///   - cannon.mp3 (GameSounds.Cannon) plays at the cannon in 3D: full volume within <see cref="SoundFullRange"/> m,
    ///     fading to nothing at <see cref="SoundMaxRange"/> m - so only players near it hear it, like the dinosaurs.
    ///
    /// Which end is the muzzle, and where it is, comes from the barrel (the "iron" part of the model): its two ends along
    /// the long axis, the higher one being the muzzle (they tilt up).
    ///
    /// Networked: a shot is "cannon K fired at time T" on the shared clock (MapPropSync.CannonRpc), so every machine flies
    /// the same ball at the same place; two shots within the cooldown (two players pressing at once) count once.
    /// </summary>
    public class PirateCannon : MonoBehaviour
    {
        public const string NamePrefix = "cannon";

        public const float MinInterval = 15f;
        public const float MaxInterval = 20f;

        /// <summary>Seconds after a shot before a player can fire it.</summary>
        public const float ReadyAfter = 3f;

        /// <summary>How close (meters, from the middle of the player's body to the cannon) Interact works.</summary>
        public const float InteractRange = 2.5f;

        /// <summary>Cannonball speed, m/s (a running player does 9).</summary>
        public const float BallSpeed = 15f;

        public const float MaxRange = 250f;
        public const float SoundFullRange = 8f;
        public const float SoundMaxRange = 60f;

        private static readonly List<PirateCannon> s_All = new List<PirateCannon>();
        private static readonly Dictionary<int, PirateCannon> s_ByKey = new Dictionary<int, PirateCannon>();
        private static Material s_BallMaterial;

        public static IReadOnlyList<PirateCannon> All => s_All;

        public static bool IsCannonName(string name) =>
            name == NamePrefix || name.StartsWith(NamePrefix + " (", System.StringComparison.Ordinal);

        private int m_Key;
        private Vector3 m_MuzzleLocal;    // in this object's space
        private Vector3 m_DirectionLocal; // the way the barrel points, in this object's space
        private float m_BallRadius = 0.35f;
        private double m_LastFire = double.NegativeInfinity;
        private double m_NextAuto;
        private Renderer[] m_Renderers;

        public Bounds Bounds
        {
            get
            {
                Bounds b = new Bounds(transform.position, Vector3.zero);
                bool first = true;
                foreach (Renderer r in m_Renderers)
                {
                    if (r == null) continue;
                    if (first) { b = r.bounds; first = false; }
                    else b.Encapsulate(r.bounds);
                }
                return b;
            }
        }

        /// <summary>Can be fired by a player now (the round is on and it went off at least <see cref="ReadyAfter"/> s ago).</summary>
        public bool IsReady => MapProps.RoundIsPlaying && SharedClock.Now - m_LastFire >= ReadyAfter;

        internal void Setup(int key)
        {
            m_Key = key;
            m_Renderers = GetComponentsInChildren<Renderer>(true);
            MeasureBarrel();
            m_NextAuto = SharedClock.Now + Random.Range(MinInterval, MaxInterval);

            s_All.RemoveAll(c => c == null);
            s_All.Add(this);
            if (s_ByKey.TryGetValue(key, out PirateCannon other) && other != null && other != this)
            {
                Debug.LogWarning($"[MapProps] Two cannons share the key of '{name}' - one may fire for the other on other machines.", this);
            }
            s_ByKey[key] = this;
        }

        private void OnDestroy()
        {
            s_All.Remove(this);
            if (s_ByKey.TryGetValue(m_Key, out PirateCannon registered) && registered == this) s_ByKey.Remove(m_Key);
        }

        private void Update()
        {
            double now = SharedClock.Now;
            if (!MapProps.RoundIsPlaying)
            {
                // Not until the round is on: the first shot comes 15-20 s into it.
                if (m_NextAuto < now + MinInterval) m_NextAuto = now + Random.Range(MinInterval, MaxInterval);
                return;
            }
            if (MapProps.IsMaster && now >= m_NextAuto) Shoot(now);
        }

        /// <summary>This machine's player fired a cannon (for the "shoot a cannon" predictions - LocalActionTracker).</summary>
        public static event System.Action LocalPlayerFired;

        /// <summary>This machine's player was hit by a cannonball ("get shot by a cannon") - once per ball.</summary>
        public static event System.Action LocalPlayerHit;

        internal static void RaiseLocalPlayerHit() => LocalPlayerHit?.Invoke();

        /// <summary>This machine's player pressed Interact at it.</summary>
        public void FireByPlayer()
        {
            if (IsReady && Shoot(SharedClock.Now)) LocalPlayerFired?.Invoke();
        }

        private bool Shoot(double now)
        {
            if (Fire(now))
            {
                MapPropSync.SendCannon(m_Key, (float)now);
                return true;
            }
            m_NextAuto = now + Random.Range(MinInterval, MaxInterval);
            return false;
        }

        internal static void Receive(int key, float time)
        {
            if (s_ByKey.TryGetValue(key, out PirateCannon cannon) && cannon != null) cannon.Fire(time);
        }

        /// <summary>Fires the shot made at <paramref name="time"/> (shared clock). False if it went off too recently.</summary>
        private bool Fire(double time)
        {
            if (time - m_LastFire < ReadyAfter - 0.25) return false; // two presses at once: the first one counts
            m_LastFire = time;
            m_NextAuto = time + Random.Range(MinInterval, MaxInterval);

            Vector3 muzzle = transform.TransformPoint(m_MuzzleLocal);
            Vector3 direction = transform.TransformDirection(m_DirectionLocal);
            direction.y = 0f; // level, whatever the barrel's tilt
            if (direction.sqrMagnitude < 1e-6f) return true;
            direction.Normalize();

            float range = FlightRange(muzzle, direction);
            Cannonball.Spawn(this, muzzle, direction, time, range, m_BallRadius, BallMaterial());
            AudioVolumeService.PlayOneShotAt(GameSounds.Cannon, AudioCategory.SoundEffects, muzzle, SoundFullRange, SoundMaxRange);
            return true;
        }

        /// <summary>How far the ball goes before the first solid thing (not this cannon, a player or a trigger).</summary>
        private float FlightRange(Vector3 muzzle, Vector3 direction)
        {
            float best = MaxRange;
            foreach (RaycastHit hit in Physics.SphereCastAll(muzzle, m_BallRadius * 0.8f, direction, MaxRange, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance <= 0f || hit.distance >= best) continue; // 0: overlapping at the start (the barrel's own mouth)
                if (hit.collider.transform.IsChildOf(transform)) continue;
                if (hit.collider.GetComponentInParent<CorePlayerManager>() != null) continue;
                best = hit.distance;
            }
            return best;
        }

        /// <summary>
        /// The muzzle (centre of the barrel's mouth), the way it points, and the bore (for the ball's size), from the
        /// barrel's mesh: the iron part, its long axis, the higher end. Falls back to the model's -Z end.
        /// </summary>
        private void MeasureBarrel()
        {
            m_DirectionLocal = Vector3.back;
            m_MuzzleLocal = Vector3.zero;

            MeshFilter filter = GetComponentInChildren<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null) return;
            Transform meshTransform = filter.transform;

            // The barrel's vertices: the "iron" submesh if there is one, else the whole mesh.
            var vertices = new List<Vector3>();
            int submesh = -1;
            var renderer = filter.GetComponent<MeshRenderer>();
            if (renderer != null)
            {
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length && i < mesh.subMeshCount; i++)
                {
                    if (materials[i] != null && materials[i].name.ToLowerInvariant().Contains("iron")) { submesh = i; break; }
                }
            }
            if (mesh.isReadable)
            {
                Vector3[] all = mesh.vertices;
                if (submesh >= 0)
                {
                    foreach (int index in mesh.GetIndices(submesh)) vertices.Add(all[index]);
                }
                else vertices.AddRange(all);
            }

            Bounds bounds = mesh.bounds;
            if (vertices.Count > 0)
            {
                bounds = new Bounds(vertices[0], Vector3.zero);
                foreach (Vector3 v in vertices) bounds.Encapsulate(v);
            }

            // Long axis (X or Z), and its two ends.
            int axis = bounds.size.x > bounds.size.z ? 0 : 2;
            float min = bounds.min[axis], max = bounds.max[axis], length = max - min;
            Vector3 lowEnd = Vector3.zero, highEnd = Vector3.zero;
            int lowCount = 0, highCount = 0;
            float lowWidth = 0f, highWidth = 0f;
            int across = axis == 0 ? 2 : 0;
            float lowMinA = float.MaxValue, lowMaxA = float.MinValue, highMinA = float.MaxValue, highMaxA = float.MinValue;
            foreach (Vector3 v in vertices)
            {
                if (v[axis] <= min + length * 0.06f) { lowEnd += v; lowCount++; lowMinA = Mathf.Min(lowMinA, v[across]); lowMaxA = Mathf.Max(lowMaxA, v[across]); }
                else if (v[axis] >= max - length * 0.06f) { highEnd += v; highCount++; highMinA = Mathf.Min(highMinA, v[across]); highMaxA = Mathf.Max(highMaxA, v[across]); }
            }

            Vector3 muzzleMesh, directionMesh;
            float bore;
            if (lowCount > 0 && highCount > 0)
            {
                lowEnd /= lowCount;
                highEnd /= highCount;
                lowWidth = lowMaxA - lowMinA;
                highWidth = highMaxA - highMinA;
                bool lowIsMuzzle = lowEnd.y >= highEnd.y; // the barrels tilt up towards the muzzle
                muzzleMesh = lowIsMuzzle ? lowEnd : highEnd;
                Vector3 axisDir = Vector3.zero;
                axisDir[axis] = lowIsMuzzle ? -1f : 1f;
                directionMesh = axisDir;
                bore = (lowIsMuzzle ? lowWidth : highWidth) * 0.5f;
            }
            else
            {
                muzzleMesh = new Vector3(bounds.center.x, bounds.center.y, bounds.min.z);
                directionMesh = Vector3.back;
                bore = Mathf.Min(bounds.size.x, bounds.size.y) * 0.25f;
            }

            // Into this object's space, and the ball's world size.
            m_MuzzleLocal = transform.InverseTransformPoint(meshTransform.TransformPoint(muzzleMesh));
            m_DirectionLocal = transform.InverseTransformDirection(meshTransform.TransformDirection(directionMesh)).normalized;
            Vector3 scale = meshTransform.lossyScale;
            m_BallRadius = Mathf.Clamp(bore * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z)) * 0.85f, 0.15f, 1.5f);
        }

        /// <summary>Black, made from the cannon's own material so it uses a shader that's in the build.</summary>
        private Material BallMaterial()
        {
            if (s_BallMaterial != null) return s_BallMaterial;
            Material source = null;
            foreach (Renderer r in m_Renderers)
            {
                if (r != null && r.sharedMaterial != null) { source = r.sharedMaterial; break; }
            }
            s_BallMaterial = source != null ? new Material(source) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
            s_BallMaterial.name = "Cannonball";
            s_BallMaterial.mainTexture = null;
            s_BallMaterial.color = new Color(0.04f, 0.04f, 0.045f);
            if (s_BallMaterial.HasProperty("_Smoothness")) s_BallMaterial.SetFloat("_Smoothness", 0.35f);
            return s_BallMaterial;
        }
    }

    /// <summary>
    /// One cannonball in flight: where it is comes from when it was fired (shared clock), so it's in the same place on
    /// every machine. Kills this machine's player if it touches them; gone at the end of its flight, or with its cannon.
    /// </summary>
    public class Cannonball : MonoBehaviour
    {
        private const float PlayerRadius = 0.28f; // same body as the rollers use
        private const float PlayerHeight = 1.8f;

        private static Mesh s_Mesh;

        private PirateCannon m_Cannon;
        private Vector3 m_Origin;
        private Vector3 m_Direction;
        private double m_FiredAt;
        private float m_Range;
        private float m_Radius;
        private Vector3 m_SpinAxis;

        internal static void Spawn(PirateCannon cannon, Vector3 origin, Vector3 direction, double firedAt, float range, float radius, Material material)
        {
            var go = new GameObject("Cannonball");
            go.AddComponent<MeshFilter>().sharedMesh = DodecahedronMesh();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            go.transform.localScale = Vector3.one * radius;

            var ball = go.AddComponent<Cannonball>();
            ball.m_Cannon = cannon;
            ball.m_Origin = origin;
            ball.m_Direction = direction;
            ball.m_FiredAt = firedAt;
            ball.m_Range = range;
            ball.m_Radius = radius;
            ball.m_SpinAxis = Vector3.Cross(Vector3.up, direction).normalized;
            ball.Place();
        }

        private void Update()
        {
            if (m_Cannon == null) { Destroy(gameObject); return; } // the map went
            if (!Place()) { Destroy(gameObject); return; }
            CheckLocalPlayer();
        }

        /// <summary>Puts it where it is now; false once its flight is over.</summary>
        private bool Place()
        {
            float travelled = (float)(SharedClock.Now - m_FiredAt) * PirateCannon.BallSpeed;
            if (travelled > m_Range) return false;
            transform.position = m_Origin + m_Direction * Mathf.Max(0f, travelled);
            transform.rotation = Quaternion.AngleAxis(travelled / Mathf.Max(0.05f, m_Radius) * Mathf.Rad2Deg, m_SpinAxis);
            return true;
        }

        private bool m_HitLocalPlayer;

        private void CheckLocalPlayer()
        {
            CorePlayerManager player = NetworkPlayers.Local;
            LocalRespawnTracker tracker = LocalRespawnTracker.Local;
            if (player == null || tracker == null) return;
            if (player.PlayerState != null && player.PlayerState.LifeState == PlayerLifeState.Eliminated) return;

            Vector3 feet = player.transform.position;
            Vector3 bottom = feet + Vector3.up * PlayerRadius;
            Vector3 top = feet + Vector3.up * (PlayerHeight - PlayerRadius);
            Vector3 centre = transform.position;
            Vector3 segment = top - bottom;
            float t = Mathf.Clamp01(Vector3.Dot(centre - bottom, segment) / segment.sqrMagnitude);
            Vector3 nearest = bottom + segment * t;
            if ((centre - nearest).sqrMagnitude < (m_Radius + PlayerRadius) * (m_Radius + PlayerRadius))
            {
                if (!m_HitLocalPlayer)
                {
                    m_HitLocalPlayer = true; // counted once, however many frames it overlaps
                    PirateCannon.RaiseLocalPlayerHit();
                }
                tracker.KillNow();
            }
        }

        /// <summary>A unit-radius dodecahedron, flat-shaded (each pentagon its own five vertices).</summary>
        private static Mesh DodecahedronMesh()
        {
            if (s_Mesh != null) return s_Mesh;

            float phi = (1f + Mathf.Sqrt(5f)) * 0.5f, inv = 1f / phi;
            var corners = new List<Vector3>();
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2) corners.Add(new Vector3(x, y, z));
            for (int a = -1; a <= 1; a += 2)
            for (int b = -1; b <= 1; b += 2)
            {
                corners.Add(new Vector3(0f, a * inv, b * phi));
                corners.Add(new Vector3(a * inv, b * phi, 0f));
                corners.Add(new Vector3(a * phi, 0f, b * inv));
            }
            float circumradius = Mathf.Sqrt(3f);

            // The 12 face directions are the icosahedron's vertices; each face is the 5 corners furthest that way.
            var normals = new List<Vector3>();
            for (int a = -1; a <= 1; a += 2)
            for (int b = -1; b <= 1; b += 2)
            {
                normals.Add(new Vector3(0f, a * phi, b).normalized);
                normals.Add(new Vector3(a, 0f, b * phi).normalized);
                normals.Add(new Vector3(a * phi, b, 0f).normalized);
            }

            var vertices = new List<Vector3>();
            var vertexNormals = new List<Vector3>();
            var triangles = new List<int>();
            foreach (Vector3 n in normals)
            {
                var face = new List<Vector3>(corners);
                face.Sort((p, q) => Vector3.Dot(q, n).CompareTo(Vector3.Dot(p, n)));
                face = face.GetRange(0, 5);

                // Around the face's centre; the fan below winds so that Cross(b - a, c - a) points out (Unity's front face).
                Vector3 centre = Vector3.zero;
                foreach (Vector3 p in face) centre += p;
                centre /= 5f;
                Vector3 u = (face[0] - centre).normalized;
                Vector3 v = Vector3.Cross(n, u);
                face.Sort((p, q) => Mathf.Atan2(Vector3.Dot(p - centre, v), Vector3.Dot(p - centre, u))
                    .CompareTo(Mathf.Atan2(Vector3.Dot(q - centre, v), Vector3.Dot(q - centre, u))));

                int start = vertices.Count;
                foreach (Vector3 p in face)
                {
                    vertices.Add(p / circumradius);
                    vertexNormals.Add(n);
                }
                for (int i = 1; i < 4; i++)
                {
                    triangles.Add(start);
                    triangles.Add(start + i);
                    triangles.Add(start + i + 1);
                }
            }

            s_Mesh = new Mesh { name = "Cannonball (dodecahedron)" };
            s_Mesh.SetVertices(vertices);
            s_Mesh.SetNormals(vertexNormals);
            s_Mesh.SetTriangles(triangles, 0);
            s_Mesh.RecalculateBounds();
            return s_Mesh;
        }
    }
}
