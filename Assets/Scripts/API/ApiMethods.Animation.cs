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
        // Called on Unity's main thread. Only plain values leave this method.
        // Resolving spans directly avoids opening a drawing just to inspect it.
        internal static object CaptureAnimationStatus(AnimationUI_Manager manager)
        {
            int frame = manager.FrameOn;
            var indexes = manager.ActiveTrackIndexes();
            var tracks = new object[indexes.Count];
            for (int i = 0; i < indexes.Count; i++)
            {
                int index = indexes[i];
                var track = manager.Timeline[index];
                var span = frame < track.Frames.Count ? track.Frames.Resolve(frame) : default;
                var fallback = manager.LastImmFallback(index);
                tracks[i] = new
                {
                    name = manager.GetTrackLayerSerialized(index).Name,
                    visible = track.Visible,
                    start = span.StartFrame,
                    duration = span.Duration,
                    immPresented = track.Visible && span.Duration > 0 &&
                        manager.IsImmDrawingPresented(track.Id, frame, span.Frame.DrawingId),
                    lastImmFallback = fallback.Reason,
                    lastImmFallbackFrame = fallback.Frame
                };
            }
            return new
            {
                frame,
                frameCount = manager.GetTimelineLength(),
                framesPerSecond = manager.PlaybackFrameRate,
                playing = manager.IsPlaying,
                scrubbing = manager.IsScrubbing,
                immEnabled = manager.ImmPlaybackEnabled,
                immCamera = manager.CameraPreview?.Status,
                immCapture = manager.CameraPreview?.CaptureStatus,
                immFramePresented = manager.ImmFramePresented,
                immPlaybackError = manager.ImmPlaybackError,
                immActiveSourceChannels = manager.ImmActiveSourceChannels,
                activeTrack = indexes.IndexOf(manager.GetActiveFrameLocation().Track),
                tracks
            };
        }

        internal static AnimationUI_Manager CurrentAnimationTimeline
        {
            get
            {
                var manager = App.Scene?.animationUI_manager;
                return manager != null && manager.Timeline != null && manager.GetTimelineLength() > 0
                    ? manager : null;
            }
        }

        private static AnimationUI_Manager GetAnimationTimeline(bool editing = true)
        {
            var manager = CurrentAnimationTimeline;
            if (manager == null)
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

        [ApiEndpoint("animation.imm",
            "Enable or disable IMM preview while stopped. Enable again to retry a failed player. Incompatible tracks continue using Open Brush.",
            "true")]
        public static void SetAnimationImmPlayback(bool enabled) =>
            GetAnimationTimeline()?.SetImmPlaybackOverride(enabled);

        [ApiEndpoint("animation.imm.camera",
            "Preview a loaded native model in the spectator camera. Use a zero-based model index and an optional camera group ID. Omit the group to follow cuts.",
            "0")]
        public static void PreviewImmCamera(int model, int group = -1) =>
            GetAnimationTimeline(editing: false)?.GetCameraPreview().FollowModel(model, group);

        [ApiEndpoint("animation.imm.camera.file",
            "Preview a muted IMM scene from Models at the animation playhead. Omit the camera group ID to follow cuts.",
            "scene.imm")]
        public static void PreviewImmCameraFile(string file, int group = -1)
        {
            var manager = GetAnimationTimeline(editing: false);
            if (manager == null) return;
            string path = GetSafeRelativePathInDirectory(App.ModelLibraryPath(), file, "camera preview");
            if (!path.EndsWith(".imm", System.StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(path))
            {
                Debug.LogWarning("[OB_IMM_CAMERA] Choose an existing .imm file under Models.");
                return;
            }
            manager.GetCameraPreview().OpenFile(path, group);
        }

        [ApiEndpoint("animation.imm.camera.record",
            "Record the live directed preview without audio until animation.imm.camera.finish. Uses the configured video or frame sequence output.")]
        public static void RecordImmCamera() => StartImmCameraCapture(false);

        [ApiEndpoint("animation.imm.camera.export",
            "Export one silent pass of the stopped timeline using the current IMM file preview and offline FPS.")]
        public static void ExportImmCamera() => StartImmCameraCapture(true);

        private static void StartImmCameraCapture(bool offline)
        {
            var manager = GetAnimationTimeline(editing: offline);
            if (manager == null) return;
            if (manager.CameraPreview == null)
            {
                Debug.LogWarning("[OB_IMM_CAPTURE] Start a directed camera preview first.");
                return;
            }
            manager.CameraPreview.StartCapture(manager, offline);
        }

        [ApiEndpoint("animation.imm.camera.finish", "Save the directed frames recorded so far and keep previewing.")]
        public static void FinishImmCameraCapture() => App.Scene?.animationUI_manager?.CameraPreview?.StopCapture();

        [ApiEndpoint("animation.imm.camera.stop", "Stop camera preview and restore the spectator camera.")]
        public static void StopImmCameraPreview() => App.Scene?.animationUI_manager?.CameraPreview?.Stop();

        [ApiEndpoint("animation.imm.reset", "Restore configured IMM preview while stopped.")]
        public static void ResetAnimationImmPlayback() =>
            GetAnimationTimeline()?.SetImmPlaybackOverride(null);

        private static int AnimationTrackIndex(AnimationUI_Manager manager, int track)
        {
            // Deleted tracks are retained for Undo. Use panel and saved sketch order.
            var tracks = manager.ActiveTrackIndexes();
            if (track == -1) return manager.GetCanvasLocation(App.Scene.ActiveCanvas).Item1;
            return track >= 0 && track < tracks.Count ? tracks[track] : -1;
        }

        [ApiEndpoint("animation.recolorat",
            "Recolor the nearest stroke using IMM. Supply frame, drawing-local position and radius, and optional track. Retry pending on a later update.")]
        public static string RecolorAnimationAt(int frame, Vector3 point, float radius, int track = -1)
        {
            var manager = GetAnimationTimeline();
            if (manager == null) return "unavailable";
            int index = AnimationTrackIndex(manager, track);
            return index < 0 ? "unavailable" : manager.RecolorFrameAt(index, frame, point, radius,
                PointerManager.m_Instance.PointerColor);
        }

        [ApiEndpoint("animation.recolorstroke",
            "Apply the current brush color to a stroke in a held drawing without selecting its frame. Use zero-based frame, stroke in drawing order and optional track.",
            "3,0,1")]
        public static bool RecolorAnimationStroke(int frame, int stroke, int track = -1)
        {
            var manager = GetAnimationTimeline();
            if (manager == null) return false;
            int index = AnimationTrackIndex(manager, track);
            return index >= 0 && manager.RecolorFrameStroke(index, frame, stroke,
                PointerManager.m_Instance.PointerColor);
        }

        [ApiEndpoint("animation.frame",
            "Select a zero-based frame for editing. Optionally specify a zero-based track, counting the main layer as 0. Omit the track to stay on the active layer.",
            "3,1")]
        public static void SelectAnimationFrame(int frame, int track = -1)
        {
            var manager = GetAnimationTimeline();
            if (manager == null) return;

            int index = AnimationTrackIndex(manager, track);
            if (index < 0 || manager.Timeline[index].Deleted ||
                frame < 0 || frame >= manager.Timeline[index].Frames.Count)
            {
                Debug.LogWarning($"[OB_ANIMATION_API] No frame {frame} on track {track}.");
                return;
            }
            manager.SelectTimelineFrame(index, frame);
        }

        [ApiEndpoint("animation.stepkey", "Select the previous (-1) or next (1) key on this track, including blanks. Stops at the ends.", "1")]
        public static void StepAnimationKey(int direction)
        {
            if (direction != -1 && direction != 1)
            {
                Debug.LogWarning("[OB_ANIMATION_API] Use -1 or 1 to step between keys.");
                return;
            }
            var manager = GetAnimationTimeline();
            if (manager == null) return;
            var (track, current) = manager.GetActiveHold();
            if (track < 0) return;
            var frames = manager.Timeline[track].Frames;
            int adjacent = direction < 0 ? current.StartFrame - 1 : current.EndFrameExclusive;
            if (adjacent < 0 || adjacent >= frames.Count) return;
            manager.SelectTimelineFrame(track, frames.Resolve(adjacent).StartFrame);
        }

        [ApiEndpoint("animation.path",
            "Copy a camera path onto the current drawing for its entire hold. Use the camera panel index, starting at 0, or -1 for the last path.",
            "0")]
        public static void SetAnimationPath(int index) => CopyAnimationPath(_GetActiveCameraPath(index));

        internal static void CopyAnimationPath(CameraPathWidget source)
        {
            var manager = GetAnimationTimeline();
            if (manager == null) return;
            var (track, span) = manager.GetActiveHold();
            if (track < 0 || span.Frame.Deleted || !manager.GetFrameFilled(track, span.StartFrame))
            {
                Debug.LogWarning("[OB_ANIMATION_API] Select a drawing before attaching a motion path.");
                return;
            }
            if (source == null || !source.gameObject.activeSelf || source.Path.NumPositionKnots < 2 ||
                (source.Path.belongsToAnimation && manager.GetAnimationPathLocation(source.Path).Item1 < 0))
            {
                Debug.LogWarning("[OB_ANIMATION_API] Choose a live path with at least two position knots.");
                return;
            }
            if (source != span.Frame.AnimatedPath)
                manager.ReplaceAnimationPath(track, span, source);
        }

        [ApiEndpoint("animation.path.clear", "Remove motion from the current drawing for its entire hold.")]
        public static void ClearAnimationPath()
        {
            var manager = GetAnimationTimeline();
            if (manager == null) return;
            var (track, span) = manager.GetActiveHold();
            if (track < 0 || span.Frame.Deleted || span.Frame.AnimatedPath == null) return;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new HideWidgetCommand(span.Frame.AnimatedPath));
        }

        private static void EditAnimationFrame(System.Func<BaseCommand> createCommand, string unavailable)
        {
            // Validate the timeline before constructing a command. Each command
            // captures the active drawing and owns its own availability checks.
            if (GetAnimationTimeline() == null) return;
            if (!SketchMemoryScript.m_Instance.PerformAndRecordCommand(createCommand()))
                Debug.LogWarning($"[OB_ANIMATION_API] {unavailable}");
        }

        [ApiEndpoint("animation.add", "Open a blank frame after this hold, inserting one if the next frame is occupied.")]
        public static void AddAnimationFrame()
            => EditAnimationFrame(() => new AddFrameCommand(), "Select a track before adding a frame.");

        [ApiEndpoint("animation.move", "Move the current drawing and its hold by one frame. Use -1 for earlier or 1 for later.", "1")]
        public static void MoveAnimationFrame(int direction)
        {
            if (direction != -1 && direction != 1)
            {
                Debug.LogWarning("[OB_ANIMATION_API] Use -1 or 1 to move a drawing.");
                return;
            }
            EditAnimationFrame(() => new MoveFrameCommand(direction > 0),
                "Select a drawing with room to move in that direction.");
        }

        [ApiEndpoint("animation.delete", "Delete the current drawing and its hold. The main track's first drawing is protected.")]
        public static void DeleteAnimationFrame()
            => EditAnimationFrame(() => new DeleteFrameCommand(), "Select an unprotected drawing to delete.");

        [ApiEndpoint("animation.hold", "Set the current drawing's total duration in frames. Uses available blanks before inserting time across tracks.", "24")]
        public static void SetAnimationHold(int frames)
            => EditAnimationFrame(() => new SetHoldDurationCommand(frames),
                "Select a drawing and a different positive hold length within the timeline range.");

        [ApiEndpoint("animation.extend", "Hold the current drawing for one additional frame.")]
        public static void ExtendAnimationFrame()
            => EditAnimationFrame(() => new ExtendFrameCommand(), "Select a drawing to extend.");

        [ApiEndpoint("animation.reduce", "Shorten the current hold by one frame, keeping at least one frame.")]
        public static void ReduceAnimationFrame()
            => EditAnimationFrame(() => new ReduceFrameCommand(), "Select a hold longer than one frame.");

        [ApiEndpoint("animation.duplicate", "Duplicate the current drawing and its motion path after the hold.")]
        public static void DuplicateAnimationFrame()
            => EditAnimationFrame(() => new DuplicateFrameCommand(), "Select a drawing to duplicate.");

        [ApiEndpoint("animation.split", "Split a held drawing at the current frame into two independently editable drawings.")]
        public static void SplitAnimationFrame()
            => EditAnimationFrame(() => new SplitFrameCommand(), "Select a frame inside a held drawing to split it.");
    }
}
