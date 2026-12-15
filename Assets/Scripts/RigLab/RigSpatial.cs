// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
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

    public sealed class RigBall : UIComponent
    {
        RigLines globe, arrow;
        Vector3 previous;
        bool dragging;
        protected override void Awake()
        {
            m_DescriptionText = RigText.Pick("Wind direction · Drag", "风向  ·  按住并拖动");
            m_HoldFocus = true;
            base.Awake();
            globe = new RigLines(transform, "Wind globe", Color.gray);
            arrow = new RigLines(transform, "Direction arrow", Color.white);
            globe.obj.transform.localPosition = arrow.obj.transform.localPosition = new Vector3(0, 0, -.225f);
            globe.obj.transform.localScale = arrow.obj.transform.localScale = new Vector3(1, 1, .59f);
            const float radius = .34f;
            globe.Ring(Vector3.zero, Vector3.right, Vector3.up, radius, .007f);
            for (int i = 1; i < 4; i++)
            {
                var axis = Quaternion.AngleAxis(i * 45, Vector3.up) * Vector3.right;
                globe.Ring(Vector3.zero, axis, Vector3.up, radius, .0036f);
            }
            for (int i = -1; i <= 1; i++)
            {
                float y = i * .175f;
                globe.Ring(Vector3.up * y, Vector3.right, Vector3.forward, Mathf.Sqrt(radius * radius - y * y), .004f);
            }
            globe.Flush();
            arrow.Dot(Vector3.zero, .035f);
            arrow.Tube(Vector3.zero, Vector3.forward * .235f, .017f, .017f, 12);
            arrow.Tube(Vector3.forward * .223f, Vector3.forward * .357f, .064f, 0, 18);
            arrow.Tube(Vector3.forward * .223f, Vector3.forward * .222f, .064f, 0, 18);
            arrow.Flush();
        }
        public override void GainFocus()
        {
            globe.material.color = Color.white;
            SetDescriptionActive(true);
        }
        public override void LostFocus()
        {
            globe.material.color = Color.gray;
            SetDescriptionActive(false);
        }
        public override void ButtonPressed(RaycastHit hit)
        {
            previous = transform.InverseTransformPoint(hit.point);
            dragging = true;
            SetDescriptionActive(false);
        }
        public override void ButtonHeld(RaycastHit hit)
        {
            var p = transform.InverseTransformPoint(hit.point);
            if (dragging)
                Turn(p - previous);
            previous = p;
        }
        internal void Turn(Vector3 delta)
        {
            var lab = RigLab.Instance;
            var local = transform.InverseTransformDirection(lab.Breeze);
            var q = Quaternion.Euler(delta.y * 240, -delta.x * 240, 0);
            // Spin about the panel axes. If dragging along the projected arrow,
            // roll it through the depth axis instead of trapping it at a pole.
            lab.SetWind(transform.TransformDirection(q * local));
        }
        public override void ButtonReleased()
        {
            dragging = false;
        }
        public override void ResetState()
        {
            dragging = false;
            LostFocus();
        }
        void LateUpdate()
        {
            if (!RigLab.Instance)
                return;
            var local = transform.InverseTransformDirection(RigLab.Instance.Breeze);
            arrow.obj.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, local);
            arrow.material.color = local.z > .04f ? Color.gray : Color.white;
        }
    }
}
#endif
