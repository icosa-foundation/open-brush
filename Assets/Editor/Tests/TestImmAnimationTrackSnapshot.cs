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
using ImmPlayer.Exporter;
using NUnit.Framework;
using TiltBrush.FrameAnimation;
using UnityEngine;

namespace TiltBrush.Tests
{
    internal class TestImmAnimationTrackSnapshot
    {
        [Test]
        public void DirectedExportSamplesCutsWithinHeldDrawings()
        {
            // Two 8 fps frames span 7.5 output frames at 30 fps. Both sides
            // of a cut at tick 350 lie within the first animation frame.
            Assert.AreEqual(8, ImmCameraCapture.FrameCount(2, 8, 30));
            Assert.AreEqual(0, ImmCameraCapture.Sample(0, 30, 12600));
            Assert.AreEqual(420, ImmCameraCapture.Sample(1, 30, 12600));
            Assert.AreEqual(0, ImmCameraCapture.Sample(1, 30, 8));
            Assert.AreEqual(1, ImmCameraCapture.Sample(7, 30, 8));
            Assert.AreEqual(300, ImmCameraCapture.FrameCount(80, 8, 29.97f));
            Assert.AreEqual(12600000, ImmCameraCapture.Sample(29970, 29.97f, 12600));
        }

        [Test]
        public void CameraLensFitsTheSpectatorViewport()
        {
            var area = new Rect(.25f, 0, .5f, 1);
            Assert.AreEqual(new Rect(.375f, 0, .25f, 1), ImmCameraPreview.Fit(area, 2, 1));
            Assert.AreEqual(new Rect(.25f, .25f, .5f, .5f), ImmCameraPreview.Fit(area, 1, 2));
            Assert.AreEqual(area, ImmCameraPreview.Fit(area, 1, 1));
            Assert.AreEqual(default(Rect), ImmCameraPreview.Fit(area, 1, float.NaN));
        }

        [Test]
        public void CameraPoseUsesTheDocumentPlacementOnce()
        {
            var matrix = Matrix4x4.TRS(new Vector3(5, 0, 0), Quaternion.Euler(0, 90, 0), Vector3.one * 2);
            var pose = new Pose(Vector3.forward, Quaternion.identity);
            Assert.IsTrue(ImmCameraPreview.TryPlace(matrix, pose, out var world));
            Assert.Less(Vector3.Distance(world.position, Vector3.right * 7), .0001f);
            Assert.Less(Vector3.Distance(world.forward, Vector3.right), .0001f);
            Assert.IsFalse(ImmCameraPreview.TryPlace(Matrix4x4.zero, pose, out _));
        }

        [TestCase(Quill.BRUSH_QUILL_CYLINDER, BrushSectionType.Circle)]
        [TestCase(Quill.BRUSH_QUILL_ELLIPSE, BrushSectionType.Ellipse)]
        [TestCase(Quill.BRUSH_QUILL_CUBE, BrushSectionType.Square)]
        [TestCase(Quill.BRUSH_QUILL_RIBBON, BrushSectionType.Segment)]
        public void ProjectsCanvasGeometryAndEffectivePerPointColor(string guid, BrushSectionType section)
        {
            var stroke = MakeStroke(guid);
            stroke.m_ControlPointsToDrop = new[] { false, true, false };
            stroke.m_ColorOverrideMode = ColorOverrideMode.Replace;
            stroke.m_OverrideColors = new List<Color32?> { null, null, new Color32(128, 64, 32, 96) };

            Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(stroke, out var paint, out float biggest));
            Assert.AreEqual(section, paint.Brush);
            Assert.AreEqual(VisibilityType.Always, paint.Visibility);
            Assert.AreEqual(2, paint.Points.Length);
            Assert.AreEqual(0.5f, paint.Points[0].Width);
            Assert.AreEqual(1f, biggest);
            var end = paint.Points[1];
            Assert.AreEqual(new Vector3(1, 2, -3), end.Position);
            Assert.AreEqual(Vector3.back, end.Direction);
            Assert.AreEqual(Vector3.up, end.Normal);
            Assert.AreEqual(1f, end.Width);
            Assert.AreEqual(2f, end.Length);
            Assert.That(end.Time, Is.EqualTo(0.02f).Within(1e-6f));
            Assert.That(end.Color.r, Is.EqualTo(Mathf.GammaToLinearSpace(128f / 255f)).Within(1e-6f));
            Assert.That(end.Alpha, Is.EqualTo(96f / 255f).Within(1e-6f));
        }

        [Test]
        public void ProjectsOnlyLiveSourceStrokesInSketchOrderWithoutACanvas()
        {
            var memory = new LinkedList<Stroke>();
            var first = MakeStroke(Quill.BRUSH_QUILL_ELLIPSE);
            var second = MakeStroke(Quill.BRUSH_QUILL_CUBE);
            var removed = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
            first.m_MemoryOrder = 1;
            second.m_MemoryOrder = 2;
            memory.AddLast(first.m_NodeByTime);
            memory.AddLast(second.m_NodeByTime);
            var id = new AnimationDrawingId(1);
            var drawing = new FrameDrawing(id, new[] { second, removed, first }, TrTransform.identity);
            var track = new AnimationTimelineModel.Track(1, true, false, 2,
                new List<AnimationTimelineModel.Span>
                {
                    new AnimationTimelineModel.Span(0, 2, new AnimationTimelineModel.FrameValue(id))
                });

            Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track,
                _ => drawing, _ => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException(), out var snapshot));
            var strokes = snapshot.Drawings[0].Strokes;
            Assert.AreEqual(2, strokes.Length);
            Assert.AreEqual(BrushSectionType.Ellipse, strokes[0].Brush);
            Assert.AreEqual(BrushSectionType.Square, strokes[1].Brush);
            Assert.IsNull(drawing.Canvas);
        }

        [Test]
        public void EmptyBatchedQuillStrokesStayInvisibleDuringNativePlayback()
        {
            var stroke = MakeStroke(Quill.BRUSH_QUILL_RIBBON);
            stroke.m_Type = Stroke.Type.BatchedBrushStroke;
            stroke.m_BatchSubset = new BatchSubset { m_Active = true };
            Assert.IsFalse(ImmAnimationTrackSnapshot.IncludeSourceStroke(stroke));
            stroke.m_BatchSubset.m_VertLength = 4;
            Assert.IsFalse(ImmAnimationTrackSnapshot.IncludeSourceStroke(stroke));
            stroke.m_BatchSubset.m_nTriIndex = 6;
            Assert.IsTrue(ImmAnimationTrackSnapshot.IncludeSourceStroke(stroke));
            stroke.m_BatchSubset.m_Active = false;
            Assert.IsFalse(ImmAnimationTrackSnapshot.IncludeSourceStroke(stroke));

            stroke.m_BrushGuid = Guid.Empty;
            stroke.m_BatchSubset = new BatchSubset { m_Active = true };
            Assert.IsTrue(ImmAnimationTrackSnapshot.IncludeSourceStroke(stroke),
                "An unsupported active stroke must still make the track fall back.");
        }

        [Test]
        public void RecolorRebuildsWhenAStrokeWasMissingFromThePreviousProjection()
        {
            var go = new GameObject("Projection test canvas");
            go.SetActive(false);
            try
            {
                var canvas = go.AddComponent<CanvasScript>();
                var id = new AnimationDrawingId(1);
                var drawing = new FrameDrawing(id, canvas);
                var track = new AnimationTimelineModel.Track(1, true, false, 1,
                    new List<AnimationTimelineModel.Span>
                    {
                        new AnimationTimelineModel.Span(0, 1, new AnimationTimelineModel.FrameValue(id))
                    });
                var first = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                var added = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                first.m_IntendedCanvas = added.m_IntendedCanvas = canvas;
                var visible = new List<Stroke> { first };
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var previous));
                long before = drawing.ContentRevision;
                drawing.MarkContentChanged();
                visible.Add(added);
                var hint = default(ImmAnimationTrackSnapshot.Recolor).Advance(new[] { added }, id, before, drawing.ContentRevision);
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var current, previous, recolor: hint));
                Assert.AreEqual(2, current.Drawings[0].Strokes.Length);
                Assert.AreEqual(1, previous.Drawings[0].Strokes.Length);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UnsupportedAppendOrSnipKeepsTheTrackOnOpenBrushPlayback(bool snip)
        {
            var go = new GameObject("Projection test canvas");
            go.SetActive(false);
            try
            {
                var canvas = go.AddComponent<CanvasScript>();
                var id = new AnimationDrawingId(1);
                var drawing = new FrameDrawing(id, canvas);
                var track = new AnimationTimelineModel.Track(1, true, false, 1,
                    new List<AnimationTimelineModel.Span>
                    {
                        new AnimationTimelineModel.Span(0, 1, new AnimationTimelineModel.FrameValue(id))
                    });
                var original = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                var unsupported = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                if (!snip) unsupported.m_BrushGuid = Guid.Empty;
                var visible = new List<Stroke> { original };
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var previous));

                long before = drawing.ContentRevision;
                drawing.MarkContentChanged();
                // A cut can leave the original with no valid section, even when the new half is valid.
                if (snip) original.m_ControlPointsToDrop = new[] { false, true, true };
                visible.Add(unsupported);
                var hint = default(ImmAnimationTrackSnapshot.StrokeMembershipEdit)
                    .Advance(unsupported, id, before, drawing.ContentRevision, snip ? original : null);
                (int Track, int Frame, string Reason) issue = default;
                Assert.IsFalse(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out _, previous, membership: hint,
                    reportFallback: (trackId, frame, reason) => issue = (trackId, frame, reason)));
                Assert.AreEqual((track.Id, 0), (issue.Track, issue.Frame));
                StringAssert.Contains(snip ? "stroke geometry" : "brush", issue.Reason);
                Assert.AreEqual(1, previous.Drawings[0].Strokes.Length);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void DuplicatingAMovedSelectionReprojectsTheOriginal()
        {
            var go = new GameObject("Selection membership projection test canvas");
            go.SetActive(false);
            try
            {
                var id = new AnimationDrawingId(1);
                var drawing = new FrameDrawing(id, go.AddComponent<CanvasScript>());
                var track = new AnimationTimelineModel.Track(1, true, false, 1,
                    new List<AnimationTimelineModel.Span>
                    {
                        new AnimationTimelineModel.Span(0, 1, new AnimationTimelineModel.FrameValue(id))
                    });
                var retained = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                var original = MakeStroke(Quill.BRUSH_QUILL_CUBE);
                var copy = MakeStroke(Quill.BRUSH_QUILL_CUBE);
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => new[] { original, retained },
                    _ => false, out var previous));
                var edits = new ImmAnimationTrackSnapshot.StrokeChanges(drawing, drawing.ContentRevision)
                    { MayChangeMembership = true };
                edits.Strokes.UnionWith(new[] { original, copy });
                drawing.MarkContentChanged();
                edits.After = drawing.ContentRevision;
                var visible = new[] { original, copy, retained };
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var inserted, previous, changes: edits));
                Assert.AreSame(previous.Drawings[0].Strokes[1].Points, inserted.Drawings[0].Strokes[2].Points);

                // The same command can bake the selection transform into the original before copying.
                for (int i = 0; i < original.m_ControlPoints.Length; ++i)
                    original.m_ControlPoints[i].m_Pos += Vector3.right;
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var moved, previous, changes: edits));
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(original, out var expected, out _));
                Assert.AreEqual(expected.Points[0].Position, moved.Drawings[0].Strokes[0].Points[0].Position);
                Assert.AreNotEqual(previous.Drawings[0].Strokes[0].Points[0].Position, expected.Points[0].Position);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void DeferredEraseAndUndoReuseUntouchedPaintOnAHold()
        {
            var memory = new LinkedList<Stroke>();
            var marks = new[] { MakeStroke(Quill.BRUSH_QUILL_CYLINDER), MakeStroke(Quill.BRUSH_QUILL_CUBE),
                MakeStroke(Quill.BRUSH_QUILL_ELLIPSE), MakeStroke(Quill.BRUSH_QUILL_RIBBON) };
            for (int i = 0; i < marks.Length; ++i)
            {
                marks[i].m_MemoryOrder = i;
                memory.AddLast(marks[i].m_NodeByTime);
            }
            var id = new AnimationDrawingId(1);
            var drawing = new FrameDrawing(id, marks, TrTransform.identity);
            var track = new AnimationTimelineModel.Track(1, true, false, 3,
                new List<AnimationTimelineModel.Span>
                {
                    new AnimationTimelineModel.Span(0, 3, new AnimationTimelineModel.FrameValue(id))
                });
            Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing,
                _ => throw new InvalidOperationException(), _ => false, out var original));
            var previous = original;
            foreach (bool undo in new[] { false, true, false })
            {
                var edits = new ImmAnimationTrackSnapshot.StrokeChanges(drawing, drawing.ContentRevision)
                    { MayChangeMembership = true };
                foreach (int i in new[] { 0, 2 })
                {
                    edits.Strokes.Add(marks[i]);
                    if (undo) memory.AddLast(marks[i].m_NodeByTime);
                    else memory.Remove(marks[i].m_NodeByTime);
                }
                drawing.MarkContentChanged();
                edits.After = drawing.ContentRevision;
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing,
                    _ => throw new InvalidOperationException(), _ => false, out var current, previous, changes: edits));
                Assert.IsTrue(current.TryGetStrokeOrder(drawing, out var order));
                CollectionAssert.AreEqual(undo ? marks : new[] { marks[1], marks[3] }, order);
                Assert.AreSame(original.Drawings[0].Strokes[1].Points, current.Drawings[0].Strokes[undo ? 1 : 0].Points);
                Assert.AreSame(original.Drawings[0].Strokes[3].Points, current.Drawings[0].Strokes[undo ? 3 : 1].Points);
                CollectionAssert.AreEqual(original.Frames, current.Frames);
                previous = current;
            }
        }

        [Test]
        public void DeferredRepaintReusesOrderOnlyForTheProjectedRevision()
        {
            var go = new GameObject("Repaint projection test canvas");
            go.SetActive(false);
            try
            {
                var id = new AnimationDrawingId(1);
                var drawing = new FrameDrawing(id, go.AddComponent<CanvasScript>());
                var track = new AnimationTimelineModel.Track(1, true, false, 2,
                    new List<AnimationTimelineModel.Span>
                    {
                        new AnimationTimelineModel.Span(0, 2, new AnimationTimelineModel.FrameValue(id))
                    });
                var resized = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                var widest = MakeStroke(Quill.BRUSH_QUILL_CUBE);
                var visible = new[] { resized, widest };
                var memory = new LinkedList<Stroke>();
                foreach (var stroke in visible)
                {
                    stroke.m_IntendedCanvas = drawing.Canvas;
                    stroke.IsDeferredPaint = true;
                    memory.AddLast(stroke.m_NodeByTime);
                }
                widest.m_BrushSize *= 2;
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var previous));
                Assert.IsTrue(previous.TryGetStrokeOrder(drawing, out var order));
                var edits = new ImmAnimationTrackSnapshot.StrokeChanges(drawing, drawing.ContentRevision)
                {
                    OnlyDeferredEdits = true
                };
                edits.Strokes.Add(resized);
                resized.m_BrushSize *= .5f;
                resized.m_BrushGuid = new Guid(Quill.BRUSH_QUILL_ELLIPSE);
                drawing.MarkContentChanged();
                edits.After = drawing.ContentRevision;
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing,
                    _ => throw new InvalidOperationException("Repaint enumerated the canvas"),
                    _ => false, out var current, previous, changes: edits));
                Assert.IsTrue(current.TryGetStrokeOrder(drawing, out var reused));
                Assert.AreSame(order, reused);
                Assert.AreSame(previous.Drawings[0].Strokes[1].Points, current.Drawings[0].Strokes[1].Points);
                Assert.AreEqual(previous.Drawings[0].BiggestStroke, current.Drawings[0].BiggestStroke);
                Assert.AreEqual(BrushSectionType.Ellipse, current.Drawings[0].Strokes[0].Brush);
                Assert.AreEqual(.5f, current.Drawings[0].Strokes[0].Points[2].Width);

                // A later deletion invalidates the hint even when the repainted stroke is still live.
                drawing.MarkContentChanged();
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => new[] { resized },
                    _ => false, out var afterDelete, previous, changes: edits));
                Assert.AreEqual(1, afterDelete.Drawings[0].Strokes.Length);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void ScalingSelectionRecomputesPackingWidthAndRejectsStaleTransferHints()
        {
            var go = new GameObject("Transform projection test canvas");
            go.SetActive(false);
            try
            {
                var id = new AnimationDrawingId(1);
                var drawing = new FrameDrawing(id, go.AddComponent<CanvasScript>());
                var track = new AnimationTimelineModel.Track(1, true, false, 1,
                    new List<AnimationTimelineModel.Span>
                    {
                        new AnimationTimelineModel.Span(0, 1, new AnimationTimelineModel.FrameValue(id))
                    });
                var retained = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                var scaled = MakeStroke(Quill.BRUSH_QUILL_CUBE);
                scaled.m_BrushSize *= 2;
                var visible = new[] { retained, scaled };
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var previous));
                var edits = new ImmAnimationTrackSnapshot.StrokeChanges(drawing, drawing.ContentRevision);
                scaled.m_BrushScale *= .25f;
                edits.Strokes.Add(scaled);
                drawing.MarkContentChanged();
                edits.After = drawing.ContentRevision;
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var current, previous, changes: edits));
                Assert.AreEqual(previous.Drawings[0].BiggestStroke * .5f, current.Drawings[0].BiggestStroke);
                Assert.AreSame(previous.Drawings[0].Strokes[0].Points, current.Drawings[0].Strokes[0].Points);

                // An unrelated edit after the transfer must force a fresh compatibility check.
                retained.m_BrushGuid = Guid.Empty;
                drawing.MarkContentChanged();
                Assert.IsFalse(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out _, previous, changes: edits));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void RemovingWidestTailStrokeRecalculatesTheDrawingWidth()
        {
            var go = new GameObject("Projection test canvas");
            go.SetActive(false);
            try
            {
                var id = new AnimationDrawingId(1);
                var drawing = new FrameDrawing(id, go.AddComponent<CanvasScript>());
                var track = new AnimationTimelineModel.Track(1, true, false, 1,
                    new List<AnimationTimelineModel.Span>
                    {
                        new AnimationTimelineModel.Span(0, 1, new AnimationTimelineModel.FrameValue(id))
                    });
                var retained = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                var removed = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
                removed.m_BrushSize *= 2;
                var visible = new List<Stroke> { retained, removed };
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var previous));

                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var verified, previous, verifyCachedGeometry: _ => Assert.Fail("Paint changed.")));
                Assert.AreSame(previous.Layer, verified.Layer, "Unchanged paint should not restart shared playback.");

                long before = drawing.ContentRevision;
                visible.RemoveAt(1);
                drawing.MarkContentChanged();
                var hint = default(ImmAnimationTrackSnapshot.StrokeMembershipEdit)
                    .Advance(removed, id, before, drawing.ContentRevision);
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryCreate(track, _ => drawing, _ => visible,
                    _ => false, out var current, previous, membership: hint));
                Assert.AreSame(previous.Frames, current.Frames, "Removing a stroke kept the same exposure.");
                Assert.AreNotSame(previous.Layer, current.Layer, "The edited layer must still reach IMM.");
                Assert.Less(current.Drawings[0].BiggestStroke, previous.Drawings[0].BiggestStroke);
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(retained, out _, out float expected));
                Assert.AreEqual(expected, current.Drawings[0].BiggestStroke);
                Assert.AreSame(previous.Drawings[0].Strokes[0].Points, current.Drawings[0].Strokes[0].Points);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }


        [Test]
        public void ReshapedRibbonKeepsRollAndProjectsThroughUnequalSegments()
        {
            var stroke = MakeStroke(Quill.BRUSH_QUILL_RIBBON);
            var points = stroke.m_ControlPoints;
            points[1].m_Pos += Vector3.right + Vector3.forward * 0.5f;
            points[1].m_Orient = Quaternion.AngleAxis(90, Vector3.forward);
            Assert.IsFalse(ImmAnimationTrackSnapshot.TryProjectStroke(stroke, out _, out _));
            ImmAnimationTrackSnapshot.AlignReshapedSections(points, null);
            Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(stroke, out var projected, out _));
            Assert.That(projected.Points[1].Normal.x, Is.LessThan(-0.9f));
        }

        [Test]
        public void RejectsUnsupportedBrushAndTiltedSections()
        {
            var stroke = MakeStroke(Quill.BRUSH_QUILL_RIBBON);
            stroke.m_BrushGuid = Guid.Empty;
            Assert.IsFalse(ImmAnimationTrackSnapshot.TryProjectStroke(stroke, out _, out _));
            stroke.m_BrushGuid = new Guid(Quill.BRUSH_QUILL_RIBBON);
            stroke.m_ControlPoints[1].m_Orient = new Quaternion(0, 0.70710677f, 0, 0.70710677f);
            Assert.IsFalse(ImmAnimationTrackSnapshot.TryProjectStroke(stroke, out _, out _));
        }

        [Test]
        public void SweepOnlyConnectsConsecutiveSamplesOnTheSameExposure()
        {
            var sweep = new ImmStrokeSweep();
            var pose = TrTransform.identity;
            Vector3? Sample(int tick, int drawing = 1, long revision = 1, int frame = 0, float radius = 1) =>
                sweep.Advance(new AnimationDrawingId(drawing), revision, frame, tick, pose,
                    new Vector3(0, 0, tick), radius);

            Assert.IsNull(Sample(1));
            Assert.AreEqual(Vector3.forward, Sample(2));
            Assert.IsNull(Sample(4), "Skipped input update");
            Assert.IsNull(Sample(5, frame: 1), "Different frame of the same hold");
            Assert.IsNull(Sample(6, frame: 1, revision: 2), "Drawing edited");
            Assert.IsNull(Sample(7, drawing: 2, frame: 1, revision: 2), "Different drawing");
            Assert.IsNull(Sample(8, drawing: 2, frame: 1, revision: 2, radius: 2));
            pose.scale = 2;
            Assert.IsNull(Sample(9, drawing: 2, frame: 1, revision: 2, radius: 2));
            sweep.Reset();
            Assert.IsNull(Sample(10, drawing: 2, frame: 1, revision: 2, radius: 2), "New gesture");
        }

        [Test]
        public void StrokeOrdinalsUseTheProjectedDrawingAndRejectPartialSelections()
        {
            // Identical geometry and timestamps must not make strokes interchangeable.
            var first = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
            var middle = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
            var last = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
            var order = new[] { first, middle, last };
            Assert.IsTrue(ImmAnimationTrackSnapshot.TryGetStrokeOrdinals(
                order, new[] { last, first }, out var indices));
            CollectionAssert.AreEqual(new[] { 0, 2 }, indices);

            var other = MakeStroke(Quill.BRUSH_QUILL_CYLINDER);
            Assert.IsFalse(ImmAnimationTrackSnapshot.TryGetStrokeOrdinals(
                order, new[] { first, other }, out indices));
            Assert.IsNull(indices);
            Assert.IsFalse(ImmAnimationTrackSnapshot.TryGetStrokeOrdinals(
                order, new[] { first, first }, out _));
            Assert.IsFalse(ImmAnimationTrackSnapshot.TryGetStrokeOrdinals(
                order, Array.Empty<Stroke>(), out _));
        }

        private static Stroke MakeStroke(string guid)
        {
            var points = new PointerManager.ControlPoint[3];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new PointerManager.ControlPoint
                {
                    m_Pos = new Vector3(1, 2, i + 1),
                    m_Orient = Quaternion.identity,
                    m_Pressure = 0.5f + i * 0.25f,
                    m_TimestampMs = (uint)(100 + i * 10)
                };
            }
            return new Stroke
            {
                m_BrushGuid = new Guid(guid), m_BrushSize = 0.5f, m_BrushScale = 4,
                m_Color = Color.white, m_ControlPoints = points
            };
        }
    }
}
