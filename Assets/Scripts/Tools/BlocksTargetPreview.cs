// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    // Draw only on the frame the tool has a target. Nothing is added to the widget or its material.
    internal sealed class BlocksTargetPreview
    {
        private Material m_Material;
        private MaterialPropertyBlock m_Properties;
        // DrawMesh queues a reference to each polygon. Reusing a single mesh
        // across pointers would draw the last face at every pointer's position.
        private readonly List<(Mesh Polygon, MMesh Mesh, Face Face)> m_Polygons = new();
        private readonly List<Vector3> m_Positions = new();

        internal void Draw(BlocksTool.FaceHit hit, bool whole, Color color, int slot = 0)
        {
            Mesh mesh;
            Matrix4x4 frame;
            if (whole)
            {
                mesh = hit.Part.GetComponent<MeshFilter>().sharedMesh;
                frame = hit.Part.localToWorldMatrix;
            }
            else
            {
                while (m_Polygons.Count <= slot) m_Polygons.Add(default);
                var (polygon, source, face) = m_Polygons[slot];
                if (polygon == null) polygon = new Mesh { name = "Blocks face preview" };
                if (source != hit.Mesh || face != hit.Face)
                {
                    m_Polygons[slot] = (polygon, hit.Mesh, hit.Face);
                    m_Positions.Clear();
                    foreach (var tri in hit.Face.GetTriangulation(hit.Mesh))
                    {
                        m_Positions.Add(hit.Mesh.VertexPositionInMeshCoords(tri.vertId0) * App.METERS_TO_UNITS);
                        m_Positions.Add(hit.Mesh.VertexPositionInMeshCoords(tri.vertId1) * App.METERS_TO_UNITS);
                        m_Positions.Add(hit.Mesh.VertexPositionInMeshCoords(tri.vertId2) * App.METERS_TO_UNITS);
                    }
                    polygon.Clear();
                    polygon.indexFormat = m_Positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    polygon.SetVertices(m_Positions);
                    var indices = new int[m_Positions.Count];
                    for (int i = 0; i < indices.Length; ++i) indices[i] = i;
                    polygon.SetTriangles(indices, 0);
                }
                mesh = polygon;
                frame = hit.LocalToWorld;
            }
            DrawMesh(mesh, frame, hit.Part.gameObject.layer, color);
        }

        internal void DrawMesh(Mesh mesh, Matrix4x4 frame, int layer, Color color)
        {
            if (m_Material == null)
            {
                m_Material = new Material(Resources.Load<Shader>("Shaders/BlocksTargetTint"));
                m_Properties = new MaterialPropertyBlock();
            }
            m_Properties.SetColor("_Tint", color);
            for (int slot = 0; slot < mesh.subMeshCount; ++slot)
                Graphics.DrawMesh(mesh, frame, m_Material, layer, null, slot,
                    m_Properties, ShadowCastingMode.Off, false);
        }

        internal void Dispose()
        {
            if (m_Material != null) Object.Destroy(m_Material);
            foreach (var entry in m_Polygons)
                if (entry.Polygon != null) Object.Destroy(entry.Polygon);
            m_Polygons.Clear();
            m_Material = null;
            m_Properties = null;
        }
    }
}
