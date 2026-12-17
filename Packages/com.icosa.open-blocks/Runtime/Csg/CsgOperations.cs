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

using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.util;

namespace com.google.apps.peltzer.client.model.csg
{

    public class CsgOperations
    {
        private const float COPLANAR_EPS = 0.001f;

        // Safety cap on split iterations per SplitObject call (each iteration performs at most
        // one polygon split).  Prevents infinite loops when floating point issues cause the same
        // degenerate split to be attempted repeatedly.
        private const int MAX_SPLIT_ITERATIONS = 1000;

        public enum CsgOperation
        {
            INACTIVE,
            UNION,
            INTERSECT,
            SUBTRACT,
            SPLIT,
            PAINT_INTERSECT
        }

        // Callers with a previously computed intersection can still supply it.
        public static List<MMesh> Split(MMesh brush, MMesh target, List<MMesh> intersection = null)
        {
            if (intersection == null) return DoCsgOperation(brush, target, CsgOperation.SPLIT);
            var pieces = DoCsgOperation(brush, target, CsgOperation.SUBTRACT);
            pieces.AddRange(intersection);
            return pieces;
        }

        public static List<MMesh> DoCsgOperation(MMesh brush, MMesh target, CsgOperation csgOp = CsgOperation.SUBTRACT) =>
            Evaluate(brush, target, csgOp, false);

        // A miss is null. An empty result is a successful subtraction that consumed the part.
        public static List<MMesh> ApplyIfOverlapping(MMesh brush, MMesh target, CsgOperation operation) =>
            Evaluate(brush, target, operation, true);

        private static bool HasOverlapVolume(MMesh overlap)
        {
            var center = overlap.localBounds.center;
            double volume = 0;
            foreach (var face in overlap.GetFaces())
            {
                foreach (var triangle in face.GetTriangulation(overlap))
                {
                    var a = overlap.VertexPositionInMeshCoords(triangle.vertId0) - center;
                    var b = overlap.VertexPositionInMeshCoords(triangle.vertId1) - center;
                    var c = overlap.VertexPositionInMeshCoords(triangle.vertId2) - center;
                    volume += MeshMath.SignedSixVolume(a, b, c);
                }
            }
            double radius = overlap.localBounds.extents.magnitude;
            return System.Math.Abs(volume) > radius * radius * radius * 1e-7;
        }

        private static List<MMesh> Evaluate(MMesh brush, MMesh target, CsgOperation csgOp, bool requireOverlap)
        {
            if (requireOverlap && !brush.bounds.Intersects(target.bounds)) return null;

            List<MMesh> meshes = new List<MMesh>();

            // If the objects don't overlap, we have fast paths:
            if (!requireOverlap && !brush.bounds.Intersects(target.bounds))
            {
                switch (csgOp)
                {
                    case CsgOperation.INTERSECT:
                        // No intersection when bounds don't overlap
                        return meshes;
                    case CsgOperation.SPLIT:
                    case CsgOperation.SUBTRACT:
                        // Subtracting non-overlapping object returns the original
                        MMesh clone = brush.Clone();
                        meshes.Add(clone);
                        return meshes;
                    case CsgOperation.UNION:
                        // Union of non-overlapping objects is both objects
                        MMesh brushClone = brush.Clone();
                        MMesh targetClone = target.Clone();
                        meshes.Add(brushClone);
                        meshes.Add(targetClone);
                        return meshes;
                    case CsgOperation.PAINT_INTERSECT:
                        meshes.Add(brush.Clone());
                        return meshes;

                }
            }

            // Our epsilons aren't very good for operations that are either very small or very big,
            // so translate and scale the two csg shapes so they're centered around the origin
            // and reasonably sized. This prevents a lot of floating point error in the ensuing maths.
            //
            // Here's a good article for comparing floating point numbers:
            // https://randomascii.wordpress.com/2012/02/25/comparing-floating-point-numbers-2012-edition/
            Vector3 operationalCenter = (brush.bounds.center + target.bounds.center) / 2.0f;
            float averageRadius = (brush.bounds.extents.magnitude + target.bounds.extents.magnitude) / 2.0f;
            Vector3 operationOffset = -operationalCenter;
            float operationScale = 1.0f / averageRadius;
            if (operationScale < 1.0f)
            {
                operationScale = 1.0f;
            }

            Bounds operationBounds = new Bounds();
            foreach (int vertexId in brush.GetVertexIds())
            {
                operationBounds.Encapsulate((brush.VertexPositionInModelCoords(vertexId) + operationOffset) * operationScale);
            }
            foreach (int vertexId in target.GetVertexIds())
            {
                operationBounds.Encapsulate((target.VertexPositionInModelCoords(vertexId) + operationOffset) * operationScale);
            }
            operationBounds.Expand(0.01f);

            CsgContext ctx = new CsgContext(operationBounds);

            CsgObject leftObj = ToCsg(ctx, brush, operationOffset, operationScale);
            CsgObject rightObj = ToCsg(ctx, target, operationOffset, operationScale);
            SplitAndClassify(ctx, leftObj, rightObj);
            // Reuse the same classified polygons for the volume check and the requested
            // edit. Material changes are applied only after the intersection is built.
            MMesh inside = null;
            if (requireOverlap || csgOp == CsgOperation.SPLIT)
            {
                var intersection = CsgIntersect(leftObj, rightObj);
                if (intersection.Count > 0) inside = Build(intersection);
                if (requireOverlap && (inside == null || !HasOverlapVolume(inside))) return null;
                if (csgOp == CsgOperation.INTERSECT)
                {
                    meshes.Add(inside);
                    return meshes;
                }
            }
            List<CsgPolygon> result = null;

            switch (csgOp)
            {
                case CsgOperation.UNION:
                    result = CsgUnion(leftObj, rightObj);
                    break;
                case CsgOperation.INTERSECT:
                    result = CsgIntersect(leftObj, rightObj);
                    break;
                case CsgOperation.SPLIT:
                case CsgOperation.SUBTRACT:
                    result = CsgSubtract(leftObj, rightObj);
                    break;
                case CsgOperation.PAINT_INTERSECT:
                    result = CsgPaintIntersect(leftObj, rightObj);
                    if (result == null)
                    {
                        // The editor uses identity to skip unchanged revisions. Standalone
                        // operations return an independent mesh, even on a paint miss.
                        meshes.Add(requireOverlap ? brush : brush.Clone());
                        return meshes;
                    }
                    break;
            }

            if (result != null && result.Count > 0) meshes.Add(Build(result));
            if (csgOp == CsgOperation.SPLIT && inside != null) meshes.Add(inside);
            return meshes;

            MMesh Build(List<CsgPolygon> polygons)
            {
                HashSet<string> combinedRemixIds = null;
                if (brush.remixIds != null || target.remixIds != null)
                {
                    combinedRemixIds = new HashSet<string>();
                    if (brush.remixIds != null) combinedRemixIds.UnionWith(brush.remixIds);
                    if (target.remixIds != null) combinedRemixIds.UnionWith(target.remixIds);
                }
                return FromPolys(brush.id, brush.offset, brush.rotation, polygons,
                    operationOffset, operationScale, combinedRemixIds);
            }
        }

        private static void SplitAndClassify(CsgContext ctx, CsgObject leftObj, CsgObject rightObj)
        {
            SplitObject(ctx, leftObj, rightObj);
            SplitObject(ctx, rightObj, leftObj);
            SplitObject(ctx, leftObj, rightObj);
            ClassifyPolygons(leftObj, rightObj);
            ClassifyPolygons(rightObj, leftObj);
        }

        /// <summary>
        ///   Perform the subtract on CsgObjects.  The implementation follows the paper:
        ///   http://vis.cs.brown.edu/results/videos/bib/pdf/Laidlaw-1986-CSG.pdf
        /// </summary>
        private static List<CsgPolygon> CsgSubtract(CsgObject leftObj, CsgObject rightObj)
        {
            List<CsgPolygon> polys = SelectPolygons(leftObj, false, PolygonStatus.OUTSIDE, PolygonStatus.OPPOSITE);
            polys.AddRange(SelectPolygons(rightObj, true, PolygonStatus.INSIDE));

            return polys;
        }

        /// <summary>
        ///   Perform union on CsgObjects
        /// </summary>
        public static List<CsgPolygon> CsgUnion(CsgContext ctx, CsgObject leftObj, CsgObject rightObj)
        {
            SplitAndClassify(ctx, leftObj, rightObj);
            return CsgUnion(leftObj, rightObj);
        }

        private static List<CsgPolygon> CsgUnion(CsgObject leftObj, CsgObject rightObj)
        {
            List<CsgPolygon> polys = SelectPolygons(leftObj, false, PolygonStatus.OUTSIDE, PolygonStatus.SAME);
            polys.AddRange(SelectPolygons(rightObj, false, PolygonStatus.OUTSIDE));

            return polys;
        }

        /// <summary>
        ///   Perform intersection on CsgObjects
        /// </summary>
        public static List<CsgPolygon> CsgIntersect(CsgContext ctx, CsgObject leftObj, CsgObject rightObj)
        {
            SplitAndClassify(ctx, leftObj, rightObj);
            return CsgIntersect(leftObj, rightObj);
        }

        private static List<CsgPolygon> CsgIntersect(CsgObject leftObj, CsgObject rightObj)
        {
            List<CsgPolygon> leftInside = SelectPolygons(leftObj, false, PolygonStatus.INSIDE);
            List<CsgPolygon> rightInside = SelectPolygons(rightObj, false, PolygonStatus.INSIDE);
            List<CsgPolygon> leftCoplanar = SelectPolygons(leftObj, false, PolygonStatus.SAME);
            List<CsgPolygon> rightCoplanar = SelectPolygons(rightObj, false, PolygonStatus.SAME);

            List<CsgPolygon> polys = new List<CsgPolygon>(
              leftInside.Count + rightInside.Count + Mathf.Max(leftCoplanar.Count, rightCoplanar.Count));
            polys.AddRange(leftInside);
            polys.AddRange(rightInside);
            polys.AddRange(MergeCoplanarPolygonsFavoringSecond(leftCoplanar, rightCoplanar));

            return polys;
        }

        /// <summary>
        ///   Keep the left object geometry but recolor intersecting faces with the dominant
        ///   material from the right object.
        /// </summary>
        private static List<CsgPolygon> CsgPaintIntersect(CsgObject leftObj, CsgObject rightObj)
        {
            FaceProperties? paintProperties = DetermineDominantFaceProperties(rightObj);

            if (!paintProperties.HasValue) return null;
            // Keep the surface intact, including unclassified polygons. Returning the
            // original mesh on a miss avoids baking the cutter's temporary splits.
            bool changed = false;
            foreach (var polygon in leftObj.polygons)
            {
                if (polygon.status != PolygonStatus.INSIDE && polygon.status != PolygonStatus.SAME &&
                    polygon.status != PolygonStatus.OPPOSITE) continue;
                if (polygon.faceProperties.materialId == paintProperties.Value.materialId) continue;
                polygon.faceProperties = paintProperties.Value;
                changed = true;
            }
            return changed ? leftObj.polygons : null;
        }

        private static IEnumerable<CsgPolygon> MergeCoplanarPolygonsFavoringSecond(
            List<CsgPolygon> primary, List<CsgPolygon> secondary)
        {
            if (primary.Count == 0) return secondary;
            if (secondary.Count == 0) return primary;
            var merged = new Dictionary<CsgPolygon, CsgPolygon>(
                primary.Count + secondary.Count, PolygonLoopComparer.Instance);
            foreach (var polygon in primary) merged[polygon] = polygon;
            foreach (var polygon in secondary) merged[polygon] = polygon;
            return merged.Values;
        }

        // CSG shares vertex instances across split objects. Match a cyclic shift of
        // the same directed loop, preserving opposite windings as distinct surfaces.
        private sealed class PolygonLoopComparer : IEqualityComparer<CsgPolygon>
        {
            internal static readonly PolygonLoopComparer Instance = new PolygonLoopComparer();

            public bool Equals(CsgPolygon a, CsgPolygon b)
            {
                if (ReferenceEquals(a, b)) return true;
                if (a == null || b == null || a.vertices.Count != b.vertices.Count) return false;
                int count = a.vertices.Count;
                for (int start = 0; start < count; ++start)
                {
                    if (!ReferenceEquals(a.vertices[0], b.vertices[start])) continue;
                    int i = 1;
                    while (i < count && ReferenceEquals(a.vertices[i], b.vertices[(start + i) % count])) ++i;
                    if (i == count) return true;
                }
                return count == 0;
            }

            public int GetHashCode(CsgPolygon polygon)
            {
                // Addition is independent of which vertex starts the loop. Resolve
                // collisions by comparing the actual vertex references above.
                int hash = polygon.vertices.Count;
                foreach (var vertex in polygon.vertices)
                    hash = unchecked(hash + RuntimeHelpers.GetHashCode(vertex));
                return hash;
            }
        }

        /// <summary>
        ///   Select all of the polygons in the object with any of the given statuses.
        /// </summary>
        private static List<CsgPolygon> SelectPolygons(CsgObject obj, bool invert, PolygonStatus status,
            PolygonStatus? alternate = null)
        {
            var polys = new List<CsgPolygon>();
            foreach (var poly in obj.polygons)
            {
                if (poly.status == status || poly.status == alternate)
                    polys.Add(invert ? poly.Invert() : poly);
            }
            return polys;
        }

        private static FaceProperties? DetermineDominantFaceProperties(CsgObject obj)
        {
            if (obj.polygons.Count == 0)
            {
                return null;
            }

            Dictionary<int, int> materialUsageCounts = new Dictionary<int, int>();
            foreach (CsgPolygon polygon in obj.polygons)
            {
                int materialId = polygon.faceProperties.materialId;
                int existingCount;
                if (materialUsageCounts.TryGetValue(materialId, out existingCount))
                {
                    materialUsageCounts[materialId] = existingCount + 1;
                }
                else
                {
                    materialUsageCounts[materialId] = 1;
                }
            }

            int selectedMaterialId = obj.polygons[0].faceProperties.materialId;
            int selectedCount = 0;
            foreach (KeyValuePair<int, int> kvp in materialUsageCounts)
            {
                if (kvp.Value > selectedCount)
                {
                    selectedMaterialId = kvp.Key;
                    selectedCount = kvp.Value;
                }
            }

            return new FaceProperties(selectedMaterialId);
        }

        // Section 7:  Classify all polygons in the object.
        private static void ClassifyPolygons(CsgObject obj, CsgObject wrt)
        {
            // Set up adjacency information.
            foreach (CsgPolygon poly in obj.polygons)
            {
                for (int i = 0; i < poly.vertices.Count; i++)
                {
                    int j = (i + 1) % poly.vertices.Count;
                    poly.vertices[i].neighbors.Add(poly.vertices[j]);
                    poly.vertices[j].neighbors.Add(poly.vertices[i]);
                }
            }

            // Classify polys.
            foreach (CsgPolygon poly in obj.polygons)
            {
                if (HasUnknown(poly) || AllBoundary(poly))
                {
                    ClassifyPolygonUsingRaycast(poly, wrt);
                    if (poly.status == PolygonStatus.INSIDE || poly.status == PolygonStatus.OUTSIDE)
                    {
                        VertexStatus newStatus = poly.status == PolygonStatus.INSIDE ? VertexStatus.INSIDE : VertexStatus.OUTSIDE;
                        foreach (CsgVertex vertex in poly.vertices)
                        {
                            PropagateVertexStatus(vertex, newStatus);
                        }
                    }
                }
                else
                {
                    // Use the status of the first vertex that is inside or outside.
                    foreach (CsgVertex vertex in poly.vertices)
                    {
                        if (vertex.status == VertexStatus.INSIDE)
                        {
                            poly.status = PolygonStatus.INSIDE;
                            break;
                        }
                        if (vertex.status == VertexStatus.OUTSIDE)
                        {
                            poly.status = PolygonStatus.OUTSIDE;
                            break;
                        }
                    }
                    if (poly.status == PolygonStatus.UNKNOWN)
                    {
                        // Vertex statuses were inconclusive (shouldn't normally happen).  Rather
                        // than aborting the whole operation, classify by raycast, which is slower
                        // but always produces an answer.
                        ClassifyPolygonUsingRaycast(poly, wrt);
                    }
                }
            }
        }

        // Fig 8.1: Propagate vertex status.  Iterative to avoid stack overflow on large meshes.
        private static void PropagateVertexStatus(CsgVertex vertex, VertexStatus newStatus)
        {
            if (vertex.status != VertexStatus.UNKNOWN)
            {
                return;
            }
            Stack<CsgVertex> pending = new Stack<CsgVertex>();
            pending.Push(vertex);
            while (pending.Count > 0)
            {
                CsgVertex current = pending.Pop();
                if (current.status != VertexStatus.UNKNOWN)
                {
                    continue;
                }
                current.status = newStatus;
                foreach (CsgVertex neighbor in current.neighbors)
                {
                    if (neighbor.status == VertexStatus.UNKNOWN)
                    {
                        pending.Push(neighbor);
                    }
                }
            }
        }

        // Fig 7.2: Classify a given polygon by raycasting from its barycenter into the faces of the other object.
        // Public for testing.
        public static void ClassifyPolygonUsingRaycast(CsgPolygon poly, CsgObject wrt)
        {
            float closestPolyDist;
            CsgPolygon closest = FindClosestPolygonUsingRaycast(poly, wrt, out closestPolyDist);

            if (closest == null)
            {
                // Didn't hit any polys, we are outside.
                poly.status = PolygonStatus.OUTSIDE;
                return;
            }

            float dot = Vector3.Dot(poly.plane.normal, closest.plane.normal);
            if (Mathf.Abs(closestPolyDist) < CsgMath.EPSILON)
            {
                poly.status = dot < 0 ? PolygonStatus.OPPOSITE : PolygonStatus.SAME;
            }
            else
            {
                poly.status = dot < 0 ? PolygonStatus.OUTSIDE : PolygonStatus.INSIDE;
            }
        }

        /// <summary>
        ///   Helper method to find the closest polygon to the given polygon using raycasting.
        ///   Extracted for reuse in paint operations.
        /// </summary>
        private static CsgPolygon FindClosestPolygonUsingRaycast(
          CsgPolygon poly, CsgObject wrt, out float closestPolyDist)
        {
            Vector3 rayStart = poly.baryCenter;
            Vector3 rayNormal = poly.plane.normal;
            CsgPolygon closest = null;
            closestPolyDist = float.MaxValue;

            // Deterministic source of ray perturbations. UnityEngine.Random would make CSG results
            // differ from run to run (and pollute the global random state).
            System.Random perturbationRandom = new System.Random(12345);

            bool done;
            int count = 0;
            do
            {
                done = true;  // Done unless we hit a special case.
                // Discard any partial results from a previous, aborted pass: they were computed
                // with a different ray direction and must not be mixed with this pass.
                closest = null;
                closestPolyDist = float.MaxValue;
                foreach (CsgPolygon otherPoly in wrt.polygons)
                {
                    float dot = Vector3.Dot(rayNormal, otherPoly.plane.normal);
                    bool perp = Mathf.Abs(dot) < CsgMath.EPSILON;
                    bool onOtherPlane = Mathf.Abs(otherPoly.plane.GetDistanceToPoint(rayStart)) < CsgMath.EPSILON;
                    Vector3 projectedToOtherPlane = Vector3.zero;
                    float signedDist = -1f;
                    if (!perp)
                    {
                        CsgMath.RayPlaneIntersection(out projectedToOtherPlane, rayStart, rayNormal, otherPoly.plane);
                        float dist = Vector3.Distance(projectedToOtherPlane, rayStart);
                        signedDist = dist * Mathf.Sign(Vector3.Dot(rayNormal, (projectedToOtherPlane - rayStart)));
                    }

                    if (perp && onOtherPlane)
                    {
                        done = false;
                        break;
                    }
                    else if (perp && !onOtherPlane)
                    {
                        // no intersection
                    }
                    else if (!perp && onOtherPlane)
                    {
                        int isInside = CsgMath.IsInside(otherPoly, projectedToOtherPlane);
                        if (isInside >= 0)
                        {
                            closestPolyDist = 0;
                            closest = otherPoly;
                            break;
                        }
                    }
                    else if (!perp && signedDist > 0)
                    {
                        if (signedDist < closestPolyDist)
                        {
                            int isInside = CsgMath.IsInside(otherPoly, projectedToOtherPlane);
                            if (isInside > 0)
                            {
                                closest = otherPoly;
                                closestPolyDist = signedDist;
                            }
                            else if (isInside == 0)
                            {
                                // On segment, perturb and try again.
                                done = false;
                                break;
                            }
                        }
                    }
                }
                if (!done)
                {
                    // Perturb the normal and try again.
                    rayNormal += new Vector3(
                      (float)(perturbationRandom.NextDouble() * 0.2 - 0.1),
                      (float)(perturbationRandom.NextDouble() * 0.2 - 0.1),
                      (float)(perturbationRandom.NextDouble() * 0.2 - 0.1));
                    rayNormal = rayNormal.normalized;
                }
                count++;
            } while (!done && count < 5);

            return closest;
        }

        private static bool HasUnknown(CsgPolygon poly)
        {
            foreach (CsgVertex vertex in poly.vertices)
            {
                if (vertex.status == VertexStatus.UNKNOWN)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool AllBoundary(CsgPolygon poly)
        {
            foreach (CsgVertex vertex in poly.vertices)
            {
                if (vertex.status != VertexStatus.BOUNDARY)
                {
                    return false;
                }
            }
            return true;
        }

        // Public for testing.
        public static void SplitObject(CsgContext ctx, CsgObject toSplit, CsgObject splitBy)
        {
            int splits = 0;
            int index = 0;
            while (index < toSplit.polygons.Count)
            {
                var polygon = toSplit.polygons[index];
                if (polygon.bounds.Intersects(splitBy.bounds))
                {
                    foreach (var cutter in splitBy.polygons)
                    {
                        if (!polygon.bounds.Intersects(cutter.bounds) || Coplanar(polygon.plane, cutter.plane))
                            continue;
                        if (!PolygonSplitter.SplitPolys(ctx, toSplit, polygon, cutter)) continue;
                        if (++splits >= MAX_SPLIT_ITERATIONS)
                            throw new System.InvalidOperationException($"Polygon splitting exceeded {MAX_SPLIT_ITERATIONS} iterations.");
                        break;
                    }
                }
                // SafeReplacePolys removes the current polygon and appends its pieces.
                // The next unvisited polygon then occupies this same slot.
                if (ReferenceEquals(toSplit.polygons[index], polygon)) ++index;
            }
        }

        private static bool Coplanar(Plane plane1, Plane plane2)
        {
            return Mathf.Abs(plane1.distance - plane2.distance) < COPLANAR_EPS
              && Vector3.Distance(plane1.normal, plane2.normal) < COPLANAR_EPS;
        }

        // Make an MMesh from a set of CsgPolys.  Each unique CsgVertex should be a unique vertex in the MMesh.
        // Public for testing.
        public static MMesh FromPolys(int id, Vector3 offset, Quaternion rotation, List<CsgPolygon> polys,
          Vector3? csgOffset = null, float? scale = null, HashSet<string> remixIds = null)
        {
            if (!csgOffset.HasValue)
            {
                csgOffset = Vector3.zero;
            }
            if (!scale.HasValue)
            {
                scale = 1.0f;
            }
            Dictionary<CsgVertex, int> vertexToId = new Dictionary<CsgVertex, int>();
            MMesh newMesh = new MMesh(id, Vector3.zero, Quaternion.identity,
              new Dictionary<int, Vertex>(), new Dictionary<int, Face>(), MMesh.GROUP_NONE, remixIds);
            MMesh.GeometryOperation constructionOperation = newMesh.StartOperation();
            foreach (CsgPolygon poly in polys)
            {
                List<int> vertexIds = new List<int>();
                List<Vector3> normals = new List<Vector3>();
                foreach (CsgVertex vertex in poly.vertices)
                {
                    int vertId;
                    if (!vertexToId.TryGetValue(vertex, out vertId))
                    {


                        Vertex meshVertex = constructionOperation.AddVertexMeshSpace(Quaternion.Inverse(rotation) *
                          ((vertex.loc / scale.Value - csgOffset.Value) - offset));
                        vertId = meshVertex.id;
                        vertexToId[vertex] = vertId;
                    }
                    vertexIds.Add(vertId);
                    normals.Add(poly.plane.normal);
                }
                constructionOperation.AddFace(vertexIds, poly.faceProperties);
            }
            constructionOperation.Commit();
            newMesh.offset = offset;
            newMesh.rotation = rotation;

            return newMesh;
        }

        // Convert an MMesh into a CsgObject.
        // Public for testing.
        public static CsgObject ToCsg(CsgContext ctx, MMesh mesh, Vector3? offset = null, float? scale = null)
        {
            if (!offset.HasValue)
            {
                offset = Vector3.zero;
            }
            if (!scale.HasValue)
            {
                scale = 1.0f;
            }
            Dictionary<int, CsgVertex> idToVert = new Dictionary<int, CsgVertex>();
            foreach (int vertexId in mesh.GetVertexIds())
            {
                idToVert[vertexId] = ctx.CreateOrGetVertexAt((mesh.VertexPositionInModelCoords(vertexId) + offset.Value) * scale.Value);
            }

            List<CsgPolygon> polys = new List<CsgPolygon>();
            foreach (Face face in mesh.GetFaces())
            {
                GeneratePolygonsForFace(polys, idToVert, mesh, face);
            }

            return new CsgObject(polys, new List<CsgVertex>(idToVert.Values));
        }

        // Generate CsgPolygons for a Face.  CsgPolygons should be convex and have no holes.
        private static void GeneratePolygonsForFace(
            List<CsgPolygon> polys, Dictionary<int, CsgVertex> idToVert, MMesh mesh, Face face)
        {
            if (face.vertexIds.Count < 3)
            {
                Debug.LogWarning($"Invalid Face {face}: {face.vertexIds.Count} verts");
                return;
            }
            if (face.vertexIds.Count == 3)
            {
                AddTriangle(face.vertexIds[0], face.vertexIds[1], face.vertexIds[2]);
                return;
            }
            if (!MeshMath.AreVerticesCoplanar(mesh, face.vertexIds))
            {
                // A convex outline can still be warped. CSG requires a plane per
                // polygon, so use exactly the triangles rendered by Open Brush.
                var triangles = face.GetTriangulation(mesh);
                if (triangles.Count == 0)
                    throw new System.InvalidOperationException($"Cannot triangulate warped face {face.id}.");
                foreach (var triangle in triangles)
                    AddTriangle(triangle.vertId0, triangle.vertId1, triangle.vertId2);
                return;
            }
            var border = face.vertexIds.Select(mesh.GetVertex).ToList();
            foreach (var loop in FaceDecomposer.Decompose(border, new List<List<Vertex>>()))
            {
                polys.Add(new CsgPolygon(loop.Select(id => idToVert[id]).ToList(), face.properties));
            }

            void AddTriangle(int a, int b, int c)
            {
                var vertices = new List<CsgVertex>(3) { idToVert[a], idToVert[b], idToVert[c] };
                polys.Add(new CsgPolygon(vertices, face.properties));
            }
        }
    }
}
