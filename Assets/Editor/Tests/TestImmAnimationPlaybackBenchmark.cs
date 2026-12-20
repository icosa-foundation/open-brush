// Copyright 2026 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0. See LICENSE for details.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using ImmPlayer;
using ImmPlayer.Authoring;
using Newtonsoft.Json;
using NUnit.Framework;
using TiltBrush.FrameAnimation;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace TiltBrush.Tests
{
    internal class TestImmAnimationPlaybackBenchmark
    {
        private const int DrawingCount = 8;
        private const int StrokesPerDrawing = 64;
        private const int PointsPerStroke = 16;
        private const int FramesPerDrawing = 2;
        private const int Track = 1;
        private const int Resolution = 512;
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

        [UnitySetUp]
        public IEnumerator EnterRuntime() => new TestAnimationCanvasLifecycle().EnterRuntime();

        [UnityTearDown]
        public IEnumerator ExitRuntime() => new TestAnimationCanvasLifecycle().ExitRuntime();

        [UnityTest]
        [Category("AnimationPerformance")]
        public IEnumerator CompareCanvasAndImm()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("IMM playback requires a graphics device.");

            var manager = App.Scene.animationUI_manager;
            var camera = App.VrSdk.GetVrCamera();
            manager.StartTimeline();
            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
            manager.ConfigureLegacyAnimationTracks(new List<IReadOnlyList<int>>
            {
                new[] { DrawingCount * FramesPerDrawing },
                Enumerable.Repeat(FramesPerDrawing, DrawingCount).ToArray()
            }, new List<bool> { true, true });

            var canvases = new CanvasScript[DrawingCount];
            Stroke editableStroke = null;
            for (int i = 0; i < DrawingCount; ++i)
            {
                canvases[i] = manager.GetOrCreateContentCanvas(Track, i * FramesPerDrawing);
                for (int j = 0; j < StrokesPerDrawing; ++j)
                {
                    var stroke = AddStroke(canvases[i], camera, i, j);
                    if (i == 0 && j == 0) editableStroke = stroke;
                }
            }

            var target = RenderTexture.GetTemporary(Resolution, Resolution, 24);
            var previousTarget = camera.targetTexture;
            // The test-runner scene can add a second EventSystem to the Main scene.
            // Its per-update warning and stack trace otherwise dominate the measured thread.
            var duplicates = UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None)
                .Where(system => system.isActiveAndEnabled && system != EventSystem.current).ToArray();
            try
            {
                foreach (var duplicate in duplicates) duplicate.enabled = false;
                camera.targetTexture = target;
                using (var probe = new CameraProbe(camera))
                {
                    var modes = new[] { false, true, true, false };
                    for (int pass = 0; pass < modes.Length; ++pass)
                    {
                        bool imm = modes[pass];
                        var options = new SerializedObject(manager);
                        options.FindProperty("m_ImmPaintTrackIndex").intValue = Track;
                        options.FindProperty("m_UseImmPaintTrack").boolValue = imm;
                        options.ApplyModifiedPropertiesWithoutUndo();
                        manager.SelectTimelineFrame(Track, 0);
                        manager.TimelineSlideDown(true);
                        yield return probe.Until(() => canvases[0].gameObject.activeSelf != imm);

                        ImmDocument document = null;
                        int layer = -1;
                        if (imm)
                        {
                            var driver = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", PrivateInstance).GetValue(manager);
                            document = (ImmDocument)driver.GetType().GetField("_document", PrivateInstance).GetValue(driver);
                            layer = document.GetLayersManaged().Single(info => info.Type == ImmDocument.LayerType.Paint).Id;
                        }
                        manager.TimelineSlideDown(false);
                        manager.StartAnimation();

                        // Verify native ownership and the evaluated drawing outside the timed window.
                        var verified = new HashSet<int>();
                        probe.AfterRender = stamp =>
                        {
                            int frame = manager.AppliedFrameForStats;
                            if (!imm || frame < 0 || canvases[frame / FramesPerDrawing].gameObject.activeSelf ||
                                verified.Contains(frame)) return;
                            var paint = document.GetEditableLayerStates().Single(state => state.id == layer);
                            Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var expected));
                            Assert.AreEqual(0, ImmLiveDrawingEdits.GetDrawing(document.DocumentId, layer, paint.drawing, out var actual));
                            Assert.AreEqual(expected, actual, $"Native drawing at playback frame {frame}");
                            Assert.AreNotEqual(0, paint.visible);
                            verified.Add(frame);
                        };
                        double warmupEnd = Now + 4;
                        yield return probe.Until(() => Now >= warmupEnd);
                        if (imm) Assert.IsNotEmpty(verified, "Native paint never took over during playback.");

                        var wallMs = new List<double>(2048);
                        var renderMs = new List<double>(2048);
                        var gpuMs = new List<double>(2048);
                        var frameTimings = new FrameTiming[1];
                        ulong lastGpuSample = 0;
                        int native = 0, holds = 0, changes = 0, nativeHolds = 0, nativeChanges = 0;
                        int previousFrame = -1;
                        double previousStamp = 0;
                        double start = Now;
                        probe.AfterRender = stamp =>
                        {
                            int frame = manager.AppliedFrameForStats;
                            if (previousFrame >= 0)
                            {
                                wallMs.Add((stamp - previousStamp) * 1000);
                                renderMs.Add(probe.LastRenderMs);
                                bool taken = !canvases[frame / FramesPerDrawing].gameObject.activeSelf;
                                if (taken) ++native;
                                if (frame != previousFrame)
                                {
                                    if (frame / FramesPerDrawing == previousFrame / FramesPerDrawing)
                                    {
                                        ++holds;
                                        if (taken) ++nativeHolds;
                                    }
                                    else
                                    {
                                        ++changes;
                                        if (taken) ++nativeChanges;
                                    }
                                }
                            }
                            previousFrame = frame;
                            previousStamp = stamp;
                            FrameTimingManager.CaptureFrameTimings();
                            if (FrameTimingManager.GetLatestTimings(1, frameTimings) != 0 &&
                                frameTimings[0].frameStartTimestamp != lastGpuSample && frameTimings[0].gpuFrameTime > 0)
                            {
                                lastGpuSample = frameTimings[0].frameStartTimestamp;
                                gpuMs.Add(frameTimings[0].gpuFrameTime);
                            }
                        };
                        yield return probe.Until(() => Now - start >= 8);
                        probe.AfterRender = null;
                        manager.StopAnimation();
                        Assert.That(wallMs.Count, Is.GreaterThan(8));
                        Assert.That(changes, Is.GreaterThan(0));
                        if (!imm) Assert.AreEqual(0, native);

                        // Time a real repaint through its first completed camera.Render call.
                        // For IMM, also time the first native-owned render of the new revision.
                        var firstRenderMs = new List<double>();
                        var backendRenderMs = new List<double>();
                        for (int edit = 0; edit < 5; ++edit)
                        {
                            manager.SelectTimelineFrame(Track, 0);
                            manager.TimelineSlideDown(true);
                            yield return probe.Until(() => canvases[0].gameObject.activeSelf != imm);
                            ulong previousRevision = imm ? Presented(document) : 0;
                            manager.TimelineSlideDown(false);
                            Color color = editableStroke.m_Color == Color.red ? Color.blue : Color.red;
                            double editStart = Now;
                            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new RepaintStrokeCommand(editableStroke,
                                color, editableStroke.m_BrushGuid, editableStroke.m_BrushSize));
                            manager.TimelineSlideDown(true);
                            double first = 0, backend = 0;
                            probe.AfterRender = stamp =>
                            {
                                bool onCanvas = canvases[0].gameObject.activeSelf;
                                bool updatedNative = imm && !onCanvas && Presented(document) > previousRevision;
                                if (first == 0 && (onCanvas || updatedNative)) first = (stamp - editStart) * 1000;
                                if (backend == 0 && (imm ? updatedNative : onCanvas)) backend = (stamp - editStart) * 1000;
                            };
                            yield return probe.Until(() => backend > 0);
                            Assert.AreEqual(color, editableStroke.m_Color);
                            probe.AfterRender = null;
                            manager.TimelineSlideDown(false);
                            if (edit > 0)
                            {
                                firstRenderMs.Add(first);
                                backendRenderMs.Add(backend);
                            }
                        }
                        Debug.Log("[OB_IMM_BENCH] " + JsonConvert.SerializeObject(new
                        {
                            pass,
                            mode = imm ? "imm" : "canvas",
                            gpu = SystemInfo.graphicsDeviceName,
                            graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                            resolution = Resolution,
                            drawings = DrawingCount,
                            strokesPerDrawing = StrokesPerDrawing,
                            pointsPerStroke = PointsPerStroke,
                            framesPerDrawing = FramesPerDrawing,
                            fps = 8,
                            samples = wallMs.Count,
                            wallP50Ms = Percentile(wallMs, .5),
                            wallP95Ms = Percentile(wallMs, .95),
                            renderP50Ms = Percentile(renderMs, .5),
                            renderP95Ms = Percentile(renderMs, .95),
                            disabledDuplicateEventSystems = duplicates.Length,
                            gpuSamples = gpuMs.Count,
                            gpuP50Ms = Percentile(gpuMs, .5),
                            gpuP95Ms = Percentile(gpuMs, .95),
                            nativeFrames = native,
                            canvasFrames = wallMs.Count - native,
                            holdTransitions = holds,
                            holdTransitionsNative = nativeHolds,
                            drawingTransitions = changes,
                            drawingTransitionsNative = nativeChanges,
                            verifiedNativeExposures = verified.Count,
                            firstRenderMs,
                            backendRenderMs
                        }));
                    }
                }
            }
            finally
            {
                foreach (var duplicate in duplicates)
                    if (duplicate != null) duplicate.enabled = true;
                manager.StopAnimation();
                manager.TimelineSlideDown(false);
                camera.targetTexture = previousTarget;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [UnityTest]
        public IEnumerator FirstRenderAfterDrawingChange()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Drawing presentation requires a graphics device.");

            const int drawings = 4, size = 256, captureLayer = 30;
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
            manager.ConfigureLegacyAnimationTracks(new List<IReadOnlyList<int>>
            {
                new[] { drawings * FramesPerDrawing }, Enumerable.Repeat(FramesPerDrawing, drawings).ToArray()
            }, new List<bool> { true, true });

            var camera = CreateDrawingCaptureCamera(size, captureLayer, out var target);
            var pixels = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            var canvases = new CanvasScript[drawings];
            var layers = new Dictionary<MeshRenderer, int>();
            NativeImmRenderer nativeCamera = null;
            try
            {
                for (int i = 0; i < drawings; ++i)
                {
                    canvases[i] = manager.GetOrCreateContentCanvas(Track, i * FramesPerDrawing);
                    AddStroke(canvases[i], camera, i * 2, 27);
                    foreach (var renderer in canvases[i].GetComponentsInChildren<MeshRenderer>(true))
                    {
                        layers.Add(renderer, renderer.gameObject.layer);
                        renderer.gameObject.layer = captureLayer;
                    }
                }
                var options = new SerializedObject(manager);
                options.FindProperty("m_ImmPaintTrackIndex").intValue = Track;
                options.FindProperty("m_UseImmPaintTrack").boolValue = true;
                options.ApplyModifiedPropertiesWithoutUndo();
                manager.SelectTimelineFrame(Track, 0);
                manager.TimelineSlideDown(true);
                using (var probe = new CameraProbe(camera))
                {
                    yield return probe.Until(() =>
                    {
                        if (nativeCamera == null) nativeCamera = NativeImmRenderer.RetainForCapture(camera);
                        return nativeCamera != null && !canvases[0].gameObject.activeSelf;
                    });
                    var driver = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", PrivateInstance).GetValue(manager);
                    var document = (ImmDocument)driver.GetType().GetField("_document", PrivateInstance).GetValue(driver);
                    int layer = document.GetLayersManaged().Single(info => info.Type == ImmDocument.LayerType.Paint).Id;
                    var failures = new List<string>();
                    void CheckFirstRender(int frame, string mode)
                    {
                        int drawing = frame / FramesPerDrawing;
                        var paint = document.GetEditableLayerStates().Single(state => state.id == layer);
                        Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var expected));
                        Assert.AreEqual(0, ImmLiveDrawingEdits.GetDrawing(document.DocumentId, layer, paint.drawing, out var actual));
                        bool onCanvas = canvases[drawing].gameObject.activeSelf;
                        int image = ReadDrawingColor(target, pixels, drawings);
                        if (!onCanvas && paint.visible != 0 && Mathf.Approximately(paint.opacity, 1f) &&
                            actual == expected && image == drawing) return;

                        Assert.IsTrue(document.TryGetSpawnAreaSnapshot(null, out var seek));
                        failures.Add($"{mode} frame {frame}, canvas active {onCanvas}, visibility {paint.visible}, " +
                            $"opacity {paint.opacity}, evaluated handle {actual}/{expected}, image {image}/{drawing}, " +
                            $"seek {seek.requestedCommand}/{seek.completedCommand} {seek.commandStatus}");
                    }

                    // Sample each exposure on the first completed camera render, including the loop boundary.
                    var changes = new HashSet<int>();
                    int previous = -1;
                    probe.AfterRender = _ =>
                    {
                        int frame = manager.AppliedFrameForStats;
                        if (frame == previous) return;
                        CheckFirstRender(frame, "play");
                        if (previous >= 0 && frame == (previous + 1) % (drawings * FramesPerDrawing) &&
                            previous / FramesPerDrawing != frame / FramesPerDrawing)
                            changes.Add(frame);
                        previous = frame;
                    };
                    manager.TimelineSlideDown(false);
                    manager.StartAnimation();
                    yield return probe.Until(() => changes.Count == drawings);
                    manager.StopAnimation();
                    manager.TimelineSlideDown(true);
                    foreach (var requests in new[]
                    {
                        new[] { 5 }, new[] { 2 }, new[] { 2 }, new[] { 7 }, new[] { 0 }, new[] { 4, 2 }
                    })
                    {
                        int expectedFrame = requests[requests.Length - 1];
                        bool sampled = false;
                        probe.AfterRender = _ =>
                        {
                            if (sampled) return;
                            Assert.AreEqual(expectedFrame, manager.AppliedFrameForStats);
                            CheckFirstRender(expectedFrame, $"scrub {string.Join(" -> ", requests)}");
                            sampled = true;
                        };
                        // The final pair arrives before a single native update or camera render.
                        foreach (int request in requests)
                            manager.SelectTimelineFrame(Track, request);
                        yield return probe.Until(() => sampled);
                    }
                    Assert.IsEmpty(failures, string.Join(System.Environment.NewLine, failures));
                }
            }
            finally
            {
                manager.StopAnimation();
                manager.TimelineSlideDown(false);
                if (nativeCamera != null) nativeCamera.Release();
                foreach (var pair in layers)
                    if (pair.Key != null) pair.Key.gameObject.layer = pair.Value;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(pixels);
                UnityEngine.Object.Destroy(camera.gameObject);
            }
        }

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator RecolorAndUndo64Strokes() => MeasureDenseEdits(64);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator RecolorAndUndo1024Strokes() => MeasureDenseEdits(1024);

        [UnityTest]
        public IEnumerator RecolorAndUndoStroke128() => MeasureDenseEdits(1024, 128);

        [UnityTest]
        public IEnumerator RecolorAndUndoTwoStrokesInOneImmRevision() =>
            MeasureDenseEdits(1024, 128, ColorEdit.RepaintSelection);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator TintAndClearOnHeldImmDrawing() => MeasureDenseEdits(1024, 128, ColorEdit.Tint);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator AppendAndUndoOnHeldImmDrawing() => MeasureDenseEdits(1024, append: true);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator ConsecutiveAppendsAndUndoOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, append: true, consecutive: true);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator EraseAndUndoOnHeldImmDrawing() => MeasureDenseEdits(1024, 512, erase: true);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator TransformAndUndoOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, 128, geometryEdit: GeometryEdit.Transform);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator ReshapeAndUndoOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, 128, geometryEdit: GeometryEdit.Reshape);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator ReshapeSingleStrokeAndUndoOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, 128, geometryEdit: GeometryEdit.ReshapeSingle);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator SnipAndJoinOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, 128, geometryEdit: GeometryEdit.Splice);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator CropAndUndoOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, 128, geometryEdit: GeometryEdit.Crop);

        private enum ColorEdit { Repaint, RepaintSelection, Tint }

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator ResizeAndRebrushOnHeldImmDrawing() =>
            MeasureDenseEdits(1024, 128, geometryEdit: GeometryEdit.Repaint);

        private enum GeometryEdit { None, Transform, Reshape, ReshapeSingle, Splice, Crop, Repaint }

        private enum SelectionEdit { None, Delete, Duplicate }

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator DeleteSelectionAndUndoOnHeldImmDrawing() => MeasureDenseEdits(1024, 128, selectionEdit: SelectionEdit.Delete);

        [UnityTest, Category("AnimationPerformance")]
        public IEnumerator DuplicateSelectionAndUndoOnHeldImmDrawing() => MeasureDenseEdits(1024, 128, selectionEdit: SelectionEdit.Duplicate);

        private static IEnumerator MeasureDenseEdits(int strokes, int ordinal = 0,
            ColorEdit colorEdit = ColorEdit.Repaint,
            bool append = false, bool consecutive = false, bool erase = false,
            GeometryEdit geometryEdit = GeometryEdit.None, SelectionEdit selectionEdit = SelectionEdit.None)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Edit presentation requires a graphics device.");

            bool batch = colorEdit == ColorEdit.RepaintSelection;
            const int captureLayer = 30;
            var manager = App.Scene.animationUI_manager;
            manager.StartTimeline();
            manager.ConfigureDrawingRenderProxiesForTests(enabled: false);
            manager.ConfigureLegacyAnimationTracks(new List<IReadOnlyList<int>> { new[] { 2 }, new[] { 2 } },
                new List<bool> { true, true });
            var canvas = manager.GetOrCreateContentCanvas(Track, 0);
            var camera = CreateDrawingCaptureCamera(256, captureLayer, out var target);
            var pixels = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            var layers = new Dictionary<MeshRenderer, int>();
            var duplicates = UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None)
                .Where(system => system.isActiveAndEnabled && system != EventSystem.current).ToArray();
            NativeImmRenderer nativeCamera = null;
            try
            {
                foreach (var duplicate in duplicates) duplicate.enabled = false;
                Stroke stroke = null;
                Stroke secondStroke = null;
                if (append)
                    AddStroke(canvas, camera, 0, 0, new Vector2(-.30f, .23f));
                else if (ordinal == 0)
                    stroke = AddStroke(canvas, camera, 0, 0, new Vector2(0, -.03f));
                else
                    secondStroke = AddStroke(canvas, camera, 0, 0, new Vector2(-.30f, .23f),
                        colorEdit != ColorEdit.Repaint || geometryEdit != GeometryEdit.None || selectionEdit != SelectionEdit.None
                            ? Quill.BRUSH_QUILL_CUBE : Quill.BRUSH_QUILL_CYLINDER);
                // The other strokes are visible on both sides of the camera's central readback area.
                // Both sizes contain the same isolated, 16-point stroke at the center.
                for (int i = 1; i < strokes; ++i)
                {
                    float x = (i % 32 - 15.5f) * .014f;
                    float y = (i / 32 - 15.5f) * .017f;
                    if (i == ordinal)
                    {
                        stroke = AddStroke(canvas, camera, 0, i, new Vector2(0, -.03f));
                        if (geometryEdit == GeometryEdit.Splice)
                        {
                            // Another stroke starts between the halves. Joining with the second
                            // half as the survivor must move it back ahead of that neighbor.
                            for (int j = PointsPerStroke / 2; j < PointsPerStroke; ++j)
                                stroke.m_ControlPoints[j].m_TimestampMs += 32;
                            stroke.m_ControlPointsToDrop[PointsPerStroke - 3] = true;
                            stroke.Uncreate();
                            stroke.Recreate();
                        }
                        continue;
                    }
                    if (ordinal != 0 && x < 0 && y > .09f) y -= .25f;
                    var brush = ordinal != 0 && (i % 2 == 1) ? Quill.BRUSH_QUILL_CUBE : Quill.BRUSH_QUILL_CYLINDER;
                    AddStroke(canvas, camera, 0, i, new Vector2(x + Mathf.Sign(x) * .15f, y), brush);
                }
                if (!append) Assert.IsNotNull(stroke);
                void CheckSecondStroke(int editedColor)
                {
                    if (ordinal != 0)
                        Assert.AreEqual(batch ? editedColor : 0,
                            ReadDrawingColor(target, pixels, 3, new Vector2Int(15, 170)),
                            batch ? "Stroke 0 must update in the same render as stroke 128."
                                : $"Stroke 0 must stay red while stroke {ordinal} changes.");
                }
                foreach (var renderer in canvas.GetComponentsInChildren<MeshRenderer>(true))
                {
                    layers.Add(renderer, renderer.gameObject.layer);
                    renderer.gameObject.layer = captureLayer;
                }
                var options = new SerializedObject(manager);
                options.FindProperty("m_ImmPaintTrackIndex").intValue = Track;
                options.FindProperty("m_UseImmPaintTrack").boolValue = true;
                options.ApplyModifiedPropertiesWithoutUndo();
                manager.SelectTimelineFrame(Track, 0);
                manager.TimelineSlideDown(true);
                using (var probe = new CameraProbe(camera))
                {
                    yield return probe.Until(() =>
                    {
                        if (nativeCamera == null) nativeCamera = NativeImmRenderer.RetainForCapture(camera);
                        return nativeCamera != null && !canvas.gameObject.activeSelf;
                    });
                    var driver = typeof(AnimationUI_Manager).GetField("m_ImmPlayer", PrivateInstance).GetValue(manager);
                    var document = (ImmDocument)driver.GetType().GetField("_document", PrivateInstance).GetValue(driver);
                    int layer = document.GetLayersManaged().Single(info => info.Type == ImmDocument.LayerType.Paint).Id;
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, 0, out var handle));
                    yield return probe.Until(() => true);
                    Assert.AreEqual(append ? -1 : 0, ReadDrawingColor(target, pixels, 3),
                        "The center must show the original drawing before the edit.");
                    if (append || erase)
                    {
                        Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, 1, out var held));
                        Assert.AreEqual(handle, held, "Both frames initially hold the same drawing.");
                    }
                    // At both densities the lower left contains only unchanged, red strokes.
                    void CheckNeighborPixels() => Assert.AreEqual(0,
                        ReadDrawingColor(target, pixels, 3, new Vector2Int(18, 34)), "Neighboring strokes disappeared or changed color.");
                    CheckNeighborPixels();
                    CheckSecondStroke(0);
                    var committingColors = driver.GetType().GetField("_committingColors", PrivateInstance);
                    if (colorEdit == ColorEdit.Tint)
                    {
                        yield return CheckTint(manager, probe, target, pixels, document, layer, handle,
                            stroke, secondStroke, ordinal, CheckNeighborPixels, () => (bool)committingColors.GetValue(driver));
                        yield break;
                    }
                    var committingTail = driver.GetType().GetField("_committingTailEdit", PrivateInstance);
                    if (append) Assert.IsNotNull(committingTail);
                    var committingSection = driver.GetType().GetField("_committingSectionEdit", PrivateInstance);
                    if (erase || geometryEdit != GeometryEdit.None || selectionEdit != SelectionEdit.None)
                        Assert.IsNotNull(committingSection);
                    if (selectionEdit != SelectionEdit.None)
                    {
                        yield return CheckSelectionMembership(manager, camera, probe, target, pixels, document,
                            layer, handle, new[] { stroke, secondStroke }, CheckNeighborPixels,
                            () => (bool)committingSection.GetValue(driver), selectionEdit == SelectionEdit.Duplicate);
                        yield break;
                    }
                    if (geometryEdit == GeometryEdit.Repaint)
                    {
                        yield return CheckBrushEdits(manager, probe, target, pixels, document, layer, handle,
                            stroke, secondStroke, ordinal, CheckNeighborPixels, () => (bool)committingSection.GetValue(driver));
                        yield break;
                    }
                    if (geometryEdit == GeometryEdit.Crop)
                    {
                        yield return CheckCrop(manager, probe, target, pixels, document, layer, handle,
                            stroke, ordinal, CheckNeighborPixels, () => (bool)committingSection.GetValue(driver));
                        yield break;
                    }
                    if (geometryEdit == GeometryEdit.Splice)
                    {
                        yield return CheckSnipAndJoin(manager, probe, target, pixels, document, layer, handle,
                            stroke, ordinal, CheckNeighborPixels, () => (bool)committingSection.GetValue(driver));
                        yield break;
                    }
                    if (geometryEdit != GeometryEdit.None)
                    {
                        yield return CheckGeometryEdits(manager, camera, probe, target, pixels, document,
                            layer, handle, new[] { stroke, secondStroke }, CheckNeighborPixels,
                            () => (bool)committingSection.GetValue(driver), geometryEdit);
                        yield break;
                    }
                    if (consecutive)
                    {
                        yield return CheckConsecutiveAppends(manager, canvas, camera, probe, target, document,
                            layer, handle, strokes, CheckNeighborPixels, () => (bool)committingTail.GetValue(driver));
                        yield break;
                    }

                    using var projection = append || erase
                        ? Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker,
                            capacity: 32)
                        : default;
                    using var incrementalProjection = append || erase
                        ? Unity.Profiling.ProfilerRecorder.StartNew(append ? ImmAnimationTrackSnapshot.TailProjectionMarker :
                            ImmAnimationTrackSnapshot.MembershipProjectionMarker, capacity: 32)
                        : default;
                    if (append || erase)
                        Assert.IsTrue(projection.Valid && incrementalProjection.Valid, "Projection markers must be registered.");
                    for (int sample = 0; sample <= (batch ? 0 : 5); ++sample)
                    {
                        foreach (bool undo in new[] { false, true })
                        {
                            string operation = undo ? "undo" : erase ? (sample == 0 ? "erase" : "redo") :
                                append ? "append" : "recolor";
                            int expectedColor = undo ? (append ? -1 : 0) : (erase ? -1 : 2); // Empty, red, or blue.
                            ulong prior = Presented(document);
                            manager.TimelineSlideDown(false);
                            var selection = SelectionManager.m_Instance;
                            Stroke[] selected = null;
                            if (batch && !undo)
                            {
                                selected = new[] { stroke, secondStroke };
                                selection.SelectStrokes(selected, preserveTool: true);
                                yield return null; // Let the paused editor process the active selection before repainting.
                                Assert.AreEqual(App.Scene.SelectionCanvas, stroke.Canvas);
                                Assert.AreEqual(App.Scene.SelectionCanvas, secondStroke.Canvas);
                            }
                            Debug.Log($"[OB_IMM_DENSE_BEGIN] {JsonConvert.SerializeObject(new { strokes, ordinal, operation, sample, markerTicks = Stopwatch.GetTimestamp(), frequency = Stopwatch.Frequency })}");
                            if (projection.Valid)
                            {
                                projection.Reset();
                                projection.Start();
                            }
                            if (incrementalProjection.Valid)
                            {
                                incrementalProjection.Reset();
                                incrementalProjection.Start();
                            }
                            long startTicks = Stopwatch.GetTimestamp();
                            double start = (double)startTicks / Stopwatch.Frequency;
                            bool sawNativeSectionCommit = false;
                            if (undo) SketchMemoryScript.m_Instance.StepBack();
                            else if (append)
                            {
                                if (stroke != null)
                                {
                                    SketchMemoryScript.m_Instance.StepForward();
                                }
                                else
                                {
                                    stroke = CreateStroke(canvas.transform, camera, 0, strokes, new Vector2(0, -.03f));
                                    stroke.m_Color = Color.blue;
                                    // A new stroke is created on its owning canvas by the pointer.
                                    stroke.m_IntendedCanvas = canvas;
                                    stroke.Recreate();
                                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(new BrushStrokeCommand(stroke));
                                    SketchMemoryScript.m_Instance.MemoryListAdd(stroke);
                                    foreach (var renderer in canvas.GetComponentsInChildren<MeshRenderer>(true))
                                    {
                                        if (layers.TryAdd(renderer, renderer.gameObject.layer))
                                            renderer.gameObject.layer = captureLayer;
                                    }
                                }
                            }
                            else if (erase)
                            {
                                var memory = SketchMemoryScript.m_Instance;
                                if (sample == 0)
                                {
                                    // The eraser queues its command for SketchMemoryScript to record during Update.
                                    // The queued erase can reach IMM while the canvas still owns the preview.
                                    probe.AfterRender = _ => sawNativeSectionCommit |= (bool)committingSection.GetValue(driver);
                                    memory.MemorizeDeleteSelection(stroke);
                                    yield return probe.Until(() => !stroke.IsGeometryEnabled);
                                }
                                else memory.StepForward();
                            }
                            else if (batch)
                            {
                                var pointer = PointerManager.m_Instance;
                                var previousColor = pointer.PointerColor;
                                try
                                {
                                    pointer.PointerColor = Color.blue;
                                    SketchMemoryScript.m_Instance.RepaintSelected(
                                        rebrush: false, recolor: true, resize: false, jitter: false);
                                }
                                finally
                                {
                                    pointer.PointerColor = previousColor;
                                    selection.DeselectStrokes(selected);
                                }
                            }
                            else SketchMemoryScript.m_Instance.PerformAndRecordCommand(new RepaintStrokeCommand(stroke,
                                Color.blue, stroke.m_BrushGuid, stroke.m_BrushSize));
                            double commandMs = (Now - start) * 1000;
                            manager.TimelineSlideDown(true);

                            double? requestedMs = null, preparedMs = null, presentedMs = null, firstCanvasMs = null, nativeMs = null;
                            int? requestedRender = null, preparedRender = null, presentedRender = null;
                            int renders = 0;
                            ulong finalRevision = 0;
                            bool sawColorCommit = false;
                            bool sawNativeTailCommit = false;
                            probe.AfterRender = stamp =>
                            {
                                if (nativeMs.HasValue) return;
                                if (batch) sawColorCommit |= (bool)committingColors.GetValue(driver);
                                if (append) sawNativeTailCommit |= (bool)committingTail.GetValue(driver);
                                if (erase) sawNativeSectionCommit |= (bool)committingSection.GetValue(driver);
                                ++renders;
                                double elapsed = (stamp - start) * 1000;
                                Assert.AreEqual(0, ImmLiveDrawingEdits.GetRevisions(document.DocumentId, out var revisions));
                                if (revisions.Requested > prior) { requestedMs ??= elapsed; requestedRender ??= renders; }
                                if (revisions.Prepared > prior) { preparedMs ??= elapsed; preparedRender ??= renders; }
                                if (revisions.Presented > prior) { presentedMs ??= elapsed; presentedRender ??= renders; }
                                if (canvas.gameObject.activeSelf)
                                {
                                    if (!firstCanvasMs.HasValue && sample == 0)
                                    {
                                        Assert.AreEqual(expectedColor, ReadDrawingColor(target, pixels, 3), $"First canvas {operation} render.");
                                        CheckNeighborPixels();
                                        CheckSecondStroke(expectedColor);
                                    }
                                    firstCanvasMs ??= elapsed;
                                    return;
                                }
                                Assert.Greater(revisions.Presented, prior, $"IMM owned a stale {operation} render.");
                                nativeMs = elapsed;
                                finalRevision = revisions.Presented;
                                if (batch)
                                {
                                    Assert.AreEqual(prior + 1, finalRevision, "Both colors must present in one revision.");
                                    Assert.IsTrue(sawColorCommit, "Use the native color batch API.");
                                }
                                var paint = document.GetEditableLayerStates().Single(state => state.id == layer);
                                Assert.AreEqual(0, ImmLiveDrawingEdits.GetDrawing(document.DocumentId, layer, paint.drawing, out var actual));
                                Assert.AreEqual(handle, actual, $"Drawing identity after {operation}.");
                                if (append || erase)
                                {
                                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, 1, out var held));
                                    Assert.AreEqual(handle, held, $"Held frame mapping after {operation}.");
                                }
                                Assert.AreNotEqual(0, paint.visible);
                                Assert.That(paint.opacity, Is.EqualTo(1f).Within(.001f));
                                Assert.AreEqual(expectedColor, ReadDrawingColor(target, pixels, 3), $"First IMM {operation} render.");
                                if (sample == 0 || erase) CheckSecondStroke(expectedColor);
                                if (sample == 0 || erase) CheckNeighborPixels();
                            };
                            yield return probe.Until(() => nativeMs.HasValue);
                            probe.AfterRender = null;
                            double? fullProjectionMs = ReadProjectionMilliseconds(projection);
                            double? incrementalProjectionMs = ReadProjectionMilliseconds(incrementalProjection);
                            if (append || erase)
                            {
                                Assert.AreEqual(prior + 1, finalRevision, $"{operation} must present in one revision.");
                                Assert.IsNull(fullProjectionMs, $"Full drawing projection during {operation}.");
                                Assert.IsNotNull(incrementalProjectionMs, $"Expected projection reuse during {operation}.");
                            }
                            if (append || erase)
                                Assert.IsTrue(append ? sawNativeTailCommit : sawNativeSectionCommit,
                                    $"IMM must publish the incremental native {operation}.");
                            var result = new
                            {
                                strokes,
                                ordinal,
                                fullProjectionMs,
                                tailProjectionMs = append ? incrementalProjectionMs : null,
                                membershipProjectionMs = erase ? incrementalProjectionMs : null,
                                operation,
                                sample,
                                startTicks,
                                frequency = Stopwatch.Frequency,
                                commandMs,
                                requestedMs,
                                requestedRender,
                                preparedMs,
                                preparedRender,
                                presentedMs,
                                presentedRender,
                                firstVisibleMs = firstCanvasMs ?? nativeMs,
                                firstCanvasMs,
                                nativeMs,
                                renders,
                                handle,
                                prior,
                                finalRevision
                            };
                            string marker = append ? "OB_IMM_APPEND_BASELINE" : erase ? "OB_IMM_ERASE" : "OB_IMM_DENSE_EDIT";
                            Debug.Log($"[{marker}] {JsonConvert.SerializeObject(result)}");
                        }
                    }
                }
            }
            finally
            {
                manager.TimelineSlideDown(false);
                if (nativeCamera != null) nativeCamera.Release();
                foreach (var duplicate in duplicates)
                    if (duplicate != null) duplicate.enabled = true;
                foreach (var pair in layers)
                    if (pair.Key != null) pair.Key.gameObject.layer = pair.Value;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(pixels);
                UnityEngine.Object.Destroy(camera.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator PlayFromControlPointsAndMaterializeOneDrawing()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Native paint presentation requires a graphics device.");

            const int drawingCount = 4;
            var source = new Stroke[drawingCount][];
            var paint = new ImmLivePaintTrack.Drawing[drawingCount];
            var frames = new long[drawingCount * FramesPerDrawing];
            var space = App.Scene.transform;
            var camera = CreateDrawingCaptureCamera(256, 30, out var target);
            var pixels = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            int frame = 0;
            ImmPlayerManager manager = null;
            NativeImmRenderer registration = null, capture = null;
            ImmLivePaintTrack player = null;
            CanvasScript editCanvas = null;
            void Prepare() => player.PrepareFrame(frame);
            try
            {
                for (int i = 0; i < drawingCount; ++i)
                {
                    source[i] = Enumerable.Range(0, StrokesPerDrawing)
                        .Select(j => CreateStroke(space, camera, i * 2, j)).ToArray();
                    Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectDrawing(i + 1, 0, source[i], out paint[i]));
                    for (int j = 0; j < FramesPerDrawing; ++j) frames[i * FramesPerDrawing + j] = i + 1;
                }

                Assert.IsTrue(AnimationUI_Manager.TryRetainForAnimation(out manager, out registration));
                capture = NativeImmRenderer.RetainForCapture(camera);
                Assert.IsNotNull(capture);
                player = new ImmLivePaintTrack(manager, 8);
                player.SetTrack(paint, frames);
                manager.BeforeGlobalWork += Prepare;
                using (var probe = new CameraProbe(camera))
                {
                    bool presented = false;
                    probe.BeforeRender = () => presented = player.TryPresent(frame, space.localToWorldMatrix);
                    yield return probe.Until(() =>
                    {
                        Assert.IsNull(player.Error);
                        return presented && ReadDrawingColor(target, pixels, drawingCount) == 0;
                    });

                    // Sample the first render after each playhead change, including a hold and a loop.
                    foreach (int requested in new[] { 1, 2, 4, 6, 0 })
                    {
                        frame = requested;
                        int? firstColor = null;
                        probe.AfterRender = _ => firstColor ??= ReadDrawingColor(target, pixels, drawingCount);
                        yield return probe.Until(() => firstColor.HasValue);
                        Assert.IsTrue(presented, $"IMM did not own the first render of frame {frame}.");
                        Assert.AreEqual(frame / FramesPerDrawing, firstColor, $"Wrong pixels at frame {frame}.");
                    }
                    probe.AfterRender = null;
                    Assert.IsTrue(source.SelectMany(s => s).All(s => s.Canvas == null && s.m_Type == Stroke.Type.NotCreated));

                    // Open only drawing 0 for an edit. Its peers retain only their authoring data.
                    probe.BeforeRender = null;
                    player.Hide();
                    editCanvas = App.Scene.AddCanvas();
                    var edited = source[0];
                    foreach (var stroke in edited) stroke.Recreate(canvas: editCanvas);
                    editCanvas.BatchManager.FlushMeshUpdates();
                    var meshes = editCanvas.BatchManager.AllBatches()
                        .Select(b => b.GetComponent<MeshFilter>().sharedMesh).Distinct().ToArray();
                    Assert.IsNotEmpty(meshes);
                    Assert.IsTrue(edited.All(s => s.IsGeometryEnabled));
                    Assert.IsTrue(source.Skip(1).SelectMany(s => s).All(s => s.Canvas == null));
                    foreach (var batch in editCanvas.BatchManager.AllBatches()) batch.gameObject.layer = 30;
                    camera.Render();
                    Assert.AreEqual(0, ReadDrawingColor(target, pixels, drawingCount), "Editable canvas pixels.");
                    UnityEngine.Debug.Log($"[OB_IMM_DRAWING_RESIDENCY] {drawingCount} drawings, " +
                        $"{drawingCount * StrokesPerDrawing} strokes, 0 playback canvases or Unity brush meshes. " +
                        $"Editing one drawing created {meshes.Length} meshes " +
                        $"({meshes.Sum(m => UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(m))} bytes).");

                    foreach (var stroke in edited)
                    {
                        stroke.m_Color = Color.blue;
                        stroke.Uncreate();
                        stroke.SetParent(null);
                    }
                    editCanvas.BatchManager.ResetPools();
                    UnityEngine.Object.Destroy(editCanvas.gameObject);
                    editCanvas = null;
                    int closedAt = Time.frameCount;
                    yield return probe.Until(() => Time.frameCount >= closedAt + 2);
                    Assert.IsTrue(meshes.All(m => m == null), "Closing the drawing retained its Unity meshes.");
                    var updated = (ImmLivePaintTrack.Drawing[])paint.Clone();
                    Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectDrawing(1, 1, edited, out updated[0]));
                    player.SetTrack(updated, frames);
                    probe.BeforeRender = () => presented = player.TryPresent(frame, space.localToWorldMatrix);
                    yield return probe.Until(() =>
                    {
                        Assert.IsNull(player.Error);
                        return presented && ReadDrawingColor(target, pixels, 3) == 2;
                    });
                }
            }
            finally
            {
                if (manager != null) manager.BeforeGlobalWork -= Prepare;
                player?.Dispose();
                if (capture != null) capture.Release();
                if (registration != null) registration.Release();
                if (editCanvas != null)
                {
                    foreach (var stroke in source[0].Where(s => s.Canvas == editCanvas))
                    {
                        stroke.Uncreate();
                        stroke.SetParent(null);
                    }
                    editCanvas.BatchManager.ResetPools();
                    UnityEngine.Object.Destroy(editCanvas.gameObject);
                }
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(pixels);
                UnityEngine.Object.Destroy(camera.gameObject);
            }
        }

        private static double? ReadProjectionMilliseconds(Unity.Profiling.ProfilerRecorder recorder)
        {
            if (!recorder.Valid || recorder.Count == 0) return null;
            double nanoseconds = 0;
            for (int i = 0; i < recorder.Count; ++i) nanoseconds += recorder.GetSample(i).Value;
            return nanoseconds > 0 ? nanoseconds / 1e6 : (double?)null;
        }

        private static IEnumerator CheckSelectionMembership(AnimationUI_Manager manager, Camera camera,
            CameraProbe probe, RenderTexture target, Texture2D pixels, ImmDocument document, int layer,
            ulong handle, Stroke[] selected, Action checkNeighbors, Func<bool> committing, bool duplicate)
        {
            var memory = SketchMemoryScript.m_Instance;
            var selection = SelectionManager.m_Instance;
            using var full = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker, capacity: 32);
            using var partial = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.MembershipProjectionMarker, capacity: 32);
            var view = App.Scene.Pose.inverse * TrTransform.FromTransform(camera.transform);
            var translation = view.rotation * Vector3.up * (.24f * view.scale);
            foreach (string operation in new[] { "edit", "undo", "redo" })
            {
                manager.TimelineSlideDown(false);
                ulong prior = Presented(document);
                full.Reset();
                full.Start();
                partial.Reset();
                partial.Start();
                if (operation == "edit")
                {
                    memory.PerformAndRecordCommand(new SelectCommand(selected, null, TrTransform.identity, initial: true));
                    yield return null;
                    if (duplicate)
                    {
                        memory.PerformAndRecordCommand(new DuplicateSelectionCommand(
                            selection.SceneToSelectionTransform(TrTransform.T(translation))));
                        memory.PerformAndRecordCommand(selection.CreateEndSelectionCommand());
                    }
                    else selection.DeleteSelection();
                }
                else
                {
                    // Walk the selection boundary too, so the drawing owns the editable strokes again.
                    for (int i = 0; i < (duplicate ? 3 : 2); ++i)
                    {
                        if (operation == "undo") memory.StepBack();
                        else memory.StepForward();
                    }
                }
                Assert.IsFalse(selection.HasSelection, operation);
                bool sawCommit = false;
                manager.TimelineSlideDown(true);
                probe.AfterRender = _ => sawCommit |= committing();
                yield return probe.Until(() => Presented(document) > prior);
                probe.AfterRender = null;
                Assert.IsTrue(sawCommit, $"Expected one native section edit for {operation}.");
                Assert.AreEqual(prior + 1, Presented(document), operation);
                Assert.IsNull(ReadProjectionMilliseconds(full), $"Full reprojection during {operation}.");
                Assert.IsNotNull(ReadProjectionMilliseconds(partial), $"No selection projection during {operation}.");
                int original = duplicate || operation == "undo" ? 0 : -1;
                Assert.AreEqual(original, ReadDrawingColor(target, pixels, 3), $"Center after {operation}");
                Assert.AreEqual(original, ReadDrawingColor(target, pixels, 3, new Vector2Int(15, 170)),
                    $"Second stroke after {operation}");
                if (duplicate)
                    Assert.AreEqual(operation == "undo" ? -1 : 0,
                        ReadDrawingColor(target, pixels, 3, new Vector2Int(96, 161)), $"Copy after {operation}");
                checkNeighbors();
                for (int frame = 0; frame < 2; ++frame)
                {
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                    Assert.AreEqual(handle, held, $"Held drawing after {operation}");
                }
            }
        }

        private static IEnumerator CheckBrushEdits(AnimationUI_Manager manager, CameraProbe probe,
            RenderTexture target, Texture2D pixels, ImmDocument document, int layer, ulong handle,
            Stroke stroke, Stroke second, int ordinal, Action checkNeighbors, Func<bool> committing)
        {
            var memory = SketchMemoryScript.m_Instance;
            var canvas = stroke.Canvas;
            var neighbor = CurrentStrokes(manager)[ordinal + 1].Points;
            var targets = new List<Stroke> { stroke, second };
            float size = stroke.m_BrushSize;
            using var full = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker, capacity: 32);
            foreach (string edit in new[] { "resize", "rebrush", "widen" })
            foreach (string action in new[] { edit, "undo", "redo" })
            {
                manager.TimelineSlideDown(false);
                ulong prior = Presented(document);
                bool sawCommit = false;
                full.Reset();
                full.Start();
                switch (action)
                {
                    case "resize":
                        var group = new BaseCommand();
                        foreach (var item in targets)
                            new RepaintStrokeCommand(item, item.m_Color, item.m_BrushGuid, size * .6f, group);
                        memory.PerformAndRecordCommand(group);
                        break;
                    case "rebrush":
                        // Swap a cylinder and cube on the selection canvas in one Repaint Selected command.
                        var selection = SelectionManager.m_Instance;
                        selection.SelectStrokes(targets, preserveTool: true);
                        yield return null;
                        Assert.AreEqual(App.Scene.SelectionCanvas, stroke.Canvas);
                        memory.PerformAndRecordCommand(new RepaintStrokeCommand(targets,
                            new List<Color> { Color.blue, Color.green },
                            new List<Guid> { second.m_BrushGuid, stroke.m_BrushGuid },
                            targets.Select(item => item.m_BrushSize).ToList()));
                        selection.DeselectStrokes(targets);
                        break;
                    case "widen":
                        // Changing the packing scale requires a native upload, but still reuses projections.
                        memory.PerformAndRecordCommand(new RepaintStrokeCommand(stroke, stroke.m_Color,
                            stroke.m_BrushGuid, size * 2));
                        break;
                    case "undo": memory.StepBack(); break;
                    case "redo": memory.StepForward(); break;
                }
                manager.TimelineSlideDown(true);
                probe.AfterRender = _ => sawCommit |= committing();
                yield return probe.Until(() => Presented(document) > prior && !canvas.gameObject.activeSelf);
                probe.AfterRender = null;
                string label = $"{edit} {action}";
                Assert.AreEqual(edit != "widen", sawCommit, $"Native section edit during {label}");
                Assert.AreEqual(prior + 1, Presented(document), label);
                Assert.IsNull(ReadProjectionMilliseconds(full), $"Full projection during {label}");
                var current = CurrentStrokes(manager);
                Assert.AreSame(neighbor, current[ordinal + 1].Points, label);
                foreach (var item in targets)
                {
                    Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(item, out var expected, out _));
                    var actual = current[item == stroke ? ordinal : 0];
                    Assert.AreEqual(expected.Brush, actual.Brush, label);
                    CollectionAssert.AreEqual(expected.Points, actual.Points, label);
                }
                bool swapped = edit == "widen" || (edit == "rebrush" && action != "undo");
                Assert.AreEqual(swapped ? 2 : 0, ReadDrawingColor(target, pixels, 3), label);
                Assert.AreEqual(swapped ? 1 : 0, ReadDrawingColor(target, pixels, 3, new Vector2Int(15, 170)), label);
                checkNeighbors();
                for (int frame = 0; frame < 2; ++frame)
                {
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                    Assert.AreEqual(handle, held, label);
                }
            }
        }

        private static IEnumerator CheckTint(AnimationUI_Manager manager, CameraProbe probe,
            RenderTexture target, Texture2D pixels, ImmDocument document, int layer, ulong handle,
            Stroke stroke, Stroke second, int ordinal, Action checkNeighbors, Func<bool> committing)
        {
            var memory = SketchMemoryScript.m_Instance;
            var canvas = stroke.Canvas;
            var neighbor = CurrentStrokes(manager)[ordinal + 1].Points;
            var colors = Enumerable.Repeat<Color32?>(null, PointsPerStroke).ToList();
            var blue = Enumerable.Repeat<Color32?>((Color32)Color.blue, PointsPerStroke).ToList();
            using var full = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker, capacity: 32);
            foreach (var (action, top, other) in new[] { ("tint", 1, 2), ("undo", 0, 0), ("redo", 1, 2),
                ("clear", 0, 2), ("undo", 1, 2), ("redo", 0, 2) })
            {
                manager.TimelineSlideDown(false);
                ulong prior = Presented(document);
                bool sawCommit = false;
                full.Reset();
                full.Start();
                switch (action)
                {
                    case "tint":
                        // As in TintColorTool, apply samples during the drag and record the group on release.
                        var group = new BaseCommand();
                        colors[PointsPerStroke - 1] = (Color32)Color.blue;
                        var tint = new ModifyStrokePointColorsCommand(stroke, colors, ColorOverrideMode.Replace, group);
                        tint.Redo();
                        for (int i = PointsPerStroke / 2; i < PointsPerStroke; ++i) colors[i] = (Color32)Color.green;
                        tint.UpdateEndState(colors, ColorOverrideMode.Replace);
                        tint.Redo();
                        new ModifyStrokePointColorsCommand(second, blue, ColorOverrideMode.Replace, group).Redo();
                        memory.RecordCommand(group);
                        break;
                    case "clear":
                        memory.PerformAndRecordCommand(new ModifyStrokePointColorsCommand(stroke, null, ColorOverrideMode.None));
                        break;
                    case "undo": memory.StepBack(); break;
                    case "redo": memory.StepForward(); break;
                }
                manager.TimelineSlideDown(true);
                probe.AfterRender = _ => sawCommit |= committing();
                yield return probe.Until(() => Presented(document) > prior && !canvas.gameObject.activeSelf);
                probe.AfterRender = null;
                Assert.IsTrue(sawCommit, $"No native color commit for {action}");
                Assert.AreEqual(prior + 1, Presented(document), action);
                Assert.IsNull(ReadProjectionMilliseconds(full), $"Full projection during {action}");
                var current = CurrentStrokes(manager);
                Assert.AreSame(neighbor, current[ordinal + 1].Points, action);
                Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(stroke, out var expected, out _));
                CollectionAssert.AreEqual(expected.Points, current[ordinal].Points, action);
                // Read the two halves separately so a uniform repaint cannot pass as a tint.
                Assert.AreEqual(top, ReadDrawingColor(target, pixels, 3, new Vector2Int(96, 128)), action);
                Assert.AreEqual(0, ReadDrawingColor(target, pixels, 3, new Vector2Int(96, 64)), action);
                Assert.AreEqual(other, ReadDrawingColor(target, pixels, 3, new Vector2Int(15, 170)), action);
                checkNeighbors();
                for (int frame = 0; frame < 2; ++frame)
                {
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                    Assert.AreEqual(handle, held, action);
                }
            }
        }

        private static IEnumerator CheckCrop(AnimationUI_Manager manager, CameraProbe probe,
            RenderTexture target, Texture2D pixels, ImmDocument document, int layer, ulong handle,
            Stroke stroke, int ordinal, Action checkNeighbors, Func<bool> committing)
        {
            var memory = SketchMemoryScript.m_Instance;
            var canvas = stroke.Canvas;
            var points = stroke.m_ControlPoints;
            var first = canvas.Pose * points[0].m_Pos;
            var last = canvas.Pose * points[points.Length - 1].m_Pos;
            var center = (first + last) * .5f;
            float length = Vector3.Distance(first, last);
            var live = new List<Stroke> { stroke };
            var original = CurrentStrokes(manager);
            var neighbor = original[ordinal + 1].Points;
            using var full = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker, capacity: 32);
            using var partial = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.MembershipProjectionMarker, capacity: 32);
            // Punch a hole, trim both ends in a single command, then remove both pieces.
            foreach (var (action, count) in new[] { ("split", 2), ("undo", 1), ("redo", 2),
                ("trim", 2), ("undo", 2), ("redo", 2), ("remove", 0), ("undo", 2), ("redo", 0) })
            {
                manager.TimelineSlideDown(false);
                ulong prior = Presented(document);
                bool sawCommit = false;
                full.Reset();
                full.Start();
                partial.Reset();
                partial.Start();
                switch (action)
                {
                    case "split": StrokeCropping.CropStrokesToSphere(center, length * .15f, live, false); break;
                    case "trim":
                        // API groups apply immediately and record later. Neither the intermediate
                        // fragments nor the second Redo at recording should cause another revision.
                        var api = ApiManager.Instance;
                        Assert.IsNotNull(api);
                        Assert.IsNull(api.ActiveUndo);
                        api.StartUndo();
                        try
                        {
                            StrokeCropping.CropStrokesToSphere(center, length * .45f, live);
                            StrokeCropping.CropStrokesToSphere(center, length * .4f, live);
                        }
                        finally { api.EndUndo(); }
                        break;
                    case "remove": StrokeCropping.CropStrokesToSphere(center, length, live, false); break;
                    case "undo": memory.StepBack(); break;
                    case "redo": memory.StepForward(); break;
                }
                Assert.AreEqual(count, live.Count, action);
                manager.TimelineSlideDown(true);
                probe.AfterRender = _ => sawCommit |= committing();
                yield return probe.Until(() => Presented(document) > prior && !canvas.gameObject.activeSelf);
                probe.AfterRender = null;
                Assert.IsTrue(sawCommit, $"No native crop edit for {action}");
                Assert.AreEqual(prior + 1, Presented(document), action);
                Assert.IsNull(ReadProjectionMilliseconds(full), $"Full projection during crop {action}");
                Assert.IsNotNull(ReadProjectionMilliseconds(partial), $"Missing crop projection during {action}");
                var current = CurrentStrokes(manager);
                Assert.AreEqual(original.Length - 1 + count, current.Length, action);
                Assert.AreSame(neighbor, current[ordinal + count].Points, action);
                for (int i = 0; i < count; ++i)
                {
                    Assert.IsTrue(ImmAnimationTrackSnapshot.TryProjectStroke(live[i], out var expected, out _));
                    CollectionAssert.AreEqual(expected.Points, current[ordinal + i].Points, action);
                }
                Assert.AreEqual(count == 0 ? -1 : 0, ReadDrawingColor(target, pixels, 3), action);
                checkNeighbors();
                for (int frame = 0; frame < 2; ++frame)
                {
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                    Assert.AreEqual(handle, held, $"Held drawing after crop {action}");
                }
            }
        }

        private static ImmLiveDrawingEdits.Stroke[] CurrentStrokes(AnimationUI_Manager manager)
        {
            var field = typeof(AnimationUI_Manager).GetField("m_ImmSnapshots", PrivateInstance);
            var snapshot = ((Dictionary<int, ImmAnimationTrackSnapshot>)field.GetValue(manager)).Values.Single();
            return snapshot.Drawings.Single(d => d.Id == snapshot.Frames[0]).Strokes;
        }

        private static IEnumerator CheckSnipAndJoin(AnimationUI_Manager manager, CameraProbe probe,
            RenderTexture target, Texture2D pixels, ImmDocument document, int layer, ulong handle,
            Stroke stroke, int ordinal, Action checkNeighbors, Func<bool> committing)
        {
            var memory = SketchMemoryScript.m_Instance;
            var original = CurrentStrokes(manager);
            var neighbor = original[ordinal + 1].Points;
            var points = original[ordinal].Points;
            Stroke second = null;
            using var full = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker, capacity: 32);
            using var partial = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.MembershipProjectionMarker, capacity: 32);
            foreach (string operation in new[] { "snip", "undo snip", "redo snip", "join", "undo join", "redo join" })
            {
                manager.TimelineSlideDown(false);
                ulong prior = Presented(document);
                bool sawCommit = false;
                full.Reset();
                full.Start();
                partial.Reset();
                partial.Start();
                switch (operation)
                {
                    case "snip":
                        var snip = new SnipStrokeCommand(stroke, PointsPerStroke / 2);
                        second = snip.UnlinkedTargets.Other;
                        memory.PerformAndRecordCommand(snip);
                        break;
                    case "join":
                        // Prepend the first half to the second. The survivor changes its start time.
                        memory.PerformAndRecordCommand(new JoinStrokeCommand(second, stroke));
                        break;
                    case "undo snip":
                    case "undo join":
                        memory.StepBack();
                        break;
                    default:
                        memory.StepForward();
                        break;
                }
                manager.TimelineSlideDown(true);
                probe.AfterRender = _ => sawCommit |= committing();
                yield return probe.Until(() => Presented(document) > prior && !stroke.Canvas.gameObject.activeSelf);
                probe.AfterRender = null;
                Assert.IsTrue(sawCommit, $"No native section edit for {operation}");
                Assert.AreEqual(prior + 1, Presented(document), operation);
                Assert.IsNull(ReadProjectionMilliseconds(full), $"Full projection during {operation}");
                Assert.IsNotNull(ReadProjectionMilliseconds(partial), $"Missing splice during {operation}");
                bool split = operation == "snip" || operation == "redo snip" || operation == "undo join";
                var current = CurrentStrokes(manager);
                Assert.AreEqual(original.Length + (split ? 1 : 0), current.Length, operation);
                Assert.AreSame(neighbor, current[ordinal + 1].Points, operation);
                var restored = split
                    ? current[ordinal].Points.Concat(current[ordinal + 2].Points)
                    : current[ordinal].Points;
                // Join restores all control points. Undo restores the split stroke's drop mask.
                if (operation == "join" || operation == "redo join")
                    Assert.AreEqual(PointsPerStroke, current[ordinal].Points.Length, operation);
                else
                    CollectionAssert.AreEqual(points.Select(p => p.Position), restored.Select(p => p.Position), operation);
                if (second.IsGeometryEnabled)
                {
                    // Request a save snapshot on both sides of every edit to exercise the cache.
                    CollectionAssert.AreEqual(second.m_ControlPoints, second.GetCopyForSaveThread().m_ControlPoints,
                        $"Saved points after {operation}");
                }
                Assert.AreEqual(0, ReadDrawingColor(target, pixels, 3), operation);
                checkNeighbors();
                for (int frame = 0; frame < 2; ++frame)
                {
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                    Assert.AreEqual(handle, held, $"Held drawing after {operation}");
                }
            }
        }

        private static PointerManager.ControlPoint[] BendStroke(Stroke stroke, TrTransform view, Vector3 offset)
        {
            // Equal arc lengths keep the transported orientations aligned with the section planes.
            var original = stroke.m_ControlPoints;
            var points = (PointerManager.ControlPoint[])original.Clone();
            var center = (original[0].m_Pos + original[original.Length - 1].m_Pos) * .5f;
            const float halfAngle = 1.1f;
            float radius = .03f * view.scale / Mathf.Sin(halfAngle);
            for (int j = 0; j < points.Length; ++j)
            {
                float angle = halfAngle * (2f * j / (points.Length - 1) - 1f);
                var arc = new Vector3(Mathf.Cos(angle) - Mathf.Cos(halfAngle), Mathf.Sin(angle), 0);
                points[j].m_Pos = center + offset + view.rotation * (arc * radius);
            }
            StrokeSculptInfluence.TransportOrientations(original, points);
            return points;
        }

        private static void ReshapeStrokes(Stroke[] strokes, TrTransform view, Vector3 translation)
        {
            // Mirror a drag with two successive samples and one undo group.
            var gesture = new BaseCommand();
            for (int i = 0; i < strokes.Length; ++i)
            {
                var stroke = strokes[i];
                Vector3 offset = i == 0 ? translation : -translation;
                var end = BendStroke(stroke, view, offset);
                var command = new ModifyStrokePointsCommand(stroke, BendStroke(stroke, view, offset * .5f), gesture);
                command.Redo();
                command.UpdateEndPoints(end);
                command.Redo();
            }
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(gesture);
        }

        private static IEnumerator CheckGeometryEdits(AnimationUI_Manager manager, Camera camera,
            CameraProbe probe, RenderTexture target, Texture2D pixels, ImmDocument document, int layer,
            ulong handle, Stroke[] selected, Action checkNeighbors, Func<bool> committing, GeometryEdit edit)
        {
            var memory = SketchMemoryScript.m_Instance;
            var selection = SelectionManager.m_Instance;
            using var full = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.FullProjectionMarker, capacity: 32);
            using var partial = Unity.Profiling.ProfilerRecorder.StartNew(ImmAnimationTrackSnapshot.TransformProjectionMarker, capacity: 32);
            var view = App.Scene.Pose.inverse * TrTransform.FromTransform(camera.transform);
            Vector3 translation = view.rotation * Vector3.up * (.24f * view.scale);
            var operations = edit != GeometryEdit.Transform
                ? new[] { "reshape", "undo", "redo" }
                : new[] { "transform", "undo", "redo", "deselect" };
            foreach (string operation in operations)
            {
                manager.TimelineSlideDown(false);
                if (operation == "transform" || operation == "deselect")
                {
                    selection.SelectStrokes(selected, preserveTool: true);
                    yield return null;
                }
                ulong prior = Presented(document);
                bool sawCommit = false;
                Assert.IsTrue(full.Valid && partial.Valid);
                full.Reset();
                full.Start();
                partial.Reset();
                partial.Start();
                if (operation == "reshape")
                {
                    if (edit == GeometryEdit.ReshapeSingle)
                        memory.PerformAndRecordCommand(new ModifyStrokePointsCommand(selected[0],
                            BendStroke(selected[0], view, translation)));
                    else
                        ReshapeStrokes(selected, view, translation);
                }
                else if (operation == "transform")
                {
                    // Rotate around the isolated center stroke, shrink both strokes and move them up.
                    var delta = TrTransform.TRS(translation,
                        Quaternion.AngleAxis(-90, view.rotation * Vector3.forward), .75f);
                    memory.PerformAndRecordCommand(new TransformItemsCommand(selected, null, delta,
                        view * new Vector3(0, 0, 1.5f)));
                    selection.DeselectStrokes(selected);
                }
                else if (operation == "deselect")
                {
                    // The selection widget moves its canvas. The transform is baked on deselection.
                    selection.SelectionTransform = selection.SceneToSelectionTransform(TrTransform.T(-translation));
                    memory.PerformAndRecordCommand(selection.CreateEndSelectionCommand());
                }
                else if (operation == "undo") memory.StepBack();
                else memory.StepForward();
                manager.TimelineSlideDown(true);
                probe.AfterRender = _ => sawCommit |= committing();
                yield return probe.Until(() => Presented(document) > prior && !selected[0].Canvas.gameObject.activeSelf);
                probe.AfterRender = null;
                Assert.IsTrue(sawCommit, $"Expected one native replacement batch for {operation}.");
                Assert.AreEqual(prior + 1, Presented(document), operation);
                Assert.IsNull(ReadProjectionMilliseconds(full), $"Full reprojection during {operation}.");
                Assert.IsNotNull(ReadProjectionMilliseconds(partial), $"No incremental projection during {operation}.");
                bool moved = operation == "transform" || operation == "reshape" || operation == "redo";
                Assert.AreEqual(moved ? -1 : 0, ReadDrawingColor(target, pixels, 3), $"Center after {operation}");
                Assert.AreEqual(moved ? 0 : -1, ReadDrawingColor(target, pixels, 3, new Vector2Int(96, 161)),
                    $"Destination after {operation}");
                Assert.AreEqual(operation == "undo" || edit == GeometryEdit.ReshapeSingle ? 0 : -1,
                    ReadDrawingColor(target, pixels, 3, new Vector2Int(15, 170)),
                    $"Second stroke after {operation}");
                checkNeighbors();
                for (int frame = 0; frame < 2; ++frame)
                {
                    Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                    Assert.AreEqual(handle, held, $"Held drawing after {operation}");
                }
            }
        }

        private static IEnumerator CheckConsecutiveAppends(AnimationUI_Manager manager, CanvasScript canvas,
            Camera camera, CameraProbe probe, RenderTexture target, ImmDocument document, int layer,
            ulong handle, int strokes, Action checkNeighborPixels, Func<bool> isCommittingTail)
        {
            var left = CreateStroke(canvas.transform, camera, 0, strokes, new Vector2(-.075f, -.03f));
            var right = CreateStroke(canvas.transform, camera, 0, strokes + 1, new Vector2(.075f, -.03f));
            left.m_Color = Color.blue;
            right.m_Color = Color.green;
            // Keep the drawing width scale fixed to exercise the incremental native path.

            var pixels = new Texture2D(24, 24, TextureFormat.RGBA32, false);
            try
            {
                var memory = SketchMemoryScript.m_Instance;
                var steps = new[] { (stroke: left, leftColor: 2, rightColor: -1),
                    (stroke: right, leftColor: 2, rightColor: 1),
                    (stroke: (Stroke)null, leftColor: 2, rightColor: -1),
                    (stroke: (Stroke)null, leftColor: -1, rightColor: -1) };
                for (int i = 0; i < steps.Length; ++i)
                {
                    var (stroke, leftColor, rightColor) = steps[i];
                    ulong prior = Presented(document);
                    manager.TimelineSlideDown(false);
                    if (stroke == null)
                    {
                        memory.StepBack();
                    }
                    else
                    {
                        stroke.m_IntendedCanvas = canvas;
                        stroke.Recreate();
                        memory.PerformAndRecordCommand(new BrushStrokeCommand(stroke));
                        memory.MemoryListAdd(stroke);
                    }
                    manager.TimelineSlideDown(true);

                    bool checkedRender = false;
                    bool sawNativeTailCommit = false;
                    probe.AfterRender = _ =>
                    {
                        if (checkedRender) return;
                        sawNativeTailCommit |= isCommittingTail();
                        ulong presented = Presented(document);
                        if (canvas.gameObject.activeSelf || presented <= prior) return;
                        Assert.IsTrue(sawNativeTailCommit, $"Edit {i + 1} must use the incremental native path.");
                        Assert.AreEqual(prior + 1, presented, $"Edit {i + 1} must present in one revision.");
                        Assert.AreEqual(leftColor, ReadDrawingColor(target, pixels, 3, new Vector2Int(96, 116)),
                            $"Left stroke after edit {i + 1}.");
                        Assert.AreEqual(rightColor, ReadDrawingColor(target, pixels, 3, new Vector2Int(136, 116)),
                            $"Right stroke after edit {i + 1}.");
                        checkNeighborPixels();
                        checkedRender = true;
                    };
                    yield return probe.Until(() => checkedRender);
                    probe.AfterRender = null;

                    for (int frame = 0; frame < 2; ++frame)
                    {
                        Assert.AreEqual(0, ImmLiveDrawingEdits.GetFrameDrawing(document.DocumentId, layer, frame, out var held));
                        Assert.AreEqual(handle, held, $"Frame {frame + 1} changed its held drawing after edit {i + 1}.");
                    }
                }
            }
            finally
            {
                probe.AfterRender = null;
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }


        private static Camera CreateDrawingCaptureCamera(int size, int captureLayer, out RenderTexture target)
        {
            var cameraObject = new GameObject("IMM drawing capture camera");
            var camera = cameraObject.AddComponent<Camera>();
            var gameCamera = App.VrSdk.GetVrCamera();
            camera.CopyFrom(gameCamera);
            camera.transform.SetPositionAndRotation(gameCamera.transform.position, gameCamera.transform.rotation);
            camera.enabled = false;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.orthographic = false;
            camera.fieldOfView = 35;
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 10f;
            camera.allowMSAA = camera.allowHDR = false;
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            camera.cullingMask = 1 << captureLayer;
            target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            camera.targetTexture = target;
            return camera;
        }

        // The four isolated strokes have equally spaced hues and sit at the center of the camera.
        // Read its existing target; rendering again here would miss a one-frame stale drawing.
        private static int ReadDrawingColor(RenderTexture target, Texture2D pixels, int drawings, Vector2Int? origin = null)
        {
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                var corner = origin ?? new Vector2Int((target.width - pixels.width) / 2, (target.height - pixels.height) / 2);
                pixels.ReadPixels(new Rect(corner.x, corner.y, pixels.width, pixels.height), 0, 0, false);
                Vector3 sum = Vector3.zero;
                foreach (Color32 p in pixels.GetRawTextureData<Color32>())
                {
                    if (Math.Max(p.r, Math.Max(p.g, p.b)) - Math.Min(p.r, Math.Min(p.g, p.b)) > 30)
                        sum += new Vector3(p.r, p.g, p.b);
                }
                if (sum == Vector3.zero) return -1;
                sum.Normalize();
                Color.RGBToHSV(new Color(sum.x, sum.y, sum.z), out float hue, out _, out _);
                return Mathf.RoundToInt(hue * drawings) % drawings;
            }
            finally { RenderTexture.active = previous; }
        }


        private static double? Percentile(List<double> values, double fraction)
        {
            if (values.Count == 0) return null;
            var ordered = values.OrderBy(value => value).ToArray();
            return ordered[(int)Math.Ceiling(fraction * ordered.Length) - 1];
        }

        private static ulong Presented(ImmDocument doc)
        {
            Assert.AreEqual(0, ImmLiveDrawingEdits.GetRevisions(doc.DocumentId, out var revisions));
            return revisions.Presented;
        }

        private static Stroke AddStroke(CanvasScript canvas, Camera camera, int drawing, int index,
            Vector2? position = null, string brushGuid = Quill.BRUSH_QUILL_CYLINDER)
        {
            var stroke = CreateStroke(canvas.transform, camera, drawing, index, position, brushGuid);
            stroke.Recreate(canvas: canvas);
            Assert.That(stroke.m_BatchSubset?.m_VertLength, Is.GreaterThan(0));
            SketchMemoryScript.m_Instance.MemoryListAdd(stroke);
            return stroke;
        }

        private static Stroke CreateStroke(Transform local, Camera camera, int drawing, int index,
            Vector2? position = null, string brushGuid = Quill.BRUSH_QUILL_CYLINDER)
        {
            // Each canvas carries a different position and color. The grid fits in the registered camera's view.
            float x = position?.x ?? ((index % 8 - 3.5f) * .08f + drawing * .003f);
            float y = position?.y ?? ((index / 8 - 3.5f) * .08f);
            var forward = local.InverseTransformDirection(camera.transform.up);
            var normal = local.InverseTransformDirection(-camera.transform.forward);
            var rotation = Quaternion.LookRotation(forward, normal);
            var points = new PointerManager.ControlPoint[PointsPerStroke];
            for (int i = 0; i < points.Length; ++i)
            {
                var point = new Vector3(x, y + i * .004f, 1.5f);
                points[i] = new PointerManager.ControlPoint
                {
                    m_Pos = local.InverseTransformPoint(camera.transform.TransformPoint(point)),
                    m_Orient = rotation, m_Pressure = 1, m_TimestampMs = (uint)((drawing * StrokesPerDrawing + index) * 32 + i)
                };
            }
            return new Stroke
            {
                m_BrushGuid = new Guid(brushGuid), m_Color = Color.HSVToRGB(drawing / 8f, .8f, 1),
                m_BrushScale = 1, m_BrushSize = .012f / Mathf.Abs(local.lossyScale.x),
                m_ControlPoints = points, m_ControlPointsToDrop = new bool[points.Length]
            };
        }

        // The test coroutine resumes before LateUpdate. Sample after the playhead, canvas visibility,
        // and native driver have all run; the batch Editor needs an explicit Game camera render.
        private sealed class CameraProbe : IDisposable
        {
            private readonly PlayerLoopSystem original;
            private readonly Camera camera;
            private Exception failure;
            public Action BeforeRender;
            public Action<double> AfterRender;
            public double LastRenderMs { get; private set; }

            internal CameraProbe(Camera camera)
            {
                this.camera = camera;
                original = PlayerLoop.GetCurrentPlayerLoop();
                var loop = original;
                loop.subSystemList = (PlayerLoopSystem[])original.subSystemList.Clone();
                int late = Array.FindIndex(loop.subSystemList, system => system.type == typeof(PreLateUpdate));
                Assert.That(late, Is.GreaterThanOrEqualTo(0));
                var systems = new List<PlayerLoopSystem>(loop.subSystemList[late].subSystemList)
                {
                    new PlayerLoopSystem { type = typeof(CameraProbe), updateDelegate = Tick }
                };
                loop.subSystemList[late].subSystemList = systems.ToArray();
                PlayerLoop.SetPlayerLoop(loop);
            }

            private void Tick()
            {
                if (failure != null) return;
                try
                {
                    BeforeRender?.Invoke();
                    double start = Now;
                    camera.Render();
                    double end = Now;
                    LastRenderMs = (end - start) * 1000;
                    AfterRender?.Invoke(end);
                }
                catch (Exception ex) { failure = ex; }
            }

            internal IEnumerator Until(Func<bool> done)
            {
                double deadline = Now + 45;
                do
                {
                    yield return null;
                    if (failure != null) throw failure;
                    Assert.Less(Now, deadline, "Timed out waiting for the playback benchmark.");
                } while (!done());
            }

            public void Dispose() => PlayerLoop.SetPlayerLoop(original);
        }
    }
}
