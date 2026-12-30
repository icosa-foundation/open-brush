// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using UnityEngine;

namespace TiltBrush
{
    // Two bands of smooth value noise in canvas units. Match claykit's unit-span
    // handmade preset and seed (MIT notice in ClayRelief.hlsl). Keep the noise
    // coordinates independent of stroke order, tile boundaries and grid spacing.
    internal readonly struct ClayShape
    {
        const float Frequency = 1f / .35f;
        const float FineFrequency = 2.3f * Frequency;
        internal readonly Vector4 parameters;

        internal ClayShape(float step)
        {
            // Limit displacement on tiny masses; fade out wavelengths which no
            // longer have at least two samples on a coarse grid.
            float amount = Mathf.Min(.014f, .75f * step);
            float Weight(float freq) => Mathf.Clamp01(2 - 4 * step * freq);
            parameters = new Vector4(Frequency, FineFrequency,
                amount * .75f * Weight(Frequency), amount * .25f * Weight(FineFrequency));
        }

        internal float Offset(Vector3 p, out Vector3 gradient, bool needGradient = true)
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
