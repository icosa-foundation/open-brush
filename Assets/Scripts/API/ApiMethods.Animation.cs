// Copyright 2026 The Open Brush Authors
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

using TiltBrush.FrameAnimation;
using UnityEngine;

namespace TiltBrush
{
    public static partial class ApiMethods
    {
        private static AnimationUI_Manager GetAnimationTimeline(bool editing = true)
        {
            var manager = App.Scene?.animationUI_manager;
            if (manager == null || manager.Timeline == null || manager.GetTimelineLength() == 0)
            {
                Debug.LogWarning("[OB_ANIMATION_API] Open a sketch before using the timeline.");
                return null;
            }
            if (editing && manager.GetChanging())
            {
                Debug.LogWarning("[OB_ANIMATION_API] Stop playback or scrubbing before editing.");
                return null;
            }
            return manager;
        }

        [ApiEndpoint("animation.play", "Play the animation from the beginning. Has no effect during playback or scrubbing.")]
        public static void PlayAnimation()
        {
            var manager = GetAnimationTimeline(editing: false);
            if (manager != null && !manager.GetChanging()) manager.StartAnimation();
        }

        [ApiEndpoint("animation.stop", "Stop playback and make the current frame editable.")]
        public static void StopAnimation()
        {
            var manager = GetAnimationTimeline(editing: false);
            if (manager != null && manager.IsPlaying) manager.StopAnimation();
        }

        [ApiEndpoint("animation.frame",
            "Select a zero-based frame for editing. Optionally specify a zero-based track, counting the main layer as 0. Omit the track to stay on the active layer.",
            "3,1")]
        public static void SelectAnimationFrame(int frame, int track = -1)
        {
            var manager = GetAnimationTimeline();
            if (manager == null) return;

            // The timeline retains deleted tracks for Undo. Use the same ordering
            // as the panel and the saved sketch when addressing tracks by number.
            var tracks = manager.ActiveTrackIndexes();
            int index = track == -1
                ? manager.GetCanvasLocation(App.Scene.ActiveCanvas).Item1
                : track >= 0 && track < tracks.Count ? tracks[track] : -1;
            if (index < 0 || manager.Timeline[index].Deleted ||
                frame < 0 || frame >= manager.Timeline[index].Frames.Count)
            {
                Debug.LogWarning($"[OB_ANIMATION_API] No frame {frame} on track {track}.");
                return;
            }
            manager.SelectTimelineFrame(index, frame);
        }

        [ApiEndpoint("animation.extend", "Hold the current drawing for one additional frame.")]
        public static void ExtendAnimationFrame()
        {
            if (GetAnimationTimeline() == null) return;
            if (!SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ExtendFrameCommand()))
                Debug.LogWarning("[OB_ANIMATION_API] Select a drawing to extend.");
        }

        [ApiEndpoint("animation.reduce", "Shorten the current hold by one frame, keeping at least one frame.")]
        public static void ReduceAnimationFrame()
        {
            if (GetAnimationTimeline() == null) return;
            if (!SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ReduceFrameCommand()))
                Debug.LogWarning("[OB_ANIMATION_API] Select a hold longer than one frame.");
        }

        [ApiEndpoint("animation.duplicate", "Duplicate the current drawing after its hold.")]
        public static void DuplicateAnimationFrame()
        {
            if (GetAnimationTimeline() == null) return;
            if (!SketchMemoryScript.m_Instance.PerformAndRecordCommand(new DuplicateFrameCommand()))
                Debug.LogWarning("[OB_ANIMATION_API] Select a drawing to duplicate.");
        }

        [ApiEndpoint("animation.split", "Split a held drawing at the current frame into two independently editable drawings.")]
        public static void SplitAnimationFrame()
        {
            if (GetAnimationTimeline() == null) return;
            if (!SketchMemoryScript.m_Instance.PerformAndRecordCommand(new SplitFrameCommand()))
                Debug.LogWarning("[OB_ANIMATION_API] Select a frame inside a held drawing to split it.");
        }
    }
}
