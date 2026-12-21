// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    // Shared batched 3D geometry. Real tubes give both eyes the same depth cues.
    internal sealed class RigLines
    {
        readonly List<Vector3> pts = new List<Vector3>();
        readonly List<int> faces = new List<int>();
        readonly Mesh mesh;
        internal readonly GameObject obj;
        internal readonly Material material;
        public RigLines(Transform parent, string name, Color tint, bool xray = false)
        {
            obj = RigLab.Element(parent, name, Vector3.zero);
            mesh = new Mesh { name = name };
            mesh.MarkDynamic();
            obj.AddComponent<MeshFilter>().sharedMesh = mesh;
            // Use the stock stereo-capable, alpha-blended overlay pass so selected
            // joints remain orange even on a bright costume.
            var overlay = xray ? Shader.Find("Unlit/FullScreenOverlay") : null;
            var ghost = xray && !overlay ? Shader.Find("Custom/ToolGhost") : null;
            if (overlay)
            {
                material = new Material(overlay) { color = tint, renderQueue = 3970 };
            }
            else if (ghost)
            {
                material = new Material(ghost) { color = tint };
                material.SetFloat("_GridDensity", 0);
                material.SetFloat("_FresnelStrength", 0);
            }
            else
                material = RigLab.Flat(tint);
            var renderer = obj.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
        public void Tube(Vector3 a, Vector3 b, float start, float end = -1, int sides = 5)
        {
            if (end < 0)
                end = start;
            var axis = (b - a).normalized;
            if (axis.sqrMagnitude < .01f)
                return;
            var u = Vector3.Cross(axis, Mathf.Abs(axis.y) > .91f ? Vector3.right : Vector3.up).normalized;
            var v = Vector3.Cross(axis, u);
            int first = pts.Count;
            for (int i = 0; i < sides; i++)
            {
                float angle = i * 2 * Mathf.PI / sides;
                var d = u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
                pts.Add(a + d * start);
                pts.Add(b + d * end);
                int s = first + i * 2, t = first + ((i + 1) % sides) * 2;
                faces.Add(s);
                faces.Add(t);
                faces.Add(t + 1);
                faces.Add(s);
                faces.Add(t + 1);
                faces.Add(s + 1);
            }
        }
        public void Dot(Vector3 p, float size)
        {
            Tube(p, p + Vector3.up * size, size, 0, 7);
            Tube(p, p - Vector3.up * size, size, 0, 7);
        }
        public void Ring(Vector3 center, Vector3 u, Vector3 v, float radius, float thickness)
        {
            var start = center + u * radius;
            for (int i = 1; i <= 48; i++)
            {
                float w = i * Mathf.PI / 24;
                var end = center + (u * Mathf.Cos(w) + v * Mathf.Sin(w)) * radius;
                Tube(start, end, thickness);
                start = end;
            }
        }
        public void Flush()
        {
            mesh.Clear();
            if (pts.Count > 65534)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(pts);
            mesh.SetTriangles(faces, 0);
            pts.Clear();
            faces.Clear();
        }
    }
}
