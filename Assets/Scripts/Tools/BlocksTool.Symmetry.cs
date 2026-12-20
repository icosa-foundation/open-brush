// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private readonly List<Matrix4x4> m_SymmetryMatrices = new();
        private readonly List<FaceHit> m_SpatialHits = new();
        private readonly Dictionary<(MMesh Mesh, int Id), VertexContact?> m_MirroredContacts = new();

        private bool IsMovingCorner(MMesh mesh, int id, FaceHit target) =>
            m_MirroredContacts.Count == 0
                ? mesh == target.Mesh && id == target.Face.vertexIds[target.Index]
                : m_MirroredContacts.ContainsKey((mesh, id));

        // A direct mirrored vertex grab is still a single tip per pointer.
        // Never snap to the starting point of another moving tip.
        private bool SnapMirroredVertices(Matrix4x4 frame, Vector3 translation)
        {
            bool changed = false;
            foreach (var hit in m_Selection)
            {
                var key = (hit.Mesh, hit.Face.vertexIds[hit.Index]);
                var previous = m_MirroredContacts[key];
                var delta = m_SymmetryMatrices[hit.Pointer].MultiplyVector(translation);
                var contact = FindVertexContact(hit, frame, delta, true,
                    m_PreviewValid && m_PreviewProjectFaces ? previous : null);
                changed |= !System.Nullable.Equals(previous, contact);
                m_MirroredContacts[key] = contact;
            }
            return changed;
        }

        private Color PointerPaint(int pointer)
        {
            var paint = App.BrushColor.BlocksColor;
            int count = m_SymmetryMatrices.Count;
            var manager = PointerManager.m_Instance;
            return count > 1 && manager.CurrentSymmetryMode == PointerManager.SymmetryMode.MultiMirror
                ? manager.CalcColorShift(paint, (float)pointer / count) : paint;
        }

        private void CollectSymmetry(bool desktop)
        {
            var pointers = PointerManager.m_Instance;
            if (!desktop && pointers != null)
            {
                pointers.GetGeometrySymmetryMatrices(m_SymmetryMatrices);
                return;
            }
            m_SymmetryMatrices.Clear();
            m_SymmetryMatrices.Add(Matrix4x4.identity);
        }

        // Collect against one immutable revision before adding or moving anything.
        // The primary can miss while a reflected tip still touches geometry.
        private bool FindElementTargets(Ray ray, bool desktop, out FaceHit first)
        {
            GatherHits(ray, desktop, Mode == EditMode.Reshape);
            first = m_SpatialHits.Count == 0 ? default : m_SpatialHits[0];
            return m_SpatialHits.Count != 0;
        }

        private void GatherHits(Ray ray, bool desktop, bool reshape, bool surface = false,
            bool reuseIndexOnly = false)
        {
            m_SpatialHits.Clear();
            for (int i = 0; i < m_SymmetryMatrices.Count; ++i)
            {
                var matrix = m_SymmetryMatrices[i];
                var copy = new Ray(matrix.MultiplyPoint3x4(ray.origin), matrix.MultiplyVector(ray.direction));
                if (!FindTarget(copy, desktop, reshape, out var hit, toolRadius: surface ? TipRadius : -1,
                    index: m_SnapGeometry, reuseIndexOnly: reuseIndexOnly)) continue;
                // Only element grabs require a single document. Whole meshes
                // and surface strokes can span native imports on the layer.
                if (!surface && !MeshMode && m_SpatialHits.Count != 0 && m_SpatialHits[0].Widget != hit.Widget) continue;
                hit.Pointer = i;
                m_SpatialHits.Add(hit);
            }
        }

        private void DrawReflectedHits()
        {
            if (m_SpatialHits.Count < 2 || m_Selection.Count != 0) return;
            m_PreviewBatch ??= new PreviewBatch();
            if (!m_PreviewBatch.Begin()) return;
            for (int i = 1; i < m_SpatialHits.Count; ++i)
                m_PreviewBatch.AddSelection(m_SpatialHits[i]);
            m_PreviewBatch.Flush(gameObject.layer, false);
        }

        // A reflection fixes a plane. Do not constrain vertices for rotations,
        // translations, glide reflections or scaled copies in custom symmetry.
        private static bool TryReflectionPlane(Matrix4x4 matrix, out Plane plane)
        {
            plane = default;
            const float epsilon = 1e-4f;
            if (Mathf.Abs(matrix.determinant + 1) > epsilon ||
                Mathf.Abs(matrix.m00 + matrix.m11 + matrix.m22 - 1) > epsilon) return false;
            // For a reflection (I - R) = 2 n n^T. Choose the longest column.
            Vector3 normal = Vector3.right - matrix.MultiplyVector(Vector3.right);
            var y = Vector3.up - matrix.MultiplyVector(Vector3.up);
            var z = Vector3.forward - matrix.MultiplyVector(Vector3.forward);
            if (y.sqrMagnitude > normal.sqrMagnitude) normal = y;
            if (z.sqrMagnitude > normal.sqrMagnitude) normal = z;
            normal.Normalize();
            Vector3 offset = matrix.GetColumn(3);
            if (Vector3.ProjectOnPlane(offset, normal).sqrMagnitude > epsilon * epsilon) return false;
            plane = new Plane(normal, offset * 0.5f);
            return true;
        }

        private struct Seam
        {
            private int m_Planes;
            private Vector3 m_Axis;

            public void Add(Vector3 normal)
            {
                if (m_Planes == 0)
                {
                    m_Axis = normal;
                    m_Planes = 1;
                }
                else if (m_Planes == 1)
                {
                    var line = Vector3.Cross(m_Axis, normal);
                    if (line.sqrMagnitude < 1e-8f) return;
                    m_Axis = line.normalized;
                    m_Planes = 2;
                }
                else if (Mathf.Abs(Vector3.Dot(m_Axis, normal)) > 1e-4f) m_Planes = 3;
            }

            public Vector3 Constrain(Vector3 delta) => m_Planes switch
            {
                0 => delta,
                1 => Vector3.ProjectOnPlane(delta, m_Axis),
                2 => Vector3.Project(delta, m_Axis),
                _ => Vector3.zero
            };
        }

        // Capture the drivers and seams once at grab start. Every update produces
        // one set of destinations for the original mesh, even when both hands
        // of a reflection hit adjacent faces.
        private sealed class SymmetricMotion
        {
            private sealed class Driver
            {
                public int Index;
                public Matrix4x4 ToMesh, FromMesh, LocalMotion;
                public Vector3 TaperCenter;
            }

            private struct Corner
            {
                public int Id;
                public Vector3 Start, Normal, Offset;
                public Driver Driver;
                public Seam Seam;
            }

            private readonly MMesh m_Mesh;
            private readonly Corner[] m_Corners;
            private Dictionary<int, int?> m_Contacts;
            private readonly Driver[] m_Drivers;
            private readonly Dictionary<int, (Vector3 Position, int Pointer)> m_Targets;
            public bool Moved { get; private set; }

            public bool MultipleDrivers => m_Drivers.Length > 1;

            internal SymmetricMotion(IEnumerable<FaceHit> picks, Matrix4x4 frame, List<Matrix4x4> matrices,
                IReadOnlyDictionary<int, Vector3> taperCenters)
            {
                m_Mesh = picks.First().Mesh;
                var inverse = frame.inverse;
                var planes = new List<Plane>();
                foreach (var matrix in matrices)
                    if (TryReflectionPlane(inverse * matrix * frame, out var plane)) planes.Add(plane);

                // Reshape constrains all seam vertices. An extrusion only shares
                // a seam where different pointers pull adjacent faces.
                HashSet<int> shared = null;
                if (taperCenters != null && planes.Count > 0)
                {
                    shared = new HashSet<int>();
                    var owners = new Dictionary<int, int>();
                    foreach (var hit in picks)
                        foreach (int id in hit.Face.vertexIds)
                            if (!owners.TryAdd(id, hit.Pointer) && owners[id] != hit.Pointer) shared.Add(id);
                }

                var drivers = new Dictionary<int, Driver>();
                var corners = new List<Corner>();
                m_Targets = new Dictionary<int, (Vector3, int)>();
                // Sorting is only needed once. Stable order preserves the seed
                // face within each pointer and gives primary hits precedence.
                foreach (var hit in picks.OrderBy(pick => pick.Pointer))
                {
                    int pointer = hit.Pointer < matrices.Count ? hit.Pointer : 0;
                    if (!drivers.TryGetValue(pointer, out var driver))
                    {
                        var toMesh = inverse * matrices[pointer];
                        driver = new Driver { Index = pointer, ToMesh = toMesh, FromMesh = toMesh.inverse };
                        if (taperCenters != null)
                            driver.TaperCenter = inverse.MultiplyPoint3x4(taperCenters[pointer]);
                        drivers.Add(pointer, driver);
                    }
                    foreach (int id in ElementIds(hit))
                    {
                        if (!m_Targets.TryAdd(id, default)) continue;
                        var start = hit.Mesh.VertexPositionInMeshCoords(id);
                        var seam = new Seam();
                        if (shared == null || shared.Contains(id))
                            foreach (var plane in planes)
                                if (Mathf.Abs(plane.GetDistanceToPoint(start)) <= MeshMath.MaxCoplanarDistance)
                                    seam.Add(plane.normal);
                        corners.Add(new Corner
                        {
                            Id = id, Start = start, Driver = driver, Seam = seam,
                            Normal = hit.Kind == Element.Face ? hit.Face.normal : Vector3.zero
                        });
                    }
                }
                m_Corners = corners.ToArray();
                m_Drivers = drivers.Values.ToArray();
            }

            public bool ProjectFaces(Vector3 worldDelta, float grid)
            {
                bool changed = false;
                for (int i = 0; i < m_Corners.Length; ++i)
                {
                    ref var corner = ref m_Corners[i];
                    if (corner.Normal == Vector3.zero) continue;
                    var axis = corner.Driver.FromMesh.MultiplyVector(corner.Normal);
                    float scale = axis.magnitude;
                    float distance = scale > 0 ? MeshReshape.NormalDistance(worldDelta, axis / scale, grid) / scale : 0;
                    var offset = corner.Normal * distance;
                    changed |= !corner.Offset.Equals(offset);
                    corner.Offset = offset;
                }
                return changed;
            }

            public bool AcceptsSnap(Vector3 target)
            {
                // Only a single selected vertex uses the exact contact path.
                var corner = m_Corners[0];
                var delta = target - corner.Start;
                return corner.Seam.Constrain(delta) == delta;
            }

            public MeshReshape.Motion Apply(Matrix4x4 motion, bool project,
                Dictionary<(MMesh Mesh, int Id), VertexContact?> contacts, float taper)
            {
                m_Contacts?.Clear();
                bool translate = motion.GetColumn(0) == new Vector4(1, 0, 0, 0) &&
                    motion.GetColumn(1) == new Vector4(0, 1, 0, 0) && motion.GetColumn(2) == new Vector4(0, 0, 1, 0);
                foreach (var driver in m_Drivers)
                {
                    driver.LocalMotion = translate
                        ? Matrix4x4.Translate(driver.ToMesh.MultiplyVector(motion.GetColumn(3)))
                        : driver.ToMesh * motion * driver.FromMesh;
                    if (taper != 1) driver.LocalMotion *= ScaleAroundPivot(driver.TaperCenter, taper);
                }
                Moved = false;
                foreach (var corner in m_Corners)
                {
                    var delta = project && corner.Normal != Vector3.zero ? corner.Offset
                        : corner.Driver.LocalMotion.MultiplyPoint3x4(corner.Start) - corner.Start;
                    var position = corner.Start + corner.Seam.Constrain(delta);
                    if (project && contacts.Count > 0 && contacts.TryGetValue((m_Mesh, corner.Id), out var snap)
                        && snap is { } contact)
                    {
                        var offset = contact.Local - corner.Start;
                        if (corner.Seam.Constrain(offset) == offset)
                        {
                            position = contact.Local;
                            m_Contacts ??= new Dictionary<int, int?>();
                            m_Contacts[corner.Id] = contact.Mesh == m_Mesh && contact.Kind == Element.Vertex
                                ? contact.Id : (int?)null;
                            Moved = true;
                        }
                    }
                    Moved |= !corner.Start.Equals(position);
                    m_Targets[corner.Id] = (position, corner.Driver.Index);
                }
                return new MeshReshape.Motion(m_Targets, m_Contacts);
            }
        }
    }
}
