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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using SQ = SharpQuill;
using IssueCode = ImmStrokeReader.SharpQuillConversionIssueCode;
using TiltBrush.FrameAnimation;

namespace TiltBrush
{
    public static partial class Quill
    {
        // Whole-project animation has its own reader and one history entry.
        // Converting an existing native widget always uses the evaluated frame.
        internal static void LoadAnimation(string path, int maxStrokes, string layerName, int chapterIndex,
            bool sampleAtSketchRate = false)
        {
            LastLoadedBackgroundColor = null;
            LastLoaded360SkyboxName = null;
            if (chapterIndex >= 0)
            {
                Debug.LogWarning("[OB_QUILL_ANIMATION] Omit the chapter index to import all paint frames.");
                NotifyImport("Omit the chapter index to import all paint frames.");
                return;
            }
            bool fromImm = File.Exists(path);
            if (!fromImm && !Directory.Exists(path))
            {
                Debug.LogError($"[OB_QUILL_ANIMATION] Project not found: {path}");
                NotifyImport("Project not found.");
                return;
            }

            var notices = new List<string>();
            var sequence = fromImm ? ReadImmAnimation(path, notices) : SQ.QuillSequenceReader.Read(path);
            var recorder = new QuillStatsRecorder();
            s_QuillStatsRecorder = recorder;
            try
            {
                if (sequence?.RootLayer == null)
                {
                    Debug.LogError("[OB_QUILL_ANIMATION] Failed to read the project hierarchy.");
                    NotifyImport("Could not read the project. No layers imported.");
                    return;
                }
                var bg = sequence.BackgroundColor;
                LastLoadedBackgroundColor = new Color(bg.R, bg.G, bg.B).gamma;
                // Match the default project scale in Quill.Load. No native
                // reference widget is being replaced by this import.
                var globalCorrection = Matrix4x4.Scale(Vector3.one * 2f);
                ImportPaintAnimation(sequence.RootLayer, globalCorrection, maxStrokes, layerName,
                    path, new Dictionary<string, ReferenceImage>(StringComparer.OrdinalIgnoreCase),
                    GetQuillImageDirectory(path), GetQuillSoundDirectory(path), fromImm, sampleAtSketchRate, notices);
            }
            finally
            {
                QuillDiagnostics.LastLoad = recorder.ToStats(path, fromImm ? "imm" : "quill");
                s_QuillStatsRecorder = null;
            }
        }

        // Only the explicit whole-cycle import needs the authoring hierarchy.
        // The flattened reader omits sounds, and native widget conversion needs
        // the evaluated frame at its own playhead.
        private static SQ.Sequence ReadImmAnimation(string path, List<string> notices)
        {
            var result = ImmStrokeReader.SharpQuillCompat.ReadImmAsHierarchyWithReport(path);
            // Routine metadata notices can outnumber actual omitted layers by
            // hundreds to one. Report the first problem affecting editable content.
            string problem = null;
            bool canRetry = true;
            foreach (var issue in result.Issues)
            {
                if (issue.Code == IssueCode.ResourceLimit || issue.Code == IssueCode.LoadFailed)
                {
                    problem = issue.Message;
                    canRetry = false;
                    break;
                }
                // Report loss of directed shots separately. Other hierarchy issues
                // can still explain why the import falls back to flattened paint.
                if (issue.Code == IssueCode.CameraTrackNotPreserved)
                {
                    if (notices.Count == 0) notices.Add("Camera cuts were omitted.");
                    Debug.LogWarning($"[OB_QUILL_ANIMATION] {issue.Message}");
                    continue;
                }
                if (issue.Code == IssueCode.RootMetadataNotPreserved ||
                    issue.Code == IssueCode.StrokeMetadataNotPreserved ||
                    issue.Code == IssueCode.ViewpointMetadataNotPreserved ||
                    issue.Code == IssueCode.SoundMetadataNotPreserved) continue;
                problem ??= issue.Message;
            }
            if (problem != null) Debug.LogWarning($"[OB_QUILL_ANIMATION] {problem}");
            if (result.Succeeded) return result.Sequence;
            if (!canRetry) return null;

            // Preserve the old paint import for hierarchies the reader cannot represent.
            notices.Add("Only flattened paint and pictures could be read.");
            Debug.LogWarning("[OB_QUILL_ANIMATION] Importing flattened paint and pictures without sound.");
            return ImmStrokeReader.SharpQuillCompat.ReadImmAsSequence(path, includePictures: true);
        }

        private const int kQuillTicksPerSecond = 12600;

        // Layer::SetStateAtImpl starts a paint clock at each visible key.
        // By default retain every source frame. When matching elapsed time,
        // sample the source directly at sketch frame boundaries. Keep time
        // in ticks multiplied by FPS so non-divisors of 12600 do not drift.
        internal static IEnumerable<int> SamplePaintFrames(SQ.LayerPaint paint) =>
            SamplePaintAtRate(paint, paint.Framerate);

        internal static IEnumerable<int> SamplePaintAtRate(SQ.LayerPaint paint, int rate)
        {
            var keys = paint.Animation?.Keys;
            var visibility = keys?.Visibility?.OrderBy(key => key.Time).ToArray()
                ?? Array.Empty<SQ.Keyframe<bool>>();
            var offsets = keys?.Offset?.OrderBy(key => key.Time).ToArray()
                ?? Array.Empty<SQ.Keyframe<int>>();
            long fps = rate;
            int count = paint.Frames.Count;
            if (fps <= 0 || paint.Framerate <= 0) throw new InvalidDataException("Invalid paint frame rate.");
            long samples = (count * fps + paint.Framerate - 1) / paint.Framerate;
            if (rate != paint.Framerate && samples > (1 << 24))
                throw new InvalidDataException($"Resampled paint cycle is too long in {paint.Name}.");
            long offset = (long)(paint.Animation?.StartOffset ?? 0);
            int nextVisibility = 0;
            int nextOffset = 0;
            bool visible = visibility.Length == 0;
            long start = 0;
            for (int frame = 0; frame < samples; ++frame)
            {
                long time = (long)frame * kQuillTicksPerSecond;
                while (nextVisibility < visibility.Length && visibility[nextVisibility].Time * fps <= time)
                {
                    var key = visibility[nextVisibility++];
                    visible = key.Value;
                    start = key.Time * fps;
                }
                while (nextOffset < offsets.Length && offsets[nextOffset].Time * fps <= time)
                {
                    var key = offsets[nextOffset++];
                    // SharpQuill adds a zero key even when only StartOffset is authored.
                    if (offsets.Length > 1 || key.Time != 0 || key.Value != 0) offset = key.Value;
                }
                if (!visible)
                {
                    yield return -1;
                    continue;
                }
                long elapsed = time - start + offset * fps;
                long source = elapsed / kQuillTicksPerSecond;
                if (rate != paint.Framerate)
                {
                    // Split off whole seconds before multiplying by the source
                    // rate. Long offsets can otherwise overflow the numerator.
                    long second = kQuillTicksPerSecond * fps;
                    source = elapsed / second * paint.Framerate +
                        elapsed % second * paint.Framerate / second;
                }
                yield return paint.MaxRepeatCount > 0 && source / count >= paint.MaxRepeatCount
                    ? count - 1 : (int)(source % count);
            }
        }

        // IMM holds the first transform and opacity even before their first key.
        // Repeating the same value is common on otherwise animated layers. Never
        // apply this rule to visibility, whose keys also restart the layer clock.
        private static bool IsConstant<T>(List<SQ.Keyframe<T>> keys)
        {
            if (keys == null || keys.Count < 2) return true;
            var comparer = EqualityComparer<T>.Default;
            for (int i = 1; i < keys.Count; ++i)
                if (!comparer.Equals(keys[0].Value, keys[i].Value)) return false;
            return true;
        }

        // Only step channels split into independent drawings. Continuous
        // movement on one hold uses the editable path below.
        private static SQ.Keyframe<T>[] StepKeys<T>(List<SQ.Keyframe<T>> keys)
        {
            if (IsConstant(keys)) return Array.Empty<SQ.Keyframe<T>>();
            var sorted = keys.OrderBy(key => key.Time).ToArray();
            for (int i = 0; i < sorted.Length - 1; ++i)
                if (sorted[i].Interpolation != SQ.Interpolation.None) return Array.Empty<SQ.Keyframe<T>>();
            return sorted;
        }

        // Non-timeline groups share their descendants' clock. Merge at source
        // ticks so each paint layer can still sample at its own frame rate.
        internal static SQ.Keyframe<float>[] MultiplyOpacitySteps(
            SQ.Keyframe<float>[] outer, SQ.Keyframe<float>[] inner)
        {
            if (outer == null || outer.Length == 0) return inner;
            if (inner.Length == 0) return outer;

            var merged = new List<SQ.Keyframe<float>>();
            int i = 0, j = 0, time = 0;
            // Hold each first key back to zero, including delayed first keys.
            while (true)
            {
                while (i + 1 < outer.Length && outer[i + 1].Time <= time) ++i;
                while (j + 1 < inner.Length && inner[j + 1].Time <= time) ++j;
                float value = outer[i].Value * inner[j].Value;
                if (merged.Count == 0 || merged[merged.Count - 1].Value != value)
                    merged.Add(new SQ.Keyframe<float>(time, value, SQ.Interpolation.None));
                if (i + 1 == outer.Length && j + 1 == inner.Length) break;
                time = Math.Min(i + 1 < outer.Length ? outer[i + 1].Time : int.MaxValue,
                    j + 1 < inner.Length ? inner[j + 1].Time : int.MaxValue);
            }
            return merged.ToArray();
        }

        private static long FirstFrameAt(int ticks, int fps) =>
            ((long)ticks * fps + kQuillTicksPerSecond - 1) / kQuillTicksPerSecond;

        // Walk the parent visibility keys directly, even for very long holds.
        // A sound cue restarts on every visible key, including true after true.
        internal static IEnumerable<(int Drawing, int Duration)> StillPaintHolds(
            int drawing, int duration, int fps, List<SQ.Keyframe<bool>> visibility,
            bool restartOnVisibleKey = false)
        {
            if (visibility == null || visibility.Count == 0)
            {
                yield return (drawing, duration);
                yield break;
            }

            bool visible = false;
            int start = 0;
            foreach (var key in visibility.OrderBy(key => key.Time))
            {
                if (visible == key.Value && !(restartOnVisibleKey && visible)) continue;
                int at = (int)Math.Clamp(FirstFrameAt(key.Time, fps), 0, duration);
                if (at > start) yield return (visible ? drawing : -1, at - start);
                if (at == duration) yield break;
                visible = key.Value;
                start = at;
            }
            yield return (visible ? drawing : -1, duration - start);
        }

        // A non-timeline group masks its descendants without restarting their
        // clocks. Intersect sparse holds only after sampling the child's keys.
        internal static IEnumerable<(int Drawing, int Duration)> ApplyGroupVisibility(
            IEnumerable<(int Drawing, int Duration)> holds, int fps, List<SQ.Keyframe<bool>> visibility)
        {
            using var windows = StillPaintHolds(0, int.MaxValue, fps, visibility).GetEnumerator();
            int remaining = 0, drawing = -1, duration = 0;
            foreach (var hold in holds)
            {
                int left = hold.Duration;
                while (left > 0)
                {
                    if (remaining == 0)
                    {
                        if (!windows.MoveNext()) throw new InvalidDataException("Group timeline is too long.");
                        remaining = windows.Current.Duration;
                    }
                    int next = windows.Current.Drawing < 0 ? -1 : hold.Drawing;
                    if (duration > 0 && drawing != next)
                    {
                        yield return (drawing, duration);
                        duration = 0;
                    }
                    drawing = next;
                    int count = Math.Min(left, remaining);
                    duration += count;
                    remaining -= count;
                    left -= count;
                }
            }
            if (duration > 0) yield return (drawing, duration);
        }

        internal static IEnumerable<(int Drawing, int Duration, SQ.Transform Pose, float Opacity)> ApplyPaintSteps(
            IEnumerable<(int Drawing, int Duration)> holds, int fps, SQ.Transform pose, float opacity,
            SQ.Keyframe<SQ.Transform>[] poses, SQ.Keyframe<float>[] opacities)
        {
            // Property times are relative to the parent timeline. Visibility
            // restarts the drawing clock, but does not restart these keys.
            long NextFrame<T>(SQ.Keyframe<T>[] keys, int index)
            {
                if (index >= keys.Length) return long.MaxValue;
                // IMM holds the first transform and opacity before their first key.
                if (index == 0) return 0;
                return FirstFrameAt(keys[index].Time, fps);
            }

            int frame = 0, nextPose = 0, nextOpacity = 0;
            foreach (var hold in holds)
            {
                int end = frame + hold.Duration;
                if (hold.Drawing < 0)
                {
                    yield return (hold.Drawing, hold.Duration, pose, 0f);
                    frame = end;
                    continue;
                }
                // A split makes a complete, independently editable drawing or widget.
                // Compare the final sample after all changes within the frame.
                int start = frame;
                while (frame < end)
                {
                    var previousPose = pose;
                    float previousOpacity = opacity;
                    while (NextFrame(poses, nextPose) <= frame) pose = poses[nextPose++].Value;
                    while (NextFrame(opacities, nextOpacity) <= frame) opacity = opacities[nextOpacity++].Value;
                    if (frame > start && (opacity != previousOpacity || !pose.Equals(previousPose)))
                    {
                        yield return (hold.Drawing, frame - start, previousPose, previousOpacity);
                        start = frame;
                    }
                    frame = (int)Math.Min(end, Math.Min(NextFrame(poses, nextPose), NextFrame(opacities, nextOpacity)));
                }
                yield return (hold.Drawing, end - start, pose, opacity);
            }
        }

        private static bool IsStillLayer(SQ.Layer layer) => layer switch
        {
            SQ.LayerPaint paint => paint.Drawings.Count == 1 && paint.Frames.Count <= 1,
            SQ.LayerPicture picture => picture.PictureType == SQ.PictureType.TwoD,
            _ => false
        };

        // A path belongs to one continuous hold. A group can pass its movement
        // through static subgroups to each eligible drawing, picture or speaker.
        private static bool CanCarryMotion(SQ.Layer layer)
        {
            if (!(layer is SQ.LayerGroup || IsStillLayer(layer) ||
                (layer is SQ.LayerSound sound && sound.SoundType == SQ.SoundType.Positional))) return false;
            var keys = layer.Animation?.Keys;
            return (keys?.Visibility?.Count ?? 0) <= 1 &&
                keys?.Visibility?.Any(key => key.Time > 0) != true && IsConstant(keys?.Opacity);
        }

        internal static bool CanInheritMotion(SQ.Layer layer) =>
            CanCarryMotion(layer) && IsConstant(layer.Animation?.Keys?.Transform);

        // The timeline restarts at the first pose. An open move needs no extra
        // return segment, even if the sketch loops. Check every destination
        // because a path can move and rotate a drawing but cannot rescale it.
        internal static int MotionDuration(SQ.Layer layer, float timelineTicks, int playbackFps)
        {
            if (!CanCarryMotion(layer) || playbackFps <= 0) return 0;
            var poses = layer.Animation?.Keys?.Transform;
            if (IsConstant(poses) || poses[0].Time < 0 ||
                !(timelineTicks > 0 && (double)timelineTicks <= int.MaxValue) ||
                timelineTicks != (int)timelineTicks || poses[^1].Time > (int)timelineTicks ||
                !(layer.Pivot.Scale > 0) || !(poses[0].Value.Scale > 0)) return 0;
            bool stepsOnly = true;
            for (int i = 1; i < poses.Count; ++i)
            {
                var start = poses[i - 1];
                var end = poses[i];
                stepsOnly &= start.Interpolation == SQ.Interpolation.None;
                if (start.Interpolation is not (SQ.Interpolation.None or SQ.Interpolation.Smoothstep or
                    SQ.Interpolation.Linear or SQ.Interpolation.EaseIn or SQ.Interpolation.EaseOut) ||
                    end.Time <= start.Time ||
                    end.Value.Scale != poses[0].Value.Scale || end.Value.Flip != poses[0].Value.Flip) return 0;
            }
            // Pure steps on paint and pictures already make independently editable
            // holds. A speaker must keep one controller across changes in position.
            if (stepsOnly && IsStillLayer(layer)) return 0;
            long frames = FirstFrameAt((int)timelineTicks, playbackFps);
            return frames >= 2 && frames <= (1 << 24) && MotionEndTick(frames, playbackFps) <= int.MaxValue
                ? (int)frames : 0;
        }

        // The hold must end on a sketch frame boundary. Pad the final pose
        // to that boundary instead of stretching all of the movement to fit.
        internal static long MotionEndTick(long frames, int fps) =>
            (frames * kQuillTicksPerSecond + fps - 1) / fps;

        // IMM holds the first and last poses outside their keyed interval.
        // Coincident zero-tangent knots keep both position and rotation still
        // without splitting the drawing or restarting a moving sound.
        internal static List<SQ.Keyframe<SQ.Transform>> MotionKeys(
            List<SQ.Keyframe<SQ.Transform>> source, int duration)
        {
            if (source[0].Time == 0 && source[^1].Time == duration) return source;
            var keys = new List<SQ.Keyframe<SQ.Transform>>(source.Count + 2);
            if (source[0].Time > 0)
                keys.Add(new SQ.Keyframe<SQ.Transform>(0, source[0].Value, SQ.Interpolation.Smoothstep));
            keys.AddRange(source);
            if (source[^1].Time < duration)
                keys.Add(new SQ.Keyframe<SQ.Transform>(duration, source[^1].Value, SQ.Interpolation.None));
            return keys;
        }

        internal static MotionEase[] MotionEasing(List<SQ.Keyframe<SQ.Transform>> keys)
        {
            MotionEase[] easing = null;
            for (int i = 0; i < keys.Count - 1; ++i)
            {
                var curve = keys[i].Interpolation switch
                {
                    SQ.Interpolation.None => MotionEase.Hold,
                    SQ.Interpolation.Linear => MotionEase.Linear,
                    SQ.Interpolation.EaseIn => MotionEase.EaseIn,
                    SQ.Interpolation.EaseOut => MotionEase.EaseOut,
                    _ => MotionEase.Smoothstep
                };
                if (curve == MotionEase.Smoothstep) continue;
                easing ??= new MotionEase[keys.Count - 1];
                easing[i] = curve;
            }
            return easing;
        }

        private static CameraPathMetadata CreateMotion(SQ.Layer layer, Matrix4x4 parent, int duration)
        {
            var keys = MotionKeys(layer.Animation.Keys.Transform, duration);
            var pivot = ConvertSQTransformMatrix(layer.Pivot, includeFlip: true);
            var positions = new CameraPathPositionKnotMetadata[keys.Count];
            var rotations = new CameraPathRotationKnotMetadata[keys.Count];
            for (int i = 0; i < keys.Count; ++i)
            {
                // IMM interpolates the pivot in parent space. Open Brush applies the
                // change since the first pose to the drawing, cancelling that pivot.
                var world = parent * ConvertSQTransformMatrix(keys[i].Value, includeFlip: true) * pivot;
                var rotation = Quaternion.LookRotation(world.GetColumn(2), world.GetColumn(1));
                var pose = TrTransform.TR(world.GetColumn(3), rotation);
                // A Hermite segment with zero tangents is exactly Smoothstep.
                positions[i] = new CameraPathPositionKnotMetadata { Xf = pose, TangentMagnitude = 0f };
                rotations[i] = new CameraPathRotationKnotMetadata { Xf = pose, PathTValue = i };
            }
            var easing = MotionEasing(keys);
            return new CameraPathMetadata
            {
                PathKnots = positions, RotationKnots = rotations, SmoothRotationKeys = true,
                MotionTimes = CameraPath.ValidateMotionTimes(keys.Select(k => k.Time).ToArray(), easing),
                MotionEasing = easing,
                FovKnots = Array.Empty<CameraPathFovKnotMetadata>(),
                SpeedKnots = Array.Empty<CameraPathSpeedKnotMetadata>()
            };
        }

        private static void NotifyImport(string message)
        {
            // API imports can also run without the controller console.
            if (ControllerConsoleScript.m_Instance != null)
                ControllerConsoleScript.m_Instance.AddNewLine($"Quill import: {message}", bNotify: true);
        }

        // By default keep every source frame editable even when the playback rates differ.
        internal static void ImportPaintAnimation(SQ.LayerGroup root, Matrix4x4 parentWorld,
            int maxStrokes, string layerName, string projectPath,
            Dictionary<string, ReferenceImage> imageCache, string imageDirectory, string soundDirectory,
            bool fromImm = false, bool sampleAtSketchRate = false, List<string> notices = null)
        {
            var manager = App.Scene.animationUI_manager;
            if (manager == null || manager.GetTimelineLength() == 0 || manager.GetChanging())
            {
                Debug.LogWarning("[OB_QUILL_ANIMATION] Open a sketch and stop playback before importing paint.");
                NotifyImport("Open a sketch and stop playback first.");
                return;
            }

            var tracks = new List<ImportPaintAnimationCommand.PaintTrack>();
            int strokeCount = 0;
            var changedRates = new SortedSet<int>();
            bool resampled = false;
            var omitted = new Dictionary<string, (int Count, string Example)>();
            var toScene = App.Scene.transform.worldToLocalMatrix;

            // Bound the warning to one example per reason, even for large hierarchies.
            void Omit(SQ.Layer layer, string reason)
            {
                if (omitted.TryGetValue(reason, out var entry))
                {
                    omitted[reason] = (entry.Count + 1, entry.Example);
                    return;
                }
                string name = string.IsNullOrWhiteSpace(layer.Name) ? "(unnamed)" : layer.Name;
                omitted.Add(reason, (1, name.Length <= 64 ? name : $"{name.Substring(0, 64)}…"));
            }

            // Read the source hierarchy without changing native widget conversion.
            T ConstantValue<T>(SQ.Layer layer, string reason, List<SQ.Keyframe<T>> channel, T fallback)
            {
                if (channel == null || channel.Count == 0) return fallback;
                if (IsConstant(channel)) return channel[0].Value;
                Omit(layer, reason);
                return fallback;
            }

            void Visit(SQ.Layer layer, Matrix4x4 parent, float parentOpacity, bool include, float timelineTicks,
                (CameraPathMetadata Path, int Frames) inherited = default,
                List<SQ.Keyframe<bool>>[] groupMasks = null, SQ.Keyframe<float>[] groupOpacity = null)
            {
                if (layer == null || (!layer.Visible && !fromImm)) return;
                include |= string.Equals(layer.Name, layerName, StringComparison.OrdinalIgnoreCase);
                if (!include && !LayerContainsName(layer, layerName)) return;

                var keys = layer.Animation?.Keys;
                bool changingVisibility = keys?.Visibility?.Count > 1 ||
                    (keys?.Visibility?.Count == 1 && keys.Visibility[0].Time > 0);
                bool hasOffset = keys?.Offset?.Count > 1 ||
                    (keys?.Offset?.Count == 1 && (keys.Offset[0].Time > 0 || keys.Offset[0].Value != 0)) ||
                    (layer.Animation?.StartOffset ?? 0) != 0;
                double startOffset = layer.Animation?.StartOffset ?? 0;
                bool hasCycle = layer is SQ.LayerPaint timed && timed.Frames.Count > 1 && timed.Framerate > 0;
                bool samplePaint = hasCycle && (changingVisibility || hasOffset) &&
                    startOffset >= 0 && startOffset <= int.MaxValue &&
                    keys?.Offset?.Any(k => k.Value < 0 || k.Time < 0) != true &&
                    keys?.Visibility?.Any(k => k.Time < 0) != true;
                double parentFrames = Math.Ceiling((double)timelineTicks * manager.PlaybackFrameRate / kQuillTicksPerSecond);
                bool timedParent = parentFrames >= 2 && parentFrames <= (1 << 24);
                bool hasStill = timedParent && IsStillLayer(layer);
                bool timedSound = timedParent && changingVisibility && layer is SQ.LayerSound;
                bool sharedClock = timedParent && layer is SQ.LayerGroup && layer.Animation?.Timeline != true;
                bool timedGroup = sharedClock && changingVisibility;
                bool sampleVisibility = timedSound || timedGroup || (changingVisibility && (samplePaint || hasStill));
                // The IMM reader captures GetVisible() at one instant. A layer
                // can be hidden then and still have a later visible exposure.
                // Keep a hidden snapshot hidden if we cannot evaluate its keys.
                if (!layer.Visible && !sampleVisibility) return;
                if (sampleVisibility && !keys.Visibility.Any(key => key.Value)) return;
                if (!sampleVisibility)
                {
                    if (changingVisibility) Omit(layer, "visibility keys");
                    else if (keys?.Visibility?.Count == 1 && !keys.Visibility[0].Value) return;
                }
                var opacities = StepKeys(hasCycle || hasStill || sharedClock ? keys?.Opacity : null);
                var poses = StepKeys(hasCycle || hasStill ? keys?.Transform : null);
                float localOpacity = opacities.Length == 0
                    ? ConstantValue(layer, "opacity keys", keys?.Opacity, layer.Opacity) : opacities[0].Value;
                float opacity = parentOpacity * localOpacity;
                if (opacities.Length == 0 && !(opacity > 0f)) return;
                int motionFrames = MotionDuration(layer, timelineTicks, manager.PlaybackFrameRate);
                var local = motionFrames > 0 ? keys.Transform[0].Value :
                    poses.Length == 0 ? ConstantValue(layer, "transform keys", keys?.Transform, layer.Transform)
                    : poses[0].Value;
                var world = parent * ConvertSQTransformMatrix(local, includeFlip: true);
                var motion = motionFrames > 0
                    ? CreateMotion(layer, parent, (int)MotionEndTick(motionFrames, manager.PlaybackFrameRate))
                    : null;
                if (inherited.Path != null)
                {
                    if (CanInheritMotion(layer))
                    {
                        // Each CreateWidgetCommand builds its own knots from this metadata.
                        // The path delta moves the entire child, including its local offset.
                        (motion, motionFrames) = inherited;
                    }
                    else
                    {
                        // Keep the child's own animation if the two cannot share a hold.
                        Omit(layer, "inherited group motion");
                    }
                }
                if (keys?.Action?.Count > 0) Omit(layer, "actions");
                if (hasOffset && !samplePaint) Omit(layer, "time offsets");
                // Nested timelines have their own clock. A moving hold and a
                // playing sound also need continuity across hidden intervals.
                bool separateClock = motion != null || layer is SQ.LayerSound ||
                    (layer is SQ.LayerGroup && layer.Animation?.Timeline == true);
                if (groupOpacity?.Length > 0 && separateClock)
                {
                    Omit(layer, "group opacity keys");
                    opacity *= groupOpacity[0].Value;
                    if (!(opacity > 0f)) return;
                    groupOpacity = null;
                }
                if (groupMasks != null && separateClock)
                {
                    Omit(layer, "group visibility keys");
                    // Fall back to frame zero. Never make an initially hidden
                    // sound audible for the full sketch.
                    if (groupMasks.Any(mask => StillPaintHolds(
                        0, 1, manager.PlaybackFrameRate, mask).First().Drawing < 0)) return;
                    groupMasks = null;
                }
                // Multiply fixed factors once. A zero first step can still become
                // visible later, so it must not become a fixed factor for children.
                float fixedOpacity = opacities.Length == 0 ? opacity : parentOpacity;
                opacities = MultiplyOpacitySteps(groupOpacity, opacities);
                if (layer is SQ.LayerGroup group)
                {
                    if (group.Animation?.Timeline == true) timelineTicks = group.Animation.Duration;
                    if (timedGroup)
                        groupMasks = groupMasks == null ? new[] { keys.Visibility } :
                            groupMasks.Append(keys.Visibility).ToArray();
                    foreach (var child in group.Children)
                        Visit(child, world, fixedOpacity, include, timelineTicks,
                            (motion, motionFrames), groupMasks, opacities);
                    return;
                }
                bool timedStill = hasStill && (changingVisibility || groupMasks != null ||
                    poses.Length > 0 || opacities.Length > 0);
                // Defer file access and widget creation until all paint tables have passed
                // validation. A 360 picture would change the sketch skybox outside this edit.
                if (layer is SQ.LayerPicture picture && picture.PictureType == SQ.PictureType.TwoD)
                {
                    var images = new ImportPaintAnimationCommand.PaintTrack(picture.Name ?? "Picture");
                    images.Motion = motion;
                    // Reuse this layer's pixels across holds, including embedded
                    // IMM pictures with no cross-layer cache key.
                    ReferenceImage layerImage = null;
                    var exposures = timedStill
                        ? StillPaintHolds(0, (int)parentFrames, manager.PlaybackFrameRate, keys?.Visibility)
                        : new[] { (Drawing: 0, Duration: Math.Max(1, motionFrames)) };
                    if (groupMasks != null)
                        foreach (var mask in groupMasks)
                            exposures = ApplyGroupVisibility(exposures, manager.PlaybackFrameRate, mask);
                    foreach (var exposure in ApplyPaintSteps(
                        exposures, manager.PlaybackFrameRate, local, 1f, poses, opacities))
                    {
                        float alpha = fixedOpacity * exposure.Opacity;
                        if (exposure.Drawing < 0 || !(alpha > 0f))
                        {
                            images.AddBlank(exposure.Duration);
                            continue;
                        }
                        var transform = poses.Length == 0 ? world :
                            parent * ConvertSQTransformMatrix(exposure.Pose, includeFlip: true);
                        images.AddWidget(exposure.Duration, canvas =>
                        {
                            var widget = CreateImageWidgetFromQuillLayer(picture, transform, canvas,
                                imageCache, projectPath, imageDirectory, alpha, layerImage);
                            if (widget != null) layerImage = widget.ReferenceImage;
                            return widget;
                        });
                    }
                    if (images.HasExposures) tracks.Add(images);
                    return;
                }
                if (layer is SQ.LayerSound sound)
                {
                    var sounds = new ImportPaintAnimationCommand.PaintTrack(sound.Name ?? "Sound");
                    // Keep one controller for the entire move. Splitting audio
                    // at transform keys would restart the clip on each drawing.
                    sounds.Motion = motion;
                    var cues = timedSound
                        ? StillPaintHolds(0, (int)parentFrames, manager.PlaybackFrameRate,
                            keys.Visibility, restartOnVisibleKey: true)
                        : new[] { (Drawing: 0, Duration: Math.Max(1, motionFrames)) };
                    // Resolve embedded audio once. Each cue owns its playback position.
                    SoundClip clip = null;
                    foreach (var cue in cues)
                    {
                        if (cue.Drawing < 0)
                        {
                            sounds.AddBlank(cue.Duration);
                            continue;
                        }
                        sounds.AddWidget(cue.Duration, canvas =>
                        {
                            var widget = CreateSoundWidgetFromQuillLayer(
                                sound, world, canvas, projectPath, soundDirectory, opacity, clip);
                            if (widget != null)
                            {
                                widget.IsAnimationCue = timedSound;
                                clip = widget.SoundClip;
                            }
                            return widget;
                        });
                    }
                    if (sounds.HasExposures) tracks.Add(sounds);
                    return;
                }
                if (!(layer is SQ.LayerPaint paint))
                {
                    if (layer is SQ.LayerPicture) Omit(layer, "non-flat pictures");
                    if (layer is SQ.LayerModel) Omit(layer, "models");
                    if (layer is SQ.LayerCamera) Omit(layer, "cameras");
                    if (layer is SQ.LayerViewpoint) Omit(layer, "viewpoints");
                    return;
                }

                var track = new ImportPaintAnimationCommand.PaintTrack(paint.Name ?? "Paint")
                {
                    HasSourceCycle = paint.Frames.Count > 1
                };
                if (paint.Frames.Count == 0 && paint.Drawings.Count > 1)
                    throw new InvalidDataException($"Layer {track.Name} has drawings but no frame table.");
                bool resample = sampleAtSketchRate && hasCycle && paint.Framerate != manager.PlaybackFrameRate &&
                    (samplePaint || (!changingVisibility && !hasOffset));
                int stepRate = resample || timedStill || paint.Framerate <= 0
                    ? manager.PlaybackFrameRate : paint.Framerate;
                var holds = AnimationTimelineOperations.EnumerateDrawingHolds(
                    paint.Frames, paint.Drawings.Count,
                    sampleOrder: resample || samplePaint ? SamplePaintAtRate(paint, stepRate) : null);
                if (timedStill)
                {
                    // Enumerate the original hold first so a malformed drawing index
                    // cannot be masked by an entirely hidden sequence.
                    holds = holds.SelectMany(h => StillPaintHolds(
                        h.Drawing, (int)parentFrames, stepRate, keys?.Visibility));
                }
                if (groupMasks != null)
                    foreach (var mask in groupMasks)
                        holds = ApplyGroupVisibility(holds, stepRate, mask);
                var fixedPose = toScene * world;
                foreach (var hold in ApplyPaintSteps(holds, stepRate, local, 1f, poses, opacities))
                {
                    float holdOpacity = fixedOpacity * hold.Opacity;
                    if (hold.Drawing < 0 || !(holdOpacity > 0f))
                    {
                        track.AddBlank(hold.Duration);
                        continue;
                    }
                    var toLayer = poses.Length == 0 ? fixedPose :
                        toScene * (parent * ConvertSQTransformMatrix(hold.Pose, includeFlip: true));
                    var drawing = paint.Drawings[hold.Drawing];
                    if (drawing?.Data?.Strokes == null)
                        throw new InvalidDataException($"Missing drawing data in {track.Name}.");
                    var strokes = new List<Stroke>();
                    foreach (var source in drawing.Data.Strokes)
                    {
                        var stroke = ConvertStroke(source, null, toLayer, holdOpacity);
                        if (stroke == null)
                        {
                            Omit(layer, "unsupported or incomplete strokes");
                            continue;
                        }
                        if (maxStrokes > 0 && strokeCount >= maxStrokes)
                            throw new InvalidDataException($"Animation exceeds the stroke limit ({maxStrokes}).");
                        strokes.Add(stroke);
                        strokeCount++;
                    }
                    if (motionFrames > 0 && strokes.Count > 0)
                    {
                        track.Motion = motion;
                        track.AddPaint(motionFrames, strokes);
                    }
                    else track.AddPaint(hold.Duration, strokes);
                }
                if (!track.HasExposures) return;
                if (hasCycle && paint.Framerate != manager.PlaybackFrameRate)
                {
                    if (resample) resampled = true;
                    else changedRates.Add(paint.Framerate);
                }
                tracks.Add(track);
            }

            // Convert and validate every selected table before changing the sketch.
            try
            {
                Visit(root, parentWorld, 1f, string.IsNullOrEmpty(layerName), 0f);
            }
            catch (Exception error) when (error is InvalidDataException || error is ArgumentOutOfRangeException)
            {
                Debug.LogWarning($"[OB_QUILL_ANIMATION] No layers imported. {error.Message}");
                NotifyImport($"No layers imported. {error.Message}");
                return;
            }
            notices ??= new List<string>();
            if (omitted.Count > 0)
            {
                var details = omitted.Select(pair =>
                    $"{pair.Key} ({pair.Value.Count}, first layer '{pair.Value.Example}')");
                Debug.LogWarning($"[OB_QUILL_ANIMATION] Omitted {string.Join(", ", details)}.");
                notices.Add($"Skipped {string.Join(", ", omitted.Keys)}.");
            }
            if (tracks.Count == 0)
            {
                Debug.LogWarning("[OB_QUILL_ANIMATION] No matching visible paint, flat picture or sound layers.");
                notices.Insert(0, "No matching visible layers.");
                NotifyImport(string.Join(" ", notices));
                return;
            }
            try
            {
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ImportPaintAnimationCommand(manager, tracks));
            }
            catch (InvalidDataException error)
            {
                Debug.LogWarning($"[OB_QUILL_ANIMATION] No layers imported. {error.Message}");
                NotifyImport($"No layers imported. {error.Message}");
                return;
            }

            // Report the actual timing policy only once the import command succeeds.
            if (changedRates.Count > 0)
            {
                string rates = string.Join(", ", changedRates);
                string timing = $"Playing {rates} fps paint at {manager.PlaybackFrameRate} fps. Playback speed may differ.";
                notices.Add(timing);
                Debug.LogWarning($"[OB_QUILL_ANIMATION] {timing}");
            }
            if (resampled)
            {
                string timing = $"Resampled paint to {manager.PlaybackFrameRate} fps. Frames may repeat or be skipped.";
                notices.Add(timing);
                Debug.Log($"[OB_QUILL_ANIMATION] {timing}");
            }
            if (notices.Count > 0) NotifyImport(string.Join(" ", notices));
        }
    }
}
