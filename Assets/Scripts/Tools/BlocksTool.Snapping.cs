// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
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
            internal FaceHit Hit;
            internal BlocksSnapGeometry.Match Match;
            // Stored in reference axes, so changing the snap target resets the
            // sticky turn and moving the reference carries its orientation along.
            internal Quaternion? AlignedTurn;
            internal (int index, bool reversed)? FaceAxis;
        }

        private readonly Dictionary<MMesh, BlocksSnapGeometry> m_SnapGeometry = new();
        private SnapTarget m_SnapTarget;
        private bool m_SnapLocked;
        private Quaternion m_GroupSnapTurn = Quaternion.identity;
        private bool m_HasSnapPreview;
        private Material m_SnapPreviewMaterial;

        private void SetSnapLock(bool locked, bool desktop)
        {
            if (locked && !m_SnapLocked && !desktop)
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
            m_SnapLocked = locked;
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
            var box = BlocksSnapGeometry.TransformBounds(source.localBounds, from);
            const float margin = 0.02f * App.METERS_TO_UNITS;
            float reach = Mathf.Max(box.extents.x, Mathf.Max(box.extents.y, box.extents.z)) + margin;
            var best = new SnapTarget();
            // Pinned meshes are valid references. Only the held mesh changes.
            foreach (var part in TargetParts(sample: true, snapReferences: true))
            {
                // Preserve the center search for thin parts. A corner can extend
                // outside that sphere, so also check the gap between the bounds.
                if (part.Bounds.SqrDistance(box.center) > reach * reach &&
                    part.Bounds.SqrDistance(box.ClosestPoint(part.Bounds.center)) > margin * margin) continue;
                if (!part.Resolve(out var hit, out _)) continue;
                if (!Cloning && ((hit.Widget == sourceWidget && hit.Mesh == source) ||
                    (MeshMode && MeshSelected(hit)))) continue;
                var match = BlocksSnapGeometry.Get(m_SnapGeometry, hit.Mesh).Detect(
                    BlocksSnapGeometry.Get(m_SnapGeometry, source), from, hit.NativeMeshToWorld);
                if (!match.PreferredOver(best.Match)) continue;
                best = new SnapTarget { Hit = hit, Match = match };
            }
            return best;
        }

        private void RefreshStampSnap(MMesh source, FaceHit rebound, Dictionary<int, Transform> parts)
        {
            // A stamp continues the same drag. Keep the wand hysteresis and the
            // locked reference so the new copy cannot immediately attract the source.
            m_SnapGeometry.Clear();
            if (!m_HasSnapPreview || m_SnapTarget.Match.Kind == Space.Universal) return;
            if (source != rebound.Mesh)
            {
                // Adoption can change the source coordinate system.
                ClearMoveSnap();
                return;
            }

            if (RefreshSnapReference()) return;
            // The layer edit can replace renderers even on unchanged meshes.
            var hit = m_SnapTarget.Hit;
            if (hit.Widget == rebound.Widget && hit.Matches(rebound.Widget.EditableBlocksDocument) &&
                parts.TryGetValue(hit.DocumentIndex, out var part))
            {
                m_SnapTarget.Hit.Part = part;
                if (RefreshSnapReference()) return;
            }
            ClearMoveSnap();
        }

        private bool SnapReferenceValid() =>
            !m_SnapLocked || !m_HasSnapPreview || RefreshSnapReference();

        private bool RefreshSnapReference()
        {
            if (m_SnapTarget.Match.Kind == Space.Universal) return true;
            if (!Current(m_SnapTarget.Hit, sample: true)) return false;
            m_SnapTarget.Hit.LocalToWorld = m_SnapTarget.Hit.CurrentFrame;
            return true;
        }

        // Explicit wand snaps use the configured canvas grid even when automatic
        // snapping is off. Resizing a model must not resize that grid.
        private static float WorldGridSize =>
            SelectionManager.m_Instance.ConfiguredSnappingGridSize * App.Scene.ActiveCanvas.Pose.scale;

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
            bool releasing, bool desktop, out Matrix4x4 correction, Matrix4x4 meshMotion = default)
        {
            correction = Matrix4x4.identity;
            var phase = BlocksSnapPose.GetPhase(pressure, m_SnapLocked, releasing);
            if (phase == BlocksSnapPose.Phase.Free)
            {
                m_SnapLocked = false;
                m_HasSnapPreview = false;
                m_SnapTarget = default;
                m_GroupSnapTurn = Quaternion.identity;
                PreparePreviewLines(0, false);
                return true;
            }
            bool engage = phase == BlocksSnapPose.Phase.Locked;
            if (!engage || !m_HasSnapPreview) m_SnapTarget = DetectMoveSnap(source, sourceWidget, from);
            else if (!RefreshSnapReference()) return false;
            m_HasSnapPreview = true;

            var canvas = App.Scene.ActiveCanvas;
            bool universal = m_SnapTarget.Match.Kind == Space.Universal;
            var to = universal ? canvas.transform.localToWorldMatrix : m_SnapTarget.Hit.NativeMeshToWorld;
            var axes = universal ? canvas.transform.rotation : BlocksSnapPose.PartAxes(to);
            var origin = universal ? canvas.transform.position : to.MultiplyPoint3x4(m_SnapTarget.Hit.Mesh.localBounds.center);
            var snap = BlocksSnapPose.Solve(m_SnapTarget.Match, from, to, source.localBounds, origin, axes, WorldGridSize,
                m_SnapTarget.AlignedTurn, m_SnapTarget.FaceAxis);
            m_SnapTarget.AlignedTurn = snap.AlignedTurn;
            m_SnapTarget.FaceAxis = snap.FaceAxis;
            DrawMoveSnapGuides(snap, to, origin, axes, source, from);
            if (!engage)
            {
                if (MeshMode && m_Selection.Count > 1) DrawSelectionSnap(m_Selection, snap.Correction * meshMotion);
                else DrawSnapWire(source, snap.Correction * from);
            }
            if (engage) correction = snap.Correction;
            SetSnapLock(engage, desktop);
            return true;
        }

        private void DrawSnapWire(MMesh mesh, Matrix4x4 frame)
        {
            if (m_SnapPreviewMaterial == null)
                m_SnapPreviewMaterial = new Material(m_Material) { color = new Color(1, 0.72f, 0.2f) };
            DrawWire(mesh, frame, m_SnapPreviewMaterial);
        }

        private void DrawMoveSnapGuides(BlocksSnapPose snap, Matrix4x4 to, Vector3 origin, Quaternion axes,
            MMesh source, Matrix4x4 from)
        {
            var match = m_SnapTarget.Match;
            bool gpu = (m_PreviewBatch ??= new PreviewBatch()).Begin();
            int lineCount = match.Kind == Space.Face && !snap.HasEdge ? 3 : 4;
            PreparePreviewLines(gpu ? 0 : lineCount, false);
            int index = 0;
            if (match.Kind == Space.Face)
            {
                Outline(from, source, match.SourceFace);
                Outline(to, m_SnapTarget.Hit.Mesh, match.TargetFace);
                if (snap.HasEdge) Segment(snap.EdgeStart, snap.EdgeEnd);
            }
            else
            {
                bool mesh = match.Kind == Space.Mesh;
                var pivot = mesh ? origin : snap.To;
                float length = mesh ? BlocksSnapGeometry.TransformBounds(m_SnapTarget.Hit.Mesh.localBounds, to).extents.magnitude :
                    0.06f * App.METERS_TO_UNITS;
                for (int i = 0; i < 3; i++)
                {
                    Vector3 direction = Vector3.zero;
                    direction[i] = length;
                    var extent = axes * direction;
                    Segment(pivot - extent, pivot + extent);
                }
            }
            // Show the actual correction, even for an off-centre mesh-axis snap.
            Segment(snap.From, snap.To);
            if (gpu)
            {
                m_PreviewBatch.AddDot(snap.To);
                if (match.Kind == Space.Mesh && origin != snap.To) m_PreviewBatch.AddDot(origin);
                m_PreviewBatch.Flush(gameObject.layer, false);
            }

            void Outline(Matrix4x4 frame, MMesh mesh, BlocksSnapGeometry.Polygon polygon)
            {
                // A snap may use one triangle of a warped face. Show the editable perimeter.
                var loop = polygon.NativeFace.vertexIds;
                if (gpu)
                {
                    m_PreviewBatch.AddFace(mesh, polygon.NativeFace, frame);
                    return;
                }
                var line = m_PreviewLines[index++];
                line.loop = true;
                line.positionCount = loop.Count;
                for (int i = 0; i < loop.Count; i++)
                    line.SetPosition(i, frame.MultiplyPoint3x4(mesh.VertexPositionInMeshCoords(loop[i])));
            }
            void Segment(Vector3 a, Vector3 b)
            {
                if (gpu)
                {
                    m_PreviewBatch.AddSegment(a, b);
                    return;
                }
                var line = m_PreviewLines[index++];
                line.positionCount = 2;
                line.SetPosition(0, a);
                line.SetPosition(1, b);
            }
        }
    }
}
