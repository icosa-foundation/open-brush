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

using com.google.apps.peltzer.client.model.util;
using UnityEngine;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace com.google.apps.peltzer.client.model.core
{
    public static class MeshMath
    {
        public static bool PreservesClosedVolume(MMesh source, MMesh candidate)
        {
            // Open surfaces are supported. Require a closed, consistently wound input before
            // treating a zero or reversed signed volume as evidence of a broken solid.
            if (!TryGetClosedVolume(source, out double before) || before == 0) return true;
            return TryGetClosedVolume(candidate, out double after) && after / before > 1e-6;
        }

        private static bool TryGetClosedVolume(MMesh mesh, out double volume)
        {
            volume = 0;
            var unmatched = new HashSet<(int, int)>();
            var edges = new HashSet<(int, int)>();
            var center = mesh.localBounds.center;
            foreach (var face in mesh.GetFaces())
            {
                var loop = face.vertexIds;
                if (loop.Count < 3) return false;
                var a = mesh.VertexPositionInMeshCoords(loop[0]) - center;
                for (int i = 0; i < loop.Count; ++i)
                {
                    int left = loop[i], right = loop[(i + 1) % loop.Count];
                    if (left == right || !edges.Add((left, right))) return false;
                    if (!unmatched.Remove((right, left))) unmatched.Add((left, right));
                    if (i == 0 || i == loop.Count - 1) continue;
                    var b = mesh.VertexPositionInMeshCoords(left) - center;
                    var c = mesh.VertexPositionInMeshCoords(right) - center;
                    volume += Vector3.Dot(a, Vector3.Cross(b, c));
                }
            }
            return unmatched.Count == 0;
        }

        public static Vector3 CalculateNormal(List<Vertex> vertices)
        {
            if (vertices.Count == 0) return Vector3.zero;
            // This uses Newell's method, which is proven to generate correct normal for any polygon.
            Vector3 normal = Vector3.zero;
            int count = vertices.Count;
            Vector3 thisPos = vertices[0].loc;
            Vector3 nextPos;
            for (int i = 0, next = 1; i < count; i++, next++)
            {
                // Note: this is cheaper than computing "next % count" at each iteration.
                next = (next == count) ? 0 : next;
                nextPos = vertices[next].loc;
                normal.x += (thisPos.y - nextPos.y) * (thisPos.z + nextPos.z);
                normal.y += (thisPos.z - nextPos.z) * (thisPos.x + nextPos.x);
                normal.z += (thisPos.x - nextPos.x) * (thisPos.y + nextPos.y);
                thisPos = nextPos;
            }
            return Math3d.Normalize(normal);
        }

        public static Vector3 CalculateNormal(ReadOnlyCollection<int> vertices, Dictionary<int, Vertex> verticesById)
        {
            if (vertices.Count == 0) return Vector3.zero;
            // This uses Newell's method, which is proven to generate correct normal for any polygon.
            Vector3 normal = Vector3.zero;
            int count = vertices.Count;
            Vector3 thisPos = verticesById[vertices[0]].loc;
            Vector3 nextPos;
            for (int i = 0, next = 1; i < count; i++, next++)
            {
                // Note: this is cheaper than computing "next % count" at each iteration.
                next = (next == count) ? 0 : next;
                nextPos = verticesById[vertices[next]].loc;
                normal.x += (thisPos.y - nextPos.y) * (thisPos.z + nextPos.z);
                normal.y += (thisPos.z - nextPos.z) * (thisPos.x + nextPos.x);
                normal.z += (thisPos.x - nextPos.x) * (thisPos.y + nextPos.y);
                thisPos = nextPos;
            }
            return Math3d.Normalize(normal);
        }

        public static Vector3 CalculateNormal(Vector3 v1, Vector3 v2, Vector3 v3)
        {
            // Note: we scale the vectors by 1000 before calculating the cross product because the vectors might be really
            // tiny, so the cross product and normalization might run into floating point errors causing the result
            // to be zero (bug). Pre-scaling the vectors by 1000 is mathematically equivalent, as we're normalizing
            // anyway.
            return Vector3.Cross((v1 - v2) * 1000f, (v1 - v3) * 1000f).normalized;
        }
    }
}
