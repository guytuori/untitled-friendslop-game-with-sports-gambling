using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Plays the background music (<see cref="MusicCatalog"/>, chosen by <see cref="MusicTracks"/>) at the Music
    /// volume, Master x Music from Audio Settings, following live changes. One hidden DontDestroyOnLoad object,
    /// made the first time it's needed, so a song carries across scene loads.
    ///
    /// WHAT PLAYS WHEN (all automatic - nothing in any scene needs setting up):
    ///   - On each full scene load: TitleScreen -> the title song; RoundResults -> the round-won song;
    ///     FinalScore (the old game-over scene, no longer loaded) -> the round-lost song; the Core scene -> whatever was playing fades
    ///     out (the match takes over, below); SplashScreen -> nothing; any other scene is a menu -> the menu song
    ///     if there is one, else the title song is left to finish, else silence. Additive loads (the in-game
    ///     settings screens) don't count.
    ///   - In a match it follows RoundTimer's phase: Intro (the flyover) -> the flyover song; Countdown -> fades
    ///     out; Playing -> the map's song (practice too; a practice challenge gets its own, none yet);
    ///     Tallying -> fades out under TIME!; Ended -> the target missed: the round-lost song starts right away
    ///     and carries on through the Game Results screen (GameOver); target reached: silence until Round Results -
    ///     or, on the last of the Max Rounds, MusicTracks.GameWon (also Parkour Part Ways) on the Game Results screen.
    ///
    /// LOOPING (reworked 2026-12-21): a song jumps from the end of its music back to its loop point with no gap. Each
    /// song is ONE AudioSource playing a stream clip that the voice fills itself (AudioClip.Create + PCMReaderCallback,
    /// on the audio thread): first note -> end, then loop point -> end, forever. The jump back is just where the copy
    /// reads from, the way loop points work in FMOD Studio / Wwise. (Until 2026-12-21 two AudioSources took turns,
    /// each pass scheduled with PlayScheduled; in a busy editor the new pass could come in late and skip a note.)
    /// Positions skip the MP3's encoder silence (see MusicCatalog.Entry.LeadSamples), so the song also starts right
    /// on its first note. A song with no loop point (N/A) plays once, then silence.
    ///
    /// SOUND TEST (Single Player > Sound Test, see <see cref="SoundTest"/>): <see cref="Pause"/> / <see cref="Resume"/>
    /// (resume re-schedules from the paused sample, loops intact), <see cref="TryGetProgress"/>, and
    /// <see cref="HoldThroughMenus"/> - a song picked there keeps playing through menu scene loads until something
    /// else plays or stops music.
    ///
    /// Clips are loaded when needed (their imports have Preload Audio Data off and must be Decompress On Load), copied
    /// into a 16-bit buffer the stream reads from, and the clip's own audio unloaded again. Songs coming up are
    /// unpacked early (the map's song during the flyover) so starting them never hitches; the buffer is dropped once
    /// the song stops, unless still wanted.
    /// </summary>
    public class MusicPlayer : MonoBehaviour
    {
        private const string TitleScene = "TitleScreen";
        private const string SplashScene = "SplashScreen";
        private const string MatchScene = "Core";
        private const string CreditsScene = "Credits";
        private const string HowToPlayScene = "HowToPlay";
        private const string RoundResultsScene = "RoundResults";
        private const string MapSelectScene = "MapSelect"; // 2026-12-27: before every round (MapSelectController)
        private const string FinalScoreScene = "FinalScore";
        private const string FinalResultsScene = "FinalResults"; // 2026-12-11: the game's end (FinalResultsController)

        private const float DefaultFadeOut = 0.6f;

        private static MusicPlayer s_Instance;

        /// <summary>The song playing (or about to), or null for silence.</summary>
        public static string CurrentId => s_Instance != null ? s_Instance.m_CurrentId : null;

        private readonly List<Voice> m_Voices = new List<Voice>();
        private readonly Stack<AudioSource> m_FreeSources = new Stack<AudioSource>();
        private readonly HashSet<AudioClip> m_Wanted = new HashSet<AudioClip>();
        private string m_CurrentId;
        private bool m_InMatch;
        private string m_PreloadedMapTrack;
        private bool m_PreloadedRoundLost;
        private bool m_Held;

        // ----- public API -----

        /// <summary>
        /// Plays a song (from the start), fading out whatever was playing. Already playing it: nothing changes.
        /// <paramref name="alwaysLoop"/> (2026-11-25, Practice Challenges' Change Music): a song that normally plays once
        /// (the title song, Credits) loops anyway, back to 0 s; songs with their own loop point keep it.
        /// </summary>
        public static void Play(string id, float fadeOutOthers = DefaultFadeOut, bool alwaysLoop = false)
        {
            if (s_Instance != null) s_Instance.m_Held = false;
            if (string.IsNullOrEmpty(id))
            {
                Stop(fadeOutOthers);
                return;
            }
            Instance.PlayInternal(id, fadeOutOthers, alwaysLoop);
        }

        /// <summary>Fades the music out (0 = cut).</summary>
        public static void Stop(float fadeSeconds = DefaultFadeOut)
        {
            if (s_Instance == null) return;
            s_Instance.m_Held = false;
            s_Instance.m_CurrentId = null;
            foreach (Voice voice in s_Instance.m_Voices) voice.FadeOut(fadeSeconds);
        }

        /// <summary>True while the current song is playing (not paused, not fading out, not finished).</summary>
        public static bool IsPlaying
        {
            get
            {
                Voice voice = s_Instance != null ? s_Instance.CurrentVoice() : null;
                return voice != null && !voice.Paused;
            }
        }

        /// <summary>True while the current song is paused (see <see cref="Pause"/>).</summary>
        public static bool IsPaused
        {
            get
            {
                Voice voice = s_Instance != null ? s_Instance.CurrentVoice() : null;
                return voice != null && voice.Paused;
            }
        }

        /// <summary>Pauses the current song where it is (Sound Test). <see cref="Resume"/> carries on from there, gapless loops and all.</summary>
        public static void Pause() => s_Instance?.CurrentVoice()?.Pause();

        public static void Resume() => s_Instance?.CurrentVoice()?.Resume();

        /// <summary>The current song's position and length, in seconds of music. False if nothing is playing (or it's still loading).</summary>
        public static bool TryGetProgress(out float seconds, out float length)
        {
            seconds = length = 0f;
            Voice voice = s_Instance != null ? s_Instance.CurrentVoice() : null;
            return voice != null && voice.TryGetProgress(out seconds, out length);
        }

        /// <summary>
        /// Keeps the current song going through menu screens (the menu rule in OnSceneLoaded leaves it alone) until
        /// something plays or stops music - set by the Sound Test when the player leaves it with a song playing.
        /// </summary>
        public static void HoldThroughMenus()
        {
            if (s_Instance != null && s_Instance.CurrentVoice() != null) s_Instance.m_Held = true;
        }

        /// <summary>Whatever the menus normally play (<see cref="MusicTracks.Menu"/>; silence until it's written).</summary>
        public static void PlayMenuMusic(float fadeOutOthers = DefaultFadeOut)
        {
            if (!string.IsNullOrEmpty(MusicTracks.Menu)) Play(MusicTracks.Menu, fadeOutOthers);
            else Stop(fadeOutOthers);
        }

        // ----- Practice Challenges: the player's own pick (Esc > Change Music, 2026-11-25) -----

        private const string PracticeChoiceKey = "PracticeChallengeMusic";
        private static string s_PracticeChoice;   // null = not loaded yet

        /// <summary>
        /// The song Practice Challenges play: the player's pick from Esc > Change Music (kept between sessions, in
        /// PlayerPrefs), or <see cref="MusicTracks.PracticeChallenge"/> if they haven't picked one. null = No Music.
        /// </summary>
        public static string PracticeChallengeTrack
        {
            get
            {
                if (s_PracticeChoice == null)
                {
                    try { s_PracticeChoice = PlayerPrefs.GetString(PracticeChoiceKey, MusicTracks.PracticeChallenge); }
                    catch (System.Exception) { s_PracticeChoice = MusicTracks.PracticeChallenge; }
                    // A pick whose song has since gone (renamed / removed) falls back to the default.
                    if (s_PracticeChoice.Length > 0 && MusicCatalog.Get(s_PracticeChoice) == null) s_PracticeChoice = MusicTracks.PracticeChallenge;
                }
                return s_PracticeChoice.Length == 0 ? null : s_PracticeChoice;
            }
        }

        /// <summary>
        /// Picks the Practice Challenges song (null or empty = No Music), remembers it, and - in a practice challenge -
        /// switches to it straight away.
        /// </summary>
        public static void ChoosePracticeChallengeTrack(string id)
        {
            s_PracticeChoice = id ?? "";
            try { PlayerPrefs.SetString(PracticeChoiceKey, s_PracticeChoice); PlayerPrefs.Save(); }
            catch (System.Exception) { }

            if (!(PracticeMode.IsActive && PracticeMode.IsChallenge)) return;
            string track = PracticeChallengeTrack;
            if (track == null) Stop(0.6f);
            else if (!Same(CurrentId, track)) Play(track, 0.6f, alwaysLoop: true);
        }

        /// <summary>Loads a song now so it can start later without a hitch. Kept loaded until the next scene load.</summary>
        public static void Preload(string id)
        {
            MusicCatalog.Entry entry = MusicCatalog.Get(id);
            if (entry == null || entry.clip == null) return;
            Instance.m_Wanted.Add(entry.clip);
            Instance.TryGetPcm(entry.clip, out _); // unpacked now, so starting it later doesn't hitch
        }

        // ----- scene rules -----

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_Instance = null;
            s_PracticeChoice = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Hook()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return; // e.g. Esc > Settings screens loaded over the game

            MusicPlayer player = Instance;
            player.ForgetWanted();
            player.m_InMatch = scene.name == MatchScene;
            player.m_PreloadedMapTrack = null;
            player.m_PreloadedRoundLost = false;

            switch (scene.name)
            {
                case TitleScene:
                    Play(MusicTracks.Title, 0.3f);
                    break;
                case SplashScene:
                    break;
                case MapSelectScene:
                    break; // the last screen's song carries on: the lobby's before round 1, Round Results' after that
                case MatchScene:
                    Stop(0.75f);
                    Preload(MusicTracks.Flyover);
                    break;
                case RoundResultsScene:
                    Play(MusicTracks.RoundWon, 0.3f);
                    break;
                case FinalScoreScene:
                    Play(MusicTracks.RoundLost, 1f);
                    break;
                case FinalResultsScene:
                    if (!Same(CurrentId, MusicTracks.GameWon)) Play(MusicTracks.GameWon, 1f); // already on from the round's end, usually
                    break;
                case CreditsScene:
                    Play(MusicTracks.Credits, 0.5f); // CreditsController follows this song's position
                    break;
                case HowToPlayScene:
                    Play(MusicTracks.HowToPlay, 0.5f);
                    break;
                default: // a menu
                    if (player.m_Held && player.CurrentVoice() != null) break; // a Sound Test pick keeps playing
                    if (!string.IsNullOrEmpty(MusicTracks.Menu)) Play(MusicTracks.Menu);
                    else if (!Same(CurrentId, MusicTracks.Title)) Stop(1f);
                    break;
            }
        }

        /// <summary>In the Core scene: the song for the round's current phase.</summary>
        private void FollowMatch()
        {
            RoundTimer round = RoundTimer.Instance;
            if (round == null || !round.IsSpawned) return;

            string mapTrack = MapTrack(out bool mapKnown);
            if (mapKnown && mapTrack != m_PreloadedMapTrack)
            {
                m_PreloadedMapTrack = mapTrack;
                if (mapTrack != null) Preload(mapTrack);
            }

            switch (round.Phase)
            {
                case RoundTimer.RoundPhase.Intro:
                    if (!Same(m_CurrentId, MusicTracks.Flyover)) Play(MusicTracks.Flyover, 0.5f);
                    break;
                case RoundTimer.RoundPhase.Countdown:
                    if (m_CurrentId != null) Stop(0.4f);
                    break;
                case RoundTimer.RoundPhase.Playing:
                    if (!mapKnown) break; // map still being built - decide once it's there
                    if (!Same(m_CurrentId, mapTrack))
                    {
                        // Practice Challenges: any pick loops, even the title song / Credits (2026-11-25).
                        if (mapTrack != null) Play(mapTrack, 0.4f, alwaysLoop: PracticeMode.IsActive && PracticeMode.IsChallenge);
                        else if (m_CurrentId != null) Stop(0.8f);
                    }
                    break;
                case RoundTimer.RoundPhase.Ended:
                case RoundTimer.RoundPhase.GameOver:
                    if (!round.TargetReached && !string.IsNullOrEmpty(MusicTracks.RoundLost))
                    {
                        if (!Same(m_CurrentId, MusicTracks.RoundLost)) Play(MusicTracks.RoundLost, 0.5f);
                    }
                    else if (round.Phase == RoundTimer.RoundPhase.GameOver && !string.IsNullOrEmpty(MusicTracks.GameWon))
                    {
                        // Won the last of the Max Rounds: the Game Results screen still gets its song (2026-11-22) - the same
                        // Parkour Part Ways as a missed target (MusicTracks.GameWon).
                        if (!Same(m_CurrentId, MusicTracks.GameWon)) Play(MusicTracks.GameWon, 0.5f);
                    }
                    else if (m_CurrentId != null) Stop(1.5f);
                    break;
                default: // Tallying
                    if (m_CurrentId != null) Stop(1.5f);
                    if (!m_PreloadedRoundLost && !string.IsNullOrEmpty(MusicTracks.RoundLost))
                    {
                        m_PreloadedRoundLost = true; // ready for the moment the result is in
                        Preload(MusicTracks.RoundLost);
                    }
                    break;
            }
        }

        private static bool Same(string a, string b) => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);

        private static string MapTrack(out bool known)
        {
            if (PracticeMode.IsActive && PracticeMode.IsChallenge)
            {
                known = true;
                return PracticeChallengeTrack; // the player's Change Music pick (2026-11-25), Preliminary Parkour by default
            }
            string mapId = MusicTracks.MapIdOf(MatchLayout.Current);
            known = !string.IsNullOrEmpty(mapId);
            return known ? MusicTracks.ForMap(mapId) : null;
        }

        // ----- the player -----

        private static MusicPlayer Instance
        {
            get
            {
                if (s_Instance == null)
                {
                    var go = new GameObject("Music");
                    DontDestroyOnLoad(go);
                    s_Instance = go.AddComponent<MusicPlayer>();
                }
                return s_Instance;
            }
        }

        private void OnEnable() => AudioVolumeService.OnVolumesChanged += ApplyVolumes;
        private void OnDisable() => AudioVolumeService.OnVolumesChanged -= ApplyVolumes;

        private void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
        }

        /// <summary>The voice playing the current song (not fading out or finished), or null.</summary>
        private Voice CurrentVoice()
        {
            if (m_CurrentId == null) return null;
            for (int i = m_Voices.Count - 1; i >= 0; i--)
            {
                Voice voice = m_Voices[i];
                if (!voice.Done && !voice.FadingOut && Same(voice.Entry.id, m_CurrentId)) return voice;
            }
            return null;
        }

        private void PlayInternal(string id, float fadeOutOthers, bool alwaysLoop = false)
        {
            MusicCatalog.Entry entry = MusicCatalog.Get(id);
            if (entry == null || entry.clip == null)
            {
                if (MusicCatalog.Load() != null) Debug.LogWarning($"[Music] No song called \"{id}\" in Assets/Core/Audio/Music.");
                Stop(fadeOutOthers);
                return;
            }

            if (Same(m_CurrentId, entry.id))
            {
                foreach (Voice voice in m_Voices)
                {
                    if (voice.Entry == entry && !voice.FadingOut) return; // already on
                }
            }

            foreach (Voice voice in m_Voices) voice.FadeOut(fadeOutOthers);
            m_CurrentId = entry.id;
            m_Voices.Add(new Voice(this, entry, alwaysLoop));
        }

        private void Update()
        {
            if (m_InMatch) FollowMatch();

            float volume = AudioVolumeService.GetMultiplier(AudioCategory.Music);
            double now = AudioSettings.dspTime;
            for (int i = m_Voices.Count - 1; i >= 0; i--)
            {
                Voice voice = m_Voices[i];
                voice.Tick(now, Time.unscaledDeltaTime, volume);
                if (voice.Done)
                {
                    voice.Release();
                    m_Voices.RemoveAt(i);
                    UnloadIfUnused(voice.Entry.clip);
                }
            }
        }

        private void ApplyVolumes()
        {
            float volume = AudioVolumeService.GetMultiplier(AudioCategory.Music);
            foreach (Voice voice in m_Voices) voice.ApplyVolume(volume);
        }

        private void ForgetWanted()
        {
            var old = new List<AudioClip>(m_Wanted);
            m_Wanted.Clear();
            foreach (AudioClip clip in old) UnloadIfUnused(clip);
        }

        private void UnloadIfUnused(AudioClip clip)
        {
            if (clip == null || m_Wanted.Contains(clip)) return;
            foreach (Voice voice in m_Voices)
            {
                if (voice.Entry.clip == clip) return;
            }
            m_Pcm.Remove(clip);
            if (clip.loadState == AudioDataLoadState.Loaded) clip.UnloadAudioData();
        }

        // ----- the songs' audio, unpacked (2026-12-21) -----

        /// <summary>A song's whole audio as 16-bit samples, interleaved by channel. Read by the audio thread; never changed once made.</summary>
        private sealed class Pcm
        {
            public short[] Data;
            public int Channels;
            public int Rate;
            public int Frames;
        }

        // Each song's unpacked audio while it's playing or wanted (preloaded). The clip's own copy is unloaded once this
        // is made - this is what plays.
        private readonly Dictionary<AudioClip, Pcm> m_Pcm = new Dictionary<AudioClip, Pcm>();

        /// <summary>
        /// The song's audio, unpacked from its clip the first time (the clip is loaded for it, copied, and unloaded again).
        /// False while the clip is still loading; true with null if it can't be read.
        /// </summary>
        private bool TryGetPcm(AudioClip clip, out Pcm pcm)
        {
            pcm = null;
            if (clip == null) return true;
            if (m_Pcm.TryGetValue(clip, out pcm)) return true;
            if (clip.loadState == AudioDataLoadState.Failed) return true;
            if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
            if (clip.loadState == AudioDataLoadState.Loading) return false;
            if (clip.loadState != AudioDataLoadState.Loaded) return true;

            pcm = Unpack(clip);
            if (pcm == null)
            {
                Debug.LogWarning($"[Music] Couldn't read the audio of \"{clip.name}\" - its import needs Load Type: Decompress On Load.");
                return true;
            }
            m_Pcm[clip] = pcm;
            clip.UnloadAudioData();
            return true;
        }

        private const int UnpackChunkFrames = 65536;

        private static Pcm Unpack(AudioClip clip)
        {
            int channels = Mathf.Max(1, clip.channels);
            int frames = clip.samples;
            if (frames <= 0) return null;
            var pcm = new Pcm
            {
                Channels = channels,
                Rate = Mathf.Max(1, clip.frequency),
                Frames = frames,
                Data = new short[frames * channels]
            };

            float[] chunk = new float[UnpackChunkFrames * channels];
            short[] data = pcm.Data;
            for (int frame = 0; frame < frames; frame += UnpackChunkFrames)
            {
                int count = Mathf.Min(UnpackChunkFrames, frames - frame);
                if (count < UnpackChunkFrames) chunk = new float[count * channels]; // the last, shorter piece
                if (!clip.GetData(chunk, frame)) return null;
                int at = frame * channels;
                int length = count * channels;
                for (int i = 0; i < length; i++)
                {
                    int v = (int)(chunk[i] * 32767f + (chunk[i] >= 0f ? 0.5f : -0.5f));
                    data[at + i] = (short)(v > 32767 ? 32767 : v < -32768 ? -32768 : v);
                }
            }
            return pcm;
        }

        private AudioSource TakeSource()
        {
            AudioSource source = m_FreeSources.Count > 0 ? m_FreeSources.Pop() : null;
            if (source == null)
            {
                var go = new GameObject("Music Source");
                go.transform.SetParent(transform, false);
                source = go.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0f;
                source.priority = 0;
                source.bypassReverbZones = true;
                source.ignoreListenerPause = true;
            }
            source.loop = false;
            return source;
        }

        private void GiveBack(AudioSource source)
        {
            if (source == null) return;
            source.Stop();
            source.clip = null;
            source.loop = false;
            m_FreeSources.Push(source);
        }

        /// <summary>
        /// One song playing: ONE AudioSource, never restarted, whose clip is a stream this voice writes itself
        /// (AudioClip.Create with a PCMReaderCallback). The audio system asks for the next block of audio as it needs
        /// it, on its own thread, and gets the song from its first note to the end of the music, then from the loop
        /// point to the end again, forever - the jump back is just where the copying reads from, so there's no second
        /// sound to start on time and nothing at the seam that a busy frame (or a full set of voices) can delay.
        /// Also its fade and pause.
        /// </summary>
        private sealed class Voice
        {
            public readonly MusicCatalog.Entry Entry;
            private readonly MusicPlayer m_Owner;
            private readonly bool m_AlwaysLoop;

            private Pcm m_Pcm;
            private AudioSource m_Source;
            private AudioClip m_Stream;

            private bool m_Prepared;        // audio unpacked, sample positions worked out
            private bool m_Started;         // the source is playing the stream
            private bool m_Loops;
            private int m_Lead;             // first frame of the music (after the MP3's encoder silence)
            private int m_LoopStart;        // where the loop jumps back to (frame)
            private int m_LoopEnd;          // end of the music (frame)
            private int m_IntroLength;      // frames from the first note to the end, the first time through
            private int m_PassLength;       // frames in one loop (loop point to the end)

            // Frames handed to the audio system so far (the stream's position). Written by the audio thread.
            private volatile int m_ReadFrames;

            private float m_Fade = 1f;
            private float m_FadeSpeed;      // per second, while fading out

            public bool FadingOut => m_FadeSpeed > 0f;
            public bool Paused { get; private set; }
            public bool Done { get; private set; }

            public Voice(MusicPlayer owner, MusicCatalog.Entry entry, bool alwaysLoop = false)
            {
                m_Owner = owner;
                Entry = entry;
                m_AlwaysLoop = alwaysLoop;
            }

            public void FadeOut(float seconds)
            {
                if (Done) return;
                if (seconds <= 0f || !m_Started || Paused)
                {
                    Done = true;
                    StopSource();
                    return;
                }
                m_FadeSpeed = Mathf.Max(m_FadeSpeed, 1f / seconds);
            }

            public void Pause()
            {
                if (Done || Paused) return;
                Paused = true;
                if (m_Started && m_Source != null) m_Source.Pause();
            }

            public void Resume()
            {
                if (Done || !Paused) return;
                Paused = false;
                if (m_Started && m_Source != null) m_Source.UnPause(); // carries on from the very sample it stopped at
            }

            /// <summary>Where the song is, in seconds of music, and how long the music is.</summary>
            public bool TryGetProgress(out float seconds, out float length)
            {
                seconds = length = 0f;
                if (!m_Prepared) return false;
                int heard = m_Started && m_Source != null ? m_Source.timeSamples : 0; // the stream's position = frames played
                seconds = Mathf.Max(0f, (FrameAt(heard) - m_Lead) / (float)m_Pcm.Rate);
                length = (m_LoopEnd - m_Lead) / (float)m_Pcm.Rate;
                return true;
            }

            public void ApplyVolume(float volume)
            {
                if (m_Source != null) m_Source.volume = volume * m_Fade;
            }

            public void Tick(double now, float deltaTime, float volume)
            {
                if (Done) return;

                if (!m_Prepared)
                {
                    if (Entry.clip == null)
                    {
                        Done = true;
                        return;
                    }
                    if (!m_Owner.TryGetPcm(Entry.clip, out Pcm pcm)) return; // still loading
                    if (pcm == null)
                    {
                        Done = true;
                        return;
                    }
                    Prepare(pcm);
                }

                if (Paused) return;
                if (!m_Started) Begin(volume);

                if (m_FadeSpeed > 0f)
                {
                    m_Fade -= m_FadeSpeed * deltaTime;
                    if (m_Fade <= 0f)
                    {
                        Done = true;
                        StopSource();
                        return;
                    }
                }
                ApplyVolume(volume);

                // A song that plays once: over when the end of the music has been heard.
                if (!m_Loops && m_Source != null && m_Source.timeSamples >= m_IntroLength)
                {
                    Done = true;
                    StopSource();
                }
            }

            private void Prepare(Pcm pcm)
            {
                AudioClip clip = Entry.clip;
                m_Prepared = true;
                m_Pcm = pcm;
                int rate = pcm.Rate;
                m_Lead = Mathf.Clamp(Entry.LeadSamples(clip), 0, pcm.Frames - 1);
                m_LoopEnd = Mathf.Clamp(m_Lead + Entry.MusicSamples(clip), m_Lead + 1, pcm.Frames);
                m_LoopStart = Mathf.Clamp(m_Lead + Mathf.RoundToInt(Entry.loopStartSeconds * rate), m_Lead, m_LoopEnd - 1);
                m_Loops = Entry.loops;
                if (!m_Loops && m_AlwaysLoop)
                {
                    // A play-once song asked to loop: the whole song, back to its first note (0 s).
                    m_Loops = true;
                    m_LoopStart = m_Lead;
                }
                if (m_Loops && (m_LoopEnd - m_LoopStart) < rate / 4)
                {
                    Debug.LogWarning($"[Music] \"{Entry.id}\" loops in under 0.25 s - playing it once instead.");
                    m_Loops = false;
                }
                m_IntroLength = m_LoopEnd - m_Lead;
                m_PassLength = Mathf.Max(1, m_LoopEnd - m_LoopStart);
            }

            /// <summary>Starts the stream: a clip with no audio of its own that's ReadAudio-filled as it plays.</summary>
            private void Begin(float volume)
            {
                m_Started = true;
                m_ReadFrames = 0;
                // The stream's length only matters as a limit: 4 hours, then it would start the song over.
                long length = (long)m_Pcm.Rate * 60 * 60 * 4;
                length = System.Math.Min(length, int.MaxValue / (2L * m_Pcm.Channels));
                m_Stream = AudioClip.Create(Entry.id + " (music)", (int)length, m_Pcm.Channels, m_Pcm.Rate, true, ReadAudio, SetPosition);
                m_Source = m_Owner.TakeSource();
                m_Source.clip = m_Stream;
                m_Source.loop = true;
                ApplyVolume(volume);
                m_Source.Play();
            }

            /// <summary>
            /// The frame of the song at <paramref name="streamFrame"/> frames into the stream: the first note to the end,
            /// then (looping) the loop point to the end over and over; a song that plays once stays at its end.
            /// </summary>
            private int FrameAt(int streamFrame)
            {
                if (streamFrame < m_IntroLength) return m_Lead + streamFrame;
                if (!m_Loops) return m_LoopEnd;
                return m_LoopStart + (streamFrame - m_IntroLength) % m_PassLength;
            }

            // The audio thread: Unity says where in the stream it's reading from (when it starts, mainly).
            private void SetPosition(int position) => m_ReadFrames = position;

            // The audio thread: fill the next block of the stream. No Unity API in here - just copying.
            private void ReadAudio(float[] output)
            {
                Pcm pcm = m_Pcm;
                int channels = pcm.Channels;
                int frames = output.Length / channels;
                short[] data = pcm.Data;
                int n = m_ReadFrames;
                int written = 0;
                const float Scale = 1f / 32768f;
                while (written < frames)
                {
                    int from, run;
                    if (n < m_IntroLength)
                    {
                        from = m_Lead + n;
                        run = m_IntroLength - n;
                    }
                    else if (m_Loops)
                    {
                        int into = (n - m_IntroLength) % m_PassLength;
                        from = m_LoopStart + into;
                        run = m_PassLength - into;
                    }
                    else
                    {
                        // Played once and finished: silence.
                        System.Array.Clear(output, written * channels, (frames - written) * channels);
                        n += frames - written;
                        break;
                    }
                    if (run > frames - written) run = frames - written;
                    int src = from * channels;
                    int dst = written * channels;
                    int count = run * channels;
                    for (int i = 0; i < count; i++) output[dst + i] = data[src + i] * Scale;
                    written += run;
                    n += run;
                }
                m_ReadFrames = n;
            }

            private void StopSource()
            {
                if (m_Source != null) m_Source.Stop();
            }

            public void Release()
            {
                m_Owner.GiveBack(m_Source);
                m_Source = null;
                if (m_Stream != null)
                {
                    UnityEngine.Object.Destroy(m_Stream);
                    m_Stream = null;
                }
            }
        }
    }
}
