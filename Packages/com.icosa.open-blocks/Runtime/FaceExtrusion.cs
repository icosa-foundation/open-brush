// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace com.google.apps.peltzer.client.model.core
{
    public static class FaceExtrusion
    {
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

            var candidate = source.Clone();
            var operation = candidate.StartOperation();
            var cap = new List<int>(face.vertexIds.Count);
            var offset = face.normal * distance;
            foreach (var vertexId in face.vertexIds)
            {
                var point = source.VertexPositionInMeshCoords(vertexId);
                cap.Add(operation.AddVertexMeshSpace(point + offset).id);
            }
            operation.ModifyFace(faceId, cap, face.properties);
            for (int i = 0; i < cap.Count; ++i)
            {
                int next = (i + 1) % cap.Count;
                operation.AddFace(new List<int> { face.vertexIds[i], face.vertexIds[next], cap[next], cap[i] },
                    face.properties);
            }
            operation.Commit();
            candidate.RecalcBounds();
            return candidate;
        }
    }
}
