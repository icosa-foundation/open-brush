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

        // Intersect the selected offset planes at a shared corner. A fourth or parallel
        // plane may conflict with the constraints already satisfied.
        public static bool TryGetNormalOffset(MMesh source, ISet<int> selected, int id, float distance,
            out Vector3 offset)
        {
            offset = Vector3.zero;
            Vector3 axis = Vector3.zero, second = Vector3.zero;
            int rank = 0;
            foreach (int incident in source.reverseTable[id])
            {
                if (!selected.Contains(incident)) continue;
                var normal = source.GetFace(incident).normal;
                var free = normal - Vector3.Dot(normal, axis) * axis - Vector3.Dot(normal, second) * second;
                float residual = distance - Vector3.Dot(normal, offset);
                if (rank == 3 || free.sqrMagnitude < 1e-6f)
                {
                    if (Mathf.Abs(residual) > 0.00001f) return false;
                    continue;
                }
                offset += free * (residual / free.sqrMagnitude);
                if (rank == 0) axis = free.normalized;
                if (rank == 1) second = free.normalized;
                rank++;
            }
            return true;
        }

        // A tapered cap can disappear as a polygon while leaving a tip or ridge on
        // the walls. Report only surviving vertex IDs from the resulting mesh.
        public static MMesh Extrude(MMesh source, IEnumerable<int> faceIds, Matrix4x4 motion,
            float mergeDistance, float? distance, bool allowNoncoplanarFaces,
            ISet<(int start, int end)> collapsedCaps = null)
            => Extrude(source, faceIds, motion, mergeDistance, distance, allowNoncoplanarFaces, collapsedCaps, out _);

        public static MMesh Extrude(MMesh source, IEnumerable<int> faceIds, Matrix4x4 motion,
            float mergeDistance, float? distance, bool allowNoncoplanarFaces,
            ISet<(int start, int end)> collapsedCaps, out IReadOnlyCollection<int> affectedFaces)
            => Extrude(new Selection(source, faceIds, distance.HasValue), motion, mergeDistance,
                distance, allowNoncoplanarFaces, collapsedCaps, out affectedFaces);

        // The selected mesh revision stays fixed for a drag. Only the normal-pull
        // modifier changes which adjacent faces share a cap and its side walls.
        public sealed class Selection
        {
            internal sealed class Region
            {
                internal readonly List<Face> Faces = new();
                internal readonly Dictionary<(int, int), FaceProperties> Boundary = new();
                internal HashSet<int> Ids;
            }

            internal readonly MMesh Source;
            internal readonly List<Region> Regions = new();
            private readonly Dictionary<int, Region> m_ByFace;
            public bool AlongNormals => m_ByFace != null;

            public Selection(MMesh source, IEnumerable<int> faceIds, bool alongNormals, bool sharedMotion = false)
            {
                Source = source;
                if (alongNormals) m_ByFace = new Dictionary<int, Region>();
                var remaining = new HashSet<int>(faceIds);
                var pending = new Queue<int>();
                foreach (int seed in remaining.ToArray())
                {
                    if (!remaining.Remove(seed)) continue;
                    var region = new Region();
                    if (alongNormals) region.Ids = new HashSet<int>();
                    Regions.Add(region);
                    pending.Enqueue(seed);
                    while (pending.Count > 0)
                    {
                        var face = source.GetFace(pending.Dequeue());
                        region.Faces.Add(face);
                        if (alongNormals)
                        {
                            region.Ids.Add(face.id);
                            m_ByFace.Add(face.id, region);
                        }
                        var ids = face.vertexIds;
                        for (int i = 0; i < ids.Count; i++)
                        {
                            int a = ids[i], b = ids[(i+1)%ids.Count];
                            if (!region.Boundary.Remove((b,a))) region.Boundary[(a,b)] = face.properties;
                            var (candidates, other) = source.EdgeFaceCandidates(a, b);
                            foreach (int id in candidates)
                            {
                                if (!remaining.Contains(id) || !other.Contains(id)) continue;
                                var neighbour = source.GetFace(id);
                                if (!MeshMath.HasEdge(neighbour.vertexIds, b, a, directed: true) ||
                                    (!alongNormals && !sharedMotion && Vector3.Dot(face.normal,neighbour.normal) < 0.99999f)) continue;
                                remaining.Remove(id);
                                pending.Enqueue(id);
                            }
                        }
                    }
                }
            }

            public bool TryGetNormalOffset(int faceId, int vertexId, float distance, out Vector3 offset)
            {
                offset = Vector3.zero;
                return AlongNormals && m_ByFace.TryGetValue(faceId, out var region) &&
                    FaceExtrusion.TryGetNormalOffset(Source, region.Ids, vertexId, distance, out offset);
            }
        }

        public static MMesh Extrude(Selection selection, Matrix4x4 motion, float mergeDistance,
            float? distance, bool allowNoncoplanarFaces, ISet<(int start, int end)> collapsedCaps,
            out IReadOnlyCollection<int> affectedFaces) =>
            Extrude(selection, new MeshReshape.Motion(motion), mergeDistance, distance,
                allowNoncoplanarFaces, collapsedCaps, out affectedFaces);

        // A mirrored selection can have several motions on a single mesh.
        // Resolve one destination per original corner before assembling the cap.
        public static MMesh Extrude(Selection selection, MeshReshape.Motion motion, float mergeDistance,
            float? distance, bool allowNoncoplanarFaces, ISet<(int start, int end)> collapsedCaps,
            out IReadOnlyCollection<int> affectedFaces)
        {
            affectedFaces = null;
            collapsedCaps?.Clear();
            if (selection.AlongNormals != distance.HasValue || selection.Regions.Count == 0) return null;
            var source = selection.Source;
            var mesh = source.Clone();
            var op = mesh.StartOperation();
            var originals = new HashSet<int>();
            var capSources = source.HasClosedTopology && source.ShellByVertex.Count != 0
                ? new Dictionary<int, int>() : null;
            foreach (var region in selection.Regions)
            {
                var regionFaces = region.Faces;
                var boundary = region.Boundary;
                if (!distance.HasValue && boundary.Count == 0) return null;
                var positions = new Dictionary<int, Vector3>();
                foreach (var face in regionFaces)
                {
                    foreach (int id in face.vertexIds)
                    {
                        if (positions.ContainsKey(id)) continue;
                        var position = motion.Apply(id, source.VertexPositionInMeshCoords(id));
                        if (distance.HasValue)
                        {
                            if (!TryGetNormalOffset(source, region.Ids, id, distance.Value, out var offset)) return null;
                            position += offset;
                        }
                        positions.Add(id, position);
                    }
                }
                originals.UnionWith(positions.Keys);
                var merged = mergeDistance > 0 ? MergeCapVertices(regionFaces, positions, mergeDistance) : null;
                int CapId(int id) => merged == null ? id : merged[id];
                List<(int start, int end)> collapsed = null;
                var capIds = new Dictionary<int, int>();
                int CapVertex(int id)
                {
                    if (!capIds.TryGetValue(id, out int vertex))
                    {
                        vertex = op.AddVertexMeshSpace(positions[id]).id;
                        capIds.Add(id, vertex);
                        capSources?.Add(vertex, id);
                    }
                    return vertex;
                }
                foreach (var face in regionFaces)
                {
                    var cap = new List<int>(face.vertexIds.Count);
                    bool remapped = false;
                    foreach (int id in face.vertexIds)
                    {
                        int mapped = CapId(id);
                        remapped |= mapped != id;
                        if (cap.Count == 0 || cap[cap.Count - 1] != mapped) cap.Add(mapped);
                    }
                    if (cap.Count > 1 && cap[0] == cap[cap.Count - 1]) cap.RemoveAt(cap.Count - 1);
                    if (cap.Count < 3)
                    {
                        op.DeleteFace(face.id);
                        if (collapsedCaps != null && cap.Count > 0)
                        {
                            collapsed ??= new List<(int, int)>();
                            collapsed.Add((cap[0], cap[^1]));
                        }
                    }
                    // A bridge around a hole visits both endpoints twice. The
                    // reversed bridge edges already cancel from the wall boundary.
                    // Only merging cap vertices can introduce a new pinch.
                    else if (remapped && MeshMath.HasNewPinch(face.vertexIds, cap)) return null;
                    else
                    {
                        for (int i = 0; i < cap.Count; ++i) cap[i] = CapVertex(cap[i]);
                        op.ModifyFace(face.id, cap, face.properties);
                    }
                }
                foreach (var wall in boundary)
                {
                    var (a,b) = wall.Key;
                    var p = source.VertexPositionInMeshCoords(a);
                    var q = source.VertexPositionInMeshCoords(b);
                    int capA = CapId(a), capB = CapId(b);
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
                    op.AddFace(new List<int> { a, b, CapVertex(capB), CapVertex(capA) }, wall.Value);
                }
                if (collapsed == null) continue;
                foreach (var (start, end) in collapsed)
                {
                    if (!capIds.TryGetValue(start, out int a) || !capIds.TryGetValue(end, out int b)) continue;
                    collapsedCaps.Add(a <= b ? (a, b) : (b, a));
                }
            }
            MeshFixer.RemoveUnusedOriginals(source, op, originals);
            op.Commit();
            return MeshFixer.TryFinishTopology(source, mesh, allowNoncoplanarFaces,
                out affectedFaces, op, op.addedVertices, capSources) ? mesh : null;
        }

        private static Dictionary<int, int> MergeCapVertices(List<Face> faces, Dictionary<int, Vector3> positions,
            float distance)
        {
            // Most taper steps leave every edge intact. Build the remap only
            // once an edge actually crosses the collapse threshold.
            Dictionary<int, int> parent = null;

            int Find(int id)
            {
                if (parent == null) return id;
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
                        parent ??= positions.Keys.ToDictionary(id => id, id => id);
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
            if (parent == null) return null;
            foreach (int id in positions.Keys) parent[id] = Find(id);
            return parent;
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

            return PullFaces(source, new[] { faceId }, Matrix4x4.Translate(face.normal * distance));
        }
    }
}
