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

        private void ShowPoint(Vector3 center, bool weld = false)
        {
            var camera = App.VrSdk.GetVrCamera().transform;
            float radius = TipRadius;
            BeginOutline(4, true);
            if (weld)
            {
                // Two triangles meeting at the vertex distinguish a topology
                // change from the ordinary diamond used for alignment.
                var right = camera.right * radius;
                var up = camera.up * (0.75f * radius);
                m_Outline.SetPosition(0, center - right + up);
                m_Outline.SetPosition(1, center - right - up);
                m_Outline.SetPosition(2, center + right + up);
                m_Outline.SetPosition(3, center + right - up);
                return;
            }
            m_Outline.SetPosition(0, center + camera.up * radius);
            m_Outline.SetPosition(1, center + camera.right * radius);
            m_Outline.SetPosition(2, center - camera.up * radius);
            m_Outline.SetPosition(3, center - camera.right * radius);
        }

        private void ShowElement(FaceHit hit, Matrix4x4 motion)
        {
            BeginOutline(0, false);
            DrawPartOutline(m_Outline, hit, motion);
        }

        internal static void DrawPartOutline(LineRenderer line, FaceHit hit, Matrix4x4 motion)
        {
            var ids = hit.Face.vertexIds;
            line.loop = hit.Kind != Element.Edge;
            if (hit.Kind == Element.Vertex)
            {
                var point = motion.MultiplyPoint3x4(hit.Vertex(ids[hit.Index]));
                var camera = App.VrSdk.GetVrCamera().transform;
                line.positionCount = 4;
                line.SetPosition(0, point + camera.up * TipRadius);
                line.SetPosition(1, point + camera.right * TipRadius);
                line.SetPosition(2, point - camera.up * TipRadius);
                line.SetPosition(3, point - camera.right * TipRadius);
            }
            else if (hit.Kind == Element.Edge)
            {
                line.positionCount = 2;
                line.SetPosition(0, motion.MultiplyPoint3x4(hit.Vertex(ids[hit.Index])));
                line.SetPosition(1, motion.MultiplyPoint3x4(hit.Vertex(ids[(hit.Index + 1) % ids.Count])));
            }
            else
            {
                line.positionCount = ids.Count;
                for (int i = 0; i < ids.Count; i++)
                    line.SetPosition(i, motion.MultiplyPoint3x4(hit.Vertex(ids[i])));
            }
        }

        private void GrowPreviewLines(int count)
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
        }

        private void PreparePreviewLines(int count, bool closed)
        {
            GrowPreviewLines(count);
            for (int i = 0; i < m_PreviewLines.Count; i++)
            {
                m_PreviewLines[i].loop = closed;
                m_PreviewLines[i].enabled = i < count;
            }
        }

        private void ClearMovePreview()
        {
            RestoreMoveSurfaces();
            m_StepTargets = null;
            m_GroupStep = false;
            m_MouseDrag = Vector3.zero;
            foreach (var line in m_PreviewLines) line.enabled = false;
        }
    }
}
