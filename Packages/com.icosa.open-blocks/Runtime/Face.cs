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

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using com.google.apps.peltzer.client.model.render;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{
    /// <summary>
    ///   A polygonal face of a MMesh.  Vertices must be specified in clockwise
    ///   order.  Edges may not cross.  Each Vertex must have a normal relative
    ///   to this face.
    /// </summary>
    public class Face
    {
        public int id { get; }
        public ReadOnlyCollection<int> vertexIds { get; }
        public Vector3 normal { get; }
        public FaceProperties properties { get; }

        public Face(int id, ReadOnlyCollection<int> vertexIds, Vector3 normal, FaceProperties properties)
        {
            this.id = id;
            this.vertexIds = vertexIds;
            this.normal = normal;
            this.properties = properties;
        }

        public Face(int id, ReadOnlyCollection<int> vertexIds, Dictionary<int, Vertex> vertices, FaceProperties properties)
            : this(id, vertexIds, MeshMath.CalculateNormal(vertexIds, vertices), properties) { }

        public static Face FaceWithPendingNormal(int id, ReadOnlyCollection<int> vertexIds, FaceProperties properties)
            => new Face(id, vertexIds, Vector3.zero, properties);

        public static Face FaceWithPendingNormal(int id, List<Vertex> vertices, FaceProperties properties)
            => FaceWithPendingNormal(id, vertices.ConvertAll(vertex => vertex.id).AsReadOnly(), properties);

        internal Face WithRecalculatedNormal(Dictionary<int, Vertex> vertices)
        {
            var updated = MeshMath.CalculateNormal(vertexIds, vertices);
            return updated.Equals(normal) ? this : new Face(id, vertexIds, updated, properties);
        }

        public List<Triangle> GetTriangulation(MMesh mesh) => FaceTriangulator.TriangulateFace(mesh, this);
        public Face Clone() => new Face(id, vertexIds, normal, properties);
    }
}
