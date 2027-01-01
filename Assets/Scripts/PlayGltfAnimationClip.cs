// Copyright 2025 The Open Brush Authors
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

using System.Collections;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace TiltBrush
{
    public class PlayGltfAnimationClip : MonoBehaviour
    {
        private Animation animationComponent;
        private Animator animator; // Keep for debugging/fallback
        private PlayableGraph graph;
        private bool graphInitialized;
        [SerializeField] private AnimationClip[] m_Clips;
        [SerializeField] private AnimationClip m_SelectedClip;
        [SerializeField] private bool m_Loop;
        private AnimationClipPlayable m_Playable;
        private bool m_Paused;
        private bool m_SuspendedForPose;
        [System.NonSerialized] private bool m_HasTransportSnapshot;
        [System.NonSerialized] private double m_LastTime;
        [System.NonSerialized] private bool m_LastPlaying;

        public bool Initialized => m_SelectedClip != null;
        internal bool HasPlaybackState => graphInitialized ? graph.IsValid() && m_Playable.IsValid() :
            animationComponent != null && animationComponent[ClipName] != null;
        internal int ClipCount => m_Clips?.Length ?? 0;
        internal AnimationClip ClipAt(int index) => m_Clips[index];
        internal AnimationClip SelectedClip => m_SelectedClip;
        public string[] ClipNames => m_Clips?.Select(clip => clip.name).ToArray() ?? new string[0];
        public string ClipName => m_SelectedClip != null ? m_SelectedClip.name : null;
        public double Length => m_SelectedClip != null ? m_SelectedClip.length : 0;
        public bool Playing
        {
            get => m_HasTransportSnapshot && !isActiveAndEnabled ? m_LastPlaying : ReadPlaying();
            set
            {
                if (!Initialized) throw new System.InvalidOperationException("Model has no animation");
                m_Paused = !value;
                if (graphInitialized)
                {
                    if (value)
                    {
                        if (!m_Loop && Length > 0 && m_Playable.GetTime() >= Length)
                        {
                            m_Playable.SetTime(0);
                        }
                        m_Playable.SetDone(false);
                        graph.Play();
                    }
                    else graph.Stop();
                }
                else
                {
                    if (value && !animationComponent.IsPlaying(ClipName)) animationComponent.Play(ClipName);
                    animationComponent[ClipName].speed = value ? 1 : 0;
                }
                m_LastPlaying = value;
                if (isActiveAndEnabled) m_LastTime = ReadTime();
                m_HasTransportSnapshot = true;
            }
        }
        public double Time
        {
            get
            {
                return m_HasTransportSnapshot && !isActiveAndEnabled ? m_LastTime : ReadTime();
            }
            set
            {
                if (!Initialized) throw new System.InvalidOperationException("Model has no animation");
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > Length)
                    throw new System.ArgumentOutOfRangeException(nameof(value));
                if (graphInitialized)
                {
                    m_Playable.SetDone(false);
                    m_Playable.SetTime(value);
                    graph.Evaluate(0);
                }
                else { animationComponent[ClipName].time = (float)value; animationComponent.Sample(); }
                m_LastTime = m_Loop && Length > 0 ? value % Length : value;
                if (isActiveAndEnabled) m_LastPlaying = ReadPlaying();
                m_HasTransportSnapshot = true;
            }
        }
        public bool Loop
        {
            get => m_Loop;
            set
            {
                m_Loop = value;
                if (!Initialized) return;
                if (graphInitialized) m_Playable.SetDuration(value ? double.PositiveInfinity : Length);
                else animationComponent[ClipName].wrapMode = value ? WrapMode.Loop : WrapMode.Once;
            }
        }
        // A paused legacy Animation still writes its sample every frame. Release the
        // skeleton until the shared controller selects or seeks the embedded clip again.
        internal void SuspendForPose()
        {
            m_SuspendedForPose = true;
            if (!Initialized || !HasPlaybackState) return;
            Playing = false;
            if (!graphInitialized && animationComponent) animationComponent.enabled = false;
        }

        public void SelectClip(string name)
        {
            var clip = m_Clips?.FirstOrDefault(candidate => candidate.name == name);
            if (clip == null) throw new System.ArgumentException($"Unknown animation clip: {name}", nameof(name));
            m_SuspendedForPose = false;
            m_SelectedClip = clip;
            if (clip.legacy) PlayLegacyAnimation(clip, m_Loop); else PlayMecanimAnimation(clip, m_Loop);
            m_Paused = false;
            CaptureTransport();
        }
        private bool ReadPlaying() => Initialized && !m_Paused && (graphInitialized ? graph.IsPlaying() &&
            (m_Loop || Length <= 0 || m_Playable.GetTime() < Length) : animationComponent != null && animationComponent.IsPlaying(ClipName));
        private double ReadTime()
        {
            if (!Initialized) return 0;
            // A newly cloned hidden template may not have any native state yet.
            var legacyState = !graphInitialized && animationComponent != null ? animationComponent[ClipName] : null;
            if (!graphInitialized && legacyState == null) return 0;
            double time = graphInitialized ? m_Playable.GetTime() : legacyState.time;
            return m_Loop && Length > 0 ? time % Length : System.Math.Min(time, Length);
        }
        private void CaptureTransport()
        {
            if (!Initialized || !HasPlaybackState) return;
            m_LastTime = ReadTime(); m_LastPlaying = ReadPlaying(); m_HasTransportSnapshot = true;
        }
        private void OnEnable()
        {
            // Serialized clip references survive template cloning; playable graphs do not.
            if (m_SuspendedForPose || m_SelectedClip == null) return;
            bool restore = m_HasTransportSnapshot;
            double time = m_LastTime; bool playing = m_LastPlaying;
            SelectClip(m_SelectedClip.name);
            if (restore) { Time = System.Math.Min(time, Length); Playing = playing; }
        }
        private void OnDisable()
        {
            if (graphInitialized && graph.IsValid()) graph.Stop();
        }


        // The clip runs on a separate graph, independent of an Animator controller.
        internal PlayableGraph PlaybackGraph => graph;

        public void PlayAnimation(AnimationClip[] clips)
        {
            if (clips == null || clips.Length == 0) return;

            m_Clips = clips;
            AnimationClip selectedClip = SelectAnimationClip(clips);
            if (selectedClip == null) return;
            m_SelectedClip = selectedClip;
            m_Loop = clips.Length == 1;
            m_Paused = false;

            if (selectedClip.legacy)
            {
                PlayLegacyAnimation(selectedClip, clips.Length == 1);
            }
            else
            {
                PlayMecanimAnimation(selectedClip, clips.Length == 1);
            }
            CaptureTransport();
        }

        private AnimationClip SelectAnimationClip(AnimationClip[] clips)
        {
            // Single clip: return it (will be auto-looped)
            if (clips.Length == 1)
            {
                return clips[0];
            }

            // Multiple clips: use name-based heuristic to find the most appropriate default
            // Priority order based on common naming patterns from popular 3D software:
            // - "idle": Mixamo and game industry standard for default/rest animations
            // - "animation": Unity's default AnimationClip name
            // - "take 001": Maya/Cinema 4D export pattern
            // - "action": Blender's default Action name
            // - "default"/"base": Generic fallback names
            string[] preferredNames = { "idle", "animation", "take 001", "action", "default", "base" };

            foreach (string preferredName in preferredNames)
            {
                var matchingClip = clips.FirstOrDefault(clip =>
                    clip.name.ToLowerInvariant().Contains(preferredName));
                if (matchingClip != null)
                {
                    return matchingClip;
                }
            }

            // No preferred name found: pick the longest clip
            // Longer animations are often more comprehensive/primary
            var largestClip = clips.OrderByDescending(clip =>
                GetAnimationScore(clip)).FirstOrDefault();

            // Final fallback: use first clip
            return largestClip ?? clips[0];
        }

        private void PlayLegacyAnimation(AnimationClip clip, bool shouldLoop)
        {
            if (graphInitialized && graph.IsValid()) graph.Destroy();
            graphInitialized = false;
            // Remove existing Animator if present (can't have both)
            animator = GetComponent<Animator>();
            if (animator != null)
            {
                DestroyImmediate(animator);
            }

            // Get or create Animation component
            animationComponent = GetComponent<Animation>();
            if (animationComponent == null)
            {
                animationComponent = gameObject.AddComponent<Animation>();
            }

            animationComponent.enabled = true;

            // Clear existing clips
            animationComponent.Stop();
            foreach (AnimationState state in animationComponent)
            {
                animationComponent.RemoveClip(state.clip);
            }

            // Keep every legacy clip visible to hierarchy exporters such as modern UnityGLTF.
            // Selecting a clip changes playback and the default clip, not the available clips.
            foreach (var candidate in m_Clips.Where(candidate => candidate.legacy))
            {
                animationComponent.AddClip(candidate, candidate.name);
            }
            animationComponent.clip = clip;
            string clipName = clip.name;

            if (shouldLoop)
            {
                animationComponent[clipName].wrapMode = WrapMode.Loop;
            }
            else
            {
                animationComponent[clipName].wrapMode = WrapMode.Once;
            }

            // Play the animation
            animationComponent.Play(clipName);
        }

        private void PlayMecanimAnimation(AnimationClip clip, bool shouldLoop)
        {
            if (graphInitialized && graph.IsValid())
            {
                graph.Destroy();
                graphInitialized = false;
            }

            animator = GetComponent<Animator>();
            if (animator == null)
            {
                animator = gameObject.AddComponent<Animator>();
            }

            try
            {
                graph = PlayableGraph.Create();
                var playable = AnimationClipPlayable.Create(graph, clip);
                m_Playable = playable;
                var output = AnimationPlayableOutput.Create(graph, "Animation", animator);

                playable.SetTime(0);
                playable.Play();

                playable.SetDuration(shouldLoop ? double.PositiveInfinity : clip.length);

                output.SetSourcePlayable(playable);

                if (graph.IsValid())
                {
                    graph.Play();
                    graphInitialized = true;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"Failed to play animation clip: {e.Message}");
                graphInitialized = false;
            }
        }

        private void LateUpdate()
        {
            // Native Animation may reset before OnDisable callbacks. Retain its
            // last evaluated transport for hidden instances and undo/redo.
            CaptureTransport();
            if (!graphInitialized || !m_Loop || m_Paused || Length <= 0) return;
            double time = m_Playable.GetTime();
            if (time < Length) return;
            // Playable duration controls completion, not clip sampling. Explicitly wrap the
            // sample time for imported clips whose authored loop flag is disabled.
            m_Playable.SetDone(false);
            m_Playable.SetTime(time % Length);
            graph.Evaluate(0);
        }

        private float GetAnimationScore(AnimationClip clip)
        {
            // Use duration as primary complexity indicator since we can't access track count at runtime
            // Longer animations are often more comprehensive/primary
            return clip.length;
        }


        void OnDestroy()
        {
            if (graphInitialized)
            {
                graph.Destroy();
                graphInitialized = false;
            }
        }
    }
}
