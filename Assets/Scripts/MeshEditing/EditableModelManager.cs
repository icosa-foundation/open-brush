// Copyright 2022 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.

using System;
using System.Collections.Generic;
using System.Linq;
using Polyhydra.Core;
using TiltBrush.DocumentImport;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush.MeshEditing
{
    // Runtime generation and regeneration path ported from the 3D Shapes branch.
    public class EditableModelManager : MonoBehaviour
    {
        public static EditableModelManager m_Instance;
        private void Awake() { m_Instance = this; }
        private void OnDestroy() { if (m_Instance == this) { m_Instance = null; } }

        public static EditableModelManager GetOrCreate()
        {
            if (m_Instance == null) { new GameObject("EditableModelManager").AddComponent<EditableModelManager>(); }
            return m_Instance;
        }

        public static PolyMesh Evaluate(GeometryRecipeData recipe) => GeometryRecipeRuntime.Evaluate(recipe);

        public static readonly Dictionary<string, EditableModelDefinitionData> RetainedDefinitions = new Dictionary<string, EditableModelDefinitionData>();
        public static readonly List<TiltEditableModels> RetainedInstances = new List<TiltEditableModels>();

        public static void ClearRetainedData()
        {
            RetainedDefinitions.Clear();
            RetainedInstances.Clear();
        }

        public static void LoadFromTilt(Dictionary<string, EditableModelDefinitionData> definitions, TiltEditableModels[] instances,
            bool additive = false)
        {
            if (!additive) { ClearRetainedData(); }
            else
            {
                // One mapping for the whole import keeps shared definitions together,
                // without colliding with content already present or imported earlier.
                var importedIds = new Dictionary<string, string>();
                string Remap(string id)
                {
                    if (!importedIds.TryGetValue(id, out var mapped))
                    {
                        mapped = Guid.NewGuid().ToString();
                        importedIds.Add(id, mapped);
                    }
                    return mapped;
                }
                definitions = definitions?.ToDictionary(pair => Remap(pair.Key),
                    pair => pair.Value.CopyForImport(Remap(pair.Key)));
                instances = instances?.Select(instance =>
                {
                    var imported = instance.Copy();
                    if (instance.AssetId != null) { imported.Location = Model.Location.Generated(Remap(instance.AssetId)); }
                    return imported;
                }).ToArray();
            }
            if (definitions != null)
            {
                foreach (var definition in definitions)
                {
                    try { definition.Value.Recipe.GetSteps(out _, out _); }
                    catch (Exception) { RetainedDefinitions.Add(definition.Key, definition.Value); }
                }
            }
            if (instances == null) { return; }
            var bindings = new Dictionary<string, EditableModelDefinition>();
            foreach (var instance in instances)
            {
                // Validate an entire parallel-array record before creating any of its widgets.
                // On failure retain that record intact, avoiding partial creation and duplicate saves.
                GeometryRecipeData recipe;
                EditableModelDefinitionData savedDefinition;
                PolyMesh poly;
                try
                {
                    if (instance.AssetId == null || definitions == null || !definitions.TryGetValue(instance.AssetId, out savedDefinition))
                    {
                        throw new NotSupportedException($"Missing editable model definition: {instance.AssetId ?? instance.FilePath}");
                    }
                    recipe = savedDefinition.Recipe;
                    if (instance.ExtraData?.Count > 0) { throw new NotSupportedException("Unfamiliar editable model instance fields"); }
                    if (instance.RawTransforms == null || instance.RawTransforms.Any(transform => !transform.IsFinite() || transform.scale == 0) ||
                        instance.AxisScales?.Any(scale => !EditableModelWidget.ValidAxisScales(scale)) == true)
                    {
                        throw new ArgumentException("Invalid editable model transforms");
                    }
                    if (instance.LayerIds?.Any(layer => layer < 0) == true) { throw new ArgumentException("Invalid editable model layer"); }
                    if (instance.Materials != null && instance.Materials.Length != instance.RawTransforms.Length)
                        throw new ArgumentException("Invalid editable material array length");
                    if (instance.Materials != null)
                        foreach (var material in instance.Materials) material?.Validate();
                    poly = Evaluate(recipe);
                    if (poly.Vertices.Count == 0 || poly.Faces.Count == 0) { throw new InvalidOperationException("Empty editable geometry"); }
                }
                catch (Exception error)
                {
                    RetainedInstances.Add(instance);
                    if (instance.AssetId != null && definitions != null && definitions.TryGetValue(instance.AssetId, out var retained))
                    {
                        RetainedDefinitions[instance.AssetId] = retained;
                    }
                    Debug.LogWarning($"[DocumentImport] Editable model retained without rendering: {error.Message}");
                    OutputWindowScript.Error($"Editable model could not be displayed: {error.Message}");
                    continue;
                }
                if (!bindings.TryGetValue(instance.AssetId, out var definition))
                {
                    definition = new EditableModelDefinition(savedDefinition, instance.AssetId);
                    bindings.Add(instance.AssetId, definition);
                }
                for (int i = 0; i < instance.RawTransforms.Length; ++i)
                {
                    var canvas = App.Scene.GetOrCreateLayer(At(instance.LayerIds, i, 0));
                    var transform = instance.RawTransforms[i];
                    var widget = GetOrCreate().GeneratePolyMesh(poly, definition, canvas.Pose * transform,
                        recordCommand: false, color: At(instance.Colors, i, Color.white),
                        skipIntroAnimation: true);
                    var material = At(instance.Materials, i, null);
                    if (material != null) widget.SetMaterialSettings(material);
                    widget.SetCanvas(canvas);
                    widget.transform.localPosition = transform.translation;
                    widget.transform.localRotation = transform.rotation;
                    widget.CustomDimension = At(instance.AxisScales, i, Vector3.one);
                    widget.RestoreSignedWidgetSize(transform.scale);
                    widget.Group = App.GroupManager.GetGroupFromId(At(instance.GroupIds, i, 0u));
                    if (At(instance.PinStates, i, false)) { widget.PinFromSave(); }
                    WidgetLink.Attach(widget, instance.WidgetLinks, i);
                }
            }
        }

        private static T At<T>(T[] values, int index, T fallback) => values != null && index < values.Length ? values[index] : fallback;

        public EditableModelWidget GeneratePolyMesh(PolyMesh poly, GeometryRecipeData recipe, TrTransform tr,
            Quaternion? desiredEndForward = null, bool forceTransform = true,
            float snapGrid = 0, float snapAngle = 0, bool recordCommand = true, Color? color = null, string definitionId = null,
            bool skipIntroAnimation = false)
            => GeneratePolyMesh(poly, new EditableModelDefinition(new EditableModelDefinitionData(recipe), definitionId),
                tr, desiredEndForward, forceTransform, snapGrid, snapAngle, recordCommand, color, skipIntroAnimation);

        internal EditableModelWidget GeneratePolyMesh(PolyMesh poly, EditableModelDefinition definition, TrTransform tr,
            Quaternion? desiredEndForward = null, bool forceTransform = true,
            float snapGrid = 0, float snapAngle = 0, bool recordCommand = true, Color? color = null,
            bool skipIntroAnimation = false)
        {
            // Validate the complete authoring recipe before creating scene objects.
            definition.Data.Recipe.GetSteps(out _, out _);
            Mesh mesh = BuildMesh(poly);
            var root = new GameObject("Editable geometry");
            var material = new Material((color ?? Color.white).a < 1
                ? ModelCatalog.m_Instance.m_ObjLoaderTransparentMaterial
                : ModelCatalog.m_Instance.m_ObjLoaderStandardMaterial);
            if (material.HasProperty("_BaseColor")) { material.SetColor("_BaseColor", color ?? Color.white); }
            if (material.HasProperty("_Color")) { material.SetColor("_Color", color ?? Color.white); }
            UpdateMesh(root, mesh, material);
            var model = new Model(Model.Location.Generated(definition.Id));
            model.TakeGeneratedMaterialOwnership(material);
            model.LoadEditableModel(root);
            if (!model.m_Valid)
            {
                model.ReleaseFromCatalog();
                throw new InvalidOperationException("Procedural model contains no usable geometry");
            }
            model.SetGeneratedMesh(new Model.GeneratedMeshHandle(mesh));
            var command = new CreateWidgetCommand(WidgetManager.m_Instance.EditableModelWidgetPrefab,
                tr, desiredEndForward, forceTransform, snapGrid, snapAngle, skipIntroAnimation: skipIntroAnimation);
            if (recordCommand) { SketchMemoryScript.m_Instance.PerformAndRecordCommand(command); }
            else { command.Redo(); }
            var widget = command.Widget as EditableModelWidget;
            if (widget == null)
            {
                model.ReleaseFromCatalog();
                throw new InvalidOperationException("Editable model prefab did not create an EditableModelWidget");
            }
            widget.Model = model;
            model.ReleaseFromCatalog();
            widget.Definition = definition;
            widget.m_PolyMesh = poly;
            widget.m_Color = color ?? Color.white;
            widget.Show(true);
            command.SetWidgetCost(widget.GetTiltMeterCost());
            return widget;
        }

        internal void RegenerateMeshes(IEnumerable<EditableModelWidget> widgets, PolyMesh poly)
        {
            var targets = widgets.Where(widget => widget != null).ToArray();
            if (targets.Length == 0) { return; }
            // Build once for the whole edit; peer transforms and materials stay independent.
            var generatedMesh = new Model.GeneratedMeshHandle(BuildMesh(poly));
            Mesh mesh = generatedMesh.Mesh;
            foreach (var widget in targets)
            {
                var root = widget.GetModelGameObject();
                UpdateMesh(root, mesh, root.GetComponent<MeshRenderer>().sharedMaterial);
                // Keep export/template geometry and snap bounds in sync with each widget.
                var template = widget.Model.m_ModelParent.gameObject;
                UpdateMesh(template, mesh, template.GetComponent<MeshRenderer>().sharedMaterial);
                template.GetComponent<ObjModelScript>().InvalidateMeshVertexCount();
                widget.Model.m_MeshBounds = mesh.bounds;
                widget.Model.SetGeneratedMesh(generatedMesh);
                widget.RefreshGeneratedGeometry(mesh);
                widget.m_PolyMesh = poly;
            }
            var selection = SelectionManager.m_Instance;
            if (selection != null && targets.Any(widget => selection.IsWidgetSelected(widget)))
            {
                selection.UpdateSelectionWidget();
            }
        }

        public void UpdateMesh(GameObject root, Mesh mesh, Material material)
        {
            var filter = root.GetComponent<MeshFilter>();
            if (filter == null) { filter = root.AddComponent<MeshFilter>(); }
            var renderer = root.GetComponent<MeshRenderer>();
            if (renderer == null) { renderer = root.AddComponent<MeshRenderer>(); }
            var collider = root.GetComponent<BoxCollider>();
            if (collider == null) { collider = root.AddComponent<BoxCollider>(); }
            filter.sharedMesh = mesh;
            renderer.sharedMaterial = material;
            collider.center = mesh.bounds.center;
            collider.size = mesh.bounds.size;
        }

        private static Mesh BuildMesh(PolyMesh poly)
        {
            var data = poly.BuildMeshData(colors: new[] { Color.white }, colorMethod: ColorMethods.ByIndex);
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            // Recipes use metres. Convert once, without preview normalization or random jitter.
            float outputScale = App.METERS_TO_UNITS * poly.ScalingFactor;
            mesh.SetVertices(data.meshVertices.Select(vertex => vertex * outputScale).ToList());
            mesh.SetNormals(data.meshNormals);
            mesh.SetUVs(0, data.meshUVs);
            mesh.SetColors(data.meshColors);
            mesh.SetTriangles(data.meshTriangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
