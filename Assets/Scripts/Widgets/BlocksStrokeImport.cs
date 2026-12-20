// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using UnityEngine;

namespace TiltBrush
{
    internal static class BlocksStrokeImport
    {
        internal enum Kind { Unsupported, Hull, ConcaveHull, Surface }

        // Selection availability is queried every frame. Do not read vertex data here.
        internal static Kind Classify(Stroke stroke)
        {
            if (stroke.HasSymmetryPeers) return Kind.Unsupported;
            BaseBrushScript brush;
            switch (stroke.m_Type)
            {
                case Stroke.Type.BatchedBrushStroke:
                    var subset = stroke.m_BatchSubset;
                    if (subset == null || !subset.m_Active || subset.m_nTriIndex < 3 || subset.m_VertLength < 3)
                        return Kind.Unsupported;
                    var descriptor = subset.m_ParentBatch.Brush;
                    if (descriptor == null || descriptor.m_BrushPrefab == null) return Kind.Unsupported;
                    brush = descriptor.m_BrushPrefab.GetComponent<BaseBrushScript>();
                    break;
                case Stroke.Type.BrushStroke:
                    if (stroke.m_Object == null || !stroke.m_Object.activeSelf ||
                        !stroke.m_Object.TryGetComponent<MeshFilter>(out var filter)) return Kind.Unsupported;
                    var mesh = filter.sharedMesh;
                    if (mesh == null || !mesh.isReadable || mesh.subMeshCount != 1 ||
                        mesh.GetTopology(0) != MeshTopology.Triangles || mesh.GetIndexCount(0) < 3)
                        return Kind.Unsupported;
                    brush = stroke.m_Object.GetComponent<BaseBrushScript>();
                    break;
                default:
                    return Kind.Unsupported;
            }

            return brush switch
            {
                HullBrush => Kind.Hull,
                ConcaveHullBrush => Kind.ConcaveHull,
                GeometryBrush or QuadStripBrush => Kind.Surface,
                _ => Kind.Unsupported
            };
        }

        internal static List<MMesh> Convert(Stroke stroke, PeltzerFile destination, HashSet<int> reserved)
        {
            // Append handles both standalone meshes and the selected vertex/index range
            // of a shared batch, including a batch whose geometry is backed by a Mesh.
            var geometry = GeometryPool.Allocate();
            try
            {
                geometry.Layout = stroke.m_Type == Stroke.Type.BatchedBrushStroke
                    ? stroke.m_BatchSubset.m_ParentBatch.Geometry.Layout
                    : BrushCatalog.m_Instance.GetBrush(stroke.m_BrushGuid).VertexLayout;
                geometry.Append(stroke);
                BakeMappedBrush(geometry, stroke.m_BrushGuid);
                if (Classify(stroke) == Kind.ConcaveHull)
                    return ConcaveHullParts(geometry, stroke.m_Color, destination, reserved);

                var mesh = BlocksPolygonImport.Convert(geometry.m_Vertices,
                    PaintGroups(geometry, stroke.m_Color, destination, reserved), removeBackfaces: true);
                return mesh == null ? new List<MMesh>() : new List<MMesh> { mesh };
            }
            finally
            {
                GeometryPool.Free(geometry);
            }
        }

        // The export baker mutates its Mesh. Give it only this stroke's geometry,
        // never the original mesh or the batch shared with other strokes.
        private static void BakeMappedBrush(GeometryPool geometry, System.Guid brushGuid)
        {
            var baker = BrushBaker.m_Instance;
            if (baker == null || !SystemInfo.supportsComputeShaders) return;
            var guid = brushGuid.ToString();
            if (!baker.TryGetMapping(guid, out var mapping) || mapping.computeShader == null) return;

            var mesh = new Mesh();
            try
            {
                if (geometry.NumVerts > ushort.MaxValue)
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                geometry.CopyToMesh(mesh);
                baker.ProcessMesh(mesh, guid);
                mesh.GetVertices(geometry.m_Vertices);
                if (mapping.ModifyColor && geometry.Layout.bUseColors)
                    mesh.GetColors(geometry.m_Colors);
            }
            finally
            {
                if (Application.isPlaying) Object.Destroy(mesh);
                else Object.DestroyImmediate(mesh);
            }
        }

        // ConcaveHullBrush emits one convex hull per rolling window of knots. Its
        // batch no longer has knot offsets. A section ends when every directed
        // edge has a mate, including edges split across faceted vertex copies.
        private static List<MMesh> ConcaveHullParts(GeometryPool geometry, Color32 fallback,
            PeltzerFile destination, HashSet<int> reserved)
        {
            var sections = new List<MMesh>();
            var edges = new HashSet<(Vector3, Vector3)>();
            void Edge(Vector3 a, Vector3 b)
            {
                if (!edges.Remove((b, a))) edges.Add((a, b));
            }

            var indices = geometry.m_Tris;
            var vertices = geometry.m_Vertices;
            int first = 0;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = vertices[indices[i]];
                var b = vertices[indices[i + 1]];
                var c = vertices[indices[i + 2]];
                Edge(a, b);
                Edge(b, c);
                Edge(c, a);
                if (edges.Count != 0) continue;

                // Neighbouring hulls share vertices and faces. Weld only within
                // each hull so the grouped solids remain independently editable.
                var points = new Vector3[i + 3 - first];
                var triangles = new int[points.Length];
                for (int j = 0; j < points.Length; ++j)
                {
                    points[j] = vertices[indices[first + j]];
                    triangles[j] = j;
                }
                var color = geometry.Layout.bUseColors ? geometry.m_Colors[indices[first]] : fallback;
                int material = Paint(color, destination, reserved);
                var section = BlocksPolygonImport.Convert(points, new[] { (triangles, material) });
                if (section == null || !MeshMath.HasClosedVolume(section)) return new List<MMesh>();
                sections.Add(section);
                first = i + 3;
            }
            // Never replace a stroke with a partial conversion.
            if (first != indices.Count) return new List<MMesh>();
            return sections;
        }

        private static int Paint(Color32 color, PeltzerFile destination, HashSet<int> reserved)
        {
            var paint = BlocksModelImporter.PaintMaterial(destination, color, reserved);
            if (reserved.Add(paint.materialId)) destination.materials.Add(paint);
            return paint.materialId;
        }

        // Blocks stores a single colour per face. Preserve solid paint exactly and
        // approximate changing vertex colours by the mean RGB of each triangle.
        private static IEnumerable<(int[], int)> PaintGroups(GeometryPool geometry, Color32 fallback,
            PeltzerFile destination, HashSet<int> reserved)
        {
            var colors = geometry.Layout.bUseColors ? geometry.m_Colors : null;
            var indices = geometry.m_Tris;
            var groups = new Dictionary<Color32, List<int>>();
            for (int i = 0; i < indices.Count; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (a == b || b == c || a == c) continue;
                var color = fallback;
                if (colors != null)
                {
                    var x = colors[a];
                    var y = colors[b];
                    var z = colors[c];
                    color = new Color32((byte)((x.r + y.r + z.r + 1) / 3),
                        (byte)((x.g + y.g + z.g + 1) / 3), (byte)((x.b + y.b + z.b + 1) / 3), 255);
                }
                if (!groups.TryGetValue(color, out var triangles)) groups[color] = triangles = new List<int>();
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }
            foreach (var group in groups)
                yield return (group.Value.ToArray(), Paint(group.Key, destination, reserved));
        }
    }
}
