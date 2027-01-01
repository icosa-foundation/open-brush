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
using System.Linq;

namespace TiltBrush.FrameAnimation
{
    /// Value-only timeline transformations shared by runtime commands and unit tests.
    public static class AnimationTimelineOperations
    {
        // Quill and IMM store one drawing index per frame. A drawing can
        // return after a gap, and inserted keys need not be in drawing order.
        internal static IEnumerable<(int Drawing, int Duration)> EnumerateDrawingHolds(
            IReadOnlyList<int> frames, int drawingCount, int firstFrame = 0, IEnumerable<int> sampleOrder = null)
        {
            if (frames == null) throw new ArgumentNullException(nameof(frames));
            if (drawingCount < 0) throw new ArgumentOutOfRangeException(nameof(drawingCount));
            if (frames.Count == 0 && drawingCount == 1) yield return (0, 1);
            if (firstFrame < 0 || (firstFrame != 0 && firstFrame >= frames.Count))
                throw new ArgumentOutOfRangeException(nameof(firstFrame));

            // Validate even drawings skipped by a visibility or offset key.
            for (int i = 0; i < frames.Count; ++i)
            {
                if ((uint)frames[i] >= (uint)drawingCount)
                    throw new ArgumentOutOfRangeException(nameof(frames),
                        $"Frame {i + 1} references drawing index {frames[i]} outside the drawing table.");
            }

            // Read one cycle, coalescing across wrap and key boundaries. Only the
            // sampler may supply -1 for a hidden frame, never the source table.
            IEnumerable<int> Cycle()
            {
                for (int i = firstFrame; i < frames.Count; ++i) yield return i;
                for (int i = 0; i < firstFrame; ++i) yield return i;
            }
            int drawing = -1;
            int duration = 0;
            foreach (int source in sampleOrder ?? Cycle())
            {
                int next = source == -1 ? -1 : frames[source];
                if (duration > 0 && next != drawing)
                {
                    yield return (drawing, duration);
                    duration = 0;
                }
                drawing = next;
                ++duration;
            }
            if (duration > 0) yield return (drawing, duration);
        }

        public static int GetContentLength(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            if (isFilled == null) throw new ArgumentNullException(nameof(isFilled));

            int lastFilledFrame = 0;
            foreach (AnimationTimelineModel.EditableTrack track in tracks)
            {
                foreach (AnimationTimelineModel.Span span in track.Frames.Spans)
                {
                    if (isFilled(span.Value))
                    {
                        lastFilledFrame = Math.Max(
                            lastFilledFrame, span.EndFrameExclusive - 1);
                    }
                }
            }
            return lastFilledFrame + 1;
        }

        public static void PadTracks(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks, int length,
            Func<AnimationTimelineModel.FrameValue> createEmpty)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            if (createEmpty == null) throw new ArgumentNullException(nameof(createEmpty));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));

            foreach (AnimationTimelineModel.EditableTrack track in tracks)
            {
                if (track.Frames.Count >= length) continue;
                AnimationTimelineModel.FrameValue emptyValue = createEmpty();
                track.Frames.InsertRepeat(
                    track.Frames.Count, length - track.Frames.Count, emptyValue);
            }
        }

        public static List<AnimationTimelineModel.FrameValue> ExpandLegacyFrameLengths(
            IReadOnlyList<int> frameLengths,
            Func<AnimationTimelineModel.FrameValue> createEmpty)
        {
            if (frameLengths == null) throw new ArgumentNullException(nameof(frameLengths));
            if (createEmpty == null) throw new ArgumentNullException(nameof(createEmpty));

            var frames = new List<AnimationTimelineModel.FrameValue>();
            foreach (int serializedLength in frameLengths)
            {
                int duration = Math.Max(1, serializedLength);
                AnimationTimelineModel.FrameValue empty = createEmpty();
                for (int frame = 0; frame < duration; frame++) frames.Add(empty);
            }
            return frames;
        }

        public static void NormalizeLength(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled,
            Func<AnimationTimelineModel.FrameValue> createEmpty)
        {
            int contentLength = GetContentLength(tracks, isFilled);
            foreach (AnimationTimelineModel.EditableTrack track in tracks)
            {
                if (track.Frames.Count > contentLength)
                {
                    track.Frames.RemoveRange(contentLength, track.Frames.Count - contentLength);
                }
            }
            PadTracks(tracks, contentLength, createEmpty);
        }

        public static void RemoveSpan(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int startFrame, int duration,
            Func<AnimationTimelineModel.FrameValue> createEmpty,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled)
        {
            ValidateSpan(tracks, trackIndex, startFrame, duration);
            tracks[trackIndex].Frames.ReplaceRange(
                startFrame, duration, createEmpty());
            NormalizeLength(tracks, isFilled, createEmpty);
        }

        public static bool MoveSpan(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int startFrame, int duration, bool moveRight,
            Func<AnimationTimelineModel.FrameValue> createEmpty,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled,
            out int newStartFrame)
        {
            ValidateSpan(tracks, trackIndex, startFrame, duration);
            AnimationTimelineModel.SparseFrameList frames = tracks[trackIndex].Frames;
            if (moveRight)
            {
                int followingFrame = startFrame + duration;
                if (followingFrame < frames.Count && isFilled(frames[followingFrame]))
                {
                    newStartFrame = startFrame;
                    return false;
                }

                AnimationTimelineModel.FrameValue moved = frames[startFrame];
                if (followingFrame >= frames.Count)
                {
                    frames[startFrame] = createEmpty();
                    frames.Add(moved);
                }
                else
                {
                    AnimationTimelineModel.FrameValue empty = frames[followingFrame];
                    frames[followingFrame] = moved;
                    frames[startFrame] = empty;
                }
                newStartFrame = startFrame + 1;
            }
            else
            {
                if (startFrame == 0 || isFilled(frames[startFrame - 1]))
                {
                    newStartFrame = startFrame;
                    return false;
                }

                int lastFrame = startFrame + duration - 1;
                AnimationTimelineModel.FrameValue empty = frames[startFrame - 1];
                frames[startFrame - 1] = frames[lastFrame];
                frames[lastFrame] = empty;
                newStartFrame = startFrame - 1;
            }

            NormalizeLength(tracks, isFilled, createEmpty);
            return true;
        }

        public sealed class EmptyKeyInsertion
        {
            private readonly List<(int trackId, int start, int duration, AnimationTimelineModel.FrameValue value)> m_Ranges = new();
            public bool ChangesTimeline => m_Ranges.Count != 0;

            internal void Insert(AnimationTimelineModel.EditableTrack track, int start, int duration,
                AnimationTimelineModel.FrameValue value)
            {
                track.Frames.InsertRepeat(start, duration, value);
                m_Ranges.Add((track.Id, start, duration, value));
            }

            public void Replay(IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks, bool forward)
            {
                if (m_Ranges.Count == 0) return;
                var byId = tracks.ToDictionary(track => track.Id);
                for (int i = 0; i < m_Ranges.Count; ++i)
                {
                    var range = m_Ranges[forward ? i : m_Ranges.Count - 1 - i];
                    var frames = byId[range.trackId].Frames;
                    if (forward) frames.InsertRepeat(range.start, range.duration, range.value);
                    else frames.RemoveRange(range.start, range.duration);
                }
            }
        }

        public static EmptyKeyInsertion InsertEmptyKey(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int frameIndex, bool insert,
            Func<AnimationTimelineModel.FrameValue> createEmpty,
            bool alignTracks)
        {
            ValidateTrack(tracks, trackIndex);
            AnimationTimelineModel.SparseFrameList frames = tracks[trackIndex].Frames;
            if (frameIndex < 0 || frameIndex > frames.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(frameIndex));
            }
            var insertion = new EmptyKeyInsertion();
            if (frameIndex == frames.Count || insert)
                insertion.Insert(tracks[trackIndex], frameIndex, 1, createEmpty());

            if (alignTracks)
            {
                int length = tracks.Max(track => track.Frames.Count);
                foreach (var track in tracks)
                {
                    int end = track.Frames.Count;
                    if (end < length) insertion.Insert(track, end, length - end, createEmpty());
                }
            }
            return insertion;
        }

        public static void ExtendSpan(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int startFrame, int duration,
            Func<AnimationTimelineModel.FrameValue> createEmpty,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled, int amount = 1)
        {
            ValidateSpan(tracks, trackIndex, startFrame, duration);
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            int insertIndex = startFrame + duration;
            var targetFrames = tracks[trackIndex].Frames;
            int available = CountAvailableFrames(targetFrames, insertIndex, amount, isFilled);
            int insertCount = amount - available;
            if (insertCount > int.MaxValue - tracks.Max(track => track.Frames.Count))
                throw new ArgumentOutOfRangeException(nameof(amount));
            if (available > 0)
            {
                targetFrames.ReplaceRange(insertIndex, available, targetFrames[startFrame]);
                insertIndex += available;
            }
            if (insertCount == 0) return;

            for (int currentTrack = 0; currentTrack < tracks.Count; currentTrack++)
            {
                AnimationTimelineModel.SparseFrameList frames = tracks[currentTrack].Frames;
                AnimationTimelineModel.FrameValue paddingValue = createEmpty();
                if (frames.Count < insertIndex)
                {
                    frames.InsertRepeat(
                        frames.Count, insertIndex - frames.Count, paddingValue);
                }
                // Inserting time continues the preceding exposure on every track,
                // including blank intervals, rather than splitting held drawings.
                AnimationTimelineModel.FrameValue addingValue = currentTrack == trackIndex
                    ? frames[startFrame]
                    : frames[insertIndex - 1];
                frames.InsertRepeat(insertIndex, insertCount, addingValue);
            }
        }

        public static bool ReduceSpan(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int startFrame, int duration,
            Func<AnimationTimelineModel.FrameValue> createEmpty,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled, int amount = 1)
        {
            ValidateSpan(tracks, trackIndex, startFrame, duration);
            if (amount <= 0 || amount >= duration) return false;
            // Vacate a single blank interval without pulling later drawings earlier.
            tracks[trackIndex].Frames.ReplaceRange(startFrame + duration - amount, amount, createEmpty());
            NormalizeLength(tracks, isFilled, createEmpty);
            return true;
        }

        public static void ReplaceRange(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int startFrame, int duration,
            AnimationTimelineModel.FrameValue value)
        {
            ValidateSpan(tracks, trackIndex, startFrame, duration);
            tracks[trackIndex].Frames.ReplaceRange(startFrame, duration, value);
        }

        public static int ReplaceDrawingWithEmptySpans(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            AnimationDrawingId drawingId,
            Func<AnimationTimelineModel.FrameValue> createEmpty)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            if (drawingId.IsEmpty) throw new ArgumentException(
                "Cannot demote the empty drawing sentinel", nameof(drawingId));
            if (createEmpty == null) throw new ArgumentNullException(nameof(createEmpty));

            int replacements = 0;
            foreach (AnimationTimelineModel.EditableTrack track in tracks)
            {
                foreach (AnimationTimelineModel.Span span in track.Frames.Spans.ToList())
                {
                    if (span.Value.DrawingId != drawingId) continue;
                    AnimationTimelineModel.FrameValue emptyTemplate = createEmpty();
                    if (!emptyTemplate.DrawingId.IsEmpty)
                    {
                        throw new InvalidOperationException(
                            "The empty frame factory returned a drawing");
                    }
                    track.Frames.ReplaceRange(
                        span.StartFrame, span.Duration,
                        new AnimationTimelineModel.FrameValue(
                            AnimationDrawingId.Empty, span.Value.Deleted,
                            span.Value.FrameExists, span.Value.PathToken,
                            emptyTemplate.SpanIdentity));
                    replacements += span.Duration;
                }
            }
            return replacements;
        }

        private static int CountAvailableFrames(AnimationTimelineModel.SparseFrameList frames,
            int destinationFrame, int duration, Func<AnimationTimelineModel.FrameValue, bool> isFilled)
        {
            if (destinationFrame == frames.Count) return 0;
            if (duration == 1) return isFilled(frames[destinationFrame]) ? 0 : 1;
            int replaceCount = 0;
            int replaceLimit = Math.Min(duration, frames.Count - destinationFrame);
            foreach (AnimationTimelineModel.Span span in frames.Spans)
            {
                if (span.EndFrameExclusive <= destinationFrame) continue;
                if (span.StartFrame >= destinationFrame + replaceLimit) break;
                if (isFilled(span.Value)) break;
                int overlapStart = Math.Max(destinationFrame, span.StartFrame);
                int overlapEnd = Math.Min(
                    destinationFrame + replaceLimit, span.EndFrameExclusive);
                if (overlapStart != destinationFrame + replaceCount) break;
                replaceCount += overlapEnd - overlapStart;
                if (replaceCount == replaceLimit) break;
            }
            return replaceCount;
        }

        public static void DuplicateRange(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int destinationFrame, int duration,
            AnimationTimelineModel.FrameValue value,
            Func<AnimationTimelineModel.FrameValue> createEmpty,
            Func<AnimationTimelineModel.FrameValue, bool> isFilled)
        {
            ValidateTrack(tracks, trackIndex);
            if (destinationFrame < 0 || duration <= 0)
            {
                throw new ArgumentOutOfRangeException();
            }

            AnimationTimelineModel.SparseFrameList frames = tracks[trackIndex].Frames;
            if (destinationFrame > frames.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(destinationFrame));
            }

            int replaceCount = CountAvailableFrames(frames, destinationFrame, duration, isFilled);
            if (replaceCount > 0)
            {
                frames.ReplaceRange(destinationFrame, replaceCount, value);
            }
            int insertCount = duration - replaceCount;
            if (insertCount > 0)
            {
                frames.InsertRepeat(destinationFrame + replaceCount, insertCount, value);
            }
            PadTracks(tracks, tracks.Max(track => track.Frames.Count), createEmpty);
        }

        private static void ValidateTrack(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks, int trackIndex)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            if (trackIndex < 0 || trackIndex >= tracks.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(trackIndex));
            }
        }

        private static void ValidateSpan(
            IReadOnlyList<AnimationTimelineModel.EditableTrack> tracks,
            int trackIndex, int startFrame, int duration)
        {
            ValidateTrack(tracks, trackIndex);
            if (startFrame < 0 || duration <= 0 ||
                startFrame + duration > tracks[trackIndex].Frames.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(startFrame));
            }
        }
    }
}
