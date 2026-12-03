// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.csg;
using TiltBrush.MeshEditing;
using UnityEngine;
using Operation = com.google.apps.peltzer.client.model.csg.CsgOperations.CsgOperation;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private static readonly Operation[] BooleanModes =
            { Operation.SUBTRACT, Operation.INTERSECT, Operation.UNION, Operation.SPLIT, Operation.PAINT_INTERSECT };
        private int m_BooleanMode;
        private MMesh m_Cutter;
        private float m_CutterScale = 1;

        private void CycleBoolean()
        {
            m_BooleanMode = (m_BooleanMode+1) % BooleanModes.Length;
            string[] names = { "Subtract", "Intersect", "Union", "Split", "Paint overlap" };
            OutputWindowScript.m_Instance.CreateInfoCardAtController(InputManager.ControllerName.Brush,
                names[m_BooleanMode], alsoConsole: false);
        }

        internal void SetBooleanShape(int preset)
        {
            var poly = EditableModelManager.Evaluate(ProceduralShapes.CreateRecipe(preset));
            m_Cutter = EditableModelWidget.BuildBlocksMesh(poly, Vector3.one, 0);
            m_CutterScale = 1;
        }

        private static Bounds TransformBounds(Bounds bounds, Matrix4x4 frame)
        {
            var x = frame.MultiplyVector(Vector3.right * bounds.extents.x);
            var y = frame.MultiplyVector(Vector3.up * bounds.extents.y);
            var z = frame.MultiplyVector(Vector3.forward * bounds.extents.z);
            return new Bounds(frame.MultiplyPoint3x4(bounds.center), 2 * new Vector3(
                Mathf.Abs(x.x)+Mathf.Abs(y.x)+Mathf.Abs(z.x), Mathf.Abs(x.y)+Mathf.Abs(y.y)+Mathf.Abs(z.y),
                Mathf.Abs(x.z)+Mathf.Abs(y.z)+Mathf.Abs(z.z)));
        }

        private void UpdateBoolean(Ray ray, Quaternion rotation, bool down, bool desktop)
        {
            if (m_Cutter == null) SetBooleanShape(0);
            m_CutterScale = Mathf.Clamp(m_CutterScale * Mathf.Pow(1.2f, StickStep(desktop).y), 0.05f, 20);
            var center = desktop && FindTarget(ray, true, false, out var surface) ? surface.Point :
                ray.GetPoint((desktop ? 0.6f : 0.08f) * App.METERS_TO_UNITS);
            var size = m_Cutter.localBounds.size;
            float scale = 0.15f * App.METERS_TO_UNITS * App.Scene.ActiveCanvas.Pose.scale * m_CutterScale /
                Mathf.Max(size.x, size.y, size.z);
            var frame = Matrix4x4.TRS(center, rotation, Vector3.one * scale) *
                Matrix4x4.Translate(-m_Cutter.localBounds.center);
            DrawWire(m_Cutter, frame);
            var bounds = TransformBounds(m_Cutter.localBounds, frame);
            ModelWidget target = null;
            var modelFrame = Matrix4x4.identity;
            float closest = float.PositiveInfinity;
            foreach (var widget in WidgetManager.m_Instance.ModelWidgets.Concat(WidgetManager.m_Instance.EditableModelWidgets))
            {
                if (!CanTarget(widget, App.Scene.ActiveCanvas)) continue;
                foreach (var filter in widget.GetMeshes())
                {
                    var renderer = filter.GetComponent<Renderer>();
                    if (!renderer.gameObject.activeInHierarchy || !renderer.bounds.Intersects(bounds)) continue;
                    var shape = widget as EditableModelWidget;
                    var doc = shape != null ? shape.GetBlocksTopology() : widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
                    if (doc == null) continue;
                    MMesh mesh;
                    Matrix4x4 local;
                    if (shape != null) { mesh = doc.meshes[0]; local = shape.BlocksLocalToWorld; }
                    else if (filter.TryGetComponent(out BlocksMeshPart part))
                    {
                        mesh = doc.meshes[part.DocumentIndex];
                        local = filter.transform.localToWorldMatrix;
                    }
                    else continue;
                    float distance = renderer.bounds.SqrDistance(center);
                    if (distance >= closest) continue;
                    closest = distance;
                    target = widget;
                    modelFrame = local * Matrix4x4.Scale(Vector3.one*App.METERS_TO_UNITS) * mesh.GetTransform().inverse;
                }
            }
            if (target == null || !down) return;
            try { ApplyBoolean(target, modelFrame.inverse * frame); }
            catch (Exception ex)
            {
                Debug.LogWarning($"[BlocksBoolean] Rejected operation: {ex.Message}");
                OutputWindowScript.Error("Could not apply the Boolean operation to this geometry.");
            }
        }

        private void ApplyBoolean(ModelWidget widget, Matrix4x4 toModel)
        {
            var doc = widget is EditableModelWidget shape ? shape.GetBlocksTopology() :
                widget.EditableBlocksDocument ?? widget.Model.BlocksSource;
            var material = BlocksModelImporter.PaintMaterial(doc, App.BrushColor.CurrentColor);
            var cutter = TransformMesh(m_Cutter,toModel,0,MMesh.GROUP_NONE,Vector3.zero,Quaternion.identity,material.materialId);
            var operation = BooleanModes[m_BooleanMode];
            widget.EditBlocksMeshes(source =>
            {
                var meshes = new List<MMesh>(source.meshes);
                var origin = meshes.Aggregate(Vector3.zero,(sum,m) => sum+m.offset)/meshes.Count;
                int nextId = meshes.Max(m => m.id)+1;
                var targets = meshes.Where(m => m.faceCount != 0 && m.bounds.Intersects(cutter.bounds)).ToList();
                if (targets.Count == 0) return null;
                // The accumulator is placed only once even if the cutter touches several meshes.
                var union = cutter;
                foreach (var target in targets)
                {
                    var pieces = CsgOperations.DoCsgOperation(target, operation == Operation.UNION ? union : cutter, operation);
                    if (operation == Operation.UNION)
                    {
                        if (pieces.Count != 1) return null;
                        union = pieces[0];
                        pieces.Clear();
                        if (target == targets[targets.Count-1]) pieces.Add(union);
                    }
                    int index = meshes.IndexOf(target);
                    if (pieces.Count == 0)
                        meshes[index] = new MMesh(target.id,target.offset,target.rotation,new Dictionary<int,Vertex>(),
                            new Dictionary<int,Face>(),target.groupId,target.remixIds);
                    for (int i = 0; i < pieces.Count; i++)
                    {
                        var piece = pieces[i];
                        var offset = i == 0 ? target.offset : origin;
                        var frame = Matrix4x4.TRS(offset,target.rotation,Vector3.one).inverse * piece.GetTransform();
                        var result = TransformMesh(piece,frame,i == 0 ? target.id : nextId++,target.groupId,offset,target.rotation);
                        if (i == 0) meshes[index] = result;
                        else meshes.Add(result);
                    }
                }
                return meshes;
            },material);
        }
    }
}
