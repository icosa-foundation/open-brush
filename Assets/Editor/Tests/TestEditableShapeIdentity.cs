// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.

using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using TiltBrush.DocumentImport;
using TiltBrush.MeshEditing;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace TiltBrush
{
    public class TestEditableShapeIdentity
    {
        [UnityTearDown]
        public IEnumerator TearDown() { yield return new ExitPlayMode(); }

        [UnitySetUp]
        public IEnumerator StartSketch()
        {
            yield return new EnterPlayMode();
#if UNITY_EDITOR_OSX && USD_SUPPORTED
            // The optional USD plug-in ships an Intel-only macOS binary. Main initializes
            // it on startup. Account for that one log only if initialization actually fails.
            if (!Unity.Formats.USD.InitUsd.Initialize())
            {
                LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex(@"^DllNotFoundException: .*UsdCs"));
            }
#endif
            Keyboard keyboard = null;
            if (Application.isBatchMode)
            {
                keyboard = InputSystem.AddDevice<Keyboard>();
                if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.M));
                InputSystem.Update();
            }
            SceneManager.LoadScene("Main");
            yield return null;
            if (keyboard != null) InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            float deadline = Time.realtimeSinceStartup + 60;
            while (App.CurrentState != App.AppState.Standard)
            {
                Assert.Less(Time.realtimeSinceStartup, deadline, "Open Brush did not finish starting");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator MixedShapesKeepGeometryAndPaletteAcrossUndoAndTiltReload()
        {
            yield return null;
            var manager = EditableModelManager.GetOrCreate();
            var primitive = GeometryRecipeData.Parse(
                "{'Version':1,'Generator':{'Type':'panel','Parameters':{'width':2,'height':1,'depth':0.2}}}");
            var panel = manager.GeneratePolyMesh(EditableModelManager.Evaluate(primitive), primitive, TrTransform.identity);
            var recipe = PolyRecipe.CreateDefault(new[] { Color.red, Color.green, Color.blue });
            recipe.ColorMethod = Polyhydra.Core.ColorMethods.ByIndex;
            var solid = manager.GeneratePolyMesh(PolyBuilder.BuildFromPolyDef(recipe).Item1, recipe, TrTransform.T(Vector3.right));
            var modelRoot = solid.GetModelGameObject();
            var (convertedPoly, convertedRecipe) = Model.CreateEditableGeometry(
                modelRoot.GetComponentsInChildren<MeshFilter>(), modelRoot.transform);
            var converted = manager.GeneratePolyMesh(convertedPoly, convertedRecipe, TrTransform.T(Vector3.up));
            var convertedId = converted.Definition.Id;
            var convertedVertices = converted.Model.GeneratedMesh.vertices;
            var mesh = solid.Model.GeneratedMesh;
            var colors = mesh.colors.ToArray();
            var bounds = mesh.bounds;
            var expectedPanelBounds = panel.Model.GeneratedMesh.bounds;
            var panelId = panel.Definition.Id;
            var solidId = solid.Definition.Id;
            Assert.Greater(colors.Distinct().Count(), 1);

            var op = new PreviewPolyhedron.OpDefinition { opType = Polyhydra.Core.PolyMesh.Operation.Kis, amount = .2f };
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new EditableModelAddModifierCommand(solid, op));
            Assert.AreNotEqual(colors.Length, solid.Model.GeneratedMesh.vertexCount);
            SketchMemoryScript.m_Instance.StepBack();
            Assert.AreEqual(bounds, solid.Model.GeneratedMesh.bounds);
            CollectionAssert.AreEqual(colors, solid.Model.GeneratedMesh.colors);

            var serializer = JsonSerializer.Create(new JsonSerializerSettings { ContractResolver = new CustomJsonContractResolver() });
            var snapshot = new SketchSnapshot(serializer, null, out var capture, false);
            while (capture.MoveNext()) yield return null;
            var path = Path.Combine(Application.temporaryCachePath, $"mixed-shapes-{System.Guid.NewGuid():N}.tilt");
            try
            {
                Assert.IsNull(snapshot.WriteSnapshotToFile(path));
                Assert.IsNull(converted.Definition.Data.GeometryFile, "Saving must leave the live definition intact");
                converted.gameObject.SetActive(false);
                panel.gameObject.SetActive(false);
                solid.gameObject.SetActive(false);
                Assert.IsTrue(SaveLoadScript.m_Instance.Load(new DiskSceneFileInfo(path), false, -1, out _));
                var loaded = WidgetManager.m_Instance.EditableModelWidgets.Where(w => w.gameObject.activeSelf)
                    .ToDictionary(w => w.Definition.Id);
                Assert.AreEqual(3, loaded.Count);
                Assert.AreEqual(expectedPanelBounds, loaded[panelId].Model.GeneratedMesh.bounds);
                Assert.AreEqual(bounds, loaded[solidId].Model.GeneratedMesh.bounds);
                CollectionAssert.AreEqual(colors, loaded[solidId].Model.GeneratedMesh.colors);
                var binary = loaded[convertedId].Definition.Data;
                Assert.IsNotNull(binary.GeometryFile);
                CollectionAssert.AreEqual(convertedVertices, loaded[convertedId].Model.GeneratedMesh.vertices);

                var importLayer = App.Scene.AddLayerNow();
                int layerIndex = App.Scene.GetIndexOfCanvas(importLayer);
                Assert.IsTrue(SaveLoadScript.m_Instance.Load(new DiskSceneFileInfo(path), true, layerIndex, out _));
                var imported = WidgetManager.m_Instance.EditableModelWidgets
                    .Where(w => w.gameObject.activeSelf && !loaded.ContainsKey(w.Definition.Id)).ToArray();
                Assert.AreEqual(3, imported.Length);
                Assert.IsTrue(imported.All(widget => widget.Canvas == importLayer));
                var importedMesh = imported.Single(w => w.Definition.Data.GeometryFile != null);
                Assert.AreNotEqual(binary.GeometryFile, importedMesh.Definition.Data.GeometryFile);
                CollectionAssert.AreEqual(convertedVertices, importedMesh.Model.GeneratedMesh.vertices);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [UnityTest]
        public IEnumerator EditingSharedShapesPreservesBindingsAcrossUndoRedoAndSketchMetadata()
        {
            yield return null;

            GeometryRecipeData Panel(int width) => GeometryRecipeData.Parse(
                "{'Version':1,'Generator':{'Type':'panel','Parameters':{'height':1,'depth':1,'width':" + width + "}}}");
            var original = new EditableModelDefinitionData(Panel(1));
            var definitions = new Dictionary<string, EditableModelDefinitionData>
                { { "shared", original }, { "independent", original } };
            TiltEditableModels Instances(string id, params int[] positions) => new TiltEditableModels
            {
                Location = Model.Location.Generated(id),
                RawTransforms = positions.Select(x => TrTransform.T(Vector3.right * x)).ToArray()
            };
            EditableModelManager.LoadFromTilt(definitions,
                new[] { Instances("shared", 1, 2), Instances("independent", 3) });
            var widgets = WidgetManager.m_Instance.EditableModelWidgets.OrderBy(w => w.LocalTransform.translation.x).ToArray();
            Assert.AreEqual(3, widgets.Length);
            var shared = widgets[0].Definition;
            Assert.AreSame(shared, widgets[1].Definition);
            var batchIds = widgets.Select(widget => widget.BatchId).ToArray();
            var batchMap = (IDictionary)typeof(WidgetManager).GetField("sm_BatchMap",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            int batchCount = batchMap.Count;

            var wide = Panel(2);
            var sharedEdit = new ModifyShapeCommand(widgets[0], wide, ShapeEditScope.Definition, null);
            sharedEdit.Redo();
            Assert.AreEqual("shared", widgets[1].Definition.Id);
            Assert.AreSame(wide, widgets[1].m_PolyRecipe);
            Assert.AreSame(original.Recipe, widgets[2].m_PolyRecipe);
            sharedEdit.Undo();
            Assert.AreSame(shared, widgets[1].Definition);
            sharedEdit.Redo();

            var gesture = new object();
            var edit = new ModifyShapeCommand(widgets[0], Panel(3), ShapeEditScope.Instance, gesture);
            edit.Redo();
            string forkId = widgets[0].Definition.Id;
            Assert.AreNotEqual("shared", forkId);
            var next = new ModifyShapeCommand(widgets[0], Panel(4), ShapeEditScope.Instance, gesture);
            Assert.IsTrue(edit.Merge(next));
            next.Redo();
            edit.Undo();
            Assert.AreSame(widgets[1].Definition, widgets[0].Definition);
            edit.Redo();
            Assert.AreEqual(forkId, widgets[0].Definition.Id);

            CollectionAssert.AreEqual(batchIds, widgets.Select(widget => widget.BatchId));
            Assert.AreEqual(batchCount, batchMap.Count, "Geometry edits must not register new picking IDs");
            var properties = new MaterialPropertyBlock();
            foreach (var widget in widgets)
            {
                Assert.AreSame(widget, WidgetManager.m_Instance.GetBatch(widget.BatchId));
                foreach (var renderer in widget.GetModelGameObject().GetComponentsInChildren<Renderer>())
                {
                    renderer.GetPropertyBlock(properties);
                    Assert.AreEqual((float)widget.BatchId, properties.GetFloat("_BatchID"));
                }
            }

            var metadata = new SketchMetadata
            {
                EditableModelDefinitions = MetadataUtils.GetEditableModelDefinitions(),
                EditableModelIndex = MetadataUtils.GetTiltEditableModels(new GroupIdMapping())
            };
            var settings = new JsonSerializerSettings { ContractResolver = new CustomJsonContractResolver() };
            using var text = new StringWriter();
            using (var writer = new CustomJsonWriter(text)) { JsonSerializer.Create(settings).Serialize(writer, metadata); }
            var restored = JsonConvert.DeserializeObject<SketchMetadata>(text.ToString(), settings);
            foreach (var widget in widgets) { widget.gameObject.SetActive(false); }
            EditableModelManager.LoadFromTilt(restored.EditableModelDefinitions, restored.EditableModelIndex);
            var loaded = WidgetManager.m_Instance.EditableModelWidgets.Where(w => w.gameObject.activeSelf)
                .OrderBy(w => w.LocalTransform.translation.x).ToArray();
            CollectionAssert.AreEqual(new[] { forkId, "shared", "independent" }, loaded.Select(w => w.Definition.Id));
            CollectionAssert.AreEqual(new[] { 4f, 2f, 1f }, loaded.Select(w => w.Model.GeneratedMesh.bounds.size.x / App.METERS_TO_UNITS));
        }
    }
}
