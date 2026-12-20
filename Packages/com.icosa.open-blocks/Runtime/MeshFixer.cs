// Copyright 2020 The Blocks Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

// Adapted from Open Blocks MeshFixer and MeshUtil. Batch the cleanup into one
// operation so a drag never publishes a partially repaired revision.
using System.Collections.Generic;
using System.Collections.ObjectModel;
using com.google.apps.peltzer.client.model.render;
using com.google.apps.peltzer.client.model.util;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    internal static class MeshFixer
    {
        private const float MergeDistance = 0.008f;

        internal static HashSet<int> MoveAndJoin(MMesh source, MMesh mesh, HashSet<int> moved,
            MeshReshape.Motion motion, int? weldTo)
        {
            var op = mesh.StartOperation();
            var affected = new HashSet<int>();
            Dictionary<int, int> replacements = null;
            Dictionary<int, List<int>> stationaryCorners = null;
            foreach (int id in moved)
            {
                int? target = null;
                bool snapped = motion.Contacts != null && motion.Contacts.TryGetValue(id, out target);
                if (weldTo.HasValue || target.HasValue)
                {
                    int destination = weldTo ?? target.Value;
                    if (moved.Contains(destination) || !mesh.HasVertex(destination)) return null;
                    (replacements ??= new Dictionary<int, int>()).Add(id, destination);
                    continue;
                }
                var original = mesh.VertexPositionInMeshCoords(id);
                var position = motion.Apply(id, original);
                // A selected face can project to zero while another face on the
                // same mesh moves. Leave its untouched neighbours out of repair.
                if (position.Equals(original)) continue;
                op.ModifyVertexMeshSpace(id, position);
                // Alignment to a reference feature must not consume a different
                // local corner just because the model is displayed at large scale.
                if (motion.AlignOnly || snapped) continue;

                // As in JoinDuplicateVertices, keep the moved vertex. Do not weld
                // unrelated surfaces or collapse existing fine detail on a tiny drag.
                foreach (int faceId in source.reverseTable[id])
                {
                    var loop = source.GetFace(faceId).vertexIds;
                    // A whole polygon drag visits this loop once per moving corner.
                    // Partition larger loops once while preserving weld tie order.
                    List<int> candidates = null;
                    if (moved.Count > 1 && loop.Count > 4)
                    {
                        stationaryCorners ??= new Dictionary<int, List<int>>();
                        if (!stationaryCorners.TryGetValue(faceId, out candidates))
                        {
                            for (int i = 0; i < loop.Count; i++)
                                if (!moved.Contains(loop[i])) (candidates ??= new List<int>()).Add(loop[i]);
                            stationaryCorners.Add(faceId, candidates);
                        }
                        if (candidates == null) continue;
                    }
                    int count = candidates?.Count ?? loop.Count;
                    for (int i = 0; i < count; i++)
                    {
                        int other = candidates == null ? loop[i] : candidates[i];
                        if (candidates == null && moved.Contains(other)) continue;
                        var stationary = mesh.VertexPositionInMeshCoords(other);
                        float distance = (position - stationary).sqrMagnitude;
                        float before = (original - stationary).sqrMagnitude;
                        if (!CanJoin(distance, before)) continue;
                        replacements ??= new Dictionary<int, int>();
                        if (replacements.TryGetValue(other, out int previous) &&
                            (op.GetCurrentVertexPositionMeshSpace(previous) - stationary).sqrMagnitude <= distance) continue;
                        replacements[other] = id;
                    }
                }
            }

            if (motion.Targets != null && op.modifiedVertices.Count > 1)
                JoinConvergingVertices(source, motion, op, ref replacements);

            HashSet<int> weldVertices = null;
            if (replacements != null)
            {
                weldVertices = new HashSet<int>();
                foreach (int id in replacements.Keys) affected.UnionWith(source.reverseTable[id]);
                foreach (int faceId in affected)
                {
                    var face = mesh.GetFace(faceId);
                    var loop = new List<int>(face.vertexIds.Count);
                    foreach (int id in face.vertexIds)
                        loop.Add(replacements.TryGetValue(id, out int replacement) ? replacement : id);
                    weldVertices.UnionWith(loop);
                    RemoveDegenerateSegments(loop);
                    if (loop.Count < 3) op.DeleteFace(faceId);
                    else if (MeshMath.HasNewPinch(face.vertexIds, loop)) return null;
                    else op.ModifyFace(faceId, loop, face.properties);
                }
                foreach (int id in replacements.Keys) op.DeleteVertex(id);
                if (weldTo.HasValue)
                {
                    moved.Clear();
                    moved.Add(weldTo.Value);
                }
            }
            // Collapsing A-B-A can strand B even when only A was moved.
            if (weldVertices != null) RemoveUnusedOriginals(source, op, weldVertices);
            // Only faces referencing a replaced ID need loop repair. Other
            // moved faces still need fresh normals and validation, but rewriting
            // their loops can reject a pre-existing bridge elsewhere in the grab.
            // Keep stationary selected vertices protected during the weld search,
            // then use only actual movers to choose which warped corner to clip.
            if (!weldTo.HasValue && moved.Count != op.modifiedVertices.Count)
                moved.IntersectWith(op.modifiedVertices.Keys);
            foreach (int id in op.modifiedVertices.Keys) affected.UnionWith(source.reverseTable[id]);
            if (motion.Contacts != null)
                foreach (var destination in motion.Contacts.Values)
                    if (destination.HasValue && !op.deletedVertices.Contains(destination.Value))
                        moved.Add(destination.Value);
            op.Commit(affected);
            return affected;
        }

        private static bool CanJoin(float distanceSquared, float beforeSquared)
        {
            const float limit = MergeDistance * MergeDistance;
            return distanceSquared < limit && distanceSquared < beforeSquared &&
                (beforeSquared >= limit || distanceSquared < beforeSquared * 0.25f);
        }

        // Ordinary multi-vertex grabs must never collapse their own edges. Only
        // compare different pointers in this mesh, using their final positions.
        // Two sides of an open seam need not share a face yet.
        private static void JoinConvergingVertices(MMesh source, MeshReshape.Motion motion,
            MMesh.GeometryOperation op, ref Dictionary<int, int> replacements)
        {
            var targets = motion.Targets;
            int? first = null;
            bool multiple = false;
            foreach (int id in op.modifiedVertices.Keys)
            {
                first ??= targets[id].Pointer;
                if (targets[id].Pointer != first) { multiple = true; break; }
            }
            if (!multiple) return;
            var buckets = new Dictionary<Vector3Int, List<int>>();
            var joined = new Dictionary<int, int>();
            foreach (int id in op.modifiedVertices.Keys)
            {
                if (motion.Contacts?.ContainsKey(id) == true) continue;
                var (position, pointer) = targets[id];
                var cell = Vector3Int.FloorToInt(position / MergeDistance);
                int? closest = null;
                float best = float.PositiveInfinity;
                for (int x = -1; x <= 1; ++x)
                for (int y = -1; y <= 1; ++y)
                for (int z = -1; z <= 1; ++z)
                {
                    if (!buckets.TryGetValue(cell + new Vector3Int(x, y, z), out var nearby)) continue;
                    foreach (int other in nearby)
                    {
                        var candidate = targets[other];
                        if (candidate.Pointer == pointer) continue;
                        float distance = (candidate.Position - position).sqrMagnitude;
                        if (distance >= best || !CanJoin(distance, (source.VertexPositionInMeshCoords(id) -
                            source.VertexPositionInMeshCoords(other)).sqrMagnitude)) continue;
                        best = distance;
                        closest = other;
                    }
                }
                if (closest.HasValue) joined.Add(id, closest.Value);
                else
                {
                    if (!buckets.TryGetValue(cell, out var list)) buckets.Add(cell, list = new List<int>());
                    list.Add(id);
                }
            }
            if (joined.Count == 0) return;
            // A stationary corner may have welded to a mover which now also
            // joins its counterpart. Redirect it before repairing the loops.
            if (replacements != null)
                foreach (int id in new List<int>(replacements.Keys))
                    if (joined.TryGetValue(replacements[id], out int survivor)) replacements[id] = survivor;
            replacements ??= new Dictionary<int, int>();
            foreach (var pair in joined)
            {
                replacements.Add(pair.Key, pair.Value);
                // A reflected pair closes exactly on its plane.
                op.ModifyVertexMeshSpace(pair.Value, (targets[pair.Key].Position + targets[pair.Value].Position) * 0.5f);
            }
        }

        // Collapsing one shell onto itself can leave two coincident polygons
        // while the other shells keep the total signed volume positive.
        private static bool CreatesDuplicateFace(MMesh source, MMesh mesh, HashSet<int> affected)
        {
            var changed = new Dictionary<int, List<Face>>();
            var incident = source.reverseTable;
            int Degree(int id) => incident.TryGetValue(id, out var faces) ? faces.Count : 0;
            foreach (int faceId in affected)
            {
                if (!mesh.TryGetFace(faceId, out var face)) continue;
                // Equal loops choose the same low-valence corner in either winding.
                // New corners have no source adjacency, so index changed loops too.
                var ids = face.vertexIds;
                int anchor = ids[0];
                int degree = Degree(anchor);
                for (int i = 1; i < ids.Count; i++)
                {
                    int id = ids[i];
                    int count = Degree(id);
                    if (count > degree || (count == degree && id >= anchor)) continue;
                    anchor = id;
                    degree = count;
                }
                if (incident.TryGetValue(anchor, out var neighbours))
                {
                    foreach (int id in neighbours)
                        if (!affected.Contains(id) && mesh.TryGetFace(id, out var other) && NewPair(face, other))
                            return true;
                }
                if (!changed.TryGetValue(anchor, out var previous))
                    changed.Add(anchor, previous = new List<Face>());
                foreach (var other in previous)
                    if (NewPair(face, other)) return true;
                previous.Add(face);
            }
            return false;

            // Preserve intentionally double-sided input.
            bool NewPair(Face a, Face b) => SameBoundary(a.vertexIds, b.vertexIds) &&
                (!source.TryGetFace(a.id, out var first) || !source.TryGetFace(b.id, out var second) ||
                    !SameBoundary(first.vertexIds, second.vertexIds));
        }

        private static bool SameBoundary(ReadOnlyCollection<int> a, ReadOnlyCollection<int> b)
        {
            if (a.Count != b.Count) return false;
            for (int start = 0; start < b.Count; start++)
            {
                if (b[start] != a[0]) continue;
                bool forward = true, reverse = true;
                for (int i = 1; i < a.Count && (forward || reverse); i++)
                {
                    forward &= a[i] == b[(start + i) % b.Count];
                    reverse &= a[i] == b[(start + b.Count - i) % b.Count];
                }
                if (forward || reverse) return true;
            }
            return false;
        }

        // Consume the candidate set before commit. A vertex survives if referenced
        // by a new loop or any untouched source face. No preview adjacency is needed.
        internal static void RemoveUnusedOriginals(MMesh source, MMesh.GeometryOperation op, HashSet<int> candidates)
        {
            foreach (var face in op.modifiedFaces.Values)
            {
                for (int i = 0; i < face.vertexIds.Count; ++i) candidates.Remove(face.vertexIds[i]);
                if (candidates.Count == 0) return;
            }
            foreach (int id in candidates)
            {
                bool used = false;
                foreach (int faceId in source.reverseTable[id])
                {
                    if (op.deletedFaces.Contains(faceId) || op.modifiedFaces.ContainsKey(faceId)) continue;
                    used = true;
                    break;
                }
                if (!used) op.DeleteVertex(id);
            }
        }

        // Remove cyclic A-A and A-B-A runs, including any exposed by a previous removal.
        private static void RemoveDegenerateSegments(List<int> loop)
        {
            for (int i = 0; i < loop.Count && loop.Count >= 3;)
            {
                int next = (i + 1) % loop.Count;
                if (loop[i] == loop[next]) loop.RemoveAt(next);
                else if (loop[i] == loop[(i + 2) % loop.Count])
                {
                    loop.RemoveAt(next);
                    loop.RemoveAt(next % loop.Count);
                }
                else { ++i; continue; }
                i = 0;
            }
        }

        // Open Blocks repairs edited faces before publishing a topology change.
        // Only split changed polygons so toggling the preference is not retroactive.
        internal static bool TryFinishTopology(MMesh source, MMesh mesh, bool allowNoncoplanarFaces,
            out IReadOnlyCollection<int> changed, MMesh.GeometryOperation operation = null, HashSet<int> moved = null,
            Dictionary<int, int> vertexSources = null)
        {
            changed = null;
            if (mesh.faceCount == 0) return false;
            // Standalone callers can supply a revision without its edit log.
            var affected = operation == null ? ChangedFaces(source, mesh) :
                new HashSet<int>(operation.modifiedFaces.Keys);
            // Projecting a dissolved seam can warp neighbours with unchanged loops.
            if (operation != null)
                foreach (int id in operation.modifiedVertices.Keys)
                    if (!operation.addedVertices.Contains(id)) affected.UnionWith(source.reverseTable[id]);
            if (operation != null) affected.UnionWith(operation.deletedFaces);
            if (!RepairAndValidate(source, mesh, affected, moved, allowNoncoplanarFaces,
                reshape: false, completePatch: operation != null, vertexSources: vertexSources)) return false;
            changed = affected;
            return true;
        }

        internal static bool RepairAndValidate(MMesh source, MMesh mesh, HashSet<int> affected, HashSet<int> moved,
            bool allowNoncoplanarFaces, bool reshape, bool completePatch, Dictionary<int, int> vertexSources = null)
        {
            bool collapsed = mesh.vertexCount < source.vertexCount || mesh.faceCount < source.faceCount;
            if (!allowNoncoplanarFaces && !SplitWarpedFaces(source, mesh, affected, moved)) return false;
            foreach (int id in affected)
                if (mesh.TryGetFace(id, out var face) && !ValidFace(mesh, face, reshape ? source : null)) return false;
            if (collapsed && CreatesDuplicateFace(source, mesh, affected)) return false;
            mesh.RecalcBounds();
            return MeshMath.PreservesClosedVolume(source, mesh, completePatch ? affected : null) &&
                MeshMath.PreservesSolidShells(source, mesh, affected, vertexSources);
        }

        internal static bool ValidFace(MMesh mesh, Face face, MMesh reshapeSource = null)
        {
            int count = face.vertexIds.Count;
            if (count < 3 || !(face.normal.sqrMagnitude >= 0.5f)) return false;
            // The recomputed normal already proves area for a single triangle.
            if (count == 3) return reshapeSource == null ||
                ValidTriangle(face.vertexIds[2], face.vertexIds[0], face.vertexIds[1]);

            if (count == 4 && FaceTriangulator.TryTriangulateQuad(mesh, face, out var first, out var second))
                return ValidTriangle(first.vertId0, first.vertId1, first.vertId2) &&
                    ValidTriangle(second.vertId0, second.vertId1, second.vertId2);

            var triangles = face.GetTriangulation(mesh);
            if (triangles.Count != count - 2) return false;
            foreach (var tri in triangles)
                if (!ValidTriangle(tri.vertId0, tri.vertId1, tri.vertId2)) return false;
            return true;

            bool ValidTriangle(int idA, int idB, int idC)
            {
                var a = mesh.VertexPositionInMeshCoords(idA);
                var b = mesh.VertexPositionInMeshCoords(idB);
                var c = mesh.VertexPositionInMeshCoords(idC);
                var area = Vector3.Cross(b - a, c - a);
                // A fallback fan can have the expected count but contain collapsed triangles.
                if (!(area.sqrMagnitude > 0)) return false;
                if (reshapeSource == null) return true;

                // Reshape also rejects reversed walls and transform-roundoff slivers.
                // Compare with the original triangle so small models still reshape.
                var originalA = reshapeSource.VertexPositionInMeshCoords(idA);
                var originalB = reshapeSource.VertexPositionInMeshCoords(idB);
                var originalC = reshapeSource.VertexPositionInMeshCoords(idC);
                float originalArea = Vector3.Cross(originalB - originalA, originalC - originalA).magnitude;
                return Vector3.Dot(area, face.normal) > originalArea * 0.00001f;
            }
        }

        private static HashSet<int> ChangedFaces(MMesh source, MMesh mesh)
        {
            var affected = new HashSet<int>();
            // Standalone edits have no operation log. Include the old loops so
            // signed volume updates subtract faces removed by the dissolve.
            foreach (var face in source.GetFaces())
                if (!mesh.HasFace(face.id)) affected.Add(face.id);
            foreach (var face in mesh.GetFaces())
            {
                // MMesh.Clone shares immutable loops and vertices until edited.
                if (!source.TryGetFace(face.id, out var old) || old.vertexIds != face.vertexIds)
                {
                    affected.Add(face.id);
                    continue;
                }
                foreach (int id in face.vertexIds)
                {
                    if (source.GetVertex(id) == mesh.GetVertex(id)) continue;
                    affected.Add(face.id);
                    break;
                }
            }
            return affected;
        }

        private static bool SplitWarpedFaces(MMesh source, MMesh mesh, HashSet<int> affected, HashSet<int> moved)
        {
            MMesh.GeometryOperation repair = null;
            foreach (int id in affected)
            {
                if (!mesh.TryGetFace(id, out var face) || MeshMath.AreVerticesCoplanar(mesh, face.vertexIds)) continue;
                repair ??= mesh.StartOperation();
                if (!SplitWarpedFace(source, mesh, repair, face, moved, null)) return false;
            }
            if (repair == null) return true;
            repair.Commit();
            affected.UnionWith(repair.addedFaces);
            return true;
        }

        private static bool CanClipCorner(MMesh mesh, ReadOnlyCollection<int> loop, Vector3 normal,
            int previous, int corner, int next)
        {
            var a = mesh.VertexPositionInMeshCoords(previous);
            var b = mesh.VertexPositionInMeshCoords(corner);
            var c = mesh.VertexPositionInMeshCoords(next);
            if (!Math3d.IsConvex(b, a, c, normal)) return false;

            // A convex corner on a concave loop can still cover a different arm.
            // As in the triangulator, reject points on the proposed diagonal too.
            for (int i = 0; i < loop.Count; i++)
            {
                int id = loop[i];
                if (id == previous || id == corner || id == next) continue;
                if (Math3d.TriangleContainsPoint(a, b, c, mesh.VertexPositionInMeshCoords(id))) return false;
            }
            return true;
        }

        internal static bool PreviewCutFace(MMesh source, MMesh patch, Face face,
            bool allowNoncoplanarFaces, List<Face> pieces)
        {
            if (!allowNoncoplanarFaces && !MeshMath.AreVerticesCoplanar(patch, face.vertexIds))
                return SplitWarpedFace(source, patch, null, face, null, pieces);
            if (!ValidFace(patch, face)) return false;
            pieces.Add(face);
            return true;
        }

        private static bool SplitWarpedFace(MMesh source, MMesh mesh, MMesh.GeometryOperation op,
            Face face, HashSet<int> moved, List<Face> pieces)
        {
            // A held cut validates the same pieces without allocating persistent
            // face IDs or committing changes to the source.
            bool Emit(List<int> ids, bool keepId)
            {
                if (op == null)
                {
                    var corners = ids.AsReadOnly();
                    var piece = new Face(face.id, corners, mesh.CalculateLoopNormal(corners), face.properties);
                    if (!ValidFace(mesh, piece)) return false;
                    pieces.Add(piece);
                    return true;
                }
                if (keepId) op.ModifyFace(face.id, ids, face.properties);
                else op.AddFace(ids, face.properties);
                return true;
            }

            var loop = face.vertexIds;
            List<int> remainder = null;
            do
            {
                // Open Blocks MeshUtil.SplitFaceAtConvexVertex keeps the original
                // face ID on the remainder. Concave corners need full triangulation.
                int index = -1;
                for (int i = 0; i < loop.Count; ++i)
                {
                    // Dissolve can project an endpoint or introduce a shared corner.
                    // Without an explicit drag set, find that corner on the warped loop.
                    int id = loop[i];
                    if (moved != null ? !moved.Contains(id) :
                        source.HasVertex(id) && source.VertexPositionInMeshCoords(id).Equals(
                            mesh.VertexPositionInMeshCoords(id))) continue;
                    index = i;
                    break;
                }
                // A pre-existing warped polygon may still need repair after its
                // last moved corner has been clipped. Continue with the remainder.
                if (index < 0) index = 0;
                int previous = loop[(index + loop.Count - 1) % loop.Count];
                int next = loop[(index + 1) % loop.Count];
                var normal = remainder == null ? face.normal : mesh.CalculateLoopNormal(loop);
                if (!CanClipCorner(mesh, loop, normal, previous, loop[index], next))
                {
                    var polygon = remainder == null ? face : new Face(face.id, loop, normal, face.properties);
                    var triangles = polygon.GetTriangulation(mesh);
                    if (triangles.Count != loop.Count - 2) return false;
                    for (int i = 0; i < triangles.Count; ++i)
                    {
                        var tri = triangles[i];
                        var ids = new List<int> { tri.vertId0, tri.vertId1, tri.vertId2 };
                        if (!Emit(ids, i == 0)) return false;
                    }
                    return true;
                }
                if (!Emit(new List<int> { previous, loop[index], next }, false)) return false;
                // Keep one private working loop. Publish only the final remainder
                // so an immutable face never refers to an intermediate edit.
                if (remainder == null)
                {
                    remainder = new List<int>(loop);
                    loop = remainder.AsReadOnly();
                }
                remainder.RemoveAt(index);
            } while (!MeshMath.AreVerticesCoplanar(mesh, loop));
            return Emit(remainder, true);
        }
    }
}
