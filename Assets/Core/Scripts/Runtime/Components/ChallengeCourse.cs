using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// One placed challenge, as a race course: a start flag to run through and an end flag to reach. Added at
    /// runtime by MatchLayout to every challenge it places (not the Practice Map's plain pieces) - no prefab
    /// setup needed.
    ///
    /// THE FLAGS: Challenge16StartFlag / Challenge16EndFlag (or the 32 ones), from the ChallengeCatalog, are
    /// placed over the challenge's start row (its challengestart entities) and finish row (challengefinish),
    /// standing on the row's floor and as wide as the challenge. They're drawn see-through (the catalog's flag
    /// material, 33% opaque) and have no collision. What each player sees is their own:
    ///   - not done yet: the start flag;
    ///   - in it: the end flag (the start flag is gone);
    ///   - done: neither.
    /// Leaving without finishing (out the side, back out the start, or dying) brings the start flag back.
    /// Since 2026-12-07 the start flags are challenge_16_start_flag / challenge_32_start_flag (a checkered banner on two
    /// poles), with the reward written large under the banner - "(star) +150" and, until someone on the team has done
    /// it, "(stopwatch) +10" for the time bonus (see ChallengeRewardLabel.cs and ChallengeManager).
    ///
    /// THE RULES (checked by <see cref="LocalChallengeTracker"/> on each player's own machine):
    ///   - a run only starts by passing through the start flag from outside, so walking in from the side
    ///     doesn't count;
    ///   - it's completed by passing through the end flag;
    ///   - it's abandoned by leaving the challenge's square (<see cref="Contains"/>) any other way, or dying.
    /// <see cref="ChallengeManager"/> (master client) awards the points: every player can complete every
    /// challenge once per round, and any number of players can be in the same challenge at once.
    /// </summary>
    public partial class ChallengeCourse : MonoBehaviour // the start flag's reward label: ChallengeRewardLabel.cs
    {
        /// <summary>This machine's player's progress on this challenge.</summary>
        public enum LocalState
        {
            /// <summary>Not done yet: the start flag shows.</summary>
            Open,
            /// <summary>In it now: the end flag shows.</summary>
            Running,
            /// <summary>Completed this round: no flags.</summary>
            Done,
        }

        private const float Cell = 2f;             // Total Editor cell size: entities sit at cell centres
        private const float GateSideMargin = 0.3f;  // how far past a flag's side edge a crossing still counts
        private const float GateBelowMargin = 1.5f; // feet a little under the flag's bottom edge still count

        private static readonly List<ChallengeCourse> s_All = new List<ChallengeCourse>();

        /// <summary>Every challenge course in the loaded scenes.</summary>
        public static IReadOnlyList<ChallengeCourse> All => s_All;

        /// <summary>16 or 32.</summary>
        public int Size { get; private set; }

        /// <summary>The challenge's name and points (from its start's ChallengeZone). May be null.</summary>
        public ChallengeDefinition Definition { get; private set; }

        /// <summary>Points for completing a 16x16 challenge (any of them - set by size since 2026-10-30).</summary>
        public const int PointsFor16 = 120; // 100 -> 150 (2026-11-15) -> 120 (2026-12-13, plus the bonus timer below)

        /// <summary>Points for completing a 32x32 challenge.</summary>
        public const int PointsFor32 = 300; // 250 -> 400 (2026-11-15) -> 300 (2026-12-13)

        /// <summary>
        /// On top of <see cref="Points"/> (2026-12-13): this many points for every whole second left on the round's bonus
        /// timer when the challenge is completed (as shown on the HUD) - so the bonus timer matters all round, not just at
        /// the end point. 1:25 left on a 16 = 120 + 85.
        /// </summary>
        public const int TimeBonusPointsPerSecond = 1;

        /// <summary>
        /// Points for completing it: by size - <see cref="PointsFor16"/> or <see cref="PointsFor32"/> - the same
        /// for every challenge of that size. (ChallengeDefinition.basePoints isn't used any more.)
        /// </summary>
        public int Points => Size >= 32 ? PointsFor32 : PointsFor16;

        /// <summary>Seconds put back on the round clock the first time anyone completes a 16x16 challenge (2026-12-07).</summary>
        public const int TimeBonusFor16 = 10;
        /// <summary>The same for a 32x32 challenge.</summary>
        public const int TimeBonusFor32 = 20;

        /// <summary>
        /// The time bonus (2026-12-07): the first completion of this challenge by ANY player puts this many seconds back
        /// on the team's round clock (ChallengeManager decides who was first, when the completions reach it).
        /// </summary>
        public int TimeBonusSeconds => Size >= 32 ? TimeBonusFor32 : TimeBonusFor16;

        /// <summary>
        /// Someone has already earned this challenge's first-completion reward this round (every machine is told): the time
        /// bonus in Cooperative, the first-completion points in Competitive.
        /// </summary>
        public bool TimeBonusClaimed { get; private set; }

        /// <summary>
        /// Time bonuses only exist with a round clock - not in practice, which has no time limit - and only in Cooperative
        /// games (Competitive pays <see cref="FirstBonusPoints"/> instead, 2026-12-20).
        /// </summary>
        public static bool TimeBonusesApply => !PracticeMode.IsActive && !MatchRules.IsCompetitive;

        /// <summary>Points for the first player to complete a 16x16 challenge in a Competitive game (2026-12-20).</summary>
        public const int FirstBonusFor16 = 10;
        /// <summary>The same for a 32x32 challenge.</summary>
        public const int FirstBonusFor32 = 20;

        /// <summary>
        /// Competitive (2026-12-20): the first player to complete this challenge gets these points on top (instead of the
        /// Cooperative time bonus) - shown on the start flag where the time bonus is, so everyone can see it's still there.
        /// </summary>
        public int FirstBonusPoints => Size >= 32 ? FirstBonusFor32 : FirstBonusFor16;

        /// <summary>First-completion points exist in Competitive games only (never in practice).</summary>
        public static bool FirstBonusesApply => MatchRules.IsCompetitive;

        /// <summary>Completing a challenge scores here (no points in practice, except Practice Map with Populate Challenges).</summary>
        public static bool PointsApply => !PracticeMode.IsActive || PracticeMode.PopulatedChallenges;

        /// <summary>This course's index in ChallengeManager's list (the same on every client), or -1.</summary>
        public int Index { get; internal set; } = -1;

        /// <summary>This machine's player's progress (drives which flag shows).</summary>
        public LocalState State => m_State;

        private LocalState m_State;
        private float m_MinX, m_MaxX, m_MinZ, m_MaxZ; // the challenge's square, in this object's space
        private Gate m_StartGate;
        private Gate m_EndGate;
        private Vector3 m_EntranceLocal;     // the cell just outside the square, in front of the start row (floor level)
        private Vector3 m_EntranceFacingLocal; // from there into the challenge
        private bool m_HasEntrance;
        private Vector3 m_ExitLocal;         // the cell just outside the square, past the finish row (floor level)
        private Vector3 m_ExitFacingLocal;   // from the challenge out through there
        private bool m_HasExit;

        // The start flag's box in this object's space and which way it runs - where its reward label goes.
        private Bounds m_StartFlagBounds;
        private bool m_StartFlagAlongX;
        private Vector3 m_StartFlagOutward; // from the challenge's middle out through the start flag (this object's space)
        private RewardLabel m_RewardLabel;

        private static readonly Dictionary<Texture, Material> s_FlagMaterials = new Dictionary<Texture, Material>();
        private static Material s_FlagMaterialSource;

        private void OnEnable()
        {
            if (!s_All.Contains(this)) s_All.Add(this);
        }

        private void OnDisable()
        {
            s_All.Remove(this);
        }

        #region Set-up

        /// <summary>
        /// Makes <paramref name="challengeRoot"/> (a placed challenge prefab) a course: works out its square from
        /// its start / finish rows, places the flags and switches off the old start / finish trigger volumes.
        /// Returns null (with a warning) if the challenge has no start or finish row.
        /// </summary>
        public static ChallengeCourse SetUp(GameObject challengeRoot, int size, ChallengeCatalog catalog)
        {
            if (challengeRoot == null) return null;
            Transform root = challengeRoot.transform;

            // The rows, before any flag (whose own glb carries challengestart entities too) is added.
            var starts = new List<Vector3>();
            var finishes = new List<Vector3>();
            foreach (Transform t in challengeRoot.GetComponentsInChildren<Transform>(true))
            {
                string name = t.name.ToLowerInvariant();
                if (name.StartsWith("challengestart")) starts.Add(root.InverseTransformPoint(t.position));
                else if (name.StartsWith("challengefinish")) finishes.Add(root.InverseTransformPoint(t.position));
            }
            if (starts.Count == 0 || finishes.Count == 0)
            {
                Debug.LogWarning($"[ChallengeCourse] '{challengeRoot.name}' has no {(starts.Count == 0 ? "challengestart" : "challengefinish")} entities, so it can't be run as a challenge.", challengeRoot);
                return null;
            }

            var course = challengeRoot.GetComponent<ChallengeCourse>();
            if (course == null) course = challengeRoot.AddComponent<ChallengeCourse>();
            course.Size = size;
            course.Definition = FindDefinition(challengeRoot);

            // The square: every start / finish cell (entities are at cell centres, so half a cell out).
            course.m_MinX = course.m_MinZ = float.MaxValue;
            course.m_MaxX = course.m_MaxZ = float.MinValue;
            foreach (Vector3 p in starts) course.Grow(p);
            foreach (Vector3 p in finishes) course.Grow(p);
            course.m_MinX -= Cell * 0.5f;
            course.m_MaxX += Cell * 0.5f;
            course.m_MinZ -= Cell * 0.5f;
            course.m_MaxZ += Cell * 0.5f;

            // The old trigger volumes started a challenge from any side - the flags do it now.
            foreach (ChallengeZoneTrigger trigger in challengeRoot.GetComponentsInChildren<ChallengeZoneTrigger>(true))
            {
                foreach (Collider collider in trigger.GetComponents<Collider>())
                {
                    if (collider.isTrigger) collider.enabled = false;
                }
            }

            GameObject startPrefab = null, endPrefab = null;
            if (catalog != null) catalog.GetFlags(size, out startPrefab, out endPrefab);
            Material flagMaterial = catalog != null ? catalog.FlagMaterial : null;
            if (startPrefab == null || endPrefab == null)
            {
                Debug.LogWarning($"[ChallengeCourse] No Challenge{size}StartFlag / Challenge{size}EndFlag in the ChallengeCatalog - '{challengeRoot.name}' gets an invisible start and end line instead. Rebuild the lists (Friendslop > Maps > Rebuild Map And Challenge Lists).", challengeRoot);
            }

            Vector3 centre = new Vector3((course.m_MinX + course.m_MaxX) * 0.5f, 0f, (course.m_MinZ + course.m_MaxZ) * 0.5f);
            course.SetEntrance(starts, centre);
            course.SetExit(finishes, centre);
            course.m_StartGate = course.MakeGate("Start Flag", startPrefab, starts, flagMaterial, centre, remember: true);
            course.m_EndGate = course.MakeGate("End Flag", endPrefab, finishes, flagMaterial, centre, remember: false);
            if (startPrefab != null) course.m_RewardLabel = RewardLabel.Build(course);

            course.SetLocalState(LocalState.Open);
            return course;
        }

        /// <summary>
        /// The Teleporter's spot (2026-11-03): the cell just in front of the start row, outside the square, centred
        /// across the challenge, on the start row's floor - facing in.
        /// </summary>
        private void SetEntrance(List<Vector3> starts, Vector3 centre)
        {
            Vector3 mean = Vector3.zero;
            foreach (Vector3 p in starts) mean += p;
            mean /= starts.Count;

            // The square's edge the start row lies on.
            float toMinX = Mathf.Abs(mean.x - m_MinX), toMaxX = Mathf.Abs(mean.x - m_MaxX);
            float toMinZ = Mathf.Abs(mean.z - m_MinZ), toMaxZ = Mathf.Abs(mean.z - m_MaxZ);
            float floor = mean.y - Cell * 0.5f;
            if (Mathf.Min(toMinZ, toMaxZ) <= Mathf.Min(toMinX, toMaxX))
            {
                float outward = toMaxZ <= toMinZ ? 1f : -1f;
                float edge = outward > 0f ? m_MaxZ : m_MinZ;
                m_EntranceLocal = new Vector3(centre.x, floor, edge + outward * Cell * 0.5f);
                m_EntranceFacingLocal = new Vector3(0f, 0f, -outward);
            }
            else
            {
                float outward = toMaxX <= toMinX ? 1f : -1f;
                float edge = outward > 0f ? m_MaxX : m_MinX;
                m_EntranceLocal = new Vector3(edge + outward * Cell * 0.5f, floor, centre.z);
                m_EntranceFacingLocal = new Vector3(-outward, 0f, 0f);
            }
            m_HasEntrance = true;
        }

        /// <summary>
        /// Where the Teleporter puts a player for this challenge: the floor of the cell just before its start row
        /// (outside the challenge, centred across it), and the level direction facing into it.
        /// </summary>
        public bool TryGetEntrance(out Vector3 feet, out Vector3 facing)
        {
            feet = transform.TransformPoint(m_EntranceLocal);
            facing = transform.TransformDirection(m_EntranceFacingLocal);
            facing.y = 0f;
            if (!m_HasEntrance || facing.sqrMagnitude < 1e-6f) return false;
            facing.Normalize();
            return true;
        }

        /// <summary>
        /// Past the finish (2026-12-11): the floor of the cell <paramref name="cellsOut"/> + 1 cells outside the square beyond
        /// the finish row, centred across the challenge, and the level direction away from it. Where a new record's
        /// player is put while "Save Replay Ghost?" is asked (Teleporter.MoveClearOfFinish).
        /// </summary>
        public bool TryGetExit(int cellsOut, out Vector3 feet, out Vector3 facing)
        {
            feet = transform.TransformPoint(m_ExitLocal + m_ExitFacingLocal * (Cell * Mathf.Max(0, cellsOut)));
            facing = transform.TransformDirection(m_ExitFacingLocal);
            facing.y = 0f;
            if (!m_HasExit || facing.sqrMagnitude < 1e-6f) return false;
            facing.Normalize();
            return true;
        }

        /// <summary>The mirror of <see cref="SetEntrance"/> for the finish row: the cell just past it, facing out.</summary>
        private void SetExit(List<Vector3> finishes, Vector3 centre)
        {
            Vector3 mean = Vector3.zero;
            foreach (Vector3 p in finishes) mean += p;
            mean /= finishes.Count;

            float toMinX = Mathf.Abs(mean.x - m_MinX), toMaxX = Mathf.Abs(mean.x - m_MaxX);
            float toMinZ = Mathf.Abs(mean.z - m_MinZ), toMaxZ = Mathf.Abs(mean.z - m_MaxZ);
            float floor = mean.y - Cell * 0.5f;
            if (Mathf.Min(toMinZ, toMaxZ) <= Mathf.Min(toMinX, toMaxX))
            {
                float outward = toMaxZ <= toMinZ ? 1f : -1f;
                float edge = outward > 0f ? m_MaxZ : m_MinZ;
                m_ExitLocal = new Vector3(centre.x, floor, edge + outward * Cell * 0.5f);
                m_ExitFacingLocal = new Vector3(0f, 0f, outward);
            }
            else
            {
                float outward = toMaxX <= toMinX ? 1f : -1f;
                float edge = outward > 0f ? m_MaxX : m_MinX;
                m_ExitLocal = new Vector3(edge + outward * Cell * 0.5f, floor, centre.z);
                m_ExitFacingLocal = new Vector3(outward, 0f, 0f);
            }
            m_HasExit = true;
        }

        private void Grow(Vector3 p)
        {
            m_MinX = Mathf.Min(m_MinX, p.x);
            m_MaxX = Mathf.Max(m_MaxX, p.x);
            m_MinZ = Mathf.Min(m_MinZ, p.z);
            m_MaxZ = Mathf.Max(m_MaxZ, p.z);
        }

        /// <summary>The start's ChallengeZone's definition (the one its Start trigger points at), else any.</summary>
        private static ChallengeDefinition FindDefinition(GameObject challengeRoot)
        {
            foreach (ChallengeZoneTrigger trigger in challengeRoot.GetComponentsInChildren<ChallengeZoneTrigger>(true))
            {
                if (trigger.Kind == ChallengeZoneKind.Start && trigger.Zone != null && trigger.Zone.Definition != null) return trigger.Zone.Definition;
            }
            foreach (ChallengeZone zone in challengeRoot.GetComponentsInChildren<ChallengeZone>(true))
            {
                if (zone.Definition != null) return zone.Definition;
            }
            Debug.LogWarning($"[ChallengeCourse] '{challengeRoot.name}' has no ChallengeDefinition - completing it is worth 0 points.", challengeRoot);
            return null;
        }

        /// <summary>
        /// Places a flag over a row: as wide as the square, centred on it, standing on the row's floor (entities
        /// are one cell up, at the cell's centre), turned to run along the row. Without a flag prefab, an
        /// invisible line of the same size is used, so the challenge still works.
        /// </summary>
        private Gate MakeGate(string objectName, GameObject prefab, List<Vector3> row, Material flagMaterial, Vector3 centre, bool remember)
        {
            Vector3 rowMin = row[0], rowMax = row[0], rowMean = Vector3.zero;
            foreach (Vector3 p in row)
            {
                rowMin = Vector3.Min(rowMin, p);
                rowMax = Vector3.Max(rowMax, p);
                rowMean += p;
            }
            rowMean /= row.Count;
            bool alongX = rowMax.x - rowMin.x >= rowMax.z - rowMin.z;
            float floor = rowMean.y - Cell * 0.5f;

            GameObject flag;
            if (prefab != null)
            {
                flag = Instantiate(prefab, transform, false);
                flag.name = objectName;
                MakeGhost(flag, flagMaterial);
            }
            else
            {
                flag = new GameObject(objectName);
                flag.transform.SetParent(transform, false);
            }

            Transform t = flag.transform;
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;

            // Its box in this object's space (no mesh: a line 4 cells high and one cell deep, across the square).
            if (!TryGetLocalBounds(flag, transform, out Bounds bounds))
            {
                bounds = new Bounds(new Vector3(0f, Cell * 2f, 0f), new Vector3(alongX ? m_MaxX - m_MinX : Cell, Cell * 4f, alongX ? Cell : m_MaxZ - m_MinZ));
            }
            else if ((bounds.size.x >= bounds.size.z) != alongX)
            {
                // Turn it to run along the row.
                t.localRotation = Quaternion.Euler(0f, 90f, 0f);
                TryGetLocalBounds(flag, transform, out bounds);
            }

            // Centre it across the square, on the row's line, bottom on the row's floor.
            Vector3 target = alongX
                ? new Vector3(centre.x, floor, rowMean.z)
                : new Vector3(rowMean.x, floor, centre.z);
            Vector3 offset = target - new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            t.localPosition += offset;
            bounds.center += offset;
            if (remember)
            {
                m_StartFlagBounds = bounds;
                m_StartFlagAlongX = alongX;
                m_StartFlagOutward = alongX
                    ? new Vector3(0f, 0f, rowMean.z >= centre.z ? 1f : -1f)
                    : new Vector3(rowMean.x >= centre.x ? 1f : -1f, 0f, 0f);
            }

            // The same box in the flag's own space, for the crossing maths.
            Bounds inFlag = default;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                Vector3 p = t.InverseTransformPoint(transform.TransformPoint(corner));
                if (i == 0) inFlag = new Bounds(p, Vector3.zero);
                else inFlag.Encapsulate(p);
            }
            PushFacesOut(flag); // after measuring: looks only
            return new Gate(t, inFlag, t.InverseTransformPoint(transform.TransformPoint(centre)));
        }

        /// <summary>How far out of its real place each side of a drawn flag is (meters).</summary>
        private const float FacePush = 0.01f;

        /// <summary>The pushed-out copy of each flag mesh (shared by every flag).</summary>
        private static readonly Dictionary<Mesh, Mesh> s_PushedMeshes = new Dictionary<Mesh, Mesh>();

        /// <summary>
        /// Draws every side of the flag 1 cm further out (2026-12-27 - the user: flags flickered against brick walls in jagged
        /// patches). A flag is made of whole cells, so its sides - the ones between its squares too - lie in exactly the same
        /// planes as the blocks in its row, and which of the two was in front came down to rounding. Now it's always the flag.
        /// Each side moves along its own direction, so it works from both sides and for walls running through the flag.
        /// Looks only: the start and finish lines (<see cref="Gate"/>) are measured before this.
        /// </summary>
        private static void PushFacesOut(GameObject flag)
        {
            foreach (MeshFilter filter in flag.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh source = filter.sharedMesh;
                if (source == null || !source.isReadable) continue;
                if (!s_PushedMeshes.TryGetValue(source, out Mesh pushed) || pushed == null)
                {
                    Vector3[] vertices = source.vertices;
                    Vector3[] normals = source.normals; // flat: every side has its own corners
                    if (normals.Length != vertices.Length) continue;
                    for (int i = 0; i < vertices.Length; i++) vertices[i] += normals[i] * FacePush;

                    pushed = Instantiate(source);
                    pushed.name = source.name + " (pushed out)";
                    pushed.vertices = vertices;
                    pushed.RecalculateBounds();
                    s_PushedMeshes[source] = pushed;
                }
                filter.sharedMesh = pushed;
            }
        }

        /// <summary>No collision, no shadows, and (with the catalog's flag material) see-through.</summary>
        private static void MakeGhost(GameObject flag, Material flagMaterial)
        {
            foreach (Collider collider in flag.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false;
                Destroy(collider);
            }

            if (flagMaterial != null && flagMaterial != s_FlagMaterialSource)
            {
                // The material was changed (or this is a new play session in the editor): start the copies over.
                s_FlagMaterials.Clear();
                s_FlagMaterialSource = flagMaterial;
            }

            foreach (Renderer renderer in flag.GetComponentsInChildren<Renderer>(true))
            {
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                if (flagMaterial == null) continue;

                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    materials[i] = GhostOf(materials[i], flagMaterial);
                }
                renderer.sharedMaterials = materials;
            }
        }

        /// <summary>A copy of the flag material showing the same texture as <paramref name="original"/> (shared by every flag).</summary>
        private static Material GhostOf(Material original, Material flagMaterial)
        {
            Texture texture = MainTextureOf(original);
            if (texture == null) return flagMaterial;
            if (s_FlagMaterials.TryGetValue(texture, out Material ghost) && ghost != null) return ghost;

            ghost = new Material(flagMaterial) { name = flagMaterial.name + " (" + texture.name + ")" };
            if (ghost.HasProperty("_BaseMap")) ghost.SetTexture("_BaseMap", texture);
            if (ghost.HasProperty("_MainTex")) ghost.SetTexture("_MainTex", texture);
            s_FlagMaterials[texture] = ghost;
            return ghost;
        }

        private static Texture MainTextureOf(Material material)
        {
            if (material == null) return null;
            foreach (string name in new[] { "baseColorTexture", "_BaseMap", "_MainTex" })
            {
                if (material.HasProperty(name) && material.GetTexture(name) != null) return material.GetTexture(name);
            }
            foreach (int id in material.GetTexturePropertyNameIDs())
            {
                Texture texture = material.GetTexture(id);
                if (texture != null) return texture;
            }
            return null;
        }

        /// <summary>The meshes under <paramref name="obj"/>, as a box in <paramref name="space"/>'s space.</summary>
        private static bool TryGetLocalBounds(GameObject obj, Transform space, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (MeshFilter filter in obj.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null) continue;
                Bounds b = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    Vector3 p = space.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            return any;
        }

        #endregion

        #region Rules (used by LocalChallengeTracker)

        /// <summary>Whether <paramref name="world"/> is over the challenge's square (widened by <paramref name="margin"/>), at any height.</summary>
        public bool Contains(Vector3 world, float margin)
        {
            Vector3 p = transform.InverseTransformPoint(world);
            return p.x >= m_MinX - margin && p.x <= m_MaxX + margin && p.z >= m_MinZ - margin && p.z <= m_MaxZ + margin;
        }

        /// <summary>Moving from <paramref name="from"/> to <paramref name="to"/> passed through the start flag, from outside in.</summary>
        public bool CrossesStart(Vector3 from, Vector3 to) => m_StartGate != null && m_StartGate.Crosses(from, to, inwardOnly: true);

        /// <summary>Moving from <paramref name="from"/> to <paramref name="to"/> passed through the end flag (either way).</summary>
        public bool CrossesEnd(Vector3 from, Vector3 to) => m_EndGate != null && m_EndGate.Crosses(from, to, inwardOnly: false);

        /// <summary>True for a spot outside the challenge, or on the outer side of its start flag - somewhere a run hasn't started yet.</summary>
        public bool IsBeforeStart(Vector3 world)
        {
            if (!Contains(world, 0f)) return true;
            return m_StartGate != null && m_StartGate.InwardDepth(world) < 0f;
        }

        /// <summary>
        /// Someone earned this challenge's time bonus - or, in Competitive, its first-completion points (ChallengeManager, on
        /// every machine): that line comes off the start flag's label - only the stars are left to earn.
        /// </summary>
        public void MarkTimeBonusClaimed()
        {
            if (TimeBonusClaimed) return;
            TimeBonusClaimed = true;
            if (m_RewardLabel != null) m_RewardLabel.Refresh();
        }

        /// <summary>Sets this machine's player's progress and shows the matching flag.</summary>
        public void SetLocalState(LocalState state)
        {
            m_State = state;
            if (m_StartGate != null) m_StartGate.SetVisible(state == LocalState.Open);
            if (m_EndGate != null) m_EndGate.SetVisible(state == LocalState.Running);
        }

        #endregion

        /// <summary>
        /// A flag as a line to cross: its middle plane (across its thin side), limited to its width and height.
        /// Worked out in the flag's own space, so a challenge turned in its hole turns its flags with it.
        /// </summary>
        private sealed class Gate
        {
            private readonly Transform m_Flag;
            private readonly Bounds m_Bounds; // in the flag's own space
            private readonly int m_Thin;      // 0 (x) or 2 (z): the axis the flag is thin along
            private readonly int m_Along;     // the other horizontal axis
            private readonly float m_InwardSign; // +1 if the challenge's middle is on the flag's +thin side

            /// <param name="boundsInFlag">The flag's box in its own space.</param>
            /// <param name="squareCentreInFlag">The middle of the challenge's square, in the flag's space (which side is "in").</param>
            public Gate(Transform flag, Bounds boundsInFlag, Vector3 squareCentreInFlag)
            {
                m_Flag = flag;
                m_Bounds = boundsInFlag;
                m_Thin = m_Bounds.size.x < m_Bounds.size.z ? 0 : 2;
                m_Along = m_Thin == 0 ? 2 : 0;
                m_InwardSign = squareCentreInFlag[m_Thin] >= m_Bounds.center[m_Thin] ? 1f : -1f;
            }

            /// <summary>How far past the flag's middle, towards the inside of the challenge, a point is (negative = outside).</summary>
            public float InwardDepth(Vector3 world)
            {
                Vector3 p = m_Flag.InverseTransformPoint(world);
                return (p[m_Thin] - m_Bounds.center[m_Thin]) * m_InwardSign;
            }

            public bool Crosses(Vector3 fromWorld, Vector3 toWorld, bool inwardOnly)
            {
                Vector3 a = m_Flag.InverseTransformPoint(fromWorld);
                Vector3 b = m_Flag.InverseTransformPoint(toWorld);
                float sa = (a[m_Thin] - m_Bounds.center[m_Thin]) * m_InwardSign;
                float sb = (b[m_Thin] - m_Bounds.center[m_Thin]) * m_InwardSign;

                bool inward = sa < 0f && sb >= 0f;
                bool outward = sa > 0f && sb <= 0f;
                if (!(inward || (!inwardOnly && outward))) return false;

                float t = Mathf.Approximately(sa, sb) ? 0f : sa / (sa - sb);
                Vector3 q = Vector3.Lerp(a, b, t);
                return q[m_Along] >= m_Bounds.min[m_Along] - GateSideMargin && q[m_Along] <= m_Bounds.max[m_Along] + GateSideMargin
                    && q.y >= m_Bounds.min.y - GateBelowMargin && q.y <= m_Bounds.max.y;
            }

            /// <summary>The flag object (shown / hidden with the player's progress).</summary>
            public Transform Flag => m_Flag;

            public void SetVisible(bool visible)
            {
                if (m_Flag != null && m_Flag.gameObject.activeSelf != visible) m_Flag.gameObject.SetActive(visible);
            }
        }
    }
}
