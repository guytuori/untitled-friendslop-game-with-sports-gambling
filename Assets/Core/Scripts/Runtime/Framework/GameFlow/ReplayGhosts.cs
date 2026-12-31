using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Replay ghosts in Practice Challenges (2026-12-10, a request from the demo).
    ///
    /// RECORDING: from the moment the player passes through the start flag (the stopwatch starts), about 30 times a
    /// second, what their character actually did: where it was and which way it faced (in the challenge's own space),
    /// where the model sat on it, and the Animator's parameters and state. (Not the inputs: movement here runs on each
    /// frame's own length and the challenges' moving parts run on the match clock, so replayed inputs would drift off
    /// the course - the user chose recorded movement, 2026-12-10.)
    ///   - Leaving the challenge any way but the finish, dying, Retry: the recording is thrown away.
    ///   - Finishing with a new record (PracticeMode.LastRunWasRecord): it's kept and <see cref="RecordReady"/> asks
    ///     "New Record! Save Replay Ghost?" (InGameMenu). Saved, it goes to <see cref="PathFor"/> - next to settings.json,
    ///     named Challenge_32.21.replayghost - replacing the old one. That file is also where the player's best time for
    ///     the challenge lives (<see cref="SavedHundredths"/>, 2026-12-31): not saving the ghost gives up the record.
    ///
    /// THE FILE is plain text (see <see cref="ReplayGhostFile"/>), so players can edit it - a hand-made "TAS" ghost is
    /// fine. A missing, unreadable or invalid file just means no ghost.
    ///
    /// PLAYING: with Show Replay Ghost ticked (the Practice Challenges list, on by default - <see cref="ShowGhost"/>), the
    /// ghost appears the moment the player passes through the start flag and runs the saved run alongside them: a
    /// see-through (50%) copy of the player's character, with no collision and nothing to interact with. It goes when
    /// the run ends without finishing (or on Retry), when it reaches the end of its recording, or if it ever leaves the
    /// challenge's square (a broken or hand-edited file).
    ///
    /// STAFF GHOSTS (2026-12-31): "Show Staff Ghost" (<see cref="ShowStaffGhost"/>) plays the developers' run instead, from the
    /// ghosts built into the game (<see cref="StaffGhostCatalog"/>). Only one of the two boxes can be ticked. The option
    /// only exists once the player has a best time on every challenge (<see cref="StaffGhostsUnlocked"/>); a challenge
    /// without a staff ghost just has no ghost.
    /// </summary>
    public class ReplayGhosts : MonoBehaviour
    {
        public const string Extension = ".replayghost";

        /// <summary>Samples per second while recording.</summary>
        public const float SampleRate = 30f;

        /// <summary>The longest recording kept (the stopwatch tops out at 9:59.99).</summary>
        public const float MaxSeconds = 600f;

        /// <summary>How far outside the challenge's square the ghost can go before it's taken away (metres).</summary>
        private const float OutsideMargin = 3f;

        /// <summary>How far below the challenge the ghost can be before it's taken away (it fell off).</summary>
        private const float FallDepth = 20f;

        /// <summary>The ghost stays at its last spot this long after its recording ends.</summary>
        private const float LingerSeconds = 1f;

        private const string ShowGhostKey = "PracticeShowReplayGhost";
        private const string ShowStaffGhostKey = "PracticeShowStaffGhost";

        private static ReplayGhosts s_Instance;

        /// <summary>
        /// Raised when a run has just finished with a new record and its recording is waiting to be saved
        /// (<see cref="SavePending"/>) or thrown away (<see cref="DiscardPending"/>).
        /// </summary>
        public static event Action RecordReady;

        /// <summary>
        /// Practice Challenges' "Show Replay Ghost" box (remembered on this computer; on by default). Ticking it unticks
        /// Show Staff Ghost. Also on while Show Staff Ghost is ticked but locked again (a new challenge was added).
        /// </summary>
        public static bool ShowGhost
        {
            get => PlayerPrefs.GetInt(ShowGhostKey, 1) != 0 || (PlayerPrefs.GetInt(ShowStaffGhostKey, 0) != 0 && !StaffGhostsUnlocked);
            set => SetShown(value, false);
        }

        /// <summary>Practice Challenges' "Show Staff Ghost" box (off by default; never on while locked). Ticking it unticks Show Replay Ghost.</summary>
        public static bool ShowStaffGhost
        {
            get => PlayerPrefs.GetInt(ShowStaffGhostKey, 0) != 0 && StaffGhostsUnlocked;
            set => SetShown(false, value);
        }

        private static void SetShown(bool own, bool staff)
        {
            PlayerPrefs.SetInt(ShowGhostKey, own ? 1 : 0);
            PlayerPrefs.SetInt(ShowStaffGhostKey, staff ? 1 : 0);
            PlayerPrefs.Save();
        }

#if UNITY_EDITOR
        /// <summary>Editor only: Friendslop > Challenges > Unlock Staff Ghosts (Testing).</summary>
        public const string UnlockForTestingKey = "Friendslop.UnlockStaffGhosts";
#endif

        /// <summary>The staff ghosts can be chosen: the player has a best time on every challenge.</summary>
        public static bool StaffGhostsUnlocked
        {
            get
            {
#if UNITY_EDITOR
                if (UnityEditor.EditorPrefs.GetBool(UnlockForTestingKey, false)) return true;
#endif
                return PracticeMode.HasEveryRecord;
            }
        }

        // Best times, read from the ghost files as they're asked for (challenge id -> hundredths).
        private static readonly Dictionary<string, int> s_SavedTimes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The time in the player's ghost file for a challenge, in hundredths of a second - their best time.
        /// <see cref="PracticeMode.NoRecordHundredths"/> without a (readable) file.
        /// </summary>
        public static int SavedHundredths(string challengeId)
        {
            if (string.IsNullOrEmpty(challengeId)) return PracticeMode.NoRecordHundredths;
            if (s_SavedTimes.TryGetValue(challengeId, out int known)) return known;

            int time = PracticeMode.NoRecordHundredths;
            string path = PathFor(challengeId);
            try
            {
                if (path != null && File.Exists(path))
                {
                    using (var reader = new StreamReader(path, Encoding.UTF8)) time = ReplayGhostFile.ReadHundredths(reader, challengeId);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ReplayGhost] Couldn't read the best time in {path}: {e.Message}");
            }
            s_SavedTimes[challengeId] = time;
            return time;
        }

        /// <summary>Reads the best times from the files again (the Practice Challenges list, each time it opens).</summary>
        public static void RefreshSavedTimes() => s_SavedTimes.Clear();

        /// <summary>A finished record run's recording, waiting for the player's answer.</summary>
        public static bool HasPending => s_Pending != null;

        private static ReplayGhostFile s_Pending;

        // Recording.
        private ReplayGhostFile m_Recording;
        private ChallengeCourse m_RecordingCourse;
        private float m_RecordStart;
        private float m_NextSampleTime;

        // Playing.
        private ReplayGhostPlayback m_Playback;

        // =====================================================================================
        // Setup
        // =====================================================================================

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            if (s_Instance != null) return;
            var go = new GameObject("[Replay Ghosts]") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<ReplayGhosts>();
        }

        private void OnEnable()
        {
            LocalChallengeTracker.RunStarted += HandleRunStarted;
            LocalChallengeTracker.RunEnded += HandleRunEnded;
        }

        private void OnDisable()
        {
            LocalChallengeTracker.RunStarted -= HandleRunStarted;
            LocalChallengeTracker.RunEnded -= HandleRunEnded;
        }

        /// <summary>The ghost file for a challenge: Challenge_32.21.replayghost, next to settings.json.</summary>
        public static string PathFor(string challengeId)
        {
            if (string.IsNullOrEmpty(challengeId)) return null;
            int size = 0, number = 0;
            ChallengeCatalog catalog = ChallengeCatalog.Load();
            if (catalog != null)
            {
                foreach (ChallengeCatalog.Entry entry in catalog.Challenges)
                {
                    if (entry == null || !string.Equals(entry.id, challengeId, StringComparison.OrdinalIgnoreCase)) continue;
                    size = entry.size;
                    number = catalog.NumberOf(entry);
                    break;
                }
            }
            if (size == 0)
            {
                Match match = Regex.Match(challengeId, @"(\d+)_(\d+)$");
                if (!match.Success) return null;
                size = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                number = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            return Path.Combine(Application.persistentDataPath, $"Challenge_{size}.{number:00}{Extension}");
        }

        // =====================================================================================
        // Runs
        // =====================================================================================

        private void HandleRunStarted(ChallengeCourse course)
        {
            StopPlayback();
            m_Recording = null;
            if (!PracticeMode.IsChallenge || course == null) return;

            // Recording.
            CorePlayerManager player = NetworkPlayers.Local;
            Animator animator = PlayerAnimator(player);
            m_Recording = ReplayGhostFile.Begin(PracticeMode.ChallengeId, animator);
            m_RecordingCourse = course;
            m_RecordStart = Time.time;
            m_NextSampleTime = 0f;
            Sample(player, animator);

            // Playing.
            StartPlayback(course);
        }

        private void HandleRunEnded(ChallengeCourse course, LocalChallengeTracker.EndReason reason)
        {
            ReplayGhostFile recording = m_Recording;
            m_Recording = null;
            m_RecordingCourse = null;

            // A ghost keeps going past a finished run (to see how far behind it is); otherwise it goes.
            if (reason != LocalChallengeTracker.EndReason.Completed) StopPlayback();

            if (recording == null || reason != LocalChallengeTracker.EndReason.Completed || !PracticeMode.IsChallenge) return;
            if (!PracticeMode.LastRunWasRecord) return;

            CorePlayerManager player = NetworkPlayers.Local;
            m_RecordingCourse = course;
            Sample(player, PlayerAnimator(player), recording, force: true); // the finish itself
            m_RecordingCourse = null;
            recording.TimeSeconds = PracticeMode.RunHundredths / 100f; // exactly the time shown

            s_Pending = recording;

            // The question freezes the controls: first put the player somewhere safe past the finish, so a finish line
            // over nothing doesn't drop them to their death while it's up (2026-12-11).
            Teleporter.MoveClearOfFinish(player, course);
            RecordReady?.Invoke();
        }

        /// <summary>
        /// Writes the waiting record run's ghost to its file, which makes its time the best time. False (with a warning in
        /// the log, and the record isn't kept) if it couldn't.
        /// </summary>
        public static bool SavePending()
        {
            ReplayGhostFile pending = s_Pending;
            s_Pending = null;
            if (pending == null) return false;
            string path = PathFor(pending.ChallengeId);
            if (path == null)
            {
                PracticeMode.DiscardRecord();
                return false;
            }
            try
            {
                File.WriteAllText(path, pending.ToText(), Encoding.UTF8);
                s_SavedTimes.Remove(pending.ChallengeId);
                Debug.Log($"[ReplayGhost] Saved {pending.Count} samples ({PracticeMode.FormatRunTime(pending.TimeSeconds)}) to {path}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ReplayGhost] Couldn't write {path}: {e.Message}");
                s_SavedTimes.Remove(pending.ChallengeId);
                PracticeMode.DiscardRecord();
                return false;
            }
        }

        /// <summary>Throws the waiting record run's ghost away, and the record with it.</summary>
        public static void DiscardPending()
        {
            if (s_Pending == null) return;
            s_Pending = null;
            PracticeMode.DiscardRecord();
        }

        // =====================================================================================
        // Each frame
        // =====================================================================================

        private void LateUpdate()
        {
            if (m_Recording != null)
            {
                if (!PracticeMode.IsChallenge || m_RecordingCourse == null)
                {
                    m_Recording = null;
                }
                else if (Time.time - m_RecordStart > MaxSeconds)
                {
                    m_Recording = null; // too long to be a record anyway
                }
                else if (Time.time - m_RecordStart >= m_NextSampleTime)
                {
                    CorePlayerManager player = NetworkPlayers.Local;
                    Sample(player, PlayerAnimator(player));
                }
            }

            if (m_Playback != null && !m_Playback.Step(Time.time)) StopPlayback();
        }

        private void Sample(CorePlayerManager player, Animator animator, ReplayGhostFile into = null, bool force = false)
        {
            into ??= m_Recording;
            if (into == null || player == null || m_RecordingCourse == null) return;
            float t = Time.time - m_RecordStart;
            if (!force && into.Count > 0 && t <= into.LastTime) return;
            if (force && into.Count > 0 && t <= into.LastTime) t = into.LastTime + 0.001f;

            Transform root = player.transform;
            Transform course = m_RecordingCourse.transform;
            Transform model = animator != null ? animator.transform : null;

            var sample = new ReplayGhostFile.Sample
            {
                Time = t,
                Position = course.InverseTransformPoint(root.position),
                Rotation = Quaternion.Inverse(course.rotation) * root.rotation,
                ModelPosition = model != null ? root.InverseTransformPoint(model.position) : Vector3.zero,
                ModelRotation = model != null ? Quaternion.Inverse(root.rotation) * model.rotation : Quaternion.identity,
            };
            into.Capture(sample, animator);
            m_NextSampleTime = t + 1f / SampleRate;
        }

        private static Animator PlayerAnimator(CorePlayerManager player)
        {
            if (player == null) return null;
            CoreAnimator core = player.GetComponentInChildren<CoreAnimator>(true);
            if (core != null && core.Animator != null) return core.Animator;
            return player.GetComponentInChildren<Animator>(true);
        }

        // =====================================================================================
        // The ghost
        // =====================================================================================

        private void StartPlayback(ChallengeCourse course)
        {
            string name, text;
            if (ShowStaffGhost)
            {
                TextAsset staff = StaffGhostCatalog.FileFor(PracticeMode.ChallengeId);
                if (staff == null) return; // no staff ghost for this challenge yet
                name = "The staff ghost " + staff.name;
                text = staff.text;
            }
            else if (ShowGhost)
            {
                string path = PathFor(PracticeMode.ChallengeId);
                if (path == null || !File.Exists(path)) return;
                name = Path.GetFileName(path);
                try
                {
                    text = File.ReadAllText(path);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ReplayGhost] Couldn't read {path}: {e.Message}");
                    return;
                }
            }
            else
            {
                return;
            }

            ReplayGhostFile file = ReplayGhostFile.Parse(text, out string problem);
            if (file == null)
            {
                Debug.LogWarning($"[ReplayGhost] {name} isn't a usable ghost ({problem}) - no ghost this time.");
                return;
            }

            if (!string.IsNullOrEmpty(file.ChallengeId) && !string.Equals(file.ChallengeId, PracticeMode.ChallengeId, StringComparison.OrdinalIgnoreCase))
            {
                Debug.LogWarning($"[ReplayGhost] {name} is for {file.ChallengeId}, not {PracticeMode.ChallengeId} - no ghost.");
                return;
            }

            Animator playerAnimator = PlayerAnimator(NetworkPlayers.Local);
            m_Playback = ReplayGhostPlayback.Create(file, course, playerAnimator, Time.time);
        }

        private void StopPlayback()
        {
            m_Playback?.Destroy();
            m_Playback = null;
        }

        /// <summary>One ghost on screen.</summary>
        private sealed class ReplayGhostPlayback
        {
            private ReplayGhostFile m_File;
            private ChallengeCourse m_Course;
            private GameObject m_Root;
            private Transform m_Model;
            private Animator m_Animator;
            private float m_StartTime;
            private int m_Index;
            private int[] m_ParamMap;     // file param -> ghost Animator param hash (0 = missing)
            private AnimatorControllerParameterType[] m_ParamTypes;

            public static ReplayGhostPlayback Create(ReplayGhostFile file, ChallengeCourse course, Animator playerAnimator, float startTime)
            {
                if (playerAnimator == null) return null;

                // A copy of the player's model (whatever character they're showing as) with only what draws and
                // animates left on it - copied under a switched-off parent so none of its scripts wake up.
                var root = new GameObject("Replay Ghost");
                root.SetActive(false);
                GameObject model = UnityEngine.Object.Instantiate(playerAnimator.gameObject, root.transform, false);
                model.name = "Model";
                Transform gear = model.transform.Find(PlayerBackGear.ObjectName); // a jetpack, glider or boots they had on aren't part of the run
                if (gear != null) UnityEngine.Object.DestroyImmediate(gear.gameObject);
                StripToVisuals(model);

                var ghost = new ReplayGhostPlayback
                {
                    m_File = file,
                    m_Course = course,
                    m_Root = root,
                    m_Model = model.transform,
                    m_Animator = model.GetComponent<Animator>(),
                    m_StartTime = startTime,
                };
                model.transform.localScale = playerAnimator.transform.lossyScale;
                MakeSeeThrough(model);

                if (ghost.m_Animator != null)
                {
                    ghost.m_Animator.applyRootMotion = false;
                    ghost.m_Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    ghost.m_Animator.fireEvents = false; // footstep events - nothing on the ghost to hear them (2026-12-11)
                }
                ghost.MapParameters();

                root.SetActive(true);
                if (!ghost.Step(startTime))
                {
                    ghost.Destroy();
                    return null;
                }
                return ghost;
            }

            public void Destroy()
            {
                if (m_Root != null) UnityEngine.Object.Destroy(m_Root);
                m_Root = null;
            }

            /// <summary>Puts the ghost where the recording says for <paramref name="now"/>. False once it should go.</summary>
            public bool Step(float now)
            {
                if (m_Root == null || m_Course == null) return false;
                float t = now - m_StartTime;
                var samples = m_File.Samples;
                if (t > samples[samples.Count - 1].Time + LingerSeconds) return false;

                while (m_Index < samples.Count - 2 && samples[m_Index + 1].Time <= t) m_Index++;
                ReplayGhostFile.Sample a = samples[m_Index];
                ReplayGhostFile.Sample b = samples[Mathf.Min(m_Index + 1, samples.Count - 1)];
                float k = b.Time > a.Time ? Mathf.Clamp01((t - a.Time) / (b.Time - a.Time)) : 1f;

                Transform course = m_Course.transform;
                Vector3 position = course.TransformPoint(Vector3.Lerp(a.Position, b.Position, k));
                Quaternion rotation = course.rotation * Quaternion.Slerp(a.Rotation, b.Rotation, k);

                // Gone off the challenge (a broken or hand-edited file): it "died".
                if (!m_Course.Contains(position, OutsideMargin) || course.InverseTransformPoint(position).y < -FallDepth) return false;

                m_Root.transform.SetPositionAndRotation(position, rotation);
                m_Model.localPosition = Vector3.Lerp(a.ModelPosition, b.ModelPosition, k);
                m_Model.localRotation = Quaternion.Slerp(a.ModelRotation, b.ModelRotation, k);
                Animate(a, b, k);
                return true;
            }

            private void MapParameters()
            {
                int count = m_File.ParamNames.Count;
                m_ParamMap = new int[count];
                m_ParamTypes = new AnimatorControllerParameterType[count];
                if (m_Animator == null || m_Animator.runtimeAnimatorController == null) return;
                var byName = new Dictionary<string, AnimatorControllerParameter>();
                foreach (AnimatorControllerParameter p in m_Animator.parameters) byName[p.name] = p;
                for (int i = 0; i < count; i++)
                {
                    if (!byName.TryGetValue(m_File.ParamNames[i], out AnimatorControllerParameter p)) continue;
                    if (p.type == AnimatorControllerParameterType.Trigger) continue;
                    m_ParamMap[i] = p.nameHash;
                    m_ParamTypes[i] = p.type;
                }
            }

            private void Animate(ReplayGhostFile.Sample a, ReplayGhostFile.Sample b, float k)
            {
                if (m_Animator == null || m_Animator.runtimeAnimatorController == null || !m_Animator.isActiveAndEnabled) return;

                for (int i = 0; i < m_ParamMap.Length; i++)
                {
                    if (m_ParamMap[i] == 0) continue;
                    float va = a.Params[i], vb = b.Params[i];
                    switch (m_ParamTypes[i])
                    {
                        case AnimatorControllerParameterType.Float: m_Animator.SetFloat(m_ParamMap[i], Mathf.Lerp(va, vb, k)); break;
                        case AnimatorControllerParameterType.Int: m_Animator.SetInteger(m_ParamMap[i], Mathf.RoundToInt(va)); break;
                        case AnimatorControllerParameterType.Bool: m_Animator.SetBool(m_ParamMap[i], va > 0.5f); break;
                    }
                }

                int layers = Mathf.Min(m_File.Layers, m_Animator.layerCount);
                for (int layer = 0; layer < layers; layer++)
                {
                    int state = a.States[layer];
                    if (state == 0 || !m_Animator.HasState(layer, state)) continue;
                    float time = a.StateTimes[layer];
                    if (b.States[layer] == state) time = Mathf.Lerp(time, b.StateTimes[layer], k);
                    m_Animator.Play(state, layer, time);
                }
            }

            /// <summary>Leaves only the Transforms, the Animator and what draws (no scripts, colliders, sounds...).</summary>
            private static void StripToVisuals(GameObject model)
            {
                // Scripts first (they may require the other components), then everything else that isn't visual.
                foreach (MonoBehaviour behaviour in model.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (behaviour != null) UnityEngine.Object.DestroyImmediate(behaviour);
                }
                // Two passes: components others depend on (an AudioSource under its audio filters, a Rigidbody under
                // joints) go last, or Unity refuses and logs an error (2026-12-11).
                for (int pass = 0; pass < 2; pass++)
                {
                    foreach (Component component in model.GetComponentsInChildren<Component>(true))
                    {
                        if (component == null || component is Transform || component is Animator || component is Renderer || component is MeshFilter) continue;
                        bool dependedOn = component is AudioSource || component is Rigidbody;
                        if (dependedOn && pass == 0) continue;
                        UnityEngine.Object.DestroyImmediate(component);
                    }
                }
            }

            private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
            private static readonly int ColorId = Shader.PropertyToID("_Color");

            /// <summary>50% see-through, no shadows (copies of the materials, like PlayerFinishFade's fade).</summary>
            private static void MakeSeeThrough(GameObject model)
            {
                foreach (Renderer r in model.GetComponentsInChildren<Renderer>(true))
                {
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    foreach (Material m in r.materials)
                    {
                        if (m == null) continue;
                        int colorProperty = m.HasProperty(BaseColorId) ? BaseColorId : m.HasProperty(ColorId) ? ColorId : -1;
                        if (colorProperty == -1) continue;
                        PlayerFinishFade.MakeTransparent(m);
                        Color c = m.GetColor(colorProperty);
                        c.a *= 0.5f;
                        m.SetColor(colorProperty, c);
                    }
                }
            }
        }
    }

    /// <summary>
    /// A replay ghost as plain text - one header line per setting, then one line per sample, comma separated:
    /// <code>
    /// # comments start with #
    /// replayghost,1
    /// challenge,Challenge_32_21
    /// time,42.37
    /// params,Speed:f,Grounded:b,Jump:b,FreeFall:b,MotionSpeed:f,ActionIndex:i
    /// layers,1
    /// columns,t,x,y,z,qx,qy,qz,qw,mx,my,mz,mqx,mqy,mqz,mqw,Speed,...,state0,time0
    /// 0.000,-30.123,2.500,61.200,0,0.7071,0,0.7071,...
    /// </code>
    /// t = seconds since the start flag; x y z / q = the character in the challenge's own space (metres, a quaternion);
    /// m... = the model on the character; then the Animator's parameters (as listed) and, per layer, its state (hash) and
    /// normalized time. Positions etc. are invariant-culture numbers. Anything that doesn't add up makes the whole file
    /// unusable (<see cref="Parse"/> returns null) - better no ghost than a broken one.
    /// </summary>
    public sealed class ReplayGhostFile
    {
        public const int FormatVersion = 1;
        private const int FixedColumns = 15; // t, position 3, rotation 4, model position 3, model rotation 4

        public sealed class Sample
        {
            public float Time;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 ModelPosition;
            public Quaternion ModelRotation;
            public float[] Params;
            public int[] States;
            public float[] StateTimes;
        }

        public string ChallengeId;
        public float TimeSeconds;
        public readonly List<string> ParamNames = new List<string>();
        public readonly List<char> ParamKinds = new List<char>(); // f, i, b
        public int Layers;
        public readonly List<Sample> Samples = new List<Sample>();

        private int[] m_ParamHashes;
        private AnimatorControllerParameterType[] m_ParamTypes;

        public int Count => Samples.Count;
        public float LastTime => Samples.Count > 0 ? Samples[Samples.Count - 1].Time : 0f;

        /// <summary>An empty recording for <paramref name="challengeId"/>, taking the parameters and layers of <paramref name="animator"/>.</summary>
        public static ReplayGhostFile Begin(string challengeId, Animator animator)
        {
            var file = new ReplayGhostFile { ChallengeId = challengeId };
            var hashes = new List<int>();
            var types = new List<AnimatorControllerParameterType>();
            if (animator != null && animator.runtimeAnimatorController != null)
            {
                foreach (AnimatorControllerParameter p in animator.parameters)
                {
                    char kind = p.type == AnimatorControllerParameterType.Float ? 'f'
                              : p.type == AnimatorControllerParameterType.Int ? 'i'
                              : p.type == AnimatorControllerParameterType.Bool ? 'b' : '\0';
                    if (kind == '\0' || p.name.IndexOfAny(new[] { ',', ':', '\n', '\r' }) >= 0) continue;
                    file.ParamNames.Add(p.name);
                    file.ParamKinds.Add(kind);
                    hashes.Add(p.nameHash);
                    types.Add(p.type);
                }
                file.Layers = animator.layerCount;
            }
            file.m_ParamHashes = hashes.ToArray();
            file.m_ParamTypes = types.ToArray();
            return file;
        }

        /// <summary>Adds <paramref name="sample"/>, filling in the Animator's side from <paramref name="animator"/>.</summary>
        public void Capture(Sample sample, Animator animator)
        {
            int count = ParamNames.Count;
            sample.Params = new float[count];
            sample.States = new int[Layers];
            sample.StateTimes = new float[Layers];
            bool live = animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null;
            if (live && m_ParamHashes != null)
            {
                for (int i = 0; i < count; i++)
                {
                    switch (m_ParamTypes[i])
                    {
                        case AnimatorControllerParameterType.Float: sample.Params[i] = animator.GetFloat(m_ParamHashes[i]); break;
                        case AnimatorControllerParameterType.Int: sample.Params[i] = animator.GetInteger(m_ParamHashes[i]); break;
                        case AnimatorControllerParameterType.Bool: sample.Params[i] = animator.GetBool(m_ParamHashes[i]) ? 1f : 0f; break;
                    }
                }
                for (int layer = 0; layer < Layers && layer < animator.layerCount; layer++)
                {
                    AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(layer);
                    sample.States[layer] = info.fullPathHash;
                    sample.StateTimes[layer] = info.normalizedTime;
                }
            }
            Samples.Add(sample);
        }

        // =====================================================================================
        // Text
        // =====================================================================================

        public string ToText()
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(Samples.Count * 160 + 512);
            sb.Append("# Parkour Predictions replay ghost - plain text, one line per sample (about ").Append(ReplayGhosts.SampleRate.ToString(c)).Append(" a second).\n");
            sb.Append("# t = seconds since the start flag; x,y,z and qx..qw = the character in the challenge's own space (metres, quaternion);\n");
            sb.Append("# mx..mqw = the model on the character; then the Animator parameters listed below; then each layer's state hash and time.\n");
            sb.Append("replayghost,").Append(FormatVersion).Append('\n');
            sb.Append("challenge,").Append(ChallengeId).Append('\n');
            sb.Append("time,").Append(TimeSeconds.ToString("0.00", c)).Append('\n');
            sb.Append("params");
            for (int i = 0; i < ParamNames.Count; i++) sb.Append(',').Append(ParamNames[i]).Append(':').Append(ParamKinds[i]);
            sb.Append('\n');
            sb.Append("layers,").Append(Layers).Append('\n');
            sb.Append("columns,t,x,y,z,qx,qy,qz,qw,mx,my,mz,mqx,mqy,mqz,mqw");
            foreach (string name in ParamNames) sb.Append(',').Append(name);
            for (int layer = 0; layer < Layers; layer++) sb.Append(",state").Append(layer).Append(",time").Append(layer);
            sb.Append('\n');

            foreach (Sample s in Samples)
            {
                sb.Append(s.Time.ToString("0.000", c));
                AppendVector(sb, s.Position, c);
                AppendQuaternion(sb, s.Rotation, c);
                AppendVector(sb, s.ModelPosition, c);
                AppendQuaternion(sb, s.ModelRotation, c);
                for (int i = 0; i < ParamNames.Count; i++)
                {
                    sb.Append(',');
                    if (ParamKinds[i] == 'f') sb.Append(s.Params[i].ToString("0.###", c));
                    else sb.Append(Mathf.RoundToInt(s.Params[i]).ToString(c));
                }
                for (int layer = 0; layer < Layers; layer++)
                {
                    sb.Append(',').Append(s.States[layer].ToString(c));
                    sb.Append(',').Append(s.StateTimes[layer].ToString("0.###", c));
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private static void AppendVector(StringBuilder sb, Vector3 v, CultureInfo c)
        {
            sb.Append(',').Append(v.x.ToString("0.###", c)).Append(',').Append(v.y.ToString("0.###", c)).Append(',').Append(v.z.ToString("0.###", c));
        }

        private static void AppendQuaternion(StringBuilder sb, Quaternion q, CultureInfo c)
        {
            sb.Append(',').Append(q.x.ToString("0.#####", c)).Append(',').Append(q.y.ToString("0.#####", c))
              .Append(',').Append(q.z.ToString("0.#####", c)).Append(',').Append(q.w.ToString("0.#####", c));
        }

        /// <summary>
        /// Just the time from the top of a ghost file, in hundredths of a second (it stops before the samples).
        /// <see cref="PracticeMode.NoRecordHundredths"/> if there isn't a sensible one, or the file is for another challenge.
        /// </summary>
        public static int ReadHundredths(TextReader reader, string challengeId)
        {
            int time = PracticeMode.NoRecordHundredths;
            bool sawFormat = false;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] parts = line.Split(',');
                string first = parts[0].Trim().ToLowerInvariant();
                string value = parts.Length > 1 ? parts[1].Trim() : "";
                if (!sawFormat)
                {
                    if (first != "replayghost" || value != FormatVersion.ToString(CultureInfo.InvariantCulture)) break;
                    sawFormat = true;
                }
                else if (first == "challenge")
                {
                    if (value.Length > 0 && !string.Equals(value, challengeId, StringComparison.OrdinalIgnoreCase)) return PracticeMode.NoRecordHundredths;
                }
                else if (first == "time")
                {
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) &&
                        seconds > 0f && seconds < PracticeMode.NoRecordHundredths / 100f)
                    {
                        time = Mathf.RoundToInt(seconds * 100f);
                    }
                }
                else if (first.Length > 0 && (char.IsDigit(first[0]) || first[0] == '-'))
                {
                    break; // the samples
                }
            }
            return time;
        }

        /// <summary>Reads a ghost file. Null (and why) if anything about it doesn't add up.</summary>
        public static ReplayGhostFile Parse(string text, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(text)) { problem = "empty"; return null; }

            var file = new ReplayGhostFile();
            bool sawFormat = false, sawParams = false, sawLayers = false;
            int columns = -1;
            int lineNumber = 0;
            foreach (string rawLine in text.Split('\n'))
            {
                lineNumber++;
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] parts = line.Split(',');
                string first = parts[0].Trim().ToLowerInvariant();

                if (!sawFormat)
                {
                    if (first != "replayghost" || parts.Length < 2 || !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) || version != FormatVersion)
                    {
                        problem = "not a replay ghost file (or a different version)";
                        return null;
                    }
                    sawFormat = true;
                    continue;
                }

                switch (first)
                {
                    case "challenge":
                        file.ChallengeId = parts.Length > 1 ? parts[1].Trim() : null;
                        continue;
                    case "time":
                        if (parts.Length > 1) float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out file.TimeSeconds);
                        continue;
                    case "params":
                        for (int i = 1; i < parts.Length; i++)
                        {
                            string[] nameKind = parts[i].Trim().Split(':');
                            if (nameKind.Length != 2 || nameKind[0].Length == 0 || nameKind[1].Length != 1 || "fib".IndexOf(nameKind[1][0]) < 0)
                            {
                                problem = $"line {lineNumber}: bad parameter '{parts[i]}'";
                                return null;
                            }
                            file.ParamNames.Add(nameKind[0]);
                            file.ParamKinds.Add(nameKind[1][0]);
                        }
                        sawParams = true;
                        continue;
                    case "layers":
                        if (parts.Length < 2 || !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out file.Layers) || file.Layers < 0 || file.Layers > 16)
                        {
                            problem = $"line {lineNumber}: bad layer count";
                            return null;
                        }
                        sawLayers = true;
                        continue;
                    case "columns":
                        continue; // just for people reading it
                }

                // A sample.
                if (!sawParams || !sawLayers)
                {
                    problem = $"line {lineNumber}: a sample before the params / layers lines";
                    return null;
                }
                if (columns < 0) columns = FixedColumns + file.ParamNames.Count + file.Layers * 2;
                if (parts.Length != columns)
                {
                    problem = $"line {lineNumber}: {parts.Length} values, expected {columns}";
                    return null;
                }

                var values = new float[columns];
                for (int i = 0; i < columns; i++)
                {
                    if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || float.IsNaN(values[i]) || float.IsInfinity(values[i]))
                    {
                        problem = $"line {lineNumber}: '{parts[i]}' isn't a number";
                        return null;
                    }
                }

                var sample = new Sample
                {
                    Time = values[0],
                    Position = new Vector3(values[1], values[2], values[3]),
                    Rotation = Normalized(values[4], values[5], values[6], values[7]),
                    ModelPosition = new Vector3(values[8], values[9], values[10]),
                    ModelRotation = Normalized(values[11], values[12], values[13], values[14]),
                    Params = new float[file.ParamNames.Count],
                    States = new int[file.Layers],
                    StateTimes = new float[file.Layers],
                };
                if (sample.Rotation.w > 1f || sample.ModelRotation.w > 1f) // Normalized's "not a rotation" marker
                {
                    problem = $"line {lineNumber}: a rotation of all zeros";
                    return null;
                }
                if (Mathf.Abs(sample.Position.x) > 100000f || Mathf.Abs(sample.Position.y) > 100000f || Mathf.Abs(sample.Position.z) > 100000f ||
                    sample.ModelPosition.sqrMagnitude > 10000f)
                {
                    problem = $"line {lineNumber}: a position out of range";
                    return null;
                }
                for (int i = 0; i < file.ParamNames.Count; i++) sample.Params[i] = values[FixedColumns + i];
                for (int layer = 0; layer < file.Layers; layer++)
                {
                    float hash = values[FixedColumns + file.ParamNames.Count + layer * 2];
                    // State hashes are whole numbers; read them back from the text exactly (a float can't hold every int).
                    if (!int.TryParse(parts[FixedColumns + file.ParamNames.Count + layer * 2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sample.States[layer]))
                    {
                        problem = $"line {lineNumber}: state '{hash}' isn't a whole number";
                        return null;
                    }
                    sample.StateTimes[layer] = values[FixedColumns + file.ParamNames.Count + layer * 2 + 1];
                }

                if (sample.Time < 0f || sample.Time > ReplayGhosts.MaxSeconds + 1f)
                {
                    problem = $"line {lineNumber}: time {sample.Time} out of range";
                    return null;
                }
                if (file.Samples.Count > 0 && sample.Time <= file.LastTime)
                {
                    problem = $"line {lineNumber}: time {sample.Time} doesn't come after {file.LastTime}";
                    return null;
                }
                file.Samples.Add(sample);
            }

            if (!sawFormat) { problem = "not a replay ghost file"; return null; }
            if (file.Samples.Count < 2) { problem = "fewer than two samples"; return null; }
            if (file.Samples[0].Time > 1f) { problem = "doesn't start at the start flag (first time over 1 s)"; return null; }
            return file;
        }

        /// <summary>The quaternion scaled to length 1; one with w = 2 if it's (nearly) all zeros.</summary>
        private static Quaternion Normalized(float x, float y, float z, float w)
        {
            float length = Mathf.Sqrt(x * x + y * y + z * z + w * w);
            if (length < 0.0001f) return new Quaternion(0f, 0f, 0f, 2f);
            return new Quaternion(x / length, y / length, z / length, w / length);
        }
    }
}
