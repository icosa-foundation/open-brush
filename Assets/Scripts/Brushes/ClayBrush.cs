// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using UnityEngine;

namespace TiltBrush
{
    // The drawable prototype retains normal stroke ownership. The comparison window
    // uses the same rings and material to evaluate alternative ways of joining strokes.
    public sealed class ClayBrush : GeometryBrush
    {
        [SerializeField] ClayField.Operation m_Operation;
        internal ClayField.Operation Operation => m_Operation;

        const int Sides = 24;
        const int CapRings = 6;

        public ClayBrush() : base(true, 2 * (Sides * CapRings + 1), false) { }

        public static GeometryPool.VertexLayout Layout => new GeometryPool.VertexLayout
        {
            bUseColors = true,
            bUseNormals = true,
            // xyz = material coordinates, w = occlusion on clay or band phase on a cutter.
            texcoord0 = new GeometryPool.TexcoordInfo { size = 4, semantic = GeometryPool.Semantic.Unspecified }
        };

        public override GeometryPool.VertexLayout GetVertexLayout(BrushDescriptor desc) => Layout;

        protected override void InitBrush(BrushDescriptor desc, TrTransform localPointerXf)
        {
            base.InitBrush(desc, localPointerXf);
            m_geometry.Layout = Layout;
        }

        public override float GetSpawnInterval(float pressure01) =>
            m_Desc.m_SolidMinLengthMeters_PS * POINTER_TO_LOCAL * App.METERS_TO_UNITS +
            PressuredSize(pressure01) * .22f;

        protected override void ControlPointsChanged(int iKnot)
        {
            // Smoothing can change the previous centre and thus the preceding tangent.
            int start = Mathf.Max(1, iKnot - 2);
            Knot previous = m_knots[start - 1];
            m_geometry.NumVerts = previous.iVert + previous.nVert;
            int keep = (previous.iTri + previous.nTri) * 3;
            m_geometry.m_Tris.RemoveRange(keep, m_geometry.m_Tris.Count - keep);
            for (int i = start; i < m_knots.Count; ++i)
            {
                Knot k = m_knots[i];
                k.iVert = (ushort)m_geometry.NumVerts;
                k.iTri = m_geometry.m_Tris.Count / 3;
                Vector3 delta = k.smoothedPos - previous.smoothedPos;
                Vector3 next = i + 1 < m_knots.Count
                    ? m_knots[i + 1].smoothedPos - k.smoothedPos : Vector3.zero;
                k.length = delta.magnitude;
                k.startsGeometry = !previous.HasGeometry;
                k.endsGeometry = next.sqrMagnitude < 1e-10f;
                if (delta.sqrMagnitude >= 1e-10f)
                {
                    float r0 = Mathf.Max(.0001f, PressuredSize(previous.smoothedPressure) * .5f);
                    float r1 = Mathf.Max(.0001f, PressuredSize(k.smoothedPressure) * .5f);
                    // One band per local diameter. Resume from the retained ring so
                    // pressure changes and smoothing never slide the preceding bands.
                    float phase = 1, nextPhase = 1;
                    if (m_Operation != ClayField.Operation.Add)
                    {
                        phase = previous.HasGeometry ? m_geometry.m_Texcoord0.v4[k.iVert - 1].w : 0;
                        nextPhase = phase + k.length / (r0 + r1);
                    }
                    k.qFrame = AppendSegment(m_geometry, previous.smoothedPos, k.smoothedPos,
                        r0, r1, previous.color, k.color, previous.Frame, next, phase, nextPhase);
                }
                k.nVert = (ushort)(m_geometry.NumVerts - k.iVert);
                k.nTri = (ushort)(m_geometry.m_Tris.Count / 3 - k.iTri);
                m_knots[i] = previous = k;
            }
        }

        public static Quaternion AppendSegment(GeometryPool g, Vector3 a, Vector3 b,
            float ra, float rb, Color32 ca, Color32 cb, Quaternion? previous, Vector3 next,
            float phase = 1, float nextPhase = 1)
        {
            Vector3 direction = (b - a).normalized;
            Quaternion frame;
            if (!previous.HasValue)
            {
                frame = Quaternion.FromToRotation(Vector3.forward, direction);
                Cap(g, a, ra, ca, frame, -1, phase);
            }
            else
            {
                frame = previous.Value;
            }
            Vector3 tangent = direction + next.normalized;
            if (tangent.sqrMagnitude < .001f) { tangent = direction; }
            frame = Quaternion.FromToRotation(frame * Vector3.forward, tangent) * frame;
            Ring(g, b, rb, cb, frame, 0, nextPhase);
            if (next.sqrMagnitude < 1e-10f) { Cap(g, b, rb, cb, frame, 1, nextPhase); }
            return frame;
        }

        static void Cap(GeometryPool g, Vector3 centre, float radius, Color32 color,
            Quaternion frame, int sign, float phase)
        {
            Vector3 axis = frame * Vector3.forward * sign;
            if (sign < 0)
            {
                Vertex(g, centre, axis, radius, color, phase);
                for (int j = CapRings - 1; j >= 0; --j)
                {
                    Ring(g, centre, radius, color, frame, -j * Mathf.PI / (2 * CapRings), phase,
                        j == CapRings - 1);
                }
            }
            else
            {
                for (int j = 1; j < CapRings; ++j)
                {
                    Ring(g, centre, radius, color, frame, j * Mathf.PI / (2 * CapRings), phase);
                }
                int pole = g.NumVerts;
                Vertex(g, centre, axis, radius, color, phase);
                for (int i = 0; i < Sides; ++i)
                {
                    Triangle(g, pole, pole - Sides + i, pole - Sides + (i + 1) % Sides);
                }
            }
        }

        static void Ring(GeometryPool g, Vector3 centre, float radius, Color32 color,
            Quaternion frame, float latitude, float phase, bool first = false)
        {
            int start = g.NumVerts;
            for (int i = 0; i < Sides; ++i)
            {
                float theta = i * (2 * Mathf.PI / Sides);
                float r = Mathf.Cos(latitude);
                Vector3 n = frame * new Vector3(r * Mathf.Cos(theta), r * Mathf.Sin(theta),
                    Mathf.Sin(latitude));
                Vertex(g, centre, n, radius, color, phase);
                int a = start + i, b = start + (i + 1) % Sides;
                if (first) { Triangle(g, start - 1, b, a); }
                else
                {
                    Triangle(g, a - Sides, b - Sides, a);
                    Triangle(g, a, b - Sides, b);
                }
            }
        }

        static void Triangle(GeometryPool g, int a, int b, int c)
        {
            g.m_Tris.Add(a);
            g.m_Tris.Add(b);
            g.m_Tris.Add(c);
        }

        static void Vertex(GeometryPool g, Vector3 centre, Vector3 normal, float radius, Color32 color, float phase)
        {
            Vector3 p = centre + radius * normal;
            // Broad, deterministic unevenness follows the surface through the end caps.
            float dent = Mathf.Sin(p.x * 4 + p.z * 6) * Mathf.Sin(p.y * 7 - p.x * 2);
            p += normal * (.035f * radius * dent);
            g.m_Vertices.Add(p);
            g.m_Normals.Add(normal);
            g.m_Colors.Add(color);
            g.m_Texcoord0.v4.Add(new Vector4(p.x, p.y, p.z, phase));
        }
    }
}
