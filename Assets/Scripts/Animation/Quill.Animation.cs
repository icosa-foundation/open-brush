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
using UnityEngine;
using SQ = SharpQuill;
using IssueCode = ImmStrokeReader.SharpQuillConversionIssueCode;
using TiltBrush.FrameAnimation;

namespace TiltBrush
{
    public static partial class Quill
    {
        // Only the explicit whole-cycle import needs the authoring hierarchy.
        // The flattened reader omits sounds, and native widget conversion needs
        // the evaluated frame at its own playhead.
        private static SQ.Sequence ReadImmAnimation(string path)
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
            Debug.LogWarning("[OB_QUILL_ANIMATION] Importing flattened paint and pictures without sound.");
            return ImmStrokeReader.SharpQuillCompat.ReadImmAsSequence(path, includePictures: true);
        }

        // Match IMM's floor-to-frame sampling before wrapping the source cycle.
        // Changing offsets and limited repeats cannot be represented by rotating
        // one table. Keep the original drawings intact and report those cases.
        private static int FirstPaintFrame(SQ.LayerPaint paint, ref bool omittedKeys)
        {
            var offsets = paint.Animation?.Keys?.Offset;
            if (offsets?.Count > 1 || (offsets?.Count == 1 && offsets[0].Time > 0))
            {
                omittedKeys = true;
                return 0;
            }

            double ticks = paint.Animation?.StartOffset ?? 0;
            if (offsets?.Count == 1 && offsets[0].Value != 0) ticks = offsets[0].Value;
            if (ticks == 0 || paint.Frames.Count < 2) return 0;
            if (!(ticks >= 0 && ticks <= int.MaxValue) || paint.Framerate <= 0 || paint.MaxRepeatCount != 0)
            {
                omittedKeys = true;
                return 0;
            }
            const int ticksPerSecond = 12600;
            return (int)((long)ticks * paint.Framerate / ticksPerSecond % paint.Frames.Count);
        }

        // Keep every source frame editable even when the playback rates differ.
        internal static void ImportPaintAnimation(SQ.LayerGroup root, Matrix4x4 parentWorld,
            int maxStrokes, string layerName, string projectPath,
            Dictionary<string, ReferenceImage> imageCache, string imageDirectory, string soundDirectory)
        {
            var manager = App.Scene.animationUI_manager;
            if (manager == null || manager.GetTimelineLength() == 0 || manager.GetChanging())
            {
                Debug.LogWarning("[OB_QUILL_ANIMATION] Open a sketch and stop playback before importing paint.");
                return;
            }

            var tracks = new List<ImportPaintAnimationCommand.PaintTrack>();
            int strokeCount = 0;
            bool speedChanged = false;
            bool skippedMedia = false;
            bool hasAnimationKeys = false;
            var toScene = App.Scene.transform.worldToLocalMatrix;

            // A single key at or before the start is constant across the entire cycle.
            // Read it without changing the source hierarchy used by native conversion.
            T ConstantValue<T>(List<SQ.Keyframe<T>> channel, T fallback)
            {
                if (channel == null || channel.Count == 0) return fallback;
                if (channel.Count == 1 && channel[0].Time <= 0) return channel[0].Value;
                hasAnimationKeys = true;
                return fallback;
            }

            void Visit(SQ.Layer layer, Matrix4x4 parent, float parentOpacity, bool include)
            {
                if (layer == null || !layer.Visible) return;
                include |= string.Equals(layer.Name, layerName, StringComparison.OrdinalIgnoreCase);
                if (!include && !LayerContainsName(layer, layerName)) return;

                var keys = layer.Animation?.Keys;
                if (!ConstantValue(keys?.Visibility, true)) return;
                float opacity = parentOpacity * ConstantValue(keys?.Opacity, layer.Opacity);
                if (!(opacity > 0f)) return;
                var local = ConstantValue(keys?.Transform, layer.Transform);
                var world = parent * ConvertSQTransformMatrix(local, includeFlip: true);
                hasAnimationKeys |= keys?.Action?.Count > 0 ||
                    (layer is not SQ.LayerPaint && (keys?.Offset?.Count > 1 ||
                        (keys?.Offset?.Count == 1 && keys.Offset[0].Value != 0) ||
                        (layer.Animation?.StartOffset ?? 0) != 0));
                if (layer is SQ.LayerGroup group)
                {
                    foreach (var child in group.Children) Visit(child, world, opacity, include);
                    return;
                }
                // Defer file access and widget creation until all paint tables have passed
                // validation. A 360 picture would change the sketch skybox outside this edit.
                if (layer is SQ.LayerPicture picture && picture.PictureType == SQ.PictureType.TwoD)
                {
                    tracks.Add(new ImportPaintAnimationCommand.PaintTrack(picture.Name ?? "Picture",
                        canvas => CreateImageWidgetFromQuillLayer(picture, world, canvas, imageCache,
                            projectPath, imageDirectory, opacity)));
                    return;
                }
                if (layer is SQ.LayerSound sound)
                {
                    tracks.Add(new ImportPaintAnimationCommand.PaintTrack(sound.Name ?? "Sound",
                        canvas => CreateSoundWidgetFromQuillLayer(sound, world, canvas,
                            projectPath, soundDirectory, opacity)));
                    return;
                }
                if (!(layer is SQ.LayerPaint paint))
                {
                    skippedMedia |= layer is SQ.LayerPicture || layer is SQ.LayerModel;
                    return;
                }

                var track = new ImportPaintAnimationCommand.PaintTrack(paint.Name ?? "Paint");
                if (paint.Frames.Count == 0 && paint.Drawings.Count > 1)
                    throw new InvalidDataException($"Layer {track.Name} has drawings but no frame table.");
                var toLayer = toScene * world;
                foreach (var hold in AnimationTimelineOperations.EnumerateDrawingHolds(
                    paint.Frames, paint.Drawings.Count, FirstPaintFrame(paint, ref hasAnimationKeys)))
                {
                    var drawing = paint.Drawings[hold.Drawing];
                    if (drawing?.Data?.Strokes == null)
                        throw new InvalidDataException($"Missing drawing data in {track.Name}.");
                    var strokes = new List<Stroke>();
                    foreach (var source in drawing.Data.Strokes)
                    {
                        var stroke = ConvertStroke(source, null, toLayer, opacity);
                        if (stroke == null) continue;
                        if (maxStrokes > 0 && strokeCount >= maxStrokes)
                            throw new InvalidDataException($"Animation exceeds the stroke limit ({maxStrokes}).");
                        strokes.Add(stroke);
                        strokeCount++;
                    }
                    track.Holds.Add((hold.Duration, strokes));
                }
                if (track.Holds.Count == 0) return;
                speedChanged |= paint.Frames.Count > 1 && paint.Framerate != manager.PlaybackFrameRate;
                tracks.Add(track);
            }

            // Convert and validate every selected table before changing the sketch.
            try
            {
                Visit(root, parentWorld, 1f, string.IsNullOrEmpty(layerName));
            }
            catch (Exception error) when (error is InvalidDataException || error is ArgumentOutOfRangeException)
            {
                Debug.LogWarning($"[OB_QUILL_ANIMATION] No layers imported. {error.Message}");
                return;
            }
            if (tracks.Count == 0)
            {
                Debug.LogWarning("[OB_QUILL_ANIMATION] No matching visible paint, flat picture or sound layers.");
                return;
            }
            if (speedChanged)
                Debug.LogWarning($"[OB_QUILL_ANIMATION] Kept every source frame. Playback uses {manager.PlaybackFrameRate} fps.");
            if (skippedMedia || hasAnimationKeys)
                Debug.LogWarning("[OB_QUILL_ANIMATION] Models, non-flat pictures and unsupported animation channels are omitted.");
            try
            {
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ImportPaintAnimationCommand(manager, tracks));
            }
            catch (InvalidDataException error)
            {
                Debug.LogWarning($"[OB_QUILL_ANIMATION] No layers imported. {error.Message}");
            }
        }
    }
}
