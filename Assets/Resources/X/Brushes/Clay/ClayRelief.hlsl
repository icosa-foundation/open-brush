// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

/*
Hand-modelled relief adapted from claymation's claykit.js.

MIT License

Copyright (c) 2026 Narinthon Yangngam

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#ifndef OPEN_BRUSH_CLAY_RELIEF
#define OPEN_BRUSH_CLAY_RELIEF

// Four independent lattice values, using the hash from claykit's hand material.
float4 ClayHash(float4 x, float4 y, float4 z)
{
    x = frac(x * .3183099 + .71) * 17;
    y = frac(y * .3183099 + .113) * 17;
    z = frac(z * .3183099 + .419) * 17;
    return frac(x * y * z * (x + y + z));
}

float ClayNoise(float3 p)
{
    float3 cell = floor(p);
    float3 t = frac(p);
    t *= t * (3 - 2 * t);
    float4 x = cell.x + float4(0, 1, 0, 1);
    float4 y = cell.y + float4(0, 0, 1, 1);
    float4 samples = lerp(ClayHash(x, y, cell.z), ClayHash(x, y, cell.z + 1), t.z);
    float2 row = lerp(samples.xz, samples.yw, t.x);
    return lerp(row.x, row.y, t.y) * 2 - 1;
}

// Overlapping cups meet in soft ridges. Only the closest impression can
// leave a print. Fade its fine detail before the nearest cell changes.
float3 ClayDabs(float3 p, float footprint, out float2 fineSlope)
{
    float3 origin = floor(p - .5);
    float3 slope = 0, nearest = 0, id = 0;
    float sum = 0, best = 9, second = 9;
    [unroll] for (int i = 0; i < 8; ++i)
    {
        float3 cell = origin + float3(i & 1, (i >> 1) & 1, i >> 2);
        float4 seeds = float4(3.1, 31.7, 57.3, 77.1);
        float4 randoms = ClayHash(cell.x + seeds, cell.y + seeds, cell.z + seeds);
        float3 q = p - cell - (.2 + .6 * randoms.xyz);
        float r2 = dot(q, q);
        float w = saturate(1 - r2 / .49);
        float weight = w * w * (.25 + 1.5 * randoms.w);
        sum += weight * w;
        slope += q * weight;
        if (r2 < best)
        {
            second = best;
            best = r2;
            id = cell;
            nearest = q;
        }
        else { second = min(second, r2); }
    }

    // Differentiate the continuous coordinates, never a discontinuous cell ID.
    float3 dx = ddx(p), dy = ddy(p);
    float wiggle = .03 * ClayNoise(p * 4);
    float2 warpRate = float2(ddx(wiggle), ddy(wiggle));
    float4 seeds = float4(5.1, 9.7, 17.9, 11.3);
    float4 choice = ClayHash(id.x + seeds, id.y + seeds, id.z + seeds);
    float mid = smoothstep(0, .25, second - best);
    float dragHeight = 0;
    fineSlope = 0;
    [branch] if (mid > 0 && (choice.z > .35 || choice.w >= .86))
    {
        float sn, cs;
        sincos(choice.x * TWO_PI, sn, cs);
        float3 along = normalize(float3(cs, (choice.y * 2 - 1) * .7, sn));
        float3 over = normalize(cross(along, float3(.31, .9, .17)));
        float2 uv = float2(dot(nearest, over), dot(nearest, along));
        float2 du = float2(dot(dx, over), dot(dy, over));
        float2 dv = float2(dot(dx, along), dot(dy, along));

        float dragRate = max(length(du) * 17, length(dv) * 1.6);
        float drag = smoothstep(.35, .8, choice.z) * (1 - smoothstep(.12, .40, dragRate));
        if (drag > 0)
        {
            float3 marks = float3(uv * float2(17, 1.6), dot(id, float3(1, 3, 7)));
            dragHeight = mid * .03 * drag * ClayNoise(marks);
        }

        [branch] if (choice.w >= .86 && best < .2 && _Prints > 0)
        {
            // Project a partial whorl in the local plane of the finger. Filter
            // along the ridge phase gradient, including stretch and distortion.
            float2 q = float2(uv.x, uv.y * .55 + .35);
            float radius = length(q);
            float2 rate = (q.x * du + q.y * .55 * dv) / max(radius, 1e-5) + warpRate;
            // The noise warp can locally cancel the phase gradient. Avoid
            // isolated bright pixels once the whole print is too small.
            float cycles = max(length(rate), .5 * footprint) * (95 / TWO_PI);
            float fade = (1 - smoothstep(.12, .42, cycles)) * (1 - smoothstep(.08, .2, best));
            float mask = smoothstep(-.1, .5, ClayNoise(p * 2.3 + 8));
            // Differentiate the sinusoid analytically. Differencing the filtered
            // height would turn changes in the visibility mask into raised edges.
            fineSlope = mid * _Prints * .045 * 95 * cos((radius + wiggle) * 95) * fade * mask * rate;
        }
    }
    fineSlope += float2(ddx(dragHeight), ddy(dragHeight));
    // Derivative of -1.5 * log(sum + .2) / 8.
    return slope * (1.5 * 6 / (.49 * 8)) / (sum + .2);
}

float3 ClayBump(float3 pos, float3 world, float3 n, float3 view)
{
    // Use a fixed seed so merging or splitting a mass never slides its impressions.
    const float3x3 turn = float3x3(.73, -.61, .31, .42, .75, .51, -.54, -.24, .8);
    float3 p = mul(turn, (pos + 1.37) * _Scale);
    float footprint = max(length(ddx(p)), length(ddy(p)));
    float3 noisePos = p * .8;
    p += .34 * float3(ClayNoise(noisePos), ClayNoise(noisePos + 9), ClayNoise(noisePos + 21));
    float worked = smoothstep(-.55, .5, ClayNoise(p * .55 + 71));
    float big = lerp(.25, 1, worked), small = lerp(.22, .066, worked);
    float3 squash = float3(1.3, .85, 1.15);
    float2 f1, f2;
    float3 s1 = ClayDabs(p * squash, footprint, f1);
    float3 s2 = ClayDabs(p * 2.7 + 5, footprint * 2.7, f2);
    float3 slope = mul(big * squash * s1 + small * 2.7 * s2, turn) * _Scale;
    float2 fineSlope = big * f1 + small * f2;

    float3 hx = ddx(pos), hy = ddy(pos);
    float3 dx = ddx(world), dy = ddy(world);
    float3 r1 = cross(dy, n), r2 = cross(n, dx);
    float det = dot(dx, r1);
    float2 dh = float2(dot(slope, hx), dot(slope, hy)) + fineSlope;
    float pixel = length(hx) + length(hy);
    float toWorld = (length(dx) + length(dy)) / max(pixel, 1e-8);
    float fade = min(1, .03 / max(pixel, 1e-8)) * smoothstep(.12, .60, dot(n, view));
    if (abs(det) < 1e-10 || fade == 0) { return n; }
    float3 grad = (dh.x * r1 + dh.y * r2) * (.042 * _Detail * toWorld * fade / det);
    grad *= min(1, .55 * rsqrt(max(dot(grad, grad), 1e-12)));
    return normalize(n - grad);
}

#endif
