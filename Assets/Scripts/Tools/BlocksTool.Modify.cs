// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private const float TipRadius = 0.005f * App.METERS_TO_UNITS;
        private const float PickRadius = TipRadius + 0.002f * App.METERS_TO_UNITS;
        private readonly List<int> m_MoveVertices = new();
        private readonly List<Face> m_AdjacentFaces = new();
        private readonly List<LineRenderer> m_PreviewLines = new();
        private Vector3 m_MouseDrag;

        // Reshape prefers vertices over edges, and edges over faces, as in Blocks' Selector.
        private static void PickBoundary(FaceHit candidate, Vector3 tip, ref FaceHit hit, ref float closest)
        {
            var ids = candidate.Face.vertexIds;
            var start = candidate.Vertex(ids[0]);
            for (int i = 0; i < ids.Count; ++i)
            {
                var end = candidate.Vertex(ids[(i + 1) % ids.Count]);
                float distance = Vector3.Distance(tip, start);
                if (distance <= PickRadius && (hit.Kind != Element.Vertex || distance < closest))
                {
                    hit = candidate;
                    hit.Kind = Element.Vertex;
                    hit.Index = i;
                    hit.Point = start;
                    closest = distance;
                }
                if (hit.Kind != Element.Vertex)
                {
                    var edge = end - start;
                    if (edge.sqrMagnitude > 0)
                    {
                        var point = start + edge * Mathf.Clamp01(Vector3.Dot(tip - start, edge) / edge.sqrMagnitude);
                        distance = Vector3.Distance(tip, point);
                        if (distance <= PickRadius && (hit.Kind == Element.Face || distance < closest))
                        {
                            hit = candidate;
                            hit.Kind = Element.Edge;
                            hit.Index = i;
                            hit.Point = point;
                            closest = distance;
                        }
                    }
                }
                start = end;
            }
        }

        private void ShowPoint(Vector3 center)
        {
            var camera = App.VrSdk.GetVrCamera().transform;
            float radius = TipRadius;
            BeginOutline(4, true);
            m_Outline.SetPosition(0, center + camera.up * radius);
            m_Outline.SetPosition(1, center + camera.right * radius);
            m_Outline.SetPosition(2, center - camera.up * radius);
            m_Outline.SetPosition(3, center - camera.right * radius);
        }

        private void ShowElement(FaceHit hit, Matrix4x4 motion)
        {
            var ids = hit.Face.vertexIds;
            if (hit.Kind == Element.Vertex)
            {
                ShowPoint(motion.MultiplyPoint3x4(hit.Vertex(ids[hit.Index])));
            }
            else if (hit.Kind == Element.Edge)
            {
                BeginOutline(2, false);
                m_Outline.SetPosition(0, motion.MultiplyPoint3x4(hit.Vertex(ids[hit.Index])));
                m_Outline.SetPosition(1, motion.MultiplyPoint3x4(hit.Vertex(ids[(hit.Index + 1) % ids.Count])));
            }
            else
            {
                BeginOutline(ids.Count, true);
                for (int i = 0; i < ids.Count; i++)
                    m_Outline.SetPosition(i, motion.MultiplyPoint3x4(hit.Vertex(ids[i])));
            }
        }

        private void StartMove(FaceHit hit)
        {
            var ids = hit.Face.vertexIds;
            if (hit.Kind == Element.Face) m_MoveVertices.AddRange(ids);
            else
            {
                m_MoveVertices.Add(ids[hit.Index]);
                if (hit.Kind == Element.Edge) m_MoveVertices.Add(ids[(hit.Index + 1) % ids.Count]);
            }

            var adjacent = new HashSet<int>();
            foreach (int vertex in m_MoveVertices) adjacent.UnionWith(hit.Mesh.reverseTable[vertex]);
            foreach (int faceId in adjacent) m_AdjacentFaces.Add(hit.Mesh.GetFace(faceId));
            PreparePreviewLines(m_AdjacentFaces.Count, true);
        }

        private void PreparePreviewLines(int count, bool closed)
        {
            while (m_PreviewLines.Count < count)
            {
                var child = new GameObject("Blocks move preview");
                child.transform.SetParent(transform, false);
                var line = child.AddComponent<LineRenderer>();
                line.sharedMaterial = m_Material;
                line.useWorldSpace = true;
                line.loop = true;
                line.widthMultiplier = m_Outline.widthMultiplier * 0.55f;
                m_PreviewLines.Add(line);
            }
            for (int i = 0; i < m_PreviewLines.Count; i++)
            {
                m_PreviewLines[i].loop = closed;
                m_PreviewLines[i].enabled = i < count;
            }
        }

        private void UpdateMove(Ray ray, Quaternion rotation, bool held, bool desktop, Vector2 mouseDelta)
        {
            Matrix4x4 motion;
            if (desktop)
            {
                var camera = App.VrSdk.GetVrCamera();
                var screenPoint = camera.WorldToScreenPoint(m_Target.Point);
                m_MouseDrag += camera.ScreenToWorldPoint(screenPoint + (Vector3)mouseDelta) -
                    camera.ScreenToWorldPoint(screenPoint);
                motion = Matrix4x4.Translate(m_MouseDrag);
            }
            else
            {
                // Keep each grabbed vertex at the same offset in the controller's frame.
                var turn = rotation * Quaternion.Inverse(m_StartRotation);
                motion = Matrix4x4.TRS(ray.origin, turn, Vector3.one) * Matrix4x4.Translate(-m_StartPosition);
            }

            if (!held)
            {
                const float minMove = 0.001f * App.METERS_TO_UNITS;
                foreach (int id in m_MoveVertices)
                {
                    var point = m_Target.Vertex(id);
                    if ((motion.MultiplyPoint3x4(point) - point).sqrMagnitude <= minMove * minMove) continue;
                    var meshToWorld = m_Target.LocalToWorld *
                        Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS);
                    var meshMotion = meshToWorld.inverse * motion * meshToWorld;
                    if (!m_Target.Widget.MoveBlocksVertices(m_Target.Mesh.id, m_MoveVertices, meshMotion))
                        OutputWindowScript.Error("That move would collapse a Blocks face.");
                    break;
                }
                CancelGesture();
                return;
            }

            ShowElement(m_Target, motion);
            for (int i = 0; i < m_AdjacentFaces.Count; ++i)
            {
                var ids = m_AdjacentFaces[i].vertexIds;
                var line = m_PreviewLines[i];
                line.enabled = true;
                line.positionCount = ids.Count;
                for (int j = 0; j < ids.Count; j++)
                {
                    var position = m_Target.Vertex(ids[j]);
                    if (m_MoveVertices.Contains(ids[j])) position = motion.MultiplyPoint3x4(position);
                    line.SetPosition(j, position);
                }
            }
        }

        private void ClearMovePreview()
        {
            m_MouseDrag = Vector3.zero;
            m_MoveVertices.Clear();
            m_AdjacentFaces.Clear();
            foreach (var line in m_PreviewLines) line.enabled = false;
        }
    }
}
