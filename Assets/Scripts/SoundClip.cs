// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TiltBrush
{
    [System.Serializable]
    public class SoundClip
    {
        private const int kMaxWaveformFramesPerColumn = 4096;

        /// The controller is used as a handle for controlling the clip - clips stay instantiated as
        /// long as there are controllers in existence that reference them. For this reason it is
        /// important to Dispose() of controllers once they are no longer needed.
        ///
        /// Properties of sound clips that can change (playing state, volume, scrub position) are all accessed
        /// through the Controller - properties of clips that are unchanging are accessed through the
        /// SoundClip.
        public class SoundClipController : IDisposable
        {
            private Action m_OnSoundClipInitialized;
            private SoundClip m_SoundClip;
            private readonly SoundClipWidget m_Widget;
            private bool m_SoundClipInitialized;
            private bool m_Playing = true;
            private bool m_CueEnabled = true;
            private float m_Volume = 1f;
            private bool m_Loop = true;
            private float m_SpatialBlend;
            private float m_Time;
            private float? m_Position;
            private float m_MinDistance = 1f;
            private float m_MaxDistance = 500f;
            private float m_DistanceScale = 1f;
            // While loading or offscreen the controller owns the playhead.
            // During active playback the audio source owns it.
            private bool m_CanvasSuspended;

            public AudioSource m_SoundClipAudioSource;
            public string Error { get; private set; }
            public bool IsLoading => m_SoundClip != null && !Initialized && Error == null;

            public bool Initialized => m_SoundClipInitialized && m_SoundClipAudioSource != null &&
                m_SoundClipAudioSource.clip != null;

            /// Clips do not start playing immediately; this event is triggered when the clip is ready.
            /// However, as several controllers may point at the same clip, if a controller is made to
            /// point at an already playing clip, when a user adds a value to OnSoundClipInitialized, the event
            /// will be made to trigger immediately. The event is always cleared after triggering so this
            /// will not cause OnSoundClipInitialized functions to be called more than once.
            public event Action OnSoundClipInitialized
            {
                add
                {
                    m_OnSoundClipInitialized += value;
                    if (m_SoundClipInitialized)
                    {
                        OnInitialization();
                    }
                }
                remove { m_OnSoundClipInitialized -= value; }
            }

            // Completing a one-shot cue does not disarm it for the next loop.
            // Ordinary sound widgets retain their actual transport state.
            internal bool PlaybackRequested => m_Widget != null && m_Widget.IsAnimationCue ? m_CueEnabled : Playing;

            public bool Playing
            {
                get => Initialized && !m_CanvasSuspended ? m_SoundClipAudioSource.isPlaying : m_Playing;
                set
                {
                    bool changed = Playing != value || (m_CueEnabled != value && m_Widget != null && m_Widget.IsAnimationCue);
                    m_CueEnabled = value;
                    m_Playing = value;
                    if (!changed || !Initialized) return;
                    if (!m_CanvasSuspended) SetSourcePlaying(value);
                    m_Widget.NotifyAudioSettingChanged();
                }
            }

            private void SetSourcePlaying(bool playing)
            {
                if (playing) m_SoundClipAudioSource.Play();
                else m_SoundClipAudioSource.Pause();
            }

            public float Volume
            {
                get => Initialized
                    ? (m_SoundClipAudioSource.mute ? 0f : m_SoundClipAudioSource.volume)
                    : m_Volume;
                set
                {
                    float before = Volume;
                    m_Volume = value <= 0.005f ? 0f : Mathf.Clamp01(value);
                    if (!Initialized) return;
                    m_SoundClipAudioSource.volume = m_Volume;
                    m_SoundClipAudioSource.mute = m_Volume == 0f;
                    if (Volume != before) m_Widget.NotifyAudioSettingChanged(continuous: true);
                }
            }

            public float Position
            {
                get => Initialized && Length > 0f ? Time / Length : m_Position ?? 0f;
                set
                {
                    m_Position = Mathf.Clamp01(value);
                    if (Initialized) Time = Length * m_Position.Value;
                }
            }

            public float Time
            {
                get
                {
                    if (!Initialized || m_CanvasSuspended) return m_Time;
                    // After reactivating a paused canvas Unity can report time == 0 even
                    // though the source retains the correct start sample for its next Play.
                    return m_SoundClipAudioSource.isPlaying
                        ? m_SoundClipAudioSource.time
                        : (float)m_SoundClipAudioSource.timeSamples / m_SoundClipAudioSource.clip.frequency;
                }
                set
                {
                    m_Time = Mathf.Max(0f, value);
                    m_Position = null;
                    if (!Initialized) return;
                    m_Time = Mathf.Min(m_Time, Length);
                    if (!m_CanvasSuspended) m_SoundClipAudioSource.time = m_Time;
                }
            }

            public float Length => Initialized ? m_SoundClipAudioSource.clip.length : 0f;

            public bool Loop
            {
                get => Initialized ? m_SoundClipAudioSource.loop : m_Loop;
                set
                {
                    m_Loop = value;
                    if (!Initialized || Loop == value) return;
                    m_SoundClipAudioSource.loop = value;
                    m_Widget.NotifyAudioSettingChanged();
                }
            }

            /// 0 = 2D (flat), 1 = fully 3D spatial
            public float SpatialBlend
            {
                get => Initialized ? m_SoundClipAudioSource.spatialBlend : m_SpatialBlend;
                set
                {
                    m_SpatialBlend = Mathf.Clamp01(value);
                    if (!Initialized || SpatialBlend == m_SpatialBlend) return;
                    m_SoundClipAudioSource.spatialBlend = m_SpatialBlend;
                    m_Widget.NotifyAudioSettingChanged();
                }
            }

            /// Authored min distance in scene/canvas space.
            public float MinDistance
            {
                get => m_MinDistance;
                set
                {
                    bool changed = m_MinDistance != value;
                    m_MinDistance = value;
                    ApplyDistanceScale(m_DistanceScale);
                    if (changed) m_Widget.NotifyAudioSettingChanged(continuous: true);
                }
            }

            /// Authored max distance in scene/canvas space.
            public float MaxDistance
            {
                get => m_MaxDistance;
                set
                {
                    bool changed = m_MaxDistance != value;
                    m_MaxDistance = value;
                    ApplyDistanceScale(m_DistanceScale);
                    if (changed) m_Widget.NotifyAudioSettingChanged(continuous: true);
                }
            }

            /// Update the scene/canvas scale factor used to convert authored distances
            /// to world-space AudioSource distances.
            public void ApplyDistanceScale(float scale)
            {
                m_DistanceScale = scale;
                if (m_SoundClipInitialized)
                {
                    m_SoundClipAudioSource.minDistance = m_MinDistance * scale;
                    m_SoundClipAudioSource.maxDistance = m_MaxDistance * scale;
                }
            }

            public SoundClipController(SoundClip soundClip, SoundClipWidget widget)
            {
                m_SoundClip = soundClip;
                m_Widget = widget;
                m_SoundClipAudioSource = widget.gameObject.GetComponent<AudioSource>();
                if (m_SoundClipAudioSource != null)
                {
                    m_SoundClipInitialized = m_SoundClipAudioSource.clip != null;
                }
            }

            // Called on entry to a timed hold. Do not mark the sketch dirty or
            // restart a clip the user explicitly paused.
            internal void TriggerAnimationCue(float elapsed)
            {
                if (m_Widget == null || !m_Widget.IsAnimationCue || !m_CueEnabled || m_CanvasSuspended) return;
                if (Initialized && Length > 0f && elapsed >= Length)
                {
                    if (!Loop)
                    {
                        m_Playing = false;
                        m_SoundClipAudioSource.Stop();
                        return;
                    }
                    elapsed %= Length;
                }
                m_Playing = true;
                Time = elapsed;
                if (Initialized && !m_SoundClipAudioSource.isPlaying) SetSourcePlaying(true);
            }

            internal void SuspendForCanvas()
            {
                if (m_CanvasSuspended) return;
                m_Playing = Playing;
                m_Time = Time;
                m_CanvasSuspended = true;
            }

            internal void ResumeForCanvas()
            {
                if (!m_CanvasSuspended) return;
                m_CanvasSuspended = false;
                if (!Initialized) return;
                // Restore transport without reporting another authored edit.
                Time = m_Time;
                if (m_SoundClipAudioSource.isPlaying != m_Playing) SetSourcePlaying(m_Playing);
            }

            public void Dispose()
            {
                if (m_SoundClip != null)
                {
                    m_SoundClip.OnControllerDisposed(this);
                    m_SoundClip = null;
                }
            }

            internal void ReportError(string error)
            {
                if (m_SoundClip == null || Error != null) return;
                Error = error;
                Debug.LogWarning($"[OB_SOUND_PLAYBACK_20261105] {error}");
                OutputWindowScript.Error("Sound playback failed", error);
            }

            internal void StartLoadedClip()
            {
                // Apply pending settings and notify the widget before starting audio.
                // An offscreen frame stays silent
                // until its canvas becomes visible.
                m_CanvasSuspended = true;
                m_SoundClipAudioSource.volume = m_Volume;
                m_SoundClipAudioSource.mute = m_Volume == 0f;
                m_SoundClipAudioSource.loop = m_Loop;
                m_SoundClipAudioSource.spatialBlend = m_SpatialBlend;
                m_SoundClipInitialized = true;
                ApplyDistanceScale(m_DistanceScale);
                Time = m_Position.HasValue ? Length * m_Position.Value : m_Time;
                OnInitialization();
                if (m_SoundClipAudioSource != null && m_SoundClipAudioSource.isActiveAndEnabled)
                    ResumeForCanvas();
            }

            public void OnInitialization()
            {
                m_SoundClipInitialized = true;
                m_OnSoundClipInitialized?.Invoke();
                m_OnSoundClipInitialized = null;
            }
        }

        public static SoundClip CreateDummySoundClip(string persistentPath = "", float aspect = 0f)
        {
            return new SoundClip(persistentPath, aspect);
        }

        private readonly HashSet<SoundClipController> m_Controllers = new();
        // Each cue has its own AudioSource and transport. Decode the shared file
        // once while its widgets are alive, including overlapping async loads.
        private Task<AudioClip> m_PlaybackLoad;

        /// Persistent path is relative to the Tilt Brush/Media Library/SoundClips directory, if it is a
        /// filename.
        public string PersistentPath { get; }
        public string AbsolutePath { get; }
        public string HumanName { get; }

        public Texture2D Thumbnail { get; private set; }

        public uint Width { get; private set; }

        public uint Height { get; private set; }

        public float Aspect { get; private set; }

        public bool IsInitialized { get; private set; }

        public string Error { get; private set; }

        public SoundClip(string filePath)
        {
            PersistentPath = filePath.Substring(App.SoundClipLibraryPath().Length + 1);
            HumanName = System.IO.Path.GetFileName(PersistentPath);
            AbsolutePath = filePath;
        }

        // Dummy SoundClip - this is used when a clip referenced in a sketch cannot be found.
        private SoundClip(string persistentPath, float aspect)
        {
            IsInitialized = false;
            Width = 160;
            Height = 90;
            // Preserve the saved reference for a future reload. Only the catalog
            // resolves library paths, so a placeholder has no playable path.
            Aspect = aspect > 0f && !float.IsInfinity(aspect) ? aspect : 16 / 9f;
            PersistentPath = persistentPath ?? "";
            AbsolutePath = "";
            HumanName = "";
        }

        /// Creates a controller for this sound clip. Controllers are Disposable and it is important
        /// to Dispose a controller after it is finished with. If disposal does not happen, then the
        /// clip decoder will keep decoding, using up memory and bandwidth. If the audio is turned on
        /// then the audio will continue. DISPOSE OF YOUR CONTROLLERS.
        public SoundClipController CreateController(SoundClipWidget widget,
            Action<SoundClipController> configure = null)
        {
            SoundClipController soundClipController = new SoundClipController(this, widget);
            m_Controllers.Add(soundClipController);
            // A cached/fast load may finish before StartCoroutine returns.
            configure?.Invoke(soundClipController);
            SoundClipCatalog.Instance.StartCoroutine(PrepareAudioPlayer(soundClipController));
            return soundClipController;
        }

        private void InitializeController(SoundClipController controller)
        {
            if (m_Controllers.Contains(controller))
            {
                controller.StartLoadedClip();
            }
        }

        private void OnControllerDisposed(SoundClipController soundClipController)
        {
            m_Controllers.Remove(soundClipController);
            if (soundClipController != null && soundClipController.m_SoundClipAudioSource != null)
            {
                AudioSource audioSource = soundClipController.m_SoundClipAudioSource;
                audioSource.Stop();
                audioSource.clip = null;
                soundClipController.m_SoundClipAudioSource = null;
            }
            ReleaseUnusedPlaybackClip();
        }

        private void ReleaseUnusedPlaybackClip()
        {
            // A pending load is released by the coroutine when it completes.
            if (m_PlaybackLoad == null || !m_PlaybackLoad.IsCompleted) return;
            foreach (var controller in m_Controllers)
                if (controller.Error == null && controller.m_SoundClipAudioSource != null) return;

            var load = m_PlaybackLoad;
            m_PlaybackLoad = null;
            if (load.Status == TaskStatus.RanToCompletion && load.Result != null)
                UnityEngine.Object.Destroy(load.Result);
        }

        async Task<AudioClip> LoadClip(string path)
        {
            AudioClip clip = null;
            AudioType audioType = path.ToLower() switch
            {
                var a when a.EndsWith(".wav") => AudioType.WAV,
                var a when a.EndsWith(".mp3") => AudioType.MPEG,
                var a when a.EndsWith(".ogg") => AudioType.OGGVORBIS,
                var a when a.EndsWith(".aiff") || a.EndsWith(".aif") => AudioType.AIFF,
                var a when a.EndsWith(".mod") => AudioType.MOD,
                var a when a.EndsWith(".it") => AudioType.IT,
                var a when a.EndsWith(".s3m") => AudioType.S3M,
                var a when a.EndsWith(".xm") => AudioType.XM,
                _ => throw new ArgumentOutOfRangeException(nameof(path), $"Unsupported audio type: {path}.")
            };

            string url = new Uri(path).AbsoluteUri;
            using (UnityWebRequest uwr = UnityWebRequestMultimedia.GetAudioClip(url, audioType))
            {
                _ = uwr.SendWebRequest();

                while (!uwr.isDone) await Task.Delay(5);
                if (uwr.result != UnityWebRequest.Result.Success)
                    throw new InvalidOperationException(uwr.error ?? "Audio decoding failed.");
                clip = DownloadHandlerAudioClip.GetContent(uwr);
            }
            return clip;
        }


        private string GetLoadError(Task<AudioClip> task)
        {
            string reason = task.IsCanceled ? "the load operation was canceled" :
                task.IsFaulted ? task.Exception.GetBaseException().Message :
                task.Result == null ? "the decoder returned no audio" : null;
            return reason == null ? null : $"Failed to load audio clip '{AbsolutePath}': {reason}";
        }

        private IEnumerator<Null> PrepareAudioPlayer(SoundClipController controller)
        {
            if (!m_Controllers.Contains(controller)) yield break;
            if (controller.m_SoundClipAudioSource == null)
            {
                controller.ReportError("Sound widget has no audio source.");
                yield break;
            }
            if (string.IsNullOrEmpty(AbsolutePath))
            {
                controller.ReportError("Sound clip has no file path.");
                yield break;
            }
            controller.m_SoundClipAudioSource.playOnAwake = false;
            var audioClipTask = m_PlaybackLoad ??= LoadClip(AbsolutePath);
            while (!audioClipTask.IsCompleted) yield return null;
            // Observe task failures even if the widget was deleted during loading.
            string error = GetLoadError(audioClipTask);
            // Allow the next widget to retry. An older waiter must not clear a
            // newer request that started after another waiter saw the failure.
            if (error != null && m_PlaybackLoad == audioClipTask) m_PlaybackLoad = null;
            if (!m_Controllers.Contains(controller) || controller.m_SoundClipAudioSource == null)
            {
                ReleaseUnusedPlaybackClip();
                yield break;
            }
            if (error != null)
            {
                // Playback failures belong to this instance, never the catalog source.
                controller.ReportError(error);
                yield break;
            }

            controller.m_SoundClipAudioSource.clip = audioClipTask.Result;
            Width = 128;
            Height = 128;
            Aspect = 1;
            InitializeController(controller);
        }

        public IEnumerator<Null> Initialize()
        {
            Error = null;
            IsInitialized = false;
            Width = 128;
            Height = 128;
            Aspect = 1;

            var audioClipTask = LoadClip(AbsolutePath);
            while (!audioClipTask.IsCompleted) yield return null;
            Error = GetLoadError(audioClipTask);
            if (Error != null) yield break;

            var clip = audioClipTask.Result;
            try
            {
                Thumbnail = GetWaveform(0.8f, Color.white, clip);
                IsInitialized = true;
            }
            catch (Exception error)
            {
                Error = $"Failed to create sound thumbnail for '{AbsolutePath}': {error.Message}";
            }
            finally
            {
                UnityEngine.Object.Destroy(clip);
            }
        }

        public void Dispose()
        {
            if (m_Controllers.Count > 0)
            {
                foreach (var controller in new List<SoundClipController>(m_Controllers))
                {
                    controller.Dispose();
                }
            }
            ReleaseThumbnail();
        }

        public void ReleaseThumbnail()
        {
            if (Thumbnail == null)
            {
                return;
            }

            UnityEngine.Object.Destroy(Thumbnail);
            Thumbnail = null;
        }

        public override string ToString()
        {
            return $"{HumanName}: {Width}x{Height} {Aspect}";
        }

        public Texture2D GetWaveform(float saturation, Color col, AudioClip audio = null, float aspect = 0)
        {
            int height = (int)Height;
            int width = aspect > 0 ? Mathf.RoundToInt(height * aspect) : (int)Width;
            if (audio == null)
            {
                foreach (var controller in m_Controllers)
                {
                    audio = controller.m_SoundClipAudioSource?.clip;
                    if (audio != null)
                    {
                        break;
                    }
                }
            }
            if (audio == null) return null;
            Texture2D tex = new Texture2D(width, height, TextureFormat.RGBA32, false);

            // Read a bounded, representative window for each output column. Short clips are
            // sampled in full; long clips avoid allocating or scanning every decoded sample.
            float[] waveform = new float[width];
            int totalFrames = audio.samples;
            int channels = Mathf.Max(audio.channels, 1);
            if (totalFrames > 0)
            {
                int maxBinFrames = Mathf.CeilToInt(totalFrames / (float)width);
                int sampleFrames = Mathf.Min(maxBinFrames, kMaxWaveformFramesPerColumn);
                float[] samples = new float[sampleFrames * channels];

                for (int x = 0; x < width; x++)
                {
                    int binStart = (int)((long)x * totalFrames / width);
                    int binEnd = (int)((long)(x + 1) * totalFrames / width);
                    int binFrames = binEnd - binStart;
                    if (binFrames == 0)
                    {
                        continue;
                    }
                    int framesToInspect = Mathf.Min(binFrames, sampleFrames);
                    int inspectionStart = binStart + (binFrames - framesToInspect) / 2;
                    int sampleOffset = Mathf.Min(inspectionStart, totalFrames - sampleFrames);

                    if (!audio.GetData(samples, sampleOffset))
                    {
                        continue;
                    }

                    float peak = 0f;
                    int valuesToInspect = framesToInspect * channels;
                    int firstValue = (inspectionStart - sampleOffset) * channels;
                    int endValue = firstValue + valuesToInspect;
                    for (int i = firstValue; i < endValue; i++)
                    {
                        float abs = Mathf.Abs(samples[i]);
                        if (abs > peak) peak = abs;
                    }
                    waveform[x] = peak;
                }
            }

            // Normalize so the loudest peak fills the available height
            float maxPeak = 0f;
            for (int x = 0; x < width; x++)
            {
                if (waveform[x] > maxPeak) maxPeak = waveform[x];
            }
            if (maxPeak > 0f)
            {
                for (int x = 0; x < width; x++)
                {
                    waveform[x] /= maxPeak;
                }
            }

            // Clear to transparent
            Color[] clear = new Color[width * height];
            tex.SetPixels(clear);

            // Draw centered waveform bars
            int halfHeight = height / 2;
            float scale = halfHeight * saturation;
            for (int x = 0; x < width; x++)
            {
                int barHeight = Mathf.Clamp(Mathf.RoundToInt(waveform[x] * scale), 0, halfHeight - 1);
                for (int y = 0; y <= barHeight; y++)
                {
                    tex.SetPixel(x, halfHeight + y, col);
                    tex.SetPixel(x, halfHeight - y, col);
                }
            }
            tex.Apply();

            return tex;
        }
    }
} // namespace TiltBrush
