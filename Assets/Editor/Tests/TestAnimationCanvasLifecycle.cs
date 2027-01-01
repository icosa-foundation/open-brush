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
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using NUnit.Framework;
using TiltBrush.FrameAnimation;
using SQ = SharpQuill;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace TiltBrush.Tests
{
    internal class TestAnimationCanvasLifecycle
    {
        private const string kLogPrefix = "[OB_ANIM_P3_INTEGRATION]";
        private const string kPlayModeOptionsKey = "OB_ANIM_TEST.PlayModeOptionsEnabled";

        private const string kBatchInputKey = "OB_ANIM_TEST.BatchInput";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AddBatchInputDevices()
        {
            if (!Application.isBatchMode || !SessionState.GetBool(kBatchInputKey, false)) return;
            if (UnityEngine.InputSystem.Keyboard.current == null)
                UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Keyboard>();
            if (UnityEngine.InputSystem.Mouse.current == null)
                UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Mouse>();
        }

        internal static void PrepareRuntimeScene()
        {
            // These integration tests require fresh app singletons. With fast Play mode
            // enabled, the runner also loses its setup log scope across static cleanup.
            SessionState.SetBool(kPlayModeOptionsKey, EditorSettings.enterPlayModeOptionsEnabled);
            SessionState.SetBool(kBatchInputKey, Application.isBatchMode);
            EditorSettings.enterPlayModeOptionsEnabled = false;
            // EditMode tests run in a bootstrap scene, not the previously open user scene.
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            Config config = UnityEngine.Object.FindFirstObjectByType<Config>();
            Assert.IsNotNull(config);
            config.m_FakeCommandLineArgsInEditor = "-batchmode --EnableMonoscopicMode";
        }

        internal static void RestoreRuntimeEditorSettings()
        {
            EditorSettings.enterPlayModeOptionsEnabled = SessionState.GetBool(kPlayModeOptionsKey, true);
            SessionState.EraseBool(kPlayModeOptionsKey);
            SessionState.EraseBool(kBatchInputKey);
        }

        [UnitySetUp]
        public IEnumerator EnterRuntime()
        {
            PrepareRuntimeScene();
            // LuaManager does not currently clear its private singleton when Play mode exits.
            // Isolate repeated Play-mode integration cases from that existing lifecycle bug.
            typeof(LuaManager).GetField(
                "m_Instance", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, null);
            yield return new EnterPlayMode();
            float deadline = Time.realtimeSinceStartup + 60f;
            while ((App.Instance == null || App.Scene == null || App.Scene.animationUI_manager == null ||
                    WidgetManager.m_Instance == null) &&
                Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.IsNotNull(App.Instance, $"{kLogPrefix} Open Brush App did not initialize");
            Assert.IsNotNull(App.Scene, "Open Brush scene did not initialize");
            Assert.IsNotNull(App.Scene.animationUI_manager,
                "Animation manager did not initialize");
            Assert.IsNotNull(WidgetManager.m_Instance,
                "Widget manager did not initialize");
            while (App.CurrentState != App.AppState.Standard &&
                Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.AreEqual(
                App.AppState.Standard, App.CurrentState,
                "Open Brush did not finish entering its normal interactive state");
        }

        [UnityTearDown]
        public IEnumerator ExitRuntime()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
            RestoreRuntimeEditorSettings();
        }


        private static Stroke AddPaintStroke(CanvasScript canvas, Guid brush, bool freehand = false)
        {
            var points = Enumerable.Range(0, 4).Select(i => new PointerManager.ControlPoint
            {
                m_Pos = Vector3.forward * (i * 0.1f),
                m_Orient = Quaternion.identity,
                m_Pressure = 1,
                m_TimestampMs = (uint)i
            }).ToArray();
            var stroke = new Stroke
            {
                m_BrushGuid = brush,
                m_Color = Color.red, m_BrushScale = 1, m_BrushSize = 0.1f,
                m_ControlPoints = points, m_ControlPointsToDrop = new bool[points.Length]
            };
            stroke.Recreate(canvas: canvas);
            Assert.IsNotNull(stroke.m_BatchSubset);
            Assert.Greater(stroke.m_BatchSubset.m_VertLength, 0);
            if (freehand)
            {
                var subset = stroke.m_BatchSubset;
                SketchMemoryScript.m_Instance.MemorizeBatchedBrushStroke(subset, stroke.m_Color, brush,
                    stroke.m_BrushSize, stroke.m_BrushScale, points.ToList(), SketchMemoryScript.StrokeFlags.None,
                    null, 0.3f, stroke.m_Seed, isFinalStroke: true);
                return subset.m_Stroke;
            }
            SketchMemoryScript.m_Instance.MemoryListAdd(stroke);
            return stroke;
        }

        [UnityTest]
        public IEnumerator ImmSharesOneDocumentAndKeepsUnsupportedTracksOnCanvas()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM paint track needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3 }, new[] { 1, 1 }, new[] { 3 } },
                new List<bool> { true, true, true });
            var held = manager.GetOrCreateContentCanvas(0, 0);
            var first = manager.GetOrCreateContentCanvas(1, 0);
            var fallback = manager.GetOrCreateContentCanvas(2, 0);
            var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
            var heldStroke = AddPaintStroke(held, brush);
            var firstStroke = AddPaintStroke(first, brush);
            var unopened = new Stroke(firstStroke);
            unopened.SetParent(null);
            manager.SetUnmaterializedDrawing(1, 1, new[] { unopened }, TrTransform.identity);
            AddPaintStroke(fallback, BrushCatalog.m_Instance.DefaultBrush.m_Guid);

            var options = new SerializedObject(manager);
            options.FindProperty("m_ImmPaintTrackIndex").intValue = -1;
            options.FindProperty("m_UseImmPaintTrack").boolValue = false;
            options.ApplyModifiedPropertiesWithoutUndo();
            var camera = App.VrSdk.GetVrCamera();
            var previous = camera.targetTexture;
            var target = RenderTexture.GetTemporary(256, 256, 24);
            var config = App.UserConfig;
            bool previousFlag = config.Flags.UseImmAnimationPlayback;
            try
            {
                config.Flags.UseImmAnimationPlayback = true;
                camera.targetTexture = target;
                manager.SelectTimelineFrame(0, 0);
                manager.TimelineSlideDown(true);
                float deadline = Time.realtimeSinceStartup + 30f;
                while (held.gameObject.activeSelf && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                }
                Assert.IsFalse(held.gameObject.activeSelf);
                Assert.IsFalse(first.gameObject.activeSelf);
                Assert.IsTrue(fallback.gameObject.activeSelf);
                Assert.IsTrue(App.Scene.LayerCanvasesSerialized().All(layer => layer.Visible),
                    "IMM suppression must not persist as hidden layers");

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var player = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", flags).GetValue(manager);
                var document = (ImmPlayer.ImmDocument)player.GetType().GetField("_document", flags).GetValue(player);
                var paint = document.GetLayersManaged().Where(l => l.Type == ImmPlayer.ImmDocument.LayerType.Paint).ToArray();
                Assert.AreEqual(2, paint.Length);
                ulong Drawing(int layer, int frame)
                {
                    Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetFrameDrawing(
                        document.DocumentId, paint[layer].Id, frame, out var handle));
                    return handle;
                }
                Assert.AreEqual(Drawing(0, 0), Drawing(0, 2));
                Assert.AreNotEqual(Drawing(1, 0), Drawing(1, 1));
                Assert.AreNotEqual(Drawing(1, 1), Drawing(1, 2), "A shorter track must end in a blank.");

                // A transient mask must never create a history revision. A failed
                // second layer also has to leave the whole document usable.
                var paintPlayer = (ImmPlayer.Authoring.ImmLivePaintTrack)player;
                var layers = (ImmPlayer.Authoring.ImmLivePaintTrack.Layer[])typeof(AnimationUI_Manager)
                    .GetField("m_ImmLayers", flags).GetValue(manager);
                ulong beforeMask = Revision();
                var ordinal = new[] { 0 };
                Assert.IsTrue(paintPlayer.TrySetGripMasks(0, (layers[0], ordinal), (layers[1], ordinal)));
                Assert.IsTrue(paintPlayer.ClearGripMasks());
                Assert.IsFalse(paintPlayer.TrySetGripMasks(0, (layers[0], ordinal), (layers[1], new[] { -1 })));
                Assert.IsTrue(paintPlayer.TrySetGripMasks(0, (layers[0], ordinal)));
                Assert.AreEqual(beforeMask, Revision());
                manager.TimelineSlideDown(false);
                Assert.AreEqual(beforeMask, Revision());
                Assert.IsTrue(held.gameObject.activeSelf);
                Vector3 tip = held.Pose * (Vector3.forward * 0.25f);
                float radius = held.Pose.scale * 0.08f;
                Assert.IsTrue(manager.TryPickImmStroke(held, tip, radius, out var picked));
                Assert.AreSame(heldStroke, picked);
                Assert.IsTrue(manager.TryPickImmStroke(held, held.Pose * Vector3.back, radius, out picked));
                Assert.IsNull(picked);
                Assert.IsFalse(manager.TryPickImmStroke(fallback, tip, radius, out _));
                var touches = new List<Stroke>();
                Assert.IsTrue(manager.TryGetImmStrokeIntersections(held, tip, radius, touches));
                CollectionAssert.AreEqual(new[] { heldStroke }, touches);
                Assert.IsTrue(manager.TryGetImmStrokeIntersections(held, held.Pose * Vector3.back, radius, touches));
                Assert.IsEmpty(touches);
                Assert.IsFalse(manager.TryGetImmStrokeIntersections(fallback, tip, radius, touches));
                Assert.AreEqual(beforeMask, Revision(), "Picking must not create a history edit.");
                Assert.IsTrue(first.gameObject.activeSelf);
                Assert.IsTrue(fallback.gameObject.activeSelf);

                ulong Revision()
                {
                    Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetRevisions(
                        document.DocumentId, out var revisions));
                    return revisions.Presented;
                }
                IEnumerator WaitForCommit(ulong previousRevision)
                {
                    float end = Time.realtimeSinceStartup + 15f;
                    while (Revision() == previousRevision && Time.realtimeSinceStartup < end)
                    {
                        camera.Render();
                        yield return null;
                    }
                    Assert.AreEqual(previousRevision + 1, Revision(), "Expected one native commit for both layers.");
                }

                Assert.AreEqual("miss", manager.RecolorFrameAt(0, 0, Vector3.back, 0.08f, Color.blue));
                Assert.AreEqual("unavailable", manager.RecolorFrameAt(2, 0, Vector3.zero, 1, Color.blue));
                Assert.AreEqual(beforeMask, Revision());
                string result;
                float timeout = Time.realtimeSinceStartup + 15f;
                do
                {
                    result = manager.RecolorFrameAt(1, 1, Vector3.forward * 0.25f, 0.08f, Color.blue);
                    if (result != "pending") break;
                    camera.Render();
                    yield return null;
                } while (Time.realtimeSinceStartup < timeout);
                Assert.AreEqual("changed", result);
                Assert.AreEqual(Color.blue, unopened.m_Color);
                yield return WaitForCommit(beforeMask);
                Assert.AreEqual(0, manager.FrameOn);
                Assert.IsNull(unopened.Canvas);
                ulong afterPick = Revision();
                SketchMemoryScript.m_Instance.StepBack();
                yield return WaitForCommit(afterPick);
                Assert.AreEqual(Color.red, unopened.m_Color);
                Assert.IsNull(unopened.Canvas);

                Assert.IsTrue(manager.TryGetFrameDrawingForTests(held, out var heldDrawing));
                Assert.IsTrue(manager.TryGetFrameDrawingForTests(first, out var firstDrawing));
                long heldRevision = heldDrawing.ContentRevision, firstRevision = firstDrawing.ContentRevision;
                var repaint = new BaseCommand();
                new RepaintStrokeCommand(heldStroke, Color.blue, brush, heldStroke.m_BrushSize, repaint);
                new RepaintStrokeCommand(firstStroke, Color.green, brush, firstStroke.m_BrushSize, repaint);
                ulong before = Revision();
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(repaint);
                Assert.IsFalse(manager.TryPickImmStroke(held, tip, radius, out _),
                    "Do not resolve ordinals from the previous revision.");
                Assert.Greater(heldDrawing.ContentRevision, heldRevision);
                Assert.Greater(firstDrawing.ContentRevision, firstRevision);
                yield return WaitForCommit(before);
                before = Revision();
                SketchMemoryScript.m_Instance.StepBack();
                yield return WaitForCommit(before);
                Assert.AreEqual(Color.red, heldStroke.m_Color);
                Assert.AreEqual(Color.red, firstStroke.m_Color);
                before = Revision();
                SketchMemoryScript.m_Instance.StepForward();
                yield return WaitForCommit(before);
                Assert.AreEqual(Color.blue, heldStroke.m_Color);
                Assert.AreEqual(Color.green, firstStroke.m_Color);

                // Duplicate the three-frame hold. The other paint layer gains blank
                // padding and the incompatible track stays under Open Brush control.
                IEnumerator WaitForDrawing(CanvasScript canvas, int frames)
                {
                    float end = Time.realtimeSinceStartup + 15f;
                    do
                    {
                        camera.Render();
                        yield return null;
                    } while (!manager.IsPresentedByImm(canvas) && Time.realtimeSinceStartup < end);
                    Assert.IsTrue(manager.IsPresentedByImm(canvas));
                    Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                    Assert.IsFalse(manager.IsPresentedByImm(fallback));
                    var status = Newtonsoft.Json.Linq.JObject.FromObject(ApiMethods.CaptureAnimationStatus(manager));
                    Assert.IsTrue((bool)status["immEnabled"]);
                    Assert.IsTrue((bool)status["immFramePresented"]);
                    Assert.IsTrue((bool)status["tracks"][manager.GetCanvasLocation(canvas).Item1]["immPresented"]);
                    Assert.IsFalse((bool)status["tracks"][2]["immPresented"]);
                    Assert.IsNotEmpty((string)status["tracks"][2]["lastImmFallback"]);
                    CollectionAssert.AreEqual(new[] { frames, frames }, document.GetLayersManaged()
                        .Where(layer => layer.Type == ImmPlayer.ImmDocument.LayerType.Paint)
                        .Select(layer => layer.PaintNumFrames));
                }

                var original = Drawing(0, 0);
                var blank = Drawing(1, 2);
                // Coalesce an edit to existing paint and a structural change in
                // the same native tick. Undo both before the next refresh too.
                var change = new BaseCommand();
                new RepaintStrokeCommand(firstStroke, Color.yellow, brush, firstStroke.m_BrushSize, change);
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(change);
                var copy = manager.DuplicateKeyFrame(0, 0);
                Assert.IsTrue(copy.Succeeded);
                manager.TimelineSlideDown(true);
                yield return WaitForDrawing(copy.CreatedCanvas, 6);
                Assert.AreEqual(original, Drawing(0, 0));
                Assert.AreNotEqual(original, Drawing(0, 3));
                Assert.AreEqual(Drawing(0, 3), Drawing(0, 5));
                Assert.AreEqual(blank, Drawing(1, 5));
                Assert.AreEqual(Color.yellow, firstStroke.m_Color);
                manager.RestoreKeyFrameOperation(copy, (0, 0));
                SketchMemoryScript.m_Instance.StepBack();
                yield return WaitForDrawing(held, 3);
                Assert.AreEqual(Color.green, firstStroke.m_Color);
                Assert.AreEqual(original, Drawing(0, 2));
                Assert.AreEqual(blank, Drawing(1, 2));
                manager.RestoreKeyFrameOperation(copy, copy.Location);
                yield return WaitForDrawing(copy.CreatedCanvas, 6);
                Assert.AreNotEqual(original, Drawing(0, 5));
                Assert.AreEqual(blank, Drawing(1, 5));
                config.Flags.UseImmAnimationPlayback = false;
                yield return null;
                Assert.IsFalse(manager.IsPresentedByImm(copy.CreatedCanvas));
                Assert.IsTrue(copy.CreatedCanvas.gameObject.activeSelf);
                manager.TimelineSlideDown(false);
                manager.DiscardKeyFrameOperationUndoState(copy, true);
            }
            finally
            {
                config.Flags.UseImmAnimationPlayback = previousFlag;
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [UnityTest]
        public IEnumerator ImmFreehandReleasesOnlyPresentedStrokesAndRestoresHistory()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM paint track needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 2 } }, new[] { true });
            var canvas = manager.GetOrCreateContentCanvas(0, 0);
            manager.SelectTimelineFrame(0, 0);
            var panel = SketchSurfacePanel.m_Instance;
            var oldTool = panel.ActiveToolType;
            var camera = App.VrSdk.GetVrCamera();
            var previous = camera.targetTexture;
            var target = RenderTexture.GetTemporary(256, 256, 24);
            IEnumerator WaitForHandoff(Stroke stroke)
            {
                Assert.IsTrue(stroke.IsGeometryEnabled);
                float deadline = Time.realtimeSinceStartup + 30f;
                while (!stroke.IsDeferredPaint && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                }
                Assert.IsTrue(stroke.IsDeferredPaint && manager.ImmFramePresented, manager.ImmPlaybackError);
                Assert.IsNull(stroke.m_BatchSubset);
                Assert.AreSame(canvas, stroke.Canvas);
            }
            try
            {
                camera.targetTexture = target;
                panel.EnableSpecificTool(BaseTool.ToolType.FreePaintTool);
                manager.SetImmPlaybackOverride(true);
                var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
                var first = AddPaintStroke(canvas, brush, freehand: true);
                yield return WaitForHandoff(first);
                var second = AddPaintStroke(canvas, brush, freehand: true);
                yield return WaitForHandoff(second);
                Assert.IsTrue(first.IsDeferredPaint);
                var memory = SketchMemoryScript.m_Instance;
                memory.StepBack();
                Assert.IsTrue(first.IsDeferredPaint && !second.IsDeferredPaint);
                memory.StepForward();
                Assert.IsTrue(first.IsDeferredPaint && second.IsDeferredPaint);
                Assert.AreSame(canvas, manager.GetTimelineCanvas(0, 1));
                memory.StepBack();
                manager.SetImmPlaybackOverride(false);
                Assert.IsTrue(first.IsGeometryEnabled);
                Assert.AreEqual(Stroke.Type.NotCreated, second.m_Type);
                memory.StepForward();
                Assert.IsTrue(second.IsGeometryEnabled);
            }
            finally
            {
                manager.SetImmPlaybackOverride(false);
                panel.EnableSpecificTool(oldTool);
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [UnityTest]
        public IEnumerator ImmEraseAndSelectOpenOnlyTheSelectedStroke()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM paint track needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 2 } }, new[] { true });
            var first = manager.GetOrCreateContentCanvas(0, 0);
            var original = AddPaintStroke(first, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var left = new Stroke(original);
            var right = new Stroke(original);
            left.SetParent(null);
            right.SetParent(null);
            right.m_ControlPoints = right.m_ControlPoints.ToArray();
            for (int i = 0; i < right.m_ControlPoints.Length; ++i)
                right.m_ControlPoints[i].m_Pos += Vector3.right;
            right.m_ColorOverrideMode = ColorOverrideMode.Replace;
            right.m_OverrideColors = new List<Color32?> { null, null, Color.blue, Color.blue };
            manager.SetUnmaterializedDrawing(0, 1, new[] { left, right }, TrTransform.identity);
            manager.SelectTimelineFrame(0, 0);
            var panel = SketchSurfacePanel.m_Instance;
            var oldTool = panel.ActiveToolType;
            var camera = App.VrSdk.GetVrCamera();
            var previous = camera.targetTexture;
            var target = RenderTexture.GetTemporary(256, 256, 24);
            IEnumerator WaitForPresentation()
            {
                float deadline = Time.realtimeSinceStartup + 30f;
                while (!manager.ImmFramePresented && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                }
                Assert.IsTrue(manager.ImmFramePresented, manager.ImmPlaybackError);
            }
            try
            {
                camera.targetTexture = target;
                manager.SetImmPlaybackOverride(true);
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation();
                manager.TimelineSlideDown(false);
                panel.EnableSpecificTool(BaseTool.ToolType.EraserTool);
                manager.SelectTimelineFrame(0, 1);
                yield return WaitForPresentation();
                var canvas = App.ActiveCanvas;
                Assert.AreSame(canvas, left.Canvas);
                Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);
                manager.SelectTimelineFrame(0, 0);
                Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);
                manager.SelectTimelineFrame(0, 2); // Return through the held exposure.
                yield return WaitForPresentation();
                Assert.AreSame(canvas, App.ActiveCanvas);
                Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);
                panel.EnableSpecificTool(BaseTool.ToolType.DropperTool);
                Assert.IsTrue(manager.TryPickImmStroke(canvas,
                    canvas.Pose * (Vector3.right + Vector3.forward * 0.25f), canvas.Pose.scale * 0.08f,
                    out var sampled, out var color));
                Assert.AreSame(right, sampled);
                Assert.That(color.b, Is.GreaterThan(0.99f));
                Assert.That(color.r, Is.LessThan(0.01f));
                Assert.That(sampled.SizeInRoomSpace, Is.GreaterThan(0));
                Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);

                var memory = SketchMemoryScript.m_Instance;
                var pointer = PointerManager.m_Instance;
                var previousColor = pointer.PointerColor;
                var options = (pointer.RecolorOn, pointer.RebrushOn, pointer.ResizeOn,
                    pointer.JitterOn, pointer.positionJitter);
                try
                {
                    pointer.RecolorOn = true;
                    pointer.RebrushOn = pointer.ResizeOn = pointer.JitterOn = false;
                    pointer.positionJitter = 0;
                    panel.EnableSpecificTool(BaseTool.ToolType.TintColorTool);
                    var tint = (TintColorTool)panel.ActiveTool;
                    var hits = new List<Stroke>();
                    var point = right.m_ControlPoints[2].m_Pos;
                    var untouched = right.GetColor(3);
                    Assert.IsTrue(manager.TryGetImmStrokeIntersections(canvas, canvas.Pose * point,
                        canvas.Pose.scale * 0.04f, hits, new ImmStrokeSweep()));
                    CollectionAssert.AreEqual(new[] { right }, hits);
                    pointer.PointerColor = Color.red;
                    var originalPoint = right.GetColor(2);
                    ApiManager.Instance.StartUndo();
                    try
                    {
                        Assert.IsTrue(tint.TintDeferredPaint(hits, point, 0.04f, 1f, true));
                        var firstTint = right.GetColor(2);
                        Assert.IsTrue(tint.TintDeferredPaint(hits, point, 0.04f, 1f, true));
                        Assert.AreNotEqual(firstTint, right.GetColor(2));
                        Assert.AreEqual(untouched, right.GetColor(3));

                        // The preview must reach IMM while the drag is still open.
                        yield return null;
                        yield return null;
                        yield return WaitForPresentation();
                        Assert.IsTrue(manager.TryPickImmStroke(canvas, canvas.Pose * point,
                            canvas.Pose.scale * 0.04f, out var hit, out var preview));
                        Assert.AreSame(right, hit);
                        Assert.That(preview.r, Is.GreaterThan(0.5f));
                        Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);
                    }
                    finally
                    {
                        ApiManager.Instance.EndUndo();
                    }
                    var tinted = right.GetColor(2);
                    memory.StepBack();
                    Assert.AreEqual(originalPoint, right.GetColor(2));
                    memory.StepForward();
                    Assert.AreEqual(tinted, right.GetColor(2));
                    Assert.IsTrue(tint.TintDeferredPaint(hits, point, 0.04f, 1f, false));
                    Assert.IsFalse(right.m_OverrideColors[2].HasValue);
                    Assert.AreEqual(untouched, right.GetColor(3));
                    memory.StepBack();
                    Assert.AreEqual(tinted, right.GetColor(2));
                    memory.StepBack();
                    yield return null;
                    yield return null;
                    yield return WaitForPresentation();
                    Assert.AreEqual(originalPoint, right.GetColor(2));
                    Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);

                    var tip = canvas.Pose * (Vector3.right + Vector3.forward * 0.25f);
                    var radius = canvas.Pose.scale * 0.08f;
                    panel.EnableSpecificTool(BaseTool.ToolType.ReshapeTool);
                    var reshape = (ReshapeTool)panel.ActiveTool;
                    var movedTip = canvas.Pose * (Vector3.right * 2 + Vector3.forward * 0.25f);
                    IEnumerator CheckReshape(bool moved)
                    {
                        yield return null;
                        yield return null;
                        yield return WaitForPresentation();
                        Assert.IsTrue(manager.TryGetImmStrokeIntersections(canvas, moved ? movedTip : tip,
                            radius, hits, new ImmStrokeSweep()));
                        CollectionAssert.AreEqual(new[] { right }, hits);
                        Assert.IsTrue(manager.TryGetImmStrokeIntersections(canvas, moved ? tip : movedTip,
                            radius, hits, new ImmStrokeSweep()));
                        Assert.IsEmpty(hits);
                        Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);
                    }

                    // A captured drag continues to update the stroke even away from its old hit.
                    yield return CheckReshape(false);
                    ApiManager.Instance.StartUndo();
                    try
                    {
                        for (int sample = 0; sample < 2; ++sample)
                        {
                            var points = right.m_ControlPoints.ToArray();
                            for (int i = 0; i < points.Length; ++i) points[i].m_Pos += Vector3.right * 0.5f;
                            reshape.ApplyStrokeModification(right, points);
                        }
                        Assert.AreEqual(1, ApiManager.Instance.ActiveUndo.ChildrenCount);
                        yield return CheckReshape(true);
                    }
                    finally
                    {
                        ApiManager.Instance.EndUndo();
                    }
                    memory.StepBack();
                    yield return CheckReshape(false);
                    memory.StepForward();
                    yield return CheckReshape(true);
                    memory.StepBack();
                    yield return CheckReshape(false);

                    pointer.PointerColor = Color.green;
                    panel.EnableSpecificTool(BaseTool.ToolType.RepaintTool);
                    Assert.IsTrue(manager.TryGetImmStrokeIntersections(canvas, tip, radius, hits, new ImmStrokeSweep()));
                    CollectionAssert.AreEqual(new[] { right }, hits);
                    var repaint = typeof(RepaintTool).GetMethod("HandleImmStrokeIntersections",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.IsTrue((bool)repaint.Invoke(panel.ActiveTool, new object[] { hits }));

                    IEnumerator CheckSample(bool green)
                    {
                        // Let SketchMemory submit its command batch and IMM publish the new revision.
                        yield return null;
                        yield return null;
                        yield return WaitForPresentation();
                        Assert.IsTrue(manager.TryPickImmStroke(canvas, tip, radius, out var hit, out var rgb));
                        Assert.AreSame(right, hit);
                        Assert.That(green ? rgb.g : rgb.b, Is.GreaterThan(0.99f));
                        Assert.IsTrue(left.IsDeferredPaint && right.IsDeferredPaint);
                    }
                    yield return CheckSample(true);
                    memory.StepBack();
                    yield return CheckSample(false);
                    memory.StepForward();
                    yield return CheckSample(true);

                    // Resize through the same tool on the hold. The original drawing and
                    // point colours must survive both history directions without meshes.
                    pointer.RecolorOn = false;
                    pointer.ResizeOn = true;
                    var brushPointer = pointer.MainPointer;
                    float previousSize = brushPointer.BrushSizeAbsolute;
                    float oldWidth = right.m_BrushSize;
                    try
                    {
                        brushPointer.BrushSize01 = brushPointer.BrushSize01 < 0.5f ? 0.9f : 0.1f;
                        float newWidth = brushPointer.BrushSizeAbsolute / Coords.CanvasPose.scale;
                        if (Mathf.Approximately(newWidth, oldWidth))
                        {
                            brushPointer.BrushSize01 = 0.5f;
                            newWidth = brushPointer.BrushSizeAbsolute / Coords.CanvasPose.scale;
                        }
                        Assert.IsTrue(RepaintTool.CanRepaintImmPaint);
                        Assert.IsTrue((bool)repaint.Invoke(panel.ActiveTool, new object[] { hits }));
                        yield return CheckSample(true);
                        Assert.That(right.m_BrushSize, Is.EqualTo(newWidth).Within(1e-6f));
                        Assert.AreEqual(oldWidth, left.m_BrushSize);
                        memory.StepBack();
                        yield return CheckSample(true);
                        Assert.AreEqual(oldWidth, right.m_BrushSize);
                        memory.StepForward();
                        yield return CheckSample(true);
                        Assert.That(right.m_BrushSize, Is.EqualTo(newWidth).Within(1e-6f));
                    }
                    finally
                    {
                        brushPointer.BrushSizeAbsolute = previousSize;
                    }

                    var source = pointer.GetPointer(InputManager.ControllerName.Brush);
                    var previousBrush = source.CurrentBrush;
                    float sourceSize = source.BrushSizeAbsolute;
                    try
                    {
                        pointer.RebrushOn = true;
                        source.SetBrush(BrushCatalog.m_Instance.DefaultBrush);
                        Assert.IsFalse(RepaintTool.CanRepaintImmPaint, "Combined edit needs canvas fallback");
                        pointer.ResizeOn = false;
                        var cube = new Guid(Quill.BRUSH_QUILL_CUBE);
                        source.SetBrush(BrushCatalog.m_Instance.GetBrush(cube));
                        Assert.IsTrue(RepaintTool.CanRepaintImmPaint);
                        Assert.IsTrue(manager.TryGetImmStrokeIntersections(canvas, tip, radius, hits, new ImmStrokeSweep()));
                        CollectionAssert.AreEqual(new[] { right }, hits);
                        Assert.IsTrue((bool)repaint.Invoke(panel.ActiveTool, new object[] { hits }));
                        yield return CheckSample(true);
                        Assert.AreEqual(cube, right.m_BrushGuid);
                        Assert.AreEqual(original.m_BrushGuid, left.m_BrushGuid);
                        memory.StepBack();
                        yield return CheckSample(true);
                        Assert.AreEqual(original.m_BrushGuid, right.m_BrushGuid);
                        memory.StepForward();
                        yield return CheckSample(true);
                        Assert.AreEqual(cube, right.m_BrushGuid);
                    }
                    finally
                    {
                        pointer.RebrushOn = false;
                        source.SetBrush(previousBrush);
                        source.BrushSizeAbsolute = sourceSize;
                    }
                }
                finally
                {
                    pointer.PointerColor = previousColor;
                    (pointer.RecolorOn, pointer.RebrushOn, pointer.ResizeOn,
                        pointer.JitterOn, pointer.positionJitter) = options;
                }
                panel.EnableSpecificTool(BaseTool.ToolType.EraserTool);
                var touches = new List<Stroke>();
                var sweep = new ImmStrokeSweep();
                void Touch()
                {
                    Assert.IsTrue(manager.TryGetImmStrokeIntersections(canvas,
                        canvas.Pose * (Vector3.forward * 0.25f), canvas.Pose.scale * 0.08f, touches, sweep));
                }
                Touch();
                CollectionAssert.AreEqual(new[] { left }, touches);
                memory.MemorizeDeleteSelection(left);
                yield return null;
                Assert.IsFalse(left.IsDeferredPaint);
                Assert.AreEqual(Stroke.Type.NotCreated, left.m_Type);
                Touch();
                Assert.IsEmpty(touches);
                memory.StepBack();
                Assert.IsTrue(left.IsDeferredPaint);
                memory.StepForward();
                Assert.IsFalse(left.IsDeferredPaint);
                memory.StepBack();
                panel.EnableSpecificTool(BaseTool.ToolType.SelectionTool);
                Touch();
                CollectionAssert.AreEqual(new[] { left }, touches);
                var select = typeof(SelectionTool).GetMethod("HandleImmStrokeIntersections",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsTrue((bool)select.Invoke(panel.ActiveTool, new object[] { touches }));
                Assert.AreSame(App.Scene.SelectionCanvas, left.Canvas);
                Assert.IsTrue(left.IsGeometryEnabled);
                Assert.IsTrue(right.IsDeferredPaint);
                Assert.AreEqual(Stroke.Type.NotCreated, right.m_Type);
                memory.StepBack();
                Assert.AreSame(canvas, left.Canvas);
                Assert.IsTrue(manager.HasReturnedPaint(canvas));
                Touch();
                Assert.IsEmpty(touches, "Returned geometry must be picked only by the canvas.");
                Assert.IsTrue(right.IsDeferredPaint);
                memory.StepForward();
                Assert.AreSame(App.Scene.SelectionCanvas, left.Canvas);
                manager.SetImmPlaybackOverride(false);
                Assert.IsTrue(right.IsGeometryEnabled);
                Assert.AreSame(App.Scene.SelectionCanvas, left.Canvas);
            }
            finally
            {
                manager.SetImmPlaybackOverride(false);
                panel.EnableSpecificTool(oldTool);
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [UnityTest]
        public IEnumerator ImmTrackVisibilityDeletionAndReorderingDuringPreview()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM paint track needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 2 }, new[] { 2 }, new[] { 2 } },
                new List<bool> { true, true, true });
            var first = manager.GetOrCreateContentCanvas(0, 0);
            var second = manager.GetOrCreateContentCanvas(1, 0);
            var fallback = manager.GetOrCreateContentCanvas(2, 0);
            var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
            AddPaintStroke(first, brush);
            AddPaintStroke(second, brush);
            AddPaintStroke(fallback, BrushCatalog.m_Instance.DefaultBrush.m_Guid);
            var options = new SerializedObject(manager);
            options.FindProperty("m_ImmPaintTrackIndex").intValue = -1;
            options.FindProperty("m_UseImmPaintTrack").boolValue = true;
            options.ApplyModifiedPropertiesWithoutUndo();

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var camera = App.VrSdk.GetVrCamera();
            var previous = camera.targetTexture;
            var target = RenderTexture.GetTemporary(256, 256, 24);
            IEnumerator WaitForLayers(bool includeSecond)
            {
                float deadline = Time.realtimeSinceStartup + 20f;
                do
                {
                    camera.Render();
                    yield return null;
                } while ((!manager.IsPresentedByImm(first) || manager.IsPresentedByImm(second) != includeSecond) &&
                         Time.realtimeSinceStartup < deadline);
                Assert.IsTrue(manager.IsPresentedByImm(first));
                Assert.AreEqual(includeSecond, manager.IsPresentedByImm(second));
                Assert.AreEqual(includeSecond, App.Scene.IsLayerVisible(second));
                Assert.IsFalse(second.gameObject.activeSelf);
            }
            string[] LayerNames()
            {
                var player = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", flags).GetValue(manager);
                var doc = (ImmPlayer.ImmDocument)player.GetType().GetField("_document", flags).GetValue(player);
                return doc.GetLayersManaged().Where(l => l.Type == ImmPlayer.ImmDocument.LayerType.Paint)
                    .Select(l => l.Name).ToArray();
            }
            try
            {
                camera.targetTexture = target;
                manager.SelectTimelineFrame(0, 0);
                manager.TimelineSlideDown(true);
                yield return WaitForLayers(true);
                var names = LayerNames();
                Assert.AreEqual(2, names.Length);
                var layers = typeof(AnimationUI_Manager).GetField("m_ImmLayers", flags);
                var original = layers.GetValue(manager);
                App.Scene.ToggleLayerVisibility(fallback);
                yield return null;
                Assert.IsFalse(fallback.gameObject.activeSelf);
                Assert.AreSame(original, layers.GetValue(manager), "Canvas-only changes should reuse both native layers.");
                App.Scene.ToggleLayerVisibility(fallback);

                App.Scene.ToggleLayerVisibility(second);
                Assert.IsFalse(App.Scene.IsLayerVisible(second));
                yield return WaitForLayers(false);
                CollectionAssert.AreEqual(new[] { names[0] }, LayerNames());
                App.Scene.ToggleLayerVisibility(second);
                yield return WaitForLayers(true);
                CollectionAssert.AreEqual(names, LayerNames());

                manager.MarkLayerAsDeleteRefresh(second);
                yield return WaitForLayers(false);
                manager.MarkLayerAsNotDeleteRefresh(second);
                yield return WaitForLayers(true);

                // Reorder through the same sparse edit path used by structural timeline edits.
                Action<List<AnimationTimelineModel.EditableTrack>> swap =
                    tracks => (tracks[0], tracks[1]) = (tracks[1], tracks[0]);
                typeof(AnimationUI_Manager).GetMethod("ApplySparseTimelineEdit", flags)
                    .Invoke(manager, new object[] { swap });
                yield return WaitForLayers(true);
                CollectionAssert.AreEqual(names.Reverse().ToArray(), LayerNames());
                manager.TimelineSlideDown(false);
                Assert.IsTrue(first.gameObject.activeSelf && second.gameObject.activeSelf && fallback.gameObject.activeSelf);
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static void WriteTestPicture(string path)
        {
            var texture = new Texture2D(4, 2, TextureFormat.RGBA32, false);
            texture.SetPixels(new[] { Color.red, Color.red, Color.green, Color.green,
                Color.blue, Color.blue, new Color(1, 1, 0), new Color(1, 1, 0) });
            File.WriteAllBytes(path, texture.EncodeToPNG());
            UnityEngine.Object.Destroy(texture);
        }

        private static ImageWidget AddImmPicture(AnimationUI_Manager manager, CanvasScript canvas, string path)
        {
            WriteTestPicture(path);
            var source = new ReferenceImage(path);
            var image = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.ImageWidgetPrefab);
            image.LoadingFromSketch = true;
            image.transform.SetParent(canvas.transform, false);
            source.SynchronousLoad();
            image.ReferenceImage = source;
            image.SetSignedWidgetSize(1);
            image.Show(bShow: true, bPlayAudio: false);
            image.TwoSided = true;
            image.UseLegacyTint = false;
            manager.NotifyWidgetAdded(image);
            return image;
        }

        [UnityTest]
        public IEnumerator ImmSoundSharesPlaybackClockAndHandsAudioBackToCanvas()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM preview needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 12, 4 }, new[] { 8, 8 } },
                new List<bool> { true, true });
            var paint = manager.GetOrCreateContentCanvas(0, 0);
            var canvas = manager.GetOrCreateContentCanvas(1, 0);
            AddPaintStroke(paint, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var widget = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.SoundClipWidgetPrefab);
            widget.transform.SetParent(canvas.transform, false);
            widget.gameObject.SetActive(true);
            var source = widget.GetComponent<AudioSource>();
            var clip = AudioClip.Create("IMM exposure", 12000, 1, 24000, false);
            var path = Path.Combine(Application.temporaryCachePath, $"ImmMixed-{Guid.NewGuid():N}.png");
            var camera = App.VrSdk.GetVrCamera();
            var previous = camera.targetTexture;
            var target = RenderTexture.GetTemporary(256, 256, 24);
            try
            {
                var image = AddImmPicture(manager, canvas, path);
                yield return null;
                var samples = new float[clip.samples];
                samples[0] = 0.5f;
                samples[samples.Length - 1] = -0.5f;
                Assert.IsTrue(clip.SetData(samples, 0));
                // Start with an undecoded widget. Drive its normal initialization event
                // explicitly so the first projection always runs before the clip is ready.
                source.playOnAwake = false;
                widget.SetAudioProperties(0.375f, true, 1f, 2f, 12f);
                widget.SetSoundClip(SoundClip.CreateDummySoundClip());
                var controller = widget.SoundClipController;
                Assert.AreEqual(0.375f, controller.Volume);
                controller.Volume = 0.25f;
                controller.Playing = false;
                var pending = widget.GetAudioSaveState();
                Assert.IsTrue(pending.paused);
                Assert.AreEqual(0.25f, pending.volume);
                controller.Playing = true;
                controller.Volume = 0.375f;
                manager.NotifyWidgetAdded(widget);
                manager.SelectTimelineFrame(0, 0);
                widget.transform.localPosition = new Vector3(1, 2, 3);
                var options = new SerializedObject(manager);
                options.FindProperty("m_ImmPaintTrackIndex").intValue = -1;
                options.FindProperty("m_UseImmPaintTrack").boolValue = true;
                options.ApplyModifiedPropertiesWithoutUndo();
                camera.targetTexture = target;
                manager.TimelineSlideDown(true);
                float deadline = Time.realtimeSinceStartup + 15;
                while (!manager.IsPresentedByImm(paint) && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                }
                Assert.IsTrue(manager.IsPresentedByImm(paint));
                Assert.IsFalse(manager.IsPresentedByImm(canvas));
                Assert.IsTrue(canvas.gameObject.activeSelf);
                Assert.IsTrue(manager.TryGetFrameDrawingForTests(canvas, out var drawing));
                long revision = drawing.ContentRevision;

                source.clip = clip;
                bool configuredBeforePlayback = false;
                controller.OnSoundClipInitialized += () =>
                    configuredBeforePlayback = !source.isPlaying && controller.Volume == 0.375f;
                controller.StartLoadedClip();
                Assert.IsTrue(configuredBeforePlayback);
                var media = new List<ImmAnimationMedia>();
                Assert.IsTrue(ImmAnimationMedia.TryAdd(1, canvas, widget, null, media, out _),
                    $"playing={controller.Playing}, parent={widget.transform.parent == canvas.transform}, mixer={source.outputAudioMixerGroup}, rolloff={source.rolloffMode}, load={clip.loadType}");
                var layer = media.Single().Properties;
                Assert.AreEqual(new Vector3(1, 2, -3), layer.Transform.Position);
                Assert.AreEqual(0.375f, layer.Sound.Gain);
                Assert.AreEqual(1, layer.Sound.Loop);
                Assert.AreEqual(2, layer.Sound.DistanceMin);
                Assert.AreEqual(12, layer.Sound.DistanceMax);
                var pcm = layer.SoundAudio.CopyData();
                Assert.AreEqual(24000, pcm.Length);
                Assert.AreEqual(16384, BitConverter.ToInt16(pcm, 0));
                Assert.AreEqual(-16384, BitConverter.ToInt16(pcm, pcm.Length - 2));

                deadline = Time.realtimeSinceStartup + 15;
                while (!manager.IsPresentedByImm(canvas) && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                }
                Assert.IsTrue(manager.IsPresentedByImm(canvas));
                Assert.AreEqual(revision, drawing.ContentRevision, "Finishing a load is not an edit.");
                Assert.IsFalse(source.isPlaying);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var player = (ImmPlayer.Authoring.ImmLivePaintTrack)typeof(AnimationUI_Manager)
                    .GetField("m_ImmPlayer", flags).GetValue(manager);
                var document = (ImmPlayer.ImmDocument)player.GetType().GetField("_document", flags).GetValue(player);
                Assert.IsTrue(document.HasAudio());
                Assert.IsTrue(manager.IsPresentedByImm(paint));
                Assert.AreEqual(1, document.GetLayersManaged().Count(l => l.Type == ImmPlayer.ImmDocument.LayerType.Picture));
                Assert.AreEqual(0f, document.GetVolume());
                manager.TimelineSlideDown(false);
                Assert.IsTrue(source.isPlaying);
                manager.StartAnimation();
                bool held = false, blank = false, looped = false;
                manager.ConfigurePlaybackDiagnosticsForTests(enabled: true, differential: true);
                deadline = Time.realtimeSinceStartup + 8;
                while (!looped && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                    if (!player.TryGetPlaybackFrame(out float frame))
                    {
                        Assert.IsFalse(held, "Native playback stopped before completing the loop.");
                        continue;
                    }
                    Assert.IsFalse(source.isPlaying);
                    Assert.AreEqual(1f, document.GetVolume());
                    var layers = document.GetLayersManaged();
                    var sound = layers.Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Sound);
                    var picture = layers.Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Picture);
                    Assert.AreEqual(picture.IsVisible, sound.IsVisible);
                    if (!held && frame >= 1 && frame < 7 && sound.IsVisible)
                    {
                        held = true;
                        var pose = widget.LocalTransform;
                        pose.translation += Vector3.forward;
                        widget.LocalTransform = pose;
                        image.Opacity = 0.35f;
                        controller.Volume = 0.25f;
                        controller.Loop = false;
                        manager.ResetPlaybackDiagnosticsForTests();
                    }
                    // The picture and sound end at frame 8, then paint ends at 12.
                    if (held && frame >= 12 && !sound.IsVisible)
                    {
                        if (!blank)
                        {
                            int? expected = document.TryGetActiveSourceChannels(out _) ? 0 : (int?)null;
                            Assert.AreEqual(expected, AnimationApiWrapper.immActiveSourceChannels);
                            var status = Newtonsoft.Json.Linq.JObject.FromObject(ApiMethods.CaptureAnimationStatus(manager));
                            Assert.AreEqual(expected, (int?)status["immActiveSourceChannels"]);
                        }
                        Assert.IsFalse(manager.IsPresentedByImm(paint));
                        Assert.IsFalse(manager.IsPresentedByImm(canvas));
                        blank = true;
                    }
                    if (blank && frame < 7 && sound.IsVisible) looped = true;
                }
                Assert.IsTrue(looped, $"held={held}, blank={blank}, playhead={manager.FrameOn}, time={document.GetPlayTime()}, error={player.Error}");
                Assert.IsTrue(manager.IsPresentedByImm(canvas));
                Assert.IsTrue(manager.IsPresentedByImm(paint));
                Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                var editedLayers = document.GetLayersManaged();
                var speaker = editedLayers.Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Sound);
                Assert.IsTrue(document.GetLayerDiagnostics(speaker.Id).Value.TransformOverrideEnabled);
                Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetSoundMix(
                    document.DocumentId, speaker.Id, out var mix));
                Assert.IsFalse(mix.Loop);
                Assert.AreEqual(0.25f, mix.Gain);
                Assert.That(editedLayers.Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Picture).Opacity,
                    Is.EqualTo(0.35f).Within(0.001f));
                Assert.AreEqual(0, manager.CapturePlaybackDiagnosticsForTests().CanvasVisibilityRequests,
                    "A transient canvas activation can restart the Unity voice even if it ends the tick hidden.");
                // Restore the playing source before testing the Unity handoff and slider Undo.
                controller.Loop = true;
                controller.Volume = 0.375f;
                manager.StopAnimation();
                Assert.AreEqual(0f, document.GetVolume());
                Assert.IsTrue(source.isPlaying);
                manager.ConfigurePlaybackDiagnosticsForTests(enabled: false, differential: true);
                manager.SelectTimelineFrame(0, 0);
                manager.TimelineSlideDown(true);
                IEnumerator WaitForSound(bool expected)
                {
                    float until = Time.realtimeSinceStartup + 15f;
                    do
                    {
                        camera.Render();
                        yield return null;
                    } while ((!manager.IsPresentedByImm(paint) || manager.IsPresentedByImm(canvas) != expected) &&
                        Time.realtimeSinceStartup < until);
                    Assert.IsTrue(manager.IsPresentedByImm(paint));
                    Assert.AreEqual(expected, manager.IsPresentedByImm(canvas));
                    Assert.AreEqual(!expected, canvas.gameObject.activeSelf);
                }

                yield return WaitForSound(true);

                // Duplicate paint over four blanks and add eight silent frames. The
                // existing speaker must stay off past the former loop boundary at 16.
                manager.TimelineSlideDown(false);
                var extension = manager.DuplicateKeyFrame(0, 0);
                Assert.IsTrue(extension.Succeeded);
                Assert.AreEqual(24, manager.GetTimelineLength());
                manager.SelectTimelineFrame(0, 0);
                manager.TimelineSlideDown(true);
                yield return WaitForSound(true);
                Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                manager.TimelineSlideDown(false);
                manager.StartAnimation();
                float extendedFrame = 0;
                deadline = Time.realtimeSinceStartup + 8;
                while (extendedFrame < 18 && Time.realtimeSinceStartup < deadline)
                {
                    camera.Render();
                    yield return null;
                    if (!player.TryGetPlaybackFrame(out extendedFrame)) extendedFrame = 0;
                }
                Assert.That(extendedFrame, Is.InRange(18f, 24f));
                Assert.IsTrue(manager.IsPresentedByImm(extension.CreatedCanvas));
                Assert.IsFalse(document.GetLayersManaged().Single(l => l.Id == speaker.Id).IsVisible);
                Assert.IsFalse(source.isPlaying);
                manager.StopAnimation();
                manager.RestoreKeyFrameOperation(extension, (0, 0));
                manager.DiscardKeyFrameOperationUndoState(extension, false);
                manager.TimelineSlideDown(true);
                yield return WaitForSound(true);
                Assert.AreEqual(16, manager.GetTimelineLength());
                Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));

                controller.SpatialBlend = 0.5f;
                yield return WaitForSound(false);
                controller.SpatialBlend = 1f;
                yield return WaitForSound(true);
                controller.Playing = false;
                yield return WaitForSound(false);
                Assert.IsFalse(source.isPlaying);
                controller.Playing = true;
                yield return WaitForSound(true);

                controller.MinDistance = 15;
                yield return WaitForSound(false);
                Assert.IsFalse(ImmAnimationMedia.TryAdd(1, canvas, widget, null, media, out var reason));
                StringAssert.Contains("distance range", reason);
                controller.MaxDistance = 30;
                void SetVolume(float value) => WidgetPropertyCommand.Set(widget, "SoundVolume", value,
                    w => w.SoundClipController.Volume, (w, v) => w.SoundClipController.Volume = v);
                SetVolume(0.5f);
                SetVolume(0.25f);
                yield return WaitForSound(true);
                SketchMemoryScript.m_Instance.StepBack();
                Assert.AreEqual(0.375f, controller.Volume, "Undo should restore the value before the slider gesture.");
                SetVolume(controller.Volume);
                Assert.IsTrue(SketchMemoryScript.m_Instance.CanRedo(), "An unchanged slider value must preserve Redo.");
                SketchMemoryScript.m_Instance.StepForward();
                Assert.AreEqual(0.25f, controller.Volume);
                Assert.AreEqual(revision, drawing.ContentRevision);
                yield return WaitForSound(true);
                // Keep the short fixture suspended while testing slider mute and looping.
                controller.Volume = 0f;
                Assert.IsTrue(source.mute);
                Assert.IsTrue(media.Single().TryRefresh(canvas, out var silent));
                Assert.AreEqual(0f, silent.Properties.Sound.Gain);
                controller.Volume = 0.25f;
                Assert.IsFalse(source.mute);
                controller.Loop = false;
                var edited = new List<ImmAnimationMedia>();
                Assert.IsTrue(ImmAnimationMedia.TryAdd(1, canvas, widget, media, edited, out _));
                var settings = edited.Single().Properties.Sound;
                Assert.AreEqual(0.25f, settings.Gain);
                Assert.AreEqual(0, settings.Loop);
                Assert.AreEqual(15, settings.DistanceMin);
                Assert.AreEqual(30, settings.DistanceMax);
            }
            finally
            {
                manager.ConfigurePlaybackDiagnosticsForTests(enabled: false, differential: true);
                manager.TimelineSlideDown(false);
                manager.StopAnimation();
                source.Stop();
                source.clip = null;
                UnityEngine.Object.Destroy(clip);
                File.Delete(path);
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [UnityTest]
        public IEnumerator ImmPictureFollowsHeldDrawing()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM preview needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3 }, new[] { 2, 1 } },
                new List<bool> { true, true });
            var paint = manager.GetOrCreateContentCanvas(0, 0);
            var canvas = manager.GetOrCreateContentCanvas(1, 0);
            AddPaintStroke(paint, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var path = Path.Combine(Application.temporaryCachePath, $"ImmPicture-{Guid.NewGuid():N}.png");
            var camera = App.VrSdk.GetVrCamera();
            var previous = camera.targetTexture;
            var target = RenderTexture.GetTemporary(256, 256, 24);
            try
            {
                var image = AddImmPicture(manager, canvas, path);
                yield return null;
                Assert.IsTrue(image.IsImageValid());
                var pictures = new List<ImmAnimationMedia>();
                Assert.IsTrue(ImmAnimationMedia.TryAdd(1, canvas, image, null, pictures, out _));
                var pixels = pictures.Single().Properties.PictureImage.CopyData();
                CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255 }, pixels.Take(4));
                CollectionAssert.AreEqual(new byte[] { 255, 255, 0, 255 }, pixels.Skip(pixels.Length - 4));
                var pathCommand = new CreateCameraPathFromFramesCommand(new List<FlyPathRecorder.RecordedFrame>
                {
                    new(Vector3.zero, Quaternion.identity, 0f, 1f),
                    new(new Vector3(3f, 1f, -2f), Quaternion.Euler(0, 45f, 0), 1f, 1f),
                });
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(pathCommand);
                manager.AddAnimationPath(pathCommand.Widget, 1, 0);
                var paintPose = paint.LocalPose;
                var startPose = canvas.LocalPose;
                var options = new SerializedObject(manager);
                options.FindProperty("m_ImmPaintTrackIndex").intValue = -1;
                options.FindProperty("m_UseImmPaintTrack").boolValue = true;
                options.ApplyModifiedPropertiesWithoutUndo();
                camera.targetTexture = target;
                manager.SelectTimelineFrame(0, 0);
                IEnumerator WaitForPresentation(bool expectPicture)
                {
                    float deadline = Time.realtimeSinceStartup + 15f;
                    do
                    {
                        camera.Render();
                        yield return null;
                    } while ((!manager.IsPresentedByImm(paint) || manager.IsPresentedByImm(canvas) != expectPicture) &&
                        Time.realtimeSinceStartup < deadline);
                    Assert.IsTrue(manager.IsPresentedByImm(paint));
                    Assert.AreEqual(expectPicture, manager.IsPresentedByImm(canvas));
                }

                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                Assert.IsFalse(canvas.gameObject.activeSelf);

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var player = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", flags).GetValue(manager);
                var document = (ImmPlayer.ImmDocument)player.GetType().GetField("_document", flags).GetValue(player);
                foreach (int frame in new[] { 0, 1, 2, 0 })
                {
                    manager.SelectTimelineFrame(0, frame);
                    Assert.AreEqual(frame, manager.FrameOn);
                    yield return WaitForPresentation(frame != 2);
                    var picture = document.GetLayersManaged().Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Picture);
                    Assert.AreEqual(frame != 2, picture.IsVisible, $"Picture at frame {frame}");
                    Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                    var poses = (ImmPlayer.Authoring.ImmAuthoringTransform[])typeof(AnimationUI_Manager)
                        .GetField("m_ImmLayerPoses", flags).GetValue(manager);
                    Assert.AreEqual(2, poses.Length);
                    Assert.AreEqual(paintPose, paint.LocalPose);
                    Assert.AreEqual(paintPose.translation.x, poses[0].Position.x);
                    if (frame == 2)
                    {
                        Assert.AreEqual(ImmPlayer.Authoring.ImmAuthoringTransform.Identity, poses[1]);
                        continue;
                    }
                    var local = canvas.LocalPose;
                    var pos = local.translation;
                    Assert.AreEqual(new Vector3(pos.x, pos.y, -pos.z), poses[1].Position);
                    if (frame == 1)
                    {
                        Assert.Greater(Vector3.Distance(startPose.translation, pos), 0.01f);
                        manager.UpdateLayerTransforms();
                        Assert.AreEqual(startPose, manager.GetCanvasBasePose(canvas));
                        Assert.IsTrue(TrTransform.Approximately(local, canvas.LocalPose));
                        Assert.IsTrue(document.GetLayerDiagnostics(picture.ParentId).Value.TransformOverrideEnabled);
                    }
                    else Assert.Less(Vector3.Distance(startPose.translation, pos), 0.001f);
                }

                var layers = typeof(AnimationUI_Manager).GetField("m_ImmLayers", flags);
                var original = (ImmPlayer.Authoring.ImmLivePaintTrack.Layer[])layers.GetValue(manager);
                var paintLayer = original[0];
                var pictureLayer = original[1];
                manager.TimelineSlideDown(false);
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                Assert.AreSame(original, layers.GetValue(manager), "Unchanged media should keep playing.");

                // The media layer gets a new immutable snapshot while the native document,
                // paint layer and canvas presentation stay in place.
                IEnumerator WaitForEdit()
                {
                    float until = Time.realtimeSinceStartup + 3f;
                    do
                    {
                        camera.Render();
                        yield return null;
                        Assert.AreSame(original, layers.GetValue(manager));
                        Assert.AreSame(paintLayer, original[0]);
                        Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                        Assert.IsTrue(manager.IsPresentedByImm(canvas));
                    } while (pictureLayer == original[1] && Time.realtimeSinceStartup < until);
                    Assert.AreNotSame(pictureLayer, original[1]);
                    pictureLayer = original[1];
                }

                var pose = image.LocalTransform;
                var moved = pose;
                moved.translation += Vector3.right;
                moved.rotation = Quaternion.Euler(0, 30, 0);
                moved.scale *= 1.25f;
                var memory = SketchMemoryScript.m_Instance;
                memory.PerformAndRecordCommand(new MoveWidgetCommand(image, moved, image.CustomDimension, final: true));
                yield return WaitForEdit();
                var id = document.GetLayersManaged().Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Picture).Id;
                Assert.IsTrue(document.GetLayerDiagnostics(id).Value.TransformOverrideEnabled);
                memory.StepBack();
                yield return WaitForEdit();
                Assert.AreEqual(pose.translation, image.LocalTransform.translation);
                memory.StepForward();
                yield return WaitForEdit();
                Assert.AreEqual(moved.translation, image.LocalTransform.translation);

                image.Opacity = 0.8f;
                yield return null;
                image.Opacity = 0.6f;
                yield return null;
                pictureLayer = original[1];
                image.Opacity = 0.4f;
                yield return WaitForEdit();
                manager.TimelineSlideDown(false);
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                var current = (ImmPlayer.ImmDocument)player.GetType().GetField("_document", flags).GetValue(player);
                Assert.AreSame(document, current);
                var updated = current.GetLayersManaged().Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Picture);
                Assert.That(updated.Opacity, Is.EqualTo(0.4f).Within(0.001f));

                // The canvas is editable while stopped. Restart with just the final
                // values, including the alpha that changed while the player was hidden.
                manager.TimelineSlideDown(false);
                image.Opacity = 0.3f;
                yield return null;
                image.LocalTransform = pose;
                image.Opacity = 0.7f;
                Assert.IsTrue(canvas.gameObject.activeSelf);
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                yield return WaitForEdit();
                Assert.That(document.GetLayersManaged().Single(l => l.Id == id).Opacity,
                    Is.EqualTo(0.7f).Within(0.001f));

                // Extend over the last blank. Undo must allocate a new blank drawing and
                // restore the picture boundary without replacing either track or document.
                var extension = manager.ExtendKeyFrame(1, 0);
                Assert.IsTrue(extension.Succeeded);
                manager.SelectTimelineFrame(0, 2);
                yield return WaitForPresentation(true);
                Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                Assert.IsTrue(document.GetLayerDiagnostics(id).Value.VisibilityOverrideEnabled);
                Assert.IsTrue(document.GetLayersManaged().Single(l => l.Id == id).IsVisible);
                manager.UndoFrameLengthOperation(extension, (0, 2));
                yield return WaitForPresentation(false);
                Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                Assert.IsFalse(document.GetLayersManaged().Single(l => l.Id == id).IsVisible);
                manager.SelectTimelineFrame(0, 0);
                yield return WaitForPresentation(true);
                Assert.IsTrue(document.GetLayersManaged().Single(l => l.Id == id).IsVisible);

                // Inserting time at the end of the paint hold also lengthens the blank
                // on the picture track. Both native frame tables must be ready together.
                void AssertFrameCounts(int count)
                {
                    Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                    var counts = document.GetLayersManaged()
                        .Where(layer => layer.Type == ImmPlayer.ImmDocument.LayerType.Paint)
                        .Select(layer => layer.PaintNumFrames);
                    CollectionAssert.AreEqual(new[] { count, count }, counts);
                }

                var insert = manager.ExtendKeyFrame(0, 0);
                Assert.IsTrue(insert.Succeeded);
                manager.SelectTimelineFrame(0, 3);
                yield return WaitForPresentation(false);
                AssertFrameCounts(4);
                Assert.IsFalse(document.GetLayersManaged().Single(l => l.Id == id).IsVisible);
                manager.UndoFrameLengthOperation(insert, (0, 0));
                yield return WaitForPresentation(true);
                AssertFrameCounts(3);
                Assert.IsTrue(document.GetLayersManaged().Single(l => l.Id == id).IsVisible);

                // The picture owns its drawing even when all its paint is erased.
                // Query the live native layer so a hidden rebuild cannot pass.
                void AssertPicturePaint(int expected)
                {
                    Assert.AreSame(document, player.GetType().GetField("_document", flags).GetValue(player));
                    var native = document.GetLayersManaged();
                    Assert.IsTrue(native.Single(l => l.Id == id).IsVisible);
                    int layer = native.Single(l => l.Type == ImmPlayer.ImmDocument.LayerType.Paint &&
                        l.PaintNumDrawings == 2).Id;
                    int doc = document.DocumentId;
                    Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetFrameDrawing(doc, layer, 0, out var handle));
                    Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetRevisions(doc, out var revisions));
                    Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetDrawingInfo(
                        doc, layer, handle, revisions.Presented, out var info));
                    Assert.AreEqual(expected, info.StrokeCount);
                }

                manager.TimelineSlideDown(false);
                var mark = AddPaintStroke(canvas, new Guid(Quill.BRUSH_QUILL_CYLINDER));
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                AssertPicturePaint(1);
                manager.TimelineSlideDown(false);
                Assert.IsTrue(memory.PerformAndRecordCommand(new DeleteStrokeCommand(mark)));
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                AssertPicturePaint(0);
                manager.TimelineSlideDown(false);
                memory.StepBack();
                manager.TimelineSlideDown(true);
                yield return WaitForPresentation(true);
                AssertPicturePaint(1);

                // A converted reference stays on the same drawing for Undo. Its own
                // active state matters even while IMM suppresses the parent canvas.
                manager.TimelineSlideDown(false);
                var reference = new GameObject("Source retained for Undo");
                reference.transform.SetParent(canvas.transform, false);
                var unsupported = reference.AddComponent<GrabWidget>();
                reference.SetActive(false);
                manager.NotifyWidgetAdded(unsupported);
                foreach (bool restored in new[] { false, true, false })
                {
                    manager.TimelineSlideDown(false);
                    reference.SetActive(restored);
                    manager.TimelineSlideDown(true);
                    yield return WaitForPresentation(!restored);
                    Assert.AreEqual(restored, canvas.gameObject.activeSelf);
                }

                // Editing sidedness changes compatibility without adding or removing the widget.
                foreach (bool twoSided in new[] { false, true })
                {
                    image.TwoSided = twoSided;
                    if (!twoSided)
                    {
                        Assert.IsFalse(ImmAnimationMedia.TryAdd(1, canvas, image, null, pictures, out var reason));
                        StringAssert.Contains("single-sided", reason);
                    }
                    yield return WaitForPresentation(twoSided);
                    Assert.AreEqual(!twoSided, canvas.gameObject.activeSelf);
                }
            }
            finally
            {
                manager.TimelineSlideDown(false);
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
                File.Delete(path);
            }
        }

        [UnityTest]
        public IEnumerator ImmPaintTrackSplitAndUndoWhilePaused()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("The live IMM paint track needs a graphics device.");

            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 4 }, new[] { 4 } },
                new List<bool> { true, true });
            var original = manager.GetOrCreateContentCanvas(1, 0);
            var stroke = AddPaintStroke(original, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var memory = SketchMemoryScript.m_Instance;

            var options = new SerializedObject(manager);
            options.FindProperty("m_ImmPaintTrackIndex").intValue = 1;
            options.FindProperty("m_UseImmPaintTrack").boolValue = true;
            options.ApplyModifiedPropertiesWithoutUndo();

            IEnumerator ScrubToDrawing(int frame, CanvasScript expected)
            {
                manager.SelectTimelineFrame(1, frame);
                manager.TimelineSlideDown(true);
                Assert.AreSame(expected, manager.GetTimelineCanvas(1, frame));
                var deadline = Time.realtimeSinceStartup + 30f;
                // Batch Play mode has no Game view. Render through the registered game camera
                // so URP can submit the native preparation and presentation passes.
                var camera = App.VrSdk.GetVrCamera();
                var previousTarget = camera.targetTexture;
                var target = RenderTexture.GetTemporary(256, 256, 24);
                try
                {
                    camera.targetTexture = target;
                    while (expected.gameObject.activeSelf && Time.realtimeSinceStartup < deadline)
                    {
                        camera.Render();
                        yield return null;
                    }
                }
                finally
                {
                    camera.targetTexture = previousTarget;
                    RenderTexture.ReleaseTemporary(target);
                }
                Assert.IsFalse(expected.gameObject.activeSelf, $"IMM did not take over frame {frame}.");
                manager.TimelineSlideDown(false);
                Assert.IsTrue(expected.gameObject.activeSelf, $"Frame {frame} was not restored for editing.");
            }

            yield return ScrubToDrawing(2, original);

            // Read the player document driving this manager so a full reload cannot pass as a live edit.
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var driver = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", flags).GetValue(manager);
            var document = (ImmPlayer.ImmDocument)driver.GetType().GetField("_document", flags).GetValue(driver);
            int layer = document.GetLayersManaged().Single(info => info.Type == ImmPlayer.ImmDocument.LayerType.Paint).Id;
            ulong ReadFrame(int frame)
            {
                Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var handle));
                return handle;
            }
            ulong PresentedRevision()
            {
                Assert.AreEqual(0, ImmPlayer.Authoring.ImmLiveDrawingEdits.GetRevisions(document.DocumentId, out var revisions));
                return revisions.Presented;
            }
            ulong a = ReadFrame(0);
            CollectionAssert.AreEqual(new[] { a, a, a, a }, Enumerable.Range(0, 4).Select(ReadFrame));

            var split = new SplitFrameCommand();
            Assert.IsTrue(split.IsAvailable, "The playhead should be inside a held paint drawing.");
            memory.PerformAndRecordCommand(split);
            var duplicate = manager.GetTimelineCanvas(1, 2);
            Assert.AreNotSame(original, duplicate);
            yield return ScrubToDrawing(0, original);
            yield return ScrubToDrawing(2, duplicate);
            ulong b = ReadFrame(2);
            Assert.AreNotEqual(a, b);
            CollectionAssert.AreEqual(new[] { a, a, b, b }, Enumerable.Range(0, 4).Select(ReadFrame));

            var copiedStroke = memory.GetMemoryList.Single(s => s.Canvas == duplicate);
            ulong beforeRepaint = PresentedRevision();
            var repaint = new BaseCommand();
            new RepaintStrokeCommand(copiedStroke, Color.blue, copiedStroke.m_BrushGuid, copiedStroke.m_BrushSize, repaint);
            memory.PerformAndRecordCommand(repaint);
            yield return null;
            yield return ScrubToDrawing(2, duplicate);
            Assert.Greater(PresentedRevision(), beforeRepaint);
            Assert.AreEqual(Color.red, stroke.m_Color);
            Assert.AreEqual(b, ReadFrame(2));

            // Undo while another drawing is selected. Only the repainted owner should advance.
            yield return ScrubToDrawing(0, original);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(original, out var selected));
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(duplicate, out var edited));
            long selectedRevision = selected.ContentRevision, editedRevision = edited.ContentRevision;
            memory.StepBack();
            Assert.AreEqual(selectedRevision, selected.ContentRevision);
            Assert.Greater(edited.ContentRevision, editedRevision);
            Assert.AreEqual(Color.red, copiedStroke.m_Color);
            yield return null;
            yield return ScrubToDrawing(2, duplicate);
            memory.StepBack();
            Assert.AreEqual(2, manager.FrameOn, "Undo should return to the split point inside the original hold.");
            yield return ScrubToDrawing(2, original);
            CollectionAssert.AreEqual(new[] { a, a, a, a }, Enumerable.Range(0, 4).Select(ReadFrame));
            manager.SelectTimelineFrame(1, 0);
            memory.StepForward();
            Assert.AreSame(duplicate, manager.GetTimelineCanvas(1, 2));
            memory.StepForward();
            Assert.AreEqual(Color.blue, copiedStroke.m_Color);
            Assert.AreSame(duplicate, copiedStroke.Canvas);
            yield return ScrubToDrawing(0, original);

            // Clearing the second drawing needs a new blank and retirement of
            // the old handle. The untouched hold must survive both swaps.
            int DrawingCount() => document.GetLayersManaged().Single(info => info.Id == layer).PaintNumDrawings;
            ulong beforeErase = ReadFrame(2);
            Assert.IsTrue(memory.PerformAndRecordCommand(new DeleteStrokeCommand(copiedStroke)));
            yield return ScrubToDrawing(0, original);
            ulong blank = ReadFrame(2);
            Assert.AreNotEqual(beforeErase, blank);
            Assert.AreNotEqual(a, blank);
            Assert.AreEqual(blank, ReadFrame(3));
            Assert.AreEqual(a, ReadFrame(0));
            Assert.AreEqual(2, DrawingCount());
            memory.StepBack();
            yield return ScrubToDrawing(2, duplicate);
            Assert.AreNotEqual(blank, ReadFrame(2));
            Assert.AreEqual(a, ReadFrame(1));
            Assert.AreEqual(2, DrawingCount());
            Assert.IsTrue(copiedStroke.IsGeometryEnabled);
        }

        private static Stroke AuthorBatchedStroke(Stroke sample, CanvasScript canvas,
            SketchMemoryScript.StrokeFlags flags = 0)
        {
            var subset = TestBrush.CreateSubsetFromStroke(canvas, sample);
            SketchMemoryScript.m_Instance.MemorizeBatchedBrushStroke(subset, sample.m_Color,
                sample.m_BrushGuid, sample.m_BrushSize, sample.m_BrushScale, sample.m_ControlPoints.ToList(),
                flags, null, 0, sample.m_Seed, true);
            return subset.m_Stroke;
        }

        [UnityTest]
        public IEnumerator DrawingAttachmentHistoryCost([ValueSource(nameof(AttachmentWorkloads))] string workload)
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            int tracks = workload == "padding" ? 16 : 1;
            int exposures = workload == "short" ? 32 : 1;
            int duration = workload == "hold" ? 240 : 1;
            var layout = Enumerable.Range(0, tracks).Select(_ =>
                (IReadOnlyList<int>)Enumerable.Repeat(duration, exposures).ToArray()).ToList();
            manager.ConfigureLegacyAnimationTracks(layout, Enumerable.Repeat(true, tracks).ToList());
            var sample = LoadFirstPerformanceStroke("Simple.tilt");
            for (int i = 0; i < exposures; ++i)
            {
                var canvas = manager.GetOrCreateContentCanvas(0, i * duration);
                var stroke = AddPerformanceStroke(manager, canvas, "Simple.tilt");
                memory.MemoryListAdd(stroke);
            }
            manager.SelectTimelineFrame(0, exposures * duration - 1);
            yield return null;

            void Measure(string action, Action run)
            {
                var timer = new Stopwatch();
                using var allocations = new Unity.Profiling.ProfilerRecorder(Unity.Profiling.ProfilerCategory.Memory,
                    "GC.Alloc", 1, Unity.Profiling.ProfilerRecorderOptions.SumAllSamplesInFrame |
                    Unity.Profiling.ProfilerRecorderOptions.CollectOnlyOnCurrentThread |
                    Unity.Profiling.ProfilerRecorderOptions.WrapAroundWhenCapacityReached);
                Assert.IsTrue(allocations.Valid);
                long monoBefore = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
                allocations.Start();
                timer.Start();
                run();
                timer.Stop();
                allocations.Stop();
                long monoDelta = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() - monoBefore;
                long count = allocations.Count == 0 ? 0 : allocations.GetSample(0).Count;
                Debug.Log($"[OB_ATTACHMENT_COST] {workload} {action} ms={timer.Elapsed.TotalMilliseconds:F3} allocations={count} monoDeltaBytes={monoDelta}");
            }
            void Report(string state)
            {
                var canvases = manager.ResidentDrawingCanvases.Where(c => c != null).Distinct().ToList();
                var meshes = canvases.SelectMany(c => c.GetComponentsInChildren<MeshFilter>(true))
                    .Select(f => f.sharedMesh).Where(m => m != null).Distinct().ToList();
                int drawings = canvases.Count(c => manager.TryGetFrameDrawingForTests(c, out _));
                long meshBytes = meshes.Sum(m => UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(m));
                long allocated = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong();
                Debug.Log($"[OB_ATTACHMENT_COST] {workload} {state} drawings={drawings} canvases={canvases.Count} meshes={meshes.Count} meshBytes={meshBytes} unityBytes={allocated}");
            }
            Measure("add", () => Assert.IsTrue(memory.PerformAndRecordCommand(new AddFrameCommand())));
            Measure("first", () => AuthorBatchedStroke(sample, App.Scene.ActiveCanvas));
            Measure("later", () => AuthorBatchedStroke(sample, App.Scene.ActiveCanvas));
            Report("applied");
            Measure("undoLater", () => memory.StepBack());
            Measure("undoFirst", () => memory.StepBack());
            Measure("undoAdd", () => memory.StepBack());
            Report("undone");
            Measure("redoAdd", () => memory.StepForward());
            Measure("redoFirst", () => memory.StepForward());
            Measure("redoLater", () => memory.StepForward());
            memory.StepBack();
            memory.StepBack();
            memory.StepBack();
            memory.ClearRedo();
            yield return null;
            Report("discarded");
        }

        private static readonly string[] AttachmentWorkloads = { "hold", "short", "padding" };
        private static readonly bool[] EmptySharingModes = { true, false };

        [UnityTest]
        public IEnumerator StopOnShortTrackEditsBlankTailInsteadOfPreviousDrawing()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 4 }, new[] { 2 } },
                new[] { true, true, false }, alignTracks: true);
            var first = manager.GetOrCreateContentCanvas(0, 0);
            manager.SelectTimelineFrame(0, 0);
            var blank = manager.GetTimelineCanvas(0, 3);
            Assert.AreNotSame(first, blank);
            Assert.AreSame(blank, manager.GetTimelineCanvas(0, 1));
            Assert.IsFalse(blank.gameObject.activeSelf);

            manager.StartAnimation();
            manager.ApplyPlaybackFrameForTests(3);
            manager.StopAnimation();

            Assert.AreSame(blank, App.Scene.ActiveCanvas);
            Assert.AreSame(blank, App.Scene.CurrentMainCanvas);
            Assert.IsTrue(blank.gameObject.activeSelf);
            Assert.IsFalse(manager.GetTimelineCanvas(2, 3).gameObject.activeSelf);
            AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), blank);
            Assert.AreSame(first, manager.GetTimelineCanvas(0, 0));
            Assert.AreSame(blank, manager.GetTimelineCanvas(0, 3));
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreSame(first, manager.GetTimelineCanvas(0, 0));
            Assert.AreNotSame(first, App.Scene.ActiveCanvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator AddFrameReusesFollowingExposureAndRestoresOriginalPlayhead()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 3, 1 } }, new[] { true });
            manager.SelectTimelineFrame(0, 1);
            AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), App.Scene.ActiveCanvas);
            var empty = manager.GetTimelineCanvas(0, 3);
            var add = new AddFrameCommand();
            Assert.IsTrue(memory.PerformAndRecordCommand(add));
            Assert.IsFalse(add.NeedsSave);
            Assert.AreEqual(3, manager.FrameOn);
            memory.StepBack();
            Assert.AreEqual(1, manager.FrameOn);
            memory.StepForward();
            Assert.AreEqual(3, manager.FrameOn);
            Assert.AreSame(empty, App.Scene.ActiveCanvas);
            Assert.AreEqual(4, manager.GetTimelineLength());
            yield return null;
        }

        [UnityTest]
        public IEnumerator InvalidAttachmentReplayPreservesTheStrokeAndHistory()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            memory.PerformAndRecordCommand(new AddFrameCommand());
            int frame = manager.FrameOn;
            var canvas = App.Scene.ActiveCanvas;
            var stroke = AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), canvas);
            // Simulate an out-of-band structural change behind the command stack.
            manager.ExtendKeyFrame(0);
            StringAssert.Contains("[OB_DRAWING_ATTACHMENT]",
                Assert.Catch<InvalidOperationException>(() => memory.StepBack()).Message);
            Assert.IsTrue(memory.CanUndo());
            Assert.IsTrue(stroke.IsGeometryEnabled);
            Assert.AreSame(canvas, manager.GetTimelineCanvas(0, frame));
            Assert.AreSame(canvas, manager.GetTimelineCanvas(0, frame + 1));
            yield return null;
        }

        [UnityTest]
        public IEnumerator ImportQuillPictureSpansTheCycleAndReusesItsWidgetOnRedo()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3 } }, new[] { true });
            var path = Path.Combine(Application.temporaryCachePath, $"QuillPicture-{Guid.NewGuid():N}.png");
            try
            {
                WriteTestPicture(path);
                var root = new SQ.LayerGroup("Root");
                var pose = SQ.Transform.Identity;
                pose.Translation = new SQ.Vector3(1, 2, 3);
                root.Animation.Keys.Transform.Add(new SQ.Keyframe<SQ.Transform>(0, pose, SQ.Interpolation.None));
                root.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(0, .5f, SQ.Interpolation.None));
                var picture = new SQ.LayerPicture("Backdrop")
                {
                    PictureType = SQ.PictureType.TwoD,
                    ImportFilePath = path,
                    Opacity = .5f
                };
                root.Children.Add(picture);
                var hidden = new SQ.LayerPicture("Hidden") { ImportFilePath = path, PictureType = SQ.PictureType.TwoD };
                hidden.Animation.Keys.Visibility.Clear();
                hidden.Animation.Keys.Visibility.Add(new SQ.Keyframe<bool>(0, false, SQ.Interpolation.None));
                root.Children.Add(hidden);
                root.Animation.Timeline = true;
                root.Animation.Duration = 6300; // Four frames at the sketch rate.
                var overlay = new SQ.LayerPicture("Overlay") { ImportFilePath = path, PictureType = SQ.PictureType.TwoD };
                overlay.Visible = false; // The IMM snapshot precedes the first visible key.
                overlay.Animation.Keys.Visibility.Clear();
                overlay.Animation.Keys.Visibility.Add(new SQ.Keyframe<bool>(1575, true, SQ.Interpolation.None));
                overlay.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(0, 1f, SQ.Interpolation.None));
                overlay.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(4725, .5f, SQ.Interpolation.None));
                var folder = new SQ.LayerGroup("Folder");
                folder.Animation.Timeline = false;
                folder.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(0, 1f, SQ.Interpolation.None));
                folder.Animation.Keys.Opacity.Add(new SQ.Keyframe<float>(4725, .5f, SQ.Interpolation.None));
                folder.Children.Add(overlay);
                root.Children.Add(folder);
                // Keep the fixture in temporary storage, outside the user's image library.
                var cache = new Dictionary<string, ReferenceImage> { [Path.GetFullPath(path)] = new ReferenceImage(path) };
                Quill.ImportPaintAnimation(root, App.Scene.transform.localToWorldMatrix, 0, null,
                    Application.temporaryCachePath, cache, null, null, fromImm: true);
                var canvas = manager.GetTimelineCanvas(1, 0);
                var image = canvas.GetComponentsInChildren<ImageWidget>(true).Single();
                Assert.AreSame(canvas, manager.GetTimelineCanvas(1, 2));
                Assert.AreEqual(3, manager.Timeline.Count, "A hidden picture must not add a track");
                Assert.AreSame(canvas, manager.GetTimelineCanvas(1, 3));
                Assert.IsFalse(manager.GetFrameFilled(2, 0));
                var overlayCanvas = manager.GetTimelineCanvas(2, 1);
                Assert.AreSame(overlayCanvas, manager.GetTimelineCanvas(2, 2));
                var bright = overlayCanvas.GetComponentInChildren<ImageWidget>(true);
                var dim = manager.GetTimelineCanvas(2, 3).GetComponentInChildren<ImageWidget>(true);
                Assert.AreNotSame(bright, dim);
                Assert.AreSame(bright.ReferenceImage, dim.ReferenceImage);
                Assert.AreEqual(.5f, bright.Opacity);
                Assert.AreEqual(.125f, dim.Opacity);
                Assert.AreEqual(.25f, image.Opacity);
                var expected = App.Scene.transform.TransformPoint(new Vector3(1, 2, -3));
                Assert.Less(Vector3.Distance(expected, image.transform.position), .001f);
                Assert.IsTrue(image.TwoSided);
                Assert.IsTrue(manager.GetFrameFilled(1, 2));
                manager.GetDrawingContentCountsForStats(canvas, out int strokes, out int widgets);
                Assert.AreEqual(0, strokes);
                Assert.AreEqual(1, widgets);
                var importedLayer = new LayerApiWrapper(canvas);
                var importedImage = importedLayer.images[0];
                Assert.GreaterOrEqual(importedImage.index, 0);
                SketchMemoryScript.m_Instance.StepBack();
                Assert.IsFalse(image.gameObject.activeInHierarchy);
                Assert.AreEqual(-1, importedImage.index);
                Assert.AreEqual(0, importedLayer.images.count);
                Assert.IsFalse(SketchApiWrapper.images._Images.Contains(image));
                SketchMemoryScript.m_Instance.StepForward();
                Assert.AreEqual(1, importedLayer.images.count);
                Assert.IsTrue(SketchApiWrapper.images._Images.Contains(image));
                Assert.AreSame(image, manager.GetTimelineCanvas(1, 2).GetComponentsInChildren<ImageWidget>(true).Single());

                manager.SelectTimelineFrame(1, 1);
                ApiMethods.SplitAnimationFrame();
                var copy = manager.GetTimelineCanvas(1, 1).GetComponentsInChildren<ImageWidget>(true).Single();
                Assert.AreNotSame(image, copy);
                Assert.IsTrue(copy.TwoSided, "A split picture must remain eligible for IMM playback.");
                copy.TwoSided = false;
                Assert.IsTrue(image.TwoSided);
                SketchMemoryScript.m_Instance.StepBack();
                Assert.AreSame(canvas, manager.GetTimelineCanvas(1, 1));

                manager.SelectTimelineFrame(0, 2);
                App.Scene.HideLayer(canvas);
                Assert.IsTrue(manager.TryGetFrameDrawingForTests(canvas, out var drawing));
                long revision = drawing.ContentRevision;
                var layer = SketchApiWrapper.layers[1];
                Assert.AreEqual(1, layer.images.count);
                var hiddenImage = layer.images[0];
                Assert.GreaterOrEqual(hiddenImage.index, 0, "A hidden drawing still belongs to the sketch");
                var imageGroup = new GroupApiWrapper(App.GroupManager.NewUnusedGroup(), canvas);
                long unsaved = SketchMemoryScript.m_Instance.UnrecordedChangesRevision;
                imageGroup.Add(hiddenImage);
                Assert.AreEqual(1, imageGroup.images.count);
                hiddenImage.group = imageGroup;
                hiddenImage.layer = layer;
                Assert.AreEqual(unsaved + 1, SketchMemoryScript.m_Instance.UnrecordedChangesRevision);
                hiddenImage.Delete();
                Assert.AreEqual(0, layer.images.count, "Deletion must finish without showing the drawing");
                Assert.Greater(drawing.ContentRevision, revision);
                revision = drawing.ContentRevision;
                hiddenImage.Delete();
                SketchMemoryScript.m_Instance.StepBack();
                Assert.AreEqual(1, layer.images.count, "Repeated deletion should only take one Undo");
                Assert.Greater(drawing.ContentRevision, revision);
                Assert.IsFalse(canvas.gameObject.activeSelf);
                revision = drawing.ContentRevision;
                ApiMethods.ClearLayer(1);
                Assert.AreEqual(0, layer.images.count);
                Assert.IsFalse(image.gameObject.activeSelf);
                Assert.Greater(drawing.ContentRevision, revision);
                SketchMemoryScript.m_Instance.StepBack();
                Assert.IsTrue(image.gameObject.activeSelf);
                Assert.AreEqual(1, layer.images.count);
                Assert.IsFalse(canvas.gameObject.activeSelf);
                yield return null;
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static SQ.Stroke CreateQuillInk()
        {
            var ink = new SQ.Stroke();
            for (int i = 0; i < 4; ++i)
            {
                ink.Vertices.Add(new SQ.Vertex(new SQ.Vector3(0, 0, -i * 0.1f),
                    new SQ.Vector3(0, 1, 0), new SQ.Vector3(0, 0, -1), new SQ.Color(1, 0, 0), 1f, 0.05f));
            }
            return ink;
        }

        [UnityTest]
        public IEnumerator SmoothQuillMotionUsesOneDrawingAndRestoresItsPathWithTheImport()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.SelectTimelineFrame(0, 0);
            var root = new SQ.LayerGroup("Root", isAnimated: true);
            root.Animation.Duration = 37800;
            var paint = new SQ.LayerPaint("Motion", addDrawing: true);
            paint.Drawings[0].Data.Strokes.Add(CreateQuillInk());
            var middle = SQ.Transform.Identity;
            middle.Translation = new SQ.Vector3(4, 0, 0);
            var keys = paint.Animation.Keys.Transform;
            keys.Add(new SQ.Keyframe<SQ.Transform>(0, SQ.Transform.Identity, SQ.Interpolation.Smoothstep));
            keys.Add(new SQ.Keyframe<SQ.Transform>(18900, middle, SQ.Interpolation.Smoothstep));
            keys.Add(new SQ.Keyframe<SQ.Transform>(37800, SQ.Transform.Identity, SQ.Interpolation.None));
            root.Children.Add(paint);
            var flash = new SQ.LayerPaint("Flash", addDrawing: true) { Framerate = 24 };
            flash.Frames.Add(0);
            flash.Drawings[0].Data.Strokes.Add(CreateQuillInk());
            root.Children.Add(flash);
            Quill.ImportPaintAnimation(root, App.Scene.transform.localToWorldMatrix, 2, null,
                Application.temporaryCachePath, new Dictionary<string, ReferenceImage>(), null, null,
                sampleAtSketchRate: true);
            Assert.IsTrue(manager.GetFrameFilled(2, 0));
            Assert.IsFalse(manager.GetFrameFilled(2, 1), "A resampled flash must not span the sketch");
            int duration = 3 * manager.PlaybackFrameRate;
            var path = manager.GetActiveMotionPath();
            Assert.IsTrue(path.AsSerializable().SmoothRotationKeys);
            Assert.AreEqual(duration, AnimationApiWrapper.holdDuration);
            var canvas = manager.GetTimelineCanvas(1, 0);
            Assert.AreSame(canvas, manager.GetTimelineCanvas(1, duration - 1));
            manager.SelectTimelineFrame(1, duration / 4);
            manager.UpdateLayerTransforms();
            Assert.AreEqual(2f, canvas.LocalPose.translation.x, 0.001f);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(1, manager.Timeline.Count);
            Assert.IsFalse(path.gameObject.activeSelf);
            SketchMemoryScript.m_Instance.StepForward();
            Assert.AreSame(path, manager.GetActiveMotionPath());
            Assert.AreSame(canvas, manager.GetTimelineCanvas(1, 0));
            yield return null;
        }

        [UnityTest]
        public IEnumerator ImportPaintAnimationPreservesHoldsBlanksAndUndoAsOneEdit()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.SelectTimelineFrame(0, 0);
            var original = App.Scene.ActiveCanvas;
            var root = new SQ.LayerGroup("Root");
            var paint = new SQ.LayerPaint("Ink") { Framerate = manager.PlaybackFrameRate };
            paint.Drawings.Add(new SQ.Drawing());
            paint.Drawings.Add(new SQ.Drawing());
            paint.Drawings[1].Data.Strokes.Add(CreateQuillInk());
            // Advance one cycle plus two frames, starting with a two-frame ink hold.
            paint.Frames.AddRange(new[] { 0, 1, 1, 1, 0, 1 });
            paint.Animation.Keys.Offset.Clear();
            paint.Animation.Keys.Offset.Add(new SQ.Keyframe<int>(0, 12600, SQ.Interpolation.None));
            root.Children.Add(paint);

            var world = App.Scene.transform.localToWorldMatrix;
            LogAssert.Expect(LogType.Warning,
                "[OB_QUILL_ANIMATION] No layers imported. Animation exceeds the stroke limit (1).");
            void Import(int limit) => Quill.ImportPaintAnimation(root, world, limit, null,
                Application.temporaryCachePath, new Dictionary<string, ReferenceImage>(), null, null);
            Import(1);
            Assert.AreEqual(1, manager.Timeline.Count);
            Assert.AreSame(original, App.Scene.ActiveCanvas);
            var options = new SerializedObject(manager);
            options.FindProperty("m_UseImmPaintTrack").boolValue = true;
            options.ApplyModifiedPropertiesWithoutUndo();
            Import(0);
            Assert.AreEqual(2, manager.Timeline.Count);
            var first = manager.GetTimelineCanvas(1, 0);
            Assert.IsNotNull(first);
            Assert.IsTrue(manager.GetFrameFilled(1, 3));
            Assert.IsNull(manager.Timeline[1].Frames[3].Canvas,
                "An offscreen hold should have strokes but no canvas until editing");
            var untouched = manager.GetStrokeSaveLocations(memory.GetMemoryList)
                .Single(entry => entry.Location == (1, 5)).Stroke;
            Assert.IsNull(untouched.Canvas, "Saving an unopened drawing must not need its mesh");
            var status = Newtonsoft.Json.Linq.JObject.FromObject(ApiMethods.CaptureAnimationStatus(manager));
            Assert.AreEqual(6, (int)status["frameCount"]);
            Assert.AreEqual(1, (int)status["activeTrack"]);
            Assert.AreEqual("Ink", (string)status["tracks"][1]["name"]);
            Assert.AreEqual(2, (int)status["tracks"][1]["duration"]);
            Assert.IsFalse((bool)status["immFramePresented"]);
            Assert.IsFalse((bool)status["tracks"][1]["immPresented"]);
            Assert.IsNull(AnimationApiWrapper.immActiveSourceChannels);
            Assert.IsNull((int?)status["immActiveSourceChannels"]);
            bool configured = manager.ImmPlaybackEnabled;
            AnimationApiWrapper.immEnabled = !configured;
            Assert.AreEqual(!configured, manager.ImmPlaybackEnabled);
            Assert.AreEqual(!configured, (bool)Newtonsoft.Json.Linq.JObject.FromObject(
                ApiMethods.CaptureAnimationStatus(manager))["immEnabled"]);
            AnimationApiWrapper.immEnabled = true;
            typeof(AnimationUI_Manager).GetField("m_ImmInitializationError",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(manager, "IMM player initialization failed.");
            Assert.AreEqual("IMM player initialization failed.", AnimationApiWrapper.immPlaybackError);
            Assert.AreEqual(AnimationApiWrapper.immPlaybackError, (string)Newtonsoft.Json.Linq.JObject.FromObject(
                ApiMethods.CaptureAnimationStatus(manager))["immPlaybackError"]);
            AnimationApiWrapper.immEnabled = true;
            Assert.IsNull(AnimationApiWrapper.immPlaybackError);
            AnimationApiWrapper.ResetImmPlayback();
            Assert.AreEqual(configured, manager.ImmPlaybackEnabled);
            Assert.IsNull(untouched.Canvas);
            ApiMethods.SelectAnimationFrame(1, 1);
            Assert.AreEqual(0, AnimationApiWrapper.holdStart);
            Assert.AreEqual(2, AnimationApiWrapper.holdDuration);
            AnimationApiWrapper.StepKey(-1);
            Assert.AreEqual(1, manager.FrameOn, "At the first key, stepping back must not wrap.");
            AnimationApiWrapper.StepKey(1);
            Assert.AreEqual(2, manager.FrameOn);
            Assert.AreEqual(1, AnimationApiWrapper.holdDuration);
            Assert.IsNull(manager.Timeline[1].Frames[3].Canvas);
            var indexed = manager.GetStrokeSaveLocations(memory.GetMemoryList)
                .Single(entry => entry.Location == (1, 3)).Stroke;
            int index = memory.GetMemoryList.ToList().IndexOf(indexed);
            Assert.AreSame(indexed, memory.GetStrokeAtIndex(index - memory.StrokeCount));
            Assert.IsNotNull(indexed.Canvas);
            Assert.IsNull(untouched.Canvas);
            Assert.AreEqual(2, manager.FrameOn);
            ApiMethods.StepAnimationKey(1);
            Assert.AreEqual(3, manager.FrameOn);
            Assert.IsNull(untouched.Canvas);
            var last = manager.GetTimelineCanvas(1, 3);
            Assert.IsNotNull(last);
            Assert.AreSame(last, App.Scene.ActiveCanvas);
            ApiMethods.SelectAnimationFrame(1);
            Assert.AreEqual(1, manager.FrameOn);
            Assert.AreSame(first, App.Scene.ActiveCanvas);
            Assert.AreSame(first, manager.GetTimelineCanvas(1, 1));
            Assert.AreNotSame(first, last);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(last, out var editedDrawing));
            var offscreen = new LayerApiWrapper(last).strokes._Strokes.Single();
            Assert.AreSame(memory.GetMemoryList.Single(s => s.Canvas == last), offscreen);
            Assert.IsNull(untouched.Canvas, "Listing one drawing should leave the others unopened");
            new LayerApiWrapper(last).SelectAll();
            Assert.IsTrue(SelectionManager.m_Instance.IsStrokeSelected(offscreen));
            Assert.AreSame(first, App.Scene.ActiveCanvas);
            Assert.IsNull(untouched.Canvas, "Selecting one drawing should leave other holds unopened");
            memory.StepBack();
            Assert.AreSame(last, offscreen.Canvas);
            var stroke = new StrokeApiWrapper(offscreen);
            var originalCopy = offscreen.GetCopyForSaveThread();
            var group = new GroupApiWrapper(App.GroupManager.NewUnusedGroup(), last);
            long revision = memory.UnrecordedChangesRevision;
            group.Add(stroke);
            Assert.AreNotSame(originalCopy, offscreen.GetCopyForSaveThread());
            Assert.AreEqual(revision + 1, memory.UnrecordedChangesRevision);
            stroke.group = group;
            Assert.AreEqual(revision + 1, memory.UnrecordedChangesRevision, "No change to the group");
            new LayerApiWrapper(last).Clear();
            Assert.IsFalse(offscreen.IsGeometryEnabled);
            stroke.brushSize *= 2;
            Assert.IsFalse(offscreen.IsGeometryEnabled);
            using (var tint = new ModifyStrokePointColorsCommand(offscreen, null, ColorOverrideMode.None))
            {
                tint.Redo();
                Assert.IsFalse(offscreen.IsGeometryEnabled);
                tint.Undo();
                Assert.IsFalse(offscreen.IsGeometryEnabled);
            }
            memory.StepBack();
            Assert.IsTrue(offscreen.IsGeometryEnabled, "Undo must restore the replacement geometry");
            long beforeEdit = editedDrawing.ContentRevision;
            var colors = stroke.pointColors;
            var originalEnd = offscreen.GetColor(stroke.count - 1);
            colors[0] = new ColorApiWrapper(new Color32(32, 64, 128, 96));
            stroke.pointColors = colors;
            Assert.AreEqual(new Color32(32, 64, 128, 96), offscreen.GetColor(0));
            Assert.AreEqual(originalEnd, offscreen.GetColor(stroke.count - 1));
            Assert.IsTrue(RepaintStrokeCommand.WouldRecolor(offscreen, offscreen.m_Color));
            using (var repaint = new RepaintStrokeCommand(offscreen, Color.white, offscreen.m_BrushGuid,
                       offscreen.m_BrushSize, recolor: true))
            {
                repaint.Redo();
                Assert.AreEqual(new Color32(255, 255, 255, 96), offscreen.GetColor(0));
                Assert.IsFalse(RepaintStrokeCommand.WouldRecolor(offscreen, Color.white));
                repaint.Undo();
                Assert.AreEqual(new Color32(32, 64, 128, 96), offscreen.GetColor(0));
                Assert.AreEqual(originalEnd, offscreen.GetColor(stroke.count - 1));
            }
            Assert.Greater(editedDrawing.ContentRevision, beforeEdit);
            beforeEdit = editedDrawing.ContentRevision;
            stroke.pointColors = stroke.pointColors;
            Assert.Throws<MoonSharp.Interpreter.ScriptRuntimeException>(() =>
                stroke.pointColors = new ColorApiWrapper[1]);
            Assert.AreEqual(beforeEdit, editedDrawing.ContentRevision);
            float size = stroke.brushSize;
            stroke.brushSize = size * 2;
            Assert.AreEqual(size * 2, stroke.brushSize);
            var otherReference = new StrokeApiWrapper(offscreen);
            var originalPath = otherReference.path;
            var points = stroke.path._Path.ToList();
            var endTime = stroke._Stroke.m_ControlPoints[^1].m_TimestampMs;
            var point = points[1];
            point.scale = 0.5f;
            points.Insert(1, point);
            stroke.path = new PathApiWrapper(points);
            Assert.AreNotSame(originalPath, otherReference.path);
            Assert.AreEqual(0.5f, otherReference[1].scale);
            var firstPoint = otherReference[0];
            firstPoint.scale = 0.75f;
            otherReference[0] = firstPoint;
            Assert.AreEqual(0.75f, stroke[0].scale);
            Assert.AreEqual(0.5f, stroke[1].scale);
            Assert.AreEqual(points.Count, stroke._Stroke.m_ControlPointsToDrop.Length);
            Assert.AreEqual(points.Count, stroke._Stroke.m_OverrideColors.Count);
            Assert.AreEqual(endTime, stroke._Stroke.m_ControlPoints[^1].m_TimestampMs);
            Assert.AreSame(last, stroke._Stroke.Canvas);
            Assert.IsTrue(stroke._Stroke.IsGeometryEnabled);
            Assert.Greater(editedDrawing.ContentRevision, beforeEdit);
            Assert.AreSame(first, App.Scene.ActiveCanvas);
            Assert.IsTrue(manager.GetFrameFilled(1, 0));
            Assert.IsFalse(manager.GetFrameFilled(1, 2));
            Assert.IsTrue(manager.GetFrameFilled(1, 3));
            var saved = App.Scene.AnimationTracksSerialized().Tracks[1];
            Assert.AreEqual("Ink", saved.Name);
            CollectionAssert.AreEqual(new[] { 2, 1, 1, 1, 1 }, saved.Spans.Select(span => span.Duration));

            memory.StepBack();
            Assert.AreEqual(1, manager.GetTimelineLength());
            Assert.AreSame(original, App.Scene.ActiveCanvas);
            Assert.AreEqual(1, App.Scene.AnimationTracksSerialized().Tracks.Length);
            LogAssert.Expect(LogType.Warning, "[OB_ANIMATION_API] No frame 0 on track 1.");
            ApiMethods.SelectAnimationFrame(0, 1);
            Assert.AreSame(original, App.Scene.ActiveCanvas);
            Assert.IsTrue(memory.CanRedo());
            memory.StepForward();
            Assert.AreSame(first, manager.GetTimelineCanvas(1, 0));
            Assert.AreSame(last, manager.GetTimelineCanvas(1, 3));
            Assert.IsNull(untouched.Canvas);
            Assert.IsTrue(manager.GetFrameFilled(1, 5));

            var imported = memory.GetMemoryList.Where(s => s.Canvas == first || s.Canvas == last).ToArray();
            Assert.AreEqual(2, imported.Length);
            manager.ConfigurePlaybackDiagnosticsForTests(true, differential: true);
            try
            {
                using (manager.RetainTimelineDrawingsForSave())
                {
                    memory.StepBack();
                    manager.ResetPlaybackDiagnosticsForTests();
                    memory.ClearRedo();
                    Assert.AreEqual(0, manager.CapturePlaybackDiagnosticsForTests().GlobalStrokeScans);
                    Assert.IsTrue(imported.All(s => s.m_NodeByTime.List != null));
                    Assert.IsNotNull(untouched.m_NodeByTime.List);
                }
                Assert.AreEqual(1, manager.CapturePlaybackDiagnosticsForTests().GlobalStrokeScans,
                    "Discarding the whole import should scan the sketch only once");
                Assert.IsTrue(imported.All(s => s.m_NodeByTime.List == null));
                Assert.IsNull(untouched.m_NodeByTime.List);
                Assert.AreSame(original, App.Scene.ActiveCanvas);
            }
            finally
            {
                manager.ConfigurePlaybackDiagnosticsForTests(false, differential: true);
            }

            Import(0);
            var cold = manager.GetStrokeSaveLocations(memory.GetMemoryList)
                .Single(entry => entry.Location == (1, 5)).Stroke;
            Assert.IsNull(cold.Canvas);
            var firstOnly = new LayerApiWrapper(manager.GetTimelineCanvas(1, 0)).strokes;
            firstOnly.CropSphere(Vector3.zero, 100f);
            Assert.IsNull(cold.Canvas, "A scoped crop must not load the whole animation");
            StrokeCropping.CropStrokesToSphere(App.Scene.Pose.translation, 100f * App.Scene.Pose.scale,
                keepInside: false);
            Assert.IsNotNull(cold.Canvas);
            Assert.IsFalse(cold.IsGeometryEnabled);
            memory.StepBack();
            Assert.IsTrue(cold.IsGeometryEnabled);
            yield return null;
        }

        [UnityTest]
        public IEnumerator QuillImportOwnsHeldDrawingAcrossUndoRedoAndDiscard(
            [ValueSource(nameof(EmptySharingModes))] bool shareEmpties)
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureEmptyCanvasSharingForTests(shareEmpties);
            try
            {
                manager.ConfigureAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 4 } }, new[] { true });
                manager.SelectTimelineFrame(0, 2);
                var layer = App.Scene.AddLayerNow();
                App.Scene.RenameLayer(layer, "Quill paint");
                var stroke = AddPaintStroke(layer, new Guid(Quill.BRUSH_QUILL_CYLINDER));
                TiltMeterScript.m_Instance.AdjustMeter(stroke, up: true);
                manager.ConfigurePlaybackDiagnosticsForTests(true, differential: true);
                manager.ResetPlaybackDiagnosticsForTests();
                var import = new LoadQuillCommand(new List<Stroke> { stroke },
                    new List<CanvasScript> { layer }, new List<GrabWidget>());
                Assert.IsTrue(memory.PerformAndRecordCommand(import));
                Assert.AreEqual(0, manager.CapturePlaybackDiagnosticsForTests().GlobalStrokeScans,
                    "Adopting a single hold must not scan the sketch for a spare empty canvas");
                Assert.IsTrue(manager.TryGetFrameDrawingForTests(layer, out var drawing));
                Assert.AreSame(layer, manager.GetTimelineCanvas(1, 0));
                Assert.AreEqual((1, 0), manager.GetSerializableCanvasLocation(layer));
                Assert.AreEqual("Quill paint", App.Scene.AnimationTracksSerialized().Tracks[1].Name);

                memory.StepBack();
                Assert.AreEqual(1, App.Scene.AnimationTracksSerialized().Tracks.Length);
                Assert.IsFalse(stroke.IsGeometryEnabled);
                manager.SelectTimelineFrame(0, 3);
                memory.StepForward();
                Assert.AreSame(layer, manager.GetTimelineCanvas(1, 3));
                Assert.IsTrue(manager.TryGetFrameDrawingForTests(layer, out var restored));
                Assert.AreSame(drawing, restored);
                Assert.IsTrue(stroke.IsGeometryEnabled);

                memory.StepBack();
                memory.ClearRedo();
                Assert.IsNull(stroke.m_NodeByTime.List);
                Assert.AreEqual(1, App.Scene.LayerCanvasesSerialized().Length);
                Assert.IsFalse(memory.CanRedo());
            }
            finally
            {
                manager.ConfigurePlaybackDiagnosticsForTests(false, differential: true);
                manager.ConfigureEmptyCanvasSharingForTests(true);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator GroupedFirstEditRetainsDrawingThroughSaveLease(
            [ValueSource(nameof(EmptySharingModes))] bool shareEmpties)
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureEmptyCanvasSharingForTests(shareEmpties);
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 1, 3, 1 } }, new[] { true });
            manager.SelectTimelineFrame(0, 2);
            var canvas = App.Scene.ActiveCanvas;
            var sample = LoadFirstPerformanceStroke("Simple.tilt");
            var first = AuthorBatchedStroke(sample, canvas);
            var peer = AuthorBatchedStroke(sample, canvas, SketchMemoryScript.StrokeFlags.IsGroupContinue);
            var later = AuthorBatchedStroke(sample, canvas);
            memory.StepBack();
            Assert.IsFalse(later.IsGeometryEnabled);
            Assert.AreSame(canvas, manager.GetTimelineCanvas(0, 1));
            Assert.IsTrue(first.IsGeometryEnabled && peer.IsGeometryEnabled);
            using (manager.RetainTimelineDrawingsForSave())
            {
                memory.StepBack();
                Assert.IsFalse(first.IsGeometryEnabled || peer.IsGeometryEnabled);
                Assert.AreNotSame(canvas, manager.GetTimelineCanvas(0, 2));
                manager.SelectTimelineFrame(0, 4);
                memory.StepForward();
                Assert.IsTrue(first.IsGeometryEnabled && peer.IsGeometryEnabled);
                Assert.AreSame(canvas, manager.GetTimelineCanvas(0, 1));
                Assert.AreSame(canvas, manager.GetTimelineCanvas(0, 3));
                Assert.AreNotSame(canvas, App.Scene.ActiveCanvas);
                Assert.IsFalse(canvas.gameObject.activeSelf);
                memory.StepBack();
                AuthorBatchedStroke(sample, App.Scene.ActiveCanvas);
                Assert.IsFalse(memory.CanRedo());
                Assert.IsTrue(manager.TryGetFrameDrawingForTests(canvas, out _),
                    "Discarding redo must preserve the drawing retained by the in-progress save");
                Assert.IsFalse(manager.GetFrameFilled(0, 2));
            }
            Assert.IsFalse(manager.TryGetFrameDrawingForTests(canvas, out _));
            // Destroy releases native scene objects at the end of a player frame.
            float deadline = Time.realtimeSinceStartup + 3;
            while (canvas != null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(canvas == null, "Discarded artwork must be reclaimed after the save lease ends");
            Assert.IsTrue(manager.GetFrameFilled(0, 4));
        }

        [UnityTest]
        public IEnumerator AppendPointRespectsDrawingPoseAndQuillColor()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            var memory = SketchMemoryScript.m_Instance;
            var canvas = manager.GetOrCreateContentCanvas(0, 0);
            canvas.LocalPose = TrTransform.T(Vector3.right);
            var stroke = AddPaintStroke(canvas, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var color = new Color32(19, 24, 95, 127);
            stroke.m_ColorOverrideMode = ColorOverrideMode.Replace;
            stroke.m_OverrideColors = new List<Color32?> { null, null, null, color };
            ApiMethods.AddPointToStroke(-1);
            Assert.AreEqual(5, stroke.m_ControlPoints.Length);
            Assert.AreEqual(color, stroke.GetColor(4));
            var expected = App.Scene.Pose * ApiManager.Instance.BrushPosition;
            Assert.Less(Vector3.Distance(expected, canvas.Pose * stroke.m_ControlPoints[4].m_Pos), .001f);
            memory.StepBack();
            Assert.AreEqual(4, stroke.m_ControlPoints.Length);
            Assert.AreEqual(4, stroke.m_OverrideColors.Count);
            memory.StepForward();
            Assert.AreEqual(5, stroke.m_ControlPointsToDrop.Length);
            Assert.AreEqual(color, stroke.GetColor(4));

            SelectionManager.m_Instance.SelectStrokes(new[] { stroke }, preserveTool: true);
            var size = stroke.m_BrushSize;
            ApiMethods.TrimSelection(1);
            Assert.AreEqual(4, stroke.m_ControlPoints.Length);
            Assert.AreEqual(4, stroke.m_OverrideColors.Count);
            Assert.AreEqual(size, stroke.m_BrushSize);
            ApiMethods.TrimSelection(4);
            Assert.IsFalse(stroke.IsGeometryEnabled);
            memory.StepBack();
            Assert.IsTrue(stroke.IsGeometryEnabled);
            memory.StepBack();
            Assert.AreEqual(5, stroke.m_ControlPoints.Length);
            Assert.AreEqual(color, stroke.GetColor(4));
            yield return null;
        }

        [UnityTest]
        public IEnumerator LuaJoinOnlyConsumesTheRequestedPair()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            var canvas = App.Scene.ActiveCanvas;
            var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
            var unrelated = AddPaintStroke(canvas, brush);
            var source = AddPaintStroke(canvas, brush);
            var destination = AddPaintStroke(canvas, brush);
            var memory = SketchMemoryScript.m_Instance;
            Assert.AreSame(memory.GetMemoryList.Last.Value, memory.GetStrokeAtIndex(-1));
            CollectionAssert.AreEqual(memory.GetMemoryList.Skip(memory.StrokeCount - 2),
                SketchMemoryScript.GetStrokesBetween(-2, -1));
            Assert.IsNull(memory.GetStrokeAtIndex(memory.StrokeCount));
            Assert.IsEmpty(SketchMemoryScript.GetStrokesBetween(memory.StrokeCount, memory.StrokeCount + 1));
            var result = new StrokeApiWrapper(source).Join(new StrokeApiWrapper(destination));
            Assert.AreSame(destination, result._Stroke);
            Assert.AreEqual(8, result.count);
            Assert.IsFalse(source.IsGeometryEnabled);
            Assert.IsTrue(unrelated.IsGeometryEnabled);
            Assert.IsNotNull(unrelated.m_NodeByTime.List);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.IsTrue(source.IsGeometryEnabled);
            Assert.AreEqual(4, result.count);

            var originals = memory.GetMemoryList.ToArray();
            var joined = ApiMethods.JoinStrokes(0, -1);
            Assert.AreSame(originals[0], joined);
            Assert.AreEqual(12, joined.m_ControlPoints.Length);
            Assert.IsTrue(originals.Skip(1).All(stroke => !stroke.IsGeometryEnabled));
            memory.StepBack();
            CollectionAssert.AreEqual(originals, memory.GetMemoryList);
            Assert.IsTrue(originals.All(stroke => stroke.IsGeometryEnabled && stroke.m_ControlPoints.Length == 4));
            memory.StepForward();
            Assert.AreEqual(12, joined.m_ControlPoints.Length);
            yield return null;
        }

        [UnityTest]
        public IEnumerator UnbatchedStrokeRecordsAnAlreadyAppliedAttachment()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            Assert.IsTrue(memory.PerformAndRecordCommand(new AddFrameCommand()));
            var canvas = App.Scene.ActiveCanvas;
            var sample = LoadFirstPerformanceStroke("Simple.tilt");
            var first = sample.m_ControlPoints[0];
            var brush = BaseBrushScript.Create(canvas.transform,
                TrTransform.TRS(first.m_Pos, first.m_Orient, sample.m_BrushScale),
                BrushCatalog.m_Instance.GetBrush(sample.m_BrushGuid), sample.m_Color, sample.m_BrushSize);
            foreach (var cp in sample.m_ControlPoints)
                brush.UpdatePosition_LS(TrTransform.TRS(cp.m_Pos, cp.m_Orient, sample.m_BrushScale), cp.m_Pressure);
            memory.MemorizeBrushStroke(brush, sample.m_Color, sample.m_BrushGuid, sample.m_BrushSize,
                sample.m_BrushScale, sample.m_ControlPoints.ToList(), 0, null, 0);
            brush.FinalizeSolitaryBrush();
            Assert.AreSame(canvas, manager.GetTimelineCanvas(0, manager.FrameOn));
            var layer = new LayerApiWrapper(canvas);
            Assert.AreSame(brush.Stroke, layer.strokes._Strokes.Single());
            Assert.Throws<StrokeShaderModifierException>(() => brush.Stroke.SetShaderClipping(0, 1));
            memory.StepBack();
            Assert.AreNotSame(canvas, App.Scene.ActiveCanvas);
            Assert.IsEmpty(layer.strokes._Strokes);
            memory.StepForward();
            Assert.AreSame(canvas, App.Scene.ActiveCanvas);
            Assert.AreSame(canvas, brush.Stroke.Canvas);
            Assert.AreSame(brush.Stroke, layer.strokes._Strokes.Single());
            layer.Clear();
            Assert.IsFalse(brush.Stroke.IsGeometryEnabled);
            Assert.IsEmpty(layer.strokes._Strokes);
            memory.StepBack();
            Assert.AreSame(brush.Stroke, layer.strokes._Strokes.Single());
            var solitary = brush.Stroke;
            var start = solitary.m_ControlPoints[0].m_Pos;
            var center = solitary.CanvasBounds.center;
            var target = App.Scene.Pose.inverse * (canvas.Pose * (center + Vector3.right));
            ApiMethods.TranslateStrokesTo(-1, -1, target);
            Assert.Less(Vector3.Distance(start + Vector3.right, solitary.m_ControlPoints[0].m_Pos), .001f);
            memory.StepBack();
            Assert.Less(Vector3.Distance(start, solitary.m_ControlPoints[0].m_Pos), .001f);
            yield return null;
        }

        [UnityTest]
        public IEnumerator DiscardedWidgetCreationPreservesEmptyExposureAndRedo()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            memory.PerformAndRecordCommand(new AddFrameCommand());
            var authored = AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), App.Scene.ActiveCanvas);
            memory.StepBack();
            int frame = manager.FrameOn;
            var empty = App.Scene.ActiveCanvas;
            var prefab = WidgetManager.m_Instance.GetStencilPrefab(StencilType.Cube);
            var pending = new CreateWidgetCommand(prefab, TrTransform.identity, forceTransform: true);
            Assert.IsFalse(memory.PerformAndRecordCommand(pending, discardIfNotMerged: true));
            Assert.IsNull(pending.Widget);
            Assert.AreSame(empty, manager.GetTimelineCanvas(0, frame));
            Assert.IsFalse(manager.GetFrameFilled(0, frame));
            memory.StepForward();
            Assert.AreSame(authored.Canvas, manager.GetTimelineCanvas(0, frame));
            Assert.IsTrue(authored.IsGeometryEnabled);
            yield return null;
        }

        [UnityTest]
        public IEnumerator OrdinarySketchStrokeReplaysOnItsOriginalCanvas()
        {
            var memory = SketchMemoryScript.m_Instance;
            var canvas = App.Scene.MainCanvas;
            var stroke = AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), canvas);
            memory.StepBack();
            Assert.IsFalse(stroke.IsGeometryEnabled);
            memory.StepForward();
            Assert.IsTrue(stroke.IsGeometryEnabled);
            Assert.AreSame(canvas, stroke.Canvas);
            Assert.AreSame(canvas, App.Scene.ActiveCanvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator GroupedWidgetCreationTargetsEachCapturedEmptyExposure()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 1, 1, 1 } }, new[] { true });
            var prefab = WidgetManager.m_Instance.GetStencilPrefab(StencilType.Cube);
            var group = new BaseCommand();
            manager.SelectTimelineFrame(0, 0);
            var first = new CreateWidgetCommand(prefab, TrTransform.identity, forceTransform: true, parent: group);
            var placeholder = App.Scene.ActiveCanvas;
            manager.SelectTimelineFrame(0, 1);
            var second = new CreateWidgetCommand(prefab, TrTransform.identity, forceTransform: true, parent: group);
            Assert.AreSame(placeholder, App.Scene.ActiveCanvas);
            manager.SelectTimelineFrame(0, 2);
            Assert.IsTrue(memory.PerformAndRecordCommand(group));
            Assert.AreNotSame(first.Widget.Canvas, second.Widget.Canvas);
            Assert.AreSame(first.Widget.Canvas, manager.GetTimelineCanvas(0, 0));
            Assert.AreSame(second.Widget.Canvas, manager.GetTimelineCanvas(0, 1));
            Assert.IsFalse(manager.GetFrameFilled(0, 2));
            memory.StepBack();
            Assert.IsFalse(manager.GetFrameFilled(0, 0) || manager.GetFrameFilled(0, 1));
            memory.StepForward();
            Assert.AreSame(first.Widget.Canvas, manager.GetTimelineCanvas(0, 0));
            Assert.AreSame(second.Widget.Canvas, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(manager.GetTimelineCanvas(0, 2), App.Scene.ActiveCanvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FirstWidgetAndMoveIntoEmptyExposureReplayIndependently()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 1, 1, 1 } }, new[] { true });
            manager.SelectTimelineFrame(0, 0);
            var source = App.Scene.ActiveCanvas;
            var create = new CreateWidgetCommand(WidgetManager.m_Instance.GetStencilPrefab(StencilType.Cube),
                TrTransform.identity, forceTransform: true);
            Assert.IsTrue(memory.PerformAndRecordCommand(create));
            var widget = create.Widget;
            Assert.AreSame(source, widget.Canvas);
            memory.StepBack();
            Assert.AreNotSame(source, manager.GetTimelineCanvas(0, 0));
            memory.StepForward();
            Assert.AreSame(source, manager.GetTimelineCanvas(0, 0));
            memory.PerformAndRecordCommand(new SelectCommand(null, new[] { widget }, TrTransform.identity, initial: true));
            manager.SelectTimelineFrame(0, 1);
            var destination = App.Scene.ActiveCanvas;
            memory.PerformAndRecordCommand(new SelectCommand(null, new[] { widget },
                SelectionManager.m_Instance.SelectionTransform, deselect: true, targetCanvas: destination));
            Assert.AreSame(destination, widget.Canvas);
            manager.SelectTimelineFrame(0, 2);
            memory.StepBack();
            Assert.AreNotSame(destination, manager.GetTimelineCanvas(0, 1));
            memory.StepForward();
            Assert.AreSame(destination, widget.Canvas);
            Assert.AreSame(destination, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(manager.GetTimelineCanvas(0, 2), App.Scene.ActiveCanvas);
            Assert.AreSame(source, manager.GetTimelineCanvas(0, 0));
            yield return null;
        }

        [UnityTest]
        public IEnumerator InvalidGroupUndoRestoresAlreadyUndoneSiblings()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 1, 1 } }, new[] { true });
            var prefab = WidgetManager.m_Instance.GetStencilPrefab(StencilType.Cube);
            var group = new BaseCommand();
            manager.SelectTimelineFrame(0, 1);
            var last = new CreateWidgetCommand(prefab, TrTransform.identity, forceTransform: true, parent: group);
            manager.SelectTimelineFrame(0, 0);
            var first = new CreateWidgetCommand(prefab, TrTransform.identity, forceTransform: true, parent: group);
            memory.PerformAndRecordCommand(group);
            manager.ExtendKeyFrame(0);
            Assert.Catch<InvalidOperationException>(() => memory.StepBack());
            Assert.AreSame(last.Widget.Canvas, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(first.Widget.Canvas, manager.GetTimelineCanvas(0, 0));
            Assert.IsTrue(manager.GetFrameFilled(0, 0));
            Assert.IsTrue(memory.CanUndo());
            yield return null;
        }

        [UnityTest]
        public IEnumerator DuplicatingSelectionIntoEmptyExposureReplaysItsDestination()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            // Reading the fixture assigns imported strokes to their authored exposure.
            var sample = LoadFirstPerformanceStroke("Simple.tilt");
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 1, 1, 1 } }, new[] { true });
            manager.SelectTimelineFrame(0, 0);
            var source = App.Scene.ActiveCanvas;
            var stroke = AuthorBatchedStroke(sample, source);
            memory.PerformAndRecordCommand(new SelectCommand(new[] { stroke }, null, TrTransform.identity, initial: true));
            manager.SelectTimelineFrame(0, 1);
            var destination = App.Scene.ActiveCanvas;
            memory.PerformAndRecordCommand(new DuplicateSelectionCommand(SelectionManager.m_Instance.SelectionTransform));
            Assert.AreSame(destination, stroke.Canvas);
            Assert.AreSame(destination, manager.GetTimelineCanvas(0, 1));
            manager.SelectTimelineFrame(0, 2);
            memory.StepBack();
            Assert.IsFalse(manager.GetFrameFilled(0, 1));
            memory.StepForward();
            Assert.AreSame(source, manager.GetTimelineCanvas(0, 0));
            Assert.AreSame(destination, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(destination, stroke.Canvas);
            Assert.AreSame(manager.GetTimelineCanvas(0, 2), App.Scene.ActiveCanvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator AddFrameAndFirstStrokeReplayTheSameDrawing()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.SelectTimelineFrame(0, 0);
            Assert.IsTrue(memory.PerformAndRecordCommand(new AddFrameCommand()));
            int frame = manager.FrameOn;
            var canvas = App.Scene.ActiveCanvas;
            var sample = LoadFirstPerformanceStroke("Simple.tilt");
            var stroke = AuthorBatchedStroke(sample, canvas);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(canvas, out var drawing));
            memory.StepBack();
            memory.StepBack();
            memory.StepForward();
            memory.StepForward();
            Assert.AreSame(canvas, manager.GetTimelineCanvas(0, frame));
            Assert.AreSame(canvas, stroke.Canvas);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(canvas, out var restored));
            Assert.AreEqual(drawing.Id, restored.Id);
            Assert.IsTrue(stroke.IsGeometryEnabled);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ImmAndDuplicateKeepSketchOrderAfterALayerMove()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 1 } }, new List<bool> { true, true });
            var destination = manager.GetOrCreateContentCanvas(0, 0);
            var source = manager.GetOrCreateContentCanvas(1, 0);
            var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
            // The moved stroke is first in sketch memory but last in the destination index.
            var first = AddPaintStroke(source, brush);
            AddPaintStroke(source, brush);
            var second = AddPaintStroke(destination, brush);
            second.m_Color = Color.green;
            first.SetParent(destination);
            manager.ConfigurePlaybackDiagnosticsForTests(true, false);
            try
            {
                manager.ResetPlaybackDiagnosticsForTests();
                CollectionAssert.AreEqual(new[] { first, second }, manager.GetImmStrokes(destination));
                var copy = manager.DuplicateKeyFrame(0, 0);
                Assert.IsTrue(copy.Succeeded);
                CollectionAssert.AreEqual(new[] { Color.red, Color.green },
                    copy.CreatedStrokes.Select(stroke => stroke.m_Color));
                Assert.AreEqual(0, manager.CapturePlaybackDiagnosticsForTests().GlobalStrokeScans);
                manager.DiscardKeyFrameOperationUndoState(copy, true);
            }
            finally
            {
                manager.ConfigurePlaybackDiagnosticsForTests(false, false);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator EditingInsideAHoldUsesBothKeyBoundaries()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 5 }, new[] { 1, 3, 1 } },
                new List<bool> { true, true });
            var held = manager.GetOrCreateContentCanvas(1, 1);
            var next = manager.GetOrCreateContentCanvas(1, 4);
            var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
            AddPaintStroke(manager.GetOrCreateContentCanvas(0, 0), brush);
            AddPaintStroke(held, brush);
            AddPaintStroke(next, brush);
            manager.SelectTimelineFrame(1, 2);

            Assert.IsFalse(manager.CanDeleteKeyFrame(0, 2), "The first key stays protected throughout its hold.");
            Assert.IsFalse(manager.CanMoveKeyFrame(true, 1, 2));
            Assert.IsTrue(manager.CanMoveKeyFrame(false, 1, 2));
            Assert.AreEqual((1, 0), manager.MoveKeyFrame(false, 1, 2));
            Assert.AreSame(held, manager.GetTimelineCanvas(1, 0));
            Assert.AreEqual((1, 1), manager.MoveKeyFrame(true, 1, 2));
            Assert.AreSame(next, manager.GetTimelineCanvas(1, 4));

            var longer = manager.ExtendKeyFrame(1, 2);
            Assert.IsTrue(longer.Succeeded);
            Assert.AreSame(held, manager.GetTimelineCanvas(1, 4));
            Assert.AreSame(next, manager.GetTimelineCanvas(1, 5));
            manager.UndoFrameLengthOperation(longer, (1, 2));
            var shorter = manager.ReduceKeyFrame(1, 2);
            Assert.IsTrue(shorter.Succeeded);
            Assert.IsFalse(manager.GetFrameFilled(1, 3));
            Assert.AreSame(next, manager.GetTimelineCanvas(1, 4));
            manager.UndoFrameLengthOperation(shorter, (1, 2));

            manager.SelectTimelineFrame(1, 1);
            ApiMethods.ReduceAnimationFrame();
            ApiMethods.ReduceAnimationFrame();
            Assert.AreEqual(1, manager.FrameOn);
            Assert.AreSame(held, App.Scene.ActiveCanvas);
            Assert.AreEqual(1, manager.GetFrameLength(1, 1));
            SketchMemoryScript.m_Instance.StepBack();
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(3, manager.GetFrameLength(1, 1));
            manager.SelectTimelineFrame(1, 2);

            var removed = manager.RemoveKeyFrame(1, 2);
            Assert.IsTrue(removed.Succeeded);
            Assert.IsFalse(manager.GetFrameFilled(1, 1));
            Assert.IsFalse(manager.GetFrameFilled(1, 3));
            manager.UndoDeleteFrameOperation(removed);
            Assert.AreSame(held, manager.GetTimelineCanvas(1, 1));
            Assert.AreSame(held, manager.GetTimelineCanvas(1, 3));
            Assert.AreSame(next, manager.GetTimelineCanvas(1, 4));
            yield return null;
        }

        [UnityTest]
        public IEnumerator ScrubbingShowsVisibleSourcePaintWhenImmCannotPresent()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 2 }, new[] { 3 } }, new[] { true, false });
            manager.GetOrCreateContentCanvas(0, 0);
            var visible = LoadFirstPerformanceStroke("Simple.tilt");
            var hidden = LoadFirstPerformanceStroke("Simple.tilt");
            visible.SetParent(null);
            hidden.SetParent(null);
            manager.SetUnmaterializedDrawing(0, 1, new[] { visible }, TrTransform.identity);
            var pose = TrTransform.T(new Vector3(1, 2, 3));
            App.Scene.RenameLayer(manager.GetTimelineCanvas(1, 0), "Backdrop");
            manager.SetUnmaterializedDrawing(1, 0, new[] { hidden }, pose);
            manager.SelectTimelineFrame(0, 0);
            var layers = App.Scene.LayerCanvasesSerialized();
            var tracks = App.Scene.AnimationTracksSerialized().Tracks;
            Assert.AreEqual(2, layers.Length);
            Assert.AreEqual(2, tracks.Length);
            Assert.IsFalse(layers[1].Visible);
            Assert.AreEqual("Backdrop", layers[1].Name);
            Assert.AreEqual("Backdrop", tracks[1].Name);
            Assert.AreEqual(pose, layers[1].Transform);
            Assert.AreEqual(pose, tracks[1].Spans.Single().Transform);
            Assert.IsNull(hidden.Canvas);
            manager.TimelineSlideDown(true);
            try
            {
                manager.ApplyPlaybackFrameForTests(2);
                yield return null;
                Assert.IsNotNull(visible.Canvas);
                Assert.IsTrue(visible.Canvas.gameObject.activeSelf);
                Assert.AreSame(visible.Canvas, App.Scene.ActiveCanvas);
                Assert.IsNull(hidden.Canvas);
            }
            finally
            {
                manager.TimelineSlideDown(false);
            }
            Assert.IsNull(hidden.Canvas);
            manager.SetTrackVisibility(1, true);
            Assert.IsNotNull(hidden.Canvas);
            Assert.AreSame(hidden.Canvas, manager.GetTimelineCanvas(1, 0));
            Assert.AreEqual("Backdrop", hidden.Canvas.name);
            Assert.AreEqual(pose, hidden.Canvas.LocalPose);
            Assert.AreSame(visible.Canvas, App.Scene.ActiveCanvas);
        }

        [UnityTest]
        public IEnumerator HiddenStoredPaintKeepsItsLayerNumberWithoutOpeningTheDrawing()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 1 }, new[] { 1 } },
                new[] { true, false, true });
            var last = manager.GetOrCreateContentCanvas(2, 0);
            var hidden = LoadFirstPerformanceStroke("Simple.tilt");
            hidden.SetParent(null);
            manager.SetUnmaterializedDrawing(1, 0, new[] { hidden }, TrTransform.identity);
            manager.SelectTimelineFrame(2, 0);
            Assert.AreEqual(3, App.Scene.LayerCanvasesSerialized().Length);
            Assert.AreEqual(2, App.Scene.GetLayerNumFromCanvas(last));
            Assert.AreSame(last, App.Scene.GetCanvasByLayerIndex(2));
            App.Scene.MarkLayerAsDeleted(last);
            CollectionAssert.DoesNotContain(App.Scene.LayerCanvases, last);
            App.Scene.MarkLayerAsNotDeleted(last);
            CollectionAssert.Contains(App.Scene.LayerCanvases, last);
            manager.SelectTimelineFrame(2, 0);
            var layers = SketchApiWrapper.layers;
            Assert.AreEqual(3, layers.count);
            Assert.AreSame(last, layers.last._CanvasScript);
            Assert.AreEqual(2, layers.last.index);
            Assert.IsNull(hidden.Canvas);
            var opened = layers[1];
            Assert.AreSame(hidden.Canvas, opened._CanvasScript);
            Assert.IsFalse(hidden.Canvas.gameObject.activeSelf);
            Assert.AreEqual(1, opened.index);
            App.Scene.ShowLayer(1);
            Assert.IsNotNull(hidden.Canvas);
            Assert.IsTrue(hidden.Canvas.gameObject.activeSelf);
            Assert.AreSame(last, App.Scene.ActiveCanvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator PaintAfterABlankFirstFrameCountsAsSketchContentUntilUndo()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.SelectTimelineFrame(0, 0);
            var options = new SerializedObject(manager);
            options.FindProperty("m_UseImmPaintTrack").boolValue = true;
            options.ApplyModifiedPropertiesWithoutUndo();
            var stroke = LoadFirstPerformanceStroke("Simple.tilt");
            stroke.SetParent(null);
            var track = new ImportPaintAnimationCommand.PaintTrack("Delayed paint");
            track.AddBlank(2);
            track.AddPaint(1, new List<Stroke> { stroke });
            Assert.IsTrue(memory.PerformAndRecordCommand(new ImportPaintAnimationCommand(
                manager, new List<ImportPaintAnimationCommand.PaintTrack> { track })));
            yield return null;
            Assert.IsNull(stroke.Canvas);
            Assert.IsTrue(memory.HasVisibleObjects());
            memory.StepBack();
            yield return null;
            Assert.IsFalse(memory.HasVisibleObjects());
            Assert.IsNotNull(stroke.m_NodeByTime.List);
            memory.StepForward();
            yield return null;
            Assert.IsTrue(memory.HasVisibleObjects());
            Assert.IsNull(stroke.Canvas);

            var active = App.Scene.ActiveCanvas;
            CollectionAssert.Contains(memory.GetAllActiveStrokes(), stroke);
            Assert.AreSame(stroke.Canvas, manager.GetTimelineCanvas(1, 2));
            Assert.IsFalse(stroke.Canvas.gameObject.activeSelf);
            Assert.AreSame(active, App.Scene.ActiveCanvas);
            memory.StepBack();
            yield return null;
            Assert.IsFalse(memory.HasVisibleObjects());
            CollectionAssert.DoesNotContain(memory.GetAllActiveStrokes(), stroke);
        }

        [UnityTest]
        public IEnumerator PlaybackAttachesOnlyTheDrawingSelectedAtStop()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 1, 2 } }, new[] { true });
            var first = manager.GetOrCreateContentCanvas(0, 0);
            var skipped = LoadFirstPerformanceStroke("Simple.tilt");
            var selected = LoadFirstPerformanceStroke("Simple.tilt");
            skipped.SetParent(null);
            selected.SetParent(null);
            manager.SetUnmaterializedDrawing(0, 1, new[] { skipped }, TrTransform.identity);
            manager.SetUnmaterializedDrawing(0, 2, new[] { selected }, TrTransform.identity);
            manager.SelectTimelineFrame(0, 0);

            try
            {
                manager.ConfigurePlaybackDiagnosticsForTests(false, differential: false);
                manager.ConfigureDrawingRenderProxiesForTests(true);
                var transitions = new List<bool>();
                manager.PlaybackChanged += transitions.Add;
                ApiMethods.PlayAnimation();
                ApiMethods.PlayAnimation();
                manager.ApplyPlaybackFrameForTests(1);
                LogAssert.Expect(LogType.Warning, "[OB_ANIMATION_API] Stop playback or scrubbing before editing.");
                ApiMethods.SelectAnimationFrame(0);
                Assert.AreEqual(1, manager.FrameOn);
                manager.ApplyPlaybackFrameForTests(3);
                Assert.IsNull(selected.Canvas);
                ApiMethods.StopAnimation();
                ApiMethods.StopAnimation();
                manager.PlaybackChanged -= transitions.Add;
                CollectionAssert.AreEqual(new[] { true, false }, transitions);

                Assert.IsNull(skipped.Canvas);
                Assert.IsNotNull(selected.Canvas);
                Assert.AreSame(selected.Canvas, App.Scene.ActiveCanvas);
                Assert.AreSame(selected.Canvas, manager.GetTimelineCanvas(0, 2));
                Assert.AreSame(first, manager.GetTimelineCanvas(0, 0));
                Assert.IsTrue(selected.Canvas.gameObject.activeSelf);
            }
            finally
            {
                manager.ConfigureDrawingRenderProxiesForTests(false);
                manager.ConfigurePlaybackDiagnosticsForTests(false, differential: true);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator RecolorStoredHoldWithoutOpeningItAndUndoAfterAttachment()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 2 } }, new[] { true });
            var current = manager.GetOrCreateContentCanvas(0, 0);
            var original = AddPaintStroke(current, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var first = new Stroke(original);
            var second = new Stroke(original);
            first.SetParent(null);
            second.SetParent(null);
            manager.SetUnmaterializedDrawing(0, 1, new[] { first, second }, TrTransform.identity);
            manager.SelectTimelineFrame(0, 0);
            var memory = SketchMemoryScript.m_Instance;
            Assert.IsFalse(manager.RecolorFrameStroke(0, 2, 2, Color.blue));
            Assert.IsTrue(manager.RecolorFrameStroke(0, 2, 1, Color.blue));
            Assert.IsFalse(manager.RecolorFrameStroke(0, 1, 1, Color.blue));
            Assert.AreEqual(Color.red, first.m_Color);
            Assert.AreEqual(Color.blue, second.m_Color);
            Assert.AreEqual(0, manager.FrameOn);
            Assert.AreSame(current, App.Scene.ActiveCanvas);
            memory.StepBack();
            Assert.AreEqual(Color.red, second.m_Color);
            memory.StepForward();
            Assert.AreEqual(Color.blue, second.m_Color);
            Assert.IsNull(first.Canvas);
            Assert.IsNull(second.Canvas);
            Assert.AreEqual(Stroke.Type.NotCreated, second.m_Type);

            manager.SelectTimelineFrame(0, 1);
            Assert.IsNotNull(second.Canvas);
            memory.StepBack();
            Assert.AreEqual(Color.red, second.m_Color);
            Assert.IsTrue(second.IsGeometryEnabled);
            yield return null;
        }

        [UnityTest]
        public IEnumerator SplitInsideUnmaterializedHoldLeavesNextDrawingAlone()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3, 1 } }, new List<bool> { true });
            var next = manager.GetOrCreateContentCanvas(0, 3);
            var stroke = AddPaintStroke(next, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var original = new Stroke(stroke) { m_Color = Color.green };
            original.SetParent(null);
            manager.SetUnmaterializedDrawing(0, 0, new[] { original }, TrTransform.identity);

            Assert.IsFalse(manager.CanSplitKeyFrame(0, 1, 3));
            Assert.IsFalse(manager.SplitKeyFrame(0, 1, 3).Succeeded);
            Assert.IsNull(original.Canvas);
            Assert.IsTrue(manager.CanSplitKeyFrame(0, 1, 1));
            var split = manager.SplitKeyFrame(0, 1, 1);
            Assert.IsTrue(split.Succeeded);
            Assert.AreSame(original.Canvas, manager.GetTimelineCanvas(0, 0));
            Assert.AreNotSame(original.Canvas, split.CreatedCanvas);
            Assert.AreEqual(Color.green, split.CreatedStrokes.Single().m_Color);
            Assert.AreSame(split.CreatedCanvas, manager.GetTimelineCanvas(0, 2));
            Assert.AreSame(next, manager.GetTimelineCanvas(0, 3));

            manager.RestoreKeyFrameOperation(split, (0, 0));
            Assert.AreSame(original.Canvas, manager.GetTimelineCanvas(0, 2));
            Assert.AreSame(next, manager.GetTimelineCanvas(0, 3));
            manager.DiscardKeyFrameOperationUndoState(split, false);
            yield return null;
        }

        [UnityTest]
        public IEnumerator SquashStopsAtEachTrackEndAndCopiesUnmaterializedPaint()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 3, 1 }, new[] { 6 } },
                new List<bool> { true, true, true });
            var bottom = manager.GetOrCreateContentCanvas(0, 0);
            var top = manager.GetOrCreateContentCanvas(1, 0);
            var brush = new Guid(Quill.BRUSH_QUILL_CYLINDER);
            AddPaintStroke(bottom, brush);
            var held = AddPaintStroke(top, brush);
            held.m_Color = Color.green;
            var last = new Stroke(held) { m_Color = Color.blue };
            last.SetParent(null);
            manager.SetUnmaterializedDrawing(1, 3, new[] { last }, TrTransform.identity);
            manager.SelectTimelineFrame(1, 0);
            // Reproduce a visible IMM stroke without requiring a graphics device.
            held.Uncreate();
            held.IsDeferredPaint = true;
            AnimationUI_Manager.KeyFrameOperation squash;
            manager.ConfigurePlaybackDiagnosticsForTests(true, false);
            try
            {
                manager.ResetPlaybackDiagnosticsForTests();
                squash = manager.SquashAnimationTrack(top, bottom);
                Assert.IsTrue(squash.Succeeded);
                Assert.AreEqual(1, manager.CapturePlaybackDiagnosticsForTests().GlobalStrokeScans);
            }
            finally
            {
                manager.ConfigurePlaybackDiagnosticsForTests(false, false);
            }

            Color[] Colors(int frame)
            {
                var combined = manager.GetTimelineCanvas(0, frame);
                return SketchMemoryScript.m_Instance.GetMemoryList
                    .Where(s => s.Canvas == combined && s.IsGeometryEnabled).Select(s => s.m_Color).ToArray();
            }

            Assert.AreEqual(6, manager.GetTimelineLength());
            Assert.AreEqual(4, manager.Timeline[0].Frames.Count);
            CollectionAssert.AreEqual(new[] { Color.red, Color.green }, Colors(0));
            Assert.AreSame(manager.GetTimelineCanvas(0, 1), manager.GetTimelineCanvas(0, 2));
            CollectionAssert.AreEqual(new[] { Color.green }, Colors(2));
            CollectionAssert.AreEqual(new[] { Color.blue }, Colors(3));

            Assert.IsTrue(held.IsDeferredPaint);
            held.IsDeferredPaint = false;
            held.Recreate(canvas: top);
            manager.RestoreKeyFrameOperation(squash, (1, 0));
            Assert.AreEqual(1, manager.Timeline[0].Frames.Count);
            Assert.AreSame(bottom, manager.GetTimelineCanvas(0, 0));
            Assert.AreSame(last.Canvas, manager.GetTimelineCanvas(1, 3));
            manager.DiscardKeyFrameOperationUndoState(squash, false);
            yield return null;
        }

        private static Vector3 FirstVertex(Stroke stroke)
        {
            var subset = stroke.m_BatchSubset;
            var geometry = subset.m_ParentBatch.Geometry;
            geometry.EnsureGeometryResident();
            return stroke.Canvas.LocalPose * geometry.m_Vertices[subset.m_StartVertIndex];
        }

        [UnityTest]
        public IEnumerator SelectionPreservesWorldPaintAcrossDifferentlyPosedTracks()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureAnimationTracks(new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 1 } },
                new[] { true, true });
            var destination = manager.GetOrCreateContentCanvas(0, 0);
            var source = manager.GetOrCreateContentCanvas(1, 0);
            source.LocalPose = TrTransform.TRS(new Vector3(1, 2, 3), Quaternion.Euler(0, 45, 0), 1.5f);
            destination.LocalPose = TrTransform.TRS(Vector3.left, Quaternion.Euler(0, 0, 90), 0.5f);
            manager.SelectTimelineFrame(0, 0);
            var stroke = AddPaintStroke(source, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var vertex = FirstVertex(stroke);
            var point = source.LocalPose * stroke.m_ControlPoints[0].m_Pos;
            var width = source.LocalPose.scale * stroke.SizeInLocalSpace;

            var selection = SelectionManager.m_Instance;
            selection.SelectStrokes(new[] { stroke }, preserveTool: true);
            Assert.Less(Vector3.Distance(vertex, FirstVertex(stroke)), 0.001f);
            selection.DeselectStrokes(new[] { stroke }, destination);
            Assert.AreSame(destination, stroke.Canvas);
            Assert.Less(Vector3.Distance(vertex, FirstVertex(stroke)), 0.001f);
            Assert.Less(Vector3.Distance(point, destination.LocalPose * stroke.m_ControlPoints[0].m_Pos), 0.001f);
            Assert.AreEqual(width, destination.LocalPose.scale * stroke.SizeInLocalSpace, 0.0001f);
            yield return null;
        }

        [UnityTest]
        public IEnumerator DuplicateAndSquashPreserveWidgetPeersAndSharedStrokeMirror()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureAnimationTracks(new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 1 } },
                new[] { true, true });
            var source = manager.GetOrCreateContentCanvas(1, 0);
            manager.SelectTimelineFrame(1, 0);
            var mirror = new SymmetryMirror(Guid.NewGuid(), SymmetrySettingsSnapshot.FromCurrentSettings(source))
            { Canvas = source };
            var widgets = new SymmetryWidgetGroup(mirror);
            var prefab = WidgetManager.m_Instance.GetStencilPrefab(StencilType.Cube);
            foreach (int index in new[] { 0, 2 })
            {
                var create = new CreateWidgetCommand(prefab, TrTransform.identity, forceTransform: true);
                Assert.IsTrue(memory.PerformAndRecordCommand(create));
                create.Widget.SetSymmetryGroup(widgets, index);
            }
            var stroke = AddPerformanceStroke(manager, source, "Simple.tilt");
            memory.MemoryListAdd(stroke);
            stroke.JoinSymmetryGroup(new SymmetryStrokeGroup(mirror), 0);

            Assert.IsTrue(memory.PerformAndRecordCommand(new DuplicateFrameCommand()));
            var copy = manager.GetTimelineCanvas(1, 1);
            var peers = copy.GetComponentsInChildren<GrabWidget>(true);
            Assert.AreEqual(2, peers.Length);
            var group = peers[0].SymmetryPeerGroup;
            Assert.IsNotNull(group);
            Assert.AreNotSame(widgets, group);
            Assert.AreSame(group, peers[1].SymmetryPeerGroup);
            CollectionAssert.AreEquivalent(new[] { 0, 2 }, peers.Select(w => w.SymmetryPointerIndex));
            Assert.AreNotSame(mirror, group.Mirror);
            Assert.AreSame(copy, group.Mirror.Canvas);
            var original = memory.GetMemoryList.Single(s => s.Canvas == copy);
            Assert.AreSame(group.Mirror, original.SymmetryPeerGroup.Mirror);
            copy.LocalPose = TrTransform.TRS(new Vector3(1, 2, 3), Quaternion.Euler(0, 45, 0), 1.5f);
            Vector3 vertex = FirstVertex(original);
            Vector3 point = copy.LocalPose * original.m_ControlPoints[0].m_Pos;
            Vector3 widgetPosition = peers[0].transform.position;
            Assert.IsTrue(memory.PerformAndRecordCommand(new SquashLayerCommand(copy, manager.GetTimelineCanvas(0, 1))));
            var combined = manager.GetTimelineCanvas(0, 1);
            var combinedPeers = combined.GetComponentsInChildren<GrabWidget>(true);
            var combinedGroup = combinedPeers.First().SymmetryPeerGroup;
            Assert.AreNotSame(group, combinedGroup);
            Assert.AreSame(combined, combinedGroup.Mirror.Canvas);
            Assert.IsTrue(combinedPeers.All(w => w.SymmetryPeerGroup == combinedGroup));
            CollectionAssert.AreEquivalent(new[] { 0, 2 }, combinedPeers.Select(w => w.SymmetryPointerIndex));
            var merged = memory.GetMemoryList.Single(s => s.Canvas == combined);
            Assert.AreSame(combinedGroup.Mirror, merged.SymmetryPeerGroup.Mirror);
            Assert.Less(Vector3.Distance(vertex, FirstVertex(merged)), 0.001f);
            Assert.Less(Vector3.Distance(point, combined.LocalPose * merged.m_ControlPoints[0].m_Pos), 0.001f);
            var peer = combinedPeers.Single(w => w.SymmetryPointerIndex == peers[0].SymmetryPointerIndex);
            Assert.Less(Vector3.Distance(widgetPosition, peer.transform.position), 0.001f);
            Assert.AreSame(group, peers[0].SymmetryPeerGroup);
            memory.StepBack();
            Assert.AreSame(copy, manager.GetTimelineCanvas(1, 1));
            Assert.AreSame(group, peers[0].SymmetryPeerGroup);
            Assert.IsFalse(memory.PerformAndRecordCommand(new SquashLayerCommand(copy, copy)));
            Assert.IsTrue(memory.CanRedo());
            memory.StepForward();
            Assert.AreSame(combined, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(combinedGroup, combinedPeers[0].SymmetryPeerGroup);
            yield return null;
        }

        [UnityTest]
        public IEnumerator SquashCopiesInactiveSpotLightWithItsGizmo()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureAnimationTracks(new List<IReadOnlyList<int>> { new[] { 2 }, new[] { 1, 1 } },
                new[] { true, true });
            var source = manager.GetOrCreateContentCanvas(1, 1);
            manager.SelectTimelineFrame(1, 1);
            var widget = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.LightWidgetPrefab, source.transform);
            var light = new GameObject("Spot").AddComponent<Light>();
            light.transform.SetParent(widget.transform, false);
            light.type = LightType.Spot;
            light.color = Color.cyan;
            light.intensity = 2.5f;
            light.range = 17;
            light.spotAngle = 48;
            light.innerSpotAngle = 24;
            var gizmo = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.SceneLightGizmoPrefab, light.transform);
            gizmo.SetupLightGizmos(light);
            var serialized = new SerializedObject(widget);
            serialized.FindProperty("m_BoxCollider").objectReferenceValue = gizmo.ActiveMeshTransform.GetComponent<BoxCollider>();
            serialized.FindProperty("m_Mesh").objectReferenceValue = gizmo.ActiveMeshTransform;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            widget.Show(true, false);
            manager.SelectTimelineFrame(0, 0);
            Assert.IsFalse(light.gameObject.activeInHierarchy);

            var squash = new SquashLayerCommand(manager.GetTimelineCanvas(1, 0), manager.GetTimelineCanvas(0, 0));
            Assert.IsTrue(SketchMemoryScript.m_Instance.PerformAndRecordCommand(squash));
            var copy = manager.GetTimelineCanvas(0, 1).GetComponentsInChildren<LightWidget>(true).Single();
            var copiedLight = copy.GetComponentsInChildren<Light>(true).Single();
            Assert.AreNotSame(light, copiedLight);
            Assert.AreEqual(light.type, copiedLight.type);
            Assert.AreEqual(light.color, copiedLight.color);
            Assert.AreEqual(light.intensity, copiedLight.intensity);
            Assert.AreEqual(light.range, copiedLight.range);
            Assert.AreEqual(light.spotAngle, copiedLight.spotAngle);
            Assert.AreEqual(light.innerSpotAngle, copiedLight.innerSpotAngle);
            Assert.AreNotSame(gizmo, copy.GetComponentsInChildren<SceneLightGizmo>(true).Single());
            Assert.AreSame(gizmo, widget.GetComponentsInChildren<SceneLightGizmo>(true).Single());
            yield return null;
        }

        [UnityTest]
        public IEnumerator MoveFrameUndoRestoresTrailingBlankForAddFrameReplay()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            var source = manager.GetOrCreateContentCanvas(0, 0);
            manager.SelectTimelineFrame(0, 0);
            memory.MemoryListAdd(AddPerformanceStroke(manager, source, "Simple.tilt"));
            ApiMethods.AddAnimationFrame();
            Assert.AreEqual(2, manager.GetTimelineLength());
            manager.SelectTimelineFrame(0, 0);
            ApiMethods.MoveAnimationFrame(1);
            Assert.AreSame(source, manager.GetTimelineCanvas(0, 1));
            memory.StepBack();
            Assert.AreEqual(2, manager.GetTimelineLength());
            Assert.AreEqual(0, manager.FrameOn);
            Assert.AreSame(source, manager.GetTimelineCanvas(0, 0));
            Assert.IsFalse(manager.GetFrameFilled(0, 1));
            memory.StepBack();
            Assert.AreEqual(1, manager.GetTimelineLength());
            memory.StepForward();
            Assert.AreEqual(2, manager.GetTimelineLength());
            Assert.IsFalse(manager.GetFrameFilled(0, 1));
            memory.StepForward();
            Assert.AreEqual(1, manager.FrameOn);
            Assert.AreSame(source, manager.GetTimelineCanvas(0, 1));
            yield return null;
        }

        [UnityTest]
        public IEnumerator DeletingAHoldRestoresSelectedContentAndPlayheadOnUndo()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3 }, new[] { 3 } }, new[] { true, true });
            var drawing = manager.GetOrCreateContentCanvas(1, 1);
            var stroke = AddPaintStroke(drawing, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            manager.SelectTimelineFrame(1, 1);
            memory.PerformAndRecordCommand(new SelectCommand(new[] { stroke }, null, TrTransform.identity, initial: true));
            Assert.AreSame(App.Scene.SelectionCanvas, stroke.Canvas);
            ApiMethods.DeleteAnimationFrame();
            Assert.IsFalse(SelectionManager.m_Instance.HasSelection);
            Assert.AreSame(drawing, stroke.Canvas);
            Assert.IsEmpty(SketchWriter.EnumerateAdjustedSnapshots(new[] { stroke }));
            memory.StepBack();
            Assert.AreEqual(1, manager.FrameOn);
            Assert.AreSame(drawing, App.Scene.ActiveCanvas);
            Assert.AreSame(App.Scene.SelectionCanvas, stroke.Canvas);
            memory.StepForward();
            Assert.AreSame(drawing, stroke.Canvas);
            Assert.IsFalse(SelectionManager.m_Instance.HasSelection);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ResizeHoldRestoresTheEditedFrameAfterScrubbing()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3 }, new[] { 3 } }, new[] { true, true });
            var drawing = manager.GetOrCreateContentCanvas(1, 1);
            AddPaintStroke(drawing, new Guid(Quill.BRUSH_QUILL_CYLINDER));
            var lua = new MoonSharp.Interpreter.Script();
            LuaManager.Instance.RegisterApiClasses(lua);
            lua.DoString(@"
                Animation:SelectFrame(1, 1)
                assert(Animation.activeTrack == 1 and Animation.frame == 1)
                assert(Animation.frameCount == 3 and not Animation.playing)
                Animation:Extend()
            ");
            Assert.AreEqual(4, manager.GetFrameLength(1, 0));
            Assert.AreEqual(2, manager.FrameOn);
            memory.StepBack();
            Assert.AreEqual(1, manager.FrameOn);
            ApiMethods.SelectAnimationFrame(0, 0);
            memory.StepForward();
            Assert.AreSame(drawing, App.Scene.ActiveCanvas);
            Assert.AreEqual(2, manager.FrameOn);
            ApiMethods.ReduceAnimationFrame();
            Assert.AreEqual(3, manager.GetFrameLength(1, 0));
            memory.StepBack();
            Assert.AreEqual(2, manager.FrameOn);
            ApiMethods.SelectAnimationFrame(3, 0);
            memory.StepForward();
            Assert.AreSame(drawing, App.Scene.ActiveCanvas);
            Assert.AreEqual(1, manager.FrameOn);

            lua.DoString("Animation:SetHold(24)");
            Assert.AreEqual(24, manager.GetFrameLength(1, 0));
            Assert.AreEqual(1, manager.FrameOn);
            memory.StepBack();
            Assert.AreEqual(3, manager.GetFrameLength(1, 0));
            Assert.IsFalse(memory.PerformAndRecordCommand(new SetHoldDurationCommand(3)));
            Assert.IsFalse(memory.PerformAndRecordCommand(new SetHoldDurationCommand(0)));
            Assert.IsTrue(memory.CanRedo());
            ApiMethods.SelectAnimationFrame(0, 0);
            memory.StepForward();
            Assert.AreSame(drawing, App.Scene.ActiveCanvas);
            Assert.AreEqual(24, manager.GetFrameLength(1, 0));
            ApiMethods.SetAnimationHold(1);
            Assert.AreEqual(0, manager.FrameOn);
            Assert.AreEqual(1, manager.GetFrameLength(1, 0));
            yield return null;
        }

        [UnityTest]
        public IEnumerator DuplicateRedoPreservesEditedStrokeUntilHistoryIsDiscarded()
        {
            var manager = App.Scene.animationUI_manager;
            var memory = SketchMemoryScript.m_Instance;
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(new[] { (IReadOnlyList<int>)new[] { 3 } }, new[] { true });
            var original = manager.GetOrCreateContentCanvas(0, 0);
            var stroke = AddPerformanceStroke(manager, original, "Simple.tilt");
            memory.MemoryListAdd(stroke);
            ApiMethods.SelectAnimationFrame(1, 0);
            ApiMethods.DuplicateAnimationFrame();
            var copy = manager.GetTimelineCanvas(0, 3);
            var painted = memory.GetMemoryList.Single(s => s.Canvas == copy);
            memory.PerformAndRecordCommand(new RepaintStrokeCommand(painted, Color.blue, painted.m_BrushGuid, painted.m_BrushSize));
            memory.StepBack();
            memory.StepBack();
            Assert.AreEqual(1, manager.FrameOn);
            Assert.IsFalse(copy.gameObject.activeSelf);
            Assert.IsEmpty(SketchWriter.EnumerateAdjustedSnapshots(new[] { painted }));
            memory.StepForward();
            memory.StepForward();
            Assert.AreSame(copy, manager.GetTimelineCanvas(0, 3));
            Assert.AreSame(copy, painted.Canvas);
            Assert.AreEqual(Color.blue, painted.m_Color);
            memory.StepBack();
            memory.StepBack();
            memory.ClearRedo();
            Assert.IsNull(painted.m_NodeByTime.List);
            yield return null;
        }

        [UnityTest]
        public IEnumerator EmptyCanvasPromotionUndoAndSaveLeasePreserveCanvasLifetime()
        {
            Debug.Log($"{kLogPrefix} test=canvasLifetime state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new List<int> { 1, 2 } },
                new List<bool> { true });

            Assert.AreEqual(3, manager.GetTimelineLength());
            CanvasScript frameZeroEmpty = manager.GetTimelineCanvas(0, 0);
            CanvasScript authoringCanvas = manager.GetTimelineCanvas(0, 1);
            Assert.AreSame(frameZeroEmpty, authoringCanvas,
                "One track should share one transient empty authoring Canvas");
            Assert.AreEqual(1, manager.Timeline[0].Frames
                .Select(frame => frame.Canvas).Distinct().Count());

            manager.SelectTimelineFrame(0, 1);
            var widgetObject = new GameObject("Animation lifecycle test widget");
            widgetObject.transform.SetParent(authoringCanvas.transform, false);
            GrabWidget widget = widgetObject.AddComponent<GrabWidget>();
            manager.NotifyWidgetAdded(widget);
            Assert.IsFalse(manager.TryGetFrameDrawingForTests(authoringCanvas, out _),
                "Membership notifications must not attach an empty exposure");
            manager.CommitUnrecordedDrawingEdit(authoringCanvas);

            Assert.IsTrue(manager.GetFrameFilled(0, 1));
            Assert.AreSame(authoringCanvas, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(authoringCanvas, manager.GetTimelineCanvas(0, 2));
            Assert.AreNotSame(authoringCanvas, manager.GetTimelineCanvas(0, 0));
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                authoringCanvas, out FrameDrawing promotedDrawing));
            long revisionBeforeChange = promotedDrawing.ContentRevision;
            manager.NotifyDrawingContentChanged(authoringCanvas);
            Assert.AreEqual(revisionBeforeChange + 1, promotedDrawing.ContentRevision,
                "Canvas content notifications must update the logical drawing revision");

            AnimationUI_Manager.DeleteFrameOperation undoOperation =
                manager.RemoveKeyFrame(0, 1);
            Assert.IsTrue(undoOperation.Succeeded);
            Assert.IsFalse(authoringCanvas == null,
                "Undo history must retain the displaced drawing Canvas");
            manager.UndoDeleteFrameOperation(undoOperation);
            Assert.AreSame(authoringCanvas, manager.GetTimelineCanvas(0, 1));
            Assert.IsTrue(manager.GetFrameFilled(0, 1));

            IDisposable saveLease = manager.RetainTimelineDrawingsForSave();
            AnimationUI_Manager.DeleteFrameOperation disposeOperation =
                manager.RemoveKeyFrame(0, 1);
            Assert.IsTrue(disposeOperation.Succeeded);
            manager.DiscardDeleteFrameOperationUndoState(disposeOperation);
            yield return null;
            Assert.IsFalse(authoringCanvas == null,
                "An in-progress save must retain a displaced drawing Canvas");

            WidgetManager.m_Instance.UnregisterGrabWidget(widgetObject);
            UnityEngine.Object.Destroy(widgetObject);
            saveLease.Dispose();
            yield return null;
            Assert.IsTrue(authoringCanvas == null,
                "The Canvas should be destroyed after its final owner releases it");
            Debug.Log($"{kLogPrefix} test=canvasLifetime state=passed");
        }

        [UnityTest]
        public IEnumerator TimelineResetDestroysUndoRetainedDrawingGeometry()
        {
            const string logPrefix = "[OB_ANIM_REVIEW_1147]";
            Debug.Log($"{logPrefix} test=resetRetainedDrawing state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 1 } },
                new List<bool> { true });
            CanvasScript mainCanvas = App.Scene.MainCanvas;
            CanvasScript selectionCanvas = App.Scene.SelectionCanvas;
            CanvasScript drawingCanvas = manager.GetOrCreateContentCanvas(0, 1);
            Stroke stroke = AddPerformanceStroke(manager, drawingCanvas, "Simple.tilt");
            Batch batch = stroke.m_BatchSubset.m_ParentBatch;
            Mesh mesh = batch.GetComponent<MeshFilter>().sharedMesh;
            Assert.IsNotNull(mesh);
            Assert.Greater(mesh.vertexCount, 0);

            manager.SelectTimelineFrame(0, 1);
            AnimationUI_Manager.DeleteFrameOperation operation = manager.RemoveKeyFrame(0, 1);
            Assert.IsTrue(operation.Succeeded);
            Assert.IsFalse(manager.Timeline.SelectMany(track => track.Frames.SpanFrames)
                .Any(frame => frame.Canvas == drawingCanvas));
            Assert.IsFalse(App.Scene.AllCanvases.Contains(drawingCanvas));
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(drawingCanvas, out _),
                "Undo must retain the deleted drawing until the sketch is reset");
            yield return null;
            Assert.IsFalse(drawingCanvas == null);

            manager.StartTimeline();
            yield return null;
            Assert.IsTrue(drawingCanvas == null,
                "Sketch reset must destroy drawings retained only by undo history");
            Assert.IsTrue(batch == null);
            Assert.IsTrue(mesh == null, "Sketch reset must release the deleted drawing's mesh");
            Assert.IsFalse(mainCanvas == null);
            Assert.IsFalse(selectionCanvas == null);
            Debug.Log($"{logPrefix} test=resetRetainedDrawing state=passed");
        }

        [UnityTest]
        public IEnumerator FrameCoordinateConsumerMaterializesOnlyRequestedSpan()
        {
            Debug.Log($"{kLogPrefix} test=frameCoordinateConsumer state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new List<int> { 2, 3 } },
                new List<bool> { true });

            CanvasScript initialEmptyCanvas = manager.GetTimelineCanvas(0, 0);
            Assert.AreSame(initialEmptyCanvas, manager.GetTimelineCanvas(0, 4));

            CanvasScript importedContentCanvas = App.Scene.GetOrCreateLayer(0, 3);
            Assert.AreNotSame(initialEmptyCanvas, importedContentCanvas);
            Assert.AreSame(initialEmptyCanvas, manager.GetTimelineCanvas(0, 0));
            Assert.AreSame(initialEmptyCanvas, manager.GetTimelineCanvas(0, 1));
            Assert.AreSame(importedContentCanvas, manager.GetTimelineCanvas(0, 2));
            Assert.AreSame(importedContentCanvas, manager.GetTimelineCanvas(0, 3));
            Assert.AreSame(importedContentCanvas, manager.GetTimelineCanvas(0, 4));
            Assert.AreEqual((0, 2), manager.GetCanvasLocation(importedContentCanvas));

            var widgetObject = new GameObject("Animation coordinate consumer test widget");
            widgetObject.transform.SetParent(importedContentCanvas.transform, false);
            GrabWidget widget = widgetObject.AddComponent<GrabWidget>();
            manager.NotifyWidgetAdded(widget);
            Assert.IsTrue(manager.GetFrameFilled(0, 3));

            manager.GetSparseTimelineCounts(out int spanCount, out int emptySpanCount);
            Assert.AreEqual(2, spanCount);
            Assert.AreEqual(1, emptySpanCount);
            Assert.AreEqual(2, manager.Timeline[0].Frames
                .Select(frame => frame.Canvas).Distinct().Count());

            AnimationMetadata metadata = App.Scene.AnimationTracksSerialized();
            Assert.AreEqual(AnimationMetadata.CurrentVersion, metadata.Version);
            Assert.AreEqual(1, metadata.Tracks.Length);
            Assert.IsNull(metadata.Tracks[0].frameLengths);
            CollectionAssert.AreEqual(new[] { 2, 3 },
                metadata.Tracks[0].Spans.Select(span => span.Duration));

            WidgetManager.m_Instance.UnregisterGrabWidget(widgetObject);
            UnityEngine.Object.Destroy(widgetObject);
            yield return null;
            Debug.Log($"{kLogPrefix} test=frameCoordinateConsumer state=passed");
        }

        [UnityTest]
        public IEnumerator MaterializingCurrentSpanRebindsCanvasAndLayerProjection()
        {
            const string logPrefix = "[OB_ANIM_REVIEW_1147]";
            Debug.Log($"{logPrefix} test=materializeCurrentSpan state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            App.Scene.AddLayerNow();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 1 }, new[] { 1, 1 } },
                new List<bool> { true, true });

            manager.SelectTimelineFrame(0, 0);
            CanvasScript mainDrawing = manager.GetOrCreateContentCanvas(0, 0);
            Assert.AreSame(mainDrawing, App.Scene.ActiveCanvas);
            Assert.AreSame(mainDrawing, App.Scene.CurrentMainCanvas);

            CanvasScript layerDrawing = manager.GetOrCreateContentCanvas(1, 0);
            Assert.AreSame(mainDrawing, App.Scene.ActiveCanvas,
                "Materializing an inactive track must preserve the active track");
            CollectionAssert.AreEqual(new[] { layerDrawing }, App.Scene.m_LayerCanvases);

            var savedLayers = SketchApiWrapper.layers;
            CanvasScript futureLayerDrawing = manager.GetOrCreateContentCanvas(1, 1);
            Assert.AreSame(mainDrawing, App.Scene.ActiveCanvas);
            Assert.AreSame(mainDrawing, App.Scene.CurrentMainCanvas);
            CollectionAssert.AreEqual(new[] { layerDrawing }, App.Scene.m_LayerCanvases,
                "Materializing a future span must preserve the current layer projection");

            manager.SelectTimelineFrame(0, 1);
            CanvasScript futureMainDrawing = manager.GetOrCreateContentCanvas(0, 1);
            Assert.AreSame(futureMainDrawing, App.Scene.ActiveCanvas);
            Assert.AreSame(futureMainDrawing, App.Scene.CurrentMainCanvas);
            CollectionAssert.AreEqual(new[] { futureLayerDrawing }, App.Scene.m_LayerCanvases);
            Assert.AreEqual((0, 1), manager.GetCanvasLocation(App.Scene.ActiveCanvas));

            var memory = SketchMemoryScript.m_Instance;
            Assert.IsFalse(memory.PerformAndRecordCommand(new DeleteLayerCommand(0)));
            Assert.IsFalse(memory.PerformAndRecordCommand(new DeleteLayerCommand(mainDrawing)));
            Assert.IsFalse(memory.PerformAndRecordCommand(new DeleteLayerCommand(futureMainDrawing)));
            Assert.IsTrue(futureMainDrawing.gameObject.activeSelf);
            Assert.AreSame(futureMainDrawing, App.Scene.ActiveCanvas);

            var savedLayer = savedLayers[1];
            savedLayers.active = savedLayer;
            Assert.AreSame(futureLayerDrawing, App.Scene.ActiveCanvas);
            Assert.IsTrue(savedLayer.active);
            savedLayer.active = false;
            Assert.AreSame(futureMainDrawing, App.Scene.ActiveCanvas);
            Assert.AreEqual(1, manager.FrameOn);

            // Repeat with the layer track active and another empty span at the playhead.
            manager.StartTimeline();
            App.Scene.AddLayerNow();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 1 }, new[] { 1, 1 } },
                new List<bool> { true, true });
            manager.SelectTimelineFrame(1, 0);
            CanvasScript activeLayerDrawing = manager.GetOrCreateContentCanvas(1, 0);
            Assert.AreSame(activeLayerDrawing, App.Scene.ActiveCanvas);
            CollectionAssert.AreEqual(new[] { activeLayerDrawing }, App.Scene.m_LayerCanvases);
            Assert.AreSame(manager.GetTimelineCanvas(0, 0), App.Scene.CurrentMainCanvas);
            Assert.AreEqual((1, 0), manager.GetCanvasLocation(App.Scene.ActiveCanvas));
            yield return null;
            Debug.Log($"{logPrefix} test=materializeCurrentSpan state=passed");
        }

        [UnityTest]
        public IEnumerator DenseEmptyFallbackPreservesSparseAndPersistenceSemantics()
        {
            Debug.Log($"{kLogPrefix} test=denseEmptyFallback state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            var frameLengths = new List<IReadOnlyList<int>>
            {
                new List<int> { 2, 3 },
                new List<int> { 1, 4 }
            };
            var visibility = new List<bool> { true, false };

            manager.ConfigureEmptyCanvasSharingForTests(true);
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(frameLengths, visibility);
            AnimationMetadata sharedMetadata = App.Scene.AnimationTracksSerialized();
            manager.GetSparseTimelineCounts(
                out int sharedSpanCount, out int sharedEmptySpanCount);
            int sharedCanvasCount = manager.Timeline
                .SelectMany(track => track.Frames)
                .Select(frame => frame.Canvas)
                .Distinct()
                .Count();

            try
            {
                manager.ConfigureEmptyCanvasSharingForTests(false);
                manager.StartTimeline();
                manager.ConfigureLegacyAnimationTracks(frameLengths, visibility);
                AnimationMetadata denseMetadata = App.Scene.AnimationTracksSerialized();
                manager.GetSparseTimelineCounts(
                    out int denseSpanCount, out int denseEmptySpanCount);
                int denseCanvasCount = manager.Timeline
                    .SelectMany(track => track.Frames)
                    .Select(frame => frame.Canvas)
                    .Distinct()
                    .Count();

                Assert.AreEqual(2, sharedCanvasCount,
                    "Shared empty mode should retain one authoring Canvas per track");
                Assert.AreEqual(4, denseCanvasCount,
                    "Diagnostic fallback should materialize one Canvas per legacy key span");
                Assert.AreEqual(sharedSpanCount, denseSpanCount);
                Assert.AreEqual(sharedEmptySpanCount, denseEmptySpanCount);
                Assert.AreEqual(sharedMetadata.Tracks.Length, denseMetadata.Tracks.Length);
                for (int trackIndex = 0;
                    trackIndex < sharedMetadata.Tracks.Length; trackIndex++)
                {
                    CollectionAssert.AreEqual(
                        sharedMetadata.Tracks[trackIndex].Spans.Select(span => span.Duration),
                        denseMetadata.Tracks[trackIndex].Spans.Select(span => span.Duration));
                    Assert.AreEqual(
                        sharedMetadata.Tracks[trackIndex].Visible,
                        denseMetadata.Tracks[trackIndex].Visible);
                }
            }
            finally
            {
                manager.ConfigureEmptyCanvasSharingForTests(true);
            }

            yield return null;
            Debug.Log($"{kLogPrefix} test=denseEmptyFallback state=passed");
        }

        [UnityTest]
        public IEnumerator DifferentialAndLegacyPlaybackProduceEquivalentVisibleSets()
        {
            Debug.Log($"{kLogPrefix} test=playbackFallbackEquivalence state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>>
                {
                    new List<int> { 1, 1, 1 },
                    new List<int> { 1, 1, 1 }
                },
                new List<bool> { true, false });

            for (int trackIndex = 0; trackIndex < 2; trackIndex++)
            {
                for (int frameIndex = 0; frameIndex < 3; frameIndex++)
                {
                    manager.GetOrCreateContentCanvas(trackIndex, frameIndex);
                }
            }

            manager.ConfigurePlaybackDiagnosticsForTests(
                enabled: false, differential: false);
            manager.ApplyPlaybackFrameForTests(2);
            var legacyVisibleSets = new List<HashSet<CanvasScript>>();
            for (int frameIndex = 0; frameIndex < 3; frameIndex++)
            {
                manager.ApplyPlaybackFrameForTests(frameIndex);
                legacyVisibleSets.Add(CaptureActiveTimelineCanvases(manager));
            }

            manager.ConfigurePlaybackDiagnosticsForTests(
                enabled: false, differential: true);
            manager.SelectTimelineFrame(0, 0);
            var differentialVisibleSets = new List<HashSet<CanvasScript>>();
            for (int frameIndex = 0; frameIndex < 3; frameIndex++)
            {
                manager.ApplyPlaybackFrameForTests(frameIndex);
                differentialVisibleSets.Add(CaptureActiveTimelineCanvases(manager));
            }

            for (int frameIndex = 0; frameIndex < 3; frameIndex++)
            {
                CollectionAssert.AreEquivalent(
                    legacyVisibleSets[frameIndex], differentialVisibleSets[frameIndex],
                    $"Playback paths disagreed at frame {frameIndex}");
                Assert.AreEqual(1, differentialVisibleSets[frameIndex].Count,
                    $"Only the visible track drawing should be active at frame {frameIndex}");
                Assert.Contains(
                    manager.GetTimelineCanvas(0, frameIndex),
                    differentialVisibleSets[frameIndex].ToList());
                Assert.IsFalse(manager.GetTimelineCanvas(1, frameIndex).gameObject.activeSelf,
                    $"Hidden track drawing became active at frame {frameIndex}");
            }

            yield return null;
            Debug.Log($"{kLogPrefix} test=playbackFallbackEquivalence state=passed");
        }

        [UnityTest]
        public IEnumerator MissingDrawingIndexRecoversFromFrameAdapterOnce()
        {
            Debug.Log($"{kLogPrefix} test=indexRecovery state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
                new List<bool> { true });
            CanvasScript drawingCanvas = manager.GetOrCreateContentCanvas(0, 1);
            Assert.AreEqual((0, 1), manager.GetCanvasLocation(drawingCanvas));

            Assert.IsTrue(manager.RemoveDrawingCanvasIndexForTests(drawingCanvas));

            manager.ConfigurePlaybackDiagnosticsForTests(
                enabled: true, differential: true);
            manager.ResetPlaybackDiagnosticsForTests();
            Assert.AreEqual((0, 1), manager.GetCanvasLocation(drawingCanvas));
            AnimationPerformanceStats.CounterSnapshot recoveryCounters =
                manager.CapturePlaybackDiagnosticsForTests();
            Assert.Greater(recoveryCounters.LocationCellsVisited, 0,
                "A missing index entry should use the development compatibility scan");

            manager.ResetPlaybackDiagnosticsForTests();
            Assert.AreEqual((0, 1), manager.GetCanvasLocation(drawingCanvas));
            AnimationPerformanceStats.CounterSnapshot indexedCounters =
                manager.CapturePlaybackDiagnosticsForTests();
            Assert.AreEqual(0, indexedCounters.LocationCellsVisited,
                "The repaired index should make the next query constant-time");
            manager.ConfigurePlaybackDiagnosticsForTests(
                enabled: false, differential: true);

            yield return null;
            Debug.Log($"{kLogPrefix} test=indexRecovery state=passed");
        }

        [UnityTest]
        public IEnumerator LongHeldTimelineUsesSparseSpansAndDifferentialTraversal()
        {
            const int trackCount = 8;
            const int frameCount = 10000;
            const int transitionCount = 9;
            Debug.Log($"{kLogPrefix} test=longHeldPerformance state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();

            var frameLengths = new List<IReadOnlyList<int>>(trackCount);
            var visibility = new List<bool>(trackCount);
            for (int trackIndex = 0; trackIndex < trackCount; trackIndex++)
            {
                frameLengths.Add(new List<int> { frameCount });
                visibility.Add(true);
            }
            manager.ConfigureLegacyAnimationTracks(frameLengths, visibility);
            yield return null;

            manager.GetSparseTimelineCounts(out int spanCount, out int emptySpanCount);
            int uniqueTimelineCanvases = manager.Timeline
                .SelectMany(track => track.Frames)
                .Select(frame => frame.Canvas)
                .Where(canvas => canvas != null)
                .Distinct()
                .Count();
            Assert.AreEqual(trackCount * frameCount,
                manager.Timeline.Sum(track => track.Frames.Count));
            Assert.AreEqual(trackCount, spanCount,
                "Each long held track should normalize to one sparse span");
            Assert.AreEqual(trackCount, emptySpanCount);
            Assert.AreEqual(trackCount, uniqueTimelineCanvases,
                "Empty Canvas count must scale with tracks, not timeline cells");

            PlaybackMeasurement legacy = MeasurePlaybackTransitions(
                manager, differential: false, transitionCount: transitionCount);
            PlaybackMeasurement differential = MeasurePlaybackTransitions(
                manager, differential: true, transitionCount: transitionCount);

            long expectedLegacyVisits =
                (long)(frameCount - 1) * trackCount * transitionCount;
            Assert.AreEqual(expectedLegacyVisits, legacy.Counters.HideFrameVisits);
            Assert.AreEqual(0, differential.Counters.HideFrameVisits,
                "Differential playback must not traverse hidden timeline cells");
            Assert.AreEqual(transitionCount, differential.Counters.FocusFrameCalls);
            Assert.AreEqual(0, differential.Counters.CanvasVisibilityRequests,
                "Held drawings must not be deactivated and reactivated");
            Assert.AreEqual(0, differential.Counters.TimelineResets,
                "Ordinary playback must not rebuild timeline structure");
            Assert.AreEqual(0, differential.Counters.LayerEvents,
                "Ordinary playback must not broadcast structural layer events");
            Assert.AreEqual(0, differential.Counters.GlobalStrokeScans,
                "Ordinary playback must not scan the global stroke list");

            Debug.Log(
                $"{kLogPrefix} test=longHeldPerformance state=passed tracks={trackCount} " +
                $"frames={frameCount} cells={trackCount * frameCount} spans={spanCount} " +
                $"uniqueTimelineCanvases={uniqueTimelineCanvases} transitions={transitionCount} " +
                $"legacyHideVisits={legacy.Counters.HideFrameVisits} " +
                $"differentialHideVisits={differential.Counters.HideFrameVisits} " +
                $"legacyMedianMs={legacy.MedianMilliseconds:F3} " +
                $"legacyWorstMs={legacy.WorstMilliseconds:F3} " +
                $"differentialMedianMs={differential.MedianMilliseconds:F3} " +
                $"differentialWorstMs={differential.WorstMilliseconds:F3}");
        }

        [UnityTest]
        public IEnumerator TimelineWidgetPoolDoesNotGrowWithTimelineDuration()
        {
            const int trackCount = 8;
            Debug.Log($"{kLogPrefix} test=boundedTimelineWidgets state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigurePlaybackDiagnosticsForTests(enabled: true, differential: true);

            ConfigureHeldTracks(manager, trackCount, frameCount: 100);
            manager.ResetTimeline();
            yield return null;
            int shortNotches = manager.frameNotchesWidget.transform.childCount;
            int shortFrameButtons = manager.trackNodesWidget.Sum(
                trackNodes => trackNodes.transform.childCount);

            ConfigureHeldTracks(manager, trackCount, frameCount: 10000);
            manager.ResetPlaybackDiagnosticsForTests();
            manager.ResetTimeline();
            yield return null;
            int longNotches = manager.frameNotchesWidget.transform.childCount;
            int longFrameButtons = manager.trackNodesWidget.Sum(
                trackNodes => trackNodes.transform.childCount);
            AnimationPerformanceStats.CounterSnapshot counters =
                manager.CapturePlaybackDiagnosticsForTests();

            Assert.AreEqual(10000, manager.GetTimelineLength(),
                "The long-duration fixture must remain configured during verification");
            Assert.Greater(shortNotches, 0,
                "The test must observe an instantiated timeline-notch pool");
            Assert.Greater(shortFrameButtons, 0,
                "The test must observe instantiated frame-button pools");
            Assert.AreEqual(shortNotches, longNotches,
                "Timeline notch allocation must be bounded by the visible frame pool");
            Assert.AreEqual(shortFrameButtons, longFrameButtons,
                "Frame-button allocation must be bounded by visible tracks and frames");
            Assert.AreEqual(0, counters.GlobalStrokeScans,
                "A duration-only structural refresh must use the occupancy index");
            Debug.Log(
                $"{kLogPrefix} test=boundedTimelineWidgets state=passed " +
                $"tracks={trackCount} shortFrames=100 longFrames=10000 " +
                $"notches={longNotches} frameButtons={longFrameButtons}");
        }

        [UnityTest]
        public IEnumerator PureBrushPlaybackProxyFallsBackPerDrawingAndRestoresCanvasRendering()
        {
            const string proxyLogPrefix = "[OB_ANIM_P4_PROXY]";
            Debug.Log($"{proxyLogPrefix} test=mixedPlayback state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 1 } },
                new List<bool> { true });
            CanvasScript drawingCanvas = manager.GetOrCreateContentCanvas(0, 1);
            Stroke stroke = LoadFirstPerformanceStroke("Simple.tilt");
            drawingCanvas.gameObject.SetActive(false);
            BatchSubset subset = TestBrush.CreateSubsetFromStroke(drawingCanvas, stroke);
            Assert.IsNotNull(subset);
            stroke.m_Type = Stroke.Type.BatchedBrushStroke;
            stroke.m_BatchSubset = subset;
            subset.m_Stroke = stroke;
            int expectedVertexCount = subset.m_ParentBatch.Geometry.NumVerts;
            int[] expectedIndices = subset.m_ParentBatch.Geometry.m_Tris.ToArray();
            manager.NotifyStrokeAdded(stroke);

            manager.ConfigureDrawingRenderProxiesForTests(enabled: true);
            manager.ApplyPlaybackFrameForTests(1);
            Assert.IsFalse(drawingCanvas.gameObject.activeSelf,
                "An eligible playback drawing should render through its track proxy");
            Assert.AreEqual(1, manager.GetVisibleDrawingRenderProxyCountForTests());
            Assert.IsTrue(manager.TryGetDrawingRenderProxyForTests(
                manager.Timeline[0].Id, out CanvasBatchRenderProxy proxy));
            Assert.AreEqual(
                FrameDrawingRenderMetrics.CaptureBatches(drawingCanvas), proxy.Metrics);
            Mesh sourceMesh = subset.m_ParentBatch.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(expectedVertexCount, sourceMesh.vertexCount,
                "Proxy synchronization must upload pending geometry on an inactive canvas");
            CollectionAssert.AreEqual(expectedIndices, sourceMesh.triangles);
            Assert.IsTrue(proxy.Root.GetComponentsInChildren<MeshFilter>(true)
                .Any(filter => filter.sharedMesh == sourceMesh));
            var initialWork = manager.GetDrawingRenderProxyWorkCountsForTests();
            manager.ApplyPlaybackFrameForTests(1);
            manager.ApplyPlaybackFrameForTests(1);
            Assert.AreEqual(initialWork, manager.GetDrawingRenderProxyWorkCountsForTests(),
                "An unchanged held frame must not reclassify or rebuild its drawing proxy");

            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
            Assert.IsTrue(drawingCanvas.gameObject.activeSelf,
                "Disabling proxies must immediately restore Canvas rendering");
            Assert.AreEqual(0, manager.GetVisibleDrawingRenderProxyCountForTests());

            var widgetObject = new GameObject("Proxy fallback widget");
            widgetObject.transform.SetParent(drawingCanvas.transform, false);
            GrabWidget widget = widgetObject.AddComponent<GrabWidget>();
            manager.NotifyWidgetAdded(widget);
            manager.ConfigureDrawingRenderProxiesForTests(enabled: true);
            manager.ApplyPlaybackFrameForTests(1);
            Assert.IsTrue(drawingCanvas.gameObject.activeSelf,
                "Widget-bearing drawings must remain on the Canvas path");
            Assert.AreEqual(0, manager.GetVisibleDrawingRenderProxyCountForTests());
            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);

            yield return null;
            Debug.Log(
                $"{proxyLogPrefix} test=mixedPlayback state=passed " +
                $"batches={proxy.Metrics.Batches} meshes={proxy.Metrics.Meshes}");
        }

        [UnityTest]
        public IEnumerator ProxyDrawingSelectionAndUndoRoundTripThroughAuthoringCanvas()
        {
            const string authoringLogPrefix = "[OB_ANIM_P4_AUTHORING]";
            Debug.Log($"{authoringLogPrefix} test=authoringHandoff state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 1, 1 } },
                new List<bool> { true });
            CanvasScript drawingCanvas = manager.GetOrCreateContentCanvas(0, 1);
            Stroke stroke = LoadFirstPerformanceStroke("Simple.tilt");
            BatchSubset subset = TestBrush.CreateSubsetFromStroke(drawingCanvas, stroke);
            Assert.IsNotNull(subset);
            stroke.m_Type = Stroke.Type.BatchedBrushStroke;
            stroke.m_BatchSubset = subset;
            subset.m_Stroke = stroke;
            drawingCanvas.BatchManager.FlushMeshUpdates();
            manager.NotifyStrokeAdded(stroke);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                drawingCanvas, out FrameDrawing drawing));
            AnimationDrawingId drawingId = drawing.Id;

            manager.ConfigureDrawingRenderProxiesForTests(enabled: true);
            manager.ApplyPlaybackFrameForTests(1);
            Assert.IsFalse(drawingCanvas.gameObject.activeSelf);

            manager.SelectTimelineFrame(0, 1);
            Assert.IsTrue(drawingCanvas.gameObject.activeSelf,
                "Selecting a proxy drawing must restore its authoring Canvas");
            Assert.AreSame(drawingCanvas, App.Scene.ActiveCanvas);
            Assert.AreEqual(0, manager.GetVisibleDrawingRenderProxyCountForTests());
            Assert.IsTrue(manager.TryGetAuthoringDrawingStateForTests(
                out AnimationDrawingId authoringId, out bool initiallyDirty));
            Assert.AreEqual(drawingId, authoringId);
            Assert.IsFalse(initiallyDirty);

            SelectionManager.m_Instance.SelectStrokes(new[] { stroke }, preserveTool: true);
            Assert.AreSame(App.Scene.SelectionCanvas, stroke.Canvas);
            Assert.AreSame(drawingCanvas, stroke.m_PreviousCanvas);
            SelectionManager.m_Instance.DeselectStrokes(new[] { stroke }, drawingCanvas);
            Assert.AreSame(drawingCanvas, stroke.Canvas);
            Assert.AreSame(stroke, stroke.m_BatchSubset.m_Stroke,
                "Selection handoff must preserve stroke identity");
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                drawingCanvas, out FrameDrawing drawingAfterSelection));
            Assert.AreSame(drawing, drawingAfterSelection);

            manager.StartAnimation();
            manager.ApplyPlaybackFrameForTests(1);
            Assert.IsFalse(drawingCanvas.gameObject.activeSelf,
                "Committed selection changes should return to proxy playback");
            manager.StopAnimation();
            Assert.IsTrue(drawingCanvas.gameObject.activeSelf);
            Assert.IsTrue(manager.TryGetAuthoringDrawingStateForTests(
                out authoringId, out initiallyDirty),
                "Stopping playback must bind the active drawing for authoring");
            Assert.AreEqual(drawingId, authoringId);
            Assert.IsFalse(initiallyDirty);

            SketchMemoryScript memory = SketchMemoryScript.m_Instance;
            memory.MemoryListAdd(stroke);
            memory.SetLastOperationStackCount();
            SketchGroupTag originalGroup = stroke.Group;
            var groupCommand = new GroupStrokesAndWidgetsCommand(
                new[] { stroke }, Array.Empty<GrabWidget>(), targetGroup: null);
            memory.PerformAndRecordCommand(groupCommand);
            SketchGroupTag editedGroup = stroke.Group;
            Assert.AreNotEqual(originalGroup, editedGroup);
            Assert.IsTrue(memory.IsMemoryDirty(),
                "A grouped drawing must retain the app's unsaved-dirty state");
            Assert.IsTrue(manager.TryGetAuthoringDrawingStateForTests(
                out authoringId, out bool authoringDirty),
                "The grouped drawing must remain the bound authoring drawing");
            Assert.AreEqual(drawingId, authoringId);
            Assert.IsTrue(authoringDirty,
                "A save-affecting command must dirty the bound authoring revision");

            memory.StepBack();
            Assert.AreEqual(originalGroup, stroke.Group);
            Assert.IsFalse(memory.IsMemoryDirty());
            Assert.AreSame(drawing, drawingAfterSelection);
            memory.StepForward();
            Assert.AreEqual(editedGroup, stroke.Group);
            Assert.IsTrue(memory.IsMemoryDirty(),
                "Redo must restore the app's unsaved-dirty state");

            Color originalColor = stroke.m_Color;
            Color repaintedColor = new Color(
                1f - originalColor.r, 1f - originalColor.g, 1f - originalColor.b,
                originalColor.a);
            memory.PerformAndRecordCommand(new RepaintStrokeCommand(
                stroke, repaintedColor, stroke.m_BrushGuid, stroke.m_BrushSize));
            Assert.AreSame(drawingCanvas, stroke.Canvas);
            Assert.AreSame(stroke, stroke.m_BatchSubset.m_Stroke);
            memory.StepBack();
            Assert.AreEqual(originalColor, stroke.m_Color);
            memory.StepForward();

            memory.PerformAndRecordCommand(new DeleteStrokeCommand(stroke));
            Assert.IsFalse(stroke.IsGeometryEnabled);
            memory.StepBack();
            Assert.IsTrue(stroke.IsGeometryEnabled);
            memory.StepForward();
            Assert.IsFalse(stroke.IsGeometryEnabled);
            memory.StepBack();
            Assert.IsTrue(stroke.IsGeometryEnabled,
                "Undoing delete must leave the edited stroke available for playback");

            int strokeCountBeforeDuplicate = SketchMemoryScript.AllStrokesCount();
            Stroke duplicate = memory.DuplicateStroke(stroke, drawingCanvas, transform: null);
            memory.PerformAndRecordCommand(new BrushStrokeCommand(duplicate));
            Assert.AreEqual(strokeCountBeforeDuplicate + 1,
                SketchMemoryScript.AllStrokesCount());
            Assert.AreNotSame(stroke, duplicate);
            Assert.AreSame(drawingCanvas, duplicate.Canvas);
            memory.StepBack();
            Assert.IsFalse(duplicate.IsGeometryEnabled);
            memory.StepForward();
            Assert.IsTrue(duplicate.IsGeometryEnabled);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                drawingCanvas, out FrameDrawing drawingAfterEdits));
            Assert.AreSame(drawing, drawingAfterEdits);

            manager.StartAnimation();
            manager.ApplyPlaybackFrameForTests(1);
            Assert.IsTrue(manager.TryGetDrawingRenderProxyForTests(
                manager.Timeline[0].Id, out CanvasBatchRenderProxy proxy),
                "The committed drawing must retain its reusable track proxy");
            Assert.AreEqual(drawing.ContentRevision, proxy.SourceRevision,
                "Proxy playback must synchronize the committed authoring revision");
            Assert.AreEqual(drawingId, proxy.DrawingId);
            manager.StopAnimation();
            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);

            yield return null;
            Debug.Log(
                $"{authoringLogPrefix} test=authoringHandoff state=passed " +
                $"drawing={drawingId.Value} revision={drawing.ContentRevision}");
        }

        [UnityTest]
        public IEnumerator ProxyDrawingFollowsAnimatedPathCanvasTransform()
        {
            const string transformLogPrefix = "[OB_ANIM_P4_TRANSFORM]";
            Debug.Log($"{transformLogPrefix} test=animatedPath state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 3 } },
                new List<bool> { true });
            CanvasScript drawingCanvas = manager.GetOrCreateContentCanvas(0, 0);
            Stroke stroke = LoadFirstPerformanceStroke("Simple.tilt");
            BatchSubset subset = TestBrush.CreateSubsetFromStroke(drawingCanvas, stroke);
            Assert.IsNotNull(subset);
            stroke.m_Type = Stroke.Type.BatchedBrushStroke;
            stroke.m_BatchSubset = subset;
            subset.m_Stroke = stroke;
            drawingCanvas.BatchManager.FlushMeshUpdates();
            manager.NotifyStrokeAdded(stroke);
            manager.SelectTimelineFrame(0, 0);

            var frames = new List<FlyPathRecorder.RecordedFrame>
            {
                new(Vector3.zero, Quaternion.identity, 0f, 1f),
                new(new Vector3(3f, 1f, -2f), Quaternion.Euler(0f, 45f, 0f), 1f, 1f),
            };
            var createPath = new CreateCameraPathFromFramesCommand(frames);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(createPath);
            Assert.IsNotNull(createPath.Widget);
            manager.AddAnimationPath(createPath.Widget, 0, 0);
            var motion = AnimationApiWrapper.path;
            Assert.AreSame(createPath.Widget, motion._CameraPathWidget);
            Assert.IsTrue(motion.isAnimationPath);
            var sampleTime = new PathT(0.25f);
            var sampleBefore = createPath.Widget.Path.GetPosition(sampleTime);
            var drawingPose = drawingCanvas.LocalPose;
            try
            {
                drawingCanvas.LocalPose = TrTransform.TRS(
                    drawingPose.translation, drawingPose.rotation, drawingPose.scale * 2);
                Assert.Less(Vector3.Distance(sampleBefore, createPath.Widget.Path.GetPosition(sampleTime)), 0.0001f,
                    "Scaling the active drawing should not bend its independent motion path.");
                var snapshot = createPath.Widget.CopyForCanvas(drawingCanvas);
                var firstKnot = createPath.Widget.Path.PositionKnots[0];
                Assert.AreEqual(firstKnot.TangentMagnitude * createPath.Widget.Canvas.Pose.scale,
                    snapshot.PathKnots[0].TangentMagnitude * drawingCanvas.Pose.scale, 0.0001f);
            }
            finally
            {
                drawingCanvas.LocalPose = drawingPose;
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => motion.AsPath(0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => motion.AsPath(float.Epsilon));
            Assert.Greater(motion.AsPath(0.25f).count, 0);
            Assert.AreEqual(-1, motion.index);
            CollectionAssert.DoesNotContain(SketchApiWrapper.cameraPaths._CameraPaths, createPath.Widget);
            var copy = motion.Duplicate();
            Assert.IsFalse(copy.isAnimationPath);
            var cameras = SketchApiWrapper.cameraPaths;
            cameras.active = copy;
            Assert.IsTrue(copy.active);
            cameras.active = null;
            Assert.IsNull(cameras.active);
            Assert.IsFalse(copy.active);
            cameras.PreviewActivePath(true);
            Assert.IsFalse(WidgetManager.m_Instance.FollowingPath);
            cameras.active = copy;
            Assert.AreNotSame(motion.positionKnots[0]._Knot, copy.positionKnots[0]._Knot);
            manager.SelectTimelineFrame(0, 1);
            WidgetManager.m_Instance.CameraPathsVisible = false;
            AnimationApiWrapper.SetPath(copy);
            var replacement = AnimationApiWrapper.path;
            Assert.IsTrue(replacement.isAnimationPath);
            var times = new[] { 0, 1, 4 };
            replacement.motionTimes = times;
            times[1] = 3;
            Assert.AreEqual(1, replacement.motionTimes[1]);
            Assert.Throws<MoonSharp.Interpreter.ScriptRuntimeException>(() =>
                replacement.motionTimes = new[] { 0, 2, 2 });
            replacement.motionEasing = new[] { "hold", "Linear" };
            CollectionAssert.AreEqual(new[] { "Hold", "Linear" }, replacement.motionEasing);
            Assert.Throws<MoonSharp.Interpreter.ScriptRuntimeException>(() =>
                replacement.motionEasing = new[] { "Linear" });
            SketchMemoryScript.m_Instance.StepBack();
            Assert.IsEmpty(replacement.motionEasing);
            Assert.AreEqual(1, replacement.motionTimes[1]);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.IsEmpty(replacement.motionTimes);
            Assert.IsTrue(copy.active);
            Assert.AreNotSame(copy.positionKnots[0]._Knot, replacement.positionKnots[0]._Knot);
            Assert.AreNotSame(createPath.Widget, replacement._CameraPathWidget);
            Assert.AreSame(replacement._CameraPathWidget, manager.Timeline[0].Frames[0].AnimatedPath);
            Assert.AreSame(replacement._CameraPathWidget, manager.Timeline[0].Frames[2].AnimatedPath);
            Assert.GreaterOrEqual(copy.index, 0);
            AnimationApiWrapper.ClearPath();
            Assert.IsNull(AnimationApiWrapper.path);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreSame(replacement._CameraPathWidget, AnimationApiWrapper.path._CameraPathWidget);
            Assert.IsTrue(replacement._CameraPathWidget.Path.AllKnots.All(k => !k.gameObject.activeSelf));
            SketchMemoryScript.m_Instance.StepBack();
            Assert.IsTrue(createPath.Widget.Path.AllKnots.All(k => !k.gameObject.activeSelf));
            var toolPath = manager.CreateAnimationPath();
            Assert.AreSame(toolPath, manager.Timeline[0].Frames[0].AnimatedPath);
            Assert.IsFalse(createPath.Widget.gameObject.activeSelf);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            Assert.IsFalse(toolPath.gameObject.activeSelf);
            SketchMemoryScript.m_Instance.StepForward();
            Assert.AreSame(toolPath, AnimationApiWrapper.path._CameraPathWidget);
            SketchMemoryScript.m_Instance.StepBack();
            manager.SelectTimelineFrame(0, 0);
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(-1, copy.index);
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            AnimationApiWrapper.Duplicate();
            var duplicateMotion = AnimationApiWrapper.path;
            Assert.AreEqual(3, manager.FrameOn);
            Assert.AreNotSame(createPath.Widget, duplicateMotion._CameraPathWidget);
            Assert.AreNotSame(motion.positionKnots[0]._Knot, duplicateMotion.positionKnots[0]._Knot);
            Assert.AreSame(duplicateMotion._CameraPathWidget, manager.Timeline[0].Frames[5].AnimatedPath);
            WidgetManager.m_Instance.CameraPathsVisible = true;
            Assert.IsFalse(createPath.Widget.Path.KnotsActive);
            Assert.IsTrue(duplicateMotion._CameraPathWidget.Path.KnotsActive);
            manager.SelectTimelineFrame(0, 0);
            Assert.IsTrue(createPath.Widget.Path.KnotsActive);
            Assert.IsFalse(duplicateMotion._CameraPathWidget.Path.KnotsActive);
            manager.SelectTimelineFrame(0, 3);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            Assert.IsFalse(duplicateMotion._CameraPathWidget.gameObject.activeSelf);
            SketchMemoryScript.m_Instance.StepForward();
            Assert.AreSame(duplicateMotion._CameraPathWidget, AnimationApiWrapper.path._CameraPathWidget);
            SketchMemoryScript.m_Instance.StepBack();
            int knotsBefore = motion.knots.count;
            int speedIndex = motion.InsertSpeedAtTime(0.5f, 1.5f);
            Assert.AreEqual(1.5f, motion.knots[speedIndex].speed, 0.001f);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(knotsBefore, motion.knots.count);
            int fovIndex = motion.InsertFovAtTime(0.5f, 45f);
            Assert.AreEqual(45f, motion.knots[fovIndex].fov, 0.001f);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(knotsBefore, motion.knots.count);
            var originalPathPose = motion.transform;
            var endKnot = motion.positionKnots.last;
            var startKnot = motion.positionKnots[0];
            var relativeEnd = endKnot.position - startKnot.position;
            float tangent = startKnot.tangent;
            motion.scale = originalPathPose.scale * 2;
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            Assert.Less(Vector3.Distance(relativeEnd * 2, endKnot.position - startKnot.position), 0.0001f);
            Assert.AreEqual(tangent * 2, startKnot.tangent, 0.0001f);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.Less(Vector3.Distance(relativeEnd, endKnot.position - startKnot.position), 0.0001f);
            Assert.AreEqual(tangent, startKnot.tangent, 0.0001f);
            var luaKnot = motion.positionKnots[0];
            var start = luaKnot.position;
            bool pathsVisible = WidgetManager.m_Instance.CameraPathsVisible;
            luaKnot.position = start + Vector3.up;
            Assert.Less(Vector3.Distance(start + Vector3.up, luaKnot.position), 0.0001f);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.Less(Vector3.Distance(start, luaKnot.position), 0.0001f);
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            Assert.AreEqual(pathsVisible, WidgetManager.m_Instance.CameraPathsVisible);

            manager.ConfigureDrawingRenderProxiesForTests(enabled: true);
            manager.ApplyPlaybackFrameForTests(0);
            manager.UpdateLayerTransforms();
            manager.SynchronizePlaybackProxyTransformsForTests();
            Assert.IsTrue(manager.TryGetDrawingRenderProxyForTests(
                manager.Timeline[0].Id, out CanvasBatchRenderProxy proxy));
            Assert.AreEqual(1, manager.GetVisibleDrawingRenderProxyCountForTests(),
                "A supported animated path should remain proxy-rendered");
            AssertTransformsMatch(drawingCanvas.transform, proxy.Root.transform);
            Vector3 startPosition = proxy.Root.transform.position;

            manager.ApplyPlaybackFrameForTests(2);
            manager.UpdateLayerTransforms();
            manager.SynchronizePlaybackProxyTransformsForTests();
            AssertTransformsMatch(drawingCanvas.transform, proxy.Root.transform);
            Assert.AreSame(createPath.Widget, AnimationApiWrapper.path._CameraPathWidget);
            Assert.Greater(Vector3.Distance(startPosition, proxy.Root.transform.position), 0.1f,
                "The proxy must follow path motion within a held drawing span");
            Assert.AreEqual(1, manager.GetVisibleDrawingRenderProxyCountForTests());

            manager.StopAnimation();
            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
            var movingPose = drawingCanvas.LocalPose;
            var basePose = manager.GetCanvasBasePose(drawingCanvas);
            var memory = SketchMemoryScript.m_Instance;
            var path = createPath.Widget.Path;
            int last = path.NumPositionKnots - 1;
            var knot = path.PositionKnots[last];
            var descriptor = new KnotDescriptor();
            descriptor.Set(knot, CameraPathKnot.kDefaultControl, last, null);
            var end = TrTransform.FromTransform(knot.transform);
            end.translation += Vector3.up;
            memory.PerformAndRecordCommand(new MovePositionKnotCommand(path, descriptor, end, final: true));
            yield return null;
            Assert.Greater(Vector3.Distance(movingPose.translation, drawingCanvas.LocalPose.translation), 0.01f);
            memory.StepBack();
            yield return null;
            Assert.IsTrue(TrTransform.Approximately(movingPose, drawingCanvas.LocalPose));
            memory.PerformAndRecordCommand(new HideWidgetCommand(createPath.Widget));
            Assert.IsTrue(TrTransform.Approximately(basePose, drawingCanvas.LocalPose));
            memory.StepBack();
            Assert.IsTrue(TrTransform.Approximately(movingPose, drawingCanvas.LocalPose),
                "Undo should restore the current path pose without a scrub.");
            var removal = manager.RemoveKeyFrame(0, 0);
            Assert.IsFalse(createPath.Widget.gameObject.activeSelf);
            WidgetManager.m_Instance.CameraPathsVisible = false;
            manager.UndoDeleteFrameOperation(removal);
            Assert.AreSame(createPath.Widget, manager.Timeline[0].Frames[0].AnimatedPath);
            Assert.IsTrue(createPath.Widget.gameObject.activeSelf);
            Assert.IsTrue(createPath.Widget.Path.AllKnots.All(k => !k.gameObject.activeSelf));
            yield return null;
            Debug.Log(
                $"{transformLogPrefix} test=animatedPath state=passed " +
                $"distance={Vector3.Distance(startPosition, drawingCanvas.transform.position):F3}");
        }

        [UnityTest]
        public IEnumerator MixedProxyAndWidgetCanvasDrawingsPreserveOwnershipAndRendererOrder()
        {
            const string contentLogPrefix = "[OB_ANIM_P4_CONTENT]";
            Debug.Log($"{contentLogPrefix} test=mixedContent state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            App.Scene.AddLayerNow();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 2 }, new[] { 2 } },
                new List<bool> { true, true });
            CanvasScript proxyCanvas = manager.GetOrCreateContentCanvas(0, 0);
            CanvasScript widgetCanvas = manager.GetOrCreateContentCanvas(1, 0);
            Stroke proxyStroke = AddPerformanceStroke(manager, proxyCanvas, "Simple.tilt");
            Stroke widgetStroke = AddPerformanceStroke(manager, widgetCanvas, "Simple.tilt");
            MeshRenderer proxySourceRenderer =
                proxyStroke.m_BatchSubset.m_ParentBatch.GetComponent<MeshRenderer>();
            MeshRenderer widgetSourceRenderer =
                widgetStroke.m_BatchSubset.m_ParentBatch.GetComponent<MeshRenderer>();
            proxySourceRenderer.sortingOrder = 11;
            widgetSourceRenderer.sortingOrder = 29;

            var widgetObject = new GameObject("Mixed content fallback widget");
            widgetObject.transform.SetParent(widgetCanvas.transform, false);
            GrabWidget widget = widgetObject.AddComponent<GrabWidget>();
            manager.NotifyWidgetAdded(widget);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                proxyCanvas, out FrameDrawing proxyDrawing));
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                widgetCanvas, out FrameDrawing widgetDrawing));

            manager.ConfigureDrawingRenderProxiesForTests(enabled: true);
            manager.ApplyPlaybackFrameForTests(0);
            Assert.IsFalse(proxyCanvas.gameObject.activeSelf);
            Assert.IsTrue(widgetCanvas.gameObject.activeSelf,
                "A widget-bearing drawing must remain entirely Canvas-backed");
            Assert.IsTrue(widgetObject.activeInHierarchy);
            Assert.AreSame(widgetCanvas, widget.Canvas);
            Assert.AreSame(widgetCanvas.transform, widget.transform.parent);
            Assert.AreEqual(1, manager.GetVisibleDrawingRenderProxyCountForTests());
            Assert.IsTrue(manager.TryGetDrawingRenderProxyForTests(
                manager.Timeline[0].Id, out CanvasBatchRenderProxy proxy));
            MeshRenderer proxyRenderer = proxy.Root.GetComponentInChildren<MeshRenderer>();
            Assert.AreEqual(proxySourceRenderer.sortingLayerID, proxyRenderer.sortingLayerID);
            Assert.AreEqual(proxySourceRenderer.sortingOrder, proxyRenderer.sortingOrder);
            Assert.AreEqual(29, widgetSourceRenderer.sortingOrder);
            Assert.AreEqual(proxyDrawing.Id, proxy.DrawingId);
            Assert.IsTrue(manager.TryGetFrameDrawingForTests(
                widgetCanvas, out FrameDrawing widgetDrawingAfterPlayback));
            Assert.AreSame(widgetDrawing, widgetDrawingAfterPlayback);

            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
            Assert.IsTrue(proxyCanvas.gameObject.activeSelf);
            Assert.IsTrue(widgetCanvas.gameObject.activeSelf);
            Assert.IsTrue(widgetObject.activeInHierarchy);
            manager.NotifyWidgetRemoved(widget);
            UnityEngine.Object.Destroy(widgetObject);

            yield return null;
            Debug.Log(
                $"{contentLogPrefix} test=mixedContent state=passed " +
                $"proxyDrawing={proxyDrawing.Id.Value} widgetDrawing={widgetDrawing.Id.Value}");
        }

        [UnityTest]
        public IEnumerator ProxyImageMatchesCanvasForRepresentativeBrushAndOrderingState()
        {
            const string imageLogPrefix = "[OB_ANIM_P4_IMAGE]";
            const int captureSize = 128;
            const int captureLayer = 30;
            Debug.Log($"{imageLogPrefix} test=representativeBrushes state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>> { new[] { 2 } },
                new List<bool> { true });
            CanvasScript drawingCanvas = manager.GetOrCreateContentCanvas(0, 0);
            AddPerformanceStroke(manager, drawingCanvas, "Simple.tilt");
            AddPerformanceStroke(manager, drawingCanvas, "Ink.tilt");
            AddPerformanceStroke(manager, drawingCanvas, "LightWire.tilt");
            MeshRenderer[] sourceRenderers =
                drawingCanvas.GetComponentsInChildren<MeshRenderer>(true)
                    .Where(renderer => renderer.GetComponent<Batch>() != null)
                    .ToArray();
            Assert.IsNotEmpty(sourceRenderers);
            Shader captureShader = Shader.Find("Unlit/Color");
            Assert.IsNotNull(captureShader,
                "The controlled proxy capture requires Unity's deterministic Unlit/Color shader");
            Material[][] originalSourceMaterials = sourceRenderers
                .Select(renderer => renderer.sharedMaterials).ToArray();
            Color[] captureColors = { Color.red, Color.green, Color.blue };
            Material[] captureMaterials = sourceRenderers.Select((renderer, index) =>
            {
                var material = new Material(captureShader)
                {
                    name = $"Animation proxy capture material {index}",
                    color = captureColors[index % captureColors.Length],
                };
                renderer.sharedMaterials = Enumerable.Repeat(
                    material, renderer.sharedMaterials.Length).ToArray();
                return material;
            }).ToArray();
            for (int index = 0; index < sourceRenderers.Length; index++)
            {
                sourceRenderers[index].gameObject.layer = captureLayer;
                sourceRenderers[index].sortingOrder = index * 3;
            }

            var cameraObject = new GameObject("Animation proxy image comparison camera");
            Camera captureCamera = cameraObject.AddComponent<Camera>();
            Camera vrCamera = App.VrSdk.GetVrCamera();
            Assert.IsNotNull(vrCamera,
                "The controlled brush capture requires the initialized Open Brush camera");
            captureCamera.CopyFrom(vrCamera);
            captureCamera.enabled = false;
            captureCamera.clearFlags = CameraClearFlags.SolidColor;
            captureCamera.backgroundColor = Color.clear;
            captureCamera.cullingMask = 1 << captureLayer;
            captureCamera.orthographic = true;
            captureCamera.allowHDR = false;
            captureCamera.allowMSAA = false;
            captureCamera.stereoTargetEye = StereoTargetEyeMask.None;
            captureCamera.nearClipPlane = 0.01f;
            captureCamera.farClipPlane = 1000f;
            var target = new RenderTexture(
                captureSize, captureSize, 24, RenderTextureFormat.ARGB32)
            {
                antiAliasing = 1,
            };
            Assert.IsTrue(target.Create(),
                "The controlled image-comparison render target must be created");
            captureCamera.targetTexture = target;
            Texture2D canvasImage = null;
            Texture2D proxyImage = null;
            try
            {
                manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
                manager.SelectTimelineFrame(0, 0);
                Assert.IsTrue(drawingCanvas.gameObject.activeInHierarchy,
                    "The controlled source Canvas must be active before capture");
                Assert.IsTrue(sourceRenderers.All(renderer => renderer.enabled &&
                    renderer.gameObject.activeInHierarchy),
                    "Every controlled source batch renderer must be renderable before capture");

                Bounds bounds = CalculateWorldVertexBounds(sourceRenderers);
                float extent = Mathf.Max(
                    0.1f, Mathf.Max(bounds.extents.x, Mathf.Max(
                        bounds.extents.y, bounds.extents.z)));
                Vector3 viewDirection = new Vector3(0.25f, 0.15f, 1f).normalized;
                captureCamera.transform.position = bounds.center - viewDirection * extent * 4f;
                captureCamera.transform.rotation =
                    Quaternion.LookRotation(viewDirection, Vector3.up);
                captureCamera.orthographicSize = extent * 1.6f;
                Plane[] frustumPlanes = GeometryUtility.CalculateFrustumPlanes(captureCamera);
                bool geometryInFrustum =
                    GeometryUtility.TestPlanesAABB(frustumPlanes, bounds);
                int sourceVertexCount = sourceRenderers.Sum(renderer =>
                    renderer.GetComponent<MeshFilter>()?.sharedMesh?.vertexCount ?? 0);
                int sourceTriangleCount = sourceRenderers.Sum(renderer =>
                    (renderer.GetComponent<MeshFilter>()?.sharedMesh?.triangles.Length ?? 0) / 3);
                Debug.Log(
                    $"{imageLogPrefix} checkpoint=cameraSetup " +
                    $"boundsCenter={bounds.center} boundsExtents={bounds.extents} " +
                    $"geometryInFrustum={geometryInFrustum} " +
                    $"sourceVertexCount={sourceVertexCount} " +
                    $"sourceTriangleCount={sourceTriangleCount} " +
                    $"controlledMaterials={captureMaterials.Length}");

                canvasImage = CaptureCamera(captureCamera, target, captureSize);

                manager.ConfigureDrawingRenderProxiesForTests(enabled: true);
                manager.ApplyPlaybackFrameForTests(0);
                Assert.IsTrue(manager.TryGetDrawingRenderProxyForTests(
                    manager.Timeline[0].Id, out CanvasBatchRenderProxy proxy));
                MeshRenderer[] proxyRenderers =
                    proxy.Root.GetComponentsInChildren<MeshRenderer>(true);
                Assert.AreEqual(sourceRenderers.Length, proxyRenderers.Length);
                for (int index = 0; index < proxyRenderers.Length; index++)
                {
                    MeshRenderer renderer = proxyRenderers[index];
                    Assert.AreEqual(captureLayer, renderer.gameObject.layer,
                        "The proxy must preserve the source camera-culling layer");
                    Assert.AreEqual(sourceRenderers[index].sortingOrder, renderer.sortingOrder,
                        "The proxy must preserve renderer sorting order");
                    CollectionAssert.AreEqual(
                        sourceRenderers[index].sharedMaterials, renderer.sharedMaterials,
                        "The proxy must preserve every source material slot");
                }
                proxyImage = CaptureCamera(captureCamera, target, captureSize);

                Color32[] sourcePixels = canvasImage.GetPixels32();
                Color32[] proxyPixels = proxyImage.GetPixels32();
                int visiblePixels = sourcePixels.Count(pixel => pixel.a > 2);
                int visibleColorPixels = sourcePixels.Count(pixel =>
                    pixel.r > 2 || pixel.g > 2 || pixel.b > 2);
                Debug.Log(
                    $"{imageLogPrefix} checkpoint=sourceCapture " +
                    $"visiblePixels={visiblePixels} visibleColorPixels={visibleColorPixels} " +
                    $"maxR={sourcePixels.Max(pixel => pixel.r)} " +
                    $"maxG={sourcePixels.Max(pixel => pixel.g)} " +
                    $"maxB={sourcePixels.Max(pixel => pixel.b)} " +
                    $"maxA={sourcePixels.Max(pixel => pixel.a)}");
                Assert.Greater(visiblePixels, 32,
                    "The controlled source render must contain visible brush pixels");
                int mismatchedPixels = 0;
                for (int pixelIndex = 0; pixelIndex < sourcePixels.Length; pixelIndex++)
                {
                    Color32 source = sourcePixels[pixelIndex];
                    Color32 renderedProxy = proxyPixels[pixelIndex];
                    int maxDifference = Mathf.Max(
                        Mathf.Abs(source.r - renderedProxy.r),
                        Mathf.Max(Mathf.Abs(source.g - renderedProxy.g),
                            Mathf.Max(Mathf.Abs(source.b - renderedProxy.b),
                                Mathf.Abs(source.a - renderedProxy.a))));
                    if (maxDifference > 2) mismatchedPixels++;
                }
                Debug.Log(
                    $"{imageLogPrefix} checkpoint=proxyComparison " +
                    $"mismatchedPixels={mismatchedPixels}");
                Assert.LessOrEqual(
                    mismatchedPixels, Mathf.CeilToInt(sourcePixels.Length * 0.001f),
                    "Canvas and proxy image captures differ beyond the controlled tolerance");
                Debug.Log(
                    $"{imageLogPrefix} test=representativeBrushes state=passed " +
                    $"brushes=3 visiblePixels={visiblePixels} " +
                    $"mismatchedPixels={mismatchedPixels}");
            }
            finally
            {
                manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
                for (int index = 0; index < sourceRenderers.Length; index++)
                {
                    sourceRenderers[index].sharedMaterials = originalSourceMaterials[index];
                }
                foreach (Material material in captureMaterials)
                {
                    UnityEngine.Object.Destroy(material);
                }
                captureCamera.targetTexture = null;
                if (canvasImage != null) UnityEngine.Object.Destroy(canvasImage);
                if (proxyImage != null) UnityEngine.Object.Destroy(proxyImage);
                UnityEngine.Object.Destroy(target);
                UnityEngine.Object.Destroy(cameraObject);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator SnapshotWriteAndLoadRoundTripsSparseTrackTimingAndVisibility()
        {
            return SnapshotRoundTrip(false);
        }

        [UnityTest]
        public IEnumerator SnapshotWriteAndLoadPreservesDistinctDrawingBasePoses()
        {
            return SnapshotRoundTrip(true);
        }

        [UnityTest]
        public IEnumerator SnapshotSavesUnmaterializedDrawingAtStartOfHold() => SnapshotRoundTrip(false, true);

        [UnityTest]
        public IEnumerator SnapshotPreservesReplayedFirstStroke() => SnapshotRoundTrip(false, replayed: true);

        [UnityTest]
        public IEnumerator SnapshotExcludesUndoneFirstStroke() => SnapshotRoundTrip(false, replayed: false);

        [UnityTest]
        public IEnumerator TimeslicedSaveKeepsDrawingAfterUndoAndDiscard() =>
            SnapshotRoundTrip(false, replayed: true, undoDuringSave: true);

        [UnityTest]
        public IEnumerator DrawingVisibilityPreservesSoundTransport()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureAnimationTracks(new List<IReadOnlyList<int>> { new[] { 1, 1 } }, new List<bool> { true });
            var canvas = manager.GetOrCreateContentCanvas(0, 0);
            var widget = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.SoundClipWidgetPrefab);
            widget.transform.SetParent(canvas.transform, false);
            widget.gameObject.SetActive(true);
            var source = widget.GetComponent<AudioSource>();
            var clip = AudioClip.Create("Drawing visibility", 44100 * 8, 1, 44100, false);
            try
            {
                source.clip = clip;
                source.playOnAwake = false;
                var controller = new SoundClip.SoundClipController(null, widget);
                typeof(SoundClipWidget).GetProperty(nameof(SoundClipWidget.SoundClipController)).SetValue(widget, controller);
                manager.NotifyWidgetAdded(widget);
                manager.SelectTimelineFrame(0, 0);
                foreach (bool playing in new[] { true, false })
                {
                    controller.Playing = playing;
                    controller.Time = 3;
                    manager.SelectTimelineFrame(0, 1);
                    Assert.IsFalse(canvas.gameObject.activeSelf);
                    var hidden = widget.GetAudioSaveState();
                    var sounds = new LayerApiWrapper(canvas).sounds;
                    Assert.AreEqual(1, sounds.count);
                    Assert.AreEqual(playing, sounds[0].playing);
                    sounds[0].animationCue = true;
                    Assert.IsTrue(widget.IsAnimationCue);
                    Assert.IsFalse(source.isPlaying);
                    SketchMemoryScript.m_Instance.StepBack();
                    Assert.IsFalse(sounds[0].animationCue);
                    sounds[0].volume = 0.35f;
                    Assert.AreEqual(0.35f, widget.GetAudioSaveState().volume, 0.001f);
                    Assert.IsFalse(source.isPlaying);
                    SketchMemoryScript.m_Instance.StepBack();
                    Assert.AreEqual(hidden.volume, sounds[0].volume, 0.001f);
                    Assert.AreEqual(!playing, hidden.paused);
                    Assert.That(hidden.time, Is.EqualTo(3f).Within(0.2f));
                    manager.SelectTimelineFrame(0, 0);
                    Assert.AreEqual(playing, source.isPlaying);
                    Assert.That(source.timeSamples, Is.EqualTo(hidden.time * clip.frequency).Within(clip.frequency * 0.2f));
                    Assert.That(widget.GetAudioSaveState().time, Is.EqualTo(hidden.time).Within(0.2f));

                    var other = manager.GetOrCreateContentCanvas(0, 1);
                    Assert.IsFalse(other.gameObject.activeInHierarchy);
                    var sound = new LayerApiWrapper(canvas).sounds[0];
                    long unsaved = SketchMemoryScript.m_Instance.UnrecordedChangesRevision;
                    sound.layer = new LayerApiWrapper(other);
                    Assert.AreEqual(unsaved + 1, SketchMemoryScript.m_Instance.UnrecordedChangesRevision);
                    var moved = widget.GetAudioSaveState();
                    Assert.AreEqual(!playing, moved.paused);
                    Assert.That(moved.time, Is.EqualTo(3f).Within(0.2f));
                    widget.SetCanvas(canvas);
                    Assert.AreEqual(playing, source.isPlaying);
                }

                controller.Playing = true;
                controller.Time = 3;
                controller.TriggerAnimationCue(0f);
                Assert.That(controller.Time, Is.EqualTo(3f).Within(0.2f), "Ordinary sound keeps its position");
                widget.IsAnimationCue = true;
                source.Stop();
                Assert.IsFalse(widget.GetAudioSaveState().paused, "Natural completion keeps a cue enabled");
                var cue = new SoundApiWrapper(widget);
                cue.playing = false;
                Assert.IsTrue(widget.GetAudioSaveState().paused, "Pause must disarm a finished cue");
                controller.TriggerAnimationCue(0f);
                Assert.IsFalse(source.isPlaying);
                SketchMemoryScript.m_Instance.StepBack();
                Assert.IsFalse(widget.GetAudioSaveState().paused);
                source.Stop();
                cue.playing = true;
                Assert.IsTrue(source.isPlaying, "Play auditions a finished cue");
                controller.TriggerAnimationCue(0.5f);
                Assert.IsTrue(source.isPlaying);
                Assert.That(controller.Time, Is.EqualTo(0.5f).Within(0.2f));
                controller.Playing = false;
                controller.TriggerAnimationCue(0f);
                Assert.IsFalse(source.isPlaying, "An explicitly paused cue stays paused");
                controller.Playing = true;
                controller.Time = 2;
                widget.Hide();
                var cleared = widget.GetAudioSaveState();
                Assert.IsFalse(cleared.paused);
                Assert.That(cleared.time, Is.EqualTo(2f).Within(0.2f));
            }
            finally
            {
                source.Stop();
                source.clip = null;
                UnityEngine.Object.Destroy(clip);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator MediaWidgetMetadataRestoresAuthoredFrameAndPlaybackState()
        {
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureAnimationTracks(new List<IReadOnlyList<int>> { new[] { 1, 1 }, new[] { 1, 1 } },
                new List<bool> { true, true });
            var authored = manager.GetOrCreateContentCanvas(1, 1);
            var firstFrame = manager.GetOrCreateContentCanvas(1, 0);
            manager.SelectTimelineFrame(0, 0);
            var pose = TrTransform.TRS(new Vector3(.3f, .5f, .8f), Quaternion.Euler(15, 35, 8), .5f);
            var serializer = new JsonSerializer { ContractResolver = new CustomJsonContractResolver() };

            T ReadWrittenMetadata<T>(T metadata)
            {
                using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
                using var writer = new CustomJsonWriter(output);
                serializer.Serialize(writer, metadata);
                writer.Flush();
                using var input = new JsonTextReader(new StringReader(output.ToString()));
                return serializer.Deserialize<T>(input);
            }

            void AssertPose(TrTransform actual)
            {
                Assert.That(Vector3.Distance(pose.translation, actual.translation), Is.LessThan(.001f));
                Assert.That(Quaternion.Angle(pose.rotation, actual.rotation), Is.LessThan(.1f));
                Assert.That(actual.scale, Is.EqualTo(pose.scale).Within(.001f));
            }

            void AssertPlacement(GrabWidget widget, CanvasScript canvas)
            {
                Assert.AreSame(canvas, widget.Canvas);
                AssertPose(TrTransform.TRS(widget.transform.localPosition, widget.transform.localRotation,
                    widget.GetSignedWidgetSize()));
            }

            const string voxPath = "vox/widgets/frame.vox";
            string sketchPath = Path.Combine(Application.temporaryCachePath, $"ob-widget-frames-{Guid.NewGuid():N}.tilt");
            var widgets = WidgetManager.m_Instance;
            var mapping = new GroupIdMapping();
            try
            {
                var document = new RuntimeVoxDocument();
                document.CreateModel("Frame placement", Vector3Int.one).AddOrUpdateVoxel(Vector3Int.zero, 1);
                using (var writer = new TiltFile.AtomicWriter(sketchPath))
                {
                    using (var stream = writer.GetWriteStream(voxPath))
                    {
                        byte[] bytes = document.ToVoxBytes();
                        stream.Write(bytes, 0, bytes.Length);
                    }
                    writer.Commit();
                }

                var modelData = ReadWrittenMetadata(new TiltModels75
                {
                    FilePath = "frame.vox", EditableVoxPaths = new[] { voxPath },
                    RawTransforms = new[] { pose }, LayerIds = new[] { 1 }, FrameIds = new[] { 1 },
                });
                var file = new DiskSceneFileInfo(sketchPath);
                var loadModel = ModelWidget.CreateModelFromSaveData(modelData, file);
                yield return new WaitUntil(() => loadModel.IsCompleted);
                loadModel.GetAwaiter().GetResult();
                var model = widgets.ModelWidgets.Single(widget => widget.Canvas == authored);
                AssertPlacement(model, authored);
                var savedModel = ReadWrittenMetadata(MetadataUtils.GetTiltModels(mapping)).Single();
                CollectionAssert.AreEqual(new[] { 1 }, savedModel.LayerIds);
                CollectionAssert.AreEqual(new[] { 1 }, savedModel.FrameIds);
                AssertPose(savedModel.RawTransforms.Single());

                // Older model records have a layer and no frame array.
                modelData.FrameIds = null;
                loadModel = ModelWidget.CreateModelFromSaveData(ReadWrittenMetadata(modelData), file);
                yield return new WaitUntil(() => loadModel.IsCompleted);
                loadModel.GetAwaiter().GetResult();
                AssertPlacement(widgets.ModelWidgets.Single(widget => widget.Canvas == firstFrame), firstFrame);

                var expectedSound = new TiltSoundClip
                {
                    FilePath = "ob-widget-frame-test-missing.wav", AspectRatio = 1, LayerId = 1, FrameId = 1, Transform = pose,
                    Paused = true, Time = 2.5f, Volume = .4f, Loop = false, SpatialBlend = .9f,
                    MinDistance = 2, MaxDistance = 24,
                };
                SoundClipWidget.FromTiltSoundClip(ReadWrittenMetadata(expectedSound));
                AssertPlacement(widgets.SoundClipWidgets.Single(), authored);
                var luaSound = new LayerApiWrapper(authored).sounds[0];
                Assert.IsFalse(luaSound.ready);
                Assert.IsTrue(luaSound.failed);
                var sound = ReadWrittenMetadata(MetadataUtils.GetTiltSoundClip(mapping)).Single();
                Assert.AreEqual((1, 1), (sound.LayerId, sound.FrameId));
                Assert.AreEqual((expectedSound.FilePath, expectedSound.AspectRatio), (sound.FilePath, sound.AspectRatio));
                AssertPose(sound.Transform);
                Assert.AreEqual((true, 2.5f, .4f, false, .9f, 2f, 24f),
                    (sound.Paused, sound.Time, sound.Volume, sound.Loop, sound.SpatialBlend, sound.MinDistance, sound.MaxDistance));

                var expectedVideo = new TiltVideo
                {
                    FilePath = "ob-widget-frame-test-missing.mp4", AspectRatio = .75f, LayerId = 1, FrameId = 1, Transform = pose,
                    Paused = true, Time = 4.5f, Volume = .3f, Loop = false, TwoSided = true,
                };
                var videoWidget = VideoWidget.FromTiltVideo(ReadWrittenMetadata(expectedVideo));
                AssertPlacement(videoWidget, authored);
                var video = ReadWrittenMetadata(MetadataUtils.GetTiltVideos(mapping)).Single();
                Assert.AreEqual((1, 1), (video.LayerId, video.FrameId));
                Assert.AreEqual((expectedVideo.FilePath, expectedVideo.AspectRatio), (video.FilePath, video.AspectRatio));
                AssertPose(video.Transform);
                Assert.AreEqual((true, 4.5f, .3f, false, true),
                    (video.Paused, video.Time, video.Volume, video.Loop, video.TwoSided));
                Assert.IsTrue(Newtonsoft.Json.JsonConvert.DeserializeObject<TiltVideo>("{}").Loop);

                var luaVideo = new LayerApiWrapper(authored).videos[0];
                Assert.IsFalse(luaVideo.ready);
                Assert.IsTrue(luaVideo.failed);
                Assert.IsFalse(videoWidget.VideoController.IsLoading);
                Assert.IsFalse(luaVideo.playing);
                Assert.AreEqual(4.5f, luaVideo.time);
                luaVideo.loop = true;
                var editedVideo = MetadataUtils.GetTiltVideos(mapping).Single();
                Assert.IsTrue(editedVideo.Loop);
                Assert.AreEqual(4.5f, editedVideo.Time);
                SketchMemoryScript.m_Instance.StepBack();
                Assert.IsFalse(luaVideo.loop);
                Assert.IsFalse(luaVideo.playing);
            }
            finally
            {
                if (File.Exists(sketchPath)) File.Delete(sketchPath);
                else if (Directory.Exists(sketchPath)) Directory.Delete(sketchPath, true);
            }
        }


        private IEnumerator SnapshotRoundTrip(bool populateDrawings, bool meshFree = false,
            bool? replayed = null, bool undoDuringSave = false)
        {
            Debug.Log($"{kLogPrefix} test=snapshotRoundTrip state=started");
            AnimationUI_Manager manager = App.Scene.animationUI_manager;
            manager.StopAnimation();
            manager.StartTimeline();
            App.Scene.AddLayerNow();
            manager.ConfigureLegacyAnimationTracks(
                new List<IReadOnlyList<int>>
                {
                    new List<int> { 2, 3 },
                    new List<int> { 1, 4 }
                },
                new List<bool> { true, false });
            if (populateDrawings)
            {
                for (int trackIndex = 0; trackIndex < 2; trackIndex++)
                {
                    foreach (int frameIndex in new[] { 0, 4 })
                    {
                        CanvasScript canvas = manager.GetOrCreateContentCanvas(trackIndex, frameIndex);
                        canvas.LocalPose = TrTransform.TRS(
                            new Vector3(trackIndex, frameIndex, 2),
                            Quaternion.Euler(0, frameIndex * 15, 0), 1 + frameIndex * 0.25f);
                        AddPerformanceStroke(manager, canvas, "Simple.tilt");
                    }
                }
                manager.ApplyPlaybackFrameForTests(4);
            }
            Stroke coldStroke = null;
            Stroke residentStroke = null;
            Stroke edited = null;
            RepaintStrokeCommand repaint = null;
            StrokeData expected = null;
            if (meshFree)
            {
                var canvas = manager.GetOrCreateContentCanvas(1, 0);
                var erased = AddPerformanceStroke(manager, canvas, "Simple.tilt");
                erased.m_Flags = 0;
                SketchMemoryScript.m_Instance.MemoryListAdd(erased);
                erased.m_BatchSubset.m_ParentBatch.DisableSubset(erased.m_BatchSubset);

                coldStroke = LoadFirstPerformanceStroke("Simple.tilt");
                coldStroke.SetParent(null);
                coldStroke.m_Flags = SketchMemoryScript.StrokeFlags.IsGroupContinue;
                coldStroke.m_Color = Color.green;
                edited = new Stroke(coldStroke)
                {
                    m_BrushGuid = new Guid(Quill.BRUSH_QUILL_CYLINDER),
                    m_BrushScale = 1.25f,
                    m_ColorOverrideMode = ColorOverrideMode.Replace,
                    m_OverrideColors = new List<Color32?>(new Color32?[coldStroke.m_ControlPoints.Length])
                };
                edited.m_OverrideColors[0] = new Color32(255, 0, 0, 127);
                repaint = new RepaintStrokeCommand(edited, Color.blue, new Guid(Quill.BRUSH_QUILL_CUBE),
                    0.15f, recolor: true);
                repaint.Redo();
                expected = new StrokeData(edited);
                manager.SetUnmaterializedDrawing(1, 3, new[] { coldStroke, edited },
                    TrTransform.T(new Vector3(1, 2, 3)));
                residentStroke = AddPerformanceStroke(manager, canvas, "Simple.tilt");
                residentStroke.m_Flags = SketchMemoryScript.StrokeFlags.IsGroupContinue;
                residentStroke.m_Color = Color.blue;
                SketchMemoryScript.m_Instance.MemoryListAdd(residentStroke);
            }
            int addedFrame = -1;
            if (replayed.HasValue)
            {
                var memory = SketchMemoryScript.m_Instance;
                manager.SelectTimelineFrame(0, manager.GetTimelineLength() - 1);
                Assert.IsTrue(memory.PerformAndRecordCommand(new AddFrameCommand()));
                addedFrame = manager.FrameOn;
                AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), App.Scene.ActiveCanvas);
                if (undoDuringSave)
                    AuthorBatchedStroke(LoadFirstPerformanceStroke("Simple.tilt"), App.Scene.ActiveCanvas,
                        SketchMemoryScript.StrokeFlags.IsGroupContinue);
                memory.StepBack();
                memory.StepBack();
                memory.StepForward();
                if (replayed.Value) memory.StepForward();
            }
            AnimationMetadata before = App.Scene.AnimationTracksSerialized();
            manager.GetSparseTimelineCounts(
                out int beforeSpanCount, out int beforeEmptySpanCount);
            int beforeUniqueTimelineCanvases = manager.Timeline
                .SelectMany(track => track.Frames)
                .Select(frame => frame.Canvas)
                .Where(canvas => canvas != null)
                .Distinct()
                .Count();

            var serializer = new JsonSerializer
            {
                ContractResolver = new CustomJsonContractResolver()
            };
            var snapshot = new SketchSnapshot(
                serializer, saveIconCapture: null,
                out IEnumerator<Timeslice> snapshotConstructor, selectedOnly: false);
            if (meshFree)
            {
                // Pause after copying the first stroke. Undo must not leak into the
                // remaining stroke of the same held drawing, even on the first save.
                snapshotConstructor.Dispose();
                snapshotConstructor = snapshot.TimeslicedConstructor(0);
                Assert.IsTrue(snapshotConstructor.MoveNext());
                repaint.Undo();
                Assert.AreNotEqual(expected.m_BrushGuid, edited.m_BrushGuid);
                repaint.Dispose();
            }
            if (undoDuringSave)
            {
                snapshotConstructor.Dispose();
                snapshotConstructor = snapshot.TimeslicedConstructor(0);
                Assert.IsTrue(snapshotConstructor.MoveNext(), "Pause capture between the two strokes");
                SketchMemoryScript.m_Instance.StepBack();
                SketchMemoryScript.m_Instance.ClearRedo();
                Assert.IsFalse(manager.GetFrameFilled(0, addedFrame));
            }
            while (true)
            {
                bool hasNext;
                try
                {
                    hasNext = snapshotConstructor.MoveNext();
                }
                catch (Exception exception)
                {
                    Assert.Fail(
                        $"Snapshot construction threw before save: {exception}");
                    yield break;
                }
                if (!hasNext) break;
                yield return null;
            }

            string path = Path.Combine(
                Application.temporaryCachePath,
                $"ob-animation-phase3-{Guid.NewGuid():N}.tilt");
            try
            {
                string writeError = snapshot.WriteSnapshotToFile(path);
                Assert.IsNull(writeError, $"Snapshot write failed: {writeError}");
                Assert.IsTrue(File.Exists(path));
                if (meshFree)
                {
                    Assert.IsNull(manager.Timeline[1].Frames[3].Canvas);
                    Assert.IsNull(coldStroke.Canvas);
                    Assert.IsNull(edited.Canvas);
                    Assert.AreEqual(Stroke.Type.NotCreated, edited.m_Type);
                    Assert.AreEqual(Stroke.Type.NotCreated, coldStroke.m_Type);
                    var editCanvas = manager.GetOrCreateContentCanvas(1, 3);
                    Assert.AreSame(editCanvas, coldStroke.Canvas);
                    Assert.AreSame(editCanvas, manager.GetTimelineCanvas(1, 1));
                    Assert.IsTrue(coldStroke.IsGeometryEnabled);
                }

                bool loaded;
                List<Stroke> loadedStrokes;
                var loadFailures = new List<string>();
                bool previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
                Application.LogCallback captureLoadFailure = (condition, stackTrace, type) =>
                {
                    if (type == LogType.Assert || type == LogType.Error ||
                        type == LogType.Exception)
                    {
                        loadFailures.Add($"{type}: {condition}");
                    }
                };
                try
                {
                    // ResetLayers assigns the active Canvas without raising ActiveCanvasChanged,
                    // so PointerScript emits this existing harmless assertion on the next layer.
                    // LogAssert expectations do not survive this fixture's play/domain boundary,
                    // so capture and verify every suppressed failing log explicitly.
                    Application.logMessageReceived += captureLoadFailure;
                    LogAssert.ignoreFailingMessages = true;
                    try
                    {
                        loaded = SaveLoadScript.m_Instance.Load(
                            new DiskSceneFileInfo(path, readOnly: true),
                            bAdditive: false, targetLayer: -1, out loadedStrokes);
                    }
                    finally
                    {
                        LogAssert.ignoreFailingMessages = previousIgnoreFailingMessages;
                        Application.logMessageReceived -= captureLoadFailure;
                    }
                }
                catch (Exception exception)
                {
                    Assert.Fail($"Snapshot load threw: {exception}");
                    yield break;
                }
                string distinctLoadFailures = string.Join(", ", loadFailures.Distinct());
                Assert.IsTrue(
                    loadFailures.All(failure => failure == "Assert: Assertion failed"),
                    $"Snapshot load emitted an unexpected failing log: {distinctLoadFailures}");
                Assert.IsTrue(loaded, "The just-written animation snapshot failed to load");
                Assert.IsNotNull(loadedStrokes);
                if (replayed.HasValue)
                {
                    int expectedStrokes = undoDuringSave ? 2 : (replayed.Value ? 1 : 0);
                    Assert.AreEqual(expectedStrokes, loadedStrokes.Count);
                    if (replayed.Value)
                    {
                        Assert.AreSame(manager.GetTimelineCanvas(0, addedFrame), loadedStrokes[0].Canvas,
                            $"Loaded stroke belongs at frame {addedFrame}");
                        var memory = SketchMemoryScript.m_Instance;
                        memory.BeginDrawingFromMemory(loadedStrokes, bDrawFromStart: true, playAudio: false);
                        memory.QuickLoadDrawingMemory();
                        memory.ContinueDrawingFromMemory();
                        Assert.IsTrue(loadedStrokes[0].IsGeometryEnabled);
                        Assert.AreSame(manager.GetTimelineCanvas(0, addedFrame), loadedStrokes[0].Canvas,
                            "Playback must create geometry on the loaded stroke's drawing");
                    }
                    Assert.AreEqual(replayed.Value, manager.GetFrameFilled(0, addedFrame));
                }
                if (meshFree)
                {
                    Assert.AreEqual(3, loadedStrokes.Count, "Erased strokes must stay out of the sketch.");
                    Assert.AreEqual(coldStroke.m_Color, loadedStrokes[0].m_Color);
                    var saved = loadedStrokes[1];
                    Assert.AreSame(loadedStrokes[0].Canvas, saved.Canvas);
                    Assert.AreEqual(expected.m_BrushGuid, saved.m_BrushGuid);
                    Assert.AreEqual(expected.m_BrushSize, saved.m_BrushSize);
                    Assert.AreEqual(expected.m_BrushScale, saved.m_BrushScale);
                    Assert.AreEqual(expected.m_Color, saved.m_Color);
                    Assert.AreEqual(expected.m_ColorOverrideMode, saved.m_ColorOverrideMode);
                    CollectionAssert.AreEqual(expected.m_OverrideColors, saved.m_OverrideColors);
                    CollectionAssert.AreEqual(expected.m_ControlPoints, saved.m_ControlPoints);
                    Assert.AreEqual(residentStroke.m_Color, loadedStrokes[2].m_Color);
                    CollectionAssert.AreEqual(coldStroke.m_ControlPoints, loadedStrokes[0].m_ControlPoints);
                    Assert.AreEqual(coldStroke.m_BrushGuid, loadedStrokes[0].m_BrushGuid);
                    Assert.AreEqual(0, (int)(loadedStrokes[0].m_Flags & SketchMemoryScript.StrokeFlags.IsGroupContinue));
                    Assert.IsTrue(loadedStrokes[1].m_Flags.HasFlag(SketchMemoryScript.StrokeFlags.IsGroupContinue));
                    Assert.IsTrue(loadedStrokes[2].m_Flags.HasFlag(SketchMemoryScript.StrokeFlags.IsGroupContinue));
                    Assert.AreEqual((1, 1), manager.GetCanvasLocation(loadedStrokes[0].Canvas));
                    Assert.AreSame(loadedStrokes[0].Canvas, manager.GetTimelineCanvas(1, 4));
                    Assert.AreEqual((1, 0), manager.GetCanvasLocation(loadedStrokes[2].Canvas));
                }
                AnimationMetadata after = App.Scene.AnimationTracksSerialized();

                Assert.IsNotNull(before);
                Assert.IsNotNull(before.Tracks);
                Assert.IsNotNull(after);
                Assert.IsNotNull(after.Tracks);
                Assert.AreEqual(AnimationMetadata.CurrentVersion, after.Version);
                Assert.AreEqual(before.Tracks.Length, after.Tracks.Length);
                for (int trackIndex = 0; trackIndex < before.Tracks.Length; trackIndex++)
                {
                    Assert.IsNull(after.Tracks[trackIndex].frameLengths);
                    CollectionAssert.AreEqual(
                        before.Tracks[trackIndex].Spans.Select(span => span.Duration),
                        after.Tracks[trackIndex].Spans.Select(span => span.Duration),
                        $"Track {trackIndex} timing changed during save/load");
                    Assert.AreEqual(
                        before.Tracks[trackIndex].Visible,
                        after.Tracks[trackIndex].Visible,
                        $"Track {trackIndex} visibility changed during save/load");
                    CollectionAssert.AreEqual(
                        before.Tracks[trackIndex].Spans.Select(span => span.Transform),
                        after.Tracks[trackIndex].Spans.Select(span => span.Transform),
                        $"Track {trackIndex} drawing transforms changed during save/load");
                }

                manager.GetSparseTimelineCounts(out int spanCount, out int emptySpanCount);
                int uniqueTimelineCanvases = manager.Timeline
                    .SelectMany(track => track.Frames)
                    .Select(frame => frame.Canvas)
                    .Where(canvas => canvas != null)
                    .Distinct()
                    .Count();
                Assert.AreEqual(beforeSpanCount, spanCount,
                    "Sparse span count changed during save/load");
                Assert.AreEqual(beforeEmptySpanCount, emptySpanCount,
                    "Empty sparse span count changed during save/load");
                Assert.AreEqual(beforeUniqueTimelineCanvases + (meshFree ? 1 : 0), uniqueTimelineCanvases,
                    "Unique animation canvas count changed during save/load");
                Debug.Log(
                    $"{kLogPrefix} test=snapshotRoundTrip state=passed " +
                    $"tracks={after.Tracks.Length} spans={spanCount} " +
                    $"uniqueTimelineCanvases={uniqueTimelineCanvases}");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        private readonly struct PlaybackMeasurement
        {
            internal AnimationPerformanceStats.CounterSnapshot Counters { get; }
            internal double MedianMilliseconds { get; }
            internal double WorstMilliseconds { get; }

            internal PlaybackMeasurement(
                AnimationPerformanceStats.CounterSnapshot counters,
                double medianMilliseconds, double worstMilliseconds)
            {
                Counters = counters;
                MedianMilliseconds = medianMilliseconds;
                WorstMilliseconds = worstMilliseconds;
            }
        }

        private static PlaybackMeasurement MeasurePlaybackTransitions(
            AnimationUI_Manager manager, bool differential, int transitionCount)
        {
            manager.ConfigurePlaybackDiagnosticsForTests(
                enabled: true, differential: differential);
            manager.ApplyPlaybackFrameForTests(0);
            manager.ResetPlaybackDiagnosticsForTests();
            var elapsedMilliseconds = new List<double>(transitionCount);
            var stopwatch = new Stopwatch();
            for (int transition = 0; transition < transitionCount; transition++)
            {
                int frame = transition % 2 == 0 ? 1 : 0;
                stopwatch.Restart();
                manager.ApplyPlaybackFrameForTests(frame);
                stopwatch.Stop();
                elapsedMilliseconds.Add(stopwatch.Elapsed.TotalMilliseconds);
            }
            elapsedMilliseconds.Sort();
            return new PlaybackMeasurement(
                manager.CapturePlaybackDiagnosticsForTests(),
                elapsedMilliseconds[elapsedMilliseconds.Count / 2],
                elapsedMilliseconds[elapsedMilliseconds.Count - 1]);
        }

        private static void ConfigureHeldTracks(
            AnimationUI_Manager manager, int trackCount, int frameCount)
        {
            var durations = new List<IReadOnlyList<int>>(trackCount);
            var visibility = new List<bool>(trackCount);
            for (int trackIndex = 0; trackIndex < trackCount; trackIndex++)
            {
                durations.Add(new[] { frameCount });
                visibility.Add(true);
            }
            manager.ConfigureAnimationTracks(durations, visibility);
        }

        private static Stroke LoadFirstPerformanceStroke(string fileName)
        {
            string path = Path.GetFullPath(Path.Combine(
                Application.dataPath, "../Support/Sketches/PerfTest", fileName));
            List<Stroke> strokes = TestBrush.GetStrokesFromTilt(path);
            Assert.IsNotEmpty(strokes, $"Performance sketch contains no strokes: {fileName}");
            return new Stroke(strokes[0]);
        }

        private static Stroke AddPerformanceStroke(
            AnimationUI_Manager manager, CanvasScript canvas, string fileName)
        {
            Stroke stroke = LoadFirstPerformanceStroke(fileName);
            BatchSubset subset = TestBrush.CreateSubsetFromStroke(canvas, stroke);
            Assert.IsNotNull(subset);
            stroke.m_Type = Stroke.Type.BatchedBrushStroke;
            stroke.m_BatchSubset = subset;
            subset.m_Stroke = stroke;
            canvas.BatchManager.FlushMeshUpdates();
            manager.NotifyStrokeAdded(stroke);
            return stroke;
        }

        private static Texture2D CaptureCamera(
            Camera camera, RenderTexture target, int size)
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                camera.Render();
                RenderTexture.active = target;
                var image = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false);
                image.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                image.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                return image;
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        private static Bounds CalculateWorldVertexBounds(
            IEnumerable<MeshRenderer> renderers)
        {
            Bounds bounds = default;
            bool hasVertex = false;
            foreach (MeshRenderer renderer in renderers)
            {
                Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                foreach (Vector3 vertex in mesh.vertices)
                {
                    Vector3 worldVertex = renderer.transform.TransformPoint(vertex);
                    if (!hasVertex)
                    {
                        bounds = new Bounds(worldVertex, Vector3.zero);
                        hasVertex = true;
                    }
                    else
                    {
                        bounds.Encapsulate(worldVertex);
                    }
                }
            }
            Assert.IsTrue(hasVertex,
                "The controlled source batches must contain mesh vertices");
            return bounds;
        }

        private static void AssertTransformsMatch(Transform expected, Transform actual)
        {
            Assert.Less(Vector3.Distance(expected.position, actual.position), 0.0001f);
            Assert.Less(Quaternion.Angle(expected.rotation, actual.rotation), 0.01f);
            Assert.Less(Vector3.Distance(expected.lossyScale, actual.lossyScale), 0.0001f);
        }

        private static HashSet<CanvasScript> CaptureActiveTimelineCanvases(
            AnimationUI_Manager manager)
        {
            return manager.Timeline
                .SelectMany(track => track.Frames)
                .Select(frame => frame.Canvas)
                .Where(canvas => canvas != null && canvas.gameObject.activeSelf)
                .ToHashSet();
        }
    }
}
