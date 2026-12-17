// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestBlocksMoveSnapping
    {
        private static Matrix4x4 Frame(Vector3 position, Quaternion rotation) =>
            Matrix4x4.TRS(position, rotation, Vector3.one * App.METERS_TO_UNITS);

        [Test]
        public void MeshIntersectionsWinOverFaceProximityAndNearerMatchesWinTies()
        {
            var face = new BlocksSnapGeometry.Match { Kind = BlocksSnapGeometry.Space.Face, Score = 0.01f };
            var mesh = new BlocksSnapGeometry.Match { Kind = BlocksSnapGeometry.Space.Mesh, Score = 0.2f };
            var nearer = new BlocksSnapGeometry.Match { Kind = BlocksSnapGeometry.Space.Mesh, Score = 0.1f };
            Assert.IsTrue(face.PreferredOver(default));
            Assert.IsTrue(mesh.PreferredOver(face));
            Assert.IsFalse(face.PreferredOver(mesh));
            Assert.IsTrue(nearer.PreferredOver(mesh));
            Assert.IsFalse(mesh.PreferredOver(mesh));
        }

        [Test]
        public void PlacementLockSurvivesSimultaneousReleaseButAllowsDeliberateUnlock()
        {
            Assert.AreEqual(BlocksSnapPose.Phase.Preview, BlocksSnapPose.GetPhase(0.75f, false, false));
            Assert.AreEqual(BlocksSnapPose.Phase.Locked, BlocksSnapPose.GetPhase(0.85f, false, false));
            Assert.AreEqual(BlocksSnapPose.Phase.Locked, BlocksSnapPose.GetPhase(0.75f, true, false));
            Assert.AreEqual(BlocksSnapPose.Phase.Locked, BlocksSnapPose.GetPhase(0, true, true));
            Assert.AreEqual(BlocksSnapPose.Phase.Preview, BlocksSnapPose.GetPhase(0.6f, true, false));
            Assert.AreEqual(BlocksSnapPose.Phase.Free, BlocksSnapPose.GetPhase(0, false, true));
        }

        [Test]
        public void ConcaveSnapVolumeDistinguishesArmsNotchAndOpenShell()
        {
            var outline = new[] { Vector3.zero, Vector3.right * 3, new Vector3(3, 1, 0),
                new Vector3(1, 1, 0), new Vector3(1, 3, 0), Vector3.up * 3 };
            var vertices = new Dictionary<int, Vertex>();
            var faces = new Dictionary<int, Face>();
            for (int i = 0; i < 6; i++)
            {
                vertices[i] = new Vertex(i, outline[i]);
                vertices[i + 6] = new Vertex(i + 6, outline[i] + Vector3.forward);
            }
            void Add(params int[] ids)
            {
                int id = faces.Count;
                faces.Add(id, new Face(id, new List<int>(ids).AsReadOnly(), vertices, new FaceProperties(1)));
            }
            Add(5, 4, 3, 2, 1, 0);
            Add(6, 7, 8, 9, 10, 11);
            for (int i = 0; i < 6; i++)
            {
                int j = (i + 1) % 6;
                Add(i, j, j + 6, i + 6);
            }
            BlocksSnapGeometry Target() => new BlocksSnapGeometry(new MMesh(1, Vector3.zero,
                Quaternion.identity, vertices, new Dictionary<int, Face>(faces)));
            var solid = Target();
            var arm = new Vector3(0.5f, 2, 0.5f);
            Assert.IsTrue(solid.ContainsInterior(arm));
            Assert.IsTrue(solid.ContainsInterior(new Vector3(2, 0.5f, 0.5f)));
            Assert.IsFalse(solid.ContainsInterior(new Vector3(2, 2, 0.5f)));
            Assert.IsFalse(solid.ContainsInterior(new Vector3(1, 2, 0.5f)));
            faces.Remove(0);
            Assert.IsFalse(Target().ContainsInterior(arm));
        }

        [Test]
        public void OpposingFacesSlideInTheTargetPlaneAndCatchItsCorner()
        {
            var held = new BlocksSnapGeometry(Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one * 0.05f, 0));
            var target = new BlocksSnapGeometry(Primitives.AxisAlignedBox(2, Vector3.zero, Vector3.one * 0.1f, 0));
            var rotation = Quaternion.Euler(17, 42, 8);
            var to = Frame(new Vector3(4, 3, -2), rotation);
            var from = Frame(to.MultiplyPoint3x4(new Vector3(0.055f, 0.16f, 0.056f)), rotation);
            var match = target.Detect(held, from, to);
            Assert.AreEqual(BlocksSnapGeometry.Space.Face, match.Kind);
            var snap = BlocksSnapPose.Solve(match, from, to, held.Mesh.localBounds, to.MultiplyPoint3x4(Vector3.zero), rotation, 0);
            Assert.IsTrue(snap.HasEdge);
            var snappedCenter = to.inverse.MultiplyPoint3x4(snap.Correction.MultiplyPoint3x4(from.MultiplyPoint3x4(Vector3.zero)));
            Assert.Less(Vector3.Distance(snappedCenter, new Vector3(0.05f, 0.15f, 0.05f)), 0.00001f);

            from = Frame(to.MultiplyPoint3x4(new Vector3(0.01f, 0.17f, 0.005f)), rotation);
            snap = BlocksSnapPose.Solve(match, from, to, held.Mesh.localBounds, Vector3.zero, rotation, 0);
            Assert.IsFalse(snap.HasEdge);
            Assert.Less(Vector3.Distance(snap.To, to.MultiplyPoint3x4(new Vector3(0, 0.1f, 0))), 0.00001f);
        }

        [Test]
        public void MeshSnapUsesTheTargetAxesAndUniversalSnapKeepsFreeTranslation()
        {
            var geo = new BlocksSnapGeometry(Primitives.AxisAlignedBox(1, Vector3.zero, Vector3.one * 0.05f, 0));
            var axes = Quaternion.Euler(10, 30, 5);
            var origin = new Vector3(3, 5, 1);
            var to = Frame(origin, axes);
            var match = geo.Detect(geo, to, to);
            Assert.AreEqual(BlocksSnapGeometry.Space.Mesh, match.Kind);
            var center = origin + axes * new Vector3(2, 0.1f, 0.12f);
            var from = Frame(center, axes * Quaternion.Euler(0, 14, 0));
            var snap = BlocksSnapPose.Solve(match, from, to, geo.Mesh.localBounds, origin, axes, 0);
            Assert.Less(Vector3.Distance(snap.To, origin + axes * Vector3.right * 2), 0.00001f);
            Assert.Less(Quaternion.Angle(snap.Correction.rotation * from.rotation, axes), 0.05f);
            snap = BlocksSnapPose.Solve(default, from, to, geo.Mesh.localBounds, origin, axes, 0);
            Assert.Less(Vector3.Distance(center, snap.To), 0.00001f);
        }
    }
}
