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
            yield return CheckLabsButtonPlacesCubeAndPullsPickedFace();
        }

        private static IEnumerator CheckLabsButtonPlacesCubeAndPullsPickedFace()
        {
            var panels = PanelManager.m_Instance;
            panels.SetPanelAvailabilityMode(PanelManager.PanelAvailabilityMode.Advanced);
            var labs = App.Config.IsMobileHardware ? BasePanel.PanelType.LabsMobile : BasePanel.PanelType.Labs;
            if (panels.IsPanelOpen(labs)) panels.DismissNonCorePanel(labs);
            var admin = panels.GetAdminPanel();
            var more = admin.GetComponentsInChildren<OptionButton>(true)
                .Single(b => b.m_Command == SketchControlsScript.GlobalCommands.MorePanels);
            Click(more);
            yield return null;
            var launcher = admin.PanelPopUp.GetComponentsInChildren<PanelButton>()
                .Single(b => b.m_Type == labs);
            Click(launcher);
            Assert.IsTrue(panels.IsPanelOpen(labs), "Panels picker opens Labs");
            var button = panels.GetActivePanelByType(labs)
                .GetComponentsInChildren<ToolButton>().Single(b => b.name == "Button_Blocks");
            Click(button);
            var tool = SketchSurfacePanel.m_Instance.ActiveTool as BlocksTool;
            Assert.IsNotNull(tool, "Labs button activates the Blocks tool");
            Assert.IsTrue(tool.AllowsWidgetManipulation(), "Panels can be grabbed with the idle tool");

            var ray = new Ray(new Vector3(10, 10, 0), Vector3.forward);
            tool.UpdateGesture(ray, true, true, false, 0);
            tool.UpdateGesture(ray, false, false, false, 0);
            Assert.IsTrue(BlocksTool.FindFace(ray, out var hit), "Ray picks the new cube");
            Assert.AreEqual(6, hit.Mesh.faceCount);
            Assert.IsNotNull(hit.Widget.EditableBlocksDocument);
            var moved = new Ray(ray.origin + hit.PullVector.normalized * 0.4f, ray.direction);
            tool.UpdateGesture(ray, true, true, false, 0);
            tool.UpdateGesture(moved, false, true, false, 0);
            Assert.IsFalse(tool.AllowsWidgetManipulation(), "The pull owns the active gesture");
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes[0].faceCount, "Preview only");
            tool.UpdateGesture(moved, false, false, false, 0);
            Assert.AreEqual(10, hit.Widget.EditableBlocksDocument.meshes[0].faceCount);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(6, hit.Widget.EditableBlocksDocument.meshes[0].faceCount);
            Click(button);
            Assert.AreNotSame(tool, SketchSurfacePanel.m_Instance.ActiveTool, "Second press leaves Blocks");
            Assert.IsTrue(panels.IsPanelOpen(labs), "Switching tools leaves Labs open");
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
