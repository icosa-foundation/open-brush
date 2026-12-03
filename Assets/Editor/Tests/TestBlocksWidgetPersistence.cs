// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using NUnit.Framework;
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
                duplicate.ExtrudeBlocksFace(5, face, 0.25f);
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
                Assert.AreEqual(duplicate.GetSaveTransform(), loaded[1].GetSaveTransform());
                loaded[0].ExtrudeBlocksFace(5, face, 0.1f);
                memory.StepBack();
                Assert.AreEqual(10, loaded[0].EditableBlocksDocument.meshes.Single().faceCount);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
            yield return CheckBlocksPanelPlacesCubeAndPullsPickedFace();
        }

        private static IEnumerator CheckBlocksPanelPlacesCubeAndPullsPickedFace()
        {
            var panels = PanelManager.m_Instance;
            panels.SetPanelAvailabilityMode(PanelManager.PanelAvailabilityMode.Advanced);
            const BasePanel.PanelType panelType = BasePanel.PanelType.BlocksTools;
            if (panels.IsPanelOpen(panelType)) panels.DismissNonCorePanel(panelType);
            var admin = panels.GetAdminPanel();
            var more = admin.GetComponentsInChildren<OptionButton>(true)
                .Single(b => b.m_Command == SketchControlsScript.GlobalCommands.MorePanels);
            Click(more);
            yield return null;
            var launcher = admin.PanelPopUp.GetComponentsInChildren<PanelButton>()
                .Single(b => b.m_Type == panelType);
            var previousTool = SketchSurfacePanel.m_Instance.ActiveTool;
            Click(launcher);
            Assert.IsTrue(panels.IsPanelOpen(panelType), "Panels picker opens Blocks Tools");
            Assert.AreSame(previousTool, SketchSurfacePanel.m_Instance.ActiveTool);
            yield return null;
            var panel = panels.GetActivePanelByType(panelType);
            var modes = panel.GetComponentsInChildren<BlocksModeButton>();
            Assert.AreEqual(5, modes.Length);
            Click(modes.Single(b => b.name == "Cube"));
            var tool = SketchSurfacePanel.m_Instance.ActiveTool as BlocksTool;
            Assert.IsNotNull(tool, "New cube activates the Blocks tool");
            yield return null;
            Physics.SyncTransforms();
            foreach (var modeButton in modes)
            {
                var collider = modeButton.GetComponent<BoxCollider>();
                var direction = modeButton.transform.forward;
                var buttonRay = new Ray(collider.bounds.center - direction, direction);
                Assert.IsTrue(panel.RaycastAgainstMeshCollider(buttonRay, out _, 2), modeButton.name);
            }
            Assert.IsTrue(tool.AllowsWidgetManipulation(), "Panels can be grabbed with the idle tool");

            var ray = new Ray(new Vector3(10, 10, 0), Vector3.forward);
            tool.UpdateGesture(ray, true, true, false, Vector2.zero);
            tool.UpdateGesture(ray, false, false, false, Vector2.zero);
            Assert.IsTrue(BlocksTool.FindFace(ray, out var hit), "Ray picks the new cube");
            Assert.AreEqual(6, hit.Mesh.faceCount);
            Assert.IsNotNull(hit.Widget.EditableBlocksDocument);
            var moved = new Ray(ray.origin + hit.PullVector.normalized * 0.4f, ray.direction);
            tool.UpdateGesture(ray, true, true, false, Vector2.zero);
            tool.UpdateGesture(moved, false, true, false, Vector2.zero);
            Assert.IsFalse(tool.AllowsWidgetManipulation(), "The pull owns the active gesture");
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes[0].faceCount, "Preview only");
            tool.UpdateGesture(moved, false, false, false, Vector2.zero);
            Assert.AreEqual(10, hit.Widget.EditableBlocksDocument.meshes[0].faceCount);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes[0].faceCount);
            foreach (var mode in new[] { BlocksTool.EditMode.MoveFace, BlocksTool.EditMode.MoveEdge,
                                         BlocksTool.EditMode.MoveVertex })
            {
                Click(modes.Single(b => b.name == mode.ToString()));
                Assert.AreEqual(mode, tool.Mode);
                CheckMoveGesture(tool, hit, mode);
            }
            Click(modes.Single(b => b.name == tool.Mode.ToString()));
            Assert.AreNotSame(tool, SketchSurfacePanel.m_Instance.ActiveTool, "Second press leaves Blocks");
            Assert.IsTrue(panels.IsPanelOpen(panelType), "Switching tools leaves the panel open");
            Click(modes.Single(b => b.name == "Extrude"));
            Assert.AreSame(tool, SketchSurfacePanel.m_Instance.ActiveTool);
            Assert.AreEqual(BlocksTool.EditMode.Extrude, tool.Mode);
        }

        private static void CheckMoveGesture(BlocksTool tool, BlocksTool.FaceHit hit, BlocksTool.EditMode mode)
        {
            var ids = hit.Face.vertexIds;
            var target = hit.Point;
            int count = ids.Count;
            if (mode == BlocksTool.EditMode.MoveVertex) { target = hit.Vertex(ids[0]); count = 1; }
            if (mode == BlocksTool.EditMode.MoveEdge) { target = (hit.Vertex(ids[0]) + hit.Vertex(ids[1])) / 2; count = 2; }
            var normal = hit.PullVector.normalized;
            // Aim just inside the silhouette of the front face.
            var ray = new Ray(Vector3.Lerp(target, hit.Point, 0.02f) + normal, -normal);
            var delta = normal * 0.25f;
            var moved = new Ray(ray.origin + delta, ray.direction);
            var before = hit.Widget.EditableBlocksDocument;
            tool.UpdateGesture(ray, true, true, false, Vector2.zero);
            tool.UpdateGesture(moved, false, true, false, Vector2.zero);
            Assert.AreSame(before, hit.Widget.EditableBlocksDocument);
            tool.UpdateGesture(moved, false, false, false, Vector2.zero);
            var after = hit.Widget.EditableBlocksDocument;
            Assert.AreNotSame(before, after, mode.ToString());
            var reopened = BlocksModelImporter.Read(BlocksModelImporter.Write(after)).meshes.Single();
            var localDelta = hit.Part.InverseTransformVector(delta) / App.METERS_TO_UNITS;
            foreach (var vertex in hit.Mesh.GetVertices())
            {
                var expected = vertex.loc + (ids.Take(count).Contains(vertex.id) ? localDelta : Vector3.zero);
                Assert.Less((expected - reopened.VertexPositionInMeshCoords(vertex.id)).magnitude, 1e-5f);
            }
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreSame(before, hit.Widget.EditableBlocksDocument);
            SketchMemoryScript.m_Instance.StepForward();
            Assert.AreSame(after, hit.Widget.EditableBlocksDocument);
            SketchMemoryScript.m_Instance.StepBack();
        }

        private static void Click(BaseButton button)
        {
            button.UpdateVisuals();
            button.ButtonPressed(default);
            button.ButtonReleased();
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
