// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush
{
    // Both backends build the same spatial index from immutable stroke snapshots.
    public sealed partial class ClayField
    {
        public enum Surface { Separate, BlendedNormals, Fused }
        // Keep existing brush operations stable for saved sketches. The palette
        // exposes the 1x and 3x cuts, while the original sharp cut is loadable.
        public enum Operation { Add = 0, Carve = 1, CarveSoft = 2, CarveExtraSoft = 3 }

        public readonly struct Stroke
        {
            public readonly Vector3[] points;
            public readonly float radius;
            public readonly float[] radii;
            public readonly Color32 color;
            public readonly Operation operation;
            public bool carve => operation != Operation.Add;
            // Match the multiplier in ClaySurface.compute, including the radius cap.
            internal float BlendScale => operation == Operation.CarveExtraSoft ? 3f : 1f;
            readonly Color32[] m_PointColors;

            public Color32 ColorAt(int index) => m_PointColors?[index] ?? color;

            internal bool SameInput(Stroke other)
            {
                if (operation != other.operation || canvas != other.canvas || group != other.group ||
                    !color.Equals(other.color) || radius != other.radius ||
                    points.Length != other.points.Length) { return false; }
                bool tinted = m_PointColors != null || other.m_PointColors != null;
                for (int i = 0; i < points.Length; ++i)
                {
                    if (!points[i].Equals(other.points[i]) ||
                        (radii?[i] ?? radius) != (other.radii?[i] ?? other.radius) ||
                        (tinted && !ColorAt(i).Equals(other.ColorAt(i)))) { return false; }
                }
                return true;
            }
            // Runtime snapshots use the canvas entity ID. Fixtures use local IDs.
            public readonly ulong canvas;
            public readonly SketchGroupTag group;

            public Stroke(Vector3[] points, float radius, Color32 color,
                ulong canvas = 0, SketchGroupTag group = default, float[] radii = null,
                Color32[] pointColors = null, Operation operation = Operation.Add)
            {
                this.points = points;
                this.radius = radius;
                this.radii = radii;
                this.color = color;
                m_PointColors = pointColors;
                this.canvas = canvas;
                this.group = group;
                this.operation = operation;
            }
        }

        // Buckets share each segment. Avoid copying its full data on every distance lookup.
        sealed class Capsule
        {
            public int stroke;
            public Operation operation;
            public Color32 colorA, colorB;
            public Vector3 a, axis;
            public float inverseLengthSquared, radius, deltaRadius;
        }

        const int TileCells = 12;
        internal sealed class GridLimit : System.InvalidOperationException
        {
            internal GridLimit(string message) : base(message) { }
        }

        // The cache belongs to one mass. BatchManager only appends to the last
        // batch. All other mutations discard the previous cache in ClayFusion.
        internal sealed class TileCache
        {
            readonly Dictionary<((ulong, SketchGroupTag, int), Vector3Int),
                (int vertex, int vertices, int index, int indices)> m_Ranges = new();
            readonly List<Bounds> m_Changed = new();
            TileCache m_Previous;
            GeometryPool m_Geometry;
            int m_Count;
            float m_Step, m_Reach;

            public int Reused { get; private set; }
            public int Count => m_Ranges.Count;

            internal TileCache(TileCache previous) { m_Previous = previous; }

            internal void Begin(IList<Stroke> strokes, GeometryPool geometry, float step, float blend, float reach)
            {
                m_Geometry = geometry;
                m_Count = strokes.Count;
                m_Step = step;
                m_Reach = reach;
                if (m_Previous == null || step != m_Previous.m_Step || reach != m_Previous.m_Reach ||
                    strokes.Count <= m_Previous.m_Count)
                {
                    m_Previous = null;
                    return;
                }
                // AO probes can see a different colour or group. Expand the source
                // bounds by the entire field influence, probe reach and tile halo.
                float margin = blend + Mathf.Max(reach + step, Mathf.Max(blend, 2 * step)) + reach + 2 * step;
                // A new stroke can also change the tangent of a nearby thumb press.
                margin += ClayShape.MaxRadius;
                for (int i = m_Previous.m_Count; i < strokes.Count; ++i)
                {
                    Stroke s = strokes[i];
                    var bounds = new Bounds(s.points[0], Vector3.zero);
                    foreach (Vector3 point in s.points) { bounds.Encapsulate(point); }
                    bounds.Expand(2 * (s.radius + margin + (s.BlendScale - 1) * blend));
                    m_Changed.Add(bounds);
                }
            }

            internal bool TryReuse((ulong, SketchGroupTag, int) key, Vector3Int tile)
            {
                if (m_Previous == null || !m_Previous.m_Ranges.TryGetValue((key, tile), out var span))
                {
                    return false;
                }
                Vector3 size = Vector3.one * (TileCells * m_Step);
                var box = new Bounds(((Vector3)tile + Vector3.one * .5f) * size.x, size);
                foreach (Bounds changed in m_Changed)
                {
                    if (changed.Intersects(box)) { return false; }
                }
                if (span.vertices > 0)
                {
                    m_Geometry.Append(m_Previous.m_Geometry, span.vertex, span.vertices, span.index, span.indices);
                }
                ++Reused;
                return true;
            }

            internal void Record((ulong, SketchGroupTag, int) key, Vector3Int tile, int vertex, int index)
            {
                m_Ranges.Add((key, tile), (vertex, m_Geometry.NumVerts - vertex,
                    index, m_Geometry.m_Tris.Count - index));
            }

            internal void Finish()
            {
                m_Previous = null;
                m_Changed.Clear();
            }
        }

        readonly TileCache m_Cache;
        readonly HashSet<Vector3Int> m_Tiles = new();
        readonly CancellationToken m_Cancel;
        readonly float m_BucketSize;
        readonly Dictionary<Vector3Int, List<Capsule>> m_Index = new Dictionary<Vector3Int, List<Capsule>>();
        readonly IList<Stroke> m_Strokes;
        readonly Dictionary<Vector3Int, List<Capsule>> m_Occluders = new();
        readonly float m_Blend, m_Reach, m_Limit, m_AoBucketSize, m_AoLimit;


        Vector3Int Key(Vector3 p) => Vector3Int.FloorToInt(p / m_BucketSize);

        // Cuts only remove material. A long cutter crossing a small object
        // should never allocate surface tiles or AO buckets in empty space.
        static void AddCut(Dictionary<Vector3Int, List<Capsule>> buckets, Bounds box,
            float width, Capsule cap)
        {
            var lo = Vector3Int.FloorToInt(box.min / width);
            var hi = Vector3Int.FloorToInt(box.max / width);
            if ((double)(hi.x - lo.x + 1) * (hi.y - lo.y + 1) * (hi.z - lo.z + 1) > buckets.Count)
            {
                foreach (var pair in buckets)
                {
                    var k = pair.Key;
                    if (k.x >= lo.x && k.x <= hi.x && k.y >= lo.y && k.y <= hi.y &&
                        k.z >= lo.z && k.z <= hi.z) { pair.Value.Add(cap); }
                }
                return;
            }
            for (int z = lo.z; z <= hi.z; ++z)
                for (int y = lo.y; y <= hi.y; ++y)
                    for (int x = lo.x; x <= hi.x; ++x)
                    {
                        if (buckets.TryGetValue(new Vector3Int(x, y, z), out var list)) { list.Add(cap); }
                    }
        }

        ClayField(IList<Stroke> strokes, float blend, float reach, float step, CancellationToken cancel,
            TileCache cache)
        {
            m_Cache = cache;
            m_Strokes = strokes;
            m_Blend = blend;
            m_Reach = reach;
            m_Limit = Mathf.Max(blend, 2 * step);
            m_AoLimit = reach + step;
            m_BucketSize = step * TileCells;
            m_AoBucketSize = Mathf.Max(m_BucketSize, reach);
            m_Cancel = cancel;
            for (int i = 0; i < strokes.Count; ++i)
            {
                Stroke s = strokes[i];
                for (int j = 1; j < s.points.Length; ++j)
                {
                    cancel.ThrowIfCancellationRequested();
                    float ra = s.radii?[j - 1] ?? s.radius;
                    float rb = s.radii?[j] ?? s.radius;
                    Vector3 a = s.points[j - 1], b = s.points[j];
                    Vector3 axis = b - a;
                    var cap = new Capsule
                    {
                        stroke = i, operation = s.operation, a = a, axis = axis, radius = ra, deltaRadius = rb - ra,
                        colorA = s.ColorAt(j - 1), colorB = s.ColorAt(j),
                        inverseLengthSquared = 1 / Mathf.Max(axis.sqrMagnitude, 1e-10f)
                    };
                    Bounds box = new Bounds(a, Vector3.zero);
                    box.Encapsulate(b);
                    // The surface needs one neighbour cell at tile boundaries.
                    // Include the full rounding region in both surface and AO buckets.
                    box.Expand(2 * (Mathf.Max(ra, rb) + s.BlendScale * blend + step));
                    Vector3Int min = Key(box.min), max = Key(box.max);
                    // Keep long AO rays out of the expensive surface grid. Both
                    // paths look up the bucket at the probe, not at the vertex.
                    Bounds ao = box;
                    ao.Expand(2 * reach);
                    box.Expand(2 * m_Limit);
                    if (s.carve)
                    {
                        AddCut(m_Index, box, m_BucketSize, cap);
                        if (reach > 0) { AddCut(m_Occluders, ao, m_AoBucketSize, cap); }
                        continue;
                    }
                    Vector3Int lo = Key(box.min), hi = Key(box.max);
                    if ((double)(hi.x - lo.x + 1) * (hi.y - lo.y + 1) * (hi.z - lo.z + 1) > 8192)
                    {
                        throw new GridLimit("Clay segment exceeds the prototype grid budget.");
                    }
                    for (int z = lo.z; z <= hi.z; ++z)
                        for (int y = lo.y; y <= hi.y; ++y)
                            for (int x = lo.x; x <= hi.x; ++x)
                            {
                                var key = new Vector3Int(x, y, z);
                                if (x >= min.x && x <= max.x && y >= min.y && y <= max.y && z >= min.z && z <= max.z)
                                {
                                    m_Tiles.Add(key);
                                }
                                if (!m_Index.TryGetValue(key, out var list))
                                {
                                    m_Index.Add(key, list = new List<Capsule>());
                                }
                                list.Add(cap);
                            }
                    if (reach <= 0) { continue; }
                    lo = Vector3Int.FloorToInt(ao.min / m_AoBucketSize);
                    hi = Vector3Int.FloorToInt(ao.max / m_AoBucketSize);
                    for (int z = lo.z; z <= hi.z; ++z)
                        for (int y = lo.y; y <= hi.y; ++y)
                            for (int x = lo.x; x <= hi.x; ++x)
                            {
                                var key = new Vector3Int(x, y, z);
                                if (!m_Occluders.TryGetValue(key, out var list))
                                {
                                    m_Occluders.Add(key, list = new List<Capsule>());
                                }
                                list.Add(cap);
                            }
                }
            }
        }

        // Take the minimum inside each stroke before blending between strokes.
        // Otherwise denser controller sampling inflates the stroke.
        float Distance(Vector3 p, bool smooth, out Color color, bool needColor = false)
        {
            color = Color.black;
            if (!m_Index.TryGetValue(Key(p), out var list)) { return m_Limit; }
            return Distance(p, smooth, list, m_Limit, out color, needColor);
        }

        float Distance(Vector3 p, bool smooth, List<Capsule> list, float limit, out Color color, bool needColor)
        {
            color = Color.black;
            float d = limit;
            bool found = false;
            int j = 0;
            while (j < list.Count)
            {
                int id = list[j].stroke;
                float cutRadius = 0;
                float other = float.MaxValue;
                Color pigment = default;
                do
                {
                    Capsule cap = list[j++];
                    // Keep this inner loop scalar. Every lattice point, normal and AO probe
                    // tests all the candidate segments in its bucket.
                    float x = p.x - cap.a.x, y = p.y - cap.a.y, z = p.z - cap.a.z;
                    float dot = x * cap.axis.x + y * cap.axis.y + z * cap.axis.z;
                    float t = Mathf.Clamp01(dot * cap.inverseLengthSquared);
                    x -= t * cap.axis.x;
                    y -= t * cap.axis.y;
                    z -= t * cap.axis.z;
                    float distance = Mathf.Sqrt(x * x + y * y + z * z) - cap.radius - t * cap.deltaRadius;
                    if (distance < other)
                    {
                        other = distance;
                        cutRadius = cap.radius + t * cap.deltaRadius;
                        if (needColor) { pigment = Color.Lerp(cap.colorA, cap.colorB, t); }
                    }
                }
                while (j < list.Count && list[j].stroke == id);
                float scale = m_Strokes[id].BlendScale;
                if (other >= limit + scale * m_Blend) { continue; }
                var operation = m_Strokes[id].operation;
                if (operation != Operation.Add)
                {
                    // Signed difference preserves the solid's pigment on the cut wall.
                    float cut = Mathf.Max(d, -other);
                    if (operation == Operation.CarveSoft || operation == Operation.CarveExtraSoft)
                    {
                        float width = scale * Mathf.Min(m_Blend, cutRadius);
                        if (width > 0)
                        {
                            float overlap = Mathf.Max(0, width - Mathf.Abs(d + other));
                            cut += .25f * overlap * overlap / width;
                        }
                    }
                    d = cut;
                    continue;
                }
                if (found && smooth && m_Blend > 0)
                {
                    float t = Mathf.Clamp01(.5f + .5f * (d - other) / m_Blend);
                    d = Mathf.Lerp(d, other, t) - m_Blend * t * (1 - t);
                    if (needColor) { color = Color.Lerp(color, pigment, t); }
                }
                else if (!found || other < d)
                {
                    d = other;
                    if (needColor) { color = pigment; }
                }
                found = true;
            }
            return Mathf.Min(d, limit);
        }

        float Sample(Vector3 p) => Distance(p, true, out _);

        Vector3 Gradient(Vector3 p)
        {
            float e = m_BucketSize * .004f;
            Vector3 x = e * Vector3.right, y = e * Vector3.up, z = e * Vector3.forward;
            return new Vector3(Sample(p + x) - Sample(p - x), Sample(p + y) - Sample(p - y),
                Sample(p + z) - Sample(p - z)).normalized;
        }

        // Each canvas has its own local coordinate space and AO neighbourhood.
        // Index only occupied buckets so an AO probe needn't visit every colour.
        sealed class CanvasField
        {
            readonly Dictionary<Vector3Int, List<ClayField>> m_Nearby = new();
            readonly List<ClayField> m_Fields = new();
            public ClayShape Shape { get; private set; }

            ClayShape MakeShape(float step)
            {
                var min = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
                var max = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
                foreach (var field in m_Fields)
                    foreach (var key in field.m_Tiles)
                    {
                        min = Vector3Int.Min(min, key);
                        max = Vector3Int.Max(max, key);
                    }
                float width = step * TileCells;
                Bounds bounds = default;
                bounds.SetMinMax((Vector3)min * width, (Vector3)(max + Vector3Int.one) * width);
                return new ClayShape(step, m_Fields[0].m_Blend, bounds, Tangent);
            }

            Vector4 Tangent(Vector3 p)
            {
                ClayField nearest = null;
                float distance = float.PositiveInfinity;
                foreach (var field in m_Fields)
                {
                    field.m_Cancel.ThrowIfCancellationRequested();
                    float d = field.Sample(p);
                    if (Mathf.Abs(d) >= field.m_Limit || Mathf.Abs(d) >= Mathf.Abs(distance)) { continue; }
                    nearest = field;
                    distance = d;
                }
                if (nearest == null) { return default; }
                Vector3 n = nearest.Gradient(p);
                return new Vector4(n.x, n.y, n.z, distance);
            }

            public void Add(ClayField field)
            {
                m_Fields.Add(field);
                foreach (Vector3Int key in field.m_Occluders.Keys)
                {
                    if (!m_Nearby.TryGetValue(key, out var fields))
                    {
                        m_Nearby.Add(key, fields = new List<ClayField>());
                    }
                    fields.Add(field);
                }
            }

            public void Append(GeometryPool g, Surface mode, float step)
            {
                if (mode == Surface.Fused) { Shape = MakeShape(step); }
                foreach (var field in m_Fields)
                {
                    field.Append(g, mode, step, this);
                }
            }

            public void Pack(GpuInput input)
            {
                input.shape = MakeShape(input.step);
                foreach (var field in m_Fields)
                    foreach (var key in field.m_Tiles)
                    {
                        field.m_Cancel.ThrowIfCancellationRequested();
                        input.AddTile(field, key);
                    }
                input.PackOccluders(m_Nearby, m_Fields[0].m_AoBucketSize);
            }

            public float DistanceAt(Vector3 p, bool smooth, float limit)
            {
                var key = Vector3Int.FloorToInt(p / m_Fields[0].m_AoBucketSize);
                if (m_Nearby.TryGetValue(key, out var fields))
                {
                    foreach (var field in fields)
                    {
                        limit = Mathf.Min(limit, field.Distance(p, smooth, field.m_Occluders[key],
                            field.m_AoLimit, out _, false));
                    }
                }
                return limit;
            }
        }

        float Occlusion(Vector3 p, Vector3 n, CanvasField canvas, bool smooth)
        {
            if (m_Reach <= 0) { return 1; }
            float sum = 0, weight = 1;
            for (int i = 1; i <= 5; ++i)
            {
                float h = i * m_Reach / 5;
                Vector3 probe = p + n * h;
                float d = canvas.DistanceAt(probe, smooth, m_AoLimit);
                if (canvas.Shape != null) { d = canvas.Shape.Sample(probe, d); }
                sum += weight * Mathf.Max(0, h - d) / m_Reach;
                weight *= .62f;
            }
            return Mathf.Max(.25f, 1 - 1.35f * sum);
        }

        void Append(GeometryPool g, Surface mode, float step, CanvasField canvas)
        {
            int first = g.NumVerts;
            if (mode == Surface.Fused)
            {
                SurfaceNets(g, step, canvas);
                return;
            }
            else
            {
                foreach (Stroke s in m_Strokes)
                {
                    if (s.carve) { continue; }
                    Quaternion? frame = null;
                    for (int j = 1; j < s.points.Length; ++j)
                    {
                        Vector3 next = j + 1 == s.points.Length ? Vector3.zero : s.points[j + 1] - s.points[j];
                        frame = ClayBrush.AppendSegment(g, s.points[j - 1], s.points[j],
                            s.radius, s.radius, s.ColorAt(j - 1), s.ColorAt(j), frame, next);
                    }
                }
            }

            Shade(g, first, mode, canvas);
        }

        void Shade(GeometryPool g, int first, Surface mode, CanvasField canvas)
        {
            for (int i = first; i < g.NumVerts; ++i)
            {
                if ((i & 255) == 0) { m_Cancel.ThrowIfCancellationRequested(); }
                Vector3 p = g.m_Vertices[i], n = g.m_Normals[i];
                float ao = Occlusion(p, n, canvas, mode == Surface.Fused);
                if (mode == Surface.BlendedNormals && m_Blend > 0)
                {
                    Vector3 blended = Gradient(p);
                    if (Vector3.Dot(n, blended) > 0) { g.m_Normals[i] = blended; }
                }
                g.m_Texcoord0.v4[i] = new Vector4(p.x, p.y, p.z, ao);
            }
        }

        static (ulong canvas, SketchGroupTag group, int rgb) Partition(Stroke stroke)
        {
            // Tinting part of a stroke changes its pigment, never its fusion membership.
            Color32 c = stroke.color;
            int rgb = (c.r << 16) | (c.g << 8) | c.b;
            // A group replaces colour membership, but never crosses canvas boundaries.
            return (stroke.canvas, stroke.group, stroke.group == SketchGroupTag.None ? rgb : 0);
        }

        internal static GeometryPool BuildGeometry(IList<Stroke> strokes, float blend, float reach,
            Surface mode, float step, CancellationToken cancel = default, TileCache cache = null)
        {
            var g = new GeometryPool { Layout = ClayBrush.Layout };
            cache?.Begin(strokes, g, step, blend, reach);
            foreach (var canvas in Index(strokes, blend, reach, step, cancel, cache))
            {
                canvas.Append(g, mode, step);
            }
            cache?.Finish();
            return g;
        }

        static IEnumerable<CanvasField> Index(IList<Stroke> strokes, float blend, float reach,
            float step, CancellationToken cancel, TileCache cache)
        {
            var partitions = new Dictionary<(ulong canvas, SketchGroupTag group, int rgb), List<Stroke>>();
            Dictionary<(ulong, SketchGroupTag), List<Stroke>> cutters = null;
            foreach (Stroke stroke in strokes)
            {
                if (stroke.carve)
                {
                    cutters ??= new Dictionary<(ulong, SketchGroupTag), List<Stroke>>();
                    var scope = (stroke.canvas, stroke.group);
                    if (!cutters.TryGetValue(scope, out var cuts)) { cutters.Add(scope, cuts = new List<Stroke>()); }
                    cuts.Add(stroke);
                    continue;
                }
                var key = Partition(stroke);
                if (!partitions.TryGetValue(key, out var list))
                {
                    partitions.Add(key, list = new List<Stroke>());
                }
                list.Add(stroke);
            }
            var canvases = new Dictionary<ulong, CanvasField>();
            int tiles = 0;
            foreach (var pair in partitions)
            {
                ulong id = pair.Key.canvas;
                if (!canvases.TryGetValue(id, out var canvas))
                {
                    canvases.Add(id, canvas = new CanvasField());
                }
                // Subtract after the union even when a cutter was drawn first.
                if (cutters != null && cutters.TryGetValue((id, pair.Key.group), out var cuts))
                {
                    pair.Value.AddRange(cuts);
                }
                var field = new ClayField(pair.Value, blend, reach, step, cancel, cache);
                tiles += field.m_Tiles.Count;
                if (tiles > 4096)
                {
                    throw new GridLimit("Clay surface exceeds the prototype grid budget.");
                }
                canvas.Add(field);
            }
            return canvases.Values;
        }

        public static Mesh Build(IList<Stroke> strokes, float blend, float reach, Surface mode, float step)
            => Upload(BuildGeometry(strokes, blend, reach, mode, step), mode);

        public static Mesh Upload(GeometryPool g, Surface mode)
        {
            var mesh = new Mesh { name = $"Clay {mode}", hideFlags = HideFlags.HideAndDontSave };
            if (g.NumVerts > 65534) { mesh.indexFormat = IndexFormat.UInt32; }
            // GeometryPool.CopyToMesh also creates picking IDs via the running App.
            // An isolated Edit Mode preview only needs the render attributes.
            mesh.SetVertices(g.m_Vertices);
            mesh.SetNormals(g.m_Normals);
            mesh.SetColors(g.m_Colors);
            mesh.SetUVs(0, g.m_Texcoord0.v4);
            mesh.SetTriangles(g.m_Tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Four tetrahedral probes estimate both the distance and the gradient.
        // Project the edge mean back to the perturbed surface, as in claykit.
        Vector3 Project(ref Vector3 p, Vector3 fraction, float step, ClayShape shape)
        {
            float e = step * .25f;
            float d0 = Sample(p + new Vector3(e, -e, -e));
            float d1 = Sample(p + new Vector3(-e, -e, e));
            float d2 = Sample(p + new Vector3(-e, e, -e));
            float d3 = Sample(p + new Vector3(e, e, e));
            var g = new Vector3(d0 - d1 - d2 + d3, d2 + d3 - d0 - d1, d1 + d3 - d0 - d2);
            g /= step;
            float d = shape.Apply(p, (d0 + d1 + d2 + d3) * .25f, ref g);
            float strength = g.magnitude;
            Vector3 n = strength > 1e-5f ? g / strength : Vector3.zero;
            if (Mathf.Abs(d) < step)
            {
                // At a tight fold the two sides can give conflicting gradients.
                // Fade the correction there and leave room before each cell face
                // so a projected vertex cannot cross a neighbouring one.
                d *= Mathf.Clamp01((strength - .5f) / .45f);
                Vector3 move = -n * d;
                float limit = 1;
                for (int axis = 0; axis < 3; axis++)
                {
                    float room = move[axis] > 0 ? 1 - fraction[axis] : fraction[axis];
                    limit = Mathf.Min(limit, .75f * step * room / Mathf.Max(Mathf.Abs(move[axis]), 1e-12f));
                }
                d *= limit;
                p -= n * d;
            }
            return n;
        }

        // One vertex per crossing cell, starting at the mean of its edge intersections.
        // Adjacent tiles use the same lattice so their boundary vertices coincide.
        void SurfaceNets(GeometryPool g, float step, CanvasField canvas)
        {
            var shape = canvas.Shape;
            // A one-cell halo supplies the three preceding neighbours of each quad.
            // Every edge is emitted by exactly one tile, using integer lattice positions.
            Vector3Int dim = Vector3Int.one * (TileCells + 2);
            int[] strides = { 1, dim.x, dim.x * dim.y };
            int[] corners = new int[8];
            var offsets = new Vector3[8];
            for (int i = 0; i < 8; ++i)
            {
                int x = i & 1, y = (i >> 1) & 1, z = i >> 2;
                corners[i] = x + y * strides[1] + z * strides[2];
                offsets[i] = new Vector3(x, y, z);
            }
            var samples = new float[dim.x * dim.y * dim.z];
            var indices = new int[samples.Length];
            var key = Partition(m_Strokes[0]);
            foreach (Vector3Int tile in m_Tiles)
            {
                m_Cancel.ThrowIfCancellationRequested();
                int first = g.NumVerts, firstIndex = g.m_Tris.Count;
                if (m_Cache != null && m_Cache.TryReuse(key, tile))
                {
                    m_Cache.Record(key, tile, first, firstIndex);
                    continue;
                }
                Vector3 origin = tile * TileCells - Vector3Int.one;
                for (int z = 0; z < dim.z; ++z)
                    for (int y = 0; y < dim.y; ++y)
                        for (int x = 0; x < dim.x; ++x)
                        {
                            int id = x + y * strides[1] + z * strides[2];
                            Vector3 point = step * (origin + new Vector3(x, y, z));
                            float d = Sample(point);
                            // Noise plus a press displaces at most 2.6 times the noise
                            // amplitude, which is capped at one quarter of the blend width.
                            samples[id] = Mathf.Abs(d) < Mathf.Max(2 * step, .66f * m_Blend) ? shape.Sample(point, d) : d;
                        }

                for (int z = 0; z < dim.z - 1; ++z)
                    for (int y = 0; y < dim.y - 1; ++y)
                        for (int x = 0; x < dim.x - 1; ++x)
                        {
                            int id = x + y * strides[1] + z * strides[2];
                            int mask = 0;
                            for (int i = 0; i < 8; ++i)
                            {
                                if (samples[id + corners[i]] < 0) { mask |= 1 << i; }
                            }
                            if (mask == 0 || mask == 255) { continue; }
                            Vector3 sum = Vector3.zero;
                            int count = 0;
                            for (int axis = 0; axis < 3; ++axis)
                                for (int i = 0; i < 8; ++i)
                                {
                                    int j = i | (1 << axis);
                                    if (j == i || ((mask >> i) & 1) == ((mask >> j) & 1)) { continue; }
                                    float a = samples[id + corners[i]], b = samples[id + corners[j]];
                                    sum += Vector3.Lerp(offsets[i], offsets[j], a / (a - b));
                                    ++count;
                                }
                            Vector3 fraction = sum / count;
                            Vector3 p = step * (origin + new Vector3(x, y, z) + fraction);
                            Vector3 n = Project(ref p, fraction, step, shape);
                            Distance(p, true, out Color color, needColor: true);
                            float ao = Occlusion(p, n, canvas, true);
                            indices[id] = g.NumVerts;
                            g.m_Vertices.Add(p);
                            g.m_Colors.Add(color);
                            g.m_Normals.Add(n);
                            g.m_Texcoord0.v4.Add(new Vector4(p.x, p.y, p.z, ao));
                            if (x == 0 || y == 0 || z == 0) { continue; }
                            for (int axis = 0; axis < 3; ++axis)
                            {
                                int edge = 1 << axis;
                                if ((mask & 1) == ((mask >> edge) & 1)) { continue; }
                                int u = strides[(axis + 1) % 3], v = strides[(axis + 2) % 3];
                                if ((mask & 1) == 0) { (u, v) = (v, u); }
                                int a = indices[id], b = indices[id - u], c = indices[id - u - v], d = indices[id - v];
                                g.m_Tris.Add(a); g.m_Tris.Add(b); g.m_Tris.Add(c);
                                g.m_Tris.Add(a); g.m_Tris.Add(c); g.m_Tris.Add(d);
                            }
                        }
                m_Cache?.Record(key, tile, first, firstIndex);
            }
        }
    }
}
