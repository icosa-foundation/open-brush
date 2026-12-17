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
            => PullFaces(source, faceIds, motion, 0);

        public static MMesh PullFaces(MMesh source, IEnumerable<int> faceIds, Matrix4x4 motion, float mergeDistance,
            bool allowNoncoplanarFaces = false)
        {
            return Extrude(source, faceIds, motion, mergeDistance, null, allowNoncoplanarFaces);
        }

        // The snapped distance is shared, but each cap travels along its own normal.
        // At a shared corner intersect the offset planes instead of building two
        // internal walls on the same edge of the original solid.
        public static MMesh PullAlongNormals(MMesh source, IEnumerable<int> faceIds, Matrix4x4 taper,
            float mergeDistance, float distance, bool allowNoncoplanarFaces = false)
            => Extrude(source, faceIds, taper, mergeDistance, distance, allowNoncoplanarFaces);

        private static MMesh Extrude(MMesh source, IEnumerable<int> faceIds, Matrix4x4 motion,
            float mergeDistance, float? distance, bool allowNoncoplanarFaces)
        {
            var remaining = new HashSet<int>(faceIds);
            var selected = distance.HasValue ? new HashSet<int>(remaining) : null;
            var mesh = source.Clone();
            var op = mesh.StartOperation();
            var originals = new HashSet<int>();
            while (remaining.Count > 0)
            {
                var region = new Queue<int>();
                var regionFaces = new List<Face>();
                var boundary = new Dictionary<(int,int), FaceProperties>();
                int seed = remaining.First();
                region.Enqueue(seed);
                remaining.Remove(seed);
                while (region.Count > 0)
                {
                    var face = source.GetFace(region.Dequeue());
                    regionFaces.Add(face);
                    var ids = face.vertexIds;
                    for (int i = 0; i < ids.Count; i++)
                    {
                        int a = ids[i], b = ids[(i+1)%ids.Count];
                        if (!boundary.Remove((b,a))) boundary[(a,b)] = face.properties;
                        foreach (int id in source.reverseTable[a])
                        {
                            if (!remaining.Contains(id)) continue;
                            var neighbour = source.GetFace(id);
                            int at = neighbour.vertexIds.IndexOf(b);
                            if (at < 0 || neighbour.vertexIds[(at+1)%neighbour.vertexIds.Count] != a ||
                                (!distance.HasValue && Vector3.Dot(face.normal,neighbour.normal) < 0.99999f)) continue;
                            remaining.Remove(id);
                            region.Enqueue(id);
                        }
                    }
                }
                if (!distance.HasValue && boundary.Count == 0) return null;
                var positions = regionFaces.SelectMany(face => face.vertexIds).Distinct().ToDictionary(id => id,
                    id => motion.MultiplyPoint3x4(source.VertexPositionInMeshCoords(id)));
                if (distance.HasValue)
                {
                    foreach (int id in positions.Keys.ToArray())
                    {
                        Vector3 offset = Vector3.zero;
                        Vector3 axis = Vector3.zero, second = Vector3.zero;
                        int rank = 0;
                        foreach (int incident in source.reverseTable[id])
                        {
                            if (!selected.Contains(incident)) continue;
                            var normal = source.GetFace(incident).normal;
                            var free = normal - Vector3.Dot(normal, axis) * axis - Vector3.Dot(normal, second) * second;
                            float residual = distance.Value - Vector3.Dot(normal, offset);
                            if (rank == 3 || free.sqrMagnitude < 1e-6f)
                            {
                                if (Mathf.Abs(residual) > 0.00001f) return null;
                                continue;
                            }
                            offset += free * (residual / free.sqrMagnitude);
                            if (rank == 0) axis = free.normalized;
                            if (rank == 1) second = free.normalized;
                            rank++;
                        }
                        positions[id] += offset;
                    }
                }
                originals.UnionWith(positions.Keys);
                var merged = MergeCapVertices(regionFaces, positions, mergeDistance);
                var capIds = new Dictionary<int, int>();
                int CapVertex(int id)
                {
                    if (!capIds.TryGetValue(id, out int vertex))
                    {
                        vertex = op.AddVertexMeshSpace(positions[id]).id;
                        capIds.Add(id, vertex);
                    }
                    return vertex;
                }
                foreach (var face in regionFaces)
                {
                    var cap = new List<int>();
                    foreach (int id in face.vertexIds)
                    {
                        int mapped = merged[id];
                        if (cap.Count == 0 || cap[cap.Count - 1] != mapped) cap.Add(mapped);
                    }
                    if (cap.Count > 1 && cap[0] == cap[cap.Count - 1]) cap.RemoveAt(cap.Count - 1);
                    if (cap.Count < 3) op.DeleteFace(face.id);
                    else if (cap.Distinct().Count() != cap.Count) return null;
                    else op.ModifyFace(face.id, cap.Select(CapVertex).ToList(), face.properties);
                }
                foreach (var wall in boundary)
                {
                    var (a,b) = wall.Key;
                    var p = source.VertexPositionInMeshCoords(a);
                    var q = source.VertexPositionInMeshCoords(b);
                    int capA = merged[a], capB = merged[b];
                    var r = positions[capB];
                    var s = positions[capA];
                    var n = Vector3.Cross(q-p,r-p);
                    if (n.sqrMagnitude == 0) return null;
                    if (capA == capB)
                    {
                        op.AddFace(new List<int> { a, b, CapVertex(capA) }, wall.Value);
                        continue;
                    }
                    if (Vector3.Cross(r-p,s-p).sqrMagnitude == 0) return null;
                    if (!allowNoncoplanarFaces && Mathf.Abs(Vector3.Dot(n.normalized, s - p)) > 0.00001f)
                    {
                        op.AddFace(new List<int> { a,b,CapVertex(capB) },wall.Value);
                        op.AddFace(new List<int> { a,CapVertex(capB),CapVertex(capA) },wall.Value);
                    }
                    else op.AddFace(new List<int> { a,b,CapVertex(capB),CapVertex(capA) },wall.Value);
                }
            }
            op.Commit();
            var cleanup = mesh.StartOperation();
            foreach (int id in originals)
                if (mesh.reverseTable[id].Count == 0) cleanup.DeleteVertex(id);
            cleanup.Commit();
            mesh.RecalcBounds();
            return MeshMath.PreservesClosedVolume(source, mesh) ? mesh : null;
        }

        private static Dictionary<int, int> MergeCapVertices(List<Face> faces, Dictionary<int, Vector3> positions,
            float distance)
        {
            var parent = positions.Keys.ToDictionary(id => id, id => id);
            if (distance <= 0) return parent;

            int Find(int id)
            {
                while (parent[id] != id)
                {
                    parent[id] = parent[parent[id]];
                    id = parent[id];
                }
                return id;
            }

            // Match ExtrusionOperation.Merge: a midpoint can lengthen or shorten
            // either neighboring edge. Recheck in face order after each move.
            float threshold = distance * distance;
            bool moved;
            do
            {
                moved = false;
                foreach (var face in faces)
                {
                    var loop = face.vertexIds;
                    for (int i = 0; i < loop.Count; ++i)
                    {
                        int a = Find(loop[i]), b = Find(loop[(i + 1) % loop.Count]);
                        if (a == b) continue;
                        float separation = (positions[a] - positions[b]).sqrMagnitude;
                        if (separation >= threshold) continue;
                        parent[b] = a;
                        // Coincident vertices (including full taper) need no rescan.
                        if (separation == 0) continue;
                        positions[a] = (positions[a] + positions[b]) * 0.5f;
                        moved = true;
                        break;
                    }
                    if (moved) break;
                }
            } while (moved);
            return positions.Keys.ToDictionary(id => id, Find);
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
