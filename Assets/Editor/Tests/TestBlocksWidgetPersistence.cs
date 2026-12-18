// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using NUnit.Framework;
using TiltBrush.MeshEditing;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace TiltBrush
{
    internal class TestBlocksWidgetPersistence
    {
        [UnityTest]
        public IEnumerator ExtrudeUndoDuplicateAndReopenWithoutSourceFile()
        {
            // Main starts XR and account services that can emit errors on a desktop without a headset.
            // Check application readiness explicitly, then enforce normal Unity log assertions for the edit.
            LogAssert.ignoreFailingMessages = true;
            yield return new EnterPlayMode();
            if (SceneManager.GetActiveScene().name != "Main") SceneManager.LoadScene("Main");
            float start = Time.realtimeSinceStartup;
            while (App.CurrentState != App.AppState.Standard)
            {
                Assert.Less(Time.realtimeSinceStartup - start, 90f, "Open Brush startup");
                yield return null;
            }

            LogAssert.ignoreFailingMessages = false;
            yield return CheckPersistenceAndGestures();
        }

        // The EnterPlayMode instruction can reload the domain. Create the iterator that captures
        // the model name and widgets after that reload, so its captured locals survive the test.
        private static IEnumerator CheckPersistenceAndGestures()
        {
            string sourceName = $"BlocksUndo-{Guid.NewGuid():N}.blocks";
            string path = Path.Combine(Application.temporaryCachePath, $"{Guid.NewGuid():N}.tilt");
            try
            {
                var cube = Primitives.AxisAlignedBox(5, Vector3.zero, Vector3.one, 21);
                int face = cube.GetFaces().First().id;
                var document = new PeltzerFile(new Metadata("test", "", ""), 1,
                    new List<PeltzerMaterial> { new PeltzerMaterial(21) }, new List<MMesh> { cube });
                var model = new Model(sourceName);
                model.LoadBlocks(BlocksModelImporter.Write(document), new List<string>());
                Assert.IsFalse(File.Exists(model.GetLocation().AbsolutePath));
                var widget = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.ModelWidgetPrefab);
                widget.Model = model;
                widget.Show(true, false);
                widget.SetCanvas(App.Scene.ActiveCanvas);
                widget.SetSignedWidgetSize(0.5f);
                model.ReleaseFromCatalog();
                var original = widget.GetMeshes().Single().sharedMesh;
                var memory = SketchMemoryScript.m_Instance;
                Assert.IsNull(ModelWidget.LayerBlocksModel(widget.Canvas), "Import alone must not claim the layer");
                widget.ExtrudeBlocksFace(5, face, 0.5f);
                memory.StepBack();
                Assert.IsNull(widget.EditableBlocksDocument);
                Assert.IsNull(MetadataUtils.GetTiltModels(new GroupIdMapping())
                    .Single(m => m.FilePath == sourceName).EditableBlocksPaths);
                Assert.AreSame(original, widget.GetMeshes().Single().sharedMesh);
                memory.StepForward();
                Assert.AreEqual(10, widget.EditableBlocksDocument.meshes.Single().faceCount);
                var duplicate = (ModelWidget)widget.Clone();
                duplicate.transform.localPosition += Vector3.right;
                var before = widget.EditableBlocksDocument;
                duplicate.ExtrudeBlocksFace(5, face, 0.25f);
                Assert.IsFalse(duplicate.Showing);
                Assert.AreSame(widget, ModelWidget.LayerBlocksModel(widget.Canvas));
                Assert.AreSame(before.meshes[0], widget.EditableBlocksDocument.meshes[0]);
                Assert.AreEqual(14, widget.EditableBlocksDocument.meshes[1].faceCount);
                Assert.AreNotEqual(5, widget.EditableBlocksDocument.meshes[1].id);
                memory.StepBack();
                Assert.IsTrue(duplicate.Showing);
                Assert.AreSame(before, widget.EditableBlocksDocument);
                memory.StepForward();
                Assert.IsFalse(duplicate.Showing);
                memory.StepBack();

                // Independent editable models require separate layers.
                duplicate.SetCanvas(App.Scene.AddLayerNow());
                Assert.IsNull(ModelWidget.LayerBlocksModel(duplicate.Canvas));
                duplicate.ExtrudeBlocksFace(5, face, 0.25f);
                Assert.AreSame(duplicate, ModelWidget.LayerBlocksModel(duplicate.Canvas));
                memory.StepBack();
                Assert.IsNull(ModelWidget.LayerBlocksModel(duplicate.Canvas));
                memory.StepForward();
                Assert.AreEqual(10, widget.EditableBlocksDocument.meshes.Single().faceCount);
                Assert.AreEqual(14, duplicate.EditableBlocksDocument.meshes.Single().faceCount);
                var snapshot = new SketchSnapshot(SaveLoadScript.m_Instance.JsonSerializer, null,
                    out var slices, selectedOnly: false);
                while (slices.MoveNext()) { }
                Assert.IsNull(snapshot.WriteSnapshotToFile(path));
                var file = new DiskSceneFileInfo(path);
                var entry = file.ReadMetadata().ModelIndex.Single(m => m.FilePath == sourceName);
                Assert.AreEqual(2, entry.EditableBlocksPaths.Distinct().Count());
                var existing = new HashSet<ModelWidget>(WidgetManager.m_Instance.ModelWidgets);
                var load = ModelWidget.CreateModelFromSaveData(entry, file);
                while (!load.IsCompleted) yield return null;
                load.GetAwaiter().GetResult();
                var loaded = WidgetManager.m_Instance.ModelWidgets.Where(w => !existing.Contains(w))
                    .OrderBy(w => w.transform.localPosition.x).ToArray();
                Assert.AreEqual(2, loaded.Length);
                Assert.AreEqual(10, loaded[0].EditableBlocksDocument.meshes.Single().faceCount);
                Assert.AreEqual(14, loaded[1].EditableBlocksDocument.meshes.Single().faceCount);
                AssertAdoptedBlocksBounds(loaded[0]);
                AssertAdoptedBlocksBounds(loaded[1]);
                Assert.AreEqual(duplicate.GetSaveTransform(), loaded[1].GetSaveTransform());
                loaded[0].ExtrudeBlocksFace(5, face, 0.1f);
                memory.StepBack();
                Assert.AreEqual(10, loaded[0].EditableBlocksDocument.meshes.Single().faceCount);
                CheckEditedBlocksExport(widget, duplicate);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
            CheckBlocksGestures();
            var previous = App.Scene.ActiveCanvas;
            try
            {
                App.Scene.ActiveCanvas = App.Scene.AddLayerNow();
                yield return CheckProceduralBoxHandoff();
                App.Scene.ActiveCanvas = App.Scene.AddLayerNow();
                yield return CheckPairedObjBounds();
            }
            finally
            {
                App.Scene.ActiveCanvas = previous;
            }
        }

        private static IEnumerator CheckPairedObjBounds()
        {
            string sourceName = $"ReviewBounds-{Guid.NewGuid():N}/model.obj";
            string path = Path.Combine(Application.temporaryCachePath, $"{Guid.NewGuid():N}.tilt");
            var cube = Primitives.AxisAlignedBox(0, Vector3.right * 3, Vector3.one, 21);
            var document = new PeltzerFile(new Metadata("test", "", ""), 1,
                new List<PeltzerMaterial> { new PeltzerMaterial(21) }, new List<MMesh> { cube });
            var model = new Model(sourceName);
            model.LoadBlocks(document, new List<string>());
            var widget = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.ModelWidgetPrefab);
            widget.Model = model;
            widget.Show(true, false);
            widget.SetCanvas(App.Scene.ActiveCanvas);
            widget.transform.SetPositionAndRotation(new Vector3(20, 12, 14), Quaternion.Euler(10, 30, 20));
            widget.SetSignedWidgetSize(0.7f);
            model.ReleaseFromCatalog();
            try
            {
                Assert.IsTrue(widget.MoveBlocksVertices(0, cube.GetVertices().Select(v => v.id).ToArray(),
                    Matrix4x4.Translate(Vector3.right * 0.5f)));
                Assert.Less(widget.MeshBounds.center.x, -0.4f * App.METERS_TO_UNITS);
                AssertBoundsMatchDisplay(widget);
                AssertExportMatchesInstances(widget);
                SketchMemoryScript.m_Instance.StepBack();
                AssertBoundsMatchDisplay(widget);
                SketchMemoryScript.m_Instance.StepForward();
                AssertBoundsMatchDisplay(widget);
                var snapshot = new SketchSnapshot(SaveLoadScript.m_Instance.JsonSerializer, null,
                    out var slices, selectedOnly: false);
                while (slices.MoveNext()) { }
                Assert.IsNull(snapshot.WriteSnapshotToFile(path));
                var file = new DiskSceneFileInfo(path);
                var entry = file.ReadMetadata().ModelIndex.Single(m => m.FilePath == sourceName);
                var existing = new HashSet<ModelWidget>(WidgetManager.m_Instance.ModelWidgets);
                var load = ModelWidget.CreateModelFromSaveData(entry, file);
                while (!load.IsCompleted) yield return null;
                load.GetAwaiter().GetResult();
                var reopened = WidgetManager.m_Instance.ModelWidgets.Single(w => !existing.Contains(w));
                AssertBoundsMatchDisplay(reopened);
                AssertExportMatchesInstances(reopened);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        private static void AssertBoundsMatchDisplay(ModelWidget widget)
        {
            var vertices = widget.GetMeshes().SelectMany(filter => filter.sharedMesh.vertices.Select(vertex =>
                widget.transform.InverseTransformPoint(filter.transform.TransformPoint(vertex)))).ToArray();
            var bounds = new Bounds(vertices[0], Vector3.zero);
            foreach (var vertex in vertices) bounds.Encapsulate(vertex);
            Assert.Less((bounds.center - widget.MeshBounds.center).magnitude, 1e-4f);
            Assert.Less((bounds.size - widget.MeshBounds.size).magnitude, 1e-4f);
            var collider = (BoxCollider)typeof(GrabWidget).GetField("m_BoxCollider",
                BindingFlags.NonPublic | BindingFlags.Instance).GetValue(widget);
            Assert.Less((bounds.center - collider.transform.localPosition).magnitude, 1e-4f);
            for (int axis = 0; axis < 3; axis++)
                Assert.GreaterOrEqual(collider.size[axis] + 1e-4f, bounds.size[axis]);
        }

        private static void AssertAdoptedBlocksBounds(ModelWidget widget)
        {
            Assert.IsNotNull(widget.EditableBlocksDocument);
            Assert.AreEqual(widget.Model.m_MeshBounds, widget.MeshBounds);
            Assert.Greater(widget.MeshBounds.size.sqrMagnitude, 0);
            var collider = (BoxCollider)typeof(GrabWidget).GetField("m_BoxCollider",
                BindingFlags.NonPublic | BindingFlags.Instance).GetValue(widget);
            Assert.AreEqual(widget.MeshBounds.center, collider.transform.localPosition);
            for (int axis = 0; axis < 3; axis++)
                Assert.GreaterOrEqual(collider.size[axis], widget.MeshBounds.size[axis]);
        }

        private static void CheckEditedBlocksExport(ModelWidget widget, ModelWidget duplicate)
        {
            var template = widget.Model.GetMeshes().Single().sharedMesh;
            var vertices = template.vertices;
            var colors = template.colors32;
            var untouched = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.ModelWidgetPrefab);
            untouched.Model = widget.Model;
            untouched.Show(true, false);
            untouched.SetCanvas(widget.Canvas);
            untouched.SetSignedWidgetSize(0.5f);
            var part = widget.EditableBlocksDocument.meshes.Single();
            var hit = new BlocksTool.FaceHit { Widget = widget, Mesh = part, DocumentIndex = 0, Face = part.GetFaces().First() };
            Assert.IsTrue(widget.PaintBlocksFace(hit, Color.magenta));
            AssertExportMatchesInstances(widget, duplicate, untouched);
            Assert.IsTrue(widget.EditBlocksMeshes(document => new List<MMesh>(document.meshes)
            {
                Primitives.AxisAlignedBox(6, Vector3.right * 3, Vector3.one, 21)
            }));
            Assert.AreEqual(2, widget.GetMeshes().Length);
            AssertExportMatchesInstances(widget, duplicate, untouched);
            hit.Mesh = widget.EditableBlocksDocument.meshes[0];
            Assert.IsTrue(widget.EraseBlocksMeshes(new[] { hit }));
            Assert.AreEqual(1, widget.GetMeshes().Length);
            AssertExportMatchesInstances(widget, duplicate, untouched);
            CollectionAssert.AreEqual(vertices, template.vertices, "Shared template geometry is unchanged");
            CollectionAssert.AreEqual(colors, template.colors32, "Shared template colors are unchanged");
        }

        private static void AssertExportMatchesInstances(params ModelWidget[] widgets)
        {
            foreach (var axes in new[] { AxisConvention.kUnity, AxisConvention.kGltf2 })
            {
                var payload = new ExportUtils.SceneStatePayload(axes, null);
                try
                {
                    var collect = typeof(ExportCollector).GetMethod("BuildModelsAsModelMeshes",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    Assert.IsNotNull(collect);
                    collect.Invoke(null, new object[] { payload, widgets });
                    for (int i = 0; i < widgets.Length; i++)
                    {
                        var exported = payload.modelMeshes.Where(mesh => mesh.modelId == i).ToArray();
                        var filters = widgets[i].GetMeshes();
                        Assert.AreEqual(filters.Sum(filter => filter.sharedMesh.subMeshCount), exported.Length);
                        int next = 0;
                        foreach (var filter in filters)
                        {
                            var mesh = filter.sharedMesh;
                            var expected = mesh.vertices.Select(vertex => AxisConvention.GetFromUnity(axes)
                                .MultiplyVector(vertex * App.UNITS_TO_METERS)).ToArray();
                            for (int slot = 0; slot < mesh.subMeshCount; slot++)
                            {
                                var part = exported[next++];
                                Assert.AreEqual(mesh.GetTriangles(slot).Length, part.geometry.NumTriIndices);
                                CollectionAssert.AreEqual(mesh.colors32, part.geometry.m_Colors);
                                Assert.AreEqual(expected.Length, part.geometry.NumVerts);
                                for (int v = 0; v < expected.Length; v++)
                                {
                                    Assert.Less((expected[v] - part.geometry.m_Vertices[v]).magnitude, 1e-5f);
                                    var scenePoint = App.Scene.transform.InverseTransformPoint(
                                        filter.transform.TransformPoint(mesh.vertices[v]));
                                    var exportedPoint = AxisConvention.GetFromUnity(axes)
                                        .MultiplyVector(scenePoint * App.UNITS_TO_METERS);
                                    Assert.Less((exportedPoint - part.xform.MultiplyPoint3x4(
                                        part.geometry.m_Vertices[v])).magnitude, 1e-4f);
                                    Assert.Less((exportedPoint - (part.parentXform * part.localXform)
                                        .MultiplyPoint3x4(part.geometry.m_Vertices[v])).magnitude, 1e-4f);
                                }
                                Assert.IsNotNull(part.exportableMaterial);
                            }
                        }
                    }
                }
                finally { payload.Destroy(); }
            }
        }

        private static IEnumerator CheckProceduralBoxHandoff()
        {
            var recipe = ProceduralShapes.CreateRecipe(0);
            var pose = TrTransform.TRS(new Vector3(11, 8, 13), Quaternion.Euler(10, 40, 20), 1);
            var shape = EditableModelManager.GetOrCreate().GeneratePolyMesh(EditableModelManager.Evaluate(recipe),
                recipe, pose, forceTransform: true, color: Color.cyan, skipIntroAnimation: true);
            shape.CustomDimension = new Vector3(1.4f, 0.8f, 1.1f);
            shape.RestoreSignedWidgetSize(0.75f);
            yield return null;
            var ray = new Ray(shape.transform.position - pose.rotation * Vector3.forward * 6, pose.rotation * Vector3.forward);
            Assert.IsFalse(BlocksTool.FindTarget(ray, true, false, out _));
            SelectionManager.m_Instance.SelectWidget(shape);
            SelectionManager.m_Instance.UpdateSelectionWidget();
            ModelWidget.CombineBlocksSelection();
            Assert.IsTrue(BlocksTool.FindTarget(ray, true, false, out var hit));
            Assert.AreNotSame(shape, hit.Widget);
            Assert.AreEqual(6, hit.Mesh.faceCount);
            Assert.AreEqual(4, hit.Face.vertexIds.Count);
            Assert.Greater(Vector3.Dot(hit.PullVector.normalized, -ray.direction), 0.99f);
            var tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            Assert.IsTrue(tool.HasMeshSelection);
            tool.SelectMode(BlocksTool.EditMode.Extrude);
            var tip = new Ray(hit.Point, ray.direction);
            var pulled = new Ray(hit.Point + hit.PullVector.normalized * 0.25f, ray.direction);
            tool.UpdateGesture(tip, Quaternion.identity, true, true, false, Vector2.zero);
            tool.UpdateGesture(pulled, Quaternion.identity, false, true, false, Vector2.zero);
            tool.SelectMode(BlocksTool.EditMode.Reshape);
            Assert.IsFalse(shape.Showing);
            Assert.AreSame(recipe, shape.m_PolyRecipe);

            tool.SelectMode(BlocksTool.EditMode.Extrude);
            tool.UpdateGesture(tip, Quaternion.identity, true, true, false, Vector2.zero);
            tool.UpdateGesture(pulled, Quaternion.identity, false, false, false, Vector2.zero);
            Assert.IsTrue(BlocksTool.FindTarget(ray, true, false, out var converted));
            AssertAdoptedBlocksBounds(converted.Widget);
            Assert.IsFalse(shape.gameObject.activeSelf);
            Assert.AreEqual(10, converted.Mesh.faceCount);
            Assert.AreEqual(shape.Canvas, converted.Widget.Canvas);
            Assert.AreEqual((Color32)Color.cyan, BlocksModelImporter.FaceColor(converted.Widget.EditableBlocksDocument, converted.Face));
            Assert.Less(Vector3.Distance(pulled.origin, converted.Point), 1e-4f);
            foreach (var vertex in hit.Mesh.GetVertices())
                Assert.Less(Vector3.Distance(hit.Vertex(vertex.id), converted.Vertex(vertex.id)), 1e-4f);

            var memory = SketchMemoryScript.m_Instance;
            memory.StepBack();
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes.Single().faceCount);
            memory.StepBack();
            Assert.IsTrue(shape.gameObject.activeSelf);
            Assert.AreSame(recipe, shape.m_PolyRecipe);
            memory.StepForward();
            Assert.IsFalse(shape.gameObject.activeSelf);
            tool.SelectMode(BlocksTool.EditMode.SubdivideFace);
            tool.UpdateGesture(tip, pose.rotation, true, true, false, Vector2.zero);
            Assert.IsFalse(shape.gameObject.activeSelf);
            tool.UpdateGesture(tip, pose.rotation, false, false, false, Vector2.zero);
            Assert.IsFalse(shape.gameObject.activeSelf);
            var halfRay = new Ray(ray.origin + pose.rotation * Vector3.up * 0.1f, ray.direction);
            Assert.IsTrue(BlocksTool.FindTarget(halfRay, true, false, out var half));
            Assert.AreEqual(7, half.Mesh.faceCount);
            Assert.AreEqual(4, half.Face.vertexIds.Count);
            Assert.AreEqual((Color32)Color.cyan, BlocksModelImporter.FaceColor(half.Widget.EditableBlocksDocument, half.Face));
            memory.StepBack();
            memory.StepBack();
            Assert.IsTrue(shape.gameObject.activeSelf);
            SelectionManager.m_Instance.CreateEndSelectionCommand().Redo();
            var radius = ProceduralShapes.GetParameters(recipe).Single(p => p.Name == "cornerRadius");
            memory.PerformAndRecordCommand(new ModifyShapeCommand(shape, ProceduralShapes.WithValue(recipe, radius, 0.03f),
                ShapeEditScope.Instance, new object()));
            Assert.That(radius.Read(shape.m_PolyRecipe), Is.EqualTo(0.03f).Within(1e-5f));
        }

        private static void CheckBlocksGestures()
        {
            var tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            tool.SelectMode(BlocksTool.EditMode.PlaceShape);
            var ray = new Ray(new Vector3(10, 10, 0), Vector3.forward);
            tool.UpdateGesture(ray, Quaternion.identity, true, true, false, Vector2.zero);
            Assert.IsTrue(tool.InputBlocked(), "The held preview owns the insertion");
            var away = new Ray(ray.origin + Vector3.right * 4, ray.direction);
            tool.UpdateGesture(away, Quaternion.identity, false, true, false, Vector2.zero);
            tool.UpdateGesture(away, Quaternion.identity, false, false, false, Vector2.zero);
            // The controller tip can sit inside the preview at the native placement offset.
            ray.origin -= ray.direction * App.METERS_TO_UNITS;
            Assert.IsTrue(BlocksTool.FindTarget(ray, true, false, out var hit), "A short click uses the press pose");
            Assert.AreEqual(BlocksTool.EditMode.PlaceShape, tool.Mode);
            Assert.AreEqual(6, hit.Mesh.faceCount);
            Assert.IsNotNull(hit.Widget.EditableBlocksDocument);
            AssertBoundsMatchDisplay(hit.Widget);
            tool.SelectMode(BlocksTool.EditMode.Extrude);
            Assert.IsFalse(BlocksTool.FindTarget(ray, false, false, out _), "VR requires proximity");
            ray = new Ray(hit.Point + hit.PullVector.normalized * 0.01f, hit.PullVector.normalized);
            var moved = new Ray(ray.origin + hit.PullVector.normalized * 0.4f, ray.direction);
            tool.UpdateGesture(ray, Quaternion.identity, true, true, false, Vector2.zero);
            tool.UpdateGesture(moved, Quaternion.identity, false, true, false, Vector2.zero);
            Assert.IsFalse(tool.AllowsWidgetManipulation(), "The pull owns the active gesture");
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes.Single(m => m.id == hit.Mesh.id).faceCount, "Preview only");
            Assert.IsTrue(hit.Part.GetComponent<Renderer>().forceRenderingOff, "The solid extrusion preview is visible");
            // Release at the starting position. The cap should stay where it was last shown.
            tool.UpdateGesture(ray, Quaternion.identity, false, false, false, Vector2.zero);
            var extruded = hit.Widget.EditableBlocksDocument.meshes.Single(m => m.id == hit.Mesh.id);
            Assert.AreEqual(10, extruded.faceCount);
            var cap = extruded.GetFace(hit.Face.id);
            var capPoint = hit.LocalToWorld.MultiplyPoint3x4(extruded.VertexPositionInMeshCoords(cap.vertexIds[0]) * App.METERS_TO_UNITS);
            Assert.Less((capPoint - hit.Vertex(hit.Face.vertexIds[0]) - (moved.origin - ray.origin)).magnitude, 1e-5f);
            Assert.IsFalse(hit.Part.GetComponent<Renderer>().forceRenderingOff);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes.Single(m => m.id == hit.Mesh.id).faceCount);
            tool.SelectMode(BlocksTool.EditMode.Reshape);
            foreach (var kind in new[] { BlocksTool.Element.Vertex, BlocksTool.Element.Edge, BlocksTool.Element.Face })
            {
                Assert.AreEqual(BlocksTool.EditMode.Reshape, tool.Mode);
                CheckMoveGesture(tool, hit, kind);
            }
        }

        private static void CheckMoveGesture(BlocksTool tool, BlocksTool.FaceHit hit, BlocksTool.Element kind)
        {
            var ids = hit.Face.vertexIds;
            var target = hit.Point;
            int count = ids.Count;
            if (kind == BlocksTool.Element.Vertex) { target = hit.Vertex(ids[0]); count = 1; }
            if (kind == BlocksTool.Element.Edge) { target = (hit.Vertex(ids[0]) + hit.Vertex(ids[1])) / 2; count = 2; }
            var normal = hit.PullVector.normalized;
            var mouseRay = new Ray(Vector3.Lerp(target, hit.Point, 0.02f) + normal, -normal);
            Assert.IsTrue(BlocksTool.FindTarget(mouseRay, true, true, out var mouseHit));
            Assert.AreEqual(kind, mouseHit.Kind);
            // Touch the element from just outside the silhouette while pointing away from it.
            var ray = new Ray(Vector3.LerpUnclamped(target, hit.Point, -0.02f) + normal * 0.01f, normal);
            var startRotation = Quaternion.LookRotation(ray.direction);
            var turn = kind == BlocksTool.Element.Face ? Quaternion.AngleAxis(15f, normal) : Quaternion.identity;
            var delta = kind == BlocksTool.Element.Face ? Vector3.zero : normal * 0.25f;
            var moved = new Ray(ray.origin + delta, ray.direction);
            var before = hit.Widget.EditableBlocksDocument;
            tool.UpdateGesture(ray, startRotation, true, true, false, Vector2.zero);
            tool.UpdateGesture(moved, turn * startRotation, false, true, false, Vector2.zero);
            Assert.AreSame(before, hit.Widget.EditableBlocksDocument);
            var renderer = hit.Part.GetComponent<Renderer>();
            Assert.IsTrue(renderer.forceRenderingOff, "The valid surface replaces the original while dragging");
            if (kind == BlocksTool.Element.Face)
            {
                // Place the entire face on its opposite face, collapsing all four side walls.
                var opposite = hit.Mesh.GetVertices().Where(v => !ids.Contains(v.id)).ToList();
                var oppositeCenter = opposite.Aggregate(Vector3.zero, (sum, v) => sum + hit.Vertex(v.id)) / opposite.Count;
                var faceCenter = ids.Aggregate(Vector3.zero, (sum, id) => sum + hit.Vertex(id)) / ids.Count;
                var collapsed = new Ray(ray.origin + (oppositeCenter - faceCenter), ray.direction);
                tool.UpdateGesture(collapsed, startRotation, false, true, false, Vector2.zero);
                Assert.AreEqual(Color.red, tool.GetComponent<LineRenderer>().sharedMaterial.color);
                tool.UpdateGesture(moved, turn * startRotation, false, true, false, Vector2.zero);
                Assert.AreEqual(Color.cyan, tool.GetComponent<LineRenderer>().sharedMaterial.color);
                tool.UpdateGesture(collapsed, startRotation, false, false, false, Vector2.zero);
            }
            else tool.UpdateGesture(moved, turn * startRotation, false, false, false, Vector2.zero);
            Assert.IsFalse(renderer.forceRenderingOff);
            var after = hit.Widget.EditableBlocksDocument;
            Assert.AreNotSame(before, after, kind.ToString());
            var reopened = BlocksModelImporter.Read(BlocksModelImporter.Write(after)).meshes.Single(m => m.id == hit.Mesh.id);
            foreach (var vertex in hit.Mesh.GetVertices())
            {
                var expected = vertex.loc;
                if (ids.Take(count).Contains(vertex.id))
                {
                    var world = moved.origin + turn * (hit.Vertex(vertex.id) - ray.origin);
                    expected = hit.Part.InverseTransformPoint(world) / App.METERS_TO_UNITS;
                }
                Assert.Less((expected - reopened.VertexPositionInMeshCoords(vertex.id)).magnitude, 1e-5f);
            }
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreSame(before, hit.Widget.EditableBlocksDocument);
            SketchMemoryScript.m_Instance.StepForward();
            Assert.AreSame(after, hit.Widget.EditableBlocksDocument);
            SketchMemoryScript.m_Instance.StepBack();
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            LogAssert.ignoreFailingMessages = true;
            if (Application.isPlaying) yield return new ExitPlayMode();
            LogAssert.ignoreFailingMessages = false;
        }
    }
}
