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

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TiltBrush.FrameAnimation;
using SQ = SharpQuill;

namespace TiltBrush.Tests
{
    internal class TestAnimationTimelineOperations
    {
        [Test]
        public void QuillGapsMergeWithoutSwallowingAnAuthoredEmptyDrawing()
        {
            var track = new ImportPaintAnimationCommand.PaintTrack("Masked");
            track.AddBlank(2);
            track.AddBlank(3);
            Assert.IsFalse(track.HasExposures);
            track.AddPaint(1, new List<Stroke>());
            track.AddBlank(2);
            Assert.IsTrue(track.HasExposures);
            CollectionAssert.AreEqual(new[] { 5, 1, 2 }, track.Holds.Select(h => h.Duration));
        }

        [Test]
        public void ImportedDrawingHoldsPreserveInsertedAndRevisitedKeys()
        {
            var holds = AnimationTimelineOperations.EnumerateDrawingHolds(
                new[] { 2, 2, 0, 1, 1, 2 }, 3);
            CollectionAssert.AreEqual(new[] { (2, 2), (0, 1), (1, 2), (2, 1) }, holds);
            CollectionAssert.AreEqual(new[] { (0, 1), (1, 2), (2, 3) },
                AnimationTimelineOperations.EnumerateDrawingHolds(new[] { 2, 2, 0, 1, 1, 2 }, 3, 2));
            CollectionAssert.AreEqual(new[] { (0, 1) },
                AnimationTimelineOperations.EnumerateDrawingHolds(new int[0], 1));
            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                AnimationTimelineOperations.EnumerateDrawingHolds(new[] { 0, -1 }, 1).ToList());
            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                AnimationTimelineOperations.EnumerateDrawingHolds(new[] { 0, 1 }, 1).ToList());
        }

        [Test]
        public void PaintVisibilityRestartsTheSourceClockAndKeepsHiddenIntervalsBlank()
        {
            var paint = new SQ.LayerPaint("Ink") { Framerate = 10 };
            paint.Frames.AddRange(new[] { 0, 0, 1, 1, 2, 2, 3, 3 });
            var keys = paint.Animation.Keys;
            keys.Visibility.Clear();
            keys.Visibility.Add(new SQ.Keyframe<bool>(1260, true, SQ.Interpolation.None));
            keys.Visibility.Add(new SQ.Keyframe<bool>(3780, false, SQ.Interpolation.None));
            keys.Visibility.Add(new SQ.Keyframe<bool>(6300, true, SQ.Interpolation.None));
            keys.Offset.Add(new SQ.Keyframe<int>(7560, 2520, SQ.Interpolation.None));
            var holds = AnimationTimelineOperations.EnumerateDrawingHolds(
                paint.Frames, 4, sampleOrder: Quill.SamplePaintFrames(paint));
            CollectionAssert.AreEqual(new[] { (-1, 1), (0, 2), (-1, 2), (0, 1), (1, 1), (2, 1) }, holds);
            paint.Frames[3] = -1;
            Assert.Throws<System.ArgumentOutOfRangeException>(() => holds.ToList());
        }

        [Test]
        public void QuillHttpSamplingCanOmitLayerAndChapterWithoutShiftingArguments()
        {
            var method = typeof(ApiMethods).GetMethod(nameof(ApiMethods.LoadQuill));
            var endpoint = (ApiEndpoint)System.Attribute.GetCustomAttribute(method, typeof(ApiEndpoint));
            endpoint.parameterInfo = method.GetParameters();
            CollectionAssert.AreEqual(new object[] { "demo.imm", 0, true, null, -1, true },
                endpoint.DecodeParams("demo.imm,0,true,,,true"));
            CollectionAssert.AreEqual(new object[] { "demo.imm", 0, true, "Ink", -1, false },
                endpoint.DecodeParams("demo.imm,0,true,Ink"));
            var legacy = new ApiEndpoint("legacy", "") { parameterInfo = endpoint.parameterInfo };
            CollectionAssert.AreEqual(legacy.DecodeParams("demo.imm,0,true"), legacy.DecodeParams("demo.imm,,0,true"));
        }

        [Test]
        public void SamplingOnePaintCycleAtSketchRateKeepsElapsedTimeAndCueOffsets()
        {
            var paint = new SQ.LayerPaint("Ink") { Framerate = 24 };
            paint.Frames.AddRange(Enumerable.Range(0, 24));
            CollectionAssert.AreEqual(paint.Frames, Quill.SamplePaintFrames(paint));
            CollectionAssert.AreEqual(new[] { 0, 3, 6, 9, 12, 15, 18, 21 }, Quill.SamplePaintAtRate(paint, 8));
            paint.Animation.Keys.Visibility.Clear();
            paint.Animation.Keys.Visibility.Add(new SQ.Keyframe<bool>(1575, true, SQ.Interpolation.None));
            paint.Animation.StartOffset = 525;
            CollectionAssert.AreEqual(new[] { -1, 1, 4, 7, 10, 13, 16, 19 }, Quill.SamplePaintAtRate(paint, 8));
            var slow = new SQ.LayerPaint("Slow") { Framerate = 3 };
            slow.Frames.AddRange(new[] { 0, 1 });
            var holds = AnimationTimelineOperations.EnumerateDrawingHolds(
                slow.Frames, 2, sampleOrder: Quill.SamplePaintAtRate(slow, 8));
            CollectionAssert.AreEqual(new[] { (0, 3), (1, 3) }, holds);
        }

        [Test]
        public void PaintOffsetsWrapUntilTheRepeatLimitThenHoldTheLastFrame()
        {
            var paint = new SQ.LayerPaint("Ink") { Framerate = 16 };
            paint.Frames.AddRange(new[] { 0, 1, 2, 3 });
            paint.Animation.StartOffset = 1575; // Exactly two frames at 16 fps.
            CollectionAssert.AreEqual(new[] { 2, 3, 0, 1 }, Quill.SamplePaintFrames(paint));
            paint.MaxRepeatCount = 1;
            CollectionAssert.AreEqual(new[] { 2, 3, 3, 3 }, Quill.SamplePaintFrames(paint));
        }

        [Test]
        public void PaintStepsSplitOnlyAtSampledChangesAndAdvanceThroughBlanks()
        {
            var pose = SQ.Transform.Identity;
            pose.Scale = 2;
            var holds = new[] { (0, 4), (-1, 2), (0, 2) };
            var poses = new[]
            {
                new SQ.Keyframe<SQ.Transform>(0, SQ.Transform.Identity, SQ.Interpolation.None),
                new SQ.Keyframe<SQ.Transform>(1261, pose, SQ.Interpolation.None),
                new SQ.Keyframe<SQ.Transform>(3780, pose, SQ.Interpolation.None)
            };
            var opacity = new[]
            {
                new SQ.Keyframe<float>(0, 1f, SQ.Interpolation.None),
                // Both early keys sample on frame one and cancel out.
                new SQ.Keyframe<float>(1, 0.3f, SQ.Interpolation.None),
                new SQ.Keyframe<float>(1260, 1f, SQ.Interpolation.None),
                new SQ.Keyframe<float>(2520, 0.5f, SQ.Interpolation.None),
                new SQ.Keyframe<float>(6300, 0.25f, SQ.Interpolation.None)
            };
            var result = Quill.ApplyPaintSteps(holds, 10, SQ.Transform.Identity, 1f, poses, opacity);
            CollectionAssert.AreEqual(new[] { (0, 2, 1f, 1f), (0, 2, 2f, 0.5f), (-1, 2, 2f, 0f), (0, 2, 2f, 0.25f) },
                result.Select(h => (h.Drawing, h.Duration, h.Pose.Scale, h.Opacity)));
        }

        [Test]
        public void GroupOpacityMultipliesStepsAtSharedAndIndependentKeys()
        {
            SQ.Keyframe<float> Step(int tick, float value) =>
                new SQ.Keyframe<float>(tick, value, SQ.Interpolation.None);
            var folder = new[] { Step(0, 0f), Step(1575, .5f), Step(6300, 1f) };
            var child = new[] { Step(800, 1f), Step(1575, .5f), Step(3150, .25f) };
            var opacity = Quill.MultiplyOpacitySteps(folder, child);
            var holds = Quill.ApplyPaintSteps(new[] { (0, 6) }, 8, SQ.Transform.Identity, 1f,
                System.Array.Empty<SQ.Keyframe<SQ.Transform>>(), opacity);
            CollectionAssert.AreEqual(new[] { (1, 0f), (1, .25f), (2, .125f), (2, .25f) },
                holds.Select(h => (h.Duration, h.Opacity)));
        }

        [Test]
        public void MotionSupportsOpenAndClosedPathsWithIncreasingTimesAndFixedScale()
        {
            var paint = new SQ.LayerPaint("Motion", addDrawing: true);
            var pose = SQ.Transform.Identity;
            var middle = pose;
            middle.Translation = new SQ.Vector3(2, 0, 0);
            var keys = paint.Animation.Keys.Transform;
            keys.Add(new SQ.Keyframe<SQ.Transform>(0, pose, SQ.Interpolation.Smoothstep));
            keys.Add(new SQ.Keyframe<SQ.Transform>(18900, middle, SQ.Interpolation.Smoothstep));
            keys[0].Time = 6300;
            Assert.AreEqual(24, Quill.MotionDuration(paint, 37800, 8));
            var padded = Quill.MotionKeys(keys, 37800);
            CollectionAssert.AreEqual(new[] { 0, 6300, 18900, 37800 }, padded.Select(k => k.Time));
            CollectionAssert.AreEqual(new[] { pose, pose, middle, middle }, padded.Select(k => k.Value));
            Assert.AreEqual(2, keys.Count);
            keys[0].Time = 0;
            Assert.AreEqual(12, Quill.MotionDuration(paint, 18900, 8));
            keys.Add(new SQ.Keyframe<SQ.Transform>(37800, pose, SQ.Interpolation.None));
            Assert.AreEqual(24, Quill.MotionDuration(paint, 37800, 8));
            var group = new SQ.LayerGroup();
            group.Animation.Keys.Transform.AddRange(keys);
            Assert.AreEqual(24, Quill.MotionDuration(group, 37800, 8));
            Assert.IsFalse(Quill.CanInheritMotion(paint));
            var child = new SQ.LayerPaint("Child", addDrawing: true);
            child.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(100, 0.5f, SQ.Interpolation.Linear));
            child.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(200, 0.5f, SQ.Interpolation.None));
            child.Animation.Keys.Transform.Add(new SQ.Keyframe<SQ.Transform>(100, middle, SQ.Interpolation.None));
            child.Animation.Keys.Transform.Add(new SQ.Keyframe<SQ.Transform>(200, middle, SQ.Interpolation.None));
            Assert.IsTrue(Quill.CanInheritMotion(child));
            child.Animation.Keys.Opacity[1].Value = 1f;
            Assert.IsFalse(Quill.CanInheritMotion(child));
            child.Animation.Keys.Opacity.Clear();
            child.Frames.Add(0);
            Assert.IsFalse(Quill.CanInheritMotion(child));
            var sound = new SQ.LayerSound { SoundType = SQ.SoundType.Positional };
            sound.Animation.Keys.Transform.AddRange(keys);
            Assert.AreEqual(24, Quill.MotionDuration(sound, 37800, 8));
            sound.SoundType = SQ.SoundType.Flat;
            Assert.AreEqual(0, Quill.MotionDuration(sound, 37800, 8));
            var picture = new SQ.LayerPicture { PictureType = SQ.PictureType.TwoD };
            picture.Animation.Keys.Transform.AddRange(keys);
            Assert.AreEqual(24, Quill.MotionDuration(picture, 37800, 8));
            picture.PictureType = SQ.PictureType.ThreeSixty_Equirect_Mono;
            Assert.AreEqual(0, Quill.MotionDuration(picture, 37800, 8));
            Assert.AreEqual(0, Quill.MotionDuration(paint, 37799, 8));
            int rounded = Quill.MotionDuration(paint, 42000, 8);
            Assert.AreEqual(27, rounded);
            var aligned = Quill.MotionKeys(keys, (int)Quill.MotionEndTick(rounded, 8));
            CollectionAssert.AreEqual(new[] { 0, 18900, 37800, 42525 }, aligned.Select(k => k.Time));
            Assert.AreEqual(aligned[^2].Value, aligned[^1].Value);
            keys[1].Time = 9450;
            Assert.AreEqual(24, Quill.MotionDuration(paint, 37800, 8));
            keys[1].Time = 37800;
            Assert.AreEqual(0, Quill.MotionDuration(paint, 37800, 8));
            keys[1].Time = 18900;
            middle.Scale = 2f;
            keys[1].Value = middle;
            Assert.AreEqual(0, Quill.MotionDuration(paint, 37800, 8));
            keys.RemoveAt(2);
            Assert.AreEqual(0, Quill.MotionDuration(paint, 18900, 8));
        }

        [Test]
        public void UnevenMotionReachesEachPoseAtItsAuthoredTime()
        {
            var times = CameraPath.ValidateMotionTimes(new[] { 0, 9450, 37800 });
            Assert.AreEqual(0.25f, CameraPath.MotionProgress(1, 8, times));
            Assert.AreEqual(0.5f, CameraPath.MotionProgress(2, 8, times));
            Assert.AreEqual(0.75f, CameraPath.MotionProgress(5, 8, times));
            Assert.AreEqual(1f, CameraPath.MotionProgress(8, 8, times));
            Assert.IsNull(CameraPath.ValidateMotionTimes(new[] { 0, 1, 2 }));
            Assert.IsNull(CameraPath.ValidateMotionTimes(new[] { 0, 3, 3 }));
            Assert.IsNull(CameraPath.ValidateMotionTimes(new[] { 0, 3, 2 }));
            Assert.AreEqual(0.625f, CameraPath.MotionProgress(5, 8, null));
        }

        [Test]
        public void SteppedSpeakerMovesWithoutRestartingAndMixedMotionHoldsUntilTheKey()
        {
            var speaker = new SQ.LayerSound { SoundType = SQ.SoundType.Positional };
            var pose = SQ.Transform.Identity;
            var moved = pose;
            moved.Translation = new SQ.Vector3(1, 0, 0);
            var keys = speaker.Animation.Keys.Transform;
            keys.Add(new SQ.Keyframe<SQ.Transform>(0, pose, SQ.Interpolation.None));
            keys.Add(new SQ.Keyframe<SQ.Transform>(6300, moved, SQ.Interpolation.Linear));
            Assert.AreEqual(4, Quill.MotionDuration(speaker, 6300, 8));
            var paint = new SQ.LayerPaint("Held", addDrawing: true);
            paint.Animation.Keys.Transform.AddRange(keys);
            Assert.AreEqual(0, Quill.MotionDuration(paint, 6300, 8));
            paint.Animation.Keys.Transform.Add(new SQ.Keyframe<SQ.Transform>(12600, pose, SQ.Interpolation.None));
            Assert.AreEqual(8, Quill.MotionDuration(paint, 12600, 8));
            var curves = Quill.MotionEasing(paint.Animation.Keys.Transform);
            int[] times = { 0, 6300, 12600 };
            Assert.AreEqual(0f, CameraPath.MotionProgress(3.99f, 8, times, curves));
            Assert.AreEqual(0.5f, CameraPath.MotionProgress(4, 8, times, curves));
            Assert.AreEqual(0.75f, CameraPath.MotionProgress(6, 8, times, curves));

            int[] lateKey = { 0, 7875, 9450 };
            Assert.AreEqual(0f, CameraPath.MotionProgress(4.999f, 6, lateKey, curves));
            Assert.AreEqual(0.5f, CameraPath.MotionProgress(5, 6, lateKey, curves));
        }

        [Test]
        public void MotionClockMatchesNativeInterpolationAfterHermiteAndSlerp()
        {
            var keys = new List<SQ.Keyframe<SQ.Transform>>
            {
                new(0, SQ.Transform.Identity, SQ.Interpolation.Linear),
                new(100, SQ.Transform.Identity, SQ.Interpolation.EaseIn),
                new(300, SQ.Transform.Identity, SQ.Interpolation.EaseOut),
                new(400, SQ.Transform.Identity, SQ.Interpolation.None)
            };
            var curves = Quill.MotionEasing(keys);
            var times = CameraPath.ValidateMotionTimes(new[] { 0, 100, 300, 400 }, curves);
            float Blend(float progress, int segment)
            {
                float t = 3 * CameraPath.MotionProgress(progress, 1, times, curves) - segment;
                return t * t * (3f - 2f * t);
            }
            Assert.AreEqual(0.25f, Blend(0.0625f, 0), 0.00001f);
            Assert.AreEqual(0.125f, Blend(0.5f, 1), 0.00001f);
            Assert.AreEqual(0.875f, Blend(0.875f, 2), 0.00001f);
            Assert.NotNull(CameraPath.ValidateMotionTimes(new[] { 0, 100 }, new[] { MotionEase.Linear }));
        }

        [Test]
        public void EmbeddedPicturesRequireCompleteRgbOrRgbaPixels()
        {
            var data = new SQ.PictureData { Width = 2, Height = 1, Pixels = new byte[6] };
            Assert.AreEqual(UnityEngine.TextureFormat.RGB24, Quill.PicturePixelFormat(data));
            data.Pixels = new byte[8];
            Assert.AreEqual(UnityEngine.TextureFormat.RGBA32, Quill.PicturePixelFormat(data));
            data.Pixels = new byte[7];
            Assert.Throws<System.IO.InvalidDataException>(() => Quill.PicturePixelFormat(data));
            data.Width = data.Height = int.MaxValue;
            Assert.Throws<System.IO.InvalidDataException>(() => Quill.PicturePixelFormat(data));
        }

        [Test]
        public void EmbeddedPicturesOnlyShareKnownSources()
        {
            var picture = new SQ.LayerPicture("Backdrop");
            Assert.IsNull(Quill.EmbeddedPictureCacheKey(picture));
            picture.DataFileOffset = 128;
            Assert.AreEqual("qbin:128", Quill.EmbeddedPictureCacheKey(picture));
            picture.ImportFilePath = @"Folder\Sample.PNG";
            Assert.AreEqual("path:folder/sample.png", Quill.EmbeddedPictureCacheKey(picture));
        }

        [Test]
        public void HiddenGroupsDoNotRestartChildPaintOrSplitUnchangedHolds()
        {
            var frames = new[] { (0, 3), (1, 2), (2, 3) };
            var group = new List<SQ.Keyframe<bool>>
            {
                new(0, true, SQ.Interpolation.None),
                new(1575, true, SQ.Interpolation.None),
                new(3150, false, SQ.Interpolation.None),
                new(9450, true, SQ.Interpolation.None)
            };
            var masked = Quill.ApplyGroupVisibility(frames, 8, group);
            CollectionAssert.AreEqual(new[] { (0, 2), (-1, 4), (2, 2) }, masked);
            var outer = new List<SQ.Keyframe<bool>> { new(11025, true, SQ.Interpolation.None) };
            CollectionAssert.AreEqual(new[] { (-1, 7), (2, 1) }, Quill.ApplyGroupVisibility(masked, 8, outer));
        }

        [Test]
        public void SingleDrawingUsesSparseParentVisibilityAtSketchRate()
        {
            var keys = new List<SQ.Keyframe<bool>>
            {
                new(1576, true, SQ.Interpolation.None),
                new(6300, false, SQ.Interpolation.None),
                new(12600, true, SQ.Interpolation.None)
            };
            keys.Add(new SQ.Keyframe<bool>(14175, true, SQ.Interpolation.None));
            var holds = Quill.StillPaintHolds(0, 1000000, 8, keys);
            CollectionAssert.AreEqual(new[] { (-1, 2), (0, 2), (-1, 4), (0, 999992) }, holds);
            var cues = Quill.StillPaintHolds(0, 12, 8, keys, restartOnVisibleKey: true);
            CollectionAssert.AreEqual(new[] { (-1, 2), (0, 2), (-1, 4), (0, 1), (0, 3) }, cues);
        }

        private static bool IsFilled(AnimationTimelineModel.FrameValue value) =>
            !value.DrawingId.IsEmpty || value.PathToken != null;

        private static AnimationTimelineModel.FrameValue Empty(long identity) =>
            new(AnimationDrawingId.Empty, spanIdentity: identity);

        private static AnimationTimelineModel.FrameValue Drawing(long id) =>
            new(new AnimationDrawingId(id));

        private static AnimationTimelineModel CreateModel(params AnimationTimelineModel.FrameValue[][] tracks)
        {
            var model = new AnimationTimelineModel();
            var ids = new List<int>();
            var visible = new List<bool>();
            var deleted = new List<bool>();
            var values = new List<IReadOnlyList<AnimationTimelineModel.FrameValue>>();
            for (int track = 0; track < tracks.Length; track++)
            {
                ids.Add(track + 1);
                visible.Add(true);
                deleted.Add(false);
                values.Add(tracks[track]);
            }
            model.Rebuild(ids, visible, deleted, values);
            return model;
        }

        [TestCase(1, true)]  // Insert into a hold.
        [TestCase(3, false)] // Append and pad the other track.
        [TestCase(2, false)] // Reuse a following empty exposure.
        public void AddFrameReplaysOriginalSparseRanges(int index, bool insert)
        {
            var model = CreateModel(new[] { Drawing(1), Drawing(1), Empty(10) }, new[] { Drawing(2) });
            var before = model.Tracks.SelectMany(t => t.Spans).ToArray();
            long nextId = 11;
            AnimationTimelineOperations.EmptyKeyInsertion edit = null;
            model.ApplyEdit(tracks => edit = AnimationTimelineOperations.InsertEmptyKey(
                tracks, 0, index, insert, () => Empty(nextId++), alignTracks: true));
            var after = model.Tracks.SelectMany(t => t.Spans).ToArray();
            Assert.AreEqual(model.Tracks[0].Length, model.Tracks[1].Length);
            for (int replay = 0; replay < 2; ++replay)
            {
                model.ApplyEdit(tracks => edit.Replay(tracks, forward: false));
                CollectionAssert.AreEqual(before, model.Tracks.SelectMany(t => t.Spans));
                model.ApplyEdit(tracks => edit.Replay(tracks, forward: true));
                CollectionAssert.AreEqual(after, model.Tracks.SelectMany(t => t.Spans));
            }
        }

        private static AnimationDrawingId ResolveDrawing(
            AnimationTimelineModel model, int track, int frame)
        {
            Assert.IsTrue(model.TryResolve(track, frame, out AnimationTimelineModel.Span span));
            return span.Value.DrawingId;
        }

        [Test]
        public void RemoveSpanTrimsTrailingEmptyDurationAndKeepsTracksAligned()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(1), Empty(1), Empty(1) },
                new[] { Empty(2), Drawing(2), Empty(2), Empty(2) });
            long nextEmpty = 10;

            model.ApplyEdit(tracks => AnimationTimelineOperations.RemoveSpan(
                tracks, 0, 0, 2, () => Empty(nextEmpty++), IsFilled));

            Assert.AreEqual(2, model.Length);
            Assert.AreEqual(2, model.Tracks[0].Length);
            Assert.AreEqual(2, model.Tracks[1].Length);
            Assert.AreEqual(new AnimationDrawingId(2), ResolveDrawing(model, 1, 1));
            Assert.IsTrue(ResolveDrawing(model, 0, 0).IsEmpty);
        }

        [Test]
        public void LegacyFrameLengthsExpandOnceWithStableKeyBoundaries()
        {
            long nextEmpty = 100;

            List<AnimationTimelineModel.FrameValue> frames =
                AnimationTimelineOperations.ExpandLegacyFrameLengths(
                    new[] { 3, 0, 2 }, () => Empty(nextEmpty++));

            Assert.AreEqual(6, frames.Count);
            Assert.AreEqual(100, frames[0].SpanIdentity);
            Assert.AreEqual(100, frames[2].SpanIdentity);
            Assert.AreEqual(101, frames[3].SpanIdentity);
            Assert.AreEqual(102, frames[4].SpanIdentity);
            Assert.AreEqual(102, frames[5].SpanIdentity);

            AnimationTimelineModel model = CreateModel(frames.ToArray());
            Assert.AreEqual(3, model.Tracks[0].Spans.Count);
            CollectionAssert.AreEqual(
                new[] { 3, 1, 2 }, model.Tracks[0].Spans.Select(span => span.Duration));
        }

        [Test]
        public void MoveHeldSpanRightThenLeftRestoresResolvedFrames()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(1) });
            AnimationTimelineModel.Snapshot original = model.CreateSnapshot();
            long nextEmpty = 20;

            model.ApplyEdit(tracks =>
            {
                Assert.IsTrue(AnimationTimelineOperations.MoveSpan(
                    tracks, 0, 0, 2, true, () => Empty(nextEmpty++), IsFilled,
                    out int movedTo));
                Assert.AreEqual(1, movedTo);
            });
            Assert.IsTrue(ResolveDrawing(model, 0, 0).IsEmpty);
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 1));
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 2));

            model.ApplyEdit(tracks =>
            {
                Assert.IsTrue(AnimationTimelineOperations.MoveSpan(
                    tracks, 0, 1, 2, false, () => Empty(nextEmpty++), IsFilled,
                    out int movedTo));
                Assert.AreEqual(0, movedTo);
            });

            AnimationTimelineModel restored = CreateModel(
                new[] { Drawing(9) });
            restored.Restore(original);
            for (int frame = 0; frame < restored.Length; frame++)
            {
                Assert.AreEqual(
                    ResolveDrawing(restored, 0, frame), ResolveDrawing(model, 0, frame));
            }
        }

        [Test]
        public void MoveIntoFilledDrawingFailsWithoutChangingTimeline()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(2) });
            AnimationTimelineModel.Snapshot before = model.CreateSnapshot();

            model.ApplyEdit(tracks => Assert.IsFalse(AnimationTimelineOperations.MoveSpan(
                tracks, 0, 0, 1, true, () => Empty(4), IsFilled, out _)));

            Assert.AreEqual(2, model.Length);
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 0));
            Assert.AreEqual(new AnimationDrawingId(2), ResolveDrawing(model, 0, 1));
            CollectionAssert.AreEquivalent(before.DrawingIds, model.CreateSnapshot().DrawingIds);
        }

        [Test]
        public void ExtendAgainstFilledFrameContinuesPrecedingDrawingOnEveryTrack()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(2) },
                new[] { Drawing(3), Drawing(4) });
            long nextEmpty = 30;

            model.ApplyEdit(tracks => AnimationTimelineOperations.ExtendSpan(
                tracks, 0, 0, 1, () => Empty(nextEmpty++), IsFilled));

            Assert.AreEqual(3, model.Length);
            Assert.AreEqual(3, model.Tracks[0].Length);
            Assert.AreEqual(3, model.Tracks[1].Length);
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 1));
            Assert.AreEqual(new AnimationDrawingId(3), ResolveDrawing(model, 1, 1));
            Assert.AreEqual(new AnimationDrawingId(4), ResolveDrawing(model, 1, 2));
        }

        [TestCase(3, 3)]
        [TestCase(3, 4)]
        [TestCase(0, 4)]
        [TestCase(3, 0)]
        public void ExtendPreservesOtherTrackHoldsAndBlankIntervals(int firstDrawing, int nextDrawing)
        {
            AnimationTimelineModel.FrameValue first = firstDrawing == 0 ? Empty(10) : Drawing(firstDrawing);
            AnimationTimelineModel.FrameValue next = nextDrawing == 0 ? Empty(11) : Drawing(nextDrawing);
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(2) },
                new[] { first, next });
            long nextEmpty = 30;

            model.ApplyEdit(tracks => AnimationTimelineOperations.ExtendSpan(
                tracks, 0, 0, 1, () => Empty(nextEmpty++), IsFilled));

            Assert.AreEqual(3, model.Length);
            Assert.AreEqual(first.DrawingId, ResolveDrawing(model, 1, 0));
            Assert.AreEqual(first.DrawingId, ResolveDrawing(model, 1, 1));
            Assert.AreEqual(next.DrawingId, ResolveDrawing(model, 1, 2));
            Assert.AreEqual(firstDrawing == nextDrawing ? 1 : 2, model.Tracks[1].Spans.Count);
            var locations = model.EnumerateSerializableDrawingLocations().ToList();
            Assert.AreEqual(locations.Count, locations.Select(location => location.DrawingId).Distinct().Count());
        }

        [Test]
        public void ExtendPadsShorterTracksWithoutResumingTheirEarlierDrawing()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(1), Drawing(2) },
                new[] { Drawing(3) });
            long nextEmpty = 30;

            model.ApplyEdit(tracks => AnimationTimelineOperations.ExtendSpan(
                tracks, 0, 0, 2, () => Empty(nextEmpty++), IsFilled));

            Assert.AreEqual(4, model.Length);
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 2));
            Assert.AreEqual(new AnimationDrawingId(2), ResolveDrawing(model, 0, 3));
            Assert.IsTrue(ResolveDrawing(model, 1, 2).IsEmpty);
        }

        [Test]
        public void ResizeHoldUsesAvailableTimeBeforeInsertingAcrossTracks()
        {
            var model = CreateModel(
                new[] { Drawing(1), Empty(1), Empty(2), Drawing(2) },
                new[] { Drawing(3), Drawing(4), Drawing(4), Drawing(5) });
            long nextEmpty = 30;
            model.ApplyEdit(tracks => AnimationTimelineOperations.ExtendSpan(
                tracks, 0, 0, 1, () => Empty(nextEmpty++), IsFilled, amount: 5));
            Assert.AreEqual(7, model.Length);
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 5));
            Assert.AreEqual(new AnimationDrawingId(2), ResolveDrawing(model, 0, 6));
            Assert.AreEqual(new AnimationDrawingId(4), ResolveDrawing(model, 1, 5));
            Assert.AreEqual(new AnimationDrawingId(5), ResolveDrawing(model, 1, 6));

            model.ApplyEdit(tracks => AnimationTimelineOperations.ReduceSpan(
                tracks, 0, 0, 6, () => Empty(nextEmpty++), IsFilled, amount: 4));
            Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 1));
            Assert.IsTrue(ResolveDrawing(model, 0, 2).IsEmpty);
            Assert.IsTrue(ResolveDrawing(model, 0, 5).IsEmpty);
            Assert.AreEqual(new AnimationDrawingId(2), ResolveDrawing(model, 0, 6));
            Assert.AreEqual(new AnimationDrawingId(5), ResolveDrawing(model, 1, 6));
        }

        [Test]
        public void DuplicateRangeUsesEmptyCellsThenInsertsAtCollision()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(1), Empty(1), Drawing(2) },
                new[] { Drawing(3), Empty(2), Empty(2), Empty(2) });
            long nextEmpty = 40;

            model.ApplyEdit(tracks => AnimationTimelineOperations.DuplicateRange(
                tracks, 0, 2, 2, Drawing(9), () => Empty(nextEmpty++), IsFilled));

            Assert.AreEqual(5, model.Length);
            Assert.AreEqual(new AnimationDrawingId(9), ResolveDrawing(model, 0, 2));
            Assert.AreEqual(new AnimationDrawingId(9), ResolveDrawing(model, 0, 3));
            Assert.AreEqual(new AnimationDrawingId(2), ResolveDrawing(model, 0, 4));
            Assert.AreEqual(5, model.Tracks[1].Length);
        }

        [Test]
        public void DemotingDrawingPreservesBoundariesAndFrameMetadata()
        {
            var drawing = new AnimationDrawingId(7);
            object path = new object();
            AnimationTimelineModel model = CreateModel(new[]
            {
                new AnimationTimelineModel.FrameValue(drawing, deleted: true),
                new AnimationTimelineModel.FrameValue(drawing, deleted: true),
                Drawing(2),
                new AnimationTimelineModel.FrameValue(
                    drawing, frameExists: false, pathToken: path)
            });
            long nextEmpty = 70;

            model.ApplyEdit(tracks => Assert.AreEqual(
                3, AnimationTimelineOperations.ReplaceDrawingWithEmptySpans(
                    tracks, drawing, () => Empty(nextEmpty++))));

            Assert.AreEqual(4, model.Length);
            Assert.AreEqual(3, model.Tracks[0].Spans.Count);
            Assert.AreEqual(2, model.Tracks[0].Spans[0].Duration);
            Assert.IsTrue(model.Tracks[0].Spans[0].Value.DrawingId.IsEmpty);
            Assert.IsTrue(model.Tracks[0].Spans[0].Value.Deleted);
            Assert.AreEqual(70, model.Tracks[0].Spans[0].Value.SpanIdentity);
            Assert.IsTrue(model.Tracks[0].Spans[2].Value.DrawingId.IsEmpty);
            Assert.IsFalse(model.Tracks[0].Spans[2].Value.FrameExists);
            Assert.AreSame(path, model.Tracks[0].Spans[2].Value.PathToken);
            Assert.AreEqual(71, model.Tracks[0].Spans[2].Value.SpanIdentity);
        }

        [Test]
        public void RepeatedSnapshotRestorePreservesStableDrawingIdsAndTrackState()
        {
            AnimationTimelineModel model = CreateModel(
                new[] { Drawing(1), Drawing(1), Empty(1) },
                new[] { Empty(2), Drawing(2), Drawing(2) });
            AnimationTimelineModel.Snapshot before = model.CreateSnapshot();
            long nextEmpty = 50;
            model.ApplyEdit(tracks =>
            {
                tracks[1].Visible = false;
                AnimationTimelineOperations.ReplaceRange(tracks, 0, 1, 2, Drawing(3));
                AnimationTimelineOperations.InsertEmptyKey(
                    tracks, 1, 3, false, () => Empty(nextEmpty++), alignTracks: true);
            });
            AnimationTimelineModel.Snapshot after = model.CreateSnapshot();

            for (int iteration = 0; iteration < 25; iteration++)
            {
                model.Restore(before);
                Assert.IsTrue(model.Tracks[1].Visible);
                Assert.AreEqual(new AnimationDrawingId(1), ResolveDrawing(model, 0, 1));
                model.Restore(after);
                Assert.IsFalse(model.Tracks[1].Visible);
                Assert.AreEqual(new AnimationDrawingId(3), ResolveDrawing(model, 0, 1));
            }
        }
    }
}
