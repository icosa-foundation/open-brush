// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private const float PickRadius = 0.012f * App.METERS_TO_UNITS;
        private int m_VertexIndex;
        private readonly List<int> m_MoveVertices = new();
        private readonly List<Face> m_AdjacentFaces = new();
        private readonly List<LineRenderer> m_PreviewLines = new();
        private Vector3 m_MoveDelta;

        // The hit face limits selection to its visible polygon boundary, including concave faces.
        private bool PickElement(FaceHit hit)
        {
            if (Mode != EditMode.MoveEdge && Mode != EditMode.MoveVertex) return true;
            var ids = hit.Face.vertexIds;
            float best = PickRadius * PickRadius;
            m_VertexIndex = -1;
            for (int i = 0; i < ids.Count; ++i)
            {
                var point = hit.Vertex(ids[i]);
                if (Mode == EditMode.MoveEdge)
                {
                    var edge = hit.Vertex(ids[(i + 1) % ids.Count]) - point;
                    if (edge.sqrMagnitude == 0) continue;
                    point += edge * Mathf.Clamp01(Vector3.Dot(hit.Point - point, edge) / edge.sqrMagnitude);
                }
                float squared = (point - hit.Point).sqrMagnitude;
                if (squared <= best)
                {
                    best = squared;
                    m_VertexIndex = i;
                }
            }
            return m_VertexIndex >= 0;
        }

        private void ShowElement(FaceHit hit, Vector3 offset)
        {
            var ids = hit.Face.vertexIds;
            if (Mode == EditMode.MoveVertex)
            {
                var center = hit.Vertex(ids[m_VertexIndex]) + offset;
                var camera = App.VrSdk.GetVrCamera().transform;
                float radius = PickRadius * 0.35f;
                BeginOutline(4, true);
                m_Outline.SetPosition(0, center + camera.up * radius);
                m_Outline.SetPosition(1, center + camera.right * radius);
                m_Outline.SetPosition(2, center - camera.up * radius);
                m_Outline.SetPosition(3, center - camera.right * radius);
            }
            else if (Mode == EditMode.MoveEdge)
            {
                BeginOutline(2, false);
                m_Outline.SetPosition(0, hit.Vertex(ids[m_VertexIndex]) + offset);
                m_Outline.SetPosition(1, hit.Vertex(ids[(m_VertexIndex + 1) % ids.Count]) + offset);
            }
            else
            {
                BeginOutline(ids.Count, true);
                for (int i = 0; i < ids.Count; i++) m_Outline.SetPosition(i, hit.Vertex(ids[i]) + offset);
            }
        }

        private void StartMove(FaceHit hit)
        {
            var ids = hit.Face.vertexIds;
            if (Mode == EditMode.MoveFace) m_MoveVertices.AddRange(ids);
            else
            {
                m_MoveVertices.Add(ids[m_VertexIndex]);
                if (Mode == EditMode.MoveEdge) m_MoveVertices.Add(ids[(m_VertexIndex + 1) % ids.Count]);
            }

            var adjacent = new HashSet<int>();
            foreach (int vertex in m_MoveVertices) adjacent.UnionWith(hit.Mesh.reverseTable[vertex]);
            foreach (int faceId in adjacent) m_AdjacentFaces.Add(hit.Mesh.GetFace(faceId));
            while (m_PreviewLines.Count < m_AdjacentFaces.Count)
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
        }

        private void UpdateMove(Ray ray, bool held, bool desktop, Vector2 mouseDelta)
        {
            if (desktop)
            {
                var camera = App.VrSdk.GetVrCamera();
                var screenPoint = camera.WorldToScreenPoint(m_Target.Point);
                m_MoveDelta += camera.ScreenToWorldPoint(screenPoint + (Vector3)mouseDelta) -
                    camera.ScreenToWorldPoint(screenPoint);
            }
            else m_MoveDelta = ray.origin - m_StartPosition;

            if (!held)
            {
                if (m_MoveDelta.magnitude > 0.001f * App.METERS_TO_UNITS)
                {
                    var local = m_Target.Part.InverseTransformVector(m_MoveDelta) / App.METERS_TO_UNITS;
                    if (!m_Target.Widget.MoveBlocksVertices(m_Target.Mesh.id, m_MoveVertices, local))
                        OutputWindowScript.Error("That move would collapse a Blocks face.");
                }
                CancelGesture();
                return;
            }

            ShowElement(m_Target, m_MoveDelta);
            for (int i = 0; i < m_AdjacentFaces.Count; ++i)
            {
                var ids = m_AdjacentFaces[i].vertexIds;
                var line = m_PreviewLines[i];
                line.enabled = true;
                line.positionCount = ids.Count;
                for (int j = 0; j < ids.Count; j++)
                {
                    var position = m_Target.Vertex(ids[j]);
                    if (m_MoveVertices.Contains(ids[j])) position += m_MoveDelta;
                    line.SetPosition(j, position);
                }
            }
        }

        private void ClearMovePreview()
        {
            m_MoveDelta = Vector3.zero;
            m_MoveVertices.Clear();
            m_AdjacentFaces.Clear();
            foreach (var line in m_PreviewLines) line.enabled = false;
        }
    }
}
