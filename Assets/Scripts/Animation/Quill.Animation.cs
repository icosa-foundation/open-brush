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
using TiltBrush.FrameAnimation;

namespace TiltBrush
{
    public static partial class Quill
    {
        // Opt-in editable paint import. Preserve the drawing table rather than
        // sampling at playback speed, so fast source frames remain editable.
        internal static void ImportPaintAnimation(SQ.LayerGroup root, Matrix4x4 rootWorld,
            int maxStrokes, string layerName)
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

            void Visit(SQ.Layer layer, Matrix4x4 world, float parentOpacity, bool include)
            {
                if (layer == null || !IsLayerRenderable(layer, true, parentOpacity, out _, out float opacity))
                    return;
                include |= string.Equals(layer.Name, layerName, StringComparison.OrdinalIgnoreCase);
                if (!include && !LayerContainsName(layer, layerName)) return;

                var keys = layer.Animation?.Keys;
                hasAnimationKeys |= keys?.Transform?.Count > 0 || keys?.Opacity?.Count > 0 ||
                    keys?.Visibility?.Count > 1 || keys?.Offset?.Count > 1 || keys?.Action?.Count > 0 ||
                    (layer.Animation?.StartOffset ?? 0) != 0;
                if (layer is SQ.LayerGroup group)
                {
                    foreach (var child in group.Children)
                    {
                        if (child != null)
                            Visit(child, world * ConvertSQTransformMatrix(child.Transform, includeFlip: true),
                                opacity, include);
                    }
                    return;
                }
                if (!(layer is SQ.LayerPaint paint))
                {
                    skippedMedia |= layer is SQ.LayerPicture || layer is SQ.LayerSound || layer is SQ.LayerModel;
                    return;
                }

                var track = new ImportPaintAnimationCommand.PaintTrack(paint.Name ?? "Paint");
                if (paint.Frames.Count == 0 && paint.Drawings.Count > 1)
                    throw new InvalidDataException($"Layer {track.Name} has drawings but no frame table.");
                var toLayer = toScene * world;
                foreach (var hold in AnimationTimelineOperations.EnumerateDrawingHolds(
                    paint.Frames, paint.Drawings.Count))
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
                Visit(root, rootWorld, 1f, string.IsNullOrEmpty(layerName));
            }
            catch (Exception error) when (error is InvalidDataException || error is ArgumentOutOfRangeException)
            {
                Debug.LogWarning($"[OB_QUILL_ANIMATION] No layers imported. {error.Message}");
                return;
            }
            if (tracks.Count == 0)
            {
                Debug.LogWarning("[OB_QUILL_ANIMATION] No matching visible paint layers.");
                return;
            }
            if (speedChanged)
                Debug.LogWarning($"[OB_QUILL_ANIMATION] Kept every source frame. Playback uses {manager.PlaybackFrameRate} fps.");
            if (skippedMedia || hasAnimationKeys)
                Debug.LogWarning("[OB_QUILL_ANIMATION] Importing one paint cycle. Media, models and animated layer properties are omitted.");
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ImportPaintAnimationCommand(manager, tracks));
        }
    }
}
