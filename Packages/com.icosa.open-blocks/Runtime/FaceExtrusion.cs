// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    public static class FaceExtrusion
    {
        // Coplanar neighbours share a cap vertex and receive walls only on their boundary.
        public static MMesh PullFaces(MMesh source, IEnumerable<int> faceIds, Matrix4x4 motion)
        {
            var remaining = new HashSet<int>(faceIds);
            var mesh = source.Clone();
            var op = mesh.StartOperation();
            var originals = new HashSet<int>();
            while (remaining.Count > 0)
            {
                var region = new Queue<int>();
                var capVertices = new Dictionary<int,int>();
                var boundary = new Dictionary<(int,int), FaceProperties>();
                int seed = remaining.First();
                region.Enqueue(seed);
                remaining.Remove(seed);
                while (region.Count > 0)
                {
                    var face = source.GetFace(region.Dequeue());
                    var ids = face.vertexIds;
                    var cap = new List<int>();
                    for (int i = 0; i < ids.Count; i++)
                    {
                        int a = ids[i], b = ids[(i+1)%ids.Count];
                        if (!capVertices.TryGetValue(a, out int moved))
                        {
                            moved = op.AddVertexMeshSpace(motion.MultiplyPoint3x4(source.VertexPositionInMeshCoords(a))).id;
                            capVertices.Add(a,moved);
                            originals.Add(a);
                        }
                        cap.Add(moved);
                        if (!boundary.Remove((b,a))) boundary[(a,b)] = face.properties;
                        foreach (int id in source.reverseTable[a])
                        {
                            if (!remaining.Contains(id)) continue;
                            var neighbour = source.GetFace(id);
                            int at = neighbour.vertexIds.IndexOf(b);
                            if (at < 0 || neighbour.vertexIds[(at+1)%neighbour.vertexIds.Count] != a ||
                                Vector3.Dot(face.normal,neighbour.normal) < 0.99999f) continue;
                            remaining.Remove(id);
                            region.Enqueue(id);
                        }
                    }
                    op.ModifyFace(face.id,cap,face.properties);
                }
                foreach (var wall in boundary)
                {
                    var (a,b) = wall.Key;
                    var p = source.VertexPositionInMeshCoords(a);
                    var q = source.VertexPositionInMeshCoords(b);
                    var r = motion.MultiplyPoint3x4(q);
                    var s = motion.MultiplyPoint3x4(p);
                    var n = Vector3.Cross(q-p,r-p);
                    if (n.sqrMagnitude == 0 || Vector3.Cross(r-p,s-p).sqrMagnitude == 0) return null;
                    if (Mathf.Abs(Vector3.Dot(n.normalized,s-p)) > 0.00001f)
                    {
                        op.AddFace(new List<int> { a,b,capVertices[b] },wall.Value);
                        op.AddFace(new List<int> { a,capVertices[b],capVertices[a] },wall.Value);
                    }
                    else op.AddFace(new List<int> { a,b,capVertices[b],capVertices[a] },wall.Value);
                }
            }
            op.Commit();
            var cleanup = mesh.StartOperation();
            foreach (int id in originals)
                if (mesh.reverseTable[id].Count == 0) cleanup.DeleteVertex(id);
            cleanup.Commit();
            mesh.RecalcBounds();
            return mesh;
        }

        /// <summary>
        /// Builds a candidate for a single outward pull along a face's mesh-space normal.
        /// The cap retains its face ID. The caller owns validation against surrounding geometry
        /// and can discard the returned mesh to cancel the gesture.
        /// </summary>
        public static MMesh PullFace(MMesh source, int faceId, float distance)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!(distance > 0) || float.IsInfinity(distance))
                throw new ArgumentOutOfRangeException(nameof(distance));

            var face = source.GetFace(faceId);
            if (face.vertexIds.Count < 3 || face.normal.sqrMagnitude == 0)
                throw new ArgumentException($"Face {faceId} has no extrusion direction.", nameof(faceId));

            var candidate = source.Clone();
            var operation = candidate.StartOperation();
            var cap = new List<int>(face.vertexIds.Count);
            var offset = face.normal * distance;
            foreach (var vertexId in face.vertexIds)
            {
                var point = source.VertexPositionInMeshCoords(vertexId);
                cap.Add(operation.AddVertexMeshSpace(point + offset).id);
            }
            operation.ModifyFace(faceId, cap, face.properties);
            for (int i = 0; i < cap.Count; ++i)
            {
                int next = (i + 1) % cap.Count;
                operation.AddFace(new List<int> { face.vertexIds[i], face.vertexIds[next], cap[next], cap[i] },
                    face.properties);
            }
            operation.Commit();
            candidate.RecalcBounds();
            return candidate;
        }
    }
}
