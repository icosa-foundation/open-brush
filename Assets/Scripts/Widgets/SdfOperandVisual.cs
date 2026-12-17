// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using IsoMesh;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    /// Transient standalone operand display. Never registers an SDF object or sketch widget.
    internal sealed class SdfOperandVisual
    {
        private readonly GameObject m_Object;
        private readonly MeshFilter m_Filter;
        private readonly MeshRenderer m_Renderer;
        private readonly Material m_Material;
        private readonly Mapper m_Mapper = new Mapper();
        private SdfStencil.PrimitiveDefinition? m_Primitive;
        private SDFMeshAsset m_Asset;
        private bool m_Built;
        private Mesh m_Mesh;
        private static readonly int[,] sm_Tetrahedra =
        {
            {0, 1, 3, 7}, {0, 3, 2, 7}, {0, 2, 6, 7},
            {0, 6, 4, 7}, {0, 4, 5, 7}, {0, 5, 1, 7},
        };

        internal SdfOperandVisual(Transform parent)
        {
            m_Object = new GameObject("SDF operand preview");
            m_Object.transform.SetParent(parent, false);
            m_Filter = m_Object.AddComponent<MeshFilter>();
            m_Renderer = m_Object.AddComponent<MeshRenderer>();
            m_Material = new Material(Resources.Load<Shader>("Shaders/SdfOperand"));
            m_Renderer.sharedMaterial = m_Material;
            m_Renderer.shadowCastingMode = ShadowCastingMode.Off;
            m_Renderer.receiveShadows = false;
        }

        internal void Update(SdfStencil.ComponentDefinition component, bool selected, bool visible)
        {
            m_Object.transform.localPosition = component.Transform.translation;
            m_Object.transform.localRotation = component.Transform.rotation;
            m_Object.transform.localScale = Vector3.one * component.Transform.scale;
            m_Object.layer = m_Object.transform.parent.gameObject.layer;
            bool geometryChanged = !m_Built || m_Asset != component.MeshAsset ||
                m_Primitive.HasValue != component.Primitive.HasValue ||
                (component.IsPrimitive && (m_Primitive.Value.Type != component.Primitive.Value.Type ||
                m_Primitive.Value.Geometry != component.Primitive.Value.Geometry));
            if (geometryChanged) { Build(component); }
            Color color = component.Operation == SDFCombineType.SmoothSubtract
                ? new Color(1f, 0.35f, 0.2f) : component.Operation == SDFCombineType.SmoothIntersect
                ? new Color(0.7f, 0.4f, 1f) : new Color(0.2f, 0.8f, 1f);
            if (selected) { color = new Color(1f, 0.8f, 0.2f); }
            color.a = selected ? 0.35f : 0.12f;
            m_Material.SetColor("_Color", color);
            m_Renderer.enabled = visible;
        }

        internal float DistanceToSurface(Vector3 position)
        {
            if (!m_Renderer.enabled || !m_Built) { return float.PositiveInfinity; }
            return Mathf.Abs(m_Mapper.Map(m_Object.transform.InverseTransformPoint(position))) *
                Mathf.Abs(m_Object.transform.lossyScale.x);
        }

        internal void Hide() { m_Renderer.enabled = false; }

        private void Build(SdfStencil.ComponentDefinition component)
        {
            m_Primitive = component.Primitive;
            m_Asset = component.MeshAsset;
            SDFGPUData data;
            SdfStencil.ComponentDefinition standalone;
            if (component.IsPrimitive)
            {
                var primitive = component.Primitive.Value;
                data = new SDFGPUData { Type = (int)primitive.Type + 1, Data = primitive.Geometry };
                standalone = new SdfStencil.ComponentDefinition(new SdfStencil.PrimitiveDefinition(
                    primitive.Type, primitive.Geometry, TrTransform.identity,
                    SDFCombineType.SmoothUnion, 0f, false));
            }
            else
            {
                component.MeshAsset.GetDataArrays(out float[] samples, out float[] uvs);
                m_Mapper.SetMeshData(samples, uvs);
                data = new SDFGPUData
                {
                    Type = 0, Data = new Vector4(component.MeshAsset.Size, 0, 0),
                    MinBounds = component.MeshAsset.MinBounds, MaxBounds = component.MeshAsset.MaxBounds,
                };
                standalone = new SdfStencil.ComponentDefinition(component.MeshAsset,
                    TrTransform.identity, SDFCombineType.SmoothUnion, 0f, false);
            }
            data.Transform = Matrix4x4.identity;
            data.Flip = 1;
            data.CombineType = 0;
            data.Smoothing = 0.0001f;
            m_Mapper.SetData(new[] { data }, new SDFMaterialGPU[0]);
            m_Mapper.SetSettings(new SDFGroup.Settings { NormalSmoothing = 0.002f });
            Bounds bounds = SdfStencil.CalculatePreviewBounds(new[] { standalone });
            bounds.Expand(Mathf.Max(bounds.size.Max() * 0.04f, 0.001f));
            Mesh next = Extract(bounds);
            m_Filter.sharedMesh = next;
            if (m_Mesh != null) { Object.Destroy(m_Mesh); }
            m_Mesh = next;
            m_Built = true;
        }

        private Mesh Extract(Bounds bounds)
        {
            // Small editing-only mesh, rebuilt for intrinsic geometry changes, not transform drags.
            const int cells = 20;
            const int side = cells + 1;
            var values = new float[side * side * side];
            Vector3 step = bounds.size / cells;
            for (int z = 0; z < side; ++z)
                for (int y = 0; y < side; ++y)
                    for (int x = 0; x < side; ++x)
                    {
                        values[x + side * (y + side * z)] = m_Mapper.Map(
                            bounds.min + Vector3.Scale(step, new Vector3(x, y, z)));
                    }
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var points = new Vector3[8];
            var samples = new float[8];
            var inside = new int[4];
            var outside = new int[4];
            for (int z = 0; z < cells; ++z)
                for (int y = 0; y < cells; ++y)
                    for (int x = 0; x < cells; ++x)
                    {
                        for (int i = 0; i < 8; ++i)
                        {
                            int px = x + (i & 1), py = y + ((i >> 1) & 1), pz = z + ((i >> 2) & 1);
                            points[i] = bounds.min + Vector3.Scale(step, new Vector3(px, py, pz));
                            samples[i] = values[px + side * (py + side * pz)];
                        }
                        for (int t = 0; t < 6; ++t)
                        {
                            int ni = 0, no = 0;
                            for (int j = 0; j < 4; ++j)
                            {
                                int i = sm_Tetrahedra[t, j];
                                if (samples[i] < 0f) { inside[ni++] = i; }
                                else { outside[no++] = i; }
                            }
                            if (ni == 0 || ni == 4) { continue; }
                            if (ni == 1 || ni == 3)
                            {
                                int lone = ni == 1 ? inside[0] : outside[0];
                                int[] others = ni == 1 ? outside : inside;
                                Triangle(Edge(lone, others[0]), Edge(lone, others[1]), Edge(lone, others[2]));
                            }
                            else
                            {
                                Vector3 a = Edge(inside[0], outside[0]), b = Edge(inside[0], outside[1]);
                                Vector3 c = Edge(inside[1], outside[0]), d = Edge(inside[1], outside[1]);
                                Triangle(a, b, c);
                                Triangle(b, d, c);
                            }
                        }
                    }
            var mesh = new Mesh { name = "SDF operand editing surface", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            var indices = new int[vertices.Count];
            for (int i = 0; i < indices.Length; ++i) { indices[i] = i; }
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;

            Vector3 Edge(int a, int b) => Vector3.Lerp(points[a], points[b],
                samples[a] / (samples[a] - samples[b]));
            void Triangle(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 normal = m_Mapper.MapNormal((a + b + c) / 3f);
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0f)
                {
                    Vector3 swap = b; b = c; c = swap;
                }
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                normals.Add(normal); normals.Add(normal); normals.Add(normal);
            }
        }

        internal void Dispose()
        {
            Object.Destroy(m_Object);
            Object.Destroy(m_Material);
            if (m_Mesh != null) { Object.Destroy(m_Mesh); }
        }
    }
}
