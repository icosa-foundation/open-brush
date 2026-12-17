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
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

using com.google.apps.peltzer.client.model.core;

namespace com.google.apps.peltzer.client.model.util
{
    /// <summary>
    ///   Some 3d math utilities.
    ///   Adapted from: http://wiki.unity3d.com/index.php/3d_Math_functions .
    /// </summary>
    public class Math3d
    {

        public const float EPSILON = 0.0001f;

        public static IEnumerable<Vertex> ScaleVertices(IEnumerable<Vertex> vertices, Vector3 scale)
        {
            return vertices.Select(v => new Vertex(v.id, Vector3.Scale(v.loc, scale)));
        }

        public static bool IsConvex(Vector3 check, Vector3 prev, Vector3 next, Vector3 faceNormal)
        {
            return Vector3.Dot(MeshMath.CalculateNormal(prev, check, next), faceNormal) > 0;
        }

        public static bool AreColinear(Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a;
            var ac = c - a;
            // Match the original angular tolerance for either direction. Avoid
            // normalizing tiny edges, which Unity can round down to zero.
            return Vector3.Cross(ab, ac).sqrMagnitude <= 1e-10f * ab.sqrMagnitude * ac.sqrMagnitude;
        }

        public static bool TriangleContainsPoint(Vector3 a, Vector3 b, Vector3 c, Vector3 check)
        {
            Vector3 barycentricCoords = Bary(check, a, b, c);
            return (barycentricCoords.x >= 0.0f
                    && barycentricCoords.y >= 0.0f
                    && (barycentricCoords.x + barycentricCoords.y) <= 1.0f);
        }

        public static Vector3 Bary(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 v0 = b - a;
            Vector3 v1 = c - a;
            Vector3 v2 = point - a;
            float d00 = Vector3.Dot(v0, v0);
            float d01 = Vector3.Dot(v0, v1);
            float d11 = Vector3.Dot(v1, v1);
            float d20 = Vector3.Dot(v2, v0);
            float d21 = Vector3.Dot(v2, v1);
            float denom = d00 * d11 - d01 * d01;
            float v = (d11 * d20 - d01 * d21) / denom;
            float w = (d00 * d21 - d01 * d20) / denom;
            return new Vector3(v, w, 1.0f - v - w);
        }

        public static Quaternion Normalize(Quaternion q)
        {
            float mag = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return new Quaternion(q.x / mag, q.y / mag, q.z / mag, q.w / mag);
        }

        public static Vector3 Normalize(Vector3 vec)
        {
            Vector3 scaledVec = 1000000f * vec;
            // A collapsed face has no normal. NaN would bypass the area and
            // normal checks for open surfaces, which have no volume check.
            float magnitude = scaledVec.magnitude;
            return magnitude > 0 && magnitude < float.PositiveInfinity ? scaledVec / magnitude : Vector3.zero;
        }
    }
}
