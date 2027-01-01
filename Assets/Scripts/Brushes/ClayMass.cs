// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace TiltBrush
{
    // A mass shares a modelling grid. Colour and group membership still decide which
    // surfaces fuse inside that grid, and AO can see the other colours on the object.
    internal sealed class ClayMass
    {
        const int Cells = 128;
        internal readonly List<ClayField.Stroke> strokes = new();
        internal readonly List<int> indices = new();
        internal int First => indices[0];
        internal float Step { get; private set; }
        // The original bunny and coil both used ~0.056 canvas units. Limit
        // that width on thin strokes without tying it to the longest axis.
        const float BlendWidth = .056f;
        internal float Blend { get; private set; }

        // Claykit probes 28% of the shortest piece dimension. A longer stroke
        // or lower resolution alone should not increase the probe distance.
        internal float Reach
        {
            get
            {
                Vector3 size = m_Bounds.size;
                return .28f * Mathf.Min(size.x, Mathf.Min(size.y, size.z));
            }
        }
        Bounds m_Bounds;

        internal void Coarsen() => Step *= 2;

        static float Radius(ClayField.Stroke stroke, int point) => stroke.radii?[point] ?? stroke.radius;

        static Bounds Extent(ClayField.Stroke stroke, out float blend)
        {
            var box = new Bounds(stroke.points[0], Vector3.zero);
            float maxRadius = 0;
            for (int i = 0; i < stroke.points.Length; i++)
            {
                float radius = Radius(stroke, i);
                maxRadius = Mathf.Max(maxRadius, radius);
                Vector3 r = Vector3.one * radius;
                box.Encapsulate(stroke.points[i] - r);
                box.Encapsulate(stroke.points[i] + r);
            }
            blend = Mathf.Min(BlendWidth, .35f * maxRadius);
            return box;
        }

        static float Spacing(Bounds bounds)
        {
            // Eight size bands per octave leave a little space for growth. The grid
            // stays anchored in canvas space, so small edits don't move every sample.
            Vector3 size = bounds.size;
            float step = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) / Cells;
            return Mathf.Pow(2, Mathf.Ceil(8 * Mathf.Log(Mathf.Max(.000025f, step), 2)) / 8);
        }

        internal static List<ClayMass> Split(List<ClayField.Stroke> strokes, CancellationToken token)
        {
            int count = strokes.Count;
            var parents = new int[count];
            var boxes = new Bounds[count];
            var widths = new float[count];
            List<int> cutters = null;
            int Root(int id)
            {
                while (parents[id] != id)
                {
                    parents[id] = parents[parents[id]];
                    id = parents[id];
                }
                return id;
            }

            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                parents[i] = i;
                boxes[i] = Extent(strokes[i], out widths[i]);
                if (strokes[i].carve)
                {
                    (cutters ??= new List<int>()).Add(i);
                    continue;
                }
                // At equal distances the smooth union subtracts blend/4. Two surfaces
                // up to blend/2 apart can therefore form a neck without intersecting.
                for (int j = 0; j < i; j++)
                {
                    if (strokes[j].carve || strokes[i].canvas != strokes[j].canvas || Root(i) == Root(j)) { continue; }
                    float gap = .5f * Mathf.Max(widths[i], widths[j]);
                    var query = boxes[i];
                    query.Expand(2 * gap);
                    if (query.Intersects(boxes[j]) && Touch(strokes[i], strokes[j], gap, token))
                    {
                        parents[Root(i)] = Root(j);
                    }
                }
            }

            var result = new List<ClayMass>();
            var byRoot = new Dictionary<int, ClayMass>();
            for (int i = 0; i < count; i++)
            {
                if (strokes[i].carve) { continue; }
                int root = Root(i);
                if (!byRoot.TryGetValue(root, out var mass))
                {
                    mass = new ClayMass { m_Bounds = boxes[i] };
                    byRoot.Add(root, mass);
                    result.Add(mass);
                }
                mass.m_Bounds.Encapsulate(boxes[i]);
                mass.Blend = Mathf.Max(mass.Blend, widths[i]);
                mass.strokes.Add(strokes[i]);
                mass.indices.Add(i);
            }
            // A cutter can affect several solids without bridging them, changing
            // their resolution, or owning a surface. Track it for cache invalidation.
            foreach (var mass in result)
            {
                mass.Step = Spacing(mass.m_Bounds);
                if (cutters == null) { continue; }
                int solids = mass.indices.Count;
                foreach (int i in cutters)
                {
                    token.ThrowIfCancellationRequested();
                    var cut = strokes[i];
                    if (cut.canvas != mass.strokes[0].canvas) { continue; }
                    var bounds = boxes[i];
                    bounds.Expand(2 * cut.BlendScale * mass.Blend);
                    if (!bounds.Intersects(mass.m_Bounds)) { continue; }
                    for (int j = 0; j < solids; ++j)
                    {
                        if (mass.strokes[j].group != cut.group || !bounds.Intersects(boxes[mass.indices[j]])) { continue; }
                        mass.strokes.Add(cut);
                        mass.indices.Add(i);
                        break;
                    }
                }
            }
            return result;
        }

        static bool Touch(ClayField.Stroke a, ClayField.Stroke b, float gap, CancellationToken token)
        {
            for (int i = 1; i < a.points.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                Vector3 p = a.points[i - 1], u = a.points[i] - p;
                float ra = Radius(a, i - 1), du = Radius(a, i) - ra;
                for (int j = 1; j < b.points.Length; j++)
                {
                    Vector3 q = b.points[j - 1], v = b.points[j] - q;
                    float rb = Radius(b, j - 1), dv = Radius(b, j) - rb;
                    if (Overlap(p - q, u, -v, ra + rb + gap, du, dv)) { return true; }
                }
            }
            return false;
        }

        // Two pressure-varying segments touch if the squared centre distance minus
        // squared combined radius reaches zero for some (s,t) in the unit square.
        // Check each edge and the interior minimum of that quadratic.
        static bool Overlap(Vector3 w, Vector3 u, Vector3 v, float r, float du, float dv)
        {
            float a = u.sqrMagnitude - du * du, b = v.sqrMagnitude - dv * dv;
            float c = Vector3.Dot(u, v) - du * dv;
            float d = Vector3.Dot(w, u) - r * du, e = Vector3.Dot(w, v) - r * dv;
            float f = w.sqrMagnitude - r * r;

            static bool Edge(float a, float d, float f) =>
                f <= 0 || f + 2 * d + a <= 0 || (d < 0 && -d < a && a * f <= d * d);

            if (Edge(a, d, f) || Edge(b, e, f) ||
                Edge(a, d + c, f + b + 2 * e) || Edge(b, e + c, f + a + 2 * d)) { return true; }
            float determinant = a * b - c * c;
            if (a <= 0 || determinant <= 0) { return false; }
            float s = (c * e - b * d) / determinant, t = (c * d - a * e) / determinant;
            return s > 0 && s < 1 && t > 0 && t < 1 && f + d * s + e * t <= 0;
        }
    }
}
