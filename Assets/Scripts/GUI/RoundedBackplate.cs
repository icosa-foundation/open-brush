// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    internal static class RoundedBackplate
    {
        internal static void Fit(Mesh mesh, float scale, float width, float height)
        {
            // The standard popup backing lies in XZ. Its vertices form two rounded
            // ends connected by straight edges. Translate each end without resizing it.
            var bounds = mesh.bounds;
            float inset = width - bounds.size.x * scale;
            float offset = ((height - inset) / scale - bounds.size.z) * .5f;
            var vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; ++i)
            {
                vertices[i].z += Mathf.Sign(vertices[i].z - bounds.center.z) * offset;
            }
            mesh.vertices = vertices;
            mesh.RecalculateBounds();
        }
    }
}
