// Copyright 2022 The Open Brush Authors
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
using UnityEngine;

namespace TiltBrush
{
    public static partial class ApiMethods
    {
        [ApiEndpoint(
            "stroke.delete",
            "Delete a stroke by index",
            "2"
        )]
        public static void DeleteStroke(int index)
        {
            var stroke = SketchMemoryScript.m_Instance.GetStrokeAtIndex(index);
            if (stroke != null) StrokeApiWrapper.DeleteWithoutHistory(stroke);
        }

        [ApiEndpoint(
            "stroke.select",
            "Select a stroke by index.",
            "2"
        )]
        public static void SelectStroke(int index)
        {
            var stroke = SketchMemoryScript.m_Instance.GetStrokeAtIndex(index);
            if (stroke != null) SelectionManager.m_Instance.SelectStrokes(new List<Stroke> { stroke });
        }

#if UNITY_EDITOR || DEBUG
        [ApiEndpoint(
            "debug.selection.highlight-stroke",
            "Queues a selected stroke batch mesh through the URP selection highlight path for diagnosis.",
            "0,30,true"
        )]
        public static string DebugHighlightStrokeSelection(
            int index,
            int frames = 30,
            bool useStrokePostEffect = true)
        {
            const string logPrefix = "[OB_URP_SELECTION_DIAG]";
            var stroke = SketchMemoryScript.m_Instance.GetStrokeAtIndex(index);
            if (stroke == null ||
                stroke.m_BatchSubset == null ||
                stroke.m_BatchSubset.m_ParentBatch == null)
            {
                string message = $"{logPrefix} Cannot queue highlight for stroke={index}; batch missing.";
                Debug.LogWarning(message);
                return message;
            }

            Batch parentBatch = stroke.m_BatchSubset.m_ParentBatch;
            parentBatch.RegisterHighlight();
            MeshFilter meshFilter = parentBatch.GetComponent<MeshFilter>();
            if (meshFilter == null)
            {
                string message =
                    $"{logPrefix} Cannot queue highlight for stroke={index}; mesh filter missing.";
                Debug.LogWarning(message);
                return message;
            }

            int safeFrames = Mathf.Clamp(frames, 1, 120);
            App.Instance.SelectionEffect.QueueUrpDiagnosticHighlight(
                meshFilter,
                safeFrames,
                useStrokePostEffect);

            string result =
                $"{logPrefix} Queued diagnostic highlight stroke={index} " +
                $"batch={parentBatch.name} frames={safeFrames} " +
                $"strokePost={useStrokePostEffect}.";
            Debug.Log(result);
            return result;
        }
#endif

        [ApiEndpoint(
            "strokes.select",
            "Select multiple strokes by index.",
            "1,4"
        )]
        public static void SelectStrokes(int from, int to)
        {
            var strokes = SketchMemoryScript.GetStrokesBetween(from, to);
            SelectionManager.m_Instance.SelectStrokes(strokes);
        }

        [ApiEndpoint("selection.recolor", "Recolors the currently selected strokes")]
        public static void RecolorSelection()
        {
            foreach (Stroke stroke in SelectionManager.m_Instance.SelectedStrokes)
            {
                SketchMemoryScript.m_Instance.MemorizeStrokeRepaint(stroke, true, false, false);
            }
        }

        [ApiEndpoint(
            "strokes.move.to",
            "Moves several strokes to the given position",
            "1,2,5,12,-4"
        )]
        public static void TranslateStrokesTo(int start, int end, Vector3 position)
        {
            var strokes = SketchMemoryScript.GetStrokesBetween(start, end);
            var target = App.Scene.Pose * position;
            var edit = new BaseCommand();
            var groups = new HashSet<SymmetryStrokeGroup>();
            foreach (var stroke in strokes)
            {
                if (SymmetryPeerEditing.IsLinked(stroke) && !groups.Add(stroke.SymmetryPeerGroup)) continue;
                var offset = stroke.Canvas.Pose.inverse * target - stroke.CanvasBounds.center;
                if (offset == Vector3.zero) continue;
                var points = (PointerManager.ControlPoint[])stroke.m_ControlPoints.Clone();
                for (int i = 0; i < points.Length; ++i) points[i].m_Pos += offset;
                var move = new ModifyStrokePointsCommand(stroke, points, edit);
                if (SymmetryPeerEditing.IsLinked(stroke)) new RederiveSymmetryGroupCommand(stroke, move);
            }
            if (edit.HasChildren) SketchMemoryScript.m_Instance.PerformAndRecordCommand(edit);
        }

        [ApiEndpoint(
            "strokes.move.by",
            "Moves several strokes to the given coordinates",
            "1,2,5,12,-4"
        )]
        public static void TranslateStrokesBy(int start, int end, Vector3 translation)
        {
            var strokes = SketchMemoryScript.GetStrokesBetween(start, end);
            if (strokes.Count == 0) return;
            TransformItemsCommand cmd = new TransformItemsCommand(strokes, null, TrTransform.T(translation), Vector3.zero);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }

        [ApiEndpoint(
            "strokes.rotate.by",
            "Rotates multiple brushstrokes around the current brush position",
            "1,2,5,12,-4"
        )]
        public static void RotateStrokesBy(int start, int end, float angle)
        {
            var strokes = SketchMemoryScript.GetStrokesBetween(start, end);
            if (strokes.Count == 0) return;
            var axis = ApiManager.Instance.BrushRotation * Vector3.forward;
            var rot = TrTransform.R(angle, axis);
            var pivot = ApiManager.Instance.BrushPosition;
            TransformItemsCommand cmd = new TransformItemsCommand(strokes, null, rot, pivot);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }

        [ApiEndpoint("strokes.scale.by", "Scales multiple brushstrokes around the current brush position",
            "1,2,0.5"
        )]
        public static void ScaleStrokesBy(int start, int end, float scale)
        {
            var strokes = SketchMemoryScript.GetStrokesBetween(start, end);
            if (strokes.Count == 0) return;
            var pivot = ApiManager.Instance.BrushPosition;
            TransformItemsCommand cmd = new TransformItemsCommand(strokes, null, TrTransform.S(scale), pivot);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }

        [ApiEndpoint(
            "selection.rebrush",
            "Rebrushes the currently selected strokes",
            "true"
        )]
        public static void RebrushSelection(bool jitter = false)
        {
            SketchMemoryScript.m_Instance.RepaintSelected(true, false, false, jitter);
        }

        [ApiEndpoint("selection.recolor", "Recolors the currently selected strokes")]
        public static void RecolorSelection(bool jitter = false)
        {
            SketchMemoryScript.m_Instance.RepaintSelected(false, true, false, jitter);
        }

        [ApiEndpoint("selection.resize", "Changes the brush size the currently selected strokes")]
        public static void ResizeSelection(bool jitter = false)
        {
            SketchMemoryScript.m_Instance.RepaintSelected(false, false, true, jitter);
        }

        [ApiEndpoint(
            "selection.trim",
            "Removes a number of points from the currently selected strokes",
            "4"
        )]
        public static void TrimSelection(int count)
        {
            if (count <= 0) return;
            var edit = new BaseCommand();
            var remove = new List<Stroke>();
            var groups = new HashSet<SymmetryStrokeGroup>();
            foreach (var stroke in SelectionManager.m_Instance.SelectedStrokes)
            {
                int length = stroke.m_ControlPoints.Length - count;
                if (length <= 0)
                {
                    remove.Add(stroke);
                    continue;
                }
                if (SymmetryPeerEditing.IsLinked(stroke) && !groups.Add(stroke.SymmetryPeerGroup)) continue;
                var points = stroke.m_ControlPoints.Take(length).ToArray();
                EditPoints(stroke, points, Enumerable.Range(0, length).ToArray(), edit);
            }

            // A fully trimmed stroke leaves the selection through normal Undo.
            // Keep the other strokes and any selected widgets in the selection.
            if (remove.Count > 0) new DeleteSelectionCommand(remove, Array.Empty<GrabWidget>(), edit);
            if (edit.HasChildren) SketchMemoryScript.m_Instance.PerformAndRecordCommand(edit);
        }

        [ApiEndpoint(
            "selection.points.perlin",
            "Moves the position of all control points in the selection using a noise function",
            "y,0.5,2,0.5"
        )]
        public static void PerlinNoiseSelection(string axis, Vector3 scale)
        {
            if (!Enum.TryParse(axis, true, out Axis direction) || scale.x == 0 || scale.y == 0 || scale.z == 0)
            {
                Debug.LogWarning("[OB_ANIMATION_API] Perlin needs a valid axis and nonzero scale components.");
                return;
            }
            _ModifyStrokeControlPoints(pos => _PerlinNoiseToPosition(pos, scale, direction));
        }

        [ApiEndpoint(
            "stroke.points.quantize",
            "Snaps selected stroke points to a grid. A zero grid spacing leaves that axis unchanged.",
            "2,2,2"
        )]
        public static void QuantizeSelection(Vector3 grid)
        {
            Func<Vector3, Vector3> quantize = pos => _QuantizePosition(pos, grid);
            _ModifyStrokeControlPoints(quantize);
        }

        [ApiEndpoint("stroke.join", "Joins a stroke with the previous one")]
        public static Stroke JoinStroke()
        {
            return JoinPreviousStroke(SketchMemoryScript.m_Instance.GetStrokeAtIndex(-1));
        }

        private static bool SameDrawing(Stroke a, Stroke b) =>
            a.Canvas == b.Canvas && (a.Canvas != App.Scene.SelectionCanvas || a.m_PreviousCanvas == b.m_PreviousCanvas);

        internal static Stroke JoinPreviousStroke(Stroke stroke)
        {
            for (var node = stroke?.m_NodeByTime?.Previous; node != null; node = node.Previous)
            {
                if (node.Value.IsGeometryEnabled && SameDrawing(node.Value, stroke))
                    return JoinStrokes(node.Value, stroke);
            }
            return stroke;
        }

        public static Stroke JoinStrokes(Stroke stroke1, Stroke stroke2)
        {
            if (stroke1 == null || stroke2 == null || stroke1 == stroke2 ||
                !stroke1.IsGeometryEnabled || !stroke2.IsGeometryEnabled) return stroke2;
            // Control points are local to their drawing. Selection can temporarily
            // put strokes from different frames under the same selection canvas.
            if (!SameDrawing(stroke1, stroke2))
            {
                Debug.LogWarning("[OB_ANIMATION_API] Join needs strokes from the same drawing.");
                return stroke2;
            }
            if (!JoinStrokeCommand.CanJoin(stroke2, stroke1))
            {
                ControllerConsoleScript.m_Instance.AddNewLine(
                    "These strokes cannot be joined because their linked mirrors or copy placements do not match");
                return stroke2;
            }
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(JoinStrokeCommand.Append(stroke2, stroke1));
            return stroke2;
        }

        [ApiEndpoint(
            "strokes.join",
            "Joins all strokes between the two indices (inclusive)",
            "1,4"
        )]
        public static Stroke JoinStrokes(int from, int to)
        {
            var strokesToJoin = SketchMemoryScript.GetStrokesBetween(from, to);
            if (strokesToJoin.Count < 2) return strokesToJoin.FirstOrDefault();
            var firstStroke = strokesToJoin[0];
            if (strokesToJoin.Any(stroke => !SameDrawing(firstStroke, stroke)))
            {
                Debug.LogWarning("[OB_ANIMATION_API] Join needs strokes from the same drawing.");
                return firstStroke;
            }
            // As with joining two strokes: unlinked strokes, or copies of one linked group (whose
            // result leaves the group). Mixing groups or mirrors would break their links.
            var linkedGroups = strokesToJoin
                .Select(stroke => stroke.SymmetryPeerGroup)
                .Where(group => group?.Mirror != null)
                .Distinct()
                .ToList();
            if (linkedGroups.Count > 1 || (linkedGroups.Count == 1 &&
                strokesToJoin.Any(stroke => stroke.SymmetryPeerGroup != linkedGroups[0])))
            {
                ControllerConsoleScript.m_Instance.AddNewLine(
                    "Strokes from different linked groups can't be joined as a range");
                return firstStroke;
            }
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(JoinStrokeCommand.AppendRange(strokesToJoin));
            return firstStroke;
        }

        internal static void MergeJoinedStrokeColors(
            IReadOnlyList<Stroke> strokes, Stroke destination)
        {
            var joined = GetJoinedStrokeColors(strokes, destination);
            destination.m_OverrideColors = joined.Colors;
            destination.m_ColorOverrideMode = joined.Mode;
        }

        internal static (List<Color32?> Colors, ColorOverrideMode Mode) GetJoinedStrokeColors(
            IReadOnlyList<Stroke> strokes, Stroke destination)
        {
            ColorOverrideMode mode = destination.m_ColorOverrideMode;
            Color baseColor = destination.m_Color;
            bool compatible = strokes.All(
                stroke => stroke.m_ColorOverrideMode == mode && stroke.m_Color.Equals(baseColor));

            if (compatible)
            {
                if (strokes.All(stroke => stroke.m_OverrideColors == null))
                {
                    return (null, mode);
                }

                var colors = strokes.SelectMany(stroke =>
                    Enumerable.Range(0, stroke.m_ControlPoints.Length).Select(index =>
                        stroke.m_OverrideColors != null && index < stroke.m_OverrideColors.Count
                            ? stroke.m_OverrideColors[index]
                            : null)).ToList();
                return (colors, mode);
            }

            var replacements = strokes.SelectMany(stroke =>
                Enumerable.Range(0, stroke.m_ControlPoints.Length).Select(
                    index => (Color32?)stroke.GetColor(index))).ToList();
            return (replacements, ColorOverrideMode.Replace);
        }

        [ApiEndpoint(
            "stroke.add",
            "Adds a point at the current brush position to the specified stroke",
            "2"
        )]
        public static void AddPointToStroke(int index)
        {
            var stroke = SketchMemoryScript.m_Instance.GetStrokeAtIndex(index);
            if (stroke == null || stroke.m_ControlPoints.Length == 0) return;
            // API coordinates are scene-relative. Stroke points are local to
            // their own drawing, which may be offscreen or animated by a path.
            var brush = stroke.Canvas.Pose.inverse * _CurrentBrushTransform();
            var points = stroke.m_ControlPoints;
            var point = points[^1];
            point.m_Pos = brush.translation;
            point.m_Orient = brush.rotation;
            var sources = Enumerable.Range(0, points.Length).Append(points.Length - 1).ToArray();
            var edit = EditPoints(stroke, points.Append(point).ToArray(), sources, null);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(edit);
        }

        [ApiEndpoint(
            "strokes.crop.sphere",
            "Crops all strokes to the spherical volume defined by center and radius",
            "0,0,0,5"
        )]
        public static void CropStrokesToSphere(Vector3 center, float radius, bool keepInside = true)
        {
            var scenePose = App.Scene.Pose;
            StrokeCropping.CropStrokesToSphere(scenePose * center, scenePose.scale * radius, keepInside: keepInside);
        }

        [ApiEndpoint("strokes.crop.box", "Crops all strokes to a box defined by center, size and optional Euler rotation",
            "0,0,0,10,10,10")]
        public static void CropStrokesToBox(Vector3 center, Vector3 size, Vector3 rotation = default, bool keepInside = true)
        {
            var scenePose = App.Scene.Pose;
            StrokeCropping.CropStrokesToBox(scenePose * center, scenePose.scale * size,
                scenePose.rotation * Quaternion.Euler(rotation), keepInside: keepInside);
        }

        [ApiEndpoint("strokes.crop.capsule", "Crops all strokes to a capsule defined by center, radius, height and optional Euler rotation. The capsule's axis is Y before rotation",
            "0,0,0,5,10")]
        public static void CropStrokesToCapsule(Vector3 center, float radius, float height, Vector3 rotation = default, bool keepInside = true)
        {
            var scenePose = App.Scene.Pose;
            StrokeCropping.CropStrokesToCapsule(scenePose * center, scenePose.scale * radius,
                scenePose.scale * height, scenePose.rotation * Quaternion.Euler(rotation), keepInside: keepInside);
        }

        [ApiEndpoint("strokes.crop.ellipsoid", "Crops all strokes to an ellipsoid defined by center, full size and optional Euler rotation",
            "0,0,0,10,20,10")]
        public static void CropStrokesToEllipsoid(Vector3 center, Vector3 size, Vector3 rotation = default, bool keepInside = true)
        {
            var pose = App.Scene.Pose;
            StrokeCropping.CropStrokesToEllipsoid(pose * center, pose.scale * size,
                pose.rotation * Quaternion.Euler(rotation), keepInside: keepInside);
        }

        [ApiEndpoint("strokes.crop.plane", "Crops all strokes to the side of a plane its normal points toward, defined by a point and normal",
            "0,10,0,0,1,0")]
        public static void CropStrokesToPlane(Vector3 point, Vector3 normal, bool keepInside = true)
        {
            var pose = App.Scene.Pose;
            StrokeCropping.CropStrokesToPlane(pose * point, pose.rotation * normal, keepInside: keepInside);
        }
    }
}
