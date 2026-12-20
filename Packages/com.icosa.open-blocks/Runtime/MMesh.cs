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

#undef MMESH_PARANOID_INTEGRITY_CHECK
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;

using System;
using System.Linq;
using com.google.apps.peltzer.client.model.util;
using com.google.apps.peltzer.client.serialization;

namespace com.google.apps.peltzer.client.model.core
{
    /// <summary>
    ///   An MMesh represents a mesh in the model. Named 'MMesh' to avoid ambiguity with Unity meshes. An MMesh is
    ///   what you normally think of as a mesh: a piece of geometry made of vertices, edges and faces.
    ///
    ///   Although not strictly enforced everywhere, a general principle is that once an MMesh is in the model,
    ///   it is immutable. Mutations of an MMesh actually consist of replacing it with a new MMesh that's the result
    ///   of the mutation. The fact that cloning an MMesh is relatively cheap makes that model viable.
    ///
    ///   The coordinates of the components of a mesh (vertices, normals, etc) are represented in what is called
    ///   Mesh Space, which is the private frame of reference of the mesh itself (not shared with other meshes
    ///   in the model). The offset and rotation properties of the mesh indicate how to convert from Mesh Space to
    ///   Model Space. For example, if a mesh has a vertex with coordinates (1, 2, 3) in Mesh Space, and the offset
    ///   of the mesh is (1000, 2000, 3000), then the position of that vertex in Model Space would be (1001, 2002, 3003).
    ///
    ///   Partial class is to allow GeometryOperation to be an inner class but have its own file.
    /// </summary>
    public partial class MMesh
    {
        /// <summary>
        /// For generating unique ids.
        /// </summary>
        private static readonly System.Random rand = new System.Random();

        // Max sizes. TODO(bug): Tune these and enforce them, temp value for now.
        public static readonly int MAX_FACES = 20000;

        /// <summary>
        /// Special group ID value meaning "no group".
        /// </summary>
        public const int GROUP_NONE = 0;

        /// <summary>
        /// ID of this MMesh in the model. See ChangeId() for notes on setting this.
        /// </summary>
        private int _id;

        /// <summary>
        /// Offset (position) of this MMesh in model space (for transforming coordinates from Mesh Space to Model Space).
        /// </summary>
        public Vector3 _offset;

        /// <summary>
        /// Rotation of this MMesh in model space (for transforming coordinates from Mesh Space to Model Space).
        /// </summary>
        public Quaternion _rotation = Quaternion.identity;

        private Dictionary<int, Vertex> verticesById;
        private bool m_SharedVertices;

        public bool SharesVertexPositions(MMesh other) => other != null && verticesById == other.verticesById;

        private void EnsureWritableVertices()
        {
            if (!m_SharedVertices) return;
            verticesById = new Dictionary<int, Vertex>(verticesById);
            m_SharedVertices = false;
        }
        private Dictionary<int, Face> facesById;
        private bool m_SharedFaces;

        private void EnsureWritableFaces()
        {
            if (!m_SharedFaces) return;
            facesById = new Dictionary<int, Face>(facesById);
            m_SharedFaces = false;
        }

        public bool SharesRenderData(MMesh other) => SharesVertexPositions(other) &&
            facesById == other.facesById && _offset.Equals(other._offset) && _rotation.Equals(other._rotation);

        // Only position-independent facts belong here. A clone shares the record
        // until an edit changes its vertex IDs or face loops.
        private sealed class TopologyInfo
        {
            internal bool? Closed;
            internal Dictionary<int, int> ShellByVertex;
            internal bool? FaceSizesValid;
        }

        private TopologyInfo m_Topology;
        private TopologyInfo Topology => m_Topology ??= new TopologyInfo();
        public bool SharesTopology(MMesh other) => other != null && Topology == other.Topology;
        internal bool HasClosedTopology => Topology.Closed ??= MeshMath.CheckClosedTopology(this);

        internal Dictionary<int, int> ShellByVertex =>
            Topology.ShellByVertex ??= MeshMath.FindSolidShells(this);

        // Connectivity survives a position-only edit. Volumes and origins belong
        // to one geometry revision and are reused across its drag samples.
        private Dictionary<int, MeshMath.Shell> m_SolidShells;
        internal Dictionary<int, MeshMath.Shell> SolidShells =>
            m_SolidShells ??= MeshMath.MeasureShells(this);

        private double? m_ClosedSixVolume;
        internal double ClosedSixVolume => m_ClosedSixVolume ??= MeshMath.CalculateClosedSixVolume(this);

        private void InvalidateVolumes()
        {
            m_ClosedSixVolume = null;
            m_SolidShells = null;
        }

        public string SerializationLimitError()
        {
            if (vertexCount > SerializationConsts.MAX_VERTICES_PER_MESH)
                return $"A Blocks mesh can contain at most {SerializationConsts.MAX_VERTICES_PER_MESH} vertices.";
            if (faceCount > SerializationConsts.MAX_FACES_PER_MESH)
                return $"A Blocks mesh can contain at most {SerializationConsts.MAX_FACES_PER_MESH} faces.";
            if (remixIds?.Count > SerializationConsts.MAX_REMIX_IDS_PER_MMESH)
                return $"A Blocks mesh can contain at most {SerializationConsts.MAX_REMIX_IDS_PER_MMESH} remix IDs.";
            if (!(Topology.FaceSizesValid ??= CheckFaceSizes()))
                return $"A Blocks face can contain at most {SerializationConsts.MAX_VERTICES_PER_FACE} vertices.";
            return null;
        }

        private bool CheckFaceSizes()
        {
            foreach (var face in facesById.Values)
                if (face.vertexIds.Count > SerializationConsts.MAX_VERTICES_PER_FACE) return false;
            return true;
        }

        public int vertexCount { get { return verticesById.Count; } }
        public int faceCount { get { return facesById.Count; } }

        /// <summary>
        /// Backing field for the reverse table. Null means "not materialized yet" - it will be lazily rebuilt from
        /// facesById on first access. Keeping this lazy means clones (undo snapshots, spatial index copies, menu
        /// previews, etc) don't pay the considerable memory cost (one HashSet per vertex) unless they are actually
        /// edited.
        /// </summary>
        private Dictionary<int, HashSet<int>> _reverseTable;

        /// <summary>
        /// Reverse table which provides vertex id to face id lookup - each vertex maps to the set of faces in which it is
        /// used.
        /// Until all mesh modification is fully converted to use GeometryOperation - http://bug the only safe way to
        /// use this data is by calling RecalcReverseTable
        /// Lazily rebuilt from face data on first access.
        /// </summary>
        public Dictionary<int, HashSet<int>> reverseTable
        {
            get
            {
                if (_reverseTable == null)
                {
                    RecalcReverseTable();
                }
                return _reverseTable;
            }
            set { _reverseTable = value; }
        }

        // Walking every spoke of a fan from its pole would scan the entire fan
        // for every edge. Iterate the smaller set and probe the other endpoint.
        // A face containing both vertices can still have them on a diagonal.
        internal (HashSet<int> candidates, HashSet<int> other) EdgeFaceCandidates(int a, int b)
        {
            var table = reverseTable;
            var left = table[a];
            var right = table[b];
            return left.Count <= right.Count ? (left, right) : (right, left);
        }

        /// <summary>
        /// Bounds of this mesh in model coordinates. NOT in mesh coordinates.
        /// </summary>
        public Bounds bounds { get; private set; }

        /// <summary>
        /// Bounds of this mesh in local Mesh coordinates.
        /// </summary>
        public Bounds localBounds { get; private set; }

        /// <summary>
        /// ID of the group to which this mesh belongs, or GROUP_NONE if this mesh is ungrouped.
        /// Meshes with the same groupId belong to the same group and stay together during
        /// selection/move/etc.
        /// </summary>
        public int groupId { get; set; }

        /// <summary>
        /// The IDs of the original assets that originated this mesh (for remixing attribution).
        /// When a set of meshes is imported from Zandria, this ID is set on each of the meshes.
        /// To cut down on garbage generation, null is used instead of the empty set if there
        /// is no attribution.
        /// </summary>
        public HashSet<string> remixIds { get; set; }

        // Read-only getters.
        public int id { get { return _id; } }

        public MMesh(int id, Vector3 offset, Quaternion rotation,
          Dictionary<int, Vertex> verticesById, Dictionary<int, Face> facesById,
          int groupId = GROUP_NONE, HashSet<string> remixIds = null)
        {
            Initialize(id, offset, rotation, verticesById, facesById, groupId, remixIds);
            RecalcBounds();
            // The reverse table is built lazily on first access.
        }

        public MMesh(int id, Vector3 offset, Quaternion rotation,
          Dictionary<int, Vertex> verticesById, Dictionary<int, Face> facesById,
          Bounds bounds, Bounds localBounds, Dictionary<int, HashSet<int>> reverseTable, int groupId = GROUP_NONE,
          HashSet<string> remixIds = null)
        {
            Initialize(
                id, offset, rotation, verticesById, facesById,
                groupId, remixIds
            );
            this.bounds = bounds;
            this.localBounds = localBounds;
            // May be null, in which case the reverse table is lazily rebuilt on first access.
            _reverseTable = reverseTable;
        }

        public MMesh(int id, Vector3 offset, Quaternion rotation,
            List<Vector3> verts, List<List<int>> faces, List<FaceProperties> faceProperties)
        {
            Dictionary<int, Vertex> vDict = verts.Select((vec, idx) =>
                new { vec, idx }).ToDictionary(v => v.idx, v => new Vertex(v.idx, v.vec)
            );
            Dictionary<int, Face> fDict = faces.Select((idxs, idx) =>
                new { idxs, idx }).ToDictionary(f => f.idx, f =>
                    new Face(
                        f.idx,
                        f.idxs.AsReadOnly(),
                        vDict,
                        faceProperties[f.idx]
                    ));
            Initialize(id, offset, rotation, vDict, fDict);
            RecalcBounds();
            // The reverse table is built lazily on first access.
        }

        private void Initialize(int id, Vector3 offset, Quaternion rotation,
          Dictionary<int, Vertex> verticesById, Dictionary<int, Face> facesById,
          int groupId = GROUP_NONE,
          HashSet<string> remixIds = null)
        {
            _id = id;
            this._offset = offset;
            this._rotation = rotation;
            this.verticesById = verticesById;
            this.facesById = facesById;
            this.groupId = groupId;
            this.remixIds = remixIds;
        }

        /// <summary>
        ///   Deep copy of Mesh.
        /// </summary>
        /// <returns>The copy.</returns>
        public MMesh Clone() => CloneWithNewIdAndGroup(id, groupId);

        // The import origin averages all mesh offsets. Preserve the slot and pose
        // when removing geometry so the surviving parts stay put after reload.
        public MMesh EmptyCopy() => new MMesh(id, offset, rotation, new Dictionary<int, Vertex>(),
            new Dictionary<int, Face>(), groupId, remixIds);

        /// <summary>
        ///   Deep copy of Mesh while updating the id.
        ///   This preserves the remixId.
        /// </summary>
        /// <returns>The copy.</returns>
        public MMesh CloneWithNewId(int newId)
        {
            return CloneWithNewIdAndGroup(newId, groupId);
        }

        /// <summary>
        ///   Deep copy of Mesh while updating the id and group ID.
        ///   This preserves the remixId.
        /// </summary>
        /// <returns>The copy.</returns>
        public MMesh CloneWithNewIdAndGroup(int newId, int newGroupId) =>
            CopyRevision(newId, newGroupId, shareVertices: false);

        // Group edits change no geometry. A later paint gets its own face
        // dictionary and a geometry operation detaches before writing normals.
        public MMesh WithGroup(int newGroupId) => groupId == newGroupId ? this :
            CopyRevision(id, newGroupId, shareVertices: true, shareFaces: true);

        // An RGB material entering or leaving the vertex-colour batch needs a
        // fresh display mesh without copying any of its geometry.
        public MMesh WithUpdatedMaterial() => CopyRevision(id, groupId, shareVertices: true, shareFaces: true);

        private MMesh CopyRevision(int newId, int newGroupId, bool shareVertices, bool shareFaces = false)
        {
            if (shareVertices) m_SharedVertices = true;
            if (shareFaces) m_SharedFaces = true;
            return new MMesh(newId,
              _offset,
              _rotation,
              shareVertices ? verticesById : new Dictionary<int, Vertex>(verticesById),
              shareFaces ? facesById : new Dictionary<int, Face>(facesById),
              bounds,
              localBounds,
              /* reverseTable */ null,
              newGroupId,
              remixIds == null ? null : new HashSet<string>(remixIds))
            {
                m_SharedVertices = shareVertices,
                m_SharedFaces = shareFaces,
                m_Topology = Topology,
                m_ClosedSixVolume = this.m_ClosedSixVolume
            };
        }

        // Return null for an unchanged paint sample. A material change preserves
        // normals, topology and volume, including on warped faces.
        public MMesh Paint(int materialId, int? faceId = null)
        {
            MMesh painted = null;
            if (faceId.HasValue) PaintFace(GetFace(faceId.Value), materialId, ref painted);
            else foreach (var face in facesById.Values) PaintFace(face, materialId, ref painted);
            return painted;
        }

        // All symmetric hits on this mesh refer to the same revision. Copy its
        // face table only once, even when each pointer has a different colour.
        public MMesh PaintFaces(IReadOnlyDictionary<int, int> materials)
        {
            MMesh painted = null;
            foreach (var entry in materials)
                PaintFace(GetFace(entry.Key), entry.Value, ref painted);
            return painted;
        }

        private void PaintFace(Face face, int materialId, ref MMesh painted)
        {
            if (face.properties.materialId == materialId) return;
            painted ??= CopyRevision(id, groupId, shareVertices: true);
            painted.facesById[face.id] = new Face(face.id, face.vertexIds, face.normal,
                new FaceProperties(materialId));
        }

        /// <summary>
        /// Bake a mesh-space transform into a new revision without sharing cached
        /// triangulation or normals. The caller supplies the new native pose.
        /// </summary>
        public MMesh CloneTransformed(Matrix4x4 motion, int newId, int newGroupId, Vector3 newOffset,
            Quaternion newRotation, Func<Face, int> mapMaterial = null)
        {
            var vertices = new Dictionary<int, Vertex>(vertexCount);
            foreach (var vertex in verticesById.Values)
                vertices.Add(vertex.id, new Vertex(vertex.id, motion.MultiplyPoint3x4(vertex.loc)));

            bool mirrored = motion.determinant < 0;
            var faces = new Dictionary<int, Face>(faceCount);
            foreach (var face in facesById.Values)
            {
                var winding = face.vertexIds;
                if (mirrored && winding.Count > 2)
                {
                    var reversed = new int[winding.Count];
                    if (winding.Count <= 4)
                    {
                        // Keep the first ear so a warped quad retains its diagonal.
                        reversed[0] = winding[0];
                        for (int i = 1; i < winding.Count; i++) reversed[i] = winding[winding.Count - i];
                    }
                    else
                    {
                        // Ear clipping starts with the last vertex as the fan anchor.
                        // Preserve it so convex n-gons keep every preview diagonal.
                        int anchor = winding.Count - 1;
                        reversed[anchor] = winding[anchor];
                        for (int i = 0; i < anchor; i++) reversed[i] = winding[anchor - 1 - i];
                    }
                    winding = Array.AsReadOnly(reversed);
                }
                var properties = mapMaterial == null ? face.properties : new FaceProperties(mapMaterial(face));
                faces.Add(face.id, new Face(face.id, winding, vertices, properties));
            }
            return new MMesh(newId, newOffset, newRotation, vertices, faces, newGroupId,
                remixIds == null ? null : new HashSet<string>(remixIds))
            {
                // Only reflection changes loop order. Reversing every loop
                // together preserves closure and the number of corners.
                m_Topology = mirrored
                    ? new TopologyInfo { Closed = Topology.Closed, FaceSizesValid = Topology.FaceSizesValid }
                    : Topology
            };
        }

        /// <summary>
        ///   Changes the ID of this mesh. USE WITH GREAT CARE.
        ///   Tools, the model, the undo/redo stacks and who knows what else might be holding a reference to the
        ///   previous ID, these will all become corrupt and throw exceptions if you change this without updating
        ///   them.
        ///   This should probably only be used where a mesh has not yet been added to the model, and we're just
        ///   updating the mesh's ID because it would collide with an existing ID.
        /// </summary>
        public void ChangeId(int newId)
        {
            _id = newId;
        }

        /// <summary>
        ///   Changes the Group ID of this mesh. Much safer than ChangeId above, but still read the commentary for
        ///   that method and take care when using this method.
        /// </summary>
        public void ChangeGroupId(int newGroupId)
        {
            groupId = newGroupId;
        }

        /// <summary>
        /// Changes the remix IDs of this mesh to be the (single) remix ID given.
        /// </summary>
        /// <param name="remixId">The new remixId to set, or null to mean none.</param>
        public void ChangeRemixId(string remixId)
        {
            if (remixId == null)
            {
                remixIds = null;
            }
            else
            {
                if (remixIds == null)
                {
                    remixIds = new HashSet<string>();
                }
                else
                {
                    remixIds.Clear();
                }
                remixIds.Add(remixId);
            }
        }

        private bool operationInProgress = false;

        /// <summary>
        /// Starts a GeometryOperation targeting this mesh.
        /// </summary>
        public GeometryOperation StartOperation()
        {
#if UNITY_EDITOR
      // It may be possible to OT geometry ops someday, in which case this restriction won't be necessary
      if (operationInProgress) {
        throw new Exception("Attempted to start an operation on mesh " + id + " when one is already in progress");
      }
#endif
            operationInProgress = true;
            return new GeometryOperation(this);
        }

        // Reset operationInProgress bit
        private void FinishOperation()
        {
            operationInProgress = false;
#if MMESH_PARANOID_INTEGRITY_CHECK
        CheckReverseTableIntegrity();
#endif
        }

        /// <summary>
        ///   Get the bounds for this mesh.
        /// </summary>
        /// <returns>The bounds, in model (ie: world) coordinates.</returns>
        public Bounds GetBounds()
        {
            return bounds;
        }

        /// <summary>
        ///   Get the local bounds for this mesh.
        /// </summary>
        /// <returns>The bounds, in mesh coordinates.</returns>
        public Bounds GetLocalBounds()
        {
            return localBounds;
        }

        /// <summary>
        ///   Calculates and returns the bounds of a face in this mesh, in model space.
        /// </summary>
        public Bounds CalculateFaceBoundsInModelSpace(int faceId)
        {
            Face face;
            if (!facesById.TryGetValue(faceId, out face))
            {
                throw new Exception("Tried to get bounds for non-existent face");
            }

            var min = Vector3.positiveInfinity;
            var max = Vector3.negativeInfinity;
            foreach (int vertexId in face.vertexIds)
            {
                var position = MeshCoordsToModelCoords(verticesById[vertexId].loc);
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
            }
            return FromExtrema(min, max);
        }

        private static Bounds FromExtrema(Vector3 min, Vector3 max) =>
            new Bounds((min + max) * 0.5f, max - min);

        /// <summary>
        ///   Get the position of the given vertex id in model coordinates.
        /// </summary>
        public Vector3 VertexPositionInModelCoords(int vertexId)
        {
            return ToModelCoords(verticesById[vertexId]);
        }

        /// <summary>
        ///   Get the position of the given vertex id in mesh coordinates.
        /// </summary>
        public Vector3 VertexPositionInMeshCoords(int vertexId)
        {
            return verticesById[vertexId].loc;
        }

        public Vertex GetVertex(int vertexId)
        {
            return verticesById[vertexId];
        }

        /// <summary>
        /// Get vertex ids to iterate over.
        /// Returned as dictionary key collection for efficiency.
        /// </summary>
        public Dictionary<int, Vertex>.KeyCollection GetVertexIds()
        {
            return verticesById.Keys;
        }

        /// <summary>
        /// Returns whether the mesh contains a vertex with the given id.
        /// </summary>
        public bool HasVertex(int id)
        {
            return verticesById.ContainsKey(id);
        }

        /// <summary>
        /// Get vertices to iterate over.
        /// Returned as dictionary key collection for efficiency.
        /// </summary>
        public Dictionary<int, Vertex>.ValueCollection GetVertices()
        {
            return verticesById.Values;
        }

        /// <summary>
        /// Get vertex ids to iterate over.
        /// Returned as dictionary key collection for efficiency.
        /// </summary>
        public Dictionary<int, Face>.KeyCollection GetFaceIds()
        {
            return facesById.Keys;
        }

        /// <summary>
        /// Returns whether the mesh contains a face with the given id.
        /// </summary>
        public bool HasFace(int id)
        {
            return facesById.ContainsKey(id);
        }

        /// <summary>
        /// Get faces to iterate over.
        /// Returned as dictionary key collection for efficiency.
        /// </summary>
        public Dictionary<int, Face>.ValueCollection GetFaces()
        {
            return facesById.Values;
        }

        internal Vector3 CalculateLoopNormal(ReadOnlyCollection<int> loop) =>
            MeshMath.CalculateNormal(loop, verticesById);

        /// <summary>
        /// Gets the face with the supplied id.
        /// </summary>
        public Face GetFace(int id)
        {
            return facesById[id];
        }

        /// <summary>
        /// Tries to get the face with the supplied id.
        /// </summary>
        public bool TryGetFace(int id, out Face outFace)
        {
            return facesById.TryGetValue(id, out outFace);
        }

        /// <summary>
        /// Converts an arbitrary point in model space to this mesh's coordinate system.
        /// </summary>
        /// <param name="pointInModelSpace">Some point in model space.</param>
        /// <returns>Same point, but in mesh space.</returns>
        public Vector3 ModelCoordsToMeshCoords(Vector3 pointInModelSpace)
        {
            return Quaternion.Inverse(_rotation) * (pointInModelSpace - offset);
        }

        /// <summary>
        ///   Get the position of the given vertex in model coordinates.
        /// </summary>
        private Vector3 ToModelCoords(Vertex vertex)
        {
            return (_rotation * vertex.loc) + offset;
        }

        /// <summary>
        ///   Get the position of the given mesh-space position in model coordinates.
        /// </summary>
        public Vector3 MeshCoordsToModelCoords(Vector3 loc)
        {
            return (_rotation * loc) + offset;
        }

        /// <summary>
        ///   Recalculate the bounds for this mesh.  Should be called whenever any of the vertices move.
        ///   This is more efficient than Unity's default bounds calculation, as it can avoid calculating the center
        ///   and size until the end of the operation (whereas Unity's contract requires correct state after each
        ///   encapsulation).
        /// </summary>
        public void RecalcBounds()
        {
            InvalidateVolumes();
            bounds = MeasureBounds(_offset, _rotation, out var local);
            localBounds = local;
        }

        private Bounds MeasureBounds(Vector3 translation, Quaternion orientation, out Bounds local)
        {
            if (verticesById.Count == 0)
            {
                local = default;
                return new Bounds(translation, Vector3.zero);
            }

            // Use an exact check. Even a small rotation can change the extremal
            // vertex of a long part. Both signs of the identity are equivalent.
            bool rotated = orientation.x != 0 || orientation.y != 0 || orientation.z != 0;
            var basis = rotated ? Matrix4x4.Rotate(orientation) : Matrix4x4.identity;
            var min = Vector3.positiveInfinity;
            var max = Vector3.negativeInfinity;
            var localMin = min;
            var localMax = max;
            foreach (var vertex in verticesById.Values)
            {
                var point = vertex.loc;
                localMin = Vector3.Min(localMin, point);
                localMax = Vector3.Max(localMax, point);
                if (!rotated) continue;
                var transformed = basis.MultiplyVector(point);
                min = Vector3.Min(min, transformed);
                max = Vector3.Max(max, transformed);
            }
            local = FromExtrema(localMin, localMax);
            // Translation preserves ordering. Apply it once to each endpoint.
            return rotated ? FromExtrema(min + translation, max + translation)
                : FromExtrema(localMin + translation, localMax + translation);
        }

        /// <summary>
        ///   Calculate the bounds for this mesh, applying an additional offset and rotation on top of the mesh's current
        ///   offset and rotation.
        /// </summary>
        public Bounds CalculateBounds(Vector3 additionalOffset, Quaternion additionalRotation)
        {
            Vector3 totalOffset = this.offset + additionalOffset;
            Quaternion totalRotation = Math3d.Normalize(this._rotation * additionalRotation);

            return MeasureBounds(totalOffset, totalRotation, out _);
        }

        /// <summary>
        /// Recalculates the reverse table - a table that maps vertices to faces.
        /// Until all geometry modification has been converted to GeometryOperation, calling this is the only way to
        /// ensure that the reverse table is accurate.  After the GeometryOperation transition is done, the reverse table
        /// should always be valid and this can likely be deprecated as an external method.
        /// </summary>
        public void RecalcReverseTable()
        {
            if (_reverseTable == null) _reverseTable = new Dictionary<int, HashSet<int>>(verticesById.Count);
            else _reverseTable.Clear();
            foreach (Face face in facesById.Values)
            {
                for (int i = 0; i < face.vertexIds.Count; i++)
                {
                    int curVert = face.vertexIds[i];
                    HashSet<int> faceIds;
                    if (!_reverseTable.TryGetValue(curVert, out faceIds))
                    {
                        faceIds = new HashSet<int>();
                        _reverseTable[curVert] = faceIds;
                    }
                    faceIds.Add(face.id);
                }
            }
        }

        /// <summary>
        /// Debug utility that prints the reverse table to console.
        /// Don't commit code that calls this.
        /// </summary>
        public void PrintReverseTable()
        {
            Debug.Log("Mesh " + id + " Reverse Table:");
            foreach (int vertId in reverseTable.Keys)
            {
                String line = vertId + ": [";
                foreach (int faceId in reverseTable[vertId])
                {
                    line += faceId + ", ";
                }
                line += "]";
                Debug.Log(line);
            }
        }

        /// <summary>
        /// Debug utility that prints all vertices to console.
        /// Don't commit code that calls this.
        /// </summary>
        public void PrintVerts()
        {
            Debug.Log("Mesh " + id + " Vertices");
            foreach (int vertId in verticesById.Keys)
            {
                Debug.Log("  " + vertId + ": " + verticesById[vertId].loc.ToString());
            }
        }

        /// <summary>
        /// Debug utility that prints all faces vertex ids to console.
        /// Don't commit code that calls this.
        /// </summary>
        public void PrintFaces()
        {
            Debug.Log("Mesh " + id + " Faces");
            foreach (int faceId in facesById.Keys)
            {
                String faceString = "  " + faceId + ": [";
                for (int i = 0; i < facesById[faceId].vertexIds.Count; i++)
                {
                    faceString += facesById[faceId].vertexIds[i] + ", ";
                }
                faceString += "]";
                Debug.Log(faceString);
            }
        }

        /// <summary>
        /// Generates a new ID that does not refer to any existing face.
        /// </summary>
        /// <returns>A new face id.</returns>
        public int GenerateFaceId()
        {
            int faceId;
            do
            {
                faceId = rand.Next();
            } while (facesById.ContainsKey(faceId));
            return faceId;
        }

        /// <summary>
        /// Generates a new ID that does not refer to any existing face.
        /// </summary>
        /// <returns>A new face id.</returns>
        public int GenerateFaceId(HashSet<int> excludedIds)
        {
            int faceId;
            do
            {
                faceId = rand.Next();
            } while (facesById.ContainsKey(faceId) || excludedIds.Contains(faceId));
            return faceId;
        }

        /// <summary>
        /// Generates a new ID that does not refer to any existing vertex.
        /// </summary>
        /// <returns>A new vertex id.</returns>
        public int GenerateVertexId()
        {
            int vertexId;
            do
            {
                vertexId = rand.Next();
            } while (verticesById.ContainsKey(vertexId));
            return vertexId;
        }

        /// <summary>
        /// Generates a new ID that does not refer to any existing vertex.
        /// </summary>
        /// <returns>A new vertex id.</returns>
        public int GenerateVertexId(HashSet<int> excludedIds)
        {
            int vertexId;
            do
            {
                vertexId = rand.Next();
            } while (verticesById.ContainsKey(vertexId) || excludedIds.Contains(vertexId));
            return vertexId;
        }

        public static void MoveMMesh(MMesh mesh, Vector3 positionDelta, Quaternion rotDelta)
        {
            mesh._offset += positionDelta;
            mesh._rotation = Math3d.Normalize(mesh._rotation * rotDelta);
            mesh.RecalcBounds();
        }

        public Vector3 offset
        {
            get
            {
                return _offset;
            }
            set
            {
                Vector3 old = _offset;
                _offset = value;
                bounds = new Bounds(bounds.center + (_offset - old), bounds.size);
            }
        }

        public Quaternion rotation
        {
            get
            {
                return _rotation;
            }
            set
            {
                _rotation = Math3d.Normalize(value);
                RecalcBounds();
            }
        }

        public Matrix4x4 GetTransform()
        {
            return Matrix4x4.TRS(_offset, _rotation, Vector3.one);
        }

        // Only called while loading, before this revision can be shared.
        internal void RestoreMaterial(int faceId, int materialId)
        {
            var face = facesById[faceId];
            facesById[faceId] = new Face(face.id, face.vertexIds, face.normal, new FaceProperties(materialId));
        }

        /// <summary>
        /// Writes to PolySerializer.
        /// </summary>
        public void Serialize(PolySerializer serializer) => Serialize(serializer, null);

        internal void Serialize(PolySerializer serializer, Dictionary<int, int> fallbacks)
        {
            serializer.StartWritingChunk(SerializationConsts.CHUNK_MMESH);
            serializer.WriteInt(_id);
            PolySerializationUtils.WriteVector3(serializer, offset);
            PolySerializationUtils.WriteQuaternion(serializer, rotation);
            serializer.WriteInt(groupId);

            // Write vertices.
            serializer.WriteCount(verticesById.Count);
            foreach (Vertex v in verticesById.Values)
            {
                serializer.WriteInt(v.id);
                PolySerializationUtils.WriteVector3(serializer, v.loc);
            }

            // Write faces.
            serializer.WriteCount(facesById.Count);
            foreach (Face face in facesById.Values)
            {
                serializer.WriteInt(face.id);
                int material = face.properties.materialId;
                serializer.WriteInt(fallbacks != null && fallbacks.TryGetValue(material, out int fallback)
                    ? fallback : material);
                PolySerializationUtils.WriteIntList(serializer, face.vertexIds);
                // Repeat the face normal for backwards compatability. Written inline (same format as
                // WriteVector3List) to avoid allocating a temporary list per face.
                serializer.WriteCount(face.vertexIds.Count);
                for (int i = 0; i < face.vertexIds.Count; i++)
                {
                    PolySerializationUtils.WriteVector3(serializer, face.normal);
                }

                // DEPRECATED: Write holes.
                serializer.WriteCount(0);
            }
            serializer.FinishWritingChunk(SerializationConsts.CHUNK_MMESH);

            // If we have any remix IDs, also write a remix info chunk.
            // As per the design of the file format, this chunk will be automatically skipped by older versions
            // that don't expect remix IDs in the file.
            if (remixIds != null)
            {
                serializer.StartWritingChunk(SerializationConsts.CHUNK_MMESH_EXT_REMIX_IDS);
                PolySerializationUtils.WriteStringSet(serializer, remixIds);
                serializer.FinishWritingChunk(SerializationConsts.CHUNK_MMESH_EXT_REMIX_IDS);
            }
        }

        public int GetSerializedSizeEstimate()
        {
            int estimate = 256;  // Headers, offset, rotation, group ID, overhead.
            estimate += 8 + verticesById.Count * 16;  // count + (1 int + 3 floats) per vertex.
            foreach (Face face in facesById.Values)
            {
                estimate += 32;  // ID, material ID, headers.
                estimate += 8 + face.vertexIds.Count * 4;  // count + 1 int per vertex ID
                estimate += 8 + face.vertexIds.Count * 12;  // count + 3 floats per normal
            }
            if (remixIds != null)
            {
                estimate += 32; // list header overhead
                foreach (string remixId in remixIds)
                {
                    estimate += 4 + remixId.Length;
                }
            }
            return estimate;
        }

        private void CheckReverseTableIntegrity()
        {
            foreach (int vertId in reverseTable.Keys)
            {
                if (!HasVertex(vertId))
                {
                    throw new Exception("Vert id " + vertId + " in reverse table does not exist in the mesh");
                }
                foreach (int faceId in reverseTable[vertId])
                {
                    if (!HasFace(faceId))
                    {
                        throw new Exception("Face id " + faceId + " in reverse table does not exist in the mesh");
                    }
                }
            }
            foreach (int vertId in verticesById.Keys)
            {
                if (!reverseTable.ContainsKey(vertId))
                {
                    throw new Exception("Vert id " + vertId + " in mesh is not in reverse table");
                }
            }
            foreach (Face face in facesById.Values)
            {
                foreach (int vertId in face.vertexIds)
                {
                    if (!reverseTable[vertId].Contains(face.id))
                    {
                        throw new Exception("Face id " + face.id + " in mesh is not in reverse table for vert " + vertId);
                    }
                }
            }
        }

        // Reads from PolySerializer.
        public MMesh(PolySerializer serializer)
        {
            serializer.StartReadingChunk(SerializationConsts.CHUNK_MMESH);
            _id = serializer.ReadInt();
            _offset = PolySerializationUtils.ReadVector3(serializer);
            _rotation = PolySerializationUtils.ReadQuaternion(serializer);
            groupId = serializer.ReadInt();

            verticesById = new Dictionary<int, Vertex>();
            facesById = new Dictionary<int, Face>();

            // Read vertices.
            int vertexCount = serializer.ReadCount(0, SerializationConsts.MAX_VERTICES_PER_MESH, "vertexCount");
            for (int i = 0; i < vertexCount; i++)
            {
                int vertexId = serializer.ReadInt();
                Vector3 vertexLoc = PolySerializationUtils.ReadVector3(serializer);
                verticesById[vertexId] = new Vertex(vertexId, vertexLoc);
            }

            // Read faces.
            int faceCount = serializer.ReadCount(0, SerializationConsts.MAX_FACES_PER_MESH, "faceCount");
            for (int i = 0; i < faceCount; i++)
            {
                int faceId = serializer.ReadInt();
                int materialId = serializer.ReadInt();
                List<int> vertexIds =
                  PolySerializationUtils.ReadIntList(serializer, 0, SerializationConsts.MAX_VERTICES_PER_FACE, "vertexIds");

                // Face recomputes the normal from the polygon. Older files can also
                // contain deprecated hole lists. Neither needs a temporary array.
                const int normalBytes = 3 * sizeof(float);
                serializer.SkipFixedList(SerializationConsts.MAX_VERTICES_PER_FACE, normalBytes, "normals");
                int holeCount = serializer.ReadCount(0, SerializationConsts.MAX_HOLES_PER_FACE, "holes");
                for (int j = 0; j < holeCount; j++)
                {
                    serializer.SkipFixedList(SerializationConsts.MAX_VERTICES_PER_HOLE, sizeof(int), "hole vertexIds");
                    serializer.SkipFixedList(SerializationConsts.MAX_VERTICES_PER_HOLE, normalBytes, "hole normals");
                }

                facesById[faceId] = new Face(faceId, vertexIds.AsReadOnly(), verticesById, new FaceProperties(materialId));
            }
            // ReadIntList already checked the serialized limit on every loop.
            Topology.FaceSizesValid = true;

            serializer.FinishReadingChunk(SerializationConsts.CHUNK_MMESH);

            // If the remix IDs chunk is present (it's optional), read it.
            if (serializer.GetNextChunkLabel() == SerializationConsts.CHUNK_MMESH_EXT_REMIX_IDS)
            {
                serializer.StartReadingChunk(SerializationConsts.CHUNK_MMESH_EXT_REMIX_IDS);
                remixIds = PolySerializationUtils.ReadStringSet(serializer, 0, SerializationConsts.MAX_REMIX_IDS_PER_MMESH,
                  "remixIds");
                serializer.FinishReadingChunk(SerializationConsts.CHUNK_MMESH_EXT_REMIX_IDS);
            }
            else
            {
                // No remix IDs present in file.
                remixIds = null;
            }

            // Some imports contain orphan vertices. Remove them before computing
            // bounds, without materializing the reverse table for catalog previews.
            HashSet<int> usedVerts = new HashSet<int>();
            foreach (Face face in facesById.Values)
            {
                for (int i = 0; i < face.vertexIds.Count; i++)
                {
                    usedVerts.Add(face.vertexIds[i]);
                }
            }
            List<int> orphanVerts = null;
            foreach (Vertex vert in verticesById.Values)
            {
                if (!usedVerts.Contains(vert.id))
                {
                    if (orphanVerts == null) orphanVerts = new List<int>();
                    orphanVerts.Add(vert.id);
                }
            }
            if (orphanVerts != null)
            {
                foreach (int vertId in orphanVerts)
                {
                    verticesById.Remove(vertId);
                }
            }
            RecalcBounds();
        }

        // Test method.
        public void SetBoundsForTest(Bounds bounds)
        {
            this.bounds = bounds;
        }
    }
}
