// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using UnityEngine;

namespace TiltBrush
{
    // Two bands of smooth value noise in canvas units. Match claykit's unit-span
    // handmade preset and seed (MIT notice in ClayRelief.hlsl). Keep the noise
    // coordinates independent of stroke order, tile boundaries and grid spacing.
    internal sealed class ClayShape
    {
        const float Frequency = 1f / .35f;
        const float FineFrequency = 2.3f * Frequency;
        internal readonly Vector4 parameters;

        // One compact mark per canvas-space cell. Jitter stays within the
        // unused margin, so no sample ever has to search neighbouring cells.
        internal const float CellRate = 1.6f;
        internal const float MaxRadius = .29f;
        const float Softness = .6f;
        internal readonly Vector3Int origin, size;
        internal readonly Press[] presses;
        readonly float m_Fade;

        // Two float4s in ClaySurface.compute. A zero normal denotes a round dent.
        internal struct Press
        {
            public Vector3 center;
            public float invRadiusSq;
            public Vector3 normal;
            public float depth;
        }

        // A reflection is its own inverse. Tilt the grid off the canvas axes
        // so a planar drawing cannot fall entirely between rows of marks.
        static Vector3 Tilt(Vector3 p)
        {
            float h = (p.x + 2 * p.y + 3 * p.z) * (1f / 7);
            return new Vector3(p.x - h, p.y - 2 * h, p.z - 3 * h);
        }

        static Vector3Int Cell(Vector3 p)
            => Vector3Int.FloorToInt(p * CellRate + .5f * Vector3.one);

        internal ClayShape(float step, float blend, Bounds bounds, System.Func<Vector3, Vector4> tangent)
        {
            // Amplitude follows the physical blend width. Retain the sampling
            // cutoff for wavelengths too short for a coarse grid to resolve.
            float amount = Mathf.Min(.014f, .25f * blend);
            float Weight(float freq) => Mathf.Clamp01(2 - 4 * step * freq);
            parameters = new Vector4(Frequency, FineFrequency,
                amount * .75f * Weight(Frequency), amount * .25f * Weight(FineFrequency));

            Vector3 center = Tilt(bounds.center);
            Vector3 e = bounds.extents;
            Vector3 extent = new Vector3(6 * e.x + 2 * e.y + 3 * e.z,
                2 * e.x + 3 * e.y + 6 * e.z, 3 * e.x + 6 * e.y + 2 * e.z) / 7;
            origin = Cell(center - extent);
            size = Cell(center + extent) - origin + Vector3Int.one;
            // Bound the table for sparse comparison scenes. At coarse resolutions
            // fade the marks away before their soft edges become undersampled.
            if (amount <= 0 || step >= .08f || (double)size.x * size.y * size.z > 32768)
            {
                size = Vector3Int.zero;
                presses = new Press[1];
                return;
            }
            presses = new Press[size.x * size.y * size.z];
            m_Fade = Mathf.Clamp01(2 - 25 * step);
            float strength = parameters.z + parameters.w;
            int index = 0;
            for (int z = 0; z < size.z; ++z)
                for (int y = 0; y < size.y; ++y)
                    for (int x = 0; x < size.x; ++x, ++index)
                    {
                        Vector3Int cell = origin + new Vector3Int(x, y, z);
                        uint key = unchecked((uint)cell.x * X + (uint)cell.y * Y + (uint)cell.z * Z + 73u);
                        float kind = Hash(key);
                        if (kind < -.45f) { continue; }
                        float radius = MaxRadius - .045f * (1 - Hash(key + 1));
                        Vector3 jitter = new Vector3(Hash(key + 2), Hash(key + 3), Hash(key + 4));
                        Vector3 point = Tilt((Vector3)cell / CellRate + jitter * (.5f / CellRate - radius));
                        var mark = new Press { center = point, invRadiusSq = 1 / (radius * radius) };
                        if (kind > .18f)
                        {
                            // Sample the unperturbed surface once per flat, not per voxel.
                            Vector4 plane = tangent(point);
                            mark.normal = (Vector3)plane;
                            if (mark.normal == Vector3.zero || Mathf.Abs(plane.w) > .5f * radius) { continue; }
                            mark.depth = plane.w + strength * (1 + .25f * Hash(key + 5));
                        }
                        else
                        {
                            // Keep the slope comparable for small and large impressions.
                            mark.depth = m_Fade * strength * 1.6f * (radius / MaxRadius);
                        }
                        presses[index] = mark;
                    }
        }

        internal float Sample(Vector3 p, float distance)
        {
            Vector3 unused = Vector3.zero;
            return Apply(p, distance, ref unused, false);
        }

        // Differentiate the same field used for grid crossings and AO. The
        // total inward displacement stays below (1 + 1.6) * .75 cells.
        internal float Apply(Vector3 p, float distance, ref Vector3 gradient, bool needGradient = true)
        {
            distance += Offset(p, out Vector3 noise, needGradient);
            if (needGradient) { gradient += noise; }
            Vector3Int cell = Cell(Tilt(p)) - origin;
            if ((uint)cell.x >= size.x || (uint)cell.y >= size.y || (uint)cell.z >= size.z) { return distance; }
            ref readonly Press mark = ref presses[cell.x + size.x * (cell.y + size.y * cell.z)];
            if (mark.invRadiusSq == 0) { return distance; }
            Vector3 delta = p - mark.center;
            float inside = 1 - delta.sqrMagnitude * mark.invRadiusSq;
            if (inside <= 0) { return distance; }
            if (mark.normal == Vector3.zero)
            {
                if (needGradient) { gradient -= delta * (4 * mark.depth * inside * mark.invRadiusSq); }
                return distance + mark.depth * inside * inside;
            }

            // Smoothly clamp the cut to [0, 1.6] noise amplitudes. In the
            // middle the gradient becomes exactly the tangent plane's normal.
            float unit = parameters.z + parameters.w;
            float cut = (Vector3.Dot(delta, mark.normal) + mark.depth - distance) / unit;
            float lo = Mathf.Max(0, Softness - Mathf.Abs(cut));
            float hi = Mathf.Max(0, Softness - Mathf.Abs(cut - 1.6f));
            float depth = unit * (Mathf.Clamp(cut, 0, 1.6f) + (lo * lo - hi * hi) / (4 * Softness));
            float t = Mathf.Min(1, 1.5f * inside);
            float weight = m_Fade * t * t * (3 - 2 * t);
            if (needGradient)
            {
                float slope = Mathf.Clamp01(cut / (2 * Softness) + .5f)
                    - Mathf.Clamp01((cut - 1.6f) / (2 * Softness) + .5f);
                gradient += (mark.normal - gradient) * (weight * slope)
                    - delta * (18 * m_Fade * t * (1 - t) * depth * mark.invRadiusSq);
            }
            return distance + weight * depth;
        }

        float Offset(Vector3 p, out Vector3 gradient, bool needGradient)
        {
            float a = Noise(p * Frequency, 1, needGradient, out Vector3 da);
            float b = Noise(p * FineFrequency, 10, needGradient, out Vector3 db);
            gradient = needGradient
                ? da * (Frequency * parameters.z) + db * (FineFrequency * parameters.w)
                : Vector3.zero;
            return a * parameters.z + b * parameters.w;
        }

        const uint X = 374761393u, Y = 668265263u, Z = 2147483647u;

        static float Hash(uint key)
        {
            uint n = unchecked((key ^ (key >> 13)) * 1274126177u);
            return ((n ^ (n >> 16)) >> 8) * (2f / 16777216f) - 1;
        }

        // Keep interpolation order in sync with ClaySurface.compute. The
        // derivative of the cubic interpolation gives the slope at no extra probes.
        static float Noise(Vector3 p, uint seed, bool needGradient, out Vector3 gradient)
        {
            unchecked
            {
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
                uint k = (uint)x * X + (uint)y * Y + (uint)z * Z + seed * 1442695041u;
                float u = p.x - x, v = p.y - y, w = p.z - z;
                float a = u * u * (3 - 2 * u), b = v * v * (3 - 2 * v), c = w * w * (3 - 2 * w);
                float h0 = Hash(k), h1 = Hash(k + Y), h2 = Hash(k + Z), h3 = Hash(k + Z + Y);
                float d0 = Hash(k + X) - h0, d1 = Hash(k + X + Y) - h1;
                float d2 = Hash(k + X + Z) - h2, d3 = Hash(k + X + Y + Z) - h3;
                float l0 = h0 + a * d0, l1 = h1 + a * d1, l2 = h2 + a * d2, l3 = h3 + a * d3;
                float bottom = l0 + b * (l1 - l0), top = l2 + b * (l3 - l2);
                if (!needGradient)
                {
                    gradient = Vector3.zero;
                    return bottom + c * (top - bottom);
                }
                float dx0 = d0 + b * (d1 - d0), dx1 = d2 + b * (d3 - d2);
                gradient = new Vector3(6 * u * (1 - u) * (dx0 + c * (dx1 - dx0)),
                    6 * v * (1 - v) * ((l1 - l0) + c * ((l3 - l2) - (l1 - l0))),
                    6 * w * (1 - w) * (top - bottom));
                return bottom + c * (top - bottom);
            }
        }
    }
}
