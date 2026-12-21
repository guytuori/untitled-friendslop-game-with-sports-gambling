using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The announcer saying several voice clips one after the other (2026-12-20) - "round_winner_is" then "player03", or
    /// "game_winner_is" then the winner's number - on a 2D AudioSource on <c>host</c>, at the Voice volume. Clips come
    /// from <see cref="VoiceCatalog"/> by file name; a missing one is skipped. The imports don't preload their audio data,
    /// so each clip is loaded first (all of them before the first one plays, so there's no gap between them).
    /// </summary>
    public static class AnnouncerLines
    {
        /// <summary>Plays the clips in order after <paramref name="delay"/> seconds. <paramref name="onClipStarted"/> gets each one's index as it starts.</summary>
        public static Coroutine Play(MonoBehaviour host, float delay, IList<string> clipIds, Action<int> onClipStarted = null)
        {
            if (host == null || clipIds == null || clipIds.Count == 0) return null;
            return host.StartCoroutine(Run(host, delay, clipIds, onClipStarted));
        }

        /// <summary>The length of the named clip in seconds (0 if there's no such clip).</summary>
        public static float LengthOf(string clipId)
        {
            AudioClip clip = VoiceCatalog.Get(clipId);
            return clip != null ? clip.length : 0f;
        }

        private static IEnumerator Run(MonoBehaviour host, float delay, IList<string> clipIds, Action<int> onClipStarted)
        {
            var clips = new List<AudioClip>();
            foreach (string id in clipIds)
            {
                AudioClip clip = VoiceCatalog.Get(id);
                if (clip == null) Debug.LogWarning($"[Voice] No voice clip called '{id}' - skipped.");
                clips.Add(clip);
                if (clip != null && clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
            }

            float start = Time.unscaledTime + delay;
            while (Time.unscaledTime < start) yield return null;
            foreach (AudioClip clip in clips)
            {
                float giveUp = Time.unscaledTime + 3f;
                while (clip != null && clip.loadState == AudioDataLoadState.Loading && Time.unscaledTime < giveUp) yield return null;
            }
            if (host == null) yield break;

            var source = host.gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.ignoreListenerPause = true;

            for (int i = 0; i < clips.Count; i++)
            {
                AudioClip clip = clips[i];
                if (clip == null || clip.loadState != AudioDataLoadState.Loaded) continue;
                if (source == null) yield break;
                source.volume = AudioVolumeService.GetMultiplier(AudioCategory.Voice);
                source.clip = clip;
                source.Play();
                onClipStarted?.Invoke(i);
                float ends = Time.unscaledTime + clip.length;
                while (Time.unscaledTime < ends && source != null) yield return null;
            }
            if (source != null) UnityEngine.Object.Destroy(source, 0.1f);
        }
    }
}
