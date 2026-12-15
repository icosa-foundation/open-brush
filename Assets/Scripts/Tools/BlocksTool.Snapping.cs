// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;
using UnityEngine.InputSystem;
using Space = TiltBrush.BlocksSnapGeometry.Space;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private struct SnapTarget
        {
            internal ModelWidget Widget;
            internal Transform Part;
            internal MMesh Mesh;
            internal BlocksSnapGeometry.Match Match;
            internal Matrix4x4 Frame => (Widget is EditableModelWidget shape ?
                shape.BlocksLocalToWorld : Part.localToWorldMatrix) * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
            internal Quaternion Axes => Widget is EditableModelWidget ? Widget.transform.rotation : Part.rotation;
        }

        private readonly Dictionary<MMesh, BlocksSnapGeometry> m_SnapGeometry = new();
        private SnapTarget m_SnapTarget;
        private bool m_SnapLocked;
        private Quaternion m_GroupSnapTurn = Quaternion.identity;
        private bool m_HasSnapPreview;
        private Material m_SnapPreviewMaterial;

        private BlocksSnapGeometry Geometry(MMesh mesh)
        {
            if (!m_SnapGeometry.TryGetValue(mesh, out var geo)) m_SnapGeometry.Add(mesh, geo = new BlocksSnapGeometry(mesh));
            return geo;
        }

        private void ClearMoveSnap()
        {
            m_SnapTarget = default;
            m_GroupSnapTurn = Quaternion.identity;
            m_SnapLocked = false;
            m_HasSnapPreview = false;
            m_SnapGeometry.Clear();
        }

        private SnapTarget DetectMoveSnap(MMesh source, ModelWidget sourceWidget, Matrix4x4 from)
        {
            var box = TransformBounds(source.localBounds, from);
            float reach = Mathf.Max(box.extents.x, box.extents.y, box.extents.z) + 0.02f * App.METERS_TO_UNITS;
            var best = new SnapTarget();
            foreach (var widget in WidgetManager.m_Instance.ModelWidgets.Concat(WidgetManager.m_Instance.EditableModelWidgets))
            {
                // A pinned part is still a useful reference. Only the held part will be edited.
                if (!CanTarget(widget, App.Scene.ActiveCanvas, sample: true)) continue;
                foreach (var filter in widget.GetMeshes())
                {
                    if (!filter.gameObject.activeInHierarchy ||
                        filter.GetComponent<Renderer>().bounds.SqrDistance(box.center) > reach * reach) continue;
                    MMesh mesh;
                    if (widget is EditableModelWidget shape)
                    {
                        var topology = shape.GetBlocksTopology();
                        if (topology == null) continue;
                        mesh = topology.meshes[0];
                    }
                    else
                    {
                        var doc = widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
                        if (doc == null || !filter.TryGetComponent(out BlocksMeshPart part)) continue;
                        mesh = doc.meshes[part.DocumentIndex];
                    }
                    if (mesh.faceCount == 0 || (!m_Clone && widget == sourceWidget && mesh == source)) continue;
                    var candidate = new SnapTarget { Widget = widget, Part = filter.transform, Mesh = mesh };
                    var match = Geometry(mesh).Detect(Geometry(source), from, candidate.Frame);
                    if (match.Kind == Space.Universal) continue;
                    if (match.Kind < best.Match.Kind || (match.Kind == best.Match.Kind && match.Score >= best.Match.Score)) continue;
                    candidate.Match = match;
                    best = candidate;
                }
            }
            return best;
        }

        private bool SnapReferenceExists()
        {
            if (m_SnapTarget.Match.Kind == Space.Universal) return true;
            var widget = m_SnapTarget.Widget;
            if (m_SnapTarget.Part == null || !m_SnapTarget.Part.gameObject.activeInHierarchy ||
                !CanTarget(widget, App.Scene.ActiveCanvas, sample: true)) return false;
            var doc = widget is EditableModelWidget shape ? shape.GetBlocksTopology() :
                widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
            return doc != null && doc.meshes.Contains(m_SnapTarget.Mesh);
        }

        private static float MoveSnapPressure(bool desktop)
        {
            if (desktop)
            {
                if (Keyboard.current?.shiftKey.isPressed == true) return 1;
                return Keyboard.current?.altKey.isPressed == true ? 0.55f : 0;
            }
            return InputManager.Wand.IsTrackedObjectValid ? InputManager.Wand.GetTriggerValue() : 0;
        }

        // Return false when a locked reference disappears so a stale preview can't commit a free move.
        private bool UpdatePlacementSnap(MMesh source, ModelWidget sourceWidget, Matrix4x4 from, float pressure,
            bool releasing, bool desktop, out Matrix4x4 correction)
        {
            correction = Matrix4x4.identity;
            if (pressure < 0.5f && !(releasing && m_SnapLocked))
            {
                m_SnapLocked = false;
                m_HasSnapPreview = false;
                m_SnapTarget = default;
            m_GroupSnapTurn = Quaternion.identity;
                PreparePreviewLines(0, false);
                return true;
            }
            bool engage = pressure >= (m_SnapLocked ? 0.70f : 0.85f) || (releasing && m_SnapLocked);
            if (!engage || !m_HasSnapPreview) m_SnapTarget = DetectMoveSnap(source, sourceWidget, from);
            else if (!SnapReferenceExists()) return false;
            m_HasSnapPreview = true;

            var canvas = App.Scene.ActiveCanvas;
            bool universal = m_SnapTarget.Match.Kind == Space.Universal;
            var to = universal ? canvas.transform.localToWorldMatrix : m_SnapTarget.Frame;
            var axes = universal ? canvas.transform.rotation : m_SnapTarget.Axes;
            var origin = universal ? canvas.transform.position : to.MultiplyPoint3x4(m_SnapTarget.Mesh.localBounds.center);
            var grid = SelectionManager.m_Instance.SnappingGridSize * canvas.Pose.scale;
            var snap = BlocksSnapPose.Solve(m_SnapTarget.Match, from, to, source.localBounds, origin, axes, grid);
            DrawMoveSnapGuides(snap, to, origin, axes, from);
            if (!engage)
                DrawSnapWire(source, snap.Correction * from);
            if (engage)
            {
                if (!m_SnapLocked && !desktop)
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
                correction = snap.Correction;
            }
            m_SnapLocked = engage;
            return true;
        }

        private void DrawSnapWire(MMesh mesh, Matrix4x4 frame)
        {
            if (m_SnapPreviewMaterial == null)
                m_SnapPreviewMaterial = new Material(m_Material) { color = new Color(1, 0.72f, 0.2f) };
            DrawWire(mesh, frame, m_SnapPreviewMaterial);
        }

        private void DrawMoveSnapGuides(BlocksSnapPose snap, Matrix4x4 to, Vector3 origin, Quaternion axes, Matrix4x4 from)
        {
            var match = m_SnapTarget.Match;
            int index = 0;
            if (match.Kind == Space.Face)
            {
                PreparePreviewLines(snap.HasEdge ? 4 : 3, false);
                Outline(from, match.SourceFace);
                Outline(to, match.TargetFace);
                Segment(snap.From, snap.To);
                if (snap.HasEdge) Segment(snap.EdgeStart, snap.EdgeEnd);
            }
            else
            {
                PreparePreviewLines(4, false);
                bool mesh = match.Kind == Space.Mesh;
                var pivot = mesh ? origin : snap.To;
                float length = mesh ? TransformBounds(m_SnapTarget.Mesh.localBounds, to).extents.magnitude :
                    0.06f * App.METERS_TO_UNITS;
                for (int i = 0; i < 3; i++)
                {
                    Vector3 direction = Vector3.zero;
                    direction[i] = length;
                    var extent = axes * direction;
                    Segment(pivot - extent, pivot + extent);
                }
                Segment(snap.From, mesh ? origin : snap.To);
            }

            void Outline(Matrix4x4 frame, BlocksSnapGeometry.Polygon polygon)
            {
                var line = m_PreviewLines[index++];
                line.loop = true;
                line.positionCount = polygon.Points.Length;
                for (int i = 0; i < polygon.Points.Length; i++)
                    line.SetPosition(i, frame.MultiplyPoint3x4(polygon.Points[i]));
            }
            void Segment(Vector3 a, Vector3 b)
            {
                var line = m_PreviewLines[index++];
                line.positionCount = 2;
                line.SetPosition(0, a);
                line.SetPosition(1, b);
            }
        }
    }
}
