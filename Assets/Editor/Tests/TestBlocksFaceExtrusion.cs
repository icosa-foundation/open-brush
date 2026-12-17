// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestBlocksFaceExtrusion
    {
        [Test]
        public void ConnectedFacesUseSeedPlaneDistanceAndUndirectedEdges()
        {
            var points = new[] {
                Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(0, -.05f, .0005f), new Vector3(-2, 0, .002f),
                new Vector3(-1, -1, 0), new Vector3(-2, -1, 0)
            };
            var vertices = Enumerable.Range(0, points.Length).ToDictionary(i => i, i => new Vertex(i, points[i]));
            Face Triangle(int id, params int[] ids) =>
                new Face(id, ids.ToList().AsReadOnly(), vertices, new FaceProperties(1));
            var faces = new[] {
                Triangle(0, 0, 1, 2), Triangle(1, 0, 1, 3), // opposite normal, within tolerance
                Triangle(2, 0, 2, 4), // shallow fold outside the plane tolerance
                Triangle(3, 0, 5, 6)  // only touches at a vertex
            };
            var mesh = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, faces.ToDictionary(f => f.id));
            var region = new HashSet<int>();
            MeshMath.FindCoplanarFaces(mesh, faces[0], region);
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, region);
        }

        [Test]
        public void SnappedReshapeProjectsEachFaceAndAssignsSharedVerticesOnce()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 1);
            var first = box.GetFaces().First();
            var other = box.GetFaces().First(f => Vector3.Dot(first.normal, f.normal) == 0);
            var normals = MeshReshape.FaceNormals(new[] { first, other });
            var delta = first.normal * .1f + other.normal * .2f;
            var motion = new MeshReshape.Motion(Matrix4x4.Translate(delta), normals);
            var result = MeshReshape.MoveVertices(box, normals.Keys.ToArray(), motion, null);
            Assert.NotNull(result);
            foreach (int id in normals.Keys)
            {
                var offset = first.vertexIds.Contains(id) ? first.normal * .1f : other.normal * .2f;
                var expected = box.VertexPositionInMeshCoords(id) + offset;
                Assert.Less(Vector3.Distance(expected, result.VertexPositionInMeshCoords(id)), 1e-5f);
            }
            Assert.AreEqual(delta, motion.Apply(-1, Vector3.zero));
        }

        [Test]
        public void SnappedAdjacentCapsMoveAlongTheirOwnNormalsAndStayClosed()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 1);
            var first = box.GetFaces().First();
            var other = box.GetFaces().First(f => Vector3.Dot(first.normal, f.normal) == 0);
            var result = FaceExtrusion.PullAlongNormals(box, new[] { first.id, other.id }, Matrix4x4.identity, 0, 0.25f);
            Assert.IsTrue(MeshMath.PreservesClosedVolume(box, result));
            foreach (var face in new[] { first, other })
            {
                var start = box.VertexPositionInMeshCoords(face.vertexIds[0]);
                foreach (int id in result.GetFace(face.id).vertexIds)
                    Assert.AreEqual(0.25f, Vector3.Dot(result.VertexPositionInMeshCoords(id) - start, face.normal), 1e-5f);
            }
        }

        [TestCase(0.0005f, 6)]
        [TestCase(0.002f, 7)]
        public void ReshapeSplitsOnlyOutsideBlocksPlaneTolerance(float distance, int expectedFaces)
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 1);
            var face = box.GetFaces().First();
            var result = MeshReshape.MoveVertices(box, new[] { face.vertexIds[0] }, face.normal * distance);
            Assert.NotNull(result);
            Assert.AreEqual(expectedFaces, result.faceCount);
        }

        [Test]
        public void TaperRechecksShortEdgesAfterEachMidpointMerge()
        {
            var points = new[] { Vector3.zero, new Vector3(0.8f, 0, 0), new Vector3(1.6f, 0, 0),
                new Vector3(1.6f, 1, 0), Vector3.up };
            var vertices = Enumerable.Range(0, points.Length).ToDictionary(i => i, i => new Vertex(i, points[i]));
            var face = new Face(0, new List<int> { 0, 1, 2, 3, 4 }.AsReadOnly(), vertices, new FaceProperties(1));
            var mesh = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, new Dictionary<int, Face> { { 0, face } });
            var motion = Matrix4x4.Translate(Vector3.forward) * Matrix4x4.Scale(Vector3.one * 0.01f);
            var result = FaceExtrusion.PullFaces(mesh, new[] { 0 }, motion, 0.01f);
            // The first two edges start at 0.008. Merging the first leaves the
            // second at 0.012. The right edge is exactly at the threshold.
            Assert.AreEqual(4, result.GetFace(0).vertexIds.Count);
            Assert.AreEqual(9, result.vertexCount);
            var collapsedWall = result.GetFaces().Single(f => f.vertexIds.Contains(0) && f.vertexIds.Contains(1));
            Assert.AreEqual(3, collapsedWall.vertexIds.Count);
            Assert.IsTrue(result.GetVertices().Any(v => v.loc == new Vector3(0.004f, 0, 1)));
        }

        [Test]
        public void LoopCutReusesNarrowSharedCornerAndContinuesAcrossBothQuads()
        {
            var points = new[] { Vector3.zero, Vector3.right, new Vector3(0.01f, 1, 0),
                Vector3.up, new Vector3(1, 2, 0), new Vector3(0, 2, 0) };
            var vertices = Enumerable.Range(0, points.Length).ToDictionary(i => i, i => new Vertex(i, points[i]));
            var faces = new Dictionary<int, Face>
            {
                { 0, new Face(0, new List<int> { 0, 1, 2, 3 }.AsReadOnly(), vertices, new FaceProperties(1)) },
                { 1, new Face(1, new List<int> { 3, 2, 4, 5 }.AsReadOnly(), vertices, new FaceProperties(1)) }
            };
            var mesh = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, faces);
            Assert.IsTrue(FaceSubdivision.TryFindCut(mesh, faces[0], new Vector3(0.002f, 0.5f, 0),
                Vector3.up, out var a, out var b));
            var cuts = MeshSubdivision.Loop(mesh, faces[0], a, b);
            Assert.AreEqual(2, cuts.Count);
            var split = MeshSubdivision.Apply(mesh, cuts);
            Assert.AreEqual(8, split.vertexCount);
            Assert.AreEqual(4, split.faceCount);
            Assert.IsTrue(split.GetFaces().All(f => f.vertexIds.Contains(3)));
            Assert.AreEqual(points[3], cuts[0].B.Position);
            Assert.AreEqual(points[3], cuts[1].A.Position);
        }

        [Test]
        public void ReshapeRejectsAnOpenTriangleFlattenedToALine()
        {
            var vertices = new Dictionary<int, Vertex>
            {
                { 0, new Vertex(0, Vector3.zero) }, { 1, new Vertex(1, Vector3.right) },
                { 2, new Vertex(2, Vector3.up) }
            };
            var face = new Face(0, new List<int> { 0, 1, 2 }.AsReadOnly(), vertices, new FaceProperties(1));
            var mesh = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, new Dictionary<int, Face> { { 0, face } });
            var move = Vector3.right * 0.5f - Vector3.up;
            Assert.IsNull(MeshReshape.MoveVertices(mesh, new[] { 2 }, move));
            Assert.AreEqual(Vector3.up, mesh.VertexPositionInMeshCoords(2));
        }

        [Test]
        public void DeleteVertexSplitsWarpedReplacementOnlyInPlanarMode()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 21);
            foreach (int vertex in box.GetVertexIds())
            {
                var planar = box.Clone();
                MeshDissolve.DeleteVertexAndMergeAdjacentFaces(planar, vertex);
                var warped = planar.Clone();
                Assert.IsTrue(MeshDissolve.TryFinish(box, planar, false));
                Assert.IsTrue(MeshDissolve.TryFinish(box, warped, true));
                Assert.AreEqual(4, warped.faceCount);
                Assert.IsTrue(warped.GetFaces().Any(f => f.vertexIds.Count == 6));
                Assert.Greater(planar.faceCount, warped.faceCount);
            }
            Assert.AreEqual(6, box.faceCount);
        }

        [Test]
        public void DissolvingOneOpenIslandRemovesItsCollapsedVertices()
        {
            var points = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.right + Vector3.up,
                Vector3.forward, Vector3.forward + Vector3.right, Vector3.forward + Vector3.up };
            var vertices = Enumerable.Range(0, points.Length).ToDictionary(i => i, i => new Vertex(i, points[i]));
            Face Triangle(int id, int a, int b, int c) => new Face(id,
                new List<int> { a, b, c }.AsReadOnly(), vertices, new FaceProperties(1));
            var faces = new Dictionary<int, Face>
            {
                { 0, Triangle(0, 0, 1, 2) }, { 1, Triangle(1, 2, 1, 3) }, { 2, Triangle(2, 4, 5, 6) }
            };
            var mesh = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, faces);
            MeshDissolve.DeleteFaceAndMergeAdjacentFaces(mesh, 0);
            Assert.AreEqual(1, mesh.faceCount);
            Assert.AreEqual(3, mesh.vertexCount);
            CollectionAssert.AreEquivalent(mesh.GetFace(2).vertexIds, mesh.GetVertexIds());
        }

        [Test]
        public void WeldingAcrossACornerRemovesTheStrandedVertex()
        {
            var vertices = Enumerable.Range(0, 6).ToDictionary(i => i, i =>
                new Vertex(i, new Vector3(Mathf.Cos(i * Mathf.PI / 3), Mathf.Sin(i * Mathf.PI / 3), 0)));
            var face = new Face(0, vertices.Keys.ToList().AsReadOnly(), vertices, new FaceProperties(1));
            var hex = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, new Dictionary<int, Face> { { 0, face } });
            var welded = MeshReshape.MoveVertices(hex, new[] { 0 }, Matrix4x4.identity, 2);
            Assert.AreEqual(4, welded.GetFace(0).vertexIds.Count);
            Assert.IsFalse(welded.HasVertex(1));
            Assert.AreEqual(4, welded.vertexCount);
            Assert.AreEqual(6, hex.vertexCount);

            // A second face still needs the same corner.
            vertices.Add(6, new Vertex(6, new Vector3(1, 2, 0)));
            vertices.Add(7, new Vertex(7, new Vector3(0, 2, 0)));
            var adjacent = new Face(1, new List<int> { 1, 6, 7 }.AsReadOnly(), vertices, new FaceProperties(1));
            var shared = new MMesh(1, Vector3.zero, Quaternion.identity, vertices,
                new Dictionary<int, Face> { { 0, face }, { 1, adjacent } });
            var retained = MeshReshape.MoveVertices(shared, new[] { 0 }, Matrix4x4.identity, 2);
            Assert.IsTrue(retained.HasVertex(1));
            Assert.AreEqual(7, retained.vertexCount);
        }

        [Test]
        public void ReshapeKeepsThePlanarRemainderOfAHexagon()
        {
            var vertices = Enumerable.Range(0, 6).ToDictionary(i => i, i =>
                new Vertex(i, new Vector3(Mathf.Cos(i * Mathf.PI / 3), Mathf.Sin(i * Mathf.PI / 3), 0)));
            var face = new Face(0, vertices.Keys.ToList().AsReadOnly(), vertices, new FaceProperties(1));
            var hex = new MMesh(1, Vector3.zero, Quaternion.identity, vertices, new Dictionary<int, Face> { { 0, face } });
            var pulled = MeshReshape.MoveVertices(hex, new[] { 0 }, Vector3.forward * 0.2f);
            Assert.AreEqual(2, pulled.faceCount);
            Assert.AreEqual(5, pulled.GetFace(0).vertexIds.Count);
            Assert.AreEqual(6, hex.GetFace(0).vertexIds.Count);
        }

        [Test]
        public void MovingAnEdgeOntoItsOppositeWeldsBothEnds()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 1);
            var ids = box.GetFaces().First().vertexIds;
            var delta = box.VertexPositionInMeshCoords(ids[3]) - box.VertexPositionInMeshCoords(ids[0]);
            var wedge = MeshReshape.MoveVertices(box, new[] { ids[0], ids[1] }, delta);
            Assert.AreEqual(6, wedge.vertexCount);
            Assert.AreEqual(5, wedge.faceCount);
            Assert.AreEqual(8, box.vertexCount);
        }

        [Test]
        public void SubdividedCapCanTaperToOnePointWithoutAnInteriorWall()
        {
            var cube = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one * 0.05f, 21);
            var face = cube.GetFaces().First();
            var corners = face.vertexIds.Select(cube.VertexPositionInMeshCoords).ToArray();
            var center = (corners[0] + corners[2]) / 2;
            Assert.IsTrue(FaceSubdivision.TryFindCut(cube, face, center, corners[2] - corners[0], out var a, out var b));
            var split = FaceSubdivision.SplitFace(cube, face.id, a, b);
            var caps = split.GetFaces().Where(f => Vector3.Dot(f.normal, face.normal) > 0.999f).Select(f => f.id).ToArray();
            Assert.AreEqual(2, caps.Length);
            var tip = center + 0.1f * face.normal;
            var point = FaceExtrusion.PullFaces(split, caps, Matrix4x4.TRS(tip, Quaternion.identity, Vector3.zero), 0.01f);
            Assert.AreEqual(9, point.vertexCount);
            Assert.AreEqual(9, point.faceCount);
            var apex = point.GetVertices().Single(v => v.loc == tip);
            Assert.AreEqual(4, point.reverseTable[apex.id].Count);
            Assert.IsTrue(point.reverseTable[apex.id].All(id => point.GetFace(id).vertexIds.Count == 3));
            Assert.AreEqual(7, split.faceCount);
        }

        [Test]
        public void FaceCutSnapsBothEndsToEdgeMidpoints()
        {
            var cube = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 21);
            var face = cube.GetFaces().First();
            var p = face.vertexIds.Select(cube.VertexPositionInMeshCoords).ToArray();
            var start = (p[0] + p[3]) / 2;
            var end = (p[1] + p[2]) / 2;
            Assert.IsTrue(FaceSubdivision.TryFindCut(cube, face, (start + end) / 2 + (p[3] - p[0]) * 0.1f,
                end - start, out var a, out var b));
            Assert.IsTrue(FaceSubdivision.TrySnapCut(cube, face, ref a, ref b));
            CollectionAssert.AreEquivalent(new[] { start, end }, new[] { a.Position, b.Position });
            Assert.AreEqual(7, FaceSubdivision.SplitFace(cube, face.id, a, b).faceCount);
        }

        [Test]
        public void PlaneCutKeepsBothIntervalsAcrossAConcaveFace()
        {
            var points = new List<Vector3>
            {
                new(0,0,0), new(3,0,0), new(3,3,0), new(2,3,0),
                new(2,1,0), new(1,1,0), new(1,3,0), new(0,3,0)
            };
            var mesh = new MMesh(1, Vector3.zero, Quaternion.identity, points,
                new List<List<int>> { Enumerable.Range(0, points.Count).ToList() },
                new List<FaceProperties> { new(21) });
            var cuts = MeshSubdivision.Plane(mesh, new Vector3(0, 2, 0), Vector3.up);
            Assert.AreEqual(2, cuts.Count);
            Assert.AreEqual(3, MeshSubdivision.Apply(mesh, cuts).faceCount);
        }

        [Test]
        public void SubdivideSharesCutVerticesWithNeighborsAndReusesCorners()
        {
            var cube = Primitives.AxisAlignedBox(7, Vector3.zero, Vector3.one, 8);
            var face = cube.GetFaces().First();
            var p = face.vertexIds.Select(cube.VertexPositionInMeshCoords).ToArray();
            var center = (p[0] + p[2]) / 2;
            Assert.IsTrue(FaceSubdivision.TryFindCut(cube, face, center, p[1] - p[0], out var a, out var b));
            var split = FaceSubdivision.SplitFace(cube, face.id, a, b);
            Assert.AreEqual(10, split.vertexCount);
            Assert.AreEqual(7, split.faceCount);
            Assert.AreEqual(6, cube.faceCount);
            var edges = new HashSet<(int, int)>();
            foreach (var f in split.GetFaces())
            {
                Assert.AreEqual(8, f.properties.materialId);
                for (int i = 0; i < f.vertexIds.Count; ++i)
                    Assert.IsTrue(edges.Add((f.vertexIds[i], f.vertexIds[(i + 1) % f.vertexIds.Count])));
            }
            Assert.IsTrue(edges.All(edge => edges.Contains((edge.Item2, edge.Item1))));
            Assert.AreEqual(11, FaceExtrusion.PullFace(split, face.id, 0.2f).faceCount);
            Assert.IsTrue(FaceSubdivision.TryFindCut(cube, face, center, p[2] - p[0], out a, out b));
            Assert.AreEqual(8, FaceSubdivision.SplitFace(cube, face.id, a, b).vertexCount);
            Assert.IsFalse(FaceSubdivision.TryFindCut(cube, face, (p[0] + p[1]) / 2, p[1] - p[0], out _, out _));
        }

        [Test]
        public void CutOnConcaveFaceStaysInTheHoveredArm()
        {
            var points = new List<Vector3> {
                new(0, 0, 0), new(3, 0, 0), new(3, 3, 0), new(2, 3, 0),
                new(2, 1, 0), new(1, 1, 0), new(1, 3, 0), new(0, 3, 0)
            };
            var mesh = new MMesh(0, Vector3.zero, Quaternion.identity, points,
                new List<List<int>> { Enumerable.Range(0, points.Count).ToList() },
                new List<FaceProperties> { new FaceProperties(8) });
            var face = mesh.GetFace(0);
            Assert.IsTrue(FaceSubdivision.TryFindCut(mesh, face, new Vector3(2.5f, 2, 0),
                Vector3.right, out var first, out var second));
            Assert.AreEqual(new Vector3(2, 2, 0), first.Position);
            Assert.AreEqual(new Vector3(3, 2, 0), second.Position);
            Assert.AreEqual(2, FaceSubdivision.SplitFace(mesh, face.id, first, second).faceCount);
        }

        [Test]
        public void RenderMeshPreservesFlatNormalsColorsAndMaterialGroups()
        {
            var cube = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 8);
            var face = cube.GetFaces().First();
            var paint = cube.StartOperation();
            paint.ModifyFace(face.id, face.vertexIds, new FaceProperties(24));
            paint.Commit();
            var mesh = new Mesh();
            try
            {
                var slots = BlocksModelImporter.FillMesh(mesh, cube, new Dictionary<int, int>());
                CollectionAssert.AreEqual(new[] { 0, 1 }, slots);
                Assert.AreEqual(24, mesh.vertexCount);
                Assert.AreEqual(30, mesh.GetIndexCount(0));
                Assert.AreEqual(6, mesh.GetIndexCount(1));
                Assert.AreEqual(Vector3.one * (2 * App.METERS_TO_UNITS), mesh.bounds.size);
                CollectionAssert.Contains(mesh.colors32, new Color32(0xf4, 0x43, 0x36, 255));
                Assert.AreEqual(6, mesh.normals.Distinct().Count());
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void NoncoplanarReshapeKeepsQuadThroughNativeRoundTrip()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 21);
            var face = box.GetFaces().First();
            var pull = Matrix4x4.Translate(face.normal * .2f);
            var result = MeshReshape.MoveVertices(box, new[] { face.vertexIds[0] }, pull, null,
                allowNoncoplanarFaces: true);
            Assert.NotNull(result);
            var loaded = RoundTrip(result);
            Assert.AreEqual(6, loaded.faceCount);
            var quad = loaded.GetFace(face.id);
            Assert.IsFalse(MeshDissolve.AreVerticesCoplanar(loaded, quad.vertexIds));
            Assert.AreEqual(4, quad.vertexIds.Count);
            Assert.AreEqual(2, quad.GetTriangulation(loaded).Count);
        }

        [Test]
        public void ExtrusionWallsUseTheReshapePlaneTolerance()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 21);
            var face = box.GetFaces().First(f => f.normal.z > 0.99f);
            var motion = Matrix4x4.Translate(Vector3.forward * 0.5f);
            motion.m01 = 0.0002f;
            var slight = FaceExtrusion.PullFaces(box, new[] { face.id }, motion);
            Assert.AreEqual(10, slight.faceCount);
            motion.m01 = 0.002f;
            var warped = FaceExtrusion.PullFaces(box, new[] { face.id }, motion);
            Assert.AreEqual(12, warped.faceCount);
        }

        [Test]
        public void NoncoplanarExtrusionPreservesTwistedWalls()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 21);
            var face = box.GetFaces().First();
            var motion = Matrix4x4.TRS(face.normal * .5f, Quaternion.AngleAxis(15, face.normal), Vector3.one);
            var split = FaceExtrusion.PullFaces(box, new[] { face.id }, motion);
            var kept = FaceExtrusion.PullFaces(box, new[] { face.id }, motion, 0, allowNoncoplanarFaces: true);
            Assert.AreEqual(14, split.faceCount);
            Assert.AreEqual(10, kept.faceCount);
            Assert.IsTrue(kept.GetFaces().All(f => f.GetTriangulation(kept).Count == 2));
        }

        [Test]
        public void NoncoplanarDissolveLeavesVerticesInPlace()
        {
            var box = Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one, 21);
            var ids = box.GetFaces().First().vertexIds;
            var merged = box.Clone();
            Assert.IsTrue(MeshDissolve.DeleteEdge(merged, ids[0], ids[1], allowNoncoplanarFaces: true));
            Assert.AreEqual(5, merged.faceCount);
            var face = merged.GetFaces().Single(f => f.vertexIds.Count == 6);
            Assert.AreEqual(4, face.GetTriangulation(merged).Count);
            foreach (int id in box.GetVertexIds())
                Assert.AreEqual(box.VertexPositionInMeshCoords(id), merged.VertexPositionInMeshCoords(id));
        }

        private static MMesh RoundTrip(MMesh result)
        {
            var file = new PeltzerFile(new Metadata("artist", "", ""), 1,
                new List<PeltzerMaterial> { new PeltzerMaterial(21) }, new List<MMesh> { result });
            var serializer = new PolySerializer();
            serializer.SetupForWriting();
            file.Serialize(serializer);
            serializer.FinishWriting();
            var bytes = serializer.ToByteArray();
            serializer.SetupForReading(bytes, 0, bytes.Length);
            return new PeltzerFile(serializer).meshes.Single();
        }

        [Test]
        public void PulledQuadSurvivesNativeRoundTripAndLeavesSourceUntouched()
        {
            var cube = Primitives.AxisAlignedBox(1, new Vector3(2, 3, 4), Vector3.one, 21);
            var face = cube.GetFaces().First();
            var result = FaceExtrusion.PullFace(cube, face.id, 0.5f);
            Assert.AreEqual(8, cube.vertexCount);
            Assert.AreEqual(6, cube.faceCount);

            var loaded = RoundTrip(result);

            Assert.AreEqual(cube.offset, loaded.offset);
            Assert.AreEqual(12, loaded.vertexCount);
            Assert.AreEqual(10, loaded.faceCount);
            var cap = loaded.GetFace(face.id);
            for (int i = 0; i < cap.vertexIds.Count; ++i)
            {
                var original = cube.VertexPositionInMeshCoords(face.vertexIds[i]);
                Assert.AreEqual(original + face.normal * 0.5f, loaded.VertexPositionInMeshCoords(cap.vertexIds[i]));
            }
            // Every oriented edge of the closed solid must have one opposite partner.
            var edges = new HashSet<(int, int)>();
            foreach (var polygon in loaded.GetFaces())
            {
                Assert.AreEqual(4, polygon.vertexIds.Count);
                Assert.AreEqual(21, polygon.properties.materialId);
                for (int i = 0; i < polygon.vertexIds.Count; ++i)
                {
                    Assert.IsTrue(edges.Add((polygon.vertexIds[i], polygon.vertexIds[(i + 1) % 4])));
                }
            }
            Assert.IsTrue(edges.All(edge => edges.Contains((edge.Item2, edge.Item1))));
        }
    }
}
