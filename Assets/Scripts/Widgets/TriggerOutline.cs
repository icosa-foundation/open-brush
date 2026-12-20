// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using UnityEngine;

namespace TiltBrush
{
    internal static class TriggerOutline
    {
        private static Mesh s_Box;
        private static Mesh s_Sphere;
        private static Material s_Material;

        public static Renderer Create(Transform parent, bool sphere)
        {
            if (s_Material == null)
            {
                s_Material = new Material(Shader.Find("Unlit/Color")) { color = Color.cyan };
            }
            if (sphere && s_Sphere == null) { s_Sphere = BuildSphere(); }
            if (!sphere && s_Box == null) { s_Box = BuildBox(); }

            var outline = new GameObject("Trigger wireframe");
            outline.transform.SetParent(parent, false);
            outline.AddComponent<MeshFilter>().sharedMesh = sphere ? s_Sphere : s_Box;
            var renderer = outline.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = s_Material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return renderer;
        }

        private static Mesh BuildBox()
        {
            Vector3[] corners = new Vector3[8];
            int[] edges = new int[24];
            int next = 0;
            for (int i = 0; i < 8; i++)
            {
                corners[i] = new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1) - Vector3.one * .5f;
                for (int axis = 1; axis <= 4; axis <<= 1)
                {
                    if ((i & axis) != 0) { continue; }
                    edges[next++] = i;
                    edges[next++] = i | axis;
                }
            }
            Mesh mesh = new Mesh { name = "Trigger box", vertices = corners };
            mesh.SetIndices(edges, MeshTopology.Lines, 0);
            return mesh;
        }

        private static Mesh BuildSphere()
        {
            const int segments = 64;
            Vector3[] points = new Vector3[segments * 3];
            int[] edges = new int[points.Length * 2];
            for (int axis = 0; axis < 3; axis++)
            {
                for (int i = 0; i < segments; i++)
                {
                    float angle = i * 2 * Mathf.PI / segments;
                    int index = axis * segments + i;
                    points[index][axis] = .5f * Mathf.Cos(angle);
                    points[index][(axis + 1) % 3] = .5f * Mathf.Sin(angle);
                    edges[2 * index] = index;
                    edges[2 * index + 1] = axis * segments + (i + 1) % segments;
                }
            }
            Mesh mesh = new Mesh { name = "Trigger sphere", vertices = points };
            mesh.SetIndices(edges, MeshTopology.Lines, 0);
            return mesh;
        }
    }
}
